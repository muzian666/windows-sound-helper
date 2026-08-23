using NAudio.Wave;
using SoundHelper.Core.Devices;

namespace SoundHelper.Core.Engine;

public sealed record MirrorTargetStats(string DeviceId, long FramesWritten, long Underruns, long DroppedBytes, int BufferedMs);

/// <summary>
/// Multi-output mirroring: captures the default render endpoint via WASAPI loopback
/// and re-renders the stream onto every selected target device (fan-out through
/// per-target AudioPipes). Mirrors lag the source by roughly the buffer size
/// (tens of milliseconds) — user-mode audio cannot achieve sample-exact sync.
/// </summary>
public sealed class MirrorEngine : IDisposable
{
    private readonly DeviceService _devices;
    private readonly object _lock = new();
    private readonly System.Threading.Timer? _watchdog;

    private DeviceLoopbackCapture? _source;
    private string? _sourceDeviceId;
    private readonly Dictionary<string, Target> _targets = new();
    private HashSet<string> _targetIds = new();

    public int LatencyMs { get; set; } = 60;
    public string MmcssProfile { get; set; } = "Audio";
    public bool Running => _source is not null;

    public event Action<string>? Error;
    public event Action? StateChanged;

    private sealed class Target : IDisposable
    {
        public required AudioPipe Pipe;
        public required WasapiRenderStream Stream;
        public void Dispose() => Stream.Dispose();
    }

    public MirrorEngine(DeviceService devices, bool enableWatchdog = true)
    {
        _devices = devices;
        if (enableWatchdog)
            _watchdog = new System.Threading.Timer(_ => Watchdog(), null, 2000, 2000);
    }

    public IReadOnlyCollection<string> TargetDeviceIds => _targetIds.ToArray();

    public void SetTargets(IEnumerable<string> deviceIds)
    {
        lock (_lock)
        {
            _targetIds = new HashSet<string>(deviceIds, StringComparer.OrdinalIgnoreCase);
            ReconcileLocked();
        }
        StateChanged?.Invoke();
    }

    public void Start()
    {
        lock (_lock) ReconcileLocked();
        StateChanged?.Invoke();
    }

    public void Stop()
    {
        lock (_lock)
        {
            _source?.Dispose();
            _source = null;
            foreach (var t in _targets.Values) t.Dispose();
            _targets.Clear();
        }
        StateChanged?.Invoke();
    }

    private void ReconcileLocked()
    {
        var defaultId = _devices.GetDefaultDeviceId();
        if (defaultId is null) return;

        // capture side
        if (_source is null || _sourceDeviceId != defaultId || !_source.IsRunning && _source.ExitCode != 0)
        {
            _source?.Dispose();
            _source = null;
            try
            {
                var cap = new DeviceLoopbackCapture(defaultId, LatencyMs, MmcssProfile);
                cap.DataAvailable += OnSourceData;
                cap.Failed += hr => Error?.Invoke($"镜像采集中断 (0x{hr:X8})，将自动重试");
                cap.Start();
                _source = cap;
                _sourceDeviceId = defaultId;
            }
            catch (Exception ex)
            {
                Error?.Invoke($"无法启动镜像采集: {ex.Message}");
                return;
            }
        }

        // render side: drop dead/stale targets, create missing ones
        var valid = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in _targetIds)
        {
            if (id.Equals(defaultId, StringComparison.OrdinalIgnoreCase))
                continue; // never mirror the source onto itself (feedback)
            valid.Add(id);
        }

        foreach (var (id, t) in _targets.ToArray())
        {
            if (!valid.Contains(id) || !t.Stream.IsRunning && t.Stream.ExitCode != 0)
            {
                _targets.Remove(id);
                t.Dispose();
            }
        }

        foreach (var id in valid)
        {
            if (_targets.ContainsKey(id)) continue;
            try
            {
                var pipe = new AudioPipe(_source!.WaveFormat.AverageBytesPerSecond * 3);
                var stream = new WasapiRenderStream(id, _source.WaveFormat, LatencyMs, MmcssProfile, pipe);
                stream.Start();
                _targets[id] = new Target { Pipe = pipe, Stream = stream };
            }
            catch (Exception ex)
            {
                Error?.Invoke($"无法在目标设备上渲染: {ex.Message}");
            }
        }
    }

    private void OnSourceData(byte[] data, int count)
    {
        lock (_lock)
        {
            foreach (var t in _targets.Values)
            {
                t.Pipe.Write(data, 0, count);
                // bound drift between clocks by trimming excess buffered audio
                t.Pipe.TrimTo(_source!.WaveFormat.AverageBytesPerSecond / 1000 * (LatencyMs + 100));
            }
        }
    }

    private void Watchdog()
    {
        try
        {
            bool needReconcile = false;
            lock (_lock)
            {
                if (_targetIds.Count > 0 && (_source is null || !_source.IsRunning)) needReconcile = true;
                if (_source is not null && _source.IsRunning && _sourceDeviceId != _devices.GetDefaultDeviceId()) needReconcile = true;
                foreach (var t in _targets.Values)
                    if (!t.Stream.IsRunning && t.Stream.ExitCode != 0) needReconcile = true;
            }
            if (needReconcile)
            {
                lock (_lock) ReconcileLocked();
                StateChanged?.Invoke();
            }
        }
        catch { }
    }

    public IReadOnlyList<MirrorTargetStats> GetStats()
    {
        lock (_lock)
        {
            var bps = _source?.WaveFormat.AverageBytesPerSecond ?? 192000;
            return _targets.Select(t => new MirrorTargetStats(
                t.Key, t.Value.Stream.FramesWritten, t.Value.Pipe.TotalUnderruns, t.Value.Pipe.TotalDropped,
                (int)(t.Value.Pipe.BufferedBytes * 1000L / bps))).ToList();
        }
    }

    public void Dispose()
    {
        _watchdog?.Dispose();
        Stop();
    }
}
