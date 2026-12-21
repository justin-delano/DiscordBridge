using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>Server folders: Discord's state, painted at once; a closed folder's servers stay known (open, search, stored list).</summary>
    [Collection("ViewModel")]
    public class FolderTests : ViewModelTestBase
    {
        public FolderTests()
        {
            _web.Servers = new List<ServerInfo>
            {
                new ServerInfo { Id = "100", Name = "Guild" },
                new ServerInfo { Id = "folder:7", IsFolder = true, FolderId = "7", Expanded = true, Color = "#5865F2", GuildIds = new List<string> { "110", "111" } },
                new ServerInfo { Id = "110", Name = "Alpha", IconUrl = "https://cdn.discordapp.com/icons/110/a.png", FolderId = "7" },
                new ServerInfo { Id = "111", Name = "Beta", FolderId = "7" },
                new ServerInfo { Id = "120", Name = "Loose" },
            };
        }
        private string[] Shown() => _vm.Servers.Select(s => s.Id).ToArray();
        private ServerInfo Folder() => _vm.Servers.Single(s => s.IsFolder);

        [Fact]
        public async Task An_open_folder_shows_its_servers_after_it_with_Discords_default_name()
        {
            await _vm.RunAsync("refresh");
            Assert.Equal(new[] { "100", "folder:7", "110", "111", "120" }, Shown());
            Assert.Equal("Alpha, Beta", Folder().Name);                              // no name given: its servers' names, as Discord shows it
            Assert.Equal(new[] { "110", "111" }, Folder().Preview.Select(p => p.Id));
            Assert.Equal(("7", true, false), (_vm.Servers[2].FolderId, _vm.Servers[2].InFolder, _vm.Servers[2].LastInFolder));
            Assert.True(_vm.Servers[3].LastInFolder); Assert.False(_vm.Servers[4].InFolder);
            Assert.Equal("folder.toggle:7", Folder().OpenCommand);
            Assert.Null(Folder().MarkReadCommand);
        }

        [Fact]
        public async Task A_toggle_presses_Discords_folder_and_tucks_its_servers()
        {
            await _vm.RunAsync("refresh");
            await _vm.RunAsync("folder.toggle:7");
            Assert.Contains("folder:7", _web.Calls); Assert.False(_web.Servers[1].Expanded);
            Assert.Equal(new[] { "100", "folder:7", "120" }, Shown());
            Assert.False(Folder().Expanded);

            Assert.True(_vm.Select("server", "111"));                                 // tucked, still known
            Assert.Equal("Beta", _vm.SelectedServer.Name);
            Assert.Equal(new[] { "100", "folder:7", "110", "111", "120" }, _cache.List<ServerInfo>("fake", "servers").Select(s => s.Id));   // stored in full

            await _vm.RunAsync("folder.toggle:7");                                   // opened again: the same rows back in place
            Assert.Equal(new[] { "100", "folder:7", "110", "111", "120" }, Shown());
            Assert.True(_vm.Servers[3].LastInFolder);
        }

        [Fact]
        public async Task A_refused_toggle_paints_back()
        {
            await _vm.RunAsync("refresh");
            _web.FolderToggles = false;
            await _vm.RunAsync("folder.toggle:7");
            Assert.Equal(new[] { "100", "folder:7", "110", "111", "120" }, Shown());
            Assert.True(Folder().Expanded);
        }

        [Fact]
        public async Task A_folder_closed_in_Discord_follows_through_the_poll_and_its_badge_counts_once()
        {
            await _vm.RunAsync("refresh");
            _web.PollServers = new List<UnreadRow> { new UnreadRow { Id = "folder:7", Collapsed = true, Mentions = 2, Unread = true } };
            await _vm.RefreshLightAsync();
            Assert.Equal(new[] { "100", "folder:7", "120" }, Shown());
            Assert.Equal(2, Folder().Mentions);

            await _vm.RunAsync("folder.toggle:7");                                   // ours: a poll still reading the old state is ignored while Discord settles
            await _vm.RefreshLightAsync();
            Assert.True(Folder().Expanded);
        }

        [Fact]
        public async Task A_closed_folder_read_lists_servers_known_from_before()
        {
            await _vm.RunAsync("refresh");                                           // learned while open
            _web.Servers[1].Expanded = false;
            await _vm.RunAsync("refresh");
            Assert.Equal(new[] { "100", "folder:7", "120" }, Shown());
            Assert.Equal("Alpha, Beta", Folder().Name);
            Assert.Equal("https://cdn.discordapp.com/icons/110/a.png", Folder().Preview[0].IconUrl);
            await _vm.RunAsync("guild.open:110");                                    // Discord opens the folder for it (the backend); the open still works
            Assert.Contains("guild:110", _web.Calls);
        }

        [Fact]
        public async Task A_folder_read_without_its_servers_keeps_the_known_ones_and_their_icons()
        {
            await _vm.RunAsync("refresh");                                           // learned while open
            _web.Servers[1].Expanded = false; _web.Servers[1].GuildIds = new List<string>();   // Local Storage unread: the folder alone
            _web.Servers.RemoveAt(3); _web.Servers.RemoveAt(2);                     // closed: Discord renders none of its servers
            await _vm.RunAsync("refresh");
            Assert.Equal(new[] { "100", "folder:7", "120" }, Shown());
            Assert.Equal(new[] { "110", "111" }, Folder().Preview.Select(p => p.Id));
            Assert.Equal("https://cdn.discordapp.com/icons/110/a.png", Folder().Preview[0].IconUrl);
            Assert.Equal("Alpha", _vm.KnownServer("110")?.Name);                      // tucked, still known: the open server's header keeps its name
        }

        [Fact]
        public async Task Closing_the_folder_of_the_open_server_keeps_it_open()
        {
            await _vm.RunAsync("refresh");
            await _vm.RunAsync("guild.open:110"); await _vm.RunAsync("ch.open:110/200");
            Assert.Equal("Alpha", _vm.OpenServer?.Name); var channels = _vm.Channels.Count; Assert.True(channels > 0);
            var seen = new List<string>(); _vm.PropertyChanged += (s, e) => { if (e.PropertyName == nameof(_vm.OpenServer)) seen.Add(_vm.OpenServer?.Name); };   // what a binding reads each time
            await _vm.RunAsync("folder.toggle:7");                                   // Discord stays in the server: only the rail changes
            Assert.NotEmpty(seen); Assert.All(seen, n => Assert.Equal("Alpha", n));
            Assert.Equal(new[] { "100", "folder:7", "120" }, Shown());
            Assert.Equal("Alpha", _vm.OpenServer?.Name); Assert.Equal(channels, _vm.Channels.Count); Assert.False(_vm.AtHome);
            _web.Servers[1].Expanded = false; _web.Servers[1].GuildIds = new List<string>();   // then a read without the folder's servers
            _web.Servers.RemoveAt(3); _web.Servers.RemoveAt(2);
            await _vm.RunAsync("refresh");
            Assert.Equal("Alpha", _vm.OpenServer?.Name); Assert.False(_vm.AtHome);
        }

        [Fact]
        public async Task A_server_read_without_an_icon_keeps_the_known_one()
        {
            await _vm.RunAsync("refresh");
            _web.Servers[2] = new ServerInfo { Id = "110", Name = "Alpha", FolderId = "7" };   // Discord Desktop: no icon in UIA
            await _vm.RunAsync("refresh");
            Assert.Equal("https://cdn.discordapp.com/icons/110/a.png", _vm.Servers.Single(s => s.Id == "110").IconUrl);
        }

        [Fact]
        public async Task The_poll_follows_a_server_left_or_joined_in_Discord()
        {
            await _vm.RunAsync("refresh");
            UnreadRow U(string id) => new UnreadRow { Id = id };
            _web.Servers.RemoveAt(4); _web.Servers.Add(new ServerInfo { Id = "130", Name = "New" });   // Loose left, New joined
            _web.PollServers = new List<UnreadRow> { U("100"), U("folder:7"), U("110"), U("111"), U("130") };
            await _vm.RefreshLightAsync();
            Assert.Equal(new[] { "100", "folder:7", "110", "111", "120" }, Shown());   // once: Discord may still be rendering its column
            await _vm.RefreshLightAsync();
            await _vm.ServersRetry;
            Assert.Equal(new[] { "100", "folder:7", "110", "111", "130" }, Shown());
            Assert.Equal(Shown(), _cache.List<ServerInfo>("fake", "servers").Select(s => s.Id));
            Assert.NotEqual("servers.follow", _vm.LastCommand);

            var reads = _web.Calls.Count(c => c == "servers");
            await _vm.RefreshLightAsync(); await _vm.RefreshLightAsync();             // the column matches: no further read
            Assert.Equal(reads, _web.Calls.Count(c => c == "servers"));
        }

        [Fact]
        public async Task A_column_that_never_matches_is_read_once()
        {
            await _vm.RunAsync("refresh");
            _web.PollServers = new List<UnreadRow> { new UnreadRow { Id = "100" } };   // e.g. desktop folder ids that never align
            for (var i = 0; i < 5; i++) { await _vm.RefreshLightAsync(); if (_vm.ServersRetry != null) await _vm.ServersRetry; }
            Assert.Equal(2, _web.Calls.Count(c => c == "servers"));                    // refresh + one follow
        }

        [Fact]
        public async Task A_column_read_cut_by_a_command_is_asked_again()
        {
            await _vm.RunAsync("refresh");
            _web.Servers.RemoveAt(4); _web.PollServers = new List<UnreadRow> { new UnreadRow { Id = "100" }, new UnreadRow { Id = "folder:7" }, new UnreadRow { Id = "110" }, new UnreadRow { Id = "111" } };
            _web.Slow = "servers";
            await _vm.RefreshLightAsync(); await _vm.RefreshLightAsync();             // the follow is asked and hangs in Discord
            await Within(_web.Blocked.Task, "the blocked follow");
            var follow = _vm.ServersRetry;
            await Within(_vm.RunAsync("dm.open:300"), "dm.open");                       // the user's command cuts it
            await Within(follow, "the cut follow");
            Assert.Contains("120", Shown());
            _web.Slow = null;
            await _vm.RefreshLightAsync(); await _vm.RefreshLightAsync();
            await Within(_vm.ServersRetry, "the follow asked again");
            Assert.Equal(new[] { "100", "folder:7", "110", "111" }, Shown());
        }

        [Fact]
        public async Task An_empty_column_read_is_not_asked_every_poll()
        {
            await _vm.RunAsync("refresh");
            _web.PollServers = new List<UnreadRow> { new UnreadRow { Id = "100" } };
            var servers = _web.Servers; _web.Servers = new List<ServerInfo>();          // Discord not readable for a moment
            for (var i = 0; i < 6; i++) { await _vm.RefreshLightAsync(); if (_vm.ServersRetry != null) await _vm.ServersRetry; }
            Assert.Equal(2, _web.Calls.Count(c => c == "servers"));                    // refresh + one empty follow, then the throttle
            Assert.Equal(servers.Select(s => s.Id), Shown());                           // what showed stays
        }

        [Fact]
        public async Task A_stored_list_whose_startup_read_failed_is_read_once_the_poll_sees_the_column()
        {
            await _vm.RunAsync("refresh");                                              // stored
            await _vm.CacheWrites;
            var next = new BridgeViewModel(_web, _desktop, _cache, null) { Mode = BridgeViewModel.BackendMode.Web };   // the next start
            try
            {
                var live = _web.Servers; _web.Servers = new List<ServerInfo>();
                await next.RunAsync("refresh");                                         // Discord still booting: the stored list stays
                Assert.Equal(new[] { "100", "folder:7", "110", "111", "120" }, next.Servers.Select(s => s.Id));
                live[0] = new ServerInfo { Id = "100", Name = "Guild renamed" }; _web.Servers = live;
                _web.PollServers = new List<UnreadRow> { new UnreadRow { Id = "100" }, new UnreadRow { Id = "folder:7" }, new UnreadRow { Id = "110" }, new UnreadRow { Id = "111" }, new UnreadRow { Id = "120" } };
                await next.RefreshLightAsync();                                         // the same ids: the column follow alone never reads
                Assert.NotNull(next.ServersRetry); await Within(next.ServersRetry, "the startup read again");
                Assert.Equal("Guild renamed", next.Servers.Single(s => s.Id == "100").Name);
                var reads = _web.Calls.Count(c => c == "servers");
                await next.RefreshLightAsync(); await next.RefreshLightAsync();
                Assert.Equal(reads, _web.Calls.Count(c => c == "servers"));             // read live once: nothing more
            }
            finally { await next.StopAsync(); }
        }
    }
}
