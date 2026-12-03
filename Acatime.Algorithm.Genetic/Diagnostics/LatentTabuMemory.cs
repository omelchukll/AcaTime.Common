using System.Globalization;

namespace AcaTime.Algorithm.Genetic.Diagnostics;

/// <summary>
/// Module C ring-buffer tabu memory in JEPA latent space (R^48): stores unit-
/// normalized pooled conflict-graph embeddings of stagnated states so ILS
/// perturbations actively avoid revisiting trapped local basins (~6 KB RAM).
/// </summary>
internal sealed class LatentTabuMemory
{
    internal const int DefaultCapacity = 32;
    internal const int Dim = MoveJevJepaModel.DModel;

    private readonly float[] _ring;
    private readonly int _capacity;
    private readonly object _lock = new();

    private int _head;
    private int _count;
    private long _pushes;
    private long _kicksTried;
    private long _kicksApplied;
    private double _escapeNormSum;
    private double _tabuCosSum;

    internal LatentTabuMemory(int capacity = DefaultCapacity)
    {
        _capacity = Math.Clamp(capacity, 1, 256);
        _ring = new float[_capacity * Dim];
    }

    internal int Count
    {
        get
        {
            lock (_lock)
                return _count;
        }
    }

    internal long Pushes
    {
        get
        {
            lock (_lock)
                return _pushes;
        }
    }

    internal long KicksApplied
    {
        get
        {
            lock (_lock)
                return _kicksApplied;
        }
    }

    internal void Reset()
    {
        lock (_lock)
        {
            Array.Clear(_ring);
            _head = 0;
            _count = 0;
            _pushes = 0;
            _kicksTried = 0;
            _kicksApplied = 0;
            _escapeNormSum = 0;
            _tabuCosSum = 0;
        }
    }

    internal bool Push(ReadOnlySpan<float> z)
    {
        if (z.Length < Dim)
            throw new ArgumentException($"Expected latent vector length >= {Dim}", nameof(z));

        double normSq = 0;
        for (var i = 0; i < Dim; i++)
        {
            var v = z[i];
            if (!float.IsFinite(v))
                return false;
            normSq += (double)v * v;
        }

        var norm = Math.Sqrt(normSq);
        if (norm < 1e-6)
            return false;
        var invNorm = (float)(1.0 / norm);

        lock (_lock)
        {
            var off = _head * Dim;
            for (var i = 0; i < Dim; i++)
                _ring[off + i] = z[i] * invNorm;
            _head = (_head + 1) % _capacity;
            if (_count < _capacity)
                _count++;
            _pushes++;
            return true;
        }
    }

    internal float MaxCosineSimilarity(ReadOnlySpan<float> z)
    {
        if (z.Length < Dim)
            throw new ArgumentException($"Expected latent vector length >= {Dim}", nameof(z));

        double normSq = 0;
        for (var i = 0; i < Dim; i++)
        {
            var v = z[i];
            if (!float.IsFinite(v))
                return 0f;
            normSq += (double)v * v;
        }

        var norm = Math.Sqrt(normSq);
        if (norm < 1e-6)
            return 0f;
        var invNorm = 1.0 / norm;

        lock (_lock)
        {
            if (_count == 0)
                return 0f;

            var maxCos = float.NegativeInfinity;
            for (var e = 0; e < _count; e++)
            {
                var off = e * Dim;
                double dot = 0;
                for (var i = 0; i < Dim; i++)
                    dot += _ring[off + i] * (z[i] * invNorm);
                var cos = (float)Math.Clamp(dot, -1.0, 1.0);
                if (cos > maxCos)
                    maxCos = cos;
            }
            return maxCos;
        }
    }

    internal void RecordKick(bool applied, float escapeNorm, float maxTabuCos)
    {
        lock (_lock)
        {
            _kicksTried++;
            if (applied)
                _kicksApplied++;
            _escapeNormSum += escapeNorm;
            _tabuCosSum += maxTabuCos;
        }
    }

    internal string TelemetrySummary()
    {
        lock (_lock)
        {
            var meanEsc = _kicksTried > 0 ? _escapeNormSum / _kicksTried : 0.0;
            var meanCos = _kicksTried > 0 ? _tabuCosSum / _kicksTried : 0.0;
            return string.Create(
                CultureInfo.InvariantCulture,
                $"entries={_count} pushes={_pushes} kicks={_kicksApplied}/{_kicksTried} mean_escape={meanEsc:F3} mean_tabu_cos={meanCos:F3}");
        }
    }
}
