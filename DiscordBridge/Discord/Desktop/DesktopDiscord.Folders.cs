using System;
using System.Collections.Generic;
using System.Linq;
using FlaUI.Core.AutomationElements;

namespace DiscordBridge
{
    /// <summary>
    /// Server ids for the column (app 1.0.9266 shows names only): Discord's stored folder order (`GuildFolders`) laid over the rendered column
    /// — servers and folder buttons top to bottom — exact, or shifted by a few servers when the known pairs confirm it; else nothing. Read on
    /// server-list reads while a server has no id yet, never per poll.
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        /// <summary>The id of each server of `column` (`Column`, app 1.0.9266: servers and folder buttons top to bottom), in order, null where none
        /// pairs; null when the stored order fits no alignment the pairs already confirmed (learned live, stored, or from the web session) allow.</summary>
        private List<string> StoredOrderIds(List<GuildRow> column)
        {
            var folders = GuildFolders.Read(VoiceStore.DesktopDir); if (folders == null) return null;
            var entries = column.Select(r => new GuildFolders.Entry { Name = r.IsFolder ? null : NameOf(r), IsFolder = r.IsFolder, Expanded = r.Expanded }).ToList();
            string Known(string name) { lock (_guildNames) { var ids = _guildNames.Where(g => g.Value == name).Select(g => g.Key).Take(2).ToList(); return ids.Count == 1 ? ids[0] : null; } }
            var exact = GuildFolders.Map(folders, entries);
            if (exact != null)
            {
                var names = entries.Where(e => !e.IsFolder).Select(e => e.Name).ToList();
                for (var i = 0; i < exact.Count; i++) if (Known(names[i]) is string k && k != exact[i]) { Log?.Invoke($"servers: stored order puts {exact[i]} at '{names[i]}', known as {k}"); return null; }
                return exact;
            }
            var aligned = GuildFolders.Aligned(folders, entries, Known);
            Log?.Invoke($"servers: stored order does not match the column ({folders.Count} stored, {column.Count} shown)" + (aligned == null ? "" : $": aligned by the known pairs, {aligned.Count(x => x != null)} ids"));
            return aligned;
        }

        /// <summary>
        /// Each folder button's id: the nth button = Discord's nth stored folder, only when the counts agree (UIA shows no folder id); else null
        /// (logged once per count pair). `stored` = Discord's stored order, for names and colors.
        /// </summary>
        private Dictionary<GuildRow, string> FolderIds(List<GuildRow> column, out List<GuildFolders.Folder> stored)
        {
            stored = GuildFolders.Read(VoiceStore.DesktopDir);
            var folders = stored?.Where(f => f.IsFolder).ToList(); var buttons = column.Where(r => r.IsFolder).ToList();
            if (folders == null) return null;
            if (buttons.Count != folders.Count)
            {
                var key = buttons.Count + "/" + folders.Count;
                if (_folderMismatch != key) { _folderMismatch = key; Log?.Invoke($"desktop folders: {buttons.Count} buttons, {folders.Count} stored folders: no folder ids"); }
                return null;
            }
            _folderMismatch = null;
            var ids = new Dictionary<GuildRow, string>();
            for (var i = 0; i < buttons.Count; i++) ids[buttons[i]] = folders[i].Id;
            return ids;
        }
        private string _folderMismatch;

        /// <summary>
        /// Opens / closes a server folder (`expand` null = the other state) by a posted click on its button (owner; UIA's Invoke takes focus) — the
        /// nth button for Discord's nth stored folder. True once the button shows the asked state (and `done`, when given, holds). False when the
        /// buttons and the stored folders differ in count.
        /// </summary>
        public bool ToggleFolder(string folderId, bool? expand = null, Func<bool> done = null)
        {
            if (!Ready()) return false;
            var stored = GuildFolders.Read(VoiceStore.DesktopDir)?.Where(f => f.IsFolder).ToList(); if (stored == null) return false;
            var n = stored.FindIndex(f => f.Id == folderId); if (n < 0) { Log?.Invoke("desktop folder " + folderId + ": not in Discord's stored folders"); return false; }
            List<GuildRow> Buttons() => Column().rows.Where(r => r.IsFolder).ToList();
            var buttons = Buttons();
            if (buttons.Count != stored.Count) { Log?.Invoke($"desktop folder {folderId}: {buttons.Count} buttons, {stored.Count} stored folders"); return false; }
            var want = expand ?? buttons[n].Expanded != true;
            if (buttons[n].Expanded == want) return done == null || done();
            bool Shows() => Buttons().ElementAtOrDefault(n)?.Expanded == want && (done == null || done());
            return GhostClick(() => Buttons().ElementAtOrDefault(n)?.El, "desktop folder " + n, Shows, 1500);   // a lost press after a scroll: GhostClick presses again
        }

        /// <summary>A server inside a closed folder is not rendered: its folder opened and left open, as a user's click would. True once `find` sees it.</summary>
        private bool OpenFolderOf(string guildId, Func<AutomationElement> find)
        {
            var folder = GuildFolders.Read(VoiceStore.DesktopDir)?.FirstOrDefault(f => f.IsFolder && f.Guilds.Contains(guildId)); if (folder == null) return false;
            return ToggleFolder(folder.Id, true, () => find() != null);
        }
    }
}
