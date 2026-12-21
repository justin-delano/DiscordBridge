using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    /// <summary>
    /// Captures DOM snapshots of the logged-in web session for DiscordBridge.Tests. Only navigates and hovers (gesture-gated,
    /// throttled like every action): nothing is sent, joined or changed. Anonymized by default (see Scripts.DumpPage).
    /// </summary>
    public sealed class FixtureCapture
    {
        private readonly DiscordHost _host; private readonly DiscordReader _r; private readonly DiscordActions _a;
        public string OutDir { get; }
        public bool Anonymize { get; set; } = true;
        public event Action<string> Log;
        private static UserGesture G => UserGesture.FromUi("fixtures");

        public FixtureCapture(DiscordHost host, DiscordReader reader, DiscordActions actions, string outDir) { _host = host; _r = reader; _a = actions; OutDir = outDir; }

        /// <summary>Save the page as it is now. Returns null (and writes nothing) when the dump script fails.</summary>
        public async Task<string> SaveAsync(string name)
        {
            Directory.CreateDirectory(OutDir);
            var json = await _host.EvalAsync(Scripts.DumpPage(Anonymize));
            var token = Newtonsoft.Json.Linq.JToken.Parse(json);
            var html = token.Type == Newtonsoft.Json.Linq.JTokenType.String ? (string)token : null;
            if (string.IsNullOrEmpty(html)) { Log?.Invoke($"fixture {name}: dump failed: {(token is Newtonsoft.Json.Linq.JObject o ? (string)o["error"] : null) ?? json}"); return null; }
            var path = Path.Combine(OutDir, name + ".html");
            File.WriteAllText(path, html);
            Log?.Invoke($"fixture {name}: {html.Length / 1024} KB");
            return path;
        }

        /// <summary>A conversation's rows rendered, then the page still (avatars, embeds).</summary>
        private async Task RowsAsync() { await Wait.UntilAsync(async () => (await _r.GetMessagesAsync(true)).Count > 0, 4000); await _host.RenderedAsync(); }
        private async Task MembersAsync() { await Wait.UntilAsync(MembersVisibleAsync, 3000); await _host.RenderedAsync(); }
        private async Task<bool> MembersVisibleAsync() =>
            await _host.EvalAsync("!!document.querySelector(" + Newtonsoft.Json.JsonConvert.SerializeObject(_r.Selectors.MembersRoot) + ")") == "true";

        /// <summary>Drive the standard screens and save one fixture each. Returns the files written.</summary>
        public async Task<List<string>> CaptureSetAsync()
        {
            var files = new List<string>();
            Func<string, Task> save = async n => { var f = await SaveAsync(n); if (f != null) files.Add(f); };

            if (!await _r.IsLoggedInAsync(true)) { Log?.Invoke("not logged in"); return files; }
            await _a.GoHomeAsync(G); await _host.RenderedAsync();
            await save("home");
            await _a.OpenFriendsAsync(G, FriendsTab.All); await _host.RenderedAsync();
            await save("friends");

            var dms = await _r.GetDmsAsync(true);
            var dm = dms.FirstOrDefault(d => !d.IsGroup) ?? dms.FirstOrDefault();
            if (dm != null)
            {
                await _a.OpenDmAsync(G, dm.Id); await RowsAsync();
                await save("dm");
                await _r.HoverLastMessageAsync(); await save("dm-hover");
                await _r.HoverLastMessageAsync(shift: true); await save("dm-hover-shift");
                if (await _a.OpenPinsAsync(G)) { await _host.RenderedAsync(); await save("dm-pins"); await _a.ClosePopupAsync(); }
            }
            var group = dms.FirstOrDefault(d => d.IsGroup);
            if (group != null)
            {
                await _a.OpenDmAsync(G, group.Id); await RowsAsync();
                await _r.EnsureMemberListAsync(true); await MembersAsync();
                await save("group-dm");
            }

            var guild = (await _r.GetServersAsync(true)).FirstOrDefault();
            if (guild != null)
            {
                await _a.OpenGuildAsync(G, guild.Id); await _host.RenderedAsync();
                await save("guild");
                var channels = await _r.GetChannelsAsync(guild.Id, true);
                var text = channels.FirstOrDefault(c => !c.IsVoice && !c.IsForum && !c.IsThread);
                if (text != null)
                {
                    await _a.OpenChannelAsync(G, guild.Id, text.Id); await RowsAsync();
                    await save("channel");
                    await _r.EnsureMemberListAsync(true); await MembersAsync();
                    if (await MembersVisibleAsync()) await save("channel-members");
                    else Log?.Invoke("channel-members skipped: member list not open (LEARN memberList on a server channel first)");
                }
                var forum = channels.FirstOrDefault(c => c.IsForum);
                if (forum != null) { await _a.OpenChannelAsync(G, guild.Id, forum.Id); await _host.RenderedAsync(); await save("forum"); }
            }
            var voice = await _r.GetVoiceAsync(true);
            if (voice.Connected) await save("voice");      // only if the user is already in a call; never joins one

            // User Settings (gear button): the language-pack generator and the device fallback scan its sidebar. Saved even when
            // SettingsOpen() does not recognise what appeared, so the dump shows what the gear opened. Escape closes it.
            await SettingsNav.OpenAsync(_host, Log);
            await save("settings");
            // Voice & Video (device fallback) and Language & Time (generator) panels, by their language-independent row ids.
            if (await SettingsNav.ClickRowAsync(_host, SettingsNav.VoiceVideoRow)) { await _host.RenderedAsync(); await save("settings-voice"); }
            if (await SettingsNav.ClickRowAsync(_host, SettingsNav.LanguageRow))
            {
                await _host.RenderedAsync(); await save("settings-language");
                // and with the language dropdown opened (Escape closes only the dropdown; the modal is closed below)
                var face = Newtonsoft.Json.Linq.JObject.Parse(await _host.EvalAsync(LanguagePackGenerator.FaceJs()));
                if ((bool?)face["ok"] == true) { await _host.ClickAtAsync((double)face["x"], (double)face["y"]); await _host.RenderedAsync(); await save("settings-language-open"); await _host.PressEscapeAsync(); await _host.RenderedAsync(); }
            }
            else Log?.Invoke("settings-language skipped: no settings row " + SettingsNav.LanguageRow);
            await SettingsNav.CloseAsync(_host);
            Log?.Invoke(files.Count + " fixture(s) in " + OutDir);
            return files;
        }
    }
}
