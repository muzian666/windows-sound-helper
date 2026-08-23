using System.Runtime.InteropServices;
using NAudio.Wave;

namespace SoundHelper.Core.Interop;

/// <summary>Minimal IMMDeviceEnumerator/IMMDevice interop used to activate our own IAudioClient
/// instances on a specific endpoint (NAudio's wrappers don't expose IAudioClient).</summary>
[ComImport]
[Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumeratorMin
{
    [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
    [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDeviceMin device);
    [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDeviceMin device);
    [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
    [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
}

[ComImport]
[Guid("D666063F-1587-4E43-81F1-B948E807363F")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceMin
{
    [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, out IntPtr iface);
    [PreserveSig] int OpenPropertyStore(int access, out IntPtr properties);
    [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    [PreserveSig] int GetState(out int state);
}

internal static class DeviceInterop
{
    private static readonly Guid ClsidMMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");

    public static IAudioClient ActivateAudioClient(string deviceId)
    {
        // NB: deliberately not declaring our own ComImport coclass for the enumerator —
        // NAudio already declares the same CLSID and the CLR would reuse its RCW type,
        // making the cast fail. Activating via CLSID + interface QI is RCW-agnostic.
        var enumType = Type.GetTypeFromCLSID(ClsidMMDeviceEnumerator)!;
        var enumObj = Activator.CreateInstance(enumType)
            ?? throw new COMException("CoCreateInstance(MMDeviceEnumerator) failed");
        var enumerator = (IMMDeviceEnumeratorMin)enumObj;
        try
        {
            NativeMethods.ThrowIfFailed(
                enumerator.GetDevice(deviceId, out var device),
                $"IMMDeviceEnumerator.GetDevice({deviceId})");

            var iid = NativeMethods.IID_IAudioClient;
            NativeMethods.ThrowIfFailed(
                device.Activate(ref iid, NativeMethods.CLSCTX_ALL, IntPtr.Zero, out var ptr),
                "IMMDevice.Activate(IAudioClient)");
            try
            {
                return (IAudioClient)Marshal.GetObjectForIUnknown(ptr);
            }
            finally
            {
                Marshal.Release(ptr);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(enumerator);
        }
    }

    /// <summary>Reads GetMixFormat and returns an NAudio WaveFormat plus the raw pointer
    /// (caller must Marshal.FreeCoTaskMem the pointer after marshaling).</summary>
    public static IntPtr GetMixFormatPointer(IAudioClient client, out WaveFormat format)
    {
        NativeMethods.ThrowIfFailed(client.GetMixFormat(out var ptr), "IAudioClient.GetMixFormat");
        try
        {
            format = WaveFormatFromPtr(ptr);
        }
        catch
        {
            Marshal.FreeCoTaskMem(ptr);
            throw;
        }
        return ptr;
    }

    // ---- WaveFormat marshaling (NAudio's helpers are not public) ----

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WAVEFORMATEXTENSIBLE
    {
        public WAVEFORMATEX Format;
        public ushort wValidBitsPerSample;
        public uint dwChannelMask;
        public Guid SubFormat;
    }

    private static readonly Guid SubformatIeeeFloat = new("00000003-0000-0010-8000-00AA00389B71");
    private const ushort WAVE_FORMAT_PCM = 1;
    private const ushort WAVE_FORMAT_IEEE_FLOAT = 3;
    private const ushort WAVE_FORMAT_EXTENSIBLE = 0xFFFE;

    public static WaveFormat WaveFormatFromPtr(IntPtr ptr)
    {
        var wfx = Marshal.PtrToStructure<WAVEFORMATEX>(ptr);
        bool isFloat = false;
        if (wfx.wFormatTag == WAVE_FORMAT_IEEE_FLOAT)
        {
            isFloat = true;
        }
        else if (wfx.wFormatTag == WAVE_FORMAT_EXTENSIBLE && wfx.cbSize >= 22)
        {
            var ext = Marshal.PtrToStructure<WAVEFORMATEXTENSIBLE>(ptr);
            isFloat = ext.SubFormat == SubformatIeeeFloat;
        }
        return isFloat
            ? WaveFormat.CreateIeeeFloatWaveFormat((int)wfx.nSamplesPerSec, wfx.nChannels)
            : new WaveFormat((int)wfx.nSamplesPerSec, wfx.wBitsPerSample, wfx.nChannels);
    }

    /// <summary>Serializes a WaveFormat to unmanaged memory (caller frees with Marshal.FreeHGlobal).</summary>
    public static IntPtr WaveFormatToPtr(WaveFormat wf)
    {
        bool isFloat = wf.Encoding == WaveFormatEncoding.IeeeFloat;
        if (isFloat || wf.Channels > 2)
        {
            var ext = new WAVEFORMATEXTENSIBLE
            {
                Format = new WAVEFORMATEX
                {
                    wFormatTag = WAVE_FORMAT_EXTENSIBLE,
                    nChannels = (ushort)wf.Channels,
                    nSamplesPerSec = (uint)wf.SampleRate,
                    nAvgBytesPerSec = (uint)wf.AverageBytesPerSecond,
                    nBlockAlign = (ushort)wf.BlockAlign,
                    wBitsPerSample = (ushort)wf.BitsPerSample,
                    cbSize = 22,
                },
                wValidBitsPerSample = (ushort)wf.BitsPerSample,
                dwChannelMask = wf.Channels == 1 ? 0x4u : wf.Channels == 2 ? 0x3u : 0,
                SubFormat = isFloat ? SubformatIeeeFloat : new Guid("00000001-0000-0010-8000-00AA00389B71"),
            };
            var p = Marshal.AllocHGlobal(Marshal.SizeOf<WAVEFORMATEXTENSIBLE>());
            Marshal.StructureToPtr(ext, p, false);
            return p;
        }
        else
        {
            var ex = new WAVEFORMATEX
            {
                wFormatTag = WAVE_FORMAT_PCM,
                nChannels = (ushort)wf.Channels,
                nSamplesPerSec = (uint)wf.SampleRate,
                nAvgBytesPerSec = (uint)wf.AverageBytesPerSecond,
                nBlockAlign = (ushort)wf.BlockAlign,
                wBitsPerSample = (ushort)wf.BitsPerSample,
                cbSize = 0,
            };
            var p = Marshal.AllocHGlobal(Marshal.SizeOf<WAVEFORMATEX>());
            Marshal.StructureToPtr(ex, p, false);
            return p;
        }
    }
}
