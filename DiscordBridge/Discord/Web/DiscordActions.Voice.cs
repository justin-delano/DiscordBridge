using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    /// <summary>Voice and calls (join, answer, leave, mute, deafen, camera, share) and the audio menus (devices, levels).</summary>
    public sealed partial class DiscordActions
    {
        // ----- voice -----
        public Task<bool> JoinVoiceChannelAsync(UserGesture g, ChannelInfo ch) => Guard.Act(g, async () =>
        {
            var key = (ch.Id != null && !ch.Id.StartsWith("label:")) ? ch.Id : ch.Name;
            if (!string.IsNullOrEmpty(ch.GuildId) && ch.GuildId.All(char.IsDigit)) await SidebarOfAsync("/channels/" + ch.GuildId + "/");   // another server's room: its sidebar first (false when already there)
            if (!await RevealChannelRowAsync(key) && ch.Name != key) await RevealChannelRowAsync(ch.Name);
            var ok = await TrustedClickAsync(Scripts.CenterOfChannelRow(key), "voice row '" + ch.Name + "'", Scripts.ClickChannelRow(key));
            if (!ok && ch.Name != key) ok = await TrustedClickAsync(Scripts.CenterOfChannelRow(ch.Name), "voice row by name", Scripts.ClickChannelRow(ch.Name));
            // a server voice channel joins on the click (voice panel); a DM's channel shows the call button first
            await Wait.UntilAsync(async () => await _host.EvalAsync(Scripts.VoiceConnected()) == "true" || await _host.EvalAsync(Scripts.IconPresent("call")) == "true", 3000);
            if (await _host.EvalAsync(Scripts.VoiceConnected()) != "true" && await _host.EvalAsync(Scripts.IconPresent("call")) == "true") await ClickIconAsync("call");
            return ok;
        });
        public Task<bool> JoinVoiceChannelAsync(UserGesture g, string guildId, string idOrName) =>
            JoinVoiceChannelAsync(g, new ChannelInfo { GuildId = guildId, Id = idOrName, Name = idOrName.StartsWith("label:") ? idOrName.Substring(6) : idOrName, IsVoice = true });

        /// <summary>
        /// Start or (re)join the DM call and VERIFY it (the click alone said "calling" while nothing joined): the header phone icon
        /// first; if no voice panel appears within ~3 s and an ongoing-call panel is on screen, its join button. Nothing else: the header toolbar's
        /// first button was pressed blind on pages without a DM (a user's log, after failed opens).
        /// </summary>
        public Task<bool> StartDmCallAsync(UserGesture g) => Guard.Act(g, async () =>
        {
            if (await _host.EvalAsync(Scripts.VoiceConnected()) == "true") { Log?.Invoke("call: already connected"); return true; }
            if (await ClickIconAsync("call") && await WaitConnectedAsync()) return true;
            if (await TrustedClickAsync(Scripts.CenterOf(Selectors.CallJoinButton), "ongoing-call join button") && await WaitConnectedAsync()) return true;
            Log?.Invoke("call: not connected after the icon and the call panel");
            return false;
        });
        /// <summary>The waiting call's join button (ring popup or the open DM's call panel; voice, not video), verified like a call.</summary>
        public Task<bool> AnswerCallAsync(UserGesture g) => Guard.Act(g, async () =>
            await TrustedClickAsync(Scripts.CenterOf(Selectors.CallAnswerButton), "answer: join button") && await WaitConnectedAsync());
        /// <summary>Done when the decline button is gone: the popup closes; the open DM's call panel stops ringing but keeps "Join Call" (the call goes on).</summary>
        public Task<bool> DismissCallAsync(UserGesture g) => Guard.Act(g, async () =>
        {
            var c = await ClickStillAtAsync(Scripts.CenterOf(Selectors.CallDismissButton));   // the call panel slides in: a center read mid-animation hit 24 px above it
            if (!c.ok) { Log?.Invoke("dismiss: decline button not found (" + c.why + ")"); return false; }
            Log?.Invoke($"dismiss: clicked @({c.x:0},{c.y:0})");
            return await UntilJsAsync(Scripts.Absent(Selectors.CallDismissButton), 3000);
        });
        private async Task<bool> WaitConnectedAsync()
        {
            if (await UntilJsAsync(Scripts.VoiceConnected(), 3000)) return true;
            Log?.Invoke("call: no voice panel after 3 s");
            return false;
        }
        /// <summary>
        /// Disconnect and VERIFY: a click 160 ms after stopping a stream hit the call panel while it was still re-laying out (the
        /// center was measured before the stream preview collapsed) and the call went on → wait for the panel to go, else one fresh click.
        /// </summary>
        public Task<bool> LeaveVoiceAsync(UserGesture g) => Guard.Act(g, async () =>
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                if (await _host.EvalAsync(Scripts.VoiceConnected()) != "true") return attempt > 0;
                if (!await ClickIconAsync("disconnect")) return false;
                if (await Wait.UntilAsync(async () => await _host.EvalAsync(Scripts.VoiceConnected()) != "true", 2000)) return true;
                Log?.Invoke("leave: still connected 2 s after the click" + (attempt == 0 ? "; clicking again" : ""));
            }
            return false;
        });
        // the user panel's switches first: during a call the same icons also sit in the call panel, and the switch carries the state
        public Task<bool> ToggleMuteAsync(UserGesture g) => Guard.Act(g, async () => await PanelFallbackAsync(0, "mute") || await ClickIconAsync("mute"));
        public Task<bool> ToggleDeafenAsync(UserGesture g) => Guard.Act(g, async () => await PanelFallbackAsync(1, "deafen") || await ClickIconAsync("deafen"));
        /// <summary>The user panel's role=switch controls are mute [0] and deafen [1] in every state and language; buttons by index are not (chevrons "Input Options"/"Output Options" sit between them).</summary>
        private Task<bool> PanelFallbackAsync(int i, string what) => TrustedClickAsync(Scripts.CenterOfNthSwitchIn(Selectors.UserPanel, i), $"{what}: user panel switch[{i}]", Scripts.ClickNthSwitchIn(Selectors.UserPanel, i));

        public Task<bool?> SetToggleAsync(UserGesture g, string action, bool on) => Guard.Act(g, async () =>
        {
            var cur = await _host.EvalAsync(Scripts.IconState(action));
            if (cur != "true" && cur != "false") { Log?.Invoke($"set {action}: button not on screen"); return (bool?)null; }
            if ((cur == "true") == on) return on;
            if (!((action == "mute" || action == "deafen") && await PanelFallbackAsync(action == "mute" ? 0 : 1, action))) await ClickIconAsync(action);   // switch first, icon second (as the toggles)
            await Wait.UntilAsync(async () => (await _host.EvalAsync(Scripts.IconState(action)) == "true") == on, 1000);   // the switch shows the new state
            return await _host.EvalAsync(Scripts.IconState(action)) == "true";
        });
        public Task<bool?> SetMuteAsync(UserGesture g, bool muted) => SetToggleAsync(g, "mute", muted);
        public Task<bool?> SetDeafenAsync(UserGesture g, bool deafened) => SetToggleAsync(g, "deafen", deafened);
        public Task<string> CameraAsync(UserGesture g, bool on) => Guard.Act(g, async () =>
        {
            var want = on ? "\"on\"" : "\"off\"";
            var now = await _host.EvalAsync(Scripts.CameraIs());
            if (now == "\"none\"") return await _host.EvalAsync(Scripts.VoiceConnected()) == "true" ? "not-in-view" : "not-in-call";
            if (now == want) return "ok";
            if (!await ClickStillAsync(Scripts.CenterOfNth(Selectors.CallAttachedButtons, 1))) return "not-in-view";
            return await Wait.UntilAsync(async () => await _host.EvalAsync(Scripts.CameraIs()) == want, 4000) ? "ok" : "unconfirmed";
        });
        public Task<bool> ShareScreenAsync(UserGesture g) => Guard.Act(g, () => ClickIconAsync("shareScreen"));
        public Task<bool> StopSharingAsync(UserGesture g) => Guard.Act(g, async () => await ClickIconAsync("stopStreaming") || (await _host.EvalAsync(Scripts.IconState("shareScreen")) == "true" && await ClickIconAsync("shareScreen")));

        // ----- audio / video devices and volume -----
        // Mic / headphone buttons carry a context menu: a device submenu (radio items) and a volume slider. Found by ARIA role only;
        // the device submenu is recognised because its items are the names navigator.mediaDevices reports. Camera (and any
        // fallback) goes through User Settings: the picker under its field key.
        private sealed class MenuItem { public int i { get; set; } public string id { get; set; } public string label { get; set; } public bool isChecked { get; set; } public double x { get; set; } public double y { get; set; } }
        private sealed class SliderInfo { public bool ok { get; set; } public double now { get; set; } public double min { get; set; } public double max { get; set; } public double x { get; set; } public double y { get; set; }
            /// <summary>Levels are 0–100 everywhere (owner): a percent of the slider's own range.</summary>
            public int Percent(double v) => max > min ? (int)Math.Round((v - min) * 100 / (max - min)) : (int)Math.Round(v); }

        private static bool Same(string a, string b) { a = (a ?? "").Trim().ToLowerInvariant(); b = (b ?? "").Trim().ToLowerInvariant(); return a == b || (a.Length > 3 && b.Length > 3 && (a.Contains(b) || b.Contains(a))); }

        private static string KindId(DeviceKind k) => k == DeviceKind.Input ? "audioinput" : "audiooutput";
        private async Task<bool> OpenIconMenuAsync(string action)
        {
            await CloseMenusAsync();   // a menu left open would answer for the wrong kind
            await SettingsNav.CloseVerifiedAsync(_host);   // a settings layer covers the user panel: the right-click opened nothing (one read when closed)
            // the user panel's switches first ([0] mute, [1] deafen): the learned icons miss a state never learned (deafened:
            // "icon 'deafen' not found" left the output list empty while deafened)
            var c = await CenterAsync(Scripts.CenterOfNthSwitchIn(Selectors.UserPanel, action == "deafen" ? 1 : 0));
            if (!c.ok) c = await CenterAsync(Scripts.CenterOfIcon(action));
            if (!c.ok) { Log?.Invoke("menu: '" + action + "' not found (switch or icon)"); return false; }
            await _host.RightClickAtAsync(c.x, c.y);
            // open once its rectangle held still (it scales in; the slider/submenu points are read after this)
            string last = null;
            for (var sw = System.Diagnostics.Stopwatch.StartNew(); sw.ElapsedMilliseconds < 1200; await Task.Delay(50))
            {
                var r = await _host.EvalAsync(Scripts.MenuRect());
                if (r.Length > 2 && r == last) return true;
                last = r;
            }
            return false;
        }
        private const string PickerSearch = "#emoji-picker-tab-panel input";
        /// <summary>Menus and the emoji picker: a leftover one swallows the next right-click (every later action then failed).</summary>
        private Task CloseMenusAsync() => Abort.CleanupAsync(CloseMenusNowAsync);
        private async Task CloseMenusNowAsync()
        {
            Task<string> Layers() => _host.EvalAsync("String(" + Scripts.MenuOpen() + ")+','+String(" + Scripts.PopoutOpen("#emoji-picker-tab-panel") + ")");   // one round trip
            for (var i = 0; i < 4; i++)
            {
                var open = await Layers(); if (!open.Contains("true")) return;
                await _host.PressEscapeAsync();
                await Wait.UntilAsync(async () => await Layers() != open, 400);   // one level closed
            }
        }

        /// <summary>Devices of a kind as Discord lists them; `pick` (optional) selects one by name. Audio: the user panel's menu, then Voice &amp; Video; camera: Voice &amp; Video.</summary>
        public Task<List<DeviceInfo>> DevicesAsync(UserGesture g, DeviceKind k, string pick = null) => Guard.Act(g, async () =>
        {
            var list = k == DeviceKind.Camera ? new List<DeviceInfo>() : await DevicesViaMenuAsync(k, pick);
            var via = "menu";
            if (list.Count == 0) { list = await DevicesViaSettingsAsync(k, pick); via = "settings"; }
            Log?.Invoke($"{k} devices via {via}: {list.Count} [{string.Join(" | ", list.Select(d => (d.Selected ? "*" : "") + d.Name))}]");
            return list;
        });

        private async Task<List<DeviceInfo>> DevicesViaMenuAsync(DeviceKind k, string pick)
        {
            var result = new List<DeviceInfo>();
            if (!await OpenIconMenuAsync(k == DeviceKind.Input ? "mute" : "deafen")) return result;
            try
            {
                var sub = await CenterAsync(Scripts.MenuDeviceSubmenu(KindId(k)));
                if (!sub.ok) { Log?.Invoke(k + " devices: " + (sub.why ?? "no submenu")); return result; }
                var radios = await RadiosAsync(k, sub.x, sub.y);
                result = radios.Select(r => new DeviceInfo { Kind = k, Name = r.label, Selected = r.isChecked, Id = r.id }).ToList();
                if (pick != null)
                {
                    var t = radios.FirstOrDefault(r => Same(r.label, pick));
                    if (t == null) Log?.Invoke("device not listed: " + pick);
                    else
                    {   // taken once the menu closed (a pick closes it) or the radio shows checked
                        await _host.ClickAtAsync(t.x, t.y);
                        await Wait.UntilAsync(async () => await _host.EvalAsync(Scripts.MenuOpen()) != "true" || ((await JsonAsync<List<MenuItem>>(Scripts.MenuDeviceRadios(KindId(k))))?.Any(r => r.isChecked && r.label == t.label) ?? false), 1000);
                        foreach (var d in result) d.Selected = d.Name == t.label; Log?.Invoke(k + " device → " + t.label);
                    }
                }
            }
            finally { await CloseMenusAsync(); }
            return result;
        }

        /// <summary>Hover opens the devices submenu; its radios as soon as they render (≤ 1.5 s) instead of a fixed wait.</summary>
        private async Task<List<MenuItem>> RadiosAsync(DeviceKind k, double x, double y)
        {
            await _host.HoverAtAsync(x, y);
            List<MenuItem> radios = null;
            await Wait.UntilAsync(async () => (radios = await JsonAsync<List<MenuItem>>(Scripts.MenuDeviceRadios(KindId(k))))?.Count > 0, 1500, 60);
            return radios ?? new List<MenuItem>();
        }

        /// <summary>A switch's menu once (same as the desktop tier): the level slider is in it from the start, the devices behind its submenu.</summary>
        public Task<AudioMenu> AudioMenuAsync(UserGesture g, bool output) => Guard.Act(g, async () =>
        {
            var k = output ? DeviceKind.Output : DeviceKind.Input; var menu = new AudioMenu();
            if (!await OpenIconMenuAsync(output ? "deafen" : "mute")) return menu;
            try
            {
                var s = await JsonAsync<SliderInfo>(Scripts.MenuSlider(0, KindId(k)));
                if (s != null && s.ok) menu.Level = s.Percent(s.now);
                var sub = await CenterAsync(Scripts.MenuDeviceSubmenu(KindId(k)));
                if (sub.ok) menu.Devices = (await RadiosAsync(k, sub.x, sub.y)).Select(r => new DeviceInfo { Kind = k, Name = r.label, Selected = r.isChecked, Id = r.id }).ToList();
                else Log?.Invoke(k + " devices: " + (sub.why ?? "no submenu"));
            }
            finally { await CloseMenusAsync(); }
            Log?.Invoke($"{k} menu: level {menu.Level}, {menu.Devices.Count} devices");
            return menu;
        });

        /// <summary>
        /// Voice &amp; Video settings (web session): each picker sits under its language-free field key (data-nav-anchor-key
        /// voice_microphone_input_select / voice_speakers_output_select / camera_selection_setting, each holding one [aria-haspopup=listbox]
        /// button; options = [role=listbox] [role=option], aria-selected). The camera lists only "Default" until Discord has asked for camera
        /// access once (starting video or its preview); nothing here asks for it.
        /// </summary>
        private async Task<List<DeviceInfo>> DevicesViaSettingsAsync(DeviceKind k, string pick)
        {
            var result = new List<DeviceInfo>();
            var key = k == DeviceKind.Input ? "voice_microphone_input_select" : k == DeviceKind.Output ? "voice_speakers_output_select" : "camera_selection_setting";
            try
            {
                if (!await SettingsNav.OpenAsync(_host, Log)) return result;
                if (!await SettingsNav.ClickRowAsync(_host, SettingsNav.VoiceVideoRow)) { Log?.Invoke("settings: no Voice & Video row"); return result; }
                var combo = await ClickStillAtAsync(Scripts.SettingsPicker(key), 40);   // the page rendered its picker and it held still
                if (!combo.ok) { Log?.Invoke("settings: no picker " + key + " (" + combo.why + ")"); return result; }
                List<MenuItem> options = null;
                await Wait.UntilAsync(async () => (options = await JsonAsync<List<MenuItem>>(Scripts.ListboxOptions()))?.Count > 0, 1500);   // the listbox opened
                options = options ?? new List<MenuItem>();
                result = options.Select(o => new DeviceInfo { Kind = k, Name = o.label, Selected = o.isChecked }).ToList();
                var picked = pick == null ? null : options.FirstOrDefault(o => Same(o.label, pick));
                if (picked != null)
                {   // CDP input in order: the pick lands before the closing Escape; done once the listbox closed
                    await _host.ClickAtAsync(picked.x, picked.y);
                    await Wait.UntilAsync(async () => ((await JsonAsync<List<MenuItem>>(Scripts.ListboxOptions()))?.Count ?? 0) == 0, 1000);
                    foreach (var d in result) d.Selected = d.Name == picked.label;
                }
            }
            finally { if (!await SettingsNav.CloseVerifiedAsync(_host)) Log?.Invoke("settings: still open after Escape"); }   // listbox, then settings; also one that opened late
            return result;
        }

        public Task<int?> VolumeAsync(UserGesture g, bool output, int? set) => Guard.Act(g, async () =>
        {
            if (!await OpenIconMenuAsync(output ? "deafen" : "mute")) return (int?)null;
            try
            {
                var kind = output ? "audiooutput" : "audioinput";
                var s = await JsonAsync<SliderInfo>(Scripts.MenuSlider(0, kind));
                if (s == null || !s.ok) { Log?.Invoke("no slider in menu"); return (int?)null; }
                if (set == null) return (int?)s.Percent(s.now);
                var f = Math.Min(1, Math.Max(0, set.Value / 100.0)); var target = s.min + f * (s.max - s.min);
                var p = await JsonAsync<SliderInfo>(Scripts.MenuSlider(f, kind));
                await _host.ClickAtAsync(p.x, p.y);
                SliderInfo after = null;   // the slider moved to the target (±1)
                await Wait.UntilAsync(async () => (after = await JsonAsync<SliderInfo>(Scripts.MenuSlider(0, kind))) != null && Math.Abs(after.now - target) <= Math.Max(1, (s.max - s.min) / 100), 1000);
                Log?.Invoke((output ? "output" : "input") + " volume " + s.now + " → " + (after?.now ?? -1));
                return (int?)s.Percent(after?.now ?? s.now);
            }
            finally { await CloseMenusAsync(); }
        });

        /// <summary>
        /// The slider in menu item `itemId` moved to `percent` of its range. The track's ends are padded and a second click near the first lands on
        /// the thumb (nothing moves): the click focuses the slider, arrow keys close the rest, one read per key (desktop measured: a click at 0.1
        /// gave 16 of 200, keys → 20). The last read (null when it vanished).
        /// </summary>
        private async Task<SliderInfo> SetSliderAsync(string itemId, int percent, string what)
        {
            var s = await JsonAsync<SliderInfo>(Scripts.MenuSliderIn(0, itemId)); if (s == null || !s.ok) return s;
            var f = Math.Min(1, Math.Max(0, percent / 100.0)); var target = s.min + f * (s.max - s.min);
            var tol = (s.max - s.min) / 400; var was = s.now;   // keys step 1: reach it exactly
            var p = await JsonAsync<SliderInfo>(Scripts.MenuSliderIn(f, itemId));
            await _host.ClickAtAsync(p.x, p.y);
            await Wait.UntilAsync(async () => (s = await JsonAsync<SliderInfo>(Scripts.MenuSliderIn(0, itemId))) != null && (Math.Abs(s.now - target) <= tol || s.now != was), 1000);
            var first = s?.now; var up = (first ?? target) < target;
            for (var i = 0; i < 40 && s != null && s.ok && Math.Abs(s.now - target) > tol && s.now < target == up; i++)
            {
                var got = s.now;
                await (up ? _host.PressKeyAsync("ArrowRight", "ArrowRight", 39) : _host.PressKeyAsync("ArrowLeft", "ArrowLeft", 37));
                if (!await Wait.UntilAsync(async () => (s = await JsonAsync<SliderInfo>(Scripts.MenuSliderIn(0, itemId))) != null && s.now != got, 400)) break;
            }
            Log?.Invoke($"{what}: click → {first}, keys → {s?.now} (target {target})");
            return s;
        }

        private sealed class CheckInfo { public bool ok { get; set; } public bool on { get; set; } public double x { get; set; } public double y { get; set; } }
        private const string UserMuteItem = "user-context-mute", UserVolumeItem = "user-context-user-volume";

        /// <summary>A person's menu (right-click on their tile or voice row): your Mute of them (check item) and their User Volume slider (0–200,
        /// shown halved); applies what is asked, reads back. Null: nobody / several so named, or no such items (yourself).</summary>
        public Task<UserVoiceState> UserVoiceAsync(UserGesture g, string name, string userId, bool? mute, int? volume, ChannelInfo room = null) => Guard.Act(g, async () =>
        {
            await CloseMenusAsync();
            var c = await CenterAsync(Scripts.PersonCenter(name, userId));
            // an occupant of a room the virtualized sidebar does not render: its row first
            if (!c.ok && room != null && await RevealChannelRowAsync(room.Id != null && !room.Id.StartsWith("label:") ? room.Id : room.Name)) c = await CenterAsync(Scripts.PersonCenter(name, userId));
            if (!c.ok) { Log?.Invoke("user voice: no single person so named"); return (UserVoiceState)null; }
            await _host.RightClickAtAsync(c.x, c.y);
            try
            {
                if (!(await StillAsync(Scripts.CenterOfLayer(Scripts.IdSel(UserVolumeItem)))).ok) { Log?.Invoke("user voice: no volume item in the menu"); return null; }
                var s = await JsonAsync<SliderInfo>(Scripts.MenuSliderIn(0, UserVolumeItem));
                if (volume != null && s != null && s.ok) s = await SetSliderAsync(UserVolumeItem, volume.Value, "user volume");
                var m = await JsonAsync<CheckInfo>(Scripts.MenuCheck(UserMuteItem));
                if (mute != null && m != null && m.ok && m.on != mute.Value)
                {   // a click on the check item flips it; the menu stays open
                    await _host.ClickAtAsync(m.x, m.y);
                    await Wait.UntilAsync(async () => (m = await JsonAsync<CheckInfo>(Scripts.MenuCheck(UserMuteItem))) != null && m.ok && m.on == mute.Value, 1000);
                }
                if ((s == null || !s.ok) && (m == null || !m.ok)) return null;
                return new UserVoiceState { Muted = m != null && m.ok && m.on, Volume = s != null && s.ok ? (int?)s.Percent(s.now) : null };
            }
            finally { await CloseMenusAsync(); }
        });
    }
}
