using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>The regression read-back "&lt;reader&gt;[&lt;field&gt;=&lt;value&gt;] &lt;predicate&gt;": the bracket narrows to one item before the predicate.</summary>
    public class ReadBackTests
    {
        private static readonly JArray Rows = JArray.Parse(@"[
            {""id"":""1"",""text"":""a""},
            {""id"":""2"",""text"":""b"",""reactions"":[{""emoji"":""👍""}]},
            {""id"":""3"",""text"":""c"",""replyId"":""1""}]");

        private static ReadBack Parse(string spec, Dictionary<string, string> vars = null)
        {
            Assert.True(ReadBack.TryParse(spec, s => vars == null ? s : System.Text.RegularExpressions.Regex.Replace(s, @"\{(\w+)\}", m => vars[m.Groups[1].Value]), out var r), spec);
            return r;
        }

        [Fact]
        public void Narrowed_predicate_runs_on_the_one_item()
        {
            Assert.Null(Parse("messages[id=2] has:reactions").Check(Rows));
            Assert.Equal("reactions missing", Parse("messages[id=1] has:reactions").Check(Rows));
            Assert.Null(Parse("messages[id=3] is:replyId=1").Check(Rows));
        }

        [Fact]
        public void Narrowed_to_nothing_fails_except_none()
        {
            Assert.Equal("no messages with id=9", Parse("messages[id=9] has:reactions").Check(Rows));
            Assert.Null(Parse("messages[id=9] none:text=a").Check(Rows));
        }

        [Fact]
        public void Without_a_bracket_the_whole_list_is_checked()
        {
            var r = Parse("messages any:text=b");
            Assert.Null(r.Field); Assert.Equal("messages", r.Reader);
            Assert.Null(r.Check(Rows));
            Assert.NotNull(Parse("messages none:id=2").Check(Rows));
        }

        [Fact]
        public void Placeholders_fill_each_half_after_the_split()
        {
            var r = Parse("messages[id={sent}] any:text={tag}", new Dictionary<string, string> { { "sent", "2" }, { "tag", "x y" } });
            Assert.Equal("2", r.Value); Assert.Equal("x y", r.Test.Value);
        }

        [Fact]
        public void Malformed_specs_do_not_parse()
        {
            Assert.False(ReadBack.TryParse("messages", null, out _));
            Assert.False(ReadBack.TryParse("messages[id=1 has:x", null, out _));
            Assert.False(ReadBack.TryParse("messages bogus", null, out _));
        }
    }
}
