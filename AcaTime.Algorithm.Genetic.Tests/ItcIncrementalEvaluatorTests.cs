using System.Text.Json;
using AcaTime.Algorithm.Genetic.Diagnostics;
using AcaTime.Algorithm.Genetic.Models;
using AcaTime.Algorithm.Genetic.Models.Genetic;
using AcaTime.Algorithm.Genetic.Services.CheapEval;
using AcaTime.Algorithm.Genetic.Utils;
using AcaTime.ScheduleCommon.Models.Api;
using AcaTime.ScheduleCommon.Models.Calc;
using AcaTime.ScheduleCommon.Models.Constraints;
using AcaTime.ScheduleCommon.Services;
using AcaTime.ScheduleCommon.Utils;
using AcaTime.ScriptModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AcaTime.Algorithm.Genetic.Tests;

public class ItcIncrementalEvaluatorTests
{

    [Fact]
    public void AlgorithmParams_ParsesItcIncrementalFlags()
    {
        var def = new AlgorithmParams(new Dictionary<string, string>());
        Assert.Equal(string.Empty, def.ItcMetaFile);
        Assert.True(def.ItcJointRoomEnabled);

        var ovr = new AlgorithmParams(new Dictionary<string, string>
        {
            ["ItcMetaFile"] = "  /tmp/meta.json  ",
            ["ItcJointRoomEnabled"] = "false",
        });
        Assert.Equal("/tmp/meta.json", ovr.ItcMetaFile);
        Assert.False(ovr.ItcJointRoomEnabled);
    }

    [Fact]
    public void SyntheticItcInstance_CoversConstraints_Rooms_OneHopShift_ScanIsolation_AndZeroDrift()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-inc-test-{Guid.NewGuid():N}.json");
        try
        {
            var metaObj = new
            {
                instance = "synth-test",
                nrDays = 7,
                nrWeeks = 2,
                slotsPerDay = 288,
                baseDate = new[] { 2026, 9, 7 },
                starts = new[] { 100, 120, 140 },
                weights = new { time = 2, room = 1, distribution = 20, student = 0 },
                rooms = new Dictionary<string, object>
                {
                    ["1"] = new
                    {
                        id = 1,
                        capacity = 30,
                        unavailable = new[] { new { days = "1000000", start = 120, length = 15, weeks = "10" } },
                        travel = new Dictionary<string, int>()
                    },
                    ["2"] = new
                    {
                        id = 2,
                        capacity = 30,
                        unavailable = Array.Empty<object>(),
                        travel = new Dictionary<string, int> { ["3"] = 10 }
                    },
                    ["3"] = new
                    {
                        id = 3,
                        capacity = 30,
                        unavailable = Array.Empty<object>(),
                        travel = new Dictionary<string, int>()
                    }
                },
                classes = new object[]
                {
                    new
                    {
                        classId = 1,
                        meetings = 2,
                        rooms = new[] { new { id = 1, penalty = 0 }, new { id = 2, penalty = 5 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "1000000", start = 100, length = 15, weeks = "11", penalty = 0 },
                            new { days = "0100000", start = 100, length = 15, weeks = "11", penalty = 4 },
                            new { days = "1000000", start = 120, length = 15, weeks = "11", penalty = 2 },
                        }
                    },
                    new
                    {
                        classId = 2,
                        meetings = 2,
                        rooms = new[] { new { id = 1, penalty = 0 }, new { id = 2, penalty = 3 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "0100000", start = 120, length = 15, weeks = "11", penalty = 1 },
                            new { days = "1000000", start = 140, length = 15, weeks = "11", penalty = 0 },
                        }
                    },
                    new
                    {
                        classId = 3,
                        meetings = 2,
                        rooms = new[] { new { id = 2, penalty = 0 }, new { id = 3, penalty = 4 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "1000000", start = 100, length = 15, weeks = "11", penalty = 0 },
                            new { days = "0010000", start = 100, length = 15, weeks = "11", penalty = 1 },
                            new { days = "0100000", start = 140, length = 15, weeks = "11", penalty = 3 },
                        }
                    },
                    new
                    {
                        classId = 4,
                        meetings = 2,
                        rooms = new[] { new { id = 2, penalty = 0 }, new { id = 3, penalty = 2 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "1000000", start = 120, length = 15, weeks = "11", penalty = 0 },
                            new { days = "0100000", start = 120, length = 15, weeks = "11", penalty = 2 },
                            new { days = "1000000", start = 140, length = 15, weeks = "11", penalty = 1 },
                        }
                    },
                    new
                    {
                        classId = 5,
                        meetings = 1,
                        rooms = Array.Empty<object>(),
                        hasRoom = false,
                        times = new[]
                        {
                            new { days = "1000000", start = 100, length = 15, weeks = "10", penalty = 0 },
                            new { days = "0010000", start = 140, length = 15, weeks = "01", penalty = 2 },
                        }
                    }
                },
                distributions = new object[]
                {
                    new { type = "SameRoom", param = 0, required = true, penalty = 0, classes = new[] { 1, 2 } },
                    new { type = "SameRoom", param = 0, required = false, penalty = 3, classes = new[] { 3, 4 } },
                    new { type = "SameDays", param = 0, required = false, penalty = 2, classes = new[] { 1, 3 } },
                    new { type = "SameTime", param = 0, required = false, penalty = 1, classes = new[] { 1, 4 } },
                    new { type = "DifferentDays", param = 0, required = false, penalty = 1, classes = new[] { 2, 5 } },
                    new { type = "NotOverlap", param = 0, required = false, penalty = 2, classes = new[] { 1, 5 } },
                    new { type = "Precedence", param = 0, required = false, penalty = 2, classes = new[] { 5, 3 } },
                    new { type = "WorkDay(30)", param = 30, required = false, penalty = 1, classes = new[] { 1, 2 } },
                    new { type = "SameAttendees", param = 0, required = false, penalty = 5, classes = new[] { 3, 4 } },
                    new { type = "MaxDayLoad(20)", param = 20, required = false, penalty = 4, classes = new[] { 1, 2, 3, 4 } },
                }
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));

            var (ind, trackersByClass) = BuildSyntheticIndividual(metaPath, new[]
            {
                (1L, new[] { (BaseMon, 1), (BaseMon.AddDays(7), 1) }),
                (2L, new[] { (BaseMon.AddDays(1), 2), (BaseMon.AddDays(8), 2) }),
                (3L, new[] { (BaseMon, 1), (BaseMon.AddDays(7), 1) }),
                (4L, new[] { (BaseMon, 2), (BaseMon.AddDays(7), 2) }),
                (5L, new[] { (BaseMon, 1) }),
            });

            int s0 = ind.Estimate();
            Assert.NotNull(ind._itcEvaluator);
            Assert.True(ind._itcEvaluator!.VerifyAgainstFull(out var err0), err0);
            Assert.Equal(s0, ItcIncrementalEvaluator.EvaluateStatic(ind.Root, metaPath, true, NullLogger.Instance));

            ind._itcEvaluator.ApplyRoomsToOwner();
            Assert.NotNull(trackersByClass[1L][0].ScheduleSlot.Classroom);
            Assert.Equal(trackersByClass[1L][0].ScheduleSlot.Classroom!.Id, trackersByClass[2L][0].ScheduleSlot.Classroom!.Id);
            Assert.Null(trackersByClass[5L][0].ScheduleSlot.Classroom);

            // Transient scan evaluation & clone isolation.
            var clone = ind.clone();
            Assert.NotSame(ind._itcEvaluator, clone._itcEvaluator);

            // Random 50 multi-slot moves on clone verifying zero drift on every single move and undo.
            var domainsByClass = new Dictionary<long, (DateTime Date, int Pair)[][]>
            {
                [1L] = new[]
                {
                    new[] { (BaseMon, 1), (BaseMon.AddDays(7), 1) },
                    new[] { (BaseMon.AddDays(1), 1), (BaseMon.AddDays(8), 1) },
                    new[] { (BaseMon, 2), (BaseMon.AddDays(7), 2) },
                },
                [2L] = new[]
                {
                    new[] { (BaseMon.AddDays(1), 2), (BaseMon.AddDays(8), 2) },
                    new[] { (BaseMon, 3), (BaseMon.AddDays(7), 3) },
                },
                [3L] = new[]
                {
                    new[] { (BaseMon, 1), (BaseMon.AddDays(7), 1) },
                    new[] { (BaseMon.AddDays(2), 1), (BaseMon.AddDays(9), 1) },
                    new[] { (BaseMon.AddDays(1), 3), (BaseMon.AddDays(8), 3) },
                },
                [4L] = new[]
                {
                    new[] { (BaseMon, 2), (BaseMon.AddDays(7), 2) },
                    new[] { (BaseMon.AddDays(1), 2), (BaseMon.AddDays(8), 2) },
                    new[] { (BaseMon, 3), (BaseMon.AddDays(7), 3) },
                },
                [5L] = new[]
                {
                    new[] { (BaseMon, 1) },
                    new[] { (BaseMon.AddDays(9), 3) },
                },
            };

            var cloneTrackers = clone.Slots.Values
                .GroupBy(t => t.ScheduleSlot.GroupSubject.Id)
                .ToDictionary(g => g.Key, g => g.OrderBy(t => t.ScheduleSlot.LessonNumber).ToArray());

            var rng = new Random(12345);
            long[] classKeys = domainsByClass.Keys.OrderBy(x => x).ToArray();
            for (int step = 0; step < 50; step++)
            {
                long cid = classKeys[rng.Next(classKeys.Length)];
                var opts = domainsByClass[cid];
                var pick = opts[rng.Next(opts.Length)];
                var ts = cloneTrackers[cid];

                if (step % 5 == 0)
                {
                    // Transient scan test: move transiently, estimate, then move back and commit end scan.
                    var prev = ts.Select(t => (t.ScheduleSlot.Date, t.ScheduleSlot.PairNumber)).ToArray();
                    clone._itcEvaluator!.BeginTransientScan();
                    for (int m = 0; m < ts.Length; m++)
                        ts[m].SetDomainRaw(pick[m].Date, pick[m].Pair);
                    _ = clone.Estimate();
                    for (int m = 0; m < ts.Length; m++)
                        ts[m].SetDomainRaw(prev[m].Date, prev[m].PairNumber);
                    clone._itcEvaluator.EndTransientScan();
                }
                else
                {
                    for (int m = 0; m < ts.Length; m++)
                        ts[m].SetDomainRaw(pick[m].Date, pick[m].Pair);
                }

                _ = clone.Estimate();
                Assert.True(clone._itcEvaluator!.VerifyAgainstFull(out var stepErr), $"Step {step}: {stepErr}");
            }

            Assert.Equal(s0, ind.Estimate());
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
        }
        finally
        {
            if (File.Exists(metaPath))
                File.Delete(metaPath);
        }
    }

    [Fact]
    public void RealItcMeta_TgFal17AndTgSpr18_LoadMatchAndZeroDrift()
    {
        var repoRoot = FindRepoRoot();
        if (repoRoot == null)
            return;

        foreach (var (ds, seedName) in new[] { ("tg-fal17", "seed-7800-run.json"), ("tg-spr18", "seed-23148-run.json") })
        {
            var metaPath = Path.Combine(repoRoot, "itc2019-benchmark", "out", ds, "meta.json");
            var dataPath = Path.Combine(repoRoot, "itc2019-benchmark", "out", ds, "api-scheduledata-roomaware.json");
            var seedPath = Path.Combine(repoRoot, "itc2019-benchmark", "out", ds, seedName);
            if (!File.Exists(metaPath) || !File.Exists(dataPath) || !File.Exists(seedPath))
                continue;

            ItcIncrementalEvaluator.ResetProfiling();
            var json = File.ReadAllText(dataPath);
            var dto = JsonSerializer.Deserialize<SimplifiedScheduleDataDto>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
            var data = ReverseScheduleMapper.CreateScheduleAlgorithmData(dto);
            var root = data.FacultySeason;
            foreach (var gs in root.GroupSubjects)
            {
                for (int i = 0; i < gs.Subject.NumberOfLessons; i++)
                {
                    gs.ScheduleSlots.Add(new ScheduleSlotDTO
                    {
                        Id = gs.Id * 1000 + i + 1,
                        LessonNumber = i + 1,
                        PairNumber = 0,
                        Date = DateTime.MinValue,
                        GroupSubject = gs
                    });
                }
            }

            using var seedDoc = JsonDocument.Parse(File.ReadAllText(seedPath));
            var cellsByClass = new Dictionary<long, List<(DateTime Date, int Pair)>>();
            foreach (var sEl in seedDoc.RootElement.GetProperty("results")[0].GetProperty("slots").EnumerateArray())
            {
                long cid = sEl.GetProperty("classId").GetInt64();
                var dt = DateTime.Parse(sEl.GetProperty("date").GetString()!);
                int pr = sEl.GetProperty("pair").GetInt32();
                if (!cellsByClass.TryGetValue(cid, out var list))
                    cellsByClass[cid] = list = new List<(DateTime, int)>();
                list.Add((dt, pr));
            }

            var trackers = new List<SlotTracker>();
            var slots = new Dictionary<IScheduleSlot, SlotTracker>();
            foreach (var gs in root.GroupSubjects)
            {
                var cells = cellsByClass[gs.Id];
                cells.Sort((a, b) => a.Date != b.Date ? a.Date.CompareTo(b.Date) : a.Pair.CompareTo(b.Pair));
                for (int i = 0; i < gs.ScheduleSlots.Count; i++)
                {
                    var slot = gs.ScheduleSlots[i];
                    slot.Date = cells[i].Date;
                    slot.PairNumber = cells[i].Pair;
                    var t = new SlotTracker
                    {
                        ScheduleSlot = slot,
                        SeriesId = (int)gs.Id,
                        IsFirstTrackerInSeries = i == 0,
                        IsAssigned = true,
                        AvailableDomains = new SortedSet<DomainValue> { new() { Date = slot.Date, PairNumber = slot.PairNumber } },
                    };
                    trackers.Add(t);
                    slots[slot] = t;
                }
            }

            var ind = new Individual
            {
                Slots = slots,
                FirstTrackers = trackers.Where(t => t.IsFirstTrackerInSeries).ToList(),
                teacherSlots = trackers.GroupBy(t => t.ScheduleSlot.GroupSubject.Teacher.Id).ToDictionary(g => g.Key, g => g.ToList()),
                groupsSlots = new Dictionary<long, List<SlotTracker>>(),
            };
            var parameters = new AlgorithmParams(new Dictionary<string, string>
            {
                ["ItcMetaFile"] = metaPath,
                ["ItcJointRoomEnabled"] = "true",
            });
            var uf = new UserFunctions
        {
            SlotValidators = new(),
            ScheduleEstimations = new(),
        };
        ind.Setup(root, NullLogger.Instance, uf, parameters);

            int baseScore = ind.Estimate();
            Assert.NotNull(ind._itcEvaluator);
            Assert.True(ind._itcEvaluator!.VerifyAgainstFull(out var errMsg), $"{ds}: {errMsg}");
            Assert.True(baseScore > 0, $"{ds}: expected positive feasible score, got {baseScore} ({ind._itcEvaluator.BreakdownSummary()})");
            Assert.Equal(baseScore, ItcIncrementalEvaluator.EvaluateStatic(root, metaPath, true, NullLogger.Instance));

            // Perturb 20 classes via SetDomainRaw using real candidates from meta.json and verify zero drift.
            var model = ItcProblemModel.LoadOrGet(metaPath);
            var byCid = trackers.GroupBy(t => t.ScheduleSlot.GroupSubject.Id).ToDictionary(g => g.Key, g => g.ToArray());
            var rng = new Random(99);
            for (int step = 0; step < 25; step++)
            {
                int ci = rng.Next(model.ClassCount);
                int candLo = model.CandOff[ci];
                int candHi = model.CandOff[ci + 1];
                if (candHi - candLo <= 1) continue;
                int k = candLo + rng.Next(candHi - candLo);
                var ts = byCid[model.ClassIds[ci]];
                var mDays = model.CandMeetingDays[k];
                int pair = model.CandPair[k];
                if (ts.Length != mDays.Length || pair < 1) continue;
                for (int m = 0; m < ts.Length; m++)
                    ts[m].SetDomainRaw(model.BaseDate.AddDays(mDays[m]), pair);

                _ = ind.Estimate();
                Assert.True(ind._itcEvaluator.VerifyAgainstFull(out var pErr), $"{ds} step {step}: {pErr}");
            }

            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
        }
    }

    [Fact]
    public void TwoClassBatchTransientScan_DoesNotDoubleCountVirtualDeltaOrExceedCeiling()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-inc-batch-{Guid.NewGuid():N}.json");
        try
        {
            var metaObj = new
            {
                instance = "batch-transient-regression",
                nrDays = 7,
                nrWeeks = 1,
                slotsPerDay = 288,
                baseDate = new[] { 2026, 9, 7 },
                starts = new[] { 100, 120 },
                weights = new { time = 1, room = 1, distribution = 1, student = 0 },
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
                        meetings = 1,
                        rooms = new[] { new { id = 1, penalty = 0 }, new { id = 2, penalty = 5 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 5 },
                            new { days = "1000000", start = 120, length = 15, weeks = "1", penalty = 0 },
                        }
                    },
                    new
                    {
                        classId = 2,
                        meetings = 1,
                        rooms = new[] { new { id = 1, penalty = 0 } },
                        hasRoom = true,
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
                        rooms = new[] { new { id = 2, penalty = 0 }, new { id = 3, penalty = 2 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "1000000", start = 120, length = 15, weeks = "1", penalty = 0 },
                        }
                    }
                },
                distributions = Array.Empty<object>()
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));

            var (ind, byClass) = BuildSyntheticIndividual(metaPath, new[]
            {
                (1L, new[] { (BaseMon, 1) }),
                (2L, new[] { (BaseMon, 2) }),
                (3L, new[] { (BaseMon, 2) }),
            });

            int s0 = ind.Estimate();
            Assert.Equal(999_995, s0);
            Assert.True(ind._itcEvaluator!.VerifyAgainstFull(out var err0), err0);

            // Simulate two dirty classes queued before BeginTransientScan/Estimate (exact OP:9 batch trigger):
            // class 1 moves into (BaseMon, 2) while class 2 simultaneously vacates (BaseMon, 2) -> (BaseMon, 1).
            ind._itcEvaluator.BeginTransientScan();
            byClass[1L][0].SetDomainRaw(BaseMon, 2);
            byClass[2L][0].SetDomainRaw(BaseMon, 1);

            int scanScore = ind.Estimate();
            Assert.True(scanScore <= 1_000_000, $"Expected scanScore <= 1_000_000, got {scanScore}");
            Assert.Equal(1_000_000, scanScore);

            byClass[1L][0].SetDomainRaw(BaseMon, 1);
            byClass[2L][0].SetDomainRaw(BaseMon, 2);
            ind._itcEvaluator.EndTransientScan();

            Assert.Equal(s0, ind.Estimate());
            Assert.True(ind._itcEvaluator.VerifyAgainstFull(out var errEnd), errEnd);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
        }
        finally
        {
            if (File.Exists(metaPath))
                File.Delete(metaPath);
        }
    }

    [Fact]
    public void TryBestDomainMutation_CommitAndUndo_RestoresExactStateAndBlockerRoom()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-inc-mut-{Guid.NewGuid():N}.json");
        try
        {
            var metaObj = new
            {
                instance = "mut-commit-undo-regression",
                nrDays = 7,
                nrWeeks = 1,
                slotsPerDay = 288,
                baseDate = new[] { 2026, 9, 7 },
                starts = new[] { 100, 120 },
                weights = new { time = 1, room = 1, distribution = 1, student = 0 },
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
                        rooms = new[] { new { id = 1, penalty = 0 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 10 },
                            new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        }
                    },
                    new
                    {
                        classId = 2,
                        meetings = 1,
                        rooms = new[] { new { id = 1, penalty = 0 }, new { id = 2, penalty = 3 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        }
                    }
                },
                distributions = Array.Empty<object>()
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));

            var (ind, byClass) = BuildSyntheticIndividual(metaPath, new[]
            {
                (1L, new[] { (BaseMon, 1) }),
                (2L, new[] { (BaseMon.AddDays(1), 1) }),
            });
            byClass[1L][0].AvailableDomains.Add(new DomainValue { Date = BaseMon.AddDays(1), PairNumber = 1 });

            int s0 = ind.Estimate();
            ind.currentEstimation = s0;
            Assert.Equal(999_990, s0);
            ind._itcEvaluator!.ApplyRoomsToOwner();
            Assert.Equal(1L, byClass[2L][0].ScheduleSlot.Classroom!.Id);

            var mutated = ind.TryBestDomainMutation(
                s0,
                -1,
                3,
                new HashSet<int>(),
                out var mutation,
                out var appliedTrackers,
                out var appliedOriginalDomains,
                maxDomainCandidates: 0,
                itcMode: true);

            Assert.NotNull(mutated);
            Assert.NotNull(mutation);
            Assert.Equal(999_997, mutated!.currentEstimation);
            Assert.Equal(mutated.currentEstimation, mutated.Estimate());

            mutated._itcEvaluator!.ApplyRoomsToOwner();
            Assert.Equal(2L, byClass[2L][0].ScheduleSlot.Classroom!.Id);
            Assert.True(mutated._itcEvaluator.VerifyAgainstFull(out var errMut), errMut);

            mutated.UndoSeriesPlacement(appliedTrackers!, appliedOriginalDomains!);
            mutated._itcEvaluator.FlushAfterUndo(revertLastShift: true);
            int restoredScore = mutated.Estimate();
            mutated._itcEvaluator.ApplyRoomsToOwner();

            Assert.Equal(s0, restoredScore);
            Assert.Equal(1L, byClass[2L][0].ScheduleSlot.Classroom!.Id);
            Assert.True(mutated._itcEvaluator.VerifyAgainstFull(out var errRest), errRest);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
        }
        finally
        {
            if (File.Exists(metaPath))
                File.Delete(metaPath);
        }
    }

    [Fact]
    public void ZeroCloneInPlace_EvictAndDoubleUndo_PreservesExactStateAndZeroClones()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-inc-noclone-{Guid.NewGuid():N}.json");
        try
        {
            var metaObj = new
            {
                instance = "noclone-inplace-regression",
                nrDays = 7,
                nrWeeks = 1,
                slotsPerDay = 288,
                baseDate = new[] { 2026, 9, 7 },
                starts = new[] { 100 },
                weights = new { time = 1, room = 1, distribution = 1, student = 0 },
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
                        rooms = new[] { new { id = 1, penalty = 0 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 10 },
                            new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        }
                    },
                    new
                    {
                        classId = 2,
                        meetings = 1,
                        rooms = new[] { new { id = 1, penalty = 0 }, new { id = 2, penalty = 3 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        }
                    },
                    new
                    {
                        classId = 3,
                        meetings = 1,
                        rooms = new[] { new { id = 2, penalty = 0 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "0010000", start = 100, length = 15, weeks = "1", penalty = 5 },
                            new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        }
                    }
                },
                distributions = Array.Empty<object>()
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));

            static (Individual Ind, Dictionary<long, SlotTracker[]> ByClass) MakeSetup(string path)
            {
                var (ind, byClass) = BuildSyntheticIndividual(path, new[]
                {
                    (1L, new[] { (BaseMon, 1) }),
                    (2L, new[] { (BaseMon.AddDays(1), 1) }),
                    (3L, new[] { (BaseMon.AddDays(2), 1) }),
                });
                byClass[1L][0].AvailableDomains.Add(new DomainValue { Date = BaseMon.AddDays(1), PairNumber = 1 });
                byClass[3L][0].AvailableDomains.Add(new DomainValue { Date = BaseMon, PairNumber = 1 });
                var parameters = new AlgorithmParams(new Dictionary<string, string>
                {
                    ["ItcMetaFile"] = path,
                    ["ItcJointRoomEnabled"] = "true",
                    ["EvictChainTopologyHeuristic"] = "true",
                });
                ind.Setup(ind.Root, NullLogger.Instance, ind.UserFunctions, parameters);
                foreach (var arr in byClass.Values)
                {
                    foreach (var t in arr)
                    {
                        var dom = new DomainValue { Date = t.ScheduleSlot.Date, PairNumber = t.ScheduleSlot.PairNumber };
                        ind.SetSlotAssignedGenetic(t, dom);
                    }
                }
                ind.currentEstimation = ind.Estimate();
                return (ind, byClass);
            }

            var (ind, byClass) = MakeSetup(metaPath);
            int s0 = ind.currentEstimation;
            Assert.Equal(999_985, s0);

            var outClone = ind.TryEvictChainMove(maxEvict: 8, targetSeriesId: 1, bypassJepa: true, mutateInPlace: false);
            Assert.NotNull(outClone);
            Assert.NotSame(ind, outClone);
            Assert.Equal(s0, ind.currentEstimation);
            Assert.Equal(s0, ind.Estimate());
            Assert.Equal(999_992, outClone!.currentEstimation);
            Assert.Equal(999_992, outClone.Estimate());
            Assert.True(outClone._itcEvaluator!.VerifyAgainstFull(out var errClone), errClone);

            long itcCloneBefore = ItcIncrementalEvaluator.TicksClone;
            var inPlace = ind.TryEvictChainMove(maxEvict: 8, targetSeriesId: 1, bypassJepa: true, mutateInPlace: true);
            Assert.Same(ind, inPlace);
            Assert.Equal(itcCloneBefore, ItcIncrementalEvaluator.TicksClone);
            Assert.Equal(999_992, ind.currentEstimation);
            Assert.Equal(999_992, ind.Estimate());
            ind._itcEvaluator!.ApplyRoomsToOwner();
            Assert.Equal(2L, byClass[2L][0].ScheduleSlot.Classroom!.Id);
            Assert.True(ind._itcEvaluator.VerifyAgainstFull(out var errInPlace), errInPlace);

            // 2-step sequence + reverse undo with CaptureLastShift() + overrideBlocker/overridePrevRoom.
            var (ind2, byClass2) = MakeSetup(metaPath);
            Assert.Equal(s0, ind2.currentEstimation);
            ind2._itcEvaluator!.ApplyRoomsToOwner();
            Assert.Equal(1L, byClass2[2L][0].ScheduleSlot.Classroom!.Id);

            var m1 = ind2.TryBestDomainMutation(s0, -1, 3, new HashSet<int> { 3 }, out _, out var tr1, out var orig1, 0, itcMode: true);
            Assert.NotNull(m1);
            Assert.Equal(999_992, ind2.currentEstimation);
            var shift1 = ind2._itcEvaluator.CaptureLastShift();
            Assert.True(shift1.Blocker >= 0 && shift1.PrevRoom >= 0);

            var m2 = ind2.TryBestDomainMutation(ind2.currentEstimation, -1, 3, new HashSet<int> { 1 }, out _, out var tr2, out var orig2, 0, itcMode: true);
            Assert.NotNull(m2);
            Assert.Equal(999_997, ind2.currentEstimation);

            ind2.UndoSeriesPlacement(tr2!, orig2!);
            ind2._itcEvaluator.FlushAfterUndo(revertLastShift: true);
            ind2.UndoSeriesPlacement(tr1!, orig1!);
            ind2._itcEvaluator.FlushAfterUndo(revertLastShift: true, overrideBlocker: shift1.Blocker, overridePrevRoom: shift1.PrevRoom);

            int restored = ind2.Estimate();
            ind2._itcEvaluator.ApplyRoomsToOwner();
            Assert.Equal(s0, restored);
            Assert.Equal(1L, byClass2[2L][0].ScheduleSlot.Classroom!.Id);
            Assert.True(ind2._itcEvaluator.VerifyAgainstFull(out var errDoubleUndo), errDoubleUndo);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
        }
        finally
        {
            if (File.Exists(metaPath))
                File.Delete(metaPath);
        }
    }

    [Fact]
    public void MacroLns_MovesHardCoupledPair_AndEvictsSingleRoomBlocker()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        Individual.ResetItcLnsProfiling();
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-inc-lns-pair-{Guid.NewGuid():N}.json");
        try
        {
            var metaObj = new
            {
                instance = "lns-pair-room-evict",
                nrDays = 7,
                nrWeeks = 1,
                slotsPerDay = 288,
                baseDate = new[] { 2026, 9, 7 },
                starts = new[] { 100 },
                weights = new { time = 2, room = 1, distribution = 20, student = 0 },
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
                        rooms = new[] { new { id = 1, penalty = 0 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 50 },
                            new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        }
                    },
                    new
                    {
                        classId = 2,
                        meetings = 1,
                        rooms = new[] { new { id = 2, penalty = 0 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 50 },
                            new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        }
                    },
                    new
                    {
                        classId = 3,
                        meetings = 1,
                        rooms = new[] { new { id = 1, penalty = 0 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                            new { days = "0010000", start = 100, length = 15, weeks = "1", penalty = 5 },
                        }
                    }
                },
                distributions = new object[]
                {
                    new { type = "SameDays", param = 0, required = true, penalty = 0, classes = new[] { 1, 2 } },
                    new { type = "SameTime", param = 0, required = true, penalty = 0, classes = new[] { 1, 2 } },
                }
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));

            var (ind, byClass) = BuildSyntheticIndividual(metaPath, new[]
            {
                (1L, new[] { (BaseMon, 1) }),
                (2L, new[] { (BaseMon, 1) }),
                (3L, new[] { (BaseMon.AddDays(1), 1) }),
            });
            byClass[1L][0].AvailableDomains.Add(new DomainValue { Date = BaseMon.AddDays(1), PairNumber = 1 });
            byClass[2L][0].AvailableDomains.Add(new DomainValue { Date = BaseMon.AddDays(1), PairNumber = 1 });
            byClass[3L][0].AvailableDomains.Add(new DomainValue { Date = BaseMon.AddDays(2), PairNumber = 1 });

            var parameters = new AlgorithmParams(new Dictionary<string, string>
            {
                ["ItcMetaFile"] = metaPath,
                ["ItcJointRoomEnabled"] = "true",
                ["ExtraItcOperators"] = "6",
            });
            ind.Setup(ind.Root, NullLogger.Instance, ind.UserFunctions, parameters);
            foreach (var arr in byClass.Values)
            {
                foreach (var t in arr)
                    ind.SetSlotAssignedGenetic(t, new DomainValue { Date = t.ScheduleSlot.Date, PairNumber = t.ScheduleSlot.PairNumber });
            }

            int s0 = ind.Estimate();
            ind.currentEstimation = s0;
            Assert.Equal(999_800, s0);

            var res = ind.TryItcMacroLns(maxEvict: 12, mutateInPlace: true);
            Assert.Same(ind, res);
            Assert.Equal(999_990, ind.currentEstimation);
            Assert.Equal(999_990, ind.Estimate());
            Assert.True(ind._itcEvaluator!.VerifyAgainstFull(out var err), err);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
        }
        finally
        {
            if (File.Exists(metaPath))
                File.Delete(metaPath);
        }
    }

    [Fact]
    public void MacroLns_AlignsSoftSameDaysCliqueWithHardCoupledMembers()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        Individual.ResetItcLnsProfiling();
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-inc-lns-clique-{Guid.NewGuid():N}.json");
        try
        {
            var metaObj = new
            {
                instance = "lns-clique-align",
                nrDays = 7,
                nrWeeks = 1,
                slotsPerDay = 288,
                baseDate = new[] { 2026, 9, 7 },
                starts = new[] { 100 },
                weights = new { time = 1, room = 1, distribution = 20, student = 0 },
                rooms = new Dictionary<string, object>
                {
                    ["1"] = new { id = 1, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                    ["2"] = new { id = 2, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                    ["3"] = new { id = 3, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                },
                classes = new object[]
                {
                    new { classId = 1, meetings = 1, rooms = new[] { new { id = 1, penalty = 0 } }, hasRoom = true, times = new[] { new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 } } },
                    new { classId = 2, meetings = 1, rooms = new[] { new { id = 2, penalty = 0 } }, hasRoom = true, times = new[] { new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 } } },
                    new
                    {
                        classId = 3,
                        meetings = 1,
                        rooms = new[] { new { id = 3, penalty = 0 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 0 },
                            new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        }
                    },
                    new
                    {
                        classId = 4,
                        meetings = 1,
                        rooms = new[] { new { id = 1, penalty = 5 }, new { id = 3, penalty = 0 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 0 },
                            new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        }
                    },
                    new
                    {
                        classId = 5,
                        meetings = 1,
                        rooms = new[] { new { id = 2, penalty = 5 }, new { id = 3, penalty = 0 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 0 },
                            new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        }
                    },
                    new
                    {
                        classId = 6,
                        meetings = 1,
                        rooms = new[] { new { id = 3, penalty = 0 }, new { id = 1, penalty = 5 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 0 },
                            new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        }
                    }
                },
                distributions = new object[]
                {
                    new { type = "SameDays", param = 0, required = false, penalty = 4, classes = new[] { 1, 2, 3, 5 } },
                    new { type = "SameDays", param = 0, required = true, penalty = 0, classes = new[] { 3, 4 } },
                    new { type = "SameDays", param = 0, required = true, penalty = 0, classes = new[] { 5, 6 } },
                }
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));

            var (ind, byClass) = BuildSyntheticIndividual(metaPath, new[]
            {
                (1L, new[] { (BaseMon.AddDays(1), 1) }),
                (2L, new[] { (BaseMon.AddDays(1), 1) }),
                (3L, new[] { (BaseMon, 1) }),
                (4L, new[] { (BaseMon, 1) }),
                (5L, new[] { (BaseMon, 1) }),
                (6L, new[] { (BaseMon, 1) }),
            });
            for (long cid = 3; cid <= 6; cid++)
                byClass[cid][0].AvailableDomains.Add(new DomainValue { Date = BaseMon.AddDays(1), PairNumber = 1 });

            var parameters = new AlgorithmParams(new Dictionary<string, string>
            {
                ["ItcMetaFile"] = metaPath,
                ["ItcJointRoomEnabled"] = "true",
                ["ExtraItcOperators"] = "6",
            });
            ind.Setup(ind.Root, NullLogger.Instance, ind.UserFunctions, parameters);
            foreach (var arr in byClass.Values)
            {
                foreach (var t in arr)
                    ind.SetSlotAssignedGenetic(t, new DomainValue { Date = t.ScheduleSlot.Date, PairNumber = t.ScheduleSlot.PairNumber });
            }

            int s0 = ind.Estimate();
            ind.currentEstimation = s0;
            Assert.True(s0 <= 999_700, $"Expected violated soft clique penalty, got {s0}");

            // At least one misaligned coupled pair aligns onto Tue via Mode 2 Pass B or Pass A.
            var res = ind.TryItcMacroLns(maxEvict: 12, mutateInPlace: true);
            Assert.Same(ind, res);
            Assert.True(ind.currentEstimation > s0, $"Expected strict improvement over {s0}, got {ind.currentEstimation}");
            Assert.Equal(ind.currentEstimation, ind.Estimate());
            Assert.True(ind._itcEvaluator!.VerifyAgainstFull(out var err), err);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
        }
        finally
        {
            if (File.Exists(metaPath))
                File.Delete(metaPath);
        }
    }

    internal static readonly DateTime BaseMon = new(2026, 9, 7);

    internal static (Individual Ind, Dictionary<long, SlotTracker[]> ByClass) BuildSyntheticIndividual(
        string metaPath,
        (long ClassId, (DateTime Date, int Pair)[] Meetings)[] assignments)
    {
        var root = new FacultySeasonDTO
        {
            Id = 1,
            Name = "synth",
            BeginSeason = BaseMon,
            EndSeason = BaseMon.AddDays(13),
            MaxLessonsPerDay = 6,
            GroupSubjects = new List<GroupSubjectDTO>(),
            Classrooms = new List<ClassroomDTO>
            {
                new() { Id = 1, Name = "R1", StudentCount = 30 },
                new() { Id = 2, Name = "R2", StudentCount = 30 },
                new() { Id = 3, Name = "R3", StudentCount = 30 },
            },
        };

        var byClass = new Dictionary<long, SlotTracker[]>();
        var slots = new Dictionary<IScheduleSlot, SlotTracker>();
        var firsts = new List<SlotTracker>();
        var teacherSlots = new Dictionary<long, List<SlotTracker>>();
        var groupSlots = new Dictionary<long, List<SlotTracker>>();

        foreach (var (cid, mtgs) in assignments)
        {
            var gs = new GroupSubjectDTO
            {
                Id = cid,
                Subject = new SubjectDTO { Id = cid, Name = $"C{cid}", NumberOfLessons = mtgs.Length },
                Teacher = new TeacherDTO { Id = cid },
                Groups = new List<StudentLessonGroupDTO> { new() { Id = cid, Name = $"G{cid}" } },
                ScheduleSlots = new List<ScheduleSlotDTO>(),
            };
            root.GroupSubjects.Add(gs);
            var arr = new SlotTracker[mtgs.Length];
            var tList = new List<SlotTracker>();
            for (int i = 0; i < mtgs.Length; i++)
            {
                var slot = new ScheduleSlotDTO
                {
                    Id = cid * 100 + i + 1,
                    LessonNumber = i + 1,
                    LessonSeriesId = (int)cid,
                    LessonSeriesLength = mtgs.Length,
                    Date = mtgs[i].Date,
                    PairNumber = mtgs[i].Pair,
                    GroupSubject = gs,
                };
                gs.ScheduleSlots.Add(slot);
                var t = new SlotTracker
                {
                    ScheduleSlot = slot,
                    SeriesId = (int)cid,
                    IsFirstTrackerInSeries = i == 0,
                    IsAssigned = true,
                    AvailableDomains = new SortedSet<DomainValue> { new() { Date = slot.Date, PairNumber = slot.PairNumber } },
                };
                arr[i] = t;
                slots[slot] = t;
                tList.Add(t);
                if (i == 0) firsts.Add(t);
            }
            byClass[cid] = arr;
            teacherSlots[cid] = tList;
            groupSlots[cid] = tList;
        }

        var ind = new Individual
        {
            Slots = slots,
            FirstTrackers = firsts,
            teacherSlots = teacherSlots,
            groupsSlots = groupSlots,
        };
        var parameters = new AlgorithmParams(new Dictionary<string, string>
        {
            ["ItcMetaFile"] = metaPath,
            ["ItcJointRoomEnabled"] = "true",
        });
        var uf = new UserFunctions
        {
            SlotValidators = new(),
            ScheduleEstimations = new(),
        };
        ind.Setup(root, NullLogger.Instance, uf, parameters);
        return (ind, byClass);
    }

    [Fact]
    public void MacroLns_RestoreExact_PreservesTightRoomsAndZeroDriftAfterFailedTrial()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        Individual.ResetItcLnsProfiling();
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-lns-restore-{Guid.NewGuid():N}.json");
        try
        {
            var metaObj = new
            {
                instance = "lns-restore-exact",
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
                        meetings = 1,
                        rooms = new[] { new { id = 1, penalty = 0 }, new { id = 2, penalty = 5 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 20 },
                            new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        }
                    },
                    new
                    {
                        classId = 2,
                        meetings = 1,
                        rooms = new[] { new { id = 1, penalty = 0 }, new { id = 2, penalty = 5 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "1000000", start = 120, length = 15, weeks = "1", penalty = 0 },
                            new { days = "0100000", start = 120, length = 15, weeks = "1", penalty = 0 },
                        }
                    },
                    new
                    {
                        classId = 3,
                        meetings = 1,
                        rooms = new[] { new { id = 1, penalty = 0 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        }
                    },
                    new
                    {
                        classId = 4,
                        meetings = 1,
                        rooms = new[] { new { id = 2, penalty = 0 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "0100000", start = 120, length = 15, weeks = "1", penalty = 0 },
                        }
                    },
                },
                distributions = new object[]
                {
                    // Hard SameDays+SameRoom forces (1,2) into a coupled unit at (Mon,1)/(Mon,2) sharing R1;
                    // SameAttendees blocks (1,3) at (Tue,1) and (2,4) at (Tue,2).
                    // Trying to move (1,2) to Tue evicts 3 & 4 which have no alternative slots, failing after FlushDirtyInScan().
                    new { type = "SameDays", param = 0, required = true, penalty = 0, classes = new[] { 1, 2 } },
                    new { type = "SameRoom", param = 0, required = true, penalty = 0, classes = new[] { 1, 2 } },
                    new { type = "SameAttendees", param = 0, required = true, penalty = 0, classes = new[] { 1, 3 } },
                    new { type = "SameAttendees", param = 0, required = true, penalty = 0, classes = new[] { 2, 4 } },
                }
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));

            var (ind, byClass) = BuildSyntheticIndividual(metaPath, new[]
            {
                (1L, new[] { (BaseMon, 1) }),
                (2L, new[] { (BaseMon, 2) }),
                (3L, new[] { (BaseMon.AddDays(1), 1) }),
                (4L, new[] { (BaseMon.AddDays(1), 2) }),
            });
            byClass[1][0].AvailableDomains.Add(new DomainValue { Date = BaseMon.AddDays(1), PairNumber = 1 });
            byClass[2][0].AvailableDomains.Add(new DomainValue { Date = BaseMon.AddDays(1), PairNumber = 2 });

            var parameters = new AlgorithmParams(new Dictionary<string, string>
            {
                ["ItcMetaFile"] = metaPath,
                ["ItcJointRoomEnabled"] = "true",
                ["ExtraItcOperators"] = "6",
            });
            ind.Setup(ind.Root, NullLogger.Instance, ind.UserFunctions, parameters);
            foreach (var arr in byClass.Values)
            {
                foreach (var t in arr)
                    ind.SetSlotAssignedGenetic(t, new DomainValue { Date = t.ScheduleSlot.Date, PairNumber = t.ScheduleSlot.PairNumber });
            }

            int before = ind.Estimate();
            ind.currentEstimation = before;
            int origRoom0 = ind._itcEvaluator!.GetChosenRoom(0);
            int origRoom1 = ind._itcEvaluator!.GetChosenRoom(1);
            int origRoom2 = ind._itcEvaluator!.GetChosenRoom(2);
            int origRoom3 = ind._itcEvaluator!.GetChosenRoom(3);
            Assert.Equal(0, ind._itcEvaluator!.CurrentRoomConflicts);

            var res = ind.TryItcMacroLns(maxEvict: 12, mutateInPlace: true);
            Assert.Null(res);
            Assert.Equal(before, ind.currentEstimation);
            Assert.Equal(before, ind.Estimate());
            Assert.Equal(0, ind._itcEvaluator!.CurrentRoomConflicts);
            Assert.Equal(origRoom0, ind._itcEvaluator!.GetChosenRoom(0));
            Assert.Equal(origRoom1, ind._itcEvaluator!.GetChosenRoom(1));
            Assert.Equal(origRoom2, ind._itcEvaluator!.GetChosenRoom(2));
            Assert.Equal(origRoom3, ind._itcEvaluator!.GetChosenRoom(3));
            Assert.True(ind._itcEvaluator!.VerifyAgainstFull(out var err), err);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
        }
        finally
        {
            if (File.Exists(metaPath))
                File.Delete(metaPath);
        }
    }

    [Fact]
    public void MacroLns_EvictsDiffStartSameAttendeesBlocker_AndFindsWinningMove()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        Individual.ResetItcLnsProfiling();
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-lns-sa-diffstart-{Guid.NewGuid():N}.json");
        try
        {
            var metaObj = new
            {
                instance = "lns-sa-diffstart",
                nrDays = 7,
                nrWeeks = 1,
                slotsPerDay = 288,
                baseDate = new[] { 2026, 9, 7 },
                starts = new[] { 100, 110, 200 },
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
                        rooms = new[] { new { id = 1, penalty = 0 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "1000000", start = 200, length = 30, weeks = "1", penalty = 50 },
                            new { days = "1000000", start = 100, length = 30, weeks = "1", penalty = 0 },
                        }
                    },
                    new
                    {
                        classId = 2,
                        meetings = 1,
                        rooms = new[] { new { id = 2, penalty = 0 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "1000000", start = 110, length = 30, weeks = "1", penalty = 0 },
                            new { days = "0100000", start = 200, length = 30, weeks = "1", penalty = 0 },
                        }
                    },
                },
                distributions = new object[]
                {
                    new { type = "SameAttendees", param = 0, required = true, penalty = 0, classes = new[] { 1, 2 } },
                }
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));

            var (ind, byClass) = BuildSyntheticIndividual(metaPath, new[]
            {
                (1L, new[] { (BaseMon, 3) }),
                (2L, new[] { (BaseMon, 2) }),
            });
            byClass[1][0].AvailableDomains.Add(new DomainValue { Date = BaseMon, PairNumber = 1 });
            byClass[2][0].AvailableDomains.Add(new DomainValue { Date = BaseMon.AddDays(1), PairNumber = 3 });

            var parameters = new AlgorithmParams(new Dictionary<string, string>
            {
                ["ItcMetaFile"] = metaPath,
                ["ItcJointRoomEnabled"] = "true",
                ["ExtraItcOperators"] = "6",
            });
            ind.Setup(ind.Root, NullLogger.Instance, ind.UserFunctions, parameters);
            foreach (var arr in byClass.Values)
            {
                foreach (var t in arr)
                    ind.SetSlotAssignedGenetic(t, new DomainValue { Date = t.ScheduleSlot.Date, PairNumber = t.ScheduleSlot.PairNumber });
            }

            int before = ind.Estimate();
            ind.currentEstimation = before;
            Assert.Equal(999_950, before);

            var res = ind.TryItcMacroLns(maxEvict: 12, mutateInPlace: true);
            Assert.Same(ind, res);
            Assert.Equal(1_000_000, ind.currentEstimation);
            Assert.Equal(1_000_000, ind.Estimate());
            Assert.Equal(1, byClass[1][0].ScheduleSlot.PairNumber);
            Assert.Equal(BaseMon.AddDays(1), byClass[2][0].ScheduleSlot.Date.Date);
            Assert.Equal(3, byClass[2][0].ScheduleSlot.PairNumber);
            Assert.True(ind._itcEvaluator!.VerifyAgainstFull(out var err), err);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
        }
        finally
        {
            if (File.Exists(metaPath))
                File.Delete(metaPath);
        }
    }

    [Fact]
    public void MacroLns_RankAndUnitSort_HandlesManyTiedCandidatesWithoutComparerException()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        Individual.ResetItcLnsProfiling();
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-lns-tiesort-{Guid.NewGuid():N}.json");
        try
        {
            var starts = new[] { 100, 120, 140 };
            var dayMasks = new[] { "1000000", "0100000", "0010000", "0001000", "0000100", "0000010" };
            var weekMasks = new[] { "10", "01" };

            var c1Times = new List<object>();
            var c2Times = new List<object>();
            var doms1 = new List<(DateTime Date, int Pair)>();
            var doms2 = new List<(DateTime Date, int Pair)>();

            // Initial high-penalty slot at (week 0, day 0, pair 1): pen=20
            c1Times.Add(new { days = "1000000", start = 100, length = 15, weeks = "10", penalty = 20 });
            c2Times.Add(new { days = "1000000", start = 100, length = 15, weeks = "10", penalty = 20 });

            // 30+ tied penalty=10 slots across days/weeks/starts
            for (int wk = 0; wk < weekMasks.Length; wk++)
            {
                for (int dw = 0; dw < dayMasks.Length; dw++)
                {
                    for (int pi = 0; pi < starts.Length; pi++)
                    {
                        if (wk == 0 && dw == 0 && pi == 0) continue;
                        c1Times.Add(new { days = dayMasks[dw], start = starts[pi], length = 15, weeks = weekMasks[wk], penalty = 10 });
                        c2Times.Add(new { days = dayMasks[dw], start = starts[pi], length = 15, weeks = weekMasks[wk], penalty = 10 });
                        doms1.Add((BaseMon.AddDays(wk * 7 + dw), pi + 1));
                        doms2.Add((BaseMon.AddDays(wk * 7 + dw), pi + 1));
                    }
                }
            }

            var metaObj = new
            {
                instance = "lns-tiesort",
                nrDays = 7,
                nrWeeks = 2,
                slotsPerDay = 288,
                baseDate = new[] { 2026, 9, 7 },
                starts,
                weights = new { time = 1, room = 1, distribution = 20, student = 0 },
                rooms = new Dictionary<string, object>
                {
                    ["1"] = new { id = 1, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                    ["2"] = new { id = 2, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                },
                classes = new object[]
                {
                    new { classId = 1, meetings = 1, rooms = new[] { new { id = 1, penalty = 0 } }, hasRoom = true, times = c1Times },
                    new { classId = 2, meetings = 1, rooms = new[] { new { id = 2, penalty = 0 } }, hasRoom = true, times = c2Times },
                },
                distributions = new object[]
                {
                    new { type = "SameDays", param = 0, required = true, penalty = 0, classes = new[] { 1, 2 } },
                    new { type = "SameTime", param = 0, required = true, penalty = 0, classes = new[] { 1, 2 } },
                }
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));

            var (ind, byClass) = BuildSyntheticIndividual(metaPath, new[]
            {
                (1L, new[] { (BaseMon, 1) }),
                (2L, new[] { (BaseMon, 1) }),
            });
            foreach (var (d, p) in doms1)
                byClass[1][0].AvailableDomains.Add(new DomainValue { Date = d, PairNumber = p });
            foreach (var (d, p) in doms2)
                byClass[2][0].AvailableDomains.Add(new DomainValue { Date = d, PairNumber = p });

            var parameters = new AlgorithmParams(new Dictionary<string, string>
            {
                ["ItcMetaFile"] = metaPath,
                ["ItcJointRoomEnabled"] = "true",
                ["ExtraItcOperators"] = "6",
            });
            ind.Setup(ind.Root, NullLogger.Instance, ind.UserFunctions, parameters);
            foreach (var arr in byClass.Values)
            {
                foreach (var t in arr)
                    ind.SetSlotAssignedGenetic(t, new DomainValue { Date = t.ScheduleSlot.Date, PairNumber = t.ScheduleSlot.PairNumber });
            }

            int before = ind.Estimate();
            ind.currentEstimation = before;
            Assert.Equal(999_960, before);

            for (int iter = 0; iter < 25; iter++)
            {
                var cand = ind.TryItcMacroLns(maxEvict: 12, mutateInPlace: false);
                Assert.NotNull(cand);
                Assert.Equal(999_980, cand!.currentEstimation);
                Assert.Equal(before, ind.currentEstimation);
                Assert.Equal(before, ind.Estimate());
            }
            Assert.True(ind._itcEvaluator!.VerifyAgainstFull(out var err), err);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
        }
        finally
        {
            if (File.Exists(metaPath))
                File.Delete(metaPath);
        }
    }

    [Fact]
    public void MacroLns_CoupledUnitJointEnumeration_FindsWinWhenTightPartnerExcludesPrimaryCheapestSlots()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        Individual.ResetItcLnsProfiling();
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-lns-jointenum-{Guid.NewGuid():N}.json");
        try
        {
            var starts = new[] { 100, 120 };
            var dayMasks = new[] { "1000000", "0100000", "0010000", "0001000", "0000100", "0000010" };
            var c1Times = new List<object>
            {
                // Current slot at (wk 0 Mon, pair 1): pen=100
                new { days = "1000000", start = 100, length = 15, weeks = "10", penalty = 100 },
            };
            var c1Doms = new List<(DateTime Date, int Pair)>();

            // 12 cheaper slots on wk 0..1 Tue/Thu/Fri pairs 1..2 (pen=0) that conflict with partner class 2's Wed-only alt day!
            var weekMasks = new[] { "10", "01" };
            foreach (int wk in new[] { 0, 1 })
            {
                foreach (int dw in new[] { 1, 3, 4 })
                {
                    for (int pi = 0; pi < starts.Length; pi++)
                    {
                        c1Times.Add(new { days = dayMasks[dw], start = starts[pi], length = 15, weeks = weekMasks[wk], penalty = 0 });
                        c1Doms.Add((BaseMon.AddDays(wk * 7 + dw), pi + 1));
                    }
                }
            }
            // Compatible target slot at (wk 1 Wed, pair 1): pen=40 (ranks 13th for primary alone, behind 12 pen=0 slots)
            c1Times.Add(new { days = "0010000", start = 100, length = 15, weeks = "01", penalty = 40 });
            c1Doms.Add((BaseMon.AddDays(7 + 2), 1));

            var metaObj = new
            {
                instance = "lns-jointenum",
                nrDays = 7,
                nrWeeks = 2,
                slotsPerDay = 288,
                baseDate = new[] { 2026, 9, 7 },
                starts,
                weights = new { time = 1, room = 1, distribution = 20, student = 0 },
                rooms = new Dictionary<string, object>
                {
                    ["1"] = new { id = 1, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                    ["2"] = new { id = 2, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                },
                classes = new object[]
                {
                    new { classId = 1, meetings = 1, rooms = new[] { new { id = 1, penalty = 0 } }, hasRoom = true, times = c1Times },
                    new
                    {
                        classId = 2,
                        meetings = 1,
                        rooms = new[] { new { id = 2, penalty = 0 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "1000000", start = 100, length = 15, weeks = "10", penalty = 0 },
                            new { days = "0010000", start = 100, length = 15, weeks = "01", penalty = 0 },
                        }
                    },
                },
                distributions = new object[]
                {
                    new { type = "SameDays", param = 0, required = true, penalty = 0, classes = new[] { 1, 2 } },
                    new { type = "SameTime", param = 0, required = true, penalty = 0, classes = new[] { 1, 2 } },
                }
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));

            var (ind, byClass) = BuildSyntheticIndividual(metaPath, new[]
            {
                (1L, new[] { (BaseMon, 1) }),
                (2L, new[] { (BaseMon, 1) }),
            });
            foreach (var (d, p) in c1Doms)
                byClass[1][0].AvailableDomains.Add(new DomainValue { Date = d, PairNumber = p });
            byClass[2][0].AvailableDomains.Add(new DomainValue { Date = BaseMon.AddDays(9), PairNumber = 1 });

            var parameters = new AlgorithmParams(new Dictionary<string, string>
            {
                ["ItcMetaFile"] = metaPath,
                ["ItcJointRoomEnabled"] = "true",
                ["ExtraItcOperators"] = "6",
            });
            ind.Setup(ind.Root, NullLogger.Instance, ind.UserFunctions, parameters);
            foreach (var arr in byClass.Values)
            {
                foreach (var t in arr)
                    ind.SetSlotAssignedGenetic(t, new DomainValue { Date = t.ScheduleSlot.Date, PairNumber = t.ScheduleSlot.PairNumber });
            }

            int before = ind.Estimate();
            ind.currentEstimation = before;
            Assert.Equal(999_900, before);

            var res = ind.TryItcMacroLns(maxEvict: 12, mutateInPlace: true);
            Assert.Same(ind, res);
            Assert.Equal(999_960, ind.currentEstimation);
            Assert.Equal(999_960, ind.Estimate());
            Assert.Equal(BaseMon.AddDays(9), byClass[1][0].ScheduleSlot.Date.Date);
            Assert.Equal(BaseMon.AddDays(9), byClass[2][0].ScheduleSlot.Date.Date);
            Assert.True(Individual.LnsUnitWins >= 1);
            Assert.True(ind._itcEvaluator!.VerifyAgainstFull(out var err), err);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
        }
        finally
        {
            if (File.Exists(metaPath))
                File.Delete(metaPath);
        }
    }

    [Fact]
    public void MacroLns_SequentialCliqueFlip_CrossesNonConvexMajorityBarrier()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        Individual.ResetItcLnsProfiling();
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-lns-cliqueflip-{Guid.NewGuid():N}.json");
        try
        {
            var starts = new[] { 100, 115, 130, 145, 160, 175, 190, 205 };
            var classesObj = new List<object>();

            // Classes 1..3: fixed on Wed (days="0010000"), pairs 1..3
            for (int i = 1; i <= 3; i++)
            {
                classesObj.Add(new
                {
                    classId = i,
                    meetings = 1,
                    rooms = new[] { new { id = 1, penalty = 0 } },
                    hasRoom = true,
                    times = new[]
                    {
                        new { days = "0010000", start = starts[i - 1], length = 10, weeks = "1", penalty = 0 },
                    }
                });
            }

            // Classes 4..8: currently on Fri (days="0000100"), can move to Wed (days="0010000")
            for (int i = 4; i <= 8; i++)
            {
                classesObj.Add(new
                {
                    classId = i,
                    meetings = 1,
                    rooms = new[] { new { id = 1, penalty = 0 } },
                    hasRoom = true,
                    times = new[]
                    {
                        new { days = "0000100", start = starts[i - 1], length = 10, weeks = "1", penalty = 0 },
                        new { days = "0010000", start = starts[i - 1], length = 10, weeks = "1", penalty = 0 },
                    }
                });
            }

            // Class 9: blocker sitting on Wed pair 4 in Room 1, can be evicted to Thu pair 4
            classesObj.Add(new
            {
                classId = 9,
                meetings = 1,
                rooms = new[] { new { id = 1, penalty = 0 } },
                hasRoom = true,
                times = new[]
                {
                    new { days = "0010000", start = starts[3], length = 10, weeks = "1", penalty = 0 },
                    new { days = "0001000", start = starts[3], length = 10, weeks = "1", penalty = 0 },
                }
            });

            var metaObj = new
            {
                instance = "lns-cliqueflip",
                nrDays = 7,
                nrWeeks = 1,
                slotsPerDay = 288,
                baseDate = new[] { 2026, 9, 7 },
                starts,
                weights = new { time = 1, room = 1, distribution = 20, student = 0 },
                rooms = new Dictionary<string, object>
                {
                    ["1"] = new { id = 1, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                },
                classes = classesObj,
                distributions = new object[]
                {
                    new { type = "SameDays", param = 0, required = false, penalty = 4, classes = new[] { 1, 2, 3, 4, 5, 6, 7, 8 } },
                }
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));

            var initAssign = new List<(long ClassId, (DateTime Date, int Pair)[] Meetings)>();
            for (int i = 1; i <= 3; i++)
                initAssign.Add((i, new[] { (BaseMon.AddDays(2), i) })); // Wed
            for (int i = 4; i <= 8; i++)
                initAssign.Add((i, new[] { (BaseMon.AddDays(4), i) })); // Fri
            initAssign.Add((9L, new[] { (BaseMon.AddDays(2), 4) })); // Wed pair 4 blocker

            var (ind, byClass) = BuildSyntheticIndividual(metaPath, initAssign.ToArray());
            for (int i = 4; i <= 8; i++)
                byClass[i][0].AvailableDomains.Add(new DomainValue { Date = BaseMon.AddDays(2), PairNumber = i });
            byClass[9][0].AvailableDomains.Add(new DomainValue { Date = BaseMon.AddDays(3), PairNumber = 4 });

            var parameters = new AlgorithmParams(new Dictionary<string, string>
            {
                ["ItcMetaFile"] = metaPath,
                ["ItcJointRoomEnabled"] = "true",
                ["ExtraItcOperators"] = "6",
            });
            ind.Setup(ind.Root, NullLogger.Instance, ind.UserFunctions, parameters);
            foreach (var arr in byClass.Values)
            {
                foreach (var t in arr)
                    ind.SetSlotAssignedGenetic(t, new DomainValue { Date = t.ScheduleSlot.Date, PairNumber = t.ScheduleSlot.PairNumber });
            }

            int before = ind.Estimate();
            ind.currentEstimation = before;
            // 3 on Wed vs 5 on Fri => 15 violated pairs * penalty 4 * weightDist 20 = 1,200 dist cost
            Assert.Equal(998_800, before);

            var res = ind.TryItcMacroLns(maxEvict: 12, mutateInPlace: true);
            Assert.Same(ind, res);
            Assert.Equal(1_000_000, ind.currentEstimation);
            Assert.Equal(1_000_000, ind.Estimate());
            Assert.Equal(0, ind._itcEvaluator!.CurrentRoomConflicts);
            Assert.True(Individual.LnsCliqueWins >= 1);
            Assert.Equal(BaseMon.AddDays(3), byClass[9][0].ScheduleSlot.Date.Date);
            Assert.True(ind._itcEvaluator!.VerifyAgainstFull(out var err), err);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
        }
        finally
        {
            if (File.Exists(metaPath))
                File.Delete(metaPath);
        }
    }

    [Fact]
    public void MacroLns_DoesNotFalseBlockOnItcHardClusterGroupDifferentPair()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        Individual.ResetItcLnsProfiling();
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-lns-clu-{Guid.NewGuid():N}.json");
        try
        {
            var metaObj = new
            {
                instance = "lns-cluster-diffpair",
                nrDays = 7,
                nrWeeks = 1,
                slotsPerDay = 288,
                baseDate = new[] { 2026, 9, 7 },
                starts = new[] { 100, 200 },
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
                        rooms = new[] { new { id = 1, penalty = 0 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 50 },
                            new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        }
                    },
                    new
                    {
                        classId = 2,
                        meetings = 1,
                        rooms = new[] { new { id = 2, penalty = 0 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "0100000", start = 200, length = 15, weeks = "1", penalty = 0 },
                        }
                    },
                },
                distributions = new object[]
                {
                    new { type = "SameAttendees", param = 0, required = true, penalty = 0, classes = new[] { 1, 2 } },
                }
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));

            var (ind, byClass) = BuildSyntheticIndividual(metaPath, new[]
            {
                (1L, new[] { (BaseMon, 1) }),
                (2L, new[] { (BaseMon.AddDays(1), 2) }),
            });

            // Attach shared ITC hard-cluster group (cluSA#3000001) to both classes and refresh group index.
            var cluGroup = new StudentLessonGroupDTO { Id = 3_000_001, Name = "cluSA#3000001" };
            var gList = new List<SlotTracker>();
            foreach (long cid in new[] { 1L, 2L })
            {
                var tr = byClass[cid][0];
                tr.ScheduleSlot.GroupSubject.Groups.Add(cluGroup);
                gList.Add(tr);
            }
            ind.groupsSlots[cluGroup.Id] = gList;
            byClass[1][0].AvailableDomains.Add(new DomainValue { Date = BaseMon.AddDays(1), PairNumber = 1 });

            var parameters = new AlgorithmParams(new Dictionary<string, string>
            {
                ["ItcMetaFile"] = metaPath,
                ["ItcJointRoomEnabled"] = "true",
                ["ExtraItcOperators"] = "6",
            });
            ind.Setup(ind.Root, NullLogger.Instance, ind.UserFunctions, parameters);
            foreach (var arr in byClass.Values)
            {
                foreach (var t in arr)
                    ind.SetSlotAssignedGenetic(t, new DomainValue { Date = t.ScheduleSlot.Date, PairNumber = t.ScheduleSlot.PairNumber });
            }

            int before = ind.Estimate();
            ind.currentEstimation = before;
            Assert.Equal(999_950, before);

            var res = ind.TryItcMacroLns(maxEvict: 12, mutateInPlace: true);
            Assert.Same(ind, res);
            Assert.Equal(1_000_000, ind.currentEstimation);
            Assert.Equal(1_000_000, ind.Estimate());
            Assert.Equal(BaseMon.AddDays(1), byClass[1][0].ScheduleSlot.Date.Date);
            Assert.Equal(1, byClass[1][0].ScheduleSlot.PairNumber);
            Assert.Equal(BaseMon.AddDays(1), byClass[2][0].ScheduleSlot.Date.Date);
            Assert.Equal(2, byClass[2][0].ScheduleSlot.PairNumber);
            Assert.True(ind._itcEvaluator!.VerifyAgainstFull(out var err), err);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
        }
        finally
        {
            if (File.Exists(metaPath))
                File.Delete(metaPath);
        }
    }

    [Fact]
    public void Op9AndCommit_UndoDuringScan_PreservesHardSameRoomAndZeroRoomConflicts()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-op9-rollback-{Guid.NewGuid():N}.json");
        try
        {
            var metaObj = new
            {
                instance = "op9-room-rollback",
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
                        rooms = new[] { new { id = 1, penalty = 0 }, new { id = 2, penalty = 0 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 0 },
                            new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 50 },
                        }
                    },
                    new
                    {
                        classId = 2,
                        meetings = 1,
                        rooms = new[] { new { id = 1, penalty = 0 }, new { id = 2, penalty = 0 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "1000000", start = 120, length = 15, weeks = "1", penalty = 0 },
                        }
                    },
                    new
                    {
                        classId = 3,
                        meetings = 1,
                        rooms = new[] { new { id = 1, penalty = 0 } },
                        hasRoom = true,
                        times = new[]
                        {
                            new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        }
                    },
                },
                distributions = new object[]
                {
                    new { type = "SameRoom", param = 0, required = true, penalty = 0, classes = new[] { 1, 2 } },
                }
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));

            var (ind, byClass) = BuildSyntheticIndividual(metaPath, new[]
            {
                (1L, new[] { (BaseMon, 1) }),
                (2L, new[] { (BaseMon, 2) }),
                (3L, new[] { (BaseMon.AddDays(1), 1) }),
            });
            byClass[1][0].AvailableDomains.Add(new DomainValue { Date = BaseMon.AddDays(1), PairNumber = 1 });

            var parameters = new AlgorithmParams(new Dictionary<string, string>
            {
                ["ItcMetaFile"] = metaPath,
                ["ItcJointRoomEnabled"] = "true",
                ["ExtraItcOperators"] = "6",
            });
            ind.Setup(ind.Root, NullLogger.Instance, ind.UserFunctions, parameters);
            foreach (var arr in byClass.Values)
            {
                foreach (var t in arr)
                    ind.SetSlotAssignedGenetic(t, new DomainValue { Date = t.ScheduleSlot.Date, PairNumber = t.ScheduleSlot.PairNumber });
            }

            int before = ind.Estimate();
            ind.currentEstimation = before;
            Assert.Equal(1_000_000, before);
            int origRoom0 = ind._itcEvaluator!.GetChosenRoom(0);
            Assert.Equal(0, ind._itcEvaluator!.CurrentRoomConflicts);
            Assert.Equal(0, ind._itcEvaluator!.CurrentHardViolations);

            // Exclude series 2 and 3 so TryBestDomainMutation probes class 1 moving to (Tue, 1),
            // where room 1 is occupied by class 3 and room 2 breaks HardSameRoom with class 2 -> rejected & rolled back.
            var mut = ind.TryBestDomainMutation(
                before, minSeriesLength: -1, maxSeriesLength: 3,
                new HashSet<int> { 2, 3 }, out _, out _, out _, maxDomainCandidates: 0, itcMode: true);
            Assert.Null(mut);
            Assert.Equal(before, ind.Estimate());
            Assert.Equal(origRoom0, ind._itcEvaluator!.GetChosenRoom(0));
            Assert.Equal(0, ind._itcEvaluator!.CurrentRoomConflicts);
            Assert.Equal(0, ind._itcEvaluator!.CurrentHardViolations);

            // Also probe TryEvictChainMoveHeuristic on class 1 (should cleanly restore on failed/no-win move).
            var ev = ind.TryEvictChainMoveHeuristic(maxEvict: 4, targetSeriesId: 1, bypassJepa: true, mutateInPlace: true);
            Assert.Null(ev);
            Assert.Equal(before, ind.Estimate());
            Assert.Equal(origRoom0, ind._itcEvaluator!.GetChosenRoom(0));
            Assert.Equal(0, ind._itcEvaluator!.CurrentRoomConflicts);
            Assert.Equal(0, ind._itcEvaluator!.CurrentHardViolations);
            Assert.True(ind._itcEvaluator!.VerifyAgainstFull(out var err), err);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
        }
        finally
        {
            if (File.Exists(metaPath))
                File.Delete(metaPath);
        }
    }

    private static string? FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "itc2019-benchmark")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return null;
    }

    [Fact]
    public void RoomPolish_MovesClassToFreeCheaperRoom_KeepsRoomConfZeroAndHardSameRoomIntact()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-roompolish-{Guid.NewGuid():N}.json");
        try
        {
            // pair 1 = start 100. k1 = Mon, k2 = Tue, k3 = Wed, k4 = Thu (всі start 100).
            // A(1): Mon<->Tue, rooms {1:0, 2:3}. B(2): Mon, rooms {1:0, 2:5}.
            // C(3): Wed, D(4): Thu, hard SameRoom, rooms {1:4, 2:0}; room 2 недоступна Wed+Thu
            // -> C,D сидять у room 1 з pen=4, і polish НЕ має їх розвести (hard-група).
            var metaObj = new
            {
                instance = "roompolish-test",
                nrDays = 7,
                nrWeeks = 1,
                slotsPerDay = 288,
                baseDate = new[] { 2026, 9, 7 },
                starts = new[] { 100, 120, 140 },
                weights = new { time = 2, room = 1, distribution = 20, student = 0 },
                rooms = new Dictionary<string, object>
                {
                    ["1"] = new { id = 1, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                    ["2"] = new
                    {
                        id = 2,
                        capacity = 30,
                        unavailable = new[] { new { days = "0011000", start = 100, length = 15, weeks = "1" } },
                        travel = new Dictionary<string, int>()
                    },
                },
                classes = new object[]
                {
                    new
                    {
                        classId = 1, meetings = 1, hasRoom = true,
                        rooms = new[] { new { id = 1, penalty = 0 }, new { id = 2, penalty = 3 } },
                        times = new[]
                        {
                            new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 0 },
                            new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        }
                    },
                    new
                    {
                        classId = 2, meetings = 1, hasRoom = true,
                        rooms = new[] { new { id = 1, penalty = 0 }, new { id = 2, penalty = 5 } },
                        times = new[] { new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 0 } }
                    },
                    new
                    {
                        classId = 3, meetings = 1, hasRoom = true,
                        rooms = new[] { new { id = 1, penalty = 4 }, new { id = 2, penalty = 0 } },
                        times = new[] { new { days = "0010000", start = 100, length = 15, weeks = "1", penalty = 0 } }
                    },
                    new
                    {
                        classId = 4, meetings = 1, hasRoom = true,
                        rooms = new[] { new { id = 1, penalty = 4 }, new { id = 2, penalty = 0 } },
                        times = new[] { new { days = "0001000", start = 100, length = 15, weeks = "1", penalty = 0 } }
                    },
                },
                distributions = new object[]
                {
                    new { type = "SameRoom", param = 0, required = true, penalty = 0, classes = new[] { 3, 4 } },
                }
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));

            var (ind, byClass) = BuildSyntheticIndividual(metaPath, new[]
            {
                (1L, new[] { (BaseMon, 1) }),
                (2L, new[] { (BaseMon, 1) }),
                (3L, new[] { (BaseMon.AddDays(2), 1) }),
                (4L, new[] { (BaseMon.AddDays(3), 1) }),
            });

            int s0 = ind.Estimate(); // перший Estimate ліниво створює _itcEvaluator
            var eval = ind._itcEvaluator;
            Assert.NotNull(eval);
            Assert.True(eval!.JointRooms);
            Assert.True(eval.VerifyAgainstFull(out var err0), err0);
            var model = eval.Model;
            Assert.True(model.TryGetClassIdx(1L, out int ciA));
            Assert.True(model.TryGetClassIdx(2L, out int ciB));
            Assert.True(model.TryGetClassIdx(3L, out int ciC));
            Assert.True(model.TryGetClassIdx(4L, out int ciD));
            // Початково: A у room idx 0, B у room idx 1 (pen 5), C,D у room idx 0 (pen 4 кожен).
            Assert.Equal(0, eval.CurrentRoomConflicts);
            Assert.Equal(0, eval.GetChosenRoom(ciA));
            Assert.Equal(1, eval.GetChosenRoom(ciB));
            Assert.Equal(0, eval.GetChosenRoom(ciC));
            Assert.Equal(0, eval.GetChosenRoom(ciD));

            // Рухаємо A з Mon на Tue -> room idx 0 на Mon стає вільним, B лишається у room 1 (pen 5).
            byClass[1L][0].SetDomainRaw(BaseMon.AddDays(1), 1);
            int s1 = ind.Estimate();
            Assert.Equal(1, eval.GetChosenRoom(ciB));

            // B1 polish через Individual: B має переїхати у room 0 (pen 0), C/D не чіпає (hard SameRoom).
            bool improved = ind.TryRoomPolish(16, 1000);
            Assert.True(improved);
            Assert.Equal(0, eval.GetChosenRoom(ciB));
            Assert.Equal(eval.GetChosenRoom(ciC), eval.GetChosenRoom(ciD)); // hard-група ціла
            Assert.Equal(0, eval.GetChosenRoom(ciC)); // room 2 у Wed/Thu недоступна — лишились у room 1
            Assert.Equal(0, eval.CurrentRoomConflicts);
            int s2 = ind.Estimate();
            Assert.Equal(s1 + (int)model.WeightRoom * 5, s2); // рівно pen B: 5 * WeightRoom(1)
            Assert.Equal(s2, ind.currentEstimation); // TryRoomPolish оновив currentEstimation
            Assert.True(eval.VerifyAgainstFull(out var err1), err1);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
            // owner синхронізовано: кімната B у слоті = room id 1
            Assert.Equal(1L, byClass[2L][0].ScheduleSlot.Classroom!.Id);

            // Ідемпотентність: другий прохід не дає ходів і не змінює скор.
            Assert.False(ind.TryRoomPolish(16, 1000));
            Assert.Equal(s2, ind.Estimate());
            Assert.Equal(0, eval.CurrentRoomConflicts);
            Assert.True(eval.VerifyAgainstFull(out var err2), err2);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
        }
        finally
        {
            if (File.Exists(metaPath))
                File.Delete(metaPath);
        }
    }

    // ── OP:15 / OP:16 regression tests ────────────────────────────────────────
    //
    // These three pin the operators that exist specifically because a hard-saturated
    // ITC seed cannot be moved by single-class steps:
    //   (a) multi-hop room repair (depth >= 3) and the indivisibility of a hard
    //       SameRoom clique,
    //   (b) the atomic A<->B time swap where neither single move is legal,
    //   (c) the lexicographic feasibility repair.

    [Fact]
    public void RoomConflictRepairBfs_DepthThreeChain_EmptiesConflicts_WithZeroDrift()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-bfs-{Guid.NewGuid():N}.json");
        try
        {
            // Four classes share one time cell, so all four overlap each other.
            // A may only use room 1; B {1,2}; C {2,3}; D {3,4}. With A and B both in
            // room 1 the only repair is the chain B->2, C->3, D->4: three hops, and no
            // single-class move can do it because A has no second room and B's target
            // room is occupied by C.
            var metaObj = new
            {
                instance = "bfs-room-test",
                nrDays = 7,
                nrWeeks = 1,
                slotsPerDay = 288,
                baseDate = new[] { 2026, 9, 7 },
                starts = new[] { 100 },
                weights = new { time = 1, room = 1, distribution = 1, student = 0 },
                rooms = new Dictionary<string, object>
                {
                    ["1"] = new { id = 1, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                    ["2"] = new { id = 2, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                    ["3"] = new { id = 3, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                    ["4"] = new { id = 4, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                },
                classes = new object[]
                {
                    new
                    {
                        classId = 1, meetings = 1, hasRoom = true,
                        rooms = new[] { new { id = 1, penalty = 0 } },
                        times = new[] { new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 0 } }
                    },
                    new
                    {
                        classId = 2, meetings = 1, hasRoom = true,
                        rooms = new[] { new { id = 1, penalty = 0 }, new { id = 2, penalty = 0 } },
                        times = new[] { new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 0 } }
                    },
                    new
                    {
                        classId = 3, meetings = 1, hasRoom = true,
                        rooms = new[] { new { id = 2, penalty = 0 }, new { id = 3, penalty = 0 } },
                        times = new[] { new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 0 } }
                    },
                    new
                    {
                        classId = 4, meetings = 1, hasRoom = true,
                        rooms = new[] { new { id = 3, penalty = 0 }, new { id = 4, penalty = 0 } },
                        times = new[] { new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 0 } }
                    },
                },
                distributions = Array.Empty<object>()
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));

            var (ind2, byClass2) = BuildSyntheticIndividual(metaPath, new[]
            {
                (1L, new[] { (BaseMon, 1) }),
                (2L, new[] { (BaseMon, 1) }),
                (3L, new[] { (BaseMon, 1) }),
                (4L, new[] { (BaseMon, 1) }),
            });

            var parameters = new AlgorithmParams(new Dictionary<string, string>
            {
                ["ItcMetaFile"] = metaPath,
                ["ItcJointRoomEnabled"] = "true",
            });
            ind2.Setup(ind2.Root, NullLogger.Instance, ind2.UserFunctions, parameters);
            foreach (var arr in byClass2.Values)
                foreach (var t in arr)
                    ind2.SetSlotAssignedGenetic(t, new DomainValue { Date = t.ScheduleSlot.Date, PairNumber = t.ScheduleSlot.PairNumber });

            _ = ind2.Estimate();
            var eval2 = ind2._itcEvaluator!;
            Assert.NotNull(eval2);
            Assert.Equal(0, eval2.CurrentRoomConflicts);

            // Force A and B into room 1, C into room 2, D into room 3.
            int k = eval2.GetChosenTime(0);
            int k2 = eval2.GetChosenTime(1);
            int k3 = eval2.GetChosenTime(2);
            int k4 = eval2.GetChosenTime(3);
            eval2.ApplyClassStatesExact(new[]
            {
                (0, k, 0),
                (1, k2, 0),
                (2, k3, 1),
                (3, k4, 2),
            });
            _ = ind2.Estimate();
            Assert.True(eval2.CurrentRoomConflicts > 0, "test setup must start from a room conflict");

            long removed = eval2.RunRoomConflictRepairBfs(5, 64);
            _ = ind2.Estimate();

            var dbg = string.Join(",", Enumerable.Range(0, 4).Select(ci =>
                $"{ci}:k{eval2.GetChosenTime(ci)}:r{eval2.GetChosenRoom(ci)}"));
            Assert.True(removed > 0, $"chain repair must remove at least one conflict; conf={eval2.CurrentRoomConflicts} rooms=[{dbg}]");
            Assert.Equal(0, eval2.CurrentRoomConflicts);
            // The three-hop result: A keeps room 1, B gets 2, C gets 3, D gets 4.
            Assert.Equal(0, eval2.GetChosenRoom(0));
            Assert.Equal(1, eval2.GetChosenRoom(1));
            Assert.Equal(2, eval2.GetChosenRoom(2));
            Assert.Equal(3, eval2.GetChosenRoom(3));
            Assert.True(eval2.VerifyAgainstFull(out var bfsErr), bfsErr);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
        }
        finally
        {
            if (File.Exists(metaPath))
                File.Delete(metaPath);
        }
    }

    [Fact]
    public void ItcTimeSwap_SwapsMutuallyHardBlockedPair_Atomically_WithZeroDrift()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-swap-{Guid.NewGuid():N}.json");
        try
        {
            // A (class 1) sits on Mon with time penalty 5 and would rather be on Tue
            // (penalty 0); B (class 2) sits on Tue. Hard NotOverlap forbids A and B on
            // the same time, so neither single move is legal: A->Tue breaks the pair,
            // B->Mon breaks the pair. Only moving both at once works, and it pays back
            // the 5-unit time penalty.
            var metaObj = new
            {
                instance = "swap-test",
                nrDays = 7,
                nrWeeks = 1,
                slotsPerDay = 288,
                baseDate = new[] { 2026, 9, 7 },
                starts = new[] { 100 },
                weights = new { time = 2, room = 1, distribution = 1, student = 0 },
                rooms = new Dictionary<string, object>(),
                classes = new object[]
                {
                    new
                    {
                        classId = 1, meetings = 1, hasRoom = false, rooms = Array.Empty<object>(),
                        times = new[]
                        {
                            new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 5 },
                            new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        }
                    },
                    new
                    {
                        classId = 2, meetings = 1, hasRoom = false, rooms = Array.Empty<object>(),
                        times = new[]
                        {
                            new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                            new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        }
                    },
                },
                distributions = new object[]
                {
                    new { type = "NotOverlap", param = 0, required = true, penalty = 0, classes = new[] { 1, 2 } },
                }
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));

            var (ind3, byClass3) = BuildSyntheticIndividual(metaPath, new[]
            {
                (1L, new[] { (BaseMon, 1) }),
                (2L, new[] { (BaseMon.AddDays(1), 1) }),
            });

            var parameters = new AlgorithmParams(new Dictionary<string, string>
            {
                ["ItcMetaFile"] = metaPath,
                ["ItcJointRoomEnabled"] = "true",
                ["ItcTimeSwapEnabled"] = "true",
            });
            ind3.Setup(ind3.Root, NullLogger.Instance, ind3.UserFunctions, parameters);
            foreach (var arr in byClass3.Values)
                foreach (var t in arr)
                    ind3.SetSlotAssignedGenetic(t, new DomainValue { Date = t.ScheduleSlot.Date, PairNumber = t.ScheduleSlot.PairNumber });

            int before = ind3.Estimate();
            ind3.currentEstimation = before;
            var eval3 = ind3._itcEvaluator!;
            Assert.Equal(0, eval3.CurrentHardViolations);
            var model3 = eval3.Model;
            var dayA0 = model3.GetCandidateFirstDomain(eval3.GetChosenTime(0)).Date.Date;
            var dayB0 = model3.GetCandidateFirstDomain(eval3.GetChosenTime(1)).Date.Date;
            Assert.NotEqual(dayA0, dayB0);

            var swapped = ind3.TryItcTimeSwap(budgetMs: 500, hotClassLimit: 8, candLimitPerClass: 48,
                allowNeutral: false, mutateInPlace: true);

            Assert.NotNull(swapped);
            int after = ind3.Estimate();
            Assert.True(after > before, $"swap must improve: {before} -> {after}");
            // A took B's old day and B took A's: the exchange really happened.
            var dayA1 = model3.GetCandidateFirstDomain(eval3.GetChosenTime(0)).Date.Date;
            var dayB1 = model3.GetCandidateFirstDomain(eval3.GetChosenTime(1)).Date.Date;
            Assert.Equal(dayB0, dayA1);
            Assert.Equal(dayA0, dayB1);
            // The hard pair is still satisfied and nothing drifted.
            Assert.Equal(0, eval3.CurrentHardViolations);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
            Assert.True(eval3.VerifyAgainstFull(out var swapErr), swapErr);
        }
        finally
        {
            if (File.Exists(metaPath))
                File.Delete(metaPath);
        }
    }

    [Fact]
    public void ItcFeasibilityRepair_TurnsHardSameRoomAndRoomConflictsIntoFeasible_WithZeroDrift()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-repair-{Guid.NewGuid():N}.json");
        try
        {
            // Classes 1 and 2 are a hard SameRoom pair and sit on different days, which
            // is what the constraint means in practice: share a room, never the time.
            // Class 3 overlaps class 1 on Monday. Three rooms, so a feasible assignment
            // exists and the repair has to find it from a deliberately broken state.
            var metaObj = new
            {
                instance = "repair-test",
                nrDays = 7,
                nrWeeks = 1,
                slotsPerDay = 288,
                baseDate = new[] { 2026, 9, 7 },
                starts = new[] { 100 },
                weights = new { time = 1, room = 1, distribution = 10, student = 0 },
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
                        classId = 1, meetings = 1, hasRoom = true,
                        rooms = new[] { new { id = 1, penalty = 0 }, new { id = 2, penalty = 0 }, new { id = 3, penalty = 0 } },
                        times = new[]
                        {
                            new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 0 },
                            new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        }
                    },
                    new
                    {
                        classId = 2, meetings = 1, hasRoom = true,
                        rooms = new[] { new { id = 1, penalty = 0 }, new { id = 2, penalty = 0 }, new { id = 3, penalty = 0 } },
                        times = new[]
                        {
                            new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 0 },
                            new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        }
                    },
                    new
                    {
                        classId = 3, meetings = 1, hasRoom = true,
                        rooms = new[] { new { id = 1, penalty = 0 }, new { id = 2, penalty = 0 }, new { id = 3, penalty = 0 } },
                        times = new[] { new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 0 } }
                    },
                },
                distributions = new object[]
                {
                    new { type = "SameRoom", param = 0, required = true, penalty = 0, classes = new[] { 1, 2 } },
                }
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));

            var (ind4, byClass4) = BuildSyntheticIndividual(metaPath, new[]
            {
                (1L, new[] { (BaseMon, 1) }),
                (2L, new[] { (BaseMon.AddDays(1), 1) }),
                (3L, new[] { (BaseMon, 1) }),
            });

            var parameters = new AlgorithmParams(new Dictionary<string, string>
            {
                ["ItcMetaFile"] = metaPath,
                ["ItcJointRoomEnabled"] = "true",
                ["ItcFeasibilityRepairEnabled"] = "true",
            });
            ind4.Setup(ind4.Root, NullLogger.Instance, ind4.UserFunctions, parameters);
            foreach (var arr in byClass4.Values)
                foreach (var t in arr)
                    ind4.SetSlotAssignedGenetic(t, new DomainValue { Date = t.ScheduleSlot.Date, PairNumber = t.ScheduleSlot.PairNumber });

            _ = ind4.Estimate();
            var eval4 = ind4._itcEvaluator!;
            Assert.NotNull(eval4);

            // Broken state: the SameRoom pair lands in different rooms, and class 3 is
            // dropped into the class-1 room so a second (room) conflict appears.
            int k1 = eval4.GetChosenTime(0);
            int k2 = eval4.GetChosenTime(1);
            int k3 = eval4.GetChosenTime(2);
            eval4.ApplyClassStatesExact(new[]
            {
                (0, k1, 0),
                (1, k2, 1),
                (2, k3, 0),
            });
            _ = ind4.Estimate();
            Assert.True(eval4.CurrentHardViolations > 0, "setup must split the hard SameRoom pair");
            Assert.True(eval4.CurrentRoomConflicts > 0, "setup must start from a room conflict");

            bool repaired = ind4.TryItcFeasibilityRepair(budgetMs: 500, maxPasses: 6);
            _ = ind4.Estimate();

            string state = $"hard={eval4.CurrentHardViolations} conf={eval4.CurrentRoomConflicts}" +
                           $" rooms=[{eval4.GetChosenRoom(0)},{eval4.GetChosenRoom(1)},{eval4.GetChosenRoom(2)}]";
            Assert.True(repaired, $"the repair must report a change; {state}");
            Assert.True(eval4.CurrentHardViolations == 0, state);
            Assert.True(eval4.CurrentRoomConflicts == 0, state);
            // Indivisibility of the hard SameRoom clique: both members end in ONE room.
            Assert.True(eval4.GetChosenRoom(0) == eval4.GetChosenRoom(1), state);
            Assert.True(eval4.VerifyAgainstFull(out var repErr), repErr);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
            // A feasible schedule is a no-op for the operator: the gate must short-circuit.
            Assert.False(ind4.TryItcFeasibilityRepair(budgetMs: 500, maxPasses: 6));
        }
        finally
        {
            if (File.Exists(metaPath))
                File.Delete(metaPath);
        }
    }

    /// <summary>
    /// Pins our <c>Precedence</c> semantics against the reference formula in
    /// <c>itc2019-benchmark/tools/score.py</c> (pair_violated, branch "Precedence"):
    ///
    ///   wa = first set week bit of A, wb = first set week bit of B
    ///   if wa != wb: violated = not (wa &lt; wb)
    ///   else da/db = first set day bit; if da != db: violated = not (da &lt; db)
    ///   else violated = not (A.start + A.length &lt;= B.start)
    ///
    /// This matters because iku-fal17 reports 155 Precedence hits in the official
    /// scorer; if our model disagreed here, the ITC objective would be optimising a
    /// different instance than the one being scored.
    /// </summary>
    [Fact]
    public void Precedence_MatchesScorePyFormula_ForHardAndSoft()
    {
        foreach (var required in new[] { true, false })
        {
            ItcIncrementalEvaluator.ResetProfiling();
            var metaPath = Path.Combine(Path.GetTempPath(), $"itc-prec-{Guid.NewGuid():N}.json");
            try
            {
                const int penalty = 7;
                var metaObj = new
                {
                    instance = "precedence-test",
                    nrDays = 7,
                    nrWeeks = 1,
                    slotsPerDay = 288,
                    baseDate = new[] { 2026, 9, 7 },
                    starts = new[] { 100, 120 },
                    weights = new { time = 1, room = 1, distribution = 3, student = 0 },
                    rooms = new Dictionary<string, object>(),
                    classes = new object[]
                    {
                        new
                        {
                            classId = 1, meetings = 1, hasRoom = false, rooms = Array.Empty<object>(),
                            times = new[]
                            {
                                new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 0 },
                                new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                            }
                        },
                        new
                        {
                            classId = 2, meetings = 1, hasRoom = false, rooms = Array.Empty<object>(),
                            times = new[]
                            {
                                new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 0 },
                                new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                                new { days = "1000000", start = 120, length = 15, weeks = "1", penalty = 0 },
                            }
                        },
                    },
                    distributions = new object[]
                    {
                        new { type = "Precedence", param = 0, required, penalty, classes = new[] { 1, 2 } },
                    }
                };
                File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));

                var (ind, byClass) = BuildSyntheticIndividual(metaPath, new[]
                {
                    (1L, new[] { (BaseMon, 1) }),
                    (2L, new[] { (BaseMon.AddDays(1), 1) }),
                });

                var parameters = new AlgorithmParams(new Dictionary<string, string>
                {
                    ["ItcMetaFile"] = metaPath,
                    ["ItcJointRoomEnabled"] = "false",
                });
                ind.Setup(ind.Root, NullLogger.Instance, ind.UserFunctions, parameters);
                foreach (var arr in byClass.Values)
                    foreach (var t in arr)
                        ind.SetSlotAssignedGenetic(t, new DomainValue { Date = t.ScheduleSlot.Date, PairNumber = t.ScheduleSlot.PairNumber });

                _ = ind.Estimate();
                var eval = ind._itcEvaluator!;
                var model = eval.Model;
                Assert.NotNull(eval);

                int kMon1 = model.FindCandidateForFirstDomain(0, BaseMon, 1);
                int kTue1 = model.FindCandidateForFirstDomain(0, BaseMon.AddDays(1), 1);
                int kMon2 = model.FindCandidateForFirstDomain(1, BaseMon, 1);
                int kTue2 = model.FindCandidateForFirstDomain(1, BaseMon.AddDays(1), 1);
                int kMon2Late = model.FindCandidateForFirstDomain(1, BaseMon, 2);
                Assert.True(kMon1 >= 0 && kTue1 >= 0 && kMon2 >= 0 && kTue2 >= 0 && kMon2Late >= 0);

                // score.py evaluates the pair on (week, then day, then start).
                int Violations(int k1, int k2)
                {
                    eval.ApplyClassStatesExact(new[] { (0, k1, -1), (1, k2, -1) });
                    _ = ind.Estimate();
                    return required
                        ? (int)eval.HardPenaltyTotal
                        : (int)(eval.SoftDistPenalty / penalty);
                }

                // Branch 3 (same week, same day): A ends before B starts -> not violated.
                Assert.Equal(0, Violations(kMon1, kMon2Late));
                // Branch 3, A and B start together so A does not end before B -> violated.
                Assert.Equal(1, Violations(kMon1, kMon2));
                // Branch 2 (same week, different day): Mon(0) < Tue(1) -> fine,
                // Tue(1) < Mon(0) is false -> violated.
                Assert.Equal(0, Violations(kMon1, kTue2));
                Assert.Equal(1, Violations(kTue1, kMon2));
                // Branch 1 (different weeks) is not exercised here: nrWeeks = 1.

                Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
                Assert.True(eval.VerifyAgainstFull(out var err), err);
            }
            finally
            {
                if (File.Exists(metaPath))
                    File.Delete(metaPath);
            }
        }
    }

    [Fact]
    public void ItcTimeSwap_PairPath_RejectsWorseningSwapWithoutSlack_AndAcceptsItWithinSlack()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-slack-{Guid.NewGuid():N}.json");
        try
        {
            // A sits on Mon (pen 4) and would rather be on Tue (pen 0); B sits on Tue (pen 0)
            // and its only other time is Mon at pen 7. Hard NotOverlap forbids them sharing a
            // day, so the only legal move is the exchange A<->B, and that exchange loses 3
            // time units (6 score at weight 2). Before the fix the pair path never consulted
            // acceptSlack at all, so the plateau acceptance had nothing to accept
            // (measured slackWins=0 over a full 60 s lums run). A carries a non-zero penalty
            // so it shows up in CollectLiveHotspots as an anchor.
            var metaObj = new
            {
                instance = "slack-swap-test",
                nrDays = 7,
                nrWeeks = 1,
                slotsPerDay = 288,
                baseDate = new[] { 2026, 9, 7 },
                starts = new[] { 100 },
                weights = new { time = 2, room = 1, distribution = 1, student = 0 },
                rooms = new Dictionary<string, object>(),
                classes = new object[]
                {
                    new
                    {
                        classId = 1, meetings = 1, hasRoom = false, rooms = Array.Empty<object>(),
                        times = new[]
                        {
                            new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 4 },
                            new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        }
                    },
                    new
                    {
                        classId = 2, meetings = 1, hasRoom = false, rooms = Array.Empty<object>(),
                        times = new[]
                        {
                            new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                            new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 7 },
                        }
                    },
                },
                distributions = new object[]
                {
                    new { type = "NotOverlap", param = 0, required = true, penalty = 0, classes = new[] { 1, 2 } },
                }
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));

            var (ind, byClass) = BuildSyntheticIndividual(metaPath, new[]
            {
                (1L, new[] { (BaseMon, 1) }),
                (2L, new[] { (BaseMon.AddDays(1), 1) }),
            });

            var parameters = new AlgorithmParams(new Dictionary<string, string>
            {
                ["ItcMetaFile"] = metaPath,
                ["ItcJointRoomEnabled"] = "true",
                ["ItcTimeSwapEnabled"] = "true",
            });
            ind.Setup(ind.Root, NullLogger.Instance, ind.UserFunctions, parameters);
            foreach (var arr in byClass.Values)
                foreach (var t in arr)
                    ind.SetSlotAssignedGenetic(t, new DomainValue { Date = t.ScheduleSlot.Date, PairNumber = t.ScheduleSlot.PairNumber });

            int before = ind.Estimate();
            ind.currentEstimation = before;
            var eval = ind._itcEvaluator!;
            Assert.Equal(0, eval.CurrentHardViolations);

            // Monotone call: the exchange loses 6, so nothing may move.
            var rejected = ind.TryItcTimeSwap(budgetMs: 500, hotClassLimit: 8, candLimitPerClass: 48,
                allowNeutral: true, mutateInPlace: true, acceptSlack: 0);
            Assert.Null(rejected);
            Assert.Equal(before, ind.Estimate());
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);

            // With a slack of 12 the same -6 step is inside the band and must be taken.
            long slackWinsBefore = Individual.ItcSwapSlackWins;
            var accepted = ind.TryItcTimeSwap(budgetMs: 500, hotClassLimit: 8, candLimitPerClass: 48,
                allowNeutral: true, mutateInPlace: true, acceptSlack: 12);
            Assert.True(accepted != null, $"slack swap must be taken: {Individual.ItcSwapTelemetry()}");
            int after = ind.Estimate();
            Assert.True(after < before, $"the slack step must actually lose score: {before} -> {after}");
            Assert.True(before - after <= 12, $"loss {before - after} must stay inside the slack");
            Assert.True(Individual.ItcSwapSlackWins > slackWinsBefore,
                "the accepted step must be reported as a slack win");
            Assert.Equal(0, eval.CurrentHardViolations);
            Assert.Equal(0, eval.CurrentRoomConflicts);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
            Assert.True(eval.VerifyAgainstFull(out var err), err);
        }
        finally
        {
            if (File.Exists(metaPath))
                File.Delete(metaPath);
        }
    }

    [Fact]
    public void ItcRuinRecreate_EitherCommitsFeasibleState_OrRestoresExactly_WithZeroDrift()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-ruin-{Guid.NewGuid():N}.json");
        try
        {
            // One room, four classes, all in the same time cell: a room cluster with an
            // unavoidable rebuild. The ruin may or may not pay, but it must never leave a
            // half-applied state behind.
            var metaObj = new
            {
                instance = "ruin-test",
                nrDays = 7,
                nrWeeks = 1,
                slotsPerDay = 288,
                baseDate = new[] { 2026, 9, 7 },
                starts = new[] { 100 },
                weights = new { time = 1, room = 1, distribution = 1, student = 0 },
                rooms = new Dictionary<string, object>
                {
                    ["1"] = new { id = 1, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                    ["2"] = new { id = 2, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                },
                classes = new object[]
                {
                    RoomClass(1, 0, 0), RoomClass(2, 0, 0), RoomClass(3, 3, 0), RoomClass(4, 3, 0),
                },
                distributions = Array.Empty<object>()
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));

            var (ind, byClass) = BuildSyntheticIndividual(metaPath, new[]
            {
                (1L, new[] { (BaseMon, 1) }),
                (2L, new[] { (BaseMon.AddDays(1), 1) }),
                (3L, new[] { (BaseMon, 2) }),
                (4L, new[] { (BaseMon.AddDays(1), 2) }),
            });

            var parameters = new AlgorithmParams(new Dictionary<string, string>
            {
                ["ItcMetaFile"] = metaPath,
                ["ItcJointRoomEnabled"] = "true",
                ["ItcTimeSwapEnabled"] = "true",
                ["ItcRuinRecreateEnabled"] = "true",
            });
            ind.Setup(ind.Root, NullLogger.Instance, ind.UserFunctions, parameters);
            foreach (var arr in byClass.Values)
                foreach (var t in arr)
                {
                    t.ScheduleSlot.Classroom = null;
                    ind.SetSlotAssignedGenetic(t, new DomainValue { Date = t.ScheduleSlot.Date, PairNumber = t.ScheduleSlot.PairNumber });
                }

            int before = ind.Estimate();
            ind.currentEstimation = before;
            var eval = ind._itcEvaluator!;
            long hardBefore = eval.CurrentHardViolations;
            long confBefore = eval.CurrentRoomConflicts;
            var slotsBefore = ind.Slots.Values
                .Where(t => t.IsAssigned)
                .Select(t => (Id: t.ScheduleSlot.GroupSubject.Id, Day: t.ScheduleSlot.Date,
                              Pair: t.ScheduleSlot.PairNumber, Room: t.ScheduleSlot.Classroom?.Id))
                .OrderBy(x => x.Id).ThenBy(x => x.Day).ThenBy(x => x.Pair)
                .ToList();

            var outcome = ind.TryItcRuinRecreate(minClasses: 2, maxClasses: 4, maxLoss: 1000, new Random(7));

            // Whatever the verdict, the schedule stays feasible-or-better and the incremental
            // evaluator must still agree with a full recomputation.
            Assert.True(eval.CurrentHardViolations <= hardBefore,
                $"ruin must not add hard violations: {hardBefore} -> {eval.CurrentHardViolations}");
            Assert.True(eval.CurrentRoomConflicts <= confBefore,
                $"ruin must not add room conflicts: {confBefore} -> {eval.CurrentRoomConflicts}");
            if (outcome == null)
            {
                // Exact rollback: same score and the same (time, room) per meeting.
                Assert.Equal(before, ind.Estimate());
                var slotsAfter = ind.Slots.Values
                    .Where(t => t.IsAssigned)
                    .Select(t => (Id: t.ScheduleSlot.GroupSubject.Id, Day: t.ScheduleSlot.Date,
                                  Pair: t.ScheduleSlot.PairNumber, Room: t.ScheduleSlot.Classroom?.Id))
                    .OrderBy(x => x.Id).ThenBy(x => x.Day).ThenBy(x => x.Pair)
                    .ToList();
                Assert.Equal(slotsBefore, slotsAfter);
            }
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
            Assert.True(eval.VerifyAgainstFull(out var err), err);
        }
        finally
        {
            if (File.Exists(metaPath))
                File.Delete(metaPath);
        }
    }

    [Fact]
    public void RoomExport_StaysComplete_WhenNoOperatorWroteRoomsAndScoreNeverImproved()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-roomexport2-{Guid.NewGuid():N}.json");
        try
        {
            // iku-fal17 shape: a seed with zero classrooms. The branch may finish without a
            // single improving move (bestEstimate == baseEstimate), and only room-writing
            // operators ever fill ScheduleSlot.Classroom. The sync before export must not be
            // gated on "the branch improved", or the run JSON carries 0 of 33600 rooms and
            // score.py scores a roomless schedule.
            var metaObj = new
            {
                instance = "room-export-no-improve",
                nrDays = 7,
                nrWeeks = 1,
                slotsPerDay = 288,
                baseDate = new[] { 2026, 9, 7 },
                starts = new[] { 100 },
                weights = new { time = 1, room = 1, distribution = 1, student = 0 },
                rooms = new Dictionary<string, object>
                {
                    ["1"] = new { id = 1, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                    ["2"] = new { id = 2, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                    ["3"] = new { id = 3, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                },
                classes = new object[] { RoomClass(1, 0, 0), RoomClass(2, 0, 0), RoomClass(3, 0, 0) },
                distributions = Array.Empty<object>()
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));

            var (ind, byClass) = BuildSyntheticIndividual(metaPath, new[]
            {
                (1L, new[] { (BaseMon, 1) }),
                (2L, new[] { (BaseMon.AddDays(1), 1) }),
                (3L, new[] { (BaseMon.AddDays(2), 1) }),
            });

            var parameters = new AlgorithmParams(new Dictionary<string, string>
            {
                ["ItcMetaFile"] = metaPath,
                ["ItcJointRoomEnabled"] = "true",
            });
            ind.Setup(ind.Root, NullLogger.Instance, ind.UserFunctions, parameters);

            int baseScore = ind.Estimate();
            ind.currentEstimation = baseScore;
            var eval = ind._itcEvaluator!;

            // The branch never improves: this is the exact situation where the room sync used
            // to be skipped, because it sat inside `if (bestEstimate > baseEstimate)`.
            Assert.Equal(baseScore, ind.Estimate());

            // Root invariant (the fix in SyncAllFromOwner): a seed with zero classrooms still
            // leaves the DTO holding every room the evaluator assigned, from iteration 0.
            eval.RoomExportCounts(out int withRoomAtStart, out int needRoomAtStart);
            Assert.True(needRoomAtStart > 0);
            Assert.Equal(needRoomAtStart, withRoomAtStart);

            // Still guard the export hole: a branch that somehow lost the rooms must recover
            // them before the run JSON is written.
            foreach (var arr in byClass.Values)
                foreach (var t in arr)
                {
                    t.ScheduleSlot.Classroom = null;
                    ind.SetSlotAssignedGenetic(t, new DomainValue { Date = t.ScheduleSlot.Date, PairNumber = t.ScheduleSlot.PairNumber });
                }

            eval.RoomExportCounts(out int withRoomBefore, out int needRoom);
            Assert.True(needRoom > 0);
            Assert.True(withRoomBefore < needRoom, $"precondition: the slots still carry no rooms (withRoom={withRoomBefore} need={needRoom})");

            eval.ApplyRoomsToOwnerAndRebuildIndex();
            eval.RoomExportCounts(out int withRoom, out int needRoomAfter);

            Assert.Equal(needRoomAfter, withRoom);
            Assert.Equal(0, eval.CurrentRoomConflicts);
            Assert.True(eval.VerifyAgainstFull(out var err), err);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);

            // Every owner slot carries exactly the evaluator's room for its class, and the
            // owner's assignedClassrooms index agrees with the evaluator (the drift probe).
            for (int ci = 0; ci < 3; ci++)
            {
                var expected = eval.GetRoomDto(eval.GetChosenRoom(ci));
                foreach (var t in eval.GetClassTrackers(ci))
                {
                    if (!t.IsAssigned)
                        continue;
                    Assert.Same(expected, t.ScheduleSlot.Classroom);
                }
            }
            Assert.True(eval.CheckOwnerRoomIndex(out var indexErr), indexErr);
        }
        finally
        {
            if (File.Exists(metaPath))
                File.Delete(metaPath);
        }
    }

    /// <summary>
    /// The invariant the whole ITC path assumes, and the one that was broken from iteration 0:
    /// <c>assignedClassrooms</c> and every <c>ScheduleSlot.Classroom</c> must describe the same
    /// placement the evaluator holds. The drift used to be created by the initial room pass
    /// (rooms in the evaluator, null in the DTO) and then by ordinary time moves, which left the
    /// index keyed on the old (date, pair).
    /// </summary>
    [Fact]
    public void RoomIndex_MatchesEvaluator_AtStartAndAfterTimeMovesSwapPolishAndRuin()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        Individual.ResetItcTelemetry();
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-idx-invariant-{Guid.NewGuid():N}.json");
        try
        {
            var metaObj = new
            {
                instance = "index-invariant",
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
                classes = new object[]
                {
                    RoomClass(1, 0, 0), RoomClass(2, 0, 0), RoomClass(3, 6, 0), RoomClass(4, 6, 0),
                },
                distributions = new object[]
                {
                    new { type = "SameRoom", param = 0, required = true, penalty = 0, classes = new[] { 1, 2 } },
                }
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));

            var (ind, byClass) = BuildSyntheticIndividual(metaPath, new[]
            {
                (1L, new[] { (BaseMon, 1) }),
                (2L, new[] { (BaseMon.AddDays(1), 1) }),
                (3L, new[] { (BaseMon.AddDays(2), 1) }),
                (4L, new[] { (BaseMon.AddDays(3), 1) }),
            });

            int s0 = ind.Estimate();
            ind.currentEstimation = s0;
            var eval = ind._itcEvaluator!;

            // Iteration 0: the seed carries no classrooms at all, yet every slot must already
            // hold the room the evaluator picked.
            Assert.True(eval.CheckOwnerRoomIndex(out var startErr), startErr);
            for (int ci = 0; ci < 4; ci++)
            {
                var expected = eval.GetRoomDto(eval.GetChosenRoom(ci));
                foreach (var t in eval.GetClassTrackers(ci))
                {
                    if (!t.IsAssigned) continue;
                    Assert.Same(expected, t.ScheduleSlot.Classroom);
                }
            }

            // A time move of an assigned slot must carry its room-index entry along: the key is
            // (date, pair, room), so a stale key is what made the next re-assign throw.
            byClass[3L][0].SetDomainRaw(BaseMon.AddDays(2), 2);
            ind.currentEstimation = ind.Estimate();
            eval.SyncOwnerRoomsFromEvaluator(forceIndexRebuild: true);
            Assert.True(eval.CheckOwnerRoomIndex(out var moveErr), moveErr);

            // Room polish, then a pair swap, then a ruin: each operator has to leave the index
            // and the DTO in the evaluator's state.
            ind.TryRoomPolish(16, 1000);
            eval.SyncOwnerRoomsFromEvaluator(forceIndexRebuild: true);
            Assert.True(eval.CheckOwnerRoomIndex(out var polishErr), polishErr);

            ind.TryItcTimeSwap(budgetMs: 50, allowNeutral: true, mutateInPlace: true, acceptSlack: 1000);
            eval.SyncOwnerRoomsFromEvaluator(forceIndexRebuild: true);
            Assert.True(eval.CheckOwnerRoomIndex(out var swapErr), swapErr);

            ind.TryItcRuinRecreate(minClasses: 2, maxClasses: 4, maxLoss: 100_000, new Random(7));
            eval.SyncOwnerRoomsFromEvaluator(forceIndexRebuild: true);
            Assert.True(eval.CheckOwnerRoomIndex(out var ruinErr), ruinErr);

            eval.RoomExportCounts(out int withRoom, out int needRoom);
            Assert.Equal(needRoom, withRoom);
            Assert.Equal(0, eval.CurrentRoomConflicts);
            Assert.True(eval.VerifyAgainstFull(out var fullErr), fullErr);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
        }
        finally
        {
            if (File.Exists(metaPath))
                File.Delete(metaPath);
        }
    }

    // ── OP:18 leak fix (fast3: 18–30 failures / 46k probes, first=OP:18) ────────────────

    [Fact]
    public void RoomPolish_LeavesRoomIndexConsistent_WithoutFullRebuild()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-polishidx-{Guid.NewGuid():N}.json");
        try
        {
            var metaObj = new
            {
                instance = "polish-index-test",
                nrDays = 7,
                nrWeeks = 1,
                slotsPerDay = 288,
                baseDate = new[] { 2026, 9, 7 },
                starts = new[] { 100 },
                weights = new { time = 1, room = 1, distribution = 1, student = 0 },
                rooms = new Dictionary<string, object>
                {
                    ["1"] = new { id = 1, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                    ["2"] = new { id = 2, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                },
                classes = new object[]
                {
                    RoomClass(1, 0, 50),
                    RoomClass(2, 0, 50),
                    RoomClass(3, 50, 0),
                    RoomClass(4, 50, 0),
                },
                distributions = Array.Empty<object>(),
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));

            var (ind, _) = BuildSyntheticIndividual(metaPath, new[]
            {
                (1L, new[] { (BaseMon, 1) }),
                (2L, new[] { (BaseMon, 1) }),
                (3L, new[] { (BaseMon.AddDays(1), 1) }),
                (4L, new[] { (BaseMon.AddDays(1), 1) }),
            });

            var parameters = new AlgorithmParams(new Dictionary<string, string>
            {
                ["ItcMetaFile"] = metaPath,
                ["ItcJointRoomEnabled"] = "true",
            });
            ind.Setup(ind.Root, NullLogger.Instance, ind.UserFunctions, parameters);
            _ = ind.Estimate();
            var eval = ind._itcEvaluator!;

            // No SyncOwnerRoomsFromEvaluator(forceIndexRebuild: true) in between on purpose:
            // the probe has to see the index exactly as TryRoomPolish left it. A full rebuild
            // would mask the leak (and cost O(N) on every call — the −34 % iterations of 20c71c0).
            for (int i = 0; i < 3; i++)
            {
                ind.TryRoomPolish(16, 1000);
                Assert.True(eval.CheckOwnerRoomIndex(out var err), $"after polish #{i}: {err}");
            }
            Assert.Equal(0, eval.CurrentRoomConflicts);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
        }
        finally
        {
            if (File.Exists(metaPath))
                File.Delete(metaPath);
        }
    }

    // ── OP:19 JEPA-guided coupled multi-clique LNS ──────────────────────────────────────

    /// <summary>
    /// Дві НЕперетинні SameDays-кліки C1={1,2} і C2={3,4} тримають одна одній аудиторії: клас 1
    /// і клас 3 ділять R1, клас 2 і клас 4 — R2, тому жоден поодинокий хід неможливий (у класа
    /// 1 на Mon обидві кімнати зайняті C2, у класа 3 на Tue — C1). Спільне зняття U = C1 ∪ C2 і
    /// переїзд обох клік у їхні дешеві дні дає строгий виграш 4 × 50 = 200.
    /// </summary>
    [Theory]
    [InlineData("random")]
    [InlineData("jepa")]
    public void MultiCliqueLns_SwapsTwoMutuallyBlockingCliques_WithZeroDrift(string mode)
    {
        ItcIncrementalEvaluator.ResetProfiling();
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-multiclique-{mode}-{Guid.NewGuid():N}.json");
        try
        {
            object CliqueClass(long id, int monPen, int tuePen, int room) => new
            {
                classId = id,
                meetings = 1,
                hasRoom = true,
                rooms = new[] { new { id = room, penalty = 0 } },
                times = new[]
                {
                    new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = monPen },
                    new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = tuePen },
                },
            };

            var metaObj = new
            {
                instance = $"multiclique-{mode}",
                nrDays = 7,
                nrWeeks = 1,
                slotsPerDay = 288,
                baseDate = new[] { 2026, 9, 7 },
                starts = new[] { 100 },
                weights = new { time = 1, room = 1, distribution = 1, student = 0 },
                rooms = new Dictionary<string, object>
                {
                    ["1"] = new { id = 1, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                    ["2"] = new { id = 2, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                },
                classes = new object[]
                {
                    CliqueClass(1, 0, 50, 1),
                    CliqueClass(2, 0, 50, 2),
                    CliqueClass(3, 50, 0, 1),
                    CliqueClass(4, 50, 0, 2),
                },
                distributions = new object[]
                {
                    new { type = "SameDays", classes = new[] { 1L, 2L }, required = false, penalty = 10, param = 0 },
                    new { type = "SameDays", classes = new[] { 3L, 4L }, required = false, penalty = 10, param = 0 },
                },
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));

            // Seed: C1 (the cheap-Monday clique) sits on Tuesday, C2 (cheap-Tuesday) on Monday.
            var (ind, byClass) = BuildSyntheticIndividual(metaPath, new[]
            {
                (1L, new[] { (BaseMon.AddDays(1), 1) }),
                (2L, new[] { (BaseMon.AddDays(1), 1) }),
                (3L, new[] { (BaseMon, 1) }),
                (4L, new[] { (BaseMon, 1) }),
            });

            var parameters = new AlgorithmParams(new Dictionary<string, string>
            {
                ["ItcMetaFile"] = metaPath,
                ["ItcJointRoomEnabled"] = "true",
                ["ItcMultiCliqueMode"] = mode,
                ["ItcMultiCliquePeriod"] = "1",
                ["ItcMultiCliqueBudgetMs"] = "200",
            });
            ind.Setup(ind.Root, NullLogger.Instance, ind.UserFunctions, parameters);
            OnlineRuinJepa.Reset(parameters);

            int before = ind.Estimate();
            var eval = ind._itcEvaluator!;
            Assert.Equal(0, eval.CurrentRoomConflicts);
            Assert.Equal(0, eval.HardPenaltyTotal);

            bool moved = ind.TryItcJepaMultiCliqueLns(budgetMs: 200, maxUnion: 18, stagnation: 60);

            int after = ind.Estimate();
            Assert.True(moved, "the joint C1↔C2 realignment must be found: no single-class move is legal");
            Assert.True(after > before, $"joint swap must be a strict win: {before} -> {after}");
            Assert.Equal(before + 200, after);
            Assert.Equal(0, eval.HardPenaltyTotal);
            Assert.Equal(0, eval.CurrentRoomConflicts);
            Assert.True(eval.CheckOwnerRoomIndex(out var idxErr), idxErr);
            Assert.True(eval.VerifyAgainstFull(out var fullErr), fullErr);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);

            // The two cliques really swapped days: C1 on Monday, C2 on Tuesday.
            Assert.Equal(BaseMon, byClass[1L][0].ScheduleSlot.Date);
            Assert.Equal(BaseMon, byClass[2L][0].ScheduleSlot.Date);
            Assert.Equal(BaseMon.AddDays(1), byClass[3L][0].ScheduleSlot.Date);
            Assert.Equal(BaseMon.AddDays(1), byClass[4L][0].ScheduleSlot.Date);

            eval.RoomExportCounts(out int withRoom, out int needRoom);
            Assert.Equal(needRoom, withRoom);
        }
        finally
        {
            if (File.Exists(metaPath))
                File.Delete(metaPath);
        }
    }

    private static object RoomClass(long id, int monPenalty, int tuePenalty) => new
    {
        classId = id,
        meetings = 1,
        hasRoom = true,
        rooms = new[] { new { id = 1, penalty = 0 }, new { id = 2, penalty = 0 } },
        times = new[]
        {
            new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = monPenalty },
            new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = tuePenalty },
        }
    };

    [Fact]
    public void RoomExport_SyncsEvaluatorRoomsIntoSlots_EvenWhenNoOperatorWroteThem()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-roomexport-{Guid.NewGuid():N}.json");
        try
        {
            // The exported run JSON is written from ScheduleSlot.Classroom, while the
            // evaluator keeps its own _chosenRoom. iku's seed carries zero classrooms, so a
            // branch that never ran a room-writing operator exported 0 of 33600 rooms and
            // score.py then scored a roomless schedule.
            var metaObj = new
            {
                instance = "room-export-test",
                nrDays = 7,
                nrWeeks = 1,
                slotsPerDay = 288,
                baseDate = new[] { 2026, 9, 7 },
                starts = new[] { 100 },
                weights = new { time = 1, room = 1, distribution = 1, student = 0 },
                rooms = new Dictionary<string, object>
                {
                    ["1"] = new { id = 1, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                    ["2"] = new { id = 2, capacity = 30, unavailable = Array.Empty<object>(), travel = new Dictionary<string, int>() },
                },
                classes = new object[] { RoomClass(1, 0, 0), RoomClass(2, 0, 0) },
                distributions = Array.Empty<object>()
            };
            File.WriteAllText(metaPath, JsonSerializer.Serialize(metaObj));

            var (ind, byClass) = BuildSyntheticIndividual(metaPath, new[]
            {
                (1L, new[] { (BaseMon, 1) }),
                (2L, new[] { (BaseMon.AddDays(1), 1) }),
            });

            var parameters = new AlgorithmParams(new Dictionary<string, string>
            {
                ["ItcMetaFile"] = metaPath,
                ["ItcJointRoomEnabled"] = "true",
            });
            ind.Setup(ind.Root, NullLogger.Instance, ind.UserFunctions, parameters);

            _ = ind.Estimate();
            var eval = ind._itcEvaluator!;

            // Root invariant: the DTO carries the evaluator's rooms from iteration 0, even
            // when the seed itself had none.
            eval.RoomExportCounts(out int withRoomAtStart, out int needRoomAtStart);
            Assert.True(needRoomAtStart > 0, "the fixture must require rooms");
            Assert.Equal(needRoomAtStart, withRoomAtStart);

            // Deliberately drop them again, like a branch that never ran a room-writing
            // operator, and make sure the export path puts them back.
            foreach (var arr in byClass.Values)
                foreach (var t in arr)
                {
                    t.ScheduleSlot.Classroom = null;
                    ind.SetSlotAssignedGenetic(t, new DomainValue { Date = t.ScheduleSlot.Date, PairNumber = t.ScheduleSlot.PairNumber });
                }

            eval.RoomExportCounts(out int withRoomBefore, out int needRoom);
            Assert.True(needRoom > 0, "the fixture must require rooms");
            Assert.True(withRoomBefore < needRoom, $"precondition: the slots carry no rooms (withRoom={withRoomBefore} need={needRoom})");

            eval.ApplyRoomsToOwner();
            eval.RoomExportCounts(out int withRoomAfter, out int needRoomAfter);

            Assert.Equal(needRoomAfter, withRoomAfter);
            Assert.Equal(0, eval.CurrentRoomConflicts);
            Assert.True(eval.VerifyAgainstFull(out var err), err);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
        }
        finally
        {
            if (File.Exists(metaPath))
                File.Delete(metaPath);
        }
    }
}
