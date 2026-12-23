using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>
    /// Discord Desktop through UI Automation (no login). AutomationId = HTML id, link/image Value = href/src, TogglePattern = aria-checked,
    /// class tokens and nesting decide what a thing is; names are localized and read only behind the structure (word packs). Never activates the window.
    /// </summary>
    public sealed partial class DesktopDiscord : IDisposable
    {
        public event Action<string> Log;
        private UIA3Automation _uia;
        private Window _win;
        private ConditionFactory _cf;
        private Dictionary<string, List<string>> _words = new Dictionary<string, List<string>>();      // action → labels
        private Dictionary<string, List<string>> _kinds = new Dictionary<string, List<string>>();      // kind → label suffixes
        // settings sidebar rows / fields by the web's language-free keys (data-list-item-id / data-nav-anchor-key → label, pack); desktop exposes only the labels
        private readonly Dictionary<string, string> _settingsRows = new Dictionary<string, string> { { "voice_and_video_panel", "Voice & Video" } };
        private readonly Dictionary<string, string> _settingsFields = new Dictionary<string, string> { { "camera_selection_setting", "Camera" } };
        private Dictionary<string, string> _terms = new Dictionary<string, string> { { "directMessages", "Direct Messages" }, { "unreadMessages", "Unread messages" }, { "tileMuted", "Muted" }, { "tileDeafened", "Deafened" } };   // UI terms (pack.Terms) behind the structural reads; English until a pack loads

        public string Locale { get; private set; } = "en-US";

        /// <summary>Discord process alive (visible OR in the tray — the hidden-attach path handles both).</summary>
        public static bool IsRunning => Running.Running;
        private static readonly ProcessWatch Running = ProcessWatch.Named("Discord");   // asked from the UI thread: never an enumeration there (`ProcessWatch`)
        public static bool IsInstalledOrRunning => Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Discord")) || IsRunning;
        public bool IsAttached => _win != null;

        // ---------- words ----------
        /// <summary>
        /// The language Discord Desktop renders in: the account's stored locale (Local Storage, `UserLocale`), else settings.json's `locale`
        /// (absent on current installs: every user read as en-US and a French user's pack never loaded), else en-US.
        /// </summary>
        public static string DetectLocale() => DetectLocale(out _);
        public static string DetectLocale(out string source)
        {
            var stored = UserLocale.Read(VoiceStore.DesktopDir);
            if (stored != null) { source = "user settings"; return stored; }
            try
            {
                var f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "discord", "settings.json");
                var m = File.Exists(f) ? Regex.Match(File.ReadAllText(f), "\"locale\"\\s*:\\s*\"([^\"]+)\"") : Match.Empty;
                if (m.Success) { source = "settings.json"; return m.Groups[1].Value; }
            }
            catch { }
            source = "default"; return "en-US";
        }

        /// <summary>
        /// labels.&lt;locale&gt;.json from LanguagePackGenerator; English fallback from Selectors.LearnLabels / LearnChannelKinds. Words are the last
        /// resort behind the structural reads (class tokens, ids, patterns); `RefreshWords` reloads them when the account's language changes.
        /// </summary>
        /// <param name="locale">null: Discord Desktop's own (`DetectLocale`); a fixture's replay passes the locale it was captured in</param>
        public void LoadWords(string packDir, Selectors fallback, string locale = null)
        {
            _packDir = packDir; _fallback = fallback; _fixedLocale = locale; _wordsChecked = DateTime.UtcNow;
            var source = "given"; Locale = locale ?? DetectLocale(out source);
            _words = new Dictionary<string, List<string>>(fallback.LearnLabels);
            _kinds = fallback.LearnChannelKinds.ToDictionary(kv => kv.Key, kv => kv.Value.ToList());
            _statusWords.Clear();
            _terms = new Dictionary<string, string> { { "directMessages", "Direct Messages" }, { "unreadMessages", "Unread messages" }, { "tileMuted", "Muted" }, { "tileDeafened", "Deafened" } };
            _settingsRows.Clear(); _settingsRows["voice_and_video_panel"] = "Voice & Video";
            _settingsFields.Clear(); _settingsFields["camera_selection_setting"] = "Camera";
            lock (_wordFallbacks) _wordFallbacks.Clear();
            foreach (var c in new[] { Path.Combine(packDir ?? "", "labels." + Locale + ".json"), Path.Combine(packDir ?? "", "labels." + Locale.Split('-')[0] + ".json") })
            {
                if (!File.Exists(c)) continue;
                try
                {
                    var pack = JsonConvert.DeserializeObject<LanguagePackGenerator.Pack>(File.ReadAllText(c));
                    // union with the English LEARN labels: a pack holds the label of the state the generator saw ("Hide Member List" only), the
                    // other state's label is still needed to find the button
                    foreach (var kv in pack.Actions) _words[kv.Key] = (_words.TryGetValue(kv.Key, out var known) ? known : new List<string>()).Union(kv.Value).ToList();
                    foreach (var kv in pack.ChannelKinds) _kinds[kv.Key] = kv.Value.Where(s => s.Contains("(")).ToList();   // "(voice channel)"; older packs also carried "unread" as a suffix
                    foreach (var kv in pack.Statuses) _statusWords[kv.Key] = kv.Value;
                    foreach (var kv in pack.Terms) _terms[kv.Key] = kv.Value;
                    foreach (var kv in pack.SettingsRows) _settingsRows[kv.Key] = kv.Value;
                    foreach (var kv in pack.SettingsFields) _settingsFields[kv.Key] = kv.Value;
                    Log?.Invoke("desktop words: " + c + " (locale " + Locale + " from " + source + ")"); return;
                }
                catch (Exception ex) { Log?.Invoke("word pack load failed: " + ex.Message); }
            }
            Log?.Invoke("desktop words: English fallback (no pack for " + Locale + " from " + source + ")");
        }
        private string _packDir, _fixedLocale; private Selectors _fallback; private DateTime _wordsChecked;
        /// <summary>Once a minute on the attach path: the stored locale changed (the user switched Discord's language) → that language's pack. Not for a replay's fixed locale.</summary>
        private void RefreshWords()
        {
            if (_fallback == null || _fixedLocale != null || DateTime.UtcNow - _wordsChecked < TimeSpan.FromSeconds(60)) return;
            _wordsChecked = DateTime.UtcNow;
            try { if (DetectLocale() != Locale) LoadWords(_packDir, _fallback); } catch (Exception ex) { Log?.Invoke("desktop words: " + ex.Message); }
        }

        // ---------- attach ----------
        public bool Attach()
        {
            try
            {
                var p = Process.GetProcessesByName("Discord").FirstOrDefault(x => x.MainWindowHandle != IntPtr.Zero);
                if (p == null) { Log?.Invoke("Discord Desktop not running"); _win = null; return false; }
                _uia = _uia ?? new UIA3Automation();
                _cf = _cf ?? new ConditionFactory(new UIA3PropertyLibrary());
                _win = FlaUI.Core.Application.Attach(p).GetMainWindow(_uia, TimeSpan.FromSeconds(5));
                _attachedPid = p.Id; _attachedHwnd = p.MainWindowHandle;
                Log?.Invoke("attached: pid " + p.Id);   // the title names the open conversation
                return _win != null;
            }
            catch (Exception ex) { Log?.Invoke("attach failed: " + ex.Message); _win = null; return false; }
        }
        private int _attachedPid; private IntPtr _attachedHwnd;
        private DateTime _lastLaunch = DateTime.MinValue;
        /// <summary>After a launch that failed, the next one waits this long (a broken install isn't hammered); a working launch sets no wait.</summary>
        public TimeSpan LaunchCooldown { get; set; } = TimeSpan.FromSeconds(20);

        /// <summary>
        /// Make sure we are attached to a LIVE Discord window. launch=false only re-attaches to what exists. launch=true (every read and action
        /// outside Web mode, polls included; Playnite start; owner: aggressive) makes Discord usable whatever its state: closed → started readable
        /// (`LaunchReadable`); running but its page answers nothing (started into the tray by Windows autostart) or seen frozen while covered
        /// (no occlusion switch) → restarted readable with it, back as it was (`RestartReadable`; never in a call, at most once per `RestartCooldown`).
        /// </summary>
        public bool EnsureAttached(bool launch)
        {
            RefreshWords();
            if (_win != null && IsWindow(_attachedHwnd) && PidOf(_attachedHwnd) == _attachedPid) return !launch || Usable();   // the window still exists in the same process (hidden to the tray too): tree still ours
            EnsureLiveWhenCovered();   // every attach: whether this Discord runs with the switch
            var p = DiscordProcess();
            _win = null;
            if (p != null && TryAttachHidden(p)) return !launch || Usable();            // running (visible or tray): no focus change
            if (!launch) return false;
            if (p != null)
            {   // running, nothing answers: booting (wait for it), or started into the tray, whose page never answers
                var age = DateTime.UtcNow - StartOf(DiscordMainPid());
                if (age < BootGrace && WaitFor(() => TryAttachHidden(p), (int)(BootGrace - age).TotalMilliseconds)) return Usable();
                // one the plugin started or restarted lately is slow, not unreadable: killed again it never finished (each action restarted it)
                var since = DateTime.UtcNow - (_startedAt > _lastRestart ? _startedAt : _lastRestart);
                if (since < SlowStartPatience)
                {
                    if (DateTime.UtcNow - _slowLogged > TimeSpan.FromSeconds(10)) { _slowLogged = DateTime.UtcNow; Log?.Invoke("Discord still starting (" + (int)since.TotalSeconds + " s): no restart"); }
                    return false;
                }
                return RestartReadable("its page answers nothing");
            }
            if (DateTime.UtcNow - _lastLaunch < LaunchCooldown) { if (DateTime.UtcNow - _slowLogged > TimeSpan.FromSeconds(10)) { _slowLogged = DateTime.UtcNow; Log?.Invoke("Discord not available (launch cooldown)"); } return false; }
            if (!EnsureWindow(minimizeAfter: true)) { _lastLaunch = DateTime.UtcNow; return false; }
            if (_win != null) return true;                                               // EnsureWindow attached hidden
            p = DiscordProcess(); if (p == null) return false;
            return Attach();
        }
        /// <summary>A Discord younger than this that answers nothing is still booting, not unreadable.</summary>
        private static readonly TimeSpan BootGrace = TimeSpan.FromSeconds(20);
        /// <summary>A Discord the plugin (re)started within this is never restarted for answering nothing yet.</summary>
        private static readonly TimeSpan SlowStartPatience = TimeSpan.FromSeconds(120);
        private DateTime _startedAt = DateTime.MinValue, _slowLogged;
        /// <summary>
        /// Attached: true, after restarting a Discord seen frozen while covered (`SwitchSeen` false) when it may (`RestartReadable`). Not known
        /// yet = no restart: it is seen the first time the window is covered (every read) or parked (`ProbeSwitch`).
        /// </summary>
        private bool Usable()
        {
            // only while not known: a Discord launched with the switch read "frozen" right after its tray window was parked, and was restarted
            if (_switchSeen == null && FrozenNow()) SwitchLearned(false, "shown, page not drawn: covered");
            return _switchSeen != false || _futilePid == _attachedPid || DateTime.UtcNow - _lastRestart < RestartCooldown || RestartReadable("no occlusion switch");
        }

        /// <summary>Every read and action, polls included (owner: Discord always launched, attached, restarted when needed): `EnsureAttached(launch: true)`, except in Web mode.</summary>
        private bool Ready() => EnsureAttached(Managed);
        /// <summary>false in Web mode: the app is the user's own, reads only re-attach (no launch, no restart). Never true under `NeverManaged`.</summary>
        public bool Managed { get { return _managed && !NeverManaged; } set { _managed = value; } }
        private bool _managed = true;
        /// <summary>The host's word (dashboard `--unmanaged`): no mode makes the app managed. The VM's mode setter once turned a spike's
        /// dashboard managed, and it restarted the owner's Discord.</summary>
        public bool NeverManaged { get; set; }

        private static string N(AutomationElement e) { try { return e?.Name ?? ""; } catch { return ""; } }
        private static string Id(AutomationElement e) { try { return e?.AutomationId ?? ""; } catch { return ""; } }
        private static string Href(AutomationElement e) { try { return e != null && e.Patterns.Value.IsSupported ? (e.Patterns.Value.Pattern.Value.Value ?? "") : ""; } catch { return ""; } }
        private static bool? ToggleOf(AutomationElement e) { try { return e != null && e.Patterns.Toggle.IsSupported ? e.Patterns.Toggle.Pattern.ToggleState.Value != ToggleState.Off : (bool?)null; } catch { return null; } }
        private static int Num(string s) { var m = Regex.Match(AsciiDigits(s), @"[0-9]+"); int n; return m.Success && int.TryParse(m.Value, out n) ? n : 0; }
        /// <summary>A count with group separators (`1,234`): the separators go first, unlike `Num`; null without digits.</summary>
        private static int? Digits(string s) { var m = Regex.Match(Regex.Replace(AsciiDigits(s), @"[\s,.٬٫  ]", ""), @"[0-9]+"); return m.Success && int.TryParse(m.Value, out var v) ? v : (int?)null; }
        /// <summary>
        /// Every decimal digit as 0–9: `\d` matches Arabic-Indic digits (U+0660…) that `int.TryParse` refuses, so such a count read 0 (a reaction
        /// pill with it was dropped). Chromium formats numbers in `ar` with them by default (**spike**: not seen in Discord's labels yet).
        /// </summary>
        internal static string AsciiDigits(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var c = s.ToCharArray();
            for (var i = 0; i < c.Length; i++) if (c[i] > '9' && char.IsDigit(c[i])) c[i] = (char)('0' + (int)char.GetNumericValue(c[i]));
            return new string(c);
        }
        /// <summary>Chromium exposes an &lt;img&gt;'s src as the Image element's Value (same as links). Spike: verify on Discord.</summary>
        private string ImageUrlOf(AutomationElement scope)
        {
            try
            {
                var img = scope?.FindFirstDescendant(_cf.ByControlType(ControlType.Image));
                var v = Href(img);
                if (string.IsNullOrEmpty(v)) { try { v = img?.HelpText ?? ""; } catch { } }
                return Bigger(v);
            }
            catch { return ""; }
        }
        private static string IdFromUrl(string url, string segment) { var m = Regex.Match(url ?? "", segment + @"/(\d+)/"); return m.Success ? m.Groups[1].Value : null; }
        /// <summary>An image address at the size the views draw (Discord's 32/40/80 px sizes → 256); "" for anything not http.</summary>
        private static string Bigger(string v) => v.StartsWith("http") ? v.Replace("size=32", "size=256").Replace("size=40", "size=256").Replace("size=80", "size=256") : "";
        /// <summary>A link's path; a relative href as it is.</summary>
        private static string PathOf(string href) => MediaUrls.PathOf(href) ?? href;
        private static string TextOf(AutomationElement e)
        {
            if (e == null) return "";
            var sb = new StringBuilder();
            try { foreach (var t in e.FindAllDescendants(new ConditionFactory(new UIA3PropertyLibrary()).ByControlType(ControlType.Text))) sb.Append(N(t)); } catch { }
            var s = sb.ToString().Trim();
            return s.Length > 0 ? s : N(e);
        }
        private AutomationElement[] Links() { try { return Ready() ? _win.FindAllDescendants(_cf.ByControlType(ControlType.Hyperlink)) : new AutomationElement[0]; } catch { return new AutomationElement[0]; } }

        private AutomationElement FindButton(string action, AutomationElement scope = null)
        {
            if (!Ready()) return null;
            List<string> labels; if (!_words.TryGetValue(action, out labels)) return null;
            var root = scope ?? _win; if (labels.Count == 0) return null;
            // all labels in one search (they are one control's states and translations): two whole-tree searches per missed label cost ~90 ms
            // for "disconnect" outside a call. A Button first, else any element with one of the names, as before.
            ConditionBase Any(Func<string, ConditionBase> c) => labels.Count == 1 ? c(labels[0]) : new OrCondition(labels.Select(c).ToArray());
            var el = root.FindFirstDescendant(Any(l => _cf.ByName(l).And(_cf.ByControlType(ControlType.Button)))) ?? root.FindFirstDescendant(Any(l => _cf.ByName(l)));
            if (el != null) return el;
            return null;
        }

        /// <summary>
        /// Press, then wait for `done` (what Discord shows once the press took effect; null = nothing to wait for). In the ghost it is read while
        /// still shown: hidden again sooner, a frozen tree keeps the old state for the next poll.
        /// </summary>
        private bool Press(AutomationElement el, string what, Func<bool> done = null, int doneMs = 1500)
        {
            if (el == null) { Log?.Invoke(what + ": not found"); return false; }
            var h = MainHwnd();
            if (h != IntPtr.Zero && !DiscordInFront(h)) return GhostClick(() => el, what, done, doneMs);   // a UIA action would take the foreground (DesktopDiscord.Ghost)
            try
            {
                if (el.Patterns.Invoke.IsSupported) el.Patterns.Invoke.Pattern.Invoke();
                else if (el.Patterns.Toggle.IsSupported) el.Patterns.Toggle.Pattern.Toggle();
                else if (el.Patterns.SelectionItem.IsSupported) el.Patterns.SelectionItem.Pattern.Select();
                else return GhostClick(() => el, what, done, doneMs);   // no pattern (a DM's reaction pill is a Group): the posted click; FlaUI Click() moves the real mouse (owner's rule: never)
                if (done != null && !WaitFor(done, doneMs)) { Log?.Invoke($"{what}: pressed, no change seen within {doneMs} ms"); return false; }
                Log?.Invoke(what + ": ok"); return true;
            }
            catch (Exception ex) { Log?.Invoke(what + ": " + ex.Message); return false; }
        }

        /// <summary>A CSS-module class token (`name_hash`) by its module name: structural, language-free.</summary>
        private static bool HasClass(AutomationElement e, string prefix)
        {
            string cls; try { cls = e?.Properties.ClassName.ValueOrDefault ?? ""; } catch { return false; }
            return HasClass(cls, prefix);
        }
        /// <remarks>
        /// Two token formats, both tiers. Until 2026-11 Discord's modules were `name_&lt;6 hex&gt;` or `name__&lt;5 hex&gt;`, and a `name__` hook picked the
        /// second kind (`wrapper__6e9f8` = the server button, `wrapper_cc5dd2` = its outer box). Since then every module is `name_&lt;6 chars of
        /// [A-Za-z0-9_-]&gt;` (`wrapper_JJ-hgR`, `guildTooltipWrapper__-eZlF` = hash "_-eZlF"): a `name__` hook also takes such a token — the
        /// same module or another of that name, so ambiguous names keep a structural rule at their call site (`ServerWrapper`).
        /// </remarks>
        internal static bool HasClass(string cls, string prefix)
        {
            var tokens = (cls ?? "").Split(' ');
            foreach (var t in tokens) if (t.StartsWith(prefix, StringComparison.Ordinal)) return true;
            if (!prefix.EndsWith("__", StringComparison.Ordinal)) return false;
            var name = prefix.Substring(0, prefix.Length - 1);
            foreach (var t in tokens) if (t.Length == name.Length + 6 && t.StartsWith(name, StringComparison.Ordinal) && NewHashed(t, tokens)) return true;
            return false;
        }
        /// <summary>A token in the newer format: its 6-character hash, or another token on the element, holds a character no hex hash has.</summary>
        private static bool NewHashed(string token, string[] tokens)
        {
            bool Hex(char c) => c >= '0' && c <= '9' || c >= 'a' && c <= 'f';
            bool New(string t)
            {   // old: 6 hex, or "_" + 5 hex (a `name__` token's tail)
                if (t.Length < 7) return false; var h = t.Substring(t.Length - 6);
                if (h.All(Hex) || h[0] == '_' && h.Skip(1).All(Hex)) return false;
                return h.All(c => c < 128 && (char.IsLetterOrDigit(c) || c == '_' || c == '-'));
            }
            return New(token) || tokens.Any(t => t.IndexOf('_') > 0 && New(t));
        }
        /// <summary>A whole class token (`mention`, `channelMention`: global classes, no module hash).</summary>
        private static bool HasToken(string cls, string token) => (cls ?? "").Split(' ').Contains(token);
        private static bool HasAncestor(AutomationElement el, Func<AutomationElement, bool> test)
        {
            for (var p = el?.Parent; p != null; p = p.Parent) { if (test(p)) return true; if (p.ControlType == ControlType.Window) break; }
            return false;
        }
        /// <summary>
        /// The logged-in account from the user panel's account box (`accountPopoutButtonWrapper_`): its Texts in order are display name, handle,
        /// status, custom status. Returns (display name, handle); handle is the unique one. Without the box: the Group holding the gear's
        /// three buttons (the word path).
        /// </summary>
        public Tuple<string, string> Account()
        {
            if (!Ready()) return null;
            try
            {
                var box = AccountBox(); List<string> texts = null;
                if (box != null) texts = box.FindAllDescendants(_cf.ByControlType(ControlType.Text)).Select(N).Where(t => t.Length > 0).ToList();
                if (texts == null || texts.Count == 0)
                {
                    var gear = Word("settings"); if (gear == null) return null;
                    var panel = gear.Parent; for (var i = 0; i < 3 && panel != null && panel.FindAllChildren().Count(c => c.ControlType == ControlType.Button) < 3; i++) panel = panel.Parent;
                    texts = panel?.FindAllChildren().Where(c => c.ControlType == ControlType.Text).Select(N).Where(t => t.Length > 0).ToList();
                }
                return texts == null || texts.Count == 0 ? null : Tuple.Create(texts[0], texts.Count > 1 ? texts[1] : texts[0]);
            }
            catch (Exception ex) { Log?.Invoke("desktop account: " + ex.Message); return null; }
        }

        public ComposerState Composer()
        {
            if (!Ready()) return new ComposerState { Reason = "no-composer" };
            try
            {
                var ed = _win.FindAllDescendants(_cf.ByControlType(ControlType.Edit)).LastOrDefault();   // the message box is the last editable in the main area
                if (ed == null) return new ComposerState { Reason = "no-composer" };
                var enabled = true; try { enabled = ed.IsEnabled; } catch { }
                var ro = false; try { ro = ed.Patterns.Value.IsSupported && ed.Patterns.Value.Pattern.IsReadOnly.Value; } catch { }
                var cs = ComposerOf(N(ed), enabled, ro);
                ReadTyping(ed, cs);
                return cs;
            }
            catch (Exception ex) { Log?.Invoke("composer: " + ex.Message); return new ComposerState { Reason = "error" }; }
        }
        private ComposerState ComposerOf(string placeholder, bool enabled, bool ro) =>
            new ComposerState { Present = true, Editable = enabled && !ro, Reason = enabled && !ro ? "ok" : "disabled", Placeholder = placeholder, PageLanguage = Locale };
        /// <summary>
        /// `Composer()` over a recorded window: the last Edit (control view, as FindAllDescendants), typing from its `form_` raw ancestor. The
        /// tree records neither IsEnabled nor ValuePattern.IsReadOnly: the box reads as enabled and writable.
        /// </summary>
        internal ComposerState ParseComposer(Node root)
        {
            var ed = root?.Desc().LastOrDefault(x => x.Type == ControlType.Edit);
            if (ed == null) return new ComposerState { Reason = "no-composer" };
            var cs = ComposerOf(ed.Name, true, false);
            TypingOf(ComposerForm(root, ed), cs);
            return cs;
        }
        /// <summary>`ReadTyping`'s climb in a recorded tree: the first raw ancestor with `form_` among the nearest 12, else the 13th (live climbs
        /// past the window too; the recorded tree ends there: null).</summary>
        private static Node ComposerForm(Node root, Node ed)
        {
            var i = 0;
            foreach (var a in Ancestors(root, ed)) if (i++ == 12 || a.Has("form_")) return a;
            return null;
        }
        /// <summary>
        /// Discord's typing announcer, the web's rule: the `announcer_` node inside the composer's `form_` ancestor (the visible `typing_` box is
        /// aria-hidden); names = its `strong` nodes (UIA: a nameless Text holding the name's Text; the static text around them has no children). The sentence is
        /// localized and never read.
        /// </summary>
        private void ReadTyping(AutomationElement ed, ComposerState cs)
        {
            var w = _uia.TreeWalkerFactory.GetRawViewWalker();
            var form = w.GetParent(ed);
            for (var i = 0; i < 12 && form != null && !HasClass(form, "form_"); i++) form = w.GetParent(form);
            TypingOf(form == null ? null : SnapOf(form), cs);
        }
        /// <summary>Typing names from the composer's `form_` node (null: none).</summary>
        private static void TypingOf(Node form, ComposerState cs)
        {
            var t = form == null ? null : RawFirst(form, n => n.Has("announcer_"));
            if (t == null) return;
            // a strong = a nameless Text whose child Text holds the name
            cs.Typing = RawAll(t).Where(n => n.Type == ControlType.Text && n.Raw.Any(k => k.Type == ControlType.Text)).Select(n => string.Concat(n.Raw.Select(k => k.Name)).Trim()).Where(s => s.Length > 0).ToList();
            cs.SomeoneTyping = cs.Typing.Count > 0 || RawAll(t).Any(n => n.Type == ControlType.Text && n.Name.Trim().Length > 0);
        }
        // UIA ValuePattern.SetValue on the composer activates Discord's window every time (visible → foreground; minimized → its "Chrome Legacy
        // Window"). Posted WM_CHAR is taken once a posted click has given the composer DOM focus (DesktopDiscord.Input).


        public void Dispose() { try { KeepLive(false); } catch { } StopForegroundHook(); StopWatchingChanges(); try { _uia?.Dispose(); } catch { } }
    }
}
