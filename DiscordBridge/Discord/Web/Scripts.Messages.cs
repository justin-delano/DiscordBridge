
namespace DiscordBridge
{
    /// <summary>Page scripts for the chat: message rows in full, pins, the scroller, the composer.</summary>
    public static partial class Scripts
    {
        /// <summary>Full message details: text with custom emoji as :name:, author id/avatar (carried across grouped rows),
        /// edited flag, links, attachments typed, embeds, stickers, reactions, reply preview, mine (author == own name).</summary>
        private const string MessagesC = @"
            // a discord.com/channels link = Discord's chip `channelMention`: segments, each opened by an icon (`imageIcon_` = the server's, a labeled svg = a
            // channel's or a message's; the aria-hidden chevron is none) → ""Server › #channel › 💬"" (a message segment has no name); labels never read
            const mentionText=m=>{ const seg=[]; const walk=n=>{ if(n.nodeType===3){ const v=n.nodeValue.replace(/[⁠﻿]/g,''); if(v){ if(!seg.length) seg.push({srv:true,n:''}); seg[seg.length-1].n+=v; } return; }
                if(n.nodeType!==1) return; const k=n.getAttribute('class')||'';
                if(/(^|\s)icon_/.test(k)&&n.getAttribute('aria-hidden')!=='true'){ seg.push({srv:/(^|\s)imageIcon_/.test(k),n:''}); return; }
                if(n.tagName.toLowerCase()==='svg') return; n.childNodes.forEach(walk); };
              m.childNodes.forEach(walk); return seg.map(x=>x.srv?x.n.trim():x.n.trim()?'#'+x.n.trim():'💬').filter(Boolean).join(' › '); };
            // the content's text; `f` (an array) collects Discord's formatting as spans over it ({at, len, kind, n, depth, lang, epoch}, UTF-16 offsets
            // into the trimmed text): tags b/i/u/s, `code` (inline) / `pre > code` (block, its language = the code's class token without a module hash),
            // `blockquote`, h1–h3, `small` (subtext), ul/ol > li (n = the number shown, 0 = bullet; depth), `spoilerContent_`, and a `timestamp`-class
            // node holding no `time` = a <t:…> timestamp (its words only). A block starts and ends a line; screen-reader text (`hiddenVisually_`:
            // a heading's trailing comma) is no text. The edited marker and a system row's time (a `timestamp` node with a `time`) are skipped.
            const textOf=(c,f)=>{ if(!c) return ''; let s='', brk=false; const add=v=>{ if(!v) return; if(brk&&s.length&&!s.endsWith('\n')&&!v.startsWith('\n')) s+='\n'; brk=false; s+=v; };
              const nl=()=>{ if(s.length&&!s.endsWith('\n')) s+='\n'; brk=false; };
              const span=(kind,o,body)=>{ if(brk) nl(); const sp=Object.assign({at:s.length,kind},o||{}); body(); sp.at=Math.min(sp.at,s.length); sp.len=s.length-sp.at; if(f&&sp.len>0) f.push(sp); };
              const tok=(n,t)=>new RegExp('(^|\\s)'+t).test(n.getAttribute('class')||'');
              let depth=0;
              const walk=n=>{ if(n.nodeType===3){ add(n.nodeValue); return; } if(n.nodeType!==1) return; const t=n.tagName; const kids=()=>n.childNodes.forEach(walk);
                if(t==='TIME'||n.matches(S.EditedMarker)||tok(n,'hiddenVisually_')) return;
                if(/timestamp/.test(n.getAttribute('class')||'')){ if(q1('time',n)) return; span('time',null,kids); return; }
                if(n.matches('.channelMention')){ add(mentionText(n)); return; }
                if(t==='IMG'){ add(n.getAttribute('alt')||''); return; }
                if(t==='BR'){ s+='\n'; brk=false; return; }
                if(t==='STRONG') return span('b',null,kids); if(t==='EM') return span('i',null,kids); if(t==='U') return span('u',null,kids);
                if(t==='S'||t==='DEL') return span('s',null,kids);
                if(t==='CODE') return span('code',null,kids);
                if(tok(n,'spoilerContent_')) return span('spoiler',null,kids);
                if(t==='PRE'){ const code=q1('code',n)||n; const lang=Array.from(code.classList).find(x=>x!=='hljs'&&!/_/.test(x)&&!/^scrollbar/i.test(x))||null;
                  nl(); span('pre',lang?{lang}:null,()=>add(code.textContent.replace(/\n$/,''))); brk=true; return; }
                if(t==='BLOCKQUOTE'){ nl(); span('quote',null,kids); brk=true; return; }
                if(/^H[1-3]$/.test(t)){ nl(); span('h',{n:+t[1]},kids); brk=true; return; }
                if(t==='SMALL'){ nl(); span('sub',null,kids); brk=true; return; }
                if(t==='UL'||t==='OL'){ nl(); depth++; kids(); depth--; brk=true; return; }
                if(t==='LI'){ const p=n.parentElement; const ol=p&&p.tagName==='OL'; const i=p?Array.from(p.children).filter(x=>x.tagName==='LI').indexOf(n):0;
                  nl(); span('li',{n:ol?(parseInt(p.getAttribute('start')||'1',10)||1)+i:0, depth:Math.max(1,depth)},kids); brk=true; return; }
                kids(); };
              c.childNodes.forEach(walk);
              const lead=s.length-s.replace(/^\s+/,'').length; const r=s.trim();
              if(f) for(let k=f.length-1;k>=0;k--){ const sp=f[k]; const a=Math.max(0,sp.at-lead), e=Math.min(r.length,sp.at+sp.len-lead); if(e<=a) f.splice(k,1); else { sp.at=a; sp.len=e-a; } }
              if(f) f.sort((x,y)=>x.at-y.at||y.len-x.len);
              return r; };
            const me=txt(q1(S.RowName,q1(S.UserPanel)||document.body));
            const strip=u=>u.split('?')[0];
            const reactionsOf=li=>q(S.ReactionItems,li).map(r=>{ const img=q1('img',r); const emoji=img?(img.getAttribute('data-name')||img.getAttribute('alt')||''):txt(r).replace(/\d+$/,'').trim(); const cn=q1('[class*=""reactionCount""]',r); const n=parseInt(((cn?txt(cn.lastElementChild||cn):txt(r)).match(/\d+/)||['1'])[0],10); const src=img?(img.currentSrc||img.src||''):''; return {emoji, count:isNaN(n)?1:n, me:r.getAttribute('aria-pressed')==='true'||/\bme\b|reacted/i.test(r.className), url:/\/emojis\/\d+/.test(src)?src:null}; });
            // one attachment renders as a media.discordapp.net preview <img> AND a cdn.discordapp.com file link around it: same path, other host
            const fileKey=u=>{ try{ return new URL(u).pathname; }catch(e){ return strip(u); } };
            // a video attachment by its file's extension (its link or the media proxy's frame of it), never a file card: Discord plays it
            const isVid=u=>{ try{ return /\.(mp4|webm|mov)$/i.test(new URL(u).pathname); }catch(x){ return false; } };
            const attachmentsOf=li=>{ const seen=new Set(); const out=[]; const add=(u,o)=>{ const k=fileKey(u); if(seen.has(k)) return; seen.add(k); out.push(o); };
              q('img[src*=""/attachments/""],img[src*=""media.discordapp.net""]',li).forEach(i=>{ if(i.closest(S.Sticker)||i.closest('article,[class*=""inlineMediaEmbed_""]')) return; const u=i.currentSrc||i.src; add(u,{type:isVid(u)?'video':'image', url:plain(u), name:isVid(u)?'':(i.alt||'')}); });
              // an embed's video (GIF links: an `images-ext-…/external/` proxy) belongs to the embed; an attachment lives under `/attachments/`
              q('video[src],video source[src]',li).forEach(v=>{ const u=v.src; if(v.closest('article,[class*=""inlineMediaEmbed_""]')||!/\/attachments\//.test(u)) return; add(u,{type:'video', url:u, name:''}); });
              // audio, ahead of the file rule (its download link is the same file): a voice message = `audio` beside a `waveform_` canvas in one mosaic
              // item, its length in `duration_` (0:03); an audio file = `wrapperAudio_` > `audio`, `metadataDownload_` (name), `metadataSize_`,
              // `durationTimeDisplay_` (-:-- until Discord loaded the file). Only the `source` carries the URL (preload=none)
              const secs=t=>/^\d+(:\d\d){1,2}$/.test(t)?t.split(':').reduce((a,b)=>a*60+ +b,0):null;
              q('audio',li).forEach(au=>{ if(au.closest('article')) return; const s=q1('source[src]',au); const u=(s&&s.src)||au.currentSrc||au.src||''; if(!/\/attachments\//.test(u)) return;
                const box=au.closest('[class*=""mosaicItem_""]')||au.parentElement; const voice=!!q1('[class*=""waveform_""]',box);
                const name=voice?u.split('/').pop().split('?')[0]:txt(q1('[class*=""metadataDownload_""]',box)||au);
                const shown=voice?txt(q1('[class*=""duration_""]',box)):(q('[class*=""durationTimeDisplay_""]',box).map(txt).pop()||'');
                const d=isFinite(au.duration)&&au.duration>0?au.duration:secs(shown);
                add(u,{type:'audio', url:u, name:decodeURIComponent(name), size:voice?null:(txt(q1('[class*=""metadataSize_""]',box))||null), voice:voice, durationSecs:d}); });
              // a file card (`fileWrapper_`, same classes in Discord Desktop): icon, `fileNameLink_` (the cdn href), the size beside it, hover buttons
              q('[class*=""fileWrapper_""]',li).forEach(w=>{ if(w.closest('article')) return; const a=q1('a[class*=""fileNameLink_""]',w)||q1('a[href*=""/attachments/""]',w); if(!a) return;
                const size=q('[class*=""fileInner_""] > *',w).filter(d=>!/(^|\s)filenameLinkWrapper_/.test(d.getAttribute('class')||'')).map(txt).join(' ').trim();
                add(a.href,{type:'file', url:a.href, name:txt(a), size:size||null}); });
              // a text file's preview (`textContainer_` > pre > code; `collapsedTextContainer_` = Discord's collapsed view), its `footer_`: `fileName_`, the
              // size after `nameContainer_`, `downloadAnchor_` (the cdn href; absent in Discord Desktop)
              q('[class*=""textContainer_""]',li).forEach(t=>{ const code=q1('code',t); const box=t.parentElement; const f=box?q1('[class*=""footer_""]',box):null; if(!code||!f) return;
                const a=q1('a[class*=""downloadAnchor_""]',f); const ns=q1('[class*=""nameSection_""]',f);
                const size=ns?Array.from(ns.children).filter(d=>!/(^|\s)nameContainer_/.test(d.getAttribute('class')||'')).map(txt).join(' ').trim():'';
                const o={type:'file', url:a?a.href:'', name:txt(q1('[class*=""fileName_""]',f)), size:size||null, preview:code.textContent};
                if(a) add(a.href,o); else out.push(o); });
              // an image not loaded yet (its img still the data: placeholder) has only its `originalLink_` (data-role=img): an image all the same
              q('a[href*=""/attachments/""]',li).forEach(a=>{ if(a.closest('article')) return; const u=a.href; if(a.getAttribute('data-role')==='img'){ add(u,{type:'image', url:plain(u), name:''}); return; } if(isVid(u)){ add(u,{type:'video', url:plain(u), name:''}); return; } add(u,{type:'file', url:u, name:txt(a)||u.split('/').pop().split('?')[0]}); });
              return out; };
            // cards (`article`) and bare media (`inlineMediaEmbed_`: an image link; a GIF = Tenor/Giphy MP4 in a looping `video`, its poster the still), in order;
            // a GIF is marked by its `embedVideo_` node, as on the desktop tier
            const embedsOf=li=>q('article,[class*=""inlineMediaEmbed_""]',li).map(a=>{ if(a.tagName!=='ARTICLE'){ const v=q1('video[loop]',a); return {title:'', description:'', url:'', image:plain(v?(v.poster||''):imgOf(a)), provider:'', video:v&&!/^data:/i.test(v.currentSrc||v.src||'')?(v.currentSrc||v.src||null):null, inline:true, gifv:!!q1('[class*=""embedVideo_""]',a)}; }
              // a card: the accent color = the article's inline `border-left-color` (none = Discord's default), `embedAuthor_` (name, icon, link),
              // the picture under `embedMedia_` (an image, a video's thumbnail), the small `embedThumbnail_` at its right, the description's formatting
              const df=[]; const d=textOf(q1('[class*=""embedDescription""]',a),df); const al=q1('a[class*=""embedAuthorNameLink""][href]',a); const ai=q1('img[class*=""embedAuthorIcon""]',a);
              return {title:txt(q1('[class*=""embedTitle""]',a)), description:d, formats:df.length?df:null, url:(q1('a[class*=""embedTitleLink_""][href]',a)||q1('a[href]',a)||{}).href||'',
                      image:plain(imgOf(a,'[class*=""embedMedia""] img[src]')), thumbnail:plain(imgOf(a,'[class*=""embedThumbnail""] img[src]'))||null, provider:txt(q1('[class*=""embedProvider""]',a)),
                      color:a.style.borderLeftColor?hex(getComputedStyle(a).borderLeftColor)||null:null, author:txt(q1('[class*=""embedAuthorName""]',a))||null, authorUrl:al?al.href:null, authorIcon:ai?plain(ai.currentSrc||ai.src)||null:null}; });
            // a bot's link buttons: `button[role=link]` with Discord's `launchIcon_` (the external-link mark) in the accessories, outside cards; no href
            // (the url comes from the cache); a Unicode emoji = an img whose alt is the character (its src an svg asset), a custom one's src /emojis/
            const buttonsOf=li=>q('[id^=""message-accessories-""] button[role=""link""]',li).filter(b=>!b.closest('article')&&q1('[class*=""launchIcon_""]',b)).map(b=>{ const i=q1('img',b); const cu=i&&/\/emojis\//.test(i.src||'');
              return {label:txt(q1('[class*=""label_""]',b)), emoji:i&&!cu?(i.getAttribute('alt')||null):null, emojiUrl:cu?(i.currentSrc||i.src):null}; });
            // a sticker: `stickerAsset_` with data-id / data-name / data-format-type, an img (PNG, APNG, GIF) or a canvas (Lottie: no image); its alt is a localized sentence
            const stickersOf=li=>q('[id^=""message-accessories-""] [data-type=""sticker""][data-id]',li).map(e=>({url:e.tagName==='IMG'?(e.currentSrc||e.src):'', name:e.getAttribute('data-name')||'', id:e.getAttribute('data-id'), format:+(e.getAttribute('data-format-type')||0)}));
            // text = textOf's walk over the link: the shown words (a masked link's own), found again in the message text in order
            // chips (no href) numbered in order: link.mention presses the n-th one in this message's content
            const linksOf=c=>{ if(!c) return []; let k=0; return q('a[href],.channelMention',c).filter(a=>a.matches('.channelMention')||!/\/attachments\//.test(a.href))
              .map(a=>a.matches('.channelMention')?{text:mentionText(a), mention:k++}:{text:textOf(a), url:a.href}).filter(l=>l.text); };
            // custom emoji in the row's own content (alt :name:, src …/emojis/<id>): name → image, the same map the desktop reads from IA2
            const emojisOf=c=>{ if(!c) return null; const o={}; let n=0; q('img[src*=""/emojis/""]',c).forEach(i=>{ const a=(i.getAttribute('alt')||'').replace(/^:|:$/g,''); if(a){ o[a]=i.currentSrc||i.src; n++; } }); return n?o:null; };
            // a poll (`pollContainer_`, same classes in Discord Desktop): question_, answer_ rows (role=checkbox = several may be chosen, radio = one;
            // the results view drops the role and adds votesData_ = count button + percent), bottomBar_ > detailsText_ = total button + time text
            const num=s=>{ const m=(s||'').replace(/[\s,.  ]/g,'').match(/\d+/); return m?parseInt(m[0],10):null; };
            const pollOf=li=>{ const p=q1('[class*=""pollContainer_""]',li); if(!p) return null;
              const box=q1('[class*=""answersContainer_""]',p)||p;
              const answers=q('[class*=""answer_""]',box).filter(a=>/(^|\s)answer_/.test(a.getAttribute('class')||'')).map((a,i)=>{
                const vd=q1('[class*=""votesData_""]',a); const img=q1('img',q1('[class*=""label_""]',a)||a);
                return {index:i+1, text:textOf(q1('[class*=""label_""]',a)), emoji:img?(img.currentSrc||img.src):null, selected:a.getAttribute('aria-checked')==='true', mine:/(^|\s)votedStyles_/.test(a.getAttribute('class')||''),
                        votes:vd?num(txt(q1('button',vd))):null, percent:vd?num(txt(q('div',vd).pop())):null}; });
              const roles=answers.length?q('[class*=""answer_""]',box).map(a=>a.getAttribute('role')).filter(Boolean):[];
              const dt=q1('[class*=""detailsText_""]',p); const tb=dt?q1('button',dt):null;
              const footer=dt?q(':scope > div',dt).map(txt).join(' ').replace(/[∙·•]/g,'').trim():'';
              // ended = the results view without any of Discord's `button_`s (Vote, Go back to vote, Remove Vote)
              const bar=q1('[class*=""bottomBar_""]',p); const acts=bar?Array.from(bar.children).filter(e=>e.tagName==='BUTTON'&&/(^|\s)button_/.test(e.getAttribute('class')||'')):[];
              const results=!!q1('[class*=""votesData_""]',p);
              return {question:txt(q1('[class*=""question_""]',p)), answers, multi:roles.length?roles[0]==='checkbox':null, total:tb?num(txt(tb)):null, footer, results, voted:answers.some(a=>a.mine), closed:results&&!!bar&&acts.length===0}; };
            // the poll's parts to press: answer n (1-based), Discord's Vote (`button_` + `primary_`), the view switch (`button_` + `secondary_` = Go back to
            // vote, or Remove Vote once voted), Show results (a `textButton_` outside `detailsText_`), the total (`detailsText_` > button: the voters dialog)
            const pollPart=(mid,part,n)=>{ const li=q(S.MessageItems).find(x=>x.id.endsWith('-'+mid)); const p=li?q1('[class*=""pollContainer_""]',li):null; if(!p) return null;
              const bar=q1('[class*=""bottomBar_""]',p); const own=bar?Array.from(bar.children).filter(e=>e.tagName==='BUTTON'):[];
              if(part==='answer') return q('[class*=""answer_""]',q1('[class*=""answersContainer_""]',p)||p).filter(a=>/(^|\s)answer_/.test(a.getAttribute('class')||''))[n-1]||null;
              if(part==='vote') return own.find(b=>/(^|\s)primary_/.test(b.getAttribute('class')||''))||null;
              if(part==='switch') return own.find(b=>/(^|\s)secondary_/.test(b.getAttribute('class')||'')&&/(^|\s)button_/.test(b.getAttribute('class')||''))||null;
              if(part==='results') return own.find(b=>/(^|\s)textButton_/.test(b.getAttribute('class')||''))||null;
              if(part==='total') return bar?q1('[class*=""detailsText_""] > button',bar):null;
              if(part==='votes'){ const a=pollPart(mid,'answer',n); return a?q1('[class*=""votesData_""] > button',a):null; }
              return null; };
            // a system row: the sentence beside its `iconContainer_` (a poll result's card and the time are not part of it); the one structural fact is a
            // poll result's winner (`victorAnswerText_`) — kind, people, target and call length come from Discord's HTTP cache (the anchors carry no href)
            const sysText=c=>{ const ic=q1('[class*=""iconContainer_""]',c); return textOf(ic&&ic.nextElementSibling||c); };
            const sysOf=li=>{ const w=q1('[class*=""victorAnswerText_""]',li); return w?{kind:'PollResult', winner:textOf(w)}:{kind:'Other'}; };
            // the row's extras, the same classes in Discord Desktop: `mentioned_` on the message element (pings you), the ""new"" divider right before
            // the row (`#---new-messages-bar`), in the header (`h3`, never the reply preview): the role color (`usernameColorOnName_`'s inline color),
            // the APP tag (`botTag_` without `botTagOP_`), the role icon (`roleIcon_`, `role-icons/<roleId>/`)
            const tok=(e,t)=>!!e&&new RegExp('(^|\\s)'+t).test(e.getAttribute('class')||'');
            const hex=s=>{ const m=/rgba?\((\d+),\s*(\d+),\s*(\d+)/.exec(s||''); return m?'#'+[1,2,3].map(i=>(+m[i]).toString(16).padStart(2,'0')).join(''):''; };
            // mention chips in the row's own content, in reading order: role chips (`roleMention_`; @everyone too; the role color when inline) and user
            // chips (`mention` without `roleMention_`, @name: no user id in the DOM); a chip inside another is the same chip
            const extrasOf=(li,u,c)=>{ const h=u?(u.closest('h3')||li):null; const own=e=>!e.closest(S.ReplyPreview);
              const nm=h?q('[class*=""usernameColorOnName_""]',h).find(own):null; const ri=h?q('img[class*=""roleIcon_""]',h).find(own):null; const prev=li.previousElementSibling;
              // what the row renders (outermost, never the reply preview's): attachment slots (`mosaicItem_`) and embeds — a removed one's old copy never fills it
              const outer=(sel)=>q(sel,li).filter(e=>own(e)&&!(e.parentElement&&e.parentElement.closest(sel))).length;
              return {slots:outer('[class*=""mosaicItem_""]'), embedsShown:outer('article[class*=""embedFull_""],[class*=""inlineMediaEmbed_""]'), mentionsMe:Array.from(li.children).some(e=>tok(e,'mentioned_')), firstUnread:!!prev&&prev.id==='---new-messages-bar', color:nm?hex(nm.style.color):'',
                      bot:!!h&&q('[class*=""botTag_""]',h).some(e=>own(e)&&tok(e,'botTag_')&&!tok(e,'botTagOP_')), roleIcon:ri?plain(ri.currentSrc||ri.src):null,
                      roles:c?q('[class*=""roleMention_""],.mention',c).filter(e=>(tok(e,'roleMention_')||e.classList.contains('mention'))&&!(e.parentElement&&e.parentElement.closest('.mention,[class*=""roleMention_""]')))
                        .map(e=>tok(e,'roleMention_')?{text:txt(e), color:hex(e.style.color)}:{text:txt(e), color:'', user:true}):[]}; };
            // a forward: Discord renders the forwarded message (its snapshot) inside the row's own accessories, a message content of its own there;
            // the row's own content stays empty (a forward carries no text). Nothing else in the accessories holds a message content.
            const forwardOf=(li,mid)=>{ const acc=li.querySelector('[id=""message-accessories-'+mid+'""]'); return acc?q1('[id^=""message-content-""]',acc):null; };
            // the thread box: a role=button child of the accessories holding `topLine_` > `name_` + `cta_` (Discord's count line), `bottomLine_` = the last
            // message; a thread started from a message has that message's id, a system row's id comes from the HTTP cache
            const threadOf=(li,mid,sys)=>{ const acc=li.querySelector('[id=""message-accessories-'+mid+'""]'); const b=acc?q('[role=button]',acc).find(e=>e.parentElement===acc&&q1('[class*=""topLine_""]',e)):null; if(!b) return null;
              const n=q1('[class*=""topLine_""] [class*=""name_""]',b), k=q1('[class*=""cta_""]',b), p=q1('[class*=""bottomLine_""]',b);
              return {id:sys?null:mid, name:n?txt(n):'', label:k?txt(k):'', preview:p?txt(p):''}; };
            let author=null, authorId=null, avatar='';
            const collectMessages=root=>q(S.MessageItems,root).map(li=>{
                if(li.matches(S.PendingMessage)||q1(S.PendingMessage,li)) return null;   // a just-sent row carries a temporary id until the server acks it: reading it would duplicate the message
                const idp=li.id.split('-'); const mid=idp.pop(), channel=idp.pop();
                const sys=!!q1('[class*=""systemMessage""]',li)||/systemMessage/.test(li.className||''); const u=q1(S.MessageAuthor,li); if(u){ author=cleanName(u); const idEl=li.querySelector('[data-author-id],[data-user-id]'); authorId=idEl?(idEl.getAttribute('data-author-id')||idEl.getAttribute('data-user-id')):(li.getAttribute('data-author-id')||null); const av=q(S.MessageAvatar,li).find(i=>isAv(i)&&!i.closest(S.ReplyPreview)); avatar=av?bigger(av.currentSrc||av.src):''; if(!authorId){ const am=/\/(?:avatars|users)\/(\d+)\//.exec(avatar); authorId=am?am[1]:null; } }
                // a reply row embeds the quoted message's own message-content-<otherId> first: address this row's content by its exact id
                const fwd=forwardOf(li,mid); const c=fwd||li.querySelector('#message-content-'+mid)||q1(S.MessageContent,li); const t=q1(S.MessageTime,li); const rep=q1(S.ReplyPreview,li);
                const repC=rep?q1('[id^=""message-content-""]',rep):null; const repAv=rep?q1('img[class*=""replyAvatar""]',rep):null;   // the quoted message's id and its author's avatar
                // the quote = that content, else Discord's placeholder in `repliedTextPreview_` (an attachment-only original); `[class*=repliedTextContent]` also matched the `repliedTextContentTrailingIcon_` svg beside it: an empty quote
                const repUser=rep?txt(q1('[class*=""username""]',rep)):''; const repText=rep?textOf(repC||q1('[class*=""repliedTextPreview""]',rep)||rep):'';
                const fm=[]; const text=sys?sysText(c):textOf(c,fm);
                return Object.assign({id:mid, channel, author:sys?'':author, authorId:sys?null:authorId, avatar, mine:!sys&&!!me&&author===me, text, formats:fm.length?fm:null, time:t?t.getAttribute('datetime'):null,
                        header:!!u, inDiscordEdit:!!q1('[data-slate-editor]',li), op:!!(u&&q1('[class*=""botTagOP_""]',u.closest('h3')||li)), edited:q(S.EditedMarker,li).some(e=>!e.closest('[class*=""repliedMessage""]')), links:linksOf(c), attachments:attachmentsOf(li), embeds:embedsOf(li), buttons:buttonsOf(li), stickers:stickersOf(li), reactions:reactionsOf(li), poll:pollOf(li), thread:threadOf(li,mid,sys), emojis:emojisOf(c), replyTo:rep?((repUser?repUser+': ':'')+repText).slice(0,160):null, replyId:repC?repC.id.slice(16):null, replyAvatar:repAv?bigger(repAv.currentSrc||repAv.src):null, system:sys, systemInfo:sys?sysOf(li):null, forwarded:!!fwd}, extrasOf(li,u,c));
            }).filter(Boolean);";

        public static string Dms() => F(StatusFn + DmsC + "return collect();");
        public static string Channels(string g) => F(ChannelsC(g) + "return collect();");
        public static string Members() => F(StatusFn + MembersC + "return collect();");
        public static string Friends() => F(StatusFn + FriendsC + "return collect();");
        public static string Posts(string g, string c) => F(PostsC(g, c) + "return collect();");
        public static string Messages() => F(MessagesC + "const main=q1(S.MessageList); return collectMessages(main||document);");
        /// <summary>The pins popout (same structure as on Discord Desktop): one `messageGroupCozy_` per message, id from its `message-timestamp-<mid>`.</summary>
        public static string PinsOpen() => F("return !!q1(S.PinsPopout);");
        public static string PinnedMessages() => F(MessagesC + @"const pop=q1(S.PinsPopout); if(!pop) return null;
            return q('[class*=""messageGroupCozy_""]',pop).map(g=>{ const t=q1('[id^=""message-timestamp-""]',g); if(!t) return null; const id=t.id.slice(18);
                const u=q1('[class*=""username_""]',g); return {id:id, author:u?cleanName(u):'', text:textOf(q1('[id=""message-content-'+id+'""]',g)), header:true}; }).filter(Boolean);");
        // ------------------------------------------------------------------ chat scrolling / state
        private const string ChatScroller = @"const list=q1(S.MessageList); if(!list) return {ok:false, why:'no message list'};
            let e=list; while(e && e!==document.body){ const cs=getComputedStyle(e); if(/(auto|scroll)/.test(cs.overflowY) && e.scrollHeight>e.clientHeight) break; e=e.parentElement; }
            if(!e || e===document.body) return {ok:false, why:'no scroller'};";
        public static string ScrollChatToTop() => F(ChatScroller + "const before=e.scrollTop, n=q(S.MessageItems).length; e.scrollTop=0; e.dispatchEvent(new Event('scroll',{bubbles:true})); return {ok:true, before, after:e.scrollTop, rendered:n};");
        public static string ScrollChatToBottom() => F(ChatScroller + "e.scrollTop=e.scrollHeight; e.dispatchEvent(new Event('scroll',{bubbles:true})); const jump=q1(S.JumpToPresent); if(jump){ (q1(S.Clickables,jump)||jump).click(); return {ok:true, jumped:true}; } return {ok:true, jumped:false};");
        /// <summary>Discord's "viewing older messages" bar (after a jump the newer rows render only back at the present): its last button. The bar
        /// is always in view; scrolling it "into view" moved the chat under it (the click then missed).</summary>
        public static string CenterOfJumpToPresent() => F("const b=q1(S.JumpToPresent); const c=b?q(S.Clickables,b):[]; return center(c.length?c[c.length-1]:b, true);");
        public static string JumpToPresentShown() => F("return !!q1(S.JumpToPresent);");
        /// <summary>The chat scrolled more than one viewport above its bottom (the VM's `ViewingOlder` rule): new rows are not rendered there.</summary>
        public static string ChatViewingOlder() => F(ChatScroller + "return e.scrollHeight-e.scrollTop-e.clientHeight>e.clientHeight;");
        /// <summary>Back at the newest rows already: no Jump To Present bar and the chat scrolled to its bottom (2 px slack).</summary>
        public static string ChatAtPresent() => F(ChatScroller + "return !q1(S.JumpToPresent) && e.scrollTop + e.clientHeight >= e.scrollHeight - 2;");
        /// <summary>
        /// The open message menu's quick reactions (`message-quickreact-<emoji id | index>`, menu order: the image, or the characters Discord draws
        /// without one) and, while the add-reaction submenu is open, its items (`message-add-reaction--<emoji id | characters>`, label ":name:").
        /// </summary>
        public static string QuickReactRead() => F(@"const it=(e,p)=>{ const img=e.querySelector('img'); const t=e.querySelector('.emoji-text'); const l=(e.textContent||'').trim();
                return {key:e.id.slice(p.length), src:img?(img.currentSrc||img.src):'', text:t?t.textContent:'', label:/^:[\w~-]+:$/.test(l)?l:''}; };
            return {slots:q('[id^=""message-quickreact-""]').map(e=>it(e,'message-quickreact-')), recent:q('[id^=""message-add-reaction--""]').map(e=>it(e,'message-add-reaction--'))};");
        /// <summary>The row's pills that are yours (aria-pressed, or `reactionMe_` on the pill): their emoji names (data-name / alt / text); null while
        /// the row is not rendered. A reaction of yours added or removed changes exactly this.</summary>
        public static string MyReactions(string mid) => F(@"const li=q(S.MessageItems).find(x=>x.id.endsWith('-'+" + J(mid) + @")); if(!li) return null;
            const me=r=>r.getAttribute('aria-pressed')==='true'||!!(r.closest('[class*=""reaction_""]')||r).className.match(/(^|\s)reactionMe_/);
            return q(S.ReactionItems,li).filter(me).map(r=>{ const img=q1('img',r); return ((img?(img.getAttribute('data-name')||img.getAttribute('alt')||''):txt(r).replace(/\d+$/,'')).replace(/:/g,'').trim().toLowerCase()); });");
        /// <summary>Discord's "new" divider sits right before the message's row (the reader's `firstUnread` rule).</summary>
        public static string FirstUnreadIs(string mid) => F("const li=document.querySelector('li[id$=\"-'+" + J(mid) + "+'\"]'); const p=li&&li.previousElementSibling; return !!p&&p.id==='---new-messages-bar';");

        /// <summary>Discord's typing announcer in the composer's form: the names are its `strong` nodes ("Several people…" has none).</summary>
        internal const string TypingC = @"
            const typingOf=b=>{ const f=b&&b.closest('form'); const t=f&&q1(S.Typing,f); if(!t) return {typing:[], typingAny:false};
                const names=q('strong',t).map(txt).filter(Boolean); return {typing:names, typingAny:names.length>0||txt(t)!==''}; };";

        public static string ComposerState() => F(TypingC + @"const b=q1(S.Composer); if(!b) return {present:false, editable:false, reason:'no-composer', placeholder:null, lang:document.documentElement.lang||''};
            const disabled=b.getAttribute('aria-disabled')==='true'||b.getAttribute('contenteditable')==='false'||b.getAttribute('aria-readonly')==='true'||!!b.closest('[aria-disabled=""true""]');
            const ph=q1('[class*=""placeholder""],[data-slate-placeholder]',b.closest('form')||b.parentElement.parentElement||b.parentElement);
            return {present:true, editable:!disabled, reason:disabled?'disabled':'ok', placeholder:ph?txt(ph):null, lang:document.documentElement.lang||'', ...typingOf(b)};");
        /// <summary>Where the message box sends: the channel of the first row in its own chat (`chatContent_`; a post beside its forum has its
        /// own box and rows), null while that chat renders no row (an empty channel), and the page path.</summary>
        public static string ComposerChannel() => F("const b=q1(S.Composer); const c=b&&b.closest(" + J("[class*='chatContent_']") + "); const r=c&&c.querySelector(" + J("li[id^='chat-messages-']") + ");"
            + " return {rows:r?r.id.split('-')[2]:null, path:location.pathname};");
        public static string FocusComposer() => F(@"const b=q1(S.Composer); if(!b) return 'no-composer'; b.focus(); const sel=window.getSelection(); if(sel&&b.lastChild){ const r=document.createRange(); r.selectNodeContents(b); r.collapse(false); sel.removeAllRanges(); sel.addRange(r); }
            return document.activeElement===b||b.contains(document.activeElement)?'ok':'focus-failed';");
        /// <summary>Height of the composer form: the reply bar is attached above the text box inside it, so arming a reply grows it.</summary>
        public static string ComposerFormHeight() => F("const b=q1(S.Composer); const f=b&&(b.closest('form')||b.parentElement); return f?f.getBoundingClientRect().height:0;");
        /// <summary>A reply is armed: the reply bar is visible, or the composer form grew since `before` (the bar's class stem is unverified).</summary>
        /// <summary>The reply bar's mention switch: `[role=switch]` holding the `mentionIcon_` svg, `aria-checked` = pings (server channels; a DM's bar has none).</summary>
        public static string ReplyPing() => F("const i=q1(" + J("[class*='mentionIcon']") + "); const s=i&&i.closest('[role=switch]'); if(!s) return {found:false};"
            + " return Object.assign(center(s,true),{found:true,on:s.getAttribute('aria-checked')==='true'});");
        public static string ReplyArmed(double before) => F("const b=q1(S.Composer); const f=b&&(b.closest('form')||b.parentElement); if(!f) return false; const bar=q1(S.ReplyBar,f)||q1(S.ReplyBar);"
            + " if(bar&&bar.getBoundingClientRect().height>0) return true; return f.getBoundingClientRect().height>" + before.ToString(System.Globalization.CultureInfo.InvariantCulture) + "+12;");
        /// <summary>The newest rendered row after `targetId` (pending rows included) and whether it carries a reply preview: proof the reply went out as one.</summary>
        public static string NewestAfter(string targetId) => F("const all=q(S.MessageItems,q1(S.MessageList)||document); const li=all[all.length-1]; if(!li) return {found:false};"
            + " const id=li.id.split('-').pop(); if(sfCmp(id," + J(targetId) + ")<=0) return {found:false}; return {found:true, id, reply:!!q1(S.ReplyPreview,li)};");
        public static string AutocompleteOpen() => F("const a=q1(S.Autocomplete); return !!a && a.getBoundingClientRect().height>0;");
        public static string PopoutOpen(string sel) => F("const a=q1(" + J(sel) + "); return !!a && a.getBoundingClientRect().height>0;");
        public static string VoiceConnected() => F("return !!q1(S.VoicePanel) || !!findIcon('disconnect');");
        /// <summary>The voice panel alone (every poll while the app runs: no icon scan).</summary>
        public static string VoicePanelShown() => "!!document.querySelector((window.__dbS||{}).VoicePanel||'[class*=\"rtcConnection\"]')";
        /// <summary>
        /// A promise of the facts that decide a call's sound: the page's microphone / camera permission, how many devices it lists, the voice
        /// panel's state tokens (`rtcConnectionStatus<State>_`, `rtcConnectionQuality<Level>_`: class names, any language), the panel's mute and
        /// deafen switches, the page's visibility. No text is read.
        /// </summary>
        public static string AudioFacts() => @"(async()=>{ const S=window.__dbS||{};
            const perm=async n=>{ try{ return (await navigator.permissions.query({name:n})).state; }catch(e){ return 'unknown'; } };
            let inputs=-1, outputs=-1; try{ const d=await navigator.mediaDevices.enumerateDevices(); inputs=d.filter(x=>x.kind==='audioinput').length; outputs=d.filter(x=>x.kind==='audiooutput').length; }catch(e){}
            const p=document.querySelector(S.VoicePanel||'[class*=""rtcConnection""]'); const cls=p?[p].concat(Array.from(p.querySelectorAll('[class*=""rtcConnection""]'))).map(e=>String(e.getAttribute('class')||'')).join(' '):'';
            const tokens=re=>Array.from(new Set(Array.from(cls.matchAll(re)).map(m=>m[1]).filter(t=>t&&t!=='Label'&&t!=='Wrapper')));
            const sw=Array.from((document.querySelector(S.UserPanel||'[class*=""panels""]')||document).querySelectorAll('[role=""switch""]')).map(e=>e.getAttribute('aria-checked'));
            return {mic:await perm('microphone'), cam:await perm('camera'), inputs, outputs, panel:!!p, rtc:tokens(/rtcConnectionStatus([A-Za-z]*)_/g), quality:tokens(/rtcConnectionQuality([A-Za-z]*)_/g),
                    mute:sw[0]||null, deafen:sw[1]||null, visible:document.visibilityState, focus:document.hasFocus()}; })()";
        /// <summary>The row Discord jumped to a moment ago: it wraps the `li` in `flash_ backgroundFlash_` under the list, `data-flash` "true" for ~4 s
        /// ("false" after; the wrapper stays). "" when none.</summary>
        public static string FlashedRow() => F("const li=q1('[class*=\"backgroundFlash\"][data-flash=\"true\"] > li[id^=\"chat-messages-\"]'); return li?li.id.split('-').pop():'';");
        /// <summary>A reply row's quote (`repliedTextPreview_`), only where the hit test finds it: while the chat scrolls (bringing the row into view
        /// does it) Discord lays `pointerCover_` over the rows and a press lands there, lost (1.5 s until the second press, measured).</summary>
        public static string CenterOfReplyQuote(string mid) => F("const e=q1('#message-reply-context-'+" + J(mid) + "+' [class*=\"repliedTextPreview\"]'); if(!e) return {ok:false,why:'no quote'};"
            + " const c=center(e); if(!c.ok) return c; const h=document.elementFromPoint(c.x,c.y); return h&&e.contains(h)?c:{ok:false,why:'covered'};");
        public static string CenterOfNth(string selector, int i) => F("return center(q(" + J(selector) + ")[" + i + "]||null);");
        /// <summary>The camera button's state: "on" | "off" | "none" (no call bar in view).</summary>
        public static string CameraIs() => F("const b=q(S.CallAttachedButtons)[1]; return !b?'none':[...b.classList].some(c=>c.startsWith('active_'))?'on':'off';");
        /// <summary>
        /// One attachment of a message row: the `mosaicItem_` holding its file path (a preview img and its cdn link share it), else a file name
        /// (`fileNameLink_` / `fileName_`) when no URL is known; exactly one. `part`: "count" (matching items, -1 = no row), "item" (its center: the
        /// hover target), "remove" (its `removeMosaicItemHoverButton_`, own messages only, once the hover shows it: opacity 1 up the tree).
        /// </summary>
        public static string AttachmentPart(string messageId, string url, string name, string part) => F(@"const li=q(S.MessageItems).find(x=>x.id.endsWith('-'+" + J(messageId) + @")); const part=" + J(part) + @";
            if(!li) return part==='count'?-1:{ok:false, why:'no row'};
            const key=u=>{ try{ return new URL(u,location.href).pathname; }catch(e){ return ''; } }; const path=" + J(url) + @"?key(" + J(url) + @"):''; const name=" + J(name ?? "") + @";
            const items=q('[class*=""mosaicItem_""]',li).filter(e=>/(^|\s)mosaicItem_/.test(e.getAttribute('class')||''));
            const hits=items.filter(it=>{ if(path) return q('a[href],img[src],video[src],video source[src]',it).some(e=>key(e.href||e.src)===path);
              const n=q1('a[class*=""fileNameLink_""],[class*=""fileName_""]',it); return !!name && !!n && txt(n)===name; });
            if(part==='count') return hits.length;
            if(hits.length!==1) return {ok:false, why:hits.length+' matching items'};
            if(part==='item') return center(hits[0]);
            const b=q1('[class*=""removeMosaicItemHoverButton_""]',hits[0]); if(!b) return {ok:false, why:'no remove button'};
            for(let a=b;a&&a!==li;a=a.parentElement) if(parseFloat(getComputedStyle(a).opacity)<1) return {ok:false, why:'hidden'};
            return center(b,true);");
        /// <summary>Discord's confirm without `actionBar_` (Remove Attachment): role=dialog > `footer_` > the confirm button beside `cancelButton_`.</summary>
        public static string CenterOfFooterConfirm() => F(@"const d=q('[role=""dialog""],[role=""alertdialog""]').find(x=>q1('[class*=""footer_""] [class*=""cancelButton_""]',x)); if(!d) return {ok:false, why:'no dialog'};
            const bs=q('[class*=""footer_""] button',d).filter(b=>!/(^|\s)cancelButton_/.test(b.getAttribute('class')||'')); if(bs.length!==1) return {ok:false, why:bs.length+' buttons'};
            for(let a=bs[0];a&&a!==document.body;a=a.parentElement){ const cs=getComputedStyle(a); if(parseFloat(cs.opacity)<1||(cs.transform!=='none'&&!/^matrix\(1, 0, 0, 1,/.test(cs.transform))) return {ok:false,why:'animating'}; }
            return center(bs[0],true);");
        public static string FooterDialogOpen() => F(@"return q('[role=""dialog""],[role=""alertdialog""]').some(x=>!!q1('[class*=""footer_""] [class*=""cancelButton_""]',x));");
    }
}
