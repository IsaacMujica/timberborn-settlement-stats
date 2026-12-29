#if STATE_CHANGE_PROBE
using System;
using System.Collections.Generic;
using Stopwatch = System.Diagnostics.Stopwatch;
using System.Linq;
using HarmonyLib;
using Timberborn.Automation;
using Timberborn.SingletonSystem;

namespace TimberbornSettlementStats
{
    // Diagnostic only (build with STATE_CHANGE_PROBE). Counts Automator state changes per minute
    // and the cost of the probe itself. Logs one line per 60 s window; no gameplay effect.
    internal static class AutomationHealthProbe
    {
        private static long _calls;
        private static long _changes;
        private static long _deletes;
        private static long _lostReceivers;
        private static long _ticksInProbe;
        private static float _windowStart = -1;
        private static Dictionary<Automator, int> _perAutomator = new Dictionary<Automator, int>();

        internal static void Install()
        {
            try
            {
                var h = new Harmony(SettlementStatsModStarter.HarmonyId + ".statechangeprobe");
                var set = AccessTools.Method(typeof(Automator), "SetStateInternal");
                h.Patch(set, prefix: new HarmonyMethod(typeof(AutomationHealthProbe), nameof(SetPrefix)), postfix: new HarmonyMethod(typeof(AutomationHealthProbe), nameof(SetPostfix)));
                var del = AccessTools.Method(typeof(Automator), nameof(Automator.DeleteEntity));
                h.Patch(del, prefix: new HarmonyMethod(typeof(AutomationHealthProbe), nameof(DeletePrefix)));
                UnityEngine.Debug.Log(SettlementStatsModStarter.LogPrefix + "state-change probe installed.");
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogError(SettlementStatsModStarter.LogPrefix + "state-change probe: patch failed. " + e);
            }
        }

        private static void SetPrefix(Automator __instance, out AutomatorState __state)
        {
            __state = __instance.State;
        }

        private static void SetPostfix(Automator __instance, AutomatorState __state)
        {
            long t0 = Stopwatch.GetTimestamp();
            _calls++;
            if (__instance.State != __state)
            {
                _changes++;
                _perAutomator.TryGetValue(__instance, out var n);
                _perAutomator[__instance] = n + 1;
            }
            float now = UnityEngine.Time.unscaledTime;
            if (_windowStart < 0) _windowStart = now;
            else if (now - _windowStart >= 60f) Report(now);
            _ticksInProbe += Stopwatch.GetTimestamp() - t0;
        }

        private static void DeletePrefix(Automator __instance)
        {
            _deletes++;
            foreach (var c in __instance.OutputConnections)
            {
                if (c != null && c.Receiver != null) _lostReceivers++;
            }
        }

        private static void Report(float now)
        {
            float secs = now - _windowStart;
            var top = _perAutomator
                .OrderByDescending(kv => kv.Value)
                .Take(5)
                .Select(kv => AutomatorLabel(kv.Key) + ":" + kv.Value);
            UnityEngine.Debug.Log(SettlementStatsModStarter.LogPrefix
                + $"state-change probe: {secs:F0}s calls={_calls} changes={_changes} changes/s={(_changes / secs):F2} automators changed={_perAutomator.Count} deletes={_deletes} lostReceivers={_lostReceivers} probeMs={(_ticksInProbe * 1000.0 / Stopwatch.Frequency):F2} top="
                + string.Join(", ", top.ToArray()));
            _calls = 0;
            _changes = 0;
            _deletes = 0;
            _lostReceivers = 0;
            _ticksInProbe = 0;
            _perAutomator.Clear();
            _windowStart = now;
        }

        private static string AutomatorLabel(Automator a)
        {
            try
            {
                return string.IsNullOrEmpty(a.AutomatorName) ? a.Name : a.AutomatorName;
            }
            catch (Exception)
            {
                return "?";
            }
        }

        // Called on unload: flush the partial window and drop references to old-game automators.
        internal static void Clear()
        {
            if (_calls > 0 || _deletes > 0) Report(UnityEngine.Time.unscaledTime);
            _perAutomator.Clear();
            _windowStart = -1;
            _calls = 0;
            _changes = 0;
            _deletes = 0;
            _lostReceivers = 0;
            _ticksInProbe = 0;
        }
    }

    public sealed class AutomationHealthProbeReset : IUnloadableSingleton
    {
        public void Unload() => AutomationHealthProbe.Clear();
    }
}
#endif
