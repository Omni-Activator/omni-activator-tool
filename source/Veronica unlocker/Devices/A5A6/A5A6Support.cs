using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace VeronicaUnlocker.Devices.A5A6;

/// <summary>
/// Device table and on-disk layout for the isolated A5/A6 activation section.
/// This section only uses the media-download activation path; it never touches
/// the existing checkm8/SSH sequence.
/// </summary>
internal static class A5A6Support
{
    internal const string FamilyName = "A5/A6";

    private static readonly Dictionary<string, HashSet<string>> SupportedDevices =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["iPhone4,1"] = new(StringComparer.OrdinalIgnoreCase) { "9.3.5", "9.3.6" },

            ["iPad2,1"] = new(StringComparer.OrdinalIgnoreCase) { "8.4.1", "9.3.5" },
            ["iPad2,2"] = new(StringComparer.OrdinalIgnoreCase) { "9.3.5", "9.3.6" },
            ["iPad2,3"] = new(StringComparer.OrdinalIgnoreCase) { "9.3.5", "9.3.6" },
            ["iPad2,4"] = new(StringComparer.OrdinalIgnoreCase) { "8.4.1", "9.3.5" },

            ["iPad2,5"] = new(StringComparer.OrdinalIgnoreCase) { "8.4.1", "9.3.5" },
            ["iPad2,6"] = new(StringComparer.OrdinalIgnoreCase) { "9.3.5", "9.3.6" },
            ["iPad2,7"] = new(StringComparer.OrdinalIgnoreCase) { "9.3.5", "9.3.6" },

            ["iPad3,1"] = new(StringComparer.OrdinalIgnoreCase) { "8.4.1", "9.3.5" },
            ["iPad3,2"] = new(StringComparer.OrdinalIgnoreCase) { "9.3.5", "9.3.6" },
            ["iPad3,3"] = new(StringComparer.OrdinalIgnoreCase) { "9.3.5", "9.3.6" },

            ["iPod5,1"] = new(StringComparer.OrdinalIgnoreCase) { "8.4.1", "9.3.5" },

            ["iPhone5,1"] = new(StringComparer.OrdinalIgnoreCase) { "10.3.3", "10.3.4" },
            ["iPhone5,2"] = new(StringComparer.OrdinalIgnoreCase) { "10.3.3", "10.3.4" },

            ["iPhone5,3"] = new(StringComparer.OrdinalIgnoreCase) { "10.3.3", "10.3.4" },
            ["iPhone5,4"] = new(StringComparer.OrdinalIgnoreCase) { "10.3.3", "10.3.4" },

            ["iPad3,4"] = new(StringComparer.OrdinalIgnoreCase) { "10.3.3", "10.3.4" },
            ["iPad3,5"] = new(StringComparer.OrdinalIgnoreCase) { "10.3.3", "10.3.4" },
            ["iPad3,6"] = new(StringComparer.OrdinalIgnoreCase) { "10.3.3", "10.3.4" }
        };

    private static readonly Regex ProductTypePattern =
        new(@"\A[A-Za-z]+[0-9]+,[0-9]+\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex BuildPattern =
        new(@"\A[A-Za-z0-9]+\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static bool IsSupported(string? productType, string? productVersion)
    {
        if (string.IsNullOrWhiteSpace(productType) || string.IsNullOrWhiteSpace(productVersion)) return false;
        return SupportedDevices.TryGetValue(productType.Trim(), out HashSet<string>? versions) &&
               versions.Contains(productVersion.Trim());
    }

    internal static string GetAssetRoot(string baseDirectory) =>
        Path.Combine(baseDirectory, "Devices", "A5A6", "Assets");

    internal static string GetPlistsRoot(string baseDirectory) =>
        Path.Combine(GetAssetRoot(baseDirectory), "plists");

    internal static string GetPayloadSqlPath(string baseDirectory) =>
        Path.Combine(GetAssetRoot(baseDirectory), "payload.sql");

    internal static bool TryGetPlistPath(string plistsRoot, string? productType, string? buildVersion, out string path)
    {
        path = "";
        if (string.IsNullOrWhiteSpace(productType) || string.IsNullOrWhiteSpace(buildVersion)) return false;
        string model = productType.Trim();
        string build = buildVersion.Trim();
        if (!ProductTypePattern.IsMatch(model) || !BuildPattern.IsMatch(build)) return false;

        string root = Path.GetFullPath(plistsRoot);
        string candidate = Path.GetFullPath(Path.Combine(root, model, build, "patched.plist"));
        string rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)) return false;
        path = candidate;
        return true;
    }

    internal static string GetTargetPath(string productVersion)
    {
        if (!Version.TryParse(productVersion, out Version? version))
            throw new InvalidDataException("The device reported an invalid iOS version: " + productVersion);

        // iOS 10.3 moved the MobileGestalt cache into the shared system-group container.
        return version >= new Version(10, 3)
            ? "/private/var/containers/Shared/SystemGroup/systemgroup.com.apple.mobilegestaltcache/Library/Caches/com.apple.MobileGestalt.plist"
            : "/private/var/mobile/Library/Caches/com.apple.MobileGestalt.plist";
    }
}
