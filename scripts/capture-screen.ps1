<#
.SYNOPSIS
  Captures the screen (or a region around a window of the given process) to a PNG for
  verification evidence. Used by the test notes; it never uploads anything.
#>
param(
  [string]$Out = "$env:TEMP\luma-shot.png",
  [string]$Process = '',
  [string]$TitleLike = '',
  [int]$Pad = 40,
  [switch]$Full
)
Add-Type -AssemblyName System.Drawing, System.Windows.Forms
Add-Type @"
using System;
using System.Runtime.InteropServices;
using System.Collections.Generic;
public static class ShotNative {
  public delegate bool EnumProc(IntPtr h, IntPtr p);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr p);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
  public static List<RECT> Windows(uint pid, string title) {
    var list = new List<RECT>();
    EnumWindows((h, p) => {
      uint id; GetWindowThreadProcessId(h, out id);
      if (id == pid && IsWindowVisible(h)) {
        var sb = new System.Text.StringBuilder(256); GetWindowText(h, sb, 256);
        if (string.IsNullOrEmpty(title) || sb.ToString().Contains(title)) { RECT r; GetWindowRect(h, out r); if (r.R - r.L > 4) list.Add(r); }
      }
      return true;
    }, IntPtr.Zero);
    return list;
  }
}
"@
[ShotNative]::SetProcessDPIAware() | Out-Null
$bounds = [System.Windows.Forms.SystemInformation]::VirtualScreen
if (-not $Full -and $Process) {
  $proc = Get-Process $Process -ErrorAction Stop | Select-Object -First 1
  $rects = [ShotNative]::Windows([uint32]$proc.Id, $TitleLike)
  if ($rects.Count -gt 0) {
    $l = ($rects | Measure-Object -Property L -Minimum).Minimum - $Pad
    $t = ($rects | Measure-Object -Property T -Minimum).Minimum - $Pad
    $r = ($rects | Measure-Object -Property R -Maximum).Maximum + $Pad
    $b = ($rects | Measure-Object -Property B -Maximum).Maximum + $Pad
    $bounds = New-Object System.Drawing.Rectangle ([int]$l), ([int]$t), ([int]($r - $l)), ([int]($b - $t))
  }
}
$bmp = New-Object System.Drawing.Bitmap $bounds.Width, $bounds.Height
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($bounds.Location, [System.Drawing.Point]::Empty, $bounds.Size)
$bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()
Write-Output "$Out $($bounds.Width)x$($bounds.Height) at $($bounds.X),$($bounds.Y)"
