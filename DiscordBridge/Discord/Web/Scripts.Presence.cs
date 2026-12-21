namespace DiscordBridge
{
    /// <summary>
    /// Your status and custom status, set through the user panel's account popout (same hooks on Discord Desktop, DesktopDiscord.Presence):
    /// `accountPopout_` > the status item = the `menuItemContent_` (role=button) carrying aria-expanded (UIA: ExpandCollapse) → `#set-status-submenu`
    /// > `#set-status-submenu-<online|idle|dnd|invisible>`: a click sets it with no end (idle/dnd/invisible also open a duration submenu,
    /// `#set-status-submenu-<s>--<s>-<ms|undefined>`, not needed). The item's own icon = `mask="url(#svg-mask-status-<s>)"` (invisible: `offline`).
    /// Custom status: the popout's `custom-status_` buttons, Edit = aria-haspopup=dialog (UIA ExpandCollapse), Clear = without (UIA Invoke); both
    /// render only while the bubble is hovered. The bubble = `editable_` > `outer_`: role=group while a status is set, role=button ("Add custom
    /// status", opens the dialog) while none. Dialog
    /// (`#custom-status-input` textarea, max 128) > `actionBar_` > the expiry select (role=button, aria-haspopup=listbox; UIA ExpandCollapse; the web wraps
    /// it in `clearAfterSelectContainer_`, Discord Desktop 1.0.9266 does not) → options with ids
    /// ending `___TODAY` / `___<ms>` / `___DONT_CLEAR`; Save = `actionBar_` `primary_`. Escape closes one layer.
    /// </summary>
    public static partial class Scripts
    {
        public const string StatusItem = "[class*=\"accountPopout_\"] [class*=\"menuItemContent_\"][aria-expanded]";
        public const string StatusMenu = "#set-status-submenu";
        internal static string StatusMenuItem(string s) => "#set-status-submenu-" + s;   // a selector, not a script
        public const string CustomStatusBubble = "[class*=\"accountPopout_\"] [class*=\"editable_\"] > [class*=\"outer_\"][role=\"group\"]";
        public const string AddCustomStatus = "[class*=\"accountPopout_\"] [class*=\"editable_\"] > [class*=\"outer_\"][role=\"button\"]";
        public const string EditCustomStatus = "[class*=\"accountPopout_\"] [class*=\"custom-status_\"][aria-haspopup]";
        public const string ClearCustomStatus = "[class*=\"accountPopout_\"] [class*=\"custom-status_\"]:not([aria-haspopup])";
        public const string CustomStatusInput = "#custom-status-input";
        public const string ClearAfterSelect = "[role=\"dialog\"]:has(#custom-status-input) [class*=\"actionBar_\"] [aria-haspopup=\"listbox\"]";
        public const string ClearAfterNever = "[role=\"listbox\"] [role=\"option\"][id$=\"___DONT_CLEAR\"]";
        public const string SaveCustomStatus = "[role=\"dialog\"]:has(#custom-status-input) [class*=\"actionBar_\"] button[class*=\"primary_\"]";

        /// <summary>The status the open account popout's status item shows (its icon's mask id), "" when unreadable.</summary>
        public static string PopoutStatus() => F("const i=q1(" + J(StatusItem) + "); const m=i&&q1('[mask*=\"svg-mask-status-\"]',i);"
            + " const mm=m?(m.getAttribute('mask')||'').match(/svg-mask-status-(online|idle|dnd|invisible|offline)\\b/):null; return mm?mm[1]:'';");
        public static string CustomStatusValue() => F("const t=q1(" + J(CustomStatusInput) + "); return t?t.value:null;");
    }
}
