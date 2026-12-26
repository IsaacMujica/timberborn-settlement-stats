using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace TimberbornSettlementStats
{
    // Better Statistics (required from 0.8.0.0) owns the filters of the game's own tabs while
    // its filter section is on. Ours stay as a backup: built as before, but hidden and inert while On.
    // FiltersOn turns true in its PostLoad and can change during play, so it is read on every tab open
    // and twice a second. Main thread only.
    internal static class FilterHandoff
    {
        private const float PollSeconds = 0.5f;
        // Bars built this game session; cleared on load and unload (a few per tab opened).
        private static readonly List<VisualElement> Bars = new List<VisualElement>();
        private static bool _on, _applied, _failed;
        private static float _next;

        internal static bool On => _on;

        // Tab open: read now without side effects; Update applies a change on the next frame.
        internal static void Read()
        {
            if (_failed || !BetterStatisticsLink.Installed) return;
            try
            {
                _on = BetterStatisticsLink.FiltersOn;
            }
            catch (Exception e)
            {
                _failed = true;
                _on = false;
                Debug.LogWarning(SettlementStatsModStarter.LogPrefix + "Better Statistics state unreadable; our filters stay on. " + e);
            }
        }

        internal static VisualElement Track(VisualElement bar)
        {
            if (bar == null) return null;
            Bars.Add(bar);
            Show(bar);
            return bar;
        }

        private static void Show(VisualElement bar) => bar.style.display = _on ? DisplayStyle.None : DisplayStyle.Flex;

        // Every frame from the services singleton: a time check, and a reflection read twice a second.
        // True on the frame the state changed; the caller then re-applies the open tabs.
        internal static bool Update()
        {
            if (Time.unscaledTime >= _next)
            {
                _next = Time.unscaledTime + PollSeconds;
                Read();
            }
            if (_on == _applied) return false;
            _applied = _on;
            foreach (var bar in Bars) Show(bar);
            Debug.Log(SettlementStatsModStarter.LogPrefix + (_on
                ? "Better Statistics filters are on; ours are hidden on the game's tabs."
                : "Better Statistics filters are off; ours are back."));
            return true;
        }

        internal static void Reset()
        {
            Bars.Clear();
            _on = false;
            _applied = false;
            _next = 0f;
        }
    }
}
