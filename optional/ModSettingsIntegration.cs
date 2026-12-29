using System;
using System.Collections.Generic;
using Bindito.Core;
using ModSettings.Common;
using ModSettings.Core;
using Timberborn.Modding;
using Timberborn.SettingsSystem;

namespace TimberbornSettlementStats.ModSettingsIntegration
{
    // Loaded by OptionalModSettings only when Mod Settings is installed (never scanned by the game).
    public sealed class SettlementStatsModSettingsConfigurator : Configurator
    {
        protected override void Configure() => Bind<SettlementStatsModSettings>().AsSingleton();
    }

    public sealed class SettlementStatsModSettings : ModSettingsOwner
    {
        private static readonly string[] Values = { "Auto", "SettlementStats", "TImprove" };

        public SettlementStatsModSettings(ISettings settings, ModSettingsOwnerRegistry registry, ModRepository repository)
            : base(settings, registry, repository)
        {
            var values = new List<LimitedStringModSettingValue>();
            foreach (var value in Values) values.Add(new LimitedStringModSettingValue(value, "SettlementStats.Collapse" + value));
            CollapseButtons = new LimitedStringModSetting(0, values,
                ModSettingDescriptor.CreateLocalized("SettlementStats.CollapseSetting").SetLocalizedTooltip("SettlementStats.CollapseSettingTooltip"));
        }

        protected override string ModId => "LocalAI.TimberbornSettlementStats";
        public override ModSettingsContext ChangeableOn => ModSettingsContext.All;

        // One switch per statistic (Features). Shown first; a change applies on the next save load.
        public ModSetting<bool> ShowGoodsFilter { get; } = Toggle(Feature.GoodsFilter);
        public ModSetting<bool> ShowGoodFlow { get; } = Toggle(Feature.GoodFlow);
        public ModSetting<bool> ShowBuildingFilter { get; } = Toggle(Feature.BuildingFilter);
        public ModSetting<bool> ShowPopulation { get; } = Toggle(Feature.Population);
        public ModSetting<bool> ShowRecipeTooltips { get; } = Toggle(Feature.RecipeTooltips);
        public ModSetting<bool> ShowPower { get; } = Toggle(Feature.Power);
        public ModSetting<bool> ShowAutomations { get; } = Toggle(Feature.Automations);
        public ModSetting<bool> ShowAutomationHealth { get; } = Toggle(Feature.AutomationHealth);
        public ModSetting<bool> ShowSignalHistory { get; } = Toggle(Feature.SignalHistory, false);
        public ModSetting<bool> ShowKnowledge { get; } = Toggle(Feature.Knowledge);

        public LimitedStringModSetting CollapseButtons { get; }

        public ModSetting<bool> LogPerformance { get; } = new ModSetting<bool>(false,
            ModSettingDescriptor.CreateLocalized("SettlementStats.PerfSetting").SetLocalizedTooltip("SettlementStats.PerfSettingTooltip"));

        private static ModSetting<bool> Toggle(Feature feature, bool on = true) => new ModSetting<bool>(on,
            ModSettingDescriptor.CreateLocalized("SettlementStats.Feature" + feature).SetLocalizedTooltip("SettlementStats.Feature" + feature + "Tooltip"));

        private static void Follow(ModSetting<bool> setting, Feature feature)
        {
            Features.SetWanted(feature, setting.Value);
            setting.ValueChanged += (_, value) => Features.SetWanted(feature, value);
        }

        protected override void OnAfterLoad()
        {
            Follow(ShowGoodsFilter, Feature.GoodsFilter);
            Follow(ShowGoodFlow, Feature.GoodFlow);
            Follow(ShowBuildingFilter, Feature.BuildingFilter);
            Follow(ShowPopulation, Feature.Population);
            Follow(ShowRecipeTooltips, Feature.RecipeTooltips);
            Follow(ShowPower, Feature.Power);
            Follow(ShowAutomations, Feature.Automations);
            Follow(ShowAutomationHealth, Feature.AutomationHealth);
            Follow(ShowSignalHistory, Feature.SignalHistory);
            Follow(ShowKnowledge, Feature.Knowledge);
            Apply();
            CollapseButtons.ValueChanged += (_, _) => Apply();
            Perf.Enabled = LogPerformance.Value;
            LogPerformance.ValueChanged += (_, value) => Perf.Enabled = value;
        }

        private void Apply()
        {
            GroupCollapse.Mode = Enum.TryParse(CollapseButtons.Value, out CollapseMode mode) ? mode : CollapseMode.Auto;
        }
    }
}
