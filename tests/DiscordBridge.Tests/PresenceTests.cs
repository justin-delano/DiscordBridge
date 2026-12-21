using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>Your status and custom status: Discord's stored settings (field 11), the VM's state and the status.* verbs.</summary>
    public class PresenceTests : IDisposable
    {
        private static void Varint(List<byte> o, ulong v) { while (v >= 0x80) { o.Add((byte)(v | 0x80)); v >>= 7; } o.Add((byte)v); }
        private static void Bytes(List<byte> o, int field, List<byte> b) { Varint(o, (ulong)(field << 3 | 2)); Varint(o, (ulong)b.Count); o.AddRange(b); }
        private static void Str(List<byte> o, int field, string s) => Bytes(o, field, Encoding.UTF8.GetBytes(s).ToList());
        private static void Fixed(List<byte> o, int field, ulong v) { Varint(o, (ulong)(field << 3 | 1)); o.AddRange(BitConverter.GetBytes(v)); }
        /// <summary>The settings as Discord writes them: field 11 = {1 StringValue status, 2 custom status {1 text, 2 emoji id, 3 emoji name, 4 expiry, 5 created}}.</summary>
        private static string Json(string status, string text = null, string emoji = null, ulong emojiId = 0, ulong expires = 0, ulong version = 0)
        {
            var st = new List<byte>();
            if (status != null) { var sv = new List<byte>(); Str(sv, 1, status); Bytes(st, 1, sv); }
            if (text != null || emoji != null)
            {
                var c = new List<byte>(); if (text != null) Str(c, 1, text); if (emojiId != 0) Fixed(c, 2, emojiId); if (emoji != null) Str(c, 3, emoji);
                if (expires != 0) Fixed(c, 4, expires); Fixed(c, 5, 1781109364914UL); Bytes(st, 2, c);
            }
            Bytes(st, 3, new List<byte> { 8, 1 });
            var settings = new List<byte>();
            if (version != 0) { var v = new List<byte>(); Varint(v, 1 << 3); Varint(v, 20); Varint(v, 3 << 3); Varint(v, version); Bytes(settings, 1, v); }   // versions {1 client, 3 data}
            Bytes(settings, 14, new List<byte>()); Bytes(settings, 11, st);
            return "{\"_state\":{\"1\":{\"proto\":\"" + Convert.ToBase64String(settings.ToArray()) + "\"}},\"_version\":0}";
        }

        [Fact]
        public void The_settings_carry_the_status_and_the_custom_status()
        {
            var p = Presence.Parse(Json("idle", "plin plin plon"), 0);
            Assert.Equal("idle", p.Status); Assert.Equal("plin plin plon", p.Text); Assert.Equal("", p.EmojiName); Assert.Null(p.EmojiId);
            p = Presence.Parse(Json("dnd", "gaming", "🎮"), 0); Assert.Equal("🎮", p.EmojiName); Assert.Null(p.EmojiId);
            p = Presence.Parse(Json("online", null, "pepe", 1234567890123456789UL), 0); Assert.Equal("pepe", p.EmojiName); Assert.Equal("1234567890123456789", p.EmojiId); Assert.Equal("", p.Text);
            p = Presence.Parse(Json("invisible", "gone", expires: 1000), 2000); Assert.Equal("", p.Text);   // expired: none
            Assert.Equal("gone", Presence.Parse(Json("invisible", "gone", expires: 3000), 2000).Text);
            Assert.Equal("", Presence.Parse(Json("weird"), 0).Status);   // the known set only
            Assert.Equal("", Presence.Parse(Json(null), 0).Status);
            Assert.Null(Presence.Parse("{\"_state\":{}}", 0)); Assert.Null(Presence.Parse("not json", 0));
            Assert.Equal(1835, Presence.Parse(Json("online", version: 1835), 0).Version); Assert.Equal(0, Presence.Parse(Json("online"), 0).Version);
        }

        private readonly FakeBackend _web = new FakeBackend { Name = "web" };
        private readonly FakeBackend _desktop = new FakeBackend { Name = "desktop", Caps = Caps.Read | Caps.Poll };
        private readonly string _db = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", Guid.NewGuid().ToString("N") + ".db");
        private readonly CacheStore _cache;
        private readonly BridgeViewModel _vm;
        public PresenceTests() { _cache = new CacheStore(_db); _vm = new BridgeViewModel(_web, _desktop, _cache, null) { Mode = BridgeViewModel.BackendMode.Web }; }
        public void Dispose() { _cache.Dispose(); try { File.Delete(_db); } catch { } }

        [Fact]
        public async Task Setting_a_status_shows_at_once_and_a_lagging_store_does_not_undo_it()
        {
            _vm.ApplyPresence(new Presence { Status = "online", Text = "plin" });
            Assert.Equal("online", _vm.MyStatus); Assert.Equal("Online", _vm.MyStatusLabel); Assert.Equal("plin", _vm.MyCustomStatusLine);
            Assert.True(_vm.StatusChoices.Single(c => c.Code == "online").Selected);
            await _vm.RunAsync("status.set:dnd");
            Assert.Contains("status:dnd", _web.Calls); Assert.Equal("dnd", _vm.MyStatus); Assert.True(_vm.StatusChoices.Single(c => c.Code == "dnd").Selected);
            _vm.ApplyPresence(new Presence { Status = "online", Text = "plin" });   // the store before Discord wrote the change
            Assert.Equal("dnd", _vm.MyStatus);
            _vm.ApplyPresence(new Presence { Status = "dnd", Text = "plin" }); _vm.ApplyPresence(new Presence { Status = "idle", Text = "plin" });   // agreed, then changed in Discord
            Assert.Equal("idle", _vm.MyStatus);
            await _vm.RunAsync("status.set:busy"); Assert.Equal("failed", _vm.LastResult); Assert.DoesNotContain("status:busy", _web.Calls);
            await _vm.RunAsync("status.set"); Assert.Equal("Idle", _vm.Status);   // bare: says the current one
        }

        [Fact]
        public async Task Two_quick_sets_survive_store_writes_that_arrive_late_and_out_of_order()
        {
            _vm.PresenceFrom("web:jdd2");
            _vm.ApplyPresence(new Presence { Status = "online", Text = "plin", Version = 10 });
            await _vm.RunAsync("status.set:dnd"); await _vm.RunAsync("status.set:invisible");
            Assert.Equal("invisible", _vm.MyStatus);
            _vm.ApplyPresence(new Presence { Status = "dnd", Text = "plin", Version = 11 });        // the first set, written before the second
            Assert.Equal("invisible", _vm.MyStatus);
            _vm.ApplyPresence(new Presence { Status = "invisible", Text = "plin", Version = 12 });
            Assert.Equal("invisible", _vm.MyStatus);
            _vm.ApplyPresence(new Presence { Status = "dnd", Text = "plin", Version = 11 });        // a late write of an earlier value (no time hold to outlast)
            _vm.ApplyPresence(new Presence { Status = "online", Text = "plin", Version = 10 });
            Assert.Equal("invisible", _vm.MyStatus);
            _vm.ApplyPresence(new Presence { Status = "idle", Text = "plin", Version = 13 });       // changed in Discord afterwards
            Assert.Equal("idle", _vm.MyStatus);

            await _vm.RunAsync("status.set:dnd"); await _vm.RunAsync("status.set:online");         // the store's writes in reverse order
            _vm.ApplyPresence(new Presence { Status = "online", Text = "plin", Version = 15 });
            _vm.ApplyPresence(new Presence { Status = "dnd", Text = "plin", Version = 14 });
            Assert.Equal("online", _vm.MyStatus);

            _vm.PresenceFrom("web:other");                                                          // another account counts its own versions
            _vm.ApplyPresence(new Presence { Status = "dnd", Text = "", Version = 3 });
            Assert.Equal("dnd", _vm.MyStatus); Assert.Equal("", _vm.MyCustomStatus);
        }

        [Fact]
        public async Task Custom_status_sets_and_clears_and_draws_a_server_emoji_as_markup()
        {
            _vm.ApplyPresence(new Presence { Status = "online", Text = "hi", EmojiName = "pepe", EmojiId = "42" });
            Assert.Equal("<:pepe:42> hi", _vm.MyCustomStatusLine); Assert.Equal(":pepe:", _vm.MyCustomStatusEmoji); Assert.Contains("/emojis/42.", _vm.MyCustomStatusEmojiUrl);
            await _vm.RunAsync("status.custom:  back soon ");
            Assert.Contains("custom:back soon", _web.Calls); Assert.Equal("back soon", _vm.MyCustomStatus); Assert.True(_vm.HasCustomStatus);
            await _vm.RunAsync("status.custom");
            Assert.Contains("custom:", _web.Calls); Assert.Equal("", _vm.MyCustomStatusLine); Assert.False(_vm.HasCustomStatus);
        }

        [Fact]
        public async Task Desktop_mode_without_the_capability_refuses()
        {
            _vm.Mode = BridgeViewModel.BackendMode.Desktop;
            await _vm.RunAsync("status.set:idle");
            Assert.DoesNotContain(_web.Calls, c => c.StartsWith("status:")); Assert.DoesNotContain(_desktop.Calls, c => c.StartsWith("status:"));
            Assert.False(_vm.CanSetStatus);
        }
    }
}
