using System;
using System.Collections.Generic;
using System.Linq;
using Bindito.Core;
using Timberborn.AssetSystem;
using Timberborn.Automation;
using Timberborn.AutomationBuildings;
using Timberborn.BaseComponentSystem;
using Timberborn.BatchControl;
using Timberborn.BlockSystem;
using Timberborn.BlueprintSystem;
using Timberborn.CoreUI;
using Timberborn.DropdownSystem;
using Timberborn.EntityPanelSystem;
using Timberborn.EntitySystem;
using Timberborn.GameDistricts;
using Timberborn.Goods;
using Timberborn.SelectionSystem;
using Timberborn.SingletonSystem;
using Timberborn.ToolSystem;
using UnityEngine;
using UnityEngine.UIElements;
using TimberbornSettlementStats;

namespace TimberbornAutomationOrganizer
{
    public sealed class AutomationOrganizerModuleProvider : IProvider<BatchControlModule>
    {
        // Stock tabs use orders 0-8, 90 (goods) and 91 (population); Good flow 92, Power stats 93,
        // Automation Tools 20. Orders must be unique (the game adds them to a Dictionary). 94 is the old
        // Automation Organizer mod's order too: the tab is skipped while that mod is loaded.
        internal const int TabOrder = 94;
        private readonly AutomationOrganizerTab _tab;

        public AutomationOrganizerModuleProvider(AutomationOrganizerTab tab) { _tab = tab; }

        public BatchControlModule Get()
        {
            var builder = new BatchControlModule.Builder();
            builder.AddTab(_tab, TabOrder);
            return builder.Build();
        }
    }

    // "Automations" tab of the Manage settlement window. Lists every automation (transmitter:
    // sensors, counters, levers, logic) grouped by what it measures, with the buildings that use it.
    // All game reads and writes run on the main thread: reads from UpdateRowItem (LateUpdate),
    // writes only from the player's clicks. The only writes are the player-confirmed "move"
    // (Automatable.SetInput / AutomatorConnection.Connect, the same calls as the game's own panel)
    // and starting the game's own "duplicate object" placement tool for "copy". It never saves.
    public sealed class AutomationOrganizerTab : BatchControlTab
    {
        internal const string LogPrefix = "[AutomationOrganizer] ";
        internal const float RefreshSeconds = 1f;
        internal const string NoDestination = "(pick an automation)";
        private const int MaxLinksShown = 80;
        private const string OwnIcon = "AutomationOrganizer";
        private const string FallbackIcon = "Workplaces";

        // Shared palette and button shape (UiParts): the same look as every Settlement Stats tab.
        private static readonly Color Text = UiParts.Text;
        private static readonly Color Muted = UiParts.Muted;
        private static readonly Color Link = UiParts.Link;
        private static readonly Color Hover = UiParts.Hover;
        private static readonly Color Warn = new Color(0.82f, 0.36f, 0.30f);
        private static readonly Color Picked = new Color(0.46f, 0.70f, 0.34f);
        private static readonly Color SectionBar = new Color(0f, 0f, 0f, 0.28f);
        private static readonly Color Stripe = new Color(1f, 1f, 1f, 0.035f);
        private static readonly Color Rule = new Color(1f, 1f, 1f, 0.12f);
        // Column widths shared by the column titles and the rows, so everything lines up.
        private const float ToggleWidth = 16, NameWidth = 180, TypeWidth = 140, UsesWidth = 165, CountWidth = 34;

        private readonly AutomationIndex _index;
        private readonly CopyAndTake _copyAndTake;
        private readonly BatchControlRowGroupFactory _rowGroups;
        private readonly VisualElementInitializer _initializer;
        private readonly VisualElementLoader _elementLoader;
        private readonly DropdownItemsSetter _dropdownItems;
        private readonly EntitySelectionService _selection;
        private readonly DialogBoxShower _dialogs;
        // Resolved on click, not injected: the batch control box builds its tabs, so a tab that
        // needs IBatchControlBox (or a tool finder that may) in its constructor is a Bindito cycle.
        private readonly IContainer _container;
        private readonly IAssetLoader _assets;
        private readonly DestinationChoices _choices;
        private readonly HashSet<Automator> _expanded = new HashSet<Automator>();
        private readonly HashSet<object> _picked = new HashSet<object>();
        private bool? _ownIconLoads;
        private View _view;
        private Dropdown _dropdown;
        private Button _fallbackButton;
        private Button _moveButton;
        private Label _status;
        // View settings, kept for the whole game session (the tab is a singleton of the game scene).
        private AutomationSort _sort = AutomationSort.Name;
        private bool _descending;
        private string _section; // null: all sections
        private readonly HashSet<string> _collapsedGroups = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<string> _sections = new List<string> { AllSections };
        private readonly List<(Dropdown Dropdown, Button Fallback, IDropdownProvider Choices)> _viewDropdowns = new List<(Dropdown, Button, IDropdownProvider)>();
        private Button _directionButton;
        // Move mode shows the pick boxes and the move row; off by default to keep the list quiet.
        private bool _moveMode;
        private VisualElement _moveRow;
        private Button _moveModeButton;
        private const string AllSections = "all";
        private static readonly string[] SortNames = { "Name", "Usage" };

        public AutomationOrganizerTab(VisualElementLoader visualElementLoader, BatchControlDistrict batchControlDistrict, EventBus eventBus,
            AutomationIndex index, BatchControlRowGroupFactory batchControlRowGroupFactory, VisualElementInitializer initializer,
            DropdownItemsSetter dropdownItems, EntitySelectionService selection, DialogBoxShower dialogs,
            IContainer container, IAssetLoader assetLoader, CopyAndTake copyAndTake)
            : base(visualElementLoader, batchControlDistrict, eventBus)
        {
            _index = index;
            _copyAndTake = copyAndTake;
            _copyAndTake.Changed += () => SetStatus(_copyAndTake.LastResult, Picked);
            _rowGroups = batchControlRowGroupFactory;
            _initializer = initializer;
            _elementLoader = visualElementLoader;
            _dropdownItems = dropdownItems;
            _selection = selection;
            _dialogs = dialogs;
            _container = container;
            _assets = assetLoader;
            _choices = new DestinationChoices(this);
        }

        public override string TabNameLocKey => "AutomationOrganizer.Tab";
        public override string BindingKey => "AutomationOrganizerTab";
        // Automations are wired across districts; the district selector does not apply.
        public override bool IgnoreDistrictSelection => true;

        // The game loads "Sprites/BatchControl/" + TabImage with a throwing Load: check first.
        public override string TabImage
        {
            get
            {
                if (_ownIconLoads == null)
                {
                    _ownIconLoads = _assets.LoadSafe<Sprite>("Sprites/BatchControl/" + OwnIcon) != null;
                    if (_ownIconLoads == false) Debug.LogWarning(LogPrefix + "Tab icon not found; using a stock icon.");
                }
                return _ownIconLoads == true ? OwnIcon : FallbackIcon;
            }
        }

        protected override VisualElement GetHeader()
        {
            var header = new VisualElement();
            header.style.marginTop = 8;
            header.style.marginBottom = 6;
            header.style.paddingLeft = 12;
            header.style.paddingRight = 12;

            // Line 1: what to show (left) and folding / move mode (right).
            var view = Row();
            _viewDropdowns.Clear();
            view.Add(Label("Section", Muted, 12));
            view.Add(ViewDropdown(new ListChoices(() => _sections, () => _section ?? AllSections,
                v => { _section = v == AllSections || !_sections.Contains(v) ? null : v; _view?.RequestRefresh(); }), 140));
            var sortLabel = Label("Sort", Muted, 12);
            sortLabel.style.marginLeft = 16;
            view.Add(sortLabel);
            view.Add(ViewDropdown(new ListChoices(() => SortNames, () => SortNames[(int)_sort],
                v => { _sort = v == SortNames[1] ? AutomationSort.Usage : AutomationSort.Name; _view?.RequestRefresh(); }), 104));
            _directionButton = StyledButton(_descending ? "desc" : "asc", () =>
            {
                _descending = !_descending;
                _directionButton.text = _descending ? "desc" : "asc";
                _view?.RequestRefresh();
            });
            view.Add(_directionButton);
            var spacer = new VisualElement();
            spacer.style.flexGrow = 1;
            view.Add(spacer);
            view.Add(StyledButton("expand all", () => { _collapsedGroups.Clear(); _view?.RequestRefresh(); }));
            view.Add(StyledButton("collapse all", () =>
            {
                _collapsedGroups.UnionWith(_sections.Where(n => n != AllSections));
                _expanded.Clear();
                _view?.RequestRefresh();
            }));
            _moveModeButton = StyledButton("move", () => SetMoveMode(!_moveMode));
            view.Add(_moveModeButton);
            header.Add(view);

            // Line 2 (move mode only): destination and actions.
            _moveRow = Row();
            _moveRow.style.marginTop = 8;
            _moveRow.Add(Label("Move picked to", Muted, 12));
            _dropdown = null;
            _fallbackButton = null;
            try
            {
                // The game's own dropdown (template of the recipe dropdown in Workplaces rows).
                var root = _elementLoader.LoadVisualElement("Game/BatchControl/DropdownBatchControlRowItem");
                _dropdown = root.Q<Dropdown>("Dropdown") ?? throw new InvalidOperationException("No Dropdown in template.");
                root.style.width = 240;
                root.style.marginLeft = 6;
                _moveRow.Add(root);
            }
            catch (Exception e)
            {
                Debug.LogWarning(LogPrefix + "Dropdown unavailable; using a button that cycles automations. " + e);
                _fallbackButton = StyledButton(NoDestination, _choices.Next);
                _moveRow.Add(_fallbackButton);
            }
            _moveButton = StyledButton("Move", () => _view?.ConfirmMove());
            _moveRow.Add(_moveButton);
            _moveRow.Add(StyledButton("Copy + take", () => _view?.StartCopyAndTake()));
            _moveRow.Add(StyledButton("Clear", () => { _picked.Clear(); _view?.RequestRefresh(); }));
            header.Add(_moveRow);

            _status = Label(string.Empty, Muted, 11);
            _status.style.marginTop = 2;
            header.Add(_status);
            ShowMoveMode();
            SetStatus(string.Empty, Muted);
            _initializer.InitializeVisualElement(header);
            _choices.Reset();
            if (_dropdown != null) _dropdownItems.SetItems(_dropdown, _choices);
            foreach (var d in _viewDropdowns) if (d.Dropdown != null) _dropdownItems.SetItems(d.Dropdown, d.Choices);
            // TImprove 4 UI wraps this tab's group too; AutoCollapseManagementGroups opened it empty.
            var services = SettlementStatsServices.Instance;
            if (services != null) TImproveNeutralizer.Watch(header, services.T);
            return header;
        }

        private void SetMoveMode(bool on)
        {
            _moveMode = on;
            if (!on) _picked.Clear();
            ShowMoveMode();
            SetStatus(on ? "Open an automation with + and tick the buildings to move." : string.Empty, Muted);
            _view?.RequestRefresh();
        }

        private void ShowMoveMode()
        {
            if (_moveRow != null) _moveRow.style.display = _moveMode ? DisplayStyle.Flex : DisplayStyle.None;
            if (_moveModeButton == null) return;
            // In-game 0.1.6.0: light text on the light green was unreadable; "move: on" says it in words.
            _moveModeButton.text = _moveMode ? "move: on" : "move";
            _moveModeButton.style.backgroundColor = _moveMode ? UiParts.ActiveWarm : UiParts.ChipOn;
        }

        // The game's dropdown, or a button that cycles the choices if the template is missing.
        private VisualElement ViewDropdown(IDropdownProvider choices, float width)
        {
            try
            {
                var root = _elementLoader.LoadVisualElement("Game/BatchControl/DropdownBatchControlRowItem");
                var dropdown = root.Q<Dropdown>("Dropdown") ?? throw new InvalidOperationException("No Dropdown in template.");
                root.style.width = width;
                root.style.marginLeft = 6;
                _viewDropdowns.Add((dropdown, null, choices));
                return root;
            }
            catch (Exception e)
            {
                Debug.LogWarning(LogPrefix + "Dropdown unavailable; using a cycling button. " + e);
                Button button = null;
                button = StyledButton(choices.GetValue(), () =>
                {
                    var items = choices.Items;
                    choices.SetValue(items[(Math.Max(0, items.ToList().IndexOf(choices.GetValue())) + 1) % items.Count]);
                    button.text = choices.GetValue();
                });
                _viewDropdowns.Add((null, button, choices));
                return button;
            }
        }

        private void ToggleGroup(string name)
        {
            if (!_collapsedGroups.Remove(name)) _collapsedGroups.Add(name);
            _view?.RequestRefresh();
        }

        // Section list follows the categories present; returns true when it changed.
        private bool UpdateSections(List<CategoryGroup> groups)
        {
            var names = new List<string> { AllSections };
            names.AddRange(groups.Select(g => g.Name));
            if (_section != null && !names.Contains(_section)) _section = null;
            if (names.SequenceEqual(_sections)) return false;
            _sections.Clear();
            _sections.AddRange(names);
            return true;
        }

        private sealed class ListChoices : IDropdownProvider
        {
            private readonly Func<IReadOnlyList<string>> _items;
            private readonly Func<string> _get;
            private readonly Action<string> _set;

            internal ListChoices(Func<IReadOnlyList<string>> items, Func<string> get, Action<string> set)
            {
                _items = items;
                _get = get;
                _set = set;
            }

            public IReadOnlyList<string> Items => _items();
            public string GetValue() => _get();

            public void SetValue(string value) => _set(value);
        }

        // One size for every header button (the shared UiParts shape).
        private static Button StyledButton(string text, Action click) => UiParts.ActionButton(text, click);

        protected override IEnumerable<BatchControlRowGroup> GetRowGroups(IEnumerable<EntityComponent> entities)
        {
            _view = new View(this);
            var group = _rowGroups.CreateUnsorted(new BatchControlRow(new VisualElement(), Array.Empty<IBatchControlRowItem>()));
            // The row needs its own root and a height: the game only updates rows whose box overlaps
            // the scroll viewport.
            var rowRoot = new VisualElement();
            rowRoot.style.minHeight = 40;
            group.AddRow(new BatchControlRow(rowRoot, null, () => true, new IBatchControlRowItem[] { _view }));
            yield return group;
        }

        internal static bool Alive(BaseComponent component) => AutomationIndex.Alive(component);

        private void Collect(List<AutomationSample> samples, Dictionary<int, Automator> byId) => _index.Collect(samples, byId);

        private void GoTo(object entity, string what)
        {
            try
            {
                if (entity is BaseComponent component && Alive(component)) _selection.SelectAndFocusOn(component);
            }
            catch (Exception e)
            {
                Debug.LogWarning(LogPrefix + "Could not move to " + what + ". " + e);
            }
        }

        // The game's own "duplicate object" button: closes this window and starts placing a copy.
        // The copy gets the source's settings (DuplicableInitializer -> Duplicator) when placed,
        // costs what a new building costs, and has no buildings bound to it.
        private void Copy(AutomationSample sample)
        {
            try
            {
                var automator = sample.Entity as Automator;
                if (!Alive(automator)) return;
                if (!TryFindPlacementTool(automator, out var activate))
                {
                    SetStatus("\"" + sample.Name + "\" cannot be copied (the game offers no placement tool for it).", Warn);
                    return;
                }
                _index.CloseBatchBox();
                activate();
            }
            catch (Exception e)
            {
                Debug.LogError(LogPrefix + "Copy of " + sample.Name + " failed. " + e);
                SetStatus("Copy failed. See Player.log.", Warn);
            }
        }

        private bool TryFindPlacementTool(BaseComponent entity, out Action activate) => _index.TryFindPlacementTool(entity, out activate);

        private void SetStatus(string text, Color color)
        {
            if (_status == null) return;
            _status.text = text;
            _status.style.color = color;
            _status.style.display = string.IsNullOrEmpty(text) ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private void Toggle(Automator automator)
        {
            if (!_expanded.Remove(automator)) _expanded.Add(automator);
            _view?.RequestRefresh();
        }

        private void Pick(object key)
        {
            if (!_picked.Remove(key)) _picked.Add(key);
            SetStatus(string.Empty, Muted); // an earlier "tick buildings first" no longer applies
            _view?.RequestRefresh();
        }

        private void PickAll(AutomationLine line, bool on)
        {
            foreach (var l in line.Links)
            {
                if (on) _picked.Add(l.Key); else _picked.Remove(l.Key);
            }
            SetStatus(string.Empty, Muted);
            _view?.RequestRefresh();
        }

        private static Label Label(string text, Color color, int size = 13)
        {
            var label = new Label(text);
            label.style.color = color;
            label.style.fontSize = size;
            return label;
        }


        private static VisualElement Row()
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            return row;
        }

        // Long text ends in "..." instead of running into the next column.
        private static VisualElement Clip(VisualElement e)
        {
            e.style.overflow = Overflow.Hidden;
            e.style.textOverflow = TextOverflow.Ellipsis;
            return e;
        }

        private static VisualElement Width(VisualElement e, float width)
        {
            e.style.width = width;
            return e;
        }

        // Clickable rows light up under the pointer; their clickable text is underlined blue (as Power Stats).
        private static VisualElement Clickable(VisualElement element, Action click, Color? rest = null)
        {
            element.RegisterCallback<ClickEvent>(e => { e.StopPropagation(); click(); });
            element.RegisterCallback<PointerEnterEvent>(_ => element.style.backgroundColor = rest.HasValue ? Color.Lerp(rest.Value, Color.white, 0.08f) : Hover);
            element.RegisterCallback<PointerLeaveEvent>(_ =>
            {
                if (rest.HasValue) element.style.backgroundColor = rest.Value;
                else element.style.backgroundColor = StyleKeyword.Null;
            });
            return element;
        }

        // Destination choices: a placeholder, then every automation as "Name (Type)".
        private sealed class DestinationChoices : IDropdownProvider
        {
            private readonly AutomationOrganizerTab _tab;
            private readonly List<string> _items = new List<string> { NoDestination };
            private readonly Dictionary<string, Automator> _byLabel = new Dictionary<string, Automator>(StringComparer.Ordinal);
            internal Automator Selected;

            internal DestinationChoices(AutomationOrganizerTab tab) { _tab = tab; }

            public IReadOnlyList<string> Items => _items;

            public string GetValue()
            {
                foreach (var pair in _byLabel) if (pair.Value == Selected) return pair.Key;
                return NoDestination;
            }

            public void SetValue(string value)
            {
                Selected = value != null && _byLabel.TryGetValue(value, out var a) ? a : null;
                _tab._view?.RequestRefresh();
            }

            internal void Reset()
            {
                _items.Clear();
                _items.Add(NoDestination);
                _byLabel.Clear();
                Selected = null;
            }

            // Returns true when the list changed (the dropdown must be refilled).
            internal bool Update(List<CategoryGroup> groups)
            {
                var labels = new List<string> { NoDestination };
                _byLabel.Clear();
                foreach (var g in groups)
                {
                    foreach (var a in g.Automations)
                    {
                        var label = a.Sample.Name + " (" + a.Sample.Type + ", " + g.Name + ")";
                        for (int n = 2; _byLabel.ContainsKey(label); n++) label = a.Sample.Name + " #" + n + " (" + a.Sample.Type + ", " + g.Name + ")";
                        _byLabel[label] = (Automator)a.Sample.Entity;
                        labels.Add(label);
                    }
                }
                if (Selected != null && !_byLabel.ContainsValue(Selected)) Selected = null;
                if (labels.SequenceEqual(_items)) return false;
                _items.Clear();
                _items.AddRange(labels);
                return true;
            }

            internal void Next()
            {
                int index = (_items.IndexOf(GetValue()) + 1) % _items.Count;
                SetValue(_items[index]);
            }
        }

        private sealed class View : IBatchControlRowItem, IUpdatableBatchControlRowItem
        {
            private readonly AutomationOrganizerTab _tab;
            private readonly List<AutomationSample> _samples = new List<AutomationSample>();
            private readonly Dictionary<int, Automator> _byId = new Dictionary<int, Automator>();
            private List<CategoryGroup> _groups = new List<CategoryGroup>();
            private float _nextRefresh;
            private string _signature;
            private bool _failed;

            public View(AutomationOrganizerTab tab)
            {
                _tab = tab;
                Root = new VisualElement();
                Root.style.flexDirection = FlexDirection.Column;
                Root.style.paddingLeft = 12;
                Root.style.paddingRight = 12;
                Root.style.paddingBottom = 8;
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
                    Debug.LogError(LogPrefix + "Refresh failed; tab disabled until reopened. " + exception);
                    Root.Clear();
                    Root.Add(Label("Automation organizer failed to load. See Player.log.", Warn));
                }
            }

            private void Refresh()
            {
                _samples.Clear();
                _byId.Clear();
                _tab.Collect(_samples, _byId);
                _groups = AutomationModel.Build(_samples, _tab._sort, _tab._descending);
                // Drop picks whose connection is gone (building demolished, rewired elsewhere).
                var live = new HashSet<object>(_samples.SelectMany(s => s.Links).Select(l => l.Key));
                _tab._picked.RemoveWhere(k => !live.Contains(k));
                _tab._expanded.RemoveWhere(a => !_byId.ContainsValue(a));
                UpdateHeader();
                var expandedIds = new HashSet<int>(_byId.Where(p => _tab._expanded.Contains(p.Value)).Select(p => p.Key));
                var signature = AutomationModel.Signature(_groups, expandedIds, _tab._picked)
                    + "|" + _tab._section + "|" + _tab._moveMode + "|" + string.Join(",", _tab._collapsedGroups.OrderBy(n => n, StringComparer.Ordinal));
                if (signature == _signature) return;
                _signature = signature;
                Render(expandedIds);
            }

            private void UpdateHeader()
            {
                if (_tab._choices.Update(_groups) && _tab._dropdown != null)
                {
                    _tab._dropdown.ClearItems();
                    _tab._dropdownItems.SetItems(_tab._dropdown, _tab._choices);
                }
                _tab._dropdown?.UpdateSelectedValue();
                if (_tab._fallbackButton != null) _tab._fallbackButton.text = _tab._choices.GetValue();
                if (_tab._moveButton != null) _tab._moveButton.text = "Move " + _tab._picked.Count + " picked";
                bool sectionsChanged = _tab.UpdateSections(_groups);
                foreach (var d in _tab._viewDropdowns)
                {
                    if (d.Dropdown != null)
                    {
                        if (sectionsChanged) { d.Dropdown.ClearItems(); _tab._dropdownItems.SetItems(d.Dropdown, d.Choices); }
                        d.Dropdown.UpdateSelectedValue();
                    }
                    if (d.Fallback != null) d.Fallback.text = d.Choices.GetValue();
                }
            }

            internal void ConfirmMove()
            {
                var dest = _tab._choices.Selected;
                if (_tab._picked.Count == 0) { _tab.SetStatus("Tick buildings first: open an automation with + and click its buildings.", Warn); return; }
                int destId = _byId.FirstOrDefault(p => p.Value == dest).Key;
                if (dest == null || destId == 0) { _tab.SetStatus("Choose the automation to move them to in the dropdown.", Warn); return; }
                var plan = AutomationModel.PlanMove(_samples, _tab._picked, destId);
                if (plan.Steps.Count == 0)
                {
                    _tab.SetStatus("Nothing to move: " + plan.AlreadyThere + " already use it, " + plan.WouldLoop + " would loop.", Warn);
                    return;
                }
                _tab._dialogs.Create()
                    .SetMessage(AutomationModel.Describe(plan))
                    .SetConfirmButton(() => Apply(plan, dest), "Move")
                    .SetDefaultCancelButton()
                    .Show();
            }

            // Re-checks every step against the live game before changing it: the dialog may have
            // stayed open while buildings were demolished or rewired.
            private void Apply(MovePlan plan, Automator dest)
            {
                _tab._index.ApplyMove(plan, dest, out int moved, out int skipped);
                _tab.SetStatus("Moved " + moved + " to \"" + plan.Destination.Name + "\"" + (skipped > 0 ? "; " + skipped + " skipped (changed meanwhile, see Player.log)." : ". Not saved."), skipped > 0 ? Warn : Picked);
                _tab._picked.Clear();
                RequestRefresh();
            }

            // Copy + take: the ticked buildings must all use one automation; it is copied.
            internal void StartCopyAndTake()
            {
                if (_tab._picked.Count == 0) { _tab.SetStatus("Tick buildings first: open an automation with + and click its buildings.", Warn); return; }
                var sources = _samples.Where(s => s.Links.Any(l => l.Key != null && _tab._picked.Contains(l.Key))).ToList();
                if (sources.Count != 1) { _tab.SetStatus("Tick buildings of one automation only: that automation is the one copied.", Warn); return; }
                var source = (Automator)sources[0].Entity;
                var keys = sources[0].Links.Where(l => l.Key != null && _tab._picked.Contains(l.Key)).Select(l => l.Key).ToList();
                if (_tab._copyAndTake.Start(source, keys, out var error))
                {
                    _tab._picked.Clear();
                    _tab.SetStatus("Place the copy of \"" + sources[0].Name + "\"; Escape cancels and nothing moves.", Picked);
                }
                else _tab.SetStatus(error, Warn);
            }

            private void Render(HashSet<int> expandedIds)
            {
                Root.Clear();
                if (_groups.Count == 0)
                {
                    Root.Add(Label("No automations yet. Build a sensor, counter, lever or relay first.", Muted));
                    return;
                }
                Root.Add(ColumnTitles());
                foreach (var g in _groups)
                {
                    if (_tab._section != null && g.Name != _tab._section) continue;
                    bool closed = _tab._collapsedGroups.Contains(g.Name);
                    var bar = Row();
                    bar.style.marginTop = 10;
                    bar.style.marginBottom = 2;
                    bar.style.paddingTop = 5;
                    bar.style.paddingBottom = 5;
                    bar.style.paddingLeft = 8; // gap between the color stripe and the +/- toggle
                    bar.style.backgroundColor = SectionBar;
                    // Same color as the building panel's tag for this group.
                    bar.style.borderLeftWidth = 6;
                    bar.style.borderLeftColor = CategoryColors.OnScreen(CategoryColors.Of(g.Name));
                    bar.Add(Width(Label(closed ? "+" : "-", Muted, 14), ToggleWidth));
                    var title = Label(g.Name, Text, 14);
                    title.style.unityFontStyleAndWeight = FontStyle.Bold;
                    bar.Add(title);
                    var count = Label(g.Automations.Count + (g.Automations.Count == 1 ? " automation" : " automations") + " · " + g.Buildings + " links", Muted, 12);
                    count.style.marginLeft = 10;
                    bar.Add(count);
                    var name = g.Name;
                    Clickable(bar, () => _tab.ToggleGroup(name), SectionBar);
                    Root.Add(bar);
                    if (closed) continue;
                    int i = 0;
                    foreach (var a in g.Automations) Automation(a, expandedIds.Contains(a.Sample.Id), i++ % 2 == 1);
                }
            }

            private static VisualElement ColumnTitles()
            {
                var row = Row();
                row.style.marginTop = 4;
                row.style.paddingBottom = 4;
                row.style.paddingLeft = 14; // lines up with the section bars (stripe + gap)
                row.style.borderBottomWidth = 1;
                row.style.borderBottomColor = Rule;
                row.Add(Width(new VisualElement(), ToggleWidth));
                row.Add(Width(Label("Automation", Muted, 11), NameWidth));
                row.Add(Width(Label("Type", Muted, 11), TypeWidth));
                row.Add(Width(Label("Used by", Muted, 11), UsesWidth));
                var n = Width(Label("Links", Muted, 11), CountWidth);
                n.style.unityTextAlign = TextAnchor.MiddleRight;
                row.Add(n);
                return row;
            }

            private void Automation(AutomationLine a, bool open, bool stripe)
            {
                var s = a.Sample;
                var automator = (Automator)s.Entity;
                var row = Row();
                row.style.paddingTop = 3;
                row.style.paddingBottom = 3;
                row.style.paddingLeft = 14;
                row.style.paddingRight = 6;
                var rest = stripe ? Stripe : (Color?)null;
                if (rest.HasValue) row.style.backgroundColor = rest.Value;
                bool hasLinks = a.Links.Count > 0;
                row.Add(Width(Label(hasLinks ? (open ? "-" : "+") : string.Empty, Muted, 14), ToggleWidth));
                var name = Label(s.Name + (s.Finished ? string.Empty : " (unfinished)"), Link, 13);
                var nameCell = Clip(Width(name, NameWidth));
                nameCell.style.paddingRight = 8; // keeps a gap before "Type" when the name is cut
                row.Add(nameCell);
                var type = Clip(Width(Label(s.Type, Muted, 12), TypeWidth));
                type.style.paddingRight = 6; // keeps a gap before "Used by" when the type is cut
                row.Add(type);
                row.Add(Clip(Width(Label(hasLinks ? AutomationModel.Uses(a) : "not used", hasLinks ? Text : Muted, 12), UsesWidth)));
                var count = Width(Label(hasLinks ? a.Links.Count.ToString() : "-", hasLinks ? Text : Muted, 12), CountWidth);
                count.style.unityTextAlign = TextAnchor.MiddleRight;
                row.Add(count);
                // Row actions stay muted until the pointer is on the row.
                var go = Action("go to", () => _tab.GoTo(automator, s.Name));
                var copy = Action("copy", () => _tab.Copy(s));
                row.Add(go);
                row.Add(copy);
                row.RegisterCallback<PointerEnterEvent>(_ => { go.style.color = Link; copy.style.color = Link; name.text = "<u>" + name.text + "</u>"; });
                row.RegisterCallback<PointerLeaveEvent>(_ => { go.style.color = Muted; copy.style.color = Muted; name.text = name.text.Replace("<u>", string.Empty).Replace("</u>", string.Empty); });
                Clickable(row, () => _tab.Toggle(automator), rest);
                Root.Add(row);
                if (open) Links(a);
            }

            private static Label Action(string text, Action click)
            {
                var label = Label(text, Muted, 12);
                label.style.marginLeft = 12;
                label.RegisterCallback<ClickEvent>(e => { e.StopPropagation(); click(); });
                return label;
            }

            private void Links(AutomationLine a)
            {
                var list = new VisualElement();
                list.style.marginLeft = 14 + ToggleWidth + 6;
                list.style.marginTop = 2;
                list.style.marginBottom = 6;
                list.style.paddingLeft = 8;
                list.style.borderLeftWidth = 2;
                list.style.borderLeftColor = Rule;
                Root.Add(list);
                bool move = _tab._moveMode;
                if (move)
                {
                    var all = Row();
                    all.Add(Clickable(Label("tick all", Link, 11), () => _tab.PickAll(a, true)));
                    var none = Label("tick none", Link, 11);
                    none.style.marginLeft = 10;
                    all.Add(Clickable(none, () => _tab.PickAll(a, false)));
                    list.Add(all);
                }
                int shown = Math.Min(a.Links.Count, MaxLinksShown);
                for (int i = 0; i < shown; i++)
                {
                    var l = a.Links[i];
                    bool picked = _tab._picked.Contains(l.Key);
                    var row = Row();
                    if (move) row.Add(Width(Label(picked ? "[x]" : "[ ]", picked ? Picked : Muted, 12), 24));
                    var label = Label(l.ReceiverAutomation.HasValue ? (l.Name ?? l.Building) + " (automation)" : l.Building, Text, 12);
                    row.Add(Clip(Width(label, NameWidth + TypeWidth - 30)));
                    row.Add(Label(l.District ?? string.Empty, Muted, 11));
                    var key = l.Key;
                    var entity = l.Entity;
                    var what = l.Building;
                    // Move mode: the whole row ticks (in game, clicking the name to tick moved the camera).
                    // Otherwise the row moves the camera.
                    Clickable(row, move ? (Action)(() => _tab.Pick(key)) : () => _tab.GoTo(entity, what));
                    row.RegisterCallback<PointerEnterEvent>(_ => label.style.color = Link);
                    row.RegisterCallback<PointerLeaveEvent>(_ => label.style.color = Text);
                    list.Add(row);
                }
                if (a.Links.Count > shown)
                    list.Add(Label("+ " + (a.Links.Count - shown) + " more" + (move ? " (tick all still ticks them)" : string.Empty), Muted, 11));
            }

        }
    }
}
