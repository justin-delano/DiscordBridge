using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace DiscordBridge
{
    /// <summary>
    /// ComposeBox suggestions the way Discord offers them: the word at the caret starting with @ (people), # (channels of the open server) or
    /// : and two characters (emojis) fills FindCompose; a pick replaces that word with Discord's own markup — `&lt;@userId&gt;`, `&lt;#channelId&gt;`,
    /// the emoji (`&lt;:name:id&gt;` for a server's) — and a space. Only items whose id is known are offered (never a guess).
    /// </summary>
    /// <summary>@everyone / @here: mentions without an id (servers only; Discord pings with them only when the role may).</summary>
    public sealed class MentionKeyword { public string Name { get; set; } public override string ToString() => Name; }

    public sealed partial class BridgeViewModel
    {
        private (int at, char kind) _token = (-1, '\0'), _dismissed = (-1, '\0');

        /// <summary>The @ / # / : word that ends at the caret, or kind '\0'.</summary>
        internal static (int at, char kind, string query) TokenAt(string text, int caret)
        {
            text = text ?? ""; if (caret < 0 || caret > text.Length) caret = text.Length;
            var start = caret; while (start > 0 && !char.IsWhiteSpace(text[start - 1])) start--;
            if (start == caret) return (-1, '\0', "");
            var kind = text[start]; var q = text.Substring(start + 1, caret - start - 1);
            if ((kind == '@' || kind == '#') && q.IndexOfAny(Markup) < 0) return (start, kind, q);
            if (kind == ':' && q.Length >= 2 && q.IndexOfAny(Markup) < 0) return (start, kind, q);
            return (-1, '\0', "");
        }
        private static readonly char[] Markup = { '<', '>', '@', '#', ':' };

        /// <summary>ComposeText or ComposeCaret changed: follow the word at the caret (Esc dismissed this one: stay closed until it changes).</summary>
        private void ComposeTyped()
        {
            var s = FindCompose; var (at, kind, q) = TokenAt(BoxText, BoxCaret);
            if (kind != _token.kind || at != _token.at) s.Pool = null;
            _token = (at, kind);
            if (kind == '\0' || _token == _dismissed)
            {
                if (kind == '\0') _dismissed = (-1, '\0');
                if (s.HasSuggestions || s.Query != "") { s.Set(""); s.Show(new List<object>()); }
                return;
            }
            if (q == s.Query && s.HasSuggestions && !(kind == '@' && KnownMembersChanged())) return;   // the caret moved, the word did not
            s.Set(q); AfterTyping("find.compose", () => Suggest(s));
        }

        /// <summary>Esc while suggestions show: they close for this word.</summary>
        public void DismissComposeSuggestions() { _dismissed = _token; FindCompose.Show(new List<object>()); }

        private IEnumerable<(object, string[])> ComposeCandidates(Func<IEnumerable<(object, string[])>> members)
        {
            switch (_token.kind)
            {
                case '@':   // the people of the open conversation only, like Discord's: its member list, the server's known members, who wrote in view
                    var ids = new HashSet<string>();
                    var people = members().Concat(OpenDmPerson()).Concat(Authors()).Concat(KnownServerMembers())
                                          .Where(c => { var id = MentionId(c.Item1); return id != null && ids.Add(id); }).ToList();
                    if (OpenGuildId == null) return people;
                    return people.Concat(new[] { "@everyone", "@here" }.Select(k => ((object)new MentionKeyword { Name = k }, new[] { k.Substring(1) })));
                case '#':
                    return Channels.Where(c => !c.IsCategory).Concat(StoredChannels().Where(c => c.GuildId == OpenGuildId))
                                   .Where(c => IsSnowflake(c.Id)).GroupBy(c => c.Id).Select(g => ((object)g.First(), new[] { g.First().Name })).ToList();
                case ':':
                    EmojiUsability();
                    return EmojiCatalog.Standard.Concat(_serverEmojis).Where(e => e.Usable).Select(e => ((object)e, e.Names.ToArray())).ToList();
                default: return Enumerable.Empty<(object, string[])>();
            }
        }

        /// <summary>A 1:1 DM's other person (its row: avatar URL or username).</summary>
        private IEnumerable<(object, string[])> OpenDmPerson()
        {
            var d = OpenDm; if (d == null || d.IsGroup) yield break;
            yield return (d, new[] { d.Name, d.Username });
        }
        /// <summary>Authors of the rows shown (their ids come from the identity rules), newest first.</summary>
        private IEnumerable<(object, string[])> Authors() =>
            _shown.All.Where(m => !m.IsSystem && IsSnowflake(m.AuthorId)).Reverse().GroupBy(m => m.AuthorId)
                  .Select(g => ((object)new MemberInfo { Id = g.Key, Name = MessageInfo.CleanAuthor(g.First().Author), AvatarUrl = g.First().AvatarUrl, Status = "unknown" }, new[] { MessageInfo.CleanAuthor(g.First().Author) }));
        private string _knownGuild, _knownAccount;
        private long _knownVersion = -1;
        private List<(object, string[])> _knownMembers;
        private bool KnownMembersChanged() => _cache != null && (_knownMembers == null || _knownGuild != OpenGuildId || _knownAccount != AccountOf(Data) || _knownVersion != _cache.IdentityVersion);
        /// <summary>The open server's stored member lists and identities, by nickname, display name and username.</summary>
        private IEnumerable<(object, string[])> KnownServerMembers()
        {
            if (_cache == null || OpenGuildId == null) return Enumerable.Empty<(object, string[])>();
            if (!KnownMembersChanged()) return _knownMembers;
            var guild = OpenGuildId; var account = AccountOf(Data); var version = _cache.IdentityVersion;
            var lists = _cache.ListsStartingWith<MemberInfo>(account, "members/" + guild + "/").Where(m => !m.IsCategory);
            var members = lists.Select(m => ((object)m, new[] { m.Name, m.Username })).Concat(_cache.UsersInGuild(guild).Select(u =>
            {
                var name = u.Nick ?? u.GlobalName ?? u.Username;
                return ((object)new MemberInfo { Id = u.Id, Name = name, Label = u.Username, Status = "unknown" }, new[] { u.Nick, u.GlobalName, u.Username });
            })).ToList();
            _knownGuild = guild; _knownAccount = account; _knownVersion = version;
            return _knownMembers = members;
        }

        private static bool IsSnowflake(string id) => id != null && Regex.IsMatch(id, @"^\d{15,21}$");
        /// <summary>A person's user id: a web friend row's own id, the id in a real avatar URL, or the stored id of a `user:` username.</summary>
        private string MentionId(object item)
        {
            string id = null, avatar = null;
            switch (item)
            {
                case MemberInfo m: if (m.IsCategory) return null; id = m.Id; avatar = m.AvatarUrl; break;
                case FriendInfo f: id = f.Id; avatar = f.AvatarUrl; break;
                case DmInfo d: if (d.IsGroup) return null; id = d.Username != null ? "user:" + d.Username : null; avatar = d.AvatarUrl; break;   // a DM's own id is the channel's
                default: return null;
            }
            if (IsSnowflake(id)) return id;   // web member ids are list positions (short), never this
            if (ChromiumCache.UserOfAvatar(avatar) is string owner) return owner;   // a server avatar's address names its user too
            return id != null && id.StartsWith("user:") && _cache != null ? _cache.UserIdOf(id.Substring(5)) : null;
        }

        private string MentionText(object item)
        {
            switch (item)
            {
                case ChannelInfo c: return "<#" + c.Id + ">";
                case EmojiInfo e: return EmojiText(e);
                case MentionKeyword k: return k.Name;
                default: var id = MentionId(item); return id == null ? null : "<@" + id + ">";
            }
        }

        /// <summary>The picked suggestion replaces the word at the caret, followed by a space; the caret goes after it.</summary>
        private void InsertToken(object item)
        {
            var ins = MentionText(item); if (ins == null || _token.at < 0) return;
            var text = BoxText; var caret = BoxCaret < 0 || BoxCaret > text.Length ? text.Length : BoxCaret;
            var at = _token.at; var after = text.Substring(caret);
            BoxText = text.Substring(0, at) + ins + " " + after.TrimStart(' ');
            BoxCaret = at + ins.Length + 1;
        }
    }
}
