using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace DiscordBridge.Dashboard
{
    /// <summary>The Desktop tab: Discord Desktop read through UIA, language packs.</summary>
    public partial class MainWindow
    {
        // ---------------- Desktop (tier 0) ----------------
        private DesktopDiscord _desk;
        private DesktopDiscord Desk()
        {
            if (_desk == null)
            {   // --unmanaged (spikes while Playnite runs): reads re-attach only, the app is never launched, restarted or given the occlusion switch
                _desk = new DesktopDiscord { LaunchRecordPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DiscordBridgeDashboard", "discord_launch.json"), NeverManaged = Environment.GetCommandLineArgs().Contains("--unmanaged") };
                _desk.Log += Log; _desk.LoadWords(Path.Combine(PluginDir, "lang"), _selectors);
            }
            return _desk;
        }
        private async Task DeskRun<T>(string what, Func<T> f, Action<T> show)
        {
            var sw = Stopwatch.StartNew();
            try { var r = await Task.Run(f); show(r); Status($"desktop {what}: {sw.ElapsedMilliseconds} ms"); }
            catch (Exception ex) { Status($"desktop {what} FAILED: {ex.Message}"); }
        }
        private async void DeskAttach_Click(object s, RoutedEventArgs e) => await DeskRun("attach", () => Desk().Attach(), ok => DeskText.Text = ok ? "attached (locale " + _desk.Locale + ")" : "Discord Desktop not running / attach failed");
        private async void DeskServers_Click(object s, RoutedEventArgs e) => await DeskRun("servers", () => Desk().Servers(), r => DeskList.ItemsSource = r);
        private async void DeskChannels_Click(object s, RoutedEventArgs e) => await DeskRun("channels", () => Desk().Channels(), r => DeskList.ItemsSource = r);
        private async void DeskDms_Click(object s, RoutedEventArgs e) => await DeskRun("dms", () => Desk().Dms(), r => DeskList.ItemsSource = r);
        private async void DeskMessages_Click(object s, RoutedEventArgs e) => await DeskRun("messages", () => Desk().Messages(), r => DeskList.ItemsSource = r);
        private async void DeskComposer_Click(object s, RoutedEventArgs e) => await DeskRun("composer", () => Desk().Composer(), r => DeskText.Text = r.ToString());
        private async void DeskFriends_Click(object s, RoutedEventArgs e) => await DeskRun("friends", () => Desk().Friends(DiscordBridge.FriendsTab.All), r => DeskList.ItemsSource = r);
        private async void DeskOccupants_Click(object s, RoutedEventArgs e) => await DeskRun("occupants", () => Desk().VoiceOccupants(), r => DeskList.ItemsSource = r.Select(kv => kv.Key + ": " + string.Join(", ", kv.Value)).ToList());
        private async void DeskPins_Click(object s, RoutedEventArgs e) => await DeskRun("pins", () => Desk().PinnedLive(), r => DeskList.ItemsSource = r);
        private async void DeskVoice_Click(object s, RoutedEventArgs e) => await DeskRun("voice", () => Desk().Voice(), r => DeskText.Text = r.ToString());
        private async void DeskMute_Click(object s, RoutedEventArgs e) => await DeskRun("mute", () => Desk().ToggleMute(), r => DeskText.Text = "mute -> " + r);
        private async void DeskDeafen_Click(object s, RoutedEventArgs e) => await DeskRun("deafen", () => Desk().ToggleDeafen(), r => DeskText.Text = "deafen -> " + r);
        private async void DeskLeave_Click(object s, RoutedEventArgs e) => await DeskRun("leave", () => Desk().Leave(), r => DeskText.Text = "leave -> " + r);
        private async void DeskOpen_Click(object s, RoutedEventArgs e)
        {
            var item = DeskList.SelectedItem;
            var ch = item as ChannelInfo; var dm = item as DmInfo; var sv = item as ServerInfo;
            if (ch != null) { if (ch.IsVoice) await DeskRun("join", () => Desk().JoinVoice(ch.Name), r => DeskText.Text = "join -> " + r); else await DeskRun("open", () => Desk().Open("/channels/" + ch.GuildId + "/" + ch.Id), r => DeskText.Text = "open -> " + r); }
            else if (dm != null) await DeskRun("open dm", () => Desk().Open("/channels/@me/" + dm.Id), r => DeskText.Text = "open -> " + r);
            else if (sv != null) await DeskRun("open guild", () => Desk().OpenGuild(sv.Name), r => DeskText.Text = "open -> " + r);
        }
        private async void GenPacks_Click(object s, RoutedEventArgs e) => await GenPacks(null);
        private async void GenPackOne_Click(object s, RoutedEventArgs e) => await GenPacks(new string[0]);
        private async Task GenPacks(string[] only)
        {
            if (MessageBox.Show("This switches your Discord account language through every language (~3 minutes) and restores it. Open a DM where the newest message is yours, and visit a server text channel first. Continue?", "Generate language packs", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            var gen = new LanguagePackGenerator(_host, _reader); gen.Log += Log;
            var dir = Path.Combine(PluginDir, "lang");
            Status("generating language packs…");
            var packs = await gen.GenerateAllAsync(dir, only != null && only.Length == 0 ? new[] { "__current__" } : (IEnumerable<string>)only);
            Status($"wrote {packs.Count} pack(s) to {dir} (ships with the plugin)");
        }
    }
}
