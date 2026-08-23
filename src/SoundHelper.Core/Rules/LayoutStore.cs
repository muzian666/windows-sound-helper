using System.IO;
using System.Text.Json;

namespace SoundHelper.Core.Rules;

/// <summary>A speaker placed on the spatial layout canvas. Coordinates are
/// normalized (0..1) so the layout survives window resizing.</summary>
public sealed class LayoutDevice
{
    public string DeviceId { get; set; } = "";
    public string Name { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public bool Enabled { get; set; } = true;
}

/// <summary>An application placed on the layout canvas; its audio is rendered to
/// every enabled speaker with a distance-based gain.</summary>
public sealed class LayoutApp
{
    public string ExeName { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
}

public sealed class SpatialLayout
{
    public List<LayoutDevice> Devices { get; set; } = new();
    public List<LayoutApp> Apps { get; set; } = new();
    /// <summary>Normalized radius: gain falls linearly from 1 at distance 0 to 0 at radius.</summary>
    public double Radius { get; set; } = 0.8;

    public LayoutDevice? FindDevice(string deviceId) =>
        Devices.FirstOrDefault(d => d.DeviceId.Equals(deviceId, StringComparison.OrdinalIgnoreCase));

    public LayoutApp? FindApp(string exeName) =>
        Apps.FirstOrDefault(a => a.ExeName.Equals(exeName, StringComparison.OrdinalIgnoreCase));
}

public sealed class LayoutStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public string Path { get; }
    public SpatialLayout Layout { get; set; } = new();

    public LayoutStore(string? path = null)
    {
        Path = path ?? System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SoundHelper", "layout.json");
        Load();
    }

    public void Load()
    {
        try
        {
            if (File.Exists(Path))
                Layout = JsonSerializer.Deserialize<SpatialLayout>(File.ReadAllText(Path)) ?? new();
        }
        catch { Layout = new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        File.WriteAllText(Path, JsonSerializer.Serialize(Layout, JsonOpts));
    }
}
