namespace VeronicaUnlocker;

internal sealed record RemoteProbe(int? ExitCode, string Error = "", string Output = "");
internal sealed record CompatibilityResult(bool Ready, string Detail);

internal static class RootlessPreflight
{
    internal const string CacheDirectory = "/private/var/containers/Shared/SystemGroup/systemgroup.com.apple.mobilegestaltcache/Library/Caches/";
    internal const string Palera1nFlagsCommand = "p1ctl palera1n_flags -s";

    // Read-only prerequisite checks. No root remount, permission changes or file creation.
    internal static CompatibilityResult CheckCurrentEnvironment(Func<string, RemoteProbe> run)
    {
        RemoteProbe bootstrap = run("test -d /var/jb");
        if (bootstrap.ExitCode == 0) return CheckRuntimeAndCache(run, requireRootless: true);
        if (bootstrap.ExitCode != 1) return new(false, "Cannot identify jailbreak environment: " + bootstrap.Error);

        // palera1n supplies SSH and binpack utilities before installing a package
        // manager. Neither dpkg nor a writable / is used by this data-volume path.
        RemoteProbe bootFlags = run(Palera1nFlagsCommand);
        if (bootFlags.ExitCode == 0)
        {
            string[] flags = bootFlags.Output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (!flags.Contains("palerain_option_rootful") || flags.Contains("palerain_option_rootless"))
                return new(false, "palera1n did not confirm a Rootful session, and /var/jb is unavailable. No device-data commands were started.");
            string[] unavailableModes = { "palerain_option_setup_rootful", "palerain_option_setup_rootful_forced",
                "palerain_option_clean_fakefs", "palerain_option_force_revert", "palerain_option_safemode", "palerain_option_failure" };
            string? unavailableMode = flags.FirstOrDefault(unavailableModes.Contains);
            if (unavailableMode != null)
                return new(false, "palera1n reports an unavailable operating mode: " + unavailableMode + ". No device-data commands were started.");
            CompatibilityResult prerequisites = CheckRuntimeAndCache(run, requireRootless: false);
            return prerequisites.Ready
                ? new(true, "Rootful mode confirmed by palera1n; required commands and data-cache prerequisites passed. System root was not remounted. Activation compatibility remains unverified.")
                : prerequisites;
        }
        if (bootFlags.ExitCode != 127)
            return new(false, "Could not read palera1n boot flags (exit " + bootFlags.ExitCode + "): " + bootFlags.Error + " " + bootFlags.Output);

        // Retain support for older rootful bootstraps without p1ctl. Only use this
        // fallback when the command is missing, never when its query failed.
        RemoteProbe packages = run("test -x /usr/bin/dpkg");
        RemoteProbe mounts = run("mount");
        string? root = mounts.Output.Split('\n').FirstOrDefault(line => line.Contains(" on / ("));
        if (packages.ExitCode != 0 || mounts.ExitCode != 0 || root == null ||
            root.Contains("read-only", StringComparison.OrdinalIgnoreCase) || root.Contains("rdonly", StringComparison.OrdinalIgnoreCase))
            return new(false, "SSH is available, but rootful prerequisites are incomplete or unconfirmed. " +
                "Root mount: " + (root?.Trim() ?? "unavailable") + ". " +
                "/usr/bin/dpkg executable: " + (packages.ExitCode == 0 ? "present" : "absent or inaccessible") + ". " +
                "Verify the palera1n Loader/bootstrap and boot mode before retrying. " +
                "No cache changes were started. " + mounts.Error);
        CompatibilityResult cache = CheckRuntimeAndCache(run, requireRootless: false);
        return cache.Ready ? new(true, "Rootful environment detected; cache prerequisites passed. Helper and activation compatibility remain unverified.") : cache;
    }

    private static CompatibilityResult CheckRuntimeAndCache(Func<string, RemoteProbe> run, bool requireRootless)
    {
        foreach (string utility in new[] { "launchctl", "uicache", "chmod", "mkdir", "mv", "rm", "sync", "stat" })
        {
            RemoteProbe command = run("command -v " + utility + " >/dev/null 2>&1");
            if (command.ExitCode != 0)
                return new(false, "Required device command '" + utility + "' is unavailable or could not be checked. No device-data commands were started. " + command.Error);
        }
        return Check(run, requireRootless);
    }

    internal static CompatibilityResult Check(Func<string, RemoteProbe> run, bool requireRootless = true)
    {
        var checks = new[]
        {
            ("test -d /var/jb", "The rootless bootstrap /var/jb is unavailable. This profile requires an active rootless environment."),
            ($"test -d '{CacheDirectory}'", "The expected MobileGestalt cache directory is missing. Its location must be verified for this device."),
            ($"test -w '{CacheDirectory}'", "The current session cannot write to the required data cache directory. No permission override was attempted.")
        };
        foreach (var (command, message) in checks)
        {
            if (!requireRootless && command == "test -d /var/jb") continue;
            RemoteProbe response = run(command);
            if (response.ExitCode != 0)
                return new(false, message + (string.IsNullOrWhiteSpace(response.Error) ? "" : " " + response.Error.Trim()));
        }
        string cacheFile = CacheDirectory + "com.apple.MobileGestalt.plist";
        RemoteProbe file = run($"test -f '{cacheFile}'");
        if (file.ExitCode != 0) return new(false, "The required cache file is unavailable. No device-data commands were started.");
        RemoteProbe metadata = run($"stat -f '%Sf' '{cacheFile}'");
        if (metadata.ExitCode != 0 || string.IsNullOrWhiteSpace(metadata.Output))
            return new(false, "The cache file protection flags could not be verified. " + metadata.Error);
        string[] flags = metadata.Output.Trim().ToLowerInvariant()
            .Split(new[] { ',', ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        string[] protectedFlags = { "uchg", "schg", "uappnd", "sappnd", "restricted", "sunlnk" };
        string? protection = flags.FirstOrDefault(protectedFlags.Contains);
        if (protection != null)
            return new(false, $"The cache file has protection flag '{protection}'. This profile does not remove that protection. The sequence stopped before cleanup or file changes.");
        return new(true, "Data-cache prerequisites and file protection flags checked. System root was not remounted; activation compatibility is unverified.");
    }
}
