using System;
using System.Collections.Generic;
using System.Text;
using Timberborn.AssetSystem;
using Timberborn.BatchControl;
using Timberborn.CoreUI;
using Timberborn.EntitySystem;
using Timberborn.GameDistricts;
using Timberborn.Goods;
using Timberborn.InventorySystem;
using Timberborn.ResourceCountingSystem;
using Timberborn.SingletonSystem;
using UnityEngine;
using UnityEngine.UIElements;

namespace TimberbornSettlementStats
{
    // "Good flow" tab of the Manage settlement window. All game reads happen in UpdateRowItem,
    // which the batch control box calls from LateUpdate on the main thread; refresh is throttled.
    public sealed class GoodFlowTab : BatchControlTab
    {
        internal const float RefreshSeconds = 2f;
        private const int MaxEntriesPerGood = 12;

        private readonly BatchControlDistrict _district;
        private readonly DistrictCenterRegistry _districts;
        private readonly ResourceCountingService _counting;
        private readonly IGoodService _goods;
        private readonly SettlementStatsServices _services;
        private readonly BatchControlRowGroupFactory _rowGroups;
        private readonly IAssetLoader _assets;
        private string _filter = string.Empty;
        private View _view;
        private Label _countLabel;
        private string _group;
        private GoodFlowSortKey _sort;
        private bool _descending;
        internal const string FlowScope = "flow";

        public GoodFlowTab(VisualElementLoader visualElementLoader, BatchControlDistrict batchControlDistrict, EventBus eventBus,
            DistrictCenterRegistry districtCenterRegistry, ResourceCountingService resourceCountingService, IGoodService goodService,
            SettlementStatsServices services, BatchControlRowGroupFactory batchControlRowGroupFactory, IAssetLoader assetLoader)
            : base(visualElementLoader, batchControlDistrict, eventBus)
        {
            _assets = assetLoader;
            _district = batchControlDistrict;
            _districts = districtCenterRegistry;
            _counting = resourceCountingService;
            _goods = goodService;
            _services = services;
            _rowGroups = batchControlRowGroupFactory;
        }

        public override string TabNameLocKey => "SettlementStats.GoodFlowTab";

        // Own icon (mod Sprites/BatchControl/SettlementStatsGoodFlow.png). The game loads
        // "Sprites/BatchControl/" + TabImage with a throwing Load, so check first and fall back.
        internal const string OwnIcon = "SettlementStatsGoodFlow";
        internal const string FallbackIcon = "PopulationStatistics";
        private bool? _ownIconLoads;

        public override string TabImage
        {
            get
            {
                if (_ownIconLoads == null)
                {
                    _ownIconLoads = _assets.LoadSafe<Sprite>("Sprites/BatchControl/" + OwnIcon) != null;
                    if (_ownIconLoads == false) Debug.LogWarning(SettlementStatsModStarter.LogPrefix + "Tab icon not found; using a stock icon.");
                }
                return _ownIconLoads == true ? OwnIcon : FallbackIcon;
            }
        }
        public override string BindingKey => "SettlementStatsGoodFlowTab";

        protected override VisualElement GetHeader()
        {
            // Same layout as the other tabs: search row, filters row, sort row.
            var header = SettlementStatsServices.Bar();
            Action changed = () => _view?.RequestRefresh();
            Action showChips = null;
            TextField field = null;
            header.Add(_services.SearchRow(_filter, _services.T("SettlementStats.FilterPlaceholder"), text =>
            {
                _filter = text;
                changed();
            }, () =>
            {
                _filter = string.Empty;
                _group = null;
                field.SetValueWithoutNotify(string.Empty);
                showChips?.Invoke();
                changed();
            }, out field, out _countLabel));
            var filters = SettlementStatsServices.BarRow();
            filters.Add(SettlementStatsServices.RowLabel(_services.T("SettlementStats.Filters") + ":"));
            showChips = _services.AddGroupChips(filters, id => _group != null && id != _group, id =>
            {
                _group = id == _group ? null : id;
                changed();
            });
            header.Add(filters);
            var sorting = SettlementStatsServices.BarRow();
            sorting.Add(SettlementStatsServices.CycleButton(() => _services.T(_descending ? "SettlementStats.Descending" : "SettlementStats.Ascending"),
                () => _descending = !_descending, changed));
            // Good flow is our own tab, which TImprove 4 UI never manages: always collapsible.
            GroupCollapse.AddBarButtons(sorting, FlowScope, _services.T, always: true);
            header.Add(sorting);
            _services.Initialize(header);
            // After Initialize, like the building tabs' dropdowns (no double initialization).
            var keys = (GoodFlowSortKey[])Enum.GetValues(typeof(GoodFlowSortKey));
            sorting.Insert(0, _services.GameDropdown(_services.T("SettlementStats.SortBy"), keys, key => _services.T("SettlementStats.FlowSort" + key),
                () => _sort, v => { _sort = v; changed(); }, 150, out _, out _));
            // TImprove 4 UI wraps this tab's one group in its own collapsible panel too (seen in game).
            TImproveNeutralizer.Watch(header, _services.T);
            return header;
        }

        protected override IEnumerable<BatchControlRowGroup> GetRowGroups(IEnumerable<EntityComponent> entities)
        {
            _view = new View(this);
            var group = _rowGroups.CreateUnsorted(new BatchControlRow(new VisualElement(), Array.Empty<IBatchControlRowItem>()));
            // The row needs its own root: the game adds each item's Root into the row's Root when the
            // row is shown, so reusing _view.Root threw "Cannot insert element as its own child".
            // The game updates (and first shows) a row only while its box overlaps the scroll viewport
            // (BatchControlRowGroup.Contains). An empty row has height 0 and never qualified without
            // TImprove 4 UI, which hosts rows its own way (seen in game): give it a height.
            var rowRoot = new VisualElement();
            rowRoot.style.minHeight = 40;
            group.AddRow(new BatchControlRow(rowRoot, null, () => true, new IBatchControlRowItem[] { _view }));
            yield return group;
        }

        private sealed class View : IBatchControlRowItem, IUpdatableBatchControlRowItem
        {
            private readonly GoodFlowTab _tab;
            private readonly GoodFlowAggregator _aggregator = new GoodFlowAggregator();
            private readonly HashSet<string> _seen = new HashSet<string>(StringComparer.Ordinal);
            private float _nextRefresh;
            private string _lastSignature;
            private bool _failed;

            public View(GoodFlowTab tab)
            {
                _tab = tab;
                Root = new VisualElement();
                Root.style.flexDirection = FlexDirection.Column;
                Root.style.paddingLeft = 8;
                Root.style.paddingRight = 8;
            }

            public VisualElement Root { get; }

            public void RequestRefresh() => _nextRefresh = 0f;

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
                    // Report once and stop refreshing instead of throwing every frame.
                    _failed = true;
                    Debug.LogError(SettlementStatsModStarter.LogPrefix + "Good flow refresh failed; tab disabled until reopened. " + exception);
                    Root.Clear();
                    Root.Add(UiParts.Label(UiParts.T("SettlementStats.UiGoodFlowLoadFailed"), UiParts.ConsumeBar));
                }
            }

            private void Refresh()
            {
                long perf = Perf.Start();
                RefreshCore();
                Perf.Stop("goodflow.refresh", perf);
            }

            private void RefreshCore()
            {
                var selected = _tab._district.SelectedDistrict;
                long collect = Perf.Start();
                _aggregator.Clear();
                if (selected != null)
                {
                    Collect(selected);
                }
                else
                {
                    foreach (var center in _tab._districts.FinishedDistrictCenters) Collect(center);
                }

                Perf.Stop("goodflow.collect", collect);
                var summaries = _aggregator.Build(id =>
                {
                    var spec = _tab._goods.GetGoodOrNull(id);
                    return (_tab._group == null || spec?.GoodGroupId == _tab._group)
                        && GoodFlowAggregator.MatchesFilter(_tab._filter, id, spec?.PluralDisplayName?.Value);
                });
                var signature = SortGoods(selected, summaries) + Signature(selected, summaries);
                if (signature == _lastSignature) return;
                _lastSignature = signature;
                long render = Perf.Start();
                if (_tab._countLabel != null)
                    _tab._countLabel.text = string.Format(_tab._services.T("SettlementStats.Shown"), summaries.Count, _aggregator.Build(_ => true).Count);
                Render(selected, summaries);
                Perf.Stop("goodflow.render", render);
            }

            private void Collect(DistrictCenter center)
            {
                var registry = center.GetComponent<DistrictInventoryRegistry>();
                if (registry == null) return;
                foreach (var inventory in registry.Inventories)
                {
                    if (inventory == null || !inventory.Enabled) continue;
                    var label = inventory.GetComponent<LabeledEntity>();
                    var building = label != null ? label.DisplayName : inventory.ComponentName;
                    _seen.Clear();
                    foreach (var allowed in inventory.AllowedGoods)
                    {
                        var id = allowed.StorableGood.GoodId;
                        if (!_seen.Add(id)) continue;
                        // LimitedAmount applies the building's good selection (e.g. a warehouse set
                        // to one good): other goods get 0, so only the chosen good's share counts.
                        _aggregator.Add(id, building, inventory.Takes(id), inventory.Gives(id),
                            inventory.AmountInStock(id), Math.Min(allowed.Amount, inventory.LimitedAmount(id)), inventory.ReservedCapacity(id));
                    }
                    foreach (var stock in inventory.Stock)
                    {
                        // Stock of a good the inventory no longer allows (e.g. after a recipe change).
                        if (_seen.Add(stock.GoodId))
                            _aggregator.Add(stock.GoodId, building, false, false, stock.Amount, 0, 0);
                    }
                }
            }

            private readonly List<GoodFlowSortRow> _sortRows = new List<GoodFlowSortRow>();

            // Orders summaries by the chosen key; returns the sort values, so a change re-renders.
            private string SortGoods(DistrictCenter selected, List<GoodFlowSummary> summaries)
            {
                _sortRows.Clear();
                foreach (var summary in summaries)
                {
                    var count = selected != null
                        ? _tab._counting.GetDistrictResourceCounter(selected).GetResourceCount(summary.GoodId)
                        : _tab._counting.GetGlobalResourceCount(summary.GoodId);
                    _sortRows.Add(new GoodFlowSortRow
                    {
                        Name = _tab._goods.GetGoodOrNull(summary.GoodId)?.PluralDisplayName?.Value ?? summary.GoodId,
                        InBuildings = summary.Stock,
                        Stockpiled = count.StockpiledStock,
                        Carried = count.CarriedToStockpilesStock + count.CarriedToProcessors,
                        Processing = count.StockUnderProcessing,
                    });
                }
                var order = GoodFlowSortRow.Order(_sortRows, _tab._sort, _tab._descending);
                var sorted = new List<GoodFlowSummary>(summaries.Count);
                var sb = new StringBuilder().Append(_tab._sort).Append(_tab._descending).Append(_tab._group);
                foreach (int i in order)
                {
                    sorted.Add(summaries[i]);
                    if (_tab._sort != GoodFlowSortKey.Name && _tab._sort != GoodFlowSortKey.InBuildings) sb.Append(',').Append(_sortRows[i].Value(_tab._sort));
                }
                summaries.Clear();
                summaries.AddRange(sorted);
                return sb.ToString();
            }

            private static string Signature(DistrictCenter selected, List<GoodFlowSummary> summaries)
            {
                var sb = new StringBuilder(selected != null ? selected.DistrictName : "*");
                foreach (var s in summaries)
                {
                    sb.Append('|').Append(s.GoodId);
                    foreach (var e in s.Entries)
                        sb.Append(';').Append(e.Building).Append((int)e.Role).Append(',').Append(e.Buildings)
                          .Append(',').Append(e.Stock).Append(',').Append(e.Capacity).Append(',').Append(e.Incoming);
                }
                return sb.ToString();
            }

            // Measured in game: rebuilding every good's rows took ~15 ms per redraw (up to
            // 32 ms with the game running), every 2 s. Each good's block is now built once and kept:
            // a redraw re-orders the blocks, sets the changed numbers in place and rebuilds a good's
            // rows only when its list of buildings changed.
            private sealed class Block
            {
                internal VisualElement Title, Entries;
                internal Label Totals;
                internal object Collapse;
                internal string Shape;
                internal readonly List<(VisualElement fill, Label numbers)> Rows = new List<(VisualElement, Label)>();
            }

            private readonly Dictionary<string, Block> _blocks = new Dictionary<string, Block>(StringComparer.Ordinal);
            private readonly StringBuilder _shape = new StringBuilder();

            private void Render(DistrictCenter selected, List<GoodFlowSummary> summaries)
            {
                Root.Clear();
                if (summaries.Count == 0)
                {
                    Root.Add(UiParts.Label(UiParts.T("SettlementStats.UiNoMatchingGoods"), UiParts.Muted));
                    return;
                }
                GroupCollapse.BeginScope(FlowScope);
                foreach (var summary in summaries)
                {
                    if (_blocks.TryGetValue(summary.GoodId, out var block)) GroupCollapse.Keep(FlowScope, block.Collapse);
                    else _blocks.Add(summary.GoodId, block = BuildBlock(summary.GoodId));
                    var count = selected != null
                        ? _tab._counting.GetDistrictResourceCounter(selected).GetResourceCount(summary.GoodId)
                        : _tab._counting.GetGlobalResourceCount(summary.GoodId);
                    block.Totals.text = "   " + UiParts.T("SettlementStats.UiGoodFlowTotals", summary.Stock, summary.Capacity, count.StockpiledStock, count.CarriedToStockpilesStock + count.CarriedToProcessors, count.StockUnderProcessing);
                    UpdateEntries(block, summary);
                    Root.Add(block.Title);
                    Root.Add(block.Entries);
                }
            }

            private Block BuildBlock(string goodId)
            {
                var block = new Block();
                var good = _tab._goods.GetGoodOrNull(goodId);
                var title = UiParts.Row();
                title.style.marginTop = 8;
                var icon = good?.Icon?.Asset;
                if (icon != null)
                {
                    var image = new Image { sprite = icon };
                    image.style.width = 20;
                    image.style.height = 20;
                    image.style.marginRight = 4;
                    title.Add(image);
                }
                var goodLabel = UiParts.Label(good?.PluralDisplayName?.Value ?? goodId, UiParts.Text, 15);
                _tab._services.Recipes?.Register(goodLabel, goodId);
                title.Add(goodLabel);
                block.Totals = UiParts.Label(string.Empty, UiParts.Muted);
                title.Add(block.Totals);
                block.Title = title;
                var entries = new VisualElement();
                block.Entries = entries;
                var key = "flow:" + goodId;
                Action collapse = () => entries.style.display = GroupCollapse.Book.IsCollapsed(key) ? DisplayStyle.None : DisplayStyle.Flex;
                block.Collapse = GroupCollapse.Register(FlowScope, key, title, collapse, always: true);
                collapse();
                return block;
            }

            // Same buildings in the same order: only the bars and numbers change. Otherwise rebuild.
            private void UpdateEntries(Block block, GoodFlowSummary summary)
            {
                int shown = Math.Min(summary.Entries.Count, MaxEntriesPerGood);
                _shape.Clear();
                for (int i = 0; i < shown; i++)
                {
                    var e = summary.Entries[i];
                    _shape.Append(e.Building).Append('|').Append((int)e.Role).Append('|').Append(e.Buildings).Append(';');
                }
                _shape.Append(summary.Entries.Count - shown);
                var shape = _shape.ToString();
                if (shape != block.Shape)
                {
                    block.Shape = shape;
                    block.Entries.Clear();
                    block.Rows.Clear();
                    for (int i = 0; i < shown; i++)
                    {
                        block.Entries.Add(EntryRow(summary.Entries[i], summary.MaxEntryStockOrCapacity, out var fill, out var numbers));
                        block.Rows.Add((fill, numbers));
                    }
                    if (summary.Entries.Count > shown)
                        block.Entries.Add(UiParts.Label("      " + UiParts.T("SettlementStats.UiMoreItems", summary.Entries.Count - shown), UiParts.Muted));
                    return;
                }
                for (int i = 0; i < shown; i++)
                {
                    var e = summary.Entries[i];
                    var (fill, numbers) = block.Rows[i];
                    fill.style.width = Length.Percent(GoodFlowAggregator.BarPercent(e.Stock, summary.MaxEntryStockOrCapacity));
                    var text = Numbers(e);
                    if (numbers.text != text) numbers.text = text;
                }
            }

            private static string Numbers(GoodFlowEntry entry) =>
                entry.Incoming > 0 ? UiParts.T("SettlementStats.UiIncoming", entry.Stock, entry.Capacity, entry.Incoming) : $"{entry.Stock}/{entry.Capacity}";

            private VisualElement EntryRow(GoodFlowEntry entry, int max, out VisualElement fill, out Label numbersLabel)
            {
                var row = UiParts.Row();
                row.style.marginLeft = 24;
                string role;
                Color color;
                switch (entry.Role)
                {
                    case GoodFlowRole.Consumes: role = _tab._services.T("SettlementStats.Consumes"); color = UiParts.ConsumeBar; break;
                    case GoodFlowRole.Supplies: role = _tab._services.T("SettlementStats.Supplies"); color = UiParts.SupplyBar; break;
                    default: role = _tab._services.T("SettlementStats.Holds"); color = UiParts.StoreBar; break;
                }
                var roleLabel = UiParts.Label(role, color);
                roleLabel.style.width = 80;
                row.Add(roleLabel);
                var name = UiParts.Label(entry.Buildings > 1 ? $"{entry.Building} ×{entry.Buildings}" : entry.Building, UiParts.Text);
                name.style.width = 220;
                row.Add(name);
                var track = UiParts.Bar(GoodFlowAggregator.BarPercent(entry.Stock, max), color, 180);
                fill = track[0];
                row.Add(track);
                numbersLabel = UiParts.Label(Numbers(entry), UiParts.Muted);
                row.Add(numbersLabel);
                return row;
            }
        }
    }
}
