using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Timberborn.Automation;
using Timberborn.AutomationBuildings;
using Timberborn.BaseComponentSystem;
using Timberborn.EntitySystem;
using Timberborn.Persistence;
using Timberborn.SingletonSystem;
using Timberborn.WorldPersistence;
using UnityEngine;

namespace TimberbornAutomationOrganizer
{
    public enum HealthLevel { Warning = 0, Tip = 1, Info = 2 }

    // Plain facts about one automation, or one building that lost its input. Game-free (see AutomationHealthModel).
    public sealed class HealthInput
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public bool Finished { get; set; } = true;
        public bool IsError { get; set; }
        public bool IsLoop { get; set; }
        public int Usages { get; set; }
        public int MissingInputs { get; set; }
        // State changes in the last game hour (SignalHistory); 0 while the history is off.
        public int Flips { get; set; }
        // Name of the transmitter that was deleted while feeding this one; null when none.
        public string LostFrom { get; set; }
        public object Entity { get; set; }
    }

    public sealed class HealthIssue
    {
        public HealthLevel Level { get; set; }
        public string Kind { get; set; }
        public int Id { get; set; }
        public string Name { get; set; }
        public string Detail { get; set; }
        public object Entity { get; set; }
    }

    public static class AutomationHealthModel
    {
        private static readonly string[] KindOrder = { "Lost", "Missing", "Loop", "Error", "Noisy", "Unused" };

        // Unfinished automations are skipped. Worst first: level, kind, then name.
        // Noisy: more than noisyFlips changes in the last game hour (passed in, so this model stays game-free).
        public static List<HealthIssue> Find(IEnumerable<HealthInput> inputs, int noisyFlips = 6)
        {
            var issues = new List<HealthIssue>();
            foreach (var input in inputs)
            {
                if (!input.Finished) continue;
                if (input.LostFrom != null) issues.Add(Issue(HealthLevel.Warning, "Lost", input, input.LostFrom));
                if (input.MissingInputs > 0) issues.Add(Issue(HealthLevel.Warning, "Missing", input, input.MissingInputs.ToString()));
                if (input.IsLoop) issues.Add(Issue(HealthLevel.Warning, "Loop", input, null));
                if (input.IsError) issues.Add(Issue(HealthLevel.Warning, "Error", input, null));
                if (input.Flips > noisyFlips) issues.Add(Issue(HealthLevel.Tip, "Noisy", input, input.Flips.ToString()));
                if (input.Usages == 0) issues.Add(Issue(HealthLevel.Info, "Unused", input, null));
            }
            return issues
                .OrderBy(i => i.Level)
                .ThenBy(i => Array.IndexOf(KindOrder, i.Kind))
                .ThenBy(i => i.Name, AutomationModel.Natural)
                .ToList();
        }

        // Redraw key for the tab: what is listed, not how it is worded. A Noisy count changes every second,
        // so its Detail is left out: its row keeps the count from the last redraw.
        public static string Signature(List<HealthIssue> issues) =>
            string.Join(";", issues.Select(i => i.Kind + ":" + i.Id + ":" + i.Name + ":" + (i.Kind == "Noisy" ? string.Empty : i.Detail)));

        private static HealthIssue Issue(HealthLevel level, string kind, HealthInput input, string detail) => new HealthIssue
        {
            Level = level,
            Kind = kind,
            Id = input.Id,
            Name = input.Name,
            Detail = detail,
            Entity = input.Entity,
        };
    }

    // Receiver -> name of the transmitter deleted from its input. Marked by the DeleteEntity prefix
    // below while Enabled (set when a save loads with the feature on). Main thread only.
    internal static class LostInputs
    {
        internal static bool Enabled;
        private static readonly Dictionary<BaseComponent, string> Marks = new Dictionary<BaseComponent, string>();

        internal static void Mark(BaseComponent receiver, string from)
        {
            Marks[receiver] = from;
            LostInputStatus.Show(receiver, true);
        }

        internal static void Clear(BaseComponent receiver)
        {
            if (Marks.Remove(receiver)) LostInputStatus.Show(receiver, false);
        }

        internal static bool TryGet(BaseComponent receiver, out string from) => Marks.TryGetValue(receiver, out from);

        internal static void Reset()
        {
            Marks.Clear();
            Enabled = false;
        }

        internal static List<KeyValuePair<BaseComponent, string>> Snapshot() => Marks.ToList();
    }

    // The game deletes an automator: before it disconnects the outputs, remember which receivers lose
    // this input and the name of the automation that is going away.
    [HarmonyPatch(typeof(Automator), nameof(Automator.DeleteEntity))]
    public static class LostInputsPatch
    {
        private static bool _warned;

        public static void Prefix(Automator __instance)
        {
            if (SignalHistory.Enabled) SignalHistory.Drop(__instance);
            if (!LostInputs.Enabled) return;
            try
            {
                string from = string.IsNullOrEmpty(__instance.AutomatorName) ? AutomationIndex.LabelOf(__instance) : __instance.AutomatorName;
                foreach (var output in __instance.OutputConnections)
                {
                    var receiver = output?.Receiver;
                    if (AutomationIndex.Alive(receiver) && receiver != __instance) LostInputs.Mark(receiver, from);
                }
            }
            catch (Exception e)
            {
                if (_warned) return;
                _warned = true;
                Debug.LogWarning(AutomationOrganizerTab.LogPrefix + "Lost-input check failed; no lost-input warnings for this deletion. " + e);
            }
        }
    }

    // Keeps the lost-input marks in the save (its own key; a save without it loads as before).
    // Load reads them, PostLoad (entities exist by then) puts them back on the receivers.
    public sealed class AutomationHealthStore : ILoadableSingleton, IPostLoadableSingleton, ISaveableSingleton, IUnloadableSingleton
    {
        // Built from parts: Build-Package.ps1 treats a quoted SettlementStats.Name literal as a localization key.
        private static readonly SingletonKey Key = new SingletonKey("SettlementStats" + ".AutomationHealth");
        private static readonly ListKey<string> EntityIds = new ListKey<string>("EntityIds");
        private static readonly ListKey<string> ComponentTypes = new ListKey<string>("ComponentTypes");
        private static readonly ListKey<string> Froms = new ListKey<string>("LostFrom");
        private readonly ISingletonLoader _loader;
        private readonly EntityRegistry _entities;
        private List<string> _ids;
        private List<string> _types;
        private List<string> _froms;

        public AutomationHealthStore(ISingletonLoader loader, EntityRegistry entities)
        {
            _loader = loader;
            _entities = entities;
        }

        public void Load()
        {
            LostInputs.Enabled = true;
            _ids = _types = _froms = null;
            if (!_loader.TryGetSingleton(Key, out var saved)) return;
            if (saved.Has(EntityIds) && saved.Has(ComponentTypes) && saved.Has(Froms))
            {
                _ids = saved.Get(EntityIds);
                _types = saved.Get(ComponentTypes);
                _froms = saved.Get(Froms);
            }
        }

        public void PostLoad()
        {
            if (_ids == null) return;
            for (int i = 0; i < _ids.Count && i < _types.Count && i < _froms.Count; i++)
            {
                try
                {
                    var entity = _entities.GetEntity(Guid.Parse(_ids[i]));
                    if (entity == null) continue;
                    foreach (var component in entity.AllComponents)
                    {
                        if (component is BaseComponent part && part.GetType().FullName == _types[i])
                        {
                            LostInputs.Mark(part, _froms[i]);
                            break;
                        }
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning(AutomationOrganizerTab.LogPrefix + "Could not restore a lost input. " + e);
                }
            }
            _ids = _types = _froms = null;
        }

        public void Save(ISingletonSaver singletonSaver)
        {
            var ids = new List<string>();
            var types = new List<string>();
            var froms = new List<string>();
            foreach (var pair in LostInputs.Snapshot())
            {
                if (!AutomationIndex.Alive(pair.Key)) continue;
                var entity = pair.Key.GetComponent<EntityComponent>();
                if (entity == null) continue;
                ids.Add(entity.EntityId.ToString("N"));
                types.Add(pair.Key.GetType().FullName);
                froms.Add(pair.Value);
            }
            // No marks, no entry: most saves stay free of anything from this mod.
            if (ids.Count == 0) return;
            var saved = singletonSaver.GetSingleton(Key);
            saved.Set(EntityIds, ids);
            saved.Set(ComponentTypes, types);
            saved.Set(Froms, froms);
        }

        public void Unload()
        {
            _ids = _types = _froms = null;
            LostInputs.Reset();
        }
    }
}
