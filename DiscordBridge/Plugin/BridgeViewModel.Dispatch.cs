using System;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    /// <summary>One DSL verb → the backend that has the capability (desktop first, the web session for its gaps).</summary>
    public sealed partial class BridgeViewModel
    {
        private bool FillFromSelection(ref string verb, ref string arg)
        {
            var sel = SelectedMessage?.Id;
            switch (verb)
            {
                case "guild.open": if (SelectedServer == null) return Need("Server"); arg = SelectedServer.Id; break;
                case "ch.open": if (SelectedChannel == null) return Need("Channel"); arg = SelectedChannel.GuildId + "/" + SelectedChannel.Id; break;
                case "voice.join": if (SelectedVoiceChannel == null) return Need("VoiceChannel"); arg = SelectedVoiceChannel.GuildId + "/" + SelectedVoiceChannel.Id; break;
                case "dm.open": if (SelectedDm == null) return Need("Dm"); arg = SelectedDm.Id; break;
                case "friend.open": if (SelectedFriend == null) return Need("Friend"); arg = SelectedFriend.Id; break;
                case "post.open": case "post.side": if (SelectedPost == null) return Need("Post"); arg = SelectedPost.GuildId + "/" + SelectedPost.Id; break;
                case "member.dm": if (SelectedMember == null) return Need("Member"); verb = "dm.start"; arg = SelectedMember.Username; break;
                case "msg.send": SendAs(ref verb, ref arg); break;
                case "msg.editlast": arg = ComposeText; break;
                case "msg.forward": arg = ForwardArg(); if (arg == null) return false; break;
                case "msg.delete": case "msg.pin": case "msg.unpin": case "msg.unread": if (sel == null) return Need("Message"); arg = sel; break;
                case "msg.reactors":   // a reactors popout showing again (its list's load) keeps the reaction it was opened on
                    if (ReactorsShown && _reactorsOf != null)
                    {   // ... unless that read just failed: the same question fails the same way (~3 s of Discord's menu); a press asks again
                        if (_reactorsFailed != null && _reactorsFailed.StartsWith(_reactorsOf + "|")) { Status = Failed(L(_votersOf > 0 ? "LOCDiscordBridge_Msg_VotersUnavailable" : "LOCDiscordBridge_Msg_ReactorsUnavailable")); return false; }
                        if (_votersOf > 0) { verb = "poll.voters"; arg = _reactorsOf + "|" + _votersOf; break; }   // the popout lists a poll's voters
                        arg = _reactorsOf + "|" + _reactorsTab; break;
                    }
                    if (sel == null) return Need("Message"); arg = sel; break;
                case "msgs.jump": { var jump = SelectedMessage?.JumpCommand; if (jump == null) return Need("Message"); arg = jump.Substring("msgs.jump:".Length); } break;
                case "dm.start": arg = StartDmName; break;
                case "dm.creategroup": arg = StartDmName; break;
                case "dm.close": case "dm.leave": if (SelectedDm == null) return Need("Dm"); arg = SelectedDm.Id; break;
                case "dm.add": if ((SelectedDm?.Id ?? OpenDmId) == null) return Need("Dm"); arg = (SelectedDm?.Id ?? OpenDmId) + "|" + StartDmName; break;
                case "dm.remove": if ((SelectedDm?.Id ?? OpenDmId) == null) return Need("Dm"); if (SelectedMember == null) return Need("Member"); arg = (SelectedDm?.Id ?? OpenDmId) + "|" + SelectedMember.Username; break;
                case "search": arg = SearchText; break;
                case "history.open": arg = SelectedHit?.ConversationId ?? SelectedConversation?.Id ?? ""; break;
                case "audio.input": if (SelectedInputDevice == null) return Need("InputDevice"); arg = SelectedInputDevice.Name; break;
                case "audio.output": if (SelectedOutputDevice == null) return Need("OutputDevice"); arg = SelectedOutputDevice.Name; break;
                case "audio.camera": if (SelectedCameraDevice == null) return Need("Camera"); arg = SelectedCameraDevice.Name; break;
            }
            return true;
        }
        /// <summary>The open conversation's id when it is a known DM or group (not a guess `?`).</summary>
        private string OpenDmId => _openConversation != null && _openConversation.StartsWith("@me/") && !_openConversation.EndsWith("?") ? _openConversation.Substring(4) : null;
        /// <summary>`noun` = LOCDiscordBridge_Noun_&lt;noun&gt;.</summary>
        private bool Need(string noun) { Status = Refused(F("LOCDiscordBridge_Msg_SelectFirst", Noun(noun))); return false; }
        private static string Noun(string noun) => L("LOCDiscordBridge_Noun_" + noun);
        private string NotFound(string noun, string arg) => Failed(F("LOCDiscordBridge_Msg_NotFoundKind", Noun(noun), arg));
        /// <summary>A join's reply: a room pressed that Discord did not connect to is not "not found".</summary>
        private string Joined(string code, string room) => code == "ok" ? F("LOCDiscordBridge_Msg_Joining", room) : code == "not-joined" ? Failed(F("LOCDiscordBridge_Msg_JoinNotConnected", room)) : NotFound("VoiceChannel", room);
        // LastResult of the running command: set where its status is made, "ok" when nothing said otherwise
        private string _outcome;
        private string Failed(string status) { _outcome = "failed"; return status; }
        private string Refused(string status) { _outcome = "refused"; return status; }   // needs something first: a login, a selection, a call
        private string Unsupported(string status) { _outcome = "unsupported"; return status; }
        /// <summary>A backend reply code ("ok(reply)", "typing-unconfirmed", "unsupported"…) as the status.</summary>
        /// <summary>A desktop press refused while Shift/Ctrl/Alt/Win was held: the command ended there (`DesktopDiscord.NoModifier`).</summary>
        private string ModifierHeld() { _outcome = ModifierHeldException.Code; return L("LOCDiscordBridge_Msg_ModifierHeld"); }
        internal static bool Succeeded(string code) { var u = Unquote(code) ?? ""; return u == "ok" || u.StartsWith("ok(", StringComparison.Ordinal) || u.StartsWith("ok:", StringComparison.Ordinal); }
        private string Reply(string code)
        {
            var u = Unquote(code) ?? "";
            if (u.StartsWith("conversation-")) { Logger.Info("[bridge] " + u + ": " + (_open.Key ?? "none") + " is open here"); return WrongConversation(); }
            _outcome = Succeeded(u) ? null : u.StartsWith("unsupported") ? "unsupported" : "failed"; return code;
        }
        /// <summary>A send's row once Discord answered: sent, failed (kept red for a retry), or gone when nothing was tried (refused: the
        /// conversation changed — a red row would sit under the wrong one).</summary>
        private bool? Landed(bool ok) => ok ? true : _outcome == "refused" ? (bool?)null : false;

        private async Task DispatchAsync(IDiscordBackend data, string verb, string arg)
        {
            var b = data;
            var parts = arg.Split(new[] { '/' }, 2); var bar = arg.IndexOf('|'); var a1 = bar < 0 ? arg : arg.Substring(0, bar); var a2 = bar < 0 ? "" : arg.Substring(bar + 1);   // `g/label:<title>`: a thread's title may hold a slash
            // Desktop first: when the app lacks a capability and the web session is logged in, the web session does it — after opening the
            // same conversation there for anything that acts on the open conversation.
            var onConversation = verb.StartsWith("msg.") || verb.StartsWith("poll.") || verb.StartsWith("attachment.") || verb.StartsWith("read.") || verb == "pins.show" || verb == "reactors.more" || verb == "sticker.pick" || verb == "gif.pick" || verb.EndsWith(".favorite") || verb.EndsWith(".unfavorite") || verb == "msgs.jump" && arg.StartsWith("reply:");
            Func<Caps, Task<bool>> can = async c =>
            {
                // Auto, one account on both tiers: message actions, who reacted and emoji reads run in the web session (CDP input, no ghost); reading,
                // watching and voice stay in the app. The web session first shows the same conversation; when it cannot, the app does it.
                if (b != _web && Mode == BackendMode.Auto && (WebFirst & c) == c && WebUsable && AccountsMatch && _web.Has(c) && (!onConversation || await SyncWebAsync())) { b = _web; return true; }
                if (b.Has(c)) return true;
                if (b != _web && Mode != BackendMode.Desktop && WebUsable && _web.Has(c))
                {
                    if (AccountsDiffer) { Status = Refused(F("LOCDiscordBridge_Msg_AccountMismatch", WebAccount, DesktopAccount)); return false; }   // never act as the other account
                    if (onConversation && !await SyncWebAsync()) { Status = Failed(L("LOCDiscordBridge_Msg_WebSyncFailed")); return false; }
                    b = _web; return true;
                }
                Status = Refused(F("LOCDiscordBridge_Msg_RequiresLogin", verb)); return false;
            };
            // both tiers act on what they show: their send/files/sticker/edit-last/mark-read check that this is still the conversation we have open
            // (the web session too: `can` may hand the command to it). "" = no channel id for it (`@me/?`, `label:`) → refused
            if (onConversation) { var open = SnowflakeChannel(_openConversation?.TrimEnd('?')) ?? ""; _desktop?.Expect(open); _web?.Expect(open); }
            Func<string> notOn = () => Unsupported(F("LOCDiscordBridge_Msg_NotAvailableOn", verb, b.Name));
            var cmd = new Cmd { Verb = verb, Arg = arg, Parts = parts, A1 = a1, A2 = a2, B = () => b, Can = can, NotOn = notOn };
            switch (verb)
            {
                case "refresh": await RefreshListsAsync(); break;
                case MirrorCmd: await MirrorAsync(); break;
                case ServersFollowCmd: await FollowServersAsync(b); break;
                case "health": await HealthCheckAsync(true); break;

                case "voice.join":
                    {
                        var id = parts.Length > 1 ? parts[1] : arg; var name = id.StartsWith("label:") ? id.Substring(6) : id;
                        // a room by id the shown list lacks (desktop voice rows carry no id): its name from the store (the web read it), else the id
                        if (IsSnowflake(id) && KnownChannel(c => c.Id == id) == null) { try { name = _cache?.ChannelName(id) ?? name; } catch { } }
                        // in the server the command names (a desktop row may carry none): a list holding another server's room sent the join there
                        var server = parts.Length > 1 ? parts[0] : "";
                        var known = KnownChannel(c => (c.Id == id || c.Name == name) && (server.Length == 0 || string.IsNullOrEmpty(c.GuildId) || c.GuildId == server)) ?? new ChannelInfo { GuildId = parts[0], Id = id, Name = name, IsVoice = true };
                        var was = ShowJoining(b, known); string code = null;
                        try { code = await JoinVoiceAsync(b, known); }
                        finally { if (code != "ok") UndoJoin(b, was); }   // refused, not found, cut or thrown: the rooms as they were
                        Status = Joined(code, known.Name); break;
                    }
                case "voice.joinhere":
                    {   // the room you are in on another device: Discord moves your voice session to this one
                        var room = VoiceElsewhere; if (room == null) { Status = Refused(L("LOCDiscordBridge_Msg_NotInVoiceElsewhere")); break; }
                        Status = Joined(await b.JoinVoiceAsync(room), room.Name); break;
                    }
                case "voice.call":
                    if ((await b.VoiceAsync())?.Connected == true) { Status = Refused(L("LOCDiscordBridge_Msg_AlreadyInCall")); break; }   // was "calling" while nothing happened
                    if (OpenConversation?.StartsWith("@me/") != true || OpenConversation.EndsWith("?")) { Status = Refused(L("LOCDiscordBridge_Msg_CallNeedsDm")); break; }   // Discord calls the DM it shows; nothing open = nothing to call
                    Status = await b.CallAsync() ? L("LOCDiscordBridge_Msg_Calling") : (b.Has(Caps.Voice) ? Failed(L("LOCDiscordBridge_Msg_CallNotJoined")) : notOn()); break;
                case "voice.videocall":
                    {   // Discord's "Start Video Call": the call, then the camera on (its call bar shows it once the call view is there)
                        if ((await b.VoiceAsync())?.Connected == true) { Status = Refused(L("LOCDiscordBridge_Msg_AlreadyInCall")); break; }
                        if (OpenConversation?.StartsWith("@me/") != true || OpenConversation.EndsWith("?")) { Status = Refused(L("LOCDiscordBridge_Msg_CallNeedsDm")); break; }
                        if (!await b.CallAsync()) { Status = b.Has(Caps.Voice) ? Failed(L("LOCDiscordBridge_Msg_CallNotJoined")) : notOn(); break; }
                        var code = b.Has(Caps.Camera) ? await b.CameraAsync(true) : "unsupported";
                        if (code == "ok") { var v = Voice.With(); v.Connected = true; v.Camera = true; Voice = v; _quickVoice = true; }
                        else Logger.Info("[bridge] voice.videocall: called, camera " + code);
                        Status = L("LOCDiscordBridge_Msg_Calling"); break;
                    }
                case "voice.dismiss":
                    {
                        if (!Ringing && await b.VoiceAsync() is VoiceState fresh) Voice = fresh;   // a ring newer than the last poll
                        if (!Ringing) { Status = Refused(L("LOCDiscordBridge_Msg_NoIncomingCall")); break; }
                        var who = IncomingCallName;
                        if (!await b.DismissAsync()) { Status = Failed(L("LOCDiscordBridge_Msg_DismissFailed")); break; }
                        var v = Voice.With(); v.Ringing = false; Voice = v;   // the next poll says whether a joinable call stays (open DM panel)
                        Status = who != "" ? F("LOCDiscordBridge_Msg_Dismissed", who) : L("LOCDiscordBridge_Msg_DismissedUnknown"); break;
                    }
                case "voice.answer":
                    {
                        if (!HasIncomingCall && await b.VoiceAsync() is VoiceState fresh) Voice = fresh;   // a ring newer than the last poll
                        if (!HasIncomingCall) { Status = Refused(L("LOCDiscordBridge_Msg_NoIncomingCall")); break; }
                        var who = IncomingCallName;
                        if (!await b.AnswerAsync()) { Status = b.Has(Caps.Voice) ? Failed(L("LOCDiscordBridge_Msg_CallNotJoined")) : notOn(); break; }
                        var v = Voice.With(); v.IncomingCall = false; v.Incoming = v.IncomingName = null; v.Connected = true; Voice = v;   // the next poll reads the call itself
                        if (arg == "video" && b.Has(Caps.Camera))
                        {   // Discord's "Join Video Call": in the call, then the camera on
                            var code = await b.CameraAsync(true);
                            if (code == "ok") { v = Voice.With(); v.Camera = true; Voice = v; } else Logger.Info("[bridge] voice.answer:video: camera " + code);
                        }
                        Status = who != "" ? F("LOCDiscordBridge_Msg_Answered", who) : L("LOCDiscordBridge_Msg_AnsweredUnknown"); break;
                    }
                case "voice.leave":
                    // press first, read only to explain a failure: Discord Desktop's tree lags while minimized (a fresh call read "not connected")
                    if (_chatOn == b && await b.CallChatAsync(false)) { _chatOn = null; Logger.Info("[video] Discord's call chat shown again before leaving"); }   // Discord keeps it hidden for the next call: back as it was
                    if (await b.LeaveVoiceAsync()) Status = L("LOCDiscordBridge_Msg_Left");
                    else Status = (await b.VoiceAsync())?.Connected == true ? Failed(L("LOCDiscordBridge_Msg_LeaveFailed")) : Refused(L("LOCDiscordBridge_Msg_NotInCall"));   // was "done" whatever happened
                    break;
                // the switch flips at once (the next poll corrects it) instead of a full poll after the press: on the desktop tier that poll read
                // messages, channels and call tiles of a minimized Discord for ~1.4 s and held the next press back (owner: "super slow")
                case "voice.mute":
                    { var ok = arg == "on" || arg == "off" ? await b.SetMuteAsync(arg == "on") != null : await b.ToggleMuteAsync();
                      if (ok) { Voice = Voice.With(muted: arg == "on" ? true : arg == "off" ? false : !Voice.Muted); Hold(); } break; }
                case "voice.deafen":
                    { var ok = arg == "on" || arg == "off" ? await b.SetDeafenAsync(arg == "on") != null : await b.ToggleDeafenAsync();
                      if (ok) { Voice = Voice.With(deafened: arg == "on" ? true : arg == "off" ? false : !Voice.Deafened); Hold(); } break; }
                case "voice.camera":
                    {   // voice.camera[:on|off]; bare = the opposite of what we know
                        var want = arg == "on" ? true : arg == "off" ? false : !CameraOn;
                        if (!b.Has(Caps.Camera)) { Status = notOn(); break; }
                        var code = await b.CameraAsync(want);
                        if (code == "ok") { var v = Voice.With(); v.Camera = want; Voice = v; _quickVoice = true; Status = L(want ? "LOCDiscordBridge_Msg_CameraOn" : "LOCDiscordBridge_Msg_CameraOff"); }
                        else if (code == "not-in-view") Status = Refused(L("LOCDiscordBridge_Msg_CameraNotInView"));
                        else if (code == "not-in-call") Status = Refused(L("LOCDiscordBridge_Msg_NotInCall"));
                        else Status = Reply(code);
                        break;
                    }
                // no id: open the picker (web: Chromium's in the hidden view; desktop: Discord's dialog) and list its windows and screens;
                // an id: share that source (the picker is opened first when it is not open any more). Both driven focus-free (BridgeViewModel.Share.cs).
                case "voice.share": if (arg == "") await ShareOpenAsync(b); else await SharePickAsync(b, arg); break;
                case "voice.sounds": await ListSoundsAsync(b); break;
                case "voice.sound": await PlaySoundAsync(b, arg); break;
                case "audio.soundboardvolume": await SoundboardVolumeAsync(b, arg); break;
                case "voice.sharecancel": await ShareCancelAsync(b); break;   // the picker voice.share left open closes without a stream (Back does this first)
                case "voice.watch":   // someone's stream (username; bare = the first not watched): Discord's Watch Stream, then the poll reads its video
                    Status = await b.WatchStreamAsync(arg == "" ? null : arg) ? F("LOCDiscordBridge_Msg_Watching", arg == "" ? L("LOCDiscordBridge_Noun_Stream") : arg) : Failed(L("LOCDiscordBridge_Msg_WatchFailed"));
                    await ReadVideosNowAsync(b);   // the watched stream's tile and the new layout at once
                    break;
                case "voice.stopshare":
                    {   // off at once (held against polls); Discord refusing puts it back
                        var was = Voice.Sharing; var v = Voice.With(); v.Sharing = false; Voice = v; Hold();
                        if (await b.StopShareAsync()) { Status = L("LOCDiscordBridge_Msg_SharingStopped"); break; }
                        v = Voice.With(); v.Sharing = was; Voice = v; Hold();
                        Status = was ? Failed(L("LOCDiscordBridge_Msg_StopShareFailed")) : notOn();
                        break;
                    }
                case "voice.users": if (OpenGuildId != null) SetChannels(await Data.ChannelsAsync(OpenGuildId, false), Data); Voice = await b.VoiceAsync(); break;

                case "audio.devices":
                    if (b.Has(Caps.Devices))
                    {   // the lists as last read show at once (they rarely change); live: both audio menus (devices + level), or the camera (`:camera`, settings: slow, only on its own dropdown)
                        var camera = arg == "camera";
                        var kinds = camera ? new[] { DeviceKind.Camera } : new[] { DeviceKind.Input, DeviceKind.Output };
                        foreach (var k in kinds) if (DevicesOf(k).Count == 0) Replace(DevicesOf(k), Cached<DeviceInfo>(b, "devices/" + k));
                        if (camera) { Replace(CameraDevices, await b.DevicesAsync(DeviceKind.Camera, null)); CamerasLive = true; }
                        else
                        {
                            var m = await b.AudioAsync();
                            Replace(InputDevices, m[0].Devices); InputVolume = m[0].Level ?? InputVolume;
                            Replace(OutputDevices, m[1].Devices); OutputVolume = m[1].Level ?? OutputVolume;
                            DevicesLive = true;
                        }
                        foreach (var k in kinds) if (DevicesOf(k).Count > 0) Save(b, "devices/" + k, DevicesOf(k), d => d.Name);
                    }
                    else { Status = Refused(L("LOCDiscordBridge_Msg_DevicesNeedLogin")); InputVolume = await b.VolumeAsync(false, null); OutputVolume = await b.VolumeAsync(true, null); }
                    break;
                case "audio.input": case "audio.output": case "audio.camera":
                    {
                        if (!b.Has(Caps.Devices)) { Status = Refused(L("LOCDiscordBridge_Msg_DevicesNeedLogin")); break; }   // b = the voice backend: never the web session's devices for a call running in the app
                        var kind = verb == "audio.input" ? DeviceKind.Input : verb == "audio.output" ? DeviceKind.Output : DeviceKind.Camera;
                        var shown = DevicesOf(kind).ToList();
                        // the pick shows at once (a desktop menu round takes ~2 s); Discord's own list after it replaces it, and undoes it when the pick failed
                        if (shown.Any(d => d.Name == arg)) Replace(DevicesOf(kind), shown.Select(d => new DeviceInfo { Kind = d.Kind, Name = d.Name, Selected = d.Name == arg }).ToList());
                        var list = await b.DevicesAsync(kind, arg);
                        Replace(DevicesOf(kind), list.Count > 0 ? list : shown); if (list.Count > 0) Save(b, "devices/" + kind, list, d => d.Name);
                        Status = list.Any(d => d.Selected && d.Name == arg) ? F("LOCDiscordBridge_Msg_DeviceSet", Noun(kind.ToString()), arg) : Failed(F("LOCDiscordBridge_Msg_DeviceNotSet", arg));
                        break;
                    }
                case "audio.involume": case "audio.outvolume":
                    {
                        if (!b.Has(Caps.Volume)) { Status = notOn(); break; }
                        var output = verb == "audio.outvolume"; int n;
                        int? target = null;
                        if (arg != "" && int.TryParse(arg, out n))
                        {
                            if (arg[0] == '+' || arg[0] == '-') { var cur = (output ? OutputVolume : InputVolume) ?? await b.VolumeAsync(output, null) ?? 100; target = cur + n; }
                            else target = n;
                            target = Math.Max(0, Math.Min(100, target.Value));
                        }
                        var v = await b.VolumeAsync(output, target);
                        if (output) OutputVolume = v; else InputVolume = v;
                        Status = v == null ? Failed(L("LOCDiscordBridge_Msg_VolumeUnavailable")) : F("LOCDiscordBridge_Msg_Volume", Noun(output ? "Output" : "Input"), v);
                        break;
                    }

                default: if (!await DispatchUserVoiceAsync(b, verb, arg) && !await DispatchNotifyAsync(cmd) && !await DispatchListsAsync(cmd) && !await DispatchMessagesAsync(cmd) && !await DispatchThreadsAsync(cmd)) Status = Failed(F("LOCDiscordBridge_Msg_UnknownCommand", verb)); break;
            }
            Status = Unquote(Status);
        }

        /// <summary>One command's arguments and backend for the dispatch partials; `B` is the backend `Can` settled on (the web session for an app gap).</summary>
        private sealed class Cmd
        {
            public string Verb, Arg, A1, A2; public string[] Parts;
            public Func<IDiscordBackend> B; public Func<Caps, Task<bool>> Can; public Func<string> NotOn;
        }
    }
}
