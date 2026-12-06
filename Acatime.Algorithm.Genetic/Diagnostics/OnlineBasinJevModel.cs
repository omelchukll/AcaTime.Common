namespace AcaTime.Algorithm.Genetic.Diagnostics;

/// <summary>
/// Stage 3, Крок 2: онлайн basin-JEV модель поверх coupling-ембеддингів.
/// Конфліктний стан Z(S) ∈ R^16 (інваріантний до бічного ковзання 0-регретних класів),
/// кільцевий архів басейнів (64 × R^16) з новизною, residual JEPA-предиктор
/// Z_hat = (Z_before + W_p·u)/||·||, u = [Z_before; z_cluster] ∈ R^32, і голова
/// очікуваного покращення dE_hat = w_e·[Z_hat; z_cluster] + b_e.
/// У AcaTime estimation = 1e6 − cost, тому більший deltaEst = КРАЩЕ.
/// Оновлення — явний аналітичний SGD (double, lr, weight decay, кліп градієнта).
/// Гарячий шлях — zero-alloc (stackalloc).
/// </summary>
internal sealed class OnlineBasinJevModel
{
    public const int Dim = 16;
    public const int UDim = 32; // [Z(16); z_cluster(16)]
    public const int ArchiveCap = 64;
    public const float ArchiveNoveltyEps = 0.01f;

    private readonly float[] _wp = new float[Dim * UDim]; // старт 0
    private readonly float[] _we = new float[UDim];        // старт 0
    private float _be;                                     // старт 0
    // Голова допустимості перевставки: P_feas = sigmoid(w_f·[Z_hat; z_cluster] + b_f).
    // Окрема від value-голови, бо «чи вдасться взагалі переставити» і «наскільки стане
    // краще» — різні питання: перший на lums відповідає «ні» у 58% спроб.
    private readonly float[] _wf = new float[UDim];        // старт 0 → P_feas = 0.5
    private float _bf;
    private readonly float[] _archive = new float[ArchiveCap * Dim];
    private int _archCount;
    private int _archNext; // кільцевий індекс
    private readonly float _lr;
    private readonly float _weightDecay;
    // Голова допустимості бачить ОДИН лейбл на спробу ruin (десятки за прогін), а не тисячі
    // пар, як coupling-модель. Зі швидкістю JEPA-голови вона не встигає нічого вивчити за
    // 60-секундний прогін, тому крок окремий і великий: одне спостереження зсуває логіт
    // до ~1.4, BCE-градієнт сам гасить крок у міру впевненості.
    private readonly float _lrFeas;

    public OnlineBasinJevModel(float lr = 0.05f, float weightDecay = 1e-3f, float lrFeas = 2.0f)
    {
        _lr = lr;
        _weightDecay = weightDecay;
        _lrFeas = lrFeas;
    }

    public int ArchiveCount => _archCount;

    // Доступ для FD-тестів.
    internal Span<float> Wp => _wp.AsSpan();
    internal Span<float> We => _we.AsSpan();
    internal ref float Be => ref _be;
    internal Span<float> Wf => _wf.AsSpan();
    internal ref float Bf => ref _bf;

    private static void L2Normalize(Span<float> v)
    {
        double n = 0.0;
        foreach (var x in v) n += (double)x * x;
        n = Math.Sqrt(n);
        if (n < 1e-12) { v.Clear(); return; }
        float inv = (float)(1.0 / n);
        for (int i = 0; i < v.Length; i++) v[i] *= inv;
    }

    private static double Norm(ReadOnlySpan<float> v)
    {
        double n = 0.0;
        foreach (var x in v) n += (double)x * x;
        return Math.Sqrt(n);
    }

    /// <summary>
    /// Z(S): зважена сума sum log1p(Regret) * E[c] по topClasses з Regret &gt; 0,
    /// потім L2-нормалізація; нульова сума → нульовий вектор.
    /// </summary>
    public void ComputeConflictState(
        OnlineJepaCouplingModel coupling,
        IReadOnlyList<(int ClassIdx, long Regret)> topClasses,
        Span<float> outZ)
    {
        outZ.Clear();
        if (outZ.Length < Dim) return;
        Span<float> acc = outZ.Slice(0, Dim);
        for (int i = 0; i < topClasses.Count; i++)
        {
            var (ci, regret) = topClasses[i];
            if (regret <= 0) continue;
            float w = (float)Math.Log(1.0 + regret);
            Span<float> e = coupling.Embedding(ci);
            for (int d = 0; d < Dim; d++)
                acc[d] += w * e[d];
        }
        if (Norm(acc) < 1e-12)
            acc.Clear();
        else
            L2Normalize(acc);
    }

    /// <summary>Середнє E[c] по кластеру + L2-нормалізація.</summary>
    public void ComputeClusterEmbedding(
        OnlineJepaCouplingModel coupling,
        ReadOnlySpan<int> cluster,
        Span<float> outClusterZ)
    {
        outClusterZ.Clear();
        if (outClusterZ.Length < Dim || cluster.Length == 0) return;
        Span<float> acc = outClusterZ.Slice(0, Dim);
        for (int i = 0; i < cluster.Length; i++)
        {
            Span<float> e = coupling.Embedding(cluster[i]);
            for (int d = 0; d < Dim; d++)
                acc[d] += e[d];
        }
        for (int d = 0; d < Dim; d++)
            acc[d] /= cluster.Length;
        if (Norm(acc) < 1e-12)
            acc.Clear();
        else
            L2Normalize(acc);
    }

    /// <summary>min_v (1 − dot(z, Z_v)); порожній архів → 1.0.</summary>
    public float ComputeNovelty(ReadOnlySpan<float> z)
    {
        if (_archCount == 0)
            return 1.0f;
        double best = double.MaxValue;
        for (int i = 0; i < _archCount; i++)
        {
            double dot = 0.0;
            int o = i * Dim;
            for (int d = 0; d < Dim; d++)
                dot += (double)z[d] * _archive[o + d];
            double nov = 1.0 - dot;
            if (nov < best) best = nov;
        }
        return (float)best;
    }

    /// <summary>Додає z в архів лише якщо новизна > 0.01 (антидублікат).</summary>
    public bool AddToArchive(ReadOnlySpan<float> z)
    {
        if (ComputeNovelty(z) <= ArchiveNoveltyEps)
            return false;
        int o = _archNext * Dim;
        for (int d = 0; d < Dim; d++)
            _archive[o + d] = z[d];
        _archNext = (_archNext + 1) % ArchiveCap;
        if (_archCount < ArchiveCap)
            _archCount++;
        return true;
    }

    /// <summary>Предиктор + голова: Z_hat і dE_hat. outZHat/outU — scratch довжини ≥ Dim/UDim.</summary>
    private void Predict(
        ReadOnlySpan<float> zBefore,
        ReadOnlySpan<float> zCluster,
        Span<float> outZHat,
        Span<float> u, // scratch UDim
        out double dEHat,
        out double rawNorm)
    {
        for (int d = 0; d < Dim; d++)
            u[d] = zBefore[d];
        for (int d = 0; d < Dim; d++)
            u[Dim + d] = zCluster[d];

        // raw = zBefore + Wp·u
        Span<float> raw = outZHat.Slice(0, Dim);
        for (int i = 0; i < Dim; i++)
        {
            double acc = zBefore[i];
            int row = i * UDim;
            for (int j = 0; j < UDim; j++)
                acc += (double)_wp[row + j] * u[j];
            raw[i] = (float)acc;
        }
        double n = Math.Max(Norm(raw), 1e-6);
        rawNorm = n;
        for (int i = 0; i < Dim; i++)
            raw[i] = (float)(raw[i] / n);

        double de = _be;
        for (int j = 0; j < UDim; j++)
        {
            float u2 = j < Dim ? raw[j] : zCluster[j - Dim];
            de += (double)_we[j] * u2;
        }
        dEHat = de;
    }

    /// <summary>JEV = dE_hat + beta * novelty(Z_hat).</summary>
    public double ScoreCluster(ReadOnlySpan<float> zS, ReadOnlySpan<float> zCluster, double beta = 0.5)
    {
        Span<float> zHat = stackalloc float[Dim];
        Span<float> u = stackalloc float[UDim];
        Predict(zS, zCluster, zHat, u, out double dE, out _);
        return dE + beta * ComputeNovelty(zHat);
    }

    /// <summary>Сумарний loss L_jepa + L_val (double) — для FD-тесту.</summary>
    internal double ComputeLoss(
        ReadOnlySpan<float> zBefore,
        ReadOnlySpan<float> zCluster,
        ReadOnlySpan<float> zAfter,
        double deltaNorm)
    {
        Span<float> zHat = stackalloc float[Dim];
        Span<float> u = stackalloc float[UDim];
        Predict(zBefore, zCluster, zHat, u, out double dE, out _);
        double loss = 0.0;
        if (Norm(zAfter) > 0)
        {
            double dot = 0.0;
            for (int d = 0; d < Dim; d++)
                dot += (double)zHat[d] * zAfter[d];
            loss += 1.0 - dot;
        }
        loss += 0.5 * (dE - deltaNorm) * (dE - deltaNorm);
        return loss;
    }

    /// <summary>Аналітичні градієнти (double→float) по W_p, w_e, b_e — для FD-тесту і SGD.</summary>
    internal void ComputeGradients(
        ReadOnlySpan<float> zBefore,
        ReadOnlySpan<float> zCluster,
        ReadOnlySpan<float> zAfter,
        double deltaNorm,
        Span<float> gWp,
        Span<float> gWe,
        out float gBe)
    {
        Span<float> zHat = stackalloc float[Dim];
        Span<float> u = stackalloc float[UDim];
        Predict(zBefore, zCluster, zHat, u, out double dE, out double rawNorm);

        // dL/dZ_hat
        Span<double> dZhat = stackalloc double[Dim];
        bool jepaActive = Norm(zAfter) > 0;
        double resid = dE - deltaNorm;
        for (int d = 0; d < Dim; d++)
        {
            double g = resid * _we[d]; // від L_val
            if (jepaActive)
                g += -zAfter[d];       // від L_jepa
            dZhat[d] = g;
        }

        // dL/dr через проєкцію: (dZhat − Zhat·<Zhat,dZhat>)/n, де n = ||raw|| ДО нормалізації
        double n = rawNorm;
        double zd = 0.0;
        for (int d = 0; d < Dim; d++)
            zd += (double)zHat[d] * dZhat[d];
        Span<double> dr = stackalloc double[Dim];
        for (int d = 0; d < Dim; d++)
            dr[d] = (dZhat[d] - (double)zHat[d] * zd) / n;

        // Wp: dL/dWp[i][j] = dr[i] * u[j]
        for (int i = 0; i < Dim; i++)
        {
            int row = i * UDim;
            for (int j = 0; j < UDim; j++)
                gWp[row + j] = (float)(dr[i] * u[j]);
        }
        // w_e: dL/dw_e[j] = resid * u2[j], u2 = [Zhat; zCluster]
        for (int j = 0; j < UDim; j++)
        {
            float u2 = j < Dim ? zHat[j] : zCluster[j - Dim];
            gWe[j] = (float)(resid * u2);
        }
        gBe = (float)resid;
    }

    /// <summary>
    /// Онлайн-оновлення: SGD по W_p, w_e, b_e з weight decay і кліпінгом градієнта ≤ 1.
    /// deltaEstNorm = clamp((afterEst − beforeEst)/scale, −2, +2) — більший deltaEst = краще.
    /// </summary>
    public void Update(
        ReadOnlySpan<float> zBefore,
        ReadOnlySpan<float> zCluster,
        ReadOnlySpan<float> zAfter,
        double deltaEstNorm)
    {
        Span<float> gWp = stackalloc float[Dim * UDim];
        Span<float> gWe = stackalloc float[UDim];
        ComputeGradients(zBefore, zCluster, zAfter, deltaEstNorm, gWp, gWe, out float gBe);

        const float clip = 1.0f;
        for (int i = 0; i < _wp.Length; i++)
        {
            float g = Math.Clamp(gWp[i], -clip, clip) + _weightDecay * _wp[i];
            _wp[i] -= _lr * g;
        }
        for (int j = 0; j < _we.Length; j++)
        {
            float g = Math.Clamp(gWe[j], -clip, clip) + _weightDecay * _we[j];
            _we[j] -= _lr * g;
        }
        float gb = Math.Clamp(gBe, -clip, clip);
        _be -= _lr * gb;
    }

    private static double Sigmoid(double s)
    {
        if (s >= 0)
            return 1.0 / (1.0 + Math.Exp(-s));
        double e = Math.Exp(s);
        return e / (1.0 + e);
    }

    /// <summary>P(перевставка вдасться) за вже порахованим Z_hat і ембеддингом кластера.</summary>
    public float PredictFeas(ReadOnlySpan<float> zHat, ReadOnlySpan<float> zCluster)
    {
        double s = _bf;
        for (int j = 0; j < UDim; j++)
        {
            float u2 = j < Dim ? zHat[j] : zCluster[j - Dim];
            s += (double)_wf[j] * u2;
        }
        return (float)Sigmoid(s);
    }

    /// <summary>P_feas для пари (стан, кластер): рахує Z_hat тим самим предиктором.</summary>
    public float PredictFeasFor(ReadOnlySpan<float> zS, ReadOnlySpan<float> zCluster)
    {
        Span<float> zHat = stackalloc float[Dim];
        Span<float> u = stackalloc float[UDim];
        Predict(zS, zCluster, zHat, u, out _, out _);
        return PredictFeas(zHat, zCluster);
    }

    /// <summary>
    /// BCE допустимості (Z_hat трактується як константа — це голова поверх замороженого
    /// предиктора), плюс epsilon під логарифмом.
    /// </summary>
    internal double ComputeFeasLoss(ReadOnlySpan<float> zBefore, ReadOnlySpan<float> zCluster, double y)
    {
        Span<float> zHat = stackalloc float[Dim];
        Span<float> u = stackalloc float[UDim];
        Predict(zBefore, zCluster, zHat, u, out _, out _);
        double p = Math.Clamp(PredictFeas(zHat, zCluster), 1e-6, 1.0 - 1e-6);
        return -(y * Math.Log(p) + (1.0 - y) * Math.Log(1.0 - p));
    }

    /// <summary>Градієнти BCE по w_f, b_f (для FD-тесту і для SGD-кроку).</summary>
    internal void ComputeFeasGradients(
        ReadOnlySpan<float> zBefore,
        ReadOnlySpan<float> zCluster,
        double y,
        Span<float> gWf,
        out float gBf)
    {
        Span<float> zHat = stackalloc float[Dim];
        Span<float> u = stackalloc float[UDim];
        Predict(zBefore, zCluster, zHat, u, out _, out _);
        double p = PredictFeas(zHat, zCluster);
        double d = p - y;
        for (int j = 0; j < UDim; j++)
        {
            float u2 = j < Dim ? zHat[j] : zCluster[j - Dim];
            gWf[j] = (float)(d * u2);
        }
        gBf = (float)d;
    }

    /// <summary>
    /// Повне онлайн-оновлення після спроби ruin: голова допустимості вчиться завжди,
    /// JEPA-предиктор і value-голова — лише коли є що вчити (перевставка вдалась або
    /// існує Z_after).
    /// </summary>
    public void UpdateRuinOutcome(
        ReadOnlySpan<float> zBefore,
        ReadOnlySpan<float> zCluster,
        ReadOnlySpan<float> zAfter,
        bool reinsertOk,
        double deltaEstNorm)
    {
        // Порядок важливий: спершу JEPA-крок, потім BCE на вже оновленому предикторі.
        // Інакше голова допустимості вчиться на застарілому Z_hat, який тут-таки зсувається
        // (виміряно: P_feas(A) падала до 0.27 на 10-му оновленні й повзла назад).
        if (reinsertOk || Norm(zAfter) > 0)
        {
            Update(zBefore, zCluster, zAfter, deltaEstNorm);
            if (Norm(zAfter) > 0)
                AddToArchive(zAfter);
        }

        Span<float> gWf = stackalloc float[UDim];
        ComputeFeasGradients(zBefore, zCluster, reinsertOk ? 1.0 : 0.0, gWf, out float gBf);
        const float clip = 1.0f;
        for (int j = 0; j < _wf.Length; j++)
        {
            float g = Math.Clamp(gWf[j], -clip, clip) + _weightDecay * _wf[j];
            _wf[j] -= _lrFeas * g;
        }
        _bf -= _lrFeas * Math.Clamp(gBf, -clip, clip);
    }

    /// <summary>
    /// Оцінка кластера для ruin: P_feas * max(0.05, JEV) − cooldown. Множення на
    /// допустимість, а не додавання: на насиченій сітці lums кластер із гарним JEV, який
    /// неможливо переставити, коштує 15 мс і нічого не дає.
    /// </summary>
    public double ScoreRuinCluster(
        ReadOnlySpan<float> zS,
        ReadOnlySpan<float> zCluster,
        double beta,
        double cooldownPenalty,
        out float outPFeas)
    {
        Span<float> zHat = stackalloc float[Dim];
        Span<float> u = stackalloc float[UDim];
        Predict(zS, zCluster, zHat, u, out double dE, out _);
        float pFeas = PredictFeas(zHat, zCluster);
        float nov = ComputeNovelty(zHat);
        outPFeas = pFeas;
        double jev = dE + beta * nov;
        return pFeas * Math.Max(0.05, jev) - cooldownPenalty;
    }

    /// <summary>deltaEstNorm = clamp((afterEst − beforeEst)/scale, −2, +2).</summary>
    public static double NormalizeDeltaEst(int afterEst, int beforeEst)
    {
        double scale = Math.Max(100.0, 0.01 * Math.Max(1, 1_000_000 - beforeEst));
        return Math.Clamp((afterEst - beforeEst) / scale, -2.0, 2.0);
    }
}
