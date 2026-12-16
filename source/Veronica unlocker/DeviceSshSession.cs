using Renci.SshNet;
using Renci.SshNet.Common;

namespace VeronicaUnlocker;

internal enum SshConnectionStatus { Available, AuthenticationFailed, Unavailable, Cancelled }
internal sealed record SshConnectionResult(SshConnectionStatus Status, string Detail = "");

internal static class DeviceSshSession
{
    private const string DefaultPassword = "alpine";
    private static string sessionPassword = DefaultPassword;

    internal static SshClient CreateSshClient(int localPort = 2222, string? passwordOverride = null)
    {
        var client = new SshClient("127.0.0.1", localPort, "root",
            passwordOverride ?? Volatile.Read(ref sessionPassword));
        client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(5);
        return client;
    }

    internal static ScpClient CreateScpClient(int localPort = 2222) =>
        new("127.0.0.1", localPort, "root", Volatile.Read(ref sessionPassword), RemotePathTransformation.ShellQuote);

    internal static void ResetPassword() => Volatile.Write(ref sessionPassword, DefaultPassword);

    internal static SshConnectionResult CheckConnection(string? passwordOverride = null)
    {
        try
        {
            using SshClient client = CreateSshClient(passwordOverride: passwordOverride);
            client.Connect();
            return client.IsConnected
                ? new(SshConnectionStatus.Available)
                : new(SshConnectionStatus.Unavailable, "The SSH session did not connect. Check the USB connection and the device SSH service.");
        }
        catch (SshAuthenticationException)
        {
            return new(SshConnectionStatus.AuthenticationFailed, "The device rejected the SSH password.");
        }
        catch (Exception error)
        {
            return new(SshConnectionStatus.Unavailable,
                "Cannot reach the device SSH service. Check the USB connection and that the jailbreak SSH service is running.\r\n" +
                error.GetType().Name + ": " + error.Message);
        }
    }

    internal static async Task<SshConnectionResult> AuthenticateAsync(Func<Task<string?>> requestPassword,
        Func<string?, Task<SshConnectionResult>>? checkConnection = null)
    {
        checkConnection ??= password => Task.Run(() => CheckConnection(password));
        SshConnectionResult result = await checkConnection(null);
        while (result.Status == SshConnectionStatus.AuthenticationFailed)
        {
            string? password = await requestPassword();
            if (password == null)
                return new(SshConnectionStatus.Cancelled, "SSH password entry was cancelled. No device sequence was started.");
            if (password.Length == 0) continue;

            result = await checkConnection(password);
            // Only a verified password is reused by subsequent SSH/SCP sessions.
            if (result.Status == SshConnectionStatus.Available)
                Volatile.Write(ref sessionPassword, password);
        }
        return result;
    }

    internal static Task<SshConnectionResult> AuthenticateAsync(Func<string?> requestPassword,
        Func<string?, Task<SshConnectionResult>>? checkConnection = null) =>
        AuthenticateAsync(() => Task.FromResult(requestPassword()), checkConnection);
}
