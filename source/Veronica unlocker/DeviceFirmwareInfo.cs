using System.Text.RegularExpressions;

namespace VeronicaUnlocker;

internal sealed record DeviceFirmwareInfo(string Udid, string ProductType, string ProductVersion,
    string BuildVersion, string SerialNumber, string DeviceClass)
{
    internal static DeviceFirmwareInfo FromValues(IReadOnlyDictionary<string, string> values,
        string expectedUdid = "", string expectedSerial = "")
    {
        string Read(string name) => values.TryGetValue(name, out string? value) ? value?.Trim() ?? "" : "";
        string model = Read("ProductType"), version = Read("ProductVersion"), build = Read("BuildVersion");
        if (!Regex.IsMatch(model, @"\A[A-Za-z]+[0-9]+,[0-9]+\z"))
            throw new InvalidDataException("The device did not report a valid ProductType.");
        if (!Regex.IsMatch(version, @"\A[0-9]+(?:\.[0-9]+){1,3}\z") || !Version.TryParse(version, out _))
            throw new InvalidDataException("The device did not report a valid ProductVersion.");
        if (!Regex.IsMatch(build, @"\A[A-Za-z0-9]{3,64}\z"))
            throw new InvalidDataException("The device did not report a valid BuildVersion.");
        string udid = Read("UniqueDeviceID"), serial = Read("SerialNumber");
        if (expectedUdid.Length > 0 && !string.Equals(udid, expectedUdid, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The firmware response does not match the selected device. Reconnect and refresh the device information.");
        if (expectedSerial.Length > 0 && !string.Equals(serial, expectedSerial, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The selected device serial number changed. Refresh the device information before retrying.");
        string deviceClass = Read("DeviceClass");
        if (!Regex.IsMatch(deviceClass, @"\A[A-Za-z]+\z"))
            deviceClass = Regex.Match(model, @"\A[A-Za-z]+").Value;
        return new(udid, model, version, build, serial, deviceClass);
    }

    internal Dictionary<string, object?> ToExtractedInfo() => new()
    {
        ["device_model"] = ProductType, ["ios_version"] = ProductVersion,
        ["build_version"] = BuildVersion, ["device_type"] = DeviceClass
    };
}

internal sealed class DeviceFirmwareReader(IDeviceToolRunner runner)
{
    internal async Task<DeviceFirmwareInfo> ReadAsync(string selectedUdid = "", string expectedSerial = "")
    {
        string udid = selectedUdid;
        if (udid.Length == 0)
        {
            ToolResult devices = await runner.RunAsync("idevice_id.exe", ["-l"], TimeSpan.FromSeconds(6)).ConfigureAwait(false);
            if (!devices.Succeeded) throw new IOException("Cannot select a device for firmware detection: " + devices.Error);
            string[] identifiers = devices.Output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(DeviceConnectionService.ParseUdid).Where(id => id.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (identifiers.Length != 1)
                throw new InvalidOperationException("Firmware detection requires exactly one selected device. Refresh the device connection.");
            udid = identifiers[0];
        }
        if (!string.Equals(DeviceConnectionService.ParseUdid(udid), udid, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("A valid selected device identifier is required for firmware detection.", nameof(selectedUdid));

        // One fresh response supplies model, version and build for the same selected device.
        ToolResult response = await runner.RunAsync("ideviceinfo.exe", ["-u", udid], TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        if (!response.Succeeded) throw new IOException("Device firmware query failed: " + response.Error);
        var values = DeviceConnectionService.ParseValues(response.Output);
        foreach (string key in new[] { "ProductType", "ProductVersion", "BuildVersion", "UniqueDeviceID", "SerialNumber" })
            if (response.Output.Split('\n').Count(line => line.TrimStart().StartsWith(key + ":", StringComparison.OrdinalIgnoreCase)) > 1)
                throw new InvalidDataException("The device returned duplicate firmware identity fields.");
        return DeviceFirmwareInfo.FromValues(values, udid, expectedSerial);
    }
}
