using System.Text.Json;
using AcaTime.Algorithm.Genetic.Diagnostics;
using AcaTime.Algorithm.Genetic.Models;
using Xunit;

namespace AcaTime.Algorithm.Genetic.Tests;

public class RecoveryCriticTests
{
    private static string ModelPath(string name)
    {
        // AppContext.BaseDirectory = <repo>/AcaTime.Algorithm.Genetic.Tests/bin/<cfg>/net9.0/
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        return Path.Combine(root, "experiments", "learned-search", "data", name);
    }

    [Fact]
    public void RecoveryCriticParams_AreOffByDefault()
    {
        var parameters = new AlgorithmParams(new Dictionary<string, string>());

        Assert.False(parameters.RecoveryCriticEnabled);
        Assert.Null(parameters.RecoveryCriticModelFile);
        Assert.Equal(1, parameters.RecoveryCriticTopK);
    }

    [Fact]
    public void RecoveryCritic_MatchesExportedTestVectors()
    {
        var path = ModelPath("step2_critic_v2_portable.json");
        Assert.True(File.Exists(path), $"critic export not found at {path}");

        var critic = RecoveryCritic.TryLoad(path);
        Assert.NotNull(critic);
        Assert.True(critic.FeatureKeys.Length > 0);

        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var vectors = doc.RootElement.GetProperty("test_vectors").EnumerateArray().ToList();
        Assert.True(vectors.Count >= 3);

        foreach (var tv in vectors)
        {
            var x = tv.GetProperty("x").EnumerateArray().Select(v => v.GetDouble()).ToArray();
            var expected = tv.GetProperty("expected").GetDouble();

            var actual = critic.Predict(x);
            Assert.True(
                Math.Abs(actual - expected) <= 1e-6 * Math.Max(1.0, Math.Abs(expected)),
                $"critic mismatch: expected {expected}, got {actual}");

            // Same answer via the named-feature path used by the live loop.
            var named = new Dictionary<string, double>(StringComparer.Ordinal);
            var keys = doc.RootElement.GetProperty("feature_keys").EnumerateArray()
                .Select(k => k.GetString()!).ToArray();
            for (var i = 0; i < keys.Length; i++)
                named[keys[i]] = x[i];
            Assert.Equal(actual, critic.Predict(named), precision: 9);
        }
    }

    [Fact]
    public void RecoveryCriticV3_MatchesExportedTestVectors()
    {
        var path = ModelPath("step2_critic_v3.json");
        if (!File.Exists(path))
            return; // v3 trained after the collection batch; optional until present

        var critic = RecoveryCritic.TryLoad(path);
        Assert.NotNull(critic);
        Assert.Equal(22, critic.FeatureKeys.Length);

        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var vectors = doc.RootElement.GetProperty("test_vectors").EnumerateArray().ToList();
        Assert.True(vectors.Count >= 3);
        foreach (var tv in vectors)
        {
            var x = tv.GetProperty("x").EnumerateArray().Select(v => v.GetDouble()).ToArray();
            var expected = tv.GetProperty("expected").GetDouble();
            var actual = critic.Predict(x);
            Assert.True(
                Math.Abs(actual - expected) <= 1e-6 * Math.Max(1.0, Math.Abs(expected)),
                $"v3 critic mismatch: expected {expected}, got {actual}");
        }
    }

    [Fact]
    public void RecoveryCritic_TryLoadReturnsNullForMissingFile()
    {
        Assert.Null(RecoveryCritic.TryLoad(null));
        Assert.Null(RecoveryCritic.TryLoad(""));
        Assert.Null(RecoveryCritic.TryLoad("/nonexistent/step2_critic.json"));
    }
}
