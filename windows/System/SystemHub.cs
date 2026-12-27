using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using W = System.Windows;

namespace PocketPlayer;

/// <summary>
/// Local continuity actions for Windows: lock/sleep, clipboard/URL sharing, and audio output switching.
/// </summary>
internal static class SystemHub
{
    public static bool ExecuteAction(string action)
    {
        switch (action)
        {
            case "lock":
                Diagnostics.Record("hub", "lock_pc");
                return LockWorkStation();
            case "sleep":
                Diagnostics.Record("hub", "sleep_pc");
                return SetSuspendState(hibernate: false, forceCritical: false, disableWakeEvent: false);
            case "mute":
                return EndpointVolume.ToggleMute();
            default:
                return false;
        }
    }

    public static bool OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Length > 2048) return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            Diagnostics.Record("hub", "url_opened");
            return true;
        }
        catch (Exception error)
        {
            Diagnostics.Record("hub", "url_open_failed", error);
            return false;
        }
    }

    public static bool SetClipboardText(string text)
    {
        if (text is null || text.Length > 65536) return false;
        return RunSta(() =>
        {
            try { W.Clipboard.SetText(text); return true; }
            catch (ExternalException) { return false; }
        });
    }

    public static string? GetClipboardText() => RunSta(() =>
    {
        try
        {
            // Never expose passwords/secrets marked as excluded from clipboard history/monitors.
            if (W.Clipboard.ContainsData("ExcludeClipboardContentFromMonitorProcessing")) return "";
            if (W.Clipboard.GetData("CanIncludeInClipboardHistory") is MemoryStream stream &&
                stream.Length >= 1 && stream.ReadByte() == 0) return "";
            if (!W.Clipboard.ContainsText()) return "";
            var text = W.Clipboard.GetText();
            return text.Length > 24576 ? text[..24576] : text;
        }
        catch (ExternalException) { return null; }
    });

    private static T RunSta<T>(Func<T> action)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            return action();
        T result = default!;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { result = action(); }
            catch (Exception ex) { failure = ex; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(1500);
        if (failure is not null) throw failure;
        return result;
    }

    [DllImport("user32.dll")]
    private static extern bool LockWorkStation();

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);
}

internal sealed record AudioOutputDevice(string Id, string Name, bool IsDefault);

/// <summary>
/// Enumerates active Windows audio render endpoints and switches the default playback device.
/// </summary>
internal static class AudioOutputs
{
    private static readonly Guid EnumeratorId = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid PolicyConfigId = new("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9");
    private static readonly PropertyKey FriendlyNameKey = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);

    public static AudioOutputDevice[] List()
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDeviceCollection? collection = null;
        IMMDevice? defaultDevice = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(EnumeratorId, true)!)!;
            string? defaultId = null;
            if (enumerator.GetDefaultAudioEndpoint(0, 1, out defaultDevice) >= 0 && defaultDevice is not null)
                defaultDevice.GetId(out defaultId);

            if (enumerator.EnumAudioEndpoints(0, 1 /* DEVICE_STATE_ACTIVE */, out collection) < 0 || collection is null)
                return [];
            if (collection.GetCount(out uint count) < 0) return [];
            var result = new List<AudioOutputDevice>((int)count);
            for (uint i = 0; i < count; i++)
            {
                IMMDevice? dev = null;
                IPropertyStore? store = null;
                try
                {
                    if (collection.Item(i, out dev) < 0 || dev is null) continue;
                    if (dev.GetId(out var id) < 0 || string.IsNullOrEmpty(id)) continue;
                    string name = id;
                    if (dev.OpenPropertyStore(0, out store) >= 0 && store is not null)
                    {
                        var key = FriendlyNameKey;
                        if (store.GetValue(ref key, out var prop) >= 0)
                        {
                            try
                            {
                                if (prop.vt == 31 && prop.ptr != IntPtr.Zero)
                                    name = Marshal.PtrToStringUni(prop.ptr) ?? id;
                            }
                            finally { PropVariantClear(ref prop); }
                        }
                    }
                    result.Add(new(id, name, id == defaultId));
                }
                finally
                {
                    if (store is not null) Marshal.ReleaseComObject(store);
                    if (dev is not null) Marshal.ReleaseComObject(dev);
                }
            }
            return result.ToArray();
        }
        catch (COMException) { return []; }
        finally
        {
            if (defaultDevice is not null) Marshal.ReleaseComObject(defaultDevice);
            if (collection is not null) Marshal.ReleaseComObject(collection);
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }
    }

    public static bool SetDefault(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId) || deviceId.Length > 256) return false;
        if (!List().Any(d => d.Id == deviceId)) return false;
        IPolicyConfig? policy = null;
        try
        {
            policy = (IPolicyConfig)Activator.CreateInstance(Type.GetTypeFromCLSID(PolicyConfigId, true)!)!;
            int r0 = policy.SetDefaultEndpoint(deviceId, 0); // Console
            int r1 = policy.SetDefaultEndpoint(deviceId, 1); // Multimedia
            int r2 = policy.SetDefaultEndpoint(deviceId, 2); // Communications
            return r0 >= 0 || r1 >= 0 || r2 >= 0;
        }
        catch (COMException) { return false; }
        finally
        {
            if (policy is not null) Marshal.ReleaseComObject(policy);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey(Guid fmtid, uint pid)
    {
        public Guid fmtid = fmtid;
        public uint pid = pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort vt, r1, r2, r3;
        public IntPtr ptr;
        public IntPtr ptr2;
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant pvar);

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(uint stgmAccess, out IPropertyStore properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(string deviceId, IntPtr format);
        [PreserveSig] int GetDeviceFormat(string deviceId, int def, IntPtr format);
        [PreserveSig] int ResetDeviceFormat(string deviceId);
        [PreserveSig] int SetDeviceFormat(string deviceId, IntPtr endpointFormat, IntPtr mixFormat);
        [PreserveSig] int GetProcessingPeriod(string deviceId, int def, IntPtr defaultPeriod, IntPtr minPeriod);
        [PreserveSig] int SetProcessingPeriod(string deviceId, IntPtr period);
        [PreserveSig] int GetShareMode(string deviceId, IntPtr mode);
        [PreserveSig] int SetShareMode(string deviceId, IntPtr mode);
        [PreserveSig] int GetPropertyValue(string deviceId, ref PropertyKey key, IntPtr value);
        [PreserveSig] int SetPropertyValue(string deviceId, ref PropertyKey key, IntPtr value);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
    }
}
