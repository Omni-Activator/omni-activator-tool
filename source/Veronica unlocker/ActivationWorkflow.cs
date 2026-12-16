using VeronicaUnlocker.Devices.A5A6;

namespace VeronicaUnlocker;

internal sealed record ActivationOutcome(
    bool Success,
    bool Verified,
    string Status,
    string Detail,
    bool RestartRequested,
    SkipSetupStatus SkipSetup = SkipSetupStatus.NotRun);

internal sealed class ActivationWorkflow(DeviceToolRunner tools, DeviceSession session, string libPath)
{
    internal async Task<ActivationOutcome> RunCheckm8Async(
        bool skipSetup,
        Func<Task<string?>> requestPassword,
        IProgress<SequenceProgress> progress)
    {
        string udid = session.Udid;
        string serial = session.SerialNumber.Trim();
        if (string.IsNullOrWhiteSpace(udid) || string.IsNullOrWhiteSpace(serial))
            return new(false, false, "The device identity is incomplete.", "Refresh the device information and reconnect before starting.", false);

        try
        {
            session.ReportOperation(0, "Preparing USB forwarding...");
            if (!await session.EnsureIProxyAsync())
                return new(false, false, "USB forwarding could not be started.",
                    "iproxy.exe could not forward the device SSH port. Reconnect the device and try again.", false);

            session.ReportOperation(0, "Checking device pairing...");
            ToolResult pairing = await new DevicePairingService(tools).EnsurePairedAsync(udid);
            if (!pairing.Succeeded)
                return new(false, false, "Device pairing failed.", pairing.Error, false);

            session.ReportOperation(1, "Checking jailbreak / SSH...");
            SshConnectionResult ssh = await DeviceSshSession.AuthenticateAsync(requestPassword);
            if (ssh.Status == SshConnectionStatus.Cancelled)
                return new(false, false, "SSH password entry was cancelled.", "No device sequence was started.", false);
            if (ssh.Status != SshConnectionStatus.Available)
                return new(false, false, "SSH connection unavailable.", ssh.Detail, false);

            string activationBefore = await session.ReadActivationStateAsync();
            SequenceDiagnostics.Write("ActivationState before sequence: " + activationBefore);
            session.ReportOperation(2, "Running device sequence...");

            bool completed = await Task.Run(() =>
                BypassManager.RunFullBypassSequence(serial, progress, udid));

            if (!completed)
            {
                string error = string.IsNullOrWhiteSpace(SequenceDiagnostics.LastError)
                    ? "The sequence returned failure without a detailed result."
                    : SequenceDiagnostics.LastError;
                return new(false, false, "Device sequence failed.", error, true);
            }

            session.ReportIndeterminate(BypassManager.RestartRequested
                ? "Waiting for the device after the userspace restart..."
                : "Verifying the device state...");

            CompletionNoticeResult notice;
            if (BypassManager.PendingNotification is { } ticket)
            {
                notice = await CompletionNotification.CompleteAsync(
                    ticket, session.ReadActivationStateAsync, activationBefore);
            }
            else
            {
                notice = await CompletionNotification.VerifyActivationAsync(
                    session.ReadActivationStateAsync,
                    attempts: BypassManager.RestartRequested ? 30 : 1,
                    alertUnavailableReason: string.IsNullOrWhiteSpace(BypassManager.NotificationPreparationError)
                        ? "the completion alert was not prepared for this sequence."
                        : BypassManager.NotificationPreparationError);
            }

            SkipSetupResult? setup = null;
            if (skipSetup && notice.SuccessVerified)
            {
                session.ReportIndeterminate("Completing Setup Assistant...");
                setup = await Task.Run(() => SkipSetupService.RunAsync(
                    true, notice.SuccessVerified, session.ReadActivationStateAsync));
            }

            string detail = notice.SuccessVerified
                ? (setup == null || setup.Applied ? "The operation completed successfully." : ProductBrand.CompletionMessage) +
                  Environment.NewLine + Environment.NewLine + notice.Detail
                : notice.Detail;
            if (setup != null)
                detail += Environment.NewLine + Environment.NewLine + setup.Detail;

            SequenceDiagnostics.Write(detail);
            // Only a real apply failure is a failed Skip Setup step. When the
            // preferences were applied but the best-effort verification could
            // not reconnect afterwards, the operation still succeeded.
            bool setupFailed = setup is { Status: SkipSetupStatus.NotApplied };
            bool success = notice.SuccessVerified && !setupFailed;
            string status = setup?.Status switch
            {
                SkipSetupStatus.AppliedVerified => "Activation completed. Setup Assistant finished and the Home screen is ready.",
                SkipSetupStatus.AppliedUnverified => SkipSetupService.AppliedUnverifiedStatus,
                SkipSetupStatus.NotApplied when notice.SuccessVerified => "Activation completed; Skip setup did not finish.",
                _ when notice.SuccessVerified =>
                    notice.AlertAcknowledged
                        ? "Activation completed. The iPhone alert was confirmed."
                        : notice.AlertSubmitted
                            ? "Activation completed. Confirm the alert on the iPhone."
                            : "Activation completed. Finish setup manually.",
                _ => "Success could not be verified."
            };

            return new(success, notice.SuccessVerified, status, detail, BypassManager.RestartRequested,
                setup?.Status ?? SkipSetupStatus.NotRun);
        }
        catch (Exception error)
        {
            SequenceDiagnostics.Fail(error);
            return new(false, false, "Device sequence failed.", error.ToString(), true);
        }
    }

    internal async Task<A5A6ActivationResult> RunA5A6Async(
        bool skipSetup, IProgress<A5A6Progress> progress)
    {
        var runner = new A5A6ActivationRunner(libPath, tools);
        return await runner.RunAsync(session.Udid, session.SerialNumber, progress, skipSetup: skipSetup);
    }

    internal async Task<CompletionNoticeResult> RunAlertTestAsync(Func<Task<string?>> requestPassword)
    {
        if (!await session.EnsureIProxyAsync())
            throw new InvalidOperationException("USB forwarding could not be started. Reconnect the device and retry.");
        SshConnectionResult ssh = await DeviceSshSession.AuthenticateAsync(requestPassword);
        if (ssh.Status != SshConnectionStatus.Available)
            throw new InvalidOperationException(ssh.Status == SshConnectionStatus.Cancelled
                ? "SSH password entry was cancelled."
                : ssh.Detail);
        return await CompletionNotification.SendTestAsync();
    }
}
