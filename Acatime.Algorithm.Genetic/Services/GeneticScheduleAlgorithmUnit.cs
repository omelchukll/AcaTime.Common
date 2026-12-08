using AcaTime.Algorithm.Genetic.Models;
using AcaTime.Algorithm.Genetic.Services.Calc;
using AcaTime.Algorithm.Genetic.Utils;
using AcaTime.ScheduleCommon.Models.Calc;
using AcaTime.ScheduleCommon.Models.Constraints;
using AcaTime.ScheduleCommon.Utils;
using AcaTime.ScriptModels;
using Microsoft.Extensions.Logging;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.ComponentModel.Design.Serialization;
using System.Diagnostics;
using System.Net.Security;
using System.Runtime.CompilerServices;
using AcaTime.Algorithm.Genetic.Models.Genetic;


using AcaTime.Algorithm.Genetic.Services.Operations;
using AcaTime.Algorithm.Genetic.Diagnostics;
namespace AcaTime.Algorithm.Genetic.Services;

/// <summary>
/// Клас для реалізації алгоритму розкладу.
/// </summary>
public class GeneticScheduleAlgorithmUnit
{
    public IReadOnlyList<ScheduleDeltaEvent> AcceptedDeltaEvents { get; private set; } = Array.Empty<ScheduleDeltaEvent>();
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
    private CancellationToken cancelToken;

    // public bool ignoreClassrooms { get; private set; }
    public Dictionary<IScheduleSlot, SlotTracker> Slots { get; internal set; }

    // для заміру часу виконання
    // public DebugData DebugData { get; set; } = new DebugData("none");

    // додатковий кеш для прискорення деяких функцій, клонується в Clone
    internal Dictionary<long, List<SlotTracker>> teacherSlots;
    internal Dictionary<long, List<SlotTracker>> groupsSlots;
    internal List<SlotTracker> FirstTrackers;

    // приватний кеш
    private Dictionary<int, List<SlotTracker>> slotsByStep = new Dictionary<int, List<SlotTracker>>(); // для зберігання слотів по крокам
    internal Dictionary<long, Dictionary<DateTime, HashSet<SlotTracker>>> assignedSlotsByTeacherDate = new Dictionary<long, Dictionary<DateTime, HashSet<SlotTracker>>>();
    internal Dictionary<long, Dictionary<DateTime, HashSet<SlotTracker>>> assignedSlotsByGroupDate = new Dictionary<long, Dictionary<DateTime, HashSet<SlotTracker>>>();
    // private HashSet<SlotTracker> unassignedFirstSlots;
    private Dictionary<long, List<SlotTracker>> firstSlotsByGroupSubjects;
    private Dictionary<DateTime, Dictionary<int, Dictionary<ClassroomDTO, ScheduleSlotDTO>>> assignedClassrooms = new Dictionary<DateTime, Dictionary<int, Dictionary<ClassroomDTO, ScheduleSlotDTO>>>();
    
    
    public AlgorithmResultDTO initialResult = null; // todo можливо переназвати на просто Result...
    private OnlineLatentAdapter? _onlineLatentAdapter;
    private LatentTabuMemory? _latentTabuMemory;
    private SurrogateMetaGate? _surrogateMetaGate;
    private OnlineSeriesMemory? _onlineSeriesMemory;
    private int _liveBaseEstimate;
    private int _liveStagnation;
    private int _liveBestStagnation;
    private readonly System.Diagnostics.Stopwatch _searchStopwatch = new();
    private readonly long[] _lastDispatchIteration = Enumerable.Repeat(-1L, 17).ToArray();
    private long _initTotalMs;
    private long _searchIterations;
    private long _plateauSlackZeroIters;
    private long _plateauSlackHotIters;
    private long _plateauSlackLast;
    private long _plateauSlackMax;
    private ContextualMetaController? _metaController;
    private readonly object _metaControllerLock = new();
    private double _cachedD0Frac;
    private double _cachedD2Frac;
    private int _lastTopoSampleIter = -1000;
    private ConflictMemory? _conflictMemory;
    private NonMonotoneAcceptance? _barrierAcceptance;
    private int _liveBestEstimate;
    private int _lastMetaArmIdx = -1;
    private double[]? _lastMetaContext;
    private long _lastMetaOpMs;

    /// <summary>
    /// Налаштування алгоритму
    /// </summary>
    /// <param name="root"></param>
    /// <param name="logger"></param>
    /// <param name="userFunctions"></param>
    /// <param name="parameters"></param>
    public void Setup(FacultySeasonDTO root, ILogger logger, UserFunctions userFunctions, AlgorithmParams parameters)
    {
        Root = root;
        this.logger = logger;
        UserFunctions = userFunctions;
        Parameters = parameters;
        _operations ??= new SeriesOperations(this);
    }

    /// <summary>
    /// Materializes a compact genome into this solver state and rebuilds all
    /// indexes used by validation and genetic mutations.
    /// </summary>
        public int ApplyGenome(ScheduleGenome genome, bool applyClassrooms = true)
    {
        ArgumentNullException.ThrowIfNull(genome);

        assignedSlotsByTeacherDate.Clear();
        assignedSlotsByGroupDate.Clear();
        if (applyClassrooms)
            assignedClassrooms.Clear();
        slotsByStep.Clear();

        foreach (var tracker in Slots.Values)
        {
            tracker.IsAssigned = false;
            if (applyClassrooms)
                tracker.ScheduleSlot.Classroom = null;
        }

        var trackers = Slots.Values
            .ToDictionary(x => SlotGeneKey.From(x.ScheduleSlot), x => x);
        var applied = 0;

        foreach (var pair in genome.Genes)
        {
            if (!trackers.TryGetValue(pair.Key, out var tracker))
                continue;

            if (applyClassrooms)
            {
                tracker.ScheduleSlot.Classroom = pair.Value.ClassroomId.HasValue
                    ? Root.Classrooms.FirstOrDefault(x => x.Id == pair.Value.ClassroomId.Value)
                    : null;
            }

            SetSlotAssignedGenetic(tracker, new DomainValue
            {
                Date = pair.Value.Date,
                PairNumber = pair.Value.PairNumber
            });
            applied++;
        }

        if (applied != genome.Count)
            throw new InvalidOperationException($"Genome містить {genome.Count} генів, але матеріалізовано лише {applied}");

        isInit = false;
            return applied;
        }

        public bool TryApplyHgt(IReadOnlyList<ScheduleGenome> donors, int attempts, out int acceptedScore)
        {
            acceptedScore = Estimate();
            if (donors.Count == 0 || attempts <= 0)
                return false;

            var recipient = ScheduleGenome.FromSlots(
                Slots.Values.Where(x => x.IsAssigned).Select(x => x.ScheduleSlot), acceptedScore);
            var bestScore = acceptedScore;

            foreach (var donor in donors
                         .Where(x => !ReferenceEquals(x, recipient))
                         .OrderByDescending(x => x.Fitness ?? int.MinValue)
                         .Take(attempts))
            {
                foreach (var groupSubjectId in donor.Genes.Keys
                             .Select(x => x.GroupSubjectId)
                             .Distinct())
                {
                    var candidate = recipient.Clone();
                    candidate.TransferGroupSubjectFrom(donor, groupSubjectId).Commit();

                    ApplyGenome(candidate, applyClassrooms: false);
                    if (!TryRepairGroupSubjects([groupSubjectId]))
                    {
                        ApplyGenome(recipient, applyClassrooms: false);
                        continue;
                    }

                    var score = Estimate();
                    if (score > bestScore)
                    {
                        bestScore = score;
                        recipient = ScheduleGenome.FromSlots(
                            Slots.Values.Where(x => x.IsAssigned).Select(x => x.ScheduleSlot), score);
                    }
                    else
                    {
                        // HGT follows the same monotonic accept/reject rule as mutations.
                        ApplyGenome(recipient, applyClassrooms: false);
                    }
                }
            }

            if (bestScore == acceptedScore)
                return false;

            acceptedScore = bestScore;
            return true;
        }

    /// <summary>
    /// Reassigns transferred group-subject blocks only when their current
    /// placement violates a hard or user constraint.
    /// </summary>
    public bool TryRepairGroupSubjects(IEnumerable<long> groupSubjectIds)
    {
        ArgumentNullException.ThrowIfNull(groupSubjectIds);

        foreach (var groupSubjectId in groupSubjectIds.Distinct())
        {
            var trackers = Slots.Values
                .Where(x => x.IsAssigned && x.ScheduleSlot.GroupSubject.Id == groupSubjectId)
                .ToList();
            if (trackers.Count == 0 || !GroupSubjectNeedsRepair(trackers))
                continue;

            foreach (var tracker in trackers)
                SetSlotUnAssigned(tracker, clearClassroom: false);

            var series = trackers
                .Where(x => x.IsFirstTrackerInSeries)
                .GroupBy(x => x.SeriesId)
                .Select(x => x.First())
                .OrderBy(x => x.AvailableDomains.Count)
                .ToList();

            foreach (var firstTracker in series)
            {
                var seriesTrackers = trackers
                    .Where(x => x.SeriesId == firstTracker.SeriesId)
                    .ToList();
                if (!TryRepairSeries(firstTracker, seriesTrackers))
                    return false;
            }
        }

        return true;
    }

    private bool GroupSubjectNeedsRepair(List<SlotTracker> trackers)
    {
        foreach (var tracker in trackers)
        {
            var domain = new DomainValue
            {
                Date = tracker.ScheduleSlot.Date,
                PairNumber = tracker.ScheduleSlot.PairNumber
            };

            SetSlotUnAssigned(tracker, clearClassroom: false);
            var valid = ValidateAssignment(tracker, domain, GetAssignedSlots());
            SetSlotAssignedGenetic(tracker, domain);
            if (!valid)
                return true;
        }

        return false;
    }

    private bool TryRepairSeries(SlotTracker firstTracker, List<SlotTracker> seriesTrackers)
    {
        var assignedSlots = GetAssignedSlots();
        foreach (var candidate in firstTracker.AvailableDomains.ToList())
        {
            if (!ValidateAssignment(firstTracker, candidate, assignedSlots))
                continue;

            SetSlotAssignedGenetic(firstTracker, candidate);
            if (ApplySynchronizedDomainPatternGenetic(firstTracker, assignedSlots))
                return true;

            foreach (var tracker in seriesTrackers.Where(x => x.IsAssigned))
                SetSlotUnAssigned(tracker, clearClassroom: false);
        }

        return false;
    }

    #region Генетичний алгоритм
        
        private bool isInit;
        private Random _random = new(); // non-readonly: restart-if-bad re-seeds it
        private IGeneticOperations _operations;

        // Спринт 2B: Level-2 мета-солвер (один режим для ITC і AcaTime) та його контрольні армі.
        private Diagnostics.OnlineJevJepaMetaController? _jevJepaMeta;
        private Diagnostics.Ucb1OperatorBandit? _ucbMeta;
        private readonly float[] _metaContext = new float[Diagnostics.OnlineJevJepaMetaController.MetaDim];
        private readonly float[] _metaContextAtOpen = new float[Diagnostics.OnlineJevJepaMetaController.MetaDim];
        private int _metaArm = -1;
        private bool _metaArmOpen;
        // 2C: рівночасові макро-блоки. Одна ручка = блок ~15–25 мс з однаковим набором
        // можливостей; контролер отримує reward за весь блок, а не за мікро-оп.
        private long _metaBlockDeadlineTs;
        private long _metaBlockStartTs;
        private int _metaBlockScoreBefore;
        private int _metaBlockFills;
        // Детермінований режим: блок закривається після фіксованої кількості філерів, а не за
        // стіною-годинником (0 = звичайний 15-мс дедлайн).
        private int _metaBlockFillCap;
        private const int MetaDeterministicBlockFills = 4;
        // OP:20 (Arm 5): неперервна LAHC-траєкторія між блоками; скидається на старті кожного
        // запуску разом з рештою стану мета-блоків.
        private readonly Services.CheapEval.ItcJointBurstState _jointBurstState = new();
        private bool _metaBlockOpen;
        private int _metaBlockArm = -1;
        private readonly int[] _metaArmNoWin = new int[8];
        private int _metaArm4Visits;
        private bool _metaSaturationSet;
        // 2C-fix3: reward рахуємо ЛИШЕ за головний оператор ручки (до cheap-добивки OP:9..12),
        // інакше кожна ручка «крала» перемоги добивки (на tg wins=[15,5,3,26,15] при нульових
        // власних дельтах) і вибір знову ставав рівномірним.
        private bool _metaPrimaryPending;
        private bool _metaPrimaryMeasured;
        private int _metaPrimaryDelta;
        private long _metaPrimaryMs;
        private int _metaScoreBefore;
        // Спринт 2B, відкладений кредит: басейно-відкриваюча ручка (OP:15 slack / JEPA-ruin /
        // AcaTime OP:13) відкриває вікно W=20 ітерацій. Якщо в ньому оновився global best —
        // ручка отримує бонус, навіть якщо її власний хід був нейтральним (саме так на
        // lums-spr18 post-ruin ремонт дає −110 після strict=1).
        private const int MetaCreditWindow = 20;
        private int _metaCreditArm = -1;
        private long _metaCreditIteration;
        private long _metaCreditMs;
        private bool _metaCreditPending;
        private readonly float[] _metaCreditContext = new float[Diagnostics.OnlineJevJepaMetaController.MetaDim];
        private static readonly object _metaLock = new();
        // One slot per operation id. Ids run 0..15 (15 = opt-in ITC TimeSwap), so the
        // telemetry arrays must cover 16 entries.
        private readonly double[] operationRewards = new double[17];
        private readonly int[] operationAttempts = new int[17];
        private readonly long[] operationMilliseconds = new long[17];

        // ── Dataset collection (learned decision/world models) ────────────
        private SnapshotWriter? _snapshotWriter;
        private readonly System.Diagnostics.Stopwatch _runStopwatch = new();
        // Stage 2.1 macro-trace collector (null unless ItcMacroLnsTraceFile set).
        private ItcMacroLnsTracer? _macroLnsTracer;
        private bool _macroLnsTracerInit;
        private int _macroTraceBase;
        private int _traceIteration;
        private int _traceStagnation;
        // Крок 2: адаптивний backoff OP:14 (адаптивний період + cooldown таргетів).
        private int _op14EmptyStreak;
        private int _op14Period; // 0 = базовий Parameters.ItcMacroLnsPeriod
        private readonly Dictionary<long, int> _op14RecentFail = new();
        private const int Op14TargetCooldownIters = 50;

        /// <summary>
        /// Lazy ITC incumbent: per improvement we only save the class-level chosen state
        /// (two int[] copies); the heavy 37k-slot Individual clone is paid once at the rare
        /// sites that need a live best (ILS/barrier rollback, BasinDiag Hamming, FINISH).
        /// Non-ITC runs never set <paramref name="bestItcDirty"/> and keep the old behaviour.
        /// </summary>
        private static void EnsureBestMaterialized(
            ref Individual best, int bestEstimate, List<Individual> population,
            int[]? bestItcTime, int[]? bestItcRoom, int bestItcLineage, ref bool bestItcDirty)
        {
            if (!bestItcDirty)
                return;
            if (bestItcTime == null || bestItcRoom == null)
            {
                bestItcDirty = false;
                return;
            }
            if (population.Count > 0)
            {
                var src = population[0];
                var srcEval = src._itcEvaluator;
                if (srcEval != null && src.currentEstimation == bestEstimate &&
                    srcEval.ChosenStateEquals(bestItcTime, bestItcRoom))
                {
                    best = src.clone();
                    best.currentEstimation = bestEstimate;
                    best.LineageTag = bestItcLineage;
                    bestItcDirty = false;
                    return;
                }
            }
            if (best._itcEvaluator == null)
            {
                bestItcDirty = false;
                return;
            }
            // The current head is no longer the best (ILS moved it): apply the saved state
            // to the detached best with the same two-phase/full-export path as CommitBurst.
            best.ApplyItcChosenState(bestItcTime, bestItcRoom);
            best.currentEstimation = bestEstimate;
            best.LineageTag = bestItcLineage;
            bestItcDirty = false;
        }

        /// <summary>
        /// Stage 3 Крок 0: Hamming-відстань по призначеннях класів між двома
        /// індивідуумами (час + кімната на кожен клас через evaluator, fallback — слоти).
        /// </summary>
        private static int HammingAssignments(Individual a, Individual b)
        {
            var ea = a._itcEvaluator;
            var eb = b._itcEvaluator;
            if (ea != null && eb != null)
            {
                int n = Math.Min(ea.Model.ClassCount, eb.Model.ClassCount);
                int h = 0;
                for (int ci = 0; ci < n; ci++)
                {
                    if (ea.GetChosenTime(ci) != eb.GetChosenTime(ci) ||
                        ea.GetChosenRoom(ci) != eb.GetChosenRoom(ci))
                        h++;
                }
                return h;
            }
            // На AcaTime-розкладі один GroupSubject — це ціла серія з N занять, тож ключ
            // GroupSubject.Id не унікальний: ToDictionary падав з "An item with the same key
            // has already been added" (Key: 1) на першому ж ILS-епізоді. Порівнюємо мультимножини
            // занять серії: кожне заняття a шукає собі пару в b і «витрачається».
            var mapB = new Dictionary<long, List<(DateTime Date, int Pair, long Room)>>();
            foreach (var t in b.Slots.Values)
            {
                if (!t.IsAssigned) continue;
                var key = t.ScheduleSlot.GroupSubject.Id;
                if (!mapB.TryGetValue(key, out var list))
                    mapB[key] = list = new List<(DateTime, int, long)>(2);
                list.Add((t.ScheduleSlot.Date, t.ScheduleSlot.PairNumber,
                    t.ScheduleSlot.Classroom?.Id ?? -1L));
            }
            int hh = 0;
            foreach (var t in a.Slots.Values)
            {
                if (!t.IsAssigned) continue;
                var room = t.ScheduleSlot.Classroom?.Id ?? -1L;
                if (!mapB.TryGetValue(t.ScheduleSlot.GroupSubject.Id, out var list) || list.Count == 0)
                {
                    hh++;
                    continue;
                }
                int idx = -1;
                for (int i = 0; i < list.Count; i++)
                {
                    var v = list[i];
                    if (v.Date == t.ScheduleSlot.Date && v.Pair == t.ScheduleSlot.PairNumber && v.Room == room)
                    {
                        idx = i;
                        break;
                    }
                }
                if (idx < 0) hh++;
                else list.RemoveAt(idx);
            }
            return hh;
        }

        private int CurrentOp14Period()
        {
            if (!Parameters.ItcMacroLnsAdaptiveBackoff || _op14Period <= 0)
                return Math.Max(1, Parameters.ItcMacroLnsPeriod);
            return _op14Period;
        }
        private int _snapshotSequence;
        private int _snapshotCount;
        private long _counterfactualElapsedMs;
        private bool _collectingCounterfactual;
        private readonly object _recentOpsLock = new();
        private readonly Queue<RecentOperationInfo> _recentOperations = new();
        private readonly Random _snapshotRandom = new();
        private const int RecentOperationsCapacity = 20;

        // ── Trajectory log (world model: final score from early prefix) ────
        private StreamWriter? _trajectoryWriter;
        private long _trajectoryLastMs;
        private readonly List<(long ms, int score, int best, int stag)> _trajectoryPoints = new();
        private WorldModel? _worldModel;
        private bool _restartProbed;
        private int _restarts;
        private StreamWriter? _moveTransitionWriter;
        private int _moveLogGroupCount;

        // ── Strategic (meta-controller) collection ──────────────────────────
        private List<StrategicActionSpec> _strategicActions = new();
        private int _strategicCount;
        private long _strategicElapsedMs;
        private long _lastStrategicActionMs;
        private bool _collectingStrategicAction;
        private string? _strategicPortfolioOverride;
        private StrategicActionHistory? _lastStrategicAction;

        // ── Runtime controller (L2 safe online deviations) ────────────────
        private List<StrategicActionSpec> _runtimeActions = new();
        private int _runtimeControllerCount;
        private long _runtimeControllerElapsedMs;
        private long _lastRuntimeControllerMs;

        // ── Candidate-level collection ──────────────────────────────────────
        private int _candidateCount;
        private long _candidateElapsedMs;
        private long _lastCandidateMs;
        private bool _collectingCandidate;
        private readonly Random _candidateRandom = new();

        private void PreparePrivateGeneticCache()
        {
            firstSlotsByGroupSubjects = FirstTrackers
                .Where(x => x.IsAssigned && x.IsFirstTrackerInSeries) // Оскільки працюємо з вже розподіленими, беремо IsAssigned
                .GroupBy(s => s.ScheduleSlot.GroupSubject.Id)
                .ToDictionary(g => g.Key, g => g.OrderBy(s => s.SeriesId).ToList());

            // unassignedFirstSlots = firstSlotsByGroupSubjects.Values.Select(x => x.First())
            //     .ToHashSet();
            // можливо треба буде також призначати і
            // assignedSlotsByTeacherDate
            // assignedSlotsByGroupDate
            isInit = true;
        }
        
        // todo Коли розберемось з відновленням до попереднього стану у випадку невдалої мутації,
        // todo створити окремий клас та перенести туди.
        // public async Task<SecondScheduleAlgorithmUnit> RunMutations(CancellationToken token, bool ignoreClassrooms, int prevEstimation)
        // {
        //     cancelToken = token;
        //     this.ignoreClassrooms = ignoreClassrooms;
        //     DebugData = new DebugData(algorithmName, true);
        //
        //     Mutations(prevEstimation);
        //
        //     return this;
        // }

        private int strategyChangeIterationCounter = 0;
        private int strategyChangeResultCounter = 0;
        private int strategy = 0;

        private void SelectStrategy(int resultShift)
        {
            strategyChangeIterationCounter++;
            strategyChangeResultCounter += resultShift;

            if(strategyChangeIterationCounter < 3)
                return;
            if (strategyChangeResultCounter > 1000)
            {
                strategyChangeIterationCounter = 0;
                strategyChangeResultCounter = 0;
                return;
            }

            if (strategy >= 3)
                strategy = 0;
            else
                strategy++;
            strategyChangeIterationCounter = 0;
            strategyChangeResultCounter = 0;
        }

        private void GeneticAlgorithm(int iteration, Individual individual, IReadOnlyList<ScheduleGenome>? hgtDonors, List<Individual>? output = null)
        {
            // Genome snapshots and delta events are only needed by the live
            // search (HGT/delta transfer). Strategic-action forks discard their
            // offspring, so skip this expensive bookkeeping there.
            ScheduleGenome? beforeGenome = null;
            if (!_collectingStrategicAction && !Parameters.ItcSkipGenomeDelta)
            {
                // Rebuilding a genome over every slot costs ~12000 copies per iteration on
                // lums and only feeds HGT/delta transfer, which the itc runs never read.
                beforeGenome = ScheduleGenome.FromSlots(
                    individual.Slots.Values.Where(x => x.IsAssigned).Select(x => x.ScheduleSlot),
                    individual.currentEstimation);
            }
            if (hgtDonors is { Count: > 0 } && iteration % 10 == 0)
            {
                var before = individual.Estimate();
                if (individual.TryApplyHgt(hgtDonors, Parameters.HgtAttempts, out var after))
                    logger.LogInformation($"HGT: прийнято {before} -> {after}");
                return;
            }

            // паралельні лінії: потомки йдуть у ВЛАСНИЙ список лінії (не в
            // спільне newGeneration — race); sequential шлях лишає field
            output ??= newGeneration;
            var generationStart = output.Count;
            var scoreBeforeOperation = individual.currentEstimation;
            var opStopwatch = System.Diagnostics.Stopwatch.StartNew();

            // Трек B1: внутрішньопошуковий Room Polish (працює лише з точним
            // інкрементальним evaluator-ом і лише коли in-place дозволено).
            if (!_collectingStrategicAction && _canMutateInPlace &&
                Parameters.ItcRoomPolishPeriod > 0 &&
                iteration % Parameters.ItcRoomPolishPeriod == 0)
            {
                individual.TryRoomPolish(
                    Parameters.ItcRoomPolishMaxClasses,
                    Parameters.ItcDeterministicEnabled ? long.MaxValue : Parameters.ItcRoomPolishBudgetMs,
                    CurrentPlateauSlack());
            }

            int operation;
            var metaArmIdx = -1;
            double[]? metaContext = null;

            if (_metaController != null &&
                !_collectingStrategicAction &&
                Parameters.OnlyOperation < 0 &&
                string.IsNullOrWhiteSpace(_strategicPortfolioOverride))
            {
                lock (_metaControllerLock)
                {
                    if (Math.Abs(iteration - _lastTopoSampleIter) >= 20)
                    {
                        var (d0, d2) = individual.SampleTopologyContext(16);
                        _cachedD0Frac = d0;
                        _cachedD2Frac = d2;
                        _lastTopoSampleIter = iteration;
                    }
                    var elapsedFrac = _runStopwatch.Elapsed.TotalSeconds / Math.Max(1.0, Parameters.TimeoutInSeconds);
                    metaContext = _metaController.BuildContext(
                        elapsedFrac, _liveStagnation, _liveBestStagnation, _cachedD0Frac, _cachedD2Frac);
                    metaArmIdx = _metaController.SelectAction(metaContext, iteration, _liveStagnation, _random);
                }

                var metaAction = _metaController.Actions[metaArmIdx];
                operation = metaAction.Operation;
                if (Models.Genetic.Individual.ItcMoveDiag.Enabled)
                    Models.Genetic.Individual.ItcMoveDiag.OpTag = operation;
                if (operation == 13)
                    PopulationClusterRuinRepair(individual, output, metaAction.SubFamily, metaAction.MinK, metaAction.MaxK);
                else
                    _operations.Run(operation, individual, output);
            }
            else
            {
                operation = ChooseOperation(iteration, individual);
                if (Models.Genetic.Individual.ItcMoveDiag.Enabled)
                    Models.Genetic.Individual.ItcMoveDiag.OpTag = operation;
                _operations.Run(operation, individual, output);
            }

            // 2C-fix3: замір ЛИШЕ головного оператора блоку (добивка OP:9..12 іде пізніше й у
            // reward цієї ручки не входить). Клони в output теж враховуємо: OP:9..12 та OP:13
            // повертають покращення саме так, а не через currentEstimation.
            if (_metaPrimaryPending && _metaBlockArm >= 0)
            {
                _metaPrimaryPending = false;
                _metaPrimaryMeasured = true;
                int bestAfterPrimary = CurrentMetaEstimate(individual);
                for (int gi = generationStart; gi < output.Count; gi++)
                    bestAfterPrimary = Math.Max(bestAfterPrimary, output[gi].currentEstimation);
                _metaPrimaryDelta = bestAfterPrimary - _metaBlockScoreBefore;
                _metaPrimaryMs = Math.Max(1,
                    (System.Diagnostics.Stopwatch.GetTimestamp() - _metaBlockStartTs) * 1000
                    / System.Diagnostics.Stopwatch.Frequency);
            }

            // Mirror repair: the scope of one operator starts and ends with a DTO that agrees
            // with the evaluator. Several legacy writers (ApplySynchronizedDomainPatternGenetic,
            // the series re-assign paths) place a slot without a classroom, so the evaluator is
            // the only place that knows the room. Reconciling here costs one pass over the
            // slots per operator and removes the drift at a single point instead of at every
            // writer; it is a no-op when the ITC evaluator is not in play (tg-* runs).
            // 2C-fix: класовий скан лишаємо (він ловить і легасі-письменники, які не позначають
            // класи dirty), але без forceIndexRebuild: повний RebuildClassroomIndex() на
            // КОЖНОМУ операторі — це і був −34 % ітерацій у 20c71c0. Тепер індекс
            // перебудовується лише коли DTO реально змінився (changed > 0).
            individual._itcEvaluator?.SyncOwnerRoomsFromEvaluator(forceIndexRebuild: false);

            if (Models.Genetic.Individual.ItcMoveDiag.Enabled)
                Models.Genetic.Individual.ItcConsistency.Check(individual, $"OP:{operation}");

            opStopwatch.Stop();
            var scoreAfterOperation = output
                .Skip(generationStart)
                .Select(x => x.currentEstimation)
                .DefaultIfEmpty(scoreBeforeOperation)
                .Max();

            if (Models.Genetic.Individual.ItcMoveDiag.Enabled)
                Models.Genetic.Individual.ItcMoveDiag.Outcome(scoreAfterOperation - scoreBeforeOperation);

            if (metaArmIdx >= 0 && metaContext != null && _metaController != null)
            {
                var neutralChanged = output.Count > generationStart && scoreAfterOperation == scoreBeforeOperation;
                var opMs = opStopwatch.ElapsedMilliseconds;
                lock (_metaControllerLock)
                {
                    _metaController.Update(
                        metaArmIdx,
                        metaContext,
                        scoreAfterOperation - scoreBeforeOperation,
                        opMs,
                        neutralChanged);
                    _lastMetaArmIdx = metaArmIdx;
                    _lastMetaContext = metaContext;
                    _lastMetaOpMs = opMs;
                }
            }
            if (!_collectingStrategicAction)
            {
                // Слот 7 має ВЛАСНУ статистику (масиви 9) — ремап 7→6 був легаси
                // 7-слотових масивів і ЛАМАВ warm-start SelectOperation:
                // attempts[7] ніколи не інкрементувався → warm-start повертав op 7
                // вічно, і op 8 (hotspot) не отримував жодного прогону
                // (монокультура chain у 114217/121008).
                var trackedOperation = operation;
                // OP:17/18 (ручки мета-солвера 2B) не мають власних слотів у масивах статистики
                // (вони розміром під історичні 9) — рахуємо їх, лише якщо слот існує.
                bool tracked = trackedOperation >= 0 && trackedOperation < operationAttempts.Length;
                if (tracked)
                {
                    operationAttempts[trackedOperation]++;
                    operationMilliseconds[trackedOperation] += opStopwatch.ElapsedMilliseconds;
                    operationRewards[trackedOperation] += Math.Max(0, scoreAfterOperation - scoreBeforeOperation);
                    logger.LogInformation($"OP:{trackedOperation} time:{opStopwatch.ElapsedMilliseconds}ms reward:{Math.Max(0, scoreAfterOperation - scoreBeforeOperation)} attempts:{operationAttempts[trackedOperation]} totalReward:{operationRewards[trackedOperation]}");
                }

                // Спринт 2B: зворотний зв'язок мета-солвера. Той самий дельта-ест, що вже
                // порахований для статистики операторів, перетворюється на «цінність за мс»
                // (ITC — через NormalizeDeltaEst, AcaTime — через власну шкалу) і оновлює
                // голову тієї ручки, яка цей хід зробила.
                if (_metaArmOpen && _metaArm >= 0 &&
                    (_jevJepaMeta != null || _ucbMeta != null || Parameters.JevJepaMetaFixedRotation))
                {
                    Span<float> zAfterMeta = stackalloc float[Diagnostics.OnlineJevJepaMetaController.Dim];
                    bool haveZ = Diagnostics.OnlineRuinJepa.TryGetLastConflictState(zAfterMeta);
                    int deltaEst = scoreAfterOperation - scoreBeforeOperation;
                    long metaMs = Parameters.ItcDeterministicEnabled ? 1 : opStopwatch.ElapsedMilliseconds;
                    double rewardPerMs = MetaRewardPerMs(deltaEst, scoreBeforeOperation, metaMs);
                    if (_jevJepaMeta != null)
                    {
                        _jevJepaMeta.Update(
                            _metaArm, _metaContextAtOpen,
                            haveZ ? zAfterMeta : default,
                            rewardPerMs, metaMs,
                            improved: deltaEst > 0);
                    }
                    else if (_ucbMeta != null)
                    {
                        _ucbMeta.Record(_metaArm, rewardPerMs);
                    }
                    _metaArmOpen = false;
                    // Басейно-відкриваючі ручки відкривають вікно відкладеного кредиту.
                    if (_jevJepaMeta != null && IsBasinOpeningArm(_metaArm))
                    {
                        _metaCreditArm = _metaArm;
                        _metaCreditIteration = _searchIterations;
                        _metaCreditMs = _runStopwatch.ElapsedMilliseconds;
                        _metaCreditPending = true;
                        _metaContextAtOpen.CopyTo(_metaCreditContext, 0);
                    }
                }

                // Keep the zero-overhead path when dataset collection is off.
                // The runtime gate also needs recent search dynamics, so keep
                // the ring populated for controller/collector modes.
                if (_snapshotWriter != null ||
                    Parameters.RuntimeControllerEnabled ||
                    Parameters.StrategicActionsEnabled ||
                    Parameters.CandidateCollectionEnabled)
                {
                    lock (_recentOpsLock)
                    {
                        _recentOperations.Enqueue(new RecentOperationInfo
                        {
                            Iteration = iteration,
                            Operation = trackedOperation,
                            OperationName = SnapshotWriter.OperationName(trackedOperation),
                            Milliseconds = opStopwatch.ElapsedMilliseconds,
                            Reward = Math.Max(0, scoreAfterOperation - scoreBeforeOperation),
                            ScoreBefore = scoreBeforeOperation,
                            ScoreAfter = scoreAfterOperation,
                            Accepted = scoreAfterOperation > scoreBeforeOperation
                        });
                        while (_recentOperations.Count > RecentOperationsCapacity)
                            _recentOperations.Dequeue();
                    }
                }
            }

            if (_collectingStrategicAction || beforeGenome == null)
                return;

            foreach (var offspring in output)
            {
                var afterGenome = ScheduleGenome.FromSlots(
                    offspring.Slots.Values.Where(x => x.IsAssigned).Select(x => x.ScheduleSlot),
                    offspring.currentEstimation);
                var delta = ScheduleDeltaEvent.FromDifference(beforeGenome, afterGenome, "GeneticOperation");
                if (delta != null)
                    offspring.AddDeltaEvent(delta);
            }
        }

        /// <summary>
        /// Operation selection for the live search and for strategic forks.
        /// The optional <see cref="_strategicPortfolioOverride"/> is only set
        /// while a switch_portfolio action is being measured; it never leaks
        /// into the live search.
        /// </summary>
        private bool MetaSolverActive =>
            Parameters.JevJepaMetaEnabled || Parameters.UcbMetaBanditEnabled || Parameters.JevJepaMetaFixedRotation;

        // ---- 2C: рівночасові макро-блоки ------------------------------------------

        /// <summary>Бюджет блоку в мс: ITC 15 мс (Room Polish 12 мс, Joint Burst 20 мс), AcaTime 22 мс.</summary>
        private static int MetaBlockBudgetMsFor(bool itc, int arm)
        {
            if (itc)
            {
                if (arm == 5) return 20;
                return arm == 4 ? 12 : 15;
            }
            // AcaTime: обидві ручки рівночасові (~20–25 мс). Arm 1 містить OP:13, тому бюджет
            // трохи більший — але сам OP:13 викликається з урізаними attempts/candCap, інакше
            // блок розтягувався до 202 мс (виміряно в 2644404).
            return arm == 1 ? 25 : 20;
        }

        private int CurrentMetaEstimate(Individual individual)
        {
            int est = individual.currentEstimation;
            return est == int.MinValue ? individual.Estimate() : est;
        }

        private void OpenMetaBlock(int arm, ReadOnlySpan<float> ctx, Individual individual, long nowTs)
        {
            // Перший блок: визначаємо реальну кількість ручок і статичну насиченість сітки.
            // Parameters.Adapter тут не годиться (у наших прогонах Adapter=itc стоїть і на
            // AcaTime-снапшотах) — справжній дискримінатор це наявність ITC-evaluator-а.
            if (!_metaSaturationSet)
            {
                _metaSaturationSet = true;
                var eval0 = individual.ItcEvaluatorOrNull;
                int arms = eval0 != null ? 6 : 2;
                _jevJepaMeta?.SetActiveArms(arms);
                _ucbMeta?.SetActiveArms(arms);
                if (_jevJepaMeta != null && eval0 != null)
                    _jevJepaMeta.InstanceSaturation = InstanceSaturation(eval0.Model);
            }
            _metaArm = arm;
            _metaBlockArm = arm;
            _metaBlockOpen = true;
            _metaBlockFills = 0;
            _metaBlockStartTs = nowTs;
            _metaBlockScoreBefore = CurrentMetaEstimate(individual);
            ctx.CopyTo(_metaContextAtOpen);
            int budgetMs = MetaBlockBudgetMsFor(_itcMeta, arm);
            // Smooth large-instance scaling: 500 classes -> 20 ms, 700 -> 22 ms,
            // 2641 -> 41 ms. No dataset-specific threshold.
            if (_itcMeta && arm == 5)
            {
                var eval5 = individual.ItcEvaluatorOrNull;
                if (eval5 != null)
                    budgetMs = Math.Clamp(15 + eval5.Model.ClassCount / 100, 20, 45);
            }
            // Ручка, що давно не дає нового best, стає дешевим зондом (~2 % бюджету), щоб
            // OP:15 slack не з'їдав tg-пошук; корисна подія одразу повертає повний бюджет.
            if (arm == 2 || (!_itcMeta && arm == 4))
            {
                int minBudget = _itcMeta ? 2 : 4;
                if (_metaArmNoWin[arm] >= 30 && budgetMs > minBudget)
                    budgetMs = minBudget;
            }
            _metaPrimaryPending = true;
            _metaPrimaryMeasured = false;
            double tsPerMs = System.Diagnostics.Stopwatch.Frequency / 1000.0;
            _metaBlockDeadlineTs = nowTs + (long)(budgetMs * tsPerMs);
            // ItcDeterministicEnabled забороняє рішення за wall-clock: два прогони одного сіда
            // інакше обирають різні ручки вже на 16-й ітерації (блок закривався на різному fill).
            _metaBlockFillCap = Parameters.ItcDeterministicEnabled ? MetaDeterministicBlockFills : 0;
        }

        /// <summary>Закриває блок: один reward за весь блок (реальний час і реальна дельта).</summary>
        private void CloseMetaBlock(Individual individual)
        {
            _metaBlockOpen = false;
            int arm = _metaBlockArm;
            _metaBlockArm = -1;
            if (arm < 0)
                return;
            long nowTs = System.Diagnostics.Stopwatch.GetTimestamp();
            long elapsedMs = Math.Max(1, (nowTs - _metaBlockStartTs) * 1000 / System.Diagnostics.Stopwatch.Frequency);
            int after = CurrentMetaEstimate(individual);
            int delta = _metaPrimaryMeasured ? _metaPrimaryDelta : after - _metaBlockScoreBefore;
            long primaryMs = _metaPrimaryMeasured ? _metaPrimaryMs : elapsedMs;
            // Детермінований режим: reward не має залежати від швидкодії машини.
            if (Parameters.ItcDeterministicEnabled)
                primaryMs = 1;
            _metaPrimaryMeasured = false;
            if (_jevJepaMeta != null || _ucbMeta != null)
            {
                Span<float> zAfter = stackalloc float[Diagnostics.OnlineJevJepaMetaController.Dim];
                bool haveZ = Diagnostics.OnlineRuinJepa.TryGetLastConflictState(zAfter);
                double rewardPerMs = MetaRewardPerMs(delta, _metaBlockScoreBefore, primaryMs);
                if (_jevJepaMeta != null)
                    _jevJepaMeta.Update(
                        arm, _metaContextAtOpen, haveZ ? zAfter : default,
                        rewardPerMs, primaryMs, improved: delta > 0);
                else
                    _ucbMeta!.Record(arm, rewardPerMs);
            }
            _metaArmNoWin[arm] = delta > 0 ? 0 : _metaArmNoWin[arm] + 1;
            if (_jevJepaMeta != null && IsBasinOpeningArm(arm) && delta != 0)
            {
                _metaCreditArm = arm;
                _metaCreditIteration = _searchIterations;
                _metaCreditMs = _runStopwatch.ElapsedMilliseconds;
                _metaCreditPending = true;
                _metaContextAtOpen.CopyTo(_metaCreditContext, 0);
            }
        }

        /// <summary>
        /// Drops an open block without crediting the controller. Used when the schedule fell
        /// into the infeasible Phase-1 regime: the score delta of that transition is not a
        /// meaningful block reward for any arm.
        /// </summary>
        private void AbortMetaBlock()
        {
            _metaBlockOpen = false;
            _metaBlockArm = -1;
            _metaPrimaryPending = false;
            _metaPrimaryMeasured = false;
            _metaBlockFills = 0;
        }

        // ── Крок 1 (JOINT-CLASS-META-PLAN): Adaptive Fast Filler / Early Block Close ──
        // На lums OP:9..12 спалювали 94 % бюджету блоку з нульовою нагородою (OP:11 — 49 мс,
        // OP:12 — 160 мс на виклик), а на tg ті самі оператори коштують 0.06–1.56 мс і дають
        // нагороду. Тому право на філер вирішує вже наявна телеметрія оператора.
        private const int MetaFillerMinAttempts = 3;
        private const double MetaFillerSlowMs = 8.0;
        // Перший виклик оператора на tg коштує ~20 мс (JIT/холодні кеші), тож 3-викличний
        // семпл давав avg 8.33 мс і вимикав OP:9, який далі працює за 0.13 мс. 50 мс сумарного
        // часу — це вже кілька викликів, а не один холодний старт.
        private const double MetaFillerSlowMinTotalMs = 50.0;
        private const int MetaFillerDeadAttempts = 20;
        private const double MetaFillerRewardlessMs = 2.0;
        // Друга умова не має спрацьовувати на 20 дешевих викликах: на tg OP:12 у перших 20
        // викликах коштує ~70 мс із нульовою нагородою, але далі заробляє (у базі 208 нагород
        // за 4.5k викликів). 100 мс сумарного часу — це ~40–50 викликів, тобто вже чесна вибірка.
        private const double MetaFillerRewardlessMinTotalMs = 100.0;

        /// <summary>
        /// Чи варто витрачати блок на цей філер. Детермінований режим дивиться ЛИШЕ на
        /// лічильники спроб/нагород: wall-clock у ньому заборонений, інакше два прогони
        /// одного сіда розходяться на першому ж повільному виклику.
        /// </summary>
        private bool IsMetaFillerAllowed(int op)
        {
            // AcaTime (не ITC) лишається байт-у-байт як був.
            if (!_itcMeta)
                return true;
            // OP:18 не має власного слота в масивах телеметрії (вони розміром під 0..16),
            // тож «невідомий» оператор вважаємо ще не пробуваним (< 3 спроб).
            if (op < 0 || op >= operationAttempts.Length)
                return true;
            int attempts = operationAttempts[op];
            if (attempts == 0)
                return true;
            double rewards = operationRewards[op];
            if (Parameters.ItcDeterministicEnabled)
                return !(attempts >= MetaFillerDeadAttempts && rewards <= 0.0);
            double avgMs = (double)operationMilliseconds[op] / attempts;
            if (attempts >= MetaFillerMinAttempts && avgMs > MetaFillerSlowMs &&
                operationMilliseconds[op] >= MetaFillerSlowMinTotalMs)
                return false;
            return !(attempts >= MetaFillerDeadAttempts && rewards <= 0.0 && avgMs > MetaFillerRewardlessMs &&
                     operationMilliseconds[op] >= MetaFillerRewardlessMinTotalMs);
        }

        /// <summary>
        /// Дешева добивка в межах блоку: та сама швидка родина, що й у «швидких» ручках.
        /// Для ITC непридатні за телеметрією оператори пропускаються; коли жодного не
        /// лишилося — false, і блок закривається достроково (див. <see cref="ChooseOperation"/>).
        /// </summary>
        private bool TryMetaFillerOperation(int arm, int fill, out int operation)
        {
            if (!_itcMeta)
            {
                // AcaTime: обидві ручки добивають блок циклом itc4 (OP:9..12); Arm 1 робить це
                // після одного OP:13, тобто «OP:13 + 10 мс дотискання» замість окремої ручки.
                operation = 9 + (fill % 4);
                return true;
            }
            // Arm 0: одна легка полірівка кімнат усередині блоку, решта — OP:9..12.
            if (arm == 0 && fill == 5 && IsMetaFillerAllowed(18))
            {
                operation = 18;
                return true;
            }
            int start = fill % 4;
            for (int step = 0; step < 4; step++)
            {
                int candidate = 9 + ((start + step) % 4);
                if (!IsMetaFillerAllowed(candidate))
                    continue;
                operation = candidate;
                return true;
            }
            operation = -1;
            return false;
        }

        /// <summary>
        /// П'ять ручок одного мета-солвера, замаплені на наявні оператори. Мапа різна для
        /// адаптерів, але режим і контролер — ті самі, тож на будь-якому датасеті працює один
        /// CLI-прапорець.
        /// </summary>
        private int MapMetaArmToOperation(int arm, int iteration, Individual individual)
        {
            bool itc = individual.ItcEvaluatorOrNull != null;
            if (itc)
            {
                switch (arm)
                {
                    case 0: return PickAllowedItcCheapOperation(iteration); // OP:9..12 (лише придатні)
                    case 1: return 14;                            // OP:14 macro-LNS
                    case 2: return 15;                            // OP:15 TimeSwap (+ slack всередині)
                    case 3: return 17;                            // JEPA Cluster Ruin
                    case 4: return 18;                            // Room Polish
                    default: return 20;                           // Class-Level Joint LAHC Burst
                }
            }
            // AcaTime, 2 ручки: Arm 0 — чистий цикл itc4, Arm 1 — 1 гібридний OP:13 (у мета-режимі
            // JEPA+struct 6+6; у ga_ucb — звичайний OP:13, бо JEPA вмикає лише JevJepaMetaEnabled).
            if (arm == 1)
                return 13;
            return 9 + (iteration % 4);
        }

        /// <summary>
        /// Головний оператор Arm 0 — той самий цикл OP:9..12, але з тим самим фільтром, що й
        /// добивка: непридатний за телеметрією оператор не запускаємо навіть як primary.
        /// На lums після фільтра добивки OP:12 усе ще давав 40–64 % часу саме як primary
        /// (~190 мс/виклик, 0 нагороди). Коли вся родина мертва, Arm 0 віддає найдешевшу
        /// локальну роботу (OP:18 Room Polish, ~1 мс), а не палить блок на 160-мс операторі.
        /// </summary>
        private int PickAllowedItcCheapOperation(int iteration)
        {
            int start = iteration % 4;
            for (int step = 0; step < 4; step++)
            {
                int op = 9 + ((start + step) % 4);
                if (IsMetaFillerAllowed(op))
                    return op;
            }
            return 18;
        }

        /// <summary>
        /// x_meta ∈ R^24: Z_s (останній живий конфліктний стан) + dyn ∈ R^8 з ковзного вікна
        /// останніх ітерацій. Дешево: жодного скану розкладу, лише лічильники пошуку й
        /// закешований Z.
        /// </summary>
        private ReadOnlySpan<float> BuildMetaContext(Individual individual, int iteration, int stagnation)
        {
            var ctx = _metaContext;
            Array.Clear(ctx);
            if (individual.ItcEvaluatorOrNull != null)
                Diagnostics.OnlineRuinJepa.TryGetLastConflictState(ctx);
            var eval = individual.ItcEvaluatorOrNull;
            long attempts = 0, rewards = 0;
            for (int op = 9; op < operationAttempts.Length; op++)
            {
                attempts += operationAttempts[op];
                rewards += (long)Math.Max(0.0, operationRewards[op]);
            }
            ctx[16] = eval != null && eval.CurrentHardViolations > 0 ? 1f : 0f;      // hardBlockedFrac
            ctx[17] = eval != null && eval.RoomConflicts > 0 ? 1f : 0f;              // roomBlockedFrac
            ctx[18] = attempts > 0 ? (float)Math.Min(1.0, (double)rewards / Math.Max(1, attempts) / 1e5) : 0f;
            ctx[19] = (float)(Math.Log(1.0 + Math.Max(0, stagnation)) / 6.0);
            ctx[20] = _metaLatentVelocity;
            float emaUseful = 0.25f;
            var throttled = Diagnostics.OnlineRuinJepa.ThrottleForTests;
            if (throttled != null) emaUseful = (float)throttled.EmaUseful;
            ctx[21] = emaUseful;
            ctx[22] = CurrentPlateauSlack() > 0 ? 1f : 0f;
            // У детермінованому режимі прогрес не можна міряти стіною-годинником: саме це
            // розводило два прогони одного сіда на 16-й ітерації.
            ctx[23] = !Parameters.ItcDeterministicEnabled && Parameters.TimeoutInSeconds > 0
                ? (float)Math.Clamp(_runStopwatch.Elapsed.TotalSeconds / Parameters.TimeoutInSeconds, 0.0, 1.0)
                : 0f;
            return ctx;
        }

        private float _metaLatentVelocity;

        /// <summary>Reward за мілісекунду для контролера: нормований дельта-ест / час ручки.</summary>
        /// <summary>Ручки, що відкривають новий басейн: OP:15 slack, JEPA-ruin (ITC) та OP:13 (AcaTime).</summary>
        /// <summary>
        /// Частка класів, у яких сітка справді затиснута: >= 6 hard-партнерів або <= 2 кандидатів.
        /// lums ≈ 0.9 (виміряно: 90.8 % поодиноких ходів hard-заблоковані), tg — низька.
        /// </summary>
        private static double InstanceSaturation(Services.CheapEval.ItcProblemModel model)
        {
            if (model.ClassCount <= 0)
                return 0.5;
            int sat = 0;
            for (int ci = 0; ci < model.ClassCount; ci++)
            {
                int hard = model.HardNonRoomPairsOfClass[ci].Length;
                int cands = model.CandOff[ci + 1] - model.CandOff[ci];
                if (hard >= 6 || cands <= 2)
                    sat++;
            }
            return (double)sat / model.ClassCount;
        }

        private bool IsBasinOpeningArm(int arm)
        {
            if (arm < 0)
                return false;
            // ITC: OP:15 (slack) і JEPA-Ruin відкривають басейн. AcaTime (2 ручки): це Arm 1 —
            // саме OP:13, після якого ремонт дотискає score в наступних блоках.
            return _itcMeta ? (arm == 2 || arm == 3) : (arm == 1);
        }

        private double MetaRewardPerMs(int delta, int before, long elapsedMs)        {
            if (delta <= 0)
                return 0.0;
            double norm = Parameters.JevJepaMetaEnabled && _itcMeta
                ? OnlineBasinJevModel.NormalizeDeltaEst(before + delta, before)
                : delta / Math.Max(100.0, Math.Abs((double)before) * 0.01);
            double perMs = norm / Math.Max(1.0, elapsedMs / 10.0);
            return Math.Clamp(perMs, 0.0, 3.0);
        }

        private bool _itcMeta;

        private readonly float[] _metaPrevZ = new float[Diagnostics.OnlineJevJepaMetaController.Dim];

        /// <summary>1 − dot(Z_now, Z_prev16): наскільки швидко рухається конфліктний стан.</summary>
        private float ComputeLatentVelocity(ReadOnlySpan<float> ctx)
        {
            double dot = 0.0;
            for (int i = 0; i < _metaPrevZ.Length; i++)
            {
                dot += (double)ctx[i] * _metaPrevZ[i];
                _metaPrevZ[i] = ctx[i];
            }
            return (float)Math.Clamp(1.0 - dot, 0.0, 2.0) * 0.5f;
        }

        private int ChooseOperation(int iteration, Individual individual)
        {
            if (Parameters.OnlyOperation >= 0)
                return Parameters.OnlyOperation;

            // OP:19: рідкісний важкий блок поверх будь-якого розкладу ручок. Період 72 лишає
            // ~1.4 % ітерацій, тож швидкість ga_base (і живий ILS) не змінюється, а сам
            // оператор у дефолтній конфігурації ("none") не існує.
            if (!_collectingStrategicAction &&
                Parameters.ItcMultiCliquePeriod > 0 &&
                Parameters.ItcMultiCliqueMode != "none" &&
                iteration > 0 &&
                iteration % Parameters.ItcMultiCliquePeriod == 0 &&
                individual.ItcEvaluatorOrNull != null)
                return 19;

            if (MetaSolverActive && !_collectingStrategicAction)
            {
                _itcMeta = individual.ItcEvaluatorOrNull != null;
                if (_itcMeta)
                {
                    // Phase 1: an infeasible schedule has no point in spending time on
                    // OP:14/15/18 (they all require a hard/room-clean state). Route every
                    // block to OP:20 until the detached shadow reaches 0/0; then the normal
                    // OnlineJevJepaMetaController takes over again.
                    var infEval = individual.ItcEvaluatorOrNull;
                    if (infEval != null)
                    {
                        infEval.FlushDirtyInScan();
                        if (infEval.CurrentHardViolations > 0 || infEval.CurrentRoomConflicts > 0)
                        {
                            if (_metaBlockOpen)
                                AbortMetaBlock();
                            return 20;
                        }
                    }
                }
                long nowTs = System.Diagnostics.Stopwatch.GetTimestamp();
                // 2C: середина блоку — віддаємо дешеву добивку, поки не вичерпано бюджет;
                // саме це вирівнює час ручок (0.5 мс OP:9..12 проти 25 мс OP:14/OP:13).
                // Крок 1: якщо всі швидкі філери вже виміряні як мертві (lums: OP:11/OP:12 по
                // 49/160 мс із нульовою нагородою), блок закривається достроково і його бюджет
                // дістається наступній ручці замість повторного спалення на OP:9..12.
                // У детермінованому режимі бюджет блоку — лічильник філерів, а не дедлайн.
                bool blockHasBudget = _metaBlockOpen &&
                    (_metaBlockFillCap > 0
                        ? _metaBlockFills < _metaBlockFillCap
                        : nowTs < _metaBlockDeadlineTs);
                if (blockHasBudget)
                {
                    int nextFill = _metaBlockFills + 1;
                    if (TryMetaFillerOperation(_metaBlockArm, nextFill, out int fillerOp))
                    {
                        _metaBlockFills = nextFill;
                        return fillerOp;
                    }
                    CloseMetaBlock(individual);
                }
                else if (_metaBlockOpen)
                    CloseMetaBlock(individual);
                var ctx = BuildMetaContext(individual, iteration, stagnation: _liveStagnation);
                int arm;
                if (Parameters.JevJepaMetaFixedRotation)
                {
                    arm = iteration % Diagnostics.OnlineJevJepaMetaController.Arms;
                }
                else if (_ucbMeta != null)
                {
                    _ucbMeta.NoteIteration(iteration);
                    arm = _ucbMeta.SelectArm();
                }
                else if (_jevJepaMeta != null)
                {
                    _jevJepaMeta.NoteIteration(iteration);
                    var throttled = Parameters.JevJepaMetaEnabled
                        ? Diagnostics.OnlineRuinJepa.ThrottleForTests
                        : null;
                    // Ручка ruin поважає P_useful: при активному cooldown її не пропонуємо.
                    Func<int, bool>? allow = null;
                    if (throttled != null && throttled.Interval > 1)
                    {
                        int ruinArm = _itcMeta ? 3 : 4;
                        allow = a => a != ruinArm || throttled.ShouldCall(iteration);
                    }
                    double stagnationNorm = Math.Clamp(Math.Log(1.0 + Math.Max(0, _liveStagnation)) / 6.0, 0.0, 1.0);
                    arm = _jevJepaMeta.SelectArm(ctx, stagnationNorm, _random);
                }
                else
                {
                    arm = iteration % Diagnostics.OnlineJevJepaMetaController.Arms;
                }
                OpenMetaBlock(arm, ctx, individual, nowTs);
                // Латентна швидкість для наступного контексту: 1 − dot(Z_now, Z_prev).
                _metaLatentVelocity = ComputeLatentVelocity(ctx);
                return MapMetaArmToOperation(arm, iteration, individual);
            }

            if (!string.IsNullOrWhiteSpace(_strategicPortfolioOverride))
            {
                if (string.Equals(_strategicPortfolioOverride, "itc", StringComparison.OrdinalIgnoreCase))
                {
                    var nItc = Math.Clamp(3 + Math.Max(0, Parameters.ExtraItcOperators - 3), 3, 5);
                    return 9 + (iteration % nItc);
                }
                if (string.Equals(_strategicPortfolioOverride, "series", StringComparison.OrdinalIgnoreCase))
                    return iteration % 9;
            }

            if (string.Equals(Parameters.Adapter, "itc", StringComparison.OrdinalIgnoreCase))
            {
                if (Parameters.ExtraItcOperators >= 6 && Parameters.ItcPeriodicFairDispatch)
                    return ChooseOperationFair(iteration, individual);
                if (Parameters.ExtraItcOperators >= 6)
                {
                    // OP:16 only runs while the schedule is still hard-infeasible; it
                    // takes precedence because no improving search can start before
                    // the hard violations are gone.
                    // OP:16 can only pay on an infeasible schedule. Its period (3) divides
                    // OP:14's (36), so on lums it was also silently starving OP:14: it owned
                    // iteration 0, 36, 72, ... and OP:14 never ran even once.
                    bool repairUseful = !Parameters.ItcSkipUselessOps || NeedsFeasibilityRepair(individual);
                    if (repairUseful &&
                        Parameters.ItcFeasibilityRepairEnabled &&
                        Parameters.ItcFeasibilityRepairPeriod > 0 &&
                        iteration % Parameters.ItcFeasibilityRepairPeriod == 0)
                        return 16;
                    // OP:14 first: it owns its period (36 by default) and must not be
                    // preempted by OP:15, whose period (4 by default) divides it.
                    if (iteration % CurrentOp14Period() == 0)
                    {
                        // Крок 2a: skip OP:14 у пізній фазі прогону (де win-rate ~0).
                        if (Parameters.ItcMacroLnsMaxProgressFrac > 0 &&
                            Parameters.TimeoutInSeconds > 0 &&
                            _runStopwatch.ElapsedMilliseconds >
                            Parameters.ItcMacroLnsMaxProgressFrac * Parameters.TimeoutInSeconds * 1000.0)
                            return 9 + (iteration % 4);
                        return 14;
                    }
                    // OP:14 is starved when its period is a multiple of OP:16's. Lending it
                    // the OP:15 slot keeps it alive without touching any period.
                    if (Parameters.ItcSkipUselessOps &&
                        Parameters.ItcFeasibilityRepairEnabled &&
                        Parameters.ItcFeasibilityRepairPeriod > 0 &&
                        Parameters.ItcMacroLnsPeriod % Parameters.ItcFeasibilityRepairPeriod == 0 &&
                        iteration % Parameters.ItcFeasibilityRepairPeriod == Parameters.ItcFeasibilityRepairPeriod - 1)
                        return 14;
                    // OP:15 (opt-in) rides on its own period: it is the only operator
                    // that can move a hard-saturated grid (lums/iku), and it stays
                    // inside a budget.
                    if (Parameters.ItcTimeSwapEnabled &&
                        Parameters.ItcTimeSwapPeriod > 0 &&
                        iteration % Parameters.ItcTimeSwapPeriod == 0)
                        return 15;
                    return Parameters.ItcSkipUselessOps
                        ? PickUsefulFallback(iteration)
                        : 9 + (iteration % 4);
                }
                var nItc = Math.Clamp(3 + Math.Max(0, Parameters.ExtraItcOperators - 3), 3, 5);
                return 9 + (iteration % nItc);
            }

            return Parameters.AdaptiveOperationPortfolio
                ? SelectOperation()
                : iteration % (9 + Math.Clamp(Parameters.ExtraItcOperators, 0, 5));
        }

        /// <summary>
        /// Periodic dispatch without first-wins. Every operator whose period claims this
        /// iteration joins a queue, and the one that has waited longest is served. The
        /// historical chain let OP:16 (period 3) preempt OP:14 (period 36) on every single
        /// iteration OP:14 could have used, because 36 % 3 == 0.
        /// </summary>
        private int ChooseOperationFair(int iteration, Individual individual)
        {
            Span<int> claims = stackalloc int[3];
            int n = 0;
            bool repairUseful = !Parameters.ItcSkipUselessOps || NeedsFeasibilityRepair(individual);
            if (repairUseful &&
                Parameters.ItcFeasibilityRepairEnabled &&
                Parameters.ItcFeasibilityRepairPeriod > 0 &&
                iteration % Parameters.ItcFeasibilityRepairPeriod == 0)
                claims[n++] = 16;
            if (iteration % CurrentOp14Period() == 0 && !Op14TooLate())
                claims[n++] = 14;
            if (Parameters.ItcTimeSwapEnabled &&
                Parameters.ItcTimeSwapPeriod > 0 &&
                iteration % Parameters.ItcTimeSwapPeriod == 0)
                claims[n++] = 15;

            if (n == 0)
                return Parameters.ItcSkipUselessOps ? PickUsefulFallback(iteration) : 9 + (iteration % 4);

            int chosen = claims[0];
            long bestWait = iteration - _lastDispatchIteration[chosen];
            for (int i = 1; i < n; i++)
            {
                long wait = iteration - _lastDispatchIteration[claims[i]];
                if (wait > bestWait)
                {
                    bestWait = wait;
                    chosen = claims[i];
                }
            }
            _lastDispatchIteration[chosen] = iteration;
            return chosen;
        }

        private bool Op14TooLate()
            => Parameters.ItcMacroLnsMaxProgressFrac > 0 &&
               Parameters.TimeoutInSeconds > 0 &&
               _runStopwatch.ElapsedMilliseconds >
               Parameters.ItcMacroLnsMaxProgressFrac * Parameters.TimeoutInSeconds * 1000.0;

        /// <summary>
        /// True when the search itself (not the process) has used up
        /// <see cref="AlgorithmParams.TimeoutInSeconds"/>. Only enforced when
        /// <see cref="AlgorithmParams.ItcBudgetFromSearchStart"/> is on; otherwise the outer
        /// cancellation token keeps the historical behaviour.
        /// </summary>
        private bool SearchBudgetExceeded()
        {
            if (!Parameters.ItcBudgetFromSearchStart || Parameters.TimeoutInSeconds <= 0)
                return false;
            return _searchStopwatch.ElapsedMilliseconds >= Parameters.TimeoutInSeconds * 1000L;
        }

        /// <summary>
        /// True while the live schedule still carries a hard violation or a room conflict.
        /// Cheap (three cached counters); only used to decide whether OP:16 is worth a slot.
        /// </summary>
        private static bool NeedsFeasibilityRepair(Individual individual)
        {
            var eval = individual.ItcEvaluatorOrNull;
            if (eval == null)
                return true;
            return eval.CurrentHardViolations > 0 || eval.RoomConflicts > 0;
        }

        /// <summary>
        /// Rotation 9/10/11/12 (the itc fallback), skipping any operator that has already burned
        /// <see cref="AlgorithmParams.ItcUselessOpProbeCalls"/> calls without a single reward.
        /// On lums OP:10/OP:11/OP:12 spent 617 calls each for exactly zero.
        /// </summary>
        private int PickUsefulFallback(int iteration)
        {
            int historical = 9 + (iteration % 4);
            if (historical >= operationAttempts.Length)
                return historical;
            int probe = Math.Max(1, Parameters.ItcUselessOpProbeCalls);
            if (operationAttempts[historical] < probe || operationRewards[historical] > 0)
                return historical;
            for (int step = 1; step < 4; step++)
            {
                int op = 9 + ((iteration + step) % 4);
                if (op >= operationAttempts.Length)
                    continue;
                if (operationAttempts[op] < probe || operationRewards[op] > 0)
                    return op;
            }
            // Everything is rewardless: keep the historical rotation instead of collapsing
            // every slot onto one operator (OP:9 is the slowest and would eat the budget).
            return historical;
        }

        private int SelectOperation()
        {
            var opLimit = Parameters.ExtraItcOperators >= 5 ? 14 : 13;
            for (var operation = 0; operation < opLimit; operation++)
            {
                if (operationAttempts[operation] == 0)
                    return operation;
            }

            var totalAttempts = 0;
            var totalRewards = 0.0;
            for (var operation = 0; operation < opLimit; operation++)
            {
                totalAttempts += operationAttempts[operation];
                totalRewards += operationRewards[operation];
            }

            // ПЕР-ВИКЛИК (не per-ms!): per-ms фармить дешеві крихти (OP1
            // 7724 виклики, +6030 у 122747) — chain's дорогі структурні перемоги
            // виглядають погано за мс. Mean-per-call = цінність за можливість;
            // частота викликів сама балансує стіну-годинник.
            var scale = Math.Max(1d, totalRewards / Math.Max(1, totalAttempts));

            var bestOperation = 0;
            var bestValue = double.NegativeInfinity;
            for (var operation = 0; operation < opLimit; operation++)
            {
                var attempts = operationAttempts[operation];
                var meanReward = operationRewards[operation] / attempts;
                var exploration = 3d * Math.Sqrt(Math.Log(totalAttempts + 1d) / attempts);
                var value = meanReward / scale + exploration;
                if (value > bestValue)
                {
                    bestValue = value;
                    bestOperation = operation;
                }
            }

            return bestOperation;
        }

        public async Task<AlgorithmResultDTO> Run(
            CancellationToken token,
            bool ignoreClassrooms,
            IReadOnlyList<ScheduleGenome>? hgtDonors = null,
            bool kick = false,
            int? iterationsOverride = null)
        {
            cancelToken = token;
            PreparePrivateGeneticCache();
            _snapshotWriter = SnapshotWriter.TryCreate(Parameters, Root, logger);
            Diagnostics.BasinDiag.Init(Parameters.BasinDiagFile);
            Diagnostics.OnlineBasinEscape.Reset(Parameters);
            Diagnostics.OnlineRuinJepa.Reset(Parameters);
            Diagnostics.OnlineRuinJepaAcaTime.Reset(Parameters);
            // Спринт 2B: один контролер на прогін. Універсальний режим вмикає і латентні ручки
            // (JEPA-ruin на ITC, гібридний OP:13 на AcaTime) — без окремих прапорців під інстанс.
            _jevJepaMeta = null;
            _ucbMeta = null;
            Array.Clear(_metaPrevZ);
            _metaArm = -1;
            _metaArmOpen = false;
            _metaBlockOpen = false;
            _metaBlockArm = -1;
            _metaBlockFills = 0;
            _metaBlockFillCap = 0;
            _jointBurstState.Reset();
            Array.Clear(_metaArmNoWin);
            _metaArm4Visits = 0;
            _metaSaturationSet = false;
            _metaPrimaryPending = false;
            _metaPrimaryMeasured = false;
            _metaPrimaryDelta = 0;
            _metaPrimaryMs = 0;
            // 2C-fix2: ITC — 5 концентрованих ручок; AcaTime — РІВНО 2 чисті рівночасові ручки
            // (itc4-цикл і гібридний 6+6 JEPA+struct OP:13). П'ять ручок на AcaTime розмивали
            // itc4 на 4 частини, і виграш 2A (+106k / +6.7 %, 5/5) зникав.
            if (Parameters.JevJepaMetaEnabled)
                _jevJepaMeta = new Diagnostics.OnlineJevJepaMetaController();
            if (Parameters.UcbMetaBanditEnabled)
                _ucbMeta = new Diagnostics.Ucb1OperatorBandit();
            _runStopwatch.Restart();
            if (Parameters.ItcDeterministicEnabled)
                _random = new Random(Parameters.RandomSeed != 0 ? Parameters.RandomSeed : 12345);
            _searchStopwatch.Reset();
            Models.Genetic.Individual.ResetItcTelemetry();
            Models.Genetic.Individual.ItcConsistency.Reset();
            Services.CheapEval.ItcIncrementalEvaluator.ResetInitProfiling();
            Array.Fill(_lastDispatchIteration, -1L, 0, _lastDispatchIteration.Length);
            _searchIterations = 0;
            Interlocked.Exchange(ref _plateauSlackHotIters, 0);
            Interlocked.Exchange(ref _plateauSlackZeroIters, 0);
            Interlocked.Exchange(ref _plateauSlackMax, 0);
            _trajectoryLastMs = 0;
            _trajectoryWriter = null;
            _trajectoryPoints.Clear();
            _worldModel = null;
            _restartProbed = false;
            _restarts = 0;
            if (Parameters.TrajectoryEnabled && !string.IsNullOrWhiteSpace(Parameters.TrajectoryFile))
            {
                try
                {
                    var trajPath = Parameters.TrajectoryFile!;
                    var trajDir = Path.GetDirectoryName(Path.GetFullPath(trajPath));
                    if (!string.IsNullOrEmpty(trajDir))
                        Directory.CreateDirectory(trajDir);
                    _trajectoryWriter = new StreamWriter(trajPath, append: false) { AutoFlush = true };
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Trajectory writer failed to open {Path}", Parameters.TrajectoryFile);
                    _trajectoryWriter = null;
                }
            }
            _moveTransitionWriter = null;
            _moveLogGroupCount = 0;
            MoveJevJepaModel.ResetTelemetry();
            var hasBarrierMode = !string.IsNullOrWhiteSpace(Parameters.BarrierAcceptanceMode) &&
                                 !string.Equals(Parameters.BarrierAcceptanceMode, "none", StringComparison.OrdinalIgnoreCase);
            _barrierAcceptance = hasBarrierMode
                ? new NonMonotoneAcceptance(
                    Parameters.BarrierAcceptanceMode,
                    Parameters.BarrierHistoryLength,
                    Parameters.BarrierStagnationTrigger,
                    Parameters.BarrierEscapeHorizon,
                    Parameters.BarrierMaxDrop,
                    Parameters.BarrierDropScale,
                    Parameters.BarrierGdRiseRate)
                : null;
            _conflictMemory = Parameters.ConflictMemoryEnabled
                ? new ConflictMemory(Parameters.ConflictMemoryDecay)
                : null;
            _onlineLatentAdapter = Parameters.MoveJevJepaEnabled && Parameters.MoveJevJepaOnlineAdapterEnabled
                ? new OnlineLatentAdapter(Parameters.MoveJevJepaTtaForgetting, Parameters.MoveJevJepaTtaReg)
                : null;
            _latentTabuMemory = Parameters.MoveJevJepaEnabled &&
                                (Parameters.MoveJevJepaLatentIlsEnabled || _barrierAcceptance != null)
                ? new LatentTabuMemory()
                : null;
            _surrogateMetaGate = Parameters.MoveJevJepaEnabled &&
                                 Parameters.MoveJevJepaPortfolioEnabled &&
                                 Parameters.MoveJevJepaAutoGate
                ? new SurrogateMetaGate()
                : null;
            _onlineSeriesMemory = Parameters.MoveJevJepaSeriesMemoryEnabled
                ? new OnlineSeriesMemory()
                : null;
            _liveStagnation = 0;
            _liveBestStagnation = 0;
            _cachedD0Frac = 0.0;
            _cachedD2Frac = 0.0;
            _lastTopoSampleIter = -1000;
            _lastMetaArmIdx = -1;
            _lastMetaContext = null;
            _lastMetaOpMs = 0;
            _metaController = Parameters.MetaControllerEnabled
                ? new ContextualMetaController(
                    BuildMetaActions(),
                    Parameters.MetaControllerGamma,
                    Parameters.MetaControllerBeta,
                    Parameters.MetaControllerCostAlpha)
                : null;
            if (Parameters.MoveJevJepaEnabled)
            {
                var preloadedMoveJepa = MoveJevJepaModel.TryLoad(Parameters.MoveJevJepaModelFile);
                if (preloadedMoveJepa == null)
                    logger.LogWarning("MoveJevJepaEnabled is true, but model could not be loaded from {Path}", Parameters.MoveJevJepaModelFile);
            }
            if (Parameters.MoveLogEnabled && !string.IsNullOrWhiteSpace(Parameters.MoveLogFile))
            {
                try
                {
                    var movePath = Parameters.MoveLogFile!;
                    var moveDir = Path.GetDirectoryName(Path.GetFullPath(movePath));
                    if (!string.IsNullOrEmpty(moveDir))
                        Directory.CreateDirectory(moveDir);
                    _moveTransitionWriter = new StreamWriter(movePath, append: false) { AutoFlush = true };
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "MoveLog writer failed to open {Path}", Parameters.MoveLogFile);
                    _moveTransitionWriter = null;
                }
            }
            _snapshotCount = 0;
            _counterfactualElapsedMs = 0;
            _strategicCount = 0;
            _strategicElapsedMs = 0;
            _lastStrategicActionMs = 0;
            _strategicPortfolioOverride = null;
            _lastStrategicAction = null;
            _candidateCount = 0;
            _candidateElapsedMs = 0;
            _lastCandidateMs = 0;
            _strategicActions = StrategicActionParser.Parse(
                Parameters.StrategicActionSet, Parameters.Adapter, Parameters.StrategicActionBudgetMs);
            _runtimeControllerCount = 0;
            _runtimeControllerElapsedMs = 0;
            _lastRuntimeControllerMs = 0;
            _runtimeActions = StrategicActionParser.Parse(
                Parameters.RuntimeControllerActionSet, Parameters.Adapter, Parameters.RuntimeControllerBudgetMs);
            populationLimitCount = Math.Max(1, Parameters.IntraBranchPopulationSize);
            
            // int baseEstimate = Estimate();
            // int prevEstimate = baseEstimate;
            
            // створити 1у популяцію
            var initialPopulation = this.CloneFromUnit();


            if (kick)
                initialPopulation.Kick(Parameters.KickSeriesCount);
            
            // IndividualMapper mapper = new IndividualMapper();
            // mapper.PrepareIndividual(initialPopulation);
            
            initialPopulation.currentEstimation = initialPopulation.Estimate();
            population.Add(initialPopulation);
            
            // A kick branch is intentionally allowed to start below the original
            // Default score; its result is compared with Default by the caller.
            int baseEstimate = initialPopulation.currentEstimation;
            _macroTraceBase = baseEstimate;
            _liveBaseEstimate = baseEstimate;
            int bestEstimate = baseEstimate;
            _liveBestEstimate = bestEstimate;
            _barrierAcceptance?.Initialize(bestEstimate);
            // best — знімок-клон, а не посилання: операції (наприклад
            // SwapTeacherSubjects) мулюють членів популяції на місці
            var best = initialPopulation.clone();
            best.currentEstimation = baseEstimate;

            // Lazy ITC best: a clone of an iku Individual costs ~180 ms (37k slots), and the
            // old loop paid it on every improvement (355 clones ≈ 63.5 s in the 120 s iku run).
            // Save only the class-level chosen state here; materialise the Individual at the
            // rare sites that truly need it (ILS/barrier rollback, BasinDiag, FINISH).
            int[]? bestItcTime = null;
            int[]? bestItcRoom = null;
            int bestItcLineage = best.LineageTag;
            bool bestItcDirty = false;
            if (best._itcEvaluator != null)
            {
                int bestN = best._itcEvaluator.Model.ClassCount;
                bestItcTime = new int[bestN];
                bestItcRoom = new int[bestN];
                best._itcEvaluator.CopyChosenState(bestItcTime, bestItcRoom);
            }
            
            var geneticIterations = iterationsOverride ?? Parameters.GeneticIterations;
            // Init is now measured and reported on its own: on iku-fal17 it used to eat the
            // whole run budget before the first iteration, and the exported "result" was an
            // untouched seed.
            _initTotalMs = _runStopwatch.ElapsedMilliseconds;
            _searchStopwatch.Restart();
            logger.LogInformation(
                $"ITC-INIT: totalMs={_initTotalMs} modelMs={Services.CheapEval.ItcIncrementalEvaluator.ModelBuildMs}" +
                $" {Services.CheapEval.ItcIncrementalEvaluator.InitProfilingSummary()}" +
                $" baseEstimate={baseEstimate}");
            logger.LogInformation($"ПОЧАТОК ГЕН АЛГОРИТМУ. КІЛЬКІСТЬ ІТЕРАЦІЙ {geneticIterations}");
            var stagnation = 0;
            var bestStagnation = 0;
            var lastLatentIlsBestStag = -1000;
            var kicks = 0;

            // ILS: стан пошуку може приймати втрати (kick у гірший басейн);
            // best лишається замороженим і завжди дає фінальний результат.
            var ilsActive = false;
            var ilsIterationsLeft = 0;
            var ilsStartScore = 0;
            var ilsEpisodes = 0;
            var ilsConsecutiveFails = 0;
            long lastIlsMs = 0;
            long ilsStartedTs = 0;
            bool legacyIlsSuppressedByCost = false;
            int ilsCostlySetups = 0;


            // GeneticOperations operations = new GeneticOperations();
            // operations.Setup(logger,initialPopulation);
            // for (var i = 0; i < 50; i++)
            // {
            //     operations.MakeOperation();
            //     foreach (var combinedIndividual in operations.population)
            //     {
            //         var currEst = combinedIndividual.currentEstimation;
            //         logger.LogInformation($"ПІСЛЯ МУТ. №{i} МАЄМО: {currEst} | АБО {currEst - prevEstimate} ВІД НАЙКРАЩОГО РЕЗУЛЬТАТУ");
            //     }
            //     // var currEstimate = Estimate();
            //     
            // }
            
            var operationIndex = 0;
            for (var i = 0; i < geneticIterations && !cancelToken.IsCancellationRequested; i++)
            {
                if (SearchBudgetExceeded())
                {
                    logger.LogInformation(
                        $"ITC-SEARCH-BUDGET: stopping at iteration {i} after {_searchStopwatch.ElapsedMilliseconds} ms of search" +
                        $" (init was {_initTotalMs} ms of the {Parameters.TimeoutInSeconds}s run budget)");
                    break;
                }
                _searchIterations = i;
                _liveStagnation = stagnation;
                _liveBestStagnation = bestStagnation;
                _liveBestEstimate = bestEstimate;
                _conflictMemory?.MaybeDecay(i);
                // Фаза 1B: вікно корисності ruin (P_useful) закривається по best, а не по
                // таймеру — no-op, коли JEPA-режим або тротлінг вимкнені.
                Diagnostics.OnlineRuinJepa.NoteIteration(i, bestEstimate);
                Diagnostics.OnlineRuinJepaAcaTime.NoteIteration(i, bestEstimate);
                limit = 5;
                // if (i % 5 == 0)
                //     SwapTeacherSubjects();
                // else
                //     Mutations(prevEstimate);
                // var currEstimate = MutationsForLongSeries(prevEstimate);
                // Swap();

                // SwapTeacherSubjects();
                // робимо операції для кожної популяції
                newGeneration = new List<Individual>();

                // ПАРАЛЕЛЬНІ ЛІНІЇ (Stage 2): кожна лінія — свій потік зі
                // СВОЇМ списком потомків (wrappers пишуть у output); після
                // barrier — серійні sync-точки (селекція/HGT/refill).
                // Воркери: min(лінії, ParallelLineages | ProcessorCount-1).
                var workers = Math.Max(1, Math.Min(population.Count,
                    Parameters.ParallelLineages > 0
                        ? Parameters.ParallelLineages
                        : Math.Max(1, Environment.ProcessorCount - 1)));
                _parallelRun = workers > 1;
                var inPlaceEligible =
                    !_parallelRun &&
                    populationLimitCount <= 1 &&
                    population.Count == 1 &&
                    Math.Max(1, Parameters.OperationAttemptsPerIteration) == 1 &&
                    !_collectingStrategicAction &&
                    !Parameters.CandidateCollectionEnabled &&
                    !Parameters.StrategicActionsEnabled &&
                    !Parameters.RuntimeControllerEnabled &&
                    _snapshotWriter == null;
                var parentEstBeforeOp = population.Count > 0 ? population[0].currentEstimation : int.MinValue;

                if (_parallelRun)
                {
                    var opIndexLocal = new int[population.Count];
                    var localGens = new List<Individual>[population.Count];
                    // БЕЗ CancellationToken у ParallelOptions: токен, що
                    // спрацював посеред батчу, кидав OCE і ГЛОТАВ увесь
                    // результат рану (130502/130844). Лінії виходять
                    // граціозно: ops самі перевіряють IsCancellationRequested,
                    // а цикл виходить після поточного батчу.
                    Parallel.For(0, population.Count,
                        new ParallelOptions { MaxDegreeOfParallelism = workers },
                        j =>
                        {
                            localGens[j] = new List<Individual>();
                            for (var attempt = 0; attempt < Math.Max(1, Parameters.OperationAttemptsPerIteration); attempt++)
                            {
                                var tagStart = localGens[j].Count;
                                GeneticAlgorithm(opIndexLocal[j]++, population[j], hgtDonors, localGens[j]);
                                // потомок успадковує лінію батька (слоти липкі за лініями)
                                for (var k = tagStart; k < localGens[j].Count; k++)
                                    localGens[j][k].LineageTag = population[j].LineageTag;
                            }
                        });
                    foreach (var list in localGens)
                        newGeneration.AddRange(list);
                }
                else
                {
                    _canMutateInPlace = inPlaceEligible;
                    try
                    {
                        for (var j = 0; j < population.Count; j++)
                        {
                            for (var attempt = 0; attempt < Math.Max(1, Parameters.OperationAttemptsPerIteration); attempt++)
                            {
                                var tagStart = newGeneration.Count;
                                GeneticAlgorithm(operationIndex++, population[j], hgtDonors);
                                // потомок успадковує лінію батька (слоти пула липкі за лініями)
                                for (var k = tagStart; k < newGeneration.Count; k++)
                                    newGeneration[k].LineageTag = population[j].LineageTag;
                            }
                        }
                    }
                    finally
                    {
                        _canMutateInPlace = false;
                    }
                }

                if (_barrierAcceptance == null)
                {
                    foreach (var newPopulation in newGeneration.Where(IsComplete))
                        if (!population.Contains(newPopulation))
                            population.Add(newPopulation);
                    
                    // далі робимо перевірку кількості популяцій прибираючі зайві
                    EvaluatePopulations();
                    if (!ilsActive)
                    {
                        foreach (var population in population.ToList())
                        {
                            if (population.currentEstimation < baseEstimate)
                                this.population.Remove(population);
                        }

                        // Oперації мутують членів популяції на місці (swap-операції
                        // тримають гірший стан) — інкубатор може спорожніти
                        if (this.population.Count == 0)
                        {
                            EnsureBestMaterialized(ref best, bestEstimate, this.population, bestItcTime, bestItcRoom, bestItcLineage, ref bestItcDirty);
                            var restored = best.clone();
                            restored.currentEstimation = bestEstimate;
                            this.population.Add(restored);
                        }
                    }
                }
                else
                {
                    var completeChildren = newGeneration.Where(IsComplete).ToList();
                    for (var j = 0; j < population.Count; j++)
                    {
                        var curParent = population[j];
                        var parentEst = (inPlaceEligible && j == 0) ? parentEstBeforeOp : curParent.currentEstimation;
                        Individual? bestChild = null;
                        foreach (var cand in completeChildren)
                        {
                            if (population.Count > 1 && cand.LineageTag != curParent.LineageTag)
                                continue;
                            if (bestChild == null || cand.currentEstimation > bestChild.currentEstimation)
                                bestChild = cand;
                        }
                        if (bestChild == null)
                            continue;

                        _barrierAcceptance.ObserveDelta(bestChild.currentEstimation - parentEst);
                        if (_barrierAcceptance.ShouldAccept(
                                bestChild.currentEstimation,
                                parentEst,
                                bestEstimate,
                                stagnation,
                                out var viaBarrier))
                        {
                            population[j] = bestChild;
                            if (viaBarrier && !_parallelRun && _metaController != null && _lastMetaArmIdx >= 0)
                                _barrierAcceptance.RecordEscapeOrigin(_lastMetaArmIdx, _lastMetaContext, _lastMetaOpMs);
                        }
                    }
                    population.Sort((a, b) => b.currentEstimation.CompareTo(a.currentEstimation));
                }
                // раз в декілька операцій розмножимо дану мутацію
                // ГЕН-БЛОЧНИЙ HGT: лідер донує блок GroupSubject лягарду; гібрид
                // приймається якщо виживає лінію (>= baseEstimate). Гени, а не
                // покращення — delta-replay був зафальшивлений (0.0%).
                if (population.Count >= 2 &&
                    Parameters.HgtInterval > 0 &&
                    i % Parameters.HgtInterval == 0)
                    PopulationGeneHgt(population[0], population[1], baseEstimate);

                // Острови PHASE 1: клон лідера — лише для ДОПОВНЕННЯ пулу до
                // ліміту (заповідні слоти не витісняються свіжими близнюками —
                // інакше диверговані лінії гинуть щонайменше за 2 ітерації).
                if (populationLimitCount > 1 && i % 2 == 0 && population.Count < populationLimitCount)
                {
                    var cl = population[0].clone();
                    cl.currentEstimation = population[0].currentEstimation;
                    // близнюк-дослідник: інша лінія (дивергенція через власні ops)
                    cl.LineageTag = population[0].LineageTag == 0 ? 1 : 0;
                    // BIRTH-KICK ВІДХИЛЕНО (20260831-041821: +32852 vs +37096):
                    // kick коштує бюджету, і дослідник потім марнує свій на
                    // спуск додому — той самий single-funnel ландшафт.
                    population.Add(cl);
                }
                
                // створимо копію до того як щось змінили
                // var copy = this.CloneWithPrivateCache();

                // SwapGroupSubjects();
                // SwapTeacherSubjects();
                var currEstimate = population[0].currentEstimation;
                
                // if(currEstimate == 0)
                //     currEstimate = Int32.MinValue;
                // var currEstimate = Estimate();
                
                // а потім візьмемо цю копію і застосуємо її
                // todo створити клас "популяція" на основі всіх цих приватних кешів і так далі, і працювати виключно з нею, щоб можна було її множити  

                logger.LogInformation($"ПІСЛЯ МУТ. №{i} МАЄМО: {currEstimate} | АБО {currEstimate - bestEstimate} ВІД НАЙКРАЩОГО РЕЗУЛЬТАТУ");
                // SelectStrategy(currEstimate - prevEstimate);

                var prevBest = bestEstimate;
                if(currEstimate > bestEstimate)
                {
                    // Фаза 2B: атрибуція вікна ruin. Передаємо throttle набір класів, які
                    // реально змінилися цим ходом — покращення «десь інде» більше не
                    // зараховується ruin-у (на tg це давало 12 % хибно корисних вікон).
                    if (Diagnostics.OnlineRuinJepa.Enabled)
                    {
                        if (bestItcTime != null && bestItcRoom != null)
                            Diagnostics.OnlineRuinJepa.NoteBestImprovement(
                                population[0]._itcEvaluator, bestItcTime, bestItcRoom);
                        else
                            Diagnostics.OnlineRuinJepa.NoteBestImprovement(
                                population[0]._itcEvaluator, best._itcEvaluator);
                    }
                    // Спринт 2B: відкладений кредит басейно-відкриваючій ручці, якщо новий best
                    // прийшов у її вікні W=20 (нейтральний хід + пізніший ремонт = корисно).
                    if (_jevJepaMeta != null && _metaCreditPending)
                    {
                        if (_searchIterations - _metaCreditIteration <= MetaCreditWindow)
                        {
                            Span<float> zBestMeta = stackalloc float[Diagnostics.OnlineJevJepaMetaController.Dim];
                            bool haveBestZ = Diagnostics.OnlineRuinJepa.TryGetLastConflictState(zBestMeta);
                            long spentMs = Math.Max(1, _runStopwatch.ElapsedMilliseconds - _metaCreditMs);
                            if (Parameters.ItcDeterministicEnabled)
                                spentMs = 1;
                            double bonus = MetaRewardPerMs(currEstimate - prevBest, prevBest, spentMs);
                            _jevJepaMeta.AddDelayedCredit(
                                _metaCreditArm, _metaCreditContext,
                                haveBestZ ? zBestMeta : default, bonus);
                        }
                        _metaCreditPending = false;
                    }
                    bestEstimate = currEstimate;
                    bool viaOp20 = _metaBlockArm == 5;
                    if (!ilsActive && !viaOp20)
                        ilsConsecutiveFails = 0;
                    var bestSrcEval = population[0]._itcEvaluator;
                    if (bestSrcEval != null)
                    {
                        int bestN = bestSrcEval.Model.ClassCount;
                        int[] dstTime = bestItcTime ?? new int[bestN];
                        int[] dstRoom = bestItcRoom ?? new int[bestN];
                        bestItcTime = dstTime;
                        bestItcRoom = dstRoom;
                        bestSrcEval.CopyChosenState(dstTime, dstRoom);
                        bestItcLineage = population[0].LineageTag;
                        bestItcDirty = true;
                    }
                    else
                    {
                        best = population[0].clone();
                        best.currentEstimation = currEstimate;
                    }
                    stagnation = 0;
                    bestStagnation = 0;
                    lastLatentIlsBestStag = -1000;
                    if (ilsActive)
                    {
                        ilsActive = false;
                        lastIlsMs = ilsStartedTs > 0
                            ? (Stopwatch.GetTimestamp() - ilsStartedTs) * 1000 / Stopwatch.Frequency
                            : 0;
                        if (!viaOp20)
                            ilsConsecutiveFails = 0;
                        ilsStartedTs = 0;
                        if (Diagnostics.BasinDiag.Enabled)
                        {
                            EnsureBestMaterialized(ref best, bestEstimate, population, bestItcTime, bestItcRoom, bestItcLineage, ref bestItcDirty);
                            Diagnostics.BasinDiag.IlsEnd(ilsEpisodes, bestEstimate, currEstimate, HammingAssignments(population[0], best));
                        }
                        if (Diagnostics.OnlineBasinEscape.Enabled && population[0]._itcEvaluator != null)
                            Diagnostics.OnlineBasinEscape.OnIlsEnd(
                                population[0]._itcEvaluator,
                                new List<(int ClassIdx, long Regret)>(64),
                                new List<(int CliqueIdx, long WCost)>(16),
                                currEstimate, bestEstimate);
                        logger.LogInformation($"ILS: базис відновився вище best: {ilsStartScore} -> {currEstimate}");
                    }
                }
                else if (ilsActive && currEstimate >= bestEstimate)
                {
                    ilsActive = false;
                    lastIlsMs = ilsStartedTs > 0
                        ? (Stopwatch.GetTimestamp() - ilsStartedTs) * 1000 / Stopwatch.Frequency
                        : 0;
                    ilsConsecutiveFails = 0;
                    ilsStartedTs = 0;
                    stagnation = 0;
                    bestStagnation++;
                    if (Diagnostics.BasinDiag.Enabled)
                    {
                        EnsureBestMaterialized(ref best, bestEstimate, population, bestItcTime, bestItcRoom, bestItcLineage, ref bestItcDirty);
                        Diagnostics.BasinDiag.IlsEnd(ilsEpisodes, bestEstimate, currEstimate, HammingAssignments(population[0], best));
                    }
                    if (Diagnostics.OnlineBasinEscape.Enabled && population[0]._itcEvaluator != null)
                        Diagnostics.OnlineBasinEscape.OnIlsEnd(
                            population[0]._itcEvaluator,
                            new List<(int ClassIdx, long Regret)>(64),
                            new List<(int CliqueIdx, long WCost)>(16),
                            currEstimate, bestEstimate);
                    logger.LogInformation($"ILS: базис досяг рівня best ({currEstimate}) — продовжуємо звичайний пошук");
                }
                else
                {
                    stagnation++;
                    bestStagnation++;
                    if (_metaCreditPending && _searchIterations - _metaCreditIteration > MetaCreditWindow)
                        _metaCreditPending = false;
                }
                _traceIteration = i;
                _traceStagnation = stagnation;

                if (_barrierAcceptance != null)
                {
                    var beatGlobalBest = bestEstimate > prevBest;
                    _barrierAcceptance.OnStepCompleted(
                        population[0].currentEstimation,
                        bestEstimate,
                        beatGlobalBest,
                        out var shouldRollbackToBest);

                    if (beatGlobalBest &&
                        _metaController != null &&
                        _barrierAcceptance.TryConsumeDelayedCredit(out var escArm, out var escCtx, out var escMs))
                    {
                        lock (_metaControllerLock)
                            _metaController.ApplyDelayedCredit(escArm, escCtx!, bestEstimate - prevBest, escMs);
                    }

                    if (shouldRollbackToBest)
                    {
                        EnsureBestMaterialized(ref best, bestEstimate, population, bestItcTime, bestItcRoom, bestItcLineage, ref bestItcDirty);
                        var restored = best.clone();
                        restored.currentEstimation = bestEstimate;
                        restored.LineageTag = population.Count > 0 ? population[0].LineageTag : 0;
                        if (population.Count == 0)
                            population.Add(restored);
                        else
                            population[0] = restored;
                        stagnation = 0;
                    }
                }

                // Trajectory log for the learned world model (run racing):
                // one JSON line per sample with the wall-clock position and the
                // current/best scores. Off by default; no effect when disabled.
                if (_trajectoryWriter != null)
                {
                    var trajElapsedMs = _runStopwatch.ElapsedMilliseconds;
                    if (Parameters.TrajectoryEveryMs <= 0 ||
                        trajElapsedMs - _trajectoryLastMs >= Parameters.TrajectoryEveryMs)
                    {
                        _trajectoryLastMs = trajElapsedMs;
                        try
                        {
                            _trajectoryWriter.WriteLine(
                                $"{{\"elapsed_ms\":{trajElapsedMs},\"iteration\":{i},\"score\":{currEstimate},\"best_score\":{bestEstimate},\"base_score\":{baseEstimate},\"stagnation\":{stagnation}}}");
                        }
                        catch (Exception ex)
                        {
                            logger.LogWarning(ex, "Trajectory write failed at iteration {Iteration}", i);
                            _trajectoryWriter = null;
                        }
                    }
                }

                if (Parameters.TrajectoryEnabled || Parameters.RestartEnabled)
                    _trajectoryPoints.Add((_runStopwatch.ElapsedMilliseconds, currEstimate, bestEstimate, stagnation));

                if (_moveTransitionWriter != null &&
                    !cancelToken.IsCancellationRequested &&
                    population.Count > 0 &&
                    _moveLogGroupCount < Parameters.MoveLogMaxGroups &&
                    (i % Math.Max(1, Parameters.MoveLogEveryNIterations) == 0))
                {
                    try
                    {
                        var moveRunId = !string.IsNullOrWhiteSpace(Parameters.SnapshotRunId)
                            ? Parameters.SnapshotRunId
                            : Path.GetFileNameWithoutExtension(Parameters.MoveLogFile ?? $"seed{Parameters.RandomSeed}");
                        var rec = population[0].ProbeMoveTransitionGroup(
                            Parameters.EvictChainMaxClasses,
                            Parameters.MoveLogMaxCandidates,
                            Parameters.MoveLogComputeDelta2,
                            moveRunId,
                            Root.Id.ToString(),
                            Parameters.RandomSeed,
                            i,
                            _runStopwatch.ElapsedMilliseconds,
                            Parameters.TimeoutInSeconds > 0 ? Parameters.TimeoutInSeconds * 1000L : 60000L,
                            stagnation,
                            baseEstimate);
                        if (rec != null)
                        {
                            _moveTransitionWriter.WriteLine(MoveTransitionCollector.Serialize(rec));
                            _moveLogGroupCount++;
                        }
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "MoveLog probe/write failed at iteration {Iteration}", i);
                        _moveTransitionWriter = null;
                    }
                }

                // Restart-if-bad (run-level Jev policy on the JEPA world model):
                // at the probe time, predict the final score from the trajectory
                // prefix; if below the threshold, abandon the live lineage and
                // start a fresh one with the remaining budget. best/bestEstimate
                // are kept, so the returned result is never worse. Off by default.
                if (Parameters.RestartEnabled && !_restartProbed && _trajectoryPoints.Count > 0 &&
                    _runStopwatch.ElapsedMilliseconds >= Math.Max(1, Parameters.RestartProbeMs))
                {
                    _restartProbed = true;
                    try
                    {
                        _worldModel ??= WorldModel.TryLoad(Parameters.RestartModelFile);
                        if (_worldModel != null)
                        {
                            var probeElapsedMs = _runStopwatch.ElapsedMilliseconds;
                            var prefix = WorldModel.BuildPrefix(_trajectoryPoints, probeElapsedMs,
                                _worldModel.K, baseEstimate, Parameters.TimeoutInSeconds * 1000L);
                            var predFinal = _worldModel.PredictFinal(prefix, bestEstimate, baseEstimate);
                            var threshold = Parameters.RestartThreshold > 0
                                ? Parameters.RestartThreshold
                                : _worldModel.ThresholdForBudget(Parameters.TimeoutInSeconds * 1000L);
                            logger.LogInformation(
                                $"RESTART-PROBE: elapsed={probeElapsedMs} best={bestEstimate} predFinal={predFinal:F0} threshold={threshold:F0}");
                            if (predFinal < threshold)
                            {
                                _restarts++;
                                _random = new Random(Parameters.RandomSeed != 0
                                    ? Parameters.RandomSeed + 1000 + _restarts
                                    : Environment.TickCount + _restarts * 7919);
                                var fresh = this.CloneFromUnit();
                                fresh.currentEstimation = fresh.Estimate();
                                population = new List<Individual> { fresh };
                                stagnation = 0;
                                kicks = 0;
                                ilsActive = false;
                                ilsIterationsLeft = 0;
                                logger.LogInformation(
                                    $"RESTART #{_restarts}: predFinal={predFinal:F0} < threshold={threshold:F0} — fresh lineage started, best kept={bestEstimate}");
                            }
                        }
                        else
                        {
                            logger.LogWarning("RESTART-PROBE: world model file missing/invalid ({File}); probe skipped",
                                Parameters.RestartModelFile);
                        }
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "Restart probe failed; continuing without restart");
                    }
                }

                if (geneticIterations < Parameters.GeneticIterations &&
                    stagnation >= Math.Max(1, Parameters.PopulationBranchStagnationLimit))
                {
                    logger.LogInformation(
                        $"Гілка завершена достроково після {i + 1} ітерацій без покращення");
                    break;
                }

                if (!kick &&
                    stagnation >= Parameters.KickAfterStagnation &&
                    kicks < Parameters.KickBranches)
                {
                    kicks++;
                    stagnation = 0;
                    if (TryRunKickSearch(
                            population[0],
                            Parameters.KickSeriesCount,
                            Parameters.KickLocalIterations,
                            out var kickResult))
                    {
                        population.Add(kickResult);
                        logger.LogInformation($"Kick search прийнято: {bestEstimate} -> {kickResult.currentEstimation}");
                        EvaluatePopulations();
                    }
                    else
                    {
                        logger.LogInformation("Kick search не знайшов покращення");
                    }
                }

                // ILS: після тривалої стагнації приймаємо обмежену втрату —
                // рандомізований destroy-repair робочого базису (kick цілими
                // серіями падає на -50k..-90k і невідновний); best заморожений.
                // Backoff: кожен невдалий епізод подвоює поріг (до x32), а важкий
                // wall-clock епізод у недетермінованому режимі додає +2. Окремо
                // legacy ILS вимиряє ціну setup і сам вимикається, якщо один clone
                // дорожчий за цілий 20-мс блок OP:20.
                bool itcInfeasible = population.Count > 0 &&
                    population[0]._itcEvaluator is { } ilsEval &&
                    (ilsEval.CurrentHardViolations > 0 || ilsEval.CurrentRoomConflicts > 0);
                int effIlsLimit = Parameters.IlsStagnationLimit << Math.Min(5, ilsConsecutiveFails);
                if (!ilsActive &&
                    !itcInfeasible &&
                    !legacyIlsSuppressedByCost &&
                    Parameters.IlsStagnationLimit > 0 &&
                    geneticIterations >= Parameters.GeneticIterations &&
                    stagnation >= effIlsLimit)
                {
                    ilsEpisodes++;
                    long ilsSetupStartTs = Stopwatch.GetTimestamp();
                    // ILS v2: chain-kick (relocation серії з прийняттям втрати
                    // до IlsChainKickLoss) — "обмежений 2-серійний" примітив,
                    // якого бракувало скелету (док. ILS-AND-SEEDS: TryPerturb
                    // давав або близнюків, або обриви −50k..−90k).
                    var usedLatentKick = false;
                    var usedRuin = false;
                    Individual? damaged = null;
                    var latentMinStag = Parameters.MoveJevJepaLatentIlsMinStagnation;
                    if (Parameters.MoveJevJepaEnabled &&
                        Parameters.MoveJevJepaLatentIlsEnabled &&
                        bestStagnation >= latentMinStag &&
                        (bestStagnation - lastLatentIlsBestStag) >= Math.Max(12, latentMinStag / 2))
                    {
                        lastLatentIlsBestStag = bestStagnation;
                        var kickLoss = Parameters.IlsChainKickLoss > 0
                            ? Parameters.IlsChainKickLoss
                            : Math.Max(1, Parameters.DestroyRepairMaxAcceptedLoss);
                        damaged = population[0].TryLatentGuidedChainPerturb(
                            250,
                            kickLoss,
                            Math.Max(1, Parameters.IlsChainKickMoves),
                            _latentTabuMemory,
                            _liveBaseEstimate,
                            _onlineLatentAdapter);
                        usedLatentKick = damaged != null;
                        usedRuin = false;
                    }
                    if (damaged == null && Diagnostics.OnlineBasinEscape.Enabled &&
                        population[0]._itcEvaluator != null)
                    {
                        var escTopClasses = new List<(int ClassIdx, long Regret)>(64);
                        var escTopCliques = new List<(int CliqueIdx, long WCost)>(16);
                        int[] escapeCluster = Diagnostics.OnlineBasinEscape.OnIlsStart(
                            population[0]._itcEvaluator, escTopClasses, escTopCliques,
                            bestEstimate, _random);
                        if (escapeCluster.Length >= 2)
                        {
                            try
                            {
                                int movedEsc = population[0].TryClusterEscapePerturb(
                                    escapeCluster, Math.Max(2, escapeCluster.Length));
                                var escEval = population[0]._itcEvaluator;
                                if (movedEsc >= 2 && escEval != null &&
                                    escEval.CurrentHardViolations == 0 &&
                                    escEval.CurrentRoomConflicts == 0)
                                    damaged = population[0];
                                else if (movedEsc > 0)
                                {
                                    EnsureBestMaterialized(ref best, bestEstimate, population, bestItcTime, bestItcRoom, bestItcLineage, ref bestItcDirty);
                                    population[0] = best.clone();
                                    population[0].currentEstimation = bestEstimate;
                                }
                            }
                            catch
                            {
                                // повний відкат до best замість riesgo inconsistent DTO
                                damaged = null;
                                EnsureBestMaterialized(ref best, bestEstimate, population, bestItcTime, bestItcRoom, bestItcLineage, ref bestItcDirty);
                                population[0] = best.clone();
                                population[0].currentEstimation = bestEstimate;
                            }
                        }
                    }
                    // Real ITC perturbation. The series-mode kick moves IlsKickSeriesCount
                    // "series", and in ITC one series == one class, which is why every episode
                    // logged "приймаємо втрату X -> X" — a literal no-op.
                    if (damaged == null && Parameters.ItcRuinRecreateEnabled &&
                        population[0].ItcEvaluatorOrNull != null)
                    {
                        int ruinMin = Math.Max(2, Parameters.ItcRuinRecreateMin);
                        int ruinMax = Math.Max(ruinMin, Parameters.ItcRuinRecreateMax);
                        var ruined = population[0].TryItcRuinRecreate(
                            ruinMin,
                            ruinMax,
                            Math.Max(0, Parameters.DestroyRepairMaxAcceptedLoss),
                            _random,
                            i);
                        if (ruined != null)
                        {
                            damaged = ruined;
                            usedRuin = true;
                        }
                    }
                    damaged ??= Parameters.IlsChainKickLoss > 0
                        ? population[0].TryChainPerturb(
                            600,
                            Parameters.IlsChainKickLoss,
                            Math.Max(1, Parameters.IlsChainKickMoves))
                        : population[0].TryPerturb(
                            Math.Max(1, Parameters.IlsKickSeriesCount),
                            600,
                            3,
                            Math.Max(1, Parameters.DestroyRepairMaxAcceptedLoss));
                    if (damaged == null)
                    {
                        stagnation = 0;
                        logger.LogInformation(
                            $"ILS: епізод {ilsEpisodes}: прийнятного збурення не знайдено (поріг {Parameters.DestroyRepairMaxAcceptedLoss}) — пошук триває");
                    }
                    else
                    {
                        ilsStartScore = damaged.currentEstimation;
                        ilsIterationsLeft = Math.Max(1, Parameters.IlsRepairIterations);
                        ilsStartedTs = Stopwatch.GetTimestamp();
                        ilsActive = true;
                        Diagnostics.BasinDiag.IlsStart(ilsEpisodes, bestEstimate, ilsStartScore);
                        population = new List<Individual> { damaged };
                        stagnation = 0;
                        var kickDesc = usedRuin
                            ? $"(itc ruin-and-recreate, втрата {bestEstimate - ilsStartScore}, " +
                              $"класів {Models.Genetic.Individual.ItcRuinClassesRemoved}, серій-ні {Parameters.IlsKickSeriesCount})"
                            : usedLatentKick
                            ? $"(latent-chain-kick, втрата {bestEstimate - ilsStartScore}, поріг {(Parameters.IlsChainKickLoss > 0 ? Parameters.IlsChainKickLoss : Parameters.DestroyRepairMaxAcceptedLoss)})"
                            : (Parameters.IlsChainKickLoss > 0
                                ? $"(chain-kick, втрата {bestEstimate - ilsStartScore}, поріг {Parameters.IlsChainKickLoss})"
                                : $"(perturb {Parameters.IlsKickSeriesCount} серій)");
                        logger.LogInformation(
                            $"ILS: епізод {ilsEpisodes}: приймаємо втрату {bestEstimate} -> {ilsStartScore} " +
                            $"{kickDesc}, бюджет {Parameters.IlsRepairIterations} іт.");
                    }
                    if (!Parameters.ItcDeterministicEnabled && MetaSolverActive && _itcMeta)
                    {
                        long setupMs = (Stopwatch.GetTimestamp() - ilsSetupStartTs) *
                                       1000 / Stopwatch.Frequency;
                        if (setupMs > 25)
                        {
                            ilsCostlySetups++;
                            if (ilsCostlySetups >= 2)
                                legacyIlsSuppressedByCost = true;
                            logger.LogInformation(
                                $"ILS-SETUP: ms={setupMs} costly={ilsCostlySetups} suppress={legacyIlsSuppressedByCost}");
                        }
                    }
                }
                else if (ilsActive && --ilsIterationsLeft <= 0)
                {
                    ilsActive = false;
                    lastIlsMs = ilsStartedTs > 0
                        ? (Stopwatch.GetTimestamp() - ilsStartedTs) * 1000 / Stopwatch.Frequency
                        : 0;
                    ilsConsecutiveFails = Math.Min(10, ilsConsecutiveFails + 1);
                    if (!Parameters.ItcDeterministicEnabled && lastIlsMs > 40)
                        ilsConsecutiveFails = Math.Min(10, ilsConsecutiveFails + 2);
                    ilsStartedTs = 0;
                    if (Diagnostics.BasinDiag.Enabled)
                    {
                        EnsureBestMaterialized(ref best, bestEstimate, population, bestItcTime, bestItcRoom, bestItcLineage, ref bestItcDirty);
                        Diagnostics.BasinDiag.IlsEnd(ilsEpisodes, bestEstimate, currEstimate, HammingAssignments(population[0], best));
                    }
                    if (Diagnostics.OnlineBasinEscape.Enabled && population[0]._itcEvaluator != null)
                        Diagnostics.OnlineBasinEscape.OnIlsEnd(
                            population[0]._itcEvaluator,
                            new List<(int ClassIdx, long Regret)>(64),
                            new List<(int CliqueIdx, long WCost)>(16),
                            currEstimate, bestEstimate);
                    EnsureBestMaterialized(ref best, bestEstimate, population, bestItcTime, bestItcRoom, bestItcLineage, ref bestItcDirty);
                    var restored = best.clone();
                    restored.currentEstimation = bestEstimate;
                    population = new List<Individual> { restored };
                    stagnation = 0;
                    logger.LogInformation(
                        $"ILS: епізод {ilsEpisodes} не відновився ({ilsStartScore} -> {currEstimate}), відкат до best {bestEstimate}");
                }

                // Dataset collection: state card + optional counterfactual
                // forks. Off by default; no effect on the search when disabled.
                // Strategic (meta-controller) collection supersedes micro-op
                // counterfactuals when enabled: it forks the state and measures
                // whole budget blocks, not individual operators.
                if (population.Count > 0)
                {
                    if (Parameters.RuntimeControllerEnabled)
                    {
                        var adopted = MaybeRunRuntimeController(
                            i, population, bestEstimate, baseEstimate, stagnation, ilsActive);
                        if (adopted != null)
                        {
                            // The controller runs on clones and only returns a
                            // complete state that beat the live source. Put it
                            // at the head of the pool so the next iteration
                            // continues from the verified improvement.
                            population = new List<Individual>(population);
                            population[0] = adopted;
                            EvaluatePopulations();

                            if (adopted.currentEstimation > bestEstimate)
                            {
                                bestEstimate = adopted.currentEstimation;
                                var adoptedEval = adopted._itcEvaluator;
                                if (adoptedEval != null)
                                {
                                    int bestN = adoptedEval.Model.ClassCount;
                                    int[] dstTime = bestItcTime ?? new int[bestN];
                                    int[] dstRoom = bestItcRoom ?? new int[bestN];
                                    bestItcTime = dstTime;
                                    bestItcRoom = dstRoom;
                                    adoptedEval.CopyChosenState(dstTime, dstRoom);
                                    bestItcLineage = adopted.LineageTag;
                                    bestItcDirty = true;
                                }
                                else
                                {
                                    best = adopted.clone();
                                    best.currentEstimation = bestEstimate;
                                }
                                bestStagnation = 0;
                                lastLatentIlsBestStag = -1000;
                                logger.LogInformation(
                                    $"RUNTIME-CONTROLLER: adopted {adopted.currentEstimation} " +
                                    $"(best {bestEstimate})");
                            }
                            stagnation = 0;
                        }
                    }
                    else if (Parameters.CandidateCollectionEnabled)
                        MaybeCaptureCandidates(i, population, bestEstimate, baseEstimate, stagnation);
                    else if (Parameters.StrategicActionsEnabled)
                        MaybeCaptureStrategicActions(i, population, bestEstimate, baseEstimate, stagnation);
                    else
                        MaybeCaptureSnapshot(i, population, bestEstimate, baseEstimate, stagnation);
                }
            }

            if (_trajectoryWriter != null)
            {
                try
                {
                    _trajectoryWriter.WriteLine(
                        $"{{\"elapsed_ms\":{_runStopwatch.ElapsedMilliseconds},\"iteration\":-1,\"score\":{bestEstimate},\"best_score\":{bestEstimate},\"base_score\":{baseEstimate},\"stagnation\":{stagnation},\"final\":true}}");
                    _trajectoryWriter.Dispose();
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Trajectory final write failed");
                }
                _trajectoryWriter = null;
            }
            if (_moveTransitionWriter != null)
            {
                try
                {
                    _moveTransitionWriter.Dispose();
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "MoveLog writer dispose failed");
                }
                _moveTransitionWriter = null;
            }
            if (_macroLnsTracer != null)
            {
                try
                {
                    _macroLnsTracer.Dispose();
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "ITC-MACRO-TRACE writer dispose failed");
                }
                _macroLnsTracer = null;
            }

            // Lazy ITC best: one materialisation for the whole FINISH path (diagnostics,
            // room export, IsComplete, result JSON) instead of a clone per improvement.
            EnsureBestMaterialized(ref best, bestEstimate, population, bestItcTime, bestItcRoom, bestItcLineage, ref bestItcDirty);
            // ДІАГНОСТИКА Stage 2: чому результат не повертається
            logger.LogInformation(
                $"FINISH-DIAG: bestEstimate={bestEstimate} base={baseEstimate} complete={IsComplete(best)} assigned={best.Slots.Values.Count(x => x.IsAssigned)}/{best.Slots.Count} ilsActive={ilsActive}");
            // Фаза 1B: онлайн JEV-JEPA для AcaTime OP:13 (без ItcMetaFile). Поза гейтом
            // _itcEvaluator: на AcaTime-розкладі ITC-моделі немає взагалі, і саме це — той випадок,
            // для якого режим і писався.
            if (Diagnostics.OnlineRuinJepaAcaTime.Enabled)
                logger.LogInformation($"JEPA-RUIN13: {Diagnostics.OnlineRuinJepaAcaTime.Telemetry()}");
            if (MetaSolverActive)
            {
                string meta = _jevJepaMeta != null
                    ? _jevJepaMeta.Telemetry()
                    : _ucbMeta != null ? _ucbMeta.Telemetry() : "fixedRotation";
                logger.LogInformation($"META-JEPA: {meta}");
            }
            // Always dump the ITC breakdown, even when the branch found no improvement:
            // a rejected branch is exactly the case where the component split explains why.
            if (best._itcEvaluator != null)
            {
                logger.LogInformation($"FINISH-DIAG-ITC: {best._itcEvaluator.BreakdownSummary()}");
                logger.LogInformation(
                    $"FINISH-DIAG-SYNC: missingCandidates={best._itcEvaluator.LastSyncMissingCandidates} missingRooms={best._itcEvaluator.LastSyncMissingRooms}");
                if (Environment.GetEnvironmentVariable("ITC_DIAG_CONF") == "1")
                    logger.LogInformation($"FINISH-DIAG-CONF: {best._itcEvaluator.ConflictedClassSummary(24)}");
                if (Parameters.ItcTimeSwapEnabled)
                {
                    // Always reported when OP:15 is on: "slackWins=0" is the one number that
                    // decides whether the plateau acceptance works at all, and it used to be
                    // behind a diagnostic env var that the sweeps never set.
                    logger.LogInformation($"ITC-SWAP: {Models.Genetic.Individual.ItcSwapTelemetry()}");
                    logger.LogInformation($"ITC-SWAP-PASS: {Models.Genetic.Individual.ItcSwapPassStats.Summary()}");
                    logger.LogInformation(
                        $"ITC-PLATEAU: trigger={Parameters.ItcPlateauStagnationTrigger}" +
                        $" reheat={Parameters.ItcPlateauReheatAfter} start={Parameters.ItcPlateauSlackStart}" +
                        $" slackIters={Interlocked.Read(ref _plateauSlackHotIters)}" +
                        $" zeroIters={Interlocked.Read(ref _plateauSlackZeroIters)}" +
                        $" maxSlack={Interlocked.Read(ref _plateauSlackMax)}");
                }
                // CONSISTENCY invariant is not OP:15-specific: with the flags OFF nobody saw the
                // counter at all (2C). Print it whenever the ITC evaluator is in play.
                logger.LogInformation($"ITC-CONSISTENCY: {Models.Genetic.Individual.ItcConsistency.Summary()}");
                // Ruin telemetry is not OP:15-specific: the tg profile runs ruin without OP:15,
                // and gating the counters on the plateau acceptance is how the first 1A sweep
                // ended up with "—" in every tg row.
                // 2B: у мета-режимі ruin — це arm 3, і прапорець ItcRuinRecreateEnabled вимкнений,
                // тож телеметрія має друкуватись і для мета-солвера (інакше рядок зникає зі звіту).
                if (Parameters.ItcRuinRecreateEnabled || Parameters.JevJepaMetaEnabled)
                {
                    logger.LogInformation($"ITC-RUIN: {Models.Genetic.Individual.ItcRuinTelemetry()}" +
                        (Models.Genetic.Individual.ItcRuinLastError.Length > 0
                            ? $" lastError={Models.Genetic.Individual.ItcRuinLastError}" : ""));
                    if (Diagnostics.OnlineRuinJepa.Enabled)
                        logger.LogInformation($"JEPA-RUIN: {Diagnostics.OnlineRuinJepa.Telemetry()}");
                }

                if (Environment.GetEnvironmentVariable("ITC_DIAG_CONF") == "1")
                {
                    logger.LogInformation($"ITC-MOVES: {Models.Genetic.Individual.ItcMoveDiag.Summary()}");
                    logger.LogInformation($"ITC-REPAIR: {Models.Genetic.Individual.ItcRepairTelemetry()}");
                }
            }
            if (Diagnostics.OnlineBasinEscape.Enabled)
                logger.LogInformation(Diagnostics.OnlineBasinEscape.Telemetry());
            if (Parameters.MoveJevJepaEnabled)
            {
                logger.LogInformation($"MOVE-JEPA: {MoveJevJepaModel.TelemetrySummary()}");
                if (_onlineLatentAdapter != null)
                    logger.LogInformation($"MOVE-JEPA-TTA: {_onlineLatentAdapter.TelemetrySummary()}");
                if (_latentTabuMemory != null)
                    logger.LogInformation($"MOVE-JEPA-ILS: {_latentTabuMemory.TelemetrySummary()}");
                if (_surrogateMetaGate != null)
                    logger.LogInformation($"MOVE-JEPA-GATE: {_surrogateMetaGate.TelemetrySummary()}");
            }
            if (_onlineSeriesMemory != null)
                logger.LogInformation($"MOVE-JEPA-MEM: {_onlineSeriesMemory.TelemetrySummary()}");
            if (_latentTabuMemory != null)
                logger.LogInformation($"MOVE-JEPA-TABU: pushes={_latentTabuMemory.Pushes} count={_latentTabuMemory.Count}");
            if (_barrierAcceptance != null)
                logger.LogInformation(_barrierAcceptance.TelemetrySummary());
            if (_conflictMemory != null)
                logger.LogInformation(_conflictMemory.TelemetrySummary());
            if (_metaController != null)
                logger.LogInformation($"META-CTRL: {_metaController.TelemetrySummary()}");
            // The run JSON is written straight from ScheduleSlot.Classroom, while the ITC
            // evaluator keeps its own _chosenRoom. They only agree after a sync, and the sync
            // used to live inside the "branch improved" gate below — so a branch that did not
            // improve exported an iku schedule with 0 of 33600 rooms. Sync first, then check.
            best._itcEvaluator?.ApplyRoomsToOwnerAndRebuildIndex();
            if (best._itcEvaluator != null)
            {
                best._itcEvaluator.RoomExportCounts(out int withRoom, out int needRoom);
                logger.LogInformation($"ROOM-EXPORT: withRoom={withRoom} needRoom={needRoom}");
                if (needRoom > 0 && withRoom < needRoom)
                    logger.LogError(
                        $"ROOM-EXPORT-MISMATCH: exported {withRoom} rooms but {needRoom} meetings need one; " +
                        "the run JSON will not match the evaluator breakdown");
            }
            // A branch that did not improve still owns a *complete, room-filled* schedule: the
            // ITC evaluator fills rooms the seed never had (iku seeds carry zero classrooms),
            // so dropping the branch here exported a roomless schedule and score.py then
            // scored room cost 0. The ITC result is therefore always handed back when joint
            // rooms are on; the caller still refuses to rank it above a better baseline.
            bool itcExportable = best._itcEvaluator != null && Parameters.ItcJointRoomEnabled && IsComplete(best);
            if ((bestEstimate > baseEstimate || itcExportable) && IsComplete(best))
            {
                AcceptedDeltaEvents = best.DeltaEvents.ToList();
                logger.LogInformation($"ДО АЛГОРИМУ: {baseEstimate} ПІСЛЯ АЛГОРИТМУ {bestEstimate}");
                if(baseEstimate != 0)
                    logger.LogInformation($"МИ ЗРОБИЛИ КРАЩЕ НА {bestEstimate - baseEstimate}, АБО У: {bestEstimate / (double)baseEstimate} РАЗ");
                logger.LogInformation($"PROFILING ms: {Models.Genetic.Individual.ProfilingSummary()}");
                logger.LogInformation(
                    $"CHEAP-PROFILING: {Services.CheapEval.CheapEvaluationEngine.ProfilingSummary()}");

                if (best._itcEvaluator != null)
                {
                    logger.LogInformation(
                        $"ITC-INC: {Services.CheapEval.ItcIncrementalEvaluator.ProfilingSummary()} | {best._itcEvaluator.BreakdownSummary()}");
                    if (Interlocked.Read(ref Models.Genetic.Individual.LnsCalls) > 0)
                        logger.LogInformation($"ITC-LNS: {Models.Genetic.Individual.ItcLnsTelemetrySummary()}");
                    if (_jointBurstState.Calls > 0)
                    {
                        logger.LogInformation($"MICRO-JEPA: {_jointBurstState.MicroSummary()}");
                        logger.LogInformation($"ITC-JOINT-BURST: {_jointBurstState.Summary()}");
                    }
                    if (Diagnostics.OnlineRuinJepa.MultiCliqueEnabled)
                        logger.LogInformation($"MC-JEPA: {Diagnostics.OnlineRuinJepa.MultiCliqueTelemetry()}");
                }

                var result = new AlgorithmResultDTO();
                
                result.TotalEstimation = bestEstimate;
                
                result.ScheduleSlots = best.Slots.Values.Where(v => v.IsAssigned).Select(x => x.ScheduleSlot).ToList();
                
                // var slots = mapper.RefineIndividualSchedulleSlots(population[0]);
                // result.ScheduleSlots = slots;

                // result.ScheduleSlots = Slots.Values.Where(v => v.IsAssigned).Select(x => x.ScheduleSlot).ToList();
                result.Name = "Genetic";

                return result;
            }
            return null;
        }

        private bool TryRunKickSearch(
            Individual source,
            int kickSeriesCount,
            int localIterations,
            out Individual result)
        {
            var sourceScore = source.currentEstimation;
            var candidate = source.clone();
            candidate.Kick(kickSeriesCount);

            var savedPopulation = population;
            var savedGeneration = newGeneration;
            try
            {
                population = [candidate];
                for (var iteration = 0; iteration < Math.Max(1, localIterations); iteration++)
                {
                    newGeneration = new List<Individual>();
                    GeneticAlgorithm(iteration, candidate, null);

                    var next = newGeneration
                        .Where(IsComplete)
                        .Append(candidate)
                        .OrderByDescending(x => x.currentEstimation)
                        .FirstOrDefault();
                    if (next == null)
                        break;

                    candidate = next;
                    population[0] = candidate;
                }
            }
            finally
            {
                population = savedPopulation;
                newGeneration = savedGeneration;
            }

            result = candidate;
            return candidate.currentEstimation > sourceScore;
        }

        private static bool IsComplete(Individual individual)
        {
            return individual.Slots.Count > 0 && individual.Slots.Values.All(x => x.IsAssigned);
        }
        
        private Dictionary<SlotTracker, int> usedTrackers = new();

        //  Спробуємо використовувати мутації лише для серій в 5+ уроків
        [Obsolete("Метод перенесено до класу Individual")]
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public int MutationsForLongSeries(int prevEstimation)
        {
            if(!isInit)
                PreparePrivateGeneticCache();

            var list = FirstTrackers.Select(e => e).Where(e => (!usedTrackers.ContainsKey(e) || usedTrackers[e] < 3) && e is { IsLowDaysDanger: false, ScheduleSlot.LessonSeriesLength: > 4 }).ToList();
            var firstRandomLesson = list.ElementAt(_random.Next(0, list.Count));
            
            // lets add to not repeat it...
            if (!usedTrackers.TryAdd(firstRandomLesson, 1))
            {
                usedTrackers[firstRandomLesson]++;
            }

            var candidateDomain = firstRandomLesson.AvailableDomains;

            var cacheTrackers = firstRandomLesson.ScheduleSlot.GroupSubject.ScheduleSlots
                .Select(slot => Slots[slot])
                .Where(tracker => tracker.SeriesId == firstRandomLesson.SeriesId)
                .OrderBy(tracker => tracker.ScheduleSlot.LessonNumber)
                .ToList();
            List<DomainValue> cacheDomains = new List<DomainValue>();
            foreach (var tracker in cacheTrackers)
            {
                var cachedDomainVal = new DomainValue();
                cachedDomainVal.PairNumber = tracker.ScheduleSlot.PairNumber;
                cachedDomainVal.Date = tracker.ScheduleSlot.Date;
                cacheDomains.Add(cachedDomainVal);
            }
            var cacheSlot = firstRandomLesson.ScheduleSlot;

            var cacheDomain = new DomainValue();
            cacheDomain.PairNumber = cacheSlot.PairNumber;
            cacheDomain.Date = cacheSlot.Date;
            var aSlots = GetAssignedSlots();
            foreach (var domain in candidateDomain)
            {
                bool isVld = ValidateAssignment(firstRandomLesson, domain, aSlots);

                if (isVld)
                {
                    // візьмем трекери для інших занять дисципліни, щоб також перепризначити їх
                    var freeTRackers = firstRandomLesson.ScheduleSlot.GroupSubject.ScheduleSlots
                        .Select(slot => Slots[slot])
                        .Where(tracker => !tracker.IsFirstTrackerInSeries && tracker.SeriesId == firstRandomLesson.SeriesId)
                        .OrderBy(tracker => tracker.ScheduleSlot.LessonNumber)
                        .ToList();
                    freeTRackers.ForEach(x => SetSlotUnAssigned(x));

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
                            
                            // залогуємо наші зміни щоб було легше шукати в excel таблиці різницю з дефолт алгоритмом
                            logger.LogInformation($"БУЛО: ВИКЛАДАЧ:{firstRandomLesson.ScheduleSlot.GroupSubject.Teacher.Name}|ДАТА:{cacheDomain.Date}|НОМЕР:{cacheDomain.PairNumber} СТАЛО:ДАТА:{firstRandomLesson.ScheduleSlot.Date}|НОМЕР:{firstRandomLesson.ScheduleSlot.PairNumber} ");
                            return res;
                        }
                    }
                }
            }
            
            var trackerToRestore = firstRandomLesson.ScheduleSlot.GroupSubject.ScheduleSlots
                .Select(slot => Slots[slot])
                .Where(tracker => tracker.SeriesId == firstRandomLesson.SeriesId)
                .OrderBy(tracker => tracker.ScheduleSlot.LessonNumber)
                .ToList();

            for (int i = 0; i < trackerToRestore.Count; i++)
            {
                SetSlotAssignedGenetic(trackerToRestore[i], cacheDomains[i]);
            }
            return Estimate();
        }


        private int limit = 10;
        
        [Obsolete("Метод перенесено до класу Individual")]
        // todo рідко але іноді буває розклад отриманий після мутацій не зберігається в API, необхідно знайти де могли б втратитись дані.
        // UPD: наче після того як вийшло відновлювати дані такого поки більше не відбувається...
        public int Mutations(int prevEstimation)
        {

            // todo Достатньо буде створити 1 раз, далі скопіюється з інших джерел
            if(!isInit)
                PreparePrivateGeneticCache();
            
            // Перші заняття в серії - наша популяція з якою ми граємось
            
            // беремо випадковий елемент популяції
            // todo вигадати як переробити щоб не брати кожен раз дисципліну випадково з нуля, а, наприклад, брати зі стеку, та заносити в окремий стек які дисципліни мали успішні та неуспішні мутації, бо цікаво погратись яка комбінація в середньому вигідніша
            var list = FirstTrackers.Select(e => e).Where(e => (!usedTrackers.ContainsKey(e) || usedTrackers[e] < 3) && e is { IsLowDaysDanger: false, ScheduleSlot.LessonSeriesLength: < 4 }).ToList();
            // var list = FirstTrackers.Select(e => e).Where(e => !e.IsLowDaysDanger).ToList();
            var firstRandomLesson = list.ElementAt(_random.Next(0, list.Count));
            
            if (!usedTrackers.TryAdd(firstRandomLesson, 1))
            {
                usedTrackers[firstRandomLesson]++;
            }

            // беремо лише той який не стоїть першою можливою датою (тому, що так покращення не дуже очевидне)
            
            // var firstRandomLesson = _population.ElementAt(_random.Next(0,_population.Count));
            
            // відмінити призначення 1 слоту
            // upd не потрібно бо ми робимо ValidateAssignment а потім SetSlotAssignedGenetic
            // firstRandomLesson.IsAssigned = false;
            // SetSlotUnAssigned(firstRandomLesson);
            
            // ResetUnAssignedFirstSlots(firstRandomLesson);
            // SetSlotUnAssigned(firstRandomLesson);
            // і змінюємо його на доступний домен, намагаємось змінити всі інші наступні заняття, перевіряючи констрейнти (is valid)
            var candidateDomain = firstRandomLesson.AvailableDomains;
            
            // скоріш за все для дисциплін з малою кількістю занять і багатьма варіантами,
            // можна обмежити кількість тих доменів що розглядаємо до третини, якщо перша третина не підійшла,
            // мало сенсу розглядати інші
            // if (candidateDomain.Count > 40)
            // {
            //     candidateDomain = new SortedSet<DomainValue>(candidateDomain.Take(40));
            // }

            // збережемо інформацію про всі заняття в цій дисципліні щоб потім відновити назад якщо призначення не відбулось
            var cacheTrackers = firstRandomLesson.ScheduleSlot.GroupSubject.ScheduleSlots
                .Select(slot => Slots[slot])
                .Where(tracker => tracker.SeriesId == firstRandomLesson.SeriesId)
                .OrderBy(tracker => tracker.ScheduleSlot.LessonNumber)
                .ToList();

            List<DomainValue> cacheDomains = new List<DomainValue>();
            foreach (var tracker in cacheTrackers)
            {
                var cachedDomainVal = new DomainValue();
                cachedDomainVal.PairNumber = tracker.ScheduleSlot.PairNumber;
                cachedDomainVal.Date = tracker.ScheduleSlot.Date;
                // var slot = tracker.ScheduleSlot.Clone(firstRandomLesson.ScheduleSlot.GroupSubject);
                cacheDomains.Add(cachedDomainVal);
            }
            
            // cacheTrackers.ForEach(t => t.Clone(t.ScheduleSlot.Clone(firstRandomLesson.ScheduleSlot.GroupSubject)));

            var cacheSlot = firstRandomLesson.ScheduleSlot;

            var cacheDomain = new DomainValue();
            cacheDomain.PairNumber = cacheSlot.PairNumber;
            cacheDomain.Date = cacheSlot.Date;
            
            // var cacheSlotDate = cacheSlot.Date;
            // var cacheSlotLessonNumber = cacheSlot.LessonNumber;
            // var cacheSlotLessonSeriesLength = cacheSlot.LessonSeriesLength;
            // var cacheSlotGroupSubject = cacheSlot.GroupSubject;
            // var lessonShift = firstRandomLesson.WeekShift;
            var aSlots = GetAssignedSlots();
            foreach (var domain in candidateDomain)
            {
                // var currDate = domain.Date;
                // var currPairNum = domain.PairNumber;

                // перевірити чи можемо призначити цей домен
                bool isVld = ValidateAssignment(firstRandomLesson, domain, aSlots);

                if (isVld)
                {
                    // візьмем трекери для інших занять дисципліни, щоб також перепризначити їх
                    // todo подивитись як у розкладі змінюються підгрупи після мутацій, чи всі разом перепризначаються чи окремо
                    var freeTRackers = firstRandomLesson.ScheduleSlot.GroupSubject.ScheduleSlots
                        .Select(slot => Slots[slot])
                        .Where(tracker => !tracker.IsFirstTrackerInSeries && tracker.SeriesId == firstRandomLesson.SeriesId)
                        .OrderBy(tracker => tracker.ScheduleSlot.LessonNumber)
                        .ToList();
                    freeTRackers.ForEach(x => SetSlotUnAssigned(x));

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
                            
                            // якщо вже стало краще - варто зберегти зміни, ніж далі шукати інші варіанти
                            return res;
                            
                            // todo а що якщо ми отримуємо певну кращу оцінку після мутації
                            // ми будемо перевіряти і інші варіанти бо раптом саме для цієї серії є ще щось краще?
                            // тоді можна буде перебрати всі варіанти, і вибрати найкращий з усіх
                        }
                    }
                }
            }
            
            // зараз нам нічого не треба відновлювати
            // але в майбутньому треба буде перепризначати все назад на тих самих даних
            // не залишаючи слідів у випадку якщо призначення було не вигідне / не успішне
            // щоб не відновлювати все копіюванням
            // return Estimate();
            // UPD: зроблено! І навіть наче працює :)
            // поки закоментуємо
            // var before = Estimate();
            
            // todo доробити повернення до попереднього стану
            // UPD: зроблено! І навіть наче працює :)
            
            var trackerToRestore = firstRandomLesson.ScheduleSlot.GroupSubject.ScheduleSlots
                .Select(slot => Slots[slot])
                .Where(tracker => tracker.SeriesId == firstRandomLesson.SeriesId)
                .OrderBy(tracker => tracker.ScheduleSlot.LessonNumber)
                .ToList();

            for (int i = 0; i < trackerToRestore.Count; i++)
            {
                SetSlotAssignedGenetic(trackerToRestore[i], cacheDomains[i]);
            }
            // var after = Estimate();
            // logger.LogInformation($"BEFORE: {before} AFTER {after}");

            // якщо нічого не змінилось, ми просто перезапустимо мутацію.
            // todo це ж може переповнитись стек, треба переробити метод щоб він виконався до раз 10-20
            // а після цього вважати що мутації поки не приносять результату, і виконати інший метод
            if (limit > 0)
                Mutations(prevEstimation);
            // return Mutations(prevEstimation);
            return Estimate();

            SetSlotAssignedGenetic(firstRandomLesson, cacheDomain);
            // firstRandomLesson.IsAssigned = true;
            
            var freeTR = firstRandomLesson.ScheduleSlot.GroupSubject.ScheduleSlots
                .Select(slot => Slots[slot])
                .Where(tracker => !tracker.IsFirstTrackerInSeries && tracker.SeriesId == firstRandomLesson.SeriesId)
                .OrderBy(tracker => tracker.ScheduleSlot.LessonNumber)
                .ToList();
            
            freeTR.ForEach(x => SetSlotUnAssigned(x));
            freeTR.ForEach(e => Slots[e.ScheduleSlot] = e);

            ApplySynchronizedDomainPatternGenetic(firstRandomLesson, aSlots);
            ForwardCheck(firstRandomLesson,firstRandomLesson.AssignStep);
            return Estimate();

        }
        
        private bool ApplySynchronizedDomainPatternGenetic(SlotTracker currentTracker, AssignedSlotsDTO assignedSLots)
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

        
        List<long> swappedTeachers = new List<long>();
        List<int?> swappedSeries = new List<int?>();
        
        // Заміна місцями двох ідентичних дисциплін однієї і тієї самої групи

        private List<Individual> population = new List<Individual>();
        private List<Individual> newGeneration = new List<Individual>();

        internal void PopulationMutationsForLongSeries(Individual individual, List<Individual> output)
        {
            var newPop = TryMutationTournament(
                individual, 4, -1, out var mutatedSeriesDomain);
            // var mutatedSeriesDomain = newPop.MutationsForLongSeries(population.currentEstimation);
            if (newPop == null)
                return;

            if (newPop.currentEstimation >= individual.currentEstimation)
                output.Add(newPop);
            // legacy move-transfer: у parallel РЕЖИМІ ВИМКНЕНО (race на
            // population[0]; та сама ідея, що зафальшивив delta-replay)
            if (!_parallelRun && individual != population[0] &&
                individual.currentEstimation < population[0].currentEstimation &&
                newPop.currentEstimation > individual.currentEstimation &&
                newPop.currentEstimation < population[0].currentEstimation
               )
            {
                logger.LogInformation($"Намагаємось перенести зміни на кращий розклад");
                if (mutatedSeriesDomain != null)
                {
                    population[0].ApplyMutation((KeyValuePair<int, DomainValue>)mutatedSeriesDomain);
                }
            }
        }

        internal void PopulationMutationsForShortSeries(Individual individual, List<Individual> output)
        {
            var clonedIndividual = TryMutationTournament(
                individual, -1, 3, out var mutatedSeriesDomain);
            if (clonedIndividual == null)
                return;

            if (clonedIndividual.currentEstimation >= individual.currentEstimation)
                output.Add(clonedIndividual);
            if (!_parallelRun && individual != population[0] &&
                individual.currentEstimation < population[0].currentEstimation &&
                clonedIndividual.currentEstimation > individual.currentEstimation &&
                clonedIndividual.currentEstimation < population[0].currentEstimation
               )
            {
                logger.LogInformation($"Намагаємось перенести зміни на кращий розклад");
                if (mutatedSeriesDomain != null)
                {
                    population[0].ApplyMutation((KeyValuePair<int, DomainValue>)mutatedSeriesDomain);
                }
            }
        }

        /// <summary>
        /// ITC-оператор: мутація цілого класу (скан доменів першого слоту серії)
        /// без фільтра IsLowDaysDanger, який в ITC-кодуванні (1-заняттєві серії)
        /// відсікав усі класи. Старі оператори не змінюються.
        /// </summary>
        /// <summary>
        /// Current non-monotone slack for the plateau operators (OP:15, OP:14, room polish).
        /// Zero unless <see cref="AlgorithmParams.ItcPlateauAcceptEnabled"/> is on; otherwise
        /// it cools linearly from <see cref="AlgorithmParams.ItcPlateauSlackStart"/> to zero
        /// over <see cref="AlgorithmParams.ItcPlateauCoolFrac"/> of the run, so late steps are
        /// monotone again and the incumbent cannot be left worse than the monotone result.
        /// </summary>
        private int CurrentPlateauSlack()
        {
            if (!Parameters.ItcPlateauAcceptEnabled || Parameters.ItcPlateauSlackStart <= 0)
                return 0;

            // Stagnation-driven sawtooth. A clock-based window is useless on lums: every
            // improvement lands inside the first second, so by the time the search reaches
            // the flat part the slack has already cooled to zero (measured slackWins=0).
            int trigger = Parameters.ItcPlateauStagnationTrigger;
            if (trigger > 0)
            {
                int flat = _liveBestStagnation;
                if (flat < trigger)
                {
                    Interlocked.Increment(ref _plateauSlackZeroIters);
                    return 0;
                }
                int span = Math.Max(1, Parameters.ItcPlateauReheatAfter);
                int pos = (flat - trigger) % span;
                int saw = (int)Math.Round(Parameters.ItcPlateauSlackStart * (1.0 - (double)pos / span));
                Interlocked.Increment(ref _plateauSlackHotIters);
                Interlocked.Exchange(ref _plateauSlackLast, saw);
                if (saw > Interlocked.Read(ref _plateauSlackMax))
                    Interlocked.Exchange(ref _plateauSlackMax, saw);
                return saw;
            }

            if (Parameters.TimeoutInSeconds <= 0)
                return 0;
            double coolFrac = Parameters.ItcPlateauCoolFrac;
            if (coolFrac <= 0d)
                return Parameters.ItcPlateauSlackStart;
            double frac = _runStopwatch.Elapsed.TotalSeconds / Math.Max(1.0, Parameters.TimeoutInSeconds);
            if (frac >= coolFrac)
                return 0;
            double cooled = 1.0 - frac / coolFrac;
            return (int)Math.Round(Parameters.ItcPlateauSlackStart * cooled);
        }

        private int CurrentAcceptFloor(Individual individual) =>
            _barrierAcceptance != null
                ? _barrierAcceptance.GetAcceptFloor(individual.currentEstimation, _liveBestEstimate, _liveStagnation)
                : individual.currentEstimation;

        internal void PopulationClassMutationsItc(Individual individual, List<Individual> output)
        {
            var acceptFloor = CurrentAcceptFloor(individual);
            var clonedIndividual = TryMutationTournament(individual, -1, 3, out _, itcMode: true, mutateInPlace: _canMutateInPlace);
            if (clonedIndividual == null)
                return;
            if (clonedIndividual.currentEstimation >= acceptFloor)
                output.Add(clonedIndividual);
        }

        /// <summary>
        /// ITC-оператор: два послідовні класові скани (використовується, коли
        /// жоден одиночний хід не покращує оцінку — локальні плато).
        /// </summary>
        /// <summary>
        /// ITC-EVICT-CHAIN: освіта потомка цілочисельним виселенням блокувальників
        /// (потрібні спільні групи в DTO та ExtraItcOperators >= 3).
        /// </summary>
        internal void PopulationEvictChainItc(Individual individual, List<Individual> output)
        {
            if (Parameters.ExtraItcOperators < 3)
            {
                PopulationChainRelocate(individual, output);
                return;
            }
            var acceptFloor = CurrentAcceptFloor(individual);
            var bypassJepa = Parameters.MoveJevJepaSkipOp11 ||
                             (_surrogateMetaGate != null && Parameters.MoveJevJepaAutoGate && !_surrogateMetaGate.PreferJepa);
            var clone = individual.TryEvictChainMove(Parameters.EvictChainMaxClasses, bypassJepa: bypassJepa, mutateInPlace: _canMutateInPlace);
            if (clone == null)
                return;
            if (clone.currentEstimation >= acceptFloor)
                output.Add(clone);
        }

        /// <summary>
        /// Opt-in ITC operator (ExtraItcOperators >= 4): several eviction-chain
        /// targets per generation. The exact room-aware fitness still decides
        /// acceptance; the GA core is unchanged.
        /// </summary>
        internal void PopulationRoomAwareEvictChainItc(Individual individual, List<Individual> output)
        {
            if (Parameters.ExtraItcOperators < 4)
            {
                PopulationEvictChainItc(individual, output);
                return;
            }
            var acceptFloor = CurrentAcceptFloor(individual);
            var clone = individual.TryRoomAwareEvictChainMove(
                Parameters.EvictChainMaxClasses,
                Parameters.EvictChainAttempts,
                _onlineLatentAdapter,
                _liveBaseEstimate,
                _liveStagnation,
                _surrogateMetaGate,
                _liveBestStagnation,
                _onlineSeriesMemory,
                acceptFloor,
                _conflictMemory,
                _latentTabuMemory,
                mutateInPlace: _canMutateInPlace);
            if (clone == null)
                return;
            if (clone.currentEstimation >= acceptFloor)
                output.Add(clone);
        }

        private List<MetaAction> BuildMetaActions()
        {
            var actions = new List<MetaAction>();
            var minK = Parameters.ClusterRuinMinClasses;
            var maxK = Parameters.ClusterRuinMaxClasses;
            var isItc = string.Equals(Parameters.Adapter, "itc", StringComparison.OrdinalIgnoreCase);

            if (isItc)
            {
                actions.Add(new MetaAction(9, -1, 0, 0, "cls_mut"));
                actions.Add(new MetaAction(10, -1, 0, 0, "dbl_mut"));
                actions.Add(new MetaAction(11, -1, 0, 0, "evict"));
                if (Parameters.ExtraItcOperators >= 4)
                    actions.Add(new MetaAction(12, -1, 0, 0, "room_evict"));
                if (Parameters.ExtraItcOperators >= 6)
                    actions.Add(new MetaAction(14, -1, 0, 0, "itc_lns"));
                if (Parameters.ItcTimeSwapEnabled)
                    actions.Add(new MetaAction(15, -1, 0, 0, "time_swap"));
                if (Parameters.ItcFeasibilityRepairEnabled)
                    actions.Add(new MetaAction(16, -1, 0, 0, "feas_repair"));
            }
            else
            {
                actions.Add(new MetaAction(0, -1, 0, 0, "chain"));
                actions.Add(new MetaAction(1, -1, 0, 0, "long_mut"));
                actions.Add(new MetaAction(2, -1, 0, 0, "swap"));
                actions.Add(new MetaAction(3, -1, 0, 0, "short_mut"));
                actions.Add(new MetaAction(5, -1, 0, 0, "destroy"));
                actions.Add(new MetaAction(8, -1, 0, 0, "hotspot"));
                if (Parameters.ExtraItcOperators >= 1) actions.Add(new MetaAction(9, -1, 0, 0, "cls_mut"));
                if (Parameters.ExtraItcOperators >= 2) actions.Add(new MetaAction(10, -1, 0, 0, "dbl_mut"));
                if (Parameters.ExtraItcOperators >= 3) actions.Add(new MetaAction(11, -1, 0, 0, "evict"));
                if (Parameters.ExtraItcOperators >= 4) actions.Add(new MetaAction(12, -1, 0, 0, "room_evict"));
            }

            if (Parameters.ExtraItcOperators >= 5)
            {
                actions.Add(new MetaAction(13, 0, minK, maxK, "ruin_blk"));
                actions.Add(new MetaAction(13, 1, minK, maxK, "ruin_day"));
                actions.Add(new MetaAction(13, 2, minK, maxK, "ruin_bfs"));
                actions.Add(new MetaAction(13, 3, minK, maxK, "ruin_hot"));
                if (Parameters.ClusterRuinCohortEnabled)
                    actions.Add(new MetaAction(13, 4, Math.Max(3, minK), Parameters.ClusterRuinCohortMaxClasses, "ruin_cohort"));
            }
            return actions;
        }

        internal void PopulationItcMacroLns(Individual individual, List<Individual> output)
        {
            var tracer = MacroLnsTracer();
            if (tracer != null)
            {
                tracer.Iteration = _traceIteration;
                tracer.Stagnation = _traceStagnation;
                tracer.ElapsedMs = _runStopwatch.ElapsedMilliseconds;
                tracer.NormBase = _macroTraceBase > 0 ? _macroTraceBase : individual.currentEstimation;
                tracer.TimeoutMs = Parameters.TimeoutInSeconds * 1000.0;
            }
            var acceptFloor = CurrentAcceptFloor(individual);
            // Крок 2b: cooldown нещодавно провалених таргетів (лише при backoff).
            Func<long, bool>? skipTarget = null;
            List<long>? triedTargets = null;
            if (Parameters.ItcMacroLnsAdaptiveBackoff)
            {
                skipTarget = key => _op14RecentFail.TryGetValue(key, out var since) &&
                                    _traceIteration - since < Op14TargetCooldownIters;
                triedTargets = new List<long>();
            }
            // OP:14 already supports a barrier floor; reuse it for the plateau slack so a
            // temporarily worse macro move can unlock a joint time+room rebuild.
            int plateauSlack14 = CurrentPlateauSlack();
            if (plateauSlack14 > 0)
            {
                int widened = individual.currentEstimation - plateauSlack14;
                if (widened > acceptFloor)
                    acceptFloor = widened;
            }
            var res = individual.TryItcMacroLns(
                Math.Max(12, Parameters.EvictChainMaxClasses + 4),
                acceptFloor,
                _conflictMemory,
                mutateInPlace: _canMutateInPlace,
                tracer: tracer,
                skipTarget: skipTarget,
                triedTargets: triedTargets);
            if (Parameters.ItcMacroLnsAdaptiveBackoff)
            {
                int basePeriod = Math.Max(1, Parameters.ItcMacroLnsPeriod);
                if (res != null)
                {
                    // Перемога: скидаємо backoff.
                    _op14EmptyStreak = 0;
                    _op14Period = 0;
                }
                else
                {
                    _op14EmptyStreak++;
                    _op14Period = Math.Min(
                        Math.Max(240, basePeriod),
                        basePeriod << Math.Min(_op14EmptyStreak, 4)); // 36→72→144→288→240cap
                    if (triedTargets != null)
                        foreach (var key in triedTargets)
                            _op14RecentFail[key] = _traceIteration;
                }
            }
            if (res == null)
                return;
            if (res.currentEstimation >= acceptFloor)
                output.Add(res);
        }

        /// <summary>
        /// OP:15 ITC-TIME-SWAP. Opt-in via <see cref="AlgorithmParams.ItcTimeSwapEnabled"/>;
        /// falls back to OP:14 so an unexpected dispatch still runs a legal ITC operator.
        /// </summary>
        /// <summary>
        /// OP:17 — ручка 3 мета-солвера 2B: JEPA Cluster Ruin через той самий
        /// <c>TryItcRuinRecreate</c>, що й ILS-збурення (латентний вибір кластера + точний відкат).
        /// </summary>
        internal void PopulationItcRuinRecreate(Individual individual, List<Individual> output)
        {
            var eval = individual.ItcEvaluatorOrNull;
            // Те саме для ручки 3: у fixed/UCB це стандартний ruin без JEPA
            // (OnlineRuinJepa.Enabled == false), у meta — латентний вибір кластера.
            if (eval == null || (!Parameters.ItcRuinRecreateEnabled && !MetaSolverActive))
                return;
            int ruinMin = Math.Max(2, Parameters.ItcRuinRecreateMin);
            int ruinMax = Math.Max(ruinMin, Parameters.ItcRuinRecreateMax);
            var ruined = individual.TryItcRuinRecreate(
                ruinMin, ruinMax, Math.Max(0, Parameters.DestroyRepairMaxAcceptedLoss), _random, (int)_searchIterations);
            if (ruined != null && !ReferenceEquals(ruined, individual))
                output.Add(ruined);
        }

        /// <summary>
        /// OP:19 — JEPA-guided coupled multi-clique LNS (opt-in). Викликається рідко (період
        /// ItcMultiCliquePeriod, типово 72), бо коштує 5–25 мс: робота йде з двома кліками
        /// одночасно, і саме тому вона недосяжна для OP:14 Mode 2.
        /// </summary>
        internal void PopulationItcJepaMultiClique(Individual individual, List<Individual> output)
        {
            if (individual.ItcEvaluatorOrNull == null)
                return;
            individual.TryItcJepaMultiCliqueLns(
                Parameters.ItcMultiCliqueBudgetMs,
                Parameters.ItcMultiCliqueMaxUnion,
                _liveStagnation);
        }

        /// <summary>OP:18 — ручка 4 мета-солвера 2B: Room Polish на робочому індивіді.</summary>
        internal void PopulationItcRoomPolish(Individual individual, List<Individual> output)
        {
            if (individual.ItcEvaluatorOrNull == null || Parameters.ItcRoomPolishMaxClasses <= 0)
                return;
            individual.TryRoomPolish(
                Parameters.ItcRoomPolishMaxClasses,
                Parameters.ItcDeterministicEnabled ? long.MaxValue : Parameters.ItcRoomPolishBudgetMs,
                CurrentPlateauSlack());
        }

        /// <summary>
        /// OP:20 — ручка 5: persistent class-level joint (time, room) LAHC burst поверх
        /// detached-копії ItcIncrementalEvaluator. Мутує індивіда in-place лише коли detached
        /// best строго кращий; жодних клонів 12k слотів у внутрішньому циклі.
        /// </summary>
        internal void PopulationItcClassJointBurst(Individual individual, List<Individual> output)
        {
            var ev = individual.ItcEvaluatorOrNull;
            if (ev == null)
                return;
            ev.FlushDirtyInScan();
            bool infeasible = ev.CurrentHardViolations > 0 || ev.CurrentRoomConflicts > 0;
            // Phase 1 gets a longer 45 ms block: the whole schedule is repaired inside the
            // detached shadow, one full block per routing decision (no fills, no other arms).
            int budgetMs = infeasible
                ? 45
                : Math.Clamp(15 + ev.Model.ClassCount / 100, 20, 45);
            int stepCap = Parameters.ItcDeterministicEnabled
                ? Services.CheapEval.ItcJointBurstState.DeterministicStepCap
                : 0;
            // Deterministic mode: the shared RNG is polluted by wall-clock-bounded loops of
            // other arms (they can stop after a different number of draws while producing the
            // same score). The burst therefore owns a dedicated stream seeded from RandomSeed.
            Random rng = _random;
            if (Parameters.ItcDeterministicEnabled)
            {
                _jointBurstState.DeterministicRng ??= new Random(
                    (Parameters.RandomSeed != 0 ? Parameters.RandomSeed : 12345) ^ 0x5EEDB005);
                rng = _jointBurstState.DeterministicRng;
            }
            individual.TryItcClassJointBurst(_jointBurstState, rng, budgetMs, stepCap);
        }

        internal void PopulationItcTimeSwap(Individual individual, List<Individual> output)
        {
            // Ручка 2 = OP:15 із внутрішнім slack у ВСІХ трьох мульти-ручкових режимах
            // (fixed rotation / UCB / meta). У 2C тут стояв лише JevJepaMetaEnabled, тому
            // ga_all_fixed і ga_ucb таймсвапа не отримували взагалі (Arm 2 падав у OP:14),
            // і абляція на lums була нечесною — обидва армі сиділи рівно на base.
            if (!Parameters.ItcTimeSwapEnabled && !MetaSolverActive)
            {
                PopulationItcMacroLns(individual, output);
                return;
            }
            var acceptFloor = CurrentAcceptFloor(individual);
            // A neutral swap is the whole point on a saturated plateau (lums): the
            // score cannot improve until some class leaves a blocked time, and every
            // improving neighbour is exhausted. Only allow it once we are stuck, or
            // always when the plateau acceptance is on.
            int plateauSlack = CurrentPlateauSlack();
            bool allowNeutral = (Parameters.ItcPlateauAcceptEnabled && Parameters.ItcPlateauNeutralAlways) ||
                                (Parameters.ItcTimeSwapNeutralMinStagnation > 0 &&
                                 _liveStagnation >= Parameters.ItcTimeSwapNeutralMinStagnation);
            var res = individual.TryItcTimeSwap(
                Parameters.ItcDeterministicEnabled ? long.MaxValue : Parameters.ItcTimeSwapBudgetMs,
                Parameters.ItcTimeSwapHotClasses,
                Parameters.ItcTimeSwapCandLimit,
                allowNeutral,
                mutateInPlace: _canMutateInPlace,
                acceptSlack: plateauSlack);
            if (res == null)
                return;
            // Under plateau acceptance a temporarily worse offspring is exactly the point,
            // so the population floor must open up by the same slack.
            if (res.currentEstimation >= acceptFloor - plateauSlack)
                output.Add(res);
        }

        /// <summary>
        /// OP:16 ITC-FEASIBILITY-REPAIR. Opt-in; only does work while the schedule is
        /// hard-infeasible, so a feasible run pays one comparison per call.
        /// </summary>
        internal void PopulationItcFeasibilityRepair(Individual individual, List<Individual> output)
        {
            if (!Parameters.ItcFeasibilityRepairEnabled)
            {
                PopulationItcMacroLns(individual, output);
                return;
            }
            var acceptFloor = CurrentAcceptFloor(individual);
            // The repair mutates the individual in place: it is a state transition on a
            // hard-infeasible schedule, not a proposal that can be re-scored later.
            bool changed = individual.TryItcFeasibilityRepair(Parameters.ItcFeasibilityRepairBudgetMs);
            if (!changed)
                return;
            if (individual.currentEstimation >= acceptFloor)
                output.Add(_canMutateInPlace ? individual : CloneHelper.clone(individual));
        }

        private ItcMacroLnsTracer? MacroLnsTracer()        {
            if (_macroLnsTracerInit)
                return _macroLnsTracer;
            _macroLnsTracerInit = true;
            var path = Parameters.ItcMacroLnsTraceFile;
            if (string.IsNullOrWhiteSpace(path))
                return null;
            try
            {
                _macroLnsTracer = new ItcMacroLnsTracer(
                    path, Root.Id.ToString(), Parameters.RandomSeed);
                logger.LogInformation(
                    "ITC-MACRO-TRACE: writing OP:14 trace to {Path}", path);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "ITC-MACRO-TRACE: failed to open {Path}", path);
                _macroLnsTracer = null;
            }
            return _macroLnsTracer;
        }

        internal void PopulationClusterRuinRepair(
            Individual individual,
            List<Individual> output,
            int familyOverride = -1,
            int? minKOverride = null,
            int? maxKOverride = null)
        {
            // 2C: у мета-режимі OP:13 — це ручка 4, і вона має виконуватись навіть коли
            // ExtraItcOperators=4 (AcaTime-конфіг): інакше вона тихо падала в DestroyRepair,
            // JEPA-індекс не ініціалізувався і coupling лишався холодним (pairs=0, init=[0,0]).
            if (Parameters.ExtraItcOperators < 5 && !Parameters.MetaControllerEnabled && !MetaSolverActive)
            {
                PopulationDestroyRepair(individual, output);
                return;
            }
            var acceptFloor = CurrentAcceptFloor(individual);
            // 2C-fix2: на AcaTime OP:13 — це Arm 1 двoручкового мета-солвера, і він мусить
            // вкладатись у 25-мс блок. Дефолтні attempts/candCap давали 168 мс на виклик
            // (виміряно в 9e0a3d9: ms=[60,168]), тому в блоці Arm 1 беремо урізаний пул
            // (2 структурні + 4 латентні кандидати) і жорсткий бюджет 25 мс на сам OP:13.
            // Дискримінатор — НЕ Adapter (він «itc» і на AcaTime-знімках), а наявність
            // ITC-оцінювача в індивіда.
            bool leanClusterRuin = MetaSolverActive &&
                                   individual.ItcEvaluatorOrNull == null &&
                                   _metaBlockOpen && _metaBlockArm == 1;
            int clusterAttempts = leanClusterRuin ? Math.Min(Parameters.ClusterRuinAttempts, 1) : Parameters.ClusterRuinAttempts;
            int clusterCandCap = leanClusterRuin ? Math.Min(Parameters.ClusterRuinCandCap, 8) : Parameters.ClusterRuinCandCap;
            var clone = individual.TryClusterRuinRepair(
                minKOverride ?? Parameters.ClusterRuinMinClasses,
                maxKOverride ?? Parameters.ClusterRuinMaxClasses,
                clusterAttempts,
                clusterCandCap,
                familyOverride,
                _onlineSeriesMemory,
                acceptFloor,
                _conflictMemory,
                mutateInPlace: _canMutateInPlace,
                leanPool: leanClusterRuin,
                budgetMs: leanClusterRuin ? 25 : 0);
            if (clone == null)
                return;
            if (clone.currentEstimation >= acceptFloor)
                output.Add(clone);
        }

        internal void PopulationDoubleClassMutationItc(Individual individual, List<Individual> output)
        {
            var prevEst = individual.currentEstimation;
            var acceptFloor = CurrentAcceptFloor(individual);
            var used = new HashSet<int>();
            var first = individual.TryBestDomainMutation(
                prevEst, -1, 3, used,
                out var mut1, out var trackers1, out var orig1,
                Parameters.MutationDomainCandidates, itcMode: true);
            if (first == null || mut1 == null || trackers1 == null || orig1 == null)
                return;

            var origEval1 = individual.LastAppliedOrigEval;
            var shift1 = individual._itcEvaluator?.CaptureLastShift() ?? (-1, -1);
            used.Add(mut1.Value.Key);
            var second = individual.TryBestDomainMutation(
                individual.currentEstimation, -1, 3, used,
                out _, out var trackers2, out var orig2,
                Parameters.MutationDomainCandidates, itcMode: true);
            var origEval2 = second != null ? individual.LastAppliedOrigEval : null;

            if (second == null || trackers2 == null || orig2 == null ||
                individual.currentEstimation < acceptFloor || !IsComplete(individual))
            {
                if (second != null && trackers2 != null && orig2 != null)
                    individual.UndoSeriesPlacementExact(trackers2, orig2, origEval2);
                individual.UndoSeriesPlacementExact(trackers1, orig1, origEval1, shift1.Blocker, shift1.PrevRoom);
                individual.currentEstimation = individual._itcEvaluator != null ? individual.Estimate() : prevEst;
                return;
            }

            if (_canMutateInPlace && individual.currentEstimation >= prevEst)
            {
                output.Add(individual);
                return;
            }

            var clone = CloneHelper.clone(individual);
            clone.currentEstimation = individual.currentEstimation;
            individual.UndoSeriesPlacementExact(trackers2, orig2, origEval2);
            individual.UndoSeriesPlacementExact(trackers1, orig1, origEval1, shift1.Blocker, shift1.PrevRoom);
            individual.currentEstimation = individual._itcEvaluator != null ? individual.Estimate() : prevEst;
            output.Add(clone);
        }

        private Individual? TryMutationTournament(
            Individual individual,
            int minSeriesLength,
            int maxSeriesLength,
            out KeyValuePair<int, DomainValue>? selectedMutation,
            bool itcMode = false,
            bool mutateInPlace = false)
        {
            selectedMutation = null;
            var prevEstimation = individual.currentEstimation;
            var bestScore = prevEstimation;
            List<SlotTracker>? bestTrackers = null;
            List<DomainValue>? bestOrigDomains = null;
            (int ClassIdx, int TimeK, int RoomR)[]? bestOrigEval = null;
            DomainValue? bestDomain = null;
            var attempts = Math.Max(1, Parameters.MutationTournamentAttempts);
            // виключення серій діє лише в межах однієї операції: серія, що
            // не дала покращення зараз, може стати вигідною після інших змін
            var tournamentUsedSeries = new HashSet<int>();

            for (var attempt = 0; attempt < attempts; attempt++)
            {
                // скан виконується напряму на individual: TryBestDomainMutation
                // сам відновлює стан між спробами доменів, а переможця можна
                // відкочувати через UndoSeriesPlacementExact. Тут навіть переможця не
                // клонуємо всередині циклу — лише запам'ятовуємо хід і відтворюємо раз у кінці.
                var mutated = individual.TryBestDomainMutation(
                    prevEstimation,
                    minSeriesLength,
                    maxSeriesLength,
                    tournamentUsedSeries,
                    out var mutation,
                    out var appliedTrackers,
                    out var appliedOriginalDomains,
                    Parameters.MutationDomainCandidates,
                    itcMode);

                if (mutated == null || mutation == null)
                    continue;

                var mutOrigEval = individual.LastAppliedOrigEval;
                var score = mutated.currentEstimation;
                tournamentUsedSeries.Add(mutation.Value.Key);

                // строго гірших відкидаємо, рівні приймаємо (дрейф по плато);
                // в обох випадках individual повертається у вихідний стан
                if (score >= bestScore)
                {
                    bestScore = score;
                    selectedMutation = mutation;
                    bestTrackers = appliedTrackers;
                    bestOrigDomains = appliedOriginalDomains;
                    bestOrigEval = mutOrigEval;
                    bestDomain = mutation.Value.Value;
                }

                individual.UndoSeriesPlacementExact(appliedTrackers!, appliedOriginalDomains!, mutOrigEval);
                individual.currentEstimation = prevEstimation;
            }

            if (bestTrackers == null || bestOrigDomains == null || bestDomain == null)
                return null;

            if (!individual.TryApplySeriesDomainInPlace(bestTrackers, bestOrigDomains, bestDomain, out var committedScore))
            {
                individual.currentEstimation = individual._itcEvaluator != null ? individual.Estimate() : prevEstimation;
                return null;
            }
            if (committedScore < prevEstimation)
            {
                individual.UndoSeriesPlacementExact(bestTrackers, bestOrigDomains, bestOrigEval);
                individual.currentEstimation = individual._itcEvaluator != null ? individual.Estimate() : prevEstimation;
                return null;
            }

            if (mutateInPlace)
            {
                individual.currentEstimation = committedScore;
                return individual;
            }

            var candidate = CloneHelper.clone(individual);
            candidate.currentEstimation = committedScore;
            individual.UndoSeriesPlacementExact(bestTrackers, bestOrigDomains, bestOrigEval);
            individual.currentEstimation = individual._itcEvaluator != null ? individual.Estimate() : prevEstimation;
            return candidate;
        }
        
        private void PopulationSwapTeacherSubjects(Individual individual)
        {
            var clonedIndividual = individual.clone();
            clonedIndividual.currentEstimation = individual.currentEstimation;
            var swappedSubjects = clonedIndividual.SwapTeacherSubjects();
            if(swappedSubjects == null)
                return;
            logger.LogInformation($"ДОДАЄМО ЦЕ У ПОПУЛЯЦІЮ");
            newGeneration.Add(clonedIndividual);
            
            // якщо в цій популяції щось стало краще, дивимось, чи можемо ми перенести цю зміну у найкращу популяцію
            if (individual != population[0] && 
                individual.currentEstimation < population[0].currentEstimation && 
                clonedIndividual.currentEstimation > individual.currentEstimation &&
                clonedIndividual.currentEstimation < population[0].currentEstimation
                )
            {   
                logger.LogInformation($"ОСЬ ТУТ ТРЕБА ПРОБУВАТИ ПЕРЕНЕСТИ ЗМІНИ!");
                if(swappedSubjects != null)
                    population[0].ApplyTeacherSubjectsSwap((KeyValuePair<int, int>)swappedSubjects);
            }
        }
        
        // особливість цієї стратегії - вона створює альтернативні варіанти розкладу з такою ж оцінкою
        internal void PopulationSwapGroupSubjects(Individual individual, List<Individual> output)
        {
            var clonedIndividual = individual.clone();
            clonedIndividual.currentEstimation = individual.currentEstimation;
            var swappedSubjects = clonedIndividual.SwapGroupSubjects();
            if(swappedSubjects == null)
                return;

            if (!IsComplete(clonedIndividual))
            {
                logger.LogInformation(
                    $"СВАП ГРУП ВІДХИЛЕНО: hard-invalid candidate {individual.currentEstimation} -> {clonedIndividual.currentEstimation}");
                return;
            }

            logger.LogInformation(
                $"ДОДАЄМО СВАП ГРУП ДО ПОПУЛЯЦІЇ: {individual.currentEstimation} -> {clonedIndividual.currentEstimation}");
            output.Add(clonedIndividual);

            if (!_parallelRun && individual != population[0] &&
                individual.currentEstimation < population[0].currentEstimation &&
                clonedIndividual.currentEstimation > individual.currentEstimation &&
                clonedIndividual.currentEstimation < population[0].currentEstimation
               )
            {
                logger.LogInformation($"ОСЬ ТУТ ТРЕБА ПРОБУВАТИ ПЕРЕНЕСТИ ЗМІНИ!");
                if(swappedSubjects != null)
                    population[0].ApplyTeacherSubjectsSwap((KeyValuePair<int, int>)swappedSubjects);
            }
        }

        private bool _parallelRun;
        private bool _canMutateInPlace;

        private int hgtTransplants;
        private int hgtAccepted;

        /// <summary>
        /// ГЕН-БЛОЧНИЙ HGT: лідер (population[0] після сортування) донує
        /// цілий блок GroupSubject у laggard. Приймання = гібрид виживає
        /// лінію пулу (>= baseEstimate); ролі перевертаються наступним
        /// сортуванням, якщо гібрид виявився кращим.
        /// </summary>
        private void PopulationGeneHgt(Individual donor, Individual receiver, int minAcceptableScore)
        {
            var gsList = donor.Root.GroupSubjects;
            var gsId = gsList[_random.Next(gsList.Count)].Id;
            var before = receiver.currentEstimation;
            hgtTransplants++;

            if (receiver.TryTransplantBlockFrom(donor, gsId, minAcceptableScore))
            {
                hgtAccepted++;
                logger.LogInformation(
                    $"HGT-BLOCK: блок {gsId} пересаджено: {before} -> {receiver.currentEstimation} (прийнято {hgtAccepted}/{hgtTransplants})");
            }
            else
            {
                logger.LogInformation(
                    $"HGT-BLOCK: блок {gsId} відкинуто (не виживає лінію) (прийнято {hgtAccepted}/{hgtTransplants})");
            }
        }

        internal void PopulationHotspotRelocate(Individual individual, List<Individual> output)
        {
            // v2: глибший скан (8 гарячих клітинок, 25 доменів) — v1 вичерпував
            // простір за ~5мс і слот майже нічого не давав
            var relocated = individual.TryHotspotRelocate(30, 25);
            if (relocated == null || !IsComplete(relocated))
                return;
            if (relocated.currentEstimation <= individual.currentEstimation)
                return;

            logger.LogInformation(
                $"Hotspot-relocate додано до пошуку: {individual.currentEstimation} -> {relocated.currentEstimation}");
            output.Add(relocated);
        }

        internal void PopulationChainRelocate(Individual individual, List<Individual> output)
        {
            var relocated = Parameters.ChainDirected
                ? individual.TryChainRelocate(600, 8)
                : individual.TryChainRelocateRandom(600, 2);
            if (relocated == null || !IsComplete(relocated))
                return;
            if (relocated.currentEstimation <= individual.currentEstimation)
                return;

            logger.LogInformation(
                $"Chain-relocate додано до пошуку ({(Parameters.ChainDirected ? "directed" : "random")}): {individual.currentEstimation} -> {relocated.currentEstimation}");
            output.Add(relocated);
        }

        internal void PopulationDestroyRepair(Individual individual, List<Individual> output)
        {
            var repaired = individual.TryDestroyRepair(
                Parameters.DestroyRepairSeriesCount,
                Parameters.DestroyRepairMaxMilliseconds,
                Parameters.DestroyRepairAttempts);
            if (repaired == null || !IsComplete(repaired))
                return;

            var scoreShift = repaired.currentEstimation - individual.currentEstimation;
            var maxAcceptedLoss = Math.Max(0, Parameters.DestroyRepairMaxAcceptedLoss);
            if (scoreShift > 0 || (scoreShift < 0 && -scoreShift <= maxAcceptedLoss))
            {
                // Стан після руйнування-відновлення прийнято. Якщо він
                // гірший за початковий (перехід через хребет штрафу),
                // спускаємось з нього легкими мутаціями назад — і лишаємо
                // результат лише якщо він сягнув суворого покращення.
                // Інакше пошкоджений стан просто відкидається.
                var relocalIterations = Math.Max(0, Parameters.DestroyRepairRelocalIterations);
                var best = repaired;
                var relocalSteps = 0;
                for (var i = 0;
                     i < relocalIterations && best.currentEstimation <= individual.currentEstimation;
                     i++)
                {
                    var improved = best.TryQuickImprovement(best.currentEstimation, longSeries: i % 2 == 1);
                    if (improved == null)
                        break;
                    relocalSteps++;
                    best = improved;
                }

                if (relocalIterations > 0 && best.currentEstimation <= individual.currentEstimation)
                {
                    logger.LogInformation(
                        $"Destroy-repair відхилено: {individual.currentEstimation} -> {repaired.currentEstimation}, " +
                        $"спуск {relocalSteps} кроків, досягнуто {best.currentEstimation}");
                    return;
                }

                logger.LogInformation(
                    $"Destroy-repair додано до пошуку: {individual.currentEstimation} -> {best.currentEstimation}");
                output.Add(best);
            }
            else
            {
                logger.LogInformation(
                    $"Destroy-repair без покращення або втрата перевищена: {individual.currentEstimation} -> {repaired.currentEstimation}");
            }
        }

        private int populationLimitCount = 3;
        private void EvaluatePopulations()
        {
            population.Sort((a, b) => a.currentEstimation > b.currentEstimation ? -1 : 1);
            if (populationLimitCount <= 1)
            {
                population = population.Take(1).ToList();
                return;
            }

            // Острови: слот на ЛІНІЮ (тег успадковується потомками). Пул = найкраща
            // особа кожної лінії — потомки лідера не витісняють лінію дослідника,
            // дивергенція виживає, і ген-блочний HGT має між чим обирати.
            var byLineage = new List<Individual>();
            foreach (var p in population)
                if (byLineage.All(x => x.LineageTag != p.LineageTag))
                    byLineage.Add(p);
            population = byLineage.Take(Math.Max(1, populationLimitCount)).ToList();
        }
        
        
        [Obsolete("Метод перенесено до класу Individual")]
        // Заміна місцями двох ідентичних дисциплін одного і того самого викладача
        public int SwapTeacherSubjects()
        {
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

                // var seriesIdsEnumerable = firstRandomLessonTracker.ScheduleSlot.GroupSubject.ScheduleSlots.Select(e => e.LessonSeriesId).Distinct();

                var dicLen = new Dictionary<int, int>();
                
                if(teacherSubjectsTrackers.Count < 2)
                    continue;

                // var slots = teacherSubjectsTrackers.Select(e => e.ScheduleSlot.LessonSeriesLength).Where(e => e.);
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
                            // var aSlots = GetAssignedSlots();
                            var before = Estimate();
                            // замінити місцями.
                            SwapSeriesTrackers(firstSubjectFirstTracker, secondSubjectFirstTracker);
                            var after = Estimate();

                            // якщо ця зміна є негативною, повернути назад
                            if (after <= before)
                            {
                                SwapSeriesTrackers(firstSubjectFirstTracker, secondSubjectFirstTracker);
                            }
                            else
                            {
                                logger.LogInformation($"WE MADE BETTER!: {before} : {after} ");
                                return 0;
                }
            }
        }

                }
                
            }
            
            return 0;
        }

        [Obsolete("Метод перенесено до класу Individual")]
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
        
        [Obsolete("Метод перенесено до класу Individual")]
        public int SwapGroupSubjects()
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

                // var firstGroupSubjects = assignedSlotsByGroupDate[groups[0].Id].Values.ToList();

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

                var before = Estimate();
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
                    
                    List<DomainValue> cacheDomainsFirst = new List<DomainValue>();
                    List<DomainValue> cacheDomainsSecond = new List<DomainValue>();
                    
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
                    
                    freeTRackersFirst.ForEach(x => SetSlotUnAssigned(x));
                    SetSlotAssignedGenetic(firstRandomLessonTracker, DomainSecond);
                    
                    freeTRackersSecond.ForEach(x => SetSlotUnAssigned(x));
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
                        if (res == before)
                        {
                        }
                        if (res >= before)
                        {
                            freeTRackersFirst.ForEach(e => Slots[e.ScheduleSlot] = e);
                            freeTRackersSecond.ForEach(e => Slots[e.ScheduleSlot] = e);

                            return res;
                        }
                    }
                        // повертаємо назад
                        SetSlotAssignedGenetic(firstRandomLessonTracker, DomainFirst);
                        SetSlotAssignedGenetic(subjectTracker, DomainSecond);
                        
                        for (int i = 0; i < freeTRackersFirst.Count; i++)
                        {
                            SetSlotAssignedGenetic(freeTRackersFirst[i], cacheDomainsFirst[i]);
                        }
                        for (int i = 0; i < freeTRackersSecond.Count; i++)
                        {
                            SetSlotAssignedGenetic(freeTRackersSecond[i], cacheDomainsSecond[i]);
                        }
                    
                        // var after = Estimate();
                        // // logger.LogInformation($"BEFORE: {before} AFTER {after}");

                }
            }
            
            return 0;
        }

        public int Estimate()
        {
            int scheduleEstimation = 0;
            foreach (var s in UserFunctions.ScheduleEstimations)
            {
                var extScore = s.Estimate(Root);
                scheduleEstimation += extScore;
            }
            // logger.LogInformation($"Estimate: {scheduleEstimation}");
            return scheduleEstimation;
            
        }
        
        // різниця полягає в тому що нам не потрібно зберігати крок.
        private void SetSlotAssignedGenetic(SlotTracker slot, DomainValue val)
        {
            Slots[slot.ScheduleSlot] = slot; // let's try this?
            slot.SetDomain(val);
            slot.IsAssigned = true;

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

                if (assignedClassrooms[val.Date][val.PairNumber].ContainsKey(slot.ScheduleSlot.Classroom))
                    throw new Exception($"Аудиторія {slot.ScheduleSlot.Classroom.Name} вже зайнята на {val.Date.ToShortDateString()} {val.PairNumber} парі");

                assignedClassrooms[val.Date][slot.ScheduleSlot.PairNumber][slot.ScheduleSlot.Classroom] = slot.ScheduleSlot;
            }
        }

        #endregion
        
        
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
                slot.AvailableDomains = new SortedSet<DomainValue>(slot.AvailableDomains
                    .Where(candidate => Validators.ValidateAssignmentArc(slot, candidate, changedSlots)))
                    ;

                // Визначаємо, які доменні значення було вилучено.
                var removed = originalDomains.Except(slot.AvailableDomains).ToList();
                if (removed.Any())
                {
                    if (!slot.RejectedDomains.ContainsKey(currentStep))
                        slot.RejectedDomains[currentStep] = new List<DomainValue>();
                    slot.RejectedDomains[currentStep].AddRange(removed);
                    slotsByStep[currentStep].Add(slot);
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
        private void SetSlotUnAssigned(SlotTracker slot, bool clearClassroom = true)
        {
            if (slot.IsAssigned)
            {
                assignedSlotsByTeacherDate[slot.ScheduleSlot.GroupSubject.Teacher.Id][slot.ScheduleSlot.Date].Remove(slot);
                foreach (var group in slot.ScheduleSlot.GroupSubject.Groups)
                    assignedSlotsByGroupDate[group.Id][slot.ScheduleSlot.Date].Remove(slot);

                if (slot.ScheduleSlot.Classroom != null)
                    assignedClassrooms[slot.ScheduleSlot.Date][slot.ScheduleSlot.PairNumber].Remove(slot.ScheduleSlot.Classroom);

                if (clearClassroom)
                {
                    // Очищаємо аудиторію
                    slot.ScheduleSlot.Classroom = null;
                }
            }
            slot.IsAssigned = false;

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
            slotTracker.ScheduleSlot.Date = domain.Date;
            slotTracker.ScheduleSlot.PairNumber = domain.PairNumber;

            var slotAdapter = GetAdapter(slotTracker.ScheduleSlot);

            var standartValidation = Validators.StandartValidation(slotAdapter, assignedSLots);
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
        
        #endregion

        #region Dataset collection (learned decision / world models)

        private void MaybeCaptureSnapshot(
            int iteration, List<Individual> pool, int bestScore, int baseScore, int stagnation)
        {
            if (_snapshotWriter == null || _collectingCounterfactual || pool.Count == 0)
                return;
            if (stagnation < Parameters.SnapshotMinStagnation)
                return;
            if (iteration % Math.Max(1, Parameters.SnapshotEveryNIterations) != 0)
                return;
            if (Parameters.CounterfactualEnabled &&
                Parameters.CounterfactualMaxMilliseconds > 0 &&
                _counterfactualElapsedMs >= Parameters.CounterfactualMaxMilliseconds)
                return;

            foreach (var (individual, populationIndex) in SelectSnapshotSources(pool))
            {
                if (Parameters.SnapshotMaxStates > 0 && _snapshotCount >= Parameters.SnapshotMaxStates)
                    break;
                if (Parameters.CounterfactualEnabled &&
                    Parameters.CounterfactualMaxMilliseconds > 0 &&
                    _counterfactualElapsedMs >= Parameters.CounterfactualMaxMilliseconds)
                    break;

                try
                {
                    var snapshot = BuildStateSnapshot(
                        individual, iteration, bestScore, baseScore, stagnation, populationIndex);
                    _snapshotWriter.WriteSnapshot(snapshot);
                    _snapshotCount++;

                    if (Parameters.CounterfactualEnabled)
                        CollectCounterfactuals(individual, snapshot, iteration);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex,
                        "Snapshot capture failed at iteration {Iteration}, pool {PoolIndex}",
                        iteration, populationIndex);
                }
            }
        }

        // ── Strategic (meta-controller) collection ──────────────────────────
        //
        // For each stagnation state we fork the whole solver state and run one
        // strategic action per fork for a fixed wall-clock budget. This is the
        // dataset the Jev policy and the JEPA value model actually need: the
        // decision is "where to spend the next 1-3 seconds", not "which cheap
        // operator to run once".

        private void MaybeCaptureStrategicActions(
            int iteration, List<Individual> pool, int bestScore, int baseScore, int stagnation)
        {
            if (_snapshotWriter == null || _collectingCounterfactual || _collectingStrategicAction ||
                pool.Count == 0)
                return;
            if (stagnation < Parameters.StrategicActionMinStagnation)
                return;
            if (Parameters.StrategicActionMinIntervalMs > 0 &&
                _runStopwatch.ElapsedMilliseconds - _lastStrategicActionMs <
                Parameters.StrategicActionMinIntervalMs)
                return;
            if (iteration % Math.Max(1, Parameters.StrategicActionEveryNIterations) != 0)
                return;
            if (_strategicActions.Count == 0)
                return;
            if (Parameters.StrategicActionMaxStates > 0 &&
                _strategicCount >= Parameters.StrategicActionMaxStates)
                return;
            if (Parameters.StrategicActionMaxMilliseconds > 0 &&
                _strategicElapsedMs >= Parameters.StrategicActionMaxMilliseconds)
                return;

            _lastStrategicActionMs = _runStopwatch.ElapsedMilliseconds;
            foreach (var (individual, populationIndex) in SelectStrategicActionSources(pool))
            {
                if (Parameters.StrategicActionMaxStates > 0 &&
                    _strategicCount >= Parameters.StrategicActionMaxStates)
                    break;
                if (Parameters.StrategicActionMaxMilliseconds > 0 &&
                    _strategicElapsedMs >= Parameters.StrategicActionMaxMilliseconds)
                    break;

                try
                {
                    var snapshot = BuildStateSnapshot(
                        individual, iteration, bestScore, baseScore, stagnation, populationIndex);
                    _snapshotWriter.WriteSnapshot(snapshot);
                    _strategicCount++;
                    CollectStrategicActions(individual, snapshot, iteration, pool, baseScore);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex,
                        "Strategic action capture failed at iteration {Iteration}, pool {PoolIndex}",
                        iteration, populationIndex);
                }
            }
        }

        private List<(Individual Individual, int Index)> SelectStrategicActionSources(List<Individual> pool)
        {
            var candidates = CompletePool(pool);
            if (candidates.Count == 0)
                return new List<(Individual, int)>();

            var source = (Parameters.StrategicActionSource ?? "best").Trim().ToLowerInvariant();
            return source switch
            {
                "all" => candidates,
                "worst" => new List<(Individual, int)> { candidates[^1] },
                "random" => new List<(Individual, int)> { RandomSnapshotSource(candidates) },
                _ => new List<(Individual, int)> { candidates[0] }
            };
        }

        // ── Runtime controller (L2 safe online deviations) ──────────────────
        //
        // At a stagnation checkpoint, try a small action portfolio on clones.
        // The live search is untouched until one action has an exact-verified
        // complete state above the source. This is deliberately an oracle-like
        // controller for the first L2 experiment: it measures whether the
        // action set has enough headroom to justify learning a policy. If the
        // exact-verified best action cannot beat the base search at equal
        // wall-clock, a learned ranker cannot either.

        private Individual? MaybeRunRuntimeController(
            int iteration, List<Individual> pool, int bestScore, int baseScore,
            int stagnation, bool ilsActive)
        {
            if (!Parameters.RuntimeControllerEnabled || ilsActive || pool.Count == 0)
                return null;
            if (stagnation < Parameters.RuntimeControllerMinStagnation)
                return null;
            if (iteration % Math.Max(1, Parameters.RuntimeControllerEveryNIterations) != 0)
                return null;
            if (Parameters.RuntimeControllerMaxCheckpoints > 0 &&
                _runtimeControllerCount >= Parameters.RuntimeControllerMaxCheckpoints)
                return null;
            if (Parameters.RuntimeControllerMinIntervalMs > 0 &&
                _runStopwatch.ElapsedMilliseconds - _lastRuntimeControllerMs <
                Parameters.RuntimeControllerMinIntervalMs)
                return null;
            if (Parameters.RuntimeControllerMaxMilliseconds > 0 &&
                _runtimeControllerElapsedMs >= Parameters.RuntimeControllerMaxMilliseconds)
                return null;
            if (_runtimeActions.Count == 0)
                return null;

            var complete = CompletePool(pool);
            if (complete.Count == 0)
                return null;
            var source = complete[0].Individual;
            var sourceScore = source.currentEstimation;
            _operations ??= new SeriesOperations(this);
            var recentRewardSum = RecentRewardSum(Parameters.RuntimeControllerRecentRewardWindow);
            if (Parameters.RuntimeControllerMaxRecentReward >= 0 &&
                recentRewardSum > Parameters.RuntimeControllerMaxRecentReward)
                return null;
            _lastRuntimeControllerMs = _runStopwatch.ElapsedMilliseconds;

            var trials = new List<(RuntimeActionOutcome Outcome, Individual Best)>();
            var outcomes = new List<RuntimeActionOutcome>();
            var checkpointWatch = System.Diagnostics.Stopwatch.StartNew();

            var savedPopulation = population;
            var savedGeneration = newGeneration;
            var savedParallel = _parallelRun;
            _collectingStrategicAction = true;

            try
            {
                population = new List<Individual> { source };
                _parallelRun = false;

                for (var actionIndex = 0; actionIndex < _runtimeActions.Count; actionIndex++)
                {
                    if (cancelToken.IsCancellationRequested)
                        break;
                    if (Parameters.RuntimeControllerMaxMilliseconds > 0 &&
                        _runtimeControllerElapsedMs >= Parameters.RuntimeControllerMaxMilliseconds)
                        break;

                    var action = _runtimeActions[actionIndex];
                    if (action.Type == "perturb")
                    {
                        if (Parameters.RuntimeControllerPerturbLoss > 0)
                            action.MaxLoss = Parameters.RuntimeControllerPerturbLoss;
                        if (Parameters.RuntimeControllerPerturbMoves > 0)
                            action.Moves = Parameters.RuntimeControllerPerturbMoves;
                    }
                    var seed = RuntimeControllerSeed(iteration, actionIndex);
                    var run = ExecuteStrategicAction(source, action, seed, iteration);
                    var recovery = RecoverAction(
                        source, run.After, action, seed, iteration,
                        Parameters.RuntimeControllerRecoveryMs);

                    var immediate = run.After != null && IsComplete(run.After)
                        ? run.After
                        : source;
                    var recovered = recovery.After != null && IsComplete(recovery.After)
                        ? recovery.After
                        : immediate;
                    var best = recovered.currentEstimation >= immediate.currentEstimation
                        ? recovered
                        : immediate;
                    var totalTime = Math.Max(0, run.TimeMs + recovery.TimeMs);

                    _runtimeControllerElapsedMs += totalTime;
                    var outcome = new RuntimeActionOutcome
                    {
                        Action = action,
                        Seed = seed,
                        ScoreBefore = sourceScore,
                        ScoreAfter = immediate.currentEstimation,
                        RecoveryAfter = recovered.currentEstimation,
                        BestScore = best.currentEstimation,
                        Gain = best.currentEstimation - sourceScore,
                        TimeMs = run.TimeMs,
                        RecoveryTimeMs = recovery.TimeMs,
                        Iterations = run.Iterations,
                        Complete = IsComplete(best)
                    };
                    outcomes.Add(outcome);
                    trials.Add((outcome, best));
                }
            }
            finally
            {
                population = savedPopulation;
                newGeneration = savedGeneration;
                _parallelRun = savedParallel;
                _collectingStrategicAction = false;
            }

            checkpointWatch.Stop();
            _runtimeControllerCount++;

            if (outcomes.Count == 0)
                return null;

            var bestTrial = trials
                .OrderByDescending(x => x.Outcome.BestScore)
                .ThenBy(x => x.Outcome.TimeMs + x.Outcome.RecoveryTimeMs)
                .First();
            var bestOutcome = bestTrial.Outcome;
            var required = sourceScore + Math.Max(1, Parameters.RuntimeControllerMinGain);
            Individual? adopted = bestOutcome.Complete && bestOutcome.BestScore >= required
                ? bestTrial.Best
                : null;

            var writer = _snapshotWriter;
            if (writer != null)
            {
                writer.AppendRuntimeControllerDecision(new RuntimeControllerRecord
                {
                    RunId = writer.RunId,
                    InstanceId = Root.Id.ToString(),
                    Iteration = iteration,
                    Stagnation = stagnation,
                    ScoreBefore = sourceScore,
                    BestBefore = bestScore,
                    ElapsedMs = (int)_runStopwatch.ElapsedMilliseconds,
                    RemainingMs = Parameters.TimeoutInSeconds > 0
                        ? Math.Max(0, Parameters.TimeoutInSeconds * 1000L - _runStopwatch.ElapsedMilliseconds)
                        : 0,
                    RecentRewardSum = recentRewardSum,
                    RecentRewardWindow = Parameters.RuntimeControllerRecentRewardWindow,
                    Outcomes = outcomes,
                    AdoptedAction = adopted != null ? bestOutcome.Action.Type : "",
                    AdoptedScore = adopted?.currentEstimation ?? sourceScore,
                    Gain = adopted != null ? adopted.currentEstimation - sourceScore : 0,
                    TimeMs = checkpointWatch.ElapsedMilliseconds
                });
            }

            logger.LogInformation(
                $"RUNTIME-CONTROLLER: iteration={iteration} source={sourceScore} " +
                $"recentReward={recentRewardSum}/{Parameters.RuntimeControllerRecentRewardWindow} " +
                $"actions={outcomes.Count} winner={bestOutcome.Action.Type} " +
                $"score={bestOutcome.BestScore} gain={bestOutcome.Gain} " +
                $"adopted={adopted != null} time={checkpointWatch.ElapsedMilliseconds}ms");

            return adopted;
        }

        private int RuntimeControllerSeed(int iteration, int actionIndex)
        {
            var seed = Parameters.RandomSeed != 0 ? Parameters.RandomSeed : 12345;
            return unchecked(seed + iteration * 1009 + actionIndex * 101 + 7919);
        }

        private int RecentRewardSum(int count)
        {
            lock (_recentOpsLock)
            {
                return _recentOperations
                    .Reverse()
                    .Take(Math.Max(1, count))
                    .Sum(x => x.Reward);
            }
        }

        private List<(Individual Individual, int Index)> CompletePool(List<Individual> pool)
        {
            // Operations mutate parents in place (swap-style operators hold the
            // worse state), so pool[0] can be a partial candidate. Forking an
            // incomplete state makes every repair/perturb fail and produces
            // all-zero labels. Only complete states are valid decision points.
            var result = new List<(Individual, int)>(pool.Count);
            for (var index = 0; index < pool.Count; index++)
            {
                if (IsComplete(pool[index]))
                    result.Add((pool[index], index));
            }
            return result;
        }

        // ── Candidate-level collection ──────────────────────────────────────

        private void MaybeCaptureCandidates(
            int iteration, List<Individual> pool, int bestScore, int baseScore, int stagnation)
        {
            if (_snapshotWriter == null || _collectingCounterfactual ||
                _collectingStrategicAction || _collectingCandidate || pool.Count == 0)
                return;
            if (stagnation < Parameters.CandidateMinStagnation)
                return;
            if (iteration % Math.Max(1, Parameters.CandidateEveryNIterations) != 0)
                return;
            if (Parameters.CandidateMaxStates > 0 &&
                _candidateCount >= Parameters.CandidateMaxStates)
                return;
            if (Parameters.CandidateMaxMilliseconds > 0 &&
                _candidateElapsedMs >= Parameters.CandidateMaxMilliseconds)
                return;
            if (Parameters.CandidateMinIntervalMs > 0 &&
                _runStopwatch.ElapsedMilliseconds - _lastCandidateMs <
                Parameters.CandidateMinIntervalMs)
                return;

            _lastCandidateMs = _runStopwatch.ElapsedMilliseconds;
            foreach (var (individual, populationIndex) in SelectCandidateSources(pool))
            {
                if (Parameters.CandidateMaxStates > 0 &&
                    _candidateCount >= Parameters.CandidateMaxStates)
                    break;
                if (Parameters.CandidateMaxMilliseconds > 0 &&
                    _candidateElapsedMs >= Parameters.CandidateMaxMilliseconds)
                    break;

                try
                {
                    var snapshot = BuildStateSnapshot(
                        individual, iteration, bestScore, baseScore, stagnation, populationIndex);
                    _snapshotWriter.WriteSnapshot(snapshot);
                    _candidateCount++;
                    CollectCandidates(individual, snapshot, iteration, pool, baseScore);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex,
                        "Candidate capture failed at iteration {Iteration}, pool {PoolIndex}",
                        iteration, populationIndex);
                }
            }
        }

        private List<(Individual Individual, int Index)> SelectCandidateSources(List<Individual> pool)
        {
            var candidates = CompletePool(pool);
            if (candidates.Count == 0)
                return new List<(Individual, int)>();

            var source = (Parameters.CandidateSource ?? "best").Trim().ToLowerInvariant();
            return source switch
            {
                "all" => candidates,
                "worst" => new List<(Individual, int)> { candidates[^1] },
                "random" => new List<(Individual, int)> { RandomSnapshotSource(candidates) },
                _ => new List<(Individual, int)> { candidates[0] }
            };
        }

        private void CollectCandidates(
            Individual source, StateSnapshot snapshot, int iteration,
            List<Individual> pool, int baseScore)
        {
            var sourceScore = source.currentEstimation;
            var heat = BuildHeatMap(source);
            var seriesStates = BuildSeriesStates(source, heat)
                .GroupBy(x => x.SeriesKey)
                .ToDictionary(g => g.Key, g => g.First());
            var specs = GenerateCandidates(source, snapshot, seriesStates);
            if (specs.Count == 0)
                return;

            var outcomes = new List<CandidateOutcome>();
            var savedPopulation = population;
            var savedGeneration = newGeneration;
            var savedParallel = _parallelRun;
            _collectingCandidate = true;

            try
            {
                population = new List<Individual> { source };
                _parallelRun = false;

                for (var index = 0; index < specs.Count; index++)
                {
                    if (cancelToken.IsCancellationRequested)
                        break;
                    if (Parameters.CandidateMaxMilliseconds > 0 &&
                        _candidateElapsedMs >= Parameters.CandidateMaxMilliseconds)
                        break;

                    var spec = specs[index];
                    var seed = CandidateForkSeed(snapshot.SnapshotId, index);
                    var clone = source.clone();
                    clone.currentEstimation = source.currentEstimation;
                    clone.ReseedRandom(seed);

                    var stopwatch = System.Diagnostics.Stopwatch.StartNew();
                    var budget = Math.Max(1, Parameters.CandidateBudgetMs);
                    Individual? after = null;
                    try
                    {
                        after = spec.Strategy switch
                        {
                            "exact_sub" => clone.TryExactSubNeighbourhood(
                                spec.SeriesIds, budget, Parameters.CandidateExactMaxNodes),
                            "ejection_chain" => clone.TryEvictChainMove(
                                Parameters.EvictChainMaxClasses,
                                spec.SeriesIds.FirstOrDefault()),
                            _ => clone.TryTargetedDestroyRepair(
                                spec.SeriesIds, budget, randomized: true)
                        };
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex,
                            "Candidate {Candidate} repair failed", spec.CandidateId);
                    }
                    stopwatch.Stop();

                    if (after == null || !IsComplete(after))
                        after = source;

                    var recoverySpec = new StrategicActionSpec
                    {
                        Type = "targeted_lns",
                        BudgetMs = Math.Max(1, Parameters.CandidateBudgetMs)
                    };
                    var recovery = RecoverAction(
                        source, after, recoverySpec, seed, iteration,
                        Parameters.CandidateRecoveryMs);
                    var outcome = BuildCandidateOutcome(
                        source, after, recovery, spec, snapshot.BestScore,
                        stopwatch.ElapsedMilliseconds);
                    outcomes.Add(outcome);
                    _candidateElapsedMs += outcome.TotalTimeMs;
                }
            }
            finally
            {
                population = savedPopulation;
                newGeneration = savedGeneration;
                _parallelRun = savedParallel;
                _collectingCandidate = false;
            }

            if (outcomes.Count == 0)
                return;

            var best = outcomes
                .OrderByDescending(x => x.RecoveryBestGain)
                .ThenBy(x => x.TotalTimeMs)
                .First();

            // Paired baseline at the same budget: normal local search. This is
            // the gate label — should we run the repair candidate instead of
            // simply continuing?
            var continueSpec = new StrategicActionSpec
            {
                Type = "continue",
                BudgetMs = Math.Max(1, Parameters.CandidateBudgetMs)
            };
            var continueSeed = CandidateForkSeed(snapshot.SnapshotId, 9999);
            var continueClone = source.clone();
            continueClone.currentEstimation = source.currentEstimation;
            continueClone.ReseedRandom(continueSeed);
            var continueWatch = System.Diagnostics.Stopwatch.StartNew();
            var continueIterations = 0;
            var continueAfter = RunContinueAction(
                continueClone, continueSpec, iteration, continueWatch, ref continueIterations);
            continueWatch.Stop();
            var continueRecovery = RecoverAction(
                source, continueAfter, continueSpec, continueSeed, iteration,
                Parameters.CandidateRecoveryMs);
            var continueGain = (continueAfter?.currentEstimation ?? sourceScore) - sourceScore;
            var continueRecoveryGain =
                (continueRecovery.After?.currentEstimation ?? sourceScore) - sourceScore;
            var continueBestScore = Math.Max(
                snapshot.BestScore,
                Math.Max(
                    continueAfter?.currentEstimation ?? sourceScore,
                    continueRecovery.After?.currentEstimation ?? sourceScore));
            var continueBestGain = continueBestScore - snapshot.BestScore;
            _candidateElapsedMs +=
                continueWatch.ElapsedMilliseconds + Math.Max(0, continueRecovery.TimeMs);

            var stateCard = BuildStrategicStateCard(snapshot, pool, baseScore);
            _snapshotWriter!.AppendCandidateDecision(new CandidateDecisionRecord
            {
                SchemaVersion = "0.2",
                SnapshotId = snapshot.SnapshotId,
                RunId = snapshot.RunId,
                InstanceId = snapshot.InstanceId,
                PopulationIndex = snapshot.PopulationIndex,
                Iteration = iteration,
                State = stateCard,
                Candidates = outcomes,
                BestCandidateId = best.Candidate.CandidateId,
                BestRecoveryBestGain = best.RecoveryBestGain,
                ContinueGain = continueGain,
                ContinueRecoveryGain = continueRecoveryGain,
                ContinueRecoveryBestGain = continueBestGain,
                ContinueTimeMs =
                    continueWatch.ElapsedMilliseconds + Math.Max(0, continueRecovery.TimeMs),
                LabelSource = "candidate_long_horizon"
            });

            logger.LogInformation(
                $"CANDIDATES: state {snapshot.SnapshotId} score={source.currentEstimation} " +
                $"n={outcomes.Count} best={best.Candidate.CandidateId} " +
                $"rec={best.RecoveryBestGain} source={best.Candidate.Source}");
        }

        private List<CandidateSpec> GenerateCandidates(
            Individual source, StateSnapshot snapshot,
            Dictionary<string, SeriesState> seriesStates)
        {
            var targetCount = Math.Max(2, Parameters.CandidateSeriesCount);
            var specs = new List<CandidateSpec>();
            var seen = new HashSet<string>();
            var allowed = (Parameters.CandidateStrategySet ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            bool Enabled(string strategy) =>
                allowed.Count == 0 || allowed.Contains(strategy);

            void AddCandidate(
                string candidateSource, IEnumerable<int> seriesIds, string strategy,
                int targetOverride = 0)
            {
                if (!Enabled(strategy))
                    return;
                var ids = AddRelatedSeries(
                    source, seriesIds, targetOverride > 0 ? targetOverride : targetCount, seriesStates);
                if (ids.Count == 0)
                    return;
                // The ejection-chain action targets one series at a time; pick
                // the series in the seed with the strongest 2-hop augmenting-path topology.
                if (string.Equals(strategy, "ejection_chain", StringComparison.OrdinalIgnoreCase) &&
                    ids.Count > 1)
                {
                    ids = ids
                        .OrderByDescending(id =>
                        {
                            var tr = source.FirstTrackers.FirstOrDefault(
                                x => x.SeriesId == id && x.IsFirstTrackerInSeries);
                            if (tr == null) return -1;
                            var k = SnapshotWriter.SeriesKey(tr.ScheduleSlot);
                            return seriesStates.TryGetValue(k, out var st)
                                ? st.EjectableDomainCount * 100 + st.SingleBlockerDomainCount * 10 + st.FreeDomainCount
                                : 0;
                        })
                        .Take(1)
                        .ToList();
                }
                // The same series set can be meaningful for different strategies
                // (e.g. targeted LNS vs exact DFS), so the strategy is part of the key.
                var key = strategy + ":" + string.Join(",", ids.OrderBy(x => x));
                if (!seen.Add(key))
                    return;
                var spec = new CandidateSpec
                {
                    Source = candidateSource,
                    Strategy = strategy,
                    SeriesIds = ids
                };
                spec.SeriesKeys = ids
                    .Select(id => source.FirstTrackers.FirstOrDefault(
                        x => x.SeriesId == id && x.IsFirstTrackerInSeries))
                    .Where(x => x != null)
                    .Select(x => SnapshotWriter.SeriesKey(x!.ScheduleSlot))
                    .Distinct()
                    .ToList();
                spec.Features = BuildCandidateFeatures(
                    source, snapshot, spec.SeriesKeys, seriesStates);
                specs.Add(spec);
            }

            var ruleHotspots = source.GetRuleHotspotDetails(16).ToList();

            // 1. Current baseline: top rule hotspot, targeted repair.
            foreach (var hotspot in ruleHotspots.Take(2))
            {
                if (specs.Count >= Parameters.CandidateMaxPerState)
                    break;
                AddCandidate(
                    "rule_hotspot",
                    SeriesIdsFromSlots(source, hotspot.Slots),
                    "targeted_lns");
            }

            // 2. Exact sub-neighbourhood on the same top rule hotspots. This is
            // the stronger, less redundant action: bounded exact DFS instead of
            // random destroy/repair.
            foreach (var hotspot in ruleHotspots.Take(2))
            {
                if (specs.Count >= Parameters.CandidateMaxPerState)
                    break;
                AddCandidate(
                    "rule_hotspot_exact",
                    SeriesIdsFromSlots(source, hotspot.Slots),
                    "exact_sub",
                    Math.Max(6, targetCount + 2));
            }

            // 2b. Targeted ejection chain on the top rule hotspots. This is the
            // single new L3 primitive for step 1; it is evaluated, not assumed.
            foreach (var hotspot in ruleHotspots.Take(2))
            {
                if (specs.Count >= Parameters.CandidateMaxPerState)
                    break;
                AddCandidate(
                    "rule_hotspot_eject",
                    SeriesIdsFromSlots(source, hotspot.Slots),
                    "ejection_chain",
                    1);
            }

            // 3. Rule-family clusters: all series contributing to the same rule.
            // These are larger, semantically coherent neighbourhoods.
            var families = ruleHotspots
                .GroupBy(h => h.RuleId != 0 ? $"rule:{h.RuleId}" : $"name:{h.RuleName}")
                .OrderByDescending(g => g.Sum(h => h.Weight))
                .Take(2);
            foreach (var family in families)
            {
                if (specs.Count >= Parameters.CandidateMaxPerState)
                    break;
                AddCandidate(
                    "rule_family:" + family.Key,
                    family.SelectMany(h => SeriesIdsFromSlots(source, h.Slots)),
                    "rule_family",
                    Math.Max(targetCount + 4, 10));
            }

            // 4. Multi-hotspot union: force the repair to consider two distinct
            // rule regions at once.
            if (ruleHotspots.Count >= 2)
            {
                AddCandidate(
                    "multi_hotspot",
                    ruleHotspots.Take(2).SelectMany(
                        h => SeriesIdsFromSlots(source, h.Slots)),
                    "multi_hotspot",
                    Math.Max(targetCount + 4, 10));
            }

            // 5. Exact DFS over a rule-family cluster, capped to a tractable size.
            if (families.Any())
            {
                var family = families.First();
                AddCandidate(
                    "rule_family_exact:" + family.Key,
                    family.SelectMany(h => SeriesIdsFromSlots(source, h.Slots)),
                    "exact_sub",
                    Math.Max(6, targetCount + 2));
            }

            if (specs.Count == 0)
            {
                foreach (var hotspot in source.GetHotspotDetails(8))
                {
                    if (specs.Count >= Parameters.CandidateMaxPerState)
                        break;
                    AddCandidate(
                        "structural_hotspot",
                        SeriesIdsFromSlots(source, hotspot.Slots),
                        "targeted_lns");
                }
            }

            // ITC / room-heavy instances may have no rule or structural
            // hotspots. Fall back to random assigned series so the ejection
            // chain, exact repair and targeted repair still have candidates to
            // measure. This is coverage for existing actions, not a new
            // primitive.
            if (ruleHotspots.Count == 0 && Enabled("ejection_chain"))
            {
                var ejectablePool = source.FirstTrackers
                    .Where(x => x.IsAssigned && x.SeriesId.HasValue && x.AvailableDomains.Count > 1)
                    .Where(x =>
                    {
                        var k = SnapshotWriter.SeriesKey(x.ScheduleSlot);
                        return seriesStates.TryGetValue(k, out var st) &&
                               (st.EjectableDomainCount > 0 || st.SingleBlockerDomainCount > 0);
                    })
                    .ToList();
                if (ejectablePool.Count == 0)
                {
                    ejectablePool = source.FirstTrackers
                        .Where(x => x.IsAssigned && x.SeriesId.HasValue && x.AvailableDomains.Count > 1)
                        .ToList();
                }
                for (var i = 0; i < 2; i++)
                {
                    if (specs.Count >= Parameters.CandidateMaxPerState || ejectablePool.Count == 0)
                        break;
                    var pick = ejectablePool[_candidateRandom.Next(ejectablePool.Count)];
                    AddCandidate(
                        "random_eject",
                        new[] { pick.SeriesId!.Value },
                        "ejection_chain",
                        1);
                }
            }

            if (ruleHotspots.Count == 0 && Enabled("exact_sub"))
            {
                for (var i = 0; i < 2; i++)
                {
                    if (specs.Count >= Parameters.CandidateMaxPerState)
                        break;
                    var assigned = source.FirstTrackers
                        .Where(x => x.IsAssigned && x.SeriesId.HasValue)
                        .ToList();
                    if (assigned.Count == 0)
                        break;
                    var pick = assigned[_candidateRandom.Next(assigned.Count)];
                    AddCandidate(
                        "random_exact",
                        new[] { pick.SeriesId!.Value },
                        "exact_sub",
                        Math.Max(4, targetCount));
                }
            }

            for (var i = 0; i < Parameters.CandidateRandomCount; i++)
            {
                if (specs.Count >= Parameters.CandidateMaxPerState)
                    break;
                var assigned = source.FirstTrackers
                    .Where(x => x.IsAssigned && x.SeriesId.HasValue)
                    .ToList();
                if (assigned.Count == 0)
                    break;
                var pick = assigned[_candidateRandom.Next(assigned.Count)];
                AddCandidate(
                    "random_related",
                    new[] { pick.SeriesId!.Value },
                    "targeted_lns");
            }

            for (var i = 0; i < specs.Count; i++)
                specs[i].CandidateId = $"{snapshot.SnapshotId}-C{i:D2}";

            return specs.Take(Parameters.CandidateMaxPerState).ToList();
        }

        private static List<int> SeriesIdsFromSlots(
            Individual individual, IEnumerable<ScheduleSlotDTO> slots)
        {
            var ids = new List<int>();
            foreach (var slot in slots)
            {
                if (individual.Slots.TryGetValue(slot, out var tracker) &&
                    tracker.SeriesId.HasValue &&
                    tracker.IsAssigned)
                {
                    ids.Add(tracker.SeriesId.Value);
                }
            }
            return ids.Distinct().ToList();
        }

        private List<int> AddRelatedSeries(
            Individual source, IEnumerable<int> seedIds, int targetCount,
            Dictionary<string, SeriesState>? seriesStates = null)
        {
            var selected = seedIds
                .Distinct()
                .Select(id => source.FirstTrackers.FirstOrDefault(
                    x => x.SeriesId == id && x.IsFirstTrackerInSeries))
                .Where(x => x != null)
                .Cast<SlotTracker>()
                .ToList();
            if (selected.Count == 0)
            {
                selected = seedIds
                    .Distinct()
                    .Select(id => source.FirstTrackers.FirstOrDefault(
                        x => x.SeriesId == id))
                    .Where(x => x != null)
                    .Cast<SlotTracker>()
                    .ToList();
            }

            var selectedIds = selected.Select(x => x.SeriesId!.Value).ToHashSet();
            var blockerIds = new List<int>();
            if (seriesStates != null)
            {
                var blockerKeys = selected
                    .Select(x => SnapshotWriter.SeriesKey(x.ScheduleSlot))
                    .Where(k => seriesStates.ContainsKey(k))
                    .SelectMany(k => seriesStates[k].SingleBlockerSeriesKeys)
                    .Distinct(StringComparer.Ordinal)
                    .ToHashSet(StringComparer.Ordinal);
                if (blockerKeys.Count > 0)
                {
                    blockerIds = source.FirstTrackers
                        .Where(x => x.IsAssigned && x.SeriesId.HasValue &&
                                    !selectedIds.Contains(x.SeriesId.Value) &&
                                    blockerKeys.Contains(SnapshotWriter.SeriesKey(x.ScheduleSlot)))
                        .Select(x => x.SeriesId!.Value)
                        .Distinct()
                        .ToList();
                }
            }

            var teacherIds = selected
                .Select(x => x.ScheduleSlot.GroupSubject.Teacher?.Id ?? 0)
                .ToHashSet();
            var groupIds = selected
                .SelectMany(x => x.ScheduleSlot.GroupSubject.Groups)
                .Select(x => x.Id)
                .ToHashSet();

            var related = source.FirstTrackers
                .Where(x => x.IsAssigned && x.SeriesId.HasValue &&
                            !selectedIds.Contains(x.SeriesId.Value))
                .Where(x =>
                    teacherIds.Contains(x.ScheduleSlot.GroupSubject.Teacher?.Id ?? 0) ||
                    x.ScheduleSlot.GroupSubject.Groups.Any(g => groupIds.Contains(g.Id)))
                .OrderBy(_ => _candidateRandom.Next())
                .ToList();

            var result = selected
                .Select(x => x.SeriesId!.Value)
                .Concat(blockerIds)
                .Concat(related.Select(x => x.SeriesId!.Value))
                .Distinct()
                .Take(Math.Max(Math.Max(1, targetCount), selectedIds.Count))
                .ToList();
            return result;
        }

        private CandidateFeatureSet BuildCandidateFeatures(
            Individual source, StateSnapshot snapshot,
            List<string> seriesKeys, Dictionary<string, SeriesState> seriesStates)
        {
            var states = seriesKeys
                .Select(key => seriesStates.TryGetValue(key, out var state) ? state : null)
                .Where(x => x != null)
                .Cast<SeriesState>()
                .ToList();
            var trackers = seriesKeys
                .Select(key => source.FirstTrackers.FirstOrDefault(
                    x => SnapshotWriter.SeriesKey(x.ScheduleSlot) == key))
                .Where(x => x != null)
                .Cast<SlotTracker>()
                .ToList();

            var ruleWeight = 0d;
            var ruleDelta = 0d;
            foreach (var hotspot in snapshot.Hotspots)
            {
                if (hotspot.RuleId == 0)
                    continue;
                if (hotspot.SeriesKeys.Any(seriesKeys.Contains))
                {
                    ruleWeight = Math.Max(ruleWeight, hotspot.Weight);
                    ruleDelta += hotspot.RuleDelta;
                }
            }

            var keySet = seriesKeys.ToHashSet(StringComparer.Ordinal);
            var unlockedDomains = states.Sum(s => s.SingleBlockerSeriesKeys.Count(b => keySet.Contains(b)));
            var externalBlockers = states
                .SelectMany(s => s.SingleBlockerSeriesKeys)
                .Where(b => !keySet.Contains(b))
                .Distinct(StringComparer.Ordinal)
                .Count();

            return new CandidateFeatureSet
            {
                SeriesCount = states.Count,
                DomainMean = states.Count > 0 ? states.Average(x => x.DomainSize) : 0d,
                DomainMin = states.Count > 0 ? states.Min(x => x.DomainSize) : 0,
                HeatMean = states.Count > 0 ? states.Average(x => x.Heat) : 0d,
                ConflictMean = states.Count > 0 ? states.Average(x => x.ConflictDegree) : 0d,
                StructuralMean = states.Count > 0 ? states.Average(x => x.StructuralScore) : 0d,
                LowDaysCount = states.Count(x => x.IsLowDaysDanger),
                TeacherCount = trackers
                    .Select(x => x.ScheduleSlot.GroupSubject.Teacher?.Id ?? 0)
                    .Distinct().Count(),
                GroupCount = trackers
                    .SelectMany(x => x.ScheduleSlot.GroupSubject.Groups)
                    .Select(x => x.Id).Distinct().Count(),
                RuleWeightMax = ruleWeight,
                RuleDeltaSum = ruleDelta,
                FreeDomainMean = states.Count > 0 ? states.Average(x => x.FreeDomainCount) : 0d,
                FreeDomainSum = states.Sum(x => x.FreeDomainCount),
                SingleBlockerDomainMean = states.Count > 0 ? states.Average(x => x.SingleBlockerDomainCount) : 0d,
                EjectableDomainMean = states.Count > 0 ? states.Average(x => x.EjectableDomainCount) : 0d,
                EjectableDomainSum = states.Sum(x => x.EjectableDomainCount),
                MultiBlockerDomainMean = states.Count > 0 ? states.Average(x => x.MultiBlockerDomainCount) : 0d,
                SameDayPeerMean = states.Count > 0 ? states.Average(x => x.SameDayPeerCount) : 0d,
                LockedSeriesCount = states.Count(x => x.FreeDomainCount == 0),
                UnlockedDomainCount = unlockedDomains,
                ExternalBlockerCount = externalBlockers
            };
        }

        private CandidateOutcome BuildCandidateOutcome(
            Individual source, Individual? after, StrategicActionRecoveryResult recovery,
            CandidateSpec spec, int bestBefore, long actionTimeMs)
        {
            var immediatePost = after != null && IsComplete(after) ? after : source;
            var recoveryPost = recovery.After != null && IsComplete(recovery.After)
                ? recovery.After
                : immediatePost;
            var scoreBefore = source.currentEstimation;
            var immediateScore = immediatePost.currentEstimation;
            var recoveryScore = recoveryPost.currentEstimation;
            var recoveryBestAfter = Math.Max(
                bestBefore, Math.Max(immediateScore, recoveryScore));
            var changed = ChangedSeries(source, recoveryPost);
            var recoveryTime = Math.Max(0, recovery.TimeMs);

            return new CandidateOutcome
            {
                Candidate = spec,
                Gain = immediateScore - scoreBefore,
                RecoveryGain = recoveryScore - scoreBefore,
                RecoveryBestGain = recoveryBestAfter - bestBefore,
                TimeMs = Math.Max(0, actionTimeMs),
                RecoveryTimeMs = recoveryTime,
                TotalTimeMs = Math.Max(0, actionTimeMs) + recoveryTime,
                ChangedCount = changed.Count,
                Accepted = recoveryBestAfter > bestBefore ||
                           immediateScore > scoreBefore,
                Recovered = recoveryScore >= scoreBefore,
                Unassigned = recoveryPost.Slots.Values.Count(x => !x.IsAssigned)
            };
        }

        private int CandidateForkSeed(string snapshotId, int candidateIndex)
        {
            var seed = Parameters.RandomSeed != 0 ? Parameters.RandomSeed : 12345;
            var hash = 17;
            foreach (var character in snapshotId)
                hash = unchecked(hash * 31 + character);
            return unchecked(seed + hash * 1009 + candidateIndex * 313 + 524287);
        }

        private void CollectStrategicActions(
            Individual source, StateSnapshot snapshot, int iteration, List<Individual> pool, int baseScore)
        {
            _operations ??= new SeriesOperations(this);
            var sourceScore = source.currentEstimation;
            var bestBefore = snapshot.BestScore;
            var outcomes = new List<StrategicActionOutcome>();

            var savedPopulation = population;
            var savedGeneration = newGeneration;
            var savedParallel = _parallelRun;
            _collectingStrategicAction = true;

            try
            {
                population = new List<Individual> { source };
                _parallelRun = false;

                for (var actionIndex = 0; actionIndex < _strategicActions.Count; actionIndex++)
                {
                    if (cancelToken.IsCancellationRequested)
                        break;
                    if (Parameters.StrategicActionMaxMilliseconds > 0 &&
                        _strategicElapsedMs >= Parameters.StrategicActionMaxMilliseconds)
                        break;

                    var action = _strategicActions[actionIndex];
                    for (var repeat = 0; repeat < Math.Max(1, Parameters.StrategicActionRepeats); repeat++)
                    {
                        if (cancelToken.IsCancellationRequested)
                            break;
                        if (Parameters.StrategicActionMaxMilliseconds > 0 &&
                            _strategicElapsedMs >= Parameters.StrategicActionMaxMilliseconds)
                            break;

                        var seed = StrategicForkSeed(snapshot.SnapshotId, actionIndex, repeat);
                        var run = ExecuteStrategicAction(source, action, seed, iteration);
                        var recovery = RecoverAction(source, run.After, action, seed, iteration);
                        _strategicElapsedMs += Math.Max(0, run.TimeMs + recovery.TimeMs);

                        var outcome = BuildStrategicActionOutcome(
                            source, run.After, recovery, action, run, repeat, bestBefore);
                        outcomes.Add(outcome);

                        _snapshotWriter!.AppendActionTransition(BuildStrategicActionTransition(
                            snapshot, iteration, source, recovery.After ?? run.After, outcome));
                    }
                }
            }
            finally
            {
                population = savedPopulation;
                newGeneration = savedGeneration;
                _parallelRun = savedParallel;
                _collectingStrategicAction = false;
            }

            if (outcomes.Count == 0)
                return;

            var longHorizon = Parameters.StrategicActionRecoveryMs > 0;
            var improving = outcomes
                .Where(x => (longHorizon ? x.RecoveryBestGain : x.Gain) > 0)
                .ToList();
            var best = improving.Count > 0
                ? improving
                    .OrderByDescending(x => longHorizon
                        ? x.RecoveryBestGain * 1000.0 / Math.Max(1, x.TotalTimeMs)
                        : x.GainPerSecond)
                    .ThenByDescending(x => longHorizon ? x.RecoveryBestGain : x.Gain)
                    .ThenBy(x => x.TotalTimeMs)
                    .First()
                : outcomes.FirstOrDefault(x => x.Action.Type == "stop") ?? outcomes[0];
            var bestImmediate = outcomes
                .OrderByDescending(x => x.Gain)
                .ThenBy(x => x.TimeMs)
                .First();

            var stateCard = BuildStrategicStateCard(snapshot, pool, baseScore);
            _snapshotWriter!.AppendActionDecision(new StrategicDecisionRecord
            {
                SchemaVersion = "0.2",
                SnapshotId = snapshot.SnapshotId,
                RunId = snapshot.RunId,
                InstanceId = snapshot.InstanceId,
                PopulationIndex = snapshot.PopulationIndex,
                Iteration = iteration,
                State = stateCard,
                Outcomes = outcomes,
                BestAction = best.Action.Type,
                BestActionMode = improving.Count > 0
                    ? (longHorizon ? "recovery" : "positive")
                    : "stop",
                BestRepeat = best.Repeat,
                BestGain = longHorizon ? best.RecoveryBestGain : best.Gain,
                BestBestGain = best.BestGain,
                BestGainPerSecond = longHorizon
                    ? best.RecoveryBestGain * 1000.0 / Math.Max(1, best.TotalTimeMs)
                    : best.GainPerSecond,
                BestImmediateAction = bestImmediate.Action.Type,
                BestImmediateGain = bestImmediate.Gain,
                BestRecoveryAction = best.Action.Type,
                BestRecoveryGain = best.RecoveryGain,
                BestRecoveryBestGain = best.RecoveryBestGain,
                LabelSource = longHorizon
                    ? "counterfactual_long_horizon"
                    : "counterfactual_action"
            });

            logger.LogInformation(
                $"STRATEGIC: state {snapshot.SnapshotId} score={sourceScore} best={bestBefore} " +
                $"actions={outcomes.Count} label={best.Action.Type} " +
                $"gain={best.Gain} recovery={best.RecoveryBestGain} " +
                $"gain/s={best.GainPerSecond:F1}");

            _lastStrategicAction = new StrategicActionHistory
            {
                Type = best.Action.Type,
                Gain = longHorizon ? best.RecoveryBestGain : best.Gain,
                TimeMs = best.TotalTimeMs,
                Accepted = longHorizon ? best.RecoveryBestGain > 0 : best.Accepted
            };
        }

        private StrategicActionRecoveryResult RecoverAction(
            Individual source, Individual? after, StrategicActionSpec action,
            int seed, int iteration, int recoveryMs = -1)
        {
            var start = after ?? source;
            var budgetMs = recoveryMs >= 0
                ? recoveryMs
                : Parameters.StrategicActionRecoveryMs;
            if (budgetMs <= 0 || action.Type == "stop")
            {
                return new StrategicActionRecoveryResult
                {
                    After = start,
                    BestScore = start.currentEstimation,
                    TimeMs = 0,
                    Iterations = 0
                };
            }

            var clone = start.clone();
            clone.currentEstimation = start.currentEstimation;
            clone.ReseedRandom(unchecked(seed + 104729));
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var recoverySpec = new StrategicActionSpec
            {
                Type = "continue",
                BudgetMs = Math.Max(1, budgetMs)
            };

            // A portfolio switch changes the active operator set; recovery
            // must continue on the new portfolio, not silently snap back.
            var previousPortfolio = _strategicPortfolioOverride;
            if (action.Type == "switch_portfolio")
                _strategicPortfolioOverride = action.Portfolio;
            try
            {
                var iterations = 0;
                var best = RunContinueAction(
                    clone, recoverySpec, iteration, stopwatch, ref iterations);
                stopwatch.Stop();
                return new StrategicActionRecoveryResult
                {
                    After = best,
                    BestScore = best.currentEstimation,
                    TimeMs = stopwatch.ElapsedMilliseconds,
                    Iterations = iterations
                };
            }
            finally
            {
                _strategicPortfolioOverride = previousPortfolio;
            }
        }

        private StrategicActionRunResult ExecuteStrategicAction(
            Individual source, StrategicActionSpec action, int seed, int iteration)
        {
            var clone = source.clone();
            clone.currentEstimation = source.currentEstimation;
            clone.ReseedRandom(seed);

            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            Individual? after = null;
            var iterations = 0;

            switch (action.Type)
            {
                case "continue":
                    after = RunContinueAction(clone, action, iteration, stopwatch, ref iterations);
                    break;
                case "repair":
                    after = RunRepairAction(clone, action, stopwatch);
                    break;
                case "targeted_lns":
                    after = RunTargetedLnsAction(clone, action, stopwatch);
                    break;
                case "exact_sub":
                    after = RunExactSubAction(clone, action, stopwatch);
                    break;
                case "ejection_chain":
                    after = RunEjectionChainAction(clone, action, stopwatch);
                    break;
                case "diversify":
                    after = RunDiversifyAction(clone, action, stopwatch);
                    break;
                case "perturb":
                    after = RunPerturbAction(clone, action, stopwatch);
                    break;
                case "switch_portfolio":
                {
                    var previous = _strategicPortfolioOverride;
                    _strategicPortfolioOverride = action.Portfolio;
                    try
                    {
                        after = RunContinueAction(clone, action, iteration, stopwatch, ref iterations);
                    }
                    finally
                    {
                        _strategicPortfolioOverride = previous;
                    }
                    break;
                }
                case "stop":
                    after = clone;
                    break;
                default:
                    // Unknown action type: record the no-op rather than
                    // silently measuring a different strategy.
                    after = clone;
                    break;
            }

            stopwatch.Stop();
            return new StrategicActionRunResult
            {
                After = after,
                TimeMs = stopwatch.ElapsedMilliseconds,
                Iterations = iterations,
                Seed = seed
            };
        }

        private Individual RunContinueAction(
            Individual start, StrategicActionSpec action, int iterationBase,
            System.Diagnostics.Stopwatch stopwatch, ref int iterations)
        {
            var budget = Math.Max(1, action.BudgetMs);
            var maxIterations = action.Iterations > 0 ? action.Iterations : int.MaxValue;
            var current = start;
            var best = start;

            for (var step = 0; step < maxIterations; step++)
            {
                if (stopwatch.ElapsedMilliseconds >= budget || cancelToken.IsCancellationRequested)
                    break;

                var output = new List<Individual>();
                GeneticAlgorithm(iterationBase + step, current, null, output);
                iterations++;

                // Series operators can unassign a partially-moved series in
                // place. Never let an incomplete state win the greedy step:
                // it has an artificially low score and would poison the action
                // label (observed as ~120 unassigned slots in the ITC run).
                var next = output
                    .Where(IsComplete)
                    .Append(current)
                    .Where(IsComplete)
                    .OrderByDescending(x => x.currentEstimation)
                    .FirstOrDefault();
                if (next == null)
                    break;

                current = next;
                if (current.currentEstimation > best.currentEstimation)
                    best = current;
            }

            return best;
        }

        private Individual RunTargetedLnsAction(
            Individual start, StrategicActionSpec action, System.Diagnostics.Stopwatch stopwatch)
        {
            var budget = Math.Max(1, action.BudgetMs);
            var maxSeries = Math.Clamp(
                action.SeriesCount > 0 ? action.SeriesCount : 6, 1, 16);
            var best = start;
            var rounds = 0;
            while (stopwatch.ElapsedMilliseconds < budget &&
                   !cancelToken.IsCancellationRequested &&
                   rounds++ < 128)
            {
                var seriesIds = SelectTargetedLnsSeries(start, maxSeries, rounds - 1);
                if (seriesIds.Count == 0)
                    break;

                var remaining = (int)Math.Max(
                    1, budget - stopwatch.ElapsedMilliseconds);
                var candidate = start.TryTargetedDestroyRepair(
                    seriesIds, remaining, randomized: true);

                // If the targeted neighbourhood cannot be repaired, fall back
                // to one random burst so the action is not a guaranteed no-op.
                if (candidate == null || !IsComplete(candidate))
                {
                    candidate = start.TryDestroyRepair(maxSeries, remaining, 1);
                }

                if (candidate != null && IsComplete(candidate) &&
                    candidate.currentEstimation > best.currentEstimation)
                {
                    best = candidate;
                }
            }

            return best;
        }

        private List<int> SelectTargetedLnsSeries(
            Individual individual, int maxSeries, int offset)
        {
            var ids = new List<int>();
            foreach (var hotspot in individual.GetRuleHotspotDetails(8))
            {
                foreach (var slot in hotspot.Slots)
                {
                    if (individual.Slots.TryGetValue(slot, out var tracker) &&
                        tracker.SeriesId.HasValue &&
                        tracker.IsAssigned)
                    {
                        ids.Add(tracker.SeriesId.Value);
                    }
                }
            }

            if (ids.Count == 0)
            {
                foreach (var hotspot in individual.GetHotspotDetails(8))
                {
                    foreach (var slot in hotspot.Slots)
                    {
                        if (individual.Slots.TryGetValue(slot, out var tracker) &&
                            tracker.SeriesId.HasValue &&
                            tracker.IsAssigned)
                        {
                            ids.Add(tracker.SeriesId.Value);
                        }
                    }
                }
            }

            var distinct = ids.Distinct().ToList();
            if (distinct.Count == 0)
                return distinct;

            var start = distinct.Count > 0 ? offset % distinct.Count : 0;
            return distinct
                .Skip(start)
                .Concat(distinct.Take(start))
                .Take(maxSeries)
                .ToList();
        }

        private Individual RunExactSubAction(
            Individual start, StrategicActionSpec action, System.Diagnostics.Stopwatch stopwatch)
        {
            var budget = Math.Max(1, action.BudgetMs);
            var maxSeries = Math.Clamp(
                action.SeriesCount > 0 ? action.SeriesCount : 6, 2, 12);
            var seriesIds = SelectTargetedLnsSeries(start, maxSeries, 0);
            if (seriesIds.Count == 0)
                return RunTargetedLnsAction(start, action, stopwatch);

            var seriesStates = BuildSeriesStates(start, new Dictionary<IScheduleSlot, double>())
                .GroupBy(x => x.SeriesKey, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            seriesIds = AddRelatedSeries(start, seriesIds, maxSeries, seriesStates);

            var remaining = (int)Math.Max(
                1, budget - stopwatch.ElapsedMilliseconds);
            var maxNodes = action.Iterations > 0 ? action.Iterations : 20000;
            var candidate = start.TryExactSubNeighbourhood(
                seriesIds, remaining, maxNodes);
            if (candidate == null || !IsComplete(candidate))
                return start;

            return candidate.currentEstimation > start.currentEstimation
                ? candidate
                : start;
        }

        private Individual RunEjectionChainAction(
            Individual start, StrategicActionSpec action, System.Diagnostics.Stopwatch stopwatch)
        {
            var budget = Math.Max(1, action.BudgetMs);
            var maxSeries = Math.Clamp(
                action.SeriesCount > 0 ? action.SeriesCount : 1, 1, 4);
            var maxEvict = action.Attempts > 0
                ? action.Attempts
                : Math.Max(1, Parameters.EvictChainMaxClasses);

            var best = start;
            var rounds = 0;
            while (stopwatch.ElapsedMilliseconds < budget &&
                   !cancelToken.IsCancellationRequested &&
                   rounds++ < 64)
            {
                var seriesIds = SelectTargetedLnsSeries(start, maxSeries, rounds - 1);
                var targetSeriesId = seriesIds.FirstOrDefault();
                var candidate = start.TryEvictChainMove(
                    maxEvict,
                    targetSeriesId == 0 ? null : targetSeriesId);
                if (candidate != null && IsComplete(candidate) &&
                    candidate.currentEstimation > best.currentEstimation)
                {
                    best = candidate;
                }
            }

            return best;
        }

        private Individual RunDiversifyAction(
            Individual start, StrategicActionSpec action, System.Diagnostics.Stopwatch stopwatch)
        {
            var budget = Math.Max(1, action.BudgetMs);
            var kickCount = Math.Clamp(
                action.SeriesCount > 0 ? action.SeriesCount : 8, 2, 32);
            var kicked = start.clone();
            kicked.currentEstimation = start.currentEstimation;
            kicked.Kick(kickCount);
            if (!IsComplete(kicked))
                return start;

            var remaining = (int)Math.Max(
                1, budget - stopwatch.ElapsedMilliseconds);
            var continueSpec = new StrategicActionSpec
            {
                Type = "continue",
                BudgetMs = remaining
            };
            var iterations = 0;
            var best = RunContinueAction(
                kicked, continueSpec, 0, stopwatch, ref iterations);
            return best != null && IsComplete(best) ? best : start;
        }

        private Individual RunRepairAction(
            Individual start, StrategicActionSpec action, System.Diagnostics.Stopwatch stopwatch)
        {
            var budget = Math.Max(1, action.BudgetMs);
            var seriesCount = action.SeriesCount > 0
                ? action.SeriesCount
                : Math.Max(1, Parameters.DestroyRepairSeriesCount);
            var attempts = action.Attempts > 0
                ? action.Attempts
                : Math.Max(1, Parameters.DestroyRepairAttempts);

            // "Spend the budget on repair" means repeated independent bursts,
            // not one burst that can fail in 50 ms and leave 950 ms unused.
            // Repair is improvement-oriented: candidates outside the accepted
            // loss band are rejected, as in PopulationDestroyRepair. The
            // perturb action exists for deliberate loss-taking.
            var maxAcceptedLoss = Math.Max(0, Parameters.DestroyRepairMaxAcceptedLoss);
            Individual? bestCandidate = null;
            var rounds = 0;
            while (stopwatch.ElapsedMilliseconds < budget &&
                   !cancelToken.IsCancellationRequested &&
                   rounds++ < 64)
            {
                var remaining = (int)Math.Max(1, budget - stopwatch.ElapsedMilliseconds);
                var candidate = start.TryDestroyRepair(seriesCount, remaining, attempts);
                if (candidate != null && IsComplete(candidate) &&
                    candidate.currentEstimation >= start.currentEstimation - maxAcceptedLoss &&
                    (bestCandidate == null ||
                     candidate.currentEstimation > bestCandidate.currentEstimation))
                {
                    bestCandidate = candidate;
                }
            }

            if (bestCandidate == null)
                return start;

            var relocal = action.RelocalIterations > 0
                ? action.RelocalIterations
                : Math.Max(0, Parameters.DestroyRepairRelocalIterations);
            var best = bestCandidate;
            for (var i = 0; i < relocal && stopwatch.ElapsedMilliseconds < budget; i++)
            {
                var improved = best.TryQuickImprovement(best.currentEstimation, longSeries: i % 2 == 1);
                if (improved == null)
                    break;
                best = improved;
            }

            // The solver only adopts a repaired state if it beats the source.
            return best.currentEstimation > start.currentEstimation ? best : start;
        }

        private Individual RunPerturbAction(
            Individual start, StrategicActionSpec action, System.Diagnostics.Stopwatch stopwatch)
        {
            var budget = Math.Max(1, action.BudgetMs);
            var loss = action.MaxLoss > 0
                ? action.MaxLoss
                : Parameters.IlsChainKickLoss > 0
                    ? Parameters.IlsChainKickLoss
                    : Math.Max(1, Parameters.DestroyRepairMaxAcceptedLoss);
            var moves = action.Moves > 0
                ? action.Moves
                : Math.Max(1, Parameters.IlsChainKickMoves);

            Individual? bestCandidate = null;
            var rounds = 0;
            while (stopwatch.ElapsedMilliseconds < budget &&
                   !cancelToken.IsCancellationRequested &&
                   rounds++ < 64)
            {
                var remaining = (int)Math.Max(1, budget - stopwatch.ElapsedMilliseconds);
                var candidate = start.TryChainPerturb(remaining, loss, moves);
                if (candidate == null)
                {
                    candidate = start.TryPerturb(
                        Math.Max(1, Parameters.IlsKickSeriesCount),
                        remaining,
                        3,
                        loss);
                }
                if (candidate != null && IsComplete(candidate) &&
                    (bestCandidate == null ||
                     candidate.currentEstimation > bestCandidate.currentEstimation))
                {
                    bestCandidate = candidate;
                }
            }

            if (bestCandidate == null)
                return start;

            var relocal = action.RelocalIterations > 0
                ? action.RelocalIterations
                : Math.Max(1, Parameters.IlsRepairIterations);
            var best = bestCandidate;
            for (var i = 0; i < relocal && stopwatch.ElapsedMilliseconds < budget; i++)
            {
                var improved = best.TryQuickImprovement(best.currentEstimation, longSeries: i % 2 == 1);
                if (improved == null)
                    break;
                best = improved;
            }

            return best;
        }

        private StrategicActionOutcome BuildStrategicActionOutcome(
            Individual source, Individual? after, StrategicActionRecoveryResult recovery,
            StrategicActionSpec action, StrategicActionRunResult run, int repeat, int bestBefore)
        {
            var immediatePost = after ?? source;
            // Defensive: no incomplete state may become a decision label.
            if (!IsComplete(immediatePost))
                immediatePost = source;
            var recoveryPost = recovery.After ?? immediatePost;
            if (!IsComplete(recoveryPost))
                recoveryPost = source;

            var scoreBefore = source.currentEstimation;
            var immediateScore = immediatePost.currentEstimation;
            var recoveryScore = recoveryPost.currentEstimation;
            var bestAfter = Math.Max(bestBefore, immediateScore);
            var recoveryBestAfter = Math.Max(
                bestBefore, Math.Max(immediateScore, recoveryScore));
            var gain = immediateScore - scoreBefore;
            var bestGain = bestAfter - bestBefore;
            var recoveryGain = recoveryScore - scoreBefore;
            var recoveryBestGain = recoveryBestAfter - bestBefore;
            var timeMs = Math.Max(0, run.TimeMs);
            var totalTimeMs = Math.Max(0, run.TimeMs + recovery.TimeMs);
            var gainPerSecond = timeMs > 0 ? gain * 1000.0 / timeMs : gain;
            var changed = ChangedSeries(source, recoveryPost);

            return new StrategicActionOutcome
            {
                Action = action,
                Repeat = repeat,
                Seed = run.Seed,
                ScoreBefore = scoreBefore,
                ImmediateScoreAfter = immediateScore,
                ImmediateGain = gain,
                RecoveryScoreAfter = recoveryScore,
                RecoveryBestAfter = recoveryBestAfter,
                RecoveryGain = recoveryGain,
                RecoveryBestGain = recoveryBestGain,
                RecoveryTimeMs = Math.Max(0, recovery.TimeMs),
                TotalTimeMs = totalTimeMs,
                ScoreAfter = immediateScore,
                BestBefore = bestBefore,
                BestAfter = bestAfter,
                Gain = gain,
                BestGain = bestGain,
                GainPerSecond = gainPerSecond,
                TimeMs = timeMs,
                Iterations = run.Iterations + recovery.Iterations,
                Accepted = recoveryBestGain > 0 || gain > 0,
                Recovered = recoveryScore >= scoreBefore,
                Unassigned = recoveryPost.Slots.Values.Count(x => !x.IsAssigned),
                ChangedCount = changed.Count,
                ChangedSeries = changed
            };
        }

        private StrategicActionTransitionRecord BuildStrategicActionTransition(
            StateSnapshot snapshot, int iteration, Individual source, Individual? after,
            StrategicActionOutcome outcome)
        {
            var post = after != null && IsComplete(after) ? after : source;
            var sourcePositions = SeriesPositions(source);
            var postPositions = SeriesPositions(post);
            var changed = new List<string>();
            var delta = new Dictionary<string, SeriesPosition>();

            foreach (var (seriesKey, position) in postPositions)
            {
                if (!sourcePositions.TryGetValue(seriesKey, out var before) ||
                    before.Date != position.Date ||
                    before.Pair != position.Pair ||
                    before.ClassroomId != position.ClassroomId)
                {
                    changed.Add(seriesKey);
                    delta[seriesKey] = position;
                }
            }

            return new StrategicActionTransitionRecord
            {
                SchemaVersion = "0.2",
                SnapshotId = snapshot.SnapshotId,
                RunId = snapshot.RunId,
                InstanceId = snapshot.InstanceId,
                PopulationIndex = snapshot.PopulationIndex,
                Iteration = iteration,
                Action = outcome.Action,
                Repeat = outcome.Repeat,
                Seed = outcome.Seed,
                ScoreBefore = outcome.ScoreBefore,
                ScoreAfter = outcome.ScoreAfter,
                ImmediateScoreAfter = outcome.ImmediateScoreAfter,
                RecoveryScoreAfter = outcome.RecoveryScoreAfter,
                RecoveryBestAfter = outcome.RecoveryBestAfter,
                RecoveryGain = outcome.RecoveryGain,
                RecoveryBestGain = outcome.RecoveryBestGain,
                RecoveryTimeMs = outcome.RecoveryTimeMs,
                BestBefore = outcome.BestBefore,
                BestAfter = outcome.BestAfter,
                Gain = outcome.Gain,
                BestGain = outcome.BestGain,
                Milliseconds = outcome.TimeMs,
                Iterations = outcome.Iterations,
                Accepted = outcome.Accepted,
                Recovered = outcome.Recovered,
                Unassigned = outcome.Unassigned,
                ChangedSeries = changed,
                PostSeries = delta
            };
        }

        private StrategicStateCard BuildStrategicStateCard(
            StateSnapshot snapshot, List<Individual> pool, int baseScore)
        {
            return new StrategicStateCard
            {
                SchemaVersion = "0.2",
                SnapshotId = snapshot.SnapshotId,
                RunId = snapshot.RunId,
                InstanceId = snapshot.InstanceId,
                PopulationIndex = snapshot.PopulationIndex,
                Iteration = snapshot.Iteration,
                Score = snapshot.Score,
                BestScore = snapshot.BestScore,
                BaseScore = baseScore,
                Stagnation = snapshot.Stagnation,
                ElapsedMs = snapshot.ElapsedMs,
                RemainingMs = Parameters.TimeoutInSeconds > 0
                    ? Math.Max(0, Parameters.TimeoutInSeconds * 1000L - snapshot.ElapsedMs)
                    : 0,
                LineageTag = snapshot.LineageTag,
                CheapEngineAvailable = snapshot.CheapEngineAvailable,
                Portfolio = Parameters.Adapter ?? "series",
                AdaptivePortfolio = Parameters.AdaptiveOperationPortfolio,
                Instance = BuildInstanceSummary(),
                Population = pool
                    .Select((x, index) => new PopulationCard
                    {
                        Index = index,
                        Score = x.currentEstimation,
                        Lineage = x.LineageTag
                    })
                    .OrderByDescending(x => x.Score)
                    .Take(8)
                    .ToList(),
                TopSeries = snapshot.Series
                    .OrderByDescending(x => x.Heat)
                    .ThenByDescending(x => x.StructuralScore)
                    .ThenByDescending(x => x.ConflictDegree)
                    .Take(12)
                    .ToList(),
                Hotspots = snapshot.Hotspots.Take(8).ToList(),
                RecentOps = snapshot.RecentOps.Take(10).ToList(),
                Actions = _strategicActions.ToList(),
                LastAction = _lastStrategicAction,
                Question = "Which strategic action should be executed next?"
            };
        }

        private static List<string> ChangedSeries(Individual source, Individual post)
        {
            var sourcePositions = SeriesPositions(source);
            var postPositions = SeriesPositions(post);
            var changed = new List<string>();
            foreach (var (seriesKey, position) in postPositions)
            {
                if (!sourcePositions.TryGetValue(seriesKey, out var before) ||
                    before.Date != position.Date ||
                    before.Pair != position.Pair ||
                    before.ClassroomId != position.ClassroomId)
                {
                    changed.Add(seriesKey);
                }
            }
            return changed;
        }

        private int StrategicForkSeed(string snapshotId, int actionIndex, int repeat)
        {
            var seed = Parameters.RandomSeed != 0 ? Parameters.RandomSeed : 12345;
            var hash = 17;
            foreach (var character in snapshotId)
                hash = unchecked(hash * 31 + character);
            return unchecked(seed + hash * 1009 + actionIndex * 101 + repeat + 7919);
        }

        private sealed class StrategicActionRunResult
        {
            public Individual? After { get; set; }
            public long TimeMs { get; set; }
            public int Iterations { get; set; }
            public int Seed { get; set; }
        }

        private sealed class StrategicActionRecoveryResult
        {
            public Individual? After { get; set; }
            public int BestScore { get; set; }
            public long TimeMs { get; set; }
            public int Iterations { get; set; }
        }


        private List<(Individual Individual, int Index)> SelectSnapshotSources(List<Individual> pool)
        {
            var candidates = CompletePool(pool);
            if (candidates.Count == 0)
                return new List<(Individual, int)>();

            var source = (Parameters.CounterfactualSource ?? "best").Trim().ToLowerInvariant();
            return source switch
            {
                "all" => candidates,
                "worst" => new List<(Individual, int)> { candidates[^1] },
                "random" => new List<(Individual, int)> { RandomSnapshotSource(candidates) },
                _ => new List<(Individual, int)> { candidates[0] }
            };
        }

        private (Individual Individual, int Index) RandomSnapshotSource(List<Individual> pool)
        {
            // Separate RNG: snapshot selection must not perturb the search.
            var index = _snapshotRandom.Next(pool.Count);
            return (pool[index], index);
        }

        private (Individual Individual, int Index) RandomSnapshotSource(
            List<(Individual Individual, int Index)> candidates) =>
            candidates[_snapshotRandom.Next(candidates.Count)];

        private StateSnapshot BuildStateSnapshot(
            Individual individual, int iteration, int bestScore, int baseScore, int stagnation,
            int populationIndex)
        {
            var snapshotId = $"{_snapshotWriter!.RunId}-{++_snapshotSequence:D5}-P{populationIndex}";
            var heatBySlot = BuildHeatMap(individual);
            var seriesStates = BuildSeriesStates(individual, heatBySlot);
            return new StateSnapshot
            {
                SnapshotId = snapshotId,
                RunId = _snapshotWriter.RunId,
                InstanceId = Root.Id.ToString(),
                PopulationIndex = populationIndex,
                Iteration = iteration,
                Score = individual.currentEstimation,
                BestScore = bestScore,
                BaseScore = baseScore,
                Stagnation = stagnation,
                ElapsedMs = _runStopwatch.ElapsedMilliseconds,
                LineageTag = individual.LineageTag,
                CheapEngineAvailable = individual.HasCheapEngine,
                Series = seriesStates,
                Hotspots = BuildHotspots(individual, heatBySlot, seriesStates),
                RecentOps = TakeRecentOps()
            };
        }

        private static Dictionary<IScheduleSlot, double> BuildHeatMap(Individual individual)
        {
            var heat = new Dictionary<IScheduleSlot, double>();
            foreach (var (weight, slots) in individual.GetHotspotDetails(64))
            {
                foreach (var slot in slots)
                {
                    var current = heat.TryGetValue(slot, out var value) ? value : 0d;
                    heat[slot] = Math.Max(current, weight);
                }
            }
            return heat;
        }

        private List<SeriesState> BuildSeriesStates(
            Individual individual, Dictionary<IScheduleSlot, double> heatBySlot) =>
            ConflictTopologyAnalyzer.BuildSeriesStates(individual, heatBySlot);

        private List<HotspotInfo> BuildHotspots(
            Individual individual,
            Dictionary<IScheduleSlot, double>? heatBySlot = null,
            List<SeriesState>? precomputedSeriesStates = null)
        {
            var seriesStates = precomputedSeriesStates ?? BuildSeriesStates(
                individual, heatBySlot ?? new Dictionary<IScheduleSlot, double>());
            var stateByKey = seriesStates
                .GroupBy(x => x.SeriesKey, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

            var result = new List<HotspotInfo>();
            foreach (var hotspot in individual.GetRuleHotspotDetails(8))
            {
                var slots = hotspot.Slots;
                if (slots.Count == 0)
                    continue;

                var first = slots[0];
                var trackers = slots
                    .Select(slot => individual.Slots.TryGetValue(slot, out var tracker)
                        ? tracker
                        : null)
                    .Where(tracker => tracker != null && tracker.IsAssigned)
                    .GroupBy(tracker => SnapshotWriter.SeriesKey(tracker!.ScheduleSlot))
                    .Select(group => group.First()!)
                    .ToList();
                var domains = trackers
                    .Select(tracker => tracker.AvailableDomains.Count)
                    .ToList();
                var heat = trackers
                    .Select(tracker =>
                        heatBySlot != null &&
                        heatBySlot.TryGetValue(tracker.ScheduleSlot, out var value)
                            ? value
                            : 0d)
                    .ToList();
                var sKeys = slots.Select(SnapshotWriter.SeriesKey).Distinct().ToList();
                var sStates = sKeys
                    .Select(k => stateByKey.TryGetValue(k, out var st) ? st : null)
                    .Where(st => st != null)
                    .Cast<SeriesState>()
                    .ToList();

                result.Add(new HotspotInfo
                {
                    Source = "cheap_eval",
                    Weight = hotspot.Weight,
                    RuleId = hotspot.RuleId,
                    RuleName = hotspot.RuleName,
                    RuleValue = hotspot.Value,
                    RuleBaseline = hotspot.Baseline,
                    RuleDelta = hotspot.Value - hotspot.Baseline,
                    Unit = hotspot.Unit,
                    SeriesCount = trackers.Count,
                    SeriesDomainMean = domains.Count > 0 ? domains.Average() : 0d,
                    SeriesDomainMin = domains.Count > 0 ? domains.Min() : 0,
                    SeriesHeatMean = heat.Count > 0 ? heat.Average() : 0d,
                    SeriesLowDaysCount = trackers.Count(tracker => tracker.IsLowDaysDanger),
                    SeriesFreeDomainMean = sStates.Count > 0 ? sStates.Average(x => x.FreeDomainCount) : 0d,
                    SeriesFreeDomainMax = sStates.Count > 0 ? sStates.Max(x => x.FreeDomainCount) : 0,
                    SeriesEjectableDomainMean = sStates.Count > 0 ? sStates.Average(x => x.EjectableDomainCount) : 0d,
                    SeriesEjectableDomainMax = sStates.Count > 0 ? sStates.Max(x => x.EjectableDomainCount) : 0,
                    SeriesMultiBlockerMean = sStates.Count > 0 ? sStates.Average(x => x.MultiBlockerDomainCount) : 0d,
                    SeriesSameDayPeerMean = sStates.Count > 0 ? sStates.Average(x => x.SameDayPeerCount) : 0d,
                    SeriesLockedCount = sStates.Count(x => x.FreeDomainCount == 0),
                    SlotKeys = slots.Select(SnapshotWriter.SlotKey).Distinct().ToList(),
                    SeriesKeys = sKeys,
                    TeacherIds = slots.Select(x => x.GroupSubject.Teacher?.Id ?? 0).Distinct().ToList(),
                    GroupIds = slots.SelectMany(x => x.GroupSubject.Groups).Select(x => x.Id).Distinct().ToList(),
                    Date = first.Date,
                    Pair = first.PairNumber
                });
            }

            // ITC generated scripts are often not cell-decomposable, so the
            // cheap-eval hotspot list is empty. Fall back to a structural
            // proxy: dense + constrained series. It is not a rule hotspot, but
            // it gives the decision model a usable, non-leaking state signal.
            if (result.Count == 0)
            {
                var firstBySeries = individual.Slots.Values
                    .Where(x => x.IsFirstTrackerInSeries)
                    .GroupBy(x => SnapshotWriter.SeriesKey(x.ScheduleSlot))
                    .ToDictionary(g => g.Key, g => g.First());

                foreach (var state in seriesStates
                             .OrderByDescending(x => x.StructuralScore)
                             .ThenBy(x => x.DomainSize)
                             .Take(8))
                {
                    if (!firstBySeries.TryGetValue(state.SeriesKey, out var tracker))
                        continue;

                    var slot = tracker.ScheduleSlot;
                    result.Add(new HotspotInfo
                    {
                        Source = "structural",
                        Weight = state.StructuralScore,
                        SeriesCount = 1,
                        SeriesDomainMean = state.DomainSize,
                        SeriesDomainMin = state.DomainSize,
                        SeriesHeatMean = state.Heat,
                        SeriesLowDaysCount = state.IsLowDaysDanger ? 1 : 0,
                        SeriesFreeDomainMean = state.FreeDomainCount,
                        SeriesFreeDomainMax = state.FreeDomainCount,
                        SeriesEjectableDomainMean = state.EjectableDomainCount,
                        SeriesEjectableDomainMax = state.EjectableDomainCount,
                        SeriesMultiBlockerMean = state.MultiBlockerDomainCount,
                        SeriesSameDayPeerMean = state.SameDayPeerCount,
                        SeriesLockedCount = state.FreeDomainCount == 0 ? 1 : 0,
                        SlotKeys = new List<string> { SnapshotWriter.SlotKey(slot) },
                        SeriesKeys = new List<string> { state.SeriesKey },
                        TeacherIds = new List<long> { slot.GroupSubject.Teacher?.Id ?? 0 },
                        GroupIds = slot.GroupSubject.Groups.Select(x => x.Id).Distinct().ToList(),
                        Date = slot.Date,
                        Pair = slot.PairNumber
                    });
                }
            }

            return result;
        }

        private List<RecentOperationInfo> TakeRecentOps()
        {
            lock (_recentOpsLock)
                return _recentOperations.Reverse().Take(12).ToList();
        }

        private void CollectCounterfactuals(Individual source, StateSnapshot snapshot, int iteration)
        {
            var operations = SnapshotWriter.ParseOps(Parameters.CounterfactualOps, Parameters.Adapter);
            if (operations.Count == 0)
                return;

            _operations ??= new SeriesOperations(this);
            var sourceScore = source.currentEstimation;
            var candidates = new List<CandidateRecord>();

            var savedPopulation = population;
            var savedGeneration = newGeneration;
            var savedParallel = _parallelRun;
            _collectingCounterfactual = true;

            try
            {
                population = new List<Individual> { source };
                _parallelRun = false;

                foreach (var operation in operations)
                {
                    if (cancelToken.IsCancellationRequested)
                        break;
                    if (Parameters.CounterfactualMaxMilliseconds > 0 &&
                        _counterfactualElapsedMs >= Parameters.CounterfactualMaxMilliseconds)
                        break;

                    Individual? best = null;
                    var bestScore = int.MinValue;
                    var repeatGains = new List<int>();
                    long totalMilliseconds = 0;

                    try
                    {
                        for (var repeat = 0; repeat < Math.Max(1, Parameters.CounterfactualRepeats); repeat++)
                        {
                            if (cancelToken.IsCancellationRequested)
                                break;
                            if (Parameters.CounterfactualMaxMilliseconds > 0 &&
                                _counterfactualElapsedMs >= Parameters.CounterfactualMaxMilliseconds)
                                break;

                            var clone = source.clone();
                            clone.currentEstimation = sourceScore;
                            clone.ReseedRandom(ForkSeed(snapshot.SnapshotId, operation, repeat));

                            var output = new List<Individual>();
                            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
                            _operations.Run(operation, clone, output);
                            stopwatch.Stop();
                            totalMilliseconds += stopwatch.ElapsedMilliseconds;
                            _counterfactualElapsedMs += stopwatch.ElapsedMilliseconds;

                            var accepted = output
                                .Where(IsComplete)
                                .OrderByDescending(x => x.currentEstimation)
                                .FirstOrDefault();
                            var after = accepted?.currentEstimation ?? sourceScore;
                            repeatGains.Add(after - sourceScore);

                            if (accepted != null && (best == null || accepted.currentEstimation > bestScore))
                            {
                                best = accepted;
                                bestScore = accepted.currentEstimation;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "Counterfactual op {Operation} failed on snapshot {Snapshot}",
                            operation, snapshot.SnapshotId);
                    }

                    var scoreAfter = best?.currentEstimation ?? sourceScore;
                    var gain = scoreAfter - sourceScore;
                    var horizonScore = scoreAfter;
                    var horizonGain = gain;

                    if (Parameters.CounterfactualHorizon > 0)
                    {
                        var rollout = (best ?? source).clone();
                        rollout.currentEstimation = scoreAfter;
                        var current = scoreAfter;
                        for (var step = 0; step < Parameters.CounterfactualHorizon; step++)
                        {
                            if (cancelToken.IsCancellationRequested)
                                break;
                            var improved = rollout.TryQuickImprovement(
                                current, longSeries: step % 2 == 1);
                            if (improved == null || !IsComplete(improved))
                                break;
                            rollout = improved;
                            current = improved.currentEstimation;
                        }
                        horizonScore = current;
                        horizonGain = horizonScore - sourceScore;
                    }

                    candidates.Add(new CandidateRecord
                    {
                        Operation = operation,
                        OperationName = SnapshotWriter.OperationName(operation),
                        ScoreAfter = scoreAfter,
                        Gain = gain,
                        HorizonScoreAfter = horizonScore,
                        HorizonGain = horizonGain,
                        Milliseconds = totalMilliseconds,
                        Accepted = gain > 0,
                        RepeatGains = repeatGains
                    });

                    var post = best ?? source;
                    _snapshotWriter!.AppendTransition(BuildTransitionRecord(
                        snapshot, iteration, operation, source, post, sourceScore,
                        scoreAfter, horizonScore, horizonGain, totalMilliseconds));
                }
            }
            finally
            {
                population = savedPopulation;
                newGeneration = savedGeneration;
                _parallelRun = savedParallel;
                _collectingCounterfactual = false;
            }

            var bestCandidate = candidates.OrderByDescending(x => x.Gain).FirstOrDefault();
            var bestHorizonCandidate = candidates.OrderByDescending(x => x.HorizonGain).FirstOrDefault();
            _snapshotWriter!.AppendDecision(new DecisionRecord
            {
                SnapshotId = snapshot.SnapshotId,
                RunId = snapshot.RunId,
                InstanceId = snapshot.InstanceId,
                PopulationIndex = snapshot.PopulationIndex,
                Iteration = iteration,
                Score = snapshot.Score,
                BestScore = snapshot.BestScore,
                Stagnation = snapshot.Stagnation,
                ElapsedMs = snapshot.ElapsedMs,
                CheapEngineAvailable = snapshot.CheapEngineAvailable,
                HotspotSource = snapshot.Hotspots.Any(h => h.Source == "cheap_eval")
                    ? "cheap_eval"
                    : snapshot.Hotspots.Count > 0 ? "structural" : "none",
                Instance = BuildInstanceSummary(),
                Hotspots = snapshot.Hotspots.Take(8).ToList(),
                RecentOps = snapshot.RecentOps.Take(10).ToList(),
                Candidates = candidates,
                BestOp = bestCandidate is { Gain: > 0 } ? bestCandidate.OperationName : "none",
                BestGain = bestCandidate is { Gain: > 0 } ? bestCandidate.Gain : 0,
                BestHorizonOp = bestHorizonCandidate is { HorizonGain: > 0 } ? bestHorizonCandidate.OperationName : "none",
                BestHorizonGain = bestHorizonCandidate is { HorizonGain: > 0 } ? bestHorizonCandidate.HorizonGain : 0,
                LabelSource = Parameters.CounterfactualHorizon > 0
                    ? "counterfactual_horizon"
                    : "counterfactual"
            });
        }

        private TransitionRecord BuildTransitionRecord(
            StateSnapshot snapshot,
            int iteration,
            int operation,
            Individual source,
            Individual post,
            int scoreBefore,
            int scoreAfter,
            int horizonScore,
            int horizonGain,
            long milliseconds)
        {
            var sourcePositions = SeriesPositions(source);
            var postPositions = SeriesPositions(post);
            var changed = new List<string>();
            var delta = new Dictionary<string, SeriesPosition>();

            foreach (var (seriesKey, position) in postPositions)
            {
                if (!sourcePositions.TryGetValue(seriesKey, out var before) ||
                    before.Date != position.Date ||
                    before.Pair != position.Pair ||
                    before.ClassroomId != position.ClassroomId)
                {
                    changed.Add(seriesKey);
                    delta[seriesKey] = position;
                }
            }

            return new TransitionRecord
            {
                SnapshotId = snapshot.SnapshotId,
                RunId = snapshot.RunId,
                PopulationIndex = snapshot.PopulationIndex,
                Iteration = iteration,
                Operation = operation,
                OperationName = SnapshotWriter.OperationName(operation),
                ScoreBefore = scoreBefore,
                ScoreAfter = scoreAfter,
                Gain = scoreAfter - scoreBefore,
                HorizonScoreAfter = horizonScore,
                HorizonGain = horizonGain,
                Milliseconds = milliseconds,
                ChangedSeries = changed,
                PostSeries = delta
            };
        }

        private static Dictionary<string, SeriesPosition> SeriesPositions(Individual individual)
        {
            var result = new Dictionary<string, SeriesPosition>();
            foreach (var tracker in individual.Slots.Values.Where(x => x.IsFirstTrackerInSeries))
            {
                var slot = tracker.ScheduleSlot;
                result[SnapshotWriter.SeriesKey(slot)] = new SeriesPosition
                {
                    Date = slot.Date,
                    Pair = slot.PairNumber,
                    ClassroomId = slot.Classroom?.Id
                };
            }
            return result;
        }

        private InstanceSummary BuildInstanceSummary()
        {
            var allSlots = Root.GroupSubjects.SelectMany(x => x.ScheduleSlots).ToList();
            return new InstanceSummary
            {
                GroupSubjects = Root.GroupSubjects.Count,
                Slots = allSlots.Count,
                Series = allSlots.Select(SnapshotWriter.SeriesKey).Distinct().Count(),
                Teachers = Root.GroupSubjects.Select(x => x.Teacher?.Id ?? 0).Distinct().Count(),
                StudentGroups = Root.GroupSubjects.SelectMany(x => x.Groups).Select(x => x.Id).Distinct().Count(),
                Classrooms = Root.Classrooms.Count,
                MaxLessonsPerDay = Root.MaxLessonsPerDay,
                Days = Math.Max(1, (int)(Root.EndSeason.Date - Root.BeginSeason.Date).TotalDays + 1)
            };
        }

        private int ForkSeed(string snapshotId, int operation, int repeat)
        {
            var seed = Parameters.RandomSeed != 0 ? Parameters.RandomSeed : 12345;
            var hash = 17;
            foreach (var character in snapshotId)
                hash = unchecked(hash * 31 + character);
            return unchecked(seed + hash * 1009 + operation * 101 + repeat);
        }

        #endregion
    
}
