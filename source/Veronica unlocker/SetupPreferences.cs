using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace VeronicaUnlocker;

internal static class SetupPreferences
{
    // Setup pane identifiers documented by Apple Configurator and the Nugget project.
    private static readonly string[] SetupPanes =
    [
        "Location", "Restore", "SIMSetup", "Android", "AppleID", "IntendedUser", "TOS", "Siri",
        "ScreenTime", "Diagnostics", "SoftwareUpdate", "Passcode", "Biometric", "Payment", "Zoom",
        "DisplayTone", "MessagingActivationUsingPhoneNumber", "HomeButtonSensitivity", "CloudStorage",
        "TapToSetup", "Keyboard", "PreferredLanguage", "SpokenLanguage", "WatchMigration", "OnBoarding",
        "Privacy", "iMessageAndFaceTime", "AppStore", "Safety", "Multitasking", "Welcome", "Appearance",
        "RestoreCompleted", "UpdateCompleted", "WiFi", "DeviceToDeviceMigration", "Accessibility"
    ];

    internal static XDocument Read(byte[] xml)
    {
        using var input = new MemoryStream(xml);
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = 8 * 1024 * 1024
        });
        XDocument document = XDocument.Load(reader);
        // Formatting inside containers is insignificant; whitespace inside string values is data.
        foreach (XElement container in document.Descendants().Where(e => e.Name == "plist" || e.Name == "dict" || e.Name == "array"))
            foreach (XText whitespace in container.Nodes().OfType<XText>().Where(t => string.IsNullOrWhiteSpace(t.Value)).ToArray())
                whitespace.Remove();
        XElement dictionary = Dictionary(document);
        XElement[] entries = dictionary.Elements().ToArray();
        if (entries.Length % 2 != 0 || entries.Where((_, i) => i % 2 == 0).Any(e => e.Name != "key") ||
            entries.Where((_, i) => i % 2 == 0).Select(e => e.Value).Distinct().Count() != entries.Length / 2)
            throw new InvalidDataException("Setup preferences contain invalid or duplicate keys.");
        return document;
    }

    internal static XDocument Empty() => new(new XElement("plist", new XAttribute("version", "1.0"), new XElement("dict")));

    internal static XElement Dictionary(XDocument document) => document.Root?.Name == "plist" &&
        document.Root.Elements().Count() == 1 && document.Root.Element("dict") is { } dictionary
            ? dictionary : throw new InvalidDataException("Setup preferences must contain a plist dictionary.");

    internal static XElement? Value(XDocument document, string name) => Dictionary(document).Elements("key")
        .FirstOrDefault(key => key.Value == name)?.ElementsAfterSelf().FirstOrDefault();

    /// <summary>
    /// Finds a value at the top level or inside a nested dictionary. Diagnostics
    /// responses wrap MobileGestalt values in a <c>MobileGestalt</c> dictionary.
    /// </summary>
    internal static XElement? FindValue(XDocument document, string name)
    {
        XElement? direct = Value(document, name);
        if (direct != null) return direct;
        return Dictionary(document).Descendants("key")
            .Where(key => key.Value == name)
            .Select(key => key.ElementsAfterSelf().FirstOrDefault())
            .FirstOrDefault(value => value != null);
    }

    /// <summary>
    /// Reads a plist boolean without treating an unknown or malformed value as
    /// success. Returns false only when the document explicitly says false.
    /// </summary>
    internal static bool TryReadBoolean(XDocument document, string name, out bool value)
    {
        value = false;
        XElement? element = FindValue(document, name);
        if (element == null) return false;
        if (element.Name == "true") { value = true; return true; }
        if (element.Name == "false") { value = false; return true; }
        if (element.Name == "integer" &&
            int.TryParse(element.Value.Trim(), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out int number))
        {
            value = number != 0;
            return true;
        }
        if (element.Name == "string")
        {
            string text = element.Value.Trim();
            if (text.Equals("true", StringComparison.OrdinalIgnoreCase) || text == "1") { value = true; return true; }
            if (text.Equals("false", StringComparison.OrdinalIgnoreCase) || text == "0") { value = false; return true; }
        }
        return false;
    }

    internal static void Set(XDocument document, string name, XElement value)
    {
        XElement? previous = Value(document, name);
        if (previous != null) previous.ReplaceWith(value);
        else Dictionary(document).Add(new XElement("key", name), value);
    }

    internal static byte[] Update(XDocument document, bool cloud)
    {
        if (cloud)
        {
            XElement? previous = Value(document, "SkipSetup");
            if (previous != null && (previous.Name != "array" || previous.Elements().Any(e => e.Name != "string")))
                throw new InvalidDataException("The existing SkipSetup value is not an array of pane names.");
            string[] panes = (previous?.Elements().Select(e => e.Value) ?? [])
                .Concat(SetupPanes).Distinct(StringComparer.Ordinal).ToArray();
            Set(document, "SkipSetup", new XElement("array", panes.Select(p => new XElement("string", p))));
            Set(document, "CloudConfigurationUIComplete", new XElement("true"));
            Set(document, "ConfigurationWasApplied", new XElement("true"));
            Set(document, "PostSetupProfileWasInstalled", new XElement("true"));
        }
        else
        {
            foreach (string key in new[] { "SetupDone", "SetupFinishedAllSteps", "UserChoseLanguage" })
                Set(document, key, new XElement("true"));
        }
        return Encoding.UTF8.GetBytes(document.ToString());
    }

    internal static bool Completed(XDocument document) =>
        Value(document, "SetupDone")?.Name == "true" && Value(document, "SetupFinishedAllSteps")?.Name == "true";
}

internal sealed class SetupPlistCodec(string libPath)
{
    internal async Task<XDocument> DecodeAsync(byte[] data, string workDirectory, string name)
    {
        if (!data.AsSpan().StartsWith("bplist00"u8)) return SetupPreferences.Read(data);
        string input = Path.Combine(workDirectory, name + ".binary.plist");
        string output = Path.Combine(workDirectory, name + ".xml.plist");
        await File.WriteAllBytesAsync(input, data).ConfigureAwait(false);
        ToolResult converted = await new DeviceToolRunner(libPath).RunAsync("plistutil.exe",
            ["-i", input, "-o", output, "-f", "xml"], TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        if (!converted.Succeeded || !File.Exists(output))
            throw new IOException("Cannot read binary setup preferences: " + converted.Error);
        return SetupPreferences.Read(await File.ReadAllBytesAsync(output).ConfigureAwait(false));
    }
}
