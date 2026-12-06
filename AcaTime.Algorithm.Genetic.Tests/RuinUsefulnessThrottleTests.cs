using AcaTime.Algorithm.Genetic.Diagnostics;
using Xunit;

namespace AcaTime.Algorithm.Genetic.Tests;

/// <summary>
/// Фаза 1B: P_useful авто-тротлінг ruin. Головна вимога — серія прийнятих, але некорисних
/// ruin піднімає інтервал (кількість викликів різко падає), а одна корисна подія скидає його
/// назад до 1, щоб пошук не «засинав» назавжди.
/// </summary>
public class RuinUsefulnessThrottleTests
{
    private const int W = RuinUsefulnessThrottle.DefaultWindowIters;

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

        // Перші 15 вікон: досягаємо порогу спостережень, інтервал ще 1 (замало даних).
        for (int i = 0; i < 15; i++)
        {
            Assert.True(t.ShouldCall(iteration), "перші вікна не мають тротлитись");
            UselessRuin(t, ref iteration, best);
        }
        Assert.Equal(15, t.ClosedWindows);
        Assert.Equal(0, t.UsefulWins);
        Assert.True(t.EmaUseful < 0.10, $"EMA має впасти на некорисних вікнах, а вона {t.EmaUseful:F3}");

        // Ще 30 таких самих вікон: інтервал має вирости й виклики — порідшати.
        for (int i = 0; i < 30; i++)
        {
            UselessRuin(t, ref iteration, best);
        }
        Assert.True(t.Interval > 1, "інтервал між ruin-викликами має зрости");
        Assert.True(t.EmaUseful < 0.04, $"EMA має бути нижче порогу 0.04, а вона {t.EmaUseful:F4}");

        // Частота: після розгону на 500 ітерацій має бути не більше 500/Interval викликів,
        // тобто в рази менше, ніж «кожна ітерація».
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

        // Довгий прогін без корисних вікон доводить інтервал до максимуму.
        for (int i = 0; i < 120; i++)
        {
            UselessRuin(t, ref iteration, best);
        }
        Assert.Equal(RuinUsefulnessThrottle.DefaultMaxInterval, t.Interval);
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
