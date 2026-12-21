# Focus matrix (dev only): every desktop-tier action × Discord window state, measured against tools\focus-probe.ps1.
# Setup: .\tools\focus-probe.ps1 -Launch ; .\tools\focus-probe.ps1 -Dashboard ; click the probe once; hands off Discord and the harness.
# The presses run in the dashboard (Explorer-started, no foreground right) through the plugin's own DSL, i.e. the code a theme triggers.
# Calls follow the owner's test rule: only the jdd (desktop) ↔ jdd2 (web) DM.
#   .\tools\focus-matrix.ps1 [-States visible,min,tray] [-Steps mute,deafen,dm,guild,startcall,joincall,share,leave] [-Dm <id>] [-Guild name:<x>]
param([string[]]$States = @('visible', 'min', 'tray'),
      [string[]]$Steps = @('mute', 'deafen', 'dm', 'guild', 'startcall', 'joincall', 'share', 'leave'),
      [string]$Dm = '1564407124858114148', [string]$Guild = 'name:PLG', [int]$SettleMs = 2500)
$ErrorActionPreference = 'Stop'
$h = Join-Path $PSScriptRoot 'harness.ps1'
$probeLog = Join-Path $env:LOCALAPPDATA 'DiscordBridgeDashboard\focus-probe.log'
function Harness([string]$line) { $r = & $h ($line -split ' ', 2); try { $r | ConvertFrom-Json } catch { $r } }
function Dsl([string]$mode, [string]$cmd) { [void](Harness "mode $mode"); (Harness "dsl $cmd").status }
function Now { Get-Date -Format 'HH:mm:ss.fff' }
function WaitProbe {
  $asked = $false
  for ($i = 0; $i -lt 1200; $i++) {
    if ((Harness 'fg').fg -match "'Focus probe'") { if ($asked) { Start-Sleep -Milliseconds 800 }; return }
    if (-not $asked -and $i -gt 4) { Write-Host '   >>> click the Focus probe window <<<' -ForegroundColor Yellow; $asked = $true }
    Start-Sleep -Milliseconds 250
  }
  throw 'probe never came back to the front'
}
function Lost([string]$t0) {
  if (-not (Test-Path $probeLog)) { return '?' }
  $l = Get-Content $probeLog | Where-Object { $_.Length -ge 12 -and $_.Substring(0, 12) -ge $t0 -and $_ -match 'PROBE DEACTIVATED' } | Select-Object -First 1
  if ($l) { ($l -replace '^.*foreground now ', 'LOST → ') } else { 'kept' }
}
function DiscordState { ((Harness 'win Discord').windows | Select-Object -First 1) -replace '^.*\] ', '' }

$plan = @{
  mute      = { $a = Dsl desktop 'voice.mute'; Start-Sleep -Milliseconds 800; $b = Dsl desktop 'voice.mute'; "$a / $b" }
  deafen    = { $a = Dsl desktop 'voice.deafen'; Start-Sleep -Milliseconds 800; $b = Dsl desktop 'voice.deafen'; "$a / $b" }
  dm        = { Dsl desktop "dm.open:$Dm" }
  guild     = { Dsl desktop "guild.open:$Guild" }
  startcall = { [void](Dsl desktop "dm.open:$Dm"); $s = Dsl desktop 'voice.call'; Start-Sleep 3; [void](Dsl desktop 'voice.leave'); $s }   # rings jdd2, then hangs up
  joincall  = { [void](Dsl web "dm.open:$Dm"); [void](Dsl web 'voice.call'); Start-Sleep 3; [void](Dsl desktop "dm.open:$Dm"); Dsl desktop 'voice.call' }
  share     = { Dsl desktop 'voice.share' }                                       # Discord Desktop's own share dialog (needs joincall first)
  leave     = { $a = Dsl desktop 'voice.leave'; $b = Dsl web 'voice.leave'; "$a / web $b" }
}

$runStart = Now
$initial = switch -regex (DiscordState) { 'minimized$' { 'min' } 'hidden$' { 'tray' } default { 'visible' } }   # put back at the end
$rows = @()
foreach ($st in $States) {
  [void](Harness "win Discord $st"); Start-Sleep -Milliseconds 500
  Write-Host "== Discord $st ($(DiscordState))" -ForegroundColor Cyan
  foreach ($step in $Steps) {
    WaitProbe
    $t0 = Now                                                             # before the setup too: a state change can take focus (an un-minimize did)
    if ($st -ne 'visible') { [void](Harness "win Discord $st") }        # a previous step may have restored it
    $before = DiscordState
    $status = try { & $plan[$step] } catch { "ERROR $($_.Exception.Message)" }
    Start-Sleep -Milliseconds $SettleMs
    $row = [pscustomobject]@{ state = $st; step = $step; focus = (Lost $t0); window = "$before → $(DiscordState)"; status = $status; at = $t0 }
    $rows += $row
    Write-Host ("{0,-8} {1,-10} {2}" -f $st, $step, $row.focus) -ForegroundColor ($(if ($row.focus -eq 'kept') { 'Green' } else { 'Red' }))
  }
}
$out = Join-Path $env:LOCALAPPDATA ("DiscordBridgeDashboard\focus-matrix-{0}.json" -f (Get-Date -Format 'yyyyMMdd-HHmmss'))
$rows | ConvertTo-Json | Set-Content $out -Encoding utf8
$rows | Format-Table state, step, focus, window, status -AutoSize -Wrap | Out-String -Width 220
"saved $out"
[void](Harness "win Discord $initial"); "Discord back to: $(DiscordState)"
# every loss of the run, also between steps (setup, waiting), each with the dashboard action just before it
$dash = Get-Content (Join-Path $env:LOCALAPPDATA 'DiscordBridgeDashboard\dashboard.log') | Where-Object { $_ -notmatch 'harness ← fg' }
$losses = Get-Content $probeLog | Where-Object { $_.Length -ge 12 -and $_.Substring(0, 12) -ge $runStart -and $_ -match 'PROBE DEACTIVATED' }
if (-not $losses) { 'focus losses during the run: none' }
else { 'focus losses during the run:'; foreach ($x in $losses) { $t = $x.Substring(0, 12); $prev = $dash | Where-Object { $_.Length -ge 14 -and $_.Substring(1, 12) -le $t } | Select-Object -Last 1; "  $x"; "      after: $prev" } }

