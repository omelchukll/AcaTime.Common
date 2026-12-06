using AcaTime.Algorithm.Genetic.Diagnostics;
using Xunit;

namespace AcaTime.Algorithm.Genetic.Tests;

public class OnlineBasinJevModelTests
{
    private static OnlineJepaCouplingModel MakeCoupling(int n = 60, int feat = 6, int seed = 11)
    {
        var f = new float[n * feat];
        var r = new Random(seed);
        for (int i = 0; i < f.Length; i++) f[i] = (float)r.NextDouble();
        for (int c = 0; c < n; c++)
        {
            float nn = 0;
            for (int k = 0; k < feat; k++) nn += f[c * feat + k] * f[c * feat + k];
            nn = MathF.Sqrt(nn);
            for (int k = 0; k < feat; k++) f[c * feat + k] /= nn;
        }
        return new OnlineJepaCouplingModel(n, f, feat, dim: 16, seed: seed);
    }

    private static float[] UnitVec(int dim, int seed)
    {
        var v = new float[dim];
        var r = new Random(seed);
        for (int i = 0; i < dim; i++) v[i] = (float)r.NextDouble() - 0.5f;
        float n = 0;
        foreach (var x in v) n += x * x;
        n = MathF.Sqrt(n);
        for (int i = 0; i < dim; i++) v[i] /= n;
        return v;
    }

    [Fact]
    public void Gradients_Wp_We_Be_MatchFiniteDifference()
    {
        const int dim = OnlineBasinJevModel.Dim, udim = OnlineBasinJevModel.UDim;
        var model = new OnlineBasinJevModel();
        // Ненульові стартові ваги, щоб градієнти були ненульовими
        var rng = new Random(3);
        for (int i = 0; i < model.Wp.Length; i++) model.Wp[i] = (float)(rng.NextDouble() - 0.5) * 0.2f;
        for (int j = 0; j < model.We.Length; j++) model.We[j] = (float)(rng.NextDouble() - 0.5) * 0.2f;
        model.Be = 0.1f;

        var zB = UnitVec(dim, 1);
        var zC = UnitVec(dim, 2);
        var zA = UnitVec(dim, 3);
        double t = 0.7;

        Span<float> gWp = stackalloc float[dim * udim];
        Span<float> gWe = stackalloc float[udim];
        model.ComputeGradients(zB, zC, zA, t, gWp, gWe, out float gBe);

        const float eps = 1e-3f;
        // Wp
        for (int idx = 0; idx < model.Wp.Length; idx += 37) // семпл по всій матриці
        {
            float old = model.Wp[idx];
            model.Wp[idx] = old + eps;
            double lp = model.ComputeLoss(zB, zC, zA, t);
            model.Wp[idx] = old - eps;
            double lm = model.ComputeLoss(zB, zC, zA, t);
            model.Wp[idx] = old;
            double numeric = (lp - lm) / (2.0 * eps);
            Assert.True(Math.Abs(numeric - gWp[idx]) < 1e-4,
                $"Wp[{idx}]: analytic={gWp[idx]} numeric={numeric}");
        }
        // We
        for (int j = 0; j < udim; j++)
        {
            float old = model.We[j];
            model.We[j] = old + eps;
            double lp = model.ComputeLoss(zB, zC, zA, t);
            model.We[j] = old - eps;
            double lm = model.ComputeLoss(zB, zC, zA, t);
            model.We[j] = old;
            double numeric = (lp - lm) / (2.0 * eps);
            Assert.True(Math.Abs(numeric - gWe[j]) < 1e-4,
                $"We[{j}]: analytic={gWe[j]} numeric={numeric}");
        }
        // Be
        {
            float old = model.Be;
            model.Be = old + eps;
            double lp = model.ComputeLoss(zB, zC, zA, t);
            model.Be = old - eps;
            double lm = model.ComputeLoss(zB, zC, zA, t);
            model.Be = old;
            double numeric = (lp - lm) / (2.0 * eps);
            Assert.True(Math.Abs(numeric - gBe) < 1e-4,
                $"Be: analytic={gBe} numeric={numeric}");
        }
    }

    [Fact]
    public void Functional_PredictorLearns_ArchiveDedups_AndJevRanksBetterClusterHigher()
    {
        const int dim = OnlineBasinJevModel.Dim;
        var coupling = MakeCoupling();
        var model = new OnlineBasinJevModel(lr: 0.05f);

        // два кластери: A = класи 0..9 (веде в новий басейн, позитивний delta),
        // B = класи 10..19 (в уже відвіданий басейн, негативний delta)
        var clusterA = Enumerable.Range(0, 10).ToArray();
        var clusterB = Enumerable.Range(10, 10).ToArray();
        var zAfterA = UnitVec(dim, 21); // новий басейн
        var zAfterB = UnitVec(dim, 22); // відвіданий басейн
        var zS = UnitVec(dim, 23);

        Span<float> zcA = stackalloc float[dim];
        Span<float> zcB = stackalloc float[dim];
        model.ComputeClusterEmbedding(coupling, clusterA, zcA);
        model.ComputeClusterEmbedding(coupling, clusterB, zcB);

        // архів: басейн B уже відвіданий
        Assert.True(model.AddToArchive(zAfterB));
        Assert.False(model.AddToArchive(zAfterB)); // дублікат відхилено
        Assert.Equal(1, model.ArchiveCount);
        Assert.True(model.AddToArchive(zAfterA));
        Assert.Equal(2, model.ArchiveCount);

        double CosLoss(ReadOnlySpan<float> zc, ReadOnlySpan<float> zAfter)
        {
            Span<float> zHat = stackalloc float[dim];
            // через ComputeLoss: L_jepa = 1 - dot(Z_hat, Z_after)
            return model.ComputeLoss(zS, zc, zAfter, 0.0);
        }
        double lossA0 = CosLoss(zcA, zAfterA);
        double lossB0 = CosLoss(zcB, zAfterB);

        // 100 синтетичних оновлень: A → zAfterA з delta +1.2, B → zAfterB з delta −0.8
        for (int step = 0; step < 100; step++)
        {
            model.Update(zS, zcA, zAfterA, 1.2);
            model.Update(zS, zcB, zAfterB, -0.8);
        }

        double lossA1 = CosLoss(zcA, zAfterA);
        double lossB1 = CosLoss(zcB, zAfterB);
        Assert.True(lossA1 < lossA0, $"cosine loss A не зменшилась: {lossA0:F4} -> {lossA1:F4}");
        Assert.True(lossB1 < lossB0, $"cosine loss B не зменшилась: {lossB0:F4} -> {lossB1:F4}");

        // JEV: кластер A (новий басейн, позитивний delta) має вищий score, ніж B
        double jevA = model.ScoreCluster(zS, zcA, beta: 0.5);
        double jevB = model.ScoreCluster(zS, zcB, beta: 0.5);
        Assert.True(jevA > jevB, $"JEV A={jevA:F4} має бути > JEV B={jevB:F4}");
    }

    [Fact]
    public void FeasHead_Gradients_Wf_Bf_MatchFiniteDifference()
    {
        const int dim = OnlineBasinJevModel.Dim, udim = OnlineBasinJevModel.UDim;
        var model = new OnlineBasinJevModel();
        var rng = new Random(5);
        for (int j = 0; j < model.Wf.Length; j++) model.Wf[j] = (float)(rng.NextDouble() - 0.5) * 0.4f;
        model.Bf = 0.2f;

        var zB = UnitVec(dim, 41);
        var zC = UnitVec(dim, 42);

        foreach (double y in new[] { 1.0, 0.0 })
        {
            Span<float> gWf = stackalloc float[udim];
            model.ComputeFeasGradients(zB, zC, y, gWf, out float gBf);

            const float eps = 1e-3f;
            for (int j = 0; j < udim; j++)
            {
                float old = model.Wf[j];
                model.Wf[j] = old + eps;
                double lp = model.ComputeFeasLoss(zB, zC, y);
                model.Wf[j] = old - eps;
                double lm = model.ComputeFeasLoss(zB, zC, y);
                model.Wf[j] = old;
                double numeric = (lp - lm) / (2.0 * eps);
                Assert.True(Math.Abs(numeric - gWf[j]) < 1e-4,
                    $"Wf[{j}] y={y}: analytic={gWf[j]} numeric={numeric}");
            }
            {
                float old = model.Bf;
                model.Bf = old + eps;
                double lp = model.ComputeFeasLoss(zB, zC, y);
                model.Bf = old - eps;
                double lm = model.ComputeFeasLoss(zB, zC, y);
                model.Bf = old;
                double numeric = (lp - lm) / (2.0 * eps);
                Assert.True(Math.Abs(numeric - gBf) < 1e-4,
                    $"Bf y={y}: analytic={gBf} numeric={numeric}");
            }
        }
    }

    [Fact]
    public void FeasHead_LearnsWhichClusterCanBeReinserted_AndScoreRuinPrefersIt()
    {
        const int dim = OnlineBasinJevModel.Dim;
        var coupling = MakeCoupling();
        // Вищий lr: тест про роздільність голови, а не про швидкість навчання в прогоні.
        var model = new OnlineBasinJevModel(lr: 0.3f);

        const int n = 60;
        var clusterA = Enumerable.Range(0, 8).ToArray();   // завжди переставляється
        var zA0 = new float[dim];
        model.ComputeClusterEmbedding(coupling, clusterA, zA0);
        // B — класи, протилежні A у латентному просторі, інакше cos(zcA, zcB) ≈ 0.99 і
        // жодна голова не розділить їх (перевірено: випадкові кластери дають 0.986).
        var ordered = Enumerable.Range(0, n)
            .Where(c => !clusterA.Contains(c))
            .OrderBy(c =>
            {
                var e = coupling.Embedding(c);
                double dot = 0;
                for (int d = 0; d < dim; d++) dot += (double)zA0[d] * e[d];
                return dot;
            })
            .ToArray();
        var clusterB = ordered.Take(8).ToArray();          // завжди валиться на перевставці
        var zAfterA = UnitVec(dim, 51);
        var zNone = new float[dim];
        var zS = UnitVec(dim, 52);

        Span<float> zcA = stackalloc float[dim];
        Span<float> zcB = stackalloc float[dim];
        model.ComputeClusterEmbedding(coupling, clusterA, zcA);
        model.ComputeClusterEmbedding(coupling, clusterB, zcB);

        float pFeasA0 = model.PredictFeasFor(zS, zcA);
        float pFeasB0 = model.PredictFeasFor(zS, zcB);
        Assert.Equal(0.5f, pFeasA0, 3); // старт: нулі → 0.5
        Assert.Equal(0.5f, pFeasB0, 3);

        var trace = new System.Text.StringBuilder();
        for (int step = 0; step < 60; step++)
        {
            model.UpdateRuinOutcome(zS, zcA, zAfterA, reinsertOk: true, deltaEstNorm: 0.8);
            model.UpdateRuinOutcome(zS, zcB, zNone, reinsertOk: false, deltaEstNorm: 0.0);
            if (step % 10 == 9)
                trace.Append($"[{step + 1}] A={model.PredictFeasFor(zS, zcA):F3} B={model.PredictFeasFor(zS, zcB):F3} ");
        }

        float pFeasA = model.PredictFeasFor(zS, zcA);
        float pFeasB = model.PredictFeasFor(zS, zcB);
        Assert.True(pFeasA > 0.75f, $"P_feas(A)={pFeasA:F3} має бути > 0.75 | {trace}");
        Assert.True(pFeasB < 0.25f, $"P_feas(B)={pFeasB:F3} має бути < 0.25");

        double scoreA = model.ScoreRuinCluster(zS, zcA, beta: 0.5, cooldownPenalty: 0.0, out float sA);
        double scoreB = model.ScoreRuinCluster(zS, zcB, beta: 0.5, cooldownPenalty: 0.0, out float sB);
        Assert.Equal(pFeasA, sA, 3);
        Assert.Equal(pFeasB, sB, 3);
        Assert.True(scoreA > scoreB, $"ScoreRuinCluster(A)={scoreA:F4} має бути > (B)={scoreB:F4}");

        // Cooldown справді віднімається (а не множиться): провалений якір не виграє.
        double cooledA = model.ScoreRuinCluster(zS, zcA, beta: 0.5, cooldownPenalty: 5.0, out _);
        Assert.True(cooledA < scoreA, $"cooldown не діє: {cooledA:F4} vs {scoreA:F4}");
    }

    [Fact]
    public void Speed_100ScorePlusUpdate_Under5ms_Release()
    {
        const int dim = OnlineBasinJevModel.Dim;
        var coupling = MakeCoupling();
        var model = new OnlineBasinJevModel();
        var cluster = Enumerable.Range(0, 8).ToArray();
        var zS = UnitVec(dim, 31);
        var zA = UnitVec(dim, 32);
        Span<float> zc = stackalloc float[dim];
        model.ComputeClusterEmbedding(coupling, cluster, zc);

        long bestMs = long.MaxValue;
        for (int rep = 0; rep < 3; rep++)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 100; i++)
            {
                model.ScoreCluster(zS, zc, 0.5);
                model.Update(zS, zc, zA, 0.5);
            }
            sw.Stop();
            bestMs = Math.Min(bestMs, sw.ElapsedMilliseconds);
        }
        Assert.True(bestMs < 5,
            $"100 ScoreCluster+Update took {bestMs} ms (budget 5 ms)");
    }
}
