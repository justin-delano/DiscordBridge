using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>The view model outlives every view: an element shown and taken out again must not stay reachable from it.</summary>
    public class ElementLifetimeTests
    {
        [Theory]
        [InlineData("OutputVolume")]
        [InlineData("OutputDevice")]
        public Task An_element_taken_out_of_its_view_is_let_go(string name) => StaTest.Run(async () =>
        {
            var vm = new BridgeViewModel(new FakeBackend { Name = "web" }, new FakeBackend { Name = "desktop", Caps = Caps.Read | Caps.Voice | Caps.Poll }, null, null);
            var never = Build(name, vm);                    // built, never shown
            var shown = await ShownAndRemoved(name, vm);    // shown, then taken out of its window
            for (var i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); }
            GC.Collect();
            Assert.False(never.IsAlive, name + " never shown is still held");
            Assert.False(shown.IsAlive, name + " shown and removed is still held");
            GC.KeepAlive(vm);
        });

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference Build(string name, BridgeViewModel vm) => new WeakReference(BridgeElements.Create(ElementCatalog.Resolve(name, out var face), vm, null, face));

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static async Task<WeakReference> ShownAndRemoved(string name, BridgeViewModel vm)
        {
            var w = new Window { Width = 300, Height = 100, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
            w.Content = BridgeElements.Create(ElementCatalog.Resolve(name, out var face), vm, null, face);
            var weak = new WeakReference(w.Content);
            w.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            w.Content = null; await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            w.Close();
            return weak;
        }
    }
}
