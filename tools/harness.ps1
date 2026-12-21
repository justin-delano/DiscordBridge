# Drive the running dashboard (tools\Dashboard, logged in) over its named pipe. One command per call; the answer is one JSON line.
#   .\tools\harness.ps1 dsl dms.list          .\tools\harness.ps1 dsl "ch.open:365863063296933888/808419165311467630"
#   .\tools\harness.ps1 snapshot              .\tools\harness.ps1 mode desktop        .\tools\harness.ps1 desk messages
#   .\tools\harness.ps1 eval "document.title" .\tools\harness.ps1 log 60
#   .\tools\harness.ps1 websend <text>        the web session sends into its open conversation (no VM, no mode switch)
#   .\tools\harness.ps1 webcall | webleave    the web session calls its open DM / hangs up (same; jdd<->jdd2 DM only)
#   focus tests (they run in the dashboard; start it with tools\focus-probe.ps1 -Dashboard so it holds no foreground right):
#   uia list <process> <regex> | uia press <process> invoke|toggle|select|legacy|focus|post <name> | win <process> [visible|min|tray|offscreen|bottom|restore] | fg | hide on|off
[CmdletBinding(PositionalBinding = $false)]
param([Parameter(Position = 0, ValueFromRemainingArguments = $true)][string[]]$Cmd, [int]$ConnectMs = 5000)
$line = ($Cmd -join ' ')
$pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'DiscordBridgeHarness', [System.IO.Pipes.PipeDirection]::InOut)
try { $pipe.Connect($ConnectMs) } catch { Write-Error "dashboard not listening (start tools\Dashboard --yes and log in): $($_.Exception.Message)"; exit 1 }
$enc = New-Object System.Text.UTF8Encoding $false
$w = New-Object System.IO.StreamWriter($pipe, $enc); $w.AutoFlush = $true
$r = New-Object System.IO.StreamReader($pipe, $enc)
$w.WriteLine($line)
$r.ReadLine()
$pipe.Dispose()
