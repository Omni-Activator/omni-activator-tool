using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace VeronicaUnlocker;

public partial class App : Application
{
    internal static new App Current => (App)Application.Current;
    internal static AppServices Services { get; private set; } = null!;
    internal static MainWindow? MainWindow { get; private set; }

    public App()
    {
        InitializeComponent();
        Services = new AppServices(DispatcherQueue.GetForCurrentThread());
        UnhandledException += (_, args) =>
        {
            AppLog.Write("application.log", "Unhandled: " + args.Exception);
            args.Handled = false;
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        AppSettings.Load();
        ThemeService.Initialize(AppSettings.Theme);
        MainWindow = new MainWindow();
        MainWindow.Activate();
        Services.Session.Start();
    }

    internal static void RegisterMainWindow(MainWindow window)
    {
        MainWindow = window;
        ThemeService.Apply(ThemeService.Preference);
    }
}
