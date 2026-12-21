# Theme guide

Every name is in `ELEMENTS.md`.
Desktop voice rows use Discord's structure in every language; themes can keep using `IsVoice` and the existing voice elements without matching channel labels.
A theme needs three kinds of markup only: `ContentControl x:Name="DiscordBridge_<Element>"` slots, `{PluginSettings Plugin=DiscordBridge, Path=…}` bindings and `{DynamicResource DiscordBridge_…}` keys.
It never references the plugin's assembly and needs no plugin converter.
`ThemeSample.xaml` (in the plugin folder) is a layout of its own built that way.

Server, channel, DM and post rows notify `IsOpen` changes in place. Bind selection triggers to that property; selecting a row preserves its
instance, notification settings and rendered content. Static image reuse is bounded by decoded bytes as well as item count.
Bind list collections directly. The saved rows paint first; live reads change rows in place (same instance when unchanged) and remove one only
once the whole list was seen. NewDmFriends pages with `friends.more`, as Friends does.

```xml
<!-- only when the plugin is installed -->
<Grid Visibility="{PluginStatus Plugin=DiscordBridge, Status=Installed}"> … </Grid>
```

## Copying from Themes\

The plugin folder's `Themes\` holds the built-in view as XAML, the place to copy from:

| File | What |
|---|---|
| `Sidebar.xaml` | the composites (`DiscordBridge_Composite_<Name>`), the popout and caption styles |
| `Messages.xaml` | the message row (`DiscordBridge_DefaultTemplate_Messages`) and its parts |
| `Cards.xaml` | a message's cards: attachment, embed, poll, reaction, sticker, system row |
| `Rows.xaml` | the default rows of every list (`DiscordBridge_DefaultTemplate_<List>`) |
| `Pieces.xaml` | the keyed pieces: avatar, server icon, status dot, badge, chips, buttons, row helpers |
| `DefaultTemplates.xaml` | brushes, fonts, `DiscordBridge_RunCommand`, the base styles and row containers |

In `Sidebar.xaml`, `Messages.xaml`, `Cards.xaml`, `Rows.xaml` and `Pieces.xaml`, every block outside a keyed piece pastes into a theme as it is: a row or card template, a trigger, a whole composite.
The keyed pieces are the top-level `<Style x:Key="DiscordBridge_…">` of those files, the only place the plugin's assembly appears (`db:` attached properties, `x:Static db:`, its converters, any `Converter=`): a theme uses them by key and does not copy their insides.
`DefaultTemplates.xaml` declares the converters and is the exception; `ThemeSample.xaml` uses no converter but Playnite's `BooleanToVisibilityConverter`.
The test suite enforces both rules (`ThemeFileTests`).
Run `dotnet test tests/DiscordBridge.Tests --filter FullyQualifiedName~ThemeFileTests` to check theme resources and copied blocks without a Discord session.

Rows, cards and the message row bind their item (`{Binding Name}`) and paste unchanged.
The composites bind the view-model, so a pasted block changes `{Binding X}` to `{PluginSettings Plugin=DiscordBridge, Path=X}`, and a `DataTrigger` on a view-model flag becomes a `Visibility` binding:

```xml
<!-- Sidebar.xaml (the view-model is the DataContext) -->
<DataTrigger Binding="{Binding AtHome}" Value="True"><Setter TargetName="home" Property="Visibility" Value="Visible"/></DataTrigger>

<!-- the same in a theme: the slots stay, the flag goes through PluginSettings -->
<DockPanel Visibility="{PluginSettings Plugin=DiscordBridge, Path=AtHome, Converter={StaticResource BooleanToVisibilityConverter}}">
    <ContentControl x:Name="DiscordBridge_Dms"/>
</DockPanel>
```

Your key of the same name wins over every key in these files, also inside the built-in view.
The keys the plugin looks up itself (`DiscordBridge_Template_<List>`, `_ItemStyle_<List>`, `_Composite_<Name>`, the `…Style` keys under "Styling") are read from the application's resources: define them in a dictionary the theme merges, not in one view's `Resources`.

## Composites

```xml
<ContentControl x:Name="DiscordBridge_Sidebar"/>              <!-- all of Discord: rail | channels or DMs | chat or friends | members -->

<ContentControl x:Name="DiscordBridge_ServerColumn"/>         <!-- Home (mention badge, unread pill) + server icons -->
<ContentControl x:Name="DiscordBridge_ChannelColumn"/>        <!-- DMs or channels; call, voice and user panels below -->
<ContentControl x:Name="DiscordBridge_Chat"/>                 <!-- header, messages, composer, its popouts -->
<ContentControl x:Name="DiscordBridge_ChatHeader"/>           <!-- Back, ChatTitle, Call, VideoCall, threads, pins, members, search, notifications -->
<ContentControl x:Name="DiscordBridge_ChatTitle"/>            <!-- DM avatar + presence, or the channel kind's icon; a thread: parent › thread -->
<ContentControl x:Name="DiscordBridge_Composer"/>             <!-- suggestions, Jump To Present, reply bar, upload tray, + | box | GIFs, stickers, emoji, typing -->
<ContentControl x:Name="DiscordBridge_MembersColumn"/>        <!-- collapsed unless MemberListShown -->
<ContentControl x:Name="DiscordBridge_FriendsView"/>          <!-- Discord's Friends page -->
<ContentControl x:Name="DiscordBridge_UserPanel"/>            <!-- avatar + status dot, name, custom status, mute, deafen, settings -->
<ContentControl x:Name="DiscordBridge_VoicePanel"/>           <!-- shows itself only in a call -->
<ContentControl x:Name="DiscordBridge_CallBanner"/>           <!-- shows itself only while a call waits -->
<ContentControl x:Name="DiscordBridge_ElsewhereBanner"/>      <!-- shows itself only while you are in voice on another device -->
<ContentControl x:Name="DiscordBridge_WebBlockedBanner"/>     <!-- shows itself only while a Discord popup blocks the web session -->

<!-- popouts: each shows itself while its panel is open (PinsShown…); place it where it should float -->
<ContentControl x:Name="DiscordBridge_PinsPopout"/>
<ContentControl x:Name="DiscordBridge_ThreadsPopout"/>         <!-- a text channel's threads (Discord's Threads button) -->
<ContentControl x:Name="DiscordBridge_SearchPopout"/>
<ContentControl x:Name="DiscordBridge_EmojiPopout"/>
<ContentControl x:Name="DiscordBridge_GifPopout"/>
<ContentControl x:Name="DiscordBridge_StickerPopout"/>
<ContentControl x:Name="DiscordBridge_SoundboardPopout"/>         <!-- Discord's soundboard, in voice (the VoicePanel's button opens it) -->
<ContentControl x:Name="DiscordBridge_NotificationsPopout"/>
<ContentControl x:Name="DiscordBridge_ReactorsPopout"/>
<ContentControl x:Name="DiscordBridge_SettingsPopout"/>

<ContentControl x:Name="DiscordBridge_Panel" Visibility="Collapsed"/>   <!-- the live Discord web view (login, screen share) -->
```

Each composite is the template `DiscordBridge_Composite_<Name>` in `Sidebar.xaml`; your own key of that name replaces it wherever it is placed, also inside `DiscordBridge_Sidebar`.

## Pieces

Single elements, each in one slot:

```xml
<ContentControl x:Name="DiscordBridge_Mute"/>                 <!-- with its text -->
<ContentControl x:Name="DiscordBridge_MuteIcon"/>             <!-- as a flat icon -->
<ContentControl x:Name="DiscordBridge_MuteRow"/>              <!-- as a menu row: icon + text, full width -->
<ContentControl x:Name="DiscordBridge_PluginSettingsRow"/>    <!-- this plugin's settings page -->
<ContentControl x:Name="DiscordBridge_Dms" Height="300"/>     <!-- a list: loads when shown, A / Enter / click opens -->
<ContentControl x:Name="DiscordBridge_ComposeBox"/>           <!-- Enter sends, Shift+Enter new line, Esc cancels; pasted / dropped files are staged; Markdown previewed, Ctrl+B / I / U -->
<ContentControl x:Name="DiscordBridge_FormatBar"/>            <!-- Discord's formatting toolbar over the box's selection (alone: DiscordBridge_FormatBoldIcon…, shown while HasComposeSelection) -->
<ContentControl x:Name="DiscordBridge_AttachIcon"/>           <!-- Discord's +: the file dialog; the files wait in ComposeAttachments -->
<ContentControl x:Name="DiscordBridge_ComposeAttachments"/>   <!-- the upload tray: a tile per staged file, each removable; Send takes them along -->
<ContentControl x:Name="DiscordBridge_ComposeCount"/>         <!-- Discord's character counter: the characters left once within 200 of its limit, negative past it (ComposeOverLimit) -->
<ContentControl x:Name="DiscordBridge_FindAnything"/>         <!-- search box with suggestions -->
```

Your own controls on the same data:

```xml
<!-- Discord's text through the rich-text style (a TextBlock's Text draws emoji white) -->
<TextBlock Style="{DynamicResource DiscordBridge_RichTextStyle}" Tag="{PluginSettings Plugin=DiscordBridge, Path=OpenTitle}"/>
<Border Visibility="{PluginSettings Plugin=DiscordBridge, Path=InVoice, Converter={StaticResource BooleanToVisibilityConverter}}"/>

<!-- a command -->
<Button Content="Leave" Command="{PluginSettings Plugin=DiscordBridge, Path=Run}" CommandParameter="voice.leave"/>

<!-- a toggle: OneWay, or a click flips it locally and drops the binding -->
<ToggleButton IsChecked="{PluginSettings Plugin=DiscordBridge, Path=Muted, Mode=OneWay}"
              Content="{PluginSettings Plugin=DiscordBridge, Path=MuteLabel}"
              Command="{PluginSettings Plugin=DiscordBridge, Path=Run}" CommandParameter="voice.mute"/>

<!-- an element's glyph -->
<TextBlock Text="{DynamicResource DiscordBridge_Glyph_Mute}" FontFamily="{DynamicResource DiscordBridge_IconFont}"/>

<!-- your status: the dot (status code in Tag), a button that sets one, the custom status; the MyStatus element is the dropdown -->
<Ellipse Width="10" Height="10" Style="{DynamicResource DiscordBridge_StatusDotStyle}" Tag="{PluginSettings Plugin=DiscordBridge, Path=MyStatus}"/>
<Button Content="{DynamicResource LOCDiscordBridge_Status_dnd}" Command="{PluginSettings Plugin=DiscordBridge, Path=Run}" CommandParameter="status.set:dnd"/>
<Button Content="BRB" Command="{PluginSettings Plugin=DiscordBridge, Path=Run}" CommandParameter="status.custom:brb"/>   <!-- "status.custom" clears it -->
<TextBlock Style="{DynamicResource DiscordBridge_RichTextStyle}" Tag="{PluginSettings Plugin=DiscordBridge, Path=MyCustomStatusLine}"/>
<ItemsControl ItemsSource="{PluginSettings Plugin=DiscordBridge, Path=StatusChoices}"/>   <!-- StatusChoice: Code, DisplayName, Selected, OpenCommand -->
```

The keyed pieces of `Pieces.xaml` and `DefaultTemplates.xaml`, for rows and views of your own (the URL or text goes in `Tag`):

| Key | Use |
|---|---|
| `DiscordBridge_RichTextStyle` (TextBlock) | any Discord text in `Tag` (a string, `Parts`, a `MessageInfo`): emoji as images sized to the font, `<:name:id>` too; `TextTrimming` / `TextWrapping` work |
| `DiscordBridge_AvatarInitialStyle` (ContentControl) | an avatar with Discord's fallback: the placeholder and the initial of `Content` until the image in `Tag` covers them (default avatars show); `FontSize` sizes the letter |
| `DiscordBridge_AvatarStyle` (Ellipse) | a round avatar from `Tag`, the placeholder brush until there is an image |
| `DiscordBridge_ServerIconStyle` (ContentControl) | a server's icon from `Tag`, else the initials of `Content`; a rounded square while hovered or `IsOpen` |
| `DiscordBridge_AnimatedImageStyle`, `_HoverAnimatedImageStyle` (Image) | an image that may move (animated emoji, `a_` avatar, GIF/WebP, a "GIF" embed): the URL in `Tag` instead of `Source`; Hover moves only while its row is hovered; nothing moves while hidden or in a game |
| `DiscordBridge_ImageBorderStyle` (Border) | a rounded picture from `Tag` (`CornerRadius` rounds it); collapsed without one |
| `DiscordBridge_EmojiImageStyle` (Image) | an emoji from `Tag`; when it fails it hides and the first TextBlock beside it shows |
| `DiscordBridge_StatusDotStyle` (Ellipse) | a presence dot: the status code in `Tag` picks `DiscordBridge_StatusBrush_<code>`; collapsed for anything else |
| `DiscordBridge_BadgeStyle` (ContentControl) | Discord's red count pill around `Content`; collapsed at 0 or null |
| `DiscordBridge_ChipStyle` (ContentControl) | a tag after a name (APP, OP): `Content` = the word, `Background` = its color |
| `DiscordBridge_NameColorStyle` (TextBlock) | a member's or voice user's name from `Tag` in `NameColor` (the role color their messages showed in that server; null until learned), else `TextBrushDarker` |
| `DiscordBridge_UpperTextStyle`, `_ChannelIconStyle` (TextBlock) | an upper-case group header from `Tag`; a channel's kind as Discord's icon (`ChannelInfo`) |
| `DiscordBridge_HoverBarButtonStyle`, `_FlatButtonStyle` (Button) | a row's small icon button; a click area drawn only by its content |
| `DiscordBridge_ActionButtonStyle` (Button), `_ActionIconStyle` (TextBlock) | an `ItemAction` as an icon button (glyph by `Key`, `Label` as tooltip; Run asks before a delete), or its glyph alone |
| `DiscordBridge_QuickActionsStyle` (ItemsControl) | some of the item's `Actions` as icon buttons, by key in the order of `Tag` (`"react,reply,edit"`: Discord's hover bar) |
| `DiscordBridge_PopoutHeaderStyle` (ContentControl), `_SeparatorStyle` (Border) | a popout's title bar; a 1 px line |
| `DiscordBridge_RowStyle` (ContentControl), `_RowsStyle` (ItemsControl) | one item or items drawn as a list's rows without the list: `Tag` = the list (`"Posts"`, `"VoiceUsers"`); your `DiscordBridge_Template_<List>`, else the built-in row |
| `DiscordBridge_RunCommand` | the view-model's Run as a command inside any row or `ItemsControl` of yours: `CommandParameter="{Binding Do[call]}" Command="{DynamicResource DiscordBridge_RunCommand}"` |
| `DiscordBridge_OnColorBrush`, `_CodeFont` | text on a colored fill (badges, chips, initials); a text file's preview font |

## Rows

```xml
<!-- the default rows in your own list -->
<ItemsControl ItemsSource="{PluginSettings Plugin=DiscordBridge, Path=Dms}" ItemTemplate="{DynamicResource DiscordBridge_DefaultTemplate_Dms}"/>

<!-- your own row for a list (application resources): open on click, avatar with fallback, presence, unread badge -->
<DataTemplate x:Key="DiscordBridge_Template_Dms">
    <DockPanel>
        <Grid DockPanel.Dock="Left" Width="32" Height="32">
            <ContentControl Style="{DynamicResource DiscordBridge_AvatarInitialStyle}" Content="{Binding Name}" Tag="{Binding AvatarUrl}"/>
            <Ellipse Style="{DynamicResource DiscordBridge_StatusDotStyle}" Tag="{Binding Status}"/>
        </Grid>
        <ContentControl DockPanel.Dock="Right" Style="{DynamicResource DiscordBridge_BadgeStyle}" Content="{Binding Mentions}"/>
        <TextBlock Style="{DynamicResource DiscordBridge_RichTextStyle}" Tag="{Binding Name}" Margin="8,0" TextTrimming="CharacterEllipsis"/>
    </DockPanel>
</DataTemplate>

<!-- a row's actions as icons (reply, edit, react, pin, delete… already filtered); Run asks before a delete -->
<ItemsControl ItemsSource="{Binding Actions}">
    <ItemsControl.ItemsPanel><ItemsPanelTemplate><StackPanel Orientation="Horizontal"/></ItemsPanelTemplate></ItemsControl.ItemsPanel>
    <ItemsControl.ItemTemplate><DataTemplate>
        <Button Style="{DynamicResource DiscordBridge_ActionButtonStyle}"/>
    </DataTemplate></ItemsControl.ItemTemplate>
</ItemsControl>

<!-- one verb, with its argument when it takes one -->
<Button Content="Call" CommandParameter="{Binding Do[call]}" Command="{DynamicResource DiscordBridge_RunCommand}"/>
<Button Content="👍" CommandParameter="{Binding Do[react:👍]}" Command="{DynamicResource DiscordBridge_RunCommand}"/>
```

Element lists never scroll sideways: a row gets the list's width, so `TextWrapping` and `TextTrimming` take effect.
Every list shows the row's `Actions` on right-click (yours too; a row's own `ContextMenu` wins); `DiscordBridge_SelectedActions` shows the selected item's as a strip.
`Do[<verb>]` builds any of an item's commands (`ELEMENTS.md` lists the verbs per item); a verb that does not apply gives null and disables the button, so `Do[edit]` greys out on other people's messages.
`Do[delete]` deletes at once: ask first, or bind the `delete` entry of `Actions`, which Run confirms.
Channels, categories, servers and DMs carry Discord's notification settings: `Muted` (channels and categories from every list read, drawn faint by the built-in row; servers and DMs once their menu was used), `NotifyLevel` (`default`, `all`, `mentions`, `nothing`; null until its menu was read) and on servers `NotifyFlags[suppress-everyone]` (also `suppress-roles`, `suppress-highlights`, `mute-events`, `mobile-push`, `hide-muted`).
Their `Actions` hold `mute` (its `Options` are Discord's times) or `unmute`, `notifications` (its `Options` are the levels, radio-checked, and a server's check items) and `flag-hide-muted` on servers; the built-in right-click menus draw `Options` as submenus.
A muted row in your own template: `<DataTrigger Binding="{Binding Muted}" Value="True"><Setter TargetName="row" Property="Opacity" Value="0.4"/></DataTrigger>`.
The built-in Friends row carries Message (`Do[open]`) and Call (`Do[call]`) buttons, as Discord's; pending and blocked rows (`IsPending`, `IsBlocked`, `Relation`) show Discord's line under the name instead, and their `Do[open]` / `Do[call]` are null (view-only).
The Friends page's tabs are toggles checked by `FriendsTab` (`FriendsTabOnline`, `FriendsTabAll`, `FriendsTabPending`, `FriendsTabBlocked`, `FriendsTabAdd`; `DiscordBridge_TabStyle` / `DiscordBridge_AddFriendTabStyle` restyle them); the list's own load reads the tab shown.
`FriendsCaption` is Discord's heading over the list ("Online — 3"); with `FriendsTabAdd` show the Add Friend form (`DiscordBridge_AddFriendBox`, `_AddFriendSend`, `_AddFriendResult`, `AddFriendFailed`) in place of the list.
New DMs and group DMs: `DiscordBridge_NewDmIcon` (Home's Direct Messages "+", the Friends header) opens `DiscordBridge_NewDmPopout` ("Select Friends": `_NewDmSearch`, `_NewDmFriends` with `Picked` per row, `_NewDmCreate` labelled by `NewDmCreateLabel`).
A DM's own housekeeping: `DiscordBridge_CloseDm` (1:1), `_LeaveGroup`, `_AddToDm`, `_RemoveFromGroup` (SelectedMember, the group's owner only), or per row `Do[close]`, `Do[leave]`, `Do[add]` and the `close` / `leave` / `add` / `kick` entries of `Actions` (Run asks before leave and kick; the buttons and `Do[...]` do not).
Add without names opens the same popout aimed at that conversation (`NewDmAdding`, `NewDmTarget`; `NewDmCreateLabel` = Add to Group DM / Create Group DM); adding to a 1:1 DM makes a new group and opens it.
Discord puts only your friends into a group: a group made short of people ends with `LastResult` = `partial`.

Server folders are rows of `Servers` in Discord's column order: a folder row (`IsFolder`, `Name`, `Color` as `#RRGGBB` or null for Discord's default, `Expanded`, `Preview` = its first four servers with `Name` and `IconUrl`, `Unread`/`Mentions` = Discord's own folder badge) followed by its servers while it is open (`InFolder`, `FolderId`; `LastInFolder` on the last one, for a backdrop's rounded end).
A folder's `OpenCommand` (and `Do[open]`) is `folder.toggle:<id>`: it opens or closes the folder in Discord too, and a folder toggled in Discord follows by itself; a closed folder's servers are not in `Servers` but still open, select and search.
A folder in your own row: `<DataTrigger Binding="{Binding IsFolder}" Value="True">` to swap the icon for a folder look; bind a brush to `Color` with `TargetNullValue='#5865F2'`.

Forums: `DiscordBridge_Posts` rows are Discord's cards (`PostInfo`: `Title`, `Author`, `Preview`, `MessageCount`, `Age`, `Tags`, `ThumbnailUrl`, `Reaction`, `Unread`).
The open thread's original post is `OpenPostCard` (null elsewhere); a forum has no message box, so hide the composer while `OpenForum` is set alone, as the built-in view does.
A post opens two ways, as in Discord: a card (`post.side`) opens it beside its forum, and a link, the channel list or a search (`post.open`) opens it in full view.
While `PostBeside` is true, `OpenForum` and `OpenConversation` are both set: show the cards and the post's `Messages` and composer side by side, with `OpenPostCard.Title`, `DiscordBridge_PostFullIcon` (full view) and `DiscordBridge_PostCloseIcon` (the forum alone) over the post, as the built-in view does.
The poll follows Discord's own split, full view and Close.
A title of your own: `OpenChannelRow` is the open channel, thread or forum (`ChannelInfo`, null for a DM) and `OpenParent` a thread's parent (null otherwise); `DiscordBridge_ChannelIconStyle` with either as `DataContext` draws its kind's icon, `OpenParent.OpenCommand` opens the parent.
`ComposePlaceholder` is Discord's hint for the empty message box ("Message #channel", "Message @name", a group DM's name), or why you cannot send.

```xml
<ContentControl Style="{DynamicResource DiscordBridge_RowStyle}" Tag="Posts" Content="{PluginSettings Plugin=DiscordBridge, Path=OpenPostCard}"/>
```

Home's Friends entry is `DiscordBridge_FriendsPageRow` (a panel toggle as a row: its name, the selected tint while checked).

## Messages

A message row is made of pieces you can mix into your own row (`DiscordBridge_Template_Messages`, DataContext = the `MessageInfo`).
The built-in row draws with the same keys, so your key of the same name restyles it too, and their buttons work in any list, the built-in ones and your own `ItemsControl` alike.
`ThemeSample.xaml` holds a complete row of your own (dividers, reply, author, tags, every part, a quick react, the mention tint, the hover menu).

`Pinned` and `HistoryMessages` use `DiscordBridge_Template_Pinned` / `DiscordBridge_Template_HistoryMessages`, else the built-in message row; your `DiscordBridge_Template_Messages` does not carry over.
To use it there too: `<StaticResource x:Key="DiscordBridge_Template_Pinned" ResourceKey="DiscordBridge_Template_Messages"/>` after it.

```xml
<DataTemplate x:Key="DiscordBridge_Template_Messages">
    <DockPanel>
        <ContentControl DockPanel.Dock="Left" Width="40" Height="40" VerticalAlignment="Top"
                        Style="{DynamicResource DiscordBridge_AvatarInitialStyle}" Content="{Binding Author}" Tag="{Binding AvatarUrl}"/>
        <Button DockPanel.Dock="Right" Style="{DynamicResource DiscordBridge_MenuButtonStyle}" VerticalAlignment="Top"/>   <!-- Discord's "more": the row's whole menu -->
        <StackPanel Margin="12,0,0,0">
            <TextBlock Style="{DynamicResource DiscordBridge_AuthorNameStyle}" Tag="{Binding Author}" FontWeight="SemiBold"/>   <!-- in the role color -->
            <TextBlock Style="{DynamicResource DiscordBridge_MessageBodyStyle}"/>          <!-- emoji as images, links and channel chips clickable -->
            <ItemsControl Style="{DynamicResource DiscordBridge_AttachmentsStyle}"/>       <!-- images, file cards (Download), a text file's preview -->
            <ItemsControl Style="{DynamicResource DiscordBridge_EmbedsStyle}"/>            <!-- link previews and bots' cards (the title links), bare media, "GIF"s -->
            <ItemsControl Style="{DynamicResource DiscordBridge_LinkButtonsStyle}"/>       <!-- a bot's link buttons: a click opens the link -->
            <ItemsControl Style="{DynamicResource DiscordBridge_StickersStyle}"/>
            <ContentControl Style="{DynamicResource DiscordBridge_PollStyle}"/>            <!-- nothing without a poll -->
            <ContentControl Style="{DynamicResource DiscordBridge_ThreadBoxStyle}"/>       <!-- the thread started from it: a click opens the thread -->
            <ContentControl Style="{DynamicResource DiscordBridge_SystemStyle}"/>          <!-- a system row's facts; nothing on other rows -->
            <ItemsControl Style="{DynamicResource DiscordBridge_ReactionsStyle}"/>         <!-- pills: a click toggles yours, right-click = who reacted -->
            <ItemsControl Style="{DynamicResource DiscordBridge_QuickActionsStyle}" Tag="react,reply,edit"/>
        </StackPanel>
    </DockPanel>
</DataTemplate>
```

### Text

`DiscordBridge_MessageBodyStyle` draws the row's `Parts`: emoji as images, web links open the browser, a Discord link or channel chip opens it here, user, role and channel mentions as chips (`DiscordBridge_MentionStyle`, an `Inline` style over `_MentionChipBrush` / `_MentionChipBackBrush`; a colored role keeps its color).
Every Discord text drawn by `DiscordBridge_RichTextStyle` (reply previews, pins, search hits) gets the same chips; `TextPart.Mention` says which kind (`user`, `role`, `channel`).
Discord's formatting is drawn too: bold, italic, underline, strike and headings as such, `code` (`DiscordBridge_CodeStyle`), `-#` subtext (`_SubtextStyle`), list items with Discord's bullet or number, spoilers hidden until clicked (`_SpoilerStyle`, then `_SpoilerRevealedBrush`), timestamps in local time (`_TimestampStyle`), quotes and code blocks as boxes (`_QuoteStyle`, `_CodeBlockStyle` + `_CodeBlockTextStyle`, Border / TextBlock styles).
Each part carries its formatting (`TextPart.Style`, `HeadingLevel`, `ListMarker`, `Epoch`…) and each message the spans it came from (`Formats`), for rows of your own.
ComposeBox shows the Markdown you type the same way, its markers kept and dimmed (`DiscordBridge_MarkdownMarkerStyle`).
A reply's quote is `ReplyParts`; its button jumps to the quoted message (`JumpCommand`, paging older history as needed):

```xml
<Button Style="{DynamicResource DiscordBridge_FlatButtonStyle}" CommandParameter="{Binding JumpCommand}" Command="{DynamicResource DiscordBridge_RunCommand}">
    <TextBlock Style="{DynamicResource DiscordBridge_RichTextStyle}" Tag="{Binding ReplyParts}" TextTrimming="CharacterEllipsis"/>
</Button>
<ContentControl x:Name="DiscordBridge_JumpToPresent"/>    <!-- shown while ViewingOlder (the list scrolled up, or Discord itself on older messages): back to the newest message -->
```

Reply, edit and react start on a message and finish with Send or an emoji pick (`ReplyCommand`, `EditCommand`, `ReactCommand`); `DiscordBridge_ComposeBanner` says "Replying to …", `DiscordBridge_ReplyPing` is Discord's "@ ON" / "@ OFF" (server channels only).
The draft (`ComposeText`) and the staged files (`ComposeAttachments`) belong to the conversation they were written in, as in Discord: another conversation shows its own, going back restores them (kept in memory only).
A send is for the conversation shown when it was pressed: when another one is open by the time it runs, or Discord itself shows another, nothing is sent and the text stays (`LastResult` = `refused`).
An edit is written in its row, as Discord's inline editor: the row's `BeingEdited` is true and its text is `EditText`, while ComposeBox keeps the draft (`EditingInRow`; the built-in sidebar hides the bar over the message box then).
A row template shows the editor with one keyed piece in place of the text; Enter saves, Esc cancels, formatting, emoji picks and suggestions go into it:

```xml
<TextBlock x:Name="body" Style="{DynamicResource DiscordBridge_MessageBodyStyle}"/>
<ContentControl x:Name="editor" Style="{DynamicResource DiscordBridge_EditBoxStyle}" Visibility="Collapsed"/>
<!-- triggers: BeingEdited = True → body Collapsed, editor Visible; LOCDiscordBridge_EditHint is Discord's "escape to cancel • enter to save" -->
```
Who is typing: `DiscordBridge_Typing`, or `TypingText` / `SomeoneTyping`; `TypingUsers` holds Discord's names, empty while Discord writes "Several people are typing…" (`SomeoneTyping` stays true).
The line is the plugin's words (`LOCDiscordBridge_Typing_One` / `_Two` / `_Three` / `_Several`), never Discord's localized sentence.
The character counter: `DiscordBridge_ComposeCount` reads the characters left (`ComposeCountText`) once the text is within 200 of Discord's limit and the negative count past it, empty before; `ComposeRemaining` and `ComposeOverLimit` for your own rendering (the built-in sidebar turns the counter red with `DiscordBridge_SendFailedBrush`), `ComposeLimit` is 2,000 (Nitro's 4,000 is not known to the plugin).
A message past the limit is refused by Discord; the desktop tier takes it out of Discord's box again and the status says `too-long`.

### Media

`DiscordBridge_AttachmentCard`, `_EmbedCard`, `_StickerCard` draw one item each; put one in a container of your own with `ItemTemplate="{DynamicResource DiscordBridge_EmbedCard}"` over `{Binding Embeds}`.
An embed's `Card` is false for bare media (an image link, a "GIF"), drawn alone as Discord does; `Drawn` is false while it has nothing to draw: collapse it.
Bare media is marked by structure (`Inline`, and `Gifv` for Discord's "GIF"), also before its image is known.
`DiscordBridge_EmbedTitleStyle` is an embed's title as a link to its `Url`, `DiscordBridge_EmbedAuthorStyle` its author line (`AuthorName`) as a link to `AuthorUrl`.
A bot's card carries `Color` (the accent bar, "#rrggbb"; null = Discord's default), `AuthorName`/`AuthorIconUrl`, `ThumbnailUrl` (the small image at the right; a video's picture stays `ImageUrl`) and `DescriptionParts` (the description with Discord's formatting, RichText's `Tag`).
A bot's link buttons are `MessageInfo.Buttons` (`ButtonInfo`: `Label`, `Emoji`/`EmojiUrl`, `Url`, `Text` = emoji + label); `DiscordBridge_LinkButtonCard` draws one, `DiscordBridge_LinkButtonsStyle` the row of them.
`Do[open]` opens the link; it is null (greyed) while the url is unknown: a live web row shows the label first, the url arrives with Discord's next fetch of the channel.

Every attachment, embed and sticker carries `MediaKind` (`Image`, `Gif`, `Video`, `Sticker`, `Media`; `None` for a file card or a text-only embed) and `MediaMissing`.
`MediaMissing` is true while the row knows the media but has nothing to draw: a URL not known yet (Discord Desktop shows none; Discord's cache or the web session fills it later, in place), an image that failed to load (an expired link), or a video without a poster.
`DiscordBridge_MediaPlaceholderStyle` (ContentControl, DataContext = the item) draws a box naming the kind then and collapses otherwise; put it beside the image, which replaces it once the URL arrives.
Its words are `LOCDiscordBridge_MediaImage` / `_MediaGif` / `_MediaVideo` / `_MediaSticker` / `_MediaOther`.

Video files and YouTube links play inline, in the plugin's own hidden player (not Discord's).
A video attachment's first frame is `Poster`; a YouTube embed has `YouTubeId` and its thumbnail as `ImageUrl`.
Either has `PlayCommand` (null for anything that does not play) and, while it plays, `IsPlaying` and `Playback`.
`Playback` is the picture (`Live`, for `DiscordBridge_LiveImageStyle`) and its state: `Loading`, `Paused`, `Ended`, `Muted`, `Position`, `Duration`, `PositionText` ("1:05 / 3:20"), `SeekPosition` and two-way `Volume` (0–100) for sliders, `Fullscreen`, and `ToggleCommand`, `MuteCommand`, `FullscreenCommand`, `StopCommand`.
A seek bar: a Slider bound one-way to `SeekPosition` with `db:BridgeElements.SeekBar="True"` (inside a keyed `DiscordBridge_*` style) holds still while dragged and seeks once on release.
Fullscreen opens the plugin's own window on Playnite's monitor (the picture and `DiscordBridge_MediaControlsStyle`); Esc, a double-click or a game starting leaves it.
One video plays at a time; another conversation, a deleted message or another play stops it, and a game starting pauses it.
Audio: an attachment with `IsAudio` plays through the same player without a picture. `DiscordBridge_VoiceMessageStyle` draws a voice message (`Voice`: play, `Bars` as a waveform with the played part lit, `DurationText` / `Playback.PositionClock`, `Playback.RateText` with `RateCommand`); `DiscordBridge_AudioBarStyle` is an audio file's bar under its file card. Recording: `VoiceRecord`, `VoiceRecordSend`, `VoiceRecordCancel`, `VoiceRecordDone` (the clip becomes a staged file in `ComposeAttachments`, sent with the typed text), `RecordingTime`, `RecordingBars` (drawn by `DiscordBridge_RecordingBarsStyle`), flags `CanRecordVoice`, `RecordingVoice`.

`DiscordBridge_MediaPlayerStyle` (ContentControl, DataContext = the attachment or embed) is the whole player: Discord's round play button, then the picture over the poster with `DiscordBridge_MediaControlsStyle` (DataContext = `Playback`) while hovered or paused; put it in the same cell as the poster image.
The catalog adds `MediaToggle`, `MediaMute`, `MediaFullscreen` and `MediaStop` buttons; the verbs are `media.play:<message>|a<n>` / `|e<n>`, `media.pause`, `media.resume`, `media.toggle`, `media.seek:<s>`, `media.volume:<n>`, `media.mute[:on|off]`, `media.fullscreen[:on|off]`, `media.stop`.

### Polls and files

`DiscordBridge_PollCard` (`PollInfo`) ticks, votes, removes a vote, switches to the results and lists who voted.
For your own card: `Question`, `Answers` (`Text`, `VotesText`, `PercentText`, `Mine`, `Selected`, `EmojiUrl`, `TickCommand`, `VotersCommand`), `TickCommand` then `VoteCommand`, `UnvoteCommand`, `ResultsCommand`, `BackCommand`, `Voted`, `Results`, `Closed`, `AnyTicked`.
An attachment (`AttachmentInfo`): `IsFile` (Discord's file card), `Name`, `Size`, `Extension`, `OpenCommand` (Download in the browser), `HasPreview`, `Preview`; `DiscordBridge_FileIconStyle` is its icon by extension, `DiscordBridge_FileTextStyle` (TextBox) its whole text, read when shown.
On your own message that keeps other content, `Actions` also holds `remove` (Discord's Remove Message Attachment, `Confirm` set: bind the action itself so Run asks first; `RemoveCommand` / `Do[remove]` run without asking).
The default card shows it beside Download (`QuickActionsStyle` with `Tag="remove"`), and over an image on hover.

### Threads

A message a thread was started from carries `Thread` (`ThreadInfo`: `Name`, `Label` = Discord's count line as shown, `Preview` = the last message, web only, `OpenCommand`); `DiscordBridge_ThreadBoxStyle` draws it as `DiscordBridge_ThreadCard` and a click opens the thread like a channel, its parent in the header (`OpenParent`).
The `Threads` list is Discord's Threads popout of the open text channel (`ThreadsHere`): `ChannelInfo` rows with `Name` and `CategoryName` (Discord's section, e.g. "older threads"), read when shown, paged at its end; opening a row presses Discord's row with that exact name.
Header buttons Discord shows only in some conversations collapse themselves elsewhere, wherever a theme places them: `Call` and `VideoCall` while `CallsHere` is false (no DM or group DM open), `ThreadsPanel` while `ThreadsHere` is false, `MemberList` while `MemberListAvailable` is false.
A theme's own button running `voice.call`, `voice.videocall` or `panel.threads:on` through `DiscordBridge_RunCommand` greys out there.

### Members

A `Members` row (`MemberInfo`) carries `Status` (online, idle, dnd, offline, streaming, unknown) and what Discord shows under the name while its member list is open: `Activity` (a game's, app's or stream's name), `ActivityLabel` (its whole phrase in Discord's words, e.g. "Playing X") and `CustomStatus` (text with its emoji); a member can have both.
`Subtext` is the line the default row shows (the activity, else the custom status); `HasActivity` and `HasCustomStatus` are for triggers. Draw the text with `DiscordBridge_RichTextStyle` so emoji show.
Both follow Discord every poll while its member list is open; closed, the rows keep what was last seen.

### System rows

A system row (`IsSystem`: a call, a missed call, a pin, a poll result) carries `SystemInfo`: its kind, the people by user id, a call's length (`DurationText`), a poll's winner (`WinnerText`), and `Do[jump]` to the pinned message or the poll.
They come from Discord's message data as it last loaded the conversation, so a row that arrived while you watched can show as `Other` without a target until Discord loads the conversation again.

```xml
<TextBlock Style="{DynamicResource DiscordBridge_SystemIconStyle}"/>   <!-- by SystemKind: Call, MissedCall, Pin, PollResult, Other -->
<ItemsControl DataContext="{Binding SystemInfo}" Style="{DynamicResource DiscordBridge_SystemPeopleStyle}"/>   <!-- each DiscordBridge_SystemPerson: a click = a DM (Do[open]) -->
<Button Content="{DynamicResource LOCDiscordBridge_SystemJump}" CommandParameter="{Binding SystemInfo.Do[jump]}" Command="{DynamicResource DiscordBridge_RunCommand}"/>
```

`DiscordBridge_SystemCard` is the whole block (`SystemInfo`), as `DiscordBridge_SystemStyle` draws it under Discord's sentence.

### Row extras

Each on its own; the built-in row draws them all:

```xml
<!-- Discord's date divider (DayText = LOCDiscordBridge_DayDividerFormat over the date) and its "new" divider -->
<TextBlock Text="{Binding DayText}" Visibility="{Binding IsFirstOfDay, Converter={StaticResource BooleanToVisibilityConverter}}"/>
<Border Height="1" Background="{DynamicResource DiscordBridge_NewDividerBrush}" Visibility="{Binding IsFirstUnread, Converter={StaticResource BooleanToVisibilityConverter}}"/>

<!-- the role icon, Discord's APP tag (a bot or webhook) and OP tag (the author started the forum post) -->
<Image Width="16" Height="16" Style="{DynamicResource DiscordBridge_AnimatedImageStyle}" Tag="{Binding RoleIconUrl}"/>
<ContentControl Style="{DynamicResource DiscordBridge_ChipStyle}" Content="{DynamicResource LOCDiscordBridge_AppTag}"
                Visibility="{Binding IsBot, Converter={StaticResource BooleanToVisibilityConverter}}"/>
<ContentControl Style="{DynamicResource DiscordBridge_ChipStyle}" Content="{DynamicResource LOCDiscordBridge_OriginalPoster}"
                Visibility="{Binding IsOp, Converter={StaticResource BooleanToVisibilityConverter}}"/>

<!-- a forward: Text, Links and emoji are the forwarded message's; Discord marks it with a bar and its "Forwarded" label -->
<TextBlock Text="{DynamicResource LOCDiscordBridge_Forwarded}" Visibility="{Binding IsForwarded, Converter={StaticResource BooleanToVisibilityConverter}}"/>
```

`MentionsMe` is true on a row that pings you (`DiscordBridge_MentionRowBrush` and `_MentionBarBrush` in the built-in row); `RoleId` is the role icon's role.
`Pending` is true on a message you sent that Discord shows no row for yet (the built-in row draws it at half opacity, like Discord's own sending state); Discord's row replaces it.
`SendFailed` marks one Discord refused (`DiscordBridge_SendFailedBrush`); it stays until another conversation opens.
`DiscordBridge_AuthorNameStyle` draws `Tag` as rich text in `AuthorColor` ("#rrggbb", empty without a role color), else `TextBrush`; a TextBlock of yours can bind `AuthorColor` to `Foreground` the same way (WPF converts the string).

## Popouts

```xml
<!-- shown while PinsShown; Tag = the panel: an outside click or Esc closes it -->
<ContentControl Style="{DynamicResource DiscordBridge_PopoutStyle}" Tag="pins"
                Visibility="{PluginSettings Plugin=DiscordBridge, Path=PinsShown, Converter={StaticResource BooleanToVisibilityConverter}}">
    <DockPanel>
        <ContentControl DockPanel.Dock="Top" Style="{DynamicResource DiscordBridge_PopoutHeaderStyle}" Content="{DynamicResource LOCDiscordBridge_PinsPanel}"/>
        <ContentControl x:Name="DiscordBridge_Pinned"/>   <!-- showing it is what reads the pins from Discord -->
    </DockPanel>
</ContentControl>
<ContentControl x:Name="DiscordBridge_PinsPanelIcon"/>

<!-- a panel button of your own -->
<Button Content="Pins" Command="{PluginSettings Plugin=DiscordBridge, Path=Run}" CommandParameter="panel.pins"/>
```

Panels: `pins`, `threads`, `search`, `emoji`, `gifs`, `stickers`, `reactors`, `notifications`, `settings`, `newdm`, `share`, `soundboard` are popouts (one at a time; `PopoutStyle`'s `Tag` takes these), `friends` is the Friends page in place of the chat.
Their flags: `PinsShown`, `ThreadsShown`, `SearchShown`, `EmojiShown`, `GifsShown`, `StickersShown`, `ReactorsShown`, `NotificationsShown`, `SettingsShown`, `NewdmShown`, `ShareShown`, `SoundboardShown`, `FriendsShown`.
`share` is Discord's share picker: opening it opens the picker, closing it (outside click, Esc, Back, another popout) cancels it.
Popouts are panels in the layout, never WPF popups (a topmost window floats over a game).

## Notifications

Everything Discord signals lands in `DiscordBridge_Notifications`, newest first: a DM or server badge that rose (both tiers, no login), Discord web's own notification with the author and text (logged in; Discord's "Enable Desktop Notifications" on in the web session), a message arriving in the open conversation, and incoming calls.
One message from two sources is one entry, and a badge followed by its text becomes that text.
A row (`DiscordNotification`): `Who` and `Where` (its two names), `ImageUrl`, `Parts` (the text with its emoji) or `Summary` (what happened), `Count`, `At`, `Kind` (`message`, `mention`, `unread`, `call`, `videocall`), `IsCall`; a click opens it, a ringing call answers.

```xml
<ContentControl x:Name="DiscordBridge_NotificationsPanelIcon"/>   <!-- opens the popout; opening it marks them seen -->
<ContentControl x:Name="DiscordBridge_Notifications"/>
<ContentControl x:Name="DiscordBridge_NotificationsSeen"/>        <!-- notify.seen: UnseenNotifications = 0 -->
<ContentControl x:Name="DiscordBridge_NotificationsClear"/>
<ContentControl Style="{DynamicResource DiscordBridge_BadgeStyle}" Content="{PluginSettings Plugin=DiscordBridge, Path=UnseenNotifications}"/>
```

`NotificationSeq` changes once per event and `LastNotification` is the newest; `HasNewNotification` stays true until `notify.seen`.
A toast of your own keys on `NotificationSeq` as a DataContext: every change re-delivers the binding in `Tag`, which raises `Binding.TargetUpdated`.
`{PluginSettings}` itself has no `NotifyOnTargetUpdated`, hence the plain `Binding` inside; it also fires once when the view loads, which the `HasNewNotification` visibility hides.

```xml
<Border Opacity="0" DataContext="{PluginSettings Plugin=DiscordBridge, Path=NotificationSeq}"
        Visibility="{PluginSettings Plugin=DiscordBridge, Path=HasNewNotification, Converter={StaticResource BooleanToVisibilityConverter}}">
    <Border.Tag><Binding NotifyOnTargetUpdated="True"/></Border.Tag>
    <Border.Style>
        <Style TargetType="Border">
            <Style.Triggers>
                <EventTrigger RoutedEvent="Binding.TargetUpdated">
                    <BeginStoryboard>
                        <Storyboard>
                            <DoubleAnimationUsingKeyFrames Storyboard.TargetProperty="Opacity">
                                <LinearDoubleKeyFrame KeyTime="0:0:0.2" Value="1"/>
                                <LinearDoubleKeyFrame KeyTime="0:0:4" Value="1"/>
                                <LinearDoubleKeyFrame KeyTime="0:0:4.5" Value="0"/>
                            </DoubleAnimationUsingKeyFrames>
                        </Storyboard>
                    </BeginStoryboard>
                </EventTrigger>
            </Style.Triggers>
        </Style>
    </Border.Style>
    <TextBlock DataContext="{PluginSettings Plugin=DiscordBridge, Path=LastNotification}">
        <Run Text="{Binding Who, Mode=OneWay}" FontWeight="SemiBold"/> <Run Text="{Binding Summary, Mode=OneWay}"/>
    </TextBlock>
</Border>
```

The plugin also posts to Playnite's notifications (setting "Playnite notification on new DM / mention"), except messages of the conversation shown while Playnite is in front.

## Voice and calls

```xml
<!-- a call waiting: who, voice or video, Answer / Dismiss (the CallBanner composite is all of it) -->
<StackPanel Visibility="{PluginSettings Plugin=DiscordBridge, Path=HasIncomingCall, Converter={StaticResource BooleanToVisibilityConverter}}">
    <ContentControl x:Name="DiscordBridge_IncomingCallAvatar"/>
    <ContentControl x:Name="DiscordBridge_IncomingCall"/>
    <ContentControl x:Name="DiscordBridge_Answer"/>
    <ContentControl x:Name="DiscordBridge_Dismiss"/>   <!-- hidden unless Ringing -->
</StackPanel>

<!-- in voice on another device (a room of the open server lists you, this session is not in voice): the room, your mute / deafen there, Join here
     (the ElsewhereBanner composite is all of it) -->
<StackPanel Visibility="{PluginSettings Plugin=DiscordBridge, Path=InVoiceElsewhere, Converter={StaticResource BooleanToVisibilityConverter}}">
    <ContentControl x:Name="DiscordBridge_VoiceElsewhere"/>   <!-- "<channel> / <server>"; VoiceElsewhereMe.Muted / .Deafened for your marks -->
    <ContentControl x:Name="DiscordBridge_JoinHere"/>         <!-- Discord moves the call to this session -->
</StackPanel>

<!-- a Discord popup (its terms update, an offer) lies over the web session's hidden page and takes what the plugin presses there:
     say so and offer the web session's window, where the user closes it (the WebBlockedBanner composite is all of it) -->
<StackPanel Visibility="{PluginSettings Plugin=DiscordBridge, Path=WebBlocked, Converter={StaticResource BooleanToVisibilityConverter}}">
    <TextBlock Text="{DynamicResource LOCDiscordBridge_WebBlocked}"/>
    <ContentControl x:Name="DiscordBridge_DiscordWindow"/>    <!-- Open Discord -->
</StackPanel>

<!-- in a call: the people, Camera, Share, Leave -->
<ContentControl x:Name="DiscordBridge_VoiceUsers"/>
<ItemsControl Style="{DynamicResource DiscordBridge_RowsStyle}" Tag="VoiceUsers" ItemsSource="{Binding Users}"/>   <!-- in a channel row: who is in it -->

<!-- Share opens Discord's Screen Share dialog as a popout (ShareShown): tabs, share audio, the tiles; or place its parts yourself -->
<ContentControl x:Name="DiscordBridge_SharePopout"/>
<ContentControl x:Name="DiscordBridge_ShareWindowsTab"/> <ContentControl x:Name="DiscordBridge_ShareScreensTab"/>
<ContentControl x:Name="DiscordBridge_ShareSources"/>   <!-- the open tab's windows or screens, a grid of live tiles -->

<!-- Discord's call view whole: the videos as a grid, one focused large with the rest in a strip, the call bar, Full view -->
<ContentControl x:Name="DiscordBridge_CallView"/>
<!-- or its parts: the videos (a click focuses one, again = the grid), the strip, the Full view toggle -->
<ContentControl x:Name="DiscordBridge_VideoFeeds"/>
<ContentControl x:Name="DiscordBridge_VideoStrip"/>
<ContentControl x:Name="DiscordBridge_CallAvatars"/>   <!-- beside the videos: everyone without a camera, as avatars (HasCallAvatars) -->
<ContentControl x:Name="DiscordBridge_CallExpandIcon"/>
```

A call with video still has people without a camera (you, watching a friend's stream; the streamer beside the stream): `CallAvatars` lists them (the same `VoiceUsers` rows), filled only while the call view draws videos.
Without video `CallUsers` shows everyone. Your own row's `AvatarUrl` is the account's (`MyAvatar`) when no other source names you.

Focusing a video (`video.focus:<id>`, `FocusedVideo`, `VideoFocused`) focuses it in Discord too: Discord then draws it large, so the picture has its full detail (a grid tile is about 380 px wide).
`CallExpanded` (`video.expand`) means the call should fill the chat column; the built-in Chat composite hides the conversation then.
When Discord shows another conversation it keeps one video in a small picture-in-picture box: the one it had focused, and the next one when that ends (not whoever speaks).
That person's feed stays (`Pip` true, same `Id`, still focused), its `Kind` says stream or camera, and focusing it opens the call view again.
`PipVideo` is that feed (null while the call view is open or there is no video), `HasPip` says there is one, and `HasCallVideo` says the call view draws videos.
The built-in Chat composite draws `PipVideo` small in the chat's bottom-right corner and the call view only while `CallShown` (which uses `HasCallVideo`, not `HasVideo`).
While Discord moves between the call view and another page the feed holds its last frame.
A picture-in-picture person the plugin cannot tie to a username gets an `Id` of its own (`Username` null, `Name` = the name Discord shows).

`HasIncomingVideoCall` tells a video ring (Discord's Join Video Call); the notification's `Kind` is then `videocall`.
`HasIncomingCall`, `Ringing` and the Answer / Dismiss buttons are the call's live state.
`Voice` carries the rest (`ChannelText`, `Speaking`, `Participants`); `InVoice`, `Muted`, `Deafened`, `Sharing`, `CameraOn` are flags of their own.

Each person in `VoiceUsers` (and each occupant in a channel row) also carries your own settings for them, as Discord's right-click menu on them has them: `LocalMuted` (you muted them; nobody else hears a difference) and `Volume` (0–100: Discord Desktop's 0–200 slider halved, so 50 is its default; the web's slider runs 0–100).
Both are null until known; `Other` is false on your own row, where Discord offers neither.
The built-in lists show Mute and a User Volume slider on right-click; a row of your own uses `Do[mute]` (flips it) and `Do[volume]` (reads; a slider of your own sends `voice.uservolume:<name>|<n>`).
```xml
<TextBlock Text="&#xEC54;" FontFamily="{DynamicResource DiscordBridge_IconFont}" Foreground="{DynamicResource DiscordBridge_StatusBrush_dnd}">   <!-- muted by you -->
    <TextBlock.Style><Style TargetType="TextBlock"><Setter Property="Visibility" Value="Collapsed"/>
        <Style.Triggers><DataTrigger Binding="{Binding LocalMuted}" Value="True"><Setter Property="Visibility" Value="Visible"/></DataTrigger></Style.Triggers></Style></TextBlock.Style>
</TextBlock>
<Button Content="Mute" Command="{DynamicResource DiscordBridge_RunCommand}" CommandParameter="{Binding Do[mute]}"/>
```

`Streaming` is true while that person shares their screen (Discord's red LIVE beside the name, in a voice room you are in or not).
`Do[watch]` (`WatchCommand`) watches it as Discord does: their stream tile when the call view shows it, else their profile card's Watch Stream, which joins the room first when you are not in it; null on a person who is not live, so a button bound to it greys.
The built-in row draws a LIVE pill that runs it, and the right-click menu offers Watch Stream.
```xml
<Button Content="LIVE" Command="{DynamicResource DiscordBridge_RunCommand}" CommandParameter="{Binding Do[watch]}">
    <Button.Style><Style TargetType="Button"><Setter Property="Visibility" Value="Collapsed"/>
        <Style.Triggers><DataTrigger Binding="{Binding Streaming}" Value="True"><Setter Property="Visibility" Value="Visible"/></DataTrigger></Style.Triggers></Style></Button.Style>
</Button>
```

Live pictures are one piece, `DiscordBridge_LiveImageStyle` on an `Image`, with the item in `Tag`.
It shows a share tile's window or screen (`Tag="{Binding}"` on a `ShareSource`) a call's video (`Tag="{Binding Live}"` on a `VideoFeed`) and an inline video (`Tag="{Binding Playback.Live}"` on the attachment or embed).
The picture is captured from Discord's window (or the web session's) at the Image's own pixel size, on the GPU, and only while the Image is visible and no game runs; the last frame stays when it stops.
Nothing can be drawn into it from XAML, but anything can be drawn over it (it is an ordinary Image).

```xml
<!-- one stream, your own tile: the picture, the name, Watch Stream until Discord draws it -->
<ItemsControl ItemsSource="{PluginSettings Plugin=DiscordBridge, Path=VideoFeeds}">
    <ItemsControl.ItemTemplate>
        <DataTemplate>
            <Grid Width="640" Height="360">
                <Image Style="{DynamicResource DiscordBridge_LiveImageStyle}" Tag="{Binding Live}"/>
                <TextBlock Text="{Binding Name}" VerticalAlignment="Bottom" Margin="8"/>
                <Button x:Name="watch" Content="{DynamicResource LOCDiscordBridge_WatchStream}" CommandParameter="{Binding WatchCommand}"
                        Command="{DynamicResource DiscordBridge_RunCommand}" HorizontalAlignment="Center" VerticalAlignment="Center" Visibility="Collapsed"/>
            </Grid>
            <DataTemplate.Triggers>
                <DataTrigger Binding="{Binding Watching}" Value="False"><Setter TargetName="watch" Property="Visibility" Value="Visible"/></DataTrigger>
            </DataTemplate.Triggers>
        </DataTemplate>
    </ItemsControl.ItemTemplate>
</ItemsControl>
```

A `VideoFeed` has `Name`, `Username`, `Kind` (`stream` or `camera`, `IsStream`), `Watching` (Discord draws it; false = a stream offering Watch Stream), `Focused`, `Pip`, `FocusCommand`, `WatchCommand` and `Live`; `HasVideo` says there is any, in the call view or picture-in-picture.
A `ShareSource` has `Name`, `IsScreen`, `ExePath` (its program's icon: `DiscordBridge_ExeIconStyle` with `Tag="{Binding ExePath}"`), `HasPreview`, `Minimized` and `Starting` (picked, Discord starting it).
`voice.watch[:username]` presses Watch Stream; Discord's call view must be open (the call's DM or voice channel) for its videos to exist.

## Emoji and reactions

`DiscordBridge_React` (or a message's `ReactCommand`) starts a reaction; the next `DiscordBridge_EmojiBrowser` pick reacts, else a pick goes into the compose box at its caret.
`DiscordBridge_EmojiPopout` holds the search box, the section rail and the grid; alone: `DiscordBridge_EmojiSearchBox`, `_EmojiCategories`, `_EmojiBrowser`.
Opening the popout (`EmojiShown`) loads the emojis, so a theme's own grid bound to `EmojiBrowser` needs no `emojis.list` of its own.
A server's emoji outside it without Nitro is dimmed and refused (`Usable`).

Quick reactions: `DiscordBridge_QuickReactions` lists Discord's quick reactions whose emoji is known (`QuickReaction`: `Slot`, `Text`, `ImageUrl`, `Shortcode`, `ReactCommand` = `msg.quickreact:<slot>` on SelectedMessage, `Do[react]`).
They are learned whenever an action opens a message menu, so the list is empty (`HasQuickReactions` false) until then; a standard emoji's slot stays out until Discord's Add Reaction submenu showed it once.

Forward: `DiscordBridge_Forward` (or a message's `ForwardCommand` / `Do[forward]`) starts it (`Forwarding`) and opens `DiscordBridge_ForwardPopout` (Discord's "Forward To", visible while `ForwardShown`).
Alone: `_ForwardSearchBox` (`ForwardQuery`), `_ForwardDestinations` (`ForwardDestination`: `Name`, `Where` = username / server / parent channel, `Kind`, `IsDm`, `AvatarUrl`, `Picked`, `PickCommand` = `forward.pick:<key>`), `_ForwardTextBox` (Enter sends), `_ForwardSend` (bare `msg.forward`, greyed until `HasForwardTo`); `ForwardMessage` is the message for a preview.
The list shows DMs first, then channels and threads this account's lists and the store know; a pick only chooses, a second pick lets go.
A sent forward, `compose.cancel`, Esc or a click outside the popout closes it.

Stickers: `DiscordBridge_StickerPanel` (the composer's button beside emoji) opens `DiscordBridge_StickerPopout`, the search box and the grid; alone: `DiscordBridge_StickerSearchBox`, `_Stickers`.
A pick sends the sticker alone into the open conversation, as Discord's picker does (`Do[pick]` = `sticker.pick:<id>`); it is refused while the message box holds a draft.
A sticker (`StickerInfo`): `Id`, `Name`, `Pack`, `Description`, `Url` (APNG, GIF or a Lottie `.json`; bound through `DiscordBridge_AnimatedImageStyle` all of them move, the plugin draws Lottie; none or failed: `MediaMissing`, show its `Name`), `IsServer`, `Usable` (a server's own outside it without Nitro is dimmed and refused).

Soundboard (in voice, as Discord offers it): `DiscordBridge_SoundboardPanel` (in the VoicePanel) opens `DiscordBridge_SoundboardPopout`, the search box, the grid and `DiscordBridge_SoundboardVolume` (Discord's Soundboard Volume, 0–100); alone: `DiscordBridge_SoundSearchBox`, `_Sounds`.
A press makes Discord play the sound in the call through its own picker, never its Preview (`Do[play]` = `voice.sound:<id>`); a Nitro-locked sound is dimmed and refused.
A sound (`SoundInfo`): `Id`, `Name`, `Emoji` (message text: bind it through `DiscordBridge_RichTextStyle`), `Text` (emoji + name), `Section` (Discord's section title: Favorites and Frequently Used repeat sounds), `Locked`.
Who played one: a person in `VoiceUsers` has `Effect` while Discord's call view draws their sound or voice reaction (a few seconds), and `EffectEmoji` when the tier shows it (the web session; Discord Desktop gives the mark only, `HasEffectEmoji` false).
Discord draws these only in the call view: with another conversation open there is no mark.

GIFs: `DiscordBridge_GifPanel` (the composer's button before stickers) opens `DiscordBridge_GifPopout` on Klipy's trending GIFs, the search box over the grid; alone: `DiscordBridge_GifSearchBox`, `_Gifs` (scrolled to its end it loads more; `GifsDone` at the end).
The box asks Klipy once typing pauses, or at once on Enter.
A star on a cell: `IsFavorite` on emoji, sticker and GIF items, `FavoriteCommand` toggles it (`emoji.favorite|unfavorite`, `sticker.…`, `gif.unfavorite`; Discord's own Favorite control, shown at once); a message's one GIF has Add / Remove GIF from Favorites in its right-click actions (`gif.favorite:<message id>`).
`DiscordBridge_GifSearchTab` / `_GifFavoritesTab` (`gifs.tab:search|favorites`, checked = `GifTabSearch` / `GifTabFavorites`) switch the grid to your favorite GIFs as Discord stored them; a search for other words goes back to the search (the query in the box when Favorites was chosen does not: the Search tab shows it again).
Favorites and frequently used come from Discord's own settings for the data tier's account (Discord Desktop in Desktop and Auto, the web session in Web mode), never from its UI: the emoji browser's `EmojiCategories` start with `favorites` and `recent` while they hold any, and `Stickers` starts with copies whose `Pack` is "Favorites" / "Frequently Used".
While Gifs is empty `DiscordBridge_GifsNote` (`GifsNote`) says "Loading GIFs…", "No GIFs found" or why the search failed, null otherwise; `GifsLoading` is true while a search reads (the built-in popout dims the GIFs still shown).
The featured GIFs of the last run show at once on the first open and are replaced by the live read.
The plugin searches Klipy's website itself (Discord's own GIF provider; Tenor's website when Klipy shows none), off-screen (no Discord, no key); a pick sends the GIF's klipy.com (or tenor.com) link alone, as Discord's own GIF picker does, and Discord shows the GIF (`Do[pick]` = `gif.pick:<id>`); a reply in progress takes it, the draft stays.
A GIF (`GifInfo`): `Id`, `Page` (the link sent), `Url` (the moving preview through `DiscordBridge_AnimatedImageStyle`; failed: `MediaMissing`, `MediaKind` = `Gif`), `Width`, `Height`.

Who reacted / who voted: one tab per reaction or poll answer, then that tab's people (scrolling to the end loads more).
A pill's right-click menu (View Reactions) and a poll's vote count open it.

```xml
<ContentControl x:Name="DiscordBridge_ReactorsTabs"/>   <!-- ReactorsTab: Emoji, ImageUrl, Label, Count, IsOpen, OpenCommand -->
<ContentControl x:Name="DiscordBridge_Reactors"/>       <!-- ReactorsOpenTab = the tab listed, ReactorsHeading = Reactions / Votes -->
```

## Search, find and history

The `Find…` boxes (`DiscordBridge_FindAnything`, `_FindDm`, `_FindChannel`…) filter what is known locally while you type; nothing is sent to Discord.
Their suggestions are the items themselves, drawn with their default rows; a pick runs the item's own verb.
A box of your own binds a scope: `Text="{PluginSettings Plugin=DiscordBridge, Path=FindDm.Query, Mode=TwoWay}"` and `ItemsSource="{PluginSettings Plugin=DiscordBridge, Path=FindDm.Suggestions}"`.
`DiscordBridge_ComposeSuggestions` is the compose box's @ / # / : list.
Built-in boxes draw Discord's placeholder while empty ("Find or start a conversation", "Search"…, `LOCDiscordBridge_<Name>_Hint`; `DiscordBridge_HintStyle` restyles it); a box of your own sets its own.

`DiscordBridge_SearchBox` + `_Search` search everything seen (offline too) into `DiscordBridge_SearchResults` (`Hit`: `Message.*`, `ConversationName`).
Discord shows one conversation live; `DiscordBridge_HistoryMessages` shows any other one as the local cache kept it.
`HistoryKey` (`@me/<dm>` or `<server>/<channel>`, two-way) picks the conversation; selecting a row of `HistoryConversations` sets it, and so does `history.show:<key>`.
The rows are read-only (`Stored`): every command by message id is null, so its button disables itself; Copy text and web links still work.
Scrolling to the top pages older stored rows (`history.more`, the `HistoryMore` button; `HistoryMessagesDone` once the oldest is shown).
Pending pages cannot replace a newer selection, including switching away and back to the same key. Clear immediately empties this view
and invalidates pending reads, so a late result cannot restore cleared rows.
It works without Discord running.

```xml
<DockPanel>
    <ContentControl DockPanel.Dock="Top" x:Name="DiscordBridge_HistoryConversations" MaxHeight="160"/>
    <ContentControl x:Name="DiscordBridge_HistoryMessages"/>
</DockPanel>
<Button Content="Old chat" Command="{PluginSettings Plugin=DiscordBridge, Path=Run}" CommandParameter="history.show:@me/123456789012345678"/>
```

## Styling

Keys the plugin reads when the theme defines them (application resources), each optional:

```xml
<!-- a kind of element -->
<Style x:Key="DiscordBridge_ButtonStyle" TargetType="Button"> … </Style>              <!-- also _ToggleStyle, _TextStyle (TextBlock), _TextBoxStyle, _ComboBoxStyle, _SliderStyle -->
<Style x:Key="DiscordBridge_ListStyle" TargetType="ListBox"> … </Style>               <!-- every list; drops the built-in row containers -->
<Style x:Key="DiscordBridge_ImageStyle" TargetType="Border"> … </Style>               <!-- Image elements -->
<Style x:Key="DiscordBridge_ComposeBoxStyle" TargetType="RichTextBox"> … </Style>
<Style x:Key="DiscordBridge_IconButtonStyle" TargetType="ButtonBase"> … </Style>      <!-- every <Name>Icon face -->
<Style x:Key="DiscordBridge_RowButtonStyle" TargetType="ButtonBase"> … </Style>       <!-- every <Name>Row face -->
<Style x:Key="DiscordBridge_SwitchStyle" TargetType="ToggleButton"> … </Style>        <!-- text switches (ReplyPing) -->
<Style x:Key="DiscordBridge_ContextMenuStyle" TargetType="ContextMenu"> … </Style>    <!-- the lists' right-click menu; _MenuItemStyle: Tag = the action's Key -->

<!-- one list's rows or row containers; else DiscordBridge_DefaultTemplate_<List> / _DefaultItemStyle_<List> -->
<DataTemplate x:Key="DiscordBridge_Template_Dms"> … </DataTemplate>
<Style x:Key="DiscordBridge_ItemStyle_Dms" TargetType="ListBoxItem"> … </Style>

<!-- tints over your theme, presence colors, the icon font -->
<SolidColorBrush x:Key="DiscordBridge_RowHoverBrush" Color="#20FFFFFF"/>
<SolidColorBrush x:Key="DiscordBridge_MentionBrush" Color="#F23F43"/>
<SolidColorBrush x:Key="DiscordBridge_LinkBrush" Color="#00A8FC"/>
<Style x:Key="DiscordBridge_MentionStyle" TargetType="Inline"> … </Style>              <!-- @user, @role, #channel chips in every Discord text -->
<Style x:Key="DiscordBridge_CodeStyle" TargetType="Inline"> … </Style>                 <!-- also _SubtextStyle, _SpoilerStyle, _TimestampStyle, _MarkdownMarkerStyle (ComposeBox) -->
<Style x:Key="DiscordBridge_QuoteStyle" TargetType="Border"> … </Style>                <!-- also _CodeBlockStyle (Border), _CodeBlockTextStyle (TextBlock) -->
<SolidColorBrush x:Key="DiscordBridge_SpoilerBrush" Color="#1E1F22"/>         <!-- also _SpoilerRevealedBrush, _CodeBackBrush, _QuoteBarBrush, _TimestampBackBrush -->
<SolidColorBrush x:Key="DiscordBridge_StatusBrush_online" Color="#23A55A"/>   <!-- also _idle, _dnd, _offline, _streaming, _invisible (yours) -->
<FontFamily x:Key="DiscordBridge_IconFont">Segoe MDL2 Assets</FontFamily>     <!-- each element's glyph: DiscordBridge_Glyph_<Element> -->
```

Any key of `Themes\` restyles the built-in view as well (`DiscordBridge_PopoutStyle`, `_BadgeStyle`, `_DefaultTemplate_Dms`, `_Composite_UserPanel`…); `ELEMENTS.md` → Theme resources lists every key with its default.

The plugin's logo and icon for a theme's own Discord button or page are in the repository's `BrandingPackage/` (SVG and PNG: the gradient
mark, one-color marks in blurple, navy and white, horizontal and stacked logos); copy the file into the theme.

Plugin strings, in the user's language:

```xml
<TextBlock Text="{DynamicResource LOCDiscordBridge_Members}"/>        <!-- an element's text -->
<TextBlock Text="{DynamicResource LOCDiscordBridge_Call_Long}"/>       <!-- Discord's own phrase -->
<TextBlock Text="{DynamicResource LOCDiscordBridge_Status_online}"/>
```

## Fullscreen

The D-pad walks the elements and A presses them, so no controller code is needed.
Give lists a height, put `DiscordBridge_SelectedActions` near them (there is no right-click on a controller), and keep `DiscordBridge_Panel` (the web login view) collapsed.

## Windows the plugin creates

Every window is a WPF `Window`, so its class name is WPF's `HwndWrapper[<process>;;<guid>]` and changes on every run; match the title.

| Title | What | Where |
|---|---|---|
| `DiscordBridge (offscreen host)` | the Discord web session (WebView2) | off-screen at -32000,-32000; tool window: no taskbar button, not in Alt-Tab |
| `DiscordBridge (player)` | the inline video player (WebView2) | off-screen at -32000,-32000; tool window, never activates |
| `DiscordBridge video` | video fullscreen | on Playnite's monitor, only while a video is fullscreen |
| `Discord` | the login / Open Discord window | on screen, only while open |

Discord Desktop's own window (`Discord.exe`, title "Discord") is not the plugin's, but while the plugin parks it, it is an invisible
one-pixel column on the right edge of the rightmost monitor.
