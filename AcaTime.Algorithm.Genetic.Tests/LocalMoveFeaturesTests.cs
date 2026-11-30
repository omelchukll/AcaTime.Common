using System.Text.Json;
using AcaTime.Algorithm.Genetic.Diagnostics;
using AcaTime.Algorithm.Genetic.Models;
using AcaTime.Algorithm.Genetic.Models.Genetic;
using AcaTime.ScheduleCommon.Models.Calc;
using AcaTime.ScheduleCommon.Models.Constraints;
using AcaTime.ScriptModels;
using Xunit;

namespace AcaTime.Algorithm.Genetic.Tests;

public class LocalMoveFeaturesTests
{
    private static readonly DateTime Mon = new(2026, 9, 7);
    private static readonly DateTime Tue = new(2026, 9, 8);

    [Fact]
    public void LocalMoveFeatures_DimensionsFinitenessAndPhysicalSemantics()
    {
        // Moving u from (Mon, 1) -> (Tue, 2) vacates teacher 1's only lesson on Mon
        // and plugs teacher 1's Tue gap between pair 1 (t1) and pair 3 (t2).
        var u = MakeTracker(gsId: 1, seriesId: 1, teacherId: 1, groupIds: [10],
            curDate: Mon, curPair: 1, domains: [(Mon, 1), (Tue, 2)]);
        var t1 = MakeTracker(gsId: 2, seriesId: 2, teacherId: 1, groupIds: [20],
            curDate: Tue, curPair: 1, domains: [(Tue, 1)]);
        var t2 = MakeTracker(gsId: 3, seriesId: 3, teacherId: 1, groupIds: [30],
            curDate: Tue, curPair: 3, domains: [(Tue, 3)]);

        var ind = BuildFullIndividual([u, t1, t2]);
        var nodes = LocalMoveFeatures.CollectLocalNodes(ind, u);
        var subgraph = LocalMoveFeatures.ExtractSubgraph(ind, u, nodes);
        var blockers = new List<SlotTracker>();
        var targetDom = new DomainValue { Date = Tue, PairNumber = 2 };
        LocalConflictQueries.FindBlockersForDomain(ind, u, targetDom, 8, blockers);

        var action = LocalMoveFeatures.ExtractAction(ind, u, targetDom, blockers);
        var ctx = LocalMoveFeatures.ExtractContext(5000, 60000, 4, 170000, 150000);

        Assert.Single(nodes); // t1 and t2 are on Tue, not u's Mon date and not blocking (Tue, 2)
        Assert.Equal(LocalMoveFeatures.NodeFeatDim, subgraph[0].Length);
        Assert.Equal(22, LocalMoveFeatures.ActionFeatDim);
        Assert.Equal(LocalMoveFeatures.ActionFeatDim, action.Length);
        Assert.Equal(LocalMoveFeatures.ContextFeatDim, ctx.Length);

        foreach (var row in subgraph)
            Assert.All(row, v => Assert.True(float.IsFinite(v)));
        Assert.All(action, v => Assert.True(float.IsFinite(v)));
        Assert.All(ctx, v => Assert.True(float.IsFinite(v)));

        Assert.Empty(blockers);
        Assert.Equal(1f, action[5]);  // is_zero_blocker
        Assert.Equal(1f, action[12]); // src_teacher_becomes_empty
        Assert.Equal(1f, action[14]); // dest_teacher_plugs_gap
        Assert.Equal(1f / 6f, action[18], 4); // src_group_day_load_norm (1 lesson on Mon for group 10)
        Assert.Equal(1f / 6f, action[21], 4); // u_group_count_norm (1 group)
        Assert.Equal(1f, subgraph[0][0]); // is_target
    }

    [Fact]
    public void ProbeMoveTransitionGroup_ProducesValidSchemaPostNodesAndLeavesParentUnmodified()
    {
        var c1 = MakeTracker(gsId: 10, seriesId: 1, teacherId: 5, groupIds: [100],
            curDate: Mon, curPair: 1, domains: [(Mon, 1), (Mon, 2)]);
        var c2 = MakeTracker(gsId: 20, seriesId: 2, teacherId: 5, groupIds: [200],
            curDate: Mon, curPair: 2, domains: [(Mon, 2), (Mon, 1)]);

        var ind = BuildFullIndividual([c1, c2]);
        ind.currentEstimation = 0;

        var rec = ind.ProbeMoveTransitionGroup(
            maxEvict: 8,
            maxCandidates: 8,
            computeDelta2: true,
            runId: "unit-test",
            instanceId: "1",
            seed: 7,
            iteration: 10,
            elapsedMs: 1000,
            timeoutMs: 60000,
            stagnation: 2,
            baseEst: 0);

        Assert.NotNull(rec);
        Assert.Equal(LocalMoveFeatures.SchemaVersion, rec!.SchemaVersion);
        Assert.Equal(2, rec.PreNodes.Length);
        Assert.True(rec.Candidates.Count >= 1);

        var feasible = Assert.Single(rec.Candidates, c => c.Feasible);
        Assert.NotNull(feasible.PostNodes);
        Assert.Equal(2, feasible.PostNodes!.Length);

        // Node 0 and Node 1 swapped PairNumber 1 <-> 2 (pair_norm = pair / 8.0), regardless of which target was chosen
        Assert.NotEqual(rec.PreNodes[0][6], rec.PreNodes[1][6]);
        Assert.Equal(rec.PreNodes[0][6], feasible.PostNodes[1][6], 4);
        Assert.Equal(rec.PreNodes[1][6], feasible.PostNodes[0][6], 4);

        var json = MoveTransitionCollector.Serialize(rec);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("move-jepa-v1", doc.RootElement.GetProperty("schema_version").GetString());
        Assert.Equal(2, doc.RootElement.GetProperty("pre_nodes").GetArrayLength());
        Assert.True(doc.RootElement.GetProperty("candidates").GetArrayLength() >= 1);

        // Parent Individual must remain completely unchanged
        Assert.Equal(0, ind.currentEstimation);
        Assert.True(c1.IsAssigned);
        Assert.True(c2.IsAssigned);
        Assert.Equal(Mon, c1.ScheduleSlot.Date);
        Assert.Equal(1, c1.ScheduleSlot.PairNumber);
        Assert.Equal(Mon, c2.ScheduleSlot.Date);
        Assert.Equal(2, c2.ScheduleSlot.PairNumber);
    }

    private static SlotTracker MakeTracker(
        long gsId, int seriesId, long teacherId, long[] groupIds,
        DateTime curDate, int curPair, (DateTime Date, int Pair)[] domains)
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

    private static Individual BuildFullIndividual(SlotTracker[] trackers)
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
            ["EvictChainTopologyHeuristic"] = "true"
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
}
