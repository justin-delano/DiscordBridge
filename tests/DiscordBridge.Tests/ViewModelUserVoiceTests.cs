using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>Your own Mute and User Volume of someone in your call (voice.usermute / voice.uservolume, the voice users' menu).</summary>
    [Collection("ViewModel")]
    public class ViewModelUserVoiceTests : ViewModelTestBase
    {
        private async Task<VoiceUser> InCallWithJdd2()
        {
            _web.People["jdd2"] = new UserVoiceState { Muted = false, Volume = 50 };
            _web.Voice = new VoiceState { Connected = true, Participants = { new VoiceUser { Name = "jdd2", AvatarUrl = "https://cdn.discordapp.com/avatars/42/a.png" }, new VoiceUser { Name = "me" } } };
            await _vm.RefreshLightAsync();
            return _vm.VoiceUsers.Single(u => u.Name == "jdd2");
        }

        [Fact]
        public async Task Mute_flips_and_sets_on_the_shown_row()
        {
            var jdd2 = await InCallWithJdd2();
            Assert.True(jdd2.Other); Assert.Equal("42", jdd2.UserId);
            Assert.False(_vm.VoiceUsers.Single(u => u.Name == "me").Other);
            await _vm.RunAsync("voice.usermute:jdd2");                    // bare = flip
            Assert.Equal("ok", _vm.LastResult); Assert.True(jdd2.LocalMuted); Assert.True(_web.People["jdd2"].Muted);
            Assert.Contains("uservoice:jdd2 mute=True", _web.Calls);
            await _vm.RunAsync("voice.usermute:jdd2|off");
            Assert.False(jdd2.LocalMuted); Assert.False(_web.People["jdd2"].Muted);
        }

        [Fact]
        public async Task A_drag_sends_only_the_newest_waiting_volume()
        {
            var jdd2 = await InCallWithJdd2();
            _web.Slow = "uservoice:jdd2 vol=10";
            var first = _vm.RunAsync("voice.uservolume:jdd2|10");
            await Within(_web.Blocked.Task, "the running volume");
            var waiting = new[] { 20, 30, 40 }.Select(v => _vm.RunAsync("voice.uservolume:jdd2|" + v)).ToList();
            _web.Release.SetResult(true);
            await Within(Task.WhenAll(waiting.Concat(new[] { first })), "the drag");
            Assert.Contains("uservoice:jdd2 vol=10", _web.Calls); Assert.Contains("uservoice:jdd2 vol=40", _web.Calls);
            Assert.DoesNotContain("uservoice:jdd2 vol=20", _web.Calls); Assert.DoesNotContain("uservoice:jdd2 vol=30", _web.Calls);
            Assert.Equal(40, jdd2.Volume);
        }

        [Fact]
        public async Task Volume_sets_steps_and_reads()
        {
            var jdd2 = await InCallWithJdd2();
            await _vm.RunAsync("voice.uservolume:jdd2|30"); Assert.Equal(30, jdd2.Volume);
            await _vm.RunAsync("voice.uservolume:jdd2|+15"); Assert.Equal(45, jdd2.Volume); Assert.Contains("uservoice:jdd2 vol=45", _web.Calls);
            await _vm.RunAsync("voice.uservolume:jdd2|-90"); Assert.Equal(0, jdd2.Volume);   // clamped
            _web.People["jdd2"].Volume = 70;                                  // changed in Discord itself
            await _vm.RunAsync("voice.uservolume:jdd2"); Assert.Equal(70, jdd2.Volume);
            await _vm.RunAsync("voice.uservolume:jdd2|loud"); Assert.Equal("failed", _vm.LastResult);
        }

        [Fact]
        public async Task An_occupant_outside_your_call_names_their_room()
        {
            _web.People["a"] = new UserVoiceState { Volume = 50 };
            await _vm.RunAsync("guild.open:100");                            // "a" sits in Lounge (201)
            await _vm.RunAsync("voice.uservolume:a|20");
            Assert.Contains("uservoice:a vol=20 in=201", _web.Calls);        // the backend scrolls that room's row in first
        }

        [Fact]
        public async Task A_refused_change_is_undone_and_yourself_is_refused()
        {
            var jdd2 = await InCallWithJdd2();
            await _vm.RunAsync("voice.uservolume:jdd2|40");
            _web.People.Remove("jdd2");                                       // Discord no longer shows them
            await _vm.RunAsync("voice.uservolume:jdd2|90");
            Assert.Equal("failed", _vm.LastResult); Assert.Equal(40, jdd2.Volume);
            await _vm.RunAsync("voice.usermute:me");
            Assert.Equal("refused", _vm.LastResult); Assert.DoesNotContain(_web.Calls, c => c.StartsWith("uservoice:me"));
        }

        [Fact]
        public async Task The_menu_offers_mute_and_volume_on_others_only()
        {
            var jdd2 = await InCallWithJdd2();
            await _vm.RunAsync("voice.uservolume:jdd2|60");
            var acts = _vm.ActionsFor(jdd2);
            Assert.Equal(new[] { "usermute", "uservolume" }, acts.Select(a => a.Key));
            Assert.Equal(false, acts[0].Checked); Assert.Equal(60, acts[1].Level); Assert.True(acts[1].IsLevel);
            Assert.Equal("voice.uservolume:jdd2", acts[1].Command);
            Assert.Empty(_vm.ActionsFor(_vm.VoiceUsers.Single(u => u.Name == "me")));
            Assert.Equal("voice.usermute:jdd2", jdd2.Do["mute"]); Assert.Null(_vm.VoiceUsers.Single(u => u.Name == "me").Do["mute"]);
        }

        [Fact]
        public async Task An_occupant_drawn_in_a_channel_row_gets_the_persons_menu()
        {
            await _vm.RunAsync("refresh"); await _vm.RunAsync("guild.open:100");
            var occupant = new VoiceUser { Name = "b", AvatarUrl = "https://cdn.discordapp.com/avatars/77/a.png" };   // not your room: no shown VoiceUsers row
            _vm.ApplyVoiceSettings(new VoiceSettings { LocalMutes = new HashSet<string> { "77" } });
            var acts = _vm.ActionsFor(occupant);
            Assert.Equal(new[] { "usermute", "uservolume" }, acts.Select(a => a.Key)); Assert.Equal(true, acts[0].Checked);
            Assert.Empty(_vm.ActionsFor(new VoiceUser { Name = "me" }));
        }

        [Fact]
        public async Task A_live_occupant_offers_watch_stream_in_or_out_of_the_room()
        {
            await _vm.RunAsync("refresh"); await _vm.RunAsync("guild.open:100");
            var live = new VoiceUser { Name = "b", Streaming = true }; var quiet = new VoiceUser { Name = "c" };
            Assert.Equal("voice.watch:b", live.Do["watch"]); Assert.Null(quiet.Do["watch"]);   // greyed unless LIVE
            Assert.Equal("watch", _vm.ActionsFor(live).First().Key);
            Assert.DoesNotContain(_vm.ActionsFor(quiet), a => a.Key == "watch");
            await _vm.RunAsync(live.WatchCommand);
            Assert.Equal("ok", _vm.LastResult); Assert.Contains("watch:b", _web.Calls);
        }

        [Fact]
        public async Task A_join_that_teaches_the_room_its_id_shows_you_in_it()
        {
            _web.Channels.Add(new ChannelInfo { Id = "label:General", GuildId = "100", Name = "General", IsVoice = true, Kind = "voice" });
            await _vm.RunAsync("refresh"); await _vm.RunAsync("guild.open:100");
            Assert.Contains(_vm.Channels, c => c.Id == "label:General");
            _web.PollChannels.Add(new UnreadRow { Id = "205", Name = "General", Users = new List<VoiceUser> { new VoiceUser { Name = "jdd" } } });   // Discord Desktop's panel link named its id
            await _vm.RefreshLightAsync();
            var room = Assert.Single(_vm.Channels, c => c.Name == "General");
            Assert.Equal("205", room.Id); Assert.Equal(new[] { "jdd" }, room.Users.Select(u => u.Name));
        }

        [Fact]
        public async Task A_room_read_by_label_and_by_id_shows_once()
        {
            // users: the joined room twice after a join (Auto/Desktop) — the sidebar scrolls (partial windows), so reads overlay the known list
            _web.FromTop = false; _web.ToEnd = false;
            void Room(string id) { _web.Channels.RemoveAll(c => c.Name == "General"); _web.Channels.Add(new ChannelInfo { Id = id, GuildId = "100", Name = "General", IsVoice = true, Kind = "voice" }); }   // each read: new rows, as the backends'
            Room("label:General");
            await _vm.RunAsync("refresh"); await _vm.RunAsync("guild.open:100");
            _web.PollChannels.Add(new UnreadRow { Id = "205", Name = "General", Users = new List<VoiceUser> { new VoiceUser { Name = "jdd" } } });
            await _vm.RefreshLightAsync();                                 // the join taught the room its id
            _web.PollChannels.Clear();
            Room("205");
            await _vm.RunAsync("guild.open:100");                         // the server read again: the id now
            Assert.Single(_vm.Channels, c => c.Name == "General");
            Room("label:General");
            await _vm.RunAsync("guild.open:100");                         // a new Discord run: `label:` again over the stored id
            Assert.Equal("205", Assert.Single(_vm.Channels, c => c.Name == "General").Id);
        }

        [Fact]
        public async Task A_join_shows_you_in_the_room_at_once_and_keeps_you_there_until_Discord_agrees()
        {
            _cache.PutUsers(new[] { new CacheStore.UserRow { Id = "11", Username = "fake", Seen = 1 } });
            await _vm.RunAsync("refresh"); await _vm.RunAsync("guild.open:100");
            List<string> In(string id) => (_vm.Channels.First(c => c.Id == id).Users ?? new List<VoiceUser>()).Select(u => u.UserId ?? u.Name).ToList();
            _web.Slow = "join:";
            var join = _vm.RunAsync("voice.join:100/201");
            await Within(_web.Blocked.Task, "the blocked join");
            Assert.Contains("11", In("201"));                                          // before Discord answered
            _web.Release.SetResult(true); await Within(join, "the join");
            _web.PollChannels.Add(new UnreadRow { Id = "201", Users = new List<VoiceUser> { new VoiceUser { Name = "a" } } });   // Discord has not listed you yet
            await _vm.RefreshLightAsync();
            Assert.Contains("11", In("201")); Assert.Contains("a", In("201"));
            _web.PollChannels[0].Users = new List<VoiceUser> { new VoiceUser { Name = "a" }, new VoiceUser { Name = "fake", UserId = "11" } };
            await _vm.RefreshLightAsync();                                             // it agrees: the hold ends, Discord's list as read
            _web.PollChannels[0].Users = new List<VoiceUser> { new VoiceUser { Name = "a" } };
            await _vm.RefreshLightAsync();
            Assert.Equal(new[] { "a" }, In("201"));
        }

        [Fact]
        public async Task A_refused_join_puts_the_room_back()
        {
            _cache.PutUsers(new[] { new CacheStore.UserRow { Id = "11", Username = "fake", Seen = 1 } });
            await _vm.RunAsync("refresh"); await _vm.RunAsync("guild.open:100");
            _web.JoinResult = "not-joined";
            await _vm.RunAsync("voice.join:100/201");
            Assert.DoesNotContain(_vm.Channels.First(c => c.Id == "201").Users ?? new List<VoiceUser>(), u => u.UserId == "11");
            Assert.Contains("failed", _vm.LastResult);
        }

        [Fact]
        public async Task A_join_into_a_collapsed_group_shows_the_room_there_at_once()
        {
            _cache.PutUsers(new[] { new CacheStore.UserRow { Id = "11", Username = "fake", Seen = 1 } });
            _web.Channels.Insert(2, new ChannelInfo { Id = "205", GuildId = "100", Name = "Quiet", IsVoice = true, Kind = "voice", CategoryId = "199", CategoryName = "Text" });
            await _vm.RunAsync("refresh"); await _vm.RunAsync("guild.open:100");
            var order = _vm.Channels.SkipWhile(c => c.Id != "199").TakeWhile(c => c.Id == "199" || c.CategoryId == "199").Select(c => c.Id).ToList();
            await _vm.RunAsync("category.toggle:100/199");                     // collapsed: the empty room is tucked
            Assert.DoesNotContain(_vm.Channels, c => c.Id == "205");
            _web.Slow = "join:";
            var join = _vm.RunAsync("voice.join:100/205");
            await Within(_web.Blocked.Task, "the blocked join");
            var room = Assert.Single(_vm.Channels, c => c.Id == "205");        // before Discord answered: in its group, you in it
            Assert.Equal("199", room.CategoryId); Assert.Contains(room.Users, u => u.UserId == "11");
            var shown = _vm.Channels.SkipWhile(c => c.Id != "199").TakeWhile(c => c.Id == "199" || c.CategoryId == "199").Select(c => c.Id).ToList();
            Assert.Equal(order.Where(shown.Contains), shown);                  // in the group's order
            _web.Release.SetResult(true); await Within(join, "the join");
            await _vm.RunAsync("category.toggle:100/199");                     // expanded: the room once
            Assert.Single(_vm.Channels, c => c.Id == "205");
        }

        [Fact]
        public async Task A_refused_join_into_a_collapsed_group_takes_the_room_out_again()
        {
            _cache.PutUsers(new[] { new CacheStore.UserRow { Id = "11", Username = "fake", Seen = 1 } });
            _web.Channels.Insert(2, new ChannelInfo { Id = "205", GuildId = "100", Name = "Quiet", IsVoice = true, Kind = "voice", CategoryId = "199", CategoryName = "Text" });
            await _vm.RunAsync("refresh"); await _vm.RunAsync("guild.open:100");
            await _vm.RunAsync("category.toggle:100/199");
            var before = _vm.Channels.Select(c => c.Id).ToList();
            _web.JoinResult = "not-joined";
            await _vm.RunAsync("voice.join:100/205");
            Assert.Equal(before, _vm.Channels.Select(c => c.Id));
            Assert.True(_vm.Channels.First(c => c.Id == "199").Collapsed);
        }

        [Fact]
        public async Task Going_live_redraws_the_shown_row_in_place()
        {
            await InLoungeAsNick(connected: true);
            var a = _vm.VoiceUsers.Single(u => u.Name == "a"); Assert.False(a.Streaming);
            _web.PollChannels.Clear();
            _web.PollChannels.Add(new UnreadRow { Id = "201", Users = new List<VoiceUser> { new VoiceUser { Name = "jdd (PA+DB)", Muted = true }, new VoiceUser { Name = "a", Streaming = true } } });
            await _vm.RefreshLightAsync();
            Assert.Same(a, _vm.VoiceUsers.Single(u => u.Name == "a")); Assert.True(a.Streaming);
        }

        [Fact]
        public async Task Discords_stored_state_reaches_the_rows_unless_just_set()
        {
            var jdd2 = await InCallWithJdd2();
            _vm.ApplyVoiceSettings(new VoiceSettings { LocalMutes = new HashSet<string> { "42" }, LocalVolumes = { ["42"] = 20 } });
            Assert.True(jdd2.LocalMuted); Assert.Equal(20, jdd2.Volume);
            await _vm.RunAsync("voice.uservolume:jdd2|80");
            _vm.ApplyVoiceSettings(new VoiceSettings { LocalVolumes = { ["42"] = 20 } });   // the store writes seconds late: an older value does not win
            Assert.Equal(80, jdd2.Volume);
        }

        [Fact]
        public async Task A_lagging_store_never_paints_the_old_level_back()
        {
            var jdd2 = await InCallWithJdd2();
            var stale = new VoiceSettings { LocalVolumes = { ["42"] = 50 } };
            _vm.ApplyVoiceSettings(stale);
            await _vm.RunAsync("voice.uservolume:jdd2|30");
            for (var i = 0; i < 3; i++) { await _vm.RefreshLightAsync(); _vm.ApplyVoiceSettings(stale); }   // Discord's Local Storage went minutes without a commit
            Assert.Equal(30, jdd2.Volume);
            await _vm.RunAsync("voice.uservolume:jdd2|80");                   // the next change, same lagging store
            await _vm.RefreshLightAsync();
            Assert.Equal(80, jdd2.Volume);
            _vm.ApplyVoiceSettings(new VoiceSettings { LocalVolumes = { ["42"] = 30 } });   // an earlier set lands late: still ours
            Assert.Equal(80, jdd2.Volume);
            _vm.ApplyVoiceSettings(new VoiceSettings { LocalVolumes = { ["42"] = 80 } });   // the store caught up: it leads again
            _vm.ApplyVoiceSettings(new VoiceSettings { LocalVolumes = { ["42"] = 60 } });   // changed in Discord itself
            Assert.Equal(60, jdd2.Volume);
        }

        [Fact]
        public async Task A_store_value_the_plugin_never_set_wins_at_once()
        {
            var jdd2 = await InCallWithJdd2();
            _vm.ApplyVoiceSettings(new VoiceSettings { LocalVolumes = { ["42"] = 50 } });
            await _vm.RunAsync("voice.uservolume:jdd2|30");
            _vm.ApplyVoiceSettings(new VoiceSettings { LocalVolumes = { ["42"] = 65 } });   // Discord's own slider moved meanwhile
            Assert.Equal(65, jdd2.Volume);
        }

        [Fact]
        public async Task A_lagging_store_keeps_a_local_mute()
        {
            var jdd2 = await InCallWithJdd2();
            var stale = new VoiceSettings { LocalVolumes = { ["42"] = 50 } };
            _vm.ApplyVoiceSettings(stale);
            await _vm.RunAsync("voice.usermute:jdd2|on");
            await _vm.RefreshLightAsync(); _vm.ApplyVoiceSettings(stale);
            Assert.True(jdd2.LocalMuted);
            _vm.ApplyVoiceSettings(new VoiceSettings { LocalMutes = { "42" }, LocalVolumes = { ["42"] = 50 } });
            _vm.ApplyVoiceSettings(new VoiceSettings { LocalVolumes = { ["42"] = 50 } });   // unmuted in Discord after the store caught up
            Assert.False(jdd2.LocalMuted);
        }

        /// <summary>Server 100's Lounge lists you under your nickname there; your avatar address names your id ("fake" = 11 in the store).</summary>
        private async Task<VoiceUser> InLoungeAsNick(bool connected)
        {
            _cache.PutUsers(new[] { new CacheStore.UserRow { Id = "11", Username = "fake", Seen = 1 } });
            await _vm.RunAsync("refresh"); await _vm.RunAsync("guild.open:100");
            var me = new VoiceUser { Name = "jdd (PA+DB)", Muted = true, AvatarUrl = "https://cdn.discordapp.com/guilds/100/users/11/avatars/g.webp?size=64" };
            _web.PollChannels.Add(new UnreadRow { Id = "201", Users = new List<VoiceUser> { me, new VoiceUser { Name = "a" } } });
            _web.Voice = connected ? new VoiceState { Connected = true, ChannelPath = "/channels/100/201" } : new VoiceState();
            await _vm.RefreshLightAsync();
            return me;
        }

        [Fact]
        public async Task Your_server_nickname_in_your_room_is_you()
        {
            await InLoungeAsNick(connected: true);
            Assert.False(_vm.VoiceUsers.Single(u => u.Name == "jdd (PA+DB)").Other);   // no Mute / User Volume on yourself
            await _vm.RunAsync("voice.usermute:jdd (PA+DB)");
            Assert.Equal("refused", _vm.LastResult);
            Assert.False(_vm.InVoiceElsewhere);
        }

        [Fact]
        public async Task Listed_in_a_room_while_not_connected_is_voice_on_another_device()
        {
            await InLoungeAsNick(connected: false);
            Assert.True(_vm.InVoiceElsewhere); Assert.Equal("201", _vm.VoiceElsewhere.Id); Assert.StartsWith("Lounge / ", _vm.VoiceElsewhereText);
            Assert.True(_vm.VoiceElsewhereMe.Muted);                        // the other device's state
            await _vm.RunAsync("voice.joinhere");
            Assert.Contains("join:Lounge", _web.Calls);
            _web.Voice = new VoiceState { Connected = true, ChannelPath = "/channels/100/201" };
            await _vm.RefreshLightAsync();
            Assert.False(_vm.InVoiceElsewhere);
        }

        [Fact]
        public async Task Join_here_without_another_device_is_refused()
        {
            await _vm.RunAsync("voice.joinhere");
            Assert.Equal("refused", _vm.LastResult); Assert.DoesNotContain(_web.Calls, c => c.StartsWith("join:"));
        }

        [Fact]
        public async Task The_web_voice_room_is_found_by_the_panels_link()
        {
            await _vm.RunAsync("refresh"); await _vm.RunAsync("guild.open:100");
            _web.PollChannels.Add(new UnreadRow { Id = "201", Users = new List<VoiceUser> { new VoiceUser { Name = "a" } } });
            // the web panel's text starts with status words ("Voice Connected<channel> / <server>"): the room only by its link
            _web.Voice = new VoiceState { Connected = true, ChannelText = "Voice DetailsVoice ConnectedLounge / Guild", ChannelPath = "/channels/100/201" };
            await _vm.RefreshLightAsync();
            Assert.Equal("201", _vm.ConnectedChannel?.Id); Assert.Equal("a", Assert.Single(_vm.VoiceUsers).Name);
        }
    }
}
