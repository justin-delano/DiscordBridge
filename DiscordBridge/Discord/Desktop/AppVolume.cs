using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace DiscordBridge
{
    /// <summary>
    /// Per-application output volume through the Windows mixer (CoreAudio session API) — the same control as the system
    /// Volume Mixer. Nothing inside Discord is touched; it is how the desktop tier offers output volume without focus or input.
    /// Level 0..1 maps to the mixer's 0–100 %.
    /// </summary>
    public static class AppVolume
    {
        public static float? Get(string processName) => Apply(processName, null);
        public static bool Set(string processName, float level) => Apply(processName, Math.Max(0f, Math.Min(1f, level))) != null;
        /// <summary>Each mixer session of that process on the default output as "level%[ muted]" ("none": no session, it plays nothing yet).
        /// The mixer keeps a level across runs: one left at 0 silences the app whatever Discord's own slider says.</summary>
        public static string Describe(string processName)
        {
            var each = new System.Collections.Generic.List<string>();
            Apply(processName, null, each);
            return each.Count == 0 ? "none" : string.Join(", ", each);
        }

        private static float? Apply(string processName, float? set, System.Collections.Generic.List<string> each = null)
        {
            var pids = new System.Collections.Generic.HashSet<int>(Process.GetProcessesByName(processName).Select(p => p.Id));
            if (pids.Count == 0) return null;
            float? result = null;
            IMMDeviceEnumerator en = null; IMMDevice dev = null; object mgrObj = null; IAudioSessionEnumerator sessions = null;
            try
            {
                en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                en.GetDefaultAudioEndpoint(0 /*eRender*/, 1 /*eMultimedia*/, out dev);
                var iid = typeof(IAudioSessionManager2).GUID;
                dev.Activate(ref iid, 0x17 /*CLSCTX_ALL*/, IntPtr.Zero, out mgrObj);
                ((IAudioSessionManager2)mgrObj).GetSessionEnumerator(out sessions);
                int count; sessions.GetCount(out count);
                for (var i = 0; i < count; i++)
                {
                    IAudioSessionControl2 ctl = null;
                    try
                    {
                        sessions.GetSession(i, out ctl);
                        int pid; ctl.GetProcessId(out pid);
                        if (!pids.Contains(pid)) continue;
                        var vol = (ISimpleAudioVolume)ctl;
                        if (set != null) { var g = Guid.Empty; vol.SetMasterVolume(set.Value, ref g); }
                        float level; vol.GetMasterVolume(out level);
                        if (each != null) { bool muted; vol.GetMute(out muted); each.Add((int)Math.Round(level * 100) + "%" + (muted ? " muted" : "")); }
                        result = result == null ? level : Math.Max(result.Value, level);
                    }
                    finally { if (ctl != null) Marshal.ReleaseComObject(ctl); }
                }
            }
            catch (Exception) { return null; }
            finally
            {
                foreach (var o in new object[] { sessions, mgrObj, dev, en }) if (o != null) Marshal.ReleaseComObject(o);
            }
            return result;
        }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class MMDeviceEnumerator { }

        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        }

        [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        }

        [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionManager2
        {
            int GetAudioSessionControl(ref Guid sessionGuid, int streamFlags, out IntPtr sessionControl);
            int GetSimpleAudioVolume(ref Guid sessionGuid, int streamFlags, out IntPtr audioVolume);
            int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
        }

        [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionEnumerator
        {
            int GetCount(out int count);
            int GetSession(int index, out IAudioSessionControl2 session);
        }

        [Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl2
        {
            // IAudioSessionControl
            int GetState(out int state);
            int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid eventContext);
            int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
            int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid eventContext);
            int GetGroupingParam(out Guid groupingParam);
            int SetGroupingParam(ref Guid groupingParam, ref Guid eventContext);
            int RegisterAudioSessionNotification(IntPtr notification);
            int UnregisterAudioSessionNotification(IntPtr notification);
            // IAudioSessionControl2
            int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
            int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
            int GetProcessId(out int pid);
            int IsSystemSoundsSession();
            int SetDuckingPreference(bool optOut);
        }

        [Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISimpleAudioVolume
        {
            int SetMasterVolume(float level, ref Guid eventContext);
            int GetMasterVolume(out float level);
            int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);
            int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }
    }
}
