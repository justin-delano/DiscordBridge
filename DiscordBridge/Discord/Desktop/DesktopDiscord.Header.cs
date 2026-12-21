using System;
using System.Collections.Generic;
using System.Linq;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>
    /// The chat header's icon buttons and the call bar by structure. Icons are bare svgs (IA2 shows `tag:svg`, no class) and every header
    /// button has the same `clickable_ iconWrapper_` classes, so a button is known by its order next to patterned neighbors, and every press
    /// is verified by what opens (the word path once more when it did not):
    ///   header = the `title_` Group under `subtitleContainer_`, its `iconWrapper_` Buttons in order. DM: [Start Voice Call, Start Video Call,
    ///   Pinned (ExpandCollapse), Add to DM / Invite to Group DM, Member List (group)]; server: [Threads (`icon_`, ExpandCollapse), Notification
    ///   Settings (ExpandCollapse), Pinned (ExpandCollapse), Member List]; a narrow window adds More (ExpandCollapse) at the end; a disabled
    ///   call button is `iconDisabled_`; the member list toggle and an open pins popout carry `selected_`.
    ///   call bar = `panels_` > `wrapper_`: [Noise Suppression, Disconnect] `lookBlank_`, then `lookFilled_` [Camera (`fullWidth_`, Toggle,
    ///   ExpandCollapse), Share Your Screen (Toggle), Activities, More]; the user panel's gear is `lookBlank_` too but comes after them.
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        internal sealed class HeaderBtn { public string Class = ""; public string Name = ""; public bool Expand; public bool Toggle; public bool? On; public AutomationElement El; public Node Node; }

        /// <summary>The header's buttons live: one class-cached search of the `title_` Group's Buttons, ExpandCollapse read per button (5–6).</summary>
        private List<HeaderBtn> HeaderButtons()
        {
            try
            {
                AutomationElement title;
                using (ClassRequest().Activate()) title = _win.FindAllDescendants(_cf.ByControlType(ControlType.Group)).FirstOrDefault(g => HasClass(g, "title_") && HasClass(g, "container_") && HasAncestor(g, a => HasClass(a, "subtitleContainer_")));
                if (title == null) return new List<HeaderBtn>();
                List<HeaderBtn> btns;
                using (ClassRequest().Activate())
                    btns = title.FindAllDescendants(_cf.ByControlType(ControlType.Button)).Select(b => new HeaderBtn { El = b, Class = Cached(() => b.Properties.ClassName.ValueOrDefault, null) ?? "" }).Where(b => HasClass(b.Class, "iconWrapper_")).ToList();
                foreach (var b in btns) { b.Name = N(b.El); try { b.Expand = b.El.Patterns.ExpandCollapse.IsSupported; } catch { } }
                return btns;
            }
            catch (Exception ex) { Log?.Invoke("desktop header: " + ex.Message); return new List<HeaderBtn>(); }
        }
        /// <summary>`HeaderButtons()` in a recorded tree.</summary>
        internal static List<HeaderBtn> HeaderButtonsIn(Node root)
        {
            var title = RawPairs(root).Select(p => p.node).FirstOrDefault(n => n.Type == ControlType.Group && n.Has("title_") && n.Has("container_") && Ancestors(root, n).Any(a => a.Has("subtitleContainer_")));
            return title == null ? new List<HeaderBtn>() : title.Desc().Where(n => n.Type == ControlType.Button && n.Has("iconWrapper_")).Select(n => new HeaderBtn { Node = n, Class = n.Class, Name = n.Name, Expand = n.Expand != null }).ToList();
        }

        private static bool Disabled(HeaderBtn b) => HasClass(b.Class, "iconDisabled_");
        /// <summary>
        /// Pinned Messages: the ExpandCollapse button (not Threads' `icon_`) followed by a plain one (Add to DM / Member List). A server's is
        /// preceded by Notification Settings (ExpandCollapse too); a forum view, which has no pins, shows Notification Settings alone before the
        /// member list, so a server header needs that neighbor. -1 = none (a forum; a narrow header that collapsed them).
        /// </summary>
        internal static int PinsIndex(List<HeaderBtn> h, bool dm)
        {
            for (var i = 0; i + 1 < h.Count; i++) if (h[i].Expand && !HasClass(h[i].Class, "icon_") && !h[i + 1].Expand && (dm || i > 0 && h[i - 1].Expand)) return i;
            return -1;
        }
        internal static HeaderBtn PinsOf(List<HeaderBtn> h, bool dm) { var i = PinsIndex(h, dm); return i < 0 ? null : h[i]; }
        /// <summary>Add to DM / Invite to Group DM: the first plain button after Pinned, in a DM header only.</summary>
        internal static HeaderBtn AddToDmOf(List<HeaderBtn> h, bool dm) { var i = PinsIndex(h, true); return !dm || i < 0 ? null : h.Skip(i + 1).FirstOrDefault(b => !b.Expand && !Disabled(b)); }
        /// <summary>
        /// The member list toggle: shown = the plain `selected_` button; hidden = the last plain button after Pinned (a server), which a 1:1 DM
        /// lacks (its Add to DM is the only plain one: a DM needs two, Invite then Member List).
        /// </summary>
        internal static HeaderBtn MemberListOf(List<HeaderBtn> h, bool show, bool dm)
        {
            var shown = h.FirstOrDefault(b => !b.Expand && HasClass(b.Class, "selected_"));
            if (!show || shown != null) return shown;
            var i = PinsIndex(h, dm); var plain = h.Skip(i + 1).Where(b => !b.Expand && !Disabled(b)).ToList();
            return plain.Count == 0 || dm && plain.Count < 2 ? null : plain[plain.Count - 1];
        }
        /// <summary>Start Voice Call: the first of the two plain buttons before Pinned (voice, video) in a DM header; none in a call (they go).</summary>
        internal static HeaderBtn StartCallOf(List<HeaderBtn> h, bool dm) { var i = PinsIndex(h, true); return dm && i == 2 && h.Take(2).All(b => !b.Expand && !Disabled(b)) ? h[0] : null; }

        private bool InDm() => (DocumentPath() ?? "").StartsWith("/channels/@me/");
        private AutomationElement HeaderPins() => PinsOf(HeaderButtons(), InDm())?.El ?? Word("pins");
        private AutomationElement HeaderAddToDm() => AddToDmOf(HeaderButtons(), InDm())?.El ?? Word("addToDm");
        private AutomationElement HeaderMemberList(bool show) => MemberListOf(HeaderButtons(), show, InDm())?.El ?? Word("memberList");
        private AutomationElement HeaderStartCall() => StartCallOf(HeaderButtons(), InDm())?.El ?? Word("joinVoice") ?? Word("startCall");

        /// <summary>
        /// The user panel's buttons in order (the call bar among them: `panels_` > `wrapper_`), class-cached. A kept `panels_` element that
        /// throws or answers no button (the panel always holds the switches and the gear) is one Discord replaced: found again, once.
        /// </summary>
        private List<HeaderBtn> CallBar()
        {
            for (var again = false; ; again = true)
            {
                var p = UserPanel(); if (p == null) return new List<HeaderBtn>();
                try
                {
                    List<HeaderBtn> btns;
                    using (ClassRequest().Activate())
                        btns = p.FindAllDescendants(_cf.ByControlType(ControlType.Button)).Select(b => new HeaderBtn { El = b, Class = Cached(() => b.Properties.ClassName.ValueOrDefault, null) ?? "" }).ToList();
                    if (btns.Count > 0) return btns;
                }
                catch (Exception e) { if (again) Log?.Invoke("desktop call bar: " + e.Message); }
                _panel = null;
                if (again) return new List<HeaderBtn>();
            }
        }
        /// <summary>Disconnect: the last `lookBlank_` button before the first `lookFilled_` one (Noise Suppression precedes it); null out of a call.</summary>
        internal static HeaderBtn DisconnectOf(List<HeaderBtn> bar)
        {
            var filled = bar.FindIndex(b => HasClass(b.Class, "lookFilled_")); if (filled < 0) return null;
            return bar.Take(filled).LastOrDefault(b => HasClass(b.Class, "lookBlank_"));
        }
        /// <summary>Share Your Screen: the one `lookFilled_` button without `fullWidth_` (Camera, Activities and Soundboard have it; every in-call
        /// fixture); null out of a call. Not by its Toggle pattern: live it answers nothing at times (1.0.9268 while your stream runs; a cached
        /// tree read has it).</summary>
        internal static HeaderBtn ShareOf(List<HeaderBtn> bar) => bar.FirstOrDefault(b => HasClass(b.Class, "lookFilled_") && !HasClass(b.Class, "fullWidth_"));
        private AutomationElement BarDisconnect() => DisconnectOf(CallBar())?.El ?? Word("disconnect");
        /// <summary>Streaming: the Share button's `buttonActive_` class (read with the bar, in one search) or its Toggle state on — they agree in
        /// every fixture (both while your stream runs, neither while you only watch one); null = no button. A Toggle that answers nothing
        /// left this unknown: stop share then had no gate and no "off" to wait for.</summary>
        internal static bool? SharingOf(List<HeaderBtn> bar) => ShareOf(bar) is HeaderBtn s ? HasClass(s.Class, "buttonActive_") || s.On == true : (bool?)null;
        /// <summary>Toggle support and state of the `lookFilled_` buttons (the only call bar buttons ShareOf looks at).</summary>
        private static List<HeaderBtn> WithToggles(List<HeaderBtn> bar)
        {
            foreach (var b in bar.Where(b => HasClass(b.Class, "lookFilled_"))) { b.On = ToggleOf(b.El); b.Toggle = b.On != null; }
            return bar;
        }
        private AutomationElement BarShare() => ShareOf(WithToggles(CallBar()))?.El ?? Word("shareScreen");
        /// <summary>
        /// Stop Streaming: while the Share button is on, the user panel's `activityPanel_` > `panelButtonContainer_` holds one Button (no id, no
        /// class of its own). Only then: the panel has that shape for other activities. Gate and button come from one search of the panel (the
        /// bar's own buttons, each asked for its raw parents): a second walk from the kept panel element could miss what the first one saw.
        /// The pack word behind it (no pack but English has one: a French user's stop failed 20 times), with what the structure lacked in the log.
        /// </summary>
        private AutomationElement BarStopShare()
        {
            var bar = WithToggles(CallBar()); var sharing = SharingOf(bar);
            if (sharing == false) return null;
            var seen = "no Share button";
            if (sharing == true)
                try
                {
                    var w = _uia.TreeWalkerFactory.GetRawViewWalker();
                    bool InActivity(AutomationElement b)
                    {   // the button's parent or grandparent is the box, the box's parent the activity panel
                        var box = w.GetParent(b); if (box != null && !HasClass(box, "panelButtonContainer_")) box = w.GetParent(box);
                        return box != null && HasClass(box, "panelButtonContainer_") && HasClass(w.GetParent(box), "activityPanel_");
                    }
                    var hits = bar.Where(b => !HasClass(b.Class, "lookFilled_") && InActivity(b.El)).ToList();
                    if (hits.Count == 1) return hits[0].El;
                    seen = hits.Count + " activity panel buttons";
                }
                catch (Exception e) when (!Ends(e)) { seen = e.Message; }
            Log?.Invoke($"desktop stop share: not by structure ({seen}, {bar.Count} panel buttons)");
            return Word("stopStreaming");
        }
        /// <summary>Harness: the call bar as the actions see it (classes, toggles) and what Stop Streaming would press.</summary>
        internal object BarProbe()
        {
            var bar = WithToggles(CallBar()); var stop = BarStopShare();
            return new { sharing = SharingOf(bar), buttons = bar.Select(b => (b.On is bool on ? (on ? "on " : "off ") : "") + b.Class).ToList(), stop = stop == null ? null : ClassOf(stop) + " in " + ClassOf(_uia.TreeWalkerFactory.GetRawViewWalker().GetParent(stop)) };
        }
        /// <summary>`BarStopShare()`'s structural part in a recorded tree.</summary>
        internal static Node StopShareIn(Node root)
        {
            if (SharingOf(CallBarIn(root)) != true) return null;
            var hits = RawAll(root).Where(n => n.Has("activityPanel_")).SelectMany(p => p.Raw.Where(k => k.Has("panelButtonContainer_"))).SelectMany(c => c.Raw.Where(k => k.Type == ControlType.Button)).ToList();
            return hits.Count == 1 ? hits[0] : null;
        }
        internal static List<HeaderBtn> CallBarIn(Node root)
        {
            var panel = RawFirst(root, n => n.Has("panels_"));
            return panel == null ? new List<HeaderBtn>() : panel.Desc().Where(n => n.Type == ControlType.Button).Select(n => new HeaderBtn { Node = n, Class = n.Class, Name = n.Name, Expand = n.Expand != null, Toggle = n.Toggle != null, On = n.Toggle }).ToList();
        }
    }
}
