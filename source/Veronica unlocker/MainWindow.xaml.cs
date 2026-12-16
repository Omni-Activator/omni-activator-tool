using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;

namespace VeronicaUnlocker;

public sealed partial class MainWindow : Window
{
    private bool suppressSelection;
    private bool closeConfirmed;
    private bool closeDialogOpen;
    private string currentTag = "";

    public MainWindow()
    {
        InitializeComponent();
        Title = ProductBrand.Name;
        VersionBadgeText.Text = "v" + ProductBrand.Version;
        AppWindow.Resize(new SizeInt32(1220, 840));

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        try
        {
            AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        }
        catch
        {
            // Tall caption buttons are unavailable on some Windows builds.
        }
        UpdateTitleBarInsets();

        try { AppWindow.SetIcon(ProductBrand.IconPath); } catch { }
        ThemeService.ApplyBackdrop(this);
        RootGrid.ActualThemeChanged += (_, _) => ThemeService.UpdateTitleBar(RootGrid);
        RootGrid.SizeChanged += (_, _) => UpdateTitleBarInsets();
        AppWindow.Closing += OnClosing;
        Closed += (_, _) => App.Services.Session.Dispose();

        App.RegisterMainWindow(this);
        NavigateToTag("dashboard");
    }

    internal void OpenA5A6Page()
    {
        if (App.Services.Session.IsBusy) return;
        suppressSelection = true;
        NavView.SelectedItem = null;
        suppressSelection = false;
        NavView.IsBackButtonVisible = NavigationViewBackButtonVisible.Visible;
        NavView.IsBackEnabled = true;
        currentTag = "a5a6";
        if (ContentFrame.CurrentSourcePageType != typeof(A5A6Page))
            ContentFrame.Navigate(typeof(A5A6Page));
    }

    internal void NavigateToMore()
    {
        NavigateToTag("more");
    }

    internal void NavigateToOta()
    {
        NavigateToTag("ota");
    }

    private void UpdateTitleBarInsets()
    {
        try
        {
            LeftPaddingColumn.Width = new GridLength(AppWindow.TitleBar.LeftInset);
            RightPaddingColumn.Width = new GridLength(AppWindow.TitleBar.RightInset);
        }
        catch
        {
        }
    }

    private void NavigateToTag(string tag)
    {
        if (App.Services.Session.IsBusy && tag != currentTag)
        {
            RestoreNavigationSelection();
            return;
        }
        suppressSelection = true;
        NavView.SelectedItem = tag switch
        {
            "dashboard" => DashboardItem,
            "ota" => OtaItem,
            "more" => MoreItem,
            _ => NavView.SelectedItem
        };
        suppressSelection = false;
        NavView.IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed;
        currentTag = tag;

        Type pageType = tag switch
        {
            "ota" => typeof(OtaPage),
            "more" => typeof(MorePage),
            _ => typeof(DashboardPage)
        };
        if (ContentFrame.CurrentSourcePageType != pageType)
            ContentFrame.Navigate(pageType);
    }

    private void RestoreNavigationSelection()
    {
        suppressSelection = true;
        NavView.SelectedItem = currentTag switch
        {
            "ota" => OtaItem,
            "more" => MoreItem,
            _ => DashboardItem
        };
        suppressSelection = false;
    }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (suppressSelection) return;
        if (args.SelectedItem is NavigationViewItem { Tag: string tag })
            NavigateToTag(tag);
    }

    private void NavView_BackRequested(NavigationView sender, NavigationViewBackRequestedEventArgs args)
    {
        NavigateToTag("more");
    }

    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (closeConfirmed || !App.Services.Session.IsBusy) return;
        args.Cancel = true;
        if (closeDialogOpen) return;
        closeDialogOpen = true;
        try
        {
            bool close = await DialogService.ConfirmAsync(
                RootGrid,
                "An operation is still running",
                "Closing now can interrupt a device operation. Wait for it to finish unless the device is disconnected or the operation is stuck.",
                "Close anyway",
                "Keep working",
                destructive: true);
            if (close)
            {
                closeConfirmed = true;
                Close();
            }
        }
        finally
        {
            closeDialogOpen = false;
        }
    }
}
