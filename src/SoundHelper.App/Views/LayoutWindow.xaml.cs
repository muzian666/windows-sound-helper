using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using SoundHelper.App.Services;
using SoundHelper.App.Utils;

namespace SoundHelper.App.Views;

/// <summary>
/// Drag-and-drop room map: place speakers and apps; each app's volume on each speaker
/// falls with distance (zoning). Positions are stored normalized (0..1).
/// </summary>
public partial class LayoutWindow : Window
{
    private readonly AppRuntime _rt;
    private FrameworkElement? _dragElement;
    private Point _dragOffset;
    private bool _dragging;
    private bool _suppressNextDrop;
    private readonly DispatcherTimer _radiusDebounce;
    private bool _loading = true;

    private const double ItemW = 92;
    private const double ItemH = 46;

    public LayoutWindow(AppRuntime rt)
    {
        _rt = rt;
        InitializeComponent();
        _radiusDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _radiusDebounce.Tick += (_, _) => { _radiusDebounce.Stop(); ApplyRadius(); };
        RadiusSlider.Value = _rt.LayoutStore.Layout.Radius;
        RadiusText.Text = _rt.LayoutStore.Layout.Radius.ToString("F2");
        _loading = false;

        RenderAll();
        _rt.StateChanged += OnStateChanged;
        Loaded += (_, _) => RefreshSessionCombo();
    }

    private void OnStateChanged() => Dispatcher.BeginInvoke(() => { if (!_dragging) RenderAll(); });

    private void RenderAll()
    {
        RenderCanvas();
        RenderDeviceList();
        RefreshSessionCombo();
    }

    // ---- canvas ----

    private void RenderCanvas()
    {
        MapCanvas.Children.Clear();
        if (MapCanvas.ActualWidth < 10 || MapCanvas.ActualHeight < 10) return;

        var layout = _rt.LayoutStore.Layout;
        foreach (var dev in layout.Devices.Where(d => d.Enabled))
            MapCanvas.Children.Add(MakeSpeakerItem(dev.DeviceId, dev.Name, dev.X, dev.Y));
        foreach (var app in layout.Apps)
            MapCanvas.Children.Add(MakeAppItem(app.ExeName, app.X, app.Y));
    }

    private UIElement MakeSpeakerItem(string deviceId, string name, double nx, double ny)
    {
        var el = MakeItem("🔊", name, Color.FromRgb(0xDC, 0xEB, 0xF9), Color.FromRgb(0x00, 0x67, 0xC0), deviceId, isDevice: true);
        Position(el, nx, ny);
        return el;
    }

    private UIElement MakeAppItem(string exeName, double nx, double ny)
    {
        var el = MakeItem("🎵", exeName, Color.FromRgb(0xFF, 0xE9, 0xD6), Color.FromRgb(0xB2, 0x5E, 0x00), exeName, isDevice: false);
        Position(el, nx, ny);
        return el;
    }

    private FrameworkElement MakeItem(string glyph, string label, Color bg, Color border, string tag, bool isDevice)
    {
        var borderEl = new Border
        {
            Width = ItemW,
            Height = ItemH,
            CornerRadius = new CornerRadius(isDevice ? 8 : 22),
            BorderBrush = new SolidColorBrush(border),
            BorderThickness = new Thickness(1.5),
            Background = new SolidColorBrush(Color.FromArgb(230, bg.R, bg.G, bg.B)),
            Cursor = Cursors.Hand,
            Tag = (tag, isDevice),
            ToolTip = isDevice ? $"音响: {label}（拖动摆放）" : $"应用: {label}（拖动摆放，双击移除）",
            Uid = tag + (isDevice ? "|dev" : "|app"),
        };
        var sp = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        sp.Children.Add(new TextBlock { Text = glyph, FontSize = 16, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.FromRgb(0x1A, 0x1D, 0x23)),
            MaxWidth = 60,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0),
        });
        borderEl.Child = sp;
        borderEl.MouseLeftButtonDown += OnItemDown;
        borderEl.MouseMove += OnItemMove;
        borderEl.MouseLeftButtonUp += OnItemUp;
        borderEl.MouseLeftButtonDown += OnItemDoubleClickCheck;
        return borderEl;
    }

    private void Position(FrameworkElement el, double nx, double ny)
    {
        var x = Math.Clamp(nx, 0, 1) * Math.Max(MapCanvas.ActualWidth - ItemW, 1);
        var y = Math.Clamp(ny, 0, 1) * Math.Max(MapCanvas.ActualHeight - ItemH, 1);
        Canvas.SetLeft(el, x);
        Canvas.SetTop(el, y);
    }

    private (double nx, double ny) Normalized(FrameworkElement el)
    {
        var x = Canvas.GetLeft(el) / Math.Max(MapCanvas.ActualWidth - ItemW, 1);
        var y = Canvas.GetTop(el) / Math.Max(MapCanvas.ActualHeight - ItemH, 1);
        return (Math.Clamp(x, 0, 1), Math.Clamp(y, 0, 1));
    }

    private void OnItemDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement el) return;
        _dragElement = el;
        _dragging = true;
        var pos = e.GetPosition(MapCanvas);
        _dragOffset = new Point(pos.X - Canvas.GetLeft(el), pos.Y - Canvas.GetTop(el));
        el.CaptureMouse();
        e.Handled = true;
    }

    private void OnItemMove(object sender, MouseEventArgs e)
    {
        if (!_dragging || _dragElement is not { } el) return;
        var pos = e.GetPosition(MapCanvas);
        var x = Math.Clamp(pos.X - _dragOffset.X, 0, Math.Max(MapCanvas.ActualWidth - ItemW, 0));
        var y = Math.Clamp(pos.Y - _dragOffset.Y, 0, Math.Max(MapCanvas.ActualHeight - ItemH, 0));
        Canvas.SetLeft(el, x);
        Canvas.SetTop(el, y);
    }

    private void OnItemUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragElement is not { } el) return;
        el.ReleaseMouseCapture();
        if (_suppressNextDrop)
        {
            _suppressNextDrop = false;
            _dragging = false;
            _dragElement = null;
            return;
        }
        var (nx, ny) = Normalized(el);
        var (tag, isDevice) = ((string, bool))el.Tag;
        _dragging = false;
        _dragElement = null;
        if (isDevice)
        {
            var dev = _rt.LayoutStore.Layout.FindDevice(tag);
            if (dev is not null) _rt.SetLayoutDevice(tag, dev.Name, nx, ny, dev.Enabled);
        }
        else
        {
            _rt.SetLayoutApp(tag, nx, ny);
        }
    }

    private void OnCanvasMouseUp(object sender, MouseButtonEventArgs e) { /* canvas click: nothing */ }

    private void OnItemDoubleClickCheck(object sender, MouseButtonEventArgs e)
    {
        // double-click on an app removes it from the layout
        if (e.ClickCount == 2 && sender is FrameworkElement el &&
            el.Tag is (string tag, bool isDevice) && !isDevice)
        {
            _suppressNextDrop = true;
            _rt.RemoveLayoutApp(tag);
        }
    }

    private void OnCanvasSizeChanged(object sender, SizeChangedEventArgs e) => RenderCanvas();

    // ---- device sidebar ----

    private void RenderDeviceList()
    {
        DeviceCheckList.Children.Clear();
        var layout = _rt.LayoutStore.Layout;
        foreach (var info in _rt.Devices.ListRenderDevices())
        {
            var known = layout.FindDevice(info.Id);
            var cb = new CheckBox
            {
                Content = info.Name + (info.IsDefault ? "（默认）" : ""),
                IsChecked = known?.Enabled ?? false,
                Tag = info.Id,
                ToolTip = info.AdapterName,
            };
            cb.Checked += (_, _) => ToggleDevice(info.Id, info.Name, true);
            cb.Unchecked += (_, _) => ToggleDevice(info.Id, info.Name, false);
            DeviceCheckList.Children.Add(cb);
        }
    }

    private void ToggleDevice(string deviceId, string name, bool enabled)
    {
        var layout = _rt.LayoutStore.Layout;
        var known = layout.FindDevice(deviceId);
        double x = known?.X ?? 0.5 + (DateTime.Now.Ticks % 97) / 97.0 * 0.3 - 0.15;
        double y = known?.Y ?? 0.2 + (DateTime.Now.Ticks % 53) / 53.0 * 0.5;
        _rt.SetLayoutDevice(deviceId, name, x, y, enabled);
    }

    // ---- app add ----

    private void RefreshSessionCombo()
    {
        try
        {
            var sessions = _rt.RefreshSessions().Where(s => s.Pid != 0).GroupBy(s => s.ExeName).Select(g => g.First()).ToList();
            var current = SessionCombo.SelectedItem as string;
            SessionCombo.Items.Clear();
            foreach (var s in sessions)
                SessionCombo.Items.Add(s.ExeName);
            if (current is not null && SessionCombo.Items.Contains(current))
                SessionCombo.SelectedItem = current;
        }
        catch { }
    }

    private void OnAddAppClick(object sender, RoutedEventArgs e)
    {
        var exe = AppExeBox.Text.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(exe)) return;
        AddAppAt(exe);
        AppExeBox.Clear();
    }

    private void OnAddFromSessionClick(object sender, RoutedEventArgs e)
    {
        if (SessionCombo.SelectedItem is string exe)
            AddAppAt(exe);
    }

    private void AddAppAt(string exe)
    {
        var n = _rt.LayoutStore.Layout.Apps.Count;
        _rt.SetLayoutApp(exe, 0.15 + (n % 5) * 0.18, 0.78);
    }

    // ---- radius ----

    private void OnRadiusChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        RadiusText.Text = e.NewValue.ToString("F2");
        _radiusDebounce.Stop();
        _radiusDebounce.Start();
    }

    private void ApplyRadius()
    {
        var layout = _rt.LayoutStore.Layout;
        layout.Radius = Math.Round(RadiusSlider.Value, 2);
        _rt.ApplyLayout(layout);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        _rt.StateChanged -= OnStateChanged;
        base.OnClosed(e);
    }
}
