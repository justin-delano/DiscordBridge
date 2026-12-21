using System.Threading.Tasks;

namespace DiscordBridge
{
    /// <summary>Discord's "Remove Message Attachment" (`Scripts.AttachmentPart`): the file's hover button, then the confirm.</summary>
    public sealed partial class DiscordActions
    {
        /// <summary>
        /// The attachment's `mosaicItem_` hovered (its `hoverButtonGroup_` sits in the DOM at opacity 0 until then), its remove button, then the
        /// dialog's confirm (`footer_`, no `actionBar_`). Done = the item gone from the row while the row stays. No button = not yours, or the
        /// message's only content (Discord then offers only the message's Delete).
        /// </summary>
        public Task<string> RemoveAttachmentAsync(UserGesture g, string messageId, AttachmentInfo a) => Guard.Act(g, async () =>
        {
            if (!await EnsureRenderedAsync(messageId)) return "\"message-not-rendered\"";
            try
            {
                string Part(string p) => Scripts.AttachmentPart(messageId, a.Url, a.Name, p);
                if (await _host.EvalAsync(Part("count")) != "1") return "\"attachment-not-found\"";
                var item = await StillAsync(Part("item")); if (!item.ok) return "\"attachment-not-found\"";
                await _host.HoverAtAsync(item.x, item.y);
                var button = await ClickStillAtAsync(Part("remove"));
                if (!button.ok) { Log?.Invoke("remove attachment " + messageId + ": " + button.why); return "\"remove-not-available (not your message, or its only content)\""; }
                if (!await UntilJsAsync(Scripts.FooterDialogOpen(), 2000)) return "\"confirm-not-shown\"";
                if (!await ClickStillAsync(Scripts.CenterOfFooterConfirm())) { await _host.PressEscapeAsync(); return "\"confirm-failed\""; }
                var gone = await Wait.UntilAsync(async () => await _host.EvalAsync(Part("count")) == "0", 4000);
                Log?.Invoke("remove attachment " + messageId + " " + a.Name + (gone ? "" : " (unconfirmed)"));
                return gone ? "\"ok(remove-attachment)\"" : "\"remove-unconfirmed\"";
            }
            finally { await _host.HoverAtAsync(1, 1); await ScrollBackAsync(); }
        });
    }
}
