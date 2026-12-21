using System.Collections.Generic;
using System.Linq;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;

namespace DiscordBridge
{
    /// <summary>
    /// Where call UI renders (live, app 1.0.9267; fixtures dm-ring, dm-call, dm-call-stream, voice-live, voice-stream), so its searches skip the
    /// rest of the window (every button of it cost 90–110 ms a poll): `Floating` = `#app-mount`'s children beside the app body (the ring popup
    /// `wrapper_` > `root_ elevationHigh_`, picture-in-picture under `layerContainer_`); `CallView` = `chat_`'s `wrapper_` children, the shown
    /// conversation's call view (a DM's `callContainer_` with `participant_` tiles and its Join button, a room's or a stream's `tileChild_`
    /// grid, the call bar's `attachedButton_`s: 57–89 elements, where the chat beside it holds up to 1,700). Home and Friends have no `chat_`:
    /// no call view. `Lost` = the body's module path to `page_` did not match (Discord restructured): whole-window searches, as before.
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        internal sealed class CallScopes
        {
            public readonly List<AutomationElement> Floating = new List<AutomationElement>(), CallView = new List<AutomationElement>();
            public bool Lost;
        }
        private static readonly string[] ToPage = { "app_", "layers_", "baseLayer_", "container_", "base_", "page_" };
        private bool _scopesLost;

        /// <summary>Walked live, outside any cache request (the tree walker threw inside one: GetFirstChildElementBuildCache).</summary>
        private CallScopes FindCallScopes()
        {
            var s = new CallScopes(); var raw = _uia.TreeWalkerFactory.GetRawViewWalker();
            AutomationElement Child(AutomationElement e, string tok) { for (var c = e == null ? null : raw.GetFirstChild(e); c != null; c = raw.GetNextSibling(c)) if (HasClass(c, tok)) return c; return null; }
            var mount = _win?.FindFirstDescendant(_cf.ByAutomationId("app-mount"));
            AutomationElement body = null;
            for (var c = mount == null ? null : raw.GetFirstChild(mount); c != null; c = raw.GetNextSibling(c)) { if (body == null && HasClass(c, "app_")) body = c; else s.Floating.Add(c); }
            var page = body; foreach (var tok in ToPage) page = Child(page, tok);
            if (page == null)
            {
                s.Lost = true;
                if (!_scopesLost) { _scopesLost = true; Log?.Invoke("desktop call scopes: app structure not found, whole-window searches"); }
                return s;
            }
            var chat = Child(page, "chat_");
            for (var c = chat == null ? null : raw.GetFirstChild(chat); c != null; c = raw.GetNextSibling(c)) if (HasClass(c, "wrapper_")) s.CallView.Add(c);
            return s;
        }
        /// <summary>`cond` in the scopes (the whole window when lost); run inside the caller's cache request.</summary>
        private IEnumerable<AutomationElement> FindIn(CallScopes s, IEnumerable<AutomationElement> scopes, ConditionBase cond) =>
            s.Lost ? _win.FindAllDescendants(cond) : scopes.SelectMany(x => x.FindAllDescendants(cond));

        /// <summary>The same scopes in a recorded tree (raw view), null when lost.</summary>
        private static (List<Node> floating, List<Node> callView)? CallScopesIn(Node root)
        {
            var mount = RawFirst(root, x => x.Id == "app-mount"); if (mount == null) return null;
            var body = mount.Raw.FirstOrDefault(x => x.Has("app_"));
            var page = body; foreach (var tok in ToPage) page = page?.Raw.FirstOrDefault(x => x.Has(tok));
            if (page == null) return null;
            var chat = page.Raw.FirstOrDefault(x => x.Has("chat_"));
            return (mount.Raw.Where(x => !ReferenceEquals(x, body)).ToList(), chat?.Raw.Where(x => x.Has("wrapper_")).ToList() ?? new List<Node>());
        }
    }
}
