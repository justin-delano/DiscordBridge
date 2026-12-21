using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>MyAvatar on the desktop tier (its user panel has no image in UIA): the account's username → the stored user → its avatar.</summary>
    public class MyAvatarTests : IDisposable
    {
        // usernames no real Discord cache on this machine holds (ChromiumCache.Shared is consulted first)
        private const string Me = "dbtest-me-7f3c2a", Other = "dbtest-other-7f3c2a", MeId = "1100000000004194304", OtherId = "1100000000000000000";
        private readonly FakeBackend _web = new FakeBackend { Name = "web", Account = Me };
        private readonly FakeBackend _desktop = new FakeBackend { Name = "desktop", Caps = Caps.Read | Caps.Poll, Account = Me };
        private readonly string _db = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", Guid.NewGuid().ToString("N") + ".db");
        private readonly CacheStore _cache;
        private readonly BridgeViewModel _vm;
        public MyAvatarTests() { _cache = new CacheStore(_db); _vm = new BridgeViewModel(_web, _desktop, _cache, null) { Mode = BridgeViewModel.BackendMode.Auto }; }
        public void Dispose() { _cache.Dispose(); try { File.Delete(_db); } catch { } }
        private void User(string id, string username, string hash) => _cache.PutUsers(new[] { new CacheStore.UserRow { Id = id, Username = username, Avatar = hash, Seen = 1 } });

        [Fact]
        public async Task The_desktop_tier_shows_the_accounts_stored_avatar()
        {
            User(MeId, Me, "abc");
            await _vm.RefreshLightAsync();
            Assert.Equal("desktop", _vm.DataSource); Assert.Equal("me", _vm.MyName);
            Assert.Equal($"https://cdn.discordapp.com/avatars/{MeId}/abc.webp?size=64", _vm.MyAvatar);
        }

        [Fact]
        public async Task No_avatar_hash_gives_Discords_default()
        {
            User(MeId, Me, null);
            await _vm.RefreshLightAsync();
            Assert.Equal("https://cdn.discordapp.com/embed/avatars/2.png", _vm.MyAvatar);
        }

        [Fact]
        public async Task An_unknown_account_is_asked_again_only_after_the_cache_learned()
        {
            await _vm.RefreshLightAsync(); Assert.Equal("", _vm.MyAvatar);
            User(MeId, Me, "abc");
            await _vm.RefreshLightAsync(); Assert.Equal("", _vm.MyAvatar);   // not every poll
            _vm.Refill();                                                   // ChromiumCache.Learned
            Assert.Equal($"https://cdn.discordapp.com/avatars/{MeId}/abc.webp?size=64", _vm.MyAvatar);
        }

        [Fact]
        public async Task The_web_value_wins_for_the_same_account()
        {
            User(MeId, Me, "abc");
            _web.MeAvatar = $"https://cdn.discordapp.com/avatars/{MeId}/web.webp?size=80";
            _vm.Mode = BridgeViewModel.BackendMode.Web; await _vm.RefreshLightAsync();
            Assert.Equal(_web.MeAvatar, _vm.MyAvatar);
            _vm.Mode = BridgeViewModel.BackendMode.Auto; await _vm.RefreshLightAsync();
            Assert.Equal("desktop", _vm.DataSource); Assert.Equal(_web.MeAvatar, _vm.MyAvatar);
        }

        [Fact]
        public async Task Two_accounts_show_the_data_tiers_own()
        {
            _desktop.Account = Other; User(MeId, Me, "abc"); User(OtherId, Other, "def");
            _web.MeAvatar = $"https://cdn.discordapp.com/avatars/{MeId}/web.webp?size=80";
            _vm.Mode = BridgeViewModel.BackendMode.Web; await _vm.RefreshLightAsync();
            Assert.Equal(_web.MeAvatar, _vm.MyAvatar);
            _vm.Mode = BridgeViewModel.BackendMode.Auto; await _vm.RefreshLightAsync();
            Assert.True(_vm.AccountMismatch);
            Assert.Equal($"https://cdn.discordapp.com/avatars/{OtherId}/def.webp?size=64", _vm.MyAvatar);
        }
    }
}
