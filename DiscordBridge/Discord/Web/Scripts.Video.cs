namespace DiscordBridge
{
    public static partial class Scripts
    {
        // the call's tiles, same classes as Discord Desktop (DesktopDiscord.Video.cs): `tileChild_` > `focusTarget_` (label ends in the username) +
        // `media-engine-video` (the drawn video) or `streamPreview_` > `button_` (Watch Stream, not watched); a stream sits in `videoContainer_`
        private const string TilesC = @"
const tiles=()=>q('[class*=""tileChild_""]').map(t=>{ const f=q1('[class*=""focusTarget_""]',t), v=q1('.media-engine-video',t), p=q1('[class*=""streamPreview_""]',t);
  const label=f?(f.getAttribute('aria-label')||''):''; const parts=label.split(', ').map(s=>s.trim()).filter(s=>s);
  return {t, f, v, p, label, user:parts.length>1?parts[parts.length-1]:null, stream:!!p||!!q1('[class*=""videoContainer_""],[class*=""liveIndicator_""]',t)}; });
";
        /// <summary>The call's videos: label, username (the label's last token), stream or camera, watched or not, and the video's box in device pixels
        /// relative to the page's top-left (DPR applied: the host window's pixels once its client offset is added).</summary>
        public static string VideoTiles() => F(TilesC + @"
const d=window.devicePixelRatio||1; const box=r=>({x:Math.round(r.left*d), y:Math.round(r.top*d), w:Math.round(r.width*d), h:Math.round(r.height*d)});
const out=tiles().filter(x=>x.v||x.p).map(x=>{ const r=x.v?x.v.getBoundingClientRect():null;
  return Object.assign({label:x.label, user:x.user, stream:x.stream, watching:!!x.v&&r.width>0, pip:false, focused:!!x.t.closest('[class*=""focusedVideo_""]')}, r?box(r):{x:0,y:0,w:0,h:0}); });
if(out.length) return out;
// picture-in-picture (the call's view not open): `pictureInPictureVideo_` > `video_` > `media-engine-video` (none: the person has no video)
// + `avatarWrapper_` aria-label = username, `participantName_` = display name; a stream has `viewers_` (not your own unwatched one) and two
// `rightTrayIcon_` buttons, a camera one (Disconnect) — DesktopDiscord.Video.cs
const pip=q1('[class*=""pictureInPictureVideo_""]'); const pv=pip&&q1('.media-engine-video',pip); if(!pv) return [];
const pr=pv.getBoundingClientRect(); if(!(pr.width>0&&pr.height>0)) return [];
const av=q1('[class*=""avatarWrapper_""][aria-label]',pip), pn=q1('[class*=""participantName_""]',pip);
const pst=!!q1('[class*=""viewers_""]',pip)||q('button[class*=""rightTrayIcon_""]',pip).length>=2;
return [Object.assign({label:pn?txt(pn):'', user:av?av.getAttribute('aria-label').split(', ')[0]:null, stream:pst, watching:true, pip:true}, box(pr))];");

        /// <summary>The center of the Watch Stream button on that person's stream (any when user is null), or of the focused tile that hides the grid
        /// (`focus:true`: press it first); {ok:false} when neither.</summary>
        public static string WatchStreamTarget(string user) => F(TilesC + "const u=" + J(user) + @";
const w=tiles().find(x=>x.p&&(u===null||x.user===u)); if(w){ const b=q1('[class*=""button_""]',w.p); if(b) return Object.assign(center(b,true),{focus:false}); }
const fo=tiles().find(x=>x.t.closest('[class*=""focusedVideo_""]'));
return fo&&fo.f?Object.assign(center(fo.f,true),{focus:true}):{ok:false};");

        /// <summary>Whether the call view draws a tile of that username (null: any tile): the tile path of voice.watch, else the sidebar's occupant.</summary>
        public static string HasTileOf(string user) => F(TilesC + "const u=" + J(user) + @"; return tiles().some(x=>u===null||x.user===u);");

        /// <summary>The one sidebar occupant shown as `name` with Discord's LIVE badge (`voiceUser_` holding `username_` and `badge_ notification_`):
        /// the center of its name, which opens their profile card. {ok:false, count} for none or several.</summary>
        public static string LiveOccupant(string name) => F("const want=" + J(name) + @";
const hits=q(S.VoiceUserRows).filter(u=>q1(S.VoiceUserLive,u)).map(u=>q1(S.VoiceUserName,u)).filter(n=>n&&cleanName(n)===want);
return hits.length===1?center(hits[0]):{ok:false, count:hits.length};");

        /// <summary>The open profile card's stream preview (`user-profile-popout` > Streaming activity > `preview_` role=button, "Watch Stream: Join Voice
        /// Channel" outside the room) and the card's username (`userTagUsername_`); {ok:false} without one.</summary>
        public static string ProfileWatch() => F(@"const c=q1('.user-profile-popout'); if(!c) return {ok:false, card:false};
const b=q1('[class*=""preview_""][role=button]',c); const un=q1('[class*=""userTagUsername_""]',c);
return Object.assign(b?center(b,true):{ok:false}, {card:true, user:un?txt(un):null});");

        /// <summary>Whether a person's card is open: the profile card, or the popout it becomes once their stream is watched (`popout_&lt;n&gt;` layer >
        /// `streamPreviewWrapper_`, "Streaming Now"; it stays while the pointer rests in it, over the call view's video).</summary>
        public static string PersonCard() => F(@"return !!q1('.user-profile-popout, [id^=""popout_""] [class*=""streamPreviewWrapper_""]');");

        /// <summary>The call view's Hide/Show chat button (`leftTrayIcon_ arrow_`; a server room's `leftTrayIcon_` without `arrow_` is another button,
        /// it has no chat under the videos): its press point and whether the chat is hidden (`up_`); {ok:false} without one.</summary>
        public static string CallChatToggle() => F(@"const b=q('[class*=""leftTrayIcon_""]').find(e=>/(^|\s)arrow_/.test(e.className)); if(!b) return {ok:false};
return Object.assign(center(b,true),{hidden:/(^|\s)up_/.test(b.className)});");

        /// <summary>That person's stream / camera tile: its press point and whether it is focused (`focusedVideo_`); or, with user null, the focused
        /// tile (to press back to the grid). {ok:false} when none; `hidden` = a focused view hides it (press the focused one first).</summary>
        public static string FocusTarget(string user, bool stream) => F(TilesC + "const u=" + J(user) + ", st=" + J(stream) + @";
const foc=x=>!!x.t.closest('[class*=""focusedVideo_""]'); const all=tiles();
const t=u===null?all.find(foc):all.find(x=>x.user===u&&x.stream===st);
if(!t||!t.f){ const fo=all.find(foc); if(fo&&fo.f) return Object.assign(center(fo.f,true),{focused:false,hidden:true});
  const th=q1('[class*=""pictureInPictureVideo_""] [class*=""headerTitle_""]'); return th&&u!==null?Object.assign(center(th,true),{focused:false,hidden:true}):{ok:false}; }   // picture-in-picture: Open in Theater first
return Object.assign(center(t.f,true),{focused:foc(t),hidden:false});");
    }
}
