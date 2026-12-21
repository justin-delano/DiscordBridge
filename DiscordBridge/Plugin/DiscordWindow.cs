using System.Windows;
using System.Windows.Controls;

namespace DiscordBridge
{
    /// <summary>
    /// A plain window showing the live Discord view — the user's way to log in, change Discord's own settings
    /// (audio devices, notifications, appearance, keybinds), accept screen-share pickers, or just use Discord fully.
    /// The bridge session is effectively a separate Discord install, so this is the "open Discord" button.
    /// Closing parks the view off-screen again; nothing is lost.
    /// </summary>
    public sealed class DiscordWindow : Window
    {
        private readonly DiscordHost _host;
        private readonly ContentControl _container = new ContentControl();
        private static DiscordWindow _open;

        private DiscordWindow(DiscordHost host, bool topmost)
        {
            _host = host;
            Title = "Discord";
            Icon = Brand.IconImage;
            Width = 1280; Height = 800;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = topmost;                       // over Playnite fullscreen
            ShowInTaskbar = true;
            Content = _container;
            Loaded += (s, e) => _host.AttachTo(_container);
            DpiChanged += (s, e) => _host.Relayout();          // opened or dragged onto a monitor with another scale
            ContentRendered += (s, e) => _host.Relayout();
            Closed += (s, e) => { _host.AttachOffscreen(); _open = null; OpenChanged?.Invoke(false); };
        }

        /// <summary>Show (or focus) the single Discord window.</summary>
        public static DiscordWindow Show(DiscordHost host, bool topmost)
        {
            if (_open != null) { _open.Activate(); return _open; }
            _open = new DiscordWindow(host, topmost);
            _open.Show(); OpenChanged?.Invoke(true);
            return _open;
        }

        public static void CloseIfOpen() { try { _open?.Close(); } catch { } }
        public static bool IsOpen => _open != null;
        public static DiscordWindow Current => _open;
        /// <summary>The window opened (true) or closed (false): BridgeViewModel.WebWindowShown.</summary>
        public static event System.Action<bool> OpenChanged;
    }
}
