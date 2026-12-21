using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>All DOM hooks + learned icon signatures. Nothing here is localized at runtime; LearnLabels are used only by LEARN.</summary>
    public sealed class Selectors
    {
        // ---- session / lists ----
        public string LoginMarker { get; set; } = "a[href^=\"/channels/@me/\"], [data-list-item-id=\"guildsnav___home\"]";   // DM links exist only while Home is open; the Home button is on every logged-in page
        public string GuildItems { get; set; } = "[data-list-item-id^=\"guildsnav___\"]";
        public string DmLinks { get; set; } = "a[href^=\"/channels/@me/\"]";
        public string ChannelRows { get; set; } = "[data-list-item-id^=\"channels___\"]";
        /// <summary>Element inside a sidebar row that carries the visible name (class stem is stable: name_xxxx).</summary>
        public string RowName { get; set; } = "[class^=\"name_\"], [class*=\" name_\"], [class^=\"name-\"], [class*=\" name-\"]";   // word-anchored: must NOT match username_*
        /// <summary>Preferred name element in people rows (friends, members, DMs): the username span, tried before RowName.</summary>
        public string NameNode { get; set; } = "[class*=\"username\"]";
        /// <summary>A call waiting for us (VoiceState.IncomingCall): the ring popup's or the open DM call panel's center button with the `join_`
        /// module token; `active_` marks the video one. Same rule as the desktop tier's UIA ClassName.</summary>
        /// <summary>The call bar's buttons that carry an options caret: [0] mic, [1] camera (`active_` while on). Same tokens in the app's UIA classes.</summary>
        public string CallAttachedButtons { get; set; } = "[class*=\"callContainer_\"] button[class*=\"centerButton_\"][class*=\"attachedButton_\"]";
        public string CallAnswerButton { get; set; } = "button[class*=\"centerButton_\"][class*=\"join_\"]:not([class*=\"active_\"])";
        /// <summary>Decline: the `disconnect_` center button in the same ring popup (`elevationHigh_`) or open DM call panel (`callContainer_`) as the join button.</summary>
        public string CallDismissButton { get; set; } = "[class*=\"elevationHigh_\"]:has(button[class*=\"centerButton_\"][class*=\"join_\"]) button[class*=\"centerButton_\"][class*=\"disconnect_\"], [class*=\"callContainer_\"]:has(button[class*=\"centerButton_\"][class*=\"join_\"]) button[class*=\"centerButton_\"][class*=\"disconnect_\"]";
        /// <summary>Removed from a cloned name element before reading its text: server-tag chiplet, bot tag, handle, screen-reader-only text, and the tag's hidden copy text "&#160;[TAG],&#160;" that message headers carry next to the chiplet.</summary>
        public string NameNoise { get; set; } = "[class*=\"guildTag\"], [class*=\"chiplet\"], [class*=\"botTag\"], [class*=\"discriminator\"], [class*=\"hiddenVisually\"], [class*=\"copyOnlyText\"]";
        /// <summary>Unread pill / mention badge inside a sidebar row (boolean).</summary>
        public string UnreadBadge { get; set; } = "[class*=\"unread\"], [class*=\"mentionsBadge\"], [class*=\"numberBadge\"]";
        /// <summary>Numeric badge (mention count on guilds/channels, unread count on DMs, total on the Home button).</summary>
        public string NumberBadge { get; set; } = "[class*=\"numberBadge\"], [class*=\"mentionsBadge\"]";

        // ---- navigation / forums / threads ----
        /// <summary>The Home (DMs) button in the guild bar. The DM list only exists in the DOM while Home is open.</summary>
        public string HomeButton { get; set; } = "[data-list-item-id=\"guildsnav___home\"]";
        /// <summary>Main content area (right of the sidebar) — forum post cards / thread lists live here.</summary>
        public string MainArea { get; set; } = "main, [class*=\"chatContent\"], [class*=\"content_\"]";
        /// <summary>Forum post / thread cards (best-effort; the collector falls back to /channels/G/<id> links in MainArea).</summary>
        public string PostItems { get; set; } = "[data-list-id^=\"forum\"] [role=\"listitem\"], [data-list-id^=\"forum\"] [data-list-item-id], [class*=\"forum\"] [class*=\"card\"], [class*=\"threadsPopout\"] [role=\"listitem\"]";
        public string PostTitle { get; set; } = "h3, [class^=\"title_\"], [class*=\" title_\"], [class*=\"postTitle\"], [class^=\"name_\"]";
        /// <summary>Discord's "jump to present" bar after scrolling far up.</summary>
        public string JumpToPresent { get; set; } = "[class*=\"jumpToPresent\"]";

        /// <summary>Channel-row icon signatures by kind (learned once in English; language-independent afterward).</summary>
        public Dictionary<string, List<string>> ChannelIcons { get; set; } = new Dictionary<string, List<string>>
        {
            { "text", new List<string>() }, { "voice", new List<string>() }, { "forum", new List<string>() },
            { "announcement", new List<string>() }, { "stage", new List<string>() }, { "thread", new List<string>() }, { "media", new List<string>() },
        };
        /// <summary>English label fragments used ONLY at learn time to classify channel rows.</summary>
        public Dictionary<string, List<string>> LearnChannelKinds { get; set; } = new Dictionary<string, List<string>>
        {
            { "voice", new List<string> { "(voice channel)" } }, { "stage", new List<string> { "(stage channel)" } },
            { "forum", new List<string> { "(forum channel)", "(forum)" } }, { "announcement", new List<string> { "(announcement channel)", "(news channel)" } },
            { "media", new List<string> { "(media channel)" } }, { "thread", new List<string> { "(thread)", "thread" } },
            { "text", new List<string> { "(text channel)", "(rules channel)" } },
        };

        // ---- friends (Home → Friends page) ----
        /// <summary>"Friends" entry in the DM sidebar (structural: the only link to exactly /channels/@me).</summary>
        public string FriendsLink { get; set; } = "a[href=\"/channels/@me\"]";
        public string FriendsList { get; set; } = "[data-list-id=\"people-list\"], [data-list-id^=\"people\"]";
        public string FriendItems { get; set; } = "[data-list-item-id^=\"people-list___\"], [data-list-item-id^=\"people\"]";
        /// <summary>Tabs Online / All / Pending / Blocked (+ Add Friend). Index-based: 0=online, 1=all, 2=pending, 3=blocked.</summary>
        public string FriendsTabs { get; set; } = "[role=\"tablist\"] [role=\"tab\"]";
        /// <summary>Avatar status indicator — a mask whose id names the status (svg-mask-status-online/idle/dnd/offline/streaming). Language-free.</summary>
        public string StatusMask { get; set; } = "[mask*=\"status-\"], rect[mask]";
        /// <summary>Secondary line under a friend's name (custom status / activity text; display only).</summary>
        public string FriendSubtext { get; set; } = "[class*=\"subtext\"], [class*=\"activity\"], [class*=\"status\"]";

        // ---- chat extras ----
        /// <summary>Author avatar image in a message row (first row of a group only; carried forward).</summary>
        public string MessageAvatar { get; set; } = "img[class*=\"avatar\"]";
        /// <summary>"(edited)" marker.</summary>
        public string EditedMarker { get; set; } = "[class*=\"edited\"]";
        /// <summary>Sticker container / image class stem.</summary>
        public string Sticker { get; set; } = "[class*=\"sticker\"]";
        /// <summary>Reaction pills under a message.</summary>
        public string ReactionItems { get; set; } = "[class*=\"reaction_\"] [role=\"button\"], [class*=\"reaction_\"] button, [class*=\"reactionInner\"]";
        /// <summary>"Replying to …" preview block above a message's content.</summary>
        public string ReplyPreview { get; set; } = "[class*=\"repliedMessage\"], [class*=\"repliedText\"]";
        /// <summary>Mention/emoji autocomplete popup above the composer (it steals Enter).</summary>
        public string Autocomplete { get; set; } = "[class*=\"autocomplete\"]";
        /// <summary>"Replying to X" bar above the composer while a reply is armed (`replyBar__841c8` is in Discord's stylesheet; **spike**: its place inside the composer form is unseen, so the form growing is the fallback signal).</summary>
        public string ReplyBar { get; set; } = "[class*=\"replyBar\"]";
        /// <summary>Pinned-messages popout.</summary>
        public string PinsPopout { get; set; } = "[class*=\"messagesPopout_\"]";
        /// <summary>Emoji picker (opened from a message's Add Reaction button); its search box autofocuses.</summary>
        public string EmojiPicker { get; set; } = "[class*=\"emojiPicker\"]";
        /// <summary>Quick switcher dialog: its input (`role=combobox`) and `result__` rows (`role=option`, aria-label "name, kind, username|server").</summary>
        public string QuickSwitcher { get; set; } = "[class*=\"quickswitcher_\"]";
        /// <summary>Home's "Find or start a conversation" button: opens the quick switcher (the same one on Discord Desktop, where Ctrl+K cannot be posted).</summary>
        public string SwitcherButton { get; set; } = "[class*=\"searchBar_\"] button";

        // ---- chat ----
        public string MessageItems { get; set; } = "li[id^=\"chat-messages-\"]";
        public string MessageAuthor { get; set; } = "[id^=\"message-username-\"]";
        public string MessageContent { get; set; } = "[id^=\"message-content-\"]";
        /// <summary>A row still being sent (temporary id) or failed; skipped by the readers (isSending_*, isFailed_*).</summary>
        public string PendingMessage { get; set; } = "[class*=\"isSending\"], [class*=\"isFailed\"]";
        public string MessageTime { get; set; } = "time[datetime]";
        public string MessageList { get; set; } = "ol[data-list-id=\"chat-messages\"], [data-list-id=\"chat-messages\"]";
        public string Composer { get; set; } = "div[role=\"textbox\"][data-slate-editor=\"true\"], [class*=\"channelTextArea\"] div[data-slate-editor=\"true\"]";   // a read-only channel's composer has no role=textbox
        /// <summary>
        /// The typing indicator's aria-live announcer inside the composer's form (`announcer_`, the typing module's): empty while nobody types, else
        /// the sentence with each name in a `strong`. The visible `typing_` box renders only while someone types and holds the sentence twice
        /// (a hidden measuring copy), aria-hidden; the announcer is what UIA shows too. The sentence is localized and never read.
        /// </summary>
        public string Typing { get; set; } = "[class^=\"announcer_\"], [class*=\" announcer_\"]";

        // ---- members / voice ----
        public string MembersRoot { get; set; } = "[data-list-id^=\"members\"], [class*=\"members\"][role=\"list\"], [class*=\"membersWrap\"] [role=\"list\"], aside [role=\"list\"], [class*=\"membersWrap\"]";
        public string MemberItems { get; set; } = "[data-list-item-id^=\"members\"], [role=\"listitem\"], [class*=\"member_\"], [class*=\"member-\"]";
        /// <summary>A member list group header (hoisted role, online, offline): `h3`/`h2` sibling before its rows; `membersGroupName_` = its name, the header's last number = its count.</summary>
        public string MemberGroup { get; set; } = "[class*=\"membersGroup_\"]";
        /// <summary>Name element inside a member row (username/nickname); falls back to RowName then the label.</summary>
        public string MemberName { get; set; } = "[class^=\"name_\"], [class*=\" name_\"], [class*=\"nickname\"], [class*=\"username\"]";   // display name before handle
        /// <summary>User rows rendered under a voice channel in the sidebar (everyone sees them, in voice or not).</summary>
        public string VoiceUserRows { get; set; } = "[class*=\"voiceUser\"]";
        /// <summary>An occupant's name box (`username_`; `usernameSpeaking_` while speaking). Discord's Invite to Voice prompt is a `voiceUser_` without one.</summary>
        public string VoiceUserName { get; set; } = "[class*=\"username_\"], [class*=\"usernameSpeaking_\"]";
        /// <summary>An occupant's LIVE badge while they stream: `badgeWrapper_` > `badge_ notification_` (badge module, the same box as the profile card's Live).</summary>
        public string VoiceUserLive { get; set; } = "[class*=\"badge_\"][class*=\"notification_\"]";
        /// <summary>A voice channel occupant's name while they speak (voiceUser module; Discord's CSS: `.usernameSpeaking_`). **spike**: seen in the stylesheet, not yet on a speaking occupant.</summary>
        public string SpeakingItems { get; set; } = "[class*=\"usernameSpeaking_\"]";
        /// <summary>A followed or open thread's sidebar row: its wrapper carries `typeThread_` (inside the parent's `ul[role=group]`, a `spine_` svg). It has no
        /// href, like a voice row, which carries no type class.</summary>
        public string ThreadRow { get; set; } = "[class*=\"typeThread_\"]";
        /// <summary>Bottom-left user panel; voice-connection block appears above it when in a call.</summary>
        public string UserPanel { get; set; } = "[class*=\"panels\"]";
        public string VoicePanel { get; set; } = "[class*=\"rtcConnection\"], [class*=\"voiceConnection\"]";
        /// <summary>A DM with an ongoing call shows a call panel whose center button joins it (`callContainer_*` > `button.centerButton_*` "Join Call"; `button.active_*` is "Join Video Call"). **spike**</summary>
        public string CallJoinButton { get; set; } = "[class*=\"callContainer\"] [class*=\"centerButton\"]";
        /// <summary>Participants of an ongoing DM call: `focusTarget_*` overlays labeled "&lt;handle&gt;[, &lt;State&gt;]" inside the call panel.</summary>
        public string CallParticipants { get; set; } = "[class*=\"callContainer\"] [class*=\"focusTarget\"][aria-label]";
        /// <summary>Learned signatures of the call tiles' state icons (`statusContainer_*` svg), captured next to the labels "…, Muted" / "…, Deafened"; smaller drawings than the user-panel icons.</summary>
        public Dictionary<string, List<string>> TileIcons { get; set; } = new Dictionary<string, List<string>> { { "muted", new List<string> { "g2e1pw#1" } }, { "deafened", new List<string> { "1eyxev8#1" } } };
        /// <summary>Toolbar in the channel/DM header (call + video call buttons live here in DMs).</summary>
        public string HeaderToolbar { get; set; } = "[class*=\"toolbar\"]";
        public string Clickables { get; set; } = "button, [role=\"button\"]";

        // ---- icon signatures (learned; language-independent) ----
        /// <summary>
        /// BUTTON → accepted SVG signatures (all states accumulate here). Toggle buttons (mute, deafen, shareScreen)
        /// are ONE button each; their on/off state is read from aria-checked/aria-pressed at runtime, with IconStates
        /// (which signature was seen while on/off) as the fallback when the attribute is absent.
        /// </summary>
        public Dictionary<string, List<string>> Icons { get; set; } = new Dictionary<string, List<string>>
        {
            { "mute", new List<string>() }, { "deafen", new List<string>() },
            { "disconnect", new List<string>() }, { "joinVoice", new List<string>() },
            { "shareScreen", new List<string>() }, { "stopStreaming", new List<string>() },
            { "startCall", new List<string>() }, { "startVideoCall", new List<string>() },
            { "memberList", new List<string>() },
            { "reply", new List<string>() }, { "addReaction", new List<string>() }, { "pins", new List<string>() },
            { "edit", new List<string>() }, { "delete", new List<string>() }, { "more", new List<string>() },
            { "camera", new List<string>() }, { "createDm", new List<string>() }, { "settings", new List<string>() },
            { "addToDm", new List<string>() },
        };

        public sealed class OnOff { public List<string> On { get; set; } = new List<string>(); public List<string> Off { get; set; } = new List<string>(); }
        /// <summary>button → signatures seen while aria-checked was true (On) / false (Off). Fallback state source.</summary>
        public Dictionary<string, OnOff> IconStates { get; set; } = new Dictionary<string, OnOff>();

        /// <summary>action → learned icon colors (computed fill/color). Used only to break ties between actions that share a fingerprint.</summary>
        public Dictionary<string, List<string>> IconColors { get; set; } = new Dictionary<string, List<string>>();

        /// <summary>
        /// Buttons that are the same control in different situations (same icon by design). A lookup of the alias
        /// name matches any member's signatures, and collisions inside a group are not ambiguous.
        /// "call": Discord's DM-header phone button is "Start Voice Call" with no call running and "Join Call" otherwise.
        /// </summary>
        public Dictionary<string, List<string>> Aliases { get; set; } = new Dictionary<string, List<string>>
        {
            { "call", new List<string> { "startCall", "joinVoice" } },
        };

        private string GroupOf(string action)
        {
            foreach (var kv in Aliases) if (kv.Value.Contains(action)) return kv.Key;
            return action;
        }

        /// <summary>Actions whose signatures collide with an action in a DIFFERENT alias group (computed; serialized for the scripts).</summary>
        [JsonProperty]
        public List<string> Ambiguous
        {
            get
            {
                var owner = new Dictionary<string, HashSet<string>>();
                foreach (var kv in Icons)
                    foreach (var sig in kv.Value ?? new List<string>())
                    {
                        HashSet<string> set;
                        if (!owner.TryGetValue(sig, out set)) owner[sig] = set = new HashSet<string>();
                        set.Add(kv.Key);
                    }
                var amb = new HashSet<string>();
                foreach (var set in owner.Values)
                {
                    var groups = new HashSet<string>(); foreach (var a in set) groups.Add(GroupOf(a));
                    if (groups.Count > 1) foreach (var a in set) amb.Add(a);
                }
                return new List<string>(amb);
            }
        }

        /// <summary>English aria-labels (several per button, since labels vary by layout/state), used ONLY by the dashboard's Learn step.</summary>
        public Dictionary<string, List<string>> LearnLabels { get; set; } = new Dictionary<string, List<string>>
        {
            { "mute", new List<string> { "Mute", "Unmute" } },
            { "deafen", new List<string> { "Deafen", "Undeafen" } },
            { "disconnect", new List<string> { "Disconnect" } },
            { "joinVoice", new List<string> { "Join Voice", "Join Call", "Join Voice Channel" } },
            { "shareScreen", new List<string> { "Share Your Screen", "Share Screen" } },
            { "stopStreaming", new List<string> { "Stop Streaming", "Stop Sharing" } },
            { "startCall", new List<string> { "Start Voice Call", "Start Call" } },
            { "startVideoCall", new List<string> { "Start Video Call" } },
            { "memberList", new List<string> { "Show Member List", "Hide Member List", "Member List", "Toggle Member List" } },
            { "reply", new List<string> { "Reply" } },                                   // message hover toolbar
            { "addReaction", new List<string> { "Add Reaction", "Add reaction" } },      // message hover toolbar
            { "pins", new List<string> { "Pinned Messages", "Pins" } },                  // channel header
            { "edit", new List<string> { "Edit" } },                                     // hover toolbar, own messages only
            { "delete", new List<string> { "Delete" } },                                 // hover toolbar while Shift is held
            { "more", new List<string> { "More" } },                                     // hover toolbar
            { "camera", new List<string> { "Turn On Camera", "Turn Off Camera" } },      // voice panel
            { "createDm", new List<string> { "Create DM", "New Group DM", "Create Group DM" } }, // DM sidebar header "+"
            { "settings", new List<string> { "User Settings" } },                        // user panel gear; opens settings (no shortcut works via DevTools)
            { "addToDm", new List<string> { "Invite to Group DM", "Add to DM", "Add Friends to DM" } }, // DM / group header: Discord's add-people popout
        };

        /// <summary>Bumped whenever the signature algorithm changes; older learned icons are discarded on load.</summary>
        public const int CurrentSignatureVersion = 4;
        public int SignatureVersion { get; set; } = CurrentSignatureVersion;

        public static Selectors Default() => new Selectors();

        public static Selectors LoadOrDefault(string jsonPath)
        {
            try
            {
                if (File.Exists(jsonPath))
                {
                    var s = new Selectors { SignatureVersion = 0 };
                    JsonConvert.PopulateObject(File.ReadAllText(jsonPath), s);
                    if (s.SignatureVersion != CurrentSignatureVersion)
                    {
                        foreach (var k in new List<string>(s.Icons.Keys)) s.Icons[k] = new List<string>();
                        s.IconColors.Clear(); s.IconStates.Clear();
                        s.SignatureVersion = CurrentSignatureVersion;          // stale signatures dropped; re-learn
                    }
                    return s;
                }
            }
            catch { }
            return new Selectors();
        }

        /// <summary>Actions that share a signature with an action outside their alias group (inspect with Dump controls).</summary>
        public IEnumerable<string> IconCollisions()
        {
            var owner = new Dictionary<string, string>();
            foreach (var kv in Icons)
                foreach (var sig in kv.Value ?? new List<string>())
                {
                    string other;
                    if (owner.TryGetValue(sig, out other) && other != kv.Key && GroupOf(other) != GroupOf(kv.Key)) yield return kv.Key + "~" + other + " (" + sig + ")";
                    else if (!owner.ContainsKey(sig)) owner[sig] = kv.Key;
                }
        }

        public void Save(string jsonPath) => File.WriteAllText(jsonPath, JsonConvert.SerializeObject(this, Formatting.Indented));
        public string ToJson() => JsonConvert.SerializeObject(this, Formatting.Indented);
        public static Selectors FromJson(string json) { var s = new Selectors(); JsonConvert.PopulateObject(json, s); return s; }

        /// <summary>Merge a learned signature (+ color, + on/off state). Adds, never removes — keep pressing LEARN in new states.</summary>
        public void AddChannelIcon(string kind, string signature)
        {
            if (string.IsNullOrEmpty(signature)) return;
            List<string> list;
            if (!ChannelIcons.TryGetValue(kind, out list)) { list = new List<string>(); ChannelIcons[kind] = list; }
            if (!list.Contains(signature)) list.Add(signature);
        }

        public void AddIcon(string action, string signature, string color = null, string state = null)
        {
            if (string.IsNullOrEmpty(signature)) return;
            List<string> list;
            if (!Icons.TryGetValue(action, out list)) { list = new List<string>(); Icons[action] = list; }
            if (!list.Contains(signature)) list.Add(signature);

            if (state == "on" || state == "off")
            {
                OnOff oo;
                if (!IconStates.TryGetValue(action, out oo)) { oo = new OnOff(); IconStates[action] = oo; }
                var target = state == "on" ? oo.On : oo.Off;
                if (!target.Contains(signature)) target.Add(signature);
            }

            if (string.IsNullOrEmpty(color)) return;
            List<string> cols;
            if (!IconColors.TryGetValue(action, out cols)) { cols = new List<string>(); IconColors[action] = cols; }
            if (!cols.Contains(color)) cols.Add(color);
        }

        /// <summary>Forget one button's learned data (to re-learn it cleanly).</summary>
        public void ForgetIcon(string action) { Icons[action] = new List<string>(); IconColors.Remove(action); IconStates.Remove(action); }

        public IEnumerable<string> MissingIcons()
        {
            foreach (var kv in Icons) if (kv.Value == null || kv.Value.Count == 0) yield return kv.Key;
        }
    }
}
