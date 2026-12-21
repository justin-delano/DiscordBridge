using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using FlaUI.Core.Definitions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DiscordBridge
{
    /// <summary>
    /// The readers over a recorded window tree: each finds its subtree the way the live read does (same ids, classes, nesting), then runs the
    /// same parse step. Regression runs compare a live read with the replay of the tree captured at that moment; tests replay committed fixtures.
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        /// <summary>Reader ids, the regression manifest's `reads` for the desktop tier.</summary>
        internal static readonly string[] Readers =
        {
            "dms", "channels", "messages", "servers", "serverbadges", "dmpills", "friends", "members", "composer", "path",
            "posts", "threads", "reactors", "voters", "pins", "menu", "quickreact",
            "voice", "videos", "audiomenu", "sharesources", "uservoice",
            "emojigrid", "stickergrid", "switcher", "newdm", "forward", "soundgrid",
        };

        internal object Replay(string reader, Node root)
        {
            switch (reader)
            {
                case "dms": return ParseDms(LocateDmList(root));
                case "channels": { var rows = ParseChannels(RawFirst(root, x => x.Id == "channels"), out var g); KnownVoiceIds(rows, g); return rows; }
                case "messages": return ParseMessages(root);
                case "servers": return ParseServers(root);
                case "serverbadges": return ParseServerBadges(root);
                case "dmpills": return ParseDmPills(LocateDmPills(root));
                case "friends": return ParseShownFriends(root);
                case "members": return ParseMembers(LocateMembers(root));
                case "composer": return ParseComposer(root);
                case "path": return ParseCurrentPath(root);
                case "posts": return ParsePosts(root);
                case "threads": return ParseThreads(root);
                case "reactors": return ParseReactors(root);
                case "voters": return ParseVoters(root);
                case "pins": return ParsePins(root);
                case "menu": return ParseMenu(root);
                case "quickreact": return ParseQuick(root);
                case "voice": return ParseVoice(root);
                case "videos": return ParseVideos(root);
                case "audiomenu": return ParseAudioMenu(root);
                case "sharesources": return ParseShareSources(root);
                case "uservoice": return ParseUserVoice(root);
                case "emojigrid": return EmojiPickerIn(root);
                case "stickergrid": return StickerPickerIn(root);
                case "switcher": return SwitcherRowsIn(root);
                case "newdm": return NewMessageRowsIn(root);
                case "forward": return ForwardRowsIn(root);
                case "soundgrid": return SoundGridIn(root);
                default: throw new ArgumentException("unknown desktop reader " + reader);
            }
        }

        /// <summary>The live read of the same reader, for comparison with `Replay` of a tree captured at the same moment.</summary>
        internal object Live(string reader)
        {
            switch (reader)
            {
                case "dms": return Dms();
                case "channels": return Channels();
                case "messages": return Messages();
                case "servers": return Servers();
                case "serverbadges": return ServerBadges();
                case "dmpills": return UnreadDmPills();
                case "friends": return FriendsShown();
                case "members": return MemberWindow();
                case "composer": return Composer();
                case "path": return CurrentPath();
                case "posts": { var f = ForumOf(DocumentPath()); return RenderedPosts(f.guild, f.channel, false); }
                case "threads": return RenderedThreads();
                case "reactors": return RenderedReactors();
                case "voters": return RenderedVoters();
                case "pins": return RenderedPins();
                case "menu": return RenderedMenu();
                case "quickreact": return RenderedQuick();
                case "voice": return Voice();
                case "videos": return Videos();
                case "audiomenu": return OpenAudioMenu();
                case "sharesources": return ShownShareSources();
                case "uservoice": return OpenUserVoice();
                case "emojigrid": return EmojiPickerShown();
                case "stickergrid": return StickerPickerShown();
                case "switcher": return SwitcherShown();
                case "newdm": return NewMessageShown();
                case "forward": return ForwardShown();
                case "soundgrid": return SoundGridShown();
                default: throw new ArgumentException("unknown desktop reader " + reader);
            }
        }

        internal static JToken Shape(object result) => JsonDiff.Shape(result);

        /// <summary>`DmList()` in a recorded tree: the List holding the first `/channels/@me/&lt;id&gt;` link.</summary>
        private static Node LocateDmList(Node root)
        {
            var link = RawAll(root).FirstOrDefault(n => n.Control && n.Type == ControlType.Hyperlink && Regex.IsMatch(PathOf(n.Value), @"^/channels/@me/\d+"));
            return link == null ? null : Ancestors(root, link).TakeWhile(a => a.Type != ControlType.Window).FirstOrDefault(a => a.Type == ControlType.List);
        }
    }
}
