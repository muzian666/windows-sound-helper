# 用户级安装 Windows 声音助手（无需管理员权限）
# 发布 Release 自包含版本到 %LOCALAPPDATA%\Programs\SoundHelper，并创建快捷方式。
param(
    [switch]$NoLaunch
)
$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot
$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $dotnet = 'dotnet' }   # 回退到 PATH 中的 dotnet

$installDir = Join-Path $env:LOCALAPPDATA 'Programs\SoundHelper'
New-Item -ItemType Directory -Force -Path $installDir | Out-Null

Write-Host "== 发布主程序 (self-contained) =="
& $dotnet publish (Join-Path $repo 'src\SoundHelper.App') -c Release -r win-x64 --self-contained true -o $installDir
if ($LASTEXITCODE -ne 0) { throw "发布主程序失败" }

Write-Host "== 发布命令行工具 =="
& $dotnet publish (Join-Path $repo 'src\SoundHelper.Cli') -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o $installDir
if ($LASTEXITCODE -ne 0) { throw "发布 CLI 失败" }

$exe = Join-Path $installDir 'SoundHelper.exe'

Write-Host "== 创建快捷方式 =="
$ws = New-Object -ComObject WScript.Shell
$startMenu = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Windows 声音助手.lnk'
$lnk = $ws.CreateShortcut($startMenu)
$lnk.TargetPath = $exe
$lnk.WorkingDirectory = $installDir
$lnk.Save()

$desktop = [Environment]::GetFolderPath('Desktop')
$desktopLnk = Join-Path $desktop 'Windows 声音助手.lnk'
$lnk2 = $ws.CreateShortcut($desktopLnk)
$lnk2.TargetPath = $exe
$lnk2.WorkingDirectory = $installDir
$lnk2.Save()

Write-Host "安装完成: $exe"
Write-Host "卸载: 删除 $installDir 与两个快捷方式即可（若启用过自启，请在设置中关闭）"

if (-not $NoLaunch) {
    Start-Process $exe -ArgumentList '--minimized'
    Write-Host "已启动（请查看系统托盘）"
}
