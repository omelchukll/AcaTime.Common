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

    // ── hot-class pool (68 % focused / 32 % uniform) ─────────────────────────
    internal int[] HotClasses = Array.Empty<int>();
    internal int HotCount;
    private bool[] _hotMark = Array.Empty<bool>();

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
        HotCount = 0;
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
        HotClasses = Array.Empty<int>();
        _hotMark = Array.Empty<bool>();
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
        if (BestTime.Length == n && LahcHist.Length == LahcLength)
            return;
        BestTime = new int[n];
        BestRoom = new int[n];
        LahcHist = new int[LahcLength];
        HotClasses = new int[n];
        _hotMark = new bool[n];
        MoveOld = new (int, int, int)[8];
        MoveNew = new (int, int, int)[8];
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
    /// Rebuilds the focused class pool: classes with excess time penalty, excess room penalty,
    /// or an endpoint of a violated soft distribution pair. Refreshed every
    /// <see cref="HotRefreshEvery"/> steps (and on a new best), never inside a move.
    /// </summary>
    internal void RefreshHot(ItcIncrementalEvaluator shadow, ItcProblemModel model)
    {
        int n = model.ClassCount;
        var mark = _hotMark;
        Array.Clear(mark);

        for (int ci = 0; ci < n; ci++)
        {
            int k = shadow.GetChosenTime(ci);
            if (k < 0)
                continue;
            if (model.CandPenalty[k] > model.MinTimePen[ci])
            {
                mark[ci] = true;
                continue;
            }
            if (model.HasRoom[ci])
            {
                int r = shadow.GetChosenRoom(ci);
                if (r >= 0 && model.GetClassRoomPen(ci, r) > model.MinRoomPen[ci])
                {
                    mark[ci] = true;
                    continue;
                }
            }
        }

        // Soft distribution violations are not visible in the time/room totals, so a class
        // that is only "soft-hot" would never enter the focused pool without this pass.
        for (int pIdx = 0; pIdx < model.PairCount; pIdx++)
        {
            if (model.PairHard[pIdx])
                continue;
            if (!shadow.IsPairViolatedNow(pIdx))
                continue;
            mark[model.PairA[pIdx]] = true;
            mark[model.PairB[pIdx]] = true;
        }

        int count = 0;
        for (int ci = 0; ci < n; ci++)
            if (mark[ci])
                HotClasses[count++] = ci;
        HotCount = count;
    }

    internal string Summary()
    {
        long estsPerSec = TotalMs > 0 ? TotalSteps * 1000 / TotalMs : 0;
        return $"calls={Calls} steps={TotalSteps} validSteps={ValidSteps} acc={Accepted} " +
               $"evalsPerSec={estsPerSec} commits={Commits} changedCls={ChangedClasses} " +
               $"reheats={Reheats} bestEst={LastBestEst} ms={TotalMs}";
    }
}
