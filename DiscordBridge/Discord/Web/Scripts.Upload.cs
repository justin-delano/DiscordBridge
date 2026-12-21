namespace DiscordBridge
{
    /// <summary>Discord's upload path in the composer: its hidden file input, the upload tray above the text, the sent row's attachments.</summary>
    public static partial class Scripts
    {
        private const string UploadC = @"const box=q1(S.Composer); const form=box&&(box.closest('form')||box.closest('[class*=""channelTextArea""]'));
            const area=box&&box.closest('[class*=""channelTextArea""]');
            const tray=()=>{ const a=form&&q1('[class*=""channelAttachmentArea_""]',form); return a?Array.from(a.children).filter(e=>e.tagName==='LI'):[]; };";
        /// <summary>The composer's own `uploadInput_` > `input[type=file]` (multiple), as an element: the CDP `DOM.setFileInputFiles` target (Runtime.evaluate, not by value).</summary>
        public static string UploadInput() => F(UploadC + @"return area?q1('[class*=""uploadInput_""] input[type=""file""]',area):null;");
        /// <summary>Upload tray items (`channelAttachmentArea_` > `li`, one per staged file) and the open dialogs (Discord refuses a file in one).</summary>
        public static string UploadTray() => F(UploadC + @"return {items:tray().length, dialogs:q('[role=""dialog""]').length};");
        /// <summary>The newest rendered message after `afterId` that is no longer sending: its id and attachment count (`mosaicItem_`).</summary>
        public static string SentWithFiles(string afterId) => F(@"const all=q(S.MessageItems,q1(S.MessageList)||document); const li=all[all.length-1]; if(!li) return {found:false};
            const id=li.id.split('-').pop(); if(sfCmp(id," + J(afterId ?? "0") + @")<=0) return {found:false};
            if(li.matches(S.PendingMessage)||q1(S.PendingMessage,li)) return {found:false, sending:true};
            const items=q('[class*=""mosaicItem_""]',li).filter(e=>/(^|\s)mosaicItem_/.test(e.getAttribute('class')||'')).length;
            return {found:true, id, items};");
        /// <summary>The first tray item's Remove: `upload_` > `actionBar_` > the `dangerous_` button.</summary>
        public static string CenterOfTrayRemove() => F(UploadC + @"const it=tray()[0]; const b=it&&q1('[class*=""actionBar_""] [class*=""dangerous_""]',it); return b?center(b,true):{ok:false, why:it?'no remove button':'empty'};");
        /// <summary>The newest rendered message id ("0" when none).</summary>
        public static string NewestId() => F("const all=q(S.MessageItems,q1(S.MessageList)||document); const li=all[all.length-1]; return li?li.id.split('-').pop():'0';");
    }
}
