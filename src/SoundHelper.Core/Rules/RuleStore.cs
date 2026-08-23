using System.IO;
using System.Text.Json;

namespace SoundHelper.Core.Rules;

/// <summary>A persistent per-application rule. ExeName is the lowercase process name
/// without ".exe" ("system" matches the system sounds session, pid 0).</summary>
public sealed class AppRule
{
    public string ExeName { get; set; } = "";
    /// <summary>0..1; null = don't touch.</summary>
    public float? Volume { get; set; }
    public bool? Mute { get; set; }
    /// <summary>Target endpoint id for routing; null = play on default.</summary>
    public string? OutputDeviceId { get; set; }
    /// <summary>"Move" (default) or "Copy".</summary>
    public string RouteMode { get; set; } = "Move";
}

public sealed class RuleStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public string Path { get; }
    private List<AppRule> _rules = new();

    public RuleStore(string? path = null)
    {
        Path = path ?? System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SoundHelper", "rules.json");
        Load();
    }

    public IReadOnlyList<AppRule> Rules => _rules;

    public void Load()
    {
        try
        {
            if (File.Exists(Path))
                _rules = JsonSerializer.Deserialize<List<AppRule>>(File.ReadAllText(Path)) ?? new();
        }
        catch { _rules = new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        File.WriteAllText(Path, JsonSerializer.Serialize(_rules, JsonOpts));
    }

    public AppRule? Find(string exeName) =>
        _rules.FirstOrDefault(r => r.ExeName.Equals(exeName, StringComparison.OrdinalIgnoreCase));

    public AppRule GetOrCreate(string exeName)
    {
        var r = Find(exeName);
        if (r is null)
        {
            r = new AppRule { ExeName = exeName };
            _rules.Add(r);
        }
        return r;
    }

    public void Remove(string exeName)
    {
        _rules.RemoveAll(r => r.ExeName.Equals(exeName, StringComparison.OrdinalIgnoreCase));
        Save();
    }
}
