using System.Text.Json;
using AcaTime.Algorithm.Genetic.Diagnostics;
using AcaTime.Algorithm.Genetic.Models;
using Xunit;

namespace AcaTime.Algorithm.Genetic.Tests;

public class WorldModelTests
{
    private static string ModelPath()
    {
        // AppContext.BaseDirectory = <repo>/AcaTime.Algorithm.Genetic.Tests/bin/<cfg>/net9.0/
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        return Path.Combine(root, "experiments", "learned-search", "data", "world_model_t10.json");
    }

    [Fact]
    public void RestartParams_AreOffByDefault()
    {
        var parameters = new AlgorithmParams(new Dictionary<string, string>());

        Assert.False(parameters.RestartEnabled);
        Assert.Null(parameters.RestartModelFile);
        Assert.Equal(10000, parameters.RestartProbeMs);
        Assert.Equal(0, parameters.RestartThreshold);
    }

    [Fact]
    public void WorldModel_MatchesExportedTestVectors()
    {
        var path = ModelPath();
        Assert.True(File.Exists(path), $"world model export not found at {path}");

        var model = WorldModel.TryLoad(path);
        Assert.NotNull(model);

        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var vectors = doc.RootElement.GetProperty("test_vectors").EnumerateArray().ToList();
        Assert.True(vectors.Count >= 3);

        foreach (var tv in vectors)
        {
            var rows = tv.GetProperty("rows").EnumerateArray()
                .Select(r => (
                    ms: r.GetProperty("elapsed_ms").GetInt64(),
                    score: r.GetProperty("score").GetInt32(),
                    best: r.GetProperty("best_score").GetInt32(),
                    stag: r.GetProperty("stagnation").GetInt32()))
                .ToList();
            var baseScore = tv.GetProperty("base").GetDouble();
            var t = tv.GetProperty("T").GetInt64();
            var bestAtT = tv.GetProperty("best_at_t").GetDouble();
            var expected = tv.GetProperty("expected_pred_final").GetDouble();

            var prefix = WorldModel.BuildPrefix(rows, probeMs: 10_000, model!.K, baseScore, t);
            var pred = model.PredictFinal(prefix, bestAtT, baseScore);

            var relErr = Math.Abs(pred - expected) / Math.Max(1.0, Math.Abs(expected));
            Assert.True(relErr < 0.005,
                $"parity mismatch: pred={pred:F2} expected={expected:F2} relErr={relErr:P3}");
        }

        // per-budget thresholds are calibrated per horizon (q0.35 of predicted
        // finals among runs with that budget), so a 60s run must not use the
        // mixed-budget global threshold
        Assert.True(model!.Thresholds.Count >= 3);
        Assert.Equal(167848, model.Thresholds[60], tolerance: 500);
        Assert.Equal(model.Thresholds[60], model.ThresholdForBudget(60_000));
        // exact 300s key if present, and nearest calibrated budget (e.g. 75s -> 60s) wins
        if (model.Thresholds.TryGetValue(300, out var t300))
            Assert.Equal(t300, model.ThresholdForBudget(300_000));
        Assert.Equal(model.Thresholds[60], model.ThresholdForBudget(75_000));
    }
}
