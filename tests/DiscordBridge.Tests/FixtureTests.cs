using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace DiscordBridge.Tests
{
    /// <summary>
    /// Page scripts against captured Discord DOM (fixtures/*.html from the dashboard's Fixtures tab), loaded into an
    /// off-screen WebView2. Each test passes with a note when its fixture (or the WebView2 runtime) is missing.
    /// </summary>
    [Collection("WebView2")]
    public class FixtureTests
    {
        private readonly ITestOutputHelper _out;
        public FixtureTests(ITestOutputHelper output) { _out = output; }
        private static string Dir => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fixtures", "web");
        // A disposed controller's browser may still be exiting when the next STA test starts.
        private static DiscordHost NewHost() => new DiscordHost(Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "webview2-" + Guid.NewGuid().ToString("N")));

        private sealed class Page : IDisposable
        {
            public DiscordHost Host; public DiscordReader Reader; public string GuildId;
            public void Dispose() { Host?.Dispose(); }
        }

        /// <summary>WebView2 needs an STA thread with a running WPF Dispatcher; xunit's threads are neither, so each test body runs on its own.</summary>
        private static Task Ui(Func<Task> body) => StaTest.Run(body);

        private async Task<Page> OpenAsync(string fixture)
        {
            var file = Path.Combine(Dir, fixture + ".html");
            if (!File.Exists(file) || new FileInfo(file).Length == 0) { _out.WriteLine("skipped: no fixture " + fixture); return null; }
            if (DiscordHost.RuntimeVersion() == null) { _out.WriteLine("skipped: no WebView2 runtime"); return null; }
            var host = NewHost();
            try
            {
                host.AttachOffscreen();
                await host.InitializeAsync(navigateHome: false);
                var selectors = Selectors.LoadOrDefault(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "selectors.json"));
                var reader = new DiscordReader(host, selectors);
                await reader.SyncSelectorsAsync();
                Assert.True(await host.LoadFixtureAsync(Dir, fixture + ".html"), fixture + ": fixture did not load");
                Assert.Equal("\"complete\"", await host.EvalAsync("document.readyState"));
                var path = (await host.EvalAsync("document.documentElement.getAttribute('data-db-path')||''")).Trim('"');
                var m = System.Text.RegularExpressions.Regex.Match(path, @"/channels/(\d+)/");
                return new Page { Host = host, Reader = reader, GuildId = m.Success ? m.Groups[1].Value : null };
            }
            catch { host.Dispose(); throw; }
        }

        /// <summary>A page script that does not compile evaluates to null, indistinguishable from "nothing found" (a `const` that the shared
        /// prelude already declares made every emoji-picker match fail). Each Scripts.* method, with sample arguments, must compile.</summary>
        [Fact]
        public Task Every_page_script_compiles() => Ui(async () =>
        {
            using (var p = await OpenAsync("home")) { if (p == null) return;
                var errors = new System.Collections.Generic.List<string>(); var n = 0;
                foreach (var m in typeof(Scripts).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static).Where(m => m.ReturnType == typeof(string)))
                {
                    var ps = m.GetParameters(); var args = new object[ps.Length]; var ok = true;
                    for (var i = 0; i < ps.Length; i++)
                    {
                        var t = ps[i].ParameterType;
                        args[i] = t == typeof(string) ? "1" : t == typeof(int) ? 0 : t == typeof(double) ? 0.0 : t == typeof(bool) ? (object)false : null;
                        ok &= args[i] != null;   // other parameter types: skipped
                    }
                    if (!ok) continue;
                    var src = (string)m.Invoke(null, args); n++;
                    var r = (await p.Host.EvalAsync("(()=>{ try { new Function('return ' + " + Newtonsoft.Json.JsonConvert.SerializeObject(src) + "); return 'ok'; } catch(e) { return 'ERR ' + e.message; } })()")).Trim('"');
                    if (r != "ok") errors.Add(m.Name + ": " + r);
                }
                _out.WriteLine(n + " scripts compiled");
                Assert.True(errors.Count == 0, string.Join("\n", errors));
            }
        });

        [Fact]
        public Task Servers_parse_from_guild_fixture() => Ui(async () =>
        {
            using (var p = await OpenAsync("guild")) { if (p == null) return;
                var servers = await p.Reader.GetServersAsync(true);
                Assert.NotEmpty(servers);
                Assert.All(servers, s => { Assert.Matches(@"^\d+$", s.Id); Assert.False(string.IsNullOrEmpty(s.Name)); });
                Assert.Contains(servers, s => s.Selected);
            }
        });

        [Fact]
        public Task Channels_parse_from_channel_fixture() => Ui(async () =>
        {
            using (var p = await OpenAsync("channel")) { if (p == null) return;
                Assert.NotNull(p.GuildId);
                var channels = await p.Reader.GetChannelsAsync(p.GuildId, true);
                Assert.NotEmpty(channels);
                Assert.All(channels, c => { Assert.Matches(@"^\d+$", c.Id); Assert.Equal(p.GuildId, c.GuildId); });
                Assert.Contains(channels, c => !c.IsVoice);
            }
        });

        [Fact]
        public Task Dms_parse_from_home_fixture() => Ui(async () =>
        {
            using (var p = await OpenAsync("home")) { if (p == null) return;
                var dms = await p.Reader.GetDmsAsync(true);
                Assert.NotEmpty(dms);
                Assert.All(dms, d => { Assert.Matches(@"^\d+$", d.Id); Assert.False(string.IsNullOrEmpty(d.Name)); });
                Assert.Equal(dms.Count, dms.Select(d => d.Id).Distinct().Count());
            }
        });

        /// <summary>On Home a DM's list row carries no count, its pill in the server column does: the poll reads the pill's (each Home → server
        /// switch was a "rise" of every unread DM).</summary>
        [Fact]
        public Task A_dm_unread_on_Home_carries_its_column_pills_count() => Ui(async () =>
        {
            using (var p = await OpenAsync("home")) { if (p == null) return;
                var poll = Newtonsoft.Json.Linq.JObject.Parse(await p.Host.EvalAsync(Scripts.PollSnapshot(null, null)));
                var dms = poll["dms"].Where(d => (string)d["id"] == "1564419386683424858").ToList();
                Assert.Single(dms);
                Assert.True((bool)dms[0]["unread"]); Assert.Equal(90, (int)dms[0]["mentions"]);
                Assert.Equal(3, (int)poll["servers"].Single(s => (string)s["id"] == "1512077170195828858")["mentions"]);   // a server's badge sits there too
            }
        });

        [Fact]
        public Task A_dm_row_is_found_by_its_link_and_an_absent_one_scrolls_the_list() => Ui(async () =>
        {
            using (var p = await OpenAsync("home")) { if (p == null) return;
                var dm = (await p.Reader.GetDmsAsync(true)).First();
                Assert.Equal("\"found\"", await p.Host.EvalAsync(Scripts.RevealDmRow(dm.Id, 0)));
                Assert.Contains(await p.Host.EvalAsync(Scripts.RevealDmRow("1", 0)), new[] { "\"moved\"", "\"end\"" });
                Assert.Equal("true", await p.Host.EvalAsync(Scripts.LinkIs("/channels/@me/" + dm.Id)));
                Assert.NotEqual("\"\"", await p.Host.EvalAsync(Scripts.DmRowsKey()));
            }
        });

        [Fact]
        public Task Messages_parse_in_order_from_dm_fixture() => Ui(async () =>
        {
            using (var p = await OpenAsync("dm")) { if (p == null) return;
                var msgs = await p.Reader.GetMessagesAsync(true);
                Assert.NotEmpty(msgs);
                Assert.All(msgs, m => Assert.Matches(@"^\d+$", m.Id));
                for (var i = 1; i < msgs.Count; i++) Assert.True(Snowflake.Compare(msgs[i - 1].Id, msgs[i].Id) <= 0, "messages out of order");
                Assert.Contains(msgs, m => !string.IsNullOrEmpty(m.Author));
            }
        });

        /// <summary>A file card and a text preview as Discord renders them (structure from discord.com), put into the dm fixture's last row:
        /// name, size and href from the card; the preview's text, name and size from its footer; the hover buttons' words never in the text.</summary>
        [Fact]
        public Task File_cards_and_text_previews_parse_from_a_row() => Ui(async () =>
        {
            using (var p = await OpenAsync("dm")) { if (p == null) return;
                const string card = "<div class='mosaicItem__6c706'><div class='fileWrapper__0ccae mosaicItemContent__6c706'><div class='file__0ccae'><img class='icon__0ccae' alt='x' src='/assets/a.svg'>"
                    + "<div class='fileInner__0ccae'><div class='filenameLinkWrapper__0ccae'><a class='anchor__14d82 fileNameLink__0ccae' href='https://cdn.discordapp.com/attachments/1/2/Plugin_4_1.pext?ex=1'>Plugin_4_1.pext</a></div>"
                    + "<div class='text-xs/normal_cf4812'>6.90 MB</div></div></div><div class='hoverButtonGroup__06ab4'><div class='hoverButton__06ab4' role='button'></div>"
                    + "<a class='anchor__14d82 hoverButton__06ab4' href='https://cdn.discordapp.com/attachments/1/2/Plugin_4_1.pext?ex=1' role='link'></a><span class='hiddenVisually_b18fe2'>Download</span></div></div></div>";
                const string preview = "<div class='mosaicItem__6c706'><div class='newMosaicStyle__4d95d container__4d95d'><div class='textContainer__4d95d collapsedTextContainer__4d95d'><pre><code class='hljs codeView__4d95d'>line one\nline two... (2 MB left)</code></pre></div>"
                    + "<div class='footer__4d95d' role='group'><div class='expandCollapseSection__4d95d'><button>x</button><span class='hiddenVisually_b18fe2'>Expand</span></div>"
                    + "<div class='nameSection__4d95d'><div class='nameContainer__4d95d'><div class='fileName__4d95d'>run.log</div><span class='hiddenVisually_b18fe2'>run.log (2 MB)</span></div><div class='text-xs/normal_cf4812'>2 MB</div></div>"
                    + "<div class='footerGap__4d95d'></div><a download='run.log' class='anchor__14d82 downloadAnchor__4d95d' href='https://cdn.discordapp.com/attachments/1/3/run.log?ex=1'></a></div></div></div>";
                var js = "(()=>{ const li=[...document.querySelectorAll('li[id^=\"chat-messages-\"]')].pop(); const mid=li.id.split('-').pop(); const acc=document.createElement('div'); acc.id='message-accessories-'+mid; acc.innerHTML="
                    + Newtonsoft.Json.JsonConvert.SerializeObject(card + preview) + "; li.firstElementChild.appendChild(acc); return mid; })()";
                var mid = (await p.Host.EvalAsync(js)).Trim('"');
                var m = (await p.Reader.GetMessagesAsync(true)).Single(x => x.Id == mid);
                var files = m.Attachments.Where(a => a.IsFile).ToList();
                Assert.Equal(2, files.Count);
                Assert.Equal("Plugin_4_1.pext", files[0].Name); Assert.Equal("6.90 MB", files[0].Size); Assert.StartsWith("https://cdn.discordapp.com/attachments/1/2/", files[0].Url); Assert.Null(files[0].Preview);
                Assert.Equal("run.log", files[1].Name); Assert.Equal("2 MB", files[1].Size); Assert.Equal("line one\nline two... (2 MB left)", files[1].Preview); Assert.StartsWith("https://cdn.discordapp.com/attachments/1/3/", files[1].Url);
                Assert.Equal("link.open:" + files[0].Url, files[0].OpenCommand);
                Assert.DoesNotContain("Download", m.Text); Assert.DoesNotContain("line one", m.Text);
            }
        });

        /// <summary>A server rules post as Discord rendered it: an h2 of bold underlined text (its screen-reader comma is no text), bold runs, underline.</summary>
        [Fact]
        public Task Headings_bold_and_underline_parse_from_the_channel_fixture() => Ui(async () =>
        {
            using (var p = await OpenAsync("channel")) { if (p == null) return;
                var m = (await p.Reader.GetMessagesAsync(true)).SingleOrDefault(x => x.Id == "1546401769397944350"); if (m == null) return;
                Assert.NotNull(m.Formats);
                var h = m.Formats.First(s => s.Kind == "h"); Assert.Equal((2, 0), (h.N, h.At));
                var heading = m.Text.Substring(h.At, h.Length);
                Assert.DoesNotContain(",", heading); Assert.Equal('\n', m.Text[h.End]);   // the heading is its own line
                Assert.Contains(m.Formats, s => s.Kind == "b" && s.At == h.At && s.Length == h.Length);
                Assert.Contains(m.Formats, s => s.Kind == "u" && s.At == h.At && s.Length == h.Length);
                Assert.True(m.Formats.Count(s => s.Kind == "b") >= 3);
                Assert.All(m.Formats, s => Assert.True(s.At >= 0 && s.End <= m.Text.Length));
            }
        });

        /// <summary>
        /// Formatting no fixture holds yet (**spike**: the structure is Discord's markup as known from its client, unverified here): em, s, inline
        /// code, a code block with its language, a quote, a list, subtext, a spoiler and a timestamp, put into the dm fixture's last row.
        /// </summary>
        [Fact]
        public Task Formatting_spans_from_a_row() => Ui(async () =>
        {
            using (var p = await OpenAsync("dm")) { if (p == null) return;
                const string html = "<span>a </span><em><span>it</span></em><span> </span><s><span>gone</span></s><span> </span><code class='inline'>x=1</code>"
                    + "<pre><code class='hljs cs scrollbarGhostHairline_e0c1c1'>var y;\n</code></pre>"
                    + "<div class='blockquoteContainer__75297'><div class='blockquoteDivider__75297'></div><blockquote><span>q</span></blockquote></div>"
                    + "<ol start='3'><li><span>three</span></li><li><span>four</span><ul><li><span>sub</span></li></ul></li></ol>"
                    + "<small><span>fine print</span></small>"
                    + "<span class='spoilerContent__299eb spoilerMarkdownContent__299eb hidden__299eb' role='button'><span class='spoilerInnerContainer__299eb'><span>boo</span></span></span>"
                    + "<span> at </span><span class='timestamp__75297'><span>Today at 3:00 PM</span></span>";
                var js = "(()=>{ const li=[...document.querySelectorAll('li[id^=\"chat-messages-\"]')].filter(l=>!l.querySelector('[class*=\"systemMessage\"]')).pop(); const mid=li.id.split('-').pop(); const c=li.querySelector('#message-content-'+mid); c.innerHTML="
                    + Newtonsoft.Json.JsonConvert.SerializeObject(html) + "; return mid; })()";
                var mid = (await p.Host.EvalAsync(js)).Trim('"');
                var m = (await p.Reader.GetMessagesAsync(true)).Single(x => x.Id == mid);
                Assert.Equal("a it gone x=1\nvar y;\nq\nthree\nfour\nsub\nfine print\nboo at Today at 3:00 PM", m.Text);
                string Of(string kind) => string.Join("|", m.Formats.Where(s => s.Kind == kind).Select(s => m.Text.Substring(s.At, s.Length)));
                Assert.Equal("it", Of("i")); Assert.Equal("gone", Of("s")); Assert.Equal("x=1", Of("code")); Assert.Equal("var y;", Of("pre"));
                Assert.Equal("cs", m.Formats.Single(s => s.Kind == "pre").Lang);
                Assert.Equal("q", Of("quote")); Assert.Equal("fine print", Of("sub")); Assert.Equal("boo", Of("spoiler")); Assert.Equal("Today at 3:00 PM", Of("time"));
                Assert.Equal("three:3/1|four\nsub:4/1|sub:0/2", string.Join("|", m.Formats.Where(s => s.Kind == "li").OrderBy(s => s.At).Select(s => m.Text.Substring(s.At, s.Length) + ":" + s.N + "/" + s.Depth)));
            }
        });

        /// <summary>A &lt;t:…&gt; timestamp as recorded live: `timestamp__` (markup module) holding Discord's words only, no `time`, no epoch.</summary>
        [Fact]
        public Task A_live_timestamp_is_its_words() => Ui(async () =>
        {
            using (var p = await OpenAsync("dm")) { if (p == null) return;
                var js = "(()=>{ const li=[...document.querySelectorAll('li[id^=\"chat-messages-\"]')].filter(l=>!l.querySelector('[class*=\"systemMessage\"]')).pop(); const mid=li.id.split('-').pop(); li.querySelector('#message-content-'+mid).innerHTML='<span class=\"timestamp__75297\">9 hours ago</span>'; return mid; })()";
                var mid = (await p.Host.EvalAsync(js)).Trim('"');
                var m = (await p.Reader.GetMessagesAsync(true)).Single(x => x.Id == mid);
                Assert.Equal("9 hours ago", m.Text);
                var t = Assert.Single(m.Formats); Assert.Equal(("time", 0, 11), (t.Kind, t.At, t.Length)); Assert.Null(t.Epoch);
            }
        });

        [Fact]
        public Task Message_authors_carry_no_server_tag_text() => Ui(async () =>
        {
            // both DM fixtures: the test group's view can hold only system rows (the regress runs add and remove people there)
            var msgs = new System.Collections.Generic.List<MessageInfo>();
            foreach (var name in new[] { "group-dm", "dm" })
                using (var p = await OpenAsync(name)) { if (p == null) return; msgs.AddRange(await p.Reader.GetMessagesAsync(true)); }
            Assert.Contains(msgs, m => !string.IsNullOrEmpty(m.Author));
            Assert.All(msgs, m => Assert.DoesNotMatch(@"[\u00a0,\[]|Server Tag", m.Author ?? ""));   // the header's hidden copy text reads "\u00a0[TAG],\u00a0"
        });

        /// <summary>
        /// Discord's own grouping (a header ⇔ `message-username-` in the row) against BridgeViewModel.Group's rule. Names in fixtures are
        /// anonymized to x's, so the author key is the username span's `data-text`, which the dump keeps.
        /// </summary>
        [Theory]
        [InlineData("dm")] [InlineData("group-dm")] [InlineData("channel")]
        public Task Grouping_rule_matches_discords_headers(string fixture) => Ui(async () =>
        {
            using (var p = await OpenAsync(fixture)) { if (p == null) return;
                var json = await p.Host.EvalAsync(@"(()=>{ let who=null; return JSON.stringify(Array.from(document.querySelectorAll('li[id^=""chat-messages-""]')).map(li=>{
                    const u=li.querySelector('[id^=""message-username-""]'); const n=u&&u.querySelector('[data-text]'); if(u) who=n?n.getAttribute('data-text'):u.textContent;
                    const sys=!!li.querySelector('[class*=""systemMessage""]'); if(sys) who=null;
                    return {id:li.id.split('-').pop(), header:!!u, who, reply:!!li.querySelector('[class*=""repliedMessage""]'), sys}; })); })()");
                var rows = Newtonsoft.Json.Linq.JArray.Parse(Newtonsoft.Json.JsonConvert.DeserializeObject<string>(json));
                var msgs = rows.Select(r => new MessageInfo { Id = (string)r["id"], Author = (string)r["who"], IsSystem = (bool)r["sys"], ReplyTo = (bool)r["reply"] ? "r" : null }).ToList();
                BridgeViewModel.Group(msgs);
                var wrong = 0;
                for (var i = 1; i < msgs.Count; i++)
                {   // the first rendered row may continue a run above the rendered range
                    if (msgs[i].IsSystem) continue;
                    var truth = (bool)rows[i]["header"];
                    var gap = (Snowflake.Time(msgs[i].Id) - Snowflake.Time(msgs[i - 1].Id))?.TotalMinutes;
                    if (truth != msgs[i].ShowHeader) { wrong++; _out.WriteLine($"{fixture} row {i}: discord header={truth}, rule={msgs[i].ShowHeader}, gap={gap:0.0} min, same author={msgs[i].Author == msgs[i - 1].Author}"); }
                }
                _out.WriteLine($"{fixture}: {msgs.Count} rows, {wrong} disagree");
                Assert.Equal(0, wrong);
            }
        });

        [Fact]
        public Task Friends_parse_from_friends_fixture() => Ui(async () =>
        {
            using (var p = await OpenAsync("friends")) { if (p == null) return;
                var friends = await p.Reader.GetFriendsInViewAsync();
                Assert.NotEmpty(friends);
                Assert.All(friends, f => Assert.False(string.IsNullOrEmpty(f.Name)));
            }
        });

        [Fact]
        public Task Members_parse_from_channel_members_fixture() => Ui(async () =>
        {
            using (var p = await OpenAsync("channel-members")) { if (p == null) return;
                var members = await p.Reader.GetMembersAsync(true);
                Assert.NotEmpty(members);
                var headers = members.Where(m => m.IsCategory).ToList();
                Assert.NotEmpty(headers); Assert.True(members[0].IsCategory);   // a group starts the list
                Assert.All(headers, h => { Assert.False(string.IsNullOrEmpty(h.Name)); Assert.True(h.Count > 0); });
                Assert.All(members.Where(m => !m.IsCategory), m => Assert.Contains(m.CategoryName, headers.Select(h => h.Name)));
            }
        });

        /// <summary>
        /// The fixture's lines under member names: custom statuses (text; a server emoji alone = &lt;:name:id&gt;; a standard emoji = its character), activities
        /// (the name shown + Discord's phrase from aria-label, the hidden tooltip copy not doubled), rows without a line.
        /// </summary>
        [Fact]
        public Task Members_carry_the_line_under_their_name() => Ui(async () =>
        {
            using (var p = await OpenAsync("channel-members")) { if (p == null) return;
                var members = (await p.Reader.GetMembersAsync(true)).Where(m => !m.IsCategory).ToList();
                Assert.Contains(members, m => m.CustomStatus == "<:xxxxxxxxx:1547724518145925130>" && !m.HasActivity);
                Assert.Contains(members, m => m.CustomStatus == "\U0001F3B8");
                Assert.Contains(members, m => m.CustomStatus != null && m.CustomStatus.StartsWith("\U0001F3A7 "));
                var game = Assert.Single(members, m => m.Activity == "/xxxx x 1,680,540 xxxxxxx");
                Assert.Equal("xxxxxxx /xxxx x 1,680,540 xxxxxxx", game.ActivityLabel); Assert.False(game.HasCustomStatus); Assert.Equal(game.Activity, game.Subtext);
                Assert.Contains(members, m => m.Activity == "xxxxxx" && m.ActivityLabel == "xxxxxxxxx xx xxxxxx");
                Assert.Contains(members, m => m.Subtext == null);
            }
        });

        [Fact]
        public Task Group_dm_member_header_carries_its_count() => Ui(async () =>
        {
            using (var p = await OpenAsync("group-dm")) { if (p == null) return;
                var members = await p.Reader.GetMembersAsync(true);
                var h = Assert.Single(members, m => m.IsCategory);
                Assert.Equal(members.Count(m => !m.IsCategory), h.Count);
            }
        });

        [Fact]
        public Task Poll_snapshot_from_channel_fixture() => Ui(async () =>
        {
            using (var p = await OpenAsync("channel")) { if (p == null) return;
                var r = await p.Reader.PollAsync(null, p.GuildId);
                Assert.True(r.LoggedIn);
                Assert.True(r.Composer.Present);
                Assert.True(r.RenderedMessages > 0);
                Assert.NotEmpty(r.Channels);
            }
        });

        [Fact]
        public Task Group_dm_is_detected_from_group_dm_fixture() => Ui(async () =>
        {
            using (var p = await OpenAsync("group-dm")) { if (p == null) return;
                var dms = await p.Reader.GetDmsAsync(true);
                Assert.True(dms.Any(d => d.IsGroup), string.Join("; ", dms.Select(d => d.Id + " " + d.Status + " avatars=" + d.AvatarUrls.Count + " " + d.Subtext)));
                Assert.Equal(2, dms.First(d => d.IsGroup).AvatarUrls.Count);       // no group icon: Discord stacks two member avatars
                Assert.True(dms.First(d => d.IsGroup).MemberCount > 1, dms.First(d => d.IsGroup).Subtext);   // "<n> Members": the subtext's number (numOf read only badges: 0)
                Assert.Contains(dms, d => !d.IsGroup);   // a 1:1 DM beside it is not taken for a group
            }
        });

        [Fact]
        public Task Forum_posts_parse_from_forum_fixture() => Ui(async () =>
        {
            using (var p = await OpenAsync("forum")) { if (p == null) return;
                var path = (await p.Host.EvalAsync("document.documentElement.getAttribute('data-db-path')||''")).Trim('"');
                var channel = path.Split('/').Last();
                var posts = await p.Reader.NextPageAsync(p.Reader.NewPostPager(p.GuildId, channel));
                Assert.NotEmpty(posts);
            }
        });

        [Fact]
        public Task DumpPage_returns_html_and_anonymizes() => Ui(async () =>
        {
            if (DiscordHost.RuntimeVersion() == null) { _out.WriteLine("skipped: no WebView2 runtime"); return; }
            var host = NewHost();
            try
            {
                host.AttachOffscreen();
                await host.InitializeAsync(navigateHome: false);
                await host.EvalAsync("(()=>{const b=document.body||document.documentElement.appendChild(document.createElement('body')); b.innerHTML='<a href=\"/channels/@me/123\" aria-label=\"Secret Name\"><img src=\"https://cdn.discordapp.com/avatars/42/abc.png\"></a><div style=\"background-image:url(https://cdn.discordapp.com/icons/7/x.png)\">Secret text</div>'; return 1;})()");
                foreach (var anon in new[] { false, true })
                {
                    var html = Newtonsoft.Json.Linq.JToken.Parse(await host.EvalAsync(Scripts.DumpPage(anon)));
                    Assert.Equal(Newtonsoft.Json.Linq.JTokenType.String, html.Type);
                    var s = (string)html;
                    Assert.Contains("/channels/@me/123", s);
                    Assert.Equal(!anon, s.Contains("Secret"));
                    if (anon) { Assert.Contains("/avatars/0/anon.png", s); Assert.DoesNotContain("icons/7/", s); }
                }
            }
            finally { host.Dispose(); }
        });

        /// <summary>The custom-status dialog opens from the bubble (Add) while no status is set and from the hovered bubble's Edit while one is
        /// (the emoji browser's status route failed then): Scripts.Presence over both shapes of Discord's account popout.</summary>
        [Fact]
        public Task Custom_status_selectors_tell_set_from_unset() => Ui(async () =>
        {
            if (DiscordHost.RuntimeVersion() == null) { _out.WriteLine("skipped: no WebView2 runtime"); return; }
            var host = NewHost();
            try
            {
                host.AttachOffscreen();
                await host.InitializeAsync(navigateHome: false);
                async Task<string> Which(string sel) => (await host.EvalAsync("(()=>{const e=document.querySelector(" + Newtonsoft.Json.JsonConvert.SerializeObject(sel) + "); return e?e.dataset.t:'';})()")).Trim('"');
                async Task Show(string bubble) => await host.EvalAsync("(()=>{const b=document.body||document.documentElement.appendChild(document.createElement('body')); b.innerHTML="
                    + Newtonsoft.Json.JsonConvert.SerializeObject("<div class=\"accountPopout_a1\"><div class=\"menuItemContent_m1\" role=\"button\" aria-expanded=\"false\" data-t=\"item\"></div><div class=\"editable_e1\">" + bubble + "</div></div>") + "; return 1;})()");

                await Show("<div class=\"outer_o1\" role=\"group\" data-t=\"set\"><button class=\"custom-status_c1\" aria-haspopup=\"dialog\" data-t=\"edit\"></button><button class=\"custom-status_c1\" data-t=\"clear\"></button></div>");
                Assert.Equal("set", await Which(Scripts.CustomStatusBubble));
                Assert.Equal("", await Which(Scripts.AddCustomStatus));
                Assert.Equal("edit", await Which(Scripts.EditCustomStatus));
                Assert.Equal("clear", await Which(Scripts.ClearCustomStatus));
                Assert.Equal("item", await Which(Scripts.StatusItem));

                await Show("<div class=\"outer_o1\" role=\"button\" data-t=\"add\"></div>");
                Assert.Equal("", await Which(Scripts.CustomStatusBubble));
                Assert.Equal("add", await Which(Scripts.AddCustomStatus));
                Assert.Equal("", await Which(Scripts.EditCustomStatus));
                Assert.Equal("item", await Which(Scripts.StatusItem));
            }
            finally { host.Dispose(); }
        });

        [Theory, MemberData(nameof(WebReplayTests.Fixtures), MemberType = typeof(WebReplayTests))]
        public Task Selectors_are_valid_css_on_every_fixture(string fixture) => Ui(async () =>
        {
            if (fixture == "") { _out.WriteLine("skipped: no fixtures"); return; }
            using (var p = await OpenAsync(fixture))
            {
                if (p == null) return;
                var probe = await p.Reader.ProbeAsync(p.GuildId ?? "0");
                var errors = probe.Where(x => x.Error != null && !x.Name.StartsWith("icon:")).ToList();
                Assert.True(errors.Count == 0, string.Join("; ", errors));
                _out.WriteLine(fixture + ": " + string.Join(", ", probe.Where(x => x.Count == 0 && !x.Name.StartsWith("icon:")).Select(x => x.Name)) + " matched nothing");
            }
        });
    }
}
