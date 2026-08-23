using System.Threading;
using System.Windows;
using System.Windows.Controls;
using H.NotifyIcon;
using SoundHelper.App.Services;
using SoundHelper.App.Views;

namespace SoundHelper.App;

public partial class App : Application
{
    private static Mutex? _singleInstance;
    private AppRuntime? _runtime;
    private TaskbarIcon? _tray;
    private TrayFlyout? _flyout;
    private SettingsWindow? _settings;

    public AppRuntime Runtime => _runtime ?? throw new InvalidOperationException("runtime not started");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _singleInstance = new Mutex(true, "SoundHelper_SingleInstance", out var isNew);
        if (!isNew)
        {
            MessageBox.Show("Windows 声音助手已在运行（请查看系统托盘）。", "声音助手",
                MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        _runtime = new AppRuntime();
        _runtime.Start();

        var menu = new ContextMenu();
        var openItem = new MenuItem { Header = "打开面板(_O)" };
        openItem.Click += (_, _) => ShowFlyout();
        var layoutItem = new MenuItem { Header = "空间布局(_L)" };
        layoutItem.Click += (_, _) => ShowLayout();
        var settingsItem = new MenuItem { Header = "设置(_S)" };
        settingsItem.Click += (_, _) => ShowSettings();
        var exitItem = new MenuItem { Header = "退出(_X)" };
        exitItem.Click += (_, _) => ExitApp();
        menu.Items.Add(openItem);
        menu.Items.Add(layoutItem);
        menu.Items.Add(settingsItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(exitItem);

        _tray = new TaskbarIcon
        {
            ToolTipText = "Windows 声音助手",
            ContextMenu = menu,
        };
        try { _tray.IconSource = new System.Windows.Media.Imaging.BitmapImage(
            new Uri("pack://application:,,,/Assets/app.ico")); } catch { }
        _tray.TrayLeftMouseUp += (_, _) => ShowFlyout();
        _tray.TrayRightMouseUp += (_, _) => { }; // context menu shown by lib
        _tray.TrayMouseDoubleClick += (_, _) => ShowFlyout();

        _runtime.StateChanged += () => Dispatcher.BeginInvoke(UpdateTrayIcon);
        UpdateTrayIcon();

        if (!e.Args.Contains("--minimized", StringComparer.OrdinalIgnoreCase) &&
            !_runtime.SettingsStore.Settings.StartMinimized)
            ShowSettings();
    }

    private void UpdateTrayIcon()
    {
        if (_tray is null) return;
        try
        {
            var active = _runtime!.Mirror.Running;
            _tray.IconSource = new System.Windows.Media.Imaging.BitmapImage(
                new Uri(active ? "pack://application:,,,/Assets/app-mirror.ico" : "pack://application:,,,/Assets/app.ico"));
        }
        catch { }
    }

    public void ShowFlyout()
    {
        if (_flyout is null || !_flyout.IsLoaded)
            _flyout = new TrayFlyout(Runtime);
        _flyout.ShowAtTray();
    }

    public void ShowSettings()
    {
        if (_settings is null || !_settings.IsLoaded)
        {
            _settings = new SettingsWindow(Runtime);
            _settings.Closed += (_, _) => _settings = null;
        }
        _settings.Show();
        _settings.Activate();
    }

    private LayoutWindow? _layout;

    public void ShowLayout()
    {
        if (_layout is null || !_layout.IsLoaded)
        {
            _layout = new LayoutWindow(Runtime);
            _layout.Closed += (_, _) => _layout = null;
        }
        _layout.Show();
        _layout.Activate();
    }

    private void ExitApp()
    {
        _runtime?.Dispose();
        _tray?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _runtime?.Dispose();
        _tray?.Dispose();
        _singleInstance?.ReleaseMutex();
        base.OnExit(e);
    }
}
