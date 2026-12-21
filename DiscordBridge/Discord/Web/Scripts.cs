using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>Page scripts. Reads = DOM queries; acts = one element, one event. No localized text at runtime. Selectors come from window.__dbS. The prelude (`F`) is shared by every part.</summary>
    public static partial class Scripts
    {
        // ------------------------------------------------------------------ prelude
        private const string P = @"
const S=window.__dbS||{}; const q=(s,r)=>Array.from((r||document).querySelectorAll(s)); const q1=(s,r)=>(r||document).querySelector(s);
const txt=e=>e?e.textContent.trim():''; const lab=e=>e?(e.getAttribute('aria-label')||txt(e)):'';
const vis=e=>{const c=getComputedStyle(e); return c.display!=='none'&&c.visibility!=='hidden'&&c.opacity!=='0';};
const RECT=/^M0,0L\d+,0L\d+,\d+L0,\d+z$/i;
const sig=b=>sigOf(b.querySelector('svg'));
const sigOf=svg=>{ if(!svg) return ''; const parts=[];
  svg.querySelectorAll('path,line,rect,circle,ellipse,polygon,polyline,use').forEach(el=>{ if(el.closest('clipPath,mask,defs')||!vis(el)) return;
    const g=n=>el.getAttribute(n)||''; const d=(g('d')||g('points')||g('href')||g('xlink:href')||[g('x1'),g('y1'),g('x2'),g('y2'),g('cx'),g('cy'),g('r'),g('x'),g('y'),g('width'),g('height')].join(',')).replace(/\s+/g,'');
    if(!d||RECT.test(d)||/^0,0,\d+,\d+$/.test(d)) return; parts.push(el.tagName.toLowerCase()+':'+d); });
  if(!parts.length) return ''; const str=parts.join('|'); let h=5381; for(let i=0;i<str.length;i++) h=((h<<5)+h+str.charCodeAt(i))|0; return (h>>>0).toString(36)+'#'+parts.length;};
const attrs=b=>['aria-checked','aria-pressed','aria-expanded','aria-selected','data-state'].map(a=>b.getAttribute(a)||'-').join(',');
const color=b=>{const svg=b.querySelector('svg'); if(!svg) return ''; const p=Array.from(svg.querySelectorAll('path,line,rect,circle')).find(e=>!e.closest('clipPath,mask,defs')&&vis(e)&&!RECT.test((e.getAttribute('d')||'').replace(/\s+/g,''))); if(!p) return '';
  const c=getComputedStyle(p); const f=(c.fill&&c.fill!=='none')?c.fill:c.stroke; return (f||'')+'/'+getComputedStyle(svg).color;};
const grp=a=>(S.Aliases&&S.Aliases[a])||[a];
const icons=a=>{const o=[]; grp(a).forEach(m=>((S.Icons&&S.Icons[m])||[]).forEach(x=>{if(!o.includes(x)) o.push(x);})); return o;};
const colorsOf=a=>{const o=[]; grp(a).forEach(m=>((S.IconColors&&S.IconColors[m])||[]).forEach(x=>{if(!o.includes(x)) o.push(x);})); return o;};
const findIconIn=(a,root)=>{const want=icons(a); if(!want.length) return null; let ms=q(S.Clickables,root).filter(b=>want.includes(sig(b)));
  if(ms.length&&(S.Ambiguous||[]).includes(a)){const cols=colorsOf(a); if(cols.length){const cm=ms.filter(b=>cols.includes(color(b))); if(cm.length) ms=cm;}}
  return ms.find(m=>!ms.some(o=>o!==m&&m.contains(o)))||null;};
const findIcon=a=>findIconIn(a,document);
const attrState=b=>{const c=b.getAttribute('aria-checked')||b.getAttribute('aria-pressed'); return c===null?null:(c==='true'||c==='mixed');};
const isOn=(a,b)=>{if(!b) return false; const s=attrState(b); if(s!==null) return s; const st=(S.IconStates||{})[a]; return !!st&&(st.On||[]).includes(sig(b));};
const center=(el,still)=>{if(!el) return {ok:false}; if(!still) el.scrollIntoView({block:'center',inline:'nearest'}); const r=el.getBoundingClientRect(); if(!r.width&&!r.height) return {ok:false,why:'zero-size'}; let x=r.left+r.width/2, y=r.top+r.height/2; const rs=[...el.getClientRects()]; if(rs.length>1&&!rs.some(c=>x>=c.left&&x<=c.right&&y>=c.top&&y<=c.bottom)){ const f=rs.find(c=>c.width>0&&c.height>0); if(f){ x=f.left+f.width/2; y=f.top+f.height/2; } } return {ok:true,x,y};};
const cleanName=n=>{ if(!n) return ''; const c=n.cloneNode(true); q(S.NameNoise,c).forEach(x=>x.remove()); return txt(c); };
const nameOf=(row,l)=>{const t=cleanName(q1(S.NameNode,row))||cleanName(q1(S.RowName,row)); if(t) return t; return (l||'').split(' (')[0].split(',')[0].trim();};
const numOf=el=>{const b=q1(S.NumberBadge,el); const n=b?parseInt((txt(b).match(/\d+/)||['0'])[0],10):0; return isNaN(n)?0:n;};
const unreadOf=row=>!!q1(S.UnreadBadge,row)||numOf(row)>0;
// a `data:` src is Discord's blurred placeholder while the file loads, never the file
const imgOf=(root,sel)=>{const i=q(sel||'img[src]',root).find(x=>!/^data:/i.test(x.currentSrc||x.src||'')); return i?(i.currentSrc||i.src||''):'';};
// rows also hold nameplates, avatar decorations, clan badges; a default avatar is Discord's own /assets/<hash>.png in an avatar_* img
const isAv=i=>{ const u=i.currentSrc||i.src||'', c=i.className||''; return !/decoration|badge/i.test(c) && (/\/(avatars|channel-icons)\//.test(u) || (/avatar/i.test(c)&&/\/assets\//.test(u))); };
const avatarsOf=root=>root?q('img[src]',root).filter(isAv).map(i=>bigger(i.currentSrc||i.src)):[];
// voice-channel occupants paint the avatar as a CSS background on a userAvatar_* div, no <img>
const bgAvatar=root=>{ const a=root&&q1('[class*=""userAvatar""]',root); const m=a?(a.style.backgroundImage||getComputedStyle(a).backgroundImage||'').match(/url\(['""]?([^'"")]+)/):null; return m?bigger(new URL(m[1],location.href).href):''; };
const avatarOf=root=>avatarsOf(root)[0]||bgAvatar(root)||'';
const bigger=u=>u?u.replace(/\.webp(?=\?|$)/,'.png').replace(/([?&])size=\d+/,'$1size=256'):u;   // WPF has no WebP codec; the CDN serves the same avatar/icon as .png
// WPF cannot decode WebP: drop Discord's preview transcode (format=webp) and size parameters, keep the signature (ex/is/hm) the CDN requires;
// a `data:` URL (Discord's placeholder, a video's poster while it loads) is never the file: none
const plain=u=>{ if(!u||/^data:/i.test(u)) return ''; try{ const x=new URL(u); ['format','width','height','quality'].forEach(k=>x.searchParams.delete(k)); return x.toString(); }catch(e){ return u; } };
const sfCmp=(a,b)=>a.length!==b.length?a.length-b.length:(a<b?-1:a>b?1:0);
";
        internal static string F(string body) => "(()=>{" + P + body + "})()";
        private static string J(object o) => JsonConvert.SerializeObject(o);

        // ------------------------------------------------------------------ session
        public static string IsLoggedIn() => F("return !location.pathname.startsWith('/login') && !!q1(S.LoginMarker);");
        /// <summary>The user panel's leaf texts run display name, handle, status, custom status: the handle is the text right after the display name.</summary>
        // the account box alone: in voice the panel's first texts are the connection's (status, room) and the status rolls a `hovered_` too —
        // read there the account was "Voice Connected" (another account: the lists were dropped)
        public static string MeHandle() => F(@"const up=q1(S.UserPanel); if(!up) return ''; const p=q1('[class*=""accountPopoutButtonWrapper_""]',up)||up;
            const h=txt(q1('[class*=""panelSubtextContainer_""] [class*=""hovered_""]',p)); if(h) return h; const me=txt(q1(S.RowName,p));
            const ts=Array.from(p.querySelectorAll('*')).filter(e=>e.children.length===0&&e.textContent.trim()).map(e=>e.textContent.trim());
            const i=ts.indexOf(me); return i>=0&&ts[i+1]?ts[i+1]:(ts[1]||'');");
        public static string PageLanguage() => "document.documentElement.lang||''";
        public static string IsHome() => "location.pathname==='/channels/@me'||location.pathname.startsWith('/channels/@me/')";
        public static string IsFriendsPage() => "location.pathname==='/channels/@me'";
        // states the actions wait for instead of fixed delays
        public static string PathIs(string path) => "location.pathname===" + J(path);
        public static string PathUnder(string prefix) => "location.pathname.startsWith(" + J(prefix) + ")";
        /// <summary>A sidebar link under that path prefix is rendered (the sidebar of that server, or Home's DMs).</summary>
        public static string LinkIs(string href) => "!!document.querySelector('a[href=\"'+" + J(href) + "+'\"]')";
        public static string LinkUnder(string prefix) => "!!document.querySelector('a[href^=\"'+" + J(prefix) + "+'\"]')";
        public static string InDm() => "location.pathname.startsWith('/channels/@me/')";
        /// <summary>The quick switcher's input value, null when it is closed.</summary>
        public static string SwitcherValue() => F("const s=q1(S.QuickSwitcher), i=s&&q1('input',s); return i?i.value:null;");
        /// <summary>The quick switcher's rows: aria-label and the user id in an avatar URL (people only).</summary>
        public static string SwitcherRows() => F(@"const s=q1(S.QuickSwitcher); if(!s) return [];
            return q('[role=""option""]',s).map(r=>{ const a=q('img',r).map(i=>(i.getAttribute('src')||'').match(/\/avatars\/(\d+)\//)).find(m=>m); return {label:r.getAttribute('aria-label')||'', user:a?a[1]:null}; });");
        /// <summary>The one row with this label (and avatar user id, when given) as it is now: rows re-list while results arrive, an index went stale
        /// (a user's log: the pick landed on another DM).</summary>
        public static string CenterOfSwitcherRow(string label, string user) => F("const s=q1(S.QuickSwitcher); if(!s) return {ok:false, why:'closed'}; const L=" + J(label) + ", U=" + J(user) + @";
            const hit=q('[role=""option""]',s).filter(r=>(r.getAttribute('aria-label')||'')===L && (!U || q('img',r).some(i=>(i.getAttribute('src')||'').includes('/avatars/'+U+'/'))));
            return hit.length===1 ? center(hit[0]) : {ok:false, why:hit.length+' rows'};");
        // Friends page tabs other than Add Friend (`addFriend__`), in Discord's order: Online, All, [Pending], [Blocked]
        private const string ListTabs = "q(S.FriendsTabs).filter(t=>!/(^| )addFriend_/.test(t.className))";
        public static string FriendsListTabCount() => F("return " + ListTabs + ".length;");
        /// <summary>The Friends tab panel shown (`&lt;key&gt;-tab`), "" when none.</summary>
        public static string FriendsPanelId() => F("const p=document.querySelector('[role=\"tabpanel\"][id$=\"-tab\"]'); return p?p.id:'';");
        public const string AddFriendTab = "[role=\"tab\"][class*=\"addFriend_\"]";
        public const string AddFriendInput = "#add_friend-tab [class*=\"addFriendInput_\"] input";
        public const string AddFriendSubmit = "#add_friend-tab [class*=\"addFriendUsernameRow_\"] button[type=\"submit\"]";
        /// <summary>The Add Friend form: typed value, refused (`errorWithBg_`), sent (`successWithBg_`, **spike**), Discord's message (the node after the input wrapper).</summary>
        public static string AddFriendState() => F(@"const p=document.getElementById('add_friend-tab'); if(!p) return null; const w=q1('[class*=""addFriendInputWrapper_""]',p), i=q1('[class*=""addFriendInput_""] input',p);
            const has=k=>!!w&&new RegExp('(^| )'+k).test(w.className); const m=w&&w.nextElementSibling;
            const cap=!!q1('[role=""dialog""] [class*=""captchaContainer_""]'); const d=cap?null:q('[role=""dialog""]').filter(x=>q1('[class*=""actionBar_""]',x)).pop(), sub=d&&q1('[class*=""headerSubtitle_""]',d);
            return {value:i?i.value:null, err:has('errorWithBg_'), ok:has('successWithBg_'), msg:m?txt(m).slice(0,200):'', captcha:cap, dialog:sub?txt(sub).slice(0,200):null};");
        /// <summary>No Discord modal over the page (a captcha or the "Friend request failed" dialog), so presses reach it again.</summary>
        public static string NoModal() => F("return !q1('[role=\"dialog\"]');");
        /// <summary>First + last rendered sidebar row ids: changes once a scroll step rendered new rows.</summary>
        public static string ChannelRowsKey() => F("const r=q(S.ChannelRows); return r.length ? (r[0].getAttribute('data-list-item-id')||'')+'|'+(r[r.length-1].getAttribute('data-list-item-id')||'')+'|'+r.length : '';");
        public static string ComposerTextIs(string text) => F("const b=q1(S.Composer); return !!b && b.innerText.replace(/\\uFEFF/g,'').trim()===" + J(text) + ".trim();");
        /// <summary>Rendered message count + newest id: changes once a page of older messages rendered.</summary>
        public static string MessagesKey() => F("const m=q(S.MessageItems); return m.length+'|'+(m.length?m[0].id:'');");
        /// <summary>The newest rendered message's id (the list's last row), "" when none.</summary>
        public static string NewestRendered() => F("const m=q(S.MessageItems); return m.length?m[m.length-1].id.split('-').pop():'';");
        public static string SetSelectors(string json) => "window.__dbS=" + json + ";true";

        // ------------------------------------------------------------------ servers
        /// <summary>
        /// The column top to bottom: servers, and folder buttons (`guildsnav___&lt;folder id&gt;` with `aria-expanded`, `folder:&lt;id&gt;` rows: state + badges;
        /// name, color and servers come from Discord's stored folders). A server inside an open folder sits in `folder-items-&lt;folder id&gt;`.
        /// </summary>
        public static string Servers() => F(FolderFns + @"
            const seen=new Set();
            return q(S.GuildItems).map(el=>{
                const id=(el.getAttribute('data-list-item-id')||'').split('___')[1]||''; if(!/^\d+$/.test(id)||seen.has(id)) return null;
                if(isFolder(el)){ seen.add(id); return {id:'folder:'+id, isFolder:true, folder:id, name:'', expanded:el.getAttribute('aria-expanded')==='true', unread:unreadOf(el), mentions:numOf(el)}; }
                const dnd=el.closest('[data-dnd-name]')||el.querySelector('[data-dnd-name]');
                const ti=(el.matches('[role=""treeitem""][aria-label],a[aria-label]')?el:q1('[role=""treeitem""][aria-label],a[aria-label]',el));
                const img=q1('img[src]',el); const acr=q1('[class*=""acronym""]',el); const l=ti?lab(ti):(el.getAttribute('aria-label')||'');
                let name=dnd?dnd.getAttribute('data-dnd-name'):''; if(!name&&ti) name=l.split(',')[0].trim(); if(!name&&img&&img.alt) name=img.alt; if(!name&&acr) name=txt(acr); if(!name) name=l.split(',')[0].trim()||id;
                if(name===id||/\/avatars\/|\/channel-icons\//.test((img&&img.src)||'')) return null;   // a group DM parked in the guild bar: no label, avatar instead of a guild icon
                seen.add(id);
                return {id, name, label:l, icon:bigger(imgOf(el)), unread:unreadOf(el), mentions:numOf(el), folder:folderOf(el),
                        selected: el.getAttribute('aria-selected')==='true'||!!q1('[aria-selected=""true""],[class*=""selected""]',el)};
            }).filter(Boolean);");

        // ------------------------------------------------------------------ collectors
        private const string FolderFns = @"
            const isFolder=el=>el.hasAttribute('aria-expanded');
            const folderOf=el=>{ const g=el.closest('[id^=""folder-items-""]'); return g?g.id.slice(13):null; };";
        // a group row's subtext is "<n> <localized word>": its number is the member count (numOf reads only unread badges: it gave 0 for every group)
        private const string DmsC = @"
            const membersOf=row=>{ const t=q(S.FriendSubtext,row).map(txt).find(x=>/\d/.test(x)); return t?parseInt(/\d+/.exec(t)[0],10):0; };   // the first subtext match can be an avatar's empty status_
            const collect=()=>{ const seen=new Set();
              return q(S.DmLinks).map(a=>{ const id=(a.getAttribute('href')||'').split('/')[3]||''; if(!/^\d+$/.test(id)||seen.has(id)) return null; seen.add(id);
                const row=a.closest('li')||a; const l=lab(a); const sub=q1(S.FriendSubtext,row); const st=statusOf(row);
                const group=avatarsOf(row).length>1 || /\/channel-icons\//.test(avatarOf(row)) || (st==='unknown' && /\d/.test(txt(sub)));   // stacked avatars first: the front one can carry a status mask (group-dm fixture)
                return {id, name:nameOf(row,l), label:l, avatar:avatarOf(row), avatars:group?avatarsOf(row).slice(0,2):[], unread:unreadOf(row), mentions:numOf(row), status:group?'unknown':st, subtext:sub?txt(sub).slice(0,120):'', group:group, members:group?membersOf(row):0}; }).filter(Boolean); };";

        private const string StatusFn = @"
            const statusOf=row=>{ const ms=q(S.StatusMask,row).map(e=>e.getAttribute('mask')||''); for(const m of ms){ const mm=m.match(/status-(online|idle|dnd|offline|streaming|invisible)\b/i); if(mm) return mm[1].toLowerCase(); } return 'unknown'; };";   // mask ids also carry non-status suffixes (status-round)

        private static string ChannelsC(string g) => "const g=" + J(g) + @";
            const kindOf=(el,hasHref)=>{ if(el.closest(S.ThreadRow)) return 'thread';   // no href, like a voice row: the fallback below read it as voice
              const sg=sig(el); const CI=S.ChannelIcons||{}; for(const k in CI){ if((CI[k]||[]).includes(sg)) return k; } return hasHref?'text':'voice'; };
            const collect=()=>{ const seen=new Set(); const out=[]; let lastParent=null, cat=null, catName=null;
              // occupant: .voiceUser_* > focusTarget [aria-label=<name>[, <State>]] + userAvatar_* (background) + username_* + iconGroup_* (one svg per state: muted, then deafened beside it;
              // a stream's LIVE = badgeWrapper_ > `badge_ notification_`). Discord's Invite to Voice prompt is a voiceUser_ too (timer_ + label_, no username_): not a person
              const usersOf=row=>{ const li=row.closest('li')||row.parentElement; return q(S.VoiceUserRows,li).filter(u=>q1(S.VoiceUserName,u)).map(u=>{ const ft=q1('[aria-label]',u); const l=ft?ft.getAttribute('aria-label'):lab(u); const parts=l.split(/[,、，،]\s*/);
                const ig=q1('[class*=""iconGroup""]',u); const sgs=ig?q('svg',ig).map(sigOf).filter(Boolean):[]; const I=S.Icons||{}, T=S.TileIcons||{}; const has=(m,a)=>sgs.some(s=>(m[a]||[]).includes(s));
                const deaf=has(T,'deafened')||has(I,'deafen'); const mute=deaf||has(T,'muted')||has(I,'mute')||(sgs.length>0&&parts.length>1);   // an unlearned state icon next to a state word: muted
                return {name:cleanName(q1('[class*=""username""]',u))||parts[0], label:l, speaking:!!q1(S.SpeakingItems,u), avatar:avatarOf(u), muted:mute, deafened:deaf, streaming:!!q1(S.VoiceUserLive,u)}; }).filter(x=>x.name); };
              const push=(id,row,l,kind)=>{ const key=id||('label:'+nameOf(row,l)); if(seen.has(key)) return; seen.add(key); const th=kind==='thread'; if(!th) lastParent=key;
                const isV=(kind==='voice'||kind==='stage');
                out.push({id:key, guild:g, name:nameOf(row,l), label:l, kind, voice:isV, parent:th?lastParent:null, category:cat, categoryName:catName, unread:unreadOf(row), mentions:numOf(row), muted:mutedOf(row), users:isV?usersOf(row):[]}); };
              // muted in Discord: the row's li holds a modeMuted_ wrapper
              const mutedOf=row=>{ const li=row.closest('li')||row; return li.matches('[class*=""modeMuted_""]')||!!q1('[class*=""modeMuted_""]',li); };
              q(S.ChannelRows).forEach(el=>{ const id=(el.getAttribute('data-list-item-id')||'').split('___')[1]||''; if(!/^\d+$/.test(id)) return;
                // a category (channel group) header is the row with aria-expanded: div[role=button] > h3 name; its channels follow it in document order
                if(el.hasAttribute('aria-expanded')){ if(seen.has(id)) return; seen.add(id); const nm=txt(q1('h3',el))||lab(el).split(' (')[0]; cat=id; catName=nm; lastParent=null;
                  out.push({id, guild:g, name:nm, label:lab(el), kind:'category', voice:false, parent:null, category:null, categoryName:null, collapsed:el.getAttribute('aria-expanded')==='false', unread:false, mentions:0, muted:mutedOf(el), users:[]}); return; }
                const a=el.matches('a[href]')?el:q1('a[href]',el); const l=lab(el.hasAttribute('aria-label')?el:(q1('[aria-label]',el)||el)); push(id, el, l, kindOf(el,!!a)); });
              return out; };";

        private const string MembersC = @"
            const memberName=e=>{ const t=cleanName(q1(S.MemberName,e)); return t||nameOf(e,lab(e)); };
            // under the name: subText_ > an activity (textWithIconContainer_: icon + the name shown, Discord's phrase in aria-label; a hiddenVisually_ tooltip copy
            // beside it) and/or a custom status (customStatusContent_, or an emoji alone in truncated_); a server emoji = <:name:id>, a standard one its character
            const lineOf=n=>{ let s=''; const w=x=>{ if(x.nodeType===3){ s+=x.nodeValue; return; } if(x.nodeType!==1||/hiddenVisually_/.test(x.getAttribute('class')||'')) return;
                if(x.tagName==='IMG'){ const id=x.getAttribute('data-id'), nm=(x.getAttribute('alt')||'').replace(/^:|:$/g,''); s+=id&&/^\d+$/.test(id)?'<:'+(nm||'_')+':'+id+'>':(x.getAttribute('data-name')||x.getAttribute('alt')||''); return; }
                x.childNodes.forEach(w); }; w(n); return s.replace(/\s+/g,' ').trim().slice(0,160); };
            const activityOf=e=>{ const sub=q1('[class*=""subText_""]',e); if(!sub) return {activity:null, activityLabel:null, customStatus:null};
              const ic=q1('[class*=""textWithIconContainer_""]',sub), tip=ic&&ic.parentElement&&ic.parentElement.nextElementSibling;
              const a=ic?(lineOf(q1('[class*=""truncated_""]',ic)||ic)||(tip&&/hiddenVisually_/.test(tip.getAttribute('class')||'')?txt(tip).slice(0,160):'')):'';
              const cs=q1('[class*=""customStatusContent_""]',sub)||(ic?null:q1('[class*=""truncated_""]',sub)); const c=cs?lineOf(cs):'';
              return {activity:a||null, activityLabel:a?(ic.getAttribute('aria-label')||null):null, customStatus:c||null}; };
            const dmParticipants=()=>{ if(!location.pathname.startsWith('/channels/@me/')) return []; const h=q1('header h1, section h1, [class*=""title""] h1, h1'); const n=txt(h); return n?[{id:null, name:n, label:'dm-participant', avatar:'', status:'unknown'}]:[]; };
            // group header: membersGroup_ h3 (server: membersGroupName_ + a span holding the count; its hiddenVisually_ sentence is skipped) or h2 (group DM: text ending in the count)
            const groupOf=h=>{ const t=txt(q1('[class*=""membersGroupHeader""]',h)||h); const m=t.match(/(\d+)\D*$/);
              const nm=txt(q1('[class*=""membersGroupName""]',h))||(m?t.slice(0,m.index):t).replace(/[\s\p{P}\p{S}]+$/u,'').trim();
              return nm?{id:'category:'+nm, name:nm, label:nm, kind:'category', count:m?+m[1]:0, avatar:'', status:'unknown'}:null; };
            const collect=()=>{ const root=q1(S.MembersRoot); if(!root) return dmParticipants(); let items=q(S.MemberItems+', '+S.MemberGroup,root); if(!items.length) items=Array.from(root.children); const seen=new Set(); let cat=null;
              return items.map(e=>{ if(e.matches(S.MemberGroup)){ const g=groupOf(e); if(!g||seen.has(g.id)) return null; seen.add(g.id); cat=g.name; return g; } if(e.closest(S.MemberGroup)) return null;
                const id=(e.getAttribute('data-list-item-id')||'').split('___')[1]||''; const n=memberName(e); if(!n) return null; const key=id||n; if(seen.has(key)) return null; seen.add(key);
                const av=q1('[role=""img""][aria-label]',e), handle=av?(av.getAttribute('aria-label')||'').split(',')[0].trim():'';   // avatar: <username>, <Status> (as friend rows)
                return Object.assign({id:id||null, username:handle||null, name:n, label:lab(e), avatar:avatarOf(e), status:statusOf(e), categoryName:cat}, activityOf(e)); }).filter(Boolean); };";

        private const string FriendsC = @"
            const collect=()=>{ const root=q1(S.FriendsList); const items=q(S.FriendItems,root||document); const seen=new Set();
              return items.map(el=>{ const id=(el.getAttribute('data-list-item-id')||'').split('___').pop(); if(!/^\d+$/.test(id)||seen.has(id)) return null; seen.add(id);
                const row=el.closest('[role=""listitem""]')||el.parentElement||el;   // people___<id> sits on an empty row button; the name/avatar/status live in the sibling content
                const sub=q1(S.FriendSubtext,row); const av=q1('[role=""img""][aria-label]',row), handle=av?(av.getAttribute('aria-label')||'').split(',')[0].trim():'';   // avatar: <username>, <Status>
                return {id, username:handle||null, name:nameOf(row,lab(el)), status:statusOf(row), subtext:sub?txt(sub).slice(0,120):'', avatar:avatarOf(row), label:lab(el).slice(0,160)}; }).filter(Boolean); };";

        private static string PostsC(string g, string c) => "const g=" + J(g) + ";const c=" + J(c) + @";
            const collect=()=>{ const seen=new Set(); const out=[]; const main=q1(S.MainArea)||document; const cards=q(S.PostItems,main); const src=cards.length?cards:q('a[href^=""/channels/'+g+'/""]',main);
              src.forEach(el=>{ if(el.closest('nav,[class*=""sidebar""],[data-list-id^=""channels""]')) return; const a=el.matches('a[href]')?el:q1('a[href^=""/channels/""]',el);
                let id=a?((a.getAttribute('href')||'').split('/')[3]||''):((el.getAttribute('data-list-item-id')||el.getAttribute('data-item-id')||'').split('___').pop());
                if(!/^\d+$/.test(id)||id===c||seen.has(id)) return; seen.add(id);
                // Discord's card (same classes on Discord Desktop): the title without its new badge, tag pills, author, first message, count, age, reaction, thumbnail
                const k=el.closest('[class*=""mainCard_""]')||q1('[class*=""mainCard_""]',el)||el; const t=q1('[class*=""postTitleText_""]',k)||q1(S.PostTitle,el);
                const r=q1('[class*=""reactionInner_""]',k), ri=r&&q1('img',r), alt=ri?(ri.getAttribute('alt')||''):'', rsrc=ri?(ri.getAttribute('src')||''):'';
                const th=q1('img[class*=""thumbnailOverride_""]',k);
                out.push({id, guild:g, channel:c, title:own(t,'[class*=""newBadge""]')||lab(el).split('\n')[0].trim(), label:lab(el).slice(0,200), unread:unreadOf(el),
                  author:txt(q1('[class*=""author_""] [class*=""name_""]',k)), preview:own(q1('[id^=""message-content-""]',k),'time,[class*=""timestamp""]').slice(0,300),
                  count:+(txt(q1('[class*=""messageCountText_""]',k)).replace(/\D/g,''))||0, age:txt(q1('[class*=""footer_""] > [class*=""text-sm/normal""]',k)),
                  tags:q('[class*=""tags_""] [class*=""pill_""]',k).map(txt).filter(Boolean), thumb:th?plain(th.getAttribute('src')||''):null,
                  reaction:ri?{emoji:/^[\w~]+$/.test(alt)?':'+alt+':':alt, count:+(txt(r).replace(/\D/g,''))||0, url:rsrc.indexOf('/emojis/')>=0?rsrc.split('?')[0]:null}:null}); });
              return out; };
            const own=(e,skip)=>{ if(!e) return ''; let s=''; const w=n=>{ if(n.nodeType===3) s+=n.nodeValue; else if(n.nodeType===1&&!n.matches(skip)) n.childNodes.forEach(w); }; w(e); return s.replace(/\s+/g,' ').trim(); };";

        // ------------------------------------------------------------------ virtual list steps
        private static string Step(string collector, string anchorSel, double top) => F(collector + @"
            const anchor=q1(" + J(anchorSel) + @");
            const isSc=e=>{ if(!e||e===document.body) return false; const cs=getComputedStyle(e); return /(auto|scroll)/.test(cs.overflowY) && e.scrollHeight>e.clientHeight+1; };
            let sc=null; if(anchor){ if(isSc(anchor)) sc=anchor; if(!sc){ let p=anchor.parentElement; while(p&&p!==document.body){ if(isSc(p)){sc=p;break;} p=p.parentElement; } } if(!sc){ sc=Array.from(anchor.querySelectorAll('*')).find(isSc)||null; } }
            const t=" + top.ToString(System.Globalization.CultureInfo.InvariantCulture) + @"; if(sc && t>=0) sc.scrollTop=t;
            const items=collect(); const ready=!!anchor&&(items.length>0||!!q1('[class*=""emptyStateContainer_""],[class*=""privateChannelsHeaderContainer_""]',anchor));
            return {items, ready, top:sc?sc.scrollTop:0, max:sc?(sc.scrollHeight-sc.clientHeight):0, step:sc?sc.clientHeight:0, found:!!sc,
                    scroller:sc?(sc.tagName.toLowerCase()+'.'+String(sc.className).split(' ')[0]):null, anchor:anchor?anchor.tagName.toLowerCase()+'.'+String(anchor.className).split(' ')[0]:null};");

        public static string DmsStep(Selectors s, double top) => Step(StatusFn + DmsC, "[class*=\"privateChannels_\"], " + s.DmLinks, top);
        public static string ChannelsStep(Selectors s, string g, double top) => Step(ChannelsC(g), s.ChannelRows, top);
        public static string MembersStep(Selectors s, double top) => Step(StatusFn + MembersC, s.MembersRoot, top);
        public static string FriendsStep(Selectors s, double top) => Step(StatusFn + FriendsC, "[role=\"tabpanel\"][id$=\"-tab\"], " + s.FriendsList + ", " + s.FriendItems, top);
        // anchored on the cards only: the MainArea union matched a wrapper above the channel sidebar first, so "more posts" scrolled the sidebar
        public static string PostsStep(Selectors s, string g, string c, double top) => Step(PostsC(g, c), s.PostItems, top);

        // ------------------------------------------------------------------ one-round-trip poll
        /// <summary>
        /// Everything the light poll needs in ONE ExecuteScript: session, voice, composer, badges, in-view DM/channel
        /// unread, and only the rendered messages NEWER than lastId (snowflake compare) — cheap even in busy channels.
        /// </summary>
        /// <summary>
        /// DM call tiles: focusTarget_* overlays labeled "&lt;handle&gt;[, &lt;State&gt;]" inside callContainer_*; the tile's statusContainer_*
        /// holds the state icon — matched by learned signature (mute / deafen), never by the word. The word stays in `label` for display.
        /// Speaking: the avatar's `border_` (present while unmuted) gets an inline, animated green box-shadow; no class changes → its computed
        /// shadow's first color with alpha &gt; 0 (silent: `none` or `rgba(0, 0, 0, 0)`). Desktop cannot see it (UIA/IA2 expose no styles).
        /// </summary>
        private const string ParticipantsC = @"
            const ringOn=r=>{ if(!r) return false; const m=/rgba?\(([^)]*)\)/.exec(getComputedStyle(r).boxShadow||''); if(!m) return false; const v=m[1].split(',').map(parseFloat); return (v.length<4?1:v[3])>0; };
            const camOn=()=>{ const b=q(S.CallAttachedButtons)[1]; return b?[...b.classList].some(c=>c.startsWith('active_')):null; };
            // A DM call while someone streams, and every server room's call view: Discord's video grid, `tileChild_` > focusTarget_ ""<words>, [stream, ]<username>""
            // (username LAST, no state word); the streamer has a second, stream tile. Grid person = a non-stream tile, by the last token, once
            // (a streamer without one: by the stream's).
            // Server rooms: the sidebar's occupants are the people (display names, state) → no participants there (desktop parity).
            const streamTile=t=>!!q1('[class*=""streamPreview_""],[class*=""videoContainer_""],[class*=""liveIndicator_""]',t);
            const participants=()=>{ if(!(document.documentElement.getAttribute('data-db-path')||location.pathname).startsWith('/channels/@me/')) return []; const seen=new Set();   // a fixture page names its path (DumpPage)
              const ts=q(S.CallParticipants).map(t=>{ const grid=t.closest('[class*=""tileChild_""]'); return {t, grid, stream:!!grid&&streamTile(grid)}; });
              return ts.filter(x=>!x.stream).concat(ts.filter(x=>x.stream)).map(({t, grid})=>{
                const l=t.getAttribute('aria-label')||''; const parts=l.split(/[,、，،]\s*/).map(s=>s.trim()).filter(s=>s); const name=grid?parts[parts.length-1]:parts[0];
                if(!name||seen.has(name)) return null; seen.add(name); const box=t.parentElement||t;
                const sc=q1('[class*=""statusContainer""]',box); const sg=sc?sig(sc):''; const I=S.Icons||{}; const T=S.TileIcons||{}; const inSet=a=>((I[a]||[]).includes(sg)); const inTile=a=>((T[a]||[]).includes(sg));
                const deaf=inTile('deafened')||inSet('deafen'); const mute=deaf||inTile('muted')||inSet('mute');
                return {name, label:l, muted:mute, deafened:deaf, speaking:ringOn(q1('[class*=""border_""]',box)), avatar:avatarOf(box)}; }).filter(Boolean); };
            // voice effects (a soundboard sound or a voice reaction, ~6 s) on the call view's tiles: the tile's `border_` takes `voiceChannelEffect_`,
            // `voiceChannelEffectEmojiContainer_` > `img.voiceChannelEffectEmoji_` beside it; username = the tile label's last token
            const effects=()=>{ const o={}; for(const g of q('[class*=""tileChild_""]')){ if(!q1('[class*=""voiceChannelEffect_""]',g)) continue;
                const f=q1('[class*=""focusTarget_""]',g), parts=((f&&f.getAttribute('aria-label'))||'').split(/[,、，،]\s*/).map(s=>s.trim()).filter(s=>s), name=parts[parts.length-1]; if(!name||name in o) continue;
                const i=q1('img[class*=""voiceChannelEffectEmoji_""]',g); let e=null;
                if(i){ const m=(i.getAttribute('src')||'').match(/\/emojis\/(\d+)/), n=(i.getAttribute('data-name')||i.getAttribute('alt')||'').replace(/^:|:$/g,''); e=m?'<:'+(n||'_')+':'+m[1]+'>':(n||null); }
                o[name]=e; } return o; };
            // a call waiting for us, the desktop tier's rule: the join_ center button (voice, not video). Inside callContainer_ = the open DM's call
            // panel → that DM's id; else the ring popup (any view): the first ancestor holding a title_ element has the caller's name (the open DM is not the caller's)
            const incoming=connected=>{ if(connected) return {}; const b=q1(S.CallAnswerButton); if(!b) return {};
                const ring=!!q1(S.CallDismissButton);
                if(b.closest('[class*=""callContainer_""]')){ const m=location.pathname.match(/^\/channels\/@me\/(\d+)/); return {call:true, ring, id:m?m[1]:null}; }   // the open DM's panel
                for(let p=b.parentElement,i=0;p&&i<6;p=p.parentElement,i++){ const t=q1('[class*=""title_""]',p); if(t) return {call:true, ring, name:txt(t), video:q('[class*=""centerButton_""][class*=""join_""]',p).length>1}; }   // the popup root holds it; a video call's offers Join Video Call beside Join Call
                return {call:true, ring}; };";

        public static string PollSnapshot(string lastId, string guildId) => F(StatusFn + FolderFns + MessagesC + ParticipantsC + TypingC +ChannelsC(guildId ?? "0").Replace("const collect=", "const collectChannels=") + MembersC.Replace("const collect=", "const collectMembers=") + DmsC.Replace("const collect=", "const collectDms=") + FriendsC.Replace("const collect=", "const collectFriends=") + @"
            const last=" + J(lastId ?? "") + @";
            const loggedIn=!location.pathname.startsWith('/login') && !!q1(S.LoginMarker);
            const sw=q('[role=""switch""]',q1(S.UserPanel)||document);   // user panel switches: [0] mute, [1] deafen — aria-checked is the truth; an in-call button with the same icon is not
            const panel=q1(S.VoicePanel); const disc=findIcon('disconnect'); const mute=sw[0]||findIcon('mute'), deaf=sw[1]||findIcon('deafen'), share=findIcon('shareScreen');
            const voice={connected:!!panel||!!disc, camera:(!!panel||!!disc)?camOn():false, muted:isOn('mute',mute), deafened:isOn('deafen',deaf), sharing:isOn('shareScreen',share)||!!findIcon('stopStreaming'), channel:panel?txt(panel).slice(0,120):null, path:panel?((q1('a[href^=""/channels/""]',panel)||{getAttribute:()=>null}).getAttribute('href')):null,
                         speaking:q(S.SpeakingItems).map(e=>nameOf(e,lab(e))).filter(Boolean).slice(0,25), participants:participants(), effects:effects(), muteAttr:mute?attrs(mute):null, deafenAttr:deaf?attrs(deaf):null, ...(c=>({incomingCall:!!c.call, ringing:!!c.ring, incoming:c.id||null, incomingName:c.name||null, incomingVideo:!!c.video}))(incoming(!!panel||!!disc))};
            const b=q1(S.Composer); const disabled=b?(b.getAttribute('aria-disabled')==='true'||b.getAttribute('contenteditable')==='false'||b.getAttribute('aria-readonly')==='true'||!!b.closest('[aria-disabled=""true""]')):false;
            const ph=b?q1('[class*=""placeholder""],[data-slate-placeholder]',b.closest('form')||b.parentElement.parentElement||b.parentElement):null;
            const composer={present:!!b, editable:!!b&&!disabled, reason:!b?'no-composer':(disabled?'disabled':'ok'), placeholder:ph?txt(ph):null, lang:document.documentElement.lang||'', ...typingOf(b)};
            // the server column draws a badge in `lowerBadge_` beside its item, inside the item's `listItem_` row (never in the item: numOf read 0
            // for every pill, server and Home); an open folder's row holds its servers' rows → only the row's own badge
            const rowOf=el=>el.closest('[class*=""listItem_""]')||el;
            const colNum=el=>{ const row=rowOf(el); const b=q(S.NumberBadge,row).find(x=>x.closest('[class*=""listItem_""]')===row); const n=b?parseInt((txt(b).match(/\d+/)||['0'])[0],10):0; return Math.max(isNaN(n)?0:n, numOf(el)); };
            const colUnread=el=>unreadOf(el)||colNum(el)>0;
            const home=q1(S.HomeButton); const dms=q(S.DmLinks).map(a=>{ const id=(a.getAttribute('href')||'').split('/')[3]||''; if(!/^\d+$/.test(id)) return null; const row=a.closest('li')||a; return {id, unread:unreadOf(row), mentions:numOf(row), status:statusOf(row)}; }).filter(Boolean);
            // the server column: servers' badges, and DMs Discord parks there while they hold unread messages (an avatar instead of an icon)
            const servers=[]; q(S.GuildItems).forEach(el=>{ const id=(el.getAttribute('data-list-item-id')||'').split('___')[1]||''; if(!/^\d+$/.test(id)) return;
                if(isFolder(el)){ servers.push({id:'folder:'+id, unread:colUnread(el), mentions:colNum(el), collapsed:el.getAttribute('aria-expanded')!=='true'}); return; }
                const img=q1('img[src]',el); const row={id, unread:colUnread(el), mentions:colNum(el)};
                if(/\/avatars\/|\/channel-icons\//.test((img&&img.src)||'')){ const d=dms.find(d=>d.id===id); if(!d) dms.push({...row, status:null}); else { d.unread=d.unread||row.unread; d.mentions=Math.max(d.mentions,row.mentions); } } else servers.push(row); });
            const channels=" + J(guildId != null) + @"?collectChannels().map(c=>({id:c.id, unread:c.unread, mentions:c.mentions, users:c.voice?c.users:null, collapsed:c.kind==='category'?c.collapsed:null})):[];   // voice occupants every poll, not only on voice.users; group headers' state
            const main=q1(S.MessageList); const all=main?q(S.MessageItems,main):[]; const ids=all.map(li=>li.id.split('-').pop());
            let tail=[], recent=[]; if(all.length){ const full=collectMessages(main); tail=last?full.filter(m=>sfCmp(m.id,last)>0):full.slice(-30); recent=full; }   // every rendered row: edits and reactions anywhere in view refresh in place
            const up=q1(S.UserPanel); const meAvatar=avatarOf(up);
            const channel=all.length?all[0].id.split('-').slice(-2)[0]:null;
            const memberList=!!q1(S.MembersRoot);   // Discord's member panel open: its rendered rows every poll; closed: nothing
            const bounds=(anchor,items)=>{ if(!anchor||!items.length&&!q1('[class*=""emptyStateContainer_""],[class*=""privateChannelsHeaderContainer_""]',anchor)) return {top:false,end:false};
                const isSc=e=>e&&e!==document.body&&/(auto|scroll)/.test(getComputedStyle(e).overflowY)&&e.scrollHeight>e.clientHeight+1;
                let sc=anchor; while(sc&&sc!==document.body&&!isSc(sc)) sc=sc.parentElement;
                if(!isSc(sc)) sc=Array.from(anchor.querySelectorAll('*')).find(isSc);
                return {top:!sc||sc.scrollTop<=1,end:!sc||sc.scrollTop>=sc.scrollHeight-sc.clientHeight-1}; };
            const dmRoot=q1('[class*=""privateChannels_""]'); const dmList=dmRoot?collectDms():null; const db=bounds(dmRoot,dmList);
            const fp=q1('[role=""tabpanel""][id$=""-tab""]'); const ft=fp?fp.id.replace(/-tab$/,''):null;
            const friendsTab=['online','all','pending','blocked'].includes(ft)?ft:null; const friends=friendsTab?collectFriends():null; const fb=friendsTab?bounds(fp,friends):{top:false,end:false};
            return {url:location.pathname, channel, loggedIn, voice, composer, homeMentions:home?colNum(home):0, dms, servers, channels, away:!!q1(S.JumpToPresent), rendered:ids.length, firstId:ids[0]||null, lastId:ids[ids.length-1]||null, tail, recent, ids:ids.slice(-200), me, meAvatar,
                    memberList, members:memberList?collectMembers():null, dmList, dmListTop:db.top, dmListEnd:db.end,
                    friends, friendsTab, friendsTop:fb.top, friendsEnd:fb.end};");

        /// <summary>Health probe: counts for the selectors everything depends on + whether learned icons resolve. Cheap.</summary>
        public static string Health() => F(@"
            const c=s=>{ try{ return document.querySelectorAll(s).length; }catch(e){ return -1; } };
            const home=location.pathname.startsWith('/channels/');
            return {path:location.pathname, loggedIn:!location.pathname.startsWith('/login')&&!!q1(S.LoginMarker),
                    guilds:c(S.GuildItems), dmLinks:c(S.DmLinks), channelRows:c(S.ChannelRows), messages:c(S.MessageItems), composer:c(S.Composer), userPanel:c(S.UserPanel),
                    muteIcon:!!findIcon('mute'), deafenIcon:!!findIcon('deafen'), inApp:home};");


        // ------------------------------------------------------------------ voice / icons
        public static string Voice() => F(ParticipantsC + @"const sw=q('[role=""switch""]',q1(S.UserPanel)||document);
            const panel=q1(S.VoicePanel); const disc=findIcon('disconnect'); const mute=sw[0]||findIcon('mute'), deaf=sw[1]||findIcon('deafen'), share=findIcon('shareScreen');
            return {connected:!!panel||!!disc, camera:(!!panel||!!disc)?camOn():false, muted:isOn('mute',mute), deafened:isOn('deafen',deaf), sharing:isOn('shareScreen',share)||!!findIcon('stopStreaming'), channel:panel?txt(panel).slice(0,120):null, path:panel?((q1('a[href^=""/channels/""]',panel)||{getAttribute:()=>null}).getAttribute('href')):null,
                    speaking:q(S.SpeakingItems).map(e=>nameOf(e,lab(e))).filter(Boolean).slice(0,25), participants:participants(), effects:effects(), iconsKnown:Object.keys(S.Icons||{}).filter(k=>icons(k).length>0), muteAttr:mute?attrs(mute):null, deafenAttr:deaf?attrs(deaf):null, ...(c=>({incomingCall:!!c.call, ringing:!!c.ring, incoming:c.id||null, incomingName:c.name||null, incomingVideo:!!c.video}))(incoming(!!panel||!!disc))};");
        /// <summary>Icon by learned signature, else the user panel's role=switch (0 mute, 1 deafen): the deafened-state icon was never learned, aria-checked needs no signature.</summary>
        public static string IconState(string a) => F("const a=" + J(a) + ";const sw=q('[role=\"switch\"]',q1(S.UserPanel)||document); const b=(a==='mute'?sw[0]:a==='deafen'?sw[1]:null)||findIcon(a); return b?isOn(a,b):null;");
        public static string CenterOfNthSwitchIn(string container, int i) => F("const c=q1(" + J(container) + "); return center(c?q('[role=\"switch\"]',c)[" + i + "]:null);");
        public static string ClickNthSwitchIn(string container, int i) => F("const c=q1(" + J(container) + "); if(!c) return false; const b=q('[role=\"switch\"]',c)[" + i + "]; if(!b) return false; b.click(); return true;");
        public static string ClickIcon(string a) => F("const e=findIcon(" + J(a) + "); if(!e) return false; e.click(); return true;");
        public static string IconPresent(string a) => F("return !!findIcon(" + J(a) + ");");
        public static string CenterOfIcon(string a) => F("return center(findIcon(" + J(a) + "));");
        public static string CenterOf(string sel) => F("return center(q1(" + J(sel) + "));");
        /// <summary>The emoji picker's cell for `name`, exactly: its `data-name` (primary shortcode), its `data-surrogates` (the emoji character itself —
        /// no words) or one of its label's shortcodes (":heart: :red_heart:"). Locked (Nitro) cells excluded. No scrolling (a layer).</summary>
        public static string CenterOfPickerCell(string name) => F("const n=" + J(name) + "; const code=':'+n+':';"
            + " const cells=q('#emoji-picker-grid [id^=\"emoji-picker-grid-\"] button').filter(b=>!q1('[class*=\"lockedEmoji_\"]',b));"
            + " const codes=b=>(b.getAttribute('aria-label')||q1('img',b)?.getAttribute('aria-label')||'').split(' ');"
            + " return center(cells.find(b=>b.dataset.name===n||b.dataset.surrogates===n||codes(b).includes(code))||null,true);");
        /// <summary>An id as a selector; an attribute selector takes any character (ids carry emoji: `message-add-reaction--🐙`).</summary>
        public static string IdSel(string id) => "[id=\"" + id.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"]";
        public static string FocusedIs(string sel) => F("const e=q1(" + J(sel) + "); return !!e && (document.activeElement===e || e.contains(document.activeElement));");
        public static string TextIs(string sel, string text) => F("const e=q1(" + J(sel) + "); return !!e && e.innerText.replace(/\uFEFF/g,'').trim()===" + J(text) + ".trim();");
        /// <summary>The row shows `text` as its own content and no inline editor (an edit was saved).</summary>
        /// <summary>A message's text and formatting as its row shows them (`textOf`); null while the row is missing or still being edited.</summary>
        public static string MessageRead(string id) => F(MessagesC + "const li=q1('li[id$=\"-'+" + J(id) + "+'\"]'); if(!li||q1('[role=\"textbox\"]',li)) return null; const fm=[]; const text=textOf(q1('[id=\"message-content-'+" + J(id) + "+'\"]',li),fm); return {text, formats:fm};");
        /// <summary>No scrollIntoView: menus and modals are layers above the chat, and a scroll underneath closes Discord's menus.</summary>
        // Discord's emoji picker (`#emoji-picker-tab-panel` > `#emoji-picker-grid`, rows virtualized): headers `header_` (role=button, the section's
        // name: a server's name for its own emojis; read from its `headerLabel_`, as `headerIcon_`'s svg draws an icon-less server's letters
        // and "DT" + the name read as another section), cells `#emoji-picker-grid-<col>-<row>` (aria-rowindex) > button: `data-id` (a server's emoji),
        // `data-name`, `data-animated`, `lockedEmoji_` on its img = not usable there. Read from the custom-status dialog, which every account has in
        // any view (a read-only channel has no message box): user panel `accountPopoutButtonWrapper_` → popout `accountPopout_` > the bubble (role=button)
        // or, with a status set, its Edit (Scripts.Presence) → dialog holding `#custom-status-input` > `emojiButton_` → the same picker. Escape per
        // layer, nothing saved.
        public const string ComposerEmojiButton = "[class*=\"channelTextArea\"] [class*=\"emojiButton_\"]";
        public const string AccountButton = "[class*=\"panels_\"] [class*=\"accountPopoutButtonWrapper_\"]";   // the button inside is 0x0; its wrapper is what shows
        public const string StatusEmojiButton = "[role=\"dialog\"]:has(#custom-status-input) [class*=\"emojiButton_\"]";
        private const string PickerC = @"const p=q1('#emoji-picker-tab-panel'), g=p&&q1('#emoji-picker-grid',p);
            const scrolls=e=>e.scrollHeight>e.clientHeight+40&&/(auto|scroll)/.test(getComputedStyle(e).overflowY);
            let sc=g; while(sc&&!scrolls(sc)) sc=sc.parentElement; if(!sc&&g) sc=q('*',g).find(scrolls);";
        public static string EmojiPickerTop() => F(PickerC + "if(!sc) return false; sc.scrollTop=0; return true;");
        /// <summary>
        /// The rendered headers (with the row of the first cell after each, the Nitro class server headers carry, how many of the rendered cells
        /// after each are server emojis) and server-emoji cells, then one viewport down; done = it did not move.
        /// `toggles` = cells whose `emojiItem_` button holds no emoji (no `data-id`/`data-name`): a server section's "View all" / "View less" cell;
        /// while one not in `seen` renders, the step does not scroll (the caller decides and presses). `wait` = the rows for the scrolled-to
        /// viewport are not rendered yet (they follow the scroll after a frame or more: read at once, the step read the old rows and the next
        /// scroll skipped the new ones — live 317/365 of 389): nothing read, nothing scrolled.
        /// </summary>
        public static string EmojiPickerStep(System.Collections.Generic.IEnumerable<string> seen) => F(PickerC + "if(!sc) return null; const seen=" + J(seen) + ", headers=[], cells=[], toggles=[]; let pending=[], cur=null;"
            + " const sr=sc.getBoundingClientRect(), low=Math.max(-1e9,...q('[id^=\"emoji-picker-grid-\"]',g).map(e=>e.getBoundingClientRect()).filter(r=>r.height>0).map(r=>r.bottom));"
            + " if(sc.scrollTop+sc.clientHeight<sc.scrollHeight-2&&low<sr.bottom-48) return {headers,cells,toggles,done:false,wait:true};"
            + " q('*',g).forEach(e=>{ if(/(^| )header_/.test(String(e.className))&&e.getAttribute('role')==='button') pending.push({t:txt(q1('[class*=\"headerLabel_\"]',e)||e),nitro:/(^| )(active|inactive)NitroHeader_/.test(String(e.parentElement&&e.parentElement.className))});"
            + " else if(/^emoji-picker-grid-/.test(e.id)){ const row=+e.getAttribute('aria-rowindex'); pending.forEach(t=>{ cur={text:t.t,row,nitro:t.nitro,cells:0,custom:0}; headers.push(cur); }); pending=[]; if(cur) cur.cells++;"
            + " const b=q1('button',e); const id=b&&b.getAttribute('data-id'); if(id){ cells.push({row,id,name:b.getAttribute('data-name'),animated:b.getAttribute('data-animated')==='true',locked:!!q1('[class*=\"lockedEmoji_\"]',b)}); if(cur) cur.custom++; }"
            + " else if(b&&!b.getAttribute('data-name')&&/(^| )emojiItem_/.test(String(b.className))) toggles.push({row,id:e.id}); } });"
            + " if(toggles.some(t=>seen.indexOf(t.id)<0)) return {headers,cells,toggles,done:false};"
            + " const before=sc.scrollTop; sc.scrollTop=before+sc.clientHeight*0.8; return {headers,cells,toggles,done:sc.scrollTop===before};");
        /// <summary>The center of a rendered, uncovered emoji cell that does not carry Discord's hover mark (`emojiItemSelected_`); `label` = its cell id.</summary>
        public static string PickerHoverTarget() => F(PickerC + "if(!g) return {ok:false, why:'no grid'};"
            + " for(const b of q('[id^=\"emoji-picker-grid-\"] button[data-name]',g)){ if(/(^| )emojiItemSelected_/.test(String(b.className))) continue; const r=b.getBoundingClientRect(); if(!r.width) continue;"
            + " const x=r.left+r.width/2, y=r.top+r.height/2, h=document.elementFromPoint(x,y); if(h&&b.contains(h)) return {ok:true,x,y,label:b.closest('[id^=\"emoji-picker-grid-\"]').id}; }"
            + " return {ok:false, why:'no free cell'};");
        public static string PickerCellHovered(string cellId) => F("const b=q1(" + J(IdSel(cellId) + " button") + "); return !!b&&/(^| )emojiItemSelected_/.test(String(b.className));");
        public static string PopoutClosed(string sel) => F("return !q1(" + J(sel) + ");");
        public static string Present(string sel) => F("return !!q1(" + J(sel) + ");");
        /// <summary>
        /// Where to right-click for an element's context menu: inside the part its scrollers show (a message taller than the chat has its center
        /// outside; scrolled into view only when none of it shows), where the browser's hit test finds the element (not while the list still handles a
        /// scroll) and no link, channel-mention chip, mention, attachment or button lies (those open their own menu: a chip under the center cost the
        /// message menu) — of a grid over the visible part, the point nearest the center. `alt` = a second element to try (the whole row: a row
        /// without text has no `message-content-`; the attachments area's empty part opens the message menu).
        /// </summary>
        public static string MenuPoint(string sel, string alt) => F("const mpFree=(e,h)=>{ if(!h||!e.contains(h)) return false; const x=h.closest('a,button,img,video,svg,pre,code,input,[role=button],[role=link],[role=img],[role=switch],[role=checkbox],.channelMention,.mention,article,[class*=\"repliedMessage\"],h3'); return !x||x===e||!e.contains(x); };"
            + " const mpPick=e=>{ if(!e) return null; const r=e.getBoundingClientRect(); let t=Math.max(r.top,0), b=Math.min(r.bottom,innerHeight), l=Math.max(r.left,0), w=Math.min(r.right,innerWidth);"
            + " for(let a=e.parentElement;a&&a!==document.body;a=a.parentElement){ if(/(auto|scroll|hidden)/.test(getComputedStyle(a).overflowY)){ const ar=a.getBoundingClientRect(); t=Math.max(t,ar.top); b=Math.min(b,ar.bottom); l=Math.max(l,ar.left); w=Math.min(w,ar.right); } }"
            + " if(b-t<4||w-l<4) return {vis:false};"
            + " const cx=(l+w)/2, cy=(t+b)/2, pts=[]; for(let i=0;i<=8;i++) for(let j=0;j<=20;j++) pts.push([Math.round(l+2+(w-l-4)*j/20), Math.round(t+2+(b-t-4)*i/8)]);"
            + " pts.sort((p,o)=>Math.hypot(p[0]-cx,(p[1]-cy)*3)-Math.hypot(o[0]-cx,(o[1]-cy)*3));"
            // free 3 px around too: a point on a chip's edge read free (fractional box) and the click landed on the chip
            + " const ring=[[0,0],[3,0],[-3,0],[0,3],[0,-3]];"
            + " for(const p of pts) if(ring.every(d=>mpFree(e,document.elementFromPoint(p[0]+d[0],p[1]+d[1])))) return {ok:true,x:p[0],y:p[1]}; return {vis:true}; };"
            + " const mpE=q1(" + J(sel) + "), mpA=q1(" + J(alt) + "); if(!mpE&&!mpA) return {ok:false};"
            + " const mp1=mpPick(mpE); if(mp1&&mp1.ok) return mp1; const mp2=mpPick(mpA); if(mp2&&mp2.ok) return mp2;"
            + " if(!(mp1&&mp1.vis)&&!(mp2&&mp2.vis)){ (mpE||mpA).scrollIntoView({block:'center'}); return {ok:false,why:'scrolled'}; } return {ok:false,why:'no free point'};");
        /// <summary>`centerJs` read every 60 ms (the spacing that makes equal reads mean "still") until two reads in a row equal the one before, ≤ `tries`:
        /// a Promise of the center, else {ok:false, why}. Reads only.</summary>
        public static string Still(string centerJs, int tries) => "new Promise(res=>{let prev=null,still=0,n=0;const tick=()=>{let c;try{c=" + centerJs + ";}catch(e){c={ok:false,why:String(e)};}"
            + "still=c&&c.ok&&prev&&prev.ok&&c.x===prev.x&&c.y===prev.y?still+1:0;prev=c;n++;"
            + "if(still>=2)res(c);else if(n>=" + tries + ")res({ok:false,why:(c&&c.why)||(c&&c.ok?'kept moving':null)});else setTimeout(tick,60);};tick();})";
        public static string CenterOfLayer(string sel) => F("const e=q1(" + J(sel) + "); if(!e) return {ok:false};"
            // menus and modals fade/scale in; a click before they are fully shown can be ignored ("Add Reaction" opened no picker)
            + " for(let a=e;a&&a!==document.body;a=a.parentElement){ const cs=getComputedStyle(a); if(parseFloat(cs.opacity)<1||(cs.transform!=='none'&&!/^matrix\\(1, 0, 0, 1,/.test(cs.transform))) return {ok:false,why:'animating'}; }"
            + " return center(e, true);");
        public static string Click(string sel) => F("const e=q1(" + J(sel) + "); if(!e) return false; e.click(); return true;");
        public static string ClickLink(string href) => Click("a[href=\"" + href + "\"]");

        // ------------------------------------------------------------------ rows / targets
        private static string RowBy(string key) => "const k=" + J(key) + @"; let row=q1('[data-list-item-id=""channels___'+k+'""]'); if(!row) row=q(S.ChannelRows).find(r=>!r.hasAttribute('aria-expanded') && nameOf(r,lab(r))===k)||null;";
        public static string CenterOfChannelRow(string key) => F(RowBy(key) + "if(!row) return {ok:false, why:'row not found'}; return center(q1(S.RowName,row)||(row.hasAttribute('aria-label')?row:(q1('[aria-label]',row)||row)));");
        /// <summary>
        /// The channel sidebar is virtualized: rows far from the visible part are not in the DOM (a category header 30 rows down
        /// was "not found"). One step: 'found' when rendered, else scroll the sidebar (step 0 = to the top, then ~0.7 viewport down) or report 'end'.
        /// </summary>
        public static string RevealChannelRow(string key, int step) => F(RowBy(key) + @"if(row) return 'found';
            let e=q1(S.ChannelRows); while(e&&e!==document.body){ const cs=getComputedStyle(e); if(/(auto|scroll)/.test(cs.overflowY)&&e.scrollHeight>e.clientHeight) break; e=e.parentElement; }
            if(!e||e===document.body) return 'end';
            if(" + step + @"===0){ e.scrollTop=0; return 'moved'; }
            if(e.scrollTop+e.clientHeight>=e.scrollHeight-2) return 'end';
            e.scrollTop+=Math.max(100,e.clientHeight*0.7); return 'moved';");
        /// <summary>Home's DM list (virtualized: a list scrolled down renders no newest DMs): `found` once the DM's link renders, `moved` per step
        /// (0 = the top, then 0.7 viewports), `end` at the bottom.</summary>
        public static string RevealDmRow(string dmId, int step) => F("if(q1('a[href=\"/channels/@me/'+" + J(dmId) + "+'\"]')) return 'found';" + @"
            let e=q1('a[href^=""/channels/@me/""]'); while(e&&e!==document.body){ const cs=getComputedStyle(e); if(/(auto|scroll)/.test(cs.overflowY)&&e.scrollHeight>e.clientHeight) break; e=e.parentElement; }
            if(!e||e===document.body) return 'end';
            if(" + step + @"===0){ e.scrollTop=0; return 'moved'; }
            if(e.scrollTop+e.clientHeight>=e.scrollHeight-2) return 'end';
            e.scrollTop+=Math.max(100,e.clientHeight*0.7); return 'moved';");
        /// <summary>`RevealDmRow` for any virtualized list: `found` once `target` renders, else a step of the scroller around the first `anchor`.</summary>
        public static string RevealRow(string target, string anchor, int step) => F("if(q1(" + J(target) + ")) return 'found'; let e=q1(" + J(anchor) + @");
            while(e&&e!==document.body){ const cs=getComputedStyle(e); if(/(auto|scroll)/.test(cs.overflowY)&&e.scrollHeight>e.clientHeight) break; e=e.parentElement; }
            if(!e||e===document.body) return 'end';
            if(" + step + @"===0){ e.scrollTop=0; return 'moved'; }
            if(e.scrollTop+e.clientHeight>=e.scrollHeight-2) return 'end';
            e.scrollTop+=Math.max(100,e.clientHeight*0.7); return 'moved';");
        /// <summary>The rendered `sel` rows' count and outer ends: changes once a scroll step rendered.</summary>
        public static string RowsKey(string sel) => F("const r=q(" + J(sel) + "); return r.length ? r.length+'|'+r[0].outerHTML.length+'|'+(r[0].getAttribute('data-list-item-id')||r[0].textContent)+'|'+(r[r.length-1].getAttribute('data-list-item-id')||r[r.length-1].textContent) : '';");
        /// <summary>The rendered DM links' first/last href and count: changes once a scroll step rendered.</summary>
        public static string DmRowsKey() => F("const r=q('a[href^=\"/channels/@me/\"]'); return r.length ? r[0].getAttribute('href')+'|'+r[r.length-1].getAttribute('href')+'|'+r.length : '';");
        public static string ClickChannelRow(string key) => F(RowBy(key) + "if(!row) return false; (q1(S.Clickables,row)||q1('a',row)||row).click(); return true;");
        public static string CenterOfFriendsTab(int i) => F("return center(" + ListTabs + "[" + i + "]||null);");
        public static string CenterOfFriend(string userId) => F("const row=q1('[data-list-item-id$=\"___'+" + J(userId) + "+'\"]'); if(!row) return {ok:false, why:'friend row not rendered'}; return center(q1(S.RowName,row)||row);");
        /// <summary>One message's poll as `pollOf` reads it (null: not rendered / no poll).</summary>
        public static string PollState(string id) => F(MessagesC + "const li=q(S.MessageItems).find(x=>x.id.endsWith('-'+" + J(id) + ")); return li?pollOf(li):null;");
        /// <summary>
        /// A part of a message's poll (`pollPart`: answer n, vote, switch, results, total), scrolled into view; disabled = Discord's own `disabled`.
        /// Not ok while the hit test finds something else there: right after a conversation opens a `pointerCover_` lies over the chat (the first
        /// press on the voters total was lost that way).
        /// </summary>
        public static string CenterOfPollPart(string id, string part, int n = 0) => F(MessagesC + "const e=pollPart(" + J(id) + "," + J(part) + "," + n + "); if(!e) return {ok:false, why:'no " + part + "'}; if(e.disabled) return {ok:false, why:'disabled'};"
            + " const c=center(e); if(c.ok){ const h=document.elementFromPoint(c.x,c.y); if(!h||!e.contains(h)) return {ok:false, why:'covered'}; } return c;");
        /// <summary>`sel` centered in its scroller; not ok while the hit test finds something else there (`why` names it).</summary>
        public static string CenterOfUncovered(string sel) => F("const e=q1(" + J(sel) + "); if(!e) return {ok:false, why:'absent'}; const c=center(e); if(!c.ok) return c;"
            + " const h=document.elementFromPoint(c.x,c.y); return h&&e.contains(h)?c:{ok:false, why:'covered by '+(h?h.tagName+'.'+String(h.className).slice(0,60):'nothing')};");
        /// <summary>The hover toolbar's buttons in the message's row (`buttonsInner_` > `hoverBarButton_`, rendered only while hovered; Shift swaps the set).</summary>
        public static string HoverBarCount(string id) => F("const li=q(S.MessageItems).find(x=>x.id.endsWith('-'+" + J(id) + ")); return li?li.querySelectorAll('[class*=\"hoverBarButton_\"]').length:0;");
        public static string CenterOfMessage(string id) => F("const li=q(S.MessageItems).find(x=>x.id.endsWith('-'+" + J(id) + ")); return center(li);");
        public static string CenterOfReaction(string id, string emoji) => F(@"const li=q(S.MessageItems).find(x=>x.id.endsWith('-'+" + J(id) + @")); if(!li) return {ok:false, why:'message not rendered'};
            const e=" + J(emoji) + @".replace(/:/g,'').toLowerCase(); const r=q(S.ReactionItems,li).find(x=>{ const img=q1('img',x); const n=(img?(img.getAttribute('data-name')||img.getAttribute('alt')||''):txt(x)).replace(/:/g,'').toLowerCase(); return n===e||txt(x).includes(e); });
            return r?center(r,true):{ok:false, why:'no such reaction yet'};");

        // ------------------------------------------------------------------ learning / diagnostics
        public static string LearnIcons() => F(@"const out=[]; for(const a in (S.LearnLabels||{})){ const labels=S.LearnLabels[a]||[]; const el=q('[aria-label]').find(x=>labels.includes(x.getAttribute('aria-label')));
            const b=el?(el.matches(S.Clickables)?el:(el.closest('button,[role=""button""]')||el)):null; const g=b?sig(b):''; const st=b?attrState(b):null;
            out.push({action:a, label:b?el.getAttribute('aria-label'):labels.join(' / '), sig:g, color:b?color(b):'', state:st===null?'':(st?'on':'off'), found:!!b&&!!g}); } return out;");
        public static string LearnChannelKinds() => F(@"const out=[]; const pats=S.LearnChannelKinds||{};
            q(S.ChannelRows).forEach(el=>{ if(el.hasAttribute('aria-expanded')) return; const l=lab(el.hasAttribute('aria-label')?el:(q1('[aria-label]',el)||el)).toLowerCase(); const sg=sig(el); if(!sg) return;
              for(const k in pats){ if((pats[k]||[]).some(p=>p&&l.includes(p.toLowerCase()))){ out.push({kind:k, sig:sg, label:l}); break; } } }); return out;");
        public static string DumpControls() => F(@"const out=[]; const add=(where,sel)=>{ const c=q1(sel); if(!c) return; q(S.Clickables,c).forEach((b,i)=>out.push({where, i, sig:sig(b), color:color(b), label:b.getAttribute('aria-label')||'', role:b.getAttribute('role')||'', checked:attrs(b)})); };
            add('userPanel',S.UserPanel); add('voicePanel',S.VoicePanel); add('headerToolbar',S.HeaderToolbar); return out;");
        public static string DumpLabels() => F(@"const seen=new Set(); return q('[aria-label]').map(e=>({tag:e.tagName.toLowerCase(), role:e.getAttribute('role')||'', label:e.getAttribute('aria-label')})).filter(x=>{ const k=x.tag+'|'+x.role+'|'+x.label; if(seen.has(k)) return false; seen.add(k); return true; });");
        public static string Probe(string g) => F(@"const gg=" + J(g ?? "0") + @"; const out=[];
            Object.keys(S).forEach(k=>{ if(typeof S[k]!=='string') return; let sel=S[k]; try{ sel=sel.replace('{guild}',gg); out.push({name:k, selector:sel, count:document.querySelectorAll(sel).length, error:null}); }catch(e){ out.push({name:k, selector:sel, count:0, error:String(e.message||e)}); } });
            Object.keys(S.Icons||{}).forEach(a=>out.push({name:'icon:'+a, selector:(icons(a).length+' signature(s)'), count:findIcon(a)?1:0, error:icons(a).length?null:'not learned'})); return out;");
        public static string MembersDiag() => F(@"const root=q1(S.MembersRoot); if(!root){ const dm=location.pathname.startsWith('/channels/@me/'); return {root:false, dm, why:dm?'DM: 1:1 DMs have no member list (participants returned instead); group DMs need the Member List toggle':'MembersRoot matched nothing (member list hidden? window too narrow?)'}; }
            const r=root.getBoundingClientRect(); return {root:true, visible:r.width>0&&r.height>0, width:r.width, items:q(S.MemberItems,root).length, children:root.children.length, tag:root.tagName.toLowerCase(), listId:root.getAttribute('data-list-id')||''};");

        /// <summary>
        /// Snapshot of the DOM for test fixtures: computed display/visibility inlined (no stylesheets travel with it), scripts/styles/media removed,
        /// and when anonymized every text node, aria-label/alt/title and avatar/icon URL is replaced — ids, hrefs and structure stay.
        /// `data-db-build` = Discord's script bundle names (the web build: what changed when the hooks did).
        /// </summary>
        public static string DumpPage(bool anonymize) => "(()=>{try{const anon=" + (anonymize ? "true" : "false") + @";
            const src=document.documentElement; const root=src.cloneNode(true);
            const o=src.querySelectorAll('*'), c=root.querySelectorAll('*');
            for(let i=0;i<o.length&&i<c.length;i++){ const cs=getComputedStyle(o[i]); if(cs.display==='none') c[i].style.display='none'; else if(cs.visibility==='hidden') c[i].style.visibility='hidden'; if(cs.opacity==='0') c[i].style.opacity='0'; }
            root.querySelectorAll('script,style,link,iframe,video,audio,noscript,template').forEach(e=>e.remove());
            root.setAttribute('data-db-path', location.pathname); root.setAttribute('data-db-anon', String(anon)); root.setAttribute('data-db-captured', new Date().toISOString());
            root.setAttribute('data-db-build', [...document.scripts].map(e=>e.src||'').filter(u=>u.includes('/assets/')).map(u=>u.split('/').pop()).join(' '));
            if(anon){
              const x=s=>s.replace(/[^\s\d.,:;!?()@#\/\-]/g,'x');
              const w=document.createTreeWalker(root,NodeFilter.SHOW_TEXT); const nodes=[]; while(w.nextNode()) nodes.push(w.currentNode); nodes.forEach(n=>{ if(n.textContent.trim()) n.textContent=x(n.textContent); });
              const words=['aria-label','aria-description','aria-valuetext','alt','title','placeholder','data-dnd-name','data-text','data-username-with-effects','download'];
              root.querySelectorAll(words.map(a=>'['+a+']').join(',')).forEach(e=>words.forEach(a=>{ if(e.hasAttribute(a)) e.setAttribute(a, x(e.getAttribute(a))); }));
              root.querySelectorAll('a[href]').forEach(e=>{ const h=e.getAttribute('href'); if(!h.startsWith('/')) e.setAttribute('href', h.replace(/^(https?:\/\/[^\/]+).*$/, '$1/anon')); });
              // a GIF's or video's address stays on its wrapper after the player node is removed
              root.querySelectorAll('[data-safe-src]').forEach(e=>e.setAttribute('data-safe-src', e.getAttribute('data-safe-src').replace(/^(https?:\/\/[^\/]+).*$/, '$1/anon')));
              root.querySelectorAll('img,[style*=""url(""]').forEach(e=>{ ['src','srcset'].forEach(a=>{ if(e.hasAttribute(a)) e.setAttribute(a, e.getAttribute(a).replace(/https?:\/\/[^\s'"")]+/g, u=>u.replace(/\/(avatars|icons|app-icons|banners|guild-events|emojis|stickers)\/[^?\s]+/, '/$1/0/anon.png'))); }); if(e.style&&e.style.backgroundImage) e.style.backgroundImage='none'; });
              root.querySelectorAll('input,textarea').forEach(e=>{ e.value=''; e.removeAttribute('value'); });
            }
            return '<!doctype html>\n'+root.outerHTML; }catch(e){ return {error:String(e)}; } })()";
    }
}
