Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public class W4 {
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint f);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
    [StructLayout(LayoutKind.Sequential)] public struct R { public int L, T, Rt, B; }

    public static List<IntPtr> ForPid(uint want) {
        var found = new List<IntPtr>();
        EnumWindows((h, l) => {
            uint pid; GetWindowThreadProcessId(h, out pid);
            if (pid == want) found.Add(h);
            return true;
        }, IntPtr.Zero);
        return found;
    }
    public static string Title(IntPtr h) {
        var s = new StringBuilder(512);
        GetWindowText(h, s, 512);
        return s.ToString();
    }
}
"@

$proc = Get-Process Unity -ErrorAction SilentlyContinue |
        Where-Object { $_.MainWindowTitle -like '*CGSSViewer*' } | Select-Object -First 1
if (-not $proc) { "no CGSSViewer editor"; exit 1 }
"pid $($proc.Id)"

$i = 0
foreach ($h in [W4]::ForPid([uint32]$proc.Id)) {
    $t = [W4]::Title($h)
    if ([string]::IsNullOrWhiteSpace($t)) { continue }
    $r = New-Object W4+R
    [void][W4]::GetWindowRect($h, [ref]$r)
    $w = $r.Rt - $r.L; $hh = $r.B - $r.T
    $state = if ([W4]::IsIconic($h)) { 'minimized' } elseif ([W4]::IsWindowVisible($h)) { 'visible' } else { 'hidden' }
    "{0} [{1}] {2}x{3} :: {4}" -f $h, $state, $w, $hh, $t

    if ($w -gt 200 -and $hh -gt 200) {
        [void][W4]::ShowWindow($h, 5)
        Start-Sleep -Milliseconds 500
        $bmp = New-Object System.Drawing.Bitmap($w, $hh)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $dc = $g.GetHdc()
        $ok = [W4]::PrintWindow($h, $dc, 2)
        $g.ReleaseHdc($dc)
        $outDir = Join-Path (Split-Path -Parent $PSScriptRoot) 'viewer\preview'
        New-Item -ItemType Directory -Force $outDir | Out-Null
        $path = Join-Path $outDir "win_$i.png"
        $bmp.Save($path)
        "    -> saved $path (printwindow=$ok)"
        $i++
    }
}
