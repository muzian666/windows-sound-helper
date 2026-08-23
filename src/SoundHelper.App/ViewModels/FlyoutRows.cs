using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

namespace SoundHelper.App.ViewModels;

/// <summary>Stable row VMs: the flyout updates these in place (INPC) instead of
/// rebuilding the ItemsSource, so drags/combos are never interrupted by refreshes.</summary>
public abstract class RowVmBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }
}

public sealed class DeviceRowVM : RowVmBase
{
    private string _name = "";
    private string _adapter = "";
    private bool _isDefault;
    private bool _isMirrorTarget;

    public required string Id { get; init; }
    public string Name { get => _name; private set => Set(ref _name, value); }
    public string AdapterName { get => _adapter; private set => Set(ref _adapter, value); }
    public bool IsDefault { get => _isDefault; private set { if (Set(ref _isDefault, value)) { Raise(nameof(CanMirror)); Raise(nameof(IsDefaultVisibility)); } } }
    public bool IsMirrorTarget { get => _isMirrorTarget; set => Set(ref _isMirrorTarget, value); }
    public bool CanMirror => !IsDefault;
    public Visibility IsDefaultVisibility => IsDefault ? Visibility.Visible : Visibility.Collapsed;

    public void Update(string name, string adapter, bool isDefault, bool isMirrorTarget)
    {
        Name = name;
        AdapterName = string.IsNullOrEmpty(adapter) ? "" : $" · {adapter}";
        IsDefault = isDefault;
        IsMirrorTarget = isMirrorTarget;
    }
}

public sealed class SessionRowVM : RowVmBase
{
    private bool _muted;
    private int _volumePercent;
    private int _routeIndex;
    private IReadOnlyList<string> _routeChoices = new[] { "默认设备" };

    public required string Key { get; init; }
    public required string DeviceId { get; init; }
    public required int Pid { get; init; }
    public required string ExeName { get; init; }
    public required string ExePath { get; init; }
    private string _displayName = "";
    public string DisplayName { get => _displayName; private set => Set(ref _displayName, value); }
    public ImageSource? Icon { get; init; }
    public bool IsRoutable => Pid != 0;

    public bool Muted { get => _muted; private set { if (Set(ref _muted, value)) { Raise(nameof(MuteGlyph)); Raise(nameof(NameBrush)); } } }
    public string MuteGlyph => Muted ? "🔇" : "🔊";
    public Brush NameBrush => Muted ? MutedBrush : NormalBrush;

    public IReadOnlyList<string> RouteChoices { get => _routeChoices; private set => Set(ref _routeChoices, value); }
    public int RouteChoiceIndex { get => _routeIndex; set => Set(ref _routeIndex, value); }
    public IReadOnlyList<string> DeviceChoicesIds { get; private set; } = new[] { "" };

    private bool _suppressVolumeCallback;
    public int VolumePercent
    {
        get => _volumePercent;
        set
        {
            if (Set(ref _volumePercent, value))
            {
                Raise(nameof(VolumeText));
                if (!_suppressVolumeCallback)
                    VolumeChanged?.Invoke(value / 100f);
            }
        }
    }

    /// <summary>Editable numeric display (0-100); typing + Enter/LostFocus commits.</summary>
    public string VolumeText
    {
        get => _volumePercent.ToString();
        set
        {
            if (int.TryParse((value ?? "").Trim(), out var v))
                VolumePercent = Math.Clamp(v, 0, 100);
            Raise(nameof(VolumeText));
        }
    }

    public Action<float>? VolumeChanged { get; set; }
    public Action<int>? RouteChanged { get; set; } // -1 = default, else index into DeviceChoicesIds

    private static readonly Brush MutedBrush = MakeFrozen(0x9A, 0xA3, 0xB2);
    private static readonly Brush NormalBrush = MakeFrozen(0x1A, 0x1D, 0x23);

    private static Brush MakeFrozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    /// <summary>In-place state sync from a session poll (skips volume while the user
    /// is dragging that row's slider, and the combo index while its dropdown is open).</summary>
    public void SyncState(string displayName, bool muted, float volume, int routeIndex,
        IReadOnlyList<string> routeChoices, IReadOnlyList<string> routeIds,
        bool skipVolume, bool skipRouteIndex)
    {
        DisplayName = displayName;
        Muted = muted;
        RouteChoices = routeChoices;
        DeviceChoicesIds = routeIds;
        if (!skipRouteIndex) RouteChoiceIndex = routeIndex;
        if (!skipVolume)
        {
            _suppressVolumeCallback = true;
            VolumePercent = (int)Math.Round(volume * 100);
            _suppressVolumeCallback = false;
        }
    }
}
