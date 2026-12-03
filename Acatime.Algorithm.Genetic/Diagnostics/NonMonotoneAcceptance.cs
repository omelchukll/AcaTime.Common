using System.Globalization;

namespace AcaTime.Algorithm.Genetic.Diagnostics;

/// <summary>
/// Bounded non-monotone acceptance controller (LAHC / Great Deluge / hybrid gd_lahc)
/// allowing controlled temporary deteriorations to escape local optima while protecting
/// the best-so-far solution and attributing successful escapes back to the originating arm.
/// </summary>
internal sealed class NonMonotoneAcceptance
{
    private readonly object _lock = new();
    private readonly string _mode;
    private readonly int[] _history;
    private readonly int _stagTrigger;
    private readonly int _escapeHorizon;
    private readonly int _explicitMaxDrop;
    private readonly double _dropScale;
    private readonly double _gdRiseRate;

    private int _step;
    private double _gdFloor;
    private bool _inExcursion;
    private int _excursionSteps;
    private double _emaAbsDelta = 100.0;
    private bool _hasObservedDelta;

    private int _pendingArmIdx = -1;
    private double[]? _pendingContext;
    private long _pendingOpMs;
    private int _pendingRemainingSteps;

    internal long BarrierAccepts { get; private set; }
    internal long Reheats { get; private set; }
    internal long ExcursionWins { get; private set; }
    internal long ExcursionRollbacks { get; private set; }

    internal double EmaAbsDelta
    {
        get { lock (_lock) return _emaAbsDelta; }
    }

    internal bool InExcursion
    {
        get { lock (_lock) return _inExcursion; }
    }

    internal double CurrentGdFloor
    {
        get { lock (_lock) return _gdFloor; }
    }

    internal NonMonotoneAcceptance(
        string mode,
        int historyLength = 50,
        int stagnationTrigger = 20,
        int escapeHorizon = 120,
        int explicitMaxDrop = 0,
        double dropScale = 3.0,
        double gdRiseRate = 0.02)
    {
        var norm = (mode ?? "").Trim().ToLowerInvariant();
        _mode = norm is "lahc" or "gd" or "gd_lahc" ? norm : "gd_lahc";
        _history = new int[Math.Clamp(historyLength, 5, 500)];
        _stagTrigger = Math.Clamp(stagnationTrigger, 1, 500);
        _escapeHorizon = Math.Clamp(escapeHorizon, 10, 2000);
        _explicitMaxDrop = Math.Clamp(explicitMaxDrop, 0, 1_000_000);
        _dropScale = Math.Clamp(dropScale, 0.25, 20.0);
        _gdRiseRate = Math.Clamp(gdRiseRate, 0.001, 0.25);
    }

    internal void Initialize(int initialScore)
    {
        lock (_lock)
        {
            Array.Fill(_history, initialScore);
            _step = 0;
            _gdFloor = initialScore;
            _inExcursion = false;
            _excursionSteps = 0;
            _pendingArmIdx = -1;
            _pendingContext = null;
            _pendingOpMs = 0;
            _pendingRemainingSteps = 0;
        }
    }

    internal void ObserveDelta(int delta)
    {
        if (delta == 0 || Math.Abs((long)delta) >= 500_000)
            return;

        lock (_lock)
        {
            var absD = Math.Max(1.0, (double)Math.Abs(delta));
            _emaAbsDelta = _hasObservedDelta ? (0.90 * _emaAbsDelta + 0.10 * absD) : absD;
            _hasObservedDelta = true;
        }
    }

    internal int ComputeMaxDrop(int bestScore, int stagnation)
    {
        lock (_lock)
            return ComputeMaxDropUnlocked(bestScore, stagnation);
    }

    internal int GetAcceptFloor(int currentScore, int bestScore, int stagnation)
    {
        lock (_lock)
            return GetAcceptFloorUnlocked(currentScore, bestScore, stagnation);
    }

    internal bool ShouldAccept(
        int candidateScore,
        int currentScore,
        int bestScore,
        int stagnation,
        out bool acceptedViaBarrier)
    {
        if (candidateScore >= currentScore)
        {
            acceptedViaBarrier = false;
            return true;
        }

        lock (_lock)
        {
            var floor = GetAcceptFloorUnlocked(currentScore, bestScore, stagnation);
            if (candidateScore >= floor)
            {
                acceptedViaBarrier = true;
                _inExcursion = true;
                BarrierAccepts++;
                return true;
            }
            acceptedViaBarrier = false;
            return false;
        }
    }

    internal void OnStepCompleted(
        int newCurrentScore,
        int bestScore,
        bool beatGlobalBest,
        out bool shouldRollbackToBest)
    {
        lock (_lock)
        {
            shouldRollbackToBest = false;

            _history[_step % _history.Length] = newCurrentScore;
            _step++;
            _gdFloor += _gdRiseRate * (bestScore - _gdFloor);

            if (_pendingRemainingSteps > 0 && !beatGlobalBest)
            {
                _pendingRemainingSteps--;
                if (_pendingRemainingSteps == 0)
                {
                    _pendingArmIdx = -1;
                    _pendingContext = null;
                }
            }

            if (beatGlobalBest)
            {
                if (_inExcursion)
                    ExcursionWins++;
                _inExcursion = false;
                _excursionSteps = 0;
                _gdFloor = Math.Max(_gdFloor, newCurrentScore);
            }
            else if (newCurrentScore < bestScore)
            {
                _inExcursion = true;
                _excursionSteps++;
                if (_excursionSteps >= _escapeHorizon)
                {
                    ExcursionRollbacks++;
                    _inExcursion = false;
                    _excursionSteps = 0;
                    _gdFloor = bestScore;
                    _pendingArmIdx = -1;
                    _pendingContext = null;
                    _pendingRemainingSteps = 0;
                    shouldRollbackToBest = true;
                }
            }
            else
            {
                _inExcursion = false;
                _excursionSteps = 0;
            }
        }
    }

    internal void RecordEscapeOrigin(int armIdx, double[]? context, long opMs, int creditHorizon = 25)
    {
        if (armIdx < 0 || context == null)
            return;

        lock (_lock)
        {
            if (_pendingArmIdx >= 0)
                return;
            _pendingArmIdx = armIdx;
            _pendingContext = (double[])context.Clone();
            _pendingOpMs = Math.Max(1L, opMs);
            _pendingRemainingSteps = Math.Max(1, creditHorizon);
        }
    }

    internal bool TryConsumeDelayedCredit(out int armIdx, out double[]? context, out long opMs)
    {
        lock (_lock)
        {
            if (_pendingArmIdx >= 0 && _pendingContext != null)
            {
                armIdx = _pendingArmIdx;
                context = _pendingContext;
                opMs = _pendingOpMs;
                _pendingArmIdx = -1;
                _pendingContext = null;
                _pendingRemainingSteps = 0;
                return true;
            }
            armIdx = -1;
            context = null;
            opMs = 0;
            return false;
        }
    }

    internal string TelemetrySummary()
    {
        lock (_lock)
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "BARRIER-ACC: mode={0} accepts={1} reheats={2} escWins={3} rollbacks={4} emaDelta={5:F1}",
                _mode,
                BarrierAccepts,
                Reheats,
                ExcursionWins,
                ExcursionRollbacks,
                _emaAbsDelta);
        }
    }

    private int ComputeMaxDropUnlocked(int bestScore, int stagnation)
    {
        var cap = Math.Max(500, Math.Abs(bestScore) / 20);
        var baseDrop = _explicitMaxDrop > 0
            ? _explicitMaxDrop
            : Math.Clamp((int)Math.Round(_dropScale * _emaAbsDelta), 25, cap);
        var stagFactor = 1.0 + 0.5 * Math.Min(
            1.0,
            Math.Max(0, stagnation - _stagTrigger) / Math.Max(1.0, _stagTrigger * 2.0));
        return Math.Max(1, (int)Math.Round(baseDrop * stagFactor));
    }

    private int GetAcceptFloorUnlocked(int currentScore, int bestScore, int stagnation)
    {
        var maxDrop = ComputeMaxDropUnlocked(bestScore, stagnation);
        var safetyFloor = bestScore - maxDrop;

        if ((_mode is "gd" or "gd_lahc") &&
            stagnation >= _stagTrigger &&
            (!_inExcursion || _gdFloor >= currentScore))
        {
            _gdFloor = Math.Max(safetyFloor, Math.Min(currentScore, bestScore) - maxDrop);
            Reheats++;
        }

        var lahcFloor = Math.Max(safetyFloor, _history[_step % _history.Length]);
        if (_mode == "lahc" && stagnation >= _stagTrigger && lahcFloor >= currentScore)
            lahcFloor = Math.Max(safetyFloor, currentScore - Math.Max(10, maxDrop / 2));

        var gdFloorInt = (_inExcursion || stagnation >= _stagTrigger)
            ? Math.Max(safetyFloor, (int)Math.Floor(_gdFloor))
            : currentScore;

        return _mode switch
        {
            "lahc" => Math.Min(currentScore, lahcFloor),
            "gd" => Math.Min(currentScore, gdFloorInt),
            _ => Math.Min(currentScore, Math.Min(lahcFloor, gdFloorInt)),
        };
    }
}
