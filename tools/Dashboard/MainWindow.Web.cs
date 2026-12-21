using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace DiscordBridge.Dashboard
{
    /// <summary>The web session's tabs: Session, Data, Friends, Composer.</summary>
    public partial class MainWindow
    {
        // ---------------- Session ----------------

        private void Home_Click(object s, RoutedEventArgs e) => _host.Navigate(DiscordHost.Home);
        private void Reload_Click(object s, RoutedEventArgs e) => _host.Reload();
        private void DevTools_Click(object s, RoutedEventArgs e) => _host.OpenDevTools();
        private async void CheckLogin_Click(object s, RoutedEventArgs e) => await Timed("login", () => _reader.IsLoggedInAsync(true));
        private void HideView_Changed(object s, RoutedEventArgs e) => _host.SetVisible(HideView.IsChecked != true);
        private void Park_Changed(object s, RoutedEventArgs e)
        {
            if (ParkOffscreen.IsChecked == true) _host.AttachOffscreen(); else _host.AttachTo(WebHost);
        }
        private void AutoPoll_Changed(object s, RoutedEventArgs e) { if (AutoPoll.IsChecked == true) _poll.Start(); else _poll.Stop(); }

        // ---------------- Data ----------------

        private async void Servers_Click(object s, RoutedEventArgs e) => ServersList.ItemsSource = await Timed("servers", () => _reader.GetServersAsync(true));
        // ----- paged lists: "⟳" = restart + first page, "more" = next page -----
        private async void Dms_Click(object s, RoutedEventArgs e)
        {
            if (!await _reader.IsHomeAsync()) { await _actions.GoHomeAsync(G()); await _host.RenderedAsync(); }   // DM list only exists in the Home section
            _dmPager = _reader.NewDmPager(); await DmsMore_Click(s, e);
        }
        private async Task DmsMore_Click(object s, RoutedEventArgs e)
        {
            if (_dmPager == null) _dmPager = _reader.NewDmPager();
            await Timed("dms page", () => _reader.NextPageAsync(_dmPager));
            DmsList.ItemsSource = _dmPager.All.ToList();
            Status($"dms: {_dmPager.All.Count} rows, page {_dmPager.Pages}{(_dmPager.Done ? " — done" : " — press 'more' for the next page")}");
        }
        private async void DmsMoreBtn_Click(object s, RoutedEventArgs e) => await DmsMore_Click(s, e);

        private async void Members_Click(object s, RoutedEventArgs e)
        {
            _memPager = _reader.NewMemberPager();
            await _reader.EnsureMemberListAsync(true);
            await MembersMore_Click(s, e);
            if (_memPager.All.Count == 0) Status("members: 0 — " + await _reader.MembersDiagAsync() + "  (widen the webview ≥1200px or learn the Member List button)");
        }
        private async Task MembersMore_Click(object s, RoutedEventArgs e)
        {
            if (_memPager == null) _memPager = _reader.NewMemberPager();
            await Timed("members page", () => _reader.NextPageAsync(_memPager));
            MembersList.ItemsSource = _memPager.All.ToList();
            Status($"members: {_memPager.All.Count} rows, page {_memPager.Pages}{(_memPager.Done ? " — done" : " — press 'more'")}");
        }
        private async void MembersMoreBtn_Click(object s, RoutedEventArgs e) => await MembersMore_Click(s, e);

        private void ShowMessages() { MessagesList.ItemsSource = null; MessagesList.ItemsSource = _msgs.All.ToList(); }
        private async void Messages_Click(object s, RoutedEventArgs e)
        {
            _msgs = _reader.NewMessagePager();
            await Timed("messages (rendered)", () => _reader.ReadMessagesAsync(_msgs));
            ShowMessages();
        }
        private async void Older_Click(object s, RoutedEventArgs e)
        {
            var fresh = await Timed("older page", () => _reader.OlderMessagesAsync(_msgs));
            ShowMessages();
            Status($"older: +{fresh?.Count ?? 0}, total {_msgs.All.Count}{(_msgs.Exhausted ? " — start of history" : " — press again for the next page")}");
        }

        private async void Channels_Click(object s, RoutedEventArgs e)
        {
            var sel = ServersList.SelectedItem as ServerInfo;
            var servers = ServersList.ItemsSource as IEnumerable<ServerInfo>;
            var guild = sel?.Id ?? _openGuild ?? servers?.FirstOrDefault(x => x.Selected)?.Id;
            if (guild == null) { Status("select or open a server first"); return; }
            _chPager = _reader.NewChannelPager(guild);
            await ChannelsMore_Click(s, e);
        }
        private async Task ChannelsMore_Click(object s, RoutedEventArgs e)
        {
            if (_chPager == null) { Status("open a server first"); return; }
            await Timed("channels page", () => _reader.NextPageAsync(_chPager));
            ChannelsList.ItemsSource = _chPager.All.ToList();
            Status($"channels: {_chPager.All.Count} rows, page {_chPager.Pages}{(_chPager.Done ? " — done" : " — press 'more'")}");
        }
        private async void ChannelsMoreBtn_Click(object s, RoutedEventArgs e) => await ChannelsMore_Click(s, e);

        private async void Servers_Open(object s, MouseButtonEventArgs e)
        {
            var sv = ServersList.SelectedItem as ServerInfo; if (sv == null) return;
            await _actions.OpenGuildAsync(G(), sv.Id);
            _openGuild = sv.Id;
            await _host.RenderedAsync();
            Channels_Click(s, null);
        }

        private DiscordReader.ListPager<PostInfo> _postPager;
        private async void Channels_Open(object s, MouseButtonEventArgs e)
        {
            var ch = ChannelsList.SelectedItem as ChannelInfo; if (ch == null) return;
            if (ch.IsVoice) { await _actions.JoinVoiceChannelAsync(G(), ch); return; }
            await _actions.OpenChannelAsync(G(), ch.GuildId, ch.Id); await _host.RenderedAsync();
            if (ch.IsForum) { _postPager = _reader.NewPostPager(ch.GuildId, ch.Id); await PostsMore_Click(s, null); }
            else Messages_Click(s, null);
        }
        private async Task PostsMore_Click(object s, RoutedEventArgs e)
        {
            if (_postPager == null) { Status("open a forum channel first (double-click a ▤ channel)"); return; }
            await Timed("posts page", () => _reader.NextPageAsync(_postPager));
            PostsList.ItemsSource = _postPager.All.ToList();
            Status($"posts: {_postPager.All.Count}, page {_postPager.Pages}{(_postPager.Done ? " — done" : " — press 'more'")}  (0 = selectors need a look: Console → dump main links)");
        }
        private async void PostsMoreBtn_Click(object s, RoutedEventArgs e) => await PostsMore_Click(s, e);
        private async void Posts_Open(object s, MouseButtonEventArgs e)
        {
            var p = PostsList.SelectedItem as PostInfo; if (p == null) return;
            await _actions.OpenPostAsync(G(), p.GuildId, p.Id); await _host.RenderedAsync(); Messages_Click(s, null);
        }
        private async void LearnKinds_Click(object s, RoutedEventArgs e)
        {
            var r = await Timed("learn channel kinds", () => _reader.LearnChannelKindsAsync());
            ProbeList.ItemsSource = r; SelectorsJson.Text = _selectors.ToJson();
            Status("channel kinds learned from the open server's sidebar — repeat on a server with forum/announcement/stage channels and a visible thread, then Save");
        }

        private async void Dms_Open(object s, MouseButtonEventArgs e)
        {
            var dm = DmsList.SelectedItem as DmInfo; if (dm == null) return;
            await _actions.OpenDmAsync(G(), dm.Id);
            await _host.RenderedAsync();
            Messages_Click(s, null);
        }

        // ---------------- Friends ----------------
        private DiscordReader.ListPager<FriendInfo> _friendPager;
        private async Task FriendsTab(DiscordBridge.FriendsTab tab)
        {
            await _actions.OpenFriendsAsync(G(), tab);
            _friendPager = _reader.NewFriendPager();
            await FriendsMoreAsync();
        }
        private async void FriendsOnline_Click(object s, RoutedEventArgs e) => await FriendsTab(DiscordBridge.FriendsTab.Online);
        private async void FriendsAll_Click(object s, RoutedEventArgs e) => await FriendsTab(DiscordBridge.FriendsTab.All);
        private async void FriendsPending_Click(object s, RoutedEventArgs e) => await FriendsTab(DiscordBridge.FriendsTab.Pending);
        private async void FriendsMore_Click(object s, RoutedEventArgs e) => await FriendsMoreAsync();
        private async Task FriendsMoreAsync()
        {
            if (_friendPager == null) { Status("pick a tab first"); return; }
            await Timed("friends page", () => _reader.NextPageAsync(_friendPager));
            FriendsList.ItemsSource = _friendPager.All.ToList();
            FriendsText.Text = $"{_friendPager.All.Count} friends ({_friendPager.All.Count(f => f.IsOnline)} online), page {_friendPager.Pages}{(_friendPager.Done ? " — done" : "")}";
            if (_friendPager.All.Count == 0) Status("friends: 0 — Console: [...document.querySelectorAll('[data-list-id]')].map(e=>e.getAttribute('data-list-id'))");
        }
        private async void Friends_Open(object s, MouseButtonEventArgs e)
        {
            var f = FriendsList.SelectedItem as FriendInfo; if (f == null) return;
            await _actions.OpenFriendDmAsync(G(), f.Id); await _host.RenderedAsync(); Messages_Click(s, null);
        }

        // ---------------- Composer ----------------

        private async void SendTrusted_Click(object s, RoutedEventArgs e) => SendResult.Text = await _actions.SendMessageAsync(G(), ComposeText.Text);

        private string SelectedMessageId() => (MessagesList.SelectedItem as MessageInfo)?.Id;
        private async void Reply_Click(object s, RoutedEventArgs e)
        {
            var id = SelectedMessageId(); if (id == null) { Status("select a message in Data → Messages"); return; }
            SendResult.Text = await _actions.ReplyAsync(G(), id, ComposeText.Text);
        }
        private async void React_Click(object s, RoutedEventArgs e)
        {
            var id = SelectedMessageId(); if (id == null) { Status("select a message in Data → Messages"); return; }
            SendResult.Text = await _actions.ReactAsync(G(), id, ReactText.Text);
            await _host.RenderedAsync(); Messages_Click(s, e);
        }
        private async void Pins_Click(object s, RoutedEventArgs e)
        {
            if (!await _actions.OpenPinsAsync(G())) { Status("pins icon not learned/visible (LEARN with a channel open)"); return; }
            System.Collections.Generic.List<MessageInfo> pins = null;
            await Wait.UntilAsync(async () => (pins = await Timed("pinned", () => _reader.GetPinnedAsync())) != null, 2000);
            PinsList.ItemsSource = pins;
            await _actions.ClosePopupAsync();
            if (pins == null) Status("pins popout not found — Console: [...document.querySelectorAll('[role=dialog],[class*=popout]')].map(e=>e.className)");
        }
        private async void Edit_Click(object s, RoutedEventArgs e)
        {
            var id = SelectedMessageId(); if (id == null) { Status("select one of YOUR messages in Data → Messages"); return; }
            SendResult.Text = await _actions.EditMessageAsync(G(), id, ComposeText.Text); await _host.RenderedAsync(); Messages_Click(s, e);
        }
        private async void Delete_Click(object s, RoutedEventArgs e)
        {
            var id = SelectedMessageId(); if (id == null) { Status("select one of YOUR messages in Data → Messages"); return; }
            if (MessageBox.Show("Delete message " + id + "? This cannot be undone.", "Confirm", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            SendResult.Text = await _actions.DeleteMessageAsync(G(), id); await _host.RenderedAsync(); Messages_Click(s, e);
        }
        private async void MarkRead_Click(object s, RoutedEventArgs e) { await _actions.MarkReadAsync(G(), false); Status("marked channel read (Escape)"); }
        private async void Health_Click(object s, RoutedEventArgs e) { var h = await Timed("health", () => _reader.HealthAsync()); Status("health: " + h); }
        private async void StartDm_Click(object s, RoutedEventArgs e)
        {
            SendResult.Text = await _actions.StartDmAsync(G(), DmUser.Text);
            await _host.RenderedAsync(); Messages_Click(s, e);
        }

        private async void ComposerState_Click(object s, RoutedEventArgs e)
        {
            var cs = await Timed("composer", () => _reader.GetComposerStateAsync(true));
            ComposerStateText.Text = cs?.ToString() ?? "?";
        }
    }
}
