using System.Diagnostics;
using AcaTime.Algorithm.Genetic.Services.CheapEval;

namespace AcaTime.Algorithm.Genetic.Models.Genetic;

/// <summary>
/// OP:20 — persistent class-level joint <c>(time, room)</c> LAHC burst (meta Arm 5).
/// <para>
/// The operator works entirely on a detached <see cref="ItcIncrementalEvaluator"/> clone
/// (no <c>SlotTracker</c> / <c>ScheduleSlotDTO</c> work): four exact class-level moves —
/// joint relocate, room relocate / two-class room swap, two-class time swap with a single
/// blocker eviction, and a 3–5 class mini-ruin — are accepted by Late Acceptance Hill
/// Climbing over a 400-slot history. The trajectory persists between Arm 5 blocks, so a
/// run keeps crossing barriers instead of restarting from the live schedule every 20 ms.
/// Only when the best detached state beats the live one is it committed to the
/// <see cref="Individual"/> (two-phase unassign/assign, then one exact evaluator apply).
/// </para>
/// </summary>
public partial class Individual
{
    private const int BurstNoMove = int.MinValue;

    /// <summary>
    /// Runs one OP:20 block. <paramref name="stepCap"/> &gt; 0 replaces the wall-clock
    /// budget with a fixed step count (deterministic mode and tests).
    /// </summary>
    internal void TryItcClassJointBurst(
        ItcJointBurstState st, Random rng, int budgetMs, int stepCap)
    {
        var eval = _itcEvaluator;
        if (eval == null)
            return;
        var model = eval.Model;
        st.EnsureCapacity(model);

        int entryEst = eval.Estimate();
        if (eval.CurrentHardViolations != 0 || eval.CurrentRoomConflicts != 0)
            return;

        if (st.Shadow == null)
        {
            st.Shadow = eval.CloneDetached();
            st.BestEst = entryEst;
            st.Shadow.CopyChosenState(st.BestTime, st.BestRoom);
            Array.Fill(st.LahcHist, entryEst);
            st.Steps = 0;
            st.StepsSinceBest = 0;
            st.RefreshHot(st.Shadow, model);
        }
        else if (entryEst > st.BestEst)
        {
            // Another arm (OP:14/OP:15/OP:17) found a better solution: restart the
            // trajectory from it instead of optimising a stale landscape.
            st.Shadow.CopyStateFrom(eval);
            st.BestEst = entryEst;
            st.Shadow.CopyChosenState(st.BestTime, st.BestRoom);
            Array.Fill(st.LahcHist, entryEst);
            st.StepsSinceBest = 0;
            st.RefreshHot(st.Shadow, model);
        }

        var shadow = st.Shadow;
        var hist = st.LahcHist;
        int cur = shadow.CurrentScalarScore();
        long t0 = Stopwatch.GetTimestamp();
        bool stepBounded = stepCap > 0;
        long deadline = stepBounded || Parameters?.ItcDeterministicEnabled == true
            ? long.MaxValue
            : t0 + budgetMs * Stopwatch.Frequency / 1000;
        int limit = stepBounded ? stepCap : int.MaxValue;
        int local = 0;
        int sinceHot = 0;

        while (local < limit)
        {
            if (deadline != long.MaxValue && (local & 15) == 0 &&
                Stopwatch.GetTimestamp() >= deadline)
                break;

            if (sinceHot >= ItcJointBurstState.HotRefreshEvery)
            {
                st.RefreshHot(shadow, model);
                sinceHot = 0;
            }

            int roll = rng.Next(100);
            int after;
            if (roll < 45)
                after = TryBurstRelocate(st, shadow, model, rng);
            else if (roll < 65)
                after = TryBurstRoomMove(st, shadow, model, rng);
            else if (roll < 90)
                after = TryBurstTwoClass(st, shadow, model, rng);
            else
                after = TryBurstMiniRuin(st, shadow, model, rng);

            int v = (int)(st.Steps % ItcJointBurstState.LahcLength);
            if (after != BurstNoMove)
            {
                bool feasible = shadow.CurrentHardViolations == 0 &&
                                shadow.CurrentRoomConflicts == 0;
                if (feasible && (after >= cur || after >= hist[v]))
                {
                    cur = after;
                    if (cur > hist[v])
                        hist[v] = cur;
                    if (cur > st.BestEst)
                    {
                        st.BestEst = cur;
                        shadow.CopyChosenState(st.BestTime, st.BestRoom);
                        st.StepsSinceBest = 0;
                        st.RefreshHot(shadow, model);
                        sinceHot = 0;
                    }
                    else
                    {
                        st.StepsSinceBest++;
                    }
                }
                else
                {
                    shadow.RestoreClassStatesExact(st.MoveOld.AsSpan(0, st.LastMoveCount));
                    st.StepsSinceBest++;
                }
            }
            else
            {
                st.StepsSinceBest++;
            }

            st.Steps++;
            local++;
            sinceHot++;

            if (st.StepsSinceBest >= ItcJointBurstState.ReheatAfterSteps)
                cur = ReheatBurst(st, shadow, model);
        }

        long ms = (Stopwatch.GetTimestamp() - t0) * 1000 / Stopwatch.Frequency;
        st.Calls++;
        st.TotalSteps += local;
        st.TotalMs += ms;
        st.LastBestEst = st.BestEst;

        if (st.BestEst > entryEst)
            CommitBurst(st, eval, model);
    }

    /// <summary>
    /// Rolls the detached state back to the best point and lowers the LAHC history by a
    /// margin proportional to the remaining cost, so the next steps may accept worsening
    /// moves again. Returns the restored score.
    /// </summary>
    private static int ReheatBurst(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow, ItcProblemModel model)
    {
        int n = model.ClassCount;
        var all = st.AllStates;
        for (int ci = 0; ci < n; ci++)
            all[ci] = (ci, st.BestTime[ci], st.BestRoom[ci]);
        shadow.RestoreClassStatesExact(all.AsSpan(0, n));

        int margin = Math.Clamp((1_000_000 - st.BestEst) / 25, 10, 120);
        Array.Fill(st.LahcHist, st.BestEst - margin);
        st.StepsSinceBest = 0;
        st.Reheats++;
        return st.BestEst;
    }

    /// <summary>
    /// Two-phase commit of the winning detached state: unassign every tracker of every
    /// changed class first, then write the candidate domains and rooms, then apply the same
    /// states to the live evaluator exactly once. This is the pattern that avoids the
    /// intermediate room collision in <c>assignedClassrooms</c> (see TryItcTimeSwapApply).
    /// </summary>
    private void CommitBurst(
        ItcJointBurstState st, ItcIncrementalEvaluator eval, ItcProblemModel model)
    {
        var changed = st.Changed;
        changed.Clear();
        for (int ci = 0; ci < model.ClassCount; ci++)
        {
            if (st.BestTime[ci] != eval.GetChosenTime(ci) ||
                st.BestRoom[ci] != eval.GetChosenRoom(ci))
                changed.Add(ci);
        }
        if (changed.Count == 0)
        {
            currentEstimation = eval.Estimate();
            return;
        }

        // Validate every candidate/domain pair before touching a single tracker: a failed
        // TryGetCandidateDomains after the unassign phase would leave slots unassigned.
        for (int i = 0; i < changed.Count; i++)
        {
            int ci = changed[i];
            int k = st.BestTime[ci];
            if (k < 0 || k >= model.CandPair.Length)
                return;
            int meetings = eval.GetClassTrackers(ci).Length;
            if (model.CandMeetingDays[k].Length != meetings ||
                st.Domains.Length < meetings)
                return;
        }

        var trackers = st.CommitTrackers;
        trackers.Clear();
        for (int i = 0; i < changed.Count; i++)
        {
            var arr = eval.GetClassTrackers(changed[i]);
            for (int j = 0; j < arr.Length; j++)
                if (arr[j].IsAssigned)
                    trackers.Add(arr[j]);
        }
        if (trackers.Count == 0)
            return;

        foreach (var t in trackers)
            SetSlotUnAssigned(t);

        int stateCount = 0;
        for (int i = 0; i < changed.Count; i++)
        {
            int ci = changed[i];
            int k = st.BestTime[ci];
            int r = st.BestRoom[ci];
            var arr = eval.GetClassTrackers(ci);
            if (!model.TryGetCandidateDomains(k, st.Domains.AsSpan(0, arr.Length)))
                return;
            var dto = r >= 0 ? eval.GetRoomDto(r) : null;
            for (int j = 0; j < arr.Length; j++)
            {
                arr[j].ScheduleSlot.Classroom = dto;
                SetSlotAssignedGenetic(arr[j], st.Domains[j]);
            }
            st.AllStates[stateCount++] = (ci, k, r);
        }

        eval.ApplyClassStatesExact(st.AllStates.AsSpan(0, stateCount));
        RepairRoomIndexEntries(trackers);
        currentEstimation = eval.Estimate();
        st.Commits++;
        st.ChangedClasses += changed.Count;

        if (currentEstimation != st.BestEst)
        {
            // A seed-matching mismatch (class without a candidate) can make the committed
            // score differ from the detached one; keep both states aligned.
            st.Shadow!.CopyStateFrom(eval);
            st.BestEst = currentEstimation;
            st.Shadow.CopyChosenState(st.BestTime, st.BestRoom);
            Array.Fill(st.LahcHist, st.BestEst);
            st.StepsSinceBest = 0;
        }
        st.LastBestEst = st.BestEst;
    }

    // ── Move A: joint (time, room) relocate of one class (~45 %) ──────────────

    private static int TryBurstRelocate(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow, ItcProblemModel model, Random rng)
    {
        int ci = PickBurstClass(st, model, rng);
        if (ci < 0 || model.HardSyncGroup[ci] >= 0 || model.HardSameRoomGroup[ci] >= 0)
            return BurstNoMove;

        int oldK = shadow.GetChosenTime(ci);
        int oldR = shadow.GetChosenRoom(ci);
        int lo = model.CandOff[ci];
        int hi = model.CandOff[ci + 1];
        if (hi - lo <= 1 || oldK < 0)
            return BurstNoMove;

        int k = lo + rng.Next(hi - lo);
        if (k == oldK)
            return BurstNoMove;
        if (model.HasRoom[ci] && model.CandAllRoomsBlocked[k])
            return BurstNoMove;
        if (!shadow.AreHardTimePairsSatisfied(ci, k))
            return BurstNoMove;

        int r = -1;
        if (model.HasRoom[ci])
        {
            if (rng.Next(100) < 80)
            {
                r = shadow.FindBestRoomIgnoring(ci, k, null, out int conf);
                if (r < 0 || conf != 0)
                    return BurstNoMove;
            }
            else
            {
                var rooms = model.CandAllowedRooms[k];
                if (rooms.Length == 0)
                    return BurstNoMove;
                r = rooms[rng.Next(rooms.Length)];
                if (!shadow.IsRoomFreeIgnoring(ci, k, r, null))
                    return BurstNoMove;
            }
        }

        st.MoveOld[0] = (ci, oldK, oldR);
        st.MoveNew[0] = (ci, k, r);
        st.LastMoveCount = 1;
        shadow.ApplyClassStatesExact(st.MoveNew.AsSpan(0, 1));
        return shadow.CurrentScalarScore();
    }

    // ── Move B: room relocate or two-class room swap at fixed times (~20 %) ───

    private static int TryBurstRoomMove(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow, ItcProblemModel model, Random rng)
    {
        int ci = PickBurstRoomClass(st, model, rng);
        if (ci < 0 || model.HardSyncGroup[ci] >= 0 || model.HardSameRoomGroup[ci] >= 0)
            return BurstNoMove;

        int curK = shadow.GetChosenTime(ci);
        int oldR = shadow.GetChosenRoom(ci);
        if (curK < 0 || model.CandAllRoomsBlocked[curK])
            return BurstNoMove;
        var rooms = model.CandAllowedRooms[curK];
        if (rooms.Length == 0)
            return BurstNoMove;

        int r2 = rooms[rng.Next(rooms.Length)];
        if (r2 == oldR)
            return BurstNoMove;

        if (shadow.IsRoomFreeIgnoring(ci, curK, r2, null))
        {
            st.MoveOld[0] = (ci, curK, oldR);
            st.MoveNew[0] = (ci, curK, r2);
            st.LastMoveCount = 1;
            shadow.ApplyClassStatesExact(st.MoveNew.AsSpan(0, 1));
            return shadow.CurrentScalarScore();
        }

        shadow.GetRoomOverlappingClasses(ci, curK, r2, st.Blockers);
        if (st.Blockers.Count != 1)
            return BurstNoMove;
        int cj = st.Blockers[0];
        if (cj == ci || model.HardSyncGroup[cj] >= 0 || model.HardSameRoomGroup[cj] >= 0)
            return BurstNoMove;
        int kj = shadow.GetChosenTime(cj);
        if (kj < 0)
            return BurstNoMove;

        st.Ignored.Clear();
        st.Ignored.Add(ci);
        st.Ignored.Add(cj);

        int rB = -1;
        if (oldR >= 0 && shadow.IsRoomFreeIgnoring(cj, kj, oldR, st.Ignored))
            rB = oldR;
        else
            rB = FindBurstFreeRoom(shadow, model, cj, kj, st.Ignored, forbidden: r2);
        if (rB < 0)
            return BurstNoMove;

        st.MoveOld[0] = (ci, curK, oldR);
        st.MoveOld[1] = (cj, kj, shadow.GetChosenRoom(cj));
        st.MoveNew[0] = (ci, curK, r2);
        st.MoveNew[1] = (cj, kj, rB);
        st.LastMoveCount = 2;
        shadow.ApplyClassStatesExact(st.MoveNew.AsSpan(0, 2));
        return shadow.CurrentScalarScore();
    }

    // ── Move C: two-class time swap / single-blocker eviction (~25 %) ─────────

    private static int TryBurstTwoClass(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow, ItcProblemModel model, Random rng)
    {
        int ci = PickBurstClass(st, model, rng);
        if (ci < 0 || model.HardSyncGroup[ci] >= 0 || model.HardSameRoomGroup[ci] >= 0)
            return BurstNoMove;

        int curK = shadow.GetChosenTime(ci);
        int curR = shadow.GetChosenRoom(ci);
        if (curK < 0)
            return BurstNoMove;
        int lo = model.CandOff[ci];
        int hi = model.CandOff[ci + 1];
        if (hi - lo <= 1)
            return BurstNoMove;

        int kA = curK;
        int curPen = model.CandPenalty[curK];
        for (int tries = 0; tries < 10; tries++)
        {
            int k = lo + rng.Next(hi - lo);
            if (k == curK)
                continue;
            if (model.HasRoom[ci] && model.CandAllRoomsBlocked[k])
                continue;
            if (rng.Next(100) < 30 || model.CandPenalty[k] <= curPen || tries >= 6)
            {
                kA = k;
                break;
            }
        }
        if (kA == curK)
            return BurstNoMove;

        int hardBlockers = shadow.CollectHardTimeBlockers(ci, kA, null, null, 2, st.Blockers);
        if (hardBlockers == 0)
            return TryBurstRelocateWithRoomBlocker(st, shadow, model, ci, curK, kA, curR, rng);
        if (hardBlockers != 1)
            return BurstNoMove;

        int cj = st.Blockers[0];
        if (cj == ci || model.HardSyncGroup[cj] >= 0 || model.HardSameRoomGroup[cj] >= 0)
            return BurstNoMove;
        int kj = shadow.GetChosenTime(cj);
        if (kj < 0)
            return BurstNoMove;

        st.Ignored.Clear();
        st.Ignored.Add(ci);
        st.Ignored.Add(cj);

        int rA = FindBurstFreeRoom(shadow, model, ci, kA, st.Ignored, forbidden: -1);
        if (rA < 0 && model.HasRoom[ci])
            return BurstNoMove;

        // Preferred: the blocker takes ci's old time (a true swap). Candidate indices are
        // class-specific, so ci's curK must be mapped to cj's equivalent candidate rather
        // than reused raw (that produced out-of-range _chosenTime and a meaningless score).
        int kCjSwap = FindEquivalentCandidate(model, cj, curK);
        if (kCjSwap >= 0 &&
            shadow.AreHardPairCompatibleTwo(ci, kA, cj, kCjSwap) &&
            shadow.AreHardTimePairsSatisfied(cj, kCjSwap, st.Ignored, null))
        {
            int rB = FindBurstFreeRoom(shadow, model, cj, kCjSwap, st.Ignored, forbidden: rA);
            if (rB >= 0 || !model.HasRoom[cj])
            {
                st.MoveOld[0] = (ci, curK, curR);
                st.MoveOld[1] = (cj, kj, shadow.GetChosenRoom(cj));
                st.MoveNew[0] = (ci, kA, rA);
                st.MoveNew[1] = (cj, kCjSwap, rB);
                st.LastMoveCount = 2;
                shadow.ApplyClassStatesExact(st.MoveNew.AsSpan(0, 2));
                return shadow.CurrentScalarScore();
            }
        }

        // Fallback: up to six random candidates for the blocker.
        int cjLo = model.CandOff[cj];
        int cjHi = model.CandOff[cj + 1];
        if (cjHi - cjLo <= 0)
            return BurstNoMove;
        for (int tries = 0; tries < 6; tries++)
        {
            int kB = cjLo + rng.Next(cjHi - cjLo);
            if (kB == kj)
                continue;
            if (model.HasRoom[cj] && model.CandAllRoomsBlocked[kB])
                continue;
            if (!shadow.AreHardPairCompatibleTwo(ci, kA, cj, kB) ||
                !shadow.AreHardTimePairsSatisfied(cj, kB, st.Ignored, null))
                continue;
            int rB = FindBurstFreeRoom(shadow, model, cj, kB, st.Ignored, forbidden: rA);
            if (rB < 0 && model.HasRoom[cj])
                continue;
            st.MoveOld[0] = (ci, curK, curR);
            st.MoveOld[1] = (cj, kj, shadow.GetChosenRoom(cj));
            st.MoveNew[0] = (ci, kA, rA);
            st.MoveNew[1] = (cj, kB, rB);
            st.LastMoveCount = 2;
            shadow.ApplyClassStatesExact(st.MoveNew.AsSpan(0, 2));
            return shadow.CurrentScalarScore();
        }
        return BurstNoMove;
    }

    /// <summary>
    /// Time move with zero hard blockers: if the best room at the new time is taken by one
    /// class, evict that class to a free room at its current time (or a free candidate).
    /// </summary>
    private static int TryBurstRelocateWithRoomBlocker(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow, ItcProblemModel model,
        int ci, int curK, int kA, int curR, Random rng)
    {
        if (!model.HasRoom[ci])
        {
            st.MoveOld[0] = (ci, curK, curR);
            st.MoveNew[0] = (ci, kA, -1);
            st.LastMoveCount = 1;
            shadow.ApplyClassStatesExact(st.MoveNew.AsSpan(0, 1));
            return shadow.CurrentScalarScore();
        }

        int rA = shadow.FindBestRoomIgnoring(ci, kA, null, out int conf);
        if (conf == 0 && rA >= 0)
        {
            st.MoveOld[0] = (ci, curK, curR);
            st.MoveNew[0] = (ci, kA, rA);
            st.LastMoveCount = 1;
            shadow.ApplyClassStatesExact(st.MoveNew.AsSpan(0, 1));
            return shadow.CurrentScalarScore();
        }

        var rooms = model.CandAllowedRooms[kA];
        if (rooms.Length == 0)
            return BurstNoMove;
        rA = rooms[rng.Next(rooms.Length)];
        shadow.GetRoomOverlappingClasses(ci, kA, rA, st.Blockers);
        if (st.Blockers.Count != 1)
            return BurstNoMove;
        int cj = st.Blockers[0];
        if (cj == ci || model.HardSyncGroup[cj] >= 0 || model.HardSameRoomGroup[cj] >= 0)
            return BurstNoMove;
        int kj = shadow.GetChosenTime(cj);
        if (kj < 0)
            return BurstNoMove;

        st.Ignored.Clear();
        st.Ignored.Add(ci);
        st.Ignored.Add(cj);
        int rB = FindBurstFreeRoom(shadow, model, cj, kj, st.Ignored, forbidden: rA);
        if (rB < 0)
            return BurstNoMove;

        st.MoveOld[0] = (ci, curK, curR);
        st.MoveOld[1] = (cj, kj, shadow.GetChosenRoom(cj));
        st.MoveNew[0] = (ci, kA, rA);
        st.MoveNew[1] = (cj, kj, rB);
        st.LastMoveCount = 2;
        shadow.ApplyClassStatesExact(st.MoveNew.AsSpan(0, 2));
        return shadow.CurrentScalarScore();
    }

    // ── Move D: 3–5 class mini-ruin inside the detached state (~10 %) ─────────

    private static int TryBurstMiniRuin(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow, ItcProblemModel model, Random rng)
    {
        int anchor = PickBurstClass(st, model, rng);
        if (anchor < 0 || model.HardSyncGroup[anchor] >= 0 || model.HardSameRoomGroup[anchor] >= 0)
            return BurstNoMove;

        var ruin = st.RuinList;
        ruin.Clear();
        st.Ignored.Clear();
        st.Ignored.Add(anchor);
        ruin.Add(anchor);

        int anchorRoom = shadow.GetChosenRoom(anchor);
        if (anchorRoom >= 0)
        {
            shadow.CollectClassesInRoom(anchorRoom, ruin, st.Ignored, Math.Max(1, 5 - ruin.Count));
        }
        else
        {
            var partners = model.HardNonRoomPairsOfClass[anchor];
            for (int i = 0; i < partners.Length && ruin.Count < 5; i++)
            {
                int pIdx = partners[i];
                int a = model.PairA[pIdx];
                int b = model.PairB[pIdx];
                int other = a == anchor ? b : a;
                if (other != anchor && st.Ignored.Add(other) &&
                    model.HardSyncGroup[other] < 0 && model.HardSameRoomGroup[other] < 0)
                    ruin.Add(other);
            }
        }
        if (ruin.Count < 2)
            return BurstNoMove;

        var pending = st.PendingTimes;
        pending.Clear();
        for (int i = 0; i < ruin.Count; i++)
        {
            int ci = ruin[i];
            int oldK = shadow.GetChosenTime(ci);
            if (oldK < 0)
                return BurstNoMove;
            int lo = model.CandOff[ci];
            int hi = model.CandOff[ci + 1];
            int k = oldK;
            if (hi - lo > 1 && rng.Next(100) < 45)
            {
                int pick = lo + rng.Next(hi - lo);
                if (!model.HasRoom[ci] || !model.CandAllRoomsBlocked[pick])
                    k = pick;
            }
            pending[ci] = k;
        }

        int count = 0;
        for (int i = 0; i < ruin.Count; i++)
        {
            int ci = ruin[i];
            int oldK = shadow.GetChosenTime(ci);
            int oldR = shadow.GetChosenRoom(ci);
            int k = pending[ci];
            st.RuinSnap[i] = (ci, oldK, oldR);
            st.MoveOld[i] = (ci, oldK, oldR);

            int r = -1;
            if (model.HasRoom[ci])
            {
                r = FindBurstFreeRoom(shadow, model, ci, k, st.Ignored, forbidden: -1);
                if (r < 0)
                {
                    // Keep the pre-ruin placement of this member rather than failing the
                    // whole cluster; the room it came from is being vacated in this pass.
                    k = oldK;
                    r = oldR;
                    pending[ci] = k;
                }
            }
            if (!shadow.AreHardTimePairsSatisfied(ci, k, st.Ignored, pending))
                return BurstNoMove;
            st.MoveNew[i] = (ci, k, r);
            count++;
        }

        st.LastMoveCount = count;
        shadow.ApplyClassStatesExact(st.MoveNew.AsSpan(0, count));
        return shadow.CurrentScalarScore();
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    private static int PickBurstClass(ItcJointBurstState st, ItcProblemModel model, Random rng)
    {
        if (st.HotCount > 0 && rng.Next(100) < 68)
            return st.HotClasses[rng.Next(st.HotCount)];
        return rng.Next(model.ClassCount);
    }

    private static int PickBurstRoomClass(ItcJointBurstState st, ItcProblemModel model, Random rng)
    {
        for (int attempt = 0; attempt < 8; attempt++)
        {
            int ci = PickBurstClass(st, model, rng);
            if (ci >= 0 && model.HasRoom[ci])
                return ci;
        }
        return -1;
    }

    /// <summary>
    /// Candidate of <paramref name="ci"/> with the same time grid as <paramref name="sourceK"/>
    /// (candidate indices are class-specific; a two-class time swap must map, not reuse).
    /// </summary>
    private static int FindEquivalentCandidate(ItcProblemModel model, int ci, int sourceK)
    {
        if (sourceK < 0 || sourceK >= model.CandCount)
            return -1;
        int lo = model.CandOff[ci];
        int hi = model.CandOff[ci + 1];
        for (int k = lo; k < hi; k++)
        {
            if (model.CandDays[k] == model.CandDays[sourceK] &&
                model.CandWeeks[k] == model.CandWeeks[sourceK] &&
                model.CandStart[k] == model.CandStart[sourceK] &&
                model.CandLength[k] == model.CandLength[sourceK])
                return k;
        }
        return -1;
    }

    /// <summary>
    /// First allowed room for <paramref name="ci"/> at <paramref name="k"/> that is free
    /// outside <paramref name="ignored"/> and is not <paramref name="forbidden"/>.
    /// O(#allowed rooms × room chain), no allocation.
    /// </summary>
    private static int FindBurstFreeRoom(
        ItcIncrementalEvaluator shadow, ItcProblemModel model, int ci, int k,
        HashSet<int> ignored, int forbidden)
    {
        if (!model.HasRoom[ci] || k < 0 || model.CandAllRoomsBlocked[k])
            return -1;
        var rooms = model.CandAllowedRooms[k];
        for (int i = 0; i < rooms.Length; i++)
        {
            int r = rooms[i];
            if (r == forbidden)
                continue;
            if (shadow.IsRoomFreeIgnoring(ci, k, r, ignored))
                return r;
        }
        return -1;
    }
}
