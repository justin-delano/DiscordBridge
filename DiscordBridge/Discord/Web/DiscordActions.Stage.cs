using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>
    /// The regression runner's setup steps (tools/Dashboard/Regress): the opening half of a shipped action, left open for a capture, and its
    /// close. Kinds as `DesktopDiscord.Stage`, plus draft &lt;text&gt; (typed into the message box, not sent: the other tier reads the typing).
    /// </summary>
    public sealed partial class DiscordActions
    {
        private static readonly UserGesture Regress = UserGesture.FromUi("regress");

        /// <summary>Null once the layer shows, else why not (nothing left open).</summary>
        internal Task<string> StageAsync(string kind, string arg) => Guard.Act(Regress, async () =>
        {
            switch (kind)
            {
                case "menu": return await MessageMenuAsync(arg, null, click: false, keep: true) ? null : "no message menu on " + arg;
                case "forward":
                    if (!await MessageMenuAsync(arg, "message-forward")) return "forward-not-available";
                    return await UntilJsAsync(Scripts.ForwardOpen(), 2000) ? null : "forward-modal-not-open";
                case "switcher":
                    {
                        if (!await TypeInSwitcherAsync(arg, "web stage switcher"))
                        { await EscapeAsync(async () => await SwitcherValueAsync() == null, "web switcher"); return "switcher-not-typed"; }
                        await SteadyAsync(Scripts.SwitcherRows(), 1500);   // rows follow the text
                        return null;
                    }
                case "files":
                    {
                        var paths = arg.Split('|');
                        if (paths.Any(p => !System.IO.File.Exists(p))) return "file-missing";
                        var why = await StageFilesInAsync(paths);
                        return why == null ? null : JsonConvert.DeserializeObject<string>(why);
                    }
                case "status":
                    {
                        var why = await StatusSubmenuAsync(Scripts.StatusMenu);
                        if (why != null) await CloseAccountPopoutAsync();
                        return why;
                    }
                case "settings":
                    if (!await SettingsNav.OpenAsync(_host, Log)) return "no-settings";
                    if (await SettingsNav.ClickRowAsync(_host, arg)) return null;
                    await SettingsNav.CloseVerifiedAsync(_host);
                    return "no settings row " + arg;
                case "reactors":
                    if (await MessageMenuAsync(arg, "message-reactions") && await UntilJsAsync(Scripts.ReactionsOpen(), 2000)) return null;
                    await CloseMenusAsync(); return "reactors-modal-not-open";
                case "pins":
                    if (!await ClickIconAsync("pins")) return "no pins button";
                    return await UntilJsAsync(Scripts.PinsOpen(), 2000) ? null : "pins-popout-not-open";
                case "draft":
                    {
                        var state = JsonConvert.DeserializeObject<ComposerState>(await _host.EvalAsync(Scripts.ComposerState())) ?? new ComposerState();
                        if (!state.Editable) return "cannot-type:" + state.Reason;
                        var f = await _host.EvalAsync(Scripts.FocusComposer()); if (f != "\"ok\"") return f.Trim('"');
                        await TypeAsync(arg);
                        return await _host.EvalAsync(Scripts.ComposerTextIs(arg)) == "true" ? null : "typing-unconfirmed";
                    }
                default: return "unknown stage " + kind;
            }
        });

        /// <summary>Closes what `StageAsync(kind, arg)` opened; a layer already gone is left alone.</summary>
        internal Task UnstageAsync(string kind, string arg) => Guard.Act(Regress, async () =>
        {
            switch (kind)
            {
                case "menu": await CloseMenusAsync(); break;
                case "forward": await CloseForwardAsync(); break;
                case "switcher": await EscapeAsync(async () => await SwitcherValueAsync() == null, "web switcher"); break;
                case "files": await ClearTrayAsync(); break;
                case "status": await CloseAccountPopoutAsync(); break;
                case "settings": await SettingsNav.CloseVerifiedAsync(_host); break;
                case "pins": await ClosePopupAsync(); break;
                case "reactors": await EscapeJsAsync(Scripts.ReactionsClosed(), "reactors", 3, 1000); break;
                case "draft":
                    if (await _host.EvalAsync(Scripts.ComposerTextIs("")) == "true") break;
                    if (await _host.EvalAsync(Scripts.FocusComposer()) != "\"ok\"") break;
                    await _host.PressCtrlAAsync(); await _host.PressKeyAsync("Backspace", "Backspace", 8);
                    if (!await UntilJsAsync(Scripts.ComposerTextIs(""), 1000)) Log?.Invoke("web draft: the message box kept its text");
                    break;
            }
            return true;
        });
    }
}
