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
            // Deterministic mode must not stop the macro loop on wall-clock: the number of
            // RNG draws would then depend on machine speed and diverge two runs of one seed
            // (measured: first score divergence at iteration 40, long before OP:20). With
            // MaxValue every loop below is bounded only by its own candidate/node cap.
            long CallBudgetMs = Parameters?.ItcDeterministicEnabled == true ? long.MaxValue : 25;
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
                // Фаза 2A: Mode 3 руйнує кластер тим самим механізмом, що й OP:16, тому коли
                // P_useful уже визнав ruin некорисним (interval > 1), він підкоряється
                // спільному годиннику — інакше на tg він робив 331–483 руйнувань повз гейт.
                if (topClasses.Count > 0 && sw.ElapsedMilliseconds < CallBudgetMs &&
                    (bestAfter <= before || _random.NextDouble() < 0.25) &&
                    (bestAfter > before || Diagnostics.OnlineRuinJepa.TryTakeThrottledRuinSlot()))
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
        var roomOverlaps = new List<int>(4);
        if (anchorK >= 0 && model.HasRoom[anchor] && eval.GetChosenRoom(anchor) >= 0)
        {
            eval.GetRoomOverlappingClasses(anchor, anchorK, eval.GetChosenRoom(anchor), roomOverlaps);
            foreach (int b in roomOverlaps)
            {
                if (clusterSet.Count >= targetK) break;
                AddUnit(b);
            }
        }

        // Фаза 1A: замість статичних 1-хоп сусідів — латентно найближчі класи з того ж
        // пулу (кімнатні перетини + hard-партнери). Модель ще не прогріта → стара логіка.
        if (Diagnostics.OnlineRuinJepa.Enabled && Diagnostics.OnlineRuinJepa.Warm)
        {
            var pool = new List<int>(clusterSet);
            pool.AddRange(roomOverlaps);
            var partners = model.HardNonRoomPairsOfClass[anchor];
            for (int i = 0; i < partners.Length && pool.Count < 64; i++)
            {
                int pIdx = partners[i];
                pool.Add(model.PairA[pIdx] == anchor ? model.PairB[pIdx] : model.PairA[pIdx]);
            }
            Span<int> lat = stackalloc int[16];
            int cnt = Diagnostics.OnlineRuinJepa.FillLatentCluster(anchor, targetK, pool.ToArray(), lat);
            for (int i = 0; i < cnt && clusterSet.Count < targetK + 1; i++)
                AddUnit(lat[i]);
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
                    // Фаза 1A: Mode 3 теж годує онлайн-модель (кластер із латентних сусідів).
                    if (Diagnostics.OnlineRuinJepa.Enabled && Diagnostics.OnlineRuinJepa.Warm)
                    {
                        try
                        {
                            Diagnostics.OnlineRuinJepa.NoteMode3Outcome(
                                eval, model, clusterList, reinsertOk: true, before, after);
                        }
                        catch
                        {
                            // Модель не має ламати пошук.
                        }
                    }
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
    /// The ITC incremental evaluator this individual is driven by, or null outside the itc
    /// adapter. Read-only view for operator-selection decisions.
    /// </summary>
    internal ItcIncrementalEvaluator? ItcEvaluatorOrNull => _itcEvaluator;

    /// <summary>
    /// Трек B1: внутрішньопошуковий Room Polish поверх точного інкрементального
    /// evaluator-а (1-move re-opt + 2-opt swap, лише conf==0, roomConf=0 і
    /// hard SameRoom не порушуються). In-place: після успіху синхронізує кімнати
    /// в слоти owner-а і оновлює currentEstimation. Повертає true, якщо скор виріс.
    /// </summary>
    internal bool TryRoomPolish(int maxClasses, long budgetMs, int acceptSlack = 0)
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
        RepairRoomIndexEntries(trackers);
        int after = eval.Estimate();
        currentEstimation = after;
        // Non-monotone room polish: a slightly worse room assignment can free the rooms a
        // later swap needs. Hard violations and room conflicts must never grow.
        if (after > before)
            return true;
        return acceptSlack > 0 && after >= before - acceptSlack;
    }
    // ── OP:15 ITC-TIME-SWAP ───────────────────────────────────────────────────
    //
    // Why this operator exists. On lums-fal17 the seed saturates the hard time
    // grid: 2020 hard NotOverlap + 430 hard SameAttendees + SameDays/SameTime
    // over 502 classes is ~15.6 hard partners per class, so 90.8% of single-class
    // moves are hard-blocked before cost is even considered (ITC-MOVES diag).
    // A neighbourhood that only relocates one class cannot leave a feasible seed,
    // which is why OP:9/11/12/14 returned zero improvements in 60 s.
    //
    // The classic remedy is UniTime's TimeSwap: pick a hot class A, pick a
    // cheaper time for it, and when exactly one class B blocks that time, move B
    // somewhere else *at the same time*. Doing it one class at a time cannot
    // work, because the intermediate state breaks hard pairs; the whole pair
    // (plus each side's hard-sync unit) is removed and re-placed atomically.
    internal static long ItcSwapCalls, ItcSwapWins, ItcSwapNeutralWins, ItcSwapPairTries, ItcSwapTicks, ItcSwapTotalGain;
    // Rejection reasons, so the next experiment has data instead of a guess:
    // how many anchors had no cheaper candidate, how many candidates were blocked
    // by != 1 class, how many died on rooms, how many on cost.
    internal static long ItcSwapSlackWins;
    internal static long ItcSwapNoCheaper, ItcSwapMultiBlocker, ItcSwapUnitFail, ItcSwapRoomFail, ItcSwapNoGain,
        ItcSwapApplyThrow, ItcSwapSyncRoomFail, ItcSwapScored, ItcSwapBestNeg;

    /// <summary>
    /// Zero the OP:15/ruin counters. Called once per run so a multi-branch run does not
    /// report the sum of every branch under the last branch's headline.
    /// </summary>
    internal static void ResetItcTelemetry()
    {
        Interlocked.Exchange(ref ItcSwapCalls, 0);
        Interlocked.Exchange(ref ItcSwapWins, 0);
        Interlocked.Exchange(ref ItcSwapNeutralWins, 0);
        Interlocked.Exchange(ref ItcSwapSlackWins, 0);
        Interlocked.Exchange(ref ItcSwapPairTries, 0);
        Interlocked.Exchange(ref ItcSwapTicks, 0);
        Interlocked.Exchange(ref ItcSwapTotalGain, 0);
        Interlocked.Exchange(ref ItcSwapNoCheaper, 0);
        Interlocked.Exchange(ref ItcSwapMultiBlocker, 0);
        Interlocked.Exchange(ref ItcSwapUnitFail, 0);
        Interlocked.Exchange(ref ItcSwapRoomFail, 0);
        Interlocked.Exchange(ref ItcSwapNoGain, 0);
        Interlocked.Exchange(ref ItcSwapApplyThrow, 0);
        Interlocked.Exchange(ref ItcSwapSyncRoomFail, 0);
        Interlocked.Exchange(ref ItcSwapScored, 0);
        Interlocked.Exchange(ref ItcSwapBestNeg, 0);
        Interlocked.Exchange(ref ItcRuinCalls, 0);
        Interlocked.Exchange(ref ItcRuinAccepted, 0);
        Interlocked.Exchange(ref ItcRuinRejected, 0);
        Interlocked.Exchange(ref ItcRuinRolledBack, 0);
        Interlocked.Exchange(ref ItcRuinNoPlacement, 0);
        Interlocked.Exchange(ref ItcRuinThrow, 0);
        Interlocked.Exchange(ref ItcRuinClassesRemoved, 0);
        Interlocked.Exchange(ref ItcRuinMagnitude, 0);
        Interlocked.Exchange(ref ItcRuinReinsertOk, 0);
        Interlocked.Exchange(ref ItcRuinReinsertTried, 0);
        Interlocked.Exchange(ref ItcRuinRejectLoss, 0);
        Interlocked.Exchange(ref ItcRuinRejectHard, 0);
        Interlocked.Exchange(ref ItcRuinRejectConf, 0);
        Interlocked.Exchange(ref ItcRuinRoomInfeasible, 0);
        ItcSwapSlackHistogram.Reset();
        ItcRuinLastError = "";
    }

    internal static string ItcSwapTelemetry() =>
        $"swapCalls={Interlocked.Read(ref ItcSwapCalls)} pairTries={Interlocked.Read(ref ItcSwapPairTries)}" +
        $" wins={Interlocked.Read(ref ItcSwapWins)} neutralWins={Interlocked.Read(ref ItcSwapNeutralWins)}" +
        $" slackWins={Interlocked.Read(ref ItcSwapSlackWins)}" +
        $" totalGain={Interlocked.Read(ref ItcSwapTotalGain)}" +
        $" rej[noCheaper={Interlocked.Read(ref ItcSwapNoCheaper)} multiBlocker={Interlocked.Read(ref ItcSwapMultiBlocker)}" +
        $" unit={Interlocked.Read(ref ItcSwapUnitFail)} room={Interlocked.Read(ref ItcSwapRoomFail)}" +
        $" noGain={Interlocked.Read(ref ItcSwapNoGain)}]" +
        $" scored={Interlocked.Read(ref ItcSwapScored)} bestNegDelta={Interlocked.Read(ref ItcSwapBestNeg)}" +
        $" applyThrow={Interlocked.Read(ref ItcSwapApplyThrow)} syncRoom={Interlocked.Read(ref ItcSwapSyncRoomFail)}" +
        $" ms={Interlocked.Read(ref ItcSwapTicks) * 1000.0 / Stopwatch.Frequency:F1}" +
        $" | {ItcSwapSlackHistogram.Summary()}";

    /// <summary>
    /// Loss histogram of the OP:15 pair trials, split by verdict, each bucket carrying the
    /// slack that was in force when the trial was scored. Without it a "slackWins=0" report
    /// cannot tell a wrong acceptance predicate from a neighbourhood that never offered a
    /// worsening candidate in the first place.
    /// </summary>
    internal static class ItcSwapSlackHistogram
    {
        private static readonly long[] Accepted = new long[8];
        private static readonly long[] Rejected = new long[8];
        private static readonly long[] AcceptedSlack = new long[8];
        private static readonly long[] RejectedSlack = new long[8];
        private static readonly string[] Labels = { "0", "1-10", "11-25", "26-50", "51-100", "101-150", "151-300", ">300" };

        private static int Bucket(long loss) => loss <= 0 ? 0
            : loss <= 10 ? 1
            : loss <= 25 ? 2
            : loss <= 50 ? 3
            : loss <= 100 ? 4
            : loss <= 150 ? 5
            : loss <= 300 ? 6
            : 7;

        internal static void Record(long loss, int slack)
        {
            int b = Bucket(loss);
            Interlocked.Increment(ref Accepted[b]);
            Interlocked.Add(ref AcceptedSlack[b], slack);
        }

        internal static void RecordRejected(long loss, int slack)
        {
            int b = Bucket(loss);
            Interlocked.Increment(ref Rejected[b]);
            Interlocked.Add(ref RejectedSlack[b], slack);
        }

        internal static string Summary()
        {
            var sb = new System.Text.StringBuilder("slackHist[");
            for (int i = 0; i < Labels.Length; i++)
            {
                long a = Interlocked.Read(ref Accepted[i]);
                long r = Interlocked.Read(ref Rejected[i]);
                if (a == 0 && r == 0)
                    continue;
                if (sb.Length > 10)
                    sb.Append(' ');
                sb.Append($"{Labels[i]}:ok={a}/sl{(a > 0 ? Interlocked.Read(ref AcceptedSlack[i]) / a : 0)}")
                  .Append($",no={r}/sl{(r > 0 ? Interlocked.Read(ref RejectedSlack[i]) / r : 0)}");
            }
            return sb.Append(']').ToString();
        }

        internal static void Reset()
        {
            Array.Clear(Accepted);
            Array.Clear(Rejected);
            Array.Clear(AcceptedSlack);
            Array.Clear(RejectedSlack);
        }
    }

    /// <summary>
    /// One OP:15 attempt: find a single hard blocker B of a cheaper time of a hot
    /// class A, give B a different (no more expensive) time, and apply both moves
    /// atomically with fresh conflict-free rooms.
    /// </summary>
    /// <param name="budgetMs">Wall-clock cap for this attempt (default 15 ms).</param>
    /// <param name="hotClassLimit">How many of the hottest classes to try as A.</param>
    /// <param name="candLimitPerClass">How many candidate times to scan per class.</param>
    /// <param name="allowNeutral">Accept a score-preserving swap (plateau escape).</param>
    /// <param name="mutateInPlace">
    /// Keep the winning swap on <c>this</c> and return <c>this</c> instead of a clone,
    /// mirroring <see cref="TryItcMacroLns"/>.
    /// </param>
    /// <returns>The improved individual, or <c>null</c> when no swap paid off.</returns>
    internal Individual? TryItcTimeSwap(
        long budgetMs = 15,
        int hotClassLimit = 8,
        int candLimitPerClass = 48,
        bool allowNeutral = false,
        bool mutateInPlace = false,
        int acceptSlack = 0)
    {
        var eval = _itcEvaluator;
        if (eval == null)
            return null;

        long t0 = Stopwatch.GetTimestamp();
        Interlocked.Increment(ref ItcSwapCalls);
        _itcWorkLeft = Parameters != null && Parameters.ItcDeterministicEnabled
            ? Parameters.ItcDeterministicWorkBudget
            : long.MaxValue / 4;
        try
        {
            if (!isInit)
                PreparePrivateGeneticCache();
            EnsureConflictIndexes();

            var sw = Stopwatch.StartNew();
            long budget = Math.Max(1L, budgetMs);
            var model = eval.Model;
            int before = currentEstimation == int.MinValue ? Estimate() : currentEstimation;

            var topClasses = new List<(int ClassIdx, long Regret)>(128);
            var topCliques = new List<(int CliqueIdx, long WCost)>(8);
            eval.CollectLiveHotspots(topClasses, topCliques);
            if (topClasses.Count == 0)
                return null;

            var result = TryItcTimeSwapOverHotspots(
                eval, model, topClasses, before, sw, budget,
                hotClassLimit, candLimitPerClass, allowNeutral, mutateInPlace, acceptSlack);

            if (result != null)
                return result;

            // Rejected attempt: the pair trial already restored both classes
            // exactly, so only the cached evaluation needs re-aligning.
            currentEstimation = before;
            return null;
        }
        finally
        {
            Interlocked.Add(ref ItcSwapTicks, Stopwatch.GetTimestamp() - t0);
        }
    }

    private Individual? TryItcTimeSwapOverHotspots(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        List<(int ClassIdx, long Regret)> topClasses,
        int before,
        Stopwatch sw,
        long budgetMs,
        int hotClassLimit,
        int candLimitPerClass,
        bool allowNeutral,
        bool mutateInPlace,
        int acceptSlack)
    {
        var blockers = new List<int>(4);
        var (swapRng, swapShuffle) = SwapDiversify();
        int aLimit = Math.Min(topClasses.Count, Math.Max(1, hotClassLimit));
        if (swapRng != null && topClasses.Count > 1)
        {
            // The regret sort is a total order, so without this every seed anchored on the
            // same eight classes and produced the same trajectory.
            int pool = Math.Min(topClasses.Count, Math.Max(2, aLimit * 3));
            for (int i = pool - 1; i > 0; i--)
            {
                int j = swapRng.Next(i + 1);
                (topClasses[i], topClasses[j]) = (topClasses[j], topClasses[i]);
            }
        }
        int candCap = Math.Max(1, candLimitPerClass);

        var sharedPending = new Dictionary<int, int>(8);

        // Pass 1 — placement exchange. An exchange is time-neutral (A takes B's slot
        // and B takes A's), so it can only win on distribution/room, but it is the
        // only flavour that stays room-feasible: each side inherits the room the other
        // side just vacated. On lums the room grid is saturated (97 rooms, 502
        // classes, 12821 placed meetings) and the relocation flavour died on rooms in
        // 48095 of 50160 trials.
        var exchanged = TryItcTimeSwapExchange(
            eval, model, topClasses, before, sw, budgetMs, aLimit, allowNeutral, mutateInPlace, acceptSlack);
        if (exchanged != null)
            return exchanged;

        // Pass 2 - room relief. A class can be stuck in an expensive room purely because
        // of the time it sits in; on lums the room term (459) is the largest single
        // component and room polish is already at its 2-opt optimum, so the only way to a
        // cheaper room is to change time. Time penalty is bounded by the current one.
        var relieved = TryItcTimeSwapRoomRelief(
            eval, model, topClasses, before, sw, budgetMs, aLimit, candLimitPerClass,
            allowNeutral, mutateInPlace, acceptSlack);
        if (relieved != null)
            return relieved;

        // The two sub-passes above each set their own tag; the relocation loop needs its own.
        ItcSwapPassStats.Current = 0;
        for (int ai = 0; ai < aLimit; ai++)
        {
            if (ItcBudgetExceeded(sw, budgetMs))
                break;

            int a = topClasses[ai].ClassIdx;
            int kACur = eval.GetChosenTime(a);
            if (kACur < 0)
                continue;

            var unitA = GetHardSyncUnit(model, a);
            var unitASet = new HashSet<int>(unitA);

            int candStart = model.CandOff[a];
            int candEnd = model.CandOff[a + 1];
            int scannedA = 0;
            // Diagnostics: separates "the anchor has no cheaper time at all" (the lums
            // time grid already sits at its minimum: timePen is 300 over 502 classes)
            // from "cheaper times exist but each needs more than one eviction".
            bool sawCheaper = false;

            // Cheaper-or-equal times only: a swap must never buy time at the cost of
            // the objective, so the time penalty of the new slot is bounded by the old.
            // A positive plateau slack widens this to a bounded worsening band,
            // cheapest loss first (see BuildCandOrder).
            int nCandA = BuildCandOrder(model, candStart, candEnd, kACur, acceptSlack,
                swapRng, swapShuffle, ref _candScratchA);
            for (int iA = 0; iA < nCandA && scannedA < candCap; iA++)
            {
                int kA = _candScratchA[iA];
                if (ItcBudgetExceeded(sw, budgetMs))
                    return null;
                if (model.CandAllRoomsBlocked[kA] && UnitNeedsRoom(model, unitA))
                    continue;

                scannedA++;
                sawCheaper = true;
                if (!TryResolveUnitAtCandidate(model, unitA, a, kA, out var kAs))
                {
                    Interlocked.Increment(ref ItcSwapUnitFail);
                    continue;
                }

                int nb = eval.CollectHardTimeBlockers(a, kA, unitASet, null, 2, blockers);
                if (nb != 1)
                {
                    Interlocked.Increment(ref ItcSwapMultiBlocker);
                    continue;
                }

                int b = blockers[0];
                if (b == a || unitASet.Contains(b))
                    continue;
                int kBCur = eval.GetChosenTime(b);
                if (kBCur < 0)
                    continue;

                var unitB = GetHardSyncUnit(model, b);
                bool unitBHasA = false;
                for (int i = 0; i < unitB.Length; i++)
                    if (unitASet.Contains(unitB[i])) { unitBHasA = true; break; }
                if (unitBHasA)
                    continue;

                int candStartB = model.CandOff[b];
                int candEndB = model.CandOff[b + 1];
                int scannedB = 0;

                int nCandB = BuildCandOrder(model, candStartB, candEndB, kBCur, acceptSlack,
                    swapRng, swapShuffle, ref _candScratchB);
                for (int iB = 0; iB < nCandB && scannedB < candCap; iB++)
                {
                    int kB = _candScratchB[iB];
                    if (ItcBudgetExceeded(sw, budgetMs))
                        return null;
                    if (model.CandAllRoomsBlocked[kB] && UnitNeedsRoom(model, unitB))
                        continue;

                    scannedB++;

                    // The releaser must not re-collide with the class it unblocks.
                    if (!eval.AreHardPairCompatibleTwo(a, kA, b, kB))
                        continue;

                    // B's new position must be compatible with everyone else, where
                    // A's side already sits at its new time.
                    sharedPending.Clear();
                    for (int i = 0; i < unitA.Length; i++)
                        sharedPending[unitA[i]] = kAs[i];
                    if (!eval.AreHardTimePairsSatisfied(b, kB, unitASet, sharedPending))
                        continue;

                    if (!TryResolveUnitAtCandidate(model, unitB, b, kB, out var kBs))
                        continue;

                    Interlocked.Increment(ref ItcSwapPairTries);

                    var outcome = TryItcTimeSwapApply(
                        eval, model, unitA, kAs, unitB, kBs, before, allowNeutral, mutateInPlace, null, acceptSlack);
                    if (outcome != null)
                        return outcome;
                }
            }

            if (!sawCheaper)
                Interlocked.Increment(ref ItcSwapNoCheaper);
        }
        return null;
    }

    /// <summary>
    /// OP:15 pass 1 — swap the placements (time <em>and</em> room) of a hot class A
    /// with one of its hard partners B.
    /// <para>
    /// The time penalty is invariant under an exchange, so any gain has to come from
    /// the distribution/room terms. What makes it worth running is feasibility: A takes
    /// B's room and B takes A's room, so no extra room has to exist. The relocation
    /// flavour cannot say that on lums, where every (time, room) cell is contested.
    /// </para>
    /// </summary>
    private Individual? TryItcTimeSwapExchange(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        List<(int ClassIdx, long Regret)> topClasses,
        int before,
        Stopwatch sw,
        long budgetMs,
        int aLimit,
        bool allowNeutral,
        bool mutateInPlace,
        int acceptSlack)
    {
        ItcSwapPassStats.Current = 1;
        var (swapRng, swapShuffle) = SwapDiversify();
        var pending = new Dictionary<int, int>(8);
        int partnerBudget = Math.Max(1, aLimit * 6);
        int partnersSeen = 0;

        for (int ai = 0; ai < aLimit; ai++)
        {
            if (ItcBudgetExceeded(sw, budgetMs))
                break;

            int a = topClasses[ai].ClassIdx;
            int kACur = eval.GetChosenTime(a);
            if (kACur < 0)
                continue;
            int rACur = eval.GetChosenRoom(a);
            var domA = model.GetCandidateFirstDomain(kACur);

            var unitA = GetHardSyncUnit(model, a);
            var unitASet = new HashSet<int>(unitA);

            var partners = model.HardNonRoomPairsOfClass[a];
            for (int pi = 0; pi < partners.Length; pi++)
            {
                if (ItcBudgetExceeded(sw, budgetMs))
                    return null;
                if (++partnersSeen > partnerBudget)
                    return null;

                int pIdx = partners[pi];
                int pa = model.PairA[pIdx];
                int pb = model.PairB[pIdx];
                int b = pa == a ? pb : pa;
                if (b == a || unitASet.Contains(b))
                    continue;

                int kBCur = eval.GetChosenTime(b);
                if (kBCur < 0 || kBCur == kACur)
                    continue;

                var unitB = GetHardSyncUnit(model, b);
                bool overlap = false;
                for (int i = 0; i < unitB.Length; i++)
                    if (unitASet.Contains(unitB[i])) { overlap = true; break; }
                if (overlap)
                    continue;

                // Each side re-resolves its own candidate index at the other's time.
                var domB = model.GetCandidateFirstDomain(kBCur);
                int kA = model.FindCandidateForFirstDomain(a, domB.Date.Date, domB.PairNumber);
                int kB = model.FindCandidateForFirstDomain(b, domA.Date.Date, domA.PairNumber);
                if (kA < 0 || kB < 0)
                    continue;
                if (!TryResolveUnitAtCandidate(model, unitA, a, kA, out var kAs))
                {
                    Interlocked.Increment(ref ItcSwapUnitFail);
                    continue;
                }
                if (!TryResolveUnitAtCandidate(model, unitB, b, kB, out var kBs))
                {
                    Interlocked.Increment(ref ItcSwapUnitFail);
                    continue;
                }

                var ignoreBoth = new HashSet<int>(unitASet);
                for (int i = 0; i < unitB.Length; i++)
                    ignoreBoth.Add(unitB[i]);

                // A must be hard-clean at B's old time once B's side has moved away,
                // and vice versa. Both sides are checked with the other side pinned.
                pending.Clear();
                for (int i = 0; i < unitB.Length; i++)
                    pending[unitB[i]] = kBs[i];
                if (!eval.AreHardTimePairsSatisfied(a, kA, ignoreBoth, pending))
                    continue;

                pending.Clear();
                for (int i = 0; i < unitA.Length; i++)
                    pending[unitA[i]] = kAs[i];
                if (!eval.AreHardTimePairsSatisfied(b, kB, ignoreBoth, pending))
                    continue;

                Interlocked.Increment(ref ItcSwapPairTries);

                var preferred = new Dictionary<int, int>(2);
                if (rACur >= 0) preferred[b] = rACur;
                int rBCur = eval.GetChosenRoom(b);
                if (rBCur >= 0) preferred[a] = rBCur;

                var outcome = TryItcTimeSwapApply(
                    eval, model, unitA, kAs, unitB, kBs, before, allowNeutral, mutateInPlace, preferred, acceptSlack);
                if (outcome != null)
                    return outcome;
            }
        }
        return null;
    }

    /// <summary>
    /// OP:15 pass 2 — move a class whose room is expensive (or absent) to a time where a
    /// cheaper room for it is free. The time penalty may never increase, so the pass only
    /// trades a room gain for nothing.
    /// </summary>
    private Individual? TryItcTimeSwapRoomRelief(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        List<(int ClassIdx, long Regret)> topClasses,
        int before,
        Stopwatch sw,
        long budgetMs,
        int aLimit,
        int candLimitPerClass,
        bool allowNeutral,
        bool mutateInPlace,
        int acceptSlack)
    {
        if (!eval.JointRooms)
            return null;
        ItcSwapPassStats.Current = 2;
        var (swapRng, swapShuffle) = SwapDiversify();
        int candCap = Math.Max(1, candLimitPerClass);

        for (int ai = 0; ai < aLimit; ai++)
        {
            if (ItcBudgetExceeded(sw, budgetMs))
                break;

            int a = topClasses[ai].ClassIdx;
            if (!model.HasRoom[a])
                continue;
            int kCur = eval.GetChosenTime(a);
            if (kCur < 0)
                continue;
            int rCur = eval.GetChosenRoom(a);
            int penCur = rCur >= 0 ? model.GetClassRoomPen(a, rCur) : int.MaxValue;
            if (penCur <= model.MinRoomPen[a])
                continue;

            var unit = GetHardSyncUnit(model, a);
            if (unit.Length > 1)
                continue; // a room gain is not worth dragging a whole sync unit through
            var unitSet = new HashSet<int> { a };

            int candStart = model.CandOff[a];
            int candEnd = model.CandOff[a + 1];
            int scanned = 0;
            int nCand = BuildCandOrder(model, candStart, candEnd, kCur, acceptSlack,
                swapRng, swapShuffle, ref _candScratchC);
            for (int ic = 0; ic < nCand && scanned < candCap; ic++)
            {
                int k = _candScratchC[ic];
                if (ItcBudgetExceeded(sw, budgetMs))
                    return null;
                if (model.CandAllRoomsBlocked[k])
                    continue;
                scanned++;

                int r = eval.FindBestRoomIgnoring(a, k, unitSet, out int conf);
                if (r < 0 || conf > 0)
                    continue;
                if (model.GetClassRoomPen(a, r) >= penCur)
                    continue; // no room gain at all
                if (!eval.AreHardTimePairsSatisfied(a, k, unitSet))
                    continue;

                var applied = ApplySingleClassTimeRoom(
                    eval, model, a, k, r, before, allowNeutral, mutateInPlace, acceptSlack);
                if (applied != null)
                    return applied;
            }
        }
        return null;
    }

    /// <summary>
    /// Applies one class at (time, room) with the same exact score check and exact rollback
    /// the pairwise swap uses. Incomplete room or time changes are never left behind.
    /// </summary>
    private Individual? ApplySingleClassTimeRoom(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        int ci,
        int k,
        int r,
        int before,
        bool allowNeutral,
        bool mutateInPlace,
        int acceptSlack)
    {
        var trackers = CollectClassTrackersList(eval, new[] { ci });
        if (trackers.Count == 0)
            return null;

        var slotSnap = CaptureTouchedSnapshot(trackers);
        var evalSnap = eval.CaptureClassStates(new[] { ci });
        long hardBefore = eval.HardPenaltyTotal;
        long confBefore = eval.RoomConflicts;
        bool keepOnThis = false;
        try
        {
            var domains = new DomainValue[trackers.Count];
            if (!model.TryGetCandidateDomains(k, domains))
                return null;
            var dto = r >= 0 ? eval.GetRoomDto(r) : null;

            foreach (var t in trackers)
                SetSlotUnAssigned(t);
            for (int i = 0; i < trackers.Count; i++)
            {
                trackers[i].ScheduleSlot.Classroom = dto;
                SetSlotAssignedGenetic(trackers[i], domains[i]);
            }

            eval.ApplyClassStatesExact(new[] { (ci, k, r) });
            int after = eval.Estimate();

            bool strict = after > before;
            bool neutral = !strict && allowNeutral && after == before &&
                           eval.HardPenaltyTotal <= hardBefore &&
                           eval.RoomConflicts <= confBefore;
            bool slackStep = !strict && !neutral && acceptSlack > 0 &&
                             after >= before - acceptSlack &&
                             eval.HardPenaltyTotal <= hardBefore &&
                             eval.RoomConflicts <= confBefore;
            if (!strict && !neutral && !slackStep)
                return null;

            if (strict)
            {
                Interlocked.Increment(ref ItcSwapWins);
                Interlocked.Add(ref ItcSwapTotalGain, after - before);
                ItcSwapPassStats.OnStrict();
            }
            else if (neutral)
            {
                Interlocked.Increment(ref ItcSwapNeutralWins);
                ItcSwapPassStats.OnNeutral();
            }
            else
            {
                Interlocked.Increment(ref ItcSwapSlackWins);
                ItcSwapPassStats.OnSlack();
            }

            if (mutateInPlace)
            {
                RebuildClassroomIndex();
                currentEstimation = after;
                keepOnThis = true;
                return this;
            }

            var clone = CloneHelper.clone(this);
            clone.currentEstimation = after;
            return clone;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (!keepOnThis)
            {
                RestoreTouchedSnapshotAndEval(trackers, slotSnap, evalSnap);
                currentEstimation = before;
            }
        }
    }

    private static bool UnitNeedsRoom(ItcProblemModel model, int[] unit)
    {
        for (int i = 0; i < unit.Length; i++)
            if (model.HasRoom[unit[i]])
                return true;
        return false;
    }

    /// <summary>
    /// Maps every member of a hard-sync <paramref name="unit"/> onto the time of
    /// <paramref name="anchorK"/>, keeping the anchor on exactly that candidate and
    /// resolving the others through the model's own (date, pair) lookup.
    /// </summary>
    private static bool TryResolveUnitAtCandidate(
        ItcProblemModel model,
        int[] unit,
        int anchorClass,
        int anchorK,
        out int[] outKs)
    {
        outKs = new int[unit.Length];
        var dom = model.GetCandidateFirstDomain(anchorK);
        for (int i = 0; i < unit.Length; i++)
        {
            int m = unit[i];
            if (m == anchorClass)
            {
                outKs[i] = anchorK;
                continue;
            }
            int k = model.FindCandidateForFirstDomain(m, dom.Date.Date, dom.PairNumber);
            if (k < 0)
                return false;
            outKs[i] = k;
        }
        return true;
    }

    /// <summary>
    /// Applies a resolved (A-side, B-side) time swap atomically and keeps it only
    /// when the exact incremental score improves (or, for a plateau escape, stays
    /// equal without new hard penalties).
    /// </summary>
    /// <summary>
    /// Accept/reject split per OP:15 pass. The aggregate counters cannot say which pass the
    /// slack unlocked, and the three passes fail for completely different reasons
    /// (relocation dies on rooms, exchange dies on cost, relief dies on the room gain).
    /// </summary>
    internal static class ItcSwapPassStats
    {
        private static readonly string[] Names = { "reloc", "exch", "relief" };
        private static readonly long[] Strict = new long[3];
        private static readonly long[] Neutral = new long[3];
        private static readonly long[] Slack = new long[3];
        private static readonly long[] Rejected = new long[3];

        [ThreadStatic] internal static int Current;

        internal static void OnStrict() => Interlocked.Increment(ref Strict[Current]);
        internal static void OnNeutral() => Interlocked.Increment(ref Neutral[Current]);
        internal static void OnSlack() => Interlocked.Increment(ref Slack[Current]);
        internal static void OnReject() => Interlocked.Increment(ref Rejected[Current]);

        internal static string Summary()
        {
            var sb = new System.Text.StringBuilder("swapPass[");
            for (int i = 0; i < Names.Length; i++)
            {
                if (i > 0)
                    sb.Append(' ');
                sb.Append(Names[i]).Append(":strict=").Append(Interlocked.Read(ref Strict[i]))
                  .Append(",neutral=").Append(Interlocked.Read(ref Neutral[i]))
                  .Append(",slack=").Append(Interlocked.Read(ref Slack[i]))
                  .Append(",rej=").Append(Interlocked.Read(ref Rejected[i]));
            }
            return sb.Append(']').ToString();
        }
    }

    // ── ITC ruin-and-recreate (opt-in ILS perturbation) ───────────────────────
    //
    // The series-mode ILS perturbation moves IlsKickSeriesCount *series*, and in ITC one
    // series IS one class, so the episode log read "приймаємо втрату 998503 -> 998503" —
    // a literal no-op. This is the replacement: remove a real cluster (one room's worth of
    // classes, topped up with the anchor's hard partners), then rebuild it greedily
    // most-constrained-first, cheapest time first, room via FindBestRoomIgnoring.
    internal static long ItcRuinCalls, ItcRuinAccepted, ItcRuinRejected, ItcRuinRolledBack,
        ItcRuinClassesRemoved, ItcRuinMagnitude, ItcRuinNoPlacement, ItcRuinThrow;
    // Reinsertion health: a ruin that cannot even rebuild its own cluster is not a
    // diversification, it is a wasted millisecond budget. Tracked separately from accept.
    internal static long ItcRuinReinsertOk, ItcRuinReinsertTried;
    internal static long ItcRuinRejectLoss, ItcRuinRejectHard, ItcRuinRejectConf;
    internal static long ItcRuinRoomInfeasible;
    internal static string ItcRuinLastError = "";

    internal static string ItcRuinTelemetry() =>
        $"ruinCalls={Interlocked.Read(ref ItcRuinCalls)} accept={Interlocked.Read(ref ItcRuinAccepted)}" +
        $" reject={Interlocked.Read(ref ItcRuinRejected)} rollback={Interlocked.Read(ref ItcRuinRolledBack)}" +
        $" noPlacement={Interlocked.Read(ref ItcRuinNoPlacement)} throw={Interlocked.Read(ref ItcRuinThrow)}" +
        $" reinsertOk={Interlocked.Read(ref ItcRuinReinsertOk)}/{Interlocked.Read(ref ItcRuinReinsertTried)}" +
        $" rej[loss={Interlocked.Read(ref ItcRuinRejectLoss)} hard={Interlocked.Read(ref ItcRuinRejectHard)} conf={Interlocked.Read(ref ItcRuinRejectConf)}]" +
        $" roomInfeasible={Interlocked.Read(ref ItcRuinRoomInfeasible)}" +
        $" classes={Interlocked.Read(ref ItcRuinClassesRemoved)} magnitude={Interlocked.Read(ref ItcRuinMagnitude)}" +
        (ItcRuinLastError.Length > 0 ? $" last=[{ItcRuinLastError}]" : "");

    /// <summary>
    /// Remove one cluster and rebuild it. Returns <c>this</c> (mutated in place) when the
    /// rebuilt schedule is no worse than <paramref name="maxLoss"/> and never worse on hard
    /// violations or room conflicts, otherwise the state is restored exactly and null is
    /// returned.
    /// </summary>
    internal Individual? TryItcRuinRecreate(int minClasses, int maxClasses, int maxLoss, Random rng, int iteration = 0)
    {
        var eval = _itcEvaluator;
        if (eval == null || maxClasses < 2)
            return null;
        Interlocked.Increment(ref ItcRuinCalls);
        EnsureConflictIndexes();
        var model = eval.Model;
        int before = currentEstimation == int.MinValue ? Estimate() : currentEstimation;
        long hardBefore = eval.HardPenaltyTotal;
        long confBefore = eval.RoomConflicts;

        var hot = new List<(int ClassIdx, long Regret)>(64);
        var cliques = new List<(int CliqueIdx, long WCost)>(8);
        eval.CollectLiveHotspots(hot, cliques);
        if (hot.Count == 0)
            return null;

        int pool = Math.Min(hot.Count, Math.Max(2, 16));
        int anchor;
        int anchorRoom;
        int cap = Math.Max(2, maxClasses);

        var ruin = new List<int>(cap);
        var seen = new HashSet<int>();

        // Фаза 1A: кластер обирає онлайн JEV-JEPA (P_feas * JEV по 12–16 гарячих якорях)
        // замість випадкового якоря. Random ruin лишається незмінним, коли прапорець off.
        var jepaProposal = default(Diagnostics.OnlineRuinJepa.Proposal);
        bool jepaMode = Diagnostics.OnlineRuinJepa.Enabled && Diagnostics.OnlineRuinJepa.Warm;
        if (jepaMode)
        {
            jepaProposal = Diagnostics.OnlineRuinJepa.SelectCluster(eval, model, hot, cap, rng, iteration);
            if (jepaProposal.Skipped || jepaProposal.Throttled)
                return null;
            if (!jepaProposal.Valid || jepaProposal.Cluster == null || jepaProposal.Cluster.Length < 2)
                return null;
            Diagnostics.OnlineRuinJepa.NoteExec();
            anchor = jepaProposal.Anchor;
            anchorRoom = eval.GetChosenRoom(anchor);
            foreach (int ci in jepaProposal.Cluster)
                if (seen.Add(ci))
                    ruin.Add(ci);
        }
        else
        {
            anchor = hot[rng.Next(pool)].ClassIdx;
            anchorRoom = eval.GetChosenRoom(anchor);
            if (anchorRoom >= 0)
                eval.CollectClassesInRoom(anchorRoom, ruin, seen, cap);
            if (seen.Add(anchor))
                ruin.Add(anchor);
        }
        // Top up with the anchor's hard partners only in the roomless random flavour. The
        // room-preserving flavour below keeps the cluster inside the room it came from, and a
        // partner that cannot take that room at all would poison the whole re-placement.
        if (anchorRoom < 0 && !jepaMode)
        {
            var partners = model.HardNonRoomPairsOfClass[anchor];
            for (int i = 0; i < partners.Length && ruin.Count < cap; i++)
            {
                int pIdx = partners[i];
                int pa = model.PairA[pIdx];
                int b = pa == anchor ? model.PairB[pIdx] : pa;
                if (b == anchor || !seen.Add(b))
                    continue;
                ruin.Add(b);
            }
        }
        // A hard SameRoom group is indivisible: moving one member and not the others makes the
        // rebuilt cluster hard-infeasible by construction, which is exactly how every ruin was
        // rejected before (measured: rej[loss=17 free, hard 0->2, conf 0->15]).
        for (int i = 0; i < ruin.Count; i++)
        {
            int g = model.HardSameRoomGroup[ruin[i]];
            if (g < 0)
                continue;
            var members = model.HardSameRoomMembers[g];
            for (int mi = 0; mi < members.Length; mi++)
                if (seen.Add(members[mi]))
                    ruin.Add(members[mi]);
        }
        if (ruin.Count < Math.Min(minClasses, 2))
            return null;
        // Room-preserving ruin needs the whole group; a group larger than this is a different
        // operator's problem, not a 15 ms perturbation.
        if (ruin.Count > cap * 4)
            return null;
        if (anchorRoom >= 0)
        {
            // Every member has to be able to sit in the anchor room, otherwise the
            // room-preserving placement cannot finish and would silently degrade into the
            // generic flavour, which is what produced hard 0->1 / conf 0->3 rejections.
            foreach (int ci in ruin)
            {
                if (!model.HasRoom[ci] || !ClassAllowsRoomAtSomeCandidate(model, ci, anchorRoom))
                {
                    Interlocked.Increment(ref ItcRuinRoomInfeasible);
                    return null;
                }
            }
        }

        // Most-constrained-first: a class with many hard partners has the fewest legal times,
        // so it must pick before the easy ones take its slots (the "regret" of the greedy).
        var order = new List<int>(ruin);
        order.Sort((x, y) => model.HardNonRoomPairsOfClass[y].Length.CompareTo(model.HardNonRoomPairsOfClass[x].Length));

        var trackers = new List<SlotTracker>();
        foreach (int ci in ruin)
            foreach (var t in eval.GetClassTrackers(ci))
                if (t.IsAssigned)
                    trackers.Add(t);
        if (trackers.Count == 0)
            return null;

        // The pre-ruin placement: a group that cannot fit the room falls back to exactly this,
        // which the ruin has just freed, so the operator degrades into a partial permutation
        // instead of a hard-infeasible rebuild.
        var original = new Dictionary<int, (int TimeK, int RoomR)>(ruin.Count);
        foreach (int ci in ruin)
            original[ci] = (eval.GetChosenTime(ci), eval.GetChosenRoom(ci));

        var slotSnap = CaptureTouchedSnapshot(trackers);
        var evalSnap = eval.CaptureClassStates(ruin);
        var ignore = new HashSet<int>(ruin);
        bool keep = false;
        try
        {
            foreach (var t in trackers)
                SetSlotUnAssigned(t);
            eval.ApplyClassStatesExact(BuildUnassignedStates(ruin));

            Interlocked.Increment(ref ItcRuinReinsertTried);
            var states = new List<(int ClassIdx, int TimeK, int RoomR)>(ruin.Count);
            // Two flavours, room-preserving first. The cluster came out of one room, so
            // re-placing it into that same room needs no room search at all: the grid of that
            // room is exactly what we just emptied, hard SameRoom groups travel together, and
            // roomConflicts cannot grow. Only the time cost changes, which is what the plateau
            // needs. The generic greedy (any room, conflicts allowed, BFS afterwards) is the
            // fallback for roomless clusters.
            bool placed = anchorRoom >= 0 &&
                TryPlaceRuinClusterInRoom(eval, model, anchorRoom, order, ignore, original, states);
            if (!placed)
            {
                if (anchorRoom >= 0)
                {
                    // The room-preserving placement could not finish: roll the whole cluster
                    // back rather than degrade into the generic flavour, which is what turned
                    // every attempt into `hard 0->1 / conf 0->3`.
                    Interlocked.Increment(ref ItcRuinNoPlacement);
                    Interlocked.Increment(ref ItcRuinRolledBack);
                    NotifyRuinOutcome(eval, model, jepaProposal, reinsertOk: false, accepted: false, before, before, iteration);
                    return null;
                }
                states.Clear();
                ignore.Clear();
                foreach (int ci in ruin)
                    ignore.Add(ci);
                foreach (int ci in order)
                {
                    ignore.Remove(ci);
                    if (TryGreedyReplaceRuinClass(eval, model, ci, ignore, out int k, out int r))
                        states.Add((ci, k, r));
                    else
                    {
                        Interlocked.Increment(ref ItcRuinNoPlacement);
                        Interlocked.Increment(ref ItcRuinRolledBack);
                        NotifyRuinOutcome(eval, model, jepaProposal, reinsertOk: false, accepted: false, before, before, iteration);
                        return null;
                    }
                }
            }

            // Two-phase write. The room grid of lums is saturated, so a rebuilt class usually
            // has no conflict-free room at any cheap time; writing the room through
            // SetSlotAssignedGenetic would throw "аудиторія вже зайнята". The time is written
            // first with a null room, the rooms live in the evaluator, and
            // RunRoomConflictRepairBfs + ApplyRoomsToOwner settle them afterwards.
            foreach (var (ci, k, _) in states)
            {
                var arr = eval.GetClassTrackers(ci);
                var domains = new DomainValue[arr.Length];
                if (!model.TryGetCandidateDomains(k, domains))
                {
                    Interlocked.Increment(ref ItcRuinNoPlacement);
                    Interlocked.Increment(ref ItcRuinRolledBack);
                    NotifyRuinOutcome(eval, model, jepaProposal, reinsertOk: false, accepted: false, before, before, iteration);
                    return null;
                }
                for (int j = 0; j < arr.Length; j++)
                {
                    arr[j].ScheduleSlot.Classroom = null;
                    SetSlotAssignedGenetic(arr[j], domains[j]);
                }
            }
            eval.ApplyClassStatesExact(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(states));

            // Фаза 1A: кластер, який реально переставили, — найсильніший сигнал зв'язності
            // («ці класи рухаються разом»). Пишеться до гейта прийняття: відкинутий за
            // ціною, але feasible ruin теж каже, що клас рухається разом з якорем.
            if (Diagnostics.OnlineRuinJepa.Enabled)
            {
                int links = 0;
                foreach (int ci in ruin)
                {
                    if (links++ >= 8) break;
                    Diagnostics.OnlineRuinJepa.RecordPair(model, anchor, ci, site: 2);
                }
            }
            if (eval.RoomConflicts > confBefore)
                eval.RunRoomConflictRepairBfs(maxDepth: 5, maxPasses: 64);
            int after = eval.Estimate();
            Interlocked.Increment(ref ItcRuinReinsertOk);
            Interlocked.Add(ref ItcRuinClassesRemoved, ruin.Count);



            bool ok = after >= before - maxLoss &&
                      eval.HardPenaltyTotal <= hardBefore &&
                      eval.RoomConflicts <= confBefore;
            if (!ok)
            {
                if (after < before - maxLoss)
                    Interlocked.Increment(ref ItcRuinRejectLoss);
                else if (eval.HardPenaltyTotal > hardBefore)
                    Interlocked.Increment(ref ItcRuinRejectHard);
                else
                    Interlocked.Increment(ref ItcRuinRejectConf);
                ItcRuinLastError = $"loss={before - after} maxLoss={maxLoss} hard={hardBefore}->{eval.HardPenaltyTotal}" +
                                   $" conf={confBefore}->{eval.RoomConflicts} size={ruin.Count}";
                Interlocked.Increment(ref ItcRuinRejected);
                NotifyRuinOutcome(eval, model, jepaProposal, reinsertOk: true, accepted: false, before, after, iteration);
                return null;
            }

            // Phase 3: write the settled rooms back through the normal DTO path, for the
            // ruin's own classes only. A global ApplyRoomsToOwner() here would rewrite every
            // slot in the schedule from inside one operator, and any class whose evaluator
            // room had drifted from its DTO would leave assignedClassrooms inconsistent —
            // measured as "аудиторія room#86 вже зайнята" thrown by a later restore.
            foreach (var (ci, _, _) in states)
            {
                // The settled room, not the greedy one: RunRoomConflictRepairBfs may have
                // moved this class again, and writing the pre-repair room left the DTO with a
                // claim the evaluator had already given away ("room X not indexed").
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
            currentEstimation = after;
            keep = true;
            Interlocked.Increment(ref ItcRuinAccepted);
            NotifyRuinOutcome(eval, model, jepaProposal, reinsertOk: true, accepted: true, before, after, iteration);
            if (after < before)
                Interlocked.Add(ref ItcRuinMagnitude, before - after);
            return this;
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref ItcRuinThrow);
            Interlocked.Increment(ref ItcRuinRolledBack);
            if (ItcRuinLastError.Length == 0)
                ItcRuinLastError = ex.GetType().Name + ": " + ex.Message;
            return null;
        }
        finally
        {
            if (!keep)
            {
                RestoreTouchedSnapshotAndEval(trackers, slotSnap, evalSnap);
                RebuildClassroomIndex();
                currentEstimation = before;
            }
        }
    }

    /// <summary>
    /// Дзеркалить результат спроби ruin в онлайн-модель (P_feas + JEPA + cooldown).
    /// No-op, коли JEPA-режим вимкнений або кластер не з JEPA.
    /// </summary>
    private static void NotifyRuinOutcome(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        Diagnostics.OnlineRuinJepa.Proposal proposal,
        bool reinsertOk,
        bool accepted,
        int beforeEst,
        int afterEst,
        int iteration = 0)
    {
        if (!proposal.Valid)
            return;
        try
        {
            Diagnostics.OnlineRuinJepa.OnRuinOutcome(
                eval, model, proposal, reinsertOk, accepted, beforeEst, afterEst, iteration);
        }
        catch
        {
            // Модель ніколи не має ламати пошук.
        }
    }

    private static (int ClassIdx, int TimeK, int RoomR)[] BuildUnassignedStates(List<int> ruin)
    {
        var states = new (int ClassIdx, int TimeK, int RoomR)[ruin.Count];
        for (int i = 0; i < ruin.Count; i++)
            states[i] = (ruin[i], -1, -1);
        return states;
    }

    /// <summary>
    /// Greedy reinsertion of one ruined class: cheapest hard-clean time first, and a room
    /// with zero overlaps against everything that is already back on the grid.
    /// </summary>
    private static bool ClassAllowsRoomAtSomeCandidate(ItcProblemModel model, int ci, int room)
    {
        int candStart = model.CandOff[ci];
        int candEnd = model.CandOff[ci + 1];
        for (int k = candStart; k < candEnd; k++)
        {
            if (model.CandAllRoomsBlocked[k])
                continue;
            if (Array.IndexOf(model.CandAllowedRooms[k], room) >= 0)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Re-place a ruined cluster into the single room it came from. The room's time grid was
    /// just emptied by the ruin, so a member placed there cannot create a room conflict; the
    /// only constraints left are the hard *time* pairs against classes that stay put.
    /// <para>
    /// Two rules keep the operator honest: a hard SameRoom group is placed, kept or moved as a
    /// unit (a half-moved group is a hard violation by construction), and a group that cannot
    /// fit the room falls back to its original placement, which is still free because the ruin
    /// removed it. Only a genuine clash then fails the whole attempt.
    /// </para>
    /// </summary>
    private static bool TryPlaceRuinClusterInRoom(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        int room,
        List<int> order,
        HashSet<int> ignore,
        Dictionary<int, (int TimeK, int RoomR)> original,
        List<(int ClassIdx, int TimeK, int RoomR)> states)
    {
        // The states reach the evaluator only once, after the loop, so it still reports the
        // room as empty while we place. Overlaps must therefore be checked against this pass's
        // own decisions (that omission produced conf 0->15).
        var chosen = new List<(int ClassIdx, int TimeK, int RoomR)>(order.Count);
        // Classes placed by this pass are still "unassigned" in the evaluator, so their times
        // have to be handed to the pair check explicitly, or a hard pair between two cluster
        // members is never verified (that is where `hard 0->N` came from).
        var pending = new Dictionary<int, int>(order.Count);
        var groups = new List<List<int>>();
        var seenGroups = new HashSet<int>();
        foreach (int ci in order)
        {
            int g = model.HardSameRoomGroup[ci];
            if (g < 0)
            {
                groups.Add(new List<int> { ci });
                continue;
            }
            if (!seenGroups.Add(g))
                continue;
            groups.Add(new List<int>(model.HardSameRoomMembers[g]));
        }

        foreach (var group in groups)
        {
            foreach (int ci in group)
                ignore.Remove(ci);

            var inRoom = new List<(int ClassIdx, int TimeK, int RoomR)>(group.Count);
            bool fits = true;
            foreach (int ci in group)
            {
                int k = model.HasRoom[ci] ? BestTimeInRoom(eval, model, ci, room, ignore, chosen, pending) : -1;
                if (k < 0)
                {
                    fits = false;
                    break;
                }
                inRoom.Add((ci, k, room));
            }
            if (fits)
            {
                foreach (var st in inRoom)
                {
                    if (Clashes(model, st.TimeK, st.RoomR, chosen))
                    {
                        fits = false;
                        break;
                    }
                }
            }

            if (!fits)
            {
                inRoom.Clear();
                foreach (int ci in group)
                {
                    if (!original.TryGetValue(ci, out var orig))
                        return false;
                    if (orig.RoomR < 0)
                    {
                        if (model.HasRoom[ci])
                            return false;
                        if (Clashes(model, orig.TimeK, orig.RoomR, chosen))
                            return false;
                        inRoom.Add((ci, orig.TimeK, orig.RoomR));
                        continue;
                    }
                    // Stay in the original room, at the original time when it is still free;
                    // otherwise take the cheapest free time there. Keeping the room is what
                    // preserves a hard SameRoom group, and the room is not shared with the
                    // anchor cluster's other groups unless the grid really says so.
                    int k = orig.TimeK;
                    if (Clashes(model, k, orig.RoomR, chosen) ||
                        !eval.IsRoomFreeIgnoring(ci, k, orig.RoomR, ignore))
                    {
                        k = BestTimeInRoom(eval, model, ci, orig.RoomR, ignore, chosen, pending);
                        if (k < 0)
                            return false;
                    }
                    inRoom.Add((ci, k, orig.RoomR));
                }
            }

            foreach (var st in inRoom)
            {
                chosen.Add(st);
                states.Add(st);
                if (st.TimeK >= 0)
                    pending[st.ClassIdx] = st.TimeK;
            }
        }
        return true;
    }

    /// <summary>Cheapest candidate of <paramref name="ci"/> that sits in <paramref name="room"/>
    /// without overlapping anything already chosen, or -1.</summary>
    private static int BestTimeInRoom(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        int ci,
        int room,
        HashSet<int> ignore,
        List<(int ClassIdx, int TimeK, int RoomR)> chosen,
        Dictionary<int, int> pending)
    {
        int bestK = -1;
        long bestPen = long.MaxValue;
        int candStart = model.CandOff[ci];
        int candEnd = model.CandOff[ci + 1];
        for (int k = candStart; k < candEnd; k++)
        {
            long pen = (long)model.CandPenalty[k] * model.WeightTime;
            if (pen >= bestPen)
                continue;
            if (model.CandAllRoomsBlocked[k])
                continue;
            if (Array.IndexOf(model.CandAllowedRooms[k], room) < 0)
                continue;
            if (!eval.AreHardTimePairsSatisfied(ci, k, ignore, pending))
                continue;
            if (!eval.IsRoomFreeIgnoring(ci, k, room, ignore))
                continue;
            if (Clashes(model, k, room, chosen))
                continue;
            bestPen = pen;
            bestK = k;
        }
        return bestK;
    }

    /// <summary>Time overlap of candidate <paramref name="k"/> with a class already placed in
    /// the same room by this pass.</summary>
    private static bool Clashes(
        ItcProblemModel model,
        int k,
        int room,
        List<(int ClassIdx, int TimeK, int RoomR)> chosen)
    {
        if (room < 0)
            return false;
        for (int c = 0; c < chosen.Count; c++)
        {
            if (chosen[c].RoomR != room)
                continue;
            int kj = chosen[c].TimeK;
            if (model.CandStart[k] < model.CandEnd[kj] && model.CandStart[kj] < model.CandEnd[k] &&
                (model.CandDays[k] & model.CandDays[kj]) != 0 &&
                (model.CandWeeks[k] & model.CandWeeks[kj]) != 0)
                return true;
        }
        return false;
    }

    private static bool TryGreedyReplaceRuinClass(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        int ci,
        HashSet<int> stillUnassigned,
        out int bestK,
        out int bestR)
    {
        bestK = -1;
        bestR = -1;
        int candStart = model.CandOff[ci];
        int candEnd = model.CandOff[ci + 1];
        // The lums/iku room grid is saturated (12821 meetings over 97 rooms), so demanding a
        // conflict-free room for every reinsertion fails: the first version rolled 39 of 39
        // ruins back. The greedy therefore ranks by (conflicts, cost) and the caller runs the
        // room-conflict BFS afterwards; the exact final check still decides acceptance.
        long bestScore = long.MaxValue;
        int bestConf = int.MaxValue;
        for (int k = candStart; k < candEnd; k++)
        {
            long pen = (long)model.CandPenalty[k] * model.WeightTime;
            if (pen > bestScore)
                continue;
            if (model.HasRoom[ci] && model.CandAllRoomsBlocked[k])
                continue;
            if (!eval.AreHardTimePairsSatisfied(ci, k, stillUnassigned))
                continue;
            int r = -1;
            int conf = 0;
            if (model.HasRoom[ci])
            {
                r = eval.FindBestRoomIgnoring(ci, k, stillUnassigned, out conf);
                if (r < 0)
                    continue;
                pen += (long)model.WeightRoom * model.GetClassRoomPen(ci, r);
            }
            if (conf > bestConf)
                continue;
            if (conf == bestConf && pen >= bestScore)
                continue;
            bestConf = conf;
            bestScore = pen;
            bestK = k;
            bestR = r;
        }
        return bestK >= 0;
    }

    // ── Deterministic budget + index/state consistency probe ───────────────────
    // Wall-clock budgets make two runs of the same seed diverge; ItcDeterministicEnabled
    // replaces them with a work counter so a fixed iteration budget is reproducible.
    [ThreadStatic] private static long _itcWorkLeft;

    private bool ItcBudgetExceeded(Stopwatch sw, long budgetMs)
        => Parameters != null && Parameters.ItcDeterministicEnabled
            ? _itcWorkLeft <= 0
            : sw.ElapsedMilliseconds >= budgetMs;

    /// <summary>
    /// Post-move probe: the owner's <c>assignedClassrooms</c> index must agree with the
    /// evaluator's <c>_chosenRoom</c>/<c>_chosenTime</c>. Enabled by ITC_DIAG_CONF=1 and reports
    /// the first operator that breaks the invariant — the "аудиторія вже зайнята" exceptions
    /// come from this drift, not from the move that throws.
    /// </summary>
    internal static class ItcConsistency
    {
        internal static long Checks, Failures;
        internal static string FirstFailure = "";

        internal static void Reset()
        {
            Interlocked.Exchange(ref Checks, 0);
            Interlocked.Exchange(ref Failures, 0);
            FirstFailure = "";
        }

        internal static void Check(Individual ind, string tag)
        {
            if (!ItcMoveDiag.Enabled)
                return;
            var eval = ind._itcEvaluator;
            if (eval == null)
                return;
            Interlocked.Increment(ref Checks);
            if (eval.CheckOwnerRoomIndex(out var detail))
                return;
            if (Interlocked.Increment(ref Failures) == 1)
                FirstFailure = $"{tag} -> {detail}";
        }

        internal static string Summary() =>
            $"consistency checks={Interlocked.Read(ref Checks)} failures={Interlocked.Read(ref Failures)}" +
            (FirstFailure.Length > 0 ? $" first={FirstFailure}" : "");
    }

    // ── OP:15 candidate ordering ──────────────────────────────────────────────
    // Three independent scratch buffers: the B-side (and the room-relief pass) build their
    // order while the A-side order is still being walked.
    [ThreadStatic] private static int[]? _candScratchA;
    [ThreadStatic] private static int[]? _candScratchB;
    [ThreadStatic] private static int[]? _candScratchC;

    // Seedable RNG for the opt-in ITC diversification. Everything in the OP:15/OP:14 hot
    // path used to be ordered by regret/index only, so all three seeds walked a
    // byte-identical trajectory and reported the same 1427 / 693.
    [ThreadStatic] private static Random? _itcRng;
    [ThreadStatic] private static int _itcRngSeed = int.MinValue;

    private static Random ItcRng(int seed)
    {
        int s = seed != 0 ? seed : 12345;
        if (_itcRng == null || _itcRngSeed != s)
        {
            _itcRng = new Random(s);
            _itcRngSeed = s;
        }
        return _itcRng;
    }

    /// <summary>
    /// Candidate time indices of one class, in the order OP:15 should try them, written into
    /// <paramref name="scratch"/> (grown on demand, reused across calls).
    /// <para>
    /// With <paramref name="slack"/> == 0 this is exactly the historical monotone scan: every
    /// candidate whose time penalty does not exceed the current one, in candidate-index order,
    /// with the current candidate excluded.
    /// </para>
    /// <para>
    /// With a positive slack the neighbourhood is widened: after the non-worsening candidates,
    /// every candidate that loses at most <paramref name="slack"/> time penalty is appended,
    /// sorted cheapest loss first. Without this the plateau acceptance had literally nothing
    /// to accept (measured: slackWins=0 over a full 60 s run on both lums instances).
    /// </para>
    /// </summary>
    /// <summary>
    /// Diversification knobs of one OP:15 call. Returns a null RNG and a zero window when
    /// <see cref="AlgorithmParams.ItcDiversifyEnabled"/> is off, which leaves every loop in
    /// its historical deterministic order.
    /// </summary>
    private (Random? Rng, int Window) SwapDiversify()
    {
        var p = Parameters;
        if (p == null || !p.ItcDiversifyEnabled)
            return (null, 0);
        return (ItcRng(p.RandomSeed), Math.Max(8, p.ItcTimeSwapCandLimit * 4));
    }

    private static int BuildCandOrder(
        ItcProblemModel model, int candStart, int candEnd, int kCur, int slack,
        Random? rng, int shuffleWindow, ref int[]? scratch)
    {
        int needed = Math.Max(1, candEnd - candStart);
        if (scratch == null || scratch.Length < needed)
            scratch = new int[Math.Max(needed, 256)];
        var buf = scratch;
        int cur = model.CandPenalty[kCur];
        _itcWorkLeft -= candEnd - candStart;
        if (_itcWorkLeft < -4096)
            _itcWorkLeft = -4096;
        int n = 0;
        for (int k = candStart; k < candEnd; k++)
        {
            if (k == kCur)
                continue;
            if (model.CandPenalty[k] > cur)
                continue;
            buf[n++] = k;
        }
        if (rng != null && shuffleWindow > 1)
        {
            // Only a bounded prefix is shuffled: every anchor would otherwise pay O(candidates)
            // and the tail of the list is never reached inside the per-call budget anyway.
            int w = Math.Min(Math.Min(n, shuffleWindow), 199);
            for (int i = w - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                (buf[i], buf[j]) = (buf[j], buf[i]);
            }
        }
        if (slack > 0)
        {
            int start = n;
            for (int k = candStart; k < candEnd; k++)
            {
                if (k == kCur)
                    continue;
                int d = model.CandPenalty[k] - cur;
                if (d <= 0 || d > slack)
                    continue;
                buf[n++] = k;
            }
            for (int i = start + 1; i < n; i++)
            {
                int v = buf[i];
                int dv = model.CandPenalty[v] - cur;
                int j = i - 1;
                while (j >= start && model.CandPenalty[buf[j]] - cur > dv)
                {
                    buf[j + 1] = buf[j];
                    j--;
                }
                buf[j + 1] = v;
            }
        }
        return n;
    }

    private Individual? TryItcTimeSwapApply(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        int[] unitA,
        int[] kAs,
        int[] unitB,
        int[] kBs,
        int before,
        bool allowNeutral,
        bool mutateInPlace,
        Dictionary<int, int>? preferredRooms = null,
        int acceptSlack = 0)
    {
        var movedClasses = new List<int>(unitA.Length + unitB.Length);
        var movedSet = new HashSet<int>();
        for (int i = 0; i < unitA.Length; i++)
            if (movedSet.Add(unitA[i])) movedClasses.Add(unitA[i]);
        for (int i = 0; i < unitB.Length; i++)
            if (movedSet.Add(unitB[i])) movedClasses.Add(unitB[i]);

        var targetK = new Dictionary<int, int>(movedClasses.Count);
        var targetR = new Dictionary<int, int>(movedClasses.Count);
        for (int i = 0; i < unitA.Length; i++) targetK[unitA[i]] = kAs[i];
        for (int i = 0; i < unitB.Length; i++) targetK[unitB[i]] = kBs[i];

        // Both sides leave at once, so a room freed by A is already available to B
        // when B's room is chosen (and vice versa).
        foreach (int ci in movedClasses)
        {
            int k = targetK[ci];
            if (!model.HasRoom[ci])
            {
                targetR[ci] = -1;
                continue;
            }
            // Prefer the room handed over by the partner (exchange flavour): it is
            // already free because the partner leaves at the same instant.
            if (preferredRooms != null && preferredRooms.TryGetValue(ci, out int pref) &&
                eval.IsRoomFreeIgnoring(ci, k, pref, movedSet))
            {
                targetR[ci] = pref;
                continue;
            }
            int r = eval.FindBestRoomIgnoring(ci, k, movedSet, out int conf);
            if (r < 0 || conf > 0)
            {
                // needs a room eviction chain: out of scope for a 15 ms trial
                Interlocked.Increment(ref ItcSwapRoomFail);
                return null;
            }
            targetR[ci] = r;
        }
        // Also refuse to create a second hard SameRoom violation by giving two
        // members of one hard-sync group two different rooms.
        for (int i = 0; i < unitA.Length; i++)
            if (targetR[unitA[i]] >= 0 && targetR[unitA[i]] != targetR[unitA[0]])
            {
                Interlocked.Increment(ref ItcSwapSyncRoomFail);
                return null;
            }
        for (int i = 0; i < unitB.Length; i++)
            if (targetR[unitB[i]] >= 0 && targetR[unitB[i]] != targetR[unitB[0]])
            {
                Interlocked.Increment(ref ItcSwapSyncRoomFail);
                return null;
            }

        var trackers = CollectClassTrackersList(eval, movedClasses);
        if (trackers.Count == 0)
            return null;

        var slotSnap = CaptureTouchedSnapshot(trackers);
        var evalSnap = eval.CaptureClassStates(movedClasses);
        long hardBefore = eval.HardPenaltyTotal;
        long confBefore = eval.RoomConflicts;

        var newStates = new (int ClassIdx, int TimeK, int RoomR)[movedClasses.Count];
        // The swap stays on `this` only when the caller asked for in-place mutation;
        // every other path hands the winning state to a clone and restores the original.
        bool keepOnThis = false;
        try
        {
            foreach (var t in trackers)
                SetSlotUnAssigned(t);

            for (int i = 0; i < movedClasses.Count; i++)
            {
                int ci = movedClasses[i];
                int k = targetK[ci];
                int r = targetR[ci];
                var dto = r >= 0 ? eval.GetRoomDto(r) : null;
                var arr = eval.GetClassTrackers(ci);
                // One (date, pair) per meeting: an ITC class can span several weeks, and
                // writing the first meeting's date to all trackers double-books the room
                // in the owner's assignedClassrooms index.
                var domains = new DomainValue[arr.Length];
                if (!model.TryGetCandidateDomains(k, domains))
                    return null;
                for (int j = 0; j < arr.Length; j++)
                {
                    arr[j].ScheduleSlot.Classroom = dto;
                    SetSlotAssignedGenetic(arr[j], domains[j]);
                }
                newStates[i] = (ci, k, r);
            }

            // No full classroom-index rebuild here: SetSlotUnAssigned /
            // SetSlotAssignedGenetic already keep assignedClassrooms consistent, and
            // rebuilding it per trial dominated the 15 ms budget. The winning move
            // rebuilds once, below.
            eval.ApplyClassStatesExact(newStates);
            int after = eval.Estimate();

            bool strict = after > before;
            bool neutral = !strict && allowNeutral && after == before &&
                           eval.HardPenaltyTotal <= hardBefore &&
                           eval.RoomConflicts <= confBefore;
            // Slack step: the pair swap is the only room-feasible flavour on a saturated
            // lums grid, so without this branch the plateau acceptance had nothing to
            // accept at all (measured slackWins=0 before the change).
            bool slackStep = !strict && !neutral && acceptSlack > 0 &&
                             after >= before - acceptSlack &&
                             eval.HardPenaltyTotal <= hardBefore &&
                             eval.RoomConflicts <= confBefore;
            Interlocked.Increment(ref ItcSwapScored);
            if (after - before < Interlocked.Read(ref ItcSwapBestNeg))
                Interlocked.Exchange(ref ItcSwapBestNeg, after - before);
            if (slackStep)
                ItcSwapSlackHistogram.Record(before - after, acceptSlack);
            if (!strict && !neutral && !slackStep)
            {
                ItcSwapSlackHistogram.RecordRejected(before - after, acceptSlack);
                Interlocked.Increment(ref ItcSwapNoGain);
                ItcSwapPassStats.OnReject();
                return null;
            }

            if (strict)
            {
                Interlocked.Increment(ref ItcSwapWins);
                Interlocked.Add(ref ItcSwapTotalGain, after - before);
                ItcSwapPassStats.OnStrict();
            }
            else if (neutral)
            {
                Interlocked.Increment(ref ItcSwapNeutralWins);
                ItcSwapPassStats.OnNeutral();
            }
            else
            {
                Interlocked.Increment(ref ItcSwapSlackWins);
                ItcSwapPassStats.OnSlack();
            }

            // Фаза 1A: прийнятий обмін A↔B — реальна пара зв'язності для JEPA
            // (coupling-модель вчиться на тому, кого саме витісняють/обмінюють).
            if (Diagnostics.OnlineRuinJepa.Enabled && movedClasses.Count >= 2)
            {
                Diagnostics.OnlineRuinJepa.RecordPair(model, movedClasses[0], movedClasses[1], site: 3);
            }

            if (mutateInPlace)
            {
                RebuildClassroomIndex();
                currentEstimation = after;
                keepOnThis = true;
                return this;
            }

            // CloneHelper.clone copies the applied placement, so the clone carries the
            // swapped schedule while `this` is rolled back in the finally block.
            var clone = CloneHelper.clone(this);
            clone.currentEstimation = after;
            return clone;
        }
        catch
        {
            Interlocked.Increment(ref ItcSwapApplyThrow);
            return null;
        }
        finally
        {
            if (!keepOnThis)
            {
                RestoreTouchedSnapshotAndEval(trackers, slotSnap, evalSnap);
                currentEstimation = before;
            }
        }
    }

    // ── FEASIBILITY REPAIR ────────────────────────────────────────────────────
    //
    // A hard-infeasible seed (iku-fal17: roomConf 119, hardSR 3, hardVio 4) cannot be
    // dug out by any improving move: every improving neighbour is measured with a
    // 1e6-per-unit hard penalty, so the search rejects all of them. The repair below
    // is lexicographic on (hard violations + room conflicts) first and soft cost
    // second, and it never makes one worse to improve the other.
    //
    // The operator is gated on a non-zero violation count, so a feasible schedule
    // pays one comparison per call and nothing else.
    internal static long ItcRepairCalls, ItcRepairWins, ItcRepairTicks, ItcRepairHardGain, ItcRepairConfGain;

    internal static string ItcRepairTelemetry() =>
        $"repairCalls={Interlocked.Read(ref ItcRepairCalls)} wins={Interlocked.Read(ref ItcRepairWins)}" +
        $" hardGain={Interlocked.Read(ref ItcRepairHardGain)} confGain={Interlocked.Read(ref ItcRepairConfGain)}" +
        $" ms={Interlocked.Read(ref ItcRepairTicks) * 1000.0 / Stopwatch.Frequency:F1}";

    /// <summary>
    /// Lexicographic repair of a hard-infeasible ITC schedule.
    /// <para>
    /// Priority: (hard violations + room conflicts) down, then soft cost down. Each
    /// pass tries hard SameRoom alignment, multi-hop room-conflict repair and
    /// hard-clean relocation of the classes inside violated hard pairs, and every
    /// trial is scored with the exact incremental evaluator and rolled back exactly
    /// when it does not strictly improve the lexicographic key.
    /// </para>
    /// </summary>
    /// <returns><c>true</c> when the schedule changed.</returns>
    internal bool TryItcFeasibilityRepair(long budgetMs = 40, int maxPasses = 6)
    {
        var eval = _itcEvaluator;
        if (eval == null || !eval.JointRooms)
            return false;
        // The whole gate: feasible schedules pay one comparison.
        if (eval.CurrentHardViolations == 0 && eval.CurrentRoomConflicts == 0)
            return false;

        long t0 = Stopwatch.GetTimestamp();
        Interlocked.Increment(ref ItcRepairCalls);
        try
        {
            if (!isInit)
                PreparePrivateGeneticCache();
            var sw = Stopwatch.StartNew();
            long budget = Math.Max(1L, budgetMs);
            long deadlineTicks = Stopwatch.GetTimestamp() + budget * Stopwatch.Frequency / 1000;
            var model = eval.Model;

            long hard0 = eval.CurrentHardViolations;
            long conf0 = eval.CurrentRoomConflicts;
            long hardLast = hard0, confLast = conf0;

            // Whole-schedule capture so a repair pass that ends anywhere but strictly
            // better can be undone exactly. In-place repair without this guard is how
            // the first version lost 951 hard units and 763 room conflicts instead of
            // removing them.
            var allClasses = new int[model.ClassCount];
            for (int i = 0; i < allClasses.Length; i++)
                allClasses[i] = i;
            var evalSnap = eval.CaptureClassStates(allClasses);
            var roomSnap = new ClassroomDTO?[model.ClassCount];
            for (int ci = 0; ci < model.ClassCount; ci++)
            {
                var arr = eval.GetClassTrackers(ci);
                roomSnap[ci] = arr.Length > 0 ? arr[0].ScheduleSlot.Classroom : null;
            }

            bool any = false;
            for (int pass = 0; pass < maxPasses; pass++)
            {
                if (sw.ElapsedMilliseconds >= budget)
                    break;

                bool moved = false;
                moved |= AlignHardSameRoomPairs(eval, model);
                if (eval.CurrentRoomConflicts > 0)
                {
                    // The deadline is what keeps one OP:16 call inside its own budget: the BFS
                    // alone was 123 s on iku-fal17 and ate the entire 60 s search budget.
                    moved |= eval.RunRoomConflictRepairBfs(5, 64, deadlineTicks) > 0;
                }
                if (eval.CurrentHardViolations > 0)
                    moved |= RelocateHardViolatedClasses(eval, model, sw, budget);

                if (!moved)
                    break;

                long hard = eval.CurrentHardViolations;
                long conf = eval.CurrentRoomConflicts;
                // Lexicographic guard: never trade more hard violations for fewer room
                // conflicts, or the other way round.
                if (hard > hardLast || (hard == hardLast && conf > confLast))
                    break;
                if (hard == hardLast && conf == confLast)
                    break;
                any = true;
                hardLast = hard;
                confLast = conf;
                if (hard == 0 && conf == 0)
                    break;
            }

            // A pass can improve the key and a later step of the SAME pass can give it
            // back (the room repair used to re-split a hard SameRoom clique right after
            // the alignment fixed it). Only a final state that is strictly better than
            // the starting one may stay; anything else is rolled back in full.
            long hardEnd = eval.CurrentHardViolations;
            long confEnd = eval.CurrentRoomConflicts;
            bool betterOverall = hardEnd < hard0 || (hardEnd == hard0 && confEnd < conf0);
            if (!any || !betterOverall)
            {
                RestoreFeasibilitySnapshot(eval, roomSnap, evalSnap);
                return false;
            }

            RebuildClassroomIndex();
            currentEstimation = eval.Estimate();
            Interlocked.Increment(ref ItcRepairWins);
            Interlocked.Add(ref ItcRepairHardGain, hard0 - eval.CurrentHardViolations);
            Interlocked.Add(ref ItcRepairConfGain, conf0 - eval.CurrentRoomConflicts);
            return true;
        }
        finally
        {
            Interlocked.Add(ref ItcRepairTicks, Stopwatch.GetTimestamp() - t0);
        }
    }

    /// <summary>
    /// Gives every violated hard SameRoom pair one shared room, applied atomically to
    /// the whole clique so the two classes are never momentarily split further.
    /// </summary>
    private bool AlignHardSameRoomPairs(ItcIncrementalEvaluator eval, ItcProblemModel model)
    {
        var pairs = new List<(int PairIdx, int A, int B)>(8);
        if (eval.CollectViolatedHardSameRoomPairs(pairs, 8) == 0)
            return false;

        bool moved = false;
        foreach (var (_, a, b) in pairs)
        {
            int ka = eval.GetChosenTime(a);
            int kb = eval.GetChosenTime(b);
            if (ka < 0 || kb < 0)
                continue;

            // Members of other hard SameRoom cliques must keep their own room, so the
            // pair only moves together with its own group.
            var moved2 = new HashSet<int> { a, b };
            int r = eval.FindCommonFreeRoom(a, ka, b, kb, moved2);
            if (r < 0)
                continue;

            if (ApplyRoomOnlyChange(eval, model, a, r) && ApplyRoomOnlyChange(eval, model, b, r))
                moved = true;
        }
        return moved;
    }

    /// <summary>
    /// Restores the whole schedule to the snapshot taken at the start of the repair.
    /// Rooms go back through the owner DTO first, then the evaluator state is placed
    /// exactly, so both sides agree on the rollback.
    /// </summary>
    private void RestoreFeasibilitySnapshot(
        ItcIncrementalEvaluator eval,
        ClassroomDTO?[] roomSnap,
        (int ClassIdx, int TimeK, int RoomR)[] evalSnap)
    {
        for (int ci = 0; ci < roomSnap.Length; ci++)
        {
            var arr = eval.GetClassTrackers(ci);
            for (int j = 0; j < arr.Length; j++)
                arr[j].ScheduleSlot.Classroom = roomSnap[ci];
        }
        eval.ApplyClassStatesExact(evalSnap);
        RebuildClassroomIndex();
        currentEstimation = eval.Estimate();
    }

    /// <summary>
    /// Writes one room through the owner DTO and the incremental evaluator at once.
    /// The single-class <see cref="ApplyClassStatesExact"/> path is reused so the
    /// room bookkeeping stays exact.
    /// </summary>
    private bool ApplyRoomOnlyChange(ItcIncrementalEvaluator eval, ItcProblemModel model, int ci, int r)
    {
        int k = eval.GetChosenTime(ci);
        if (k < 0)
            return false;
        var trackers = CollectClassTrackersList(eval, new[] { ci });
        if (trackers.Count == 0)
            return false;

        var dto = r >= 0 ? eval.GetRoomDto(r) : null;
        foreach (var t in trackers)
            t.ScheduleSlot.Classroom = dto;

        eval.ApplyClassStatesExact(new[] { (ci, k, r) });
        return true;
    }

    /// <summary>
    /// Moves a class that sits in a violated hard pair to a time where all of its hard
    /// pairs hold, keeping a conflict-free room. Accepted only on a strict decrease of
    /// the hard violation count (or of hard + room conflicts together).
    /// </summary>
    private bool RelocateHardViolatedClasses(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        Stopwatch sw,
        long budgetMs)
    {
        var classes = new List<int>(8);
        if (eval.CollectHardDistViolatedClasses(classes, 12) == 0)
            return false;

        bool moved = false;
        foreach (int ci in classes)
        {
            if (ItcBudgetExceeded(sw, budgetMs))
                break;

            var unit = GetHardSyncUnit(model, ci);
            var unitSet = new HashSet<int>(unit);
            int curK = eval.GetChosenTime(ci);
            if (curK < 0)
                continue;

            int candStart = model.CandOff[ci];
            int candEnd = model.CandOff[ci + 1];
            int scanned = 0;
            for (int k = candStart; k < candEnd && scanned < 64; k++)
            {
                if (k == curK)
                    continue;
                if (model.CandAllRoomsBlocked[k] && UnitNeedsRoom(model, unit))
                    continue;
                scanned++;

                if (!TryResolveUnitAtCandidate(model, unit, ci, k, out var ks))
                    continue;
                if (!eval.AreHardTimePairsSatisfied(ci, k, unitSet))
                    continue;

                int conf = 0;
                int r = model.HasRoom[ci] ? eval.FindBestRoomIgnoring(ci, k, unitSet, out conf) : -1;
                if (model.HasRoom[ci] && (r < 0 || conf > 0))
                    continue;

                long hardBefore = eval.CurrentHardViolations;
                long confBefore = eval.CurrentRoomConflicts;
                if (!TryApplyUnitMoveExact(eval, model, unit, ks, out var states))
                    continue;

                long hardAfter = eval.CurrentHardViolations;
                long confAfter = eval.CurrentRoomConflicts;
                bool better = hardAfter < hardBefore ||
                              (hardAfter == hardBefore && confAfter < confBefore);
                if (better && TryAssignRoomsExact(eval, unit, ks))
                {
                    moved = true;
                    break;
                }

                eval.ApplyClassStatesExact(states);
            }
        }
        return moved;
    }

    /// <summary>Applies a hard-sync unit move (time only, rooms follow) exactly.</summary>
    private bool TryApplyUnitMoveExact(
        ItcIncrementalEvaluator eval,
        ItcProblemModel model,
        int[] unit,
        int[] ks,
        out (int ClassIdx, int TimeK, int RoomR)[] states)
    {
        states = new (int, int, int)[unit.Length];
        for (int i = 0; i < unit.Length; i++)
            states[i] = (unit[i], ks[i], eval.GetChosenRoom(unit[i]));
        eval.ApplyClassStatesExact(states);
        return true;
    }

    /// <summary>Re-assigns conflict-free rooms to a moved unit and syncs the owner DTO.</summary>
    private bool TryAssignRoomsExact(ItcIncrementalEvaluator eval, int[] unit, int[] ks)
    {
        var movedSet = new HashSet<int>(unit);
        var states = new (int ClassIdx, int TimeK, int RoomR)[unit.Length];
        for (int i = 0; i < unit.Length; i++)
        {
            int ci = unit[i];
            int conf = 0;
            int r = eval.Model.HasRoom[ci]
                ? eval.FindBestRoomIgnoring(ci, ks[i], movedSet, out conf)
                : -1;
            if (eval.Model.HasRoom[ci] && (r < 0 || conf > 0))
                return false;
            states[i] = (ci, ks[i], r);
        }

        foreach (var (ci, _, r) in states)
        {
            var arr = eval.GetClassTrackers(ci);
            var dto = r >= 0 ? eval.GetRoomDto(r) : null;
            foreach (var t in arr)
                t.ScheduleSlot.Classroom = dto;
        }
        eval.ApplyClassStatesExact(states);
        return true;
    }
}
