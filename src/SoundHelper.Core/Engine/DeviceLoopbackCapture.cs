using System.Runtime.InteropServices;
using NAudio.Wave;
using SoundHelper.Core.Interop;

namespace SoundHelper.Core.Engine;

/// <summary>
/// WASAPI loopback capture of a render endpoint (what you would hear on that device).
/// Fires DataAvailable with copies of each packet; silent periods produce no events,
/// which naturally renders as silence downstream.
/// </summary>
public sealed class DeviceLoopbackCapture : IDisposable
{
    private readonly string _deviceId;
    private readonly int _bufferMs;
    private readonly string _mmcssProfile;

    private IAudioClient? _client;
    private IAudioCaptureClient? _capture;
    private EventWaitHandle? _event;
    private Thread? _thread;
    private volatile bool _running;

    public WaveFormat WaveFormat { get; private set; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
    public bool IsRunning { get; private set; }
    public int ExitCode { get; private set; }
    public long TotalBytes { get; private set; }

    public event Action<byte[], int>? DataAvailable;
    public event Action<int>? Failed;

    public DeviceLoopbackCapture(string deviceId, int bufferMs, string mmcssProfile)
    {
        _deviceId = deviceId;
        _bufferMs = bufferMs;
        _mmcssProfile = mmcssProfile;
    }

    public void Start()
    {
        if (_running) return;
        _client = DeviceInterop.ActivateAudioClient(_deviceId);

        var mixPtr = DeviceInterop.GetMixFormatPointer(_client, out var wf);
        WaveFormat = wf;
        int hr;
        try
        {
            int flags = NativeMethods.AUDCLNT_STREAMFLAGS_LOOPBACK | NativeMethods.AUDCLNT_STREAMFLAGS_EVENTCALLBACK;
            long hnsBuffer = (long)_bufferMs * 10000;
            hr = _client.Initialize(NativeMethods.AUDCLNT_SHAREMODE_SHARED, flags, hnsBuffer, 0, mixPtr, IntPtr.Zero);
            if (hr < 0)
            {
                // some drivers dislike explicit buffer sizes with loopback; retry with auto
                hr = _client.Initialize(NativeMethods.AUDCLNT_SHAREMODE_SHARED, flags, 0, 0, mixPtr, IntPtr.Zero);
            }
            NativeMethods.ThrowIfFailed(hr, "IAudioClient.Initialize(loopback)");
        }
        finally
        {
            Marshal.FreeCoTaskMem(mixPtr);
        }

        var iidCapture = NativeMethods.IID_IAudioCaptureClient;
        NativeMethods.ThrowIfFailed(
            _client.GetService(ref iidCapture, out var capturePtr),
            "GetService(IAudioCaptureClient)");
        _capture = (IAudioCaptureClient)Marshal.GetObjectForIUnknown(capturePtr);
        Marshal.Release(capturePtr);

        _event = new EventWaitHandle(false, EventResetMode.AutoReset);
        NativeMethods.ThrowIfFailed(_client.SetEventHandle(_event.SafeWaitHandle.DangerousGetHandle()), "SetEventHandle");

        _running = true;
        _thread = new Thread(CaptureLoop) { IsBackground = true, Name = "SH-LoopbackCapture" };
        _thread.Start();
        NativeMethods.ThrowIfFailed(_client.Start(), "IAudioClient.Start");
        IsRunning = true;
    }

    private void CaptureLoop()
    {
        var mmhandle = NativeMethods.AvSetMmThreadCharacteristics(_mmcssProfile, out _);
        while (_running)
        {
            EventWaitHandle.WaitAny(new WaitHandle[] { _event! }, 100);
            if (!_running) break;
            Drain();
        }
        if (mmhandle != IntPtr.Zero) NativeMethods.AvRevertMmThreadCharacteristics(mmhandle);
    }

    private void Drain()
    {
        while (true)
        {
            int hr = _capture!.GetNextPacketSize(out var frames);
            if (hr < 0) { Fail(hr); return; }
            if (frames == 0) return;

            hr = _capture.GetBuffer(out var dataPtr, out frames, out var flags, out _, out _);
            if (hr < 0) { Fail(hr); return; }

            int bytes = (int)frames * WaveFormat.BlockAlign;
            var buffer = new byte[bytes];
            if ((flags & NativeMethods.AUDCLNT_BUFFERFLAGS_SILENT) == 0 && dataPtr != IntPtr.Zero)
                Marshal.Copy(dataPtr, buffer, 0, bytes);

            hr = _capture.ReleaseBuffer(frames);
            TotalBytes += bytes;
            DataAvailable?.Invoke(buffer, bytes);
            if (hr < 0) { Fail(hr); return; }
        }
    }

    private void Fail(int hr)
    {
        ExitCode = hr;
        IsRunning = false;
        try { _client?.Stop(); } catch { }
        Failed?.Invoke(hr);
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
        if (_capture is not null) { try { Marshal.ReleaseComObject(_capture); } catch { } _capture = null; }
        if (_client is not null) { try { Marshal.ReleaseComObject(_client); } catch { } _client = null; }
    }
}
