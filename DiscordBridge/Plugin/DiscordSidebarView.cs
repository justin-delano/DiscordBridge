using System.Windows;
using System.Windows.Controls;
using Playnite.SDK;

namespace DiscordBridge
{
    /// <summary>
    /// Playnite sidebar view (Desktop mode) and the "Sidebar" composite element: Discord's layout from Themes\Sidebar.xaml
    /// (DiscordBridge_Composite_Sidebar), every visible control a catalog element a theme can place the same way.
    /// </summary>
    public class DiscordSidebarView : UserControl
    {
        public DiscordSidebarView(BridgeViewModel vm, DiscordHost host)
        {
            DataContext = vm;
            Content = BridgeElements.Composite("Sidebar", vm, host)
                ?? BridgeElements.Themed(new TextBlock { Text = ResourceProvider.GetString("LOCDiscordBridge_Msg_ViewMissing"), Margin = new Thickness(20, 40, 20, 20), TextWrapping = TextWrapping.Wrap });
        }
    }
}
