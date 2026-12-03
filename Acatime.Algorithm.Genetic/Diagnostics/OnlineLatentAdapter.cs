using System.Globalization;

namespace AcaTime.Algorithm.Genetic.Diagnostics;

/// <summary>
/// Module D online test-time latent adapter: maintains a discounted
/// Sherman–Morrison RLS residual model and LinUCB uncertainty estimate over a
/// compact 16-dimensional orthogonalized basis of frozen JEPA world-model
/// heads and latent state/transition vectors. Zero backpropagation; ~1 KB RAM.
/// </summary>
internal sealed class OnlineLatentAdapter
{
    internal const int FeatureDim = 16;
    private const int DzProjDim = 4;
    private const int ZsProjDim = 3;

    private static readonly float[] ProjDZ = CreateOrthonormalProjection(DzProjDim, MoveJevJepaModel.DModel, seed: 1337);
    private static readonly float[] ProjZS = CreateOrthonormalProjection(ZsProjDim, MoveJevJepaModel.DModel, seed: 7331);

    internal static ReadOnlySpan<float> ProjDZFlat => ProjDZ;
    internal static ReadOnlySpan<float> ProjZSFlat => ProjZS;

    private readonly double _gamma;
    private readonly double _reg;
    private readonly double _p0Diag;
    private readonly double[] _w = new double[FeatureDim];
    private readonly double[] _p = new double[FeatureDim * FeatureDim];
    private readonly object _lock = new();
    private const int DeltaScaleCalibrationCap = 128;
    private readonly double[] _absDeltaSamples = new double[DeltaScaleCalibrationCap];
    private int _deltaCount;
    private double _cachedScaleV;
    private bool _scaleFrozen;

    private long _updates;
    private double _sqErrSum;
    private long _scoreCalls;
    private double _residAbsSum;
    private double _stdSum;

    internal OnlineLatentAdapter(double forgetting = 0.995, double ridgeReg = 10.0)
    {
        _gamma = Math.Clamp(forgetting, 0.90, 1.0);
        _reg = Math.Clamp(ridgeReg, 0.1, 1000.0);
        _p0Diag = 1.0 / _reg;
        Reset();
    }

    internal long UpdateCount
    {
        get
        {
            lock (_lock)
                return _updates;
        }
    }

    internal double CurrentDeltaScale
    {
        get
        {
            lock (_lock)
                return _deltaCount >= 4 ? _cachedScaleV : 0.0;
        }
    }

    internal void Reset()
    {
        lock (_lock)
        {
            Array.Clear(_w);
            Array.Clear(_p);
            for (var i = 0; i < FeatureDim; i++)
                _p[i * FeatureDim + i] = _p0Diag;
            Array.Clear(_absDeltaSamples);
            _deltaCount = 0;
            _cachedScaleV = 0.0;
            _scaleFrozen = false;
            _updates = 0;
            _sqErrSum = 0;
            _scoreCalls = 0;
            _residAbsSum = 0;
            _stdSum = 0;
        }
    }

    internal void CopyWeights(Span<double> dst)
    {
        if (dst.Length < FeatureDim)
            throw new ArgumentException($"Expected destination length >= {FeatureDim}", nameof(dst));
        lock (_lock)
            _w.AsSpan().CopyTo(dst);
    }

    internal void CopyCovariance(Span<double> dst)
    {
        if (dst.Length < FeatureDim * FeatureDim)
            throw new ArgumentException($"Expected destination length >= {FeatureDim * FeatureDim}", nameof(dst));
        lock (_lock)
            _p.AsSpan().CopyTo(dst);
    }

    internal static void BuildFeatures(
        ReadOnlySpan<float> heads,
        float sG,
        float costProxy,
        ReadOnlySpan<float> zS,
        ReadOnlySpan<float> dzHat,
        Span<float> psi)
    {
        if (psi.Length < FeatureDim)
            throw new ArgumentException($"Expected psi length >= {FeatureDim}", nameof(psi));
        if (heads.Length < MoveJevJepaModel.NumHeadsOut)
            throw new ArgumentException($"Expected heads length >= {MoveJevJepaModel.NumHeadsOut}", nameof(heads));
        if (zS.Length < MoveJevJepaModel.DModel)
            throw new ArgumentException($"Expected zS length >= {MoveJevJepaModel.DModel}", nameof(zS));
        if (dzHat.Length < MoveJevJepaModel.DModel)
            throw new ArgumentException($"Expected dzHat length >= {MoveJevJepaModel.DModel}", nameof(dzHat));

        psi[0] = 1f;
        psi[1] = Math.Clamp(heads[0], -10f, 10f) * 0.25f;
        psi[2] = Math.Clamp(heads[1], -10f, 10f) * 0.25f;
        psi[3] = Math.Clamp(heads[2], -10f, 10f) * 0.5f;
        psi[4] = Math.Clamp(heads[3], -10f, 10f) * 0.5f;
        psi[5] = 1f / (1f + MathF.Exp(-Math.Clamp(heads[4], -20f, 20f)));
        psi[6] = 1f / (1f + MathF.Exp(-Math.Clamp(heads[5], -20f, 20f)));
        psi[7] = MathF.Log(1f + MathF.Max(0f, sG));
        psi[8] = Math.Clamp(costProxy, 0f, 5f) * 0.5f;

        const int cols = MoveJevJepaModel.DModel;
        for (var r = 0; r < DzProjDim; r++)
        {
            var row = ProjDZ.AsSpan(r * cols, cols);
            var dot = 0f;
            for (var c = 0; c < cols; c++)
                dot += row[c] * dzHat[c];
            psi[9 + r] = Math.Clamp(dot, -5f, 5f);
        }

        for (var r = 0; r < ZsProjDim; r++)
        {
            var row = ProjZS.AsSpan(r * cols, cols);
            var dot = 0f;
            for (var c = 0; c < cols; c++)
                dot += row[c] * zS[c];
            psi[13 + r] = Math.Clamp(dot, -5f, 5f);
        }
    }

    internal double ComputeAdaptiveResidualTarget(bool feasible, int exactDelta, float predD1Norm, bool strictPosMode = false)
    {
        if (!feasible)
            return Math.Clamp(-2.0 - predD1Norm, -5.0, 0.0);

        double scaleV;
        double refScale;
        lock (_lock)
        {
            if (exactDelta != 0 && !_scaleFrozen)
            {
                _absDeltaSamples[_deltaCount++] = Math.Abs((double)exactDelta);
                Span<double> tmp = stackalloc double[DeltaScaleCalibrationCap];
                _absDeltaSamples.AsSpan(0, _deltaCount).CopyTo(tmp);
                var active = tmp[.._deltaCount];
                active.Sort();
                var ref33 = active[_deltaCount / 3];
                var cliffCap = 500.0 * Math.Max(10.0, ref33);
                var trimCount = Math.Max(1, (int)(_deltaCount * 0.80));
                var sumSq = 0.0;
                var kept = 0;
                for (var i = 0; i < trimCount; i++)
                {
                    if (active[i] > cliffCap)
                        continue;
                    sumSq += active[i] * active[i];
                    kept++;
                }
                _cachedScaleV = kept > 0
                    ? Math.Max(1.0, Math.Sqrt(sumSq / kept))
                    : Math.Max(1.0, active[_deltaCount / 2]);
                if (_deltaCount >= DeltaScaleCalibrationCap)
                    _scaleFrozen = true;
            }

            refScale = _deltaCount >= 4 ? _cachedScaleV : Math.Max(10.0, Math.Abs((double)exactDelta));
            scaleV = refScale;
        }

        if (strictPosMode)
        {
            var stepCliffCap = Math.Max(50_000.0, 500.0 * refScale);
            if (exactDelta < 0 && (double)(-exactDelta) > stepCliffCap)
                return Math.Clamp(-2.0 - predD1Norm, -5.0, 0.0);

            double yStrict;
            if (exactDelta > 0)
                yStrict = 0.5 + Math.Asinh(exactDelta / scaleV);
            else if (exactDelta == 0)
                yStrict = -0.35;
            else
                yStrict = -0.35 + 0.5 * Math.Asinh(exactDelta / scaleV);

            return Math.Clamp(yStrict - predD1Norm, -5.0, 5.0);
        }

        var yExact = Math.Asinh(exactDelta / scaleV);
        return Math.Clamp(yExact - predD1Norm, -5.0, 5.0);
    }

    internal static double ComputeResidualTarget(
        bool feasible,
        int exactDelta,
        int baseEstimate,
        int currentEstimate,
        float predD1Norm)
    {
        var refScore = baseEstimate != 0
            ? Math.Abs(baseEstimate)
            : (currentEstimate != 0 ? Math.Abs(currentEstimate) : 20000);
        var scaleV = Math.Max(1.0, 0.05 * refScore);
        if (feasible)
        {
            var yExact = Math.Asinh(exactDelta / scaleV);
            return Math.Clamp(yExact - predD1Norm, -5.0, 5.0);
        }
        return Math.Clamp(-2.0 - predD1Norm, -5.0, 0.0);
    }

    internal (float Residual, float Std) ScoreResidualAndStd(ReadOnlySpan<float> psi)
    {
        if (psi.Length < FeatureDim)
            throw new ArgumentException($"Expected psi length >= {FeatureDim}", nameof(psi));

        lock (_lock)
        {
            var pred = 0.0;
            var varQ = 0.0;
            for (var i = 0; i < FeatureDim; i++)
            {
                var pI = psi[i];
                pred += _w[i] * pI;
                var rowSum = 0.0;
                var rowOff = i * FeatureDim;
                for (var j = 0; j < FeatureDim; j++)
                    rowSum += _p[rowOff + j] * psi[j];
                varQ += pI * rowSum;
            }

            var resid = (float)Math.Clamp(pred, -3.0, 3.0);
            var std = (float)Math.Sqrt(Math.Max(0.0, varQ));
            _scoreCalls++;
            _residAbsSum += Math.Abs(resid);
            _stdSum += std;
            return (resid, std);
        }
    }

    internal void Update(ReadOnlySpan<float> psi, double targetResidual)
    {
        if (psi.Length < FeatureDim)
            throw new ArgumentException($"Expected psi length >= {FeatureDim}", nameof(psi));
        var y = Math.Clamp(targetResidual, -5.0, 5.0);
        if (!double.IsFinite(y))
            return;

        for (var i = 0; i < FeatureDim; i++)
        {
            if (!float.IsFinite(psi[i]))
                return;
        }

        Span<double> pPsi = stackalloc double[FeatureDim];
        Span<double> gain = stackalloc double[FeatureDim];

        lock (_lock)
        {
            var denom = _gamma;
            var pred = 0.0;
            for (var i = 0; i < FeatureDim; i++)
            {
                var rowSum = 0.0;
                var rowOff = i * FeatureDim;
                for (var j = 0; j < FeatureDim; j++)
                    rowSum += _p[rowOff + j] * psi[j];
                pPsi[i] = rowSum;
                denom += psi[i] * rowSum;
                pred += _w[i] * psi[i];
            }

            if (denom <= 1e-12 || !double.IsFinite(denom))
                return;

            var invDenom = 1.0 / denom;
            var err = y - pred;
            for (var i = 0; i < FeatureDim; i++)
            {
                var k = pPsi[i] * invDenom;
                gain[i] = k;
                _w[i] += k * err;
            }

            var invGamma = 1.0 / _gamma;
            for (var i = 0; i < FeatureDim; i++)
            {
                var rowOff = i * FeatureDim;
                var kI = gain[i];
                for (var j = 0; j <= i; j++)
                {
                    var updated = invGamma * (_p[rowOff + j] - kI * pPsi[j]);
                    if (i == j)
                    {
                        _p[rowOff + j] = Math.Max(1e-9, updated);
                    }
                    else
                    {
                        var mirrorOff = j * FeatureDim + i;
                        var sym = 0.5 * (updated + invGamma * (_p[mirrorOff] - gain[j] * pPsi[i]));
                        _p[rowOff + j] = sym;
                        _p[mirrorOff] = sym;
                    }
                }
            }

            // Prevent exponential covariance inflation on unexcited axes when gamma < 1.0.
            if (_gamma < 1.0)
            {
                var maxDiag = 0.0;
                for (var i = 0; i < FeatureDim; i++)
                    maxDiag = Math.Max(maxDiag, _p[i * FeatureDim + i]);
                if (maxDiag > _p0Diag)
                {
                    var scale = _p0Diag / maxDiag;
                    for (var idx = 0; idx < _p.Length; idx++)
                        _p[idx] *= scale;
                }
            }

            _updates++;
            _sqErrSum += err * err;
        }
    }

    internal string TelemetrySummary()
    {
        lock (_lock)
        {
            var rmse = _updates > 0 ? Math.Sqrt(_sqErrSum / _updates) : 0.0;
            var wSq = 0.0;
            for (var i = 0; i < FeatureDim; i++)
                wSq += _w[i] * _w[i];
            var wNorm = Math.Sqrt(wSq);
            var meanAbsResid = _scoreCalls > 0 ? _residAbsSum / _scoreCalls : 0.0;
            var meanStd = _scoreCalls > 0 ? _stdSum / _scoreCalls : 0.0;
            return string.Create(
                CultureInfo.InvariantCulture,
                $"updates={_updates} rmse={rmse:F4} w_norm={wNorm:F4} mean_abs_resid={meanAbsResid:F4} mean_std={meanStd:F4} scale={_cachedScaleV:F1} frozen={(_scaleFrozen ? 1 : 0)}");
        }
    }

    private static float[] CreateOrthonormalProjection(int rows, int cols, int seed)
    {
        var rng = new Random(seed);
        var buf = new double[rows * cols];
        for (var r = 0; r < rows; r++)
        {
            var rOff = r * cols;
            for (var c = 0; c < cols; c++)
            {
                // Box-Muller normal sample for isotropic projections prior to Gram-Schmidt
                var u1 = Math.Max(1e-12, rng.NextDouble());
                var u2 = rng.NextDouble();
                buf[rOff + c] = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
            }

            for (var prev = 0; prev < r; prev++)
            {
                var pOff = prev * cols;
                var dot = 0.0;
                for (var c = 0; c < cols; c++)
                    dot += buf[rOff + c] * buf[pOff + c];
                for (var c = 0; c < cols; c++)
                    buf[rOff + c] -= dot * buf[pOff + c];
            }

            var normSq = 0.0;
            for (var c = 0; c < cols; c++)
                normSq += buf[rOff + c] * buf[rOff + c];
            var invNorm = 1.0 / Math.Sqrt(Math.Max(1e-24, normSq));
            for (var c = 0; c < cols; c++)
                buf[rOff + c] *= invNorm;
        }

        var result = new float[rows * cols];
        for (var i = 0; i < result.Length; i++)
            result[i] = (float)buf[i];
        return result;
    }
}
