using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>A desktop press refused while Shift/Ctrl/Alt/Win is held ends the command ("modifier-held") instead of letting it carry on.</summary>
    public class ModifierHeldTests : IDisposable
    {
        private readonly FakeBackend _web = new FakeBackend { Name = "web" };
        private readonly FakeBackend _desktop = new FakeBackend { Name = "desktop", Caps = Caps.Read | Caps.Voice | Caps.Poll };
        private readonly string _db = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", Guid.NewGuid().ToString("N") + ".db");
        private readonly CacheStore _cache;
        private readonly BridgeViewModel _vm;

        public ModifierHeldTests()
        {
            _cache = new CacheStore(_db);
            _vm = new BridgeViewModel(_web, _desktop, _cache, null) { Mode = BridgeViewModel.BackendMode.Web };
        }
        public void Dispose() { _cache.Dispose(); try { File.Delete(_db); } catch { } }

        [Fact]
        public async Task A_refused_press_ends_the_command_with_its_own_result()
        {
            _web.Refuses = "dm:300";
            await _vm.RunAsync("dm.open:300");
            Assert.Equal("modifier-held", _vm.LastResult);
            Assert.Equal("dm.open:300", _vm.LastCommand);
            Assert.Equal("dm:300", _web.Calls.Last(c => c.StartsWith("dm:")));
            Assert.DoesNotContain("messages", _web.Calls.SkipWhile(c => c != "dm:300"));   // no read of whatever Discord shows after the skipped press
            _web.Refuses = null;
            await _vm.RunAsync("dm.open:300");
            Assert.Equal("ok", _vm.LastResult);
        }

        [Fact]
        public void Inside_a_command_the_refusal_sticks_and_outside_it_is_gone()
        {
            var keys = DesktopDiscord.KeysHeld;
            try
            {
                DesktopDiscord.KeysHeld = () => true;
                using (var scope = new DesktopDiscord.InputScope())
                {
                    Assert.Throws<ModifierHeldException>(() => DesktopDiscord.NoModifier("first"));   // after its wait (≤ 1.5 s)
                    Assert.True(scope.Refused);
                    DesktopDiscord.KeysHeld = () => false;
                    var sw = Stopwatch.StartNew();
                    Assert.Throws<ModifierHeldException>(() => DesktopDiscord.NoModifier("second"));   // released meanwhile: still refused, at once
                    Assert.True(sw.ElapsedMilliseconds < 500, sw.ElapsedMilliseconds + " ms");
                }
                DesktopDiscord.NoModifier("next command");
            }
            finally { DesktopDiscord.KeysHeld = keys; }
        }

        [Fact]
        public void A_stopped_commands_cleanup_still_presses_once_the_keys_are_released()
        {
            var keys = DesktopDiscord.KeysHeld; var wait = DesktopDiscord.CleanupKeysMs;
            try
            {
                DesktopDiscord.CleanupKeysMs = 300;
                using (var scope = new DesktopDiscord.InputScope())
                {
                    DesktopDiscord.KeysHeld = () => true;
                    Assert.Throws<ModifierHeldException>(() => DesktopDiscord.NoModifier("command"));
                    Assert.Throws<ModifierHeldException>(() => Abort.Cleanup(() => DesktopDiscord.NoModifier("close")));   // still held after the wait: nothing pressed
                    var since = Stopwatch.StartNew();
                    DesktopDiscord.KeysHeld = () => since.ElapsedMilliseconds < 150;
                    Abort.Cleanup(() => DesktopDiscord.NoModifier("close"));   // released during the wait: the close goes ahead despite the refusal
                    Assert.False(Abort.InCleanup);
                    Assert.Throws<ModifierHeldException>(() => DesktopDiscord.NoModifier("command again"));   // the command itself stays refused
                    Assert.True(scope.Refused);
                }
            }
            finally { DesktopDiscord.KeysHeld = keys; DesktopDiscord.CleanupKeysMs = wait; }
        }
    }
}
