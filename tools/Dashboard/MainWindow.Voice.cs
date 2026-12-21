using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace DiscordBridge.Dashboard
{
    /// <summary>The Voice tab: calls, devices, levels, screen share.</summary>
    public partial class MainWindow
    {
        // ---------------- Voice ----------------

        private async void Voice_Click(object s, RoutedEventArgs e) { var v = await Timed("voice", () => _reader.GetVoiceAsync(true)); VoiceText.Text = "voice: " + v; SpeakingList.ItemsSource = v?.Speaking; }
        private async void JoinVoice_Click(object s, RoutedEventArgs e)
        {
            var ch = ChannelsList.SelectedItem as ChannelInfo;
            if (ch == null || !ch.IsVoice) { Status("select a voice channel in Data tab"); return; }
            await _actions.JoinVoiceChannelAsync(G(), ch); await _host.RenderedAsync(); Voice_Click(s, e);
        }
        private async void DmCall_Click(object s, RoutedEventArgs e) { await _actions.StartDmCallAsync(G()); await _host.RenderedAsync(); Voice_Click(s, e); }
        private async void Leave_Click(object s, RoutedEventArgs e) { await _actions.LeaveVoiceAsync(G()); await _host.RenderedAsync(); Voice_Click(s, e); }
        private int? _inVol, _outVol;
        private async void Devices_Click(object s, RoutedEventArgs e)
        {
            var all = new List<DeviceInfo>();
            foreach (var k in new[] { DeviceKind.Input, DeviceKind.Output, DeviceKind.Camera }) all.AddRange(await Timed("devices " + k, () => _actions.DevicesAsync(G(), k)));
            DevicesList.ItemsSource = all.Select(d => d.Kind + ": " + d).ToList(); DevicesList.Tag = all;
        }
        private async void UseDevice_Click(object s, RoutedEventArgs e)
        {
            var all = DevicesList.Tag as List<DeviceInfo>; var i = DevicesList.SelectedIndex; if (all == null || i < 0) return;
            var list = await Timed("use device", () => _actions.DevicesAsync(G(), all[i].Kind, all[i].Name));
            Status(list.Any(d => d.Selected && d.Name == all[i].Name) ? "now using " + all[i].Name : "device not set");
        }
        private async void Volumes_Click(object s, RoutedEventArgs e) { _inVol = await _actions.VolumeAsync(G(), false, null); _outVol = await _actions.VolumeAsync(G(), true, null); ShowVolumes(); }
        private async Task StepVolume(bool output, int delta) { var cur = (output ? _outVol : _inVol) ?? await _actions.VolumeAsync(G(), output, null) ?? 100; var v = await _actions.VolumeAsync(G(), output, cur + delta); if (output) _outVol = v; else _inVol = v; ShowVolumes(); }
        private void ShowVolumes() => VolumeText.Text = $"in={_inVol?.ToString() ?? "?"}%  out={_outVol?.ToString() ?? "?"}%";
        private async void OutUp_Click(object s, RoutedEventArgs e) => await StepVolume(true, 10);
        private async void OutDown_Click(object s, RoutedEventArgs e) => await StepVolume(true, -10);
        private async void InUp_Click(object s, RoutedEventArgs e) => await StepVolume(false, 10);
        private async void InDown_Click(object s, RoutedEventArgs e) => await StepVolume(false, -10);

        private async void Mute_Click(object s, RoutedEventArgs e) { await _actions.ToggleMuteAsync(G()); await _host.RenderedAsync(); Voice_Click(s, e); }
        private async void Deafen_Click(object s, RoutedEventArgs e) { await _actions.ToggleDeafenAsync(G()); await _host.RenderedAsync(); Voice_Click(s, e); }
        private async void Share_Click(object s, RoutedEventArgs e) { await Vm().RunAsync("voice.share"); Log("share sources: " + string.Join(" | ", Vm().ShareSources.Select(x => x.Id))); }   // pick with the harness: dsl voice.share:<id>
        private async void ShareAudio_Changed(object s, RoutedEventArgs e) { if (!_shareAudioSync && _host != null) await Vm().RunAsync("voice.shareaudio:" + (ShareAudioBox.IsChecked == true ? "on" : "off")); }
        private void ShareAudioSaved(bool on) { _shareAudio = on; _shareAudioSync = true; ShareAudioBox.IsChecked = on; _shareAudioSync = false; }
        private async void StopShare_Click(object s, RoutedEventArgs e) { await _actions.StopSharingAsync(G()); await _host.RenderedAsync(); Voice_Click(s, e); }
    }
}
