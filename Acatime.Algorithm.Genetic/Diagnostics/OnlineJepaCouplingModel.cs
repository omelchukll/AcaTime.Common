namespace AcaTime.Algorithm.Genetic.Diagnostics;

/// <summary>
/// Stage 3, Крок 1: онлайн self-supervised coupling-модель (JEPA-стиль) у чистому C#.
/// На кожен клас c ∈ [0..N) — нормований латентний вектор E[c] ∈ R^dim (плоский float[N*dim]).
/// Ініціалізація — детермінована з нормованих статичних ознак класу через фіксовану
/// (seeded, ортонормовану) проєкційну матрицю + L2-нормалізація. Оновлення — InfoNCE
/// по косинусній схожості (температура tau) з K негативами, явний аналітичний SGD-крок
/// (double-накопичення всередині) і негайною L2-нормалізацією (антиколапс).
/// Гарячий шлях — zero-alloc (stackalloc, без LINQ).
/// </summary>
internal sealed class OnlineJepaCouplingModel
{
    public const float Tau = 0.2f;
    public const float DefaultLr = 0.05f;
    public const int DefaultNegCount = 4;

    private readonly float[] _e; // classCount * dim, кожен вектор L2-нормований
    private readonly int _classCount;
    private readonly int _dim;
    private readonly Random _rng;
    private readonly float _lr;
    private readonly int _negCount;

    public OnlineJepaCouplingModel(
        int classCount,
        ReadOnlySpan<float> staticFeatures, // classCount * featCount, вже нормовані
        int featCount,
        int dim = 16,
        int seed = 1337,
        float lr = DefaultLr,
        int negCount = DefaultNegCount)
    {
        if (classCount <= 0) throw new ArgumentOutOfRangeException(nameof(classCount));
        if (featCount <= 0) throw new ArgumentOutOfRangeException(nameof(featCount));
        if (staticFeatures.Length < classCount * featCount)
            throw new ArgumentException("staticFeatures too short", nameof(staticFeatures));
        _classCount = classCount;
        _dim = dim;
        _lr = lr;
        _negCount = negCount;
        _rng = new Random(seed);
        _e = new float[classCount * dim];

        // Фіксована ортонормована проєкція: seeded Gaussian matrix featCount x dim,
        // ортонормалізація стовпців (Грам-Шмідт) для детермінованості.
        var w = new float[featCount * dim];
        var gauss = new Random(seed ^ 0x5EED);
        for (int i = 0; i < w.Length; i++)
            w[i] = NextGaussian(gauss);
        OrthonormalizeColumns(w, featCount, dim);

        for (int c = 0; c < classCount; c++)
        {
            Span<float> vec = _e.AsSpan(c * dim, dim);
            for (int d = 0; d < dim; d++)
            {
                double acc = 0.0;
                for (int f = 0; f < featCount; f++)
                    acc += staticFeatures[c * featCount + f] * w[f * dim + d];
                vec[d] = (float)acc;
            }
            L2Normalize(vec);
        }
    }

    public int ClassCount => _classCount;
    public int Dim => _dim;

    /// <summary>Доступ до латентного вектора класу (для тестів/діагностики).</summary>
    internal Span<float> Embedding(int ci) => _e.AsSpan(ci * _dim, _dim);

    private static float NextGaussian(Random r)
    {
        double u1 = 1.0 - r.NextDouble();
        double u2 = r.NextDouble();
        return (float)(Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2));
    }

    private static void OrthonormalizeColumns(float[] w, int rows, int cols)
    {
        for (int c = 0; c < cols; c++)
        {
            for (int p = 0; p < c; p++)
            {
                double dot = 0.0;
                for (int r = 0; r < rows; r++)
                    dot += (double)w[r * cols + c] * w[r * cols + p];
                for (int r = 0; r < rows; r++)
                    w[r * cols + c] -= (float)dot * w[r * cols + p];
            }
            double norm = 0.0;
            for (int r = 0; r < rows; r++)
                norm += (double)w[r * cols + c] * w[r * cols + c];
            norm = Math.Sqrt(norm);
            if (norm < 1e-8) norm = 1e-8;
            for (int r = 0; r < rows; r++)
                w[r * cols + c] /= (float)norm;
        }
    }

    private static void L2Normalize(Span<float> v)
    {
        double n = 0.0;
        foreach (var x in v) n += (double)x * x;
        n = Math.Sqrt(n);
        if (n < 1e-12)
        {
            v.Clear();
            if (v.Length > 0) v[0] = 1f;
            return;
        }
        float inv = (float)(1.0 / n);
        for (int i = 0; i < v.Length; i++)
            v[i] *= inv;
    }

    private static double DotD(int classCount, float[] e, int dim, int a, int b)
    {
        double s = 0.0;
        int oa = a * dim, ob = b * dim;
        for (int d = 0; d < dim; d++)
            s += (double)e[oa + d] * e[ob + d];
        return s;
    }

    /// <summary>InfoNCE loss для однієї позитивної пари (i,j) з фіксованими негативами (double).</summary>
    internal double InfoNceLoss(int i, int j, ReadOnlySpan<int> negatives)
    {
        double zPos = DotD(_classCount, _e, _dim, i, j) / Tau;
        double maxZ = zPos;
        Span<double> zNeg = stackalloc double[negatives.Length];
        for (int k = 0; k < negatives.Length; k++)
        {
            zNeg[k] = DotD(_classCount, _e, _dim, i, negatives[k]) / Tau;
            if (zNeg[k] > maxZ) maxZ = zNeg[k];
        }
        double ePos = Math.Exp(zPos - maxZ);
        double sum = ePos;
        for (int k = 0; k < negatives.Length; k++)
            sum += Math.Exp(zNeg[k] - maxZ);
        return -(zPos - maxZ - Math.Log(sum));
    }

    /// <summary>
    /// Аналітичні градієнти InfoNCE по e_i, e_j і негативах (double-накопичення,
    /// на виході float) — для finite-difference тесту і для SGD-кроку.
    /// </summary>
    internal void InfoNceGradients(
        int i, int j, ReadOnlySpan<int> negatives,
        Span<float> gradI, Span<float> gradJ, Span<float> gradNegs)
    {
        double zPos = DotD(_classCount, _e, _dim, i, j) / Tau;
        double maxZ = zPos;
        Span<double> zNeg = stackalloc double[negatives.Length];
        for (int k = 0; k < negatives.Length; k++)
        {
            zNeg[k] = DotD(_classCount, _e, _dim, i, negatives[k]) / Tau;
            if (zNeg[k] > maxZ) maxZ = zNeg[k];
        }
        double ePos = Math.Exp(zPos - maxZ);
        double sum = ePos;
        Span<double> pNeg = stackalloc double[negatives.Length];
        for (int k = 0; k < negatives.Length; k++)
        {
            pNeg[k] = Math.Exp(zNeg[k] - maxZ);
            sum += pNeg[k];
        }
        double pPos = ePos / sum; // dL/dz_pos = pPos - 1
        for (int k = 0; k < negatives.Length; k++)
            pNeg[k] /= sum;

        int oi = i * _dim, oj = j * _dim;
        for (int d = 0; d < _dim; d++)
        {
            double gi = (pPos - 1.0) * _e[oj + d];
            double gj = (pPos - 1.0) * _e[oi + d];
            for (int k = 0; k < negatives.Length; k++)
            {
                int on = negatives[k] * _dim;
                gi += pNeg[k] * _e[on + d];
                gradNegs[k * _dim + d] = (float)(pNeg[k] * _e[oi + d] / Tau);
            }
            gradI[d] = (float)(gi / Tau);
            gradJ[d] = (float)(gj / Tau);
        }
    }

    /// <summary>
    /// Один SGD-крок по позитивній парі (i,j,w) з K випадковими негативами.
    /// Zero-alloc: негативи й градієнти — на stackalloc.
    /// </summary>
    internal void RecordCoupling(int i, int j, float w)
    {
        if (i < 0 || j < 0 || i >= _classCount || j >= _classCount || i == j)
            return;
        // Захист від виродження: на крихітних розкладах (n = 3 серії) різних негативів
        // фізично менше, ніж _negCount, і цикл нижче ніколи б не заповнився.
        int k = Math.Min(_negCount, Math.Max(0, _classCount - 2));
        Span<int> negs = stackalloc int[k];
        int filled = 0;
        while (filled < k)
        {
            int n = _rng.Next(_classCount);
            if (n == i || n == j) continue;
            bool dup = false;
            for (int t = 0; t < filled; t++)
                if (negs[t] == n) { dup = true; break; }
            if (dup) continue;
            negs[filled++] = n;
        }
        RecordCouplingWithNegatives(i, j, w, negs);
    }

    /// <summary>SGD-крок із наперед заданими негативами (детерміновано для тестів).</summary>
    internal void RecordCouplingWithNegatives(int i, int j, float w, ReadOnlySpan<int> negatives)
    {
        Span<float> gradI = stackalloc float[_dim];
        Span<float> gradJ = stackalloc float[_dim];
        Span<float> gradNegs = stackalloc float[negatives.Length * _dim];
        InfoNceGradients(i, j, negatives, gradI, gradJ, gradNegs);

        float lr = _lr * Math.Clamp(w, 0f, 10f);
        int oi = i * _dim, oj = j * _dim;
        for (int d = 0; d < _dim; d++)
        {
            _e[oi + d] -= lr * gradI[d];
            _e[oj + d] -= lr * gradJ[d];
        }
        for (int kIdx = 0; kIdx < negatives.Length; kIdx++)
        {
            int on = negatives[kIdx] * _dim;
            for (int d = 0; d < _dim; d++)
                _e[on + d] -= lr * gradNegs[kIdx * _dim + d];
            L2Normalize(_e.AsSpan(on, _dim));
        }
        L2Normalize(_e.AsSpan(oi, _dim));
        L2Normalize(_e.AsSpan(oj, _dim));
    }

    /// <summary>
    /// Пакетне онлайн-оновлення з кільцевого буфера пар (anchor, coupled, weight):
    /// один InfoNCE-SGD крок на пару. Zero-alloc на гарячому шляху.
    /// </summary>
    public void RecordCouplingBatch(ReadOnlySpan<(int Anchor, int Coupled, float Weight)> batch)
    {
        for (int p = 0; p < batch.Length; p++)
            RecordCoupling(batch[p].Anchor, batch[p].Coupled, batch[p].Weight);
    }

    /// <summary>
    /// Топ-k найближчих до anchorCi класів за dot(E[anchor], E[c]) серед candidatePool.
    /// Повертає кількість записаних у output (≤ k), без алокацій.
    /// </summary>
    public int GetLatentKnnCluster(int anchorCi, int k, ReadOnlySpan<int> candidatePool, Span<int> output)
    {
        if (anchorCi < 0 || anchorCi >= _classCount || k <= 0)
            return 0;
        int m = Math.Min(k, output.Length);
        Span<float> bestScores = stackalloc float[m];
        Span<int> bestIds = stackalloc int[m];
        int filled = 0;
        int oa = anchorCi * _dim;

        for (int p = 0; p < candidatePool.Length; p++)
        {
            int c = candidatePool[p];
            if (c == anchorCi || c < 0 || c >= _classCount)
                continue;
            double s = 0.0;
            int oc = c * _dim;
            for (int d = 0; d < _dim; d++)
                s += (double)_e[oa + d] * _e[oc + d];
            float sf = (float)s;
            if (filled == m && sf <= bestScores[m - 1])
                continue;
            int pos = 0;
            while (pos < filled && bestScores[pos] >= sf)
                pos++;
            int shiftTo = Math.Min(filled, m - 1);
            for (int t = shiftTo; t > pos; t--)
            {
                bestScores[t] = bestScores[t - 1];
                bestIds[t] = bestIds[t - 1];
            }
            bestScores[pos] = sf;
            bestIds[pos] = c;
            if (filled < m) filled++;
        }
        for (int t = 0; t < filled; t++)
            output[t] = bestIds[t];
        return filled;
    }
}
