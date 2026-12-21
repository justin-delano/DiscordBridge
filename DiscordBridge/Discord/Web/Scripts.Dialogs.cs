
namespace DiscordBridge
{
    /// <summary>Page scripts for Discord's modals (New Message, who reacted, who voted), context menus and settings.</summary>
    public static partial class Scripts
    {
        // ---------- new group DM: Discord's "New Message" modal (same hooks as the app: DesktopDiscord.CreateGroupDm) ----------
        private const string NewMessageC = @"
            const body=d=>q1('[class*=""bodyControls_""]',d); const pickerOf=()=>q('[role=""dialog""]').find(d=>{ const b=body(d); return b&&q1('input',b); });
            const confirmOf=()=>q('[role=""dialog""]').find(d=>!q1('input',d)&&q1('[class*=""confirmChannelName_""]',d));";   // ""Confirm New Group"": existing groups as [role=button] rows
        /// <summary>Home's DM-list header button that opens the modal (not the `moreButton_` beside it).</summary>
        public static string CenterOfNewMessageButton() => F("return center(q1('[class*=\"privateChannelsHeaderContainer\"] [class*=\"privateChannelRecipientsInviteButtonIconContainer\"]:not([class*=\"moreButton\"])'));");
        public static string NewMessageOpen() => F(NewMessageC + "return !!pickerOf();");
        public static string ConfirmGroupOpen() => F(NewMessageC + "return !!confirmOf();");
        public static string NoGroupModal() => F(NewMessageC + "return !pickerOf()&&!confirmOf();");
        public static string CenterOfNewMessageSearch() => F(NewMessageC + "const d=pickerOf(); return center(d?q1('input',body(d)):null,true);");
        public static string NewMessageSearchValue() => F(NewMessageC + "const d=pickerOf(); const i=d?q1('input',body(d)):null; return i?i.value:null;");
        // "View Reactions" modal (message menu `#message-reactions`), same classes as Discord Desktop: emoji tabs `reactionSelected_` (open) /
        // `reactionDefault_` (aria-label ":code: N reactions", img.emoji alt = the character, a custom one's src under /emojis/, text = the count);
        // people `reactorClickable_` > `reactorInfo_` > `name_` (display name) + `username_`, avatar img (`/avatars/<user id>/`, else a default asset)
        private const string ReactionsC = @"
            const rx=()=>q('[role=""dialog""]').find(d=>q1('[class*=""reactionSelected_""]',d)); const tabs=d=>q('[class*=""reactionSelected_""],[class*=""reactionDefault_""]',d);
            const people=d=>q('[class*=""reactorClickable_""]',d);";
        public static string ReactionsOpen() => F(ReactionsC + "return !!rx();");
        public static string ReactionsClosed() => F(ReactionsC + "return !rx();");
        public static string ReactionsRead() => F(ReactionsC + "const d=rx(); if(!d) return null;"
            + " return {tabs:tabs(d).map(t=>{ const im=q1('img',t); return {selected:/reactionSelected_/.test(String(t.className)), code:(t.getAttribute('aria-label')||'').split(' ')[0],"
            + " emoji:im?(im.alt||''):'', url:im&&im.src.includes('/emojis/')?im.src:'', count:parseInt(txt(t))||0}; }),"
            + " rows:people(d).map(r=>({name:txt(q1('[class^=\"name_\"],[class*=\" name_\"]',r)), username:txt(q1('[class*=\"username_\"]',r)), avatar:(q1('img',r)||{}).src||''}))};");
        /// <summary>The open tab's last rendered person scrolled into view (its list renders the next ones); its username, null without rows.</summary>
        public static string ScrollReactorsDown() => F(ReactionsC + "const d=rx(); const p=d?people(d):[]; const l=p[p.length-1]; if(!l) return null; l.scrollIntoView({block:'end'}); return txt(q1('[class*=\"username_\"]',l));");
        public static string ReactorRowCount() => F(ReactionsC + "const d=rx(); return d?people(d).length:-1;");
        public static string CenterOfReactionTab(int i) => F(ReactionsC + "const d=rx(); return center(d?tabs(d)[" + i + "]:null,true);");
        // a reaction pill (`reaction_`) by its identity (Emoji.Identity): a custom emoji's id in its image's src (`/emojis/<id>.`), a standard emoji its
        // characters (img alt), a bare name only when one custom pill has it. Hovered, its tooltip (`reactionTooltip_`, a popout layer) names a few
        // people and links the rest ("N others", `a[role=link]`): that link opens the Reactions modal on this emoji's tab. Fewer people: no link.
        private const string PillC = @"
            const pillOf=(mid,key)=>{ const li=q(S.MessageItems).find(x=>x.id.endsWith('-'+mid)); if(!li) return null;
              const ps=q('[class*=""reaction_""]',li).filter(e=>/(^|\s)reaction_/.test(e.getAttribute('class')||''));
              const m=/^<a?:[^:]+:(\d+)>$/.exec(key), nf=s=>(s||'').replace(/️/g,''), bare=/^:?[A-Za-z0-9_~\-]{2,32}:?$/.test(key);
              const hit=ps.filter(p=>{ const i=q1('img',p); if(!i) return false; const custom=i.src.includes('/emojis/');
                return m?i.src.includes('/emojis/'+m[1]+'.'):bare?custom&&i.alt===key.replace(/:/g,''):!custom&&nf(i.alt)===nf(key); });
              return hit.length===1?hit[0]:null; };
            const hitOk=(e,c)=>{ if(!c.ok) return c; const h=document.elementFromPoint(c.x,c.y); return h&&e.contains(h)?c:{ok:false,why:'covered'}; };";
        public static string CenterOfReactionPill(string mid, string key) => F(PillC + "const e=pillOf(" + J(mid) + "," + J(key) + "); if(!e) return {ok:false,why:'no pill'}; return hitOk(e,center(e));");
        public static string ReactionOthersShown() => F("return !!q1('[class*=\"reactionTooltip_\"] a[role=\"link\"]');");
        // the link is inline text that can wrap ("176 / others"): the middle of its first line box, not of its bounding box (that lay between the lines)
        public static string CenterOfReactionOthers() => F(PillC + "const a=q1('[class*=\"reactionTooltip_\"] a[role=\"link\"]'); if(!a) return {ok:false,why:'no link'};"
            + " const r=a.getClientRects()[0]; if(!r||!r.width) return {ok:false,why:'zero-size'}; return hitOk(a,{ok:true,x:r.left+r.width/2,y:r.top+r.height/2});");
        // a poll's voters dialog (the footer's total, `pollPart` total), same classes as Discord Desktop: `role=dialog` > tablist (`side_`) of `role=tab` per
        // answer in order (`voteSelected_` / `voteDefault_`, aria-selected; `voteCount_` = its votes; the answer's text and emoji beside it), tabpanel >
        // `voters_` scroller > `voter_` rows (role=button) > `voterInfo_` > `name_` (display name) + `username_`, avatar in `voterAvatarContainer_`
        private const string VotersC = @"
            const cls=(e,t)=>new RegExp('(^|\\s)'+t).test(e.getAttribute('class')||'');
            const vtabs=d=>q('[role=""tab""]',d).filter(t=>cls(t,'vote(Selected|Default)_')||q1('[class*=""voteSelected_""],[class*=""voteDefault_""]',t));
            const vx=()=>q('[role=""dialog""]').find(d=>vtabs(d).length>0);
            const voters=d=>q('[class*=""voter_""]',d).filter(r=>cls(r,'voter_'));
            const voterAvatar=r=>{ const c=q1('[class*=""voterAvatarContainer_""]',r)||r; const i=q1('img',c); if(i) return i.currentSrc||i.src||''; const im=q1('image',c); return im?(im.getAttribute('href')||im.getAttribute('xlink:href')||''):''; };";
        public static string VotersOpen() => F(VotersC + "return !!vx();");
        public static string VotersRead() => F(VotersC + "const d=vx(); if(!d) return null;"
            + " return {tabs:vtabs(d).map(t=>{ const c=q1('[class*=\"voteCount_\"]',t); const im=q1('img',t); const all=txt(t); const n=c?txt(c):'';"
            + " return {selected:t.getAttribute('aria-selected')==='true', text:(n&&all.endsWith(n)?all.slice(0,all.length-n.length):all).trim(), emoji:im?(im.currentSrc||im.src):'', count:parseInt((n||'').replace(/[^0-9]/g,''))||0}; }),"
            + " rows:voters(d).map(r=>({name:txt(q1('[class^=\"name_\"],[class*=\" name_\"]',r)), username:txt(q1('[class*=\"username_\"]',r)), avatar:voterAvatar(r)}))};");
        public static string ScrollVotersDown() => F(VotersC + "const d=vx(); const p=d?voters(d):[]; const l=p[p.length-1]; if(!l) return null; l.scrollIntoView({block:'end'}); return txt(q1('[class*=\"username_\"]',l));");
        public static string VoterRowCount() => F(VotersC + "const d=vx(); return d?voters(d).length:-1;");
        public static string CenterOfVoterTab(int i) => F(VotersC + "const d=vx(); return center(d?vtabs(d)[" + i + "]:null,true);");
        /// <summary>Rows the modal lists now (`#user-row-&lt;n&gt;`); -1 without the modal.</summary>
        public static string NewMessageRowCount() => F(NewMessageC + "const d=pickerOf(); return d?q('[id^=\"user-row-\"]',d).length:-1;");
        /// <summary>People chosen so far: the `tagList_` children with text.</summary>
        public static string NewMessageTags() => F(NewMessageC + "const d=pickerOf(); const t=d?q1('[class*=\"tagList_\"]',d):null; return t?Array.from(t.children).filter(e=>txt(e).length>0).length:-1;");
        /// <summary>A DM's display name → its username: the 1:1 DM row named exactly so, its avatar's "&lt;username&gt;, &lt;Status&gt;" label. Else the name as given.</summary>
        public static string UsernameOf(string name) => F("const n=" + J(name) + "; const hits=q('a[href^=\"/channels/@me/\"]').map(a=>a.closest('li')||a)"
            + ".filter(li=>txt(q1('[class^=\"name_\"],[class*=\" name_\"]',li))===n).map(li=>{ const i=q('[role=\"img\"][aria-label]',li).map(e=>e.getAttribute('aria-label')).find(l=>/, /.test(l)); return i?i.split(',')[0].trim():''; }).filter(Boolean);"
            + " const u=[...new Set(hits)]; return u.length===1?u[0]:n;");
        /// <summary>The one friend row `#user-row-&lt;n&gt;` for `name`: its avatar label "&lt;username&gt;, &lt;Status&gt;". Several or none → not ok.</summary>
        public static string CenterOfNewMessageRow(string name) => F(NewMessageC + "const n=" + J(name) + ".toLowerCase(); const d=pickerOf(); if(!d) return {ok:false};"
            + " const rows=q('[id^=\"user-row-\"]',d).filter(r=>q('[role=\"img\"][aria-label]',r).some(e=>{ const l=(e.getAttribute('aria-label')||'').toLowerCase(); return l===n||l.startsWith(n+','); }));"
            + " const users=[...new Set(rows.map(r=>q('[role=\"img\"][aria-label]',r).map(e=>(e.getAttribute('aria-label')||'').split(',')[0].trim().toLowerCase()).find(Boolean)))];"
            + " return rows.length>0&&users.length===1?center(rows[0],true):{ok:false,why:rows.length+' rows'};");   // one person can show twice (a server's member row and their own)
        /// <summary>Home's DM list scrolled to its top: the header (and its New Message button) scrolls away with the list.</summary>
        public static string ScrollDmListTop() => F("const a=q1('a[href^=\"/channels/@me/\"]'); for(let e=a&&a.parentElement;e;e=e.parentElement){ if(e.scrollHeight>e.clientHeight+1&&/(auto|scroll)/.test(getComputedStyle(e).overflowY)){ e.scrollTop=0; return true; } } return false;");
        /// <summary>The username on the DM row linking to `path`: its avatar's "&lt;username&gt;, &lt;Status&gt;" label (`[role=img]`; the link's own label is the display name).</summary>
        public static string DmUserAt(string path) => F("const a=q1('a[href=' + JSON.stringify(" + J(path) + ") + ']'); const li=a&&(a.closest('li')||a); if(!li) return null;"
            + " const l=q('[role=\"img\"][aria-label]',li).map(e=>e.getAttribute('aria-label')).find(x=>/, /.test(x)); return l?l.split(',')[0].trim():null;");
        /// <summary>The picker's confirm: New Message's `actionBar_` > `primary_`, else the add popout's `primary_` beside its search (its `actionBar_`
        /// holds only the invite link's Copy, `lookFilled_ colorBrand_`).</summary>
        public static string CenterOfNewMessageCreate() => F(NewMessageC + "const d=pickerOf(); return center(d?(q1('[class*=\"actionBar_\"] button[class*=\"primary_\"]',d)||q1('[class*=\"bodyControls_\"] button[class*=\"primary_\"]',d)):null,true);");
        /// <summary>The member count a group DM's row shows (its subtext's number, as the DM read takes it); -1 without the row.</summary>
        public static string DmMemberCount(string path) => F("const a=q1('a[href=' + JSON.stringify(" + J(path) + ") + ']'); if(!a) return -1; const row=a.closest('li')||a; const t=q(S.FriendSubtext,row).map(txt).find(x=>/\\d/.test(x)); return t?parseInt(/\\d+/.exec(t)[0],10):0;");   // the first match can be an avatar's empty status_
        /// <summary>The open conversation's member row whose avatar is "&lt;username&gt;[, Status]" (one row, else not ok).</summary>
        public static string CenterOfGroupMember(string username) => F("const n=" + J(username) + ".toLowerCase(); const root=q1(S.MembersRoot); if(!root) return {ok:false,why:'no member list'};"
            + " const rows=q(S.MemberItems,root).filter(r=>q('[role=\"img\"][aria-label]',r).some(e=>(e.getAttribute('aria-label')||'').split(',')[0].trim().toLowerCase()===n));"
            + " const top=rows.filter(r=>!rows.some(o=>o!==r&&o.contains(r))); return top.length===1?center(top[0],true):{ok:false,why:top.length+' rows'};");
        public static string MemberListOpen() => F("return !!q1(S.MembersRoot);");
        /// <summary>The ids of the open context menu's items (a spike's log line when an expected item is absent).</summary>
        public static string MenuIds() => F("return q('[role=\"menu\"] [id]').map(e=>e.id).join(' ');");
        public static string CenterOfExistingGroup() => F(NewMessageC + "const d=confirmOf(); const n=d?q1('[class*=\"confirmChannelName_\"]',d):null; return center(n?n.closest('[role=\"button\"]'):null,true);");
        public static string Absent(string selector) => F("return !q1(" + J(selector) + ");");
        public static string DialogOpen() => F("const d=q1('[role=\"dialog\"],[role=\"alertdialog\"]'); return !!d && d.getBoundingClientRect().height>0;");
        /// <summary>
        /// A dialog in one of Discord's layers over the page (`layerContainer_`, siblings of the base layer): `modal` = beside a `scrim_` (the
        /// backdrop that takes every press: settings, the quick switcher, Discord's terms update), `popout` = any other (`clickTrapContainer_` >
        /// `popout_&lt;n&gt;`: pins, the account popout; promo popovers). Dialogs of the base layer (a thread panel) and menus are the page.
        /// `what` = the layer's class names without their hashes, down to the dialog and its first children: structure for the log, never text.
        /// </summary>
        public static string Cover() => F(@"
            const shown=e=>{ for(let n=e;n&&n.nodeType===1;n=n.parentElement) if(!vis(n)) return false; return true; };
            let kind=null, hit=null;
            for(const l of q('[class*=""layerContainer_""]')){ const d=q('[role=""dialog""],[role=""alertdialog""]',l).find(shown); if(!d) continue;
                const s=q1('[class*=""scrim_""]',l); const modal=!!s&&shown(s); if(!hit||modal&&kind!=='modal'){ hit=d; kind=modal?'modal':'popout'; } }
            if(!hit) return {kind:null, what:''};
            const names=e=>String(e.getAttribute('class')||'').split(' ').filter(c=>c&&c.indexOf('_')>0).map(c=>c.replace(/_[A-Za-z0-9_-]{5,6}$/,'')).join('.');
            const up=[]; for(let n=hit;n&&!/layerContainer_/.test(n.getAttribute('class')||'');n=n.parentElement) up.unshift(names(n)||n.tagName.toLowerCase());
            const down=q('[class]',hit).map(names).filter(Boolean).slice(0,4);
            return {kind, what:(up.join(' > ')+(down.length?' >> '+down.join(' '):'')).slice(0,240)};");
        // ------------------------------------------------------------------ context menus / settings (audio + video devices, volume)
        // Right-clicking the mic button opens a menu with an input-device submenu + input-volume slider; the headphone button: output device + output volume.
        // Language-free ids: the device submenu item is #audio-device-context-<audioinput|audiooutput>-devices and every device radio's
        // id starts with that id + "--"; the input menu also has an input-profiles submenu with radios of its own. A menu that was not closed stays
        // in the DOM, so nothing here takes "the first / last menu": everything is addressed by the kind's id.
        public static string MenuOpen() => "!!document.querySelector('[role=\"menu\"]')";
        private static string DeviceSub(string kind) => "const sub=document.getElementById(" + J("audio-device-context-" + kind + "-devices") + ");";
        /// <summary>The open menu's rectangle ("l,t,w,h") or "": it scales in, so two equal reads = laid out (pointer targets are final).</summary>
        public static string MenuRect() => F(@"const m=q1('[role=""menu""]'); if(!m) return ''; const r=m.getBoundingClientRect(); return [r.left,r.top,r.width,r.height].map(Math.round).join(',');");
        public static string MenuDeviceSubmenu(string kind) => F(DeviceSub(kind) + "if(!sub) return {ok:false, why:'no device submenu'}; const r=sub.getBoundingClientRect(); return {ok:true, x:r.left+r.width/2, y:r.top+r.height/2};");
        public static string MenuDeviceRadios(string kind) => F(@"return q('[role=""menuitemradio""][id^=""audio-device-context-" + kind + @"-devices--""]').map((e,i)=>{ const r=e.getBoundingClientRect(); return {i, id:e.id.slice(e.id.indexOf('-devices--')+10), label:txt(e).slice(0,120), isChecked:e.getAttribute('aria-checked')==='true', x:r.left+r.width/2, y:r.top+r.height/2}; });");
        /// <summary>
        /// The kind's volume slider: menu item #audio-device-context-&lt;input|output&gt; holding a react-aria slider whose value lives on a visually hidden
        /// input[type=range] (no role=slider; output max 100): value/min/max and the point on its track at `fraction` (0..1).
        /// </summary>
        public static string MenuSlider(double fraction, string kind) => MenuSliderIn(fraction, "audio-device-context-" + (kind == "audiooutput" ? "output" : "input"));
        /// <summary>The same for any menu item holding such a slider (a person's `user-context-user-volume`: 0–200).</summary>
        public static string MenuSliderIn(double fraction, string itemId) => F(@"const f=" + fraction.ToString(System.Globalization.CultureInfo.InvariantCulture) + @";
            const item=document.getElementById(" + J(itemId) + @"); const s=item&&q1('input[type=""range""],[role=""slider""]',item); if(!s) return {ok:false};
            let track=s.closest('[class*=""track_""]'); if(!track){ track=s; while(track.parentElement&&track.getBoundingClientRect().width<80) track=track.parentElement; }   // the user volume's hidden input is 129 px itself; its track_ (196 px) is where a click lands
            const r=track.getBoundingClientRect(); const num=(a,d)=>{ const v=parseFloat(s.getAttribute(a)); return isNaN(v)?d:v; };
            return {ok:true, now:num('aria-valuenow',0), min:num('aria-valuemin',0), max:num('aria-valuemax',100), x:r.left+r.width*Math.min(1,Math.max(0,f)), y:r.top+r.height/2};");
        /// <summary>Every item of every open menu (a submenu is a later `[role=menu]`): menu index, id, role, aria-checked, center.</summary>
        public static string MenuItems() => F(@"return q('[role=""menu""]').flatMap((m,i)=>q('[role^=""menuitem""]',m).map(e=>{ const r=e.getBoundingClientRect();
            return {menu:i, id:e.id||'', role:e.getAttribute('role'), on:e.getAttribute('aria-checked')==='true', x:r.left+r.width/2, y:r.top+r.height/2}; }));");
        /// <summary>The sidebar row of a notification target to right-click: a channel or category by `channels___&lt;id&gt;`, a server by
        /// `guildsnav___&lt;id&gt;`, a DM by its link.</summary>
        public static string NotifyRowCenter(string target) => F(@"const t=" + J(target) + @"; let row=null;
            if(t.startsWith('@me/')) row=q1('a[href=""/channels/'+t+'""]');
            else if(t.indexOf('/')<0) row=q1('[data-list-item-id=""guildsnav___'+t+'""]');
            else row=q1('[data-list-item-id=""channels___'+t.split('/')[1]+'""]');
            if(!row) return {ok:false, why:'row not found'}; return center(row);");
        /// <summary>A check item of the open menu by id (`user-context-mute`): aria-checked and its center.</summary>
        public static string MenuCheck(string itemId) => F(@"const e=document.getElementById(" + J(itemId) + @"); if(!e) return {ok:false};
            const r=e.getBoundingClientRect(); return {ok:true, on:e.getAttribute('aria-checked')==='true', x:r.left+r.width/2, y:r.top+r.height/2};");
        /// <summary>
        /// The one person named `name` Discord draws in the call (tiles: the `focusTarget_` overlay's label "&lt;name&gt;[, State]", its parent's box) or in the sidebar's
        /// voice rows (`voiceUser_`, name = its `username_`): the center to right-click. With `userId`, only one whose avatar carries it. Several
        /// or none → ok:false, count.
        /// </summary>
        public static string PersonCenter(string name, string userId) => F(@"const want=" + J(name) + @", uid=" + J(userId ?? "") + @";
            const nameOfTile=t=>(t.getAttribute('aria-label')||'').split(/[,、，،]\s*/)[0];
            const tiles=q(S.CallParticipants).map(t=>({el:t.parentElement||t, name:nameOfTile(t), box:t.parentElement||t}));   // the focusTarget_ overlay is 0×0: its parent is the tile
            const occ=q(S.VoiceUserRows).filter(u=>q1(S.VoiceUserName,u)).map(u=>{ const ft=q1('[aria-label]',u)||u; return {el:u, name:cleanName(q1('[class*=""username""]',u))||nameOfTile(ft), box:u}; });
            let hits=(tiles.length?tiles:occ).filter(p=>p.name===want);
            if(uid&&hits.length>1) hits=hits.filter(p=>(avatarOf(p.box)||'').includes('/'+uid+'/'));
            if(hits.length!==1) return {ok:false, why:'people', count:hits.length};
            return center(hits[0].el);");
        /// <summary>Settings tabs (User Settings open): index, center, text.</summary>
        /// <summary>The user panel's gear: last visible plain button (not a mute/deafen switch, not a device chevron). Fallback when `settings` is not learned.</summary>
        public static string SettingsGearCenter() => F(@"const p=q1(S.UserPanel); if(!p) return {ok:false,why:'no user panel'};
            const bs=q('button',p).filter(b=>vis(b)&&b.getAttribute('role')!=='switch'&&!/chevron/i.test(b.className||'')); return center(bs[bs.length-1]||null);");
        /// <summary>Settings is a modal: `[role=dialog]` with a `sectionList` of `item_*` rows; older builds were a full-screen `standardSidebarView` with ARIA tabs. The normal app layout matches neither.</summary>
        public static string SettingsOpen() => F(@"return q('[role=""dialog""] [class*=""sectionList""],[class*=""standardSidebarView""],[class*=""sidebarRegion""]').some(vis);");
        /// <summary>Settings sidebar entries: the modal's section-list items, else ARIA tabs inside the older full-screen layout. Never bare tabs (the Friends page has role=tab) nor generic sidebar items (the channel list is a sidebar too).</summary>
        private const string SettingsRows = @"[role=""dialog""] [class*=""sectionList""] [class^=""item_""],[role=""dialog""] [class*=""sectionList""] [class*="" item_""],[class*=""sidebarRegion""] [class^=""item_""],[class*=""standardSidebarView""] [role=""tab""],[class*=""sidebarRegion""] [role=""tab""]";
        public static string SettingsTabs() => F(@"const t=q('" + SettingsRows + @"').filter(vis);
            return t.map((e,i)=>{ const r=e.getBoundingClientRect(); return {i, x:r.left+r.width/2, y:r.top+r.height/2, label:txt(e).slice(0,40), id:(e.getAttribute('data-list-item-id')||'').replace(/^settings-sidebar___/,'')}; });");
        /// <summary>Settings rows carry `data-list-item-id="settings-sidebar___&lt;key&gt;"` (language_and_time_panel, voice_and_video_panel, logout_sidebar_item…): language-independent.</summary>
        /// <summary>Settings → Notifications' "Enable Desktop Notifications" switch (`data-nav-anchor-key=desktop_notifications`, a hidden checkbox in a
        /// react-aria `label`): "on" | "off" | "none" (panel not shown).</summary>
        public static string SettingsSwitchState(string key) => F(@"const i=q1('[data-nav-anchor-key=""" + key + @"""] input[type=""checkbox""]'); return i?(i.checked?'on':'off'):'none';");
        /// <summary>The switch's pressable `label` (its hidden input's visible container), brought into view: a click toggles it.</summary>
        public static string SettingsSwitchCenter(string key) => F(@"const i=q1('[data-nav-anchor-key=""" + key + @"""] input[type=""checkbox""]'); const l=i?i.closest('label'):null; if(l) l.scrollIntoView({block:'center'}); return center(l);");
        public static string SettingsRowCenter(string key) => F(@"return center(q1('[data-list-item-id=""settings-sidebar___" + key + @"""]'));");
        /// <summary>Fields of the open settings panel: `data-nav-anchor-key` → label text (the `label` inside, else the first short text).</summary>
        public static string SettingsAnchors() => F(@"const d=q1('[role=""dialog""]')||document; return q('[data-nav-anchor-key]',d).filter(vis).map(e=>{ const l=q1('label',e); const t=l?txt(l):(q('*',e).map(x=>txt(x)).find(s=>s&&s.length<60)||''); return {key:e.getAttribute('data-nav-anchor-key'), label:t.slice(0,80)}; }).filter(x=>x.label);");
        /// <summary>Texts of the open context menu's items, in order.</summary>
        public static string MenuItemTexts() => F(@"return q('[role^=""menuitem""]').filter(vis).map(e=>txt(e).slice(0,60));");
        /// <summary>Center of the i-th friends tab (0 online, 1 all, 2 pending, 3 blocked, then Add Friend).</summary>
        public static string FriendsTabCenter(int i) => F(@"return center(q(S.FriendsTabs).filter(vis)[" + i + @"]||null);");
        /// <summary>Visible short texts of the DM sidebar that are not inside a row link (headers such as "Direct Messages").</summary>
        public static string DmSidebarTexts() => F(@"const l=q1('[data-list-id^=""private-channels""]')||q1('nav'); if(!l) return []; return q('*',l).filter(e=>vis(e)&&!e.closest('a')&&e.children.length===0).map(txt).filter(s=>s&&s.length<40);");
        /// <summary>First friends row: its center and the labels of its buttons with the friend's name removed ("Message &lt;name&gt;" → "Message"). Not visibility-filtered: the buttons sit in the DOM before hover.</summary>
        public static string FirstFriendRowButtons() => F(@"const row=q(S.FriendItems).find(vis); if(!row) return {ok:false}; const c=center(row);
            const scope=row.closest('li')||row.parentElement||row;   // people___<id> is the empty row button; Message / More are its siblings
            const name=txt(q1(S.RowName,scope)||q1('[class*=""username""]',scope)); const strip=s=>name?s.split(name).join('').replace(/\s{2,}/g,' ').trim():s;
            const labels=q('[role=""button""][aria-label],button[aria-label]',scope).map(e=>strip(e.getAttribute('aria-label')||'')); return Object.assign(c,{labels,name});");
        /// <summary>
        /// Center of the settings row whose text (as <see cref="SettingsTabs"/> reported it) equals `label`, scrolled into view first. Rows are
        /// keyed by their own text, not by index: clicking a group row expands sub-rows beneath it, and the list scrolls so rows below the fold
        /// report off-screen rects. The text is read from the page, never hard-coded.
        /// </summary>
        public static string SettingsTabCenter(string label) => F(@"const want=" + J(label) + @"; const t=q('" + SettingsRows + @"').filter(vis);
            return center(t.find(e=>txt(e).slice(0,40)===want)||null);");
        /// <summary>Text of the highlighted settings row (empty when none): tells whether a row click registered.</summary>
        public static string SettingsActiveTab() => F(@"const a=q('[role=""dialog""] [class*=""sectionList""] [class*=""active""],[class*=""sidebarRegion""] [role=""tab""][aria-selected=""true""]').find(vis); return a?txt(a).slice(0,30):'';");
        /// <summary>Number of open dialogs: a tab click that spawns a nested confirm (e.g. Log Out) raises it; the caller presses Escape.</summary>
        public static string DialogCount() => F(@"return q('[role=""dialog""]').filter(vis).length;");
        /// <summary>Center of the Voice &amp; Video picker under the field key (data-nav-anchor-key), the listbox button inside it.</summary>
        public static string SettingsPicker(string key) => F("const a=document.querySelector(" + J("[data-nav-anchor-key=\"" + key + "\"]") + @"); if(!a) return {ok:false, why:'no field'};
            const b=q1('[aria-haspopup=""listbox""],[role=""combobox""]',a); return b?center(b):{ok:false, why:'no picker in field'};");
        public static string ListboxOptions() => F(@"const lb=q('[role=""listbox""]').pop(); if(!lb) return [];
            return q('[role=""option""]',lb).map((e,i)=>{ const r=e.getBoundingClientRect(); return {i, label:txt(e).slice(0,120), isChecked:e.getAttribute('aria-selected')==='true', x:r.left+r.width/2, y:r.top+r.height/2}; });");
    }
}
