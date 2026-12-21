A theme shows Discord by placing named elements and binding to the extension's data.
The theme does not need a reference to the extension's assembly or any of its converters.

```xml
<Grid Visibility="{PluginStatus Plugin=DiscordBridge, Status=Installed}">
    <ContentControl x:Name="DiscordBridge_Dms"/>        <!-- a list: D-pad/arrows select, A/Enter/click opens -->
    <ContentControl x:Name="DiscordBridge_Messages"/>
    <ContentControl x:Name="DiscordBridge_ComposeBox"/>
    <ContentControl x:Name="DiscordBridge_Send"/>
    <ContentControl x:Name="DiscordBridge_Mute"/>
    <TextBlock Text="{PluginSettings Plugin=DiscordBridge, Path=UnreadDms}"/>
</Grid>
```

## Markup

There are three kinds of markup a theme uses.

| Markup | Use |
|---|---|
| `ContentControl x:Name="DiscordBridge_<Element>"` | A slot that the extension fills with a list, button, toggle, text or image |
| `{PluginSettings Plugin=DiscordBridge, Path=…}` | A binding to a single value, such as `UnreadDms`, `AvatarUrl`, `Muted` or `MuteLabel` |
| `{DynamicResource DiscordBridge_…}` | A keyed style or template, such as `DiscordBridge_AvatarInitialStyle`, `DiscordBridge_StatusDotStyle` or `DiscordBridge_RichTextStyle` |

## Styling

If a theme defines one of the following keys, the extension uses it.
If it does not, the theme's implicit styles and the extension's default rows are used.

- `DiscordBridge_ButtonStyle`, `ToggleStyle`, `ListStyle`, `TextStyle`, `TextBoxStyle`, `ComboBoxStyle`, `SliderStyle`, `ImageStyle`, `ComposeBoxStyle`, `IconButtonStyle`, `RowButtonStyle`, `SwitchStyle`, `ContextMenuStyle`, `MenuItemStyle`
- `DiscordBridge_Template_<List>` and `DiscordBridge_ItemStyle_<List>` for the rows of a single list

Each row has a list of `Actions`, such as reply, call or mark read.
Lists show them in a right-click menu, and `DiscordBridge_SelectedActions` shows them as a strip for controller use.

## Further reading

- [`THEME-GUIDE.md`](https://github.com/justin-delano/DiscordBridge/blob/main/THEME-GUIDE.md) explains how to build a theme, section by section.
- [`ELEMENTS.md`](https://github.com/justin-delano/DiscordBridge/blob/main/ELEMENTS.md) lists every element, binding and resource key.
  It is generated from the extension's element catalog.
- [`ThemeSample.xaml`](https://github.com/justin-delano/DiscordBridge/blob/main/DiscordBridge/ThemeSample.xaml) is a complete example layout.
- The `Themes\` folder in the extension's install folder contains the XAML of the built-in view.
  Most of it can be copied into a theme.

## Logo and icon

The DiscordBridge logo and icon are in the [`BrandingPackage/`](https://github.com/justin-delano/DiscordBridge/tree/main/BrandingPackage) folder as SVG and PNG files.
You can copy them into a theme for a Discord button or page.
