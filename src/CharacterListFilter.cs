using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using HarmonyLib;
using Timberborn.BatchControl;
using Timberborn.Characters;
using Timberborn.EntitySystem;
using Timberborn.GameDistricts;
using Timberborn.StatusSystem;
using Timberborn.WorkSystem;
using UnityEngine;
using UnityEngine.UIElements;

namespace TimberbornSettlementStats
{
    // The first tab labelled Population is CharacterBatchControlTab, not the graph statistics tab.
    // Only visibility/order change; names, jobs, district membership and simulation remain stock.
    internal static class CharacterListFilter
    {
        private const string Scope = "characters";
        private const string TabType = "Timberborn.CharactersBatchControl.CharacterBatchControlTab";
        private static readonly ConditionalWeakTable<BatchControlRowGroup, object> Groups = new ConditionalWeakTable<BatchControlRowGroup, object>();
        private static AccessTools.FieldRef<BatchControlTab, List<BatchControlRowGroup>> _groups;
        private static AccessTools.FieldRef<BatchControlRowGroup, List<BatchControlRow>> _rows;
        private static AccessTools.FieldRef<BatchControlRowGroup, BatchControlRow> _header;
        private static Action<BatchControlRowGroup, int> _count;
        private static BatchControlTab _tab;
        private static VisualElement _root;
        private static Label _shown;
        private static CharacterFilterState _state = new CharacterFilterState();
        private static float _next;
        private static bool _failed;

        internal static void Reset() { _tab = null; _root = null; _shown = null; _state = new CharacterFilterState(); }
        internal static void RequestRefresh() => _next = 0;
        private static string Key(BatchControlRowGroup group) => Scope + ":" + group.SortingKey;

        internal static void OnContent(BatchControlTab tab, VisualElement root)
        {
            if (_failed || tab == null || root == null || tab.GetType().FullName != TabType) return;
            try
            {
                if (_groups == null)
                {
                    _groups = AccessTools.FieldRefAccess<BatchControlTab, List<BatchControlRowGroup>>("_rowGroups");
                    _rows = AccessTools.FieldRefAccess<BatchControlRowGroup, List<BatchControlRow>>("_rows");
                    _header = AccessTools.FieldRefAccess<BatchControlRowGroup, BatchControlRow>("_headerRow");
                    var setter = AccessTools.PropertySetter(typeof(BatchControlRowGroup), nameof(BatchControlRowGroup.VisibleChildrenCount))
                        ?? throw new MissingMethodException("set_VisibleChildrenCount");
                    _count = (g, n) => setter.Invoke(g, new object[] { n });
                }
                _tab = tab; _root = root;
                GroupCollapse.BeginScope(Scope);
                foreach (var group in _groups(tab)) Attach(group);
                var header = root.Q<VisualElement>("Header");
                if (header != null) header.Add(FilterHandoff.Track(CreateBar()));
                RequestRefresh();
            }
            catch (Exception error) { Fail(error); }
        }

        private static void Attach(BatchControlRowGroup group)
        {
            Groups.Remove(group); Groups.Add(group, new object());
            var header = _header(group);
            if (header != null) GroupCollapse.Register(Scope, Key(group), header.Root, RequestRefresh, topLeft: true);
        }

        private static VisualElement CreateBar()
        {
            var services = SettlementStatsServices.Instance;
            var bar = SettlementStatsServices.Bar();
            TextField field = null;
            var resets = new List<Action>();
            bar.Add(services.SearchRow(_state.Text, services.T("SettlementStats.CharacterSearch"), v => { _state.Text = v; RequestRefresh(); }, () =>
            {
                _state.ResetFilters(); field.SetValueWithoutNotify(string.Empty);
                foreach (var reset in resets) reset();
                RequestRefresh();
            }, out field, out _shown));
            var filters = SettlementStatsServices.BarRow(); bar.Add(filters);
            var sort = SettlementStatsServices.BarRow(); bar.Add(sort);
            sort.Add(SettlementStatsServices.CycleButton(() => services.T(_state.Descending ? "SettlementStats.Descending" : "SettlementStats.Ascending"),
                () => _state.Descending = !_state.Descending, RequestRefresh));
            GroupCollapse.AddBarButtons(sort, Scope, services.T);
            services.Initialize(bar);
            var values = new List<string> { string.Empty };
            var names = new Dictionary<string, string>();
            foreach (var group in _groups(_tab))
            {
                var key = Convert.ToString(group.SortingKey);
                if (values.Contains(key)) continue;
                values.Add(key);
                string caption = null;
                _header(group)?.Root.Query<Label>().ForEach(l => { if (string.IsNullOrEmpty(caption) && !string.IsNullOrWhiteSpace(l.text)) caption = l.text; });
                names[key] = caption ?? key;
            }
            filters.Add(services.GameDropdown(services.T("SettlementStats.CharacterGroup"), values,
                v => v.Length == 0 ? services.T("SettlementStats.All") : names[v], () => _state.Group,
                v => { _state.Group = v; RequestRefresh(); }, 190, out var groupDropdown, out _));
            resets.Add(() => groupDropdown?.UpdateSelectedValue());
            filters.Add(services.GameDropdown(services.T("SettlementStats.CharacterEmployment"), (CharacterEmploymentFilter[])Enum.GetValues(typeof(CharacterEmploymentFilter)),
                v => services.T("SettlementStats.Employment" + v), () => _state.Employment,
                v => { _state.Employment = v; RequestRefresh(); }, 150, out var employmentDropdown, out _));
            resets.Add(() => employmentDropdown?.UpdateSelectedValue());
            filters.Add(services.GameDropdown(services.T("SettlementStats.Issues"), new[] { TriState.Any, TriState.Yes, TriState.No },
                v => services.T("SettlementStats." + v),
                () => _state.Issues, v => { _state.Issues = v; RequestRefresh(); }, 90, out var issuesDropdown, out _));
            resets.Add(() => issuesDropdown?.UpdateSelectedValue());
            sort.Insert(0, services.GameDropdown(services.T("SettlementStats.SortBy"), (CharacterSortKey[])Enum.GetValues(typeof(CharacterSortKey)),
                v => services.T("SettlementStats.CharacterSort" + v), () => _state.Sort,
                v => { _state.Sort = v; RequestRefresh(); }, 160, out _, out _));
            TImproveNeutralizer.Watch(bar, services.T);
            return bar;
        }

        internal static void AfterGameVisibility(BatchControlRowGroup group, ref bool anyVisible)
        {
            if (_failed || FilterHandoff.On || !Groups.TryGetValue(group, out _)) return;
            try
            {
                bool groupMatches = string.IsNullOrEmpty(_state.Group) || _state.Group == Convert.ToString(group.SortingKey);
                int visible = 0;
                foreach (var row in _rows(group))
                {
                    if (row.Root.style.display.value == DisplayStyle.None) continue;
                    if (!groupMatches || row.Entity != null && !_state.Accepts(Facts(row.Entity))) row.Root.style.display = DisplayStyle.None;
                    else visible++;
                }
                _count(group, visible);
                var header = _header(group);
                if (header != null) header.Root.style.display = visible > 0 ? DisplayStyle.Flex : DisplayStyle.None;
                group.Root.style.display = visible > 0 ? DisplayStyle.Flex : DisplayStyle.None;
                anyVisible = visible > 0;
                if (GroupCollapse.Active && GroupCollapse.Book.IsCollapsed(Key(group)))
                    foreach (var row in _rows(group)) row.Root.style.display = DisplayStyle.None;
            }
            catch (Exception error) { Fail(error); }
        }

        internal static void Tick(DistrictCenter district)
        {
            if (_failed || FilterHandoff.On || _tab == null || _root?.panel == null || Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 1;
            long perf = Perf.Start();
            RefreshNow(district);
            Perf.Stop("characters.refresh", perf);
        }

        // Better Statistics took over; one game visibility pass, which our postfix now leaves alone.
        internal static void RestoreRows(DistrictCenter district)
        {
            if (_failed || _tab == null || _root?.panel == null) return;
            try
            {
                foreach (var group in _groups(_tab))
                {
                    group.Root.style.display = DisplayStyle.Flex;
                    group.UpdateVisibleRows(_tab.IgnoreDistrictSelection ? null : district);
                }
            }
            catch (Exception error) { Fail(error); }
        }

        private static void RefreshNow(DistrictCenter district)
        {
            try
            {
                int shown = 0, total = 0;
                foreach (var group in _groups(_tab))
                {
                    if (!Groups.TryGetValue(group, out _)) Attach(group);
                    group.UpdateVisibleRows(_tab.IgnoreDistrictSelection ? null : district);
                    Sort(group);
                    total += _rows(group).Count;
                    if (group.Root.style.display.value != DisplayStyle.None) shown += group.VisibleChildrenCount;
                }
                _shown.text = string.Format(SettlementStatsServices.Instance.T("SettlementStats.Shown"), shown, total);
            }
            catch (Exception error) { Fail(error); }
        }

        private static void Sort(BatchControlRowGroup group)
        {
            var rows = _rows(group);
            if (rows.Count < 2) return;
            var parent = rows[0].Root.parent;
            if (parent == null) return;
            int first = int.MaxValue, last = -1;
            var facts = new List<CharacterFacts>(rows.Count);
            foreach (var row in rows)
            {
                if (row.Root.parent != parent) return;
                int index = parent.IndexOf(row.Root); first = Math.Min(first, index); last = Math.Max(last, index);
                facts.Add(row.Entity != null ? Facts(row.Entity) : default);
            }
            if (last - first + 1 != rows.Count) return;
            var order = _state.Order(facts);
            for (int i = 0; i < order.Count; i++)
                if (parent.IndexOf(rows[order[i]].Root) != first + i) parent.Insert(first + i, rows[order[i]].Root);
        }

        private static CharacterFacts Facts(EntityComponent entity)
        {
            var label = entity.GetComponent<LabeledEntity>();
            var character = entity.GetComponent<Character>();
            var worker = entity.GetComponent<Worker>();
            var facts = new CharacterFacts { Name = label != null ? label.DisplayName : entity.Name,
                HasAge = character != null, Age = character != null ? character.Age : 0,
                HasWorker = worker != null, Employed = worker != null && worker.Employed };
            var subject = entity.GetComponent<StatusSubject>();
            if (subject != null)
            {
                var text = new StringBuilder();
                foreach (var status in subject.ActiveStatuses)
                    if (status.IsVisible()) { facts.IssueCount++; text.Append(status.StatusDescription).Append('\n'); }
                facts.Statuses = text.ToString();
            }
            return facts;
        }

        private static void Fail(Exception error)
        {
            _failed = true;
            Debug.LogError(SettlementStatsModStarter.LogPrefix + "Population list filter disabled. " + error);
        }
    }
}
