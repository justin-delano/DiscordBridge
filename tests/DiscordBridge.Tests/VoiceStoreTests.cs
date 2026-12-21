using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>Discord's stored voice settings: the Local Storage reader (snappy, leveldb log) and the levels/devices the VM takes from it.</summary>
    public class VoiceStoreTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "ls-" + Guid.NewGuid().ToString("N"));
        public VoiceStoreTests() { Directory.CreateDirectory(_dir); }
        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        [Fact]
        public void Snappy_expands_literals_and_overlapping_copies()
        {
            // length 9, literal "abc", copy (1-byte offset) of 6 from 3 back
            var b = new byte[] { 9, (3 - 1) << 2, (byte)'a', (byte)'b', (byte)'c', ((6 - 4) << 2) | 1, 3 };
            Assert.Equal("abcabcabc", Encoding.ASCII.GetString(LocalStorage.Snappy(b)));
        }

        private const string Key = "MediaEngineStore", Origin = "https://discord.com";
        private static byte[] K() => Encoding.GetEncoding(28591).GetBytes("_" + Origin + "\0\u0001" + Key);
        private static byte[] V(string json) => new byte[] { 1 }.Concat(Encoding.GetEncoding(28591).GetBytes(json)).ToArray();
        private static void Varint(List<byte> o, int v) { while (v >= 0x80) { o.Add((byte)(v | 0x80)); v >>= 7; } o.Add((byte)v); }
        /// <summary>One leveldb log record (type full) holding one write batch; the CRC is not checked by the reader.</summary>
        private static byte[] Record(ulong seq, byte[] value)
        {
            var batch = new List<byte>(BitConverter.GetBytes(seq)); batch.AddRange(BitConverter.GetBytes(1));
            batch.Add((byte)(value == null ? 0 : 1)); Varint(batch, K().Length); batch.AddRange(K());
            if (value != null) { Varint(batch, value.Length); batch.AddRange(value); }
            var rec = new List<byte> { 0, 0, 0, 0, (byte)batch.Count, (byte)(batch.Count >> 8), 1 }; rec.AddRange(batch); return rec.ToArray();
        }

        [Fact]
        public void The_newest_write_wins_and_a_deletion_hides_it()
        {
            var log = Path.Combine(_dir, "000003.log");
            File.WriteAllBytes(log, Record(5, V("{\"v\":1}")).Concat(Record(6, V("{\"v\":2}"))).ToArray());
            Assert.Equal("{\"v\":2}", LocalStorage.Read(_dir, Origin, Key));
            Assert.Null(LocalStorage.Read(_dir, "https://example.com", Key));
            File.WriteAllBytes(log, File.ReadAllBytes(log).Concat(Record(7, null)).ToArray());
            Assert.Null(LocalStorage.Read(_dir, Origin, Key));
        }

        [Fact]
        public void Stored_amplitudes_become_slider_levels_0_to_100()
        {
            const string json = "{\"default\":{\"inputVolume\":100,\"outputVolume\":199.52623149688796,\"inputDeviceId\":\"{0.0.1.00000000}.{x}\",\"outputDeviceId\":\"default\",\"videoDeviceId\":\"default\"},\"stream\":{\"outputVolume\":5}}";
            var app = VoiceSettings.Parse(json, desktop: true);
            Assert.Equal(100, app.InputVolume); Assert.Equal(100, app.OutputVolume);   // the app's output slider at its 200 (+6 dB) = 100
            Assert.Equal("{0.0.1.00000000}.{x}", app.InputDeviceId); Assert.Equal("default", app.OutputDeviceId);
            Assert.Equal(50, VoiceSettings.Parse("{\"default\":{\"outputVolume\":100}}", desktop: true).OutputVolume);   // 0 dB = the app's 100 of 200
            Assert.Equal(100, VoiceSettings.Parse("{\"default\":{\"outputVolume\":100}}", desktop: false).OutputVolume);
            Assert.Equal(0, VoiceSettings.Parse("{\"default\":{\"inputVolume\":0}}", desktop: false).InputVolume);
            Assert.Null(VoiceSettings.Parse("{\"default\":{}}", desktop: true).OutputVolume);
        }

        [Fact]
        public void Per_user_mutes_and_volumes_are_read_by_user_id()
        {   // Discord Desktop's own store held localVolumes like these (199.526 = its user slider at 200)
            const string json = "{\"default\":{\"localMutes\":{\"1\":true,\"2\":false},\"localVolumes\":{\"1\":199.52622985839844,\"3\":100,\"4\":\"x\"}}}";
            var s = VoiceSettings.Parse(json, desktop: true);
            Assert.Equal(new[] { "1" }, s.LocalMutes);
            Assert.Equal(100, s.VolumeOf("1")); Assert.Equal(50, s.VolumeOf("3"));   // 0–200 halved
            Assert.Equal(50, s.VolumeOf("4")); Assert.Equal(50, s.VolumeOf("unknown")); Assert.Equal(50, s.VolumeOf(null));   // Discord's default
            Assert.Empty(VoiceSettings.Parse("{\"default\":{}}", desktop: false).LocalMutes);
            // what Discord Desktop stored for slider positions read back from its own menu (shown = half)
            Assert.Equal(8, VoiceSettings.Parse("{\"default\":{\"localVolumes\":{\"1\":0.590929865837097}}}", true).VolumeOf("1"));
            Assert.Equal(33, VoiceSettings.Parse("{\"default\":{\"localVolumes\":{\"1\":31.2408618927002}}}", true).VolumeOf("1"));
            Assert.Equal(40, VoiceSettings.Parse("{\"default\":{\"localVolumes\":{\"1\":51.683967590332}}}", true).VolumeOf("1"));
            Assert.Equal(75, VoiceSettings.Parse("{\"default\":{\"localVolumes\":{\"1\":141.25375366210938}}}", true).VolumeOf("1"));   // +3 dB
            // the web's user slider runs 0–100: 50 stored 14.36, an absent entry = its 100
            var web = VoiceSettings.Parse("{\"default\":{\"localVolumes\":{\"1\":14.358729362487793}}}", false);
            Assert.Equal(50, web.VolumeOf("1")); Assert.Equal(100, web.VolumeOf("2"));
        }

        [Fact]
        public async System.Threading.Tasks.Task The_vm_follows_a_level_and_device_changed_in_Discord()
        {
            var web = new FakeBackend { Name = "web" };
            web.Devices = new List<DeviceInfo> { new DeviceInfo { Name = "Mic A", Id = "a", Selected = true }, new DeviceInfo { Name = "Mic B", Id = "b" } };
            var vm = new BridgeViewModel(web, null, null, null) { Mode = BridgeViewModel.BackendMode.Web };
            await vm.RunAsync("audio.devices");
            vm.ApplyVoiceSettings(new VoiceSettings { InputDeviceId = "b", OutputDeviceId = "unknown", InputVolume = 40 });
            Assert.Equal(40, vm.InputVolume);
            Assert.True(vm.InputDevices.Single(d => d.Id == "b").Selected); Assert.False(vm.InputDevices.Single(d => d.Id == "a").Selected);
            Assert.True(vm.OutputDevices.Single(d => d.Id == "a").Selected);         // an id the list lacks changes nothing
        }
    }
}
