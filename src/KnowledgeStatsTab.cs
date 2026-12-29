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
using Timberborn.TooltipSystem;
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

    // Plain copy of one Beaver Library knowledge snapshot (Knowledge statistics API v1 and v1.2), read on the
    // main thread. Beaver Library is optional: everything goes through reflection, no assembly reference.
    internal sealed class KnowledgeSnapshot
    {
        internal const int DaysShown = 5;
        internal long Revision;
        internal double SnapshotHour;
        internal int[] Overall = new int[5];
        internal readonly List<KeyValuePair<string, int[]>> Jobs = new List<KeyValuePair<string, int[]>>();
        internal readonly int[,] Stats = new int[3, 4];
        internal readonly List<string> Keystones = new List<string>();
        internal readonly List<double[]> Days = new List<double[]>(); // day, xp, library, school, kits, bonus, free hours
        internal readonly double[] Totals = new double[7];
        internal bool HasFreeHours; // API v1.1 (Beaver Library 0.8.1+)
        internal bool V12; // API v1.2 (Beaver Library 0.9.17+), only when every 1.2 member resolves
        internal readonly List<string> JobDisplay = new List<string>();      // parallel to Jobs
        internal readonly List<int[]> JobBandsNow = new List<int[]>();       // bands from currentOnly=true level counts
        internal readonly List<int> JobWorkersNow = new List<int>();
        internal readonly List<double> JobAvgNow = new List<double>(), JobAvgAll = new List<double>();
        internal int StudyingNow, LibrarySeatsUsed, KitsInSchoolNow, MaxSchoolDays;
        internal int[] KitsBySchoolDays = new int[0];                         // index = days 0..MaxSchoolDays
        internal readonly List<object[]> Schools = new List<object[]>();      // Name, KitsNow, Seats, TeachersPresent, TeachersNeeded, WingsGround, WingsUpper, BooksInStock, Powered
        internal readonly int[,] StatPercent = new int[3, 4];
        internal bool StatsBonusesOn;

        internal int Today => (int)Math.Floor(SnapshotHour / 24.0);
    }

    internal static class KnowledgeStatsApi
    {
        internal const string AssemblyName = "BeaverLibrary";
        internal static readonly string[] Bands = { "Novice", "Apprentice", "Journeyman", "Master", "Grandmaster" };
        internal static readonly string[] StatNames = { "Intelligence", "Strength", "Stamina" };
        private static readonly string[] SchoolProps = { "Name", "KitsNow", "Seats", "TeachersPresent", "TeachersNeeded", "WingsGround", "WingsUpper", "BooksInStock", "Powered" };
        private static bool _resolved;
        private static PropertyInfo _current, _apiVersion, _revision, _hour, _jobCount, _keystoneCount;
        private static MethodInfo _bands, _statCount, _jobName, _keystone, _daily;
        private static Type _statEnum;
        private static PropertyInfo[] _bandProps, _dayProps;
        private static PropertyInfo _keyName, _freeHours;
        // API v1.2 members, all or nothing (see Resolve12).
        private static bool _has12Members;
        private static PropertyInfo _minor, _studying, _seatsUsed, _schoolCount, _kitsInSchool, _maxSchoolDays, _statsBonusOn;
        private static MethodInfo _jobDisplay12, _jobLevels, _jobWorkers, _jobAverage, _school, _kitDays, _statPercent;
        private static PropertyInfo[] _schoolProps;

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
            if (_current != null) Resolve12(api);
            return _current != null;
        }

        // API v1.2 (Beaver Library 0.9.17): optional. All members or none; a partial set is read as 1.1.
        private static void Resolve12(Type api)
        {
            var schoolType = api.Assembly.GetType("BeaverLibrary.Api.KnowledgeSchool", false);
            _minor = api.GetProperty("ApiMinorVersion");
            _jobDisplay12 = api.GetMethod("GetJobDisplayName", new[] { typeof(int) });
            _jobLevels = api.GetMethod("GetJobLevelCounts", new[] { typeof(string), typeof(bool) });
            _jobWorkers = api.GetMethod("GetJobWorkersNow", new[] { typeof(string) });
            _jobAverage = api.GetMethod("GetJobAverageLevel", new[] { typeof(string), typeof(bool) });
            _studying = api.GetProperty("StudyingNow");
            _seatsUsed = api.GetProperty("LibrarySeatsUsed");
            _schoolCount = api.GetProperty("SchoolCount");
            _school = api.GetMethod("GetSchool", new[] { typeof(int) });
            _kitsInSchool = api.GetProperty("KitsInSchoolNow");
            _maxSchoolDays = api.GetProperty("MaxSchoolDays");
            _kitDays = api.GetMethod("GetKitSchoolDays", new[] { typeof(int) });
            _statPercent = api.GetMethod("GetStatEffectPercent", new[] { _statEnum, typeof(int) });
            _statsBonusOn = api.GetProperty("StatsBonusesOn");
            _schoolProps = schoolType == null ? null : Array.ConvertAll(SchoolProps, schoolType.GetProperty);
            var members = new object[] { _minor, _jobDisplay12, _jobLevels, _jobWorkers, _jobAverage, _studying, _seatsUsed, _schoolCount, _school, _kitsInSchool, _maxSchoolDays, _kitDays, _statPercent, _statsBonusOn, _schoolProps };
            _has12Members = Array.TrueForAll(members, m => m != null) && Array.TrueForAll(_schoolProps, p => p != null);
            if (!_has12Members && Array.Exists(members, m => m != null && m != (object)_minor)) Debug.LogWarning(KnowledgeStatsTab.LogPrefix + "Knowledge API 1.2 members incomplete; using 1.1.");
        }

        // True only when the live library reports API 1.2 and every 1.2 member resolved.
        internal static bool Is12(object api) => _has12Members && _minor != null && (int)_minor.GetValue(api) >= 2;

        // The live singleton, or null outside a loaded game. Read on every refresh: a cached instance
        // goes stale when the game unloads (API spec).
        internal static object Current(out string problem)
        {
            problem = null;
            if (!Resolve()) { problem = UiParts.T("SettlementStats.UiKnowledgeApiMissing"); return null; }
            var current = _current.GetValue(null);
            if (current == null) { problem = UiParts.T("SettlementStats.UiKnowledgeNoData"); return null; }
            int version = (int)_apiVersion.GetValue(current);
            if (version != 1) { problem = UiParts.T("SettlementStats.UiKnowledgeApiVersion", version); return null; }
            return current;
        }

        internal static long Revision(object api) => (long)_revision.GetValue(api);

        internal static KnowledgeSnapshot Read(object api)
        {
            var s = new KnowledgeSnapshot { Revision = Revision(api), SnapshotHour = (double)_hour.GetValue(api), HasFreeHours = _freeHours != null };
            s.V12 = Is12(api);
            s.Overall = Bands_(api, null);
            int jobs = (int)_jobCount.GetValue(api);
            for (int i = 0; i < jobs; i++)
            {
                var name = (string)_jobName.Invoke(api, new object[] { i });
                s.Jobs.Add(new KeyValuePair<string, int[]>(name, Bands_(api, name)));
                if (!s.V12) continue;
                s.JobDisplay.Add((string)_jobDisplay12.Invoke(api, new object[] { i }) ?? "");
                s.JobBandsNow.Add(LevelsToBands((int[])_jobLevels.Invoke(api, new object[] { name, true })));
                s.JobWorkersNow.Add((int)_jobWorkers.Invoke(api, new object[] { name }));
                s.JobAvgNow.Add((double)_jobAverage.Invoke(api, new object[] { name, true }));
                s.JobAvgAll.Add((double)_jobAverage.Invoke(api, new object[] { name, false }));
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
            if (s.V12) ReadLive12(api, s);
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

        // API v1.2 live values: study, seats, schools, school days, stat bonuses. Never LibrarySeatsTotal (returns 0).
        private static void ReadLive12(object api, KnowledgeSnapshot s)
        {
            s.StudyingNow = (int)_studying.GetValue(api);
            s.LibrarySeatsUsed = (int)_seatsUsed.GetValue(api);
            s.KitsInSchoolNow = (int)_kitsInSchool.GetValue(api);
            int maxDays = Math.Max(0, Math.Min((int)_maxSchoolDays.GetValue(api), 30));
            s.MaxSchoolDays = maxDays;
            s.KitsBySchoolDays = new int[maxDays + 1];
            for (int d = 0; d <= maxDays; d++) s.KitsBySchoolDays[d] = (int)_kitDays.Invoke(api, new object[] { d });
            int schools = (int)_schoolCount.GetValue(api);
            for (int i = 0; i < schools; i++) s.Schools.Add(SchoolValues(_school.Invoke(api, new object[] { i })));
            for (int stat = 0; stat < 3; stat++)
            {
                var value = Enum.ToObject(_statEnum, stat);
                for (int points = 0; points <= 3; points++)
                    s.StatPercent[stat, points] = (int)_statPercent.Invoke(api, new[] { value, (object)points });
            }
            s.StatsBonusesOn = (bool)_statsBonusOn.GetValue(api);
        }

        // KnowledgeSchool properties in SchoolProps order; Powered is null when the school needs no power.
        private static object[] SchoolValues(object school) => Array.ConvertAll(_schoolProps, p => p.GetValue(school));

        // Changes between revisions when people move in the live parts (study, seats, schools). 0 without API 1.2.
        internal static long LiveSignature(object api)
        {
            if (!Is12(api)) return 0;
            unchecked
            {
                long h = 17;
                h = h * 31 + (int)_studying.GetValue(api);
                h = h * 31 + (int)_seatsUsed.GetValue(api);
                h = h * 31 + (int)_kitsInSchool.GetValue(api);
                int count = (int)_schoolCount.GetValue(api);
                h = h * 31 + count;
                for (int i = 0; i < count; i++)
                {
                    var v = SchoolValues(_school.Invoke(api, new object[] { i }));
                    h = h * 31 + (int)v[1];   // KitsNow
                    h = h * 31 + (int)v[3];   // TeachersPresent
                    h = h * 31 + (int)v[7];   // BooksInStock
                    h = h * 31 + (v[8] == null ? 2 : ((bool)v[8] ? 1 : 0));
                }
                return h;
            }
        }

        // Exact levels 0..10 -> the five band counts (same cut-offs as LevelBandCounts.Add).
        internal static int[] LevelsToBands(int[] levels)
        {
            var bands = new int[5];
            if (levels == null) return bands;
            for (int level = 0; level < levels.Length && level <= 10; level++)
            {
                int band = level == 0 ? 0 : level <= 3 ? 1 : level <= 6 ? 2 : level <= 9 ? 3 : 4;
                bands[band] += levels[level];
            }
            return bands;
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

        // "BL_Schoolhouse.IronTeeth" -> "Schoolhouse"; "HH_HearthKitchen.Folktails" -> "Hearth Kitchen".
        internal static string PrettyJob(string template)
        {
            int dot = template.LastIndexOf('.');
            string name = dot >= 0 ? template.Substring(0, dot) : template;
            int prefix = name.IndexOf('_');
            if (prefix >= 1 && prefix <= 4) name = name.Substring(prefix + 1);
            var text = new System.Text.StringBuilder(name.Length + 4);
            for (int i = 0; i < name.Length; i++)
            {
                if (i > 0 && char.IsUpper(name[i]) && char.IsLower(name[i - 1])) text.Append(' ');
                text.Append(name[i]);
            }
            return text.Length == 0 ? template : text.ToString();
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
        private readonly ITooltipRegistrar _tooltips;
        private Dictionary<string, string> _jobNames;
        private Dictionary<string, string> _jobNamesByBase;
        private bool? _ownIconLoads;

        // Job template name -> the building's own display name ("BL_Schoolhouse.Folktails" -> its
        // localized name). Unknown templates keep the cleaned template name.
        private string JobName(string template)
        {
            if (template == "General") return UiParts.T("SettlementStats.UiNoJobYet");
            if (_jobNames == null)
            {
                _jobNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                _jobNamesByBase = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var spec in _specs.GetSpecs<TemplateSpec>())
                {
                    var blueprint = spec?.Blueprint;
                    if (spec?.TemplateName == null || blueprint == null || _jobNames.ContainsKey(spec.TemplateName) || !blueprint.HasSpec<LabeledEntitySpec>()) continue;
                    var key = blueprint.GetSpec<LabeledEntitySpec>().DisplayNameLocKey;
                    if (string.IsNullOrEmpty(key)) continue;
                    var name = _loc.T(key);
                    _jobNames.Add(spec.TemplateName, name);
                    int dot = spec.TemplateName.LastIndexOf('.');
                    if (dot > 0 && !_jobNamesByBase.ContainsKey(spec.TemplateName.Substring(0, dot))) _jobNamesByBase.Add(spec.TemplateName.Substring(0, dot), name);
                }
            }
            if (_jobNames.TryGetValue(template, out var exact)) return exact;
            int lastDot = template.LastIndexOf('.');
            if (lastDot > 0 && _jobNamesByBase.TryGetValue(template.Substring(0, lastDot), out var byBase)) return byBase;
            return KnowledgeStatsApi.PrettyJob(template);
        }

        public KnowledgeStatsTab(VisualElementLoader visualElementLoader, BatchControlDistrict batchControlDistrict, EventBus eventBus,
            BatchControlRowGroupFactory batchControlRowGroupFactory, IAssetLoader assetLoader, ISpecService specs, ILoc loc, ITooltipRegistrar tooltips)
            : base(visualElementLoader, batchControlDistrict, eventBus)
        {
            _rowGroups = batchControlRowGroupFactory;
            _assets = assetLoader;
            _specs = specs;
            _loc = loc;
            _tooltips = tooltips;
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
            header.Add(UiParts.Label(UiParts.T("SettlementStats.UiKnowledgeHeader"), UiParts.Muted, 11));
            // TImprove 4 UI wraps this tab's group too; AutoCollapseManagementGroups opened it empty.
            var services = SettlementStatsServices.Instance;
            if (services != null) TImproveNeutralizer.Watch(header, services.T);
            return header;
        }

        protected override IEnumerable<BatchControlRowGroup> GetRowGroups(IEnumerable<EntityComponent> entities)
        {
            var view = new View(JobName, _tooltips);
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
            private long _shownLive;
            private string _shownProblem;
            private bool _failed;
            private bool _showFormer;
            private KnowledgeSnapshot _last;
            private readonly Func<string, string> _jobName;
            private readonly ITooltipRegistrar _tooltips;

            private static readonly Color[] BandColors =
            {
                new Color(0.62f, 0.60f, 0.56f), new Color(0.46f, 0.70f, 0.34f), new Color(0.36f, 0.62f, 0.86f),
                new Color(0.86f, 0.70f, 0.30f), new Color(0.90f, 0.48f, 0.24f),
            };

            private static readonly string[] BandKeys =
            {
                "SettlementStats.UiBandNovice", "SettlementStats.UiBandApprentice", "SettlementStats.UiBandJourneyman",
                "SettlementStats.UiBandMaster", "SettlementStats.UiBandGrandmaster",
            };

            private static readonly float[] SchoolWidths = { 150, 70, 80, 80, 60, 70 };

            public View(Func<string, string> jobName, ITooltipRegistrar tooltips)
            {
                _jobName = jobName;
                _tooltips = tooltips;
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
                    if (revision == 0) { ShowMessage(UiParts.T("SettlementStats.UiKnowledgeWaiting")); _shownRevision = 0; return; }
                    long live = KnowledgeStatsApi.LiveSignature(api);
                    if (revision == _shownRevision && live == _shownLive) return;
                    _last = KnowledgeStatsApi.Read(api);
                    Render(_last);
                    _shownRevision = revision;
                    _shownLive = live;
                    _shownProblem = null;
                }
                catch (Exception exception)
                {
                    // Report once and stop instead of throwing every second.
                    _failed = true;
                    Debug.LogError(LogPrefix + "Refresh failed; tab disabled until reopened. " + exception);
                    Root.Clear();
                    Root.Add(UiParts.Label(UiParts.T("SettlementStats.UiKnowledgeLoadFailed"), UiParts.ConsumeBar));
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

            private void Tip(VisualElement e, string text)
            {
                if (_tooltips == null || e == null) return;
                try { _tooltips.Register(e, text); } catch (Exception) { }
            }

            private void Render(KnowledgeSnapshot s)
            {
                Root.Clear();
                int hour = (int)Math.Floor(s.SnapshotHour - s.Today * 24.0);
                Root.Add(UiParts.Label(UiParts.T("SettlementStats.UiSnapshotLine", s.Today, hour.ToString("00")), UiParts.Muted, 11));
                NowSection(s);
                JobsSection(s);
                if (s.V12) SchoolsSection(s);
                StatsSection(s);
                DaysSection(s);
            }

            private void NowSection(KnowledgeSnapshot s)
            {
                Section(UiParts.T("SettlementStats.UiNowSection"), UiParts.T("SettlementStats.UiNowSectionTip"));
                var now = UiParts.Row();
                now.style.flexWrap = Wrap.Wrap;
                now.style.alignItems = Align.FlexStart;
                if (s.V12)
                {
                    now.Add(Box(UiParts.T("SettlementStats.UiLearningBox"), UiParts.T("SettlementStats.UiLearningBoxText", s.StudyingNow, s.LibrarySeatsUsed, s.KitsInSchoolNow), UiParts.T("SettlementStats.UiLearningBoxTip")));
                    now.Add(Box(UiParts.T("SettlementStats.UiExpertiseBox"), UiParts.T("SettlementStats.UiExpertiseBoxText12", TownAverage(s).ToString("0.0"), s.Overall[3], s.Overall[4]), UiParts.T("SettlementStats.UiExpertiseBoxTip")));
                }
                else
                {
                    int todayBooks = 0, todayKits = 0;
                    foreach (var row in s.Days)
                    {
                        if ((int)row[0] != s.Today) continue;
                        todayBooks = (int)(row[2] + row[3]);
                        todayKits = (int)row[4];
                        break;
                    }
                    now.Add(Box(UiParts.T("SettlementStats.UiTodayBox"), UiParts.T("SettlementStats.UiTodayBoxText", todayBooks, todayKits), UiParts.T("SettlementStats.UiTodayBoxTip")));
                    now.Add(Box(UiParts.T("SettlementStats.UiExpertiseBox"), UiParts.T("SettlementStats.UiExpertiseBoxText", Total(s.Overall), s.Overall[3], s.Overall[4]), UiParts.T("SettlementStats.UiExpertiseBoxTip")));
                }
                string keystones = UiParts.T("SettlementStats.UiKeystoneNone");
                if (s.Keystones.Count > 0)
                {
                    int shown = Math.Min(s.Keystones.Count, MaxKeystonesShown);
                    var names = string.Join(", ", s.Keystones.GetRange(0, shown).ToArray());
                    if (s.Keystones.Count > shown) names += " " + UiParts.T("SettlementStats.UiAndMore", s.Keystones.Count - shown);
                    keystones = s.Keystones.Count + ": " + names;
                }
                now.Add(Box(UiParts.T("SettlementStats.UiKeystoneBox"), keystones, UiParts.T("SettlementStats.UiKeystoneBoxTip")));
                Root.Add(now);
            }

            private void JobsSection(KnowledgeSnapshot s)
            {
                Section(UiParts.T("SettlementStats.UiJobsSection"), UiParts.T("SettlementStats.UiJobsSectionTip"));
                if (s.V12)
                {
                    var former = new Toggle(UiParts.T("SettlementStats.UiShowFormer")) { value = _showFormer };
                    former.labelElement.style.color = UiParts.Muted;
                    former.labelElement.style.fontSize = 11;
                    former.RegisterValueChangedCallback(e =>
                    {
                        _showFormer = e.newValue;
                        if (_last != null) Render(_last);
                        _shownRevision = -1;
                        _nextRefresh = 0;
                    });
                    Tip(former, UiParts.T("SettlementStats.UiShowFormerTip"));
                    Root.Add(former);
                }
                bool current = s.V12 && !_showFormer;
                var head = JobRow("",
                    UiParts.T(current ? "SettlementStats.UiJobsWorkersNow" : "SettlementStats.UiJobsBeavers"),
                    s.V12 ? UiParts.T("SettlementStats.UiJobsAvg") : null,
                    UiParts.Label(UiParts.T("SettlementStats.UiJobsLevels"), UiParts.Muted, 12),
                    UiParts.T("SettlementStats.UiJobsBest"), true);
                Tip(head[1], UiParts.T(current ? "SettlementStats.UiJobsWorkersNowTip" : "SettlementStats.UiJobsBeaversTip"));
                if (s.V12) Tip(head[2], UiParts.T("SettlementStats.UiJobsAvgTip"));
                Tip(head[s.V12 ? 3 : 2], UiParts.T("SettlementStats.UiJobsLevelsTip"));
                Tip(head[head.childCount - 1], UiParts.T("SettlementStats.UiJobsBestTip"));
                Root.Add(head);

                var lines = new List<JobLine>();
                for (int i = 0; i < s.Jobs.Count; i++)
                {
                    int[] bands = current ? s.JobBandsNow[i] : s.Jobs[i].Value;
                    int workers = current ? s.JobWorkersNow[i] : Total(bands);
                    if (current && workers == 0) continue;
                    double avg = 0;
                    if (s.V12) avg = current ? s.JobAvgNow[i] : s.JobAvgAll[i];
                    lines.Add(new JobLine { Name = JobTitle(s, i), Bands = bands, Workers = workers, Avg = avg });
                }
                lines.Sort((a, b) =>
                {
                    int byCount = Total(b.Bands).CompareTo(Total(a.Bands));
                    return byCount != 0 ? byCount : string.Compare(a.Name, b.Name, StringComparison.Ordinal);
                });
                Root.Add(JobRow(UiParts.T("SettlementStats.UiAllBeavers"), N(Total(s.Overall)),
                    s.V12 ? TownAverage(s).ToString("0.0") : null, StackedBar(s.Overall), BestBand(s.Overall), false));
                foreach (var line in lines)
                    Root.Add(JobRow(line.Name, N(line.Workers), s.V12 ? line.Avg.ToString("0.0") : null, StackedBar(line.Bands), BestBand(line.Bands), false));
                if (s.Jobs.Count == 0) Root.Add(UiParts.Label(UiParts.T("SettlementStats.UiNoJobLevels"), UiParts.Muted));
                var legend = UiParts.Row();
                legend.style.flexWrap = Wrap.Wrap;
                string[] ranges = { "0", "1\u20133", "4\u20136", "7\u20139", "10" };
                for (int i = 0; i < BandKeys.Length; i++)
                {
                    var swatch = new VisualElement();
                    swatch.style.width = 10;
                    swatch.style.height = 10;
                    swatch.style.backgroundColor = BandColors[i];
                    swatch.style.marginLeft = 8;
                    swatch.style.marginRight = 3;
                    legend.Add(swatch);
                    legend.Add(UiParts.Label(UiParts.T(BandKeys[i]) + " " + ranges[i], UiParts.Muted, 11));
                }
                Root.Add(legend);
                Root.Add(UiParts.Label(UiParts.T(current ? "SettlementStats.UiJobsCurrentNote" : "SettlementStats.UiJobsFormerNote"), UiParts.Muted, 11));
            }

            private void SchoolsSection(KnowledgeSnapshot s)
            {
                Section(UiParts.T("SettlementStats.UiSchoolsSection"), UiParts.T("SettlementStats.UiSchoolsSectionTip"));
                if (s.Schools.Count == 0)
                {
                    Root.Add(UiParts.Label(UiParts.T("SettlementStats.UiNoSchools"), UiParts.Muted));
                    return;
                }
                // "School" has no tooltip key in the language files yet.
                var head = SchoolRow(new[]
                {
                    UiParts.T("SettlementStats.UiSchool"), UiParts.T("SettlementStats.UiSchoolKits"), UiParts.T("SettlementStats.UiSchoolTeachers"),
                    UiParts.T("SettlementStats.UiSchoolWings"), UiParts.T("SettlementStats.UiSchoolBooks12"), UiParts.T("SettlementStats.UiSchoolPower"),
                }, UiParts.Muted);
                Tip(head[1], UiParts.T("SettlementStats.UiSchoolKitsTip"));
                Tip(head[2], UiParts.T("SettlementStats.UiSchoolTeachersTip"));
                Tip(head[3], UiParts.T("SettlementStats.UiSchoolWingsTip"));
                Tip(head[4], UiParts.T("SettlementStats.UiSchoolBooks12Tip"));
                Tip(head[5], UiParts.T("SettlementStats.UiSchoolPowerTip"));
                Root.Add(head);
                foreach (var school in s.Schools)
                {
                    string name = (string)school[0] ?? "";
                    int kits = (int)school[1], seats = (int)school[2], present = (int)school[3], needed = (int)school[4];
                    int ground = (int)school[5], upper = (int)school[6], books = (int)school[7];
                    bool? powered = (bool?)school[8];
                    bool partner = needed == 0 && books == 0; // partner school: no teachers, no books
                    var reasons = new List<string>();
                    if (needed > 0 && present == 0) reasons.Add(UiParts.T("SettlementStats.UiSchoolNoTeacher"));
                    if (needed > 0 && books == 0) reasons.Add(UiParts.T("SettlementStats.UiSchoolNoBooks"));
                    if (powered == false) reasons.Add(UiParts.T("SettlementStats.UiSchoolNoPower"));
                    string power = powered == null ? "\u2013" : powered.Value ? UiParts.T("SettlementStats.UiYes") : UiParts.T("SettlementStats.UiNo");
                    Root.Add(SchoolRow(new[]
                    {
                        name,
                        kits + "/" + seats,
                        partner ? "\u2013" : present + "/" + needed,
                        ground + "/" + upper,
                        partner ? "\u2013" : books.ToString(),
                        power,
                    }, reasons.Count > 0 ? UiParts.ConsumeBar : UiParts.Text));
                    if (reasons.Count > 0) Root.Add(UiParts.Label(string.Join("; ", reasons.ToArray()), UiParts.ConsumeBar, 11));
                }
                var days = new List<string>();
                for (int d = 0; d < s.KitsBySchoolDays.Length; d++)
                {
                    int n = s.KitsBySchoolDays[d];
                    days.Add(d == s.KitsBySchoolDays.Length - 1
                        ? UiParts.T("SettlementStats.UiKitsDaysLast", d, n)
                        : UiParts.T("SettlementStats.UiKitsDays", d, n));
                }
                Root.Add(UiParts.Label(UiParts.T("SettlementStats.UiKitsByDays") + " " + string.Join(" \u00B7 ", days.ToArray()), UiParts.Muted, 11));
            }

            private void StatsSection(KnowledgeSnapshot s)
            {
                Section(UiParts.T("SettlementStats.UiStatsSection"), UiParts.T("SettlementStats.UiStatsSectionTip"));
                string[] statKeys = { "SettlementStats.UiStatIntelligence", "SettlementStats.UiStatStrength", "SettlementStats.UiStatStamina" };
                for (int stat = 0; stat < 3; stat++)
                {
                    string name = UiParts.T(statKeys[stat]);
                    int withPoints = s.Stats[stat, 1] + s.Stats[stat, 2] + s.Stats[stat, 3];
                    string text = withPoints == 0
                        ? UiParts.T("SettlementStats.UiStatNone", name)
                        : UiParts.T("SettlementStats.UiStatLine", name, withPoints, s.Stats[stat, 1], s.Stats[stat, 2], s.Stats[stat, 3]);
                    if (s.V12 && withPoints > 0)
                    {
                        text += " " + UiParts.T("SettlementStats.UiStatEffect", s.StatPercent[stat, 1], s.StatPercent[stat, 2], s.StatPercent[stat, 3]);
                        if (!s.StatsBonusesOn) text += " " + UiParts.T("SettlementStats.UiStatOff");
                    }
                    var line = UiParts.Label(text, UiParts.Text, 12);
                    line.style.whiteSpace = WhiteSpace.Normal;
                    Root.Add(line);
                }
            }

            private void DaysSection(KnowledgeSnapshot s)
            {
                Section(UiParts.T("SettlementStats.UiDaysSection", KnowledgeSnapshot.DaysShown), UiParts.T("SettlementStats.UiDaysSectionTip"));
                Root.Add(UiParts.Label(UiParts.T(s.V12 ? "SettlementStats.UiDaysNote12" : "SettlementStats.UiStudyNote"), UiParts.Muted, 11));
                var columns = new List<string> { UiParts.T("SettlementStats.UiDaysBooks"), UiParts.T("SettlementStats.UiStudyXp"), UiParts.T("SettlementStats.UiKitsAtSchool"), UiParts.T("SettlementStats.UiDaysBonus") };
                var columnTips = new List<string> { UiParts.T("SettlementStats.UiDaysBooksTip"), UiParts.T("SettlementStats.UiStudyXpTip"), UiParts.T("SettlementStats.UiKitsAtSchoolTip"), UiParts.T("SettlementStats.UiDaysBonusTip") };
                if (s.HasFreeHours)
                {
                    columns.Add(UiParts.T("SettlementStats.UiDaysHoursSaved"));
                    columnTips.Add(UiParts.T("SettlementStats.UiDaysHoursSavedTip"));
                }
                var header = TableRow(UiParts.T("SettlementStats.UiDay"), columns.ToArray(), true);
                for (int i = 0; i < columnTips.Count; i++) Tip(header[i + 1], columnTips[i]);
                Root.Add(header);
                foreach (var day in s.Days)
                {
                    string label = (int)day[0] == s.Today ? UiParts.T("SettlementStats.UiTodaySoFar") : UiParts.T("SettlementStats.UiDayRow", (int)day[0]);
                    Root.Add(TableRow(label, DayCells(day, s.HasFreeHours), false));
                }
                Root.Add(TableRow(UiParts.T("SettlementStats.UiAllDays"), DayCells(s.Totals, s.HasFreeHours), true));
            }

            private void Section(string title, string tip)
            {
                var label = UiParts.Label(title, UiParts.Text, 14);
                label.style.marginTop = 10;
                label.style.unityFontStyleAndWeight = FontStyle.Bold;
                Tip(label, tip);
                Root.Add(label);
            }

            // One card of the Now section: title, value, hover text.
            private VisualElement Box(string title, string text, string tip)
            {
                var box = new VisualElement();
                box.style.flexGrow = 1;
                box.style.flexBasis = 0;
                box.style.minWidth = 150;
                box.style.marginRight = 6;
                box.style.marginTop = 4;
                box.style.paddingLeft = 6;
                box.style.paddingRight = 6;
                box.style.paddingTop = 6;
                box.style.paddingBottom = 6;
                box.style.backgroundColor = new Color(0f, 0f, 0f, 0.25f);
                var heading = UiParts.Label(title, UiParts.Text, 12);
                heading.style.unityFontStyleAndWeight = FontStyle.Bold;
                box.Add(heading);
                var body = UiParts.Label(text, UiParts.Text, 12);
                body.style.whiteSpace = WhiteSpace.Normal;
                box.Add(body);
                Tip(box, tip);
                return box;
            }

            // Job | Beavers (or Workers now) | Avg level (API 1.2 only, null omits it) | Levels | Best.
            // Heading rows pass a label as the bar cell.
            private VisualElement JobRow(string name, string count, string avg, VisualElement bar, string best, bool heading)
            {
                var row = UiParts.Row();
                var color = heading ? UiParts.Muted : UiParts.Text;
                var first = UiParts.Label(name, color, 12);
                first.style.width = 150;
                first.style.whiteSpace = WhiteSpace.Normal;
                row.Add(first);
                var beavers = UiParts.Label(count, color, 12);
                beavers.style.width = 70;
                beavers.style.whiteSpace = WhiteSpace.Normal; // "Trabajando ahora" is wider than the column
                beavers.style.unityTextAlign = TextAnchor.MiddleRight;
                beavers.style.paddingRight = 8;
                row.Add(beavers);
                if (avg != null)
                {
                    var average = UiParts.Label(avg, color, 12);
                    average.style.width = 60;
                    average.style.unityTextAlign = TextAnchor.MiddleRight;
                    average.style.paddingRight = 8;
                    average.style.whiteSpace = WhiteSpace.Normal;
                    row.Add(average);
                }
                var levels = new VisualElement();
                levels.style.width = 170;
                levels.style.paddingLeft = 8;
                levels.Add(bar);
                row.Add(levels);
                var bestLabel = UiParts.Label(best, color, 12);
                bestLabel.style.width = 110;
                bestLabel.style.paddingLeft = 8;
                row.Add(bestLabel);
                return row;
            }

            // Schools table row: name, kits/seats, teachers, wings, books, power.
            private VisualElement SchoolRow(string[] cells, Color color)
            {
                var row = UiParts.Row();
                for (int c = 0; c < cells.Length; c++)
                {
                    var cell = UiParts.Label(cells[c], color, 12);
                    cell.style.width = SchoolWidths[c];
                    cell.style.whiteSpace = WhiteSpace.Normal;
                    cell.style.unityTextAlign = c == 0 ? TextAnchor.MiddleLeft : TextAnchor.MiddleRight;
                    cell.style.paddingRight = c == 0 ? 4 : 8;
                    row.Add(cell);
                }
                return row;
            }

            // One coloured part per band with beavers, 160 px wide in total.
            private VisualElement StackedBar(int[] bands)
            {
                int total = Total(bands);
                var bar = UiParts.Row();
                bar.style.width = 160;
                bar.style.height = 10;
                bar.style.backgroundColor = UiParts.Track;
                var parts = new List<string>();
                for (int i = 0; i < bands.Length; i++)
                {
                    if (bands[i] <= 0) continue;
                    var part = new VisualElement();
                    part.style.width = 160f * bands[i] / total;
                    part.style.height = 10;
                    part.style.backgroundColor = BandColors[i];
                    bar.Add(part);
                    parts.Add(UiParts.T(BandKeys[i]) + " " + bands[i]);
                }
                if (parts.Count > 0) Tip(bar, string.Join(" \u00B7 ", parts.ToArray()));
                return bar;
            }

            private string JobTitle(KnowledgeSnapshot s, int i)
            {
                string display = i < s.JobDisplay.Count ? s.JobDisplay[i] : "";
                return string.IsNullOrEmpty(display) ? _jobName(s.Jobs[i].Key) : display;
            }

            // Mean level over all workers with a job, weighted by workers. 0 when nobody works.
            private static double TownAverage(KnowledgeSnapshot s)
            {
                double sum = 0;
                int workers = 0;
                for (int i = 0; i < s.JobWorkersNow.Count; i++)
                {
                    sum += s.JobAvgNow[i] * s.JobWorkersNow[i];
                    workers += s.JobWorkersNow[i];
                }
                return workers == 0 ? 0 : sum / workers;
            }

            private static string BestBand(int[] bands)
            {
                string best = "";
                for (int i = 0; i < bands.Length; i++)
                    if (bands[i] > 0) best = UiParts.T(BandKeys[i]);
                return best;
            }

            private static int Total(int[] values)
            {
                int total = 0;
                foreach (var n in values) total += n;
                return total;
            }

            private static string[] DayCells(double[] d, bool freeHours)
            {
                int books = (int)(d[2] + d[3]);
                var cells = new List<string> { N(books), d[1].ToString("0.#"), N((int)d[4]), N((int)d[5]) };
                if (freeHours) cells.Add(d[6].ToString("0.#") + " h");
                return cells.ToArray();
            }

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

            private sealed class JobLine
            {
                public string Name;
                public int[] Bands;
                public int Workers;
                public double Avg;
            }
        }
    }
}
