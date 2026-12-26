// Copy this one file into your mod to add things to Better Statistics without needing it to be installed.
// Every call does nothing when the player doesn't have it. No reference, no RequiredMods entry.
// Free to use and change (MIT). Change the namespace to your own.
//
//    public void Load()   // a game-context singleton of yours
//    {
//        BetterStatisticsLink.AddFilter("MyMod.Paused", "Paused", "Only paused buildings",
//            entity => entity.GetComponent<PausableBuilding>()?.Paused == true);
//    }
//
// What each section is, and what `tabs` receives: see the modder guide of Better Statistics.
using System;
using System.Linq;
using System.Reflection;
using Timberborn.EntitySystem;
using UnityEngine;
using UnityEngine.UIElements;

namespace TimberbornSettlementStats
{
    internal static class BetterStatisticsLink
    {
        private static readonly Type Api = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(assembly => assembly.GetName().Name == "TimberbornBetterStatistics")?.GetType("TimberbornBetterStatistics.Statistics");

        internal static bool Installed => Api != null;

        // 0 when it is not installed.
        internal static int Version => Api == null ? 0 : (int)Api.GetField("ApiVersion").GetValue(null);

        internal static void AddFilter(string id, string text, string tooltip, Func<EntityComponent, bool> keep, Func<string, bool> tabs = null, int order = 100) =>
            Call(nameof(AddFilter), id, text, tooltip, keep, tabs, order);

        internal static void AddFilterItem(string id, Func<VisualElement> create, Func<EntityComponent, bool> keep = null, Func<string, bool> tabs = null, int order = 100) =>
            Call(nameof(AddFilterItem), id, create, keep, tabs, order);

        // Needs Version 2.
        internal static void AddFilterSet(string id, string name, Func<string, bool> tabs, Func<string, VisualElement> create, Action<bool> turn, int order = 100) =>
            Call(nameof(AddFilterSet), id, name, tabs, create, turn, order);

        internal static void AddSorter(string id, string text, Func<EntityComponent, IComparable> key, Func<string, bool> tabs = null, int order = 100) =>
            Call(nameof(AddSorter), id, text, key, tabs, order);

        internal static void AddRowDetail(string id, Func<EntityComponent, VisualElement> create, Action<EntityComponent, VisualElement> update = null, Func<string, bool> tabs = null, int order = 100) =>
            Call(nameof(AddRowDetail), id, create, update, tabs, order);

        internal static void AddTopButton(string id, string text, Sprite icon, string tooltip, Action click, int order = 100) =>
            Call(nameof(AddTopButton), id, text, icon, tooltip, click, order);

        internal static void AddTitleItem(string id, Func<VisualElement> create, Func<string, bool> tabs = null, int order = 100) =>
            Call(nameof(AddTitleItem), id, create, tabs, order);

        internal static void AddAboveList(string id, Func<VisualElement> create, Func<string, bool> tabs = null, int order = 100) =>
            Call(nameof(AddAboveList), id, create, tabs, order);

        internal static void AddBelowList(string id, Func<VisualElement> create, Func<string, bool> tabs = null, int order = 100) =>
            Call(nameof(AddBelowList), id, create, tabs, order);

        internal static void Remove(string id) => Call(nameof(Remove), id);

        internal static void Refresh() => Call(nameof(Refresh));

        // True when Better Statistics is there and its window works in this game (from PostLoad on). Needs Version 2.
        internal static bool IsReady => Version >= 2 && Read<bool>(nameof(IsReady));

        // True while the search, filters and sorting of Better Statistics are in use on the game's tabs.
        internal static bool FiltersOn => Version >= 2 && Read<bool>(nameof(FiltersOn));

        internal static string CurrentTab => Read<string>(nameof(CurrentTab));
        internal static bool IsOnRight => Read<bool>(nameof(IsOnRight));
        internal static Color BackgroundColor => Read<Color>(nameof(BackgroundColor));
        internal static Color TitleColor => Read<Color>(nameof(TitleColor));
        internal static Color BorderColor => Read<Color>(nameof(BorderColor));

        // Take your listener off again in Unload().
        internal static event Action ColorsChanged
        {
            add => Api?.GetEvent(nameof(ColorsChanged)).AddEventHandler(null, value);
            remove => Api?.GetEvent(nameof(ColorsChanged)).RemoveEventHandler(null, value);
        }

        internal static event Action SideChanged
        {
            add => Api?.GetEvent(nameof(SideChanged)).AddEventHandler(null, value);
            remove => Api?.GetEvent(nameof(SideChanged)).RemoveEventHandler(null, value);
        }

        private static void Call(string method, params object[] arguments)
        {
            if (Api == null) return;
            try { Api.GetMethod(method, BindingFlags.Public | BindingFlags.Static).Invoke(null, arguments); }
            catch (Exception e) { Debug.LogWarning("Better Statistics: " + method + " failed. " + (e.InnerException ?? e)); }
        }

        private static T Read<T>(string property) => Api == null ? default : (T)Api.GetProperty(property).GetValue(null);
    }
}
