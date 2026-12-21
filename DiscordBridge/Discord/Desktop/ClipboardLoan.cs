using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;

namespace DiscordBridge
{
    /// <summary>
    /// The owner's clipboard lent for one paste: what it held is copied out, the loan goes on (`Files` as Explorer puts them: CF_HDROP +
    /// "Preferred DropEffect" copy; `Text` as plain Unicode text only, no HTML/RTF), kept out of clipboard history and cloud sync, and on
    /// Dispose the copy goes back (an empty clipboard stays empty). Every clipboard call runs on its own STA thread; another process holding
    /// the clipboard is retried for a short while.
    /// </summary>
    internal sealed class ClipboardLoan : IDisposable
    {
        private readonly DataObject _saved; private readonly bool _wasEmpty; private bool _restored;
        public string Error { get; private set; }

        public static ClipboardLoan Files(IList<string> paths)
        {
            var put = new DataObject();
            var list = new StringCollection(); list.AddRange(paths.Select(Path.GetFullPath).ToArray()); put.SetFileDropList(list);
            put.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(1 /*DROPEFFECT_COPY*/)));
            return new ClipboardLoan(put);
        }

        /// <summary>Discord pastes plain text as typed, its newlines as line breaks (Shift+Enter cannot be posted).</summary>
        public static ClipboardLoan Text(string text)
        {
            var put = new DataObject(); put.SetData(DataFormats.UnicodeText, text, false);
            return new ClipboardLoan(put);
        }

        private ClipboardLoan(DataObject put)
        {
            Sta(() =>
            {
                var src = Clipboard.GetDataObject();
                var formats = src?.GetFormats(false) ?? new string[0];
                var copy = new DataObject(); var any = false;
                foreach (var f in formats)
                {   // a format the source renders late or refuses is lost; the rest round-trip
                    try { var v = src.GetData(f, false); if (v != null) { copy.SetData(f, v, false); any = true; } } catch { }
                }
                return (copy, !any);
            }, out var saved, out var err);
            if (err != null) { Error = "clipboard-busy"; _restored = true; return; }
            _saved = saved.Item1; _wasEmpty = saved.Item2;
            put.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[4]));
            put.SetData("CanIncludeInClipboardHistory", new MemoryStream(new byte[4]));
            put.SetData("CanUploadToCloudClipboard", new MemoryStream(new byte[4]));
            Sta(() => { Clipboard.SetDataObject(put, true); return true; }, out _, out err);
            if (err != null) { Error = "clipboard-busy"; Dispose(); }
        }

        public void Dispose()
        {
            if (_restored) return; _restored = true;
            Sta(() => { if (_wasEmpty) Clipboard.Clear(); else Clipboard.SetDataObject(_saved, true); return true; }, out _, out var err);
            if (err != null) BridgeLog.Instance.Warn("[clipboard] not restored: " + err.Message);
        }

        /// <summary>`work` on a fresh STA thread; CLIPBRD_E_CANT_OPEN (another process has it open) is retried ≤ 1 s.</summary>
        private static void Sta<T>(Func<T> work, out T result, out Exception error)
        {
            T r = default(T); Exception e = null;
            var t = new Thread(() =>
            {
                for (var i = 0; ; i++)
                {
                    try { r = work(); e = null; return; }
                    catch (System.Runtime.InteropServices.COMException ex) when (i < 20) { e = ex; Thread.Sleep(50); }
                    catch (Exception ex) { e = ex; return; }
                }
            });
            t.SetApartmentState(ApartmentState.STA); t.IsBackground = true; t.Start(); t.Join();
            result = r; error = e;
        }
    }
}
