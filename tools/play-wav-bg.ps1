$ErrorActionPreference = 'Stop'
$path = Join-Path $env:TEMP 'soundhelper-probe.wav'
Write-Host "player pid: $PID"
$player = New-Object System.Media.SoundPlayer($path)
$player.PlayLooping()
Start-Sleep -Seconds ([int]$args[0])
