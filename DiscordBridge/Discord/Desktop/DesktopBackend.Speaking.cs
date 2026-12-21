using System;
using System.Threading;

namespace DiscordBridge
{
    /// <summary>
    /// Speaking in a server room between polls: the poll runs ≥ 2 s apart in a call (5 s in a game), the joined room's row alone every
    /// `RoomSpeakingMs` on the worker. Never queued twice, never in front of a waiting command.
    /// </summary>
    public sealed partial class DesktopBackend
    {
        private System.Threading.Timer _roomTimer; private int _roomQueued, _roomReads;
        private readonly object _roomLock = new object();

        /// <summary>From each voice read: a server room (connected, no call tiles: its people are the sidebar's occupants) keeps the reader running.</summary>
        private VoiceState FollowRoom(VoiceState v)
        {
            var on = v != null && v.Connected && v.Participants.Count == 0;
            lock (_roomLock)
            {
                if (on && _roomTimer == null) { var ms = DiscordBridgePlugin.Consts.RoomSpeakingMs; _roomTimer = new System.Threading.Timer(_ => RoomTick(), null, ms, ms); }
                else if (!on && _roomTimer != null) { _roomTimer.Dispose(); _roomTimer = null; _d.StopRoomSpeaking(); }   // on the worker already
            }
            return v;
        }
        private void RoomTick()
        {
            if (Volatile.Read(ref _commandsWaiting) > 0 || Interlocked.Exchange(ref _roomQueued, 1) == 1) return;
            Worker.Add(() =>
            {
                try
                {
                    lock (_roomLock) if (_roomTimer == null) return;
                    var sw = System.Diagnostics.Stopwatch.StartNew(); _d.ReadRoomSpeaking();
                    if (sw.ElapsedMilliseconds >= 50 || ++_roomReads % 50 == 1) _d.Note($"[perf] room speaking {sw.ElapsedMilliseconds} ms (read {_roomReads})");
                }
                catch (Exception ex) { _d.Note("[speaking] room: " + ex.Message); }
                finally { Volatile.Write(ref _roomQueued, 0); }
            });
        }
        private void StopRoom() { lock (_roomLock) { _roomTimer?.Dispose(); _roomTimer = null; } }
    }
}
