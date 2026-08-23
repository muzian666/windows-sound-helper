using System.IO;
using System.Text.Json;

namespace SoundHelper.Core.Settings;

public sealed class AppSettings
{
    /// <summary>Target total mirror/route latency in ms (buffer ~2x this).</summary>
    public int LatencyMs { get; set; } = 60;
    /// <summary>MMCSS profile: "Audio" (standard) or "Pro Audio" (lower latency).</summary>
    public string MmcssProfile { get; set; } = "Audio";
    /// <summary>Devices that receive a mirror of the default device.</summary>
    public List<string> MirrorTargets { get; set; } = new();
    /// <summary>None | User | Machine | Task</summary>
    public string Autostart { get; set; } = "None";
    /// <summary>Probe result: can we mute the original session while process-loopback capturing it?</summary>
    public bool? MuteRedirectSupported { get; set; }
    /// <summary>Route mode: Copy (default, works everywhere) or Move (experimental).</summary>
    public string RouteMode { get; set; } = "Copy";
    public bool StartMinimized { get; set; } = true;
}

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public string Path { get; }
    public AppSettings Settings { get; private set; } = new();

    public SettingsStore(string? path = null)
    {
        Path = path ?? System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SoundHelper", "settings.json");
        Load();
    }

    public void Load()
    {
        try
        {
            if (File.Exists(Path))
                Settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path)) ?? new();
        }
        catch { Settings = new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        File.WriteAllText(Path, JsonSerializer.Serialize(Settings, JsonOpts));
    }
}
