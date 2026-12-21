using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>
    /// Posted input beyond the left click (context menus, text), built on the ghost (`WithShown`). Internal: the dashboard's probes drive
    /// these until each path is measured; the backend uses them once a parity row passes.
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        internal T Shown<T>(string what, T fail, Func<IntPtr, bool, T> work) => WithShown(what, fail, work);
        internal AutomationElement Root => Ready() ? _win : null;
        internal FlaUI.Core.Conditions.ConditionFactory Cf => _cf;
        internal bool Post(IntPtr h, AutomationElement el, string what, bool right = false, bool twice = false) => PostClick(h, el, what, right, twice: twice);
        internal AutomationElement Button(string action) => Ready() ? action == "settings" ? SettingsGear() : Word(action) : null;
        internal bool OpenEmojiPicker(IntPtr h) => OpenStatusPicker(h);
        internal AutomationElement EmojiGrid() => PickerGrid();
        internal AutomationElement EmojiStatusInput() => StatusInput();
        internal AutomationElement EmojiAccountPopout() => AccountPopout();
        internal bool ScrollInto(AutomationElement el, string what) => ScrollTo(el, what);
        /// <summary>The ghost's z-order slot: the nearest window above `h` that Discord does not own; zero = the top of the non-topmost band.</summary>
        internal static IntPtr ZSlotAbove(IntPtr h) => SlotAbove(h);

        /// <summary>Posted WM_MOUSEMOVE at the element's center: opens a menu item's submenu (no click, no focus).</summary>
        internal bool Hover(IntPtr h, AutomationElement el)
        {
            var r = el.BoundingRectangle; if (r.Width <= 0) return false;
            var p = new POINT { X = (int)(r.X + r.Width / 2), Y = (int)(r.Y + r.Height / 2) }; ScreenToClient(h, ref p);
            PostMessage(h, 0x0200, IntPtr.Zero, (IntPtr)((p.Y << 16) | (p.X & 0xFFFF)));
            return true;
        }

        /// <summary>The open context menu: Discord renders it in the DOM (`role=menu`, HTML id = AutomationId), so it is in the UIA tree.</summary>
        internal AutomationElement OpenMenu() { try { return Ready() ? _win.FindFirstDescendant(_cf.ByControlType(ControlType.Menu)) : null; } catch { return null; } }
        internal static string ClassOf(AutomationElement e) { try { return e?.ClassName ?? ""; } catch { return ""; } }

        /// <summary>Chromium ORs the key state into posted characters too (Ctrl+letter = a shortcut): refused while a modifier is held (`NoModifier`).</summary>
        /// <remarks>No pacing: posted messages are processed in order; callers verify the result (the box's value).</remarks>
        internal static void PostChars(IntPtr target, string text) { NoModifier("typing"); foreach (var ch in text) PostMessage(target, 0x0102 /*WM_CHAR*/, (IntPtr)ch, (IntPtr)1); }

        /// <summary>
        /// Returns once no Shift/Ctrl/Alt/Win is down (≤ 1.5 s); else throws `ModifierHeldException` and the command ends: a command carrying on
        /// past a skipped press acts on the wrong state (dm.open skipped Home, read another list, answered "DM not found"). Inside an `InputScope`
        /// the refusal sticks: every later press of that command is refused at once, also when a `catch` on the way swallowed the first one —
        /// except its cleanup (`Abort.Cleanup`): closing what the command opened waits ≤ `CleanupKeysMs` for the keys' release (a status dialog
        /// stayed open in Discord after a stop: its Close is a click).
        /// </summary>
        internal static void NoModifier(string what)
        {
            if (Abort.InCleanup) { if (WaitFor(() => !KeysHeld(), CleanupKeysMs)) return; throw new ModifierHeldException(what); }
            var scope = _inputScope;
            if ((scope == null || !scope.Refused) && WaitFor(() => !KeysHeld(), 1500)) return;
            if (scope != null) scope.Refused = true;
            throw new ModifierHeldException(what);
        }
        internal static int CleanupKeysMs = 10000;
        /// <summary>Whether Shift/Ctrl/Alt/Win is down; a seam for tests.</summary>
        internal static Func<bool> KeysHeld = ModifierDown;
        [ThreadStatic] private static InputScope _inputScope;
        /// <summary>One command's presses on the worker thread (`DesktopBackend.Bg`); `Refused` once one was refused for a held modifier.</summary>
        internal sealed class InputScope : IDisposable
        {
            private readonly InputScope _outer;
            public bool Refused;
            public InputScope() { _outer = _inputScope; _inputScope = this; }
            public void Dispose() => _inputScope = _outer;
        }
        internal static void PostKey(IntPtr target, int vk)
        {
            PostMessage(target, 0x0100 /*WM_KEYDOWN*/, (IntPtr)vk, (IntPtr)1);
            PostMessage(target, 0x0101 /*WM_KEYUP*/, (IntPtr)vk, (IntPtr)unchecked((int)0xC0000001));
        }

        /// <summary>Chromium's child windows of the top-level one (`Chrome_RenderWidgetHostHWND` = the "Chrome Legacy Window").</summary>
        internal static List<Tuple<IntPtr, string>> Children(IntPtr h)
        {
            var l = new List<Tuple<IntPtr, string>>();
            EnumChildWindows(h, (c, x) => { var s = new StringBuilder(128); GetClassName(c, s, 128); l.Add(Tuple.Create(c, s.ToString())); return true; }, IntPtr.Zero);
            return l;
        }
        private delegate bool ChildProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr h, ChildProc cb, IntPtr l);
    }

    /// <summary>A posted press refused while Shift/Ctrl/Alt/Win is held (Chromium ORs the real key state into posted input): the command ends, "modifier-held".</summary>
    public sealed class ModifierHeldException : Exception
    {
        public const string Code = "modifier-held";
        public ModifierHeldException(string what) : base(what + ": " + Code) { }
    }
}
