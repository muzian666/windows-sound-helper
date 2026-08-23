using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using SoundHelper.App.Services;
using SoundHelper.App.Utils;
using SoundHelper.App.ViewModels;

namespace SoundHelper.App.Views;

public partial class TrayFlyout : Window
{
    private readonly AppRuntime _rt;
    private readonly DispatcherTimer _timer;
    private readonly ObservableCollection<DeviceRowVM> _deviceRows = new();
    private readonly ObservableCollection<SessionRowVM> _sessionRows = new();
    private bool _updatingMaster;
    private bool _masterDragging;
    private SessionRowVM? _draggingSession;
    private SessionRowVM? _comboOpenSession;

    public TrayFlyout(AppRuntime rt)
    {
        _rt = rt;
        InitializeComponent();
        DevicesList.ItemsSource = _deviceRows;
        SessionsList.ItemsSource = _sessionRows;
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

    private void OnDeactivated(object? sender, EventArgs e)
    {
        _timer.Stop();
        Close();
    }

    // ---- refresh: diff-based, rows are stable so UI interactions never get interrupted ----

    private void Refresh()
    {
        if (!IsLoaded) return;

        // master volume (skip sync while the user is dragging it)
        if (!_masterDragging)
        {
            _updatingMaster = true;
            var (vol, muted, name) = _rt.GetMasterState();
            MasterSlider.Value = Math.Round(vol * 100);
            MasterVolumeText.Text = muted ? "静音" : ((int)Math.Round(vol * 100)).ToString();
            MasterMuteBtn.Content = muted ? "🔇" : "🔊";
            DefaultDeviceText.Text = name ?? "（未检测到输出设备）";
            _updatingMaster = false;
        }

        // devices: update in place, add/remove by id
        var devices = _rt.Devices.ListRenderDevices();
        var defaultId = devices.FirstOrDefault(d => d.IsDefault)?.Id ?? _rt.Devices.GetDefaultDeviceId();
        var byId = devices.ToDictionary(d => d.Id, d => d, StringComparer.OrdinalIgnoreCase);
        for (int i = _deviceRows.Count - 1; i >= 0; i--)
            if (!byId.ContainsKey(_deviceRows[i].Id))
                _deviceRows.RemoveAt(i);
        foreach (var d in devices)
        {
            var row = _deviceRows.FirstOrDefault(r => r.Id.Equals(d.Id, StringComparison.OrdinalIgnoreCase));
            if (row is null)
            {
                row = new DeviceRowVM { Id = d.Id };
                var deviceRow = row;
                _deviceRows.Add(deviceRow);
            }
            row.Update(d.Name, d.AdapterName, d.Id == defaultId, _rt.IsMirrorTarget(d.Id));
        }

        // sessions: group by pid, update in place
        var sessions = _rt.RefreshSessions().GroupBy(s => s.Pid).Select(g => g.First()).ToList();
        var routeNames = new List<string> { "默认设备" };
        var routeIds = new List<string> { "" };
        foreach (var d in devices)
        {
            routeNames.Add("→ " + d.Name);
            routeIds.Add(d.Id);
        }

        var byPid = sessions.ToDictionary(s => s.Pid);
        for (int i = _sessionRows.Count - 1; i >= 0; i--)
            if (!byPid.ContainsKey(_sessionRows[i].Pid))
                _sessionRows.RemoveAt(i);

        foreach (var s in sessions)
        {
            var row = _sessionRows.FirstOrDefault(r => r.Pid == s.Pid);
            if (row is null)
            {
                var snap = s;
                row = new SessionRowVM
                {
                    Key = s.Key,
                    DeviceId = s.DeviceId,
                    Pid = s.Pid,
                    ExeName = s.ExeName,
                    ExePath = s.ExePath,
                    Icon = IconHelper.GetIcon(s.ExePath),
                    VolumeChanged = v => _rt.SetSessionVolume(snap, v),
                    RouteChanged = choice =>
                    {
                        if (choice <= 0) _rt.SetRoute(snap, null);
                        else _rt.SetRoute(snap, routeIds[choice]);
                    },
                };
                _sessionRows.Add(row);
            }

            var routeTarget = _rt.RouteTargetFor(s);
            int idx = 0;
            if (routeTarget is not null)
            {
                var found = routeIds.FindIndex(id => id.Equals(routeTarget, StringComparison.OrdinalIgnoreCase));
                if (found > 0) idx = found;
            }
            row.SyncState(
                s.Pid == 0 ? "系统声音" : s.DisplayName,
                s.Muted, s.Volume, idx, routeNames, routeIds,
                skipVolume: ReferenceEquals(row, _draggingSession),
                skipRouteIndex: ReferenceEquals(row, _comboOpenSession));
        }

        EmptySessionsText.Visibility = _sessionRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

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

    private void OnMasterDragStarted(object sender, DragStartedEventArgs e) => _masterDragging = true;

    private void OnMasterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        _masterDragging = false;
        // persist as a rule? master volume is device-level, not per-app — nothing to save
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
            _rt.SetDefaultDevice(row.Id);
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
            var session = _rt.RefreshSessions().FirstOrDefault(s => s.Key == row.Key);
            if (session is not null) _rt.SetSessionMute(session, !row.Muted);
            row.SyncState(row.DisplayName, !row.Muted, row.VolumePercent / 100f,
                row.RouteChoiceIndex, row.RouteChoices, row.DeviceChoicesIds, true, true);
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
            _rt.SaveVolumeRule(row.ExeName, row.VolumePercent / 100f, null);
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
