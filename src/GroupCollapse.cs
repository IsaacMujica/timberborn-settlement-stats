using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine.UIElements;

namespace TimberbornSettlementStats
{
    // Which groups are collapsed, by key, for the session. Pure logic, checked offline.
    public sealed class CollapseBook
    {
        private readonly HashSet<string> _collapsed = new HashSet<string>(StringComparer.Ordinal);
        private readonly ConditionalWeakTable<object, string> _groupKeys = new ConditionalWeakTable<object, string>();
        private long _nextGroupKey;

        // SortingKey may be empty or repeated (Power networks). Use the group's identity and keep
        // it stable when the same group is reattached; don't retain discarded game groups.
        public string KeyFor(object group) => _groupKeys.GetValue(group,
            _ => "group:" + (++_nextGroupKey).ToString(System.Globalization.CultureInfo.InvariantCulture));

        public bool IsCollapsed(string key) => key != null && _collapsed.Contains(key);

        public bool Toggle(string key)
        {
            if (!_collapsed.Remove(key)) _collapsed.Add(key);
            return IsCollapsed(key);
        }

        public void SetAll(IEnumerable<string> keys, bool collapsed)
        {
            foreach (var key in keys)
            {
                if (collapsed) _collapsed.Add(key);
                else _collapsed.Remove(key);
            }
        }

        public int Count => _collapsed.Count;
    }

    // Whose +/- group buttons to use when TImprove 4 UI is loaded (Mod Settings choice).
    public enum CollapseMode
    {
        Auto = 0,
        SettlementStats = 1,
        TImprove = 2,
    }

    // +/- show/hide for groups of the Manage settlement tabs. By default only active when TImprove 4 UI
    // is not loaded: that mod has its own collapsible groups, so ours would duplicate them. With the
    // "Settlement Stats" choice ours are used and TImprove's are neutralized (see NeutralizeTImprove).
    // Main thread only.
    internal static class GroupCollapse
    {
        internal const string TImproveAssembly = "TImprove4Ui";
        internal static readonly CollapseBook Book = new CollapseBook();

        private sealed class Entry
        {
            internal string Key;
            internal Button Button;
            internal Action Apply;
            internal bool Always;
        }

        // Expand/collapse-all buttons of the bars, shown or hidden with the provider.
        private static readonly List<(Button button, bool always)> BarButtons = new List<(Button, bool)>();

        // The provider setting applies at once, without reopening Manage settlement. Every
        // button is created whatever the provider and only shown while its provider is active.
        internal static void Reapply()
        {
            BarButtons.RemoveAll(b => b.button.panel == null);
            foreach (var (button, always) in BarButtons) Show(button, always);
            // entries of a closed (cached) tab stay listed until BeginScope rebuilds it, so a tab
            // shown again keeps the new provider and still answers "expand all" / "collapse all".
            foreach (var list in Scopes.Values)
            {
                foreach (var entry in list)
                {
                    Show(entry.Button, entry.Always);
                    if (entry.Button.panel != null) entry.Apply?.Invoke();
                }
            }
            // Open tabs re-run their row visibility with the new provider.
            BuildingTabFilter.RequestRefresh();
            CharacterListFilter.RequestRefresh();
            PopulationTabFilter.RequestRefresh();
        }

        private static void Show(VisualElement button, bool always) =>
            button.style.display = Active || always ? DisplayStyle.Flex : DisplayStyle.None;

        // Entries of the groups currently built, per scope ("goods" or a building tab type).
        private static readonly Dictionary<string, List<Entry>> Scopes = new Dictionary<string, List<Entry>>(StringComparer.Ordinal);
        private static bool? _timproveLoaded;
        private static CollapseMode _mode;

        internal static bool TImproveLoaded
        {
            get
            {
                if (_timproveLoaded == null)
                {
                    _timproveLoaded = false;
                    foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        if (assembly.GetName().Name == TImproveAssembly) { _timproveLoaded = true; break; }
                    }
                    LogState();
                }
                return _timproveLoaded == true;
            }
        }

        // Set by the optional Mod Settings integration; Auto when Mod Settings is not installed.
        public static CollapseMode Mode
        {
            get => _mode;
            set
            {
                if (_mode == value) return;
                _mode = value;
                LogState();
                Reapply();
            }
        }

        // Ours are used unless TImprove 4 UI is loaded and the choice is Auto or TImprove 4 UI.
        // off while Better Statistics handles the game's tabs (our own tabs pass always: true).
        internal static bool Active => !FilterHandoff.On && Choose(TImproveLoaded, _mode);

        // Hide TImprove's own +/- in the Manage settlement window (ours replace them).
        internal static bool NeutralizeTImprove => TImproveLoaded && _mode == CollapseMode.SettlementStats;

        public static bool Choose(bool timproveLoaded, CollapseMode mode) => !timproveLoaded || mode == CollapseMode.SettlementStats;

        private static void LogState()
        {
            if (_timproveLoaded == null) return;
            UnityEngine.Debug.Log(SettlementStatsModStarter.LogPrefix + "Group +/- buttons: " + _mode + ", TImprove 4 UI "
                + (_timproveLoaded == true ? "loaded" : "not loaded") + ": own " + (Active ? "on" : "off") + ".");
        }

        internal static void BeginScope(string scope) => Scopes.Remove(scope);

        // Adds a +/- button at the start of host. apply runs after every toggle and should show or
        // hide the group's content from Book.IsCollapsed(key).
        // topLeft: pin the button to the host's top-left corner (building group headers, whose title
        // is centred), like the Goods statistics sections.
        // always: our own tab (Good flow), which TImprove 4 UI never manages.
        internal const string ButtonName = "SettlementStatsCollapse";

        // A row is shown only if the game shows it, our filters accept it and its group is expanded.
        public static bool RowShown(bool gameShows, bool filterAccepts, bool groupCollapsed) => gameShows && filterAccepts && !groupCollapsed;

        internal static object Register(string scope, string key, VisualElement host, Action apply, bool topLeft = false, bool always = false)
        {
            if (host == null) return null;
            // A rebuilt header must not keep an old button under the new one.
            host.Q<Button>(ButtonName)?.RemoveFromHierarchy();
            var entry = new Entry { Key = key, Apply = apply, Always = always };
            entry.Button = new Button { text = Symbol(key), name = ButtonName };
            Show(entry.Button, always);
            entry.Button.RegisterCallback<AttachToPanelEvent>(_ => Show(entry.Button, always));
            entry.Button.style.width = 22;
            entry.Button.style.height = 20;
            entry.Button.style.marginLeft = 4; // was set by SetChipState before
            entry.Button.style.marginRight = 4;
            entry.Button.style.fontSize = UiParts.ButtonFontSize;
            entry.Button.style.paddingLeft = 0;
            entry.Button.style.paddingRight = 0;
            UiParts.SetChipState(entry.Button, true);
            if (topLeft)
            {
                // Seen in game: a fixed 20 px button at top 2 stuck out of a collapsed group's
                // shorter header and covered the next group's button, so clicks hit the wrong group.
                // Stretch it to the header's own height instead.
                entry.Button.style.position = Position.Absolute;
                entry.Button.style.left = 4;
                entry.Button.style.top = 1;
                entry.Button.style.bottom = 1;
                entry.Button.style.height = StyleKeyword.Auto;
                entry.Button.style.marginTop = 0;
                entry.Button.style.marginBottom = 0;
                entry.Button.style.paddingTop = 0;
                entry.Button.style.paddingBottom = 0;
                host.style.overflow = Overflow.Hidden;
                // Seen in game: the Distribution header starts with the district's icon at
                // the left edge, which hid the button. Once laid out, make room when a small leaf
                // element (an icon) sits under the button; centred titles span the header and keep
                // their place.
                var button = entry.Button;
                EventCallback<GeometryChangedEvent> makeRoom = null;
                makeRoom = _ =>
                {
                    var area = host.worldBound;
                    if (area.width <= 0 || float.IsNaN(area.width)) return;
                    host.UnregisterCallback(makeRoom);
                    var covered = false;
                    host.Query<VisualElement>().ForEach(element =>
                    {
                        if (covered || element == host || button.Contains(element) || element.childCount > 0) return;
                        var box = element.worldBound;
                        if (box.width > 0 && box.width < area.width / 2 && box.xMin < area.xMin + 30) covered = true;
                    });
                    if (covered) host.style.paddingLeft = 30;
                };
                host.RegisterCallback(makeRoom);
            }
            entry.Button.clicked += () =>
            {
                Book.Toggle(key);
                Refresh(entry);
            };
            host.Insert(0, entry.Button);
            Keep(scope, entry);
            return entry;
        }

        // A header kept across redraws (Good flow) keeps its button; after BeginScope only its
        // entry is listed again, so "expand all" / "collapse all" still reach it.
        internal static void Keep(string scope, object registered)
        {
            if (!(registered is Entry entry)) return;
            if (!Scopes.TryGetValue(scope, out var list)) Scopes.Add(scope, list = new List<Entry>());
            list.Add(entry);
        }

        internal static void SetAll(string scope, bool collapsed)
        {
            if (!Scopes.TryGetValue(scope, out var list)) return;
            var keys = new List<string>(list.Count);
            foreach (var entry in list) keys.Add(entry.Key);
            Book.SetAll(keys, collapsed);
            foreach (var entry in list) Refresh(entry);
        }

        private static void Refresh(Entry entry)
        {
            entry.Button.text = Symbol(entry.Key);
            entry.Apply?.Invoke();
        }

        private static string Symbol(string key) => Book.IsCollapsed(key) ? "+" : "-";

        // "Expand all" / "Collapse all" buttons for a filter bar.
        internal static void AddBarButtons(VisualElement bar, string scope, Func<string, string> t, bool always = false)
        {
            foreach (var collapse in new[] { false, true })
            {
                var button = UiParts.ActionButton(t(collapse ? "SettlementStats.CollapseAll" : "SettlementStats.ExpandAll"), null);
                Show(button, always);
                BarButtons.Add((button, always));
                // Reapply drops bar buttons of a closed tab; a tab shown again lists them again.
                button.RegisterCallback<AttachToPanelEvent>(_ =>
                {
                    if (!BarButtons.Contains((button, always))) BarButtons.Add((button, always));
                    Show(button, always);
                });
                button.clicked += () => SetAll(scope, collapse);
                bar.Add(button);
            }
        }
    }

    // Keeps TImprove 4 UI's collapsible panels of the Manage settlement window expanded and hides their
    // +/- and expand/collapse-all buttons, when the player chose our buttons. UI elements only, found by
    // type name and through reflection: no reference to TImprove or TimberUi, nothing patched. Main thread.
    internal static class TImproveNeutralizer
    {
        private const string PanelType = "CollapsiblePanel";
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<VisualElement, object> Watched =
            new System.Runtime.CompilerServices.ConditionalWeakTable<VisualElement, object>();
        private static System.Reflection.MethodInfo _setExpand;
        private static System.Reflection.PropertyInfo _expandProperty;
        private static System.Reflection.FieldInfo _collapse, _expand;
        private static bool _failed;
        private static readonly HashSet<VisualElement> Hidden = new HashSet<VisualElement>();

        private static void Hide(VisualElement element)
        {
            if (element.style.display.value == DisplayStyle.None) return;
            element.style.display = DisplayStyle.None;
            Hidden.Add(element);
        }

        // Measured in game: a full walk of the Manage settlement window once a second took
        // ~13 ms with the 618-row Workplaces tab open, a visible hitch. Now the walk is spread over
        // frames (at most SliceMs of work per frame) and runs only when the window content may have
        // changed (bar shown again, tab rebuilt) or every FullScanSeconds; between walks only the
        // panels already found are re-checked, once a second.
        private const double SliceMs = 1.0;
        private const float FullScanSeconds = 10f;
        private const float RecheckSeconds = 1f;
        private static readonly Stack<VisualElement> Pending = new Stack<VisualElement>();
        private static readonly List<VisualElement> Panels = new List<VisualElement>();
        private static VisualElement _window;
        private static bool _dirty = true;
        private static float _nextFull, _nextRecheck;
        private static HashSet<string> _labels;

        // Marks the window for a new walk (called when a tab's content is rebuilt).
        internal static void MarkDirty() => _dirty = true;

        internal static void Watch(VisualElement bar, Func<string, string> t)
        {
            if (!GroupCollapse.TImproveLoaded || bar == null || Watched.TryGetValue(bar, out _)) return;
            Watched.Add(bar, null);
            _labels = new HashSet<string>(StringComparer.Ordinal) { t("LV.T4UI.ExpandAll"), t("LV.T4UI.CollapseAll") };
            var open = new OpenWindow();
            OpenOnShow.Add(bar, open);
            open.Start();
            bar.RegisterCallback<AttachToPanelEvent>(_ => { _dirty = true; open.Start(); });
            bar.schedule.Execute(() => Step(bar)).Every(16);
            _dirty = true;
        }

        // With TImprove's own buttons (Auto or TImprove mode), its auto-collapse folded our
        // tabs' panels each time a tab was shown. For a short time after our tab is shown, open any
        // folded panel once per check; TImprove's +/- buttons stay, so the player can still fold them.
        private const float OpenSeconds = 0.6f;
        private const float OpenCheckSeconds = 0.15f;
        private sealed class OpenWindow
        {
            internal float Until, Next;
            internal void Start() { Until = UnityEngine.Time.unscaledTime + OpenSeconds; Next = 0; }
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<VisualElement, OpenWindow> OpenOnShow =
            new System.Runtime.CompilerServices.ConditionalWeakTable<VisualElement, OpenWindow>();

        private static void OpenShownPanels(VisualElement bar)
        {
            if (!OpenOnShow.TryGetValue(bar, out var open)) return;
            float now = UnityEngine.Time.unscaledTime;
            if (now >= open.Until || now < open.Next) return;
            open.Next = now + OpenCheckSeconds;
            var window = bar;
            while (window.parent != null && window.parent.parent != null) window = window.parent;
            // Only the shown tab is attached, so this walk reaches our tab's panels, not the game's tabs.
            var stack = new Stack<VisualElement>();
            stack.Push(window);
            while (stack.Count > 0)
            {
                var element = stack.Pop();
                if (element.GetType().Name == PanelType) Open(element);
                for (int i = element.hierarchy.childCount - 1; i >= 0; i--) stack.Push(element.hierarchy[i]);
            }
        }

        private static void Step(VisualElement bar)
        {
            if (_failed || bar.panel == null) return;
            if (!GroupCollapse.NeutralizeTImprove)
            {
                // The player switched back to TImprove's buttons: show what we hid.
                _dirty = true;
                try { OpenShownPanels(bar); }
                catch (Exception e)
                {
                    _failed = true;
                    UnityEngine.Debug.LogWarning(SettlementStatsModStarter.LogPrefix + "Could not open TImprove 4 UI's panels on our tab. " + e);
                    return;
                }
                if (Hidden.Count == 0) return;
                // clear our inline style and let each panel's own SetExpand pick which of its
                // +/- shows; setting both to Flex showed "+" and "-" together.
                foreach (var hidden in Hidden) hidden.style.display = StyleKeyword.Null;
                Hidden.Clear();
                try
                {
                    // Detached panels too: a cached tab shown again must not keep both buttons.
                    if (_setExpand != null && _expandProperty != null)
                    {
                        foreach (var panel in Panels)
                        {
                            if (_expandProperty.GetValue(panel) is bool open) _setExpand.Invoke(panel, new object[] { open });
                        }
                    }
                }
                catch (Exception e)
                {
                    _failed = true;
                    UnityEngine.Debug.LogWarning(SettlementStatsModStarter.LogPrefix + "Could not restore TImprove 4 UI's +/- buttons. " + e);
                }
                return;
            }
            long started = Perf.Start();
            try
            {
                var window = bar;
                while (window.parent != null && window.parent.parent != null) window = window.parent;
                float now = UnityEngine.Time.unscaledTime;
                if (Pending.Count == 0 && (_dirty || window != _window || now >= _nextFull))
                {
                    _dirty = false;
                    _window = window;
                    _nextFull = now + FullScanSeconds;
                    Panels.RemoveAll(p => p.panel == null);
                    Pending.Push(window);
                }
                if (Pending.Count > 0) Walk();
                else if (now >= _nextRecheck)
                {
                    _nextRecheck = now + RecheckSeconds;
                    Panels.RemoveAll(p => p.panel == null);
                    foreach (var panel in Panels) Expand(panel);
                }
            }
            catch (Exception e)
            {
                // Report once and leave TImprove's panels alone.
                _failed = true;
                Pending.Clear();
                UnityEngine.Debug.LogWarning(SettlementStatsModStarter.LogPrefix + "Could not hide TImprove 4 UI's +/- buttons; both sets stay. " + e);
            }
            Perf.Stop("timprove-step", started);
        }

        private static void Walk()
        {
            long deadline = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(SliceMs * System.Diagnostics.Stopwatch.Frequency / 1000);
            int work = 0;
            while (Pending.Count > 0)
            {
                var element = Pending.Pop();
                if (element.GetType().Name == PanelType)
                {
                    if (!Panels.Contains(element)) Panels.Add(element);
                    Expand(element);
                }
                else if (element is Button button && button.text != null && _labels.Contains(button.text)) Hide(button);
                for (int i = element.hierarchy.childCount - 1; i >= 0; i--) Pending.Push(element.hierarchy[i]);
                if (++work % 64 == 0 && System.Diagnostics.Stopwatch.GetTimestamp() >= deadline) return;
            }
        }

        private static void Expand(VisualElement panel)
        {
            Open(panel);
            foreach (var field in new[] { _collapse, _expand })
            {
                if (field?.GetValue(panel) is VisualElement button) Hide(button);
            }
        }

        // Opens a folded panel through its own SetExpand, so its +/- shows the right sign.
        private static void Open(VisualElement panel)
        {
            var type = panel.GetType();
            const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            if (_setExpand == null)
            {
                _setExpand = type.GetMethod("SetExpand", Any, null, new[] { typeof(bool) }, null) ?? throw new MissingMethodException(type.FullName, "SetExpand");
                _expandProperty = type.GetProperty("Expand", Any);
                _collapse = type.GetField("btnCollapse", Any);
                _expand = type.GetField("btnExpand", Any);
            }
            if (_expandProperty?.GetValue(panel) is bool open && !open) _setExpand.Invoke(panel, new object[] { true });
        }
    }
}
