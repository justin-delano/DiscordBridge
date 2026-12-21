How the two tiers behave, in the detail [How It Works](https://github.com/justin-delano/DiscordBridge/wiki/How-It-Works) leaves out.

## Tiers and modes

Auto reads, watches and carries voice through Discord Desktop whenever it runs.
When the web session is logged in as the same account, it follows the app's open conversation in the background, sends, reacts and edits there (faster than the app's posted input) and fills in avatars and images the app's rows lack.
Another account in the web session is ignored.
Web is the web session only.
Desktop is the app only: the web session does not run.

The web session is muted while Discord Desktop runs (outside Web mode), so Discord's sounds come once.
Conversations whose sidebar row is not rendered open through Discord's quick switcher (Home's "Find or start a conversation"), picked by exact name and verified by the page URL, on both tiers.

Desktop: UI Automation on the Discord Desktop window (attached hidden, even from the tray; started invisibly into the tray if closed).
Web: the official web app, unmodified, in a hidden WebView2 the user logs into; DOM reads, DevTools input, structural hooks (ids, class names; SVG icon signatures for a few buttons), language-independent, paged lists, one-call polling.
GIFs: the plugin loads the GIF site's own search page in a hidden WebView2 of its own (no key, no Discord page) and sends the picked GIF's link, as Discord's own picker does.

## Discord Desktop's window

Voice goes to Discord Desktop when it runs.
Minimized or in the tray, Discord keeps updating: its window is kept invisible and click-through, since Chromium stops rendering hidden windows.
Fully covered by other windows Chromium would stop rendering it too, so the plugin adds Chromium's `disable-backgrounding-occluded-windows` to Discord's own `settings.json` (`chromiumSwitches`; Discord's files and code stay unmodified) while Discord is stopped: right before it starts Discord, and the moment Discord has exited.
Discord's app replaces `chromiumSwitches` a few seconds after every start, so the switch holds for that run only.
A Discord that is seen frozen without the switch is restarted once with it, back as it was (shown, minimized or in the tray; not during a call).
Discord is started with its own `--start-inactive` flag and kept invisible until it is readable: a `--start-minimized` start never exposes its page to UI Automation.
Nothing takes focus from Playnite or a game.
No Discord developer app, tokens or API calls.

## Structure before words

Desktop voice rows, the user and voice panels, server names, and header and call controls use classes, patterns, nesting and button order before localized labels.
Voice channels remain visible when Discord uses French or another language.
Where the desktop accessibility tree exposes only words (including presence and some channel kinds), the fallback pack follows the account's stored Discord language and reloads after a language change.

## Lists

Lists show what was saved at once, then what Discord renders over it.
Rows update and move in place, and a row leaves (here and in the saved list) only once the whole list was seen, in one read or in one pass from its top to its bottom (the plugin's pages, or your scrolling in Discord while the poll watches).
A short list proves itself on every read; a long one on a full scroll.
A list Discord does not render, or one still loading, keeps what was saved; a confirmed empty one clears it.
The poll follows the DM list and the Friends tab while Discord shows them.
A DM or group closed or left in Discord also leaves the list the first time it is opened here.
Select Friends reads the All list each time it opens.

The Friends page is laid out like Discord's: Online · All · Pending · Blocked tabs (pending and blocked people are shown, not acted on yet) and Add Friend (Discord's own form; a captcha Discord asks for is closed and left to you in Discord).
New DMs and group DMs start from the "+" beside Direct Messages or the Friends header: tick friends in "Select Friends", then Create DM / Create Group DM.
Right-click a DM for Close DM / Leave Group / Add people, a group's member for Remove from group (its owner only).

## The local store

Everything shown is cached locally (SQLite): conversations reopen instantly, are searchable and readable (read-only) offline too.
Nothing is fetched to fill the cache.

Cache upgrades rebuild the search index from stored live messages without clearing history.
History queries use numeric message order; search and the conversation list load off the UI thread.
History results are discarded after a newer selection or Clear.
Queued list saves capture values, combine pending replacements, and write only changed rows.
Message counts are maintained between writes; mention suggestions query the current server with an indexed join and reuse its member snapshot until identities change.

## Memory

The web session is a browser page of several hundred MB.
While a game runs or Playnite has been in the background for 30 s, and the page carries no voice, it runs under WebView2's low memory target: Windows takes its memory back (about 160 MB resident instead of 800–1,000 in a test session) and the page keeps receiving and answering.
Desktop mode runs no web session at all.
The log has a `[perf] web memory` line every 10 minutes (working set / commit per process kind, script heap, DOM nodes); Save diagnostics adds it to `report.txt`.

## Deadlines and limits

Web script and CDP calls have a 10-second deadline; a timeout makes the session unavailable and requests recovery without retrying the action.
Read caches belong to each reader and session, expire after 750 ms, and hold at most 64 entries or 2 million characters.
Action spacing uses a monotonic clock.
Shutdown cancels pending work, unsubscribes watchers and allows five seconds for draining and cleanup.
If native work stays stuck, SQLite/UIA disposal is deferred until it returns.
Regression tests cover deadlines, stale results, cache limits and write ordering.

## The log and diagnostics

One line per command with the backend it went to and the resulting status.
What users wrote never reaches the log (message, search and status text as length + hash; attachment file names dropped).
Save diagnostics writes `diagnostics-<time>.zip` next to the log: both logs, `report.txt` with mode, tiers, versions, caps and health, the web page anonymized, Discord Desktop's UIA tree as structure only.
The DSL verb is `diagnostics.save`.
