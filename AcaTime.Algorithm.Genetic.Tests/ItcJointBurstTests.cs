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
