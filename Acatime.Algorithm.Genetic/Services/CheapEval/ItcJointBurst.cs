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
