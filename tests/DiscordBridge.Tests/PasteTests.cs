using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>ComposeBox paste/drop → attach.add's argument (files as they are, an image as image.png). No real clipboard.</summary>
    public class PasteTests
    {
        private static void Sta(Action body)
        {
            Exception err = null;
            var t = new Thread(() => { try { body(); } catch (Exception e) { err = e; } });
            t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
            if (err != null) throw new Exception(err.Message, err);
        }

        private static BitmapSource Pixels() => BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null, new byte[16], 8);

        private static void IsPng(string path)
        {
            Assert.Equal("image.png", Path.GetFileName(path));
            using (var s = File.OpenRead(path)) Assert.Equal(2, new PngBitmapDecoder(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0].PixelWidth);
        }

        [Fact]
        public void Files_pass_through_joined() => Sta(() =>
        {
            var d = new DataObject(); d.SetData(DataFormats.FileDrop, new[] { @"C:\a.txt", @"C:\b c.png" });
            Assert.Equal(@"C:\a.txt|C:\b c.png", BridgeElements.ComposeBoxElement.PastedFiles(d));
        });

        [Fact]
        public void A_bitmap_becomes_image_png() => Sta(() =>
        {
            var d = new DataObject(); d.SetData(DataFormats.Bitmap, Pixels());
            IsPng(BridgeElements.ComposeBoxElement.PastedFiles(d));
        });

        [Fact]
        public void A_png_stream_is_written_as_is() => Sta(() =>
        {
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(Pixels()));
            var ms = new MemoryStream(); enc.Save(ms);
            var d = new DataObject(); d.SetData("PNG", ms);
            var path = BridgeElements.ComposeBoxElement.PastedFiles(d);
            IsPng(path); Assert.Equal(ms.ToArray(), File.ReadAllBytes(path));
        });

        [Fact]
        public void Ctrl_v_on_files_or_an_image_stages_them() => Sta(() =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "paste-box"); Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "x.txt"); File.WriteAllText(file, "x");
            var old = BridgeElements.ComposeBoxElement.Clipboard_;
            try
            {
                var vm = new BridgeViewModel(new FakeBackend { Name = "web" }, new FakeBackend { Name = "desktop" }, null, null) { Mode = BridgeViewModel.BackendMode.Web };
                var box = new BridgeElements.ComposeBoxElement(ElementCatalog.Find("ComposeBox"), vm);
                var rtb = (RichTextBox)((Grid)box.Content).Children[0];
                rtb.IsEnabled = true;
                var files = new DataObject(); files.SetData(DataFormats.FileDrop, new[] { file });
                BridgeElements.ComposeBoxElement.Clipboard_ = () => files;
                Assert.True(ApplicationCommands.Paste.CanExecute(null, rtb));   // RichTextBox alone says no: nothing it can insert
                ApplicationCommands.Paste.Execute(null, rtb);
                Assert.Equal("x.txt", vm.ComposeAttachments.Single().Name);
                var image = new DataObject(); image.SetData(DataFormats.Bitmap, Pixels());
                BridgeElements.ComposeBoxElement.Clipboard_ = () => image;
                Assert.True(ApplicationCommands.Paste.CanExecute(null, rtb));
                ApplicationCommands.Paste.Execute(null, rtb);
                Assert.Equal(new[] { "x.txt", "image.png" }, vm.ComposeAttachments.Select(f => f.Name));
                Assert.Equal("", vm.ComposeText);
            }
            finally { BridgeElements.ComposeBoxElement.Clipboard_ = old; }
        });

        [Fact]
        public void Text_wins_over_its_picture_and_text_alone_is_no_file() => Sta(() =>
        {
            var d = new DataObject(); d.SetData(DataFormats.UnicodeText, "cells"); d.SetData(DataFormats.Bitmap, Pixels());
            Assert.Null(BridgeElements.ComposeBoxElement.PastedFiles(d));
            var t = new DataObject(); t.SetData(DataFormats.UnicodeText, "hi");
            Assert.Null(BridgeElements.ComposeBoxElement.PastedFiles(t));
        });
    }
}
