using System.Diagnostics;
using NAudio.CoreAudioApi;

namespace SoundHelper.Core.Sessions;

public sealed record SessionSnapshot(
    string DeviceId,
    int Pid,
    string ExeName,
    string ExePath,
    string DisplayName,
    float Volume,
    bool Muted)
{
    public bool IsSystemSounds => Pid == 0;
    public string Key => $"{Pid}:{DeviceId}";
}

/// <summary>
/// Polls per-endpoint audio sessions (what the Volume Mixer shows) and controls
/// per-application volume/mute. Polling avoids fragile COM event plumbing and is
/// cheap (a handful of sessions, every 500 ms).
/// </summary>
public sealed class SessionService : IDisposable
{
    private readonly NAudio.CoreAudioApi.MMDeviceEnumerator _enum = new();

    /// <summary>Enumerates active render devices as raw MMDevices (caller disposes each).</summary>
    private IEnumerable<NAudio.CoreAudioApi.MMDevice> EnumerateRenderDevices()
    {
        foreach (var d in _enum.EnumerateAudioEndPoints(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active))
            yield return d;
    }

    public IReadOnlyList<SessionSnapshot> GetSessions()
    {
        var result = new List<SessionSnapshot>();
        foreach (var dev in EnumerateRenderDevices())
        {
            try
            {
                NAudio.CoreAudioApi.AudioSessionManager? mgr = null;
                try
                {
                    mgr = dev.AudioSessionManager;
                    var sessions = mgr.Sessions;
                    for (int i = 0; i < sessions.Count; i++)
                    {
                        AudioSessionControl? c = null;
                        try
                        {
                            c = sessions[i];
                            int pid = unchecked((int)c.GetProcessID);
                            float vol;
                            bool mute;
                            try { vol = c.SimpleAudioVolume.Volume; mute = c.SimpleAudioVolume.Mute; }
                            catch { continue; } // session died mid-poll
                            string display = c.DisplayName ?? "";
                            var (exeName, exePath) = GetProcessInfo(pid, display);
                            if (string.IsNullOrEmpty(display)) display = exeName;
                            result.Add(new SessionSnapshot(dev.ID, pid, exeName, exePath, display, vol, mute));
                        }
                        catch { }
                        finally { c?.Dispose(); }
                    }
                }
                catch { }
                finally { mgr?.Dispose(); }
            }
            finally { dev.Dispose(); }
        }
        return result;
    }

    private static (string name, string path) GetProcessInfo(int pid, string display)
    {
        if (pid == 0) return ("system", "");
        try
        {
            var p = Process.GetProcessById(pid);
            string path = "";
            try { path = p.MainModule?.FileName ?? ""; } catch { }
            return (p.ProcessName.ToLowerInvariant(), path);
        }
        catch { return ("pid" + pid, ""); }
    }

    public bool SetVolume(string deviceId, int pid, float volume)
    {
        return Mutate(deviceId, pid, c => c.SimpleAudioVolume.Volume = Math.Clamp(volume, 0f, 1f));
    }

    public bool SetMute(string deviceId, int pid, bool mute)
    {
        return Mutate(deviceId, pid, c => c.SimpleAudioVolume.Mute = mute);
    }

    private bool Mutate(string deviceId, int pid, Action<AudioSessionControl> action)
    {
        using var dev = OpenDevice(deviceId);
        if (dev is null) return false;
        NAudio.CoreAudioApi.AudioSessionManager? mgr = null;
        try
        {
            mgr = dev.AudioSessionManager;
            var sessions = mgr.Sessions;
            for (int i = 0; i < sessions.Count; i++)
            {
                AudioSessionControl? c = null;
                try
                {
                    c = sessions[i];
                    if (unchecked((int)c.GetProcessID) == pid)
                    {
                        action(c);
                        return true;
                    }
                }
                catch { }
                finally { c?.Dispose(); }
            }
        }
        catch { }
        finally { mgr?.Dispose(); }
        return false;
    }

    /// <summary>Finds the first device on which the given pid has an active session.</summary>
    public string? FindDeviceForPid(int pid)
    {
        foreach (var s in GetSessions())
            if (s.Pid == pid) return s.DeviceId;
        return null;
    }

    private MMDevice? OpenDevice(string deviceId)
    {
        foreach (var d in EnumerateRenderDevices())
        {
            if (d.ID == deviceId) return d;
            d.Dispose();
        }
        return null;
    }

    public void Dispose() => _enum.Dispose();
}
