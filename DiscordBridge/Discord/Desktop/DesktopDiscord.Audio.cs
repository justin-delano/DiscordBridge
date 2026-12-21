using System;
using System.Collections.Generic;
using System.Linq;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>
    /// The app's own devices and mic level through the user panel's context menus (posted right-click on the mute / deafen switch), by the same
    /// ids as the web tier: `#audio-device-context` > `…-<audioinput|audiooutput>-devices` (ArrowDown opens its submenu) > RadioButtons
    /// `…-devices--<device id>` (SelectionItem = the current one) and `…-<input|output>` holding a Slider (RangeValue).
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        public List<DeviceInfo> Devices(DeviceKind kind, string pick)
        {
            if (kind == DeviceKind.Camera) return Cameras(pick);   // the camera picker lives in settings, not in these menus
            return WithShown("desktop devices", new List<DeviceInfo>(), (h, ghost) =>
            {
                var parent = AudioMenuItem(h, kind == DeviceKind.Input, DevicesId(kind)); if (parent == null) return new List<DeviceInfo>();
                try
                {
                    var radios = Radios(h, parent, kind);
                    var list = radios.Select(r => new DeviceInfo { Kind = kind, Name = N(r), Selected = IsSelected(r), Id = DeviceId(r) }).ToList();
                    if (pick != null)
                    {
                        var t = radios.FirstOrDefault(r => N(r) == pick);
                        if (t == null) Log?.Invoke("device not listed: " + pick);
                        else if (PostClick(h, t, "desktop device " + pick)) { WaitFor(() => OpenMenu() == null, 800); foreach (var d in list) d.Selected = d.Name == pick; }
                    }
                    return list;
                }
                finally { CloseMenu(h); }
            });
        }

        /// <summary>A switch's menu once: the level slider is in it from the start, the device list behind its submenu (5 ghosts → 2 for the sidebar).</summary>
        public AudioMenu[] Audio() => WithShown("desktop audio menus", new[] { new AudioMenu(), new AudioMenu() }, (h, ghost) =>
        {
            // the deafen right-click replaces the open mute menu (no close animation between: input 0.6 s, output + the one close 1.6 s)
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var a = ReadAudioMenu(h, false, close: false); var t1 = sw.ElapsedMilliseconds;
            var b = ReadAudioMenu(h, true, close: true);
            Log?.Invoke($"desktop audio menus: input {t1} ms ({a.Devices.Count}), output {sw.ElapsedMilliseconds - t1} ms ({b.Devices.Count})");
            return new[] { a, b };
        });

        private AudioMenu ReadAudioMenu(IntPtr h, bool output, bool close = true)
        {
            var kind = output ? DeviceKind.Output : DeviceKind.Input;
            var parent = AudioMenuItem(h, !output, DevicesId(kind)); if (parent == null) return new AudioMenu();
            try
            {
                var slider = _win.FindFirstDescendant(_cf.ByAutomationId(output ? "audio-device-context-output" : "audio-device-context-input"))?.FindFirstDescendant(_cf.ByControlType(ControlType.Slider));
                int? level = null; try { if (slider != null) level = Percent(slider, slider.Patterns.RangeValue.Pattern.Value.Value); } catch { }
                var devices = Radios(h, parent, kind).Select(r => new DeviceInfo { Kind = kind, Name = N(r), Selected = IsSelected(r), Id = DeviceId(r) }).ToList();
                return new AudioMenu { Devices = devices, Level = level };
            }
            finally { if (close || Abort.Requested) CloseMenu(h); }   // a cut read closes the menu it leaves open for the next one; ~0.45 s of Discord's close animation: a menu left in a tree that freezes hides the page (Actions.CloseMenu)
        }

        /// <summary>
        /// Settings → Voice &amp; Video → the camera picker, posted clicks in one showing. Desktop settings rows are Hyperlinks named by locale only (no
        /// id/href in UIA): the row = the `item_` Hyperlink named as the pack's `voice_and_video_panel` (TODO: order in `sectionList_` + the
        /// `cameraWrapper_` check, or the call bar's camera menu). The picker = the first select Button (`container_`) after the camera section's
        /// `cameraWrapper_` Group (Test Video); the Text named as the pack's `camera_selection_setting` only when no such Group is shown.
        /// </summary>
        private List<DeviceInfo> Cameras(string pick) => WithShown("desktop cameras", new List<DeviceInfo>(), (h, ghost) =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew(); var steps = new List<string>(); void Step(string n) => steps.Add(n + " " + sw.ElapsedMilliseconds);
            var gear = SettingsGear(); if (gear == null) { Log?.Invoke("desktop cameras: no settings button"); return new List<DeviceInfo>(); }
            if (!PostClick(h, gear, "desktop settings")) return new List<DeviceInfo>();
            Step("gear");
            List<AutomationElement> options = null;
            try
            {
                var rowName = _settingsRows["voice_and_video_panel"];
                var row = Settled(() => _win.FindFirstDescendant(_cf.ByControlType(ControlType.Hyperlink).And(_cf.ByName(rowName))), 2000);
                if (row == null || !PostClick(h, row, "desktop settings voice")) { Log?.Invoke("desktop cameras: no row " + rowName); return new List<DeviceInfo>(); }
                Step("row");
                var label = _settingsFields["camera_selection_setting"];
                AutomationElement Picker()
                {
                    AutomationElement cam; List<AutomationElement> selects;
                    using (ClassRequest().Activate())
                    {
                        cam = _win.FindAllDescendants(_cf.ByControlType(ControlType.Group)).FirstOrDefault(g => HasClass(g, "cameraWrapper_"));
                        selects = _win.FindAllDescendants(_cf.ByControlType(ControlType.Button)).Where(b => HasClass(b, "container_")).ToList();
                    }
                    if (cam != null)
                    {   // the camera section (Test Video, `cameraWrapper_`) then its select: the first `container_` Button below the section's top
                        var top = Cached(() => cam.BoundingRectangle.Top, int.MaxValue);
                        var pick = selects.FirstOrDefault(b => Cached(() => b.BoundingRectangle.Top, int.MinValue) >= top);
                        if (pick != null) return pick;
                    }
                    var seen = false;
                    foreach (var e in _win.FindAllDescendants(_cf.ByControlType(ControlType.Text).Or(_cf.ByControlType(ControlType.Button))))
                    {
                        if (e.ControlType == ControlType.Text) { if (N(e) == label) seen = true; }
                        else if (seen && HasClass(e, "container_")) { WordFallback("camera_selection_setting"); return e; }
                    }
                    return null;
                }
                // found once: PostClick waits for its center to hold still (Settled re-ran this whole-window search ×3, ~1.2 s)
                AutomationElement picker = null; WaitFor(() => (picker = Picker()) != null, 2500); Step("found");
                if (picker == null || !PostClick(h, picker, "desktop camera picker")) { Log?.Invoke("desktop cameras: no picker after '" + label + "'"); return new List<DeviceInfo>(); }
                WaitFor(() => (options = _win.FindAllDescendants(_cf.ByControlType(ControlType.ListItem)).Where(o => o.Patterns.SelectionItem.IsSupported).ToList()).Count > 0, 1500);
                options = options ?? new List<AutomationElement>(); Step("options");
                var list = options.Select(o => new DeviceInfo { Kind = DeviceKind.Camera, Name = N(o), Selected = IsSelected(o) }).ToList();
                Log?.Invoke($"desktop cameras: {list.Count} [{string.Join(" | ", list.Select(d => (d.Selected ? "*" : "") + d.Name))}]");
                if (pick != null)
                {
                    var t = options.FirstOrDefault(o => N(o) == pick);
                    if (t == null) Log?.Invoke("camera not listed: " + pick);
                    else if (PostClick(h, t, "desktop camera " + pick)) foreach (var d in list) d.Selected = d.Name == pick;
                }
                return list;
            }
            finally
            {   // listbox (if open), then settings; done when the settings sidebar is gone (a settings layer left in a frozen tree hides the page)
                Abort.Cleanup(() =>
                {   // the first Escape closes only the listbox: wait for its options to go, not for the settings rows
                    if (options?.Count > 0) Escape(h, () => { try { return options[0].BoundingRectangle.Width == 0; } catch { return true; } }, "desktop camera list", 1, 500);
                    Escape(h, () => !SettingsShown(), "desktop settings", 3, 1000);
                });
                Step("closed"); Log?.Invoke("desktop cameras: " + string.Join(", ", steps) + " ms");
            }
        });

        private static string DeviceId(AutomationElement radio) => DeviceIdOf(radio.Properties.AutomationId.ValueOrDefault ?? "");
        private static string DeviceIdOf(string automationId) { var i = automationId.IndexOf("-devices--", StringComparison.Ordinal); return i < 0 ? null : automationId.Substring(i + 10); }

        /// <summary>
        /// The audio menu already open (the mute or the deafen switch's), read without opening, pressing or closing anything: what a recorded
        /// tree of that moment replays (`ParseAudioMenu`). Devices only while its devices submenu shows; null when no audio menu is open.
        /// </summary>
        internal AudioMenu OpenAudioMenu()
        {
            if (!Ready()) return null;
            try
            {
                var menu = _win.FindFirstDescendant(_cf.ByAutomationId(AudioMenuId)); if (menu == null) return null;
                var kind = menu.FindFirstDescendant(_cf.ByAutomationId(DevicesId(DeviceKind.Output)).Or(_cf.ByAutomationId(LevelId(DeviceKind.Output)))) != null ? DeviceKind.Output
                         : menu.FindFirstDescendant(_cf.ByAutomationId(DevicesId(DeviceKind.Input)).Or(_cf.ByAutomationId(LevelId(DeviceKind.Input)))) != null ? DeviceKind.Input : (DeviceKind?)null;
                if (kind == null) return null;
                var prefix = DevicesId(kind.Value) + "--";
                var devices = _win.FindAllDescendants(_cf.ByControlType(ControlType.RadioButton)).Where(r => Id(r).StartsWith(prefix)).Select(r => new DeviceInfo { Kind = kind.Value, Name = N(r), Selected = IsSelected(r), Id = DeviceId(r) }).ToList();
                var slider = _win.FindFirstDescendant(_cf.ByAutomationId(LevelId(kind.Value)))?.FindFirstDescendant(_cf.ByControlType(ControlType.Slider));
                int? level = null; try { if (slider != null) level = Percent(slider, slider.Patterns.RangeValue.Pattern.Value.Value); } catch { }
                return new AudioMenu { Devices = devices, Level = level };
            }
            catch (Exception ex) { Log?.Invoke("desktop open audio menu: " + ex.Message); return null; }
        }
        /// <summary>
        /// `OpenAudioMenu` over a recorded tree (control view, as its live searches). Level stays null: the tree holds no RangeValue (the
        /// snapshot request reads Value, Toggle, ExpandCollapse and SelectionItem only).
        /// </summary>
        internal static AudioMenu ParseAudioMenu(Node root)
        {
            var menu = LocateAudioMenu(root); if (menu == null) return null;
            bool Holds(DeviceKind k) => menu.First(n => n.Id == DevicesId(k) || n.Id == LevelId(k)) != null;
            var kind = Holds(DeviceKind.Output) ? DeviceKind.Output : Holds(DeviceKind.Input) ? DeviceKind.Input : (DeviceKind?)null;
            if (kind == null) return null;
            var prefix = DevicesId(kind.Value) + "--";
            return new AudioMenu { Devices = root.Desc().Where(n => n.Type == ControlType.RadioButton && n.Id.StartsWith(prefix)).Select(n => new DeviceInfo { Kind = kind.Value, Name = n.Name, Selected = n.Picked == true, Id = DeviceIdOf(n.Id) }).ToList() };
        }
        /// <summary>`#audio-device-context` in a recorded tree, control view as `FindFirstDescendant` searches.</summary>
        private static Node LocateAudioMenu(Node root) => root.First(n => n.Id == AudioMenuId);
        private const string AudioMenuId = "audio-device-context";
        private static string LevelId(DeviceKind kind) => kind == DeviceKind.Input ? "audio-device-context-input" : "audio-device-context-output";
        private static string DevicesId(DeviceKind kind) => "audio-device-context-" + (kind == DeviceKind.Input ? "audioinput" : "audiooutput") + "-devices";
        /// <summary>
        /// The devices submenu by keyboard: ArrowDown focuses the menu's items in order and Discord opens the focused item's submenu. A posted
        /// hover or click opens it only while the real cursor is over Discord: with Discord visible, Chromium's mouse-leave tracking closes it at once.
        /// </summary>
        private List<AutomationElement> Radios(IntPtr h, AutomationElement parent, DeviceKind kind)
        {
            var items = OpenMenu()?.FindAllDescendants(_cf.ByControlType(ControlType.MenuItem)).Select(Id).ToList() ?? new List<string>();
            var at = items.IndexOf(Id(parent)); if (at < 0) { Log?.Invoke("desktop devices: " + Id(parent) + " not in the open menu"); return new List<AutomationElement>(); }
            for (var i = 0; i <= at; i++) PostKey(h, VK_DOWN);
            var prefix = DevicesId(kind) + "--"; List<AutomationElement> radios = null;
            if (!WaitFor(() => (radios = _win.FindAllDescendants(_cf.ByControlType(ControlType.RadioButton)).Where(r => Id(r).StartsWith(prefix)).ToList()).Count > 0, 1500))
                Log?.Invoke("desktop devices: no submenu after " + (at + 1) + " × ArrowDown");
            return radios ?? new List<AutomationElement>();
        }

        /// <summary>Levels are 0–100 everywhere (owner): a percent of the slider's own range — Discord's input runs 0–100, its output 0–200.</summary>
        private static int Percent(AutomationElement slider, double v)
        {
            double min = 0, max = 100; try { min = slider.Patterns.RangeValue.Pattern.Minimum.Value; max = slider.Patterns.RangeValue.Pattern.Maximum.Value; } catch { }
            return max > min ? (int)Math.Round((v - min) * 100 / (max - min)) : (int)Math.Round(v);
        }

        /// <summary>Discord's own input / output level in percent of its slider: read from the menu's slider; `set` = a posted click on its track at that fraction.</summary>
        public int? Level(bool output, int? set) => WithShown("desktop level", (int?)null, (h, ghost) =>
        {
            var item = AudioMenuItem(h, !output, output ? "audio-device-context-output" : "audio-device-context-input"); if (item == null) return null;
            try
            {
                var slider = item.FindFirstDescendant(_cf.ByControlType(ControlType.Slider)); if (slider == null) return null;
                Func<double?> read = () => { try { return slider.Patterns.RangeValue.Pattern.Value.Value; } catch { return null; } };
                double min = 0, max = 100; try { min = slider.Patterns.RangeValue.Pattern.Minimum.Value; max = slider.Patterns.RangeValue.Pattern.Maximum.Value; } catch { }
                if (set != null && max > min)
                {
                    var track = item.FindAllDescendants(_cf.ByControlType(ControlType.Group)).FirstOrDefault(g => HasClass(g, "slider_"));
                    if (track == null) { Log?.Invoke("desktop level: no slider track"); return null; }
                    var r = track.BoundingRectangle; var f = Math.Max(0, Math.Min(1, set.Value / 100.0));
                    var target = min + f * (max - min);
                    if (PostAt(h, (int)(r.X + r.Width * f), (int)(r.Y + r.Height / 2), false, "desktop level " + set)) WaitFor(() => Math.Abs((read() ?? -1) - target) <= (max - min) / 100, 800);
                }
                var v = read(); return v == null ? (int?)null : Percent(slider, v.Value);
            }
            finally { CloseMenu(h); }
        });

        /// <summary>Posted right-click on the user panel's mute (input) or deafen (output) switch, then the menu item by id.</summary>
        private AutomationElement AudioMenuItem(IntPtr h, bool input, string itemId)
        {
            var sw = SwitchButton(input ? "mute" : "deafen"); if (sw == null) { Log?.Invoke("desktop audio menu: switch not found"); return null; }
            var item = OpenMenuOn(h, sw, id => id == itemId); if (item != null) return item;
            // right after the camera's settings read the closing settings layer took both right-clicks (a regress run: "none opened", then
            // "item not found"); by the end of that attempt it was gone and the next read worked → once more on a fresh switch
            CloseMenu(h);
            sw = SwitchButton(input ? "mute" : "deafen"); if (sw == null) return null;
            Log?.Invoke("desktop audio menu: again");
            return OpenMenuOn(h, sw, id => id == itemId);
        }
    }
}
