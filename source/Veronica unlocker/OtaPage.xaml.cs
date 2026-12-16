using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace VeronicaUnlocker;

public sealed partial class OtaPage : Page
{
    private OtaAssessment? assessment;
    private bool updatingUi;
    private bool subscribed;
    private bool loading;
    private bool operation;
    private string assessedUdid = "";
    private string loadingStatus = "";

    public OtaPage()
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
        _ = RefreshAssessmentAsync(promptForSsh: false);
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        if (!subscribed) return;
        App.Services.Session.PropertyChanged -= Session_PropertyChanged;
        subscribed = false;
    }

    private void Session_PropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            DeviceSession session = App.Services.Session;
            if (!loading && !operation && !session.IsBusy &&
                !string.Equals(assessedUdid, session.Udid, StringComparison.OrdinalIgnoreCase))
                _ = RefreshAssessmentAsync(promptForSsh: false);
            UpdateUi();
        });

    private async Task RefreshAssessmentAsync(bool promptForSsh)
    {
        if (loading || operation) return;
        loading = true;
        loadingStatus = "Checking device compatibility...";
        UpdateUi();
        try
        {
            var progress = new Progress<OtaProgress>(update =>
            {
                loadingStatus = update.Status;
                if (loading)
                {
                    OperationStatusText.Text = update.Status;
                    OperationProgress.IsIndeterminate = true;
                }
            });
            assessment = await App.Services.Ota.AssessAsync(
                App.Services.Session,
                promptForSsh ? () => DialogService.RequestSshPasswordAsync(this) : null,
                progress);
            assessedUdid = App.Services.Session.Udid;
        }
        catch (Exception error)
        {
            assessment = null;
            OtaBar.Title = "Could not check update controls";
            OtaBar.Message = error.Message;
            OtaBar.Severity = InfoBarSeverity.Error;
            OtaBar.IsOpen = true;
        }
        finally
        {
            loading = false;
            UpdateUi();
        }
    }

    private void UpdateUi()
    {
        if (updatingUi) return;
        updatingUi = true;
        try
        {
            DeviceSession session = App.Services.Session;
            bool busy = session.IsBusy || operation;
            RefreshButton.IsEnabled = !busy && !loading;

            if (assessment == null)
            {
                EnableButton.IsEnabled = false;
                DisableButton.IsEnabled = false;
                if (!loading && !busy)
                {
                    HeadlineText.Text = "Compatibility not checked";
                    SummaryText.Text = "Use Check compatibility to read the device update state.";
                    StatePillText.Text = "Not checked";
                    ApplyPill(StatePill, StatePillText, Color.FromArgb(255, 236, 236, 240), Color.FromArgb(255, 82, 82, 94));
                    DeviceText.Text = session.HasDevice ? session.ModelName : "No device connected";
                    FirmwareText.Text = session.HasDevice ? session.IosVersion + " (" + session.BuildVersion + ")" : "—";
                    SupervisionText.Text = "Not checked";
                    MdmText.Text = "Not checked";
                    MechanismStateText.Text = "Not checked";
                    MechanismTitleText.Text = "Local mechanism";
                    MechanismDetailText.Text = "Compatibility has not been checked yet.";
                }
                OperationProgress.IsIndeterminate = loading;
                if (loading) OperationStatusText.Text = loadingStatus;
                return;
            }

            OtaAssessment value = assessment;
            DeviceText.Text = value.DeviceSummary;
            FirmwareText.Text = session.HasDevice
                ? session.IosVersion + (string.IsNullOrWhiteSpace(session.BuildVersion) ? "" : " (" + session.BuildVersion + ")")
                : "—";
            SupervisionText.Text = !session.HasDevice
                ? "No device"
                : value.Supervision switch
                {
                    SupervisionState.Supervised => "Supervised",
                    SupervisionState.NotSupervised => "Not supervised",
                    _ => "Not reported"
                };
            MdmText.Text = !session.HasDevice
                ? "No device"
                : value.MdmEnrollment switch
                {
                    MdmEnrollmentState.Enrolled => "Enrolled",
                    MdmEnrollmentState.NotEnrolled => "Not enrolled",
                    _ => "Not reported"
                };
            MechanismStateText.Text = !session.HasDevice
                ? "Not available"
                : value.LocalState switch
                {
                    OtaLocalState.Blocked => "Blocked locally",
                    OtaLocalState.NotBlocked => value.LocalMechanismSupported ? "Available" : "Not available",
                    OtaLocalState.Inconsistent => "Needs attention",
                    OtaLocalState.Unsupported => "Unsupported",
                    _ => value.NeedsSshAuthentication ? "SSH required" : "Not checked"
                };
            MechanismTitleText.Text = value.MechanismTitle;
            MechanismDetailText.Text = value.MechanismDetail;

            HeadlineText.Text = value.Headline;
            SummaryText.Text = value.Summary;

            (string label, Color background, Color foreground) = !session.HasDevice
                ? ("No device", Color.FromArgb(255, 236, 236, 240), Color.FromArgb(255, 82, 82, 94))
                : value switch
            {
                { MdmEnrollment: MdmEnrollmentState.Enrolled } =>
                    ("Managed", Color.FromArgb(255, 255, 240, 214), Color.FromArgb(255, 145, 88, 10)),
                { LocalState: OtaLocalState.Blocked } =>
                    ("Blocked", Color.FromArgb(255, 220, 245, 226), Color.FromArgb(255, 20, 115, 55)),
                { CanEnable: true } =>
                    ("Available", Color.FromArgb(255, 222, 235, 255), Color.FromArgb(255, 21, 78, 168)),
                { NeedsSshAuthentication: true } =>
                    ("SSH needed", Color.FromArgb(255, 236, 236, 240), Color.FromArgb(255, 82, 82, 94)),
                { LocalState: OtaLocalState.Inconsistent } =>
                    ("Attention", Color.FromArgb(255, 255, 240, 214), Color.FromArgb(255, 145, 88, 10)),
                _ => ("Unsupported", Color.FromArgb(255, 236, 236, 240), Color.FromArgb(255, 82, 82, 94))
            };
            StatePillText.Text = label;
            ApplyPill(StatePill, StatePillText, background, foreground);

            InfoBarSeverity severity = !session.HasDevice
                ? InfoBarSeverity.Informational
                : value switch
            {
                { MdmEnrollment: MdmEnrollmentState.Enrolled } => InfoBarSeverity.Informational,
                { LocalState: OtaLocalState.Blocked } => InfoBarSeverity.Success,
                { CanEnable: true } => InfoBarSeverity.Informational,
                { LocalState: OtaLocalState.Inconsistent } => InfoBarSeverity.Warning,
                { NeedsSshAuthentication: true } => InfoBarSeverity.Informational,
                { LocalState: OtaLocalState.Unsupported } => InfoBarSeverity.Warning,
                _ => InfoBarSeverity.Informational
            };
            OtaBar.Title = value.Headline;
            OtaBar.Message = value.Summary;
            OtaBar.Severity = severity;
            OtaBar.IsOpen = true;

            EnableButton.IsEnabled = value.CanEnable && !busy && !loading;
            DisableButton.IsEnabled = value.CanDisable && !busy && !loading;

            OperationProgress.IsIndeterminate = loading || session.ProgressIndeterminate;
            if (loading)
            {
                OperationProgress.Value = 0;
                OperationStatusText.Text = loadingStatus;
            }
            else if (busy)
            {
                OperationProgress.Value = session.Progress;
                OperationStatusText.Text = string.IsNullOrWhiteSpace(session.OperationStatus)
                    ? "Working..."
                    : session.OperationStatus;
            }
            else
            {
                OperationProgress.Value = 0;
                OperationStatusText.Text = value.Summary;
            }
        }
        finally
        {
            updatingUi = false;
        }
    }

    private static void ApplyPill(Border pill, TextBlock text, Color background, Color foreground)
    {
        pill.Background = new SolidColorBrush(background);
        text.Foreground = new SolidColorBrush(foreground);
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e) =>
        await RefreshAssessmentAsync(promptForSsh: true);

    private async void ShowDetails_Click(object sender, RoutedEventArgs e)
    {
        if (assessment == null)
        {
            await DialogService.ShowMessageAsync(this, "OTA details",
                "Compatibility has not been checked yet. Use Check compatibility first.");
            return;
        }
        await DialogService.ShowMessageAsync(this, "OTA update details",
            assessment.Detail + "\r\n\r\n" + assessment.AppleControlDetail);
    }

    private async void EnableButton_Click(object sender, RoutedEventArgs e)
    {
        if (assessment is not { CanEnable: true } || App.Services.Session.IsBusy || operation) return;
        bool confirmed = await DialogService.ConfirmAsync(
            this,
            "Block OTA updates on this device?",
            "This will unload and rename exactly two update daemon plists and keep verified backups:\r\n\r\n" +
            "• com.apple.mobile.softwareupdated.plist\r\n" +
            "• com.apple.softwareupdateservicesd.plist\r\n\r\n" +
            "On-device OTA checks, downloads, and installs will be blocked until you restore updates from this page. " +
            "A computer restore or DFU can still update the device. This is not an Apple MDM/DDM restriction.\r\n\r\n" +
            "Keep the device connected and do not close the app during the operation.",
            "Block OTA updates",
            "Cancel",
            destructive: true);
        if (!confirmed) return;

        DeviceSession session = App.Services.Session;
        operation = true;
        session.ClearOperationMessages();
        session.BeginOperation("Applying the local OTA block...");
        ResultBar.IsOpen = false;
        UpdateUi();
        try
        {
            var progress = new Progress<OtaProgress>(update =>
                session.ReportOperation(update.Percent, update.Status));
            OtaOperationResult result = await App.Services.Ota.EnableAsync(
                session,
                () => DialogService.RequestSshPasswordAsync(this),
                progress);
            InfoBarSeverity severity = result.Success ? InfoBarSeverity.Success : InfoBarSeverity.Error;
            session.CompleteOperation(result.Headline, severity, result.Detail);
            ResultBar.Title = result.Headline;
            ResultBar.Message = result.Detail;
            ResultBar.Severity = severity;
            ResultBar.IsOpen = true;
        }
        catch (Exception error)
        {
            session.CompleteOperation("OTA block failed.", InfoBarSeverity.Error, error.ToString());
            ResultBar.Title = "OTA block failed";
            ResultBar.Message = error.Message;
            ResultBar.Severity = InfoBarSeverity.Error;
            ResultBar.IsOpen = true;
        }
        finally
        {
            operation = false;
            await RefreshAssessmentAsync(promptForSsh: false);
        }
    }

    private async void DisableButton_Click(object sender, RoutedEventArgs e)
    {
        if (assessment is not { CanDisable: true } || App.Services.Session.IsBusy || operation) return;
        bool confirmed = await DialogService.ConfirmAsync(
            this,
            "Restore OTA updates?",
            "This restores both update daemon plists from their verified backups and reloads the services. " +
            "On-device update checks can resume. Restart the device if Settings does not refresh immediately.",
            "Restore updates",
            "Cancel");
        if (!confirmed) return;

        DeviceSession session = App.Services.Session;
        operation = true;
        session.ClearOperationMessages();
        session.BeginOperation("Restoring update daemons...");
        ResultBar.IsOpen = false;
        UpdateUi();
        try
        {
            var progress = new Progress<OtaProgress>(update =>
                session.ReportOperation(update.Percent, update.Status));
            OtaOperationResult result = await App.Services.Ota.DisableAsync(
                session,
                () => DialogService.RequestSshPasswordAsync(this),
                progress);
            InfoBarSeverity severity = result.Success ? InfoBarSeverity.Success : InfoBarSeverity.Error;
            session.CompleteOperation(result.Headline, severity, result.Detail);
            ResultBar.Title = result.Headline;
            ResultBar.Message = result.Detail;
            ResultBar.Severity = severity;
            ResultBar.IsOpen = true;
        }
        catch (Exception error)
        {
            session.CompleteOperation("Restore failed.", InfoBarSeverity.Error, error.ToString());
            ResultBar.Title = "Restore failed";
            ResultBar.Message = error.Message;
            ResultBar.Severity = InfoBarSeverity.Error;
            ResultBar.IsOpen = true;
        }
        finally
        {
            operation = false;
            await RefreshAssessmentAsync(promptForSsh: false);
        }
    }
}
