using System;
using HarmonyLib;
using Timberborn.ModManagerScene;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("TimberbornSettlementStats.ModSettings")]

namespace TimberbornSettlementStats
{
    public sealed class SettlementStatsModStarter : IModStarter
    {
        internal const string HarmonyId = "LocalAI.TimberbornSettlementStats";
        internal const string LogPrefix = "[SettlementStats] ";
        internal static string ModPath { get; private set; }

        public void StartMod(IModEnvironment environment)
        {
            ModPath = environment.ModPath;
            try
            {
                new Harmony(HarmonyId).PatchAll(typeof(SettlementStatsModStarter).Assembly);
            }
            catch (Exception exception)
            {
                // The Good flow tab does not need Harmony; only the goods-tab filter is lost.
                UnityEngine.Debug.LogError(LogPrefix + "Goods statistics filter patches failed; filter disabled. " + exception);
            }
#if STATE_CHANGE_PROBE
            AutomationHealthProbe.Install();
#endif
        }
    }
}
