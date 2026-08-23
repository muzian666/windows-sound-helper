using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using SoundHelper.Core.Admin;
using SoundHelper.Core.Devices;
using SoundHelper.Core.Engine;
using SoundHelper.Core.Sessions;

namespace SoundHelper.Cli;

internal static class Program
{
    private static int Main(string[] args)
    {
        try { Console.OutputEncoding = Encoding.UTF8; } catch { }
        if (args.Length == 0) { Usage(); return 1; }
        try
        {
            return args[0].ToLowerInvariant() switch
            {
                "devices" => CmdDevices(),
                "sessions" => CmdSessions(),
                "set-default" => CmdSetDefault(args),
                "volume" => CmdVolume(args),
                "mute" => CmdMute(args),
                "mirror" => CmdMirror(args),
                "route" => CmdRoute(args),
                "probe-mute" => CmdProbeMute(args),
                "route-policy" => CmdRoutePolicy(args),
                "spatial" => CmdSpatial(args),
                "probe-slots" => CmdProbeSlots(args),
                "elevated" => CmdElevated(),
                _ => UsageReturn(),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"错误: {ex.Message}");
            return 2;
        }
    }

    private static int UsageReturn() { Usage(); return 1; }
    private static void Usage()
    {
        Console.WriteLine("""
            soundhelper - Windows 声音助手命令行工具

            用法:
              devices                                  列出输出设备及默认设备
              sessions                                 列出音频会话（应用音量）
              set-default <deviceIndex|deviceId>       设置默认输出设备
              volume --pid <N> --value 0.5             设置某应用音量
              mute --pid <N> --on|--off                静音/取消静音某应用
              mirror --to <id> [--to <id2>] [--seconds 10]
                                                       多输出镜像测试
              route --pid <N> --to <id> [--mode Move|Copy] [--seconds 10]
                                                       应用输出路由测试
              probe-mute [--seconds 9]                 实验静音对进程环回采集的影响
              elevated                                 显示当前是否管理员
            """);
    }

    private static string ArgValue(string[] args, string name)
    {
        for (int i = 1; i < args.Length - 1; i++)
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        throw new ArgumentException($"缺少参数 {name}");
    }

    private static int CmdDevices()
    {
        using var devices = new DeviceService();
        var list = devices.ListRenderDevices(activeOnly: false);
        Console.WriteLine($"输出设备 ({list.Count}):");
        for (int i = 0; i < list.Count; i++)
        {
            var d = list[i];
            var def = d.IsDefault ? " [默认]" : "";
            Console.WriteLine($"  [{i}] {d.Name}{def}  (适配器: {d.AdapterName})");
            Console.WriteLine($"      id={d.Id}");
        }
        return 0;
    }

    private static int CmdSessions()
    {
        using var sessions = new SessionService();
        foreach (var s in sessions.GetSessions())
        {
            Console.WriteLine($"  pid={s.Pid,-6} {s.ExeName,-20} vol={s.Volume:P0} mute={s.Muted}  device=..{s.DeviceId[^12..]}");
        }
        return 0;
    }

    private static int CmdSetDefault(string[] args)
    {
        if (args.Length < 2) { Console.Error.WriteLine("用法: set-default <deviceIndex|deviceId>"); return 1; }
        using var devices = new DeviceService();
        string id = ResolveDevice(devices, args[1]);
        devices.SetDefaultDevice(id);
        Console.WriteLine("已切换默认设备。");
        return 0;
    }

    private static string ResolveDevice(DeviceService devices, string token)
    {
        if (int.TryParse(token, out var idx))
        {
            var list = devices.ListRenderDevices();
            if (idx >= 0 && idx < list.Count) return list[idx].Id;
            throw new ArgumentException("设备序号无效");
        }
        return token;
    }

    private static int CmdVolume(string[] args)
    {
        var pid = int.Parse(ArgValue(args, "--pid"));
        var value = float.Parse(ArgValue(args, "--value"));
        using var sessions = new SessionService();
        var dev = sessions.FindDeviceForPid(pid) ?? throw new InvalidOperationException($"pid {pid} 没有活动会话");
        if (!sessions.SetVolume(dev, pid, value)) throw new InvalidOperationException("设置失败");
        Console.WriteLine($"pid {pid} 音量 => {value:P0}");
        return 0;
    }

    private static int CmdMute(string[] args)
    {
        var pid = int.Parse(ArgValue(args, "--pid"));
        bool on = args.Contains("--on", StringComparer.OrdinalIgnoreCase);
        bool off = args.Contains("--off", StringComparer.OrdinalIgnoreCase);
        if (on == off) throw new ArgumentException("需要恰好一个 --on 或 --off");
        using var sessions = new SessionService();
        var dev = sessions.FindDeviceForPid(pid) ?? throw new InvalidOperationException($"pid {pid} 没有活动会话");
        if (!sessions.SetMute(dev, pid, on)) throw new InvalidOperationException("设置失败");
        Console.WriteLine($"pid {pid} mute => {on}");
        return 0;
    }

    private static int CmdMirror(string[] args)
    {
        var targets = new List<string>();
        for (int i = 1; i < args.Length - 1; i++)
            if (args[i].Equals("--to", StringComparison.OrdinalIgnoreCase)) targets.Add(args[i + 1]);
        int seconds = args.Contains("--seconds") ? int.Parse(ArgValue(args, "--seconds")) : 10;
        int latency = args.Contains("--latency") ? int.Parse(ArgValue(args, "--latency")) : 60;
        if (targets.Count == 0) { Console.Error.WriteLine("至少一个 --to <设备id>"); return 1; }

        using var devices = new DeviceService();
        targets = targets.Select(t => ResolveDevice(devices, t)).ToList();
        using var mirror = new MirrorEngine(devices) { LatencyMs = latency };
        mirror.Error += e => Console.WriteLine("  [错误] " + e);
        mirror.SetTargets(targets);
        mirror.Start();
        Console.WriteLine($"镜像已启动 (源: {devices.GetDefaultDeviceName()}), 运行 {seconds}s ... 期间请播放任意音频");
        for (int t = 0; t < seconds; t++)
        {
            Thread.Sleep(1000);
            var stats = mirror.GetStats();
            Console.Write($"  [{t + 1,2}s] 采集字节={mirror.Running}");
            foreach (var s in stats)
                Console.Write($" | 目标 ..{s.DeviceId[^12..]}: 写入{s.FramesWritten}帧 欠载{s.Underruns} 丢弃{s.DroppedBytes}B 缓冲{s.BufferedMs}ms");
            Console.WriteLine();
        }
        mirror.Stop();
        return 0;
    }

    private static int CmdRoute(string[] args)
    {
        var pid = int.Parse(ArgValue(args, "--pid"));
        var target = ArgValue(args, "--to");
        var mode = args.Contains("--mode") ? ArgValue(args, "--mode") : "Move";
        int seconds = args.Contains("--seconds") ? int.Parse(ArgValue(args, "--seconds")) : 10;
        using var devices = new DeviceService();
        target = ResolveDevice(devices, target);

        using var sessions = new SessionService();
        using var engine = new RouteEngine(sessions);
        engine.Error += e => Console.WriteLine("  [错误] " + e);
        var session = sessions.GetSessions().FirstOrDefault(s => s.Pid == pid)
            ?? throw new InvalidOperationException($"pid {pid} 没有活动会话");
        engine.Route(pid, session.ExeName, target, mode);
        Console.WriteLine($"已路由 pid {pid} ({session.ExeName}) -> ..{target[^12..]} 模式={mode}, 运行 {seconds}s ... 期间该应用请保持播放");
        for (int t = 0; t < seconds; t++)
        {
            Thread.Sleep(1000);
            var r = engine.GetRoutes().FirstOrDefault();
            if (r is null) { Console.WriteLine("  路由已结束"); break; }
            Console.WriteLine($"  [{t + 1,2}s] 采集={r.CapturedBytes}B RMS={r.LastRms:F4}");
        }
        engine.StopAll();
        return 0;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetPersistedSlotDele(uint pid, int flow, int role, out IntPtr hstr);

    /// <summary>Probes vtable slots of the AudioPolicyConfig factory to locate
    /// GetPersistedDefaultAudioEndpoint on this Windows build.</summary>
    private static int CmdProbeSlots(string[] args)
    {
        var factory = SoundHelper.Core.Interop.AudioPolicyConfigInterop.GetRawFactory()
            ?? throw new InvalidOperationException($"factory 不可用 hr=0x{SoundHelper.Core.Interop.AudioPolicyConfigInterop.LastError:X8}");
        var unk = Marshal.GetIUnknownForObject(factory);
        var vtable = Marshal.ReadIntPtr(unk);
        Console.WriteLine($"vtable @ 0x{vtable:X}");

        uint pid = (uint)Environment.ProcessId;
        if (args.Contains("--slot"))
        {
            int slot = int.Parse(ArgValue(args, "--slot"));
            ProbeSlot(vtable, slot, pid);
            return 0;
        }
        int from = args.Contains("--from") ? int.Parse(ArgValue(args, "--from")) : 22;
        int to = args.Contains("--to-slot") ? int.Parse(ArgValue(args, "--to-slot")) : 28;
        for (int slot = from; slot <= to; slot++)
        {
            ProbeSlot(vtable, slot, pid);
            Thread.Sleep(50);
        }
        return 0;
    }

    private static void ProbeSlot(IntPtr vtable, int slot, uint pid)
    {
        var fn = Marshal.ReadIntPtr(vtable, slot * IntPtr.Size);
        var dele = Marshal.GetDelegateForFunctionPointer<GetPersistedSlotDele>(fn);
        int hr;
        IntPtr hstr;
        try { hr = dele(pid, 0, 0, out hstr); }
        catch (Exception ex) { Console.WriteLine($"  slot {slot,2}: 异常 {ex.GetType().Name}"); return; }
        string text = "";
        if (hr >= 0 && hstr != IntPtr.Zero)
        {
            var p = SoundHelper.Core.Interop.AudioPolicyConfigInterop.ReadStringHResult(hstr, out var len);
            text = len == 0 ? "(empty)" : Marshal.PtrToStringUni(p, len) ?? "?";
        }
        Console.WriteLine($"  slot {slot,2}: hr=0x{hr:X8} hstring={text}");
    }

    /// <summary>Live test of the spatial engine: one capture fanned out to several
    /// speakers with distance-based gains (test layout: all non-default devices
    /// spread evenly, the app placed at the far left).</summary>
    private static int CmdSpatial(string[] args)
    {
        var pid = int.Parse(ArgValue(args, "--pid"));
        int seconds = args.Contains("--seconds") ? int.Parse(ArgValue(args, "--seconds")) : 6;
        using var devices = new DeviceService();
        using var sessions = new SessionService();

        var targets = devices.ListRenderDevices().Where(d => !d.IsDefault).ToList();
        if (targets.Count == 0) { Console.Error.WriteLine("没有可用的非默认输出设备"); return 1; }
        var session = sessions.GetSessions().FirstOrDefault(s => s.Pid == pid)
            ?? throw new InvalidOperationException($"pid {pid} 没有活动会话，请先让它播放声音");

        var layout = new SoundHelper.Core.Rules.SpatialLayout { Radius = 0.8 };
        for (int i = 0; i < targets.Count; i++)
            layout.Devices.Add(new SoundHelper.Core.Rules.LayoutDevice
            {
                DeviceId = targets[i].Id,
                Name = targets[i].Name,
                X = 0.25 + 0.5 * i / Math.Max(targets.Count - 1, 1),
                Y = 0.25,
                Enabled = true,
            });
        layout.Apps.Add(new SoundHelper.Core.Rules.LayoutApp { ExeName = session.ExeName, X = 0.05, Y = 0.8 });

        using var engine = new SoundHelper.Core.Engine.SpatialEngine { LatencyMs = 60 };
        engine.Error += e => Console.WriteLine("  [错误] " + e);
        engine.ApplyLayout(layout);
        Console.WriteLine($"测试布局: 应用 {session.ExeName} @ (0.05, 0.80)，半径 0.8；音响横向分布:");
        foreach (var d in layout.Devices)
            Console.WriteLine($"  🔊 {d.Name,-40} @ ({d.X:F2}, {d.Y:F2})");

        engine.StartApp(pid, session.ExeName);
        foreach (var stat in engine.GetStats())
            foreach (var (deviceId, gain, _) in stat.Targets)
                Console.WriteLine($"  预期增益 {devices.ListRenderDevices().First(d => d.Id == deviceId).Name,-40} gain={gain:P0}");

        for (int t = 0; t < seconds; t++)
        {
            Thread.Sleep(1000);
            var stats = engine.GetStats().FirstOrDefault(s => s.Pid == pid);
            if (stats is null) { Console.WriteLine("  [空间引擎已停止]"); break; }
            Console.Write($"  [{t + 1,2}s]");
            foreach (var (deviceId, gain, frames) in stats.Targets)
                Console.Write($" | ..{deviceId[^10..]}: gain={gain:P0} 写入{frames}帧");
            Console.WriteLine();
        }
        return 0;
    }

    private static int CmdElevated()
    {
        Console.WriteLine($"管理员: {AdminService.IsElevated}");
        return 0;
    }

    /// <summary>Test per-app default endpoint via the (undocumented) audio policy config.
    /// Sets the persisted endpoint for our own pid FIRST, then starts playback to see
    /// whether the new session lands on the target device.</summary>
    private static int CmdRoutePolicy(string[] args)
    {
        var target = ArgValue(args, "--to");
        int seconds = args.Contains("--seconds") ? int.Parse(ArgValue(args, "--seconds")) : 8;
        using var devices = new DeviceService();
        target = ResolveDevice(devices, target);
        var targetName = devices.ListRenderDevices().FirstOrDefault(d => d.Id == target)?.Name;

        if (!SoundHelper.Core.Interop.AudioPolicyConfigInterop.IsSupported)
        {
            Console.Error.WriteLine($"AudioPolicyConfig factory 不可用: hr=0x{SoundHelper.Core.Interop.AudioPolicyConfigInterop.LastError:X8}");
            return 3;
        }

        int pid = Environment.ProcessId;
        Console.WriteLine($"设置 per-app 默认端点: pid={pid} -> {targetName}");
        int hr = SoundHelper.Core.Interop.AudioPolicyConfigInterop.SetPersistedDefaultAudioEndpoint((uint)pid, target);
        Console.WriteLine($"  SetPersistedDefaultAudioEndpoint hr=0x{hr:X8}");
        var persisted = SoundHelper.Core.Interop.AudioPolicyConfigInterop.GetPersistedDefaultAudioEndpoint((uint)pid);
        Console.WriteLine($"  GetPersistedDefaultAudioEndpoint -> {(persisted is null ? "null" : (persisted == target ? "目标设备 ✅" : persisted))}");

        // start a NEW playback session (persisted endpoint applies to new streams only)
        var wav = Path.Combine(Path.GetTempPath(), "soundhelper-probe.wav");
        GenerateWav(wav);
        using var player = new LoopPlayer(wav);
        player.Start();

        using var sessions = new SessionService();
        bool moved = false;
        for (int t = 0; t < seconds; t++)
        {
            Thread.Sleep(1000);
            var mine = sessions.GetSessions().FirstOrDefault(s => s.Pid == pid);
            var where = mine is null ? "（无会话）" : mine.DeviceId == target ? "目标设备 ✅" : "默认设备";
            if (mine is not null && mine.DeviceId == target) moved = true;
            Console.WriteLine($"  播放后 {t + 1}s: 本进程会话所在设备 = {where}");
        }
        player.Stop();

        Console.WriteLine(moved
            ? "=> per-app 端点生效！应用的新音频流会使用指定设备 🎉"
            : "=> 新会话未出现在目标设备上（该系统版本可能不支持或需要重启应用）");
        Console.WriteLine("提示: 可用 clear-policy 清除全部持久化 per-app 端点。");
        return moved ? 0 : 1;
    }

    // ---- probe-mute: does muting a session kill process-loopback capture? ----

    private static int CmdProbeMute(string[] args)
    {
        int seconds = args.Contains("--seconds") ? int.Parse(ArgValue(args, "--seconds")) : 9;
        var wav = Path.Combine(Path.GetTempPath(), "soundhelper-probe.wav");
        GenerateWav(wav);

        // play the tone in-process so the experiment has no external-process dependencies
        var player = new LoopPlayer(wav);
        player.Start();

        using var sessions = new SessionService();
        string? devId = null;
        for (int attempt = 0; attempt < 12; attempt++)
        {
            devId = sessions.FindDeviceForPid(Environment.ProcessId);
            if (devId is not null) break;
            Thread.Sleep(500);
        }
        if (devId is null)
        {
            player.Stop();
            Console.Error.WriteLine("未找到本进程的音频会话（默认设备可能异常）");
            return 3;
        }

        var windows = new List<(int t, double rms)>();
        using var capture = new ProcessLoopbackCapture((uint)Environment.ProcessId);
        capture.Start();
        int pid = Environment.ProcessId;
        Console.WriteLine($"采集本进程 pid={pid}，每 500ms 记录 RMS；第 {seconds / 3}s 时将静音原会话...");
        int muteAt = seconds / 3;
        for (int w = 0; w < seconds * 2; w++)
        {
            Thread.Sleep(500);
            if (w == muteAt * 2)
            {
                sessions.SetMute(devId, pid, true);
                Console.WriteLine("  >>> 已静音原会话");
            }
            windows.Add((w * 500 + 500, capture.LastRms));
            Console.WriteLine($"  t={w * 500 + 500,5}ms RMS={capture.LastRms:F5}");
        }
        capture.Stop();
        player.Stop();

        double Before(int from, int to) => windows.Where(x => x.t > from && x.t <= to).Select(x => x.rms).DefaultIfEmpty(0).Average();
        double pre = Before(1000, muteAt * 1000);
        double post = Before(muteAt * 1000 + 1200, seconds * 1000);
        bool survives = post > Math.Max(pre * 0.05, 0.0005);
        Console.WriteLine();
        Console.WriteLine($"结论: 静音前平均RMS={pre:F5}, 静音后={post:F5}");
        Console.WriteLine(survives
            ? "=> 静音不影响进程环回采集 ✅ 支持 Move(移动) 路由模式"
            : "=> 静音会导致采集静默 ❌ 路由将使用 Copy(复制) 模式");
        return 0;
    }

    /// <summary>Endless in-process WAV playback (winmm waveOut session owned by this pid).</summary>
    private sealed class LoopPlayer : IDisposable
    {
        private readonly NAudio.Wave.WaveFileReader _reader;
        private readonly NAudio.Wave.WaveOutEvent _out;
        private readonly LoopStream _loop;

        public LoopPlayer(string wavPath)
        {
            _reader = new NAudio.Wave.WaveFileReader(wavPath);
            _loop = new LoopStream(_reader);
            _out = new NAudio.Wave.WaveOutEvent();
            _out.Init(_loop);
        }

        public void Start() => _out.Play();
        public void Stop() => _out.Stop();
        public void Dispose()
        {
            _out.Dispose();
            _reader.Dispose();
        }
    }

    private sealed class LoopStream : NAudio.Wave.WaveStream
    {
        private readonly NAudio.Wave.WaveStream _source;
        public LoopStream(NAudio.Wave.WaveStream source) => _source = source;
        public override NAudio.Wave.WaveFormat WaveFormat => _source.WaveFormat;
        public override long Length => _source.Length;
        public override long Position { get => _source.Position; set => _source.Position = value; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int read = _source.Read(buffer, offset + total, count - total);
                if (read == 0)
                {
                    _source.Position = 0;
                    if (total > 0) break; // avoid infinite loop on zero-length source
                    continue;
                }
                total += read;
            }
            return total;
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) _source.Dispose();
            base.Dispose(disposing);
        }
    }

    internal static void GenerateWav(string path, int seconds = 60, double freq = 440, double amp = 0.15)
    {
        const int rate = 44100;
        using var fs = new FileStream(path, FileMode.Create);
        using var w = new BinaryWriter(fs);
        int samples = rate * seconds;
        w.Write("RIFF"u8); w.Write(36 + samples * 2); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(samples * 2);
        for (int i = 0; i < samples; i++)
        {
            double s = Math.Sin(2 * Math.PI * freq * i / rate) * amp;
            w.Write((short)(s * 32767));
        }
    }
}
