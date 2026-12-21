namespace DiscordBridge
{
    /// <summary>
    /// Threads of a text channel (same classes in Discord Desktop). The box under a message opens the thread in Discord's side panel
    /// (path `/channels/&lt;g&gt;/&lt;parent&gt;/threads/&lt;thread&gt;`, a second chat list); the panel header's title (`titleWrapper_`, role=button, the last
    /// one in the page) shows it in full view (`/channels/&lt;g&gt;/&lt;thread&gt;`, one chat list). The header's Threads button = the toolbar's `iconWrapper_`
    /// that also carries an `icon_` token → a popout: section headers (`sectionHeader_`: Discord's words) and rows (`container_` role=button >
    /// `threadNameLine_` > `threadName_`, no id); a press opens the thread in full view and closes the popout.
    /// </summary>
    public static partial class Scripts
    {
        private const string ThreadsC = @"
            const thrButton=()=>q('section [class*=""toolbar_""] > [class*=""iconWrapper_""][role=button]').find(e=>/(^|\s)icon_/.test(e.getAttribute('class')||''));
            const thrRows=()=>q('[role=button]').filter(e=>q1('[class*=""threadNameLine_""]',e));
            const thrName=e=>{ const n=q1('[class*=""threadName_""]',e)||q1('[class*=""threadNameLine_""]',e); return n?txt(n):''; };
            const thrScroller=()=>{ const r=thrRows()[0]; let s=r&&r.parentElement; while(s&&!(s.scrollHeight>s.clientHeight&&getComputedStyle(s).overflowY!=='visible')) s=s.parentElement; return s; };";
        /// <summary>The box under message `mid`: the accessories' own role=button child holding `topLine_`.</summary>
        public static string CenterOfThreadBox(string mid) => F("const a=document.getElementById('message-accessories-'+" + J(mid) + "); "
            + "return center(a?q('[role=button]',a).find(e=>e.parentElement===a&&q1('[class*=\"topLine_\"]',e))||null:null, true);");
        /// <summary>The side panel's title: the page's last header title button.</summary>
        public static string CenterOfThreadPanelTitle() => F("const t=q('section [class*=\"titleWrapper_\"][role=button]'); return center(t[t.length-1]||null, true);");
        /// <summary>The side panel's Close (a thread or forum post beside its channel, both tiers): the `section` header of the panel's title >
        /// `toolbar_` > `iconWrapper_` buttons [More (aria-expanded), Close]. The panel is `container_ floating_` over the chat only in a narrow
        /// page (718 px); at 1280 px it is docked (`chatLayerWrapper_ connectedRight_` > `container_`, no `floating_`).</summary>
        public static string CenterOfPanelClose() => F("const t=q('section [class*=\"titleWrapper_\"][role=button]'); const h=t.length?t[t.length-1].closest('section'):null;"
            + " const b=h?q('[class*=\"toolbar_\"] > [class*=\"iconWrapper_\"][role=button]',h).filter(e=>!e.hasAttribute('aria-expanded')):[]; return center(b[b.length-1]||null, true);");
        /// <summary>A post's full-view chat layer (`chatLayerWrapper_` holding chat rows) still over a forum page.</summary>
        public static string ChatLayerShown() => "!!document.querySelector('[class*=\"chatLayerWrapper_\"] li[id^=\"chat-messages-\"]')";
        public static string CenterOfThreadsButton() => F(ThreadsC + "return center(thrButton()||null, true);");
        // open/closed by the Threads button's own `aria-expanded` (a channel without threads opens an empty popout: by rows it read as closed and
        // stayed open, its search box then took a send's typing — regression run); rows as well where the button is not found
        public static string ThreadsOpen() => F(ThreadsC + "const b=thrButton(); return (!!b&&b.getAttribute('aria-expanded')==='true')||thrRows().length>0;");
        public static string ThreadsClosed() => F(ThreadsC + "const b=thrButton(); return !(b&&b.getAttribute('aria-expanded')==='true')&&thrRows().length===0;");
        /// <summary>The popout's rows in order: {name, section} (section = the header above it, as Discord words it).</summary>
        public static string ThreadRows() => F(ThreadsC + @"const rows=thrRows(); if(!rows.length) return [];
            const marks=q('[class*=""sectionHeader_""]'); const all=[...marks,...rows].sort((a,b)=>a.compareDocumentPosition(b)&Node.DOCUMENT_POSITION_FOLLOWING?-1:1);
            let sec=''; const out=[]; for(const e of all){ if(marks.includes(e)) sec=txt(e); else out.push({name:thrName(e), section:sec}); } return out;");
        /// <summary>The popout's list scrolled to its end (Discord loads older threads there); false when it cannot scroll.</summary>
        /// <summary>One step down the popout (0.7 viewports): `moved`, `end` at its bottom (Discord loads older threads there), `none` without a list.
        /// Rows between two far scroll positions are never rendered in a virtualized list.</summary>
        public static string ThreadsStep() => F(ThreadsC + "const s=thrScroller(); if(!s) return 'none'; if(s.scrollTop+s.clientHeight>=s.scrollHeight-2) return 'end'; s.scrollTop+=Math.max(100,s.clientHeight*0.7); return 'moved';");
        public static string ThreadsToEnd() => F(ThreadsC + "const s=thrScroller(); if(!s) return false; s.scrollTop=s.scrollHeight; return true;");
        /// <summary>The row named exactly `name`: {ok:false, why:'ambiguous'} when two are; 'animating' while the popout scales/fades in (a press then
        /// landed on its first row).</summary>
        public static string CenterOfThreadRow(string name) => F(ThreadsC + "const m=thrRows().filter(e=>thrName(e)===" + J(name) + "); "
            + "if(m.length>1) return {ok:false,why:'ambiguous'}; const e=m[0]; if(!e) return {ok:false};"
            + " for(let a=e;a&&a!==document.body;a=a.parentElement){ const cs=getComputedStyle(a); if(parseFloat(cs.opacity)<1||(cs.transform!=='none'&&!/^matrix\\(1, 0, 0, 1,/.test(cs.transform))) return {ok:false,why:'animating'}; }"
            // a row clipped by the popout's scroller (the last one, live): its center is not on it → 'hidden', the caller steps the list
            + " const c=center(e, true); if(c.ok){ const h=document.elementFromPoint(c.x,c.y); if(!h||!e.contains(h)) return {ok:false,why:'hidden'}; } return c;");
    }
}
