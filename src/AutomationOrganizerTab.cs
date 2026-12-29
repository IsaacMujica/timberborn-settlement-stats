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
        private const int MaxHealthRows = 20;
        private const int MaxWhyDepth = 6; // transmitters below the automation shown in a "why?" tree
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
        // The health row whose "why?" tree is open (its Entity); null when closed.
        private object _why;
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
            view.Add(Label(UiParts.T("SettlementStats.UiSection"), Muted, 12));
            view.Add(ViewDropdown(new ListChoices(() => _sections, () => _section ?? AllSections,
                v => { _section = v == AllSections || !_sections.Contains(v) ? null : v; _view?.RequestRefresh(); }), 140));
            var sortLabel = Label(UiParts.T("SettlementStats.UiSort"), Muted, 12);
            sortLabel.style.marginLeft = 16;
            view.Add(sortLabel);
            view.Add(ViewDropdown(new ListChoices(() => SortNames, () => SortNames[(int)_sort],
                v => { _sort = v == SortNames[1] ? AutomationSort.Usage : AutomationSort.Name; _view?.RequestRefresh(); }), 104));
            _directionButton = StyledButton(DirectionText(), () =>
            {
                _descending = !_descending;
                _directionButton.text = DirectionText();
                _view?.RequestRefresh();
            });
            view.Add(_directionButton);
            var spacer = new VisualElement();
            spacer.style.flexGrow = 1;
            view.Add(spacer);
            view.Add(StyledButton(UiParts.T("SettlementStats.UiExpandAll"), () => { _collapsedGroups.Clear(); _view?.RequestRefresh(); }));
            view.Add(StyledButton(UiParts.T("SettlementStats.UiCollapseAll"), () =>
            {
                _collapsedGroups.UnionWith(_sections.Where(n => n != AllSections));
                _expanded.Clear();
                _view?.RequestRefresh();
            }));
            _moveModeButton = StyledButton(UiParts.T("SettlementStats.UiMoveMode"), () => SetMoveMode(!_moveMode));
            view.Add(_moveModeButton);
            header.Add(view);

            // Line 2 (move mode only): destination and actions.
            _moveRow = Row();
            _moveRow.style.marginTop = 8;
            _moveRow.Add(Label(UiParts.T("SettlementStats.UiMovePickedTo"), Muted, 12));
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
            _moveButton = StyledButton(UiParts.T("SettlementStats.UiMove"), () => _view?.ConfirmMove());
            _moveRow.Add(_moveButton);
            _moveRow.Add(StyledButton(UiParts.T("SettlementStats.UiCopyAndTake"), () => _view?.StartCopyAndTake()));
            _moveRow.Add(StyledButton(UiParts.T("SettlementStats.UiClear"), () => { _picked.Clear(); _view?.RequestRefresh(); }));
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
            SetStatus(on ? UiParts.T("SettlementStats.UiMoveHint") : string.Empty, Muted);
            _view?.RequestRefresh();
        }

        private void ShowMoveMode()
        {
            if (_moveRow != null) _moveRow.style.display = _moveMode ? DisplayStyle.Flex : DisplayStyle.None;
            if (_moveModeButton == null) return;
            // In-game 0.1.6.0: light text on the light green was unreadable; "move: on" says it in words.
            _moveModeButton.text = _moveMode ? UiParts.T("SettlementStats.UiMoveModeOn") : UiParts.T("SettlementStats.UiMoveMode");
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
                    SetStatus(UiParts.T("SettlementStats.UiCopyNoPlacementTool", sample.Name), Warn);
                    return;
                }
                _index.CloseBatchBox();
                activate();
            }
            catch (Exception e)
            {
                Debug.LogError(LogPrefix + "Copy of " + sample.Name + " failed. " + e);
                SetStatus(UiParts.T("SettlementStats.UiCopyFailed"), Warn);
            }
        }

        private bool TryFindPlacementTool(BaseComponent entity, out Action activate) => _index.TryFindPlacementTool(entity, out activate);

        private string DirectionText() => UiParts.T(_descending ? "SettlementStats.UiDesc" : "SettlementStats.UiAsc");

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

        private void ToggleWhy(object entity)
        {
            _why = _why == entity ? null : entity;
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
            // Health findings (null when the feature is off) and the open "why?" tree of _tab._why.
            private List<HealthIssue> _issues;
            private WhyTree _whyTree;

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
                    Root.Add(Label(UiParts.T("SettlementStats.UiAutomationsLoadFailed"), Warn));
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
                _issues = null;
                _whyTree = null;
                if (Features.On(Feature.AutomationHealth))
                {
                    var inputs = new List<HealthInput>();
                    _tab._index.CollectHealth(inputs);
                    _issues = AutomationHealthModel.Find(inputs, SignalHistory.NoisyFlips);
                    if (_tab._why != null && !AutomationIndex.Alive(_tab._why as BaseComponent)) _tab._why = null;
                    if (_tab._why != null) _whyTree = BuildWhy(_tab._why);
                }
                var expandedIds = new HashSet<int>(_byId.Where(p => _tab._expanded.Contains(p.Value)).Select(p => p.Key));
                var signature = AutomationModel.Signature(_groups, expandedIds, _tab._picked)
                    + "|" + _tab._section + "|" + _tab._moveMode + "|" + string.Join(",", _tab._collapsedGroups.OrderBy(n => n, StringComparer.Ordinal));
                if (_issues != null)
                {
                    signature += "|" + AutomationHealthModel.Signature(_issues) + "|" + (_tab._why == null ? string.Empty
                        : _tab._why.GetHashCode() + "/" + WhySignature(_whyTree));
                }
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
                if (_tab._moveButton != null) _tab._moveButton.text = UiParts.T("SettlementStats.UiMovePicked", _tab._picked.Count);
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
                if (_tab._picked.Count == 0) { _tab.SetStatus(UiParts.T("SettlementStats.UiTickFirst"), Warn); return; }
                int destId = _byId.FirstOrDefault(p => p.Value == dest).Key;
                if (dest == null || destId == 0) { _tab.SetStatus(UiParts.T("SettlementStats.UiChooseDestination"), Warn); return; }
                var plan = AutomationModel.PlanMove(_samples, _tab._picked, destId);
                if (plan.Steps.Count == 0)
                {
                    _tab.SetStatus(UiParts.T("SettlementStats.UiNothingToMove", plan.AlreadyThere, plan.WouldLoop), Warn);
                    return;
                }
                _tab._dialogs.Create()
                    .SetMessage(AutomationModel.Describe(plan))
                    .SetConfirmButton(() => Apply(plan, dest), UiParts.T("SettlementStats.UiMove"))
                    .SetDefaultCancelButton()
                    .Show();
            }

            // Re-checks every step against the live game before changing it: the dialog may have
            // stayed open while buildings were demolished or rewired.
            private void Apply(MovePlan plan, Automator dest)
            {
                _tab._index.ApplyMove(plan, dest, out int moved, out int skipped);
                _tab.SetStatus(skipped > 0
                    ? UiParts.T("SettlementStats.UiMovedToSkipped", moved, plan.Destination.Name, skipped)
                    : UiParts.T("SettlementStats.UiMovedTo", moved, plan.Destination.Name), skipped > 0 ? Warn : Picked);
                _tab._picked.Clear();
                RequestRefresh();
            }

            // Copy + take: the ticked buildings must all use one automation; it is copied.
            internal void StartCopyAndTake()
            {
                if (_tab._picked.Count == 0) { _tab.SetStatus(UiParts.T("SettlementStats.UiTickFirst"), Warn); return; }
                var sources = _samples.Where(s => s.Links.Any(l => l.Key != null && _tab._picked.Contains(l.Key))).ToList();
                if (sources.Count != 1) { _tab.SetStatus(UiParts.T("SettlementStats.UiOneSourceOnly"), Warn); return; }
                var source = (Automator)sources[0].Entity;
                var keys = sources[0].Links.Where(l => l.Key != null && _tab._picked.Contains(l.Key)).Select(l => l.Key).ToList();
                if (_tab._copyAndTake.Start(source, keys, out var error))
                {
                    _tab._picked.Clear();
                    _tab.SetStatus(UiParts.T("SettlementStats.UiPlaceCopy", sources[0].Name), Picked);
                }
                else _tab.SetStatus(error, Warn);
            }

            private void Render(HashSet<int> expandedIds)
            {
                Root.Clear();
                RenderHealth();
                if (_groups.Count == 0)
                {
                    Root.Add(Label(UiParts.T("SettlementStats.UiNoAutomations"), Muted));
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
                    var count = Label(UiParts.T(g.Automations.Count == 1 ? "SettlementStats.UiGroupCountOne" : "SettlementStats.UiGroupCountMany", g.Automations.Count, g.Buildings), Muted, 12);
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

            // Health section at the top: worst first, at most MaxHealthRows rows; "why?" opens one tree under its row.
            private void RenderHealth()
            {
                if (_issues == null) return;
                if (_issues.Count == 0)
                {
                    Root.Add(Heading(UiParts.T("SettlementStats.UiHealthOk"), Picked));
                    return;
                }
                int warnings = _issues.Count(i => i.Level == HealthLevel.Warning);
                int tips = _issues.Count(i => i.Level == HealthLevel.Tip);
                Root.Add(Heading(UiParts.T("SettlementStats.UiHealthHeading", warnings, tips, _issues.Count - warnings - tips), Text));
                int shown = Math.Min(_issues.Count, MaxHealthRows);
                for (int i = 0; i < shown; i++)
                {
                    var issue = _issues[i];
                    Root.Add(HealthRow(issue));
                    if (_tab._why != null && issue.Entity == _tab._why) RenderWhy();
                }
                if (_issues.Count > shown) Root.Add(Label(UiParts.T("SettlementStats.UiMoreItems", _issues.Count - shown), Muted, 11));
            }

            private static VisualElement Heading(string text, Color color)
            {
                var label = Label(text, color, 13);
                label.style.unityFontStyleAndWeight = FontStyle.Bold;
                label.style.marginTop = 8;
                label.style.marginBottom = 4;
                return label;
            }

            private VisualElement HealthRow(HealthIssue issue)
            {
                var row = Row();
                row.style.paddingTop = 2;
                row.style.paddingBottom = 2;
                row.style.paddingLeft = 14;
                row.style.paddingRight = 6;
                var color = issue.Level == HealthLevel.Warning ? Warn : issue.Level == HealthLevel.Tip ? Text : Muted;
                var text = Clip(Label(HealthText(issue), color, 12));
                text.style.flexGrow = 1;
                text.style.flexShrink = 1;
                row.Add(text);
                row.Add(Action(UiParts.T("SettlementStats.UiGoTo"), () => _tab.GoTo(issue.Entity, issue.Name)));
                row.Add(Action(UiParts.T("SettlementStats.UiWhy"), () => _tab.ToggleWhy(issue.Entity)));
                if (issue.Kind == "Lost")
                {
                    row.Add(Action(UiParts.T("SettlementStats.UiDismiss"), () =>
                    {
                        if (issue.Entity is BaseComponent component) LostInputs.Clear(component);
                        RequestRefresh();
                    }));
                }
                return row;
            }

            private static string HealthText(HealthIssue issue)
            {
                switch (issue.Kind)
                {
                    case "Lost": return UiParts.T("SettlementStats.UiHealthLost", issue.Name, issue.Detail);
                    case "Missing": return UiParts.T("SettlementStats.UiHealthMissing", issue.Name, issue.Detail);
                    case "Loop": return UiParts.T("SettlementStats.UiHealthLoop", issue.Name);
                    case "Error": return UiParts.T("SettlementStats.UiHealthError", issue.Name);
                    case "Noisy": return UiParts.T("SettlementStats.UiHealthNoisy", issue.Name, issue.Detail);
                    default: return UiParts.T("SettlementStats.UiHealthUnused", issue.Name);
                }
            }

            private void RenderWhy()
            {
                var tree = _whyTree;
                if (tree == null) return;
                if (tree.NoInput)
                {
                    Root.Add(WhyLabel(UiParts.T("SettlementStats.UiWhyNoInput", tree.Name), 0));
                    return;
                }
                Root.Add(WhyLabel(UiParts.T("SettlementStats.UiWhyHeading", tree.Name, tree.State), 0));
                foreach (var node in tree.Nodes) Root.Add(WhyRow(node));
                if (!SignalHistory.Enabled) return;
                Root.Add(WhyLabel(UiParts.T("SettlementStats.UiWhyHistory"), 0));
                if (tree.History.Count == 0) Root.Add(WhyLabel(UiParts.T("SettlementStats.UiWhyNoHistory"), 0));
                foreach (var change in tree.History) Root.Add(WhyLabel(HistoryLine(change), 0));
            }

            // "Day 3, 14:05 → On": the hour as a whole number, minutes as two digits.
            private static string HistoryLine(SignalChange change)
            {
                int hour = (int)change.Hour;
                int minute = (int)((change.Hour - hour) * 60f);
                return UiParts.T("SettlementStats.UiWhyHistoryLine", change.Day, hour, minute.ToString("00"), StateText(change.State));
            }

            private static Label WhyLabel(string text, int depth)
            {
                var label = Label(text, Muted, 12);
                label.style.marginLeft = 16 * depth;
                label.style.paddingLeft = 14;
                label.style.marginTop = 2;
                return label;
            }

            // One line of the tree: indented 16 px per depth; the name goes to the automation.
            private VisualElement WhyRow(WhyNode node)
            {
                var row = Row();
                row.style.marginLeft = 16 * node.Depth;
                row.style.paddingLeft = 14;
                var name = Label(node.Name, Link, 12);
                name.RegisterCallback<ClickEvent>(e => { e.StopPropagation(); _tab.GoTo(node.Entity, node.Name); });
                row.Add(name);
                row.Add(Label(" — " + node.State + (node.Repeat ? UiParts.T("SettlementStats.UiLoopMark") : string.Empty), Muted, 12));
                return row;
            }

            private static WhyTree BuildWhy(object entity)
            {
                var tree = new WhyTree();
                var root = entity as Automator;
                if (root == null && entity is BaseComponent building)
                {
                    // A building: its tree starts at the automation that feeds it.
                    tree.Name = AutomationIndex.LabelOf(building);
                    root = building.GetComponent<Automatable>()?.Input;
                    if (root == null)
                    {
                        tree.NoInput = true;
                        return tree;
                    }
                }
                if (!AutomationIndex.Alive(root)) return tree;
                if (tree.Name == null) tree.Name = AutomationIndex.NameOf(root);
                tree.State = StateText(root);
                AddWhy(root, 0, new HashSet<Automator>(), tree.Nodes);
                if (SignalHistory.Enabled) SignalHistory.Last(root, 5, tree.History);
                return tree;
            }

            // Depth-first over the transmitters; an automation already shown in this tree is shown once more
            // as a loop and not expanded.
            private static void AddWhy(Automator automator, int depth, HashSet<Automator> shown, List<WhyNode> into)
            {
                bool repeat = !shown.Add(automator);
                into.Add(new WhyNode { Depth = depth, Name = AutomationIndex.NameOf(automator), State = StateText(automator), Repeat = repeat, Entity = automator });
                if (repeat || depth >= MaxWhyDepth) return;
                foreach (var input in automator.InputConnections)
                {
                    var from = input?.Transmitter;
                    if (AutomationIndex.Alive(from)) AddWhy(from, depth + 1, shown, into);
                }
            }

            private static string StateText(Automator automator) => StateText(automator.State);

            private static string StateText(AutomatorState state)
            {
                switch (state.ToString())
                {
                    case "On": return UiParts.T("SettlementStats.UiStateOn");
                    case "Off": return UiParts.T("SettlementStats.UiStateOff");
                    case "Error": return UiParts.T("SettlementStats.UiStateError");
                    default: return state.ToString();
                }
            }

            // Everything the tree shows, so a change in any state redraws it. The root's newest history entry too.
            private static string WhySignature(WhyTree tree) => tree == null ? string.Empty
                : tree.Name + "/" + tree.State + "/" + tree.NoInput + "/" + string.Join(";", tree.Nodes.Select(n => n.Depth + n.Name + n.State + n.Repeat))
                + "/" + (tree.History.Count == 0 ? string.Empty : tree.History[0].Day + "," + tree.History[0].Hour + "," + tree.History[0].State);

            private sealed class WhyTree
            {
                public string Name;
                public string State;
                public bool NoInput;
                public readonly List<WhyNode> Nodes = new List<WhyNode>();
                // Newest first, the root's last changes (SignalHistory; empty while it is off).
                public readonly List<SignalChange> History = new List<SignalChange>();
            }

            private sealed class WhyNode
            {
                public int Depth;
                public string Name;
                public string State;
                public bool Repeat;
                public Automator Entity;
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
                row.Add(Width(Label(UiParts.T("SettlementStats.UiAutomationColumn"), Muted, 11), NameWidth));
                row.Add(Width(Label(UiParts.T("SettlementStats.UiType"), Muted, 11), TypeWidth));
                row.Add(Width(Label(UiParts.T("SettlementStats.UiUsedBy"), Muted, 11), UsesWidth));
                var n = Width(Label(UiParts.T("SettlementStats.UiLinks"), Muted, 11), CountWidth);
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
                var name = Label(s.Finished ? s.Name : UiParts.T("SettlementStats.UiUnfinishedName", s.Name), Link, 13);
                var nameCell = Clip(Width(name, NameWidth));
                nameCell.style.paddingRight = 8; // keeps a gap before "Type" when the name is cut
                row.Add(nameCell);
                var type = Clip(Width(Label(s.Type, Muted, 12), TypeWidth));
                type.style.paddingRight = 6; // keeps a gap before "Used by" when the type is cut
                row.Add(type);
                row.Add(Clip(Width(Label(hasLinks ? AutomationModel.Uses(a) : UiParts.T("SettlementStats.UiNotUsed"), hasLinks ? Text : Muted, 12), UsesWidth)));
                var count = Width(Label(hasLinks ? a.Links.Count.ToString() : "-", hasLinks ? Text : Muted, 12), CountWidth);
                count.style.unityTextAlign = TextAnchor.MiddleRight;
                row.Add(count);
                // Row actions stay muted until the pointer is on the row.
                var go = Action(UiParts.T("SettlementStats.UiGoTo"), () => _tab.GoTo(automator, s.Name));
                var copy = Action(UiParts.T("SettlementStats.UiCopy"), () => _tab.Copy(s));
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
                    all.Add(Clickable(Label(UiParts.T("SettlementStats.UiTickAll"), Link, 11), () => _tab.PickAll(a, true)));
                    var none = Label(UiParts.T("SettlementStats.UiTickNone"), Link, 11);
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
                    var label = Label(l.ReceiverAutomation.HasValue ? UiParts.T("SettlementStats.UiAutomationLink", l.Name ?? l.Building) : l.Building, Text, 12);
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
                    list.Add(Label(move ? UiParts.T("SettlementStats.UiMoreLinksMove", a.Links.Count - shown) : UiParts.T("SettlementStats.UiMoreItems", a.Links.Count - shown), Muted, 11));
            }

        }
    }
}
