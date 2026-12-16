using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace VeronicaUnlocker
{
    public static class GestaltPatcher
    {
        private static readonly Dictionary<string, KeyValuePair<int, byte>> OffsetPatches = new Dictionary<string, KeyValuePair<int, byte>>
        {
            { "15", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "15.0", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "15.1", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "15.2", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "15.3", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "15.4", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "15.5", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "15.6", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "15.7", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "15.8", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "16", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "16.0", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "16.1", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "16.2", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "16.3", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "16.4", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "16.5", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "16.6", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "16.7", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "17", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "17.0", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "17.1", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "17.2", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "17.3", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "17.4", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "17.5", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "17.6", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "17.7", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "18.6", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "18.6.0", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "18.6.1", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "18.6.2", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "18.7", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "18.7.0", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "18.7.1", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "18.7.2", new KeyValuePair<int, byte>(0x15C0, 0x01) },
            { "26", new KeyValuePair<int, byte>(0x16CB, 0x01) },
            { "26.0", new KeyValuePair<int, byte>(0x16CB, 0x01) },
            { "26.0.1", new KeyValuePair<int, byte>(0x16CB, 0x01) },
            { "26.1", new KeyValuePair<int, byte>(0x16CB, 0x01) }
        };

        public static string NormalizeVersion(string version)
        {
            if (string.IsNullOrEmpty(version)) return "";
            string v = version.Trim().ToLower();
            v = Regex.Replace(v, @"\.0+(?=\.|$)", "");
            return v.TrimEnd('.');
        }

        public static KeyValuePair<bool, string> IsSupportedOffsetVersion(string version)
        {
            if (string.IsNullOrEmpty(version)) return new KeyValuePair<bool, string>(false, null);
            string v = NormalizeVersion(version);

            // Match longer version keys first so a minor version is not mistaken for a major version.
            var sortedKeys = new List<string>(OffsetPatches.Keys);
            sortedKeys.Sort((a, b) => NormalizeVersion(b).Length.CompareTo(NormalizeVersion(a).Length));

            foreach (var key in sortedKeys)
            {
                string normKey = NormalizeVersion(key);
                if (v == normKey || v.StartsWith(normKey + "."))
                {
                    return new KeyValuePair<bool, string>(true, key);
                }
            }
            return new KeyValuePair<bool, string>(false, null);
        }

        public static Dictionary<string, object?> ExtractDeviceInfo(byte[] content, string filename)
            => ExtractDeviceInfo(content, filename, null);

        public static Dictionary<string, object?> ExtractDeviceInfo(byte[] content, string filename,
            IReadOnlyDictionary<string, string>? deviceValues)
        {
            if (deviceValues != null) return DeviceFirmwareInfo.FromValues(deviceValues).ToExtractedInfo();

            // Offline callers may use explicit plist fields, never byte-pattern version guesses.
            try
            {
                var document = SetupPreferences.Read(content);
                var fields = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (string key in new[] { "ProductType", "ProductVersion", "BuildVersion", "DeviceClass" })
                    if (SetupPreferences.Value(document, key) is { } value && value.Name == "string") fields[key] = value.Value;
                return DeviceFirmwareInfo.FromValues(fields).ToExtractedInfo();
            }
            catch (Exception error) when (error is System.Xml.XmlException or InvalidDataException)
            {
                return new Dictionary<string, object?>
                {
                    ["device_model"] = null, ["ios_version"] = null,
                    ["build_version"] = null, ["device_type"] = null
                };
            }
        }

        public static bool PatchCacheData(byte[] data, int offset, byte value)
        {
            if (offset >= data.Length) return false;
            if (data[offset] == value) return true;
            data[offset] = value;
            return true;
        }

        public static Tuple<bool, string, byte[]> PatchPlistOffset(byte[] content, string versionKey)
        {
            if (!OffsetPatches.TryGetValue(versionKey, out var patchInfo))
            {
                return new Tuple<bool, string, byte[]>(false, $"iOS version '{versionKey}' is outside offset-patching range.", content);
            }

            int offset = patchInfo.Key;
            byte value = patchInfo.Value;

            try
            {
                string contentStr = Encoding.GetEncoding("latin1").GetString(content);
                string pattern = @"(<key>CacheData</key>\s*<data>\s*)([A-Za-z0-9+/=\s]*)(\s*</data>)";
                Match match = Regex.Match(contentStr, pattern, RegexOptions.Singleline);

                if (match.Success)
                {
                    string prefix = match.Groups[1].Value;
                    string b64Data = match.Groups[2].Value;
                    string suffix = match.Groups[3].Value;

                    string cleanB64 = Regex.Replace(b64Data, @"\s+", "");
                    byte[] decoded = Convert.FromBase64String(cleanB64);

                    if (offset >= decoded.Length)
                    {
                        return new Tuple<bool, string, byte[]>(false, $"✗ Offset 0x{offset:X} out of bounds", content);
                    }

                    if (PatchCacheData(decoded, offset, value))
                    {
                        string reencoded = Convert.ToBase64String(decoded);
                        StringBuilder sb = new StringBuilder();
                        sb.Append("\n\t");
                        for (int i = 0; i < reencoded.Length; i += 76)
                        {
                            int length = Math.Min(76, reencoded.Length - i);
                            sb.Append(reencoded.Substring(i, length)).Append("\n\t");
                        }

                        int startIdx = match.Index;
                        int lenIdx = match.Length;
                        byte[] prefixBytes = Encoding.ASCII.GetBytes(prefix);
                        byte[] middleBytes = Encoding.ASCII.GetBytes(sb.ToString().TrimEnd('\t'));
                        byte[] suffixBytes = Encoding.ASCII.GetBytes(suffix);

                        MemoryStream ms = new MemoryStream();
                        ms.Write(content, 0, startIdx);
                        ms.Write(prefixBytes, 0, prefixBytes.Length);
                        ms.Write(middleBytes, 0, middleBytes.Length);
                        ms.Write(suffixBytes, 0, suffixBytes.Length);
                        ms.Write(content, startIdx + lenIdx, content.Length - (startIdx + lenIdx));

                        return new Tuple<bool, string, byte[]>(true, $"✓ Patched offset 0x{offset:X} → 0x{value:X2} in CacheData", ms.ToArray());
                    }
                }
            }
            catch (Exception ex)
            {
                return new Tuple<bool, string, byte[]>(false, $"✗ Error patching XML: {ex.Message}", content);
            }

            return new Tuple<bool, string, byte[]>(false, "✗ Could not locate or patch CacheData section", content);
        }
    }
}
