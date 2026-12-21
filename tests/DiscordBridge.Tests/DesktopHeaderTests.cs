using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>The chat header's icon buttons and the call bar by order next to patterned neighbors, over the recorded trees (no word).</summary>
    public class DesktopHeaderTests
    {
        private static string Base => AppDomain.CurrentDomain.BaseDirectory;
        private static DesktopDiscord.Node Tree(string fixture) => DesktopDiscord.LoadTree(File.ReadAllText(Path.Combine(Base, "fixtures", "desktop", fixture + ".json")), out _);
        private static List<DesktopDiscord.HeaderBtn> Header(string fixture) => DesktopDiscord.HeaderButtonsIn(Tree(fixture));

        [Theory]
        [InlineData("dm", "Pinned Messages", "Add to DM", "Start Voice Call", null)]
        [InlineData("dm-pins", "Pinned Messages", "Add to DM", "Start Voice Call", null)]
        [InlineData("dm-call", "Pinned Messages", "Add to DM", null, null)]                                      // in a call: the call buttons are gone
        [InlineData("group-dm", "Pinned Messages", "Invite to Group DM", "Start Voice Call", "Hide Member List")]
        public void A_dm_header_names_its_buttons_by_order(string fixture, string pins, string add, string call, string members)
        {
            var h = Header(fixture); Assert.NotEmpty(h);
            Assert.Equal(pins, DesktopDiscord.PinsOf(h, dm: true)?.Name);
            Assert.Equal(add, DesktopDiscord.AddToDmOf(h, dm: true)?.Name);
            Assert.Equal(call, DesktopDiscord.StartCallOf(h, dm: true)?.Name);
            Assert.Equal(members, DesktopDiscord.MemberListOf(h, show: false, dm: true)?.Name);
        }

        [Theory]
        [InlineData("server-text", "Pinned Messages")]
        [InlineData("server-threads", "Pinned Messages")]
        [InlineData("voice-channel", "Pinned Messages")]   // a narrow window: More (ExpandCollapse) after the member list toggle is not Pinned
        [InlineData("forum-post", "Pinned Messages")]
        [InlineData("forum", null)]                        // a forum view has no pins: Notification Settings alone is not taken for them
        public void A_server_header_names_its_buttons_by_order(string fixture, string pins)
        {
            var h = Header(fixture); Assert.NotEmpty(h);
            Assert.Equal(pins, DesktopDiscord.PinsOf(h, dm: false)?.Name);
            Assert.Equal("Hide Member List", DesktopDiscord.MemberListOf(h, show: false, dm: false)?.Name);
            Assert.Null(DesktopDiscord.AddToDmOf(h, dm: false));
            Assert.Null(DesktopDiscord.StartCallOf(h, dm: false));
        }

        private static DesktopDiscord.HeaderBtn B(string name, bool expand = false, string cls = "clickable_ iconWrapper_") => new DesktopDiscord.HeaderBtn { Name = name, Expand = expand, Class = cls };

        [Fact]
        public void A_hidden_member_list_is_the_last_plain_button_after_pins_but_never_a_dms_add_button()
        {
            var server = new List<DesktopDiscord.HeaderBtn> { B("Threads", true, "clickable_ iconWrapper_ icon_"), B("Notification Settings", true), B("Pinned Messages", true), B("Show Member List") };
            Assert.Equal("Show Member List", DesktopDiscord.MemberListOf(server, show: true, dm: false)?.Name);
            var dm = new List<DesktopDiscord.HeaderBtn> { B("Start Voice Call"), B("Start Video Call"), B("Pinned Messages", true), B("Add to DM") };
            Assert.Null(DesktopDiscord.MemberListOf(dm, show: true, dm: true));
            var group = new List<DesktopDiscord.HeaderBtn> { B("Start Voice Call"), B("Start Video Call"), B("Pinned Messages", true), B("Invite to Group DM"), B("Show Member List") };
            Assert.Equal("Show Member List", DesktopDiscord.MemberListOf(group, show: true, dm: true)?.Name);
            Assert.Equal("Invite to Group DM", DesktopDiscord.AddToDmOf(group, dm: true)?.Name);
            var narrow = new List<DesktopDiscord.HeaderBtn> { B("Notification Settings", true), B("Pinned Messages", true), B("More", true) };
            Assert.Null(DesktopDiscord.PinsOf(narrow, dm: false));   // nothing plain follows: the word path decides
        }

        [Theory]
        [InlineData("dm-call")]
        [InlineData("voice-channel")]
        [InlineData("share-picker")]
        public void The_call_bar_names_disconnect_and_share_by_order(string fixture)
        {
            var bar = DesktopDiscord.CallBarIn(Tree(fixture)); Assert.NotEmpty(bar);
            Assert.Equal("Disconnect", DesktopDiscord.DisconnectOf(bar)?.Name);
            var share = DesktopDiscord.ShareOf(bar); Assert.NotNull(share);
            Assert.True(share.Toggle); Assert.Contains("lookFilled_", share.Class); Assert.DoesNotContain("fullWidth_", share.Class);
        }

        [Theory]
        [InlineData("dm-call-stream", true)]
        [InlineData("voice-stream", true)]
        [InlineData("voice-live", true)]
        [InlineData("voice-channel", false)]
        public void Stop_streaming_is_the_activity_panels_button_only_while_the_share_toggle_is_on(string fixture, bool streaming)
        {
            var tree = Tree(fixture); Assert.Equal(streaming, DesktopDiscord.SharingOf(DesktopDiscord.CallBarIn(tree)) == true);
            Assert.Equal(streaming, DesktopDiscord.StopShareIn(tree) != null);
        }

        [Theory]
        [InlineData("dm-call")]
        [InlineData("voice-channel")]
        [InlineData("voice-pip")]
        [InlineData("soundboard-effect")]
        public void Sharing_reads_off_not_unknown_when_the_share_toggle_answers_nothing(string fixture)
        {
            var bar = DesktopDiscord.CallBarIn(Tree(fixture));
            foreach (var b in bar) { b.Toggle = false; b.On = null; }   // the live Toggle pattern silent (app 1.0.9268)
            Assert.NotNull(DesktopDiscord.ShareOf(bar)); Assert.False(DesktopDiscord.SharingOf(bar));
        }

        [Theory]
        [InlineData("dm-call-stream")]
        [InlineData("voice-stream")]
        [InlineData("voice-live")]
        public void Sharing_reads_on_by_class_when_the_share_toggle_answers_nothing(string fixture)
        {
            var bar = DesktopDiscord.CallBarIn(Tree(fixture));
            foreach (var b in bar) { b.Toggle = false; b.On = null; }
            Assert.True(DesktopDiscord.SharingOf(bar));
        }

        [Theory]
        [InlineData("dm-call-stream", true)]     // a DM call: the chat sits under the videos
        [InlineData("voice-live", false)]        // a server room: `leftTrayIcon_` without `arrow_` is another button, `wrapper_ noChat_`
        [InlineData("soundboard-effect", false)]
        [InlineData("voice-stream", false)]      // picture-in-picture: no call view
        [InlineData("dm-call", false)]           // no video: no tray
        public void The_call_chat_toggle_exists_only_over_a_dm_calls_chat(string fixture, bool has)
        {
            Assert.Equal(has, DesktopDiscord.CallChatToggleIn(Tree(fixture)) != null);
        }

        [Theory]
        [InlineData("dm")]
        [InlineData("server-text")]
        public void Out_of_a_call_the_bar_offers_neither(string fixture)
        {
            var bar = DesktopDiscord.CallBarIn(Tree(fixture));
            Assert.Null(DesktopDiscord.DisconnectOf(bar)); Assert.Null(DesktopDiscord.ShareOf(bar));
        }
    }
}
