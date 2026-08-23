using NAudio.Wave;
using SoundHelper.Core.Rules;

namespace SoundHelper.Core.Engine;

public sealed record SpatialAppStats(string ExeName, int Pid, IReadOnlyList<(string deviceId, float gain, long frames)> Targets);

/// <summary>
/// Spatial audio zoning: each positioned app is captured once via process loopback
/// and re-rendered onto every positioned speaker with a distance-based gain
/// (1.0 at the app's position, linearly falling to 0 at the layout radius).
/// Speakers in the layout play ONLY positioned apps; the default device keeps
/// playing everything (Windows cannot drop a single app from the default mix).
/// </summary>
public sealed class SpatialEngine : IDisposable
{
    private readonly object _lock = new();
    private readonly Dictionary<int, AppStream> _apps = new(); // pid -> stream
    private readonly System.Threading.Timer _maintenance;
    private SpatialLayout _layout = new();

    public int LatencyMs { get; set; } = 60;
    public string MmcssProfile { get; set; } = "Audio";

    public event Action<string>? Error;
    public event Action? StateChanged;

    public SpatialEngine()
    {
        _maintenance = new System.Threading.Timer(_ => Maintain(), null, 1000, 1000);
    }

    public SpatialLayout Layout => _layout;

    /// <summary>Installs a new layout: re-creates per-app targets and recomputes gains.</summary>
    public void ApplyLayout(SpatialLayout layout)
    {
        lock (_lock)
        {
            _layout = layout;
            foreach (var app in _apps.Values)
                ReconcileTargetsLocked(app);
        }
        StateChanged?.Invoke();
    }

    /// <summary>Starts spatial rendering for a pid (its exe must be positioned in the layout).</summary>
    public void StartApp(int pid, string exeName)
    {
        lock (_lock)
        {
            if (_apps.ContainsKey(pid)) return;
            if (_layout.FindApp(exeName) is null) return;
            try
            {
                var capture = new ProcessLoopbackCapture((uint)pid);
                capture.Start();
                var app = new AppStream { Pid = pid, ExeName = exeName, Capture = capture, WaveFormat = capture.WaveFormat };
                capture.DataAvailable += (data, count) => OnAppData(app, data, count);
                capture.Failed += hr =>
                {
                    if (hr != 0) Error?.Invoke($"空间音频: 进程 {pid} 采集中断 (0x{hr:X8})");
                    StopApp(pid);
                };
                _apps[pid] = app;
                ReconcileTargetsLocked(app);
            }
            catch (Exception ex)
            {
                Error?.Invoke($"空间音频: 无法采集 {exeName}(pid {pid}): {ex.Message}");
            }
        }
        StateChanged?.Invoke();
    }

    public void StopApp(int pid)
    {
        lock (_lock)
        {
            if (_apps.Remove(pid, out var app))
                app.Dispose();
        }
        StateChanged?.Invoke();
    }

    public bool IsAppActive(int pid)
    {
        lock (_lock) return _apps.ContainsKey(pid);
    }

    private void OnAppData(AppStream app, byte[] data, int count)
    {
        lock (_lock)
        {
            foreach (var t in app.Targets.Values.ToArray())
            {
                var gain = t.Gain;
                if (gain <= 0.005f) continue; // out of range: silence
                var scaled = ScaleInto(t, data, count, gain);
                t.Pipe.Write(scaled, 0, count);
                var maxBytes = app.WaveFormat.AverageBytesPerSecond / 1000 * (LatencyMs + 100);
                t.Pipe.TrimTo(maxBytes);
            }
        }
    }

    /// <summary>Applies gain to a copy of the buffer (PCM16 or float32), with clamping.</summary>
    private static byte[] ScaleInto(Target t, byte[] data, int count, float gain)
    {
        if (t.Scratch is null || t.Scratch.Length < count) t.Scratch = new byte[Math.Max(count, 8192)];
        var scratch = t.Scratch;
        Buffer.BlockCopy(data, 0, scratch, 0, count);
        if (t.IsFloat)
        {
            for (int i = 0; i + 4 <= count; i += 4)
            {
                float v = BitConverter.ToSingle(scratch, i) * gain;
                if (v > 1f) v = 1f; else if (v < -1f) v = -1f;
                int bits = BitConverter.SingleToInt32Bits(v);
                scratch[i] = (byte)bits;
                scratch[i + 1] = (byte)(bits >> 8);
                scratch[i + 2] = (byte)(bits >> 16);
                scratch[i + 3] = (byte)(bits >> 24);
            }
        }
        else
        {
            for (int i = 0; i + 2 <= count; i += 2)
            {
                int v = (int)Math.Round(BitConverter.ToInt16(scratch, i) * gain);
                if (v > short.MaxValue) v = short.MaxValue;
                else if (v < short.MinValue) v = short.MinValue;
                scratch[i] = (byte)v;
                scratch[i + 1] = (byte)(v >> 8);
            }
        }
        return scratch;
    }

    private void ReconcileTargetsLocked(AppStream app)
    {
        var appPos = _layout.FindApp(app.ExeName);
        if (appPos is null)
        {
            foreach (var t in app.Targets.Values) t.Dispose();
            app.Targets.Clear();
            return;
        }

        // drop targets that disappeared from the layout or died
        foreach (var (id, t) in app.Targets.ToArray())
        {
            var dev = _layout.FindDevice(id);
            if (dev is null || !dev.Enabled || (!t.Render.IsRunning && t.Render.ExitCode != 0))
            {
                app.Targets.Remove(id);
                t.Dispose();
            }
        }

        foreach (var dev in _layout.Devices.Where(d => d.Enabled))
        {
            if (app.Targets.ContainsKey(dev.DeviceId)) continue;
            try
            {
                var pipe = new AudioPipe(app.WaveFormat.AverageBytesPerSecond * 3);
                var render = new WasapiRenderStream(dev.DeviceId, app.WaveFormat, LatencyMs, MmcssProfile, pipe);
                render.Start();
                app.Targets[dev.DeviceId] = new Target
                {
                    Pipe = pipe,
                    Render = render,
                    IsFloat = app.WaveFormat.Encoding == WaveFormatEncoding.IeeeFloat,
                };
            }
            catch (Exception ex)
            {
                Error?.Invoke($"空间音频: 设备 {dev.Name} 渲染失败: {ex.Message}");
            }
        }
        UpdateGainsLocked(app, appPos);
    }

    private void UpdateGainsLocked(AppStream app, LayoutApp appPos)
    {
        foreach (var (id, t) in app.Targets)
        {
            var dev = _layout.FindDevice(id);
            t.Gain = dev is null ? 0f : GainForDistance(appPos, dev, _layout.Radius);
        }
    }

    public static float GainForDistance(LayoutApp app, LayoutDevice device, double radius)
    {
        var dx = app.X - device.X;
        var dy = app.Y - device.Y;
        var d = Math.Sqrt(dx * dx + dy * dy);
        var g = 1.0 - d / Math.Max(radius, 0.05);
        return (float)Math.Clamp(g, 0.0, 1.0);
    }

    private void Maintain()
    {
        try
        {
            bool changed = false;
            lock (_lock)
            {
                foreach (var app in _apps.Values.ToArray())
                {
                    bool alive;
                    try { var p = System.Diagnostics.Process.GetProcessById(app.Pid); alive = !p.HasExited; }
                    catch { alive = false; }
                    if (!alive || !app.Capture.IsRunning && app.Capture.ExitCode != 0)
                    {
                        _apps.Remove(app.Pid);
                        app.Dispose();
                        changed = true;
                    }
                }
            }
            if (changed) StateChanged?.Invoke();
        }
        catch { }
    }

    public IReadOnlyList<SpatialAppStats> GetStats()
    {
        lock (_lock)
        {
            return _apps.Values.Select(a => new SpatialAppStats(
                a.ExeName, a.Pid,
                a.Targets.Select(t => (t.Key, t.Value.Gain, t.Value.Render.FramesWritten)).ToList())).ToList();
        }
    }

    public void Dispose()
    {
        _maintenance.Dispose();
        lock (_lock)
        {
            foreach (var a in _apps.Values) a.Dispose();
            _apps.Clear();
        }
    }

    private sealed class AppStream : IDisposable
    {
        public required int Pid;
        public required string ExeName;
        public required ProcessLoopbackCapture Capture;
        public required WaveFormat WaveFormat;
        public readonly Dictionary<string, Target> Targets = new();

        public void Dispose()
        {
            Capture.Dispose();
            foreach (var t in Targets.Values) t.Dispose();
            Targets.Clear();
        }
    }

    private sealed class Target : IDisposable
    {
        public required AudioPipe Pipe;
        public required WasapiRenderStream Render;
        public required bool IsFloat;
        public volatile float Gain;
        public byte[]? Scratch;

        public void Dispose() => Render.Dispose();
    }
}
