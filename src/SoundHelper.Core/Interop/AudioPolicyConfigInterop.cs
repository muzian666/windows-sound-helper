using System.Runtime.InteropServices;

namespace SoundHelper.Core.Interop;

/// <summary>
/// Per-application default endpoint ("App volume and device preferences" in Windows
/// Settings) via the undocumented Windows.Media.Internal.AudioPolicyConfig factory.
/// Interop follows EarTrumpet (MIT), Win11 21H2+ variant. Declared as InterfaceIsIUnknown
/// (with the 3 IInspectable base slots declared manually) because .NET 8 dropped
/// InterfaceIsIInspectable support.
/// </summary>
[ComImport]
[Guid("ab3d4648-e242-459f-b02f-541c70306324")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioPolicyConfigFactory21H2
{
    // IInspectable base: GetIids, GetRuntimeClassName, GetTrustLevel
    int __inspectable1();
    int __inspectable2();
    int __inspectable3();
    int __incomplete1();
    int __incomplete2();
    int __incomplete3();
    int __incomplete4();
    int __incomplete5();
    int __incomplete6();
    int __incomplete7();
    int __incomplete8();
    int __incomplete9();
    int __incomplete10();
    int __incomplete11();
    int __incomplete12();
    int __incomplete13();
    int __incomplete14();
    int __incomplete15();
    int __incomplete16();
    int __incomplete17();
    int __incomplete18();
    [PreserveSig] int SetPersistedDefaultAudioEndpoint(uint processId, int flow, int role, IntPtr deviceId);
    [PreserveSig] int GetPersistedDefaultAudioEndpoint(uint processId, int flow, int role, out IntPtr deviceId);
    [PreserveSig] int ClearAllPersistedApplicationDefaultEndpoints();
}

public static class AudioPolicyConfigInterop
{
    public const int EDataFlowRender = 0;
    public const int ERoleConsole = 0;
    public const int ERoleMultimedia = 1;
    public const int ERoleCommunications = 2;

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string source, int length, out IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out int length);

    /// <summary>Diagnostics: raw buffer pointer of an HSTRING (do not free the HSTRING here).</summary>
    public static IntPtr ReadStringHResult(IntPtr hstring, out int length)
        => WindowsGetStringRawBuffer(hstring, out length);

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object factory);

    private static IAudioPolicyConfigFactory21H2? _factory;
    private static readonly object _lock = new();

    public static bool IsSupported
    {
        get { try { return GetFactory() is not null; } catch { return false; } }
    }

    /// <summary>Diagnostics: last failing HRESULT from factory creation.</summary>
    public static int LastError { get; private set; }

    /// <summary>Raw factory object (IUnknown) for vtable probing; null if unavailable.</summary>
    public static object? GetRawFactory()
    {
        try
        {
            const string className = "Windows.Media.Internal.AudioPolicyConfig";
            var iidIUnknown = new Guid("00000000-0000-0000-C000-000000000046");
            var hr = WindowsCreateString(className, className.Length, out var classId);
            if (hr < 0) { LastError = hr; return null; }
            try
            {
                hr = RoGetActivationFactory(classId, ref iidIUnknown, out var factory);
                if (hr < 0) { LastError = hr; return null; }
                return factory;
            }
            finally { WindowsDeleteString(classId); }
        }
        catch { return null; }
    }

    private static IAudioPolicyConfigFactory21H2? GetFactory()
    {
        lock (_lock)
        {
            if (_factory is not null) return _factory;
            const string className = "Windows.Media.Internal.AudioPolicyConfig";
            var iid = typeof(IAudioPolicyConfigFactory21H2).GUID;
            var hr = WindowsCreateString(className, className.Length, out var classId);
            if (hr < 0) { LastError = hr; return null; }
            try
            {
                hr = RoGetActivationFactory(classId, ref iid, out var factory);
                if (hr < 0) { LastError = hr; return null; }
                _factory = (IAudioPolicyConfigFactory21H2)factory;
                return _factory;
            }
            finally
            {
                WindowsDeleteString(classId);
            }
        }
    }

    public static int SetPersistedDefaultAudioEndpoint(uint processId, string deviceId)
    {
        var factory = GetFactory() ?? throw new InvalidOperationException("AudioPolicyConfig factory 不可用");
        var hr = WindowsCreateString(deviceId, deviceId.Length, out var hstr);
        if (hr < 0) return hr;
        try
        {
            hr = factory.SetPersistedDefaultAudioEndpoint(processId, EDataFlowRender, ERoleConsole, hstr);
            if (hr >= 0) hr = factory.SetPersistedDefaultAudioEndpoint(processId, EDataFlowRender, ERoleMultimedia, hstr);
            return hr;
        }
        finally
        {
            WindowsDeleteString(hstr);
        }
    }

    public static string? GetPersistedDefaultAudioEndpoint(uint processId)
    {
        var factory = GetFactory() ?? throw new InvalidOperationException("AudioPolicyConfig factory 不可用");
        var hr = factory.GetPersistedDefaultAudioEndpoint(processId, EDataFlowRender, ERoleConsole, out var hstr);
        if (hr < 0) return null;
        if (hstr == IntPtr.Zero) return "";
        try
        {
            var p = WindowsGetStringRawBuffer(hstr, out var len);
            return len == 0 ? "" : Marshal.PtrToStringUni(p, len);
        }
        finally
        {
            WindowsDeleteString(hstr);
        }
    }

    public static int ClearAllPersistedApplicationDefaultEndpoints()
    {
        var factory = GetFactory() ?? throw new InvalidOperationException("AudioPolicyConfig factory 不可用");
        return factory.ClearAllPersistedApplicationDefaultEndpoints();
    }
}
