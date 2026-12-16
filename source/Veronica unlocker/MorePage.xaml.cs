using System.ComponentModel;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;

namespace VeronicaUnlocker;

public sealed partial class MorePage : Page
{
    private bool updatingUi;
    private bool subscribed;
    private bool managedLoading;
    private string managedUdid = "";

    public MorePage()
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
        VersionText.Text = "Version " + ProductBrand.Version;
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
            bool busy = session.IsBusy;
            A5A6Row.IsEnabled = !busy;
            RefreshRow.IsEnabled = !busy && !session.IsRefreshing;
            OtaRow.IsEnabled = !busy;

            if (!session.HasDevice)
            {
                managedUdid = "";
                SetManagedPill(SupervisionPill, SupervisionText, "Supervision —", null);
                SetManagedPill(MdmPill, MdmText, "MDM —", null);
            }
            else if (!managedLoading &&
                     !string.Equals(managedUdid, session.Udid, StringComparison.OrdinalIgnoreCase))
            {
                _ = RefreshManagedStatusAsync();
            }

            AppThemePreference preference = ThemeService.Preference;
            int index = preference switch
            {
                AppThemePreference.Light => 1,
                AppThemePreference.Dark => 2,
                _ => 0
            };
            if (ThemeComboBox.SelectedIndex != index)
                ThemeComboBox.SelectedIndex = index;
        }
        finally
        {
            updatingUi = false;
        }
    }

    private async Task RefreshManagedStatusAsync()
    {
        DeviceSession session = App.Services.Session;
        string udid = session.Udid;
        if (string.IsNullOrWhiteSpace(udid)) return;
        managedLoading = true;
        try
        {
            SupervisionState supervision = await session.ReadSupervisionStateAsync();
            MdmEnrollmentState mdm = await session.ReadMdmEnrollmentStateAsync();
            if (!string.Equals(session.Udid, udid, StringComparison.OrdinalIgnoreCase)) return;
            managedUdid = udid;

            SetManagedPill(SupervisionPill, SupervisionText, supervision switch
            {
                SupervisionState.Supervised => "Supervised",
                SupervisionState.NotSupervised => "Not supervised",
                _ => "Supervision unknown"
            }, supervision switch
            {
                SupervisionState.Supervised => Color.FromArgb(255, 255, 240, 214),
                SupervisionState.NotSupervised => Color.FromArgb(255, 236, 236, 240),
                _ => Color.FromArgb(255, 236, 236, 240)
            });

            SetManagedPill(MdmPill, MdmText, mdm switch
            {
                MdmEnrollmentState.Enrolled => "MDM enrolled",
                MdmEnrollmentState.NotEnrolled => "No MDM",
                _ => "MDM not reported"
            }, mdm switch
            {
                MdmEnrollmentState.Enrolled => Color.FromArgb(255, 255, 240, 214),
                MdmEnrollmentState.NotEnrolled => Color.FromArgb(255, 236, 236, 240),
                _ => Color.FromArgb(255, 236, 236, 240)
            });
        }
        catch
        {
            managedUdid = udid;
            SetManagedPill(SupervisionPill, SupervisionText, "Supervision unknown", null);
            SetManagedPill(MdmPill, MdmText, "MDM unknown", null);
        }
        finally
        {
            managedLoading = false;
        }
    }

    private static void SetManagedPill(Border pill, TextBlock text, string label, Color? background)
    {
        text.Text = label;
        if (background is Color color)
        {
            pill.Background = new SolidColorBrush(color);
            text.Foreground = new SolidColorBrush(Color.FromArgb(255, 82, 82, 94));
        }
        else
        {
            pill.Background = new SolidColorBrush(Color.FromArgb(255, 236, 236, 240));
            text.Foreground = new SolidColorBrush(Color.FromArgb(255, 82, 82, 94));
        }
    }

    private void A5A6Row_Click(object sender, RoutedEventArgs e) => App.MainWindow?.OpenA5A6Page();

    private void OtaRow_Click(object sender, RoutedEventArgs e) => App.MainWindow?.NavigateToOta();

    private async void RefreshRow_Click(object sender, RoutedEventArgs e)
    {
        if (App.Services.Session.IsBusy) return;
        await App.Services.Session.RefreshAsync();
        ShowAction("Device information refreshed", "The latest USB and device information is shown on the dashboard.", InfoBarSeverity.Success);
    }

    private async void TestAlertRow_Click(object sender, RoutedEventArgs e)
    {
        DeviceSession session = App.Services.Session;
        if (session.IsBusy || !session.CanUseSsh) return;

        bool confirmed = await DialogService.ConfirmAsync(
            this,
            "Send test alert?",
            "This sends a test completion alert through the existing checkm8 SSH session. " +
            "The device must be jailbroken and reachable over USB.",
            "Send test alert",
            "Cancel");
        if (!confirmed) return;

        session.ClearOperationMessages();
        session.BeginOperation("Sending test alert...");
        ActionBar.IsOpen = false;
        try
        {
            CompletionNoticeResult result = await App.Services.Activation.RunAlertTestAsync(
                () => DialogService.RequestSshPasswordAsync(this));
            bool accepted = result.AlertAcknowledged || result.AlertSubmitted;
            InfoBarSeverity severity = result.AlertAcknowledged
                ? InfoBarSeverity.Success
                : result.AlertSubmitted
                    ? InfoBarSeverity.Warning
                    : InfoBarSeverity.Error;
            string title = result.AlertAcknowledged
                ? "Test alert confirmed on the device"
                : result.AlertSubmitted
                    ? "Test alert submitted"
                    : "Test alert failed";
            session.CompleteOperation(title, severity, result.Detail);
            ShowAction(title, result.Detail, severity);
        }
        catch (Exception error)
        {
            session.CompleteOperation("Test alert failed.", InfoBarSeverity.Error, error.ToString());
            ShowAction("Test alert failed", error.Message, InfoBarSeverity.Error);
        }
    }

    private void CopyDiagnosticsRow_Click(object sender, RoutedEventArgs e)
    {
        DeviceSession session = App.Services.Session;
        var text = new StringBuilder();
        text.AppendLine(ProductBrand.Name + " " + ProductBrand.Version);
        text.AppendLine("Generated: " + DateTimeOffset.Now.ToString("O"));
        text.AppendLine("Status: " + session.ConnectionStatus);
        text.AppendLine("Model: " + session.ModelName);
        text.AppendLine("ProductType: " + session.ProductType);
        text.AppendLine("iOS: " + session.IosVersion + " (" + session.BuildVersion + ")");
        text.AppendLine("Serial: " + session.SerialNumber);
        text.AppendLine("UDID: " + session.Udid);
        text.AppendLine("Support: " + session.SupportLabel);
        text.AppendLine();
        text.AppendLine("Connection detail:");
        text.AppendLine(session.ConnectionDetail);
        text.AppendLine();
        text.AppendLine("Recent logs:");

        try
        {
            foreach (string file in Directory.EnumerateFiles(AppLog.LogsDirectory, "*.log")
                         .OrderByDescending(File.GetLastWriteTimeUtc)
                         .Take(4))
            {
                text.AppendLine("--- " + Path.GetFileName(file) + " ---");
                foreach (string line in File.ReadLines(file).TakeLast(50))
                    text.AppendLine(line);
                text.AppendLine();
            }
        }
        catch (Exception error)
        {
            text.AppendLine("Log read error: " + error.Message);
        }

        bool copied = ClipboardService.SetText(text.ToString());
        ShowAction("Diagnostics copied",
            copied
                ? "Device details and recent logs were copied to the clipboard."
                : "The clipboard is unavailable. Open the logs folder instead.",
            copied ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
    }

    private void OpenLogsRow_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            AppLog.OpenLogsFolder();
        }
        catch (Exception error)
        {
            ShowAction("Could not open the logs folder", error.Message, InfoBarSeverity.Error);
        }
    }

    private void ResetSshRow_Click(object sender, RoutedEventArgs e)
    {
        DeviceSshSession.ResetPassword();
        ShowAction("SSH session reset", "The cached SSH password was cleared. The next SSH operation will use the default password first.",
            InfoBarSeverity.Success);
    }

    private async void AboutRow_Click(object sender, RoutedEventArgs e)
    {
        var content = new StackPanel { Spacing = 12, Width = 420 };
        content.Children.Add(new Image
        {
            Source = new BitmapImage(new Uri("ms-appx:///Assets/banner.jpg")),
            Height = 158,
            Stretch = Stretch.UniformToFill
        });

        var identity = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        identity.Children.Add(new Border
        {
            Width = 52,
            Height = 52,
            CornerRadius = new CornerRadius(12),
            Child = new Image
            {
                Source = new BitmapImage(new Uri("ms-appx:///Assets/logo.jpg")),
                Stretch = Stretch.UniformToFill
            }
        });
        var identityText = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        identityText.Children.Add(new TextBlock { Text = ProductBrand.Name, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        identityText.Children.Add(new TextBlock { Text = "Version " + ProductBrand.Version, Opacity = 0.7, FontSize = 12 });
        identity.Children.Add(identityText);
        content.Children.Add(identity);

        content.Children.Add(new TextBlock
        {
            Text = "The OmniActivator is best tool for unlock any Apple Devices and this tool builded for safe and low cost " +
                   "Will be for free in first time ",
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(new TextBlock
        {
            Text = "Enjoy :)  " +
                   "made by 0xdevil ",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Opacity = 0.75
        });
      

        await DialogService.ShowContentAsync(this, "About " + ProductBrand.Name, content);
    }

    private void ThemeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updatingUi) return;
        if (ThemeComboBox.SelectedItem is ComboBoxItem { Tag: string tag } &&
            Enum.TryParse(tag, true, out AppThemePreference preference))
            ThemeService.Apply(preference);
    }

    private void ShowAction(string title, string message, InfoBarSeverity severity)
    {
        ActionBar.Title = title;
        ActionBar.Message = message;
        ActionBar.Severity = severity;
        ActionBar.IsOpen = true;
    }
}
