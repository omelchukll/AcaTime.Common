using AcaTime.Algorithm.Genetic.Diagnostics;
using AcaTime.Algorithm.Genetic.Models;
using AcaTime.Algorithm.Genetic.Models.Genetic;
using AcaTime.ScheduleCommon.Models.Calc;
using AcaTime.ScheduleCommon.Models.Constraints;
using AcaTime.ScriptModels;
using Xunit;

namespace AcaTime.Algorithm.Genetic.Tests;

/// <summary>
/// Фаза 1B, крок 2: онлайн JEV-JEPA всередині AcaTime OP:13 (<c>TryClusterRuinRepair</c>) —
/// без <c>ItcMetaFile</c>, на синтетичному розкладі. Перевіряється, що режим ініціалізується по
/// серіях, навчається на парах витіснень, реально виконує OP:13 (exec > 0) і не ламає інваріант
/// «оригінал не змінюється» (exact rollback).
/// </summary>
public class OnlineRuinJepaAcaTimeTests : IDisposable
{
    private static readonly DateTime Mon = new(2026, 9, 7);

    /// <summary>
    /// Модель статична (як і в бойовому прогоні, де вона одна на процес), тому після кожного
    /// тесту повертаємо її у вимкнений стан: інакше наступний тестовий клас, що викликає OP:13,
    /// отримує чужий увімкнений режим і інший кластер.
    /// </summary>
    public void Dispose() => OnlineRuinJepaAcaTime.Reset(new AlgorithmParams(new Dictionary<string, string>()));

    [Fact]
    public void Params_ParseAcaTimeJepaRuinFlags()
    {
        var defaults = new AlgorithmParams(new Dictionary<string, string>());
        Assert.False(defaults.AcaTimeJepaRuinEnabled);
        Assert.True(defaults.AcaTimeJepaRuinAutoThrottle);

        var on = new AlgorithmParams(new Dictionary<string, string>
        {
            ["AcaTimeJepaRuinEnabled"] = "true",
            ["AcaTimeJepaRuinAutoThrottle"] = "false",
        });
        Assert.True(on.AcaTimeJepaRuinEnabled);
        Assert.False(on.AcaTimeJepaRuinAutoThrottle);
    }

    [Fact]
    public void ClusterRuinRepair_WithJepaRuinEnabled_SolvesCoupledCycleAndKeepsRollback()
    {
        var trackers = BuildCoupledCycle();
        var parameters = JepaParams();
        var ind = BuildTestIndividual(trackers, fs =>
        {
            var slots = fs.GroupSubjects.SelectMany(g => g.ScheduleSlots).ToDictionary(s => s.GroupSubject.Id);
            if (slots[1].PairNumber == 2 && slots[2].PairNumber == 3 && slots[3].PairNumber == 1)
                return 1000;
            return 0;
        }, parameters);
        Assert.Equal(0, ind.Estimate());
        ind.currentEstimation = 0;

        OnlineRuinJepaAcaTime.Reset(parameters);

        // Перший виклик ініціалізує щільну індексацію серій (coupling-модель ще холодна),
        // тому кластер обирає штатний BuildRuinCluster — і 3-цикл розв'язується детерміновано.
        var cold = ind.TryClusterRuinRepair(minClasses: 3, maxClasses: 3, attempts: 4, candCap: 16, familyOverride: 2);
        Assert.NotNull(cold);
        Assert.True(OnlineRuinJepaAcaTime.Initialized, "індексація серій має побудуватись на першому OP:13");
        Assert.Equal(0, OnlineRuinJepaAcaTime.ScoredCount);

        // Прогрів: 128 реальних пар витіснень (як OP:11/OP:12) → coupling-модель готова.
        for (int i = 0; i < 140; i++)
        {
            OnlineRuinJepaAcaTime.RecordPair(1, 2);
            OnlineRuinJepaAcaTime.RecordPair(2, 3);
            OnlineRuinJepaAcaTime.RecordPair(3, 1);
        }
        Assert.True(OnlineRuinJepaAcaTime.Warm);

        var fresh = BuildCoupledCycle();
        var ind2 = BuildTestIndividual(fresh, fs =>
        {
            var slots = fs.GroupSubjects.SelectMany(g => g.ScheduleSlots).ToDictionary(s => s.GroupSubject.Id);
            if (slots[1].PairNumber == 2 && slots[2].PairNumber == 3 && slots[3].PairNumber == 1)
                return 1000;
            return 0;
        }, parameters);
        ind2.currentEstimation = 0;

        var res = ind2.TryClusterRuinRepair(
            minClasses: 3, maxClasses: 3, attempts: 4, candCap: 16, familyOverride: 2);

        // Теплий режим: кластер обрав JEV-JEPA (а не випадковий якір), ремонт виконався,
        // модель отримала результат для навчання. Конкретний кластер — евристика, тому
        // вимагаємо не «саме 3-цикл», а коректність інваріантів і факт роботи моделі.
        Assert.True(OnlineRuinJepaAcaTime.ScoredCount >= 1, "модель має оцінити кандидат-кластери");
        Assert.True(OnlineRuinJepaAcaTime.ExecCount >= 1, "вибраний JEPA-кластер має бути виконаний");
        Assert.True(OnlineRuinJepaAcaTime.Updates >= 1, "результат OP:13 має оновити голову P_feas/JEPA");
        if (res != null && res.currentEstimation > 0)
            Assert.Equal(1000, res.currentEstimation);
        // Оригінал не змінюється жодним чином (точний відкат), початкові пари лишаються на місці.
        Assert.Equal(0, ind2.currentEstimation);
        Assert.Equal(0, ind2.Estimate());
        Assert.Equal(1, fresh[0].ScheduleSlot.PairNumber);
        Assert.Equal(2, fresh[1].ScheduleSlot.PairNumber);
        Assert.Equal(3, fresh[2].ScheduleSlot.PairNumber);

        var telemetry = OnlineRuinJepaAcaTime.Telemetry();
        Assert.Contains("pairs=", telemetry);
        Assert.Contains("avgPFeas=", telemetry);
        Assert.Contains("emaUseful=", telemetry);
    }

    [Fact]
    public void DisabledFlag_LeavesClusterRuinPathUntouched()
    {
        var trackers = BuildCoupledCycle();
        var parameters = new AlgorithmParams(new Dictionary<string, string> { ["ExtraItcOperators"] = "5" });
        OnlineRuinJepaAcaTime.Reset(parameters);
        Assert.False(OnlineRuinJepaAcaTime.Enabled);

        var ind = BuildTestIndividual(trackers, fs =>
        {
            var slots = fs.GroupSubjects.SelectMany(g => g.ScheduleSlots).ToDictionary(s => s.GroupSubject.Id);
            if (slots[1].PairNumber == 2 && slots[2].PairNumber == 3 && slots[3].PairNumber == 1)
                return 1000;
            return 0;
        }, parameters);
        ind.currentEstimation = 0;

        var res = ind.TryClusterRuinRepair(minClasses: 3, maxClasses: 3, attempts: 6, candCap: 16, familyOverride: 2);
        Assert.NotNull(res);
        Assert.False(OnlineRuinJepaAcaTime.Initialized, "вимкнений режим не має будувати модель");
    }

    [Fact]
    public void HybridPool_ScoresStructuralAndLatentClustersOnOneScale()
    {
        var parameters = JepaParams();
        OnlineRuinJepaAcaTime.Reset(parameters);

        const int n = 24;
        var ids = new long[n];
        for (int i = 0; i < n; i++) ids[i] = i + 1;
        var feats = new float[n * 6];
        var fr = new Random(7);
        for (int i = 0; i < feats.Length; i++) feats[i] = (float)fr.NextDouble();
        OnlineRuinJepaAcaTime.EnsureInit(ids, feats, 6);
        Assert.True(OnlineRuinJepaAcaTime.Initialized);
        for (int i = 0; i < 140; i++)
            OnlineRuinJepaAcaTime.RecordPair(1, 2);
        Assert.True(OnlineRuinJepaAcaTime.Warm);

        var hot = new List<(int SeriesIdx, long Regret)>();
        for (int i = 0; i < 8; i++)
            hot.Add((i, 1000 - i));
        var pool = new int[n];
        for (int i = 0; i < n; i++) pool[i] = i;

        // 6 структурних кандидатів у стилі BuildRuinCluster + латентні kNN навколо гарячих якорів.
        var structural = new List<int[]>();
        for (int c = 0; c < 6; c++)
            structural.Add([c * 3, c * 3 + 1, c * 3 + 2]);

        var prop = OnlineRuinJepaAcaTime.SelectCluster(
            hot, pool, 6, new Random(3), iteration: 1, structural: structural);
        Assert.True(prop.Valid);
        Assert.True(prop.Cluster.Length >= 2);
        Assert.Equal(1, OnlineRuinJepaAcaTime.PickedStructCount + OnlineRuinJepaAcaTime.PickedJepaCount);
        if (prop.Structural)
        {
            Assert.Equal(1, OnlineRuinJepaAcaTime.PickedStructCount);
            Assert.Contains(structural, s => s.Length == prop.Cluster.Length && new HashSet<int>(s).SetEquals(prop.Cluster));
        }

        // Без структурних кандидатів перемагає латентний kNN — рахунки розділені.
        long jepaBefore = OnlineRuinJepaAcaTime.PickedJepaCount;
        var prop2 = OnlineRuinJepaAcaTime.SelectCluster(hot, pool, 6, new Random(4), iteration: 5000);
        Assert.True(prop2.Valid);
        Assert.False(prop2.Structural);
        Assert.Equal(jepaBefore + 1, OnlineRuinJepaAcaTime.PickedJepaCount);
    }

    [Fact]
    public void DeltaNormalization_AdaptsToTheScoreScale_AndDoesNotSaturate()
    {
        // Стара ITC-формула на великому AcaTime-знімку: scale = max(100, 0.01*(1e6-1.6M)) = 100,
        // тож будь-який крок у тисячі оцінок насичується в +2 і dE-голова нічого не вчить.
        Assert.Equal(2.0, OnlineBasinJevModel.NormalizeDeltaEst(1_605_000, 1_600_000));

        OnlineRuinJepaAcaTime.Reset(JepaParams());
        var rng = new Random(5);
        int saturated = 0;
        var warm = new List<double>();
        for (int i = 0; i < 400; i++)
        {
            // Перші 200 кроків — дрібні (як на знімку B), далі великі (як на A): шкала мусить їхати.
            double span = i < 200 ? 1_000.0 : 20_000.0;
            double delta = (rng.NextDouble() < 0.5 ? -1 : 1) * (span + rng.NextDouble() * span);
            double norm = OnlineRuinJepaAcaTime.NormalizeDelta(delta);
            bool afterWarmup = (i > 20 && i < 200) || (i > 220);
            if (!afterWarmup)
                continue;
            warm.Add(norm);
            if (Math.Abs(norm) >= 1.999)
                saturated++;
        }
        Assert.True(saturated == 0, $"насичених {saturated} з {warm.Count}");
        Assert.True(warm.Max() > 0.1 && warm.Min() < -0.1, "обидва знаки мають лишатись видимими");
        Assert.InRange(OnlineRuinJepaAcaTime.DeltaScaleForTests, 1e3, 1e5);
    }

    private static AlgorithmParams JepaParams() => new(new Dictionary<string, string>
    {
        ["ExtraItcOperators"] = "5",
        ["AcaTimeJepaRuinEnabled"] = "true",
    });

    /// <summary>
    /// Три взаємно заблоковані серії (жоден одиночний хід неможливий, розв'язує лише
    /// одночасний 3-цикл) + 9 нейтральних серій, щоб модель мала нормальний простір
    /// негативів InfoNCE (на n = 3 вона вироджується).
    /// </summary>
    private static SlotTracker[] BuildCoupledCycle()
    {
        var trackers = new List<SlotTracker>
        {
            MakeTracker(gsId: 1, seriesId: 1, disciplineId: 10, teacherId: 5, groupIds: [101],
                curDate: Mon, curPair: 1, domains: [(Mon, 1), (Mon, 2)]),
            MakeTracker(gsId: 2, seriesId: 2, disciplineId: 10, teacherId: 5, groupIds: [102],
                curDate: Mon, curPair: 2, domains: [(Mon, 2), (Mon, 3)]),
            MakeTracker(gsId: 3, seriesId: 3, disciplineId: 10, teacherId: 5, groupIds: [103],
                curDate: Mon, curPair: 3, domains: [(Mon, 3), (Mon, 1)]),
        };
        for (int i = 0; i < 9; i++)
        {
            long gsId = 4 + i;
            trackers.Add(MakeTracker(
                gsId: gsId, seriesId: (int)gsId, disciplineId: 100 + i, teacherId: 6 + i,
                groupIds: [200 + i], curDate: Mon, curPair: 1,
                domains: [(Mon, 1), (Mon, 2)]));
        }
        return trackers.ToArray();
    }

    private static Individual BuildTestIndividual(
        SlotTracker[] trackers,
        Func<IFacultySeason, int> estimator,
        AlgorithmParams parameters)
    {
        var root = new FacultySeasonDTO
        {
            Id = 1,
            Name = "test",
            BeginSeason = Mon,
            EndSeason = Mon.AddDays(13),
            MaxLessonsPerDay = 6,
            GroupSubjects = trackers.Select(t => t.ScheduleSlot.GroupSubject).ToList(),
            Classrooms = new List<ClassroomDTO>()
        };
        var slots = trackers.ToDictionary(t => (IScheduleSlot)t.ScheduleSlot, t => t);
        var teacherSlots = new Dictionary<long, List<SlotTracker>>();
        var groupSlots = new Dictionary<long, List<SlotTracker>>();
        foreach (var t in trackers)
        {
            var tid = t.ScheduleSlot.GroupSubject.Teacher?.Id ?? 0;
            if (tid != 0)
            {
                if (!teacherSlots.TryGetValue(tid, out var tl))
                    teacherSlots[tid] = tl = new List<SlotTracker>();
                tl.Add(t);
            }
            foreach (var g in t.ScheduleSlot.GroupSubject.Groups)
            {
                if (!groupSlots.TryGetValue(g.Id, out var gl))
                    groupSlots[g.Id] = gl = new List<SlotTracker>();
                gl.Add(t);
            }
        }

        var ind = new Individual
        {
            Slots = slots,
            FirstTrackers = trackers.ToList(),
            teacherSlots = teacherSlots,
            groupsSlots = groupSlots,
        };
        var uf = new UserFunctions
        {
            SlotValidators = new(),
            ScheduleEstimations = new List<ScheduleEstimation>
            {
                new() { Name = "test-est", Func = estimator }
            },
        };
        ind.Setup(root, null!, uf, parameters);
        return ind;
    }

    private static SlotTracker MakeTracker(
        long gsId,
        int seriesId,
        int disciplineId,
        long teacherId,
        long[] groupIds,
        DateTime curDate,
        int curPair,
        (DateTime Date, int Pair)[] domains)
    {
        var gs = new GroupSubjectDTO
        {
            Id = gsId,
            Subject = new SubjectDTO
            {
                Id = gsId,
                Name = $"cls#{gsId}",
                DisciplineId = disciplineId,
                NoClassroom = true,
            },
            Teacher = new TeacherDTO { Id = teacherId },
            Groups = groupIds.Select(id => new StudentLessonGroupDTO { Id = id, Name = $"G{id}" }).ToList(),
            ScheduleSlots = new List<ScheduleSlotDTO>()
        };

        var slot = new ScheduleSlotDTO
        {
            Id = gsId * 100 + seriesId,
            LessonNumber = 1,
            LessonSeriesId = seriesId,
            LessonSeriesLength = 1,
            Date = curDate,
            PairNumber = curPair,
            GroupSubject = gs
        };
        gs.ScheduleSlots.Add(slot);

        var available = new SortedSet<DomainValue>(
            domains.Select(d => new DomainValue { Date = d.Date, PairNumber = d.Pair }));

        return new SlotTracker
        {
            ScheduleSlot = slot,
            SeriesId = seriesId,
            IsFirstTrackerInSeries = true,
            IsAssigned = true,
            WeekShift = 1,
            AvailableDomains = available
        };
    }
}
