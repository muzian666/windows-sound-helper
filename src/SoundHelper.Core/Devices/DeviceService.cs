using NAudio.CoreAudioApi;
using SoundHelper.Core.Interop;

namespace SoundHelper.Core.Devices;

public sealed record RenderDeviceInfo(string Id, string Name, string AdapterName, bool IsDefault);

/// <summary>Enumerates render endpoints, watches for changes (poll-based, robust),
/// and switches the default device.</summary>
public sealed class DeviceService : IDisposable
{
    private readonly NAudio.CoreAudioApi.MMDeviceEnumerator _enumerator = new();
    private readonly System.Threading.Timer _watcher;
    private volatile bool _disposed;
    private List<(string id, DeviceState state)> _snapshot = new();

    public event Action? DevicesChanged;

    public DeviceService()
    {
        _watcher = new System.Threading.Timer(_ =>
        {
            try
            {
                var current = QuerySnapshot();
                bool changed = current.Count != _snapshot.Count;
                if (!changed)
                {
                    for (int i = 0; i < current.Count; i++)
                        if (current[i] != _snapshot[i]) { changed = true; break; }
                }
                if (changed)
                {
                    _snapshot = current;
                    DevicesChanged?.Invoke();
                }
            }
            catch { }
        }, null, 500, 500);
        _snapshot = QuerySnapshot();
    }

    private List<(string, DeviceState)> QuerySnapshot()
    {
        var list = new List<(string, DeviceState)>();
        foreach (var d in _enumerator.EnumerateAudioEndPoints(DataFlow.Render,
                     DeviceState.Active | DeviceState.Disabled | DeviceState.Unplugged | DeviceState.NotPresent))
        {
            using var _ = d;
            list.Add((d.ID, d.State));
        }
        return list;
    }

    public IReadOnlyList<RenderDeviceInfo> ListRenderDevices(bool activeOnly = true)
    {
        var defaultId = GetDefaultDeviceId();
        var result = new List<RenderDeviceInfo>();
        var states = activeOnly ? DeviceState.Active : DeviceState.Active | DeviceState.Disabled | DeviceState.Unplugged;
        foreach (var d in _enumerator.EnumerateAudioEndPoints(DataFlow.Render, states))
        {
            using var _ = d;
            string name, adapter;
            try { name = d.FriendlyName; } catch { name = d.ID; }
            try { adapter = d.DeviceFriendlyName; } catch { adapter = ""; }
            result.Add(new RenderDeviceInfo(d.ID, name, adapter, d.ID == defaultId));
        }
        return result;
    }

    public string? GetDefaultDeviceId()
    {
        try
        {
            using var dev = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            return dev?.ID;
        }
        catch { return null; }
    }

    public string? GetDefaultDeviceName()
    {
        var id = GetDefaultDeviceId();
        if (id is null) return null;
        foreach (var d in _enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using var _ = d;
            if (d.ID == id) { try { return d.FriendlyName; } catch { return id; } }
        }
        return id;
    }

    /// <summary>Switches the default render endpoint (console + multimedia + communications).</summary>
    public void SetDefaultDevice(string deviceId)
    {
        PolicyConfigInterop.SetDefaultForAllRoles(deviceId);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _watcher.Dispose();
        _enumerator.Dispose();
    }
}
