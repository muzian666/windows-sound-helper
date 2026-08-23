using System.Runtime.InteropServices;

namespace SoundHelper.Core.Interop;

/// <summary>
/// Undocumented IPolicyConfig (audiosrv) used by many well-known tools (e.g. SoundSwitch)
/// to switch the default audio endpoint. Only SetDefaultEndpoint is actually invoked;
/// preceding methods must be declared to keep the vtable slots aligned.
/// </summary>
[ComImport]
[Guid("f8679f50-850a-41cf-9c72-430f290290c8")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPolicyConfig
{
    [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceName, out IntPtr format);
    [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceName, int defaultFormat, out IntPtr format);
    [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceName);
    [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceName, IntPtr endpointFormat, IntPtr mixFormat);
    [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string deviceName, int defaultPeriod, out long defaultDuration, out long minDuration);
    [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string deviceName, long period);
    [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string deviceName, IntPtr mode);
    [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string deviceName, IntPtr mode);
    [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string deviceName, int fxStore, IntPtr key, IntPtr value);
    [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string deviceName, int fxStore, IntPtr key, IntPtr value);
    [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
    [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string deviceName, int visible);
}

[ComImport]
[Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
internal class PolicyConfigClient
{
}

internal static class PolicyConfigInterop
{
    // ERole
    public const int ERoleConsole = 0;
    public const int ERoleMultimedia = 1;
    public const int ERoleCommunications = 2;

    public static void SetDefaultEndpoint(string deviceId, int role)
    {
        var config = (IPolicyConfig)new PolicyConfigClient();
        NativeMethods.ThrowIfFailed(config.SetDefaultEndpoint(deviceId, role), $"SetDefaultEndpoint(role={role})");
        Marshal.ReleaseComObject(config);
    }

    public static void SetDefaultForAllRoles(string deviceId)
    {
        SetDefaultEndpoint(deviceId, ERoleConsole);
        SetDefaultEndpoint(deviceId, ERoleMultimedia);
        SetDefaultEndpoint(deviceId, ERoleCommunications);
    }
}
