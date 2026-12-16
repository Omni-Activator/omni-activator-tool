using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using VeronicaUnlocker.Devices.A5A6;

namespace VeronicaUnlocker;

public sealed partial class A5A6Page : Page
{
    private bool updatingUi;
    private bool subscribed;

    public A5A6Page()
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
            bool supported = session.SupportKind == DeviceSupportKind.A5A6;
            bool ready = supported && session.CanA5A6;

            DeviceNameText.Text = session.HasDevice ? session.ModelName : "No device connected";
            DeviceSubtitleText.Text = !session.HasDevice
                ? "Connect a supported A5/A6 device by USB."
                : supported
                    ? "Supported A5/A6 device detected. Use the same network as this PC."
                    : "The connected device is not in the A5/A6 support table.";
            ProductTypeText.Text = ValueOrDash(session.ProductType);
            FirmwareText.Text = session.HasDevice ? ValueOrDash(session.IosVersion) + " (" + ValueOrDash(session.BuildVersion) + ")" : "—";
            SerialText.Text = ValueOrDash(session.SerialNumber);
            UdidText.Text = ValueOrDash(session.Udid);

            (string pill, string icon, Color background, Color foreground) = !session.HasDevice
                ? ("Waiting", "\uE715", Color.FromArgb(255, 236, 236, 240), Color.FromArgb(255, 82, 82, 94))
                : ready
                    ? ("Ready", "\uE73E", Color.FromArgb(255, 220, 245, 226), Color.FromArgb(255, 20, 115, 55))
                    : supported
                        ? ("Needs attention", "\uE7BA", Color.FromArgb(255, 255, 240, 214), Color.FromArgb(255, 145, 88, 10))
                        : ("Unsupported", "\uE783", Color.FromArgb(255, 236, 236, 240), Color.FromArgb(255, 82, 82, 94));
            ReadinessIcon.Glyph = icon;
            ReadinessText.Text = pill;
            ReadinessPill.Background = new SolidColorBrush(background);
            ReadinessText.Foreground = new SolidColorBrush(foreground);

            DeviceBar.Title = session.ConnectionStatus;
            DeviceBar.Message = session.ConnectionDetail;
            DeviceBar.Severity = session.ConnectionSeverity;
            DeviceBar.IsOpen = true;

            ActivateButton.IsEnabled = ready && !session.IsBusy;
            SkipSetupCheckBox.IsEnabled = ready && !session.IsBusy;
            SkipSetupCheckBox.IsChecked = session.SkipSetup;

            OperationProgress.Value = session.Progress;
            OperationProgress.IsIndeterminate = session.ProgressIndeterminate;
            OperationStatusText.Text = session.IsBusy
                ? (string.IsNullOrWhiteSpace(session.OperationStatus) ? "Working..." : session.OperationStatus)
                : ready
                    ? "Ready to start A5/A6 activation."
                    : "Waiting for a supported A5/A6 device.";

            if (session.IsBusy) ResultBar.IsOpen = false;
        }
        finally
        {
            updatingUi = false;
        }
    }

    private void SkipSetupCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (updatingUi) return;
        App.Services.Session.SkipSetup = SkipSetupCheckBox.IsChecked == true;
    }

    private async void ActivateButton_Click(object sender, RoutedEventArgs e)
    {
        DeviceSession session = App.Services.Session;
        if (session.IsBusy || !session.CanA5A6) return;

        bool skipSetup = SkipSetupCheckBox.IsChecked == true;
        string message =
            "Before starting A5/A6 activation:\r\n\r\n" +
            "• Connect the device to Wi-Fi on the same router as this PC.\r\n" +
            "• Unlock the device and accept any Trust prompt.\r\n" +
            "• Keep the device connected by USB during every restart.\r\n" +
            "• Allow this application on Private networks if Windows Firewall asks.\r\n\r\n" +
            "This offline method rewrites the MobileGestalt cache without making a backup. " +
            "The device will restart several times. If the device is already activated, no cache payload is written." +
            (skipSetup
                ? "\r\n\r\nSkip setup writes setup-completion preferences. iOS does not remove these values automatically."
                : "") +
            "\r\n\r\nContinue?";
        bool confirmed = await DialogService.ConfirmAsync(
            this, "Start A5/A6 activation?", message, "Start activation", "Cancel", destructive: true);
        if (!confirmed) return;

        session.ClearOperationMessages();
        session.BeginOperation("Checking A5/A6 device pairing...");
        ResultBar.IsOpen = false;
        UpdateUi();

        try
        {
            var progress = new Progress<A5A6Progress>(update =>
                session.ReportOperation(update.Percent, "A5/A6: " + update.Status));
            A5A6ActivationResult result = await App.Services.Activation.RunA5A6Async(skipSetup, progress);
            InfoBarSeverity severity = result.Success ? InfoBarSeverity.Success : InfoBarSeverity.Error;
            session.CompleteOperation(result.Message, severity, result.Detail);
            ResultBar.Title = result.Message;
            ResultBar.Message = result.Detail;
            ResultBar.Severity = severity;
            ResultBar.IsOpen = true;
        }
        catch (Exception error)
        {
            session.CompleteOperation("A5/A6 activation failed.", InfoBarSeverity.Error, error.ToString());
            ResultBar.Title = "A5/A6 activation failed";
            ResultBar.Message = error.Message;
            ResultBar.Severity = InfoBarSeverity.Error;
            ResultBar.IsOpen = true;
        }
        finally
        {
            UpdateUi();
        }
    }

    private static string ValueOrDash(string value) => string.IsNullOrWhiteSpace(value) ? "—" : value;
}
