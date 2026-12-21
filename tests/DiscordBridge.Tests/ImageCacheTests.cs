using System;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;

namespace DiscordBridge.Tests
{
    public class ImageCacheTests
    {
        [Fact]
        public void Static_images_are_evicted_by_decoded_bytes_before_the_item_limit()
        {
            var pixels = new byte[2048 * 2048 * 4];
            var image = BitmapSource.Create(2048, 2048, 96, 96, PixelFormats.Bgra32, null, pixels, 2048 * 4); image.Freeze();
            for (var i = 0; i < 6; i++) ImageConverter.Keep("review-cache-" + Guid.NewGuid(), image);
            Assert.InRange(ImageConverter.CachedBytes, 1L, ImageConverter.CacheLimitBytes);
        }
    }
}
