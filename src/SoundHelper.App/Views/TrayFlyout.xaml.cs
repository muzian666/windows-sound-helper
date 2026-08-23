using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using SoundHelper.App.Services;
using SoundHelper.App.Utils;
using SoundHelper.App.ViewModels;
using SoundHelper.Core.Devices;
using SoundHelper.Core.Sessions;

namespace SoundHelper.App.Views;

public partial class TrayFlyout : Window
{
    private readonly AppRuntime _rt;

    // heavy session/device polling happens on a background thread; only the cheap
    // row updates run on the UI thread (COM enumeration on the UI thread caused jank).
    // NB: the polling thread must not touch any WPF dependency property (e.g. IsLoaded)
    // — that throws cross-thread and kills the process — hence the plain bool gate.
    private volatile bool _open;
    private readonly System.Threading.Timer _pollTimer;
    private readonly DispatcherTimer _volFlushTimer;
    private readonly Dictionary<SessionRowVM, float> _pendingVolume = new();
    private float? _pendingMasterVolume;

    private readonly ObservableCollection<DeviceRowVM> _deviceRows = new();
    private readonly ObservableCollection<SessionRowVM> _sessionRows = new();
    private bool _masterDragging;
    private SessionRowVM? _draggingSession;
    private SessionRowVM? _comboOpenSession;
    private SessionRowVM? _editingSession;

    // mute clicks must not be visually reverted by an in-flight poll snapshot that
    // was read BEFORE the click: stamp every poll and click with a monotonic clock,
    // snapshots older than a click cannot overwrite that row's mute state
    private long _opClock;
    private readonly Dictionary<SessionRowVM, long> _muteClickSeq = new();
    private long _masterMuteClickSeq;

    public TrayFlyout(AppRuntime rt)
    {
        _rt = rt;
        InitializeComponent();
        DevicesList.ItemsSource = _deviceRows;
        SessionsList.ItemsSource = _sessionRows;

        _volFlushTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(80) };
        _volFlushTimer.Tick += (_, _) => FlushVolumes();

        _pollTimer = new System.Threading.Timer(_ => Poll(), null, Timeout.Infinite, 600);
        _rt.StateChanged += OnStateChanged;
    }

    private void OnStateChanged() => TriggerPoll();

    private bool _pollTimerDisposed;

    private void TriggerPoll()
    {
        if (_pollTimerDisposed) return;
        try { _pollTimer.Change(_open ? 0 : Timeout.Infinite, 600); }
        catch (ObjectDisposedException) { }
    }

    private sealed record PollState(
        long Seq,
        IReadOnlyList<SessionSnapshot> Sessions,
        IReadOnlyList<RenderDeviceInfo> Devices,
        string? DefaultDeviceId,
        float MasterVolume,
        bool MasterMuted,
        string? MasterDeviceName);

    private void Poll()
    {
        if (!_open) return;
        try
        {
            var seq = Interlocked.Increment(ref _opClock);
            var sessions = _rt.RefreshSessions();
            var devices = _rt.Devices.ListRenderDevices();
            var defaultId = devices.FirstOrDefault(d => d.IsDefault)?.Id ?? _rt.Devices.GetDefaultDeviceId();
            var (vol, muted, name) = _rt.GetMasterState();
            var state = new PollState(seq, sessions, devices, defaultId, vol, muted, name);
            Dispatcher.BeginInvoke(() =>
            {
                if (IsLoaded) ApplyState(state);
            });
        }
        catch { }
    }

    public void ShowAtTray()
    {
        _open = true;
        var area = SystemParameters.WorkArea;
        Left = area.Right - Width - 12;
        Top = area.Bottom - Height - 12;
        Show();
        Activate();
        TriggerPoll();
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        _open = false;
        FlushVolumes();
        _pollTimer.Change(Timeout.Infinite, Timeout.Infinite);
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _open = false;
        _pollTimerDisposed = true;
        _pollTimer.Dispose();
        _rt.StateChanged -= OnStateChanged;
        base.OnClosed(e);
    }

    // ---- state application: diff-based, rows are stable so UI interactions never get interrupted ----

    private void ApplyState(PollState st)
    {
        if (!IsLoaded) return;

        if (!_masterDragging && _pendingMasterVolume is null && !MasterVolumeBox.IsKeyboardFocusWithin
            && _masterMuteClickSeq < st.Seq)
        {
            MasterSlider.Value = Math.Round(st.MasterVolume * 100);
            MasterVolumeBox.Text = ((int)Math.Round(st.MasterVolume * 100)).ToString();
            MasterMuteBtn.Content = st.MasterMuted ? "🔇" : "🔊";
            DefaultDeviceText.Text = st.MasterDeviceName ?? "（未检测到输出设备）";
        }

        var byId = st.Devices.ToDictionary(d => d.Id, d => d, StringComparer.OrdinalIgnoreCase);
        for (int i = _deviceRows.Count - 1; i >= 0; i--)
            if (!byId.ContainsKey(_deviceRows[i].Id))
                _deviceRows.RemoveAt(i);
        foreach (var d in st.Devices)
        {
            var row = _deviceRows.FirstOrDefault(r => r.Id.Equals(d.Id, StringComparison.OrdinalIgnoreCase));
            if (row is null)
            {
                row = new DeviceRowVM { Id = d.Id };
                _deviceRows.Add(row);
            }
            row.Update(d.Name, d.AdapterName, d.Id == st.DefaultDeviceId, _rt.IsMirrorTarget(d.Id));
        }

        var byPid = st.Sessions.GroupBy(s => s.Pid).ToDictionary(g => g.Key, g => g.First());
        for (int i = _sessionRows.Count - 1; i >= 0; i--)
            if (!byPid.ContainsKey(_sessionRows[i].Pid))
                _sessionRows.Remove(_sessionRows[i]);

        var routeNames = new List<string> { "默认设备" };
        var routeIds = new List<string> { "" };
        foreach (var d in st.Devices)
        {
            routeNames.Add("→ " + d.Name);
            routeIds.Add(d.Id);
        }

        foreach (var s in byPid.Values)
        {
            var row = _sessionRows.FirstOrDefault(r => r.Pid == s.Pid);
            if (row is null)
            {
                var snap = s;
                SessionRowVM? r = null;
                r = new SessionRowVM
                {
                    Key = s.Key,
                    DeviceId = s.DeviceId,
                    Pid = s.Pid,
                    ExeName = s.ExeName,
                    ExePath = s.ExePath,
                    Icon = IconHelper.GetIcon(s.ExePath),
                    VolumeChanged = v => QueueVolume(r!, v),
                    RouteChanged = choice =>
                    {
                        if (choice <= 0) _rt.SetRoute(snap, null);
                        else _rt.SetRoute(snap, routeIds[choice]);
                    },
                };
                row = r;
                _sessionRows.Add(row);
            }

            var routeTarget = _rt.RouteTargetFor(s);
            int idx = 0;
            if (routeTarget is not null)
            {
                var found = routeIds.FindIndex(id => id.Equals(routeTarget, StringComparison.OrdinalIgnoreCase));
                if (found > 0) idx = found;
            }
            var muteStale = _muteClickSeq.TryGetValue(row, out var clickSeq) && clickSeq >= st.Seq;
            if (!muteStale) _muteClickSeq.Remove(row);
            row.SyncState(
                s.Pid == 0 ? "系统声音" : s.DisplayName,
                muteStale ? row.Muted : s.Muted, // stale snapshot must not revert a fresh click
                s.Volume, idx, routeNames, routeIds,
                skipVolume: ReferenceEquals(row, _draggingSession)
                            || ReferenceEquals(row, _editingSession)
                            || _pendingVolume.ContainsKey(row),
                skipRouteIndex: ReferenceEquals(row, _comboOpenSession));
        }

        EmptySessionsText.Visibility = _sessionRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var mirrorStats = _rt.Mirror.GetStats();
        EngineStatusText.Text = mirrorStats.Count > 0
            ? $"多输出镜像运行中 → {mirrorStats.Count} 个附加设备"
            : "多输出镜像未启用（在设备列表勾选“镜像”）";
    }

    // ---- volume writes: throttled batches instead of one COM round-trip per pixel ----

    private void QueueVolume(SessionRowVM row, float value)
    {
        _pendingVolume[row] = value;
        if (!_volFlushTimer.IsEnabled) _volFlushTimer.Start();
    }

    private void FlushVolumes()
    {
        _volFlushTimer.Stop();
        if (_pendingMasterVolume is float master)
        {
            _pendingMasterVolume = null;
            _rt.SetMasterVolume(master);
        }
        foreach (var (row, value) in _pendingVolume.ToList())
        {
            _pendingVolume.Remove(row);
            // row carries its DeviceId — no full device/session sweep needed
            _rt.Sessions.SetVolume(row.DeviceId, row.Pid, value);
        }
    }

    // ---- master volume ----

    private void OnMasterSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        _pendingMasterVolume = (float)(e.NewValue / 100.0);
        if (!_volFlushTimer.IsEnabled) _volFlushTimer.Start();
        MasterVolumeBox.Text = ((int)e.NewValue).ToString();
    }

    // ---- editable volume number boxes ----

    private void OnMasterBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitMasterBox();
            MasterVolumeBox.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
        }
        else if (e.Key == Key.Escape)
        {
            MasterVolumeBox.Text = ((int)MasterSlider.Value).ToString();
            MasterVolumeBox.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
        }
    }

    private void OnMasterBoxLostFocus(object sender, RoutedEventArgs e) => CommitMasterBox();

    private void CommitMasterBox()
    {
        if (int.TryParse(MasterVolumeBox.Text.Trim(), out var v))
        {
            v = Math.Clamp(v, 0, 100);
            MasterVolumeBox.Text = v.ToString();
            if (Math.Abs(v - MasterSlider.Value) > 0.5)
            {
                MasterSlider.Value = v; // triggers queue + text
            }
        }
        else
        {
            MasterVolumeBox.Text = ((int)MasterSlider.Value).ToString();
        }
    }

    private void OnVolumeBoxFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SessionRowVM row }) _editingSession = row;
    }

    private void OnVolumeBoxBlur(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SessionRowVM row } && ReferenceEquals(_editingSession, row))
            _editingSession = null;
    }

    private void OnVolumeBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box) return;
        if (e.Key == Key.Enter)
        {
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            box.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
        }
        else if (e.Key == Key.Escape)
        {
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
            box.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
        }
    }

    private void OnMasterDragStarted(object sender, DragStartedEventArgs e) => _masterDragging = true;

    private void OnMasterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        _masterDragging = false;
        FlushVolumes();
    }

    private void OnMasterMuteClick(object sender, RoutedEventArgs e)
    {
        var (_, muted, _) = _rt.GetMasterState();
        _masterMuteClickSeq = Interlocked.Increment(ref _opClock);
        _rt.SetMasterMute(!muted);
        MasterMuteBtn.Content = !muted ? "🔇" : "🔊";
        TriggerPoll();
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
            _muteClickSeq[row] = Interlocked.Increment(ref _opClock);
            _rt.Sessions.SetMute(row.DeviceId, row.Pid, !row.Muted);
            row.SyncState(row.DisplayName, !row.Muted, row.VolumePercent / 100f,
                row.RouteChoiceIndex, row.RouteChoices, row.DeviceChoicesIds, true, true);
            TriggerPoll(); // refresh authoritative state right away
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
            FlushVolumes();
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
