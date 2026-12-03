using System.Globalization;
using System.Text;

namespace AcaTime.Algorithm.Genetic.Diagnostics;

internal readonly record struct MetaAction(
    int Operation,
    int SubFamily,
    int MinK,
    int MaxK,
    string Name);

/// <summary>
/// Zero-shot online contextual operator-portfolio controller for the C# GA core.
/// Uses Discounted Contextual LinUCB with exact 8x8 Cholesky solves and stabilized
/// forgetting over live topology/search context features, optimizing gain per ms^alpha.
/// </summary>
internal sealed class ContextualMetaController
{
    public const int Dim = 8;

    private readonly MetaAction[] _actions;
    private readonly double _gamma;
    private readonly double _beta;
    private readonly double _costAlpha;
    private readonly double _reg;

    private readonly double[][,] _aMats;
    private readonly double[][] _bVecs;
    private readonly double[][] _thetas;
    private readonly int[] _attempts;
    private readonly int[] _wins;
    private readonly long[] _totalMs;
    private readonly double[] _totalReward;
    private readonly int[] _lastChosenIter;
    private readonly int[] _dryStreak;

    private int _delayedCredits;
    private double _emaGainScale = 100.0;
    private bool _hasSeenPositiveGain;
    private double _emaAcceptRate = 0.10;
    private double _emaClusterWinRate = 0.10;

    public ContextualMetaController(
        IReadOnlyList<MetaAction> actions,
        double gamma = 0.96,
        double beta = 0.35,
        double costAlpha = 0.50,
        double reg = 2.0)
    {
        if (actions == null || actions.Count == 0)
            throw new ArgumentException("MetaController requires at least one action.", nameof(actions));

        _actions = actions.ToArray();
        _gamma = Math.Clamp(gamma, 0.80, 1.0);
        _beta = Math.Clamp(beta, 0.0, 3.0);
        _costAlpha = Math.Clamp(costAlpha, 0.0, 1.0);
        _reg = Math.Max(0.1, reg);

        var n = _actions.Length;
        _aMats = new double[n][,];
        _bVecs = new double[n][];
        _thetas = new double[n][];
        _attempts = new int[n];
        _wins = new int[n];
        _totalMs = new long[n];
        _totalReward = new double[n];
        _lastChosenIter = new int[n];
        _dryStreak = new int[n];

        for (var a = 0; a < n; a++)
        {
            var mat = new double[Dim, Dim];
            for (var i = 0; i < Dim; i++)
                mat[i, i] = _reg;
            _aMats[a] = mat;
            _bVecs[a] = new double[Dim];
            _thetas[a] = new double[Dim];
            _lastChosenIter[a] = -1;
        }
    }

    public int ArmCount => _actions.Length;
    public IReadOnlyList<MetaAction> Actions => _actions;
    public double EmaAcceptRate => _emaAcceptRate;
    public double EmaClusterWinRate => _emaClusterWinRate;
    public double EmaGainScale => _emaGainScale;

    public double[] BuildContext(
        double elapsedFrac,
        int stagnation,
        int bestStagnation,
        double d0Frac,
        double d2Frac)
    {
        return new[]
        {
            1.0,
            Math.Clamp(elapsedFrac, 0.0, 1.0),
            Math.Min(1.5, Math.Log(1.0 + Math.Max(0, stagnation)) / 4.0),
            Math.Min(1.5, Math.Log(1.0 + Math.Max(0, bestStagnation)) / 4.0),
            Math.Clamp(_emaAcceptRate, 0.0, 1.0),
            Math.Clamp(_emaClusterWinRate, 0.0, 1.0),
            Math.Clamp(d0Frac, 0.0, 1.0),
            Math.Clamp(d2Frac, 0.0, 1.0),
        };
    }

    public int SelectAction(double[] x, int iteration, int stagnation, Random rng)
    {
        if (x == null || x.Length != Dim)
            throw new ArgumentException($"Expected context dim {Dim}.", nameof(x));

        // 1. Warm-start every arm at least once.
        for (var a = 0; a < _actions.Length; a++)
        {
            if (_attempts[a] == 0)
            {
                _lastChosenIter[a] = iteration;
                return a;
            }
        }

        // 2. Adaptive starvation guard (>40..240 iterations) so unproductive arms back off
        //    on tight plateaus while still re-awakening after genuine regime shifts.
        var stalestIdx = -1;
        var oldestIter = int.MaxValue;
        for (var a = 0; a < _actions.Length; a++)
        {
            var guard = (_attempts[a] >= 40 && _wins[a] * 100 < _attempts[a])
                ? Math.Min(240, 40 + 2 * _dryStreak[a])
                : 40;
            if (iteration - _lastChosenIter[a] > guard && _lastChosenIter[a] < oldestIter)
            {
                oldestIter = _lastChosenIter[a];
                stalestIdx = a;
            }
        }
        if (stalestIdx >= 0)
        {
            _lastChosenIter[stalestIdx] = iteration;
            return stalestIdx;
        }

        // 3. Discounted Contextual LinUCB with stagnation-boosted exploration.
        var effBeta = _beta * (1.0 + 0.5 * Math.Min(1.0, Math.Max(0, stagnation) / 25.0));
        var bestArm = 0;
        var bestUcb = double.NegativeInfinity;

        for (var a = 0; a < _actions.Length; a++)
        {
            var mean = Dot(_thetas[a], x);
            var u = SolveCholesky(_aMats[a], x);
            var quad = Math.Max(0.0, Dot(x, u));
            var score = mean + effBeta * Math.Sqrt(quad) + rng.NextDouble() * 1e-6;
            if (score > bestUcb)
            {
                bestUcb = score;
                bestArm = a;
            }
        }

        _lastChosenIter[bestArm] = iteration;
        return bestArm;
    }

    public void Update(int armIdx, double[] x, int deltaScore, long opMs, bool neutralChanged)
    {
        if ((uint)armIdx >= (uint)_actions.Length)
            throw new ArgumentOutOfRangeException(nameof(armIdx));
        if (x == null || x.Length != Dim)
            throw new ArgumentException($"Expected context dim {Dim}.", nameof(x));

        if (deltaScore > 0)
        {
            _emaGainScale = _hasSeenPositiveGain
                ? (0.9 * _emaGainScale + 0.1 * deltaScore)
                : Math.Max(1.0, deltaScore);
            _hasSeenPositiveGain = true;
        }

        var raw = deltaScore > 0
            ? (Math.Asinh(deltaScore / Math.Max(1.0, _emaGainScale)) + 0.25)
            : (neutralChanged ? 0.02 : 0.0);
        var costDenom = Math.Pow(Math.Max(1.0, opMs), _costAlpha);
        var y = raw / costDenom;

        ApplyRankOneUpdate(armIdx, x, y, applyForgetting: true);
        _attempts[armIdx]++;
        if (deltaScore > 0)
        {
            _wins[armIdx]++;
            _dryStreak[armIdx] = 0;
            _totalReward[armIdx] += deltaScore;
        }
        else
        {
            _dryStreak[armIdx]++;
        }
        _totalMs[armIdx] += Math.Max(0L, opMs);

        _emaAcceptRate = 0.92 * _emaAcceptRate + 0.08 * (deltaScore > 0 ? 1.0 : 0.0);
        if (_actions[armIdx].Operation == 13)
            _emaClusterWinRate = 0.88 * _emaClusterWinRate + 0.12 * (deltaScore > 0 ? 1.0 : 0.0);
    }

    /// <summary>
    /// Attributes a delayed excursion breakthrough back to the arm that accepted the barrier step.
    /// </summary>
    public void ApplyDelayedCredit(int armIdx, double[] x, int bonusDeltaScore, long opMs)
    {
        if ((uint)armIdx >= (uint)_actions.Length || x == null || x.Length != Dim || bonusDeltaScore <= 0)
            return;

        var raw = 0.5 * (Math.Asinh(bonusDeltaScore / Math.Max(1.0, _emaGainScale)) + 0.25);
        var costDenom = Math.Pow(Math.Max(1.0, opMs), _costAlpha);
        var y = raw / costDenom;

        ApplyRankOneUpdate(armIdx, x, y, applyForgetting: false);
        _wins[armIdx]++;
        _totalReward[armIdx] += bonusDeltaScore * 0.5;
        _dryStreak[armIdx] = 0;
        _delayedCredits++;
    }

    private void ApplyRankOneUpdate(int armIdx, double[] x, double y, bool applyForgetting)
    {
        var mat = _aMats[armIdx];
        var bVec = _bVecs[armIdx];
        var gamma = applyForgetting ? _gamma : 1.0;
        var diagPrior = applyForgetting ? (1.0 - _gamma) * _reg : 0.0;

        for (var i = 0; i < Dim; i++)
        {
            bVec[i] = gamma * bVec[i] + y * x[i];
            for (var j = 0; j < Dim; j++)
            {
                mat[i, j] = gamma * mat[i, j] + (i == j ? diagPrior : 0.0) + x[i] * x[j];
            }
        }

        _thetas[armIdx] = SolveCholesky(mat, bVec);
    }

    public (int Attempts, int Wins, long TotalMs, double TotalReward) GetArmStats(int armIdx) =>
        (_attempts[armIdx], _wins[armIdx], _totalMs[armIdx], _totalReward[armIdx]);

    public double[] GetThetaCopy(int armIdx) => (double[])_thetas[armIdx].Clone();

    public string TelemetrySummary()
    {
        var sb = new StringBuilder();
        for (var a = 0; a < _actions.Length; a++)
        {
            if (a > 0)
                sb.Append(' ');
            sb.AppendFormat(
                CultureInfo.InvariantCulture,
                "{0}:{1}/{2}/{3}ms/{4:0}",
                _actions[a].Name,
                _attempts[a],
                _wins[a],
                _totalMs[a],
                _totalReward[a]);
        }
        if (_delayedCredits > 0)
            sb.AppendFormat(CultureInfo.InvariantCulture, " delayed={0}", _delayedCredits);
        return sb.ToString();
    }

    private static double Dot(double[] a, double[] b)
    {
        var sum = 0.0;
        for (var i = 0; i < Dim; i++)
            sum += a[i] * b[i];
        return sum;
    }

    internal static double[] SolveCholesky(double[,] a, double[] rhs)
    {
        var l = new double[Dim, Dim];
        for (var i = 0; i < Dim; i++)
        {
            for (var j = 0; j <= i; j++)
            {
                var sum = a[i, j];
                for (var k = 0; k < j; k++)
                    sum -= l[i, k] * l[j, k];

                if (i == j)
                    l[i, j] = Math.Sqrt(Math.Max(1e-12, sum));
                else
                    l[i, j] = sum / l[j, j];
            }
        }

        var y = new double[Dim];
        for (var i = 0; i < Dim; i++)
        {
            var sum = rhs[i];
            for (var k = 0; k < i; k++)
                sum -= l[i, k] * y[k];
            y[i] = sum / l[i, i];
        }

        var x = new double[Dim];
        for (var i = Dim - 1; i >= 0; i--)
        {
            var sum = y[i];
            for (var k = i + 1; k < Dim; k++)
                sum -= l[k, i] * x[k];
            x[i] = sum / l[i, i];
        }
        return x;
    }
}
