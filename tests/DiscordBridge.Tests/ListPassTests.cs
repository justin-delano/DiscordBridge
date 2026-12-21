using System.Linq;
using Xunit;

namespace DiscordBridge.Tests
{
    public class ListPassTests
    {
        private static ListWindow<string> W(bool top, bool end, params string[] rows) => new ListWindow<string>(rows, top, end);
        private static ListPass<string> Pass() => new ListPass<string>(x => x);

        [Fact]
        public void One_window_with_both_edges_is_the_whole_list_an_empty_one_too()
        {
            var p = Pass();
            Assert.Equal(new[] { "a", "b" }, p.Add("s", W(true, true, "a", "b"))); Assert.True(p.Proved);
            Assert.Empty(p.Add("s", W(true, true))); Assert.True(p.Proved);
            Assert.Null(p.Add("s", W(false, false))); Assert.False(p.Proved);   // not rendered: unknown
        }

        [Fact]
        public void Overlapping_windows_from_top_to_bottom_prove_the_list()
        {
            var p = Pass();
            Assert.Null(p.Add("s", W(true, false, "a", "b", "c")));
            Assert.Null(p.Add("s", W(false, false, "c", "e", "f")));              // d gone between c and e
            Assert.Equal(new[] { "a", "b", "c", "e", "f", "g" }, p.Add("s", W(false, true, "f", "g")));
        }

        [Fact]
        public void A_gap_a_hidden_list_or_another_scope_ends_the_pass()
        {
            var p = Pass();
            p.Add("s", W(true, false, "a", "b"));
            Assert.Null(p.Add("s", W(false, true, "y", "z")));                    // nothing shared: rows between were never seen
            p.Add("s", W(true, false, "a", "b"));
            p.Add("s", new ListWindow<string>());
            Assert.Null(p.Add("s", W(false, true, "b", "z")));
            p.Add("s", W(true, false, "a", "b"));
            Assert.Null(p.Add("other", W(false, true, "b", "z")));
        }

        [Fact]
        public void A_window_without_its_top_never_starts_a_pass()
        {
            var p = Pass();
            Assert.Null(p.Add("s", W(false, true, "x", "y")));
            Assert.Null(p.Add("s", W(false, true, "y", "z")));
        }

        [Fact]
        public void Scrolling_back_up_then_down_again_still_proves_rows_seen_on_the_way()
        {
            var p = Pass();
            p.Add("s", W(true, false, "a", "b", "c"));
            p.Add("s", W(false, false, "c", "d", "e"));
            p.Add("s", W(false, false, "b", "c"));                                // back up a little
            Assert.Equal(new[] { "a", "b", "c", "d", "e" }, p.Add("s", W(false, true, "c", "d", "e")));
        }
    }
}
