using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace VeronicaUnlocker.Devices.A5A6;

internal sealed record A5A6Progress(int Percent, string Status);

internal sealed record A5A6ActivationResult(bool Success, bool AlreadyActivated, string Message, string Detail,
    bool SkipSetupRequested = false, bool SkipSetupApplied = false, bool SkipSetupConfirmed = false);

internal sealed class A5A6ActivationException(string message) : Exception(message);

/// <summary>
/// Owns one complete A5/A6 activation run. The flow mirrors the working Python
/// tool: pair, verify support and activation state, clear Downloads, upload the
/// fake media database, restart, wait, and check ShouldHactivate up to 5 times.
/// </summary>
internal sealed class A5A6ActivationRunner(string libPath, IDeviceToolRunner runner)
{
    private const int MaximumAttempts = 5;
    private static readonly TimeSpan ReconnectTimeout = TimeSpan.FromSeconds(160);

    internal async Task<A5A6ActivationResult> RunAsync(
        string selectedUdid,
        string expectedSerial,
        IProgress<A5A6Progress>? progress = null,
        CancellationToken cancellationToken = default,
        bool skipSetup = false)
    {
        string udid = DeviceConnectionService.ParseUdid(selectedUdid);
        if (udid.Length == 0 || !string.Equals(udid, selectedUdid.Trim(), StringComparison.OrdinalIgnoreCase))
            return Failure("A valid selected device identifier is required for A5/A6 activation.");

        A5A6Log.BeginRun("A5/A6 activation started");
        A5A6Log.Write("Selected UDID: " + udid);
        A5A6BackendServer? server = null;
        try
        {
            Report(progress, 2, "Checking device pairing...");
            ToolResult pairing = await new DevicePairingService(runner).EnsurePairedAsync(
                udid,
                cancellationToken,
                new Progress<string>(status => Report(progress, 2, status))).ConfigureAwait(false);
            if (!pairing.Succeeded)
                throw new A5A6ActivationException("Device pairing failed: " + pairing.Error);

            Report(progress, 6, "Reading firmware identity...");
            DeviceFirmwareInfo firmware = await new DeviceFirmwareReader(runner)
                .ReadAsync(udid, expectedSerial).ConfigureAwait(false);
            A5A6Log.Write("Firmware: " + firmware.ProductType + "; iOS " + firmware.ProductVersion +
                          "; build " + firmware.BuildVersion + "; serial " + firmware.SerialNumber);

            if (!A5A6Support.IsSupported(firmware.ProductType, firmware.ProductVersion))
            {
                return Failure("This device is not supported by the A5/A6 workspace: " +
                               firmware.ProductType + " on iOS " + firmware.ProductVersion + ".");
            }

            string plistsRoot = A5A6Support.GetPlistsRoot(AppDomain.CurrentDomain.BaseDirectory);
            string payloadSql = A5A6Support.GetPayloadSqlPath(AppDomain.CurrentDomain.BaseDirectory);
            if (!A5A6Support.TryGetPlistPath(plistsRoot, firmware.ProductType, firmware.BuildVersion, out string plistPath) ||
                !File.Exists(plistPath))
            {
                return Failure("No patched MobileGestalt plist is available for " +
                               firmware.ProductType + " / " + firmware.BuildVersion + ".");
            }

            Report(progress, 10, "Reading activation state...");
            string activationState = await ReadActivationStateAsync(udid).ConfigureAwait(false);
            A5A6Log.Write("ActivationState before activation: " + activationState);
            if (activationState.Equals("Activated", StringComparison.OrdinalIgnoreCase))
            {
                A5A6SkipSetupResult? alreadyActiveSkip = null;
                if (skipSetup)
                {
                    Report(progress, 12, "Applying setup preferences...");
                    alreadyActiveSkip = await Task.Run(
                        () => A5A6SkipSetupService.Apply(libPath, udid, A5A6Log.Write),
                        cancellationToken).ConfigureAwait(false);
                    if (alreadyActiveSkip.Applied)
                    {
                        Report(progress, 14, "Restarting to verify setup preferences...");
                        try
                        {
                            await RestartAsync(udid).ConfigureAwait(false);
                            await WaitForDeviceAsync(udid, cancellationToken).ConfigureAwait(false);
                            alreadyActiveSkip = await Task.Run(
                                () => A5A6SkipSetupService.Verify(alreadyActiveSkip, libPath, udid, A5A6Log.Write),
                                cancellationToken).ConfigureAwait(false);
                        }
                        catch (Exception error)
                        {
                            A5A6Log.Write("Setup preference verification after restart failed: " + error);
                            alreadyActiveSkip = alreadyActiveSkip with
                            {
                                Confirmed = false,
                                Detail = alreadyActiveSkip.Detail +
                                         " The device did not return for verification: " + error.Message
                            };
                        }
                    }
                }

                string detail = "The device reports ActivationState=Activated. No MobileGestalt payload was written.";
                detail += alreadyActiveSkip == null
                    ? " The device was not restarted."
                    : "\r\n\r\nSetup preferences: " + alreadyActiveSkip.Detail;
                string alreadyActiveMessage = alreadyActiveSkip?.Confirmed == true
                    ? "Device is already activated; setup was skipped"
                    : alreadyActiveSkip is { Applied: false }
                        ? "Device is already activated; skip setup failed"
                        : "Device is already activated";
                A5A6Log.Write(detail);
                return new A5A6ActivationResult(true, true, alreadyActiveMessage, detail, skipSetup,
                    alreadyActiveSkip?.Applied ?? false, alreadyActiveSkip?.Confirmed ?? false);
            }

            string targetPath = A5A6Support.GetTargetPath(firmware.ProductVersion);
            A5A6Log.Write("MobileGestalt target: " + targetPath);

            int preferredPort = 8080;
            bool allowPortFallback = true;
            string? explicitBackendUrl = Environment.GetEnvironmentVariable("VERONICA_A5_BACKEND_URL")?.Trim();
            if (!string.IsNullOrWhiteSpace(explicitBackendUrl))
            {
                if (!Uri.TryCreate(explicitBackendUrl, UriKind.Absolute, out Uri? configured) ||
                    configured.Scheme != Uri.UriSchemeHttp || string.IsNullOrWhiteSpace(configured.Host) ||
                    explicitBackendUrl.IndexOf('\'') >= 0)
                    throw new A5A6ActivationException("VERONICA_A5_BACKEND_URL must be an HTTP URL such as http://192.168.1.20:8080/server.php.");
                preferredPort = configured.Port;
                allowPortFallback = false;
                A5A6Log.Write("Using VERONICA_A5_BACKEND_URL override: " + explicitBackendUrl);
            }

            Report(progress, 13, "Starting local Wi-Fi server...");
            server = A5A6BackendServer.Start(plistsRoot, preferredPort, allowPortFallback);
            string backendUrl = string.IsNullOrWhiteSpace(explicitBackendUrl) ? server.BaseUrl : explicitBackendUrl;
            A5A6Log.Write("Backend URL: " + backendUrl);

            string workDirectory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "work", "a5a6");
            Report(progress, 17, "Building payload database...");
            byte[] payload = await Task.Run(
                () => A5A6PayloadBuilder.Build(payloadSql, backendUrl, targetPath, workDirectory),
                cancellationToken).ConfigureAwait(false);
            A5A6Log.Write("Generated payload: " + payload.Length + " bytes.");

            bool shouldHactivate = false;
            int completedAttempts = 0;
            for (int attempt = 1; attempt <= MaximumAttempts; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                completedAttempts = attempt;
                string retryLabel = "Attempt " + attempt + "/" + MaximumAttempts;
                Report(progress, 20 + (attempt - 1) * 14, retryLabel + ": clearing Downloads and uploading payload...");

                await Task.Run(() =>
                {
                    using var afc = new A5A6AfcClient(libPath, udid);
                    afc.PushPayload("downloads.28.sqlitedb", payload, A5A6Log.Write);
                }, cancellationToken).ConfigureAwait(false);

                Report(progress, 24 + (attempt - 1) * 14, retryLabel + ": restarting and waiting for the device...");
                await RestartAsync(udid).ConfigureAwait(false);
                await WaitForDeviceAsync(udid, cancellationToken).ConfigureAwait(false);

                int downloadDelay = 15 + (attempt - 1) * 5;
                await DelayWithProgressAsync(progress, 28 + (attempt - 1) * 14, retryLabel +
                    ": waiting for the media download service", downloadDelay, cancellationToken).ConfigureAwait(false);

                Report(progress, 32 + (attempt - 1) * 14, retryLabel + ": checking ShouldHactivate...");
                shouldHactivate = await ReadShouldHactivateAsync(udid).ConfigureAwait(false);
                A5A6Log.Write("Attempt " + attempt + ": ShouldHactivate=" + shouldHactivate + ".");
                if (shouldHactivate) break;

                if (attempt < MaximumAttempts)
                {
                    Report(progress, 34 + (attempt - 1) * 14, "Retrying activation\nAttempt " +
                        (attempt + 1) + "/" + MaximumAttempts);
                    await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
                }
            }

            if (!shouldHactivate)
            {
                return Failure("Activation failed after multiple attempts. Make sure the device is connected to Wi-Fi " +
                               "on the same router as this PC. See " + A5A6Log.LogPath + " for the server request log.");
            }

            A5A6SkipSetupResult? skip = null;
            if (skipSetup)
            {
                Report(progress, 96, "Applying setup preferences...");
                skip = await Task.Run(
                    () => A5A6SkipSetupService.Apply(libPath, udid, A5A6Log.Write),
                    cancellationToken).ConfigureAwait(false);
            }

            bool restartConfirmed = false;
            if (skip?.Applied == true)
            {
                Report(progress, 97, "Setup preferences applied; restarting the device...");
                try
                {
                    await RestartAsync(udid).ConfigureAwait(false);
                    await WaitForDeviceAsync(udid, cancellationToken).ConfigureAwait(false);
                    restartConfirmed = true;
                    Report(progress, 98, "Verifying setup preferences after restart...");
                    skip = await Task.Run(
                        () => A5A6SkipSetupService.Verify(skip, libPath, udid, A5A6Log.Write),
                        cancellationToken).ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    A5A6Log.Write("Activation was verified, but setup preference verification failed: " + error);
                    skip = skip with
                    {
                        Confirmed = false,
                        Detail = skip.Detail + " The device did not return after restart: " + error.Message
                    };
                }
            }
            else
            {
                Report(progress, 96, "Activation verified; restarting the device...");
                await RestartAsync(udid).ConfigureAwait(false);
                restartConfirmed = true;
            }

            Report(progress, 100, "A5/A6 activation complete.");
            string successDetail =
                "ShouldHactivate=True was read after attempt " + completedAttempts + " of " + MaximumAttempts + ".\r\n" +
                (restartConfirmed ? "The device was restarted. " : "") + "Target: " + targetPath + "\r\n" +
                "Local server requests: " + server.RequestCount + " (plist responses: " + server.PlistRequestCount + ").\r\n" +
                "Log: " + A5A6Log.LogPath;
            if (skip != null) successDetail += "\r\n\r\nSetup preferences: " + skip.Detail;
            A5A6Log.Write(successDetail.Replace("\r\n", " | ", StringComparison.Ordinal));

            string message = skip?.Confirmed == true
                ? "A5/A6 activation complete. Setup was skipped."
                : skip is { Applied: false }
                    ? "A5/A6 activation complete. Skip setup failed; finish setup manually."
                    : skip != null
                        ? "A5/A6 activation complete. Setup preferences applied but not confirmed."
                        : "A5/A6 activation complete. The device was restarted.";
            return new A5A6ActivationResult(true, false, message, successDetail, skipSetup,
                skip?.Applied ?? false, skip?.Confirmed ?? false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error)
        {
            A5A6Log.Write("A5/A6 activation failed: " + error);
            return Failure(error.Message + "\r\n\r\nSee " + A5A6Log.LogPath + " for details.");
        }
        finally
        {
            if (server != null)
            {
                A5A6Log.Write("Server summary before stop: requests=" + server.RequestCount +
                              ", plist responses=" + server.PlistRequestCount + ".");
                server.Dispose();
            }
        }
    }

    private static A5A6ActivationResult Failure(string message) =>
        new(false, false, "A5/A6 activation failed", message);

    private static void Report(IProgress<A5A6Progress>? progress, int percent, string status) =>
        progress?.Report(new A5A6Progress(Math.Clamp(percent, 0, 100), status));

    private async Task<string> ReadActivationStateAsync(string udid)
    {
        ToolResult state = await runner.RunAsync("ideviceinfo.exe",
            ["-u", udid, "-k", "ActivationState"], TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        string value = state.Output.Trim();
        if (!state.Succeeded || value.Length == 0 || value.Contains('\n') || value.Contains('\r'))
        {
            // Some older iOS builds do not answer a single-key query reliably.
            // Fall back to the same full lockdown response the Python tool used.
            ToolResult all = await runner.RunAsync("ideviceinfo.exe",
                ["-u", udid], TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            if (!all.Succeeded ||
                !DeviceConnectionService.ParseValues(all.Output).TryGetValue("ActivationState", out string? fallback) ||
                string.IsNullOrWhiteSpace(fallback))
                throw new A5A6ActivationException("Could not read the device activation state. " + state.Error);
            value = fallback.Trim();
        }
        return value;
    }

    private async Task RestartAsync(string udid)
    {
        ToolResult restart = await runner.RunAsync("idevicediagnostics.exe",
            ["-u", udid, "restart"], TimeSpan.FromSeconds(30)).ConfigureAwait(false);
        if (!restart.Succeeded)
            throw new A5A6ActivationException("The device did not accept the restart request: " + restart.Error);
        A5A6Log.Write("Device restart requested.");
    }

    private async Task WaitForDeviceAsync(string udid, CancellationToken cancellationToken)
    {
        DateTime deadline = DateTime.UtcNow + ReconnectTimeout;
        await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ToolResult probe = await runner.RunAsync("ideviceinfo.exe",
                ["-u", udid, "-k", "ProductType"], TimeSpan.FromSeconds(8)).ConfigureAwait(false);
            string value = probe.Output.Trim();
            if (probe.Succeeded && value.Length > 0 && !value.Contains('\n') && !value.Contains('\r'))
            {
                A5A6Log.Write("Device reconnected.");
                return;
            }
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
        }
        throw new A5A6ActivationException(
            "Device did not reconnect in time. Keep it connected by USB and ensure it boots normally.");
    }

    private static async Task DelayWithProgressAsync(IProgress<A5A6Progress>? progress, int percent,
        string status, int seconds, CancellationToken cancellationToken)
    {
        int remaining = seconds;
        while (remaining > 0)
        {
            Report(progress, percent, status + " (" + remaining + "s)");
            int step = Math.Min(5, remaining);
            await Task.Delay(TimeSpan.FromSeconds(step), cancellationToken).ConfigureAwait(false);
            remaining -= step;
        }
        Report(progress, percent, status);
    }

    private async Task<bool> ReadShouldHactivateAsync(string udid)
    {
        ToolResult response = await runner.RunAsync("idevicediagnostics.exe",
            ["-u", udid, "mobilegestalt", "ShouldHactivate"], TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        if (!response.Succeeded)
            throw new A5A6ActivationException("Could not read ShouldHactivate from the device: " + response.Error);

        string output = response.Output.Trim();
        if (A5A6DiagnosticsParser.TryParseShouldHactivate(output, out bool value, out string detail))
            return value;

        A5A6Log.Write(detail + " Response: " + Describe(output));
        throw new A5A6ActivationException(
            "The device returned an unreadable ShouldHactivate response. " + Describe(output));
    }

    private static string Describe(string output)
    {
        string text = Regex.Replace(output, @"\s+", " ").Trim();
        return text.Length == 0 ? "The response was empty." :
            "Response: " + (text.Length > 200 ? text[..200] + "..." : text);
    }
}
