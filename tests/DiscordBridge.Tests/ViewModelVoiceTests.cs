using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>Calls, screen share, camera and audio devices through the view-model.</summary>
    [Collection("ViewModel")]
    public class ViewModelVoiceTests : ViewModelTestBase
    {
        [Fact]
        public async Task Call_and_leave_report_what_happened()
        {
            await _vm.RunAsync("voice.leave");                          // not in a call: nothing pressed, said so
            Assert.Equal("not in a call", _vm.Status);
            _web.Voice = new VoiceState { Connected = true };
            await _vm.RunAsync("voice.call");                           // already connected: no second press, no "calling"
            Assert.Equal("already in a call", _vm.Status); Assert.DoesNotContain("call", _web.Calls);
            await _vm.RunAsync("voice.leave");
            Assert.Equal("left the call", _vm.Status); Assert.Contains("leave", _web.Calls);
        }

        [Fact]
        public async Task The_web_page_is_muted_beside_the_app_but_never_while_it_is_in_voice_itself()
        {
            _vm.Mode = BridgeViewModel.BackendMode.Auto;                // the app runs: it plays Discord's sounds
            await _vm.RefreshLightAsync();
            Assert.True(_web.Muted);
            _web.PageInVoice = true;                                    // a room joined in the web window: its call must be heard
            await _vm.RefreshLightAsync();
            Assert.False(_web.Muted);
            _web.PageInVoice = false;
            await _vm.RefreshLightAsync();
            Assert.True(_web.Muted);
            _vm.Mode = BridgeViewModel.BackendMode.Web;                 // Web mode: the page is the one Discord
            await _vm.RefreshLightAsync();
            Assert.False(_web.Muted);
        }

        [Fact]
        public async Task A_web_call_s_audio_facts_are_read_once_per_call()
        {
            await _vm.RefreshLightAsync();
            Assert.DoesNotContain("audiofacts", _web.Calls);            // no call: nothing read
            _web.Voice = new VoiceState { Connected = true };
            await _vm.RefreshLightAsync(); await _vm.RefreshLightAsync();
            Assert.Single(_web.Calls, c => c == "audiofacts");
            _web.Voice = new VoiceState(); await _vm.RefreshLightAsync();
            _web.Voice = new VoiceState { Connected = true }; await _vm.RefreshLightAsync();
            Assert.Equal(2, _web.Calls.Count(c => c == "audiofacts")); // the next call: again
        }

        [Fact]
        public async Task A_call_needs_an_open_dm_and_never_presses_blind()
        {
            await _vm.RunAsync("voice.call");                           // nothing open: Discord would call nothing (a user's log: a header button pressed blind)
            Assert.Equal("refused", _vm.LastResult); Assert.DoesNotContain("call", _web.Calls);
            await _vm.RunAsync("dm.open:300"); await _vm.RunAsync("voice.call");
            Assert.Contains("call", _web.Calls);
        }

        [Fact]
        public void A_reaction_by_character_searches_its_shortcode() => Assert.Equal("open_mouth", EmojiCatalog.ByChar("😮")?.Name);

        private static VideoFeed Feed(string id, int x) => new VideoFeed { Id = id, Name = id.Split('#')[0], Username = id.Split('#')[0], Live = new LiveTarget { Handle = (System.IntPtr)7, X = x, Y = 10, Width = 640, Height = 360 } };

        [Fact]
        public async Task Video_feeds_change_in_place_and_go_with_the_call()
        {
            _web.Voice = new VoiceState { Connected = true, Videos = { Feed("jdd2#0", 0) } };
            await _vm.RefreshLightAsync();
            var shown = Assert.Single(_vm.VideoFeeds); Assert.True(_vm.HasVideo);
            var moved = 0; shown.PropertyChanged += (s, e) => { if (e.PropertyName == nameof(VideoFeed.Live)) moved++; };

            _web.Voice = new VoiceState { Connected = true, Videos = { Feed("jdd2#0", 100), Feed("me#0", 0) } };   // Discord re-laid out the call, a camera joined
            await _vm.RefreshLightAsync();
            Assert.Same(shown, _vm.VideoFeeds[0]); Assert.Equal(100, shown.Live.X); Assert.Equal(1, moved);
            Assert.Equal(new[] { "jdd2#0", "me#0" }, _vm.VideoFeeds.Select(f => f.Id));

            _web.Voice = new VoiceState { Connected = true, Videos = { Feed("jdd2#0", 100), Feed("me#0", 0) } };   // the same layout: nothing moves
            await _vm.RefreshLightAsync(); Assert.Equal(1, moved);

            _web.Voice = new VoiceState();
            await _vm.RefreshLightAsync();
            Assert.Empty(_vm.VideoFeeds); Assert.False(_vm.HasVideo);
        }

        [Fact]
        public async Task A_watched_stream_hides_its_own_preview_and_offers_watch_otherwise()
        {
            var watched = Feed("jdd056#0", 0); watched.Kind = "stream"; watched.Watching = true;
            var preview = new VideoFeed { Id = "jdd056#1", Username = "jdd056", Name = "jdd056", Kind = "stream" };
            var other = new VideoFeed { Id = "jdd2#0", Username = "jdd2", Name = "jdd2", Kind = "stream" };
            _web.Voice = new VoiceState { Connected = true, Videos = { watched, preview, other } };
            await _vm.RefreshLightAsync();
            Assert.Equal(new[] { "jdd056#0", "jdd2#0" }, _vm.VideoFeeds.Select(f => f.Id));
            Assert.Equal("voice.watch:jdd2", _vm.VideoFeeds[1].WatchCommand);
            await _vm.RunAsync(_vm.VideoFeeds[1].WatchCommand);
            Assert.Contains("watch:jdd2", _web.Calls); Assert.Equal("watching jdd2", _vm.Status);
        }

        [Fact]
        public async Task Focus_is_two_way_discord_leads_when_shown_and_follows_when_hidden()
        {
            VideoFeed F(string id, bool focused) { var f = Feed(id, 0); f.Kind = id.Contains("#stream") ? "stream" : "camera"; f.Watching = true; f.DiscordFocused = focused; return f; }
            // Discord on screen: the user focused the camera there → ours follows; back to its grid → ours too
            _web.Voice = new VoiceState { Connected = true, Shown = true, Videos = { F("jdd2#stream#0", false), F("me#camera#0", true) } };
            await _vm.RefreshLightAsync();
            Assert.Equal("me#camera#0", _vm.FocusedVideo?.Id); Assert.DoesNotContain(_web.Calls, c => c.StartsWith("focus:"));
            _web.Voice = new VoiceState { Connected = true, Shown = true, Videos = { F("jdd2#stream#0", false), F("me#camera#0", false) } };
            await _vm.RefreshLightAsync();
            Assert.False(_vm.VideoFocused);

            // Discord hidden, ours on the grid: it focused the stream by itself (a stream starting) → taken up, shown large
            _web.Voice = new VoiceState { Connected = true, Shown = false, Videos = { F("jdd2#stream#0", true), F("me#camera#0", false) } };
            await _vm.RefreshLightAsync();
            Assert.Equal("jdd2#stream#0", _vm.FocusedVideo?.Id); Assert.DoesNotContain(_web.Calls, c => c.StartsWith("focus:"));

            // ours chosen (the camera), Discord hidden moved to the stream by itself → pressed back to ours
            typeof(BridgeViewModel).GetField("_focusedId", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(_vm, "me#camera#0");
            typeof(BridgeViewModel).GetField("_syncAt", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(_vm, System.DateTime.MinValue);
            _web.Voice = new VoiceState { Connected = true, Shown = false, Videos = { F("jdd2#stream#0", true), F("me#camera#0", false) } };
            await _vm.RefreshLightAsync();
            await Wait.UntilAsync(() => Task.FromResult(_web.Calls.Contains("focus:me:camera:on")), 2000, 20);
            Assert.Contains("focus:me:camera:on", _web.Calls);
        }

        [Fact]
        public async Task Clicking_a_video_tile_focuses_it_in_discord()
        {
            var f = Feed("jdd2#stream#0", 0); f.Kind = "stream"; f.Watching = true;
            _web.Voice = new VoiceState { Connected = true, Videos = { f } };
            await _vm.RefreshLightAsync();
            BridgeElements.ListElement.Open(_vm, ElementCatalog.Find("VideoFeeds"), _vm.VideoFeeds[0]);   // the list's click (a tile had no case: nothing ran)
            await Wait.UntilAsync(() => Task.FromResult(_vm.VideoFocused), 2000, 20);
            Assert.True(_vm.VideoFocused); Assert.Contains("focus:jdd2:stream:on", _web.Calls);
            BridgeElements.ListElement.Open(_vm, ElementCatalog.Find("VideoStrip"), _vm.FocusedVideo);   // again = the grid
            await Wait.UntilAsync(() => Task.FromResult(!_vm.VideoFocused), 2000, 20);
            Assert.False(_vm.VideoFocused);
        }

        [Fact]
        public async Task Beside_videos_the_people_without_a_camera_keep_their_avatar_tiles()
        {
            _web.MeAvatar = "https://cdn.discordapp.com/avatars/1/me.png";
            _cache.PutUsers(new[] { new CacheStore.UserRow { Id = "1", Username = _web.Account, Seen = 1 } });
            var stream = Feed("jdd2#stream#0", 0); stream.Kind = "stream"; stream.Watching = true;
            VoiceState Call(params VideoFeed[] videos)
            {
                var v = new VoiceState { Connected = true, Participants = { new VoiceUser { Name = "jdd2", AvatarUrl = "https://cdn.discordapp.com/avatars/2/j.png" }, new VoiceUser { Name = "me" } } };
                v.Videos.AddRange(videos); return v;
            }
            _web.Voice = Call();                                        // no video: CallUsers draws everyone, no tiles beside videos
            await _vm.RefreshLightAsync();
            Assert.Empty(_vm.CallAvatars); Assert.False(_vm.HasCallAvatars);
            Assert.Equal(_web.MeAvatar, _vm.VoiceUsers.Single(u => u.Name == "me").AvatarUrl);   // your own tile without an avatar: the account's
            Assert.Equal("1", _vm.VoiceUsers.Single(u => u.Name == "me").UserId);                 // and its id (a web default avatar carries none)

            _web.Voice = Call(stream);                                  // jdd2 streams: both keep a tile (the streamer's beside the stream), yours with your face
            await _vm.RefreshLightAsync();
            Assert.Equal(new[] { "jdd2", "me" }, _vm.CallAvatars.Select(u => u.Name)); Assert.True(_vm.HasCallAvatars);
            Assert.Same(_vm.VoiceUsers.Single(u => u.Name == "me"), _vm.CallAvatars[1]);
            Assert.Equal(_web.MeAvatar, _vm.CallAvatars[1].AvatarUrl);

            var cam = Feed(_web.Account + "#camera#0", 700);   // a feed names the username cam.Kind = "camera"; cam.Watching = true;
            _web.Voice = Call(stream, cam);                             // your camera is your tile
            await _vm.RefreshLightAsync();
            Assert.Equal(new[] { "jdd2" }, _vm.CallAvatars.Select(u => u.Name));

            var pip = Feed("jdd2#stream#0", 900); pip.Kind = "stream"; pip.Watching = true; pip.Pip = true;
            _web.Voice = Call(pip);                                     // another page: Discord's picture-in-picture alone
            await _vm.RefreshLightAsync();
            Assert.Empty(_vm.CallAvatars);
        }

        [Fact]
        public async Task Picture_in_picture_keeps_the_feed_of_the_person_it_shows()
        {
            _cache.PutUsers(new[] { new CacheStore.UserRow { Id = "77", Username = "jdd2", GlobalName = "Jay", Seen = 1 } });
            var people = new[] { new VoiceUser { Name = "Jay", UserId = "77" }, new VoiceUser { Name = "Kim", UserId = "78" } };
            VideoFeed Pip(string name, string kind) => new VideoFeed { Id = "?#" + kind + "#0", Name = name, Kind = kind, Watching = true, Pip = true, Live = new LiveTarget { Handle = (System.IntPtr)7, X = 900, Y = 80, Width = 397, Height = 223 } };
            var call = Feed("jdd2#stream#0", 0); call.Kind = "stream"; call.Watching = true;
            _web.Voice = new VoiceState { Connected = true, Participants = people.ToList(), Videos = { call } };
            await _vm.RefreshLightAsync();
            await _vm.RunAsync("video.focus:jdd2#stream#0");
            var shown = Assert.Single(_vm.VideoFeeds);

            // another conversation: Discord's picture-in-picture names the display name only → the call's one "Jay" → jdd2: the same feed, moved
            _web.Voice = new VoiceState { Connected = true, Participants = people.ToList(), Videos = { Pip("Jay", "stream") } };
            await _vm.RefreshLightAsync();
            Assert.Same(shown, Assert.Single(_vm.VideoFeeds)); Assert.True(shown.Pip); Assert.Equal(900, shown.Live.X);
            Assert.Same(shown, _vm.FocusedVideo);

            // its stream ended, Discord shows a camera of someone it cannot pair: one feed of its own, focused in its place
            _web.Voice = new VoiceState { Connected = true, Participants = people.ToList(), Videos = { Pip("Ann", "camera") } };
            await _vm.RefreshLightAsync();
            var other = Assert.Single(_vm.VideoFeeds);
            Assert.Equal("name:Ann#camera#0", other.Id); Assert.Null(other.Username); Assert.Equal("Ann", other.Name); Assert.Same(other, _vm.FocusedVideo);
        }

        [Fact]
        public async Task Picture_in_picture_is_the_corner_video_never_the_call_view()
        {
            var changed = new List<string>(); _vm.PropertyChanged += (s, e) => changed.Add(e.PropertyName);
            var call = Feed("jdd2#stream#0", 0); call.Kind = "stream"; call.Watching = true;
            _web.Voice = new VoiceState { Connected = true, Videos = { call } };
            await _vm.RefreshLightAsync();
            Assert.True(_vm.HasCallVideo && _vm.CallShown); Assert.False(_vm.HasPip); Assert.Null(_vm.PipVideo);

            // another conversation: the same feed, now picture-in-picture (count unchanged)
            var pip = Feed("jdd2#stream#0", 900); pip.Kind = "stream"; pip.Watching = true; pip.Pip = true;
            changed.Clear(); _web.Voice = new VoiceState { Connected = true, Videos = { pip } };
            await _vm.RefreshLightAsync();
            Assert.True(_vm.HasVideo); Assert.False(_vm.HasCallVideo); Assert.False(_vm.CallShown);
            Assert.True(_vm.HasPip); Assert.Same(_vm.VideoFeeds[0], _vm.PipVideo);
            Assert.Contains(nameof(BridgeViewModel.HasCallVideo), changed); Assert.Contains(nameof(BridgeViewModel.CallShown), changed); Assert.Contains(nameof(BridgeViewModel.HasPip), changed);

            // back in the call's conversation
            changed.Clear(); _web.Voice = new VoiceState { Connected = true, Videos = { Feed("jdd2#stream#0", 0) } };
            _web.Voice.Videos[0].Kind = "stream"; _web.Voice.Videos[0].Watching = true;
            await _vm.RefreshLightAsync();
            Assert.True(_vm.HasCallVideo && _vm.CallShown); Assert.False(_vm.HasPip);
            Assert.Contains(nameof(BridgeViewModel.HasPip), changed);
        }

        [Fact]
        public async Task A_tile_without_a_place_never_captures_the_whole_window()
        {
            var placed = Feed("me#stream#0", 0); placed.Kind = "stream"; placed.Watching = true; placed.DiscordFocused = true;
            var copy = Feed("me#stream#1", 0); copy.Kind = "stream"; copy.Watching = true; copy.Live = new LiveTarget { Handle = (System.IntPtr)1 };   // Discord's focused view: 0×0
            var lone = Feed("jdd2#camera#0", 0); lone.Kind = "camera"; lone.Watching = true; lone.Live = new LiveTarget { Handle = (System.IntPtr)1 };
            _web.Voice = new VoiceState { Connected = true, Videos = { placed, copy, lone } };
            await _vm.RefreshLightAsync();
            Assert.Equal(new[] { "me#stream#0", "jdd2#camera#0" }, _vm.VideoFeeds.Select(f => f.Id));   // the placeless copy goes
            Assert.Null(_vm.VideoFeeds[1].Live);                                                           // a lone one stays, nothing captured
        }

        [Fact]
        public async Task Video_call_starts_the_call_then_the_camera()
        {
            _vm.Mode = BridgeViewModel.BackendMode.Auto;
            _desktop.Caps |= Caps.Camera; _desktop.CallConnects = true;
            await _vm.RunAsync("refresh");
            _desktop.Calls.Clear();
            await _vm.RunAsync("voice.videocall");
            var call = _desktop.Calls.FindIndex(c => c == "call"); var cam = _desktop.Calls.FindIndex(c => c == "camera:True");
            Assert.True(call >= 0 && cam > call, string.Join(",", _desktop.Calls));
            Assert.True(_vm.CameraOn);
        }

        [Theory]
        [InlineData(1, 1600, 600, 1)]     // one video: as large as the height allows
        [InlineData(2, 1600, 600, 2)]     // a wide room: side by side
        [InlineData(2, 600, 900, 1)]      // a tall room: stacked
        [InlineData(3, 1600, 900, 2)]
        public void Video_grid_picks_the_columns_that_make_16_9_tiles_largest(int n, double w, double h, int cols)
        {
            System.Exception error = null;
            var t = new System.Threading.Thread(() =>
            {
                try
                {
                    var g = new VideoGrid();
                    for (var i = 0; i < n; i++) g.Children.Add(new System.Windows.Controls.Border());
                    g.Measure(new System.Windows.Size(w, h)); g.Arrange(new System.Windows.Rect(0, 0, w, h));
                    var boxes = g.Children.Cast<System.Windows.UIElement>().Select(c => System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot((System.Windows.FrameworkElement)c)).ToList();
                    Assert.All(boxes, b => Assert.Equal(16.0 / 9.0, b.Width / b.Height, 3));
                    Assert.Equal(cols, boxes.Select(b => b.Y).Distinct().Count() == 1 ? n : boxes.Count(b => b.Y == boxes[0].Y));
                    Assert.All(boxes, b => Assert.True(b.Right <= w + 0.5 && b.Bottom <= h + 0.5));
                    var used = boxes[0].Width * boxes[0].Height * n; Assert.True(used > w * h * 0.3, $"tiles use {used / (w * h):P0} of the room");
                }
                catch (System.Exception ex) { error = ex; }
            });
            t.SetApartmentState(System.Threading.ApartmentState.STA); t.Start(); t.Join();
            if (error != null) throw error;
        }

        [Fact]
        public async Task Quick_clicks_each_show_at_once_and_discord_ends_on_the_last()
        {
            var s = Feed("jdd2#stream#0", 0); s.Kind = "stream"; s.Watching = true;
            var c = Feed("me#camera#0", 0); c.Kind = "camera"; c.Watching = true;
            _web.Voice = new VoiceState { Connected = true, Videos = { s, c } };
            await _vm.RefreshLightAsync();
            _web.FocusMs = 100;                                                   // each press takes a while
            var clicks = new[] { "jdd2#stream#0", "jdd2#stream#0", "me#camera#0", "jdd2#stream#0", "jdd2#stream#0" }   // on, off, camera, stream, off
                .Select(id => { var t = _vm.RunAsync("video.focus:" + id); return (t, shown: _vm.FocusedVideo?.Id); }).ToList();
            Assert.Equal(new[] { "jdd2#stream#0", null, "me#camera#0", "jdd2#stream#0", null }, clicks.Select(x => x.shown));   // each click shown at once
            await Task.WhenAll(clicks.Select(x => x.t));
            Assert.False(_vm.VideoFocused);
            Assert.Equal("focus:jdd2:stream:off", _web.Calls.Last(x => x.StartsWith("focus:")));   // Discord pressed toward the last click
            Assert.True(_web.Calls.Count(x => x.StartsWith("focus:")) < 5);                       // clicks during a press are folded into the next
        }

        [Fact]
        public async Task Hidden_discord_hides_its_call_chat_while_video_shows_and_shows_it_again_for_the_user()
        {
            var f = Feed("jdd2#stream#0", 0); f.Kind = "stream"; f.Watching = true;
            _web.Voice = new VoiceState { Connected = true, Shown = false, Videos = { f } };
            await _vm.RefreshLightAsync();
            await Wait.UntilAsync(() => Task.FromResult(_web.Calls.Contains("callchat:hide")), 2000, 20);
            Assert.Contains("callchat:hide", _web.Calls); Assert.True(_web.Large);

            var g = Feed("jdd2#stream#0", 0); g.Kind = "stream"; g.Watching = true;
            _web.Voice = new VoiceState { Connected = true, Shown = true, Videos = { g } };   // the user opened Discord: its chat back (after the 5 s pause)
            typeof(BridgeViewModel).GetField("_chatAt", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(_vm, System.DateTime.MinValue);
            await _vm.RefreshLightAsync();
            await Wait.UntilAsync(() => Task.FromResult(_web.Calls.Contains("callchat:show")), 2000, 20);
            Assert.Contains("callchat:show", _web.Calls);
        }

        [Fact]
        public async Task A_call_chat_press_that_did_nothing_waits_for_other_videos()
        {
            void Due() => typeof(BridgeViewModel).GetField("_chatAt", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(_vm, System.DateTime.MinValue);
            int Asked() => _web.Calls.Count(x => x == "callchat:hide");
            VoiceState Call(params string[] ids)
            {
                var v = new VoiceState { Connected = true, Shown = false, ChannelPath = "/channels/1/2" };
                foreach (var id in ids) { var f = Feed(id, 0); f.Kind = "stream"; f.Watching = true; v.Videos.Add(f); }
                return v;
            }
            _web.CallChatFails = true;   // a server room: no chat under its call view
            _web.Voice = Call("jdd2#stream#0");
            await _vm.RefreshLightAsync();
            await Wait.UntilAsync(() => Task.FromResult(Asked() == 1 && _web.Calls.Last() == "videos"), 2000, 20);
            for (var i = 0; i < 3; i++) { Due(); _web.Voice = Call("jdd2#stream#0"); await _vm.RefreshLightAsync(); }
            Assert.Equal(1, Asked());   // the same call view: not pressed again, whatever the pause

            Due(); _web.Voice = Call("jdd2#stream#0", "jdd#stream#0");   // another stream joined: the layout changed
            await _vm.RefreshLightAsync();
            await Wait.UntilAsync(() => Task.FromResult(Asked() == 2), 2000, 20);
            Assert.Equal(2, Asked());
        }

        [Fact]
        public async Task A_call_row_says_ongoing_only_while_discord_shows_that_call()
        {
            // Discord's cached page saw both calls going on (no ended_timestamp); only the newest can be the live one
            _web.Messages.Add(new MessageInfo { Id = "9001", IsSystem = true, Text = "jdd started a call.", SystemInfo = new SystemInfo { Kind = SystemKind.Call, Ongoing = true } });
            _web.Messages.Add(new MessageInfo { Id = "9002", IsSystem = true, Text = "jdd started a call.", SystemInfo = new SystemInfo { Kind = SystemKind.Call, Ongoing = true } });
            await _vm.RunAsync("dm.open:300");
            SystemInfo Row(string id) => _vm.Messages.Single(m => m.Id == id).SystemInfo;
            Assert.False(Row("9001").OngoingNow); Assert.False(Row("9002").OngoingNow);   // no call now: the stale "ongoing" is gone

            _web.Voice = new VoiceState { Connected = true, Participants = { new VoiceUser { Name = "jdd2" } } };
            await _vm.RefreshLightAsync();
            Assert.False(Row("9001").OngoingNow); Assert.True(Row("9002").OngoingNow);

            _web.Voice = new VoiceState(); await _vm.RefreshLightAsync();             // hung up
            Assert.False(Row("9002").OngoingNow);
        }

        [Fact]
        public async Task Stop_sharing_shows_off_at_once_and_comes_back_when_discord_refuses()
        {
            _web.Voice = new VoiceState { Connected = true, Sharing = true }; await _vm.RefreshLightAsync(); Assert.True(_vm.Sharing);
            _web.StopShareFails = true;
            await _vm.RunAsync("voice.stopshare");
            Assert.True(_vm.Sharing); Assert.Equal("failed", _vm.LastResult);
            _web.StopShareFails = false; _web.Voice = new VoiceState { Connected = true };
            await _vm.RunAsync("voice.stopshare");
            Assert.False(_vm.Sharing); Assert.Equal("sharing stopped", _vm.Status);
        }

        [Fact]
        public async Task Focusing_a_video_shows_it_large_in_discord_too_and_again_goes_back_to_the_grid()
        {
            var stream = Feed("jdd2#stream#0", 0); stream.Kind = "stream"; stream.Watching = true;
            var camera = Feed("jdd2#camera#0", 0); camera.Kind = "camera"; camera.Watching = true;
            var unwatched = new VideoFeed { Id = "me#stream#0", Username = "me", Name = "me", Kind = "stream" };
            _web.Voice = new VoiceState { Connected = true, Videos = { stream, camera, unwatched } };
            await _vm.RefreshLightAsync();
            Assert.Equal(3, _vm.VideoStrip.Count); Assert.False(_vm.VideoFocused);

            await _vm.RunAsync(_vm.VideoFeeds[0].FocusCommand);
            Assert.Same(_vm.VideoFeeds[0], _vm.FocusedVideo); Assert.True(_vm.VideoFeeds[0].Focused);
            Assert.Equal(new[] { "jdd2#camera#0", "me#stream#0" }, _vm.VideoStrip.Select(f => f.Id));
            Assert.Contains("focus:jdd2:stream:on", _web.Calls);

            await _vm.RunAsync("video.focus:me#stream#0");                    // a stream not watched: watched first, then focused
            Assert.Contains("watch:me", _web.Calls); Assert.Contains("focus:me:stream:on", _web.Calls); Assert.Equal("me#stream#0", _vm.FocusedVideo.Id);

            await _vm.RunAsync("video.focus:me#stream#0");                    // again = the grid
            Assert.False(_vm.VideoFocused); Assert.Contains("focus:me:stream:off", _web.Calls); Assert.Equal(3, _vm.VideoStrip.Count);

            _web.FocusFails = true;
            await _vm.RunAsync("video.focus:jdd2#camera#0");                  // Discord not following: ours stays, said so
            Assert.Equal("jdd2#camera#0", _vm.FocusedVideo.Id); Assert.Equal("failed", _vm.LastResult);

            await _vm.RunAsync("video.expand:on"); Assert.True(_vm.CallExpanded);
            _web.Voice = new VoiceState(); await _vm.RefreshLightAsync();     // the call ended: nothing focused, the chat back
            Assert.False(_vm.VideoFocused); Assert.False(_vm.CallExpanded); Assert.Empty(_vm.VideoStrip);
        }

        [Theory]
        [InlineData("Call tile, stream, jdd2_42011", "jdd2_42011")]     // a stream tile: the username last
        [InlineData("Kachel, Stream, jdd2_42011, Stumm", "jdd2_42011")] // a participant's name wins over a trailing state word
        [InlineData("jdd2_42011", "jdd2_42011")]                        // the name alone
        [InlineData("Call tile, stream, someone", "someone")]           // not among the tiles read: the last token
        [InlineData("lonely", null)]                                    // one unknown token: no rule names it
        [InlineData("", null)]
        public void A_video_tile_names_its_participant(string label, string user) =>
            Assert.Equal(user, DesktopDiscord.UserOfTile(label, new System.Collections.Generic.List<VoiceUser> { new VoiceUser { Name = "jdd2_42011" }, new VoiceUser { Name = "me" } }));

        [Fact]
        public async Task Leaving_takes_us_off_the_voice_channel_while_its_sidebar_is_not_in_view()
        {
            _web.Channels[2].Users.Add(new VoiceUser { Name = "me" });                  // Lounge: a + us
            await _vm.RunAsync("refresh"); await _vm.RunAsync("guild.open:100");
            _web.Voice = new VoiceState { Connected = true, ChannelText = "Lounge / Guild" };
            await _vm.RefreshLightAsync();
            Assert.Equal("201", _vm.ConnectedChannel?.Id); Assert.Equal(new[] { "a", "me" }, _vm.VoiceUsers.Select(u => u.Name));
            _web.Voice = new VoiceState();                                                // left from Home: no sidebar rows re-read
            await _vm.RefreshLightAsync();
            Assert.Equal(new[] { "a" }, _vm.Channels.First(c => c.Id == "201").Users.Select(u => u.Name));
            Assert.Null(_vm.ConnectedChannel); Assert.Empty(_vm.VoiceUsers);
        }

        [Fact]
        public async Task Share_lists_sources_then_shares_the_pick_with_the_audio_preference()
        {
            var saved = new System.Collections.Generic.List<bool>();
            _vm.ShareAudioChanged += saved.Add;
            await _vm.RunAsync("voice.shareaudio:off");                 // a preference only: saved, nothing restarts
            Assert.Equal(new[] { false }, saved); Assert.False(_vm.ShareAudio);

            await _vm.RunAsync("voice.share");                          // no id: open the picker, list what it offers (the Applications tab)
            Assert.Contains("sources", _web.Calls); Assert.True(_vm.ShareShown); Assert.True(_vm.ShareTabWindows);
            Assert.Equal(new[] { "window:Game" }, _vm.ShareSources.Select(s => s.Id));
            await _vm.RunAsync("share.tab:screens");
            Assert.Equal(new[] { "screen:1" }, _vm.ShareSources.Select(s => s.Id));
            Assert.Equal("voice.share:screen:1", _vm.ShareSources[0].OpenCommand);
            await _vm.RunAsync("share.tab:windows");

            await _vm.RunAsync(_vm.ShareSources[0].OpenCommand);
            Assert.Contains("share:window:Game", _web.Calls);          // audio off → no "+audio"
            Assert.Empty(_vm.ShareSources); Assert.False(_vm.ShareShown); Assert.True(_vm.Sharing);
        }

        [Fact]
        public async Task A_refused_pick_undoes_starting_and_sharing_and_keeps_the_picker()
        {
            await _vm.RunAsync("voice.share"); var game = _vm.ShareSources.Single(s => s.Id == "window:Game");
            _web.ShareFails = true;
            await _vm.RunAsync("voice.share:window:Game");
            Assert.False(game.Starting); Assert.False(_vm.Sharing); Assert.True(_vm.ShareShown);
            Assert.Equal("failed", _vm.LastResult);
        }

        [Fact]
        public async Task A_picker_that_does_not_open_fails_and_closes_the_popout()
        {
            _web.Sources = null;
            await _vm.RunAsync("voice.share");
            Assert.Equal("failed", _vm.LastResult); Assert.False(_vm.ShareShown);
        }

        [Fact]
        public async Task Home_and_Friends_buttons_fail_when_discord_stays_elsewhere()
        {
            await _vm.RunAsync("refresh"); await _vm.RunAsync("guild.open:100"); _web.Path = "/channels/100/200"; _web.NavFails = true;
            await _vm.RunAsync("dms.list:home"); Assert.Equal("failed", _vm.LastResult);
            await _vm.RunAsync("friends.list:online"); Assert.Equal("failed", _vm.LastResult);
            await _vm.RunAsync("friends.list"); Assert.Equal("ok", _vm.LastResult);   // the list's own load: silent
            _web.NavFails = false;
            await _vm.RunAsync("friends.list:online"); Assert.Equal("ok", _vm.LastResult);
        }

        [Fact]
        public async Task Closing_the_share_popout_cancels_discords_picker()
        {
            await _vm.RunAsync("panel.share:on"); Assert.True(_vm.ShareShown); Assert.Contains("sources", _web.Calls);
            await _vm.RunAsync("panel.share:off");
            Assert.False(_vm.ShareShown); Assert.Empty(_vm.ShareSources); Assert.Contains("cancelshare", _web.Calls);
        }

        [Fact]
        public async Task Back_closes_an_open_share_picker_before_going_anywhere()
        {
            await _vm.RunAsync("dm.open:300"); await _vm.RunAsync("dm.open:301");
            await _vm.RunAsync("voice.share"); Assert.NotEmpty(_vm.ShareSources);
            _web.Calls.Clear(); await _vm.RunAsync("nav.back");
            Assert.Contains("cancelshare", _web.Calls); Assert.Empty(_vm.ShareSources);
            Assert.Equal("@me/301", _vm.OpenConversation);                    // the picker closed, the conversation stayed
            await _vm.RunAsync("nav.back"); Assert.Equal("@me/300", _vm.OpenConversation);
            Assert.False(_vm.CanGoBack);
            await _vm.RunAsync("voice.share"); Assert.True(_vm.CanGoBack);     // a picker alone gives Back something to do
        }

        [Fact]
        public async Task An_incoming_call_is_shown_and_answer_joins_it()
        {
            _vm.Mode = BridgeViewModel.BackendMode.Auto;
            await _vm.RunAsync("refresh");
            _desktop.Voice = new VoiceState { IncomingCall = true, Incoming = "300" };     // the open DM's call panel: id, name from the DM list
            await _vm.RefreshLightAsync();
            Assert.True(_vm.HasIncomingCall); Assert.Equal("friend", _vm.IncomingCallName);
            _desktop.Voice = new VoiceState { IncomingCall = true, IncomingName = "friend" };   // the ring popup: name, id from the one DM row so named
            await _vm.RefreshLightAsync();
            Assert.Equal("300", _vm.IncomingCallId);
            _desktop.Calls.Clear();
            await _vm.RunAsync("voice.answer");
            Assert.Contains("answer", _desktop.Calls); Assert.DoesNotContain(_desktop.Calls, c => c.StartsWith("dm:"));   // one press, no detour through the DM
            Assert.False(_vm.HasIncomingCall); Assert.True(_vm.InVoice);
            _desktop.Voice = new VoiceState();
            await _vm.RunAsync("voice.answer");
            Assert.Equal("nobody is calling", _vm.Status);
        }

        [Fact]
        public async Task Camera_toggle_keeps_the_last_known_state_while_the_call_bar_is_out_of_view()
        {
            _vm.Mode = BridgeViewModel.BackendMode.Auto;
            _desktop.Caps |= Caps.Camera;                                                          // the app has it (DesktopBackend.Supported)
            await _vm.RunAsync("voice.camera:on"); Assert.Equal("refused", _vm.LastResult);         // not in a call
            _desktop.Voice = new VoiceState { Connected = true, Camera = false };
            await _vm.RefreshLightAsync(); Assert.False(_vm.CameraOn); Assert.Equal("Turn on camera", _vm.CameraLabel);
            await _vm.RunAsync("voice.camera");                                                      // bare = the opposite
            Assert.Contains("camera:True", _desktop.Calls); Assert.True(_vm.CameraOn); Assert.Equal("Turn off camera", _vm.CameraLabel);
            _desktop.Voice = new VoiceState { Connected = true, Camera = null };                     // another conversation open: unknown
            await _vm.RefreshLightAsync(); Assert.True(_vm.CameraOn);
            _desktop.Voice = new VoiceState();                                                       // left the call
            await _vm.RefreshLightAsync(); Assert.False(_vm.CameraOn);
        }

        [Fact]
        public async Task A_ringing_call_can_be_declined_and_shows_the_callers_avatar()
        {
            _vm.Mode = BridgeViewModel.BackendMode.Auto;
            _desktop.Dms[0].AvatarUrl = "https://cdn.discordapp.com/avatars/1/a.png";
            await _vm.RunAsync("refresh");
            _desktop.Voice = new VoiceState { IncomingCall = true, Ringing = true, IncomingName = "friend" };
            await _vm.RefreshLightAsync();
            Assert.True(_vm.Ringing); Assert.Equal("https://cdn.discordapp.com/avatars/1/a.png", _vm.IncomingCallAvatar);
            await _vm.RunAsync("voice.dismiss");
            Assert.Contains("dismiss", _desktop.Calls); Assert.False(_vm.Ringing); Assert.Equal("ok", _vm.LastResult);
            await _vm.RunAsync("voice.dismiss");
            Assert.Equal("refused", _vm.LastResult);                                            // nothing rings any more
        }

        [Fact]
        public async Task Voice_goes_to_desktop_when_it_runs()
        {
            _vm.Mode = BridgeViewModel.BackendMode.Auto;
            await _vm.RunAsync("voice.mute");
            Assert.Contains("mute", _desktop.Calls); Assert.DoesNotContain("mute", _web.Calls);
            await _vm.RunAsync("msg.send:hi");
            Assert.Contains("send:hi", _web.Calls);          // data/composer still web (logged in)
        }

        [Fact]
        public async Task Volume_steps_are_relative_and_devices_select_by_name()
        {
            await _vm.RunAsync("audio.devices");
            Assert.Equal(100, _vm.OutputVolume); Assert.Equal(2, _vm.InputDevices.Count);
            await _vm.RunAsync("audio.outvolume:+10"); Assert.Equal(100, _vm.OutputVolume); Assert.Equal("100%", _vm.OutputVolumeText);   // 0–100 on both tiers
            await _vm.RunAsync("audio.outvolume:50"); Assert.Equal(50, _vm.OutputVolume);
            await _vm.RunAsync("audio.involume:-30"); Assert.Equal(70, _vm.InputVolume);
            _vm.SelectedInputDevice = _vm.InputDevices[1];
            await _vm.RunAsync("audio.input");
            Assert.Contains("devices:Input=Mic B", _web.Calls); Assert.True(_vm.InputDevices.First(d => d.Name == "Mic B").Selected);
            _vm.Mode = BridgeViewModel.BackendMode.Auto;                  // voice session = desktop when it runs → audio goes there
            await _vm.RunAsync("audio.outvolume:+10");
            Assert.Contains("volume:out=60", _desktop.Calls);
            Assert.True(_vm.InputVolumeAvailable); Assert.True(_vm.OutputVolumeAvailable);   // the app's own sliders
            await _vm.RunAsync("audio.involume:50");
            Assert.Contains("volume:in=50", _desktop.Calls);
            Assert.False(_vm.DevicesAvailable);                           // the call runs in the app: the web session's devices are not offered
            var webDeviceCalls = _web.Calls.Count(c => c.StartsWith("devices:"));
            await _vm.RunAsync("audio.output:Mic A");
            Assert.Equal(webDeviceCalls, _web.Calls.Count(c => c.StartsWith("devices:")));
            _desktop.Caps |= Caps.Devices;                                // the app's own device menus
            Assert.True(_vm.DevicesAvailable);
            await _vm.RunAsync("audio.output:Mic A");
            Assert.Contains("devices:Output=Mic A", _desktop.Calls); Assert.Equal(webDeviceCalls, _web.Calls.Count(c => c.StartsWith("devices:")));
        }

        [Fact]
        public void Device_display_name_drops_the_usb_id()
        {
            Assert.Equal("Fractal Scape (Fractal Scape Dongle)", new DeviceInfo { Name = "Fractal Scape (Fractal Scape Dongle) (36bc:0001)" }.DisplayName);
            Assert.Equal("Speakers (Steam Streaming Speakers)", new DeviceInfo { Name = "Speakers (Steam Streaming Speakers)" }.DisplayName);
        }

        [Fact]
        public async Task Voice_room_occupants_speak_and_mute_in_place()
        {
            await _vm.RunAsync("refresh"); await _vm.RunAsync("guild.open:100");
            _web.Voice = new VoiceState { Connected = true, ChannelText = "Lounge / Guild" };
            await _vm.RefreshLightAsync();
            var shown = Assert.Single(_vm.VoiceUsers); Assert.False(shown.Speaking);
            var changes = new System.Collections.Generic.List<string>(); shown.PropertyChanged += (s, e) => changes.Add(e.PropertyName);

            _web.PollChannels.Add(new UnreadRow { Id = "201", Users = new System.Collections.Generic.List<VoiceUser> { new VoiceUser { Name = "a", Speaking = true } } });
            await _vm.RefreshLightAsync();
            Assert.Same(shown, Assert.Single(_vm.VoiceUsers)); Assert.True(shown.Speaking); Assert.Contains(nameof(VoiceUser.Speaking), changes);

            _web.PollChannels[0] = new UnreadRow { Id = "201", Users = new System.Collections.Generic.List<VoiceUser> { new VoiceUser { Name = "a", Muted = true } } };
            await _vm.RefreshLightAsync();
            Assert.Same(shown, _vm.VoiceUsers[0]); Assert.False(shown.Speaking); Assert.True(shown.Muted);   // a mute reached the shown row too
        }

        [Fact]
        public async Task A_speaking_name_from_the_voice_state_lights_the_shown_row_and_goes_out_again()
        {
            await _vm.RunAsync("refresh"); await _vm.RunAsync("guild.open:100");
            _web.Voice = new VoiceState { Connected = true, ChannelText = "Lounge / Guild" };
            await _vm.RefreshLightAsync();
            var shown = Assert.Single(_vm.VoiceUsers);
            _web.Voice = new VoiceState { Connected = true, ChannelText = "Lounge / Guild", Speaking = { "a" } };
            await _vm.RefreshLightAsync();
            Assert.True(_vm.VoiceUsers[0].Speaking);
            Assert.False(_vm.Channels.First(c => c.Id == "201").Users[0].Speaking);   // the channel row's occupant is the read, not ours to write
            _web.Voice = new VoiceState { Connected = true, ChannelText = "Lounge / Guild" };
            await _vm.RefreshLightAsync();
            Assert.False(_vm.VoiceUsers[0].Speaking);
        }

        [Fact]
        public async Task Call_participants_speak_in_place()
        {
            _web.Voice = new VoiceState { Connected = true, Participants = { new VoiceUser { Name = "jdd2", AvatarUrl = "https://cdn.discordapp.com/avatars/1/a.png" }, new VoiceUser { Name = "me" } } };
            await _vm.RefreshLightAsync();
            var jdd2 = _vm.VoiceUsers[0];
            _web.Voice = new VoiceState { Connected = true, Participants = { new VoiceUser { Name = "jdd2", Speaking = true }, new VoiceUser { Name = "me" } } };
            await _vm.RefreshLightAsync();
            Assert.Same(jdd2, _vm.VoiceUsers[0]); Assert.True(jdd2.Speaking);
            Assert.Equal("https://cdn.discordapp.com/avatars/1/a.png", jdd2.AvatarUrl);   // a read without the avatar keeps it
        }

        [Fact]
        public async Task Poll_refreshes_voice_occupants_without_voice_users()
        {
            await _vm.RunAsync("guild.open:100");
            _web.PollChannels.Add(new UnreadRow { Id = "201", Users = new System.Collections.Generic.List<VoiceUser> { new VoiceUser { Name = "a" }, new VoiceUser { Name = "b", Muted = true } } });
            await _vm.RefreshLightAsync();
            Assert.Equal(new[] { "a", "b" }, _vm.Channels.First(c => c.Id == "201").Users.Select(u => u.Name));
        }
    }
}
