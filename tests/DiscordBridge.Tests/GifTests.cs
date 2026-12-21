using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>The GIF popout over a fake GIF site: searches, pages, picks (a pick = the GIF's link sent through the data tier).</summary>
    [Collection("ViewModel")]
    public class GifTests : ViewModelTestBase
    {
        private readonly FakeGifSite _site = new FakeGifSite();
        public GifTests() { _vm.GifSite = _site; }

        private static string Link(string id) => "https://tenor.com/view/x-gif-" + id;

        [Fact]
        public async Task The_popout_opens_on_featured_gifs_a_search_replaces_them_and_the_end_stops_paging()
        {
            await _vm.RunAsync("panel.stickers"); await _vm.RunAsync("panel.gifs");
            Assert.True(_vm.GifsShown); Assert.False(_vm.StickersShown);                          // one popout at a time
            await Until(() => _vm.Gifs.Count == 2, "featured");
            Assert.Equal(new[] { "" }, _site.Searches);
            _vm.GifSearch = "cat"; _vm.Typed();
            await Until(() => _vm.Gifs.FirstOrDefault()?.Id == "1", "search");
            Assert.Equal(new[] { "", "cat" }, _site.Searches); Assert.False(_vm.GifsDone);
            await _vm.RunAsync("gifs.more");
            Assert.Equal(new[] { "1", "2", "3" }, _vm.Gifs.Select(g => g.Id)); Assert.True(_vm.GifsDone);
            await _vm.RunAsync("gifs.more"); Assert.Equal(1, _site.Mores);                      // the end: nothing asked
            await _vm.RunAsync("gifs.list"); Assert.Equal(2, _site.Searches.Count);              // the query shown is not read again
            await _vm.RunAsync("gifs.list:dog"); Assert.Equal("dog", _vm.GifSearch); Assert.Equal("dog", _site.Searches.Last());
            await _vm.RunAsync("panel.gifs:off"); Assert.Equal(1, _site.Idles);
            await _vm.RunAsync("panel.gifs:on"); Assert.Equal("", _vm.GifSearch);               // reopened fresh, as Discord's picker
            await Until(() => _site.Searches.Last() == "", "featured again");
        }

        [Fact]
        public async Task A_pick_sends_the_gifs_link_alone_keeps_the_draft_and_closes_the_popout()
        {
            await _vm.RunAsync("dm.open:300"); await _vm.RunAsync("panel.gifs"); await Until(() => _vm.Gifs.Count == 2, "featured");
            _vm.ComposeText = "draft";
            await _vm.RunAsync("gif.pick:zz"); Assert.Equal("failed", _vm.LastResult); Assert.DoesNotContain(_web.Calls, c => c.StartsWith("send:"));
            await _vm.RunAsync("gif.pick:f1");
            Assert.Contains("send:" + Link("f1"), _web.Calls); Assert.Equal("ok", _vm.LastResult);
            Assert.Equal("draft", _vm.ComposeText); Assert.False(_vm.GifsShown);
        }

        [Fact]
        public async Task A_pick_while_replying_is_the_reply_and_a_refused_send_keeps_the_popout()
        {
            await _vm.RunAsync("guild.open:100"); await _vm.RunAsync("ch.open:100/200");
            await _vm.RunAsync("compose.reply:1000"); await _vm.RunAsync("compose.ping:off");
            await _vm.RunAsync("panel.gifs"); await Until(() => _vm.Gifs.Count == 2, "featured");
            await _vm.RunAsync("gif.pick:f2");
            Assert.Contains("reply:1000|" + Link("f2") + "|noping", _web.Calls); Assert.False(_vm.Composing);
            _web.SendReply = "\"send-failed\"";
            await _vm.RunAsync("panel.gifs"); await _vm.RunAsync("gif.pick:f1");
            Assert.Equal("failed", _vm.LastResult); Assert.True(_vm.GifsShown);
        }

        [Fact]
        public async Task A_newer_search_wins_over_one_still_reading()
        {
            var slow = _site.Hold("slow");
            var first = _vm.RunAsync("gifs.list:slow");
            await _vm.RunAsync("gifs.list:fast");
            slow.SetResult(true); await Within(first, "the slow search");
            Assert.Equal("fast", _vm.GifSearch); Assert.Equal(new[] { "fast1" }, _vm.Gifs.Select(g => g.Id));
        }

        [Fact]
        public async Task A_site_that_changed_its_page_empties_the_list_and_says_so_and_no_site_is_unsupported()
        {
            await _vm.RunAsync("gifs.list:cat"); Assert.NotEmpty(_vm.Gifs);
            _site.Error = "no-grid";
            await _vm.RunAsync("gifs.list:dog");
            Assert.Empty(_vm.Gifs); Assert.Equal("failed", _vm.LastResult); Assert.Contains("no-grid", _vm.Status);
            _vm.GifSite = null;
            await _vm.RunAsync("gifs.list:owl"); Assert.Equal("unsupported", _vm.LastResult);
        }

        private static string Text(string key) => Playnite.SDK.ResourceProvider.GetString(key);

        [Fact]
        public async Task An_empty_list_says_loading_none_or_the_failure_and_a_newer_search_keeps_what_shows_until_it_answers()
        {
            var cat = _site.Hold("cat");
            var run = _vm.RunAsync("gifs.list:cat");
            await Until(() => _vm.GifsLoading, "loading");
            Assert.Equal(Text("LOCDiscordBridge_Msg_GifsLoading"), _vm.GifsNote);
            cat.SetResult(true); await Within(run, "cat");
            Assert.False(_vm.GifsLoading); Assert.Null(_vm.GifsNote);
            var dog = _site.Hold("dog");
            run = _vm.RunAsync("gifs.list:dog");
            await Until(() => _vm.GifsLoading, "loading dog");
            Assert.Equal(new[] { "1", "2" }, _vm.Gifs.Select(g => g.Id)); Assert.Null(_vm.GifsNote);   // the popout dims them meanwhile
            dog.SetResult(true); await Within(run, "dog");
            await _vm.RunAsync("gifs.list:none");
            Assert.Empty(_vm.Gifs); Assert.Equal(Text("LOCDiscordBridge_Msg_GifsNone"), _vm.GifsNote);
            _site.Error = "no-grid"; await _vm.RunAsync("gifs.list:owl");
            Assert.Contains("no-grid", _vm.GifsNote);
        }

        [Fact]
        public async Task The_featured_gifs_are_stored_and_the_next_start_paints_them_at_once_until_the_live_read()
        {
            await _vm.RunAsync("gifs.list"); await _vm.CacheWrites;
            var next = new BridgeViewModel(_web, _desktop, _cache, null) { Mode = BridgeViewModel.BackendMode.Web };
            var site = new FakeGifSite { Featured = new[] { "n1" } }; next.GifSite = site;
            try
            {
                var live = site.Hold("");
                var run = next.RunAsync("panel.gifs");
                await Until(() => next.Gifs.Count == 2, "stored");
                Assert.Equal(new[] { "f1", "f2" }, next.Gifs.Select(g => g.Id)); Assert.True(next.GifsLoading); Assert.Null(next.GifsNote);
                await next.RunAsync("gifs.more"); Assert.Equal(0, site.Mores);                  // stored: nothing to page from
                live.SetResult(true); await Within(run, "panel"); await Until(() => !next.GifsLoading, "live");
                Assert.Equal(new[] { "n1" }, next.Gifs.Select(g => g.Id));
                await next.RunAsync("gifs.list"); Assert.Single(site.Searches);                 // shown live now: not read again
            }
            finally { await next.StopAsync(); }
        }

        [Fact]
        public void Item_verbs_search_urls_and_the_log_keep_to_the_rules()
        {
            Assert.Equal("gif.pick:5", new GifInfo { Id = "5" }.Do["pick"]); Assert.Null(new GifInfo { Id = "5" }.Do["open"]);
            Assert.Equal("https://tenor.com/", GifSite.UrlOf("  "));
            Assert.Equal("https://tenor.com/search/happy-birthday-gifs?format=gifs", GifSite.UrlOf("Happy  Birthday"));
            Assert.Equal("https://tenor.com/search/a-b-c-gifs?format=gifs", GifSite.UrlOf("a/b?c"));
            Assert.Equal("https://tenor.com/search/%C3%BCber-gifs?format=gifs", GifSite.UrlOf("Über"));
            Assert.DoesNotContain("secret", BridgeLog.Command("gifs.list:secret words"));         // what users type never reaches the log
        }

        /// <summary>Featured: f1, f2. "cat": 1, 2, then one more page (3), then the end. "none": nothing. Any other query: &lt;query&gt;1. `Hold` keeps a query's answer back.</summary>
        internal sealed class FakeGifSite : IGifSite
        {
            public List<string> Searches { get; } = new List<string>();
            public int Mores, Idles;
            public string Error;
            public string[] Featured = { "f1", "f2" };
            private string _last; private int _gen, _page;
            private readonly Dictionary<string, TaskCompletionSource<bool>> _held = new Dictionary<string, TaskCompletionSource<bool>>();
            public Dictionary<string, string> Pictures = new Dictionary<string, string>();
            public Task<string> PictureAsync(string page) => Task.FromResult(Pictures.TryGetValue(page, out var p) ? p : null);
            public TaskCompletionSource<bool> Hold(string query) { var t = new TaskCompletionSource<bool>(); _held[query] = t; return t; }

            private static GifInfo G(string id) => new GifInfo { Id = id, Page = Link(id), Url = "https://media.tenor.com/" + id + "/x.gif", Width = 220, Height = 160 };

            public async Task<GifPage> SearchAsync(string query)
            {
                var gen = ++_gen; Searches.Add(query); _last = query; _page = 0;
                if (_held.TryGetValue(query, out var hold)) await hold.Task;
                if (gen != _gen) return null;
                if (Error != null) return new GifPage { Error = Error, Done = true };
                var ids = query == "" ? Featured : query == "cat" ? new[] { "1", "2" } : query == "none" ? new string[0] : new[] { query + "1" };
                return new GifPage { Gifs = ids.Select(G).ToList() };
            }

            public Task<GifPage> MoreAsync()
            {
                Mores++; _page++;
                return Task.FromResult(_last == "cat" && _page == 1 ? new GifPage { Gifs = { G("3") }, Done = true } : new GifPage { Done = true });
            }

            public void Idle() => Idles++;
            public void Dispose() { }
        }
    }
}
