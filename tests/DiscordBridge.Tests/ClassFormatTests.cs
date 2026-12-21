using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>Discord's CSS-module tokens in both formats (old `name_hex6` / `name__hex5`, newer `name_` + 6 of [A-Za-z0-9_-]).</summary>
    public class ClassFormatTests
    {
        [Theory]
        [InlineData("wrapper__6e9f8 selected__6e9f8", "wrapper__", true)]       // old double: as before
        [InlineData("wrapper_cc5dd2", "wrapper__", false)]                      // old single: never a `__` hook's
        [InlineData("wrapper_cc5dd2 avatar__44b0c", "wrapper__", false)]        // an old double token beside it proves nothing
        [InlineData("wrapper_JJ-hgR selected_JJ-hgR", "wrapper__", true)]       // newer format (a user's Discord, 2026-11)
        [InlineData("wrapper_JJ-hgR selected_JJ-hgR", "selected__", true)]
        [InlineData("listItem_rwEpIL", "listItem__", true)]
        [InlineData("guildTooltipWrapper__-eZlF", "guildTooltipWrapper__", true)]   // a newer hash that starts with "_"
        [InlineData("folderButton_RTMSuZ", "folderButton__", true)]
        [InlineData("listItemWrapper_tQErD4", "listItem__", false)]            // another name
        [InlineData("listItem_rwEpIL", "listItem_", true)]                      // single hooks match both formats
        [InlineData("wrapper_abcdef", "wrapper__", false)]                      // all hex: the old single format
        public void A_double_underscore_hook_takes_the_newer_format(string cls, string hook, bool expected)
            => Assert.Equal(expected, DesktopDiscord.HasClass(cls, hook));
    }
}
