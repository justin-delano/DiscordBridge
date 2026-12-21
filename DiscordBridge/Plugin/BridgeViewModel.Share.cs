using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    /// <summary>
    /// The share picker as Discord's dialog: a popout (`ShareShown`) with Applications / Screens tabs (`share.tab`) of live thumbnails. It opens
    /// at once with the windows Windows reports (<see cref="ShareWindows.Local"/>), then shows the list Discord's picker holds (desktop dialog /
    /// the web session's Chromium picker), whose entries are the ones a pick can press. A pick marks its tile `Starting` and `Sharing` at once.
    /// </summary>
    public sealed partial class BridgeViewModel
    {
        private List<ShareSource> _shareAll = new List<ShareSource>();
        private string _shareTab = "windows";
        public bool ShareTabWindows => _shareTab == "windows";
        public bool ShareTabScreens => _shareTab == "screens";

        /// <summary>share.tab:&lt;windows|screens&gt; — our state: which of the picker's sources ShareSources shows.</summary>
        private void ShareTab(string tab)
        {
            _shareTab = tab == "screens" ? "screens" : "windows"; N(nameof(ShareTabWindows)); N(nameof(ShareTabScreens));
            ShowShareTab();
        }
        /// <summary>ShareSources = the open tab's sources, in place: a source that stays keeps its row (its thumbnail keeps running).</summary>
        private void ShowShareTab()
        {
            var want = _shareAll.Where(s => s.IsScreen == ShareTabScreens).ToList();
            for (var i = ShareSources.Count - 1; i >= 0; i--) if (!want.Contains(ShareSources[i])) ShareSources.RemoveAt(i);
            for (var i = 0; i < want.Count; i++)
            {
                var at = ShareSources.IndexOf(want[i]);
                if (at < 0) ShareSources.Insert(i, want[i]); else if (at != i) ShareSources.Move(at, i);
            }
        }
        /// <summary>A new list over the shown one: an entry with the same id keeps its instance (name, window and icon refreshed).</summary>
        private void SetShare(List<ShareSource> list)
        {
            var old = _shareAll.ToDictionary(s => s.Id);
            _shareAll = list.Select(s =>
            {
                if (!old.TryGetValue(s.Id, out var o)) return s;
                if (o.Name == s.Name && o.Hwnd == s.Hwnd && o.Monitor == s.Monitor && o.Minimized == s.Minimized) return o;
                return s;   // a changed window: a new row (its thumbnail restarts on the new window)
            }).ToList();
            ShowShareTab();
        }
        private void ClearShare() { _shareAll = new List<ShareSource>(); ShareSources.Clear(); ShowPanel("share", false); }

        /// <summary>voice.share without an id: the popout with Windows' list at once, then Discord's (null = the picker cannot open: closed again).</summary>
        private async Task ShareOpenAsync(IDiscordBackend b)
        {
            if (!ShareShown) { _shareTab = "windows"; N(nameof(ShareTabWindows)); N(nameof(ShareTabScreens)); }
            SetShare(ShareWindows.Local(n => F("LOCDiscordBridge_ShareScreenFormat", n)));
            ShowPanel("share", true);
            var list = await b.ShareSourcesAsync();
            if (list == null) { ClearShare(); Status = Failed(L("LOCDiscordBridge_Msg_SharePickerFailed")); return; }   // the picker did not open (read "unsupported" in a user's log)
            SetShare(await Task.Run(() => ShareWindows.Attach(list)));
            Status = list.Count == 0 ? Failed(L("LOCDiscordBridge_Msg_ShareNoSources")) : F("LOCDiscordBridge_Msg_ShareChoose", list.Count);
        }

        /// <summary>voice.share:&lt;id&gt;: the tile shows Starting and Sharing turns on at once (held against polls 3 s); refused → both undone, the popout stays.</summary>
        private async Task SharePickAsync(IDiscordBackend b, string id)
        {
            var src = _shareAll.FirstOrDefault(s => s.Id == id);
            if (src != null) src.Starting = true;
            var was = Voice.Sharing; var v = Voice.With(); v.Sharing = true; Voice = v; Hold();
            if (!await b.ShareAsync(id, ShareAudio))
            {
                if (src != null) src.Starting = false;
                v = Voice.With(); v.Sharing = was; Voice = v; Hold();
                Status = Failed(F("LOCDiscordBridge_Msg_ShareFailed", src?.Name ?? id)); return;
            }
            ClearShare(); Status = L("LOCDiscordBridge_Msg_SharingStarted");
            var _ = FirstVideosAsync(b);
        }

        /// <summary>A stream just started: its tile read as soon as Discord draws it (every 0.3 s, ≤ 6 s) instead of at the next voice poll
        /// (≥ 2 s in a call); the 0.4 s follow takes over once a video shows.</summary>
        private async Task FirstVideosAsync(IDiscordBackend b)
        {
            var had = VideoFeeds.Count;
            for (var end = DateTime.UtcNow.AddSeconds(6); DateTime.UtcNow < end && VideoFeeds.Count <= had && Voice.Connected;)
            {
                await Task.Delay(300);
                if (_running != null || _driving) continue;
                try { var read = await b.VideosAsync(); if (read != null && read.Count > had && Voice.Connected) { Voice.Videos = read; UpdateVideoFeeds(read); } }
                catch (Exception ex) { Logger.Info("[video] first read: " + ex.Message); return; }
            }
        }

        /// <summary>voice.sharecancel: the popout closes at once; Discord's picker after.</summary>
        private async Task ShareCancelAsync(IDiscordBackend b)
        {
            ClearShare();
            Status = await b.CancelShareAsync() ? L("LOCDiscordBridge_Msg_ShareCanceled") : Failed(L("LOCDiscordBridge_Msg_ShareCancelFailed"));
        }
    }
}
