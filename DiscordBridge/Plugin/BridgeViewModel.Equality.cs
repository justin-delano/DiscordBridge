using System.Collections.Generic;
using Newtonsoft.Json;

namespace DiscordBridge
{
    public sealed partial class BridgeViewModel
    {
        // Poll/list rows avoid JSON strings; complex message cards keep the serializer's existing comparison.
        internal static bool Same<T>(T a, T b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            switch (a)
            {
                case string x when b is string y: return x == y;
                case ChannelInfo x when b is ChannelInfo y:
                    return x.Id == y.Id && x.GuildId == y.GuildId && x.Name == y.Name && x.Label == y.Label && x.IsVoice == y.IsVoice
                        && x.Kind == y.Kind && x.ParentId == y.ParentId && x.CategoryId == y.CategoryId && x.CategoryName == y.CategoryName
                        && x.Collapsed == y.Collapsed && x.Unread == y.Unread && x.Mentions == y.Mentions && x.LastThread == y.LastThread
                        && x.Muted == y.Muted && x.IsListed == y.IsListed && SequenceSame(x.Users, y.Users);
                case ServerInfo x when b is ServerInfo y:
                    return x.Id == y.Id && x.Name == y.Name && x.Label == y.Label && x.IconUrl == y.IconUrl && x.Selected == y.Selected
                        && x.Unread == y.Unread && x.Mentions == y.Mentions && x.IsFolder == y.IsFolder && x.FolderId == y.FolderId
                        && x.Expanded == y.Expanded && x.Color == y.Color && x.Muted == y.Muted && SequenceSame(x.GuildIds, y.GuildIds);
                case DmInfo x when b is DmInfo y:
                    return x.Id == y.Id && x.Name == y.Name && x.Label == y.Label && x.AvatarUrl == y.AvatarUrl && SequenceSame(x.AvatarUrls, y.AvatarUrls)
                        && x.Unread == y.Unread && x.Mentions == y.Mentions && x.Status == y.Status && x.Subtext == y.Subtext
                        && x.IsGroup == y.IsGroup && x.MemberCount == y.MemberCount && x.Muted == y.Muted;
                case FriendInfo x when b is FriendInfo y:
                    return x.Id == y.Id && x.Name == y.Name && x.Status == y.Status && x.Subtext == y.Subtext && x.AvatarUrl == y.AvatarUrl
                        && x.Label == y.Label && x.Relation == y.Relation && x.Username == y.Username;
                case MemberInfo x when b is MemberInfo y:
                    return x.Id == y.Id && x.Name == y.Name && x.Label == y.Label && x.AvatarUrl == y.AvatarUrl && x.Status == y.Status
                        && x.Activity == y.Activity && x.ActivityLabel == y.ActivityLabel && x.CustomStatus == y.CustomStatus
                        && x.Kind == y.Kind && x.Count == y.Count && x.CategoryName == y.CategoryName && x.ExactUsername == y.ExactUsername;
                case VoiceUser x when b is VoiceUser y:
                    return x.Name == y.Name && x.Speaking == y.Speaking && x.Muted == y.Muted && x.Deafened == y.Deafened && x.Streaming == y.Streaming
                        && x.AvatarUrl == y.AvatarUrl && x.Label == y.Label && x.Effect == y.Effect && x.EffectEmoji == y.EffectEmoji;
                default: return JsonConvert.SerializeObject(a) == JsonConvert.SerializeObject(b);
            }
        }

        private static bool SequenceSame<T>(IList<T> a, IList<T> b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Count != b.Count) return false;
            for (var i = 0; i < a.Count; i++) if (!Same(a[i], b[i])) return false;
            return true;
        }
    }
}
