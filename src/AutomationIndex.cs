using System;
using System.Collections.Generic;
using System.Linq;
using Bindito.Core;
using Timberborn.Automation;
using Timberborn.AutomationBuildings;
using Timberborn.BaseComponentSystem;
using Timberborn.BatchControl;
using Timberborn.CoreUI;
using Timberborn.BlockSystem;
using Timberborn.BlueprintSystem;
using Timberborn.EntitySystem;
using Timberborn.GameDistricts;
using Timberborn.Goods;
using Timberborn.ToolSystem;
using UnityEngine;

namespace TimberbornAutomationOrganizer
{
    // Reads the game's automations into plain samples. Shared by the Automations tab and the
    // building panel parts. Main thread only. Its dependencies are plain services (no UI panels),
    // so it cannot close a constructor cycle with the windows that use it.
    public sealed class AutomationIndex
    {
        private readonly AutomatorRegistry _automators;
        private readonly IGoodService _goods;
        private readonly ISpecService _specs;
        private readonly IContainer _container;
        private Dictionary<string, string> _goodGroupNames;
        private Dictionary<Automator, AutomationLine> _lines;
        private float _linesAt;

        public AutomationIndex(AutomatorRegistry automators, IGoodService goods, ISpecService specs, IContainer container)
        {
            _automators = automators;
            _goods = goods;
            _specs = specs;
            _container = container;
        }

        // A placement tool started while the batch window is open is cancelled with it, so close the
        // window first. Resolved on use: injecting the window would close a constructor cycle.
        // Only when it is open: closing it again pops an empty panel stack (InvalidOperationException).
        internal void CloseBatchBox()
        {
            if (_container.GetInstance<IBatchControlBox>() is IPanelController box && _container.GetInstance<PanelStack>().IsPanelOnTop(box))
                box.OnUICancelled();
        }

        // Re-checks every step against the live game before changing it: a dialog may have stayed
        // open while buildings were demolished or rewired.
        internal void ApplyMove(MovePlan plan, Automator dest, out int moved, out int skipped)
        {
            moved = 0;
            skipped = 0;
            foreach (var step in plan.Steps)
            {
                try
                {
                    var connection = step.Link.Key as AutomatorConnection;
                    var source = step.From.Entity as Automator;
                    if (connection == null || !Alive(dest) || !Alive(connection.Receiver) || connection.Transmitter != source) { skipped++; continue; }
                    var automatable = step.Link.ReceiverAutomation == null ? connection.Receiver.GetComponent<Automatable>() : null;
                    if (automatable != null && automatable.Input == source) automatable.SetInput(dest); // as the building's own panel does
                    else connection.Connect(dest); // logic input, as Automation Tools' "move connections" does
                    moved++;
                }
                catch (Exception e)
                {
                    skipped++;
                    Debug.LogError(AutomationOrganizerTab.LogPrefix + "Could not move " + step.Link.Building + " from " + step.From.Name + ". " + e);
                }
            }
            Debug.Log(AutomationOrganizerTab.LogPrefix + "Moved " + moved + " connection(s) to " + plan.Destination.Name + "; skipped " + skipped + ".");
            _lines = null;
        }

        // The line of one automation (category, tags); rebuilt at most once a second.
        internal AutomationLine LineOf(Automator automator)
        {
            if (automator == null) return null;
            if (_lines == null || Time.unscaledTime - _linesAt > 1f)
            {
                var samples = new List<AutomationSample>();
                Collect(samples, new Dictionary<int, Automator>());
                _lines = AutomationModel.Build(samples, AutomationSort.Name, false)
                    .SelectMany(g => g.Automations).ToDictionary(l => (Automator)l.Sample.Entity);
                _linesAt = Time.unscaledTime;
            }
            return _lines.TryGetValue(automator, out var line) ? line : null;
        }

        private string GoodGroupName(string goodId)
        {
            if (string.IsNullOrEmpty(goodId)) return null;
            var good = _goods.GetGoodOrNull(goodId);
            if (good == null || string.IsNullOrEmpty(good.GoodGroupId)) return null;
            if (_goodGroupNames == null)
            {
                _goodGroupNames = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var spec in _specs.GetSpecs<GoodGroupSpec>())
                {
                    if (spec?.Id != null && !_goodGroupNames.ContainsKey(spec.Id))
                        _goodGroupNames.Add(spec.Id, string.IsNullOrEmpty(spec.DisplayName?.Value) ? spec.Id : spec.DisplayName.Value);
                }
            }
            return _goodGroupNames.TryGetValue(good.GoodGroupId, out var name) ? name : good.GoodGroupId;
        }

        internal static string KindOf(BaseComponent component)
        {
            foreach (var c in component.AllComponents)
            {
                var kind = c?.GetType().Name;
                if (AutomationModel.CategoryForKind(kind, "x") != AutomationModel.Other) return kind;
            }
            return null;
        }

        internal static string LabelOf(BaseComponent component)
        {
            var label = component.GetComponent<LabeledEntity>();
            return label != null && !string.IsNullOrEmpty(label.DisplayName) ? label.DisplayName : component.Name;
        }

        internal static bool Alive(BaseComponent component)
        {
            try { return component != null && component.GameObject != null; }
            catch (Exception) { return false; }
        }

        internal static string NameOf(Automator automator) =>
            string.IsNullOrEmpty(automator.AutomatorName) ? LabelOf(automator) : automator.AutomatorName;

        // The input of a receiver with a lost mark is back: a building has its input again, or a Relay or
        // Memory has no empty input left. Other automators keep the mark until it is dismissed or they go.
        internal static bool InputBack(Automator automator)
        {
            var automatable = automator.GetComponent<Automatable>();
            if (automatable != null) return automatable.Input != null;
            bool gate = automator.GetComponent<Relay>() != null || automator.GetComponent<Memory>() != null;
            return gate && MissingInputs(automator) == 0;
        }

        // Logic inputs left empty: Relay slots (none at all counts as one) and Memory inputs A and B.
        private static int MissingInputs(Automator automator)
        {
            int missing = 0;
            var relay = automator.GetComponent<Relay>();
            if (relay != null)
            {
                if (relay.Inputs.Count == 0) missing++;
                foreach (var r in relay.Inputs)
                {
                    if (r.Transmitter == null) missing++;
                }
            }
            var memory = automator.GetComponent<Memory>();
            if (memory != null)
            {
                if (memory.InputA == null) missing++;
                if (memory.UsesInputB && memory.InputB == null) missing++;
            }
            return missing;
        }

        // Health rows for the tab (AutomationHealthModel): every alive automator, then each building that
        // lost its input. First drops the lost marks that no longer apply (receiver gone, input back).
        internal void CollectHealth(List<HealthInput> into)
        {
            foreach (var pair in LostInputs.Snapshot())
            {
                var receiver = pair.Key;
                if (!Alive(receiver) || (receiver is Automator automator && InputBack(automator))) LostInputs.Clear(receiver);
            }
            var seen = new HashSet<Automator>();
            int id = 0;
            var now = SignalHistory.Enabled ? SignalHistory.Clock() : default;
            foreach (var automator in _automators.Transmitters)
            {
                if (!Alive(automator) || !seen.Add(automator)) continue;
                var block = automator.GetComponent<BlockObject>();
                LostInputs.TryGet(automator, out var lost);
                into.Add(new HealthInput
                {
                    Id = ++id,
                    Name = NameOf(automator),
                    Finished = block == null || block.IsFinished,
                    IsError = automator.State == AutomatorState.Error,
                    IsLoop = automator.IsCyclicOrBlocked,
                    Usages = automator.Usages,
                    MissingInputs = MissingInputs(automator),
                    Flips = SignalHistory.Enabled ? SignalHistory.FlipsSince(automator, now.day, now.hour, SignalHistory.HoursPerDay) : 0,
                    LostFrom = lost,
                    Entity = automator,
                });
            }
            foreach (var pair in LostInputs.Snapshot())
            {
                if (pair.Key is Automator a && seen.Contains(a)) continue;
                // A building is never "unused": Usages 1 keeps it out of that check.
                into.Add(new HealthInput { Id = 0, Name = LabelOf(pair.Key), Usages = 1, LostFrom = pair.Value, Entity = pair.Key });
            }
        }

        // Main thread only. Fills plain samples; ids are positions in AutomatorRegistry.Transmitters.
        internal void Collect(List<AutomationSample> samples, Dictionary<int, Automator> byId)
        {
            var ids = new Dictionary<Automator, int>();
            foreach (var automator in _automators.Transmitters)
            {
                if (!Alive(automator) || ids.ContainsKey(automator)) continue;
                ids.Add(automator, ids.Count + 1);
            }
            foreach (var pair in ids)
            {
                var automator = pair.Key;
                byId[pair.Value] = automator;
                var kind = KindOf(automator);
                var counter = kind == "ResourceCounter" ? automator.GetComponent<ResourceCounter>() : null;
                var block = automator.GetComponent<BlockObject>();
                var sample = new AutomationSample
                {
                    Id = pair.Value,
                    Name = string.IsNullOrEmpty(automator.AutomatorName) ? LabelOf(automator) : automator.AutomatorName,
                    Type = LabelOf(automator),
                    BaseCategory = AutomationModel.CategoryForKind(kind, GoodGroupName(counter?.GoodId)),
                    Finished = block == null || block.IsFinished,
                    Entity = automator,
                };
                foreach (var input in automator.InputConnections)
                {
                    if (input?.Transmitter != null && ids.TryGetValue(input.Transmitter, out var inputId)) sample.Inputs.Add(inputId);
                }
                foreach (var output in automator.OutputConnections)
                {
                    var receiver = output?.Receiver;
                    if (!Alive(receiver)) continue;
                    var district = receiver.GetComponent<DistrictBuilding>();
                    sample.Links.Add(new LinkSample
                    {
                        Building = LabelOf(receiver),
                        District = district?.District?.DistrictName,
                        ReceiverAutomation = ids.TryGetValue(receiver, out var r) ? r : (int?)null,
                        Name = ids.ContainsKey(receiver) ? receiver.AutomatorName : null,
                        Key = output,
                        Entity = receiver,
                    });
                }
                samples.Add(sample);
            }
        }

        // Same test as the game's (internal) DuplicationValidator.CanDuplicateObject: no
        // DuplicationBlocker component, then the first IToolFinder that knows the building's tool.
        internal bool TryFindPlacementTool(BaseComponent entity, out Action activate)
        {
            activate = null;
            foreach (var c in entity.AllComponents)
                if (c?.GetType().Name == "DuplicationBlocker") return false;
            foreach (var finder in _container.GetInstances<IToolFinder>())
                if (finder.TryFindTool(entity, out activate) && activate != null) return true;
            return false;
        }
    }
}
