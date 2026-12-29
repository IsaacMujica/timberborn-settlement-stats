using System;

namespace TimberbornSettlementStats
{
    // One switch per statistic. Ids are the Mod Settings setting keys; the page order is in ModSettingsIntegration.
    public enum Feature { GoodsFilter, GoodFlow, BuildingFilter, Population, RecipeTooltips, Power, Automations, Knowledge, AutomationHealth, SignalHistory }

    // Which statistics are on. The optional Mod Settings page writes Wanted (main menu and in game);
    // loading a save snapshots it into Active, so one game session never runs half of a feature
    // (for example a filter that still hides rows after its bar was removed). Default: all on.
    public static class Features
    {
        private static readonly bool[] Wanted = AllOn();
        private static readonly bool[] Active = AllOn();

        public static int Count => Wanted.Length;

        public static void SetWanted(Feature feature, bool on) => Wanted[(int)feature] = on;

        public static bool IsWanted(Feature feature) => Wanted[(int)feature];

        public static bool On(Feature feature) => Active[(int)feature];

        // Called once per save load, before the game builds the Manage settlement window.
        public static void Snapshot() => Array.Copy(Wanted, Active, Active.Length);

        private static bool[] AllOn()
        {
            var flags = new bool[Enum.GetValues(typeof(Feature)).Length];
            // Signal history is off by default until its speed cost is measured.
            for (int i = 0; i < flags.Length; i++) flags[i] = i != (int)Feature.SignalHistory;
            return flags;
        }
    }
}
