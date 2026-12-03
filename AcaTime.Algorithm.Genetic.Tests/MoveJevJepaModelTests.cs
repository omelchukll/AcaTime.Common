using System.Diagnostics;
using System.Text.Json;
using AcaTime.Algorithm.Genetic.Diagnostics;
using AcaTime.Algorithm.Genetic.Models;
using AcaTime.Algorithm.Genetic.Models.Genetic;
using AcaTime.ScheduleCommon.Models.Calc;
using AcaTime.ScheduleCommon.Models.Constraints;
using AcaTime.ScriptModels;
using Xunit;
using Xunit.Abstractions;

namespace AcaTime.Algorithm.Genetic.Tests;

public class MoveJevJepaModelTests
{
    private readonly ITestOutputHelper _output;

    public MoveJevJepaModelTests(ITestOutputHelper output) => _output = output;

    private static string RepoRoot() =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));

    private static string ModelPath() =>
        Path.Combine(RepoRoot(), "experiments", "learned-search", "data", "move-jepa-v2-model.json");

    private static string ParityPath() =>
        Path.Combine(RepoRoot(), "experiments", "learned-search", "data", "move-jepa-v2-parity.json");

    private static float[][] ReadMat(JsonElement el) =>
        el.EnumerateArray()
            .Select(r => r.EnumerateArray().Select(v => (float)v.GetDouble()).ToArray())
            .ToArray();

    private static float[] ReadVec(JsonElement el) =>
        el.EnumerateArray().Select(v => (float)v.GetDouble()).ToArray();

    private static int[] TopIndicesDescending(float[] scores, int topK)
    {
        return Enumerable.Range(0, scores.Length)
            .OrderByDescending(i => scores[i])
            .ThenBy(i => i)
            .Take(topK)
            .ToArray();
    }

    [Fact]
    public void GoldenParity_MatchesPyTorch_WithinTolerance()
    {
        var modelPath = ModelPath();
        var parityPath = ParityPath();
        Assert.True(File.Exists(modelPath), $"Exported model not found: {modelPath}");
        Assert.True(File.Exists(parityPath), $"Parity fixture not found: {parityPath}");

        var model = MoveJevJepaModel.TryLoad(modelPath);
        Assert.NotNull(model);

        using var doc = JsonDocument.Parse(File.ReadAllText(parityPath));
        var groups = doc.RootElement.GetProperty("groups").EnumerateArray().ToList();
        Assert.Equal(20, groups.Count);

        var scratch = new MoveJevJepaScratch();
        var maxDz = 0f;
        var maxDh = 0f;
        var maxDs1 = 0f;
        var maxDs12 = 0f;

        foreach (var g in groups)
        {
            var preRaw = ReadMat(g.GetProperty("pre_nodes_raw"));
            var actRaw = ReadMat(g.GetProperty("actions_raw"));
            var expZS = ReadVec(g.GetProperty("expected_z_s"));
            var expHeads = ReadMat(g.GetProperty("expected_heads"));
            var expS1 = ReadVec(g.GetProperty("expected_score_d1"));
            var expS12 = ReadVec(g.GetProperty("expected_score_d12"));
            var expTop1 = g.GetProperty("expected_top1_d1").GetInt32();
            var expTop3 = g.GetProperty("expected_top3_d1").EnumerateArray().Select(x => x.GetInt32()).ToArray();

            var k = actRaw.Length;
            var gotZS = new float[MoveJevJepaModel.DModel];
            var gotHeads = new float[k * MoveJevJepaModel.NumHeadsOut];
            var gotS1 = new float[k];
            var gotS12 = new float[k];

            model!.ScoreCandidatesDetailed(preRaw, actRaw, scratch, gotZS, gotHeads, gotS1, gotS12);

            for (var i = 0; i < expZS.Length; i++)
                maxDz = MathF.Max(maxDz, MathF.Abs(gotZS[i] - expZS[i]));

            for (var c = 0; c < k; c++)
            {
                for (var h = 0; h < MoveJevJepaModel.NumHeadsOut; h++)
                    maxDh = MathF.Max(maxDh, MathF.Abs(gotHeads[c * MoveJevJepaModel.NumHeadsOut + h] - expHeads[c][h]));
                maxDs1 = MathF.Max(maxDs1, MathF.Abs(gotS1[c] - expS1[c]));
                maxDs12 = MathF.Max(maxDs12, MathF.Abs(gotS12[c] - expS12[c]));
            }

            var top3 = TopIndicesDescending(gotS1, Math.Min(3, k));
            Assert.Equal(expTop1, top3[0]);
            Assert.Equal(expTop3, top3);
        }

        _output.WriteLine(
            $"Parity maxAbsDiff across 20 groups: z_s={maxDz:E3}, heads={maxDh:E3}, score_d1={maxDs1:E3}, score_d12={maxDs12:E3}");
        Assert.True(maxDz < 1e-5f, $"z_s maxAbsDiff={maxDz}");
        Assert.True(maxDh < 1e-5f, $"heads maxAbsDiff={maxDh}");
        Assert.True(maxDs1 < 1e-5f, $"score_d1 maxAbsDiff={maxDs1}");
        Assert.True(maxDs12 < 1e-5f, $"score_d12 maxAbsDiff={maxDs12}");
    }

    [Theory]
    [InlineData("move-jepa-v3-model.json", "move-jepa-v3-parity.json")]
    [InlineData("move-jepa-v3-valueonly-model.json", "move-jepa-v3-valueonly-parity.json")]
    [InlineData("move-jepa-v31-model.json", "move-jepa-v31-parity.json")]
    [InlineData("move-jepa-v31-valueonly-model.json", "move-jepa-v31-valueonly-parity.json")]
    [InlineData("move-jepa-v33-model.json", "move-jepa-v33-parity.json")]
    [InlineData("move-jepa-v33-valueonly-model.json", "move-jepa-v33-valueonly-parity.json")]
    [InlineData("move-jepa-v35-model.json", "move-jepa-v35-parity.json")]
    [InlineData("move-jepa-v35-valueonly-model.json", "move-jepa-v35-valueonly-parity.json")]
    public void GoldenParity_V3SevenHeadModels_MatchPyTorch_WithinTolerance(string modelFileName, string parityFileName)
    {
        var dataDir = Path.Combine(RepoRoot(), "experiments", "learned-search", "data");
        var modelPath = Path.Combine(dataDir, modelFileName);
        var parityPath = Path.Combine(dataDir, parityFileName);
        Assert.True(File.Exists(modelPath), $"Exported v3 model not found: {modelPath}");
        Assert.True(File.Exists(parityPath), $"v3 parity fixture not found: {parityPath}");

        var model = MoveJevJepaModel.TryLoad(modelPath);
        Assert.NotNull(model);
        Assert.Equal(7, model!.NumHeads);
        Assert.True(model.HasLearnedCostHead);

        using var doc = JsonDocument.Parse(File.ReadAllText(parityPath));
        var groups = doc.RootElement.GetProperty("groups").EnumerateArray().ToList();
        Assert.Equal(20, groups.Count);

        var scratch = new MoveJevJepaScratch();
        var maxDz = 0f;
        var maxDh = 0f;
        var maxDs1 = 0f;
        var maxDs12 = 0f;
        var maxDdzNorm = 0f;

        foreach (var g in groups)
        {
            var preRaw = ReadMat(g.GetProperty("pre_nodes_raw"));
            var actRaw = ReadMat(g.GetProperty("actions_raw"));
            var expZS = ReadVec(g.GetProperty("expected_z_s"));
            var expHeads = ReadMat(g.GetProperty("expected_heads"));
            var expS1 = ReadVec(g.GetProperty("expected_score_d1"));
            var expS12 = ReadVec(g.GetProperty("expected_score_d12"));
            var expDzNorm = ReadVec(g.GetProperty("expected_dz_hat_norm"));
            var expTop1 = g.GetProperty("expected_top1_d1").GetInt32();
            var expTop3 = g.GetProperty("expected_top3_d1").EnumerateArray().Select(x => x.GetInt32()).ToArray();

            var k = actRaw.Length;
            var gotZS = new float[MoveJevJepaModel.DModel];
            var gotHeads = new float[k * model.NumHeads];
            var gotS1 = new float[k];
            var gotS12 = new float[k];

            model.ScoreCandidatesDetailed(preRaw, actRaw, scratch, gotZS, gotHeads, gotS1, gotS12);

            var latZS = new float[MoveJevJepaModel.DModel];
            var latDZ = new float[k * MoveJevJepaModel.DModel];
            var latHeads = new float[k * model.NumHeads];
            model.ScoreCandidatesWithLatents(preRaw, actRaw, scratch, latZS, latDZ, latHeads, out _);

            for (var i = 0; i < expZS.Length; i++)
                maxDz = MathF.Max(maxDz, MathF.Abs(gotZS[i] - expZS[i]));

            for (var c = 0; c < k; c++)
            {
                for (var h = 0; h < model.NumHeads; h++)
                    maxDh = MathF.Max(maxDh, MathF.Abs(gotHeads[c * model.NumHeads + h] - expHeads[c][h]));
                maxDs1 = MathF.Max(maxDs1, MathF.Abs(gotS1[c] - expS1[c]));
                maxDs12 = MathF.Max(maxDs12, MathF.Abs(gotS12[c] - expS12[c]));

                var dzNorm = MoveJevJepaModel.ComputeL2Norm(latDZ.AsSpan(c * MoveJevJepaModel.DModel, MoveJevJepaModel.DModel));
                maxDdzNorm = MathF.Max(maxDdzNorm, MathF.Abs(dzNorm - expDzNorm[c]));
            }

            var top3 = TopIndicesDescending(gotS1, Math.Min(3, k));
            Assert.Equal(expTop1, top3[0]);
            Assert.Equal(expTop3, top3);
        }

        _output.WriteLine(
            $"V3 Parity ({modelFileName}) across 20 groups: z_s={maxDz:E3}, heads7={maxDh:E3}, score_d1={maxDs1:E3}, score_d12={maxDs12:E3}, dz_norm={maxDdzNorm:E3}");
        Assert.True(maxDz < 1e-5f, $"z_s maxAbsDiff={maxDz}");
        Assert.True(maxDh < 1e-5f, $"heads7 maxAbsDiff={maxDh}");
        Assert.True(maxDs1 < 1e-5f, $"score_d1 maxAbsDiff={maxDs1}");
        Assert.True(maxDs12 < 1e-5f, $"score_d12 maxAbsDiff={maxDs12}");
        Assert.True(maxDdzNorm < 1e-5f, $"dz_norm maxAbsDiff={maxDdzNorm}");
    }

    [Fact]
    public void InferenceLatency_IsSubMillisecond()
    {
        var model = MoveJevJepaModel.TryLoad(ModelPath());
        Assert.NotNull(model);

        using var doc = JsonDocument.Parse(File.ReadAllText(ParityPath()));
        var fixtures = doc.RootElement.GetProperty("groups").EnumerateArray()
            .Select(g => (Pre: ReadMat(g.GetProperty("pre_nodes_raw")), Act: ReadMat(g.GetProperty("actions_raw"))))
            .ToList();

        var scratch = new MoveJevJepaScratch();
        Span<float> scores = stackalloc float[32];

        for (var warm = 0; warm < 2; warm++)
        {
            foreach (var (pre, act) in fixtures)
                model!.ScoreCandidates(pre, act, scratch, useDelta12: false, scores[..act.Length]);
        }

        const int rounds = 25; // 25 * 20 = 500 calls
        var sw = Stopwatch.StartNew();
        for (var r = 0; r < rounds; r++)
        {
            foreach (var (pre, act) in fixtures)
                model!.ScoreCandidates(pre, act, scratch, useDelta12: false, scores[..act.Length]);
        }
        sw.Stop();

        var totalCalls = rounds * fixtures.Count;
        var avgUs = sw.Elapsed.TotalMilliseconds * 1000.0 / totalCalls;
        _output.WriteLine($"Pure-C# MoveJevJepaModel avg latency over {totalCalls} calls: {avgUs:F2} us/call");
        Assert.True(avgUs < 1000.0, $"Expected < 1000 us/call, measured {avgUs:F2} us/call");
    }

    [Fact]
    public void TryEvictChainMoveHeuristic_WithMoveJevJepaEnabled_ExecutesCleanly()
    {
        var modelPath = ModelPath();
        Assert.True(File.Exists(modelPath), $"Exported model not found: {modelPath}");

        var mon = new DateTime(2026, 9, 7);
        var tue = new DateTime(2026, 9, 8);
        var u = MakeTracker(1, 1, 5, [100], mon, 1,
            [(mon, 1), (mon, 2), (mon, 3), (mon, 4), (tue, 1), (tue, 2)]);
        var b1 = MakeTracker(2, 2, 5, [200], mon, 2,
            [(mon, 2), (mon, 5)]);
        var b2 = MakeTracker(3, 3, 5, [300], mon, 3,
            [(mon, 3), (mon, 6)]);

        var ind = BuildIndividual([u, b1, b2], modelPath);
        ind.currentEstimation = 0;
        MoveJevJepaModel.ResetTelemetry();

        var result = ind.TryEvictChainMoveHeuristic(maxEvict: 8, targetSeriesId: 1);

        Assert.NotNull(result);
        Assert.Equal(0, ind.currentEstimation);
        Assert.Equal(mon, u.ScheduleSlot.Date);
        Assert.Equal(1, u.ScheduleSlot.PairNumber);

        var summary = MoveJevJepaModel.TelemetrySummary();
        _output.WriteLine($"Synthetic live telemetry: {summary}");
        Assert.Contains("calls=1 ", summary);
    }

    [Fact]
    public void ScoreCandidatesWithLatents_MatchesDetailedAndExposesNonZeroDZHat()
    {
        var model = MoveJevJepaModel.TryLoad(ModelPath());
        Assert.NotNull(model);

        using var doc = JsonDocument.Parse(File.ReadAllText(ParityPath()));
        var g = doc.RootElement.GetProperty("groups").EnumerateArray().First();
        var preRaw = ReadMat(g.GetProperty("pre_nodes_raw"));
        var actRaw = ReadMat(g.GetProperty("actions_raw"));
        var k = actRaw.Length;

        var scratch = new MoveJevJepaScratch();
        var detZS = new float[MoveJevJepaModel.DModel];
        var detHeads = new float[k * MoveJevJepaModel.NumHeadsOut];
        var detS1 = new float[k];
        var detS12 = new float[k];
        model!.ScoreCandidatesDetailed(preRaw, actRaw, scratch, detZS, detHeads, detS1, detS12);

        var latZS = new float[MoveJevJepaModel.DModel];
        var latDZ = new float[k * MoveJevJepaModel.DModel];
        var latHeads = new float[k * MoveJevJepaModel.NumHeadsOut];
        model.ScoreCandidatesWithLatents(preRaw, actRaw, scratch, latZS, latDZ, latHeads, out var sG);

        Assert.True(sG >= 0.5f && float.IsFinite(sG));
        for (var i = 0; i < detZS.Length; i++)
            Assert.Equal(detZS[i], latZS[i]);
        for (var i = 0; i < detHeads.Length; i++)
            Assert.Equal(detHeads[i], latHeads[i]);

        var maxAbsDz = 0f;
        foreach (var v in latDZ)
        {
            Assert.True(float.IsFinite(v));
            maxAbsDz = MathF.Max(maxAbsDz, MathF.Abs(v));
        }
        Assert.True(maxAbsDz > 1e-3f, $"Expected non-zero predicted delta_z, got max={maxAbsDz}");
    }

    [Fact]
    public void CostNormalizedAcquisition_IsMonotoneInValueAndCostAcrossAllSigns()
    {
        foreach (var v in new[] { -4.0f, -1.0f, 0.0f, 1.0f, 4.0f })
        {
            var c0 = MoveJevJepaModel.ComputeCostNormalizedAcquisition(v, 0f, 0.35f);
            var cLow = MoveJevJepaModel.ComputeCostNormalizedAcquisition(v, 0.25f, 0.35f);
            var cHigh = MoveJevJepaModel.ComputeCostNormalizedAcquisition(v, 2.0f, 0.35f);
            Assert.Equal(v, c0);
            Assert.True(c0 > cLow && cLow > cHigh, $"Not monotone in cost for v={v}: {c0}, {cLow}, {cHigh}");
        }

        foreach (var cost in new[] { 0f, 0.25f, 1.0f, 2.5f })
        {
            var neg = MoveJevJepaModel.ComputeCostNormalizedAcquisition(-2.0f, cost, 0.35f);
            var zero = MoveJevJepaModel.ComputeCostNormalizedAcquisition(0.0f, cost, 0.35f);
            var pos = MoveJevJepaModel.ComputeCostNormalizedAcquisition(2.0f, cost, 0.35f);
            Assert.True(pos > zero && zero > neg, $"Not monotone in value for cost={cost}: {neg}, {zero}, {pos}");
        }
    }

    [Fact]
    public void TryRoomAwareEvictChainMove_SingleClone_And_PortfolioWithTta_ExecuteCleanly()
    {
        var modelPath = ModelPath();
        Assert.True(File.Exists(modelPath), $"Exported model not found: {modelPath}");

        var mon = new DateTime(2026, 9, 7);
        var tue = new DateTime(2026, 9, 8);
        var wed = new DateTime(2026, 9, 9);

        // 1) Fair single-clone Stage 1 path
        var u1 = MakeTracker(1, 1, 5, [100], mon, 1, [(mon, 1), (mon, 2), (mon, 3), (mon, 4), (tue, 1), (tue, 2)]);
        var b11 = MakeTracker(2, 2, 5, [200], mon, 2, [(mon, 2), (mon, 5), (wed, 1)]);
        var b12 = MakeTracker(3, 3, 5, [300], mon, 3, [(mon, 3), (mon, 6), (wed, 2)]);
        var indSingle = BuildIndividual([u1, b11, b12], modelPath, new Dictionary<string, string>
        {
            ["EvictChainTopologyHeuristic"] = "true",
            ["EvictChainSingleClone"] = "true",
            ["MoveJevJepaEnabled"] = "false",
        });
        indSingle.currentEstimation = 0;
        var resSingle = indSingle.TryRoomAwareEvictChainMove(maxEvict: 8, attempts: 4);
        Assert.NotNull(resSingle);
        Assert.Equal(mon, u1.ScheduleSlot.Date);
        Assert.Equal(1, u1.ScheduleSlot.PairNumber);

        // 2) Portfolio + TTA path
        var u2 = MakeTracker(1, 1, 5, [100], mon, 1, [(mon, 1), (mon, 2), (mon, 3), (mon, 4), (tue, 1), (tue, 2)]);
        var b21 = MakeTracker(2, 2, 5, [200], mon, 2, [(mon, 2), (mon, 5), (wed, 1)]);
        var b22 = MakeTracker(3, 3, 5, [300], mon, 3, [(mon, 3), (mon, 6), (wed, 2)]);
        var indPort = BuildIndividual([u2, b21, b22], modelPath, new Dictionary<string, string>
        {
            ["EvictChainTopologyHeuristic"] = "true",
            ["MoveJevJepaEnabled"] = "true",
            ["MoveJevJepaPortfolioEnabled"] = "true",
            ["MoveJevJepaPortfolioSeries"] = "4",
            ["MoveJevJepaGlobalTopK"] = "3",
            ["MoveJevJepaOnlineAdapterEnabled"] = "true",
        });
        indPort.currentEstimation = 0;
        var adapter = new OnlineLatentAdapter();
        MoveJevJepaModel.ResetTelemetry();
        var resPort = indPort.TryRoomAwareEvictChainMove(
            maxEvict: 8, attempts: 4, onlineAdapter: adapter, baseEstimate: 0, stagnation: 10);
        Assert.NotNull(resPort);
        Assert.Equal(mon, u2.ScheduleSlot.Date);
        Assert.Equal(1, u2.ScheduleSlot.PairNumber);
        Assert.True(adapter.UpdateCount >= 1, $"Expected TTA updates >= 1, got {adapter.UpdateCount}");
        var summaryPort = MoveJevJepaModel.TelemetrySummary();
        _output.WriteLine($"Portfolio+TTA telemetry: {summaryPort} | {adapter.TelemetrySummary()}");
        Assert.Contains("port_calls=1", summaryPort);

        // 3) Dead-end skip threshold path
        var u3 = MakeTracker(1, 1, 5, [100], mon, 1, [(mon, 1), (mon, 2), (mon, 3), (mon, 4), (tue, 1), (tue, 2)]);
        var b31 = MakeTracker(2, 2, 5, [200], mon, 2, [(mon, 2), (mon, 5), (wed, 1)]);
        var indSkip = BuildIndividual([u3, b31], modelPath, new Dictionary<string, string>
        {
            ["EvictChainTopologyHeuristic"] = "true",
            ["MoveJevJepaEnabled"] = "true",
            ["MoveJevJepaPortfolioEnabled"] = "true",
            ["MoveJevJepaOnlineAdapterEnabled"] = "true",
            ["MoveJevJepaSkipThreshold"] = "1000000",
        });
        indSkip.currentEstimation = 0;
        var adapterSkip = new OnlineLatentAdapter();
        MoveJevJepaModel.ResetTelemetry();
        var resSkip = indSkip.TryRoomAwareEvictChainMove(
            maxEvict: 8, attempts: 4, onlineAdapter: adapterSkip, baseEstimate: 0, stagnation: 0);
        Assert.Null(resSkip);
        Assert.Equal(0, adapterSkip.UpdateCount);
        Assert.Contains("skip_deadend=1", MoveJevJepaModel.TelemetrySummary());
    }

    [Fact]
    public void TryEvictChainPortfolioJepa_TwoStepTunnel_EscapesNonMonotoneTrapAndRestoresParent()
    {
        var modelPath = ModelPath();
        Assert.True(File.Exists(modelPath), $"Exported model not found: {modelPath}");

        var mon = new DateTime(2026, 9, 7);
        var tue = new DateTime(2026, 9, 8);
        var wed = new DateTime(2026, 9, 9);

        // Two same-teacher-day peers on Monday; moving either one alone dips to -100,
        // while moving both off Monday unlocks +400 (impossible for 1-step monotone search).
        ScheduleEstimation MakeTrapEstimation() => new()
        {
            Func = faculty =>
            {
                var allSlots = faculty.GroupSubjects.SelectMany(gs => gs.ScheduleSlots).ToList();
                var s1 = allSlots.First(s => s.Id == 101);
                var s2 = allSlots.First(s => s.Id == 202);
                var m1 = s1.Date.Date != mon;
                var m2 = s2.Date.Date != mon;
                if (!m1 && !m2) return 0;
                if (m1 != m2) return -100;
                return 400;
            }
        };

        var uNoTun = MakeTracker(1, 1, 5, [100], mon, 1, [(mon, 1), (tue, 1), (tue, 2)]);
        var bNoTun = MakeTracker(2, 2, 5, [200], mon, 2, [(mon, 2), (wed, 1), (wed, 2)]);
        var indNoTun = BuildIndividual([uNoTun, bNoTun], modelPath, new Dictionary<string, string>
        {
            ["EvictChainTopologyHeuristic"] = "true",
            ["MoveJevJepaEnabled"] = "true",
            ["MoveJevJepaPortfolioEnabled"] = "true",
            ["MoveJevJepaPortfolioSeries"] = "4",
            ["MoveJevJepaGlobalTopK"] = "4",
            ["MoveJevJepaTunnelEnabled"] = "false",
        }, MakeTrapEstimation());
        indNoTun.currentEstimation = 0;
        MoveJevJepaModel.ResetTelemetry();
        var resNoTun = indNoTun.TryRoomAwareEvictChainMove(maxEvict: 8, attempts: 4, baseEstimate: 0, stagnation: 10);
        Assert.Null(resNoTun);
        Assert.Equal(mon, uNoTun.ScheduleSlot.Date);
        Assert.Equal(mon, bNoTun.ScheduleSlot.Date);

        var uTun = MakeTracker(1, 1, 5, [100], mon, 1, [(mon, 1), (tue, 1), (tue, 2)]);
        var bTun = MakeTracker(2, 2, 5, [200], mon, 2, [(mon, 2), (wed, 1), (wed, 2)]);
        var indTun = BuildIndividual([uTun, bTun], modelPath, new Dictionary<string, string>
        {
            ["EvictChainTopologyHeuristic"] = "true",
            ["MoveJevJepaEnabled"] = "true",
            ["MoveJevJepaPortfolioEnabled"] = "true",
            ["MoveJevJepaPortfolioSeries"] = "4",
            ["MoveJevJepaGlobalTopK"] = "4",
            ["MoveJevJepaTunnelEnabled"] = "true",
            ["MoveJevJepaTunnelMinStagnation"] = "0",
            ["MoveJevJepaTunnelMaxFollowUps"] = "3",
            ["MoveJevJepaTunnelMinNetPred"] = "-5.0",
        }, MakeTrapEstimation());
        indTun.currentEstimation = 0;
        MoveJevJepaModel.ResetTelemetry();
        var resTun = indTun.TryRoomAwareEvictChainMove(maxEvict: 8, attempts: 4, baseEstimate: 0, stagnation: 10);

        Assert.NotNull(resTun);
        Assert.Equal(400, resTun!.currentEstimation);
        Assert.Contains("tunnel=1/1", MoveJevJepaModel.TelemetrySummary());
        Assert.NotEqual(mon, resTun.FirstTrackers.First(t => t.SeriesId == 1).ScheduleSlot.Date);
        Assert.NotEqual(mon, resTun.FirstTrackers.First(t => t.SeriesId == 2).ScheduleSlot.Date);

        // Parent must be completely untouched
        Assert.Equal(0, indTun.currentEstimation);
        Assert.Equal(mon, uTun.ScheduleSlot.Date);
        Assert.Equal(1, uTun.ScheduleSlot.PairNumber);
        Assert.Equal(mon, bTun.ScheduleSlot.Date);
        Assert.Equal(2, bTun.ScheduleSlot.PairNumber);

        // High MoveJevJepaTunnelMinNetPred skips hopeless tunnel triggers cleanly (0 attempts)
        var indSkip = BuildIndividual([uNoTun, bNoTun], modelPath, new Dictionary<string, string>
        {
            ["EvictChainTopologyHeuristic"] = "true",
            ["MoveJevJepaEnabled"] = "true",
            ["MoveJevJepaPortfolioEnabled"] = "true",
            ["MoveJevJepaPortfolioSeries"] = "4",
            ["MoveJevJepaGlobalTopK"] = "4",
            ["MoveJevJepaTunnelEnabled"] = "true",
            ["MoveJevJepaTunnelMinStagnation"] = "0",
            ["MoveJevJepaTunnelMinNetPred"] = "5.0",
        }, MakeTrapEstimation());
        indSkip.currentEstimation = 0;
        MoveJevJepaModel.ResetTelemetry();
        var resSkip = indSkip.TryRoomAwareEvictChainMove(maxEvict: 8, attempts: 4, baseEstimate: 0, stagnation: 10);
        Assert.Null(resSkip);
        Assert.DoesNotContain("tunnel=", MoveJevJepaModel.TelemetrySummary());
    }

    [Fact]
    public void TryLatentGuidedChainPerturb_ExecutesWithinLossBudget_AndUpdatesTabuMemory()
    {
        var modelPath = ModelPath();
        Assert.True(File.Exists(modelPath), $"Exported model not found: {modelPath}");

        var mon = new DateTime(2026, 9, 7);
        var tue = new DateTime(2026, 9, 8);
        var wed = new DateTime(2026, 9, 9);

        var u = MakeTracker(1, 1, 5, [100], mon, 1, [(mon, 1), (mon, 2), (mon, 3), (tue, 1), (tue, 2)]);
        var b1 = MakeTracker(2, 2, 5, [200], mon, 2, [(mon, 2), (mon, 5), (wed, 1)]);
        var b2 = MakeTracker(3, 3, 5, [300], mon, 3, [(mon, 3), (mon, 6), (wed, 2)]);

        var mildDipEstimation = new ScheduleEstimation
        {
            Func = faculty =>
            {
                var movedCount = faculty.GroupSubjects
                    .SelectMany(gs => gs.ScheduleSlots)
                    .Count(s => s.Date.Date != mon);
                return -50 * movedCount;
            }
        };

        var ind = BuildIndividual([u, b1, b2], modelPath, new Dictionary<string, string>
        {
            ["EvictChainTopologyHeuristic"] = "true",
            ["MoveJevJepaEnabled"] = "true",
            ["MoveJevJepaLatentIlsEnabled"] = "true",
            ["MoveJevJepaLatentIlsCandidates"] = "4",
        }, mildDipEstimation);
        ind.currentEstimation = 0;

        var tabu = new LatentTabuMemory();
        var perturbed = ind.TryLatentGuidedChainPerturb(
            maxMilliseconds: 600, lossBudget: 200, moves: 1, tabuMemory: tabu, baseEstimate: 0);

        Assert.NotNull(perturbed);
        Assert.True(perturbed!.Slots.Values.All(x => x.IsAssigned));
        Assert.True(perturbed.currentEstimation >= -200);
        Assert.Equal(1, tabu.Count);
        Assert.Equal(1, tabu.KicksApplied);
        Assert.Contains("kicks=1/1", tabu.TelemetrySummary());

        // Parent unchanged
        Assert.Equal(0, ind.currentEstimation);
        Assert.Equal(mon, u.ScheduleSlot.Date);
        Assert.Equal(1, u.ScheduleSlot.PairNumber);
        Assert.Equal(mon, b1.ScheduleSlot.Date);
        Assert.Equal(2, b1.ScheduleSlot.PairNumber);
        Assert.Equal(mon, b2.ScheduleSlot.Date);
        Assert.Equal(3, b2.ScheduleSlot.PairNumber);
    }

    [Fact]
    public void MoveJevJepaV3_SevenHeadJson_LoadsAndExposesLearnedCostHead()
    {
        var v2Path = ModelPath();
        Assert.True(File.Exists(v2Path), $"Exported model not found: {v2Path}");

        using var srcDoc = JsonDocument.Parse(File.ReadAllText(v2Path));
        var rootObj = JsonSerializer.Deserialize<Dictionary<string, object>>(srcDoc.RootElement.GetRawText())!;
        var weightsObj = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(srcDoc.RootElement.GetProperty("weights").GetRawText())!;
        var valObj = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(weightsObj["value"].GetRawText())!;
        var outObj = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(valObj["out"].GetRawText())!;

        var outW = ReadMat(outObj["w"]).ToList();
        var outB = ReadVec(outObj["b"]).ToList();
        var row7 = Enumerable.Repeat(0.05f, 64).ToArray();
        outW.Add(row7);
        outB.Add(0.5f);

        var tempPath = Path.Combine(Path.GetTempPath(), $"move-jepa-v3-test-{Guid.NewGuid():N}.json");
        try
        {
            var mutableOut = new Dictionary<string, object> { ["w"] = outW, ["b"] = outB };
            var mutableVal = new Dictionary<string, object>
            {
                ["fc1"] = JsonSerializer.Deserialize<object>(valObj["fc1"].GetRawText())!,
                ["fc2"] = JsonSerializer.Deserialize<object>(valObj["fc2"].GetRawText())!,
                ["out"] = mutableOut,
            };
            var mutableWeights = new Dictionary<string, object>
            {
                ["encoder"] = JsonSerializer.Deserialize<object>(weightsObj["encoder"].GetRawText())!,
                ["predictor"] = JsonSerializer.Deserialize<object>(weightsObj["predictor"].GetRawText())!,
                ["value"] = mutableVal,
            };
            rootObj["schema_version"] = "move-jepa-v3";
            rootObj["weights"] = mutableWeights;
            File.WriteAllText(tempPath, JsonSerializer.Serialize(rootObj));

            var v2Model = MoveJevJepaModel.TryLoad(v2Path)!;
            var v3Model = MoveJevJepaModel.TryLoad(tempPath)!;
            Assert.NotNull(v3Model);
            Assert.Equal(6, v2Model.NumHeads);
            Assert.False(v2Model.HasLearnedCostHead);
            Assert.Equal(7, v3Model.NumHeads);
            Assert.True(v3Model.HasLearnedCostHead);

            using var pDoc = JsonDocument.Parse(File.ReadAllText(ParityPath()));
            var g = pDoc.RootElement.GetProperty("groups").EnumerateArray().First();
            var preRaw = ReadMat(g.GetProperty("pre_nodes_raw"));
            var actRaw = ReadMat(g.GetProperty("actions_raw"));
            var k = actRaw.Length;

            var scratch = new MoveJevJepaScratch();
            var zs2 = new float[MoveJevJepaModel.DModel];
            var dz2 = new float[k * MoveJevJepaModel.DModel];
            var h2 = new float[k * v2Model.NumHeads];
            v2Model.ScoreCandidatesWithLatents(preRaw, actRaw, scratch, zs2, dz2, h2, out _);

            var zs3 = new float[MoveJevJepaModel.DModel];
            var dz3 = new float[k * MoveJevJepaModel.DModel];
            var h3 = new float[k * v3Model.NumHeads];
            v3Model.ScoreCandidatesWithLatents(preRaw, actRaw, scratch, zs3, dz3, h3, out _);

            for (var c = 0; c < k; c++)
            {
                for (var h = 0; h < 6; h++)
                    Assert.Equal(h2[c * 6 + h], h3[c * 7 + h]);
                Assert.True(float.IsFinite(h3[c * 7 + 6]));
            }

            // Verify live Portfolio execution consumes 7-head v3 model without errors
            var mon = new DateTime(2026, 9, 7);
            var tue = new DateTime(2026, 9, 8);
            var wed = new DateTime(2026, 9, 9);
            var u = MakeTracker(1, 1, 5, [100], mon, 1, [(mon, 1), (mon, 2), (tue, 1)]);
            var b1 = MakeTracker(2, 2, 5, [200], mon, 2, [(mon, 2), (wed, 1)]);
            var ind = BuildIndividual([u, b1], tempPath, new Dictionary<string, string>
            {
                ["EvictChainTopologyHeuristic"] = "true",
                ["MoveJevJepaEnabled"] = "true",
                ["MoveJevJepaPortfolioEnabled"] = "true",
                ["MoveJevJepaOnlineAdapterEnabled"] = "true",
            });
            ind.currentEstimation = 0;
            var adapter = new OnlineLatentAdapter();
            var res = ind.TryRoomAwareEvictChainMove(maxEvict: 8, attempts: 4, onlineAdapter: adapter, baseEstimate: 0, stagnation: 0);
            Assert.NotNull(res);
            Assert.True(adapter.UpdateCount >= 1);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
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

    private static Individual BuildIndividual(
        SlotTracker[] trackers,
        string modelPath,
        Dictionary<string, string>? overrides = null,
        ScheduleEstimation? scheduleEstimation = null)
    {
        var root = new FacultySeasonDTO
        {
            Id = 1,
            Name = "test-jepa",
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
        var dict = new Dictionary<string, string>
        {
            ["EvictChainTopologyHeuristic"] = "true",
            ["MoveJevJepaEnabled"] = "true",
            ["MoveJevJepaModelFile"] = modelPath,
            ["MoveJevJepaMaxCandidates"] = "12",
            ["MoveJevJepaTopK"] = "3",
        };
        if (overrides != null)
        {
            foreach (var kv in overrides)
                dict[kv.Key] = kv.Value;
        }
        var parameters = new AlgorithmParams(dict);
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
