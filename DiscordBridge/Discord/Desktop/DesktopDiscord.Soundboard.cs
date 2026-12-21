using System;
using System.Collections.Generic;
using System.Linq;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>
    /// Discord's soundboard picker (Scripts.Soundboard: same classes and ids), by posted input in one showing. Button: the call bar's
    /// `lookFilled_` Buttons with ExpandCollapse are [Camera, Soundboard] → the last. Picker: a `picker_` Window > Button `settingsClickArea_`
    /// (Soundboard Volume) + DataGrid `listWrapper_` holding, in document order, raw `sectionContainer_` Groups (Button `sectionHeader_` >
    /// Text `sectionTitle_`) and DataItem `soundRow_` rows > Group `soundButton_` > Button `#sound-&lt;id&gt;` "&lt;localized word&gt; &lt;emoji&gt; &lt;name&gt;"
    /// followed by a raw `hiddenVisually_` Group whose Text is the name. Rows are virtualized: paged by ScrollIntoView on the last rendered row.
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        public List<SoundInfo> Sounds() => WithShown("desktop sounds", (List<SoundInfo>)null, (h, ghost) =>
        {
            var opened = OpenSoundboard(h, "desktop sounds"); if (opened == null) return null;
            try
            {
                var list = new List<SoundInfo>(); var seen = new HashSet<string>(); string carry = null; var carryLocked = false;
                for (var page = 0; page < 60; page++)
                {
                    var grid = SoundGrid(); if (grid == null) return null;
                    var cells = ParseSoundGrid(SnapOf(grid), out var last, out var lastLocked);
                    SoundInfo.AddPage(list, seen, cells, ref carry, ref carryLocked, last, lastLocked);
                    if (!PageSounds(grid, "desktop sounds page")) break;
                }
                Log?.Invoke($"desktop sounds: {list.Count} cells in {list.Select(s => s.Section).Distinct().Count()} sections, {list.Count(s => s.Locked)} locked");
                return list;
            }
            finally { if (opened == true) Abort.Cleanup(() => CloseSoundboard(h)); }
        });

        public string PlaySound(SoundInfo sound) => WithShown("desktop sound", "not-shown", (h, ghost) =>
        {
            var id = sound?.Id; if (string.IsNullOrEmpty(id)) return "sound-not-found";
            if (SoundboardOf(CallBarExpand()) == null) return "not-in-voice";
            var opened = OpenSoundboard(h, "desktop sound"); if (opened == null) return "picker-not-open";
            try
            {
                AutomationElement cell = null;
                for (var page = 0; page < 60 && (cell = SoundCell(id)) == null; page++)
                    if (!PageSounds(SoundGrid(), "desktop sound page")) break;
                if (cell == null) { Log?.Invoke("desktop sound " + id + ": not in the picker"); return "sound-not-found"; }
                if (ParseSoundGrid(SnapOf(SoundGrid()), out _, out _).Any(s => s.Id == id && s.Locked)) return "sound-locked";
                var modals = Modals().Length;
                if (!PostClick(h, cell, "desktop sound " + id)) return "sound-not-found";
                // the sound's cells all take `playing_` (Frequently Used and Favorites repeat it): any of them, read fresh each time
                bool Playing() { try { return SoundGrid()?.FindAllDescendants(_cf.ByAutomationId("sound-" + id)).Any(c => { var b = Raw.GetParent(c); return b != null && HasClass(b, "playing_"); }) == true; } catch { return false; } }
                string done = null;
                WaitFor(() => (done = Playing() ? "ok(sound)" : Modals().Length > modals ? "sound-locked" : null) != null, 1500);
                if (done == "sound-locked") Escape(h, () => Modals().Length <= modals, "desktop sound offer", 1, 1000);   // a locked sound pressed: Discord's Nitro offer
                return done ?? "unconfirmed";
            }
            finally { if (opened == true) Abort.Cleanup(() => CloseSoundboard(h)); }
        });

        /// <summary>The picker's Soundboard Volume: its `settingsClickArea_` Button opens a Menu whose `user-context-user-volume` item holds a 0–100 Slider.</summary>
        public int? SoundboardVolume(int? set) => WithShown("desktop soundboard volume", (int?)null, (h, ghost) =>
        {
            var opened = OpenSoundboard(h, "desktop soundboard volume"); if (opened == null) return null;
            try
            {
                var button = SoundPicker()?.FindAllDescendants(_cf.ByControlType(ControlType.Button)).FirstOrDefault(b => HasClass(b, "settingsClickArea_"));
                if (button == null) { Log?.Invoke("desktop soundboard volume: no volume button"); return null; }
                AutomationElement item = null;
                if (!PostClick(h, button, "desktop soundboard volume button")
                    || !WaitFor(() => (item = OpenMenu()?.FindAllDescendants(_cf.ByControlType(ControlType.MenuItem)).FirstOrDefault(m => Id(m) == UserVolumeItem)) != null, 1500))
                { Log?.Invoke("desktop soundboard volume: no slider menu"); return null; }
                var slider = item.FindFirstDescendant(_cf.ByControlType(ControlType.Slider)); if (slider == null) return null;
                if (set != null) SetSlider(h, item, slider, set.Value, "desktop soundboard volume");
                double? v = null; try { v = slider.Patterns.RangeValue.Pattern.Value.Value; } catch { }
                return v == null ? (int?)null : Percent(slider, v.Value);
            }
            finally
            {
                CloseMenu(h);
                if (opened == true) Abort.Cleanup(() => CloseSoundboard(h));
            }
        });

        /// <summary>The call bar with each `lookFilled_` button's ExpandCollapse support read (CallBar caches classes only).</summary>
        private List<HeaderBtn> CallBarExpand()
        {
            var bar = CallBar(); foreach (var b in bar.Where(b => HasClass(b.Class, "lookFilled_"))) { try { b.Expand = b.El.Patterns.ExpandCollapse.IsSupported; } catch { } }
            return bar;
        }
        /// <summary>The soundboard button: the last of the `lookFilled_` buttons with ExpandCollapse (Camera is the first); null out of a call.</summary>
        internal static HeaderBtn SoundboardOf(List<HeaderBtn> bar)
        {
            var exp = bar.Where(b => HasClass(b.Class, "lookFilled_") && b.Expand).ToList();
            return exp.Count < 2 ? null : exp[exp.Count - 1];
        }
        /// <summary>The picker open: true = opened here, false = it was open, null = no soundboard button or it opened nothing.</summary>
        private bool? OpenSoundboard(IntPtr h, string what)
        {
            if (SoundGrid() != null) return false;
            var b = SoundboardOf(CallBarExpand());
            if (b == null) { Log?.Invoke(what + ": no soundboard button"); return null; }
            if (PostClick(h, b.El, what + " button") && WaitFor(() => SoundGrid() != null, 2000)) return true;
            Log?.Invoke(what + ": the soundboard button opened no picker"); return null;
        }
        private void CloseSoundboard(IntPtr h) { if (SoundGrid() != null) Escape(h, () => SoundGrid() == null, "desktop soundboard", 2, 1000); }

        /// <summary>The picker: a `picker_` Window holding the `listWrapper_` DataGrid.</summary>
        private AutomationElement SoundPicker()
        {
            try
            {
                using (ClassRequest().Activate())
                    return _win.FindAllDescendants(_cf.ByControlType(ControlType.Window)).FirstOrDefault(w => HasClass(w, "picker_") && w.FindAllDescendants(_cf.ByControlType(ControlType.DataGrid)).Any(g => HasClass(g, "listWrapper_")));
            }
            catch { return null; }
        }
        private AutomationElement SoundGrid()
        {
            try { return SoundPicker()?.FindAllDescendants(_cf.ByControlType(ControlType.DataGrid)).FirstOrDefault(g => HasClass(g, "listWrapper_")); }
            catch { return null; }
        }
        /// <summary>
        /// One page down: the last rendered row or section header (a header at the grid's bottom edge renders its rows only once scrolled in)
        /// scrolled into view; false at the scroller's end or when that brought nothing new.
        /// </summary>
        private bool PageSounds(AutomationElement grid, string what)
        {
            var last = LastSoundItem(grid); if (last == null || ScrollEdges(last).end == true) return false;
            var was = N(last) + "|" + last.BoundingRectangle.Y;
            if (!ScrollTo(last, what)) return false;
            return WaitFor(() => { var now = LastSoundItem(SoundGrid()); return now != null && N(now) + "|" + now.BoundingRectangle.Y != was; }, 600);
        }
        private AutomationElement LastSoundItem(AutomationElement grid)
        {
            try { return grid?.FindAllDescendants(_cf.ByControlType(ControlType.DataItem).Or(_cf.ByControlType(ControlType.Button))).LastOrDefault(e => HasClass(e, "soundRow_") || HasClass(e, "sectionHeader_")); }
            catch { return null; }
        }
        private AutomationElement SoundCell(string id)
        {
            try { return SoundGrid()?.FindFirstDescendant(_cf.ByAutomationId("sound-" + id)); }
            catch { return null; }
        }

        /// <summary>
        /// The rendered cells of a picker grid snapshot in document order, each with the last section header before it (none before the first:
        /// `Section` null, `SoundInfo.AddPage`); `section`/`locked` = the last header seen.
        /// </summary>
        internal static List<SoundInfo> ParseSoundGrid(Node grid, out string section, out bool locked)
        {
            var list = new List<SoundInfo>(); section = null; locked = false; if (grid == null) return list;
            foreach (var n in RawAll(grid))
            {
                if (n.Has("sectionContainer_"))
                {
                    section = RawFirst(n, x => x.Has("sectionTitle_"))?.Name ?? "";
                    locked = n.Has("sectionContainerNitroLocked_");
                    continue;
                }
                if (n.Type != ControlType.DataItem || !n.Has("soundRow_")) continue;
                var rowLocked = locked || n.Has("soundRowNitroLocked_");
                for (var i = 0; i < n.Raw.Count; i++)
                {
                    var c = n.Raw[i]; if (!c.Has("soundButton_") || c.Has("soundAddButton_")) continue;
                    var b = RawFirst(c, x => x.Type == ControlType.Button && x.Id.StartsWith("sound-")); if (b == null) continue;
                    // the cell's description (the name alone) is the raw `hiddenVisually_` Group right after it
                    var d = i + 1 < n.Raw.Count && n.Raw[i + 1].Has("hiddenVisually_") ? n.Raw[i + 1] : null;
                    var name = d == null ? "" : (RawFirst(d, x => x.Type == ControlType.Text && x.Name.Length > 0)?.Name ?? d.Name ?? "").Trim();
                    list.Add(new SoundInfo { Id = b.Id.Substring(6), Name = name, Emoji = EmojiBefore(b.Name, name), Section = section, Locked = rowLocked });
                }
            }
            return list;
        }
        /// <summary>The label "&lt;localized word(s)&gt; &lt;emoji&gt; &lt;name&gt;": the token right before the name when it holds no letter or digit, else none.</summary>
        internal static string EmojiBefore(string label, string name)
        {
            label = (label ?? "").Trim(); if (name.Length == 0 || !label.EndsWith(name, StringComparison.Ordinal)) return null;
            var head = label.Substring(0, label.Length - name.Length).TrimEnd(); var cut = head.LastIndexOf(' ');
            var token = cut < 0 ? null : head.Substring(cut + 1);
            return string.IsNullOrEmpty(token) || token.Any(char.IsLetterOrDigit) ? null : token;
        }
        /// <summary>The open picker's rendered cells, nothing pressed or scrolled (the replay reader `soundgrid`); null without the picker.</summary>
        internal List<SoundInfo> SoundGridShown()
        {
            if (!Ready()) return null;
            var grid = SoundGrid(); if (grid == null) return null;
            return Headed(ParseSoundGrid(SnapOf(grid), out _, out _));
        }
        /// <summary>`SoundGridShown` over a recorded tree.</summary>
        internal static List<SoundInfo> SoundGridIn(Node root)
        {
            var picker = RawAll(root).FirstOrDefault(n => n.Type == ControlType.Window && n.Has("picker_") && RawAll(n).Any(x => x.Type == ControlType.DataGrid && x.Has("listWrapper_")));
            var grid = picker == null ? null : RawFirst(picker, x => x.Type == ControlType.DataGrid && x.Has("listWrapper_"));
            if (grid == null) return null;
            return Headed(ParseSoundGrid(grid, out _, out _));
        }
        private static List<SoundInfo> Headed(List<SoundInfo> cells) { foreach (var c in cells.Where(c => c.Section == null)) c.Section = ""; return cells; }
    }
}
