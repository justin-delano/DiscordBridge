# Messaging parity run over the dashboard harness (dev only): the same actions on Discord Desktop and on the web session, each result read
# back on the other tier. Only in the DM between the owner's two accounts (desktop = one, web session = the other).
#   .\tools\parity.ps1 [-Tier desktop|web|both|auto] [-Dm <dm channel id>]
#   auto: Auto mode with one account on both tiers (actions run in the web session), read back by Discord Desktop
# The dashboard must be running and logged in (tools\focus-probe.ps1 -Dashboard). Close Playnite first: its plugin parks Discord too.
# Prints one line per step (tier, step, status, ms, check) and exits 1 when a step or a cross-check failed. Its messages are deleted at the end.
param([ValidateSet('desktop', 'web', 'both', 'auto')][string]$Tier = 'both', [string]$Dm = '1564407124858114148')
$ErrorActionPreference = 'Stop'
$harness = Join-Path $PSScriptRoot 'harness.ps1'
function Harness([string]$line) { $r = & $harness $line; if (-not $r) { throw "no answer: $line" }; return ($r | ConvertFrom-Json) }
$failed = 0
function Step([string]$tier, [string]$name, [string]$cmd, [scriptblock]$ok = { param($s) $s.status -like 'ok*' -or $s.status -like '*done*' -or $s.status -like '*pinned*' }) {
  # process + window class only: titles change on their own (an editor's spinner glyph) and between one app's windows
  $fg0 = (Harness 'fg').fg -replace " '.*$", ''; $t = [Diagnostics.Stopwatch]::StartNew(); $s = Harness "dsl $cmd"; $ms = $t.ElapsedMilliseconds; $fg1 = (Harness 'fg').fg -replace " '.*$", ''
  $good = & $ok $s; if ($fg0 -ne $fg1) { $good = $false }
  if (-not $good) { $script:failed++ }
  Write-Host ('{0,-8} {1,-12} {2,-6} {3,6} ms  {4}{5}' -f $tier, $name, ($(if ($good) { 'ok' } else { 'FAIL' })), $ms, $s.status, ($(if ($fg0 -ne $fg1) { "  (foreground → $fg1)" } else { '' })))
  return $s
}
function NewestId([string]$prefix) {
  for ($i = 0; $i -lt 10; $i++) { $m = (Harness 'snapshot').messages | Where-Object { $_.Text -like "$prefix*" -and -not $_.Pending } | Select-Object -Last 1; if ($m) { return $m.Id }; Start-Sleep -Milliseconds 700 }
  return $null
}
# the other tier's view of a message: web DOM by id, or Discord Desktop's rows (UIA)
function OtherSees([string]$tier, [string]$id, [string]$text) {
  # Web mode puts Discord Desktop back minimized (frozen tree): its rows are read in Desktop mode (parked = live), then back
  if ($tier -eq 'web') { Harness 'mode desktop' | Out-Null; try { return (OtherSeesNow $tier $id $text) } finally { Harness 'mode web' | Out-Null } }
  return (OtherSeesNow $tier $id $text)
}
function OtherSeesNow([string]$tier, [string]$id, [string]$text) {
  for ($i = 0; $i -lt 8; $i++) {
    if ($tier -eq 'desktop') { $t = Harness ("eval (document.getElementById('message-content-$id')||{}).innerText||''"); if ("$t" -like "*$text*") { return $true } }
    else { $rows = Harness 'desk messages'; if ($rows | Where-Object { $_.id -eq $id -and $_.text -like "*$text*" }) { return $true } }
    Start-Sleep -Milliseconds 700
  }
  return $false
}
function Check([string]$tier, [string]$what, [bool]$seen) { if (-not $seen) { $script:failed++ }; Write-Host ('{0,-8} {1,-12} {2}' -f $tier, ('sees ' + $what), $(if ($seen) { 'ok' } else { 'FAIL (not seen on the other tier)' })) }

Harness 'poll on' | Out-Null
foreach ($t in $(if ($Tier -eq 'both') { 'desktop', 'web' } else { $Tier })) {
  Harness "mode $t" | Out-Null
  if ($t -eq 'auto') { }   # the observer: Discord Desktop itself, the data tier
  elseif ($t -eq 'desktop') { Harness ("eval (location.assign('/channels/@me/$Dm'),1)") | Out-Null }   # the observer: the web view on the same DM
  else { Harness 'mode desktop' | Out-Null; Harness "dsl dm.open:$Dm" | Out-Null; Harness 'mode web' | Out-Null }   # the observer: Discord Desktop on the same DM
  Step $t 'open' "dm.open:$Dm" | Out-Null
  $tag = "parity $t $(Get-Date -Format HHmmss)"
  Step $t 'send' "msg.send:$tag" | Out-Null
  $id = NewestId $tag; if (-not $id) { $failed++; "${t}: sent message not found"; continue }
  Check $t 'send' (OtherSees $t $id $tag)
  Step $t 'reply' "msg.reply:$id|$tag reply" { param($s) $s.status -eq 'ok(reply)' } | Out-Null
  Step $t 'edit' "msg.edit:$id|$tag edited" { param($s) $s.status -eq 'ok(edit)' } | Out-Null
  Check $t 'edit' (OtherSees $t $id "$tag edited")
  Step $t 'react' "msg.react:$id|goat" { param($s) $s.status -like 'ok(*' } | Out-Null
  Step $t 'unreact' "msg.react:$id|$([char]::ConvertFromUtf32(0x1F410))" { param($s) $s.status -eq 'ok(toggle)' } | Out-Null
  Step $t 'pin' "msg.pin:$id" { param($s) $s.status -eq 'ok(pin)' } | Out-Null
  Step $t 'pins' 'pins.show' { param($s) $s.pinned | Where-Object { $_.Id -eq $id } } | Out-Null
  Step $t 'unpin' "msg.unpin:$id" { param($s) $s.status -eq 'ok(unpin)' } | Out-Null
  $rid = NewestId "$tag reply"
  if ($rid) { Step $t 'delete reply' "msg.delete:$rid" { param($s) $s.status -eq 'ok(delete)' } | Out-Null }
  Step $t 'delete' "msg.delete:$id" { param($s) $s.status -eq 'ok(delete)' } | Out-Null
  Step $t 'mark read' 'read.channel' | Out-Null
}
Harness 'poll off' | Out-Null
if ($failed) { "$failed failed"; exit 1 } else { 'all passed' }
