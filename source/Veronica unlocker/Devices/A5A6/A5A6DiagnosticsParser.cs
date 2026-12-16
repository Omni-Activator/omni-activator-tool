using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace VeronicaUnlocker.Devices.A5A6;

/// <summary>
/// Parses the response of <c>idevicediagnostics mobilegestalt ShouldHactivate</c>.
/// The value is normally nested under the <c>MobileGestalt</c> dictionary, but
/// some tool builds print a bare boolean. Keeping this parser independent of the
/// device runner lets it be tested with captured and synthetic responses.
/// </summary>
internal static class A5A6DiagnosticsParser
{
    internal static bool TryParseShouldHactivate(string output, out bool value, out string detail)
    {
        value = false;
        string trimmed = output.Trim();
        string plistXml = ExtractPlistXml(trimmed);
        if (plistXml.Length > 0)
        {
            try
            {
                XDocument document = SetupPreferences.Read(Encoding.UTF8.GetBytes(plistXml));
                if (SetupPreferences.TryReadBoolean(document, "ShouldHactivate", out value))
                {
                    detail = "";
                    return true;
                }

                detail = "The diagnostics plist parsed successfully but did not contain a usable ShouldHactivate value.";
            }
            catch (Exception error) when (error is InvalidDataException or XmlException)
            {
                detail = "Could not parse ShouldHactivate XML: " + error.Message;
            }
        }
        else
        {
            detail = "The response did not contain an XML plist.";
        }

        // Some diagnostics builds print a bare value rather than a plist.
        if (trimmed.Equals("true", StringComparison.OrdinalIgnoreCase) || trimmed == "1")
        {
            value = true;
            detail = "";
            return true;
        }
        if (trimmed.Equals("false", StringComparison.OrdinalIgnoreCase) || trimmed == "0")
        {
            value = false;
            detail = "";
            return true;
        }

        // Last-resort support for line-oriented key/value output.
        Match keyValue = Regex.Match(trimmed,
            @"(?im)^\s*ShouldHactivate\s*[:=]\s*(?<value>true|false|1|0)\s*$",
            RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        if (keyValue.Success)
        {
            string raw = keyValue.Groups["value"].Value;
            value = raw == "1" || raw.Equals("true", StringComparison.OrdinalIgnoreCase);
            detail = "";
            return true;
        }

        return false;
    }

    /// <summary>
    /// Extracts a complete XML plist from diagnostics output that may surround
    /// it with plain-text status lines. Returns an empty string when no complete
    /// plist is present.
    /// </summary>
    internal static string ExtractPlistXml(string output)
    {
        int start = output.IndexOf("<?xml", StringComparison.Ordinal);
        if (start < 0) start = output.IndexOf("<plist", StringComparison.Ordinal);
        if (start < 0) return "";
        int end = output.LastIndexOf("</plist>", StringComparison.Ordinal);
        if (end < start) return "";
        return output[start..(end + "</plist>".Length)];
    }
}
