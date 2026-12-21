using System.Collections.Generic;
using System.Collections.ObjectModel;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    /// <summary>
    /// A stored, read-only view of any conversation (HistoryMessages): Discord shows one conversation live, every other one exists only as
    /// discord_cache.db kept it. Independent of the open conversation; the open one shows its stored rows here too.
    /// </summary>
    public sealed partial class BridgeViewModel
    {
        private const int HistoryPage = 100;
        public ObservableCollection<MessageInfo> HistoryMessages { get; } = new ObservableCollection<MessageInfo>();

        private string _historyKey;
        private long _historyGeneration;
        private bool _clearingHistory;
        internal Func<string, int, string, Task<List<MessageInfo>>> HistoryReader { get; set; }
        /// <summary>The conversation HistoryMessages shows: `@me/&lt;dm&gt;` or `&lt;g&gt;/&lt;c&gt;`. history.show and SelectedConversation set it.</summary>
        public string HistoryKey
        {
            get { return _historyKey; }
            set { if (_historyKey == value || _stopping) return; _historyKey = value; _historyGeneration++; N(); _historyLoad = _clearingHistory ? Task.CompletedTask : Work(ShowHistoryAsync); }
        }
        private Task _historyLoad = Task.CompletedTask;

        private bool _historyMessagesDone = true;
        /// <summary>HistoryMessages holds the oldest stored row of HistoryKey: history.more has nothing older.</summary>
        public bool HistoryMessagesDone { get { return _historyMessagesDone; } private set { if (_historyMessagesDone == value) return; _historyMessagesDone = value; N(); } }

        /// <summary>history.show[:key] / history.more: the store only, so never queued behind a command that waits on Discord.</summary>
        private async Task HistoryAsync(string verb, string arg)
        {
            if (_clearingHistory) return;
            if (_cache == null) { Status = Unsupported(L("LOCDiscordBridge_Msg_HistoryDisabled")); return; }
            if (verb == "history.more") { await _historyLoad; await MoreHistoryAsync(); return; }
            var key = arg != "" ? arg : _historyKey ?? SelectedConversation?.Id;
            if (key == null) return;   // nothing chosen yet: an empty view, as a list shown before any pick
            if (key == _historyKey) { _historyGeneration++; _historyLoad = ShowHistoryAsync(); }
            else HistoryKey = key;
            await _historyLoad;
        }

        private async Task ShowHistoryAsync()
        {
            var key = _historyKey; var generation = _historyGeneration;
            var rows = key == null || _cache == null ? new List<MessageInfo>() : await ReadHistoryAsync(key, null);
            if (!HistoryCurrent(key, generation)) return;
            foreach (var m in rows) m.Stored = true;
            Prepare(rows, key); HistoryMessagesDone = rows.Count < HistoryPage;
            ShowHistory(rows);
        }

        private async Task MoreHistoryAsync()
        {
            var key = _historyKey; var generation = _historyGeneration; var oldest = HistoryMessages.FirstOrDefault()?.Id;
            if (key == null || oldest == null || HistoryMessagesDone) return;
            var rows = await ReadHistoryAsync(key, oldest);
            if (!HistoryCurrent(key, generation) || HistoryMessages.FirstOrDefault()?.Id != oldest) return;
            foreach (var m in rows) m.Stored = true;
            Prepare(rows, key); HistoryMessagesDone = rows.Count < HistoryPage;
            ShowHistory(rows.Concat(HistoryMessages).ToList());
        }

        private void ShowHistory(List<MessageInfo> rows)
        {
            Group(rows);   // before Sync: its comparison sees the avatars a run lends
            Sync(HistoryMessages, rows, m => m.Id);
            Group(HistoryMessages);   // kept instances whose run changed: ShowHeader raises in place
        }

        private Task<List<MessageInfo>> ReadHistoryAsync(string key, string before) => HistoryReader != null ? HistoryReader(key, HistoryPage, before) : Task.Run(() => _cache.Recent(key, HistoryPage, before));
        private bool HistoryCurrent(string key, long generation) => !_stopping && !_clearingHistory && key == _historyKey && generation == _historyGeneration;
        private void ClearHistoryView() { _historyGeneration++; HistoryMessages.Clear(); HistoryMessagesDone = true; }

        private async Task ClearHistoryAsync()
        {
            _clearingHistory = true; ClearHistoryView();
            try
            {
                await CacheWrites;
                await Task.Run(() => _cache?.Clear());
                SearchResults.Clear(); HistoryConversations.Clear(); UpdateHistoryStats();
                Status = L("LOCDiscordBridge_Msg_HistoryCleared");
            }
            finally { ClearHistoryView(); _clearingHistory = false; }
        }
    }
}
