using System.Text.RegularExpressions;
using System.Xml.Linq;
using Renci.SshNet.Common;

namespace VeronicaUnlocker;

internal enum SkipSetupStatus
{
    NotRun,
    NotApplied,
    AppliedVerified,
    AppliedUnverified
}

internal sealed record SkipSetupResult(SkipSetupStatus Status, string Detail)
{
    internal bool Applied => Status is SkipSetupStatus.AppliedVerified or SkipSetupStatus.AppliedUnverified;
    internal bool Verified => Status == SkipSetupStatus.AppliedVerified;
}

internal static class SkipSetupService
{
    internal const string ManagedPath = "/private/var/Managed Preferences/mobile/com.apple.purplebuddy.plist";
    internal const string CloudPath = "/private/var/containers/Shared/SystemGroup/systemgroup.com.apple.configurationprofiles/Library/ConfigurationProfiles/CloudConfigurationDetails.plist";
    internal const string AppliedUnverifiedStatus = "Activation completed. Skip Setup Assistant was applied; could not verify afterward (device may still be restarting).";
    private sealed record PlannedFile(string Path, byte[]? Original, byte[] Updated, string Owner, string Mode, string Staged);

    internal static async Task<SkipSetupResult> RunAsync(bool enabled, bool activationVerified, Func<Task<string>> readActivation,
        Func<INotificationRemote>? openRemote = null, Func<Task>? delay = null,
        string? workRoot = null, Func<byte[], string, string, Task<XDocument>>? decode = null, int attempts = 25,
        int connectionAttempts = 3)
    {
        if (!enabled) return new(SkipSetupStatus.NotRun, "Skip setup is disabled.");
        if (!activationVerified)
            return new(SkipSetupStatus.NotRun, "Skip setup was not run because activation was not verified. Finish setup manually.");
        openRemote ??= () => new NotificationRemote();
        delay ??= () => Task.Delay(2000);
        var codec = new SetupPlistCodec(Path.Combine(AppContext.BaseDirectory, "lib"));
        decode ??= codec.DecodeAsync;
        string directory = Path.Combine(workRoot ?? Path.Combine(AppContext.BaseDirectory, "work", "skipsetup"), Guid.NewGuid().ToString("N"));
        var planned = new List<PlannedFile>();
        var committed = new List<PlannedFile>();
        bool restartRequested = false;
        string before = "";
        try
        {
            if (!string.Equals(await readActivation(), "Activated", StringComparison.OrdinalIgnoreCase))
                return new(SkipSetupStatus.NotApplied, "Skip setup stopped because the device does not currently report Activated. Finish setup manually.");
            Directory.CreateDirectory(directory);
            using (var remote = openRemote())
            {
                before = CompletionNotification.ReadSpringBoardIdentity(remote);
                // Prepare both files completely before replacing either live preference file.
                foreach (var (path, cloud, name) in new[] { (ManagedPath, false, "purplebuddy"), (CloudPath, true, "cloud-configuration") })
                {
                    Require(remote, $"test ! -L '{path}'", "A setup preference file is a symbolic link.");
                    Require(remote, $"test ! -e '{path}' || test -f '{path}'", "A setup preference path is not a regular file.");
                    RemoteProbe exists = remote.Run($"test -f '{path}'");
                    if (exists.ExitCode != 0 && exists.ExitCode != 1) throw new IOException("Cannot inspect setup preferences.");
                    byte[]? original = exists.ExitCode == 0 ? remote.Download(path) : null;
                    XDocument document = original == null ? SetupPreferences.Empty() : await decode(original, directory, name);
                    string owner = "501:501", mode = "644";
                    if (original != null)
                    {
                        RemoteProbe metadata = remote.Run($"stat -f '%u:%g %Lp' '{path}'");
                        Match match = Regex.Match(metadata.Output.Trim(), @"\A(\d+:\d+) ([0-7]{3,4})\z");
                        if (metadata.ExitCode != 0 || !match.Success) throw new IOException("Cannot preserve setup preference ownership or permissions.");
                        owner = match.Groups[1].Value;
                        mode = match.Groups[2].Value;
                        await File.WriteAllBytesAsync(Path.Combine(directory, name + ".original.plist"), original);
                    }
                    planned.Add(new(path, original, SetupPreferences.Update(document, cloud), owner, mode, path + ".veronica-" + Guid.NewGuid().ToString("N")));
                }
                // The system group must already exist; only create the optional managed-preferences directory.
                Require(remote, $"test -d '{CloudPath[..CloudPath.LastIndexOf('/')]}'", "The setup configuration directory is unavailable.");
                Require(remote, "command -v launchctl >/dev/null && command -v sync >/dev/null", "The required userspace restart tools are unavailable.");
                await File.WriteAllLinesAsync(Path.Combine(directory, "backup-paths.txt"), planned.Select(p => p.Path + (p.Original == null ? " (previously absent)" : " (original saved)")));
                SequenceDiagnostics.Write("Skip setup original preferences: " + directory);
                Require(remote, "mkdir -p '/private/var/Managed Preferences/mobile'", "Cannot prepare managed setup preferences.");
                foreach (PlannedFile file in planned)
                {
                    remote.Upload(file.Staged, file.Updated);
                    if (!remote.Download(file.Staged).AsSpan().SequenceEqual(file.Updated)) throw new IOException("Setup preference upload verification failed.");
                    Require(remote, $"chown {file.Owner} '{file.Staged}' && chmod {file.Mode} '{file.Staged}'", "Cannot preserve setup preference metadata.");
                }
                if (!string.Equals(await readActivation(), "Activated", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Activation could not be confirmed immediately before applying Skip setup.");
                foreach (PlannedFile file in planned)
                {
                    RemoteProbe exists = remote.Run($"test -f '{file.Path}'");
                    if (file.Original == null ? exists.ExitCode != 1 : exists.ExitCode != 0 ||
                        !remote.Download(file.Path).AsSpan().SequenceEqual(file.Original))
                        throw new IOException("Setup preferences changed while preparing Skip setup. No further files were replaced.");
                    committed.Add(file);
                    Require(remote, $"mv -f '{file.Staged}' '{file.Path}'", "Cannot apply setup preferences.");
                }
                Require(remote, "sync", "Cannot flush setup preferences.");
                try
                {
                    Require(remote, "launchctl reboot userspace", "The userspace restart request failed.");
                    restartRequested = true;
                }
                catch (SshConnectionException) { restartRequested = true; }
                catch (SshOperationTimeoutException) { restartRequested = true; }
            }

            // The preferences are committed and the userspace restart has been
            // requested, so Skip Setup was applied. The checks below are only a
            // best-effort confirmation: failing to connect to the device after
            // the restart must never be reported as Skip Setup not being applied.
            int stable = 0;
            string last = "The device did not return with completed setup.";
            for (int attempt = 0; attempt < attempts; attempt++)
            {
                await delay();
                try
                {
                    if (!string.Equals(await readActivation(), "Activated", StringComparison.OrdinalIgnoreCase)) { stable = 0; continue; }
                    (INotificationRemote? remote, string connectError) = await OpenVerificationRemoteAsync(openRemote, delay, connectionAttempts);
                    if (remote == null)
                    {
                        // The verification connection stayed refused/unreachable after the retries.
                        stable = 0;
                        last = connectError;
                        break;
                    }
                    using (remote)
                    {
                        string identity = CompletionNotification.ReadSpringBoardIdentity(remote);
                        RemoteProbe processes = remote.Run("ps -A -o pid=,comm=");
                        if (identity == before || processes.ExitCode != 0 || SetupIsRunning(processes.Output) ||
                            !Regex.IsMatch(processes.Output, @"(?m)^\s*[1-9][0-9]*\s+(?:\S*/)?SpringBoard\s*$")) { stable = 0; continue; }
                        XDocument preferences = await decode(remote.Download(ManagedPath), directory, "verified-purplebuddy");
                        if (!SetupPreferences.Completed(preferences)) { stable = 0; continue; }
                        if (++stable >= 2)
                            return new(SkipSetupStatus.AppliedVerified, "Skip setup completed. Setup Assistant is closed and the Home screen is ready.");
                    }
                }
                catch (Exception error) { stable = 0; last = error.Message; }
            }
            return new(SkipSetupStatus.AppliedUnverified,
                "Skip Setup Assistant was applied, but the post-operation verification could not confirm it (the device may still be restarting). " + last + " Original preferences: " + directory);
        }
        catch (Exception error)
        {
            string rollback = "";
            if (!restartRequested && committed.Count > 0)
            {
                try
                {
                    using var remote = openRemote();
                    foreach (PlannedFile file in committed.AsEnumerable().Reverse())
                    {
                        if (file.Original == null) Require(remote, $"rm -f '{file.Path}'", "Cannot remove a newly created setup preference file.");
                        else
                        {
                            remote.Upload(file.Staged, file.Original);
                            if (!remote.Download(file.Staged).AsSpan().SequenceEqual(file.Original))
                                throw new IOException("Original setup preference upload verification failed.");
                            Require(remote, $"chown {file.Owner} '{file.Staged}' && chmod {file.Mode} '{file.Staged}' && mv -f '{file.Staged}' '{file.Path}'", "Cannot restore original setup preferences.");
                        }
                    }
                    rollback = " Original preferences were restored.";
                }
                catch (Exception restoreError) { rollback = " Restore failed: " + restoreError.Message + ". Backups: " + directory; }
            }
            return new(SkipSetupStatus.NotApplied, "Skip setup did not complete: " + error.Message + rollback + " Finish setup manually.");
        }
        finally
        {
            if (planned.Count > 0 && !restartRequested)
            {
                try
                {
                    using var remote = openRemote();
                    foreach (PlannedFile file in planned) remote.Run($"rm -f '{file.Staged}'");
                }
                catch { }
            }
        }
    }

    /// <summary>
    /// Opens the SSH verification connection. Right after Skip Setup requests the
    /// userspace restart the device may still be restarting, so a refused or
    /// unreachable connection is retried a few times (waiting <paramref name="delay"/>
    /// between tries) before the post-operation verification gives up.
    /// </summary>
    private static async Task<(INotificationRemote? Remote, string Error)> OpenVerificationRemoteAsync(
        Func<INotificationRemote> openRemote, Func<Task> delay, int connectionAttempts)
    {
        string last = "The verification connection could not be opened.";
        int tries = Math.Max(1, connectionAttempts);
        for (int attempt = 1; attempt <= tries; attempt++)
        {
            try
            {
                return (openRemote(), "");
            }
            catch (Exception error)
            {
                last = error.Message;
                if (attempt < tries) await delay();
            }
        }
        return (null, last);
    }

    internal static bool SetupIsRunning(string listing) => listing.Split('\n').Any(line =>
    {
        string[] fields = line.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 2 || !int.TryParse(fields[0], out int pid) || pid <= 0) return false;
        string executable = fields[1].Trim();
        string name = executable[(executable.LastIndexOf('/') + 1)..];
        return name is "Setup" or "SetupAssistant";
    });

    private static void Require(INotificationRemote remote, string command, string message)
    {
        RemoteProbe result = remote.Run(command);
        if (result.ExitCode != 0) throw new IOException(message + " " + result.Error.Trim());
    }
}
