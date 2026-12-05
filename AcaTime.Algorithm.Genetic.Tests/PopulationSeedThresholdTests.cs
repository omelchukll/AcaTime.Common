using AcaTime.Algorithm.Genetic.Services;
using Xunit;

namespace AcaTime.Algorithm.Genetic.Tests;

/// <summary>
/// Guards <see cref="GeneticScheduleAlgorithm.ComputeMinimumBranchScore"/>: the branch
/// threshold must accept the best seed in both fitness regimes. A negative ITC objective
/// (lums/iku) used to mirror the bound around zero and silently drop every seed, so the
/// run executed zero branches and returned the untouched seed.
/// </summary>
public class PopulationSeedThresholdTests
{
    [Fact]
    public void PositiveBest_KeepsLegacyRatioBehaviour()
    {
        // tg-fal17: best seed 992120, ratio 0.85 -> 843302 (bit-identical to the old
        // (int)(best * ratio) truncation, so tuned positive-score runs are unchanged).
        var threshold = GeneticScheduleAlgorithm.ComputeMinimumBranchScore(992_120, 0.85d);

        Assert.Equal(843_302L, threshold);
        Assert.True(992_120L >= threshold, "best seed must pass its own threshold");
    }

    [Fact]
    public void NegativeBest_StillAcceptsBestSeed()
    {
        // lums-fal17: best seed -18389648. The old code computed -15631200 (a *better*
        // score than the best seed) and dropped it.
        var threshold = GeneticScheduleAlgorithm.ComputeMinimumBranchScore(-18_389_648, 0.85d);

        Assert.Equal(-21_148_096L, threshold);
        Assert.True(-18_389_648L >= threshold, "negative best seed must pass its own threshold");
    }

    [Fact]
    public void NegativeBest_MirrorsRatioSoWorseSeedsAreRejected()
    {
        var threshold = GeneticScheduleAlgorithm.ComputeMinimumBranchScore(-100_000, 0.85d);

        Assert.Equal(-115_000L, threshold);
        Assert.True(-100_000L >= threshold);
        Assert.True(-110_000L >= threshold);
        Assert.False(-120_000L >= threshold);
    }

    [Fact]
    public void MissingBestSeed_AcceptsEverything()
    {
        var threshold = GeneticScheduleAlgorithm.ComputeMinimumBranchScore(int.MinValue, 0.85d);

        Assert.Equal(long.MinValue, threshold);
        Assert.True(int.MinValue >= threshold);
    }

    [Theory]
    [InlineData(0d)]
    [InlineData(-1d)]
    [InlineData(double.NaN)]
    public void InvalidRatio_FallsBackToDefault(double ratio)
    {
        var threshold = GeneticScheduleAlgorithm.ComputeMinimumBranchScore(1_000_000, ratio);

        Assert.Equal(850_000L, threshold);
    }

    [Fact]
    public void RatioAboveOne_IsClampedToBestSeedEquality()
    {
        var threshold = GeneticScheduleAlgorithm.ComputeMinimumBranchScore(1_000_000, 1.5d);

        Assert.Equal(1_000_000L, threshold);
        Assert.True(1_000_000L >= threshold);
    }
}
