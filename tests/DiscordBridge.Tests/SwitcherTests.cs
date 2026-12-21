using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>The quick switcher's row pick (`Switcher.Pick`) over labels as Discord renders them (both tiers).</summary>
    public class SwitcherTests
    {
        private static readonly string[] Announcements =
        {
            "announcements, Announcement Channel, Playnite", "announcements, Announcement Channel, Hollow Knight",
            "announcements, Text Channel, Cast Party", "server-announcements, Text Channel, Hollow Knight", "📣-announcements, Announcement Channel, Lunch Money",
        };

        [Fact]
        public void A_channel_is_its_name_in_its_server()
        {
            Assert.Equal(1, Switcher.Pick(Announcements, null, new SwitchTarget { Name = "announcements", Last = "Hollow Knight" }));
            Assert.Equal(-1, Switcher.Pick(Announcements, null, new SwitchTarget { Name = "announcements", Last = "Steam Hunters" }));
            Assert.Equal(-1, Switcher.Pick(Announcements, null, new SwitchTarget { Name = "announce", Last = "Playnite" }));   // fuzzy hits never count
        }

        [Fact]
        public void Two_same_named_rows_pick_neither()
        {
            var rows = new[] { "general, Voice Channel, ApexLol", "general, Text Channel, ApexLol" };
            Assert.Equal(-1, Switcher.Pick(rows, null, new SwitchTarget { Name = "general", Last = "ApexLol" }));
        }

        [Fact]
        public void A_server_name_with_commas_still_matches_whole()
        {
            var rows = new[] { "General, Voice Channel, All's Fair, In Love", "General, Voice Channel, In Love" };
            Assert.Equal(0, Switcher.Pick(rows, null, new SwitchTarget { Name = "General", Last = "All's Fair, In Love" }));
            Assert.Equal(1, Switcher.Pick(rows, null, new SwitchTarget { Name = "General", Last = "In Love" }));
        }

        [Fact]
        public void A_person_is_the_username_and_the_avatar_id_when_both_are_known()
        {
            var rows = new[] { "jdd2, User, jdd2_42011", "Sam, User, samk42", "jdd, User, jdd056" };
            Assert.Equal(2, Switcher.Pick(rows, null, new SwitchTarget { Last = "jdd056" }));
            Assert.Equal(2, Switcher.Pick(rows, new[] { null, null, "150412296185839618" }, new SwitchTarget { Last = "jdd056", UserId = "150412296185839618" }));
            Assert.Equal(-1, Switcher.Pick(rows, new[] { null, null, "1" }, new SwitchTarget { Last = "jdd056", UserId = "150412296185839618" }));
        }

        [Fact]
        public void A_two_part_person_row_counts_only_with_the_same_avatar_id()
        {
            var rows = new[] { "hydeny666, User" };
            Assert.Equal(0, Switcher.Pick(rows, new[] { "42" }, new SwitchTarget { Last = "hydeny666", UserId = "42" }));
            Assert.Equal(-1, Switcher.Pick(rows, new[] { "43" }, new SwitchTarget { Last = "hydeny666", UserId = "42" }));
            Assert.Equal(-1, Switcher.Pick(rows, null, new SwitchTarget { Last = "hydeny666", UserId = "42" }));
            Assert.Equal(-1, Switcher.Pick(rows, new[] { "42" }, new SwitchTarget { Last = "hydeny666" }));             // no id known: no guess
        }

        [Fact]
        public void A_group_is_its_name_and_unread_counts_are_ignored()
        {
            var rows = new[] { "DiscordBridge, Group Message , 8 unread messages", "jdd2, User, jdd2_42011" };
            Assert.Equal(0, Switcher.Pick(rows, null, new SwitchTarget { Name = "DiscordBridge" }));
            // a default group name starting with a person's display name: the person's row does not start with the whole name
            Assert.Equal(1, Switcher.Pick(new[] { "jdd2, User, jdd2_42011", "jdd2, Robin, Group Message" }, null, new SwitchTarget { Name = "jdd2, Robin" }));
            // a person whose display name is the group's name: two rows → neither
            Assert.Equal(-1, Switcher.Pick(new[] { "Lobby, User, lobby_1", "Lobby, Group Message" }, null, new SwitchTarget { Name = "Lobby" }));
        }
    }
}
