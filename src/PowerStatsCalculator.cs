using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace TimberbornSettlementStats
{
    // Plain data read from the game on the main thread. Units are the game's own:
    // power in hp, stored energy in hph (horsepower-hours).
    public sealed class NetworkSample
    {
        public int Id { get; set; }
        public int Supply { get; set; }
        public int Demand { get; set; }
        public int Charge { get; set; }
        public int Capacity { get; set; }
    }

    public sealed class BuildingSample
    {
        public int Network { get; set; }
        public string Building { get; set; }
        public string Group { get; set; }
        public bool IsGenerator { get; set; }
        public bool IsConsumer { get; set; }
        public bool IsBattery { get; set; }
        public int Input { get; set; }
        public int Output { get; set; }
        public int Charge { get; set; }
        public int Capacity { get; set; }
        // The game object to select (a MechanicalNode); opaque here, so tests need no game.
        public object Entity { get; set; }
        public string District { get; set; }
    }

    public sealed class PowerLine
    {
        public string Name { get; set; }
        public int Buildings { get; set; }
        // Buildings drawing (or giving) power right now; paused or unfinished ones count 0.
        public int Active { get; set; }
        public int Power { get; set; }
        // The buildings in this line, largest power first, so a player can check the grouping.
        public List<BuildingSample> Members { get; } = new List<BuildingSample>();
    }

    public sealed class NetworkSummary
    {
        public int Id { get; set; }
        public string Label { get; set; }
        public int Supply { get; set; }
        public int Demand { get; set; }
        public int Charge { get; set; }
        public int Capacity { get; set; }
        public int Batteries { get; set; }
        public int Surplus => Supply - Demand;
        // Same formula as MechanicalGraph.PowerEfficiency, without the per-tick battery cap.
        public float Satisfaction => Demand <= 0 ? 1f : Math.Min(1f, (Supply + (Charge > 0 ? Demand - Supply : 0)) / (float)Demand);
        public float? HoursUntilEmpty => PowerStatsCalculator.HoursUntilEmpty(Supply, Demand, Charge);
        public float? HoursUntilFull => PowerStatsCalculator.HoursUntilFull(Supply, Demand, Charge, Capacity);
    }

    public sealed class PowerReport
    {
        public NetworkSummary Total { get; set; }
        public List<NetworkSummary> Networks { get; } = new List<NetworkSummary>();
        public List<PowerLine> DemandByBuilding { get; } = new List<PowerLine>();
        public List<PowerLine> DemandByGroup { get; } = new List<PowerLine>();
        public List<PowerLine> SupplyByBuilding { get; } = new List<PowerLine>();
        public List<PowerLine> StorageByBuilding { get; } = new List<PowerLine>();
        // Earliest moment a discharging network runs out (networks do not share power).
        public float? FirstEmptyHours { get; set; }
        public int FirstEmptyNetwork { get; set; }
    }

    public static class PowerStatsCalculator
    {
        public const string OtherGroup = "Other";
        public const string ScienceGroupId = "Science";
        public const string BotManufacturing = "Bot Manufacturing";

        // The game's Science toolbar group also holds the bot buildings (Bot Assembler, Bot Part
        // Factory, Charging Station, Grease Factory, ...). Only buildings whose recipes produce
        // science points stay in Science; the rest of that group is shown as Bot Manufacturing.
        public static string TypeFor(string toolGroupId, string groupName, bool producesScience) =>
            toolGroupId == ScienceGroupId && !producesScience ? BotManufacturing : groupName;

        // BatteryService moves surplus * FixedDeltaTimeInHours into batteries each tick and takes
        // deficit * FixedDeltaTimeInHours out, so hph / hp = hours at the current rate.
        public static float? HoursUntilEmpty(int supply, int demand, int charge) =>
            demand > supply && charge > 0 ? charge / (float)(demand - supply) : (float?)null;

        public static float? HoursUntilFull(int supply, int demand, int charge, int capacity) =>
            supply > demand && capacity > charge ? (capacity - charge) / (float)(supply - demand) : (float?)null;

        // network == null: every network. Otherwise only that network's buildings.
        public static PowerReport Build(IList<NetworkSample> networks, IList<BuildingSample> buildings, int? network)
        {
            if (networks == null) throw new ArgumentNullException(nameof(networks));
            if (buildings == null) throw new ArgumentNullException(nameof(buildings));
            var report = new PowerReport();
            foreach (var n in networks)
            {
                var summary = new NetworkSummary
                {
                    Id = n.Id, Supply = n.Supply, Demand = n.Demand, Charge = n.Charge, Capacity = n.Capacity,
                    Batteries = buildings.Count(b => b.Network == n.Id && b.IsBattery),
                    Label = NetworkLabel(n.Id, buildings),
                };
                report.Networks.Add(summary);
                var empty = summary.HoursUntilEmpty;
                if (empty.HasValue && (!report.FirstEmptyHours.HasValue || empty < report.FirstEmptyHours))
                {
                    report.FirstEmptyHours = empty;
                    report.FirstEmptyNetwork = n.Id;
                }
            }
            var scoped = network.HasValue ? report.Networks.Where(s => s.Id == network.Value).ToList() : report.Networks;
            report.Total = new NetworkSummary
            {
                Id = network ?? 0,
                Label = network.HasValue && scoped.Count == 1 ? scoped[0].Label : "All networks",
                Supply = scoped.Sum(s => s.Supply),
                Demand = scoped.Sum(s => s.Demand),
                Charge = scoped.Sum(s => s.Charge),
                Capacity = scoped.Sum(s => s.Capacity),
                Batteries = scoped.Sum(s => s.Batteries),
            };
            var inScope = buildings.Where(b => !network.HasValue || b.Network == network.Value).ToList();
            report.DemandByBuilding.AddRange(Group(inScope.Where(b => b.IsConsumer), b => b.Building, b => b.Input));
            report.DemandByGroup.AddRange(Group(inScope.Where(b => b.IsConsumer), b => string.IsNullOrEmpty(b.Group) ? OtherGroup : b.Group, b => b.Input));
            report.SupplyByBuilding.AddRange(Group(inScope.Where(b => b.IsGenerator), b => b.Building, b => b.Output));
            report.StorageByBuilding.AddRange(Group(inScope.Where(b => b.IsBattery), b => b.Building, b => b.Charge));
            return report;
        }

        // Largest power first; ties by name, so the order is stable between refreshes.
        private static IEnumerable<PowerLine> Group(IEnumerable<BuildingSample> buildings, Func<BuildingSample, string> key, Func<BuildingSample, int> power) =>
            buildings.GroupBy(b => key(b) ?? "?", StringComparer.Ordinal)
                .Select(g =>
                {
                    var line = new PowerLine { Name = g.Key, Buildings = g.Count(), Active = g.Count(b => power(b) > 0), Power = g.Sum(power) };
                    line.Members.AddRange(g.OrderByDescending(power).ThenBy(b => b.Building, StringComparer.Ordinal).ThenBy(b => b.District, StringComparer.Ordinal));
                    return line;
                })
                .OrderByDescending(l => l.Power).ThenBy(l => l.Name, StringComparer.Ordinal);

        // "#2 Water Wheel": the network's largest generator type, so a player can find it on the map.
        private static string NetworkLabel(int id, IList<BuildingSample> buildings)
        {
            var main = buildings.Where(b => b.Network == id && b.IsGenerator)
                .GroupBy(b => b.Building ?? "?", StringComparer.Ordinal)
                .OrderByDescending(g => g.Sum(b => b.Output)).ThenByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
                .FirstOrDefault();
            if (main == null)
            {
                main = buildings.Where(b => b.Network == id && b.IsConsumer).GroupBy(b => b.Building ?? "?", StringComparer.Ordinal)
                    .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).FirstOrDefault();
            }
            return main == null ? "#" + id : "#" + id + " " + main.Key;
        }

        // 0.4 h -> "<1 h", 5 h -> "5 h", 30 h (24 h days) -> "1 d 6 h", 400 h -> "2 wk 2 d".
        // Weeks are 7 game days (Timberborn itself has no weeks).
        public static string FormatDuration(float hours, float hoursPerDay)
        {
            if (hoursPerDay <= 0) throw new ArgumentOutOfRangeException(nameof(hoursPerDay));
            if (float.IsNaN(hours) || hours < 0) return "?";
            if (hours < 1f) return "<1 h";
            if (hours < hoursPerDay) return ((int)hours).ToString(CultureInfo.InvariantCulture) + " h";
            int days = (int)(hours / hoursPerDay);
            int rest = (int)(hours - days * hoursPerDay);
            if (days < 7) return days + " d" + (rest > 0 ? " " + rest + " h" : string.Empty);
            int weeks = days / 7;
            days %= 7;
            return weeks + " wk" + (days > 0 ? " " + days + " d" : string.Empty);
        }

        public static string Status(NetworkSummary s, float hoursPerDay)
        {
            if (s.Supply == 0 && s.Demand == 0 && s.Capacity == 0) return "idle";
            if (s.HoursUntilEmpty.HasValue) return "batteries empty in " + FormatDuration(s.HoursUntilEmpty.Value, hoursPerDay);
            if (s.Demand > s.Supply) return "underpowered: " + Math.Round(s.Satisfaction * 100) + "% of demand met";
            if (s.HoursUntilFull.HasValue) return "batteries full in " + FormatDuration(s.HoursUntilFull.Value, hoursPerDay);
            if (s.Capacity > 0) return s.Surplus > 0 ? "batteries full" : "balanced, batteries hold";
            return s.Surplus > 0 ? "surplus, no batteries" : "balanced";
        }

        public static string Signed(int value) => value > 0 ? "+" + value : value.ToString(CultureInfo.InvariantCulture);

        public static float Percent(int part, int whole) => whole <= 0 ? 0f : Math.Min(100f, Math.Max(0f, part * 100f / whole));

        // Everything that is drawn; a refresh redraws only when this changes.
        public static string Signature(PowerReport r, float hoursPerDay)
        {
            var sb = new StringBuilder();
            void Line(PowerLine l) => sb.Append(l.Name).Append(',').Append(l.Buildings).Append(',').Append(l.Active).Append(',').Append(l.Power).Append(';');
            void Net(NetworkSummary n) => sb.Append(n.Label).Append(',').Append(n.Supply).Append(',').Append(n.Demand).Append(',')
                .Append(n.Charge).Append(',').Append(n.Capacity).Append(',').Append(Status(n, hoursPerDay)).Append('|');
            Net(r.Total);
            foreach (var n in r.Networks) Net(n);
            foreach (var list in new[] { r.DemandByGroup, r.DemandByBuilding, r.SupplyByBuilding, r.StorageByBuilding })
            {
                foreach (var l in list) Line(l);
                sb.Append('#');
            }
            return sb.ToString();
        }
    }
}
