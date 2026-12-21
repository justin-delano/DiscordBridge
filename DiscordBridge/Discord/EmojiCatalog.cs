using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>One emoji of the browser: a standard one (Char) or a server's own (Id, Server).</summary>
    public sealed class EmojiInfo : INotifyPropertyChanged
    {
        public string Name { get; set; }
        /// <summary>Every shortcode Discord accepts for it (the first = Name).</summary>
        public List<string> Names { get; set; } = new List<string>();
        public string Char { get; set; }
        /// <summary>A standard category key (people, nature, …) or, for a server's emoji, "server:&lt;server name&gt;".</summary>
        public string Category { get; set; }
        public string Id { get; set; }
        public bool Animated { get; set; }
        public string Server { get; set; }
        public string ImageUrl { get; set; }
        private bool _usable = true;
        /// <summary>Usable where you are now: standard ones always; a server's own with Nitro, else only on that server.</summary>
        public bool Usable { get { return _usable; } set { if (_usable == value) return; _usable = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Usable))); } }
        /// <summary>The id, the character, or for a server emoji the app named only (no id in UIA) "&lt;server&gt;/&lt;name&gt;".</summary>
        public string Key => Id ?? Char ?? Server + "/" + Name;
        public string PickCommand => "emoji.pick:" + Key;
        private bool _favorite;
        /// <summary>One of your Discord favorites (as stored, or just toggled here); `FavoriteCommand` toggles it.</summary>
        [JsonIgnore] public bool IsFavorite { get { return _favorite; } set { if (_favorite == value) return; _favorite = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsFavorite))); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FavoriteCommand))); } }
        [JsonIgnore] public string FavoriteCommand => (IsFavorite ? "emoji.unfavorite:" : "emoji.favorite:") + Key;
        [JsonIgnore] public ItemVerbs Do => new ItemVerbs(this);
        public string Shortcode => ":" + Name + ":";
        public event PropertyChangedEventHandler PropertyChanged;
        public override string ToString() => Shortcode;
    }

    /// <summary>A section of the browser: a standard category or one server's emojis.</summary>
    public sealed class EmojiCategory : INotifyPropertyChanged
    {
        public string Key { get; set; }
        /// <summary>Localized for standard categories (`LOCDiscordBridge_EmojiCategory_&lt;key&gt;`), the server's name for a server.</summary>
        public string Name { get; set; }
        public bool IsServer { get; set; }
        /// <summary>The rail's icon: a standard section's first emoji, a server's icon; null = none known (show the name's initial).</summary>
        public string IconUrl { get; set; }
        private bool _open;
        /// <summary>The section the grid shows (`EmojiCategory`); a theme's row trigger.</summary>
        public bool IsOpen { get { return _open; } set { if (_open == value) return; _open = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsOpen))); } }
        public event PropertyChangedEventHandler PropertyChanged;
        public string SelectCommand => "emoji.category:" + Key;
        [JsonIgnore] public ItemVerbs Do => new ItemVerbs(this);
        public override string ToString() => Name;
    }

    /// <summary>
    /// The standard emoji catalog shipped as emojis.json (harvested from Discord's own picker by tools/harvest-emojis.py: its category keys, every
    /// shortcode of each emoji, the characters as hex code points). Loaded once, on first use.
    /// </summary>
    public static class EmojiCatalog
    {
        private sealed class FileDto { public List<string> categories { get; set; } public List<EntryDto> emojis { get; set; } }
        private sealed class EntryDto { public string c { get; set; } public List<string> n { get; set; } public string u { get; set; } }

        private static readonly Lazy<(List<string> categories, List<EmojiInfo> emojis)> Data = new Lazy<(List<string>, List<EmojiInfo>)>(Load);
        public static IReadOnlyList<string> Categories => Data.Value.categories;
        public static IReadOnlyList<EmojiInfo> Standard => Data.Value.emojis;

        /// <summary>The standard emoji with this shortcode (with or without colons), null when none.</summary>
        public static EmojiInfo ByName(string name)
        {
            var n = (name ?? "").Trim().Trim(':');
            return n.Length == 0 ? null : Standard.FirstOrDefault(e => e.Names.Contains(n));
        }

        /// <summary>The standard emoji drawn by these characters (with or without U+FE0F), null when none. Discord's picker search matches names, never
        /// characters: a reaction by character types its shortcode.</summary>
        public static EmojiInfo ByChar(string ch)
        {
            var c = (ch ?? "").Trim(); if (c.Length == 0) return null;
            string Bare(string s) => s.Replace("️", "");
            return Standard.FirstOrDefault(e => e.Char == c) ?? Standard.FirstOrDefault(e => Bare(e.Char) == Bare(c));
        }

        private static (List<string>, List<EmojiInfo>) Load()
        {
            try
            {
                // next to the plugin assembly; the test runner shadow-copies it, so its base directory is the other place
                var path = new[] { Path.GetDirectoryName(typeof(EmojiCatalog).Assembly.Location), AppDomain.CurrentDomain.BaseDirectory }
                    .Where(d => !string.IsNullOrEmpty(d)).Select(d => Path.Combine(d, "emojis.json")).FirstOrDefault(File.Exists);
                if (path == null) return (new List<string>(), new List<EmojiInfo>());
                var f = JsonConvert.DeserializeObject<FileDto>(File.ReadAllText(path));
                var list = f.emojis.Select(e =>
                {
                    var ch = string.Concat(e.u.Split('-').Select(h => char.ConvertFromUtf32(Convert.ToInt32(h, 16))));
                    return new EmojiInfo { Name = e.n[0], Names = e.n, Char = ch, Category = e.c, ImageUrl = Emoji.ImageOf(ch, null) };
                }).ToList();
                return (f.categories, list);
            }
            catch (Exception) { return (new List<string>(), new List<EmojiInfo>()); }   // the browser then lists server emojis only
        }
    }
}
