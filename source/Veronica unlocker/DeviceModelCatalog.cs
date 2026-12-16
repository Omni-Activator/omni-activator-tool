using System.Text.Json;
using VeronicaUnlocker.Devices.A5A6;

namespace VeronicaUnlocker;

internal enum DeviceVisualKind
{
    Unknown,
    Phone,
    Tablet,
    MediaPlayer
}

internal enum DeviceSupportKind
{
    Unsupported,
    Checkm8,
    A5A6
}

internal sealed record DeviceVisualProfile(
    DeviceVisualKind Kind,
    double BodyWidth,
    double BodyHeight,
    double BodyCornerRadius,
    double ScreenCornerRadius,
    bool ShowNotch,
    bool ShowIsland,
    bool ShowHomeButton,
    bool ShowCameraDot,
    bool ShowQuestionMark);

internal sealed record DevicePresentation(
    string ProductType,
    string MarketingName,
    string Family,
    DeviceVisualProfile Visual,
    DeviceSupportKind SupportKind,
    string SupportLabel,
    string SupportDetail)
{
    internal static DevicePresentation Unknown { get; } = new(
        "", "Unknown device", "Unknown",
        new DeviceVisualProfile(DeviceVisualKind.Unknown, 250, 360, 30, 22, false, false, false, false, true),
        DeviceSupportKind.Unsupported, "No device connected",
        "Connect an iPhone, iPad, or iPod touch to identify it.");
}

internal static class DeviceModelCatalog
{
    private sealed record CatalogEntry(string Name, string Family);

    private static readonly Lazy<Dictionary<string, CatalogEntry>> Entries = new(Load);
    private static readonly System.Text.RegularExpressions.Regex ProductTypePattern =
        new(@"\A([A-Za-z]+)([0-9]+),([0-9]+)\z",
            System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    internal static DevicePresentation Describe(DeviceSnapshot? snapshot)
    {
        string productType = snapshot?.Value("ProductType")?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(productType)) return DevicePresentation.Unknown;

        var match = ProductTypePattern.Match(productType);
        string prefix = match.Success ? match.Groups[1].Value : productType;
        int major = match.Success && int.TryParse(match.Groups[2].Value, out int parsed) ? parsed : 0;

        string family = prefix switch
        {
            "iPhone" => "iPhone",
            "iPad" => "iPad",
            "iPod" => "iPod touch",
            _ => string.IsNullOrWhiteSpace(snapshot?.Value("DeviceClass")) ? "Apple device" : snapshot!.Value("DeviceClass")
        };

        string marketingName;
        if (Entries.Value.TryGetValue(productType, out CatalogEntry? entry))
        {
            marketingName = entry.Name;
            family = entry.Family == "iPod" ? "iPod touch" : entry.Family;
        }
        else
        {
            marketingName = family switch
            {
                "iPhone" => "iPhone (model not in catalog)",
                "iPad" => "iPad (model not in catalog)",
                "iPod touch" => "iPod touch (model not in catalog)",
                _ => "Apple device (model not in catalog)"
            };
        }

        DeviceVisualProfile visual = BuildVisual(prefix, major, productType);
        DeviceSupportKind support = GetSupport(prefix, major, productType, snapshot?.Value("ProductVersion") ?? "");
        (string label, string detail) = support switch
        {
            DeviceSupportKind.Checkm8 => ("checkm8 / SSH path",
                "This model uses the existing pairing, SSH, MobileGestalt cache, and userspace-restart workflow. A jailbroken SSH session is required."),
            DeviceSupportKind.A5A6 => ("A5/A6 Wi-Fi path",
                "This model uses the isolated A5/A6 media-download activation path. The device and PC must share the same local network."),
            _ => ("No activation path",
                "This model is not covered by the checkm8/SSH or A5/A6 activation backends in this build.")
        };

        return new DevicePresentation(productType, marketingName, family, visual, support, label, detail);
    }

    internal static DeviceSupportKind GetSupport(string prefix, int major, string productType, string productVersion)
    {
        if (A5A6Support.IsSupported(productType, productVersion)) return DeviceSupportKind.A5A6;
        bool checkm8 = prefix switch
        {
            "iPhone" => major is >= 6 and <= 10,
            "iPad" => major is >= 4 and <= 7,
            "iPod" => major is >= 7 and <= 9,
            _ => false
        };
        return checkm8 ? DeviceSupportKind.Checkm8 : DeviceSupportKind.Unsupported;
    }

    private static DeviceVisualProfile BuildVisual(string prefix, int major, string productType)
    {
        if (prefix == "iPad")
        {
            bool homeButton = major <= 12;
            return new DeviceVisualProfile(
                DeviceVisualKind.Tablet, 360, 456, 28, 18,
                ShowNotch: false, ShowIsland: false, ShowHomeButton: homeButton,
                ShowCameraDot: true, ShowQuestionMark: false);
        }

        if (prefix == "iPod")
            return new DeviceVisualProfile(
                DeviceVisualKind.MediaPlayer, 196, 342, 30, 22,
                ShowNotch: false, ShowIsland: false, ShowHomeButton: true,
                ShowCameraDot: false, ShowQuestionMark: false);

        if (prefix == "iPhone")
        {
            bool homeButtonModel = major < 10 || productType is "iPhone12,8" or "iPhone14,6" or "iPhone8,4";
            bool hasNotch = !homeButtonModel;
            bool island = hasNotch && major >= 15 && productType != "iPhone17,5";
            return new DeviceVisualProfile(
                DeviceVisualKind.Phone, 220, 448, 36, 30,
                ShowNotch: hasNotch && !island, ShowIsland: island,
                ShowHomeButton: homeButtonModel, ShowCameraDot: hasNotch,
                ShowQuestionMark: false);
        }

        return new DeviceVisualProfile(
            DeviceVisualKind.Unknown, 250, 360, 30, 22,
            ShowNotch: false, ShowIsland: false, ShowHomeButton: false,
            ShowCameraDot: false, ShowQuestionMark: true);
    }

    private static Dictionary<string, CatalogEntry> Load()
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Assets", "DeviceModels.json");
            if (!File.Exists(path)) return new(StringComparer.OrdinalIgnoreCase);
            string json = File.ReadAllText(path);
            var parsed = JsonSerializer.Deserialize<Dictionary<string, CatalogEntry>>(json,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            return parsed == null
                ? new(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, CatalogEntry>(parsed, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }
}
