using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    /// <summary>
    /// Files for the next message, like Discord's upload tray: staged here (our state only), sent with the text by a parameterless msg.send
    /// (`msg.sendfiles`). A failed send keeps them staged.
    /// </summary>
    public sealed partial class BridgeViewModel
    {
        /// <summary>Discord's limit per message.</summary>
        public const int MaxUploads = 10;
        public ObservableCollection<UploadInfo> ComposeAttachments { get; } = new ObservableCollection<UploadInfo>();
        public bool HasComposeAttachments => ComposeAttachments.Count > 0;
        /// <summary>The host's file dialog (the dashboard sets its own); default: Playnite's. Null or empty = nothing picked.</summary>
        public Func<IList<string>> PickFiles { get; set; }

        /// <summary>attach.pick | attach.add:&lt;path&gt;[|&lt;path&gt;…] | attach.remove:&lt;n&gt; | attach.clear — our state only.</summary>
        private void Uploads(string verb, string arg)
        {
            switch (verb)
            {
                case "attach.pick":
                    {
                        var picked = (PickFiles ?? (() => _api?.Dialogs.SelectFiles(L("LOCDiscordBridge_Noun_File") + "|*.*")))();
                        if (picked != null && picked.Count > 0) Stage(picked);
                        break;
                    }
                case "attach.add": Stage(arg.Split('|').Where(p => p.Trim().Length > 0).ToList()); break;
                case "attach.remove":
                    if (!int.TryParse(arg, out var n) || n < 0 || n >= ComposeAttachments.Count) { Status = NotFound("File", arg); break; }
                    ComposeAttachments.RemoveAt(n); Reindex(); break;
                case "attach.clear": ComposeAttachments.Clear(); break;
                default: Status = Failed(F("LOCDiscordBridge_Msg_UnknownCommand", verb)); break;
            }
        }

        private void Stage(IList<string> paths)
        {
            foreach (var raw in paths)
            {
                var path = raw.Trim().Trim('"');
                if (ComposeAttachments.Count >= MaxUploads) { Status = Refused(F("LOCDiscordBridge_Msg_TooManyFiles", MaxUploads)); return; }
                FileInfo fi; try { fi = new FileInfo(path); } catch (Exception) { fi = null; }
                if (fi == null || !fi.Exists) { Status = NotFound("File", path); return; }
                ComposeAttachments.Add(new UploadInfo { Path = fi.FullName, Name = fi.Name, Bytes = fi.Length, Index = ComposeAttachments.Count });
            }
            Status = F("LOCDiscordBridge_Msg_FilesStaged", ComposeAttachments.Count);
        }

        private void Reindex() { for (var i = 0; i < ComposeAttachments.Count; i++) ComposeAttachments[i].Index = i; }

        /// <summary>msg.sendfiles[:text]: the staged files and the text as one message; the sent files leave the tray (one staged meanwhile stays).</summary>
        private async Task SendFilesAsync(Func<IDiscordBackend> b, string text, Func<Caps, Task<bool>> can)
        {
            var sending = ComposeAttachments.ToList();
            if (sending.Count == 0) { Status = Refused(L("LOCDiscordBridge_Msg_NoFilesStaged")); return; }
            if (!await can(Caps.Attach)) return;
            Status = Reply(await b().SendFilesAsync(text, sending.Select(f => f.Path).ToList()));
            if (!Succeeded(Status)) return;
            ComposeText = "";
            foreach (var f in sending) ComposeAttachments.Remove(f);
            Reindex();
        }
    }
}
