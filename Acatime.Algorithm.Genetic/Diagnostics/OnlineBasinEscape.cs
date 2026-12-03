using AcaTime.Algorithm.Genetic.Models;
using AcaTime.Algorithm.Genetic.Services.CheapEval;

namespace AcaTime.Algorithm.Genetic.Diagnostics;

/// <summary>
/// Stage 3, Крок 3: онлайн-контролер basin-escape поверх ILS.
/// Збирає реальні пари витіснень (moved→evicted) у кільцевий буфер (64),
/// кожні 64 пари — coupling.RecordCouplingBatch; на старті/фініші кожного
/// ILS-епізоду — basin.Update + AddToArchive; кожен ItcBasinEscapePeriod-й
/// епізод — кластерний escape (jev_jepa: GetLatentKnnCluster + ScoreCluster,
/// random: той самий бюджет, випадковий кластер). Увесь стан — під lock,
/// бо пари приходять з паралельних лінійок. Дефолт mode=none → нульовий вплив.
/// </summary>
internal static class OnlineBasinEscape
{
    private const int Dim = OnlineBasinJevModel.Dim;
    private const int RingCap = 64;
    private const int WarmupPairs = 500;
    private const int CandidateClusters = 14;
    private const double EpsilonExplore = 0.15;

    private static readonly object _lock = new();
    private static AlgorithmParams? _params;
    private static ItcProblemModel? _model;
    private static OnlineJepaCouplingModel? _coupling;
    private static OnlineBasinJevModel? _basin;

    private static readonly (int Moved, int Evicted)[] _ring = new (int, int)[RingCap];
    private static int _ringCount;
    private static int _ringHead;

    // телеметрія
    private static long _pairs, _batches, _basinUpd, _archiveAdds, _escapes, _escapeWins, _escapeRec, _episodes;
    private static double _novSum;
    private static long _elapsedMs;

    // стан епізоду
    private static readonly float[] _zBefore = new float[Dim];
    private static readonly float[] _zCluster = new float[Dim];
    private static int[] _lastCluster = Array.Empty<int>();
    private static int _episodeStartScore;
    private static bool _escapeUsedThisEpisode;
    private static long _sw;

    internal static bool Enabled => _params != null &&
        !string.Equals(_params.ItcBasinEscapeMode, "none", StringComparison.OrdinalIgnoreCase);

    internal static bool JevJepa => Enabled &&
        string.Equals(_params!.ItcBasinEscapeMode, "jev_jepa", StringComparison.OrdinalIgnoreCase);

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
            _pairs = _batches = _basinUpd = _archiveAdds = _escapes = _escapeWins = _escapeRec = _episodes = 0;
            _novSum = 0;
            _lastCluster = Array.Empty<int>();
            _escapeUsedThisEpisode = false;
            if (Enabled)
                _sw = System.Diagnostics.Stopwatch.GetTimestamp();
        }
    }

    private static void EnsureInit(ItcProblemModel model)
    {
        if (_coupling != null || !Enabled) return;
        _model = model;
        int n = model.ClassCount;
        const int feat = 6;
        var f = new float[n * feat];
        // нормалізація кожної ознаки по max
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
        _coupling = new OnlineJepaCouplingModel(n, f, feat, dim: Dim, seed: 20260831);
        _basin = new OnlineBasinJevModel();
    }

    /// <summary>Запис пари витіснення (з OP:11/12/14); викликається з Individual.</summary>
    internal static void RecordEvictPair(ItcProblemModel? model, long movedClassId, long evictedClassId)
    {
        if (!Enabled || model == null) return;
        lock (_lock)
        {
            EnsureInit(model);
            if (_coupling == null) return;
            if (!model.TryGetClassIdx(movedClassId, out int mi) ||
                !model.TryGetClassIdx(evictedClassId, out int ei) || mi == ei)
                return;
            _ring[_ringHead] = (mi, ei);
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
        }
    }

    internal static long Pairs => _pairs;

    /// <summary>Старт ILS-епізоду: Z_before + кластер навколо гарячого якоря + (опц.) escape-кластер.</summary>
    internal static int[] OnIlsStart(
        ItcIncrementalEvaluator eval,
        List<(int ClassIdx, long Regret)> topClasses,
        List<(int CliqueIdx, long WCost)> topCliques,
        int startScore,
        Random rng)
    {
        if (!Enabled) return Array.Empty<int>();
        lock (_lock)
        {
            EnsureInit(eval.Model);
            if (_coupling == null || _basin == null) return Array.Empty<int>();
            eval.CollectLiveHotspots(topClasses, topCliques);
            if (topClasses.Count > 16)
                topClasses.RemoveRange(16, topClasses.Count - 16); // Z(S) по топ-16 гарячих
            _basin.ComputeConflictState(_coupling, topClasses, _zBefore);
            _episodeStartScore = startScore;
            _escapeUsedThisEpisode = false;

            int period = Math.Max(1, _params!.ItcBasinEscapePeriod);
            _episodes++;
            // кожен period-й епізод — escape
            bool doEscape = (_episodes % period) == 0;
            if (doEscape && topClasses.Count > 0)
            {
                int k = Math.Clamp(_params.ItcBasinEscapeClusterSize, 2, 12);
                int[] pool = BuildActivePool(eval, topClasses);
                if (pool.Length >= k)
                {
                    int[] cluster;
                    if (JevJepa && _pairs >= WarmupPairs)
                    {
                        cluster = SelectJevJepaCluster(eval, topClasses, pool, k, rng);
                    }
                    else if (!JevJepa)
                    {
                        cluster = SelectRandomCluster(pool, k, rng);
                    }
                    else
                    {
                        cluster = SelectRandomCluster(pool, k, rng); // замало пар — random
                    }
                    _basin.ComputeClusterEmbedding(_coupling, cluster, _zCluster);
                    _lastCluster = cluster;
                    _escapeUsedThisEpisode = true;
                    _escapes++;
                    return cluster;
                }
            }
            // звичайний епізод: кластер навколо топ-якоря для basin-update
            int anchor = topClasses[0].ClassIdx;
            int[] cl = BuildAnchorCluster(anchor, Math.Clamp(_params.ItcBasinEscapeClusterSize, 2, 12), eval, topClasses);
            _basin.ComputeClusterEmbedding(_coupling, cl, _zCluster);
            _lastCluster = cl;
            return Array.Empty<int>();
        }
    }

    private static int[] BuildActivePool(ItcIncrementalEvaluator eval, List<(int ClassIdx, long Regret)> topClasses)
    {
        var set = new HashSet<int>();
        foreach (var (ci, _) in topClasses)
            set.Add(ci);
        // додаємо 1-hop blockers гарячих класів
        var model = eval.Model;
        foreach (var (ci, _) in topClasses)
        {
            foreach (int p in model.HardNonRoomPairsOfClass[ci])
            {
                int a = model.PairA[p], b = model.PairB[p];
                set.Add(a == ci ? b : a);
            }
        }
        var arr = new int[set.Count];
        set.CopyTo(arr);
        return arr;
    }

    private static int[] BuildAnchorCluster(int anchor, int k, ItcIncrementalEvaluator eval, List<(int ClassIdx, long Regret)> topClasses)
    {
        var pool = BuildActivePool(eval, topClasses);
        if (_coupling != null && pool.Length >= k)
        {
            var buf = new int[k];
            int cnt = _coupling.GetLatentKnnCluster(anchor, k, pool, buf);
            if (cnt > 0)
                return buf[..cnt];
        }
        // fallback: топ-k гарячих
        var arr = new int[Math.Min(k, topClasses.Count)];
        for (int i = 0; i < arr.Length; i++)
            arr[i] = topClasses[i].ClassIdx;
        return arr;
    }

    private static int[] SelectJevJepaCluster(
        ItcIncrementalEvaluator eval,
        List<(int ClassIdx, long Regret)> topClasses,
        int[] pool,
        int k,
        Random rng)
    {
        double beta = _params!.ItcBasinEscapeBeta;
        int nCand = Math.Min(CandidateClusters, topClasses.Count);
        var bestCluster = new int[k];
        int bestLen = 0;
        double bestScore = double.NegativeInfinity;
        Span<float> zHat = stackalloc float[Dim];
        var buf = new int[k];
        for (int c = 0; c < nCand; c++)
        {
            int anchor = topClasses[c].ClassIdx;
            int cnt = _coupling!.GetLatentKnnCluster(anchor, k, pool, buf);
            if (cnt < 2) continue;
            var cluster = buf[..cnt];
            Span<float> zc = stackalloc float[Dim];
            _basin!.ComputeClusterEmbedding(_coupling, cluster, zc);
            double score = _basin.ScoreCluster(_zBefore, zc, beta);
            if (score > bestScore)
            {
                bestScore = score;
                bestLen = cnt;
                Array.Copy(buf, bestCluster, cnt);
            }
        }
        // 15% epsilon-exploration
        if (bestLen > 0 && rng.NextDouble() < EpsilonExplore)
            return SelectRandomCluster(pool, k, rng);
        if (bestLen > 0)
            return bestCluster[..bestLen];
        return SelectRandomCluster(pool, k, rng);
    }

    private static int[] SelectRandomCluster(int[] pool, int k, Random rng)
    {
        var idx = new int[Math.Min(k, pool.Length)];
        var used = new HashSet<int>();
        for (int i = 0; i < idx.Length; i++)
        {
            int j;
            do { j = rng.Next(pool.Length); } while (!used.Add(j));
            idx[i] = pool[j];
        }
        return idx;
    }

    /// <summary>Фініш ILS-епізоду: basin.Update + AddToArchive(Z_after) + телеметрія.</summary>
    internal static void OnIlsEnd(
        ItcIncrementalEvaluator eval,
        List<(int ClassIdx, long Regret)> topClasses,
        List<(int CliqueIdx, long WCost)> topCliques,
        int endScore,
        int bestEstimate)
    {
        if (!Enabled) return;
        lock (_lock)
        {
            if (_coupling == null || _basin == null) return;
            eval.CollectLiveHotspots(topClasses, topCliques);
            if (topClasses.Count > 16)
                topClasses.RemoveRange(16, topClasses.Count - 16); // Z(S) по топ-16 гарячих
            Span<float> zAfter = stackalloc float[Dim];
            _basin.ComputeConflictState(_coupling, topClasses, zAfter);
            double delta = OnlineBasinJevModel.NormalizeDeltaEst(endScore, _episodeStartScore);
            _basin.Update(_zBefore, _zCluster, zAfter, delta);
            _basinUpd++;
            if (_basin.AddToArchive(zAfter))
                _archiveAdds++;
            _novSum += _basin.ComputeNovelty(zAfter);
            if (_escapeUsedThisEpisode && endScore > bestEstimate)
                _escapeWins++;
            if (_escapeUsedThisEpisode && endScore >= bestEstimate)
                _escapeRec++;
        }
    }

    internal static bool EscapeUsedThisEpisode => _escapeUsedThisEpisode;
    internal static int[] LastCluster => _lastCluster;

    internal static string Telemetry()
    {
        lock (_lock)
        {
            double ms = _sw == 0 ? 0 :
                (System.Diagnostics.Stopwatch.GetTimestamp() - _sw) * 1000.0 /
                System.Diagnostics.Stopwatch.Frequency;
            long basinUpd = _basinUpd;
            return $"JEV-JEPA: pairs={_pairs} batches={_batches} basinUpd={basinUpd} " +
                   $"archive={_archiveAdds} escapes={_escapes} escapeWins={_escapeWins} escapeRec={_escapeRec} " +
                   $"avgNov={(basinUpd > 0 ? _novSum / basinUpd : 0):F4} ms={ms:F0}";
        }
    }
}
