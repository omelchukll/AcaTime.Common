using AcaTime.Algorithm.Genetic.Diagnostics;
using AcaTime.Algorithm.Genetic.Models;
using AcaTime.Algorithm.Genetic.Services.CheapEval;
using Xunit;

namespace AcaTime.Algorithm.Genetic.Tests;

/// <summary>
/// Спринт 2C, крок 1: у мета-режимі <c>JevJepaMetaEnabled=true</c> coupling-модель мусить
/// реально прогріватись на парах витіснень. У 2B вона лишалась холодною (<c>pairs=0</c>) через
/// гейт <c>EnsureInit</c>, який перевіряв лише <c>ItcJepaRuinEnabled</c> — ці тести фіксують
/// корінь, а не симптом.
/// </summary>
public class OnlineRuinJepaMetaWarmupTests : IDisposable
{
    private static string RepoRoot() =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));

    private static string? MetaPath(string ds)
    {
        var p = Path.Combine(RepoRoot(), "itc2019-benchmark", "out", ds, "meta.json");
        return File.Exists(p) ? p : null;
    }

    public void Dispose() => OnlineRuinJepa.Reset(new AlgorithmParams(new Dictionary<string, string>()));

    [Fact]
    public void MetaMode_RecordsPairs_AndWarmsWithoutItcJepaFlag()
    {
        var meta = MetaPath("lums-fal17");
        if (meta == null)
            return; // без підготовлених даних ITC тест не має сенсу

        // Тільки мета-прапорець: ItcJepaRuinEnabled лишається false — саме ця комбінація була зламана.
        var pars = new AlgorithmParams(new Dictionary<string, string>
        {
            ["JevJepaMetaEnabled"] = "true",
        });
        Assert.False(pars.ItcJepaRuinEnabled);
        OnlineRuinJepa.Reset(pars);
        Assert.True(OnlineRuinJepa.Enabled);

        var model = ItcProblemModel.LoadOrGet(meta);
        Assert.True(model.ClassCount > 8);
        Assert.False(OnlineRuinJepa.CouplingInitialized);

        // Реальні пари: (ci, ci+1) — різні класи, тому жодна не має впасти в «дубль».
        for (int i = 0; i + 1 < 80; i++)
            OnlineRuinJepa.RecordPair(model, i % (model.ClassCount - 1), i % (model.ClassCount - 1) + 1);

        Assert.True(OnlineRuinJepa.CouplingInitialized, "coupling-модель не ініціалізувалась у мета-режимі");
        Assert.True(OnlineRuinJepa.PairsForTests >= 64,
            $"записано лише {OnlineRuinJepa.PairsForTests} пар замість >= 64");
        Assert.True(OnlineRuinJepa.Warm, "модель не прогрілась після 64 пар (мета-поріг)");
        Assert.Equal(0, OnlineRuinJepa.DroppedPairsForTests);
    }

    [Fact]
    public void SelfPairs_AreCountedAsDuplicates_NotDrops()
    {
        var meta = MetaPath("lums-fal17");
        if (meta == null)
            return;

        OnlineRuinJepa.Reset(new AlgorithmParams(new Dictionary<string, string>
        {
            ["JevJepaMetaEnabled"] = "true",
        }));
        var model = ItcProblemModel.LoadOrGet(meta);
        for (int i = 0; i < 10; i++)
            OnlineRuinJepa.RecordPair(model, 3, 3);
        Assert.Equal(0, OnlineRuinJepa.PairsForTests);
        Assert.Equal(0, OnlineRuinJepa.DroppedPairsForTests);
        Assert.Equal(10, OnlineRuinJepa.DuplicatePairsForTests);
    }

    [Fact]
    public void DisabledMode_RecordsNothing()
    {
        var meta = MetaPath("lums-fal17");
        if (meta == null)
            return;

        OnlineRuinJepa.Reset(new AlgorithmParams(new Dictionary<string, string>()));
        var model = ItcProblemModel.LoadOrGet(meta);
        for (int i = 0; i < 10; i++)
            OnlineRuinJepa.RecordPair(model, i, i + 5);
        Assert.False(OnlineRuinJepa.Enabled);
        Assert.Equal(0, OnlineRuinJepa.PairsForTests);
        Assert.False(OnlineRuinJepa.CouplingInitialized);
    }
}
