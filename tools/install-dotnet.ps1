$ErrorActionPreference = 'Stop'
$dir = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet'
$script = Join-Path $env:TEMP 'dotnet-install.ps1'
Invoke-WebRequest -Uri 'https://dot.net/v1/dotnet-install.ps1' -OutFile $script
& $script -Channel 8.0 -InstallDir $dir
& (Join-Path $dir 'dotnet.exe') --list-sdks
