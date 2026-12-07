using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using AcaTime.Algorithm.Genetic.Diagnostics;
using AcaTime.Algorithm.Genetic.Services.Calc;
using AcaTime.Algorithm.Genetic.Utils;
using AcaTime.ScheduleCommon.Models.Calc;
using AcaTime.ScheduleCommon.Models.Constraints;
using AcaTime.ScriptModels;
using Microsoft.Extensions.Logging;

namespace AcaTime.Algorithm.Genetic.Models.Genetic;

public partial class Individual
{
    /// <summary>
    /// Дані для розкладу
    /// </summary>
    public FacultySeasonDTO Root { get; set; }

    /// <summary>
    /// Оцінки для розкладу
    /// </summary>
    public UserFunctions UserFunctions { get; set; }

    public AlgorithmParams Parameters { get; internal set; }
    // private string algorithmName = $"alg-{Guid.NewGuid()}";
    internal ILogger logger;

    public Dictionary<IScheduleSlot, SlotTracker> Slots { get; internal set; }
    public List<ScheduleDeltaEvent> DeltaEvents { get; } = new();

    /// <summary>
    /// Тег лінії для островів: потомки успадковують тег батька; пул тримає
    /// найкращу особу КОЖНОЇ лінії (слоти липкі за лініями) — дивергенція
    /// виживає, і HGT має між чим обирати.
    /// </summary>
    internal int LineageTag;


    internal void AddDeltaEvent(ScheduleDeltaEvent delta)
    {
        DeltaEvents.Add(delta);
    }

    // додатковий кеш для прискорення деяких функцій, клонується в Clone
    internal Dictionary<long, List<SlotTracker>> teacherSlots;
    internal Dictionary<long, List<SlotTracker>> groupsSlots;
    internal List<SlotTracker> FirstTrackers;

    // приватний кеш
    // private Dictionary<int, List<SlotTracker>> slotsByStep = new Dictionary<int, List<SlotTracker>>(); // для зберігання слотів по крокам
    // FLAT-2a: індекси призначень — ліниві. Клон НЕ копіює їх (~20с
    // thread-time на раунд); при першому доступі властивість ребілдить
    // їх з живого стану трекерів за один O(N) прохід (~50µs).
    private Dictionary<long, Dictionary<DateTime, HashSet<SlotTracker>>> _assignedSlotsByTeacherDate = new Dictionary<long, Dictionary<DateTime, HashSet<SlotTracker>>>();
    private Dictionary<long, Dictionary<DateTime, HashSet<SlotTracker>>> _assignedSlotsByGroupDate = new Dictionary<long, Dictionary<DateTime, HashSet<SlotTracker>>>();
    internal bool _indexesLazy = false;
    // private HashSet<SlotTracker> unassignedFirstSlots;
    private Dictionary<long, List<SlotTracker>> firstSlotsByGroupSubjects;
    private Dictionary<DateTime, Dictionary<int, Dictionary<ClassroomDTO, ScheduleSlotDTO>>> _assignedClassrooms = new Dictionary<DateTime, Dictionary<int, Dictionary<ClassroomDTO, ScheduleSlotDTO>>>();

    /// <summary>
    /// Non-zero while a rollback is re-writing slots. The room index maps
    /// (date, pair, room) to a single slot, so a restore that walks a snapshot can transiently
    /// collide; a restore is not an assignment and must not throw.
    /// </summary>
    private int _roomIndexThrowSuppressed;
    internal static long RoomIndexCollisionsOnRestore;

    internal Dictionary<long, Dictionary<DateTime, HashSet<SlotTracker>>> assignedSlotsByTeacherDate
    {
        get { EnsureIndexesBuilt(); return _assignedSlotsByTeacherDate; }
        set { _assignedSlotsByTeacherDate = value; }
    }

    internal Dictionary<long, Dictionary<DateTime, HashSet<SlotTracker>>> assignedSlotsByGroupDate
    {
        get { EnsureIndexesBuilt(); return _assignedSlotsByGroupDate; }
        set { _assignedSlotsByGroupDate = value; }
    }

    private Dictionary<DateTime, Dictionary<int, Dictionary<ClassroomDTO, ScheduleSlotDTO>>> assignedClassrooms
    {
        get { EnsureIndexesBuilt(); return _assignedClassrooms; }
        set { _assignedClassrooms = value; }
    }

    /// <summary>
    /// Ребілд індексів teacher/group з живого стану (IsAssigned + позиція
    /// DTO). Свіжіший за копію батьківських словників (ті могли застаріти
    /// на moved-while-assigned) — суворо краще для валідації. assignedClassrooms
    /// НЕ ребілдиться: клони й раніше стартували з порожнім (поведінка
    /// незмінна).
    /// </summary>
    private void EnsureIndexesBuilt()
    {
        System.Threading.Interlocked.Increment(ref IdxRebuildCalls);
        if (!_indexesLazy) return;
        var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        _indexesLazy = false;
        System.Threading.Interlocked.Increment(ref Services.Calc.FlatBitsets.IndexRebuilds);
        foreach (var t in Slots.Values)
        {
            if (!t.IsAssigned) continue;
            var slot = t.ScheduleSlot;
            var date = slot.Date.Date;
            if (slot.GroupSubject.Teacher != null)
            {
                var teacherId = slot.GroupSubject.Teacher.Id;
                if (!_assignedSlotsByTeacherDate.TryGetValue(teacherId, out var teacherDates))
                    _assignedSlotsByTeacherDate[teacherId] = teacherDates = new Dictionary<DateTime, HashSet<SlotTracker>>();
                if (!teacherDates.TryGetValue(date, out var teacherSet))
                    teacherDates[date] = teacherSet = new HashSet<SlotTracker>();
                teacherSet.Add(t);
            }
            if (slot.GroupSubject.Groups != null)
            {
                foreach (var g in slot.GroupSubject.Groups)
                {
                    if (!_assignedSlotsByGroupDate.TryGetValue(g.Id, out var groupDates))
                        _assignedSlotsByGroupDate[g.Id] = groupDates = new Dictionary<DateTime, HashSet<SlotTracker>>();
                    if (!groupDates.TryGetValue(date, out var groupSet))
                        groupDates[date] = groupSet = new HashSet<SlotTracker>();
                    groupSet.Add(t);
                }
            }
        }
        TicksIdxRebuild += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
    }

    internal void EnsureConflictIndexes()
    {
        if (_indexesLazy)
        {
            EnsureIndexesBuilt();
            return;
        }
        if (_assignedSlotsByTeacherDate.Count == 0 &&
            _assignedSlotsByGroupDate.Count == 0 &&
            Slots != null &&
            Slots.Values.Any(t => t.IsAssigned))
        {
            _indexesLazy = true;
            EnsureIndexesBuilt();
        }
    }
    
    public AlgorithmResultDTO initialResult = null; // todo можливо переназвати на просто Result...

    public void Setup(FacultySeasonDTO root, ILogger logger, UserFunctions userFunctions, AlgorithmParams parameters)
    {
        Root = root;
        this.logger = logger;
        UserFunctions = userFunctions;
        Parameters = parameters;
        // The per-individual RNG is otherwise time-seeded (new Random()). In deterministic
        // mode every individual (initial + clones) must start from a fixed stream, or ops
        // that use _random (OP:11 evict-chain, mutations) make two runs of one seed diverge.
        if (parameters is { ItcDeterministicEnabled: true })
            _random = new Random(parameters.RandomSeed != 0 ? parameters.RandomSeed : 12345);
    }

    /// <summary>
    /// Hotspot-клітинки з вагами |значення - baseline|. Порожній список,
    /// якщо cheap-eval ще не ініціалізований. Використовується датасетом;
    /// сам hotspot-оператор далі кличе CheapEvaluationEngine.GetHotspots.
    /// </summary>
    internal List<(double Weight, List<ScheduleSlotDTO> Slots)> GetHotspotDetails(int maxCells)
        => _cheapEngine?.GetHotspotDetails(maxCells)
           ?? new List<(double Weight, List<ScheduleSlotDTO> Slots)>();

    internal List<(
        long RuleId,
        string RuleName,
        double Weight,
        int Value,
        int Baseline,
        long Unit,
        DateTime Date,
        List<ScheduleSlotDTO> Slots)> GetRuleHotspotDetails(int maxCells)
        => _cheapEngine?.GetRuleHotspotDetails(maxCells)
           ?? new List<(
               long RuleId,
               string RuleName,
               double Weight,
               int Value,
               int Baseline,
               long Unit,
               DateTime Date,
               List<ScheduleSlotDTO> Slots)>();

    internal bool HasCheapEngine => _cheapEngine != null;

    internal (double TeacherSigned, double TeacherNeg, double GroupSigned, double GroupNeg, double OtherSigned, double OtherNeg)
        GetSeriesDateCellSummary(long gsId, DateTime date)
        => _cheapEngine?.GetSeriesDateCellSummary(gsId, date) ?? (0d, 0d, 0d, 0d, 0d, 0d);

    private sealed class EmptyAssignedSlots : IAssignedSlots
    {
        public static readonly EmptyAssignedSlots Instance = new();
        private static readonly IReadOnlyList<IScheduleSlot> Empty = Array.Empty<IScheduleSlot>();
        public IReadOnlyList<IScheduleSlot> Slots => Empty;
        public IReadOnlyList<IScheduleSlot> GetSlotsByTeacher(long teacherId) => Empty;
        public IReadOnlyList<IScheduleSlot> GetSlotsByGroup(long groupId) => Empty;
        public IReadOnlyList<IScheduleSlot> GetSlotsByTeacherAndDate(long teacherId, DateTime date) => Empty;
        public IReadOnlyList<IScheduleSlot> GetSlotsByGroupAndDate(long groupId, DateTime date) => Empty;
    }

    private sealed class SlotValueHeatTable
    {
        public readonly Dictionary<(long GsId, DateTime Date, int Pair), double> DomainScore = new();
        public readonly Dictionary<long, double> BestDomainScore = new();
        public double ScaleFactor = 10.0;
    }

    private static readonly ConditionalWeakTable<FacultySeasonDTO, SlotValueHeatTable> s_slotValueHeatCache = new();

    private SlotValueHeatTable? GetOrBuildSlotValueHeatTable()
    {
        if (_cheapEngine != null ||
            Parameters?.MoveJevJepaSlotValueHeatEnabled != true ||
            Root == null ||
            UserFunctions?.SlotValueEstimations is not { Count: > 0 })
        {
            return null;
        }

        return s_slotValueHeatCache.GetValue(Root, _ => BuildSlotValueHeatTable());
    }

    private SlotValueHeatTable BuildSlotValueHeatTable()
    {
        var table = new SlotValueHeatTable();
        var ests = UserFunctions?.SlotValueEstimations;
        if (ests == null || ests.Count == 0 || FirstTrackers == null)
            return table;

        var active = new List<ScheduleSlotValueEstimation>(ests.Count);
        foreach (var e in ests)
        {
            if (e?.Func != null)
                active.Add(e);
        }
        if (active.Count == 0)
            return table;

        var seenGs = new HashSet<long>();
        var maxAbsRegret = 0.0;

        foreach (var ft in FirstTrackers)
        {
            var slot = ft.ScheduleSlot;
            var gs = slot?.GroupSubject;
            if (slot == null || gs == null || !seenGs.Add(gs.Id) || ft.AvailableDomains == null || ft.AvailableDomains.Count == 0)
                continue;

            var probe = new ScheduleSlotDTO
            {
                Id = slot.Id,
                LessonNumber = slot.LessonNumber,
                LessonSeriesId = slot.LessonSeriesId,
                LessonSeriesLength = slot.LessonSeriesLength,
                GroupSubject = gs,
                Classroom = slot.Classroom
            };

            var best = double.NegativeInfinity;
            foreach (var d in ft.AvailableDomains)
            {
                probe.Date = d.Date;
                probe.PairNumber = d.PairNumber;
                var score = 0.0;
                foreach (var est in active)
                    score += est.Estimate(probe, EmptyAssignedSlots.Instance);
                table.DomainScore[(gs.Id, d.Date.Date, d.PairNumber)] = score;
                if (score >= -50000.0 && score > best)
                    best = score;
            }

            if (double.IsFinite(best))
            {
                table.BestDomainScore[gs.Id] = best;
                foreach (var d in ft.AvailableDomains)
                {
                    if (table.DomainScore.TryGetValue((gs.Id, d.Date.Date, d.PairNumber), out var sc) && sc >= -50000.0)
                        maxAbsRegret = Math.Max(maxAbsRegret, best - sc);
                }
            }
        }

        table.ScaleFactor = maxAbsRegret > 1e-6 ? Math.Clamp(5000.0 / maxAbsRegret, 1.0, 500.0) : 10.0;
        return table;
    }

    internal (double TeacherSigned, double TeacherNeg, double GroupSigned, double GroupNeg, double OtherSigned, double OtherNeg)
        GetSeriesSlotHeatSummary(long gsId, DateTime date, int pair)
    {
        if (_cheapEngine != null)
            return _cheapEngine.GetSeriesDateCellSummary(gsId, date);

        var table = GetOrBuildSlotValueHeatTable();
        if (table == null ||
            !table.BestDomainScore.TryGetValue(gsId, out var best) ||
            !table.DomainScore.TryGetValue((gsId, date.Date, pair), out var sc))
        {
            return (0d, 0d, 0d, 0d, 0d, 0d);
        }

        var regret = sc < -50000.0 ? -5000.0 / table.ScaleFactor : Math.Min(0.0, sc - best);
        var signed = Math.Clamp(regret * table.ScaleFactor, -10000.0, 0.0);
        var neg = Math.Max(0.0, -signed);
        return (signed, neg, signed, neg, 0d, 0d);
    }

    private List<SlotTracker> GetSlotValueHotspotTrackers(HashSet<int>? excludedSeriesIds)
    {
        var table = GetOrBuildSlotValueHeatTable();
        if (table == null || table.BestDomainScore.Count == 0 || FirstTrackers == null)
            return new List<SlotTracker>();

        var scored = new List<(double Regret, SlotTracker Tracker)>();
        foreach (var ft in FirstTrackers)
        {
            if (!ft.IsAssigned || !ft.SeriesId.HasValue || ft.AvailableDomains.Count <= 1)
                continue;
            if (excludedSeriesIds != null && excludedSeriesIds.Contains(ft.SeriesId.Value))
                continue;
            var gsId = ft.ScheduleSlot.GroupSubject.Id;
            if (!table.BestDomainScore.TryGetValue(gsId, out var best))
                continue;
            if (!table.DomainScore.TryGetValue((gsId, ft.ScheduleSlot.Date.Date, ft.ScheduleSlot.PairNumber), out var sc))
                continue;
            var regret = sc < -50000.0 ? 1e9 : (best - sc);
            if (regret > 1e-6)
                scored.Add((regret, ft));
        }

        if (scored.Count == 0)
            return new List<SlotTracker>();

        scored.Sort((a, b) => b.Regret.CompareTo(a.Regret));
        var cap = Math.Min(24, scored.Count);
        var res = new List<SlotTracker>(cap);
        for (var i = 0; i < cap; i++)
            res.Add(scored[i].Tracker);
        return res;
    }
    
    
    private bool isInit;
    private Random _random = new();
    private int _diagCount;

    /// <summary>
    /// Пересіює RNG особини. Використовується counterfactual-форками, щоб
    /// один і той самий (state, op) давав відтворюваний результат.
    /// </summary>
    internal void ReseedRandom(int seed) => _random = new Random(seed);
    private void PreparePrivateGeneticCache()
    {
        firstSlotsByGroupSubjects = FirstTrackers
            .Where(x => x.IsAssigned && x.IsFirstTrackerInSeries) // Оскільки працюємо з вже розподіленими, беремо IsAssigned
            .GroupBy(s => s.ScheduleSlot.GroupSubject.Id)
            .ToDictionary(g => g.Key, g => g.OrderBy(s => s.SeriesId).ToList());

        isInit = true;
    }

    public int Estimate()
    {
        var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            // FLAT-паріті: кожен 256-й Estimate (глобальний лічильник — клони
            // живуть один op, тому статик) повністю перераховує бітсети зі
            // Slots і порівнює з інкрементальним станом (~40µs). Дрейф =
            // warning + вимкнення дзеркала (self-heal, поведінка не змінюється).
            if (flatBits is { Enabled: true } && System.Threading.Interlocked.Increment(ref FlatVerifyTick) >= 256)
            {
                System.Threading.Interlocked.Exchange(ref FlatVerifyTick, 0);
                if (flatBits.VerifyAgainst(Slots.Values, flatTables!, flatTables!.Teachers, flatTables.Groups,
                        msg => logger?.LogWarning("FLAT-DRIFT: {Msg}", msg)) > 0)
                {
                    logger?.LogWarning("FLAT-DRIFT: дзеркало розійшлося — вимкнено");
                    flatBits.Disable("drift");
                }
            }

            if (!string.IsNullOrEmpty(Parameters.ItcMetaFile))
            {
                if (_itcEvaluator == null && !_itcEvaluatorFailed)
                {
                    var itcEval = Services.CheapEval.ItcIncrementalEvaluator.TryCreate(
                        this, Parameters.ItcMetaFile, Parameters.ItcJointRoomEnabled, logger);
                    if (itcEval != null)
                        _itcEvaluator = itcEval;
                    else
                        _itcEvaluatorFailed = true;
                }

                if (_itcEvaluator != null)
                    return _itcEvaluator.Estimate();
            }

            if (Parameters.CheapEvaluation)
            {
                if (_cheapEngine == null && !_cheapEngineFailed)
                {
                    var engine = new Services.CheapEval.CheapEvaluationEngine(this, logger);
                    if (engine.EnsureReady())
                        _cheapEngine = engine;
                    else
                        _cheapEngineFailed = true;
                }

                if (_cheapEngine != null)
                    return _cheapEngine.Estimate();
            }

            int scheduleEstimation = 0;
            foreach (var s in UserFunctions.ScheduleEstimations)
            {
                var extScore = s.Estimate(Root);
                scheduleEstimation += extScore;
            }
            return scheduleEstimation;
        }
        finally
        {
            TicksEstimate += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        }
    }

    public int Kick(int seriesCount)
    {
        var before = Estimate();
        currentEstimation = before;

        for (var i = 0; i < Math.Max(1, seriesCount); i++)
        {
            if (SwapGroupSubjects() == null)
                SwapTeacherSubjects();
        }

        currentEstimation = Estimate();
        logger.LogInformation($"Kick: {before} -> {currentEstimation}");
        return currentEstimation;
    }

    public bool TryApplyHgt(IReadOnlyList<ScheduleGenome> donors, int attempts, out int acceptedScore)
    {
        var beforeScore = Estimate();
        var before = ScheduleGenome.FromSlots(
            Slots.Values.Where(x => x.IsAssigned).Select(x => x.ScheduleSlot), beforeScore);
        var trial = CloneHelper.clone(this);

        if (!trial.TryApplyHgtInPlace(donors, attempts, out var trialScore) || trialScore <= beforeScore)
        {
            acceptedScore = beforeScore;
            return false;
        }

        ApplyGenome(ScheduleGenome.FromSlots(
            trial.Slots.Values.Where(x => x.IsAssigned).Select(x => x.ScheduleSlot), trialScore));
        acceptedScore = Estimate();
        if (acceptedScore <= beforeScore)
        {
            ApplyGenome(before);
            acceptedScore = beforeScore;
            return false;
        }

        currentEstimation = acceptedScore;
        return true;
    }

    private bool TryApplyHgtInPlace(IReadOnlyList<ScheduleGenome> donors, int attempts, out int acceptedScore)
    {
        acceptedScore = Estimate();
        if (donors.Count == 0 || attempts <= 0)
            return false;

        var recipient = ScheduleGenome.FromSlots(
            Slots.Values.Where(x => x.IsAssigned).Select(x => x.ScheduleSlot), acceptedScore);
        var improved = false;
        var tried = 0;
        var accepted = 0;

        foreach (var donor in donors.OrderByDescending(x => x.Fitness ?? int.MinValue).Take(attempts))
        {
            foreach (var groupSubjectId in donor.Genes.Keys
                         .Select(x => x.GroupSubjectId)
                         .Distinct()
                         .Take(Math.Max(1, Parameters.HgtBlockCount)))
            {
                var candidate = recipient.Clone();
                candidate.TransferGroupSubjectFrom(donor, groupSubjectId).Commit();
                tried++;
                ApplyGenome(candidate);
                var score = Estimate();
                if (score > acceptedScore)
                {
                    improved = true;
                    accepted++;
                    acceptedScore = score;
                    recipient = ScheduleGenome.FromSlots(
                        Slots.Values.Where(x => x.IsAssigned).Select(x => x.ScheduleSlot), score);
                    logger.LogInformation($"HGT: прийнято {acceptedScore}");
                }
                else
                {
                    ApplyGenome(recipient);
                }
            }
        }

        logger.LogInformation($"HGT: завершено, спроб {tried}, прийнято {accepted}, фінальний score {acceptedScore}");
        return improved;
    }

    private void ApplyGenome(ScheduleGenome genome)
    {
        // FLAT-2a: скидаємо бекінги напряму (без ребілду, якщо ліниві)
        _indexesLazy = false;
        _assignedSlotsByTeacherDate.Clear();
        _assignedSlotsByGroupDate.Clear();
        _assignedClassrooms.Clear();
        // FLAT-дзеркало: повне скидання. FlatCode скидається БЕЗУМОВНО
        // (навіть коли дзеркало вимкнене — гігієна кодів дешева, а засталі
        // коди отруюють майбутні NoteAssigned).
        if (flatBits is { Enabled: true })
            flatBits.ResetAll();
        foreach (var t in Slots.Values)
            t.FlatCode = -1;
        foreach (var tracker in Slots.Values)
        {
            tracker.IsAssigned = false;
            tracker.ScheduleSlot.Classroom = null;
        }

        var trackers = Slots.Values.ToDictionary(x => SlotGeneKey.From(x.ScheduleSlot), x => x);
        foreach (var pair in genome.Genes)
        {
            if (!trackers.TryGetValue(pair.Key, out var tracker))
                continue;

            tracker.ScheduleSlot.Classroom = pair.Value.ClassroomId.HasValue
                ? Root.Classrooms.FirstOrDefault(x => x.Id == pair.Value.ClassroomId.Value)
                : null;
            SetSlotAssignedGenetic(tracker, new DomainValue
            {
                Date = pair.Value.Date,
                PairNumber = pair.Value.PairNumber
            });
        }
        _itcEvaluator?.SyncAllFromOwner();
    }

    #region Основні операції

    List<int?> swappedSeries = new List<int?>();
    
    private Dictionary<SlotTracker, int> usedTrackers = new();
    
    public KeyValuePair<int, DomainValue>? Mutations(
        int prevEstimation,
        int minSeriesLength,
        int maxSeriesLength,
        HashSet<int> usedSeries,
        bool randomizeDomains = false,
        int? forcedSeriesId = null,
        DomainValue? forcedDomain = null)
    {

        // todo Достатньо буде створити 1 раз, далі скопіюється з інших джерел
        if(!isInit)
            PreparePrivateGeneticCache();
            
            // Перші заняття в серії - наша популяція з якою ми граємось
            
            // беремо випадковий елемент популяції
            // todo вигадати як переробити щоб не брати кожен раз дисципліну випадково з нуля, а, наприклад, брати зі стеку, та заносити в окремий стек які дисципліни мали успішні та неуспішні мутації, бо цікаво погратись яка комбінація в середньому вигідніша
            
            var hasMinSeriesLimit = minSeriesLength != -1;
            var hasMaxSeriesLimit = maxSeriesLength != -1;
            List<SlotTracker>? list = null;
            if (hasMinSeriesLimit && hasMaxSeriesLimit)
            {
                list = FirstTrackers
                    .Select(e => e)
                    .Where(e => 
                        !usedSeries.Contains((int)e.SeriesId) &&
                            // !usedTrackers.ContainsKey(e) || usedTrackers[e] < 3) && 
                        !e.IsLowDaysDanger && 
                        e.ScheduleSlot.LessonSeriesLength <= maxSeriesLength && 
                        e.ScheduleSlot.LessonSeriesLength >= minSeriesLength)
                    .ToList();
            }
            else if (hasMinSeriesLimit)
            {
                list = FirstTrackers
                    .Select(e => e)
                    .Where(e => 
                        !usedSeries.Contains((int)e.SeriesId) &&
                        // (!usedTrackers.ContainsKey(e) || usedTrackers[e] < 3) && 
                        !e.IsLowDaysDanger && 
                        e.ScheduleSlot.LessonSeriesLength >= minSeriesLength)
                    .ToList();
            }
            else
            {
                list = FirstTrackers
                    .Select(e => e)
                    .Where(e =>
                        !usedSeries.Contains((int)e.SeriesId) &&
                        // (!usedTrackers.ContainsKey(e) || usedTrackers[e] < 3) &&
                        !e.IsLowDaysDanger &&
                        e.ScheduleSlot.LessonSeriesLength <= maxSeriesLength)
                    .ToList();
            }

            if (list.Count == 0)
            {
                usedTrackers.Clear();
                return null;
            }
            if (!forcedSeriesId.HasValue && list.Count > 8)
            {
                list = list.OrderBy(x => x.AvailableDomains.Count).ThenByDescending(x => x.ScheduleSlot.LessonSeriesLength).Take(8).ToList();
            }
            var firstRandomLesson = forcedSeriesId.HasValue
                ? list.FirstOrDefault(x => x.SeriesId == forcedSeriesId.Value)
                : list.ElementAt(_random.Next(0, list.Count));
            if (firstRandomLesson == null)
                return null;
            
            // if (!usedTrackers.TryAdd(firstRandomLesson, 1))
            // {
            //     usedTrackers[firstRandomLesson]++;
            // }

            // і змінюємо його на доступний домен, намагаємось змінити всі інші наступні заняття, перевіряючи констрейнти (is valid)
            var candidateDomain = firstRandomLesson.AvailableDomains;
            
            // збережемо інформацію про всі заняття в цій дисципліні щоб потім відновити назад якщо призначення не відбулось
            var cacheTrackers = firstRandomLesson.ScheduleSlot.GroupSubject.ScheduleSlots
                .Select(slot => Slots[slot])
                .Where(tracker => tracker.SeriesId == firstRandomLesson.SeriesId)
                .OrderBy(tracker => tracker.ScheduleSlot.LessonNumber)
                .ToList();

            var cacheDomains = new List<DomainValue>();
            foreach (var tracker in cacheTrackers)
            {
                var cachedDomainVal = new DomainValue();
                cachedDomainVal.PairNumber = tracker.ScheduleSlot.PairNumber;
                cachedDomainVal.Date = tracker.ScheduleSlot.Date;
                // var slot = tracker.ScheduleSlot.Clone(firstRandomLesson.ScheduleSlot.GroupSubject);
                cacheDomains.Add(cachedDomainVal);
            }
            
            var cacheSlot = firstRandomLesson.ScheduleSlot;

            var cacheDomain = new DomainValue();
            cacheDomain.PairNumber = cacheSlot.PairNumber;
            cacheDomain.Date = cacheSlot.Date;
            
            var aSlots = GetAssignedSlots();
            IEnumerable<DomainValue> domains = forcedDomain != null
                ? new[] { forcedDomain }
                : randomizeDomains
                ? candidateDomain.OrderBy(_ => _random.Next()).ToList()
                : candidateDomain;
            foreach (var domain in domains)
            {
                // перевірити чи можемо призначити цей домен
                var isVld = ValidateAssignment(firstRandomLesson, domain, aSlots);

                if (isVld)
                {
                    // візьмем трекери для інших занять дисципліни, щоб також перепризначити їх
                    // todo подивитись як у розкладі змінюються підгрупи після мутацій, чи всі разом перепризначаються чи окремо
                    var freeTRackers = firstRandomLesson.ScheduleSlot.GroupSubject.ScheduleSlots
                        .Select(slot => Slots[slot])
                        .Where(tracker => !tracker.IsFirstTrackerInSeries && tracker.SeriesId == firstRandomLesson.SeriesId)
                        .OrderBy(tracker => tracker.ScheduleSlot.LessonNumber)
                        .ToList();
                    freeTRackers.ForEach(SetSlotUnAssigned);

                    // перепризначити перший слот
                    SetSlotAssignedGenetic(firstRandomLesson, domain);
                    
                    // перепризначити всі інші
                    var syncCheck = ApplySynchronizedDomainPatternGenetic(firstRandomLesson, aSlots);
                    if (syncCheck)
                    {
                        bool fwdcheck = ForwardCheck(firstRandomLesson,firstRandomLesson.AssignStep);
                        // якщо мутація краща, зберігаємо результат
                        var res = Estimate();
                        if (fwdcheck && res > prevEstimation)
                        {
                            freeTRackers.ForEach(e => Slots[e.ScheduleSlot] = e);
                            
                            // todo перевірити, чи ми змінюємо лише одну підгрупу чи всі (наче всі, але варто ще раз подивитись)
                            
                            // залогуємо наші зміни щоб було легше шукати в excel таблиці різницю з дефолт алгоритмом
                            logger.LogInformation($"БУЛО: ВИКЛАДАЧ:{firstRandomLesson.ScheduleSlot.GroupSubject.Teacher.Name}|ДАТА:{cacheDomain.Date}|НОМЕР:{cacheDomain.PairNumber} СТАЛО:ДАТА:{firstRandomLesson.ScheduleSlot.Date}|НОМЕР:{firstRandomLesson.ScheduleSlot.PairNumber} ");
                            
                            currentEstimation = res;
                            if (firstRandomLesson.SeriesId != null)
                            {
                                seriesNewDomain = new KeyValuePair<int, DomainValue>((int)firstRandomLesson.SeriesId, domain);
                            }
                            return seriesNewDomain;
                        }
                    }
                }
            }
            // var trackerToRestore = firstRandomLesson.ScheduleSlot.GroupSubject.ScheduleSlots
            //     .Select(slot => Slots[slot])
            //     .Where(tracker => tracker.SeriesId == firstRandomLesson.SeriesId)
            //     .OrderBy(tracker => tracker.ScheduleSlot.LessonNumber)
            //     .ToList();
            //
            // for (int i = 0; i < trackerToRestore.Count; i++)
            // {
            //     SetSlotAssignedGenetic(trackerToRestore[i], cacheDomains[i]);
            // }
            if (firstRandomLesson.SeriesId != null)
            {
                return new KeyValuePair<int, DomainValue>((int)firstRandomLesson.SeriesId, null);
            }

            return null;
    }

    /// <summary>
    /// Evaluates every feasible domain of one chosen series, restoring the
    /// original placement between trials, and keeps the best result
    /// (best-improvement; sideways moves are allowed for plateau drift).
    /// Returns this individual with the winning domain already applied.
    /// After a non-null return the caller can undo the applied winner via
    /// <see cref="UndoSeriesPlacement"/> using the returned trackers/domains.
    /// </summary>
    public Individual? TryBestDomainMutation(
        int prevEstimation,
        int minSeriesLength,
        int maxSeriesLength,
        HashSet<int> usedSeries,
        out KeyValuePair<int, DomainValue>? selectedMutation,
        out List<SlotTracker>? appliedTrackers,
        out List<DomainValue>? appliedOriginalDomains,
        int maxDomainCandidates = 0,
        bool itcMode = false)
    {
        selectedMutation = null;
        appliedTrackers = null;
        appliedOriginalDomains = null;

        var firstTracker = SelectMutationSeries(minSeriesLength, maxSeriesLength, usedSeries, itcMode);
        if (firstTracker == null || firstTracker.SeriesId == null)
            return null;

        // збережемо інформацію про всі заняття серії щоб відновлювати її
        // між спробами доменів, тоді кожна спроба оцінюється з однієї й тієї
        // ж початкової позиції і argmax має сенс
        var seriesTrackers = firstTracker.ScheduleSlot.GroupSubject.ScheduleSlots
            .Select(slot => Slots[slot])
            .Where(t => t.SeriesId == firstTracker.SeriesId)
            .OrderBy(t => t.ScheduleSlot.LessonNumber)
            .ToList();
        var cacheDomains = seriesTrackers
            .Select(t => new DomainValue { Date = t.ScheduleSlot.Date, PairNumber = t.ScheduleSlot.PairNumber })
            .ToList();
        var freeTrackers = seriesTrackers.Where(t => !t.IsFirstTrackerInSeries).ToList();
        var aSlots = GetAssignedSlots();

        var currentDomain = new DomainValue
        {
            Date = firstTracker.ScheduleSlot.Date,
            PairNumber = firstTracker.ScheduleSlot.PairNumber
        };
        var domains = SelectCandidateDomains(firstTracker, currentDomain, maxDomainCandidates);
        var origEval = CaptureEvalStatesForTrackers(seriesTrackers);

        var bestDomains = new List<DomainValue>();
        var bestScore = int.MinValue;
        if (Parameters.MutationDiagnostics) logger?.LogWarning($"MUT-DIAG series={firstTracker.SeriesId} len={firstTracker.ScheduleSlot.LessonSeriesLength} domains={domains.Count()} prev={prevEstimation} cur={currentEstimation}");

        // пробні стани скану — транзієнтні; верифікація на них заборонена
        {
            using var scanGuard = BeginScanVerifyGuard();

            var moveDiag = ItcMoveDiag.Enabled;
            int diagCi = firstTracker.ItcClassIdx;
            int diagDomainCount = 0;
            foreach (var domain in domains)
            {
                if (moveDiag) { ItcMoveDiag.Tried(); diagDomainCount++; }
                if (!TryPlaceSeries(firstTracker, domain, freeTrackers, aSlots, out var res))
                {
                    if (moveDiag)
                    {
                        // H1 vs H2: was the target time fine and only the room
                        // blocked, or does the time itself break hard cliques?
                        int diagK = diagCi >= 0 && _itcEvaluator != null
                            ? _itcEvaluator.Model.FindCandidateForFirstDomain(
                                diagCi, domain.Date.Date, domain.PairNumber)
                            : -1;
                        if (diagK >= 0 && !_itcEvaluator!.HasFreeRoomExcluding(diagCi, diagK, -1))
                            ItcMoveDiag.RoomBlocked();
                        else
                            ItcMoveDiag.HardBlocked();
                    }
                    RestoreSeriesPlacement(seriesTrackers, cacheDomains);
                    if (origEval != null)
                        _itcEvaluator?.RestoreClassStatesExact(origEval);
                    continue;
                }

                var feasible = ForwardCheck(firstTracker, firstTracker.AssignStep);
                if (Parameters.MutationDiagnostics && _diagCount++ < 10) logger?.LogWarning($"MUT-DIAG trial {firstTracker.ScheduleSlot.Date:MM-dd}/{firstTracker.ScheduleSlot.PairNumber} res={res} feas={feasible}");
                if (moveDiag && _diagMoveSamples < 6)
                {
                    _diagMoveSamples++;
                    var ev = _itcEvaluator;
                    logger?.LogWarning(
                        $"MOVE-SAMPLE ci={diagCi} {firstTracker.ScheduleSlot.Date:MM-dd}/{firstTracker.ScheduleSlot.PairNumber}" +
                        $" -> {domain.Date:MM-dd}/{domain.PairNumber} res={res} prev={prevEstimation} feas={feasible}" +
                        (ev != null ? $" chosenK={ev.GetChosenTime(diagCi)} | {ev.BreakdownSummary()}" : ""));
                }
                if (feasible && res >= prevEstimation)
                {
                    if (res > bestScore)
                    {
                        bestScore = res;
                        bestDomains.Clear();
                    }
                    bestDomains.Add(domain);
                }
                else if (moveDiag)
                {
                    ItcMoveDiag.CostRejected();
                }

                RestoreSeriesPlacement(seriesTrackers, cacheDomains);
                if (origEval != null)
                    _itcEvaluator?.RestoreClassStatesExact(origEval);
            }

            if (moveDiag && diagDomainCount == 0)
                ItcMoveDiag.NoDomain();
        }

        if (bestDomains.Count == 0)
            return null;

        // випадковий вибір між доменами з однаковим score запобігає
        // детермінованим циклам при дрейфі по плато
        var chosenDomain = bestDomains[_random.Next(bestDomains.Count)];

        if (!TryPlaceSeries(firstTracker, chosenDomain, freeTrackers, aSlots, out var committedScore) ||
            committedScore < prevEstimation)
        {
            var (sb, spr) = _itcEvaluator != null ? _itcEvaluator.CaptureLastShift() : (-1, -1);
            RestoreSeriesPlacement(seriesTrackers, cacheDomains);
            if (origEval != null && _itcEvaluator != null)
            {
                _itcEvaluator.RestoreClassStatesExact(origEval);
                _itcEvaluator.TryRevertRoomShift(sb, spr);
            }
            else
            {
                _itcEvaluator?.FlushAfterUndo(revertLastShift: true);
            }
            return null;
        }

        currentEstimation = committedScore;
        selectedMutation = new KeyValuePair<int, DomainValue>(firstTracker.SeriesId.Value, chosenDomain);
        appliedTrackers = seriesTrackers;
        appliedOriginalDomains = cacheDomains;
        LastAppliedOrigEval = origEval;
        return this;
    }

    internal (int ClassIdx, int TimeK, int RoomR)[]? LastAppliedOrigEval { get; private set; }

    private int _diagMoveSamples;

    internal bool TryApplySeriesDomainInPlace(
        List<SlotTracker> seriesTrackers,
        List<DomainValue> originalDomains,
        DomainValue targetDomain,
        out int committedScore)
    {
        committedScore = int.MinValue;
        if (seriesTrackers.Count == 0)
            return false;
        var origEval = CaptureEvalStatesForTrackers(seriesTrackers);
        var first = seriesTrackers[0];
        var free = seriesTrackers.Where(t => !t.IsFirstTrackerInSeries).ToList();
        var aSlots = GetAssignedSlots();
        if (!TryPlaceSeries(first, targetDomain, free, aSlots, out committedScore) ||
            !Slots.Values.All(x => x.IsAssigned))
        {
            var (sb, spr) = _itcEvaluator != null ? _itcEvaluator.CaptureLastShift() : (-1, -1);
            RestoreSeriesPlacement(seriesTrackers, originalDomains);
            if (origEval != null && _itcEvaluator != null)
            {
                _itcEvaluator.RestoreClassStatesExact(origEval);
                _itcEvaluator.TryRevertRoomShift(sb, spr);
            }
            else
            {
                _itcEvaluator?.FlushAfterUndo(revertLastShift: true);
            }
            return false;
        }
        return true;
    }

    /// <summary>
    /// ITC-оператор освіти (eviction chain): вибирає клас, цільовий домен і,
    /// якщо домен заблокований, виселяє класи-блокувальники (спільні групи,
    /// та сама дата), ставить ціль, жадібно повертає виселених. Приймає лише
    /// стан з оцінкою >= поточної. Повертає клон або null (стан не змінено).
    /// Потребує спільних груп у DTO (кластери hard-обмежень).
    /// </summary>
    internal Individual? TryEvictChainMove(int maxEvict = 8, int? targetSeriesId = null, bool bypassJepa = false, bool mutateInPlace = false)
    {
        if (!isInit)
            PreparePrivateGeneticCache();

        if (Parameters?.EvictChainTopologyHeuristic == true || Parameters?.MoveJevJepaEnabled == true)
            return TryEvictChainMoveHeuristic(maxEvict, targetSeriesId, null, bypassJepa, mutateInPlace);

        var classTrackers = FirstTrackers.Where(t => t.IsAssigned && t.SeriesId.HasValue).ToList();
        if (classTrackers.Count == 0)
            return null;

        var pick = targetSeriesId.HasValue
            ? classTrackers.FirstOrDefault(t => t.SeriesId == targetSeriesId.Value)
            : classTrackers[_random.Next(classTrackers.Count)];
        if (pick == null)
            return null;
        var gsId = pick.ScheduleSlot.GroupSubject.Id;
        var seriesId = pick.SeriesId;

        var before = currentEstimation == int.MinValue ? Estimate() : currentEstimation;
        var work = CloneHelper.clone(this);
        work.currentEstimation = before;

        // ВАЖЛИВО: після клонування об'єкти Root інші — беремо клас і трекер
        // з клону (work), інакше work.Slots[оригінальний ScheduleSlotDTO] кидає.
        var first = work.Slots.Values.FirstOrDefault(t =>
            t.ScheduleSlot.GroupSubject.Id == gsId && t.SeriesId == seriesId && t.IsFirstTrackerInSeries);
        if (first == null)
            return null;
        var gs = first.ScheduleSlot.GroupSubject;
        if (first.AvailableDomains.Count <= 1)
            return null;

        List<SlotTracker> SeriesOf(SlotTracker t) => t.ScheduleSlot.GroupSubject.ScheduleSlots
            .Select(s => work.Slots[s])
            .Where(x => x.SeriesId == t.SeriesId)
            .OrderBy(x => x.ScheduleSlot.LessonNumber)
            .ToList();

        var firstSeries = SeriesOf(first);
        var seriesLen = Math.Max(1, firstSeries.Count);
        var stepDays = Math.Max(1, first.WeekShift) * 7;
        var teacherId = gs.Teacher?.Id ?? 0;
        var groupIds = new HashSet<long>(gs.Groups
            .Where(g => !(g.Id >= 2_000_000 && g.Id < 3_000_000))
            .Select(g => g.Id));
        var clusterGroupIds = new HashSet<long>(gs.Groups
            .Where(g => g.Id >= 3_000_000 || (g.Name != null && (g.Name.StartsWith("cluSA#", StringComparison.Ordinal) || g.Name.StartsWith("cluNO#", StringComparison.Ordinal))))
            .Select(g => g.Id));

        List<SlotTracker> FindBlockersForDomain(DomainValue dom)
        {
            var targetDates = new HashSet<DateTime>();
            for (var k = 0; k < seriesLen; k++)
                targetDates.Add(dom.Date.Date.AddDays(k * stepDays));

            var found = new List<SlotTracker>();
            var seenSeries = new HashSet<(long GsId, int? SeriesId)>();
            foreach (var t in work.Slots.Values)
            {
                if (!t.IsAssigned)
                    continue;
                var otherGs = t.ScheduleSlot.GroupSubject;
                if (otherGs.Id == gs.Id && t.SeriesId == first.SeriesId)
                    continue;
                var tDate = t.ScheduleSlot.Date.Date;
                if (!targetDates.Contains(tDate))
                    continue;

                var samePair = t.ScheduleSlot.PairNumber == dom.PairNumber;
                var teacherConflict = samePair && teacherId != 0 && (otherGs.Teacher?.Id ?? 0) == teacherId;
                var groupConflict = samePair && otherGs.Groups.Any(g => groupIds.Contains(g.Id));
                var clusterConflict = clusterGroupIds.Count > 0 && otherGs.Groups.Any(g => clusterGroupIds.Contains(g.Id));

                if (!teacherConflict && !groupConflict && !clusterConflict)
                    continue;

                if (seenSeries.Add((otherGs.Id, t.SeriesId)))
                {
                    var bt = otherGs.ScheduleSlots
                        .Select(s => work.Slots[s])
                        .FirstOrDefault(x => x.SeriesId == t.SeriesId && x.IsFirstTrackerInSeries)
                        ?? t;
                    found.Add(bt);
                    if (found.Count >= maxEvict)
                        break;
                }
            }
            return found;
        }

        var candidateDomains = first.AvailableDomains
            .Where(d => d.Date.Date != first.ScheduleSlot.Date.Date || d.PairNumber != first.ScheduleSlot.PairNumber)
            .OrderBy(_ => _random.Next())
            .ToList();
        if (candidateDomains.Count == 0)
            return null;

        // Prioritize 0-blocker and 1-blocker (2-hop augmenting path) domains
        var rankedDomains = candidateDomains
            .Select(d => (Domain: d, Blockers: FindBlockersForDomain(d)))
            .Where(x => x.Blockers.Count <= maxEvict)
            .OrderBy(x => x.Blockers.Count == 1 ? 0 : x.Blockers.Count == 0 ? 1 : x.Blockers.Count)
            .Take(3)
            .ToList();
        if (rankedDomains.Count == 0)
            return null;

        // знімок стану для відкату
        var snapshot = work.Slots.Values
            .Where(t => t.IsAssigned)
            .Select(t => (t, new DomainValue { Date = t.ScheduleSlot.Date, PairNumber = t.ScheduleSlot.PairNumber }))
            .ToList();

        void UnassignSeries(SlotTracker f)
        {
            foreach (var tr in SeriesOf(f))
            {
                if (tr.IsAssigned)
                    work.SetSlotUnAssigned(tr);
            }
        }

        bool TryPlace(SlotTracker f, DomainValue dom)
        {
            var series = SeriesOf(f);
            foreach (var t in series.Where(x => !x.IsFirstTrackerInSeries && x != f))
                work.SetSlotUnAssigned(t);
            if (!work.ValidateAssignment(f, dom, work.GetAssignedSlots()))
                return false;
            work.SetSlotAssignedGenetic(f, dom);
            return work.ApplySynchronizedDomainPatternGenetic(f, work.GetAssignedSlots());
        }

        void Restore()
        {
            // повний відкат: знімаємо все і відновлюємо знімок
            foreach (var t in work.Slots.Values)
                if (t.IsAssigned)
                    work.SetSlotUnAssigned(t);
            foreach (var (t, d) in snapshot)
                work.SetSlotAssignedGenetic(t, d);
        }

        foreach (var (target, blockers) in rankedDomains)
        {
            // 1) пряма спроба (без виселення)
            if (blockers.Count == 0 && TryPlace(first, target))
            {
                var est = work.Estimate();
                if (est >= before)
                {
                    work.currentEstimation = est;
                    return work;
                }
            }
            Restore();

            if (blockers.Count == 0)
                continue;

            // 2) виселення блокувальників
            foreach (var bt in blockers)
                UnassignSeries(bt);
            UnassignSeries(first);

            if (!TryPlace(first, target))
            {
                Restore();
                continue;
            }

            // 3) повернення виселених: backtracking з лімітом вузлів (W4)
            var order = blockers.OrderBy(bt => bt.AvailableDomains.Count).ThenBy(_ => _random.Next()).ToList();
            var nodeCap = Math.Max(10, Parameters.EvictChainNodeCap);
            var nodes = 0;
            bool Reinsert(int idx)
            {
                if (idx >= order.Count)
                    return true;
                if (++nodes > nodeCap)
                    return false;
                var bt = order[idx];
                foreach (var dom in bt.AvailableDomains.OrderBy(_ => _random.Next()).ToList())
                {
                    if (TryPlace(bt, dom))
                    {
                        if (Reinsert(idx + 1))
                            return true;
                    }
                    UnassignSeries(bt);
                }
                return false;
            }
            if (!Reinsert(0))
            {
                Restore();
                continue;
            }

            var after = work.Estimate();
            if (after >= before)
            {
                work.currentEstimation = after;
                return work;
            }
            Restore();
        }

        return null;
    }

    /// <summary>
    /// Room-aware ITC variant: try several independent eviction-chain targets
    /// and keep the best accepted state. This is deliberately opt-in; the
    /// original series/ITC operators remain unchanged.
    /// </summary>
    internal Individual? TryRoomAwareEvictChainMove(
        int maxEvict = 8,
        int attempts = 4,
        OnlineLatentAdapter? onlineAdapter = null,
        int baseEstimate = 0,
        int stagnation = 0,
        SurrogateMetaGate? metaGate = null,
        int bestStagnation = 0,
        OnlineSeriesMemory? seriesMemory = null,
        int acceptFloor = int.MinValue,
        ConflictMemory? cbs = null,
        LatentTabuMemory? latentTabu = null,
        bool mutateInPlace = false)
    {
        seriesMemory?.AdvanceStep();

        if (Parameters?.MoveJevJepaEnabled == true && Parameters.MoveJevJepaPortfolioEnabled)
        {
            if (metaGate != null && Parameters.MoveJevJepaAutoGate)
            {
                var tunnelStag = bestStagnation > 0 ? bestStagnation : stagnation;
                var allowStagProbe = Parameters.MoveJevJepaTunnelEnabled &&
                                     tunnelStag >= Parameters.MoveJevJepaTunnelMinStagnation;
                var useJepa = metaGate.SelectUseJepa(allowStagProbe);
                var before = currentEstimation == int.MinValue ? Estimate() : currentEstimation;
                var t0 = Stopwatch.GetTimestamp();
                var res = useJepa
                    ? TryEvictChainPortfolioJepa(maxEvict, onlineAdapter, baseEstimate, stagnation, bestStagnation, seriesMemory, acceptFloor, cbs, latentTabu, mutateInPlace)
                    : TryRoomAwareEvictChainSingleClone(maxEvict, attempts, bypassJepa: true, seriesMemory, acceptFloor, cbs, mutateInPlace);
                var elapsedMs = (Stopwatch.GetTimestamp() - t0) * (1000.0 / Stopwatch.Frequency);
                var gain = res != null ? Math.Max(0, res.currentEstimation - before) : 0;
                var scale = onlineAdapter?.CurrentDeltaScale ?? 0.0;
                if (scale <= 0.0)
                    scale = baseEstimate != 0 ? Math.Max(1.0, 0.05 * Math.Abs((double)baseEstimate)) : 100.0;
                metaGate.RecordOutcome(useJepa, gain, elapsedMs, scale);
                return res;
            }

            return TryEvictChainPortfolioJepa(maxEvict, onlineAdapter, baseEstimate, stagnation, bestStagnation, seriesMemory, acceptFloor, cbs, latentTabu, mutateInPlace);
        }

        if (Parameters?.EvictChainTopologyHeuristic == true || Parameters?.MoveJevJepaEnabled == true)
        {
            if (Parameters.EvictChainSingleClone)
                return TryRoomAwareEvictChainSingleClone(maxEvict, attempts, bypassJepa: false, seriesMemory, acceptFloor, cbs, mutateInPlace);

            if (!isInit)
                PreparePrivateGeneticCache();
            Individual? bestHeuristic = null;
            var bestHeuristicScore = int.MinValue;
            var excludedSeries = new HashSet<int>();
            for (var i = 0; i < Math.Max(1, attempts); i++)
            {
                var candidate = TryEvictChainMoveHeuristic(maxEvict, null, excludedSeries);
                if (candidate == null)
                    continue;
                var score = candidate.currentEstimation;
                if (score > bestHeuristicScore)
                {
                    bestHeuristic = candidate;
                    bestHeuristicScore = score;
                }
            }
            return bestHeuristic;
        }

        Individual? best = null;
        var bestScore = int.MinValue;
        for (var i = 0; i < Math.Max(1, attempts); i++)
        {
            var candidate = TryEvictChainMove(maxEvict);
            if (candidate == null)
                continue;
            var score = candidate.currentEstimation;
            if (score > bestScore)
            {
                best = candidate;
                bestScore = score;
            }
        }
        return best;
    }

    private List<(int Tier, DomainValue Domain, List<SlotTracker> Blockers)> SelectTopEvictDomainsForSeries(
        SlotTracker first,
        List<(int Tier, DomainValue Domain, List<SlotTracker> Blockers)> ranked,
        bool bypassJepa = false)
    {
        var topK = Math.Clamp(Parameters?.MoveJevJepaTopK ?? 3, 1, 8);
        if (bypassJepa || Parameters?.MoveJevJepaEnabled != true)
            return ranked.OrderBy(x => x.Tier).Take(3).ToList();

        if (ranked.Count <= topK)
        {
            MoveJevJepaModel.RecordSkipSmall();
            return ranked.OrderBy(x => x.Tier).ToList();
        }

        var model = MoveJevJepaModel.TryLoad(Parameters.MoveJevJepaModelFile);
        if (model == null)
            return ranked.OrderBy(x => x.Tier).Take(topK).ToList();

        var cap = Math.Clamp(Parameters.MoveJevJepaMaxCandidates, topK + 1, 32);
        var ordered = ranked.OrderBy(x => x.Tier).Take(cap).ToList();

        var tFeat0 = Stopwatch.GetTimestamp();
        var (preNodes, actions) = LocalMoveFeatures.ExtractForCandidates(this, first, ordered, trustTierForTwoHop: true);
        var featTicks = Stopwatch.GetTimestamp() - tFeat0;

        var scratch = t_moveJepaScratch ??= new MoveJevJepaScratch();
        Span<float> scores = stackalloc float[ordered.Count];
        var tInf0 = Stopwatch.GetTimestamp();
        model.ScoreCandidates(preNodes, actions, scratch, Parameters.MoveJevJepaUseDelta12, scores);
        var inferTicks = Stopwatch.GetTimestamp() - tInf0;

        var bestIdx = 0;
        var bestScore = scores[0];
        for (var k = 1; k < ordered.Count; k++)
        {
            if (scores[k] > bestScore)
            {
                bestScore = scores[k];
                bestIdx = k;
            }
        }
        MoveJevJepaModel.RecordInvocation(featTicks, inferTicks, scores, bestIdx);

        var take = Math.Min(topK, ordered.Count);
        var topDomains = new List<(int Tier, DomainValue Domain, List<SlotTracker> Blockers)>(take);
        Span<bool> used = stackalloc bool[ordered.Count];
        for (var p = 0; p < take; p++)
        {
            var pickIdx = -1;
            var pickScore = float.NegativeInfinity;
            for (var k = 0; k < ordered.Count; k++)
            {
                if (!used[k] && scores[k] > pickScore)
                {
                    pickScore = scores[k];
                    pickIdx = k;
                }
            }
            used[pickIdx] = true;
            topDomains.Add(ordered[pickIdx]);
        }
        return topDomains;
    }

    private Individual? CommitBestTouchedSnapshot(
        int before,
        List<SlotTracker>? bestTouched,
        List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>? bestOrig,
        List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>? bestApplied,
        bool mutateInPlace = false)
    {
        if (bestApplied == null || bestOrig == null || bestTouched == null)
            return null;

        var origEval = CaptureEvalStatesForTrackers(bestTouched);
        int shiftBlocker = -1, shiftPrevRoom = -1;
        bool committedInPlace = false;
        try
        {
            RestoreTouchedSnapshot(bestTouched, bestApplied);
            var finalEst = Estimate();
            if (_itcEvaluator != null)
                (shiftBlocker, shiftPrevRoom) = _itcEvaluator.CaptureLastShift();
            if (mutateInPlace && finalEst >= before && Slots.Values.All(x => x.IsAssigned))
            {
                currentEstimation = finalEst;
                committedInPlace = true;
                return this;
            }

            var result = CloneHelper.clone(this);
            result.currentEstimation = finalEst;
            return result;
        }
        finally
        {
            if (!committedInPlace)
            {
                if (origEval != null && _itcEvaluator != null)
                {
                    RestoreTouchedSnapshotAndEval(bestTouched, bestOrig, origEval);
                    _itcEvaluator.TryRevertRoomShift(shiftBlocker, shiftPrevRoom);
                }
                else
                {
                    RestoreTouchedSnapshot(bestTouched, bestOrig);
                    _itcEvaluator?.FlushAfterUndo(revertLastShift: true);
                }
                currentEstimation = before;
            }
        }
    }

    private static (long GsId, int SeriesId) SeriesMemKey(SlotTracker t) =>
        (t.ScheduleSlot.GroupSubject.Id, t.SeriesId ?? 0);

    private void NotifySeriesMemoryCommit(OnlineSeriesMemory? seriesMemory, List<SlotTracker>? touched)
    {
        if (seriesMemory == null || touched == null || touched.Count == 0)
            return;

        const int maxKeys = 64;
        var keys = new HashSet<(long GsId, int SeriesId)>();
        foreach (var t in touched)
        {
            keys.Add(SeriesMemKey(t));
            if (keys.Count >= maxKeys)
                break;
        }

        foreach (var t in touched)
        {
            if (keys.Count >= maxKeys)
                break;

            var gs = t.ScheduleSlot.GroupSubject;
            var tid = gs.Teacher?.Id ?? 0;
            if (tid != 0 && teacherSlots != null && teacherSlots.TryGetValue(tid, out var tList))
            {
                foreach (var n in tList)
                {
                    if (!n.IsAssigned)
                        continue;
                    keys.Add(SeriesMemKey(n));
                    if (keys.Count >= maxKeys)
                        break;
                }
            }

            if (keys.Count >= maxKeys)
                break;

            if (gs.Groups != null && groupsSlots != null)
            {
                foreach (var g in gs.Groups)
                {
                    if (ConflictTopologyAnalyzer.IsSyntheticOwnGroup(g))
                        continue;
                    if (!groupsSlots.TryGetValue(g.Id, out var gList))
                        continue;
                    foreach (var n in gList)
                    {
                        if (!n.IsAssigned)
                            continue;
                        keys.Add(SeriesMemKey(n));
                        if (keys.Count >= maxKeys)
                            break;
                    }
                    if (keys.Count >= maxKeys)
                        break;
                }
            }
        }

        if (keys.Count > 0)
            seriesMemory.NotifyCommittedMove(keys);
    }

    private Individual? TryRoomAwareEvictChainSingleClone(
        int maxEvict,
        int attempts,
        bool bypassJepa = false,
        OnlineSeriesMemory? seriesMemory = null,
        int acceptFloor = int.MinValue,
        ConflictMemory? cbs = null,
        bool mutateInPlace = false)
    {
        if (!isInit)
            PreparePrivateGeneticCache();

        var before = currentEstimation == int.MinValue ? Estimate() : currentEstimation;
        var allowBarrier = acceptFloor > int.MinValue && acceptFloor < before;
        var bestAfter = int.MinValue;
        List<SlotTracker>? bestTouched = null;
        List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>? bestOrig = null;
        List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>? bestApplied = null;
        var bestBarrierAfter = int.MinValue;
        List<SlotTracker>? bestBarrierTouched = null;
        List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>? bestBarrierOrig = null;
        List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>? bestBarrierApplied = null;
        var nodeCap = Math.Max(10, Parameters?.EvictChainNodeCap ?? 400);
        var excludedSeries = new HashSet<int>();
        const double cliffCap = 500_000.0;

        // Opt-in wall-clock cap (ITC TimeSwap arm only). ITC-DIAG measured 98 ms
        // (OP:11) and 172–195 ms (OP:12) per call with zero wins on lums, which
        // starved OP:14/OP:15 down to 7 calls per 20 s. The cap bounds a call
        // without changing which neighbourhood is searched.
        long budgetMs = 0;
        var budgetSw = default(Stopwatch);
        if (Parameters?.ItcDeterministicEnabled == true)
        {
            // Deterministic mode: the eviction chain must be bounded by a count, not by the
            // clock, or two runs of the same seed stop at different places.
            budgetMs = long.MaxValue;
        }
        else if (Parameters?.ItcTimeSwapEnabled == true && Parameters.ItcEvictBudgetMs > 0)
        {
            budgetMs = Parameters.ItcEvictBudgetMs;
            budgetSw = Stopwatch.StartNew();
        }

        // ScanVerifyGuard MUST be disposed before cloning the winning move.
        {
            using var scanGuard = BeginScanVerifyGuard();

            for (var i = 0; i < Math.Max(1, attempts); i++)
            {
                if (budgetSw != null && budgetSw.ElapsedMilliseconds >= budgetMs)
                    break;
                var (first, _) = SelectEvictChainHeuristicTargetWithSource(null, excludedSeries, seriesMemory);
                if (first == null || first.AvailableDomains.Count <= 1)
                    continue;
                if (first.SeriesId.HasValue)
                    excludedSeries.Add(first.SeriesId.Value);

                var ranked = ScreenAndRankEvictDomains(first, maxEvict, budgetSw: budgetSw, budgetMs: budgetMs);
                if (ranked.Count == 0)
                {
                    cbs?.RecordFailedAttempt(first.ScheduleSlot.GroupSubject.Id, 0.25);
                    seriesMemory?.RecordSeriesTrialOutcome(SeriesMemKey(first), false, false, false, 0.0);
                    continue;
                }

                var hadWin = false;
                var hadNzNonCliff = false;
                var hadFeas = false;
                var maxGain = 0;

                var topDomains = SelectTopEvictDomainsForSeries(first, ranked, bypassJepa);
                foreach (var (_, target, blockers) in topDomains)
                {
                    if (budgetSw != null && budgetSw.ElapsedMilliseconds >= budgetMs)
                        break;
                    var touched = CollectTouchedTrackers(first, blockers);
                    var trialOrig = CaptureTouchedSnapshot(touched);
                    var trialOrigEval = CaptureEvalStatesForTrackers(touched);
                    try
                    {
                        if (!TryExecuteEvictChainMoveInPlace(first, target, blockers, nodeCap))
                        {
                            RecordEvictFailureInCbs(cbs, first, blockers);
                            continue;
                        }

                        hadFeas = true;
                        var after = Estimate();
                        var delta = after - before;
                        if (delta > 0)
                        {
                            hadWin = true;
                            if (delta > maxGain)
                                maxGain = delta;
                            cbs?.RecordImprovement(first.ScheduleSlot.GroupSubject.Id);
                        }
                        else if (delta < 0 && (double)(-delta) <= cliffCap)
                        {
                            hadNzNonCliff = true;
                        }

                        if (after >= before && after > bestAfter)
                        {
                            bestAfter = after;
                            bestTouched = touched;
                            bestOrig = trialOrig;
                            bestApplied = CaptureTouchedSnapshot(touched);
                        }
                        else if (allowBarrier &&
                                 bestAfter == int.MinValue &&
                                 after >= acceptFloor &&
                                 after < before &&
                                 after > bestBarrierAfter &&
                                 HasClusterTrackerMoved(touched, trialOrig))
                        {
                            bestBarrierAfter = after;
                            bestBarrierTouched = touched;
                            bestBarrierOrig = trialOrig;
                            bestBarrierApplied = CaptureTouchedSnapshot(touched);
                        }
                    }
                    finally
                    {
                        RestoreTouchedSnapshotAndEval(touched, trialOrig, trialOrigEval);
                        currentEstimation = before;
                    }
                }

                if (seriesMemory != null)
                {
                    var gainNorm = maxGain > 0 ? Math.Asinh(maxGain / 100.0) : 0.0;
                    seriesMemory.RecordSeriesTrialOutcome(SeriesMemKey(first), hadWin, hadNzNonCliff, hadFeas, gainNorm);
                }
            }
        }

        if (bestAfter > before)
            NotifySeriesMemoryCommit(seriesMemory, bestTouched);
        else if (bestApplied == null && bestBarrierApplied != null)
        {
            bestTouched = bestBarrierTouched;
            bestOrig = bestBarrierOrig;
            bestApplied = bestBarrierApplied;
        }

        return CommitBestTouchedSnapshot(before, bestTouched, bestOrig, bestApplied, mutateInPlace);
    }

    private static void RecordEvictFailureInCbs(ConflictMemory? cbs, SlotTracker first, List<SlotTracker> blockers)
    {
        if (cbs == null)
            return;
        var targetGsId = first.ScheduleSlot.GroupSubject.Id;
        foreach (var b in blockers)
        {
            cbs.RecordBlock(
                b.ScheduleSlot.GroupSubject.Id,
                b.ScheduleSlot.Date.Date,
                b.ScheduleSlot.PairNumber,
                targetGsId);
        }
        if (blockers.Count == 0)
            cbs.RecordFailedAttempt(targetGsId);
    }

    private List<SlotTracker> SelectEvictChainPortfolioTargets(
        int count,
        OnlineSeriesMemory? seriesMemory = null,
        ConflictMemory? cbs = null)
    {
        var targets = new List<SlotTracker>(count);
        var seen = new HashSet<SlotTracker>();

        if (cbs != null && cbs.TrackedClasses > 0)
        {
            var cbsPool = new List<(double Heat, SlotTracker Ft)>();
            foreach (var t in FirstTrackers)
            {
                if (!t.IsAssigned || !t.SeriesId.HasValue || t.AvailableDomains.Count <= 1)
                    continue;
                if (seriesMemory != null && seriesMemory.IsCooledDown(SeriesMemKey(t)))
                    continue;
                var heat = cbs.GetClassHeat(t.ScheduleSlot.GroupSubject.Id);
                if (heat > 0.2)
                    cbsPool.Add((heat + _random.NextDouble() * 0.25, t));
            }
            if (cbsPool.Count > 0)
            {
                cbsPool.Sort((a, b) => b.Heat.CompareTo(a.Heat));
                var cbsQuota = Math.Min(cbsPool.Count, Math.Max(1, count / 4));
                for (var i = 0; i < cbsQuota; i++)
                {
                    if (seen.Add(cbsPool[i].Ft))
                        targets.Add(cbsPool[i].Ft);
                }
            }
        }

        if (_cheapEngine != null)
        {
            var hotspotPool = new List<SlotTracker>();
            foreach (var (_, slots) in GetHotspotDetails(16))
            {
                foreach (var slot in slots)
                {
                    if (!Slots.TryGetValue(slot, out var tr) || !tr.IsAssigned)
                        continue;
                    var ft = LocalConflictQueries.FirstTrackerOfSeries(this, tr);
                    if (!ft.IsAssigned || !ft.SeriesId.HasValue || ft.AvailableDomains.Count <= 1)
                        continue;
                    if (seriesMemory != null && seriesMemory.IsCooledDown(SeriesMemKey(ft)))
                        continue;
                    if (seen.Add(ft))
                        hotspotPool.Add(ft);
                }
            }
            Shuffle(_random, hotspotPool);
            var hotspotQuota = Math.Min(hotspotPool.Count, Math.Max(1, (count * 3) / 4));
            for (var i = 0; i < hotspotQuota; i++)
                targets.Add(hotspotPool[i]);
        }
        else if (Parameters?.MoveJevJepaSlotValueHeatEnabled == true)
        {
            var rawHotspots = GetSlotValueHotspotTrackers(null);
            var readyHotspots = new List<SlotTracker>(rawHotspots.Count);
            foreach (var hs in rawHotspots)
            {
                if (seriesMemory != null && seriesMemory.IsCooledDown(SeriesMemKey(hs)))
                    continue;
                readyHotspots.Add(hs);
            }
            if (readyHotspots.Count > 0)
            {
                Shuffle(_random, readyHotspots);
                var hotspotQuota = Math.Min(readyHotspots.Count, Math.Max(1, count / 2));
                for (var i = 0; i < hotspotQuota; i++)
                {
                    if (seen.Add(readyHotspots[i]))
                        targets.Add(readyHotspots[i]);
                }
            }
        }

        if (targets.Count < count)
        {
            var remainingNeed = count - targets.Count;
            if (seriesMemory == null)
            {
                var explorePool = new List<SlotTracker>();
                foreach (var t in FirstTrackers)
                {
                    if (!t.IsAssigned || !t.SeriesId.HasValue || t.AvailableDomains.Count <= 1)
                        continue;
                    if (seen.Add(t))
                        explorePool.Add(t);
                }
                var n = explorePool.Count;
                var take = Math.Min(remainingNeed, n);
                for (var i = 0; i < take; i++)
                {
                    var swapIdx = _random.Next(i, n);
                    (explorePool[i], explorePool[swapIdx]) = (explorePool[swapIdx], explorePool[i]);
                    targets.Add(explorePool[i]);
                }
            }
            else
            {
                var activePool = new List<SlotTracker>();
                var freshPool = new List<SlotTracker>();
                var otherReadyPool = new List<SlotTracker>();
                var fallbackPool = new List<SlotTracker>();

                foreach (var t in FirstTrackers)
                {
                    if (!t.IsAssigned || !t.SeriesId.HasValue || t.AvailableDomains.Count <= 1)
                        continue;
                    if (seen.Contains(t))
                        continue;

                    var key = SeriesMemKey(t);
                    if (seriesMemory.IsCooledDown(key))
                        fallbackPool.Add(t);
                    else if (seriesMemory.GetActivityScore(key) >= 0.5)
                        activePool.Add(t);
                    else if (seriesMemory.GetProbes(key) == 0)
                        freshPool.Add(t);
                    else
                        otherReadyPool.Add(t);
                }

                if (activePool.Count > 1) Shuffle(_random, activePool);
                if (freshPool.Count > 1) Shuffle(_random, freshPool);
                if (otherReadyPool.Count > 1) Shuffle(_random, otherReadyPool);
                if (fallbackPool.Count > 1) Shuffle(_random, fallbackPool);

                var activeCap = Math.Min(activePool.Count, Math.Max(1, remainingNeed / 2));
                var activeUsed = 0;
                for (; activeUsed < activeCap && targets.Count < count; activeUsed++)
                {
                    if (seen.Add(activePool[activeUsed]))
                        targets.Add(activePool[activeUsed]);
                }

                foreach (var t in freshPool)
                {
                    if (targets.Count >= count) break;
                    if (seen.Add(t)) targets.Add(t);
                }

                foreach (var t in otherReadyPool)
                {
                    if (targets.Count >= count) break;
                    if (seen.Add(t)) targets.Add(t);
                }

                for (var i = activeUsed; i < activePool.Count && targets.Count < count; i++)
                {
                    if (seen.Add(activePool[i])) targets.Add(activePool[i]);
                }

                foreach (var t in fallbackPool)
                {
                    if (targets.Count >= count) break;
                    if (seen.Add(t)) targets.Add(t);
                }
            }
        }

        return targets;
    }

    private struct PortfolioCandidateEntry
    {
        public SlotTracker First;
        public int SeriesIdx;
        public int LocalIdx;
        public DomainValue Domain;
        public List<SlotTracker> Blockers;
        public float Acq;
        public float PredD1Norm;
        public float PredD2Norm;
        public float PFeas;
        public float TunnelScore;
        public float EscapeNorm;
        public float TabuCos;
        public int PsiOffset;
    }

    private sealed class PortfolioTimingState
    {
        public long GenId = -1;
        public double EmaSurrUs;
        public double EmaTrialUs;
        public int TrialSamples;
    }

    [ThreadStatic]
    private static PortfolioTimingState? t_portfolioTimingState;

    private sealed class PortfolioJepaScratch
    {
        public readonly LocalQueryCache QueryCache = new();
        public readonly Dictionary<(DateTime Date, int Pair), List<SlotTracker>> PreScreenedBlockers = new(64);
        public readonly float[] ZS = new float[MoveJevJepaModel.DModel];
        public readonly float[] DZHatFlat = new float[32 * MoveJevJepaModel.DModel];
        public readonly float[] HeadsFlat = new float[32 * MoveJevJepaModel.MaxHeadsOut];
        public readonly float[] PsiBuf = new float[OnlineLatentAdapter.FeatureDim];
        public float[] PsiPool = new float[24 * 32 * OnlineLatentAdapter.FeatureDim];
        public float[] AcqBuf = new float[24 * 32];

        public void EnsureCapacity(int count)
        {
            if (AcqBuf.Length < count)
            {
                var cap = Math.Max(count, AcqBuf.Length * 2);
                AcqBuf = new float[cap];
                PsiPool = new float[cap * OnlineLatentAdapter.FeatureDim];
            }
        }
    }

    [ThreadStatic]
    private static PortfolioJepaScratch? t_portfolioJepaScratch;

    private Individual? TryEvictChainPortfolioJepa(
        int maxEvict,
        OnlineLatentAdapter? onlineAdapter,
        int baseEstimate,
        int stagnation,
        int bestStagnation = 0,
        OnlineSeriesMemory? seriesMemory = null,
        int acceptFloor = int.MinValue,
        ConflictMemory? cbs = null,
        LatentTabuMemory? latentTabu = null,
        bool mutateInPlace = false)
    {
        if (!isInit)
            PreparePrivateGeneticCache();

        var model = MoveJevJepaModel.TryLoad(Parameters?.MoveJevJepaModelFile);
        if (model == null)
            return TryRoomAwareEvictChainSingleClone(maxEvict, Parameters?.EvictChainAttempts ?? 4, bypassJepa: false, seriesMemory, acceptFloor, cbs, mutateInPlace);

        var before = currentEstimation == int.MinValue ? Estimate() : currentEstimation;
        var allowBarrier = acceptFloor > int.MinValue && acceptFloor < before;
        var numSeries = Math.Clamp(Parameters!.MoveJevJepaPortfolioSeries, 2, 24);
        var capPerSeries = Math.Clamp(Parameters.MoveJevJepaMaxCandidates, 2, 32);
        var globalTopK = Math.Clamp(Parameters.MoveJevJepaGlobalTopK, 1, 12);
        var lambdaCost = (float)Math.Clamp(Parameters.MoveJevJepaCostPenalty, 0.0, 5.0);
        var skipThreshold = (float)Parameters.MoveJevJepaSkipThreshold;
        var useDelta12 = Parameters.MoveJevJepaUseDelta12;
        var useTta = onlineAdapter != null && Parameters.MoveJevJepaOnlineAdapterEnabled;
        var ucbBeta = useTta
            ? (float)(Math.Clamp(Parameters.MoveJevJepaTtaUcbBeta, 0.0, 2.0) * Math.Min(1.0, Math.Max(0, stagnation) / 20.0))
            : 0f;

        var targets = SelectEvictChainPortfolioTargets(numSeries, seriesMemory, cbs);
        if (targets.Count == 0)
            return null;

        var scratch = t_moveJepaScratch ??= new MoveJevJepaScratch();
        var pScratch = t_portfolioJepaScratch ??= new PortfolioJepaScratch();
        pScratch.EnsureCapacity(targets.Count * capPerSeries);
        pScratch.QueryCache.Reset(this);

        var entries = new List<PortfolioCandidateEntry>(targets.Count * Math.Min(capPerSeries, 12));
        Span<float> zBasin = stackalloc float[MoveJevJepaModel.DModel];
        Span<float> zNext = stackalloc float[MoveJevJepaModel.DModel];
        zBasin.Clear();
        var basinCount = 0;
        long totalFeatTicks = 0;
        long totalInferTicks = 0;
        var bestGlobalIdx = -1;
        var bestGlobalAcq = float.NegativeInfinity;

        for (var targetIdx = 0; targetIdx < targets.Count; targetIdx++)
        {
            var first = targets[targetIdx];
            pScratch.PreScreenedBlockers.Clear();
            var ranked = ScreenAndRankEvictDomains(first, maxEvict, pScratch.QueryCache, pScratch.PreScreenedBlockers);
            if (ranked.Count == 0)
            {
                cbs?.RecordFailedAttempt(first.ScheduleSlot.GroupSubject.Id, 0.25);
                seriesMemory?.RecordSeriesTrialOutcome(SeriesMemKey(first), false, false, false, 0.0);
                continue;
            }

            var ordered = ranked.OrderBy(x => x.Tier).Take(capPerSeries).ToList();
            var kCount = ordered.Count;

            var tFeat0 = Stopwatch.GetTimestamp();
            var (preNodes, actions) = LocalMoveFeatures.ExtractForCandidates(
                this,
                first,
                ordered,
                trustTierForTwoHop: true,
                queryCache: pScratch.QueryCache,
                preScreenedBlockers: pScratch.PreScreenedBlockers);
            totalFeatTicks += Stopwatch.GetTimestamp() - tFeat0;

            var numHeads = model.NumHeads;
            var tInf0 = Stopwatch.GetTimestamp();
            model.ScoreCandidatesWithLatents(
                preNodes,
                actions,
                scratch,
                pScratch.ZS,
                pScratch.DZHatFlat.AsSpan(0, kCount * MoveJevJepaModel.DModel),
                pScratch.HeadsFlat.AsSpan(0, kCount * numHeads),
                out var sG);
            totalInferTicks += Stopwatch.GetTimestamp() - tInf0;

            for (var d = 0; d < MoveJevJepaModel.DModel; d++)
                zBasin[d] += pScratch.ZS[d];
            basinCount++;

            var rankHeadOffset = useDelta12 ? 1 : 0;
            var sumRank = 0f;
            var sumRank12 = 0f;
            for (var k = 0; k < kCount; k++)
            {
                sumRank += pScratch.HeadsFlat[k * numHeads + rankHeadOffset];
                sumRank12 += pScratch.HeadsFlat[k * numHeads + 1];
            }
            var meanRank = sumRank / kCount;
            var meanRank12 = sumRank12 / kCount;
            var stalePenalty = seriesMemory != null
                ? 0.25f * Math.Min(4, seriesMemory.GetFailStreak(SeriesMemKey(first)))
                : 0f;

            pScratch.EnsureCapacity(entries.Count + kCount);
            for (var k = 0; k < kCount; k++)
            {
                var headsK = pScratch.HeadsFlat.AsSpan(k * numHeads, numHeads);
                var dzK = pScratch.DZHatFlat.AsSpan(k * MoveJevJepaModel.DModel, MoveJevJepaModel.DModel);
                var escapeNorm = MoveJevJepaModel.ComputeL2Norm(dzK);
                var tabuCos = 0f;
                if (latentTabu != null)
                {
                    for (var d = 0; d < MoveJevJepaModel.DModel; d++)
                        zNext[d] = pScratch.ZS[d] + dzK[d];
                    tabuCos = latentTabu.MaxCosineSimilarity(zNext);
                }

                var costProxy = model.HasLearnedCostHead
                    ? MathF.Max(0f, headsK[6])
                    : MoveJevJepaModel.ComputeBlockerCostProxy(ordered[k].Tier, ordered[k].Blockers.Count);
                var vBase = model.ComputeCrossSeriesBaseScore(headsK, meanRank, sG, useDelta12);
                var tunnelScore = model.ComputeTunnelScore(headsK, meanRank12);

                float vTotal;
                int psiOffset;
                if (useTta)
                {
                    OnlineLatentAdapter.BuildFeatures(headsK, sG, costProxy, pScratch.ZS, dzK, pScratch.PsiBuf);
                    var (resid, std) = onlineAdapter!.ScoreResidualAndStd(pScratch.PsiBuf);
                    vTotal = vBase + resid + ucbBeta * std;
                    psiOffset = entries.Count * OnlineLatentAdapter.FeatureDim;
                    pScratch.PsiBuf.AsSpan().CopyTo(pScratch.PsiPool.AsSpan(psiOffset, OnlineLatentAdapter.FeatureDim));
                }
                else
                {
                    vTotal = vBase;
                    psiOffset = -1;
                }

                vTotal -= stalePenalty;
                var acq = MoveJevJepaModel.ComputeCostNormalizedAcquisition(vTotal, costProxy, lambdaCost);
                var pFeas = 1f / (1f + MathF.Exp(-Math.Clamp(headsK[4], -20f, 20f)));
                var idx = entries.Count;
                pScratch.AcqBuf[idx] = acq;
                if (acq > bestGlobalAcq)
                {
                    bestGlobalAcq = acq;
                    bestGlobalIdx = idx;
                }

                entries.Add(new PortfolioCandidateEntry
                {
                    First = first,
                    SeriesIdx = targetIdx,
                    LocalIdx = k,
                    Domain = ordered[k].Domain,
                    Blockers = ordered[k].Blockers,
                    Acq = acq,
                    PredD1Norm = headsK[2],
                    PredD2Norm = headsK[3],
                    PFeas = pFeas,
                    TunnelScore = tunnelScore,
                    EscapeNorm = escapeNorm,
                    TabuCos = tabuCos,
                    PsiOffset = psiOffset,
                });
            }
        }

        if (entries.Count == 0 || bestGlobalIdx < 0)
            return null;

        var skippedDeadEnd = bestGlobalAcq < skipThreshold;
        var bestIsNonTier01 = entries[bestGlobalIdx].LocalIdx != 0;
        MoveJevJepaModel.RecordPortfolioInvocation(
            totalFeatTicks,
            totalInferTicks,
            pScratch.AcqBuf.AsSpan(0, entries.Count),
            bestIsNonTier01,
            skippedDeadEnd);
        if (skippedDeadEnd)
            return null;

        var timing = t_portfolioTimingState ??= new PortfolioTimingState();
        var curGen = MoveJevJepaModel.TelemetryGeneration;
        if (timing.GenId != curGen)
        {
            timing.GenId = curGen;
            timing.EmaSurrUs = 0.0;
            timing.EmaTrialUs = 0.0;
            timing.TrialSamples = 0;
        }
        var surrUs = (totalFeatTicks + totalInferTicks) * (1_000_000.0 / Stopwatch.Frequency);
        timing.EmaSurrUs = timing.EmaSurrUs <= 0.0 ? surrUs : (0.9 * timing.EmaSurrUs + 0.1 * surrUs);

        var effectiveTopK = globalTopK;
        if (Parameters.MoveJevJepaAdaptiveTopK && timing.TrialSamples >= 5)
        {
            var maxTopK = Math.Max(globalTopK, Math.Clamp(Parameters.MoveJevJepaMaxGlobalTopK, 1, 16));
            effectiveTopK = Math.Clamp(
                (int)Math.Ceiling(2.5 * timing.EmaSurrUs / Math.Max(100.0, timing.EmaTrialUs)),
                globalTopK,
                maxTopK);
        }

        var take = Math.Min(effectiveTopK, entries.Count);
        var selectedIndices = new int[take];
        var used = new bool[entries.Count];
        var seriesPickCount = new int[targets.Count];
        var pickedCount = 0;

        for (var p = 0; p < take; p++)
        {
            var pickIdx = -1;
            var pickAcq = float.NegativeInfinity;
            for (var i = 0; i < entries.Count; i++)
            {
                if (!used[i] && seriesPickCount[entries[i].SeriesIdx] < 2 && entries[i].Acq > pickAcq)
                {
                    pickAcq = entries[i].Acq;
                    pickIdx = i;
                }
            }
            if (pickIdx < 0)
                break;
            used[pickIdx] = true;
            seriesPickCount[entries[pickIdx].SeriesIdx]++;
            selectedIndices[pickedCount++] = pickIdx;
        }
        while (pickedCount < take)
        {
            var pickIdx = -1;
            var pickAcq = float.NegativeInfinity;
            for (var i = 0; i < entries.Count; i++)
            {
                if (!used[i] && entries[i].Acq > pickAcq)
                {
                    pickAcq = entries[i].Acq;
                    pickIdx = i;
                }
            }
            if (pickIdx < 0)
                break;
            used[pickIdx] = true;
            selectedIndices[pickedCount++] = pickIdx;
        }

        var bestAfter = int.MinValue;
        List<SlotTracker>? bestTouched = null;
        List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>? bestOrig = null;
        List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>? bestApplied = null;
        var bestBarrierScore = float.NegativeInfinity;
        List<SlotTracker>? bestBarrierTouched = null;
        List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>? bestBarrierOrig = null;
        List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>? bestBarrierApplied = null;
        var nodeCap = Math.Max(10, Parameters.EvictChainNodeCap);
        var memDeltaScale = onlineAdapter?.CurrentDeltaScale ?? 0.0;
        var memCliffCap = memDeltaScale > 0.0 ? Math.Max(50_000.0, 1000.0 * memDeltaScale) : 500_000.0;
        var seriesOutcomes = seriesMemory != null
            ? new Dictionary<(long GsId, int SeriesId), (bool HadWin, bool HadNzNonCliff, bool HadFeas, int MaxGain)>(targets.Count)
            : null;

        // ScanVerifyGuard MUST be disposed before cloning the winning move.
        {
            using var scanGuard = BeginScanVerifyGuard();

            for (var sIdx = 0; sIdx < pickedCount; sIdx++)
            {
                var idx = selectedIndices[sIdx];
                var entry = entries[idx];
                var touched = CollectTouchedTrackers(entry.First, entry.Blockers);
                var trialOrig = CaptureTouchedSnapshot(touched);
                var trialOrigEval = CaptureEvalStatesForTrackers(touched);
                var tTrial0 = Stopwatch.GetTimestamp();
                var sKey = SeriesMemKey(entry.First);
                if (seriesOutcomes != null && !seriesOutcomes.ContainsKey(sKey))
                    seriesOutcomes[sKey] = default;

                try
                {
                    if (!TryExecuteEvictChainMoveInPlace(entry.First, entry.Domain, entry.Blockers, nodeCap))
                    {
                        RecordEvictFailureInCbs(cbs, entry.First, entry.Blockers);
                        if (useTta && entry.PsiOffset >= 0)
                        {
                            var psi = pScratch.PsiPool.AsSpan(entry.PsiOffset, OnlineLatentAdapter.FeatureDim);
                            onlineAdapter!.Update(psi,
                                onlineAdapter.ComputeAdaptiveResidualTarget(false, 0, entry.PredD1Norm, Parameters.MoveJevJepaStrictPosTta));
                        }
                        continue;
                    }

                    var after = Estimate();
                    var delta = after - before;
                    if (seriesOutcomes != null)
                    {
                        var st = seriesOutcomes[sKey];
                        st.HadFeas = true;
                        if (delta > 0)
                        {
                            st.HadWin = true;
                            if (delta > st.MaxGain)
                                st.MaxGain = delta;
                        }
                        else if (delta < 0 && (double)(-delta) <= memCliffCap)
                        {
                            st.HadNzNonCliff = true;
                        }
                        seriesOutcomes[sKey] = st;
                    }

                    if (delta > 0)
                        cbs?.RecordImprovement(entry.First.ScheduleSlot.GroupSubject.Id);

                    if (useTta && entry.PsiOffset >= 0)
                    {
                        var psi = pScratch.PsiPool.AsSpan(entry.PsiOffset, OnlineLatentAdapter.FeatureDim);
                        onlineAdapter!.Update(psi,
                            onlineAdapter.ComputeAdaptiveResidualTarget(true, delta, entry.PredD1Norm, Parameters.MoveJevJepaStrictPosTta));
                    }

                    if (after >= before && after > bestAfter)
                    {
                        bestAfter = after;
                        bestTouched = touched;
                        bestOrig = trialOrig;
                        bestApplied = CaptureTouchedSnapshot(touched);
                    }
                    else if (allowBarrier &&
                             bestAfter == int.MinValue &&
                             after >= acceptFloor &&
                             after < before &&
                             HasClusterTrackerMoved(touched, trialOrig))
                    {
                        var scaleB = memDeltaScale > 0.0 ? memDeltaScale : 100.0;
                        var lossNorm = (float)((after - before) / scaleB);
                        var wLat = (float)Math.Clamp(Parameters.LatentBarrierWeight, 0.0, 5.0);
                        var barrierScore = lossNorm + wLat * (entry.EscapeNorm + 0.75f * entry.PredD2Norm - 1.5f * entry.TabuCos);
                        if (barrierScore > bestBarrierScore)
                        {
                            bestBarrierScore = barrierScore;
                            bestBarrierTouched = touched;
                            bestBarrierOrig = trialOrig;
                            bestBarrierApplied = CaptureTouchedSnapshot(touched);
                        }
                    }
                }
                finally
                {
                    RestoreTouchedSnapshotAndEval(touched, trialOrig, trialOrigEval);
                    currentEstimation = before;
                    var trialUs = (Stopwatch.GetTimestamp() - tTrial0) * (1_000_000.0 / Stopwatch.Frequency);
                    timing.EmaTrialUs = timing.TrialSamples == 0 ? trialUs : (0.9 * timing.EmaTrialUs + 0.1 * trialUs);
                    timing.TrialSamples++;
                }
            }

            if (seriesOutcomes != null)
            {
                var scaleForGain = memDeltaScale > 0.0 ? memDeltaScale : 100.0;
                foreach (var kv in seriesOutcomes)
                {
                    var (hadWin, hadNzNonCliff, hadFeas, maxGain) = kv.Value;
                    var gainNorm = maxGain > 0 ? Math.Asinh(maxGain / scaleForGain) : 0.0;
                    seriesMemory!.RecordSeriesTrialOutcome(kv.Key, hadWin, hadNzNonCliff, hadFeas, gainNorm);
                }
            }

            // Module B: 2-step non-monotone latent tunneling when 1-step trials stall
            var tunnelStag = bestStagnation > 0 ? bestStagnation : stagnation;
            if (bestAfter <= before &&
                Parameters.MoveJevJepaTunnelEnabled &&
                tunnelStag >= Parameters.MoveJevJepaTunnelMinStagnation)
            {
                var minNetPred = (float)Parameters.MoveJevJepaTunnelMinNetPred;
                var minUnlockPred = minNetPred > 0f ? 0.10f : -5.0f;
                var minPFeas = minNetPred > 0f ? 0.55f : 0.4f;
                var triggerIdx = -1;
                var bestBandScore = float.NegativeInfinity;
                for (var i = 0; i < entries.Count; i++)
                {
                    var entry = entries[i];
                    if (entry.PredD1Norm >= -2.0f &&
                        entry.PredD1Norm < 0.05f &&
                        entry.PredD2Norm >= minUnlockPred &&
                        (entry.PredD1Norm + entry.PredD2Norm) >= minNetPred &&
                        entry.PFeas >= minPFeas &&
                        entry.TunnelScore > bestBandScore)
                    {
                        bestBandScore = entry.TunnelScore;
                        triggerIdx = i;
                    }
                }
                if (triggerIdx >= 0)
                {
                    var deltaScale = onlineAdapter?.CurrentDeltaScale ?? 0.0;
                    TryRunTwoStepTunnelInPlace(
                        model, entries[triggerIdx], before, nodeCap,
                        ref bestAfter, ref bestTouched, ref bestOrig, ref bestApplied, scratch, deltaScale);
                }
            }
        }

        if (bestAfter == int.MinValue)
        {
            if (latentTabu != null && basinCount > 0 && stagnation >= 15)
            {
                var invB = 1f / basinCount;
                for (var d = 0; d < MoveJevJepaModel.DModel; d++)
                    zBasin[d] *= invB;
                latentTabu.Push(zBasin);
            }
            if (bestApplied == null && bestBarrierApplied != null)
            {
                bestTouched = bestBarrierTouched;
                bestOrig = bestBarrierOrig;
                bestApplied = bestBarrierApplied;
            }
        }

        if (bestAfter > before)
            NotifySeriesMemoryCommit(seriesMemory, bestTouched);

        return CommitBestTouchedSnapshot(before, bestTouched, bestOrig, bestApplied, mutateInPlace);
    }

    private void TryRunTwoStepTunnelInPlace(
        MoveJevJepaModel model,
        PortfolioCandidateEntry a1,
        int before,
        int nodeCap,
        ref int bestAfter,
        ref List<SlotTracker>? bestTouched,
        ref List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>? bestOrig,
        ref List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>? bestApplied,
        MoveJevJepaScratch scratch,
        double deltaScale = 0.0)
    {
        // Capture local neighbors BEFORE applying a1 so same-day peers that become
        // separated by a1's move remain visible as follow-up targets.
        var preLocalNodes = LocalMoveFeatures.CollectLocalNodes(this, a1.First);
        var touched1 = CollectTouchedTrackers(a1.First, a1.Blockers);
        var orig1 = CaptureTouchedSnapshot(touched1);
        var orig1Eval = CaptureEvalStatesForTrackers(touched1);
        var orig1Map = new Dictionary<SlotTracker, (SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>(orig1.Count);
        foreach (var item in orig1)
            orig1Map[item.Tracker] = item;

        try
        {
            if (!TryExecuteEvictChainMoveInPlace(a1.First, a1.Domain, a1.Blockers, nodeCap))
            {
                MoveJevJepaModel.RecordTunnelAttempt(false);
                return;
            }

            var after1 = Estimate();
            currentEstimation = after1;
            if (after1 > before && after1 > bestAfter)
            {
                bestAfter = after1;
                bestTouched = touched1;
                bestOrig = orig1;
                bestApplied = CaptureTouchedSnapshot(touched1);
                MoveJevJepaModel.RecordTunnelAttempt(true);
                return;
            }
            if (after1 < before)
            {
                var maxDrop = deltaScale > 0.0
                    ? Math.Max(200.0, 3.0 * deltaScale)
                    : Math.Max(500.0, 0.05 * Math.Abs((double)before));
                if ((before - after1) > maxDrop)
                {
                    MoveJevJepaModel.RecordTunnelAttempt(false);
                    return;
                }
            }

            var followUpPool = new List<SlotTracker>(5);
            var seenFu = new HashSet<(long GsId, int? SeriesId)>
            {
                (a1.First.ScheduleSlot.GroupSubject.Id, a1.First.SeriesId)
            };

            void AddFollowUps(IEnumerable<SlotTracker> candidates, int maxTotal = 5)
            {
                foreach (var c in candidates)
                {
                    if (followUpPool.Count >= maxTotal)
                        break;
                    var ft = LocalConflictQueries.FirstTrackerOfSeries(this, c);
                    var key = (ft.ScheduleSlot.GroupSubject.Id, ft.SeriesId);
                    if (!ft.IsAssigned || ft.AvailableDomains.Count <= 1 || !seenFu.Add(key))
                        continue;
                    followUpPool.Add(ft);
                }
            }

            AddFollowUps(a1.Blockers);
            var a1DiscId = a1.First.ScheduleSlot.GroupSubject.Subject?.DisciplineId ?? 0;
            if (a1DiscId != 0 && followUpPool.Count < 5)
            {
                var targetDay = a1.First.ScheduleSlot.Date.DayOfWeek;
                var targetPair = a1.First.ScheduleSlot.PairNumber;
                var diffCohort = new List<SlotTracker>(3);
                var sameCohort = new List<SlotTracker>(3);
                foreach (var ft in FirstTrackers)
                {
                    if (!ft.IsAssigned || ft.AvailableDomains.Count <= 1)
                        continue;
                    if ((ft.ScheduleSlot.GroupSubject.Subject?.DisciplineId ?? 0) != a1DiscId)
                        continue;
                    var key = (ft.ScheduleSlot.GroupSubject.Id, ft.SeriesId);
                    if (seenFu.Contains(key))
                        continue;
                    bool diffSlot = ft.ScheduleSlot.Date.DayOfWeek != targetDay
                        || ft.ScheduleSlot.PairNumber != targetPair;
                    if (diffSlot)
                    {
                        diffCohort.Add(ft);
                        if (diffCohort.Count >= 3)
                            break;
                    }
                    else if (sameCohort.Count < 3)
                    {
                        sameCohort.Add(ft);
                    }
                }
                int cohortCap = Math.Min(5, followUpPool.Count + 3);
                AddFollowUps(diffCohort, cohortCap);
                AddFollowUps(sameCohort, cohortCap);
            }
            AddFollowUps(preLocalNodes);
            AddFollowUps(LocalMoveFeatures.CollectLocalNodes(this, a1.First));

            var step2Candidates = new List<(SlotTracker Fu, DomainValue Dom, List<SlotTracker> Blockers, float Score)>();
            Span<float> fuScores = stackalloc float[8];
            foreach (var fu in followUpPool)
            {
                var fuRanked = ScreenAndRankEvictDomains(fu, maxEvict: 2);
                if (fuRanked.Count == 0)
                    continue;
                var fuOrdered = fuRanked.OrderBy(x => x.Tier).Take(8).ToList();
                var (preNodes2, actions2) = LocalMoveFeatures.ExtractForCandidates(this, fu, fuOrdered, trustTierForTwoHop: true);
                var scSlice = fuScores[..fuOrdered.Count];
                model.ScoreCandidates(preNodes2, actions2, scratch, useDelta12: false, scSlice);
                for (var k = 0; k < fuOrdered.Count; k++)
                    step2Candidates.Add((fu, fuOrdered[k].Domain, fuOrdered[k].Blockers, scSlice[k]));
            }

            if (step2Candidates.Count == 0)
            {
                MoveJevJepaModel.RecordTunnelAttempt(false);
                return;
            }

            var maxFollowUps = Math.Clamp(Parameters?.MoveJevJepaTunnelMaxFollowUps ?? 3, 1, 8);
            var take2 = Math.Min(maxFollowUps, step2Candidates.Count);
            var used2 = new bool[step2Candidates.Count];
            var tunnelWon = false;

            for (var p = 0; p < take2; p++)
            {
                var pickIdx = -1;
                var pickScore = float.NegativeInfinity;
                for (var i = 0; i < step2Candidates.Count; i++)
                {
                    if (!used2[i] && step2Candidates[i].Score > pickScore)
                    {
                        pickScore = step2Candidates[i].Score;
                        pickIdx = i;
                    }
                }
                used2[pickIdx] = true;
                var (fu, dom2, blockers2, _) = step2Candidates[pickIdx];

                var touched2 = CollectTouchedTrackers(fu, blockers2);
                var orig2 = CaptureTouchedSnapshot(touched2);
                var orig2Eval = CaptureEvalStatesForTrackers(touched2);
                try
                {
                    if (!TryExecuteEvictChainMoveInPlace(fu, dom2, blockers2, nodeCap))
                        continue;

                    var after2 = Estimate();
                    if (after2 > before && after2 > bestAfter)
                    {
                        var orig2Map = new Dictionary<SlotTracker, (SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>(orig2.Count);
                        foreach (var item in orig2)
                            orig2Map[item.Tracker] = item;

                        var unionSet = new HashSet<SlotTracker>(touched1);
                        var unionTouched = new List<SlotTracker>(touched1.Count + touched2.Count);
                        unionTouched.AddRange(touched1);
                        foreach (var t in touched2)
                        {
                            if (unionSet.Add(t))
                                unionTouched.Add(t);
                        }

                        var unionOrig = new List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>(unionTouched.Count);
                        foreach (var t in unionTouched)
                        {
                            if (orig1Map.TryGetValue(t, out var s1))
                                unionOrig.Add(s1);
                            else if (orig2Map.TryGetValue(t, out var s2))
                                unionOrig.Add(s2);
                        }

                        bestAfter = after2;
                        bestTouched = unionTouched;
                        bestOrig = unionOrig;
                        bestApplied = CaptureTouchedSnapshot(unionTouched);
                        tunnelWon = true;
                    }
                }
                finally
                {
                    RestoreTouchedSnapshotAndEval(touched2, orig2, orig2Eval);
                    currentEstimation = after1;
                }
            }

            MoveJevJepaModel.RecordTunnelAttempt(tunnelWon);
        }
        finally
        {
            RestoreTouchedSnapshotAndEval(touched1, orig1, orig1Eval);
            currentEstimation = before;
        }
    }

    internal Individual? TryLatentGuidedChainPerturb(
        int maxMilliseconds,
        int lossBudget,
        int moves,
        LatentTabuMemory? tabuMemory,
        int baseEstimate,
        OnlineLatentAdapter? onlineAdapter = null)
    {
        var model = MoveJevJepaModel.TryLoad(Parameters?.MoveJevJepaModelFile);
        if (model == null)
            return null;

        var stopwatch = Stopwatch.StartNew();
        var work = CloneHelper.clone(this);
        var startScore = currentEstimation == int.MinValue ? Estimate() : currentEstimation;
        work.currentEstimation = startScore;
        if (!work.isInit)
            work.PreparePrivateGeneticCache();

        var refScore = baseEstimate != 0 ? Math.Abs(baseEstimate) : (startScore != 0 ? Math.Abs(startScore) : 20000);
        var adaptiveScale = onlineAdapter?.CurrentDeltaScale ?? 0.0;
        var scaleV = adaptiveScale > 0.0 ? adaptiveScale : Math.Max(1.0, 0.05 * refScore);
        var alpha = (float)Math.Clamp(Parameters!.MoveJevJepaLatentIlsEscapeWeight, 0.0, 10.0);
        var beta = (float)Math.Clamp(Parameters.MoveJevJepaLatentIlsUnlockWeight, 0.0, 10.0);
        var eta = (float)Math.Clamp(Parameters.MoveJevJepaLatentIlsTabuWeight, 0.0, 10.0);
        var numSeries = Math.Clamp(Parameters.MoveJevJepaLatentIlsCandidates, 2, 24);
        var capPerSeries = Math.Clamp(Parameters.MoveJevJepaMaxCandidates, 2, 16);
        var nodeCap = Math.Max(10, Parameters.EvictChainNodeCap);

        var scratch = t_moveJepaScratch ??= new MoveJevJepaScratch();
        var pScratch = t_portfolioJepaScratch ??= new PortfolioJepaScratch();
        Span<float> zBasin = stackalloc float[MoveJevJepaModel.DModel];
        Span<float> zNext = stackalloc float[MoveJevJepaModel.DModel];
        var kickEntries = new List<(SlotTracker First, DomainValue Domain, List<SlotTracker> Blockers, float KickScore, float EscapeNorm, float TabuCos)>(numSeries * capPerSeries);

        var appliedAny = false;
        var moveCount = Math.Max(1, moves);
        for (var step = 0; step < moveCount; step++)
        {
            if (stopwatch.ElapsedMilliseconds >= maxMilliseconds)
                break;

            var targets = work.SelectEvictChainPortfolioTargets(numSeries);
            if (targets.Count == 0)
                break;

            zBasin.Clear();
            var basinCount = 0;
            kickEntries.Clear();

            var remainingLoss = Math.Max(1, lossBudget - Math.Max(0, startScore - work.currentEstimation));
            var budgetNorm = (float)Math.Asinh(remainingLoss / scaleV);

            // First pass per target series pools z_s into zBasin so step 0 marks the stagnated basin tabu
            pScratch.QueryCache.Reset(work);
            var scoredTargets = new List<(SlotTracker First, List<(int Tier, DomainValue Domain, List<SlotTracker> Blockers)> Ordered, float[] ZS, float[] DZFlat, float[] HeadsFlat)>(targets.Count);
            foreach (var first in targets)
            {
                if (stopwatch.ElapsedMilliseconds >= maxMilliseconds)
                    break;
                pScratch.PreScreenedBlockers.Clear();
                var ranked = work.ScreenAndRankEvictDomains(first, Parameters.EvictChainMaxClasses, pScratch.QueryCache, pScratch.PreScreenedBlockers);
                if (ranked.Count == 0)
                    continue;

                var ordered = ranked.OrderBy(x => x.Tier).Take(capPerSeries).ToList();
                var kCount = ordered.Count;
                var (preNodes, actions) = LocalMoveFeatures.ExtractForCandidates(
                    work,
                    first,
                    ordered,
                    trustTierForTwoHop: true,
                    queryCache: pScratch.QueryCache,
                    preScreenedBlockers: pScratch.PreScreenedBlockers);

                var numHeads = model.NumHeads;
                model.ScoreCandidatesWithLatents(
                    preNodes,
                    actions,
                    scratch,
                    pScratch.ZS,
                    pScratch.DZHatFlat.AsSpan(0, kCount * MoveJevJepaModel.DModel),
                    pScratch.HeadsFlat.AsSpan(0, kCount * numHeads),
                    out _);

                for (var d = 0; d < MoveJevJepaModel.DModel; d++)
                    zBasin[d] += pScratch.ZS[d];
                basinCount++;

                var zSCopy = new float[MoveJevJepaModel.DModel];
                var dzCopy = new float[kCount * MoveJevJepaModel.DModel];
                var hCopy = new float[kCount * numHeads];
                pScratch.ZS.AsSpan().CopyTo(zSCopy);
                pScratch.DZHatFlat.AsSpan(0, kCount * MoveJevJepaModel.DModel).CopyTo(dzCopy);
                pScratch.HeadsFlat.AsSpan(0, kCount * numHeads).CopyTo(hCopy);
                scoredTargets.Add((first, ordered, zSCopy, dzCopy, hCopy));
            }

            if (scoredTargets.Count == 0)
                break;

            if (step == 0 && basinCount > 0)
            {
                var invB = 1f / basinCount;
                for (var d = 0; d < MoveJevJepaModel.DModel; d++)
                    zBasin[d] *= invB;
                tabuMemory?.Push(zBasin);
            }

            foreach (var (first, ordered, zS, dzFlat, headsFlat) in scoredTargets)
            {
                var kCount = ordered.Count;
                var numHeads = model.NumHeads;
                var sumRank12 = 0f;
                for (var k = 0; k < kCount; k++)
                    sumRank12 += headsFlat[k * numHeads + 1];
                var meanRank12 = sumRank12 / kCount;

                for (var k = 0; k < kCount; k++)
                {
                    var hK = headsFlat.AsSpan(k * numHeads, numHeads);
                    var dzK = dzFlat.AsSpan(k * MoveJevJepaModel.DModel, MoveJevJepaModel.DModel);
                    var escapeNorm = MoveJevJepaModel.ComputeL2Norm(dzK);
                    for (var d = 0; d < MoveJevJepaModel.DModel; d++)
                        zNext[d] = zS[d] + dzK[d];
                    var tabuCos = tabuMemory != null ? tabuMemory.MaxCosineSimilarity(zNext) : 0f;
                    var pFeas = 1f / (1f + MathF.Exp(-Math.Clamp(hK[4], -20f, 20f)));
                    var logPFeas = MathF.Log(Math.Clamp(pFeas, 1e-4f, 1f));
                    var kickScore = MoveJevJepaModel.ComputeLatentKickScore(
                        escapeNorm, hK[2], hK[3], hK[1] - meanRank12, logPFeas, budgetNorm, tabuCos, alpha, beta, eta);
                    kickEntries.Add((first, ordered[k].Domain, ordered[k].Blockers, kickScore, escapeNorm, tabuCos));
                }
            }

            if (kickEntries.Count == 0)
                break;

            var tryCount = Math.Min(4, kickEntries.Count);
            var used = new bool[kickEntries.Count];
            var stepApplied = false;
            float topEsc = 0f, topCos = 0f;

            for (var p = 0; p < tryCount; p++)
            {
                if (stopwatch.ElapsedMilliseconds >= maxMilliseconds)
                    break;
                var pickIdx = -1;
                var pickScore = float.NegativeInfinity;
                for (var i = 0; i < kickEntries.Count; i++)
                {
                    if (!used[i] && kickEntries[i].KickScore > pickScore)
                    {
                        pickScore = kickEntries[i].KickScore;
                        pickIdx = i;
                    }
                }
                used[pickIdx] = true;
                var ke = kickEntries[pickIdx];
                if (p == 0)
                {
                    topEsc = ke.EscapeNorm;
                    topCos = ke.TabuCos;
                }

                var touched = work.CollectTouchedTrackers(ke.First, ke.Blockers);
                var orig = CaptureTouchedSnapshot(touched);
                var origEval = work.CaptureEvalStatesForTrackers(touched);
                var prevEst = work.currentEstimation;
                try
                {
                    if (!work.TryExecuteEvictChainMoveInPlace(ke.First, ke.Domain, ke.Blockers, nodeCap))
                    {
                        work.RestoreTouchedSnapshotAndEval(touched, orig, origEval);
                        work.currentEstimation = prevEst;
                        continue;
                    }
                    var after = work.Estimate();
                    if (after >= startScore - lossBudget && work.Slots.Values.All(x => x.IsAssigned))
                    {
                        work.currentEstimation = after;
                        appliedAny = true;
                        stepApplied = true;
                        tabuMemory?.RecordKick(true, ke.EscapeNorm, ke.TabuCos);
                        break;
                    }
                    work.RestoreTouchedSnapshotAndEval(touched, orig, origEval);
                    work.currentEstimation = prevEst;
                }
                catch
                {
                    work.RestoreTouchedSnapshotAndEval(touched, orig, origEval);
                    work.currentEstimation = prevEst;
                    throw;
                }
            }

            if (!stepApplied)
            {
                tabuMemory?.RecordKick(false, topEsc, topCos);
                break;
            }
        }

        return appliedAny ? work : null;
    }

    internal Individual? TryEvictChainMoveHeuristic(
        int maxEvict = 8,
        int? targetSeriesId = null,
        HashSet<int>? excludedSeriesIds = null,
        bool bypassJepa = false,
        bool mutateInPlace = false)
    {
        var (first, _) = SelectEvictChainHeuristicTargetWithSource(targetSeriesId, excludedSeriesIds);
        if (first == null || first.AvailableDomains.Count <= 1)
            return null;

        if (excludedSeriesIds != null && first.SeriesId.HasValue)
            excludedSeriesIds.Add(first.SeriesId.Value);

        var ranked = ScreenAndRankEvictDomains(first, maxEvict);
        if (ranked.Count == 0)
            return null;

        var topDomains = SelectTopEvictDomainsForSeries(first, ranked, bypassJepa);
        var before = currentEstimation == int.MinValue ? Estimate() : currentEstimation;

        var bestAfter = int.MinValue;
        List<SlotTracker>? bestTouched = null;
        List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>? bestOrig = null;
        List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>? bestApplied = null;
        var nodeCap = Math.Max(10, Parameters?.EvictChainNodeCap ?? 400);

        // ScanVerifyGuard MUST be disposed before cloning the winning move.
        {
            using var scanGuard = BeginScanVerifyGuard();

            foreach (var (_, target, blockers) in topDomains)
            {
                var touched = CollectTouchedTrackers(first, blockers);
                var trialOrig = CaptureTouchedSnapshot(touched);
                var trialOrigEval = CaptureEvalStatesForTrackers(touched);
                try
                {
                    if (!TryExecuteEvictChainMoveInPlace(first, target, blockers, nodeCap))
                        continue;

                    var after = Estimate();
                    if (after >= before && after > bestAfter)
                    {
                        bestAfter = after;
                        bestTouched = touched;
                        bestOrig = trialOrig;
                        bestApplied = CaptureTouchedSnapshot(touched);
                    }
                }
                finally
                {
                    RestoreTouchedSnapshotAndEval(touched, trialOrig, trialOrigEval);
                    currentEstimation = before;
                }
            }
        }

        return CommitBestTouchedSnapshot(before, bestTouched, bestOrig, bestApplied, mutateInPlace);
    }

    internal MoveDecisionGroupRecord? ProbeMoveTransitionGroup(
        int maxEvict,
        int maxCandidates,
        bool computeDelta2,
        string runId,
        string instanceId,
        int seed,
        int iteration,
        long elapsedMs,
        long timeoutMs,
        int stagnation,
        int baseEst)
    {
        if (!isInit)
            PreparePrivateGeneticCache();

        var before = Estimate();
        currentEstimation = before;

        var (first, targetSource) = SelectEvictChainHeuristicTargetWithSource(null, null);
        if (first == null || first.AvailableDomains.Count <= 1)
            return null;

        var ranked = ScreenAndRankEvictDomains(first, maxEvict);
        if (ranked.Count == 0)
            return null;

        var ordered = ranked.OrderBy(x => x.Tier).ToList();
        var cap = Math.Clamp(maxCandidates, 1, 32);
        List<(int Tier, DomainValue Domain, List<SlotTracker> Blockers)> selected;
        if (ordered.Count <= cap || cap <= 2)
        {
            selected = ordered.Take(cap).ToList();
        }
        else
        {
            var topCount = cap - 2;
            selected = ordered.Take(topCount).ToList();
            var tail = ordered.Skip(topCount).ToList();
            Shuffle(_random, tail);
            selected.AddRange(tail.Take(2));
        }

        var nodes = LocalMoveFeatures.CollectLocalNodes(this, first);
        var preNodes = LocalMoveFeatures.ExtractSubgraph(this, first, nodes);
        var context = LocalMoveFeatures.ExtractContext(elapsedMs, timeoutMs, stagnation, before, baseEst);

        var outcomes = new List<MoveCandidateOutcomeRecord>(selected.Count);
        var nodeCap = Math.Max(10, Parameters?.EvictChainNodeCap ?? 400);
        Span<float> fuScores = stackalloc float[8];
        Span<bool> usedFu = stackalloc bool[8];

        {
            using var scanGuard = BeginScanVerifyGuard();

            foreach (var (tier, targetDom, blockers) in selected)
            {
                var action = LocalMoveFeatures.ExtractAction(this, first, targetDom, blockers);
                var touched = CollectTouchedTrackers(first, blockers);
                var trialOrig = CaptureTouchedSnapshot(touched);
                var trialOrigEval = CaptureEvalStatesForTrackers(touched);

                try
                {
                    var rbBefore = IdxRebuildCalls;
                    var tTrial0 = Stopwatch.GetTimestamp();
                    var okStep1 = TryExecuteEvictChainMoveInPlace(first, targetDom, blockers, nodeCap, out var rbNodes);
                    var trialUs = (float)((Stopwatch.GetTimestamp() - tTrial0) * 1_000_000.0 / Stopwatch.Frequency);
                    var rbDelta = Math.Max(0L, IdxRebuildCalls - rbBefore);

                    if (!okStep1)
                    {
                        outcomes.Add(new MoveCandidateOutcomeRecord
                        {
                            HeuristicTier = tier,
                            BlockerCount = blockers.Count,
                            Action = action,
                            Feasible = false,
                            Delta1 = 0,
                            Delta2 = 0,
                            RbNodes = rbNodes,
                            RbCalls = rbDelta,
                            TrialMicros = trialUs,
                            PostNodes = null,
                        });
                        continue;
                    }

                    var after = Estimate();
                    currentEstimation = after;
                    var delta1 = after - before;
                    var postNodes = LocalMoveFeatures.ExtractSubgraph(this, first, nodes);
                    var delta2 = 0;

                    if (computeDelta2)
                    {
                        var fuModel = Parameters?.MoveJevJepaEnabled == true
                            ? MoveJevJepaModel.TryLoad(Parameters.MoveJevJepaModelFile)
                            : null;
                        var fuScratch = fuModel != null ? (t_moveJepaScratch ??= new MoveJevJepaScratch()) : null;

                        var followupPool = new List<SlotTracker>(4);
                        var seenFu = new HashSet<(long GsId, int? SeriesId)>();
                        foreach (var b in blockers)
                        {
                            var key = (b.ScheduleSlot.GroupSubject.Id, b.SeriesId);
                            if (b.IsAssigned && seenFu.Add(key))
                            {
                                followupPool.Add(b);
                                if (followupPool.Count >= 4) break;
                            }
                        }
                        if (followupPool.Count < 4)
                        {
                            var uKey = (first.ScheduleSlot.GroupSubject.Id, first.SeriesId);
                            foreach (var node in nodes)
                            {
                                if (followupPool.Count >= 4) break;
                                var key = (node.ScheduleSlot.GroupSubject.Id, node.SeriesId);
                                if (key == uKey || !node.IsAssigned || !seenFu.Add(key))
                                    continue;
                                followupPool.Add(node);
                            }
                        }

                        foreach (var fu in followupPool)
                        {
                            var fuRanked = ScreenAndRankEvictDomains(fu, maxEvict: 1);
                            if (fuRanked.Count == 0)
                                continue;

                            List<(int Tier, DomainValue Domain, List<SlotTracker> Blockers)> fuTop;
                            if (fuModel != null && fuScratch != null && fuRanked.Count > 3)
                            {
                                var fuPool = fuRanked.OrderBy(x => x.Tier).Take(8).ToList();
                                var fuNodes = LocalMoveFeatures.CollectLocalNodes(this, fu);
                                var fuPre = LocalMoveFeatures.ExtractSubgraph(this, fu, fuNodes);
                                var fuAct = new float[fuPool.Count][];
                                for (var fk = 0; fk < fuPool.Count; fk++)
                                    fuAct[fk] = LocalMoveFeatures.ExtractAction(this, fu, fuPool[fk].Domain, fuPool[fk].Blockers);
                                var scSlice = fuScores[..fuPool.Count];
                                fuModel.ScoreCandidates(fuPre, fuAct, fuScratch, useDelta12: false, scSlice);
                                var takeFu = Math.Min(3, fuPool.Count);
                                fuTop = new List<(int Tier, DomainValue Domain, List<SlotTracker> Blockers)>(takeFu);
                                usedFu[..fuPool.Count].Clear();
                                for (var p = 0; p < takeFu; p++)
                                {
                                    var pickFk = -1;
                                    var pickScore = float.NegativeInfinity;
                                    for (var fk = 0; fk < fuPool.Count; fk++)
                                    {
                                        if (!usedFu[fk] && scSlice[fk] > pickScore)
                                        {
                                            pickScore = scSlice[fk];
                                            pickFk = fk;
                                        }
                                    }
                                    usedFu[pickFk] = true;
                                    fuTop.Add(fuPool[pickFk]);
                                }
                            }
                            else
                            {
                                fuTop = fuRanked.OrderBy(x => x.Tier).Take(3).ToList();
                            }

                            foreach (var (_, fuDom, fuBlockers) in fuTop)
                            {
                                var fuTouched = CollectTouchedTrackers(fu, fuBlockers);
                                var fuOrig = CaptureTouchedSnapshot(fuTouched);
                                var fuOrigEval = CaptureEvalStatesForTrackers(fuTouched);
                                try
                                {
                                    if (TryExecuteEvictChainMoveInPlace(fu, fuDom, fuBlockers, nodeCap))
                                    {
                                        var fuAfter = Estimate();
                                        delta2 = Math.Max(delta2, fuAfter - after);
                                    }
                                }
                                finally
                                {
                                    RestoreTouchedSnapshotAndEval(fuTouched, fuOrig, fuOrigEval);
                                    currentEstimation = after;
                                }
                            }
                        }
                    }

                    outcomes.Add(new MoveCandidateOutcomeRecord
                    {
                        HeuristicTier = tier,
                        BlockerCount = blockers.Count,
                        Action = action,
                        Feasible = true,
                        Delta1 = delta1,
                        Delta2 = delta2,
                        RbNodes = rbNodes,
                        RbCalls = rbDelta,
                        TrialMicros = trialUs,
                        PostNodes = postNodes,
                    });
                }
                finally
                {
                    RestoreTouchedSnapshotAndEval(touched, trialOrig, trialOrigEval);
                    currentEstimation = before;
                }
            }
        }

        return new MoveDecisionGroupRecord
        {
            SchemaVersion = LocalMoveFeatures.SchemaVersion,
            RunId = runId,
            InstanceId = instanceId,
            Seed = seed,
            Iteration = iteration,
            ElapsedMs = elapsedMs,
            BaseScore = baseEst,
            CurrentScore = before,
            Stagnation = stagnation,
            TargetSource = targetSource,
            TargetSeriesKey = SnapshotWriter.SeriesKey(first.ScheduleSlot),
            Context = context,
            PreNodes = preNodes,
            Candidates = outcomes,
        };
    }

    private List<(int Tier, DomainValue Domain, List<SlotTracker> Blockers)> ScreenAndRankEvictDomains(
        SlotTracker first,
        int maxEvict,
        LocalQueryCache? queryCache = null,
        Dictionary<(DateTime Date, int Pair), List<SlotTracker>>? preScreenedOut = null,
        Stopwatch? budgetSw = null,
        long budgetMs = 0)
    {
        var curDate = first.ScheduleSlot.Date.Date;
        var curPair = first.ScheduleSlot.PairNumber;
        var candidateDomains = new List<DomainValue>(first.AvailableDomains.Count);
        foreach (var d in first.AvailableDomains)
        {
            if (!first.IsAssigned || d.Date.Date != curDate || d.PairNumber != curPair)
                candidateDomains.Add(d);
        }
        if (candidateDomains.Count == 0)
            return new List<(int, DomainValue, List<SlotTracker>)>();

        Shuffle(_random, candidateDomains);

        var ranked = new List<(int Tier, DomainValue Domain, List<SlotTracker> Blockers)>(candidateDomains.Count);
        int screened = 0;
        foreach (var d in candidateDomains)
        {
            // Opt-in wall-clock cap (ITC TimeSwap arm only). This loop is the dominant
            // cost of OP:11/OP:12: it runs FindBlockersForDomain over every available
            // domain, and on lums that is 100+ ms per call with zero wins. The
            // candidate list was shuffled, so stopping early samples it uniformly.
            if (budgetSw != null && budgetMs > 0 && (++screened & 15) == 0 &&
                budgetSw.ElapsedMilliseconds >= budgetMs)
                break;

            var blockers = new List<SlotTracker>();
            LocalConflictQueries.FindBlockersForDomain(this, first, d, maxEvict, blockers, cache: queryCache);
            if (blockers.Count > maxEvict)
                continue;

            if (blockers.Count <= 8 && preScreenedOut != null)
                preScreenedOut[(d.Date.Date, d.PairNumber)] = blockers;

            int tier;
            if (blockers.Count == 1)
                tier = LocalConflictQueries.HasTwoHopEscape(this, first, d, blockers[0], cache: queryCache) ? 0 : 2;
            else if (blockers.Count == 0)
                tier = 1;
            else
                tier = 3 + blockers.Count;

            ranked.Add((tier, d, blockers));
        }

        return ranked;
    }

    private List<SlotTracker> SeriesOf(SlotTracker f)
    {
        var gsSlots = f.ScheduleSlot.GroupSubject.ScheduleSlots;
        var list = new List<SlotTracker>();
        if (gsSlots != null)
        {
            foreach (var s in gsSlots)
            {
                if (Slots.TryGetValue(s, out var tr) && tr.SeriesId == f.SeriesId)
                    list.Add(tr);
            }
            list.Sort((a, b) => a.ScheduleSlot.LessonNumber.CompareTo(b.ScheduleSlot.LessonNumber));
        }
        if (list.Count == 0)
            list.Add(f);
        return list;
    }

    private List<SlotTracker> CollectTouchedTrackers(SlotTracker first, IReadOnlyList<SlotTracker> blockers)
    {
        var firstSeries = SeriesOf(first);
        var touchedSet = new HashSet<SlotTracker>(firstSeries);
        var touched = new List<SlotTracker>(firstSeries);
        foreach (var b in blockers)
        {
            foreach (var bt in SeriesOf(b))
            {
                if (touchedSet.Add(bt))
                    touched.Add(bt);
            }
        }
        return touched;
    }

    private void UnassignSeries(SlotTracker f)
    {
        foreach (var tr in SeriesOf(f))
        {
            if (tr.IsAssigned)
                SetSlotUnAssigned(tr);
        }
    }

    private bool TryPlaceSeriesForEvictChain(SlotTracker f, DomainValue dom)
    {
        try
        {
            var series = SeriesOf(f);
            for (var i = 0; i < series.Count; i++)
            {
                var t = series[i];
                if (!t.IsFirstTrackerInSeries && !ReferenceEquals(t, f) && t.IsAssigned)
                    SetSlotUnAssigned(t);
            }
            if (!ValidateAssignment(f, dom, GetAssignedSlots()))
                return false;
            SetSlotAssignedGenetic(f, dom);
            return ApplySynchronizedDomainPatternGenetic(f, GetAssignedSlots());
        }
        catch
        {
            // room-конфлікт у DTO-індексі — відхиляємо хід
            return false;
        }
    }

    private static List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)> CaptureTouchedSnapshot(
        List<SlotTracker> trackers)
    {
        var snap = new List<(SlotTracker, DomainValue, ClassroomDTO?)>(trackers.Count);
        foreach (var t in trackers)
        {
            if (t.IsAssigned)
            {
                snap.Add((
                    t,
                    new DomainValue { Date = t.ScheduleSlot.Date, PairNumber = t.ScheduleSlot.PairNumber },
                    t.ScheduleSlot.Classroom));
            }
        }
        return snap;
    }

    private void RestoreTouchedSnapshot(
        List<SlotTracker> trackers,
        List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)> snap)
    {
        foreach (var t in trackers)
        {
            if (t.IsAssigned)
                SetSlotUnAssigned(t);
        }
        _roomIndexThrowSuppressed++;
        try
        {
            foreach (var (t, d, c) in snap)
            {
                t.ScheduleSlot.Classroom = c;
                SetSlotAssignedGenetic(t, d);
            }
        }
        finally
        {
            _roomIndexThrowSuppressed--;
        }
    }

    internal (int ClassIdx, int TimeK, int RoomR)[]? CaptureEvalStatesForTrackers(List<SlotTracker> trackers)
    {
        if (_itcEvaluator == null || trackers.Count == 0)
            return null;
        var cls = new List<int>(trackers.Count);
        for (int i = 0; i < trackers.Count; i++)
        {
            int ci = trackers[i].ItcClassIdx;
            if (ci >= 0) cls.Add(ci);
        }
        return cls.Count > 0 ? _itcEvaluator.CaptureClassStates(cls) : null;
    }

    private void RestoreTouchedSnapshotAndEval(
        List<SlotTracker> trackers,
        List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)> snap,
        (int ClassIdx, int TimeK, int RoomR)[]? savedEvalStates)
    {
        RestoreTouchedSnapshot(trackers, snap);
        if (savedEvalStates != null && _itcEvaluator != null)
            _itcEvaluator.RestoreClassStatesExact(savedEvalStates);
        // Відкат пише DTO і стан evaluator-а, але assignedClassrooms — single-winner map
        // (date, pair) → room: під час відновлення останній запис перемагає, і клас, чию кімнату
        // на тій самій парі забрав інший відновлений слот, лишається БЕЗ запису. Саме це давало
        // ITC-CONSISTENCY failures=5..23 з first=OP:18 навіть після точкового ремонту в
        // TryRoomPolish (той ремонтує лише свої touched-класи, а відкат зачіпає ширший набір).
        if (_itcEvaluator != null && trackers.Count > 0)
            RepairRoomIndexEntries(trackers);
    }

    private bool TryExecuteEvictChainMoveInPlace(
        SlotTracker first,
        DomainValue target,
        IReadOnlyList<SlotTracker> blockers,
        int nodeCap) =>
        TryExecuteEvictChainMoveInPlace(first, target, blockers, nodeCap, out _);

    private bool TryExecuteEvictChainMoveInPlace(
        SlotTracker first,
        DomainValue target,
        IReadOnlyList<SlotTracker> blockers,
        int nodeCap,
        out int backtrackNodes)
    {
        backtrackNodes = 0;
        if (blockers.Count == 0)
        {
            UnassignSeries(first);
            return TryPlaceSeriesForEvictChain(first, target);
        }

        foreach (var bt in blockers)
            UnassignSeries(bt);
        UnassignSeries(first);

        if (!TryPlaceSeriesForEvictChain(first, target))
            return false;

        var order = blockers
            .OrderBy(bt => bt.AvailableDomains.Count)
            .ThenBy(_ => _random.Next())
            .ToList();
        var nodes = 0;

        bool Reinsert(int idx)
        {
            if (idx >= order.Count)
                return true;
            if (++nodes > nodeCap)
                return false;
            var bt = order[idx];
            var freeDoms = new List<DomainValue>(bt.AvailableDomains.Count);
            var otherDoms = new List<DomainValue>(bt.AvailableDomains.Count);
            foreach (var dom in bt.AvailableDomains)
            {
                if (LocalConflictQueries.HasZeroBlockers(this, bt, dom))
                    freeDoms.Add(dom);
                else
                    otherDoms.Add(dom);
            }
            Shuffle(_random, freeDoms);
            Shuffle(_random, otherDoms);

            for (var pass = 0; pass < 2; pass++)
            {
                var list = pass == 0 ? freeDoms : otherDoms;
                foreach (var dom in list)
                {
                    if (TryPlaceSeriesForEvictChain(bt, dom))
                    {
                        if (Reinsert(idx + 1))
                            return true;
                    }
                    UnassignSeries(bt);
                }
            }
            return false;
        }

        var ok = Reinsert(0);
        backtrackNodes = nodes;
        if (ok)
        {
            long moved = first.ScheduleSlot.GroupSubject.Id;
            if (Diagnostics.BasinDiag.Enabled)
            {
                foreach (var bt in blockers)
                    Diagnostics.BasinDiag.EvictPair(moved, bt.ScheduleSlot.GroupSubject.Id);
            }
            if (Diagnostics.OnlineBasinEscape.Enabled)
            {
                foreach (var bt in blockers)
                    Diagnostics.OnlineBasinEscape.RecordEvictPair(
                        _itcEvaluator?.Model, moved, bt.ScheduleSlot.GroupSubject.Id);
            }
            // Фаза 1A: реальні пари витіснень годуютъ coupling-модель для JEPA-ruin.
            if (Diagnostics.OnlineRuinJepa.Enabled)
            {
                foreach (var bt in blockers)
                    Diagnostics.OnlineRuinJepa.RecordPair(
                        _itcEvaluator?.Model, first.ItcClassIdx, bt.ItcClassIdx, site: 1);
            }
            // Фаза 1B: ті самі реальні пари для AcaTime OP:13 — без ItcMetaFile, по GroupSubject.Id.
            if (Diagnostics.OnlineRuinJepaAcaTime.Enabled)
            {
                foreach (var bt in blockers)
                    Diagnostics.OnlineRuinJepaAcaTime.RecordPair(
                        moved, bt.ScheduleSlot.GroupSubject.Id);
            }
        }
        return ok;
    }

    private SlotTracker? SelectEvictChainHeuristicTarget(int? targetSeriesId, HashSet<int>? excludedSeriesIds)
        => SelectEvictChainHeuristicTargetWithSource(targetSeriesId, excludedSeriesIds).Target;

    internal (SlotTracker? Target, string Source) SelectEvictChainHeuristicTargetWithSource(
        int? targetSeriesId,
        HashSet<int>? excludedSeriesIds,
        OnlineSeriesMemory? seriesMemory = null)
    {
        if (targetSeriesId.HasValue)
        {
            var explicitPick = FirstTrackers.FirstOrDefault(t =>
                t.IsAssigned && t.SeriesId == targetSeriesId.Value && t.AvailableDomains.Count > 1);
            return (explicitPick, explicitPick != null ? "explicit" : "none");
        }

        if (_cheapEngine != null && _random.NextDouble() < 0.75)
        {
            var hotspotPool = new List<SlotTracker>();
            var seen = new HashSet<SlotTracker>();
            foreach (var (_, slots) in GetHotspotDetails(16))
            {
                foreach (var slot in slots)
                {
                    if (!Slots.TryGetValue(slot, out var tr) || !tr.IsAssigned)
                        continue;
                    var ft = LocalConflictQueries.FirstTrackerOfSeries(this, tr);
                    if (!ft.IsAssigned || !ft.SeriesId.HasValue || ft.AvailableDomains.Count <= 1)
                        continue;
                    if (excludedSeriesIds != null && excludedSeriesIds.Contains(ft.SeriesId.Value))
                        continue;
                    if (seriesMemory != null && seriesMemory.IsCooledDown(SeriesMemKey(ft)))
                        continue;
                    if (seen.Add(ft))
                        hotspotPool.Add(ft);
                }
            }
            if (hotspotPool.Count > 0)
                return (hotspotPool[_random.Next(hotspotPool.Count)], "hotspot");
        }
        else if (_cheapEngine == null &&
                 Parameters?.MoveJevJepaSlotValueHeatEnabled == true &&
                 _random.NextDouble() < 0.50)
        {
            var slotHotspots = GetSlotValueHotspotTrackers(excludedSeriesIds);
            if (seriesMemory != null && slotHotspots.Count > 0)
            {
                var readyHotspots = new List<SlotTracker>(slotHotspots.Count);
                foreach (var hs in slotHotspots)
                {
                    if (!seriesMemory.IsCooledDown(SeriesMemKey(hs)))
                        readyHotspots.Add(hs);
                }
                slotHotspots = readyHotspots;
            }
            if (slotHotspots.Count > 0)
                return (slotHotspots[_random.Next(slotHotspots.Count)], "slotval_hotspot");
        }

        if (seriesMemory != null)
        {
            var activePool = new List<SlotTracker>();
            var freshPool = new List<SlotTracker>();
            var otherReadyPool = new List<SlotTracker>();
            var fallbackPool = new List<SlotTracker>();

            foreach (var t in FirstTrackers)
            {
                if (!t.IsAssigned || !t.SeriesId.HasValue || t.AvailableDomains.Count <= 1)
                    continue;
                if (excludedSeriesIds != null && excludedSeriesIds.Contains(t.SeriesId.Value))
                    continue;

                var key = SeriesMemKey(t);
                if (seriesMemory.IsCooledDown(key))
                    fallbackPool.Add(t);
                else if (seriesMemory.GetActivityScore(key) >= 0.5)
                    activePool.Add(t);
                else if (seriesMemory.GetProbes(key) == 0)
                    freshPool.Add(t);
                else
                    otherReadyPool.Add(t);
            }

            if (activePool.Count > 0 && (_random.NextDouble() < 0.50 || (freshPool.Count == 0 && otherReadyPool.Count == 0)))
                return (activePool[_random.Next(activePool.Count)], "mem_active");
            if (freshPool.Count > 0)
                return (freshPool[_random.Next(freshPool.Count)], "mem_fresh");
            if (otherReadyPool.Count > 0)
                return (otherReadyPool[_random.Next(otherReadyPool.Count)], "mem_ready");
            if (fallbackPool.Count > 0)
                return (fallbackPool[_random.Next(fallbackPool.Count)], "random");
        }

        var generalPool = new List<SlotTracker>();
        foreach (var t in FirstTrackers)
        {
            if (!t.IsAssigned || !t.SeriesId.HasValue || t.AvailableDomains.Count <= 1)
                continue;
            if (excludedSeriesIds != null && excludedSeriesIds.Contains(t.SeriesId.Value))
                continue;
            generalPool.Add(t);
        }

        if (generalPool.Count == 0 && excludedSeriesIds != null && excludedSeriesIds.Count > 0)
        {
            foreach (var t in FirstTrackers)
            {
                if (t.IsAssigned && t.SeriesId.HasValue && t.AvailableDomains.Count > 1)
                    generalPool.Add(t);
            }
        }

        return generalPool.Count > 0
            ? (generalPool[_random.Next(generalPool.Count)], "random")
            : (null, "none");
    }

    /// <summary>
    /// Відкочує серію (трекери) до доменів, зафіксованих до скану мутації:
    /// єдиний спосіб повернути individual у стан після застосованого
    /// переможного домену — той самий патерн, що використовується між
    /// спробами всередині скану.
    /// </summary>
    internal void UndoSeriesPlacement(List<SlotTracker> seriesTrackers, List<DomainValue> cacheDomains)
        => RestoreSeriesPlacement(seriesTrackers, cacheDomains);

    internal void UndoSeriesPlacementExact(
        List<SlotTracker> seriesTrackers,
        List<DomainValue> cacheDomains,
        (int ClassIdx, int TimeK, int RoomR)[]? savedEvalStates,
        int overrideBlocker = -1,
        int overridePrevRoom = -1)
    {
        var (liveBlocker, livePrevRoom) = _itcEvaluator != null ? _itcEvaluator.CaptureLastShift() : (-1, -1);
        int sb = overrideBlocker >= 0 ? overrideBlocker : liveBlocker;
        int spr = overrideBlocker >= 0 ? overridePrevRoom : livePrevRoom;

        RestoreSeriesPlacement(seriesTrackers, cacheDomains);
        if (savedEvalStates != null && _itcEvaluator != null)
        {
            _itcEvaluator.RestoreClassStatesExact(savedEvalStates);
            _itcEvaluator.TryRevertRoomShift(sb, spr);
        }
        else
        {
            _itcEvaluator?.FlushAfterUndo(revertLastShift: true, overrideBlocker: overrideBlocker, overridePrevRoom: overridePrevRoom);
        }
    }

    private SlotTracker? SelectMutationSeries(int minSeriesLength, int maxSeriesLength, HashSet<int> usedSeries,
        bool itcMode = false)
    {
        var hasMinSeriesLimit = minSeriesLength != -1;
        var hasMaxSeriesLimit = maxSeriesLength != -1;
        var list = FirstTrackers
            .Where(e =>
                e.SeriesId.HasValue &&
                !usedSeries.Contains(e.SeriesId.Value) &&
                // ITC-режим: 1-заняттєві серії завжди мають IsLowDaysDanger=true
                // (перевірка "неповного останнього тижня" тривіально істинна),
                // тому фільтр low-days ховав від мутацій усі класи ITC-кодування.
                (itcMode || !e.IsLowDaysDanger) &&
                (!itcMode || e.AvailableDomains.Count > 1) &&
                (!hasMinSeriesLimit || e.ScheduleSlot.LessonSeriesLength >= minSeriesLength) &&
                (!hasMaxSeriesLimit || e.ScheduleSlot.LessonSeriesLength <= maxSeriesLength))
            .ToList();

        if (list.Count == 0)
            return null;

        // ВАЖЛИВО: таргетинг тут ШКОДИТЬ (20260831-045409: -6.4k) — мутації =
        // розвідка; експлуатація гарячих клітинок = окремий слот
        // (hotspot-relocate). Змішування ламає баланс розвідка/експлуатація.

        // зміщення до серій з найменшою кількістю доменів: їх скан дешевший,
        // а саме їхні переміщення розблоковують переміщення інших серій
        if (!itcMode && list.Count > 8)
        {
            list = list.OrderBy(x => x.AvailableDomains.Count)
                .ThenByDescending(x => x.ScheduleSlot.LessonSeriesLength)
                .Take(8)
                .ToList();
        }

        return list.ElementAt(_random.Next(0, list.Count));
    }

    private static IEnumerable<DomainValue> SelectCandidateDomains(
        SlotTracker firstTracker,
        DomainValue currentDomain,
        int maxDomainCandidates)
    {
        var pool = firstTracker.AvailableDomains
            .Where(d => !d.Equals(currentDomain))
            .ToList();
        if (maxDomainCandidates <= 0 || pool.Count <= maxDomainCandidates)
            return pool;

        // рівномірна вибірка по діапазону доменів коли задано обмеження
        return Enumerable.Range(0, maxDomainCandidates)
            .Select(index => pool[index * (pool.Count - 1) / Math.Max(1, maxDomainCandidates - 1)])
            .Distinct();
    }

    private bool TryPlaceSeries(
        SlotTracker firstTracker,
        DomainValue domain,
        List<SlotTracker> freeTrackers,
        AssignedSlotsDTO aSlots,
        out int score)
    {
        score = int.MinValue;
        try
        {
            if (!ValidateAssignment(firstTracker, domain, aSlots))
                return false;

            freeTrackers.ForEach(SetSlotUnAssigned);
            SetSlotAssignedGenetic(firstTracker, domain);

            if (!ApplySynchronizedDomainPatternGenetic(firstTracker, aSlots))
                return false;

            score = Estimate();
            return true;
        }
        catch
        {
            // room-конфлікт у DTO-індексі (evaluator said ok, slots disagree) —
            // відхиляємо хід, клієнт відкотить серію.
            return false;
        }
    }

    private void RestoreSeriesPlacement(List<SlotTracker> seriesTrackers, List<DomainValue> cacheDomains)
    {
        foreach (var tracker in seriesTrackers)
            SetSlotUnAssigned(tracker);
        for (var i = 0; i < seriesTrackers.Count; i++)
            SetSlotAssignedGenetic(seriesTrackers[i], cacheDomains[i]);
    }

    /// <summary>
    /// Легка first-improvement мутація: перепризначає одну серію на перший
    /// домен з score не гіршим за поточний. Значно дешевша за турнір
    /// best-improvement; використовується для повторного спуску після
    /// destroy-repair з пошкодженого стану.
    /// </summary>
    public Individual? TryQuickImprovement(int prevEstimation, bool longSeries)
    {
        var firstTracker = SelectMutationSeries(longSeries ? 4 : -1, longSeries ? -1 : 3, new HashSet<int>());
        if (firstTracker == null || firstTracker.SeriesId == null)
            return null;

        var seriesTrackers = firstTracker.ScheduleSlot.GroupSubject.ScheduleSlots
            .Select(slot => Slots[slot])
            .Where(t => t.SeriesId == firstTracker.SeriesId)
            .OrderBy(t => t.ScheduleSlot.LessonNumber)
            .ToList();
        var cacheDomains = seriesTrackers
            .Select(t => new DomainValue { Date = t.ScheduleSlot.Date, PairNumber = t.ScheduleSlot.PairNumber })
            .ToList();
        var freeTrackers = seriesTrackers.Where(t => !t.IsFirstTrackerInSeries).ToList();
        var aSlots = GetAssignedSlots();

        var currentDomain = new DomainValue
        {
            Date = firstTracker.ScheduleSlot.Date,
            PairNumber = firstTracker.ScheduleSlot.PairNumber
        };

        foreach (var domain in firstTracker.AvailableDomains)
        {
            if (domain.Equals(currentDomain))
                continue;

            if (!TryPlaceSeries(firstTracker, domain, freeTrackers, aSlots, out var res))
            {
                RestoreSeriesPlacement(seriesTrackers, cacheDomains);
                continue;
            }

            // перше прийнятне переміщення — достатньо для спуску
            if (res >= prevEstimation)
            {
                currentEstimation = res;
                return this;
            }

            RestoreSeriesPlacement(seriesTrackers, cacheDomains);
        }

        return null;
    }

    private KeyValuePair<int, DomainValue> seriesNewDomain = new KeyValuePair<int, DomainValue>();

    public void ApplyMutation(KeyValuePair<int, DomainValue> pair)
    {
        var tracker = FirstTrackers
            .Select(e => e)
            .First(e => e.SeriesId == pair.Key);
        var aSlots = GetAssignedSlots();
        
        var cacheTrackers = tracker.ScheduleSlot.GroupSubject.ScheduleSlots
            .Select(slot => Slots[slot])
            .Where(t => t.SeriesId == tracker.SeriesId)
            .OrderBy(t => tracker.ScheduleSlot.LessonNumber)
            .ToList();

        var cacheDomains = new List<DomainValue>();
        foreach (var t in cacheTrackers)
        {
                var cachedDomainVal = new DomainValue();
                cachedDomainVal.PairNumber = t.ScheduleSlot.PairNumber;
                cachedDomainVal.Date = t.ScheduleSlot.Date;
                cacheDomains.Add(cachedDomainVal);
        }
        
        var cacheSlot = tracker.ScheduleSlot;
        var cacheDomain = new DomainValue();
        cacheDomain.PairNumber = cacheSlot.PairNumber;
        cacheDomain.Date = cacheSlot.Date;

        var candidateDomain = tracker.AvailableDomains;

        foreach (var domain in candidateDomain)
        {
            bool isVld = ValidateAssignment(tracker, domain, aSlots);

            if (isVld)
            {
                // візьмем трекери для інших занять дисципліни, щоб також перепризначити їх
                var freeTRackers = tracker.ScheduleSlot.GroupSubject.ScheduleSlots
                    .Select(slot => Slots[slot])
                    .Where(t => !t.IsFirstTrackerInSeries && t.SeriesId == tracker.SeriesId)
                    .OrderBy(t => t.ScheduleSlot.LessonNumber)
                    .ToList();
                freeTRackers.ForEach(SetSlotUnAssigned);

                // перепризначити перший слот
                SetSlotAssignedGenetic(tracker, domain);
                    
                // перепризначити всі інші
                var syncCheck = ApplySynchronizedDomainPatternGenetic(tracker, aSlots);
                if (syncCheck)
                {
                    bool fwdcheck = ForwardCheck(tracker,tracker.AssignStep);
                    // якщо мутація краща, зберігаємо результат
                    var res = Estimate();
                    if (fwdcheck && res > currentEstimation)
                    {
                        freeTRackers.ForEach(e => Slots[e.ScheduleSlot] = e);
                            
                        // залогуємо наші зміни щоб було легше шукати в excel таблиці різницю з дефолт алгоритмом
                        logger.LogInformation($"ПЕРЕНОС ДАВ РЕЗУЛЬТАТ З {currentEstimation} НА {res}");
                        logger.LogInformation($"БУЛО: ВИКЛАДАЧ:{tracker.ScheduleSlot.GroupSubject.Teacher.Name}|ДАТА:{cacheDomain.Date}|НОМЕР:{cacheDomain.PairNumber} СТАЛО:ДАТА:{tracker.ScheduleSlot.Date}|НОМЕР:{tracker.ScheduleSlot.PairNumber} ");

                        this.currentEstimation = res;
                        // if (tracker.SeriesId != null)
                        // {
                        //     seriesNewDomain = new KeyValuePair<int, DomainValue>((int)firstRandomLesson.SeriesId, domain);
                        // }
                        return;
                    }
                }
            }
        }
            
        // var isVld = ValidateAssignment(tracker, pair.Value, aSlots);
        // if (isVld)
        // {
        //     // візьмем трекери для інших занять дисципліни, щоб також перепризначити їх
        //     var freeTRackers = tracker.ScheduleSlot.GroupSubject.ScheduleSlots
        //         .Select(slot => Slots[slot])
        //         .Where(t =>  t.SeriesId == tracker.SeriesId)
        //         .OrderBy(t => t.ScheduleSlot.LessonNumber)
        //         .ToList();
        //     freeTRackers.ForEach(SetSlotUnAssigned);
        //
        //     // перепризначити перший слот
        //     SetSlotAssignedGenetic(tracker, pair.Value);
        //     var syncCheck = ApplySynchronizedDomainPatternGenetic(tracker, aSlots);
        //     if (syncCheck)
        //     {
        //         bool fwdcheck = ForwardCheck(tracker, tracker.AssignStep);
        //         // якщо мутація краща, зберігаємо результат
        //         var res = Estimate();
        //         if (fwdcheck && res > currentEstimation)
        //         {
        //             freeTRackers.ForEach(e => Slots[e.ScheduleSlot] = e);
        //
        //             logger.LogInformation($"ВСЕ ВИЙШЛО!");
        //
        //             // залогуємо наші зміни щоб було легше шукати в excel таблиці різницю з дефолт алгоритмом
        //             logger.LogInformation(
        //                 $"БУЛО: ВИКЛАДАЧ:{tracker.ScheduleSlot.GroupSubject.Teacher.Name}|ДАТА:{pair.Value.Date}|НОМЕР:{pair.Value.PairNumber} СТАЛО:ДАТА:{tracker.ScheduleSlot.Date}|НОМЕР:{tracker.ScheduleSlot.PairNumber} ");
        //
        //             currentEstimation = res;
        //             return;
        //         }
        //     }
        // }
        var trackerToRestore = tracker.ScheduleSlot.GroupSubject.ScheduleSlots
            .Select(slot => Slots[slot])
            .Where(t => t.SeriesId == tracker.SeriesId)
            .OrderBy(t => t.ScheduleSlot.LessonNumber)
            .ToList();

        for (int i = 0; i < trackerToRestore.Count; i++)
        {
            SetSlotAssignedGenetic(trackerToRestore[i], cacheDomains[i]);
        }
    }

    public KeyValuePair<int, int>? SwapTeacherSubjects()
    {
        if (!isInit)
            PreparePrivateGeneticCache();
        // беремо предмети які можна змінювати
        // var list = FirstTrackers.Select(e => e).Where(e => !e.IsLowDaysDanger && e.ScheduleSlot.GroupSubject.Groups.Count > 1).ToList();
        var list = FirstTrackers.Select(e => e).Where(e => !e.IsLowDaysDanger && e.SeriesLength > 3 && !swappedSeries.Contains(e.SeriesId)).ToList();
            
        // цикл, оскільки вірогідність з 1го разу натрапити на такий предмет що має ідентичний у того ж викладача не висока
        int stop = 100;
        while (true)
        {
            if(stop == 0)
                break;
            stop--;
            // перестворимо swappedSeries якщо list пустий
            if (list.Count == 0)
            {
                swappedSeries = new List<int?>();
                break;
            }
            var firstRandomLessonTracker = list.ElementAt(_random.Next(0, list.Count));
            // якщо нещодавно вже намагались замінити цей предмет, спробуємо інший
            if (swappedSeries.Contains(firstRandomLessonTracker.SeriesId))
            {
                continue;
            }
            swappedSeries.Add(firstRandomLessonTracker.SeriesId);
            var teacher = firstRandomLessonTracker.ScheduleSlot.GroupSubject.Teacher.Id;
                
            var teacherSubjectsList = assignedSlotsByTeacherDate[teacher].Values.ToList();
            if(teacherSubjectsList.Count < 2)
                continue;

            // всі предмети викладача
            var teacherSubjectsTrackers = FirstTrackers.Select(e => e).Where(e => !e.IsLowDaysDanger && e.ScheduleSlot.GroupSubject.Teacher.Id == firstRandomLessonTracker.ScheduleSlot.GroupSubject.Teacher.Id).ToList();
            
            var dicLen = new Dictionary<int, int>();
                
            if(teacherSubjectsTrackers.Count < 2)
                continue;

            for (var i = 0; i < teacherSubjectsTrackers.Count(); i++)
            {
                int l = teacherSubjectsTrackers[i].ScheduleSlot.LessonSeriesLength;
                if (!dicLen.ContainsKey(l))
                {
                    dicLen.Add(l, i);
                }
                else
                {
                    // тобто ці 2 предмети мають однакову довжину і кількість можливих доменів для першого слоту (а відповідно і для всіх інших теж)
                    if (teacherSubjectsTrackers[i].AvailableDomains.Count ==
                        teacherSubjectsTrackers[dicLen[l]].AvailableDomains.Count)
                    {
                        // тоді пробуємо замінити їх місцями
                        var firstSubjectFirstTracker = teacherSubjectsTrackers[i];
                        var secondSubjectFirstTracker = teacherSubjectsTrackers[dicLen[l]];
                        // var before = Estimate();
                        var before = currentEstimation;
                        // замінити місцями.
                        SwapSeriesTrackers(firstSubjectFirstTracker, secondSubjectFirstTracker);
                        // SwapSeriesTrackers(firstSubjectFirstTracker, secondSubjectFirstTracker);
                        var after = Estimate();
                        
                        // якщо ця зміна є негативною, повернути назад
                        if (after < before)
                        {
                            // не потрібно повертати, популяція просто потім видалиться
                            currentEstimation = after;
                            // SwapSeriesTrackers(firstSubjectFirstTracker, secondSubjectFirstTracker);
                            // якщо стає гірше не повертаємо нічого,
                            // нову зберігаємо лише коли вона не гірше за поточну
                            return null;
                        }
                        // зберігаємо оцінку нової популяції
                        currentEstimation = after;
                        
                        logger.LogInformation($"ЗРОБИЛИ КРАЩЕ!: {before} : {after} ");
                        if(firstSubjectFirstTracker.SeriesId != null && secondSubjectFirstTracker.SeriesId != null)
                            return new KeyValuePair<int, int>((int)firstSubjectFirstTracker.SeriesId, (int)secondSubjectFirstTracker.SeriesId);
                    }
                }
            }
        }
        return null;
    }
    
    public KeyValuePair<int, int>? SwapGroupSubjects()
    {
            // беремо предмети які можна змінювати
            // var list = FirstTrackers.Select(e => e).Where(e => !e.IsLowDaysDanger && e.ScheduleSlot.GroupSubject.Groups.Count > 1).ToList();
            var list = FirstTrackers.Select(e => e).Where(e => !e.IsLowDaysDanger && e.SeriesLength > 3 && !swappedSeries.Contains(e.SeriesId)).ToList();
            
            // цикл, оскільки вірогідність з 1го разу натрапити на такий предмет що має ідентичні групи не висока
            int stop = 5;
            while (true)
            {
                if(stop == 0)
                    break;
                stop--;
                // перестворимо swappedSeries якщо list пустий
                if (list.Count == 0)
                {
                    swappedSeries = new List<int?>();
                    break;
                }
                var firstRandomLessonTracker = list.ElementAt(_random.Next(0, list.Count));
                // якщо нещодавно вже намагались замінити цей предмет, спробуємо інший
                if (swappedSeries.Contains(firstRandomLessonTracker.SeriesId))
                {
                    continue;
                }
                swappedSeries.Add(firstRandomLessonTracker.SeriesId);

                // ми можемо замінити лише якщо ті самі групи
                // додаємо у список всі групи що беруть участь в цій дисципліні
                var groups = firstRandomLessonTracker.ScheduleSlot.GroupSubject.Groups;
                
                // дивимось по першій групі, чи є ще дисципліна в якій задіяні лише групи з цього списку
                var slots = groupsSlots[groups[0].Id]
                    .Select(s => s)
                    .Where(s => s.IsFirstTrackerInSeries)
                    .ToList();
                
                var potentialSubjectToSwap = new List<SlotTracker>();

                foreach (var slot in slots)
                {
                    // пропускаємо ту серію що змінюємо та слоти які не є першими у серії
                    if(slot.SeriesId == firstRandomLessonTracker.SeriesId || !slot.IsFirstTrackerInSeries)
                        continue;
                    
                    // якщо у якоїсь з груп немає такої дисципліни, то вона нам не підходить, дивимось інші дисципліни
                    var subjectGroups = slot.ScheduleSlot.GroupSubject.Groups;
                    var isPresent = true;
                    // дивимось як ті що є в даній дисципліні яку ми змінюємо
                    foreach (var group in subjectGroups)
                    {
                        if (!groups.Select(g => g.Id).Contains(group.Id))
                        {
                            isPresent = false;
                            break;
                        }
                    }
                    if(!isPresent)
                        continue;
                    // дивимось і ті що є в іншій дисципліні з якою ми змінюємо
                    foreach (var group in groups)
                    {
                        if (!subjectGroups.Select(g => g.Id).Contains(group.Id))
                        {
                            isPresent = false;
                            break;
                        }
                    }
                    if(!isPresent)
                        continue;
                    potentialSubjectToSwap.Add(slot);
                }
                
                // якщо немає дисциплін для свапу з цією, шукаємо для іншої дисципліни
                if (potentialSubjectToSwap.Count == 0)
                    continue;
                
                // пробуваємо перепризначити місцями 2 дисципліни

                var before = currentEstimation;
                var aSlots = GetAssignedSlots();
                
                foreach (var subjectTracker in potentialSubjectToSwap)
                {
                    var DomainFirst = new DomainValue()
                    {
                        Date = firstRandomLessonTracker.ScheduleSlot.Date,
                        PairNumber = firstRandomLessonTracker.ScheduleSlot.PairNumber,
                    };
                    var DomainSecond = new DomainValue()
                    {
                        Date = subjectTracker.ScheduleSlot.Date,
                        PairNumber = subjectTracker.ScheduleSlot.PairNumber,
                    };
                    
                    var cacheDomainsFirst = new List<DomainValue>();
                    var cacheDomainsSecond = new List<DomainValue>();
                    
                    if(!Slots.ContainsKey(firstRandomLessonTracker.ScheduleSlot))
                        continue;
                    
                    var freeTRackersFirst = firstRandomLessonTracker.ScheduleSlot.GroupSubject.ScheduleSlots
                        .Select(slot => Slots[slot])
                        .Where(tracker => tracker.SeriesId == firstRandomLessonTracker.SeriesId)
                        .OrderBy(tracker => tracker.ScheduleSlot.LessonNumber)
                        .ToList();
                    
                    var freeTRackersSecond = subjectTracker.ScheduleSlot.GroupSubject.ScheduleSlots
                        .Select(slot => Slots[slot])
                        .Where(tracker => tracker.SeriesId == subjectTracker.SeriesId)
                        .OrderBy(tracker => tracker.ScheduleSlot.LessonNumber)
                        .ToList();

                    // A series swap must preserve the complete schedule. Without
                    // equal series lengths, synchronized reassignment can leave
                    // one or more slots unassigned and inflate the score.
                    if (freeTRackersFirst.Count != freeTRackersSecond.Count)
                        continue;

                    var cacheClassroomsFirst = freeTRackersFirst
                        .Select(x => x.ScheduleSlot.Classroom)
                        .ToList();
                    var cacheClassroomsSecond = freeTRackersSecond
                        .Select(x => x.ScheduleSlot.Classroom)
                        .ToList();
                    
                    foreach (var tracker in freeTRackersFirst)
                    {
                        var cachedDomainVal = new DomainValue();
                        cachedDomainVal.PairNumber = tracker.ScheduleSlot.PairNumber;
                        cachedDomainVal.Date = tracker.ScheduleSlot.Date;
                        cacheDomainsFirst.Add(cachedDomainVal);
                    }
                    foreach (var tracker in freeTRackersSecond)
                    {
                        var cachedDomainVal = new DomainValue();
                        cachedDomainVal.PairNumber = tracker.ScheduleSlot.PairNumber;
                        cachedDomainVal.Date = tracker.ScheduleSlot.Date;
                        cacheDomainsSecond.Add(cachedDomainVal);
                    }
                    
                    freeTRackersFirst.ForEach(SetSlotUnAssigned);
                    SetSlotAssignedGenetic(firstRandomLessonTracker, DomainSecond);
                    
                    freeTRackersSecond.ForEach(SetSlotUnAssigned);
                    SetSlotAssignedGenetic(subjectTracker, DomainFirst);
                    
                    var syncCheck = ApplySynchronizedDomainPatternGenetic(firstRandomLessonTracker, aSlots);
                    syncCheck = syncCheck && ApplySynchronizedDomainPatternGenetic(subjectTracker, aSlots);

                    if (syncCheck)
                    {
                        var res = Estimate();
                        // якщо стає не гірше - зберігаємо
                        // якщо замінити не строге >= на строге >=, шукає набагато довше
                        // тобто простіше знаходити ідентичні розклади, можна тоді зберігати 2 варіанти замість 1го
                        // і використовувати 2 популяції, ніби ми їх так множимо.
                        if (res > before && Slots.Values.All(tracker => tracker.IsAssigned))
                        {
                            freeTRackersFirst.ForEach(e => Slots[e.ScheduleSlot] = e);
                            freeTRackersSecond.ForEach(e => Slots[e.ScheduleSlot] = e);
                            
                            currentEstimation = res;
                            logger.LogInformation($"ЗРОБИЛИ КРАЩЕ СВАПОМ ГРУП");

                            if(firstRandomLessonTracker.SeriesId != null && subjectTracker.SeriesId != null)
                                return new KeyValuePair<int, int>((int)firstRandomLessonTracker.SeriesId, (int)subjectTracker.SeriesId);
                            return null;
                        }

                        // A rejected swap must restore both complete series. Keeping
                        // the mutated slots while restoring only the score corrupts
                        // the individual for all following operations.
                        foreach (var tracker in freeTRackersFirst.Concat(freeTRackersSecond))
                            SetSlotUnAssigned(tracker);
                        for (var index = 0; index < freeTRackersFirst.Count; index++)
                        {
                            freeTRackersFirst[index].ScheduleSlot.Classroom = cacheClassroomsFirst[index];
                            SetSlotAssignedGenetic(freeTRackersFirst[index], cacheDomainsFirst[index]);
                        }
                        for (var index = 0; index < freeTRackersSecond.Count; index++)
                        {
                            freeTRackersSecond[index].ScheduleSlot.Classroom = cacheClassroomsSecond[index];
                            SetSlotAssignedGenetic(freeTRackersSecond[index], cacheDomainsSecond[index]);
                        }
                        currentEstimation = before;
                    }
                }

            }
            return null;
    }

    public void ApplyTeacherSubjectsSwap(KeyValuePair<int, int> subjectsForSwap)
    {
        var firstSubject = FirstTrackers
            .Select(e => e)
            .First(e => e.SeriesId == subjectsForSwap.Key);
        var secondSubject = FirstTrackers
            .Select(e => e)
            .First(e => e.SeriesId == subjectsForSwap.Value);
        var before = currentEstimation;
        SwapSeriesTrackers(firstSubject, secondSubject);
        var after = Estimate();

        if (after <= before)
        {
            SwapSeriesTrackers(firstSubject, secondSubject);
        }
        else
            currentEstimation = after;
    } 

    #endregion

    public Individual SetSlotAssignedGeneticClone(SlotTracker slot, DomainValue val)
    {
        var population = this.clone();
        population.SetSlotAssignedGenetic(slot, val);
        return population;
    }
    
    // різниця полягає в тому що нам не потрібно зберігати крок.
    public void SetSlotAssignedGenetic(SlotTracker slot, DomainValue val)
    {
        Slots[slot.ScheduleSlot] = slot; // let's try this?
        slot.SetDomain(val);
        slot.IsAssigned = true;
        if (slot.ItcEvaluator != null && slot.ItcClassIdx >= 0)
            slot.ItcEvaluator.NoteDirty(slot.ItcClassIdx);

        if (!assignedSlotsByTeacherDate.ContainsKey(slot.ScheduleSlot.GroupSubject.Teacher.Id))
            assignedSlotsByTeacherDate[slot.ScheduleSlot.GroupSubject.Teacher.Id] = new Dictionary<DateTime, HashSet<SlotTracker>>();

        if (!assignedSlotsByTeacherDate[slot.ScheduleSlot.GroupSubject.Teacher.Id].ContainsKey(val.Date))
            assignedSlotsByTeacherDate[slot.ScheduleSlot.GroupSubject.Teacher.Id][val.Date] = new HashSet<SlotTracker>();

        assignedSlotsByTeacherDate[slot.ScheduleSlot.GroupSubject.Teacher.Id][val.Date].Add(slot);

        foreach (var group in slot.ScheduleSlot.GroupSubject.Groups)
        {
            if (!assignedSlotsByGroupDate.ContainsKey(group.Id))
                assignedSlotsByGroupDate[group.Id] = new Dictionary<DateTime, HashSet<SlotTracker>>();

            if (!assignedSlotsByGroupDate[group.Id].ContainsKey(val.Date))
                assignedSlotsByGroupDate[group.Id][val.Date] = new HashSet<SlotTracker>();

            assignedSlotsByGroupDate[group.Id][val.Date].Add(slot);
        }

        if (slot.ScheduleSlot.Classroom != null) 
        { 
            if (!assignedClassrooms.ContainsKey(val.Date))
                assignedClassrooms[val.Date] = new Dictionary<int, Dictionary<ClassroomDTO, ScheduleSlotDTO>>();

            if (!assignedClassrooms[val.Date].ContainsKey(val.PairNumber))
                assignedClassrooms[val.Date][val.PairNumber] = new Dictionary<ClassroomDTO, ScheduleSlotDTO>();

            if (assignedClassrooms[val.Date][val.PairNumber].TryGetValue(slot.ScheduleSlot.Classroom, out var occupant) &&
                !ReferenceEquals(occupant, slot.ScheduleSlot))
            {
                // Rollback re-assigns a snapshot taken while the trial had more slots in
                // flight than the final state does; the room index is a single-winner map and
                // cannot hold two claimants, so during a restore the last writer wins and the
                // collision is counted instead of thrown.
                if (_roomIndexThrowSuppressed == 0)
                    throw new Exception($"Аудиторія {slot.ScheduleSlot.Classroom.Name} вже зайнята на {val.Date.ToShortDateString()} {val.PairNumber} парі");
                System.Threading.Interlocked.Increment(ref RoomIndexCollisionsOnRestore);
            }

            assignedClassrooms[val.Date][slot.ScheduleSlot.PairNumber][slot.ScheduleSlot.Classroom] = slot.ScheduleSlot;
        }

        // FLAT-дзеркало: встановити біти вчителя/груп у живій позиції.
        // NoteAssigned повертає false на засталому FlatCode (re-assign без
        // чистого unassign) — повний ребілд при наступному використанні.
        if (flatBits is { Enabled: true } && !flatBits.NoteAssigned(slot))
        {
            System.Threading.Interlocked.Increment(ref Services.Calc.FlatBitsets.StaleRebuilds);
            flatBits = null;
            flatTables = null;
        }
    }

    internal int currentEstimation = Int32.MinValue;

    // Діагностика Amdahl: сумарні тики у гарячих місцях (ланки виконуються
    // послідовно; скидаються у Run). Сайти не вкладаються один в одного.
    internal static long TicksEstimate, TicksForwardCheck, TicksValidate, TicksUnassign, TicksPattern, TicksClone;
    internal static long TicksCloneRoot, TicksCloneGroups, TicksCloneTrackers, TicksCloneDomains;
    internal static long TicksCloneMaps, TicksCloneDeltas, TicksCloneIndexes;
    // діагностика 2a: куди пішов unassign
    internal static long TicksUnassignDicts, TicksUnassignClassrooms, TicksUnassignMirror, TicksIdxRebuild;
    internal static long UnassignCalls, IdxRebuildCalls;
    internal static string ProfilingSummary() =>
        $"estimate={MsOf(TicksEstimate)} forwardCheck={MsOf(TicksForwardCheck)} validate={MsOf(TicksValidate)} unassign={MsOf(TicksUnassign)} (dicts={MsOf(TicksUnassignDicts)} cls={MsOf(TicksUnassignClassrooms)} mir={MsOf(TicksUnassignMirror)} n={UnassignCalls}) pattern={MsOf(TicksPattern)} clone={MsOf(TicksClone)} (root={MsOf(TicksCloneRoot)} groups={MsOf(TicksCloneGroups)} trackers={MsOf(TicksCloneTrackers)} domains={MsOf(TicksCloneDomains)} maps={MsOf(TicksCloneMaps)} deltas={MsOf(TicksCloneDeltas)} indexes={MsOf(TicksCloneIndexes)} idxrb={MsOf(TicksIdxRebuild)} rbCalls={IdxRebuildCalls}) | {Services.Calc.FlatBitsets.Telemetry()}";
    private static string MsOf(long ticks) => ((int)(ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency)).ToString();

    internal Services.CheapEval.CheapEvaluationEngine? _cheapEngine;
    private bool _cheapEngineFailed;
    internal Services.CheapEval.ItcIncrementalEvaluator? _itcEvaluator;
    private bool _itcEvaluatorFailed;
    [ThreadStatic]
    private static MoveJevJepaScratch? t_moveJepaScratch;

    // FLAT-дзеркало (фаза 1a — телеметрія): бітсети TRUE-стану генома.
    internal Services.Calc.SeasonFlatTables? flatTables;
    internal Services.Calc.FlatBitsets? flatBits;
    private int _flatVerifyTick;
    internal static int DiffMismatchLog;
    private static int FlatVerifyTick;
    private static int FlatShadowTick;

    /// <summary>
    /// Лінива побудова дзеркала з поточного стану. Таблиці ПОВНІСТЮ
    /// передреєстровуються (всі вчителі/групи Root + ВСІ дати з доменів і
    /// поточних позицій) і заморожуються — далі лише читання, безпечне для
    /// паралельних ліній. Нові дати після фризу = баг (домени сідовані до
    /// генетики; призначення беруть дати лише з доменів).
    /// </summary>
    private void EnsureFlat()
    {
        if (flatBits != null) return;
        var tables = new Services.Calc.SeasonFlatTables();
        foreach (var gs in Root.GroupSubjects)
        {
            tables.TeacherCode(gs.Teacher.Id);
            foreach (var g in gs.Groups)
                tables.GroupCode(g.Id);
        }
        foreach (var t in Slots.Values)
        {
            tables.DateCode(t.ScheduleSlot.Date, 0);
            foreach (var d in t.AvailableDomains)
                tables.DateCode(d.Date, 0);
        }
        tables.Freeze();

        var fb = new Services.Calc.FlatBitsets();
        fb.EnsureEntities(tables, tables.Teachers, tables.Groups);
        foreach (var t in Slots.Values)
            if (t.IsAssigned)
                fb.NoteAssigned(t);
        flatTables = tables;
        flatBits = fb;
    }
    
    public Individual SwapSeriesTrackersClone(SlotTracker first, SlotTracker second)
    {
        var population = this.clone();
        population.SwapSeriesTrackers(first, second);
        
        return population;
    }
    
    // Міняє серії місцями, при цьому залишаючи лише кращий.
    // Виконується лише якщо кількість занять є однаковою.
    private void SwapSeriesTrackers(SlotTracker first, SlotTracker second)
    {
        var freeTrackersFirst = first.ScheduleSlot.GroupSubject.ScheduleSlots
            .Select(slot => Slots[slot])
            .Where(tracker => tracker.SeriesId == first.SeriesId)
            .OrderBy(tracker => tracker.ScheduleSlot.LessonNumber)
            .ToList();
        var freeTrackersSecond = second.ScheduleSlot.GroupSubject.ScheduleSlots
            .Select(slot => Slots[slot])
            .Where(tracker => tracker.SeriesId == second.SeriesId)
            .OrderBy(tracker => tracker.ScheduleSlot.LessonNumber)
            .ToList();
            
        // Якщо кількість занять не однакова, неможливо просто замінити серії місцями
        // todo подумати, можливо
        // просто необхідно доповнити цей метод для більшого числа занять,
        // при цьому використовуючи не SetSlotAssignedGenetic а ApplySynchronizedDomainPatternGenetic
        if(freeTrackersFirst.Count != freeTrackersSecond.Count)
            return;

        for (int j = 0; j < freeTrackersFirst.Count; j++)
        {
            var domainFirst = new DomainValue()
            {
                Date = freeTrackersFirst[j].ScheduleSlot.Date,
                PairNumber = freeTrackersFirst[j].ScheduleSlot.PairNumber,
            };
            var domainSecond = new DomainValue()
            {
                Date = freeTrackersSecond[j].ScheduleSlot.Date,
                PairNumber = freeTrackersSecond[j].ScheduleSlot.PairNumber,
            };    
            SetSlotAssignedGenetic(freeTrackersFirst[j], domainSecond);
            SetSlotAssignedGenetic(freeTrackersSecond[j], domainFirst);
        }
    }
    
    private bool ApplySynchronizedDomainPatternGenetic(SlotTracker currentTracker, AssignedSlotsDTO assignedSLots)
    {
        var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            return ApplySynchronizedDomainPatternGeneticInner(currentTracker, assignedSLots);
        }
        finally
        {
            TicksPattern += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        }
    }

    private bool ApplySynchronizedDomainPatternGeneticInner(SlotTracker currentTracker, AssignedSlotsDTO assignedSLots)
    {
        // Отримуємо предмет із поточного трекера
        var subject = currentTracker.ScheduleSlot.GroupSubject;

        // Отримуємо всі слот-трекери для цього предмету через список слотів GroupSubject.
        // Використовуємо лише ще не призначені з серії. 
        var freeTRackers = subject.ScheduleSlots
            .Select(slot => Slots[slot])
            .Where(tracker => !tracker.IsAssigned && tracker.SeriesId == currentTracker.SeriesId)
            .OrderBy(tracker => tracker.ScheduleSlot.LessonNumber)
            .ToList();

        if (!freeTRackers.Any()) return true;

        DateTime minAvailable = currentTracker.ScheduleSlot.Date;

        var nextDate = new DomainValue
        {
            Date = minAvailable.AddDays(currentTracker.WeekShift * 7),
            PairNumber = currentTracker.ScheduleSlot.PairNumber
        };

        var maxAvailable = freeTRackers.Select(x => x.AvailableDomains.Max()).Max();

        while (nextDate <= maxAvailable)
        {
            var nextTracker = freeTRackers.FirstOrDefault(tracker => !tracker.IsAssigned
                                                                     && tracker.AvailableDomains.Contains(nextDate)
                                                                     && ValidateAssignment(tracker, nextDate, assignedSLots)
            );

            if (nextTracker != null)
            {
                SetSlotAssignedGenetic(nextTracker, nextDate);
                freeTRackers.Remove(nextTracker);
            }

            nextDate.Date = nextDate.Date.AddDays(currentTracker.WeekShift * 7);
        }

        var res = !freeTRackers.Any(tracker => !tracker.IsAssigned);
        return res;
    }

    /// <summary>
    /// Removes complete series from a clone and rebuilds them through the
    /// constraint-aware series search. The original individual is untouched.
    /// </summary>
    public Individual? TryDestroyRepair(int seriesCount = 1, int maxMilliseconds = 300, int attempts = 3)
    {
        var stopwatch = Stopwatch.StartNew();
        Individual? bestCandidate = null;
        var attemptCount = Math.Max(1, attempts);

        for (var attempt = 0; attempt < attemptCount; attempt++)
        {
            var remainingMilliseconds = maxMilliseconds - (int)stopwatch.ElapsedMilliseconds;
            if (remainingMilliseconds <= 0)
                break;

            var remainingAttempts = attemptCount - attempt;
            var attemptMilliseconds = Math.Max(1, remainingMilliseconds / remainingAttempts);
            var requestedSeriesCount = Math.Max(1, seriesCount - (attempt % Math.Max(1, seriesCount)));
            var candidate = TryDestroyRepairOnce(requestedSeriesCount, attemptMilliseconds);

            if (candidate != null &&
                (bestCandidate == null || candidate.currentEstimation > bestCandidate.currentEstimation))
                bestCandidate = candidate;
        }

        return bestCandidate;
    }

    /// <summary>
    /// ILS-збурення: знищує N пов'язаних серій і відновлює їх у випадкові
    /// валідні домени — гарантовано повний розклад в іншому басейні.
    /// Повертає кандидата, якщо втрата в межах maxAcceptedLoss, інакше null.
    /// Сам індивід не змінюється (робота йде на клоні).
    /// </summary>
    public Individual? TryPerturb(int seriesCount, int maxMilliseconds, int attempts, int maxAcceptedLoss)
    {
        var stopwatch = Stopwatch.StartNew();
        var attemptCount = Math.Max(1, attempts);
        var lossBound = Math.Max(1, maxAcceptedLoss);

        for (var attempt = 0; attempt < attemptCount; attempt++)
        {
            var remainingMilliseconds = maxMilliseconds - (int)stopwatch.ElapsedMilliseconds;
            if (remainingMilliseconds <= 0)
                break;

            var remainingAttempts = attemptCount - attempt;
            var attemptMilliseconds = Math.Max(1, remainingMilliseconds / remainingAttempts);
            var candidate = TryDestroyRepairOnce(Math.Max(1, seriesCount), attemptMilliseconds, randomized: true);

            if (candidate != null &&
                candidate.Slots.Count > 0 &&
                candidate.Slots.Values.All(x => x.IsAssigned) &&
                candidate.currentEstimation >= currentEstimation - lossBound)
                return candidate;
        }

        return null;
    }

    /// <summary>
    /// Chain-relocate: серія A переїжджає у випадковий валідний домен,
    /// серія B (спільний викладач або група з A) стає на місце, яке A
    /// звільнила. Розширює окіл на двосерійні ходи, недосяжні для
    /// односерійних мутацій. Робота на клоні; повертає покращеного
    /// повного індивіда або null. Сам індивід не змінюється.
    /// </summary>
    /// <summary>
    /// Directed (турнірна) версія chain-relocate: скан багатьох комбінацій
    /// (серія A × домен × серія B) на оригіналі з self-restore, переможця
    /// застосовуємо до одного клону. Приймається найкраща ДЕЛЬТА, а не
    /// перше покращення — як у TryBestDomainMutation.
    /// </summary>
    public Individual? TryChainRelocate(int maxMilliseconds = 600, int maxTrials = 24)
    {
        var stopwatch = Stopwatch.StartNew();

        var seriesFirsts = FirstTrackers
            .Where(x => x.IsAssigned && x.IsFirstTrackerInSeries && x.SeriesId.HasValue && !x.IsLowDaysDanger)
            .GroupBy(x => x.SeriesId)
            .Select(g => g.First())
            .ToList();
        if (seriesFirsts.Count == 0)
            return null;
        // Випадковий вибір серій: pressure-сортування (найменш доступу —
        // першими) тут шкодить — затиснуті серії найгірші кандидати на
        // relocation. Random sampling дав +3890 у солід-тесті.
        Shuffle(_random, seriesFirsts);

        var before = currentEstimation;
        int? bestAId = null, bestBId = null;
        DomainValue bestADomain = null, bestVacancy = null;
        var bestScore = before;
        var trials = 0;

        {
            using var scanGuard = BeginScanVerifyGuard();

            foreach (var a in seriesFirsts)
            {
                if (trials >= maxTrials || stopwatch.ElapsedMilliseconds >= maxMilliseconds)
                    break;
                trials++;

                var aOriginal = CacheSeries(this, a.SeriesId!.Value);
                var aTrackers = aOriginal.Select(x => x.Tracker).ToList();
                foreach (var tracker in aTrackers)
                    SetSlotUnAssigned(tracker);

                var aDomains = a.AvailableDomains.ToList();
                Shuffle(_random, aDomains);
                if (aDomains.Count > 8)
                    aDomains = aDomains.Take(8).ToList();
                var vacancy = new DomainValue
                {
                    Date = aOriginal[0].Domain.Date,
                    PairNumber = aOriginal[0].Domain.PairNumber
                };
                var aTeacher = a.ScheduleSlot.GroupSubject.Teacher.Id;
                var aGroupIds = a.ScheduleSlot.GroupSubject.Groups.Select(g => g.Id).ToHashSet();

                foreach (var domain in aDomains)
                {
                    if (stopwatch.ElapsedMilliseconds >= maxMilliseconds)
                        break;
                    if (!ValidateAssignment(a, domain, GetAssignedSlots()))
                        continue;

                    SetSlotAssignedGenetic(a, domain);
                    if (!ApplySynchronizedDomainPatternGenetic(a, GetAssignedSlots()))
                    {
                        RestoreSeries(this, aOriginal);
                        continue;
                    }

                    // A-only варіант теж кандидат у переможці
                    var aOnlyScore = Estimate();
                    if (aOnlyScore > bestScore && Slots.Values.All(x => x.IsAssigned))
                    {
                        bestScore = aOnlyScore;
                        bestAId = a.SeriesId;
                        bestADomain = domain;
                        bestVacancy = vacancy;
                        bestBId = null;
                    }

                    var bCandidates = seriesFirsts
                        .Where(x => x.SeriesId != a.SeriesId)
                        .Where(x => x.ScheduleSlot.GroupSubject.Teacher.Id == aTeacher ||
                                    x.ScheduleSlot.GroupSubject.Groups.Any(g => aGroupIds.Contains(g.Id)))
                        .ToList();
                    Shuffle(_random, bCandidates);

                    foreach (var b in bCandidates.Take(2))
                    {
                        if (stopwatch.ElapsedMilliseconds >= maxMilliseconds)
                            break;

                        var bOriginal = CacheSeries(this, b.SeriesId!.Value);
                        if (ValidateAssignment(b, vacancy, GetAssignedSlots()))
                        {
                            SetSlotAssignedGenetic(b, vacancy);
                            if (ApplySynchronizedDomainPatternGenetic(b, GetAssignedSlots()))
                            {
                                var res = Estimate();
                                if (res > bestScore && Slots.Values.All(x => x.IsAssigned))
                                {
                                    bestScore = res;
                                    bestAId = a.SeriesId;
                                    bestADomain = domain;
                                    bestVacancy = vacancy;
                                    bestBId = b.SeriesId;
                                }
                            }
                        }
                        RestoreSeries(this, bOriginal);
                    }

                    RestoreSeries(this, aOriginal);
                }
            }
        }

        // Сеттл: скан лишив engine з неконсумованими переходами останнього
        // restore — клон-переможець успадкував би стале (stale) стан клітинок
        // і його Estimate-гейт відхилив би все (chainWins=0 у 20260830-230242).
        // Оригінал лишається в популяції — консистентний стан потрібен завжди.
        Estimate();

        if (bestAId == null)
            return null;

        // Відтворюємо переможну комбінацію на одному клоні
        var winner = CloneHelper.clone(this);
        winner.currentEstimation = before;
        if (!winner.isInit)
            winner.PreparePrivateGeneticCache();

        var wAFirst = winner.FirstTrackers.First(x => x.SeriesId == bestAId && x.IsFirstTrackerInSeries);
        var wAOriginal = CacheSeries(winner, bestAId.Value);
        foreach (var tracker in wAOriginal.Select(x => x.Tracker))
            winner.SetSlotUnAssigned(tracker);
        if (!winner.ValidateAssignment(wAFirst, bestADomain, winner.GetAssignedSlots()))
            return null;
        winner.SetSlotAssignedGenetic(wAFirst, bestADomain);
        if (!winner.ApplySynchronizedDomainPatternGenetic(wAFirst, winner.GetAssignedSlots()))
            return null;

        if (bestBId != null)
        {
            var wBFirst = winner.FirstTrackers.First(x => x.SeriesId == bestBId && x.IsFirstTrackerInSeries);
            var wBOriginal = CacheSeries(winner, bestBId.Value);
            foreach (var tracker in wBOriginal.Select(x => x.Tracker))
                winner.SetSlotUnAssigned(tracker);
            if (!winner.ValidateAssignment(wBFirst, bestVacancy, winner.GetAssignedSlots()))
                return null;
            winner.SetSlotAssignedGenetic(wBFirst, bestVacancy);
            if (!winner.ApplySynchronizedDomainPatternGenetic(wBFirst, winner.GetAssignedSlots()))
                return null;
        }

        var finalScore = winner.Estimate();
        if (finalScore <= before || !winner.Slots.Values.All(x => x.IsAssigned))
            return null;
        winner.currentEstimation = finalScore;
        return winner;
    }

    /// <summary>
    /// Легаси-режим (ChainDirected=false): 2 незалежні спроби з випадковим
    /// вибором серії і першим знайденим покращенням.
    /// </summary>
    public Individual? TryChainRelocateRandom(int maxMilliseconds = 600, int attempts = 2)
    {
        var stopwatch = Stopwatch.StartNew();
        Individual? best = null;
        var attemptCount = Math.Max(1, attempts);

        for (var attempt = 0; attempt < attemptCount; attempt++)
        {
            var remainingMilliseconds = maxMilliseconds - (int)stopwatch.ElapsedMilliseconds;
            if (remainingMilliseconds <= 0)
                break;

            var candidate = TryChainCore(remainingMilliseconds, 0, requireImprovement: true);
            if (candidate != null &&
                (best == null || candidate.currentEstimation > best.currentEstimation))
                best = candidate;
        }

        return best;
    }

    /// <summary>
    /// HOTSPOT-RELOCATE: перший ЦІЛЬОВИЙ op (усі інші — сліпі). Рушій повідомляє
    /// найгарячіші клітинки (|значення - baseline| через декомпозицію — generic,
    /// без знань про правила); op сканує серії цих клітинок (турнір, найкраща
    /// дельта, self-restore на оригіналі) і застосовує переможця до одного клону.
    /// </summary>
    public Individual? TryHotspotRelocate(int maxMilliseconds = 400, int maxDomainCandidates = 10)
    {
        var stopwatch = Stopwatch.StartNew();
        var hotspotGroups = _cheapEngine?.GetHotspots(8);
        if (hotspotGroups == null || hotspotGroups.Count == 0)
            return null;

        var before = currentEstimation;

        var candidateFirsts = new List<SlotTracker>();
        var seenSeries = new HashSet<int?>();
        foreach (var slots in hotspotGroups)
            foreach (var dto in slots)
            {
                if (!Slots.TryGetValue(dto, out var t))
                    continue;
                if (!t.IsAssigned || !t.IsFirstTrackerInSeries || t.SeriesId == null || t.IsLowDaysDanger)
                    continue;
                if (seenSeries.Add(t.SeriesId))
                    candidateFirsts.Add(t);
            }
        if (candidateFirsts.Count == 0)
            return null;
        Shuffle(_random, candidateFirsts);

        int? bestSeriesId = null;
        DomainValue bestDomain = null;
        var bestScore = before;

        {
            using var scanGuard = BeginScanVerifyGuard();

            foreach (var first in candidateFirsts)
            {
                if (stopwatch.ElapsedMilliseconds >= maxMilliseconds)
                    break;

                var seriesTrackers = first.ScheduleSlot.GroupSubject.ScheduleSlots
                    .Select(slot => Slots[slot])
                    .Where(t => t.SeriesId == first.SeriesId)
                    .OrderBy(t => t.ScheduleSlot.LessonNumber)
                    .ToList();
                var cacheDomains = seriesTrackers
                    .Select(t => new DomainValue { Date = t.ScheduleSlot.Date, PairNumber = t.ScheduleSlot.PairNumber })
                    .ToList();
                var freeTrackers = seriesTrackers.Where(t => !t.IsFirstTrackerInSeries).ToList();
                var aSlots = GetAssignedSlots();
                var currentDomain = new DomainValue
                {
                    Date = first.ScheduleSlot.Date,
                    PairNumber = first.ScheduleSlot.PairNumber
                };

                foreach (var domain in SelectCandidateDomains(first, currentDomain, maxDomainCandidates))
                {
                    if (stopwatch.ElapsedMilliseconds >= maxMilliseconds)
                        break;
                    if (!TryPlaceSeries(first, domain, freeTrackers, aSlots, out var res))
                    {
                        RestoreSeriesPlacement(seriesTrackers, cacheDomains);
                        continue;
                    }

                    var feasible = ForwardCheck(first, first.AssignStep);
                    if (feasible && res > bestScore)
                    {
                        bestScore = res;
                        bestSeriesId = first.SeriesId;
                        bestDomain = domain;
                    }

                    RestoreSeriesPlacement(seriesTrackers, cacheDomains);
                }
            }
        }

        if (bestSeriesId == null)
            return null;

        // відтворюємо переможця на одному клоні (контракт mutation-op)
        var winner = CloneHelper.clone(this);
        winner.currentEstimation = before;
        if (!winner.isInit)
            winner.PreparePrivateGeneticCache();

        var wFirst = winner.Slots.Values
            .First(t => t.SeriesId == bestSeriesId && t.IsFirstTrackerInSeries);
        var wSeriesTrackers = wFirst.ScheduleSlot.GroupSubject.ScheduleSlots
            .Select(slot => winner.Slots[slot])
            .Where(t => t.SeriesId == bestSeriesId)
            .OrderBy(t => t.ScheduleSlot.LessonNumber)
            .ToList();
        var wFree = wSeriesTrackers.Where(t => !t.IsFirstTrackerInSeries).ToList();

        if (!winner.TryPlaceSeries(wFirst, bestDomain, wFree, winner.GetAssignedSlots(), out _))
            return null;
        if (!winner.ForwardCheck(wFirst, wFirst.AssignStep))
            return null;

        var finalScore = winner.Estimate();
        if (finalScore <= before || !winner.Slots.Values.All(x => x.IsAssigned))
            return null;
        winner.currentEstimation = finalScore;
        return winner;
    }

    /// <summary>
    /// ГЕН-БЛОЧНИЙ HGT (видіння користувача): пересадка ЦІЛОГО блоку
    /// GroupSubject з донора. Кожна серія блока саджається на позицію донора
    /// (fallback — будь-який валідний домен: feasibility-repair конфліктів).
    /// Гібрид приймається ТІЛЬКИ якщо виживає лінію пулу
    /// (>= minAcceptableScore), інакше повний відкат; прийнятий гібрид далі
    /// перетравлюється власним локальним пошуком лінії. Це перенесення ГЕНІВ
    /// (структурного матеріалу), а не покращень — на відміну від
    /// зафальшивленого delta-replay.
    /// </summary>
    public bool TryTransplantBlockFrom(Individual donor, long gsId, int minAcceptableScore)
    {
        var before = currentEstimation;

        var donorSeries = donor.Slots.Values
            .Where(t => t.IsAssigned && t.SeriesId.HasValue &&
                        t.IsFirstTrackerInSeries &&
                        t.ScheduleSlot.GroupSubject.Id == gsId)
            .GroupBy(t => t.SeriesId!.Value)
            .ToList();
        if (donorSeries.Count == 0)
            return false;
        Shuffle(_random, donorSeries);

        var transplanted = new List<List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>>();
        var placed = 0;

        foreach (var seriesGroup in donorSeries)
        {
            var seriesId = seriesGroup.Key;
            var donorFirst = seriesGroup.First();

            var receiverTrackers = Slots.Values
                .Where(t => t.SeriesId == seriesId)
                .OrderBy(t => t.ScheduleSlot.LessonNumber)
                .ToList();
            if (receiverTrackers.Count == 0)
                continue;

            var original = CacheSeries(this, seriesId);
            foreach (var t in receiverTrackers)
                SetSlotUnAssigned(t);

            var anchor = receiverTrackers.FirstOrDefault(t => t.IsFirstTrackerInSeries) ?? receiverTrackers[0];
            var donorDomain = new DomainValue
            {
                Date = donorFirst.ScheduleSlot.Date,
                PairNumber = donorFirst.ScheduleSlot.PairNumber
            };

            var placedOk = false;
            if (ValidateAssignment(anchor, donorDomain, GetAssignedSlots()))
            {
                SetSlotAssignedGenetic(anchor, donorDomain);
                if (ApplySynchronizedDomainPatternGenetic(anchor, GetAssignedSlots()))
                    placedOk = true;
                else
                    foreach (var t in receiverTrackers.Where(x => x.IsAssigned))
                        SetSlotUnAssigned(t);
            }

            // feasibility-repair: конфлікт із контекстом отримувача —
            // серія їде в будь-який вільний валідний домен (без врахування скору)
            if (!placedOk)
            {
                var domains = anchor.AvailableDomains.ToList();
                Shuffle(_random, domains);
                foreach (var domain in domains)
                {
                    if (!ValidateAssignment(anchor, domain, GetAssignedSlots()))
                        continue;
                    SetSlotAssignedGenetic(anchor, domain);
                    if (ApplySynchronizedDomainPatternGenetic(anchor, GetAssignedSlots()))
                    {
                        placedOk = true;
                        break;
                    }
                    foreach (var t in receiverTrackers.Where(x => x.IsAssigned))
                        SetSlotUnAssigned(t);
                }
            }

            if (placedOk)
            {
                placed++;
                transplanted.Add(original);
            }
            else
            {
                RestoreSeries(this, original);
            }
        }

        if (placed == 0)
            return false;

        var res = Estimate();
        if (res >= minAcceptableScore && Slots.Values.All(x => x.IsAssigned))
        {
            currentEstimation = res;
            return true;
        }

        // гібрид не виживає лінію пулу — повний відкат трансплантата
        foreach (var original in transplanted)
            RestoreSeries(this, original);
        currentEstimation = before;
        return false;
    }

    /// <summary>
    /// ILS-збурення: до `moves` послідовних relocation серій (з
    /// синхронізованим патерном) з прийняттям кумулятивної втрати до
    /// lossBudget. Один хід = надто мілко (спуск повертається в той самий
    /// басейн); стек глибших ходів лишається обмеженим бюджетом.
    /// </summary>
    public Individual? TryChainPerturb(
        int maxMilliseconds = 600, int lossBudget = 3000, int moves = 1)
    {
        var stopwatch = Stopwatch.StartNew();
        var startScore = currentEstimation;
        var current = this;
        for (var move = 0; move < Math.Max(1, moves); move++)
        {
            var remainingMilliseconds = maxMilliseconds - (int)stopwatch.ElapsedMilliseconds;
            if (remainingMilliseconds <= 0)
                break;

            var next = current.TryChainCore(remainingMilliseconds, lossBudget, requireImprovement: false);
            if (next == null)
                break;

            // кумулятивний ліміт: відкидаємо хід, що вивів за бюджет
            if (next.currentEstimation < startScore - lossBudget)
                break;

            current = next;
        }

        return ReferenceEquals(current, this) ? null : current;
    }

    private Individual? TryChainCore(int maxMilliseconds, int lossBudget, bool requireImprovement)
    {
        var stopwatch = Stopwatch.StartNew();
        var candidate = CloneHelper.clone(this);
        candidate.currentEstimation = currentEstimation;
        var before = currentEstimation;
        if (!candidate.isInit)
            candidate.PreparePrivateGeneticCache();

        var seriesFirsts = candidate.FirstTrackers
            .Where(x => x.IsAssigned && x.IsFirstTrackerInSeries && x.SeriesId.HasValue && !x.IsLowDaysDanger)
            .GroupBy(x => x.SeriesId)
            .Select(g => g.First())
            .ToList();
        if (seriesFirsts.Count == 0)
            return null;

        var a = seriesFirsts[candidate._random.Next(seriesFirsts.Count)];
        var aTeacher = a.ScheduleSlot.GroupSubject.Teacher.Id;
        var aGroupIds = a.ScheduleSlot.GroupSubject.Groups.Select(g => g.Id).ToHashSet();

        var aOriginal = CacheSeries(candidate, a.SeriesId!.Value);
        var aTrackers = aOriginal.Select(x => x.Tracker).ToList();

        // Крок 1: знімаємо A і ставимо у випадковий валідний домен
        foreach (var tracker in aTrackers)
            candidate.SetSlotUnAssigned(tracker);
        var aDomains = a.AvailableDomains.ToList();
        Shuffle(candidate._random, aDomains);
        var aPlaced = false;
        foreach (var domain in aDomains)
        {
            if (stopwatch.ElapsedMilliseconds >= maxMilliseconds)
                break;
            if (!candidate.ValidateAssignment(a, domain, candidate.GetAssignedSlots()))
                continue;

            candidate.SetSlotAssignedGenetic(a, domain);
            if (candidate.ApplySynchronizedDomainPatternGenetic(a, candidate.GetAssignedSlots()))
            {
                aPlaced = true;
                break;
            }

            foreach (var tracker in aTrackers.Where(x => x.IsAssigned))
                candidate.SetSlotUnAssigned(tracker);
        }

        if (!aPlaced)
        {
            RestoreSeries(candidate, aOriginal);
            return null;
        }

        // Крок 2: серія B (спільний викладач або група) стає на звільнене
        // місце A (дата+пара першого слота), далі свій синхронізований патерн
        var vacancy = new DomainValue
        {
            Date = aOriginal[0].Domain.Date,
            PairNumber = aOriginal[0].Domain.PairNumber
        };
        var bCandidates = seriesFirsts
            .Where(x => x.SeriesId != a.SeriesId)
            .Where(x => x.ScheduleSlot.GroupSubject.Teacher.Id == aTeacher ||
                        x.ScheduleSlot.GroupSubject.Groups.Any(g => aGroupIds.Contains(g.Id)))
            .ToList();
        Shuffle(candidate._random, bCandidates);

        foreach (var b in bCandidates.Take(3))
        {
            if (stopwatch.ElapsedMilliseconds >= maxMilliseconds)
                break;

            var bOriginal = CacheSeries(candidate, b.SeriesId!.Value);
            var bTrackers = bOriginal.Select(x => x.Tracker).ToList();
            foreach (var tracker in bTrackers)
                candidate.SetSlotUnAssigned(tracker);

            var bPlaced = false;
            if (candidate.ValidateAssignment(b, vacancy, candidate.GetAssignedSlots()))
            {
                candidate.SetSlotAssignedGenetic(b, vacancy);
                if (candidate.ApplySynchronizedDomainPatternGenetic(b, candidate.GetAssignedSlots()))
                    bPlaced = true;
                else
                    foreach (var tracker in bTrackers.Where(x => x.IsAssigned))
                        candidate.SetSlotUnAssigned(tracker);
            }

            if (!bPlaced)
            {
                RestoreSeries(candidate, bOriginal);
                continue;
            }

            var res = candidate.Estimate();
            var acceptable = requireImprovement
                ? res > before
                : res >= before - lossBudget;
            if (acceptable && candidate.Slots.Values.All(x => x.IsAssigned))
            {
                candidate.currentEstimation = res;
                return candidate;
            }

            // B на місці A не дав покращення — відновлюємо B і пробуємо наступного
            RestoreSeries(candidate, bOriginal);
        }

        // perturb-режим: A-без-B теж прийнятний kick (менше збурення)
        if (!requireImprovement)
        {
            var resA = candidate.Estimate();
            if (resA >= before - lossBudget && candidate.Slots.Values.All(x => x.IsAssigned))
            {
                candidate.currentEstimation = resA;
                return candidate;
            }
        }

        // жоден B не дав покращення — повертаємо A на місце
        RestoreSeries(candidate, aOriginal);
        candidate.currentEstimation = before;
        return null;
    }

    private static List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)> CacheSeries(
        Individual individual, int seriesId)
    {
        return individual.Slots.Values
            .Where(t => t.SeriesId == seriesId)
            .OrderBy(t => t.ScheduleSlot.LessonNumber)
            .Select(t => (t, new DomainValue { Date = t.ScheduleSlot.Date, PairNumber = t.ScheduleSlot.PairNumber }, t.ScheduleSlot.Classroom))
            .ToList();
    }

    private static void RestoreSeries(
        Individual individual,
        List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)> original)
    {
        foreach (var (tracker, domain, classroom) in original)
        {
            if (tracker.IsAssigned)
                individual.SetSlotUnAssigned(tracker);
            tracker.ScheduleSlot.Classroom = classroom;
            individual.SetSlotAssignedGenetic(tracker, domain);
        }
    }

    /// <summary>
    /// Гард транзієнтних сканів: придкує VerifyAll cheap-двигуна на час
    /// застосувань/відкатів пробних станів (док. §7: верифікація транзитів
    /// перманентно вимикає правила → fallback-шторм).
    /// </summary>
    private ScanVerifyGuard? BeginScanVerifyGuard()
        => (_cheapEngine != null || _itcEvaluator != null) ? new ScanVerifyGuard(_cheapEngine, _itcEvaluator) : null;

    private sealed class ScanVerifyGuard : IDisposable
    {
        private readonly Services.CheapEval.CheapEvaluationEngine? _engine;
        private readonly Services.CheapEval.ItcIncrementalEvaluator? _itcEval;
        private bool _disposed;

        public ScanVerifyGuard(
            Services.CheapEval.CheapEvaluationEngine? engine,
            Services.CheapEval.ItcIncrementalEvaluator? itcEval)
        {
            _engine = engine;
            _itcEval = itcEval;
            _engine?.BeginTransientScan();
            _itcEval?.BeginTransientScan();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _engine?.EndTransientScan();
            _itcEval?.EndTransientScan();
        }
    }

    private static void Shuffle<T>(Random random, List<T> list)
    {
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }

    public Individual? TryTargetedDestroyRepair(
        IReadOnlyList<int> seriesIds,
        int maxMilliseconds = 600,
        bool randomized = true)
    {
        var stopwatch = Stopwatch.StartNew();
        var candidate = this.clone();

        var targetSeries = seriesIds
            .Distinct()
            .Select(seriesId => candidate.FirstTrackers.FirstOrDefault(
                x => x.SeriesId == seriesId && x.IsFirstTrackerInSeries))
            .Where(x => x != null)
            .Cast<SlotTracker>()
            .ToList();
        if (targetSeries.Count == 0)
            return null;

        {
            using var scanGuard = candidate.BeginScanVerifyGuard();

            foreach (var firstTracker in targetSeries)
            {
                if (stopwatch.ElapsedMilliseconds >= maxMilliseconds)
                    return null;

                var seriesTrackers = candidate.FirstTrackers
                    .Where(x => x.SeriesId == firstTracker.SeriesId)
                    .ToList();
                foreach (var tracker in seriesTrackers)
                    candidate.SetSlotUnAssigned(tracker);

                var assignedSlots = candidate.GetAssignedSlots();
                if (!candidate.TryAssignSeries(
                        firstTracker,
                        seriesTrackers,
                        assignedSlots,
                        stopwatch,
                        maxMilliseconds,
                        randomized))
                    return null;
            }
        }

        candidate.currentEstimation = candidate.Estimate();
        return candidate;
    }

    public Individual? TryExactSubNeighbourhood(
        IReadOnlyList<int> seriesIds,
        int maxMilliseconds = 1500,
        int maxNodes = 20000)
    {
        var stopwatch = Stopwatch.StartNew();
        var candidate = this.clone();

        var targets = seriesIds
            .Distinct()
            .Select(seriesId => candidate.FirstTrackers.FirstOrDefault(
                x => x.SeriesId == seriesId && x.IsFirstTrackerInSeries))
            .Where(x => x != null)
            .Cast<SlotTracker>()
            .OrderBy(x => x.AvailableDomains.Count)
            .ToList();
        if (targets.Count == 0)
            return null;

        var trackersByTarget = targets.ToDictionary(
            target => target,
            target => candidate.FirstTrackers
                .Where(x => x.SeriesId == target.SeriesId)
                .ToList());

        foreach (var target in targets)
        {
            foreach (var tracker in trackersByTarget[target])
                candidate.SetSlotUnAssigned(tracker);
        }

        Individual? best = null;
        var bestScore = int.MinValue;
        var nodes = 0;

        // Bounded exact DFS over the selected series only. The rest of the
        // schedule is fixed, so this is a CP-SAT-style sub-neighbourhood:
        // enumerate the small neighbourhood exactly, score complete
        // assignments, and keep the best.
        bool Search(int index)
        {
            if (stopwatch.ElapsedMilliseconds >= maxMilliseconds ||
                nodes >= maxNodes)
                return true;
            if (index >= targets.Count)
            {
                var score = candidate.Estimate();
                candidate.currentEstimation = score;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = candidate.clone();
                    best.currentEstimation = score;
                }
                return false;
            }

            var first = targets[index];
            var trackers = trackersByTarget[first];
            foreach (var domain in first.AvailableDomains.ToList())
            {
                if (stopwatch.ElapsedMilliseconds >= maxMilliseconds ||
                    nodes >= maxNodes)
                    return true;
                nodes++;

                var assigned = candidate.GetAssignedSlots();
                if (!candidate.ValidateAssignment(first, domain, assigned))
                    continue;

                candidate.SetSlotAssignedGenetic(first, domain);
                if (candidate.ApplySynchronizedDomainPatternGenetic(first, assigned))
                {
                    if (Search(index + 1))
                        return true;
                }

                foreach (var tracker in trackers.Where(x => x.IsAssigned))
                    candidate.SetSlotUnAssigned(tracker);
            }

            return false;
        }

        {
            using var scanGuard = candidate.BeginScanVerifyGuard();
            Search(0);
        }
        if (best != null && best._itcEvaluator != null)
            best.currentEstimation = best.Estimate();
        return best;
    }

    private Individual? TryDestroyRepairOnce(int seriesCount, int maxMilliseconds, bool randomized = false)
    {
        var stopwatch = Stopwatch.StartNew();
        var candidate = this.clone();
        // проміжні стани ремонту — транзієнтні; верифікація тільки після
        // таргетинг тут ШКОДИТЬ (20260831-045409): pressure-order знаходить
        // ЗАТИСКУВАНІ серії (найкращі кандидати на reshuffle), гарячі —
        // гарячі через структуру, repair їх просто повертає
        var pressuredSeries = candidate.FirstTrackers
            .Where(x => x.IsAssigned && x.SeriesId.HasValue)
            .OrderBy(x => x.AvailableDomains.Count)
            .ThenByDescending(x => x.ScheduleSlot.LessonSeriesLength)
            .Take(Math.Max(8, seriesCount * 8))
            .ToList();
        if (pressuredSeries.Count == 0)
            return null;

        var requestedSeriesCount = Math.Max(1, seriesCount);
        var anchor = pressuredSeries[candidate._random.Next(pressuredSeries.Count)];
        var anchorGroupIds = anchor.ScheduleSlot.GroupSubject.Groups
            .Select(group => group.Id)
            .ToHashSet();
        var relatedSeries = pressuredSeries
            .Where(x => x.SeriesId != anchor.SeriesId)
            .Where(x => x.ScheduleSlot.GroupSubject.Teacher.Id == anchor.ScheduleSlot.GroupSubject.Teacher.Id ||
                        x.ScheduleSlot.GroupSubject.Groups.Any(group => anchorGroupIds.Contains(group.Id)))
            .OrderBy(_ => candidate._random.Next())
            .ToList();
        var series = new[] { anchor }
            .Concat(relatedSeries)
            .Concat(pressuredSeries
                .Where(x => x.SeriesId != anchor.SeriesId &&
                            relatedSeries.All(related => related.SeriesId != x.SeriesId))
                .OrderBy(_ => candidate._random.Next()))
            .Take(requestedSeriesCount)
            .ToList();

        {
            using var scanGuard = candidate.BeginScanVerifyGuard();

            foreach (var firstTracker in series)
            {
                if (stopwatch.ElapsedMilliseconds >= maxMilliseconds)
                    return null;

                var seriesTrackers = candidate.FirstTrackers
                    .Where(x => x.SeriesId == firstTracker.SeriesId)
                    .ToList();
                foreach (var tracker in seriesTrackers)
                    candidate.SetSlotUnAssigned(tracker);

                var assignedSlots = candidate.GetAssignedSlots();
                if (!candidate.TryAssignSeries(firstTracker, seriesTrackers, assignedSlots, stopwatch, maxMilliseconds, randomized))
                    return null;
            }
        }

        candidate.currentEstimation = candidate.Estimate();
        return candidate;
    }

    private bool TryAssignSeries(
        SlotTracker firstTracker,
        List<SlotTracker> seriesTrackers,
        AssignedSlotsDTO assignedSlots,
        Stopwatch stopwatch,
        int maxMilliseconds,
        bool randomized = false)
    {
        var domains = firstTracker.AvailableDomains.ToList();
        if (randomized)
        {
            // перший валідний домен буде випадковим, а не першим за порядком
            // дат — так серія потрапляє в інший басейн
            Shuffle(_random, domains);
        }

        foreach (var domain in domains)
        {
            if (stopwatch.ElapsedMilliseconds >= maxMilliseconds)
                return false;

            if (!ValidateAssignment(firstTracker, domain, assignedSlots))
                continue;

            SetSlotAssignedGenetic(firstTracker, domain);
            if (ApplySynchronizedDomainPatternGenetic(firstTracker, assignedSlots))
                return true;

            foreach (var tracker in seriesTrackers.Where(x => x.IsAssigned))
                SetSlotUnAssigned(tracker);
        }

        return false;
    }
    
    #region Необхідні нам дефолтні методи
    
    /// <summary>
    /// Forward checking: оновлює домени для всіх незаповнених слотів, видаляючи кандидати,
    /// які вже не відповідають констрейнтам. Вилучені значення записуються в RejectedDomains для поточного кроку.
    /// </summary>
    /// <param name="assignedSlot">Слот, для якого зроблено останнє призначення.</param>
    /// <param name="currentStep">Поточний крок пошуку.</param>
    /// <returns>True, якщо для всіх слотів залишається хоча б один кандидат; інакше false.</returns>
    private bool ForwardCheck(SlotTracker assignedSlot, int currentStep)
    {
        var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            return ForwardCheckInner(assignedSlot, currentStep);
        }
        finally
        {
            TicksForwardCheck += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        }
    }

    private bool ForwardCheckInner(SlotTracker assignedSlot, int currentStep)
    {
        var changedSlots = assignedSlot.ScheduleSlot.GroupSubject.ScheduleSlots.Select(x => Slots[x]).Where(x => x.IsAssigned && x.AssignStep == currentStep).ToList();

        HashSet<SlotTracker> forwardSlots = new HashSet<SlotTracker>(teacherSlots[assignedSlot.ScheduleSlot.GroupSubject.Teacher.Id].Where(s => !s.IsAssigned && s.IsFirstTrackerInSeries));
        foreach (var grId in assignedSlot.ScheduleSlot.GroupSubject.Groups.Select(g => g.Id))
        foreach (var sl in groupsSlots[grId].Where(s => !s.IsAssigned && s.IsFirstTrackerInSeries))
            forwardSlots.Add(sl);

        foreach (var slot in forwardSlots)
        {
            // Зберігаємо поточний список доступних доменів.
            var originalDomains = new List<DomainValue>(slot.AvailableDomains);

            // Оновлюємо домени: залишаємо лише ті, що відповідають обмеженням.
            // Заміна посилання (а не мутація) — старий сет лишається спільним
            // для індивідуумів-сиблінгів, новий ексклюзивний для цього слота.
            slot.AvailableDomains = new SortedSet<DomainValue>(slot.AvailableDomains
                    .Where(candidate => Validators.ValidateAssignmentArc(slot, candidate, changedSlots)))
                ;
            slot.DomainsOwned = true;

            // Визначаємо, які доменні значення було вилучено.
            var removed = originalDomains.Except(slot.AvailableDomains).ToList();
            if (removed.Any())
            {
                slot.AddRejectedDomains(currentStep, removed);
                // slotsByStep[currentStep].Add(slot);
            }

            // Якщо домен став порожнім, повертаємо false.
            if (!slot.AvailableDomains.Any())
            {
                return false;
            }
        }
        return true;
    }
                
    /// <summary>
    /// Відміна призначення слоту. Оновлюємо кеші.
    /// </summary>
    /// <param name="slot"></param>
    private void SetSlotUnAssigned(SlotTracker slot)
    {
        var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            SetSlotUnAssignedInner(slot);
        }
        finally
        {
            TicksUnassign += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        }
    }

    private void SetSlotUnAssignedInner(SlotTracker slot)
    {
        var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        System.Threading.Interlocked.Increment(ref UnassignCalls);
        if (slot.IsAssigned)
        {
            if (assignedSlotsByTeacherDate.TryGetValue(slot.ScheduleSlot.GroupSubject.Teacher.Id, out var teacherDates))
            {
                foreach (var slots in teacherDates.Values)
                    slots.Remove(slot);
            }

            foreach (var group in slot.ScheduleSlot.GroupSubject.Groups)
            {
                if (!assignedSlotsByGroupDate.TryGetValue(group.Id, out var groupDates))
                    continue;

                foreach (var slots in groupDates.Values)
                    slots.Remove(slot);
            }
            TicksUnassignDicts += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
            var t1 = System.Diagnostics.Stopwatch.GetTimestamp();

            if (slot.ScheduleSlot.Classroom != null)
            {
                var cls = slot.ScheduleSlot.Classroom;
                var sDate = slot.ScheduleSlot.Date;
                var sPair = slot.ScheduleSlot.PairNumber;
                bool removed = false;
                if (assignedClassrooms.TryGetValue(sDate, out var byPair) &&
                    byPair.TryGetValue(sPair, out var byRoom))
                {
                    if (byRoom.TryGetValue(cls, out var stored) && ReferenceEquals(stored, slot.ScheduleSlot))
                    {
                        byRoom.Remove(cls);
                        removed = true;
                    }
                    else
                    {
                        ClassroomDTO? altKey = null;
                        foreach (var kv in byRoom)
                        {
                            if (ReferenceEquals(kv.Value, slot.ScheduleSlot))
                            {
                                altKey = kv.Key;
                                break;
                            }
                        }
                        if (altKey != null)
                        {
                            byRoom.Remove(altKey);
                            removed = true;
                        }
                    }
                    if (removed)
                    {
                        if (byRoom.Count == 0)
                            byPair.Remove(sPair);
                        if (byPair.Count == 0)
                            assignedClassrooms.Remove(sDate);
                    }
                }
                if (!removed && _itcEvaluator == null && assignedClassrooms.Count > 0)
                {
                    DateTime? emptyDate = null;
                    int emptyPair = -1;
                    foreach (var dateKv in assignedClassrooms)
                    {
                        foreach (var pairKv in dateKv.Value)
                        {
                            ClassroomDTO? staleKey = null;
                            foreach (var roomKv in pairKv.Value)
                            {
                                if (ReferenceEquals(roomKv.Value, slot.ScheduleSlot))
                                {
                                    staleKey = roomKv.Key;
                                    break;
                                }
                            }
                            if (staleKey != null)
                            {
                                pairKv.Value.Remove(staleKey);
                                if (pairKv.Value.Count == 0)
                                    emptyPair = pairKv.Key;
                                if (emptyPair >= 0)
                                {
                                    dateKv.Value.Remove(emptyPair);
                                    if (dateKv.Value.Count == 0)
                                        emptyDate = dateKv.Key;
                                }
                                removed = true;
                                break;
                            }
                        }
                        if (removed)
                            break;
                    }
                    if (emptyDate.HasValue)
                        assignedClassrooms.Remove(emptyDate.Value);
                }
            }

            // Очищаємо аудиторію
            slot.ScheduleSlot.Classroom = null;
            TicksUnassignClassrooms += System.Diagnostics.Stopwatch.GetTimestamp() - t1;
        }

        // FLAT-дзеркало: зняти біти з позиції, де вони були встановлені
        var t2 = System.Diagnostics.Stopwatch.GetTimestamp();
        if (flatBits is { Enabled: true })
            flatBits.NoteUnassigned(slot);

        slot.IsAssigned = false;
        if (slot.ItcEvaluator != null && slot.ItcClassIdx >= 0)
            slot.ItcEvaluator.NoteDirty(slot.ItcClassIdx);
        TicksUnassignMirror += System.Diagnostics.Stopwatch.GetTimestamp() - t2;

    }

    /// <summary>
    /// Перевірка призначення для слоту в контексті вже призначених слотів.
    /// </summary>
    /// <param name="slotTracker"></param>
    /// <param name="domain"></param>
    /// <param name="assignedSLots"></param>
    /// <returns></returns>
    private bool ValidateAssignment(SlotTracker slotTracker, DomainValue domain, IAssignedSlots assignedSLots)
    {
        var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            return ValidateAssignmentInner(slotTracker, domain, assignedSLots);
        }
        finally
        {
            TicksValidate += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        }
    }

    private bool ValidateAssignmentInner(SlotTracker slotTracker, DomainValue domain, IAssignedSlots assignedSLots)
    {
        slotTracker.SetDomainRaw(domain.Date, domain.PairNumber);

        var slotAdapter = GetAdapter(slotTracker.ScheduleSlot);

        // FLAT-фаза 1a: ТЕЛЕМЕТРІЯ — диференціал бітсет-відповіді (TRUE-стан)
        // проти словникової відповіді ( membérship × жива пара). НУЛЬ змін
        // поведінки: і бітсет, і словник обчислюються, порівнюються, лічильники.
        if (flatBits == null && Parameters.FlatIndex)
            EnsureFlat();
        if (flatBits is { Enabled: true })
        {
            System.Threading.Interlocked.Increment(ref Services.Calc.FlatBitsets.DiffChecks);
            var bitBusy = flatBits.TeacherBusyAt(slotTracker);
            var dictBusy = assignedSLots
                .GetSlotsByTeacherAndDate(slotTracker.ScheduleSlot.GroupSubject.Teacher.Id, slotTracker.ScheduleSlot.Date.Date)
                .Any(s => s.PairNumber == slotTracker.ScheduleSlot.PairNumber);
            if (bitBusy != dictBusy)
            {
                System.Threading.Interlocked.Increment(ref Services.Calc.FlatBitsets.DiffMismatch);
                if (DiffMismatchLog++ < 5)
                {
                    logger?.LogWarning("FLAT-DIFF: bit={Bit} dict={Dict} teacher={T} slot={D}/{P}",
                        bitBusy, dictBusy, slotTracker.ScheduleSlot.GroupSubject.Teacher.Id,
                        slotTracker.ScheduleSlot.Date.Date, slotTracker.ScheduleSlot.PairNumber);
                    // діагностика: ХТО сидить у словнику під цією датою?
                    foreach (var s in assignedSLots
                        .GetSlotsByTeacherAndDate(slotTracker.ScheduleSlot.GroupSubject.Teacher.Id, slotTracker.ScheduleSlot.Date.Date)
                        .Where(s => s.PairNumber == slotTracker.ScheduleSlot.PairNumber))
                    {
                        var st = Slots[s];
                        logger?.LogWarning("FLAT-DIFF-OFFENDER: assigned={A} liveDate={LD} livePair={LP} dictDate={DD} series={S} flatCode={FC}",
                            st.IsAssigned, st.ScheduleSlot.Date.Date, st.ScheduleSlot.PairNumber,
                            slotTracker.ScheduleSlot.Date.Date, st.SeriesId, st.FlatCode);
                    }
                }
            }
        }

        // FLAT-фаза 1b: PRECHECK — вільна позиція (вчитель вільний + усі групи
        // вільні) ⇒ StandartValidation гарантовано true (вчителева перевірка —
        // чиста екзистенція; групова — цикл по порожній множині). Кожен 64-й
        // вільний кейс все одно прогоняє StandartValidation (shadow: ловить
        // гіпотетичну розбіжність і вимикає precheck). Зайняті кейси (вчитель
        // біт стоїть) — exact, але для безпеки падають у повний шлях
        // (підгрупові винятки в групах все одно вимагають повного прогону).
        var skipStandart = false;
        if (flatBits is { Enabled: true } && Parameters.FlatIndexPrecheck)
        {
            var teacherBusy = flatBits.TeacherBusyAt(slotTracker);
            if (teacherBusy)
            {
                System.Threading.Interlocked.Increment(ref Services.Calc.FlatBitsets.PrecheckTeacherBusy);
                skipStandart = false; // повний шлях (exact безпечно)
            }
            else if (!flatBits.AnyGroupBusyAt(slotTracker))
            {
                // вільно: StandartValidation гарантовано true — пропустити,
                // крім кожного 64-го (shadow-прогін для моніторингу)
                if (System.Threading.Interlocked.Increment(ref FlatShadowTick) % 64 == 0)
                {
                    if (!Validators.StandartValidation(slotAdapter, assignedSLots))
                    {
                        System.Threading.Interlocked.Increment(ref Services.Calc.FlatBitsets.ShadowFailed);
                        logger?.LogWarning("FLAT-SHADOW-FAIL: precheck сказав 'вільно', StandartValidation відхилив — precheck вимкнено");
                        flatBits.Disable("shadow-fail");
                    }
                    else
                        System.Threading.Interlocked.Increment(ref Services.Calc.FlatBitsets.PrecheckShadowOk);
                }
                else
                {
                    skipStandart = true;
                    System.Threading.Interlocked.Increment(ref Services.Calc.FlatBitsets.PrecheckSkipped);
                }
            }
            else
                System.Threading.Interlocked.Increment(ref Services.Calc.FlatBitsets.PrecheckGroupBusy);
        }

        var standartValidation = !skipStandart && Validators.StandartValidation(slotAdapter, assignedSLots);
        if (!standartValidation)
            return false;

        // // Перевірка на аудиторії, якщо алгоритм має враховувати їх
        // if (!ignoreClassrooms && !slotTracker.ScheduleSlot.GroupSubject.Subject.NoClassroom)
        // {
        //     var classroomValidation = ValidateAndSelectClassroom(slotTracker.ScheduleSlot, domain, assignedSLots);
        //     if (!classroomValidation)
        //         return false;
        // }

        foreach (var validator in UserFunctions.SlotValidators)
        {
            var userValidation = validator.Validate(slotAdapter, assignedSLots);
            if (!userValidation)
                return false;
        }

        return true;
    }
    
    /// <summary>
    /// Отримання адаптера слоту за слотом.
    /// </summary>
    /// <param name="slot">Слот, для якого потрібно отримати адаптер.</param>
    /// <returns>Адаптер слоту.</returns>
    /// <exception cref="KeyNotFoundException">Виникає, якщо адаптер для слоту не знайдено.</exception>
    public IScheduleSlot GetAdapter(ScheduleSlotDTO slot)
    {
        return slot;
    }
    
    /// <summary>
    /// Отримання списку призначених слотів.
    /// </summary>
    /// <returns></returns>
    private AssignedSlotsDTO GetAssignedSlots()
    {

        var res = new AssignedSlotsDTO(
            slotFactory: () => Slots.Values.Where(s => s.IsAssigned).Select(s => s.ScheduleSlot),
            slotsByTeacherFactory: getAssignedByTeacher,
            slotsByGroupFactory: getAssignedByGroup,
            slotsByTeacherAndDateFactory: getAssignedByTeacherAndDate,
            slotsByGroupAndDateFactory: getAssignedByGroupAndDate
        );

        return res;
    }
    private IEnumerable<IScheduleSlot> getAssignedByGroupAndDate(long groupId, DateTime date)
    {
        IEnumerable<IScheduleSlot> res = assignedSlotsByGroupDate.ContainsKey(groupId) && assignedSlotsByGroupDate[groupId].ContainsKey(date)
            ? assignedSlotsByGroupDate[groupId][date].Select(s => s.ScheduleSlot)
            : new List<IScheduleSlot>();
        return res;
    }
    private IEnumerable<IScheduleSlot> getAssignedByTeacherAndDate(long teacherId, DateTime date)
    {
        IEnumerable<IScheduleSlot> res = assignedSlotsByTeacherDate.ContainsKey(teacherId) && assignedSlotsByTeacherDate[teacherId].ContainsKey(date)
            ? assignedSlotsByTeacherDate[teacherId][date].Select(s => s.ScheduleSlot)
            : new List<IScheduleSlot>();
        return res;
    }
    private IEnumerable<IScheduleSlot> getAssignedByGroup(long groupId)
    {
        IEnumerable<IScheduleSlot> res2 = assignedSlotsByGroupDate.ContainsKey(groupId)
            ? assignedSlotsByGroupDate[groupId].Values.SelectMany(x => x.Select(s => s.ScheduleSlot as IScheduleSlot))
            : new List<IScheduleSlot>();
        return res2;
    }
    private IEnumerable<IScheduleSlot> getAssignedByTeacher(long teacherId)
    {
        List<IScheduleSlot> res2 = assignedSlotsByTeacherDate.ContainsKey(teacherId)
            ? assignedSlotsByTeacherDate[teacherId].Values.SelectMany(x => x.Select(s => s.ScheduleSlot as IScheduleSlot)).ToList()
            : new List<IScheduleSlot>();
        return res2;
    }

    // ── OP:13 Simultaneous Multi-Class Cluster Ruin-and-Repair ───────────────

    private SlotValueHeatTable? GetSlotValueHeatTableForRuin()
    {
        if (_cheapEngine != null ||
            Root == null ||
            UserFunctions?.SlotValueEstimations is not { Count: > 0 })
        {
            return null;
        }
        return s_slotValueHeatCache.GetValue(Root, _ => BuildSlotValueHeatTable());
    }

    /// <summary>
    /// Fast read-only topology probe for ContextualMetaController: estimates the
    /// fraction of active movable series with D0 free exits vs D>=2 locked cliques.
    /// </summary>
    internal (double D0Frac, double D2Frac) SampleTopologyContext(int sampleCount = 16)
    {
        if (!isInit)
            PreparePrivateGeneticCache();
        EnsureConflictIndexes();

        var movable = new List<SlotTracker>();
        foreach (var ft in FirstTrackers)
        {
            if (ft.IsAssigned && ft.SeriesId.HasValue && ft.AvailableDomains.Count > 1)
                movable.Add(ft);
        }
        if (movable.Count == 0)
            return (0.0, 0.0);

        var cache = new LocalQueryCache();
        cache.Reset(this);
        var blockerBuf = new List<SlotTracker>(4);

        var target = Math.Min(Math.Max(1, sampleCount), movable.Count);
        var step = Math.Max(1, movable.Count / target);
        var checkedSeries = 0;
        var d0Series = 0;
        var d2Series = 0;

        for (var i = 0; i < movable.Count && checkedSeries < target; i += step)
        {
            var ft = movable[i];
            checkedSeries++;
            var curDate = ft.ScheduleSlot.Date.Date;
            var curPair = ft.ScheduleSlot.PairNumber;

            var doms = ft.AvailableDomains;
            var domStep = Math.Max(1, doms.Count / 8);
            var hasD0 = false;
            var allD2 = true;
            var probedDoms = 0;

            var dIdx = 0;
            foreach (var dom in doms)
            {
                if (probedDoms >= 8)
                    break;
                if ((dIdx++ % domStep) != 0)
                    continue;
                if (dom.Date.Date == curDate && dom.PairNumber == curPair)
                    continue;
                probedDoms++;
                LocalConflictQueries.FindBlockersForDomain(this, ft, dom, maxBlockers: 2, blockerBuf, cache: cache);
                if (blockerBuf.Count == 0)
                {
                    hasD0 = true;
                    allD2 = false;
                    break;
                }
                if (blockerBuf.Count < 2)
                    allD2 = false;
            }

            if (hasD0)
                d0Series++;
            else if (probedDoms > 0 && allD2)
                d2Series++;
        }

        if (checkedSeries == 0)
            return (0.0, 0.0);
        return (d0Series / (double)checkedSeries, d2Series / (double)checkedSeries);
    }

    /// <summary>
    /// OP:13: Simultaneously unassigns a connected 2..16-series cluster and repairs
    /// all removed series together using MRV / randomized / regret orderings in-place
    /// (zero clones on miss, exact rollback, single clone on accepted candidate).
    /// </summary>
    internal Individual? TryClusterRuinRepair(
        int minClasses = 3,
        int maxClasses = 7,
        int attempts = 2,
        int candCap = 32,
        int familyOverride = -1,
        OnlineSeriesMemory? seriesMemory = null,
        int acceptFloor = int.MinValue,
        ConflictMemory? cbs = null,
        bool mutateInPlace = false,
        bool leanPool = false,
        int budgetMs = 0)
    {
        if (!isInit)
            PreparePrivateGeneticCache();
        EnsureConflictIndexes();

        var movable = new List<SlotTracker>(FirstTrackers.Count);
        Dictionary<long, List<SlotTracker>>? byDiscipline = null;
        foreach (var ft in FirstTrackers)
        {
            if (!ft.IsAssigned || !ft.SeriesId.HasValue || ft.AvailableDomains.Count <= 1)
                continue;
            movable.Add(ft);
            var discId = ft.ScheduleSlot.GroupSubject.Subject?.DisciplineId ?? 0;
            if (discId > 0)
            {
                byDiscipline ??= new Dictionary<long, List<SlotTracker>>();
                if (!byDiscipline.TryGetValue(discId, out var list))
                    byDiscipline[discId] = list = new List<SlotTracker>(4);
                list.Add(ft);
            }
        }
        if (movable.Count < 2)
            return null;

        var before = currentEstimation == int.MinValue ? Estimate() : currentEstimation;
        var allowBarrier = acceptFloor > int.MinValue && acceptFloor < before;
        var slotValTable = GetSlotValueHeatTableForRuin();
        var cache = new LocalQueryCache();
        cache.Reset(this);
        var blockerBuf = new List<SlotTracker>(16);

        // Фаза 1B: чи вдалась перевставка кластера взагалі (окремо від «хід прийнято»):
        // голова P_feas вчиться саме на допустимості, а не на виграші за оцінкою.
        var clusterReinserted = false;
        var bestAfter = int.MinValue;
        var bestStrictWin = false;
        var bestNeutralWin = false;
        var bestBarrierAfter = int.MinValue;
        List<SlotTracker>? bestTouched = null;
        List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>? bestOrig = null;
        List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>? bestApplied = null;
        var loK = Math.Clamp(minClasses, 2, 12);
        var hiK = Math.Clamp(maxClasses, loK, 24);
        var cap = Math.Clamp(candCap, 8, 128);

        // Фаза 1B: OP:13 через онлайн JEV-JEPA. Кластер обирається оцінкою P_feas * JEV по
        // латентних сусідах гарячих серій замість випадкового якоря; сам ремонт, відкат і всі
        // інваріанти лишаються тими самими. Прапорець off → BuildRuinCluster як і раніше.
        var jepaProposal = default(Diagnostics.OnlineRuinJepaAcaTime.Proposal);
        List<SlotTracker>? jepaCluster = null;
        List<(int SeriesIdx, long Regret)>? jepaHot = null;
        if (Diagnostics.OnlineRuinJepaAcaTime.Enabled)
        {
            EnsureAcaTimeJepaIndex();
            if (Diagnostics.OnlineRuinJepaAcaTime.Warm)
            {
                jepaHot = BuildAcaTimeHotSeries(movable, slotValTable, seriesMemory, cbs, 32);
                if (jepaHot.Count >= 2)
                {
                    var poolIdx = new int[movable.Count];
                    var poolN = 0;
                    foreach (var ft in movable)
                    {
                        int idx = Diagnostics.OnlineRuinJepaAcaTime.IndexOf(ft.ScheduleSlot.GroupSubject.Id);
                        if (idx >= 0) poolIdx[poolN++] = idx;
                    }
                    // Фаза 2A: гібридний пул — 6 структурних кандидатів із сімейств
                    // BuildRuinCluster (domain-blockers, same-day hub, shared-resource BFS,
                    // discipline cohort) плюс 12–16 латентних kNN. При avgPFeas ≈ 0.99 модель
                    // ранжує їх за передбаченим покращенням, а не за допустимістю, тож сам
                    // обирає баланс між «структурним» і «латентним» на кожному знімку.
                    var structural = new List<int[]>(6);
                    // 2C-fix2: у мета-блоці AcaTime Arm 1 (25 мс) гібридний пул урізається до
                    // 2 структурних + 4 латентних кандидатів: 6 × BuildRuinCluster із повним
                    // сортуванням slotValTable коштували 168 мс на блок (заміряно на 9e0a3d9).
                    ReadOnlySpan<int> structFamilies = leanPool
                        ? new ReadOnlySpan<int>(new[] { 0, 2 })
                        : new ReadOnlySpan<int>(new[] { 0, 1, 2, 4, 0, 2 });
                    for (int si = 0; si < structFamilies.Length; si++)
                    {
                        int fam = structFamilies[si];
                        int k = loK >= hiK
                            ? loK
                            : (si % 2 == 0 ? loK : Math.Min(hiK, (loK + hiK + 1) / 2));
                        var cand = BuildRuinCluster(
                            fam, k, slotValTable, cache, blockerBuf, seriesMemory, movable, byDiscipline, cbs);
                        if (cand.Count < 2)
                            continue;
                        var idxArr = new int[cand.Count];
                        int n = 0;
                        foreach (var t in cand)
                        {
                            int ci = Diagnostics.OnlineRuinJepaAcaTime.IndexOf(t.ScheduleSlot.GroupSubject.Id);
                            if (ci >= 0) idxArr[n++] = ci;
                        }
                        if (n < 2)
                            continue;
                        structural.Add(n == idxArr.Length ? idxArr : idxArr[..n]);
                    }
                    // 2C: якщо модель переобрала латентні кластери (на знімку A вони гірші за
                    // структурні), дублюємо структурні кандидати — argmax сам повертає баланс.
                    if (Diagnostics.OnlineRuinJepaAcaTime.JepaLatentOverweight && structural.Count > 0)
                    {
                        int n0 = structural.Count;
                        for (int rep = 0; rep < n0; rep++)
                            structural.Add(structural[rep]);
                    }
                    jepaProposal = Diagnostics.OnlineRuinJepaAcaTime.SelectCluster(
                        jepaHot, new ReadOnlySpan<int>(poolIdx, 0, poolN), hiK, _random,
                        iteration: int.MinValue, structural: structural,
                        maxCandidates: leanPool ? 4 : 0);
                    if (jepaProposal.Throttled)
                        return null;
                    if (jepaProposal.Valid && jepaProposal.Cluster != null && jepaProposal.Cluster.Length >= 2)
                    {
                        var byGs = new Dictionary<long, SlotTracker>(movable.Count);
                        foreach (var ft in movable)
                            byGs[ft.ScheduleSlot.GroupSubject.Id] = ft;
                        jepaCluster = new List<SlotTracker>(jepaProposal.Cluster.Length);
                        var picked = new HashSet<SlotTracker>();
                        foreach (int idx in jepaProposal.Cluster)
                        {
                            long gsId = Diagnostics.OnlineRuinJepaAcaTime.SeriesIdAt(idx);
                            if (gsId == 0 || !byGs.TryGetValue(gsId, out var ft)) continue;
                            if (picked.Add(ft)) jepaCluster.Add(ft);
                        }
                        if (jepaCluster.Count < 2) jepaCluster = null;
                        else Diagnostics.OnlineRuinJepaAcaTime.NoteExec();
                    }
                }
            }
        }

        void RecordClusterTrial(
            int after,
            List<SlotTracker> touched,
            List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)> trialOrig)
        {
            if (!HasClusterTrackerMoved(touched, trialOrig))
                return;

            if (after > before && after > bestAfter)
            {
                bestStrictWin = true;
                bestNeutralWin = false;
                bestAfter = after;
                bestTouched = touched;
                bestOrig = trialOrig;
                bestApplied = CaptureTouchedSnapshot(touched);
            }
            else if (after == before && !bestStrictWin && !bestNeutralWin)
            {
                bestNeutralWin = true;
                bestAfter = Math.Max(bestAfter, after);
                bestTouched = touched;
                bestOrig = trialOrig;
                bestApplied = CaptureTouchedSnapshot(touched);
            }
            else if (allowBarrier &&
                     !bestStrictWin &&
                     !bestNeutralWin &&
                     after >= acceptFloor &&
                     after < before &&
                     after > bestBarrierAfter)
            {
                bestBarrierAfter = after;
                bestTouched = touched;
                bestOrig = trialOrig;
                bestApplied = CaptureTouchedSnapshot(touched);
            }
        }

        // ScanVerifyGuard MUST be disposed before cloning the winning candidate.
        {
            using var scanGuard = BeginScanVerifyGuard();
            // 2C-fix2: жорсткий бюджет виклику (мета-блок AcaTime Arm 1 = 25 мс). Перевіряємо
            // перед кожним наступним attempt, тож жоден блок не розтягується на 168 мс.
            var ruinSw = budgetMs > 0 ? System.Diagnostics.Stopwatch.StartNew() : null;

            for (var attempt = 0; attempt < Math.Max(1, attempts); attempt++)
            {
                if (ruinSw != null && attempt > 0 && ruinSw.ElapsedMilliseconds >= budgetMs)
                    break;
                var family = familyOverride >= 0
                    ? (familyOverride <= 4 ? familyOverride : familyOverride % 5)
                    : _random.Next(4);
                var targetK = loK >= hiK ? loK : _random.Next(loK, hiK + 1);
                var ruinSeries = jepaCluster ?? BuildRuinCluster(
                    family, targetK, slotValTable, cache, blockerBuf, seriesMemory, movable, byDiscipline, cbs);
                if (ruinSeries.Count < 2)
                    continue;

                var touched = CollectTouchedTrackersForCluster(ruinSeries);
                var trialOrig = CaptureTouchedSnapshot(touched);
                var trialOrigEval = CaptureEvalStatesForTrackers(touched);
                var origDomainBySeries = new Dictionary<SlotTracker, (DateTime Date, int Pair)>(ruinSeries.Count);
                foreach (var f in ruinSeries)
                    origDomainBySeries[f] = (f.ScheduleSlot.Date.Date, f.ScheduleSlot.PairNumber);

                try
                {
                    var numPasses = _cheapEngine != null ? 3 : 2;
                    for (var pass = 0; pass < numPasses; pass++)
                    {
                        if (pass > 0)
                            RestoreTouchedSnapshotAndEval(touched, trialOrig, trialOrigEval);

                        var order = new List<SlotTracker>(ruinSeries);
                        if (pass == 0)
                        {
                            Shuffle(_random, order);
                            order.Sort((a, b) => a.AvailableDomains.Count.CompareTo(b.AvailableDomains.Count));
                        }
                        else if (pass == 1)
                        {
                            Shuffle(_random, order);
                        }
                        else
                        {
                            order = order
                                .OrderByDescending(f => EstimateSeriesRegret(f, slotValTable))
                                .ThenBy(f => f.AvailableDomains.Count)
                                .ToList();
                        }

                        foreach (var f in order)
                            UnassignSeries(f);

                        var ok = true;
                        for (var idx = 0; idx < order.Count; idx++)
                        {
                            var f = order[idx];
                            origDomainBySeries.TryGetValue(f, out var origDom);
                            if (!TryPlaceSeriesInClusterRepair(
                                    f, cap, slotValTable, cache,
                                    deprioritizeOrig: (pass > 0 || idx == 0), origDom, cbs))
                            {
                                ok = false;
                                break;
                            }
                        }

                        if (!ok)
                            continue;

                        clusterReinserted = true;
                        RecordClusterTrial(Estimate(), touched, trialOrig);
                    }

                    if (family == 4 && ruinSeries.Count >= 3)
                    {
                        var cohortOrder = new List<SlotTracker>(ruinSeries);
                        Shuffle(_random, cohortOrder);
                        cohortOrder.Sort((a, b) => a.AvailableDomains.Count.CompareTo(b.AvailableDomains.Count));
                        var anchor = cohortOrder[0];
                        origDomainBySeries.TryGetValue(anchor, out var anchorOrig);
                        var anchorCandidates = SelectCohortAnchorDomains(anchor, anchorOrig, slotValTable, cbs, maxAnchors: 4);

                        foreach (var anchorDom in anchorCandidates)
                        {
                            RestoreTouchedSnapshotAndEval(touched, trialOrig, trialOrigEval);
                            foreach (var f in cohortOrder)
                                UnassignSeries(f);

                            if (!TryPlaceSeriesForEvictChain(anchor, anchorDom))
                            {
                                UnassignSeries(anchor);
                                continue;
                            }

                            var alignDow = anchorDom.Date.DayOfWeek;
                            var alignPair = anchorDom.PairNumber;
                            var ok = true;
                            for (var idx = 1; idx < cohortOrder.Count; idx++)
                            {
                                var f = cohortOrder[idx];
                                origDomainBySeries.TryGetValue(f, out var origDom);
                                if (!TryPlaceSeriesInClusterRepair(
                                        f, cap, slotValTable, cache,
                                        deprioritizeOrig: false, origDom, cbs, alignDow, alignPair))
                                {
                                    ok = false;
                                    break;
                                }
                            }

                            if (ok)
                                RecordClusterTrial(Estimate(), touched, trialOrig);
                        }
                    }
                }
                finally
                {
                    RestoreTouchedSnapshotAndEval(touched, trialOrig, trialOrigEval);
                    currentEstimation = before;
                }
            }
        }

        if (bestStrictWin)
        {
            NotifySeriesMemoryCommit(seriesMemory, bestTouched);
            if (cbs != null && bestTouched != null)
            {
                var seenGs = new HashSet<long>();
                foreach (var t in bestTouched)
                {
                    var gsId = t.ScheduleSlot.GroupSubject.Id;
                    if (seenGs.Add(gsId))
                        cbs.RecordImprovement(gsId);
                }
            }
        }

        // Фаза 1B: результат OP:13 → P_feas/JEPA-голови (і вікно P_useful для авто-тротлінгу),
        // плюс пари «якір → член кластера» для coupling-моделі.
        if (jepaProposal.Valid && jepaCluster != null)
        {
            var accepted = bestStrictWin || bestNeutralWin;
            if (accepted && Diagnostics.OnlineRuinJepaAcaTime.Enabled)
            {
                int links = 0;
                int anchorIdx = jepaProposal.Anchor;
                long anchorId = Diagnostics.OnlineRuinJepaAcaTime.SeriesIdAt(anchorIdx);
                foreach (var ft in jepaCluster)
                {
                    if (links++ >= 8) break;
                    Diagnostics.OnlineRuinJepaAcaTime.RecordPair(
                        anchorId, ft.ScheduleSlot.GroupSubject.Id);
                }
            }
            var hotAfter = jepaHot != null
                ? BuildAcaTimeHotSeries(movable, slotValTable, seriesMemory, cbs, 32)
                : jepaHot;
            Diagnostics.OnlineRuinJepaAcaTime.OnOutcome(
                jepaProposal,
                hotAfter ?? jepaHot!,
                reinsertOk: clusterReinserted || bestTouched != null,
                accepted: accepted,
                before,
                bestAfter == int.MinValue ? before : bestAfter);
        }

        return CommitBestTouchedSnapshot(before, bestTouched, bestOrig, bestApplied, mutateInPlace);
    }

    /// <summary>
    /// Щільна індексація серій GroupSubject.Id → idx і 6 статичних ознак серії для
    /// <see cref="Diagnostics.OnlineRuinJepaAcaTime"/>. Будується один раз на прогін (OP:13
    /// під <c>AcaTimeJepaRuinEnabled</c>), поза гарячим шляхом.
    /// </summary>
    private void EnsureAcaTimeJepaIndex()
    {
        if (Diagnostics.OnlineRuinJepaAcaTime.Initialized)
            return;
        var ids = new List<long>(FirstTrackers.Count);
        var feats = new List<float>(FirstTrackers.Count * 6);
        var seen = new HashSet<long>();
        foreach (var ft in FirstTrackers)
        {
            long gsId = ft.ScheduleSlot.GroupSubject?.Id ?? 0;
            if (gsId == 0 || !seen.Add(gsId))
                continue;
            var series = SeriesOf(ft);
            var teacherId = ft.ScheduleSlot.GroupSubject?.Teacher?.Id ?? 0;
            long teacherSlots = 0;
            if (teacherId != 0 && assignedSlotsByTeacherDate.TryGetValue(teacherId, out var tDates))
                foreach (var set in tDates.Values) teacherSlots += set.Count;
            long groupSlots = 0;
            var groups = ft.ScheduleSlot.GroupSubject?.Groups;
            if (groups != null)
            {
                foreach (var grp in groups)
                {
                    if (ConflictTopologyAnalyzer.IsSyntheticOwnGroup(grp))
                        continue;
                    if (assignedSlotsByGroupDate.TryGetValue(grp.Id, out var gDates))
                        foreach (var set in gDates.Values) groupSlots += set.Count;
                }
            }
            ids.Add(gsId);
            feats.Add((float)Math.Log(1.0 + ft.AvailableDomains.Count));   // вільний час
            feats.Add(series.Count);                                        // паралельні заняття
            feats.Add((float)Math.Log(1.0 + teacherSlots));                 // тиск викладача
            feats.Add((float)Math.Log(1.0 + groupSlots));                   // тиск групи
            feats.Add(ft.IsAssigned && ft.ScheduleSlot.Classroom != null ? 1f : 0f); // чи має кімнату
            feats.Add((float)Math.Log(1.0 + ft.RejectedDomains.Count));      // історія відмов
        }
        if (ids.Count == 0)
            return;
        Diagnostics.OnlineRuinJepaAcaTime.EnsureInit(ids.ToArray(), feats.ToArray(), 6);
    }

    /// <summary>
    /// Гарячі серії для конфліктного стану Z_s: найбільший regret (найдалі від власного
    /// найкращого слота), з повагою до cooldown серійної пам'яті та до heat із ConflictMemory.
    /// </summary>
    private List<(int SeriesIdx, long Regret)> BuildAcaTimeHotSeries(
        List<SlotTracker> movable,
        SlotValueHeatTable? slotValTable,
        OnlineSeriesMemory? seriesMemory,
        ConflictMemory? cbs,
        int take)
    {
        var hot = new List<(int SeriesIdx, long Regret)>(movable.Count);
        // Без таблиці цінності слотів (малий/синтетичний розклад) «гарячість» — це дефіцит
        // вільного часу: більш затиснута серія важливіша для Z_s, і reg > 0 завжди.
        int maxDomains = 1;
        if (slotValTable == null)
            foreach (var ft in movable)
                maxDomains = Math.Max(maxDomains, ft.AvailableDomains.Count);
        foreach (var ft in movable)
        {
            if (seriesMemory != null && seriesMemory.IsCooledDown(SeriesMemKey(ft)))
                continue;
            int idx = Diagnostics.OnlineRuinJepaAcaTime.IndexOf(ft.ScheduleSlot.GroupSubject.Id);
            if (idx < 0)
                continue;
            var reg = slotValTable != null
                ? EstimateSeriesRegret(ft, slotValTable)
                : 1.0 + (maxDomains - ft.AvailableDomains.Count);
            if (cbs != null)
                reg += 50.0 * cbs.GetClassHeat(ft.ScheduleSlot.GroupSubject.Id);
            if (reg <= 1e-6)
                continue;
            hot.Add((idx, reg > 1e9 ? 1_000_000_000L : (long)reg));
        }
        hot.Sort((a, b) => b.Regret.CompareTo(a.Regret));
        if (hot.Count > take)
            hot.RemoveRange(take, hot.Count - take);
        return hot;
    }

    private List<DomainValue> SelectCohortAnchorDomains(
        SlotTracker anchor,
        (DateTime Date, int Pair) origDom,
        SlotValueHeatTable? slotValTable,
        ConflictMemory? cbs,
        int maxAnchors)
    {
        var doms = new List<DomainValue>(anchor.AvailableDomains.Count);
        var gsId = anchor.ScheduleSlot.GroupSubject.Id;
        foreach (var dom in anchor.AvailableDomains)
        {
            if (dom.Date.Date == origDom.Date && dom.PairNumber == origDom.Pair)
                continue;
            doms.Add(dom);
        }
        if (doms.Count == 0)
            return doms;

        doms = doms
            .OrderByDescending(d =>
            {
                var sc = 0.0;
                if (slotValTable != null &&
                    slotValTable.DomainScore.TryGetValue((gsId, d.Date.Date, d.PairNumber), out var s))
                    sc += s * slotValTable.ScaleFactor;
                if (cbs != null)
                    sc -= 15.0 * cbs.GetAssignmentHeat(gsId, d.Date.Date, d.PairNumber);
                return sc + _random.NextDouble() * 4.0;
            })
            .Take(maxAnchors)
            .ToList();
        return doms;
    }

    private double EstimateSeriesRegret(SlotTracker ft, SlotValueHeatTable? slotValTable)
    {
        if (slotValTable == null || !ft.IsAssigned)
            return -ft.AvailableDomains.Count;
        var gsId = ft.ScheduleSlot.GroupSubject.Id;
        if (!slotValTable.BestDomainScore.TryGetValue(gsId, out var best) ||
            !slotValTable.DomainScore.TryGetValue((gsId, ft.ScheduleSlot.Date.Date, ft.ScheduleSlot.PairNumber), out var sc))
        {
            return -ft.AvailableDomains.Count;
        }
        return sc < -50000.0 ? 1e9 : (best - sc);
    }

    private List<SlotTracker> CollectTouchedTrackersForCluster(List<SlotTracker> ruinSeries)
    {
        var touched = new List<SlotTracker>(ruinSeries.Count * 4);
        var seen = new HashSet<SlotTracker>();
        foreach (var f in ruinSeries)
        {
            foreach (var tr in SeriesOf(f))
            {
                if (seen.Add(tr))
                    touched.Add(tr);
            }
        }
        return touched;
    }

    private static bool HasClusterTrackerMoved(
        List<SlotTracker> touched,
        List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)> orig)
    {
        var origMap = new Dictionary<SlotTracker, (DateTime Date, int Pair)>(orig.Count);
        foreach (var (t, d, _) in orig)
            origMap[t] = (d.Date.Date, d.PairNumber);
        foreach (var t in touched)
        {
            if (t.IsAssigned && origMap.TryGetValue(t, out var od) &&
                (t.ScheduleSlot.Date.Date != od.Date || t.ScheduleSlot.PairNumber != od.Pair))
            {
                return true;
            }
        }
        return false;
    }

    private bool TryPlaceSeriesInClusterRepair(
        SlotTracker f,
        int candCap,
        SlotValueHeatTable? slotValTable,
        LocalQueryCache cache,
        bool deprioritizeOrig,
        (DateTime Date, int Pair) origDom,
        ConflictMemory? cbs = null,
        DayOfWeek? alignDow = null,
        int? alignPair = null)
    {
        var doms = f.AvailableDomains;
        if (doms.Count == 0)
            return false;

        var probeLimit = Math.Min(doms.Count, Math.Max(candCap * 2, 48));
        List<DomainValue> candidates;
        if (doms.Count <= probeLimit)
        {
            candidates = new List<DomainValue>(doms);
            Shuffle(_random, candidates);
        }
        else
        {
            candidates = new List<DomainValue>(probeLimit);
            var pool = new List<DomainValue>(doms);
            Shuffle(_random, pool);
            for (var i = 0; i < probeLimit; i++)
                candidates.Add(pool[i]);
        }

        if (slotValTable != null || cbs != null || alignDow.HasValue || alignPair.HasValue)
        {
            var gsId = f.ScheduleSlot.GroupSubject.Id;
            candidates = candidates
                .OrderByDescending(d =>
                {
                    var sc = 0.0;
                    if (slotValTable != null &&
                        slotValTable.DomainScore.TryGetValue((gsId, d.Date.Date, d.PairNumber), out var s))
                        sc += s * slotValTable.ScaleFactor;
                    if (cbs != null)
                        sc -= 15.0 * cbs.GetAssignmentHeat(gsId, d.Date.Date, d.PairNumber);
                    if (alignDow.HasValue && d.Date.DayOfWeek == alignDow.Value)
                        sc += 50.0;
                    if (alignPair.HasValue && d.PairNumber == alignPair.Value)
                        sc += 50.0;
                    return sc + _random.NextDouble() * 4.0;
                })
                .ToList();
        }

        var freeDoms = new List<DomainValue>(Math.Min(candCap, candidates.Count));
        var fallbackDoms = new List<DomainValue>(Math.Min(candCap, candidates.Count));
        DomainValue? deferredOrig = null;

        foreach (var dom in candidates)
        {
            if (deprioritizeOrig && dom.Date.Date == origDom.Date && dom.PairNumber == origDom.Pair)
            {
                deferredOrig = dom;
                continue;
            }
            if (LocalConflictQueries.HasZeroBlockers(this, f, dom, cache: cache))
            {
                if (freeDoms.Count < candCap)
                    freeDoms.Add(dom);
            }
            else if (fallbackDoms.Count < 8)
            {
                fallbackDoms.Add(dom);
            }
        }

        foreach (var dom in freeDoms)
        {
            if (TryPlaceSeriesForEvictChain(f, dom))
                return true;
            UnassignSeries(f);
        }
        foreach (var dom in fallbackDoms)
        {
            if (TryPlaceSeriesForEvictChain(f, dom))
                return true;
            UnassignSeries(f);
        }
        if (deferredOrig != null)
        {
            if (TryPlaceSeriesForEvictChain(f, deferredOrig))
                return true;
            UnassignSeries(f);
        }
        cbs?.RecordFailedAttempt(f.ScheduleSlot.GroupSubject.Id, 0.25);
        return false;
    }

    private SlotTracker SelectClusterRuinSeed(
        SlotValueHeatTable? slotValTable,
        LocalQueryCache cache,
        OnlineSeriesMemory? seriesMemory,
        List<SlotTracker> movable,
        ConflictMemory? cbs = null)
    {
        if (cbs != null && cbs.TrackedClasses > 0 && _random.NextDouble() < 0.35)
        {
            var topCbs = new List<(double Heat, SlotTracker Ft)>();
            foreach (var ft in movable)
            {
                if (seriesMemory != null && seriesMemory.IsCooledDown(SeriesMemKey(ft)))
                    continue;
                var h = cbs.GetClassHeat(ft.ScheduleSlot.GroupSubject.Id);
                if (h > 0.2)
                    topCbs.Add((h, ft));
            }
            if (topCbs.Count > 0)
            {
                topCbs.Sort((a, b) => b.Heat.CompareTo(a.Heat));
                var take = Math.Min(16, topCbs.Count);
                return topCbs[_random.Next(take)].Ft;
            }
        }
        if (_cheapEngine != null && _random.NextDouble() < 0.75)
        {
            var pool = new List<SlotTracker>();
            var seen = new HashSet<SlotTracker>();
            foreach (var (_, slots) in GetHotspotDetails(16))
            {
                foreach (var slot in slots)
                {
                    if (!Slots.TryGetValue(slot, out var tr) || !tr.IsAssigned)
                        continue;
                    var ft = LocalConflictQueries.FirstTrackerOfSeries(this, tr, cache);
                    if (!ft.IsAssigned || !ft.SeriesId.HasValue || ft.AvailableDomains.Count <= 1)
                        continue;
                    if (seriesMemory != null && seriesMemory.IsCooledDown(SeriesMemKey(ft)))
                        continue;
                    if (seen.Add(ft))
                        pool.Add(ft);
                }
            }
            if (pool.Count > 0)
                return pool[_random.Next(pool.Count)];
        }
        else if (slotValTable != null && _random.NextDouble() < 0.65)
        {
            var topScored = new List<(double Regret, SlotTracker Ft)>();
            foreach (var ft in movable)
            {
                if (seriesMemory != null && seriesMemory.IsCooledDown(SeriesMemKey(ft)))
                    continue;
                var reg = EstimateSeriesRegret(ft, slotValTable);
                if (reg > 1e-6)
                    topScored.Add((reg, ft));
            }
            if (topScored.Count > 0)
            {
                topScored.Sort((a, b) => b.Regret.CompareTo(a.Regret));
                var take = Math.Min(24, topScored.Count);
                return topScored[_random.Next(take)].Ft;
            }
        }
        return movable[_random.Next(movable.Count)];
    }

    private List<SlotTracker> BuildRuinCluster(
        int family,
        int targetK,
        SlotValueHeatTable? slotValTable,
        LocalQueryCache cache,
        List<SlotTracker> blockerBuf,
        OnlineSeriesMemory? seriesMemory,
        List<SlotTracker> movable,
        Dictionary<long, List<SlotTracker>>? byDiscipline,
        ConflictMemory? cbs = null)
    {
        var seed = SelectClusterRuinSeed(slotValTable, cache, seriesMemory, movable, cbs);
        var cluster = new List<SlotTracker>(targetK) { seed };
        var inCluster = new HashSet<SlotTracker> { seed };
        var skipTailFill = false;

        bool TryAdd(SlotTracker raw)
        {
            if (cluster.Count >= targetK || !raw.IsAssigned)
                return cluster.Count >= targetK;
            var ft = LocalConflictQueries.FirstTrackerOfSeries(this, raw, cache);
            if (ft.IsAssigned && ft.SeriesId.HasValue && ft.AvailableDomains.Count > 1 && inCluster.Add(ft))
                cluster.Add(ft);
            return cluster.Count >= targetK;
        }

        void CollectDomainBlockers(SlotTracker u, int maxDoms)
        {
            var doms = new List<DomainValue>(u.AvailableDomains);
            if (slotValTable != null)
            {
                var gsId = u.ScheduleSlot.GroupSubject.Id;
                doms = doms
                    .OrderByDescending(d => slotValTable.DomainScore.TryGetValue((gsId, d.Date.Date, d.PairNumber), out var s) ? s : 0.0)
                    .Take(maxDoms)
                    .ToList();
            }
            else
            {
                Shuffle(_random, doms);
                if (doms.Count > maxDoms)
                    doms.RemoveRange(maxDoms, doms.Count - maxDoms);
            }
            foreach (var d in doms)
            {
                if (d.Date.Date == u.ScheduleSlot.Date.Date && d.PairNumber == u.ScheduleSlot.PairNumber)
                    continue;
                LocalConflictQueries.FindBlockersForDomain(this, u, d, targetK, blockerBuf, cache: cache);
                foreach (var b in blockerBuf)
                {
                    if (TryAdd(b))
                        return;
                }
            }
        }

        void CollectSameDayResourcePeers(SlotTracker u, DateTime? filterDate)
        {
            var gs = u.ScheduleSlot.GroupSubject;
            var tId = gs.Teacher?.Id ?? 0;
            var candPeers = new List<SlotTracker>(16);

            if (tId != 0 && assignedSlotsByTeacherDate.TryGetValue(tId, out var tDates))
            {
                if (filterDate.HasValue)
                {
                    if (tDates.TryGetValue(filterDate.Value, out var tSet))
                        candPeers.AddRange(tSet);
                }
                else
                {
                    foreach (var tSet in tDates.Values)
                        candPeers.AddRange(tSet);
                }
            }

            if (gs.Groups != null)
            {
                foreach (var grp in gs.Groups)
                {
                    if (ConflictTopologyAnalyzer.IsSyntheticOwnGroup(grp))
                        continue;
                    if (!assignedSlotsByGroupDate.TryGetValue(grp.Id, out var gDates))
                        continue;
                    if (filterDate.HasValue)
                    {
                        if (gDates.TryGetValue(filterDate.Value, out var gSet))
                            candPeers.AddRange(gSet);
                    }
                    else
                    {
                        foreach (var gSet in gDates.Values)
                            candPeers.AddRange(gSet);
                    }
                }
            }

            if (byDiscipline != null && gs.Subject?.DisciplineId > 0 &&
                byDiscipline.TryGetValue(gs.Subject.DisciplineId, out var discPeers))
            {
                foreach (var dp in discPeers)
                {
                    if (!filterDate.HasValue || dp.ScheduleSlot.Date.Date == filterDate.Value)
                        candPeers.Add(dp);
                }
            }

            Shuffle(_random, candPeers);
            foreach (var p in candPeers)
            {
                if (TryAdd(p))
                    return;
            }
        }

        switch (family)
        {
            case 0: // blocker_pocket
                CollectDomainBlockers(seed, maxDoms: 6);
                break;

            case 1: // same_day_hub
                CollectSameDayResourcePeers(seed, seed.ScheduleSlot.Date.Date);
                break;

            case 2: // shared_resource_bfs (teacher / groups / ITC discipline multi-day)
            {
                var q = new Queue<SlotTracker>();
                q.Enqueue(seed);
                while (q.Count > 0 && cluster.Count < targetK)
                {
                    var cur = q.Dequeue();
                    var beforeCnt = cluster.Count;
                    CollectSameDayResourcePeers(cur, filterDate: null);
                    for (var idx = beforeCnt; idx < cluster.Count; idx++)
                        q.Enqueue(cluster[idx]);
                }
                break;
            }

            case 4: // discipline_cohort: coordinated ruin of one split discipline cohort
                if (TryBuildDisciplineCohortCluster(targetK, cluster, inCluster, byDiscipline, cbs, seriesMemory))
                {
                    skipTailFill = true;
                }
                else
                {
                    var q = new Queue<SlotTracker>();
                    q.Enqueue(seed);
                    while (q.Count > 0 && cluster.Count < targetK)
                    {
                        var cur = q.Dequeue();
                        var beforeCnt = cluster.Count;
                        CollectSameDayResourcePeers(cur, filterDate: null);
                        for (var idx = beforeCnt; idx < cluster.Count; idx++)
                            q.Enqueue(cluster[idx]);
                    }
                }
                break;

            default: // hotspot_coupled
                if (_cheapEngine != null)
                {
                    foreach (var (_, slots) in GetHotspotDetails(12))
                    {
                        foreach (var s in slots)
                        {
                            if (Slots.TryGetValue(s, out var tr) && TryAdd(tr))
                                break;
                        }
                        if (cluster.Count >= targetK)
                            break;
                    }
                }
                else
                {
                    var halfTarget = Math.Max(2, targetK / 2);
                    var gs = seed.ScheduleSlot.GroupSubject;
                    if (byDiscipline != null && gs.Subject?.DisciplineId > 0 &&
                        byDiscipline.TryGetValue(gs.Subject.DisciplineId, out var discPeers))
                    {
                        var shuffled = new List<SlotTracker>(discPeers);
                        Shuffle(_random, shuffled);
                        foreach (var dp in shuffled)
                        {
                            if (cluster.Count >= halfTarget)
                                break;
                            TryAdd(dp);
                        }
                    }
                    if (cluster.Count < targetK)
                        CollectDomainBlockers(seed, maxDoms: 6);
                }
                break;
        }

        if (!skipTailFill && cluster.Count < targetK)
            CollectSameDayResourcePeers(seed, filterDate: null);
        if (cluster.Count < 2)
            CollectDomainBlockers(seed, maxDoms: 8);
        if (cluster.Count < 2 && movable.Count >= 2)
        {
            for (var tries = 0; tries < 8 && cluster.Count < 2; tries++)
                TryAdd(movable[_random.Next(movable.Count)]);
        }

        return cluster;
    }

    private bool TryBuildDisciplineCohortCluster(
        int targetK,
        List<SlotTracker> cluster,
        HashSet<SlotTracker> inCluster,
        Dictionary<long, List<SlotTracker>>? byDiscipline,
        ConflictMemory? cbs,
        OnlineSeriesMemory? seriesMemory)
    {
        if (byDiscipline == null || byDiscipline.Count == 0)
            return false;

        var candidates = new List<(List<SlotTracker> Peers, double Weight)>();
        var totalWeight = 0.0;
        var dowMask = new HashSet<DayOfWeek>();

        foreach (var peers in byDiscipline.Values)
        {
            if (peers.Count < 3)
                continue;
            dowMask.Clear();
            var sumHeat = 0.0;
            var anyWarm = false;
            foreach (var p in peers)
            {
                if (p.IsAssigned)
                    dowMask.Add(p.ScheduleSlot.Date.DayOfWeek);
                if (cbs != null)
                    sumHeat += cbs.GetClassHeat(p.ScheduleSlot.GroupSubject.Id);
                if (seriesMemory == null || !seriesMemory.IsCooledDown(SeriesMemKey(p)))
                    anyWarm = true;
            }
            if (!anyWarm)
                continue;

            var weight = 1.0 + sumHeat + dowMask.Count * 2.0;
            candidates.Add((peers, weight));
            totalWeight += weight;
        }

        if (candidates.Count == 0 || totalWeight <= 0.0)
            return false;

        var roll = _random.NextDouble() * totalWeight;
        var chosenPeers = candidates[^1].Peers;
        var acc = 0.0;
        foreach (var c in candidates)
        {
            acc += c.Weight;
            if (roll <= acc)
            {
                chosenPeers = c.Peers;
                break;
            }
        }

        var dayCounts = new Dictionary<DayOfWeek, int>(7);
        foreach (var p in chosenPeers)
        {
            if (!p.IsAssigned)
                continue;
            var dow = p.ScheduleSlot.Date.DayOfWeek;
            dayCounts.TryGetValue(dow, out var cnt);
            dayCounts[dow] = cnt + 1;
        }

        var ordered = chosenPeers
            .Where(p => p.IsAssigned && p.SeriesId.HasValue && p.AvailableDomains.Count > 1)
            .OrderBy(p => dayCounts.TryGetValue(p.ScheduleSlot.Date.DayOfWeek, out var c) ? c : 0)
            .ThenByDescending(p => cbs?.GetClassHeat(p.ScheduleSlot.GroupSubject.Id) ?? 0.0)
            .ThenBy(_ => _random.NextDouble())
            .Take(Math.Max(3, targetK))
            .ToList();
        if (ordered.Count < 3)
            return false;

        cluster.Clear();
        inCluster.Clear();
        foreach (var p in ordered)
        {
            if (inCluster.Add(p))
                cluster.Add(p);
        }
        return cluster.Count >= 3;
    }

    /// <summary>
    /// Повний ребілд індексу assignedClassrooms з поточного стану слотів
    /// (overwrite замість throw). Гарантує консистентність DTO після пакетних
    /// змін кімнат (Room Polish / cluster escape).
    /// </summary>
    /// <summary>
    /// True when this tracker's slot is the one actually stored in <c>assignedClassrooms</c>
    /// for its (date, pair, room). Used by the ITC consistency probe: the index and the
    /// evaluator can drift, and the first drift is what turns a later restore into an
    /// "аудиторія вже зайнята" exception.
    /// </summary>
    internal bool IsRoomIndexedAs(SlotTracker tracker, ClassroomDTO room)
    {
        var slot = tracker.ScheduleSlot;
        if (!_assignedClassrooms.TryGetValue(slot.Date, out var byPair))
            return false;
        if (!byPair.TryGetValue(slot.PairNumber, out var byRoom))
            return false;
        return byRoom.TryGetValue(room, out var stored) && ReferenceEquals(stored, slot);
    }

    /// <summary>
    /// A live slot moved in time while keeping its room: the room index is keyed by
    /// (date, pair, room), so the entry has to move with it. Without this the index keeps a
    /// stale claim on the old (date, pair) and a later re-assign there throws
    /// "аудиторія вже зайнята" even though the room is free — the second half of the
    /// DTO ↔ evaluator split. Only called from the ITC path, so non-ITC runs are untouched.
    /// </summary>
    internal void MoveRoomIndexEntry(SlotTracker tracker, DateTime prevDate, int prevPair)
    {
        var slot = tracker.ScheduleSlot;
        var room = slot.Classroom;
        if (room == null || !tracker.IsAssigned)
            return;

        if (_assignedClassrooms.TryGetValue(prevDate, out var oldByPair) &&
            oldByPair.TryGetValue(prevPair, out var oldByRoom) &&
            oldByRoom.TryGetValue(room, out var oldStored) && ReferenceEquals(oldStored, slot))
        {
            oldByRoom.Remove(room);
            if (oldByRoom.Count == 0)
                oldByPair.Remove(prevPair);
            if (oldByPair.Count == 0)
                _assignedClassrooms.Remove(prevDate);
        }

        var date = slot.Date;
        var pair = slot.PairNumber;
        if (!_assignedClassrooms.TryGetValue(date, out var byPair))
        {
            byPair = new Dictionary<int, Dictionary<ClassroomDTO, ScheduleSlotDTO>>();
            _assignedClassrooms[date] = byPair;
        }
        if (!byPair.TryGetValue(pair, out var byRoom))
        {
            byRoom = new Dictionary<ClassroomDTO, ScheduleSlotDTO>();
            byPair[pair] = byRoom;
        }
        // Overwrite on purpose: the evaluator, not the index, decides conflicts.
        byRoom[room] = slot;
    }

    /// <summary>
    /// Точкове оновлення індексу зайнятих аудиторій: прибирає стару пару (date, pair, oldRoom)
    /// і додає актуальну (date, pair, room) — O(1) замість повного RebuildClassroomIndex().
    /// Викликається лише з ITC-шляху (delta-sync кімнат), тож не-ITC прогони не зачеплені.
    /// </summary>
    internal void UpdateRoomIndexEntry(SlotTracker tracker, ClassroomDTO? oldRoom)
    {
        var slot = tracker.ScheduleSlot;
        if (!tracker.IsAssigned)
            return;
        var date = slot.Date;
        int pair = slot.PairNumber;
        if (oldRoom != null &&
            _assignedClassrooms.TryGetValue(date, out var oldByPair) &&
            oldByPair.TryGetValue(pair, out var oldByRoom) &&
            oldByRoom.TryGetValue(oldRoom, out var oldStored) && ReferenceEquals(oldStored, slot))
        {
            oldByRoom.Remove(oldRoom);
            if (oldByRoom.Count == 0)
                oldByPair.Remove(pair);
            if (oldByPair.Count == 0)
                _assignedClassrooms.Remove(date);
        }
        var newRoom = slot.Classroom;
        if (newRoom == null)
            return;
        if (!_assignedClassrooms.TryGetValue(date, out var byPair))
        {
            byPair = new Dictionary<int, Dictionary<ClassroomDTO, ScheduleSlotDTO>>();
            _assignedClassrooms[date] = byPair;
        }
        if (!byPair.TryGetValue(pair, out var byRoom))
        {
            byRoom = new Dictionary<ClassroomDTO, ScheduleSlotDTO>();
            byPair[pair] = byRoom;
        }
        byRoom[newRoom] = slot;
    }

    /// <summary>
    /// Точковий ремонт індексу зайнятих аудиторій для скінченного набору трекерів: вставляє
    /// запис (date, pair, room) → slot лише там, де його немає або він вказує на інший слот.
    /// <para>
    /// Двофазне перепризначення Room Polish (unassign усіх змінених класів, потім assign із
    /// новими кімнатами) лишало 18–30 класів із 46k перевірок без запису в індексі:
    /// <c>assignedClassrooms</c> — це single-winner map (date, pair) → room, і запис класу, чию
    /// кімнату на тій самій парі забрав інший клас того ж проходу, зникав разом із ним. DTO при
    /// цьому лишався правильним, тому жоден пізніший sync це не ловив (він порівнює DTO з
    /// evaluator-ом, а не індекс). Повний <c>RebuildClassroomIndex()</c> це лікував, але коштував
    /// O(N) на кожен виклик — саме він і був −34 % ітерацій у 20c71c0. Тут O(#touched).
    /// </para>
    /// </summary>
    internal int RepairRoomIndexEntries(List<SlotTracker> trackers)
    {
        int repaired = 0;
        for (int i = 0; i < trackers.Count; i++)
        {
            var t = trackers[i];
            if (!t.IsAssigned)
                continue;
            var room = t.ScheduleSlot.Classroom;
            if (room == null || IsRoomIndexedAs(t, room))
                continue;
            UpdateRoomIndexEntry(t, oldRoom: null);
            repaired++;
        }
        return repaired;
    }

    internal void RebuildClassroomIndex()
    {
        _assignedClassrooms.Clear();
        foreach (var t in Slots.Values)
        {
            if (!t.IsAssigned || t.ScheduleSlot.Classroom == null)
                continue;
            var date = t.ScheduleSlot.Date;
            var pair = t.ScheduleSlot.PairNumber;
            if (!_assignedClassrooms.TryGetValue(date, out var byPair))
            {
                byPair = new Dictionary<int, Dictionary<ClassroomDTO, ScheduleSlotDTO>>();
                _assignedClassrooms[date] = byPair;
            }
            if (!byPair.TryGetValue(pair, out var byRoom))
            {
                byRoom = new Dictionary<ClassroomDTO, ScheduleSlotDTO>();
                byPair[pair] = byRoom;
            }
            byRoom[t.ScheduleSlot.Classroom] = t.ScheduleSlot;
        }
    }

    /// <summary>
    /// Stage 3: безпечний кластерний escape — для кожного класу кластера (до maxMove)
    /// переставляє серію в інший валідний домен з нульовими hard-блокерами (кращий за
    /// локальним soft score), з точним відкатом, якщо після ходу є hard violations або
    /// roomConf. Кімнати не змінює (evaluator перевизначить). Повертає кількість
    /// переміщених класів.
    /// </summary>
    internal int TryClusterEscapePerturb(IReadOnlyList<int> clusterCis, int maxMove)
    {
        var eval = _itcEvaluator;
        if (eval == null || clusterCis == null || clusterCis.Count == 0 || maxMove <= 0)
            return 0;
        int moved = 0;
        var aSlots = GetAssignedSlots();
        foreach (int ci in clusterCis)
        {
            if (moved >= maxMove) break;
            var trackers = eval.GetClassTrackers(ci)
                .Where(t => t.IsAssigned)
                .OrderBy(t => t.ScheduleSlot.LessonNumber)
                .ToList();
            if (trackers.Count == 0) continue;
            var first = trackers[0];
            var cur = new DomainValue { Date = first.ScheduleSlot.Date, PairNumber = first.ScheduleSlot.PairNumber };

            var cands = new List<(DomainValue Dom, long Score)>(8);
            foreach (var dom in first.AvailableDomains)
            {
                if (dom.Equals(cur)) continue;
                if (!LocalConflictQueries.HasZeroBlockers(this, first, dom)) continue;
                int k = eval.Model.FindCandidateForFirstDomain(ci, dom.Date, dom.PairNumber);
                long sc = k >= 0 ? eval.ComputeCandidateLocalSoftScore(ci, k) : long.MaxValue / 4;
                cands.Add((dom, sc));
            }
            if (cands.Count == 0) continue;
            cands.Sort((a, b) => a.Score.CompareTo(b.Score));

            var snap = CaptureTouchedSnapshot(trackers);
            var origEval = CaptureEvalStatesForTrackers(trackers);
            bool done = false;
            foreach (var (dom, _) in cands)
            {
                try
                {
                    foreach (var t in trackers)
                        SetSlotUnAssigned(t);
                    SetSlotAssignedGenetic(first, dom);
                    if (!ApplySynchronizedDomainPatternGenetic(first, aSlots))
                        break;
                    _ = eval.Estimate();
                    if (eval.CurrentHardViolations == 0 && eval.CurrentRoomConflicts == 0)
                    {
                        done = true;
                        break;
                    }
                }
                catch
                {
                    // room/DTO конфлікт — відкат і наступний кандидат
                }
                RestoreTouchedSnapshotAndEval(trackers, snap, origEval);
            }
            if (done)
            {
                // Синхронізуємо кімнату з evaluator-ом через DTO-рівень
                // (assignedClassrooms), інакше наступні SetSlotAssignedGenetic
                // кинуть "room вже зайнята" через розсинхрон.
                try
                {
                    int r = eval.GetChosenRoom(ci);
                    var dto = eval.GetRoomDto(r);
                    foreach (var t in trackers)
                    {
                        if (!t.IsAssigned) continue;
                        var dom = new DomainValue { Date = t.ScheduleSlot.Date, PairNumber = t.ScheduleSlot.PairNumber };
                        SetSlotUnAssigned(t);
                        t.ScheduleSlot.Classroom = dto;
                        SetSlotAssignedGenetic(t, dom);
                    }
                    _ = eval.Estimate();
                    if (eval.CurrentHardViolations == 0 && eval.CurrentRoomConflicts == 0)
                        moved++;
                    else
                        RestoreTouchedSnapshotAndEval(trackers, snap, origEval);
                }
                catch
                {
                    RestoreTouchedSnapshotAndEval(trackers, snap, origEval);
                }
            }
            else
            {
                RestoreTouchedSnapshotAndEval(trackers, snap, origEval);
            }
        }
        if (moved > 0)
            RebuildClassroomIndex();
        currentEstimation = Estimate();
        return moved;
    }

    #endregion
}
