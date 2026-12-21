using System.Windows.Controls;
using Playnite.SDK.Controls;

namespace DiscordBridge
{
    /// <summary>
    /// Theme element "DiscordBridge_Panel". While it is in the visual tree, the one shared webview is shown inside it;
    /// when the theme unloads it (view change, panel collapsed), the webview goes back to the off-screen window
    /// so reads/commands keep working. Only one Panel should be visible at a time.
    /// </summary>
    public class PanelControl : PluginUserControl
    {
        private readonly DiscordHost _host;
        private readonly ContentControl _container = new ContentControl();

        public PanelControl(DiscordHost host)
        {
            _host = host;
            Content = _container;
            Loaded += (s, e) => _host.AttachTo(_container);
            Unloaded += (s, e) => _host.AttachOffscreen();
            IsVisibleChanged += (s, e) =>
            {
                // Hidden by the theme (Visibility=Collapsed) -> park it; visible again -> bring it back.
                if (IsVisible) _host.AttachTo(_container); else _host.AttachOffscreen();
            };
        }
    }
}
