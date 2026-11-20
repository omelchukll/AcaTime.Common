using AcaTime.Algorithm.Genetic.Diagnostics;
using AcaTime.Algorithm.Genetic.Models;
using AcaTime.Algorithm.Genetic.Models.Genetic;
using AcaTime.ScheduleCommon.Models.Calc;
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
