using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>A view-model over two FakeBackends (web, desktop) and a fresh store; each view-model test class derives from it, all in one collection (one at a time, as when they were one class).</summary>
    public abstract class ViewModelTestBase : IDisposable, IAsyncLifetime
    {
        protected readonly FakeBackend _web = new FakeBackend { Name = "web" };
        protected readonly FakeBackend _desktop = new FakeBackend { Name = "desktop", Caps = Caps.Read | Caps.Voice | Caps.Poll | Caps.Pins | Caps.Volume };
        protected readonly string _db = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", Guid.NewGuid().ToString("N") + ".db");
        protected readonly CacheStore _cache;
        protected readonly BridgeViewModel _vm;

        protected ViewModelTestBase()
        {
            _cache = new CacheStore(_db);
            _vm = new BridgeViewModel(_web, _desktop, _cache, null) { Mode = BridgeViewModel.BackendMode.Web };
        }
        private bool _disposed;
        public Task InitializeAsync() => Task.CompletedTask;
        public async Task DisposeAsync() { await _vm.StopAsync(); Dispose(); }
        public void Dispose() { if (_disposed) return; _disposed = true; _cache.Dispose(); try { File.Delete(_db); } catch { } }

        protected static System.Collections.Generic.List<MessageInfo> Rows(string channel, params string[] ids) =>
            ids.Select(id => new MessageInfo { Id = id, ChannelId = channel, Author = "x", Text = "t" + id }).ToList();
        protected static async Task Within(Task t, string what)
        {
            Assert.True(await Task.WhenAny(t, Task.Delay(5000)) == t, what + " did not finish");
            await t;
        }
        protected static async Task Until(Func<bool> condition, string what) => Assert.True(await Wait.UntilAsync(() => Task.FromResult(condition()), 5000, 10), what + " did not finish");
    }

    /// <summary>DSL + catalog against FakeBackend: every element command is known, selection fills parameters, history records what was seen.</summary>
    [Collection("ViewModel")]
    public class ViewModelTests : ViewModelTestBase
    {
        [Fact]
        public async Task Members_follow_Discords_member_list_while_it_is_open()
        {
            await _vm.RunAsync("dms.list"); await _vm.RunAsync("dm.open:301");          // a group DM: it has a member list
            await _vm.RefreshLightAsync();                                              // the open reads no members: the poll after it carries the panel
            Assert.True(_vm.MemberListAvailable); Assert.Equal("friend", _vm.Members.Single().Name);
            _web.Members = new List<MemberInfo> { new MemberInfo { Id = "400", Name = "friend", Status = "idle", Activity = "Hollow Knight", ActivityLabel = "Playing Hollow Knight" } };
            await _vm.RefreshLightAsync();                                              // panel open: the poll carries the change
            Assert.True(_vm.MemberListShown); Assert.Equal("idle", _vm.Members.Single().Status); Assert.Equal("Playing Hollow Knight", _vm.Members.Single().ActivityLabel);
            _web.Members = new List<MemberInfo> { new MemberInfo { Id = "400", Name = "friend", Status = "idle", CustomStatus = "\U0001F3B8 practicing" } }; await _vm.RefreshLightAsync();
            Assert.False(_vm.Members.Single().HasActivity); Assert.Equal("\U0001F3B8 practicing", _vm.Members.Single().Subtext);
            _web.Members = new List<MemberInfo> { new MemberInfo { Id = "400", Name = "friend", Status = "idle" } }; await _vm.RefreshLightAsync();
            Assert.Null(_vm.Members.Single().Subtext);                                  // cleared in Discord: gone
            await _vm.RunAsync("members.hide");
            Assert.Contains("memberlist=False", _web.Calls); Assert.False(_vm.MemberListShown);
            _web.Members = new List<MemberInfo> { new MemberInfo { Id = "400", Name = "friend", Status = "offline" } }; await _vm.RefreshLightAsync();          // closed: nothing polled, the list as last seen
            Assert.Equal("idle", _vm.Members.Single().Status);
            await _vm.RunAsync("members.show");
            Assert.True(_vm.MemberListShown); Assert.Equal("offline", _vm.Members.Single().Status);
            await _vm.RunAsync("dm.open:300"); Assert.False(_vm.MemberListAvailable);  // a 1:1 DM has none
            Assert.True(_vm.CallsHere); Assert.False(_vm.ThreadsHere); Assert.True(_vm.Run.CanExecute("voice.call"));
        }

        [Fact]
        public void A_polled_member_window_updates_people_without_inferring_departures()
        {
            MemberInfo M(string id, string status = "online", string cat = null) => new MemberInfo { Id = id, Name = id, Status = status, CategoryName = cat };
            var list = new List<MemberInfo> { new MemberInfo { Id = "category:Online", Name = "Online", Kind = "category", Count = 3 }, M("a", cat: "Online"), M("b", cat: "Online"), M("c", cat: "Online"), M("d", "offline", "Offline") };
            var merged = BridgeViewModel.MergeWindow(list, new ListWindow<MemberInfo>(new[] { M("b", "idle"), M("c") }));   // a window below its header: the group comes from above
            Assert.Equal(new[] { "category:Online", "a", "b", "c", "d" }, merged.Select(m => m.Id));
            Assert.Equal("idle", merged[2].Status); Assert.Equal("Online", merged[2].CategoryName);
            merged = BridgeViewModel.MergeWindow(list, new ListWindow<MemberInfo>(new[] { M("a"), M("x"), M("c") }));       // b may have moved outside the rendered window
            Assert.Equal(new[] { "category:Online", "a", "x", "c", "b", "d" }, merged.Select(m => m.Id));
            Assert.Equal(new[] { "category:Online", "a", "b", "c", "d", "y" }, BridgeViewModel.MergeWindow(list, new ListWindow<MemberInfo>(new[] { M("y") })).Select(m => m.Id));   // no shared ids does not prove a departure
        }

        [Fact]
        public async Task More_pages_overlapping_the_shown_members_and_posts_add_each_row_once()
        {
            _web.Members = new List<MemberInfo> { new MemberInfo { Id = "user:ann", Name = "ann" }, new MemberInfo { Id = "1", Name = "bob" } };
            _web.MembersMore = new List<MemberInfo> { new MemberInfo { Id = "700000000000000007", Name = "ann", ExactUsername = "ann" }, new MemberInfo { Id = "1", Name = "bob" }, new MemberInfo { Id = "2", Name = "cy" } };
            await _vm.RunAsync("ch.open:100/200"); await _vm.RunAsync("members.more");
            Assert.Equal(new[] { "700000000000000007", "1", "2" }, _vm.Members.Select(m => m.Id));   // the username-keyed row became its snowflake row; bob once
            _web.PostsMore = new List<PostInfo> { new PostInfo { Id = "500", GuildId = "100", ChannelId = "202", Title = "post" }, new PostInfo { Id = "501", GuildId = "100", ChannelId = "202", Title = "next" } };
            await _vm.RunAsync("ch.open:100/202"); await _vm.RunAsync("posts.more");
            Assert.Equal(new[] { "500", "501" }, _vm.Posts.Select(p => p.Id));
        }

        [Fact]
        public async Task Member_group_headers_are_never_people_and_pages_keep_their_group()
        {
            _web.Members = new List<MemberInfo> { new MemberInfo { Id = "category:Mods", Name = "Mods", Kind = "category", Count = 2 }, new MemberInfo { Id = "0", Name = "ann", CategoryName = "Mods" } };
            _web.MembersMore = new List<MemberInfo> { new MemberInfo { Id = "1", Name = "bob" }, new MemberInfo { Id = "category:Online", Name = "Online", Kind = "category", Count = 9 }, new MemberInfo { Id = "2", Name = "cy" } };
            await _vm.RunAsync("ch.open:100/200"); await _vm.RunAsync("members.more");
            Assert.Equal(new[] { "Mods", "Mods", "Mods", "Online", "Online" }, _vm.Members.Select(m => m.IsCategory ? m.Name : m.CategoryName));   // bob's header scrolled away: the row above names it
            var header = _vm.Members[0];
            Assert.Equal("Mods — 2", header.ToString()); Assert.Empty(header.Actions); Assert.Null(header.OpenCommand);
            BridgeElements.ListElement.Select(_vm, header); Assert.Null(_vm.SelectedMember);
            _web.Calls.Clear(); BridgeElements.ListElement.Open(_vm, ElementCatalog.Find("Members"), header);   // returns before running anything
            Assert.DoesNotContain(_web.Calls, c => c.StartsWith("start"));
            await _vm.RunAsync("select.member:Mods"); Assert.Null(_vm.SelectedMember);
            await _vm.RunAsync("select.member:0"); Assert.Equal("ann", _vm.SelectedMember.Name);
        }

        [Fact]
        public async Task Every_item_offers_its_actions_and_they_run()
        {
            _web.Dms[0].Unread = true;
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dm.open:300"); await _vm.RunAsync("friends.list:all");
            var dm = _vm.Dms.First(d => d.Id == "300");
            Assert.Equal(new[] { "open", "call", "read", "mute", "add", "close", "copyid" }, dm.Actions.Select(a => a.Key));
            Assert.Equal("Call", dm.Actions[1].Label); Assert.Equal(dm.CallCommand, dm.Actions[1].Command);
            Assert.Equal(new[] { "open", "call", "mute", "add", "leave", "copyid" }, _vm.Dms.First(d => d.Id == "301").Actions.Select(a => a.Key));   // nothing unread
            Assert.Equal(new[] { "message", "call" }, _vm.Friends[0].Actions.Select(a => a.Key));
            var msg = _vm.Messages.First(m => m.Id == "1000");
            Assert.Equal(new[] { "reply", "edit", "react", "pin", "forward", "unread", "copy", "delete" }, msg.Actions.Select(a => a.Key));   // author unknown: Discord decides
            Assert.True(msg.Actions.Last().Confirm);

            _web.Calls.Clear(); await _vm.RunAsync(dm.CallCommand);
            Assert.Equal(new[] { "dm:300", "call" }, _web.Calls.Where(c => c == "dm:300" || c == "call"));   // opened, then called
            _web.Calls.Clear(); await _vm.RunAsync("guild.read:100"); Assert.Equal(new[] { "guild:100", "read:True" }, _web.Calls.Where(c => c == "guild:100" || c.StartsWith("read:")));
            _web.Calls.Clear(); await _vm.RunAsync("guild.read:999"); Assert.DoesNotContain(_web.Calls, c => c.StartsWith("read:"));   // the open failed: nothing marked

            var asked = 0; _vm.Confirm = _ => { asked++; return false; };
            _vm.Run.Execute(msg.Actions.Last()); Assert.Equal(1, asked); Assert.DoesNotContain(_web.Calls, c => c.StartsWith("delete:"));
            _vm.Confirm = _ => true; _vm.Run.Execute(msg.Actions.First(a => a.Key == "reply")); await Until(() => _vm.ComposeMode == BridgeViewModel.ComposeKind.Reply, "reply action"); Assert.Equal(BridgeViewModel.ComposeKind.Reply, _vm.ComposeMode);

            Assert.True(_vm.Select("dm", "301")); Assert.Equal(new[] { "open", "call", "mute", "add", "leave", "copyid" }, _vm.SelectedActions.Select(a => a.Key));   // the strip follows the selection
            Assert.True(_vm.Run.CanExecute("msg.send")); _vm.Mode = BridgeViewModel.BackendMode.Desktop; Assert.False(_vm.Run.CanExecute("msg.send")); Assert.True(_vm.Run.CanExecute("voice.mute"));
        }

        [Fact]
        public async Task Every_catalog_command_is_known()
        {
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dm.open:300"); await _vm.RunAsync("guild.open:100");
            await _vm.RunAsync("ch.open:100/200"); await _vm.RunAsync("members.more"); await _vm.RunAsync("ch.open:100/202"); await _vm.RunAsync("friends.list:all"); await _vm.RunAsync("search:hi"); await _vm.RunAsync("audio.devices"); await _vm.RunAsync("audio.devices:camera");
            foreach (var kind in new[] { "server:100", "channel:200", "voice:201", "dm:300", "friend:400", "member:400", "post:500", "message:1000", "hit:1000", "input:Mic A", "output:Mic A", "camera:Mic A" })
                Assert.True(_vm.Select(kind.Split(':')[0], kind.Split(':')[1]), kind);
            _vm.ComposeText = "x"; _vm.StartDmName = "friend"; _vm.SearchText = "hi"; _vm.SelectedMessage.ReplyId = "1001";   // msgs.jump: a reply selected
            foreach (var cmd in ElementCatalog.All.Where(x => x.Command != null && (x.Kind == ElementCatalog.Kind.Button || x.Kind == ElementCatalog.Kind.Toggle || x.Kind == ElementCatalog.Kind.Slider || x.Kind == ElementCatalog.Kind.Choice))
                                     .SelectMany(x => x.Kind == ElementCatalog.Kind.Toggle ? new[] { x.Command, x.OffCommand } : new[] { x.Command })
                                     .Concat(ElementCatalog.All.Where(x => x.Load != null).Select(x => x.Load)))
            {
                await _vm.RunAsync(cmd);
                Assert.False(_vm.Status.StartsWith("unknown command"), cmd + " → " + _vm.Status);
                Assert.False(_vm.Status.StartsWith("select a"), cmd + " → " + _vm.Status);
                Assert.False(_vm.Status.Contains("failed:"), cmd + " → " + _vm.Status);
            }
            foreach (var e in ElementCatalog.All.Where(x => x.Kind == ElementCatalog.Kind.Search))
                Assert.IsType<SearchScope>(typeof(BridgeViewModel).GetProperty(e.Path)?.GetValue(_vm));
        }

        [Fact]
        public async Task Search_boxes_suggest_from_what_is_known_and_a_pick_runs_the_items_verb()
        {
            _web.Dms.Add(new DmInfo { Id = "302", Name = "Éva Lind" });
            await _vm.RunAsync("refresh"); await _vm.RunAsync("guild.open:100");
            _vm.FindDm.Query = "ev"; Assert.Empty(_vm.FindDm.Suggestions);                          // waits for typing to pause
            _vm.Typed(); Assert.Equal(new[] { "302" }, _vm.FindDm.Suggestions.Cast<DmInfo>().Select(d => d.Id));   // case and accents fold
            _vm.FindDm.Query = "lin"; _vm.Typed(); Assert.Single(_vm.FindDm.Suggestions);            // a word's start
            _vm.FindDm.Query = ""; Assert.False(_vm.FindDm.HasSuggestions);                         // cleared at once

            await _vm.RunAsync("find.all:i");
            Assert.Equal("202", ((ChannelInfo)_vm.FindAnything.Suggestions[0]).Id);                 // "ideas" starts with it; "friend", "Guild" only hold it
            Assert.DoesNotContain(_vm.FindAnything.Suggestions, x => x is ChannelInfo c && c.IsCategory);

            await _vm.RunAsync("find.channel:gen"); Assert.Equal("200", ((ChannelInfo)Assert.Single(_vm.FindChannel.Suggestions)).Id);
            await _vm.RunAsync("ch.open:100/202"); await _vm.RunAsync("find.channel.pick");
            Assert.Equal("100/200", _vm.OpenConversation); Assert.Equal("", _vm.FindChannel.Query); Assert.Empty(_vm.FindChannel.Suggestions);

            _vm.StartDmName = "crew, fri"; _vm.Typed();                                               // a group DM is typed name by name
            Assert.IsType<DmInfo>(_vm.FindStartDm.Suggestions[0]);                                     // friends list not read yet: the DM row
            await _vm.RunAsync("find.startdm.pick"); Assert.Equal("crew, friend", _vm.StartDmName);

            await _vm.RunAsync("find.emoji::thumbsup");
            Assert.Contains(_vm.FindEmoji.Suggestions, x => x is EmojiInfo em && em.Names.Contains("thumbsup"));
            await _vm.RunAsync("find.nothing:x"); Assert.Equal("refused", _vm.LastResult);
        }

        [Fact]
        public void A_partial_window_updates_rows_without_deleting_missing_ids()
        {
            List<string> O(string[] list, params string[] window) => BridgeViewModel.Overlay(list, window, x => x);
            var known = new[] { "a", "b", "c", "d", "e" };
            Assert.Equal(new[] { "a", "b", "c", "x", "d", "e" }, O(known, "c", "x", "d"));   // a new row inside the window
            Assert.Equal(new[] { "a", "b", "d", "c", "e" }, O(known, "b", "d"));                  // c may have moved outside the window
            Assert.Equal(new[] { "a", "b", "c", "d", "e", "y", "z" }, O(known, "y", "z"));   // nothing in common: below the known rows
            Assert.Equal(new[] { "a", "e", "b", "x", "c", "d" }, O(known, "e", "b", "x"));   // reordered (DM activity): nothing between the anchors is lost
        }

        [Fact]
        public void Only_a_whole_current_view_proves_deletions()
        {
            List<string> O(string[] list, bool top, bool end, params string[] window) => BridgeViewModel.Overlay(list, window, x => x, top, end);
            var known = new[] { "a", "b", "c", "d", "e" };
            Assert.Equal(new[] { "a", "b", "c", "d", "e" }, O(known, false, false, "b", "c"));   // scrolled: a stays
            Assert.Equal(new[] { "b", "c", "a", "d", "e" }, O(known, true, false, "b", "c"));         // a may have moved below this top window
            Assert.Equal(new[] { "a", "d", "e", "b", "c" }, O(known, false, true, "b", "c"));              // d and e may have moved above this bottom window
            Assert.Equal(new[] { "c" }, O(known, true, true, "c"));                               // the whole list
            Assert.Equal(new[] { "e", "b", "x", "a", "c", "d" }, O(known, true, false, "e", "b", "x"));   // reordered at the top: a moved down, kept
            Assert.Empty(O(known, true, true));                                  // confirmed empty list
            Assert.Equal(known, O(known, false, false));                         // absent/unreadable list
        }

        [Fact]
        public async Task A_dm_closed_in_Discord_leaves_the_list_when_the_read_starts_at_the_top()
        {
            await _vm.RunAsync("refresh");
            _web.Dms.RemoveAt(0);                                                    // 300 closed in Discord
            await _vm.RunAsync("dms.list");
            Assert.Contains(_vm.Dms, d => d.Id == "300");                            // a read from where Discord is scrolled cannot tell
            _web.FromTop = true;
            await _vm.RunAsync("dms.list");
            Assert.Equal(new[] { "301" }, _vm.Dms.Select(d => d.Id));
            Assert.Equal(new[] { "301" }, _cache.List<DmInfo>("fake", "dms").Select(d => d.Id));
        }

        [Fact]
        public async Task A_read_holding_a_row_twice_shows_it_once()
        {
            _web.Servers = new List<ServerInfo> { new ServerInfo { Id = "100", Name = "Guild" }, new ServerInfo { Id = "101", Name = "Other" }, new ServerInfo { Id = "100", Name = "Guild" } };
            await _vm.RunAsync("refresh");
            Assert.Equal(new[] { "100", "101" }, _vm.Servers.Select(s => s.Id));
            await _vm.RunAsync("refresh");                                        // and stays so on the next read
            Assert.Equal(new[] { "100", "101" }, _vm.Servers.Select(s => s.Id));
        }

        [Fact]
        public async Task Discords_scrolled_sidebar_keeps_the_top_channels_and_pages_up()
        {
            var all = _web.Channels.ToList();
            _web.Channels = all.Skip(2).ToList();                                 // Discord's sidebar scrolled down: only the lower rows render
            await _vm.RunAsync("guild.open:100");
            Assert.Equal(new[] { "201", "202" }, _vm.Channels.Select(c => c.Id));
            Assert.False(_vm.ChannelsTopDone);
            _web.ChannelsAbove.Enqueue(all.Take(3).ToList());                     // one step up renders the top and the first row seen before
            await _vm.RunAsync("channels.above");
            Assert.Equal(new[] { "199", "200", "201", "202" }, _vm.Channels.Select(c => c.Id));
            await _vm.RunAsync("channels.above");                                 // the top: nothing above
            Assert.True(_vm.ChannelsTopDone); Assert.Contains("channels^100", _web.Calls);
            _web.Channels = all.Skip(2).ToList();                                 // scrolled down again: a read lays over the rows it shares
            await _vm.RunAsync("guild.open:100");
            Assert.Equal(new[] { "199", "200", "201", "202" }, _vm.Channels.Select(c => c.Id));
            Assert.Equal(4, _cache.ListsStartingWith<ChannelInfo>("fake", "channels/100").Count);   // the stored copy keeps them too
        }

        [Fact]
        public async Task A_dm_read_from_a_scrolled_list_keeps_the_order()
        {
            await _vm.RunAsync("dms.list");
            _web.Dms = new List<DmInfo> { new DmInfo { Id = "301", Name = "crew", IsGroup = true }, new DmInfo { Id = "302", Name = "other" } };   // the first DM scrolled away
            await _vm.RunAsync("dms.list");
            Assert.Equal(new[] { "300", "301", "302" }, _vm.Dms.Select(d => d.Id));
            _web.Dms = new List<DmInfo> { new DmInfo { Id = "303", Name = "new" }, new DmInfo { Id = "300", Name = "friend" } };   // the top: new activity first
            await _vm.RunAsync("dms.list");
            Assert.Equal(new[] { "303", "300", "301", "302" }, _vm.Dms.Select(d => d.Id));
        }

        [Fact]
        public async Task Channel_groups_follow_Discord_both_ways()
        {
            _web.Channels.Insert(2, new ChannelInfo { Id = "203", GuildId = "100", Name = "news", CategoryId = "199", CategoryName = "Text", Unread = true });
            _web.Path = "/channels/100/200";
            await _vm.RunAsync("guild.open:100");
            List<UnreadRow> Header(bool collapsed) => new List<UnreadRow> { new UnreadRow { Id = "199", Collapsed = collapsed } };

            _web.Channels[0].Collapsed = true; _web.PollChannels = Header(true);   // collapsed in Discord itself
            await _vm.RefreshLightAsync();
            Assert.Contains("rendered:100", _web.Calls); Assert.True(_vm.Channels.First(c => c.Id == "199").Collapsed);
            Assert.Equal(new[] { "199", "203", "201", "202" }, _vm.Channels.Select(c => c.Id));   // what Discord renders: the unread channel stays

            await _vm.RunAsync("category.toggle:100/category:Text");             // expanded from the plugin, by Discord Desktop's key for the group
            Assert.False(_web.Channels[0].Collapsed);
            Assert.Equal(new[] { "199", "200", "203", "201", "202" }, _vm.Channels.Select(c => c.Id));

            _web.Calls.Clear(); await _vm.RefreshLightAsync();                   // a poll still reading the old state: ignored while Discord settles
            Assert.False(_vm.Channels.First(c => c.Id == "199").Collapsed); Assert.DoesNotContain("rendered:100", _web.Calls);
            _web.PollChannels = Header(false); await _vm.RefreshLightAsync();    // agrees: the hold ends
            _web.Channels[0].Collapsed = true; _web.PollChannels = Header(true); await _vm.RefreshLightAsync();
            Assert.True(_vm.Channels.First(c => c.Id == "199").Collapsed); Assert.DoesNotContain(_vm.Channels, c => c.Id == "200");

            _web.Channels.RemoveAt(0); _web.Channels.Insert(0, new ChannelInfo { Id = "198", GuildId = "100", Name = "Other", Kind = "category" });
            await _vm.RunAsync("category.toggle:100/199");                       // Discord no longer has it: the paint goes back
            Assert.True(_vm.Channels.First(c => c.Id == "199").Collapsed);
            Assert.Equal(new[] { "199", "200", "203", "201", "202" }, _vm.Channels.Select(c => c.Id));   // as Discord keeps them: the open channel and the unread one
        }

        [Fact]
        public async Task Threads_open_from_their_box_and_the_threads_popout()
        {
            _web.Messages[0].Thread = new ThreadInfo { Name = "chat", Label = "3 Messages ›" };
            await _vm.RunAsync("guild.open:100"); await _vm.RunAsync("ch.open:100/200");
            Assert.True(_vm.ThreadsHere);
            Assert.False(_vm.CallsHere);                                   // Discord's call buttons are a DM's
            Assert.False(_vm.Run.CanExecute("voice.call"));
            Assert.Equal("thread.open:1000", _vm.Messages.First(m => m.Id == "1000").Thread.OpenCommand);

            await _vm.RunAsync("thread.open:1000");                       // Discord's side panel, then its full view: opened like a channel
            Assert.Contains("thread:1000", _web.Calls);
            Assert.Equal("100/600", _vm.OpenConversation);
            Assert.Equal(("chat", "thread", "200"), (_vm.OpenChannelRow.Name, _vm.OpenChannelRow.Kind, _vm.OpenParent?.Id));
            Assert.False(_vm.ThreadsHere);
            Assert.Equal(("chat", "200"), (_cache.Channel("600")?.Name, _cache.Channel("600")?.ParentId));   // remembered for history and later opens

            await _vm.RunAsync("ch.open:100/200");
            await _vm.RunAsync("panel.threads");                           // shown: the popout's list loads
            await _vm.RunAsync("threads.list");
            Assert.Equal(new[] { "chat" }, _vm.Threads.Select(t => t.Name));
            Assert.Equal(("200", "100", "thread.pick:chat", "1 joined threads"), (_vm.Threads[0].ParentId, _vm.Threads[0].GuildId, _vm.Threads[0].OpenCommand, _vm.Threads[0].CategoryName));
            await _vm.RunAsync("threads.more");
            Assert.Equal(new[] { "chat", "old" }, _vm.Threads.Select(t => t.Name));

            _web.ThreadOpened = "601";
            BridgeElements.ListElement.Open(_vm, ElementCatalog.Find("Threads"), _vm.Threads[1]);   // a click on the popout's row (the catalog entry has no command)
            await _vm.RunAsync("refresh");
            Assert.Contains("pick:old", _web.Calls); Assert.False(_vm.ThreadsShown);
            Assert.Equal("100/601", _vm.OpenConversation); Assert.Equal("old", _vm.OpenChannelRow.Name);

            _web.ThreadOpened = null;                                      // Discord did not move: nothing opens
            await _vm.RunAsync("ch.open:100/200"); await _vm.RunAsync("thread.open:1000");
            Assert.Equal("100/200", _vm.OpenConversation); Assert.Contains("failed", _vm.LastResult);
        }

        [Fact]
        public async Task The_last_thread_keeps_its_curve()
        {
            _web.Channels.InsertRange(2, new[]
            {
                new ChannelInfo { Id = "210", GuildId = "100", Name = "chat", Kind = "thread", ParentId = "200", CategoryId = "199", CategoryName = "Text", Unread = true },
                new ChannelInfo { Id = "211", GuildId = "100", Name = "quiet", Kind = "thread", ParentId = "200", CategoryId = "199", CategoryName = "Text" },
            });
            await _vm.RunAsync("guild.open:100");
            ChannelInfo Row(string id) => _vm.Channels.First(c => c.Id == id);
            Assert.False(Row("210").LastThread); Assert.True(Row("211").LastThread);

            await _vm.RunAsync("ch.open:100/211");                 // opening it swaps the row for a copy: the copy keeps the curve
            Assert.True(Row("211").IsOpen); Assert.True(Row("211").LastThread);

            var shown = Row("210"); var raised = false;
            shown.PropertyChanged += (s, e) => raised |= e.PropertyName == nameof(ChannelInfo.LastThread);
            await _vm.RunAsync("category.toggle:100/199");         // collapsed: only the unread thread stays, now the last one
            Assert.Equal(new[] { "199", "210", "201", "202" }, _vm.Channels.Select(c => c.Id));
            Assert.True(Row("210").LastThread);
            Assert.True(!ReferenceEquals(shown, Row("210")) || raised);   // a kept row redraws
        }

        [Fact]
        public async Task A_room_in_a_collapsed_group_joins_through_an_open_group()
        {
            _web.Channels.Insert(2, new ChannelInfo { Id = "205", GuildId = "100", Name = "Quiet", IsVoice = true, Kind = "voice", CategoryId = "199", CategoryName = "Text" });
            await _vm.RunAsync("guild.open:100");
            await _vm.RunAsync("category.toggle:100/199");                 // collapsed: the empty room is tucked, Discord renders no row for it
            Assert.DoesNotContain(_vm.Channels, c => c.Id == "205");
            _web.Calls.Clear();
            await _vm.RunAsync("voice.join:100/205");
            Assert.Equal(new[] { "cat:199", "join:Quiet", "cat:199" }, _web.Calls.Where(c => c.StartsWith("cat:") || c.StartsWith("join:")));
            Assert.True(_web.Channels.First(c => c.Id == "199").Collapsed);   // closed again as it was

            _web.Calls.Clear();
            await _vm.RunAsync("voice.join:100/201");                      // outside any group: no toggles
            Assert.Equal(new[] { "join:Lounge" }, _web.Calls.Where(c => c.StartsWith("cat:") || c.StartsWith("join:")));
        }

        [Fact]
        public async Task A_room_that_learned_its_id_while_tucked_comes_back_once()
        {
            _web.Channels.Add(new ChannelInfo { Id = "198", GuildId = "100", Name = "Voice", Kind = "category" });
            _web.Channels.Add(new ChannelInfo { Id = "label:General", GuildId = "100", Name = "General", IsVoice = true, Kind = "voice", CategoryId = "198", CategoryName = "Voice" });
            await _vm.RunAsync("guild.open:100");
            await _vm.RunAsync("category.toggle:100/198");                 // collapsed: the room is tucked under its label key
            _web.Channels.Last().Id = "205";                               // joined meanwhile: Discord Desktop's panel link names its id
            await _vm.RunAsync("category.toggle:100/198");                 // expanded: the last group, so tucked rows the read lacks are added back
            Assert.Equal(new[] { "198", "205" }, _vm.Channels.SkipWhile(c => c.Id != "198").Select(c => c.Id));
        }

        [Fact]
        public async Task Lists_split_by_kind_and_selection_opens()
        {
            await _vm.RunAsync("guild.open:100");
            Assert.Equal(2, _vm.Channels.Count(c => !c.IsCategory && !c.IsVoice)); Assert.Single(_vm.Channels, c => c.IsVoice); Assert.Equal(4, _vm.Channels.Count);   // + the "Text" group header
            Assert.True(_vm.Channels[0].IsCategory); Assert.Equal("Text", _vm.Channels.First(c => c.Id == "200").CategoryName);
            await _vm.RunAsync("category.toggle:100/199");                 // collapsed in Discord, read back from what it renders
            Assert.Contains("cat:199", _web.Calls); Assert.True(_web.Channels[0].Collapsed); Assert.True(_vm.Channels.First(c => c.Id == "199").Collapsed);
            Assert.DoesNotContain(_vm.Channels, c => c.Id == "200"); Assert.Equal(3, _vm.Channels.Count);
            await _vm.RunAsync("category.toggle:100/199");                 // expanded again
            Assert.False(_web.Channels[0].Collapsed); Assert.False(_vm.Channels.First(c => c.Id == "199").Collapsed);
            Assert.Equal(new[] { "199", "200", "201", "202" }, _vm.Channels.Select(c => c.Id));
            _vm.SelectedChannel = _vm.Channels.First(c => !c.IsCategory && !c.IsVoice);
            await _vm.RunAsync("ch.open");
            Assert.Equal("100/200", _vm.OpenConversation);
            Assert.Equal(2, _vm.Messages.Count);
            Assert.Contains("ch:100/200", _web.Calls);
            _vm.SelectedChannel = _vm.Channels.First(c => c.IsForum);
            await _vm.RunAsync("ch.open");
            Assert.Equal("100/202", _vm.OpenForum); Assert.Single(_vm.Posts);
        }

        [Fact]
        public async Task Marking_the_open_row_never_changes_a_list_inside_its_own_change_event()
        {
            // a bound ListBox is a second CollectionChanged subscriber: ObservableCollection then throws on a change made from inside the event
            var events = 0;
            _vm.Channels.CollectionChanged += (s, e) => events++; _vm.Dms.CollectionChanged += (s, e) => events++; _vm.Servers.CollectionChanged += (s, e) => events++;
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dm.open:300"); await _vm.RunAsync("guild.open:100"); await _vm.RunAsync("ch.open:100/200");
            Assert.Equal(new[] { "200" }, _vm.Channels.Where(c => c.IsOpen).Select(c => c.Id));
            _web.Channels.First(c => c.Id == "200").Unread = true;                  // a re-read brings a new instance of the open row
            await _vm.RunAsync("voice.users");
            Assert.Equal("ok", _vm.LastResult); Assert.True(events > 0);
            var open = _vm.Channels.Single(c => c.IsOpen); Assert.Equal("200", open.Id); Assert.True(open.Unread);
        }

        [Fact]
        public async Task Lists_show_the_last_seen_state_until_the_live_read_replaces_them()
        {
            await _vm.RunAsync("refresh");                                    // live read → stored for the web account "fake"
            await _vm.RunAsync("guild.open:100");
            var vm = new BridgeViewModel(_web, _desktop, _cache, null) { Mode = BridgeViewModel.BackendMode.Web };
            _web.Dms = new List<DmInfo>(); _web.Servers = new List<ServerInfo>();   // an empty read (desktop outside Home) keeps what was shown
            await vm.RunAsync("refresh");
            Assert.Equal(new[] { "300", "301" }, vm.Dms.Select(d => d.Id));
            Assert.Equal("Guild", vm.Servers.Single().Name);
            _web.Dms = new List<DmInfo> { new DmInfo { Id = "302", Name = "new" } }; _web.FromTop = true; _web.ToEnd = false;
            await vm.RunAsync("refresh");
            Assert.Equal(new[] { "302", "300", "301" }, vm.Dms.Select(d => d.Id));   // the live read is the top; DMs paged in before stay below it
        }

        [Fact]
        public async Task History_records_opened_conversations_and_searches()
        {
            await _vm.RunAsync("dms.list"); await _vm.RunAsync("dm.open:300");
            Assert.Equal(2, _cache.Stats().Item1);
            await _vm.RunAsync("search:hello");
            Assert.Single(_vm.SearchResults); Assert.Equal("@me/300", _vm.SearchResults[0].ConversationId);
            await _vm.RunAsync("history.list");
            Assert.Single(_vm.HistoryConversations); Assert.Equal("friend", _vm.HistoryConversations[0].Name); Assert.Equal("dm", _vm.HistoryConversations[0].Kind);
            _web.Calls.Clear(); _vm.SelectedHit = _vm.SearchResults[0];
            await _vm.RunAsync("history.open");
            Assert.Contains("dm:300", _web.Calls); Assert.Equal("@me/300", _vm.OpenConversation);
            _web.Messages.Clear();                            // the cache shows even when the live view has nothing rendered
            await _vm.RunAsync("dm.open:300");
            Assert.Equal(2, _vm.Messages.Count);
        }

        [Fact]
        public async Task A_booting_page_is_not_a_logout()
        {
            await _vm.RefreshLightAsync(); Assert.True(_vm.LoggedIn);
            _web.PollLoggedIn = false;                                     // page still loading after a full navigation
            await _vm.RefreshLightAsync(); Assert.True(_vm.LoggedIn);
            await _vm.RefreshLightAsync(); Assert.True(_vm.LoggedIn);
            await _vm.RefreshLightAsync(); Assert.False(_vm.LoggedIn);    // third miss in a row
            _web.PollLoggedIn = true; await _vm.RefreshLightAsync(); Assert.True(_vm.LoggedIn);
            _web.PollLoggedIn = false; _web.Path = "/login";
            await _vm.RefreshLightAsync(); Assert.False(_vm.LoggedIn);    // the login page: at once
        }

        [Fact]
        public async Task A_thread_opened_by_title_is_filed_under_its_id()
        {
            _web.ThreadId = "555"; _web.Messages = Rows("555", "1000");
            await _vm.RunAsync("post.open:100/label:Some thread");
            Assert.Equal("100/555", _vm.OpenConversation);
            Assert.DoesNotContain("still loading", _vm.Status);
            Assert.Equal(new[] { "1000" }, _cache.Recent("100/555").Select(m => m.Id).ToArray());
        }

        [Fact]
        public async Task A_failed_server_open_keeps_the_open_conversation()
        {
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dm.open:300");
            Assert.Equal("@me/300", _vm.OpenConversation);
            await _vm.RunAsync("guild.open:999");
            Assert.Equal("@me/300", _vm.OpenConversation);
            Assert.Contains("999", _vm.Status);
        }

        [Fact]
        public void Only_what_Discord_Desktop_cannot_do_is_badged_web()
        {
            var web = ElementCatalog.All.Where(BridgeElements.WebOnly).Select(e => e.Name).OrderBy(n => n).ToList();
            Assert.Empty(web);   // group DMs go through StartDm (several names), whose single-DM form the app has
        }

        [Fact]
        public void A_narrowed_search_keeps_the_cells_that_stay()
        {
            var e = Enumerable.Range(0, 10).Select(i => new EmojiInfo { Name = "e" + i }).ToList();
            var c = new BulkCollection<EmojiInfo>(); var changes = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
            c.ReplaceAll(e.Take(8));
            c.CollectionChanged += (s, a) => changes.Add(a.Action);
            Assert.Equal(6, c.Show(new[] { e[0], e[2], e[3], e[5], e[6], e[7] }));          // a letter more: only removals, no Reset
            Assert.Equal(new[] { e[0], e[2], e[3], e[5], e[6], e[7] }, c);
            Assert.All(changes, a => Assert.Equal(System.Collections.Specialized.NotifyCollectionChangedAction.Remove, a));
            changes.Clear();
            Assert.Equal(6, c.Show(new[] { e[0], e[1], e[2], e[3], e[5], e[6], e[7] }));    // a letter less: the one back is inserted in place
            Assert.Equal(new[] { System.Collections.Specialized.NotifyCollectionChangedAction.Add }, changes);
            Assert.Equal(e[1], c[1]);
            changes.Clear();
            Assert.Equal(0, c.Show(new[] { e[8], e[9], e[0] }));                             // mostly different: one Reset
            Assert.Equal(new[] { System.Collections.Specialized.NotifyCollectionChangedAction.Reset }, changes);
            Assert.Equal(new[] { e[8], e[9], e[0] }, c);
        }

        [Fact]
        public void A_click_on_message_text_finds_its_row()
        {
            System.Windows.Controls.ListBoxItem row = null, found = null; System.Windows.Documents.Run run = null;
            var t = new System.Threading.Thread(() =>
            {   // the body of a message row is a TextBlock of Runs (emoji split); right-clicking one crashed Playnite
                run = new System.Windows.Documents.Run("hi");
                var span = new System.Windows.Documents.Span(run);
                row = new System.Windows.Controls.ListBoxItem { Content = new System.Windows.Controls.TextBlock(span) };
                found = BridgeElements.ListElement.RowOf(run);
            });
            t.SetApartmentState(System.Threading.ApartmentState.STA); t.Start(); t.Join();
            Assert.Same(row, found);
        }

        [Fact]
        public async Task Open_state_names_what_is_shown()
        {
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dm.open:300");
            Assert.Equal("friend", _vm.OpenTitle); Assert.Equal("300", _vm.OpenDm?.Id); Assert.Null(_vm.OpenServer); Assert.True(_vm.MessagesLive);
            Assert.Equal(new[] { "300" }, _vm.Dms.Where(d => d.IsOpen).Select(d => d.Id));
            await _vm.RunAsync("guild.open:100"); await _vm.RunAsync("ch.open:100/200");
            Assert.Equal("general", _vm.OpenTitle); Assert.Null(_vm.OpenDm); Assert.Equal("Guild", _vm.OpenServer?.Name);
            Assert.Equal(new[] { "200" }, _vm.Channels.Where(c => c.IsOpen).Select(c => c.Id)); Assert.Equal(new[] { "100" }, _vm.Servers.Where(x => x.IsOpen).Select(x => x.Id));
            Assert.DoesNotContain(_vm.Dms, d => d.IsOpen);
            Assert.Same(_vm.OpenChannel, _vm.Channels.First(c => c.Id == "200"));   // the list selects the open row by instance
            await _vm.RunAsync("ch.open:100/202");
            Assert.Equal("ideas", _vm.OpenTitle);   // a forum: Posts show
            await _vm.RunAsync("dm.open:300"); Assert.Null(_vm.OpenServer);   // Home, though the server's channels stay listed
        }

        [Fact]
        public async Task Merged_elements_pick_the_right_verb()
        {
            await _vm.RunAsync("dm.open:300");
            _vm.SelectedMessage = null; await _vm.RunAsync("compose.edit"); Assert.Equal("Editing your last message", _vm.ComposeBanner);
            _vm.ComposeText = "fixed"; await _vm.RunAsync("msg.send");
            Assert.Contains("editlast:fixed", _web.Calls);                     // nothing selected: your last message
            _vm.StartDmName = "a, b"; await _vm.RunAsync("dm.start");
            Assert.Contains("group:a,b", _web.Calls); Assert.Equal("", _vm.StartDmName); Assert.Equal("@me/777", _vm.OpenConversation);   // opened by the id the backend returned
            _vm.StartDmName = "solo"; await _vm.RunAsync("dm.start");
            Assert.Contains("startdm:solo", _web.Calls);
        }

        [Fact]
        public async Task Commands_report_their_outcome_and_back_replays_the_previous_open()
        {
            await _vm.RunAsync("dm.open:300"); Assert.Equal("ok", _vm.LastResult); Assert.Equal("dm.open:300", _vm.LastCommand); Assert.Equal("", _vm.Pending);
            await _vm.RunAsync("guild.open:999"); Assert.Equal("failed", _vm.LastResult); Assert.True(_vm.LastFailed);
            _vm.SelectedMessage = null; await _vm.RunAsync("compose.reply"); Assert.Equal("refused", _vm.LastResult); Assert.False(_vm.Composing);   // nothing selected
            Assert.False(_vm.CanGoBack);
            await _vm.RunAsync("guild.open:100"); await _vm.RunAsync("ch.open:100/200");
            Assert.True(_vm.CanGoBack);
            await _vm.RunAsync("nav.back"); Assert.Equal("ok", _vm.LastResult);
            Assert.Equal(2, _web.Calls.Count(c => c == "guild:100"));                      // guild.open replayed
            await _vm.RunAsync("nav.back"); Assert.Equal("@me/300", _vm.OpenConversation);
            await _vm.RunAsync("nav.back"); Assert.Equal("refused", _vm.LastResult); Assert.False(_vm.CanGoBack);
        }

        [Fact]
        public void Catalog_names_are_unique_and_paths_resolve_on_the_view_model()
        {
            var names = ElementCatalog.All.Select(e => e.Name).ToList();
            Assert.Equal(names.Count, names.Distinct().Count());
            foreach (var e in ElementCatalog.All.Where(x => x.Path != null))
            {
                Type t = typeof(BridgeViewModel);
                foreach (var part in e.Path.Split('.'))
                {
                    var p = t.GetProperty(part, BindingFlags.Public | BindingFlags.Instance);
                    Assert.True(p != null, e.Name + ": no property " + part + " on " + t.Name);
                    t = p.PropertyType;
                }
            }
            foreach (var s in ElementCatalog.State) Assert.True(typeof(BridgeViewModel).GetProperty(s.Name) != null, "state " + s.Name);
            Assert.Equal(ElementCatalog.State.Length, ElementCatalog.State.Select(s => s.Name).Distinct().Count());
            foreach (var e in ElementCatalog.All.Where(x => x.Kind == ElementCatalog.Kind.Toggle))
            {
                Assert.True(typeof(BridgeViewModel).GetProperty(e.Path)?.PropertyType == typeof(bool), e.Name + ": state " + e.Path + " is not a bool");
                Assert.True(e.LabelPath == null || typeof(BridgeViewModel).GetProperty(e.LabelPath)?.PropertyType == typeof(string), e.Name + ": label " + e.LabelPath);   // null: a tab, named by itself
                Assert.False(string.IsNullOrEmpty(e.OffCommand), e.Name + ": no off command");
            }
        }

    }
}
