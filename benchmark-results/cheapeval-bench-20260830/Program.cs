using System.Diagnostics;
using System.Text.Json;
using AcaTime.ScheduleCommon.Models.Api;
using AcaTime.ScheduleCommon.Models.Calc;
using AcaTime.ScheduleCommon.Services;
using AcaTime.ScheduleCommon.Utils;
using AcaTime.ScriptModels;

var tmp = "/var/folders/cd/q7s4s2z53fs8qj5j4j4z1nfw0000gn/T/opencode";

var dataFile = args.Length > 0 ? args[0] : "api-scheduledata.json";
var json = File.ReadAllText(Path.Combine(tmp, dataFile));
var dto = JsonSerializer.Deserialize<SimplifiedScheduleDataDto>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
var data = ReverseScheduleMapper.CreateScheduleAlgorithmData(dto);
var root = data.FacultySeason;
var uf = data.UserFunctions;

// ---------- expand slots: one weekly series per GS ----------
long slotId = 1;
var rnd = new Random(42);
int maxPairs = Math.Max(1, root.MaxLessonsPerDay);
foreach (var gs in root.GroupSubjects)
{
    int lessons = Math.Max(1, gs.Subject.NumberOfLessons);
    for (int i = 0; i < lessons; i++)
    {
        var date = root.BeginSeason.Date.AddDays(7 * i);
        if (date > root.EndSeason.Date) date = root.BeginSeason.Date.AddDays(7 * (i % 12));
        gs.ScheduleSlots.Add(new ScheduleSlotDTO
        {
            Id = slotId++, LessonNumber = i, Date = date, PairNumber = 1 + (i % maxPairs),
            LessonSeriesLength = lessons, LessonSeriesId = 1, GroupSubject = gs
        });
    }
}
int totalSlots = root.GroupSubjects.Sum(g => g.ScheduleSlots.Count);
int totalDates = (root.EndSeason.Date - root.BeginSeason.Date).Days + 1;
Console.WriteLine($"season days={totalDates} groupSubjects={root.GroupSubjects.Count} slots={totalSlots}");

// ---------- per-(gs,date) index ----------
var idx = new Dictionary<long, Dictionary<DateTime, List<ScheduleSlotDTO>>>();
foreach (var gs in root.GroupSubjects)
{
    var byDate = new Dictionary<DateTime, List<ScheduleSlotDTO>>();
    foreach (var s in gs.ScheduleSlots)
    {
        if (!byDate.TryGetValue(s.Date.Date, out var b)) byDate[s.Date.Date] = b = new List<ScheduleSlotDTO>();
        b.Add(s);
    }
    idx[gs.Id] = byDate;
}

// ---------- families: (name, unit-key-of-group-entry or null, unit->gsIds) ----------
var families = new List<Family>
{
    new("gs", null, root.GroupSubjects.ToDictionary(g => g.Id, g => new List<long> { g.Id })),
    new("subgroupVariant", g => g.SubgroupVariantId ?? -1,
        root.GroupSubjects.SelectMany(g => g.Groups.Where(x => x.SubgroupVariantId.HasValue).Select(x => (k: x.SubgroupVariantId!.Value, g.Id)))
            .GroupBy(x => x.k).ToDictionary(k => k.Key, k => k.Select(x => x.Item2).Distinct().ToList())),
    new("subgroup", g => g.SubgroupId ?? -1,
        root.GroupSubjects.SelectMany(g => g.Groups.Where(x => x.SubgroupId.HasValue).Select(x => (k: x.SubgroupId!.Value, g.Id)))
            .GroupBy(x => x.k).ToDictionary(k => k.Key, k => k.Select(x => x.Item2).Distinct().ToList())),
    new("studentGroup", g => g.Id,
        root.GroupSubjects.SelectMany(g => g.Groups.Select(x => (k: x.Id, g.Id)))
            .GroupBy(x => x.k).ToDictionary(k => k.Key, k => k.Select(x => x.Item2).Distinct().ToList())),
    new("teacher", null,
        root.GroupSubjects.GroupBy(g => g.Teacher.Id).ToDictionary(k => k.Key, k => k.Select(g => g.Id).Distinct().ToList())),
    new("courseYear", g => g.CourseYearId,
        root.GroupSubjects.SelectMany(g => g.Groups.Select(x => (k: x.CourseYearId, g.Id)))
            .GroupBy(x => x.k).ToDictionary(k => k.Key, k => k.Select(x => x.Item2).Distinct().ToList())),
};

SlicedSeasonView.Idx = idx;
var wrappers = root.GroupSubjects.ToDictionary(g => g.Id, g => new SlicedGS(g));
var view = new SlicedSeasonView(root, wrappers.Values.ToList());
foreach (var w in wrappers.Values) { w._v = view; w.FacultyRef = view; }
var familySubsets = new Dictionary<string, Dictionary<long, List<SlicedGS>>>();
foreach (var fam in families)
    familySubsets[fam.Name] = fam.Members.ToDictionary(kv => kv.Key, kv => kv.Value.Select(id => wrappers[id]).ToList());
SlicedSeasonView.FamilySubsets = familySubsets;

// ---------- compile rules ----------
var scriptSvc = new ScriptExecutionService();
var rules = new List<(long id, string name, Func<IFacultySeason, int> f)>();
foreach (var est in uf.ScheduleEstimations)
{
    var f = await scriptSvc.CompileScheduleEstimationAsync(est.MainScript!);
    rules.Add((est.Id!.Value, est.Name, f));
}

int Full(Func<IFacultySeason, int> f) => f(root);
var allDates = Enumerable.Range(0, totalDates).Select(d => root.BeginSeason.Date.AddDays(d)).ToList();
var datesArr = allDates.ToArray();
var sw = new Stopwatch();

// per rule: build cell table for a family (uses static state — call before any moves)
Dictionary<long, HashSet<DateTime>> Occupancy(Family fam)
{
    var occ = new Dictionary<long, HashSet<DateTime>>();
    foreach (var g in root.GroupSubjects)
        if (fam.GsUnits.TryGetValue(g.Id, out var units))
            foreach (var u in units)
                foreach (var d in idx[g.Id].Keys)
                {
                    if (!occ.TryGetValue(u, out var set)) occ[u] = set = new HashSet<DateTime>();
                    set.Add(d);
                }
    return occ;
}

(Dictionary<long, int> baselines, Dictionary<(long, DateTime), int> cells, int allEmpty) BuildTable(Func<IFacultySeason, int> f, Family fam, Dictionary<long, HashSet<DateTime>> occ)
{
    var baselines = new Dictionary<long, int>();
    var cells = new Dictionary<(long, DateTime), int>();
    view.Mode = ViewMode.AllGs; view.Filter = DateTime.MinValue; view.GroupUnit = null;
    int allEmpty = f(view);
    foreach (var (u, ds) in occ)
    {
        view.Mode = ViewMode.Subset; view.SubsetKey = (fam.Name, u);
        view.GroupUnit = fam.GroupKeyOf == null ? null : (u, fam.GroupKeyOf);
        view.Filter = DateTime.MinValue;
        baselines[u] = f(view);
        foreach (var d in ds) { view.Filter = d; cells[(u, d)] = f(view); }
    }
    return (baselines, cells, allEmpty);
}

Console.WriteLine("\n=== family search per rule (static verify + move probes) ===");

// random move probe infrastructure: returns list of (slots, oldPositions) and mutates state
List<(ScheduleSlotDTO s, DateTime d, int p)> ApplyRandomMove(List<(GroupSubjectDTO gs, List<ScheduleSlotDTO> slots)> seriesList, bool singleSlot)
{
    var entry = seriesList[rnd.Next(seriesList.Count)];
    var slots = singleSlot ? new List<ScheduleSlotDTO> { entry.slots[rnd.Next(entry.slots.Count)] } : entry.slots;
    var old = slots.Select(s => (s, s.Date, s.PairNumber)).ToList();
    foreach (var (s, _, _) in old)
    {
        var nd = datesArr[rnd.Next(datesArr.Length)];
        s.Date = nd; s.PairNumber = 1 + rnd.Next(maxPairs);
        var byDate = idx[s.GroupSubject.Id];
        // note: for probe we don't maintain idx buckets for old date removal (cells recomputed from scratch in this test)
    }
    return old;
}

var chosen = new Dictionary<long, (Family fam, double cellUs, double verifyMs, int probeFails)>();

foreach (var (id, name, f) in rules)
{
    for (int i = 0; i < 3; i++) Full(f);
    sw.Restart(); for (int i = 0; i < 20; i++) Full(f); sw.Stop();
    double fullMs = sw.Elapsed.TotalMilliseconds / 20;

    var seriesList = root.GroupSubjects
        .SelectMany(g => g.ScheduleSlots.Select(s => (g, s)))
        .GroupBy(x => (Id: x.g.Id, Series: x.s.LessonSeriesId))
        .Select(g => (gs: g.First().g, slots: g.Select(x => x.s).ToList()))
        .ToList();

    Family? best = null; double cellUs = 0, verifyMs = 0; int fails = 0;
    foreach (var fam in families)
    {
        var occ = Occupancy(fam);
        if (occ.Count == 0) continue;
        sw.Restart();
        var (baselines, cells, allEmpty) = BuildTable(f, fam, occ);
        long predicted = allEmpty;
        foreach (var kv in cells) predicted += (long)kv.Value - baselines[kv.Key.Item1];
        int actual = Full(f);
        double staticMs = sw.Elapsed.TotalMilliseconds;
        int nCells = cells.Count + baselines.Count;
        if (predicted != actual) { Console.WriteLine($"      [{id}] fam={fam.Name}: static FAIL ({actual - predicted})"); continue; }

        // move probes: 6 series + 6 single-slot; recompute affected cells; verify prediction
        int probeFails = 0;
        for (int probe = 0; probe < 12 && probeFails == 0; probe++)
        {
            bool single = probe >= 6;
            var entry = seriesList[rnd.Next(seriesList.Count)];
            var slots = single ? new List<ScheduleSlotDTO> { entry.slots[rnd.Next(entry.slots.Count)] } : entry.slots;
            var old = slots.Select(s => (s, s.Date, s.PairNumber)).ToList();
            var affectedUnits = new HashSet<long>();
            foreach (var (s, _, _) in old)
                if (fam.GsUnits.TryGetValue(s.GroupSubject.Id, out var us))
                    foreach (var u in us) affectedUnits.Add(u);
            var affectedDates = new HashSet<DateTime>();
            foreach (var (s, od, _) in old)
            {
                affectedDates.Add(od.Date);
                var nd = datesArr[rnd.Next(datesArr.Length)];
                s.Date = nd; s.PairNumber = 1 + rnd.Next(maxPairs);
                affectedDates.Add(nd);
                var byDate = idx[s.GroupSubject.Id];
                byDate[od.Date].Remove(s);
                if (!byDate.TryGetValue(nd, out var nb)) byDate[nd] = nb = new List<ScheduleSlotDTO>();
                nb.Add(s);
            }
            long pred = allEmpty;
            foreach (var kv in cells) pred += (long)kv.Value - baselines[kv.Key.Item1];
            foreach (var u in affectedUnits)
            {
                view.Mode = ViewMode.Subset; view.SubsetKey = (fam.Name, u);
                view.GroupUnit = fam.GroupKeyOf == null ? null : (u, fam.GroupKeyOf);
                foreach (var d in affectedDates)
                {
                    view.Filter = d;
                    int cellNew = f(view);
                    int oldCell = cells.TryGetValue((u, d), out var oc) ? oc : baselines[u];
                    pred += (long)cellNew - oldCell;
                }
            }
            if (pred != Full(f)) probeFails++;
            // restore
            foreach (var (s, od, op) in old)
            {
                var byDate = idx[s.GroupSubject.Id];
                byDate[s.Date.Date].Remove(s);
                s.Date = od; s.PairNumber = op;
                if (!byDate.TryGetValue(od.Date, out var nb)) byDate[od.Date] = nb = new List<ScheduleSlotDTO>();
                nb.Add(s);
            }
        }
        if (probeFails == 0)
        {
            best = fam; cellUs = staticMs / nCells * 1000; verifyMs = staticMs;
            Console.WriteLine($"      [{id}] fam={fam.Name}: static OK + 12 probes OK (cell={cellUs:F1}us, table={staticMs:F0}ms, cells={cells.Count})");
            break;
        }
        else
        {
            Console.WriteLine($"      [{id}] fam={fam.Name}: static OK but PROBES FAILED ({probeFails})");
            fails++;
        }
    }
    chosen[id] = (best!, cellUs, verifyMs, fails);
    Console.WriteLine($"[{id}] {name}: full={fullMs:F2}ms => {(best != null ? $"family={best!.Name}" : "NO family — fallback full")}");
}

Console.WriteLine("\n=== move-delta (series move) with chosen family ===");
double totDelta = 0, totFull = 0;
foreach (var (id, name, f) in rules)
{
    var (fam, cellUs, _, _) = chosen[id];
    if (fam == null) { Console.WriteLine($"[{id}] fallback — skip"); totDelta += 10; totFull += 10; continue; }

    var occ = Occupancy(fam);
    var (baselines, cells, allEmpty) = BuildTable(f, fam, occ);
    var seriesList = root.GroupSubjects
        .SelectMany(g => g.ScheduleSlots.Select(s => (g, s)))
        .GroupBy(x => (Id: x.g.Id, Series: x.s.LessonSeriesId))
        .Select(g => (gs: g.First().g, slots: g.Select(x => x.s).ToList()))
        .ToList();

    int mismatches = 0, trials = 40;
    double deltaMs = 0;
    for (int tr = 0; tr < trials; tr++)
    {
        var entry = seriesList[rnd.Next(seriesList.Count)];
        var slots = entry.slots;
        var old = slots.Select(s => (s, s.Date, s.PairNumber)).ToList();
        var affectedUnits = new HashSet<long>();
        if (fam.GsUnits.TryGetValue(entry.gs.Id, out var us)) foreach (var u in us) affectedUnits.Add(u);
        var affectedDates = new HashSet<DateTime>();
        foreach (var (s, od, _) in old)
        {
            affectedDates.Add(od.Date);
            var nd = datesArr[rnd.Next(datesArr.Length)];
            s.Date = nd; s.PairNumber = 1 + rnd.Next(maxPairs);
            affectedDates.Add(nd);
            var byDate = idx[s.GroupSubject.Id];
            byDate[od.Date].Remove(s);
            if (!byDate.TryGetValue(nd, out var nb)) byDate[nd] = nb = new List<ScheduleSlotDTO>();
            nb.Add(s);
        }
        sw.Restart();
        long pred = allEmpty;
        foreach (var kv in cells) pred += (long)kv.Value - baselines[kv.Key.Item1];
        foreach (var u in affectedUnits)
        {
            view.Mode = ViewMode.Subset; view.SubsetKey = (fam.Name, u);
            view.GroupUnit = fam.GroupKeyOf == null ? null : (u, fam.GroupKeyOf);
            foreach (var d in affectedDates)
            {
                view.Filter = d;
                int cellNew = f(view);
                int oldCell = cells.TryGetValue((u, d), out var oc) ? oc : baselines[u];
                pred += (long)cellNew - oldCell;
            }
        }
        deltaMs += sw.Elapsed.TotalMilliseconds;
        if (pred != Full(f)) mismatches++;
        foreach (var (s, od, op) in old)
        {
            var byDate = idx[s.GroupSubject.Id];
            byDate[s.Date.Date].Remove(s);
            s.Date = od; s.PairNumber = op;
            if (!byDate.TryGetValue(od.Date, out var nb)) byDate[od.Date] = nb = new List<ScheduleSlotDTO>();
            nb.Add(s);
        }
    }
    sw.Restart(); for (int i = 0; i < 40; i++) Full(f); sw.Stop();
    double fullAvg = sw.Elapsed.TotalMilliseconds / 40;
    totDelta += deltaMs / trials; totFull += fullAvg;
    Console.WriteLine($"[{id}] fam={fam.Name}: delta={deltaMs / trials:F3}ms  full={fullAvg:F3}ms  speedup={fullAvg / (deltaMs / trials):F1}x  exact={trials - mismatches}/{trials}");
}
Console.WriteLine($"\nTOTAL per candidate: delta={totDelta:F2}ms vs full={totFull:F2}ms => overall speedup={totFull / totDelta:F1}x");

class Family
{
    public string Name;
    public Func<IStudentLessonGroup, long>? GroupKeyOf; // null => no group filtering
    public Dictionary<long, List<long>> Members;        // unit -> gs ids
    public Dictionary<long, long[]> GsUnits;            // gs -> unit ids

    public Family(string name, Func<IStudentLessonGroup, long>? keyOf, Dictionary<long, List<long>> members)
    {
        Name = name; GroupKeyOf = keyOf; Members = members;
        GsUnits = members.Values.SelectMany(x => x).Distinct()
            .ToDictionary(g => g, g => members.Where(kv => kv.Value.Contains(g)).Select(kv => kv.Key).ToArray());
    }
}

enum ViewMode { AllGs, Subset }

class SlicedSeasonView : IFacultySeason
{
    public FacultySeasonDTO Source;
    public DateTime Filter; // MinValue => no slots
    public ViewMode Mode;
    public (string fam, long unit) SubsetKey;
    public (long unit, Func<IStudentLessonGroup, long> key)? GroupUnit; // filters wrapper Groups
    private List<SlicedGS> _gs;
    private static readonly List<ScheduleSlotDTO> Empty = new();
    public static Dictionary<long, Dictionary<DateTime, List<ScheduleSlotDTO>>>? Idx;
    public static Dictionary<string, Dictionary<long, List<SlicedGS>>>? FamilySubsets;

    public SlicedSeasonView(FacultySeasonDTO src, List<SlicedGS> wrappers)
    {
        Source = src;
        _gs = wrappers;
    }

    public long Id => Source.Id;
    public string Name => Source.Name;
    public DateTime BeginSeason => Source.BeginSeason;
    public DateTime EndSeason => Source.EndSeason;
    public int MaxLessonsPerDay => Source.MaxLessonsPerDay;
    public IReadOnlyList<IGroupSubject> GroupSubjects
    {
        get
        {
            if (Mode == ViewMode.Subset && FamilySubsets!.TryGetValue(SubsetKey.fam, out var m) && m.TryGetValue(SubsetKey.unit, out var l))
            {
                foreach (var w in l) w.UnitFilter = GroupUnit;
                return l;
            }
            foreach (var w in _gs) w.UnitFilter = null;
            return _gs;
        }
    }

    internal List<ScheduleSlotDTO> Buckets(long gsId)
    {
        if (Filter == DateTime.MinValue) return Empty;
        return Idx!.TryGetValue(gsId, out var d) && d.TryGetValue(Filter, out var b) ? b : Empty;
    }
}

class SlicedGS : IGroupSubject
{
    private readonly GroupSubjectDTO _src;
    public SlicedGS(GroupSubjectDTO src) { _src = src; }
    public (long unit, Func<IStudentLessonGroup, long> key)? UnitFilter;
    public long Id => _src.Id;
    public ITeacher Teacher => _src.Teacher;
    public ISubject Subject => _src.Subject;
    public IFacultySeason Faculty => FacultyRef!;
    public IFacultySeason? FacultyRef;
    public IReadOnlyList<IStudentLessonGroup> Groups
    {
        get
        {
            if (UnitFilter == null) return _src.Groups;
            var (unit, key) = UnitFilter.Value;
            return _src.Groups.Where(g => key(g) == unit).ToList();
        }
    }
    public IReadOnlyList<IScheduleSlot> ScheduleSlots => _v!.Buckets(Id);
    public SlicedSeasonView? _v;
}
