using AcaTime.Algorithm.Genetic.Diagnostics;
using AcaTime.Algorithm.Genetic.Models;
using AcaTime.Algorithm.Genetic.Models.Genetic;
using AcaTime.ScheduleCommon.Models.Calc;
using AcaTime.ScheduleCommon.Models.Constraints;
using AcaTime.ScriptModels;
using Xunit;

namespace AcaTime.Algorithm.Genetic.Tests;

public class OnlineSeriesMemoryTests
{
    private static readonly (long GsId, int SeriesId) KeyDead = (101L, 1);
    private static readonly (long GsId, int SeriesId) KeyActive = (102L, 1);
    private static readonly (long GsId, int SeriesId) KeyNeighbor = (103L, 2);

    [Fact]
    public void FlatZeroAndInfeasibleTrials_TriggerAggressiveCooldown_WithoutActivityBoost()
    {
        var mem = new OnlineSeriesMemory();

        mem.AdvanceStep();
        mem.RecordSeriesTrialOutcome(KeyDead, hadWin: false, hadNonZeroNonCliff: false, hadAnyFeasible: true, gainNorm: 0.0);
        Assert.Equal(1, mem.GetProbes(KeyDead));
        Assert.Equal(2, mem.GetFailStreak(KeyDead));
        Assert.Equal(0.0, mem.GetActivityScore(KeyDead));
        Assert.True(mem.IsCooledDown(KeyDead));

        // 16 steps = 8 * 2 failStreak cooldown -> steps 2..17 cooled, step 18 expired
        for (var i = 0; i < 16; i++)
        {
            Assert.True(mem.IsCooledDown(KeyDead));
            mem.AdvanceStep();
        }
        Assert.False(mem.IsCooledDown(KeyDead));

        // Second flat failure deepens FailStreak=4 -> cooldown 32 steps
        mem.RecordSeriesTrialOutcome(KeyDead, hadWin: false, hadNonZeroNonCliff: false, hadAnyFeasible: false, gainNorm: 0.0);
        Assert.Equal(2, mem.GetProbes(KeyDead));
        Assert.Equal(4, mem.GetFailStreak(KeyDead));
        Assert.True(mem.IsCooledDown(KeyDead));
        for (var i = 0; i < 31; i++)
            mem.AdvanceStep();
        Assert.True(mem.IsCooledDown(KeyDead));
        mem.AdvanceStep();
        Assert.False(mem.IsCooledDown(KeyDead));
    }

    [Fact]
    public void FiniteNegativeNonCliffDelta_MarksSeriesActive_WithShortCooldown()
    {
        var mem = new OnlineSeriesMemory();

        mem.AdvanceStep();
        mem.RecordSeriesTrialOutcome(KeyActive, hadWin: false, hadNonZeroNonCliff: true, hadAnyFeasible: true, gainNorm: 0.0);

        Assert.Equal(1, mem.GetProbes(KeyActive));
        Assert.Equal(1, mem.GetFailStreak(KeyActive));
        Assert.InRange(mem.GetActivityScore(KeyActive), 0.99, 1.01);
        Assert.True(mem.IsCooledDown(KeyActive));

        // Short 2-step cooldown (2 * FailStreak = 2) -> active after 2 AdvanceStep calls
        mem.AdvanceStep();
        Assert.True(mem.IsCooledDown(KeyActive));
        mem.AdvanceStep();
        Assert.False(mem.IsCooledDown(KeyActive));

        Assert.Contains("active=1", mem.TelemetrySummary());
    }

    [Fact]
    public void NotifyCommittedMove_WakesUpMovedSeriesAndNeighbors()
    {
        var mem = new OnlineSeriesMemory();

        mem.AdvanceStep();
        mem.RecordSeriesTrialOutcome(KeyDead, hadWin: false, hadNonZeroNonCliff: false, hadAnyFeasible: true, gainNorm: 0.0);
        mem.RecordSeriesTrialOutcome(KeyNeighbor, hadWin: false, hadNonZeroNonCliff: false, hadAnyFeasible: false, gainNorm: 0.0);
        Assert.True(mem.IsCooledDown(KeyDead));
        Assert.True(mem.IsCooledDown(KeyNeighbor));

        mem.NotifyCommittedMove(new[] { KeyDead, KeyNeighbor });

        Assert.False(mem.IsCooledDown(KeyDead));
        Assert.False(mem.IsCooledDown(KeyNeighbor));
        Assert.Equal(0, mem.GetFailStreak(KeyDead));
        Assert.Equal(0, mem.GetFailStreak(KeyNeighbor));
        Assert.True(mem.GetActivityScore(KeyDead) >= 0.5);
        Assert.Contains("wakeups=2", mem.TelemetrySummary());
    }

    [Fact]
    public void TryRoomAwareEvictChainMove_WithSeriesMemoryEnabled_RecordsProbesAndPreservesParent()
    {
        var mon = new DateTime(2026, 9, 7);
        var tue = new DateTime(2026, 9, 8);
        var wed = new DateTime(2026, 9, 9);

        var t1 = MakeSeriesTracker(1, 1, 10, [100], mon, 1, [(mon, 1), (tue, 2)]);
        var t2 = MakeSeriesTracker(2, 1, 10, [200], mon, 2, [(mon, 2), (wed, 1)]);
        var t3 = MakeSeriesTracker(3, 1, 20, [300], mon, 1, [(mon, 1), (wed, 2)]);

        var est = new ScheduleEstimation
        {
            Func = _ =>
            {
                var score = 0;
                if (t1.ScheduleSlot.Date.Date == tue) score += 200;
                if (t2.ScheduleSlot.Date.Date == tue) score -= 50;
                return score;
            }
        };

        var ind = BuildTestIndividual(new[] { t1, t2, t3 }, est);
        ind.currentEstimation = ind.Estimate();
        var mem = new OnlineSeriesMemory();

        var clone = ind.TryRoomAwareEvictChainMove(
            maxEvict: 8,
            attempts: 3,
            seriesMemory: mem);

        var summary = mem.TelemetrySummary();
        Assert.StartsWith("steps=1 ", summary);
        Assert.Contains("tracked=", summary);

        // Parent unchanged regardless of whether clone improved or stayed equal
        Assert.Equal(mon, t1.ScheduleSlot.Date);
        Assert.Equal(1, t1.ScheduleSlot.PairNumber);
        Assert.Equal(mon, t2.ScheduleSlot.Date);
        Assert.Equal(2, t2.ScheduleSlot.PairNumber);
        Assert.Equal(mon, t3.ScheduleSlot.Date);
        Assert.Equal(1, t3.ScheduleSlot.PairNumber);

        if (clone != null)
            Assert.True(clone.currentEstimation >= ind.currentEstimation);
    }

    private static SlotTracker MakeSeriesTracker(
        long gsId,
        int seriesId,
        long teacherId,
        long[] groupIds,
        DateTime curDate,
        int curPair,
        (DateTime Date, int Pair)[] domains)
    {
        var gs = new GroupSubjectDTO
        {
            Id = gsId,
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

        return new SlotTracker
        {
            ScheduleSlot = slot,
            SeriesId = seriesId,
            IsFirstTrackerInSeries = true,
            IsAssigned = true,
            WeekShift = 1,
            AvailableDomains = new SortedSet<DomainValue>(
                domains.Select(d => new DomainValue { Date = d.Date, PairNumber = d.Pair }))
        };
    }

    private static Individual BuildTestIndividual(SlotTracker[] trackers, ScheduleEstimation? scheduleEstimation)
    {
        var root = new FacultySeasonDTO
        {
            Id = 1,
            Name = "test-series-memory",
            BeginSeason = new DateTime(2026, 9, 7),
            EndSeason = new DateTime(2026, 9, 15),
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
            ["EvictChainTopologyHeuristic"] = "true",
            ["EvictChainSingleClone"] = "true",
            ["MoveJevJepaSeriesMemoryEnabled"] = "true",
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
            ScheduleEstimations = scheduleEstimation != null
                ? new List<ScheduleEstimation> { scheduleEstimation }
                : new(),
        };
        ind.Setup(root, null!, uf, parameters);
        return ind;
    }
}
