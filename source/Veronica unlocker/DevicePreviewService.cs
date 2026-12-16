using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace VeronicaUnlocker;

internal enum DevicePreviewImageKind
{
    None,
    Bundled,
    LiveWallpaper,
    LiveScreenshot
}

internal sealed record DevicePreviewInfo(
    string ProductType,
    string MarketingName,
    string DeviceName,
    string ProductVersion,
    string BuildVersion,
    string TruncatedUdid,
    string? AssetPath,
    bool IsMapped,
    bool AssetExists);

internal sealed record DevicePreviewResult(
    DevicePreviewInfo Info,
    DevicePreviewImageKind ImageKind,
    byte[]? ImageBytes,
    string Status,
    bool ScreenshotAvailable,
    string? ErrorDetail = null);

/// <summary>
/// Read-only preview helper for the dashboard panel. Device identity comes from
/// the existing libimobiledevice lockdownd snapshot; this module only maps
/// ProductType to a bundled image and optionally fetches the live wallpaper or
/// an already-available screenshot. No network requests and no auto-mounting.
/// </summary>
internal sealed class DevicePreviewService
{
    private const int MaxImageBytes = 32 * 1024 * 1024;
    private static readonly TimeSpan WallpaperTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ScreenshotTimeout = TimeSpan.FromSeconds(8);

    private static readonly Dictionary<string, string> AssetFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["iPhone4,1"] = "iphone4s-cutout.png",
        ["iPhone9,1"] = "iphone7-cutout.png",
        ["iPhone9,3"] = "iphone7-cutout.png",
        ["iPhone9,2"] = "iphone7-cutout.png",
        ["iPhone9,4"] = "iphone7-cutout.png",
        ["iPhone10,1"] = "iphone8-cutout.png",
        ["iPhone10,4"] = "iphone8-cutout.png",
        ["iPhone10,2"] = "iphone8-cutout.png",
        ["iPhone10,5"] = "iphone8-cutout.png",
        ["iPhone10,3"] = "iphonex-cutout.png",
        ["iPhone10,6"] = "iphonex-cutout.png"
    };

    private static readonly Dictionary<string, string> BuiltInNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["iPhone4,1"] = "iPhone 4s",
        ["iPhone9,1"] = "iPhone 7",
        ["iPhone9,3"] = "iPhone 7",
        ["iPhone9,2"] = "iPhone 7 Plus",
        ["iPhone9,4"] = "iPhone 7 Plus",
        ["iPhone10,1"] = "iPhone 8",
        ["iPhone10,4"] = "iPhone 8",
        ["iPhone10,2"] = "iPhone 8 Plus",
        ["iPhone10,5"] = "iPhone 8 Plus",
        ["iPhone10,3"] = "iPhone X",
        ["iPhone10,6"] = "iPhone X"
    };

    private static readonly Lazy<Dictionary<string, string>> MarketingNames = new(LoadMarketingNames);

    private string libPath = Path.Combine(AppContext.BaseDirectory, "lib");

    internal string LibPath
    {
        get => libPath;
        set => libPath = value;
    }

    internal DevicePreviewInfo Describe(DeviceSnapshot snapshot, string? udidOverride = null)
    {
        string productType = snapshot.Value("ProductType").Trim();
        string deviceName = snapshot.Value("DeviceName").Trim();
        string productVersion = snapshot.Value("ProductVersion").Trim();
        string buildVersion = snapshot.Value("BuildVersion").Trim();
        string udid = (udidOverride ?? snapshot.Udid ?? snapshot.Value("UniqueDeviceID")).Trim();
        if (string.IsNullOrWhiteSpace(udid)) udid = snapshot.Value("UniqueDeviceID").Trim();

        bool mapped = productType.Length > 0 && AssetFileNames.TryGetValue(productType, out _);
        string? assetPath = null;
        bool assetExists = false;
        if (mapped && AssetFileNames.TryGetValue(productType, out string? fileName))
        {
            assetPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "Assets", fileName));
            assetExists = File.Exists(assetPath);
        }

        return new DevicePreviewInfo(
            productType,
            ResolveMarketingName(productType),
            deviceName,
            productVersion,
            buildVersion,
            TruncateUdid(udid),
            assetPath,
            mapped,
            assetExists);
    }

    internal async Task<DevicePreviewResult> LoadAsync(
        string udid,
        DeviceSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        DevicePreviewInfo info = Describe(snapshot, udid);
        if (!info.IsMapped)
        {
            return new DevicePreviewResult(
                info,
                DevicePreviewImageKind.None,
                null,
                "Connected - preview unavailable for this model",
                false);
        }

        if (!info.AssetExists || string.IsNullOrWhiteSpace(info.AssetPath))
        {
            return new DevicePreviewResult(
                info,
                DevicePreviewImageKind.None,
                null,
                "Connected - device image unavailable",
                false,
                "Missing preview asset: " + (info.AssetPath ?? info.ProductType));
        }

        if (string.IsNullOrWhiteSpace(udid))
        {
            return new DevicePreviewResult(
                info,
                DevicePreviewImageKind.Bundled,
                null,
                "Connected - live wallpaper unavailable",
                false,
                "No device UDID.");
        }

        byte[]? wallpaper = await TryGetWallpaperAsync(udid, cancellationToken).ConfigureAwait(false);
        bool screenshotAvailable = await TryProbeScreenshotAsync(udid, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        if (wallpaper is { Length: > 0 })
        {
            return new DevicePreviewResult(
                info,
                DevicePreviewImageKind.LiveWallpaper,
                wallpaper,
                "Connected",
                screenshotAvailable);
        }

        return new DevicePreviewResult(
            info,
            DevicePreviewImageKind.Bundled,
            null,
            "Connected - live wallpaper unavailable",
            screenshotAvailable,
            "Live wallpaper service unavailable.");
    }

    internal async Task<byte[]> CaptureScreenshotAsync(string udid, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(udid))
            throw new InvalidOperationException("No device UDID is available for a live screenshot.");

        return await RunWithTimeoutAsync(
            () => TakeScreenshot(udid),
            ScreenshotTimeout,
            cancellationToken).ConfigureAwait(false);
    }

    internal static string TruncateUdid(string udid)
    {
        string value = udid.Trim();
        if (value.Length <= 16) return value;
        return value[..8] + "…" + value[^4..];
    }

    internal static string ResolveMarketingName(string productType)
    {
        string key = productType.Trim();
        if (key.Length == 0) return "";
        if (MarketingNames.Value.TryGetValue(key, out string? name) && !string.IsNullOrWhiteSpace(name))
            return name;
        return key;
    }

    private async Task<byte[]?> TryGetWallpaperAsync(string udid, CancellationToken cancellationToken)
    {
        try
        {
            return await RunWithTimeoutAsync(
                () => FetchWallpaper(udid),
                WallpaperTimeout,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private async Task<bool> TryProbeScreenshotAsync(string udid, CancellationToken cancellationToken)
    {
        try
        {
            return await RunWithTimeoutAsync(
                () => ProbeScreenshot(udid),
                TimeSpan.FromSeconds(4),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<T> RunWithTimeoutAsync<T>(
        Func<T> action,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        Task<T> task = Task.Run(action, CancellationToken.None);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        try
        {
            return await task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The device service did not respond in time.");
        }
    }

    private byte[] FetchWallpaper(string udid)
    {
        NativeApi api = NativeApi.Get(libPath);
        int result = api.IdeviceNew(out IntPtr device, udid);
        if (result != 0 || device == IntPtr.Zero)
            throw new IOException("Could not open the device (libimobiledevice code " + result + ").");
        try
        {
            result = api.SbservicesClientStartService(device, out IntPtr client, "OmniActivatorPreview");
            if (result != 0 || client == IntPtr.Zero)
                throw new IOException("SpringBoard services unavailable (code " + result + ").");
            try
            {
                result = api.SbservicesGetHomeScreenWallpaperPngData(client, out IntPtr pngData, out ulong pngSize);
                if (result != 0 || pngData == IntPtr.Zero || pngSize == 0 || pngSize > MaxImageBytes)
                    throw new IOException("Wallpaper unavailable (code " + result + ").");
                try
                {
                    byte[] bytes = new byte[checked((int)pngSize)];
                    Marshal.Copy(pngData, bytes, 0, bytes.Length);
                    return bytes;
                }
                finally
                {
                    // libimobiledevice allocates the wallpaper buffer with malloc;
                    // screenshotr_screenshot_free is the exported free wrapper.
                    api.ScreenshotrScreenshotFree(pngData);
                }
            }
            finally
            {
                api.SbservicesClientFree(client);
            }
        }
        finally
        {
            api.IdeviceFree(device);
        }
    }

    private bool ProbeScreenshot(string udid)
    {
        NativeApi api = NativeApi.Get(libPath);
        int result = api.IdeviceNew(out IntPtr device, udid);
        if (result != 0 || device == IntPtr.Zero)
            throw new IOException("Could not open the device (libimobiledevice code " + result + ").");
        try
        {
            result = api.ScreenshotrClientStartService(device, out IntPtr client, "OmniActivatorPreview");
            if (result != 0 || client == IntPtr.Zero) return false;
            api.ScreenshotrClientFree(client);
            return true;
        }
        finally
        {
            api.IdeviceFree(device);
        }
    }

    private byte[] TakeScreenshot(string udid)
    {
        NativeApi api = NativeApi.Get(libPath);
        int result = api.IdeviceNew(out IntPtr device, udid);
        if (result != 0 || device == IntPtr.Zero)
            throw new IOException("Could not open the device (libimobiledevice code " + result + ").");
        try
        {
            result = api.ScreenshotrClientStartService(device, out IntPtr client, "OmniActivatorPreview");
            if (result != 0 || client == IntPtr.Zero)
                throw new IOException("Screenshot service unavailable (code " + result + ").");
            try
            {
                result = api.ScreenshotrTakeScreenshot(client, out IntPtr imageData, out ulong imageSize);
                if (result != 0 || imageData == IntPtr.Zero || imageSize == 0 || imageSize > MaxImageBytes)
                    throw new IOException("Screenshot unavailable (code " + result + ").");
                try
                {
                    byte[] bytes = new byte[checked((int)imageSize)];
                    Marshal.Copy(imageData, bytes, 0, bytes.Length);
                    return bytes;
                }
                finally
                {
                    api.ScreenshotrScreenshotFree(imageData);
                }
            }
            finally
            {
                api.ScreenshotrClientFree(client);
            }
        }
        finally
        {
            api.IdeviceFree(device);
        }
    }

    private static Dictionary<string, string> LoadMarketingNames()
    {
        var names = new Dictionary<string, string>(BuiltInNames, StringComparer.OrdinalIgnoreCase);
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Assets", "DeviceModels.json");
            if (!File.Exists(path)) return names;
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
            if (document.RootElement.ValueKind != JsonValueKind.Object) return names;
            foreach (JsonProperty entry in document.RootElement.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.Object) continue;
                if (!entry.Value.TryGetProperty("name", out JsonElement nameElement)) continue;
                if (nameElement.ValueKind != JsonValueKind.String) continue;
                string? name = nameElement.GetString();
                if (!string.IsNullOrWhiteSpace(name)) names[entry.Name] = name;
            }
        }
        catch
        {
            // The built-in table still covers the bundled preview devices.
        }
        return names;
    }

    private sealed class NativeApi
    {
        private static readonly object Sync = new();
        private static NativeApi? instance;

        internal readonly IdeviceNewFn IdeviceNew;
        internal readonly IdeviceFreeFn IdeviceFree;
        internal readonly SbservicesClientStartServiceFn SbservicesClientStartService;
        internal readonly SbservicesClientFreeFn SbservicesClientFree;
        internal readonly SbservicesGetHomeScreenWallpaperPngDataFn SbservicesGetHomeScreenWallpaperPngData;
        internal readonly ScreenshotrClientStartServiceFn ScreenshotrClientStartService;
        internal readonly ScreenshotrClientFreeFn ScreenshotrClientFree;
        internal readonly ScreenshotrTakeScreenshotFn ScreenshotrTakeScreenshot;
        internal readonly ScreenshotrScreenshotFreeFn ScreenshotrScreenshotFree;

        private NativeApi(string libPath)
        {
            if (!Directory.Exists(libPath))
                throw new DirectoryNotFoundException("The device library folder is missing: " + libPath);

            string? previousDirectory = GetDllDirectory();
            if (!SetDllDirectory(libPath))
                throw new IOException("Could not add the lib folder to the Windows DLL search path.");
            IntPtr deviceModule;
            try
            {
                deviceModule = NativeLibrary.Load(Path.Combine(libPath, "imobiledevice.dll"));
                NativeLibrary.Load(Path.Combine(libPath, "plist.dll"));
            }
            finally
            {
                SetDllDirectory(previousDirectory);
            }

            this.IdeviceNew = Load<IdeviceNewFn>(deviceModule, "idevice_new");
            this.IdeviceFree = Load<IdeviceFreeFn>(deviceModule, "idevice_free");
            this.SbservicesClientStartService =
                Load<SbservicesClientStartServiceFn>(deviceModule, "sbservices_client_start_service");
            this.SbservicesClientFree =
                Load<SbservicesClientFreeFn>(deviceModule, "sbservices_client_free");
            this.SbservicesGetHomeScreenWallpaperPngData =
                Load<SbservicesGetHomeScreenWallpaperPngDataFn>(deviceModule, "sbservices_get_home_screen_wallpaper_pngdata");
            this.ScreenshotrClientStartService =
                Load<ScreenshotrClientStartServiceFn>(deviceModule, "screenshotr_client_start_service");
            this.ScreenshotrClientFree =
                Load<ScreenshotrClientFreeFn>(deviceModule, "screenshotr_client_free");
            this.ScreenshotrTakeScreenshot =
                Load<ScreenshotrTakeScreenshotFn>(deviceModule, "screenshotr_take_screenshot");
            this.ScreenshotrScreenshotFree =
                Load<ScreenshotrScreenshotFreeFn>(deviceModule, "screenshotr_screenshot_free");
        }

        internal static NativeApi Get(string libPath)
        {
            lock (Sync)
            {
                return instance ??= new NativeApi(libPath);
            }
        }

        private static T Load<T>(IntPtr module, string name) where T : Delegate
        {
            IntPtr address = NativeLibrary.GetExport(module, name);
            if (address == IntPtr.Zero)
                throw new EntryPointNotFoundException("The device library is missing " + name + ".");
            return Marshal.GetDelegateForFunctionPointer<T>(address);
        }

        private static string? GetDllDirectory()
        {
            var buffer = new StringBuilder(4096);
            uint length = GetDllDirectoryW((uint)buffer.Capacity, buffer);
            return length > 0 ? buffer.ToString() : null;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetDllDirectory(string? pathName);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetDllDirectoryW(uint bufferLength, StringBuilder buffer);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int IdeviceNewFn(out IntPtr device, [MarshalAs(UnmanagedType.LPUTF8Str)] string udid);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int IdeviceFreeFn(IntPtr device);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int SbservicesClientStartServiceFn(
            IntPtr device,
            out IntPtr client,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string label);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int SbservicesClientFreeFn(IntPtr client);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int SbservicesGetHomeScreenWallpaperPngDataFn(
            IntPtr client,
            out IntPtr pngData,
            out ulong pngSize);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int ScreenshotrClientStartServiceFn(
            IntPtr device,
            out IntPtr client,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string label);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int ScreenshotrClientFreeFn(IntPtr client);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int ScreenshotrTakeScreenshotFn(
            IntPtr client,
            out IntPtr imageData,
            out ulong imageSize);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void ScreenshotrScreenshotFreeFn(IntPtr imageData);
    }
}
