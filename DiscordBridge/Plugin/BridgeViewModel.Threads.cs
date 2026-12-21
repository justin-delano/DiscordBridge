using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>
    /// Threads of a text channel: the box under a message (`MessageInfo.Thread`, `thread.open:&lt;mid&gt;`) and Discord's Threads popout (`Threads`,
    /// `threads.list|more`, `thread.pick:&lt;name&gt;`). Both press Discord's own controls and end in its full view of the thread, then open it like a
    /// channel: the header names it under its parent, the store keeps it (name, parent) for history and later opens.
    /// </summary>
    public sealed partial class BridgeViewModel
    {
        /// <summary>The open channel's threads as Discord's Threads popout lists them (Kind=thread, IsListed, CategoryName = its section); read when
        /// shown (panel.threads), paged at its end (threads.more).</summary>
        public ObservableCollection<ChannelInfo> Threads { get; } = new ObservableCollection<ChannelInfo>();
        public bool ThreadsShown => _panels.Contains("threads");
        public string ThreadsPanelLabel => L(ThreadsShown ? "LOCDiscordBridge_ThreadsPanelOff" : "LOCDiscordBridge_ThreadsPanelOn");
        private int _threadPages;
        private string _threadsOf;   // the conversation Threads lists
        /// <summary>Threads opened this run that no list holds: the header's row (name, parent).</summary>
        private readonly Dictionary<string, ChannelInfo> _openedThreads = new Dictionary<string, ChannelInfo>();
        private static readonly Regex ThreadPath = new Regex(@"^/channels/(\d+)/(\d+)$");
        /// <summary>A thread no list holds: opened this run, else the store's thread row (read once per id, a miss too).</summary>
        private ChannelInfo StoredThread(string id)
        {
            if (_openedThreads.TryGetValue(id, out var t)) return t;
            var r = _cache?.Channel(id);
            t = r?.Kind == "thread" ? new ChannelInfo { Id = id, GuildId = r.Guild, Name = r.Name, Kind = "thread", ParentId = r.ParentId } : null;
            _openedThreads[id] = t; return t;
        }

        private async Task<bool> DispatchThreadsAsync(Cmd cmd)
        {
            var b = cmd.B(); var verb = cmd.Verb; var arg = cmd.Arg;
            async Task<bool> can() { var ok = await cmd.Can(Caps.Threads); b = cmd.B(); return ok; }
            switch (verb)
            {
                case "thread.open":
                    {   // the box under a message: Discord's side panel, then its full view
                        var m = Messages.FirstOrDefault(x => x.Id == arg);
                        if (m?.Thread == null) { Status = NotFound("Thread", arg); break; }
                        if (!await can()) break;
                        var parent = SnowflakeChannel(OpenConversation);
                        await ThreadOpenedAsync(b, await b.OpenThreadAsync(arg), m.Thread.Name, parent, arg, m.Thread);
                        break;
                    }
                case "thread.pick":
                    {   // a row of Discord's Threads popout, by its exact name
                        if (string.IsNullOrEmpty(arg)) { Status = NotFound("Thread", arg); break; }
                        if (!await can()) break;
                        var parent = SnowflakeChannel(OpenConversation);
                        ShowPanel("threads", false);
                        await ThreadOpenedAsync(b, await b.OpenListedThreadAsync(arg, _threadPages), arg, parent, arg);
                        break;
                    }
                case "threads.list":
                case "threads.more":
                    {
                        var key = OpenConversation;
                        if (key == null || key.StartsWith("@me/")) { Threads.Clear(); break; }
                        if (_threadsOf != key) { Threads.Clear(); _threadPages = 0; _threadsOf = key; }
                        if (verb == "threads.more") _threadPages++;
                        if (!await can()) break;
                        var rows = await b.ThreadsAsync(_threadPages);
                        if (rows == null) { if (verb == "threads.list") Threads.Clear(); break; }
                        var g = key.Split('/')[0]; var parent = SnowflakeChannel(key);
                        for (var i = 0; i < rows.Count; i++) { rows[i].GuildId = g; rows[i].ParentId = parent; rows[i].SectionStart = i == 0 || rows[i].CategoryName != rows[i - 1].CategoryName; }
                        if (OpenConversation == key) Sync(Threads, rows, r => r.Id);
                        break;
                    }
                default: return false;
            }
            return true;
        }

        /// <summary>Discord landed on `path` (the thread's full view, null = it did not): the thread opens like a channel and is remembered.</summary>
        private async Task ThreadOpenedAsync(IDiscordBackend b, string path, string name, string parent, string what, ThreadInfo box = null)
        {
            var at = ThreadPath.Match(path ?? "");
            if (!at.Success) { Status = NotFound("Thread", what); return; }
            var g = at.Groups[1].Value; var id = at.Groups[2].Value;
            if (box != null && string.IsNullOrEmpty(box.Id)) box.Id = id;   // a system row's box: its thread now known
            var row = new ChannelInfo { Id = id, GuildId = g, Name = name, Kind = "thread", ParentId = parent };
            _openedThreads[id] = row;
            if (_cache != null)
            {
                var c = _cache; var data = JsonConvert.SerializeObject(row);
                Write(() => c.PutChannels(new[] { new CacheStore.ChannelRow { Id = id, Guild = g, ParentId = parent, Name = name, Kind = "thread", Data = data } }));
            }
            await Opened(b, g + "/" + id, row);
        }
    }
}
