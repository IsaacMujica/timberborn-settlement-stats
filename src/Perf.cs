using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;

namespace TimberbornSettlementStats
{
    // Optional timing of our UI work (Mod Settings "Log performance"). Off by default: Start returns 0
    // and nothing is recorded. When on, each 10 s it logs count, p50, p95 and max per measured part
    // (milliseconds of main-thread time spent in our code), then starts a new window. Main thread only.
    public static class Perf
    {
        public static bool Enabled { get; set; }
        private const double WindowSeconds = 10;
        private static readonly Dictionary<string, List<double>> Samples = new Dictionary<string, List<double>>(StringComparer.Ordinal);
        private static long _windowStart;

        public static long Start() => Enabled ? Stopwatch.GetTimestamp() : 0;

        public static void Stop(string part, long started)
        {
            if (started == 0 || !Enabled) return;
            long now = Stopwatch.GetTimestamp();
            Add(part, (now - started) * 1000.0 / Stopwatch.Frequency);
            if (_windowStart == 0) _windowStart = now;
            if ((now - _windowStart) / (double)Stopwatch.Frequency >= WindowSeconds) Flush(now);
        }

        public static void Add(string part, double milliseconds)
        {
            if (!Samples.TryGetValue(part, out var list)) Samples.Add(part, list = new List<double>());
            list.Add(milliseconds);
        }

        // Nearest-rank percentile of an unsorted sample (sorts in place).
        public static double Percentile(List<double> values, double percentile)
        {
            if (values.Count == 0) return 0;
            values.Sort();
            int rank = (int)Math.Ceiling(percentile / 100.0 * values.Count);
            return values[Math.Min(values.Count, Math.Max(1, rank)) - 1];
        }

        public static string Summary()
        {
            var text = new StringBuilder("Perf (ms, main thread):");
            foreach (var pair in Samples)
            {
                var v = pair.Value;
                if (v.Count == 0) continue;
                text.Append(' ').Append(pair.Key).Append(" n=").Append(v.Count)
                    .Append(" p50=").Append(Percentile(v, 50).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture))
                    .Append(" p95=").Append(Percentile(v, 95).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture))
                    .Append(" max=").Append(v[v.Count - 1].ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)).Append(';');
            }
            return text.ToString();
        }

        private static void Flush(long now)
        {
            UnityEngine.Debug.Log(SettlementStatsModStarter.LogPrefix + Summary());
            foreach (var list in Samples.Values) list.Clear();
            _windowStart = now;
        }
    }
}
