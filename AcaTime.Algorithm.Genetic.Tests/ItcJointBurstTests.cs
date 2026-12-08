using System.Text.Json;
using AcaTime.Algorithm.Genetic.Diagnostics;
using AcaTime.Algorithm.Genetic.Models.Genetic;
using AcaTime.Algorithm.Genetic.Services.CheapEval;
using Xunit;

namespace AcaTime.Algorithm.Genetic.Tests;

/// <summary>
/// OP:20 — persistent class-level joint (time, room) LAHC burst. These tests pin the two
/// properties the operator relies on: the detached evaluator copy stays drift-free after
/// thousands of exact class moves, and the burst is deterministic for a fixed seed/step cap.
/// </summary>
public class ItcJointBurstTests
{
    private static string WriteBurstMeta()
    {
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-burst-{Guid.NewGuid():N}.json");
        var metaObj = new
        {
            instance = "burst-synthetic",
            nrDays = 7,
            nrWeeks = 1,
            slotsPerDay = 288,
            baseDate = new[] { 2026, 9, 7 },
            starts = new[] { 100, 120 },
            weights = new { time = 2, room = 1, distribution = 20, student = 0 },
            rooms = new Dictionary<string, object>
            {
                ["1"] = new { id = 1, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                ["2"] = new { id = 2, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                ["3"] = new { id = 3, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
            },
            classes = Enumerable.Range(1, 8).Select(id => new
            {
                classId = id,
                meetings = 1,
                hasRoom = true,
                rooms = new[] { new { id = 1, penalty = 0 }, new { id = 2, penalty = 1 }, new { id = 3, penalty = 4 } },
                times = new[]
                {
                    new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 0 },
                    new { days = "1000000", start = 120, length = 15, weeks = "1", penalty = 2 },
                    new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 3 },
                    new { days = "0100000", start = 120, length = 15, weeks = "1", penalty = 0 },
                }
            }).ToArray(),
            distributions = Array.Empty<object>()
        };
        File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));
        return metaPath;
    }

    private static Individual Build(string metaPath)
    {
        var ind = ItcIncrementalEvaluatorTests.BuildSyntheticIndividual(metaPath, new[]
        {
            (1L, new[] { (ItcIncrementalEvaluatorTests.BaseMon, 1) }),
            (2L, new[] { (ItcIncrementalEvaluatorTests.BaseMon, 2) }),
            (3L, new[] { (ItcIncrementalEvaluatorTests.BaseMon.AddDays(1), 1) }),
            (4L, new[] { (ItcIncrementalEvaluatorTests.BaseMon.AddDays(1), 2) }),
            (5L, new[] { (ItcIncrementalEvaluatorTests.BaseMon, 1) }),
            (6L, new[] { (ItcIncrementalEvaluatorTests.BaseMon, 2) }),
            (7L, new[] { (ItcIncrementalEvaluatorTests.BaseMon.AddDays(1), 1) }),
            (8L, new[] { (ItcIncrementalEvaluatorTests.BaseMon.AddDays(1), 2) }),
        }).Ind;
        // Estimate() builds the ITC evaluator lazily; only then can its rooms be exported.
        ind.currentEstimation = ind.Estimate();
        ind._itcEvaluator!.ApplyRoomsToOwner();
        ind.currentEstimation = ind.Estimate();
        ind.Parameters!.ItcDeterministicEnabled = true;
        return ind;
    }

    [Fact]
    public void CloneDetachedAndBurst_5000Steps_StayDriftFreeAndFeasible()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        var metaPath = WriteBurstMeta();
        try
        {
            var ind = Build(metaPath);
            int s0 = ind.currentEstimation;
            var eval = ind._itcEvaluator!;

            var clone = eval.CloneDetached();
            Assert.Equal(s0, clone.CurrentScalarScore());
            Assert.True(clone.VerifyAgainstFull(out var cloneErr), cloneErr);

            // A detached move must stay exact and a CopyStateFrom must restore it.
            int ci = 1;
            int oldK = clone.GetChosenTime(ci);
            int oldR = clone.GetChosenRoom(ci);
            int altK = oldK == 0 ? 1 : 0;
            clone.ApplyClassStatesExact(new[] { (ci, altK, 0) });
            Assert.True(clone.VerifyAgainstFull(out var movedErr), movedErr);
            clone.CopyStateFrom(eval);
            Assert.Equal(s0, clone.CurrentScalarScore());
            Assert.Equal(oldK, clone.GetChosenTime(ci));
            Assert.Equal(oldR, clone.GetChosenRoom(ci));

            var st = new ItcJointBurstState();
            ind.TryItcClassJointBurst(st, new Random(4242), budgetMs: 10_000, stepCap: 5_000);

            Assert.Equal(5_000, st.Steps);
            Assert.True(st.ValidSteps > 0 && st.ValidSteps <= st.Steps,
                $"validSteps={st.ValidSteps} steps={st.Steps}");
            Assert.True(st.Accepted > 0, $"no accepted moves: {st.Summary()}");
            Assert.NotNull(st.Shadow);
            Assert.True(st.Shadow!.VerifyAgainstFull(out var shadowErr), shadowErr);
            Assert.Equal(0, st.Shadow.CurrentHardViolations);
            Assert.Equal(0, st.Shadow.CurrentRoomConflicts);
            Assert.True(st.BestEst >= s0);
            Assert.True(ind._itcEvaluator!.VerifyAgainstFull(out var indErr), indErr);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
            if (st.Commits > 0)
                Assert.Equal(st.BestEst, ind.currentEstimation);
        }
        finally
        {
            File.Delete(metaPath);
        }
    }

    [Fact]
    public void Burst_SameSeedAndStepCap_IsDeterministic()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        var metaPath = WriteBurstMeta();
        try
        {
            var a = Build(metaPath);
            var b = Build(metaPath);
            var sa = new ItcJointBurstState();
            var sb = new ItcJointBurstState();
            a.TryItcClassJointBurst(sa, new Random(777), budgetMs: 10_000, stepCap: 2_000);
            b.TryItcClassJointBurst(sb, new Random(777), budgetMs: 10_000, stepCap: 2_000);

            Assert.Equal(2_000, sa.Steps);
            Assert.Equal(sa.Steps, sb.Steps);
            Assert.Equal(sa.BestEst, sb.BestEst);
            Assert.Equal(sa.Reheats, sb.Reheats);
            Assert.Equal(sa.BestTime, sb.BestTime);
            Assert.Equal(sa.BestRoom, sb.BestRoom);
            Assert.Equal(a.currentEstimation, b.currentEstimation);
        }
        finally
        {
            File.Delete(metaPath);
        }
    }

    [Fact]
    public void HardSameRoomMove_KeepsGroupInvariantAndZeroDrift()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        var metaPath = WriteHardSameRoomMeta();
        try
        {
            var ind = ItcIncrementalEvaluatorTests.BuildSyntheticIndividual(metaPath, new[]
            {
                (1L, new[] { (ItcIncrementalEvaluatorTests.BaseMon, 1) }),
                (2L, new[] { (ItcIncrementalEvaluatorTests.BaseMon, 2) }),
            }).Ind;
            ind.currentEstimation = ind.Estimate();
            var eval = ind._itcEvaluator!;
            eval.ApplyRoomsToOwner();
            Assert.Equal(0, eval.CurrentHardViolations);
            Assert.Equal(0, eval.CurrentRoomConflicts);
            var model = eval.Model;
            Assert.True(model.HardSameRoomMembers.Length >= 1);

            int applied = 0;
            for (int seed = 0; seed < 24; seed++)
            {
                var st = new ItcJointBurstState();
                st.EnsureCapacity(model);
                st.Shadow = eval.CloneDetached();
                st.RefreshConflicts(st.Shadow, model);
                int result = Individual.TryBurstHardSameRoomMove(
                    st, st.Shadow, model, new Random(seed), phase1: false);
                Assert.True(st.Shadow.VerifyAgainstFull(out var err), err);
                Assert.Equal(0, st.Shadow.CurrentHardViolations);
                Assert.Equal(0, st.Shadow.CurrentRoomConflicts);
                if (result == int.MinValue)
                    continue;
                applied++;
                var members = model.HardSameRoomMembers[0];
                int room = st.Shadow.GetChosenRoom(members[0]);
                for (int i = 1; i < members.Length; i++)
                    Assert.Equal(room, st.Shadow.GetChosenRoom(members[i]));
            }
            Assert.True(applied > 0, "Move E never applied on the synthetic group");
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
        }
        finally
        {
            File.Delete(metaPath);
        }
    }

    [Fact]
    public void Phase1_RepairsInjectedRoomConflict_CommitsAndRebuildsIndex()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        var metaPath = WritePhase1Meta();
        try
        {
            var ind = ItcIncrementalEvaluatorTests.BuildSyntheticIndividual(metaPath, new[]
            {
                (1L, new[] { (ItcIncrementalEvaluatorTests.BaseMon, 1) }),
                (2L, new[] { (ItcIncrementalEvaluatorTests.BaseMon, 1) }),
            }).Ind;
            ind.currentEstimation = ind.Estimate();
            var eval = ind._itcEvaluator!;
            eval.ApplyRoomsToOwner();
            Assert.True(eval.CurrentRoomConflicts > 0,
                $"expected an injected room conflict, got {eval.BreakdownSummary()}");
            Assert.Equal(0, eval.CurrentHardViolations);

            var st = new ItcJointBurstState();
            ind.TryItcClassJointBurst(st, new Random(321), budgetMs: 2_000, stepCap: 5_000);

            Assert.True(st.P1InfeasStart > 0, $"p1Infeas start={st.P1InfeasStart}");
            Assert.Equal(0, st.BestInfeas);
            Assert.True(st.Commits > 0, "Phase 1 must commit the first feasible state");
            Assert.Equal(0, ind._itcEvaluator!.CurrentRoomConflicts);
            Assert.Equal(0, ind._itcEvaluator.CurrentHardViolations);
            Assert.True(ind._itcEvaluator.VerifyAgainstFull(out var err), err);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
            Assert.Equal(st.BestEst, ind.currentEstimation);
        }
        finally
        {
            File.Delete(metaPath);
        }
    }

    [Fact]
    public void HardSyncMove_MovesWholeGroupAndKeepsHardSameRoom()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        var metaPath = WriteHardSyncMeta();
        try
        {
            var ind = ItcIncrementalEvaluatorTests.BuildSyntheticIndividual(metaPath, new[]
            {
                (1L, new[] { (ItcIncrementalEvaluatorTests.BaseMon, 1) }),
                (2L, new[] { (ItcIncrementalEvaluatorTests.BaseMon, 2) }),
            }).Ind;
            ind.currentEstimation = ind.Estimate();
            var eval = ind._itcEvaluator!;
            eval.ApplyRoomsToOwner();
            Assert.Equal(0, eval.CurrentHardViolations);
            Assert.Equal(0, eval.CurrentRoomConflicts);
            var model = eval.Model;
            Assert.True(model.HardSyncMembers.Length > 0);
            Assert.True(model.HardSameRoomMembers.Length > 0);

            int applied = 0;
            for (int seed = 0; seed < 24; seed++)
            {
                var st = new ItcJointBurstState();
                st.EnsureCapacity(model);
                st.Shadow = eval.CloneDetached();
                st.RefreshConflicts(st.Shadow, model);
                int result = Individual.TryBurstHardSyncMove(
                    st, st.Shadow, model, new Random(seed), phase1: false);
                Assert.True(st.Shadow.VerifyAgainstFull(out var err), err);
                Assert.Equal(0, st.Shadow.CurrentHardViolations);
                Assert.Equal(0, st.Shadow.CurrentRoomConflicts);
                if (result == int.MinValue)
                    continue;
                applied++;
                var sync = model.HardSyncMembers[0];
                int sr = model.HardSameRoomGroup[sync[0]];
                Assert.True(sr >= 0);
                int room = st.Shadow.GetChosenRoom(sync[0]);
                for (int i = 1; i < sync.Length; i++)
                {
                    Assert.Equal(room, st.Shadow.GetChosenRoom(sync[i]));
                    Assert.Equal(model.CandDays[st.Shadow.GetChosenTime(sync[0])],
                                 model.CandDays[st.Shadow.GetChosenTime(sync[i])]);
                }
            }
            Assert.True(applied > 0, "Move F never applied on the synthetic sync group");
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
        }
        finally
        {
            File.Delete(metaPath);
        }
    }

    [Fact]
    public void LazyBestSnapshot_ApplyItcChosenStateRestoresBestAndIndex()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        var metaPath = WriteBurstMeta();
        try
        {
            var ind = Build(metaPath);
            int s0 = ind.currentEstimation;
            var eval = ind._itcEvaluator!;
            var model = eval.Model;
            int n = model.ClassCount;
            var time = new int[n];
            var room = new int[n];
            eval.CopyChosenState(time, room);

            int ci = 1;
            int oldK = eval.GetChosenTime(ci);
            int lo = model.CandOff[ci];
            int hi = model.CandOff[ci + 1];
            int altK = oldK;
            for (int k = lo; k < hi; k++)
                if (k != oldK)
                {
                    altK = k;
                    break;
                }
            int altR = model.CandAllowedRooms[altK].Length > 0
                ? model.CandAllowedRooms[altK][0]
                : -1;
            eval.ApplyClassStatesExact(new[] { (ci, altK, altR) });
            ind.currentEstimation = eval.Estimate();

            // Lazy materialisation path: restore the saved best in one two-phase apply.
            ind.ApplyItcChosenState(time, room);
            Assert.Equal(s0, ind.currentEstimation);
            Assert.True(eval.VerifyAgainstFull(out var err), err);
            Assert.True(eval.CheckOwnerRoomIndex(out var idxErr), idxErr);
            Assert.True(eval.ChosenStateEquals(time, room));
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
        }
        finally
        {
            File.Delete(metaPath);
        }
    }

    [Fact]
    public void RefreshHot_HighRegretClass_EntersTopHotPool()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        var metaPath = WriteBurstMeta();
        try
        {
            var ind = Build(metaPath);
            var eval = ind._itcEvaluator!;
            var model = eval.Model;
            var st = new ItcJointBurstState();
            st.EnsureCapacity(model);
            st.Shadow = eval.CloneDetached();

            int ci = 1;
            int kHigh = -1;
            int bestTimePen = -1;
            for (int k = model.CandOff[ci]; k < model.CandOff[ci + 1]; k++)
            {
                if (model.CandPenalty[k] > bestTimePen)
                {
                    bestTimePen = model.CandPenalty[k];
                    kHigh = k;
                }
            }
            Assert.True(kHigh >= 0);
            int rHigh = model.CandAllowedRooms[kHigh][0];
            int bestRoomPen = -1;
            var allowed = model.CandAllowedRooms[kHigh];
            for (int i = 0; i < allowed.Length; i++)
            {
                int pen = model.GetClassRoomPen(ci, allowed[i]);
                if (pen > bestRoomPen)
                {
                    bestRoomPen = pen;
                    rHigh = allowed[i];
                }
            }

            var minStates = new List<(int ClassIdx, int TimeK, int RoomR)>();
            for (int c = 0; c < model.ClassCount; c++)
            {
                int k = st.Shadow.GetChosenTime(c);
                if (k >= 0 && model.HasRoom[c] && model.CandAllowedRooms[k].Length > 0)
                    minStates.Add((c, k, model.CandAllowedRooms[k][0]));
            }
            st.Shadow.ApplyClassStatesExact(minStates.ToArray());

            st.Shadow.ApplyClassStatesExact(new[] { (ci, kHigh, rHigh) });
            int ciRoom = 2;
            int kRoom = st.Shadow.GetChosenTime(ciRoom);
            var roomChoices = model.CandAllowedRooms[kRoom];
            Assert.True(roomChoices.Length > 1);
            int rRoom = roomChoices[1];
            st.Shadow.ApplyClassStatesExact(new[] { (ciRoom, kRoom, rRoom) });
            st.RefreshHot(st.Shadow, model);

            Assert.True(st.HotCount > 1, $"hot={st.HotCount}");
            Assert.True(st.TopHotCount > 0,
                $"top hot is empty: hot={st.HotCount}");
            Assert.True(st.TopHotCount < st.HotCount,
                $"top should be a strict subset: hot={st.HotCount} top={st.TopHotCount}");
            Assert.Contains(ci, st.TopHotClasses.Take(st.TopHotCount));
            Assert.True(st.RoomHotCount > 1, $"roomHot={st.RoomHotCount}");
            Assert.True(st.TopRoomHotCount > 0,
                $"top room hot is empty: roomHot={st.RoomHotCount}");
            Assert.True(st.TopRoomHotCount < st.RoomHotCount,
                $"room top should be a strict subset: roomHot={st.RoomHotCount} top={st.TopRoomHotCount}");
            Assert.Contains(ci, st.TopRoomHotClasses.Take(st.TopRoomHotCount));
        }
        finally
        {
            File.Delete(metaPath);
        }
    }

    [Fact]
    public void TwoRoomBlockerEviction_MovesThreeClassesDriftFree()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        var metaPath = WriteTwoRoomBlockerMeta();
        try
        {
            var ind = ItcIncrementalEvaluatorTests.BuildSyntheticIndividual(metaPath, new[]
            {
                (1L, new[]
                {
                    (ItcIncrementalEvaluatorTests.BaseMon, 1),
                    (ItcIncrementalEvaluatorTests.BaseMon.AddDays(1), 1),
                }),
                (2L, new[] { (ItcIncrementalEvaluatorTests.BaseMon, 2) }),
                (3L, new[] { (ItcIncrementalEvaluatorTests.BaseMon.AddDays(1), 2) }),
            }).Ind;
            ind.currentEstimation = ind.Estimate();
            var eval = ind._itcEvaluator!;
            var model = eval.Model;

            int kTarget = -1;
            for (int k = model.CandOff[0]; k < model.CandOff[1]; k++)
            {
                if (model.CandStart[k] == 120 && model.CandMeetingDays[k].Length == 2)
                {
                    kTarget = k;
                    break;
                }
            }
            Assert.True(kTarget >= 0);
            int k1 = eval.GetChosenTime(0);
            int k2 = eval.GetChosenTime(1);
            int k3 = eval.GetChosenTime(2);
            Assert.Equal(100, model.CandStart[k1]);
            Assert.Equal(120, model.CandStart[k2]);
            Assert.Equal(120, model.CandStart[k3]);

            // ci leaves room 3; cj/ck block room 1 at the target time (different days,
            // so the starting state itself remains feasible).
            eval.ApplyClassStatesExact(new[] { (0, k1, 2), (1, k2, 0), (2, k3, 0) });
            eval.ApplyRoomsToOwner();
            Assert.Equal(0, eval.CurrentHardViolations);
            Assert.Equal(0, eval.CurrentRoomConflicts);

            var st = new ItcJointBurstState();
            st.EnsureCapacity(model);
            st.Shadow = eval.CloneDetached();
            st.Shadow.GetRoomOverlappingClasses(0, kTarget, 0, st.Blockers);
            Assert.Equal(2, st.Blockers.Count);
            Assert.Contains(1, st.Blockers);
            Assert.Contains(2, st.Blockers);

            int result = Individual.TryBurstTwoRoomBlockerMove(
                st, st.Shadow, model, 0, k1, kTarget, 2, 0, new Random(7));
            Assert.NotEqual(int.MinValue, result);
            Assert.Equal(3, st.LastMoveCount);
            Assert.Equal(0, st.Shadow.GetChosenRoom(0));
            Assert.Equal(120, model.CandStart[st.Shadow.GetChosenTime(0)]);
            Assert.True(st.Shadow.VerifyAgainstFull(out var err), err);
            Assert.Equal(0, st.Shadow.CurrentHardViolations);
            Assert.Equal(0, st.Shadow.CurrentRoomConflicts);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
        }
        finally
        {
            File.Delete(metaPath);
        }
    }

    [Fact]
    public void FixedTimeTwoRoomBlockerRoomMove_KeepsTimesAndZeroDrift()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        var metaPath = WriteTwoRoomBlockerMeta();
        try
        {
            var ind = ItcIncrementalEvaluatorTests.BuildSyntheticIndividual(metaPath, new[]
            {
                (1L, new[]
                {
                    (ItcIncrementalEvaluatorTests.BaseMon, 1),
                    (ItcIncrementalEvaluatorTests.BaseMon.AddDays(1), 1),
                }),
                (2L, new[] { (ItcIncrementalEvaluatorTests.BaseMon, 1) }),
                (3L, new[] { (ItcIncrementalEvaluatorTests.BaseMon.AddDays(1), 1) }),
            }).Ind;
            ind.currentEstimation = ind.Estimate();
            var eval = ind._itcEvaluator!;
            var model = eval.Model;

            int k1 = eval.GetChosenTime(0);
            int k2 = eval.GetChosenTime(1);
            int k3 = eval.GetChosenTime(2);
            Assert.Equal(100, model.CandStart[k1]);
            Assert.Equal(100, model.CandStart[k2]);
            Assert.Equal(100, model.CandStart[k3]);

            // ci leaves room 3; cj/ck block room 1 at the same time on different days.
            eval.ApplyClassStatesExact(new[] { (0, k1, 2), (1, k2, 0), (2, k3, 0) });
            eval.ApplyRoomsToOwner();
            Assert.Equal(0, eval.CurrentHardViolations);
            Assert.Equal(0, eval.CurrentRoomConflicts);

            var st = new ItcJointBurstState();
            st.EnsureCapacity(model);
            st.Shadow = eval.CloneDetached();
            st.Shadow.GetRoomOverlappingClasses(0, k1, 0, st.Blockers);
            Assert.Equal(2, st.Blockers.Count);
            Assert.Contains(1, st.Blockers);
            Assert.Contains(2, st.Blockers);

            int result = Individual.TryBurstTwoRoomBlockerFixedTimeRoomMove(
                st, st.Shadow, model, 0, k1, 2, 0);
            Assert.NotEqual(int.MinValue, result);
            Assert.Equal(3, st.LastMoveCount);
            Assert.Equal(0, st.Shadow.GetChosenRoom(0));
            Assert.Equal(k1, st.Shadow.GetChosenTime(0));
            Assert.Equal(k2, st.Shadow.GetChosenTime(1));
            Assert.Equal(k3, st.Shadow.GetChosenTime(2));
            Assert.Equal(1, st.FixedTimeRoomEvictions);
            Assert.True(st.Shadow.VerifyAgainstFull(out var err), err);
            Assert.Equal(0, st.Shadow.CurrentHardViolations);
            Assert.Equal(0, st.Shadow.CurrentRoomConflicts);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
        }
        finally
        {
            File.Delete(metaPath);
        }
    }

    [Fact]
    public void MicroPolicy_AdaptsProbabilitiesToRewardingArm()
    {
        var z = new float[8] { 0.30f, 0.40f, 0.30f, 0.20f, 0.10f, 0.05f, 0.10f, 1.0f };
        var a = new ItcBurstMicroPolicy();
        var b = new ItcBurstMicroPolicy();
        a.Reset();
        b.Reset();
        a.Begin(z, hardSameRoom: false, hardSync: false, roomHotAvailable: true);
        b.Begin(z, hardSameRoom: false, hardSync: false, roomHotAvailable: true);

        for (int epoch = 0; epoch < 20; epoch++)
        {
            for (int i = 0; i < 512; i++)
            {
                a.NoteWork(0, 1, moved: true, accepted: true);
                b.NoteWork(0, 1, moved: true, accepted: true);
            }
            a.RecordBreakthrough(0, 100);
            b.RecordBreakthrough(0, 100);
            for (int m = 1; m < 5; m++)
            {
                a.NoteWork(m, 1, moved: true, accepted: false);
                b.NoteWork(m, 1, moved: true, accepted: false);
            }
            a.ObserveEpoch(z, 999_000, roomHotAvailable: true);
            b.ObserveEpoch(z, 999_000, roomHotAvailable: true);
        }

        Assert.True(a.Probability(0) > a.Probability(1),
            $"p0={a.Probability(0):F3} p1={a.Probability(1):F3}");
        for (int m = 0; m < 5; m++)
            Assert.True(a.Probability(m) >= 0.029f,
                $"p{m}={a.Probability(m):F4}");
        Assert.Equal(0f, a.Probability(5));
        Assert.Equal(0f, a.Probability(6));

        var ra = new Random(4242);
        var rb = new Random(4242);
        for (int i = 0; i < 200; i++)
            Assert.Equal(a.SampleArm(ra), b.SampleArm(rb));
    }

    [Fact]
    public void EscapeMemory_CreditsBreakthroughAndPrefersNovelCluster()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        var metaPath = WriteBurstMeta();
        try
        {
            var ind = Build(metaPath);
            var eval = ind._itcEvaluator!;
            var model = eval.Model;

            var escape = new ItcJointBurstState();
            escape.EnsureCapacity(model);
            escape.Shadow = eval.CloneDetached();
            escape.BestEst = escape.Shadow.CurrentScalarScore();
            escape.RefreshHot(escape.Shadow, model);
            int cluster = escape.SelectReheatCluster(
                escape.Shadow, model, new Random(11));
            Assert.True(cluster >= 2, $"cluster={cluster}");
            Assert.Equal(cluster, escape.LastReheatCount);
            Assert.Contains(escape.EscapeTrials, x => x > 0);

            int before = escape.BestEst;
            escape.LastReheatBestEst = before;
            escape.BestEst = before + 50;
            escape.NoteBestForEscape();
            Assert.Equal(1, escape.EscapeWins);
            Assert.Contains(escape.EscapeScore, x => x > 0f);

            var burst = new ItcJointBurstState();
            ind.TryItcClassJointBurst(burst, new Random(4242), budgetMs: 10_000, stepCap: 5_000);
            Assert.Equal(5_000, burst.Steps);
            Assert.NotNull(burst.Shadow);
            Assert.True(burst.Shadow!.VerifyAgainstFull(out var err), err);
            Assert.Equal(0, burst.Shadow.CurrentHardViolations);
            Assert.Equal(0, burst.Shadow.CurrentRoomConflicts);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
        }
        finally
        {
            File.Delete(metaPath);
        }
    }

    private static string WriteTwoRoomBlockerMeta()
    {
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-burst-2block-{Guid.NewGuid():N}.json");
        var metaObj = new
        {
            instance = "burst-two-room-blockers",
            nrDays = 7,
            nrWeeks = 1,
            slotsPerDay = 288,
            baseDate = new[] { 2026, 9, 7 },
            starts = new[] { 100, 120 },
            weights = new { time = 1, room = 1, distribution = 20, student = 0 },
            rooms = new Dictionary<string, object>
            {
                ["1"] = new { id = 1, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                ["2"] = new { id = 2, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                ["3"] = new { id = 3, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
            },
            classes = new object[]
            {
                new
                {
                    classId = 1,
                    meetings = 2,
                    hasRoom = true,
                    rooms = new[] { new { id = 1, penalty = 0 }, new { id = 2, penalty = 0 }, new { id = 3, penalty = 4 } },
                    times = new[]
                    {
                        new { days = "1100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        new { days = "1100000", start = 120, length = 15, weeks = "1", penalty = 0 },
                    }
                },
                new
                {
                    classId = 2,
                    meetings = 1,
                    hasRoom = true,
                    rooms = new[] { new { id = 1, penalty = 0 }, new { id = 2, penalty = 0 }, new { id = 3, penalty = 4 } },
                    times = new[]
                    {
                        new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        new { days = "1000000", start = 120, length = 15, weeks = "1", penalty = 0 },
                    }
                },
                new
                {
                    classId = 3,
                    meetings = 1,
                    hasRoom = true,
                    rooms = new[] { new { id = 1, penalty = 0 }, new { id = 2, penalty = 0 }, new { id = 3, penalty = 4 } },
                    times = new[]
                    {
                        new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        new { days = "0100000", start = 120, length = 15, weeks = "1", penalty = 0 },
                    }
                },
            },
            distributions = Array.Empty<object>()
        };
        File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));
        return metaPath;
    }

    private static string WriteHardSyncMeta()
    {
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-burst-sync-{Guid.NewGuid():N}.json");
        var metaObj = new
        {
            instance = "burst-hardsync",
            nrDays = 7,
            nrWeeks = 1,
            slotsPerDay = 288,
            baseDate = new[] { 2026, 9, 7 },
            starts = new[] { 100, 120 },
            weights = new { time = 1, room = 1, distribution = 20, student = 0 },
            rooms = new Dictionary<string, object>
            {
                ["1"] = new { id = 1, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                ["2"] = new { id = 2, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
            },
            classes = new object[]
            {
                new
                {
                    classId = 1,
                    meetings = 1,
                    hasRoom = true,
                    rooms = new[] { new { id = 1, penalty = 0 }, new { id = 2, penalty = 5 } },
                    times = new[]
                    {
                        new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                    }
                },
                new
                {
                    classId = 2,
                    meetings = 1,
                    hasRoom = true,
                    rooms = new[] { new { id = 1, penalty = 0 }, new { id = 2, penalty = 5 } },
                    times = new[]
                    {
                        new { days = "1000000", start = 120, length = 15, weeks = "1", penalty = 0 },
                        new { days = "0100000", start = 120, length = 15, weeks = "1", penalty = 0 },
                    }
                }
            },
            distributions = new object[]
            {
                new { type = "SameDays", param = 0, required = true, penalty = 0, classes = new[] { 1, 2 } },
                new { type = "SameRoom", param = 0, required = true, penalty = 0, classes = new[] { 1, 2 } },
            }
        };
        File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));
        return metaPath;
    }

    private static string WriteHardSameRoomMeta()
    {
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-burst-hsr-{Guid.NewGuid():N}.json");
        var metaObj = new
        {
            instance = "burst-hardsameroom",
            nrDays = 7,
            nrWeeks = 1,
            slotsPerDay = 288,
            baseDate = new[] { 2026, 9, 7 },
            starts = new[] { 100, 120 },
            weights = new { time = 1, room = 1, distribution = 20, student = 0 },
            rooms = new Dictionary<string, object>
            {
                ["1"] = new { id = 1, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                ["2"] = new { id = 2, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
            },
            classes = new object[]
            {
                new
                {
                    classId = 1,
                    meetings = 1,
                    hasRoom = true,
                    rooms = new[] { new { id = 1, penalty = 0 }, new { id = 2, penalty = 5 } },
                    times = new[]
                    {
                        new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 1 },
                    }
                },
                new
                {
                    classId = 2,
                    meetings = 1,
                    hasRoom = true,
                    rooms = new[] { new { id = 1, penalty = 0 }, new { id = 2, penalty = 5 } },
                    times = new[]
                    {
                        new { days = "1000000", start = 120, length = 15, weeks = "1", penalty = 0 },
                        new { days = "0100000", start = 120, length = 15, weeks = "1", penalty = 1 },
                    }
                }
            },
            distributions = new object[]
            {
                new { type = "SameRoom", param = 0, required = true, penalty = 0, classes = new[] { 1, 2 } },
            }
        };
        File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));
        return metaPath;
    }

    private static string WritePhase1Meta()
    {
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-burst-p1-{Guid.NewGuid():N}.json");
        var metaObj = new
        {
            instance = "burst-phase1-room",
            nrDays = 7,
            nrWeeks = 1,
            slotsPerDay = 288,
            baseDate = new[] { 2026, 9, 7 },
            starts = new[] { 100 },
            weights = new { time = 1, room = 1, distribution = 1, student = 0 },
            rooms = new Dictionary<string, object>
            {
                ["1"] = new { id = 1, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
            },
            classes = new object[]
            {
                new
                {
                    classId = 1,
                    meetings = 1,
                    hasRoom = true,
                    rooms = new[] { new { id = 1, penalty = 0 } },
                    times = new[]
                    {
                        new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                    }
                },
                new
                {
                    classId = 2,
                    meetings = 1,
                    hasRoom = true,
                    rooms = new[] { new { id = 1, penalty = 0 } },
                    times = new[]
                    {
                        new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                    }
                }
            },
            distributions = Array.Empty<object>()
        };
        File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));
        return metaPath;
    }

    [Fact]
    public void Controller_ArmsIsSix_AndAcaTimeTwoArmModeStaysTwo()
    {
        Assert.Equal(6, OnlineJevJepaMetaController.Arms);
        var ctrl = new OnlineJevJepaMetaController();
        Assert.Equal(6, ctrl.ArmCount);
        ctrl.SetActiveArms(2);
        Assert.Equal(2, ctrl.ArmCount);

        var ctx = new float[OnlineJevJepaMetaController.MetaDim];
        var z = new float[OnlineJevJepaMetaController.Dim];
        var rng = new Random(1);
        for (int i = 0; i < 40; i++)
        {
            ctrl.NoteIteration(i);
            int arm = ctrl.SelectArm(ctx, 0.0, rng);
            Assert.InRange(arm, 0, 1);
            ctrl.Update(arm, ctx, z, 0.1, elapsedMs: 2);
        }
        Assert.Equal(0, ctrl.Calls(2));
        Assert.Equal(0, ctrl.Calls(5));
    }
}
