using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace VeronicaUnlocker;

internal sealed record ToolResult(int? ExitCode, string Output, string Error, bool TimedOut = false)
{
    public bool Succeeded => ExitCode == 0 && !TimedOut;
}

internal interface IDeviceToolRunner
{
    Task<ToolResult> RunAsync(string name, IReadOnlyList<string> arguments, TimeSpan timeout);
}

internal sealed class DeviceToolRunner(string libPath) : IDeviceToolRunner
{
    public async Task<ToolResult> RunAsync(string name, IReadOnlyList<string> arguments, TimeSpan timeout)
    {
        string file = Path.Combine(libPath, name);
        if (!File.Exists(file)) return new(null, "", $"Missing file: {file}");
        try
        {
            var info = new ProcessStartInfo(file)
            {
                WorkingDirectory = libPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (string argument in arguments) info.ArgumentList.Add(argument);
            info.Environment["PATH"] = libPath + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
            using var process = new Process { StartInfo = info };
            if (!process.Start()) return new(null, "", $"Could not start {name}.");
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            using var cancellation = new CancellationTokenSource(timeout);
            try
            {
                await process.WaitForExitAsync(cancellation.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                await Task.WhenAny(Task.WhenAll(stdout, stderr), Task.Delay(1000)).ConfigureAwait(false);
                return new(null, stdout.IsCompletedSuccessfully ? stdout.Result : "",
                    $"{name} did not respond within {timeout.TotalSeconds:0} seconds.", true);
            }
            string output = await stdout.ConfigureAwait(false);
            string error = await stderr.ConfigureAwait(false);
            if (process.ExitCode != 0 && string.IsNullOrWhiteSpace(error))
                error = !string.IsNullOrWhiteSpace(output) ? output.Trim() : unchecked((uint)process.ExitCode) switch
                {
                    0xC0000135 => "A required DLL could not be loaded. Keep the complete lib folder beside the application.",
                    0xC000007B => "A helper or DLL has the wrong architecture. Use the complete x64 release folder.",
                    _ => $"{name} exited with code 0x{unchecked((uint)process.ExitCode):X8}."
                };
            return new(process.ExitCode, output, error);
        }
        catch (Win32Exception error) { return new(null, "", $"{name}: {error.Message} (Windows {error.NativeErrorCode})"); }
        catch (Exception error) { return new(null, "", $"{name}: {error.Message}"); }
    }
}

internal sealed class DevicePairingService(IDeviceToolRunner runner)
{
    private static readonly TimeSpan PairingWindow = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan PairRetryDelay = TimeSpan.FromSeconds(5);

    public async Task<ToolResult> EnsurePairedAsync(
        string udid,
        CancellationToken cancellationToken = default,
        IProgress<string>? progress = null)
    {
        if (DeviceConnectionService.ParseUdid(udid) != udid || string.IsNullOrWhiteSpace(udid))
            return new(null, "", "A valid selected device identifier is required for pairing.");

        Report(progress, "Checking device pairing...");
        ToolResult validation = await runner.RunAsync("idevicepair.exe", new[] { "-u", udid, "validate" }, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        if (validation.Succeeded || validation.ExitCode == null || validation.TimedOut) return validation;

        // Pairing requires the device to be unlocked and the Trust prompt accepted.
        // Give the user a genuine window to unlock the device and respond to the
        // Trust prompt instead of failing on the first transient response.
        Report(progress, "Pairing with the device. Unlock it and accept the Trust prompt if shown.");
        ToolResult pairing = validation;
        DateTime deadline = DateTime.UtcNow + PairingWindow;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            pairing = await runner.RunAsync("idevicepair.exe", new[] { "-u", udid, "pair" }, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
            if (pairing.Succeeded)
            {
                ToolResult verified = await runner.RunAsync("idevicepair.exe", new[] { "-u", udid, "validate" }, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                if (verified.Succeeded) return verified;
                pairing = verified;
                Report(progress, "Paired; validating trust with the device...");
            }
            else
            {
                Report(progress, "Waiting for the device to be unlocked and trusted...");
            }

            if (DateTime.UtcNow < deadline)
                await Task.Delay(PairRetryDelay, cancellationToken).ConfigureAwait(false);
        }

        string detail = string.IsNullOrWhiteSpace(pairing.Error)
            ? "The device did not complete pairing."
            : pairing.Error.Trim();
        return new(pairing.ExitCode, pairing.Output,
            "The device is not paired with this PC. Unlock the device, accept the Trust prompt, keep it connected by USB, and retry. " +
            detail,
            pairing.TimedOut);
    }

    private static void Report(IProgress<string>? progress, string status) => progress?.Report(status);
}

internal sealed record UsbState(bool Present, uint ProblemCode = 0, string Mode = "Normal", string Detail = "");
internal interface IAppleUsbProbe { UsbState Read(); }

internal sealed class AppleUsbProbe : IAppleUsbProbe
{
    private const uint PresentDevices = 0x100;
    private const uint HasProblem = 0x400;

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_ID_List_SizeW(out uint length, string? filter, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_ID_ListW(string? filter, IntPtr buffer, uint length, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Locate_DevNodeW(out uint device, string id, uint flags);
    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern uint CM_Get_DevNode_Status(out uint status, out uint problem, uint device, uint flags);

    public UsbState Read()
    {
        try
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                uint result = CM_Get_Device_ID_List_SizeW(out uint length, null, PresentDevices);
                if (result != 0 || length == 0 || length > 2_000_000) return new(false, Detail: $"Windows USB enumeration returned {result}.");
                IntPtr buffer = Marshal.AllocHGlobal(checked((int)length * sizeof(char)));
                try
                {
                    result = CM_Get_Device_ID_ListW(null, buffer, length, PresentDevices);
                    if (result != 0) continue;
                    string ids = Marshal.PtrToStringUni(buffer, (int)length) ?? "";
                    var devices = new List<UsbState>();
                    foreach (string id in ids.Split('\0', StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (!Regex.IsMatch(id, @"^USB\\VID_05AC&PID_12[0-9A-F]{2}", RegexOptions.IgnoreCase)) continue;
                        uint problem = 0;
                        if (CM_Locate_DevNodeW(out uint node, id, 0) == 0 &&
                            CM_Get_DevNode_Status(out uint status, out uint code, node, 0) == 0 && (status & HasProblem) != 0)
                            problem = code;
                        string mode = id.Contains("PID_1227", StringComparison.OrdinalIgnoreCase) ? "DFU" :
                            id.Contains("PID_1281", StringComparison.OrdinalIgnoreCase) ? "Recovery" : "Normal";
                        devices.Add(new(true, problem, mode));
                    }
                    // A healthy normal-mode interface may coexist with a failed optional interface.
                    return devices.FirstOrDefault(d => d.Mode == "Normal" && d.ProblemCode == 0)
                        ?? devices.FirstOrDefault(d => d.Mode == "Normal")
                        ?? devices.FirstOrDefault() ?? new(false);
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            return new(false, Detail: "The Windows USB device list changed during enumeration.");
        }
        catch (Exception error) { return new(false, Detail: "Windows USB check: " + error.Message); }
    }
}

internal sealed record DeviceSnapshot(string Status, string Detail, string Udid = "",
    IReadOnlyDictionary<string, string>? Values = null)
{
    public bool HasInfo => !string.IsNullOrWhiteSpace(Value("ProductType"));
    public string Value(string key) => Values != null && Values.TryGetValue(key, out string? value) ? value : "";
}

internal sealed class DeviceConnectionService(IDeviceToolRunner runner, IAppleUsbProbe usbProbe)
{
    private static readonly TimeSpan ToolTimeout = TimeSpan.FromSeconds(6);
    private DeviceSnapshot? cached;
    private DateTime cachedAt;

    public void Refresh() => cached = null;

    public async Task<DeviceSnapshot> PollAsync()
    {
        UsbState usb = await Task.Run(usbProbe.Read).ConfigureAwait(false);
        if (usb.Present && usb.ProblemCode != 0)
        {
            cached = null;
            return new($"Windows USB driver error (Code {usb.ProblemCode})",
                $"Windows detects an Apple device but its driver cannot start (Code {usb.ProblemCode}).\r\n" +
                "Reconnect the cable or try another USB port. If it persists, repair the Apple USB driver.\r\n" +
                "This error occurs before device pairing or application compatibility checks.");
        }
        if (usb.Present && usb.Mode != "Normal")
        {
            cached = null;
            return new($"Apple device is in {usb.Mode} mode", "Device information requires normal iOS mode. No mode-change command was sent.");
        }

        ToolResult list = await runner.RunAsync("idevice_id.exe", new[] { "-l" }, ToolTimeout).ConfigureAwait(false);
        int deviceCount = list.Succeeded ? list.Output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(ParseUdid).Where(id => id.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Count() : 0;
        if (deviceCount > 1)
        {
            cached = null;
            return new("Multiple devices detected - connect one device", "Only one device can be selected safely by this version of the application.");
        }
        string udid = list.Succeeded ? ParseUdid(list.Output) : "";
        if (udid.Length > 0 && cached?.Udid == udid && DateTime.UtcNow - cachedAt < TimeSpan.FromSeconds(10)) return cached;

        ToolResult info;
        if (udid.Length > 0)
        {
            info = await runner.RunAsync("ideviceinfo.exe", new[] { "-u", udid }, ToolTimeout).ConfigureAwait(false);
            if (!info.Succeeded || !ParseValues(info.Output).TryGetValue("ProductType", out string? product) || string.IsNullOrWhiteSpace(product))
                info = await runner.RunAsync("ideviceinfo.exe", new[] { "-s", "-u", udid }, ToolTimeout).ConfigureAwait(false);
        }
        else if (usb.Present || !list.Succeeded)
            info = await runner.RunAsync("ideviceinfo.exe", new[] { "-s" }, ToolTimeout).ConfigureAwait(false);
        else
        {
            cached = null;
            return new("Waiting for device...", "No USB device was listed. Check the cable, Apple Mobile Device Service and the Trust prompt.\r\n" + usb.Detail);
        }

        var values = info.Succeeded ? ParseValues(info.Output) : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (udid.Length == 0 && values.TryGetValue("UniqueDeviceID", out string? found)) udid = ParseUdid(found);
        if (values.TryGetValue("ProductType", out string? productType) && !string.IsNullOrWhiteSpace(productType) && udid.Length > 0)
        {
            values["UniqueDeviceID"] = udid;
            cachedAt = DateTime.UtcNow;
            return cached = new("iDevice connected", "USB device information read successfully. " +
                $"Model: {productType}; iOS: {values.GetValueOrDefault("ProductVersion", "unavailable")}; build: {values.GetValueOrDefault("BuildVersion", "unavailable")}. " +
                "Activation has not been tested.", udid, values);
        }
        cached = null;
        string detail = string.Join("\r\n", new[] { list.Error, info.Error, usb.Detail }.Where(s => !string.IsNullOrWhiteSpace(s)));
        bool timeout = list.TimedOut || info.TimedOut;
        return new(timeout ? "Device query timed out - see Connection details" :
            udid.Length > 0 || usb.Present ? "USB detected - unlock device / check Trust" : "Device tools failed - see Connection details",
            (detail.Length > 0 ? detail : "The device was detected but its information is not available yet.") +
            "\r\nInformation will be retried automatically. No unsupported-device verdict is made until ProductType is read.", udid);
    }

    internal static string ParseUdid(string output) => output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
        .Select(line => line.Trim()).FirstOrDefault(line => Regex.IsMatch(line, @"\A(?:[0-9a-fA-F]{40}|[0-9a-fA-F]{8}-[0-9a-fA-F]{16})\z")) ?? "";

    internal static Dictionary<string, string> ParseValues(string output)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = line.IndexOf(':');
            if (colon > 0) values[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }
        return values;
    }
}
