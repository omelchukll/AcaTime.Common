using AcaTime.Algorithm.Genetic.Diagnostics;
using AcaTime.Algorithm.Genetic.Models;
using AcaTime.Algorithm.Genetic.Models.Genetic;
using AcaTime.ScheduleCommon.Models.Calc;
using AcaTime.ScheduleCommon.Models.Constraints;
using AcaTime.ScriptModels;
using Xunit;

namespace AcaTime.Algorithm.Genetic.Tests;

public class ConflictTopologyTests
{
    private static readonly DateTime Mon = new(2026, 9, 7);
    private static readonly DateTime Tue = new(2026, 9, 8);

    [Fact]
    public void BuildSeriesStates_ComputesD0D1D2AndOpenAugmentingPaths()
    {
        // Setup 4 series:
        // - S1 (Teacher 1, Group 10) at (Mon, Pair 1).
        //   Alternative domains:
        //     (Mon, Pair 2) -> blocked ONLY by S2 (1 blocker), and S2 has a free slot at (Tue, Pair 3) => D1 ejectable!
        //     (Mon, Pair 3) -> blocked by S3 (Teacher 1) AND S4 (Group 10) => 2 blockers => D>=2!
        //     (Tue, Pair 1) -> free (0 blockers) => D0!
        var s1 = MakeTracker(gsId: 1, seriesId: 1, teacherId: 1, groupIds: [10],
            curDate: Mon, curPair: 1,
            domains: [(Mon, 1), (Mon, 2), (Mon, 3), (Tue, 1)]);

        var s2 = MakeTracker(gsId: 2, seriesId: 2, teacherId: 1, groupIds: [20],
            curDate: Mon, curPair: 2,
            domains: [(Mon, 2), (Tue, 3)]); // (Tue, 3) is completely free -> D0(S2) = 1

        var s3 = MakeTracker(gsId: 3, seriesId: 3, teacherId: 1, groupIds: [30],
            curDate: Mon, curPair: 3,
            domains: [(Mon, 3)]);

        var s4 = MakeTracker(gsId: 4, seriesId: 4, teacherId: 2, groupIds: [10],
            curDate: Mon, curPair: 3,
            domains: [(Mon, 3)]);

        var individual = new Individual
        {
            Slots = new Dictionary<IScheduleSlot, SlotTracker>
            {
                [s1.ScheduleSlot] = s1,
                [s2.ScheduleSlot] = s2,
                [s3.ScheduleSlot] = s3,
                [s4.ScheduleSlot] = s4,
            }
        };

        var states = ConflictTopologyAnalyzer.BuildSeriesStates(individual)
            .ToDictionary(x => x.SeriesKey);

        var st1 = states["1:1"];
        Assert.Equal(1, st1.FreeDomainCount);          // (Tue, 1)
        Assert.Equal(1, st1.SingleBlockerDomainCount); // (Mon, 2) blocked by S2
        Assert.Equal(1, st1.EjectableDomainCount);     // S2 has D0(S2)=1 > 0
        Assert.Equal(1, st1.MultiBlockerDomainCount);  // (Mon, 3) blocked by S3 and S4
        Assert.Equal(3, st1.UniqueBlockerCount);       // S2, S3, S4
        Assert.Equal(3, st1.SameDayPeerCount);         // S2, S3, S4 all on Mon
        Assert.Equal(0, st1.MinBlockers);
        Assert.Contains("2:2", st1.SingleBlockerSeriesKeys);
    }

    [Fact]
    public void BuildSeriesStates_DetectsClosedTwoCycleSwapWhenBothHaveZeroFreeDomains()
    {
        // S1 at (Mon, 1) wants (Mon, 2); S2 at (Mon, 2) wants (Mon, 1).
        // Neither has a 0-blocker free domain (D0 = 0 for both),
        // but they form a valid closed 2-cycle swap (D1 = 1 for both).
        var s1 = MakeTracker(gsId: 10, seriesId: 1, teacherId: 5, groupIds: [100],
            curDate: Mon, curPair: 1,
            domains: [(Mon, 1), (Mon, 2)]);

        var s2 = MakeTracker(gsId: 20, seriesId: 2, teacherId: 5, groupIds: [200],
            curDate: Mon, curPair: 2,
            domains: [(Mon, 2), (Mon, 1)]);

        var individual = new Individual
        {
            Slots = new Dictionary<IScheduleSlot, SlotTracker>
            {
                [s1.ScheduleSlot] = s1,
                [s2.ScheduleSlot] = s2,
            }
        };

        var states = ConflictTopologyAnalyzer.BuildSeriesStates(individual)
            .ToDictionary(x => x.SeriesKey);

        Assert.Equal(0, states["10:1"].FreeDomainCount);
        Assert.Equal(1, states["10:1"].SingleBlockerDomainCount);
        Assert.Equal(1, states["10:1"].EjectableDomainCount);

        Assert.Equal(0, states["20:2"].FreeDomainCount);
        Assert.Equal(1, states["20:2"].SingleBlockerDomainCount);
        Assert.Equal(1, states["20:2"].EjectableDomainCount);
    }

    [Fact]
    public void BuildSeriesStates_DetectsItcHardClusterSameDateBlockerAcrossDifferentPairs()
    {
        // On ITC2019, classes have synthetic own# groups (2_000_000+) and shared
        // hard-cluster groups (3_000_000+, cluSA#/cluNO#), and overlapping classes on
        // the same date often have different start PairNumbers.
        var s1 = MakeTracker(gsId: 101, seriesId: 1, teacherId: 900101,
            groupIds: [2_000_101, 3_000_005],
            curDate: Mon, curPair: 2,
            domains: [(Mon, 2), (Tue, 4)]);

        var s2 = MakeTracker(gsId: 102, seriesId: 2, teacherId: 900102,
            groupIds: [2_000_102, 3_000_005],
            curDate: Tue, curPair: 7, // different PairNumber on Tue, same hard cluster 3_000_005
            domains: [(Tue, 7), (Mon, 9)]);

        var individual = new Individual
        {
            Slots = new Dictionary<IScheduleSlot, SlotTracker>
            {
                [s1.ScheduleSlot] = s1,
                [s2.ScheduleSlot] = s2,
            }
        };

        var states = ConflictTopologyAnalyzer.BuildSeriesStates(individual)
            .ToDictionary(x => x.SeriesKey);

        // S1's alternative domain (Tue, 4) is blocked on Tue by S2 via hard cluster 3_000_005
        Assert.Equal(0, states["101:1"].FreeDomainCount);
        Assert.Equal(1, states["101:1"].SingleBlockerDomainCount);
        Assert.Equal(1, states["101:1"].EjectableDomainCount); // 2-cycle swap Mon <-> Tue
    }

    [Fact]
    public void LocalConflictQueries_MatchesConflictTopologyAnalyzer_OpenTwoHopClosedSwapAndItcCluster()
    {
        // 1) Open 2-hop fixture (same topology as BuildSeriesStates_ComputesD0D1D2AndOpenAugmentingPaths)
        var s1 = MakeTracker(gsId: 1, seriesId: 1, teacherId: 1, groupIds: [10],
            curDate: Mon, curPair: 1,
            domains: [(Mon, 1), (Mon, 2), (Mon, 3), (Tue, 1)]);
        var s2 = MakeTracker(gsId: 2, seriesId: 2, teacherId: 1, groupIds: [20],
            curDate: Mon, curPair: 2,
            domains: [(Mon, 2), (Tue, 3)]);
        var s3 = MakeTracker(gsId: 3, seriesId: 3, teacherId: 1, groupIds: [30],
            curDate: Mon, curPair: 3,
            domains: [(Mon, 3)]);
        var s4 = MakeTracker(gsId: 4, seriesId: 4, teacherId: 2, groupIds: [10],
            curDate: Mon, curPair: 3,
            domains: [(Mon, 3)]);
        var openInd = BuildFullIndividual([s1, s2, s3, s4], heuristic: true);

        var blockers = new List<SlotTracker>();
        LocalConflictQueries.FindBlockersForDomain(openInd, s1, new DomainValue { Date = Tue, PairNumber = 1 }, 8, blockers);
        Assert.Empty(blockers);
        Assert.True(LocalConflictQueries.HasZeroBlockers(openInd, s1, new DomainValue { Date = Tue, PairNumber = 1 }));

        LocalConflictQueries.FindBlockersForDomain(openInd, s1, new DomainValue { Date = Mon, PairNumber = 2 }, 8, blockers);
        Assert.Single(blockers);
        Assert.Same(s2, blockers[0]);
        Assert.True(LocalConflictQueries.HasTwoHopEscape(openInd, s1, new DomainValue { Date = Mon, PairNumber = 2 }, s2));

        LocalConflictQueries.FindBlockersForDomain(openInd, s1, new DomainValue { Date = Mon, PairNumber = 3 }, 8, blockers);
        Assert.Equal(2, blockers.Count);

        // 2) Closed 2-cycle swap fixture
        var c1 = MakeTracker(gsId: 10, seriesId: 1, teacherId: 5, groupIds: [100],
            curDate: Mon, curPair: 1, domains: [(Mon, 1), (Mon, 2)]);
        var c2 = MakeTracker(gsId: 20, seriesId: 2, teacherId: 5, groupIds: [200],
            curDate: Mon, curPair: 2, domains: [(Mon, 2), (Mon, 1)]);
        var swapInd = BuildFullIndividual([c1, c2], heuristic: true);

        LocalConflictQueries.FindBlockersForDomain(swapInd, c1, new DomainValue { Date = Mon, PairNumber = 2 }, 8, blockers);
        Assert.Single(blockers);
        Assert.Same(c2, blockers[0]);
        Assert.True(LocalConflictQueries.HasTwoHopEscape(swapInd, c1, new DomainValue { Date = Mon, PairNumber = 2 }, c2));

        // 3) ITC hard cluster fixture across different PairNumbers on the same date
        var i1 = MakeTracker(gsId: 101, seriesId: 1, teacherId: 900101,
            groupIds: [2_000_101, 3_000_005], curDate: Mon, curPair: 2, domains: [(Mon, 2), (Tue, 4)]);
        var i2 = MakeTracker(gsId: 102, seriesId: 2, teacherId: 900102,
            groupIds: [2_000_102, 3_000_005], curDate: Tue, curPair: 7, domains: [(Tue, 7), (Mon, 9)]);
        var itcInd = BuildFullIndividual([i1, i2], heuristic: true);

        LocalConflictQueries.FindBlockersForDomain(itcInd, i1, new DomainValue { Date = Tue, PairNumber = 4 }, 8, blockers);
        Assert.Single(blockers);
        Assert.Same(i2, blockers[0]);
        Assert.True(LocalConflictQueries.HasTwoHopEscape(itcInd, i1, new DomainValue { Date = Tue, PairNumber = 4 }, i2));
    }

    [Fact]
    public void TryEvictChainMoveHeuristic_LeavesParentUnmodifiedOnMissAndOnSuccess()
    {
        // Miss case: s1 has only 1 domain (no alternative moves) -> returns null without mutating parent
        var miss1 = MakeTracker(gsId: 1, seriesId: 1, teacherId: 1, groupIds: [10],
            curDate: Mon, curPair: 1, domains: [(Mon, 1)]);
        var missInd = BuildFullIndividual([miss1], heuristic: true);
        missInd.currentEstimation = 123;

        var missResult = missInd.TryEvictChainMove(maxEvict: 8, targetSeriesId: 1);
        Assert.Null(missResult);
        Assert.Equal(123, missInd.currentEstimation);
        Assert.True(miss1.IsAssigned);
        Assert.Equal(Mon, miss1.ScheduleSlot.Date);
        Assert.Equal(1, miss1.ScheduleSlot.PairNumber);

        // Success case: closed 2-cycle swap -> returns valid clone with swap applied, parent untouched
        var c1 = MakeTracker(gsId: 10, seriesId: 1, teacherId: 5, groupIds: [100],
            curDate: Mon, curPair: 1, domains: [(Mon, 1), (Mon, 2)]);
        var c2 = MakeTracker(gsId: 20, seriesId: 2, teacherId: 5, groupIds: [200],
            curDate: Mon, curPair: 2, domains: [(Mon, 2), (Mon, 1)]);
        var ind = BuildFullIndividual([c1, c2], heuristic: true);
        ind.currentEstimation = 0;

        var res = ind.TryEvictChainMove(maxEvict: 8, targetSeriesId: 1);
        Assert.NotNull(res);
        Assert.NotSame(ind, res);

        // Parent must be completely untouched
        Assert.Equal(0, ind.currentEstimation);
        Assert.True(c1.IsAssigned);
        Assert.True(c2.IsAssigned);
        Assert.Equal(Mon, c1.ScheduleSlot.Date);
        Assert.Equal(1, c1.ScheduleSlot.PairNumber);
        Assert.Equal(Mon, c2.ScheduleSlot.Date);
        Assert.Equal(2, c2.ScheduleSlot.PairNumber);

        // Clone must reflect the 2-cycle swap
        var r1 = res!.Slots.Values.Single(t => t.SeriesId == 1);
        var r2 = res.Slots.Values.Single(t => t.SeriesId == 2);
        Assert.True(r1.IsAssigned);
        Assert.True(r2.IsAssigned);
        Assert.Equal(2, r1.ScheduleSlot.PairNumber);
        Assert.Equal(1, r2.ScheduleSlot.PairNumber);
    }

    private static Individual BuildFullIndividual(SlotTracker[] trackers, bool heuristic)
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
            ["EvictChainTopologyHeuristic"] = heuristic ? "true" : "false"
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
            ScheduleEstimations = new(),
        };
        ind.Setup(root, null!, uf, parameters);
        return ind;
    }

    private static SlotTracker MakeTracker(
        long gsId, int seriesId, long teacherId, long[] groupIds,
        DateTime curDate, int curPair, (DateTime Date, int Pair)[] domains)
    {
        var gs = new GroupSubjectDTO
        {
            Id = gsId,
            Teacher = new TeacherDTO { Id = teacherId },
            Groups = groupIds.Select(id => new StudentLessonGroupDTO
            {
                Id = id,
                Name = id >= 3_000_000 ? $"cluSA#{id}" : id >= 2_000_000 ? $"own#{id}" : $"G{id}"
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
