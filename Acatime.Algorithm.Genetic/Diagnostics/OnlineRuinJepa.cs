using AcaTime.Algorithm.Genetic.Models;
using AcaTime.Algorithm.Genetic.Services.CheapEval;

namespace AcaTime.Algorithm.Genetic.Diagnostics;

/// <summary>
/// Фаза 1A: онлайн JEV-JEPA для Cluster Ruin-and-Recreate.
/// <para>
/// Дві речі, яких не було в random ruin: (1) кластер обирається не випадковим якорем, а
/// оцінкою <c>P_feas * JEV</c> по 12–16 гарячих якорях — на lums 58 % спроб помирають саме
/// на перевставці, тож множник допустимості важливіший за саму оцінку покращення;
/// (2) латентний простір <see cref="OnlineJepaCouplingModel"/> годується реальними парами
/// витіснень (moved→evicted) і парами обміну OP:15 (A↔B), а не статичними ознаками.
/// </para>
/// Весь стан під lock (пари приходять із різних лінійок), гарячий шлях — без алокацій,
/// крім одного int[cap] на пропозицію. Дефолт <c>ItcJepaRuinEnabled=false</c> → нульовий вплив.
/// </summary>
internal static class OnlineRuinJepa
{
    private const int Dim = OnlineBasinJevModel.Dim;
    private const int RingCap = 64;
    // 256 пар — це ~35 с на lums (виміряно 146 пар за 20 с), тобто половина 60-секундного
    // прогону. 128 (два InfoNCE-батчі по 64) уже дають осмислені ембеддинги, тому гріємось
    // раніше і встигаємо реально попрацювати в межах бюджету.
    private const int WarmupPairs = 128;
    private const int MaxCandidates = 16;
    private const int MinCandidates = 12;
    private const int HotStateClasses = 16;
    private const double EpsilonExplore = 0.10;
    private const float CooldownStep = 0.25f;
    private const float CooldownDecay = 0.85f;
    private const int AutoSkipMinUpdates = 20;

    private static readonly object _lock = new();
    private static AlgorithmParams? _params;
    private static ItcProblemModel? _model;
    private static OnlineJepaCouplingModel? _coupling;
    private static OnlineBasinJevModel? _basin;

    // Фаза 1B: P_useful. P_feas лишається для ранжування кластерів, а частоту викликів
    // регулює окремий сигнал «чи дав ruin щось корисне у вікні W ітерацій».
    private static RuinUsefulnessThrottle? _throttle;

    private static readonly (int Moved, int Evicted)[] _ring = new (int, int)[RingCap];
    private static int _ringCount;
    private static int _ringHead;

    // Cooldown на якір кластера: якір, чия перевставка щойно провалилась, не має
    // вигравати наступні 3–5 викликів лише через високий JEV.
    private static float[] _cooldown = Array.Empty<float>();

    private static readonly float[] _zS = new float[Dim];
    private static readonly float[] _zCluster = new float[Dim];
    private static readonly float[] _zAfter = new float[Dim];

    // телеметрія
    private static long _pairs, _batches, _scored, _skipped, _exec, _reinsertOk, _accept, _strict, _updates, _mode3;
        // Діагностика: чому RecordPair нічого не записав (мета-режим 2B показав pairs=0).
        private static long _dropNotEnabled, _dropNullModel, _dropSame, _dupPairs;
        // Розбивка по джерелах пар: 1 = evict-chain, 2 = ruin-перевставка, 3 = OP:15 обмін.
        private static readonly long[] _pairSite = new long[4];
        private static readonly long[] _dropSameSite = new long[4];
        private static readonly long[] _dropNeg = new long[4];
    private static double _pFeasSum;
    private static long _swTicks;
    private static bool _autoThrottle;
    // Номер ітерації з NoteIteration(i, best) — потрібен OP:14 Mode 3, куди номер ітерації
    // не прокидається, але який теж руйнує кластер і має підкорятись тому самому тротлінгу.
    private static int _lastIteration;
    // Реальна вартість моделі (а не «час від Reset»): тіки, проведені всередині lock-ів
    // SelectCluster / OnRuinOutcome / NoteMode3Outcome / RecordPair.
    private static long _modelTicks;

    /// <summary>Пропозиція кластера: сам кластер, Z_before на момент оцінки, оцінка й якір.</summary>
    internal struct Proposal
    {
        public int[] Cluster;
        public float[] ZBefore;
        public float PFeas;
        public double Score;
        public int Anchor;
        public bool Valid;
        public bool Skipped;
        /// <summary>Виклик пропущено тротлінгом P_useful (не помилка, не авто-скіп за P_feas).</summary>
        public bool Throttled;
    }

    // Універсальний режим 2B вмикає латентну ручку сам: на ITC це arm 3 мета-солвера.
    // OP:19 (multi-clique LNS) читає той самий латентний простір, тож пари витіснень
    // з OP:11/OP:12/OP:14 мусять писатись і в режимі ItcMultiCliqueMode="jepa".
    internal static bool Enabled => _params != null &&
        (_params.ItcJepaRuinEnabled || _params.JevJepaMetaEnabled || MultiCliqueEnabled);

    /// <summary>OP:19 увімкнено ("random" або "jepa"); дефолт "none" → мертвий код.</summary>
    internal static bool MultiCliqueEnabled => _params != null &&
        (_params.ItcMultiCliqueMode == "jepa" || _params.ItcMultiCliqueMode == "random");

    /// <summary>OP:19 вибирає партнера і пару кластерів латентною моделлю.</summary>
    internal static bool MultiCliqueJepa => _params != null && _params.ItcMultiCliqueMode == "jepa";

    /// <summary>Після прогріву coupling-моделі реальними парами витіснень.</summary>
    /// <summary>Мета-режим прогрівається вдвічі швидше: 64 пари замість 128.</summary>
    private const int WarmupPairsMeta = 64;
    internal static bool Warm => Enabled && _pairs >=
        (_params != null && !_params.ItcJepaRuinEnabled &&
         (_params.JevJepaMetaEnabled || MultiCliqueEnabled) ? WarmupPairsMeta : WarmupPairs);

    // Тестові хуки (2C): корінь «pairs=0 у мета-режимі» перевіряється напряму.
    internal static long PairsForTests => _pairs;
    internal static long DroppedPairsForTests => _dropNotEnabled + _dropNullModel + _dropSame;
    internal static long DuplicatePairsForTests => _dupPairs;
    internal static bool CouplingInitialized => _coupling != null;

    internal static long Updates
    {
        get { lock (_lock) return _updates; }
    }

    internal static void Reset(AlgorithmParams p)
    {
        lock (_lock)
        {
            _params = p;
            _model = null;
            _coupling = null;
            _basin = null;
            _ringCount = 0;
            _ringHead = 0;
            _cooldown = Array.Empty<float>();
            _pairs = _batches = _scored = _skipped = _exec = _reinsertOk = _accept = _strict = _updates = _mode3 = 0;
            _mcCalls = _mcJoint = _mcFeasible = _mcWins = _mcNeutral = _mcGain = _mcMaxWin = _mcTicks = 0;
            _mcJepaPicks = _mcRandomPicks = 0;
            _mcC1Pool = _mcNoPartner = _mcUnionRej = 0;
            _mcBestDelta = long.MinValue;
            _mcCleanTried = 0;
            _dropNotEnabled = _dropNullModel = _dropSame = 0; _dupPairs = 0;
            Array.Clear(_pairSite); Array.Clear(_dropSameSite); Array.Clear(_dropNeg);
            _pFeasSum = 0;
            _modelTicks = 0;
            _swTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            _throttle = new RuinUsefulnessThrottle(attribution: true);
            _autoThrottle = p.ItcJepaRuinAutoThrottle;
            _lastIteration = 0;
        }
    }

    private static void EnsureInit(ItcProblemModel model)
    {
        if (_coupling != null || _params == null) return;
        if (!Enabled) return;
        _model = model;
        int n = model.ClassCount;
        const int feat = 6;
        var f = new float[n * feat];
        for (int ci = 0; ci < n; ci++)
        {
            int domCount = model.CandOff[ci + 1] - model.CandOff[ci];
            int hard = model.HardNonRoomPairsOfClass[ci].Length;
            if (model.HardSyncGroup[ci] >= 0)
                hard += model.HardSyncMembers[model.HardSyncGroup[ci]].Length;
            if (model.HardSameRoomGroup[ci] >= 0)
                hard += model.HardSameRoomMembers[model.HardSameRoomGroup[ci]].Length;
            int soft = model.RoomAdjOff[ci + 1] - model.RoomAdjOff[ci] + model.MdlOfClass[ci].Length;
            int hasSA = model.HardSyncGroup[ci] >= 0 ? 1 : 0;
            int rooms = model.ClassAllowedRooms[ci]?.Length ?? 0;
            int meetings = model.ExpectedMeetings[ci];
            f[ci * feat + 0] = (float)Math.Log(1.0 + domCount);
            f[ci * feat + 1] = hard;
            f[ci * feat + 2] = soft;
            f[ci * feat + 3] = hasSA;
            f[ci * feat + 4] = (float)Math.Log(1.0 + rooms);
            f[ci * feat + 5] = meetings;
        }
        for (int k = 0; k < feat; k++)
        {
            float mx = 1e-6f;
            for (int ci = 0; ci < n; ci++)
                mx = Math.Max(mx, f[ci * feat + k]);
            for (int ci = 0; ci < n; ci++)
                f[ci * feat + k] /= mx;
        }
        _coupling = new OnlineJepaCouplingModel(n, f, feat, dim: Dim, seed: 20260901);
        _basin = new OnlineBasinJevModel();
        _cooldown = new float[n];
    }

    /// <summary>
    /// Реальна пара витіснення (OP:11/12/14) або обміну (OP:15, A↔B). Кожні 64 пари —
    /// один InfoNCE-батч. Накладні: два lookup + запис у кільце.
    /// </summary>
    internal static void RecordPair(ItcProblemModel? model, int movedCi, int evictedCi, int site = 0)
    {
        if (!Enabled) { _dropNotEnabled++; return; }
        if (model == null) { _dropNullModel++; return; }
        if (movedCi < 0 || evictedCi < 0) { _dropNeg[site]++; return; }
        if (movedCi == evictedCi) { _dupPairs++; return; }   // self-pair: не помилка
        _pairSite[site]++;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        lock (_lock)
        {
            EnsureInit(model);
            if (_coupling == null) return;
            _ring[_ringHead] = (movedCi, evictedCi);
            _ringHead = (_ringHead + 1) % RingCap;
            if (_ringCount < RingCap) _ringCount++;
            _pairs++;
            if (_ringCount == RingCap)
            {
                Span<(int, int, float)> batch = stackalloc (int, int, float)[RingCap];
                for (int i = 0; i < RingCap; i++)
                {
                    var (m, e) = _ring[i];
                    batch[i] = (m, e, 1f);
                }
                _coupling.RecordCouplingBatch(batch);
                _batches++;
                _ringCount = 0;
                _ringHead = 0;
            }
            _modelTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        }
    }

    /// <summary>Латентні k найближчих до якоря класів (для OP:14 Mode 3). 0 = вимкнено.</summary>
    internal static int FillLatentCluster(int anchorCi, int k, ReadOnlySpan<int> pool, Span<int> output)
    {
        if (!Enabled || !Warm) return 0;
        lock (_lock)
        {
            if (_coupling == null) return 0;
            return _coupling.GetLatentKnnCluster(anchorCi, k, pool, output);
        }
    }

    /// <summary>
    /// Вибрати кластер для ruin: 12–16 гарячих якорів, для кожного — кластер із його кімнати
    /// (відсортований за латентною зв'язністю) або латентний kNN, потім оцінка
    /// <c>P_feas * JEV − cooldown</c>. Повертає пропозицію; Skipped=true означає авто-скіп.
    /// </summary>
    internal static Proposal SelectCluster(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        IReadOnlyList<(int ClassIdx, long Regret)> hot,
        int cap,
        Random rng,
        int iteration = 0)
    {
        var result = new Proposal();
        if (!Enabled) return result;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        lock (_lock)
        {
            // P_useful авто-тротлінг: коли останні вікна після ruin не дали ні негайного
            // strict, ні відкладеного покращення best, виклики стають рідкісними (до 400
            // ітерацій між ними). Один корисний зонд скидає інтервал назад до 1.
            if (_autoThrottle && _throttle != null)
            {
                if (!_throttle.ShouldCall(iteration))
                {
                    _throttle.NoteThrottled();
                    result.Throttled = true;
                    _modelTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
                    return result;
                }
                _throttle.NoteCall(iteration);
            }
            EnsureInit(model);
            if (_coupling == null || _basin == null) return result;
            if (hot.Count == 0) return result;

            for (int i = 0; i < _cooldown.Length; i++)
                _cooldown[i] *= CooldownDecay;

            int stateCount = Math.Min(hot.Count, HotStateClasses);
            var hotForState = new List<(int ClassIdx, long Regret)>(stateCount);
            for (int i = 0; i < stateCount; i++) hotForState.Add(hot[i]);
            _basin.ComputeConflictState(_coupling, hotForState, _zS);

            int nCand = Math.Min(Math.Max(MinCandidates, 0), Math.Max(1, Math.Min(MaxCandidates, hot.Count)));
            int start = rng.Next(Math.Max(1, hot.Count));
            double beta = _params!.ItcJepaRuinBeta;

            int[]? bestCluster = null;
            int bestAnchor = -1;
            double bestScore = double.NegativeInfinity;
            float bestPFeas = 0f;
            float maxPFeas = 0f;
            var pool = BuildPool(model, hot);
            var buf = new int[Math.Max(4, cap * 4)];
            var roomSet = new List<int>(Math.Max(4, cap * 4));
            var seen = new HashSet<int>();

            for (int c = 0; c < nCand; c++)
            {
                int anchor = hot[(start + c * Math.Max(1, hot.Count / nCand)) % hot.Count].ClassIdx;
                int anchorRoom = eval.GetChosenRoom(anchor);
                roomSet.Clear();
                seen.Clear();
                if (anchorRoom >= 0)
                {
                    var room = new List<int>(cap * 2);
                    var roomSeen = new HashSet<int>();
                    eval.CollectClassesInRoom(anchorRoom, room, roomSeen, cap * 4);
                    SortByLatentAffinity(anchor, room);
                    for (int i = 0; i < room.Count && roomSet.Count < cap; i++)
                        if (seen.Add(room[i])) roomSet.Add(room[i]);
                }
                else
                {
                    int cnt = _coupling.GetLatentKnnCluster(anchor, cap, pool, buf);
                    for (int i = 0; i < cnt && roomSet.Count < cap; i++)
                        if (seen.Add(buf[i])) roomSet.Add(buf[i]);
                }
                if (seen.Add(anchor) && roomSet.Count < cap) roomSet.Add(anchor);
                // Неподільні hard SameRoom групи — обов'язково цілком.
                for (int i = 0; i < roomSet.Count; i++)
                {
                    int g = model.HardSameRoomGroup[roomSet[i]];
                    if (g < 0) continue;
                    var members = model.HardSameRoomMembers[g];
                    for (int mi = 0; mi < members.Length; mi++)
                        if (seen.Add(members[mi])) roomSet.Add(members[mi]);
                }
                if (roomSet.Count < 2 || roomSet.Count > cap * 4) continue;
                if (_params!.ItcRuinRecreateMin > 0 && roomSet.Count < Math.Min(_params.ItcRuinRecreateMin, 2))
                    continue;
                if (anchorRoom >= 0 && !AllowsRoom(model, roomSet, anchorRoom)) continue;

                Span<int> clusterSpan = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(roomSet);
                _basin.ComputeClusterEmbedding(_coupling, clusterSpan, _zCluster);
                double score = _basin.ScoreRuinCluster(_zS, _zCluster, beta, _cooldown[anchor], out float pFeas);
                if (pFeas > maxPFeas) maxPFeas = pFeas;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestPFeas = pFeas;
                    bestAnchor = anchor;
                    bestCluster = roomSet.ToArray();
                }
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
                return result;
            }

            result.Cluster = bestCluster;
            result.Anchor = bestAnchor;
            result.PFeas = bestPFeas;
            result.Score = bestScore;
            result.ZBefore = new float[Dim];
            Array.Copy(_zS, result.ZBefore, Dim);
            result.Valid = true;
            _pFeasSum += bestPFeas;
            _modelTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
            return result;
        }
    }

    /// <summary>
    /// Фініш спроби ruin: голова допустимості вчиться на (кластер, чи вдалась перевставка),
    /// JEPA-предиктор і value-голова — на (Z_before, deltaEst, Z_after). Провал піднімає
    /// cooldown якоря, щоб той не вигравав наступні виклики лише через високий JEV.
    /// </summary>
    internal static void OnRuinOutcome(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        in Proposal proposal,
        bool reinsertOk,
        bool accepted,
        int beforeEst,
        int afterEst,
        int iteration = 0)
    {
        if (!Enabled || !proposal.Valid) return;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        lock (_lock)
        {
            if (_coupling == null || _basin == null || proposal.ZBefore == null || proposal.Cluster == null)
                return;
            var hot = new List<(int ClassIdx, long Regret)>(HotStateClasses);
            var cliques = new List<(int CliqueIdx, long WCost)>(4);
            eval.CollectLiveHotspots(hot, cliques);
            if (hot.Count > HotStateClasses)
                hot.RemoveRange(HotStateClasses, hot.Count - HotStateClasses);
            _basin.ComputeConflictState(_coupling, hot, _zAfter);
            _basin.ComputeClusterEmbedding(_coupling, proposal.Cluster, _zCluster);
            double delta = OnlineBasinJevModel.NormalizeDeltaEst(afterEst, beforeEst);
            _basin.UpdateRuinOutcome(proposal.ZBefore, _zCluster, _zAfter, reinsertOk, delta);
            _updates++;
            if (reinsertOk) _reinsertOk++;
            if (accepted) _accept++;
            if (afterEst > beforeEst) _strict++;
            if (!reinsertOk)
                _cooldown[proposal.Anchor] += CooldownStep;
            // Прийнятий ruin відкриває вікно спостереження: чи покращиться best за W ітерацій
            // (відкладене покращення — саме те, що дає lums-spr18, де strict майже завжди 0).
            if (accepted && _autoThrottle && _throttle != null)
                _throttle.OnAcceptedRuin(
                    iteration, immediateStrictWin: afterEst > beforeEst,
                    movedClasses: proposal.Cluster);
            _modelTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        }
    }

    /// <summary>
    /// Щоітераційне спостереження для P_useful. No-op, коли тротлінг не активний
    /// (тобто на дефолтній конфігурації — нульовий оверхед).
    /// </summary>
    internal static void NoteIteration(int iteration, long bestEstimate)
    {
        _lastIteration = iteration;
        if (!_autoThrottle) return;
        var th = _throttle;
        if (th == null) return;
        th.NoteIteration(iteration, bestEstimate);
    }

    /// <summary>
    /// Best покращився: передаємо throttle набір класів, які реально змінилися між поточним
    /// розв'язком і попереднім best. У режимі атрибуції вікно ruin-у закриється як корисне лише
    /// при перетині з переміщеними класами — саме це прибирає хибні 12 % «корисних» вікон на tg,
    /// де best покращували OP:14/OP:12 на зовсім іншій частині розкладу.
    /// </summary>
    internal static void NoteBestImprovement(ItcIncrementalEvaluator? current, ItcIncrementalEvaluator? previousBest)
    {
        if (!_autoThrottle || _throttle == null || current == null || previousBest == null)
            return;
        var th = _throttle;
        if (!th.WindowOpen)
            return;
        int n = Math.Min(current.Model.ClassCount, previousBest.Model.ClassCount);
        Span<int> touched = n <= 512 ? stackalloc int[n] : new int[n];
        int cnt = 0;
        for (int ci = 0; ci < n; ci++)
        {
            if (current.GetChosenTime(ci) != previousBest.GetChosenTime(ci) ||
                current.GetChosenRoom(ci) != previousBest.GetChosenRoom(ci))
                touched[cnt++] = ci;
        }
        if (cnt == 0)
            return;
        lock (_lock)
            th.NoteImprovement(_lastIteration, touched[..cnt]);
    }

    /// <summary>
    /// Lazy-snapshot overload: the previous best is passed as the two chosen-state arrays
    /// instead of a live evaluator, so the GA does not need a 37k-slot Individual clone on
    /// every improvement (iku: 355 clones ≈ 63.5 s).
    /// </summary>
    internal static void NoteBestImprovement(
        ItcIncrementalEvaluator? current, ReadOnlySpan<int> prevTime, ReadOnlySpan<int> prevRoom)
    {
        if (!_autoThrottle || _throttle == null || current == null)
            return;
        var th = _throttle;
        if (!th.WindowOpen)
            return;
        int n = current.Model.ClassCount;
        if (prevTime.Length < n || prevRoom.Length < n)
            return;
        Span<int> touched = n <= 512 ? stackalloc int[n] : new int[n];
        int cnt = 0;
        for (int ci = 0; ci < n; ci++)
        {
            if (current.GetChosenTime(ci) != prevTime[ci] ||
                current.GetChosenRoom(ci) != prevRoom[ci])
                touched[cnt++] = ci;
        }
        if (cnt == 0)
            return;
        lock (_lock)
            th.NoteImprovement(_lastIteration, touched[..cnt]);
    }

    /// <summary>
    /// Останній обчислений конфліктний стан Z_s (він же перша половина x_meta мета-солвера).
    /// Повертає false, якщо модель ще нічого не рахувала — тоді контролер бачить нулі й
    /// спирається лише на dyn-ознаки.
    /// </summary>
    internal static bool TryGetLastConflictState(Span<float> dst)
    {
        lock (_lock)
        {
            if (_basin == null || _coupling == null || _zS.Length < Dim || dst.Length < Dim)
                return false;
            double n = 0;
            for (int i = 0; i < Dim; i++) n += (double)_zS[i] * _zS[i];
            if (n < 1e-12)
                return false;
            for (int i = 0; i < Dim; i++) dst[i] = _zS[i];
            return true;
        }
    }

    /// <summary>Доступ до трекера P_useful для тестів (стан всередині статичний).</summary>
    internal static RuinUsefulnessThrottle? ThrottleForTests => _throttle;

    /// <summary>
    /// Чи може OP:14 Mode 3 (RunCoupledSubproblemRuin) зараз зруйнувати кластер. Mode 3 — це той
    /// самий ruin іншим входом: на tg-spr18 він робив 331–483 руйнувань за прогін уже після того,
    /// як P_useful визнав ruin некорисним, і саме він з'їдав увесь виграш тротлінгу.
    /// <para>
    /// Поки тротлінг не ввімкнувся (<c>Interval &lt;= 1</c>), метод не споживає слот і не змінює
    /// нічого — lums-прогони лишаються біт-в-біт такими, як були. Коли інтервал уже &gt; 1,
    /// Mode 3 підкоряється тому самому годиннику, що й OP:15/OP:16, і теж його перезапускає.
    /// </para>
    /// </summary>
    internal static bool TryTakeThrottledRuinSlot()
    {
        if (!Enabled || !_autoThrottle) return true;
        var th = _throttle;
        if (th == null) return true;
        if (th.Interval <= 1) return true;
        lock (_lock)
        {
            if (!th.ShouldCall(_lastIteration))
            {
                th.NoteThrottled();
                return false;
            }
            th.NoteCall(_lastIteration);
            return true;
        }
    }

    /// <summary>Оновлення з OP:14 Mode 3: кластер із латентних сусідів.</summary>
    internal static void NoteMode3Outcome(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        IReadOnlyList<int> cluster,
        bool reinsertOk,
        int beforeEst,
        int afterEst)
    {
        if (!Enabled || cluster.Count < 2) return;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        lock (_lock)
        {
            if (_coupling == null || _basin == null) return;
            var hot = new List<(int ClassIdx, long Regret)>(HotStateClasses);
            var cliques = new List<(int CliqueIdx, long WCost)>(4);
            eval.CollectLiveHotspots(hot, cliques);
            int n = Math.Min(hot.Count, HotStateClasses);
            var hotForState = new List<(int ClassIdx, long Regret)>(n);
            for (int i = 0; i < n; i++) hotForState.Add(hot[i]);
            _basin.ComputeConflictState(_coupling, hotForState, _zS);
            var arr = new int[cluster.Count];
            for (int i = 0; i < arr.Length; i++) arr[i] = cluster[i];
            _basin.ComputeClusterEmbedding(_coupling, arr, _zCluster);
            double delta = OnlineBasinJevModel.NormalizeDeltaEst(afterEst, beforeEst);
            _basin.UpdateRuinOutcome(_zS, _zCluster, _zS, reinsertOk, delta);
            _mode3++;
            _updates++;
            if (reinsertOk) _reinsertOk++;
            _modelTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        }
    }

    private static int[] BuildPool(ItcProblemModel model, IReadOnlyList<(int ClassIdx, long Regret)> hot)
    {
        var set = new HashSet<int>();
        for (int i = 0; i < hot.Count; i++)
        {
            int ci = hot[i].ClassIdx;
            set.Add(ci);
            var partners = model.HardNonRoomPairsOfClass[ci];
            for (int p = 0; p < partners.Length; p++)
            {
                int pIdx = partners[p];
                set.Add(model.PairA[pIdx] == ci ? model.PairB[pIdx] : model.PairA[pIdx]);
            }
        }
        var arr = new int[set.Count];
        set.CopyTo(arr);
        return arr;
    }

    /// <summary>Сортує класи кімнати за спаданням dot(E[anchor], E[c]) — «хто з ким реально рухається».</summary>
    private static void SortByLatentAffinity(int anchor, List<int> classes)
    {
        if (_coupling == null || classes.Count < 2) return;
        Span<float> ea = _coupling.Embedding(anchor);
        var keys = new float[classes.Count];
        for (int i = 0; i < classes.Count; i++)
        {
            Span<float> ec = _coupling.Embedding(classes[i]);
            double s = 0.0;
            for (int d = 0; d < Dim; d++) s += (double)ea[d] * ec[d];
            keys[i] = (float)s;
        }
        // Вставкове сортування: списки по 8–48 елементів, без делегатів і алокацій.
        for (int i = 1; i < classes.Count; i++)
        {
            int ci = classes[i];
            float ki = keys[i];
            int j = i - 1;
            while (j >= 0 && keys[j] < ki)
            {
                classes[j + 1] = classes[j];
                keys[j + 1] = keys[j];
                j--;
            }
            classes[j + 1] = ci;
            keys[j + 1] = ki;
        }
    }

    private static bool AllowsRoom(ItcProblemModel model, List<int> cluster, int room)
    {
        for (int i = 0; i < cluster.Count; i++)
        {
            int ci = cluster[i];
            if (!model.HasRoom[ci]) return false;
            int start = model.CandOff[ci];
            int end = model.CandOff[ci + 1];
            bool ok = false;
            for (int k = start; k < end; k++)
            {
                if (model.CandAllRoomsBlocked[k]) continue;
                if (Array.IndexOf(model.CandAllowedRooms[k], room) >= 0) { ok = true; break; }
            }
            if (!ok) return false;
        }
        return true;
    }

    internal static void NoteExec() => Interlocked.Increment(ref _exec);

    // ── OP:19 JEPA-guided coupled multi-clique LNS ─────────────────────────────
    // Спільний латентний простір із ruin: пари витіснень OP:11/OP:12/OP:14 уже течуть сюди,
    // тому для multi-clique не потрібна друга модель — лише власна телеметрія.
    private static long _mcCalls, _mcJoint, _mcFeasible, _mcWins, _mcNeutral, _mcGain, _mcMaxWin, _mcTicks;
    private static long _mcJepaPicks, _mcRandomPicks;
    // Діагностика «чому calls=N, а jointTried=0»: скільки C1-клік знайшлось, скільки пар
    // відпало на виборі партнера і на замиканні U (стеля 18 класів).
    private static long _mcC1Pool, _mcNoPartner, _mcUnionRej;
    // Найкраща (найменш погана) чиста дельта за прогін: без неї «wins=0» не відрізнити від
    // «оператор промахується на тисячі пунктів».
    private static long _mcBestDelta = long.MinValue;
    private static long _mcCleanTried;
    private static readonly float[] _mcZc1 = new float[Dim];
    private static readonly float[] _mcZc2 = new float[Dim];

    /// <summary>Оцінка об'єднаного набору U = C1 ∪ C2 (P_feas · JEV − cooldown).</summary>
    internal struct MultiCliqueScore
    {
        public float[]? ZBefore;
        public float PFeas;
        public double Score;
        public bool Valid;
    }

    /// <summary>Косинус центроїдів двох клік у вивченому латентному просторі (0 без прогріву).</summary>
    internal static float CliqueAffinity(ReadOnlySpan<int> c1, ReadOnlySpan<int> c2)
    {
        if (!MultiCliqueEnabled || !Warm) return 0f;
        lock (_lock)
        {
            if (_coupling == null || _basin == null) return 0f;
            _basin.ComputeClusterEmbedding(_coupling, c1, _mcZc1);
            _basin.ComputeClusterEmbedding(_coupling, c2, _mcZc2);
            float dot = 0f;
            for (int d = 0; d < Dim; d++) dot += _mcZc1[d] * _mcZc2[d];
            return dot;
        }
    }

    /// <summary>Оцінка пари кластерів: Z_s по гарячих класах, z_U по об'єднанню, ScoreRuinCluster.</summary>
    internal static bool ScoreMultiCliqueUnion(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        ReadOnlySpan<int> union,
        double beta,
        double cooldown,
        out MultiCliqueScore outScore)
    {
        outScore = default;
        if (!MultiCliqueEnabled || union.Length == 0) return false;
        double score = 0;
        float pFeas = 0;
        float[]? zBefore = null;
        lock (_lock)
        {
            EnsureInit(model);
            if (_coupling == null || _basin == null) return false;
            var hot = new List<(int ClassIdx, long Regret)>(HotStateClasses);
            var cliques = new List<(int CliqueIdx, long WCost)>(4);
            eval.CollectLiveHotspots(hot, cliques);
            if (hot.Count > HotStateClasses)
                hot.RemoveRange(HotStateClasses, hot.Count - HotStateClasses);
            _basin.ComputeConflictState(_coupling, hot, _zS);
            _basin.ComputeClusterEmbedding(_coupling, union, _zCluster);
            score = _basin.ScoreRuinCluster(_zS, _zCluster, beta, cooldown, out pFeas);
            zBefore = new float[Dim];
            Array.Copy(_zS, zBefore, Dim);
        }
        outScore.ZBefore = zBefore;
        outScore.PFeas = pFeas;
        outScore.Score = score;
        outScore.Valid = true;
        return true;
    }

    /// <summary>Фініш спроби OP:19: та сама голова допустимості, що й у ruin.</summary>
    internal static void NoteMultiCliqueOutcome(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        ReadOnlySpan<int> union,
        in MultiCliqueScore score,
        bool feasible,
        bool accepted,
        int beforeEst,
        int afterEst)
    {
        if (!MultiCliqueEnabled || !score.Valid || score.ZBefore == null) return;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        lock (_lock)
        {
            if (_coupling == null || _basin == null) return;
            var hot = new List<(int ClassIdx, long Regret)>(HotStateClasses);
            var cliques = new List<(int CliqueIdx, long WCost)>(4);
            eval.CollectLiveHotspots(hot, cliques);
            if (hot.Count > HotStateClasses)
                hot.RemoveRange(HotStateClasses, hot.Count - HotStateClasses);
            _basin.ComputeConflictState(_coupling, hot, _zAfter);
            _basin.ComputeClusterEmbedding(_coupling, union, _zCluster);
            double delta = OnlineBasinJevModel.NormalizeDeltaEst(afterEst, beforeEst);
            _basin.UpdateRuinOutcome(score.ZBefore, _zCluster, _zAfter, feasible, delta);
            _mcTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        }
    }

    internal static void NoteMultiCliqueCall() => Interlocked.Increment(ref _mcCalls);
    internal static void NoteMultiCliqueC1(int n) => Interlocked.Add(ref _mcC1Pool, n);
    internal static void NoteMultiCliqueNoPartner() => Interlocked.Increment(ref _mcNoPartner);
    internal static void NoteMultiCliqueUnionReject() => Interlocked.Increment(ref _mcUnionRej);
    internal static void NoteMultiCliqueJoint() => Interlocked.Increment(ref _mcJoint);
    internal static void NoteMultiCliqueFeasible() => Interlocked.Increment(ref _mcFeasible);
    internal static void NoteMultiCliqueJepaPick() => Interlocked.Increment(ref _mcJepaPicks);
    internal static void NoteMultiCliqueRandomPick() => Interlocked.Increment(ref _mcRandomPicks);
    internal static void AddMultiCliqueTicks(long ticks) => Interlocked.Add(ref _mcTicks, ticks);

    internal static void NoteMultiCliqueWin(int gain)
    {
        Interlocked.Increment(ref _mcWins);
        Interlocked.Add(ref _mcGain, gain);
        long cur;
        while (gain > (cur = Interlocked.Read(ref _mcMaxWin)))
            if (Interlocked.CompareExchange(ref _mcMaxWin, gain, cur) == cur)
                break;
    }

    internal static void NoteMultiCliqueNeutral() => Interlocked.Increment(ref _mcNeutral);

    internal static void NoteMultiCliqueCleanDelta(int delta)
    {
        Interlocked.Increment(ref _mcCleanTried);
        long cur;
        while (delta > (cur = Interlocked.Read(ref _mcBestDelta)))
            if (Interlocked.CompareExchange(ref _mcBestDelta, delta, cur) == cur)
                break;
    }

    /// <summary>FINISH-DIAG: MC-JEPA: pairs=... batches=... calls=... jointTried=... feasibleJoint=... wins=...</summary>
    internal static string MultiCliqueTelemetry()
    {
        lock (_lock)
        {
            double ms = _mcTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            return $"pairs={_pairs} batches={_batches} calls={_mcCalls} jointTried={_mcJoint}" +
                   $" feasibleJoint={_mcFeasible} wins={_mcWins} neutral={_mcNeutral}" +
                   $" gain={_mcGain} maxWin={_mcMaxWin}" +
                   $" pick=[jepa={_mcJepaPicks},rand={_mcRandomPicks}]" +
                   $" c1Pool={_mcC1Pool} noPartner={_mcNoPartner} unionRej={_mcUnionRej}" +
                   $" cleanTried={_mcCleanTried} bestDelta={(_mcBestDelta == long.MinValue ? 0 : _mcBestDelta)} ms={ms:F1}";
        }
    }

    internal static string Telemetry()
    {
        lock (_lock)
        {
            double ms = _modelTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            double avgP = _scored > 0 ? _pFeasSum / _scored : 0;
            string throttle = _autoThrottle && _throttle != null ? " " + _throttle.Telemetry() : string.Empty;
            return $"pairs={_pairs} batches={_batches} scored={_scored} skipped={_skipped}" +
                   $" exec={_exec} mode3={_mode3} updates={_updates}" +
                   $" reinsertOk={_reinsertOk} accept={_accept} strict={_strict}" +
                   $" avgPFeas={avgP:F3} ms={ms:F0}" +
                   $" drop=[{_dropNotEnabled},{_dropNullModel},{_dropSame}] dup={_dupPairs}" +
                   $" site=[{_pairSite[1]}/{_dropNeg[1]}/{_dropSameSite[1]}," +
                   $"{_pairSite[2]}/{_dropNeg[2]}/{_dropSameSite[2]}," +
                   $"{_pairSite[3]}/{_dropNeg[3]}/{_dropSameSite[3]}]" + throttle;
        }
    }
}
