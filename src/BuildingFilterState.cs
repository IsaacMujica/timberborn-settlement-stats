using System;
using System.Collections.Generic;

namespace TimberbornSettlementStats
{
    public enum TriState
    {
        Any = 0,
        Yes = 1,
        No = 2,
    }

    public enum BuildingSortKey
    {
        Default = 0,
        Name = 1,
        Workers = 2,
        FreeSlots = 3,
        Capacity = 4,
        Issues = 5,
        District = 6,
        Distance = 7,
        Productivity = 8,
    }

    // Plain snapshot of one building row, read on the main thread just before filtering.
    public struct BuildingFacts
    {
        public string Name;
        public string District;
        public string Statuses;
        public int IssueCount;
        public bool Paused;
        public bool HasWorkplace;
        public int Workers;
        public int DesiredWorkers;
        public int MaxWorkers;
        // The game's own road distance to the district center (DistrictBuildingDistance), the value
        // the building panel shows. Read only when sorting by distance.
        public bool HasDistance;
        public float Distance;
        // The game's workshop productivity (WorkshopProductivityCounter), 0..1. Read only when sorting by it.
        public bool HasProductivity;
        public float Productivity;

        public bool Understaffed => HasWorkplace && Workers < DesiredWorkers;
        public int FreeSlots => HasWorkplace ? Math.Max(0, DesiredWorkers - Workers) : -1;
    }

    // Filter and sort choices for one building tab. Pure logic, checked offline.
    public sealed class BuildingFilterState
    {
        public string Text { get; set; } = string.Empty;
        public TriState Paused { get; set; }
        public TriState Issues { get; set; }
        public TriState Understaffed { get; set; }
        public BuildingSortKey Sort { get; set; }
        public bool Descending { get; set; }
        // Shown and total rows after each refresh, for the "N of M shown" label.
        public Action<int, int> CountChanged { get; set; }

        public void ResetFilters()
        {
            Text = string.Empty;
            Paused = TriState.Any;
            Issues = TriState.Any;
            Understaffed = TriState.Any;
        }

        public bool FiltersNothing => string.IsNullOrWhiteSpace(Text) && Paused == TriState.Any && Issues == TriState.Any && Understaffed == TriState.Any;

        public static TriState Next(TriState value) => (TriState)(((int)value + 1) % 3);
        public static BuildingSortKey Next(BuildingSortKey value) => (BuildingSortKey)(((int)value + 1) % (int)(BuildingSortKey.Productivity + 1));

        public bool Accepts(BuildingFacts facts)
        {
            return Matches(Paused, facts.Paused)
                && Matches(Issues, facts.IssueCount > 0)
                && Matches(Understaffed, facts.Understaffed)
                && MatchesText(facts);
        }

        private static bool Matches(TriState want, bool actual) =>
            want == TriState.Any || (want == TriState.Yes) == actual;

        // Text matches the building name, its district or any visible status text.
        private bool MatchesText(BuildingFacts facts)
        {
            if (string.IsNullOrWhiteSpace(Text)) return true;
            var text = Text.Trim();
            return Contains(facts.Name, text) || Contains(facts.District, text) || Contains(facts.Statuses, text);
        }

        private static bool Contains(string value, string text) =>
            value != null && value.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;

        // Order of rows; index is the game's own order, used for Default and as the final tie-break.
        // Rows without a workplace go last for worker keys, rows without a district for distance and
        // rows without a productivity counter for productivity, in both directions.
        public int Compare(BuildingFacts a, int indexA, BuildingFacts b, int indexB)
        {
            int result = 0;
            switch (Sort)
            {
                case BuildingSortKey.Name: result = string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase); break;
                case BuildingSortKey.District: result = string.Compare(a.District, b.District, StringComparison.CurrentCultureIgnoreCase); break;
                case BuildingSortKey.Issues: result = a.IssueCount.CompareTo(b.IssueCount); break;
                case BuildingSortKey.Distance:
                    if (a.HasDistance != b.HasDistance) return a.HasDistance ? -1 : 1;
                    result = a.Distance.CompareTo(b.Distance);
                    break;
                case BuildingSortKey.Productivity:
                    if (a.HasProductivity != b.HasProductivity) return a.HasProductivity ? -1 : 1;
                    result = a.Productivity.CompareTo(b.Productivity);
                    break;
                case BuildingSortKey.Workers:
                case BuildingSortKey.FreeSlots:
                case BuildingSortKey.Capacity:
                    if (a.HasWorkplace != b.HasWorkplace) return a.HasWorkplace ? -1 : 1;
                    result = WorkerKey(a).CompareTo(WorkerKey(b));
                    break;
            }
            if (Descending) result = -result;
            if (result == 0 && Sort != BuildingSortKey.Default && Sort != BuildingSortKey.Name)
                result = string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
            return result != 0 ? result : indexA.CompareTo(indexB);
        }

        private int WorkerKey(BuildingFacts facts)
        {
            switch (Sort)
            {
                case BuildingSortKey.Workers: return facts.Workers;
                case BuildingSortKey.FreeSlots: return facts.FreeSlots;
                default: return facts.MaxWorkers;
            }
        }

        // Returns row indexes in display order.
        public List<int> Order(IList<BuildingFacts> rows)
        {
            var order = new List<int>(rows.Count);
            for (int i = 0; i < rows.Count; i++) order.Add(i);
            order.Sort((x, y) => Compare(rows[x], x, rows[y], y));
            return order;
        }
    }
}
