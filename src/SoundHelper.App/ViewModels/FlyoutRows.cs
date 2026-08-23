using System.Windows;
using System.Windows.Media;

namespace SoundHelper.App.ViewModels;

public sealed class DeviceRowVM
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string AdapterName { get; init; }
    public bool IsDefault { get; init; }
    public bool IsMirrorTarget { get; set; }
    /// <summary>Cannot mirror the current default device onto itself.</summary>
    public bool CanMirror => !IsDefault;
    public Visibility IsDefaultVisibility => IsDefault ? Visibility.Visible : Visibility.Collapsed;
}

public sealed class SessionRowVM
{
    public required string Key { get; init; }
    public required string DeviceId { get; init; }
    public required int Pid { get; init; }
    public required string ExeName { get; init; }
    public required string ExePath { get; init; }
    public required string DisplayName { get; init; }
    public ImageSource? Icon { get; init; }
    public bool IsRoutable => Pid != 0;

    public bool Muted { get; private set; }
    public string MuteGlyph => Muted ? "🔇" : "🔊";

    private static readonly Brush MutedBrush = MakeFrozen(0x9A, 0xA3, 0xB2);
    private static readonly Brush NormalBrush = MakeFrozen(0xF2, 0xF4, 0xF8);
    public Brush NameBrush => Muted ? MutedBrush : NormalBrush;

    public IReadOnlyList<string> RouteChoices { get; init; } = new[] { "默认设备" };
    public int RouteChoiceIndex { get; set; }

    private bool _suppressVolumeCallback;
    private int _volumePercent;
    public int VolumePercent
    {
        get => _volumePercent;
        set
        {
            _volumePercent = value;
            if (!_suppressVolumeCallback)
                VolumeChanged?.Invoke(value / 100f);
        }
    }

    public Action<float>? VolumeChanged { get; set; }
    public Action<int>? RouteChanged { get; set; } // -1 = default, else index into DeviceChoicesIds
    public IReadOnlyList<string> DeviceChoicesIds { get; init; } = new[] { "" };

    private static Brush MakeFrozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public static SessionRowVM Create(
        string key, string deviceId, int pid, string exeName, string exePath, string displayName,
        ImageSource? icon, bool muted, float volume,
        IReadOnlyList<string> routeChoiceNames, IReadOnlyList<string> deviceIds, int routeIndex,
        Action<float> onVolume, Action<int> onRoute)
    {
        var vm = new SessionRowVM
        {
            Key = key,
            DeviceId = deviceId,
            Pid = pid,
            ExeName = exeName,
            ExePath = exePath,
            DisplayName = displayName,
            Icon = icon,
            Muted = muted,
            RouteChoices = routeChoiceNames,
            DeviceChoicesIds = deviceIds,
            RouteChoiceIndex = routeIndex,
            VolumeChanged = onVolume,
            RouteChanged = onRoute,
        };
        vm._suppressVolumeCallback = true;
        vm.VolumePercent = (int)Math.Round(volume * 100);
        vm._suppressVolumeCallback = false;
        return vm;
    }
}
