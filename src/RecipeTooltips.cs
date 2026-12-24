using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Timberborn.BlueprintSystem;
using Timberborn.EntitySystem;
using Timberborn.Goods;
using Timberborn.GoodsUI;
using Timberborn.InventorySystemUI;
using Timberborn.Localization;
using Timberborn.TemplateCollectionSystem;
using Timberborn.TooltipSystem;
using Timberborn.Workshops;
using UnityEngine;
using UnityEngine.UIElements;

namespace TimberbornSettlementStats
{
    // Recipe tooltips on goods. Main thread only: the index is built on first use from a tooltip
    // getter or a UI factory postfix, both on the main thread. Errors disable the feature, logged once.
    internal sealed class RecipeTooltips
    {
        private readonly RecipeSpecService _recipes;
        private readonly ISpecService _specs;
        private readonly TemplateCollectionService _templates;
        private readonly ITooltipRegistrar _tooltips;
        private readonly IGoodService _goods;
        private readonly ILoc _loc;
        private readonly GoodItemFactory _goodItems;
        private readonly GoodDescriber _describer;
        private RecipeIndex _index;
        private bool _iconsFailed;
        private bool _failed;

        internal RecipeTooltips(RecipeSpecService recipes, ISpecService specs, ITooltipRegistrar tooltips, IGoodService goods, ILoc loc,
            GoodItemFactory goodItems, GoodDescriber describer, TemplateCollectionService templates)
        {
            _goodItems = goodItems;
            _describer = describer;
            _recipes = recipes;
            _specs = specs;
            _templates = templates;
            _tooltips = tooltips;
            _goods = goods;
            _loc = loc;
        }

        internal void Register(VisualElement element, string goodId)
        {
            if (!Features.On(Feature.RecipeTooltips)) return;
            if (_failed || element == null || string.IsNullOrEmpty(goodId)) return;
            Func<VisualElement> content = () => Content(goodId);
            try { _tooltips.Register(element, content); }
            catch (Exception e) { Fail(e); }
        }

        private string Text(string goodId)
        {
            try
            {
                var index = Index();
                return index == null ? string.Empty : index.Describe(goodId, GoodName,
                    _loc.T("SettlementStats.RecipesProducedBy"), _loc.T("SettlementStats.RecipesUsedBy"),
                    _loc.T("SettlementStats.RecipesNone"), _loc.T("SettlementStats.RecipesFuel"));
            }
            catch (Exception e) { Fail(e); return string.Empty; }
        }

        // Icon tooltip; falls back to the text version (once, logged) if building it fails.
        private VisualElement Content(string goodId)
        {
            if (!_iconsFailed && !_failed)
            {
                try { return Icons(goodId); }
                catch (Exception e)
                {
                    _iconsFailed = true;
                    Debug.LogWarning(SettlementStatsModStarter.LogPrefix + "Recipe icon tooltip failed; using text. " + e);
                }
            }
            var label = new Label(Text(goodId));
            label.style.whiteSpace = WhiteSpace.Normal;
            return label;
        }

        private VisualElement Icons(string goodId)
        {
            var index = Index();
            var root = new VisualElement();
            root.style.maxWidth = 640;
            if (index == null) return root;
            var produced = index.Producing(goodId);
            var used = index.Consuming(goodId);
            if (produced.Count == 0 && used.Count == 0)
            {
                root.Add(new Label(_loc.T("SettlementStats.RecipesNone")));
                return root;
            }
            Section(root, _loc.T("SettlementStats.RecipesProducedBy"), produced);
            Section(root, _loc.T("SettlementStats.RecipesUsedBy"), used);
            return root;
        }

        private const float GoodIconSize = 18f;
        private const float BuildingIconSize = 20f;

        // One header per building (icon + name, sorted by name) with that building's recipes under it.
        private void Section(VisualElement root, string title, IReadOnlyList<RecipeInfo> recipes)
        {
            if (recipes.Count == 0) return;
            var header = new Label(title);
            header.style.unityFontStyleAndWeight = FontStyle.Bold;
            header.style.marginTop = root.childCount > 0 ? 6 : 0;
            root.Add(header);
            var byBuilding = new SortedDictionary<string, (Sprite icon, List<RecipeInfo> recipes)>(StringComparer.CurrentCultureIgnoreCase);
            foreach (var recipe in recipes)
            {
                for (int i = 0; i < Math.Max(1, recipe.Buildings.Count); i++)
                {
                    var name = i < recipe.Buildings.Count ? recipe.Buildings[i] : "-";
                    var icon = i < recipe.BuildingIcons.Count ? recipe.BuildingIcons[i] as Sprite : null;
                    if (!byBuilding.TryGetValue(name, out var entry)) byBuilding.Add(name, entry = (icon, new List<RecipeInfo>()));
                    entry.recipes.Add(recipe);
                }
            }
            foreach (var pair in byBuilding)
            {
                var building = Row(3);
                if (pair.Value.icon != null) building.Add(Icon(pair.Value.icon, BuildingIconSize));
                building.Add(new Label(pair.Key));
                root.Add(building);
                foreach (var recipe in pair.Value.recipes) root.Add(RecipeRow(recipe));
            }
        }

        private static VisualElement Row(float marginTop)
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.marginTop = marginTop;
            return row;
        }

        private VisualElement RecipeRow(RecipeInfo recipe)
        {
            var row = Row(0);
            row.style.paddingLeft = BuildingIconSize + 4;
            var spec = (RecipeSpec)recipe.Spec;
            foreach (var good in spec.Ingredients) AddGood(row, good.Id, good.Amount);
            if (!string.IsNullOrEmpty(recipe.Fuel))
            {
                row.Add(new Label(recipe.CyclesFuelLasts > 1 ? $" + 1/{recipe.CyclesFuelLasts}" : " + 1"));
                row.Add(Icon(_describer.GetIcon(recipe.Fuel), GoodIconSize));
            }
            row.Add(new Label(" -> "));
            foreach (var good in spec.Products) AddGood(row, good.Id, good.Amount);
            if (spec.Products.Length == 0) row.Add(new Label(recipe.Name));
            row.Add(new Label("  " + recipe.CycleHours.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " h"));
            return row;
        }

        private void AddGood(VisualElement row, string goodId, int amount)
        {
            row.Add(new Label(" " + amount));
            row.Add(Icon(_describer.GetIcon(goodId), GoodIconSize));
        }

        private static Image Icon(Sprite sprite, float size)
        {
            var image = new Image { sprite = sprite };
            image.style.width = size;
            image.style.height = size;
            image.style.marginLeft = 1;
            image.style.marginRight = 1;
            return image;
        }

        private string GoodName(string goodId) => _goods.GetGoodOrNull(goodId)?.DisplayName?.Value ?? goodId;

        private IEnumerable<ManufactorySpec> Manufactories()
        {
            var templates = _templates?.AllTemplates ?? default;
            if (templates.IsDefaultOrEmpty) return _specs.GetSpecs<ManufactorySpec>();
            return templates.Where(b => b.HasSpec<ManufactorySpec>()).Select(b => b.GetSpec<ManufactorySpec>());
        }

        private RecipeIndex Index()
        {
            if (_index != null || _failed) return _index;
            // Buildings per recipe, from the blueprints of the current faction plus common ones
            // (TemplateCollectionService). Specs of every faction are loaded, so ISpecService alone
            // would also list the other faction's buildings; it is only the fallback.
            var buildings = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var icons = new Dictionary<string, Sprite>(StringComparer.Ordinal);
            foreach (var manufactory in Manufactories())
            {
                var label = manufactory.HasSpec<LabeledEntitySpec>() ? manufactory.GetSpec<LabeledEntitySpec>() : null;
                if (label == null) continue;
                var name = _loc.T(label.DisplayNameLocKey);
                if (!icons.ContainsKey(name)) icons[name] = BuildingIcon(label);
                foreach (var id in manufactory.ProductionRecipeIds)
                {
                    if (!buildings.TryGetValue(id, out var list)) buildings.Add(id, list = new List<string>());
                    if (!list.Contains(name)) list.Add(name);
                }
            }
            var index = new RecipeIndex();
            foreach (var spec in _recipes.GetRecipes())
            {
                var info = new RecipeInfo
                {
                    Name = _loc.T(spec.DisplayLocKey),
                    CycleHours = spec.CycleDurationInHours,
                    Fuel = spec.ConsumesFuel ? spec.Fuel : null,
                    CyclesFuelLasts = spec.CyclesFuelLasts,
                    Spec = spec,
                };
                foreach (var good in spec.Ingredients) info.Inputs.Add(new KeyValuePair<string, int>(good.Id, good.Amount));
                foreach (var good in spec.Products) info.Outputs.Add(new KeyValuePair<string, int>(good.Id, good.Amount));
                if (buildings.TryGetValue(spec.Id, out var names))
                {
                    info.Buildings.AddRange(names);
                    foreach (var name in names) info.BuildingIcons.Add(icons.TryGetValue(name, out var icon) ? icon : null);
                }
                // No building of this faction makes it: not available in this game.
                if (info.Buildings.Count == 0) continue;
                // Seen in game: recipes of the other faction use goods this game does not have (shown
                // as raw ids). A recipe with any unknown good is left out.
                if (!KnownGoods(info)) continue;
                index.Add(info);
            }
            Debug.Log(SettlementStatsModStarter.LogPrefix + $"Recipe index: {index.Count} recipes.");
            return _index = index;
        }

        // The icon asset loads lazily and may be missing in a mod blueprint: no icon then.
        private static Sprite BuildingIcon(LabeledEntitySpec label)
        {
            try { return label.Icon?.Asset; }
            catch (Exception) { return null; }
        }

        private bool KnownGoods(RecipeInfo info)
        {
            foreach (var good in info.Inputs) if (_goods.GetGoodOrNull(good.Key) == null) return false;
            foreach (var good in info.Outputs) if (_goods.GetGoodOrNull(good.Key) == null) return false;
            return info.Fuel == null || _goods.GetGoodOrNull(info.Fuel) != null;
        }

        private void Fail(Exception e)
        {
            if (_failed) return;
            _failed = true;
            Debug.LogWarning(SettlementStatsModStarter.LogPrefix + "Recipe tooltips disabled: " + e);
        }
    }

    // Building panels: every inventory row (manufactory inputs/outputs, stockpiles) is made here.
    [HarmonyPatch]
    internal static class InventoryRowTooltipPatch
    {
        private static MethodBase TargetMethod() => AccessTools.Method(typeof(InformationalRowsFactory), "CreateInformationalRow")
            ?? throw new MissingMethodException(nameof(InformationalRowsFactory), "CreateInformationalRow");

        private static void Postfix(StorableGood good, InformationalRow __result)
        {
            if (__result == null) return;
            SettlementStatsServices.Instance?.Recipes?.Register(__result.Root, good.GoodId);
        }
    }
}
