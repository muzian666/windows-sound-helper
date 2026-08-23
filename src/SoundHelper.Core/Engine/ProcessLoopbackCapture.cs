using System.Runtime.InteropServices;
using NAudio.Wave;
using SoundHelper.Core.Interop;

namespace SoundHelper.Core.Engine;

/// <summary>
/// Process-specific loopback capture (Windows 10 2004+,
/// AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK). Captures the audio rendered by a
/// single process tree, independent of which endpoint it plays to.
/// </summary>
public sealed class ProcessLoopbackCapture : IDisposable
{
    private readonly uint _pid;
    private readonly bool _includeTree;

    private IAudioClient? _client;
    private IAudioCaptureClient? _capture;
    private Thread? _thread;
    private volatile bool _running;
    private ActivationHandler? _handler;

    public WaveFormat WaveFormat { get; private set; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
    public bool IsRunning { get; private set; }
    public int ExitCode { get; private set; }
    public long TotalBytes { get; private set; }
    public double LastRms { get; private set; }

    public event Action<byte[], int>? DataAvailable;
    public event Action<int>? Failed;

    public ProcessLoopbackCapture(uint pid, bool includeTree = true)
    {
        _pid = pid;
        _includeTree = includeTree;
    }

    public void Start()
    {
        if (_running) return;

        var pars = new AudioClientActivationParams
        {
            ActivationType = NativeMethods.AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK,
            TargetProcessId = _pid,
            ProcessLoopbackMode = _includeTree
                ? NativeMethods.PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE
                : NativeMethods.PROCESS_LOOPBACK_MODE_EXCLUDE_TARGET_PROCESS_TREE,
        };
        int parsSize = Marshal.SizeOf<AudioClientActivationParams>();
        IntPtr parsPtr = Marshal.AllocHGlobal(parsSize);
        Marshal.StructureToPtr(pars, parsPtr, false);
        _handler = new ActivationHandler();
        var pv = PropVariantBlob.FromBlob(parsPtr, (uint)parsSize);
        try
        {
            var iid = NativeMethods.IID_IAudioClient;
            int hr = NativeMethods.ActivateAudioInterfaceAsync(
                NativeMethods.VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK, ref iid, ref pv, _handler, out _);
            NativeMethods.ThrowIfFailed(hr, "ActivateAudioInterfaceAsync(process loopback)");
        }
        catch
        {
            Marshal.FreeHGlobal(parsPtr);
            throw;
        }

        if (!_handler.Completed.WaitOne(8000))
        {
            Marshal.FreeHGlobal(parsPtr);
            throw new COMException("Process loopback activation timed out");
        }
        Marshal.FreeHGlobal(parsPtr);

        if (_handler.HResult < 0)
            throw new COMException($"Process loopback activation failed: 0x{_handler.HResult:X8}", _handler.HResult);
        if (_handler.AudioClient is null)
            throw new InvalidOperationException("Process loopback activation returned no IAudioClient");

        _client = _handler.AudioClient;

        // GetMixFormat is NOT supported on process loopback clients (E_NOTIMPL);
        // per the Microsoft ApplicationLoopback sample, request a fixed 16-bit/44.1k
        // stereo PCM format and let AUTOCONVERTPCM resample the engine mix for us.
        WaveFormat = new WaveFormat(44100, 16, 2);
        var fmtPtr = DeviceInterop.WaveFormatToPtr(WaveFormat);
        int hrInit;
        try
        {
            int flags = NativeMethods.AUDCLNT_STREAMFLAGS_LOOPBACK
                      | NativeMethods.AUDCLNT_STREAMFLAGS_EVENTCALLBACK
                      | NativeMethods.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM
                      | NativeMethods.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
            hrInit = _client.Initialize(NativeMethods.AUDCLNT_SHAREMODE_SHARED, flags, 0, 0, fmtPtr, IntPtr.Zero);
            NativeMethods.ThrowIfFailed(hrInit, "IAudioClient.Initialize(process loopback)");
        }
        finally
        {
            Marshal.FreeHGlobal(fmtPtr);
        }

        var iidCapture = NativeMethods.IID_IAudioCaptureClient;
        NativeMethods.ThrowIfFailed(
            _client.GetService(ref iidCapture, out var capturePtr),
            "GetService(IAudioCaptureClient)");
        _capture = (IAudioCaptureClient)Marshal.GetObjectForIUnknown(capturePtr);
        Marshal.Release(capturePtr);

        _running = true;
        _thread = new Thread(CaptureLoop) { IsBackground = true, Name = $"SH-ProcLoopback-{_pid}" };
        _thread.Start();
        NativeMethods.ThrowIfFailed(_client.Start(), "IAudioClient.Start");
        IsRunning = true;
    }

    private void CaptureLoop()
    {
        var mmhandle = NativeMethods.AvSetMmThreadCharacteristics("Audio", out _);
        while (_running)
        {
            int hr;
            while (true)
            {
                hr = _capture!.GetNextPacketSize(out var frames);
                if (hr < 0) { Fail(hr); goto done; }
                if (frames == 0) break;

                hr = _capture.GetBuffer(out var dataPtr, out frames, out var flags, out _, out _);
                if (hr < 0) { Fail(hr); goto done; }

                int bytes = (int)frames * WaveFormat.BlockAlign;
                var buffer = new byte[bytes];
                if ((flags & NativeMethods.AUDCLNT_BUFFERFLAGS_SILENT) == 0 && dataPtr != IntPtr.Zero)
                    Marshal.Copy(dataPtr, buffer, 0, bytes);
                LastRms = ComputeRms(buffer, WaveFormat.BitsPerSample == 32 && WaveFormat.Encoding == WaveFormatEncoding.IeeeFloat);

                hr = _capture.ReleaseBuffer(frames);
                TotalBytes += bytes;
                DataAvailable?.Invoke(buffer, bytes);
                if (hr < 0) { Fail(hr); goto done; }
            }
            NativeMethods.Sleep(10);
        }
    done:
        if (mmhandle != IntPtr.Zero) NativeMethods.AvRevertMmThreadCharacteristics(mmhandle);
    }

    private static double ComputeRms(byte[] buffer, bool isFloat)
    {
        if (isFloat && buffer.Length >= 4)
        {
            double sum = 0; int n = buffer.Length / 4;
            for (int i = 0; i < n; i++)
            {
                float v = BitConverter.ToSingle(buffer, i * 4);
                sum += v * v;
            }
            return Math.Sqrt(sum / n);
        }
        if (!isFloat && buffer.Length >= 2)
        {
            double sum = 0; int n = buffer.Length / 2;
            for (int i = 0; i < n; i++)
            {
                double v = BitConverter.ToInt16(buffer, i * 2) / 32768.0;
                sum += v * v;
            }
            return Math.Sqrt(sum / n);
        }
        return 0;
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
        try { _thread?.Join(1000); } catch { }
        try { _client?.Stop(); } catch { }
        IsRunning = false;
    }

    public void Dispose()
    {
        Stop();
        if (_capture is not null) { try { Marshal.ReleaseComObject(_capture); } catch { } _capture = null; }
        if (_client is not null) { try { Marshal.ReleaseComObject(_client); } catch { } _client = null; }
        if (_handler is not null) { try { Marshal.ReleaseComObject(_handler); } catch { } _handler = null; }
    }
}

/// <summary>Managed completion handler for ActivateAudioInterfaceAsync; must be agile.</summary>
internal sealed class ActivationHandler : IActivateAudioInterfaceCompletionHandler, IAgileObject
{
    public readonly EventWaitHandle Completed = new(false, EventResetMode.AutoReset);
    public int HResult = -1;
    public IAudioClient? AudioClient;

    public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation)
    {
        try
        {
            operation.GetActivateResult(out var hr, out var unk);
            HResult = hr;
            if (hr >= 0 && unk != IntPtr.Zero)
            {
                try { AudioClient = (IAudioClient)Marshal.GetObjectForIUnknown(unk); }
                finally { Marshal.Release(unk); }
            }
        }
        finally
        {
            Completed.Set();
        }
    }
}
