$ErrorActionPreference = 'Stop'
$path = Join-Path $env:TEMP 'soundhelper-probe.wav'
$rate = 44100
$samples = $rate * 60
$fs = [System.IO.File]::Create($path)
$w = [System.IO.BinaryWriter]::new($fs)
$w.Write([UInt32]0x46464952)                 # RIFF
$w.Write(36 + $samples * 2)
$w.Write([UInt32]0x45564157)                 # WAVE
$w.Write([UInt32]0x20746D66)                 # fmt
$w.Write(16)
$w.Write([UInt16]1); $w.Write([UInt16]1)
$w.Write($rate); $w.Write($rate * 2)
$w.Write([UInt16]2); $w.Write([UInt16]16)
$w.Write([UInt32]0x61746164)                 # data
$w.Write($samples * 2)
for ($i = 0; $i -lt $samples; $i++)
{
    $v = [Math]::Sin(2 * [Math]::PI * 440 * $i / $rate) * 0.12 * 32767
    $w.Write([Int16]$v)
}
$w.Close()
Write-Host "wrote $path"
