namespace DiscordBridge
{
    public sealed partial class MediaPlayer
    {
        /// <summary>
        /// The player's page: one `video` (a file), one `audio` (an audio file, a voice message: no picture, no box) or one YouTube IFrame API player (`youtube-nocookie.com`, Google's own controls off), filling the
        /// view letterboxed. Commands arrive as web messages; it answers with `MediaState` JSON (at once on a change, 4× a second while playing)
        /// carrying the picture's box in device pixels — the capture crop. A YouTube player's box is 16:9 (YouTube letterboxes inside it).
        /// It also records a voice message: the default microphone through MediaRecorder (AAC in MP4 = an .m4a Discord plays in its audio player on
        /// every client; WebM/Opus when AAC is missing), `recording` ten times a second (time, peak level), `recorded` once (the file as base64,
        /// its type, length, at most 256 bars in Discord's waveform format).
        /// </summary>
        private const string Page = @"<!doctype html>
<html><head><meta charset='utf-8'><meta name='referrer' content='strict-origin-when-cross-origin'>
<style>html,body{margin:0;height:100%;background:#000;overflow:hidden}#v,#yt{position:absolute;left:0;top:0;width:100%;height:100%;object-fit:contain;border:0}</style>
</head><body><script>
var kind=null, v=null, yt=null, apiReady=false, waiting=null, timer=null, vol=100, muted=false, rate=1;
function box(w,h){ var W=innerWidth,H=innerHeight,r=devicePixelRatio||1; if(!w||!h){w=16;h=9;} var s=Math.min(W/w,H/h),pw=w*s,ph=h*s;
  return {x:Math.round((W-pw)/2*r),y:Math.round((H-ph)/2*r),w:Math.round(pw*r),h:Math.round(ph*r)}; }
function send(state,extra){ var o={state:state,time:0,duration:0,muted:muted};
  try{ if(kind==='audio'&&v){o.time=v.currentTime||0;o.duration=isFinite(v.duration)?v.duration:0;}
       else if(kind==='file'&&v){o.time=v.currentTime||0;o.duration=isFinite(v.duration)?v.duration:0;var b=box(v.videoWidth,v.videoHeight);o.x=b.x;o.y=b.y;o.w=b.w;o.h=b.h;}
       else if(kind==='youtube'&&yt&&yt.getCurrentTime){o.time=yt.getCurrentTime()||0;o.duration=yt.getDuration()||0;var c=box(16,9);o.x=c.x;o.y=c.y;o.w=c.w;o.h=c.h;} }catch(e){}
  for(var k in (extra||{})) o[k]=extra[k]; chrome.webview.postMessage(o); }
function tick(on){ if(timer){clearInterval(timer);timer=null;} if(on) timer=setInterval(function(){send('playing');},250); }
function clear(){ tick(false);
  if(v){ try{v.pause();v.removeAttribute('src');v.load();}catch(e){} v.remove(); v=null; }
  if(yt){ try{yt.destroy();}catch(e){} yt=null; } var d=document.getElementById('yt'); if(d) d.remove(); kind=null; waiting=null; }
function playFile(src,start,audio){ kind=audio?'audio':'file'; v=document.createElement(audio?'audio':'video'); v.id='v'; v.autoplay=true; v.playsInline=true; v.volume=vol/100; v.muted=muted; v.playbackRate=rate; v.defaultPlaybackRate=rate;
  v.onplaying=function(){tick(true);send('playing');}; v.onpause=function(){tick(false);if(!v.ended)send('paused');};
  v.onended=function(){tick(false);send('ended');}; v.onwaiting=function(){send('loading');};
  v.onloadedmetadata=function(){ if(start>0) v.currentTime=start; send('loading'); };
  v.onerror=function(){ send('error',{error:'media '+(v.error?v.error.code:0)}); };
  v.src=src; document.body.appendChild(v); }
// a voice message's bars when Discord's waveform is unknown: the file's loudest sample per share, one byte 0-255 each (Discord's format), base64
function peaks(src,n){ fetch(src).then(function(r){ if(!r.ok) throw new Error('http '+r.status); return r.arrayBuffer(); })
  .then(function(b){ return new (window.OfflineAudioContext||window.webkitOfflineAudioContext)(1,1,44100).decodeAudioData(b); })
  .then(function(a){ var d=a.getChannelData(0), out='', top=0, p=[]; for(var i=0;i<n;i++){ var m=0, f=Math.floor(i*d.length/n), t=Math.floor((i+1)*d.length/n); for(var j=f;j<t;j++){ var x=Math.abs(d[j]); if(x>m) m=x; } p.push(m); if(m>top) top=m; }
    for(var k=0;k<n;k++) out+=String.fromCharCode(Math.round(top>0?p[k]/top*255:0)); chrome.webview.postMessage({state:'peaks',src:src,peaks:btoa(out)}); })
  .catch(function(e){ chrome.webview.postMessage({state:'peaks',src:src,error:String(e)}); }); }
function playYouTube(id,start){ kind='youtube'; var d=document.createElement('div'); d.id='yt'; document.body.appendChild(d);
  if(!apiReady){ waiting={id:id,start:start}; if(!document.getElementById('api')){ var s=document.createElement('script'); s.id='api'; s.src='https://www.youtube.com/iframe_api'; s.onerror=function(){send('error',{error:'youtube api'});}; document.head.appendChild(s);} return; }
  yt=new YT.Player('yt',{host:'https://www.youtube-nocookie.com',videoId:id,width:'100%',height:'100%',
    playerVars:{autoplay:1,controls:0,playsinline:1,rel:0,disablekb:1,fs:0,iv_load_policy:3,start:Math.floor(start||0),origin:location.origin},
    events:{onReady:function(e){ e.target.setVolume(vol); if(muted) e.target.mute(); else e.target.unMute(); e.target.playVideo(); send('loading'); },
            onStateChange:function(e){ var s=e.data; if(s===1){tick(true);send('playing');} else if(s===2){tick(false);send('paused');} else if(s===0){tick(false);send('ended');} else if(s===3) send('loading'); },
            onError:function(e){ tick(false); send('error',{error:'youtube '+e.data}); }}}); }
var rec=null, recStream=null, recCtx=null, recChunks=[], recPeaks=[], recTimer=null, recStart=0, recMime='';
function recPick(){ var ts=['audio/mp4;codecs=mp4a.40.2','audio/webm;codecs=opus']; for(var i=0;i<ts.length;i++) if(MediaRecorder.isTypeSupported(ts[i])) return ts[i]; return ''; }
function recRelease(){ if(recTimer){clearInterval(recTimer);recTimer=null;} if(recStream) recStream.getTracks().forEach(function(t){t.stop();}); recStream=null; if(recCtx){ try{recCtx.close();}catch(e){} } recCtx=null; rec=null; }
function recBegin(){ if(rec){ rec.onstop=null; try{rec.stop();}catch(e){} } recRelease();
  navigator.mediaDevices.getUserMedia({audio:{echoCancellation:true,noiseSuppression:true,autoGainControl:true}}).then(function(st){
    recStream=st; recMime=recPick(); recChunks=[]; recPeaks=[];
    rec=new MediaRecorder(st,recMime?{mimeType:recMime,audioBitsPerSecond:64000}:{}); recMime=rec.mimeType||recMime;
    rec.ondataavailable=function(e){ if(e.data&&e.data.size) recChunks.push(e.data); };
    recCtx=new AudioContext(); var an=recCtx.createAnalyser(); an.fftSize=2048; recCtx.createMediaStreamSource(st).connect(an); var buf=new Float32Array(an.fftSize);
    rec.start(250); recStart=performance.now();
    recTimer=setInterval(function(){ an.getFloatTimeDomainData(buf); var m=0; for(var i=0;i<buf.length;i++){ var x=Math.abs(buf[i]); if(x>m) m=x; } recPeaks.push(m);
      chrome.webview.postMessage({state:'recording',time:(performance.now()-recStart)/1000,level:Math.min(1,m)}); },100);
  }).catch(function(e){ recRelease(); chrome.webview.postMessage({state:'record-error',error:String(e&&e.name||e)}); }); }
function recEnd(keep){ if(!rec){ chrome.webview.postMessage({state:keep?'record-error':'record-cancelled',error:'not recording'}); return; }
  var r=rec, secs=(performance.now()-recStart)/1000, peaks=recPeaks.slice();
  r.onstop=function(){ recRelease(); if(!keep){ chrome.webview.postMessage({state:'record-cancelled'}); return; }
    var n=Math.min(256,Math.max(1,peaks.length)), top=0, p=[];
    for(var i=0;i<n;i++){ var f=Math.floor(i*peaks.length/n), t=Math.max(f+1,Math.floor((i+1)*peaks.length/n)), m=0; for(var j=f;j<t&&j<peaks.length;j++) if(peaks[j]>m) m=peaks[j]; p.push(m); if(m>top) top=m; }
    var w=''; for(var k=0;k<p.length;k++) w+=String.fromCharCode(Math.round(top>0?p[k]/top*255:0));
    var fr=new FileReader(); fr.onload=function(){ chrome.webview.postMessage({state:'recorded',data:String(fr.result).split(',')[1]||'',mime:recMime,duration:secs,peaks:btoa(w)}); };
    fr.onerror=function(){ chrome.webview.postMessage({state:'record-error',error:'read'}); };
    fr.readAsDataURL(new Blob(recChunks,{type:recMime})); };
  r.stop(); }
window.addEventListener('resize',function(){ if(kind) send(v&&v.paused||yt&&yt.getPlayerState&&yt.getPlayerState()!==1?'paused':'playing'); });
window.onYouTubeIframeAPIReady=function(){ apiReady=true; if(waiting&&kind==='youtube'){ var w=waiting; waiting=null; var d=document.getElementById('yt'); if(d) d.remove(); playYouTube(w.id,w.start);} };
chrome.webview.addEventListener('message',function(e){ var m=e.data||{};
  switch(m.cmd){
    case 'play': clear(); vol=m.volume; muted=!!m.muted; rate=m.rate||1; if(m.kind==='youtube') playYouTube(m.src,m.start); else playFile(m.src,m.start,m.kind==='audio'); break;
    case 'rate': rate=m.rate; if(v){ v.playbackRate=rate; v.defaultPlaybackRate=rate; } break;
    case 'peaks': peaks(m.src,m.count); break;
    case 'pause': if(v) v.pause(); if(yt&&yt.pauseVideo) yt.pauseVideo(); break;
    case 'resume': if(v){ if(v.ended) v.currentTime=0; v.play(); } if(yt&&yt.playVideo){ if(yt.getPlayerState&&yt.getPlayerState()===0) yt.seekTo(0,true); yt.playVideo(); } break;
    case 'seek': if(v) v.currentTime=m.time; if(yt&&yt.seekTo) yt.seekTo(m.time,true); send(v&&v.paused||yt&&yt.getPlayerState&&yt.getPlayerState()!==1?'paused':'playing',{time:m.time}); break;   // YouTube answers the new time late while paused
    case 'volume': vol=m.volume; if(v) v.volume=vol/100; if(yt&&yt.setVolume) yt.setVolume(vol); break;
    case 'mute': muted=!!m.muted; if(v) v.muted=muted; if(yt&&yt.mute){ if(muted) yt.mute(); else yt.unMute(); } send(v&&v.paused?'paused':'playing'); break;
    case 'stop': clear(); break;
    case 'record': recBegin(); break;
    case 'recstop': recEnd(true); break;
    case 'reccancel': recEnd(false); break;
  } });
</script></body></html>";
    }
}
