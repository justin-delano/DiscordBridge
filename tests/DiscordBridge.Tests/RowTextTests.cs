using System.Collections.Generic;
using System.Linq;
using FlaUI.Core.Definitions;
using Xunit;
using Node = DiscordBridge.DesktopDiscord.Node;

namespace DiscordBridge.Tests
{
    /// <summary>
    /// Discord Desktop's formatting where UIA cannot tell (underline, subtext, a span without a role): the row's IA2 tags decide, laid onto the UIA
    /// text (**spike**: the IA2 shapes follow the DOM the web fixtures show; no formatted row was read live through IA2).
    /// </summary>
    public class RowTextTests
    {
        private static IaNode E(string tag, string cls = "", params IaNode[] kids) => new IaNode { Role = Ia2.RoleUnread, At = new Dictionary<string, string> { ["tag"] = tag, ["class"] = cls }, Kids = kids.ToList() };
        private static IaNode T(string text) => new IaNode { Role = Ia2.RoleText, Name = text };
        private static IaNode Content(string mid, params IaNode[] kids) { var c = E("div", "markup__75297 messageContent_c19a55", kids); c.At["id"] = "message-content-" + mid; return c; }

        private static IaNode Sample(string mid) => E("li", "messageListItem__5126c", E("div", "message__5126c", Content(mid,
            E("h2", "", E("span", "", E("strong", "", T("Rules")))), E("span", "hiddenVisually_b18fe2", T(",")),
            E("span", "", T("be ")), E("u", "", E("span", "", T("kind"))), E("span", "", T(" always\n")),
            E("small", "", E("span", "", T("fine print"))),
            E("ol", "", E("li", "", E("span", "", T("one"))), E("li", "", E("span", "", T("two")))))));

        [Fact]
        public void Ia2_tags_give_every_style()
        {
            var (text, f) = RowText.Of(Sample("7").Kids[0].Kids[0]);
            Assert.Equal("Rulesbe kind always\nfine printonetwo", text);   // IA2 text has no block breaks: the UIA text keeps its own
            string Of(string k) => string.Join("|", f.Where(s => s.Kind == k).Select(s => text.Substring(s.At, s.Length) + (s.N != 0 ? "#" + s.N : "")));
            Assert.Equal("Rules#2", Of("h")); Assert.Equal("Rules", Of("b")); Assert.Equal("kind", Of("u")); Assert.Equal("fine print", Of("sub")); Assert.Equal("one#1|two#2", Of("li"));
        }

        [Fact]
        public void Spans_land_on_the_uia_text_and_blocks_get_their_lines()
        {
            var media = RowMedia.Of(Sample("8"), "8");
            // what the UIA walk read: the heading's line (HeadingLevel) and the list's, but <u> and <small> undecided and run into their neighbors
            var m = new MessageInfo { Id = "8", Text = "Rules\nbe kind always\nfine print\none\ntwo", FormatsUnsure = true,
                                      Formats = new List<FormatSpan> { new FormatSpan { At = 0, Length = 5, Kind = "h", N = 2 } } };
            media.ApplyTo(m);
            Assert.Equal("Rules\nbe kind always\nfine print\none\ntwo", m.Text);
            Assert.Contains(m.Formats, s => s.Kind == "u" && m.Text.Substring(s.At, s.Length) == "kind");
            Assert.Contains(m.Formats, s => s.Kind == "sub" && m.Text.Substring(s.At, s.Length) == "fine print");
            Assert.Equal(new[] { "one", "two" }, m.Formats.Where(s => s.Kind == "li").Select(s => m.Text.Substring(s.At, s.Length)));

            var runOn = new MessageInfo { Id = "8", Text = "Rules\nbe kind alwaysfine printonetwo", FormatsUnsure = true };
            media.ApplyTo(runOn);
            Assert.Equal("Rules\nbe kind always\nfine print\none\ntwo", runOn.Text);   // a block UIA ran in gets its line breaks

            var other = new MessageInfo { Id = "8", Text = "something else", FormatsUnsure = true };
            media.ApplyTo(other); Assert.Null(other.Formats);   // a different text takes nothing
            var sure = new MessageInfo { Id = "8", Text = "Rules\nbe kind always\nfine print\none\ntwo" };
            media.ApplyTo(sure); Assert.Null(sure.Formats);   // UIA decided: IA2 is not asked
        }

        [Fact]
        public void A_uia_container_nothing_decides_leaves_the_row_unsure()
        {
            Node N(ControlType type, string name = "", string cls = "", string id = "", params Node[] kids) => new Node { Type = type, Name = name, Class = cls, Id = id, Control = type != ControlType.Group || name.Length > 0, Raw = kids.ToList() };
            Node Row(string mid, params Node[] content) => N(ControlType.ListItem, "", "", "chat-messages-1-" + mid, N(ControlType.Group, "", "message__5126c", "", N(ControlType.Text, "", "", "message-timestamp-" + mid, N(ControlType.Text, "2:07 PM")), N(ControlType.Group, "", "markup__75297", "message-content-" + mid, content)));
            Assert.False(DesktopDiscord.RowOf(Row("9", N(ControlType.Text, "plain")), new DesktopDiscord.RowRun()).FormatsUnsure);
            Assert.True(DesktopDiscord.RowOf(Row("10", N(ControlType.Text, "", "", "", N(ControlType.Text, "kind"))), new DesktopDiscord.RowRun()).FormatsUnsure);
            var strong = N(ControlType.Text, "", "", "", N(ControlType.Text, "loud")); strong.Role = "strong";
            Assert.False(DesktopDiscord.RowOf(Row("11", strong), new DesktopDiscord.RowRun()).FormatsUnsure);
        }
    }
}
