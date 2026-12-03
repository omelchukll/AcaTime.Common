using AcaTime.Algorithm.Genetic.Diagnostics;
using AcaTime.Algorithm.Genetic.Models;
using AcaTime.Algorithm.Genetic.Models.Genetic;
using AcaTime.ScheduleCommon.Models.Calc;
using AcaTime.ScheduleCommon.Models.Constraints;
using AcaTime.ScriptModels;
using Xunit;

namespace AcaTime.Algorithm.Genetic.Tests;

public class ClusterRuinAndMetaControllerTests
{
    private static readonly DateTime Mon = new(2026, 9, 7);
    private static readonly DateTime Tue = new(2026, 9, 8);

    [Fact]
    public void AlgorithmParams_ParsesClusterRuinAndMetaControllerDefaultsAndOverrides()
    {
        var defaults = new AlgorithmParams(new Dictionary<string, string>());
        Assert.Equal(3, defaults.ClusterRuinMinClasses);
        Assert.Equal(7, defaults.ClusterRuinMaxClasses);
        Assert.Equal(2, defaults.ClusterRuinAttempts);
        Assert.Equal(32, defaults.ClusterRuinCandCap);
        Assert.False(defaults.MetaControllerEnabled);
        Assert.Equal(0.96, defaults.MetaControllerGamma, precision: 6);
        Assert.Equal(0.35, defaults.MetaControllerBeta, precision: 6);
        Assert.Equal(0.50, defaults.MetaControllerCostAlpha, precision: 6);

        var overrides = new AlgorithmParams(new Dictionary<string, string>
        {
            ["ClusterRuinMinClasses"] = "4",
            ["ClusterRuinMaxClasses"] = "10",
            ["ClusterRuinAttempts"] = "5",
            ["ClusterRuinCandCap"] = "48",
            ["MetaControllerEnabled"] = "true",
            ["MetaControllerGamma"] = "0.92",
            ["MetaControllerBeta"] = "0.75",
            ["MetaControllerCostAlpha"] = "0.25",
        });
        Assert.Equal(4, overrides.ClusterRuinMinClasses);
        Assert.Equal(10, overrides.ClusterRuinMaxClasses);
        Assert.Equal(5, overrides.ClusterRuinAttempts);
        Assert.Equal(48, overrides.ClusterRuinCandCap);
        Assert.True(overrides.MetaControllerEnabled);
        Assert.Equal(0.92, overrides.MetaControllerGamma, precision: 6);
        Assert.Equal(0.75, overrides.MetaControllerBeta, precision: 6);
        Assert.Equal(0.25, overrides.MetaControllerCostAlpha, precision: 6);

        // Verify bounds clamping
        var clamped = new AlgorithmParams(new Dictionary<string, string>
        {
            ["ClusterRuinMinClasses"] = "1",
            ["ClusterRuinMaxClasses"] = "99",
            ["ClusterRuinAttempts"] = "0",
            ["ClusterRuinCandCap"] = "999",
            ["MetaControllerGamma"] = "0.10",
            ["MetaControllerBeta"] = "-1.0",
            ["MetaControllerCostAlpha"] = "5.0",
        });
        Assert.Equal(2, clamped.ClusterRuinMinClasses);
        Assert.Equal(16, clamped.ClusterRuinMaxClasses);
        Assert.Equal(1, clamped.ClusterRuinAttempts);
        Assert.Equal(128, clamped.ClusterRuinCandCap);
        Assert.Equal(0.80, clamped.MetaControllerGamma, precision: 6);
        Assert.Equal(0.0, clamped.MetaControllerBeta, precision: 6);
        Assert.Equal(1.0, clamped.MetaControllerCostAlpha, precision: 6);
    }

    [Fact]
    public void ContextualMetaController_CholeskySolvesLinearSystemExactly()
    {
        var a = new double[ContextualMetaController.Dim, ContextualMetaController.Dim];
        var xTrue = new double[] { 1.5, -0.75, 0.25, 2.0, -1.0, 0.5, 0.8, -0.3 };
        for (var i = 0; i < ContextualMetaController.Dim; i++)
        {
            for (var j = 0; j < ContextualMetaController.Dim; j++)
            {
                a[i, j] = i == j ? 4.5 + 0.1 * i : 0.2 / (1.0 + Math.Abs(i - j));
            }
        }
        var rhs = new double[ContextualMetaController.Dim];
        for (var i = 0; i < ContextualMetaController.Dim; i++)
        {
            for (var j = 0; j < ContextualMetaController.Dim; j++)
                rhs[i] += a[i, j] * xTrue[j];
        }

        var sol = ContextualMetaController.SolveCholesky(a, rhs);
        for (var i = 0; i < ContextualMetaController.Dim; i++)
            Assert.Equal(xTrue[i], sol[i], precision: 10);
    }

    [Fact]
    public void ContextualMetaController_AdaptsToRegimeShiftAndPrefersLowerComputeCost()
    {
        var actions = new List<MetaAction>
        {
            new(9, -1, 0, 0, "fast_local"),
            new(13, 0, 3, 7, "cluster_ruin"),
        };
        var ctrl = new ContextualMetaController(actions, gamma: 0.90, beta: 0.25, costAlpha: 0.50, reg: 2.0);
        var rng = new Random(42);

        // Regime 1: early state with many D0 exits -> arm 0 gives +200 in 4ms, arm 1 gives 0 in 36ms.
        for (var it = 0; it < 50; it++)
        {
            var x = ctrl.BuildContext(elapsedFrac: 0.1, stagnation: 0, bestStagnation: 0, d0Frac: 0.85, d2Frac: 0.05);
            var arm = ctrl.SelectAction(x, it, 0, rng);
            var delta = arm == 0 ? 200 : 0;
            var ms = arm == 0 ? 4L : 36L;
            ctrl.Update(arm, x, delta, ms, neutralChanged: false);
        }

        var earlyCtx = ctrl.BuildContext(0.15, 0, 0, d0Frac: 0.85, d2Frac: 0.05);
        Assert.Equal(0, ctrl.SelectAction(earlyCtx, 50, 0, rng));

        // Regime 2: late plateau with locked cliques -> arm 0 gives 0 in 4ms, arm 1 gives +400 in 25ms.
        // Starvation guard (>40 iters) + contextual generalization lets controller switch smoothly.
        var lateSelectionsOn1 = 0;
        for (var it = 51; it < 160; it++)
        {
            var x = ctrl.BuildContext(elapsedFrac: 0.8, stagnation: 30, bestStagnation: 30, d0Frac: 0.05, d2Frac: 0.85);
            var arm = ctrl.SelectAction(x, it, 30, rng);
            if (it >= 130 && arm == 1)
                lateSelectionsOn1++;
            var delta = arm == 1 ? 400 : 0;
            var ms = arm == 0 ? 4L : 25L;
            ctrl.Update(arm, x, delta, ms, neutralChanged: false);
        }
        Assert.True(lateSelectionsOn1 >= 20, $"Expected controller to shift to arm 1 in Regime 2, got {lateSelectionsOn1}/30");

        // Compute-cost awareness check: equal delta (+200), fast 4ms arm gets higher intercept theta[0] than 64ms arm.
        var costCtrl = new ContextualMetaController(actions, gamma: 0.96, beta: 0.0, costAlpha: 0.50, reg: 1.0);
        var xConst = costCtrl.BuildContext(0.5, 5, 5, 0.5, 0.2);
        for (var k = 0; k < 10; k++)
        {
            costCtrl.Update(0, xConst, deltaScore: 200, opMs: 4L, neutralChanged: false);
            costCtrl.Update(1, xConst, deltaScore: 200, opMs: 64L, neutralChanged: false);
        }
        Assert.True(costCtrl.GetThetaCopy(0)[0] > costCtrl.GetThetaCopy(1)[0] * 2.5);
    }

    [Fact]
    public void TryClusterRuinRepair_SolvesCoupled3CycleAndPreservesOriginalRollback()
    {
        // 3 classes sharing Teacher 5 on Mon with cyclic domains:
        //   S1 @ (Mon,1), valid={(Mon,1),(Mon,2)}
        //   S2 @ (Mon,2), valid={(Mon,2),(Mon,3)}
        //   S3 @ (Mon,3), valid={(Mon,3),(Mon,1)}
        // Every D0=0 and NO pairwise 2-cycle exists. Only simultaneous 3-class ruin unlocks
        // S1->(Mon,2), S2->(Mon,3), S3->(Mon,1) achieving score = +1000.
        var s1 = MakeTracker(gsId: 1, seriesId: 1, disciplineId: 10, teacherId: 5, groupIds: [101],
            curDate: Mon, curPair: 1, domains: [(Mon, 1), (Mon, 2)]);
        var s2 = MakeTracker(gsId: 2, seriesId: 2, disciplineId: 10, teacherId: 5, groupIds: [102],
            curDate: Mon, curPair: 2, domains: [(Mon, 2), (Mon, 3)]);
        var s3 = MakeTracker(gsId: 3, seriesId: 3, disciplineId: 10, teacherId: 5, groupIds: [103],
            curDate: Mon, curPair: 3, domains: [(Mon, 3), (Mon, 1)]);

        var ind = BuildTestIndividual([s1, s2, s3], fs =>
        {
            var slots = fs.GroupSubjects.SelectMany(g => g.ScheduleSlots).ToDictionary(s => s.GroupSubject.Id);
            if (slots[1].PairNumber == 2 && slots[2].PairNumber == 3 && slots[3].PairNumber == 1)
                return 1000;
            return 0;
        });

        Assert.Equal(0, ind.Estimate());
        ind.currentEstimation = 0;

        var (d0Frac, d2Frac) = ind.SampleTopologyContext(sampleCount: 8);
        Assert.InRange(d0Frac, 0.0, 1.0);
        Assert.InRange(d2Frac, 0.0, 1.0);
        Assert.Equal(0.0, d0Frac, precision: 6); // All 3 have zero blocker-free domains

        var res = ind.TryClusterRuinRepair(
            minClasses: 3,
            maxClasses: 3,
            attempts: 6,
            candCap: 16,
            familyOverride: 2);

        Assert.NotNull(res);
        Assert.NotSame(ind, res);
        Assert.Equal(1000, res!.currentEstimation);

        // Clone must hold the valid rotated 3-cycle assignment
        var r1 = res.Slots.Values.Single(t => t.SeriesId == 1);
        var r2 = res.Slots.Values.Single(t => t.SeriesId == 2);
        var r3 = res.Slots.Values.Single(t => t.SeriesId == 3);
        Assert.True(r1.IsAssigned && r2.IsAssigned && r3.IsAssigned);
        Assert.Equal(2, r1.ScheduleSlot.PairNumber);
        Assert.Equal(3, r2.ScheduleSlot.PairNumber);
        Assert.Equal(1, r3.ScheduleSlot.PairNumber);

        // Original individual must remain strictly unmodified (exact rollback)
        Assert.Equal(0, ind.currentEstimation);
        Assert.Equal(0, ind.Estimate());
        Assert.Equal(1, s1.ScheduleSlot.PairNumber);
        Assert.Equal(2, s2.ScheduleSlot.PairNumber);
        Assert.Equal(3, s3.ScheduleSlot.PairNumber);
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
