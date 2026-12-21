# Stand-in for a running game when measuring focus theft (dev only).
# A test only means something when (1) the foreground window belongs to a process outside the test's own process tree and got the
# foreground from real user input, and (2) whoever presses (dashboard / plugin) holds no foreground right. A presser started from a
# shell in the foreground app's tree (VS Code terminal) may pass that right to Discord through the UIA/COM call: every
# desktop press "stole" focus that way, which says nothing about a game. Windows' foreground lock refuses SetForegroundWindow to a
# process without the right.
#   .\tools\focus-probe.ps1 -Launch         start the probe window via Explorer (outside this tree) → click into it once, like a game
#   .\tools\focus-probe.ps1 -Dashboard      restart the dashboard via Explorer (--yes) so it holds no foreground right either
#   .\tools\focus-probe.ps1 -Log [-Tail n]  what the probe saw: its own activation/deactivation and every foreground change (5 ms)
#   (internal) -Window                      the probe window itself
param([switch]$Launch, [switch]$Dashboard, [switch]$Log, [int]$Tail = 40, [switch]$Window)
$dir = Join-Path $env:LOCALAPPDATA 'DiscordBridgeDashboard'; New-Item -ItemType Directory -Force $dir | Out-Null
$logFile = Join-Path $dir 'focus-probe.log'

function ViaExplorer([string]$cmdLine) {
  $cmd = Join-Path $dir 'focus-probe-launch.cmd'
  Set-Content $cmd "@echo off`r`n$cmdLine" -Encoding ascii
  Start-Process explorer.exe -ArgumentList "`"$cmd`""   # explorer starts the .cmd → the new process is Explorer's descendant, not ours
}

if ($Launch) {
  $pwsh = (Get-Command pwsh -ErrorAction SilentlyContinue).Source; if (-not $pwsh) { $pwsh = (Get-Command powershell).Source }
  ViaExplorer "start `"`" `"$pwsh`" -NoProfile -WindowStyle Hidden -File `"$PSCommandPath`" -Window"
  "probe launching via Explorer — click into the 'Focus probe' window once (that click is the game's real input), then run the test"
  exit 0
}
if ($Dashboard) {
  Get-Process DiscordBridge.Dashboard -ErrorAction SilentlyContinue | ForEach-Object { $_.CloseMainWindow() | Out-Null; $_.WaitForExit(10000) | Out-Null }
  $exe = Join-Path $PSScriptRoot 'Dashboard\bin\Debug\net462\DiscordBridge.Dashboard.exe'
  ViaExplorer "start `"`" /d `"$(Split-Path $exe)`" `"$exe`" --yes"
  "dashboard restarting via Explorer"
  exit 0
}
if ($Log) { if (Test-Path $logFile) { Get-Content $logFile -Tail $Tail } else { "no probe log yet" }; exit 0 }
if (-not $Window) { Get-Help $PSCommandPath; exit 0 }

Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type @"
using System; using System.Text; using System.Runtime.InteropServices;
public static class Fg {
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  public static string Desc(IntPtr h) { var s = new StringBuilder(200); GetWindowText(h, s, 200); uint p; GetWindowThreadProcessId(h, out p);
    string n = "?"; try { n = System.Diagnostics.Process.GetProcessById((int)p).ProcessName; } catch { } return n + " pid=" + p + " '" + s + "'"; }
}
"@
function W([string]$s) { "$(Get-Date -Format HH:mm:ss.fff) $s" | Out-File $logFile -Append -Encoding utf8 }
"" | Out-File $logFile -Encoding utf8
$f = New-Object System.Windows.Forms.Form
$f.Text = 'Focus probe'; $f.Width = 520; $f.Height = 220; $f.StartPosition = 'CenterScreen'; $f.TopMost = $true   # stays visible over Discord; z-order only, it does not grant or keep the foreground
$lbl = New-Object System.Windows.Forms.Label; $lbl.Dock = 'Fill'; $lbl.Font = New-Object System.Drawing.Font('Segoe UI', 13)
$lbl.TextAlign = 'MiddleCenter'; $f.Controls.Add($lbl)
$state = { $lbl.Text = if ($f.ContainsFocus) { "FOREGROUND (like a game)`r`nleave it in front while the test runs" } else { "NOT in front — click here once" }
           $f.BackColor = if ($f.ContainsFocus) { [System.Drawing.Color]::FromArgb(40, 120, 60) } else { [System.Drawing.Color]::FromArgb(150, 50, 40) }; $lbl.ForeColor = 'White' }
$f.KeyPreview = $true   # a game in front receives whatever keys are injected: log them
$f.Add_KeyDown({ W "KEY received by the probe: $($_.KeyData)" })
$f.Add_Activated({ W "PROBE ACTIVATED"; & $state })
$f.Add_Deactivate({ W "PROBE DEACTIVATED → foreground now $([Fg]::Desc([Fg]::GetForegroundWindow()))"; & $state;  })
# During a matrix run (flag file) the probe takes the foreground back 1.5 s after losing it: it received the last real input (your click),
# which is exactly what lets SetForegroundWindow succeed for it — and changes nothing for the process being measured.
$reclaimFlag = Join-Path $dir 'focus-probe.reclaim'
$reclaim = New-Object System.Windows.Forms.Timer; $reclaim.Interval = 1500
$reclaim.Add_Tick({ $reclaim.Stop(); if (-not $f.ContainsFocus) { $ok = [Fg]::SetForegroundWindow($f.Handle); W "reclaim → $ok" } })
$last = [IntPtr]::Zero
$t = New-Object System.Windows.Forms.Timer; $t.Interval = 5
$t.Add_Tick({ $h = [Fg]::GetForegroundWindow(); if ($h -ne $script:last) { $script:last = $h; W "foreground → $([Fg]::Desc($h))" } })
$f.Add_Shown({ W "probe started pid=$PID (parent chain: Explorer)"; & $state; $t.Start() })
[void]$f.ShowDialog()
W "probe closed"


