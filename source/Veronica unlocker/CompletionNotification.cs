using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Renci.SshNet;

namespace VeronicaUnlocker;

internal interface INotificationRemote : IDisposable
{
    RemoteProbe Run(string command);
    void Upload(string path, byte[] bytes);
    byte[] Download(string path);
}

internal sealed class NotificationRemote : INotificationRemote
{
    private readonly SshClient ssh;
    private readonly ScpClient scp;

    internal NotificationRemote(int localPort = 2222)
    {
        ssh = DeviceSshSession.CreateSshClient(localPort);
        scp = DeviceSshSession.CreateScpClient(localPort);
        try
        {
            ssh.ConnectionInfo.Timeout = TimeSpan.FromSeconds(4);
            scp.ConnectionInfo.Timeout = TimeSpan.FromSeconds(4);
            scp.OperationTimeout = TimeSpan.FromSeconds(10);
            ssh.Connect();
            scp.Connect();
        }
        catch { Dispose(); throw; }
    }

    public RemoteProbe Run(string text)
    {
        using var command = ssh.CreateCommand(text);
        command.CommandTimeout = TimeSpan.FromSeconds(5);
        command.Execute();
        return new(command.ExitStatus, command.Error, command.Result);
    }
    public void Upload(string path, byte[] bytes)
    {
        using var input = new MemoryStream(bytes, writable: false);
        scp.Upload(input, path);
    }
    public byte[] Download(string path)
    {
        using var output = new MemoryStream();
        scp.Download(path, output);
        return output.ToArray();
    }
    public void Dispose() { scp.Dispose(); ssh.Dispose(); }
}

internal sealed record CompletionTicket(string Token, string SpringBoardBefore, bool TweakInstalled);
internal sealed record CompletionNoticeResult(bool SuccessVerified, bool AlertSubmitted, string Detail, bool AlertAcknowledged = false);

internal static class CompletionNotification
{
    internal const string CodeDirectory = "/private/var/db/veronicaunlocker";
    internal const string StateDirectory = "/private/var/mobile/Library/VeronicaUnlocker";
    internal static readonly Func<INotificationRemote> OpenRemote = () => new NotificationRemote();

    internal static byte[] Asset(string name)
    {
        using Stream resource = typeof(CompletionNotification).Assembly.GetManifestResourceStream("Veronica.Notification." + name)
            ?? throw new FileNotFoundException("The embedded iPhone notification payload is missing: " + name);
        using var output = new MemoryStream();
        resource.CopyTo(output);
        return output.ToArray();
    }

    internal static CompletionTicket Prepare(INotificationRemote remote)
    {
        // Read embedded assets and process identity before any device-data stage.
        byte[] library = Asset("dylib"), host = Asset("host"), filter = Asset("filter");
        string identity = ReadSpringBoardIdentity(remote);
        string token = Guid.NewGuid().ToString("N");
        Require(remote, $"mkdir -p '{CodeDirectory}' '{StateDirectory}'");
        Require(remote, $"chown root:wheel '{CodeDirectory}' && chmod 755 '{CodeDirectory}'");
        Require(remote, $"chown root:mobile '{StateDirectory}' && chmod 770 '{StateDirectory}'");
        Require(remote, $"rm -f '{StateDirectory}/pending'");
        UploadVerified(remote, CodeDirectory + "/VeronicaCompletion.dylib", library);
        UploadVerified(remote, CodeDirectory + "/VeronicaAlertHost", host);
        Require(remote, $"chmod 644 '{CodeDirectory}/VeronicaCompletion.dylib' && chmod 755 '{CodeDirectory}/VeronicaAlertHost'");
        bool installed = false;
        foreach (string directory in new[] { "/var/jb/Library/MobileSubstrate/DynamicLibraries", "/Library/MobileSubstrate/DynamicLibraries" })
        {
            if (remote.Run($"test -d '{directory}' && test -w '{directory}'").ExitCode != 0) continue;
            UploadVerified(remote, directory + "/VeronicaCompletion.dylib", library);
            UploadVerified(remote, directory + "/VeronicaCompletion.plist", filter);
            Require(remote, $"chmod 644 '{directory}/VeronicaCompletion.dylib' '{directory}/VeronicaCompletion.plist'");
            installed = true;
            break;
        }
        // Nothing is armed here. The PC creates pending only after a different
        // SpringBoard process is observed AND the device reports Activated.
        return new(token, identity, installed);
    }

    internal static string ReadSpringBoardIdentity(INotificationRemote remote)
    {
        RemoteProbe pid = remote.Run("pgrep -x SpringBoard");
        string value = pid.Output.Trim();
        if (pid.ExitCode != 0 || !int.TryParse(value, out int number) || number <= 0)
        {
            // palera1n's minimal SSH environment includes ps but may not include
            // pgrep. Match the executable name, never arbitrary command text.
            RemoteProbe processes = remote.Run("ps -A -o pid=,comm=");
            int[] matches = processes.ExitCode == 0 ? SpringBoardPids(processes.Output) : Array.Empty<int>();
            if (matches.Length != 1)
                throw new IOException("SpringBoard process identity is unavailable. pgrep exit: " + pid.ExitCode +
                    "; ps exit: " + processes.ExitCode + "; matching processes: " + matches.Length + ". " +
                    pid.Error.Trim() + " " + processes.Error.Trim());
            number = matches[0];
            value = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        RemoteProbe started = remote.Run("ps -p " + number + " -o lstart=");
        if (started.ExitCode != 0 || string.IsNullOrWhiteSpace(started.Output))
            throw new IOException("SpringBoard process start time is unavailable.");
        return value + "|" + started.Output.Trim();
    }

    private static int[] SpringBoardPids(string listing)
    {
        var matches = new HashSet<int>();
        foreach (string line in listing.Split('\n'))
        {
            string[] fields = line.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length != 2 || !int.TryParse(fields[0], out int pid) || pid <= 0) continue;
            string executable = fields[1].Trim();
            if (executable.Any(char.IsWhiteSpace) || (!executable.StartsWith('/') && executable != "SpringBoard")) continue;
            string name = executable[(executable.LastIndexOf('/') + 1)..];
            if (name.Equals("SpringBoard", StringComparison.Ordinal)) matches.Add(pid);
        }
        return matches.ToArray();
    }

    internal static bool CanAnnounce(CompletionTicket ticket, string identity, string activation) =>
        !string.IsNullOrWhiteSpace(identity) && identity != ticket.SpringBoardBefore &&
        activation.Equals("Activated", StringComparison.OrdinalIgnoreCase);

    internal static void Arm(INotificationRemote remote, CompletionTicket ticket, string identity, string activation)
    {
        if (!CanAnnounce(ticket, identity, activation))
            throw new InvalidOperationException("Success notification requires a verified userspace restart and Activated state.");
        PublishEvent(remote, ticket);
    }

    private static void PublishEvent(INotificationRemote remote, CompletionTicket ticket)
    {
        ValidateToken(ticket.Token);
        string staged = StateDirectory + "/" + ticket.Token + ".pending";
        UploadVerified(remote, staged, Encoding.ASCII.GetBytes(ticket.Token));
        Require(remote, $"chown root:mobile '{staged}' && chmod 660 '{staged}' && mv -f '{staged}' '{StateDirectory}/pending'");
    }

    internal static string HostJob(CompletionTicket ticket)
    {
        ValidateToken(ticket.Token);
        return new XDocument(new XElement("plist", new XAttribute("version", "1.0"), new XElement("dict",
            new XElement("key", "Label"), new XElement("string", "dev.veronicaunlocker.completion." + ticket.Token),
            new XElement("key", "ProgramArguments"), new XElement("array",
                new XElement("string", CodeDirectory + "/VeronicaAlertHost"),
                new XElement("string", CodeDirectory + "/VeronicaCompletion.dylib"), new XElement("string", ticket.Token)),
            new XElement("key", "RunAtLoad"), new XElement("true"),
            new XElement("key", "KeepAlive"), new XElement("false"),
            new XElement("key", "LaunchOnlyOnce"), new XElement("true"),
            new XElement("key", "UserName"), new XElement("string", "root"),
            new XElement("key", "StandardOutPath"), new XElement("string", StateDirectory + "/" + ticket.Token + ".stdout"),
            new XElement("key", "StandardErrorPath"), new XElement("string", StateDirectory + "/" + ticket.Token + ".stderr"),
            new XElement("key", "ProcessType"), new XElement("string", "Interactive")))).ToString();
    }

    internal static async Task<CompletionNoticeResult> CompleteAsync(CompletionTicket ticket, Func<Task<string>> readActivation,
        string? activationBefore = null, Func<INotificationRemote>? openRemote = null, Func<Task>? delay = null,
        int attempts = 30)
    {
        openRemote ??= OpenRemote;
        delay ??= () => Task.Delay(2000);
        bool activationWasActive = string.Equals(activationBefore?.Trim(), "Activated", StringComparison.OrdinalIgnoreCase);
        string lastError = "The device did not return with a verified userspace restart and Activated state.";
        bool successVerified = false;
        bool activationVerified = false;
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            await delay();
            try
            {
                string activation = await readActivation();
                if (activation.Equals("Activated", StringComparison.OrdinalIgnoreCase))
                    activationVerified = true;
                string identity = await Task.Run(() => { using var remote = openRemote(); return ReadSpringBoardIdentity(remote); });
                if (!CanAnnounce(ticket, identity, activation)) continue;
                successVerified = true;
                return await Task.Run(async () =>
                {
                    using var remote = openRemote();
                    Arm(remote, ticket, identity, activation);
                    for (int wait = 0; wait < (ticket.TweakInstalled ? 6 : 0); wait++)
                    {
                        if (WasSubmitted(remote, ticket)) return await WaitForAcknowledgement(remote, ticket, true, delay);
                        await delay();
                    }
                    RemoteProbe boot = StartHost(remote, ticket);
                    if (boot.ExitCode != 0)
                        return new CompletionNoticeResult(true, false, "The operation was verified, but the iPhone alert host could not start: " + boot.Error);
                    for (int wait = 0; wait < 10; wait++)
                    {
                        await delay();
                        if (WasSubmitted(remote, ticket)) return await WaitForAcknowledgement(remote, ticket, true, delay);
                    }
                    RemoteProbe error = remote.Run($"cat '{StateDirectory}/{ticket.Token}.error'");
                    return new CompletionNoticeResult(true, false, "The operation was verified, but iPhone alert delivery is unconfirmed. " + error.Output.Trim());
                });
            }
            catch (Exception error)
            {
                lastError = error.Message;
                if (successVerified) return new(true, false, "The operation was verified, but iPhone alert delivery failed: " + lastError);
            }
        }

        // The alert is an optional extra. If activation changed from a
        // non-Activated state to Activated, report that success honestly even
        // when SSH never returned or the alert payload could not be armed.
        if (activationVerified && !activationWasActive)
        {
            return new(true, false,
                "Activation was verified from the device state, but the iPhone alert could not be delivered. " + lastError);
        }
        if (activationVerified)
        {
            return new(false, false,
                "The device was already activated before the sequence, and the completion alert could not be verified. " +
                lastError);
        }
        return new(false, false, "Success could not be verified after the restart. " + lastError);
    }

    /// <summary>
    /// Verifies activation without the iPhone alert payload. This keeps the
    /// activation result honest when SSH notification preparation is unavailable
    /// (for example, on an A5/A6 device or a rootless setup without a writable
    /// MobileSubstrate directory).
    /// </summary>
    internal static async Task<CompletionNoticeResult> VerifyActivationAsync(Func<Task<string>> readActivation,
        Func<Task>? delay = null, int attempts = 30, string? alertUnavailableReason = null)
    {
        delay ??= () => Task.Delay(2000);
        string last = "The device did not report Activated.";
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            await delay();
            try
            {
                string activation = await readActivation();
                if (activation.Equals("Activated", StringComparison.OrdinalIgnoreCase))
                {
                    string detail = "Activation was verified from the device state.";
                    if (!string.IsNullOrWhiteSpace(alertUnavailableReason))
                        detail += " The iPhone completion alert was unavailable: " + alertUnavailableReason;
                    return new(true, false, detail);
                }
                last = "Last device state: " + activation + ".";
            }
            catch (Exception error)
            {
                last = error.Message;
            }
        }
        return new(false, false, "Activation could not be verified after the sequence. " + last);
    }

    internal static async Task<CompletionNoticeResult> SendTestAsync(Func<INotificationRemote>? openRemote = null, Func<Task>? delay = null)
    {
        openRemote ??= OpenRemote;
        delay ??= () => Task.Delay(2000);
        using var remote = openRemote();
        CompletionTicket ticket = Prepare(remote);
        string testPath = StateDirectory + "/" + ticket.Token + ".test";
        UploadVerified(remote, testPath, Encoding.ASCII.GetBytes(ticket.Token));
        Require(remote, $"chown root:mobile '{testPath}' && chmod 660 '{testPath}'");
        PublishEvent(remote, ticket);
        RemoteProbe boot = StartHost(remote, ticket);
        if (boot.ExitCode != 0) return new(false, false, "Test alert host failed to start: " + boot.Error);
        for (int wait = 0; wait < 10; wait++)
        {
            await delay();
            if (WasSubmitted(remote, ticket)) return await WaitForAcknowledgement(remote, ticket, false, delay);
        }
        RemoteProbe error = remote.Run($"cat '{StateDirectory}/{ticket.Token}.error'");
        return new(false, false, "Test alert submission failed. " + error.Output.Trim());
    }

    private static RemoteProbe StartHost(INotificationRemote remote, CompletionTicket ticket)
    {
        string jobPath = CodeDirectory + "/alert-" + ticket.Token + ".plist";
        UploadVerified(remote, jobPath, Encoding.UTF8.GetBytes(HostJob(ticket)));
        Require(remote, $"chmod 644 '{jobPath}'");
        return remote.Run($"launchctl bootstrap system '{jobPath}'");
    }

    private static async Task<CompletionNoticeResult> WaitForAcknowledgement(INotificationRemote remote, CompletionTicket ticket, bool successVerified, Func<Task> delay)
    {
        for (int wait = 0; wait < 15; wait++)
        {
            RemoteProbe acknowledgement = remote.Run($"cat '{StateDirectory}/{ticket.Token}.ack'");
            if (acknowledgement.ExitCode == 0 && acknowledgement.Output.Trim() == ticket.Token)
                return new(successVerified, true, "The iPhone alert was confirmed by pressing OK.", true);
            RemoteProbe error = remote.Run($"cat '{StateDirectory}/{ticket.Token}.error'");
            if (error.ExitCode == 0 && !string.IsNullOrWhiteSpace(error.Output))
                return new(successVerified, true, "The iPhone alert was not confirmed. System response: " + error.Output.Trim());
            await delay();
        }
        return new(successVerified, true, "The alert request was submitted. Its on-screen display is unconfirmed; tap OK on the iPhone if it appears.");
    }

    private static bool WasSubmitted(INotificationRemote remote, CompletionTicket ticket)
    {
        RemoteProbe marker = remote.Run($"cat '{StateDirectory}/{ticket.Token}.submitted'");
        return marker.ExitCode == 0 && marker.Output.Trim() == ticket.Token;
    }
    private static void ValidateToken(string token)
    {
        if (!Guid.TryParseExact(token, "N", out _) || token != token.ToLowerInvariant())
            throw new ArgumentException("Invalid notification token.");
    }
    private static void UploadVerified(INotificationRemote remote, string path, byte[] bytes)
    {
        remote.Upload(path, bytes);
        if (!SHA256.HashData(bytes).AsSpan().SequenceEqual(SHA256.HashData(remote.Download(path))))
            throw new IOException("Notification payload read-back verification failed: " + path);
    }
    private static void Require(INotificationRemote remote, string command)
    {
        RemoteProbe result = remote.Run(command);
        if (result.ExitCode != 0) throw new IOException("Notification preparation failed: " + result.Error + " " + result.Output);
    }
}
