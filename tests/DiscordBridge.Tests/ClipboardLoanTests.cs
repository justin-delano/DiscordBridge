using System;
using System.Threading;
using System.Windows;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>The owner's clipboard lent for one paste and given back. The real clipboard, briefly: the test's own loan holds what was there.</summary>
    [Collection("Clipboard")]
    public class ClipboardLoanTests
    {
        private static void Sta(Action body)
        {
            Exception err = null;
            var t = new Thread(() => { try { body(); } catch (Exception e) { err = e; } });
            t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
            if (err != null) throw new Exception(err.Message, err);
        }

        [Fact]
        public void Lent_text_is_plain_kept_out_of_history_and_the_previous_content_comes_back()
        {
            Sta(() =>
            {
                using (var outer = ClipboardLoan.Text("before"))
                {
                    if (outer.Error != null) return;   // another process holds the clipboard: nothing to assert on
                    using (var loan = ClipboardLoan.Text("one\ntwo"))
                    {
                        Assert.Null(loan.Error);
                        var d = Clipboard.GetDataObject();
                        Assert.Equal("one\ntwo", d.GetData(DataFormats.UnicodeText, false));
                        Assert.Contains("CanIncludeInClipboardHistory", d.GetFormats(false));
                        Assert.Contains("CanUploadToCloudClipboard", d.GetFormats(false));
                        Assert.False(d.GetDataPresent(DataFormats.Html, false));
                    }
                    Assert.Equal("before", Clipboard.GetText());
                    Clipboard.Clear();
                    using (ClipboardLoan.Text("x")) Assert.True(Clipboard.ContainsText());
                    Assert.False(Clipboard.ContainsText());   // an empty clipboard stays empty
                }
            });
        }
    }
}
