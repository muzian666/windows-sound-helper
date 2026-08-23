using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using SoundHelper.App.Services;
using SoundHelper.Core.Admin;
using SoundHelper.Core.Devices;
using SoundHelper.Core.Engine;

namespace SoundHelper.App.Views;

public sealed class AdminDeviceRow
{
    public required RenderDeviceInfo Info { get; init; }
    public string Name => Info.Name + (Info.IsDefault ? "（默认）" : "");
}

public partial class SettingsWindow : Window
{
    private readonly AppRuntime _rt;
    private bool _loading = true;

    public SettingsWindow(AppRuntime rt)
    {
        _rt = rt;
        InitializeComponent();
        Load();
        _loading = false;
        Closing += (_, _) => rt.SettingsStore.Save();
    }

    private void Load()
    {
        var s = _rt.SettingsStore.Settings;
        UserAutostartCheck.IsChecked = AdminService.GetUserAutostart();
        MachineAutostartCheck.IsChecked = AdminService.GetMachineAutostart();
        MachineAutostartCheck.IsEnabled = AdminService.IsElevated;
        TaskAutostartBtn.IsEnabled = AdminService.IsElevated;
        RemoveTaskBtn.IsEnabled = AdminService.HasElevatedAutostartTask();

        LatencyCombo.SelectedIndex = s.LatencyMs <= 30 ? 1 : 0;
        RouteModeCombo.SelectedIndex = s.RouteMode == "Copy" ? 1 : 0;

        ElevatedStatusText.Text = AdminService.IsElevated
            ? "当前以管理员身份运行 ✔（已启用管理员功能）"
            : "当前为普通用户权限（核心功能全部可用）";
        ElevateBtn.Visibility = AdminService.IsElevated ? Visibility.Collapsed : Visibility.Visible;

        AdminDeviceList.ItemsSource = _rt.Devices.ListRenderDevices(activeOnly: false)
            .Select(d => new AdminDeviceRow { Info = d }).ToList();

        if (s.MuteRedirectSupported is bool b)
            ProbeResultText.Text = b
                ? "上次检测：静音不影响采集，支持「移动」模式 ✅"
                : "上次检测：静音会导致采集静默，已建议使用「复制」模式 ❌";
    }

    private void OnUserAutostartChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || UserAutostartCheck.IsChecked is not bool v) return;
        AdminService.SetUserAutostart(v);
        _rt.SettingsStore.Settings.Autostart = v ? "User" : "None";
        _rt.SettingsStore.Save();
    }

    private void OnMachineAutostartChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || !AdminService.IsElevated || MachineAutostartCheck.IsChecked is not bool v) return;
        try
        {
            AdminService.SetMachineAutostart(v);
            _rt.SettingsStore.Settings.Autostart = v ? "Machine" : "User";
            _rt.SettingsStore.Save();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "设置失败: " + ex.Message, "声音助手", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnInstallTaskAutostart(object sender, RoutedEventArgs e)
    {
        try
        {
            var result = AdminService.InstallElevatedAutostartTask();
            _rt.SettingsStore.Settings.Autostart = "Task";
            _rt.SettingsStore.Save();
            RemoveTaskBtn.IsEnabled = AdminService.HasElevatedAutostartTask();
            MessageBox.Show(this, "计划任务已安装（登录时以最高权限静默启动）" + result, "声音助手");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "安装失败: " + ex.Message, "声音助手", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnRemoveTaskAutostart(object sender, RoutedEventArgs e)
    {
        try
        {
            AdminService.RemoveElevatedAutostartTask();
            RemoveTaskBtn.IsEnabled = AdminService.HasElevatedAutostartTask();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "移除失败: " + ex.Message, "声音助手", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnLatencyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LatencyCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tagStr) return;
        int ms = int.Parse(tagStr);
        _rt.SetLatency(ms, ms <= 30 ? "Pro Audio" : "Audio");
    }

    private void OnRouteModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || RouteModeCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string mode) return;
        _rt.SettingsStore.Settings.RouteMode = mode;
        _rt.SettingsStore.Save();
    }

    private async void OnProbeMute(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        button.IsEnabled = false;
        ProbeResultText.Text = "正在检测（约 9 秒，会短暂播放一个轻微的测试音）...";
        try
        {
            var exe = Process.GetCurrentProcess().MainModule?.FileName
                ?? throw new InvalidOperationException("无法定位 CLI");
            var cli = System.IO.Path.Combine(
                System.IO.Path.GetDirectoryName(exe)!, "soundhelper-cli.exe");
            if (!System.IO.File.Exists(cli))
            {
                // fall back to sibling publish output
                cli = System.IO.Path.Combine(AppContext.BaseDirectory, "soundhelper-cli.exe");
            }
            var tcs = new TaskCompletionSource<(bool? survives, string log)>();
            var log = new StringBuilder();
            var psi = new ProcessStartInfo(cli, "probe-mute")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            var p = Process.Start(psi)!;
            p.OutputDataReceived += (_, a) => { if (a.Data is not null) log.AppendLine(a.Data); };
            p.ErrorDataReceived += (_, a) => { if (a.Data is not null) log.AppendLine(a.Data); };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            await p.WaitForExitAsync();
            bool? survives = null;
            foreach (var line in log.ToString().Split('\n'))
            {
                if (line.Contains("支持 Move")) survives = true;
                else if (line.Contains("使用 Copy")) survives = false;
            }
            if (survives is bool ok)
            {
                _rt.SettingsStore.Settings.MuteRedirectSupported = ok;
                _rt.SettingsStore.Save();
                ProbeResultText.Text = (ok
                    ? "检测完成：该系统上静音不影响进程环回采集"
                    : "检测完成：该系统上静音会同时静默采集（路由使用复制式重渲染）") + "\n" + log;
            }
            else
            {
                ProbeResultText.Text = "检测未得出结论（CLI 未找到或失败）：\n" + log;
            }
        }
        catch (Exception ex)
        {
            ProbeResultText.Text = "检测失败: " + ex.Message;
        }
        finally { button.IsEnabled = true; }
    }

    private void OnEnableDevice(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: AdminDeviceRow row })
            RunProtected(() => AdminService.EnableDevice(row.Info));
    }

    private void OnDisableDevice(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: AdminDeviceRow row })
            RunProtected(() => AdminService.DisableDevice(row.Info));
    }

    private void RunProtected(Action action)
    {
        try { action(); }
        catch (Exception ex)
        {
            MessageBox.Show(this, "操作失败: " + ex.Message, "声音助手", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnRestartElevated(object sender, RoutedEventArgs e)
    {
        AdminService.RestartElevated("--minimized");
        Application.Current.Shutdown();
    }
}
