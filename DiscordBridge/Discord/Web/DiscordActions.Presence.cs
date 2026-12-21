using System.Threading.Tasks;

namespace DiscordBridge
{
    public sealed partial class DiscordActions
    {
        internal static bool KnownStatus(string s) => s == "online" || s == "idle" || s == "dnd" || s == "invisible";

        /// <summary>Your status through the account popout (Scripts.Presence): "ok" once the status item's icon shows it; the popout is closed after.</summary>
        public Task<string> SetStatusAsync(UserGesture g, string status) => Guard.Act(g, async () =>
        {
            if (!KnownStatus(status)) return "unknown-status";
            try
            {
                var why = await StatusSubmenuAsync(Scripts.StatusMenuItem(status)); if (why != null) return why;
                if (!await ClickStillAsync(Scripts.CenterOfLayer(Scripts.StatusMenuItem(status)))) return "no-submenu";
                // invisible shows the offline mask
                var ok = await Wait.UntilAsync(async () => { var s = (await _host.EvalAsync(Scripts.PopoutStatus())).Trim('"'); return s == status || status == "invisible" && s == "offline"; }, 3000);
                Log?.Invoke("status " + status + (ok ? " set" : " unconfirmed"));
                return ok ? "ok" : "unconfirmed";
            }
            finally { await CloseAccountPopoutAsync(); }
        });

        /// <summary>The account popout and its status submenu, open once `until` renders; null, else why (the caller closes the popout).</summary>
        private async Task<string> StatusSubmenuAsync(string until)
        {
            await CloseMenusAsync();
            if (!await OpenAccountPopoutAsync(Scripts.StatusItem)) return "no-popout";
            if (!await ClickStillAsync(Scripts.CenterOfLayer(Scripts.StatusItem))) return "no-status-item";
            return await UntilJsAsync(Scripts.PopoutOpen(until), 2000) ? null : "no-submenu";
        }

        /// <summary>
        /// Your custom status text ("Don't clear"; its emoji kept), or none (`text` empty: the popout's Clear). Done = the dialog saved and gone /
        /// the Clear button gone.
        /// </summary>
        public Task<string> SetCustomStatusAsync(UserGesture g, string text) => Guard.Act(g, async () =>
        {
            text = (text ?? "").Trim();
            await CloseMenusAsync();
            if (!await OpenAccountPopoutAsync(Scripts.StatusItem)) return "no-popout";
            var closed = false;
            try
            {
                var set = await _host.EvalAsync(Scripts.Present(Scripts.CustomStatusBubble)) == "true";
                if (text.Length == 0)
                {
                    if (!set) return "ok";
                    await HoverStillAsync(Scripts.CustomStatusBubble);   // the bubble's buttons render while it is hovered
                    if (!await ClickStillAsync(Scripts.CenterOfLayer(Scripts.ClearCustomStatus))) return "no-editor";
                    return await UntilJsAsync(Scripts.PopoutClosed(Scripts.CustomStatusBubble), 3000) ? "ok" : "not-saved";
                }
                if (!await OpenCustomStatusDialogAsync()) return "no-editor";
                closed = true;   // the dialog replaced the popout
                try
                {
                    if (!await ClickStillAsync(Scripts.CenterOfLayer(Scripts.CustomStatusInput)) || !await UntilJsAsync(Scripts.FocusedIs(Scripts.CustomStatusInput), 1000)) return "no-editor";
                    await _host.PressCtrlAAsync(); await _host.InsertTextAsync(text);
                    if (!await Wait.UntilAsync(async () => Unquote(await _host.EvalAsync(Scripts.CustomStatusValue())) == text, 1500)) return "typing-unconfirmed";
                    // never the default expiry: what Playnite sets stays until it is changed (and a restore matches a status that never expired)
                    if (!await ClickStillAsync(Scripts.CenterOfLayer(Scripts.ClearAfterSelect)) || !await UntilJsAsync(Scripts.PopoutOpen(Scripts.ClearAfterNever), 2000)
                        || !await ClickStillAsync(Scripts.CenterOfLayer(Scripts.ClearAfterNever)) || !await UntilJsAsync(Scripts.PopoutClosed("[role=\"listbox\"]"), 1500)) return "no-expiry";
                    if (!await ClickStillAsync(Scripts.CenterOfLayer(Scripts.SaveCustomStatus))) return "not-saved";
                    return await UntilJsAsync(Scripts.PopoutClosed(Scripts.CustomStatusInput), 3000) ? "ok" : "not-saved";
                }
                finally
                {   // a step that failed leaves the dialog (and maybe the listbox) open: one Escape per layer, nothing saved
                    foreach (var sel in new[] { "[role=\"listbox\"]", Scripts.CustomStatusInput })
                        await EscapeJsAsync(Scripts.PopoutClosed(sel), "custom status", 1, 1000);
                }
            }
            finally { if (!closed) await CloseAccountPopoutAsync(); }
        });

        /// <summary>
        /// The custom-status dialog from the open account popout: a status set (bubble role=group) → its Edit, rendered only while the bubble is
        /// hovered; none → the bubble itself (role=button, Add). True once `#custom-status-input` shows; the dialog replaces the popout.
        /// </summary>
        private async Task<bool> OpenCustomStatusDialogAsync()
        {
            if (await _host.EvalAsync(Scripts.Present(Scripts.CustomStatusBubble)) == "true")
            {
                await HoverStillAsync(Scripts.CustomStatusBubble);
                if (!await ClickStillAsync(Scripts.CenterOfLayer(Scripts.EditCustomStatus))) { Log?.Invoke("custom status: no Edit"); return false; }
            }
            else if (!await ClickStillAsync(Scripts.CenterOfLayer(Scripts.AddCustomStatus))) { Log?.Invoke("custom status: no status bubble"); return false; }
            if (await UntilJsAsync(Scripts.PopoutOpen(Scripts.CustomStatusInput), 2000)) return true;
            Log?.Invoke("custom status: the dialog did not open"); return false;
        }

        private static string Unquote(string json) { try { return Newtonsoft.Json.JsonConvert.DeserializeObject<string>(json); } catch { return null; } }

        /// <summary>The user panel's account button; true once `until` renders in the popout.</summary>
        private async Task<bool> OpenAccountPopoutAsync(string until)
        {
            if (await _host.EvalAsync(Scripts.PopoutOpen(until)) == "true") return true;
            if (!await ClickStillAsync(Scripts.CenterOf(Scripts.AccountButton))) { Log?.Invoke("account popout: no account button"); return false; }
            if (await UntilJsAsync(Scripts.PopoutOpen(until), 2000)) return true;
            Log?.Invoke("account popout: opened nothing"); return false;
        }

        /// <summary>
        /// The status submenus stay open while the pointer is over them and keep the focus (Escape there closed nothing): the pointer moves onto the
        /// account button first (hover only), then Escape closes the popout.
        /// </summary>
        private async Task CloseAccountPopoutAsync()
        {
            if (await _host.EvalAsync(Scripts.Present("[class*=\"accountPopout_\"]")) != "true") return;
            var c = await CenterAsync(Scripts.CenterOf(Scripts.AccountButton)); if (c.ok) await _host.HoverAtAsync(c.x, c.y);
            await UntilJsAsync(Scripts.PopoutClosed(Scripts.StatusMenu), 1000);
            await _host.PressEscapeAsync();
            if (!await UntilJsAsync(Scripts.PopoutClosed("[class*=\"accountPopout_\"]"), 1000)) Log?.Invoke("account popout: still open");
        }

        private async Task HoverStillAsync(string sel)
        {
            var c = await StillAsync(Scripts.CenterOfLayer(sel)); if (c.ok) await _host.HoverAtAsync(c.x, c.y);
        }
    }
}
