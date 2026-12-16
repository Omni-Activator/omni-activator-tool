using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace VeronicaUnlocker;

internal enum AppThemePreference
{
    System,
    Light,
    Dark
}

internal static class ThemeService
{
    private static bool hasSystemBackdrop;

    internal static AppThemePreference Preference { get; private set; } = AppThemePreference.System;

    internal static void Initialize(AppThemePreference preference) => Preference = preference;

    internal static void Apply(AppThemePreference preference)
    {
        Preference = preference;
        AppSettings.SaveTheme(preference);
        if (App.MainWindow?.Content is not FrameworkElement root) return;
        ElementTheme theme = preference switch
        {
            AppThemePreference.Light => ElementTheme.Light,
            AppThemePreference.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        root.RequestedTheme = theme;
        ApplyWindowBackground(preference);
        root.DispatcherQueue.TryEnqueue(() => UpdateTitleBar(root));
    }

    internal static void ApplyBackdrop(Window window)
    {
        try
        {
            if (MicaController.IsSupported())
            {
                window.SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
                hasSystemBackdrop = true;
                return;
            }
            if (DesktopAcrylicController.IsSupported())
            {
                window.SystemBackdrop = new DesktopAcrylicBackdrop();
                hasSystemBackdrop = true;
                return;
            }
        }
        catch
        {
            // Fall through to the solid application background.
        }

        hasSystemBackdrop = false;
        if (window.Content is Panel panel)
            panel.Background = (Brush)Application.Current.Resources["ApplicationPageBackgroundThemeBrush"];
    }

    private static void ApplyWindowBackground(AppThemePreference preference)
    {
        if (App.MainWindow?.Content is not Panel panel) return;
        panel.Background = preference switch
        {
            AppThemePreference.Light => new SolidColorBrush(Color.FromArgb(255, 243, 243, 243)),
            AppThemePreference.Dark => new SolidColorBrush(Color.FromArgb(255, 32, 32, 32)),
            _ when hasSystemBackdrop => new SolidColorBrush(Colors.Transparent),
            _ => (Brush)Application.Current.Resources["ApplicationPageBackgroundThemeBrush"]
        };
    }

    internal static void UpdateTitleBar(FrameworkElement root)
    {
        try
        {
            if (App.MainWindow is not { } window) return;
            bool light = root.ActualTheme == ElementTheme.Light;
            Color foreground = light ? Color.FromArgb(255, 31, 31, 31) : Color.FromArgb(255, 243, 243, 243);
            Color inactive = light ? Color.FromArgb(255, 95, 95, 95) : Color.FromArgb(255, 160, 160, 160);
            var titleBar = window.AppWindow.TitleBar;
            titleBar.ButtonBackgroundColor = Colors.Transparent;
            titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
            titleBar.ButtonForegroundColor = foreground;
            titleBar.ButtonInactiveForegroundColor = inactive;
            titleBar.ButtonHoverBackgroundColor = light ? Color.FromArgb(22, 0, 0, 0) : Color.FromArgb(30, 255, 255, 255);
            titleBar.ButtonHoverForegroundColor = foreground;
            titleBar.ButtonPressedBackgroundColor = light ? Color.FromArgb(40, 0, 0, 0) : Color.FromArgb(48, 255, 255, 255);
            titleBar.ButtonPressedForegroundColor = foreground;
        }
        catch
        {
            // The default caption colors are used if a custom title bar is unavailable.
        }
    }
}