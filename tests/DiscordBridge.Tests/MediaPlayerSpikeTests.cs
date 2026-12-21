using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Xunit;
using Xunit.Abstractions;

namespace DiscordBridge.Tests
{
    /// <summary>
    /// The real player (`DISCORDBRIDGE_PLAYER=1`, else a note), muted: a public sample file and a YouTube video each reach "playing" with a picture
    /// rectangle and a capture delivers frames from it. Results → %TEMP%\DiscordBridge.Tests\player-results.txt. No Discord involved.
    /// </summary>
    public class MediaPlayerSpikeTests
    {
        private readonly ITestOutputHelper _out;
        public MediaPlayerSpikeTests(ITestOutputHelper o) { _out = o; }

        [Fact]
        public void Player_plays_a_file_and_youtube()
        {
            if (Environment.GetEnvironmentVariable("DISCORDBRIDGE_PLAYER") != "1") { _out.WriteLine("set DISCORDBRIDGE_PLAYER=1 to run"); return; }
            var lines = new List<string>();
            var t = new Thread(() =>
            {
                var d = Dispatcher.CurrentDispatcher;
                d.InvokeAsync(async () =>
                {
                    try
                    {
                        var dir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "player");
                        using (var p = new MediaPlayer(dir, s => lines.Add("log: " + s)))
                        {
                            await Case(p, "file", "https://interactive-examples.mdn.mozilla.net/media/cc0-videos/flower.mp4", lines);
                            await Case(p, "youtube", "youtube:" + (Environment.GetEnvironmentVariable("DISCORDBRIDGE_PLAYER_YT") ?? "aqz-KE-bpKQ"), lines);
                        }
                    }
                    catch (Exception ex) { lines.Add("exception: " + ex); }
                    finally { d.BeginInvokeShutdown(DispatcherPriority.Background); }
                });
                Dispatcher.Run();
            });
            t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join(TimeSpan.FromSeconds(120));
            var outDir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests"); Directory.CreateDirectory(outDir);
            File.WriteAllLines(Path.Combine(outDir, "player-results.txt"), lines);
            foreach (var l in lines) _out.WriteLine(l);
        }

        private static async Task Case(MediaPlayer p, string name, string source, List<string> lines)
        {
            var states = new List<string>(); MediaState last = null; var sw = Stopwatch.StartNew(); double firstPlaying = -1;
            void On(MediaState s) { last = s; if (states.Count == 0 || states[states.Count - 1] != s.State) states.Add(s.State + "@" + sw.ElapsedMilliseconds); if (s.State == "playing" && firstPlaying < 0) firstPlaying = sw.ElapsedMilliseconds; }
            p.Changed += On;
            var ok = await p.PlayAsync(source, 0, 100, true);
            while (sw.ElapsedMilliseconds < 20000 && (firstPlaying < 0 || sw.ElapsedMilliseconds - firstPlaying < 3000) && last?.State != "error") await Task.Delay(100);
            var frames = 0; var live = p.Live;
            if (live != null)
            {
                using (var crop = LiveCapture.Open(live.Handle, false, new System.Drawing.Rectangle(live.X, live.Y, live.Width, live.Height), 0, 60))
                {
                    var c = Stopwatch.StartNew();
                    while (c.ElapsedMilliseconds < 2000) { var f = crop?.TakeLatest(); if (f != null) { frames++; crop.Return(f); } await Task.Delay(5); }
                }
            }
            lines.Add($"{name}: started={ok} states={string.Join(",", states)} last={last?.State} t={last?.Time:0.0}/{last?.Duration:0.0} err={last?.Error} live={(live == null ? "none" : $"{live.X},{live.Y} {live.Width}x{live.Height}")} frames/2s={frames}");
            p.Changed -= On; p.Stop();
        }
    }
}
