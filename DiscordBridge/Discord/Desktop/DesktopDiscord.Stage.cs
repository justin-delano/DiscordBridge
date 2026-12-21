using System;
using System.IO;
using System.Linq;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>
    /// The regression runner's setup steps (tools/Dashboard/Regress): the opening half of a shipped action, left open for a capture, and its
    /// close. Kinds: menu &lt;mid&gt; · forward &lt;mid&gt; · switcher &lt;text&gt; · files &lt;path|path…&gt; · status · settings &lt;row key&gt; · pins · reactors &lt;mid&gt;.
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        /// <summary>Null once the layer shows, else why not (nothing left open).</summary>
        internal string Stage(string kind, string arg) => WithShown("desktop stage " + kind, "not-shown", (h, ghost) =>
        {
            switch (kind)
            {
                case "menu":
                    {
                        var row = Row(arg); if (row == null) return "message " + arg + " not rendered";
                        return MessageMenu(h, row, id => id.StartsWith("message-")) != null ? null : "no message menu";
                    }
                case "forward":
                    if (!MenuItem(h, arg, "message-forward")) return "forward-not-available";
                    return WaitFor(() => ForwardModal() != null, 2000) ? null : "forward-modal-not-open";
                case "switcher":
                    if (TypeInSwitcher(h, arg, "desktop stage switcher")) return null;
                    if (SwitcherInput() != null) Escape(h, () => SwitcherInput() == null, "desktop switcher");
                    return "switcher-not-typed";
                case "files":
                    {
                        var paths = arg.Split('|');
                        var missing = paths.FirstOrDefault(p => !File.Exists(p)); if (missing != null) return "file-missing:" + Path.GetFileName(missing);
                        var box = ComposerEdit(); if (box == null) return "no-composer";
                        if (TrayItems().Count > 0) return "upload-tray-not-empty";
                        return PasteFiles(h, box, paths);
                    }
                case "status":
                    {
                        var why = StatusSubmenu(h, "set-status-submenu");
                        if (why != null) CloseAccountLayers(h);
                        return why;
                    }
                case "settings":
                    {
                        // desktop settings rows carry only their localized label: the word pack's for that key
                        if (!_settingsRows.TryGetValue(arg, out var label)) return "no word-pack label for settings row " + arg;
                        var gear = SettingsGear(); if (gear == null) return "no settings button";
                        if (!PostClick(h, gear, "desktop settings")) return "gear-not-pressed";
                        var row = Settled(() => SettingsRow(label), 2000);
                        if (row != null && PostClick(h, row, "desktop settings " + arg)) return null;
                        Escape(h, () => !SettingsShown(), "desktop settings", 3, 1000);
                        return "no settings row " + label;
                    }
                case "reactors":
                    if (!MenuItem(h, arg, "message-reactions")) return "reactors-not-available";
                    return Settled(ReactionsModal, 2000) != null ? null : "reactors-modal-not-open";
                case "pins":
                    {
                        if (PinsPopout() != null) return null;
                        var btn = HeaderPins(); if (btn == null) return "no pins button";
                        if (!PostClick(h, btn, "desktop stage pins") || !WaitFor(() => PinsPopout() != null, 1500) && !PinsByWord(h, ref btn)) return "pins-popout-not-open";
                        var last = -1; WaitFor(() => { var n = PinnedRows().Count; var same = n == last; last = n; return same && n > 0; }, 1500);   // rows arrive after Discord's fetch
                        return null;
                    }
                default: return "unknown stage " + kind;
            }
        });

        /// <summary>Closes what `Stage(kind, arg)` opened; a layer already gone is left alone.</summary>
        internal void Unstage(string kind, string arg) => WithShown("desktop unstage " + kind, false, (h, ghost) =>
        {
            switch (kind)
            {
                case "menu": if (OpenMenu() != null) CloseMenu(h); break;
                case "forward": CloseForward(h); break;
                case "switcher": if (SwitcherInput() != null) Escape(h, () => SwitcherInput() == null, "desktop switcher"); break;
                case "files": ClearTray(h); break;
                case "status": CloseAccountLayers(h); break;
                case "settings":
                    if (SettingsShown()) Escape(h, () => !SettingsShown(), "desktop settings", 3, 1000);
                    break;
                case "reactors": Escape(h, () => ReactionsModal() == null, "desktop reactors", 1, 1000); break;
                case "pins": if (PinsPopout() != null && HeaderPins() is AutomationElement b) PostClick(h, b, "desktop unstage pins"); break;
            }
            return true;
        });

        private AutomationElement SettingsRow(string label)
        {
            try { var row = _win.FindFirstDescendant(_cf.ByControlType(ControlType.Hyperlink).And(_cf.ByName(label))); if (row != null) WordFallback("settings row"); return row; } catch { return null; }
        }
    }
}
