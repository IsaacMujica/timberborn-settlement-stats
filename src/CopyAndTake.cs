using System;
using System.Collections.Generic;
using System.Linq;
using Timberborn.Automation;
using Timberborn.BaseComponentSystem;
using Timberborn.CoreUI;
using Timberborn.EntitySystem;
using Timberborn.SingletonSystem;
using Timberborn.ToolSystem;
using UnityEngine;

namespace TimberbornAutomationOrganizer
{
    // "Copy + take": starts the game's duplicate placement for one automation and, when
    // the player places the copy, offers to move the ticked buildings onto it. Only copies started
    // here are watched; other duplication in the game is left alone. Nothing changes until the
    // player confirms the dialog. Main thread only.
    public sealed class CopyAndTake : ILoadableSingleton, IUpdatableSingleton
    {
        // A copy the player never places stops being watched after this long.
        private const float PendingSeconds = 600f;
        private readonly AutomationIndex _index;
        private readonly EventBus _eventBus;
        private readonly DialogBoxShower _dialogs;
        private Pending _pending;
        private bool _starting;
        private Automator _placed;

        private sealed class Pending
        {
            public Automator Source;
            public string Kind;
            public string Label;
            public List<object> Keys;
            public float StartedAt;
        }

        public CopyAndTake(AutomationIndex index, EventBus eventBus, DialogBoxShower dialogs)
        {
            _index = index;
            _eventBus = eventBus;
            _dialogs = dialogs;
        }

        // Shown in the tab's status line.
        internal string LastResult { get; private set; }
        internal event Action Changed;

        public void Load() => _eventBus.Register(this);

        internal bool Start(Automator source, ICollection<object> keys, out string error)
        {
            error = null;
            if (!AutomationIndex.Alive(source) || keys == null || keys.Count == 0) { error = TimberbornSettlementStats.UiParts.T("SettlementStats.UiCopyTickFirst"); return false; }
            if (!_index.TryFindPlacementTool(source, out var activate)) { error = TimberbornSettlementStats.UiParts.T("SettlementStats.UiCopyNoTool"); return false; }
            _index.CloseBatchBox();
            _pending = null;
            _starting = true;
            try
            {
                // Entering the placement tool exits the previous tool; that exit is not a cancel.
                activate();
            }
            finally
            {
                _starting = false;
            }
            _pending = new Pending
            {
                Source = source,
                Kind = AutomationIndex.KindOf(source),
                Label = AutomationIndex.LabelOf(source),
                Keys = keys.ToList(),
                StartedAt = Time.unscaledTime,
            };
            Debug.Log(AutomationOrganizerTab.LogPrefix + "Copy + take: placing a copy of " + source.AutomatorName + " for " + keys.Count + " building(s).");
            return true;
        }

        [OnEvent]
        public void OnToolExited(ToolExitedEvent e)
        {
            if (_starting || _pending == null) return;
            // Escape or another tool before a copy was placed: forget it, change nothing.
            Debug.Log(AutomationOrganizerTab.LogPrefix + "Copy + take: placement ended without a copy; nothing moved.");
            _pending = null;
        }

        [OnEvent]
        public void OnEntityInitialized(EntityInitializedEvent e)
        {
            var p = _pending;
            if (p == null || e?.Entity == null) return;
            if (Time.unscaledTime - p.StartedAt > PendingSeconds) { _pending = null; return; }
            var automator = e.Entity.GetComponent<Automator>();
            if (automator == null || automator == p.Source || !AutomationIndex.Alive(p.Source)) return;
            if (AutomationIndex.KindOf(automator) != p.Kind || AutomationIndex.LabelOf(automator) != p.Label) return;
            // The first copy placed takes the buildings; later copies from the same tool are plain copies.
            _placed = automator;
        }

        // The offer waits for the next frame so the new automation is fully set up and registered.
        public void UpdateSingleton()
        {
            var placed = _placed;
            if (placed == null) return;
            _placed = null;
            var p = _pending;
            _pending = null;
            if (p == null) return;
            try
            {
                Offer(p, placed);
            }
            catch (Exception ex)
            {
                Report(TimberbornSettlementStats.UiParts.T("SettlementStats.UiCopyMoveFailed"));
                Debug.LogError(AutomationOrganizerTab.LogPrefix + "Copy + take failed after placing the copy. " + ex);
            }
        }

        private void Offer(Pending p, Automator copy)
        {
            var samples = new List<AutomationSample>();
            var byId = new Dictionary<int, Automator>();
            _index.Collect(samples, byId);
            int destId = byId.FirstOrDefault(pair => pair.Value == copy).Key;
            if (destId == 0)
            {
                Report(TimberbornSettlementStats.UiParts.T("SettlementStats.UiCopyNotListed"));
                Debug.LogWarning(AutomationOrganizerTab.LogPrefix + "Copy + take: the new copy is not in the automation registry; nothing moved.");
                return;
            }
            // Only links still on the source: the player may have rewired some meanwhile.
            var keys = new HashSet<object>(p.Keys);
            var sourceId = byId.FirstOrDefault(pair => pair.Value == p.Source).Key;
            var plan = AutomationModel.PlanMove(samples, keys, destId);
            plan.Steps.RemoveAll(s => s.From.Id != sourceId);
            if (plan.Steps.Count == 0)
            {
                Report(TimberbornSettlementStats.UiParts.T("SettlementStats.UiCopyNothingMoved", p.Source.AutomatorName));
                return;
            }
            _dialogs.Create()
                .SetMessage(TimberbornSettlementStats.UiParts.T("SettlementStats.UiCopyPlaced") + "\n" + AutomationModel.Describe(plan))
                .SetConfirmButton(() =>
                {
                    _index.ApplyMove(plan, copy, out int moved, out int skipped);
                    Report(skipped > 0
                        ? TimberbornSettlementStats.UiParts.T("SettlementStats.UiMovedToCopySkipped", moved, copy.AutomatorName, skipped)
                        : TimberbornSettlementStats.UiParts.T("SettlementStats.UiMovedToCopy", moved, copy.AutomatorName));
                }, TimberbornSettlementStats.UiParts.T("SettlementStats.UiMove"))
                .SetDefaultCancelButton()
                .Show();
        }

        private void Report(string text)
        {
            LastResult = text;
            Changed?.Invoke();
        }
    }
}
