using System;
using System.Collections.Generic;
using System.Linq;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>
    /// Your own Mute and User Volume of one person (call tile or voice-channel occupant), through their right-click menu: `#user-context` >
    /// `user-context-mute` (check item) and `user-context-user-volume` holding a Slider (RangeValue 0–200, the plugin shows half). Same
    /// ids as the web tier; neither item on your own row.
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        internal const string UserMuteItem = "user-context-mute", UserVolumeItem = "user-context-user-volume";

        /// <param name="room">the voice room whose row lists them: scrolled into the tree when they are not rendered</param>
        public UserVoiceState UserVoice(string name, bool? mute, int? volume, string room = null) => WithShown("desktop user voice", (UserVoiceState)null, (h, ghost) =>
        {
            var people = PeopleNamed(name);
            if (people.Count == 0 && room != null && (VoiceRow(room) ?? Reveal(() => VoiceRow(room), "desktop reveal voice '" + room + "'")) != null) people = PeopleNamed(name);
            if (people.Count != 1) { Log?.Invoke($"desktop user voice: {people.Count} people named so"); return null; }
            var item = OpenMenuOn(h, people[0], id => id == UserVolumeItem); if (item == null) return null;
            try
            {
                var slider = item.FindFirstDescendant(_cf.ByControlType(ControlType.Slider));
                Func<double?> read = () => { try { return slider?.Patterns.RangeValue.Pattern.Value.Value; } catch { return null; } };
                Func<bool?> muted = () => MuteState(OpenMenu()?.FindFirstDescendant(_cf.ByAutomationId(UserMuteItem)));
                if (muted() == null)
                    Log?.Invoke("desktop user voice: no mute state; menu " + string.Join(" ", OpenMenu()?.FindAllDescendants().Select(e => Id(e)).Where(i => i.StartsWith("user-context-")).Distinct()
                        .Select(i => { var e = OpenMenu().FindFirstDescendant(_cf.ByAutomationId(i)); return i + "/" + e?.ControlType + (e != null && e.Patterns.Toggle.IsSupported ? "+toggle" : ""); }) ?? new string[0]));   // ids and control types only (language-free): what to hook when Discord renames the item
                if (volume != null && slider != null) SetSlider(h, item, slider, volume.Value, "desktop user volume");
                if (mute != null && muted() is bool was && was != mute.Value)
                {   // a click on the check item flips it; the menu stays open
                    var m = OpenMenu()?.FindFirstDescendant(_cf.ByAutomationId(UserMuteItem));
                    if (m != null && PostClick(h, m, "desktop user mute")) WaitFor(() => muted() == mute.Value, 800);
                }
                var v = read(); var on = muted();
                if (on == null && v == null) return null;
                return new UserVoiceState { Muted = on == true, Volume = v == null ? (int?)null : Percent(slider, v.Value) };
            }
            finally { CloseMenu(h); }
        });

        /// <summary>
        /// The Slider in menu `item` moved to `percent` of its range (RangeValue read back). The track's ends are padded (asked 10 of 100, a click
        /// at 0.1 landed on 8) and a second click that near lands on the thumb (nothing moves): the click focuses the slider, posted arrow keys
        /// close the rest, one read per key.
        /// </summary>
        private void SetSlider(IntPtr h, AutomationElement item, AutomationElement slider, int percent, string what)
        {
            Func<double?> read = () => { try { return slider?.Patterns.RangeValue.Pattern.Value.Value; } catch { return null; } };
            double min = 0, max = 200; try { min = slider.Patterns.RangeValue.Pattern.Minimum.Value; max = slider.Patterns.RangeValue.Pattern.Maximum.Value; } catch { }
            var track = item.FindAllDescendants(_cf.ByControlType(ControlType.Group)).FirstOrDefault(g => HasClass(g, "slider_"));
            var f = Math.Max(0, Math.Min(1, percent / 100.0)); var target = min + f * (max - min);
            if (track == null) { Log?.Invoke(what + ": no slider track"); return; }
            var r = track.BoundingRectangle;
            var tol = (max - min) / 400;   // keys step 1 of 200: reach it exactly
            if (!PostAt(h, (int)(r.X + r.Width * f), (int)(r.Y + r.Height / 2), false, what + " " + percent)) return;
            var before = read(); WaitFor(() => read() is double now && (Math.Abs(now - target) <= tol || now != before), 800);
            var first = read();
            var up = (first ?? target) < target;   // keys stop once past it: a key's step can be larger than the gap
            for (var i = 0; i < 40 && read() is double got && Math.Abs(got - target) > tol && got < target == up; i++)
            {
                PostKey(h, up ? VK_RIGHT : VK_LEFT);
                if (!WaitFor(() => read() != got, 400)) break;   // the key reached nothing: keep what the click gave
            }
            Log?.Invoke($"{what}: click at {f:0.000} → {first}, keys → {read()} (target {target}, {min}–{max})");
        }

        /// <summary>
        /// The person's menu already open, read as `UserVoice` reads it at its end, without opening, pressing or closing anything: what a recorded
        /// tree of that moment replays (`ParseUserVoice`). Null when no menu with User Volume is open.
        /// </summary>
        internal UserVoiceState OpenUserVoice()
        {
            if (!Ready()) return null;
            try
            {
                var item = OpenMenu()?.FindAllDescendants(_cf.ByControlType(ControlType.MenuItem)).FirstOrDefault(m => Id(m) == UserVolumeItem); if (item == null) return null;
                var slider = item.FindFirstDescendant(_cf.ByControlType(ControlType.Slider));
                double? v = null; try { v = slider?.Patterns.RangeValue.Pattern.Value.Value; } catch { }
                var on = MuteState(OpenMenu()?.FindFirstDescendant(_cf.ByAutomationId(UserMuteItem)));
                if (on == null && v == null) return null;
                return new UserVoiceState { Muted = on == true, Volume = v == null ? (int?)null : Percent(slider, v.Value) };
            }
            catch (Exception ex) { Log?.Invoke("desktop open user voice: " + ex.Message); return null; }
        }
        /// <summary>
        /// `OpenUserVoice` over a recorded tree (control view). Volume stays null: the tree holds no RangeValue. Muted = the item's Toggle state
        /// (the tree's Toggle falls back to aria-pressed, the live read to aria-checked).
        /// </summary>
        internal static UserVoiceState ParseUserVoice(Node root)
        {
            var menu = LocateUserMenu(root);
            if (menu?.First(n => n.Type == ControlType.MenuItem && n.Id == UserVolumeItem) == null) return null;
            var on = menu.First(n => n.Id == UserMuteItem)?.Toggle;
            return on == null ? null : new UserVoiceState { Muted = on == true };
        }
        /// <summary>`OpenMenu()` in a recorded tree: the first Menu, control view.</summary>
        private static Node LocateUserMenu(Node root) => root.First(n => n.Type == ControlType.Menu);

        /// <summary>The check item's state: Toggle pattern, else ARIA checked in the item's properties (**spike**: which one Chromium exposes here).</summary>
        private static bool? MuteState(AutomationElement e)
        {
            if (e == null) return null;
            var t = ToggleOf(e); if (t != null) return t;
            try { var aria = e.Properties.AriaProperties.ValueOrDefault ?? ""; if (aria.Contains("checked=true")) return true; if (aria.Contains("checked=false")) return false; } catch { }
            return null;
        }

        /// <summary>
        /// The Buttons "&lt;name&gt;[, State]" Discord draws for this person: call tiles (`participant_` ListItems) and the sidebar's voice occupants
        /// (Buttons under `#channels` whose label is no channel row: voice rows end in their kind, categories carry ExpandCollapse). One exact name.
        /// </summary>
        /// <summary>
        /// An occupant Button's name from its `voiceUser_` group's `username_` Text (raw view), as the sidebar read (`OccupantName`): the label
        /// read "<name>, Muted by you" once you muted them, and the unmute found nobody. Null without that structure.
        /// </summary>
        private string LiveOccupantName(AutomationElement b)
        {
            try
            {
                var w = Raw; var person = w.GetParent(b); if (person == null || !HasClass(person, "voiceUser_")) return null;
                var box = RawFind(w, person, e => HasClass(e, "username_") || HasClass(e, "usernameSpeaking_"), 4); if (box == null) return null;
                var texts = new List<string>();
                void Collect(AutomationElement e, int depth) { for (var c = w.GetFirstChild(e); c != null; c = w.GetNextSibling(c)) { if (c.ControlType == ControlType.Text && N(c).Length > 0) texts.Add(N(c)); if (depth > 1) Collect(c, depth - 1); } }
                if (box.ControlType == ControlType.Text) texts.Add(N(box)); else Collect(box, 3);
                return NameFromTexts(texts, N(b));
            }
            catch { return null; }
        }
        private List<AutomationElement> PeopleNamed(string name)
        {
            var found = new List<AutomationElement>();
            try
            {
                List<AutomationElement> tiles;
                using (ClassRequest().Activate())
                    tiles = _win.FindAllDescendants(_cf.ByControlType(ControlType.ListItem)).Where(li => HasClass(li, "participant_")).ToList();
                foreach (var t in tiles) { var b = t.FindFirstDescendant(_cf.ByControlType(ControlType.Button)); if (b != null && TileUser(N(b), handle: true).Name == name) found.Add(b); }
                if (found.Count > 0) return found;   // a DM call view: the tiles are the people (the sidebar there is Home's)
                var side = _win.FindFirstDescendant(_cf.ByAutomationId("channels"));
                foreach (var b in side?.FindAllDescendants(_cf.ByControlType(ControlType.Button)) ?? new AutomationElement[0])
                {
                    var n = N(b); if (n.Length == 0 || HasClass(b, "link_") || b.Patterns.ExpandCollapse.IsSupported) continue;   // `link_` = a channel row, not a person
                    if ((LiveOccupantName(b) ?? TileUser(n).Name) == name) found.Add(b);
                }
            }
            catch (Exception ex) { Log?.Invoke("desktop user voice: " + ex.Message); }
            return found;
        }
    }
}
