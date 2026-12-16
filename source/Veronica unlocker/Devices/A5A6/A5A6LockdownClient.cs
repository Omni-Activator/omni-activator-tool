using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;

namespace VeronicaUnlocker.Devices.A5A6;

/// <summary>
/// Minimal lockdown client for the A5/A6 workspace. It is used only for the
/// opt-in setup preferences step; activation itself continues to use AFC,
/// diagnostics, and the local HTTP service.
/// </summary>
internal sealed class A5A6LockdownClient : IDisposable
{
    private readonly NativeApi api;
    private IntPtr device;
    private IntPtr client;

    internal A5A6LockdownClient(string libPath, string udid)
    {
        if (string.IsNullOrWhiteSpace(udid)) throw new ArgumentException("A device UDID is required.", nameof(udid));
        this.api = NativeApi.Get(libPath);

        int result = this.api.IdeviceNew(out this.device, udid);
        if (result != 0 || this.device == IntPtr.Zero)
            throw new IOException("Could not open the device for the setup preferences step (libimobiledevice code " +
                                  result + ").");

        result = this.api.LockdowndClientNewWithHandshake(this.device, out this.client, "OmniActivatorA5A6");
        if (result != 0 || this.client == IntPtr.Zero)
        {
            this.api.IdeviceFree(this.device);
            this.device = IntPtr.Zero;
            throw new IOException("Could not start a lockdown session for the setup preferences step (code " +
                                  result + "). Unlock the device and accept Trust.");
        }
    }

    internal XDocument ReadDomain(string domain)
    {
        int result = this.api.LockdowndGetValue(this.client, domain, null, out IntPtr value);
        if (result != 0 || value == IntPtr.Zero)
            throw new IOException("Could not read the " + domain + " setup domain (code " + result + ").");
        try
        {
            return SetupPreferences.Read(Encoding.UTF8.GetBytes(this.api.ReadPlistXml(value)));
        }
        finally
        {
            this.api.PlistFree(value);
        }
    }

    internal string? ReadStringValue(string? domain, string key)
    {
        int result = this.api.LockdowndGetValue(this.client, domain, key, out IntPtr value);
        if (result != 0 || value == IntPtr.Zero) return null;
        try
        {
            XDocument document = XDocument.Parse(this.api.ReadPlistXml(value));
            XElement? root = document.Root;
            XElement? scalar = root?.Name == "plist" ? root.Elements().FirstOrDefault() : root;
            return scalar?.Name == "string" ? scalar.Value : null;
        }
        finally
        {
            this.api.PlistFree(value);
        }
    }

    internal void SetBool(string domain, string key, bool value)
    {
        IntPtr plist = this.api.PlistNewBool(value ? (byte)1 : (byte)0);
        this.SetValue(domain, key, plist);
    }

    internal void SetString(string domain, string key, string value)
    {
        IntPtr plist = this.api.PlistNewString(value);
        this.SetValue(domain, key, plist);
    }

    internal void SetUint(string domain, string key, ulong value)
    {
        IntPtr plist = this.api.PlistNewUint(value);
        this.SetValue(domain, key, plist);
    }

    private void SetValue(string domain, string key, IntPtr value)
    {
        if (value == IntPtr.Zero) throw new InvalidOperationException("The setup preference value could not be created.");
        // lockdownd_set_value takes ownership of the plist node, including on
        // failure, so it must not be freed by managed code afterwards.
        int result = this.api.LockdowndSetValue(this.client, domain, key, value);
        if (result != 0)
            throw new IOException("The device rejected setup preference " + key + " (code " + result + ").");
    }

    public void Dispose()
    {
        if (this.client != IntPtr.Zero)
        {
            this.api.LockdowndClientFree(this.client);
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
        internal readonly LockdowndClientNewWithHandshakeFn LockdowndClientNewWithHandshake;
        internal readonly LockdowndClientFreeFn LockdowndClientFree;
        internal readonly LockdowndGetValueFn LockdowndGetValue;
        internal readonly LockdowndSetValueFn LockdowndSetValue;
        internal readonly PlistNewBoolFn PlistNewBool;
        internal readonly PlistNewStringFn PlistNewString;
        internal readonly PlistNewUintFn PlistNewUint;
        internal readonly PlistToXmlFn PlistToXml;
        internal readonly PlistToXmlFreeFn PlistToXmlFree;
        internal readonly PlistFreeFn PlistFree;

        private NativeApi(string libPath)
        {
            if (!Directory.Exists(libPath))
                throw new DirectoryNotFoundException("The device library folder is missing: " + libPath);

            // imobiledevice.dll links against the small plist.dll in the same
            // folder. Add that folder to the Windows DLL search path while both
            // modules are loaded.
            string? previousDirectory = GetDllDirectory();
            if (!SetDllDirectory(libPath))
                throw new IOException("Could not add the lib folder to the Windows DLL search path.");
            IntPtr deviceModule;
            IntPtr plistModule;
            try
            {
                deviceModule = NativeLibrary.Load(Path.Combine(libPath, "imobiledevice.dll"));
                plistModule = NativeLibrary.Load(Path.Combine(libPath, "plist.dll"));
            }
            finally
            {
                SetDllDirectory(previousDirectory);
            }

            this.IdeviceNew = Load<IdeviceNewFn>(deviceModule, "idevice_new");
            this.IdeviceFree = Load<IdeviceFreeFn>(deviceModule, "idevice_free");
            this.LockdowndClientNewWithHandshake =
                Load<LockdowndClientNewWithHandshakeFn>(deviceModule, "lockdownd_client_new_with_handshake");
            this.LockdowndClientFree = Load<LockdowndClientFreeFn>(deviceModule, "lockdownd_client_free");
            this.LockdowndGetValue = Load<LockdowndGetValueFn>(deviceModule, "lockdownd_get_value");
            this.LockdowndSetValue = Load<LockdowndSetValueFn>(deviceModule, "lockdownd_set_value");
            this.PlistNewBool = Load<PlistNewBoolFn>(plistModule, "plist_new_bool");
            this.PlistNewString = Load<PlistNewStringFn>(plistModule, "plist_new_string");
            this.PlistNewUint = Load<PlistNewUintFn>(plistModule, "plist_new_uint");
            this.PlistToXml = Load<PlistToXmlFn>(plistModule, "plist_to_xml");
            this.PlistToXmlFree = Load<PlistToXmlFreeFn>(plistModule, "plist_to_xml_free");
            this.PlistFree = Load<PlistFreeFn>(plistModule, "plist_free");
        }

        internal static NativeApi Get(string libPath)
        {
            lock (Sync)
            {
                return instance ??= new NativeApi(libPath);
            }
        }

        internal string ReadPlistXml(IntPtr value)
        {
            this.PlistToXml(value, out IntPtr xml, out uint length);
            if (xml == IntPtr.Zero || length == 0)
                throw new InvalidDataException("The device returned an empty setup preference document.");
            try
            {
                return Marshal.PtrToStringUTF8(xml, checked((int)length)) ?? "";
            }
            finally
            {
                this.PlistToXmlFree(xml);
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
        internal delegate int LockdowndClientNewWithHandshakeFn(
            IntPtr device,
            out IntPtr client,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string label);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int LockdowndClientFreeFn(IntPtr client);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int LockdowndGetValueFn(
            IntPtr client,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string? domain,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string? key,
            out IntPtr value);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int LockdowndSetValueFn(
            IntPtr client,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string? domain,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string? key,
            IntPtr value);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate IntPtr PlistNewBoolFn(byte value);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate IntPtr PlistNewStringFn([MarshalAs(UnmanagedType.LPUTF8Str)] string value);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate IntPtr PlistNewUintFn(ulong value);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void PlistToXmlFn(IntPtr value, out IntPtr xml, out uint length);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void PlistToXmlFreeFn(IntPtr xml);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void PlistFreeFn(IntPtr value);
    }
}
