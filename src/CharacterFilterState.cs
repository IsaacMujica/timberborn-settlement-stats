using System;
using System.Collections.Generic;

namespace TimberbornSettlementStats
{
    public enum CharacterSortKey { Default, Name, Age, Issues }
    public enum CharacterEmploymentFilter { Any, Employed, Unemployed, NonWorker }

    public struct CharacterFacts
    {
        public string Name, Statuses;
        public bool HasAge, HasWorker, Employed;
        public int Age, IssueCount;
    }

    // Pure character-list rules; children without Worker are not unemployed workers.
    public sealed class CharacterFilterState
    {
        public string Text { get; set; } = string.Empty;
        public string Group { get; set; } = string.Empty;
        public TriState Issues { get; set; }
        public CharacterEmploymentFilter Employment { get; set; }
        public CharacterSortKey Sort { get; set; }
        public bool Descending { get; set; }

        public void ResetFilters()
        {
            Text = Group = string.Empty;
            Issues = TriState.Any;
            Employment = CharacterEmploymentFilter.Any;
        }

        public bool Accepts(CharacterFacts facts)
        {
            var text = (Text ?? string.Empty).Trim();
            if (text.Length > 0 && (facts.Name ?? string.Empty).IndexOf(text, StringComparison.CurrentCultureIgnoreCase) < 0
                && (facts.Statuses ?? string.Empty).IndexOf(text, StringComparison.CurrentCultureIgnoreCase) < 0) return false;
            if (Issues == TriState.Yes && facts.IssueCount == 0 || Issues == TriState.No && facts.IssueCount > 0) return false;
            if (Employment == CharacterEmploymentFilter.Employed) return facts.HasWorker && facts.Employed;
            if (Employment == CharacterEmploymentFilter.Unemployed) return facts.HasWorker && !facts.Employed;
            if (Employment == CharacterEmploymentFilter.NonWorker) return !facts.HasWorker;
            return true;
        }

        public List<int> Order(IList<CharacterFacts> facts)
        {
            var order = new List<int>(facts.Count);
            for (int i = 0; i < facts.Count; i++) order.Add(i);
            order.Sort((a, b) =>
            {
                if (Sort == CharacterSortKey.Age && facts[a].HasAge != facts[b].HasAge)
                    return facts[a].HasAge ? -1 : 1;
                int result = Sort == CharacterSortKey.Name ? string.Compare(facts[a].Name, facts[b].Name, StringComparison.CurrentCultureIgnoreCase)
                    : Sort == CharacterSortKey.Age ? facts[a].Age.CompareTo(facts[b].Age)
                    : Sort == CharacterSortKey.Issues ? facts[a].IssueCount.CompareTo(facts[b].IssueCount) : a.CompareTo(b);
                if (Descending) result = -result;
                return result != 0 ? result : a.CompareTo(b);
            });
            return order;
        }
    }
}
