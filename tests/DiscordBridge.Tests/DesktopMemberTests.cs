using System.Linq;
using FlaUI.Core.Definitions;
using Xunit;
using Node = DiscordBridge.DesktopDiscord.Node;

namespace DiscordBridge.Tests
{
    /// <summary>Member rows' lines under the name as Discord Desktop 1.0.9266's raw view showed them (Playnite #general): flat, no `subText_` wrapper.</summary>
    public class DesktopMemberTests
    {
        private static Node N(ControlType type, string name = "", string cls = "", params Node[] kids) =>
            new Node { Type = type, Name = name, Class = cls, Control = type != ControlType.Group || name.Length > 0, Raw = kids.ToList() };
        private static Node G(string cls, params Node[] kids) => N(ControlType.Group, "", cls, kids);
        private static Node T(string text) => N(ControlType.Text, text);
        private static Node Row(params Node[] after) =>
            N(ControlType.ListItem, "", "member__5d473 member_c8ffbb", G("memberInner__5d473 layout__91a9d",
                new[] { N(ControlType.Image, "someone, Online", "wrapper__44b0c"), T("Someone"), T("Server Tag: RA") }.Concat(after).ToArray()));
        private static Node Activity(string phrase, params Node[] shown) =>
            new Node { Type = ControlType.Group, Raw = { N(ControlType.Group, phrase, "container_c9d15c textWithIconContainer_c9d15c textXs_c9d15c", shown) } };
        private static Node Tip(string text) => G("hiddenVisually_b18fe2", G("body-sm/normal_cf4812", T(text)));
        private static Node Custom(params Node[] kids) => G("customStatusContent_c9d15c overflow_b0dfc2", kids);

        [Fact]
        public void Custom_status_reads_text_and_standard_emoji()
        {
            var (activity, label, custom, _) = DesktopDiscord.MemberLineOf(Row(Custom(N(ControlType.Image, ":headphones:", "emoji emoji_c9d15c"), T(" listening"))));
            Assert.Null(activity); Assert.Null(label); Assert.Equal("\U0001F3A7 listening", custom);
        }

        [Fact]
        public void Activity_reads_the_shown_name_and_discords_phrase_once()
        {
            var row = Row(Activity("Playing tModLoader", G("body-xs/medium_cf4812 truncated_c9d15c", T("tModLoader"))), Tip("tModLoader"));
            var (activity, label, custom, skip) = DesktopDiscord.MemberLineOf(row);
            Assert.Equal("tModLoader", activity); Assert.Equal("Playing tModLoader", label); Assert.Null(custom);
            Assert.Equal("Someone", row.Desc().First(x => x.Type == ControlType.Text && !skip.Contains(x)).Name);
        }

        [Fact]
        public void Activity_without_its_text_takes_the_tooltip_copy_and_keeps_the_custom_status()
        {
            var row = Row(Activity("Playing Idle Champions"), Tip("Idle Champions"), Custom(T("poop")));
            var (activity, label, custom, _) = DesktopDiscord.MemberLineOf(row);
            Assert.Equal("Idle Champions", activity); Assert.Equal("Playing Idle Champions", label); Assert.Equal("poop", custom);
        }

        [Fact]
        public void A_row_without_lines_reads_none()
        {
            var (activity, label, custom, _) = DesktopDiscord.MemberLineOf(Row());
            Assert.Null(activity); Assert.Null(label); Assert.Null(custom);
        }
    }
}
