using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>Discord's DM list follows activity: a badge rise, a new row in the open DM or your send moves that DM to the top.</summary>
    public class DmOrderTests : IDisposable
    {
        private readonly FakeBackend _web = new FakeBackend { Name = "web" };
        private readonly FakeBackend _desktop = new FakeBackend { Name = "desktop", Caps = Caps.Read | Caps.Voice | Caps.Poll | Caps.Pins | Caps.Volume };
        private readonly string _db = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", Guid.NewGuid().ToString("N") + ".db");
        private readonly CacheStore _cache;
        private readonly BridgeViewModel _vm;

        public DmOrderTests()
        {
            _cache = new CacheStore(_db);
            _web.Dms.Add(new DmInfo { Id = "302", Name = "pal" });
            _vm = new BridgeViewModel(_web, _desktop, _cache, null) { Mode = BridgeViewModel.BackendMode.Web };
        }
        public void Dispose() { _cache.Dispose(); try { File.Delete(_db); } catch { } }
        private string Order => string.Join(",", _vm.Dms.Select(d => d.Id));

        [Fact]
        public async Task A_badge_rise_moves_the_dm_to_the_top_and_first_sight_does_not()
        {
            await _vm.RunAsync("refresh");
            Assert.Equal("300,301,302", Order);
            var pal = _vm.Dms[2];
            _web.PollDms = new List<UnreadRow> { new UnreadRow { Id = "302", Unread = true, Mentions = 1 } };
            await _vm.RefreshLightAsync();
            Assert.Equal("300,301,302", Order);                                        // unread before we looked: Discord's order stands
            _web.PollDms = new List<UnreadRow> { new UnreadRow { Id = "302", Unread = true, Mentions = 2 } };
            await _vm.RefreshLightAsync();
            Assert.Equal("302,300,301", Order); Assert.Same(pal, _vm.Dms[0]);
            await _vm.RefreshLightAsync();
            Assert.Equal("302,300,301", Order);                                        // unchanged badge: nothing
            await _vm.CacheWrites;
            Assert.Equal("302,300,301", string.Join(",", _cache.List<DmInfo>(_vm.WebAccount, "dms").Select(d => d.Id)));
        }

        [Fact]
        public async Task Several_rises_in_one_poll_keep_the_order_discord_renders()
        {
            await _vm.RunAsync("refresh");
            _web.PollDms = new List<UnreadRow> { new UnreadRow { Id = "301" }, new UnreadRow { Id = "302" } };
            await _vm.RefreshLightAsync();
            _web.PollDms = new List<UnreadRow> { new UnreadRow { Id = "302", Unread = true, Mentions = 1 }, new UnreadRow { Id = "301", Unread = true, Mentions = 1 } };
            await _vm.RefreshLightAsync();
            Assert.Equal("302,301,300", Order);
        }

        [Fact]
        public async Task A_new_row_in_the_open_dm_and_your_send_move_it_up()
        {
            await _vm.RunAsync("refresh");
            await _vm.RunAsync("dm.open:302");
            Assert.Equal("@me/302", _vm.OpenConversation);
            _vm.Dms.Move(_vm.Dms.IndexOf(_vm.Dms.First(d => d.Id == "302")), 2);
            _web.Messages.Insert(0, new MessageInfo { Id = "999", Author = "pal", AuthorId = "9", Text = "older" });   // history the open did not read: no move
            await _vm.RefreshLightAsync();
            Assert.Equal("302", _vm.Dms[2].Id);
            _web.Messages.Add(new MessageInfo { Id = (ulong.Parse(SnowflakeAgo(TimeSpan.FromSeconds(1))) + 1).ToString(), Author = "pal", AuthorId = "9", Text = "yo" });
            await _vm.RefreshLightAsync();
            Assert.Equal("302", _vm.Dms[0].Id);
            _vm.Dms.Move(0, 2);
            await _vm.RunAsync("msg.send:back at you");
            Assert.Equal("302", _vm.Dms[0].Id);
        }

        [Fact]
        public async Task A_reaction_pill_on_a_shown_row_always_knows_its_message()
        {
            _web.Messages.Add(new MessageInfo { Id = "1003", Author = "pal", AuthorId = "9", Text = "react to me", Reactions = { new ReactionInfo { Emoji = "👍", Count = 1 } } });
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dm.open:302");
            var pill = _vm.Messages.Single(m => m.Id == "1003").Reactions.Single();
            pill.MessageId = null;                                                     // a row painted without Prepare (a server switch's stored guess)
            var i = _web.Messages.FindIndex(m => m.Id == "1003");                      // the live read: an equal copy, so the shown row stays as it is
            _web.Messages[i] = Newtonsoft.Json.JsonConvert.DeserializeObject<MessageInfo>(Newtonsoft.Json.JsonConvert.SerializeObject(_web.Messages[i]));
            var raised = new List<string>(); pill.PropertyChanged += (s, e) => raised.Add(e.PropertyName);
            await _vm.RefreshLightAsync();
            Assert.Equal("1003", _vm.Messages.Single(m => m.Id == "1003").Reactions.Single().MessageId);
            Assert.NotNull(pill.ToggleCommand); Assert.Contains("Do", raised);         // a drawn pill takes its command
        }

        private static string SnowflakeAgo(TimeSpan ago) => (((ulong)(DateTimeOffset.UtcNow - ago).ToUnixTimeMilliseconds() - 1420070400000UL) << 22).ToString();

        [Fact]
        public async Task A_dm_or_group_made_just_now_goes_first_whatever_the_read_caught()
        {
            await _vm.RunAsync("refresh");
            var made = SnowflakeAgo(TimeSpan.FromSeconds(1));
            _web.GroupId = made; _web.Dms.Add(new DmInfo { Id = made, Name = "a, b" });   // the read lists it last (scrolled window, late render)
            await _vm.RunAsync("dm.creategroup:a,b");
            Assert.Equal(made + ",300,301,302", Order);
            await _vm.CacheWrites;
            Assert.Equal(made, _cache.List<DmInfo>(_vm.WebAccount, "dms").First().Id);

            var dm = SnowflakeAgo(TimeSpan.FromSeconds(2));
            _web.StartDmReply = "\"ok:" + dm + "\""; _web.Dms.Add(new DmInfo { Id = dm, Name = "solo" });
            await _vm.RunAsync("dm.start:solo");
            Assert.Equal(dm, _vm.Dms[0].Id);
        }

        [Fact]
        public async Task A_dm_opened_again_keeps_its_place()
        {
            await _vm.RunAsync("refresh");
            _web.StartDmReply = "\"ok:302\"";
            await _vm.RunAsync("dm.start:pal");                                         // known: no read, no move
            Assert.Equal("300,301,302", Order);
            var old = SnowflakeAgo(TimeSpan.FromDays(30));
            _web.StartDmReply = "\"ok:" + old + "\""; _web.Dms.Add(new DmInfo { Id = old, Name = "closed" });
            await _vm.RunAsync("dm.start:closed");                                      // a closed DM reopened: Discord sorts it by its last message
            Assert.Equal("300,301,302," + old, Order);
        }
    }
}
