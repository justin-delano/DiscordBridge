## Projects

```
DiscordBridge\             the plugin: one project, one assembly, folders by concern
  Discord\                 IDiscordBackend and shared models; Web\ (WebView2 host, DOM scripts, selectors, reader, actions), Desktop\ (UIA,
                           IA2, window ghost/park), Cache\ (SQLite discord_cache.db, Discord's HTTP caches read-only); Guard, emoji catalog
  Plugin\                  DiscordBridgePlugin, BridgeViewModel (DSL), ElementCatalog + BridgeElements (theme elements), sidebar view,
                           settings page, DiscordWindow (the web session), Brand (logo and links)
  Themes\                  loose XAML theme authors read and copy from: Sidebar (composites), Messages, Cards, Rows, Pieces (keyed pieces),
                           DefaultTemplates (brushes, base styles)
  ThemeSample.xaml         a theme layout of its own, every block copy-safe
  Localization\            en_US.xaml (every English string, hand-written) + Discord-derived words for 26 Playnite languages
  lang\                    labels.<locale>.json: Discord's words behind the desktop backend's structural reads (class tokens, ids, patterns),
                           one pack per Discord language, chosen by the account's stored locale
  emojis.json, selectors.json   the standard emoji catalog; LEARNed icon signatures
  lib\SQLNado.dll          Playnite's own SQLNado binary, compiled against, never shipped
BrandingPackage\           logo, icon, brand guidelines, promo materials
wiki\                      this wiki's pages
tools\Dashboard\           dev-only WPF exe (not shipped): LEARN icons, probes, language packs, fixture capture, every read/action, console
tests\DiscordBridge.Tests\ xunit: view-model/DSL against a fake backend, history store, pagers, selectors; both tiers' readers on captured fixtures
tools\regress.ps1          regression run over both tiers after a Discord update (tools\regress\scenarios.json) → report.html
build\build.ps1            dotnet build + Toolbox pack → dist\*.pext
```

## Build

Windows. .NET SDK 8+, .NET Framework 4.6.2 developer pack, Edge WebView2 runtime (Windows 11 has it).

```powershell
dotnet build DiscordBridge.sln -c Release
.\build\build.ps1                                   # Release build + Playnite's Toolbox → dist\DiscordBridge_<version>.pext
.\build\build.ps1 -Verify                           # + `Toolbox verify Installer InstallerManifest.yaml` (needs the PackageUrl to be live)
.\tools\Dashboard\bin\Release\net462\DiscordBridge.Dashboard.exe      # dev dashboard (writes LEARN results / language packs into DiscordBridge\)
```

`Toolbox.exe` ships with Playnite (`%LocalAppData%\Playnite`; `-PlaynitePath` for another install).
`pack <add-on dir> <dest>` strips what Playnite provides and prints the package path.
`verify Installer|Addon <manifest>` checks `InstallerManifest.yaml` / `AddonDBManifest.yaml` (repo root) for the add-on database.
Release builds carry no `.pdb`/`.xml`.

## Install a build

Install the `.pext`, or copy `DiscordBridge\bin\Release\net462\*` to `%AppData%\Playnite\Extensions\DiscordBridge` and restart Playnite.
The copy includes `runtimes\win-x86\native\WebView2Loader.dll` (Playnite is 32-bit), `extension.yaml`, `icon.png`, `selectors.json`, `emojis.json`, `lang\`, `Localization\`, `Themes\` and `ThemeSample.xaml`.

The *Discord* sidebar view (Desktop mode) exercises everything inside Playnite without a theme.
The plugin logs to `discordbridge.log` in its data folder (settings page → Support → Open data folder): one line per command with the backend it went to and the resulting status.

## Dependencies

Dependencies follow Playnite's own (Playnite 10.63).
Newtonsoft.Json 10.0.3, PlayniteSDK 6.14 and `lib\SQLNado.dll` (Playnite's binary) are compiled against and never shipped.
`PlayniteOwnedFiles.txt` is Playnite's extension ignore list; the build deletes those files from the output.
WebView2 and FlaUI are not bundled by Playnite, so they cannot clash.

## The dashboard and its harness

The dashboard listens on a named pipe so the plugin's DSL can be driven from a script against its logged-in web session and the Discord app.
`.\tools\harness.ps1 dsl dms.list`, `snapshot`, `mode desktop|web|auto`, `desk messages`, `eval <js>`, `log 60` each answer one JSON line.
Start it with `DiscordBridge.Dashboard.exe --yes` to skip the disclosure prompt when launching from a script.
For read-only probes beside Playnite, add `--unmanaged`: desktop reads only attach to an existing Discord window, without launching or restarting it.

## Tests

`dotnet test DiscordBridge.sln`.

Fixtures are anonymized captures of both clients: `fixtures\web\<scenario>.html` (page DOM), `fixtures\desktop\<scenario>.json` (the Discord app's UIA tree), `fixtures\expected\<scenario>.<tier>.json` (what the readers make of them).
The replay tests read every reader from them offline.
A missing fixture passes with a note.

Browser tests run in one xUnit collection with a fresh profile per host; the other test collections remain parallel.
A test finishes after its STA dispatcher shuts down.
Fixture loads track the requested navigation id; selector checks report one case per captured page.
Queue and picker tests wait for backend signals or completed commands, without timing sleeps or automatic retries.

Pictures to look at: `DISCORDBRIDGE_SHOTS=1 dotnet test --filter SidebarRender` renders the built-in view over fake data to `%TEMP%\DiscordBridge.Tests\`.
`DISCORDBRIDGE_PROMO=1 dotnet test --filter PromoShot` renders the promo screenshot: the built-in view over a made-up server, people and messages, set into `discordbridge-promotional-frame.png`.
Both files are in `BrandingPackage\03-branding-kit\02-promo-materials\`.

## After a Discord update

`pwsh tools\regress.ps1` (Playnite closed) runs every scenario in `tools\regress\scenarios.json` on both tiers through the dashboard: setup in the test server and DM, captures, reads with their checks, web ↔ desktop parity, actions read back on the other account, window states, and a census of the class names and ids the code relies on.
It opens `report.html`: each capability per tier, the failing step, why, and the hooks that vanished.
`-Scenarios a,b` runs only those; `-Kind setup` lists what the test server still lacks; `-Kind capture -Bless` makes fresh captures the committed fixtures.
The manifest names every DSL verb and capability or excludes it with a reason (a test keeps it complete).

## One-time maintainer steps

The results ship with the plugin.

1. LEARN (dashboard → Selectors) maps Discord's button icons to actions, language-independently.
   Press LEARN while unmuted → muted → deafened → in a voice channel → screen sharing → a DM open → a server channel open → newest message hovered (send one first so it is yours).
   Then *LEARN channel kinds* with a server showing text, voice, forum and announcement channels and a thread.
   Save `selectors.json`.
2. Language packs (dashboard → Desktop → GENERATE) cycles Discord's languages and writes `lang\labels.<locale>.json` (words the desktop backend needs).
   It flips the account language for about 3 minutes; use a test account.
   Then `py -3 -I tools/gen-localization-xaml.py` turns them into `Localization\<lang>.xaml` (Discord's own words for the elements, 26 Playnite languages).
   `Localization\en_US.xaml` is hand-written and holds every English string the plugin shows; Playnite merges it first, so anything a language file lacks (and every other Playnite language) shows English.

## Status

Checked live on both tiers through the dashboard's harness, against Discord Desktop and discord.com as served in late October 2026: lists, messages and their parts, sending and every message action, forums, polls, who reacted, the emoji browser, presence, typing, calls (incoming, answer, dismiss, participants, camera, mute/deafen, share picker, per-person Mute and User Volume), audio device reads, notifications, channel/category/server/DM mute and notification settings, focus kept throughout.
The unit, fixture and theme-file tests pass.
