using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>
    /// Discord's signed attachment links expire (the CDN answers 404): a link that failed to load takes the same file's link from a fresher source —
    /// a live read, a newer cached messages page, a cached image entry — and never a link to another file, never a blank, never the store's.
    /// </summary>
    public class ExpiredMediaTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "expired-" + Guid.NewGuid().ToString("N"));
        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        private static readonly Random Rng = new Random();
        /// <summary>A file of its own per test: `MediaUrls` remembers failed links process-wide.</summary>
        private static string NewId() { lock (Rng) return "15" + Rng.Next(100000000, 999999999) + Rng.Next(10000000, 99999999); }
        private static string Link(string ch, string id, string name, string sig, string host = "cdn.discordapp.com") => $"https://{host}/attachments/{ch}/{id}/{name}?ex={sig}&is={sig}&hm={sig}&";

        [Fact]
        public void Same_file_is_the_attachment_path_on_either_host()
        {
            var id = NewId();
            Assert.True(MediaUrls.SameFile(Link("300", id, "a.png", "old"), Link("300", id, "a.png", "new", "media.discordapp.net") + "format=webp&width=289"));
            Assert.False(MediaUrls.SameFile(Link("300", id, "a.png", "old"), Link("300", NewId(), "a.png", "new")));     // another attachment
            Assert.False(MediaUrls.SameFile(Link("300", id, "a.png", "old"), Link("300", id, "b.png", "new")));         // another name
            Assert.False(MediaUrls.SameFile(Link("300", id, "a.png", "old"), Link("301", id, "a.png", "new")));         // another channel
            Assert.False(MediaUrls.SameFile("https://cdn.discordapp.com/avatars/42/abc.png", "https://cdn.discordapp.com/avatars/42/abc.webp"));   // not an attachment
            Assert.False(MediaUrls.SameFile("https://example.com/attachments/1/2/a.png", "https://example.com/attachments/1/2/a.png"));
            Assert.False(MediaUrls.SameFile(null, null));
        }

        [Fact]
        public void A_failed_link_takes_the_same_files_fresh_link_and_nothing_else()
        {
            var id = NewId(); var stale = Link("300", id, "a.png", "old"); var fresh = Link("300", id, "a.png", "new");
            List<AttachmentInfo> Shown() => new List<AttachmentInfo> { new AttachmentInfo { Type = "image", Url = stale } };
            List<AttachmentInfo> Known(string url) => new List<AttachmentInfo> { new AttachmentInfo { Type = "image", Url = url } };

            var ok = Shown();
            Assert.False(AttachmentInfo.FillFrom(ok, Known(fresh)), "a link that loads stays");
            Assert.Equal(stale, ok[0].Url);

            var shown = Shown(); shown[0].LoadFailed(stale); Assert.True(shown[0].MediaMissing);
            Assert.False(AttachmentInfo.FillFrom(shown, Known(Link("300", NewId(), "a.png", "new"))), "another file never replaces");
            Assert.False(AttachmentInfo.FillFrom(shown, Known("")), "a blank never overrides");
            Assert.False(AttachmentInfo.FillFrom(shown, Known(fresh), replaceFailed: false), "the store's links are as old");
            var raised = new List<string>(); shown[0].PropertyChanged += (s, e) => raised.Add(e.PropertyName);
            Assert.True(AttachmentInfo.FillFrom(shown, Known(fresh)));
            Assert.Equal(fresh, shown[0].Url); Assert.False(shown[0].MediaMissing, "the new link is tried");
            Assert.Contains(nameof(AttachmentInfo.MediaMissing), raised);
        }

        [Fact]
        public void A_link_the_image_path_failed_counts_for_every_row_and_a_failed_replacement_is_none()
        {
            var id = NewId(); var stale = Link("300", id, "a.png", "old"); var other = Link("300", id, "a.png", "other"); var fresh = Link("300", id, "a.png", "new");
            Assert.True(MediaUrls.Fail(stale)); Assert.False(MediaUrls.Fail(stale), "reported once");
            var row = new List<AttachmentInfo> { new AttachmentInfo { Type = "image", Url = stale } };   // a new instance, never reported itself
            Assert.True(row[0].UrlFailed);
            MediaUrls.Fail(other);
            Assert.False(AttachmentInfo.FillFrom(row, new List<AttachmentInfo> { new AttachmentInfo { Url = other } }), "a link that failed too is no replacement");
            Assert.True(AttachmentInfo.FillFrom(row, new List<AttachmentInfo> { new AttachmentInfo { Url = fresh } }));
            Assert.Equal(fresh, row[0].Url);
        }

        [Fact]
        public void An_embed_image_that_failed_takes_the_same_files_link()
        {
            var id = NewId(); var stale = Link("300", id, "b.png", "old", "media.discordapp.net"); var fresh = Link("300", id, "b.png", "new", "media.discordapp.net");
            var e = new EmbedInfo { Inline = true, ImageUrl = stale };
            Assert.False(e.FillFrom(new EmbedInfo { ImageUrl = fresh }), "a loading image stays");
            e.LoadFailed(stale); Assert.True(e.MediaMissing);
            Assert.False(e.FillFrom(new EmbedInfo { ImageUrl = "https://images-ext-1.discordapp.net/external/x/y.png" }));
            Assert.True(e.FillFrom(new EmbedInfo { ImageUrl = fresh }));
            Assert.Equal(fresh, e.ImageUrl); Assert.False(e.MediaMissing);
        }

        /// <summary>The pager: a fresh read's link wins over the shown row's; a read carrying a failed link takes the shown row's fresh one.</summary>
        [Fact]
        public void The_pager_keeps_the_fresh_link_whichever_read_has_it()
        {
            var id = NewId(); var stale = Link("300", id, "a.png", "old"); var fresh = Link("300", id, "a.png", "new");
            MessageInfo Row(string url) => new MessageInfo { Id = "1", Text = "x", Attachments = { new AttachmentInfo { Type = "image", Url = url } } };
            var p = new MessagePager();
            p.Merge(new[] { Row(stale) });                                   // the store's row
            p.All[0].Attachments[0].LoadFailed(stale); MediaUrls.Fail(stale);
            p.Merge(new[] { Row(fresh) });                                   // the live read
            Assert.Equal(fresh, p.All[0].Attachments[0].Url); Assert.False(p.All[0].Attachments[0].MediaMissing);
            var shown = p.All[0];
            p.Merge(new[] { Row(stale) });                                   // a read that still carries the expired link (a kept desktop media read)
            Assert.Same(shown, p.All[0]); Assert.Equal(fresh, shown.Attachments[0].Url);
        }

        // ---------- Discord's HTTP cache ----------

        /// <summary>The newest cached page of a message wins, whatever order the entries scan in; a failed link takes its link to the same file.</summary>
        [Fact]
        public void A_failed_link_takes_the_newest_cached_pages_link()
        {
            var id = NewId(); var old = Link("300", id, "a.png", "old"); var mid = Link("300", id, "a.png", "mid"); var fresh = Link("300", id, "a.png", "new");
            string Page(string url) => "[{\"id\":\"1000\",\"channel_id\":\"300\",\"author\":{\"id\":\"42\",\"username\":\"friend\",\"global_name\":\"Friend\",\"avatar\":\"a\"}," +
                                       "\"attachments\":[{\"url\":\"" + url + "\",\"filename\":\"a.png\",\"content_type\":\"image/png\"}]}]";
            var now = DateTime.UtcNow;
            Write(("1/0/https://discord.com/api/v9/channels/300/messages?limit=50", 1, Encoding.UTF8.GetBytes(Page(fresh)), null, now),
                  ("1/0/https://discord.com/api/v9/channels/300/messages?before=2000&limit=50", 2, Encoding.UTF8.GetBytes(Page(mid)), null, now.AddHours(-20)));
            var c = new ChromiumCache(_dir); c.RefreshNow();
            Assert.Equal(fresh, c.AttachmentsOf("1000")[0].Url);

            var shown = new AttachmentInfo { Type = "image", Url = old };
            var rows = new[] { new MessageInfo { Id = "1000", ChannelId = "300", Author = "Friend", AuthorId = "42", AvatarUrl = "av", Header = true, Attachments = { shown } } };
            c.CompleteRows(rows, true);
            Assert.Equal(old, shown.Url);                                    // it loads (never reported): stays
            shown.LoadFailed(old);
            c.CompleteRows(rows, true);
            Assert.Same(shown, rows[0].Attachments.Single()); Assert.Equal(fresh, shown.Url); Assert.False(shown.MediaMissing);
        }

        /// <summary>
        /// A cached 404 (Discord's CDN on an expired link, 36 bytes) is no image; a cached image of the same file under another link replaces a failed
        /// link (transcode parameters dropped), a message the cache has no page for included.
        /// </summary>
        [Fact]
        public void A_cached_error_is_no_image_and_a_cached_image_lends_its_link()
        {
            var gone = NewId(); var id = NewId();
            var png = new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 1, 2, 3, 4 };
            var cached = Link("300", id, "c.png", "new", "media.discordapp.net") + "format=webp&width=289&height=385";
            Write(("1/0/" + Link("300", gone, "g.png", "old", "media.discordapp.net"), 1, Encoding.ASCII.GetBytes("This content is no longer available."), "HTTP/1.1 404 Not Found", DateTime.UtcNow),
                  ("1/0/" + cached, 2, png, "HTTP/1.1 200 OK", DateTime.UtcNow));
            var c = new ChromiumCache(_dir); c.RefreshNow();
            Assert.Null(c.Image(Link("300", gone, "g.png", "old")));
            Assert.False(c.HasImage(Link("300", gone, "g.png", "x")));
            Assert.Equal(png, c.Image(Link("300", id, "c.png", "stale")));
            var stale = Link("300", id, "c.png", "stale"); var plain = $"https://media.discordapp.net/attachments/300/{id}/c.png?ex=new&is=new&hm=new";
            Assert.Equal(plain, c.CachedUrl(stale));
            var shown = new AttachmentInfo { Type = "image", Url = stale };
            var rows = new[] { new MessageInfo { Id = "1001", ChannelId = "300", Author = "x", AuthorId = "42", AvatarUrl = "av", Header = true, Attachments = { shown } } };
            c.CompleteRows(rows, true); Assert.Equal(stale, shown.Url);
            shown.LoadFailed(stale); c.CompleteRows(rows, true);
            Assert.Equal(plain, shown.Url);
        }

        private void Write(params (string key, int file, byte[] body, string status, DateTime created)[] entries)
        {
            Directory.CreateDirectory(_dir);
            var d1 = new byte[8192 + 256 * entries.Length];
            for (var i = 0; i < entries.Length; i++)
            {
                var off = 8192 + 256 * i; var key = Encoding.UTF8.GetBytes(entries[i].key);
                BitConverter.GetBytes(entries[i].created.ToFileTimeUtc() / 10).CopyTo(d1, off + 24);
                BitConverter.GetBytes(key.Length).CopyTo(d1, off + 32);
                if (entries[i].status != null)
                {   // stream 0: the pickled response info, raw headers NUL-separated
                    var h = Encoding.ASCII.GetBytes("\0\0\0\0" + entries[i].status + "\0content-type: image/png\0\0");
                    BitConverter.GetBytes(h.Length).CopyTo(d1, off + 40);
                    BitConverter.GetBytes(0x80000000u | (uint)(0x100 + entries[i].file)).CopyTo(d1, off + 56);
                    File.WriteAllBytes(Path.Combine(_dir, "f_" + (0x100 + entries[i].file).ToString("x6")), h);
                }
                BitConverter.GetBytes(entries[i].body.Length).CopyTo(d1, off + 44);
                BitConverter.GetBytes(0x80000000u | (uint)entries[i].file).CopyTo(d1, off + 60);
                key.CopyTo(d1, off + 96);
                File.WriteAllBytes(Path.Combine(_dir, "f_" + entries[i].file.ToString("x6")), entries[i].body);
            }
            File.WriteAllBytes(Path.Combine(_dir, "data_1"), d1);
        }
    }
}
