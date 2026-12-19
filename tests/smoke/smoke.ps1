# Smoke test on a Windows CI runner: start the fake player, start a flyout build,
# press keys, take screenshots, record memory. Usage: smoke.ps1 -Exe path -Name label -Out dir
param([string]$Exe, [string]$Name, [string]$Out)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force $Out | Out-Null

Add-Type -AssemblyName System.Drawing
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class K {
  [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  public static void Press(byte vk) { keybd_event(vk, 0, 1, UIntPtr.Zero); keybd_event(vk, 0, 3, UIntPtr.Zero); }
}
"@
[K]::SetProcessDPIAware() | Out-Null

function Burst([string]$prefix, [int]$count) {
  # Rapid captures of the flyout's corner, to see an animation frame by frame.
  $sw = [Diagnostics.Stopwatch]::StartNew()
  for ($i = 0; $i -lt $count; $i++) {
    $bmp = New-Object System.Drawing.Bitmap 440, 190
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen(20, 20, 0, 0, (New-Object System.Drawing.Size 440, 190))
    $bmp.Save((Join-Path $Out ("{0}-{1:D2}-{2:D4}ms.png" -f $prefix, $i, $sw.ElapsedMilliseconds)), [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
  }
}

function Shot([string]$file) {
  $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
  $w = [Math]::Min(760, $b.Width); $h = [Math]::Min(330, $b.Height)
  $bmp = New-Object System.Drawing.Bitmap $w, $h
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.CopyFromScreen($b.X, $b.Y, 0, 0, (New-Object System.Drawing.Size $w, $h))
  $bmp.Save((Join-Path $Out $file), [System.Drawing.Imaging.ImageFormat]::Png)
  $g.Dispose(); $bmp.Dispose()
}
Add-Type -AssemblyName System.Windows.Forms

$log = Join-Path $Out "$Name.txt"
"[$Name] $Exe" | Tee-Object $log

$p = Start-Process $Exe -PassThru
Start-Sleep 6
if ($p.HasExited) { "[$Name] FAIL: exited early with code $($p.ExitCode)" | Tee-Object $log -Append; exit 1 }
$p.Refresh()
"[$Name] idle: working set $([Math]::Round($p.WorkingSet64/1MB,1)) MB, private $([Math]::Round($p.PrivateMemorySize64/1MB,1)) MB" | Tee-Object $log -Append

Burst "warmup" 1; Remove-Item (Join-Path $Out "warmup-*") # load GDI+ before timing anything
[K]::Press(0xAF)                       # volume up
Burst "$Name-in" 14
Start-Sleep -Milliseconds 300; Shot "$Name-2-volume.png"
$p.Refresh()
"[$Name] shown: working set $([Math]::Round($p.WorkingSet64/1MB,1)) MB, private $([Math]::Round($p.PrivateMemorySize64/1MB,1)) MB" | Tee-Object $log -Append

[K]::Press(0xB3)                       # play/pause -> fake player pauses
Start-Sleep -Milliseconds 800; Shot "$Name-3-paused.png"
[K]::Press(0xB0)                       # next track
Start-Sleep -Milliseconds 800; Shot "$Name-4-next.png"

Start-Sleep -Milliseconds 2050; Burst "$Name-out" 24
Start-Sleep -Milliseconds 1500; Shot "$Name-6-hidden.png"
$p.Refresh()
"[$Name] after hide: working set $([Math]::Round($p.WorkingSet64/1MB,1)) MB, private $([Math]::Round($p.PrivateMemorySize64/1MB,1)) MB, CPU $([Math]::Round($p.TotalProcessorTime.TotalSeconds,2)) s" | Tee-Object $log -Append

if ($p.HasExited) { "[$Name] FAIL: crashed (code $($p.ExitCode))" | Tee-Object $log -Append; exit 1 }
Stop-Process $p -Force
"[$Name] OK" | Tee-Object $log -Append
