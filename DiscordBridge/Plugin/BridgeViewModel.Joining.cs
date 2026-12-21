using System;
using System.Collections.Generic;
using System.Linq;

namespace DiscordBridge
{
    /// <summary>
    /// A voice join shows you in the room at once, as Discord does (owner), and out of the room you were in; a refused join puts the rooms back.
    /// Polls that read Discord before it lists you keep the move (`HeldOccupants`) until a read agrees or `JoinHoldTime` passes.
    /// </summary>
    public sealed partial class BridgeViewModel
    {
        private static readonly TimeSpan JoinHoldTime = TimeSpan.FromSeconds(6);
        private ChannelInfo _joinRoom; private VoiceUser _joinMe; private DateTime _joinUntil;

        /// <summary>
        /// The optimistic move; returns the rooms' occupants as they were, for `UndoJoin`. A room tucked in a collapsed group is shown in it first
        /// (Discord keeps the joined room showing there) and leaves again on undo.
        /// </summary>
        private List<(string id, string name, List<VoiceUser> users, bool added)> ShowJoining(IDiscordBackend b, ChannelInfo target)
        {
            var was = new List<(string, string, List<VoiceUser>, bool)>();
            var room = _allChannels.FirstOrDefault(c => c.IsVoice && SameRoom(c, target)) ?? ShowTucked(b, target, was); if (room == null) return was;
            var me = new VoiceUser { Name = MyNameIn(room.GuildId), UserId = MyId(), AvatarUrl = MyAvatar };
            if (string.IsNullOrEmpty(me.Name)) return was;
            foreach (var c in _allChannels.Where(c => c.IsVoice && c.Users != null).ToList())
            {
                var here = ReferenceEquals(c, room);
                var mine = c.Users.Where(u => IsMe(u.Name, u.UserId, c.GuildId)).ToList();
                if (here ? mine.Count > 0 : mine.Count != 1) continue;   // already there; elsewhere only one exact match moves
                was.Add((c.Id, c.Name, c.Users, false));
                SetOccupants(c, here ? c.Users.Concat(new[] { me }).ToList() : c.Users.Where(u => !ReferenceEquals(u, mine[0])).ToList());
            }
            if (room.Users == null) { was.Add((room.Id, room.Name, null, false)); SetOccupants(room, new List<VoiceUser> { me }); }
            _joinRoom = room; _joinMe = me; _joinUntil = DateTime.UtcNow + JoinHoldTime;
            UpdateVoiceUsers();
            return was;
        }

        private void UndoJoin(IDiscordBackend b, List<(string id, string name, List<VoiceUser> users, bool added)> was)
        {
            _joinRoom = null; _joinMe = null;
            foreach (var (id, name, users, added) in was)
            {
                var c = _allChannels.FirstOrDefault(x => x.Id == id) ?? _allChannels.FirstOrDefault(x => x.IsVoice && SameRoom(x, new ChannelInfo { Id = id, Name = name, IsVoice = true }));
                if (c == null) continue;
                if (added) { SetChannels(_allChannels.Where(x => !ReferenceEquals(x, c)).ToList(), b); N(nameof(OpenChannel)); }
                else SetOccupants(c, users);
            }
            UpdateVoiceUsers();
        }

        /// <summary>
        /// The one tucked voice row of the open server matching `target`, put into its collapsed group where the group's order has it (before the
        /// first shown row tucked after it); recorded in `was` as added.
        /// </summary>
        private ChannelInfo ShowTucked(IDiscordBackend b, ChannelInfo target, List<(string, string, List<VoiceUser>, bool)> was)
        {
            var hits = _tucked.SelectMany(kv => kv.Value.Select((c, n) => (cat: kv.Key, c, n))).Where(t => t.c.IsVoice && SameRoom(t.c, target)).Take(2).ToList();
            if (hits.Count != 1) return null;
            var (catId, row, order) = hits[0];
            if (!string.IsNullOrEmpty(row.GuildId) && row.GuildId != OpenGuildId) return null;
            var i = _allChannels.FindIndex(c => c.Id == catId && c.IsCategory); if (i < 0 || !_allChannels[i].Collapsed) return null;
            var tucked = _tucked[catId]; var end = SegmentEnd(_allChannels, i); var at = end;
            for (var k = i + 1; k < end; k++) { var n = tucked.FindIndex(t => SameRoom(t, _allChannels[k])); if (n > order) { at = k; break; } }
            var room = Clone(row); room.Users = row.Users?.ToList();
            var all = _allChannels.ToList(); all.Insert(at, room);
            SetChannels(all, b); N(nameof(OpenChannel));
            room = _allChannels.FirstOrDefault(c => c.Id == room.Id); if (room == null) return null;
            was.Add((room.Id, room.Name, null, true));
            return room;
        }

        /// <summary>
        /// A poll's occupants while a join settles: you stay in the joined room and out of the others until Discord's read lists you there (the hold
        /// then ends) or the hold times out.
        /// </summary>
        private void HeldOccupants(ChannelInfo known, List<VoiceUser> read)
        {
            if (_joinRoom == null || read == null) return;
            if (DateTime.UtcNow > _joinUntil) { _joinRoom = null; _joinMe = null; return; }
            var here = SameRoom(known, _joinRoom) || known.Id == _joinRoom.Id;
            var mine = read.Where(u => IsMe(u.Name, u.UserId, known.GuildId)).ToList();
            if (here) { if (mine.Count > 0) { _joinRoom = null; _joinMe = null; } else read.Add(_joinMe); }
            else if (mine.Count == 1) read.Remove(mine[0]);
        }

        /// <summary>A room's occupants replaced: a new row instance, so the lists re-template it (ChannelInfo raises nothing).</summary>
        private void SetOccupants(ChannelInfo c, List<VoiceUser> users)
        {
            var fresh = Clone(c); fresh.Users = users;
            var i = _allChannels.IndexOf(c); if (i < 0) return;
            _allChannels[i] = fresh; Swap(Channels, c, fresh);
        }
    }
}
