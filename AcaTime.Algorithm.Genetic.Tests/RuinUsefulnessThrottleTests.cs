using AcaTime.Algorithm.Genetic.Diagnostics;
using AcaTime.Algorithm.Genetic.Models;
using Xunit;

namespace AcaTime.Algorithm.Genetic.Tests;

/// <summary>
/// Фаза 1B: P_useful авто-тротлінг ruin. Головна вимога — серія прийнятих, але некорисних
/// ruin піднімає інтервал (кількість викликів різко падає), а одна корисна подія скидає його
/// назад до 1, щоб пошук не «засинав» назавжди.
/// </summary>
public class RuinUsefulnessThrottleTests : IDisposable
{
    private const int W = RuinUsefulnessThrottle.DefaultWindowIters;

    /// <summary>Статичний стан OnlineRuinJepa не має текти в інші тестові класи.</summary>
    public void Dispose() => OnlineRuinJepa.Reset(new AlgorithmParams(new Dictionary<string, string>()));

    /// <summary>Один прийнятий, але некорисний ruin: вікно W ітерацій, best не змінюється.</summary>
    private static void UselessRuin(RuinUsefulnessThrottle t, ref int iteration, long best)
    {
        t.NoteCall(iteration);
        t.OnAcceptedRuin(iteration, immediateStrictWin: false);
        for (int k = 1; k <= W; k++)
        {
            iteration++;
            t.NoteIteration(iteration, best);
        }
    }

    [Fact]
    public void UselessRuins_RaiseInterval_AndCutCallFrequency()
    {
        var t = new RuinUsefulnessThrottle();
        int iteration = 0;
        const long best = 1_000_000;

        // Фаза 2A: поріг спостережень — 8 закритих вікон, тож спершу інтервал лишається 1.
        for (int i = 0; i < RuinUsefulnessThrottle.DefaultMinClosedWindows; i++)
        {
            Assert.True(t.ShouldCall(iteration), "перші вікна не мають тротлитись");
            UselessRuin(t, ref iteration, best);
        }
        Assert.Equal(RuinUsefulnessThrottle.DefaultMinClosedWindows, t.ClosedWindows);
        Assert.Equal(0, t.UsefulWins);
        Assert.True(t.EmaUseful < 0.10, $"EMA має впасти на некорисних вікнах, а вона {t.EmaUseful:F3}");

        // Ще 30 таких самих вікон: інтервал має вирости й виклики — порідшати.
        for (int i = 0; i < 30; i++)
        {
            UselessRuin(t, ref iteration, best);
        }
        Assert.True(t.Interval > 1, "інтервал між ruin-викликами має зрости");
        Assert.True(t.EmaUseful < 0.04, $"EMA має бути нижче порогу 0.04, а вона {t.EmaUseful:F4}");

        // Частота: за 500 ітерацій має бути не більше 500/Interval + 1 викликів.
        int allowed = 0;
        int start = iteration;
        for (int k = 0; k < 500; k++)
        {
            int it = start + k;
            if (!t.ShouldCall(it))
                continue;
            allowed++;
            t.NoteCall(it);
        }
        Assert.True(allowed <= 500 / t.Interval + 1, $"викликів {allowed} при інтервалі {t.Interval}");

        // Довгий прогін без корисних вікон доводить інтервал до стелі 2000.
        for (int i = 0; i < 120; i++)
        {
            UselessRuin(t, ref iteration, best);
        }
        Assert.Equal(RuinUsefulnessThrottle.DefaultMaxInterval, t.Interval);
        Assert.Equal(2000, t.Interval);
    }

    [Fact]
    public void IntervalRamp_IsGeometricTimesThree_AndCappedAt2000()
    {
        var t = new RuinUsefulnessThrottle();
        int iteration = 0;
        var seen = new List<int> { t.Interval };
        for (int i = 0; i < 200; i++)
        {
            UselessRuin(t, ref iteration, 700);
            if (seen[^1] != t.Interval)
                seen.Add(t.Interval);
        }
        // 1 → 3 → 9 → 27 → 81 → 243 → 729 → 2000 (кожен крок ×3, стеля 2000).
        Assert.Equal(new[] { 1, 3, 9, 27, 81, 243, 729, 2000 }, seen);
    }

    [Fact]
    public void UsefulProbe_ResetsIntervalImmediately()
    {
        var t = new RuinUsefulnessThrottle();
        int iteration = 0;
        long best = 1_000_000;
        for (int i = 0; i < 60; i++)
        {
            UselessRuin(t, ref iteration, best);
        }
        Assert.True(t.Interval > 1, "перед перевіркою скидання інтервал має бути піднятий");

        // Один зонд, після якого best реально покращився (відкладене покращення).
        t.NoteCall(iteration);
        t.OnAcceptedRuin(iteration, immediateStrictWin: false);
        iteration++;
        t.NoteIteration(iteration, best + 25);

        Assert.Equal(1, t.Interval);
        Assert.True(t.UsefulWins >= 1);
        Assert.True(t.ShouldCall(iteration + 1), "після корисної події ruin має викликатись знову одразу");
    }

    [Fact]
    public void ImmediateStrictWin_CountsAsUsefulWithoutWindow()
    {
        var t = new RuinUsefulnessThrottle();
        t.NoteCall(0);
        t.OnAcceptedRuin(0, immediateStrictWin: true);
        Assert.True(t.UsefulWins >= 1);
        Assert.True(t.EmaUseful > RuinUsefulnessThrottle.DefaultInitialEma);
        Assert.False(t.WindowOpen, "негайний strict-виграш не потребує вікна спостереження");
    }

    [Fact]
    public void WindowClosesOnNextCall_WhenBestNeverMoves()
    {
        var t = new RuinUsefulnessThrottle();
        t.NoteCall(0);
        t.OnAcceptedRuin(0, immediateStrictWin: false);
        Assert.True(t.WindowOpen);
        for (int it = 1; it < W; it++)
            t.NoteIteration(it, 500);
        Assert.True(t.WindowOpen, "вікно ще не вийшло по ітераціях");
        Assert.Equal(0, t.ClosedWindows);

        // Наступний виклик ruin закриває попереднє вікно як некорисне.
        t.NoteCall(W);
        Assert.Equal(1, t.ClosedWindows);
        Assert.Equal(0, t.UsefulWins);
        Assert.False(t.WindowOpen);
    }

    [Fact]
    public void DisabledJepa_GateAlwaysAllowsMode3()
    {
        OnlineRuinJepa.Reset(new AlgorithmParams(new Dictionary<string, string>()));
        Assert.False(OnlineRuinJepa.Enabled);
        Assert.True(OnlineRuinJepa.TryTakeThrottledRuinSlot());
    }

    [Fact]
    public void UnthrottledRuin_DoesNotConsumeTheMode3Slot()
    {
        OnlineRuinJepa.Reset(new AlgorithmParams(new Dictionary<string, string>
        {
            ["ItcJepaRuinEnabled"] = "true",
        }));
        Assert.True(OnlineRuinJepa.Enabled);
        var th = OnlineRuinJepa.ThrottleForTests;
        Assert.NotNull(th);
        Assert.Equal(1, th!.Interval);

        // Поки інтервал 1, гейт Mode 3 не споживає слот: поведінка lums не змінюється.
        for (int i = 0; i < 5; i++)
        {
            OnlineRuinJepa.NoteIteration(100 + i, 500);
            Assert.True(OnlineRuinJepa.TryTakeThrottledRuinSlot());
        }
        Assert.Equal(0, th.ThrottledCalls);
        Assert.Equal(0, th.ClosedWindows);
    }

    [Fact]
    public void ThrottledRuin_BlocksMode3_UntilTheIntervalElapses()
    {
        OnlineRuinJepa.Reset(new AlgorithmParams(new Dictionary<string, string>
        {
            ["ItcJepaRuinEnabled"] = "true",
        }));
        var th = OnlineRuinJepa.ThrottleForTests!;

        // Доводимо трекер до стелі: 60 прийнятих, але некорисних ruin.
        int it = 0;
        for (int i = 0; i < 60; i++)
            UselessRuin(th, ref it, 500);
        Assert.True(th.Interval > 1, "тротлінг має ввімкнутись");

        OnlineRuinJepa.NoteIteration(it, 500);
        long before = th.ThrottledCalls;
        Assert.False(OnlineRuinJepa.TryTakeThrottledRuinSlot(), "Mode 3 має бути заблокований");
        Assert.True(th.ThrottledCalls > before);

        // Годинник пішов далі за інтервал — зонд дозволено і слот спожито.
        OnlineRuinJepa.NoteIteration(it + th.Interval, 500);
        Assert.True(OnlineRuinJepa.TryTakeThrottledRuinSlot());
        Assert.False(OnlineRuinJepa.TryTakeThrottledRuinSlot());
    }

    [Fact]
    public void Attribution_OnlyCountsImprovementsThatTouchTheRuinedClasses()
    {
        var t = new RuinUsefulnessThrottle(attribution: true);
        int it = 0;
        const long best = 1000;
        var moved = new[] { 1, 2, 3 };

        // 30 вікон: ruin прийнято, best покращується, але ЗАВЖДИ на інших класах (40..45).
        for (int k = 0; k < 30; k++)
        {
            t.NoteCall(it);
            t.OnAcceptedRuin(it, immediateStrictWin: false, movedClasses: moved);
            it++;
            t.NoteIteration(it, best);
            t.NoteImprovement(it, new[] { 40, 41, 42 });
            for (int w = 1; w <= W; w++)
            {
                it++;
                t.NoteIteration(it, best + w);   // best росте, але не через ruin
            }
        }
        Assert.Equal(0, t.UsefulWins);
        Assert.True(t.Interval > 1, "чужі покращення не мають скидати інтервал");
        Assert.True(t.ClosedWindows >= 30);

        // Покращення перетнулось із переміщеним класом 8 → вікно корисне, інтервал назад у 1.
        t.NoteCall(it);
        t.OnAcceptedRuin(it, immediateStrictWin: false, movedClasses: new[] { 7, 8, 9 });
        it++;
        t.NoteImprovement(it, new[] { 50, 8, 51 });
        Assert.Equal(1, t.UsefulWins);
        Assert.Equal(1, t.Interval);
        Assert.False(t.WindowOpen);
    }

    [Fact]
    public void AttributedWindow_StillExpiresOnTheTimer()
    {
        var t = new RuinUsefulnessThrottle(attribution: true);
        int it = 0;
        t.NoteCall(it);
        t.OnAcceptedRuin(it, immediateStrictWin: false, movedClasses: new[] { 5 });
        it++;
        t.NoteIteration(it, 100);
        Assert.True(t.WindowOpen);
        for (int w = 1; w <= W; w++) { it++; t.NoteIteration(it, 100); }
        Assert.False(t.WindowOpen, "вікно має закритись по таймеру, навіть без покращень");
        Assert.Equal(1, t.ClosedWindows);
        Assert.Equal(0, t.UsefulWins);
    }

    [Fact]
    public void ThrottledCalls_AreCounted()
    {
        var t = new RuinUsefulnessThrottle(maxInterval: 4);
        int iteration = 0;
        for (int i = 0; i < 80; i++)
        {
            UselessRuin(t, ref iteration, 500);
        }
        Assert.Equal(4, t.Interval);
        // Останній виклик був на початку останнього вікна, тобто W ітерацій тому.
        int lastCallIteration = iteration - W;
        int skipped = 0;
        for (int k = 0; k < 20; k++)
        {
            if (t.ShouldCall(lastCallIteration + k))
                continue;
            t.NoteThrottled();
            skipped++;
        }
        Assert.True(skipped > 0);
        Assert.Equal(skipped, t.ThrottledCalls);
        Assert.Contains("emaUseful=", t.Telemetry());
    }
}
