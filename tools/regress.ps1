# Regression run over both tiers (tools/regress/scenarios.json) through the dashboard's harness.
#   pwsh tools\regress.ps1                       every scenario: setup, captures, reads, parity, actions, hook census → report.html
#   pwsh tools\regress.ps1 -Scenarios dm,forum   only those
#   pwsh tools\regress.ps1 -Kind setup           find the test server, channels and seeds; post missing seeds
#   pwsh tools\regress.ps1 -Kind capture -Bless  capture only, then make the captures the committed fixtures and re-bless expected outputs
# Playnite must be closed. A dashboard already listening is used as is; else this one is started off-screen (--yes) with Chromium's fake
# camera/microphone for the call scenarios. Exit 1 when anything failed; known differences (parity `known` in the manifest) never do, nor hook warnings (a hook gone while that tier passed everything).
param(
    [string[]]$Scenarios = @(),
    [ValidateSet('run', 'setup', 'capture')][string]$Kind = 'run',
    [switch]$Bless,
    [switch]$NoOpen,
    [string]$Dashboard = (Join-Path $PSScriptRoot 'Dashboard\bin\Debug\net462\DiscordBridge.Dashboard.exe')
)
$ErrorActionPreference = 'Stop'
$harness = Join-Path $PSScriptRoot 'harness.ps1'
$repo = Split-Path $PSScriptRoot -Parent

function Ask([string]$line) {
    try { $r = & $harness $line 2>$null } catch { return $null }   # not listening yet: harness.ps1 writes an error
    if (-not $r) { return $null }   # $LASTEXITCODE keeps an earlier failure: harness.ps1 sets none on success
    return $r | ConvertFrom-Json
}

if (Get-Process Playnite.DesktopApp, Playnite.FullscreenApp -ErrorAction SilentlyContinue) { Write-Error 'Playnite is running: close it first.' }

if (-not (Ask 'fg')) {
    if (-not (Test-Path $Dashboard)) { Write-Error "no dashboard at $Dashboard (dotnet build tools\Dashboard)" }
    $env:WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS = '--use-fake-device-for-media-stream'
    Start-Process $Dashboard -ArgumentList '--yes' | Out-Null
    Remove-Item Env:WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS
    $deadline = (Get-Date).AddSeconds(60)
    while (-not (Ask 'fg')) { if ((Get-Date) -gt $deadline) { Write-Error 'the dashboard did not answer within 60 s' }; Start-Sleep -Milliseconds 500 }
    # the web session logs in from its stored profile; wait for it before the run's preflight reads it
    $deadline = (Get-Date).AddSeconds(60)
    while (-not ((Ask 'snapshot').loggedIn)) { if ((Get-Date) -gt $deadline) { break }; Start-Sleep 1 }
}

# the web page in its off-screen host (1280 wide, as in Playnite): the dashboard's own pane is 718 px at 225 % display scaling, where Discord
# lays out differently (the post panel floats over the sidebar, the message box drops its sticker button)
Ask 'hide on' | Out-Null
$deadline = (Get-Date).AddSeconds(10)
while ([int](Ask 'eval innerWidth') -lt 1200 -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200 }
$start = Ask ("regress $Kind " + ($Scenarios -join ','))
if (-not $start -or $start.error) { Write-Error ("regress: " + ($start.error ?? 'no answer')) }
Write-Host "regress $Kind → $($start.dir)"

$seen = @{}
do {
    Start-Sleep 3
    $s = Ask 'regress status'
    if (-not $s) { continue }
    foreach ($l in $s.tail) { if (-not $seen.ContainsKey($l)) { $seen[$l] = 1; Write-Host "  $l" } }
} while ($s.state -ne 'done')

$report = Get-Content (Join-Path $s.dir 'report.json') -Raw | ConvertFrom-Json
$bad = @($report.results | Where-Object { $_.result -notin 'pass', 'known' })
$known = @($report.results | Where-Object { $_.result -eq 'known' })
Write-Host ''
Write-Host ("{0} passed, {1} failed, {2} blocked, {3} known differences, {4} hook warnings" -f $s.passed, $s.failed, $s.blocked, $s.known, $s.warned)
$bad | Sort-Object result, scenario | Format-Table -AutoSize -Wrap @{l = 'result'; e = { $_.result } }, scenario, tier, step, @{l = 'why'; e = { $_.why } } | Out-String -Width 220 | Write-Host
if ($known.Count -gt 0) { Write-Host 'known differences (documented in scenarios.json, not failures):'; $known | Format-Table -AutoSize -Wrap scenario, step, @{l = 'difference'; e = { $_.why } } | Out-String -Width 220 | Write-Host }

if ($Bless) {
    foreach ($tier in 'web', 'desktop') {
        $src = Join-Path $s.dir "captures\$tier"; if (-not (Test-Path $src)) { continue }
        $dst = Join-Path $repo "fixtures\$tier"; New-Item -ItemType Directory -Force $dst | Out-Null
        Get-ChildItem $src -File | Copy-Item -Destination $dst -Force
    }
    Write-Host 'captures copied into fixtures\; re-blessing expected outputs'
    $env:DISCORDBRIDGE_BLESS = '1'
    dotnet test (Join-Path $repo 'tests\DiscordBridge.Tests') --filter 'FullyQualifiedName~ReplayTests' -nologo -v q
    Remove-Item Env:DISCORDBRIDGE_BLESS
    Write-Host 'review: git diff fixtures\expected'
}

if (-not $NoOpen -and $s.report) { Start-Process $s.report }
if ($s.failed -gt 0) { exit 1 }
