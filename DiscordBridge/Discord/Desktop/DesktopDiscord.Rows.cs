using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>
    /// Message rows read in one UIA round trip: a CacheRequest (subtree, raw view, no live references) fetched with the row search returns every
    /// row's whole subtree with the properties the parser needs, which then runs in memory. The live walk made ~8 cross-process calls per row
    /// (~5 ms each row, 0.3–0.65 s per poll). Every property read must be in the request, so the parser only sees `Node`, never an element.
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        /// <summary>The message rows (`chat-messages-*` ListItems) with their subtrees, from one cached search.</summary>
        private List<Node> MessageRows()
        {
            // a thread in Discord's side panel beside its text channel: the parent's rows only (PanelRows)
            var path = DocumentPath();
            using (RowsRequest().Activate())
            {
                // Discord's "new" divider comes along (document order): the row after it is the first unread (`_firstUnread`)
                var found = _win.FindAllDescendants(_cf.ByControlType(ControlType.ListItem).Or(_cf.ByAutomationId(NewMessagesBar)));
                var ids = found.Select(li => Cached(() => li.Properties.AutomationId.ValueOrDefault, null) ?? "").ToList();
                _firstUnread = FirstUnread(ids);
                var panel = PanelRows(ids, path);
                return found.Where((li, i) => IsChatRow(ids[i], panel)).Select(Snap).ToList();
            }
        }
        /// <summary>
        /// The side panel's row prefix when its rows are not the open conversation's: a thread beside its text channel renders a second chat list
        /// (the parent's rows are ours). A forum renders cards, so a post beside it is the only chat list (live: its rows were dropped, the post
        /// showed none). Null = every chat row counts.
        /// </summary>
        private static string PanelRows(IList<string> ids, string path)
        {
            var side = SidePanel.Match(path ?? ""); if (!side.Success) return null;
            var panel = "chat-messages-" + side.Groups[1].Value + "-";
            return ids.Any(id => id.StartsWith("chat-messages-") && !id.StartsWith(panel)) ? panel : null;
        }
        private static bool IsChatRow(string id, string panel) => id.StartsWith("chat-messages-") && (panel == null || !id.StartsWith(panel));
        /// <summary>`Messages()` over a recorded window tree (raw view in document order, as the cached search returns it).</summary>
        internal List<MessageInfo> ParseMessages(Node root)
        {
            var path = PathIn(root);
            var found = RawAll(root).Where(n => n.Type == ControlType.ListItem || n.Id == NewMessagesBar).ToList();
            var ids = found.Select(n => n.Id ?? "").ToList();
            var first = FirstUnread(ids); var panel = PanelRows(ids, path);
            return MessagesOf(found.Where(n => IsChatRow(n.Id ?? "", panel)), first);
        }
        private List<MessageInfo> MessagesOf(IEnumerable<Node> rows, string firstUnread)
        {
            var out_ = new List<MessageInfo>(); var run = new RowRun();
            foreach (var li in rows) out_.Add(RowOf(li, run));
            var unread = out_.FirstOrDefault(x => x.Id == firstUnread); if (unread != null) unread.IsFirstUnread = true;
            return out_;
        }

        /// <summary>Messages of the open conversation: ids from AutomationId, author/text/reply/attachments/reactions from the row's subtree.</summary>
        public List<MessageInfo> Messages()
        {
            if (!Ready()) return new List<MessageInfo>();
            try { var rows = MessageRows(); return MessagesOf(rows, _firstUnread); }
            catch (Exception ex) { Log?.Invoke("messages (cached): " + ex.Message); return new List<MessageInfo>(); }
        }

        /// <summary>
        /// One rendered row read like `Messages()`, by its exact AutomationId, its subtree alone (a done-check reads this, not every row: a full read
        /// costs ~100–150 ms). A grouped row's author stays empty. Null when it is not rendered.
        /// </summary>
        private MessageInfo MessageOf(string mid)
        {
            if (!Ready()) return null;
            var ch = RowsChannel(); if (ch == null) return Messages().FirstOrDefault(m => m.Id == mid);
            try
            {
                using (RowsRequest().Activate())
                {
                    var li = _win.FindFirstDescendant(_cf.ByAutomationId("chat-messages-" + ch + "-" + mid));
                    return li == null ? null : RowOf(Snap(li), new RowRun());
                }
            }
            catch (Exception ex) { Log?.Invoke("message " + mid + ": " + ex.Message); return null; }
        }

        /// <summary>The author a row without a header carries over from the run's first row.</summary>
        internal sealed class RowRun { public string Author, AuthorId, Avatar = ""; }

        /// <summary>One message row (`chat-messages-<ch>-<mid>` ListItem, its cached subtree); `run` carries the header's author to grouped rows.</summary>
        internal static MessageInfo RowOf(Node li, RowRun run)
        {
            var idp = li.Id.Split('-'); var mid = idp[idp.Length - 1]; var channel = idp[idp.Length - 2];
            var tsId = "message-timestamp-" + mid;
            var ts = li.First(x => x.Id == tsId);
            var shortTime = TextOf(ts);
            var group = li.Kids.FirstOrDefault(x => x.Type == ControlType.Group) ?? li;
            var header = ts == null ? null : group.Kids.FirstOrDefault(c => c.Type == ControlType.Text && c.First(x => x.Id == tsId) != null);
            var system = ts == null;
            if (header != null)
            {
                var u = header.First(x => x.Type == ControlType.Button); if (u != null) run.Author = MessageInfo.CleanAuthor(u.Name);
                run.Avatar = ImageUrlOf(li); run.AuthorId = ChromiumCache.UserOfAvatar(run.Avatar);
            }
            var text = new StringBuilder(); var links = new List<LinkInfo>(); var prevGroup = false; var attachments = new List<AttachmentInfo>(); string replyTo = null, replyId = null; var edited = false;
            var beforeHeader = header != null; var spine = false;
            // the poll container is no control element: the control view lifts its question and footer into the row, beside the content
            var pollBox = RawFirst(li, x => x.Has("pollContainer_")); var inPoll = new HashSet<Node>(pollBox == null ? Enumerable.Empty<Node>() : RawAll(pollBox));
            // file cards and text previews (raw-only containers too): their name, size, buttons and the preview's text lift into the row
            var files = FilesOf(li, mid, out var inFiles); inPoll.UnionWith(inFiles);
            // the text is the row's own `message-content-<mid>` (raw-only, the web's rule): never the accessories' hover buttons ("Modify Attachment",
            // "Download"), a sticker's or file's screen-reader text, an embed; nothing inside `hiddenVisually_` (screen-reader-only labels)
            // a forward: the forwarded message's content sits inside the row's own `message-accessories-<mid>` (the web's rule); the row's own is empty
            var acc = RawFirst(li, x => x.Id == "message-accessories-" + mid);
            var forward = acc == null ? null : RawFirst(acc, x => x.Id.StartsWith("message-content-"));
            var content = forward ?? RawFirst(li, x => x.Id == "message-content-" + mid);
            // around it Discord draws its chrome (the "Forwarded" label, the origin footer: a Button over the origin's icon, not an attachment), kept
            // out like the poll's; the forwarded message's own attachments sit in a `message-accessories-` of its own and stay
            // the thread box (a Button child of the accessories holding `cta_`): a thread, never an attachment
            var threadBox = acc?.Raw.FirstOrDefault(k => k.Type == ControlType.Button && k.Raw.Any(x => x.Has("cta_")));
            if (threadBox != null) inPoll.UnionWith(RawAll(threadBox).Concat(new[] { threadBox }));
            var block = forward == null ? null : acc.Raw.FirstOrDefault(k => k == forward || RawAll(k).Contains(forward));
            if (block != null)
            {
                var keep = new HashSet<Node>(RawAll(forward).Concat(RawAll(block).Where(x => x.Id.StartsWith("message-accessories-")).SelectMany(x => RawAll(x).Concat(new[] { x }))));
                inPoll.UnionWith(RawAll(block).Where(x => x != forward && !keep.Contains(x)));
            }
            var inContent = new HashSet<Node>(content == null ? Enumerable.Empty<Node>() : RawAll(content).Where(x => !x.Has("hiddenVisually_")));
            var hidden = new HashSet<Node>(content == null ? Enumerable.Empty<Node>() : RawAll(content).Where(x => x.Has("hiddenVisually_")).SelectMany(RawAll));
            inContent.ExceptWith(hidden);
            // the text, its links and Discord's formatting from the content's raw view (list items, quotes, code blocks live in containers the
            // control-view loop below never read); the loop still finds the reply, the edited mark, attachments and stickers
            List<LinkInfo> walkedLinks = null; List<FormatSpan> formats = null;
            var unsure = false;
            var walked = !system && content != null ? ContentText(content, out walkedLinks, out formats, out unsure) : null;
            // a sticker = Button `clickableSticker_` ("<localized word>, <name>, <description>"); its name from the tooltip's `tooltipEmojiName_` (both
            // screen-reader text in `stickerContainer_`), in order; its image only through IA2 (`RowMedia`), none for a Lottie sticker
            var stickerNames = RawAll(li).Where(x => x.Has("tooltipEmojiName_")).Select(x => string.Concat(RawAll(x).Where(k => k.Type == ControlType.Text && k.Raw.Count == 0).Select(k => k.Name)).Trim()).ToList();
            var stickers = new List<StickerInfo>();
            foreach (var ch in group.Kids)
            {
                var kind = ch.Type; var isGroup = kind == ControlType.Group;
                if (ReferenceEquals(ch, header)) { beforeHeader = false; prevGroup = false; continue; }
                // a system row's sentence ends at its inline time (a Group); after it: the full date, a poll result's card and "View Poll"
                if (system && isGroup) break;
                if (inPoll.Contains(ch)) continue;
                // a reply whose original was deleted has no preview Group: "Jump To Reply" (`repliedMessageClickableSpine_`), the reply icon and a
                // Text sit before the header, flattened — nothing before the header is content
                if (beforeHeader && !isGroup)
                {
                    spine |= ch.Has("repliedMessageClickableSpine_");
                    if (spine && kind == ControlType.Text && replyTo == null && ch.Name.Length > 0) replyTo = ch.Name.Length > 160 ? ch.Name.Substring(0, 160) : ch.Name;
                    continue;
                }
                var inline = kind == ControlType.Text || kind == ControlType.Hyperlink || kind == ControlType.Button && IsInlineButton(ch);
                if (inline && !inContent.Contains(ch)) { prevGroup = isGroup; continue; }
                if (kind == ControlType.Text && !prevGroup && ch.First(x => x.Id == tsId) == null)
                {
                    var found = new List<LinkInfo>(); var t = InlineText(ch, found, hidden);
                    if (!(shortTime.Length > 0 && t.EndsWith(shortTime) && t.Length < 64)) { text.Append(t); links.AddRange(found); }
                }
                else if (kind == ControlType.Hyperlink || (kind == ControlType.Button && IsInlineButton(ch))) text.Append(LinkText(ch, links));
                else if (kind == ControlType.Button && walked != null && inContent.Contains(ch)) { }   // a spoiler (role=button) or another control inside the text: text, not an attachment
                else if (kind == ControlType.Button && ch.Has("clickableSticker_")) stickers.Add(new StickerInfo { Name = stickers.Count < stickerNames.Count ? stickerNames[stickers.Count] : "" });
                else if (kind == ControlType.Button)
                {
                    // an image still loading (hidden or parked Discord) is its `clickableWrapper_` Button over a `loadingOverlay_` only: still its slot
                    var child = ch.Kids.FirstOrDefault(); var loading = child == null && ch.Has("clickableWrapper_");
                    if (child != null || loading) attachments.Add(new AttachmentInfo { Type = loading || child.Type == ControlType.Image ? "image" : "media", Name = ch.Name, Url = "" });
                }
                // "(edited)" after the content: an id-less Group > one nameless Text split into fragments (a blockquote's Texts carry names)
                else if (isGroup && ch.Id.Length == 0 && text.Length > 0 && ch.Kids.Count == 1 && ch.Kids[0].Type == ControlType.Text && ch.Kids[0].Name.Length == 0
                         && ch.Kids[0].Kids.Count > 0 && ch.Kids[0].Kids.All(k => k.Type == ControlType.Text)) edited = true;
                else if (isGroup && replyTo == null && (ch.Id.Length == 0 || ch.Id.StartsWith("message-reply-context-")) && text.Length == 0)
                {
                    var bs = ch.Kids.Where(b => b.Type == ControlType.Button).ToList();
                    // "Jump To Reply", the author (`username_`; "@x" when the reply pings), a server-tag chiplet one Group deeper, the quote (`repliedTextPreview_`)
                    var at = bs.FirstOrDefault(b => b.Has("username_")); var quote = bs.FirstOrDefault(b => b.Has("repliedTextPreview_"));
                    if (at != null && quote != null)
                    {
                        // an edited original: the quote's label ends with its "(edited)" mark (a `timestamp_` holding a `time`) and the edit's full date → cut at the mark's own words
                        var stamp = RawAll(quote).LastOrDefault(x => x.Has("timestamp_") && RawAll(x).Any(IsTime));
                        var mark = stamp == null ? "" : string.Concat(RawAll(stamp).First(IsTime).Raw.Select(x => x.Name));
                        var cut = mark.Length > 0 ? quote.Name.LastIndexOf(mark, StringComparison.Ordinal) : -1;
                        replyTo = at.Name + ": " + (cut < 0 ? quote.Name : quote.Name.Substring(0, cut).TrimEnd()); if (replyTo.Length > 160) replyTo = replyTo.Substring(0, 160);
                    }
                    // the quote holds the quoted message's own content id (raw view), as the web's `repliedMessage_` does
                    if (ch.Id.StartsWith("message-reply-context-")) replyId = RawFirst(ch, x => x.Id.StartsWith("message-content-"))?.Id.Substring("message-content-".Length);
                }
                prevGroup = isGroup;
            }
            var reactions = new List<ReactionInfo>();
            var rx = li.First(x => x.Id == "message-reactions-" + mid);
            if (rx != null)
                foreach (var pill in rx.Raw.Where(c => c.First(x => x.Type == ControlType.Image) != null && Num(c.First(x => x.Type == ControlType.Text)?.Name) > 0))
                    reactions.Add(new ReactionInfo { Emoji = pill.First(x => x.Type == ControlType.Image)?.Name ?? "", Count = Num((pill.First(x => x.Has("reactionCount_"))?.Desc().LastOrDefault(x => x.Type == ControlType.Text) ?? pill.First(x => x.Type == ControlType.Text))?.Name), Me = pill.Toggle ?? false });   // a changed count rolls ~300 ms: `reactionCount_` then holds the old number before the new (seen in the web DOM; same component)
            var urls = li.Desc().Where(x => x.Type == ControlType.Hyperlink && !inFiles.Contains(x)).Select(x => x.Value).Where(u => u.Contains("/attachments/")).GroupBy(u => MediaUrls.PathOf(u) ?? u).Select(g => g.First()).ToList();   // one file per path (the web's `fileKey`): a cdn link and its media proxy frame
            for (var i = 0; i < urls.Count; i++)
            {
                var type = MediaUrls.TypeOf(urls[i]); var url = type == "video" ? MediaUrls.VideoFile(urls[i]) : urls[i];
                if (i < attachments.Count) { attachments[i].Url = url; attachments[i].Type = type; }
                else try { attachments.Add(new AttachmentInfo { Type = type, Name = Uri.UnescapeDataString(new Uri(url).Segments.Last()), Url = url }); } catch { }
            }
            attachments.AddRange(files);
            if (walked != null) links = walkedLinks;
            NumberMentions(links);
            var m = new MessageInfo { Id = mid, ChannelId = channel, Header = header != null, Author = system ? "" : run.Author, AuthorId = system ? null : run.AuthorId, AvatarUrl = system ? "" : run.Avatar, IsSystem = system, Text = walked ?? text.ToString().Trim(), Formats = formats, Reactions = reactions, Attachments = attachments, Links = links, Poll = PollOf(li), ReplyTo = replyTo, ReplyId = replyId, Edited = edited && !system, SystemInfo = system ? SystemOf(li) : null,   // system rows (a call's duration) share the marker's shape
                                     IsOp = header?.First(x => x.Has("botTagOP_")) != null, IsForwarded = forward != null };   // Discord's "OP" tag Image in a forum thread's header
            m.Stickers.AddRange(stickers);
            if (threadBox != null) m.Thread = ThreadOf(threadBox, system ? null : mid);
            m.FormatsUnsure = unsure;
            m.InDiscordEdit = RawFirst(li, x => x.Type == ControlType.Edit) != null;   // Discord's inline editor (an Edit inside the row) replaces the content
            Extras(m, group, header);
            return m;
        }

        /// <summary>
        /// The web's rule (Scripts `textOf`) over the content's raw view: the names of Text leaves (a Text with children is its children: Chromium
        /// names a heading or an item after all its text, the screen-reader comma Discord puts after it included), links and inline buttons
        /// (`LinkText`), nothing under `hiddenVisually_`; the edited mark and a system row's time are skipped — a `timestamp_` holding a `time`
        /// (a nameless Text with children), or a last Group of that shape alone (`EditedMark`); a `timestamp_` holding words is a &lt;t:…&gt;
        /// timestamp. A spoiler Discord keeps hidden (`hidden_`; a revealed one stays `obscured`) exposes no text: a zero-length spoiler span marks its place. Formatting as spans: lists (UIA List / ListItem; a
        /// leading marker Text "1." / "•" is Chromium's list marker, not text), code blocks (`hljs`, language = its other class token), inline code
        /// (class `inline` or role code), quotes (`blockquoteContainer_` or role blockquote), spoilers (`spoilerContent_`), a `timestamp_` without
        /// `edited_` = a &lt;t:…&gt; timestamp's words; bold / italic / strike / headings only through UIA's AriaRole (strong, emphasis, deletion) and
        /// HeadingLevel — underline and subtext have neither: a container nothing decides leaves the row `unsure` (its IA2 read decides, `RowText`).
        /// Blocks start and end a line. **spike**: no formatted row was read live on this tier yet.
        /// </summary>
        internal static string ContentText(Node content, out List<LinkInfo> links, out List<FormatSpan> formats, out bool unsure)
        {
            var undecided = false; var edited = EditedMark(content);
            var sb = new StringBuilder(); var brk = false; var depth = 0; var found = new List<LinkInfo>(); var spans = new List<FormatSpan>();
            void Nl() { if (sb.Length > 0 && sb[sb.Length - 1] != '\n') sb.Append('\n'); brk = false; }
            void Add(string v) { if (string.IsNullOrEmpty(v)) return; if (brk && sb.Length > 0 && sb[sb.Length - 1] != '\n' && v[0] != '\n') sb.Append('\n'); brk = false; sb.Append(v); }
            void Span(string kind, Action body, int n = 0, int d = 0, string lang = null)
            {
                if (brk) Nl();
                var at = sb.Length; body();
                if (sb.Length > at) spans.Add(new FormatSpan { At = at, Length = sb.Length - at, Kind = kind, N = n, Depth = d, Lang = lang });
            }
            void Block(string kind, Action body, int n = 0, int d = 0, string lang = null) { Nl(); Span(kind, body, n, d, lang); brk = true; }
            // two Text leaves side by side: Discord renders one run per span, so a second leaf is an inline wrapper UIA flattened (<u> shows as
            // a bare Text): undecided, the IA2 read names it. One run of plain text stays decided.
            bool Leaf(Node x) => x.Type == ControlType.Text && x.Raw.Count == 0 && x.Class.Length == 0 && x.Level == 0 && !Decided.Contains(x.Role);   // a text run Chromium names "description"
            void Walk(Node n) { Node prev = null; foreach (var k in n.Raw) { if (prev != null && Leaf(prev) && Leaf(k)) undecided = true; One(k, false); prev = k; } }
            // one node: what it is decides its span; a named Text is its name (its children repeat it), anything else its children
            void One(Node k, bool inside)
            {
                if (k.Has("hiddenVisually_") || ReferenceEquals(k, edited)) return;
                if (k.Has("timestamp_")) { if (!RawAll(k).Any(x => x.Has("edited_") || IsTime(x))) Span("time", () => Walk(k)); return; }
                if (k.Has("spoilerContent_") && k.Has("hidden_")) { if (brk) Nl(); spans.Add(new FormatSpan { At = sb.Length, Length = 0, Kind = "spoiler" }); return; }
                if (k.Type == ControlType.Hyperlink || k.Type == ControlType.Button && IsInlineButton(k)) { Add(LinkText(k, found)); return; }
                if (!inside)
                {
                    if (HasToken(k.Class, "hljs"))
                    {
                        var lang = k.Class.Split(' ').FirstOrDefault(t => t.Length > 0 && t != "hljs" && t.IndexOf('_') < 0 && !t.StartsWith("scrollbar", StringComparison.OrdinalIgnoreCase));
                        var code = k.Name.Length > 0 && k.Raw.Count == 0 ? k.Name : string.Concat(RawAll(k).Where(x => x.Type == ControlType.Text && x.Raw.Count == 0).Select(x => x.Name));
                        Block("pre", () => Add(code.TrimEnd('\n')), lang: lang); return;
                    }
                    if (k.Type == ControlType.List) { Nl(); depth++; Walk(k); depth--; brk = true; return; }
                    if (k.Type == ControlType.ListItem)
                    {
                        var first = k.Raw.FirstOrDefault(); var mark = first != null && first.Type == ControlType.Text ? ListMark.Match(first.Name) : Match.Empty;
                        var number = mark.Success && mark.Groups[1].Success ? int.Parse(mark.Groups[1].Value) : 0;
                        var sep = Separator(k);
                        Block("li", () => { foreach (var c in k.Raw) if (!(mark.Success && ReferenceEquals(c, first)) && !ReferenceEquals(c, sep)) One(c, false); }, number, Math.Max(1, depth)); return;
                    }
                    if (k.Level > 0 && k.Level <= 3) { var sep = Separator(k); Block("h", () => { if (k.Raw.Count == 0) One(k, true); else foreach (var c in k.Raw) if (!ReferenceEquals(c, sep)) One(c, false); }, k.Level); return; }
                    if (k.Has("blockquoteContainer_") || k.Role == "blockquote") { Block("quote", () => Walk(k)); return; }
                    var kind = k.Has("spoilerContent_") ? "spoiler" : HasToken(k.Class, "inline") || k.Role == "code" ? "code"
                             : k.Role == "strong" ? "b" : k.Role == "emphasis" ? "i" : k.Role == "deletion" ? "s" : null;
                    if (kind != null) { Span(kind, () => One(k, true)); return; }
                }
                if (!inside && k.Raw.Count > 0) undecided = true;   // a span, <u>, <small>…: UIA does not say which
                if (k.Type == ControlType.Text && k.Name.Length > 0 && k.Raw.Count == 0) { Add(k.Name); return; }
                Walk(k);
            }
            Walk(content);
            var (lead, text) = RowText.Trimmed(sb.ToString(), spans);
            formats = spans.Select(x => { var a = Math.Min(text.Length, Math.Max(0, x.At - lead)); var e = Math.Min(text.Length, x.End - lead); if (e <= a && !(x.Length == 0 && x.Kind == "spoiler")) return null; x.At = a; x.Length = Math.Max(0, e - a); return x; })
                .Where(x => x != null).OrderBy(x => x.At).ThenByDescending(x => x.Length).ToList();
            if (formats.Count == 0) formats = null;
            links = found; unsure = undecided;
            return text;
        }
        /// <summary>
        /// The screen-reader separator Discord puts after a heading's or a list item's text (a visually hidden span holding ","; UIA shows the
        /// span's text alone, without its class): the block's last child, a Text leaf of punctuation only, after another child. Null when none.
        /// </summary>
        private static Node Separator(Node block)
        {
            var last = block.Raw.LastOrDefault();
            return block.Raw.Count > 1 && last.Type == ControlType.Text && last.Raw.Count == 0 && last.Name.Trim().Length > 0 && last.Name.Trim().All(char.IsPunctuation) ? last : null;
        }
        /// <summary>A `time` element in UIA: a nameless Text whose children are its words.</summary>
        private static bool IsTime(Node n) => n.Type == ControlType.Text && n.Name.Length == 0 && n.Raw.Count > 0 && n.Raw.All(k => k.Type == ControlType.Text);
        /// <summary>
        /// The edited mark when UIA shows no class on it: the content's last raw child, a Group holding one `time` (`IsTime`) alone. A message edited
        /// while shown also carries the edit's date after it, screen-reader text (`hiddenVisually_`): skipped.
        /// </summary>
        private static Node EditedMark(Node content)
        {
            var last = content.Raw.LastOrDefault(k => !k.Has("hiddenVisually_"));
            return last != null && last.Type == ControlType.Group && last.Name.Length == 0 && last.Raw.Count == 1 && IsTime(last.Raw[0]) ? last : null;
        }
        /// <summary>The ARIA roles that decide a node's formatting on their own (`ContentText`).</summary>
        private static readonly HashSet<string> Decided = new HashSet<string> { "strong", "emphasis", "deletion", "code", "heading", "blockquote" };
        private static readonly Regex ListMark = new Regex(@"^\s*(?:(\d{1,9})\.|[•◦▪·])\s*$");

        /// <summary>A system row's live fact: a poll result's winner (`victorAnswerText_`, raw-only container); the rest comes from Discord's HTTP cache.</summary>
        /// <summary>The thread box's raw children (the web's `topLine_`/`bottomLine_` wrappers are no elements here): Text (Discord's screen-reader
        /// label, a word), Text = the name, Group `cta_` > Text = the count line; no last-message line. Id = the row's (`mid`), null for a system row.</summary>
        internal static ThreadInfo ThreadOf(Node box, string mid)
        {
            var cta = box.Raw.FirstOrDefault(x => x.Has("cta_")); var at = box.Raw.IndexOf(cta);
            var name = at > 0 ? box.Raw.Take(at).LastOrDefault(x => x.Type == ControlType.Text) : null;
            return new ThreadInfo { Id = mid, Name = name?.Name ?? "", Label = cta == null ? "" : string.Concat(RawAll(cta).Where(x => x.Type == ControlType.Text).Select(x => x.Name)).Trim() };   // raw: the leaves are no control elements
        }

        private static SystemInfo SystemOf(Node li)
        {
            var w = RawFirst(li, x => x.Has("victorAnswerText_"));
            return w == null ? new SystemInfo() : new SystemInfo { Kind = SystemKind.PollResult, Winner = TextOf(w) };
        }

        private static string TextOf(Node e)
        {
            if (e == null) return "";
            var s = string.Concat(e.Desc().Where(x => x.Type == ControlType.Text).Select(x => x.Name)).Trim();
            return s.Length > 0 ? s : e.Name;
        }
        /// <summary>Message content in reading order: named Text nodes, nameless Text containers recursed, Hyperlink names (links), inline Buttons (emoji, @mentions, #channels).</summary>
        private static string InlineText(Node e, List<LinkInfo> links = null, ISet<Node> skip = null)
        {
            var sb = new StringBuilder();
            foreach (var c in e.Kids)
            {
                if (skip != null && skip.Contains(c)) continue;
                if (c.Type == ControlType.Text) sb.Append(c.Name.Length > 0 ? c.Name : InlineText(c, links, skip));
                else if (c.Type == ControlType.Hyperlink || c.Type == ControlType.Button && IsInlineButton(c)) sb.Append(LinkText(c, links));
            }
            var s = sb.ToString();
            return s.Length > 0 ? s : e.Name;
        }
        /// <summary>
        /// An inline Hyperlink or Button's text; a Hyperlink also goes into `links`: its name (what it shows) and Value (the href; attachment links are
        /// attachments). A discord.com/channels link is Discord's chip (`channelMention`, no href): its text by `MentionText`, numbered by `NumberMentions`.
        /// </summary>
        private static string LinkText(Node c, List<LinkInfo> links)
        {
            if (c.Type != ControlType.Hyperlink) return c.Name;
            if (c.Has("channelMention")) { var t = MentionText(c); if (t.Length > 0) links?.Add(new LinkInfo { Text = t, Mention = 0 }); return t; }
            if (links != null && !string.IsNullOrEmpty(c.Value) && c.Name.Length > 0 && !c.Value.Contains("/attachments/")) links.Add(new LinkInfo { Text = c.Name, Url = c.Value });
            return c.Name;
        }
        private static void NumberMentions(List<LinkInfo> links) { var k = 0; foreach (var l in links) if (l.Mention != null) l.Mention = k++; }
        /// <summary>
        /// The web's rule (Scripts `mentionText`): segments, each opened by an icon (`imageIcon_` = the server's; an Image = a channel's or a message's,
        /// named in words, never read) → "Server › #channel › 💬" (a message segment has no name). U+2060 sits beside each icon.
        /// </summary>
        private static string MentionText(Node chip)
        {
            var seg = new List<(bool srv, StringBuilder n)>();
            void Walk(Node n)
            {
                foreach (var k in n.Raw)
                {
                    if (k.Has("icon_")) { seg.Add((k.Has("imageIcon_"), new StringBuilder())); continue; }
                    if (k.Type == ControlType.Text && k.Name.Length > 0)
                    {
                        var v = k.Name.Replace("⁠", "").Replace("﻿", ""); if (v.Length == 0) continue;
                        if (seg.Count == 0) seg.Add((true, new StringBuilder()));
                        seg[seg.Count - 1].n.Append(v); continue;
                    }
                    Walk(k);
                }
            }
            Walk(chip);
            return string.Join(" › ", seg.Select(x => { var n = x.n.ToString().Trim(); return x.srv ? n : n.Length > 0 ? "#" + n : "\U0001F4AC"; }).Where(x => x.Length > 0));
        }

        /// <summary>
        /// The web's rule (Scripts `pollOf`) over UIA's raw view (`pollContainer_` is no control element): `question_` Text, `answer_` CheckBox (several
        /// may be chosen; Toggle = ticked) / RadioButton (one; SelectionItem = ticked, no Toggle), its `label_` Texts; the results view turns them into ListItems with a count Button and
        /// the percent after it, your vote's with `votedStyles_`.
        /// The footer is flattened into the container: the first `textButton_` = the total, the Group after it = the time text ("∙" dropped).
        /// Ended = the results view without any `button_` (the web's rule).
        /// </summary>
        private static PollInfo PollOf(Node li)
        {
            var p = RawFirst(li, x => x.Has("pollContainer_")); if (p == null) return null;
            var poll = new PollInfo { Question = RawFirst(p, x => x.Has("question_"))?.Name ?? "" };
            var answers = RawAll(p).Where(x => x.Has("answer_")).ToList();
            foreach (var a in answers)
            {
                var label = RawFirst(a, x => x.Has("label_"));
                // results view: the count Button (`textButton_`; UIA drops the `votesData_` wrapper) and the percent node right after it
                var count = RawFirst(a, x => x.Type == ControlType.Button && x.Has("textButton_"));
                var holder = count == null ? null : (a.Raw.Contains(count) ? a : RawFirst(a, x => x.Raw.Contains(count)));
                var after = holder == null ? null : holder.Raw.SkipWhile(x => !ReferenceEquals(x, count)).Skip(1).FirstOrDefault();
                poll.Answers.Add(new PollAnswer
                {
                    Index = poll.Answers.Count + 1, Text = label == null ? a.Name : string.Concat(RawAll(label).Where(x => x.Type == ControlType.Text).Select(x => x.Name)),
                    Selected = a.Toggle ?? a.Picked ?? false, Mine = a.Has("votedStyles_"),
                    Votes = count == null ? null : Digits(count.Name),
                    Percent = after == null ? null : Digits(after.Name.Length > 0 ? after.Name : string.Concat(RawAll(after).Where(x => x.Type == ControlType.Text).Select(x => x.Name))),
                });
            }
            poll.Multi = answers.Count == 0 ? (bool?)null : answers[0].Type == ControlType.CheckBox ? true : answers[0].Type == ControlType.RadioButton ? false : (bool?)null;
            poll.Results = poll.Answers.Any(x => x.Votes != null); poll.Voted = poll.Answers.Any(x => x.Mine);
            var inAnswers = new HashSet<Node>(answers.SelectMany(RawAll));
            poll.Closed = poll.Results && !RawAll(p).Any(x => x.Type == ControlType.Button && x.Has("button_") && !inAnswers.Contains(x));   // ended: no Vote / Go back to vote / Remove Vote
            var kids = p.Raw; var total = kids.FindIndex(x => x.Type == ControlType.Button && x.Has("textButton_"));
            if (total >= 0)
            {
                poll.TotalVotes = Digits(kids[total].Name);
                if (total + 1 < kids.Count && kids[total + 1].Type == ControlType.Group)
                    poll.Footer = string.Join(" ", RawAll(kids[total + 1]).Where(x => x.Type == ControlType.Text).Select(x => x.Name.Trim()).Where(t => t.Length > 0 && t != "∙" && t != "·" && t != "•"));
            }
            return poll;
        }

        /// <summary>
        /// A row's non-image files, in Discord's order, the web's rule (Scripts `attachmentsOf`) over the raw view: a file card (`fileWrapper_`: the
        /// `fileNameLink_` Hyperlink = name + cdn href, the size Text after its `filenameLinkWrapper_`) or a text preview (`textContainer_` > the
        /// `codeView_` Text's Texts = the rendered text; its `footer_`: `fileName_`, the size after it; no download link in Discord Desktop → the URL
        /// comes from Discord's HTTP cache or the web). `inside` = every node of them (kept out of the text, the links and the image slots).
        /// </summary>
        private static List<AttachmentInfo> FilesOf(Node li, string mid, out HashSet<Node> inside)
        {
            var list = new List<AttachmentInfo>(); inside = new HashSet<Node>();
            var acc = RawFirst(li, x => x.Id == "message-accessories-" + mid); if (acc == null) return list;
            foreach (var item in RawAll(acc).Where(x => x.Has("mosaicItem_")).ToList())
            {
                var card = RawFirst(item, x => x.Has("fileWrapper_")); var text = RawFirst(item, x => x.Has("textContainer_"));
                // audio: a voice message = `playbackRateContainer_` + `duration_` (its "0:03"; no URL in UIA or IA2: the cache or the web fills it);
                // an audio file = `wrapperAudio_` > `metadataDownload_` Hyperlink (name + cdn href), `metadataSize_`
                var voice = RawFirst(item, x => x.Has("playbackRateContainer_")); var player = RawFirst(item, x => x.Has("wrapperAudio_"));
                if (card == null && text == null && voice == null && player == null) continue;
                foreach (var n in RawAll(item)) inside.Add(n);
                if (voice != null)
                {
                    var shown = RawFirst(item, x => x.Has("duration_"));
                    list.Add(new AttachmentInfo { Type = "audio", Voice = true, Url = "", Name = "", DurationSecs = Waveforms.Seconds(shown == null ? null : TextOf(shown)) });
                }
                else if (player != null)
                {
                    var link = RawFirst(player, x => x.Type == ControlType.Hyperlink && x.Has("metadataDownload_")); var size = RawFirst(player, x => x.Has("metadataSize_"));
                    var times = RawAll(player).Where(x => x.Has("durationTimeDisplay_")).Select(TextOf).ToList();
                    list.Add(new AttachmentInfo { Type = "audio", Url = link?.Value ?? "", Name = link == null ? "" : TextOf(link), Size = size == null ? null : TextOf(size), DurationSecs = Waveforms.Seconds(times.LastOrDefault()) });
                }
                else if (card != null)
                {
                    var link = RawFirst(card, x => x.Type == ControlType.Hyperlink && x.Has("fileNameLink_")); if (link == null) continue;
                    Func<Node, bool> wraps = x => x.Raw.Any(k => k.Has("filenameLinkWrapper_"));
                    var wrap = wraps(card) ? card : RawFirst(card, wraps);
                    var size = wrap?.Raw.SkipWhile(k => !k.Has("filenameLinkWrapper_")).Skip(1).Where(k => !k.Has("hoverButtonGroup_")).Select(TextOf).FirstOrDefault(t => t.Length > 0);
                    list.Add(new AttachmentInfo { Type = "file", Url = link.Value ?? "", Name = TextOf(link), Size = string.IsNullOrEmpty(size) ? null : size });
                }
                else
                {
                    var code = RawFirst(text, x => x.Has("codeView_")); var foot = RawFirst(item, x => x.Has("footer_"));
                    var name = foot == null ? null : RawFirst(foot, x => x.Has("fileName_"));
                    // the size: the first Text-holding node after the name's `nameContainer_` (web) or after `fileName_` (Desktop flattens the container)
                    Func<Node, bool> holds = x => x.Raw.Any(k => k.Has("nameContainer_") || k.Has("fileName_"));
                    var holder = foot == null ? null : holds(foot) ? foot : RawFirst(foot, holds);
                    var size = holder == null ? "" : holder.Raw.SkipWhile(k => !(k.Has("nameContainer_") || k.Has("fileName_"))).Skip(1).Where(k => !k.Has("hiddenVisually_")).Select(TextOf).FirstOrDefault(t => t.Length > 0) ?? "";
                    var preview = code == null ? "" : code.Name.Length > 0 ? code.Name : string.Concat(RawAll(code).Where(x => x.Type == ControlType.Text).Select(x => x.Name));
                    list.Add(new AttachmentInfo { Type = "file", Url = "", Name = name == null ? "" : TextOf(name), Size = size.Length == 0 ? null : size, Preview = preview.Length == 0 ? null : preview });
                }
            }
            return list;
        }

        /// <summary>
        /// Emoji (a Button whose only child is an Image named with symbols, or ":custom:"), @mentions and #channel mentions. An attachment is
        /// also a Button over an Image, but that Image is named with a word ("Image"); reactions carry counts and live under message-reactions-.
        /// </summary>
        private static bool IsInlineButton(Node b)
        {
            if (HasToken(b.Class, "mention")) return true;   // a user / channel / role mention: "@ann2", digits allowed
            if (b.Has("emojiContainer_")) return true;       // an emoji, its name ":IMG_9446:" (digits allowed) or its character
            var n = b.Name; if (n.Length == 0 || n.Any(char.IsDigit)) return false;
            if (n[0] == '@' || n[0] == '#' || (n[0] == ':' && n.EndsWith(":"))) return true;
            if (b.Kids.Count != 1 || b.Kids[0].Type != ControlType.Image) return false;
            var img = b.Kids[0].Name; return img.Length > 0 && (img[0] == ':' || !img.Any(char.IsLetterOrDigit));
        }
        private static string ImageUrlOf(Node scope)
        {
            var img = scope?.First(x => x.Type == ControlType.Image);
            var v = img?.Value ?? ""; if (v.Length == 0) v = img?.Help ?? "";
            return Bigger(v);
        }
    }
}
