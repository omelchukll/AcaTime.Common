using AcaTime.Algorithm.Genetic.Diagnostics;
using Xunit;

namespace AcaTime.Algorithm.Genetic.Tests;

public class OnlineJepaCouplingModelTests
{
    private static float[] MakeFeatures(int classCount, int featCount, int seed, bool clustered, int clusterCount = 0)
    {
        var f = new float[classCount * featCount];
        var r = new Random(seed);
        for (int c = 0; c < classCount; c++)
        {
            for (int k = 0; k < featCount; k++)
                f[c * featCount + k] = clustered && k < clusterCount
                    ? (k == c % clusterCount ? 1f : 0f)
                    : (float)r.NextDouble();
        }
        // L2-нормалізація ознак класу
        for (int c = 0; c < classCount; c++)
        {
            float n = 0f;
            for (int k = 0; k < featCount; k++)
                n += f[c * featCount + k] * f[c * featCount + k];
            n = MathF.Sqrt(n);
            if (n < 1e-12f) n = 1f;
            for (int k = 0; k < featCount; k++)
                f[c * featCount + k] /= n;
        }
        return f;
    }

    [Fact]
    public void InfoNce_AnalyticGradient_MatchesFiniteDifference()
    {
        const int n = 12, feat = 6, dim = 8;
        var model = new OnlineJepaCouplingModel(n, MakeFeatures(n, feat, seed: 7, clustered: false), feat, dim: dim, seed: 42);
        int i = 2, j = 5;
        int[] negs = { 0, 3, 8, 11 };

        Span<float> gradI = stackalloc float[dim];
        Span<float> gradJ = stackalloc float[dim];
        Span<float> gradNegs = stackalloc float[negs.Length * dim];
        model.InfoNceGradients(i, j, negs, gradI, gradJ, gradNegs);

        const float eps = 1e-3f;
        // numeric grad по e_i
        for (int d = 0; d < dim; d++)
        {
            var ei = model.Embedding(i);
            float old = ei[d];
            ei[d] = old + eps;
            double lp = model.InfoNceLoss(i, j, negs);
            ei[d] = old - eps;
            double lm = model.InfoNceLoss(i, j, negs);
            ei[d] = old;
            double numeric = (lp - lm) / (2.0 * eps);
            Assert.True(Math.Abs(numeric - gradI[d]) < 1e-4,
                $"gradI[{d}]: analytic={gradI[d]} numeric={numeric}");
        }
        // numeric grad по e_j
        for (int d = 0; d < dim; d++)
        {
            var ej = model.Embedding(j);
            float old = ej[d];
            ej[d] = old + eps;
            double lp = model.InfoNceLoss(i, j, negs);
            ej[d] = old - eps;
            double lm = model.InfoNceLoss(i, j, negs);
            ej[d] = old;
            double numeric = (lp - lm) / (2.0 * eps);
            Assert.True(Math.Abs(numeric - gradJ[d]) < 1e-4,
                $"gradJ[{d}]: analytic={gradJ[d]} numeric={numeric}");
        }
        // numeric grad по негативах
        for (int k = 0; k < negs.Length; k++)
        {
            for (int d = 0; d < dim; d++)
            {
                var en = model.Embedding(negs[k]);
                float old = en[d];
                en[d] = old + eps;
                double lp = model.InfoNceLoss(i, j, negs);
                en[d] = old - eps;
                double lm = model.InfoNceLoss(i, j, negs);
                en[d] = old;
                double numeric = (lp - lm) / (2.0 * eps);
                Assert.True(Math.Abs(numeric - gradNegs[k * dim + d]) < 1e-4,
                    $"gradNeg[{k}][{d}]: analytic={gradNegs[k * dim + d]} numeric={numeric}");
            }
        }
    }

    [Fact]
    public void Functional_ThreeHiddenClusters_RecoveredByKnn_After200Updates_AndUnitNorms()
    {
        const int perCluster = 10, clusters = 3, n = perCluster * clusters, feat = 6, dim = 16;
        // Початкові ознаки навмисно випадкові (кластери задані лише парами витіснень).
        var model = new OnlineJepaCouplingModel(n, MakeFeatures(n, feat, seed: 99, clustered: false), feat, dim: dim, seed: 1337);

        var rng = new Random(2024);
        var batch = new (int, int, float)[16];
        for (int step = 0; step < 200; step++)
        {
            int bi = 0;
            while (bi < batch.Length)
            {
                int a = rng.Next(n);
                int cluster = a / perCluster;
                int b = cluster * perCluster + rng.Next(perCluster);
                if (a == b) continue;
                batch[bi++] = (a, b, 1f);
            }
            model.RecordCouplingBatch(batch);
        }

        // recall: частка top-k, що в тому ж кластері, >= 0.90 для кожного anchor
        var pool = new int[n];
        for (int c = 0; c < n; c++) pool[c] = c;
        var outBuf = new int[5];
        double totalRecall = 0;
        for (int anchor = 0; anchor < n; anchor++)
        {
            int cnt = model.GetLatentKnnCluster(anchor, 5, pool, outBuf);
            Assert.Equal(5, cnt);
            int same = 0;
            for (int t = 0; t < cnt; t++)
                if (outBuf[t] / perCluster == anchor / perCluster)
                    same++;
            totalRecall += (double)same / cnt;
        }
        double meanRecall = totalRecall / n;
        Assert.True(meanRecall >= 0.90, $"mean recall@5 = {meanRecall:F3} < 0.90");

        // норми всіх векторів == 1.0 ± 1e-5 (антиколапс)
        for (int c = 0; c < n; c++)
        {
            float norm = 0f;
            foreach (var x in model.Embedding(c)) norm += x * x;
            Assert.True(MathF.Abs(MathF.Sqrt(norm) - 1f) < 1e-5f, $"class {c} norm={MathF.Sqrt(norm)}");
        }
    }

    [Fact]
    public void Speed_1000BatchesPlus100Knn_Under10ms_Release()
    {
        const int n = 1000, feat = 6, dim = 16;
        var model = new OnlineJepaCouplingModel(n, MakeFeatures(n, feat, seed: 5, clustered: false), feat, dim: dim, seed: 7);
        var rng = new Random(1);
        var batch = new (int, int, float)[1];
        var pool = new int[n];
        for (int c = 0; c < n; c++) pool[c] = c;
        var outBuf = new int[8];

        // min із 3 прогонів — стійко до коротких піків навантаження при паралельних тестах
        long bestMs = long.MaxValue;
        for (int rep = 0; rep < 3; rep++)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int step = 0; step < 1000; step++)
            {
                batch[0] = (rng.Next(n), rng.Next(n), 1f);
                model.RecordCouplingBatch(batch);
            }
            for (int q = 0; q < 100; q++)
                model.GetLatentKnnCluster(rng.Next(n), 8, pool, outBuf);
            sw.Stop();
            bestMs = Math.Min(bestMs, sw.ElapsedMilliseconds);
        }
        Assert.True(bestMs < 10,
            $"1000 batch updates + 100 knn took {bestMs} ms (budget 10 ms)");
    }
}
