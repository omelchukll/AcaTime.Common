using System.Globalization;

namespace AcaTime.Algorithm.Genetic.Diagnostics;

/// <summary>
/// UniTime CPSolver-inspired Conflict-Based Statistics (CBS): tracks blockers and
/// failed moves over (GroupSubjectId) and (GroupSubjectId, Date, Pair) with exponential
/// decay so ruin/eviction targets prioritize chronically entangled classes and avoid
/// repeatedly hitting hot blocker assignments.
/// </summary>
internal sealed class ConflictMemory
{
    private const int MaxClassEntries = 4096;
    private const int MaxSlotEntries = 8192;
    private const double MinKeepHeat = 1e-3;

    private readonly object _lock = new();
    private readonly Dictionary<long, double> _classHeat = new(256);
    private readonly Dictionary<(long GsId, DateTime Date, int Pair), double> _slotHeat = new(512);
    private readonly double _decay;

    private long _events;
    private int _lastDecayIter;

    internal ConflictMemory(double decay = 0.985)
    {
        _decay = Math.Clamp(decay, 0.80, 1.0);
    }

    internal long TotalEvents
    {
        get
        {
            lock (_lock)
                return _events;
        }
    }

    internal int TrackedClasses
    {
        get
        {
            lock (_lock)
                return _classHeat.Count;
        }
    }

    internal int TrackedAssignments
    {
        get
        {
            lock (_lock)
                return _slotHeat.Count;
        }
    }

    internal void RecordBlock(
        long blockerGsId,
        DateTime blockerDate,
        int blockerPair,
        long targetGsId = 0,
        double weight = 1.0)
    {
        if (weight <= 0.0 || !double.IsFinite(weight))
            return;

        lock (_lock)
        {
            if (blockerGsId > 0)
            {
                AddHeat(_classHeat, blockerGsId, weight);
                AddHeat(_slotHeat, (blockerGsId, blockerDate.Date, blockerPair), weight);
            }
            if (targetGsId > 0 && targetGsId != blockerGsId)
                AddHeat(_classHeat, targetGsId, 0.35 * weight);

            _events++;
            PruneIfOversized(_classHeat, MaxClassEntries);
            PruneIfOversized(_slotHeat, MaxSlotEntries);
        }
    }

    internal void RecordFailedAttempt(long gsId, double weight = 0.5)
    {
        if (gsId <= 0 || weight <= 0.0 || !double.IsFinite(weight))
            return;

        lock (_lock)
        {
            AddHeat(_classHeat, gsId, weight);
            _events++;
            PruneIfOversized(_classHeat, MaxClassEntries);
        }
    }

    internal void RecordImprovement(long gsId)
    {
        if (gsId <= 0)
            return;

        lock (_lock)
        {
            if (!_classHeat.TryGetValue(gsId, out var cur))
                return;
            var next = cur * 0.5;
            if (next < MinKeepHeat)
                _classHeat.Remove(gsId);
            else
                _classHeat[gsId] = next;
        }
    }

    internal void MaybeDecay(int iteration, int every = 50)
    {
        var step = Math.Max(1, every);
        lock (_lock)
        {
            if (iteration - _lastDecayIter < step)
                return;
            _lastDecayIter = iteration;
            ScaleAndPrune(_classHeat, _decay);
            ScaleAndPrune(_slotHeat, _decay);
        }
    }

    internal double GetClassHeat(long gsId)
    {
        if (gsId <= 0)
            return 0.0;
        lock (_lock)
            return _classHeat.TryGetValue(gsId, out var h) ? h : 0.0;
    }

    internal double GetAssignmentHeat(long gsId, DateTime date, int pair)
    {
        if (gsId <= 0)
            return 0.0;
        lock (_lock)
            return _slotHeat.TryGetValue((gsId, date.Date, pair), out var h) ? h : 0.0;
    }

    internal string TelemetrySummary()
    {
        lock (_lock)
        {
            var maxHeat = 0.0;
            foreach (var v in _classHeat.Values)
            {
                if (v > maxHeat)
                    maxHeat = v;
            }
            return string.Format(
                CultureInfo.InvariantCulture,
                "CBS: events={0} classes={1} slots={2} maxClassHeat={3:F2}",
                _events,
                _classHeat.Count,
                _slotHeat.Count,
                maxHeat);
        }
    }

    private static void AddHeat<TKey>(Dictionary<TKey, double> dict, TKey key, double delta)
        where TKey : notnull
    {
        dict.TryGetValue(key, out var cur);
        dict[key] = cur + delta;
    }

    private static void ScaleAndPrune<TKey>(Dictionary<TKey, double> dict, double factor)
        where TKey : notnull
    {
        if (dict.Count == 0)
            return;
        List<TKey>? toRemove = null;
        var keys = new List<TKey>(dict.Keys);
        foreach (var k in keys)
        {
            var next = dict[k] * factor;
            if (next < MinKeepHeat)
            {
                toRemove ??= new List<TKey>();
                toRemove.Add(k);
            }
            else
            {
                dict[k] = next;
            }
        }
        if (toRemove != null)
        {
            foreach (var k in toRemove)
                dict.Remove(k);
        }
    }

    private static void PruneIfOversized<TKey>(Dictionary<TKey, double> dict, int maxEntries)
        where TKey : notnull
    {
        if (dict.Count <= maxEntries)
            return;
        var ordered = dict.OrderBy(kv => kv.Value).Take(dict.Count / 2).Select(kv => kv.Key).ToList();
        foreach (var k in ordered)
            dict.Remove(k);
    }
}
