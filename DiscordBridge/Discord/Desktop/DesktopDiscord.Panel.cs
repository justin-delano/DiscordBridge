using System;
using System.Collections.Generic;
using System.Linq;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>
    /// The sidebar's bottom section by structure (`panels_`): the user panel (`container_`: the account box `accountPopoutButtonWrapper_`, the
    /// mute and deafen switches, their chevrons, the gear) and, in a call, the voice panel (`wrapper_` > `rtcConnectionStatus…` with the room's
    /// link, then the call bar). No word: a switch is an `audioButtonWithMenu_` Button with Toggle ([0] mute, [1] deafen, the web's
    /// `[role=switch]` order); the gear is the panel's last Button that is neither a switch nor a `buttonChevron_`; connected = the
    /// `rtcConnectionStatus…` Group exists (`RtcStatus`). The word path (`FindButton`) runs only where the structure finds nothing, logged once per action.
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        private AutomationElement _panel;
        /// <summary>`panels_`, found once by class and kept while it still has a box: every voice read searches inside it, not the window.</summary>
        private AutomationElement UserPanel()
        {
            try { if (_panel != null && _panel.BoundingRectangle.Width > 0) return _panel; } catch { }
            _panel = null;
            try { using (ClassRequest().Activate()) _panel = _win.FindAllDescendants(_cf.ByControlType(ControlType.Group)).FirstOrDefault(g => HasClass(g, "panels_")); } catch { _panel = null; }
            if (_panel != null) return _panel;
            var mute = Word("mute"); if (mute == null) return null;   // the switch's `panels_` ancestor
            var walker = _uia.TreeWalkerFactory.GetRawViewWalker();
            for (var a = walker.GetParent(mute); a != null && a.ControlType != ControlType.Window; a = walker.GetParent(a))
                if (HasClass(a, "panels_")) return _panel = a;
            return null;
        }
        /// <summary>`UserPanel()` in a recorded tree.</summary>
        private Node LocateUserPanel(Node root)
        {
            var panel = RawFirst(root, n => n.Has("panels_")); if (panel != null) return panel;
            var mute = FindButtonIn(root, "mute");
            return mute == null ? null : Ancestors(root, mute).TakeWhile(a => a.Type != ControlType.Window).FirstOrDefault(a => a.Has("panels_"));
        }

        /// <summary>The mute ([0]) and deafen ([1]) switches in order; empty when the panel is not found.</summary>
        private List<AutomationElement> Switches(AutomationElement panel = null)
        {
            var p = panel ?? UserPanel(); if (p == null) return new List<AutomationElement>();
            try { using (ClassRequest().Activate()) return p.FindAllDescendants(_cf.ByControlType(ControlType.Button)).Where(b => HasClass(b, "audioButtonWithMenu_")).ToList(); }
            catch { return new List<AutomationElement>(); }
        }
        /// <param name="action">mute | deafen</param>
        private AutomationElement SwitchButton(string action, AutomationElement panel = null) => SwitchOf(Switches(panel), action, panel);
        private AutomationElement SwitchOf(List<AutomationElement> switches, string action, AutomationElement panel)
        {
            var i = action == "deafen" ? 1 : 0;
            return i < switches.Count ? switches[i] : Word(action, panel);
        }
        private static List<Node> SwitchesIn(Node panel) => panel == null ? new List<Node>() : panel.Desc().Where(n => n.Type == ControlType.Button && n.Has("audioButtonWithMenu_")).ToList();
        private Node SwitchIn(Node panel, string action) { var sw = SwitchesIn(panel); var i = action == "deafen" ? 1 : 0; return i < sw.Count ? sw[i] : FindButtonIn(panel, action); }

        /// <summary>In a call or a voice channel: the voice panel shows the connection status (ping, the room's link). Without a panel, the word path.</summary>
        private bool Connected(AutomationElement panel)
        {
            if (panel == null) return Word("disconnect") != null;
            try { using (ClassRequest().Activate()) return panel.FindAllDescendants(_cf.ByControlType(ControlType.Group)).Any(g => HasClass(g, RtcStatus)); } catch { return false; }
        }
        private bool ConnectedIn(Node panel, Node root) => panel != null ? RawAll(panel).Any(n => n.Has(RtcStatus)) : FindButtonIn(root, "disconnect") != null;
        /// <summary>Any `rtcConnectionStatus…` module token: a user's app 1.0.9267 (hover-roll status Button, quest bar above it) carried only
        /// `rtcConnectionStatusConnected__` + `rtcConnectionStatusLabel__`, without the bare `rtcConnectionStatus__` the owner's has.</summary>
        internal const string RtcStatus = "rtcConnectionStatus";

        /// <summary>The account box (`accountPopoutButtonWrapper_`): display name, handle, status, custom status as its Texts in order.</summary>
        private AutomationElement AccountBox()
        {
            var p = UserPanel(); if (p == null) return null;
            try { using (ClassRequest().Activate()) return p.FindAllDescendants(_cf.ByControlType(ControlType.Group)).FirstOrDefault(g => HasClass(g, "accountPopoutButtonWrapper_")); } catch { return null; }
        }
        /// <summary>User Settings: the panel's last Button that is no switch and no chevron (the web's rule: the last non-switch, non-chevron button).</summary>
        private AutomationElement SettingsGear()
        {
            var p = UserPanel();
            if (p != null)
                try
                {
                    using (ClassRequest().Activate())
                    {
                        var last = p.FindAllDescendants(_cf.ByControlType(ControlType.Button)).LastOrDefault(b => !HasClass(b, "audioButtonWithMenu_") && !HasClass(b, "buttonChevron_") && !HasClass(b, "accountPopoutButton_") && !HasClass(b, "centerButton_"));
                        if (last != null && HasClass(last, "button_")) return last;
                    }
                }
                catch { }
            return Word("settings");
        }

        /// <summary>User Settings is open: its sidebar `sectionList_` exists.</summary>
        private bool SettingsShown()
        {
            try { using (ClassRequest().Activate()) return _win.FindAllDescendants(_cf.ByControlType(ControlType.Group)).Any(g => HasClass(g, "sectionList_")); } catch { return false; }
        }

        /// <summary>The word path (`FindButton`) where the structure found nothing, logged once per action so a log shows what still rests on a pack.</summary>
        private AutomationElement Word(string action, AutomationElement scope = null)
        {
            var e = FindButton(action, scope);
            if (e != null) WordFallback(action);
            return e;
        }
        private void WordFallback(string what) { lock (_wordFallbacks) if (_wordFallbacks.Add(what)) Log?.Invoke("desktop word fallback: " + what); }
        private readonly HashSet<string> _wordFallbacks = new HashSet<string>();
    }
}
