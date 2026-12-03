using AcaTime.Algorithm.Genetic.Diagnostics;
using Xunit;

namespace AcaTime.Algorithm.Genetic.Tests;

public class SurrogateMetaGateTests
{
    [Fact]
    public void SelectUseJepa_AlternatesDuringWarmup()
    {
        var gate = new SurrogateMetaGate(discount: 0.985, ucbC: 0.35, warmupCallsPerArm: 8);

        for (var t = 0; t < 16; t++)
        {
            var expected = (t % 2) == 0;
            Assert.Equal(expected, gate.SelectUseJepa());
            gate.RecordOutcome(expected, gain: 0, elapsedMs: 20.0, deltaScale: 100.0);
        }
    }

    [Fact]
    public void MetaGate_PrefersJepa_WhenJepaHasHigherRewardPerSecond()
    {
        var gate = new SurrogateMetaGate(discount: 0.985, ucbC: 0.35, warmupCallsPerArm: 8);

        for (var t = 0; t < 16; t++)
        {
            var useJepa = gate.SelectUseJepa();
            if (useJepa)
                gate.RecordOutcome(true, gain: t % 2 == 0 ? 40_000 : 20_000, elapsedMs: 25.0, deltaScale: 20_000.0);
            else
                gate.RecordOutcome(false, gain: t % 4 == 1 ? 20_000 : 0, elapsedMs: 55.0, deltaScale: 20_000.0);
        }

        var postWarmupJepa = 0;
        const int postWarmupTotal = 200;
        for (var t = 0; t < postWarmupTotal; t++)
        {
            var useJepa = gate.SelectUseJepa();
            if (useJepa)
            {
                postWarmupJepa++;
                gate.RecordOutcome(true, gain: t % 3 == 0 ? 35_000 : 15_000, elapsedMs: 25.0, deltaScale: 20_000.0);
            }
            else
            {
                gate.RecordOutcome(false, gain: t % 6 == 0 ? 15_000 : 0, elapsedMs: 55.0, deltaScale: 20_000.0);
            }
        }

        Assert.True(postWarmupJepa > 150, $"Expected >75% JEPA share, got {postWarmupJepa}/{postWarmupTotal}");
        Assert.True(gate.PreferJepa);
    }

    [Fact]
    public void MetaGate_ShiftsToExact_WhenJepaRewardDriesUpInFastRegime()
    {
        var gate = new SurrogateMetaGate(discount: 0.985, ucbC: 0.35, warmupCallsPerArm: 8);

        // Phase 1: early calls where JEPA wins cleanly
        for (var t = 0; t < 60; t++)
        {
            var useJepa = gate.SelectUseJepa();
            gate.RecordOutcome(useJepa, gain: useJepa ? 60 : 10, elapsedMs: 20.0, deltaScale: 40.0);
        }

        // Phase 2: non-stationary plateau (as on tg-spr18) where Exact finds gains and JEPA dries up
        var lateExactCount = 0;
        const int lateWindow = 80;
        const int drySteps = 180;
        for (var t = 0; t < drySteps; t++)
        {
            var useJepa = gate.SelectUseJepa();
            if (!useJepa && t >= drySteps - lateWindow)
                lateExactCount++;
            gate.RecordOutcome(
                useJepa,
                gain: useJepa ? 0 : (t % 3 == 0 ? 50 : 0),
                elapsedMs: useJepa ? 22.0 : 30.0,
                deltaScale: 40.0);
        }

        Assert.True(lateExactCount > lateWindow / 2, $"Expected majority Exact in late window, got {lateExactCount}/{lateWindow}");
        Assert.False(gate.PreferJepa);
        var summary = gate.TelemetrySummary();
        Assert.Contains("jepa_calls=", summary);
        Assert.Contains("rate_jepa=", summary);
        Assert.Contains("rate_exact=", summary);
    }

    [Fact]
    public void MetaGate_ValuesMajorJepaGainsOverTinyExactCrumbs_AndIsUnbiasedAtZeroReward()
    {
        var zeroGate = new SurrogateMetaGate();
        for (var t = 0; t < 30; t++)
            zeroGate.RecordOutcome(usedJepa: t < 24, gain: 0, elapsedMs: t < 24 ? 30.0 : 50.0, deltaScale: 20_000.0);
        Assert.True(zeroGate.PreferJepa);

        var gate = new SurrogateMetaGate();
        for (var t = 0; t < 24; t++)
        {
            var useJepa = gate.SelectUseJepa();
            if (useJepa)
                gate.RecordOutcome(true, gain: (t % 5 == 0) ? 25_000 : 0, elapsedMs: 25.0, deltaScale: 20_000.0);
            else
                gate.RecordOutcome(false, gain: 150, elapsedMs: 55.0, deltaScale: 20_000.0);
        }

        var postWarmupJepa = 0;
        const int postWarmupTotal = 200;
        for (var t = 0; t < postWarmupTotal; t++)
        {
            var useJepa = gate.SelectUseJepa();
            if (useJepa)
            {
                postWarmupJepa++;
                gate.RecordOutcome(true, gain: (t % 5 == 0) ? 25_000 : 0, elapsedMs: 25.0, deltaScale: 20_000.0);
            }
            else
            {
                gate.RecordOutcome(false, gain: 150, elapsedMs: 55.0, deltaScale: 20_000.0);
            }
        }

        Assert.True(postWarmupJepa > 150, $"Expected >75% JEPA share, got {postWarmupJepa}/{postWarmupTotal}");
        Assert.True(gate.PreferJepa);
    }

    [Fact]
    public void MetaGate_PreservesRatioAtLowSteadyStateRates()
    {
        var gate = new SurrogateMetaGate();
        for (var t = 0; t < 24; t++)
        {
            var useJepa = gate.SelectUseJepa();
            gate.RecordOutcome(useJepa, gain: useJepa ? 40 : 20, elapsedMs: 50.0, deltaScale: 20_000.0);
        }

        var postWarmupJepa = 0;
        const int postWarmupTotal = 200;
        for (var t = 0; t < postWarmupTotal; t++)
        {
            var useJepa = gate.SelectUseJepa();
            if (useJepa)
                postWarmupJepa++;
            gate.RecordOutcome(useJepa, gain: useJepa ? 40 : 20, elapsedMs: 50.0, deltaScale: 20_000.0);
        }

        Assert.True(postWarmupJepa > 150, $"Expected >75% JEPA share at low steady rates, got {postWarmupJepa}/{postWarmupTotal}");
        Assert.True(gate.PreferJepa);
    }

    [Fact]
    public void MetaGate_WakesJepaEveryFourthCallDuringStagnation_AndResetsWhenDisabled()
    {
        var gate = new SurrogateMetaGate(discount: 0.985, ucbC: 0.25, warmupCallsPerArm: 8);
        for (var t = 0; t < 16; t++)
        {
            var useJepa = gate.SelectUseJepa();
            if (useJepa)
                gate.RecordOutcome(true, gain: 0, elapsedMs: 50.0, deltaScale: 1000.0);
            else
                gate.RecordOutcome(false, gain: 5000, elapsedMs: 10.0, deltaScale: 1000.0);
        }

        Assert.False(gate.PreferJepa);
        Assert.False(gate.SelectUseJepa(false));

        Assert.Equal(
            new[] { false, false, false, true },
            new[]
            {
                gate.SelectUseJepa(true),
                gate.SelectUseJepa(true),
                gate.SelectUseJepa(true),
                gate.SelectUseJepa(true)
            });

        Assert.False(gate.SelectUseJepa(true));
        Assert.False(gate.SelectUseJepa(true));
        Assert.False(gate.SelectUseJepa(false));

        Assert.Equal(
            new[] { false, false, false, true },
            new[]
            {
                gate.SelectUseJepa(true),
                gate.SelectUseJepa(true),
                gate.SelectUseJepa(true),
                gate.SelectUseJepa(true)
            });
    }
}
