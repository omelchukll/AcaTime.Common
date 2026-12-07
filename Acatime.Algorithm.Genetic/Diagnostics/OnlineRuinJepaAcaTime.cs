using System;
using System.Collections.Generic;
using AcaTime.Algorithm.Genetic.Models;

namespace AcaTime.Algorithm.Genetic.Diagnostics;

/// <summary>
/// Фаза 1B, крок 2: той самий онлайн OnlineRuinJepa, але для довільного AcaTime-розкладу
/// (OP:13 <c>TryClusterRuinRepair</c>) — без жодної прив'язки до <c>ItcMetaFile</c>.
/// <para>
/// В ITC «клас» — це одна серія, і весь індексний простір моделі будується з
/// <c>ItcProblemModel</c>. В AcaTime такої моделі немає, тому серії індексуються щільно за
/// <c>GroupSubject.Id</c> (перший трекер серії), а 6 статичних ознак серії описують те, що
/// визначає її рухливість: вільний час, кількість паралельних занять, тиск викладача й групи,
/// наявність кімнати та історію відмов.
/// </para>
/// <para>
/// Пари витіснень (moved → evicted) дають OP:11/OP:12 (через єдину воронку
/// <c>TryExecuteEvictChainMoveInPlace</c>) і OP:13 (якір → член кластера). Оцінка кластера,
/// cooldown, авто-скіп за <c>P_feas</c> і авто-тротлінг за <c>P_useful</c> — ті самі
/// компоненти, що й в ITC (<see cref="OnlineBasinJevModel"/>, <see cref="RuinUsefulnessThrottle"/>).
/// </para>
/// Дефолт <c>AcaTimeJepaRuinEnabled=false</c> → нульовий вплив на існуючі прогони.
/// </summary>
internal static class OnlineRuinJepaAcaTime
{
    private const int Dim = OnlineBasinJevModel.Dim;
    private const int RingCap = 64;
    private const int WarmupPairs = 128;
    private const int MaxCandidates = 16;
    private const int MinCandidates = 12;
    private const int HotStateSeries = 16;
    private const double EpsilonExplore = 0.10;
    private const float CooldownStep = 0.25f;
    private const float CooldownDecay = 0.85f;
    private const int AutoSkipMinUpdates = 20;

    private static readonly object _lock = new();
    private static AlgorithmParams? _params;
    private static OnlineJepaCouplingModel? _coupling;
    private static OnlineBasinJevModel? _basin;
    private static RuinUsefulnessThrottle? _throttle;
    private static bool _autoThrottle;

    // Щільний індекс серій: gsId ↔ idx. Будується один раз на прогін з FirstTrackers.
    private static long[] _gsOf = Array.Empty<long>();
    private static readonly Dictionary<long, int> _idxOf = new();
    private static float[] _cooldown = Array.Empty<float>();

    private static readonly (int Moved, int Evicted)[] _ring = new (int, int)[RingCap];
    private static int _ringCount;
    private static int _ringHead;

    private static readonly float[] _zS = new float[Dim];
    private static readonly float[] _zCluster = new float[Dim];
    private static readonly float[] _zAfter = new float[Dim];

    private static long _pairs, _batches, _scored, _skipped, _exec, _reinsertOk, _accept, _strict, _updates;
    // Діагностика 2C: чому пари не доходять до coupling-моделі.
    private static long _dropNotEnabled, _dropSameGs, _dropNotInit, _dropUnknown;
    private static long _initCalls, _initOk;
    // Фаза 2A: скільки разів переміг структурний кластер (сімейства BuildRuinCluster) і скільки —
    // латентний kNN. Саме це показує, чи модель сама знаходить баланс між ними на різних знімках.
    private static long _pickedStruct, _pickedJepa;
    // Ковзна шкала |delta| для нормалізації цілі dE-голови. Статична формула
    // OnlineBasinJevModel.NormalizeDeltaEst розрахована на ITC (cost = 1e6 - est): на
    // факультетському знімку зі score ≈ 1.6M вона дає scale = max(100, 0.01*(1e6-1.6M)) = 100,
    // тобто будь-який крок у тисячі оцінок насичується в +2 і голова нічого не вчить.
    private static double _deltaScale;
    private const double DeltaScaleAlpha = 0.10;
    // Власний годинник ітерацій: у AcaTime OP:13 викликається з PopulationClusterRuinRepair,
    // куди номер ітерації не прокидається, тому тротлінг бере останнє значення з
    // NoteIteration(i, best) — той самий хук, що закриває вікна P_useful.
    private static int _lastIteration;
    private static double _pFeasSum;
    private static long _modelTicks;

    internal struct Proposal
    {
        public int[] Cluster;
        public float[] ZBefore;
        public float PFeas;
        public double Score;
        public int Anchor;
        public bool Valid;
        public bool Skipped;
        public bool Throttled;
        /// <summary>Кластер прийшов із структурного сімейства BuildRuinCluster, а не з латентного kNN.</summary>
        public bool Structural;
    }

    // Універсальний режим 2B вмикає гібридний OP:13 сам (arm 4 мета-солвера на AcaTime).
    internal static bool Enabled => _params != null &&
        (_params.AcaTimeJepaRuinEnabled || _params.JevJepaMetaEnabled);

    internal static bool Initialized => _coupling != null;

    internal static bool Warm => Enabled && _pairs >= WarmupPairs;

    /// <summary>
    /// 2C: модель переобрала латентні кластери понад 2:1 — на знімку A вони стабільно гірші за
    /// структурні (2A: jepa_op13 −2.8 % проти rand_op13 +3.7 %), тож структурні кандидати
    /// дублюються у пулі й argmax повертається до балансу без нових кодових шляхів.
    /// </summary>
    internal static bool JepaLatentOverweight => _pickedJepa >= 2 * _pickedStruct + 6;

    internal static long Updates
    {
        get { lock (_lock) return _updates; }
    }

    /// <summary>Скільки разів модель оцінювала набір кандидат-кластерів (для тестів і діагностики).</summary>
    internal static long ScoredCount
    {
        get { lock (_lock) return _scored; }
    }

    /// <summary>Скільки разів вибір кластера реально виконався (NoteExec).</summary>
    internal static long ExecCount
    {
        get { lock (_lock) return _exec; }
    }

    internal static void Reset(AlgorithmParams p)
    {
        lock (_lock)
        {
            _params = p;
            _coupling = null;
            _basin = null;
            _gsOf = Array.Empty<long>();
            _idxOf.Clear();
            _cooldown = Array.Empty<float>();
            _ringCount = 0;
            _ringHead = 0;
            _pairs = _batches = _scored = _skipped = _exec = _reinsertOk = _accept = _strict = _updates = 0;
            _dropNotEnabled = _dropSameGs = _dropNotInit = _dropUnknown = 0;
            _initCalls = _initOk = 0;
            _pickedStruct = _pickedJepa = 0;
            _deltaScale = 0;
            _lastIteration = 0;
            _pFeasSum = 0;
            _modelTicks = 0;
            _throttle = new RuinUsefulnessThrottle();
            _autoThrottle = p.AcaTimeJepaRuinAutoThrottle;
        }
    }

    /// <summary>
    /// Ініціалізація на довільному розкладі: <paramref name="gsIds"/> — GroupSubject.Id кожної
    /// серії у порядку щільної індексації, <paramref name="features"/> — 6 нормованих ознак на
    /// серію (обчислюються в <c>Individual</c>, бо тільки він бачить трекери й топологію).
    /// </summary>
    internal static void EnsureInit(long[] gsIds, float[] features, int feat)
    {
        lock (_lock)
        {
            _initCalls++;
            if (_coupling != null || _params == null ||
                (!_params.AcaTimeJepaRuinEnabled && !_params.JevJepaMetaEnabled))
                return;
            int n = gsIds.Length;
            if (n == 0 || features.Length < n * feat)
                return;
            var copy = new float[features.Length];
            Array.Copy(features, copy, features.Length);
            // Нормалізація по стовпцях: ознаки різних серій мають бути в одному масштабі.
            for (int k = 0; k < feat; k++)
            {
                float mx = 1e-6f;
                for (int ci = 0; ci < n; ci++)
                    mx = Math.Max(mx, copy[ci * feat + k]);
                for (int ci = 0; ci < n; ci++)
                    copy[ci * feat + k] /= mx;
            }
            _gsOf = new long[n];
            for (int i = 0; i < n; i++)
            {
                _gsOf[i] = gsIds[i];
                _idxOf[gsIds[i]] = i;
            }
            _coupling = new OnlineJepaCouplingModel(n, copy, feat, dim: Dim, seed: 20260901);
            _basin = new OnlineBasinJevModel();
            _cooldown = new float[n];
            _initOk++;
        }
    }

    internal static int IndexOf(long gsId)
    {
        lock (_lock)
            return _idxOf.TryGetValue(gsId, out var idx) ? idx : -1;
    }

    /// <summary>GroupSubject.Id серії за щільним індексом (0 = індекс поза межами).</summary>
    internal static long SeriesIdAt(int idx)
    {
        lock (_lock)
            return idx >= 0 && idx < _gsOf.Length ? _gsOf[idx] : 0L;
    }

    /// <summary>
    /// Реальна пара витіснення (moved → evicted). Кожні 64 пари — один InfoNCE-батч.
    /// Накладні: два lookup + запис у кільце; невідомі серії просто ігноруються.
    /// </summary>
    internal static void RecordPair(long movedGsId, long evictedGsId)
    {
        if (!Enabled) { _dropNotEnabled++; return; }
        if (movedGsId == evictedGsId) { _dropSameGs++; return; }
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        lock (_lock)
        {
            if (_coupling == null) { _dropNotInit++; return; }
            if (!_idxOf.TryGetValue(movedGsId, out int m) || !_idxOf.TryGetValue(evictedGsId, out int e) || m == e)
            { _dropUnknown++; return; }
            _ring[_ringHead] = (m, e);
            _ringHead = (_ringHead + 1) % RingCap;
            if (_ringCount < RingCap) _ringCount++;
            _pairs++;
            if (_ringCount == RingCap)
            {
                Span<(int, int, float)> batch = stackalloc (int, int, float)[RingCap];
                for (int i = 0; i < RingCap; i++)
                {
                    var (mm, ee) = _ring[i];
                    batch[i] = (mm, ee, 1f);
                }
                _coupling.RecordCouplingBatch(batch);
                _batches++;
                _ringCount = 0;
                _ringHead = 0;
            }
            _modelTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        }
    }

    /// <summary>
    /// Вибрати кластер для OP:13: 12–16 гарячих якорів, латентний kNN по пулу рухливих серій,
    /// оцінка <c>P_feas * JEV − cooldown</c>. Повертає пропозицію в індексах серій.
    /// </summary>
    internal static Proposal SelectCluster(
        IReadOnlyList<(int SeriesIdx, long Regret)> hot,
        ReadOnlySpan<int> pool,
        int cap,
        Random rng,
        int iteration = int.MinValue,
        IReadOnlyList<int[]>? structural = null,
        int maxCandidates = 0)
    {
        var result = new Proposal();
        if (!Enabled || hot.Count == 0)
            return result;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        lock (_lock)
        {
            if (_coupling == null || _basin == null)
                return result;
            if (iteration == int.MinValue)
                iteration = _lastIteration;
            if (_autoThrottle && _throttle != null)
            {
                if (!_throttle.ShouldCall(iteration))
                {
                    _throttle.NoteThrottled();
                    result.Throttled = true;
                    return result;
                }
                _throttle.NoteCall(iteration);
            }

            for (int i = 0; i < _cooldown.Length; i++)
                _cooldown[i] *= CooldownDecay;

            int stateCount = Math.Min(hot.Count, HotStateSeries);
            var hotForState = new List<(int ClassIdx, long Regret)>(stateCount);
            for (int i = 0; i < stateCount; i++)
                hotForState.Add((hot[i].SeriesIdx, hot[i].Regret));
            _basin.ComputeConflictState(_coupling, hotForState, _zS);

            int nCand = Math.Min(Math.Max(MinCandidates, 0), Math.Max(1, Math.Min(MaxCandidates, hot.Count)));
            // 2C-fix2: у мета-блоці AcaTime Arm 1 мусить вкладатись у 25 мс, тому генерацію
            // латентних кандидатів можна урізати (4 замість 12–16) без зміни логіки вибору.
            if (maxCandidates > 0 && nCand > maxCandidates)
                nCand = Math.Max(1, maxCandidates);
            int start = rng.Next(Math.Max(1, hot.Count));
            double beta = _params!.ItcJepaRuinBeta;

            int[]? bestCluster = null;
            int bestAnchor = -1;
            double bestScore = double.NegativeInfinity;
            float bestPFeas = 0f;
            float maxPFeas = 0f;
            bool bestStructural = false;
            var buf = new int[Math.Max(4, cap * 4)];
            var cluster = new List<int>(Math.Max(4, cap * 4));
            var seen = new HashSet<int>();

            // Оцінка одного кандидата. Головний сигнал при avgPFeas ≈ 0.99 — це не допустимість, а
            // передбачене покращення dE_hat + beta * Novelty, тож структурні й латентні кластери
            // конкурують на одній шкалі, і модель сама обирає тип.
            void Consider(ReadOnlySpan<int> cand, int anchor, bool structural)
            {
                if (cand.Length < 2)
                    return;
                _basin.ComputeClusterEmbedding(_coupling, cand, _zCluster);
                double score = _basin.ScoreRuinCluster(_zS, _zCluster, beta, _cooldown[anchor], out float pFeas);
                if (pFeas > maxPFeas) maxPFeas = pFeas;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestPFeas = pFeas;
                    bestAnchor = anchor;
                    bestCluster = cand.ToArray();
                    bestStructural = structural;
                }
            }

            // 1) Структурні кандидати (6): domain-blockers, same-day hub, shared-resource BFS,
            //    discipline cohort — сімейства, якими OP:13 жив до JEPA і які дали +3.7 % на знімку A.
            if (structural != null)
            {
                for (int i = 0; i < structural.Count; i++)
                {
                    var cand = structural[i];
                    if (cand == null || cand.Length < 2)
                        continue;
                    Consider(cand, cand[0], structural: true);
                }
            }

            // 2) Латентні kNN-кластери навколо гарячих якорів.
            for (int c = 0; c < nCand; c++)
            {
                int anchor = hot[(start + c * Math.Max(1, hot.Count / nCand)) % hot.Count].SeriesIdx;
                cluster.Clear();
                seen.Clear();
                int cnt = _coupling.GetLatentKnnCluster(anchor, cap, pool, buf);
                for (int i = 0; i < cnt && cluster.Count < cap; i++)
                    if (seen.Add(buf[i])) cluster.Add(buf[i]);
                if (seen.Add(anchor) && cluster.Count < cap) cluster.Add(anchor);
                Consider(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(cluster), anchor, structural: false);
            }

            if (bestCluster == null || bestAnchor < 0)
                return result;

            _scored++;
            if (_updates >= AutoSkipMinUpdates &&
                maxPFeas < _params!.ItcJepaRuinSkipThreshold &&
                rng.NextDouble() >= EpsilonExplore)
            {
                _skipped++;
                _cooldown[bestAnchor] += CooldownStep;
                result.Skipped = true;
                result.Anchor = bestAnchor;
                _modelTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
                return result;
            }

            result.Cluster = bestCluster;
            result.Anchor = bestAnchor;
            result.PFeas = bestPFeas;
            result.Score = bestScore;
            result.Structural = bestStructural;
            if (bestStructural) _pickedStruct++;
            else _pickedJepa++;
            result.ZBefore = new float[Dim];
            Array.Copy(_zS, result.ZBefore, Dim);
            result.Valid = true;
            _pFeasSum += bestPFeas;
            _modelTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
            return result;
        }
    }

    /// <summary>
    /// Фініш спроби OP:13: P_feas вчиться на (кластер, чи вдалась перевставка), JEPA + value
    /// голови — на (Z_before, deltaEst, Z_after), прийнятий хід відкриває вікно P_useful.
    /// </summary>
    internal static void OnOutcome(
        in Proposal proposal,
        IReadOnlyList<(int SeriesIdx, long Regret)> hotAfter,
        bool reinsertOk,
        bool accepted,
        int beforeEst,
        int afterEst,
        int iteration = 0)
    {
        if (!Enabled || !proposal.Valid)
            return;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        lock (_lock)
        {
            if (_coupling == null || _basin == null || proposal.ZBefore == null || proposal.Cluster == null)
                return;
            int stateCount = Math.Min(hotAfter.Count, HotStateSeries);
            var hotForState = new List<(int ClassIdx, long Regret)>(stateCount);
            for (int i = 0; i < stateCount; i++)
                hotForState.Add((hotAfter[i].SeriesIdx, hotAfter[i].Regret));
            _basin.ComputeConflictState(_coupling, hotForState, _zAfter);
            _basin.ComputeClusterEmbedding(_coupling, proposal.Cluster, _zCluster);
            double delta = NormalizeDelta(afterEst - beforeEst);
            _basin.UpdateRuinOutcome(proposal.ZBefore, _zCluster, _zAfter, reinsertOk, delta);
            _updates++;
            if (reinsertOk) _reinsertOk++;
            if (accepted) _accept++;
            if (afterEst > beforeEst) _strict++;
            if (!reinsertOk)
                _cooldown[proposal.Anchor] += CooldownStep;
            if (accepted && _autoThrottle && _throttle != null)
                _throttle.OnAcceptedRuin(iteration, immediateStrictWin: afterEst > beforeEst);
            _modelTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        }
    }

    internal static void NoteExec() => Interlocked.Increment(ref _exec);

    /// <summary>
    /// Нормалізація цілі dE-голови для довільного масштабу оцінки (AcaTime score — 230k на одному
    /// знімку і 1.6M на іншому; кроки теж різні). Ділимо на ковзну EMA |delta|, а не на сталу від
    /// 1e6: інакше на великому знімку все насичується в ±2 і голова не вчиться.
    /// </summary>
    internal static double NormalizeDelta(double delta)
    {
        double a = Math.Abs(delta);
        if (_deltaScale <= 0.0)
            _deltaScale = Math.Max(100.0, a);
        else
            _deltaScale = _deltaScale * (1.0 - DeltaScaleAlpha) + a * DeltaScaleAlpha;
        double norm = delta / Math.Max(100.0, _deltaScale);
        return Math.Clamp(norm, -2.0, 2.0);
    }

    internal static double DeltaScaleForTests => _deltaScale;

    internal static long PickedStructCount { get { lock (_lock) return _pickedStruct; } }

    internal static long PickedJepaCount { get { lock (_lock) return _pickedJepa; } }

    /// <summary>Щоітераційне спостереження для P_useful (no-op, коли режим вимкнений).</summary>
    internal static void NoteIteration(int iteration, long bestEstimate)
    {
        _lastIteration = iteration;
        if (!_autoThrottle) return;
        var th = _throttle;
        if (th == null) return;
        th.NoteIteration(iteration, bestEstimate);
    }

    internal static string Telemetry()
    {
        lock (_lock)
        {
            double ms = _modelTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            double avgP = _scored > 0 ? _pFeasSum / _scored : 0;
            string throttle = _autoThrottle && _throttle != null ? " " + _throttle.Telemetry() : string.Empty;
            return $"pairs={_pairs} batches={_batches} scored={_scored} skipped={_skipped}" +
                   $" exec={_exec} updates={_updates} pickedStruct={_pickedStruct} pickedJepa={_pickedJepa}" +
                   $" deltaScale={_deltaScale:F0}" +
                   $" reinsertOk={_reinsertOk} accept={_accept} strict={_strict}" +
                   $" avgPFeas={avgP:F3} ms={ms:F0}" +
                   $" drop=[{_dropNotEnabled},{_dropSameGs},{_dropNotInit},{_dropUnknown}]" +
                   $" init=[{_initCalls},{_initOk}]" + throttle;
        }
    }
}
