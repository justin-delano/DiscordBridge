using System;
using System.Collections.Generic;
using System.Linq;

namespace DiscordBridge
{
    public sealed partial class BridgeViewModel
    {
        // name → custom emoji URL (null = unknown); cleared every minute so names learned since (Discord's cache, the web session) resolve
        private readonly Dictionary<string, string> _customEmoji = new Dictionary<string, string>();
        private DateTime _customEmojiAt = DateTime.MinValue;

        private string CustomEmoji(string name)
        {
            if (_cache == null || string.IsNullOrEmpty(name)) return null;
            if (DateTime.UtcNow - _customEmojiAt > TimeSpan.FromMinutes(1)) { _customEmoji.Clear(); _customEmojiAt = DateTime.UtcNow; }
            var server = OpenServer?.Name; var key = server + "|" + name;   // a name two servers use resolves to the open server's
            if (_customEmoji.TryGetValue(key, out var url)) return url;
            try { var e = _cache.EmojiByName(name, server); url = e == null ? null : Emoji.CustomUrl(e.Id, e.Animated); } catch { url = null; }
            return _customEmoji[key] = url;
        }

        /// <summary>Text runs + emoji images for the template (links, chips and Discord's formatting marked), and each reaction's image (both tiers).</summary>
        private void Emojify(MessageInfo m)
        {
            if (m.EmojiUrls != null) foreach (var e in m.EmojiUrls) Learn(e.Key, e.Value);
            if (m.Formats != null && m.Formats.Any(s => s.Kind == "time" && s.Epoch == null)) Markdown.FromContent(m, ChromiumCache.Shared?.ContentOf(m.Id));   // a timestamp's epoch from Discord's raw text
            m.Parts = Markdown.Stylize(TextPart.Mentionify(TextPart.Linkify(Emoji.Split(m.Text, OwnEmoji(m)), m.Links, m.Stored ? null : m.Id), m.RoleMentions), m.Formats, m.Id);   // a stored row's channel chips press nothing
            ReplyEmoji(m, null);
            ChromiumCache.FillPoll(m, ChromiumCache.Shared.PollOf(m.Id));   // counts the voting view hides, your vote (as Discord last loaded them)
            PollState(m);
            SystemFacts(m);
            ThreadFacts(m);
            foreach (var r in m.Reactions)
                if (!string.IsNullOrEmpty(r.ImageUrl)) LearnEmoji(r);
                else { r.ImageUrl = Emoji.ImageOf(r.Emoji, CustomEmoji); r.ImageByName = true; }
        }

        /// <summary>A reply preview's runs and emoji: a :name: through the quoted row's own emoji (in `batch`, else shown), else the one stored emoji of that name.</summary>
        private void ReplyEmoji(MessageInfo m, IList<MessageInfo> batch)
        {
            if (string.IsNullOrEmpty(m.ReplyTo)) { m.ReplyParts = null; return; }
            var quoted = string.IsNullOrEmpty(m.ReplyId) || m.ReplyTo.IndexOf(':') < 0 ? null : batch?.FirstOrDefault(x => x.Id == m.ReplyId) ?? _shown.All.FirstOrDefault(x => x.Id == m.ReplyId);
            m.ReplyParts = Emoji.Split(m.ReplyTo, quoted != null ? OwnEmoji(quoted) : CustomEmoji);
        }

        /// <summary>A row's custom emoji by name: its own image of that name first (exact), else the one stored emoji of that name.</summary>
        private Func<string, string> OwnEmoji(MessageInfo m) => name =>
        {
            var animated = false; var id = m.EmojiUrls != null && m.EmojiUrls.TryGetValue(name, out var url) ? Emoji.CustomId(url, out animated) : null;
            return id != null ? Emoji.CustomUrl(id, animated) : CustomEmoji(name);
        };

        private readonly HashSet<string> _learned = new HashSet<string>();
        /// <summary>A custom emoji's id ↔ name from an image a row shows (reaction pills, the text's own emoji; both tiers), kept without a server (a name
        /// alone never resolves another row's emoji on a server: `EmojiByName`).</summary>
        private void LearnEmoji(ReactionInfo r) => Learn(r.Emoji?.Trim(':'), r.ImageUrl);
        private void Learn(string name, string url)
        {
            var id = Emoji.CustomId(url, out var animated);
            if (id == null || string.IsNullOrEmpty(name) || _cache == null || !_learned.Add(id)) return;
            Write(() => _cache.PutEmojis(new[] { new CacheStore.EmojiRow { Id = id, Name = name, Animated = animated } }));
        }
    }
}
