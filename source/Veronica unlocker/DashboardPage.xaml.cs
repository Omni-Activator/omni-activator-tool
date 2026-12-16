using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using VeronicaUnlocker.Controls;
using Windows.UI;

namespace VeronicaUnlocker;

public sealed partial class DashboardPage : Page
{
    private readonly DevicePreviewService previewService = new();
    private bool updatingUi;
    private bool subscribed;
    private CancellationTokenSource? previewCts;
    private string previewKey = "";
    private string previewStatus = "";
    private int previewGeneration;
    private bool previewLoading;
    private bool previewScreenshotAvailable;
    private string dismissedOperationStatus = "";

    public DashboardPage()
    {
        InitializeComponent();
    }

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        if (!subscribed)
        {
            App.Services.Session.PropertyChanged += Session_PropertyChanged;
            subscribed = true;
        }
        UpdateUi();
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        if (!subscribed) return;
        App.Services.Session.PropertyChanged -= Session_PropertyChanged;
        subscribed = false;
        ResetPreviewState();
    }

    private void Session_PropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        DispatcherQueue.TryEnqueue(UpdateUi);

    private void UpdateUi()
    {
        if (updatingUi) return;
        updatingUi = true;
        try
        {
            DeviceSession session = App.Services.Session;
            bool hasDevice = session.HasDevice;
            string udid = session.Udid;
            DevicePreviewInfo previewInfo = previewService.Describe(session.Snapshot, udid);

            if (!hasDevice)
            {
                if (previewKey.Length > 0 || previewLoading || previewStatus.Length > 0)
                    ResetPreviewState();
                DeviceVisual.Clear();
                DeviceStatusLabel.Text = "No device";
            }
            else if (!string.Equals(previewKey, udid, StringComparison.OrdinalIgnoreCase))
            {
                _ = LoadPreviewAsync(session);
            }
            else
            {
                DeviceVisual.RenderInfo(previewInfo, true, previewLoading);
                UpdateStatusLabel();
            }

            ModelNameText.Text = hasDevice ? previewInfo.MarketingName : "No device connected";
            ProductTypeValue.Text = ValueOrDash(session.ProductType);
            IosValue.Text = ValueOrDash(session.IosVersion);
            BuildValue.Text = ValueOrDash(session.BuildVersion);
            SerialValue.Text = ValueOrDash(session.SerialNumber);
            UdidValue.Text = ValueOrDash(session.Udid);
            ImeiValue.Text = ValueOrDash(session.Imei);

            ApplyActivationState(session);

            RefreshButton.IsEnabled = !session.IsBusy && !session.IsRefreshing && !previewLoading;
            ActivateButton.IsEnabled = session.CanActivate && !session.IsBusy;
            A5A6Button.Visibility = session.SupportKind == DeviceSupportKind.A5A6
                ? Visibility.Visible
                : Visibility.Collapsed;
            SkipSetupCheckBox.IsEnabled = session.CanActivate && !session.IsBusy;
            SkipSetupCheckBox.IsChecked = session.SkipSetup;
            ScreenshotButton.Visibility = hasDevice && previewScreenshotAvailable && !previewLoading
                ? Visibility.Visible
                : Visibility.Collapsed;

            OperationProgress.Value = session.Progress;
            OperationProgress.IsIndeterminate = session.ProgressIndeterminate;
            OperationStatusText.Text = session.IsBusy
                ? (string.IsNullOrWhiteSpace(session.OperationStatus) ? "Working..." : session.OperationStatus)
                : string.IsNullOrWhiteSpace(session.OperationStatus)
                    ? "Ready."
                    : session.OperationStatus;

            if (session.IsBusy || string.IsNullOrWhiteSpace(session.OperationStatus))
            {
                OperationBar.IsOpen = false;
                dismissedOperationStatus = "";
            }
            else
            {
                OperationBar.Title = session.OperationStatus;
                OperationBar.Message = string.IsNullOrWhiteSpace(session.OperationDetail)
                    ? "See logs for more information."
                    : session.OperationDetail;
                OperationBar.Severity = session.OperationSeverity;
                OperationBar.IsOpen = !string.Equals(dismissedOperationStatus, session.OperationStatus, StringComparison.Ordinal);
            }
        }
        finally
        {
            updatingUi = false;
        }
    }

    private void UpdateStatusLabel()
    {
        DeviceSession session = App.Services.Session;
        bool connected = session.HasDevice && !string.IsNullOrWhiteSpace(session.ConnectionStatus);
        if (!connected)
        {
            DeviceStatusLabel.Text = "No device";
            return;
        }

        if (previewLoading)
        {
            DeviceStatusLabel.Text = string.IsNullOrWhiteSpace(previewStatus)
                ? "Connected - loading preview..."
                : previewStatus;
            return;
        }

        DeviceStatusLabel.Text = string.IsNullOrWhiteSpace(previewStatus) ? "Connected" : previewStatus;
    }

    private void UpdatePreviewStatusUi()
    {
        DeviceSession session = App.Services.Session;
        UpdateStatusLabel();
        RefreshButton.IsEnabled = !session.IsBusy && !session.IsRefreshing && !previewLoading;
        ScreenshotButton.Visibility = session.HasDevice && previewScreenshotAvailable && !previewLoading
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private int BeginPreviewOperation(string key)
    {
        previewCts?.Cancel();
        previewCts?.Dispose();
        previewCts = new CancellationTokenSource();
        previewKey = key;
        return ++previewGeneration;
    }

    private void ResetPreviewState()
    {
        previewGeneration++;
        try { previewCts?.Cancel(); } catch { }
        previewCts?.Dispose();
        previewCts = null;
        previewKey = "";
        previewStatus = "";
        previewLoading = false;
        previewScreenshotAvailable = false;
        ScreenshotButton.Visibility = Visibility.Collapsed;
    }

    private async Task LoadPreviewAsync(DeviceSession session)
    {
        string udid = session.Udid;
        DeviceSnapshot snapshot = session.Snapshot;
        DevicePreviewInfo info = previewService.Describe(snapshot, udid);
        int generation = BeginPreviewOperation(udid);
        CancellationTokenSource cts = previewCts!;

        previewLoading = true;
        previewStatus = "";
        previewScreenshotAvailable = false;
        DeviceVisual.ClearImage();
        DeviceVisual.RenderInfo(info, true, true);
        DeviceVisual.SetLoading(true);
        UpdatePreviewStatusUi();

        try
        {
            DevicePreviewResult result = await previewService.LoadAsync(udid, snapshot, cts.Token);
            if (generation != previewGeneration || cts.IsCancellationRequested) return;
            if (!session.HasDevice || !string.Equals(session.Udid, udid, StringComparison.OrdinalIgnoreCase)) return;
            if (!string.IsNullOrWhiteSpace(result.ErrorDetail))
                AppLog.Write("device-detection.log", "Preview: " + result.ErrorDetail);

            DeviceVisual.RenderInfo(result.Info, true, true);
            PreviewRenderOutcome outcome = await DeviceVisual.ApplyResultAsync(result, cts.Token);
            if (generation != previewGeneration || cts.IsCancellationRequested) return;

            previewLoading = false;
            previewScreenshotAvailable = result.ScreenshotAvailable;
            previewStatus = StatusForOutcome(result, outcome);
            DeviceVisual.RenderInfo(result.Info, true, false);
            DeviceVisual.SetLoading(false);
            UpdatePreviewStatusUi();
        }
        catch (OperationCanceledException)
        {
            // Superseded by a disconnect, device change, or newer refresh.
        }
        catch (Exception error)
        {
            if (generation != previewGeneration) return;
            previewLoading = false;
            previewStatus = "Connected - preview unavailable";
            DeviceVisual.ClearImage();
            DeviceVisual.RenderInfo(info, true, false);
            DeviceVisual.SetLoading(false);
            UpdatePreviewStatusUi();
            AppLog.Write("device-detection.log", "Preview load failed: " + error.Message);
        }
        finally
        {
            if (generation == previewGeneration)
            {
                previewLoading = false;
                if (cts.IsCancellationRequested == false)
                    UpdatePreviewStatusUi();
            }
        }
    }

    private static string StatusForOutcome(DevicePreviewResult result, PreviewRenderOutcome outcome)
    {
        return outcome switch
        {
            PreviewRenderOutcome.LiveWallpaper => "Connected",
            PreviewRenderOutcome.Bundled => result.Status,
            PreviewRenderOutcome.LiveScreenshot => "Connected - live screenshot",
            PreviewRenderOutcome.BundledFallback => "Connected - live wallpaper unavailable",
            _ => result.ImageKind == DevicePreviewImageKind.None ? result.Status : "Connected - device image unavailable"
        };
    }

    private async Task LoadScreenshotAsync(DeviceSession session)
    {
        if (!session.HasDevice || string.IsNullOrWhiteSpace(session.Udid)) return;
        string udid = session.Udid;
        DeviceSnapshot snapshot = session.Snapshot;
        DevicePreviewInfo info = previewService.Describe(snapshot, udid);
        if (!info.IsMapped || !info.AssetExists) return;

        int generation = BeginPreviewOperation(udid);
        CancellationTokenSource cts = previewCts!;

        previewLoading = true;
        previewStatus = "Connected - capturing screenshot...";
        DeviceVisual.RenderInfo(info, true, true);
        DeviceVisual.SetLoading(true);
        UpdatePreviewStatusUi();

        try
        {
            byte[] bytes = await previewService.CaptureScreenshotAsync(udid, cts.Token);
            if (generation != previewGeneration || cts.IsCancellationRequested) return;
            if (!session.HasDevice || !string.Equals(session.Udid, udid, StringComparison.OrdinalIgnoreCase)) return;

            PreviewRenderOutcome outcome = await DeviceVisual.ShowScreenshotAsync(info, bytes, cts.Token);
            if (generation != previewGeneration || cts.IsCancellationRequested) return;

            previewLoading = false;
            previewStatus = outcome == PreviewRenderOutcome.LiveScreenshot
                ? "Connected - live screenshot"
                : "Connected - live screenshot unavailable";
            DeviceVisual.RenderInfo(info, true, false);
            DeviceVisual.SetLoading(false);
            UpdatePreviewStatusUi();
        }
        catch (OperationCanceledException)
        {
            // Superseded by a disconnect, device change, or newer refresh.
        }
        catch (Exception error)
        {
            if (generation != previewGeneration) return;
            try
            {
                await DeviceVisual.ShowBundledAsync(info, cts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            if (generation != previewGeneration) return;
            previewLoading = false;
            previewStatus = "Connected - live screenshot unavailable";
            DeviceVisual.RenderInfo(info, true, false);
            DeviceVisual.SetLoading(false);
            UpdatePreviewStatusUi();
            AppLog.Write("device-detection.log", "Live screenshot unavailable: " + error.Message);
        }
        finally
        {
            if (generation == previewGeneration) previewLoading = false;
        }
    }

    private void ApplyActivationState(DeviceSession session)
    {
        string hint;
        string badge;
        Color badgeBackground;
        Color badgeForeground;

        string icon;
        if (!session.HasDevice)
        {
            hint = "Connect a supported iPhone, iPad, or iPod touch by USB. Unlock it and accept the Trust prompt if one appears.";
            badge = "Waiting";
            icon = "\uE715";
            badgeBackground = Color.FromArgb(255, 236, 236, 240);
            badgeForeground = Color.FromArgb(255, 82, 82, 94);
        }
        else if (session.SupportKind == DeviceSupportKind.Checkm8)
        {
            hint = session.CanActivate
                ? "This device can use the existing pairing, SSH, MobileGestalt cache, and userspace-restart sequence. A jailbroken SSH session is required."
                : "The device is supported, but the serial number or UDID is not available yet. Refresh and check Trust.";
            badge = session.CanActivate ? "Ready" : "Needs attention";
            icon = session.CanActivate ? "\uE73E" : "\uE7BA";
            badgeBackground = session.CanActivate
                ? Color.FromArgb(255, 220, 245, 226)
                : Color.FromArgb(255, 255, 240, 214);
            badgeForeground = session.CanActivate
                ? Color.FromArgb(255, 20, 115, 55)
                : Color.FromArgb(255, 145, 88, 10);
        }
        else if (session.SupportKind == DeviceSupportKind.A5A6)
        {
            hint = "This model uses the isolated A5/A6 media-download path. The device and this PC must share the same Wi-Fi/router, and the device must stay connected by USB during restarts.";
            bool activated = string.Equals(session.ActivationState, "Activated", StringComparison.OrdinalIgnoreCase);
            badge = activated ? "A5/A6 activated" : "A5/A6 path";
            icon = activated ? "\uE73E" : "\uE7BA";
            badgeBackground = activated
                ? Color.FromArgb(255, 220, 245, 226)
                : Color.FromArgb(255, 222, 235, 255);
            badgeForeground = activated
                ? Color.FromArgb(255, 20, 115, 55)
                : Color.FromArgb(255, 21, 78, 168);
        }
        else
        {
            hint = "No activation backend in this build covers this model. Detection and device information remain available.";
            badge = "Unsupported";
            icon = "\uE783";
            badgeBackground = Color.FromArgb(255, 255, 240, 214);
            badgeForeground = Color.FromArgb(255, 145, 88, 10);
        }

        ActivationBadgeIcon.Glyph = icon;
        ActivationHintText.Text = hint;
        ActivationBadgeText.Text = badge;
        ActivationBadge.Background = new SolidColorBrush(badgeBackground);
        ActivationBadgeText.Foreground = new SolidColorBrush(badgeForeground);
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (App.Services.Session.IsBusy) return;
        await App.Services.Session.RefreshAsync();
        DeviceSession session = App.Services.Session;
        if (session.HasDevice)
            await LoadPreviewAsync(session);
        else
            UpdateUi();
    }

    private async void ScreenshotButton_Click(object sender, RoutedEventArgs e)
    {
        DeviceSession session = App.Services.Session;
        if (!session.HasDevice || string.IsNullOrWhiteSpace(session.Udid) || previewLoading) return;
        await LoadScreenshotAsync(session);
    }

    private void CopyConnection_Click(object sender, RoutedEventArgs e)
    {
        DeviceSession session = App.Services.Session;
        ClipboardService.SetText(
            ProductBrand.Name + Environment.NewLine +
            "Status: " + session.ConnectionStatus + Environment.NewLine +
            "Model: " + session.ModelName + Environment.NewLine +
            "ProductType: " + session.ProductType + Environment.NewLine +
            "iOS: " + session.IosVersion + " (" + session.BuildVersion + ")" + Environment.NewLine +
            "Serial: " + session.SerialNumber + Environment.NewLine +
            "UDID: " + session.Udid + Environment.NewLine + Environment.NewLine +
            session.ConnectionDetail);
    }

    private void A5A6Button_Click(object sender, RoutedEventArgs e) => App.MainWindow?.OpenA5A6Page();

    private void SkipSetupCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (updatingUi) return;
        App.Services.Session.SkipSetup = SkipSetupCheckBox.IsChecked == true;
    }

    private void OperationBar_CloseButtonClick(InfoBar sender, object args)
    {
        dismissedOperationStatus = App.Services.Session.OperationStatus;
    }

    private async void ShowOperationDetails_Click(object sender, RoutedEventArgs e)
    {
        DeviceSession session = App.Services.Session;
        string detail = string.IsNullOrWhiteSpace(session.OperationDetail)
            ? session.ConnectionDetail
            : session.OperationDetail;
        await DialogService.ShowMessageAsync(this, "Operation details", detail);
    }

    private async void ActivateButton_Click(object sender, RoutedEventArgs e)
    {
        DeviceSession session = App.Services.Session;
        if (session.IsBusy || !session.CanActivate) return;

        bool skipSetup = SkipSetupCheckBox.IsChecked == true;
        string message =
            "Before starting checkm8 activation:\r\n\r\n" +
            "• Unlock the device and accept the Trust prompt if it appears.\r\n" +
            "• A jailbroken SSH session must be available.\r\n" +
            "• Keep the device connected by USB. The sequence can restart userspace services.\r\n" +
            "• Do not disconnect the device while the sequence is running.\r\n\r\n" +
            "The existing pairing, SSH, MobileGestalt cache, and userspace-restart workflow will run. " +
            "Activation is verified before success is reported." +
            (skipSetup
                ? "\r\n\r\nSkip setup writes setup-completion preferences. iOS does not remove these values automatically."
                : "");
        bool confirmed = await DialogService.ConfirmAsync(
            this, "Start checkm8 activation?", message, "Start activation", "Cancel", destructive: true);
        if (!confirmed) return;

        session.ClearOperationMessages();
        session.BeginOperation("Checking device pairing...");
        OperationBar.IsOpen = false;
        UpdateUi();

        try
        {
            var progress = new Progress<SequenceProgress>(update =>
                session.ReportOperation(update.Percent, update.Stage));
            ActivationOutcome outcome = await App.Services.Activation.RunCheckm8Async(
                skipSetup,
                () => DialogService.RequestSshPasswordAsync(this),
                progress);
            InfoBarSeverity severity = outcome.Success
                ? outcome.SkipSetup == SkipSetupStatus.AppliedUnverified
                    ? InfoBarSeverity.Informational
                    : InfoBarSeverity.Success
                : outcome.Verified
                    ? InfoBarSeverity.Warning
                    : InfoBarSeverity.Error;
            session.CompleteOperation(outcome.Status, severity, outcome.Detail);
        }
        catch (Exception error)
        {
            SequenceDiagnostics.Fail(error);
            session.CompleteOperation("Activation failed.", InfoBarSeverity.Error, error.ToString());
        }
        finally
        {
            UpdateUi();
        }
    }

    private static string ValueOrDash(string value) => string.IsNullOrWhiteSpace(value) ? "—" : value;
}
