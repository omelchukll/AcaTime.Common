using System.Text.Json;
using AcaTime.Algorithm.Genetic.Diagnostics;
using AcaTime.Algorithm.Genetic.Models;
using AcaTime.Algorithm.Genetic.Models.Genetic;
using AcaTime.Algorithm.Genetic.Services.CheapEval;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AcaTime.Algorithm.Genetic.Tests;

/// <summary>
/// Stage 2.1: OP:14 macro-trace collector (ItcMacroLnsTracer). Verifies the
/// NDJSON schema and that tracing does not change solver behaviour
/// (identical outcome with tracer on vs off on a deterministic synthetic
/// instance, drifts stay 0).
/// </summary>
public class ItcMacroLnsTraceTests
{
    private static readonly DateTime BaseMon = ItcIncrementalEvaluatorTests.BaseMon;

    [Fact]
    public void Params_ItcMacroLnsTraceFile_DefaultsEmptyAndTrims()
    {
        var def = new AlgorithmParams(new Dictionary<string, string>());
        Assert.Equal(string.Empty, def.ItcMacroLnsTraceFile);

        var ovr = new AlgorithmParams(new Dictionary<string, string>
        {
            ["ItcMacroLnsTraceFile"] = "  /tmp/trace.ndjson  ",
        });
        Assert.Equal("/tmp/trace.ndjson", ovr.ItcMacroLnsTraceFile);
    }

    [Fact]
    public void MacroLnsTrace_WritesHeaderCallAttemptsCallEnd_AndMatchesNoTracerRun()
    {
        ItcIncrementalEvaluator.ResetProfiling();
        Individual.ResetItcLnsProfiling();
        var metaPath = Path.Combine(Path.GetTempPath(), $"itc-trace-test-{Guid.NewGuid():N}.json");
        var tracePath = Path.Combine(Path.GetTempPath(), $"itc-trace-{Guid.NewGuid():N}.ndjson");
        try
        {
            var metaObj = new
            {
                instance = "trace-test",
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
                        classId = 1, meetings = 1,
                        rooms = new[] { new { id = 1, penalty = 0 } }, hasRoom = true,
                        times = new[]
                        {
                            new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 50 },
                            new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        }
                    },
                    new
                    {
                        classId = 2, meetings = 1,
                        rooms = new[] { new { id = 2, penalty = 0 } }, hasRoom = true,
                        times = new[]
                        {
                            new { days = "1000000", start = 100, length = 15, weeks = "1", penalty = 50 },
                            new { days = "0100000", start = 100, length = 15, weeks = "1", penalty = 0 },
                        }
                    },
                    new
                    {
                        classId = 3, meetings = 1,
                        rooms = new[] { new { id = 1, penalty = 0 } }, hasRoom = true,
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

            Individual Build()
            {
                var (ind, byClass) = ItcIncrementalEvaluatorTests.BuildSyntheticIndividual(metaPath, new[]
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
                    ["RandomSeed"] = "7",
                });
                ind.Setup(ind.Root, NullLogger.Instance, ind.UserFunctions, parameters);
                foreach (var arr in byClass.Values)
                    foreach (var t in arr)
                        ind.SetSlotAssignedGenetic(t, new DomainValue { Date = t.ScheduleSlot.Date, PairNumber = t.ScheduleSlot.PairNumber });
                ind.currentEstimation = ind.Estimate();
                return ind;
            }

            var withTracer = Build();
            int scoreWith;
            using (var tracer = new ItcMacroLnsTracer(tracePath, "trace-test", 7))
            {
                tracer.NormBase = withTracer.currentEstimation;
                var res = withTracer.TryItcMacroLns(maxEvict: 12, mutateInPlace: true, tracer: tracer);
                scoreWith = res != null ? res.currentEstimation : withTracer.currentEstimation;
            }

            var noTracer = Build();
            var resNo = noTracer.TryItcMacroLns(maxEvict: 12, mutateInPlace: true, tracer: null);
            int scoreNo = resNo != null ? resNo.currentEstimation : noTracer.currentEstimation;

            // Tracing must not change solver behaviour.
            Assert.Equal(scoreNo, scoreWith);
            Assert.Equal(0, ItcIncrementalEvaluator.Drifts);
            Assert.True(withTracer._itcEvaluator!.VerifyAgainstFull(out var err), err);

            // Trace file: parse every line, check schema and record types.
            var lines = File.ReadAllLines(tracePath);
            Assert.True(lines.Length >= 3, "expected header + call + call_end at least");
            var records = lines.Select(l => JsonDocument.Parse(l).RootElement).ToList();
            Assert.Equal("header", records[0].GetProperty("type").GetString());
            Assert.Equal("trace-test", records[0].GetProperty("instance_id").GetString());
            Assert.Equal(7, records[0].GetProperty("seed").GetInt32());
            Assert.Equal("macro-lns-trace/1", records[0].GetProperty("schema").GetString());

            var calls = records.Where(r => r.GetProperty("type").GetString() == "call").ToList();
            var attempts = records.Where(r => r.GetProperty("type").GetString() == "attempt").ToList();
            var ends = records.Where(r => r.GetProperty("type").GetString() == "call_end").ToList();
            Assert.Single(calls);
            Assert.Single(ends);
            Assert.True(attempts.Count >= 1, "expected at least one macro attempt");

            var call = calls[0];
            foreach (var key in new[]
                     {
                         "call_seq", "iteration", "elapsed_ms", "stagnation", "before",
                         "norm_cost", "progress_frac", "n_hot_classes", "n_hot_cliques",
                         "hot_classes_frac", "hot_cliques_frac", "op14_calls", "op14_wins",
                         "op14_win_rate"
                     })
                Assert.True(call.TryGetProperty(key, out _), $"call record missing {key}");

            foreach (var a in attempts)
            {
                foreach (var key in new[]
                         {
                             "call_seq", "attempt_seq", "mode", "delta", "is_win",
                             "regret_norm", "regret_rank_pct", "wcost_norm", "unit_size",
                             "clique_size", "clique_type", "has_sibling", "sibling_overlap",
                             "domain_count_log", "has_same_attendees", "hard_degree", "room_slack",
                             "post_regret_norm", "post_clique_vios"
                         })
                    Assert.True(a.TryGetProperty(key, out _), $"attempt record missing {key}");
                Assert.Contains(a.GetProperty("mode").GetInt32(), new[] { 1, 2, 3 });
                Assert.Equal(a.GetProperty("is_win").GetBoolean(),
                    a.GetProperty("delta").GetInt32() > 0);
            }

            var end = ends[0];
            Assert.Equal(call.GetProperty("call_seq").GetInt64(), end.GetProperty("call_seq").GetInt64());
            Assert.Equal(attempts.Count, end.GetProperty("n_attempts").GetInt32());
        }
        finally
        {
            if (File.Exists(metaPath)) File.Delete(metaPath);
            if (File.Exists(tracePath)) File.Delete(tracePath);
        }
    }
}
