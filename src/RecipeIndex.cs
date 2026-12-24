using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace TimberbornSettlementStats
{
    public sealed class RecipeInfo
    {
        public string Name;
        public float CycleHours;
        public List<string> Buildings = new List<string>();
        public List<KeyValuePair<string, int>> Inputs = new List<KeyValuePair<string, int>>();
        public List<KeyValuePair<string, int>> Outputs = new List<KeyValuePair<string, int>>();
        public string Fuel;
        public int CyclesFuelLasts;
        // Game objects for the icon tooltip (the recipe spec, one icon per building); opaque here.
        public object Spec;
        public List<object> BuildingIcons = new List<object>();
    }

    // Recipes by the goods they make and use. Plain data, checked offline; built once on the main thread.
    public sealed class RecipeIndex
    {
        private readonly Dictionary<string, List<RecipeInfo>> _producing = new Dictionary<string, List<RecipeInfo>>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<RecipeInfo>> _consuming = new Dictionary<string, List<RecipeInfo>>(StringComparer.Ordinal);

        public int Count { get; private set; }

        public void Add(RecipeInfo recipe)
        {
            if (recipe == null) throw new ArgumentNullException(nameof(recipe));
            Count++;
            foreach (var output in recipe.Outputs) Link(_producing, output.Key, recipe);
            foreach (var input in recipe.Inputs) Link(_consuming, input.Key, recipe);
            if (!string.IsNullOrEmpty(recipe.Fuel)) Link(_consuming, recipe.Fuel, recipe);
        }

        private static void Link(Dictionary<string, List<RecipeInfo>> map, string goodId, RecipeInfo recipe)
        {
            if (string.IsNullOrEmpty(goodId)) return;
            if (!map.TryGetValue(goodId, out var list)) map.Add(goodId, list = new List<RecipeInfo>());
            if (!list.Contains(recipe)) list.Add(recipe);
        }

        public IReadOnlyList<RecipeInfo> Producing(string goodId) => Get(_producing, goodId);
        public IReadOnlyList<RecipeInfo> Consuming(string goodId) => Get(_consuming, goodId);

        private static IReadOnlyList<RecipeInfo> Get(Dictionary<string, List<RecipeInfo>> map, string goodId) =>
            goodId != null && map.TryGetValue(goodId, out var list) ? (IReadOnlyList<RecipeInfo>)list : Array.Empty<RecipeInfo>();

        // Tooltip text: "Produced by" and "Used by" sections, one line per recipe.
        public string Describe(string goodId, Func<string, string> goodName, string producedBy, string usedBy, string none, string fuel)
        {
            var produced = Producing(goodId);
            var used = Consuming(goodId);
            if (produced.Count == 0 && used.Count == 0) return none;
            var sb = new StringBuilder();
            Section(sb, producedBy, produced, goodName, fuel);
            Section(sb, usedBy, used, goodName, fuel);
            return sb.ToString().TrimEnd();
        }

        private static void Section(StringBuilder sb, string title, IReadOnlyList<RecipeInfo> recipes, Func<string, string> goodName, string fuel)
        {
            if (recipes.Count == 0) return;
            sb.Append(title).Append('\n');
            foreach (var r in recipes)
            {
                sb.Append("  ");
                if (r.Buildings.Count > 0) sb.Append(string.Join(", ", r.Buildings)).Append(": ");
                Goods(sb, r.Inputs, goodName);
                if (!string.IsNullOrEmpty(r.Fuel))
                {
                    if (r.Inputs.Count > 0) sb.Append(" + ");
                    sb.Append(fuel).Append(' ').Append(goodName(r.Fuel));
                    if (r.CyclesFuelLasts > 1) sb.Append(" (1/").Append(r.CyclesFuelLasts).Append(')');
                }
                sb.Append(" -> ");
                Goods(sb, r.Outputs, goodName);
                if (r.Outputs.Count == 0) sb.Append(r.Name);
                sb.Append(" (").Append(r.CycleHours.ToString("0.##", CultureInfo.InvariantCulture)).Append(" h)\n");
            }
        }

        private static void Goods(StringBuilder sb, List<KeyValuePair<string, int>> goods, Func<string, string> goodName)
        {
            if (goods.Count == 0) { sb.Append('-'); return; }
            for (int i = 0; i < goods.Count; i++)
            {
                if (i > 0) sb.Append(" + ");
                sb.Append(goods[i].Value).Append(' ').Append(goodName(goods[i].Key));
            }
        }
    }
}
