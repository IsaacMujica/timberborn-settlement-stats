using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace TimberbornAutomationOrganizer
{
    // Plain data read from the game on the main thread. Game objects are kept as opaque
    // objects so the grouping and move planning can be tested without the game.
    public sealed class AutomationSample
    {
        public int Id { get; set; }
        // The player-visible automation name (NamedEntity), e.g. "Logs low".
        public string Name { get; set; }
        // The building type (LabeledEntity), e.g. "Resource Counter".
        public string Type { get; set; }
        // Category from the transmitter itself; null for logic that takes it from its inputs.
        public string BaseCategory { get; set; }
        public bool Finished { get; set; } = true;
        // Ids of the automations wired into this one (relay, memory, timer inputs).
        public List<int> Inputs { get; } = new List<int>();
        public List<LinkSample> Links { get; } = new List<LinkSample>();
        public object Entity { get; set; }
    }

    // One output connection of an automation: a building (or another automation) that uses it.
    public sealed class LinkSample
    {
        public string Building { get; set; }
        public string District { get; set; }
        // The automation's own name when the receiver is an automation (shown instead of its type).
        public string Name { get; set; }
        // Set when the receiver is itself an automation (a logic input), not a building.
        public int? ReceiverAutomation { get; set; }
        // Selection key: the game's AutomatorConnection.
        public object Key { get; set; }
        public object Entity { get; set; }
    }

    public sealed class BuildingCount
    {
        public string Name { get; set; }
        public int Count { get; set; }
    }

    public sealed class AutomationLine
    {
        public AutomationSample Sample { get; set; }
        public string Category { get; set; }
        public List<BuildingCount> BuildingTypes { get; } = new List<BuildingCount>();
        // Panel tags: its own category, or for logic each category feeding it (Logic if none).
        public List<string> Tags { get; } = new List<string>();
        public List<LinkSample> Links { get; } = new List<LinkSample>();
    }

    public sealed class CategoryGroup
    {
        public string Name { get; set; }
        public List<AutomationLine> Automations { get; } = new List<AutomationLine>();
        public int Buildings => Automations.Sum(a => a.Links.Count);
    }

    public sealed class MoveStep
    {
        public AutomationSample From { get; set; }
        public LinkSample Link { get; set; }
    }

    public sealed class MovePlan
    {
        public AutomationSample Destination { get; set; }
        public List<MoveStep> Steps { get; } = new List<MoveStep>();
        public int AlreadyThere { get; set; }
        public int WouldLoop { get; set; }
    }

    public enum AutomationSort
    {
        Name,
        // Connection count; ascending puts "not used" (0) first.
        Usage,
    }

    public static class AutomationModel
    {
        public const string Logic = "Logic";
        public const string MixedLogic = "Logic (mixed inputs)";
        public const string Other = "Other";

        // Category of a transmitter by its kind (the game component it carries). goodGroup is
        // the display name of the counted good's group, for resource counters.
        public static string CategoryForKind(string kind, string goodGroup)
        {
            switch (kind)
            {
                case "ResourceCounter": return string.IsNullOrEmpty(goodGroup) ? "Resources" : goodGroup;
                case "DepthSensor":
                case "FlowSensor": return "Water";
                case "ContaminationSensor": return "Badwater";
                case "PowerMeter": return "Power";
                case "PopulationCounter": return "Population";
                case "ScienceCounter": return "Science";
                case "WeatherStation": return "Weather";
                case "Chronometer": return "Time";
                case "Lever": return "Levers";
                // Logic and timers take the category of what feeds them (see Build).
                case "Relay":
                case "Memory":
                case "Timer": return null;
                default: return Other;
            }
        }

        // "Depth Sensor 2" before "Depth Sensor 10": digit runs compare as numbers.
        public static readonly IComparer<string> Natural = Comparer<string>.Create(CompareNatural);

        public static int CompareNatural(string a, string b)
        {
            if (a == null || b == null) return a == null ? (b == null ? 0 : -1) : 1;
            int i = 0, j = 0;
            while (i < a.Length && j < b.Length)
            {
                if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
                {
                    int si = i, sj = j;
                    while (i < a.Length && char.IsDigit(a[i])) i++;
                    while (j < b.Length && char.IsDigit(b[j])) j++;
                    var na = a.Substring(si, i - si).TrimStart('0');
                    var nb = b.Substring(sj, j - sj).TrimStart('0');
                    int c = na.Length != nb.Length ? na.Length.CompareTo(nb.Length) : string.CompareOrdinal(na, nb);
                    if (c != 0) return c;
                }
                else
                {
                    int c = string.Compare(a[i].ToString(), b[j].ToString(), StringComparison.CurrentCultureIgnoreCase);
                    if (c != 0) return c;
                    i++; j++;
                }
            }
            return (a.Length - i).CompareTo(b.Length - j);
        }

        public static List<CategoryGroup> Build(List<AutomationSample> samples, AutomationSort sort, bool descending)
        {
            if (samples == null) throw new ArgumentNullException(nameof(samples));
            var byId = samples.ToDictionary(s => s.Id);
            var groups = new Dictionary<string, CategoryGroup>(StringComparer.Ordinal);
            foreach (var s in samples)
            {
                var sources = Sources(s, byId);
                var line = new AutomationLine { Sample = s, Category = sources.Count == 1 ? sources[0] : sources.Count > 1 ? MixedLogic : Logic };
                line.Tags.AddRange(sources.Count > 0 ? sources : new List<string> { Logic });
                line.Links.AddRange(s.Links
                    .OrderBy(l => l.ReceiverAutomation.HasValue)
                    .ThenBy(l => l.Building, Natural)
                    .ThenBy(l => l.Name, Natural).ThenBy(l => l.District, Natural));
                line.BuildingTypes.AddRange(s.Links
                    .GroupBy(l => l.Building ?? "?")
                    .Select(g => new BuildingCount { Name = g.Key, Count = g.Count() })
                    .OrderByDescending(b => b.Count).ThenBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase));
                if (!groups.TryGetValue(line.Category, out var group))
                    groups.Add(line.Category, group = new CategoryGroup { Name = line.Category });
                group.Automations.Add(line);
            }
            foreach (var g in groups.Values)
                g.Automations.Sort((a, b) =>
                {
                    int sign = descending ? -1 : 1;
                    int c = sort == AutomationSort.Usage ? sign * a.Links.Count.CompareTo(b.Links.Count) : sign * Natural.Compare(a.Sample.Name, b.Sample.Name);
                    // Equal usage: name A to Z, whatever the direction.
                    if (c == 0) c = Natural.Compare(a.Sample.Name, b.Sample.Name);
                    return c != 0 ? c : a.Sample.Id.CompareTo(b.Sample.Id);
                });
            // Named categories first (alphabetical), then logic, then Other.
            return groups.Values.OrderBy(g => Rank(g.Name)).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private static int Rank(string category) =>
            category == Other ? 3 : category == MixedLogic ? 2 : category == Logic ? 1 : 0;

        // Logic takes the category of the sensors upstream of it when they all agree. A depth-first
        // walk with a visited set, so loops of relays terminate.
        private static List<string> Sources(AutomationSample s, Dictionary<int, AutomationSample> byId)
        {
            if (!string.IsNullOrEmpty(s.BaseCategory)) return new List<string> { s.BaseCategory };
            var found = new HashSet<string>(StringComparer.Ordinal);
            var seen = new HashSet<int> { s.Id };
            var stack = new Stack<int>(s.Inputs);
            while (stack.Count > 0)
            {
                var id = stack.Pop();
                if (!seen.Add(id) || !byId.TryGetValue(id, out var source)) continue;
                if (!string.IsNullOrEmpty(source.BaseCategory)) found.Add(source.BaseCategory);
                else foreach (var input in source.Inputs) stack.Push(input);
            }
            return found.OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        // Plans moving the selected links (by Key) to the destination. Skips links already on the
        // destination and logic links whose move would wire an automation into itself (a loop).
        public static MovePlan PlanMove(List<AutomationSample> samples, ICollection<object> selectedKeys, int destination)
        {
            if (samples == null) throw new ArgumentNullException(nameof(samples));
            if (selectedKeys == null) throw new ArgumentNullException(nameof(selectedKeys));
            var byId = samples.ToDictionary(s => s.Id);
            if (!byId.TryGetValue(destination, out var dest)) throw new ArgumentException("Unknown destination automation " + destination);
            var plan = new MovePlan { Destination = dest };
            foreach (var s in samples)
            {
                foreach (var link in s.Links)
                {
                    if (link.Key == null || !selectedKeys.Contains(link.Key)) continue;
                    if (s.Id == destination) { plan.AlreadyThere++; continue; }
                    if (link.ReceiverAutomation is int receiver && (receiver == destination || Feeds(byId, receiver, destination)))
                    {
                        plan.WouldLoop++;
                        continue;
                    }
                    plan.Steps.Add(new MoveStep { From = s, Link = link });
                }
            }
            return plan;
        }

        // True when automation `from` (directly or through other automations) feeds `to`.
        private static bool Feeds(Dictionary<int, AutomationSample> byId, int from, int to)
        {
            var seen = new HashSet<int>();
            var stack = new Stack<int>();
            stack.Push(from);
            while (stack.Count > 0)
            {
                var id = stack.Pop();
                if (!seen.Add(id) || !byId.TryGetValue(id, out var s)) continue;
                foreach (var l in s.Links)
                {
                    if (l.ReceiverAutomation is int next)
                    {
                        if (next == to) return true;
                        stack.Push(next);
                    }
                }
            }
            return false;
        }

        public static string Describe(MovePlan plan)
        {
            var sb = new StringBuilder();
            sb.Append("Move ").Append(plan.Steps.Count).Append(plan.Steps.Count == 1 ? " connection" : " connections")
              .Append(" to \"").Append(plan.Destination.Name).Append("\"?");
            foreach (var from in plan.Steps.GroupBy(s => s.From).OrderBy(g => g.Key.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                sb.Append("\n  from \"").Append(from.Key.Name).Append("\": ");
                sb.Append(string.Join(", ", from.GroupBy(s => s.Link.Building ?? "?")
                    .OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
                    .Select(g => g.Count() == 1 ? g.Key : g.Key + " ×" + g.Count())));
            }
            if (plan.AlreadyThere > 0) sb.Append("\nSkipped ").Append(plan.AlreadyThere).Append(" already using it.");
            if (plan.WouldLoop > 0) sb.Append("\nSkipped ").Append(plan.WouldLoop).Append(" that would wire an automation into itself.");
            sb.Append("\nThe game is not saved.");
            return sb.ToString();
        }

        public static string Uses(AutomationLine line, int max = 4)
        {
            if (line.BuildingTypes.Count == 0) return "not used";
            var parts = line.BuildingTypes.Take(max).Select(b => b.Name + " ×" + b.Count).ToList();
            if (line.BuildingTypes.Count > max) parts.Add("+" + (line.BuildingTypes.Count - max) + " more types");
            return string.Join(", ", parts);
        }

        // Changes whenever the drawn text would change; keeps redraws to real changes.
        public static string Signature(List<CategoryGroup> groups, ICollection<int> expanded, ICollection<object> selected)
        {
            var sb = new StringBuilder();
            foreach (var g in groups)
            {
                sb.Append('#').Append(g.Name);
                foreach (var a in g.Automations)
                {
                    sb.Append('|').Append(a.Sample.Id).Append(',').Append(a.Sample.Name).Append(',').Append(a.Sample.Finished).Append(',').Append(Uses(a));
                    if (!expanded.Contains(a.Sample.Id)) continue;
                    foreach (var l in a.Links) sb.Append(';').Append(l.Building).Append(',').Append(l.District).Append(',').Append(selected.Contains(l.Key));
                }
            }
            return sb.ToString();
        }
    }
}
