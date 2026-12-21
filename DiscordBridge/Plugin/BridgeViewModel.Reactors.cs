using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;

namespace DiscordBridge
{
    /// <summary>
    /// One tab of the who-reacted popout, as Discord's Reactions modal / voters dialog has them: a reaction of the message (Emoji, ImageUrl, Count)
    /// or a poll answer (IsAnswer: Emoji = the answer's text, ImageUrl its emoji, Count its votes). IsOpen = the tab Reactors lists.
    /// </summary>
    public sealed class ReactorsTab : INotifyPropertyChanged
    {
        /// <summary>The reaction's emoji, or "#n" for answer n.</summary>
        public string Key { get; set; }
        public string Emoji { get; set; }
        public bool IsAnswer { get; set; }
        /// <summary>The emoji's image: the message's own (its pill, the web modal's), else Twemoji / the one stored custom emoji of that name; set
        /// again whenever the message's row or the known emojis change, so a custom emoji learned later replaces its :name: text.</summary>
        public string ImageUrl { get { return _image; } set { if (_image == value) return; _image = value; Changed(nameof(ImageUrl)); Changed(nameof(Label)); } }
        /// <summary>The text beside the image: an answer's text, a reaction's emoji only when it has no image.</summary>
        public string Label => IsAnswer || string.IsNullOrEmpty(ImageUrl) ? Emoji : null;
        private int? _count; private bool _open; private string _image;
        public int? Count { get { return _count; } set { if (_count == value) return; _count = value; Changed(nameof(Count)); } }
        public bool IsOpen { get { return _open; } set { if (_open == value) return; _open = value; Changed(nameof(IsOpen)); } }
        /// <summary>Lists this tab's people: the reaction's ReactorsCommand, the answer's VotersCommand.</summary>
        public string OpenCommand { get; set; }
        public event PropertyChangedEventHandler PropertyChanged;
        private void Changed(string p) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
        public override string ToString() => Emoji + (Count != null ? " " + Count : "");
    }

    /// <summary>
    /// The who-reacted popout's state: the message (`_reactorsOf`), the answer (`_votersOf`, 0 = reactions), the open tab (`_reactorsTab`) and what
    /// the shown message's counts were at the last first-page read (`_reactorsRead`). A first page asked again for the same tab with the same counts
    /// (the popout's own load, a selection, a tab pressed twice) is not asked of Discord: its modal would say the same.
    /// </summary>
    public sealed partial class BridgeViewModel
    {
        /// <summary>The tabs of the message Reactors lists: its reactions, or its poll's answers while ReactorsVoters.</summary>
        public ObservableCollection<ReactorsTab> ReactorsTabs { get; } = new ObservableCollection<ReactorsTab>();
        private string _reactorsTab, _tabsOf;
        private int _reactorsAsk;   // one per first-page read: a page that arrives after another read started is dropped

        private MessageInfo ShownMessage(string id) => id == null ? null : Messages.FirstOrDefault(m => m.Id == id) ?? Pinned.FirstOrDefault(m => m.Id == id);

        /// <summary>What a first-page read depends on: the message's reaction and vote counts as shown.</summary>
        private static string CountsOf(MessageInfo m) => m == null ? "" : string.Join(",", m.Reactions.Select(x => x.Emoji + x.Count))
            + "|" + (m.Poll == null ? "" : string.Join(",", m.Poll.Answers.Select(a => a.Votes)) + "/" + m.Poll.TotalVotes);

        /// <summary>The tab a read asks for: answer n, the reaction `emoji` (null = the message's first, as Discord's modal opens).</summary>
        private string TabKey(string mid, int answer, string emoji, MessageInfo shown)
        {
            if (answer > 0) return "#" + answer;
            if (emoji != null) return emoji;   // an identity (Emoji.Identity), as the tabs and the pills' ReactorsCommand carry it
            return shown?.Reactions.Select(x => x.Identity).FirstOrDefault() ?? (_tabsOf == mid ? ReactorsTabs.FirstOrDefault()?.Key : null);
        }

        /// <summary>Reactors already lists this tab and the shown counts did not change since (a message scrolled away keeps what was read).</summary>
        private bool ReactorsKept(string mid, int answer, string emoji, MessageInfo shown) =>
            _reactorsRead != null && Reactors.Count > 0 && mid == _reactorsOf && answer == _votersOf
            && (shown == null || CountsOf(shown) == _reactorsRead) && TabKey(mid, answer, emoji, shown) == _reactorsTab;

        /// <summary>A first-page read starts: the popout switches to this message and tab.</summary>
        private void ReactorsFor(string mid, int answer, string tab)
        {
            _reactorsAsk++; Reactors.Clear(); _reactorsOf = mid; VotersOf(answer); ReactorsDone = true; _reactorsRead = _reactorsFailed = null; _reactorsTab = tab;
            SyncReactorsTabs();
        }

        /// <summary>The tabs from the shown message (in place: an unchanged tab keeps its instance); a message scrolled away keeps its tabs.</summary>
        private void SyncReactorsTabs()
        {
            var m = ShownMessage(_reactorsOf);
            if (m == null) { if (_tabsOf != _reactorsOf) { ReactorsTabs.Clear(); _tabsOf = null; } MarkTabs(); return; }
            var want = _votersOf > 0 && m.Poll != null
                ? m.Poll.Answers.Select(a => new ReactorsTab { Key = "#" + a.Index, Emoji = a.Text, ImageUrl = a.EmojiUrl, Count = a.Votes, IsAnswer = true, OpenCommand = "poll.voters:" + m.Id + "|" + a.Index }).ToList()
                : m.Reactions.Select(x => new ReactorsTab { Key = x.Identity, Emoji = x.Emoji, ImageUrl = TabImage(x.Identity, x.Emoji, x.ImageByName ? null : x.ImageUrl), Count = x.Count, OpenCommand = x.ReactorsCommand }).ToList();
            if (_tabsOf == m.Id && ReactorsTabs.Select(t => t.Key).SequenceEqual(want.Select(t => t.Key)))
                for (var i = 0; i < want.Count; i++) { ReactorsTabs[i].Count = want[i].Count; ReactorsTabs[i].ImageUrl = want[i].ImageUrl ?? ReactorsTabs[i].ImageUrl; }
            else { ReactorsTabs.Clear(); foreach (var t in want) ReactorsTabs.Add(t); }
            _tabsOf = m.Id; MarkTabs();
        }
        /// <summary>A reaction's image: its pill's, else the open tab's from the modal (web: a custom emoji's URL), else by name.</summary>
        private string TabImage(string key, string emoji, string pill) =>
            !string.IsNullOrEmpty(pill) ? pill
            : _votersOf == 0 && key == _reactorsTab && Reactors.FirstOrDefault(r => Emoji.CustomId(r.EmojiUrl, out _) != null)?.EmojiUrl is string modal ? modal
            : Emoji.ImageOf(emoji, CustomEmoji);
        private void MarkTabs()
        {
            foreach (var t in ReactorsTabs) t.IsOpen = t.Key == _reactorsTab;
            N(nameof(ReactorsOpenTab));
        }
        /// <summary>The tab Reactors lists (its ImageUrl / Label / Count for a header), null before a read.</summary>
        public ReactorsTab ReactorsOpenTab => ReactorsTabs.FirstOrDefault(t => t.IsOpen);

        /// <summary>The known emojis changed (the browser's server emojis read): names resolve again, the tabs take their images.</summary>
        private void EmojisKnown() { _customEmoji.Clear(); if (_reactorsOf != null) SyncReactorsTabs(); }

        /// <summary>A poll swapped the listed message's row (new counts, a reaction added): the tabs follow.</summary>
        private void ReactorsTabsFollow(NotifyCollectionChangedEventArgs e)
        {
            if (_reactorsOf == null || e.NewItems == null || !e.NewItems.OfType<MessageInfo>().Any(m => m.Id == _reactorsOf)) return;
            SyncReactorsTabs();
        }
    }
}
