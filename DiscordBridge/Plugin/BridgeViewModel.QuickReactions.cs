using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace DiscordBridge
{
    /// <summary>
    /// Discord's quick reactions (the message menu's first row): learned whenever an action opens a message menu, never opened for them; stored per
    /// account and shown from the store at once. Only slots whose emoji is known exactly are listed (`QuickReact.Faces`).
    /// </summary>
    public sealed partial class BridgeViewModel
    {
        /// <summary>The quick reactions whose emoji is known (Slot, Text, Char, EmojiId, Name, ImageUrl, ReactCommand); empty until a menu showed them.</summary>
        public ObservableCollection<QuickReaction> QuickReactions { get; } = new ObservableCollection<QuickReaction>();
        public bool HasQuickReactions => QuickReactions.Count > 0;
        private Dictionary<string, string> _emojiAssets;

        /// <summary>After a command: what a message menu it opened showed, on either tier.</summary>
        private void LearnQuickReactions()
        {
            foreach (var b in new[] { _web, _desktop })
            {
                var read = b?.TakeQuickReactions(); if (read == null) continue;
                var assets = _emojiAssets ?? (_emojiAssets = _cache?.EmojiAssets() ?? new Dictionary<string, string>());
                var learned = QuickReact.Assets(read).Where(kv => !assets.TryGetValue(kv.Key, out var had) || had != kv.Value).ToDictionary(kv => kv.Key, kv => kv.Value);
                foreach (var kv in learned) assets[kv.Key] = kv.Value;
                if (learned.Count > 0 && _cache != null) { var c = _cache; Write(() => c.PutEmojiAssets(learned)); }
                if (read.Slots.Count == 0) continue;
                var faces = QuickReact.Faces(read, assets);
                Replace(QuickReactions, faces); Save(b, "quickreact", faces, f => f.Slot.ToString());
            }
        }

        /// <summary>The stored quick reactions of the data tier's account, while none were read this run.</summary>
        private void ShowStoredQuickReactions(IDiscordBackend b) { if (QuickReactions.Count == 0) Replace(QuickReactions, Cached<QuickReaction>(b, "quickreact")); }
    }
}
