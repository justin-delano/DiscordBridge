namespace DiscordBridge
{
    /// <summary>
    /// Discord's soundboard picker (same classes and ids on Discord Desktop), only while in voice. Button: the user panel's call bar, the
    /// `lookFilled_` buttons [Camera (`aria-expanded`), Share, Activities, Soundboard (`aria-expanded`)] → the last one with `aria-expanded`.
    /// Picker: `role=dialog` `picker_` > header (search `input`, `settingsClickArea_` = Soundboard Volume) + category rail
    /// `[data-list-id=soundboard-picker-categories]` + `[role=grid]` > `scroller_` > in document order `sectionContainer_` (`sectionHeader_`
    /// `aria-expanded` > `sectionTitle_`; `sectionContainerNitroLocked_` = locked without Nitro; a collapsed one renders no rows) and its
    /// `ul.soundRow_[aria-rowindex]` (`soundRowNitroLocked_`) > `li.soundButtonWrapper_` > `soundButton_` (`playing_` while it plays, ~3 s;
    /// `soundAddButton_` = Add Sound) > `focusTarget_#sound-&lt;id&gt;` (0×0: the press goes to `soundButton_`) + `soundInfo_` > `img.emoji_` +
    /// `soundName_`, and an overlay whose `secondaryButton_`s are Preview (plays only for you) and Favorite: never pressed. Rows are virtualized.
    /// </summary>
    public static partial class Scripts
    {
        public const string SoundboardRail = "[data-list-id=\"soundboard-picker-categories\"]";
        private const string SoundC = "const rail=q1('[data-list-id=\"soundboard-picker-categories\"]'), dlg=rail&&rail.closest('[role=dialog]'), g=dlg&&q1('[role=grid]',dlg), sc=g&&q1('[class*=\"scroller_\"]',g);"
            + " const btnOf=id=>{ const f=g&&document.getElementById('sound-'+id); return f&&f.closest('[class*=\"soundButton_\"]'); };"
            + " const emojiOf=b=>{ const i=q1('[class*=\"soundInfo_\"] img',b); if(!i) return null; const src=i.getAttribute('src')||'', m=src.match(/\\/emojis\\/(\\d+)/), n=(i.getAttribute('data-name')||i.getAttribute('alt')||'').replace(/^:|:$/g,'');"
            + "   return m?'<:'+(n||'_')+':'+m[1]+'>':(n||null); };"
            + " const cellsOf=(sec,lock)=>{ const cells=[]; for(const e of q('[class*=\"sectionContainer_\"],[class*=\"soundRow_\"]',sc)){"
            + "   if(/(^| )sectionContainer_/.test(String(e.className))){ sec=txt(q1('[class*=\"sectionTitle_\"]',e)); lock=/(^| )sectionContainerNitroLocked_/.test(String(e.className)); continue; }"
            + "   const rl=lock||/(^| )soundRowNitroLocked_/.test(String(e.className));"
            + "   for(const f of q('[id^=\"sound-\"]',e)){ const b=f.closest('[class*=\"soundButton_\"]'); if(!b||/(^| )soundAddButton_/.test(String(b.className))) continue;"
            + "    cells.push({id:f.id.slice(6), name:txt(q1('[class*=\"soundName_\"]',b)), emoji:emojiOf(b), section:sec, locked:rl}); } }"
            + "  return {cells, section:sec, locked:lock}; };"
            + " const waiting=()=>{ const sr=sc.getBoundingClientRect(), rows=q('[class*=\"soundRow_\"]',g), low=Math.max(-1e9,...rows.map(e=>e.getBoundingClientRect()).filter(r=>r.height>0).map(r=>r.bottom));"
            + "   if(sc.scrollTop+sc.clientHeight>=sc.scrollHeight-2) return Math.max(0,...rows.map(e=>+e.getAttribute('aria-rowindex')||0))<(+g.getAttribute('aria-rowcount')||0);"
            + "   return low<sr.bottom-48; };";
        /// <summary>The call bar's soundboard button: {ok, x, y, open}; ok false out of voice (no call bar) or with fewer than two expandable call bar buttons.</summary>
        public static string SoundboardButton() => F("const p=q1('[class*=\"panels_\"]'); const bs=p?q('button[class*=\"lookFilled_\"][aria-expanded]',p):[]; if(bs.length<2) return {ok:false, why:'buttons '+bs.length};"
            + " const b=bs[bs.length-1], c=center(b,true); return c.ok?{...c, open:b.getAttribute('aria-expanded')==='true'}:c;");
        public static string SoundboardOpen() => F(SoundC + "return !!g && g.getBoundingClientRect().height>0;");
        public static string SoundboardTop() => F(SoundC + "if(!sc) return false; sc.scrollTop=0; return true;");
        /// <summary>
        /// The rendered cells, each with its section (the last `sectionContainer_` before it in document order; before any: null, joined by
        /// `SoundInfo.AddPage`) and the last header seen, then one viewport down; done = it was at the end. `wait` = the scrolled-to rows are not rendered yet.
        /// </summary>
        public static string SoundboardStep(bool force = false) => F(SoundC + "if(!sc) return null; if(" + (force ? "false" : "waiting()") + ") return {cells:[],done:false,wait:true};"
            + " const r=cellsOf(null,false); const before=sc.scrollTop; sc.scrollTop=before+sc.clientHeight; return {...r,done:sc.scrollTop===before,wait:false};");
        /// <summary>The rendered cells as `SoundboardStep` reads them, nothing scrolled (the replay reader `soundgrid`); null without the picker.</summary>
        public static string SoundboardRendered() => F(SoundC + "return sc?cellsOf(null,false).cells.map(c=>({...c, section:c.section||''})):null;");
        /// <summary>The cell of sound `id` among the rendered rows: {found, locked}; not rendered → one viewport down ({found:false, done} at the end).</summary>
        public static string SoundFind(string id, bool force = false) => F(SoundC + "if(!sc) return null; if(" + (force ? "false" : "waiting()") + ") return {found:false,wait:true};"
            + " const b=btnOf(" + J(id) + "); if(b){ const row=b.closest('[class*=\"soundRow_\"]'); let lock=false;"
            + "  for(const e of q('[class*=\"sectionContainer_\"],[class*=\"soundRow_\"]',sc)){ if(e===row) break; if(/(^| )sectionContainer_/.test(String(e.className))) lock=/(^| )sectionContainerNitroLocked_/.test(String(e.className)); }"
            + "  return {found:true, locked:lock||/(^| )soundRowNitroLocked_/.test(String(row&&row.className))}; }"
            + " const before=sc.scrollTop; sc.scrollTop=before+sc.clientHeight; return {found:false, done:sc.scrollTop===before};");
        /// <summary>
        /// Where to press sound `id`: the center of its `soundButton_` once it lies inside the grid's view and the hit test finds that button there
        /// and no Preview/Favorite `secondaryButton_` (they sit beside the center while hovered). {ok, x, y} or {ok:false, why}.
        /// </summary>
        public static string SoundPressPoint(string id) => F(SoundC + "const b=btnOf(" + J(id) + "); if(!b) return {ok:false, why:'absent'};"
            + " const r=b.getBoundingClientRect(), v=sc.getBoundingClientRect(); if(r.top<v.top||r.bottom>v.bottom){ b.scrollIntoView({block:'center'}); return {ok:false, why:'scrolled'}; }"
            + " const x=r.left+r.width/2, y=r.top+r.height/2, h=document.elementFromPoint(x,y);"
            + " if(!h||!b.contains(h)) return {ok:false, why:'covered'}; if(h.closest('[class*=\"secondaryButton_\"]')) return {ok:false, why:'secondary'}; return {ok:true, x, y};");
        /// <summary>Discord marks the pressed cell `playing_` while the sound plays.</summary>
        public static string SoundPlaying(string id) => F(SoundC + "const b=btnOf(" + J(id) + "); return !!b&&/(^| )playing_/.test(String(b.className));");
        /// <summary>The picker header's Soundboard Volume button (`settingsClickArea_`).</summary>
        public static string SoundboardVolumeButton() => F(SoundC + "const v=dlg&&q1('[class*=\"settingsClickArea_\"]',dlg); return v?center(v,true):{ok:false, why:'absent'};");
    }
}
