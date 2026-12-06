using System;
using System.Collections.Generic;

namespace AcaTime.Algorithm.Genetic.Diagnostics;

/// <summary>
/// Спринт 2B, Level-2: єдиний універсальний мета-контролер над п'ятьма ручками пошуку.
/// <para>
/// Вхідний контекст <c>x_meta ∈ R^24</c>: живий конфліктний стан <c>Z_s ∈ R^16</c> (той самий,
/// що годує ruin-JEV) плюс <c>dyn ∈ R^8</c> — ковзні ознаки останнього вікна ітерацій
/// (частка hard-заблокованих ходів, частка кімнатних блокувань, темп покращень, log1p(stagnation),
/// латентна швидкість <c>1 − dot(Z_now, Z_prev)</c>, EMA корисності ruin, чи активний slack,
/// частка прогресу бюджету).
/// </para>
/// <para>
/// Для кожної ручки <c>a</c> тримаються три речі: residual JEPA-предиктор наступного стану
/// <c>Z_hat = normalize(Z_s + W_p[a] · x_meta)</c>, контекстна голова цінності
/// <c>u_hat(a) = w_u[a] · [Z_hat; dyn] + b_u[a]</c> (цінність за мілісекунду) і статистика
/// викликів/витрат. Вибір — <c>u_hat + cUcb·sqrt(ln N / (1 + n_a))</c> плюс зсув у бік новизни,
/// коли пошук застряг; прогрів — round-robin, плюс примусовий зонд ручки, що не викликалась
/// довше 64 ітерацій.
/// </para>
/// <para>
/// Delayed credit закриває розрив «ручка відкрила басейн, best покращився через кілька ітерацій»:
/// коли покращення best перетинається з класами, які зачепила ручка, їй донараховується бонус.
/// Уся математика — явний аналітичний SGD у double, гарячий шлях без алокацій.
/// </para>
/// </summary>
internal sealed class OnlineJevJepaMetaController
{
    public const int Dim = 16;
    public const int DynDim = 8;
    public const int MetaDim = Dim + DynDim; // 24
    public const int Arms = 5;

    private const float LrJepa = 0.05f;
    private const float LrVal = 0.15f;
    private const float WeightDecay = 1e-3f;
    private const float GradClip = 1.0f;
    private const double CUcb = 0.25;
    private const double BetaShift = 0.15;
    private const int WarmupPerArm = 3;
    private const int IdleProbeIters = 64;

    // W_p[a]: R^24 → R^16 (residual до Z_s).
    private readonly float[] _wp = new float[Arms * Dim * MetaDim];
    // w_u[a]: [Z_hat(16); dyn(8)] → цінність за мілісекунду.
    private readonly float[] _wu = new float[Arms * MetaDim];
    private readonly float[] _bu = new float[Arms];

    private readonly int[] _calls = new int[Arms];
    private readonly long[] _wins = new long[Arms];
    private readonly long[] _delayedWins = new long[Arms];
    private readonly double[] _emaMs = new double[Arms];
    private readonly int[] _lastCallIteration = new int[Arms];
    private readonly double[] _valueSum = new double[Arms];

    private long _updates;
    private int _iteration;
    private double _modelMs;
    private readonly Func<int, bool>? _armAllowed;

    /// <summary>
    /// <paramref name="armAllowed"/> — необов'язковий фільтр (наприклад, «ручка ruin зараз у
    /// cooldown»): ручка з <c>false</c> не обирається, але й не втрачає статистику.
    /// </summary>
    public OnlineJevJepaMetaController(Func<int, bool>? armAllowed = null)
    {
        _armAllowed = armAllowed;
        for (int a = 0; a < Arms; a++)
            _lastCallIteration[a] = int.MinValue / 2;
    }

    public long Updates => _updates;

    internal Span<float> Wp => _wp.AsSpan();
    internal Span<float> Wu => _wu.AsSpan();
    internal Span<float> Bu => _bu.AsSpan();

    public int Calls(int arm) => _calls[arm];
    public long Wins(int arm) => _wins[arm];
    public long DelayedWins(int arm) => _delayedWins[arm];
    public double EmaMs(int arm) => _emaMs[arm];

    public void Reset()
    {
        Array.Clear(_wp);
        Array.Clear(_wu);
        Array.Clear(_bu);
        Array.Clear(_calls);
        Array.Clear(_wins);
        Array.Clear(_delayedWins);
        Array.Clear(_emaMs);
        Array.Clear(_valueSum);
        for (int a = 0; a < Arms; a++)
            _lastCallIteration[a] = int.MinValue / 2;
        _updates = 0;
        _iteration = 0;
        _modelMs = 0;
    }

    /// <summary>Поточна ітерація пошуку — для зондів «ручка давно не викликалась».</summary>
    public void NoteIteration(int iteration) => _iteration = iteration;

    /// <summary><c>Z_hat = normalize(Z_s + W_p[a] · x_meta)</c>; повертає норму сирого вектора.</summary>
    internal double PredictNext(int arm, ReadOnlySpan<float> xMeta, ReadOnlySpan<float> zS, Span<float> zHat)
    {
        int off = arm * Dim * MetaDim;
        Span<float> u = stackalloc float[Dim];
        u.Clear();
        for (int i = 0; i < Dim; i++)
        {
            double acc = i < zS.Length ? zS[i] : 0.0;
            int row = off + i * MetaDim;
            for (int k = 0; k < MetaDim; k++)
                acc += (double)_wp[row + k] * (k < xMeta.Length ? xMeta[k] : 0f);
            u[i] = (float)acc;
        }
        double norm = Math.Sqrt(Dot(u, u));
        if (norm < 1e-12)
        {
            zHat.Clear();
            return 0.0;
        }
        float inv = (float)(1.0 / norm);
        for (int i = 0; i < Dim; i++)
            zHat[i] = u[i] * inv;
        return norm;
    }

    /// <summary>Цінність ручки за мілісекунду: <c>w_u[a] · [Z_hat; dyn] + b_u[a]</c>.</summary>
    internal double PredictValue(int arm, ReadOnlySpan<float> zHat, ReadOnlySpan<float> xMeta)
    {
        int off = arm * MetaDim;
        double acc = _bu[arm];
        for (int i = 0; i < Dim; i++)
            acc += (double)_wu[off + i] * (i < zHat.Length ? zHat[i] : 0f);
        for (int d = 0; d < DynDim; d++)
        {
            int k = Dim + d;
            acc += (double)_wu[off + k] * (k < xMeta.Length ? xMeta[k] : 0f);
        }
        return acc;
    }

    /// <summary>Повна функція втрат (для FD-тестів і діагностики).</summary>
    internal double Loss(
        int arm,
        ReadOnlySpan<float> xMeta,
        ReadOnlySpan<float> zS,
        ReadOnlySpan<float> zAfter,
        double rewardPerMs)
    {
        Span<float> zHat = stackalloc float[Dim];
        PredictNext(arm, xMeta, zS, zHat);
        double lJepa = 0.0;
        if (Norm(zAfter) > 1e-12)
            lJepa = 1.0 - Dot(zHat, zAfter);
        double diff = PredictValue(arm, zHat, xMeta) - rewardPerMs;
        return lJepa + 0.5 * diff * diff;
    }

    /// <summary>
    /// Аналітичні градієнти <c>W_p[arm]</c>, <c>w_u[arm]</c>, <c>b_u[arm]</c> для суми
    /// <c>L_jepa = 1 − dot(Z_hat, zAfter)</c> і <c>L_val = 0.5·(u_hat − r)²</c>.
    /// <paramref name="gradWp"/> має довжину Dim*MetaDim, <paramref name="gradWu"/> — MetaDim.
    /// </summary>
    internal void ComputeGradients(
        int arm,
        ReadOnlySpan<float> xMeta,
        ReadOnlySpan<float> zS,
        ReadOnlySpan<float> zAfter,
        double rewardPerMs,
        Span<float> gradWp,
        Span<float> gradWu,
        out float gradBu)
    {
        Span<float> zHat = stackalloc float[Dim];
        double norm = PredictNext(arm, xMeta, zS, zHat);
        Span<float> dWx = stackalloc float[Dim];
        dWx.Clear();
        double uHat = PredictValue(arm, zHat, xMeta);
        double diff = uHat - rewardPerMs;

        // dL_val/dZ_hat = diff * w_u[0..16)
        int offU = arm * MetaDim;
        if (norm > 1e-12)
        {
            Span<float> dZ = stackalloc float[Dim];
            for (int i = 0; i < Dim; i++)
                dZ[i] = (float)(diff * _wu[offU + i]);
            if (Norm(zAfter) > 1e-12)
                for (int i = 0; i < Dim; i++)
                    dZ[i] -= zAfter[i];
            // dz_hat/du = (I − z_hat z_hatᵀ)/||u||
            double zhDotDz = 0.0;
            for (int i = 0; i < Dim; i++)
                zhDotDz += (double)zHat[i] * dZ[i];
            for (int i = 0; i < Dim; i++)
                dWx[i] = (float)((dZ[i] - zHat[i] * zhDotDz) / norm);
        }

        for (int i = 0; i < Dim; i++)
        {
            int row = i * MetaDim;
            float g = dWx[i];
            for (int k = 0; k < MetaDim; k++)
                gradWp[row + k] = g * (k < xMeta.Length ? xMeta[k] : 0f);
        }
        for (int i = 0; i < Dim; i++)
            gradWu[i] = (float)(diff * zHat[i]);
        for (int d = 0; d < DynDim; d++)
        {
            int k = Dim + d;
            gradWu[k] = (float)(diff * (k < xMeta.Length ? xMeta[k] : 0f));
        }
        gradBu = (float)diff;
    }

    /// <summary>
    /// Крок навчання після завершення ручки: цінність за мілісекунду <paramref name="rewardPerMs"/>,
    /// наступний стан <paramref name="zAfter"/>. Оновлює <c>N_arm</c> і ковзну витрату часу.
    /// </summary>
    public void Update(
        int arm,
        ReadOnlySpan<float> xMetaBefore,
        ReadOnlySpan<float> zAfter,
        double rewardPerMs,
        double elapsedMs = 0.0,
        bool improved = false)
    {
        if (arm < 0 || arm >= Arms)
            return;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        Span<float> gWp = stackalloc float[Dim * MetaDim];
        Span<float> gWu = stackalloc float[MetaDim];
        // Z_s — перші 16 компонент x_meta (контракт BuildContext). Без нього предиктор бачив би
        // Z_s = 0, норма сирого вектора дорівнювала б нулю і градієнт у W_p не тече взагалі.
        ReadOnlySpan<float> zS = xMetaBefore.Length >= Dim ? xMetaBefore[..Dim] : default;
        ComputeGradients(arm, xMetaBefore, zS, zAfter, rewardPerMs, gWp, gWu, out float gBu);

        int off = arm * Dim * MetaDim;
        for (int i = 0; i < Dim * MetaDim; i++)
        {
            float g = Math.Clamp(gWp[i], -GradClip, GradClip);
            int idx = off + i;
            _wp[idx] -= (float)(LrJepa * (g + WeightDecay * _wp[idx]));
        }
        int offU = arm * MetaDim;
        for (int k = 0; k < MetaDim; k++)
        {
            float g = Math.Clamp(gWu[k], -GradClip, GradClip);
            int idx = offU + k;
            _wu[idx] -= (float)(LrVal * (g + WeightDecay * _wu[idx]));
        }
        _bu[arm] -= (float)(LrVal * (Math.Clamp(gBu, -GradClip, GradClip) + WeightDecay * _bu[arm]));

        _calls[arm]++;
        if (improved)
            _wins[arm]++;
        _valueSum[arm] += rewardPerMs;
        if (elapsedMs > 0)
        {
            _emaMs[arm] = _emaMs[arm] <= 0 ? elapsedMs : _emaMs[arm] * 0.9 + elapsedMs * 0.1;
        }
        _lastCallIteration[arm] = _iteration;
        _updates++;
        _modelMs += (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0
                    / System.Diagnostics.Stopwatch.Frequency;
    }

    /// <summary>
    /// Відкладений кредит: ручка відкрила басейн, і best покращився вже після її завершення
    /// (перетин із класами, які вона зачепила). Донараховує бонус як «цінність за мс» і вчить
    /// ту саму голову на тому ж контексті.
    /// </summary>
    public void AddDelayedCredit(
        int arm,
        ReadOnlySpan<float> xMetaAtOpen,
        ReadOnlySpan<float> zAfterBest,
        double bonusRewardPerMs)
    {
        if (arm < 0 || arm >= Arms || bonusRewardPerMs <= 0)
            return;
        _delayedWins[arm]++;
        Update(arm, xMetaAtOpen, zAfterBest, bonusRewardPerMs);
    }

    /// <summary>
    /// Вибір ручки: прогрів по колу (3 виклики на ручку), примусовий зонд ручки, що не
    /// викликалась довше <see cref="IdleProbeIters"/>, далі argmax
    /// <c>u_hat + cUcb·sqrt(ln N / (1 + n_a))</c> зі зсувом новизни при стагнації.
    /// </summary>
    public int SelectArm(ReadOnlySpan<float> xMeta, double stagnationNorm, Random rng)
    {
        // 1) прогрів: перші WarmupPerArm викликів кожної дозволеної ручки по колу.
        for (int a = 0; a < Arms; a++)
        {
            if (_calls[a] >= WarmupPerArm)
                continue;
            if (_armAllowed != null && !_armAllowed(a))
                continue;
            return a;
        }

        // 2) зонд: ручка, якої давно не було (> 64 ітерацій). Мертвого залипання не буває навіть
        //    тоді, коли голова впевнено вибрала одну ручку.
        int stalest = -1;
        int stalestAge = IdleProbeIters;
        for (int a = 0; a < Arms; a++)
        {
            if (_armAllowed != null && !_armAllowed(a))
                continue;
            int age = _iteration - _lastCallIteration[a];
            if (age > stalestAge)
            {
                stalestAge = age;
                stalest = a;
            }
        }
        if (stalest >= 0)
            return stalest;

        // 3) argmax з UCB і зсувом у бік новизни при стагнації.
        Span<float> zS = stackalloc float[Dim];
        Span<float> zHat = stackalloc float[Dim];
        for (int i = 0; i < Dim; i++)
            zS[i] = i < xMeta.Length ? xMeta[i] : 0f;

        long total = 0;
        for (int a = 0; a < Arms; a++)
            total += _calls[a];
        double logTotal = Math.Log(total + 1.0);

        int best = -1;
        double bestScore = double.NegativeInfinity;
        for (int a = 0; a < Arms; a++)
        {
            if (_armAllowed != null && !_armAllowed(a))
                continue;
            PredictNext(a, xMeta, zS, zHat);
            double u = PredictValue(a, zHat, xMeta);
            double explore = CUcb * Math.Sqrt(logTotal / (1.0 + _calls[a]));
            double shift = 0.0;
            if (stagnationNorm > 0.3)
                shift = BetaShift * (1.0 - Dot(zHat, zS));
            double score = u + explore + shift;
            if (score > bestScore)
            {
                bestScore = score;
                best = a;
            }
        }
        if (best < 0)
        {
            // Усі ручки заборонені фільтром — повертаємо найменш використану.
            best = 0;
            for (int a = 1; a < Arms; a++)
                if (_calls[a] < _calls[best]) best = a;
        }
        return best;
    }

    private static double Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        int n = Math.Min(a.Length, b.Length);
        double s = 0.0;
        for (int i = 0; i < n; i++)
            s += (double)a[i] * b[i];
        return s;
    }

    private static double Norm(ReadOnlySpan<float> a)
    {
        double s = 0.0;
        for (int i = 0; i < a.Length; i++)
            s += (double)a[i] * a[i];
        return Math.Sqrt(s);
    }

    public string Telemetry()
    {
        var calls = new System.Text.StringBuilder();
        var ms = new System.Text.StringBuilder();
        var wins = new System.Text.StringBuilder();
        var delayed = new System.Text.StringBuilder();
        for (int a = 0; a < Arms; a++)
        {
            if (a > 0) { calls.Append(','); ms.Append(','); wins.Append(','); delayed.Append(','); }
            calls.Append(_calls[a]);
            ms.Append((long)_emaMs[a]);
            wins.Append(_wins[a]);
            delayed.Append(_delayedWins[a]);
        }
        return $"calls=[{calls}] ms=[{ms}] wins=[{wins}] delayed=[{delayed}]" +
               $" updates={_updates} modelMs={_modelMs:F1}";
    }
}

/// <summary>
/// Контрольний арм 2B: класичний контекстно-вільний UCB1 по reward/мс. Ті самі п'ять ручок,
/// але БЕЗ Z_s, БЕЗ JEPA-предиктора, БЕЗ відкладеного кредиту — саме щоб чесно відокремити
/// внесок латентного контексту від внеску простого бандита.
/// </summary>
internal sealed class Ucb1OperatorBandit
{
    public const int Arms = OnlineJevJepaMetaController.Arms;

    private readonly int[] _calls = new int[Arms];
    private readonly double[] _rewardPerMs = new double[Arms];
    private readonly int[] _lastCallIteration = new int[Arms];
    private int _iteration;
    private double _scale = 1.0;

    public Ucb1OperatorBandit()
    {
        for (int a = 0; a < Arms; a++)
            _lastCallIteration[a] = int.MinValue / 2;
    }

    public void Reset()
    {
        Array.Clear(_calls);
        Array.Clear(_rewardPerMs);
        for (int a = 0; a < Arms; a++)
            _lastCallIteration[a] = int.MinValue / 2;
        _iteration = 0;
        _scale = 1.0;
    }

    public void NoteIteration(int iteration) => _iteration = iteration;

    public void Record(int arm, double rewardPerMs)
    {
        if (arm < 0 || arm >= Arms)
            return;
        _calls[arm]++;
        _rewardPerMs[arm] += rewardPerMs;
        _lastCallIteration[arm] = _iteration;
        double mean = _rewardPerMs[arm] / _calls[arm];
        _scale = Math.Max(_scale, Math.Abs(mean));
    }

    public int SelectArm()
    {
        for (int a = 0; a < Arms; a++)
            if (_calls[a] == 0)
                return a;

        long total = 0;
        for (int a = 0; a < Arms; a++)
            total += _calls[a];
        double logTotal = Math.Log(total + 1.0);

        int best = 0;
        double bestScore = double.NegativeInfinity;
        for (int a = 0; a < Arms; a++)
        {
            double mean = _rewardPerMs[a] / _calls[a] / Math.Max(1e-9, _scale);
            double score = mean + 0.25 * Math.Sqrt(logTotal / _calls[a]);
            if (score > bestScore)
            {
                bestScore = score;
                best = a;
            }
        }
        return best;
    }

    public string Telemetry()
    {
        var sb = new System.Text.StringBuilder();
        for (int a = 0; a < Arms; a++)
        {
            if (a > 0) sb.Append(',');
            sb.Append(_calls[a]);
        }
        return $"ucbCalls=[{sb}]";
    }
}
