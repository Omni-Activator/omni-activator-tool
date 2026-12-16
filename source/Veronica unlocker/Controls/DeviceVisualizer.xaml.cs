using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace VeronicaUnlocker.Controls;

internal enum PreviewRenderOutcome
{
    None,
    Bundled,
    LiveWallpaper,
    LiveScreenshot,
    BundledFallback
}

public sealed partial class DeviceVisualizer : UserControl
{
    private const double MaxPreviewWidth = 280;
    private const double MaxPreviewHeight = 360;

    public DeviceVisualizer()
    {
        InitializeComponent();
    }

    internal void RenderInfo(DevicePreviewInfo info, bool connected, bool loading)
    {
        if (!connected)
        {
            Clear();
            return;
        }

        InfoPanel.Visibility = Visibility.Visible;
        DeviceNameText.Text = ValueOrDash(info.DeviceName);
        ModelText.Text = ValueOrDash(info.MarketingName);
        ProductTypeText.Text = ValueOrDash(info.ProductType);
        IosVersionText.Text = ValueOrDash(info.ProductVersion);
        BuildVersionText.Text = ValueOrDash(info.BuildVersion);
        UdidText.Text = ValueOrDash(info.TruncatedUdid);
        SetLoading(loading);

        AutomationProperties.SetName(this,
            string.IsNullOrWhiteSpace(info.MarketingName)
                ? "Connected device preview"
                : info.MarketingName + " preview");
        AutomationProperties.SetHelpText(this,
            "Device info read from the connected device. " +
            (info.IsMapped ? "Preview image available." : "Model is not in the bundled preview table."));
    }

    internal void SetLoading(bool loading)
    {
        LoadingRing.IsActive = loading;
        LoadingRing.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void Clear()
    {
        ClearImage();
        InfoPanel.Visibility = Visibility.Collapsed;
        DeviceNameText.Text = "";
        ModelText.Text = "";
        ProductTypeText.Text = "";
        IosVersionText.Text = "";
        BuildVersionText.Text = "";
        UdidText.Text = "";
        SetLoading(false);
        AutomationProperties.SetName(this, "No device connected");
        AutomationProperties.SetHelpText(this, "");
    }

    internal void ClearImage()
    {
        PreviewImage.Source = null;
        PreviewImage.Width = double.NaN;
        PreviewImage.Height = double.NaN;
        PreviewArea.Visibility = Visibility.Collapsed;
    }

    internal async Task<PreviewRenderOutcome> ApplyResultAsync(
        DevicePreviewResult result,
        CancellationToken cancellationToken)
    {
        DevicePreviewInfo info = result.Info;
        switch (result.ImageKind)
        {
            case DevicePreviewImageKind.LiveWallpaper:
                return await ShowLiveWallpaperAsync(info, result.ImageBytes, cancellationToken);

            case DevicePreviewImageKind.LiveScreenshot:
                return await ShowScreenshotAsync(info, result.ImageBytes, cancellationToken);

            case DevicePreviewImageKind.Bundled:
                return await ShowBundledAsync(info, cancellationToken);

            default:
                ClearImage();
                return PreviewRenderOutcome.None;
        }
    }

    internal async Task<PreviewRenderOutcome> ShowLiveWallpaperAsync(
        DevicePreviewInfo info,
        byte[]? wallpaperBytes,
        CancellationToken cancellationToken)
    {
        if (wallpaperBytes is not { Length: > 0 } ||
            string.IsNullOrWhiteSpace(info.AssetPath) ||
            !File.Exists(info.AssetPath))
        {
            ClearImage();
            return PreviewRenderOutcome.None;
        }

        try
        {
            // The bundled artwork is a complete device mockup, so there are no
            // screen-area coordinates for overlaying the wallpaper. Use the
            // bundled image's real pixel dimensions to size the preview instead,
            // which keeps the device's aspect ratio without guessing coordinates.
            (BitmapImage? bundledBitmap, int bundledWidth, int bundledHeight) =
                await DecodeFileAsync(info.AssetPath, cancellationToken);
            if (bundledBitmap == null || bundledWidth <= 0 || bundledHeight <= 0)
            {
                ClearImage();
                return PreviewRenderOutcome.None;
            }

            try
            {
                (BitmapImage? wallpaperBitmap, int _, int _) =
                    await DecodeBytesAsync(wallpaperBytes, cancellationToken);
                if (wallpaperBitmap != null)
                {
                    ShowBitmap(wallpaperBitmap, bundledWidth, bundledHeight);
                    return PreviewRenderOutcome.LiveWallpaper;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Fall through to the bundled device image below.
            }

            ShowBitmap(bundledBitmap, bundledWidth, bundledHeight);
            return PreviewRenderOutcome.BundledFallback;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            ClearImage();
            return PreviewRenderOutcome.None;
        }
    }

    internal async Task<PreviewRenderOutcome> ShowScreenshotAsync(
        DevicePreviewInfo info,
        byte[]? imageBytes,
        CancellationToken cancellationToken)
    {
        if (imageBytes is { Length: > 0 })
        {
            try
            {
                (BitmapImage? screenshot, int width, int height) =
                    await DecodeBytesAsync(imageBytes, cancellationToken);
                if (screenshot != null && width > 0 && height > 0)
                {
                    ShowBitmap(screenshot, width, height);
                    return PreviewRenderOutcome.LiveScreenshot;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Fall through to the bundled device image below.
            }
        }

        return await ShowBundledAsync(info, cancellationToken) == PreviewRenderOutcome.Bundled
            ? PreviewRenderOutcome.BundledFallback
            : PreviewRenderOutcome.None;
    }

    internal async Task<PreviewRenderOutcome> ShowBundledAsync(
        DevicePreviewInfo info,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(info.AssetPath) || !File.Exists(info.AssetPath))
        {
            ClearImage();
            return PreviewRenderOutcome.None;
        }

        try
        {
            (BitmapImage? bitmap, int width, int height) =
                await DecodeFileAsync(info.AssetPath, cancellationToken);
            if (bitmap == null || width <= 0 || height <= 0)
            {
                ClearImage();
                return PreviewRenderOutcome.None;
            }
            ShowBitmap(bitmap, width, height);
            return PreviewRenderOutcome.Bundled;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            ClearImage();
            return PreviewRenderOutcome.None;
        }
    }

    private static async Task<(BitmapImage? Bitmap, int Width, int Height)> DecodeFileAsync(
        string path,
        CancellationToken cancellationToken)
    {
        byte[] bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(true);
        return await DecodeBytesAsync(bytes, cancellationToken).ConfigureAwait(true);
    }

    private static async Task<(BitmapImage? Bitmap, int Width, int Height)> DecodeBytesAsync(
        byte[] bytes,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using InMemoryRandomAccessStream stream = new();
        await stream.WriteAsync(bytes.AsBuffer()).AsTask(cancellationToken).ConfigureAwait(true);
        stream.Seek(0);

        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream).AsTask(cancellationToken).ConfigureAwait(true);
        int width = checked((int)decoder.PixelWidth);
        int height = checked((int)decoder.PixelHeight);
        if (width <= 0 || height <= 0) return (null, 0, 0);

        stream.Seek(0);
        var bitmap = new BitmapImage();
        await bitmap.SetSourceAsync(stream).AsTask(cancellationToken).ConfigureAwait(true);
        return (bitmap, width, height);
    }

    private void ShowBitmap(BitmapImage bitmap, int pixelWidth, int pixelHeight)
    {
        double scale = Math.Min(
            MaxPreviewWidth / pixelWidth,
            MaxPreviewHeight / pixelHeight);
        // Never upscale small artwork beyond its natural size.
        scale = Math.Min(scale, 1.0);
        double width = Math.Round(pixelWidth * scale, 2);
        double height = Math.Round(pixelHeight * scale, 2);

        PreviewImage.Width = width;
        PreviewImage.Height = height;
        PreviewImage.Source = bitmap;
        PreviewArea.Visibility = Visibility.Visible;
    }

    private static string ValueOrDash(string value) =>
        string.IsNullOrWhiteSpace(value) ? "—" : value;
}
