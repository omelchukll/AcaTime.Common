using AcaTime.Algorithm.Genetic.Diagnostics;
using Xunit;

namespace AcaTime.Algorithm.Genetic.Tests;

public class LatentTabuMemoryTests
{
    [Fact]
    public void RingBuffer_ComputesCosineSimilarity_AndWrapsAtCapacity()
    {
        const int dim = LatentTabuMemory.Dim;
        var mem = new LatentTabuMemory(capacity: 32);

        Assert.Equal(0, mem.Count);
        Assert.Equal(0f, mem.MaxCosineSimilarity(new float[dim])); // empty / zero

        var zero = new float[dim];
        Assert.False(mem.Push(zero));

        var bad = new float[dim];
        bad[0] = float.NaN;
        Assert.False(mem.Push(bad));

        var e0 = new float[dim];
        e0[0] = 3.5f; // non-unit input should be normalized internally
        Assert.True(mem.Push(e0));
        Assert.Equal(1, mem.Count);
        Assert.Equal(1f, mem.MaxCosineSimilarity(e0), precision: 5);

        var opp = new float[dim];
        opp[0] = -2.0f;
        Assert.Equal(-1f, mem.MaxCosineSimilarity(opp), precision: 5);

        var e1 = new float[dim];
        e1[1] = 1.0f;
        Assert.Equal(0f, mem.MaxCosineSimilarity(e1), precision: 5);

        // Fill ring buffer to wrap past entry 0 (which stored e0)
        for (var i = 0; i < 32; i++)
        {
            var v = new float[dim];
            v[2 + (i % (dim - 2))] = 1.0f;
            Assert.True(mem.Push(v));
        }

        Assert.Equal(32, mem.Count);
        Assert.Equal(33, mem.Pushes);
        // e0 has been overwritten by entries along axes 2..47
        Assert.Equal(0f, mem.MaxCosineSimilarity(e0), precision: 5);

        mem.RecordKick(applied: true, escapeNorm: 2.5f, maxTabuCos: 0.25f);
        var summary = mem.TelemetrySummary();
        Assert.Contains("entries=32 ", summary);
        Assert.Contains("pushes=33 ", summary);
        Assert.Contains("kicks=1/1 ", summary);

        mem.Reset();
        Assert.Equal(0, mem.Count);
        Assert.Equal(0, mem.Pushes);
        Assert.Equal(0, mem.KicksApplied);
    }

    [Fact]
    public void ComputeLatentKickScore_ObeysExpectedMonotonicities()
    {
        var lowEsc = MoveJevJepaModel.ComputeLatentKickScore(
            escapeNorm: 0.5f, predD1Norm: -0.2f, predD2Norm: 0.8f, centeredRank12: 0.5f,
            logPFeas: -0.05f, budgetNorm: 1.0f, maxTabuCos: 0.1f,
            alphaEscape: 1.0f, betaUnlock: 0.75f, etaTabu: 1.5f);

        var highEsc = MoveJevJepaModel.ComputeLatentKickScore(
            escapeNorm: 3.0f, predD1Norm: -0.2f, predD2Norm: 0.8f, centeredRank12: 0.5f,
            logPFeas: -0.05f, budgetNorm: 1.0f, maxTabuCos: 0.1f,
            alphaEscape: 1.0f, betaUnlock: 0.75f, etaTabu: 1.5f);

        var highUnlock = MoveJevJepaModel.ComputeLatentKickScore(
            escapeNorm: 0.5f, predD1Norm: -0.2f, predD2Norm: 2.4f, centeredRank12: 0.5f,
            logPFeas: -0.05f, budgetNorm: 1.0f, maxTabuCos: 0.1f,
            alphaEscape: 1.0f, betaUnlock: 0.75f, etaTabu: 1.5f);

        var highTabu = MoveJevJepaModel.ComputeLatentKickScore(
            escapeNorm: 0.5f, predD1Norm: -0.2f, predD2Norm: 0.8f, centeredRank12: 0.5f,
            logPFeas: -0.05f, budgetNorm: 1.0f, maxTabuCos: 0.95f,
            alphaEscape: 1.0f, betaUnlock: 0.75f, etaTabu: 1.5f);

        var deepCliff = MoveJevJepaModel.ComputeLatentKickScore(
            escapeNorm: 0.5f, predD1Norm: -2.5f, predD2Norm: 0.8f, centeredRank12: 0.5f,
            logPFeas: -0.05f, budgetNorm: 1.0f, maxTabuCos: 0.1f,
            alphaEscape: 1.0f, betaUnlock: 0.75f, etaTabu: 1.5f);

        Assert.True(highEsc > lowEsc);
        Assert.True(highUnlock > lowEsc);
        Assert.True(highTabu < lowEsc);
        Assert.True(deepCliff < lowEsc);
    }
}
