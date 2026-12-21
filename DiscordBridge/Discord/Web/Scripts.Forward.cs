namespace DiscordBridge
{
    /// <summary>
    /// Discord's forward modal ("Forward To", same classes in Discord Desktop): the message preview (`forwardPreview_`) is the hook; the modal is the
    /// nearest ancestor that also holds the search (`input[role=searchbox]`). Rows `[data-list-item-id="forward-modal___<id>"]` (`destinationRow_`,
    /// aria-label "<name>, <username | server | parent | members>", aria-selected), the optional message = the action bar's slate editor, Send = the
    /// action bar's `primary_` button (disabled until a row is selected), Close = the header's `icon-only_` button.
    /// </summary>
    public static partial class Scripts
    {
        private const string ForwardC = @"
            const fwdRoot=()=>{ let e=q1('[class*=""forwardPreview_""]'); while(e&&!q1('input[role=""searchbox""]',e)) e=e.parentElement; return e; };
            const fwdRows=r=>q('[data-list-item-id^=""forward-modal___""]',r);";
        /// <summary>The modal's message box (its action bar's slate editor; the page's composer is outside any action bar).</summary>
        public const string ForwardEditor = "[class*=\"actionBarLayoutChatInput_\"] [role=\"textbox\"][data-slate-editor=\"true\"]";
        public static string ForwardOpen() => F(ForwardC + "return !!fwdRoot();");
        /// <summary>{search, rows:[{id, label, selected}], send: enabled}; null while the modal is not open.</summary>
        public static string ForwardState() => F(ForwardC + @"const r=fwdRoot(); if(!r) return null; const i=q1('input[role=""searchbox""]',r); const s=q1('[class*=""actionBar_""] button[class*=""primary_""]',r);
            return {search:i?i.value:'', rows:fwdRows(r).map(e=>({id:e.getAttribute('data-list-item-id').slice(16), label:e.getAttribute('aria-label')||'', selected:e.getAttribute('aria-selected')==='true'})), send:!!s&&!s.disabled};");
        /// <summary>The rows as one string: steady once Discord stopped re-listing after a search.</summary>
        public static string ForwardRowsKey() => F(ForwardC + "const r=fwdRoot(); return r?fwdRows(r).map(e=>e.getAttribute('data-list-item-id')).join(','):null;");
        public static string CenterOfForwardSearch() => F(ForwardC + "const r=fwdRoot(); return center(r?q1('input[role=\"searchbox\"]',r):null,true);");
        public static string ForwardSearchFocused() => F(ForwardC + "const r=fwdRoot(); const i=r?q1('input[role=\"searchbox\"]',r):null; return !!i&&document.activeElement===i;");
        public static string CenterOfForwardRow(int i) => F(ForwardC + "const r=fwdRoot(); return center(r?fwdRows(r)[" + i + "]||null:null);");
        public static string CenterOfForwardSend() => F(ForwardC + "const r=fwdRoot(); const s=r?q1('[class*=\"actionBar_\"] button[class*=\"primary_\"]',r):null; return s&&!s.disabled?center(s,true):{ok:false,why:'disabled'};");
        public static string CenterOfForwardClose() => F(ForwardC + "const r=fwdRoot(); return center(r?q1('header button[class*=\"icon-only_\"]',r):null,true);");
    }
}
