# Builds the plugin (Release) and packs it with Playnite's Toolbox, the way PlayniteAchievements/build/build.ps1 does.
#   .\build\build.ps1                      → dist\DiscordBridge_<version>.pext
#   .\build\build.ps1 -PlaynitePath D:\Playnite_dev
#   .\build\build.ps1 -Verify              → also `Toolbox verify Installer InstallerManifest.yaml` (the manifest must list extension.yaml's version)
# Toolbox (1.0.0, ships with Playnite): `pack <add-on dir> <dest dir>` prints the created path in quotes and strips the files Playnite
# provides (build/ExtensionsRefIgnoreList.txt = our PlayniteOwnedFiles.txt); `verify Installer|Addon <manifest path>`.
param([string]$Configuration = "Release", [string]$PlaynitePath, [switch]$Verify)
$root = (Resolve-Path "$PSScriptRoot\..").Path

$candidates = @($PlaynitePath, "$env:LOCALAPPDATA\Playnite", "$env:ProgramFiles\Playnite", "C:\Playnite_dev", "D:\Playnite_dev") | Where-Object { $_ }
$toolbox = $candidates | ForEach-Object { Join-Path $_ "Toolbox.exe" } | Where-Object { Test-Path $_ } | Select-Object -First 1

dotnet build "$root\DiscordBridge\DiscordBridge.csproj" -c $Configuration
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$out = "$root\DiscordBridge\bin\$Configuration\net462"

if (-not $toolbox) {
    Write-Host "Toolbox.exe not found (looked in: $($candidates -join ', ')) — copy '$out' to %AppData%\Playnite\Extensions\DiscordBridge instead."
    exit 1
}

$dist = "$root\dist"
New-Item -ItemType Directory -Force $dist | Out-Null
$result = & $toolbox pack $out $dist 2>&1 | Out-String
Write-Host $result.Trim()
if ($result -notmatch '"([^"]+\.pext)"') { Write-Host "Toolbox did not report a package"; exit 1 }
$pext = $matches[1]
Write-Host ("Packed {0} ({1:N1} MB)" -f $pext, ((Get-Item $pext).Length / 1MB))

if ($Verify) {
    $manifest = "$root\InstallerManifest.yaml"
    $version = (Select-String -Path "$root\DiscordBridge\extension.yaml" -Pattern '^Version:\s*(\S+)').Matches[0].Groups[1].Value
    if (-not (Select-String -Path $manifest -Pattern "Version:\s*$([regex]::Escape($version))\s*$" -Quiet)) {
        Write-Host "InstallerManifest.yaml has no entry for version $version"; exit 1
    }
    $check = & $toolbox verify Installer $manifest 2>&1 | Out-String
    Write-Host $check.Trim()
    if ($check -notmatch 'passed verification') { exit 1 }
}
