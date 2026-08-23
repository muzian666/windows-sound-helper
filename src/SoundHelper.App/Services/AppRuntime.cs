using System.Windows;
using NAudio.CoreAudioApi;
using SoundHelper.Core.Devices;
using SoundHelper.Core.Engine;
using SoundHelper.Core.Rules;
using SoundHelper.Core.Settings;
using SoundHelper.Core.Sessions;

namespace SoundHelper.App.Services;

/// <summary>Composition root wiring the audio engines, rule store and settings together.</summary>
public sealed class AppRuntime : IDisposable
{
    public SettingsStore SettingsStore { get; } = new();
    public RuleStore Rules { get; } = new();
    public LayoutStore LayoutStore { get; } = new();
    public DeviceService Devices { get; } = new();
    public SessionService Sessions { get; } = new();

    public MirrorEngine Mirror { get; }
    public RouteEngine Router { get; }
    public SpatialEngine Spatial { get; }

    private readonly HashSet<string> _rulesAppliedTo = new();
    private readonly object _stateLock = new();

    /// <summary>Raised whenever the UI should refresh (device/session/route changes).</summary>
    public event Action? StateChanged;

    public AppRuntime()
    {
        var s = SettingsStore.Settings;
        Mirror = new MirrorEngine(Devices)
        {
            LatencyMs = s.LatencyMs,
            MmcssProfile = s.MmcssProfile,
        };
        Mirror.Error += _ => StateChanged?.Invoke();
        Mirror.StateChanged += () => StateChanged?.Invoke();

        Router = new RouteEngine(Sessions)
        {
            LatencyMs = s.LatencyMs,
            MmcssProfile = s.MmcssProfile,
        };
        Router.Error += _ => StateChanged?.Invoke();
        Router.RoutesChanged += () => StateChanged?.Invoke();

        Spatial = new SpatialEngine
        {
            LatencyMs = s.LatencyMs,
            MmcssProfile = s.MmcssProfile,
        };
        Spatial.Error += _ => StateChanged?.Invoke();
        Spatial.StateChanged += () => StateChanged?.Invoke();
        Spatial.ApplyLayout(LayoutStore.Layout);

        Devices.DevicesChanged += () => StateChanged?.Invoke();
    }

    public void Start()
    {
        var s = SettingsStore.Settings;
        if (s.MirrorTargets.Count > 0)
            ApplyMirrorTargets();
        RefreshSessions(); // apply rules to already-running apps
    }

    private bool IdExists(string deviceId) =>
        Devices.ListRenderDevices().Any(d => d.Id == deviceId);

    public void SetLatency(int latencyMs, string mmcss)
    {
        SettingsStore.Settings.LatencyMs = latencyMs;
        SettingsStore.Settings.MmcssProfile = mmcss;
        SettingsStore.Save();

        bool hadMirror = Mirror.Running;
        Mirror.Stop();
        Mirror.LatencyMs = latencyMs;
        Mirror.MmcssProfile = mmcss;
        if (hadMirror) Mirror.Start();

        Router.LatencyMs = latencyMs;
        Router.MmcssProfile = mmcss;
        Spatial.LatencyMs = latencyMs;
        Spatial.MmcssProfile = mmcss;
        // restart active routes under new settings
        foreach (var r in Router.GetRoutes())
            Router.Route(r.Pid, r.ExeName, r.TargetDeviceId, r.Mode);
        StateChanged?.Invoke();
    }

    // ---- devices ----

    public void SetDefaultDevice(string deviceId) => Devices.SetDefaultDevice(deviceId);

    public void SetMirror(string deviceId, bool enable)
    {
        var set = new HashSet<string>(SettingsStore.Settings.MirrorTargets, StringComparer.OrdinalIgnoreCase);
        if (enable) set.Add(deviceId); else set.Remove(deviceId);
        SettingsStore.Settings.MirrorTargets = set.ToList();
        SettingsStore.Save();
        ApplyMirrorTargets();
        StateChanged?.Invoke();
    }

    public bool IsMirrorTarget(string deviceId) =>
        SettingsStore.Settings.MirrorTargets.Contains(deviceId, StringComparer.OrdinalIgnoreCase);

    /// <summary>Mirrors and spatial speakers are mutually exclusive per device
    /// (both render onto the same endpoint → doubled audio).</summary>
    private void ApplyMirrorTargets()
    {
        var spatialDevices = new HashSet<string>(
            LayoutStore.Layout.Devices.Where(d => d.Enabled).Select(d => d.DeviceId),
            StringComparer.OrdinalIgnoreCase);
        var effective = SettingsStore.Settings.MirrorTargets
            .Where(id => IdExists(id) && !spatialDevices.Contains(id));
        Mirror.SetTargets(effective);
        if (effective.Any()) Mirror.Start();
    }

    /// <summary>Applies a modified spatial layout: persist, push to the engine, and
    /// re-evaluate mirror exclusions.</summary>
    public void ApplyLayout(SoundHelper.Core.Rules.SpatialLayout layout)
    {
        LayoutStore.Layout = layout;
        LayoutStore.Save();
        Spatial.ApplyLayout(layout);
        ApplyMirrorTargets();
        // pick up already-running positioned apps
        RefreshSessions();
        StateChanged?.Invoke();
    }

    /// <summary>Adds (or re-places) a device on the spatial canvas.</summary>
    public void SetLayoutDevice(string deviceId, string name, double x, double y, bool enabled)
    {
        var layout = LayoutStore.Layout;
        var dev = layout.FindDevice(deviceId);
        if (dev is null)
        {
            dev = new LayoutDevice { DeviceId = deviceId, Name = name };
            layout.Devices.Add(dev);
        }
        dev.Name = name;
        dev.X = x;
        dev.Y = y;
        dev.Enabled = enabled;
        ApplyLayout(layout);
    }

    public void SetLayoutApp(string exeName, double x, double y)
    {
        var layout = LayoutStore.Layout;
        var app = layout.FindApp(exeName);
        if (app is null)
        {
            app = new LayoutApp { ExeName = exeName };
            layout.Apps.Add(app);
        }
        app.X = x;
        app.Y = y;
        ApplyLayout(layout);
    }

    public void RemoveLayoutApp(string exeName)
    {
        var layout = LayoutStore.Layout;
        layout.Apps.RemoveAll(a => a.ExeName.Equals(exeName, StringComparison.OrdinalIgnoreCase));
        ApplyLayout(layout);
    }

    // ---- sessions ----

    public void SetSessionVolume(SessionSnapshot session, float volume)
    {
        Sessions.SetVolume(session.DeviceId, session.Pid, volume);
    }

    public void SetSessionMute(SessionSnapshot session, bool mute)
    {
        Sessions.SetMute(session.DeviceId, session.Pid, mute);
    }

    /// <summary>Saves a volume/mute rule for the app and applies it now.</summary>
    public void SaveVolumeRule(string exeName, float? volume, bool? mute)
    {
        var rule = Rules.GetOrCreate(exeName);
        rule.Volume = volume;
        rule.Mute = mute;
        Rules.Save();
    }

    // ---- routing ----

    /// <summary>Routes an app session. targetDeviceId == null stops routing.</summary>
    public void SetRoute(SessionSnapshot session, string? targetDeviceId)
    {
        var rule = Rules.Find(session.ExeName);
        if (targetDeviceId is null)
        {
            if (rule?.OutputDeviceId is not null)
            {
                rule.OutputDeviceId = null;
                Rules.Save();
            }
            Router.StopRoute(session.Pid);
        }
        else
        {
            var r = Rules.GetOrCreate(session.ExeName);
            r.OutputDeviceId = targetDeviceId;
            r.RouteMode = SettingsStore.Settings.RouteMode;
            Rules.Save();
            if (session.Pid != 0)
                Router.Route(session.Pid, session.ExeName, targetDeviceId, r.RouteMode);
        }
        StateChanged?.Invoke();
    }

    public string? RouteTargetFor(SessionSnapshot session)
    {
        var viaEngine = Router.GetRouteTarget(session.Pid);
        if (viaEngine is not null) return viaEngine;
        return Rules.Find(session.ExeName)?.OutputDeviceId;
    }

    // ---- master volume of default device ----

    public (float volume, bool muted, string? deviceName) GetMasterState()
    {
        var enumr = new MMDeviceEnumerator();
        try
        {
            using var dev = enumr.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            string name = dev.FriendlyName;
            var ev = dev.AudioEndpointVolume;
            return (ev.MasterVolumeLevelScalar, ev.Mute, name);
        }
        catch { return (0, false, Devices.GetDefaultDeviceName()); }
        finally { enumr.Dispose(); }
    }

    public void SetMasterVolume(float volume)
    {
        var enumr = new MMDeviceEnumerator();
        try
        {
            using var dev = enumr.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            dev.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(volume, 0f, 1f);
        }
        catch { }
        finally { enumr.Dispose(); }
    }

    public void SetMasterMute(bool mute)
    {
        var enumr = new MMDeviceEnumerator();
        try
        {
            using var dev = enumr.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            dev.AudioEndpointVolume.Mute = mute;
        }
        catch { }
        finally { enumr.Dispose(); }
    }

    // ---- periodic refresh + rule application on new sessions ----

    public IReadOnlyList<SessionSnapshot> RefreshSessions()
    {
        var snapshot = Sessions.GetSessions();
        lock (_stateLock)
        {
            foreach (var s in snapshot)
            {
                var key = s.Key;
                if (!_rulesAppliedTo.Add(key)) continue;
                var rule = Rules.Find(s.ExeName);
                if (rule is null) continue;
                try
                {
                    if (rule.Volume is float v) Sessions.SetVolume(s.DeviceId, s.Pid, v);
                    if (rule.Mute is bool m) Sessions.SetMute(s.DeviceId, s.Pid, m);
                    if (rule.OutputDeviceId is string dev && s.Pid != 0)
                        Router.Route(s.Pid, s.ExeName, dev, rule.RouteMode);
                }
                catch { }

                // spatial zoning: start rendering positioned apps onto layout speakers
                if (s.Pid != 0 && !Router.HasRoute(s.Pid) && LayoutStore.Layout.FindApp(s.ExeName) is not null)
                {
                    try { Spatial.StartApp(s.Pid, s.ExeName); } catch { }
                }
            }
        }
        return snapshot;
    }

    public void Dispose()
    {
        Router.Dispose();
        Spatial.Dispose();
        Mirror.Dispose();
        Sessions.Dispose();
        Devices.Dispose();
    }
}
