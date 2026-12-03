using AcaTime.Algorithm.Genetic.Diagnostics;
using Xunit;

namespace AcaTime.Algorithm.Genetic.Tests;

public class OnlineLatentAdapterTests
{
    [Fact]
    public void ProjectionMatrices_AreRowOrthonormal()
    {
        CheckOrthonormal(OnlineLatentAdapter.ProjDZFlat, 4, MoveJevJepaModel.DModel);
        CheckOrthonormal(OnlineLatentAdapter.ProjZSFlat, 3, MoveJevJepaModel.DModel);
    }

    [Fact]
    public void ShermanMorrison_MatchesExactBatchRidge_WhenGammaIsOne()
    {
        const int dim = OnlineLatentAdapter.FeatureDim;
        const double reg = 10.0;
        const int n = 50;

        var adapter = new OnlineLatentAdapter(forgetting: 1.0, ridgeReg: reg);
        var xData = new double[n, dim];
        var yData = new double[n];
        var rng = new Random(42);
        var psi = new float[dim];

        for (var t = 0; t < n; t++)
        {
            for (var j = 0; j < dim; j++)
            {
                var v = (rng.NextDouble() * 2.0 - 1.0) * 0.7;
                xData[t, j] = v;
                psi[j] = (float)v;
                // Record exact float32 value actually fed to Sherman-Morrison
                xData[t, j] = psi[j];
            }
            var rawY = 0.4 * xData[t, 0] - 0.8 * xData[t, 3] + 0.25 * xData[t, 9] + (rng.NextDouble() - 0.5) * 0.1;
            var y = Math.Clamp(rawY, -5.0, 5.0);
            yData[t] = y;
            adapter.Update(psi, y);
        }

        // Solve (reg*I + X^T X) * [P | w] = [I | X^T y] directly by Gaussian elimination
        var a = new double[dim, dim];
        var xTy = new double[dim];
        for (var i = 0; i < dim; i++)
        {
            a[i, i] = reg;
            for (var t = 0; t < n; t++)
            {
                xTy[i] += xData[t, i] * yData[t];
                for (var j = 0; j < dim; j++)
                    a[i, j] += xData[t, i] * xData[t, j];
            }
        }

        var (exactP, exactW) = SolveBatch(a, xTy, dim);

        var gotW = new double[dim];
        var gotP = new double[dim * dim];
        adapter.CopyWeights(gotW);
        adapter.CopyCovariance(gotP);

        var maxDw = 0.0;
        var maxDp = 0.0;
        for (var i = 0; i < dim; i++)
        {
            maxDw = Math.Max(maxDw, Math.Abs(gotW[i] - exactW[i]));
            for (var j = 0; j < dim; j++)
                maxDp = Math.Max(maxDp, Math.Abs(gotP[i * dim + j] - exactP[i, j]));
        }

        Assert.True(maxDw < 1e-8, $"Weight max diff {maxDw:E3} >= 1e-8");
        Assert.True(maxDp < 1e-8, $"Covariance max diff {maxDp:E3} >= 1e-8");
    }

    [Fact]
    public void DiscountedRls_RemainsStableUnderRankDeficientUpdates()
    {
        const int dim = OnlineLatentAdapter.FeatureDim;
        const double reg = 10.0;
        var adapter = new OnlineLatentAdapter(forgetting: 0.995, ridgeReg: reg);
        var psi = new float[dim];
        var rng = new Random(123);

        // Excite only axes 0, 1, 2 for 3,000 updates (leaving axes 3..15 unexcited)
        for (var t = 0; t < 3000; t++)
        {
            Array.Clear(psi);
            psi[0] = 1f;
            psi[1] = (float)(rng.NextDouble() * 2.0 - 1.0);
            psi[2] = (float)(rng.NextDouble() * 2.0 - 1.0);
            adapter.Update(psi, 0.5 * psi[1] - 0.3 * psi[2]);
        }

        var w = new double[dim];
        var p = new double[dim * dim];
        adapter.CopyWeights(w);
        adapter.CopyCovariance(p);

        var maxDiag = 0.0;
        for (var i = 0; i < dim; i++)
        {
            Assert.True(double.IsFinite(w[i]));
            var diag = p[i * dim + i];
            Assert.True(double.IsFinite(diag) && diag >= 1e-9);
            maxDiag = Math.Max(maxDiag, diag);
            for (var j = 0; j < dim; j++)
            {
                Assert.True(double.IsFinite(p[i * dim + j]));
                Assert.True(Math.Abs(p[i * dim + j] - p[j * dim + i]) < 1e-12);
            }
        }

        Assert.True(maxDiag <= (1.0 / reg) + 1e-6, $"Covariance windup exceeded 1/reg: {maxDiag}");
    }

    [Fact]
    public void OnlineAdapter_LearnsLinearSignalAndShrinksSeenUncertainty()
    {
        const int dim = OnlineLatentAdapter.FeatureDim;
        var adapter = new OnlineLatentAdapter(forgetting: 0.995, ridgeReg: 10.0);

        var seenPsi = new float[dim];
        seenPsi[0] = 1f;
        seenPsi[1] = 1f;

        var unseenPsi = new float[dim];
        unseenPsi[15] = MathF.Sqrt(2f); // same L2 norm as seenPsi, completely orthogonal

        var (_, stdSeenBefore) = adapter.ScoreResidualAndStd(seenPsi);
        for (var t = 0; t < 40; t++)
            adapter.Update(seenPsi, 1.5);

        var (residSeenAfter, stdSeenAfter) = adapter.ScoreResidualAndStd(seenPsi);
        var (_, stdUnseenAfter) = adapter.ScoreResidualAndStd(unseenPsi);

        Assert.True(residSeenAfter > 1.2f, $"Expected residual convergence toward 1.5, got {residSeenAfter}");
        Assert.True(stdSeenAfter < stdSeenBefore * 0.5f, $"Expected seen std shrinkage: before={stdSeenBefore}, after={stdSeenAfter}");
        Assert.True(stdSeenAfter < stdUnseenAfter, $"Expected seen std ({stdSeenAfter}) < unseen std ({stdUnseenAfter})");
        Assert.Contains("updates=40 ", adapter.TelemetrySummary());
    }

    [Fact]
    public void AdaptiveResidualTarget_TracksEmpiricalMoveScale_AcrossItcOffsetAndAcaTime()
    {
        var itcAdapter = new OnlineLatentAdapter();
        // Even with occasional -1,000,000 cliffs, the 85%-trimmed median ignores cliffs and stays near +30
        for (var i = 0; i < 16; i++)
            itcAdapter.ComputeAdaptiveResidualTarget(true, (i % 8 == 0) ? -1_000_000 : 30 + (i % 3) * 10, 0f);

        Assert.InRange(itcAdapter.CurrentDeltaScale, 20.0, 60.0);
        var itcSignal = itcAdapter.ComputeAdaptiveResidualTarget(true, 30, 0f);
        Assert.True(itcSignal > 0.5 && itcSignal < 2.0, $"Expected O(1) adaptive signal for ITC +30, got {itcSignal}");
        Assert.Contains("scale=", itcAdapter.TelemetrySummary());

        var acaAdapter = new OnlineLatentAdapter();
        for (var i = 0; i < 16; i++)
            acaAdapter.ComputeAdaptiveResidualTarget(true, (i % 2 == 0) ? 20_000 : -18_000, 0f);

        Assert.InRange(acaAdapter.CurrentDeltaScale, 15_000.0, 25_000.0);
        var acaSignal = acaAdapter.ComputeAdaptiveResidualTarget(true, 20_000, 0f);
        Assert.True(acaSignal > 0.5 && acaSignal < 2.0, $"Expected O(1) adaptive signal for AcaTime +20k, got {acaSignal}");
    }

    [Fact]
    public void AdaptiveResidualTarget_DoesNotCollapseScaleOnLatePlateau()
    {
        var adapter = new OnlineLatentAdapter();
        for (var i = 0; i < 128; i++)
            adapter.ComputeAdaptiveResidualTarget(true, (i % 2 == 0) ? 20_000 : -18_000, 0f);

        var scaleAfterWarmup = adapter.CurrentDeltaScale;
        Assert.InRange(scaleAfterWarmup, 15_000.0, 25_000.0);

        for (var i = 0; i < 200; i++)
            adapter.ComputeAdaptiveResidualTarget(true, (i % 2 == 0) ? 300 : -250, 0f);

        Assert.InRange(adapter.CurrentDeltaScale, 15_000.0, 25_000.0);
        Assert.Equal(scaleAfterWarmup, adapter.CurrentDeltaScale, precision: 6);
        Assert.Contains("frozen=1", adapter.TelemetrySummary());
    }

    [Fact]
    public void AdaptiveResidualTarget_RecoversMajorMoveScale_OnBimodalDistribution()
    {
        var adapter = new OnlineLatentAdapter();
        for (var i = 0; i < 128; i++)
        {
            var delta = (i % 20 < 13)
                ? ((i % 2 == 0) ? 300 : -250)
                : ((i % 2 == 0) ? 25_000 : -22_000);
            adapter.ComputeAdaptiveResidualTarget(true, delta, 0f);
        }

        var scaleAfterWarmup = adapter.CurrentDeltaScale;
        Assert.InRange(scaleAfterWarmup, 8_000.0, 35_000.0);

        for (var i = 0; i < 200; i++)
            adapter.ComputeAdaptiveResidualTarget(true, (i % 2 == 0) ? 300 : -250, 0f);

        Assert.InRange(adapter.CurrentDeltaScale, 8_000.0, 35_000.0);
        Assert.Equal(scaleAfterWarmup, adapter.CurrentDeltaScale, precision: 6);
        Assert.Contains("frozen=1", adapter.TelemetrySummary());
    }

    [Fact]
    public void AdaptiveResidualTarget_IgnoresFrequentItcSentinelCliffs_AboveTwentyPercent()
    {
        var adapter = new OnlineLatentAdapter();
        for (var i = 0; i < 128; i++)
        {
            var delta = (i % 10 < 3)
                ? -1_000_000
                : ((i % 2 == 0) ? 1 : -1) * (20 + (i % 5) * 20);
            adapter.ComputeAdaptiveResidualTarget(true, delta, 0f);
        }

        Assert.InRange(adapter.CurrentDeltaScale, 20.0, 200.0);
        Assert.Contains("frozen=1", adapter.TelemetrySummary());
    }

    [Fact]
    public void AdaptiveResidualTarget_IgnoresItcCliffs_EvenWhenMedianExceedsOneThousand()
    {
        var adapter = new OnlineLatentAdapter();
        for (var i = 0; i < 128; i++)
        {
            var bucket = i % 20;
            int delta;
            if (bucket < 7) // 35% sentinel cliffs
                delta = -1_000_000;
            else if (bucket < 12) // 25% ~1,200 moves pushing median above 1,000
                delta = 1_200;
            else // 40% ITC 60..120 moves
                delta = ((i % 2 == 0) ? 1 : -1) * (60 + (i % 4) * 20);
            adapter.ComputeAdaptiveResidualTarget(true, delta, 0f);
        }

        Assert.InRange(adapter.CurrentDeltaScale, 40.0, 2000.0);
        Assert.Contains("frozen=1", adapter.TelemetrySummary());
    }

    [Fact]
    public void StrictPosTtaTarget_RanksPositiveAboveZeroAndTreatsZeroAsWastedTrial()
    {
        var adapter = new OnlineLatentAdapter();
        for (var i = 0; i < 32; i++)
            adapter.ComputeAdaptiveResidualTarget(true, ((i % 2 == 0) ? 1 : -1) * 80, 0f, strictPosMode: true);

        var tPos = adapter.ComputeAdaptiveResidualTarget(true, 40, 0f, strictPosMode: true);
        var tZero = adapter.ComputeAdaptiveResidualTarget(true, 0, 0f, strictPosMode: true);
        var tNeg = adapter.ComputeAdaptiveResidualTarget(true, -40, 0f, strictPosMode: true);
        var tCliff = adapter.ComputeAdaptiveResidualTarget(true, -1_000_000, 0f, strictPosMode: true);
        var tInfeas = adapter.ComputeAdaptiveResidualTarget(false, 0, 0f, strictPosMode: true);

        Assert.True(tPos > 0.5, $"Expected positive strict target > 0.5, got {tPos}");
        Assert.True(tZero < 0.0 && tZero >= tNeg, $"Expected 0 > zero >= neg: zero={tZero}, neg={tNeg}");
        Assert.True(tNeg > tCliff, $"Expected neg ({tNeg}) > cliff ({tCliff})");
        Assert.Equal(-2.0, tCliff, precision: 6);
        Assert.Equal(tInfeas, tCliff, precision: 6);
    }

    private static void CheckOrthonormal(ReadOnlySpan<float> mat, int rows, int cols)
    {
        for (var r1 = 0; r1 < rows; r1++)
        {
            var row1 = mat.Slice(r1 * cols, cols);
            for (var r2 = 0; r2 <= r1; r2++)
            {
                var row2 = mat.Slice(r2 * cols, cols);
                var dot = 0.0;
                for (var c = 0; c < cols; c++)
                    dot += row1[c] * row2[c];
                var expected = r1 == r2 ? 1.0 : 0.0;
                Assert.True(Math.Abs(dot - expected) < 1e-6, $"Row ({r1},{r2}) dot={dot}, expected={expected}");
            }
        }
    }

    private static (double[,] P, double[] W) SolveBatch(double[,] a, double[] rhsW, int n)
    {
        // Augmented matrix [A | I | rhsW]
        var cols = 2 * n + 1;
        var m = new double[n, cols];
        for (var i = 0; i < n; i++)
        {
            for (var j = 0; j < n; j++)
                m[i, j] = a[i, j];
            m[i, n + i] = 1.0;
            m[i, 2 * n] = rhsW[i];
        }

        for (var col = 0; col < n; col++)
        {
            var pivot = col;
            for (var r = col + 1; r < n; r++)
            {
                if (Math.Abs(m[r, col]) > Math.Abs(m[pivot, col]))
                    pivot = r;
            }
            for (var j = col; j < cols; j++)
                (m[col, j], m[pivot, j]) = (m[pivot, j], m[col, j]);

            var diag = m[col, col];
            for (var j = col; j < cols; j++)
                m[col, j] /= diag;

            for (var r = 0; r < n; r++)
            {
                if (r == col) continue;
                var f = m[r, col];
                for (var j = col; j < cols; j++)
                    m[r, j] -= f * m[col, j];
            }
        }

        var p = new double[n, n];
        var w = new double[n];
        for (var i = 0; i < n; i++)
        {
            for (var j = 0; j < n; j++)
                p[i, j] = m[i, n + j];
            w[i] = m[i, 2 * n];
        }
        return (p, w);
    }
}
