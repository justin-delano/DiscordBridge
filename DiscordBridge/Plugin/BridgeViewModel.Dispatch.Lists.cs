using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    public sealed partial class BridgeViewModel
    {
        /// <summary>Lists and navigation: DMs, servers, channels, posts, friends, members. False when the verb is not one of them.</summary>
        private async Task<bool> DispatchListsAsync(Cmd cmd)
        {
            var b = cmd.B(); var verb = cmd.Verb; var arg = cmd.Arg; var parts = cmd.Parts; var a1 = cmd.A1; var a2 = cmd.A2; var notOn = cmd.NotOn;
            async Task<bool> can(Caps x) { var ok = await cmd.Can(x); b = cmd.B(); return ok; }
            switch (verb)
            {
                case "dms.list":   // the only DM read that navigates (Home: the button only); refresh/startup never move the user's app
                    ListsFor(b); if (Dms.Count == 0) AddDms(Cached<DmInfo>(b, "dms"), b); if (arg == "home") Home(true);   // the Home button; the list's own load leaves the column as it is
                    // the list's own load (shown, a theme re-templated) never moves the user's app: it went to Home, often Friends, every time a theme
                    // showed the list (users: "randomly goes to the friends tab"). Off Home: the stored list; the poll reads Home's whenever Discord is there
                    if (arg != "home" && b == _desktop && !(await b.PathAsync() ?? "").StartsWith("/channels/@me")) break;
                    await b.GoHomeAsync(); _steps?.Mark("open");
                    var homeAt = await OpenLandedAsync(b, "@me/");
                    // the press was lost (a user's Discord in the tray: "clicked, no change seen", answered ok, the stored list stayed): say so
                    if (arg == "home" && homeAt != null && !homeAt.Contains("/channels/@me")) { Status = Failed(F("LOCDiscordBridge_Msg_NotNavigated", L("LOCDiscordBridge_Home"))); break; }
                    if (IsFriendsPath(homeAt) && arg == "home") ShowPanel("friends", true);   // Home landed on Discord's Friends page: the old chat would stay
                    MergeDms(await b.DmsAsync(false), b); break;   // the landed DM first: the list read pages (web ≥ 0.45 s)
                case "dms.more": MergeDms(await b.DmsAsync(true), b); break;
                case "dm.open": Aim(b, "@me/" + arg); if (await OpenStoredFirstAsync(b, "@me/" + arg, false, () => b.OpenDmAsync(arg))) await Opened(b, "@me/" + arg, stored: true); else { Status = NotFound("Dm", arg); if (b.TakeGoneDm(arg)) await ForgetDm(b, arg); } break;   // left or closed in Discord: the row goes
                case "dm.start": if (arg.Contains(',')) goto case "dm.creategroup"; if (!await can(Caps.StartDm)) break; Status = Reply(await b.StartDmAsync(arg)); if (Succeeded(Status)) { StartDmName = ""; var made = Unquote(Status); await KnowDm(b, made); await Opened(b, made.StartsWith("ok:") ? "@me/" + made.Substring(3) : "@me/?"); } break;   // the app returns the new group's id
                case "dm.creategroup":
                    if (!await can(Caps.GroupDm)) break;
                    var people = arg.Split(',').Select(s => s.Trim()).Where(s => s != "").ToList();
                    Status = Reply(await b.CreateGroupDmAsync(people));
                    if (Succeeded(Status)) { StartDmName = ""; var made = Unquote(Status); await KnowDm(b, made); await Opened(b, made.StartsWith("ok:") ? "@me/" + made.Substring(3) : "@me/?"); await GroupShort(b, made, people.Count + 1); } break;   // the app returns the group's id
                case "dm.close": case "dm.leave":
                    if (!await can(Caps.DmManage)) break;
                    Status = Reply(verb == "dm.close" ? await b.CloseDmAsync(arg) : await b.LeaveGroupAsync(arg));
                    if (Unquote(Status) == "ok") await ForgetDm(b, arg); break;
                case "dm.add":   // a 1:1 DM grows into a new group (the DM stays): it opens like dm.creategroup's
                    if (!await can(Caps.DmManage)) break;
                    var adding = (arg.Contains('|') ? a2 : StartDmName ?? "").Split(',').Select(s => s.Trim()).Where(s => s != "").ToList(); if (adding.Count == 0) { NewDmFor(a1); ShowPanel("newdm", true); break; }   // no names: the Select Friends popout picks them
                    var into = Dms.FirstOrDefault(d => d.Id == a1); var want = into?.IsGroup == true && into.MemberCount > 0 ? into.MemberCount + adding.Count : adding.Count + 2;
                    // the open group's member list over the row's count: a refresh right after a dm.remove read Discord's row before it shrank ("3 of 4")
                    var shown = OpenDmId == a1 ? Members.Where(m => !m.IsCategory && !string.IsNullOrEmpty(m.Username)).Select(m => m.Username).ToList() : new List<string>();
                    if (into?.IsGroup == true && shown.Count > 0) want = shown.Union(adding.Select(s => s.TrimStart('@')), System.StringComparer.OrdinalIgnoreCase).Count();
                    Status = Reply(await b.AddToDmAsync(a1, adding));
                    if (Succeeded(Status)) { StartDmName = ""; var grown = Unquote(Status); await KnowDm(b, grown); await Opened(b, grown.StartsWith("ok:") ? "@me/" + grown.Substring(3) : "@me/?"); await GroupShort(b, grown, want); } break;
                case "dm.remove": if (!await can(Caps.DmManage)) break; if (a2.Trim() == "") { Need("Member"); break; } Status = Reply(await b.RemoveFromGroupAsync(a1, a2.Trim()));
                    // one fewer in the group's row: a dm.add after it counted from the old size ("3 of 4 people" while the add worked)
                    if (Unquote(Status) == "ok" && Dms.FirstOrDefault(d => d.Id == a1) is DmInfo shrunk && shrunk.MemberCount > 0) shrunk.MemberCount--;
                    if (Unquote(Status) == "ok" && OpenDmId == a1) { var who = a2.Trim().TrimStart('@'); var row = Members.FirstOrDefault(m => string.Equals(m.Username, who, System.StringComparison.OrdinalIgnoreCase)); if (row != null) Members.Remove(row); }   // the app's member poll runs every 5 s
                    break;
                case "friend.open": if (!await can(Caps.StartDm)) break; if (await b.OpenFriendAsync(arg)) { _steps?.Mark("open"); await Opened(b, "@me/?"); } else Status = NotFound("Friend", arg); break;

                case "guild.open":
                    var shownGuild = OpenGuildId;
                    {   // the server's channels as last seen at once (optimistic), replaced by the live read
                        ListsFor(b); var cached = Cached<ChannelInfo>(b, "channels/" + GuildKey(arg)); Home(false);
                        if (cached.Count > 0) { OpenGuildId = arg; ForgetCategories(); ClearForum(); SetChannels(cached, b); _channelPass.Reset(); }
                        // the other conversation's rows go at once; the server's last-shown channel from the store stands in until Discord's rows arrive
                        _beforeGuess = OpenConversation;
                        if (!(OpenConversation?.Split('/')[0] is string g0 && (g0 == arg || g0 == GuildKey(arg)))) ShowGuess(_cache?.LastConversationIn(arg, GuildKey(arg)));
                    }
                    _steps?.Mark("stored");
                    var landed = false;
                    try { landed = await b.OpenGuildAsync(arg); }
                    finally { if (!landed && shownGuild != arg && OpenGuildId == arg && shownGuild != null) ShowStoredServer(b, shownGuild); }   // failed or cut: the server Discord still shows
                    if (landed)
                    {
                        _steps?.Mark("open");
                        if (OpenGuildId != arg) { ForgetCategories(); ClearForum(); }
                        OpenGuildId = arg;
                        // until Discord shows the server (both tiers: the desktop press with Discord in front returns at once): the landed channel then
                        // opens like ch.open, not through the full poll
                        await Wait.UntilAsync(async () => (await b.PathAsync() ?? "").StartsWith("/channels/" + arg + "/"), 3000);
                        // Discord shows the server's last channel now: its rows first, the live channel list after (the stored one shows; the web's
                        // first page scrolls the sidebar, 0.7–1.9 s); without a stored list the kind of the landed channel needs the live one first
                        var listed = _allChannels.Any(c => c.GuildId == arg);
                        if (listed) await OpenLandedAsync(b, arg + "/");
                        await ReadChannelsAsync(b, arg);
                        if (!listed) await OpenLandedAsync(b, arg + "/");
                        if (string.IsNullOrEmpty(Servers.FirstOrDefault(s => s.Id == arg)?.IconUrl)) SetServers(await b.ServersAsync(), b);   // desktop learns a server's id (→ icon) only while it is open
                    }
                    else
                    {   // nothing switched: back to the conversation Discord still shows
                        var status = NotFound("Server", arg);
                        if (_beforeGuess != null && OpenConversation == null) await Opened(b, _beforeGuess); else if (_guessKey != null) ShowGuess(null);
                        Status = status;
                    }
                    break;
                case "channels.more": if (OpenGuildId != null) ShowLiveChannels(await b.ChannelsAsync(OpenGuildId, true), b); break;
                case "category.toggle":
                    {
                        if (parts.Length < 2) { Status = Failed("category.toggle needs guild/id"); break; }
                        await ToggleCategoryAsync(b, parts[0], parts.Length > 2 ? string.Join("/", parts.Skip(1)) : parts[1], arg);
                        break;
                    }
                case "folder.toggle":
                    if (arg == "") { Need("Folder"); break; }
                    if (!await can(Caps.Folders)) break;
                    await ToggleFolderAsync(b, arg);
                    break;
                case "ch.open":
                    if (parts.Length < 2) { Status = Failed("ch.open needs guild/channel"); break; }
                    Aim(b, arg);
                    var ch = Channels.FirstOrDefault(c => c.Id == parts[1]) ?? Cached<ChannelInfo>(b, "channels/" + GuildKey(parts[0])).FirstOrDefault(c => c.Id == parts[1]);   // another server's channel: its kind as last seen
                    var forum = ch != null && ch.IsForum;
                    var server = OpenGuildId; var switched = ShowStoredServer(b, parts[0]);   // another server: its channels as last seen
                    if (!await OpenStoredFirstAsync(b, arg, forum, () => OpenChannelOrPostAsync(b, parts[0], parts[1]))) { if (switched) ShowStoredServer(b, server); Status = NotFound("Channel", arg); break; }
                    if (b == _web && forum) await Wait.UntilAsync(async () => (await b.PathAsync() ?? "").EndsWith("/" + parts[1]), 3000);   // a channel's own read waits for its path (Opened); the desktop Open returns once the target's rows render
                    if (forum) AddPosts(await b.PostsAsync(parts[0], parts[1], false), b);
                    else await Opened(b, arg, ch, stored: true);
                    if (switched) await ReadChannelsAsync(b, parts[0]);
                    break;
                case "posts.more": if (OpenForum != null) { var pp = OpenForum.Split('/'); AddPosts(await b.PostsAsync(pp[0], pp[1], true), b); } break;
                case "post.open":
                    {
                        if (parts.Length < 2) { Status = Failed("post.open needs guild/id"); break; }
                        Aim(b, arg);
                        var was = OpenGuildId; var other = ShowStoredServer(b, parts[0]);
                        if (!await OpenStoredFirstAsync(b, arg, false, () => b.OpenPostAsync(parts[0], parts[1]))) { if (other) ShowStoredServer(b, was); Status = NotFound("Post", arg); break; }
                        await Opened(b, arg, stored: true);
                        if (other) await ReadChannelsAsync(b, parts[0]);
                        break;
                    }
                case "post.side":
                    {   // Discord's card press: the post beside its forum, whose cards stay
                        if (parts.Length < 2) { Status = Failed("post.side needs guild/id"); break; }
                        var parent = CardOf(arg)?.ChannelId ?? StoredThread(parts[1])?.ParentId;   // the card's forum, else the stored thread's parent
                        if (parent == null) { Status = NotFound("Post", arg); break; }
                        Aim(b, arg);
                        var was = OpenGuildId; var other = ShowStoredServer(b, parts[0]);
                        var forumKey = parts[0] + "/" + parent; var cards = OpenForum != forumKey;
                        if (!await OpenStoredFirstAsync(b, arg, false, () => b.OpenPostBesideAsync(parts[0], parent, parts[1]), forumKey)) { if (other) ShowStoredServer(b, was); Status = NotFound("Post", arg); break; }
                        await Opened(b, arg, stored: true);
                        if (cards) AddPosts(await b.PostsAsync(parts[0], parent, false), b);   // the forum was not shown: its live cards beside the post
                        if (other) await ReadChannelsAsync(b, parts[0]);
                        break;
                    }
                case "post.full": case "post.close":
                    {   // Discord's side panel: its title (full view) or its Close (the forum alone)
                        if (!PostBeside) { Status = Failed(L("LOCDiscordBridge_Msg_NoPostBeside")); break; }
                        var full = verb == "post.full";
                        if (!await b.LeavePanelAsync(full)) { Status = Failed(L("LOCDiscordBridge_Msg_NoPostBeside")); break; }
                        if (full) ClearForum(); else ShowStoredForum(b, OpenForum);   // the rows (full) or the cards (close) shown already stay
                        break;
                    }

                case "friends.list": await FriendsListAsync(b, arg); break;
                case "friends.more": await FriendsMoreAsync(b); break;
                case "friend.add": if (!await can(Caps.AddFriend)) break; await AddFriendAsync(b, arg); break;
                case "newdm.load": await NewDmLoadAsync(b, arg == "live"); break;
                case "members.show": case "members.hide":
                    {   // Discord's own toggle: shown, the poll keeps Members live; hidden, nothing is read
                        if (!b.Has(Caps.Members)) { Status = notOn(); break; }
                        var show = verb == "members.show"; MembersHidden(!show);
                        if (!await b.ShowMembersAsync(show)) { Status = Failed(L("LOCDiscordBridge_Msg_MemberListFailed")); break; }
                        MemberListShown = show;
                        if (show && OpenConversation != null) await ReadMembersAsync(b, OpenConversation);
                        break;
                    }
                case "members.more":
                    if (_membersPaged != OpenConversation && OpenConversation != null) await ReadMembersAsync(b, OpenConversation);   // the pager starts at this panel's first page
                    MergeMembers(await b.MembersAsync(Members.Count > 0), OpenConversation, b); break;
                // the rows above Discord's scrolled list: one step up, laid over what shows (null = its top)
                case "channels.above":
                    {
                        if (OpenGuildId == null) break;
                        var up = await b.ChannelsAboveAsync(OpenGuildId); var was = Channels.FirstOrDefault()?.Id;
                        if (up != null) ShowLiveChannels(up, b);
                        if (up == null || Channels.FirstOrDefault()?.Id == was) AtTop("channels", was, nameof(ChannelsTopDone));   // nothing new above: Discord's top
                        break;
                    }
                case "dms.above":
                    {
                        var up = await b.DmsAboveAsync(); var was = Dms.FirstOrDefault()?.Id;
                        if (up != null) MergeDms(up, b);
                        if (up == null || Dms.FirstOrDefault()?.Id == was) AtTop("dms", was, nameof(DmsTopDone));
                        break;
                    }
                case "members.above":
                    {
                        string First() => Members.FirstOrDefault()?.Id ?? Members.FirstOrDefault()?.Name;
                        var up = await b.MembersAboveAsync(); var was = First();
                        if (up != null) MergeMembers(up, OpenConversation, b);
                        if (up == null || First() == was) AtTop("members", was, nameof(MembersTopDone));
                        break;
                    }
                case "friends.above":
                    {
                        if (FriendsTabAdd) break;
                        var tab = FriendsTabs.Parse(_friendsTab);
                        var up = await b.FriendsAboveAsync(tab); var was = Friends.FirstOrDefault()?.Id;
                        MergeFriends(Friends, up, tab, b);
                        if (up == null || Friends.FirstOrDefault()?.Id == was) AtTop("friends", was, nameof(FriendsTopDone));
                        break;
                    }
                default: return false;
            }
            return true;
        }
    }
}
