using Xunit;

namespace DiscordBridge.Tests
{
    public class LanguagePackTests
    {
        [Theory]
        [InlineData("general (text channel)", "general", "(text channel)")]
        [InlineData("unread, general (text channel), 2 mentions", "general", "(text channel)")]
        [InlineData("Squad (PA+DB) (voice channel)", "Squad (PA+DB)", "(voice channel)")]
        [InlineData("Squad (PA+DB)（语音频道）", "Squad (PA+DB)", "（语音频道）")]
        [InlineData("未读，综合（文字频道）", "综合", "（文字频道）")]
        [InlineData("Squad (PA+DB)", "Squad (PA+DB)", null)]
        [InlineData("general", "general", null)]
        public void Kind_suffix_is_the_bracket_group_after_the_name(string label, string name, string expected) =>
            Assert.Equal(expected, LanguagePackGenerator.KindSuffix(label, name));

        [Theory]
        [InlineData("general (text channel)", "general")]
        [InlineData("Squad (PA+DB) (voice channel)", "Squad (PA+DB)")]
        [InlineData("Squad (PA+DB)（语音频道）", "Squad (PA+DB)")]
        [InlineData("综合（文字频道）", "综合")]
        public void Desktop_row_title_drops_the_kind_group(string label, string expected) =>
            Assert.Equal(expected, DesktopDiscord.RowTitle(label));
    }
}
