using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using SoundHelper.App.Services;
using SoundHelper.App.Utils;
using SoundHelper.App.ViewModels;
using SoundHelper.Core.Sessions;

namespace SoundHelper.App.Views;

public partial class TrayFlyout : Window
{
    private readonly AppRuntime _rt;
    private readonly DispatcherTimer _timer;
    private bool _updatingMaster;
    private bool _suspendRefresh;
    private SessionRowVM? _draggingSession;
    private SessionRowVM? _comboOpenSession;

    public TrayFlyout(AppRuntime rt)
    {
        _rt = rt;
        InitializeComponent();
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(600) };
        _timer.Tick += (_, _) => Refresh();
        Refresh();
        _rt.StateChanged += OnStateChanged;
    }

    private void OnStateChanged() => Dispatcher.BeginInvoke(Refresh);

    public void ShowAtTray()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - Width - 12;
        Top = area.Bottom - Height - 12;
        Show();
        Activate();
        _timer.Start();
    }

    private void OnLoaded(object sender, RoutedEventArgs e) { }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        _timer.Stop();
        Close();
    }

    // ---- refresh ----

    private void Refresh()
    {
        if (_suspendRefresh || _draggingSession is not null || _comboOpenSession is not null || !IsLoaded) return;

        _updatingMaster = true;
        var (vol, muted, name) = _rt.GetMasterState();
        MasterSlider.Value = Math.Round(vol * 100);
        MasterVolumeText.Text = muted ? "静音" : ((int)Math.Round(vol * 100)).ToString();
        MasterMuteBtn.Content = muted ? "🔇" : "🔊";
        DefaultDeviceText.Text = name ?? "（未检测到输出设备）";
        _updatingMaster = false;

        var devices = _rt.Devices.ListRenderDevices();
        var defaultId = devices.FirstOrDefault(d => d.IsDefault)?.Id ?? _rt.Devices.GetDefaultDeviceId();

        DevicesList.ItemsSource = devices.Select(d => new DeviceRowVM
        {
            Id = d.Id,
            Name = d.Name,
            AdapterName = string.IsNullOrEmpty(d.AdapterName) ? "" : $" · {d.AdapterName}",
            IsDefault = d.Id == defaultId,
            IsMirrorTarget = _rt.IsMirrorTarget(d.Id),
        }).ToList();

        var sessions = _rt.RefreshSessions();
        var routeNames = new List<string> { "默认设备" };
        var routeIds = new List<string> { "" };
        foreach (var d in devices)
        {
            routeNames.Add("→ " + d.Name);
            routeIds.Add(d.Id);
        }

        var rows = new List<SessionRowVM>();
        foreach (var s in sessions.GroupBy(x => x.Pid).Select(g => g.First()))
        {
            var routeTarget = _rt.RouteTargetFor(s);
            int idx = 0;
            if (routeTarget is not null)
            {
                var found = routeIds.FindIndex(id => id.Equals(routeTarget, StringComparison.OrdinalIgnoreCase));
                if (found > 0) idx = found;
            }
            var snap = s;
            rows.Add(SessionRowVM.Create(
                s.Key, s.DeviceId, s.Pid, s.ExeName, s.ExePath,
                s.Pid == 0 ? "系统声音" : s.DisplayName,
                IconHelper.GetIcon(s.ExePath),
                s.Muted, s.Volume,
                routeNames, routeIds, idx,
                v => _rt.SetSessionVolume(snap, v),
                choice =>
                {
                    if (choice <= 0) _rt.SetRoute(snap, null);
                    else _rt.SetRoute(snap, routeIds[choice]);
                }));
        }
        _suspendRefresh = true;
        SessionsList.ItemsSource = rows;
        EmptySessionsText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _suspendRefresh = false;

        var mirrorStats = _rt.Mirror.GetStats();
        EngineStatusText.Text = mirrorStats.Count > 0
            ? $"多输出镜像运行中 → {mirrorStats.Count} 个附加设备"
            : "多输出镜像未启用（在设备列表勾选“镜像”）";
    }

    // ---- master volume ----

    private void OnMasterSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingMaster) return;
        _rt.SetMasterVolume((float)(e.NewValue / 100.0));
        MasterVolumeText.Text = ((int)e.NewValue).ToString();
    }

    private void OnMasterMuteClick(object sender, RoutedEventArgs e)
    {
        var (_, muted, _) = _rt.GetMasterState();
        _rt.SetMasterMute(!muted);
        Refresh();
    }

    // ---- devices ----

    private void OnDeviceRowClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DeviceRowVM row })
        {
            _rt.SetDefaultDevice(row.Id);
            _suspendRefresh = true;
            _timer.Interval = TimeSpan.FromMilliseconds(600); // let default change settle
            _suspendRefresh = false;
        }
    }

    private void OnMirrorChecked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DeviceRowVM row }) _rt.SetMirror(row.Id, true);
    }

    private void OnMirrorUnchecked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DeviceRowVM row }) _rt.SetMirror(row.Id, false);
    }

    // ---- sessions ----

    private void OnSessionMuteClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SessionRowVM row })
        {
            _rt.SetSessionMute(row.Key, !row.Muted);
            Refresh();
        }
    }

    private void OnSessionDragStarted(object sender, DragStartedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SessionRowVM row }) _draggingSession = row;
    }

    private void OnSessionDragCompleted(object sender, DragCompletedEventArgs e)
    {
        var row = _draggingSession;
        _draggingSession = null;
        if (row is not null)
        {
            // persist as a rule so it survives app restarts
            _rt.SaveVolumeRule(row.ExeName, row.VolumePercent / 100f, null);
        }
    }

    private void OnRouteComboOpened(object sender, EventArgs e)
    {
        if (sender is FrameworkElement { Tag: SessionRowVM row }) _comboOpenSession = row;
    }

    private void OnRouteComboClosed(object sender, EventArgs e)
    {
        _comboOpenSession = null;
    }

    private void OnRouteComboChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suspendRefresh) return;
        if (sender is FrameworkElement { Tag: SessionRowVM row })
            row.RouteChanged?.Invoke(row.RouteChoiceIndex);
    }

    // ---- footer ----

    private void OnOpenSettings(object sender, RoutedEventArgs e)
    {
        ((App)Application.Current).ShowSettings();
        Close();
    }

    private void OnOpenLayout(object sender, RoutedEventArgs e)
    {
        ((App)Application.Current).ShowLayout();
        Close();
    }

    private void OnExit(object sender, RoutedEventArgs e)
    {
        Close();
        Application.Current.Shutdown();
    }
}

file static class SessionBridge
{
    public static void SetSessionMute(this AppRuntime rt, string key, bool mute)
    {
        var session = rt.RefreshSessions().FirstOrDefault(s => s.Key == key);
        if (session is not null) rt.SetSessionMute(session, mute);
    }
}
