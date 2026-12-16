using Renci.SshNet;

namespace VeronicaUnlocker;

internal enum OtaLocalState
{
    Unknown,
    NotBlocked,
    Blocked,
    Inconsistent,
    Unsupported
}

internal sealed record OtaAssessment(
    string Headline,
    string Summary,
    string Detail,
    string DeviceSummary,
    SupervisionState Supervision,
    MdmEnrollmentState MdmEnrollment,
    OtaLocalState LocalState,
    bool SshAvailable,
    bool NeedsSshAuthentication,
    bool LocalMechanismSupported,
    bool CanEnable,
    bool CanDisable,
    string MechanismTitle,
    string MechanismDetail,
    string AppleControlDetail);

internal sealed record OtaProgress(int Percent, string Status);

internal sealed record OtaOperationResult(bool Success, bool Verified, string Headline, string Detail);

internal sealed class OtaOperationException(string message) : Exception(message);

internal sealed class OtaBlockService
{
    private const string DaemonDirectory = "/System/Library/LaunchDaemons";
    private const string BackupSuffix = ".veronica-ota-backup";

    private static readonly string[] DaemonPaths =
    [
        DaemonDirectory + "/com.apple.mobile.softwareupdated.plist",
        DaemonDirectory + "/com.apple.softwareupdateservicesd.plist"
    ];

    private sealed record RemoteResult(int ExitCode, string Output, string Error);

    private sealed record RemoteProbeResult(
        bool Supported,
        OtaLocalState State,
        string Detail);

    private sealed record ConnectionResult(bool Success, SshClient? Client, string Detail);

    internal async Task<OtaAssessment> AssessAsync(
        DeviceSession session,
        Func<Task<string?>>? requestPassword,
        IProgress<OtaProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        progress?.Report(new OtaProgress(5, "Reading device information..."));
        SupervisionState supervision = await session.ReadSupervisionStateAsync();
        MdmEnrollmentState mdm = await session.ReadMdmEnrollmentStateAsync();
        string deviceSummary = BuildDeviceSummary(session);

        if (!session.HasDevice)
        {
            return BuildAssessment(
                "No device connected",
                "Connect a supported, jailbroken device to check the local update controls.",
                "Device information is required before any update operation. No changes were made.",
                deviceSummary, supervision, mdm, OtaLocalState.Unknown,
                sshAvailable: false, needsAuthentication: false, mechanismSupported: false,
                canEnable: false, canDisable: false,
                "Not available",
                "Connect a device first.",
                BuildAppleControlDetail(supervision, mdm, session.HasDevice));
        }

        if (!session.CanActivate)
        {
            return BuildAssessment(
                "Local OTA block not supported",
                "This device is not on the checkm8/SSH path. No local update mechanism is available in this build.",
                "The local mechanism only works on a rootful jailbroken device with writable update daemon plists. " +
                "Apple's supported automatic download, automatic install, and deferral controls require supervision plus an MDM/DDM service, which this application does not provide.",
                deviceSummary, supervision, mdm, OtaLocalState.Unsupported,
                sshAvailable: false, needsAuthentication: false, mechanismSupported: false,
                canEnable: false, canDisable: false,
                "Not available",
                "A rootful jailbroken SSH session is required. Stock devices and rootless jailbreaks are not supported.",
                BuildAppleControlDetail(supervision, mdm, session.HasDevice));
        }

        progress?.Report(new OtaProgress(15, "Preparing USB forwarding..."));
        bool iproxy = await session.EnsureIProxyAsync();
        if (!iproxy)
        {
            return BuildAssessment(
                "USB forwarding unavailable",
                "The SSH port could not be forwarded. Reconnect the device and try again.",
                "iproxy.exe could not open the local forwarding port. No device changes were made.",
                deviceSummary, supervision, mdm, OtaLocalState.Unknown,
                sshAvailable: false, needsAuthentication: true, mechanismSupported: false,
                canEnable: false, canDisable: false,
                "Not available",
                "The SSH forwarding process did not start.",
                BuildAppleControlDetail(supervision, mdm, session.HasDevice));
        }

        progress?.Report(new OtaProgress(25, "Authenticating over SSH..."));
        SshConnectionResult authentication;
        try
        {
            authentication = await DeviceSshSession.AuthenticateAsync(
                requestPassword ?? (() => Task.FromResult<string?>(null)));
        }
        catch (Exception error)
        {
            authentication = new SshConnectionResult(SshConnectionStatus.Unavailable, error.Message);
        }

        if (authentication.Status != SshConnectionStatus.Available)
        {
            string authenticationDetail = authentication.Status == SshConnectionStatus.Cancelled && requestPassword == null
                ? "The default SSH password was rejected. Use Check compatibility to enter the root password."
                : authentication.Detail;
            return BuildAssessment(
                authentication.Status == SshConnectionStatus.Cancelled
                    ? "SSH authentication required"
                    : "SSH connection unavailable",
                authentication.Status == SshConnectionStatus.Cancelled
                    ? "Enter the root SSH password to check the local update daemon state."
                    : "The device SSH service could not be reached. The local OTA state is unknown.",
                authenticationDetail + "\r\n\r\nNo device changes were made.",
                deviceSummary, supervision, mdm, OtaLocalState.Unknown,
                sshAvailable: false, needsAuthentication: true, mechanismSupported: false,
                canEnable: false, canDisable: false,
                "Not checked",
                "The local daemon state cannot be verified without an authenticated SSH session.",
                BuildAppleControlDetail(supervision, mdm, session.HasDevice));
        }

        using SshClient client = DeviceSshSession.CreateSshClient();
        try
        {
            await Task.Run(() =>
            {
                client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(6);
                client.Connect();
            }, cancellationToken);

            progress?.Report(new OtaProgress(55, "Checking update daemon state..."));
            RemoteProbeResult probe = await ProbeAsync(client, cancellationToken);
            return BuildProbeAssessment(session, supervision, mdm, probe, deviceSummary);
        }
        catch (Exception error)
        {
            return BuildAssessment(
                "Could not inspect update daemons",
                "The SSH session was established but the daemon state could not be read.",
                error.GetType().Name + ": " + error.Message + "\r\n\r\nNo device changes were made.",
                deviceSummary, supervision, mdm, OtaLocalState.Unknown,
                sshAvailable: true, needsAuthentication: false, mechanismSupported: false,
                canEnable: false, canDisable: false,
                "Unknown",
                "The update daemon state could not be verified.",
                BuildAppleControlDetail(supervision, mdm, session.HasDevice));
        }
    }

    internal async Task<OtaOperationResult> EnableAsync(
        DeviceSession session,
        Func<Task<string?>> requestPassword,
        IProgress<OtaProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        progress?.Report(new OtaProgress(5, "Connecting to the device..."));
        ConnectionResult connection = await ConnectAsync(session, requestPassword, progress, cancellationToken);
        if (!connection.Success || connection.Client == null)
            return new(false, false, "OTA block not started", connection.Detail);

        using SshClient client = connection.Client;
        var renamed = new List<string>();
        try
        {
            MdmEnrollmentState mdm = await session.ReadMdmEnrollmentStateAsync();
            if (mdm == MdmEnrollmentState.Enrolled)
            {
                return new(false, false, "OTA block not applied",
                    "This device reports MDM enrollment. This app does not change update settings on a managed device. " +
                    "Use the MDM/DDM service that owns the device.");
            }

            progress?.Report(new OtaProgress(30, "Verifying the local update daemons..."));
            RemoteProbeResult probe = await ProbeAsync(client, cancellationToken);
            if (probe.State == OtaLocalState.Blocked)
            {
                return new(true, true, "OTA updates are already blocked",
                    "The verified local update block is already active. No files were changed.");
            }
            if (!probe.Supported || probe.State != OtaLocalState.NotBlocked)
            {
                return new(false, false, "OTA block is not supported in this state",
                    probe.Detail + "\r\n\r\nNo files were changed.");
            }

            progress?.Report(new OtaProgress(45, "Unloading update daemons..."));
            foreach (string path in DaemonPaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await RunAsync(client, "launchctl unload \"" + path + "\" >/dev/null 2>&1 || true", cancellationToken);
            }

            progress?.Report(new OtaProgress(60, "Creating verified daemon backups..."));
            foreach (string path in DaemonPaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                RemoteResult move = await RunAsync(
                    client, "mv \"" + path + "\" \"" + path + BackupSuffix + "\"", cancellationToken);
                if (move.ExitCode != 0)
                    throw new OtaOperationException(
                        "Could not move " + Path.GetFileName(path) + " to its backup. " +
                        (string.IsNullOrWhiteSpace(move.Error) ? move.Output : move.Error));
                renamed.Add(path);
            }

            await RunAsync(client,
                "killall -9 softwareupdated softwareupdateservicesd >/dev/null 2>&1 || true",
                cancellationToken);

            progress?.Report(new OtaProgress(85, "Verifying the OTA block..."));
            RemoteProbeResult verification = await ProbeAsync(client, cancellationToken);
            if (verification.State != OtaLocalState.Blocked)
                throw new OtaOperationException(
                    "The daemon backups were created, but the block could not be verified. State: " + verification.State + ".");

            progress?.Report(new OtaProgress(100, "OTA block verified."));
            return new(true, true, "OTA updates are blocked locally",
                "Both update daemon plists were moved to verified backups and their services were unloaded. " +
                "The on-device update services cannot run their normal OTA check, download, or install path until updates are restored from this page. " +
                "This is a jailbreak-level change, not an Apple MDM/DDM restriction. A computer restore or DFU can still update the device.");
        }
        catch (Exception error)
        {
            string rollback = await RestoreBackupsAsync(client, renamed, CancellationToken.None);
            return new(false, false, "OTA block was not verified",
                error.Message + "\r\n\r\n" + rollback);
        }
    }

    internal async Task<OtaOperationResult> DisableAsync(
        DeviceSession session,
        Func<Task<string?>> requestPassword,
        IProgress<OtaProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        progress?.Report(new OtaProgress(5, "Connecting to the device..."));
        ConnectionResult connection = await ConnectAsync(session, requestPassword, progress, cancellationToken);
        if (!connection.Success || connection.Client == null)
            return new(false, false, "Restore not started", connection.Detail);

        using SshClient client = connection.Client;
        try
        {
            progress?.Report(new OtaProgress(30, "Checking the current OTA state..."));
            RemoteProbeResult probe = await ProbeAsync(client, cancellationToken);
            if (probe.State == OtaLocalState.NotBlocked)
            {
                return new(true, true, "OTA updates are already enabled",
                    "Both update daemon plists are in place. No files were changed.");
            }
            if (probe.State != OtaLocalState.Blocked)
            {
                return new(false, false, "OTA updates could not be restored automatically",
                    probe.Detail + "\r\n\r\nThe daemon state is not a complete, verified block. " +
                    "No files were changed. Inspect the device manually before retrying.");
            }

            progress?.Report(new OtaProgress(50, "Restoring update daemon plists..."));
            var errors = new List<string>();
            foreach (string path in DaemonPaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                RemoteResult move = await RunAsync(
                    client, "mv \"" + path + BackupSuffix + "\" \"" + path + "\"", cancellationToken);
                if (move.ExitCode != 0)
                    errors.Add(Path.GetFileName(path) + ": " +
                               (string.IsNullOrWhiteSpace(move.Error) ? move.Output : move.Error));
            }

            progress?.Report(new OtaProgress(80, "Reloading update services..."));
            foreach (string path in DaemonPaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await RunAsync(client, "launchctl load -w \"" + path + "\" >/dev/null 2>&1 || true", cancellationToken);
            }

            RemoteProbeResult verification = await ProbeAsync(client, cancellationToken);
            if (errors.Count > 0 || verification.State != OtaLocalState.NotBlocked)
            {
                return new(false, false, "Restore was not fully verified",
                    string.Join("\r\n", errors) +
                    "\r\nCurrent state: " + verification.State + ". " +
                    "Do not retry blindly; inspect the daemon files and restart the device.");
            }

            progress?.Report(new OtaProgress(100, "Update daemons restored."));
            return new(true, true, "OTA updates are restored",
                "Both launch daemon plists were restored and their services were reloaded. " +
                "On-device update checks can resume. Restart the device if Settings does not refresh immediately.");
        }
        catch (Exception error)
        {
            return new(false, false, "Restore did not complete",
                error.Message + "\r\n\r\nThe update daemon files may be in a partial state. " +
                "Inspect them manually and restart the device before retrying.");
        }
    }

    private async Task<ConnectionResult> ConnectAsync(
        DeviceSession session,
        Func<Task<string?>> requestPassword,
        IProgress<OtaProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (!session.CanActivate)
            return new(false, null, "The local OTA mechanism requires a rootful jailbroken checkm8 device with an SSH session.");

        bool iproxy = await session.EnsureIProxyAsync();
        if (!iproxy)
            return new(false, null, "USB forwarding could not be started. Reconnect the device and retry.");

        progress?.Report(new OtaProgress(10, "Authenticating over SSH..."));
        SshConnectionResult authentication = await DeviceSshSession.AuthenticateAsync(requestPassword);
        if (authentication.Status != SshConnectionStatus.Available)
            return new(false, null, authentication.Detail);

        SshClient client = DeviceSshSession.CreateSshClient();
        try
        {
            await Task.Run(() =>
            {
                client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(6);
                client.Connect();
            }, cancellationToken);
            return new(true, client, "Connected.");
        }
        catch (Exception error)
        {
            client.Dispose();
            return new(false, null, "The SSH session could not be opened: " + error.Message);
        }
    }

    private async Task<RemoteProbeResult> ProbeAsync(SshClient client, CancellationToken cancellationToken)
    {
        RemoteResult uid = await RunAsync(client, "id -u", cancellationToken);
        bool root = uid.ExitCode == 0 && uid.Output.Trim() == "0";

        RemoteResult rootlessResult = await RunAsync(
            client, "if [ -d /var/jb ]; then echo rootless; else echo rootful; fi", cancellationToken);
        bool rootless = rootlessResult.Output.Contains("rootless", StringComparison.OrdinalIgnoreCase);

        RemoteResult directoryResult = await RunAsync(
            client, "test -d \"" + DaemonDirectory + "\" && test -w \"" + DaemonDirectory + "\"; echo $?",
            cancellationToken);
        bool directoryWritable = directoryResult.Output.Trim() == "0";

        bool filesPresent = true;
        bool filesWritable = true;
        var states = new List<string>();
        foreach (string path in DaemonPaths)
        {
            RemoteResult present = await RunAsync(client, "test -f \"" + path + "\"; echo $?", cancellationToken);
            bool exists = present.Output.Trim() == "0";
            filesPresent &= exists;

            RemoteResult writable = await RunAsync(client, "test -w \"" + path + "\"; echo $?", cancellationToken);
            filesWritable &= writable.Output.Trim() == "0";

            RemoteResult state = await RunAsync(client, StateCommand(path), cancellationToken);
            states.Add(Path.GetFileName(path) + "=" + state.Output.Trim());
        }

        OtaLocalState localState = states.Any(s => s.EndsWith("=missing", StringComparison.OrdinalIgnoreCase))
            ? OtaLocalState.Unsupported
            : states.Any(s => s.EndsWith("=both", StringComparison.OrdinalIgnoreCase))
                ? OtaLocalState.Inconsistent
                : states.All(s => s.EndsWith("=original", StringComparison.OrdinalIgnoreCase))
                    ? OtaLocalState.NotBlocked
                    : states.All(s => s.EndsWith("=backup", StringComparison.OrdinalIgnoreCase))
                        ? OtaLocalState.Blocked
                        : OtaLocalState.Inconsistent;

        string detail =
            "SSH user id: " + uid.Output.Trim() +
            "\r\nJailbreak mode: " + (rootless ? "rootless (/var/jb present)" : "rootful") +
            "\r\nDaemon directory writable: " + directoryWritable +
            "\r\nDaemon plists present: " + filesPresent +
            "\r\nDaemon plists writable: " + filesWritable +
            "\r\nDaemon states: " + string.Join("; ", states);

        bool supported = root && !rootless && directoryWritable && filesPresent && filesWritable &&
                         localState is OtaLocalState.NotBlocked or OtaLocalState.Blocked;
        return new RemoteProbeResult(supported, localState, detail);
    }

    private async Task<string> RestoreBackupsAsync(SshClient client, List<string> renamed, CancellationToken cancellationToken)
    {
        var messages = new List<string>();
        var restored = new HashSet<string>(StringComparer.Ordinal);
        foreach (string path in renamed.AsEnumerable().Reverse())
        {
            try
            {
                RemoteResult move = await RunAsync(
                    client, "mv \"" + path + BackupSuffix + "\" \"" + path + "\"", cancellationToken);
                if (move.ExitCode == 0)
                {
                    restored.Add(path);
                    messages.Add(Path.GetFileName(path) + " restored");
                }
                else
                {
                    messages.Add(Path.GetFileName(path) + " rollback failed: " +
                                 (string.IsNullOrWhiteSpace(move.Error) ? move.Output : move.Error));
                }
            }
            catch (Exception error)
            {
                messages.Add(Path.GetFileName(path) + " rollback error: " + error.Message);
            }
        }

        // The daemons are unloaded before the files are renamed. If a rename fails, or the
        // rollback itself had to run, every original plist that exists must be loaded again.
        foreach (string path in DaemonPaths)
        {
            try
            {
                RemoteResult present = await RunAsync(
                    client, "test -f \"" + path + "\"; echo $?", cancellationToken);
                if (present.Output.Trim() != "0") continue;
                await RunAsync(client, "launchctl load -w \"" + path + "\" >/dev/null 2>&1 || true",
                    cancellationToken);
                if (!restored.Contains(path))
                    messages.Add(Path.GetFileName(path) + " reloaded");
            }
            catch (Exception error)
            {
                messages.Add(Path.GetFileName(path) + " reload error: " + error.Message);
            }
        }

        if (messages.Count == 0)
            return "No daemon files had been renamed and no daemon services needed reloading.";
        return "Rollback: " + string.Join("; ", messages) + ".";
    }

    private OtaAssessment BuildProbeAssessment(
        DeviceSession session,
        SupervisionState supervision,
        MdmEnrollmentState mdm,
        RemoteProbeResult probe,
        string deviceSummary)
    {
        bool mdmEnrolled = mdm == MdmEnrollmentState.Enrolled;
        bool supported = probe.Supported && !mdmEnrolled;
        bool canEnable = supported && probe.State == OtaLocalState.NotBlocked;
        bool canDisable = probe.State == OtaLocalState.Blocked;

        string headline;
        string summary;
        string mechanismTitle;
        string mechanismDetail;

        if (mdmEnrolled)
        {
            headline = probe.State == OtaLocalState.Blocked
                ? "Local OTA block is active; device is MDM-managed"
                : "Managed by MDM — local changes disabled";
            summary = "This device reports MDM enrollment. This app does not change update settings on a managed device.";
            mechanismTitle = "Local changes disabled";
            mechanismDetail =
                "The device reports MDM enrollment, so this app will not rename update daemons or apply local update controls. " +
                "Use the MDM/DDM service that owns the device for Apple update restrictions." +
                (probe.State == OtaLocalState.Blocked
                    ? " A local block is already active and can still be restored from this page."
                    : "");
        }
        else if (probe.State == OtaLocalState.Blocked)
        {
            headline = "OTA updates are blocked locally";
            summary = "The on-device update services are disabled. Updates can be restored at any time.";
            mechanismTitle = "Local daemon block active";
            mechanismDetail =
                "Both update daemon plists are in verified backup files and their services were unloaded. " +
                "Restore them from this page to re-enable the on-device update path. " +
                "A computer restore or DFU is not affected by this local block.";
        }
        else if (supported && probe.State == OtaLocalState.NotBlocked)
        {
            headline = "Local OTA block available";
            summary = "A rootful jailbroken device with writable update daemon plists was detected.";
            mechanismTitle = "Local daemon block (jailbreak-level)";
            mechanismDetail =
                "This renames and unloads com.apple.mobile.softwareupdated.plist and com.apple.softwareupdateservicesd.plist, " +
                "keeping verified backups. It is reversible from this page. It stops the on-device update services from running, " +
                "but it is not an Apple MDM/DDM restriction and a computer restore or DFU can still update the device.";
        }
        else if (probe.State == OtaLocalState.Inconsistent)
        {
            headline = "Update daemon state needs attention";
            summary = "One daemon is renamed and the other is not. No automatic change will be made.";
            mechanismTitle = "Not available";
            mechanismDetail =
                "The two update daemon plists are not in a complete, verified state. " +
                "Inspect the device manually and restart it before using this page.";
        }
        else
        {
            headline = "Local OTA block not supported";
            summary = "No verified local mechanism is available for this device.";
            mechanismTitle = "Not available";
            mechanismDetail =
                "The local mechanism requires a rootful jailbreak, an authenticated root SSH session, and writable " +
                "update daemon plists in /System/Library/LaunchDaemons. The app does not remount the system root.";
        }

        return BuildAssessment(
            headline, summary,
            mechanismDetail + "\r\n\r\n" + probe.Detail,
            deviceSummary, supervision, mdm, probe.State,
            sshAvailable: true, needsAuthentication: false, mechanismSupported: supported,
            canEnable: canEnable, canDisable: canDisable,
            mechanismTitle, mechanismDetail,
            BuildAppleControlDetail(supervision, mdm, session.HasDevice));
    }

    private static OtaAssessment BuildAssessment(
        string headline,
        string summary,
        string detail,
        string deviceSummary,
        SupervisionState supervision,
        MdmEnrollmentState mdm,
        OtaLocalState state,
        bool sshAvailable,
        bool needsAuthentication,
        bool mechanismSupported,
        bool canEnable,
        bool canDisable,
        string mechanismTitle,
        string mechanismDetail,
        string appleControlDetail) =>
        new(headline, summary, detail, deviceSummary, supervision, mdm, state,
            sshAvailable, needsAuthentication, mechanismSupported, canEnable, canDisable,
            mechanismTitle, mechanismDetail, appleControlDetail);

    private static string BuildDeviceSummary(DeviceSession session) =>
        session.HasDevice
            ? session.ModelName + " · " + session.ProductType + " · iOS " + session.IosVersion +
              (string.IsNullOrWhiteSpace(session.BuildVersion) ? "" : " (" + session.BuildVersion + ")")
            : "No device connected";

    private static string BuildAppleControlDetail(
        SupervisionState supervision, MdmEnrollmentState mdm, bool hasDevice)
    {
        string deviceState = !hasDevice
            ? "No device is connected."
            : mdm == MdmEnrollmentState.Enrolled
            ? "This device reports MDM enrollment. Its existing management settings are left untouched."
            : supervision == SupervisionState.Supervised
                ? "This device is supervised, but supervision alone does not let this application apply Apple update restrictions."
                : supervision == SupervisionState.NotSupervised
                    ? "This device is not supervised."
                    : "Supervision and MDM enrollment were not reported by the device.";

        return "Apple's automatic download, automatic install, and update deferral controls are declarative device-management settings. " +
               "They require supervision plus an MDM/DDM service; this application does not run an MDM service and does not fake supervision or profiles. " +
               "On iOS/iPadOS 18 and later, an MDM can set AutomaticActions.Download and InstallOSUpdates to AlwaysOff. " +
               "On iOS/iPadOS 27 and later, the older enforcedSoftwareUpdateDelay and forceDelayedSoftwareUpdates keys are replaced by declarative management. " +
               deviceState;
    }

    private static string StateCommand(string path) =>
        "if [ -f \"" + path + "\" ] && [ ! -e \"" + path + BackupSuffix + "\" ]; then echo original; " +
        "elif [ ! -e \"" + path + "\" ] && [ -f \"" + path + BackupSuffix + "\" ]; then echo backup; " +
        "elif [ -f \"" + path + "\" ] && [ -f \"" + path + BackupSuffix + "\" ]; then echo both; " +
        "else echo missing; fi";

    private static Task<RemoteResult> RunAsync(SshClient client, string command, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using SshCommand sshCommand = client.CreateCommand(command);
            sshCommand.CommandTimeout = TimeSpan.FromSeconds(25);
            string output = sshCommand.Execute();
            return new RemoteResult(sshCommand.ExitStatus ?? -1, output.Trim(), sshCommand.Error.Trim());
        }, cancellationToken);
}
