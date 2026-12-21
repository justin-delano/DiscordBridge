using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Markup;
using Newtonsoft.Json;

namespace DiscordBridge.Dashboard
{
    /// <summary>
    /// Drivable harness: a named pipe (one line in, one JSON line out) over the dashboard's logged-in web session and Discord Desktop,
    /// through the plugin's own BridgeViewModel, so the DSL can be exercised from a script (tools/harness.ps1) exactly as a theme would.
    ///   dsl &lt;command&gt;    run a DSL command, answer with the state snapshot      mode auto|web|desktop     poll on|off
    ///   snapshot          state without a command                               eval &lt;js&gt;   DOM-only read in the web view
    ///   desk &lt;read&gt;      servers|channels|dms|friends|messages|members|voice|composer|path  on Discord Desktop (UIA)
    ///   log [n]           last n dashboard log lines
    /// </summary>
    public partial class MainWindow
    {
        public const string PipeName = "DiscordBridgeHarness";
        private BridgeViewModel _vm;
        private DesktopBackend _deskBackend;

        private BridgeViewModel Vm()
        {
            if (_vm != null) return _vm;
            try
            {   // the VM's strings are Playnite resources; the dashboard merges the plugin's en_US.xaml itself
                var loc = Path.Combine(PluginDir, "Localization", "en_US.xaml");
                if (File.Exists(loc)) using (var s = File.OpenRead(loc)) Application.Current.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(s));
            }
            catch (Exception ex) { Log("harness: en_US.xaml not merged: " + ex.Message); }
            BridgeLog.Instance.Line += s => Log("vm " + s);   // [bridge] / [perf] lines
            CacheStore history = null;
            CacheStore.Log = m => Log(m);
            try { history = new CacheStore(Path.Combine(Path.GetDirectoryName(_dataDir), "discord_cache.db")); if (history.Note != null) Log("cache: " + history.Note); ChromiumCache.Shared.Attach(history); } catch (Exception ex) { Log("harness: cache off: " + ex.Message); }
            _deskBackend = new DesktopBackend(Desk());
            _webBackend = new WebBackend(_host, _reader, _actions); _store = history;
            _vm = new BridgeViewModel(_webBackend, _deskBackend, history, null);
            _vm.Player = new MediaPlayer(Path.Combine(Path.GetDirectoryName(_dataDir), "player"), s => Log("media: " + s));
            _vm.GifSite = new GifSite(Path.Combine(Path.GetDirectoryName(_dataDir), "gifs"), s => Log("gifs: " + s));
            _vm.MediaFullscreenChanged += on => MediaWindow.Set(_vm, on);
            _vm.InitShareAudio(_shareAudio); _vm.ShareAudioChanged += ShareAudioSaved;
            _vm.PickFiles = () => { var d = new Microsoft.Win32.OpenFileDialog { Multiselect = true }; return d.ShowDialog(this) == true ? d.FileNames : null; };   // attach.pick (attach.add:<path> from the harness)
            _vm.PropertyChanged += (s, e) => { if (e.PropertyName == nameof(BridgeViewModel.Status)) Log("vm status: " + BridgeLog.Text(_vm.Status)); };
            return _vm;
        }

        private void StartHarness() { var _ = Task.Run(HarnessLoopAsync); Log("harness: listening on \\\\.\\pipe\\" + PipeName + " (tools\\harness.ps1)"); }

        private async Task HarnessLoopAsync()
        {
            while (true)
            {
                try
                {
                    using (var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
                    {
                        await pipe.WaitForConnectionAsync();
                        using (var r = new StreamReader(pipe, new UTF8Encoding(false)))
                        using (var w = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true })
                        {
                            var line = await r.ReadLineAsync() ?? "";
                            string resp;
                            try { resp = await HandleAsync(line.Trim()); }
                            catch (Exception ex) { resp = JsonConvert.SerializeObject(new { error = ex.Message }); }
                            await w.WriteLineAsync(resp);
                        }
                    }
                }
                catch (Exception ex) { Log("harness: " + ex.Message); await Task.Delay(500); }
            }
        }

        private async Task<string> HandleAsync(string line)
        {
            var sp = line.IndexOf(' '); var verb = sp < 0 ? line : line.Substring(0, sp); var arg = sp < 0 ? "" : line.Substring(sp + 1).Trim();
            if (verb != "fg") Log("harness ← " + line);
            switch (verb)
            {
                case "dsl": await Dispatcher.InvokeAsync(() => Vm().RunAsync(arg)).Task.Unwrap(); return Snapshot();
                case "dslfile": { var cmd = File.ReadAllText(arg).TrimEnd('\r', '\n'); await Dispatcher.InvokeAsync(() => Vm().RunAsync(cmd)).Task.Unwrap(); return Snapshot(); }   // a command with newlines (the pipe takes one line)
                // race <ms>|<cmd1>|<cmd2>: cmd2 is issued <ms> after cmd1 started, both awaited — interrupt tests (the pipe serves one request at a time)
                case "race":
                    {
                        var p = arg.Split('|'); if (p.Length != 3 || !int.TryParse(p[0], out var gap)) return "{\"error\":\"race <ms>|<cmd1>|<cmd2>\"}";
                        var first = await Dispatcher.InvokeAsync(() => Vm().RunAsync(p[1].Trim()));
                        await Task.Delay(gap);
                        var second = await Dispatcher.InvokeAsync(() => Vm().RunAsync(p[2].Trim()));
                        await Task.WhenAll(first, second); return Snapshot();
                    }
                // sends on the web session without the VM: a `dsl msg.send` needs Mode=Web, whose tail poll un-parks Discord Desktop (frozen-tree tests)
                case "webnotif": return JsonConvert.SerializeObject(new { result = await Dispatcher.InvokeAsync(() => SettingsNav.EnsureDesktopNotificationsAsync(_host, Log)).Task.Unwrap() });   // the health check's step, without a mode switch
                case "webemojis":   // the web session's picker read alone (no VM, no throttle), timed; the list to %TEMP%\web-emojis.json
                    {
                        var sw = System.Diagnostics.Stopwatch.StartNew(); var list = await Dispatcher.InvokeAsync(() => _actions.ServerEmojisAsync(UserGesture.FromUi("harness"))).Task.Unwrap(); var ms = sw.ElapsedMilliseconds;
                        if (list == null) return JsonConvert.SerializeObject(new { ms, list = (object)null });
                        File.WriteAllText(Path.Combine(Path.GetTempPath(), "web-emojis.json"), JsonConvert.SerializeObject(list.OrderBy(e => e.Server).ThenBy(e => e.Id).Select(e => new { e.Server, e.Name, e.Id, e.Animated, e.Usable })));
                        return JsonConvert.SerializeObject(new { ms, count = list.Count, ids = list.Count(e => e.Id != null), servers = list.GroupBy(e => e.Server).Select(g => g.Key + " " + g.Count()) });
                    }
                case "webexpect": await Dispatcher.InvokeAsync(() => _actions.ExpectedChannel = arg == "-" ? null : arg); return JsonConvert.SerializeObject(new { expect = _actions.ExpectedChannel });   // websend & co. checked as the VM's sends: webexpect <channel id> | - (off)
                case "websend": return JsonConvert.SerializeObject(new { sent = await Dispatcher.InvokeAsync(() => _actions.SendMessageAsync(UserGesture.FromUi("harness"), arg)).Task.Unwrap() });
                // calls / hangs up on the web session without the VM, for the same reason (incoming-call tests on a parked Discord)
                case "webcall": return JsonConvert.SerializeObject(new { called = await Dispatcher.InvokeAsync(() => _actions.StartDmCallAsync(UserGesture.FromUi("harness"))).Task.Unwrap() });
                case "webreplyto": return JsonConvert.SerializeObject(new { to = await Dispatcher.InvokeAsync(() => _actions.ReplyTargetAsync(UserGesture.FromUi("harness"), arg)).Task.Unwrap() });   // webreplyto <message id>: the message a shown reply quotes, by Discord's own preview (the web action alone; leaves Discord at the target)
                case "webchannels": return JsonConvert.SerializeObject((await Dispatcher.InvokeAsync(() => _reader.GetChannelsAsync(arg, true)).Task.Unwrap()).Where(c => c.IsVoice).Select(c => new { c.Id, c.Name, users = c.Users }));   // webchannels <guild id>: the web reader's voice rooms (occupants), no VM
                case "webpost":   // webpost <g>/<id>: the web backend's post.open alone (no VM, no mode switch), then the path and the rows the reader finds
                    {
                        Vm(); var p = arg.Split('/'); var sw = System.Diagnostics.Stopwatch.StartNew();
                        var opened = await Dispatcher.InvokeAsync(() => _webBackend.OpenPostAsync(p[0], p[1])).Task.Unwrap(); var ms = sw.ElapsedMilliseconds;
                        var path = await Dispatcher.InvokeAsync(() => _webBackend.PathAsync()).Task.Unwrap();
                        var rows = await Dispatcher.InvokeAsync(() => _webBackend.MessagesAsync()).Task.Unwrap();
                        return JsonConvert.SerializeObject(new { opened, ms, path, rows = rows.Count, channels = rows.Select(m => m.ChannelId).Distinct() });
                    }
                case "webwatch": Vm(); return JsonConvert.SerializeObject(new { watched = await Dispatcher.InvokeAsync(() => _webBackend.WatchStreamAsync(arg == "" ? null : arg)).Task.Unwrap() });   // the web session's voice.watch, no VM
                case "webcapture":   // webcapture <name>: the web page as regress captures it → fixtures/web/<name>.html + .selectors.json (bless the expected outputs with the test)
                    {
                        if (string.IsNullOrEmpty(arg) || arg.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "{\"error\":\"webcapture <name>\"}";
                        var dir = Path.Combine(FixturesDir, "web"); Directory.CreateDirectory(dir);
                        var page = JsonConvert.DeserializeObject<string>(await Dispatcher.InvokeAsync(() => _host.EvalAsync(Scripts.DumpPage(true))).Task.Unwrap());
                        File.WriteAllText(Path.Combine(dir, arg + ".html"), page);
                        var counts = await Dispatcher.InvokeAsync(() => WebReplay.SelectorCountsAsync(_host, _reader)).Task.Unwrap();
                        File.WriteAllText(Path.Combine(dir, arg + ".selectors.json"), counts.ToString());
                        return JsonConvert.SerializeObject(new { file = Path.Combine(dir, arg + ".html"), bytes = page.Length });
                    }
                case "webleave": return JsonConvert.SerializeObject(new { left = await Dispatcher.InvokeAsync(() => _actions.LeaveVoiceAsync(UserGesture.FromUi("harness"))).Task.Unwrap() });
                case "langpacks":   // langpacks <call dm path|-> <kinds server id|-> [native;native…]: the generator without the prompt, in the background; packs to %TEMP%\DiscordBridge\langpacks, progress in the log
                    {
                        var p = arg.Split(new[] { ' ' }, 3);
                        string call = p.Length > 0 && p[0] != "-" ? p[0] : null, kinds = p.Length > 1 && p[1] != "-" ? p[1] : null;
                        var only = p.Length > 2 ? p[2].Split(';') : null;
                        var dir = Path.Combine(Path.GetTempPath(), "DiscordBridge", "langpacks");
                        var gen = new LanguagePackGenerator(_host, _reader, _actions); gen.Log += Log;
                        _ = Dispatcher.InvokeAsync(async () => { try { var packs = await gen.GenerateAllAsync(dir, only, call, kinds); Log("langpacks: done, " + packs.Count + " packs"); } catch (Exception ex) { Log("langpacks: " + ex.Message); } });
                        return JsonConvert.SerializeObject(new { started = true, dir });
                    }
                // trusted CDP click / right-click at a selector's center (no scrolling): steps through web menus and modals by hand
                case "webclick": case "webrclick": case "webhover":
                    return await Dispatcher.InvokeAsync(async () =>
                    {
                        var c = Newtonsoft.Json.Linq.JObject.Parse(await _host.EvalAsync(Scripts.CenterOfLayer(arg)));
                        if (c.Value<bool?>("ok") != true) return JsonConvert.SerializeObject(new { error = "not found: " + arg });
                        double x = c.Value<double>("x"), y = c.Value<double>("y");
                        if (verb == "webrclick") await _host.RightClickAtAsync(x, y); else if (verb == "webhover") await _host.HoverAtAsync(x, y); else await _host.ClickAtAsync(x, y);
                        return JsonConvert.SerializeObject(new { clicked = arg, x, y });
                    }).Task.Unwrap();
                case "webtype": await Dispatcher.InvokeAsync(() => _host.InsertTextAsync(arg)).Task.Unwrap(); return "{\"typed\":true}";
                case "webmenu": { var p = arg.Split(' '); return JsonConvert.SerializeObject(new { clicked = await Dispatcher.InvokeAsync(() => _actions.MenuItemAsync(p[0], p[1])).Task.Unwrap() }); }   // webmenu <message id> <menu item id>
                case "webping":   // webping <message id>: arm a reply, the mention switch off then on through the shipped path, Escape (nothing sent)
                    return await Dispatcher.InvokeAsync(async () =>
                    {
                        if (!await _actions.MenuItemAsync(arg, "message-reply")) return "{\"error\":\"no reply item\"}";
                        var off = await _actions.PingAsync(false); var a = await _host.EvalAsync(Scripts.ReplyPing());
                        var on = await _actions.PingAsync(true); var b = await _host.EvalAsync(Scripts.ReplyPing());
                        await _actions.CancelReplyAsync();
                        return JsonConvert.SerializeObject(new { off, after = a, on, back = b, armed = await _host.EvalAsync(Scripts.ReplyPing()) });
                    }).Task.Unwrap();
                case "webkey": await Dispatcher.InvokeAsync(() => arg == "enter" ? _host.PressEnterAsync() : arg == "ctrla" ? _host.PressCtrlAAsync() : arg == "backspace" ? _host.PressKeyAsync("Backspace", "Backspace", 8) : _host.PressEscapeAsync()).Task.Unwrap(); return "{\"key\":\"" + arg + "\"}";
                case "webjsfile": { var js = File.ReadAllText(arg); return await Dispatcher.InvokeAsync(() => _host.EvalAsync(js)).Task.Unwrap(); }   // a generated page script, verbatim
                case "webmem": case "webgc": case "webmemlevel": case "webblock": case "webscale": case "webheight": return await Dispatcher.InvokeAsync(() => MemVerb(verb, arg)).Task.Unwrap();   // memory spikes (Harness.Probe.Memory.cs)
                case "sitenav": case "sitejs": case "sitereq": return await Dispatcher.InvokeAsync(() => SiteVerb(verb, arg)).Task.Unwrap();   // a public site in its own off-screen browser (spike: Harness.Probe.Site.cs)
                case "webnav": return JsonConvert.SerializeObject(new { navigated = await Dispatcher.InvokeAsync(() => _host.NavigateAndWaitAsync("https://discord.com" + arg)).Task.Unwrap() });   // webnav /channels/<g>/<c>[/<m>]: a spike's navigation (Discord jumps to a message path)
                case "webcover": return JsonConvert.SerializeObject(await Dispatcher.InvokeAsync(() => _reader.CoverAsync()).Task.Unwrap());   // a dialog of Discord's over the web page (what `WebBlocked` is read from)
                case "webesc": await Dispatcher.InvokeAsync(() => _host.PressEscapeAsync()).Task.Unwrap(); return "{\"escaped\":true}";
                case "snapshot": return Snapshot();
                case "regress": return Regress(arg);
                case "mode": await Dispatcher.InvokeAsync(() => Vm().Mode = (BridgeViewModel.BackendMode)Enum.Parse(typeof(BridgeViewModel.BackendMode), arg, true)); return Snapshot();
                case "poll": await Dispatcher.InvokeAsync(() => Vm().PollingEnabled = arg == "on"); return Snapshot();
                case "eval":
                    if (Regex.IsMatch(arg, @"fetch|XMLHttpRequest|localStorage|indexedDB|WebSocket|token|cookie", RegexOptions.IgnoreCase)) return "{\"error\":\"refused: DOM-only reads\"}";
                    return await Dispatcher.InvokeAsync(() => _reader.EvalRawAsync("(()=>{ try { return JSON.stringify(" + arg + "); } catch(e){ return 'ERR '+e; } })()")).Task.Unwrap();
                case "deskstart": Vm(); return JsonConvert.SerializeObject(new { attached = await _deskBackend.AttachAtStartAsync() });   // the plugin's Playnite-start attach (restarts Discord for the occlusion switch)
                case "desk": return await Task.Run(() => Desk(arg));
                case "uia": return await Task.Run(() => Uia(arg));
                case "probe": return await Task.Run(() => Probe(arg));
                case "uiaevents": return await Task.Run(() => UiaEvents(arg));
                case "changespike": return await Task.Run(() => ChangeSpike(arg));   // changespike <ms>: page WinEvents resolved to regions (spike, read-only)
                case "ia2": return await Task.Run(() => Ia2Verb(arg));
                case "color": return await Task.Run(() => ColorVerb(arg));
                case "video": return await VideoVerb(arg);
                case "win": return await Task.Run(() => Win(arg));
                case "fg": return JsonConvert.SerializeObject(new { fg = Desc(GetForegroundWindow()) });
                case "hide": await Dispatcher.InvokeAsync(() => HideView.IsChecked = arg != "off"); return JsonConvert.SerializeObject(new { parked = _host.IsParkedOffscreen });
                case "log": { int n; var lines = File.ReadAllLines(LogPath); return JsonConvert.SerializeObject(lines.Skip(Math.Max(0, lines.Length - (int.TryParse(arg, out n) ? n : 40)))); }
                default: return "{\"error\":\"unknown verb; dsl|websend|webcall|webleave|snapshot|mode|poll|eval|desk|uia|probe|win|fg|hide|log\"}";
            }
        }

        private string Desk(string what)
        {
            var d = Desk();
            if (what.StartsWith("capture ")) return DeskCapture(d, what.Substring(8).Trim());
            if (what == "replaycheck") return DeskReplayCheck(d);
            if (what.StartsWith("open ")) return JsonConvert.SerializeObject(new { opened = d.Open(what.Substring(5)) });   // desk open <href>: Discord switches, the VM does not know
            switch (what)
            {
                case "servers": return JsonConvert.SerializeObject(d.Servers());
                case "channels": return JsonConvert.SerializeObject(d.Channels());
                case "dms": return JsonConvert.SerializeObject(d.Dms());
                case "top": return JsonConvert.SerializeObject(new { sidebar = d.SidebarAtTop(), friends = d.FriendsTop(DiscordBridge.FriendsTab.All) });   // desk top: the sidebar and the All tab scrollers at their top (ScrollEdges)
                case "friends": return JsonConvert.SerializeObject(d.Friends());
                case "messages": { var rows = d.Messages(); d.Media(rows, 600000); return JsonConvert.SerializeObject(rows); }   // as the poll reads them: UIA, then IA2 (images, formatting UIA leaves undecided)
                case "media":
                    {   // the IA2 media read over every rendered row (no budget), timed; then what each row got
                        var rows = d.Messages(); var sw = System.Diagnostics.Stopwatch.StartNew(); d.Media(rows, 600000); var ms = sw.ElapsedMilliseconds;
                        sw.Restart(); d.Media(rows, 600000); var again = sw.ElapsedMilliseconds;
                        return JsonConvert.SerializeObject(new { rows = rows.Count, ms, againMs = again, media = rows.Where(m => m.Attachments.Count + m.Embeds.Count + m.Stickers.Count > 0 || m.EmojiUrls != null || m.Reactions.Any(r => r.ImageUrl != null))
                            .Select(m => new { m.Id, att = m.Attachments.Select(a => a.Type + " " + a.Url), emb = m.Embeds.Select(e => $"{e.Provider} | {e.Title} | {e.Url} | {e.ImageUrl}"), st = m.Stickers.Select(x => x.Url), m.EmojiUrls, rx = m.Reactions.Where(r => r.ImageUrl != null).Select(r => r.Emoji + " " + r.ImageUrl) }), replies = rows.Where(m => m.ReplyTo != null).Select(m => new { m.Id, m.ReplyId, m.ReplyAvatarUrl }) });
                    }
                case "members": return JsonConvert.SerializeObject(d.Members());
                case "memberwindow":   // the poll's member read, timed: first (may search the window) and again (the kept panel)
                    {
                        var sw = System.Diagnostics.Stopwatch.StartNew(); var rows = d.MemberWindow(true); var first = sw.ElapsedMilliseconds;
                        sw.Restart(); d.MemberWindow(true); return JsonConvert.SerializeObject(new { rows = rows.Count, firstMs = first, againMs = sw.ElapsedMilliseconds });
                    }
                case "voice": return JsonConvert.SerializeObject(d.Voice());
                case "bar": return JsonConvert.SerializeObject(d.BarProbe());   // desk bar: the call bar (classes, toggle states) and Stop Streaming's target
                case "tiles":   // desk tiles: call tiles as the poll sees them (no ghost): every ListItem's class, the participant_ ones' buttons
                    {
                        var items = d.Root.FindAllDescendants(d.Cf.ByControlType(FlaUI.Core.Definitions.ControlType.ListItem));
                        var tiles = items.Where(i => DesktopDiscord.ClassOf(i).Contains("participant_")).ToList();
                        return JsonConvert.SerializeObject(new { listItems = items.Length, tiles = tiles.Count, names = tiles.Select(t => t.FindFirstDescendant(d.Cf.ByControlType(FlaUI.Core.Definitions.ControlType.Button))?.Name) });
                    }
                case "composer": return JsonConvert.SerializeObject(d.Composer());
                case "emojis":   // desk emojis: the picker read alone (no VM, no throttle), timed; the full list goes to %TEMP%\desk-emojis.json for comparisons
                    {
                        var sw = System.Diagnostics.Stopwatch.StartNew(); var list = d.ServerEmojis(); var ms = sw.ElapsedMilliseconds;
                        if (list == null) return JsonConvert.SerializeObject(new { ms, list = (object)null });
                        var file = Path.Combine(Path.GetTempPath(), "desk-emojis.json");
                        File.WriteAllText(file, JsonConvert.SerializeObject(list.OrderBy(e => e.Server).ThenBy(e => e.Id).Select(e => new { e.Server, e.Name, e.Id, e.Animated, e.Usable })));
                        return JsonConvert.SerializeObject(new { ms, count = list.Count, ids = list.Count(e => e.Id != null), distinctIds = list.Where(e => e.Id != null).Select(e => e.Id).Distinct().Count(), file,
                            servers = list.GroupBy(e => e.Server).Select(g => g.Key + " " + g.Count()) });
                    }
                case "path": return JsonConvert.SerializeObject(d.CurrentPath());
                default: return "{\"error\":\"desk servers|channels|dms|friends|messages|members|voice|composer|emojis|path\"}";
            }
        }

        /// <summary>The view-model state as a theme sees it (bound lists trimmed to what a check needs).</summary>
        private string Snapshot() => Dispatcher.Invoke(() =>
        {
            var vm = Vm();
            return JsonConvert.SerializeObject(new
            {
                status = vm.Status, mode = vm.Mode.ToString(), dataSource = vm.DataSource, loggedIn = vm.LoggedIn, desktopAvailable = vm.DesktopAvailable,
                usingWeb = vm.UsingWeb, canType = vm.CanType, hasImages = vm.HasImages, openConversation = vm.OpenConversation, openGuild = vm.OpenGuildId,
                webAccount = vm.WebAccount, desktopAccount = vm.DesktopAccount, accountMismatch = vm.AccountMismatch, myName = vm.MyName, myAvatar = vm.MyAvatar,
                voice = vm.Voice.ToString(), composerHint = vm.ComposerHint, typing = vm.TypingText, tierHint = vm.TierHint, health = vm.HealthMessage, historyStats = vm.HistoryStats,
                threads = new { vm.ThreadsHere, vm.ThreadsShown, openParent = vm.OpenParent?.Name, openRow = vm.OpenChannelRow == null ? null : vm.OpenChannelRow.Kind + ":" + vm.OpenChannelRow.Name, list = vm.Threads.Select(t => t.CategoryName + " / " + t.Name).ToList() },
                theme = new { vm.OpenTitle, vm.OpenForum, vm.PostBeside, openServer = vm.OpenServer?.Name, openDm = vm.OpenDm?.Name, vm.LastCommand, vm.LastResult, vm.Pending, vm.CanGoBack,
                              vm.DesktopRunning, vm.DesktopShown, vm.WebWindowShown, vm.WebBlocked, vm.RestartNeeded, vm.HasUnread, vm.UnreadServers, vm.UnreadDms, vm.TotalMentions,
                              connected = vm.ConnectedChannel?.Name, openRows = string.Join(",", vm.Servers.Where(x => x.IsOpen).Select(x => "s:" + x.Name).Concat(vm.Channels.Where(x => x.IsOpen).Select(x => "c:" + x.Name)).Concat(vm.Dms.Where(x => x.IsOpen).Select(x => "d:" + x.Name))), vm.MessagesLive, vm.Ringing, vm.IncomingCallAvatar, vm.InVoiceElsewhere, vm.VoiceElsewhereText, elsewhereMe = vm.VoiceElsewhereMe?.ToString(), vm.SelectedPinned, vm.PinLabel, vm.MemberListShown, vm.MemberListAvailable, vm.DesktopWindowLabel, vm.DiscordWindowLabel, vm.MyStatus, vm.MyStatusLabel, vm.MyCustomStatusLine, vm.CanSetStatus, latest = vm.LatestMessage == null ? null : vm.LatestMessage.Id + " " + vm.LatestMessage.Author + ": " + vm.LatestMessage.Text, shareSources = vm.ShareSources.Count, media = vm.PlayingMedia == null ? null : $"{(vm.PlayingMedia.Loading ? "loading " : "")}{(vm.PlayingMedia.Paused ? "paused " : "")}{(vm.PlayingMedia.Muted ? "muted " : "")}{vm.PlayingMedia.PositionText} vol={vm.PlayingMedia.Volume} live={(vm.PlayingMedia.Live == null ? "none" : vm.PlayingMedia.Live.Width + "x" + vm.PlayingMedia.Live.Height)}" },
                folders = vm.Servers.Where(s => s.IsFolder || s.InFolder).Select(s => (s.IsFolder ? (s.Expanded ? "v " : "> ") + s.FolderId + " " + s.Color + " [" + string.Join(",", s.Preview.Select(p => p.Name)) + "]" : "  " + s.Name + (s.LastInFolder ? " (last)" : "")) + (s.Mentions > 0 ? " @" + s.Mentions : "")),
                counts = new { servers = vm.Servers.Count, channels = vm.Channels.Count, threads = vm.Channels.Count(c => c.IsThread), dms = vm.Dms.Count, friends = vm.Friends.Count, messages = vm.Messages.Count, members = vm.Members.Count, posts = vm.Posts.Count, voiceUsers = vm.VoiceUsers.Count, hits = vm.SearchResults.Count },
                done = new { dms = vm.DmsDone, channels = vm.ChannelsDone, members = vm.MembersDone, friends = vm.FriendsDone, posts = vm.PostsDone, history = vm.HistoryDone, reactors = vm.ReactorsDone },
                servers = vm.Servers.Take(60).Select(s => new { s.Id, s.Name, s.Mentions, s.IconUrl }),
                channels = vm.Channels.Take(80).Select(c => new { c.Id, c.Name, c.Kind, c.ParentId, c.Unread, c.Mentions, c.Muted, c.NotifyLevel, users = c.Users.Select(u => u.Name + " " + u.NameColor) }),
                dms = vm.Dms.Take(40).Select(d => new { d.Id, d.Name, d.IsGroup, d.Status, d.Unread, d.AvatarUrl, d.AvatarUrls }),
                friends = vm.Friends.Take(60).Select(f => new { f.Id, f.Name, f.Status, f.AvatarUrl }),
                oldestMessage = vm.Messages.Count == 0 ? null : vm.Messages[0].Id, firstUnread = vm.Messages.FirstOrDefault(m => m.IsFirstUnread)?.Id,
                messages = vm.Messages.Skip(Math.Max(0, vm.Messages.Count - 25)).Select(m => new { m.Id, m.Pending, m.SendFailed, m.ChannelId, m.Author, m.AuthorId, m.AvatarUrl, m.Text, m.IsSystem, m.ShowHeader, m.IsOp, m.TimeText, m.MentionsMe, m.IsFirstUnread, m.AuthorColor, m.IsBot, m.RoleIconUrl, m.IsFirstOfDay, m.DayText, roles = m.RoleMentions.Select(r => r.ToString()), chips = (m.Parts ?? new System.Collections.Generic.List<TextPart>()).Where(p => p.IsMention).Select(p => p.Mention + " " + p.Text + " " + p.MentionColor), attachments = m.Attachments.Count, attachmentUrls = m.Attachments.Select(a => a.Url), files = m.Attachments.Where(a => a.IsFile).Select(a => a + " " + a.Url), embeds = m.Embeds.Count, reactions = m.Reactions.Count, pills = m.Reactions.Select(r => r.ToString()), pillImages = m.Reactions.Select(r => r.ImageUrl), embedImages = m.Embeds.Select(e => e.ImageUrl), embedLinks = m.Embeds.Select(e => e.Url + (e.YouTubeId != null ? " yt:" + e.YouTubeId : "") + (e.IsPlaying ? " ▶" : "")), cards = m.Embeds.Select(e => new { e.Color, e.AuthorName, e.AuthorIconUrl, e.ThumbnailUrl, e.ImageUrl, desc = e.Description?.Length, fmts = e.DescriptionFormats?.Count, parts = e.DescriptionParts?.Count }), buttons = m.Buttons.Select(b => b.ToString()), posters = m.Attachments.Where(a => a.Poster != null).Select(a => a.Poster + (a.IsPlaying ? " ▶" : "")), stickers = m.Stickers.Select(x => x.Url), emojiParts = m.Parts?.Where(p => p.ImageUrl != null && p.Text.StartsWith(":")).Select(p => p.Text + " " + p.ImageUrl), m.ReplyTo, m.ReplyId, m.ReplyAvatarUrl, poll = m.Poll?.ToString(), sys = m.SystemInfo?.ToString(), formats = m.Formats?.Select(f => f.ToString()), styled = m.Parts?.Where(p => p.Style != TextStyle.None).Select(p => p.Style + ":" + p.Text) }),
                members = vm.Members.Take(60).Select(m => new { m.Id, m.Name, m.Status, m.AvatarUrl, m.NameColor, m.Activity, m.ActivityLabel, m.CustomStatus }), coloredMembers = vm.Members.Where(m => m.NameColor != null).Select(m => m.Id + " " + m.NameColor),
                openPostCard = vm.OpenPostCard == null ? null : new { vm.OpenPostCard.Title, vm.OpenPostCard.Author, vm.OpenPostCard.MessageCount, vm.OpenPostCard.Tags },
                posts = vm.Posts.Take(40).Select(p => new { p.Id, p.Title, p.Author, p.MessageCount, p.Age, p.Tags, p.Preview, p.ThumbnailUrl, p.Reaction, p.Unread }),
                voiceUsers = vm.VoiceUsers.Select(u => new { u.Name, u.Speaking, u.Muted, u.AvatarUrl, u.UserId, u.LocalMuted, u.Volume, u.Other, u.Effect, u.EffectEmoji }), sounds = vm.Sounds.Count, vm.SoundboardVolume,
                inputDevices = vm.InputDevices.Select(x => (x.Selected ? "*" : "") + x.Name), outputDevices = vm.OutputDevices.Select(x => (x.Selected ? "*" : "") + x.Name),
                vm.InputVolume, vm.OutputVolume, vm.DevicesAvailable, vm.InputVolumeAvailable,
                pinned = vm.Pinned.Select(m => new { m.Id, m.Author, m.Text }),
                reactorsEmoji = vm.ReactorsEmoji,
                emojiCategory = vm.EmojiCategory, emojiCategories = vm.EmojiCategories.Select(c => c.Key),
                emojis = vm.EmojiBrowser.Take(40).Select(e => new { e.Name, e.Id, e.Server, e.Usable, e.ImageUrl }), emojiCount = vm.EmojiBrowser.Count,
                gifs = vm.Gifs.Take(60).Select(g => new { g.Id, g.Page, g.Url }), gifCount = vm.Gifs.Count, vm.GifsDone,
                reactors = vm.Reactors.Select(r => new { r.Emoji, r.EmojiCount, r.Name, r.Username, r.AvatarUrl, r.EmojiUrl }),
            }, Formatting.None);
        });
    }
}
