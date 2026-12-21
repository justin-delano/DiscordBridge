using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace DiscordBridge
{
    public sealed partial class BridgeViewModel
    {
        private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
        private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
        private readonly object _lifecycleLock = new object();
        private readonly HashSet<Task> _active = new HashSet<Task>();
        private readonly List<Action> _unsubscribe = new List<Action>();
        private bool _stopping;
        private Task _stopTask;

        private Task Work(Func<Task> action)
        {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_lifecycleLock)
            {
                if (_stopping) return Task.CompletedTask;
                _active.Add(done.Task);
            }
            var completion = CompleteWorkAsync(action, done);
            TaskDeadline.Observe(completion);
            return done.Task;
        }

        private async Task CompleteWorkAsync(Func<Task> action, TaskCompletionSource<bool> done)
        {
            try { await ObserveAsync(action); done.TrySetResult(true); }
            catch (Exception ex) { done.TrySetException(ex); }
            finally { lock (_lifecycleLock) _active.Remove(done.Task); }
        }

        private async Task ObserveAsync(Func<Task> action)
        {
            if (!Abort.Current.CanBeCanceled) { Abort.Current = _lifetime.Token; Abort.IsPoll = true; }
            try { await action(); }
            catch (OperationCanceledException) when (_stopping) { }
            catch (Exception ex) { Status = F("LOCDiscordBridge_Msg_UpdateFailed", ex.Message); Logger.Error(ex, "[bridge] background work"); }
        }

        private void OnUi(Action action)
        {
            if (_stopping || _ui.HasShutdownStarted) return;
            _ui.BeginInvoke(new Action(() => { if (!_stopping) action(); }));
        }

        private void Subscribe(IDiscordBackend desktop)
        {
            if (desktop is DesktopBackend db)
            {
                Action changed = () => OnUi(DiscordChanged);
                Action learned = () => OnUi(() => { Refill(); DiscordChanged(); });
                Action<bool> restart = on => OnUi(() => RestartNeeded = on);
                Action<HashSet<string>> speaking = on => OnUi(() => SpeakingRead(on));
                db.Desktop.Changed += changed; ChromiumCache.Shared.Learned += learned;
                db.Desktop.RestartNeededChanged += restart; db.Desktop.SpeakingChanged += speaking;
                _unsubscribe.Add(() => { db.Desktop.Changed -= changed; ChromiumCache.Shared.Learned -= learned; db.Desktop.RestartNeededChanged -= restart; db.Desktop.SpeakingChanged -= speaking; });
            }
            Action<VoiceSettings> voice = s => OnUi(() => ApplyVoiceSettings(s));
            Action<DiscordNotification> notification = n => OnUi(() => Hub(n));
            Action<Presence> presence = p => OnUi(() => ApplyPresence(p));
            Action<Frecency> frecency = f => OnUi(() => ApplyFrecency(f));
            VoiceStore.Shared.Changed += voice; NotificationHub.Shared.Raised += notification; PresenceStore.Shared.Changed += presence; PresenceStore.Shared.FrecencyChanged += frecency;
            _unsubscribe.Add(() => { VoiceStore.Shared.Changed -= voice; NotificationHub.Shared.Raised -= notification; PresenceStore.Shared.Changed -= presence; PresenceStore.Shared.FrecencyChanged -= frecency; });
            if (PresenceStore.Shared.CurrentFrecency is Frecency known) OnUi(() => ApplyFrecency(known));
        }

        /// <summary>Stop accepting work and drain active operations and ordered cache writes before the host disposes its resources.</summary>
        public Task StopAsync()
        {
            lock (_lifecycleLock)
            {
                if (_stopTask != null) return _stopTask;
                _stopping = true; _historyGeneration++; PollingEnabled = false;
                if (_player != null) _player.Changed -= MediaChanged;
                foreach (var timer in _typing.Values) { timer.Stop(); timer.Tag = null; }
                foreach (var unsubscribe in _unsubscribe) unsubscribe(); _unsubscribe.Clear();
                if (ItemAction.Provider == ActionsFor) ItemAction.Provider = null;
                if (BridgeElements.Host == this) BridgeElements.Host = null;
                _lifetime.Cancel();
                _stopTask = DrainAsync(_active.ToArray());
                return _stopTask;
            }
        }

        private async Task DrainAsync(Task[] active)
        {
            try { await Task.WhenAll(active); }
            finally
            {
                try { await CacheWrites; }
                finally
                {
                    try { if (_nameColors != null) await _nameColors.Writes; }
                    finally
                    {
                        if (_recording) { _player?.CancelRecording(); EndRecording(); }
                        StopMedia(); Player = null;
                        _lifetime.Dispose();
                    }
                }
            }
        }
    }
}
