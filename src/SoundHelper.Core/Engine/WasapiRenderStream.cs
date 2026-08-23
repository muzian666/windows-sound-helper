using System.Runtime.InteropServices;
using NAudio.Wave;
using SoundHelper.Core.Interop;

namespace SoundHelper.Core.Engine;

/// <summary>
/// Shared-mode WASAPI render stream pulling from an AudioPipe. Initialized with
/// AUTOCONVERTPCM so the audio engine converts our fixed source format to whatever
/// the target endpoint's mix format is (any sample rate / channel count).
/// </summary>
public sealed class WasapiRenderStream : IDisposable
{
    private readonly string _deviceId;
    private readonly WaveFormat _format;
    private readonly int _bufferMs;
    private readonly string _mmcssProfile;
    private readonly AudioPipe _pipe;

    private IAudioClient? _client;
    private IAudioRenderClient? _render;
    private EventWaitHandle? _event;
    private Thread? _thread;
    private volatile bool _running;
    private readonly byte[] _scratch;

    public bool IsRunning { get; private set; }
    public int ExitCode { get; private set; } = 0; // last failing HRESULT
    public long FramesWritten { get; private set; }

    public WasapiRenderStream(string deviceId, WaveFormat format, int bufferMs, string mmcssProfile, AudioPipe pipe)
    {
        _deviceId = deviceId;
        _format = format;
        _bufferMs = bufferMs;
        _mmcssProfile = mmcssProfile;
        _pipe = pipe;
        _scratch = new byte[format.AverageBytesPerSecond]; // >= 1s worth, plenty for one period
    }

    public void Start()
    {
        if (_running) return;
        _client = DeviceInterop.ActivateAudioClient(_deviceId);

        var fmtPtr = DeviceInterop.WaveFormatToPtr(_format);
        try
        {
            int flags = NativeMethods.AUDCLNT_STREAMFLAGS_EVENTCALLBACK
                      | NativeMethods.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM
                      | NativeMethods.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
            long hnsBuffer = (long)_bufferMs * 2 * 10000;
            int hr = _client.Initialize(NativeMethods.AUDCLNT_SHAREMODE_SHARED, flags, hnsBuffer, 0, fmtPtr, IntPtr.Zero);
            NativeMethods.ThrowIfFailed(hr, "IAudioClient.Initialize(render)");
        }
        finally
        {
            Marshal.FreeHGlobal(fmtPtr);
        }

        NativeMethods.ThrowIfFailed(_client.GetBufferSize(out var maxFrames), "GetBufferSize");
        var iidRender = NativeMethods.IID_IAudioRenderClient;
        NativeMethods.ThrowIfFailed(
            _client.GetService(ref iidRender, out var renderPtr),
            "GetService(IAudioRenderClient)");
        _render = (IAudioRenderClient)Marshal.GetObjectForIUnknown(renderPtr);
        Marshal.Release(renderPtr);

        _event = new EventWaitHandle(false, EventResetMode.AutoReset);
        NativeMethods.ThrowIfFailed(_client.SetEventHandle(_event.SafeWaitHandle.DangerousGetHandle()), "SetEventHandle");

        _running = true;
        _thread = new Thread(RenderLoop) { IsBackground = true, Name = $"SH-Render-{_deviceId[..Math.Min(12, _deviceId.Length)]}" };
        _thread.Start();
        NativeMethods.ThrowIfFailed(_client.Start(), "IAudioClient.Start");
        IsRunning = true;
    }

    private void RenderLoop()
    {
        uint maxFrames = 0;
        _client!.GetBufferSize(out maxFrames);
        int blockAlign = _format.BlockAlign;
        var mmhandle = NativeMethods.AvSetMmThreadCharacteristics(_mmcssProfile, out _);

        while (_running)
        {
            int wait = EventWaitHandle.WaitAny(new WaitHandle[] { _event! }, 200);
            if (!_running) break;

            int hr = _client.GetCurrentPadding(out var padding);
            if (hr < 0) { Fail(hr); break; }

            uint frames = maxFrames - padding;
            if (frames == 0) continue;

            int byteCount = (int)frames * blockAlign;
            hr = _render!.GetBuffer(frames, out var dataPtr);
            if (hr < 0) { Fail(hr); break; }

            _pipe.ReadFill(_scratch, 0, byteCount);
            Marshal.Copy(_scratch, 0, dataPtr, byteCount);

            hr = _render.ReleaseBuffer(frames, 0);
            if (hr < 0) { Fail(hr); break; }
            FramesWritten += frames;
        }

        if (mmhandle != IntPtr.Zero) NativeMethods.AvRevertMmThreadCharacteristics(mmhandle);
    }

    private void Fail(int hr)
    {
        ExitCode = hr;
        IsRunning = false;
        try { _client?.Stop(); } catch { }
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        _event?.Set();
        try { _thread?.Join(1000); } catch { }
        try { _client?.Stop(); } catch { }
        IsRunning = false;
    }

    public void Dispose()
    {
        Stop();
        _event?.Dispose();
        if (_render is not null) { try { Marshal.ReleaseComObject(_render); } catch { } _render = null; }
        if (_client is not null) { try { Marshal.ReleaseComObject(_client); } catch { } _client = null; }
    }
}
