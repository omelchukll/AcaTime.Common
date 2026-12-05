using System.Diagnostics;
using AcaTime.Algorithm.Genetic.Diagnostics;
using AcaTime.Algorithm.Genetic.Services.CheapEval;
using AcaTime.Algorithm.Genetic.Utils;
using AcaTime.ScheduleCommon.Models.Calc;

namespace AcaTime.Algorithm.Genetic.Models.Genetic;

public partial class Individual
{
    private readonly record struct LnsCliquePattern(uint DaysOrWeeks, int Start, int Length);

    internal static long LnsCalls, LnsUnitWins, LnsCliqueWins, LnsRuinWins, LnsTotalGain, LnsVirtualRejects, LnsTicks;

    /// <summary>
    /// Opt-in (ITC_DIAG_CONF=1) move-generation counters. They answer the
    /// H1/H2 question without touching the search itself: how many candidate
    /// domains an operator really tries, how many die because the time slot is
    /// fine but no room is free (H1 = room blocking), how many die on hard
    /// time cliques, and how many die because the move simply does not pay
    /// (H2 = neighbourhood/cost). Every counter is guarded by
    /// <see cref="Enabled"/>, so the default path costs one predictable branch.
    /// </summary>
    internal static class ItcMoveDiag
    {
        internal static readonly bool Enabled =
            Environment.GetEnvironmentVariable("ITC_DIAG_CONF") == "1";

        private const int OpSlots = 16;
        private const int UnknownSlot = 15;

        private static readonly long[] TriedArr = new long[OpSlots];
        private static readonly long[] NoDomainArr = new long[OpSlots];
        private static readonly long[] RoomBlockedArr = new long[OpSlots];
        private static readonly long[] HardBlockedArr = new long[OpSlots];
        private static readonly long[] CostArr = new long[OpSlots];
        private static readonly long[] ImprovedArr = new long[OpSlots];
        private static readonly long[] NeutralArr = new long[OpSlots];
        private static readonly long[] WorseArr = new long[OpSlots];

        [ThreadStatic] private static int _opTag;

        /// <summary>Operator currently running on this thread (set by the OP dispatcher).</summary>
        internal static int OpTag
        {
            get => _opTag;
            set => _opTag = value;
        }

        private static int Slot => (_opTag >= 0 && _opTag < OpSlots) ? _opTag : UnknownSlot;

        internal static void Reset()
        {
            Array.Clear(TriedArr);
            Array.Clear(NoDomainArr);
            Array.Clear(RoomBlockedArr);
            Array.Clear(HardBlockedArr);
            Array.Clear(CostArr);
            Array.Clear(ImprovedArr);
            Array.Clear(NeutralArr);
            Array.Clear(WorseArr);
        }

        internal static void Tried(int n = 1)
        {
            if (Enabled) Interlocked.Add(ref TriedArr[Slot], n);
        }

        internal static void NoDomain(int n = 1)
        {
            if (Enabled) Interlocked.Add(ref NoDomainArr[Slot], n);
        }

        internal static void RoomBlocked(int n = 1)
        {
            if (Enabled) Interlocked.Add(ref RoomBlockedArr[Slot], n);
        }

        internal static void HardBlocked(int n = 1)
        {
            if (Enabled) Interlocked.Add(ref HardBlockedArr[Slot], n);
        }

        internal static void CostRejected(int n = 1)
        {
            if (Enabled) Interlocked.Add(ref CostArr[Slot], n);
        }

        /// <summary>Records the realised outcome of one finished operator call.</summary>
        internal static void Outcome(int delta)
        {
            if (!Enabled) return;
            int slot = Slot;
            if (delta > 0) Interlocked.Increment(ref ImprovedArr[slot]);
            else if (delta < 0) Interlocked.Increment(ref WorseArr[slot]);
            else Interlocked.Increment(ref NeutralArr[slot]);
        }

        internal static string Summary()
        {
            var sb = new System.Text.StringBuilder(512);
            long tt = 0, tn = 0, tr = 0, th = 0, tc = 0, ti = 0, tnu = 0, tw = 0;
            for (int op = 0; op < OpSlots; op++)
            {
                long tried = Interlocked.Read(ref TriedArr[op]);
                long noDom = Interlocked.Read(ref NoDomainArr[op]);
                long roomB = Interlocked.Read(ref RoomBlockedArr[op]);
                long hardB = Interlocked.Read(ref HardBlockedArr[op]);
                long cost = Interlocked.Read(ref CostArr[op]);
                long imp = Interlocked.Read(ref ImprovedArr[op]);
                long neu = Interlocked.Read(ref NeutralArr[op]);
                long wor = Interlocked.Read(ref WorseArr[op]);
                if ((tried | noDom | roomB | hardB | cost | imp | neu | wor) == 0)
                    continue;
                tt += tried; tn += noDom; tr += roomB; th += hardB; tc += cost;
                ti += imp; tnu += neu; tw += wor;
                sb.Append($" op{op}:tried={tried},noDomain={noDom},roomBlocked={roomB},hardBlocked={hardB},cost={cost},imp={imp},neu={neu},worse={wor}");
            }
            if (sb.Length == 0)
                return "triedCandidates=0 (no ITC move generation ran)";
            sb.Append(" | totals:tried=").Append(tt)
              .Append(",noDomain=").Append(tn)
              .Append(",roomBlocked=").Append(tr)
              .Append(",hardBlocked=").Append(th)
              .Append(",cost=").Append(tc)
              .Append(",imp=").Append(ti)
              .Append(",neu=").Append(tnu)
              .Append(",worse=").Append(tw);
            return sb.ToString();
        }
    }

    internal static void ResetItcLnsProfiling()
    {
        Interlocked.Exchange(ref LnsCalls, 0);
        Interlocked.Exchange(ref LnsUnitWins, 0);
        Interlocked.Exchange(ref LnsCliqueWins, 0);
        Interlocked.Exchange(ref LnsRuinWins, 0);
        Interlocked.Exchange(ref LnsTotalGain, 0);
        Interlocked.Exchange(ref LnsVirtualRejects, 0);
        Interlocked.Exchange(ref LnsTicks, 0);
    }

    internal static string ItcLnsTelemetrySummary()
    {
        long calls = Interlocked.Read(ref LnsCalls);
        double ms = Interlocked.Read(ref LnsTicks) * 1000.0 / Stopwatch.Frequency;
        double perCall = calls > 0 ? ms / calls : 0.0;
        return $"calls={calls} wins(u={Interlocked.Read(ref LnsUnitWins)} c={Interlocked.Read(ref LnsCliqueWins)} r={Interlocked.Read(ref LnsRuinWins)}) gain={Interlocked.Read(ref LnsTotalGain)} vRej={Interlocked.Read(ref LnsVirtualRejects)} ms={ms:F1} ({perCall:F2}ms/call)";
    }

    // Stage 2.1 trace target for the currently running macro attempt
    // (set at the mode call sites only when a tracer is active).
    private ItcMacroLnsTracer.MacroTarget _lnsTraceTarget;

    internal Individual? TryItcMacroLns(
        int maxEvict = 12,
        int acceptFloor = int.MinValue,
        ConflictMemory? cbs = null,
        bool mutateInPlace = false,
        ItcMacroLnsTracer? tracer = null,
        Func<long, bool>? skipTarget = null,
        List<long>? triedTargets = null)
    {
        var eval = _itcEvaluator;
        if (eval == null)
            return null;

        long t0 = Stopwatch.GetTimestamp();
        Interlocked.Increment(ref LnsCalls);
        try
        {
            if (!isInit)
                PreparePrivateGeneticCache();
            EnsureConflictIndexes();

            var sw = Stopwatch.StartNew();
            const long CallBudgetMs = 25;
            const int ReinsertNodeCap = 200;

            var model = eval.Model;
            int before = currentEstimation == int.MinValue ? Estimate() : currentEstimation;
            bool allowBarrier = acceptFloor > int.MinValue && acceptFloor < before;

            var topClasses = new List<(int ClassIdx, long Regret)>(128);
            var topCliques = new List<(int CliqueIdx, long WCost)>(32);
            eval.CollectLiveHotspots(topClasses, topCliques);
            if (topClasses.Count == 0 && topCliques.Count == 0)
                return null;

            // Stage 2.1: trace this OP:14 call (no-op when tracer is null).
            long traceCallSeq = tracer?.BeginCall(
                before, topClasses.Count, topCliques.Count,
                model.ClassCount, model.SoftCliqueCount,
                Interlocked.Read(ref LnsCalls),
                Interlocked.Read(ref LnsUnitWins) + Interlocked.Read(ref LnsCliqueWins) +
                Interlocked.Read(ref LnsRuinWins)) ?? -1L;
            int traceAttempts = 0;

            var cache = new LocalQueryCache();
            cache.Reset(this);

            int bestAfter = int.MinValue;
            int bestWinMode = 0; // 1=unit, 2=clique, 3=ruin
            int bestBarrierAfter = int.MinValue;
            List<SlotTracker>? bestTouched = null;
            List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>? bestOrig = null;
            List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>? bestApplied = null;
            (int ClassIdx, int TimeK, int RoomR)[]? bestOrigEvalStates = null;
            List<SlotTracker>? bestBarrierTouched = null;
            List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>? bestBarrierOrig = null;
            List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>? bestBarrierApplied = null;
            (int ClassIdx, int TimeK, int RoomR)[]? bestBarrierOrigEvalStates = null;

            void ConsiderCandidate(
                int mode,
                int after,
                List<SlotTracker> touched,
                List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)> trialOrig,
                (int ClassIdx, int TimeK, int RoomR)[] trialOrigEvalStates)
            {
                // Stage 2.1: log every macro attempt (including the ~99% that
                // return reward=0). Read-only; the trial state is applied at
                // this point, so delta reflects the actual landing state.
                if (tracer != null)
                {
                    var t = _lnsTraceTarget;
                    t.Mode = mode;
                    t.Delta = after - before;
                    t.IsWin = after > before;
                    // Post-attempt target view: the trial is applied at this
                    // point, so these reflect the actual landing state.
                    if (t.Mode == 2 && t.CliqueIdx >= 0)
                        t.PostCliqueVios = eval.CliqueViosNow(t.CliqueIdx);
                    else if (t.AnchorCi >= 0)
                        t.PostRegret = eval.ClassRegretNow(t.AnchorCi);
                    tracer.WriteAttempt(traceCallSeq, t);
                    traceAttempts++;
                }

                if (!HasClusterTrackerMoved(touched, trialOrig))
                    return;

                if (after > before && after > bestAfter)
                {
                    bestAfter = after;
                    bestWinMode = mode;
                    bestTouched = touched;
                    bestOrig = trialOrig;
                    bestApplied = CaptureTouchedSnapshot(touched);
                    bestOrigEvalStates = trialOrigEvalStates;
                }
                else if (allowBarrier &&
                         bestAfter == int.MinValue &&
                         after >= acceptFloor &&
                         after < before &&
                         after > bestBarrierAfter)
                {
                    bestBarrierAfter = after;
                    bestBarrierTouched = touched;
                    bestBarrierOrig = trialOrig;
                    bestBarrierApplied = CaptureTouchedSnapshot(touched);
                    bestBarrierOrigEvalStates = trialOrigEvalStates;
                }
            }

            {
                using var scanGuard = BeginScanVerifyGuard();

                // ── Mode 1: High-Regret Coupled-Unit Moves ─────────────────────────
                if (topClasses.Count > 0 && sw.ElapsedMilliseconds < CallBudgetMs)
                {
                    var pickedUnits = new HashSet<int>();
                    int[] targets = SelectWeightedClasses(topClasses, 3, new[] { 12, 32, 32 });
                    foreach (int ci in targets)
                    {
                        if (sw.ElapsedMilliseconds >= CallBudgetMs) break;
                        if (skipTarget != null && skipTarget(ci))
                            continue; // Крок 2: cooldown нещодавно проваленого таргета
                        triedTargets?.Add(ci);
                        int unitKey = model.HardSyncGroup[ci] >= 0 ? -(model.HardSyncGroup[ci] + 1) : ci;
                        if (!pickedUnits.Add(unitKey)) continue;

                        int curK = eval.GetChosenTime(ci);
                        if (curK < 0) continue;
                        var ft = eval.GetClassFirstTracker(ci);
                        if (ft == null || ft.AvailableDomains.Count <= 1) continue;

                        int[] unit = GetHardSyncUnit(model, ci);
                        var unitSet = new HashSet<int>(unit);
                        if (tracer != null)
                            _lnsTraceTarget = ItcMacroLnsTracer.MacroTargetFeatures.Unit(
                                eval, model, ci, unit, topClasses, before);

                        if (unit.Length == 1)
                        {
                            // Rank candidate domains of primary class ci by local soft score.
                            var ciDoms = RankClassDomainsByLocalScore(
                                eval, model, ci, ft, curK, unitSet, maxKeep: 8,
                                maxEvict: maxEvict, penalizeBusyRoomHeavy: false);
                            foreach (var (kCi, domCi, _) in ciDoms)
                            {
                                if (sw.ElapsedMilliseconds >= CallBudgetMs) break;
                                var targetCands = new Dictionary<int, (int CandK, DomainValue Dom)>
                                {
                                    [ci] = (kCi, domCi)
                                };
                                TryMoveCoupledUnitsWithEviction(
                                    eval, model, targetCands, cache, maxEvict, ReinsertNodeCap, sw, CallBudgetMs,
                                    mode: 1, before, ConsiderCandidate);
                            }
                        }
                        else
                        {
                            var completions = FindCompatibleUnitAssignments(
                                eval, model, unit, unitSet, pendingTimes: null,
                                pinnedClass: -1, pinnedCandK: -1, pinnedDom: null,
                                maxJoint: 8, requireZeroBlockers: false,
                                domainCapPerMember: 64, dfsNodeBudget: 512, maxEvict: maxEvict,
                                skipCurrentIdentity: true);
                            foreach (var joint in completions)
                            {
                                if (sw.ElapsedMilliseconds >= CallBudgetMs) break;
                                TryMoveCoupledUnitsWithEviction(
                                    eval, model, joint, cache, maxEvict, ReinsertNodeCap, sw, CallBudgetMs,
                                    mode: 1, before, ConsiderCandidate);
                            }
                        }
                    }
                }

                // ── Mode 2: Soft-Clique Consensus Alignment ────────────────────────
                if (topCliques.Count > 0 && sw.ElapsedMilliseconds < CallBudgetMs)
                {
                    int cliqueIdx = SelectWeightedClique(topCliques);
                    if (cliqueIdx >= 0)
                    {
                        if (skipTarget != null && skipTarget(-(cliqueIdx + 1L)))
                            cliqueIdx = -1;
                    }
                    if (cliqueIdx >= 0)
                    {
                        triedTargets?.Add(-(cliqueIdx + 1L));
                        var pt = model.SoftCliqueType[cliqueIdx];
                        if (pt == ItcPairType.SameRoom)
                        {
                            if (tracer != null)
                                _lnsTraceTarget = ItcMacroLnsTracer.MacroTargetFeatures.Clique(
                                    eval, model, cliqueIdx, -1, topCliques, before);
                            RunSameRoomCliqueAlignment(
                                eval, model, cliqueIdx, cache, maxEvict, ReinsertNodeCap, sw, CallBudgetMs,
                                before, ConsiderCandidate);
                        }
                        else if (pt is ItcPairType.SameDays or ItcPairType.SameTime or ItcPairType.SameStart or ItcPairType.SameWeeks)
                        {
                            int siblingIdx = FindSiblingTimeClique(model, topCliques, cliqueIdx, pt);
                            if (tracer != null)
                                _lnsTraceTarget = ItcMacroLnsTracer.MacroTargetFeatures.Clique(
                                    eval, model, cliqueIdx, siblingIdx, topCliques, before);
                            RunTimeCliqueConsensusAlignment(
                                eval, model, cliqueIdx, siblingIdx, cache, maxEvict, ReinsertNodeCap, sw, CallBudgetMs,
                                before, ConsiderCandidate);
                        }
                    }
                }

                // ── Mode 3: Coupled-Hotspot Subproblem Ruin-and-Repair ─────────────
                if (topClasses.Count > 0 && sw.ElapsedMilliseconds < CallBudgetMs &&
                    (bestAfter <= before || _random.NextDouble() < 0.25))
                {
                    int anchor = SelectWeightedSingleClass(topClasses, topLimit: 16);
                    if (anchor >= 0 && skipTarget != null && skipTarget(anchor))
                        anchor = -1;
                    if (anchor >= 0)
                    {
                        triedTargets?.Add(anchor);
                        if (tracer != null)
                            _lnsTraceTarget = ItcMacroLnsTracer.MacroTargetFeatures.Anchor(
                                eval, model, anchor, topClasses, before);
                        RunCoupledSubproblemRuin(
                            eval, model, anchor, cache, maxEvict, sw, CallBudgetMs, before, ConsiderCandidate);
                    }
                }
            }

            List<SlotTracker> winTouched;
            List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)> winOrig;
            List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)> winApplied;
            (int ClassIdx, int TimeK, int RoomR)[] winOrigEvalStates;
            int winMode;
            bool isWin;

            if (bestApplied != null && bestTouched != null && bestOrig != null && bestOrigEvalStates != null)
            {
                winTouched = bestTouched;
                winOrig = bestOrig;
                winApplied = bestApplied;
                winOrigEvalStates = bestOrigEvalStates;
                winMode = bestWinMode;
                isWin = true;
            }
            else if (bestBarrierApplied != null && bestBarrierTouched != null && bestBarrierOrig != null && bestBarrierOrigEvalStates != null)
            {
                winTouched = bestBarrierTouched;
                winOrig = bestBarrierOrig;
                winApplied = bestBarrierApplied;
                winOrigEvalStates = bestBarrierOrigEvalStates;
                winMode = 0;
                isWin = false;
            }
            else
            {
                tracer?.EndCall(traceCallSeq, traceAttempts, sw.ElapsedMilliseconds, 0, 0, false);
                return null;
            }

            RestoreTouchedSnapshot(winTouched, winApplied);
            int finalEst = Estimate();
            var (shiftBlocker, shiftPrevRoom) = eval.CaptureLastShift();
            bool allAssigned = Slots.Values.All(x => x.IsAssigned);
            bool accepted = allAssigned && (finalEst > before || (allowBarrier && finalEst >= acceptFloor));

            if (!accepted)
            {
                if (isWin)
                    Interlocked.Increment(ref LnsVirtualRejects);
                tracer?.EndCall(traceCallSeq, traceAttempts, sw.ElapsedMilliseconds,
                    finalEst - before, winMode, isWin);
                RestoreTouchedSnapshot(winTouched, winOrig);
                eval.RestoreClassStatesExact(winOrigEvalStates);
                eval.TryRevertRoomShift(shiftBlocker, shiftPrevRoom);
                currentEstimation = before;
                return null;
            }

            if (finalEst > before)
            {
                Interlocked.Add(ref LnsTotalGain, finalEst - before);
                if (winMode == 1) Interlocked.Increment(ref LnsUnitWins);
                else if (winMode == 2) Interlocked.Increment(ref LnsCliqueWins);
                else if (winMode == 3) Interlocked.Increment(ref LnsRuinWins);

                if (cbs != null)
                {
                    var seenGs = new HashSet<long>();
                    foreach (var t in winTouched)
                    {
                        var gsId = t.ScheduleSlot.GroupSubject.Id;
                        if (seenGs.Add(gsId))
                            cbs.RecordImprovement(gsId);
                    }
                }
            }

            tracer?.EndCall(traceCallSeq, traceAttempts, sw.ElapsedMilliseconds,
                finalEst - before, finalEst > before ? winMode : 0, false);

            if (mutateInPlace && finalEst >= before)
            {
                currentEstimation = finalEst;
                return this;
            }

            var result = CloneHelper.clone(this);
            result.currentEstimation = finalEst;
            RestoreTouchedSnapshot(winTouched, winOrig);
            eval.RestoreClassStatesExact(winOrigEvalStates);
            eval.TryRevertRoomShift(shiftBlocker, shiftPrevRoom);
            currentEstimation = before;
            return result;
        }
        finally
        {
            Interlocked.Add(ref LnsTicks, Stopwatch.GetTimestamp() - t0);
        }
    }

    private static int[] GetHardSyncUnit(ItcProblemModel model, int ci)
    {
        int g = model.HardSyncGroup[ci];
        return g >= 0 ? model.HardSyncMembers[g] : new[] { ci };
    }

    private int[] SelectWeightedClasses(
        List<(int ClassIdx, long Regret)> topClasses,
        int count,
        int[] poolLimits)
    {
        var chosen = new List<int>(count);
        var used = new HashSet<int>();
        for (int slot = 0; slot < count; slot++)
        {
            int limit = Math.Min(poolLimits[Math.Min(slot, poolLimits.Length - 1)], topClasses.Count);
            if (limit <= 0) break;
            long totalW = 0;
            for (int i = 0; i < limit; i++)
            {
                if (!used.Contains(topClasses[i].ClassIdx))
                    totalW += Math.Max(1L, topClasses[i].Regret);
            }
            if (totalW <= 0) break;
            long pick = (long)(_random.NextDouble() * totalW);
            long acc = 0;
            int pickedCi = -1;
            for (int i = 0; i < limit; i++)
            {
                if (used.Contains(topClasses[i].ClassIdx)) continue;
                acc += Math.Max(1L, topClasses[i].Regret);
                pickedCi = topClasses[i].ClassIdx;
                if (acc >= pick) break;
            }
            if (pickedCi >= 0)
            {
                used.Add(pickedCi);
                chosen.Add(pickedCi);
            }
        }
        return chosen.ToArray();
    }

    private int SelectWeightedSingleClass(List<(int ClassIdx, long Regret)> topClasses, int topLimit)
    {
        int limit = Math.Min(topLimit, topClasses.Count);
        if (limit <= 0) return -1;
        long totalW = 0;
        for (int i = 0; i < limit; i++)
            totalW += Math.Max(1L, topClasses[i].Regret);
        long pick = (long)(_random.NextDouble() * totalW);
        long acc = 0;
        for (int i = 0; i < limit; i++)
        {
            acc += Math.Max(1L, topClasses[i].Regret);
            if (acc >= pick)
                return topClasses[i].ClassIdx;
        }
        return topClasses[0].ClassIdx;
    }

    private int SelectWeightedClique(List<(int CliqueIdx, long WCost)> topCliques)
    {
        if (topCliques.Count == 0) return -1;
        long totalW = 0;
        for (int i = 0; i < topCliques.Count; i++)
            totalW += Math.Max(1L, topCliques[i].WCost);
        long pick = (long)(_random.NextDouble() * totalW);
        long acc = 0;
        for (int i = 0; i < topCliques.Count; i++)
        {
            acc += Math.Max(1L, topCliques[i].WCost);
            if (acc >= pick)
                return topCliques[i].CliqueIdx;
        }
        return topCliques[0].CliqueIdx;
    }

    private List<(int CandK, DomainValue Dom, long Score)> RankClassDomainsByLocalScore(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        int ci,
        SlotTracker ft,
        int skipCandK,
        HashSet<int> unitSet,
        int maxKeep,
        Dictionary<int, int>? pendingTimes = null,
        bool checkHardAgainstStatic = false,
        int maxEvict = 12,
        bool penalizeBusyRoomHeavy = false)
    {
        int curK = eval.GetChosenTime(ci);
        int candStart = model.CandOff[ci];
        int candEnd = model.CandOff[ci + 1];
        // Iterate the class's OWN candidate list, not the coarse
        // AvailableDomains grid: 96% of the grid entries have no candidate at
        // all (ITC-DIAG: noDomain=14744/15301 on lums-fal17), so the grid loop
        // was spending the whole OP:14 budget on slots that cannot be mapped.
        var tmp = new List<(int CandK, DomainValue Dom, long Score, int Tie)>
            (Math.Min(candEnd - candStart, 512));

        bool diag = ItcMoveDiag.Enabled;
        for (int k = candStart; k < candEnd; k++)
        {
            if (diag) ItcMoveDiag.Tried();
            if (k == skipCandK || k == curK)
            {
                if (diag) ItcMoveDiag.NoDomain();
                continue;
            }

            int hb = 0;
            if (checkHardAgainstStatic)
            {
                if (!eval.AreHardTimePairsSatisfied(ci, k, unitSet, pendingTimes))
                {
                    if (diag) ItcMoveDiag.HardBlocked();
                    continue;
                }
            }
            else
            {
                hb = eval.CountHardTimeBlockers(ci, k, unitSet, pendingTimes, maxEvict);
                if (hb > maxEvict)
                {
                    if (diag)
                    {
                        // Distinguish "no room is free at this time" (H1) from
                        // "the time itself breaks a hard clique" (H2).
                        if (!eval.HasFreeRoomExcluding(ci, k, -1)) ItcMoveDiag.RoomBlocked();
                        else ItcMoveDiag.HardBlocked();
                    }
                    continue;
                }
            }

            long sc = eval.ComputeCandidateLocalSoftScore(ci, k, unitSet, pendingTimes, penalizeBusyRoomHeavy)
                + (checkHardAgainstStatic ? 0L : hb * 150L);
            if (diag && sc > 0) ItcMoveDiag.CostRejected();
            tmp.Add((k, model.GetCandidateFirstDomain(k), sc, _random.Next()));
        }
        if (diag && tmp.Count == 0) ItcMoveDiag.NoDomain();

        tmp.Sort((a, b) =>
        {
            int c = a.Score.CompareTo(b.Score);
            if (c != 0) return c;
            c = a.Tie.CompareTo(b.Tie);
            return c != 0 ? c : a.CandK.CompareTo(b.CandK);
        });

        int take = Math.Min(maxKeep, tmp.Count);
        var list = new List<(int CandK, DomainValue Dom, long Score)>(take);
        for (int i = 0; i < take; i++)
            list.Add((tmp[i].CandK, tmp[i].Dom, tmp[i].Score));
        return list;
    }

    private List<Dictionary<int, (int CandK, DomainValue Dom)>> FindCompatibleUnitAssignments(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        int[] unit,
        HashSet<int> ignoreSet,
        Dictionary<int, int>? pendingTimes,
        int pinnedClass,
        int pinnedCandK,
        DomainValue? pinnedDom,
        int maxJoint,
        bool requireZeroBlockers,
        int domainCapPerMember = 64,
        int dfsNodeBudget = 512,
        int maxEvict = 12,
        bool skipCurrentIdentity = false,
        LocalQueryCache? cache = null)
    {
        var results = new List<(long SumScore, Dictionary<int, (int CandK, DomainValue Dom)> Map)>();

        // Order unit so pinnedClass is first, then fewest domains.
        var orderedUnit = new int[unit.Length];
        Array.Copy(unit, orderedUnit, unit.Length);
        Array.Sort(orderedUnit, (a, b) =>
        {
            if (a == b) return 0;
            if (a == pinnedClass) return -1;
            if (b == pinnedClass) return 1;
            var fta = eval.GetClassFirstTracker(a);
            var ftb = eval.GetClassFirstTracker(b);
            int ca = fta?.AvailableDomains.Count ?? 0;
            int cb = ftb?.AvailableDomains.Count ?? 0;
            int cmp = ca.CompareTo(cb);
            return cmp != 0 ? cmp : a.CompareTo(b);
        });

        var ftPin = (pinnedClass >= 0 && pinnedCandK >= 0) ? eval.GetClassFirstTracker(pinnedClass) : null;
        var candsPerMember = new List<(int CandK, DomainValue Dom, long Score)>[orderedUnit.Length];
        for (int i = 0; i < orderedUnit.Length; i++)
        {
            int ci = orderedUnit[i];
            var ft = eval.GetClassFirstTracker(ci);
            if (ft == null)
                return new List<Dictionary<int, (int, DomainValue)>>();

            if (ci == pinnedClass && pinnedCandK >= 0 && pinnedDom != null)
            {
                long sc = eval.ComputeCandidateLocalSoftScore(
                    ci, pinnedCandK, ignoreSet, pendingTimes, penalizeBusyRoomHeavy: requireZeroBlockers);
                candsPerMember[i] = new List<(int, DomainValue, long)>(1) { (pinnedCandK, pinnedDom, sc) };
                continue;
            }

            var list = new List<(int CandK, DomainValue Dom, long Score)>(ft.AvailableDomains.Count);
            foreach (var dom in ft.AvailableDomains)
            {
                if (requireZeroBlockers && !HasZeroExactCellBlockers(ft, dom, cache))
                    continue;
                int k = model.FindCandidateForFirstDomain(ci, dom.Date, dom.PairNumber);
                if (k < 0) continue;

                if (pinnedClass >= 0 && pinnedCandK >= 0)
                {
                    if (!eval.AreHardPairCompatibleTwo(ci, k, pinnedClass, pinnedCandK))
                        continue;
                    if (pinnedDom != null && ftPin != null &&
                        dom.Date.Date == pinnedDom.Date.Date &&
                        dom.PairNumber == pinnedDom.PairNumber &&
                        SharesTeacherOrGroup(ft, ftPin))
                    {
                        continue;
                    }
                }

                int hb = 0;
                if (requireZeroBlockers)
                {
                    if (!eval.AreHardTimePairsSatisfied(ci, k, ignoreSet, pendingTimes))
                        continue;
                }
                else
                {
                    hb = eval.CountHardTimeBlockers(ci, k, ignoreSet, pendingTimes, maxEvict);
                    if (hb > maxEvict)
                        continue;
                }

                long sc = eval.ComputeCandidateLocalSoftScore(
                    ci, k, ignoreSet, pendingTimes, penalizeBusyRoomHeavy: requireZeroBlockers)
                    + (requireZeroBlockers ? 0L : hb * 150L);
                list.Add((k, dom, sc));
            }
            if (list.Count == 0)
                return new List<Dictionary<int, (int, DomainValue)>>();
            list.Sort((a, b) =>
            {
                int c = a.Score.CompareTo(b.Score);
                return c != 0 ? c : a.CandK.CompareTo(b.CandK);
            });
            if (list.Count > domainCapPerMember)
                list.RemoveRange(domainCapPerMember, list.Count - domainCapPerMember);
            candsPerMember[i] = list;
        }

        var chosenK = new int[orderedUnit.Length];
        var chosenDom = new DomainValue[orderedUnit.Length];
        int nodes = 0;
        int collectLimit = orderedUnit.Length == 2 ? Math.Max(maxJoint * 6, 32) : maxJoint * 3;

        void Dfs(int idx, long sumScore)
        {
            if (results.Count >= collectLimit || ++nodes > dfsNodeBudget)
                return;
            if (idx >= orderedUnit.Length)
            {
                if (skipCurrentIdentity)
                {
                    bool sameAll = true;
                    for (int i = 0; i < orderedUnit.Length; i++)
                    {
                        if (chosenK[i] != eval.GetChosenTime(orderedUnit[i]))
                        {
                            sameAll = false;
                            break;
                        }
                    }
                    if (sameAll)
                        return;
                }
                var map = new Dictionary<int, (int, DomainValue)>(orderedUnit.Length);
                for (int i = 0; i < orderedUnit.Length; i++)
                    map[orderedUnit[i]] = (chosenK[i], chosenDom[i]);
                results.Add((sumScore, map));
                return;
            }

            int ci = orderedUnit[idx];
            var cList = candsPerMember[idx];
            for (int c = 0; c < cList.Count; c++)
            {
                var (k, dom, sc) = cList[c];
                bool ok = true;
                for (int prev = 0; prev < idx; prev++)
                {
                    if (!eval.AreHardPairCompatibleTwo(ci, k, orderedUnit[prev], chosenK[prev]))
                    {
                        ok = false;
                        break;
                    }
                    // Guard against identical teacher/group cell collisions inside the same joint unit.
                    var ftPrev = eval.GetClassFirstTracker(orderedUnit[prev]);
                    var ftCur = eval.GetClassFirstTracker(ci);
                    if (ftPrev != null && ftCur != null &&
                        chosenDom[prev].Date.Date == dom.Date.Date &&
                        chosenDom[prev].PairNumber == dom.PairNumber &&
                        SharesTeacherOrGroup(ftCur, ftPrev))
                    {
                        ok = false;
                        break;
                    }
                }
                if (!ok) continue;

                chosenK[idx] = k;
                chosenDom[idx] = dom;
                Dfs(idx + 1, sumScore + sc);
                if (results.Count >= collectLimit || nodes > dfsNodeBudget)
                    return;
            }
        }

        Dfs(0, 0L);
        results.Sort((a, b) => a.SumScore.CompareTo(b.SumScore));
        int take = Math.Min(maxJoint, results.Count);
        var finalList = new List<Dictionary<int, (int, DomainValue)>>(take);
        for (int i = 0; i < take; i++)
            finalList.Add(results[i].Map);
        return finalList;
    }

    private static bool SharesTeacherOrGroup(SlotTracker a, SlotTracker b)
    {
        var gsA = a.ScheduleSlot.GroupSubject;
        var gsB = b.ScheduleSlot.GroupSubject;
        if (gsA.Teacher.Id == gsB.Teacher.Id)
            return true;
        foreach (var ga in gsA.Groups)
        {
            foreach (var gb in gsB.Groups)
            {
                if (ga.Id == gb.Id &&
                    (!ga.SubgroupVariantId.HasValue || !gb.SubgroupVariantId.HasValue ||
                     ga.SubgroupVariantId != gb.SubgroupVariantId || ga.SubgroupId == gb.SubgroupId))
                    return true;
            }
        }
        return false;
    }

    private bool TryCollectMoveEvictionSet(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        Dictionary<int, (int CandK, DomainValue Dom)> targetCands,
        LocalQueryCache cache,
        int maxEvict,
        HashSet<int>? lockedClasses,
        out HashSet<int> unitSet,
        out HashSet<int> evictSet)
    {
        unitSet = new HashSet<int>(targetCands.Keys);
        evictSet = new HashSet<int>();

        if (lockedClasses != null)
        {
            foreach (int ci in unitSet)
            {
                if (lockedClasses.Contains(ci))
                    return false;
            }
        }

        var blockerBuf = new List<SlotTracker>(16);
        var roomBlockers = new List<int>(8);

        foreach (var (ci, (candK, dom)) in targetCands)
        {
            var ft = eval.GetClassFirstTracker(ci);
            if (ft == null) return false;

            // Validate hard pairs between targetCands themselves + existing non-evicted classes.
            var nrPairs = model.HardNonRoomPairsOfClass[ci];
            for (int pi = 0; pi < nrPairs.Length; pi++)
            {
                int pIdx = nrPairs[pi];
                int a = model.PairA[pIdx];
                int b = model.PairB[pIdx];
                int other = a == ci ? b : a;
                if (targetCands.TryGetValue(other, out var otherCand))
                {
                    if (eval.IsPairViolatedTime(pIdx, a == ci ? candK : otherCand.CandK, b == ci ? candK : otherCand.CandK))
                        return false;
                }
                else
                {
                    int ko = eval.GetChosenTime(other);
                    if (ko >= 0 && eval.IsPairViolatedTime(pIdx, a == ci ? candK : ko, b == ci ? candK : ko))
                    {
                        if (lockedClasses != null && lockedClasses.Contains(other))
                            return false;
                        evictSet.Add(other);
                    }
                }
            }

            blockerBuf.Clear();
            FindExactCellBlockers(ft, dom, maxEvict, blockerBuf, cache);
            for (int bi = 0; bi < blockerBuf.Count; bi++)
            {
                int bCls = blockerBuf[bi].ItcClassIdx;
                if (bCls >= 0 && !unitSet.Contains(bCls))
                {
                    if (lockedClasses != null && lockedClasses.Contains(bCls))
                        return false;
                    evictSet.Add(bCls);
                }
            }

            roomBlockers.Clear();
            eval.GetMinConflictRoomBlockers(ci, candK, roomBlockers, unitSet);
            for (int ri = 0; ri < roomBlockers.Count; ri++)
            {
                int rCls = roomBlockers[ri];
                if (rCls >= 0 && !unitSet.Contains(rCls))
                {
                    if (lockedClasses != null && lockedClasses.Contains(rCls))
                        return false;
                    evictSet.Add(rCls);
                }
            }

            if (evictSet.Count > maxEvict)
                return false;
        }

        // Close evictSet under HardSyncGroup so coupled partners always move together.
        if (evictSet.Count > 0)
        {
            var initialEvicts = evictSet.ToArray();
            for (int i = 0; i < initialEvicts.Length; i++)
            {
                int g = model.HardSyncGroup[initialEvicts[i]];
                if (g < 0) continue;
                var members = model.HardSyncMembers[g];
                for (int mi = 0; mi < members.Length; mi++)
                {
                    int mem = members[mi];
                    if (!unitSet.Contains(mem))
                    {
                        if (lockedClasses != null && lockedClasses.Contains(mem))
                            return false;
                        evictSet.Add(mem);
                    }
                }
            }
            if (evictSet.Count > maxEvict)
                return false;
        }

        return true;
    }

    private bool CollectOrCheckExactCellBlockers(
        SlotTracker first,
        DomainValue dom,
        int maxBlockers,
        List<SlotTracker>? output,
        LocalQueryCache? cache)
    {
        output?.Clear();

        var activeCache = cache != null && ReferenceEquals(cache.Ind, this) ? cache : null;
        Dictionary<long, Dictionary<DateTime, HashSet<SlotTracker>>> byTeacher;
        Dictionary<long, Dictionary<DateTime, HashSet<SlotTracker>>> byGroup;
        if (activeCache?.ByTeacher != null && activeCache.ByGroup != null)
        {
            byTeacher = activeCache.ByTeacher;
            byGroup = activeCache.ByGroup;
        }
        else
        {
            EnsureConflictIndexes();
            byTeacher = assignedSlotsByTeacherDate;
            byGroup = assignedSlotsByGroupDate;
        }

        var gs = first.ScheduleSlot.GroupSubject;
        long selfGsId = gs.Id;
        int? selfSeriesId = first.SeriesId;
        int seriesLen = LocalConflictQueries.SeriesLength(this, first, activeCache);
        int stepDays = Math.Max(1, first.WeekShift) * 7;
        long teacherId = gs.Teacher?.Id ?? 0;
        var groups = gs.Groups;
        var baseDate = dom.Date.Date;

        Dictionary<DateTime, HashSet<SlotTracker>>? tDates = null;
        if (teacherId != 0)
            byTeacher.TryGetValue(teacherId, out tDates);

        List<(StudentLessonGroupDTO Group, Dictionary<DateTime, HashSet<SlotTracker>> Dates, bool NeedSub)>? activeGroups = null;
        if (groups != null && groups.Count > 0)
        {
            foreach (var group in groups)
            {
                if (ConflictTopologyAnalyzer.IsSyntheticOwnGroup(group))
                    continue;
                if (!byGroup.TryGetValue(group.Id, out var gDates))
                    continue;
                activeGroups ??= new List<(StudentLessonGroupDTO, Dictionary<DateTime, HashSet<SlotTracker>>, bool)>(groups.Count);
                activeGroups.Add((group, gDates, group.SubgroupVariantId.HasValue));
            }
        }

        bool RecordBlocker(SlotTracker t)
        {
            if (output == null)
                return true;

            var tGs = t.ScheduleSlot.GroupSubject;
            for (int i = 0; i < output.Count; i++)
            {
                var ex = output[i];
                if (ex.ScheduleSlot.GroupSubject.Id == tGs.Id && ex.SeriesId == t.SeriesId)
                    return false;
            }
            output.Add(LocalConflictQueries.FirstTrackerOfSeries(this, t, activeCache));
            return output.Count > maxBlockers;
        }

        for (int k = 0; k < seriesLen; k++)
        {
            var d = baseDate.AddDays(k * stepDays);

            if (tDates != null && tDates.TryGetValue(d, out var tSet))
            {
                foreach (var t in tSet)
                {
                    if (!t.IsAssigned || t.ScheduleSlot.PairNumber != dom.PairNumber)
                        continue;
                    var otherGs = t.ScheduleSlot.GroupSubject;
                    if (otherGs.Id == selfGsId && t.SeriesId == selfSeriesId)
                        continue;
                    if (RecordBlocker(t))
                        return false;
                }
            }

            if (activeGroups == null)
                continue;

            for (int gi = 0; gi < activeGroups.Count; gi++)
            {
                var (group, gDates, needSub) = activeGroups[gi];
                if (!gDates.TryGetValue(d, out var gSet))
                    continue;

                foreach (var t in gSet)
                {
                    if (!t.IsAssigned || t.ScheduleSlot.PairNumber != dom.PairNumber)
                        continue;
                    var otherGs = t.ScheduleSlot.GroupSubject;
                    if (otherGs.Id == selfGsId && t.SeriesId == selfSeriesId)
                        continue;
                    if (needSub)
                    {
                        bool overlaps = false;
                        foreach (var og in otherGs.Groups)
                        {
                            if (ConflictTopologyAnalyzer.GroupsConflict(group, og))
                            {
                                overlaps = true;
                                break;
                            }
                        }
                        if (!overlaps) continue;
                    }
                    if (RecordBlocker(t))
                        return false;
                }
            }
        }

        return true;
    }

    private void FindExactCellBlockers(
        SlotTracker first,
        DomainValue dom,
        int maxBlockers,
        List<SlotTracker> output,
        LocalQueryCache? cache)
        => CollectOrCheckExactCellBlockers(first, dom, maxBlockers, output, cache);

    private bool HasZeroExactCellBlockers(
        SlotTracker first,
        DomainValue dom,
        LocalQueryCache? cache)
        => CollectOrCheckExactCellBlockers(first, dom, 0, output: null, cache);

    private bool TryPlaceTargetsAndReinsertEvicts(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        Dictionary<int, (int CandK, DomainValue Dom)> targetCands,
        HashSet<int> unitSet,
        HashSet<int> evictSet,
        List<int> allClasses,
        LocalQueryCache? cache,
        int maxEvict,
        int nodeCap,
        Stopwatch sw,
        long callBudgetMs)
    {
        for (int i = 0; i < allClasses.Count; i++)
        {
            var ft = eval.GetClassFirstTracker(allClasses[i]);
            if (ft != null) UnassignSeries(ft);
        }

        foreach (var (ci, (_, dom)) in targetCands)
        {
            var ft = eval.GetClassFirstTracker(ci);
            if (ft == null || !TryPlaceSeriesForEvictChain(ft, dom))
                return false;
        }
        eval.FlushDirtyInScan();

        if (evictSet.Count == 0)
            return Slots.Values.All(x => x.IsAssigned);

        var evictUnits = BuildSyncUnitsList(model, evictSet, eval);
        var remainingUnassigned = new HashSet<int>(evictSet);
        var placedPending = new Dictionary<int, int>(unitSet.Count + evictSet.Count);
        foreach (var (ci, (candK, _)) in targetCands)
            placedPending[ci] = candK;

        int nodes = 0;
        bool ReinsertUnit(int uIdx)
        {
            if (uIdx >= evictUnits.Count)
                return true;
            if (sw.ElapsedMilliseconds >= callBudgetMs || ++nodes > nodeCap)
                return false;

            var unit = evictUnits[uIdx];
            if (unit.Length == 1)
            {
                int cj = unit[0];
                var ftj = eval.GetClassFirstTracker(cj);
                if (ftj == null) return false;

                var valid = new List<(int CandK, DomainValue Dom, long Score)>(ftj.AvailableDomains.Count);
                foreach (var dom in ftj.AvailableDomains)
                {
                    if (!HasZeroExactCellBlockers(ftj, dom, cache))
                        continue;
                    int k = model.FindCandidateForFirstDomain(cj, dom.Date, dom.PairNumber);
                    if (k >= 0 && !eval.AreHardTimePairsSatisfied(cj, k, remainingUnassigned, placedPending))
                        continue;
                    long sc = k >= 0
                        ? eval.ComputeCandidateLocalSoftScore(cj, k, remainingUnassigned, placedPending)
                        : 0L;
                    valid.Add((k, dom, sc));
                }
                if (valid.Count == 0) return false;
                valid.Sort((a, b) => a.Score.CompareTo(b.Score));
                int lim = Math.Min(8, valid.Count);

                for (int vi = 0; vi < lim; vi++)
                {
                    var (k, dom, _) = valid[vi];
                    if (!TryPlaceSeriesForEvictChain(ftj, dom))
                    {
                        UnassignSeries(ftj);
                        continue;
                    }
                    remainingUnassigned.Remove(cj);
                    if (k >= 0) placedPending[cj] = k;
                    if (uIdx + 1 < evictUnits.Count)
                        eval.FlushDirtyInScan();

                    if (ReinsertUnit(uIdx + 1))
                        return true;

                    UnassignSeries(ftj);
                    remainingUnassigned.Add(cj);
                    placedPending.Remove(cj);
                    if (uIdx + 1 < evictUnits.Count && vi + 1 < lim)
                        eval.FlushDirtyInScan();
                }
                return false;
            }

            var joints = FindCompatibleUnitAssignments(
                eval, model, unit, remainingUnassigned, placedPending,
                pinnedClass: -1, pinnedCandK: -1, pinnedDom: null,
                maxJoint: 6, requireZeroBlockers: true,
                domainCapPerMember: 64, dfsNodeBudget: 512, maxEvict: maxEvict,
                cache: cache);
            for (int ji = 0; ji < joints.Count; ji++)
            {
                var jointMap = joints[ji];
                bool placedAll = true;
                var placedMembers = new List<int>(unit.Length);
                foreach (int mem in unit)
                {
                    var ftMem = eval.GetClassFirstTracker(mem);
                    var (kMem, domMem) = jointMap[mem];
                    if (ftMem == null || !TryPlaceSeriesForEvictChain(ftMem, domMem))
                    {
                        if (ftMem != null) UnassignSeries(ftMem);
                        placedAll = false;
                        break;
                    }
                    placedMembers.Add(mem);
                    remainingUnassigned.Remove(mem);
                    placedPending[mem] = kMem;
                }
                if (placedAll && uIdx + 1 < evictUnits.Count)
                    eval.FlushDirtyInScan();

                if (placedAll && ReinsertUnit(uIdx + 1))
                    return true;

                for (int pi = 0; pi < placedMembers.Count; pi++)
                {
                    int mem = placedMembers[pi];
                    var ftMem = eval.GetClassFirstTracker(mem);
                    if (ftMem != null) UnassignSeries(ftMem);
                    remainingUnassigned.Add(mem);
                    placedPending.Remove(mem);
                }
                if (placedAll && uIdx + 1 < evictUnits.Count && ji + 1 < joints.Count)
                    eval.FlushDirtyInScan();
            }
            return false;
        }

        return ReinsertUnit(0) && Slots.Values.All(x => x.IsAssigned);
    }

    private bool TryMoveCoupledUnitsWithEviction(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        Dictionary<int, (int CandK, DomainValue Dom)> targetCands,
        LocalQueryCache cache,
        int maxEvict,
        int nodeCap,
        Stopwatch sw,
        long callBudgetMs,
        int mode,
        int before,
        Action<int, int, List<SlotTracker>, List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>, (int ClassIdx, int TimeK, int RoomR)[]> recordCandidate)
    {
        if (targetCands.Count == 0 || sw.ElapsedMilliseconds >= callBudgetMs)
            return false;

        if (!TryCollectMoveEvictionSet(eval, model, targetCands, cache, maxEvict, lockedClasses: null, out var unitSet, out var evictSet))
            return false;

        var allClasses = new List<int>(unitSet.Count + evictSet.Count);
        foreach (int ci in unitSet) allClasses.Add(ci);
        foreach (int ci in evictSet) allClasses.Add(ci);

        var touched = CollectClassTrackersList(eval, allClasses);
        var trialOrig = CaptureTouchedSnapshot(touched);
        var savedEvalStates = eval.CaptureClassStates(allClasses);
        bool improved = false;

        try
        {
            if (TryPlaceTargetsAndReinsertEvicts(
                eval, model, targetCands, unitSet, evictSet, allClasses, cache, maxEvict, nodeCap, sw, callBudgetMs))
            {
                int after = Estimate();
                if (after > before) improved = true;
                recordCandidate(mode, after, touched, trialOrig, savedEvalStates);
            }
            return improved;
        }
        finally
        {
            RestoreTouchedSnapshot(touched, trialOrig);
            eval.RestoreClassStatesExact(savedEvalStates);
            currentEstimation = before;
        }
    }

    private bool TryApplyFlipStepInPlace(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        Dictionary<int, (int CandK, DomainValue Dom)> targetCands,
        HashSet<int> lockedClasses,
        LocalQueryCache cache,
        int stepMaxEvict,
        int nodeCap,
        Stopwatch sw,
        long callBudgetMs,
        int before,
        long baseHardVio,
        long baseRoomConf,
        out int stepEst,
        out List<SlotTracker> stepTouched,
        out List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)> stepOrig,
        out (int ClassIdx, int TimeK, int RoomR)[] stepOrigEval)
    {
        stepEst = int.MinValue;
        stepTouched = null!;
        stepOrig = null!;
        stepOrigEval = null!;

        if (targetCands.Count == 0 || sw.ElapsedMilliseconds >= callBudgetMs)
            return false;

        if (!TryCollectMoveEvictionSet(eval, model, targetCands, cache, stepMaxEvict, lockedClasses, out var unitSet, out var evictSet))
            return false;

        var allClasses = new List<int>(unitSet.Count + evictSet.Count);
        foreach (int ci in unitSet) allClasses.Add(ci);
        foreach (int ci in evictSet) allClasses.Add(ci);

        stepTouched = CollectClassTrackersList(eval, allClasses);
        stepOrig = CaptureTouchedSnapshot(stepTouched);
        stepOrigEval = eval.CaptureClassStates(allClasses);

        bool ok = TryPlaceTargetsAndReinsertEvicts(
            eval, model, targetCands, unitSet, evictSet, allClasses, cache, stepMaxEvict, nodeCap, sw, callBudgetMs);
        if (ok)
        {
            eval.FlushDirtyInScan();
            stepEst = Estimate();
            if (eval.CurrentHardViolations <= baseHardVio &&
                (eval.CurrentRoomConflicts <= baseRoomConf || stepEst >= before - 200_000))
            {
                return true;
            }
        }

        RestoreTouchedSnapshot(stepTouched, stepOrig);
        eval.RestoreClassStatesExact(stepOrigEval);
        return false;
    }

    private int FindSiblingTimeClique(
        ItcProblemModel model,
        List<(int CliqueIdx, long WCost)> topCliques,
        int primaryIdx,
        ItcPairType primaryPt)
    {
        bool wantSameDays = primaryPt is ItcPairType.SameTime or ItcPairType.SameStart;
        bool wantSameTime = primaryPt == ItcPairType.SameDays;
        if (!wantSameDays && !wantSameTime) return -1;

        var primarySet = new HashSet<int>(model.SoftCliqueClasses[primaryIdx]);
        int bestSib = -1;
        long bestCost = -1;
        int bestInter = 0;

        for (int idx = 0; idx < model.SoftCliqueCount; idx++)
        {
            if (idx == primaryIdx) continue;
            var pt = model.SoftCliqueType[idx];
            if (wantSameDays && pt != ItcPairType.SameDays) continue;
            if (wantSameTime && pt is not (ItcPairType.SameTime or ItcPairType.SameStart)) continue;

            var cs = model.SoftCliqueClasses[idx];
            int inter = 0;
            for (int j = 0; j < cs.Length; j++)
            {
                if (primarySet.Contains(cs[j]))
                    inter++;
            }
            int minLen = Math.Min(primarySet.Count, cs.Length);
            if (minLen <= 0 || (double)inter / minLen < 0.75) continue;

            long wCost = 0;
            for (int ti = 0; ti < topCliques.Count; ti++)
            {
                if (topCliques[ti].CliqueIdx == idx)
                {
                    wCost = topCliques[ti].WCost;
                    break;
                }
            }
            if (wCost > bestCost || (wCost == bestCost && inter > bestInter))
            {
                bestCost = wCost;
                bestInter = inter;
                bestSib = idx;
            }
        }
        return bestSib;
    }

    private static LnsCliquePattern ExtractPattern(ItcProblemModel model, int k, ItcPairType pt, ItcPairType? sibPt)
    {
        uint daysOrWeeks = 0;
        int start = -1;
        int length = -1;

        void AddType(ItcPairType t)
        {
            switch (t)
            {
                case ItcPairType.SameDays:
                    daysOrWeeks = model.CandDays[k];
                    break;
                case ItcPairType.SameWeeks:
                    daysOrWeeks = model.CandWeeks[k];
                    break;
                case ItcPairType.SameTime:
                    start = model.CandStart[k];
                    length = model.CandLength[k];
                    break;
                case ItcPairType.SameStart:
                    start = model.CandStart[k];
                    break;
            }
        }

        AddType(pt);
        if (sibPt.HasValue)
            AddType(sibPt.Value);
        return new LnsCliquePattern(daysOrWeeks, start, length);
    }

    private void RunTimeCliqueConsensusAlignment(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        int primaryIdx,
        int siblingIdx,
        LocalQueryCache cache,
        int maxEvict,
        int nodeCap,
        Stopwatch sw,
        long callBudgetMs,
        int before,
        Action<int, int, List<SlotTracker>, List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>, (int ClassIdx, int TimeK, int RoomR)[]> recordCandidate)
    {
        var pt = model.SoftCliqueType[primaryIdx];
        ItcPairType? sibPt = siblingIdx >= 0 ? model.SoftCliqueType[siblingIdx] : null;
        var memberSet = new HashSet<int>(model.SoftCliqueClasses[primaryIdx]);
        if (siblingIdx >= 0)
        {
            foreach (int c in model.SoftCliqueClasses[siblingIdx])
                memberSet.Add(c);
        }
        var members = memberSet.ToArray();

        var reachCounts = new Dictionary<LnsCliquePattern, (int Reach, long MinPenSum, int LiveCount)>();
        var perClassSeen = new HashSet<LnsCliquePattern>();

        foreach (int ci in members)
        {
            perClassSeen.Clear();
            int liveK = eval.GetChosenTime(ci);
            LnsCliquePattern? livePat = liveK >= 0 ? ExtractPattern(model, liveK, pt, sibPt) : null;

            int lo = model.CandOff[ci];
            int hi = model.CandOff[ci + 1];
            var bestPenForPat = new Dictionary<LnsCliquePattern, int>();
            for (int k = lo; k < hi; k++)
            {
                var pat = ExtractPattern(model, k, pt, sibPt);
                int tp = model.CandPenalty[k];
                if (!bestPenForPat.TryGetValue(pat, out int oldP) || tp < oldP)
                    bestPenForPat[pat] = tp;
            }

            foreach (var (pat, minTp) in bestPenForPat)
            {
                reachCounts.TryGetValue(pat, out var cur);
                int liveInc = (livePat.HasValue && livePat.Value == pat) ? 1 : 0;
                reachCounts[pat] = (cur.Reach + 1, cur.MinPenSum + minTp, cur.LiveCount + liveInc);
            }
        }

        if (reachCounts.Count == 0)
            return;

        var rankedPats = reachCounts
            .Select(kvp => (Pat: kvp.Key, kvp.Value.Reach, kvp.Value.MinPenSum, kvp.Value.LiveCount))
            .OrderByDescending(x => x.Reach)
            .ThenByDescending(x => x.LiveCount)
            .ThenBy(x => x.MinPenSum)
            .ToList();

        var chosenPats = new List<LnsCliquePattern>(3) { rankedPats[0].Pat };
        var majPat = rankedPats.OrderByDescending(x => x.LiveCount).ThenByDescending(x => x.Reach).First().Pat;
        if (!chosenPats.Contains(majPat))
            chosenPats.Add(majPat);
        for (int ri = 1; ri < rankedPats.Count && chosenPats.Count < 3; ri++)
        {
            if (!chosenPats.Contains(rankedPats[ri].Pat))
                chosenPats.Add(rankedPats[ri].Pat);
        }

        for (int pi = 0; pi < chosenPats.Count && sw.ElapsedMilliseconds < callBudgetMs; pi++)
        {
            var pat = chosenPats[pi];
            // Collect misaligned classes that actually have >=1 candidate matching pat.
            var misalignedByUnit = new Dictionary<int, List<int>>();
            foreach (int ci in members)
            {
                int curK = eval.GetChosenTime(ci);
                if (curK >= 0 && ExtractPattern(model, curK, pt, sibPt) == pat)
                    continue;
                int unitKey = model.HardSyncGroup[ci] >= 0 ? -(model.HardSyncGroup[ci] + 1) : ci;
                if (!misalignedByUnit.TryGetValue(unitKey, out var ulist))
                    misalignedByUnit[unitKey] = ulist = new List<int>(2);
                ulist.Add(ci);
            }
            if (misalignedByUnit.Count == 0)
                continue;

            var bestMoveForUnit = new List<(int UnitKey, Dictionary<int, (int CandK, DomainValue Dom)> Map, long Score)>();
            foreach (var (unitKey, mClasses) in misalignedByUnit)
            {
                if (sw.ElapsedMilliseconds >= callBudgetMs) break;
                int anchor = mClasses[0];
                var ft = eval.GetClassFirstTracker(anchor);
                if (ft == null) continue;
                int[] unit = GetHardSyncUnit(model, anchor);
                var unitSet = new HashSet<int>(unit);

                var patDoms = new List<(int CandK, DomainValue Dom, long Score)>();
                foreach (var dom in ft.AvailableDomains)
                {
                    int k = model.FindCandidateForFirstDomain(anchor, dom.Date, dom.PairNumber);
                    if (k < 0) continue;
                    if (ExtractPattern(model, k, pt, sibPt) != pat) continue;
                    int hb = eval.CountHardTimeBlockers(anchor, k, unitSet, null, maxEvict);
                    if (hb > maxEvict) continue;
                    long sc = eval.ComputeCandidateLocalSoftScore(anchor, k, unitSet, null, penalizeBusyRoomHeavy: false)
                        + hb * 150L;
                    patDoms.Add((k, dom, sc));
                }
                if (patDoms.Count == 0) continue;
                patDoms.Sort((a, b) => a.Score.CompareTo(b.Score));
                if (patDoms.Count > 3) patDoms.RemoveRange(3, patDoms.Count - 3);

                Dictionary<int, (int CandK, DomainValue Dom)>? bestJoint = null;
                long bestJointScore = long.MaxValue;
                foreach (var (kA, domA, scA) in patDoms)
                {
                    if (unit.Length == 1)
                    {
                        bestJoint = new Dictionary<int, (int, DomainValue)> { [anchor] = (kA, domA) };
                        bestJointScore = scA;
                        break;
                    }
                    var completions = FindCompatibleUnitAssignments(
                        eval, model, unit, unitSet, pendingTimes: null,
                        pinnedClass: anchor, pinnedCandK: kA, pinnedDom: domA,
                        maxJoint: 2, requireZeroBlockers: false, maxEvict: maxEvict);
                    foreach (var joint in completions)
                    {
                        bool allMOk = true;
                        long sumSc = 0;
                        foreach (int mc in mClasses)
                        {
                            if (!joint.TryGetValue(mc, out var mcVal) ||
                                ExtractPattern(model, mcVal.CandK, pt, sibPt) != pat)
                            {
                                allMOk = false;
                                break;
                            }
                        }
                        if (!allMOk) continue;
                        foreach (var (uc, (uk, _)) in joint)
                            sumSc += eval.ComputeCandidateLocalSoftScore(uc, uk, unitSet, null, penalizeBusyRoomHeavy: false);
                        if (sumSc < bestJointScore)
                        {
                            bestJointScore = sumSc;
                            bestJoint = joint;
                        }
                    }
                    if (bestJoint != null) break;
                }

                if (bestJoint != null)
                    bestMoveForUnit.Add((unitKey, bestJoint, bestJointScore));
            }

            if (bestMoveForUnit.Count == 0)
                continue;
            bestMoveForUnit.Sort((a, b) => a.Score.CompareTo(b.Score));

            // Pass A: Single misaligned coupled-unit moves (up to 4).
            int passALim = Math.Min(4, bestMoveForUnit.Count);
            for (int ui = 0; ui < passALim && sw.ElapsedMilliseconds < callBudgetMs; ui++)
            {
                TryMoveCoupledUnitsWithEviction(
                    eval, model, bestMoveForUnit[ui].Map, cache, maxEvict, nodeCap, sw, callBudgetMs,
                    mode: 2, before, recordCandidate);
            }

            // Pass B: Sequential transactional clique-flip + partner-clique cascade.
            if (bestMoveForUnit.Count >= 2 && sw.ElapsedMilliseconds < callBudgetMs)
            {
                RunSequentialCliqueFlip(
                    eval, model, primaryIdx, siblingIdx, memberSet, pat, pt, sibPt,
                    bestMoveForUnit, cache, maxEvict, sw, callBudgetMs, before, recordCandidate);
            }
        }
    }

    private void RunSequentialCliqueFlip(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        int primaryIdx,
        int siblingIdx,
        HashSet<int> memberSet,
        LnsCliquePattern pat,
        ItcPairType pt,
        ItcPairType? sibPt,
        List<(int UnitKey, Dictionary<int, (int CandK, DomainValue Dom)> Map, long Score)> bestMoveForUnit,
        LocalQueryCache cache,
        int maxEvict,
        Stopwatch sw,
        long callBudgetMs,
        int before,
        Action<int, int, List<SlotTracker>, List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>, (int ClassIdx, int TimeK, int RoomR)[]> recordCandidate)
    {
        const int FlipNodeCap = 120;
        int stepMaxEvict = Math.Min(6, maxEvict);
        long baseHardVio = eval.CurrentHardViolations;
        long baseRoomConf = eval.CurrentRoomConflicts;

        var appliedSteps = new List<(
            List<SlotTracker> Touched,
            List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)> OrigSnap,
            (int ClassIdx, int TimeK, int RoomR)[] OrigEval)>(16);

        var unionTouched = new List<SlotTracker>(64);
        var unionOrigByTracker = new Dictionary<SlotTracker, (DomainValue Domain, ClassroomDTO? Classroom)>(64);
        var unionOrigEvalByClass = new Dictionary<int, (int TimeK, int RoomR)>(32);
        var lockedClasses = new HashSet<int>(32);
        var movedPartners = new List<int>(16);
        int bestSeenInFlip = before;

        void RecordUnionBeforeStep(
            List<SlotTracker> stepTouched,
            List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)> stepOrig,
            (int ClassIdx, int TimeK, int RoomR)[] stepOrigEval)
        {
            foreach (var (tr, dom, room) in stepOrig)
            {
                if (unionOrigByTracker.TryAdd(tr, (dom, room)))
                    unionTouched.Add(tr);
            }
            foreach (var (ci, tk, rr) in stepOrigEval)
                unionOrigEvalByClass.TryAdd(ci, (tk, rr));
        }

        void EmitIfPeak(int stepAfter)
        {
            if (stepAfter <= bestSeenInFlip)
                return;
            bestSeenInFlip = stepAfter;

            var ut = new List<SlotTracker>(unionTouched);
            var uo = new List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>(unionTouched.Count);
            foreach (var tr in unionTouched)
            {
                var (dom, room) = unionOrigByTracker[tr];
                uo.Add((tr, dom, room));
            }
            var ue = new (int ClassIdx, int TimeK, int RoomR)[unionOrigEvalByClass.Count];
            int idx = 0;
            foreach (var (ci, (tk, rr)) in unionOrigEvalByClass)
                ue[idx++] = (ci, tk, rr);

            recordCandidate(2, stepAfter, ut, uo, ue);
        }

        try
        {
            // Phase 1: Sequentially flip as many feasible units onto pat as possible.
            int unitLimit = Math.Min(16, bestMoveForUnit.Count);
            for (int ui = 0; ui < unitLimit && sw.ElapsedMilliseconds < callBudgetMs; ui++)
            {
                var uMap = bestMoveForUnit[ui].Map;
                bool alreadyPat = true;
                foreach (int ci in uMap.Keys)
                {
                    int curK = eval.GetChosenTime(ci);
                    if (curK < 0 || (memberSet.Contains(ci) && ExtractPattern(model, curK, pt, sibPt) != pat))
                    {
                        alreadyPat = false;
                        break;
                    }
                }
                if (alreadyPat) continue;

                if (TryApplyFlipStepInPlace(
                    eval, model, uMap, lockedClasses, cache, stepMaxEvict, FlipNodeCap, sw, callBudgetMs,
                    before, baseHardVio, baseRoomConf,
                    out int stepEst, out var stepTouched, out var stepOrig, out var stepOrigEval))
                {
                    appliedSteps.Add((stepTouched, stepOrig, stepOrigEval));
                    RecordUnionBeforeStep(stepTouched, stepOrig, stepOrigEval);
                    foreach (int ci in uMap.Keys)
                    {
                        lockedClasses.Add(ci);
                        if (!memberSet.Contains(ci))
                            movedPartners.Add(ci);
                    }
                    if (appliedSteps.Count >= 2)
                        EmitIfPeak(stepEst);
                }
            }

            // Phase 2: Cascade to secondary soft clique touched by moved coupled partners.
            if (appliedSteps.Count >= 2 && movedPartners.Count >= 2 && sw.ElapsedMilliseconds < callBudgetMs)
            {
                var partnerSet = new HashSet<int>(movedPartners);
                int secIdx = -1;
                int bestOverlap = 1;
                long bestSecWeight = -1;

                for (int g = 0; g < model.SoftCliqueCount; g++)
                {
                    if (g == primaryIdx || g == siblingIdx) continue;
                    var gpt = model.SoftCliqueType[g];
                    if (gpt is not (ItcPairType.SameDays or ItcPairType.SameTime or ItcPairType.SameStart or ItcPairType.SameWeeks))
                        continue;

                    var cs = model.SoftCliqueClasses[g];
                    int ov = 0;
                    for (int i = 0; i < cs.Length; i++)
                    {
                        if (partnerSet.Contains(cs[i]))
                            ov++;
                    }
                    long secW = (long)model.SoftCliquePenalty[g] * cs.Length;
                    if (ov > bestOverlap || (ov == bestOverlap && ov >= 2 && secW > bestSecWeight))
                    {
                        bestOverlap = ov;
                        bestSecWeight = secW;
                        secIdx = g;
                    }
                }

                if (secIdx >= 0)
                {
                    var secPt = model.SoftCliqueType[secIdx];
                    var secMembers = model.SoftCliqueClasses[secIdx];
                    var secSet = new HashSet<int>(secMembers);
                    var patCounts = new Dictionary<LnsCliquePattern, int>();
                    foreach (int p in partnerSet)
                    {
                        if (!secSet.Contains(p)) continue;
                        int pk = eval.GetChosenTime(p);
                        if (pk < 0) continue;
                        var sp = ExtractPattern(model, pk, secPt, null);
                        patCounts[sp] = patCounts.GetValueOrDefault(sp) + 1;
                    }

                    if (patCounts.Count > 0)
                    {
                        var secPat = patCounts.OrderByDescending(x => x.Value).First().Key;
                        int casTried = 0;
                        foreach (int sc in secMembers)
                        {
                            if (casTried >= 10 || sw.ElapsedMilliseconds >= callBudgetMs) break;
                            if (lockedClasses.Contains(sc) || model.HardSyncGroup[sc] >= 0) continue;
                            int curK = eval.GetChosenTime(sc);
                            if (curK >= 0 && ExtractPattern(model, curK, secPt, null) == secPat) continue;
                            var ftSc = eval.GetClassFirstTracker(sc);
                            if (ftSc == null) continue;

                            int bestK = -1;
                            DomainValue? bestDom = null;
                            long bestSc = long.MaxValue;
                            foreach (var dom in ftSc.AvailableDomains)
                            {
                                int k = model.FindCandidateForFirstDomain(sc, dom.Date, dom.PairNumber);
                                if (k < 0 || ExtractPattern(model, k, secPt, null) != secPat) continue;
                                int hb = eval.CountHardTimeBlockers(sc, k, null, null, stepMaxEvict);
                                if (hb > stepMaxEvict) continue;
                                long loc = eval.ComputeCandidateLocalSoftScore(sc, k, null, null, penalizeBusyRoomHeavy: false)
                                    + hb * 150L;
                                if (loc < bestSc)
                                {
                                    bestSc = loc;
                                    bestK = k;
                                    bestDom = dom;
                                }
                            }
                            if (bestK < 0 || bestDom == null) continue;

                            casTried++;
                            var scMap = new Dictionary<int, (int CandK, DomainValue Dom)>(1) { [sc] = (bestK, bestDom) };
                            if (TryApplyFlipStepInPlace(
                                eval, model, scMap, lockedClasses, cache, stepMaxEvict, FlipNodeCap, sw, callBudgetMs,
                                before, baseHardVio, baseRoomConf,
                                out int casEst, out var casTouched, out var casOrig, out var casOrigEval))
                            {
                                appliedSteps.Add((casTouched, casOrig, casOrigEval));
                                RecordUnionBeforeStep(casTouched, casOrig, casOrigEval);
                                lockedClasses.Add(sc);
                                EmitIfPeak(casEst);
                            }
                        }
                    }
                }
            }
        }
        finally
        {
            for (int i = appliedSteps.Count - 1; i >= 0; i--)
            {
                RestoreTouchedSnapshot(appliedSteps[i].Touched, appliedSteps[i].OrigSnap);
                eval.RestoreClassStatesExact(appliedSteps[i].OrigEval);
            }
            currentEstimation = before;
        }
    }

    private void RunSameRoomCliqueAlignment(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        int cliqueIdx,
        LocalQueryCache cache,
        int maxEvict,
        int nodeCap,
        Stopwatch sw,
        long callBudgetMs,
        int before,
        Action<int, int, List<SlotTracker>, List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>, (int ClassIdx, int TimeK, int RoomR)[]> recordCandidate)
    {
        if (!eval.JointRooms) return;
        var cs = model.SoftCliqueClasses[cliqueIdx];
        var roomCounts = new Dictionary<int, int>();
        foreach (int ci in cs)
        {
            int r = eval.GetChosenRoom(ci);
            if (r >= 0)
                roomCounts[r] = roomCounts.GetValueOrDefault(r) + 1;
        }
        if (roomCounts.Count <= 1) return;

        int rMaj = roomCounts.OrderByDescending(kvp => kvp.Value).First().Key;
        var roomBlockers = new List<int>(8);
        int tried = 0;

        foreach (int ci in cs)
        {
            if (tried >= 3 || sw.ElapsedMilliseconds >= callBudgetMs) break;
            int k = eval.GetChosenTime(ci);
            int curR = eval.GetChosenRoom(ci);
            if (k < 0 || !model.HasRoom[ci] || curR == rMaj) continue;
            if (Array.IndexOf(model.CandAllowedRooms[k], rMaj) < 0) continue;

            eval.GetRoomOverlappingClasses(ci, k, rMaj, roomBlockers);
            if (roomBlockers.Count == 0 || roomBlockers.Count > 2) continue;

            // Build target eviction moves forcing the blockers out of rMaj at ci's window.
            var mergedMove = new Dictionary<int, (int CandK, DomainValue Dom)>();
            bool ok = true;
            for (int bi = 0; bi < roomBlockers.Count; bi++)
            {
                int bCls = roomBlockers[bi];
                if (mergedMove.ContainsKey(bCls)) continue;
                int[] bUnit = GetHardSyncUnit(model, bCls);
                var unitSet = new HashSet<int>(bUnit);
                var ftB = eval.GetClassFirstTracker(bCls);
                if (ftB == null) { ok = false; break; }

                int stCi = model.CandStart[k], enCi = model.CandEnd[k];
                uint dmCi = model.CandDays[k], wmCi = model.CandWeeks[k];
                var candDoms = new List<(int CandK, DomainValue Dom, long Score)>();
                foreach (var dom in ftB.AvailableDomains)
                {
                    int kb = model.FindCandidateForFirstDomain(bCls, dom.Date, dom.PairNumber);
                    if (kb < 0 || kb == eval.GetChosenTime(bCls)) continue;
                    bool timeOverlapsCi = stCi < model.CandEnd[kb] && model.CandStart[kb] < enCi &&
                        (dmCi & model.CandDays[kb]) != 0 && (wmCi & model.CandWeeks[kb]) != 0;
                    if (timeOverlapsCi && !eval.HasFreeRoomExcluding(bCls, kb, rMaj))
                        continue;
                    int hb = eval.CountHardTimeBlockers(bCls, kb, unitSet, null, maxEvict);
                    if (hb > maxEvict) continue;
                    long sc = eval.ComputeCandidateLocalSoftScore(bCls, kb, unitSet, null, penalizeBusyRoomHeavy: false)
                        + hb * 150L;
                    candDoms.Add((kb, dom, sc));
                }
                if (candDoms.Count == 0) { ok = false; break; }
                candDoms.Sort((a, b) => a.Score.CompareTo(b.Score));
                var (pickK, pickDom, _) = candDoms[0];

                if (bUnit.Length == 1)
                {
                    if (!IsDisjointAndCompatibleWithMerged(eval, mergedMove, new Dictionary<int, (int, DomainValue)> { [bCls] = (pickK, pickDom) }))
                    { ok = false; break; }
                    mergedMove[bCls] = (pickK, pickDom);
                }
                else
                {
                    var joints = FindCompatibleUnitAssignments(
                        eval, model, bUnit, unitSet, pendingTimes: null,
                        pinnedClass: bCls, pinnedCandK: pickK, pinnedDom: pickDom,
                        maxJoint: 1, requireZeroBlockers: false, maxEvict: maxEvict);
                    if (joints.Count == 0 || !IsDisjointAndCompatibleWithMerged(eval, mergedMove, joints[0]))
                    { ok = false; break; }
                    foreach (var kvp in joints[0])
                        mergedMove[kvp.Key] = kvp.Value;
                }
            }

            if (ok && mergedMove.Count > 0)
            {
                tried++;
                TryMoveCoupledUnitsWithEviction(
                    eval, model, mergedMove, cache, maxEvict, nodeCap, sw, callBudgetMs,
                    mode: 2, before, recordCandidate);
            }
        }
    }

    private bool IsDisjointAndCompatibleWithMerged(
        ItcIncrementalEvaluator eval,
        Dictionary<int, (int CandK, DomainValue Dom)> merged,
        Dictionary<int, (int CandK, DomainValue Dom)> addition)
    {
        if (merged.Count == 0) return true;
        foreach (var (ci, (ki, domi)) in addition)
        {
            if (merged.ContainsKey(ci))
                return false;
            var fti = eval.GetClassFirstTracker(ci);
            if (fti == null) return false;
            foreach (var (cj, (kj, domj)) in merged)
            {
                if (!eval.AreHardPairCompatibleTwo(ci, ki, cj, kj))
                    return false;
                var ftj = eval.GetClassFirstTracker(cj);
                if (ftj != null &&
                    domi.Date.Date == domj.Date.Date &&
                    domi.PairNumber == domj.PairNumber &&
                    SharesTeacherOrGroup(fti, ftj))
                    return false;
            }
        }
        return true;
    }

    private void RunCoupledSubproblemRuin(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        int anchor,
        LocalQueryCache cache,
        int maxEvict,
        Stopwatch sw,
        long callBudgetMs,
        int before,
        Action<int, int, List<SlotTracker>, List<(SlotTracker Tracker, DomainValue Domain, ClassroomDTO? Classroom)>, (int ClassIdx, int TimeK, int RoomR)[]> recordCandidate)
    {
        int targetK = Math.Clamp(Math.Min(8, maxEvict), 4, 8);
        var clusterSet = new HashSet<int>();
        void AddUnit(int ci)
        {
            int g = model.HardSyncGroup[ci];
            if (g >= 0)
            {
                foreach (int m in model.HardSyncMembers[g])
                    clusterSet.Add(m);
            }
            else
            {
                clusterSet.Add(ci);
            }
        }

        AddUnit(anchor);
        var frontier = new List<int>(clusterSet);

        // Expand with hard pair neighbors, soft clique peers, and time/room neighbors.
        int anchorK = eval.GetChosenTime(anchor);
        if (anchorK >= 0 && model.HasRoom[anchor] && eval.GetChosenRoom(anchor) >= 0)
        {
            var rBlockers = new List<int>(4);
            eval.GetRoomOverlappingClasses(anchor, anchorK, eval.GetChosenRoom(anchor), rBlockers);
            foreach (int b in rBlockers)
            {
                if (clusterSet.Count >= targetK) break;
                AddUnit(b);
            }
        }

        for (int fi = 0; fi < frontier.Count && clusterSet.Count < targetK; fi++)
        {
            int cur = frontier[fi];
            int start = model.AdjOff[cur];
            int end = model.AdjOff[cur + 1];
            for (int idx = start; idx < end && clusterSet.Count < targetK; idx++)
            {
                int pIdx = model.AdjPairs[idx];
                int other = model.PairA[pIdx] == cur ? model.PairB[pIdx] : model.PairA[pIdx];
                if (!clusterSet.Contains(other))
                {
                    int addSize = model.HardSyncGroup[other] >= 0 ? model.HardSyncMembers[model.HardSyncGroup[other]].Length : 1;
                    if (clusterSet.Count + addSize <= targetK + 1)
                        AddUnit(other);
                }
            }
        }

        if (clusterSet.Count < 2)
            return;

        var clusterList = clusterSet.ToList();
        var touched = CollectClassTrackersList(eval, clusterList);
        var trialOrig = CaptureTouchedSnapshot(touched);
        var savedEvalStates = eval.CaptureClassStates(clusterList);
        var units = BuildSyncUnitsList(model, clusterSet, eval);
        if (units.Count < 2)
            return;

        const int RuinNodeCap = 240;
        try
        {
            for (int pass = 0; pass < 2 && sw.ElapsedMilliseconds < callBudgetMs; pass++)
            {
                if (pass > 0)
                {
                    RestoreTouchedSnapshot(touched, trialOrig);
                    eval.RestoreClassStatesExact(savedEvalStates);
                    currentEstimation = before;
                }

                var orderedUnits = new List<int[]>(units);
                if (pass == 0)
                {
                    Shuffle(_random, orderedUnits);
                    orderedUnits.Sort((a, b) =>
                    {
                        int da = eval.GetClassFirstTracker(a[0])?.AvailableDomains.Count ?? 0;
                        int db = eval.GetClassFirstTracker(b[0])?.AvailableDomains.Count ?? 0;
                        return da.CompareTo(db);
                    });
                }
                else
                {
                    Shuffle(_random, orderedUnits);
                }

                foreach (int ci in clusterList)
                {
                    var ft = eval.GetClassFirstTracker(ci);
                    if (ft != null) UnassignSeries(ft);
                }
                eval.FlushDirtyInScan();

                var remaining = new HashSet<int>(clusterList);
                var placedPending = new Dictionary<int, int>(clusterList.Count);
                int nodes = 0;

                bool SolveRuin(int uIdx)
                {
                    if (uIdx >= orderedUnits.Count)
                        return true;
                    if (sw.ElapsedMilliseconds >= callBudgetMs || ++nodes > RuinNodeCap)
                        return false;

                    var unit = orderedUnits[uIdx];
                    var joints = FindCompatibleUnitAssignments(
                        eval, model, unit, remaining, placedPending,
                        pinnedClass: -1, pinnedCandK: -1, pinnedDom: null,
                        maxJoint: pass == 0 ? 5 : 4, requireZeroBlockers: true,
                        maxEvict: maxEvict, cache: cache);
                    for (int ji = 0; ji < joints.Count; ji++)
                    {
                        var jointMap = joints[ji];
                        bool okAll = true;
                        var placedMem = new List<int>(unit.Length);
                        foreach (int mem in unit)
                        {
                            var ftM = eval.GetClassFirstTracker(mem);
                            var (km, domM) = jointMap[mem];
                            if (ftM == null || !TryPlaceSeriesForEvictChain(ftM, domM))
                            {
                                if (ftM != null) UnassignSeries(ftM);
                                okAll = false;
                                break;
                            }
                            placedMem.Add(mem);
                            remaining.Remove(mem);
                            placedPending[mem] = km;
                        }
                        if (okAll && uIdx + 1 < orderedUnits.Count)
                            eval.FlushDirtyInScan();

                        if (okAll && SolveRuin(uIdx + 1))
                            return true;

                        foreach (int mem in placedMem)
                        {
                            var ftM = eval.GetClassFirstTracker(mem);
                            if (ftM != null) UnassignSeries(ftM);
                            remaining.Add(mem);
                            placedPending.Remove(mem);
                        }
                        if (okAll && uIdx + 1 < orderedUnits.Count && ji + 1 < joints.Count)
                            eval.FlushDirtyInScan();
                    }
                    return false;
                }

                if (SolveRuin(0) && Slots.Values.All(x => x.IsAssigned))
                {
                    int after = Estimate();
                    recordCandidate(3, after, touched, trialOrig, savedEvalStates);
                }
            }
        }
        finally
        {
            RestoreTouchedSnapshot(touched, trialOrig);
            eval.RestoreClassStatesExact(savedEvalStates);
            currentEstimation = before;
        }
    }

    private static List<SlotTracker> CollectClassTrackersList(ItcIncrementalEvaluator eval, IReadOnlyList<int> classes)
    {
        var list = new List<SlotTracker>(classes.Count * 2);
        var seen = new HashSet<SlotTracker>();
        for (int i = 0; i < classes.Count; i++)
        {
            var arr = eval.GetClassTrackers(classes[i]);
            for (int j = 0; j < arr.Length; j++)
            {
                if (seen.Add(arr[j]))
                    list.Add(arr[j]);
            }
        }
        return list;
    }

    private static List<int[]> BuildSyncUnitsList(
        ItcProblemModel model,
        HashSet<int> classes,
        ItcIncrementalEvaluator eval)
    {
        var units = new List<int[]>(classes.Count);
        var seen = new HashSet<int>(classes.Count);
        foreach (int ci in classes)
        {
            if (!seen.Add(ci)) continue;
            int g = model.HardSyncGroup[ci];
            if (g >= 0)
            {
                var memList = new List<int>(model.HardSyncMembers[g].Length);
                foreach (int m in model.HardSyncMembers[g])
                {
                    if (classes.Contains(m))
                    {
                        seen.Add(m);
                        memList.Add(m);
                    }
                }
                units.Add(memList.ToArray());
            }
            else
            {
                units.Add(new[] { ci });
            }
        }
        units.Sort((a, b) =>
        {
            int da = eval.GetClassFirstTracker(a[0])?.AvailableDomains.Count ?? 0;
            int db = eval.GetClassFirstTracker(b[0])?.AvailableDomains.Count ?? 0;
            return da.CompareTo(db);
        });
        return units;
    }

    /// <summary>
    /// Трек B1: внутрішньопошуковий Room Polish поверх точного інкрементального
    /// evaluator-а (1-move re-opt + 2-opt swap, лише conf==0, roomConf=0 і
    /// hard SameRoom не порушуються). In-place: після успіху синхронізує кімнати
    /// в слоти owner-а і оновлює currentEstimation. Повертає true, якщо скор виріс.
    /// </summary>
    internal bool TryRoomPolish(int maxClasses, long budgetMs)
    {
        var eval = _itcEvaluator;
        if (eval == null || !eval.JointRooms)
            return false;
        int before = currentEstimation == int.MinValue ? Estimate() : currentEstimation;
        var changed = new List<int>();
        int moves = eval.RunRoomPolish(maxClasses, budgetMs, changed);
        if (moves <= 0)
            return false;
        // Застосовуємо зміни кімнат через DTO-рівень (assignedClassrooms),
        // інакше наступні SetSlotAssignedGenetic кинуть "room вже зайнята".
        // Двофазно: спочатку знімаємо ВСІ змінені класи, потім призначаємо всі з
        // новими кімнатами — інакше проміжний стан дає конфлікт у assignedClassrooms.
        var seen = new HashSet<int>();
        var list = new List<int>();
        foreach (int ci in changed)
            if (seen.Add(ci))
                list.Add(ci);
        var trackers = list
            .SelectMany(ci => eval.GetClassTrackers(ci))
            .Where(t => t.IsAssigned)
            .ToList();
        var slotSnap = CaptureTouchedSnapshot(trackers);
        var evalSnap = eval.CaptureClassStates(list);
        try
        {
            foreach (var t in trackers)
                SetSlotUnAssigned(t);
            foreach (int ci in list)
            {
                int r = eval.GetChosenRoom(ci);
                var dto = eval.GetRoomDto(r);
                foreach (var t in eval.GetClassTrackers(ci))
                {
                    var dom = new DomainValue { Date = t.ScheduleSlot.Date, PairNumber = t.ScheduleSlot.PairNumber };
                    t.ScheduleSlot.Classroom = dto;
                    SetSlotAssignedGenetic(t, dom);
                }
            }
        }
        catch
        {
            RestoreTouchedSnapshotAndEval(trackers, slotSnap, evalSnap);
            int restored = eval.Estimate();
            currentEstimation = restored;
            return false;
        }
        RebuildClassroomIndex();
        int after = eval.Estimate();
        currentEstimation = after;
        return after > before;
    }
}
