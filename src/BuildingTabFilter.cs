using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using HarmonyLib;
using Timberborn.BatchControl;
using Timberborn.Buildings;
using Timberborn.EntitySystem;
using Timberborn.GameDistricts;
using Timberborn.StatusSystem;
using Timberborn.WorkSystem;
using Timberborn.Workshops;
using UnityEngine;
using UnityEngine.UIElements;

namespace TimberbornSettlementStats
{
    // Filter + sort bar for the stock building tabs of the Manage settlement window. It keeps the
    // game's rows and only hides/reorders them, keyed to each row's entity. Main thread only.
    internal static class BuildingTabFilter
    {
        internal const float RefreshSeconds = 1f;

        // Stock tabs whose rows are buildings (types are internal, matched by full name).
        internal static readonly HashSet<string> BuildingTabs = new HashSet<string>(StringComparer.Ordinal)
        {
            "Timberborn.WorkplacesBatchControl.WorkplacesBatchControlTab",
            "Timberborn.HousingBatchControl.HousingBatchControlTab",
            "Timberborn.StorageBatchControl.StorageBatchControlTab",
            "Timberborn.PowerBatchControl.MechanicalBatchControlTab",
            "Timberborn.AttractionsBatchControl.AttractionsBatchControlTab",
            "Timberborn.DistributionSystemBatchControl.DistributionBatchControlTab",
        };

        private static readonly Dictionary<string, BuildingFilterState> States = new Dictionary<string, BuildingFilterState>(StringComparer.Ordinal);
        private static readonly ConditionalWeakTable<BatchControlRowGroup, BuildingFilterState> GroupStates = new ConditionalWeakTable<BatchControlRowGroup, BuildingFilterState>();
        private static readonly ConditionalWeakTable<BatchControlRowGroup, string> GroupKeys = new ConditionalWeakTable<BatchControlRowGroup, string>();

        private static AccessTools.FieldRef<BatchControlTab, List<BatchControlRowGroup>> _tabGroups;
        private static AccessTools.FieldRef<BatchControlRowGroup, List<BatchControlRow>> _groupRows;
        private static AccessTools.FieldRef<BatchControlRowGroup, BatchControlRow> _groupHeader;
        private static Action<BatchControlRowGroup, int> _setVisibleCount;
        private static bool _disabled;
        private static bool _initialized;

        private static BatchControlTab _activeTab;
        private static VisualElement _activeRoot;
        private static BuildingFilterState _activeState;
        private static float _nextRefresh;
        // the game shows a cached tab again without GetContent, so the tab on screen is found here.
        private static readonly Dictionary<string, (BatchControlTab tab, VisualElement root)> Built =
            new Dictionary<string, (BatchControlTab, VisualElement)>(StringComparer.Ordinal);

        private static bool Ready()
        {
            if (_initialized) return !_disabled;
            _initialized = true;
            try
            {
                _tabGroups = AccessTools.FieldRefAccess<BatchControlTab, List<BatchControlRowGroup>>("_rowGroups");
                _groupRows = AccessTools.FieldRefAccess<BatchControlRowGroup, List<BatchControlRow>>("_rows");
                _groupHeader = AccessTools.FieldRefAccess<BatchControlRowGroup, BatchControlRow>("_headerRow");
                var setter = AccessTools.PropertySetter(typeof(BatchControlRowGroup), nameof(BatchControlRowGroup.VisibleChildrenCount))
                    ?? throw new MissingMethodException(nameof(BatchControlRowGroup), "set_VisibleChildrenCount");
                _setVisibleCount = (group, count) => setter.Invoke(group, new object[] { count });
            }
            catch (Exception exception)
            {
                Disable("game internals changed", exception);
            }
            return !_disabled;
        }

        private static void Disable(string reason, Exception exception)
        {
            if (_disabled) return;
            _disabled = true;
            _activeTab = null;
            Debug.LogError(SettlementStatsModStarter.LogPrefix + "Building filter disabled (" + reason + "). " + exception);
        }

        internal static void Reset()
        {
            States.Clear();
            Built.Clear();
            _activeTab = null;
            _activeRoot = null;
            _activeState = null;
        }

        internal static bool IsBuildingTab(BatchControlTab tab) => tab != null && BuildingTabs.Contains(tab.GetType().FullName);

        // GetContent postfix: the tab was just (re)built.
        internal static void OnContent(BatchControlTab tab, VisualElement root)
        {
            if (!IsBuildingTab(tab) || root == null || !Ready()) return;
            try
            {
                var key = tab.GetType().FullName;
                if (!States.TryGetValue(key, out var state))
                {
                    state = new BuildingFilterState();
                    States.Add(key, state);
                }
                GroupCollapse.BeginScope(key);
                foreach (var group in _tabGroups(tab)) Attach(group, key, state);
                _activeTab = tab;
                _activeRoot = root;
                _activeState = state;
                Built[key] = (tab, root);
                var tabHeader = root.Q<VisualElement>("Header");
                var services = SettlementStatsServices.Instance;
                if (tabHeader != null && services != null) tabHeader.Add(FilterHandoff.Track(services.CreateBuildingFilterBar(state, RequestRefresh, key)));
                RequestRefresh();
            }
            catch (Exception exception)
            {
                Disable("content hook failed", exception);
            }
        }

        internal static void RequestRefresh() => _nextRefresh = 0f;

        // Links a group to its tab's filter state and gives its header a +/- button. Groups the game
        // creates later (a new building type) get theirs on the next refresh.
        private static void Attach(BatchControlRowGroup group, string key, BuildingFilterState state)
        {
            GroupStates.Remove(group);
            GroupStates.Add(group, state);
            var header = _groupHeader(group);
            if (header == null) return;
            var collapseKey = key + ":" + GroupCollapse.Book.KeyFor(group);
            GroupKeys.Remove(group);
            GroupKeys.Add(group, collapseKey);
            GroupCollapse.Register(key, collapseKey, header.Root, RequestRefresh, topLeft: true);
        }

        // UpdateVisibleRows postfix: re-apply our filter after the game's own visibility pass.
        internal static void AfterGameVisibility(BatchControlRowGroup group, ref bool anyVisible)
        {
            if (_disabled || FilterHandoff.On || !GroupStates.TryGetValue(group, out var state)) return;
            try
            {
                if (state.FiltersNothing)
                {
                    group.Root.style.display = DisplayStyle.Flex;
                    ApplyCollapse(group);
                    return;
                }
                int visible = 0;
                foreach (var row in _groupRows(group))
                {
                    if (row.Root.style.display.value == DisplayStyle.None) continue;
                    if (row.Entity != null && !state.Accepts(Facts(row.Entity, BuildingSortKey.Default)))
                        row.Root.style.display = DisplayStyle.None;
                    else
                        visible++;
                }
                // The visible count counts rows that pass the filters, collapsed or not, so a
                // collapsed group keeps its header; ApplyCollapse then hides its rows.
                _setVisibleCount(group, visible);
                var header = _groupHeader(group);
                if (header != null) header.Root.style.display = visible > 0 ? DisplayStyle.Flex : DisplayStyle.None;
                // Hide the whole group: other mods add controls to it that would stay behind.
                group.Root.style.display = visible > 0 ? DisplayStyle.Flex : DisplayStyle.None;
                anyVisible = visible > 0;
                ApplyCollapse(group);
            }
            catch (Exception exception)
            {
                Disable("visibility hook failed", exception);
            }
        }

        // A collapsed group keeps its header (and its visible count, which keeps the header shown) and
        // hides its rows. Expanding requests a refresh, which re-runs the game's visibility pass.
        private static void ApplyCollapse(BatchControlRowGroup group)
        {
            if (!GroupCollapse.Active || !GroupKeys.TryGetValue(group, out var key) || !GroupCollapse.Book.IsCollapsed(key)) return;
            foreach (var row in _groupRows(group)) row.Root.style.display = DisplayStyle.None;
        }

        // Called every frame from the services singleton; does work at most once per RefreshSeconds,
        // and only while a building tab with our bar is on screen.
        internal static void Tick(DistrictCenter selectedDistrict)
        {
            if (_disabled || FilterHandoff.On || _activeTab == null) return;
            if (_activeRoot == null || _activeRoot.panel == null)
            {
                // A tab built earlier may be on screen again (seen in game: Housing after Workplaces).
                if (!SwitchToShownTab()) return;
            }
            if (Time.unscaledTime < _nextRefresh) return;
            _nextRefresh = Time.unscaledTime + RefreshSeconds;
            long perf = Perf.Start();
            RefreshNow(selectedDistrict);
            Perf.Stop("buildings.refresh", perf);
        }

        private static bool SwitchToShownTab()
        {
            foreach (var pair in Built)
            {
                var (tab, root) = pair.Value;
                if (root == null || root.panel == null || !States.TryGetValue(pair.Key, out var state)) continue;
                _activeTab = tab;
                _activeRoot = root;
                _activeState = state;
                _nextRefresh = 0f;
                return true;
            }
            return false;
        }

        private static void RefreshNow(DistrictCenter selectedDistrict)
        {
            try
            {
                // Statuses, pause and workers change over time: run the game's pass, then ours.
                var district = _activeTab.IgnoreDistrictSelection ? null : selectedDistrict;
                int shown = 0, total = 0;
                var key = _activeTab.GetType().FullName;
                foreach (var group in _tabGroups(_activeTab))
                {
                    if (!GroupStates.TryGetValue(group, out _)) Attach(group, key, _activeState);
                    group.UpdateVisibleRows(district);
                    Sort(group, _activeState);
                    total += _groupRows(group).Count;
                    // Collapsing does not change the count: collapsed rows still pass the filters.
                    if (group.Root.style.display.value != DisplayStyle.None) shown += group.VisibleChildrenCount;
                }
                _activeState.CountChanged?.Invoke(shown, total);
            }
            catch (Exception exception)
            {
                Disable("refresh failed", exception);
            }
        }

        // Better Statistics took over; one game visibility pass, which our postfix now leaves alone.
        internal static void RestoreRows(DistrictCenter selectedDistrict)
        {
            if (_disabled || _activeTab == null) return;
            if ((_activeRoot == null || _activeRoot.panel == null) && !SwitchToShownTab()) return;
            try
            {
                var district = _activeTab.IgnoreDistrictSelection ? null : selectedDistrict;
                foreach (var group in _tabGroups(_activeTab))
                {
                    group.Root.style.display = DisplayStyle.Flex;
                    group.UpdateVisibleRows(district);
                }
            }
            catch (Exception exception)
            {
                Disable("restore failed", exception);
            }
        }

        private static readonly List<BuildingFacts> FactsBuffer = new List<BuildingFacts>();

        private static void Sort(BatchControlRowGroup group, BuildingFilterState state)
        {
            var rows = _groupRows(group);
            FactsBuffer.Clear();
            foreach (var row in rows) FactsBuffer.Add(row.Entity != null ? Facts(row.Entity, state.Sort) : default);
            var order = state.Order(FactsBuffer);
            // Seen in game: another mod moves rows into its own container, so work in the
            // rows' real parent. Only a contiguous block of rows in one parent is reordered.
            if (rows.Count < 2) return;
            var parent = rows[0].Root.parent;
            if (parent == null) return;
            int first = int.MaxValue, last = -1;
            foreach (var row in rows)
            {
                if (row.Root.parent != parent) { WarnSortSkipped(); return; }
                int position = parent.IndexOf(row.Root);
                first = Math.Min(first, position);
                last = Math.Max(last, position);
            }
            if (last - first + 1 != rows.Count) { WarnSortSkipped(); return; }
            bool inOrder = true;
            for (int k = 0; k < order.Count; k++)
            {
                if (parent.IndexOf(rows[order[k]].Root) != first + k) { inOrder = false; break; }
            }
            if (inOrder) return;
            for (int k = 0; k < order.Count; k++) parent.Insert(first + k, rows[order[k]].Root);
        }

        private static bool _sortWarned;

        private static void WarnSortSkipped()
        {
            if (_sortWarned) return;
            _sortWarned = true;
            Debug.LogWarning(SettlementStatsModStarter.LogPrefix + "Rows of a group are not in one block; sorting skipped for that group.");
        }

        private static readonly StringBuilder StatusText = new StringBuilder();

        private sealed class CachedDistance
        {
            internal bool Has;
            internal int Value;
            internal float Until;
        }

        // Road distance runs a path search, so it is cached per building for this long.
        private const float DistanceCacheSeconds = 10f;
        private static readonly ConditionalWeakTable<EntityComponent, CachedDistance> DistanceCache = new ConditionalWeakTable<EntityComponent, CachedDistance>();

        private static bool TryGetRoadDistance(EntityComponent entity, out int distance)
        {
            var cached = DistanceCache.GetOrCreateValue(entity);
            if (Time.unscaledTime >= cached.Until)
            {
                var source = entity.GetComponent<DistrictBuildingDistance>();
                cached.Has = source != null && source.TryGetDistanceToDistrict(out cached.Value);
                cached.Until = Time.unscaledTime + DistanceCacheSeconds;
            }
            distance = cached.Value;
            return cached.Has;
        }

        // Expensive values (road distance, productivity) are read only for the key being sorted by.
        internal static BuildingFacts Facts(EntityComponent entity, BuildingSortKey sort)
        {
            var facts = new BuildingFacts();
            var label = entity.GetComponent<LabeledEntity>();
            facts.Name = label != null ? label.DisplayName : entity.Name;
            var districtBuilding = entity.GetComponent<DistrictBuilding>();
            var district = districtBuilding != null ? districtBuilding.District : null;
            facts.District = district != null ? district.DistrictName : null;
            // Straight-line distance disagreed with the road distance the game shows (seen in
            // game: a Bakery at 77 sorted after one at 80). Use the game's own value.
            if (sort == BuildingSortKey.Distance && TryGetRoadDistance(entity, out int roadDistance))
            {
                facts.HasDistance = true;
                facts.Distance = roadDistance;
            }
            if (sort == BuildingSortKey.Productivity)
            {
                var counter = entity.GetComponent<WorkshopProductivityCounter>();
                if (counter != null)
                {
                    facts.HasProductivity = true;
                    facts.Productivity = counter.CalculateProductivity();
                }
            }
            var pausable = entity.GetComponent<PausableBuilding>();
            facts.Paused = pausable != null && pausable.Paused;
            var workplace = entity.GetComponent<Workplace>();
            if (workplace != null)
            {
                facts.HasWorkplace = true;
                facts.Workers = workplace.NumberOfAssignedWorkers;
                facts.DesiredWorkers = workplace.DesiredWorkers;
                facts.MaxWorkers = workplace.MaxWorkers;
            }
            var subject = entity.GetComponent<StatusSubject>();
            if (subject != null)
            {
                StatusText.Clear();
                foreach (var status in subject.ActiveStatuses)
                {
                    if (!status.IsVisible()) continue;
                    facts.IssueCount++;
                    StatusText.Append(status.StatusDescription).Append('\n');
                }
                facts.Statuses = StatusText.ToString();
            }
            return facts;
        }
    }

    [HarmonyPatch(typeof(BatchControlTab), nameof(BatchControlTab.GetContent))]
    internal static class BuildingTabContentPatch
    {
        private static void Postfix(BatchControlTab __instance, VisualElement __result)
        {
            TImproveNeutralizer.MarkDirty();
            FilterHandoff.Read();
            if (Features.On(Feature.BuildingFilter)) BuildingTabFilter.OnContent(__instance, __result);
            if (!Features.On(Feature.Population)) return;
            PopulationTabFilter.OnContent(__instance, __result);
            CharacterListFilter.OnContent(__instance, __result);
        }
    }

    [HarmonyPatch(typeof(BatchControlRowGroup), nameof(BatchControlRowGroup.UpdateVisibleRows))]
    internal static class BuildingRowVisibilityPatch
    {
        private static void Postfix(BatchControlRowGroup __instance, ref bool __result)
        {
            BuildingTabFilter.AfterGameVisibility(__instance, ref __result);
            CharacterListFilter.AfterGameVisibility(__instance, ref __result);
        }
    }
}
