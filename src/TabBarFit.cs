using System;
using System.Reflection;
using Timberborn.BatchControl;
using Timberborn.SingletonSystem;
using UnityEngine;
using UnityEngine.UIElements;

namespace TimberbornSettlementStats
{
    // With every Settlement Stats tab on (and other mods' tabs), the Manage settlement tab row is wider
    // than the window and its last icon slides under the close button. When a tab is shown, this
    // narrows the tab buttons evenly so the whole row ends left of the close button. The game builds
    // the row ("TabButtons", internal) and the close button ("CancelButton"); we only change widths.
    public sealed class TabBarFit : ILoadableSingleton
    {
        private const float Gap = 4;
        private static readonly FieldInfo TabRoot = typeof(BatchControlTab).GetField("_root", BindingFlags.NonPublic | BindingFlags.Instance);
        private readonly EventBus _eventBus;
        private bool _failed;

        public TabBarFit(EventBus eventBus) { _eventBus = eventBus; }

        public void Load() => _eventBus.Register(this);

        [OnEvent]
        public void OnTabShown(BatchControlTabShownEvent shown)
        {
            if (_failed || TabRoot == null) return;
            var root = TabRoot.GetValue(shown.BatchControlTab) as VisualElement;
            // Right after a load the window's layout settles over several frames, so one measure on the
            // next frame can still see the old widths. Fit is a no-op once the row fits: retry for 2 s.
            root?.schedule.Execute(() => Fit(root)).Every(100).ForDuration(2000);
        }

        private void Fit(VisualElement anyInWindow)
        {
            try
            {
                VisualElement row = null, close = null;
                for (var e = anyInWindow; e != null && row == null; e = e.parent)
                {
                    row = e.Q("TabButtons");
                    if (row != null) close = e.Q("CancelButton");
                }
                if (row == null || close == null || row.childCount == 0) return;
                float limit = close.worldBound.xMin - Gap;
                var last = row[row.childCount - 1];
                float overflow = last.worldBound.xMax - limit;
                if (float.IsNaN(overflow) || overflow <= 0.5f) return;
                float each = overflow / row.childCount;
                foreach (var button in row.Children())
                {
                    float width = button.resolvedStyle.width - each;
                    if (float.IsNaN(width) || width < 12) continue;
                    button.style.width = width;
                    button.style.minWidth = 0;
                    button.style.flexShrink = 1;
                    var image = button.Q("BatchControlTabImage");
                    if (image != null && image.resolvedStyle.width > width) image.style.width = width;
                }
            }
            catch (Exception e)
            {
                _failed = true;
                Debug.LogWarning(KnowledgeStatsTab.LogPrefix + "Could not fit the tab row. " + e);
            }
        }
    }
}
