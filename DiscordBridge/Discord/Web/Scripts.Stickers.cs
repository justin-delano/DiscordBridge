namespace DiscordBridge
{
    /// <summary>
    /// Discord's sticker picker (same classes and ids on Discord Desktop): the message box's `stickerButton_` (the expression picker's
    /// `#sticker-picker-tab`) → `#sticker-picker-tab-panel` > header search `input` + `#sticker-picker-grid` > `scroller_` > one `[role=rowgroup]`
    /// per section: `packHeader_` > `headerLabel_` (the pack's name) + `headerIcon_` (a server's pack: `img.guildIcon_` `/icons/&lt;server&gt;/`; one of
    /// Discord's packs: a `[data-type=sticker]` of it; neither: Discord's own "Frequently Used", whose cells repeat their packs' — skipped) and
    /// `[role=row]`s of cells `#sticker-picker-grid-&lt;col&gt;-&lt;row&gt;` > `[data-type=sticker][role=button]` with `data-id`, `data-name`,
    /// `data-format-type` (1 PNG, 2 APNG, 3 Lottie, 4 GIF); `stickerUnsendable_` inside = not sendable here (a server's sticker outside it without
    /// Nitro). The cell's `hiddenVisually_` text = "&lt;localized word&gt;, &lt;name&gt;, &lt;description&gt;" (read as data after the name, never the word).
    /// Rows are virtualized. A press on a cell sends the sticker at once (with the message box's draft) and closes the picker.
    /// </summary>
    public static partial class Scripts
    {
        public const string StickerButton = "[class*=\"channelTextArea\"] [class*=\"stickerButton_\"]";
        public const string StickerGrid = "#sticker-picker-grid";
        public const string StickerTab = "#sticker-picker-tab";
        private const string StickerC = "const g=q1('#sticker-picker-grid'), sc=g&&q1('[class*=\"scroller_\"]',g);"
            // a server without an icon heads its pack with its acronym (`guildIconWithoutImage_`, no image, no id): its id from the server column,
            // the one server whose name is exactly the pack's
            + " const guildNamed=n=>{ const ids=[...new Set(q(S.GuildItems).filter(el=>{ const d=el.closest('[data-dnd-name]')||el.querySelector('[data-dnd-name]'); return d&&d.getAttribute('data-dnd-name')===n; })"
            + "   .map(el=>(el.getAttribute('data-list-item-id')||'').split('___')[1]).filter(x=>/^\\d+$/.test(x)))]; return ids.length===1?ids[0]:null; };"
            + " const cellOf=id=>q('[role=gridcell] [data-type=\"sticker\"][role=button]',g).find(c=>c.getAttribute('data-id')===id);"
            + " const waiting=()=>{ const sr=sc.getBoundingClientRect(), low=Math.max(-1e9,...q('[role=row]',g).map(e=>e.getBoundingClientRect()).filter(r=>r.height>0).map(r=>r.bottom));"
            + " if(sc.scrollTop+sc.clientHeight>=sc.scrollHeight-2) return Math.max(0,...q('[role=row]',g).map(e=>+e.getAttribute('aria-rowindex')||0))<(+g.getAttribute('aria-rowcount')||0);"
            + " return low<sr.bottom-48; };";
        public static string StickerPickerTop() => F(StickerC + "if(!sc) return false; sc.scrollTop=0; return true;");
        /// <summary>
        /// The rendered cells of packs (the section's name, its server id or none, each cell's id/name/format/description/sendable), then one viewport
        /// down; done = it was at the end. `wait` = the rows for the scrolled-to viewport are not rendered yet (at the end: the grid's `aria-rowcount`-th row is not): nothing read, nothing scrolled.
        /// `headless` = cells whose section header was not rendered (not read).
        /// </summary>
        /// <param name="force">read and scroll even while `waiting()`: a short pack's bottom padding ends the rendered rows above the fold and Discord
        /// renders the next pack only after a scroll (one 1-sticker server pack at the top held the read there)</param>
        public static string StickerPickerStep(bool force = false) => F(StickerC + "if(!sc) return null; if(" + (force ? "false" : "waiting()") + ") return {cells:[],done:false,wait:true,headless:0}; let headless=0;"
            + " const cells=q('[role=gridcell] [data-type=\"sticker\"][role=button][data-id]',g).map(c=>{"
            + "  const rg=c.closest('[role=rowgroup]'), h=rg&&q1('[class*=\"packHeader_\"]',rg); if(!h){ headless++; return null; }"
            + "  const icon=q1('[class*=\"headerIcon_\"]',h), gi=icon&&q1('img[class*=\"guildIcon_\"]',icon), m=gi&&(gi.getAttribute('src')||'').match(/\\/icons\\/(\\d+)\\//);"
            + "  const ga=!m&&icon&&q1('[class*=\"guildIcon_\"]',icon)?guildNamed(txt(q1('[class*=\"headerLabel_\"]',h))):null;"
            + "  if(!m&&!ga&&!(icon&&q1('[data-type=\"sticker\"]',icon))) return null;"
            + "  const name=c.getAttribute('data-name')||'', t=txt(q1('[class*=\"hiddenVisually_\"]',c)), k=t.indexOf(', '+name+', ');"
            + "  return {id:c.getAttribute('data-id'), name, format:+(c.getAttribute('data-format-type')||0), pack:txt(q1('[class*=\"headerLabel_\"]',h)), server:m?m[1]:ga,"
            + "   description:k<0?'':t.slice(k+name.length+4), sendable:!q1('[class*=\"stickerUnsendable_\"]',c)}; }).filter(x=>x);"
            + " const before=sc.scrollTop; sc.scrollTop=before+sc.clientHeight; return {cells,done:sc.scrollTop===before,wait:false,headless};");
        /// <summary>
        /// Looks for the cell of sticker `id` among the rendered rows: {found, sendable}; not rendered → one viewport down ({found:false, done} at
        /// the end); `wait` while the scrolled-to rows render.
        /// </summary>
        public static string StickerFind(string id, bool force = false) => F(StickerC + "if(!sc) return null; if(" + (force ? "false" : "waiting()") + ") return {found:false,wait:true};"
            + " const c=cellOf(" + J(id) + "); if(c) return {found:true, sendable:!q1('[class*=\"stickerUnsendable_\"]',c)};"
            + " const before=sc.scrollTop; sc.scrollTop=before+sc.clientHeight; return {found:false, done:sc.scrollTop===before};");
        internal static string StickerCell(string id) => StickerGrid + " [role=gridcell] [data-type=\"sticker\"][role=button][data-id=\"" + id + "\"]";   // a selector, not a script
        /// <summary>Discord's hover mark on the cell (`stickerInspected_`): the grid takes pointer input again after its scroll.</summary>
        public static string StickerInspected(string id) => F(StickerC + "const c=g&&cellOf(" + J(id) + "); return !!c&&/(^| )stickerInspected_/.test(String(c.className));");
        /// <summary>The newest message row's id (not one still sending: its temporary id), "" when none.</summary>
        public static string NewestMessageId() => F("const li=q('li[id^=\"chat-messages-\"]').filter(l=>!/(^| )is(Sending|Failed)_/.test(String(l.className))).pop(); return li?li.id.split('-').pop():'';");
        /// <summary>A message newer than `after` holds sticker `id` (sent, not still sending).</summary>
        public static string StickerSent(string id, string after) => F("return q('li[id^=\"chat-messages-\"]').some(l=>{ const m=l.id.split('-').pop();"
            + " return sfCmp(m," + J(after ?? "") + ")>0 && !/(^| )is(Sending|Failed)_/.test(String(l.className)) && !!q1('[id^=\"message-accessories-\"] [data-type=\"sticker\"][data-id=\"" + id + "\"]',l); });");
    }
}
