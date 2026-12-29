using System;
using System.Collections.Generic;
using Bindito.Core;
using Timberborn.BatchControl;
using Timberborn.BlueprintSystem;
using Timberborn.CoreUI;
using Timberborn.DropdownSystem;
using Timberborn.TemplateCollectionSystem;
using Timberborn.Goods;
using Timberborn.GoodsSampling;
using Timberborn.GoodsUI;
using Timberborn.Localization;
using Timberborn.SingletonSystem;
using Timberborn.TooltipSystem;
using Timberborn.Workshops;
using UnityEngine.UIElements;

namespace TimberbornSettlementStats
{
    [Context("Game")]
    public sealed class SettlementStatsConfigurator : Configurator
    {
        protected override void Configure()
        {
            Features.Snapshot();
            Bind<SettlementStatsServices>().AsSingleton();
            Bind<TabBarFit>().AsSingleton();
#if STATE_CHANGE_PROBE
            Bind<AutomationHealthProbeReset>().AsSingleton();
#endif
            if (Features.On(Feature.GoodFlow))
            {
                Bind<GoodFlowTab>().AsSingleton();
                MultiBind<BatchControlModule>().ToProvider<GoodFlowModuleProvider>().AsSingleton();
            }
            if (Features.On(Feature.Power) && !ModLoaded("TimberbornPowerStats", "Power Stats", "Power stats"))
            {
                Bind<PowerStatsTab>().AsSingleton();
                MultiBind<BatchControlModule>().ToProvider<PowerStatsModuleProvider>().AsSingleton();
            }
            if (Features.On(Feature.Automations) && !ModLoaded("TimberbornAutomationOrganizer", "Better Automations", null))
            {
                Bind<TimberbornAutomationOrganizer.AutomationIndex>().AsSingleton();
                Bind<TimberbornAutomationOrganizer.CopyAndTake>().AsSingleton();
                Bind<TimberbornAutomationOrganizer.AutomationOrganizerTab>().AsSingleton();
                Bind<TimberbornAutomationOrganizer.AutomationTagsFragment>().AsSingleton();
                if (Features.On(Feature.AutomationHealth))
                {
                    Bind<TimberbornAutomationOrganizer.AutomationHealthStore>().AsSingleton();
                    Bind<TimberbornAutomationOrganizer.LostInputStatus>().AsTransient();
                    MultiBind<Timberborn.TemplateInstantiation.TemplateModule>().ToProvider(TimberbornAutomationOrganizer.LostInputStatus.Templates).AsSingleton();
                }
                if (Features.On(Feature.AutomationHealth) && Features.On(Feature.SignalHistory)) Bind<TimberbornAutomationOrganizer.SignalHistoryService>().AsSingleton();
                MultiBind<Timberborn.EntityPanelSystem.EntityPanelModule>().ToProvider<TimberbornAutomationOrganizer.AutomationPanelModuleProvider>().AsSingleton();
                MultiBind<BatchControlModule>().ToProvider<TimberbornAutomationOrganizer.AutomationOrganizerModuleProvider>().AsSingleton();
            }
            // Beaver Library is optional: no tab (and no reference to it) unless its assembly is loaded.
            if (Features.On(Feature.Knowledge) && KnowledgeStatsApi.AssemblyLoaded())
            {
                Bind<KnowledgeStatsTab>().AsSingleton();
                MultiBind<BatchControlModule>().ToProvider<KnowledgeStatsModuleProvider>().AsSingleton();
            }
            OptionalModSettings.Install(Install);
        }

        // A separate mod (old Power Stats, or Better Automations) adds the same tab with the same order:
        // two would crash the window (orders are Dictionary keys), so its tab wins until it is turned off.
        private static bool ModLoaded(string assembly, string mod, string part)
        {
            foreach (var loaded in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (loaded.GetName().Name != assembly) continue;
                UnityEngine.Debug.LogWarning(SettlementStatsModStarter.LogPrefix + "The separate " + mod + " mod is loaded; its tab is used" + (part == null ? " and ours is hidden." : ". Turn it off: Settlement Stats now includes " + part + "."));
                return true;
            }
            return false;
        }
    }

    // Shows our Mod Settings page in the main menu too.
    [Context("MainMenu")]
    public sealed class SettlementStatsMainMenuConfigurator : Configurator
    {
        protected override void Configure() => OptionalModSettings.Install(Install);
    }

    // Mod Settings (eMka) is optional. Its integration lives in a separate assembly with a .bin
    // extension, so the game's mod loader never scans it (an assembly whose references are missing
    // makes Assembly.GetTypes throw and stops the game at mod startup). It is loaded only when Mod
    // Settings is loaded; otherwise the choice stays Auto.
    internal static class OptionalModSettings
    {
        private const string File = "TimberbornSettlementStats.ModSettings.bin";
        private const string Configurator = "TimberbornSettlementStats.ModSettingsIntegration.SettlementStatsModSettingsConfigurator";
        private static System.Reflection.Assembly _assembly;
        private static bool _tried;

        internal static void Install(Action<IConfigurator> install)
        {
            try
            {
                var assembly = Load();
                if (assembly == null) return;
                install((IConfigurator)Activator.CreateInstance(assembly.GetType(Configurator, true)));
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning(SettlementStatsModStarter.LogPrefix + "Mod Settings page unavailable; group +/- choice stays Auto. " + e);
            }
        }

        private static System.Reflection.Assembly Load()
        {
            if (_tried) return _assembly;
            _tried = true;
            bool present = false;
            foreach (var loaded in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (loaded.GetName().Name == "ModSettings.Common") { present = true; break; }
            }
            if (!present)
            {
                UnityEngine.Debug.Log(SettlementStatsModStarter.LogPrefix + "Mod Settings not loaded: group +/- choice is Auto.");
                return null;
            }
            // Its references (ModSettings, this mod, game assemblies) are already loaded: resolve by name.
            AppDomain.CurrentDomain.AssemblyResolve += (_, args) =>
            {
                var name = new System.Reflection.AssemblyName(args.Name).Name;
                foreach (var loaded in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (loaded.GetName().Name == name) return loaded;
                }
                return null;
            };
            var path = System.IO.Path.Combine(SettlementStatsModStarter.ModPath ?? string.Empty, File);
            _assembly = System.Reflection.Assembly.Load(System.IO.File.ReadAllBytes(path));
            return _assembly;
        }
    }

    public sealed class GoodFlowModuleProvider : IProvider<BatchControlModule>
    {
        // Stock tabs use orders 0-8, 90 (goods) and 91 (population); orders must be unique.
        internal const int TabOrder = 92;
        private readonly GoodFlowTab _tab;

        public GoodFlowModuleProvider(GoodFlowTab tab) { _tab = tab; }

        public BatchControlModule Get()
        {
            var builder = new BatchControlModule.Builder();
            builder.AddTab(_tab, TabOrder);
            return builder.Build();
        }
    }

    // Bridge from Harmony postfixes (static) to injected game services. Main thread only.
    public sealed class SettlementStatsServices : ILoadableSingleton, IUnloadableSingleton, ILateUpdatableSingleton
    {
        internal static SettlementStatsServices Instance { get; private set; }

        internal IGoodService Goods { get; }
        internal RecipeTooltips Recipes { get; }
        private readonly GoodsGroupSpecService _groups;
        private readonly VisualElementInitializer _initializer;
        private readonly ILoc _loc;
        private readonly EventBus _eventBus;
        private readonly BatchControlDistrict _district;
        private readonly VisualElementLoader _elementLoader;
        private readonly DropdownItemsSetter _dropdownItems;

        public SettlementStatsServices(IGoodService goods, GoodsGroupSpecService groups, VisualElementInitializer initializer, ILoc loc, EventBus eventBus,
            BatchControlDistrict batchControlDistrict, RecipeSpecService recipes, ISpecService specs, ITooltipRegistrar tooltips,
            GoodItemFactory goodItems, GoodDescriber describer, VisualElementLoader elementLoader, DropdownItemsSetter dropdownItems,
            TemplateCollectionService templates)
        {
            _elementLoader = elementLoader;
            _dropdownItems = dropdownItems;
            Recipes = new RecipeTooltips(recipes, specs, tooltips, goods, loc, goodItems, describer, templates);
            _district = batchControlDistrict;
            Goods = goods;
            _groups = groups;
            _initializer = initializer;
            _loc = loc;
            _eventBus = eventBus;
        }

        public void Load()
        {
            GoodStatisticsFilter.Reset();
            BuildingTabFilter.Reset();
            PopulationTabFilter.Reset();
            CharacterListFilter.Reset();
            FilterHandoff.Reset();
            Instance = this;
            _eventBus.Register(this);
            // tells Better Statistics that this version steps aside on the game's tabs
            // (id must be "SettlementStats"; a set without tabs shows no switch).
            if (BetterStatisticsLink.Version >= 2)
                BetterStatisticsLink.AddFilterSet("SettlementStats", "Better Settlement Stats", tab => false, tab => null, on => { });
        }

        public void Unload()
        {
            _eventBus.Unregister(this);
            GoodStatisticsFilter.Reset();
            BuildingTabFilter.Reset();
            PopulationTabFilter.Reset();
            CharacterListFilter.Reset();
            FilterHandoff.Reset();
            TimberbornAutomationOrganizer.LostInputs.Reset();
            TimberbornAutomationOrganizer.SignalHistory.Reset();
            if (Instance == this) Instance = null;
        }

        // Cheap when idle: returns at once unless a building tab with our bar is on screen.
        public void LateUpdateSingleton()
        {
            if (FilterHandoff.Update())
            {
                GroupCollapse.Reapply();
                GoodStatisticsFilter.Apply();
                if (FilterHandoff.On)
                {
                    BuildingTabFilter.RestoreRows(_district.SelectedDistrict);
                    CharacterListFilter.RestoreRows(_district.SelectedDistrict);
                    PopulationTabFilter.ShowAll();
                }
            }
            BuildingTabFilter.Tick(_district.SelectedDistrict);
            PopulationTabFilter.Tick();
            CharacterListFilter.Tick(_district.SelectedDistrict);
        }

        [OnEvent]
        public void OnGoodsSampled(GoodsSampledEvent goodsSampledEvent)
        {
            if (GoodStatisticsFilter.HideIdle) GoodStatisticsFilter.Apply();
        }

        internal string T(string key) => _loc.T(key);

        // Runs the game's element initializers so the text field blocks hotkeys while focused.
        internal void Initialize(VisualElement element) => _initializer.InitializeVisualElement(element);

        // Shared layout of our filter bars: rows of controls, one design on every tab.
        // Good group buttons (Materials, Food, ...): pressing one shows only that group, pressing it
        // again shows all. Returns a refresher for "reset filters".
        internal Action AddGroupChips(VisualElement row, Func<string, bool> isHidden, Action<string> select)
        {
            var chips = new List<(Button chip, string id)>();
            Action show = () =>
            {
                foreach (var (chip, id) in chips) UiParts.SetChipState(chip, !isHidden(id));
            };
            foreach (var group in _groups.GoodGroupSpecs)
            {
                var id = group.Id;
                var chip = UiParts.ChipButton(group.DisplayName?.Value ?? id);
                chip.clicked += () => { select(id); show(); };
                chips.Add((chip, id));
                row.Add(chip);
            }
            show();
            return show;
        }

        internal static VisualElement BarRow(float marginTop = 4)
        {
            var row = UiParts.Row();
            row.style.flexWrap = Wrap.Wrap;
            row.style.marginTop = marginTop;
            return row;
        }

        internal static VisualElement Bar()
        {
            var bar = new VisualElement();
            bar.style.flexDirection = FlexDirection.Column;
            bar.style.marginTop = 4;
            bar.style.marginBottom = 4;
            return bar;
        }

        // Row 1 of every bar: search box, clear "x", optional "reset filters", "N of M shown".
        internal VisualElement SearchRow(string text, string placeholder, Action<string> changed, Action reset,
            out TextField field, out Label count)
        {
            var row = BarRow(0);
            var search = UiParts.TextField(text, placeholder);
            UiParts.AddPlaceholder(search, T("SettlementStats.Search"));
            search.RegisterValueChangedCallback(evt => changed(evt.newValue ?? string.Empty));
            row.Add(search);
            var clear = UiParts.ChipButton("x");
            clear.tooltip = T("SettlementStats.ClearSearch");
            clear.clicked += () => search.value = string.Empty;
            row.Add(clear);
            if (reset != null)
            {
                var resetButton = UiParts.ActionButton(T("SettlementStats.ResetFilters"), null);
                resetButton.clicked += reset;
                row.Add(resetButton);
            }
            count = UiParts.Label(string.Empty, UiParts.Muted, 12);
            count.style.marginLeft = 10;
            row.Add(count);
            field = search;
            return row;
        }

        internal static Label RowLabel(string text)
        {
            var label = UiParts.Label(text, UiParts.Text);
            label.style.marginRight = 2;
            label.style.marginLeft = 6;
            return label;
        }

        internal VisualElement CreateGoodStatisticsFilterBar()
        {
            var bar = Bar();
            Button idle = null;
            var chips = new List<(Button chip, string id)>();
            Action showIdle = () => UiParts.SetChipState(idle, GoodStatisticsFilter.HideIdle);
            // Group buttons pick one group (all lit = all groups); pressing it again shows all.
            Action showChips = () =>
            {
                foreach (var (chip, id) in chips) UiParts.SetChipState(chip, !GoodStatisticsFilter.IsGroupHidden(id));
            };
            TextField field = null;
            bar.Add(SearchRow(GoodStatisticsFilter.Text, T("SettlementStats.FilterPlaceholder"), GoodStatisticsFilter.SetText, () =>
            {
                GoodStatisticsFilter.ResetFilters();
                field.SetValueWithoutNotify(string.Empty);
                showIdle();
                showChips();
            }, out field, out var count));
            GoodStatisticsFilter.CountChanged = (shown, total) => count.text = string.Format(T("SettlementStats.Shown"), shown, total);

            // On/off controls stay buttons; lit = active. A chip, not a Toggle: the unstyled Toggle
            // was invisible in game.
            var filters = BarRow();
            filters.Add(RowLabel(T("SettlementStats.Filters") + ":"));
            idle = UiParts.ChipButton(T("SettlementStats.HideIdle"));
            showIdle();
            idle.clicked += () => { GoodStatisticsFilter.SetHideIdle(!GoodStatisticsFilter.HideIdle); showIdle(); };
            filters.Add(idle);
            foreach (var group in _groups.GoodGroupSpecs)
            {
                var id = group.Id;
                var chip = UiParts.ChipButton(group.DisplayName?.Value ?? id);
                chip.clicked += () => { GoodStatisticsFilter.SelectGroup(id); showChips(); };
                chips.Add((chip, id));
                filters.Add(chip);
            }
            showChips();
            bar.Add(filters);

            var groups = BarRow();
            GroupCollapse.AddBarButtons(groups, GoodStatisticsFilter.GoodsScope, T);
            bar.Add(groups);

            Initialize(bar);
            TImproveNeutralizer.Watch(bar, T);
            return bar;
        }

        internal VisualElement CreateBuildingFilterBar(BuildingFilterState state, Action changed, string collapseScope)
        {
            var bar = Bar();
            var refreshers = new List<Action>();
            TextField field = null;
            bar.Add(SearchRow(state.Text, T("SettlementStats.BuildingFilterPlaceholder"), text => { state.Text = text; changed(); }, () =>
            {
                state.ResetFilters();
                field.SetValueWithoutNotify(string.Empty);
                foreach (var refresh in refreshers) refresh();
                changed();
            }, out field, out var count));
            state.CountChanged = (shown, total) => count.text = string.Format(T("SettlementStats.Shown"), shown, total);

            var filters = BarRow();
            bar.Add(filters);
            var sorting = BarRow();
            bar.Add(sorting);
            var direction = CycleButton(() => T(state.Descending ? "SettlementStats.Descending" : "SettlementStats.Ascending"), () => state.Descending = !state.Descending, changed);
            sorting.Add(direction);
            GroupCollapse.AddBarButtons(sorting, collapseScope, T);

            Initialize(bar);
            // Dropdowns are added after Initialize: the loader already initialized them, and a second
            // initialization would register their open/close handlers twice.
            var tri = new[] { TriState.Any, TriState.Yes, TriState.No };
            AddTriDropdown(filters, refreshers, "SettlementStats.Paused", tri, () => state.Paused, v => state.Paused = v, changed);
            AddTriDropdown(filters, refreshers, "SettlementStats.Issues", tri, () => state.Issues, v => state.Issues = v, changed);
            AddTriDropdown(filters, refreshers, "SettlementStats.Understaffed", tri, () => state.Understaffed, v => state.Understaffed = v, changed);
            var keys = (BuildingSortKey[])Enum.GetValues(typeof(BuildingSortKey));
            sorting.Insert(0, GameDropdown(T("SettlementStats.SortBy"), keys, key => T("SettlementStats.Sort" + key),
                () => state.Sort, v => { state.Sort = v; changed(); }, 230, out _, out _));
            TImproveNeutralizer.Watch(bar, T);
            return bar;
        }

        private static string TriKey(TriState value) => "SettlementStats." + value;

        // A three-state filter as a dropdown; its label is highlighted while it filters.
        private void AddTriDropdown(VisualElement row, List<Action> refreshers, string labelKey, TriState[] values,
            Func<TriState> get, Action<TriState> set, Action changed)
        {
            Label label = null;
            Action highlight = () => { if (label != null) label.style.color = get() == TriState.Any ? UiParts.Text : UiParts.StoreBar; };
            row.Add(GameDropdown(T(labelKey), values, v => T(TriKey(v)), get, v => { set(v); highlight(); changed(); }, 90,
                out var dropdown, out label));
            highlight();
            refreshers.Add(() => { dropdown?.UpdateSelectedValue(); highlight(); });
        }

        // The game's own dropdown (same template as the recipe dropdown in Workplaces rows). Falls
        // back to a cycling button if the template cannot be used.
        internal VisualElement GameDropdown<TValue>(string labelText, IList<TValue> values, Func<TValue, string> text,
            Func<TValue> get, Action<TValue> set, float width, out Dropdown dropdown, out Label label)
        {
            var row = UiParts.Row();
            row.style.marginRight = 6;
            label = RowLabel(labelText + ":");
            row.Add(label);
            try
            {
                var root = _elementLoader.LoadVisualElement("Game/BatchControl/DropdownBatchControlRowItem");
                dropdown = root.Q<Dropdown>("Dropdown") ?? throw new InvalidOperationException("No Dropdown in template.");
                _dropdownItems.SetItems(dropdown, new ListDropdownProvider<TValue>(values, text, get, set));
                root.style.width = width;
                row.Add(root);
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning(SettlementStatsModStarter.LogPrefix + "Dropdown unavailable; using a button. " + e);
                dropdown = null;
                row.Add(CycleButton(() => text(get()), () => set(values[(values.IndexOf(get()) + 1) % values.Count]), () => { }));
            }
            return row;
        }

        private sealed class ListDropdownProvider<TValue> : IDropdownProvider
        {
            private readonly IList<TValue> _values;
            private readonly List<string> _items = new List<string>();
            private readonly Func<TValue> _get;
            private readonly Action<TValue> _set;

            internal ListDropdownProvider(IList<TValue> values, Func<TValue, string> text, Func<TValue> get, Action<TValue> set)
            {
                _values = values;
                _get = get;
                _set = set;
                foreach (var value in values) _items.Add(text(value));
            }

            public IReadOnlyList<string> Items => _items;
            public string GetValue() => _items[Math.Max(0, _values.IndexOf(_get()))];

            public void SetValue(string value)
            {
                int index = _items.IndexOf(value);
                if (index < 0 || EqualityComparer<TValue>.Default.Equals(_values[index], _get())) return;
                _set(_values[index]);
            }
        }

        internal static Button CycleButton(Func<string> text, Action next, Action changed)
        {
            var button = UiParts.ActionButton(text(), null);
            button.clicked += () =>
            {
                next();
                button.text = text();
                changed();
            };
            return button;
        }
    }
}
