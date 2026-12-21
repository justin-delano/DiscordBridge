using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace DiscordBridge
{
    public sealed partial class DiscordActions
    {
        private sealed class FavFound { public bool found { get; set; } public bool done { get; set; } public double x { get; set; } public double y { get; set; } }
        private sealed class Star { public bool ok { get; set; } public double x { get; set; } public double y { get; set; } public bool on { get; set; } public string why { get; set; } }

        /// <summary>
        /// Adds (`on`) or removes a favorite through Discord's own control (Scripts.Favorites). "ok(favorite)", "ok(unfavorite)", "ok(already)"
        /// (Discord already shows that state: nothing pressed), "not-found", "picker-not-open", "no-composer", "unconfirmed". Discord writes the
        /// change to its stored settings 10–45 s later (live, web session).
        /// </summary>
        public Task<string> FavoriteAsync(UserGesture g, FavoriteTarget t, bool on) => Guard.Act(g, async () =>
        {
            await CloseMenusAsync();
            var r = t.Emoji != null ? await FavoriteEmojiAsync(t.Emoji, on)
                : t.Sticker != null ? await FavoriteStickerAsync(t.Sticker, on)
                : t.MessageId != null ? await FavoriteRowGifAsync(t.MessageId, t.Index, on)
                : !on && !string.IsNullOrEmpty(t.Src) ? await UnfavoriteGifAsync(t.Src)
                : "not-found";
            Log?.Invoke((on ? "favorite " : "unfavorite ") + t.What + " → " + r);
            return "\"" + r + "\"";
        });

        /// <summary>The open menu's favorite item for `on` pressed; the other item shown = already in that state (the menu is closed either way).</summary>
        private async Task<string> PressFavoriteItemAsync(bool on, string what)
        {
            var state = ""; await Wait.UntilAsync(async () => (state = JsonConvert.DeserializeObject<string>(await _host.EvalAsync(Scripts.FavoriteMenuState()))) != "", 1500);
            if (state == "") { Log?.Invoke(what + ": no favorite item in the menu: " + await _host.EvalAsync(Scripts.MenuIds())); await _host.PressEscapeAsync(); return "not-found"; }
            if (state != (on ? "favorite" : "unfavorite")) { await _host.PressEscapeAsync(); return "ok(already)"; }
            if (!await ClickStillAsync(Scripts.CenterOfLayer(on ? Scripts.FavoriteItem : Scripts.UnfavoriteItem))) { await _host.PressEscapeAsync(); return "not-found"; }
            await Wait.UntilAsync(async () => JsonConvert.DeserializeObject<string>(await _host.EvalAsync(Scripts.FavoriteMenuState())) == "", 1000);   // the press closes the menu
            return on ? "ok(favorite)" : "ok(unfavorite)";
        }

        /// <summary>The message box's emoji picker, searched by name; the cell = a standard emoji's exact shortcode (`CenterOfPickerCell`) or a server emoji's id.</summary>
        private async Task<string> FavoriteEmojiAsync(EmojiInfo e, bool on)
        {
            const string search = "#emoji-picker-tab-panel input";
            if (!(await CenterAsync(Scripts.CenterOf(Scripts.ComposerEmojiButton))).ok) return "no-composer";
            if (!await ClickStillAsync(Scripts.CenterOf(Scripts.ComposerEmojiButton)) || !await UntilJsAsync(Scripts.PopoutOpen(search), 2000)) { await CloseMenusAsync(); return "picker-not-open"; }
            try
            {
                await ClickStillAsync(Scripts.CenterOfLayer(search));
                if (!await UntilJsAsync(Scripts.FocusedIs(search), 900)) return "picker-not-open";
                await _host.InsertTextAsync(e.Name);
                var cell = await StillAsync(e.Id != null ? Scripts.CenterOf(Scripts.EmojiCellById(e.Id)) : Scripts.CenterOfPickerCell(e.Name), 30);
                if (!cell.ok) { Log?.Invoke("favorite emoji " + (e.Id ?? e.Name) + ": no exact cell"); return "not-found"; }
                await _host.RightClickAtAsync(cell.x, cell.y);
                return await PressFavoriteItemAsync(on, "favorite emoji");
            }
            finally { await EscapeJsAsync("!(" + Scripts.PopoutOpen(search) + ")", "emoji picker", 2, 800); }
        }

        /// <summary>The sticker picker's cell of that id (scrolled to as the send does), right-clicked.</summary>
        private async Task<string> FavoriteStickerAsync(StickerInfo s, bool on)
        {
            var id = s.Id; if (string.IsNullOrEmpty(id) || !id.All(char.IsDigit)) return "not-found";
            if (!await OpenStickerPickerAsync("favorite sticker")) return "picker-not-open";
            try
            {
                await _host.EvalAsync(Scripts.StickerPickerTop());
                StickerFound f = null; var waited = System.Diagnostics.Stopwatch.StartNew();
                for (var i = 0; i < 400; i++)
                {
                    f = JsonConvert.DeserializeObject<StickerFound>(await _host.EvalAsync(Scripts.StickerFind(id, waited.ElapsedMilliseconds > 500)));
                    if (f == null) return "picker-not-open";
                    if (f.wait) { i--; await Task.Delay(20); continue; }
                    waited.Restart();
                    if (f.found || f.done) break;
                }
                if (f == null || !f.found) return "not-found";
                var c = await StillAsync(Scripts.CenterOfUncovered(Scripts.StickerCell(id)));
                if (!c.ok) return "not-found";
                // as the send: the grid ignores pointer input right after its scroll until it marks the hovered cell
                if (!await Wait.UntilAsync(async () => { await _host.HoverAtAsync(c.x, c.y); return await _host.EvalAsync(Scripts.StickerInspected(id)) == "true"; }, 2000)) return "picker-not-ready";
                await _host.RightClickAtAsync(c.x, c.y);
                return await PressFavoriteItemAsync(on, "favorite sticker");
            }
            finally { await CloseStickerPickerAsync(); }
        }

        /// <summary>A GIF in a message: its media hovered (the star renders then), the star pressed unless already in that state; done = `selected_` follows.</summary>
        private async Task<string> FavoriteRowGifAsync(string messageId, int index, bool on)
        {
            var m = await StillAsync(Scripts.CenterOfRowGif(messageId, index));
            if (!m.ok) return "not-found";
            Star st = null;
            await Wait.UntilAsync(async () => { await _host.HoverAtAsync(m.x, m.y); st = JsonConvert.DeserializeObject<Star>(await _host.EvalAsync(Scripts.RowGifStar(messageId, index))); return st?.ok == true; }, 1500);
            if (st?.ok != true) { Log?.Invoke("favorite gif " + messageId + ": " + st?.why); return "not-found"; }
            if (st.on == on) return "ok(already)";
            await _host.ClickAtAsync(st.x, st.y);
            var done = await Wait.UntilAsync(async () => JsonConvert.DeserializeObject<Star>(await _host.EvalAsync(Scripts.RowGifStar(messageId, index)))?.on == on, 1500);
            return done ? (on ? "ok(favorite)" : "ok(unfavorite)") : "unconfirmed";
        }

        /// <summary>The GIF picker (emoji button → GIFs tab) → its Favorites tile → the cell showing `src` (scrolled to), hovered, its star pressed; done = the cell is gone.</summary>
        private async Task<string> UnfavoriteGifAsync(string src)
        {
            if (!(await CenterAsync(Scripts.CenterOf(Scripts.ComposerEmojiButton))).ok) return "no-composer";
            if (!await ClickStillAsync(Scripts.CenterOf(Scripts.ComposerEmojiButton)) || !await UntilJsAsync(Scripts.PopoutOpen(Scripts.GifTab), 2000)) { await CloseMenusAsync(); return "picker-not-open"; }
            try
            {
                if (!await ClickStillAsync(Scripts.CenterOf(Scripts.GifTab)) || !await UntilJsAsync(Scripts.PopoutOpen(Scripts.GifFavoritesTile), 3000)) return "picker-not-open";
                if (!await ClickStillAsync(Scripts.CenterOf(Scripts.GifFavoritesTile)) || !await UntilJsAsync(Scripts.PopoutOpen(Scripts.GifFavoritesView), 3000)) return "picker-not-open";
                FavFound f = null;
                for (var i = 0; i < 100; i++)
                {
                    await SteadyAsync("document.querySelectorAll('" + Scripts.GifPanel + " [class*=\"result_\"]').length", 1500);
                    f = JsonConvert.DeserializeObject<FavFound>(await _host.EvalAsync(Scripts.FindFavoriteGif(src)));
                    if (f == null || f.found || f.done) break;
                }
                if (f?.found != true) return "not-found";
                Star st = null;
                await Wait.UntilAsync(async () => { await _host.HoverAtAsync(f.x, f.y); st = JsonConvert.DeserializeObject<Star>(await _host.EvalAsync(Scripts.FavoriteGifStar(src))); return st?.ok == true; }, 1500);
                if (st?.ok != true) return "not-found";
                await _host.ClickAtAsync(st.x, st.y);
                return await UntilJsAsync("!(" + Scripts.FavoriteGifShown(src) + ")", 2000) ? "ok(unfavorite)" : "unconfirmed";
            }
            finally { await EscapeJsAsync("!(" + Scripts.PopoutOpen(Scripts.GifPanel) + ")", "gif picker", 2, 800); }
        }
    }
}
