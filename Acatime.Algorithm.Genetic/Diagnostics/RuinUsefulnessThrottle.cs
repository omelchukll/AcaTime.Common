using System;

namespace AcaTime.Algorithm.Genetic.Diagnostics;

/// <summary>
/// Фаза 1B: онлайн-трекер <c>P_useful</c> — «чи дав ruin-хід щось корисне», і тротлінг викликів.
/// <para>
/// Навіщо це потрібно окремо від <c>P_feas</c>: на tg допустимість перевставки 96 %, тому гейт
/// <c>P_feas</c> майже не скіпав і ruin крутився 1100–2200 разів за прогін із <c>strict=0</c> —
/// чистий оверхед. На lums кожна 2–3-тя спроба помирає на перевставці, і <c>P_feas</c> там
/// справді працює (ранжування кластерів дало +23 % accept). Тому <c>P_feas</c> лишається
/// для ранжування, а частоту викликів регулює окремий, дешевий сигнал корисності.
/// </para>
/// <para>
/// Корисність вікна: коли ruin прийняв хід, запам'ятовуємо <c>bestBefore</c> і відкриваємо вікно
/// на <see cref="DefaultWindowIters"/> ітерацій. Вікно може закритись достроково — щойно best
/// реально покращився — або на наступному виклику ruin. <c>useful = immediateStrictWin ||
/// best &gt; bestBefore</c>: саме відкладене покращення важливе, бо на lums-spr18 руйнування
/// майже ніколи не дає негайного strict-виграшу, але пост-ruin ремонт приносить −110.
/// </para>
/// <para>
/// Тротлінг: EMA корисності (старт 0.25, alpha 0.08). Після <see cref="DefaultMinClosedWindows"/>
/// закритих вікон з <c>ema &lt; 0.04</c> інтервал між викликами подвоюється (до
/// <see cref="DefaultMaxInterval"/> ітерацій), тобто ruin стає рідкісним зондом; один корисний
/// зонд миттєво повертає інтервал до 1. Ніякої прив'язки до інстансу — тільки до спостережень.
/// </para>
/// </summary>
internal sealed class RuinUsefulnessThrottle
{
    public const int DefaultWindowIters = 25;
    public const float DefaultAlpha = 0.08f;
    public const int DefaultMinClosedWindows = 15;
    public const float DefaultUsefulFloor = 0.04f;
    public const int DefaultMaxInterval = 400;
    public const float DefaultInitialEma = 0.25f;

    // Після зміни інтервалу — пауза, щоб серія з кількох невдалих вікон не загнала
    // інтервал у максимум за три ітерації: зміни мають бути послідовними спостереженнями.
    private const int MinWindowsBetweenIntervalChanges = 3;

    private readonly int _windowIters;
    private readonly float _alpha;
    private readonly int _minClosedWindows;
    private readonly float _usefulFloor;
    private readonly int _maxInterval;

    private bool _windowOpen;
    private int _windowEnd;
    private long _bestBeforeRuin;
    private long _bestSeen;
    private int _windowsSinceIntervalChange;

    // int.MinValue як «ще не викликали» з long-арифметикою, щоб не було переповнення.
    private const int NoCall = int.MinValue / 2;
    private int _lastCall = NoCall;

    public RuinUsefulnessThrottle(
        int windowIters = DefaultWindowIters,
        float alpha = DefaultAlpha,
        int minClosedWindows = DefaultMinClosedWindows,
        float usefulFloor = DefaultUsefulFloor,
        int maxInterval = DefaultMaxInterval)
    {
        _windowIters = Math.Max(1, windowIters);
        _alpha = Math.Clamp(alpha, 1e-4f, 1f);
        _minClosedWindows = Math.Max(1, minClosedWindows);
        _usefulFloor = usefulFloor;
        _maxInterval = Math.Max(1, maxInterval);
        Reset();
    }

    /// <summary>Поточний EMA корисності вікон (старт 0.25 — половинна впевненість, що ще не знаємо).</summary>
    public double EmaUseful { get; private set; }

    /// <summary>Скільки вікон спостереження вже закрито.</summary>
    public long ClosedWindows { get; private set; }

    /// <summary>Скільки вікон закрились як корисні (негайний strict або відкладене покращення best).</summary>
    public long UsefulWins { get; private set; }

    /// <summary>Скільки разів виклик ruin був пропущений саме через тротлінг.</summary>
    public long ThrottledCalls { get; private set; }

    /// <summary>Мінімальна кількість ітерацій між викликами ruin (1 = без тротлінгу).</summary>
    public int Interval { get; private set; } = 1;

    public bool WindowOpen => _windowOpen;

    public void Reset()
    {
        EmaUseful = DefaultInitialEma;
        ClosedWindows = 0;
        UsefulWins = 0;
        ThrottledCalls = 0;
        Interval = 1;
        _windowOpen = false;
        _windowEnd = 0;
        _bestBeforeRuin = 0;
        _bestSeen = long.MinValue;
        _windowsSinceIntervalChange = 0;
        _lastCall = NoCall;
    }

    /// <summary>Чи можна викликати ruin на цій ітерації.</summary>
    public bool ShouldCall(int iteration) => (long)iteration - _lastCall >= Interval;

    /// <summary>Виклик відбувся: закриває попереднє вікно («до наступного виклику ruin»).</summary>
    public void NoteCall(int iteration)
    {
        _lastCall = iteration;
        if (_windowOpen)
            CloseWindow(_bestSeen > _bestBeforeRuin);
    }

    public void NoteThrottled() => ThrottledCalls++;

    /// <summary>
    /// Щоітераційне спостереження: оновлює відомий best і закриває вікно, якщо best покращився
    /// або вийшов час. Дешево (кілька порівнянь); викликається лише коли JEPA-режим активний.
    /// </summary>
    public void NoteIteration(int iteration, long bestEstimate)
    {
        if (bestEstimate > _bestSeen)
        {
            bool firstObservation = _bestSeen == long.MinValue;
            _bestSeen = bestEstimate;
            // Базова лінія ще невідома (перше спостереження вже після відкриття вікна):
            // перший побачений best стає базою, інакше кожне вікно закривалось би як корисне.
            if (firstObservation && _windowOpen && _bestBeforeRuin == long.MinValue)
                _bestBeforeRuin = bestEstimate;
        }
        if (!_windowOpen)
            return;
        if (_bestSeen > _bestBeforeRuin)
        {
            CloseWindow(true);
            return;
        }
        if (iteration >= _windowEnd)
            CloseWindow(false);
    }

    /// <summary>
    /// Ruin прийняв хід. Відкриває вікно спостереження; <paramref name="immediateStrictWin"/>
    /// (покращення одразу) зараховується як корисність негайно, не чекаючи кінця вікна.
    /// </summary>
    public void OnAcceptedRuin(int iteration, bool immediateStrictWin)
    {
        if (_windowOpen)
            CloseWindow(_bestSeen > _bestBeforeRuin);
        if (immediateStrictWin)
        {
            UsefulWins++;
            // Негайний strict-виграш — це вже доведена користь: інтервал скидаємо одразу,
            // EMA оновлюємо без вікна.
            EmaUseful = EmaUseful * (1.0 - _alpha) + _alpha;
            ResetInterval();
            return;
        }
        _bestBeforeRuin = _bestSeen;
        _windowOpen = true;
        _windowEnd = iteration + _windowIters;
    }

    private void CloseWindow(bool useful)
    {
        _windowOpen = false;
        ClosedWindows++;
        EmaUseful = EmaUseful * (1.0 - _alpha) + (useful ? _alpha : 0.0);
        if (useful)
        {
            UsefulWins++;
            ResetInterval();
            return;
        }
        if (ClosedWindows < _minClosedWindows || EmaUseful >= _usefulFloor)
            return;
        if (_windowsSinceIntervalChange < MinWindowsBetweenIntervalChanges)
        {
            _windowsSinceIntervalChange++;
            return;
        }
        if (Interval >= _maxInterval)
            return;
        Interval = Math.Min(_maxInterval, Interval * 2);
        _windowsSinceIntervalChange = 0;
    }

    private void ResetInterval()
    {
        Interval = 1;
        _windowsSinceIntervalChange = 0;
    }

    public string Telemetry() =>
        $"usefulWins={UsefulWins} closedWin={ClosedWindows} emaUseful={EmaUseful:F3}" +
        $" interval={Interval} throttled={ThrottledCalls}";
}
