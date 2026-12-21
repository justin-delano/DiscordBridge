using System;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>
    /// User Settings, opened by clicking the gear in the user panel: the learned <c>settings</c> icon, else the panel's last
    /// plain button (after mute / deafen and their chevrons). Ctrl+, dispatched through DevTools does not reach Discord's
    /// shortcut handler, so nothing here sends keys to open it. Used by the language-pack generator, the device
    /// settings fallback and the fixture capture.
    /// </summary>
    internal static class SettingsNav
    {

        /// <summary>Open settings (no-op when already open). False when the gear is missing or nothing settings-like appeared.</summary>
        public static async Task<bool> OpenAsync(DiscordHost host, Action<string> log)
        {
            if (await host.EvalAsync(Scripts.SettingsOpen()) == "true") return true;
            var c = JsonConvert.DeserializeObject<Center>(await host.EvalAsync(Scripts.CenterOfIcon("settings")));
            if (c == null || !c.ok) c = JsonConvert.DeserializeObject<Center>(await host.EvalAsync(Scripts.SettingsGearCenter()));
            if (c == null || !c.ok) { log?.Invoke("settings: gear button not found (" + (c?.why ?? "no user panel") + ")"); return false; }
            await host.ClickAtAsync(c.x, c.y);
            // the layer can take > 1.4 s (a "not open" read at 0.8 s once opened after the cleanup Escapes and covered the user panel)
            var open = await Wait.UntilAsync(async () => await host.EvalAsync(Scripts.SettingsOpen()) == "true", 3000, 100);
            log?.Invoke(open ? $"settings: opened @({c.x:0},{c.y:0})" : $"settings: clicked gear @({c.x:0},{c.y:0}) but no settings layer detected");
            return open;
        }

        public const string LanguageRow = "language_and_time_panel", VoiceVideoRow = "voice_and_video_panel", LogoutRow = "logout_sidebar_item", NotificationsRow = "notifications_panel";

        /// <summary>
        /// Discord web notifies (NotificationReceived) only with its own per-device "Enable Desktop Notifications" on, off in a fresh session: Settings →
        /// Notifications → the switch, by structure; settings closed again. "on" (already or now) | "off" (the press did not take) | why not.
        /// </summary>
        public static async Task<string> EnsureDesktopNotificationsAsync(DiscordHost host, Action<string> log)
        {
            if (!await OpenAsync(host, log)) return "no-settings";
            try
            {
                if (!await ClickRowAsync(host, NotificationsRow)) return "no-row";
                var s = await SwitchAsync(host, "desktop_notifications", true);
                // Discord's New Message sound: stored in this client only (toggling it sent no settings request in 55 s); the off-screen page is never
                // focused, so it chimed for every message: the plugin's own notification is the signal (owner)
                var sound = await SwitchAsync(host, "sounds_list_item_message1", false);
                log?.Invoke("settings: desktop notifications " + s + ", message sound " + sound);
                return s == "none" ? "no-switch" : s;
            }
            finally { await CloseVerifiedAsync(host); }
        }

        /// <summary>A switch of the open settings page by its `data-nav-anchor-key`, pressed when it is not as wanted: "on" | "off" as read after, "none" = no such switch.</summary>
        private static async Task<string> SwitchAsync(DiscordHost host, string key, bool want)
        {
            async Task<string> State() => (await host.EvalAsync(Scripts.SettingsSwitchState(key))).Trim('"');
            var s = "none"; var wanted = want ? "on" : "off";
            await Wait.UntilAsync(async () => (s = await State()) != "none", 2000, 100);
            if (s == "none" || s == wanted) return s;
            var c = JsonConvert.DeserializeObject<Center>(await host.EvalAsync(Scripts.SettingsSwitchCenter(key)));
            if (c == null || !c.ok) return s;
            await host.ClickAtAsync(c.x, c.y);
            await Wait.UntilAsync(async () => (s = await State()) == wanted, 1500, 100);
            return s;
        }

        /// <summary>Click a settings row by its `settings-sidebar___` key (see <see cref="LanguageRow"/>): language-independent. False when no such row.</summary>
        public static async Task<bool> ClickRowAsync(DiscordHost host, string key)
        {
            var c = JsonConvert.DeserializeObject<Center>(await host.EvalAsync(Scripts.SettingsRowCenter(key)));
            if (c == null || !c.ok) return false;
            await host.ClickAtAsync(c.x, c.y);
            return true;
        }

        /// <summary>Click the settings row with this text (a `label` from <see cref="Scripts.SettingsTabs"/>), scrolled into view first. False when no such row.</summary>
        public static async Task<bool> ClickTabAsync(DiscordHost host, string label)
        {
            if (string.IsNullOrEmpty(label)) return false;
            var c = JsonConvert.DeserializeObject<Center>(await host.EvalAsync(Scripts.SettingsTabCenter(label)));
            if (c == null || !c.ok) return false;
            await host.ClickAtAsync(c.x, c.y);
            return true;
        }

        /// <summary>One Escape: closes the top layer (a listbox, else settings); done once that layer is gone.</summary>
        public static async Task CloseAsync(DiscordHost host)
        {
            async Task<string> Layers() => await host.EvalAsync(Scripts.SettingsOpen()) + await host.EvalAsync(Scripts.ListboxOptions());
            var before = await Layers();
            await host.PressEscapeAsync();
            await Wait.UntilAsync(async () => await Layers() != before, 800);
        }

        /// <summary>Escape until the settings layer is gone (an open listbox takes one first), ≤ 4 presses; false when it stayed open.</summary>
        public static Task<bool> CloseVerifiedAsync(DiscordHost host) => Abort.CleanupAsync(() => CloseNowAsync(host));
        private static async Task<bool> CloseNowAsync(DiscordHost host)
        {
            for (var i = 0; i < 4; i++)
            {
                if (await host.EvalAsync(Scripts.SettingsOpen()) != "true") return true;
                await host.PressEscapeAsync();
                await Wait.UntilAsync(async () => await host.EvalAsync(Scripts.SettingsOpen()) != "true", 400, 80);
            }
            return await host.EvalAsync(Scripts.SettingsOpen()) != "true";
        }
    }
}
