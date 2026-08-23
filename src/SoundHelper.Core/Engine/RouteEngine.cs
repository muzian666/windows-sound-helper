using SoundHelper.Core.Sessions;

namespace SoundHelper.Core.Engine;

public sealed record RouteInfo(int Pid, string ExeName, string TargetDeviceId, string Mode, long CapturedBytes, double LastRms);

/// <summary>
/// Per-application output routing. Captures the app's audio with process loopback
/// (Win10 2004+) and re-renders it on the chosen device.
///
/// Mode "Move" additionally asks the OS (undocumented AudioPolicyConfig, same as the
/// Settings "app volume and device preferences" page) to persist a per-app default
/// endpoint — on builds where that takes effect the app truly moves; otherwise the
/// process-loopback render acts as a fallback and the app plays on both devices.
/// Muting the original session is NOT used: measured on Win11 26200, muting a session
/// also silences its process-loopback capture (tap sits after session volume).
/// </summary>
public sealed class RouteEngine : IDisposable
{
    private readonly SessionService _sessions;
    private readonly object _lock = new();
    private readonly Dictionary<int, ActiveRoute> _routes = new();
    private readonly System.Threading.Timer _maintenance;

    public int LatencyMs { get; set; } = 60;
    public string MmcssProfile { get; set; } = "Audio";

    public event Action<string>? Error;
    public event Action? RoutesChanged;

    public RouteEngine(SessionService sessions)
    {
        _sessions = sessions;
        _maintenance = new System.Threading.Timer(_ => Maintain(), null, 1000, 1000);
    }

    public IReadOnlyList<RouteInfo> GetRoutes()
    {
        lock (_lock)
            return _routes.Values.Select(r => new RouteInfo(
                r.Pid, r.ExeName, r.TargetDeviceId, r.Mode, r.Capture.TotalBytes, r.Capture.LastRms)).ToList();
    }

    public string? GetRouteTarget(int pid)
    {
        lock (_lock) return _routes.TryGetValue(pid, out var r) ? r.TargetDeviceId : null;
    }

    public bool HasRoute(int pid)
    {
        lock (_lock) return _routes.ContainsKey(pid);
    }

    /// <summary>Routes pid to targetDeviceId (null = stop routing).</summary>
    public void Route(int pid, string exeName, string? targetDeviceId, string mode = "Move")
    {
        lock (_lock)
        {
            if (_routes.TryGetValue(pid, out var existing))
            {
                if (targetDeviceId is null)
                {
                    _routes.Remove(pid);
                    existing.Dispose();
                    RoutesChanged?.Invoke();
                    return;
                }
                if (existing.TargetDeviceId.Equals(targetDeviceId, StringComparison.OrdinalIgnoreCase))
                    return;
                _routes.Remove(pid);
                existing.Dispose();
            }
            if (targetDeviceId is null) { RoutesChanged?.Invoke(); return; }

            try
            {
                var capture = new ProcessLoopbackCapture((uint)pid);
                capture.Start();
                var pipe = new AudioPipe(capture.WaveFormat.AverageBytesPerSecond * 3);
                var render = new WasapiRenderStream(targetDeviceId, capture.WaveFormat, LatencyMs, MmcssProfile, pipe);
                render.Start();
                capture.DataAvailable += (d, n) =>
                {
                    pipe.Write(d, 0, n);
                    pipe.TrimTo(capture.WaveFormat.AverageBytesPerSecond / 1000 * (LatencyMs + 100));
                };
                capture.Failed += hr =>
                {
                    if (hr != 0) Error?.Invoke($"进程 {pid} 采集中断 (0x{hr:X8})");
                    StopRoute(pid);
                };

                var route = new ActiveRoute
                {
                    Pid = pid,
                    ExeName = exeName,
                    TargetDeviceId = targetDeviceId,
                    Mode = mode,
                    Capture = capture,
                    Pipe = pipe,
                    Render = render,
                };

                // "Move": also persist a per-app default endpoint (experimental; harmless
                // if the OS ignores it — the capture render above still delivers audio).
                if (mode == "Move")
                {
                    try
                    {
                        Interop.AudioPolicyConfigInterop.SetPersistedDefaultAudioEndpoint((uint)pid, targetDeviceId);
                    }
                    catch (Exception ex)
                    {
                        Error?.Invoke($"per-app 端点设置失败: {ex.Message}");
                    }
                }
                _routes[pid] = route;
            }
            catch (Exception ex)
            {
                Error?.Invoke($"无法路由 {exeName}(pid {pid}): {ex.Message}");
                try { StopRouteLocked(pid); } catch { }
            }
            RoutesChanged?.Invoke();
        }
    }

    public void StopRoute(int pid)
    {
        lock (_lock)
        {
            if (_routes.Remove(pid, out var r))
                r.Dispose();
        }
        RoutesChanged?.Invoke();
    }

    private void StopRouteLocked(int pid)
    {
        if (_routes.Remove(pid, out var r))
            r.Dispose();
    }

    public void StopAll()
    {
        lock (_lock)
        {
            foreach (var r in _routes.Values) r.Dispose();
            _routes.Clear();
        }
        RoutesChanged?.Invoke();
    }

    /// <summary>Re-cleans routes whose process has exited.</summary>
    private void Maintain()
    {
        try
        {
            lock (_lock)
            {
                foreach (var r in _routes.Values.ToArray())
                {
                    bool alive;
                    try { var p = System.Diagnostics.Process.GetProcessById(r.Pid); alive = !p.HasExited; }
                    catch { alive = false; }
                    if (!alive || !r.Capture.IsRunning && r.Capture.ExitCode != 0)
                    {
                        _routes.Remove(r.Pid);
                        r.Dispose();
                        RoutesChanged?.Invoke();
                    }
                }
            }
        }
        catch { }
    }

    public void Dispose()
    {
        _maintenance.Dispose();
        StopAll();
    }

    private sealed class ActiveRoute : IDisposable
    {
        public required int Pid;
        public required string ExeName;
        public required string TargetDeviceId;
        public required string Mode;
        public required ProcessLoopbackCapture Capture;
        public required AudioPipe Pipe;
        public required WasapiRenderStream Render;

        public void Dispose()
        {
            Capture.Dispose();
            Render.Dispose();
        }
    }
}
