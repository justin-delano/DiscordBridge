using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace DiscordBridge.Dashboard
{
    /// <summary>Fixtures, Selectors (LEARN), Console and Checks.</summary>
    public partial class MainWindow
    {
        // ---------------- Fixtures ----------------
        private string FixturesDir => Path.GetFullPath(Path.Combine(RepoRoot, "fixtures"));   // <solution>/fixtures (Tests copy it)
        private FixtureCapture Fixtures() { var f = new FixtureCapture(_host, _reader, _actions, Path.Combine(FixturesDir, "web")) { Anonymize = FixtureAnon.IsChecked == true }; f.Log += Log; return f; }
        private async void CaptureSet_Click(object s, RoutedEventArgs e)
        {
            Status("capturing fixtures…");
            var files = await Fixtures().CaptureSetAsync();
            FixturesList.ItemsSource = files;
            Status($"{files.Count} fixture(s) → {FixturesDir}");
        }
        private async void CaptureOne_Click(object s, RoutedEventArgs e) { var f = await Fixtures().SaveAsync(FixtureName.Text.Trim() == "" ? "custom" : FixtureName.Text.Trim()); FixturesList.ItemsSource = new[] { f }; Status("saved " + f); }
        private void OpenFixtures_Click(object s, RoutedEventArgs e) { Directory.CreateDirectory(FixturesDir); System.Diagnostics.Process.Start("explorer.exe", FixturesDir); }

        // ---------------- Selectors ----------------

        /// <summary>Learn icon signatures from English labels for whatever buttons are on screen right now; merges into the JSON.</summary>
        private async void Learn_Click(object s, RoutedEventArgs e)
        {
            await ShowLanguageAsync();
            await _reader.HoverLastMessageAsync();            // toolbar: reply / add reaction / edit / more
            var results = await Timed("learn", () => _reader.LearnIconsAsync()) ?? new List<LearnResult>();
            await _reader.HoverLastMessageAsync(shift: true); // Shift-hover reveals Delete
            var more = await _reader.LearnIconsAsync();
            foreach (var m in more) if (m.Found && !results.Any(r => r.Action == m.Action && r.Found)) results.Add(m);
            ProbeList.ItemsSource = results;
            _selectors = _reader.Selectors; _actions.Selectors = _selectors;      // reader mutated Icons in place
            SelectorsJson.Text = _selectors.ToJson();
            UpdateLearnText();
            Status($"learned {results?.Count(r => r.Found) ?? 0} button(s) — toggle mute/deafen, join a voice channel, open a DM, open the Friends page (createDm), share, and press LEARN after each; then Save selectors.json");
        }

        private async void DumpControls_Click(object s, RoutedEventArgs e) => ProbeList.ItemsSource = await Timed("controls", () => _reader.DumpControlsAsync());
        private async void DumpLabels_Click(object s, RoutedEventArgs e) => ProbeList.ItemsSource = await Timed("labels", () => _reader.DumpLabelsAsync());

        private async void Probe_Click(object s, RoutedEventArgs e) => ProbeList.ItemsSource = await Timed("probe", () => _reader.ProbeAsync(_openGuild));
        private void ApplySelectors_Click(object s, RoutedEventArgs e)
        {
            try { _selectors = Selectors.FromJson(SelectorsJson.Text); _reader.Selectors = _selectors; _actions.Selectors = _selectors; UpdateLearnText(); Status("selectors applied"); }
            catch (Exception ex) { Status("bad JSON: " + ex.Message); }
        }
        private void ResetSelectors_Click(object s, RoutedEventArgs e) { SelectorsJson.Text = Selectors.Default().ToJson(); ApplySelectors_Click(s, e); }
        private void SaveSelectors_Click(object s, RoutedEventArgs e) { ApplySelectors_Click(s, e); _selectors.Save(_selectorsPath); Status("saved " + _selectorsPath); }

        // ---------------- Console ----------------

        private async void Console_Click(object s, RoutedEventArgs e)
        {
            var js = ConsoleIn.Text;
            if (System.Text.RegularExpressions.Regex.IsMatch(js, @"\b(fetch|XMLHttpRequest|localStorage|indexedDB|document\.cookie|token)\b"))
            { ConsoleOut.Text = "refused: that snippet touches network/storage/token — keep reads DOM-only"; return; }
            try { ConsoleOut.Text = await _reader.EvalRawAsync("(()=>{ try { return JSON.stringify(" + js + "); } catch(e){ return 'ERR '+e; } })()"); }
            catch (Exception ex) { ConsoleOut.Text = ex.Message; }
        }

        // ---------------- Checks ----------------

        private async void RunChecks_Click(object s, RoutedEventArgs e)
        {
            ChecksList.Items.Clear();
            await Check("host ready", () => Task.FromResult(_host.IsReady));
            await Check("logged in", () => _reader.IsLoggedInAsync(true));
            await Check("servers > 0", async () => (await _reader.GetServersAsync(true)).Count > 0);
            await Check("dms > 0", async () => (await _reader.GetDmsAsync(true)).Count > 0);
            await Check("open first DM + messages > 0", async () =>
            {
                var dm = (await _reader.GetDmsAsync(true)).FirstOrDefault(); if (dm == null) return false;
                await _actions.OpenDmAsync(G(), dm.Id);
                return await Wait.UntilAsync(async () => (await _reader.GetMessagesAsync(true)).Count > 0, 3000);
            });
            await Check("mute button learned and on screen", async () => await _reader.EvalRawAsync(Scripts.IconPresent("mute")) == "true");
            await Check("mute state readable (aria-checked or learned on/off)", async () => (await _reader.GetIconStateAsync("mute")).HasValue);
            await Check("all buttons learned (mute, deafen, disconnect, joinVoice, shareScreen, stopStreaming, startCall, startVideoCall)", () => Task.FromResult(!_selectors.MissingIcons().Any()));
            await Check("all selectors parse", async () => (await _reader.ProbeAsync(_openGuild)).All(p => p.Error == null || p.Name.StartsWith("icon:")));
            await Check("composer present", async () => await _reader.EvalRawAsync("!!document.querySelector(" + Newtonsoft.Json.JsonConvert.SerializeObject(_selectors.Composer) + ")") == "true");
            Status("checks done");
        }

        private async void HiddenCheck_Click(object s, RoutedEventArgs e)
        {
            ChecksList.Items.Clear();
            _host.SetVisible(false); HideView.IsChecked = true;
            await _host.RenderedAsync();
            await Check("hidden: servers readable", async () => (await _reader.GetServersAsync(true)).Count > 0);
            await Check("hidden: dms readable", async () => (await _reader.GetDmsAsync(true)).Count > 0);
            await Check("hidden: open DM + read messages", async () =>
            {
                var dm = (await _reader.GetDmsAsync(true)).Skip(1).FirstOrDefault() ?? (await _reader.GetDmsAsync(true)).FirstOrDefault();
                if (dm == null) return false;
                await _actions.OpenDmAsync(G(), dm.Id);
                return await Wait.UntilAsync(async () => (await _reader.GetMessagesAsync(true)).Count > 0, 3000);
            });
            await Check("hidden: toggle mute twice (state flips and returns)", async () =>
            {
                var before = await _reader.GetIconStateAsync("mute"); if (!before.HasValue) return false;
                await _actions.ToggleMuteAsync(G()); await Wait.UntilAsync(async () => await _reader.GetIconStateAsync("mute") != before, 1500);
                var mid = await _reader.GetIconStateAsync("mute");
                await _actions.ToggleMuteAsync(G()); await Wait.UntilAsync(async () => await _reader.GetIconStateAsync("mute") != mid, 1500);
                var after = await _reader.GetIconStateAsync("mute");
                return mid == !before.Value && after == before;
            });
            _host.SetVisible(true); HideView.IsChecked = false;
            Status("hidden-mode checks done");
        }

        private async Task Check(string name, Func<Task<bool>> f)
        {
            var sw = Stopwatch.StartNew(); string res;
            try { res = (await f()) ? "PASS" : "FAIL"; } catch (Exception ex) { res = "ERR " + ex.Message; }
            ChecksList.Items.Add($"{res,-5} {sw.ElapsedMilliseconds,5} ms  {name}");
        }
    }
}
