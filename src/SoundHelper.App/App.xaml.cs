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
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            LogLine($"Unhandled: {args.ExceptionObject}");
        DispatcherUnhandledException += (_, args) =>
        {
            LogLine($"Dispatcher: {args.Exception}");
            args.Handled = true;
        };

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
        try
        {
            _tray.IconSource = new System.Windows.Media.Imaging.BitmapImage(
                new Uri("pack://application:,,,/Assets/app.ico"));
        }
        catch (Exception ex)
        {
            LogLine($"托盘图标资源加载失败: {ex.Message}");
        }
        _tray.TrayLeftMouseUp += (_, _) => ShowFlyout();
        _tray.TrayRightMouseUp += (_, _) => { }; // context menu shown by lib
        _tray.TrayMouseDoubleClick += (_, _) => ShowFlyout();
        // created in code (not XAML) — the library only auto-creates the shell icon on
        // Loaded, which never fires without a visual tree, so force it here
        _tray.ForceCreate();
        try
        {
            _tray.ShowNotification("Windows 声音助手已启动",
                "左键托盘图标打开控制面板；图标若在隐藏区，请在任务栏设置中将其设为“显示在任务栏上”。");
        }
        catch { }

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
        catch (Exception ex) { LogLine($"更新托盘图标失败: {ex.Message}"); }
    }

    private static void LogLine(string message)
    {
        try
        {
            var path = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SoundHelper", "app.log");
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            System.IO.File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}\n");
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
