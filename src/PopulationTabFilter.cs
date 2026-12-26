using System;
using System.Collections.Generic;
using Timberborn.BatchControl;
using UnityEngine;
using UnityEngine.UIElements;

namespace TimberbornSettlementStats
{
    public enum PopulationSortKey
    {
        Default = 0,
        Name = 1,
    }

    // Pure logic of the Population bar, checked offline.
    public static class PopulationSections
    {
        public static bool Matches(string text, string title) =>
            string.IsNullOrEmpty(text) || (title ?? string.Empty).IndexOf(text.Trim(), StringComparison.CurrentCultureIgnoreCase) >= 0;

        // Section indexes in display order: game order, or by title.
        public static List<int> Order(IList<string> titles, PopulationSortKey key, bool descending)
        {
            var order = new List<int>(titles.Count);
            for (int i = 0; i < titles.Count; i++) order.Add(i);
            order.Sort((x, y) =>
            {
                int result = key == PopulationSortKey.Name
                    ? string.Compare(titles[x], titles[y], StringComparison.CurrentCultureIgnoreCase)
                    : x.CompareTo(y);
                if (descending) result = -result;
                return result != 0 ? result : x.CompareTo(y);
            });
            return order;
        }
    }

    // Bar for the stock Population tab. That tab shows one district (or the whole settlement) at a
    // time as graph sections (Population, Wellbeing, Homes, ...), so the bar works on those sections:
    // search by title, sort, and +/- per section. UI elements only, found by the names the game's
    // template uses ("Title", "Graph", "Toggles"). Main thread only.
    internal static class PopulationTabFilter
    {
        internal const string TabType = "Timberborn.PopulationStatisticsBatchControl.PopulationStatisticsBatchControlTab";
        internal const string Scope = "population";

        private static string _text = string.Empty;
        private static PopulationSortKey _sort;
        private static bool _descending;
        private static VisualElement _root;
        private static Label _count;
        private static float _next;
        private static bool _failed;

        internal static void OnContent(BatchControlTab tab, VisualElement root)
        {
            if (_failed || tab == null || root == null || tab.GetType().FullName != TabType) return;
            var services = SettlementStatsServices.Instance;
            var header = root.Q<VisualElement>("Header");
            if (services == null || header == null) return;
            try
            {
                _root = root;
                GroupCollapse.BeginScope(Scope);
                header.Add(FilterHandoff.Track(CreateBar(services)));
                Refresh();
            }
            catch (Exception e)
            {
                Fail(e);
            }
        }

        internal static void Reset()
        {
            _root = null;
            _count = null;
        }

        private static VisualElement CreateBar(SettlementStatsServices services)
        {
            var bar = SettlementStatsServices.Bar();
            TextField field = null;
            bar.Add(services.SearchRow(_text, services.T("SettlementStats.PopulationPlaceholder"), text => { _text = text; Refresh(); }, () =>
            {
                _text = string.Empty;
                field.SetValueWithoutNotify(string.Empty);
                Refresh();
            }, out field, out _count));
            var sorting = SettlementStatsServices.BarRow();
            sorting.Add(SettlementStatsServices.CycleButton(() => services.T(_descending ? "SettlementStats.Descending" : "SettlementStats.Ascending"),
                () => _descending = !_descending, Refresh));
            GroupCollapse.AddBarButtons(sorting, Scope, services.T);
            bar.Add(sorting);
            services.Initialize(bar);
            var keys = (PopulationSortKey[])Enum.GetValues(typeof(PopulationSortKey));
            sorting.Insert(0, services.GameDropdown(services.T("SettlementStats.SortBy"), keys, key => services.T("SettlementStats.PopulationSort" + key),
                () => _sort, v => { _sort = v; Refresh(); }, 120, out _, out _));
            TImproveNeutralizer.Watch(bar, services.T);
            return bar;
        }

        // Sections are built lazily when their row is first shown, and the shown row changes with
        // the district: re-apply once a second while the tab is open.
        internal static void RequestRefresh() => _next = 0f;

        internal static void Tick()
        {
            if (_failed || FilterHandoff.On || _root == null || _root.panel == null || Time.unscaledTime < _next) return;
            Refresh();
        }

        private static readonly List<VisualElement> Sections = new List<VisualElement>();
        private static readonly List<string> Titles = new List<string>();

        private static void Refresh()
        {
            long perf = Perf.Start();
            RefreshCore();
            Perf.Stop("population-graphs.refresh", perf);
        }

        // Better Statistics took over; sections hidden by our search come back.
        internal static void ShowAll()
        {
            foreach (var section in Sections) section.style.display = DisplayStyle.Flex;
        }

        private static void RefreshCore()
        {
            if (_failed || FilterHandoff.On || _root == null) return;
            _next = Time.unscaledTime + 1f;
            try
            {
                Sections.Clear();
                Titles.Clear();
                _root.Query<Label>("Title").ForEach(title =>
                {
                    var section = title.parent;
                    while (section != null && section.Q("Graph") == null) section = section.parent;
                    if (section == null || Sections.Contains(section)) return;
                    Sections.Add(section);
                    Titles.Add(title.text);
                    var key = "population:" + title.text;
                    var host = title.parent;
                    if (host.Q<Button>(GroupCollapse.ButtonName) == null)
                    {
                        var target = section;
                        GroupCollapse.Register(Scope, key, host, () => Collapse(target, key));
                        if (host.style.flexDirection.value != FlexDirection.Row && host != section) host.style.flexDirection = FlexDirection.Row;
                    }
                    Collapse(section, key);
                });
                int shown = 0, visibleRows = 0;
                for (int i = 0; i < Sections.Count; i++)
                {
                    bool match = PopulationSections.Matches(_text, Titles[i]);
                    Sections[i].style.display = match ? DisplayStyle.Flex : DisplayStyle.None;
                    if (!IsInShownRow(Sections[i])) continue;
                    visibleRows++;
                    if (match) shown++;
                }
                Reorder();
                _count?.SetText(string.Format(SettlementStatsServices.Instance.T("SettlementStats.Shown"), shown, visibleRows));
            }
            catch (Exception e)
            {
                Fail(e);
            }
        }

        private static bool IsInShownRow(VisualElement section)
        {
            for (var e = section; e != null && e != _root; e = e.parent)
            {
                if (e.style.display.value == DisplayStyle.None && e != section) return false;
            }
            return true;
        }

        // A collapsed section keeps its title and hides its graph and series toggles.
        private static void Collapse(VisualElement section, string key)
        {
            bool collapsed = GroupCollapse.Active && GroupCollapse.Book.IsCollapsed(key);
            foreach (var name in new[] { "Graph", "Toggles" })
            {
                var part = section.Q(name);
                if (part != null) part.style.display = collapsed ? DisplayStyle.None : DisplayStyle.Flex;
            }
        }

        // Sorts sections inside each parent (each district's row has its own set).
        private static void Reorder()
        {
            var byParent = new Dictionary<VisualElement, List<int>>();
            for (int i = 0; i < Sections.Count; i++)
            {
                var parent = Sections[i].parent;
                if (parent == null) continue;
                if (!byParent.TryGetValue(parent, out var list)) byParent.Add(parent, list = new List<int>());
                list.Add(i);
            }
            foreach (var pair in byParent)
            {
                var parent = pair.Key;
                var members = pair.Value;
                // Game order = order the sections were built in; remember it on first sight.
                members.Sort((a, b) => GameIndex(Sections[a]).CompareTo(GameIndex(Sections[b])));
                var titles = new List<string>(members.Count);
                foreach (int m in members) titles.Add(Titles[m]);
                var order = PopulationSections.Order(titles, _sort, _descending);
                int first = int.MaxValue;
                foreach (int m in members) first = Math.Min(first, parent.IndexOf(Sections[m]));
                for (int k = 0; k < order.Count; k++)
                {
                    var section = Sections[members[order[k]]];
                    if (parent.IndexOf(section) != first + k) parent.Insert(first + k, section);
                }
            }
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<VisualElement, object> GameIndexes =
            new System.Runtime.CompilerServices.ConditionalWeakTable<VisualElement, object>();

        private static int GameIndex(VisualElement section)
        {
            if (!GameIndexes.TryGetValue(section, out var index))
            {
                index = section.parent != null ? section.parent.IndexOf(section) : 0;
                GameIndexes.Add(section, index);
            }
            return (int)index;
        }

        private static void Fail(Exception e)
        {
            _failed = true;
            Debug.LogError(SettlementStatsModStarter.LogPrefix + "Population bar disabled. " + e);
        }
    }

    internal static class LabelExtensions
    {
        internal static void SetText(this Label label, string text) => label.text = text;
    }
}
