using AcaTime.Algorithm.Genetic.Diagnostics;
using AcaTime.Algorithm.Genetic.Models;
using AcaTime.Algorithm.Genetic.Models.Genetic;
using AcaTime.ScheduleCommon.Models.Calc;
using AcaTime.ScheduleCommon.Models.Constraints;
using AcaTime.ScriptModels;
using Xunit;

namespace AcaTime.Algorithm.Genetic.Tests;

public class BarrierAndLatentNavigatorTests
{
    private static readonly DateTime Mon = new(2026, 9, 7);
    private static readonly DateTime Tue = new(2026, 9, 8);
    private static readonly DateTime Wed = new(2026, 9, 9);

    [Fact]
    public void AlgorithmParams_ParsesBarrierCbsAndCohortDefaultsAndOverrides()
    {
        var defaults = new AlgorithmParams(new Dictionary<string, string>());
        Assert.Equal("", defaults.BarrierAcceptanceMode);
        Assert.Equal(50, defaults.BarrierHistoryLength);
        Assert.Equal(20, defaults.BarrierStagnationTrigger);
        Assert.Equal(120, defaults.BarrierEscapeHorizon);
        Assert.Equal(0, defaults.BarrierMaxDrop);
        Assert.Equal(3.0, defaults.BarrierDropScale, precision: 6);
        Assert.Equal(0.02, defaults.BarrierGdRiseRate, precision: 6);
        Assert.False(defaults.ConflictMemoryEnabled);
        Assert.Equal(0.985, defaults.ConflictMemoryDecay, precision: 6);
        Assert.False(defaults.ClusterRuinCohortEnabled);
        Assert.Equal(16, defaults.ClusterRuinCohortMaxClasses);
        Assert.Equal(0.50, defaults.LatentBarrierWeight, precision: 6);

        var overrides = new AlgorithmParams(new Dictionary<string, string>
        {
            ["BarrierAcceptanceMode"] = "  GD_LAHC ",
            ["BarrierHistoryLength"] = "80",
            ["BarrierStagnationTrigger"] = "15",
            ["BarrierEscapeHorizon"] = "200",
            ["BarrierMaxDrop"] = "500",
            ["BarrierDropScale"] = "4.5",
            ["BarrierGdRiseRate"] = "0.05",
            ["ConflictMemoryEnabled"] = "true",
            ["ConflictMemoryDecay"] = "0.95",
            ["ClusterRuinCohortEnabled"] = "true",
            ["ClusterRuinCohortMaxClasses"] = "20",
            ["LatentBarrierWeight"] = "1.25",
        });
        Assert.Equal("gd_lahc", overrides.BarrierAcceptanceMode);
        Assert.Equal(80, overrides.BarrierHistoryLength);
        Assert.Equal(15, overrides.BarrierStagnationTrigger);
        Assert.Equal(200, overrides.BarrierEscapeHorizon);
        Assert.Equal(500, overrides.BarrierMaxDrop);
        Assert.Equal(4.5, overrides.BarrierDropScale, precision: 6);
        Assert.Equal(0.05, overrides.BarrierGdRiseRate, precision: 6);
        Assert.True(overrides.ConflictMemoryEnabled);
        Assert.Equal(0.95, overrides.ConflictMemoryDecay, precision: 6);
        Assert.True(overrides.ClusterRuinCohortEnabled);
        Assert.Equal(20, overrides.ClusterRuinCohortMaxClasses);
        Assert.Equal(1.25, overrides.LatentBarrierWeight, precision: 6);

        var clamped = new AlgorithmParams(new Dictionary<string, string>
        {
            ["BarrierHistoryLength"] = "1",
            ["BarrierStagnationTrigger"] = "0",
            ["BarrierEscapeHorizon"] = "9999",
            ["BarrierMaxDrop"] = "-10",
            ["BarrierDropScale"] = "100.0",
            ["BarrierGdRiseRate"] = "0.0",
            ["ConflictMemoryDecay"] = "0.10",
            ["ClusterRuinCohortMaxClasses"] = "99",
            ["LatentBarrierWeight"] = "-2.0",
        });
        Assert.Equal(5, clamped.BarrierHistoryLength);
        Assert.Equal(1, clamped.BarrierStagnationTrigger);
        Assert.Equal(2000, clamped.BarrierEscapeHorizon);
        Assert.Equal(0, clamped.BarrierMaxDrop);
        Assert.Equal(20.0, clamped.BarrierDropScale, precision: 6);
        Assert.Equal(0.001, clamped.BarrierGdRiseRate, precision: 6);
        Assert.Equal(0.80, clamped.ConflictMemoryDecay, precision: 6);
        Assert.Equal(24, clamped.ClusterRuinCohortMaxClasses);
        Assert.Equal(0.0, clamped.LatentBarrierWeight, precision: 6);
    }

    [Fact]
    public void ConflictMemory_RecordsDecaysAndCoolsDownImprovedClasses()
    {
        var cbs = new ConflictMemory(decay: 0.85);
        cbs.RecordBlock(blockerGsId: 10, Mon, blockerPair: 2, targetGsId: 20, weight: 2.0);
        Assert.Equal(1, cbs.TotalEvents);
        Assert.Equal(2.0, cbs.GetClassHeat(10), precision: 6);
        Assert.Equal(2.0, cbs.GetAssignmentHeat(10, Mon, 2), precision: 6);
        Assert.Equal(0.0, cbs.GetAssignmentHeat(10, Tue, 2), precision: 6);
        Assert.Equal(0.7, cbs.GetClassHeat(20), precision: 6);

        cbs.RecordImprovement(10);
        Assert.Equal(1.0, cbs.GetClassHeat(10), precision: 6);

        cbs.MaybeDecay(iteration: 50, every: 50);
        Assert.Equal(0.85, cbs.GetClassHeat(10), precision: 6);
        Assert.Equal(1.70, cbs.GetAssignmentHeat(10, Mon, 2), precision: 6);

        for (var step = 100; step <= 6000; step += 50)
            cbs.MaybeDecay(step, every: 50);

        Assert.Equal(0, cbs.TrackedClasses);
        Assert.Equal(0, cbs.TrackedAssignments);
    }

    [Fact]
    public void NonMonotoneAcceptance_CrossesBarrierConsumesDelayedCreditAndRollsBack()
    {
        var acc = new NonMonotoneAcceptance(
            mode: "gd_lahc",
            historyLength: 10,
            stagnationTrigger: 5,
            escapeHorizon: 10,
            explicitMaxDrop: 0,
            dropScale: 2.0,
            gdRiseRate: 0.05);
        acc.Initialize(10000);
        acc.ObserveDelta(100);
        Assert.True(acc.ComputeMaxDrop(10000, stagnation: 5) >= 150);

        // Before stagnation trigger in GD_LAHC at initial floor, worse candidates are rejected.
        Assert.False(acc.ShouldAccept(9850, currentScore: 10000, bestScore: 10000, stagnation: 2, out _));

        // After stagnation trigger, GD reheats and allows temporary deterioration within the drop bound.
        Assert.True(acc.ShouldAccept(9850, currentScore: 10000, bestScore: 10000, stagnation: 6, out var viaBarrier));
        Assert.True(viaBarrier);
        Assert.Equal(1, acc.BarrierAccepts);
        Assert.True(acc.Reheats >= 1);

        var ctx = new double[] { 1, 0.5, 0.5, 0.5, 0.1, 0.1, 0.2, 0.4 };
        acc.RecordEscapeOrigin(armIdx: 3, ctx, opMs: 12);

        // Next step beats global best: completes excursion as a win and surfaces delayed credit.
        acc.OnStepCompleted(newCurrentScore: 10120, bestScore: 10120, beatGlobalBest: true, out var rollback1);
        Assert.False(rollback1);
        Assert.Equal(1, acc.ExcursionWins);
        Assert.False(acc.InExcursion);
        Assert.True(acc.TryConsumeDelayedCredit(out var escArm, out var escCtx, out var escMs));
        Assert.Equal(3, escArm);
        Assert.NotNull(escCtx);
        Assert.Equal(12, escMs);

        // Start a fruitless excursion that exhausts escapeHorizon (10 steps) -> rolls back to best.
        Assert.True(acc.ShouldAccept(9980, currentScore: 10120, bestScore: 10120, stagnation: 10, out var viaBarrier2));
        Assert.True(viaBarrier2);
        for (var s = 0; s < 9; s++)
        {
            acc.OnStepCompleted(9980, bestScore: 10120, beatGlobalBest: false, out var rb);
            Assert.False(rb);
        }
        acc.OnStepCompleted(9990, bestScore: 10120, beatGlobalBest: false, out var rbFinal);
        Assert.True(rbFinal);
        Assert.Equal(1, acc.ExcursionRollbacks);
        Assert.False(acc.InExcursion);
    }

    [Fact]
    public void ContextualMetaController_StretchesDryArmStarvationAndAppliesDelayedCredit()
    {
        var actions = new List<MetaAction>
        {
            new(12, -1, 0, 0, "room_evict"),
            new(13, 0, 3, 7, "ruin_blk"),
        };
        var ctrl = new ContextualMetaController(actions, gamma: 0.96, beta: 0.10, costAlpha: 0.50, reg: 2.0);
        var rng = new Random(7);
        var x = ctrl.BuildContext(0.5, stagnation: 10, bestStagnation: 10, d0Frac: 0.2, d2Frac: 0.5);

        // Make arm 0 productive and force 45 dry attempts on arm 1 so its adaptive guard exceeds 40.
        for (var i = 0; i < 45; i++)
        {
            ctrl.Update(0, x, deltaScore: 200, opMs: 10, neutralChanged: false);
            ctrl.Update(1, x, deltaScore: 0, opMs: 10, neutralChanged: false);
        }
        var thetaBefore = ctrl.GetThetaCopy(1)[0];

        // Simulate arm 1 last selected 50 iterations ago: old fixed guard (>40) would force arm 1,
        // adaptive guard (>=40 + 2*45 = 130) lets productive arm 0 keep running until it matures.
        Assert.Equal(0, ctrl.SelectAction(x, iteration: 0, stagnation: 0, rng));
        // Advance arm 0's lastChosenIter near 100 while arm 1 stays untouched since early warm-up:
        for (var iter = 1; iter <= 50; iter++)
            Assert.Equal(0, ctrl.SelectAction(x, iter, stagnation: 0, rng));

        ctrl.ApplyDelayedCredit(armIdx: 1, x, bonusDeltaScore: 1000, opMs: 10);
        var stats1 = ctrl.GetArmStats(1);
        Assert.Equal(1, stats1.Wins);
        Assert.True(ctrl.GetThetaCopy(1)[0] > thetaBefore);
    }

    [Fact]
    public void TryClusterRuinRepair_DisciplineCohortAlignsSplitGroupAtomically()
    {
        // 6 classes in Discipline 42, split 3 on Mon and 3 on Tue.
        // Any 1-class or 2-class move gives a 4+2 or 5+1 split (-200 penalty),
        // while aligning all 6 onto a single DayOfWeek yields +1000.
        var trackers = new[]
        {
            MakeTracker(1, 1, disciplineId: 42, teacherId: 101, [1001], Mon, 1, [(Mon, 1), (Tue, 2), (Wed, 3)]),
            MakeTracker(2, 2, disciplineId: 42, teacherId: 102, [1002], Mon, 1, [(Mon, 1), (Tue, 2), (Wed, 3)]),
            MakeTracker(3, 3, disciplineId: 42, teacherId: 103, [1003], Mon, 1, [(Mon, 1), (Tue, 2), (Wed, 3)]),
            MakeTracker(4, 4, disciplineId: 42, teacherId: 104, [1004], Tue, 2, [(Mon, 1), (Tue, 2), (Wed, 3)]),
            MakeTracker(5, 5, disciplineId: 42, teacherId: 105, [1005], Tue, 2, [(Mon, 1), (Tue, 2), (Wed, 3)]),
            MakeTracker(6, 6, disciplineId: 42, teacherId: 106, [1006], Tue, 2, [(Mon, 1), (Tue, 2), (Wed, 3)]),
        };

        var ind = BuildTestIndividual(trackers, fs =>
        {
            var counts = new Dictionary<DayOfWeek, int>();
            foreach (var s in fs.GroupSubjects.SelectMany(g => g.ScheduleSlots))
            {
                counts.TryGetValue(s.Date.DayOfWeek, out var c);
                counts[s.Date.DayOfWeek] = c + 1;
            }
            var maxCount = counts.Values.Max();
            if (maxCount == 6)
                return 1000;
            return maxCount == 3 ? 0 : -200;
        });

        Assert.Equal(0, ind.Estimate());
        ind.currentEstimation = 0;

        var res = ind.TryClusterRuinRepair(
            minClasses: 6,
            maxClasses: 8,
            attempts: 2,
            candCap: 16,
            familyOverride: 4);

        Assert.NotNull(res);
        Assert.Equal(1000, res!.currentEstimation);
        var distinctDays = res.Slots.Values.Select(t => t.ScheduleSlot.Date.DayOfWeek).Distinct().Count();
        Assert.Equal(1, distinctDays);

        // Source remains untouched.
        Assert.Equal(0, ind.Estimate());
    }

    [Fact]
    public void TryClusterRuinRepair_AcceptsBarrierMoveBelowBeforeWhenFloorAllows()
    {
        var trackers = new[]
        {
            MakeTracker(1, 1, disciplineId: 7, teacherId: 201, [2001], Mon, 1, [(Mon, 1), (Mon, 2)]),
            MakeTracker(2, 2, disciplineId: 7, teacherId: 202, [2002], Mon, 1, [(Mon, 1), (Mon, 2)]),
        };

        var ind = BuildTestIndividual(trackers, fs =>
        {
            var pair1Count = fs.GroupSubjects.SelectMany(g => g.ScheduleSlots).Count(s => s.PairNumber == 1);
            return pair1Count == 2 ? 1000 : 850;
        });

        Assert.Equal(1000, ind.Estimate());
        ind.currentEstimation = 1000;

        // Strict monotone floor rejects moves scoring 850.
        var strictRes = ind.TryClusterRuinRepair(
            minClasses: 2,
            maxClasses: 2,
            attempts: 2,
            candCap: 8,
            familyOverride: 2,
            acceptFloor: 1000);
        Assert.Null(strictRes);

        // Barrier floor 800 accepts the non-improving 850 move while preserving original state at 1000.
        var barrierRes = ind.TryClusterRuinRepair(
            minClasses: 2,
            maxClasses: 2,
            attempts: 2,
            candCap: 8,
            familyOverride: 2,
            acceptFloor: 800);
        Assert.NotNull(barrierRes);
        Assert.Equal(850, barrierRes!.currentEstimation);
        Assert.Equal(1000, ind.Estimate());
    }

    private static Individual BuildTestIndividual(
        SlotTracker[] trackers,
        Func<IFacultySeason, int> estimator)
    {
        var root = new FacultySeasonDTO
        {
            Id = 1,
            Name = "test",
            BeginSeason = Mon,
            EndSeason = Tue.AddDays(7),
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

        var parameters = new AlgorithmParams(new Dictionary<string, string>
        {
            ["ExtraItcOperators"] = "5",
            ["MetaControllerEnabled"] = "true",
            ["ClusterRuinCohortEnabled"] = "true",
            ["BarrierAcceptanceMode"] = "gd_lahc",
            ["ConflictMemoryEnabled"] = "true",
        });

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
            Groups = groupIds.Select(id => new StudentLessonGroupDTO
            {
                Id = id,
                Name = $"G{id}"
            }).ToList(),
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
