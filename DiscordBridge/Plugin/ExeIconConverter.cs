using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DiscordBridge
{
    /// <summary>A program's path → its icon (the shell's associated icon, frozen, cached per path); null when none (`DiscordBridge_ExeIconConverter`).</summary>
    public sealed class ExeIconConverter : IValueConverter
    {
        private static readonly ConcurrentDictionary<string, ImageSource> Cache = new ConcurrentDictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is string path && path.Length > 0 ? Cache.GetOrAdd(path, Load) : null;
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();

        private static ImageSource Load(string path)
        {
            try
            {
                using (var icon = System.Drawing.Icon.ExtractAssociatedIcon(path))
                {
                    if (icon == null) return null;
                    var src = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    src.Freeze(); return src;
                }
            }
            catch { return null; }   // a protected or vanished process image
        }
    }
}
