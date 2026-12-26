using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Timberborn.Goods;
using Timberborn.GoodsSampling;
using UnityEngine.UIElements;

namespace TimberbornSettlementStats
{
    // Goods-tab filter: game glue around GoodFilterBook. Main thread only: every entry point is a
    // UI callback or a postfix on UI factory code that the game runs on the main thread.
    internal static class GoodStatisticsFilter
    {
        private static readonly GoodFilterBook<VisualElement> Book = new GoodFilterBook<VisualElement>();
        private static readonly Action<VisualElement, bool> SetVisible =
            (element, visible) => element.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
        // while Better Statistics filters this tab, every item and group shown.
        private static readonly Action<VisualElement, bool> ShowAll = (element, _) => element.style.display = DisplayStyle.Flex;

        internal static string Text => Book.Text;
        internal static bool HideIdle => Book.HideIdle;
        internal static bool IsGroupHidden(string groupId) => Book.IsGroupHidden(groupId);

        internal static void SetText(string text) { Book.SetText(text); Apply(); }
        internal static void SetHideIdle(bool value) { Book.SetHideIdle(value); Apply(); }
        internal static void SelectGroup(string groupId) { Book.SelectGroup(groupId); Apply(); }
        internal static void Reset() => Book.ResetAll();

        // GetHeader runs at the start of every content rebuild, before the row groups are created.
        internal static void BeginRebuild()
        {
            Book.ClearElements();
            GroupCollapse.BeginScope(GoodsScope);
        }

        internal const string GoodsScope = "goods";

        internal static void RegisterItem(GoodSampleHistory history, VisualElement root)
        {
            if (history == null || root == null) return;
            var good = SettlementStatsServices.Instance?.Goods.GetGoodOrNull(history.GoodId);
            // The game adds the item to its group's "Items" container only after this factory returns;
            // the container is read again at apply time (every group was hidden).
            Book.AddItem(root, root.parent, history.GoodId, good?.GoodGroupId, good?.PluralDisplayName?.Value, () => IsIdle(history));
            // The bar chart has the game's own tooltip; the recipe tooltip goes on the good icon.
            SettlementStatsServices.Instance?.Recipes?.Register(root.Q<UnityEngine.UIElements.Image>("GoodIcon"), history.GoodId);
        }

        internal static void RegisterGroup(GoodGroupSpec spec, VisualElement root)
        {
            if (spec == null || root == null) return;
            var items = root.Q<VisualElement>("Items");
            Book.AddGroup(root, items, spec.Id);
            if (items != null)
            {
                var key = "goods:" + spec.Id;
                Action collapse = () => items.style.display = GroupCollapse.Active && GroupCollapse.Book.IsCollapsed(key) ? DisplayStyle.None : DisplayStyle.Flex;
                GroupCollapse.Register(GoodsScope, key, root, collapse);
                collapse();
            }
            Apply();
        }

        internal static Action<int, int> CountChanged;

        internal static void Apply()
        {
            long perf = Perf.Start();
            Book.Apply(FilterHandoff.On ? ShowAll : SetVisible, OwnerOf);
            Perf.Stop("goods.filter", perf);
            CountChanged?.Invoke(Book.VisibleItemCount, Book.ItemCount);
        }

        internal static void ResetFilters() { Book.ResetFilters(); Apply(); }

        private static readonly Func<VisualElement, object> OwnerOf = element => element.parent;

        private static bool IsIdle(GoodSampleHistory history)
        {
            var samples = history.GoodSamples;
            if (samples.Count == 0) return true;
            var last = samples[samples.Count - 1];
            return last.Stock == 0 && last.Production == 0 && last.Consumption == 0;
        }
    }

    // The stock goods-statistics types are internal, so patches resolve them by name and read
    // their public Root property by reflection. A missing target fails PatchAll (logged in ModStarter).
    internal static class StockTypes
    {
        private const string Namespace = "Timberborn.GoodStatisticsBatchControl.";

        internal static MethodBase Method(string type, string method)
        {
            var target = AccessTools.TypeByName(Namespace + type)
                ?? throw new MissingMemberException(Namespace + type);
            return AccessTools.Method(target, method)
                ?? throw new MissingMethodException(Namespace + type, method);
        }

        internal static VisualElement Root(object instance)
        {
            if (instance == null) return null;
            return AccessTools.Property(instance.GetType(), "Root")?.GetValue(instance) as VisualElement;
        }
    }

    [HarmonyPatch]
    internal static class GoodStatisticsItemPatch
    {
        private static MethodBase TargetMethod() => StockTypes.Method("GoodStatisticsBatchControlItemFactory", "Create");

        private static void Postfix(GoodSampleHistory goodSampleHistory, object __result)
        {
            GoodStatisticsFilter.RegisterItem(goodSampleHistory, StockTypes.Root(__result));
        }
    }

    [HarmonyPatch]
    internal static class GoodStatisticsGroupPatch
    {
        private static MethodBase TargetMethod() => StockTypes.Method("GoodStatisticsGroupFactory", "Create");

        private static void Postfix(GoodGroupSpec goodGroupSpec, object __result)
        {
            GoodStatisticsFilter.RegisterGroup(goodGroupSpec, StockTypes.Root(__result));
        }
    }

    [HarmonyPatch]
    internal static class GoodStatisticsHeaderPatch
    {
        private static MethodBase TargetMethod() => StockTypes.Method("GoodStatisticsBatchControlTab", "GetHeader");

        private static void Postfix(VisualElement __result)
        {
            var services = SettlementStatsServices.Instance;
            FilterHandoff.Read();
            GoodStatisticsFilter.BeginRebuild();
            if (__result == null || services == null || !Features.On(Feature.GoodsFilter)) return;
            __result.Add(FilterHandoff.Track(services.CreateGoodStatisticsFilterBar()));
        }
    }
}
