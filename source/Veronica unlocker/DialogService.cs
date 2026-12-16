using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace VeronicaUnlocker;

internal static class DialogService
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    internal static async Task<bool> ConfirmAsync(
        FrameworkElement owner,
        string title,
        string message,
        string primaryText,
        string closeText = "Cancel",
        bool destructive = false)
    {
        await Gate.WaitAsync();
        try
        {
            var content = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 21
            };
            var dialog = new ContentDialog
            {
                Title = title,
                Content = content,
                PrimaryButtonText = primaryText,
                CloseButtonText = closeText,
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = owner.XamlRoot,
                RequestedTheme = owner.ActualTheme
            };
            if (destructive)
                dialog.PrimaryButtonStyle = (Style)Application.Current.Resources["AccentButtonStyle"];
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        finally
        {
            Gate.Release();
        }
    }

    internal static async Task ShowMessageAsync(
        FrameworkElement owner, string title, string message, string closeText = "OK")
    {
        await Gate.WaitAsync();
        try
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, LineHeight = 21 },
                CloseButtonText = closeText,
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = owner.XamlRoot,
                RequestedTheme = owner.ActualTheme
            };
            await dialog.ShowAsync();
        }
        finally
        {
            Gate.Release();
        }
    }

    internal static async Task ShowContentAsync(
        FrameworkElement owner, string title, UIElement content, string closeText = "Close")
    {
        await Gate.WaitAsync();
        try
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = content,
                CloseButtonText = closeText,
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = owner.XamlRoot,
                RequestedTheme = owner.ActualTheme
            };
            await dialog.ShowAsync();
        }
        finally
        {
            Gate.Release();
        }
    }

    internal static async Task<string?> RequestSshPasswordAsync(FrameworkElement owner)
    {
        await Gate.WaitAsync();
        try
        {
            var password = new PasswordBox
            {
                PlaceholderText = "Root SSH password",
                PasswordRevealMode = PasswordRevealMode.Hidden,
                Header = "SSH password"
            };
            var show = new CheckBox { Content = "Show password", Margin = new Thickness(0, 8, 0, 0) };
            show.Checked += (_, _) => password.PasswordRevealMode = PasswordRevealMode.Visible;
            show.Unchecked += (_, _) => password.PasswordRevealMode = PasswordRevealMode.Hidden;
            var content = new StackPanel { Spacing = 10, Width = 380 };
            content.Children.Add(new TextBlock
            {
                Text = "The device rejected the default SSH password. Enter the root password for this jailbroken device.",
                TextWrapping = TextWrapping.Wrap
            });
            content.Children.Add(password);
            content.Children.Add(show);
            content.Children.Add(new TextBlock
            {
                Text = "The password is used for this device session only and is never written to disk.",
                FontSize = 12,
                Opacity = 0.7,
                TextWrapping = TextWrapping.Wrap
            });

            var dialog = new ContentDialog
            {
                Title = "SSH authentication",
                Content = content,
                PrimaryButtonText = "Connect",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                IsPrimaryButtonEnabled = false,
                XamlRoot = owner.XamlRoot,
                RequestedTheme = owner.ActualTheme
            };
            password.PasswordChanged += (_, _) =>
                dialog.IsPrimaryButtonEnabled = password.Password.Length > 0;

            ContentDialogResult result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary) return null;
            string value = password.Password;
            password.Password = "";
            return value;
        }
        finally
        {
            Gate.Release();
        }
    }
}