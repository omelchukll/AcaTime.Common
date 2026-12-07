using System.Diagnostics;
using System.Linq;
using AcaTime.Algorithm.Genetic.Diagnostics;
using AcaTime.Algorithm.Genetic.Services.CheapEval;
using AcaTime.ScheduleCommon.Models.Calc;
using Microsoft.Extensions.Logging;

namespace AcaTime.Algorithm.Genetic.Models.Genetic;

/// <summary>
/// OP:19 — JEPA-guided coupled MULTI-CLIQUE LNS (opt-in: <c>ItcMultiCliqueMode != "none"</c>).
/// <para>
/// Навіщо окремий оператор. OP:14 Mode 2 (<c>FindSiblingTimeClique</c>) бере лише кліки з
/// ≥75 % перетину класів, тому фізично не може розв'язати взаємне блокування двох НЕперетинних
/// time-клік C1 і C2, які тримають одна одній кімнати (або 2-хоп SameAttendees): будь-яке
/// поодиноке перевирівнювання C1 лишає C2 на місці, тому завжди дорожче. Тут U = C1 ∪ C2
/// знімається ОДНОЧАСНО, і обидві кліки переїжджають у консенсусні патерни (days/time).
/// </para>
/// <para>
/// Чесна абляція вбудована в параметр: <c>"random"</c> бере випадкового неперетинного
/// партнера і не звертається до латентної моделі взагалі (ні для партнера, ні для ранжування),
/// <c>"jepa"</c> вибирає партнера за косинусом центроїдів у вивченому просторі
/// <see cref="OnlineJepaCouplingModel"/> і ранжує пари через
/// <see cref="OnlineBasinJevModel.ScoreRuinCluster"/>. Увесь інший код, бюджет і критерій
/// прийняття однакові — різниця між армами лише в інформації.
/// </para>
/// <para>
/// Інваріанти ті самі, що в ruin: точний снапшот, точний відкат (<c>drifts=0</c>), жодного
/// ходу з <c>HardPenaltyTotal &gt; hardBefore</c> або <c>RoomConflicts &gt; confBefore</c>, і
/// жодного нейтрального обміну, доки пошук не застряг (&gt; 40 ітерацій без best).
/// </para>
/// </summary>
public partial class Individual
{
    private const int MultiCliqueMaxC1 = 8;
    private const int MultiCliqueMaxPartners = 24;
    private const int MultiCliquePatterns = 4;
    private const int MultiCliqueCliqueMax = 10;
    private const double MultiCliqueOverlapMax = 0.75;

    /// <summary>Один переставлений клас: цільовий кандидат і кімната (індекс, -1 = без кімнати).</summary>
    private readonly record struct MultiCliquePlacement(int ClassIdx, int TimeK, int RoomR);

    /// <summary>Діагностичний трас (лише з unit-тестів): друкує кожну відмову оператора.</summary>
    internal static bool TraceMultiClique;

    private static void McTrace(string msg)
    {
        if (TraceMultiClique)
            Console.WriteLine("MC-TRACE: " + msg);
    }

    private static bool IsMultiCliqueTimeType(ItcPairType pt) =>
        pt is ItcPairType.SameDays or ItcPairType.SameTime or ItcPairType.SameStart or ItcPairType.SameWeeks;

    /// <summary>
    /// Головна точка входу OP:19. Повертає true, якщо стан робочого індивіда реально змінився
    /// (строгий виграш або дозволений нейтральний обмін).
    /// </summary>
    internal bool TryItcJepaMultiCliqueLns(int budgetMs, int maxUnion, int stagnation)
    {
        var eval = _itcEvaluator;
        if (eval == null)
            return false;
        // Лічильник рахує ВСІ входи в оператор (навіть якщо модель відмовить нижче):
        // інакше «calls=0» на lums неможливо відрізнити від «диспетчер не викликав OP:19».
        OnlineRuinJepa.NoteMultiCliqueCall();
        if (!eval.JointRooms)
        {
            McTrace("skip: joint rooms off");
            return false;
        }
        var p = Parameters;
        if (p == null || !OnlineRuinJepa.MultiCliqueEnabled)
        {
            McTrace($"skip: params/mode (p={(p != null)} enabled={OnlineRuinJepa.MultiCliqueEnabled})");
            return false;
        }
        var model = eval.Model;
        if (model.SoftCliqueCount == 0)
        {
            // Жодних soft-клік у моделі — оператор нема з чого будувати, і це не помилка.
            LogMultiCliqueDistribution(model, 0);
            McTrace("skip: no soft cliques");
            return false;
        }
        long tickStart = Stopwatch.GetTimestamp();
        var sw = Stopwatch.StartNew();
        try
        {
            if (!isInit)
                PreparePrivateGeneticCache();
            EnsureConflictIndexes();

            int before = currentEstimation == int.MinValue ? Estimate() : currentEstimation;
            var hotClasses = new List<(int ClassIdx, long Regret)>(128);
            var hotCliques = new List<(int CliqueIdx, long WCost)>(32);
            // Гарячість — це ЛИШЕ пріоритет, не гейт: взаємне блокування двох клік живе й
            // серед формально задоволених клік (0 violations), а на синтетичному фікстурі
            // unit-тесту hot=0 зовсім. Рання відмова тут робила оператор мертвим.
            eval.CollectLiveHotspots(hotClasses, hotCliques);

            // Гарячість — це лише пріоритет, а не фільтр: взаємне блокування двох клік
            // найчастіше живе серед клік, які зараз ФОРМАЛЬНО задоволені (0 violations), і
            // саме тому їх не бачить ні OP:14, ні CollectLiveHotspots (на tg-fal17 hot=2 із 14).
            var hotCost = new Dictionary<int, long>(hotCliques.Count);
            for (int i = 0; i < hotCliques.Count; i++)
                hotCost[hotCliques[i].CliqueIdx] = hotCliques[i].WCost;

            var fitting = new List<(int Gi, long Hot, long Pen)>(32);
            for (int g = 0; g < model.SoftCliqueCount; g++)
            {
                if (!IsMultiCliqueTimeType(model.SoftCliqueType[g]))
                    continue;
                int n = model.SoftCliqueClasses[g].Length;
                if (n < 2 || n > MultiCliqueCliqueMax)
                    continue;
                hotCost.TryGetValue(g, out long hc);
                fitting.Add((g, hc, model.SoftCliquePenalty[g]));
            }
            fitting.Sort((a, b) =>
            {
                int c = b.Hot.CompareTo(a.Hot);
                return c != 0 ? c : b.Pen.CompareTo(a.Pen);
            });

            McTrace($"model: cliques={model.SoftCliqueCount} fitting={fitting.Count} hot={hotCliques.Count}");

            var c1Pool = new List<int>(MultiCliqueMaxC1);
            var partners = new List<int>(MultiCliqueMaxPartners);
            for (int i = 0; i < fitting.Count; i++)
            {
                if (c1Pool.Count < MultiCliqueMaxC1)
                    c1Pool.Add(fitting[i].Gi);
                if (partners.Count < MultiCliqueMaxPartners)
                    partners.Add(fitting[i].Gi);
            }
            LogMultiCliqueDistribution(model, hotCliques.Count);
            OnlineRuinJepa.NoteMultiCliqueC1(c1Pool.Count);
            if (c1Pool.Count == 0 || partners.Count == 0)
                return false;

            var rng = ItcRng(p.RandomSeed);
            bool jepa = OnlineRuinJepa.MultiCliqueJepa;
            var union = new List<int>(maxUnion + 4);
            var c1 = new List<int>(MultiCliqueCliqueMax);
            var c2 = new List<int>(MultiCliqueCliqueMax);
            var pairs = new List<(int Partner, List<int> C1, List<int> C2, List<int> Union, ItcPairType Pt1, ItcPairType Pt2, OnlineRuinJepa.MultiCliqueScore Score)>(MultiCliqueMaxC1);

            for (int ci = 0; ci < c1Pool.Count; ci++)
            {
                if (sw.ElapsedMilliseconds >= budgetMs)
                    break;
                int gi = c1Pool[ci];
                c1.Clear();
                foreach (int cls in model.SoftCliqueClasses[gi])
                    c1.Add(cls);
                int partner = PickMultiCliquePartner(eval, model, gi, c1, partners, rng, jepa);
                if (partner < 0)
                {
                    McTrace($"no partner for clique {gi} (size {c1.Count})");
                    OnlineRuinJepa.NoteMultiCliqueNoPartner();
                    continue;
                }
                c2.Clear();
                foreach (int cls in model.SoftCliqueClasses[partner])
                    c2.Add(cls);
                if (!TryBuildMultiCliqueUnion(model, c1, c2, maxUnion, union))
                {
                    McTrace($"union reject c1={c1.Count} c2={c2.Count} cap={maxUnion}");
                    OnlineRuinJepa.NoteMultiCliqueUnionReject();
                    continue;
                }
                if (union.Count < 4)
                    continue;

                var score = default(OnlineRuinJepa.MultiCliqueScore);
                if (jepa &&
                    !OnlineRuinJepa.ScoreMultiCliqueUnion(
                        eval, model, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(union),
                        beta: 0.5, cooldown: 0.0, out score))
                    continue;

                var pt1 = model.SoftCliqueType[gi];
                var pt2 = model.SoftCliqueType[partner];
                pairs.Add((partner, new List<int>(c1), new List<int>(c2), new List<int>(union), pt1, pt2, score));
                if (jepa)
                    OnlineRuinJepa.NoteMultiCliqueJepaPick();
                else
                    OnlineRuinJepa.NoteMultiCliqueRandomPick();
            }
            if (pairs.Count == 0)
            {
                McTrace("no pairs built");
                return false;
            }

            // jepa: найвища P_feas · JEV − cooldown; random: порядок гарячості (моделі немає).
            if (jepa)
                pairs.Sort((a, b) => b.Score.Score.CompareTo(a.Score.Score));

            int attempts = jepa ? 2 : 1;
            for (int i = 0; i < pairs.Count && i < attempts; i++)
            {
                if (i > 0 && sw.ElapsedMilliseconds >= budgetMs)
                    break;
                var cand = pairs[i];
                if (TryApplyMultiClique(
                        eval, model, cand.C1, cand.C2, cand.Union, cand.Pt1, cand.Pt2, cand.Score,
                        before, stagnation, budgetMs, sw))
                    return true;
            }
            return false;
        }
        catch
        {
            // Оператор ніколи не має ламати пошук: будь-який виняток = «ходу не було».
            return false;
        }
        finally
        {
            OnlineRuinJepa.AddMultiCliqueTicks(Stopwatch.GetTimestamp() - tickStart);
        }
    }

    private static int _mcDistLogged;

    /// <summary>
    /// Одноразова діагностика «чому calls=N, а jointTried=0»: розподіл soft-клік за типом і
    /// розміром. Без неї порожній C1-пул неможливо відрізнити від «кліки завеликі».
    /// </summary>
    private void LogMultiCliqueDistribution(ItcProblemModel model, int hotCliques)
    {
        if (logger == null || Interlocked.Exchange(ref _mcDistLogged, 1) == 1)
            return;
        var sb = new System.Text.StringBuilder();
        sb.Append($"MC-CLIQUES: hot={hotCliques} total={model.SoftCliqueCount}");
        foreach (var pt in new[] { ItcPairType.SameDays, ItcPairType.SameTime, ItcPairType.SameStart, ItcPairType.SameWeeks, ItcPairType.SameRoom })
        {
            int n = 0, small = 0, min = int.MaxValue, max = 0;
            for (int g = 0; g < model.SoftCliqueCount; g++)
            {
                if (model.SoftCliqueType[g] != pt)
                    continue;
                int len = model.SoftCliqueClasses[g].Length;
                n++;
                if (len >= 2 && len <= MultiCliqueCliqueMax)
                    small++;
                if (len < min)
                    min = len;
                if (len > max)
                    max = len;
            }
            sb.Append($" {pt}=[n={n} fit={small} min={(n > 0 ? min : 0)} max={max}]");
        }
        logger.LogInformation(sb.ToString());
    }

    /// <summary>
    /// Партнер C2 для C1: "jepa" — максимум косинуса центроїдів плюс невеликий бонус за спільні
    /// кімнати (саме фізична конкуренція за аудиторії і є тим взаємним блокуванням, якого не
    /// бачить поодинокий OP:14); "random" — рівномірно випадковий неперетинний партнер.
    /// </summary>
    private int PickMultiCliquePartner(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        int primary,
        List<int> c1,
        List<int> partners,
        Random rng,
        bool jepa)
    {
        var primarySet = new HashSet<int>(c1);
        var candidates = new List<int>(8);
        for (int i = 0; i < partners.Count; i++)
        {
            int gi = partners[i];
            if (gi == primary)
                continue;
            var cs = model.SoftCliqueClasses[gi];
            int inter = 0;
            for (int j = 0; j < cs.Length; j++)
                if (primarySet.Contains(cs[j]))
                    inter++;
            int minLen = Math.Min(primarySet.Count, cs.Length);
            if (minLen <= 0 || (double)inter / minLen >= MultiCliqueOverlapMax)
                continue;
            candidates.Add(gi);
        }
        if (candidates.Count == 0)
            return -1;
        if (!jepa)
            return candidates[rng.Next(candidates.Count)];

        float bestAff = float.NegativeInfinity;
        int best = -1;
        for (int i = 0; i < candidates.Count; i++)
        {
            int gi = candidates[i];
            float aff = OnlineRuinJepa.CliqueAffinity(
                System.Runtime.InteropServices.CollectionsMarshal.AsSpan(c1),
                model.SoftCliqueClasses[gi]);
            aff += 0.15f * SharedRoomFraction(eval, model, c1, model.SoftCliqueClasses[gi]);
            if (aff > bestAff)
            {
                bestAff = aff;
                best = gi;
            }
        }
        return best;
    }

    /// <summary>Частка класів C1, чия поточна кімната входить у множину кімнат C2 (0..1).</summary>
    private static float SharedRoomFraction(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        List<int> c1,
        int[] c2)
    {
        if (c1.Count == 0 || c2.Length == 0)
            return 0f;
        var rooms = new HashSet<int>();
        for (int i = 0; i < c2.Length; i++)
        {
            int r = eval.GetChosenRoom(c2[i]);
            if (r >= 0)
                rooms.Add(r);
        }
        if (rooms.Count == 0)
            return 0f;
        int hits = 0;
        for (int i = 0; i < c1.Count; i++)
        {
            int r = eval.GetChosenRoom(c1[i]);
            if (r >= 0 && rooms.Contains(r))
                hits++;
        }
        return (float)hits / c1.Count;
    }

    /// <summary>
    /// U = C1 ∪ C2 + замикання по HardSync і HardSameRoom: обидві групи неподільні, бо
    /// переставити частину — це hard-порушення за побудовою. false, якщо U більший за стелю.
    /// </summary>
    private static bool TryBuildMultiCliqueUnion(
        ItcProblemModel model,
        List<int> c1,
        IReadOnlyList<int> c2,
        int maxUnion,
        List<int> union)
    {
        union.Clear();
        var seen = new HashSet<int>();
        for (int i = 0; i < c1.Count; i++)
            if (seen.Add(c1[i]))
                union.Add(c1[i]);
        for (int i = 0; i < c2.Count; i++)
            if (seen.Add(c2[i]))
                union.Add(c2[i]);
        for (int i = 0; i < union.Count; i++)
        {
            int ci = union[i];
            int sg = model.HardSyncGroup[ci];
            if (sg >= 0)
            {
                var members = model.HardSyncMembers[sg];
                for (int mi = 0; mi < members.Length; mi++)
                    if (seen.Add(members[mi]))
                        union.Add(members[mi]);
            }
            int rg = model.HardSameRoomGroup[ci];
            if (rg >= 0)
            {
                var members = model.HardSameRoomMembers[rg];
                for (int mi = 0; mi < members.Length; mi++)
                    if (seen.Add(members[mi]))
                        union.Add(members[mi]);
            }
            if (union.Count > maxUnion)
                return false;
        }
        return union.Count >= 2;
    }

    /// <summary>Топ патернів (days/time) кліки: за охопленням класів, далі за найдешевшою пеною.</summary>
    private static int CollectMultiCliquePatterns(
        ItcProblemModel model,
        List<int> classes,
        ItcPairType pt,
        List<LnsCliquePattern> output)
    {
        output.Clear();
        var reach = new Dictionary<LnsCliquePattern, (int Reach, long MinPen)>();
        var seen = new HashSet<LnsCliquePattern>();
        for (int i = 0; i < classes.Count; i++)
        {
            int ci = classes[i];
            seen.Clear();
            int lo = model.CandOff[ci];
            int hi = model.CandOff[ci + 1];
            for (int k = lo; k < hi; k++)
            {
                var pat = ExtractPattern(model, k, pt, null);
                if (!seen.Add(pat))
                    continue;
                reach.TryGetValue(pat, out var cur);
                reach[pat] = (cur.Reach + 1, cur.MinPen + model.CandPenalty[k]);
            }
        }
        if (reach.Count == 0)
            return 0;
        var ranked = new List<KeyValuePair<LnsCliquePattern, (int Reach, long MinPen)>>(reach);
        ranked.Sort((a, b) =>
        {
            int c = b.Value.Reach.CompareTo(a.Value.Reach);
            return c != 0 ? c : a.Value.MinPen.CompareTo(b.Value.MinPen);
        });
        for (int i = 0; i < ranked.Count && output.Count < MultiCliquePatterns; i++)
            output.Add(ranked[i].Key);
        return output.Count;
    }

    /// <summary>Скільки класів кліки реально мають кандидата в патерні (0 → патерн не пробуємо).</summary>
    private static int MultiCliquePatternCoverage(ItcProblemModel model, List<int> classes, ItcPairType pt, LnsCliquePattern pat)
    {
        int cover = 0;
        for (int i = 0; i < classes.Count; i++)
        {
            int ci = classes[i];
            int lo = model.CandOff[ci];
            int hi = model.CandOff[ci + 1];
            for (int k = lo; k < hi; k++)
            {
                if (ExtractPattern(model, k, pt, null) != pat)
                    continue;
                cover++;
                break;
            }
        }
        return cover;
    }

    /// <summary>
    /// Спільне зняття U і перевирівнювання обох клік у патерни (p1, p2). Перебирає до 16 пар у
    /// межах бюджету, тримає найкраще повне допустиме розміщення, при відмові відкочується
    /// точно (снапшот DTO + <c>CaptureClassStates</c>).
    /// </summary>
    private bool TryApplyMultiClique(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        List<int> c1,
        List<int> c2,
        List<int> union,
        ItcPairType pt1,
        ItcPairType pt2,
        in OnlineRuinJepa.MultiCliqueScore score,
        int before,
        int stagnation,
        int budgetMs,
        Stopwatch sw)
    {
        long hardBefore = eval.HardPenaltyTotal;
        long confBefore = eval.RoomConflicts;

        var trackers = new List<SlotTracker>(union.Count * 2);
        for (int i = 0; i < union.Count; i++)
        {
            var arr = eval.GetClassTrackers(union[i]);
            for (int j = 0; j < arr.Length; j++)
                if (arr[j].IsAssigned)
                    trackers.Add(arr[j]);
        }
        if (trackers.Count == 0)
            return false;

        var origRoom = new int[union.Count];
        for (int i = 0; i < union.Count; i++)
            origRoom[i] = eval.GetChosenRoom(union[i]);

        var slotSnap = CaptureTouchedSnapshot(trackers);
        var evalSnap = eval.CaptureClassStates(union);
        var unassigned = new (int ClassIdx, int TimeK, int RoomR)[union.Count];
        for (int i = 0; i < union.Count; i++)
            unassigned[i] = (union[i], -1, -1);

        bool keep = false;
        try
        {
            using var scanGuard = BeginScanVerifyGuard();

            var pats1 = new List<LnsCliquePattern>(MultiCliquePatterns);
            var pats2 = new List<LnsCliquePattern>(MultiCliquePatterns);
            if (CollectMultiCliquePatterns(model, c1, pt1, pats1) == 0)
                return false;
            if (c2.Count > 0 && CollectMultiCliquePatterns(model, c2, pt2, pats2) == 0)
                return false;

            var cur1 = MultiCliqueCurrentPattern(eval, model, c1, pt1);
            var cur2 = MultiCliqueCurrentPattern(eval, model, c2, pt2);
            McTrace($"apply: c1={c1.Count} c2={c2.Count} pt1={pt1} pt2={pt2} pats1={pats1.Count} pats2={pats2.Count}" +
                    $" cur1={(cur1.HasValue ? cur1.Value.ToString() : "none")} cur2={(cur2.HasValue ? cur2.Value.ToString() : "none")}");

            var ignore = new HashSet<int>(union);
            var chosen = new List<(int ClassIdx, int TimeK, int RoomR)>(union.Count);
            var pending = new Dictionary<int, int>(union.Count);
            var attempt = new List<MultiCliquePlacement>(union.Count);
            var extra = new List<MultiCliquePlacement>(union.Count);
            List<MultiCliquePlacement>? bestList = null;
            int bestAfter = int.MinValue;

            for (int i1 = 0; i1 < pats1.Count; i1++)
            {
                var q1 = pats1[i1];
                if (MultiCliquePatternCoverage(model, c1, pt1, q1) == 0)
                    continue;
                int inner = pats2.Count > 0 ? pats2.Count : 1;
                for (int i2 = 0; i2 < inner; i2++)
                {
                    if (sw.ElapsedMilliseconds >= budgetMs)
                        break;
                    var q2 = pats2.Count > 0 ? pats2[i2] : default;
                    if (pats2.Count > 0 && MultiCliquePatternCoverage(model, c2, pt2, q2) == 0)
                        continue;
                    if (cur1.HasValue && cur2.HasValue && cur1.Value == q1 && cur2.Value == q2)
                        continue;

                    OnlineRuinJepa.NoteMultiCliqueJoint();
                    ResetMultiCliqueAttempt(trackers, eval, unassigned, union, ignore, chosen, pending, attempt);
                    extra.Clear();

                    bool ok = PlaceMultiCliqueSet(eval, model, c1, pt1, q1, union, ignore, chosen, pending, origRoom, attempt, ignorePattern: false);
                    if (ok && c2.Count > 0)
                        ok = PlaceMultiCliqueSet(eval, model, c2, pt2, q2, union, ignore, chosen, pending, origRoom, attempt, ignorePattern: false);
                    if (ok)
                    {
                        // Замикання (HardSync / HardSameRoom, що не належать жодній кліці) —
                        // у найдешевше доступне місце без вимоги патерну.
                        for (int ui = 0; ui < union.Count && ok; ui++)
                        {
                            int ci = union[ui];
                            if (ContainsClass(attempt, ci))
                                continue;
                            ok = PlaceMultiCliqueSet(
                                eval, model, new List<int> { ci }, pt1, q1, union, ignore, chosen, pending,
                                origRoom, extra, ignorePattern: true);
                        }
                    }
                    if (ok)
                        attempt.AddRange(extra);
                    if (!ok || attempt.Count < 2)
                    {
                        McTrace($"place fail q1={q1} q2={q2} ok={ok} placed={attempt.Count}");
                        continue;
                    }

                    if (!WriteMultiCliqueAttempt(eval, model, attempt, confBefore))
                    {
                        eval.RestoreClassStatesExact(unassigned);
                        continue;
                    }
                    int after = eval.Estimate();
                    bool clean = eval.HardPenaltyTotal <= hardBefore && eval.RoomConflicts <= confBefore;
                    if (clean)
                    {
                        OnlineRuinJepa.NoteMultiCliqueFeasible();
                        OnlineRuinJepa.NoteMultiCliqueCleanDelta(after - before);
                    }
                    if (clean && after >= before && after > bestAfter)
                    {
                        bestAfter = after;
                        bestList = new List<MultiCliquePlacement>(attempt);
                    }
                    if (clean && after > before)
                        break;
                }
            }

            if (bestList == null)
            {
                McTrace("no clean improving placement");
                return false;
            }

            // Фінальна фіксація найкращого розміщення (свіжий стан: U знову знято).
            ResetMultiCliqueAttempt(trackers, eval, unassigned, union, ignore, chosen, pending, attempt);
            if (!WriteMultiCliqueAttempt(eval, model, bestList, confBefore))
                return false;
            int settled = eval.Estimate();
            if (eval.HardPenaltyTotal > hardBefore || eval.RoomConflicts > confBefore)
                return false;

            // Кімнати, які оселились у BFS-ремонті, пишемо через звичайний DTO-шлях.
            for (int i = 0; i < bestList.Count; i++)
            {
                int ci = bestList[i].ClassIdx;
                int r = eval.GetChosenRoom(ci);
                var dto = r >= 0 ? eval.GetRoomDto(r) : null;
                var arr = eval.GetClassTrackers(ci);
                for (int j = 0; j < arr.Length; j++)
                {
                    if (!arr[j].IsAssigned)
                        continue;
                    var dom = new DomainValue { Date = arr[j].ScheduleSlot.Date, PairNumber = arr[j].ScheduleSlot.PairNumber };
                    SetSlotUnAssigned(arr[j]);
                    arr[j].ScheduleSlot.Classroom = dto;
                    SetSlotAssignedGenetic(arr[j], dom);
                }
            }
            RepairRoomIndexEntries(trackers);

            bool strict = settled > before;
            bool neutral = !strict && settled == before && bestList.Count >= 4 && stagnation > 40;
            McTrace($"final: before={before} settled={settled} strict={strict} neutral={neutral} placed={bestList.Count}");
            if (!strict && !neutral)
                return false;

            currentEstimation = settled;
            keep = true;
            if (strict)
                OnlineRuinJepa.NoteMultiCliqueWin(settled - before);
            else
                OnlineRuinJepa.NoteMultiCliqueNeutral();
            OnlineRuinJepa.NoteMultiCliqueOutcome(
                eval, model,
                System.Runtime.InteropServices.CollectionsMarshal.AsSpan(union),
                score, feasible: true, accepted: true, before, settled);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (!keep)
            {
                RestoreTouchedSnapshotAndEval(trackers, slotSnap, evalSnap);
                RepairRoomIndexEntries(trackers);
                currentEstimation = before;
            }
        }
    }

    /// <summary>Знімає U повністю (DTO + evaluator) і готує чисті буфери для наступної спроби.</summary>
    private void ResetMultiCliqueAttempt(
        List<SlotTracker> trackers,
        ItcIncrementalEvaluator eval,
        (int ClassIdx, int TimeK, int RoomR)[] unassigned,
        List<int> union,
        HashSet<int> ignore,
        List<(int ClassIdx, int TimeK, int RoomR)> chosen,
        Dictionary<int, int> pending,
        List<MultiCliquePlacement> attempt)
    {
        for (int i = 0; i < trackers.Count; i++)
        {
            var t = trackers[i];
            if (t.IsAssigned)
                SetSlotUnAssigned(t);
        }
        eval.RestoreClassStatesExact(unassigned);
        ignore.Clear();
        for (int i = 0; i < union.Count; i++)
            ignore.Add(union[i]);
        chosen.Clear();
        pending.Clear();
        attempt.Clear();
    }

    /// <summary>
    /// Записує розміщення у двофазному порядку, як робить ruin: DTO-час без кімнати, стан — в
    /// evaluator, кімнати осідають через <c>ApplyClassStatesExact</c> + BFS-ремонт при потребі.
    /// </summary>
    private bool WriteMultiCliqueAttempt(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        List<MultiCliquePlacement> placements,
        long confBefore)
    {
        var states = new (int ClassIdx, int TimeK, int RoomR)[placements.Count];
        var domains = Array.Empty<DomainValue>();
        for (int si = 0; si < placements.Count; si++)
        {
            var pl = placements[si];
            states[si] = (pl.ClassIdx, pl.TimeK, pl.RoomR);
            var arr = eval.GetClassTrackers(pl.ClassIdx);
            if (domains.Length < arr.Length)
                domains = new DomainValue[arr.Length];
            if (!model.TryGetCandidateDomains(pl.TimeK, domains))
                return false;
            for (int j = 0; j < arr.Length; j++)
            {
                arr[j].ScheduleSlot.Classroom = null;
                SetSlotAssignedGenetic(arr[j], domains[j]);
            }
        }
        eval.ApplyClassStatesExact(states);
        if (eval.RoomConflicts > confBefore)
            eval.RunRoomConflictRepairBfs(maxDepth: 5, maxPasses: 64);
        return true;
    }

    private static bool ContainsClass(List<MultiCliquePlacement> placements, int ci)
    {
        for (int i = 0; i < placements.Count; i++)
            if (placements[i].ClassIdx == ci)
                return true;
        return false;
    }

    /// <summary>Розміщує всі класи набору в патерн, поважаючи HardSync (спільна пара) і HardSameRoom.</summary>
    private bool PlaceMultiCliqueSet(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        List<int> classes,
        ItcPairType pt,
        LnsCliquePattern pat,
        List<int> union,
        HashSet<int> ignore,
        List<(int ClassIdx, int TimeK, int RoomR)> chosen,
        Dictionary<int, int> pending,
        int[] origRoom,
        List<MultiCliquePlacement> output,
        bool ignorePattern)
    {
        var unitSeen = new HashSet<int>();
        for (int i = 0; i < classes.Count; i++)
        {
            int ci = classes[i];
            int sg = model.HardSyncGroup[ci];
            int unitKey = sg >= 0 ? sg : -(ci + 1);
            if (!unitSeen.Add(unitKey))
                continue;
            var unit = sg >= 0 ? model.HardSyncMembers[sg] : new[] { ci };
            McTrace($"  place unit [{string.Join(",", unit)}] pat={pat} pt={pt} ignorePattern={ignorePattern}");
            int baseCount = chosen.Count;
            if (!TryPlaceMultiCliqueUnit(eval, model, unit, pt, pat, union, ignore, chosen, pending, origRoom, ignorePattern))
                return false;
            for (int j = baseCount; j < chosen.Count; j++)
                output.Add(new MultiCliquePlacement(chosen[j].ClassIdx, chosen[j].TimeK, chosen[j].RoomR));
        }
        return true;
    }

    private bool TryPlaceMultiCliqueUnit(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        int[] unit,
        ItcPairType pt,
        LnsCliquePattern pat,
        List<int> union,
        HashSet<int> ignore,
        List<(int ClassIdx, int TimeK, int RoomR)> chosen,
        Dictionary<int, int> pending,
        int[] origRoom,
        bool ignorePattern)
    {
        int anchor = unit[0];
        for (int i = 0; i < unit.Length; i++)
            ignore.Remove(unit[i]);

        int bestK = -1;
        var bestAnchorDom = default(DomainValue);
        var bestRooms = new int[unit.Length];
        long bestPen = long.MaxValue;
        int lo = model.CandOff[anchor];
        int hi = model.CandOff[anchor + 1];
        var anchorDomBuf = new DomainValue[Math.Max(1, model.ExpectedMeetings[anchor])];
        for (int k = lo; k < hi; k++)
        {
            // Кандидати беремо прямо з моделі: AvailableDomains трекера — це живий,
            // вже відфільтрований набір, і після зняття U в класу лишається лише один
            // домен (саме тому перша версія бачила «no candidate» на кожній парі).
            if (model.CandAllRoomsBlocked[k])
                continue;
            if (!ignorePattern && ExtractPattern(model, k, pt, null) != pat)
                continue;
            long pen = (long)model.CandPenalty[k] * model.WeightTime;
            if (pen >= bestPen)
                continue;

            if (!model.TryGetCandidateDomains(k, anchorDomBuf))
                continue;
            var anchorDom = anchorDomBuf[0];
            var ks = new int[unit.Length];
            ks[0] = k;
            bool fits = true;
            for (int i = 1; i < unit.Length; i++)
            {
                ks[i] = model.FindCandidateForFirstDomain(unit[i], anchorDom.Date, anchorDom.PairNumber);
                if (ks[i] < 0 || (!ignorePattern && ExtractPattern(model, ks[i], pt, null) != pat))
                {
                    fits = false;
                    break;
                }
            }
            if (!fits)
                continue;

            bool hardOk = true;
            for (int i = 0; i < unit.Length; i++)
            {
                if (!eval.AreHardTimePairsSatisfied(unit[i], ks[i], ignore, pending))
                {
                    McTrace($"  unit[{anchor}] k={k}: hard pair blocks class {unit[i]}");
                    hardOk = false;
                    break;
                }
            }
            if (!hardOk)
                continue;

            var rooms = new int[unit.Length];
            bool roomOk = true;
            var groupRooms = new Dictionary<int, int>();
            for (int i = 0; i < unit.Length; i++)
            {
                int ci = unit[i];
                if (!model.HasRoom[ci])
                {
                    rooms[i] = -1;
                    continue;
                }
                int rg = model.HardSameRoomGroup[ci];
                if (rg >= 0 && groupRooms.TryGetValue(rg, out int forced))
                {
                    rooms[i] = forced;
                    continue;
                }
                int oi = IndexOfClass(union, ci);
                int prefer = oi >= 0 ? origRoom[oi] : -1;
                int pick = -1;
                if (prefer >= 0 &&
                    Array.IndexOf(model.CandAllowedRooms[ks[i]], prefer) >= 0 &&
                    eval.IsRoomFreeIgnoring(ci, ks[i], prefer, ignore) &&
                    !Clashes(model, ks[i], prefer, chosen))
                {
                    pick = prefer;
                }
                else
                {
                    var allowed = model.CandAllowedRooms[ks[i]];
                    for (int ri = 0; ri < allowed.Length; ri++)
                    {
                        int r = allowed[ri];
                        if (!eval.IsRoomFreeIgnoring(ci, ks[i], r, ignore))
                            continue;
                        if (Clashes(model, ks[i], r, chosen))
                            continue;
                        pick = r;
                        break;
                    }
                }
                if (pick < 0)
                {
                    McTrace($"  unit[{anchor}] k={k}: no free room for class {ci}");
                    roomOk = false;
                    break;
                }
                rooms[i] = pick;
                if (rg >= 0)
                    groupRooms[rg] = pick;
            }
            if (!roomOk)
                continue;

            bestPen = pen;
            bestK = k;
            bestAnchorDom = anchorDom;
            Array.Copy(rooms, bestRooms, rooms.Length);
        }

        if (bestK < 0)
        {
            McTrace($"  unit[{anchor}]: no candidate for pat={pat}");
            for (int i = 0; i < unit.Length; i++)
                ignore.Add(unit[i]);
            return false;
        }

        // HardSync: усі члени юніта — на ту саму пару (перевірено через pending).
        for (int i = 0; i < unit.Length; i++)
        {
            int unitK = i == 0
                ? bestK
                : model.FindCandidateForFirstDomain(unit[i], bestAnchorDom.Date, bestAnchorDom.PairNumber);
            if (unitK < 0)
                return false;
            chosen.Add((unit[i], unitK, bestRooms[i]));
            pending[unit[i]] = unitK;
        }
        return true;
    }

    private static int IndexOfClass(List<int> list, int ci)
    {
        for (int i = 0; i < list.Count; i++)
            if (list[i] == ci)
                return i;
        return -1;
    }

    /// <summary>Поточний патерн більшості класів кліки (щоб не пробувати пару, яка нічого не змінює).</summary>
    private static LnsCliquePattern? MultiCliqueCurrentPattern(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        List<int> classes,
        ItcPairType pt)
    {
        if (classes.Count == 0)
            return null;
        var counts = new Dictionary<LnsCliquePattern, int>();
        for (int i = 0; i < classes.Count; i++)
        {
            int k = eval.GetChosenTime(classes[i]);
            if (k < 0)
                continue;
            var pat = ExtractPattern(model, k, pt, null);
            counts.TryGetValue(pat, out int c);
            counts[pat] = c + 1;
        }
        if (counts.Count == 0)
            return null;
        LnsCliquePattern best = default;
        int bestCount = -1;
        foreach (var kv in counts)
            if (kv.Value > bestCount)
            {
                bestCount = kv.Value;
                best = kv.Key;
            }
        return best;
    }
}
