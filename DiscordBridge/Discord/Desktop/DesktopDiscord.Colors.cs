using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Patterns;

namespace DiscordBridge
{
    /// <summary>
    /// Authors' role colors: Discord adds `usernameColorOnName_` to the header's name only together with an inline role color (web: the
    /// span's `style.color`; a name without a role color has neither), so its computed text color is the role color. UIA has it as the text
    /// attribute ForegroundColor (a COLORREF) of the document TextPattern's range over that element; IA2's text attributes carry the same
    /// (`color:rgb(…)`). `desaturateUserColors_` is a CSS filter and leaves the computed color alone. Reads only, once per message id.
    /// Member and voice names carry no class that tells a role color from the default one: not read.
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        private const int ColorBudgetMs = 150;
        private readonly Dictionary<string, string> _authorColors = new Dictionary<string, string>();
        private AutomationElement _document;

        /// <summary>Fills `AuthorColor` on header rows Discord draws in a role color (`AuthorColorShown`); newest first, `budgetMs` per call; worker thread.</summary>
        internal void AuthorColors(List<MessageInfo> rows, int budgetMs = ColorBudgetMs)
        {
            if (rows == null) return;
            var need = new List<MessageInfo>();
            foreach (var m in rows)
            {
                if (!m.AuthorColorShown || !string.IsNullOrEmpty(m.AuthorColor)) continue;
                if (_authorColors.TryGetValue(m.Id, out var known)) m.AuthorColor = known; else need.Add(m);
            }
            if (need.Count == 0) return;
            var clock = Stopwatch.StartNew(); var read = 0;
            try
            {
                var text = DocumentText(); if (text == null) return;
                var fg = _uia.TextAttributeLibrary.ForegroundColor;
                for (var i = need.Count - 1; i >= 0 && clock.ElapsedMilliseconds < budgetMs; i--)
                {
                    var name = AuthorName(RowOf(need[i])); if (name == null) continue;
                    object v;
                    try { v = text.RangeFromChild(name).GetAttributeValue(fg); }
                    catch (Exception) { _document = null; break; }   // the document went (a reload): found again next poll
                    var hex = ColorRefHex(v); if (hex == null) continue;
                    if (_authorColors.Count > 5000) _authorColors.Clear();
                    _authorColors[need[i].Id] = need[i].AuthorColor = hex; read++;
                }
            }
            catch (Exception ex) { Log?.Invoke($"desktop colors: {ex.GetType().Name}: {ex.Message}"); }
            if (read > 0) Log?.Invoke($"desktop colors: {read} of {need.Count} in {clock.ElapsedMilliseconds} ms");
            if (read > 0 && read < need.Count) Changed?.Invoke();   // the rest on the next poll
        }

        /// <summary>The page's document TextPattern (`RootWebArea`), kept.</summary>
        private ITextPattern DocumentText()
        {
            try { _document = _document ?? _win?.FindFirstDescendant(_cf.ByControlType(ControlType.Document)); return _document?.Patterns.Text.PatternOrDefault; }
            catch (Exception) { _document = null; return null; }
        }

        /// <summary>The rendered row by its exact AutomationId (the row knows its channel: no rows search).</summary>
        private AutomationElement RowOf(MessageInfo m)
        {
            if (string.IsNullOrEmpty(m.ChannelId)) return null;
            try { return _win?.FindFirstDescendant(_cf.ByAutomationId("chat-messages-" + m.ChannelId + "-" + m.Id)); } catch (Exception) { return null; }
        }

        /// <summary>The row's own `usernameColorOnName_` element (raw view), never the reply preview's quoted name.</summary>
        private AutomationElement AuthorName(AutomationElement row)
        {
            if (row == null) return null;
            var raw = _uia.TreeWalkerFactory.GetRawViewWalker();
            AutomationElement Find(AutomationElement at, int depth)
            {
                for (var k = raw.GetFirstChild(at); k != null; k = raw.GetNextSibling(k))
                {
                    string id, cls;
                    try { id = k.Properties.AutomationId.ValueOrDefault ?? ""; cls = k.Properties.ClassName.ValueOrDefault ?? ""; } catch (Exception) { continue; }
                    if (id.StartsWith("message-reply-context-") || id.StartsWith("message-accessories-") || HasClass(cls, "repliedMessage_")) continue;
                    if (HasClass(cls, "usernameColorOnName_")) return k;
                    if (depth < 8 && Find(k, depth + 1) is AutomationElement d) return d;
                }
                return null;
            }
            try { return Find(row, 0); } catch (Exception) { return null; }
        }

        /// <summary>UIA's ForegroundColor (COLORREF 0x00BBGGRR) → "#rrggbb"; null for anything else (a mixed or unsupported value).</summary>
        internal static string ColorRefHex(object v)
        {
            if (!(v is int c) || (c & unchecked((int)0xFF000000)) != 0) return null;
            return $"#{c & 0xFF:x2}{(c >> 8) & 0xFF:x2}{(c >> 16) & 0xFF:x2}";
        }
    }
}
