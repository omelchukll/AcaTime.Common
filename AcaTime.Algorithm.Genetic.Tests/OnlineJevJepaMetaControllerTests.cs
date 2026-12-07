using AcaTime.Algorithm.Genetic.Diagnostics;
using Xunit;

namespace AcaTime.Algorithm.Genetic.Tests;

/// <summary>
/// Спринт 2B: Level-2 мета-контролер. Перевіряється три речі, і всі три — властивості самої
/// математики, а не конфігурації: градієнти збігаються з чисельними, контекст реально розрізняє
/// ручки (чого контекстно-вільний UCB1 не вміє), і гарячий шлях вкладається в 10 мс на 1000 циклів.
/// </summary>
public class OnlineJevJepaMetaControllerTests
{
    private const int MetaDim = OnlineJevJepaMetaController.MetaDim;
    private const int Dim = OnlineJevJepaMetaController.Dim;
    private const int Arms = OnlineJevJepaMetaController.Arms;

    private static float[] MakeContext(int seed, int armBias)
    {
        var rng = new Random(seed);
        var x = new float[MetaDim];
        for (int i = 0; i < Dim; i++)
            x[i] = (float)(rng.NextDouble() * 2 - 1);
        // Різні контексти мають різні dyn-ознаки — саме на них вчиться голова цінності.
        for (int d = 0; d < OnlineJevJepaMetaController.DynDim; d++)
            x[Dim + d] = (float)(rng.NextDouble() * 0.5) + 0.1f * armBias;
        double n = 0;
        for (int i = 0; i < Dim; i++) n += x[i] * x[i];
        n = Math.Sqrt(n);
        for (int i = 0; i < Dim; i++) x[i] = (float)(x[i] / n);
        return x;
    }

    private static float[] Unit(int dim, int seed)
    {
        var rng = new Random(seed);
        var v = new float[dim];
        double n = 0;
        for (int i = 0; i < dim; i++) { v[i] = (float)(rng.NextDouble() * 2 - 1); n += v[i] * v[i]; }
        n = Math.Sqrt(n);
        for (int i = 0; i < dim; i++) v[i] = (float)(v[i] / n);
        return v;
    }

    [Fact]
    public void Gradients_MatchFiniteDifferences()
    {
        var c = new OnlineJevJepaMetaController();
        // Ненульові стартові ваги: інакше градієнти JEPA-гілки тотожно нульові.
        var rng = new Random(3);
        for (int i = 0; i < c.Wp.Length; i++) c.Wp[i] = (float)(rng.NextDouble() * 0.1 - 0.05);
        for (int i = 0; i < c.Wu.Length; i++) c.Wu[i] = (float)(rng.NextDouble() * 0.2 - 0.1);
        const int arm = 2;
        c.Bu[arm] = 0.05f;

        var x = MakeContext(11, armBias: 1);
        var zS = Unit(Dim, 21);
        var zAfter = Unit(Dim, 22);
        const double reward = 0.7;

        var gradWp = new float[Dim * MetaDim];
        var gradWu = new float[MetaDim];
        c.ComputeGradients(arm, x, zS, zAfter, reward, gradWp, gradWu, out float gradBu);

        const double eps = 1e-5;
        double maxErrWp = 0;
        var probe = new Random(5);
        for (int t = 0; t < 8; t++)
        {
            int i = probe.Next(Dim * MetaDim);
            int idx = arm * Dim * MetaDim + i;
            float orig = c.Wp[idx];
            // Крок рахуємо від масштабу ваги: ваги float, і замалий eps дає похибку не
            // градієнта, а округлення float (перевірено: 5e-4 при eps=1e-5).
            double epsI = 1e-3 * Math.Max(1.0, Math.Abs(orig));
            c.Wp[idx] = (float)(orig + epsI);
            double plus = c.Loss(arm, x, zS, zAfter, reward);
            c.Wp[idx] = (float)(orig - epsI);
            double minus = c.Loss(arm, x, zS, zAfter, reward);
            c.Wp[idx] = orig;
            double numeric = (plus - minus) / (2 * epsI);
            maxErrWp = Math.Max(maxErrWp, Math.Abs(numeric - gradWp[i]));
        }
        Assert.True(maxErrWp < 1e-4, $"dW_p похибка {maxErrWp:E3}");

        double maxErrWu = 0;
        for (int k = 0; k < MetaDim; k++)
        {
            int idx = arm * MetaDim + k;
            float orig = c.Wu[idx];
            c.Wu[idx] = (float)(orig + eps);
            double plus = c.Loss(arm, x, zS, zAfter, reward);
            c.Wu[idx] = (float)(orig - eps);
            double minus = c.Loss(arm, x, zS, zAfter, reward);
            c.Wu[idx] = orig;
            double numeric = (plus - minus) / (2 * eps);
            maxErrWu = Math.Max(maxErrWu, Math.Abs(numeric - gradWu[k]));
        }
        Assert.True(maxErrWu < 1e-4, $"dW_u похибка {maxErrWu:E3}");

        float origBu = c.Bu[arm];
        c.Bu[arm] = (float)(origBu + eps);
        double plusB = c.Loss(arm, x, zS, zAfter, reward);
        c.Bu[arm] = (float)(origBu - eps);
        double minusB = c.Loss(arm, x, zS, zAfter, reward);
        c.Bu[arm] = origBu;
        double numericB = (plusB - minusB) / (2 * eps);
        Assert.True(Math.Abs(numericB - gradBu) < 1e-4,
            $"db_u похибка {Math.Abs(numericB - gradBu):E3}");
    }

    [Fact]
    public void Controller_LearnsWhichArmWinsInWhichContext_WhileUcb1CannotDistinguish()
    {
        var ctrl = new OnlineJevJepaMetaController();
        var bandit = new Ucb1OperatorBandit();
        // This test isolates the original 5-arm context-learning property; the 6th arm
        // (OP:20 burst) is covered by ItcJointBurstTests. Keeping the portfolio at five
        // preserves the original comparison with the context-free UCB1 bandit.
        ctrl.SetActiveArms(5);
        bandit.SetActiveArms(5);

        // Контекст S1: ручка 1 дає 0.9/мс, ручка 2 — 0.0; контекст S2 — навпаки.
        var s1 = MakeContext(101, armBias: 0);
        var s2 = MakeContext(202, armBias: 3);
        var zS = new float[Dim];
        var zAfter = Unit(Dim, 77);

        var rng = new Random(9);
        int correctCtrl = 0, correctBandit = 0, trials = 0;
        for (int round = 0; round < 80; round++)
        {
            foreach (var (ctx, goodArm, badArm) in new[] { (s1, 1, 2), (s2, 2, 1) })
            {
                int arm = ctrl.SelectArm(ctx, stagnationNorm: 0.0, rng);
                double reward = arm == goodArm ? 0.9 : arm == badArm ? 0.0 : 0.1;
                ctrl.NoteIteration(round * 4);
                ctrl.Update(arm, ctx, zAfter, reward, elapsedMs: 5, improved: arm == goodArm);

                int bArm = bandit.SelectArm();
                bandit.NoteIteration(round * 4);
                bandit.Record(bArm, bArm == goodArm ? 0.9 : bArm == badArm ? 0.0 : 0.1);

                if (round >= 60)
                {
                    // Після прогріву вимагаємо argmax-поведінку в обох контекстах.
                    trials++;
                    if (arm == goodArm) correctCtrl++;
                    if (bArm == goodArm) correctBandit++;
                }
            }
        }
        double ctrlRate = (double)correctCtrl / trials;
        double banditRate = (double)correctBandit / trials;

        Assert.True(ctrlRate > 0.85,
            $"контролер мав розрізняти контексти (>85 %), а вгадав {ctrlRate:P1} " +
            $"({ctrl.Telemetry()})");
        // Контекстно-вільний бандит бачить лише «ручка 1 і ручка 2 однаково добрі» — він не може
        // вгадувати в обох контекстах одночасно, тому його частка істотно нижча.
        Assert.True(banditRate < ctrlRate - 0.15,
            $"UCB1 без контексту не мав наздогнати контролер: {banditRate:P1} проти {ctrlRate:P1}");
    }

    [Fact]
    public void SelectArmAndUpdate_1000Cycles_FitIn10Ms()
    {
        var ctrl = new OnlineJevJepaMetaController();
        var ctx = MakeContext(7, armBias: 1);
        var zAfter = Unit(Dim, 8);
        var rng = new Random(1);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 1000; i++)
        {
            ctrl.NoteIteration(i);
            int arm = ctrl.SelectArm(ctx, stagnationNorm: i % 7 == 0 ? 0.5 : 0.0, rng);
            ctrl.Update(arm, ctx, zAfter, 0.2, elapsedMs: 3, improved: i % 5 == 0);
        }
        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds < 10,
            $"1000 циклів SelectArm+Update зайняли {sw.ElapsedMilliseconds} мс");
        Assert.Equal(1000, ctrl.Updates);
        Assert.Equal(1000, Enumerable.Range(0, Arms).Sum(ctrl.Calls));
    }

    [Fact]
    public void DelayedCredit_IsCountedSeparately()
    {
        var ctrl = new OnlineJevJepaMetaController();
        var ctx = MakeContext(31, armBias: 0);
        var zAfter = Unit(Dim, 41);
        ctrl.Update(3, ctx, zAfter, 0.1, elapsedMs: 4);
        ctrl.NoteIteration(10);
        ctrl.AddDelayedCredit(3, ctx, zAfter, bonusRewardPerMs: 0.5);
        Assert.Equal(1, ctrl.DelayedWins(3));
        Assert.Contains("delayed=[", ctrl.Telemetry());
    }

    [Fact]
    public void Concentration_StarvedArmsFallBelowTenPercent()
    {
        // 2C-fix: на tg усі 5 ручок отримували по 860 блоків, бо при 99 % нульових кроків
        // u_hat ≈ 0, і UCB-дослідження вирівнювало вибір. Тепер ручка 0 (єдина, що дає
        // reward) мусить забирати бюджет, а 2–3 (Ruin/TimeSwap на tg) — падати нижче 10 %
        // РАЗОМ (не 20 %), при цьому warmup (3 виклики) і рідкісний зонд лишають їх живими.
        var ctrl = new OnlineJevJepaMetaController();
        var ctx = MakeContext(7, armBias: 0);
        var rng = new Random(11);
        int calls2 = 0, calls3 = 0;
        const int blocks = 200;
        for (int i = 0; i < blocks; i++)
        {
            ctrl.NoteIteration(i * 3);
            int arm = ctrl.SelectArm(ctx, 0.0, rng);
            if (arm == 2) calls2++;
            if (arm == 3) calls3++;
            // Ручка 0 корисна (0.8 за мс), ручки 2–3 — рівно нуль, решта — дрібний шум.
            double reward = arm == 0 ? 0.8 : (arm is 2 or 3 ? 0.0 : 0.05);
            ctrl.Update(arm, ctx, Unit(Dim, arm), reward, elapsedMs: 15);
        }

        int starved = calls2 + calls3;
        Assert.True(ctrl.Calls(0) > blocks / 2,
            $"arm 0 мусить забирати більшість блоків, а має {ctrl.Calls(0)}/{blocks}");
        Assert.True(starved < blocks / 10,
            $"ручки 2–3 мають бути < 10 % разом, а мають {starved}/{blocks}");
        // Жодна з них не «мертва» назовсім: warmup + зонд дають хоча б один виклик.
        Assert.True(ctrl.Calls(2) > 0 && ctrl.Calls(3) > 0);
        Assert.Contains("relRate=[", ctrl.Telemetry());
    }

    [Fact]
    public void RareWinsInStarvedArms_ConcentrateBudgetThere()
    {
        // 2C-fix2: на tg ручки 2–3 (TimeSwap/Ruin) перемагають рідко — приблизно 15 разів
        // на 170 блоків, тоді як Arm 0 (OP:9..12) не дає нового best взагалі. Повільне
        // згасання (decay 0.995 ≈ пам'ять 200 блоків) має зробити ці рідкісні перемоги
        // головним сигналом: ручки 2+3 забирають > 75 % бюджету, Arm 0 падає < 10 %.
        var ctrl = new OnlineJevJepaMetaController();
        var ctx = MakeContext(9, armBias: 0);
        var rng = new Random(17);
        const int blocks = 170;
        int rareCalls = 0;
        for (int i = 0; i < blocks; i++)
        {
            ctrl.NoteIteration(i * 4);
            int arm = ctrl.SelectArm(ctx, 0.0, rng);
            double reward = 0.0;
            if (arm is 2 or 3)
            {
                rareCalls++;
                // 6-та власна спроба дає перемогу: ~1 win на 12 блоків при 85 % частці.
                if (rareCalls % 6 == 0)
                    reward = 0.9;
            }
            ctrl.Update(arm, ctx, Unit(Dim, arm), reward, elapsedMs: 15);
        }

        int rare = ctrl.Calls(2) + ctrl.Calls(3);
        Assert.True(rare > blocks * 3 / 4,
            $"ручки 2+3 мусять забирати > 75 % блоків, а мають {rare}/{blocks}");
        Assert.True(ctrl.Calls(0) < blocks / 10,
            $"Arm 0 без перемог має падати < 10 %, а має {ctrl.Calls(0)}/{blocks}");
        Assert.True(ctrl.RelRate(2) + ctrl.RelRate(3) > 0.6,
            $"relRate ручок 2+3 має бути > 0.6, а він {ctrl.RelRate(2) + ctrl.RelRate(3):F3}");
    }

    [Fact]
    public void AcaTimeTwoArmMode_OnlyUsesTwoArms()
    {
        var ctrl = new OnlineJevJepaMetaController(armCount: 2);
        Assert.Equal(2, ctrl.ArmCount);
        var ctx = MakeContext(3, armBias: 0);
        var rng = new Random(5);
        for (int i = 0; i < 60; i++)
        {
            ctrl.NoteIteration(i);
            int arm = ctrl.SelectArm(ctx, 0.0, rng);
            Assert.InRange(arm, 0, 1);
            ctrl.Update(arm, ctx, Unit(Dim, arm), arm == 1 ? 0.4 : 0.05, elapsedMs: 22);
        }
        Assert.Equal(0, ctrl.Calls(2));
        Assert.Equal(0, ctrl.Calls(3));
        Assert.Contains("arms=2", ctrl.Telemetry());
    }

    [Fact]
    public void ArmAllowedFilter_IsRespected()
    {
        // Ручка 4 завжди заборонена (наприклад, ruin у cooldown) — її не має бути чути.
        var ctrl = new OnlineJevJepaMetaController(arm => arm != 4);
        var ctx = MakeContext(51, armBias: 0);
        var rng = new Random(2);
        for (int i = 0; i < 60; i++)
        {
            ctrl.NoteIteration(i);
            int arm = ctrl.SelectArm(ctx, 0.0, rng);
            Assert.NotEqual(4, arm);
            ctrl.Update(arm, ctx, Unit(Dim, 5), 0.1, elapsedMs: 2);
        }
        Assert.Equal(0, ctrl.Calls(4));
    }
}
