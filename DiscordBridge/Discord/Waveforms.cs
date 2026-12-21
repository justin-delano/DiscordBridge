using System;
using System.Collections.Generic;

namespace DiscordBridge
{
    /// <summary>Voice-message waveforms: Discord's format (base64, one byte 0–255 per sample, ≤ 256 samples) to bar heights.</summary>
    public static class Waveforms
    {
        /// <summary>The lowest bar (Discord draws silence as a dot, never nothing).</summary>
        internal const double Floor = 0.1;

        /// <summary>`count` heights 0–1: each bar the loudest sample of its share; flat at `Floor` when the waveform is unknown or unreadable.</summary>
        public static IList<double> Bars(string waveform, int count)
        {
            var bars = new double[count];
            var bytes = Decode(waveform);
            for (var i = 0; i < count; i++)
            {
                if (bytes == null || bytes.Length == 0) { bars[i] = Floor; continue; }
                var from = i * bytes.Length / count; var to = Math.Max(from + 1, (i + 1) * bytes.Length / count);
                var peak = 0;
                for (var j = from; j < to && j < bytes.Length; j++) peak = Math.Max(peak, bytes[j]);
                bars[i] = Math.Max(Floor, peak / 255.0);
            }
            return bars;
        }

        internal static byte[] Decode(string waveform)
        {
            if (string.IsNullOrEmpty(waveform)) return null;
            try { return Convert.FromBase64String(waveform); } catch (FormatException) { return null; }
        }

        /// <summary>Seconds from a shown "m:ss" / "h:mm:ss" (digits and colons only); null for anything else ("-:--" before Discord loaded the file).</summary>
        public static double? Seconds(string clock)
        {
            if (string.IsNullOrEmpty(clock)) return null;
            var parts = clock.Trim().Split(':');
            if (parts.Length < 2 || parts.Length > 3) return null;
            double s = 0;
            foreach (var p in parts) { int v; if (p.Length == 0 || !int.TryParse(p, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out v)) return null; s = s * 60 + v; }
            return s;
        }
    }
}
