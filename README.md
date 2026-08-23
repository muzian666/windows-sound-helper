# Windows 声音助手 (Windows Sound Helper)

解决 **Windows 无法同时选择多个输出设备** 的痛点，并提供单应用音量控制与应用级音频路由。常驻系统托盘，点击即用，无需打开音量合成器。

![Windows 10 2004+](https://img.shields.io/badge/Windows-10%202004%2B%20%2F%2011-blue) [![.NET 8](https://img.shields.io/badge/.NET-8.0-purple)](https://dotnet.microsoft.com/download/dotnet/8.0) [![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)

## 功能总览

| 功能 | 说明 | 需要管理员? |
|---|---|---|
| 🎛 **多输出设备（镜像）** | 勾选任意其他设备作为"镜像"，默认设备播放的声音会同步播放到所有镜像设备 | ❌ 不需要 |
| 📐 **空间布局（音区分级）** | 在平面图上摆放音响与应用的位置，每个音响按与应用的**距离**决定音量（近响远弱、超出半径无声）——不同位置的音响播放不同内容，而不是全部一样 | ❌ 不需要 |
| 🔊 **单应用音量** | 托盘点开即见每个应用的音量滑条 + 静音，无需打开音量合成器；调整可保存为规则，应用启动时自动应用 | ❌ 不需要 |
| 🔀 **应用级输出路由** | 为单个应用（如游戏语音、音乐播放器）指定额外的输出设备（复制式），规则持久化 | ❌ 不需要 |
| 📢 **一键切换默认设备** | 在托盘面板中点击设备即设为默认输出 | ❌ 不需要 |
| 🚀 **当前用户开机自启** | 写入 HKCU Run | ❌ 不需要 |
| 🖥 **所有用户自启 / 免UAC计划任务** | HKLM Run / 登录时以最高权限静默启动的计划任务 | ✅ 需要 |
| 🔌 **设备启用/禁用** | 通过 pnputil 管理音频端点设备 | ✅ 需要 |
| 🛡 **管理提升权应用** | 捕获/路由以管理员身份运行的应用音频 | ✅ 需要 |

### 普通用户态 vs 管理员权限

核心功能（镜像、应用音量、路由、默认设备切换、当前用户自启）**全部在普通用户权限下可用**。管理员权限只是锦上添花：所有用户自启、免 UAC 的计划任务自启、设备启用/禁用，以及捕获以管理员身份运行的应用的音频（进程环回要求调用方权限 ≥ 目标进程）。

> **为什么是托盘程序而不是 Windows 服务？** 音频端点是按用户会话隔离的，Session 0 里的服务看不到（也听不到）用户会话的音频。因此正确的"系统组件"形态就是常驻托盘 + 开机自启（可选计划任务实现免 UAC 的最高权限自启）。

## 工作原理

全部基于用户态 Core Audio / WASAPI，不安装任何驱动：

```
                      ┌──────────────────────────────┐
                      │  默认设备 (loopback 采集)      │◄─── 所有应用正常播放
                      └──────────────┬───────────────┘
                                     │ fan-out（AudioPipe，有界防漂移）
                    ┌────────────────┼────────────────┐
                    ▼                ▼                ▼
              镜像设备 A        镜像设备 B       （WASAPI 共享模式渲染，AUTOCONVERTPCM）
```

- **镜像**：对默认设备做 WASAPI loopback 采集，把数据扇出到每个镜像设备渲染。镜像大约滞后源一个缓冲区（标准档 ~60ms，低延迟档 ~30ms）。
- **空间布局（音区分级）**：被摆放到平面图上的应用通过进程环回单独采集，然后扇出到每个已摆放的音响，**增益 = 1 − 距离/半径**（0..1，钳制）。拖动应用图标即时改变各音响的音量配比；半径滑条控制衰减范围。布局中的音响只播放被摆放的应用（实现"不同位置听到不同内容"），并自动退出镜像避免重复播放。
- **应用音量**：与音量合成器相同的 `IAudioSessionManager2`/`ISimpleAudioVolume` API。
- **应用路由（复制式）**：Windows 10 2004+ 的 **进程环回**（`AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK`，即微软 [ApplicationLoopback 示例](https://github.com/microsoft/Windows-classic-samples/tree/main/Samples/ApplicationLoopback)所用技术）单独采集某个进程的音频并渲染到目标设备。
- **应用路由（移动式，实验）**：调用与系统"设置 → 声音 → 应用音量和设备首选项"同源的未公开 `AudioPolicyConfig`（参考 EarTrumpet 的互操作声明）持久化 per-app 默认端点。在部分 Windows 版本上生效；在 Win11 25H2（26200）上 `SetPersistedDefaultAudioEndpoint` 返回成功但未实际生效，故默认不启用。

### 本机实测数据（Windows 11 26200 / .NET 8）

| 实验 | 结果 |
|---|---|
| 镜像 8 秒 | 目标设备写入 394,560 帧 = 48kHz × 8.2s，启动后 0 欠载、0 丢弃、缓冲稳定 10ms ✅ |
| 进程环回采集 | 采集速率精确 176,400 B/s（44.1kHz × 2ch × 16bit），RMS 与源幅度吻合 ✅ |
| 空间布局 | 单采集扇出多音响 + 距离增益：应用(0.05,0.80)、音响(0.25,0.25)、半径0.8 → 增益理论值 26.9%，实测输出 27%，帧流连续 ✅ |
| **静音 vs 进程环回**（`probe-mute`） | 静音原会话后采集 RMS 从 0.075 → 0.00001 —— **采集点位于会话音量之后，静音原会话会连带杀掉采集**。因此"静音+采集"式移动路由不可行，v1 采用复制式路由 ❌→✅ 结论明确 |
| 默认设备切换 | `IPolicyConfig::SetDefaultEndpoint`（CLSID 870AF99C）往返切换正常 ✅ |
| AudioPolicyConfig 持久化端点 | 激活与调用成功（S_OK），但新会话未应用 —— 25H2 上方法签名/行为有变，保留为实验特性 ⚠️ |

## 使用

### 从源码构建

```bash
git clone https://github.com/muzian666/windows-sound-helper.git
cd windows-sound-helper
dotnet publish src/SoundHelper.App -c Release -r win-x64 --self-contained false -o out
out\SoundHelper.exe
```

需要 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)（运行时随系统或 self-contained 发布均可）。

### 托盘

- **托盘左键面板**：主音量、输出设备列表（点击行设为默认、勾选"镜像"加入多输出）、应用音量滑条与路由下拉、底部"📐 布局"入口
- **右键托盘图标**：打开面板 / 空间布局 / 设置 / 退出
- 面板里拖动应用音量滑条后会自动保存规则，下次该应用启动时自动应用
- **空间布局窗口**：右侧勾选参与布局的音响（自动出现在平面图上），拖动摆放位置；顶部输入 exe 名或从当前会话添加应用，拖动应用图标调整它到各音响的"距离"；滑条调衰减半径。双击应用图标可移除。

### 命令行工具（同仓库 `soundhelper-cli.exe`）

```text
soundhelper-cli devices                    # 列出输出设备
soundhelper-cli sessions                   # 列出音频会话
soundhelper-cli set-default <序号|设备id>   # 切换默认设备
soundhelper-cli volume --pid <N> --value 0.5
soundhelper-cli mute --pid <N> --on|--off
soundhelper-cli mirror --to <id> --seconds 10
soundhelper-cli route --pid <N> --to <id> --mode Copy
soundhelper-cli spatial --pid <N> --seconds 6   # 空间布局引擎测试（多音响距离增益）
soundhelper-cli probe-mute                 # 实验：静音是否影响进程环回采集
soundhelper-cli route-policy --to <id>     # 实验：per-app 端点持久化（移动式路由）
soundhelper-cli probe-slots --slot <N>     # 诊断：AudioPolicyConfig vtable 布局探测
```

## 已知限制

- 镜像与路由是**用户态重渲染**方案：目标设备上的声音会比默认设备慢约 30–60ms（一个缓冲期），不适合要求严格双设备同步（如双音箱立体声阵列）的场景。零延迟方案需要内核驱动/APO，见下方路线图。
- **应用路由为"复制式"**：被路由的应用同时在默认设备与目标设备发声（相当于给单个应用做镜像）。真正的"移动"（只在目标设备发声）依赖系统的 per-app 端点持久化（`AudioPolicyConfig`），该接口未公开且随 Windows 版本变化，在 Win11 25H2 上不生效——实测数据见上表。我们已验证"静音原会话 + 进程环回采集"的取巧方案不可行（静音会连带静默采集）。
- 受 DRM 保护（受保护进程）的音频无法被捕获；以管理员身份运行的应用需要本程序也提升权限才能被路由。
- 系统声音会话（pid 0）只能调音量/静音，不能路由。
- `probe-mute` 实验会播放约 9 秒的很轻的 440Hz 测试音。

## 开发

```bash
dotnet build            # 构建
dotnet run --project src/SoundHelper.Cli -- devices
```

- `src/SoundHelper.Core` — 音频引擎与互操作（无 UI 依赖）
- `src/SoundHelper.App` — WPF 托盘 UI
- `src/SoundHelper.Cli` — 命令行诊断/测试工具
- `tools/make-icon.ps1` — 重新生成图标

## 路线图

- [ ] 全局快捷键（切换默认设备 / 静音）
- [ ] 每个镜像设备独立音量
- [ ] 会话电平表（peak meter）
- [ ] 基于 APO / 虚拟音频设备的零延迟镜像（需要驱动签名）
- [ ] 多语言（英文）

## 致谢

- [NAudio](https://github.com/naudio/NAudio)（MIT）— 设备/会话枚举与 WaveFormat
- [H.NotifyIcon](https://github.com/HavenDV/H.NotifyIcon)（MIT）— 托盘图标
- [EarTrumpet](https://github.com/File-New-Project/EarTrumpet) — UI 灵感
- 应用路由基于 Microsoft 公开的 [ApplicationLoopback 示例](https://github.com/microsoft/Windows-classic-samples/tree/main/Samples/ApplicationLoopback) 技术构建

## 许可证

[MIT](LICENSE) © 2026 muzian666
