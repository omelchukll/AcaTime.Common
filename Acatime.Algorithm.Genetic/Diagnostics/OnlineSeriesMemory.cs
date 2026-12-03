using System.Globalization;

namespace AcaTime.Algorithm.Genetic.Diagnostics;

/// <summary>
/// Black-box online memory over series keys that identifies active
/// objective-coupled series and cools down flat-zero or pinned dead ends.
/// Uses no problem-specific schema and resets zero state when disabled.
/// </summary>
internal sealed class OnlineSeriesMemory
{
    private struct Entry
    {
        public int FailStreak;
        public int CooldownUntilStep;
        public double ActivityScore;
        public int Probes;
    }

    private readonly object _lock = new();
    private readonly Dictionary<(long GsId, int SeriesId), Entry> _entries = new();
    private int _step;
    private long _winsRecorded;
    private long _wakeups;

    internal void AdvanceStep()
    {
        lock (_lock)
            _step++;
    }

    internal void RecordSeriesTrialOutcome(
        (long GsId, int SeriesId) key,
        bool hadWin,
        bool hadNonZeroNonCliff,
        bool hadAnyFeasible,
        double gainNorm)
    {
        lock (_lock)
        {
            _entries.TryGetValue(key, out var e);
            e.Probes++;

            if (hadWin)
            {
                e.FailStreak = 0;
                e.CooldownUntilStep = 0;
                e.ActivityScore = Math.Min(10.0, e.ActivityScore + 2.0 + Math.Clamp(gainNorm, 0.0, 3.0));
                _winsRecorded++;
            }
            else if (hadNonZeroNonCliff)
            {
                e.FailStreak++;
                e.ActivityScore = Math.Min(10.0, e.ActivityScore * 0.9 + 1.0);
                e.CooldownUntilStep = _step + Math.Min(24, 2 * e.FailStreak);
            }
            else
            {
                // Flat zero (all feasible deltas == 0) or all infeasible (pinned dead end)
                e.FailStreak += 2;
                e.ActivityScore *= 0.5;
                e.CooldownUntilStep = _step + Math.Min(200, 8 * e.FailStreak);
            }

            _entries[key] = e;
        }
    }

    internal void NotifyCommittedMove(IEnumerable<(long GsId, int SeriesId)> keys)
    {
        lock (_lock)
        {
            foreach (var key in keys)
            {
                _entries.TryGetValue(key, out var e);
                e.FailStreak = 0;
                e.CooldownUntilStep = 0;
                e.ActivityScore = Math.Min(10.0, e.ActivityScore + 0.5);
                _entries[key] = e;
                _wakeups++;
            }
        }
    }

    internal bool IsCooledDown((long GsId, int SeriesId) key)
    {
        lock (_lock)
            return _entries.TryGetValue(key, out var e) && e.CooldownUntilStep > _step;
    }

    internal double GetActivityScore((long GsId, int SeriesId) key)
    {
        lock (_lock)
            return _entries.TryGetValue(key, out var e) ? e.ActivityScore : 0.0;
    }

    internal int GetFailStreak((long GsId, int SeriesId) key)
    {
        lock (_lock)
            return _entries.TryGetValue(key, out var e) ? e.FailStreak : 0;
    }

    internal int GetProbes((long GsId, int SeriesId) key)
    {
        lock (_lock)
            return _entries.TryGetValue(key, out var e) ? e.Probes : 0;
    }

    internal string TelemetrySummary()
    {
        lock (_lock)
        {
            var activeCount = 0;
            var cooledCount = 0;
            foreach (var e in _entries.Values)
            {
                if (e.ActivityScore >= 0.5)
                    activeCount++;
                if (e.CooldownUntilStep > _step)
                    cooledCount++;
            }

            return string.Create(
                CultureInfo.InvariantCulture,
                $"steps={_step} tracked={_entries.Count} active={activeCount} cooled={cooledCount} wins={_winsRecorded} wakeups={_wakeups}");
        }
    }
}
