using System;
using System.Collections.Generic;
using System.Reflection;
using Bindito.Core;
using Timberborn.AssetSystem;
using Timberborn.BatchControl;
using Timberborn.BlueprintSystem;
using Timberborn.CoreUI;
using Timberborn.EntitySystem;
using Timberborn.Localization;
using Timberborn.TemplateSystem;
using Timberborn.SingletonSystem;
using UnityEngine;
using UnityEngine.UIElements;

namespace TimberbornSettlementStats
{
    public sealed class KnowledgeStatsModuleProvider : IProvider<BatchControlModule>
    {
        // Stock 0-8, 90, 91; Good flow 92; Power 93; Automations 94. Orders are Dictionary keys: keep unique.
        internal const int TabOrder = 95;
        private readonly KnowledgeStatsTab _tab;

        public KnowledgeStatsModuleProvider(KnowledgeStatsTab tab) { _tab = tab; }

        public BatchControlModule Get()
        {
            var builder = new BatchControlModule.Builder();
            builder.AddTab(_tab, TabOrder);
            return builder.Build();
        }
    }

    // Plain copy of one Beaver Library knowledge snapshot (Knowledge statistics API v1), read on the
    // main thread. Beaver Library is optional: everything goes through reflection, no assembly reference.
    internal sealed class KnowledgeSnapshot
    {
        internal const int DaysShown = 10;
        internal long Revision;
        internal double SnapshotHour;
        internal int[] Overall = new int[5];
        internal readonly List<KeyValuePair<string, int[]>> Jobs = new List<KeyValuePair<string, int[]>>();
        internal readonly int[,] Stats = new int[3, 4];
        internal readonly List<string> Keystones = new List<string>();
        internal readonly List<double[]> Days = new List<double[]>(); // day, xp, library, school, kits, bonus, free hours
        internal readonly double[] Totals = new double[7];
        internal bool HasFreeHours; // API v1.1 (Beaver Library 0.8.1+)

        internal int Today => (int)Math.Floor(SnapshotHour / 24.0);
    }

    internal static class KnowledgeStatsApi
    {
        internal const string AssemblyName = "BeaverLibrary";
        internal static readonly string[] Bands = { "Novice", "Apprentice", "Journeyman", "Master", "Grandmaster" };
        internal static readonly string[] StatNames = { "Intelligence", "Strength", "Stamina" };
        private static bool _resolved;
        private static PropertyInfo _current, _apiVersion, _revision, _hour, _jobCount, _keystoneCount;
        private static MethodInfo _bands, _statCount, _jobName, _keystone, _daily;
        private static Type _statEnum;
        private static PropertyInfo[] _bandProps, _dayProps;
        private static PropertyInfo _keyName, _freeHours;

        internal static bool AssemblyLoaded() => FindAssembly() != null;

        // The copy the game already loaded; never load another (API spec).
        private static Assembly FindAssembly()
        {
            foreach (var loaded in AppDomain.CurrentDomain.GetAssemblies())
                if (loaded.GetName().Name == AssemblyName) return loaded;
            return null;
        }

        // Resolves the reflected members once per run; false when the API is missing or not v1.
        private static bool Resolve()
        {
            if (_resolved) return _current != null;
            _resolved = true;
            var library = FindAssembly();
            if (library == null) return false;
            var impl = library.GetType("BeaverLibrary.Api.KnowledgeStats", false);
            var api = library.GetType("BeaverLibrary.Api.IKnowledgeStats", false);
            _statEnum = library.GetType("BeaverLibrary.Api.KnowledgeStat", false);
            var bandsType = library.GetType("BeaverLibrary.Api.LevelBandCounts", false);
            var dayType = library.GetType("BeaverLibrary.Api.DailyKnowledgeTotals", false);
            var keyType = library.GetType("BeaverLibrary.Api.KeystoneBeaver", false);
            if (impl == null || api == null || _statEnum == null || bandsType == null || dayType == null || keyType == null) return false;
            _apiVersion = api.GetProperty("ApiVersion");
            _revision = api.GetProperty("Revision");
            _hour = api.GetProperty("SnapshotHour");
            _jobCount = api.GetProperty("JobCount");
            _keystoneCount = api.GetProperty("KeystoneCount");
            _bands = api.GetMethod("GetLevelBands");
            _statCount = api.GetMethod("GetStatCount");
            _jobName = api.GetMethod("GetJobTemplateName");
            _keystone = api.GetMethod("GetKeystone");
            _daily = api.GetMethod("GetDailyTotals");
            _bandProps = Array.ConvertAll(Bands, bandsType.GetProperty);
            _dayProps = Array.ConvertAll(new[] { "Day", "StudyXp", "LibraryBooksUsed", "SchoolBooksUsed", "KitsWithStudyDays", "BonusKitsGraduated" }, dayType.GetProperty);
            _keyName = keyType.GetProperty("Name");
            _freeHours = dayType.GetProperty("FreeHoursGained"); // v1.1, optional
            bool complete = _apiVersion != null && _revision != null && _hour != null && _jobCount != null && _keystoneCount != null &&
                _bands != null && _statCount != null && _jobName != null && _keystone != null && _daily != null && _keyName != null &&
                Array.TrueForAll(_bandProps, p => p != null) && Array.TrueForAll(_dayProps, p => p != null);
            if (complete) _current = impl.GetProperty("Current", BindingFlags.Public | BindingFlags.Static);
            if (_current == null) Debug.LogWarning(KnowledgeStatsTab.LogPrefix + "Beaver Library is loaded but its Knowledge statistics API v1 was not found.");
            return _current != null;
        }

        // The live singleton, or null outside a loaded game. Read on every refresh: a cached instance
        // goes stale when the game unloads (API spec).
        internal static object Current(out string problem)
        {
            problem = null;
            if (!Resolve()) { problem = "Beaver Library's Knowledge statistics API v1 is missing."; return null; }
            var current = _current.GetValue(null);
            if (current == null) { problem = "Beaver Library has no knowledge data yet."; return null; }
            int version = (int)_apiVersion.GetValue(current);
            if (version != 1) { problem = "Beaver Library knowledge API version " + version + " is not supported (needs 1)."; return null; }
            return current;
        }

        internal static long Revision(object api) => (long)_revision.GetValue(api);

        internal static KnowledgeSnapshot Read(object api)
        {
            var s = new KnowledgeSnapshot { Revision = Revision(api), SnapshotHour = (double)_hour.GetValue(api), HasFreeHours = _freeHours != null };
            s.Overall = Bands_(api, null);
            int jobs = (int)_jobCount.GetValue(api);
            for (int i = 0; i < jobs; i++)
            {
                var name = (string)_jobName.Invoke(api, new object[] { i });
                s.Jobs.Add(new KeyValuePair<string, int[]>(name, Bands_(api, name)));
            }
            for (int stat = 0; stat < 3; stat++)
            {
                var value = Enum.ToObject(_statEnum, stat);
                for (int points = 0; points <= 3; points++)
                    s.Stats[stat, points] = (int)_statCount.Invoke(api, new[] { value, (object)points });
            }
            int keystones = (int)_keystoneCount.GetValue(api);
            for (int i = 0; i < keystones; i++)
                s.Keystones.Add((string)_keyName.GetValue(_keystone.Invoke(api, new object[] { i })));
            int today = s.Today;
            for (int day = 0; day <= today; day++)
            {
                var row = Day(api, day);
                for (int c = 1; c < row.Length; c++) s.Totals[c] += row[c];
                if (day == 0 && Array.TrueForAll(row, v => v == 0)) continue; // the game counts days from 1
                if (day > today - KnowledgeSnapshot.DaysShown) s.Days.Add(row);
            }
            s.Days.Reverse(); // newest first
            return s;
        }

        private static int[] Bands_(object api, string job)
        {
            var bands = _bands.Invoke(api, new object[] { job });
            return Array.ConvertAll(_bandProps, p => (int)p.GetValue(bands));
        }

        private static double[] Day(object api, int day)
        {
            var totals = _daily.Invoke(api, new object[] { day });
            var row = new double[_dayProps.Length + 1];
            for (int i = 0; i < _dayProps.Length; i++) row[i] = Convert.ToDouble(_dayProps[i].GetValue(totals));
            if (_freeHours != null) row[_dayProps.Length] = Convert.ToDouble(_freeHours.GetValue(totals));
            return row;
        }

        // "BL_Schoolhouse.IronTeeth" -> "BL_Schoolhouse (IronTeeth)"; "General" stays.
        internal static string JobLabel(string template)
        {
            int dot = template.LastIndexOf('.');
            return dot <= 0 ? template : template.Substring(0, dot) + " (" + template.Substring(dot + 1) + ")";
        }
    }

    // "Knowledge" tab: Beaver Library's job levels, stats, Keystone beavers, Library study and school
    // attendance. Bound only while Beaver Library is loaded; reads its snapshot from UpdateRowItem (main
    // thread, at most once a second while the tab is open) and redraws only when the Revision changes.
    public sealed class KnowledgeStatsTab : BatchControlTab
    {
        internal const string LogPrefix = "[SettlementStats] Knowledge: ";
        private const string OwnIcon = "KnowledgeStats";
        private const string FallbackIcon = "Population";
        private const int MaxKeystonesShown = 40;
        private const float NameWidth = 120;
        private const float CellWidth = 76;

        private readonly BatchControlRowGroupFactory _rowGroups;
        private readonly IAssetLoader _assets;
        private readonly ISpecService _specs;
        private readonly ILoc _loc;
        private Dictionary<string, string> _jobNames;
        private bool? _ownIconLoads;

        // Job template name -> the building's own display name ("BL_Schoolhouse.Folktails" -> its
        // localized name). Unknown templates keep the cleaned template name.
        private string JobName(string template)
        {
            if (template == "General") return "No job yet";
            if (_jobNames == null)
            {
                _jobNames = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var spec in _specs.GetSpecs<TemplateSpec>())
                {
                    var blueprint = spec?.Blueprint;
                    if (spec?.TemplateName == null || blueprint == null || _jobNames.ContainsKey(spec.TemplateName) || !blueprint.HasSpec<LabeledEntitySpec>()) continue;
                    var key = blueprint.GetSpec<LabeledEntitySpec>().DisplayNameLocKey;
                    if (!string.IsNullOrEmpty(key)) _jobNames.Add(spec.TemplateName, _loc.T(key));
                }
            }
            return _jobNames.TryGetValue(template, out var name) ? name : KnowledgeStatsApi.JobLabel(template);
        }

        public KnowledgeStatsTab(VisualElementLoader visualElementLoader, BatchControlDistrict batchControlDistrict, EventBus eventBus,
            BatchControlRowGroupFactory batchControlRowGroupFactory, IAssetLoader assetLoader, ISpecService specs, ILoc loc)
            : base(visualElementLoader, batchControlDistrict, eventBus)
        {
            _rowGroups = batchControlRowGroupFactory;
            _assets = assetLoader;
            _specs = specs;
            _loc = loc;
        }

        public override string TabNameLocKey => "SettlementStats.KnowledgeTab";
        public override string BindingKey => "KnowledgeStatsTab";
        public override bool IgnoreDistrictSelection => true; // the API is settlement-wide

        public override string TabImage
        {
            get
            {
                if (_ownIconLoads == null)
                {
                    _ownIconLoads = _assets.LoadSafe<Sprite>("Sprites/BatchControl/" + OwnIcon) != null;
                    if (_ownIconLoads == false) Debug.LogWarning(LogPrefix + "Tab icon not found; using the stock Population icon.");
                }
                return _ownIconLoads == true ? OwnIcon : FallbackIcon;
            }
        }

        protected override VisualElement GetHeader()
        {
            var header = new VisualElement();
            header.style.marginTop = 4;
            header.style.marginBottom = 4;
            header.Add(UiParts.Label("Beaver Library knowledge. Updates when working hours start or end.", UiParts.Muted, 11));
            // TImprove 4 UI wraps this tab's group too; AutoCollapseManagementGroups opened it empty.
            var services = SettlementStatsServices.Instance;
            if (services != null) TImproveNeutralizer.Watch(header, services.T);
            return header;
        }

        protected override IEnumerable<BatchControlRowGroup> GetRowGroups(IEnumerable<EntityComponent> entities)
        {
            var view = new View(JobName);
            var group = _rowGroups.CreateUnsorted(new BatchControlRow(new VisualElement(), Array.Empty<IBatchControlRowItem>()));
            // Own row root plus a height: the game only updates rows inside the scroll viewport.
            var rowRoot = new VisualElement();
            rowRoot.style.minHeight = 40;
            group.AddRow(new BatchControlRow(rowRoot, null, () => true, new IBatchControlRowItem[] { view }));
            yield return group;
        }

        private sealed class View : IBatchControlRowItem, IUpdatableBatchControlRowItem
        {
            private float _nextRefresh;
            private long _shownRevision = -1;
            private string _shownProblem;
            private bool _failed;
            private readonly Func<string, string> _jobName;

            public View(Func<string, string> jobName)
            {
                _jobName = jobName;
                Root = new VisualElement();
                Root.style.flexDirection = FlexDirection.Column;
                Root.style.paddingLeft = 8;
                Root.style.paddingRight = 8;
            }

            public VisualElement Root { get; }

            public void UpdateRowItem()
            {
                if (_failed || Time.unscaledTime < _nextRefresh) return;
                _nextRefresh = Time.unscaledTime + 1f;
                try
                {
                    var api = KnowledgeStatsApi.Current(out var problem);
                    if (api == null) { ShowMessage(problem); return; }
                    long revision = KnowledgeStatsApi.Revision(api);
                    if (revision == _shownRevision) return;
                    if (revision == 0) { ShowMessage("Waiting for the first working-hours change after loading."); _shownRevision = 0; return; }
                    Render(KnowledgeStatsApi.Read(api));
                    _shownRevision = revision;
                    _shownProblem = null;
                }
                catch (Exception exception)
                {
                    // Report once and stop instead of throwing every second.
                    _failed = true;
                    Debug.LogError(LogPrefix + "Refresh failed; tab disabled until reopened. " + exception);
                    Root.Clear();
                    Root.Add(UiParts.Label("Knowledge statistics failed to load. See Player.log.", UiParts.ConsumeBar));
                }
            }

            private void ShowMessage(string text)
            {
                if (text == _shownProblem) return;
                _shownProblem = text;
                _shownRevision = -1;
                Root.Clear();
                Root.Add(UiParts.Label(text, UiParts.Muted));
            }

            private void Render(KnowledgeSnapshot s)
            {
                Root.Clear();
                int hour = (int)Math.Floor(s.SnapshotHour - s.Today * 24.0);
                Root.Add(UiParts.Label("Day " + s.Today + ", " + hour.ToString("00") + ":00 snapshot", UiParts.Muted, 11));

                Section("Levels");
                Root.Add(UiParts.Label("All beavers count once, at their best job level. Per job: every beaver who has that job's level, former jobs included.", UiParts.Muted, 11));
                Root.Add(TableRow("", KnowledgeStatsApi.Bands, true));
                Root.Add(TableRow("All beavers", Strings(s.Overall), false));
                AddBandBar(s.Overall);
                foreach (var job in s.Jobs) Root.Add(TableRow(_jobName(job.Key), Strings(job.Value), false));
                if (s.Jobs.Count == 0) Root.Add(UiParts.Label("No job levels yet.", UiParts.Muted));

                Section("Stats");
                Root.Add(TableRow("Beavers with", new[] { "0 points", "1 point", "2 points", "3 points" }, true));
                for (int stat = 0; stat < 3; stat++)
                    Root.Add(TableRow(KnowledgeStatsApi.StatNames[stat], new[] { N(s.Stats[stat, 0]), N(s.Stats[stat, 1]), N(s.Stats[stat, 2]), N(s.Stats[stat, 3]) }, false));
                Root.Add(UiParts.Label("Keystone beavers (6 or more stat points): " + s.Keystones.Count, UiParts.Text));
                if (s.Keystones.Count > 0)
                {
                    int shown = Math.Min(s.Keystones.Count, MaxKeystonesShown);
                    var names = string.Join(", ", s.Keystones.GetRange(0, shown).ToArray());
                    if (s.Keystones.Count > shown) names += " and " + (s.Keystones.Count - shown) + " more";
                    var label = UiParts.Label(names, UiParts.Muted, 12);
                    label.style.whiteSpace = WhiteSpace.Normal;
                    Root.Add(label);
                }

                Section("Study and school, last " + KnowledgeSnapshot.DaysShown + " days");
                Root.Add(UiParts.Label("Booked when study is settled: a late settlement can add earlier hours to its day.", UiParts.Muted, 11));
                var columns = new List<string> { "Study XP", "Library Books", "School Books", "Kits at school", "Bonus grads" };
                if (s.HasFreeHours) columns.Add("Free hours");
                Root.Add(TableRow("Day", columns.ToArray(), true));
                foreach (var day in s.Days) Root.Add(TableRow("Day " + (int)day[0], DayCells(day, s.HasFreeHours), false));
                Root.Add(TableRow("All days", DayCells(s.Totals, s.HasFreeHours), true));
            }

            private void Section(string title)
            {
                var label = UiParts.Label(title, UiParts.Text, 14);
                label.style.marginTop = 10;
                label.style.unityFontStyleAndWeight = FontStyle.Bold;
                Root.Add(label);
            }

            private void AddBandBar(int[] bands)
            {
                int total = 0;
                foreach (var n in bands) total += n;
                if (total == 0) return;
                var row = UiParts.Row();
                var spacer = new VisualElement();
                spacer.style.width = NameWidth;
                row.Add(spacer);
                foreach (var n in bands)
                {
                    var cell = new VisualElement();
                    cell.style.width = CellWidth;
                    cell.Add(UiParts.Bar(100f * n / total, UiParts.SupplyBar, CellWidth - 10));
                    row.Add(cell);
                }
                Root.Add(row);
            }

            private static string[] DayCells(double[] d, bool freeHours)
            {
                var cells = new List<string> { d[1].ToString("0.#"), N((int)d[2]), N((int)d[3]), N((int)d[4]), N((int)d[5]) };
                if (freeHours) cells.Add(d[6].ToString("0.#") + " h");
                return cells.ToArray();
            }

            private static string[] Strings(int[] values) => Array.ConvertAll(values, N);

            private static string N(int value) => value.ToString();

            private static VisualElement TableRow(string name, string[] cells, bool heading)
            {
                var row = UiParts.Row();
                var color = heading ? UiParts.Muted : UiParts.Text;
                var first = UiParts.Label(name, color, 12);
                first.style.width = NameWidth;
                first.style.whiteSpace = WhiteSpace.Normal; // long job names wrap
                row.Add(first);
                foreach (var text in cells)
                {
                    var cell = UiParts.Label(text, color, 12);
                    cell.style.width = CellWidth;
                    cell.style.unityTextAlign = TextAnchor.MiddleRight;
                    cell.style.paddingRight = heading ? 4 : 10;
                    // Two-word headings wrap between words; one word ("Grandmaster") never breaks inside.
                    cell.style.whiteSpace = text.Contains(" ") ? WhiteSpace.Normal : WhiteSpace.NoWrap;
                    cell.style.overflow = Overflow.Hidden;
                    row.Add(cell);
                }
                return row;
            }
        }
    }
}
