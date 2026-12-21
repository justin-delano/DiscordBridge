using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>One of Discord's quick reactions (the message menu's `message-quickreact-*` items, in menu order), its emoji known exactly.</summary>
    public sealed class QuickReaction
    {
        /// <summary>Its position among the menu's quick reactions (0–3): what `msg.quickreact` presses.</summary>
        [JsonProperty("slot")] public int Slot { get; set; }
        /// <summary>A standard emoji's characters; null for a server emoji.</summary>
        [JsonProperty("char")] public string Char { get; set; }
        /// <summary>A server emoji's id (the item's own id carries it); null for a standard one.</summary>
        [JsonProperty("id")] public string EmojiId { get; set; }
        /// <summary>The shortcode name, when the add-reaction submenu named it (`:name:`).</summary>
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("animated")] public bool Animated { get; set; }
        /// <summary>The emoji as text: its characters, or `&lt;:name:id&gt;` (RichText draws either).</summary>
        [JsonIgnore] public string Text => Char ?? "<" + (Animated ? "a" : "") + ":" + (string.IsNullOrEmpty(Name) ? "emoji" : Name) + ":" + EmojiId + ">";
        [JsonIgnore] public string ImageUrl => Char != null ? Emoji.ImageOf(Char, null) : Emoji.CustomUrl(EmojiId, Animated);
        [JsonIgnore] public string Shortcode => string.IsNullOrEmpty(Name) ? Text : ":" + Name + ":";
        /// <summary>Reacts with it to SelectedMessage (Discord's quick reaction in that message's menu).</summary>
        public string ReactCommand => "msg.quickreact:" + Slot;
        [JsonIgnore] public ItemVerbs Do => new ItemVerbs(this);
        public override string ToString() => Shortcode;
    }

    /// <summary>What one open message menu showed (both tiers): the quick-react items and, when the add-reaction submenu was open, its emoji items.</summary>
    public sealed class QuickReactRead
    {
        /// <summary>`message-quickreact-&lt;key&gt;` in menu order: key = a server emoji's id, else the slot's index; `Src` its image, `Text` the characters
        /// Discord draws when it has no image.</summary>
        public List<Item> Slots { get; set; } = new List<Item>();
        /// <summary>`message-add-reaction--&lt;key&gt;`: key = a server emoji's id or a standard emoji's characters, `Label` ":name:", `Src` its image.</summary>
        public List<Item> Recent { get; set; } = new List<Item>();
        public sealed class Item { public string Key { get; set; } public string Src { get; set; } public string Text { get; set; } public string Label { get; set; } }
    }

    /// <summary>
    /// Pairs quick-react slots with emojis, exact only. A server emoji: its id is in the slot's item id. A standard one's item carries only Discord's image
    /// (`/assets/&lt;hash&gt;.svg`, the same address its submenu item draws): the submenu's character for that image address, learned whenever the
    /// submenu was open, is its face. Anything else stays unknown and the slot shows nothing.
    /// </summary>
    public static class QuickReact
    {
        /// <summary>Discord's image path of a standard emoji (`/assets/…`), from an absolute or relative address; null otherwise.</summary>
        public static string AssetPath(string src)
        {
            if (string.IsNullOrEmpty(src)) return null;
            var i = src.IndexOf("/assets/"); if (i < 0) return null;
            var p = src.Substring(i); var q = p.IndexOfAny(new[] { '?', '#' });
            return q < 0 ? p : p.Substring(0, q);
        }
        private static bool IsId(string key) => key != null && key.Length >= 15 && key.All(char.IsDigit);
        private static bool IsChars(string key) => !string.IsNullOrEmpty(key) && key.Any(c => c > 127);

        /// <summary>Image path → characters, from the submenu's standard emoji items.</summary>
        public static Dictionary<string, string> Assets(QuickReactRead read)
        {
            var map = new Dictionary<string, string>();
            foreach (var r in read?.Recent ?? new List<QuickReactRead.Item>())
            {
                var path = AssetPath(r.Src); if (path == null || !IsChars(r.Key)) continue;
                if (map.TryGetValue(path, out var had) && had != r.Key) { map[path] = null; continue; }   // one image, two characters: neither
                map[path] = r.Key;
            }
            return map.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value);
        }

        /// <summary>The slots whose emoji is known exactly; `assets` = image path → characters (stored and just learned).</summary>
        public static List<QuickReaction> Faces(QuickReactRead read, IDictionary<string, string> assets)
        {
            var faces = new List<QuickReaction>(); if (read == null) return faces;
            var names = read.Recent.Where(r => !string.IsNullOrEmpty(r.Key) && !string.IsNullOrEmpty(r.Label)).GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.First().Label.Trim(':'));
            for (var i = 0; i < read.Slots.Count; i++)
            {
                var s = read.Slots[i];
                if (IsId(s.Key))
                {
                    Emoji.CustomId(s.Src, out var animated);
                    faces.Add(new QuickReaction { Slot = i, EmojiId = s.Key, Name = names.TryGetValue(s.Key, out var n) ? n : null, Animated = animated || Emoji.IsAnimated(s.Key) });
                    continue;
                }
                var chars = IsChars(s.Text) ? s.Text.Trim() : AssetPath(s.Src) is string p && assets != null && assets.TryGetValue(p, out var c) ? c : null;
                if (chars != null) faces.Add(new QuickReaction { Slot = i, Char = chars, Name = names.TryGetValue(chars, out var cn) ? cn : null });
            }
            return faces;
        }
    }
}
