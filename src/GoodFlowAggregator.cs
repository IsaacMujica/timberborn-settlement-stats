using System;
using System.Collections.Generic;

namespace TimberbornSettlementStats
{
    public enum GoodFlowRole
    {
        Stores = 0,
        Consumes = 1,
        Supplies = 2,
    }

    public sealed class GoodFlowEntry
    {
        public string Building { get; internal set; }
        public GoodFlowRole Role { get; internal set; }
        public int Buildings { get; internal set; }
        public int Stock { get; internal set; }
        public int Capacity { get; internal set; }
        public int Incoming { get; internal set; }
    }

    public enum GoodFlowSortKey
    {
        Name = 0,
        InBuildings = 1,
        Stockpiled = 2,
        Carried = 3,
        Processing = 4,
    }

    // Values of one good for Good flow sorting (the numbers its title line shows).
    public struct GoodFlowSortRow
    {
        public string Name;
        public int InBuildings;
        public int Stockpiled;
        public int Carried;
        public int Processing;

        public int Value(GoodFlowSortKey key)
        {
            switch (key)
            {
                case GoodFlowSortKey.InBuildings: return InBuildings;
                case GoodFlowSortKey.Stockpiled: return Stockpiled;
                case GoodFlowSortKey.Carried: return Carried;
                case GoodFlowSortKey.Processing: return Processing;
                default: return 0;
            }
        }

        // Row indexes in display order; ties fall back to name, then the given order.
        public static List<int> Order(IList<GoodFlowSortRow> rows, GoodFlowSortKey key, bool descending)
        {
            var order = new List<int>(rows.Count);
            for (int i = 0; i < rows.Count; i++) order.Add(i);
            order.Sort((x, y) =>
            {
                int result = key == GoodFlowSortKey.Name
                    ? string.Compare(rows[x].Name, rows[y].Name, StringComparison.CurrentCultureIgnoreCase)
                    : rows[x].Value(key).CompareTo(rows[y].Value(key));
                if (descending) result = -result;
                if (result == 0) result = string.Compare(rows[x].Name, rows[y].Name, StringComparison.CurrentCultureIgnoreCase);
                return result != 0 ? result : x.CompareTo(y);
            });
            return order;
        }
    }

    public sealed class GoodFlowSummary
    {
        public string GoodId { get; internal set; }
        public int Stock { get; internal set; }
        public int Capacity { get; internal set; }
        public int Incoming { get; internal set; }
        public int MaxEntryStockOrCapacity { get; internal set; }
        public List<GoodFlowEntry> Entries { get; } = new List<GoodFlowEntry>();
    }

    // Plain-data aggregation, free of game types, so it can be checked offline.
    public sealed class GoodFlowAggregator
    {
        private readonly Dictionary<string, Dictionary<(string, GoodFlowRole), GoodFlowEntry>> _goods =
            new Dictionary<string, Dictionary<(string, GoodFlowRole), GoodFlowEntry>>(StringComparer.Ordinal);

        public void Clear() => _goods.Clear();

        public static GoodFlowRole? Classify(bool takes, bool gives)
        {
            if (takes && gives) return GoodFlowRole.Stores;
            if (takes) return GoodFlowRole.Consumes;
            if (gives) return GoodFlowRole.Supplies;
            return null;
        }

        public void Add(string goodId, string building, bool takes, bool gives, int stock, int capacity, int incoming)
        {
            if (string.IsNullOrEmpty(goodId)) throw new ArgumentException("Missing good id.", nameof(goodId));
            var role = Classify(takes, gives);
            if (role == null && stock <= 0) return;
            // Storage set to another good (or to none) has no capacity for this one: not counted.
            if (capacity <= 0 && stock <= 0 && incoming <= 0) return;
            if (!_goods.TryGetValue(goodId, out var entries))
            {
                entries = new Dictionary<(string, GoodFlowRole), GoodFlowEntry>();
                _goods.Add(goodId, entries);
            }
            // A building that neither takes nor gives but still holds stock is reported as storage.
            var key = (building ?? string.Empty, role ?? GoodFlowRole.Stores);
            if (!entries.TryGetValue(key, out var entry))
            {
                entry = new GoodFlowEntry { Building = key.Item1, Role = key.Item2 };
                entries.Add(key, entry);
            }
            entry.Buildings++;
            entry.Stock += Math.Max(0, stock);
            entry.Capacity += Math.Max(0, capacity);
            entry.Incoming += Math.Max(0, incoming);
        }

        public List<GoodFlowSummary> Build(Func<string, bool> includeGood)
        {
            var result = new List<GoodFlowSummary>();
            foreach (var pair in _goods)
            {
                if (includeGood != null && !includeGood(pair.Key)) continue;
                var summary = new GoodFlowSummary { GoodId = pair.Key };
                foreach (var entry in pair.Value.Values)
                {
                    summary.Entries.Add(entry);
                    summary.Stock += entry.Stock;
                    summary.Capacity += entry.Capacity;
                    summary.Incoming += entry.Incoming;
                    summary.MaxEntryStockOrCapacity = Math.Max(summary.MaxEntryStockOrCapacity, Math.Max(entry.Stock, entry.Capacity));
                }
                summary.Entries.Sort((a, b) =>
                {
                    int byRole = a.Role.CompareTo(b.Role);
                    if (byRole != 0) return byRole;
                    int byStock = b.Stock.CompareTo(a.Stock);
                    return byStock != 0 ? byStock : string.CompareOrdinal(a.Building, b.Building);
                });
                result.Add(summary);
            }
            result.Sort((a, b) => string.CompareOrdinal(a.GoodId, b.GoodId));
            return result;
        }

        // Matches what the player sees: the localized name. The internal id is used only when a good
        // has no name, so e.g. "log" does not match a good shown as "Troncos" in another language.
        public static bool MatchesFilter(string filter, string goodId, string displayName)
        {
            if (string.IsNullOrWhiteSpace(filter)) return true;
            var text = filter.Trim();
            var shown = string.IsNullOrEmpty(displayName) ? goodId : displayName;
            return shown != null && shown.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // Bar width in percent, clamped to [0, 100].
        public static float BarPercent(int value, int max)
        {
            if (max <= 0 || value <= 0) return 0f;
            return Math.Min(100f, 100f * value / max);
        }
    }
}
