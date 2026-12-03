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
        var cand0 = doc.RootElement.GetProperty("candidates")[0];
        Assert.True(cand0.GetProperty("rb_nodes").GetInt32() >= 0);
        Assert.True(cand0.GetProperty("rb_calls").GetInt64() >= 0);
        Assert.True(cand0.GetProperty("trial_us").GetDouble() >= 0.0);
        Assert.True(feasible.RbNodes >= 0);
        Assert.True(feasible.RbCalls >= 0);
        Assert.True(feasible.TrialMicros >= 0f);

        // Parent Individual must remain completely unchanged
        Assert.Equal(0, ind.currentEstimation);
        Assert.True(c1.IsAssigned);
        Assert.True(c2.IsAssigned);
        Assert.Equal(Mon, c1.ScheduleSlot.Date);
        Assert.Equal(1, c1.ScheduleSlot.PairNumber);
        Assert.Equal(Mon, c2.ScheduleSlot.Date);
        Assert.Equal(2, c2.ScheduleSlot.PairNumber);
    }

    [Fact]
    public void ExtractForCandidates_MatchesReferenceBitForBit()
    {
        var u = MakeTracker(gsId: 1, seriesId: 1, teacherId: 1, groupIds: [10],
            curDate: Mon, curPair: 1, domains: [(Mon, 1), (Mon, 2), (Tue, 2), (Tue, 3)]);
        var b1 = MakeTracker(gsId: 2, seriesId: 2, teacherId: 1, groupIds: [20],
            curDate: Mon, curPair: 2, domains: [(Mon, 2), (Mon, 4)]);
        var tPeer = MakeTracker(gsId: 3, seriesId: 3, teacherId: 1, groupIds: [30],
            curDate: Mon, curPair: 3, domains: [(Mon, 3)]);
        var gPeer = MakeTracker(gsId: 4, seriesId: 4, teacherId: 2, groupIds: [10],
            curDate: Tue, curPair: 1, domains: [(Tue, 1), (Tue, 4)]);

        var ind = BuildFullIndividual([u, b1, tPeer, gPeer]);
        var ordered = new List<(int Tier, DomainValue Domain, List<SlotTracker> Blockers)>();
        foreach (var dom in u.AvailableDomains)
        {
            if (dom.Date.Date == Mon && dom.PairNumber == 1)
                continue;
            var blockers = new List<SlotTracker>();
            LocalConflictQueries.FindBlockersForDomain(ind, u, dom, 8, blockers);
            var tier = blockers.Count == 1
                ? (LocalConflictQueries.HasTwoHopEscape(ind, u, dom, blockers[0]) ? 0 : 2)
                : (blockers.Count == 0 ? 1 : 3 + blockers.Count);
            ordered.Add((tier, dom, blockers));
        }

        var refNodes = LocalMoveFeatures.CollectLocalNodes(ind, u);
        var refSub = LocalMoveFeatures.ExtractSubgraph(ind, u, refNodes);
        var refActions = ordered
            .Select(o => LocalMoveFeatures.ExtractAction(ind, u, o.Domain, o.Blockers))
            .ToArray();

        foreach (var trust in new[] { false, true })
        {
            var (fastSub, fastActions) = LocalMoveFeatures.ExtractForCandidates(ind, u, ordered, trustTierForTwoHop: trust);
            Assert.Equal(refSub.Length, fastSub.Length);
            for (var i = 0; i < refSub.Length; i++)
                for (var j = 0; j < LocalMoveFeatures.NodeFeatDim; j++)
                    Assert.Equal(refSub[i][j], fastSub[i][j]);

            Assert.Equal(refActions.Length, fastActions.Length);
            for (var k = 0; k < refActions.Length; k++)
                for (var j = 0; j < LocalMoveFeatures.ActionFeatDim; j++)
                    Assert.Equal(refActions[k][j], fastActions[k][j]);
        }
    }

    [Fact]
    public void SlotValueHeatFallback_PopulatesHeatAndMatchesBitForBit_WhenCheapEngineIsNull()
    {
        Individual BuildWithSlotValue(bool enabled)
        {
            var u = MakeTracker(gsId: 1, seriesId: 1, teacherId: 1, groupIds: [10],
                curDate: Mon, curPair: 1, domains: [(Mon, 1), (Mon, 2), (Mon, 3)]);
            var b = MakeTracker(gsId: 2, seriesId: 2, teacherId: 1, groupIds: [20],
                curDate: Mon, curPair: 3, domains: [(Mon, 1), (Mon, 3)]);
            var root = new FacultySeasonDTO
            {
                Id = 1,
                Name = "test-slotval",
                BeginSeason = Mon,
                EndSeason = Tue.AddDays(7),
                MaxLessonsPerDay = 6,
                GroupSubjects = [u.ScheduleSlot.GroupSubject, b.ScheduleSlot.GroupSubject],
                Classrooms = new List<ClassroomDTO>()
            };
            var slots = new IScheduleSlot[] { u.ScheduleSlot, b.ScheduleSlot }
                .ToDictionary(s => s, s => s == u.ScheduleSlot ? u : b);
            var teacherSlots = new Dictionary<long, List<SlotTracker>> { [1] = [u, b] };
            var groupSlots = new Dictionary<long, List<SlotTracker>> { [10] = [u], [20] = [b] };
            var parameters = new AlgorithmParams(new Dictionary<string, string>
            {
                ["EvictChainTopologyHeuristic"] = "true",
                ["EvictChainSingleClone"] = "true",
                ["MoveJevJepaSlotValueHeatEnabled"] = enabled ? "true" : "false"
            });
            var ind = new Individual
            {
                Slots = slots,
                FirstTrackers = [u, b],
                teacherSlots = teacherSlots,
                groupsSlots = groupSlots,
            };
            var uf = new UserFunctions
            {
                SlotValidators = new(),
                ScheduleEstimations = new(),
                SlotValueEstimations = new()
                {
                    new ScheduleSlotValueEstimation
                    {
                        Func = (slot, _) => slot.PairNumber == 1 ? -40 : (slot.PairNumber == 3 ? -20 : 0)
                    }
                }
            };
            ind.Setup(root, null!, uf, parameters);
            return ind;
        }

        // Disabled flag preserves zero fallback heat
        var indOff = BuildWithSlotValue(enabled: false);
        var uOff = indOff.FirstTrackers[0];
        var nodesOff = LocalMoveFeatures.CollectLocalNodes(indOff, uOff);
        var preOff = LocalMoveFeatures.ExtractSubgraph(indOff, uOff, nodesOff);
        Assert.Equal(0f, preOff[0][16]);
        Assert.Equal(0f, preOff[0][17]);

        // Enabled flag populates objective heat & stays bit-for-bit aligned across same-day pairs
        var indOn = BuildWithSlotValue(enabled: true);
        var uOn = indOn.FirstTrackers[0];
        Assert.False(indOn.HasCheapEngine);

        var ordered = new List<(int Tier, DomainValue Domain, List<SlotTracker> Blockers)>();
        foreach (var dom in uOn.AvailableDomains)
        {
            if (dom.Date.Date == Mon && dom.PairNumber == 1)
                continue;
            var blockers = new List<SlotTracker>();
            LocalConflictQueries.FindBlockersForDomain(indOn, uOn, dom, 8, blockers);
            var tier = blockers.Count == 0 ? 1 : 3;
            ordered.Add((tier, dom, blockers));
        }

        var refNodes = LocalMoveFeatures.CollectLocalNodes(indOn, uOn);
        var refSub = LocalMoveFeatures.ExtractSubgraph(indOn, uOn, refNodes);
        var refActions = ordered
            .Select(o => LocalMoveFeatures.ExtractAction(indOn, uOn, o.Domain, o.Blockers))
            .ToArray();

        Assert.True(refSub[0][16] < -1.0f, $"Expected negative TeacherSigned heat, got {refSub[0][16]}");
        Assert.True(refSub[0][17] > 1.0f, $"Expected positive TeacherNeg heat, got {refSub[0][17]}");

        var p2Idx = ordered.FindIndex(o => o.Domain.PairNumber == 2);
        var p3Idx = ordered.FindIndex(o => o.Domain.PairNumber == 3);
        Assert.True(p2Idx >= 0 && p3Idx >= 0);
        Assert.Equal(0f, refActions[p2Idx][16]);
        Assert.True(refActions[p3Idx][16] < -1.0f, $"Expected same-date pair=3 regret heat, got {refActions[p3Idx][16]}");

        var (fastSub, fastActions) = LocalMoveFeatures.ExtractForCandidates(indOn, uOn, ordered, trustTierForTwoHop: false);
        Assert.Equal(refSub.Length, fastSub.Length);
        for (var i = 0; i < refSub.Length; i++)
            for (var j = 0; j < LocalMoveFeatures.NodeFeatDim; j++)
                Assert.Equal(refSub[i][j], fastSub[i][j]);

        Assert.Equal(refActions.Length, fastActions.Length);
        for (var k = 0; k < refActions.Length; k++)
            for (var j = 0; j < LocalMoveFeatures.ActionFeatDim; j++)
                Assert.Equal(refActions[k][j], fastActions[k][j]);
    }

    [Fact]
    public void ExtractForCandidates_WithSharedLocalQueryCacheAndPreScreenedBlockers_MatchesReferenceBitForBit()
    {
        var allTrackers = new List<SlotTracker>();
        var firsts = new List<SlotTracker>();

        SlotTracker[] MakeSeries(
            long gsId, int seriesId, long teacherId,
            (long Id, string Name, int? VarId, int? SubId)[] groups,
            DateTime curDate, int curPair, int len, int weekShift,
            (DateTime Date, int Pair)[] domains)
        {
            var groupDtos = groups.Select(g => new StudentLessonGroupDTO
            {
                Id = g.Id,
                Name = g.Name,
                SubgroupVariantId = g.VarId,
                SubgroupId = g.SubId,
            }).ToList();
            var gs = new GroupSubjectDTO
            {
                Id = gsId,
                Teacher = teacherId > 0 ? new TeacherDTO { Id = teacherId } : null!,
                Groups = groupDtos,
                ScheduleSlots = new List<ScheduleSlotDTO>()
            };
            var res = new SlotTracker[len];
            var sortedDoms = new SortedSet<DomainValue>(
                domains.Select(d => new DomainValue { Date = d.Date, PairNumber = d.Pair }));
            var stepDays = Math.Max(1, weekShift) * 7;
            for (var k = 0; k < len; k++)
            {
                var slot = new ScheduleSlotDTO
                {
                    Id = gsId * 1000 + seriesId * 10 + k + 1,
                    LessonNumber = k + 1,
                    LessonSeriesId = seriesId,
                    LessonSeriesLength = len,
                    Date = curDate.AddDays(k * stepDays),
                    PairNumber = curPair,
                    GroupSubject = gs
                };
                gs.ScheduleSlots.Add(slot);
                res[k] = new SlotTracker
                {
                    ScheduleSlot = slot,
                    SeriesId = seriesId,
                    IsFirstTrackerInSeries = k == 0,
                    IsAssigned = true,
                    WeekShift = weekShift,
                    AvailableDomains = sortedDoms,
                };
            }
            allTrackers.AddRange(res);
            firsts.Add(res[0]);
            return res;
        }

        var d0 = Mon;
        var dAlt0 = Tue;
        var dAlt1 = Mon.AddDays(2); // Wed
        var dAlt2 = Mon.AddDays(3); // Thu
        var dAlt3 = Mon.AddDays(4); // Fri
        var dAlt4 = Mon.AddDays(14); // Week+2 Mon

        var u1Groups = new (long, string, int?, int?)[]
        {
            (2_000_001, "own#2000001", null, null),
            (3_000_001, "cluSA#3000001", null, null),
            (50, "G50", 1, 10),
        };
        var u1 = MakeSeries(
            1, 1, 101, u1Groups, d0, 1, len: 4, weekShift: 1,
            domains: [(d0, 1), (dAlt0, 2), (dAlt1, 2), (dAlt2, 3), (dAlt3, 4), (dAlt4, 1)]);

        var u2 = MakeSeries(
            2, 2, 101, new[] { (3_000_001L, "cluSA#3000001", (int?)null, (int?)null), (60L, "G60", (int?)null, (int?)null) },
            d0, 2, len: 2, weekShift: 2,
            domains: [(d0, 2), (dAlt0, 3), (dAlt1, 2), (dAlt4, 2)]);

        // bCycle collides with u1 on (dAlt0, 2) via cluster 3000001 (even different pair 5!) and can escape to (d0, 1) where u1 stood -> closed 2-cycle!
        var bCycle = MakeSeries(
            3, 3, 102, new[] { (3_000_001L, "cluSA#3000001", (int?)null, (int?)null) },
            dAlt0, 5, len: 1, weekShift: 1,
            domains: [(dAlt0, 5), (d0, 1)]);

        // Non-conflicting subgroup on (dAlt1, 2) vs conflicting subgroup on (dAlt1, 2)
        MakeSeries(4, 4, 103, new[] { (50L, "G50", (int?)1, (int?)20) }, dAlt1, 2, len: 1, weekShift: 1, domains: [(dAlt1, 2)]);
        MakeSeries(5, 5, 104, new[] { (50L, "G50", (int?)1, (int?)10) }, dAlt1, 2, len: 2, weekShift: 1, domains: [(dAlt1, 2), (Tue.AddDays(7), 6)]);
        MakeSeries(6, 6, 105, new[] { (3_000_001L, "cluSA#3000001", (int?)null, (int?)null) }, dAlt1.AddDays(7), 6, len: 1, weekShift: 1, domains: [(dAlt1.AddDays(7), 6)]);

        // 3 blockers at (dAlt2, 3) (> maxEvict=2) so preScreenedBlockers omits it and falls back cleanly
        MakeSeries(7, 7, 101, new[] { (71L, "G71", (int?)null, (int?)null) }, dAlt2, 3, len: 1, weekShift: 1, domains: [(dAlt2, 3)]);
        MakeSeries(8, 8, 106, new[] { (50L, "G50", (int?)null, (int?)null) }, dAlt2, 3, len: 1, weekShift: 1, domains: [(dAlt2, 3)]);
        MakeSeries(9, 9, 107, new[] { (3_000_001L, "cluSA#3000001", (int?)null, (int?)null) }, dAlt2, 1, len: 1, weekShift: 1, domains: [(dAlt2, 1)]);

        // Multi-week blocker at (dAlt4, 1) and same-day peers at d0
        MakeSeries(10, 10, 108, new[] { (50L, "G50", (int?)null, (int?)null) }, dAlt4, 1, len: 2, weekShift: 1, domains: [(dAlt4, 1)]);
        MakeSeries(11, 11, 101, new[] { (81L, "G81", (int?)null, (int?)null) }, d0, 4, len: 1, weekShift: 1, domains: [(d0, 4)]);
        MakeSeries(12, 12, 109, new[] { (60L, "G60", (int?)null, (int?)null) }, d0, 5, len: 1, weekShift: 1, domains: [(d0, 5)]);
        _ = bCycle;

        var ind = BuildIndividualFromAll(allTrackers, firsts);

        const int maxEvict = 2;
        var queryCache = new LocalQueryCache();
        queryCache.Reset(ind);
        var preScreened = new Dictionary<(DateTime Date, int Pair), List<SlotTracker>>();

        foreach (var targetU in new[] { u1[0], u2[0] })
        {
            preScreened.Clear();
            var curDate = targetU.ScheduleSlot.Date.Date;
            var curPair = targetU.ScheduleSlot.PairNumber;
            var ordered = new List<(int Tier, DomainValue Domain, List<SlotTracker> Blockers)>();
            foreach (var dom in targetU.AvailableDomains)
            {
                if (dom.Date.Date == curDate && dom.PairNumber == curPair)
                    continue;
                var blockers = new List<SlotTracker>();
                LocalConflictQueries.FindBlockersForDomain(ind, targetU, dom, maxEvict, blockers, cache: queryCache);
                if (blockers.Count > maxEvict)
                    continue;
                if (blockers.Count <= 8)
                    preScreened[(dom.Date.Date, dom.PairNumber)] = blockers;
                var tier = blockers.Count == 1
                    ? (LocalConflictQueries.HasTwoHopEscape(ind, targetU, dom, blockers[0], cache: queryCache) ? 0 : 2)
                    : (blockers.Count == 0 ? 1 : 3 + blockers.Count);
                ordered.Add((tier, dom, blockers));
            }

            var refNodes = LocalMoveFeatures.CollectLocalNodes(ind, targetU);
            var refSub = LocalMoveFeatures.ExtractSubgraph(ind, targetU, refNodes);
            var refActions = ordered
                .Select(o => LocalMoveFeatures.ExtractAction(ind, targetU, o.Domain, o.Blockers))
                .ToArray();

            var (fastSub, fastActions) = LocalMoveFeatures.ExtractForCandidates(
                ind, targetU, ordered, trustTierForTwoHop: true,
                queryCache: queryCache, preScreenedBlockers: preScreened);

            Assert.Equal(refSub.Length, fastSub.Length);
            for (var i = 0; i < refSub.Length; i++)
                for (var j = 0; j < LocalMoveFeatures.NodeFeatDim; j++)
                    Assert.Equal(refSub[i][j], fastSub[i][j]);

            Assert.Equal(refActions.Length, fastActions.Length);
            for (var k = 0; k < refActions.Length; k++)
                for (var j = 0; j < LocalMoveFeatures.ActionFeatDim; j++)
                    Assert.Equal(refActions[k][j], fastActions[k][j]);
        }
    }

    [Fact]
    public void LocalConflictQueries_SeriesDatesOverlap_MatchesBruteForceAcrossPositiveNegativeAndDifferentSteps()
    {
        var baseDate = new DateTime(2026, 9, 7);
        var lengthsA = new[] { 1, 2, 5, 12 };
        var lengthsB = new[] { 1, 3, 7, 15 };
        var steps = new[] { 7, 14, 21 };

        foreach (var stepA in steps)
        {
            foreach (var stepB in steps)
            {
                foreach (var lenA in lengthsA)
                {
                    foreach (var lenB in lengthsB)
                    {
                        for (var offsetDays = -98; offsetDays <= 98; offsetDays += 7)
                        {
                            CheckOffset(offsetDays);
                        }
                        CheckOffset(1);
                        CheckOffset(-3);
                        CheckOffset(10);

                        void CheckOffset(int diff)
                        {
                            var dA = baseDate;
                            var dB = baseDate.AddDays(diff);
                            var expected = false;
                            for (var ka = 0; ka < lenA && !expected; ka++)
                            {
                                var da = dA.AddDays(ka * stepA);
                                for (var kb = 0; kb < lenB; kb++)
                                {
                                    if (da == dB.AddDays(kb * stepB))
                                    {
                                        expected = true;
                                        break;
                                    }
                                }
                            }
                            var actual = LocalConflictQueries.SeriesDatesOverlap(dA, lenA, stepA, dB, lenB, stepB);
                            Assert.Equal(expected, actual);
                        }
                    }
                }
            }
        }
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
        => BuildIndividualFromAll(trackers, trackers);

    private static Individual BuildIndividualFromAll(
        IReadOnlyList<SlotTracker> trackers,
        IReadOnlyList<SlotTracker> firstTrackers)
    {
        var groupSubjects = trackers
            .Select(t => t.ScheduleSlot.GroupSubject)
            .Distinct()
            .ToList();
        var root = new FacultySeasonDTO
        {
            Id = 1,
            Name = "test",
            BeginSeason = Mon,
            EndSeason = Tue.AddDays(90),
            MaxLessonsPerDay = 6,
            GroupSubjects = groupSubjects,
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
            FirstTrackers = firstTrackers.ToList(),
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
