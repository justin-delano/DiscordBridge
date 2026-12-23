using System;
using System.Diagnostics;
using System.IO;

namespace DiscordBridge
{
    public sealed partial class DesktopDiscord
    {
        /// <summary>
        /// A Discord closed to the tray by itself (its X, the tray menu) has a sleeping page: Electron's hide() marks the web contents occluded
        /// and only its own show() wakes them. Shown from outside the window gets no `Chrome_RenderWidgetHostHWND` back (spike, 1.0.9268: there
        /// 12 ms after a Win32 hide + show; never within 3 s after Discord's own close, minimize + restore included): reads stay live, every
        /// posted press is dropped (a user's tray Discord: Home, Friends, the share button, all "ok"). A second Discord start — what its shortcut
        /// does, without arguments — makes the running one show() its window: page drawn 0.3–0.5 s later, our styles (alpha 0, click-through) kept. Discord then
        /// takes the foreground (5 of 6 starts from a process not in front, `--start-inactive`, `--start-minimized` or a disabled window alike);
        /// never under `LockSetForegroundWindow` held by the foreground process (6 of 6, also when released right after the page drew + one
        /// round trip) → woken only with the caller's lock; without it (a game in front) the page sleeps on, presses are refused and the
        /// park's next poll with the lock wakes it. For a window just shown by us, still invisible. True = the page is drawn.
        /// </summary>
        private bool WakePage(IntPtr h, bool locked)
        {
            if (RenderShown(h) || !_pageAsleep && WaitFor(() => RenderShown(h), 300)) { _pageAsleep = false; return true; }
            // Discord holding the foreground already (its hidden window, after its own close) has none to take
            if (!locked && !Within(GetForegroundWindow(), h))
            {
                if (_switchSeen != true) return false;   // may be covered without the occlusion switch, not asleep: the park's probe decides
                if (!_pageAsleep) Log?.Invoke("Discord's page sleeps (closed to the tray): presses are refused until it is woken with Playnite in front");
                _pageAsleep = true; return false;
            }
            var update = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Discord", "Update.exe");
            var front = GetForegroundWindow(); var sw = Stopwatch.StartNew(); var drawn = false;
            try
            {
                // no `--start-inactive` for it: 1.0.9275 hands the second start's arguments to the running Discord, which then skips show() (page
                // never drawn in 5 s, 3 of 3); a plain start drew it in 0.5 s
                Process.Start(new ProcessStartInfo(update, "--processStart Discord.exe") { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden })?.Dispose();
                drawn = WaitFor(() => RenderShown(h), 5000);
                Handled(h);
            }
            catch (Exception e) when (!Ends(e)) { Log?.Invoke("Discord's page sleeps (closed to the tray), second start failed: " + e.Message); }
            _pageAsleep = false;   // one try per showing: a page still not drawn is the occlusion probe's case
            var took = Within(GetForegroundWindow(), h) && !Within(front, h);
            Log?.Invoke($"Discord's page slept (closed to the tray): {(drawn ? "woken" : "not woken")} by a second start in {sw.ElapsedMilliseconds} ms{(took ? " — Discord took the foreground" : "")}");
            return drawn;
        }
        private bool _pageAsleep;   // seen asleep with the occlusion switch known, no lock to wake it yet
    }
}
