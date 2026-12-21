using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace DiscordBridge.Dashboard
{
    public partial class MainWindow
    {
        /// <summary>Preflight (versions, caps, health) and setup (the test server, its channels, the seeded messages).</summary>
        internal sealed partial class RegressRun
        {
            private readonly JObject _env = new JObject();
            private readonly Dictionary<string, (string id, string username, string name)> _peers = new Dictionary<string, (string, string, string)>();

            private Task<T> Ui<T>(Func<Task<T>> f) => _w.Dispatcher.InvokeAsync(f).Task.Unwrap();

            private async Task PreflightAsync()
            {
                var d = _w.Desk();
                _env["desktopAccount"] = await _w._deskBackend.AccountAsync();   // attaches first: the version is the attached install's
                _env["desktopAttached"] = d.IsAttached;
                _env["appVersion"] = d.AppVersion;
                var bundles = (await Ui(() => _w._host.EvalAsync("[...document.scripts].map(e=>e.src||'').filter(u=>u.includes('/assets/')).map(u=>u.split('/').pop()).join(' ')"))).Trim('"');
                _env["webBundles"] = bundles;
                _env["webBuild"] = bundles.Split(' ').FirstOrDefault(b => b.StartsWith("web.")) ?? "";   // the entry bundle: its hash changes with every web release
                _env["webLoggedIn"] = await Ui(() => _w._webBackend.IsLoggedInAsync());
                _env["webAccount"] = await Ui(() => _w._webBackend.AccountAsync());
                _env["webCaps"] = _w._webBackend.Caps.ToString(); _env["desktopCaps"] = _w._deskBackend.Caps.ToString();
                _env["foreground"] = Desc(GetForegroundWindow());
                foreach (var tier in Tiers)
                {
                    var h = tier == "web" ? await Ui(() => _w._webBackend.HealthAsync()) : await _w._deskBackend.HealthAsync();
                    _env[tier + "Health"] = h?.ToString();
                    Result("preflight", tier, "health", h == null || h.ToString() == "healthy" ? "pass" : "fail", h?.ToString());
                }
                if (_env["webLoggedIn"].Type != JTokenType.Boolean || !(bool)_env["webLoggedIn"]) Result("preflight", "web", "logged in", "fail", "the web session is logged out");
                Note($"app {_env["appVersion"]}, web build {_env["webBuild"]}, accounts desktop={_env["desktopAccount"]} web={_env["webAccount"]}");
            }

            private async Task SetupAsync()
            {
                _vars["dm"] = _config.Dm; _vars["group"] = _config.Group; _vars["serverName"] = _config.ServerName;
                // the peer of the desktop tier is the web session's account (jdd2) and the other way round; usernames are handles.
                // {peer}, {peerusername}, {peername} take the tier's own on each mode switch (ModeAsync)
                var webUser = _config.PeerUsername ?? (string)_env["webAccount"]; var deskUser = (string)_env["desktopAccount"];
                _peers["desktop"] = (_config.PeerUserId ?? (webUser == null ? null : _w._store?.UserIdOf(webUser)), webUser, _config.PeerName ?? webUser);
                _peers["web"] = (deskUser == null ? null : _w._store?.UserIdOf(deskUser), deskUser, deskUser);

                var server = _config.Server ?? await FindServerAsync();
                if (server == null) { Result("setup", "-", "test server", "blocked", $"no single server named '{_config.ServerName}' on either tier"); return; }
                if (_config.Server == null) { _config.Server = server; _config.Save(); }
                _vars["server"] = server;

                await Ui(() => _w._webBackend.OpenGuildAsync(server));
                // the server's rows render after the click returns: read until some show (≤ 6 s), then page to the end
                async Task<List<ChannelInfo>> ReadChannels() => await Ui(async () =>
                {
                    var all = new List<ChannelInfo>(); var clock = System.Diagnostics.Stopwatch.StartNew();
                    while ((all = await _w._webBackend.ChannelsAsync(server, false) ?? new List<ChannelInfo>()).Count == 0 && clock.ElapsedMilliseconds < 6000) await Task.Delay(250);
                    for (var i = 0; i < 5 && all.Count > 0 && !_w._webBackend.ChannelsDone; i++) all = await _w._webBackend.ChannelsAsync(server, true);
                    return all;
                }) ?? new List<ChannelInfo>();
                var channels = await ReadChannels();
                if (await ExpandCategoriesAsync(server, channels)) channels = await ReadChannels();
                foreach (var g in channels.GroupBy(c => c.Kind ?? "text"))
                {
                    var list = g.ToList();
                    for (var i = 0; i < list.Count; i++) { var k = "ch." + g.Key + (i == 0 ? "" : (i + 1).ToString()); _vars[k] = list[i].Id; _vars[k + ".name"] = "#" + list[i].Name; }
                }
                foreach (var kind in new[] { "text", "text2", "voice", "forum", "category2", "thread" })
                    if (!_vars.ContainsKey("ch." + kind)) Result("setup", "-", "channel " + kind, "blocked", "the test server has no " + kind + " channel (see the checklist in scenarios.json seed.byHand)");
                Note("channels: " + string.Join(", ", channels.Select(c => c.Kind + ":" + c.Name)));

                if (_vars.TryGetValue("ch.forum", out var forum) && forum != null)
                {
                    await Ui(() => _w._webBackend.OpenChannelAsync(server, forum));   // the cards render only in the open forum
                    var posts = await Ui(() => _w._webBackend.PostsAsync(server, forum, false));
                    if (posts?.Count > 0) _vars["ch.post"] = posts[0].Id; else Result("setup", "-", "forum post", "blocked", "the forum has no post");
                }
                if (_vars.TryGetValue("ch.text2", out var t2)) _vars["seed.switcherText"] = channels.FirstOrDefault(c => c.Id == t2)?.Name;
                await ServerMediaAsync();
                await SeedsAsync();
                await DmOldestAsync();
                File.WriteAllText(Path.Combine(Dir, "setup.json"), new JObject { ["env"] = _env, ["vars"] = JObject.FromObject(_vars) }.ToString());
            }

            /// <summary>Every collapsed category of the test server opened on both tiers (collapsed per account; one left collapsed by an earlier run or
            /// by hand hides its channels from every read). True when the web list changed.</summary>
            private async Task<bool> ExpandCategoriesAsync(string server, List<ChannelInfo> web)
            {
                var shut = web.Where(c => c.Kind == "category" && c.Collapsed).ToList();
                foreach (var c in shut) { var ok = await Ui(() => _w._webBackend.ToggleCategoryAsync(server, c.Id)); Note($"setup: web category {c.Name} was collapsed → {(ok ? "opened" : "toggle failed")}"); }
                if (await _w._deskBackend.OpenGuildAsync(server))
                    foreach (var c in (await _w._deskBackend.ChannelsAsync(server, false) ?? new List<ChannelInfo>()).Where(c => c.Kind == "category" && c.Collapsed).ToList())
                    { var ok = await _w._deskBackend.ToggleCategoryAsync(server, c.Id); Note($"setup: desktop category {c.Name} was collapsed → {(ok ? "opened" : "toggle failed")}"); }
                return shut.Count > 0;
            }

            /// <summary>The configured server by its exact name on the web list, else the desktop column; exactly one or none.</summary>
            private async Task<string> FindServerAsync()
            {
                var web = (await Ui(() => _w._webBackend.ServersAsync()) ?? new List<ServerInfo>()).Where(s => s.Name == _config.ServerName && !s.Id.StartsWith("name:")).ToList();
                if (web.Count == 1) return web[0].Id;
                var desk = (await _w._deskBackend.ServersAsync() ?? new List<ServerInfo>()).Where(s => s.Name == _config.ServerName && !s.Id.StartsWith("name:")).ToList();
                return desk.Count == 1 ? desk[0].Id : null;
            }

            /// <summary>
            /// {server.emoji.name}/{server.emoji.id} and {server.sticker}: the test server's own, from the store (the last emoji browser and sticker
            /// list reads), else one read on the web session. Several → the lowest id, said in the log; none → blocked (made by hand).
            /// </summary>
            private async Task ServerMediaAsync()
            {
                string server = _vars["server"], name = _config.ServerName;
                var emojis = (_w._store?.ServerEmojis() ?? new List<CacheStore.EmojiRow>()).Where(e => e.Server == name && Snowflake(e.Id)).Select(e => (id: e.Id, name: e.Name)).ToList();
                var from = "stored";
                if (emojis.Count == 0)
                {
                    from = "read";
                    emojis = (await Ui(() => _w._webBackend.ServerEmojisAsync()) ?? new List<EmojiInfo>()).Where(e => e.Server == name && Snowflake(e.Id)).Select(e => (id: e.Id, name: e.Name)).ToList();
                }
                var emoji = emojis.OrderBy(e => e.id.PadLeft(20, '0'), StringComparer.Ordinal).FirstOrDefault();
                if (emoji.id == null) Result("setup", "-", "server emoji", "blocked", $"no emoji of '{name}' stored or read (seed.byHand.emoji)");
                else
                {
                    _vars["server.emoji.id"] = emoji.id; _vars["server.emoji.name"] = emoji.name;
                    if (emojis.Count > 1) Note($"server emoji: {emojis.Count} {from}, took the lowest id {emoji.id} :{emoji.name}:");
                }

                var stickers = (_w._store?.ServerStickers() ?? new List<StickerInfo>()).Where(x => x.ServerId == server && Snowflake(x.Id)).Select(x => x.Id).ToList();
                from = "stored";
                if (stickers.Count == 0 && _vars.TryGetValue("ch.text", out var text) && text != null)
                {   // the web picker lists what the open conversation's message box offers
                    from = "read";
                    await Ui(() => _w._webBackend.OpenChannelAsync(server, text));
                    stickers = (await Ui(() => _w._webBackend.StickersAsync()) ?? new List<StickerInfo>()).Where(x => x.ServerId == server && Snowflake(x.Id)).Select(x => x.Id).ToList();
                }
                var sticker = stickers.OrderBy(x => x.PadLeft(20, '0'), StringComparer.Ordinal).FirstOrDefault();
                if (sticker == null) Result("setup", "-", "server sticker", "blocked", $"no sticker of '{name}' stored or read (seed.byHand.sticker)");
                else
                {
                    _vars["server.sticker"] = sticker;
                    if (stickers.Count > 1) Note($"server sticker: {stickers.Count} {from}, took the lowest id {sticker}");
                }
            }
            private static bool Snowflake(string id) => ulong.TryParse(id, out _);

            // ---------- seeds ----------
            private string Marker => (string)_manifest["seed"]["marker"];

            /// <summary>Finds every seed in the text channel (web session), posts the ones the plugin can post, finds them again.</summary>
            private async Task SeedsAsync()
            {
                if (!_vars.TryGetValue("ch.text", out var text) || text == null) return;
                var found = await FindSeedsAsync(text);
                var messages = (JObject)_manifest["seed"]["messages"];
                var missing = messages.Properties().Where(p => !found.ContainsKey(p.Name)).ToList();
                if (missing.Count > 0)
                {
                    Note("posting seeds: " + string.Join(", ", missing.Select(p => p.Name)));
                    await ModeAsync("web");
                    await DslAsync($"ch.open:{_vars["server"]}/{text}");
                    // two passes: a reply or forward needs the message it points at
                    foreach (var p in missing.Where(p => !Dependent(p.Value))) await PostSeedAsync(p.Name, p.Value, found);
                    found = await FindSeedsAsync(text);
                    foreach (var p in missing.Where(p => Dependent(p.Value) && !found.ContainsKey(p.Name))) await PostSeedAsync(p.Name, p.Value, found);
                    found = await FindSeedsAsync(text);
                }
                foreach (var kv in found) _vars["seed." + kv.Key] = kv.Value;
                await RepairSeedsAsync(text, messages);
                foreach (var p in messages.Properties().Where(p => !found.ContainsKey(p.Name)))
                    Result("setup", "-", "seed " + p.Name, "blocked", Unfilled(Fill(p.Value.ToString())) is string u ? "needs " + u + " first (made by hand)" : "not found after posting");
                foreach (var p in ((JObject)_manifest["seed"]["byHand"]).Properties().Where(p => p.Name != "categories" && p.Name != "role" && p.Name != "emoji" && p.Name != "sticker" && !found.ContainsKey(p.Name)))
                    Result("setup", "-", "seed " + p.Name, "blocked", "make by hand: " + Fill((string)p.Value));
            }

            private async Task<Dictionary<string, string>> FindSeedsAsync(string channel)
            {
                await Ui(() => _w._webBackend.OpenChannelAsync(_vars["server"], channel));
                var rows = new List<MessageInfo>(await Ui(() => _w._webBackend.MessagesAsync()) ?? new List<MessageInfo>());
                for (var i = 0; i < 6; i++) { var older = await Ui(() => _w._webBackend.OlderAsync()); if (older == null || older.Count == 0) break; rows.AddRange(older); }
                rows = rows.GroupBy(m => m.Id).Select(g => g.First()).ToList();
                var found = new Dictionary<string, string>();
                void Take(string key, MessageInfo m) { if (m != null && !found.ContainsKey(key)) found[key] = m.Id; }
                foreach (var key in ((JObject)_manifest["seed"]["messages"]).Properties().Select(p => p.Name))
                    if (key != "forwarded") Take(key, rows.LastOrDefault(m => !m.IsForwarded && (m.Text ?? "").Contains(Marker + " " + key)));   // a forward copies its text
                Take("reply", rows.LastOrDefault(m => !m.IsForwarded && m.ReplyId != null && (m.Text ?? "").Contains(Marker + " reply")));
                Take("forwarded", rows.LastOrDefault(m => m.IsForwarded));
                Take("sticker", rows.LastOrDefault(m => !m.IsForwarded && m.Stickers.Count > 0));
                Take("poll", rows.LastOrDefault(m => !m.IsForwarded && m.Poll != null && (m.Poll.Question ?? "").Contains(Marker) && !(m.Poll.Question ?? "").Contains("single")));
                Take("poll1", rows.LastOrDefault(m => !m.IsForwarded && m.Poll != null && (m.Poll.Question ?? "").Contains(Marker + " single")));
                var thread = rows.LastOrDefault(m => !m.IsForwarded && m.Thread != null);
                Take("thread", thread); if (thread != null) _vars["seed.threadName"] = thread.Thread.Name;
                Take("card", rows.LastOrDefault(m => !m.IsForwarded && m.Embeds.Any(e => e.Color != null || e.AuthorName != null) || m.Buttons?.Count > 0));
                return found;
            }

            /// <summary>A seed whose reactions are gone (removed by hand, or a react that failed while seeding) gets them again.</summary>
            private async Task RepairSeedsAsync(string channel, JObject messages)
            {
                var want = messages.Properties().Where(p => p.Value is JObject o && o["react"] != null && _vars.ContainsKey("seed." + p.Name)).ToList();
                if (want.Count == 0) return;
                var rows = await Ui(() => _w._webBackend.MessagesAsync()) ?? new List<MessageInfo>();
                foreach (var p in want)
                {
                    var row = rows.FirstOrDefault(m => m.Id == _vars["seed." + p.Name]);
                    if (row == null || row.Reactions.Count > 0) continue;
                    Note("seed " + p.Name + ": reactions missing, adding them");
                    await ModeAsync("web"); await DslAsync($"ch.open:{_vars["server"]}/{channel}");
                    foreach (var e in p.Value["react"].Values<string>()) await DslAsync($"msg.react:{row.Id}|{e}");
                }
            }

            /// <summary>{seed.dmOldest}: the oldest DM message three older pages reach (web session), a jump far enough back for Jump To Present.</summary>
            private async Task DmOldestAsync()
            {
                await Ui(() => _w._webBackend.OpenDmAsync(_config.Dm));
                var rows = new List<MessageInfo>(await Ui(() => _w._webBackend.MessagesAsync()) ?? new List<MessageInfo>());
                for (var i = 0; i < 3; i++) { var older = await Ui(() => _w._webBackend.OlderAsync()); if (older == null || older.Count == 0) break; rows.AddRange(older); }
                var oldest = rows.Where(m => !m.IsSystem && Snowflake(m.Id)).OrderBy(m => m.Id.PadLeft(20, '0'), StringComparer.Ordinal).FirstOrDefault();
                if (oldest != null) _vars["seed.dmOldest"] = oldest.Id;
                else Result("setup", "-", "seed dmOldest", "blocked", "the DM shows no message");
            }

            private static bool Dependent(JToken spec) => spec is JObject o && (o["reply"] != null || o["forward"] != null);

            private async Task PostSeedAsync(string key, JToken spec, Dictionary<string, string> found)
            {
                if (Unfilled(Fill(spec.ToString())) is string u) { Note($"seed {key}: needs {u} (made by hand)"); return; }
                await DslAsync($"ch.open:{_vars["server"]}/{_vars["ch.text"]}");   // a send that refreshed or a forward can leave the view elsewhere
                string Id(string k) => found.TryGetValue(k, out var v) ? v : null;
                async Task<string> Send(string cmd) { var r = await DslAsync(Fill(cmd)); if (!Succeeded(r.status)) Note($"seed {key}: {cmd} → {r.status}"); return r.status; }
                if (spec.Type == JTokenType.String) { await Send("msg.send:" + (string)spec); return; }
                var o = (JObject)spec;
                if (o["reply"] != null) { var to = Id((string)o["reply"]); if (to != null) await Send($"msg.reply:{to}|{o["text"]}"); return; }
                if (o["forward"] != null) { var what = Id((string)o["forward"]); if (what != null) await Send($"msg.forward:{what}|{_vars["server"]}/{Fill((string)o["to"])}"); return; }
                if (o["sticker"] != null) return;   // a server sticker's id is made by hand (seed.byHand.sticker)
                if (o["files"] != null)
                {
                    await Send("attach.add:" + string.Join("|", o["files"].Values<string>().Select(f => Path.Combine(RepoRoot, f))));
                    await Send("msg.sendfiles:" + (string)o["text"]); return;
                }
                await Send("msg.send:" + (string)o["text"]);
                var sent = await NewestAsync((string)o["text"]);
                if (sent == null) return;
                foreach (var e in (o["react"] ?? new JArray()).Values<string>()) await Send($"msg.react:{sent}|{e}");
                if ((bool?)o["pin"] == true) await Send("msg.pin:" + sent);
            }

            /// <summary>The newest shown row whose text holds `text` (the VM's rows: what the action just sent).</summary>
            private async Task<string> NewestAsync(string text)
            {
                for (var i = 0; i < 20; i++)
                {
                    var id = await _w.Dispatcher.InvokeAsync(() => _w._vm.Messages.LastOrDefault(m => !m.Pending && (m.Text ?? "").Contains(text))?.Id);
                    if (id != null) return id;
                    await Task.Delay(300);
                }
                return null;
            }
        }
    }
}
