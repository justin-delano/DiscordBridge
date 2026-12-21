using System;
using System.Collections.Generic;
using System.Linq;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>A forum's post cards read from the rendered tree.</summary>
    public sealed partial class DesktopDiscord
    {
        /// <summary>
        /// Forum view: post cards are ListItems of a nameless List in the main area, each with a Button "Post &lt;title&gt;, N messages…",
        /// a Text (the title) and a Hyperlink "&lt;author&gt;, post author" — no href, so ids are label:&lt;title&gt; and opening presses the card's Button.
        /// `more` scrolls the last card into view (ScrollItemPattern) before re-reading.
        /// </summary>
        public ListWindow<PostInfo> Posts(string guildId, string channelId, bool more = false)
        {
            if (!Ready()) return new ListWindow<PostInfo>();
            var cards = PostCards();
            // Discord keeps a forum's scroll: a first page read where it was left skips the newest posts (and the stored list lost them)
            if (!more && cards.Count > 0 && !AtForumTop(cards[0])) ScrollCards(true, () => false);
            if (more && cards.Count > 0 && ScrollTo(cards.Last(), "desktop posts page"))
            {
                // the next cards come from the server: wait up to 2.5 s for the last card to change (a fixed 700 ms read the same cards again)
                var last = PostTitle(cards.Last());
                WaitFor(() => (cards = PostCards()).Count > 0 && PostTitle(cards.Last()) != last, 2500);
            }
            var rows = RenderedPosts(guildId, channelId, true);
            cards = PostCards();
            if (rows.Count == 0 || cards.Count == 0) return new ListWindow<PostInfo>(rows);
            // the top = the header row before the first card (`AtForumTop`), the bottom = the cards' scroller
            return new ListWindow<PostInfo>(rows, AtForumTop(cards[0]), ScrollEdges(cards[0].Parent).end == true);
        }
        /// <summary>The cards rendered now, no scroll; `thumbnails` adds each thumbnail's src through IA2 (live only).</summary>
        internal List<PostInfo> RenderedPosts(string guildId, string channelId, bool thumbnails)
        {
            if (!Ready()) return new List<PostInfo>();
            var cards = PostCards();
            return PostsOf(cards.Select(c => Cached(() => SnapOf(c), null)).ToList(), guildId, channelId, thumbnails ? (i, p) => Thumbnail(cards[i], p) : (Action<int, PostInfo>)null);
        }
        /// <summary>`RenderedPosts` over a recorded window tree, without thumbnails; ids from the page path.</summary>
        internal List<PostInfo> ParsePosts(Node root)
        {
            var f = ForumOf(PathIn(root));
            return PostsOf(LocatePostCards(root), f.guild, f.channel, null);
        }
        /// <summary>The forum's ids from the page path (`/channels/&lt;g&gt;/&lt;c&gt;`); nulls elsewhere.</summary>
        internal static (string guild, string channel) ForumOf(string path)
        {
            var m = System.Text.RegularExpressions.Regex.Match(path ?? "", @"^/channels/(\d+)/(\d+)$");
            return m.Success ? (m.Groups[1].Value, m.Groups[2].Value) : ((string)null, (string)null);
        }
        /// <summary>Cards by title, first wins; `live(i, post)` runs after card i's parse when it holds a thumbnail.</summary>
        private List<PostInfo> PostsOf(IList<Node> cards, string guildId, string channelId, Action<int, PostInfo> live)
        {
            var out_ = new List<PostInfo>(); var seen = new HashSet<string>();
            for (var i = 0; i < cards.Count; i++)
            {
                var it = cards[i]; if (it == null) continue;
                var title = PostTitle(it); if (string.IsNullOrEmpty(title) || !seen.Add(title)) continue;
                var p = new PostInfo { Id = "label:" + title, GuildId = guildId, ChannelId = channelId, Title = title, Label = it.Name };
                try { if (Card(it, p) && live != null) live(i, p); } catch (Exception ex) { Log?.Invoke("desktop post card: " + ex.Message); }
                out_.Add(p);
            }
            return out_;
        }
        /// <summary>
        /// The card's parts, the web page's classes (raw view: the pill and count Groups are no control elements): tags `pill_`, author = the
        /// `anchor_` link's Text (its name adds a localized "post author"), first message = `message-content-&lt;id&gt;`, `messageCountText_`, the
        /// footer's `text-sm/normal_` age, the `reactionInner_` button (emoji Image + count Text). True when it holds a `thumbnailOverride_` image.
        /// </summary>
        private static bool Card(Node n, PostInfo p)
        {
            var all = RawAll(n).ToList();
            string Leaves(Node x) => x == null ? "" : string.Concat(RawAll(x).Where(d => d.Type == ControlType.Text && !d.Raw.Any(k => k.Type == ControlType.Text)).Select(d => d.Name)).Trim();
            int Digits(string t) { int v; return int.TryParse(new string(t.Where(char.IsDigit).ToArray()), out v) ? v : 0; }
            p.Tags = all.Where(d => d.Has("pill_")).Select(Leaves).Where(t => t.Length > 0).ToList();
            p.Author = Leaves(all.FirstOrDefault(d => d.Type == ControlType.Hyperlink && d.Has("anchor_")));
            var content = all.FirstOrDefault(d => d.Id.StartsWith("message-content-"));
            p.Preview = Leaves(content);
            if (content != null) p.StarterId = content.Id.Substring("message-content-".Length);   // a forum post's id is its first message's (web: the card's data-item-id)
            p.MessageCount = Digits(Leaves(all.FirstOrDefault(d => d.Has("messageCountText_"))));
            p.Age = Leaves(all.FirstOrDefault(d => d.Has("footer_"))?.Raw.FirstOrDefault(d => d.Has("text-sm/normal_")));
            var r = all.FirstOrDefault(d => d.Has("reactionInner_"));
            var face = r == null ? null : RawAll(r).FirstOrDefault(d => d.Type == ControlType.Image)?.Name;
            if (!string.IsNullOrEmpty(face)) p.Reaction = new ReactionInfo { Emoji = System.Text.RegularExpressions.Regex.IsMatch(face, @"^[\w~]+$") ? ":" + face + ":" : face, Count = Digits(Leaves(r)) };
            return all.Any(d => d.Has("thumbnailOverride_"));
        }
        /// <summary>The `thumbnailOverride_` image's src through IA2 at its center (UIA has no image URLs).</summary>
        private void Thumbnail(AutomationElement card, PostInfo p)
        {
            var thumb = card.FindAllDescendants(_cf.ByControlType(ControlType.Image)).FirstOrDefault(i => HasClass(ClassOf(i), "thumbnailOverride_"));
            var box = thumb == null ? System.Drawing.Rectangle.Empty : System.Drawing.Rectangle.Intersect(thumb.BoundingRectangle, _win.BoundingRectangle);
            var root = box.Width > 0 && box.Height > 0 ? Ia2Root() : null; if (root == null) return;
            var name = N(thumb);
            p.ThumbnailUrl = Ia2.Src(Ia2.ImageAt(root, box.X + box.Width / 2, box.Y + box.Height / 2, x => x == name));
        }
        /// <summary>
        /// The title is the `postTitleText_` Text, else the last Text before the author Hyperlink (a pinned card puts a "Pinned" Text, a tagged
        /// one its tags, in front of it; a deleted author has no Hyperlink). That Text's name also carries the unread badge ("… missing. NEW"); the card Button's label ("Post &lt;title&gt;, 12 messages…")
        /// holds the clean title, so trailing words are dropped until the rest appears in it — no badge word is matched. Control view.
        /// </summary>
        private static string PostTitle(Node card)
        {
            if (card == null) return null;
            string last = null;
            foreach (var d in card.Desc())
            {
                if (d.Type == ControlType.Hyperlink) break;
                if (d.Type == ControlType.Text) { var n = d.Name; if (n.Length == 0) continue; last = n; if (d.Has("postTitleText_")) break; }
            }
            last = last ?? card.First(x => x.Type == ControlType.Text)?.Name ?? "";
            var button = card.First(x => x.Type == ControlType.Button)?.Name ?? "";
            for (var t = last; !string.IsNullOrEmpty(t); t = t.Contains(" ") ? t.Substring(0, t.LastIndexOf(' ')).TrimEnd() : "")
                if (button.Contains(t)) return t;
            return last;
        }
        private string PostTitle(AutomationElement card) => PostTitle(SnapOf(card));
        private List<AutomationElement> PostCards()
        {
            var sidebar = _win.FindFirstDescendant(_cf.ByAutomationId("channels"));
            return _win.FindAllDescendants(_cf.ByControlType(ControlType.ListItem))
                .Where(it => !IsUnder(it, sidebar) && !Id(it).StartsWith("chat-messages-") && !HasAncestor(it, a => Id(a).StartsWith("chat-messages-")))
                .Where(it => it.FindFirstDescendant(_cf.ByControlType(ControlType.Button)) != null && it.FindFirstDescendant(_cf.ByControlType(ControlType.Text)) != null
                             && (it.FindFirstDescendant(_cf.ByControlType(ControlType.Hyperlink)) != null || HasClass(ClassOf(it), "card_")))   // a card whose author was deleted has no author link
                .ToList();
        }
        /// <summary>`PostCards()` in a recorded tree: control-view ListItems outside the `channels` sidebar and the chat rows, holding a Button and a
        /// Text, and an author Hyperlink or the `card_` class.</summary>
        private static List<Node> LocatePostCards(Node root)
        {
            var up = RawPairs(root).ToDictionary(x => x.node, x => x.parent);
            // `Parent` walks the raw view up to and including the first Window (`IsUnder`, `HasAncestor`)
            bool Above(Node n, Func<Node, bool> test)
            {
                for (var p = n; up.TryGetValue(p, out var a); p = a) { if (test(a)) return true; if (a.Type == ControlType.Window) break; }
                return false;
            }
            var sidebar = root.First(x => x.Id == "channels");
            return root.Desc().Where(it => it.Type == ControlType.ListItem)
                .Where(it => !(sidebar != null && Above(it, a => ReferenceEquals(a, sidebar))) && !it.Id.StartsWith("chat-messages-") && !Above(it, a => a.Id.StartsWith("chat-messages-")))
                .Where(it => it.First(x => x.Type == ControlType.Button) != null && it.First(x => x.Type == ControlType.Text) != null
                             && (it.First(x => x.Type == ControlType.Hyperlink) != null || it.Has("card_")))
                .ToList();
        }
    }
}
