using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DiscordBridge
{
    /// <summary>Files into the open conversation the way Discord's upload button does: its file input, its upload tray, Enter.</summary>
    public sealed partial class DiscordActions
    {
        private sealed class Tray { public int items { get; set; } public int dialogs { get; set; } }
        private sealed class Sent { public bool found { get; set; } public bool sending { get; set; } public string id { get; set; } public int items { get; set; } }

        /// <summary>
        /// The composer's hidden file input gets the files through CDP `DOM.setFileInputFiles` (the browser's own file chooser path, no dialog);
        /// Discord lists them in its upload tray, or refuses them in a dialog (too large, too many). Then the text and Enter, as a typed message.
        /// Done = the newest row, no longer sending, holds the files. A tray Discord already held (a draft's files) would go along: refused.
        /// </summary>
        public Task<string> SendFilesAsync(UserGesture g, string text, IList<string> paths) => Guard.Act(g, async () =>
        {
            if (paths == null || paths.Count == 0) return "\"no-files\"";
            if (paths.Count > 10) return "\"too-many-files\"";
            var missing = paths.FirstOrDefault(p => !File.Exists(p)); if (missing != null) return "\"file-missing:" + Path.GetFileName(missing) + "\"";
            var away = await ElsewhereAsync(); if (away != null) return away;
            var state = JsonConvert.DeserializeObject<ComposerState>(await _host.EvalAsync(Scripts.ComposerState())) ?? new ComposerState();
            if (!state.Editable) return "\"cannot-send:" + state.Reason + "\"";
            var newest = JsonConvert.DeserializeObject<string>(await _host.EvalAsync(Scripts.NewestId()));
            var started = DateTime.UtcNow;
            var why = await StageFilesInAsync(paths); if (why != null) return why;

            var f = await _host.EvalAsync(Scripts.FocusComposer()); if (f != "\"ok\"") { await ClearTrayAsync(); return f; }
            if (!string.IsNullOrWhiteSpace(text) && !await TypeAsync(text))
            {   // as a send: never Enter before the text is in the box (the files would go without it)
                Log?.Invoke("upload: the box never held the text — not sent");
                await _host.PressCtrlAAsync(); await _host.PressKeyAsync("Backspace", "Backspace", 8); await ClearTrayAsync();
                return "\"typing-unconfirmed\"";
            }
            away = await LeftAsync(text); if (away != null) { await ClearTrayAsync(); return away; }
            await _host.PressEnterAsync();
            // the upload runs before the row turns real: a cap that grows with the bytes
            var mb = paths.Sum(p => new FileInfo(p).Length) / (1024.0 * 1024.0);
            Sent row = null;
            var ok = await Wait.UntilAsync(async () => (row = JsonConvert.DeserializeObject<Sent>(await _host.EvalAsync(Scripts.SentWithFiles(newest)))) is Sent s && s.found && s.items >= paths.Count,
                                           (int)Math.Min(120000, 15000 + mb * 2000));
            Log?.Invoke("sent " + paths.Count + " file(s) in " + (int)(DateTime.UtcNow - started).TotalMilliseconds + " ms" + (ok ? "" : " (unconfirmed: " + JsonConvert.SerializeObject(row) + ")"));
            return ok ? "\"ok(files)\"" : "\"sent-unconfirmed\"";
        });

        /// <summary>The files in Discord's upload tray through the composer's file input; null once all are staged, else the quoted why (tray emptied).</summary>
        private async Task<string> StageFilesInAsync(IList<string> paths)
        {
            var before = JsonConvert.DeserializeObject<Tray>(await _host.EvalAsync(Scripts.UploadTray())) ?? new Tray();
            if (before.items > 0) return "\"upload-tray-not-empty\"";
            var input = JObject.Parse(await _host.CdpAsync("Runtime.evaluate", JsonConvert.SerializeObject(new { expression = Scripts.UploadInput(), returnByValue = false })));
            var objectId = (string)input.SelectToken("result.objectId");
            if (objectId == null) return "\"no-upload-input\"";
            try { await _host.CdpAsync("DOM.setFileInputFiles", JsonConvert.SerializeObject(new { files = paths, objectId })); }
            finally { await _host.CdpAsync("Runtime.releaseObject", JsonConvert.SerializeObject(new { objectId })); }

            Tray now = before;
            await Wait.UntilAsync(async () => (now = JsonConvert.DeserializeObject<Tray>(await _host.EvalAsync(Scripts.UploadTray())) ?? new Tray()).items >= paths.Count || now.dialogs > before.dialogs, 5000);
            if (now.dialogs > before.dialogs)
            {   // Discord's refusal (file too large / too many files): closed, the tray emptied of what it took
                Log?.Invoke("upload refused by a dialog (" + now.items + " of " + paths.Count + " staged)");
                await EscapeAsync(async () => (JsonConvert.DeserializeObject<Tray>(await _host.EvalAsync(Scripts.UploadTray())) ?? new Tray()).dialogs <= before.dialogs, "upload dialog");
                await ClearTrayAsync();
                return "\"upload-refused\"";
            }
            if (now.items != paths.Count) { Log?.Invoke("upload tray: " + now.items + " of " + paths.Count); await ClearTrayAsync(); return "\"upload-not-staged\""; }
            return null;
        }

        /// <summary>Empties Discord's upload tray after a failed attempt: each item's Remove (`actionBar_` > `dangerous_`), the item gone before the next.</summary>
        private async Task ClearTrayAsync()
        {
            async Task<int> Count() => (JsonConvert.DeserializeObject<Tray>(await _host.EvalAsync(Scripts.UploadTray())) ?? new Tray()).items;
            for (var i = 0; i < 10; i++)
            {
                var n = await Count(); if (n == 0) return;
                if (!await ClickStillAsync(Scripts.CenterOfTrayRemove()) || !await Wait.UntilAsync(async () => await Count() < n, 1500)) break;
            }
            if (await Count() > 0) Log?.Invoke("upload tray left with files");
        }
    }
}
