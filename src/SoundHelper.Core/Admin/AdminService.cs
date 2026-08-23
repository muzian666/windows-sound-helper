using System.Diagnostics;
using System.Security.Principal;
using Microsoft.Win32;
using SoundHelper.Core.Devices;

namespace SoundHelper.Core.Admin;

/// <summary>
/// Admin-mode capabilities. Everything core (mirroring, per-app volume, routing,
/// per-user autostart) works unelevated; these extras require elevation.
/// </summary>
public static class AdminService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "SoundHelper";
    private const string TaskName = "SoundHelper Autostart";

    public static bool IsElevated
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    public static void RestartElevated(string? args = null)
    {
        var exe = Environment.ProcessPath;
        if (exe is null) return;
        var psi = new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" };
        if (!string.IsNullOrEmpty(args)) psi.Arguments = args;
        Process.Start(psi);
    }

    // ---- Autostart: HKCU (unelevated) / HKLM (elevated) ----

    public static void SetUserAutostart(bool enable)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
        if (enable) key.SetValue(ValueName, $"\"{Environment.ProcessPath}\"");
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    public static bool GetUserAutostart()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
        return key?.GetValue(ValueName) is not null;
    }

    /// <summary>Requires elevation.</summary>
    public static void SetMachineAutostart(bool enable)
    {
        using var key = Registry.LocalMachine.CreateSubKey(RunKeyPath);
        if (enable) key.SetValue(ValueName, $"\"{Environment.ProcessPath}\"");
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    public static bool GetMachineAutostart()
    {
        using var key = Registry.LocalMachine.OpenSubKey(RunKeyPath);
        return key?.GetValue(ValueName) is not null;
    }

    // ---- Autostart without UAC prompt: scheduled task at logon, highest privileges ----

    /// <summary>Requires elevation once at install time.</summary>
    public static string InstallElevatedAutostartTask()
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("no exe");
        return RunElevated($"schtasks /Create /F /TN \"{TaskName}\" /TR \"'{exe}' --minimized\" /SC ONLOGON /RL HIGHEST");
    }

    public static string RemoveElevatedAutostartTask()
    {
        return RunElevated($"schtasks /Delete /F /TN \"{TaskName}\"");
    }

    public static bool HasElevatedAutostartTask()
    {
        var output = RunCaptured($"schtasks /Query /TN \"{TaskName}\"", out var exit);
        return exit == 0;
    }

    // ---- Device enable/disable via pnputil (documented, requires elevation) ----

    /// <summary>MMDevice ids look like "{0.0.0.00000000}.{guid}"; the audio endpoint
    /// PnP device is SWD\MMDevicesAPI\{guid}.</summary>
    public static string? EndpointIdToInstance(RenderDeviceInfo device)
    {
        var idx = device.Id.LastIndexOf('.');
        if (idx < 0) return null;
        return "SWD\\MMDevicesAPI\\" + device.Id[(idx + 1)..];
    }

    public static string DisableDevice(RenderDeviceInfo device)
    {
        var instance = EndpointIdToInstance(device) ?? throw new ArgumentException("bad endpoint id");
        return RunElevated($"pnputil /disable-device \"{instance}\"");
    }

    public static string EnableDevice(RenderDeviceInfo device)
    {
        var instance = EndpointIdToInstance(device) ?? throw new ArgumentException("bad endpoint id");
        return RunElevated($"pnputil /enable-device \"{instance}\"");
    }

    private static string RunElevated(string args)
    {
        var psi = new ProcessStartInfo("cmd.exe")
        {
            Arguments = $"/c {args}",
            UseShellExecute = true,
            Verb = "runas",
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("failed to start elevated process");
        p.WaitForExit(30000);
        return $"exit={p.ExitCode}";
    }

    private static string RunCaptured(string args, out int exitCode)
    {
        var psi = new ProcessStartInfo("cmd.exe", $"/c {args}")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit(5000);
        exitCode = p.ExitCode;
        return output;
    }
}
