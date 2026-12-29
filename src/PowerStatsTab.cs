using System;
using System.Collections.Generic;
using System.Text;
using Bindito.Core;
using Timberborn.AssetSystem;
using Timberborn.BaseComponentSystem;
using Timberborn.BatchControl;
using Timberborn.BlockSystem;
using Timberborn.BlueprintSystem;
using Timberborn.CoreUI;
using Timberborn.DropdownSystem;
using Timberborn.EntitySystem;
using Timberborn.GameDistricts;
using Timberborn.Localization;
using Timberborn.MechanicalSystem;
using Timberborn.SelectionSystem;
using Timberborn.SingletonSystem;
using Timberborn.TimeSystem;
using Timberborn.ToolSystem;
using Timberborn.Workshops;
using UnityEngine;
using UnityEngine.UIElements;

namespace TimberbornSettlementStats
{
    public sealed class PowerStatsModuleProvider : IProvider<BatchControlModule>
    {
        // Stock tabs use orders 0-8, 90 (goods) and 91 (population); Good flow uses 92, Automation Organizer 94.
        // 93 is the old Power Stats mod's order too: the tab is skipped while that mod is loaded.
        // Orders must be unique (the game adds them to a Dictionary).
        internal const int TabOrder = 93;
        private readonly PowerStatsTab _tab;

        public PowerStatsModuleProvider(PowerStatsTab tab) { _tab = tab; }

        public BatchControlModule Get()
        {
            var builder = new BatchControlModule.Builder();
            builder.AddTab(_tab, TabOrder);
            return builder.Build();
        }
    }

    // "Power stats" tab of the Manage settlement window. Reads the game's power networks
    // (MechanicalGraphRegistry) from UpdateRowItem, which the window calls from LateUpdate on the
    // main thread, at most once a second and only while the tab is open. The only action it takes
    // is the game's own "select and move the camera to" a building, when the player clicks one.
    public sealed class PowerStatsTab : BatchControlTab
    {
        internal const string LogPrefix = "[PowerStats] ";
        internal const float RefreshSeconds = 1f;
        internal const string AllNetworks = "All networks";
        private const int MaxMembersShown = 60;
        private const string OwnIcon = "PowerStats";
        private const string FallbackIcon = "Mechanical";

        // Shared palette (UiParts) so every Settlement Stats tab looks and reads the same.
        private static readonly Color Text = UiParts.Text;
        private static readonly Color Muted = UiParts.Muted;
        private static readonly Color Link = UiParts.Link;
        private static readonly Color Hover = UiParts.Hover;
        private static readonly Color DemandBar = UiParts.ConsumeBar;
        private static readonly Color SupplyBar = UiParts.SupplyBar;
        private static readonly Color StoreBar = UiParts.StoreBar;
        private static readonly Color ButtonOn = UiParts.ChipOn;

        private readonly MechanicalGraphRegistry _graphs;
        private readonly IDayNightCycle _dayNightCycle;
        private readonly BatchControlRowGroupFactory _rowGroups;
        private readonly VisualElementInitializer _initializer;
        private readonly VisualElementLoader _elementLoader;
        private readonly DropdownItemsSetter _dropdownItems;
        private readonly EntitySelectionService _selection;
        private readonly IAssetLoader _assets;
        private readonly ISpecService _specs;
        private readonly ILoc _loc;
        private readonly NetworkChoices _choices;
        private readonly HashSet<string> _expanded = new HashSet<string>(StringComparer.Ordinal);
        private Dictionary<string, string> _groupNames;
        private bool? _ownIconLoads;
        private View _view;
        private Dropdown _dropdown;
        private Button _fallbackButton;
        // Selected network, by graph object: ids are renumbered as networks change.
        private MechanicalGraph _selected;

        public PowerStatsTab(VisualElementLoader visualElementLoader, BatchControlDistrict batchControlDistrict, EventBus eventBus,
            MechanicalGraphRegistry graphs, IDayNightCycle dayNightCycle, BatchControlRowGroupFactory batchControlRowGroupFactory,
            VisualElementInitializer initializer, DropdownItemsSetter dropdownItems, EntitySelectionService selection,
            IAssetLoader assetLoader, ISpecService specs, ILoc loc)
            : base(visualElementLoader, batchControlDistrict, eventBus)
        {
            _graphs = graphs;
            _dayNightCycle = dayNightCycle;
            _rowGroups = batchControlRowGroupFactory;
            _initializer = initializer;
            _elementLoader = visualElementLoader;
            _dropdownItems = dropdownItems;
            _selection = selection;
            _assets = assetLoader;
            _specs = specs;
            _loc = loc;
            _choices = new NetworkChoices(this);
        }

        public override string TabNameLocKey => "PowerStats.Tab";
        public override string BindingKey => "PowerStatsTab";
        // Power networks cross district borders; the stock Power tab ignores the district too.
        public override bool IgnoreDistrictSelection => true;

        // The game loads "Sprites/BatchControl/" + TabImage with a throwing Load: check first.
        public override string TabImage
        {
            get
            {
                if (_ownIconLoads == null)
                {
                    _ownIconLoads = _assets.LoadSafe<Sprite>("Sprites/BatchControl/" + OwnIcon) != null;
                    if (_ownIconLoads == false) Debug.LogWarning(LogPrefix + "Tab icon not found; using the stock Power icon.");
                }
                return _ownIconLoads == true ? OwnIcon : FallbackIcon;
            }
        }

        protected override VisualElement GetHeader()
        {
            var header = new VisualElement();
            header.style.marginTop = 4;
            header.style.marginBottom = 4;
            var row = Row();
            row.Add(Label(UiParts.T("SettlementStats.UiNetworkLabel"), Muted));
            _dropdown = null;
            _fallbackButton = null;
            try
            {
                // The game's own dropdown (template of the recipe dropdown in Workplaces rows).
                var root = _elementLoader.LoadVisualElement("Game/BatchControl/DropdownBatchControlRowItem");
                _dropdown = root.Q<Dropdown>("Dropdown") ?? throw new InvalidOperationException("No Dropdown in template.");
                root.style.width = 300;
                root.style.marginLeft = 6;
                row.Add(root);
            }
            catch (Exception e)
            {
                Debug.LogWarning(LogPrefix + "Dropdown unavailable; using a button that cycles networks. " + e);
                _fallbackButton = UiParts.ActionButton(AllNetworks, _choices.Next);
                row.Add(_fallbackButton);
            }
            header.Add(row);
            header.Add(Label(UiParts.T("SettlementStats.UiPowerHelp"), Muted, 11));
            _initializer.InitializeVisualElement(header);
            _choices.Reset();
            if (_dropdown != null) _dropdownItems.SetItems(_dropdown, _choices);
            // TImprove 4 UI wraps this tab's group too; AutoCollapseManagementGroups opened it empty.
            var services = SettlementStatsServices.Instance;
            if (services != null) TImproveNeutralizer.Watch(header, services.T);
            return header;
        }

        private void Select(MechanicalGraph graph)
        {
            _selected = graph;
            _view?.RequestRefresh();
        }

        private void Toggle(string key)
        {
            if (!_expanded.Remove(key)) _expanded.Add(key);
            _view?.RequestRefresh();
        }

        private void GoTo(BuildingSample building)
        {
            try
            {
                if (building.Entity is BaseComponent component && component.GameObject != null)
                    _selection.SelectAndFocusOn(component);
            }
            catch (Exception e)
            {
                Debug.LogWarning(LogPrefix + "Could not move to " + building.Building + ". " + e);
            }
        }

        protected override IEnumerable<BatchControlRowGroup> GetRowGroups(IEnumerable<EntityComponent> entities)
        {
            _view = new View(this);
            var group = _rowGroups.CreateUnsorted(new BatchControlRow(new VisualElement(), Array.Empty<IBatchControlRowItem>()));
            // The row needs its own root (the game inserts item roots into it) and a height: the game
            // only updates rows whose box overlaps the scroll viewport.
            var rowRoot = new VisualElement();
            rowRoot.style.minHeight = 40;
            group.AddRow(new BatchControlRow(rowRoot, null, () => true, new IBatchControlRowItem[] { _view }));
            yield return group;
        }

        private float HoursPerDay
        {
            get
            {
                float hours = _dayNightCycle.DaytimeLengthInHours + _dayNightCycle.NighttimeLengthInHours;
                return hours > 0 ? hours : 24f;
            }
        }

        private string GroupName(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            if (_groupNames == null)
            {
                _groupNames = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var spec in _specs.GetSpecs<ToolGroupSpec>())
                {
                    if (spec?.Id != null && !_groupNames.ContainsKey(spec.Id))
                        _groupNames.Add(spec.Id, string.IsNullOrEmpty(spec.DisplayNameLocKey) ? spec.Id : _loc.T(spec.DisplayNameLocKey));
                }
            }
            return _groupNames.TryGetValue(id, out var name) ? name : id;
        }

        // Main thread only. Fills plain samples; ids follow the registry's order.
        private void Collect(List<NetworkSample> networks, List<BuildingSample> buildings, Dictionary<int, MechanicalGraph> byId)
        {
            int id = 0;
            foreach (var graph in _graphs.MechanicalGraphs)
            {
                if (graph == null || !graph.Valid) continue;
                if (graph.NumberOfGenerators == 0 && graph.PowerDemand == 0 && graph.BatteryCapacity == 0 && !HasConsumer(graph)) continue;
                id++;
                byId[id] = graph;
                networks.Add(new NetworkSample { Id = id, Supply = graph.PowerSupply, Demand = graph.PowerDemand, Charge = graph.BatteryCharge, Capacity = graph.BatteryCapacity });
                foreach (var node in graph.Nodes)
                {
                    if (node == null || !(node.IsGenerator || node.IsConsumer || node.IsBattery)) continue;
                    var actuals = node.Actuals;
                    var label = node.GetComponent<LabeledEntity>();
                    var placeable = node.GetComponent<PlaceableBlockObjectSpec>();
                    var district = node.GetComponent<DistrictBuilding>();
                    buildings.Add(new BuildingSample
                    {
                        Network = id,
                        Building = label != null ? label.DisplayName : node.Name,
                        Group = PowerStatsCalculator.TypeFor(placeable?.ToolGroupId, GroupName(placeable?.ToolGroupId), ProducesScience(node)),
                        District = district?.District?.DistrictName,
                        Entity = node,
                        IsGenerator = node.IsGenerator,
                        IsConsumer = node.IsConsumer,
                        IsBattery = node.IsBattery,
                        Input = actuals != null ? actuals.PowerInput : 0,
                        Output = actuals != null ? actuals.PowerOutput : 0,
                        Charge = actuals != null ? actuals.BatteryCharge : 0,
                        Capacity = actuals != null ? actuals.BatteryCapacity : 0,
                    });
                }
            }
        }

        private static bool ProducesScience(MechanicalNode node)
        {
            var manufactory = node.GetComponent<Manufactory>();
            if (manufactory == null) return false;
            foreach (var recipe in manufactory.ProductionRecipes) if (recipe != null && recipe.ProducesSciencePoints) return true;
            return false;
        }

        private static bool HasConsumer(MechanicalGraph graph)
        {
            foreach (var node in graph.Nodes) if (node != null && node.IsConsumer) return true;
            return false;
        }

        private static Label Label(string text, Color color, int size = 13) => UiParts.Label(text, color, size);

        // Underlined blue text (UI Toolkit rich text), the usual sign of a link.
        private static Label LinkLabel(string text, int size = 13) => Label("<u>" + text + "</u>", Link, size);

        private static VisualElement Row() => UiParts.Row();

        // Clickable rows light up under the pointer; their clickable text is blue.
        private static void Clickable(VisualElement element, Action click)
        {
            element.RegisterCallback<ClickEvent>(_ => click());
            element.RegisterCallback<PointerEnterEvent>(_ => element.style.backgroundColor = Hover);
            element.RegisterCallback<PointerLeaveEvent>(_ => element.style.backgroundColor = StyleKeyword.Null);
        }

        private static VisualElement Bar(float percent, Color fill) => UiParts.Bar(percent, fill, 160);

        // Network choices for the dropdown: "All networks", then each network's label ("#1 ...").
        private sealed class NetworkChoices : IDropdownProvider
        {
            private readonly PowerStatsTab _tab;
            private readonly List<string> _items = new List<string> { AllNetworks };
            private readonly Dictionary<string, MechanicalGraph> _graphs = new Dictionary<string, MechanicalGraph>(StringComparer.Ordinal);
            internal string Current = AllNetworks;

            internal NetworkChoices(PowerStatsTab tab) { _tab = tab; }

            public IReadOnlyList<string> Items => _items;
            public string GetValue() => Current;

            public void SetValue(string value)
            {
                if (value == Current) return;
                _tab.Select(value != null && _graphs.TryGetValue(value, out var graph) ? graph : null);
            }

            internal void Reset()
            {
                _items.Clear();
                _items.Add(AllNetworks);
                _graphs.Clear();
                Current = AllNetworks;
            }

            // Returns true when the list of networks changed (the dropdown must be refilled).
            internal bool Update(List<NetworkSummary> networks, Dictionary<int, MechanicalGraph> byId, string current)
            {
                Current = current;
                _graphs.Clear();
                bool changed = _items.Count != networks.Count + 1;
                for (int i = 0; i < networks.Count; i++)
                {
                    if (byId.TryGetValue(networks[i].Id, out var graph)) _graphs[networks[i].Label] = graph;
                    if (!changed && _items[i + 1] != networks[i].Label) changed = true;
                }
                if (!changed) return false;
                _items.Clear();
                _items.Add(AllNetworks);
                foreach (var n in networks) _items.Add(n.Label);
                return true;
            }

            // Fallback button: All -> #1 -> #2 -> ... -> All.
            internal void Next()
            {
                int index = (_items.IndexOf(Current) + 1) % _items.Count;
                SetValue(_items[index]);
            }
        }

        private sealed class View : IBatchControlRowItem, IUpdatableBatchControlRowItem
        {
            private readonly PowerStatsTab _tab;
            private readonly List<NetworkSample> _networks = new List<NetworkSample>();
            private readonly List<BuildingSample> _buildings = new List<BuildingSample>();
            private readonly Dictionary<int, MechanicalGraph> _byId = new Dictionary<int, MechanicalGraph>();
            private float _nextRefresh;
            private string _signature;
            private bool _failed;

            public View(PowerStatsTab tab)
            {
                _tab = tab;
                Root = new VisualElement();
                Root.style.flexDirection = FlexDirection.Column;
                Root.style.paddingLeft = 8;
                Root.style.paddingRight = 8;
            }

            public VisualElement Root { get; }

            public void RequestRefresh()
            {
                _nextRefresh = 0f;
                _signature = null;
            }

            public void UpdateRowItem()
            {
                if (_failed || Time.unscaledTime < _nextRefresh) return;
                _nextRefresh = Time.unscaledTime + RefreshSeconds;
                try
                {
                    Refresh();
                }
                catch (Exception exception)
                {
                    // Report once and stop instead of throwing every frame.
                    _failed = true;
                    Debug.LogError(LogPrefix + "Power stats refresh failed; tab disabled until reopened. " + exception);
                    Root.Clear();
                    Root.Add(Label(UiParts.T("SettlementStats.UiPowerLoadFailed"), DemandBar));
                }
            }

            private void Refresh()
            {
                _networks.Clear();
                _buildings.Clear();
                _byId.Clear();
                _tab.Collect(_networks, _buildings, _byId);
                int? scope = null;
                if (_tab._selected != null)
                {
                    foreach (var pair in _byId) if (pair.Value == _tab._selected) scope = pair.Key;
                    if (scope == null) _tab._selected = null; // network gone (merged, split or demolished)
                }
                var report = PowerStatsCalculator.Build(_networks, _buildings, scope);
                UpdateChoices(report, scope);
                float hoursPerDay = _tab.HoursPerDay;
                var signature = PowerStatsCalculator.Signature(report, hoursPerDay) + Expanded(report);
                if (signature == _signature) return;
                _signature = signature;
                Render(report, scope != null, hoursPerDay);
            }

            private void UpdateChoices(PowerReport report, int? scope)
            {
                var current = scope == null ? AllNetworks : report.Total.Label;
                if (_tab._choices.Update(report.Networks, _byId, current) && _tab._dropdown != null)
                {
                    _tab._dropdown.ClearItems();
                    _tab._dropdownItems.SetItems(_tab._dropdown, _tab._choices);
                }
                _tab._dropdown?.UpdateSelectedValue();
                if (_tab._fallbackButton != null) _tab._fallbackButton.text = current;
            }

            // Open groups redraw when one of their buildings changes, not only the group's total.
            private string Expanded(PowerReport r)
            {
                var sb = new StringBuilder();
                void Add(string section, List<PowerLine> lines, Func<BuildingSample, int> power)
                {
                    foreach (var l in lines)
                    {
                        if (!_tab._expanded.Contains(section + "|" + l.Name)) continue;
                        sb.Append('[').Append(section).Append('|').Append(l.Name);
                        foreach (var m in l.Members) sb.Append(';').Append(m.Building).Append(',').Append(m.District).Append(',').Append(power(m));
                    }
                }
                Add("type", r.DemandByGroup, b => b.Input);
                Add("demand", r.DemandByBuilding, b => b.Input);
                Add("supply", r.SupplyByBuilding, b => b.Output);
                Add("stored", r.StorageByBuilding, b => b.Charge);
                return sb.ToString();
            }

            private void Render(PowerReport r, bool oneNetwork, float hoursPerDay)
            {
                Root.Clear();
                if (r.Networks.Count == 0)
                {
                    Root.Add(Label(UiParts.T("SettlementStats.UiNoNetworks"), Muted));
                    return;
                }
                var t = r.Total;
                Heading(oneNetwork ? UiParts.T("SettlementStats.UiNetworkTitle", t.Label)
                    : r.Networks.Count == 1 ? UiParts.T("SettlementStats.UiOnePowerNetwork")
                    : UiParts.T("SettlementStats.UiAllPowerNetworks", r.Networks.Count));
                Fact(UiParts.T("SettlementStats.UiProduced"), t.Supply + " hp");
                Fact(UiParts.T("SettlementStats.UiDemand"), t.Demand + " hp");
                Fact(t.Surplus >= 0 ? UiParts.T("SettlementStats.UiSurplus") : UiParts.T("SettlementStats.UiDeficit"), PowerStatsCalculator.Signed(t.Surplus) + " hp");
                Fact(UiParts.T("SettlementStats.UiStoredInBatteries"), t.Capacity > 0
                    ? UiParts.T("SettlementStats.UiChargeDetail", t.Charge, t.Capacity, Math.Round(PowerStatsCalculator.Percent(t.Charge, t.Capacity)), t.Batteries)
                    : UiParts.T("SettlementStats.UiNoBatteries"));
                if (oneNetwork)
                {
                    Fact(UiParts.T("SettlementStats.UiStatus"), PowerStatsCalculator.Status(t, hoursPerDay));
                }
                else
                {
                    // Networks do not share power, so a sum of surpluses would hide a draining one.
                    Fact(UiParts.T("SettlementStats.UiBatteriesLast"), r.FirstEmptyHours.HasValue
                        ? UiParts.T("SettlementStats.UiFirstToRunOut", PowerStatsCalculator.FormatDuration(r.FirstEmptyHours.Value, hoursPerDay), r.Networks.Find(n => n.Id == r.FirstEmptyNetwork).Label)
                        : UiParts.T("SettlementStats.UiNoDrain"));
                }
                Root.Add(Label(UiParts.T("SettlementStats.UiTimeNote", hoursPerDay), Muted, 11));

                Section("type", UiParts.T("SettlementStats.UiDemandByType"), r.DemandByGroup, t.Demand, DemandBar, "hp", b => b.Input);
                Section("demand", UiParts.T("SettlementStats.UiDemandByBuilding"), r.DemandByBuilding, t.Demand, DemandBar, "hp", b => b.Input);
                Section("supply", UiParts.T("SettlementStats.UiProductionByBuilding"), r.SupplyByBuilding, t.Supply, SupplyBar, "hp", b => b.Output);
                Section("stored", UiParts.T("SettlementStats.UiStoredByBuilding"), r.StorageByBuilding, t.Charge, StoreBar, "hph", b => b.Charge);

                if (oneNetwork) return;
                Heading(UiParts.T("SettlementStats.UiNetworksHeading"));
                foreach (var n in r.Networks)
                {
                    var row = Row();
                    row.style.marginLeft = 12;
                    // Widths seen in game (PS-001): 7-digit hph values need about 180 px.
                    row.Add(Width(LinkLabel(n.Label), 180));
                    row.Add(Width(Label(n.Supply + " / " + n.Demand + " hp", Muted), 120));
                    row.Add(Width(Label(PowerStatsCalculator.Signed(n.Surplus) + " hp", n.Surplus < 0 ? DemandBar : SupplyBar), 80));
                    row.Add(Width(Label(n.Capacity > 0 ? n.Charge + " / " + n.Capacity + " hph" : "-", Muted), 190));
                    row.Add(Label(PowerStatsCalculator.Status(n, hoursPerDay), n.HoursUntilEmpty.HasValue || n.Demand > n.Supply ? DemandBar : Muted));
                    if (_byId.TryGetValue(n.Id, out var graph)) Clickable(row, () => _tab.Select(graph));
                    Root.Add(row);
                }
            }

            private static VisualElement Width(VisualElement e, float width)
            {
                e.style.width = width;
                return e;
            }

            private void Heading(string text)
            {
                var label = Label(text, Text, 15);
                label.style.marginTop = 8;
                Root.Add(label);
            }

            private void Fact(string name, string value)
            {
                var row = Row();
                row.style.marginLeft = 12;
                row.Add(Width(Label(name, Muted), 160));
                row.Add(Label(value, Text));
                Root.Add(row);
            }

            private void Section(string section, string title, List<PowerLine> lines, int total, Color color, string unit,
                Func<BuildingSample, int> power)
            {
                if (lines.Count == 0) return;
                Heading(title);
                foreach (var l in lines)
                {
                    var key = section + "|" + l.Name;
                    bool open = _tab._expanded.Contains(key);
                    var row = Row();
                    row.style.marginLeft = 4;
                    var count = l.Active == l.Buildings ? " ×" + l.Buildings : " ×" + l.Buildings + " " + UiParts.T("SettlementStats.UiActiveCount", l.Active);
                    row.Add(Width(Label(open ? "-" : "+", Link, 15), 14));
                    row.Add(Width(LinkLabel(l.Name + count), 254));
                    row.Add(Bar(PowerStatsCalculator.Percent(l.Power, total), color));
                    row.Add(Label(l.Power + " " + unit + (total > 0 ? " (" + Math.Round(PowerStatsCalculator.Percent(l.Power, total)) + "%)" : string.Empty), Muted));
                    Clickable(row, () => _tab.Toggle(key));
                    Root.Add(row);
                    if (open) Members(l, power, unit);
                }
            }

            private void Members(PowerLine line, Func<BuildingSample, int> power, string unit)
            {
                int shown = Math.Min(line.Members.Count, MaxMembersShown);
                for (int i = 0; i < shown; i++)
                {
                    var m = line.Members[i];
                    var row = Row();
                    row.style.marginLeft = 32;
                    var name = m.Building + " »";
                    row.Add(Width(LinkLabel(name, 12), 236));
                    row.Add(Width(Label(m.District ?? UiParts.T("SettlementStats.UiNoDistrict"), Muted, 12), 140));
                    row.Add(Label(power(m) + " " + unit + (power(m) == 0 && !m.IsBattery ? " " + UiParts.T("SettlementStats.UiNotDrawingPower") : string.Empty), Muted, 12));
                    Clickable(row, () => _tab.GoTo(m));
                    Root.Add(row);
                }
                if (line.Members.Count > shown)
                    Root.Add(Width(Label("      " + UiParts.T("SettlementStats.UiMoreMembers", line.Members.Count - shown), Muted, 12), 500));
            }
        }
    }
}
