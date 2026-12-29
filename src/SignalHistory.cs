using System;
using System.Collections.Generic;
using HarmonyLib;
using Timberborn.Automation;
using Timberborn.SingletonSystem;
using Timberborn.TimeSystem;
using UnityEngine;

namespace TimberbornAutomationOrganizer
{
    // One recorded state change: game day, hours passed that day, and the state it changed to.
    internal struct SignalChange
    {
        internal int Day;
        internal float Hour;
        internal AutomatorState State;
    }

    // Fixed ring of the last SignalHistory.Size changes of one automator. Allocated once per automator.
    internal sealed class SignalRing
    {
        internal readonly int[] Days = new int[SignalHistory.Size];
        internal readonly float[] Hours = new float[SignalHistory.Size];
        internal readonly AutomatorState[] States = new AutomatorState[SignalHistory.Size];
        internal int Next;
        internal int Count;
    }

    // Last state changes of each automator, while Enabled (Mod Settings "Signal history"). Main thread only.
    // Rings are dropped when an automator is deleted and cleared on unload.
    internal static class SignalHistory
    {
        internal const int Size = 8;
        // More changes than this in the last game hour make a noisy-signal tip.
        internal const int NoisyFlips = 6;
        internal static bool Enabled;
        // Set by SignalHistoryService on load: game (day number, hours passed today).
        internal static Func<(int day, float hour)> Clock;
        internal static float HoursPerDay = 24f;
        private static readonly Dictionary<Automator, SignalRing> Rings = new Dictionary<Automator, SignalRing>();

        internal static void Record(Automator automator, AutomatorState state)
        {
            if (!Rings.TryGetValue(automator, out var ring)) Rings.Add(automator, ring = new SignalRing());
            var now = Clock();
            ring.Days[ring.Next] = now.day;
            ring.Hours[ring.Next] = now.hour;
            ring.States[ring.Next] = state;
            ring.Next = (ring.Next + 1) % Size;
            if (ring.Count < Size) ring.Count++;
        }

        // Changes within the last game hour (at most Size, the ring's length).
        internal static int FlipsSince(Automator automator, int day, float hour, float hoursPerDay)
        {
            if (!Rings.TryGetValue(automator, out var ring)) return 0;
            float now = day * hoursPerDay + hour;
            int flips = 0;
            for (int i = 0; i < ring.Count; i++)
            {
                int index = (ring.Next - 1 - i + Size) % Size;
                if (now - (ring.Days[index] * hoursPerDay + ring.Hours[index]) > 1f) break;
                flips++;
            }
            return flips;
        }

        // Newest first, at most max entries, into a list the caller reuses.
        internal static void Last(Automator automator, int max, List<SignalChange> into)
        {
            into.Clear();
            if (!Rings.TryGetValue(automator, out var ring)) return;
            for (int i = 0; i < ring.Count && i < max; i++)
            {
                int index = (ring.Next - 1 - i + Size) % Size;
                into.Add(new SignalChange { Day = ring.Days[index], Hour = ring.Hours[index], State = ring.States[index] });
            }
        }

        internal static void Drop(Automator automator) => Rings.Remove(automator);

        internal static void Reset()
        {
            Rings.Clear();
            Enabled = false;
            Clock = null;
            HoursPerDay = 24f;
        }
    }

    // Harmony hooks on Automator.SetStateInternal. No [HarmonyPatch]: SignalHistoryService patches it by hand,
    // only while the switch is on, so with the switch off the method is not patched at all.
    public static class SignalHistoryHook
    {
        private static bool _warned;

        public static void Prefix(Automator __instance, out AutomatorState __state)
        {
            try
            {
                __state = __instance.State;
            }
            catch (Exception e)
            {
                __state = default;
                Stop(e);
            }
        }

        public static void Postfix(Automator __instance, AutomatorState __state)
        {
            if (!SignalHistory.Enabled) return;
            try
            {
                if (__instance.State != __state) SignalHistory.Record(__instance, __instance.State);
            }
            catch (Exception e)
            {
                Stop(e);
            }
        }

        private static void Stop(Exception e)
        {
            SignalHistory.Enabled = false;
            if (_warned) return;
            _warned = true;
            Debug.LogWarning(AutomationOrganizerTab.LogPrefix + "Signal history stopped; no history until the next load. " + e);
        }
    }

    // Patches Automator.SetStateInternal while the save is loaded and the switch is on; unpatches on unload.
    public sealed class SignalHistoryService : ILoadableSingleton, IUnloadableSingleton
    {
        private readonly IDayNightCycle _dayNight;

        public SignalHistoryService(IDayNightCycle dayNight)
        {
            _dayNight = dayNight;
        }

        private static string HarmonyId => TimberbornSettlementStats.SettlementStatsModStarter.HarmonyId + ".signalhistory";

        public void Load()
        {
            try
            {
                var target = AccessTools.Method(typeof(Automator), "SetStateInternal")
                    ?? throw new MissingMethodException("Automator.SetStateInternal");
                new Harmony(HarmonyId).Patch(target,
                    prefix: new HarmonyMethod(typeof(SignalHistoryHook), nameof(SignalHistoryHook.Prefix)),
                    postfix: new HarmonyMethod(typeof(SignalHistoryHook), nameof(SignalHistoryHook.Postfix)));
            }
            catch (Exception e)
            {
                Debug.LogWarning(AutomationOrganizerTab.LogPrefix + "Signal history unavailable; no history or noisy-signal tip. " + e);
                return;
            }
            float perDay = _dayNight.DaytimeLengthInHours + _dayNight.NighttimeLengthInHours;
            SignalHistory.HoursPerDay = perDay > 0f ? perDay : 24f;
            SignalHistory.Clock = () => (_dayNight.DayNumber, _dayNight.HoursPassedToday);
            SignalHistory.Enabled = true;
            Debug.Log(AutomationOrganizerTab.LogPrefix + "Signal history on: Automator.SetStateInternal patched.");
        }

        public void Unload()
        {
            try
            {
                new Harmony(HarmonyId).UnpatchAll(HarmonyId);
            }
            catch (Exception e)
            {
                Debug.LogWarning(AutomationOrganizerTab.LogPrefix + "Could not remove the signal history patch. " + e);
            }
            SignalHistory.Reset();
        }
    }
}
