using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace VeronicaUnlocker.Devices.A5A6;

/// <summary>
/// Minimal AFC client for the A5/A6 workspace. It uses the existing
/// lib\imobiledevice.dll that ships with the application and only accesses the
/// device's Downloads folder.
/// </summary>
internal sealed class A5A6AfcClient : IDisposable
{
    private const int AfcFileModeWriteOnly = 3;
    private const int AfcObjectNotFound = 8;
    private const int MaxDirectoryDepth = 12;

    private readonly NativeApi api;
    private IntPtr device;
    private IntPtr client;

    internal A5A6AfcClient(string libPath, string udid)
    {
        if (string.IsNullOrWhiteSpace(udid)) throw new ArgumentException("A device UDID is required.", nameof(udid));
        this.api = NativeApi.Get(libPath);

        int result = this.api.IdeviceNew(out this.device, udid);
        if (result != 0 || this.device == IntPtr.Zero)
            throw new IOException("Could not open the device for A5/A6 file transfer (libimobiledevice code " + result + ").");

        result = this.api.AfcClientStartService(this.device, out this.client, "VeronicaA5A6");
        if (result != 0 || this.client == IntPtr.Zero)
        {
            this.api.IdeviceFree(this.device);
            this.device = IntPtr.Zero;
            throw new IOException("Could not start the AFC service (code " + result + "). " +
                                  "Unlock the device, accept Trust, and confirm the pairing record.");
        }
    }

    internal IReadOnlyList<string> ListDirectory(string path)
    {
        int result = this.api.AfcReadDirectory(this.client, path, out IntPtr entries);
        if (result != 0 || entries == IntPtr.Zero)
            throw new IOException("Could not list " + path + " on the device (AFC " + DescribeError(result) + ").");

        try
        {
            return ReadStringDictionary(entries);
        }
        finally
        {
            this.api.AfcDictionaryFree(entries);
        }
    }

    internal IReadOnlyDictionary<string, string> GetFileInfo(string path)
    {
        int result = this.api.AfcGetFileInfo(this.client, path, out IntPtr entries);
        if (result != 0 || entries == IntPtr.Zero)
            throw new IOException("Could not read " + path + " information (AFC " + DescribeError(result) + ").");

        try
        {
            List<string> values = ReadStringDictionary(entries);
            var dictionary = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i + 1 < values.Count; i += 2) dictionary[values[i]] = values[i + 1];
            return dictionary;
        }
        finally
        {
            this.api.AfcDictionaryFree(entries);
        }
    }

    /// <summary>
    /// Clears /Downloads, waits for the media service to notice the change,
    /// and writes the fake download database. The device is restarted by the
    /// caller afterwards.
    /// </summary>
    internal void PushPayload(string databasePath, byte[] payload, Action<string>? log = null)
    {
        if (payload.Length == 0) throw new InvalidDataException("The A5/A6 payload database is empty.");

        IReadOnlyList<string> entries = this.ListDirectory("Downloads");
        log?.Invoke("Downloads contains " + entries.Count + " entries before cleanup.");
        foreach (string entry in entries)
        {
            if (entry is "." or "..") continue;
            if (entry.Contains('/') || entry.Contains('\\'))
                throw new InvalidDataException("An unexpected Downloads entry was returned: " + entry);
            this.RemoveRecursively("Downloads/" + entry, 0, log);
        }

        int afterCleanup = this.ListDirectory("Downloads").Count;
        log?.Invoke("Downloads contains " + afterCleanup + " entries after cleanup; waiting 3 seconds.");
        Thread.Sleep(3000);

        string target = "Downloads/downloads.28.sqlitedb";
        try { this.RemovePath(target); } catch (IOException) { }

        this.WriteFile(target, payload);
        IReadOnlyDictionary<string, string> info = this.GetFileInfo(target);
        if (!info.TryGetValue("st_size", out string? sizeText) ||
            !long.TryParse(sizeText, out long size) || size != payload.Length)
            throw new InvalidDataException(
                "The uploaded A5/A6 payload size could not be verified (expected " + payload.Length +
                " bytes, device reports " + (sizeText ?? "unknown") + ").");

        log?.Invoke("Uploaded " + databasePath + " to " + target + " (" + size + " bytes, size verified).");
    }

    private void RemoveRecursively(string path, int depth, Action<string>? log)
    {
        if (depth > MaxDirectoryDepth)
            throw new IOException("The Downloads folder is nested too deeply to clean safely: " + path);

        IReadOnlyDictionary<string, string> info;
        try
        {
            info = this.GetFileInfo(path);
        }
        catch (IOException)
        {
            // It may have disappeared between listing and removal.
            return;
        }

        string kind = info.TryGetValue("st_ifmt", out string? value) ? value : "";
        if (kind.Equals("S_IFDIR", StringComparison.OrdinalIgnoreCase))
        {
            IReadOnlyList<string> children = this.ListDirectory(path);
            foreach (string child in children)
            {
                if (child is "." or "..") continue;
                if (child.Contains('/') || child.Contains('\\'))
                    throw new InvalidDataException("An unexpected directory entry was returned: " + child);
                this.RemoveRecursively(path + "/" + child, depth + 1, log);
            }
        }

        this.RemovePath(path);
        log?.Invoke("Removed device path: " + path);
    }

    private void RemovePath(string path)
    {
        int result = this.api.AfcRemovePath(this.client, path);
        if (result != 0 && result != AfcObjectNotFound)
            throw new IOException("Could not remove " + path + " (AFC " + DescribeError(result) + ").");
    }

    private void WriteFile(string path, byte[] payload)
    {
        int result = this.api.AfcFileOpen(this.client, path, AfcFileModeWriteOnly, out ulong handle);
        if (result != 0)
            throw new IOException("Could not open " + path + " for writing (AFC " + DescribeError(result) + ").");

        GCHandle pinned = default;
        try
        {
            pinned = GCHandle.Alloc(payload, GCHandleType.Pinned);
            IntPtr address = pinned.AddrOfPinnedObject();
            int offset = 0;
            while (offset < payload.Length)
            {
                int chunk = Math.Min(256 * 1024, payload.Length - offset);
                result = this.api.AfcFileWrite(this.client, handle, IntPtr.Add(address, offset), (uint)chunk, out uint written);
                if (result != 0)
                    throw new IOException("Could not write " + path + " (AFC " + DescribeError(result) + ").");
                if (written == 0 || written > chunk)
                    throw new IOException("The device accepted an invalid number of payload bytes: " + written + ".");
                offset += (int)written;
            }
        }
        finally
        {
            if (pinned.IsAllocated) pinned.Free();
            int closeResult = this.api.AfcFileClose(this.client, handle);
            if (closeResult != 0) A5A6Log.Write("AFC close for " + path + " returned " + closeResult + ".");
        }
    }

    private static List<string> ReadStringDictionary(IntPtr dictionary)
    {
        var values = new List<string>();
        const int maximumEntries = 100_000;
        for (int index = 0; index < maximumEntries; index++)
        {
            IntPtr item = Marshal.ReadIntPtr(dictionary, index * IntPtr.Size);
            if (item == IntPtr.Zero) break;
            string? text = Marshal.PtrToStringUTF8(item);
            if (text != null) values.Add(text);
        }
        return values;
    }

    private static string DescribeError(int code) => code switch
    {
        1 => "unknown error",
        3 => "not enough resources",
        4 => "read error",
        5 => "write error",
        7 => "invalid argument",
        8 => "object not found",
        9 => "object is a directory",
        10 => "permission denied",
        11 => "service not connected",
        12 => "operation timed out",
        13 => "too much data",
        14 => "end of data",
        15 => "operation not supported",
        16 => "object already exists",
        17 => "object busy",
        18 => "no space left",
        20 => "I/O error",
        23 => "internal error",
        30 => "usbmuxd error",
        33 => "directory not empty",
        _ => "code " + code
    };

    public void Dispose()
    {
        if (this.client != IntPtr.Zero)
        {
            this.api.AfcClientFree(this.client);
            this.client = IntPtr.Zero;
        }
        if (this.device != IntPtr.Zero)
        {
            this.api.IdeviceFree(this.device);
            this.device = IntPtr.Zero;
        }
    }

    private sealed class NativeApi
    {
        private static readonly object Sync = new();
        private static NativeApi? instance;

        internal readonly IdeviceNewFn IdeviceNew;
        internal readonly IdeviceFreeFn IdeviceFree;
        internal readonly AfcClientStartServiceFn AfcClientStartService;
        internal readonly AfcClientFreeFn AfcClientFree;
        internal readonly AfcReadDirectoryFn AfcReadDirectory;
        internal readonly AfcRemovePathFn AfcRemovePath;
        internal readonly AfcFileOpenFn AfcFileOpen;
        internal readonly AfcFileWriteFn AfcFileWrite;
        internal readonly AfcFileCloseFn AfcFileClose;
        internal readonly AfcGetFileInfoFn AfcGetFileInfo;
        internal readonly AfcDictionaryFreeFn AfcDictionaryFree;

        private NativeApi(string libPath)
        {
            string dllPath = Path.Combine(libPath, "imobiledevice.dll");
            if (!File.Exists(dllPath)) throw new FileNotFoundException("The A5/A6 device library is missing.", dllPath);

            string? previousDirectory = GetDllDirectory();
            if (!SetDllDirectory(libPath))
                throw new IOException("Could not add the lib folder to the Windows DLL search path.");
            IntPtr module;
            try
            {
                module = NativeLibrary.Load(dllPath);
            }
            finally
            {
                SetDllDirectory(previousDirectory);
            }

            this.IdeviceNew = Load<IdeviceNewFn>(module, "idevice_new");
            this.IdeviceFree = Load<IdeviceFreeFn>(module, "idevice_free");
            this.AfcClientStartService = Load<AfcClientStartServiceFn>(module, "afc_client_start_service");
            this.AfcClientFree = Load<AfcClientFreeFn>(module, "afc_client_free");
            this.AfcReadDirectory = Load<AfcReadDirectoryFn>(module, "afc_read_directory");
            this.AfcRemovePath = Load<AfcRemovePathFn>(module, "afc_remove_path");
            this.AfcFileOpen = Load<AfcFileOpenFn>(module, "afc_file_open");
            this.AfcFileWrite = Load<AfcFileWriteFn>(module, "afc_file_write");
            this.AfcFileClose = Load<AfcFileCloseFn>(module, "afc_file_close");
            this.AfcGetFileInfo = Load<AfcGetFileInfoFn>(module, "afc_get_file_info");
            this.AfcDictionaryFree = Load<AfcDictionaryFreeFn>(module, "afc_dictionary_free");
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
            if (address == IntPtr.Zero) throw new EntryPointNotFoundException("The A5/A6 device library is missing " + name + ".");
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
        internal delegate int AfcClientStartServiceFn(
            IntPtr device,
            out IntPtr client,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string label);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int AfcClientFreeFn(IntPtr client);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int AfcReadDirectoryFn(
            IntPtr client,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
            out IntPtr entries);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int AfcRemovePathFn(
            IntPtr client,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string path);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int AfcFileOpenFn(
            IntPtr client,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
            int mode,
            out ulong handle);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int AfcFileWriteFn(
            IntPtr client,
            ulong handle,
            IntPtr data,
            uint length,
            out uint written);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int AfcFileCloseFn(IntPtr client, ulong handle);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int AfcGetFileInfoFn(
            IntPtr client,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
            out IntPtr entries);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void AfcDictionaryFreeFn(IntPtr dictionary);
    }
}
