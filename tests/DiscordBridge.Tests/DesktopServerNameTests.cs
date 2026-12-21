using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FlaUI.Core.Definitions;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>A server row's name in the app's column: its own description Text, never a server badge's tooltip (user report: "Community Server").</summary>
    public class DesktopServerNameTests
    {
        private static string Base => AppDomain.CurrentDomain.BaseDirectory;
        private static IEnumerable<DesktopDiscord.Node> All(DesktopDiscord.Node n) { yield return n; foreach (var k in n.Raw) foreach (var d in All(k)) yield return d; }
        private static DesktopDiscord.Node N(ControlType t, string cls = "", string name = "", params DesktopDiscord.Node[] kids)
        {
            var n = new DesktopDiscord.Node { Type = t, Class = cls, Name = name };
            n.Raw.AddRange(kids); return n;
        }

        [Fact]
        public void A_server_badges_tooltip_never_names_the_server()
        {
            var root = DesktopDiscord.LoadTree(File.ReadAllText(Path.Combine(Base, "fixtures", "desktop", "server-channel-mention.json")), out _);
            var d = new DesktopDiscord();
            var before = ((List<ServerInfo>)d.Replay("servers", root)).Where(s => !s.IsFolder).Select(s => s.Name).ToList();
            Assert.True(before.Count >= 3);
            // the user's shape (diagnostics 2026-11-06): Image badge, a nested description = the badge's tooltip, then the name
            var described = All(root).Where(n => n.Has("listItem__")).Select(li => li.Raw.FirstOrDefault(k => k.Has("hiddenVisually_")))
                .Where(h => h != null && h.Raw.Count == 1 && h.Raw[0].Type == ControlType.Text).Take(3).ToList();
            Assert.Equal(3, described.Count);
            foreach (var h in described)
                h.Raw.InsertRange(0, new[]
                {
                    N(ControlType.Image, "", "Community Server"),
                    N(ControlType.Group, "hiddenVisually_b18fe2", "",
                        N(ControlType.Group, "body-xs/semibold_cf4812", "", N(ControlType.Text, "", "Community Server")),
                        N(ControlType.Group, "body-xs/medium_cf4812", "", N(ControlType.Text, "", "A place for people to come together"))),
                });
            var after = ((List<ServerInfo>)d.Replay("servers", root)).Where(s => !s.IsFolder).Select(s => s.Name).ToList();
            Assert.Equal(before, after);
            Assert.DoesNotContain("Community Server", after);
        }
    }
}
