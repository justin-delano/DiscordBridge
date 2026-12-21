using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FlaUI.Core.Definitions;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>The voice panel's connected read across the class variants users' apps show.</summary>
    public class DesktopVoicePanelTests
    {
        private static string Base => AppDomain.CurrentDomain.BaseDirectory;
        private static DesktopDiscord.Node Tree(string fixture) => DesktopDiscord.LoadTree(File.ReadAllText(Path.Combine(Base, "fixtures", "desktop", fixture + ".json")), out _);
        private static System.Collections.Generic.IEnumerable<DesktopDiscord.Node> All(DesktopDiscord.Node n) { yield return n; foreach (var k in n.Raw) foreach (var d in All(k)) yield return d; }

        [Fact]
        public void Connected_without_the_bare_status_token_and_with_a_quest_bar()
        {
            var expected = new DesktopDiscord().ParseVoice(Tree("dm-call"));
            var root = Tree("dm-call");   // a fresh tree: Node caches its control view on first read
            Assert.True(expected.Connected);

            // a user's app 1.0.9267: only rtcConnectionStatusConnected__ / rtcConnectionStatusLabel__, a quest `wrapper_` first in `panels_`
            var bare = 0;
            foreach (var n in All(root))
            {
                var kept = n.Class.Split(' ').Where(t => !Regex.IsMatch(t, @"^rtcConnectionStatus__")).ToArray();
                if (kept.Length != n.Class.Split(' ').Length) { bare++; n.Class = string.Join(" ", kept); }
            }
            Assert.True(bare > 0);
            var panel = All(root).First(n => n.Has("panels_"));
            panel.Raw.Insert(0, new DesktopDiscord.Node { Type = ControlType.Group, Class = "wrapper__0d616 wrapperVisible__0d616" });

            var v = new DesktopDiscord().ParseVoice(root);
            Assert.True(v.Connected);
            Assert.Equal(expected.ChannelPath, v.ChannelPath);
            Assert.Equal(expected.Participants.Count, v.Participants.Count);
        }
    }
}
