using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge.Tests
{
    /// <summary>In-memory backend: records calls, returns canned lists. Lets the view-model / DSL be tested without Discord.</summary>
    public sealed class FakeBackend : IDiscordBackend, IWebAudio, IWebMemory, IWebCover
    {
        public List<string> Calls { get; } = new List<string>();
        public string Name { get; set; } = "fake";
        public Caps Caps { get; set; } = (Caps)long.MaxValue;
        public bool Available { get; set; } = true;
        public bool Running { get; set; } = true;
        public bool Has(Caps c) => (Caps & c) == c;
        public void ShowWindow(bool show) => Calls.Add("show=" + show);

        public List<ServerInfo> Servers = new List<ServerInfo> { new ServerInfo { Id = "100", Name = "Guild" } };
        public List<ChannelInfo> Channels = new List<ChannelInfo>
        {
            new ChannelInfo { Id = "199", GuildId = "100", Name = "Text", Kind = "category" },
            new ChannelInfo { Id = "200", GuildId = "100", Name = "general", CategoryId = "199", CategoryName = "Text" },
            new ChannelInfo { Id = "201", GuildId = "100", Name = "Lounge", IsVoice = true, Kind = "voice", Users = { new VoiceUser { Name = "a" } } },
            new ChannelInfo { Id = "202", GuildId = "100", Name = "ideas", Kind = "forum" },
        };
        public List<DmInfo> Dms = new List<DmInfo> { new DmInfo { Id = "300", Name = "friend" }, new DmInfo { Id = "301", Name = "crew", IsGroup = true, MemberCount = 3 } };
        public List<FriendInfo> Friends = new List<FriendInfo> { new FriendInfo { Id = "400", Name = "friend", Status = "online" } };
        public List<PostInfo> Posts = new List<PostInfo> { new PostInfo { Id = "500", GuildId = "100", ChannelId = "202", Title = "post" } };
        public List<MessageInfo> Messages = new List<MessageInfo> { new MessageInfo { Id = "1000", Author = "friend", Text = "hi" }, new MessageInfo { Id = "1001", Author = "me", Text = "hello", Mine = true } };
        public List<MemberInfo> Members = new List<MemberInfo> { new MemberInfo { Id = "400", Name = "friend", Activity = "Hollow Knight", ActivityLabel = "Playing Hollow Knight" } };
        public List<MemberInfo> MembersMore = new List<MemberInfo>();
        public VoiceState Voice = new VoiceState();
        /// <summary>The web page's sound (`IWebAudio`): `PageInVoice` = its own voice panel shows.</summary>
        public bool Muted { get; set; }
        public bool PageInVoice;
        public Task<bool> InVoiceAsync() => R("invoice", PageInVoice);
        public Task<string> AudioFactsAsync() => R("audiofacts", "page muted=" + Muted);
        public bool LowMemory { get; set; }
        public Task<WebMemory> MemoryAsync() => Task.FromResult(new WebMemory { RendererWs = 90, RendererCommit = 330, Low = LowMemory });
        /// <summary>A dialog of Discord's over the web page (`IWebCover`); null = none. Reads counted apart from `Calls`.</summary>
        public WebCover Cover; public int CoverReads;
        public Task<WebCover> CoverAsync() { CoverReads++; return Task.FromResult(Cover ?? new WebCover()); }
        public string Path = "/channels/@me/300";

        private Task<T> R<T>(string call, T v)
        {
            Calls.Add(call);
            if (Refuses != null && call.StartsWith(Refuses)) return Task.FromException<T>(new ModifierHeldException(call));
            if (Slow != null && call.StartsWith(Slow)) { Blocked.TrySetResult(call); return Held(v); }
            return Task.FromResult(v);
        }
        /// <summary>A call starting with `Refuses` ends like a desktop press refused for a held modifier.</summary>
        public string Refuses;
        /// <summary>A call starting with `Slow` waits for `Release` or for its command to be cut (like a backend wait loop).</summary>
        public string Slow;
        public readonly TaskCompletionSource<bool> Release = new TaskCompletionSource<bool>();
        public readonly TaskCompletionSource<string> Blocked = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        private async Task<T> Held<T>(T v) { var ct = Abort.Current; await Task.WhenAny(Release.Task, Task.Delay(-1, ct)); ct.ThrowIfCancellationRequested(); return v; }

        public Task<bool> IsLoggedInAsync() => R("login", true);
        public string Account { get; set; } = "fake";
        public Task<string> AccountAsync() => R("account", Account);
        public Task<HealthInfo> HealthAsync() => R("health", new HealthInfo { LoggedIn = true });
        /// <summary>Discord ignores Home and the Friends link (lost presses): the path stays, list reads come back unread.</summary>
        public bool NavFails;
        public Task<bool> GoHomeAsync() { if (!NavFails) Path = "/channels/@me"; return R("home", !NavFails); }
        public Task<string> PathAsync() => R("path", Path);
        /// <summary>Like Discord: a closed folder renders none of its servers.</summary>
        public Task<List<ServerInfo>> ServersAsync() => R("servers", Servers.Where(s => s.IsFolder || s.FolderId == null || Servers.Any(f => f.IsFolder && f.FolderId == s.FolderId && f.Expanded))
            .Select(s => s.IsFolder ? Newtonsoft.Json.JsonConvert.DeserializeObject<ServerInfo>(Newtonsoft.Json.JsonConvert.SerializeObject(s)) : s).ToList());   // folder rows as a read: fresh instances
        public bool FolderToggles = true;
        public Task<bool> ToggleFolderAsync(string id) { var f = Servers.Find(x => x.IsFolder && x.FolderId == id); if (f != null && FolderToggles) f.Expanded = !f.Expanded; return R("folder:" + id, f != null && FolderToggles); }
        public Task<bool> OpenGuildAsync(string id) { OnOpenGuild?.Invoke(); return R("guild:" + id, id != "999"); }   // 999 = a server the account is not in
        public System.Action OnOpenGuild;   // runs while Discord switches: what the view shows meanwhile
        public Task<ListWindow<ChannelInfo>> ChannelsAsync(string guild, bool more) => R("channels:" + guild + (more ? "+" : ""), W(more ? new List<ChannelInfo>() : Rendered()));
        public bool ChannelsDone => true;
        /// <summary>The edges every list read reports (`ListWindow`): `ToEnd` defaults to `FromTop`, so `FromTop` alone = the whole list.</summary>
        public bool FromTop; public bool? ToEnd;
        /// <summary>Edges for the next list reads, in turn (top, end); none left = `FromTop`/`ToEnd`.</summary>
        public Queue<(bool top, bool end)> Edges = new Queue<(bool top, bool end)>();
        private ListWindow<T> W<T>(List<T> rows)
        {
            if (rows == null) return null;
            var (top, end) = Edges.Count > 0 ? Edges.Dequeue() : (FromTop, ToEnd ?? FromTop);
            return new ListWindow<T>(rows, top, end);
        }
        public Task<bool> OpenChannelAsync(string g, string c) { if (OpenChannelFails) return R("ch:" + g + "/" + c, false); Path = "/channels/" + g + "/" + c; return R("ch:" + g + "/" + c, true); }
        /// <summary>Every channel open refused (a desktop press dropped: a sleeping page).</summary>
        public bool OpenChannelFails;
        public Task<bool> ToggleCategoryAsync(string g, string id) { var c = Channels.Find(x => x.Id == id); if (c != null) c.Collapsed = !c.Collapsed; return R("cat:" + id, c != null); }
        public Task<List<ChannelInfo>> RenderedChannelsAsync(string g) => R("rendered:" + g, Rendered());
        /// <summary>Like Discord: a collapsed group renders only its unread channels.</summary>
        private List<ChannelInfo> Rendered() => Channels.Where(c => c.CategoryId == null || !Channels.Any(k => k.Id == c.CategoryId && k.Collapsed) || c.Unread)
                                                        .Select(c => Newtonsoft.Json.JsonConvert.DeserializeObject<ChannelInfo>(Newtonsoft.Json.JsonConvert.SerializeObject(c))).ToList();
        public List<DmInfo> DmsMore = new List<DmInfo>();
        public Task<ListWindow<DmInfo>> DmsAsync(bool more) => R("dms" + (more ? "+" : ""), W(more ? DmsMore : Dms));
        public bool DmsDone => true;
        public Task<bool> OpenDmAsync(string id) { if (GoneDms.Contains(id)) return R("dm:" + id, false); Path = "/channels/@me/" + id; return R("dm:" + id, true); }
        public List<FriendInfo> FriendsMore = new List<FriendInfo>();
        public List<PostInfo> PostsMore = new List<PostInfo>();
        public Task<ListWindow<FriendInfo>> FriendsAsync(FriendsTab tab, bool more) { if (NavFails) return R("friends:" + tab.Key(), new ListWindow<FriendInfo>()); if (!more) Path = "/channels/@me"; return R("friends:" + tab.Key() + (more ? "+" : ""), W(more ? FriendsMore : Friends)); }
        public bool FriendsDone => true;
        public Task<bool> OpenFriendAsync(string id) => R("friend:" + id, true);
        /// <summary>What each *.above returns, in turn (the window after one step up); none left = the list's top.</summary>
        public Queue<List<ChannelInfo>> ChannelsAbove = new Queue<List<ChannelInfo>>();
        public Queue<List<DmInfo>> DmsAbove = new Queue<List<DmInfo>>();
        public Queue<List<FriendInfo>> FriendsAbove = new Queue<List<FriendInfo>>();
        public Queue<List<MemberInfo>> MembersAbove = new Queue<List<MemberInfo>>();
        public Task<ListWindow<ChannelInfo>> ChannelsAboveAsync(string guild) => R("channels^" + guild, ChannelsAbove.Count > 0 ? W(ChannelsAbove.Dequeue()) : null);
        public Task<ListWindow<DmInfo>> DmsAboveAsync() => R("dms^", DmsAbove.Count > 0 ? W(DmsAbove.Dequeue()) : null);
        public Task<ListWindow<FriendInfo>> FriendsAboveAsync(FriendsTab tab) => R("friends^" + tab.Key(), FriendsAbove.Count > 0 ? W(FriendsAbove.Dequeue()) : null);
        public Task<ListWindow<MemberInfo>> MembersAboveAsync() => R("members^", MembersAbove.Count > 0 ? W(MembersAbove.Dequeue()) : null);
        public Task<ListWindow<PostInfo>> PostsAsync(string g, string c, bool more) => R("posts:" + g + "/" + c, W(more ? PostsMore : Posts));
        public bool PostsDone => true;
        /// <summary>Like the desktop tier: a thread opened by title (`label:`) shows its real id in the path.</summary>
        public string ThreadId;
        public Task<bool> OpenPostAsync(string g, string id) { Path = "/channels/" + g + "/" + (id.StartsWith("label:") && ThreadId != null ? ThreadId : id); return R("post:" + g + "/" + id, true); }
        /// <summary>Like both tiers: a card opens the post in Discord's side panel, `/channels/&lt;g&gt;/&lt;forum&gt;/threads/&lt;post&gt;`.</summary>
        public Task<bool> OpenPostBesideAsync(string g, string forum, string id) { Path = "/channels/" + g + "/" + forum + "/threads/" + (id.StartsWith("label:") && ThreadId != null ? ThreadId : id); return R("postside:" + g + "/" + forum + "/" + id, true); }
        public Task<bool> LeavePanelAsync(bool full)
        {
            var i = Path?.IndexOf("/threads/") ?? -1; if (i < 0) return R(full ? "post.full" : "post.close", false);
            Path = full ? Path.Substring(0, Path.LastIndexOf('/', i - 1)) + "/" + Path.Substring(i + 9) : Path.Substring(0, i);
            return R(full ? "post.full" : "post.close", true);
        }
        public Task<List<MessageInfo>> MessagesAsync() => R("messages", Messages);
        /// <summary>What each msgs.older returns, in turn (the pager's whole list, like the real ones); none left = the conversation's start.</summary>
        public Queue<List<MessageInfo>> OlderPages = new Queue<List<MessageInfo>>();
        public Task<List<MessageInfo>> OlderAsync() => R("older", OlderPages.Count > 0 ? OlderPages.Dequeue() : null);
        public Task<ListWindow<MemberInfo>> MembersAsync(bool more) => R("members" + (more ? "+" : ""), W(more ? MembersMore : Members));
        public bool MembersDone => true;
        /// <summary>Discord's member panel; while open the poll carries `Members` as its rendered window.</summary>
        public bool MemberPanel = true;
        public Task<bool> ShowMembersAsync(bool show) { MemberPanel = show; return R("memberlist=" + show, true); }
        public Task<List<MessageInfo>> PinnedAsync() => R("pins", Messages);
        /// <summary>Two emojis of the server "Guild", locked where the picker opened (a DM, no Nitro).</summary>
        public Task<List<EmojiInfo>> ServerEmojisAsync(System.IProgress<List<EmojiInfo>> found = null)
        {
            foreach (var batch in EmojiBatches) { found?.Report(batch); AfterEmojiBatch?.Invoke(); }
            return R("server-emojis", ServerEmojiRows);
        }
        /// <summary>What the read reports while it goes (each a snapshot of everything found so far).</summary>
        public List<List<EmojiInfo>> EmojiBatches = new List<List<EmojiInfo>>();
        public System.Action AfterEmojiBatch;
        public List<EmojiInfo> ServerEmojiRows = new List<EmojiInfo>
        {
            new EmojiInfo { Id = "900", Name = "pog", Names = { "pog" }, Server = "Guild", Category = "server:Guild", Usable = false },
            new EmojiInfo { Id = "901", Name = "kek", Names = { "kek" }, Server = "Guild", Category = "server:Guild", Usable = false },
        };
        /// <summary>The picker read in a DM: a server's sticker (not sendable there, no Nitro), Discord's PNG and Lottie stickers.</summary>
        public List<StickerInfo> StickerRows = new List<StickerInfo>
        {
            new StickerInfo { Id = "700", Name = "grub", Format = 1, Pack = "Guild", ServerId = "100", Description = "a grub", Usable = false, Url = StickerInfo.ImageOf("700", 1) },
            new StickerInfo { Id = "701", Name = "Wave", Format = 1, Pack = "Wumpus", Description = "Wumpus waves", Url = StickerInfo.ImageOf("701", 1) },
            new StickerInfo { Id = "702", Name = "Smile", Format = 3, Pack = "Wumpus", Description = "Wumpus smiles", Url = StickerInfo.ImageOf("702", 3) },
        };
        public Task<List<StickerInfo>> StickersAsync() => R("stickers", StickerRows.Select(x => new StickerInfo { Id = x.Id, Name = x.Name, Format = x.Format, Pack = x.Pack, ServerId = x.ServerId, Description = x.Description, Usable = x.Usable, Url = x.Url }).ToList());
        public Task<string> SendStickerAsync(StickerInfo sticker) => R("sticker:" + sticker.Id, "\"ok(sticker)\"");
        public string FavoriteReply = "\"ok(favorite)\"";
        public Task<string> FavoriteAsync(FavoriteTarget t, bool on) => R((on ? "fav:" : "unfav:") + (t.Emoji?.Key ?? t.Sticker?.Id ?? (t.MessageId != null ? t.MessageId + "|" + t.Index : t.Src)), on ? FavoriteReply : FavoriteReply.Replace("ok(favorite)", "ok(unfavorite)"));
        /// <summary>Who reacted, any message: three of three thumbs-up people (the third arrives with "more") and one heart.</summary>
        public List<ReactorInfo> ReactorRows = new List<ReactorInfo>
        {
            new ReactorInfo { Emoji = "👍", EmojiCount = 3, Name = "A", Username = "a" }, new ReactorInfo { Emoji = "👍", EmojiCount = 3, Name = "B", Username = "b" },
            new ReactorInfo { Emoji = "❤️", EmojiCount = 1, Name = "C", Username = "c" }, new ReactorInfo { Emoji = "👍", EmojiCount = 3, Name = "D", Username = "d" },
        };
        /// <summary>Pages of two: the asked emoji's people (null = the first emoji) not in `have`.</summary>
        public int PeoplePage = 2;   // people per who-reacted / who-voted page
        public bool ReactorsFail;   // Discord's menu had no View Reactions (null page)
        public Task<List<ReactorInfo>> ReactorsAsync(string id, string emoji, IList<ReactorInfo> have) => R("reactors:" + id + "|" + emoji + (have == null ? "" : "+"),
            ReactorsFail ? null : ReactorRows.Where(r => r.Emoji == (emoji ?? ReactorRows[0].Emoji) && !(have ?? new ReactorInfo[0]).Any(x => x.Username == r.Username)).Take(PeoplePage).ToList());
        /// <summary>What the composer reads (polls and opens): typing names live here.</summary>
        public ComposerState Composer = new ComposerState { Present = true, Editable = true };
        public Task<ComposerState> ComposerAsync() => R("composer", Composer);
        public Task<PollResult> PollAsync(string lastId, string guild) => R("poll", new PollResult
        {
            AwayFromPresent = PollAway, LoggedIn = PollLoggedIn, Voice = Voice, Composer = Composer, Path = NoPollPath ? null : Path, Me = Me, MeAvatar = MeAvatar, RenderedMessages = Messages.Count,
            ChannelId = Messages.Count > 0 ? Messages[0].ChannelId : null,
            Tail = lastId == null ? new List<MessageInfo>() : Messages.FindAll(m => Snowflake.Compare(m.Id, lastId) > 0),
            Ids = Messages.ConvertAll(m => m.Id), Recent = Messages.GetRange(System.Math.Max(0, Messages.Count - 12), System.Math.Min(12, Messages.Count)),
            Channels = PollChannels, Dms = PollDms, DmPillsRead = PillsRead, Servers = PollServers, HomeMentions = HomeMentions, MemberList = MemberPanel, Members = MemberPanel ? Members.ConvertAll(m => Newtonsoft.Json.JsonConvert.DeserializeObject<MemberInfo>(Newtonsoft.Json.JsonConvert.SerializeObject(m))) : null,
            DmList = PollDmList, DmListTop = PollListTop, DmListEnd = PollListEnd,
            Friends = PollFriends, FriendsTab = PollFriendsTab, FriendsTop = PollListTop, FriendsEnd = PollListEnd,
        });
        /// <summary>Discord shows its Jump To Present bar (the poll's `AwayFromPresent`).</summary>
        public bool PollAway;
        public List<DmInfo> PollDmList;
        public List<FriendInfo> PollFriends;
        public string PollFriendsTab = "all";
        public bool PollListTop, PollListEnd;
        /// <summary>The user panel's avatar as the web poll reads it (the desktop tier carries none).</summary>
        public string MeAvatar; public string Me = "me";
        public List<UnreadRow> PollChannels = new List<UnreadRow>();
        /// <summary>Home's mention badge as the poll reads it.</summary>
        public int HomeMentions;
        public List<UnreadRow> PollDms = new List<UnreadRow>(), PollServers = new List<UnreadRow>();
        public bool PollLoggedIn = true;
        /// <summary>Desktop: the pill read came from a rendered column (false: booting, absent pills say nothing).</summary>
        public bool PillsRead = true;
        /// <summary>Like the desktop tier when the document's URL is unreadable: the poll carries no path (it comes only from PathAsync).</summary>
        public bool NoPollPath;
        public Task<VoiceState> VoiceAsync() => R("voice", Voice);
        public string JoinResult = "ok";
        public Task<string> JoinVoiceAsync(ChannelInfo ch) => R("join:" + ch.Name, JoinResult);
        public Task<bool> LeaveVoiceAsync() => R("leave", Voice.Connected);   // like the real tiers: nothing to leave → false
        public Task<bool> ToggleMuteAsync() => R("mute", true);
        public Task<bool> ToggleDeafenAsync() => R("deafen", true);
        public Task<bool?> SetMuteAsync(bool on) => R("mute=" + on, (bool?)on);
        public Task<bool?> SetDeafenAsync(bool on) => R("deafen=" + on, (bool?)on);
        public bool CallConnects;   // a call joins at once (Voice.Connected), as Discord's own Call button does
        public Task<bool> CallAsync() { if (CallConnects) { Voice = Voice.With(); Voice.Connected = true; } return R("call", true); }
        public Task<bool> DismissAsync() { var ok = Voice.Ringing; if (ok) Voice = new VoiceState(); return R("dismiss", ok); }
        public Task<bool> AnswerAsync() { var ok = Voice.IncomingCall; if (ok) Voice = new VoiceState { Connected = true }; return R("answer", ok); }   // like Discord: joined, nothing waits
        public List<ShareSource> Sources = new List<ShareSource> { new ShareSource { Id = "window:Game", Name = "Game", Kind = "window" }, new ShareSource { Id = "screen:1", Name = "Screen 1", Kind = "screen" } };
        public Task<List<ShareSource>> ShareSourcesAsync() => R("sources", Sources);
        public bool ShareFails;
        public Task<bool> ShareAsync(string id, bool audio) => R("share:" + id + (audio ? "+audio" : ""), !ShareFails);
        public bool StopShareFails;
        public Task<bool> StopShareAsync() => R("stopshare", !StopShareFails);
        public Task<bool> CancelShareAsync() => R("cancelshare", true);
        public Task<bool> WatchStreamAsync(string username) => R("watch:" + username, true);
        public bool Large;
        public void LargeVideo(bool on) => Large = on;
        public bool CallChatFails;
        public Task<bool> CallChatAsync(bool hide) => R("callchat:" + (hide ? "hide" : "show"), !CallChatFails);
        public Task<List<VideoFeed>> VideosAsync() => R("videos", Voice.Videos);
        public bool FocusFails;
        public int FocusMs;   // a press that takes a while (quick clicks land during it)
        public async Task<bool> FocusVideoAsync(string username, bool stream, bool on) { var r = await R("focus:" + username + (stream ? ":stream" : ":camera") + (on ? ":on" : ":off"), !FocusFails); if (FocusMs > 0) await Task.Delay(FocusMs); return r; }
        public Task<string> CameraAsync(bool on) { if (!Voice.Connected) return R("camera:" + on, "not-in-call"); Voice = Voice.With(); Voice.Camera = on; return R("camera:" + on, "ok"); }
        public List<DeviceInfo> Devices = new List<DeviceInfo> { new DeviceInfo { Name = "Mic A", Selected = true }, new DeviceInfo { Name = "Mic B" } };
        public int InVol = 100, OutVol = 100;
        public Task<List<DeviceInfo>> DevicesAsync(DeviceKind kind, string pick)
        {
            foreach (var d in Devices) { d.Kind = kind; if (pick != null) d.Selected = d.Name == pick; }
            return R("devices:" + kind + (pick == null ? "" : "=" + pick), Devices);
        }
        public Task<int?> VolumeAsync(bool output, int? set)
        {
            if (set != null) { if (output) OutVol = set.Value; else InVol = set.Value; }
            return R("volume:" + (output ? "out" : "in") + (set == null ? "" : "=" + set), (int?)(output ? OutVol : InVol));
        }
        public async Task<AudioMenu[]> AudioAsync() => new[] { await Menu(false), await Menu(true) };
        /// <summary>Per-person settings by name (a name absent here = Discord shows no such person → null).</summary>
        public Dictionary<string, UserVoiceState> People = new Dictionary<string, UserVoiceState>();
        public Task<UserVoiceState> UserVoiceAsync(string name, string userId, bool? mute, int? volume, ChannelInfo room = null)
        {
            var key = "uservoice:" + name + (mute == null ? "" : " mute=" + mute) + (volume == null ? "" : " vol=" + volume) + (room == null ? "" : " in=" + room.Id);
            if (!People.TryGetValue(name, out var p)) return R(key, (UserVoiceState)null);
            if (mute != null) p.Muted = mute.Value; if (volume != null) p.Volume = volume;
            return R(key, new UserVoiceState { Muted = p.Muted, Volume = p.Volume });
        }
        /// <summary>The soundboard picker's cells (null = it cannot be read); a play answers `SoundReply`.</summary>
        public List<SoundInfo> SoundRows = new List<SoundInfo>
        {
            new SoundInfo { Id = "1", Name = "quack", Emoji = "🦆", Section = "Discord Sounds" },
            new SoundInfo { Id = "2", Name = "airhorn", Emoji = "🔊", Section = "Discord Sounds" },
            new SoundInfo { Id = "900000000000000001", Name = "BS", Section = "Other Server", Locked = true },
        };
        public string SoundReply = "\"ok(sound)\"";
        public int SoundboardVol = 100;
        public Task<List<SoundInfo>> SoundsAsync() => R("sounds", SoundRows?.Select(x => new SoundInfo { Id = x.Id, Name = x.Name, Emoji = x.Emoji, Section = x.Section, Locked = x.Locked }).ToList());
        public Task<string> PlaySoundAsync(SoundInfo sound) => R("sound:" + sound.Id, SoundReply);
        public Task<int?> SoundboardVolumeAsync(int? set) { if (set != null) SoundboardVol = set.Value; return R("soundvol" + (set == null ? "" : "=" + set), (int?)SoundboardVol); }
        /// <summary>Notification settings by target (absent = Discord shows no such row → null).</summary>
        public Dictionary<string, NotifyState> Notify = new Dictionary<string, NotifyState>();
        public Task<NotifyState> NotifyAsync(string target, string mute, string level, string flag = null, bool on = false)
        {
            var key = "notify:" + target + (mute == null ? "" : " mute=" + mute) + (level == null ? "" : " level=" + level) + (flag == null ? "" : " " + flag + "=" + on);
            if (!Notify.TryGetValue(target, out var n)) return R(key, (NotifyState)null);
            if (mute != null) n.Muted = mute != "off"; if (level != null) n.Level = level; if (flag != null) n.Flags[flag] = on;
            return R(key, new NotifyState { Muted = n.Muted, Level = n.Level, Flags = new Dictionary<string, bool>(n.Flags) });
        }
        private async Task<AudioMenu> Menu(bool output) => new AudioMenu { Devices = new List<DeviceInfo>(await DevicesAsync(output ? DeviceKind.Output : DeviceKind.Input, null)), Level = await VolumeAsync(output, null) };
        /// <summary>What SendAsync / ReactAsync / EditAsync answer (Discord refusing: "\"send-failed\"").</summary>
        public string SendReply = "\"ok\"", ReactReply = "\"ok\"", EditReply = "\"ok(edit)\"";
        /// <summary>The channel the VM last said it has open (`Expect`); "none" until then.</summary>
        public string Expected = "none";
        public void Expect(string channel) { if (channel != null) Expected = channel; }
        public Task<string> SendAsync(string text) => R("send:" + text, SendReply);
        /// <summary>What SendFilesAsync answers (Discord refusing a file: "\"upload-refused\"").</summary>
        public string FilesReply = "\"ok(files)\"";
        public Task<string> SendFilesAsync(string text, IList<string> paths) => R("files:" + text + "|" + string.Join(",", paths.Select(System.IO.Path.GetFileName)), FilesReply);
        public Task<string> ReplyAsync(string id, string text, bool ping = true) => R("reply:" + id + "|" + text + (ping ? "" : "|noping"), "\"ok(reply)\"");
        public Task<string> ReactAsync(string id, string emoji) => R("react:" + id + "|" + emoji, ReactReply);
        public Task<string> EditAsync(string id, string text) => R("edit:" + id + "|" + text, EditReply);
        public Task<string> EditLastAsync(string text) => R("editlast:" + text, "\"ok\"");
        /// <summary>Like Discord's message menu: only the item that applies exists.</summary>
        public HashSet<string> PinnedIds = new HashSet<string>();
        public Task<string> PinAsync(string id, bool pin)
        {
            MenuOpened();
            if (pin == PinnedIds.Contains(id)) return R((pin ? "pin:" : "unpin:") + id, pin ? "\"pin-not-available (already pinned, or not rendered)\"" : "\"unpin-not-available (not pinned, or not rendered)\"");
            if (pin) PinnedIds.Add(id); else PinnedIds.Remove(id);
            return R((pin ? "pin:" : "unpin:") + id, pin ? "\"ok(pin)\"" : "\"ok(unpin)\"");
        }
        public Task<string> DeleteAsync(string id) { Messages.RemoveAll(m => m.Id == id); return R("delete:" + id, "\"ok(delete)\""); }   // like Discord: the row is gone
        /// <summary>Like Discord: the file leaves the message's row (copied: the shown row keeps its own list).</summary>
        public Task<string> RemoveAttachmentAsync(string id, AttachmentInfo a)
        {
            var m = Messages.FirstOrDefault(x => x.Id == id);
            if (m != null) { var copy = new MessageInfo { Id = m.Id, ChannelId = m.ChannelId, Author = m.Author, AuthorId = m.AuthorId, Text = m.Text, Mine = m.Mine, Attachments = m.Attachments.Where(x => x.Url != a.Url).ToList() }; Messages[Messages.IndexOf(m)] = copy; }
            return R("removeattachment:" + id + "|" + a.Name, "\"ok(remove-attachment)\"");
        }
        public Task<bool> MarkReadAsync(bool server) => R("read:" + server, true);
        /// <summary>Like Discord: the "new" divider moves right before that row.</summary>
        public Task<string> MarkUnreadAsync(string id) { foreach (var m in Messages) m.IsFirstUnread = m.Id == id; return R("unread:" + id, "\"ok(unread)\""); }
        /// <summary>What the next message menu shows (any message action "opens" one): handed out once by TakeQuickReactions.</summary>
        public QuickReactRead MenuShows;
        private QuickReactRead _quick;
        private void MenuOpened() { if (MenuShows != null) _quick = MenuShows; }
        public Task<string> QuickReactAsync(string id, int slot) { MenuOpened(); return R("quickreact:" + id + "|" + slot, "\"ok(quickreact)\""); }
        public QuickReactRead TakeQuickReactions() { var q = _quick; _quick = null; return q; }
        /// <summary>The last forward's destination (the VM's ForwardTarget).</summary>
        public ForwardTarget Forwarded;
        public Task<string> ForwardAsync(string id, ForwardTarget to, string text) { Forwarded = to; return R("forward:" + id + "|" + to + (string.IsNullOrEmpty(text) ? "" : "|" + text), "\"ok(forward)\""); }
        public Task<string> VotePollAsync(string id, IList<int> answers) => R("vote:" + id + "|" + string.Join(",", answers), "\"ok(vote)\"");
        public Task<string> UnvotePollAsync(string id) => R("unvote:" + id, "\"ok(unvote)\"");
        public Task<string> PollViewAsync(string id, bool results) => R("pollview:" + id + "|" + results, "\"ok\"");
        public List<ReactorInfo> VoterRows = new List<ReactorInfo>();   // Emoji = the answer's text (as the dialog's tab names it)
        public Task<List<ReactorInfo>> PollVotersAsync(string id, int answer, IList<ReactorInfo> have) => R("voters:" + id + "|" + answer + (have == null ? "" : "+"),
            VoterRows.Where(r => r.Emoji == VoterRows.Select(x => x.Emoji).Distinct().ElementAtOrDefault(answer - 1) && !(have ?? new ReactorInfo[0]).Any(x => x.Username == r.Username)).Take(PeoplePage).ToList());
        public Task<bool> OpenMentionAsync(string id, int index) => R("mention:" + id + "|" + index, true);
        /// <summary>Like Discord: a thread box or a popout row lands on the thread's own path (full view).</summary>
        public string ThreadOpened = "600";
        public List<ChannelInfo> ThreadRows = new List<ChannelInfo> { ChannelInfo.Listed("chat", "1 joined threads"), ChannelInfo.Listed("old", "older threads") };
        public Task<string> OpenThreadAsync(string id) { if (ThreadOpened != null) Path = "/channels/100/" + ThreadOpened; return R("thread:" + id, ThreadOpened == null ? null : Path); }
        public Task<List<ChannelInfo>> ThreadsAsync(int pages) => R("threads:" + pages, ThreadRows.Take(1 + pages).Select(r => ChannelInfo.Listed(r.Name, r.CategoryName)).ToList());
        public Task<string> OpenListedThreadAsync(string name, int pages) { var ok = ThreadRows.Any(r => r.Name == name) && ThreadOpened != null; if (ok) Path = "/channels/100/" + ThreadOpened; return R("pick:" + name, ok ? Path : null); }
        /// <summary>What a revealed spoiler holds: the next read of that message fills it.</summary>
        public string SpoilerText = "boo";
        public Task<bool> RevealSpoilerAsync(string id, int hidden)
        {
            var m = Messages.FirstOrDefault(x => x.Id == id); var s = m?.Formats?.Where(f => f.Kind == "spoiler" && f.Length == 0).OrderBy(f => f.At).ElementAtOrDefault(hidden);
            if (s != null) { foreach (var o in m.Formats) if (!ReferenceEquals(o, s) && o.At >= s.At) o.At += SpoilerText.Length; m.Text = m.Text.Insert(s.At, SpoilerText); s.Length = SpoilerText.Length; }
            return R("spoiler:" + id + "|" + hidden, s != null);
        }
        public bool AtPresent = true;
        /// <summary>What Discord's reply preview jumps to (`ReplyTargetAsync`); null = nothing flashed.</summary>
        public string ReplyTarget;
        public Task<string> ReplyTargetAsync(string id) => R("replytarget:" + id, ReplyTarget);
        public Task<bool> JumpToPresentAsync() => R("present", AtPresent);
        public Task<string> StartDmAsync(string name) => R("startdm:" + name, StartDmReply);
        public string StartDmReply = "\"ok\"";
        public Task<string> AddFriendAsync(string name) => R("addfriend:" + name, AddFriendReply);
        public string AddFriendReply = "\"ok\"";
        public Task<string> CreateGroupDmAsync(IList<string> names) { Path = "/channels/@me/" + GroupId; return R("group:" + string.Join(",", names), "\"ok:" + GroupId + "\""); }   // the app returns the new group's id
        public string GroupId = "777";
        public Task<string> CloseDmAsync(string id) { var d = Dms.Find(x => x.Id == id); var ok = d != null && !d.IsGroup; if (ok) Dms.Remove(d); return R("closedm:" + id, d == null ? "\"dm-not-found\"" : d.IsGroup ? "\"item-not-available\"" : "\"ok\""); }
        public Task<string> LeaveGroupAsync(string id) { var d = Dms.Find(x => x.Id == id); var ok = d != null && d.IsGroup; if (ok) Dms.Remove(d); return R("leave:" + id, d == null ? "\"dm-not-found\"" : ok ? "\"ok\"" : "\"not-a-group\""); }
        /// <summary>A 1:1 DM grows into a new group (`GroupId`); a group stays itself.</summary>
        public Task<string> AddToDmAsync(string id, IList<string> names) { var d = Dms.Find(x => x.Id == id); var made = d != null && d.IsGroup ? id : GroupId; if (d != null && d.IsGroup && !AddsShort) d.MemberCount += names.Count; Path = "/channels/@me/" + made; return R("add:" + id + "|" + string.Join(",", names), d == null ? "\"dm-not-found\"" : "\"ok:" + made + "\""); }
        /// <summary>Discord took nobody (a stranger): the group's count stays.</summary>
        public bool AddsShort;
        public Task<string> RemoveFromGroupAsync(string id, string name) => R("remove:" + id + "|" + name, RemoveReply);
        public string RemoveReply = "\"ok\"";
        /// <summary>DMs whose open finds them nowhere in Discord (closed or left there).</summary>
        public HashSet<string> GoneDms = new HashSet<string>();
        public bool TakeGoneDm(string id) => GoneDms.Remove(id);
        public string MyStatus { get; set; } = "online"; public string MyCustomStatus { get; set; } = "";
        public Task<string> SetStatusAsync(string status) { var ok = DiscordActions.KnownStatus(status); if (ok) MyStatus = status; return R("status:" + status, ok ? "ok" : "unknown-status"); }
        public Task<string> SetCustomStatusAsync(string text) { MyCustomStatus = (text ?? "").Trim(); return R("custom:" + MyCustomStatus, "ok"); }
    }
}
