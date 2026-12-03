using System.Globalization;

namespace AcaTime.Algorithm.Genetic.Diagnostics;

/// <summary>
/// Online Discounted-UCB value-of-information (VoI) meta-gate selecting between
/// exact Tier-0/1 single-clone eviction search (Arm 0) and amortized JEPA+TTA
/// portfolio screening (Arm 1) based on discounted scale-invariant reward per wall-clock second.
/// </summary>
internal sealed class SurrogateMetaGate
{
    private readonly double _gamma;
    private readonly double _ucbC;
    private readonly int _warmupCallsPerArm;
    private readonly object _lock = new();

    private double _effN0;
    private double _effReward0;
    private double _effTimeSec0;
    private double _effN1;
    private double _effReward1;
    private double _effTimeSec1;

    private long _calls0;
    private long _calls1;
    private long _wins0;
    private long _wins1;
    private double _totalMs0;
    private double _totalMs1;
    private long _totalCalls;
    private int _stagnationSkips;

    internal SurrogateMetaGate(double discount = 0.985, double ucbC = 0.25, int warmupCallsPerArm = 12)
    {
        _gamma = Math.Clamp(discount, 0.90, 1.0);
        _ucbC = Math.Clamp(ucbC, 0.0, 2.0);
        _warmupCallsPerArm = Math.Clamp(warmupCallsPerArm, 1, 32);
    }

    internal bool PreferJepa
    {
        get
        {
            lock (_lock)
            {
                if (_totalCalls < 2 * _warmupCallsPerArm)
                    return true;
                var rate0 = _effTimeSec0 > 1e-4 ? (_effReward0 / _effTimeSec0) : 0.0;
                var rate1 = _effTimeSec1 > 1e-4 ? (_effReward1 / _effTimeSec1) : 0.0;
                return rate1 >= rate0;
            }
        }
    }

    internal bool SelectUseJepa() => SelectUseJepa(false);

    internal bool SelectUseJepa(bool allowStagnationProbe)
    {
        lock (_lock)
        {
            if (_totalCalls < 2 * _warmupCallsPerArm)
            {
                var pick = (_totalCalls % 2) == 0;
                if (pick)
                    _stagnationSkips = 0;
                return pick;
            }

            var rate0 = _effTimeSec0 > 1e-4 ? (_effReward0 / _effTimeSec0) : 0.0;
            var rate1 = _effTimeSec1 > 1e-4 ? (_effReward1 / _effTimeSec1) : 0.0;
            var rateScale = Math.Max(1e-3, Math.Max(rate0, rate1));
            var totalEffN = Math.Max(1.0, _effN0 + _effN1);
            var ucb0 = (rate0 / rateScale) + _ucbC * Math.Sqrt(Math.Log(totalEffN + 1.0) / Math.Max(1e-3, _effN0));
            var ucb1 = (rate1 / rateScale) + _ucbC * Math.Sqrt(Math.Log(totalEffN + 1.0) / Math.Max(1e-3, _effN1));
            var useJepa = ucb1 >= ucb0;
            if (useJepa)
            {
                _stagnationSkips = 0;
                return true;
            }

            if (allowStagnationProbe)
            {
                _stagnationSkips++;
                if (_stagnationSkips >= 4)
                {
                    _stagnationSkips = 0;
                    return true;
                }
                return false;
            }

            _stagnationSkips = 0;
            return false;
        }
    }

    internal void RecordOutcome(bool usedJepa, int gain, double elapsedMs, double deltaScale)
    {
        var dtSec = Math.Max(0.0005, elapsedMs / 1000.0);
        var scale = deltaScale > 0.0 ? deltaScale : Math.Max(10.0, Math.Abs((double)gain));
        var reward = gain > 0 ? Math.Asinh(gain / scale) : 0.0;

        lock (_lock)
        {
            _effN0 *= _gamma;
            _effReward0 *= _gamma;
            _effTimeSec0 *= _gamma;
            _effN1 *= _gamma;
            _effReward1 *= _gamma;
            _effTimeSec1 *= _gamma;

            if (usedJepa)
            {
                _effN1 += 1.0;
                _effReward1 += reward;
                _effTimeSec1 += dtSec;
                _calls1++;
                if (gain > 0)
                    _wins1++;
                _totalMs1 += Math.Max(0.0, elapsedMs);
            }
            else
            {
                _effN0 += 1.0;
                _effReward0 += reward;
                _effTimeSec0 += dtSec;
                _calls0++;
                if (gain > 0)
                    _wins0++;
                _totalMs0 += Math.Max(0.0, elapsedMs);
            }
            _totalCalls++;
        }
    }

    internal string TelemetrySummary()
    {
        lock (_lock)
        {
            var rate0 = _effTimeSec0 > 1e-4 ? (_effReward0 / _effTimeSec0) : 0.0;
            var rate1 = _effTimeSec1 > 1e-4 ? (_effReward1 / _effTimeSec1) : 0.0;
            var jepaPct = _totalCalls > 0 ? (100.0 * _calls1 / _totalCalls) : 0.0;
            return string.Create(
                CultureInfo.InvariantCulture,
                $"jepa_calls={_calls1}/{_totalCalls} ({jepaPct:F1}%) jepa_wins={_wins1} exact_wins={_wins0} jepa_ms={_totalMs1:F0} exact_ms={_totalMs0:F0} rate_jepa={rate1:F2} rate_exact={rate0:F2}");
        }
    }
}
