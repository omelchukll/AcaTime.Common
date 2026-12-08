using AcaTime.Algorithm.Genetic.Models;

namespace AcaTime.Algorithm.Genetic.Services.CheapEval;

/// <summary>
/// Persistent state of the OP:20 class-level joint <c>(time, room)</c> LAHC burst.
/// <para>
/// Owned by one <c>GeneticScheduleAlgorithmUnit</c> run and reset when that run starts: the
/// LAHC trajectory is deliberately <em>continuous</em> between Arm 5 blocks, so a 60 s run
/// spends thousands of steps in one landscape instead of restarting from the live schedule
/// every 20 ms. The heavy <see cref="ItcIncrementalEvaluator"/> is cloned detached once and
/// then copied from the live evaluator only when another arm found a better solution.
/// </para>
/// <para>
/// Every array/list below is preallocated for the instance class count; the inner burst loop
/// does not allocate. <see cref="ItcIncrementalEvaluator.ApplyClassStatesExact"/> is the only
/// mutation primitive, which keeps the detached state drift-free.
/// </para>
/// </summary>
internal sealed class ItcBurstMicroPolicy
{
    internal const int Arms = 7;
    internal const int Dim = 8;
    private const float Tau = 0.22f;
    private const float PMin = 0.05f;
    private const float PMax = 0.38f;
    private const int RecentCap = 8;
    private static readonly float[] DetWork = { 1f, 1f, 3f, 3f, 25f, 4f, 5f };

    private readonly float[,] _w = new float[Arms, Dim];
    private readonly long[] _armEpochs = new long[Arms];
    private readonly bool[] _active = new bool[Arms];
    private readonly float[] _prob = new float[Arms];
    private readonly int[] _cdf = new int[Arms];
    private readonly float[] _cumCredit = new float[Arms];
    private readonly float[] _cumWork = new float[Arms];
    private readonly float[] _relRate = new float[Arms];
    private readonly float[] _epCredit = new float[Arms];
    private readonly float[] _epWork = new float[Arms];
    private readonly double[] _emaTicks = new double[Arms];
    private readonly byte[] _recentAcc = new byte[RecentCap];
    private readonly float[] _prevZ = new float[Dim];
    private readonly float[] _curZ = new float[Dim];
    private int _recentCount;
    private int _recentPos;
    private long _epochs;
    private bool _hasPrev;
    private bool _roomHotAvailable = true;

    internal int EpochValid { get; private set; }
    internal int EpochAccepted { get; private set; }
    internal long Epochs => _epochs;
    internal float EpochAcceptRate => EpochValid > 0 ? (float)EpochAccepted / EpochValid : 0f;
    internal float Probability(int m) => (uint)m < Arms ? _prob[m] : 0f;
    internal float RelativeRate(int m) => (uint)m < Arms ? _relRate[m] : 0f;

    internal void Reset()
    {
        Array.Clear(_w, 0, _w.Length);
        Array.Clear(_armEpochs);
        Array.Clear(_active);
        Array.Clear(_prob);
        Array.Clear(_cdf);
        Array.Clear(_cumCredit);
        Array.Clear(_cumWork);
        Array.Clear(_relRate);
        Array.Clear(_epWork);
        Array.Clear(_recentAcc);
        for (int m = 0; m < Arms; m++)
            _emaTicks[m] = DetWork[m];
        _recentCount = 0;
        _recentPos = 0;
        _epochs = 0;
        _hasPrev = false;
        _roomHotAvailable = true;
        for (int m = 0; m < 5; m++)
            _active[m] = true;
        SetPrior();
        BuildCdf();
    }

    internal void Configure(bool hardSameRoom, bool hardSync, bool roomHotAvailable = true)
    {
        for (int m = 0; m < 5; m++)
            _active[m] = true;
        _active[5] = hardSameRoom;
        _active[6] = hardSync;
        _roomHotAvailable = roomHotAvailable;
        if (_epochs == 0)
        {
            SetPrior();
            BuildCdf();
        }
        else
        {
            BuildProbabilities(_curZ);
        }
    }

    internal void Begin(
        float[] z, bool hardSameRoom, bool hardSync, bool roomHotAvailable = true)
    {
        Configure(hardSameRoom, hardSync, roomHotAvailable);
        if (!_hasPrev)
        {
            Array.Copy(z, _prevZ, Dim);
            _hasPrev = true;
        }
        Array.Copy(z, _curZ, Dim);
        BuildProbabilities(_curZ);
    }

    /// <summary>Work accounting uses measured ticks in wall-clock mode and detWork otherwise.</summary>
    internal void NoteWork(int arm, bool moved, bool accepted)
    {
        if (!IsAvailable(arm, _roomHotAvailable))
            return;
        _epWork[arm] += (float)_emaTicks[arm];
        if (moved)
            EpochValid++;
        if (!accepted)
            return;
        EpochAccepted++;
        _recentAcc[_recentPos] = (byte)arm;
        _recentPos = (_recentPos + 1) % RecentCap;
        if (_recentCount < RecentCap)
            _recentCount++;
    }

    internal void SetMeasuredCost(int arm, long ticks)
    {
        if ((uint)arm >= Arms)
            return;
        double dt = Math.Max(1, ticks);
        _emaTicks[arm] = 0.95 * _emaTicks[arm] + 0.05 * dt;
    }

    /// <summary>
    /// Direct global-best credit plus 0.15*gain basin-opening credit over the last 8
    /// accepted arms. The winner is excluded and repeated arms get one distinct share.
    /// </summary>
    internal void RecordBreakthrough(int arm, long gain)
    {
        if (gain <= 0)
            return;
        if (IsAvailable(arm, _roomHotAvailable))
            _epCredit[arm] += gain;
        if (_recentCount == 0)
            return;
        int mask = 0;
        int distinct = 0;
        for (int i = 0; i < _recentCount; i++)
        {
            int m = _recentAcc[i];
            if (m == arm || !IsAvailable(m, _roomHotAvailable))
                continue;
            int bit = 1 << m;
            if ((mask & bit) != 0)
                continue;
            mask |= bit;
            distinct++;
        }
        if (distinct == 0)
            return;
        float delayed = 0.15f * gain / distinct;
        for (int m = 0; m < Arms; m++)
            if ((mask & (1 << m)) != 0)
                _epCredit[m] += delayed;
    }

    internal void ObserveEpoch(float[] z, int bestEst, bool roomHotAvailable)
    {
        _roomHotAvailable = roomHotAvailable;
        Span<float> rate = stackalloc float[Arms];
        float sumRate = 0;
        for (int m = 0; m < Arms; m++)
        {
            if (!IsAvailable(m, roomHotAvailable))
                continue;
            _cumCredit[m] = 0.992f * _cumCredit[m] + _epCredit[m];
            _cumWork[m] = 0.992f * _cumWork[m] + _epWork[m];
            rate[m] = _cumCredit[m] / Math.Max(1f, _cumWork[m]);
            sumRate += rate[m];
        }
        if (sumRate > 1e-12f)
        {
            for (int m = 0; m < Arms; m++)
                if (IsAvailable(m, roomHotAvailable))
                    _relRate[m] = rate[m] / sumRate;
        }
        else
        {
            SetPrior();
        }

        int active = ActiveCount(roomHotAvailable);
        float baseRate = active > 0 ? 1f / active : 0f;
        for (int m = 0; m < Arms; m++)
        {
            if (!IsAvailable(m, roomHotAvailable))
                continue;
            float target = _relRate[m] - baseRate;
            float pred = Dot(m, _prevZ);
            float err = target - pred;
            for (int d = 0; d < Dim; d++)
            {
                float w = _w[m, d] + 0.08f * err * _prevZ[d];
                w *= 0.995f;
                _w[m, d] = Math.Clamp(w, -3f, 3f);
            }
            _armEpochs[m]++;
        }
        _epochs++;
        BuildProbabilities(z);
        Array.Copy(z, _prevZ, Dim);
        _hasPrev = true;
        ClearEpoch();
    }

    internal int SampleArm(Random rng)
    {
        int r = rng.Next(1000);
        for (int m = 0; m < Arms; m++)
            if (r < _cdf[m])
                return m;
        for (int m = Arms - 1; m >= 0; m--)
            if (IsAvailable(m, _roomHotAvailable))
                return m;
        return 0;
    }

    internal string ProbabilitySummary()
    {
        var sb = new System.Text.StringBuilder(Arms * 5);
        for (int m = 0; m < Arms; m++)
        {
            if (m > 0)
                sb.Append(',');
            sb.Append((int)Math.Round(_prob[m] * 100));
        }
        return sb.ToString();
    }

    internal string CostSummary()
    {
        double min = double.MaxValue;
        for (int m = 0; m < Arms; m++)
            if (IsAvailable(m, _roomHotAvailable) && _emaTicks[m] < min)
                min = _emaTicks[m];
        if (!(min > 0))
            min = 1;
        var sb = new System.Text.StringBuilder(Arms * 5);
        for (int m = 0; m < Arms; m++)
        {
            if (m > 0)
                sb.Append(',');
            if (!IsAvailable(m, _roomHotAvailable))
                sb.Append('0');
            else
                sb.Append((int)Math.Round(_emaTicks[m] / min));
        }
        return sb.ToString();
    }

    private float Dot(int m, float[] z)
    {
        float sum = 0;
        for (int d = 0; d < Dim; d++)
            sum += _w[m, d] * z[d];
        return sum;
    }

    private void SetPrior()
    {
        float sum = 0;
        for (int m = 0; m < Arms; m++)
        {
            if (!IsAvailable(m, _roomHotAvailable))
            {
                _relRate[m] = 0;
                continue;
            }
            _relRate[m] = 1f / DetWork[m];
            sum += 1f / DetWork[m];
        }
        if (sum <= 0)
            return;
        for (int m = 0; m < Arms; m++)
            if (IsAvailable(m, _roomHotAvailable))
                _relRate[m] /= sum;
    }

    private void BuildProbabilities(float[] z)
    {
        Span<double> score = stackalloc double[Arms];
        Span<double> exp = stackalloc double[Arms];
        int active = ActiveCount(_roomHotAvailable);
        if (active == 0)
            return;
        bool priorPhase = _epochs < 4;
        double max = double.NegativeInfinity;
        for (int m = 0; m < Arms; m++)
        {
            if (!IsAvailable(m, _roomHotAvailable))
            {
                score[m] = double.NegativeInfinity;
                continue;
            }
            if (priorPhase)
            {
                score[m] = _relRate[m];
            }
            else
            {
                double uHat = Math.Tanh(Dot(m, z));
                double ucb = Math.Sqrt(Math.Log(_epochs + 2.0) / (_armEpochs[m] + 1.0));
                score[m] = _relRate[m] + 0.30 * uHat + 0.03 * ucb;
            }
            if (score[m] > max)
                max = score[m];
        }
        double sum = 0;
        for (int m = 0; m < Arms; m++)
        {
            if (!IsAvailable(m, _roomHotAvailable))
            {
                exp[m] = 0;
                continue;
            }
            exp[m] = Math.Exp((score[m] - max) / Tau);
            sum += exp[m];
        }
        float remaining = 1f - PMin * active;
        for (int m = 0; m < Arms; m++)
        {
            if (!IsAvailable(m, _roomHotAvailable))
            {
                _prob[m] = 0;
                continue;
            }
            float q = sum > 0 ? (float)(exp[m] / sum) : 1f / active;
            _prob[m] = PMin + remaining * q;
        }
        float excess = 0;
        int below = 0;
        for (int m = 0; m < Arms; m++)
        {
            if (!IsAvailable(m, _roomHotAvailable))
                continue;
            if (_prob[m] > PMax)
            {
                excess += _prob[m] - PMax;
                _prob[m] = PMax;
            }
            else
            {
                below++;
            }
        }
        if (excess > 0 && below > 0)
        {
            float add = excess / below;
            for (int m = 0; m < Arms; m++)
                if (IsAvailable(m, _roomHotAvailable) && _prob[m] < PMax)
                    _prob[m] += add;
        }
        BuildCdf();
    }

    private bool IsAvailable(int m, bool roomHotAvailable)
        => (uint)m < Arms && _active[m] && (m != 2 || roomHotAvailable);

    private int ActiveCount(bool roomHotAvailable)
    {
        int n = 0;
        for (int m = 0; m < Arms; m++)
            if (IsAvailable(m, roomHotAvailable))
                n++;
        return n;
    }

    private void BuildCdf()
    {
        int lastActive = -1;
        int acc = 0;
        for (int m = 0; m < Arms; m++)
        {
            if (IsAvailable(m, _roomHotAvailable))
            {
                lastActive = m;
                acc += Math.Max(1, (int)Math.Round(_prob[m] * 1000));
            }
            _cdf[m] = acc;
        }
        if (lastActive < 0)
            return;
        int diff = 1000 - acc;
        if (diff != 0)
        {
            _cdf[lastActive] += diff;
            for (int m = lastActive + 1; m < Arms; m++)
                _cdf[m] = 1000;
        }
    }

    private void ClearEpoch()
    {
        Array.Clear(_epCredit);
        Array.Clear(_epWork);
        EpochValid = 0;
        EpochAccepted = 0;
    }
}

internal sealed class ItcJointBurstState
{
    internal const int LahcLength = 10_000;
    internal const int HotRefreshEvery = 256;
    /// <summary>
    /// Reheat after this many <em>evaluated</em> moves (not raw loop iterations, which include
    /// BurstNoMove probes). At 300–380k evals/s this is one deep cycle every ~0.5–0.7 s, not
    /// the 902 restarts a 15k raw-step counter produced on lums.
    /// </summary>
    internal const int ReheatAfterSteps = 200_000;
    internal const int DeterministicStepCap = 4_000;

    // ── Phase 1 (feasibility-first) ──────────────────────────────────────────
    internal const int P1LahcLength = 1_000;
    internal const int P1ReheatAfterSteps = 40_000;
    internal const int P1ConflictRefreshEvery = 64;

    // ── trajectory ───────────────────────────────────────────────────────────
    internal ItcIncrementalEvaluator? Shadow;
    internal int[] BestTime = Array.Empty<int>();
    internal int[] BestRoom = Array.Empty<int>();
    internal int BestEst = int.MinValue;
    internal int[] LahcHist = Array.Empty<int>();
    internal long Steps;
    /// <summary>Raw loop iterations that produced an evaluated move (LAHC index + reheat clock).</summary>
    internal long ValidSteps;
    internal long StepsSinceBest;
    /// <summary>Moves accepted by LAHC (telemetry only).</summary>
    internal long Accepted;

    // ── Phase 1 feasibility state ────────────────────────────────────────────
    internal long[] P1Hist = Array.Empty<long>();
    internal long P1Steps;
    internal long P1SinceBest;
    internal long P1Ms;
    internal long P1Reheats;
    internal long P1Calls;
    internal long P1InfeasStart;
    internal long P1InfeasBest;
    internal long BestInfeas = long.MaxValue;
    internal long BestSoft;
    internal int[] ConflictClasses = Array.Empty<int>();
    internal int ConflictCount;
    internal bool[] ConflictMark = Array.Empty<bool>();
    internal List<int> ConflictScratch = new(256);
    internal List<(int PairIdx, int A, int B)> ConflictPairs = new(32);

    // ── hot-class pool (top-regret 40 % / hot 35 % / uniform 25 %) ───────────
    internal int[] HotClasses = Array.Empty<int>();
    internal int HotCount;
    /// <summary>
    /// Subset of <see cref="HotClasses"/> whose local excess regret is at least
    /// 1.5× the hot-pool average. Filled by the same ascending scan as HotClasses:
    /// deterministic, no sorting and no per-refresh allocation.
    /// </summary>
    internal int[] TopHotClasses = Array.Empty<int>();
    internal int TopHotCount;
    private long[] _hotRegret = Array.Empty<long>();
    internal long DirectTimeSwaps;
    internal long TwoRoomBlockerMoves;

    // ── room-focused pools for Move B / Move E ────────────────────────────────
    internal int[] RoomHotClasses = Array.Empty<int>();
    internal int RoomHotCount;
    internal int[] TopRoomHotClasses = Array.Empty<int>();
    internal int TopRoomHotCount;
    internal int[] HotSameRoomGroups = Array.Empty<int>();
    internal int HotSameRoomGroupCount;
    internal long FixedTimeRoomEvictions;
    internal long GroupRoomChanges;

    // ── online OP:20 micro-policy / JEPA reheat memory ───────────────────────
    internal const int MicroEpochValidSteps = 512;
    internal ItcBurstMicroPolicy MicroPolicy = new();
    internal float[] MicroContext = new float[ItcBurstMicroPolicy.Dim];
    internal long NextMicroEpoch;
    internal long HotRegretSum;
    internal long AvgHotRegret = 1;
    internal float[] EscapeScore = Array.Empty<float>();
    internal int[] EscapeTrials = Array.Empty<int>();
    internal int[] LastReheatCluster = new int[12];
    internal int LastReheatCount;
    internal long LastReheatStep = -1;
    internal int LastReheatBestEst = int.MinValue;
    internal long EscapeWins;
    internal int[][] ReheatClusters =
    {
        new int[12], new int[12], new int[12], new int[12], new int[12],
    };
    internal int[] ReheatClusterCounts = new int[5];
    internal List<int> ReheatScratch = new(16);
    internal HashSet<int> ReheatSeen = new();

    // ── reusable move buffers (no allocation in the loop) ────────────────────
    internal (int ClassIdx, int TimeK, int RoomR)[] MoveOld = Array.Empty<(int, int, int)>();
    internal (int ClassIdx, int TimeK, int RoomR)[] MoveNew = Array.Empty<(int, int, int)>();
    internal int LastMoveCount;
    internal int[] RuinClasses = new int[8];
    internal (int ClassIdx, int TimeK, int RoomR)[] RuinSnap = new (int, int, int)[8];
    internal List<int> Blockers = new(16);
    internal List<int> Blockers2 = new(8);
    internal List<int> RuinList = new(8);
    internal HashSet<int> Ignored = new();
    internal Dictionary<int, int> PendingTimes = new();
    internal DomainValue[] Domains = Array.Empty<DomainValue>();
    internal (int ClassIdx, int TimeK, int RoomR)[] AllStates = Array.Empty<(int, int, int)>();
    internal List<int> Changed = new(64);
    internal List<SlotTracker> CommitTrackers = new(256);

    // ── telemetry (ITC-JOINT-BURST line) ─────────────────────────────────────
    internal long Calls;
    internal long Commits;
    internal long ChangedClasses;
    internal long Reheats;
    internal long TotalSteps;
    internal long TotalMs;
    internal int LastBestEst;
    /// <summary>Dedicated deterministic RNG for OP:20 (see PopulationItcClassJointBurst).</summary>
    internal Random? DeterministicRng;

    internal void Reset()
    {
        Shadow = null;
        BestEst = int.MinValue;
        Steps = 0;
        ValidSteps = 0;
        StepsSinceBest = 0;
        Accepted = 0;
        P1Steps = 0;
        P1SinceBest = 0;
        P1Ms = 0;
        P1Reheats = 0;
        P1Calls = 0;
        P1InfeasStart = 0;
        P1InfeasBest = 0;
        BestInfeas = long.MaxValue;
        BestSoft = 0;
        HotCount = 0;
        TopHotCount = 0;
        DirectTimeSwaps = 0;
        TwoRoomBlockerMoves = 0;
        RoomHotCount = 0;
        TopRoomHotCount = 0;
        HotSameRoomGroupCount = 0;
        FixedTimeRoomEvictions = 0;
        GroupRoomChanges = 0;
        MicroPolicy.Reset();
        NextMicroEpoch = 0;
        HotRegretSum = 0;
        AvgHotRegret = 1;
        LastReheatCount = 0;
        LastReheatStep = -1;
        LastReheatBestEst = int.MinValue;
        EscapeWins = 0;
        Array.Clear(ReheatClusterCounts);
        ReheatScratch.Clear();
        ReheatSeen.Clear();
        Calls = 0;
        Commits = 0;
        ChangedClasses = 0;
        Reheats = 0;
        TotalSteps = 0;
        TotalMs = 0;
        LastBestEst = 0;
        DeterministicRng = null;
        // Class-count-sized arrays are re-created by EnsureCapacity on the next run.
        BestTime = Array.Empty<int>();
        BestRoom = Array.Empty<int>();
        LahcHist = Array.Empty<int>();
        P1Hist = Array.Empty<long>();
        HotClasses = Array.Empty<int>();
        TopHotClasses = Array.Empty<int>();
        _hotRegret = Array.Empty<long>();
        RoomHotClasses = Array.Empty<int>();
        TopRoomHotClasses = Array.Empty<int>();
        HotSameRoomGroups = Array.Empty<int>();
        EscapeScore = Array.Empty<float>();
        EscapeTrials = Array.Empty<int>();
        ConflictClasses = Array.Empty<int>();
        ConflictMark = Array.Empty<bool>();
        ConflictCount = 0;
        MoveOld = Array.Empty<(int, int, int)>();
        MoveNew = Array.Empty<(int, int, int)>();
        AllStates = Array.Empty<(int, int, int)>();
        Domains = Array.Empty<DomainValue>();
        Changed.Clear();
        CommitTrackers.Clear();
    }

    internal void EnsureCapacity(ItcProblemModel model)
    {
        int n = model.ClassCount;
        int maxGroup = 0;
        for (int g = 0; g < model.HardSameRoomMembers.Length; g++)
        {
            int m = model.HardSameRoomMembers[g].Length;
            if (m > maxGroup)
                maxGroup = m;
        }
        int maxSync = 0;
        for (int g = 0; g < model.HardSyncMembers.Length; g++)
        {
            int m = model.HardSyncMembers[g].Length;
            if (m > maxSync)
                maxSync = m;
        }
        int moveCap = Math.Max(8, Math.Max(maxGroup * 2 + 4, maxSync + 4));
        if (BestTime.Length == n && LahcHist.Length == LahcLength &&
            P1Hist.Length == P1LahcLength && ConflictClasses.Length == n &&
            TopHotClasses.Length == n && _hotRegret.Length == n &&
            RoomHotClasses.Length == n && TopRoomHotClasses.Length == n &&
            HotSameRoomGroups.Length == model.HardSameRoomMembers.Length &&
            EscapeScore.Length == n && EscapeTrials.Length == n &&
            MoveOld.Length >= moveCap)
            return;
        BestTime = new int[n];
        BestRoom = new int[n];
        LahcHist = new int[LahcLength];
        P1Hist = new long[P1LahcLength];
        HotClasses = new int[n];
        TopHotClasses = new int[n];
        _hotRegret = new long[n];
        RoomHotClasses = new int[n];
        TopRoomHotClasses = new int[n];
        HotSameRoomGroups = new int[model.HardSameRoomMembers.Length];
        EscapeScore = new float[n];
        EscapeTrials = new int[n];
        ConflictClasses = new int[n];
        ConflictMark = new bool[n];
        ConflictScratch.Capacity = Math.Max(ConflictScratch.Capacity, 512);
        ConflictPairs.Capacity = Math.Max(ConflictPairs.Capacity, 64);
        MoveOld = new (int, int, int)[moveCap];
        MoveNew = new (int, int, int)[moveCap];
        AllStates = new (int, int, int)[n];
        int maxMeetings = 1;
        for (int k = 0; k < model.CandCount; k++)
        {
            int m = model.CandMeetingDays[k].Length;
            if (m > maxMeetings)
                maxMeetings = m;
        }
        Domains = new DomainValue[Math.Max(1, maxMeetings)];
        Changed.Clear();
        CommitTrackers.Clear();
    }

    /// <summary>
    /// Rebuilds the focused class pool from the local excess regret of each class:
    /// time/room penalty above its own floor plus the distribution penalty of every
    /// violated soft pair it belongs to. The top pool is the O(N) subset at or above
    /// 1.5× the hot-pool average (no sorting, ascending scan, deterministic).
    /// </summary>
    internal void RefreshHot(ItcIncrementalEvaluator shadow, ItcProblemModel model)
    {
        int n = model.ClassCount;
        var regret = _hotRegret;
        Array.Clear(regret);
        int roomCount = 0;
        long roomSum = 0;

        for (int ci = 0; ci < n; ci++)
        {
            int k = shadow.GetChosenTime(ci);
            if (k < 0)
                continue;
            long reg = 0;
            long timeExcess = (long)model.CandPenalty[k] - model.MinTimePen[ci];
            if (timeExcess > 0)
                reg += model.WeightTime * timeExcess;
            if (model.HasRoom[ci])
            {
                int r = shadow.GetChosenRoom(ci);
                if (r >= 0)
                {
                    long roomExcess = (long)model.GetClassRoomPen(ci, r) - model.MinRoomPen[ci];
                    if (roomExcess > 0)
                    {
                        reg += model.WeightRoom * roomExcess;
                        if (model.HardSameRoomGroup[ci] < 0 &&
                            model.ClassAllowedRooms[ci].Length > 1)
                        {
                            RoomHotClasses[roomCount++] = ci;
                            roomSum += roomExcess;
                        }
                    }
                }
            }
            regret[ci] = reg;
        }

        // Soft distribution violations are not visible in the time/room totals, so a class
        // that is only "soft-hot" would never enter the focused pool without this pass.
        for (int pIdx = 0; pIdx < model.PairCount; pIdx++)
        {
            if (model.PairHard[pIdx])
                continue;
            long add = model.WeightDist * model.PairPenalty[pIdx];
            if (add <= 0 || !shadow.IsPairViolatedNow(pIdx))
                continue;
            regret[model.PairA[pIdx]] += add;
            regret[model.PairB[pIdx]] += add;
        }

        int count = 0;
        long sum = 0;
        for (int ci = 0; ci < n; ci++)
        {
            if (regret[ci] <= 0)
                continue;
            HotClasses[count++] = ci;
            sum += regret[ci];
        }
        HotCount = count;
        HotRegretSum = sum;
        AvgHotRegret = count > 0 ? Math.Max(1, sum / count) : 1;

        TopHotCount = 0;
        if (count > 0)
        {
            long avgReg = sum / count;
            long threshold = Math.Max(1L, avgReg * 3 / 2);
            for (int i = 0; i < count; i++)
            {
                int ci = HotClasses[i];
                if (regret[ci] >= threshold)
                    TopHotClasses[TopHotCount++] = ci;
            }
        }

        RoomHotCount = roomCount;
        TopRoomHotCount = 0;
        if (roomCount > 0)
        {
            long avgRoom = roomSum / roomCount;
            long roomThreshold = Math.Max(1L, avgRoom * 3 / 2);
            for (int i = 0; i < roomCount; i++)
            {
                int ci = RoomHotClasses[i];
                int r = shadow.GetChosenRoom(ci);
                long roomExcess = r >= 0
                    ? (long)model.GetClassRoomPen(ci, r) - model.MinRoomPen[ci]
                    : 0;
                if (roomExcess >= roomThreshold)
                    TopRoomHotClasses[TopRoomHotCount++] = ci;
            }
        }

        // HardSameRoom groups whose current total room penalty is above the cheapest
        // common-room sum. At most ~102 groups, one ascending pass, no allocation.
        HotSameRoomGroupCount = 0;
        for (int g = 0; g < model.HardSameRoomMembers.Length; g++)
        {
            var common = model.HardSameRoomCommonRooms[g];
            if (common.Length == 0)
                continue;
            var members = model.HardSameRoomMembers[g];
            long minSum = 0;
            for (int i = 0; i < members.Length; i++)
                minSum += model.GetClassRoomPen(members[i], common[0]);
            long curSum = 0;
            bool missing = false;
            for (int i = 0; i < members.Length; i++)
            {
                int r = shadow.GetChosenRoom(members[i]);
                if (r < 0)
                {
                    missing = true;
                    break;
                }
                curSum += model.GetClassRoomPen(members[i], r);
            }
            if (missing || curSum > minSum)
                HotSameRoomGroups[HotSameRoomGroupCount++] = g;
        }
    }

    internal long GetHotRegret(int ci)
        => (uint)ci < (uint)_hotRegret.Length ? _hotRegret[ci] : 0;

    /// <summary>
    /// One O(N) context refresh per 512 valid steps (never inside the hot move loop).
    /// Shares are the same quantities the macro JEPA controller sees, at burst scale.
    /// </summary>
    internal void BuildMicroContext(ItcIncrementalEvaluator shadow, ItcProblemModel model)
    {
        int n = model.ClassCount;
        long timeCost = 0;
        long roomCost = 0;
        for (int ci = 0; ci < n; ci++)
        {
            int k = shadow.GetChosenTime(ci);
            if (k < 0)
                continue;
            timeCost += model.WeightTime * model.CandPenalty[k];
            if (model.HasRoom[ci])
            {
                int r = shadow.GetChosenRoom(ci);
                if (r >= 0)
                    roomCost += model.WeightRoom * model.GetClassRoomPen(ci, r);
            }
        }
        long soft = shadow.CurrentSoftCost();
        long distCost = Math.Max(0, soft - timeCost - roomCost);
        long totalCost = Math.Max(1, timeCost + roomCost + distCost);
        var z = MicroContext;
        z[0] = timeCost / (float)totalCost;
        z[1] = roomCost / (float)totalCost;
        z[2] = distCost / (float)totalCost;
        z[3] = HotCount / (float)Math.Max(1, n);
        z[4] = RoomHotCount / (float)Math.Max(1, n);
        z[5] = Math.Min(1f, StepsSinceBest / (float)ReheatAfterSteps);
        z[6] = MicroPolicy.EpochAcceptRate;
        z[7] = 1f;
    }

    internal void ObserveMicroEpoch(ItcIncrementalEvaluator shadow, ItcProblemModel model)
    {
        BuildMicroContext(shadow, model);
        MicroPolicy.ObserveEpoch(MicroContext, BestEst, RoomFocusAvailable(model));
        if (LastReheatCount > 0 && LastReheatStep >= 0 &&
            ValidSteps - LastReheatStep > 50_000)
        {
            for (int i = 0; i < LastReheatCount; i++)
            {
                int ci = LastReheatCluster[i];
                if ((uint)ci < (uint)EscapeScore.Length)
                    EscapeScore[ci] *= 0.85f;
            }
            LastReheatCount = 0;
        }
    }

    /// <summary>Delayed reheat credit: only a breakthrough within 50k valid steps pays.</summary>
    internal void NoteBestForEscape()
    {
        if (LastReheatCount <= 0 || LastReheatStep < 0 ||
            LastReheatBestEst == int.MinValue)
            return;
        if (ValidSteps - LastReheatStep > 50_000)
        {
            LastReheatCount = 0;
            return;
        }
        long gain = BestEst - LastReheatBestEst;
        if (gain <= 0)
            return;
        float scale = Math.Max(100f, 0.01f * (1_000_000 - BestEst));
        float gainNorm = Math.Clamp(gain / scale, 0.05f, 1f);
        for (int i = 0; i < LastReheatCount; i++)
        {
            int ci = LastReheatCluster[i];
            if ((uint)ci < (uint)EscapeScore.Length)
                EscapeScore[ci] = 0.8f * EscapeScore[ci] + 0.2f * gainNorm;
        }
        EscapeWins++;
        LastReheatCount = 0;
        LastReheatBestEst = BestEst;
    }

    /// <summary>
    /// Five deterministic candidate clusters around top/room-hot anchors. Score mixes
    /// local regret, prior escape success and a UCB-style novelty bonus.
    /// </summary>
    internal int SelectReheatCluster(
        ItcIncrementalEvaluator shadow, ItcProblemModel model, Random rng)
    {
        int bestIdx = -1;
        double bestScore = double.MinValue;
        for (int c = 0; c < ReheatClusters.Length; c++)
        {
            int[] cluster = ReheatClusters[c];
            int count = BuildReheatCluster(shadow, model, rng, c, cluster);
            ReheatClusterCounts[c] = count;
            if (count < 2 || count > cluster.Length)
                continue;
            double reg = 0, esc = 0, trials = 0;
            for (int i = 0; i < count; i++)
            {
                int ci = cluster[i];
                reg += GetHotRegret(ci);
                esc += (uint)ci < (uint)EscapeScore.Length ? EscapeScore[ci] : 0;
                trials += (uint)ci < (uint)EscapeTrials.Length ? EscapeTrials[ci] : 0;
            }
            reg /= count;
            esc /= count;
            trials /= count;
            double score = reg / Math.Max(1, AvgHotRegret)
                + 0.5 * esc
                + 0.35 / Math.Sqrt(1.0 + trials);
            if (score > bestScore)
            {
                bestScore = score;
                bestIdx = c;
            }
        }
        if (bestIdx < 0)
            return 0;

        int chosen = ReheatClusterCounts[bestIdx];
        Array.Copy(ReheatClusters[bestIdx], LastReheatCluster, chosen);
        LastReheatCount = chosen;
        LastReheatStep = ValidSteps;
        LastReheatBestEst = BestEst;
        for (int i = 0; i < chosen; i++)
        {
            int ci = LastReheatCluster[i];
            if ((uint)ci < (uint)EscapeTrials.Length)
                EscapeTrials[ci]++;
        }
        return chosen;
    }

    private int BuildReheatCluster(
        ItcIncrementalEvaluator shadow, ItcProblemModel model, Random rng, int slot, int[] cluster)
    {
        int n = model.ClassCount;
        if (n == 0)
            return 0;
        int anchor = slot switch
        {
            0 or 1 when TopHotCount > 0 => TopHotClasses[rng.Next(TopHotCount)],
            2 when TopRoomHotCount > 0 => TopRoomHotClasses[rng.Next(TopRoomHotCount)],
            3 when HotCount > 0 => HotClasses[rng.Next(HotCount)],
            _ => rng.Next(n),
        };
        int count = 0;
        ReheatSeen.Clear();
        AddClusterClass(cluster, ref count, anchor);
        ReheatSeen.Add(anchor);

        int r = shadow.GetChosenRoom(anchor);
        if (r >= 0)
        {
            ReheatScratch.Clear();
            shadow.CollectClassesInRoom(r, ReheatScratch, ReheatSeen,
                Math.Min(7, cluster.Length - count));
            for (int i = 0; i < ReheatScratch.Count && count < cluster.Length; i++)
                AddClusterClass(cluster, ref count, ReheatScratch[i]);
        }

        int start = model.AdjOff[anchor];
        int end = model.AdjOff[anchor + 1];
        for (int idx = start; idx < end && count < cluster.Length; idx++)
        {
            int pIdx = model.AdjPairs[idx];
            int other = model.PairA[pIdx] == anchor ? model.PairB[pIdx] : model.PairA[pIdx];
            if (other == anchor || ReheatSeen.Contains(other))
                continue;
            ReheatSeen.Add(other);
            AddClusterClass(cluster, ref count, other);
        }
        return count;
    }

    private static void AddClusterClass(int[] cluster, ref int count, int ci)
    {
        if (ci < 0 || count >= cluster.Length)
            return;
        for (int i = 0; i < count; i++)
            if (cluster[i] == ci)
                return;
        cluster[count++] = ci;
    }

    internal string MicroSummary()
        => $"p=[{MicroPolicy.ProbabilitySummary()}] cost=[{MicroPolicy.CostSummary()}] " +
           $"ep={MicroPolicy.Epochs} escWins={EscapeWins}/{Reheats}";

    internal bool RoomFocusAvailable(ItcProblemModel model)
        => RoomHotCount > 0 && (long)RoomHotCount * 100 >= model.ClassCount;

    /// <summary>
    /// Rebuilds the Phase-1 conflict pool: room-overlap classes, violated hard SameRoom
    /// pairs and hard non-room (time) violations. Refreshed every
    /// <see cref="P1ConflictRefreshEvery"/> steps and whenever the best infeasibility drops.
    /// </summary>
    internal void RefreshConflicts(ItcIncrementalEvaluator shadow, ItcProblemModel model)
    {
        var mark = ConflictMark;
        Array.Clear(mark);
        int count = 0;

        ConflictScratch.Clear();
        shadow.CollectRoomConflictedClasses(ConflictScratch, 512);
        for (int i = 0; i < ConflictScratch.Count; i++)
            AddConflict(ConflictScratch[i], ref count);

        ConflictPairs.Clear();
        shadow.CollectViolatedHardSameRoomPairs(ConflictPairs, 512);
        for (int i = 0; i < ConflictPairs.Count; i++)
        {
            AddConflict(ConflictPairs[i].A, ref count);
            AddConflict(ConflictPairs[i].B, ref count);
        }

        ConflictScratch.Clear();
        shadow.CollectHardDistViolatedClasses(ConflictScratch, 512);
        for (int i = 0; i < ConflictScratch.Count; i++)
            AddConflict(ConflictScratch[i], ref count);

        ConflictCount = Math.Min(count, ConflictClasses.Length);
    }

    private void AddConflict(int ci, ref int count)
    {
        if (ci < 0 || ci >= ConflictMark.Length || ConflictMark[ci])
            return;
        ConflictMark[ci] = true;
        if (count < ConflictClasses.Length)
            ConflictClasses[count] = ci;
        count++;
    }

    internal bool IsConflictClass(int ci)
        => ci >= 0 && ci < ConflictMark.Length && ConflictMark[ci];

    internal string Summary()
    {
        long estsPerSec = TotalMs > 0 ? TotalSteps * 1000 / TotalMs : 0;
        return $"calls={Calls} steps={TotalSteps} validSteps={ValidSteps} acc={Accepted} " +
               $"evalsPerSec={estsPerSec} commits={Commits} changedCls={ChangedClasses} " +
               $"reheats={Reheats} bestEst={LastBestEst} ms={TotalMs} " +
               $"p1Steps={P1Steps} p1Infeas={P1InfeasStart}->{P1InfeasBest} p1Ms={P1Ms} " +
               $"p1Reheats={P1Reheats} topHot={TopHotCount}/{HotCount} " +
               $"roomHot={TopRoomHotCount}/{RoomHotCount} sameRoomHot={HotSameRoomGroupCount} " +
               $"timeSwap={DirectTimeSwaps} twoRoom={TwoRoomBlockerMoves} " +
               $"roomEvict={FixedTimeRoomEvictions} groupRoom={GroupRoomChanges}";
    }
}
