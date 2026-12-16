namespace VeronicaUnlocker;

internal static class ProductBrand
{
    internal const string Name = "OmniActivator";
    internal const string Version = "2.0.0";
    internal const string CompletionMessage = "The operation completed successfully.\nPlease finish iPhone setup manually.";

    internal static string AssetsDirectory => Path.Combine(AppContext.BaseDirectory, "Assets");
    internal static string LogoPath => Path.Combine(AssetsDirectory, "logo.jpg");
    internal static string BannerPath => Path.Combine(AssetsDirectory, "banner.jpg");
    internal static string IconPath => Path.Combine(AssetsDirectory, "app.ico");
}
