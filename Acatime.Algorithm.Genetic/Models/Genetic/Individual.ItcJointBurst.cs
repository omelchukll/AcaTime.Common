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
/// Climbing over a 10,000-move history (≈25–30 ms of search at 350k evals/s). The
/// trajectory persists between Arm 5 blocks, so a run keeps crossing barriers instead of
/// restarting from the live schedule every 20 ms.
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
        bool infeasible = eval.CurrentHardViolations != 0 || eval.CurrentRoomConflicts != 0;
        if (infeasible)
        {
            RunPhase1(st, eval, model, rng, budgetMs, stepCap);
            return;
        }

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
            // Another arm (OP:14/OP:15/OP:17, or a tiny +2 from OP:18) found a better
            // solution: restart the trajectory from it instead of optimising a stale
            // landscape. A small external win must not flatten the whole LAHC history into
            // a hard wall (that lost the burst's momentum on iku); only a large jump does.
            int oldBest = st.BestEst;
            st.Shadow.CopyStateFrom(eval);
            st.BestEst = entryEst;
            st.Shadow.CopyChosenState(st.BestTime, st.BestRoom);
            if (entryEst - oldBest >= 50)
            {
                Array.Fill(st.LahcHist, entryEst);
            }
            else
            {
                for (int j = 0; j < st.LahcHist.Length; j++)
                    if (entryEst > st.LahcHist[j])
                        st.LahcHist[j] = entryEst;
            }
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
            bool hasGroups = model.HardSameRoomMembers.Length > 0;
            bool hasSync = model.HardSyncMembers.Length > 0;
            if (hasSync)
            {
                // Move F (hard sync time) and Move E (hard SameRoom room) split the
                // group-aware part of the portfolio; the rest stays the single-class set.
                if (hasGroups)
                {
                    if (roll < 10)
                        after = TryBurstHardSyncMove(st, shadow, model, rng, phase1: false);
                    else if (roll < 20)
                        after = TryBurstHardSameRoomMove(st, shadow, model, rng, phase1: false);
                    else if (roll < 58)
                        after = TryBurstRelocate(st, shadow, model, rng);
                    else if (roll < 75)
                        after = TryBurstRoomMove(st, shadow, model, rng);
                    else if (roll < 92)
                        after = TryBurstTwoClass(st, shadow, model, rng);
                    else
                        after = TryBurstMiniRuin(st, shadow, model, rng);
                }
                else
                {
                    if (roll < 10)
                        after = TryBurstHardSyncMove(st, shadow, model, rng, phase1: false);
                    else if (roll < 55)
                        after = TryBurstRelocate(st, shadow, model, rng);
                    else if (roll < 73)
                        after = TryBurstRoomMove(st, shadow, model, rng);
                    else if (roll < 92)
                        after = TryBurstTwoClass(st, shadow, model, rng);
                    else
                        after = TryBurstMiniRuin(st, shadow, model, rng);
                }
            }
            else if (hasGroups)
            {
                // 12 % group-aware move, the rest of the portfolio is the single-class set.
                if (roll < 12)
                    after = TryBurstHardSameRoomMove(st, shadow, model, rng, phase1: false);
                else if (roll < 52)
                    after = TryBurstRelocate(st, shadow, model, rng);
                else if (roll < 70)
                    after = TryBurstRoomMove(st, shadow, model, rng);
                else if (roll < 92)
                    after = TryBurstTwoClass(st, shadow, model, rng);
                else
                    after = TryBurstMiniRuin(st, shadow, model, rng);
            }
            else if (roll < 45)
                after = TryBurstRelocate(st, shadow, model, rng);
            else if (roll < 65)
                after = TryBurstRoomMove(st, shadow, model, rng);
            else if (roll < 90)
                after = TryBurstTwoClass(st, shadow, model, rng);
            else
                after = TryBurstMiniRuin(st, shadow, model, rng);

            int v = (int)(st.ValidSteps % ItcJointBurstState.LahcLength);
            if (after != BurstNoMove)
            {
                st.ValidSteps++;
                bool feasible = shadow.CurrentHardViolations == 0 &&
                                shadow.CurrentRoomConflicts == 0;
                if (feasible && (after >= cur || after >= hist[v]))
                {
                    cur = after;
                    st.Accepted++;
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

            st.Steps++;
            local++;
            sinceHot++;

            if (st.StepsSinceBest >= ItcJointBurstState.ReheatAfterSteps)
                cur = ReheatBurst(st, shadow, model, rng);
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
    /// moves again. Even reheats are moderate; odd ones are deeper and add 6–10 random
    /// feasible single-class kicks, so the search does not immediately climb back into the
    /// same basin. Returns the restored (possibly kicked) score.
    /// </summary>
    private static int ReheatBurst(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow, ItcProblemModel model, Random rng)
    {
        int n = model.ClassCount;
        var all = st.AllStates;
        for (int ci = 0; ci < n; ci++)
            all[ci] = (ci, st.BestTime[ci], st.BestRoom[ci]);
        shadow.RestoreClassStatesExact(all.AsSpan(0, n));
        int cur = st.BestEst;

        bool deep = (st.Reheats & 1) == 1;
        int margin = deep
            ? Math.Clamp((1_000_000 - st.BestEst) / 6, 30, 250)
            : Math.Clamp((1_000_000 - st.BestEst) / 15, 15, 120);

        if (deep)
        {
            int perturbations = 6 + rng.Next(5);
            for (int i = 0; i < perturbations; i++)
                ApplyReheatPerturbation(st, shadow, model, rng);
            cur = shadow.CurrentScalarScore();
        }

        Array.Fill(st.LahcHist, Math.Min(cur, st.BestEst - margin));
        st.StepsSinceBest = 0;
        st.Reheats++;
        return cur;
    }

    /// <summary>Random feasible single-class kick from the restored best (deep reheat only).</summary>
    private static void ApplyReheatPerturbation(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow, ItcProblemModel model, Random rng)
    {
        int ci = rng.Next(model.ClassCount);
        if (model.HardSyncGroup[ci] >= 0 || model.HardSameRoomGroup[ci] >= 0)
            return;
        int oldK = shadow.GetChosenTime(ci);
        int oldR = shadow.GetChosenRoom(ci);
        int lo = model.CandOff[ci];
        int hi = model.CandOff[ci + 1];
        if (oldK < 0 || hi - lo <= 1)
            return;
        for (int t = 0; t < 4; t++)
        {
            int k = lo + rng.Next(hi - lo);
            if (k == oldK)
                continue;
            if (model.HasRoom[ci] && model.CandAllRoomsBlocked[k])
                continue;
            if (!shadow.AreHardTimePairsSatisfied(ci, k))
                continue;
            int r = -1;
            if (model.HasRoom[ci])
            {
                r = FindBurstFreeRoom(shadow, model, ci, k, null, forbidden: -1);
                if (r < 0)
                    continue;
            }
            st.MoveOld[0] = (ci, oldK, oldR);
            st.MoveNew[0] = (ci, k, r);
            st.LastMoveCount = 1;
            shadow.ApplyClassStatesExact(st.MoveNew.AsSpan(0, 1));
            if (shadow.CurrentHardViolations != 0 || shadow.CurrentRoomConflicts != 0)
            {
                shadow.RestoreClassStatesExact(st.MoveOld.AsSpan(0, 1));
                continue;
            }
            int after = shadow.CurrentScalarScore();
            if (after > st.BestEst)
            {
                st.BestEst = after;
                shadow.CopyChosenState(st.BestTime, st.BestRoom);
            }
            return;
        }
    }

    /// <summary>
    /// Two-phase commit of the winning detached state: unassign every tracker of every
    /// changed class first, then write the candidate domains and rooms, then apply the same
    /// states to the live evaluator exactly once. This is the pattern that avoids the
    /// intermediate room collision in <c>assignedClassrooms</c> (see TryItcTimeSwapApply).
    /// </summary>
    private void CommitBurst(
        ItcJointBurstState st, ItcIncrementalEvaluator eval, ItcProblemModel model,
        bool rebuildFullRoomIndex = false)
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

        // An infeasible seed may carry duplicate (date, pair, room) claims, so the
        // single-winner assignedClassrooms map can throw while an exact room is written.
        // Suppress the collision here and rebuild the whole index once after the writes
        // (Phase-1 repairs always take this path; Phase 2 keeps the O(#changed) repair).
        _roomIndexThrowSuppressed++;
        int stateCount = 0;
        try
        {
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
        }
        finally
        {
            _roomIndexThrowSuppressed--;
        }

        eval.ApplyClassStatesExact(st.AllStates.AsSpan(0, stateCount));
        if (rebuildFullRoomIndex)
        {
            // iku's seed carries 0 classrooms: not only the repaired classes but every
            // assigned slot needs its evaluator room in the DTO, or the owner index/consistency
            // probe stays split forever. This is the same export the run does at FINISH.
            eval.ApplyRoomsToOwnerAndRebuildIndex();
        }
        else
        {
            RepairRoomIndexEntries(trackers);
        }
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

    /// <summary>
    /// Restores a full chosen (time, room) snapshot into this individual: two-phase
    /// unassign/write (collisions suppressed), exact evaluator apply, then one full room
    /// export + classroom-index rebuild. Used by the lazy ITC best materialisation and by
    /// tests; it is the same safe path as CommitBurst(... rebuildFullRoomIndex: true).
    /// </summary>
    internal void ApplyItcChosenState(int[] time, int[] room)
    {
        var eval = _itcEvaluator;
        if (eval == null)
            return;
        var model = eval.Model;
        int n = model.ClassCount;
        if (time.Length < n || room.Length < n)
            return;

        var changed = new List<int>();
        for (int ci = 0; ci < n; ci++)
            if (eval.GetChosenTime(ci) != time[ci] || eval.GetChosenRoom(ci) != room[ci])
                changed.Add(ci);
        if (changed.Count == 0)
        {
            currentEstimation = eval.Estimate();
            return;
        }

        for (int i = 0; i < changed.Count; i++)
        {
            int ci = changed[i];
            int k = time[ci];
            if (k < 0 || k >= model.CandPair.Length)
                return;
            int meetings = eval.GetClassTrackers(ci).Length;
            if (model.CandMeetingDays[k].Length != meetings)
                return;
        }

        var trackers = new List<SlotTracker>(changed.Count * 2);
        for (int i = 0; i < changed.Count; i++)
        {
            var arr = eval.GetClassTrackers(changed[i]);
            for (int j = 0; j < arr.Length; j++)
                if (arr[j].IsAssigned)
                    trackers.Add(arr[j]);
        }
        // A partial incumbent can have no assigned trackers at all while the saved snapshot
        // does assign some classes; unassigning is then a no-op, not a reason to skip the
        // restore.
        foreach (var t in trackers)
            SetSlotUnAssigned(t);

        var states = new (int ClassIdx, int TimeK, int RoomR)[changed.Count];
        int count = 0;
        _roomIndexThrowSuppressed++;
        try
        {
            for (int i = 0; i < changed.Count; i++)
            {
                int ci = changed[i];
                int k = time[ci];
                int r = room[ci];
                var arr = eval.GetClassTrackers(ci);
                var domains = new DomainValue[arr.Length];
                if (!model.TryGetCandidateDomains(k, domains))
                    return;
                var dto = r >= 0 ? eval.GetRoomDto(r) : null;
                for (int j = 0; j < arr.Length; j++)
                {
                    arr[j].ScheduleSlot.Classroom = dto;
                    SetSlotAssignedGenetic(arr[j], domains[j]);
                }
                states[count++] = (ci, k, r);
            }
        }
        finally
        {
            _roomIndexThrowSuppressed--;
        }

        eval.ApplyClassStatesExact(states.AsSpan(0, count));
        eval.ApplyRoomsToOwnerAndRebuildIndex();
        currentEstimation = eval.Estimate();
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
        // HardSyncGroup is a *time* relation (SameDays/SameTime/SameStart/SameWeeks); a
        // room-only move cannot violate it. Only HardSameRoom needs the group-aware Move E.
        if (ci < 0 || model.HardSameRoomGroup[ci] >= 0)
            return BurstNoMove;

        int curK = shadow.GetChosenTime(ci);
        int oldR = shadow.GetChosenRoom(ci);
        if (curK < 0 || model.CandAllRoomsBlocked[curK])
            return BurstNoMove;
        var rooms = model.CandAllowedRooms[curK];
        if (rooms.Length == 0)
            return BurstNoMove;

        // 75 %: a strictly cheaper allowed room (real improvement pressure); 25 %: uniform,
        // which keeps the LAHC free to drift into a different room neighbourhood.
        int r2 = PickBurstRoomTarget(model, ci, rooms, oldR, rng);
        if (r2 < 0 || r2 == oldR)
            return BurstNoMove;

        if (shadow.IsRoomFreeIgnoring(ci, curK, r2, null))
            return ApplyBurstSingleRoomMove(st, shadow, ci, curK, oldR, r2);

        shadow.GetRoomOverlappingClasses(ci, curK, r2, st.Blockers);
        if (st.Blockers.Count == 2 && model.ClassCount >= 1500)
            return TryBurstTwoRoomBlockerFixedTimeRoomMove(
                st, shadow, model, ci, curK, oldR, r2);
        if (st.Blockers.Count != 1)
            return BurstNoMove;
        int cj = st.Blockers[0];
        if (cj == ci || model.HardSameRoomGroup[cj] >= 0)
            return BurstNoMove;
        int kj = shadow.GetChosenTime(cj);
        if (kj < 0)
            return BurstNoMove;

        st.Ignored.Clear();
        st.Ignored.Add(ci);
        st.Ignored.Add(cj);

        // Prefer the room ci vacates, but only when it is actually cheaper for cj than the
        // best free room; the old code always took oldR even if it was a penalty room.
        int oldCjR = shadow.GetChosenRoom(cj);
        int candOld = oldCjR >= 0 && shadow.IsRoomFreeIgnoring(cj, kj, oldCjR, st.Ignored)
            ? oldCjR
            : -1;
        int candFree = FindBurstFreeRoom(shadow, model, cj, kj, st.Ignored, r2);
        int rB = ChooseCheaperRoom(model, cj, candOld, candFree);
        if (rB >= 0)
            return ApplyBurstTwoClassRoomMove(
                st, shadow, ci, curK, oldR, r2, cj, kj, oldCjR, rB);

        // cj has no free room at its current time: three-class chain ci -> r2, cj -> r3,
        // ck (the single blocker of r3) -> rC. All times stay fixed; only rooms move.
        var roomsCj = model.CandAllowedRooms[kj];
        int bestR3 = -1, bestRC = -1, bestCk = -1, bestKk = -1, bestCkR = -1;
        int bestCost = int.MaxValue;
        for (int i = 0; i < roomsCj.Length; i++)
        {
            int r3 = roomsCj[i];
            if (r3 == r2 || r3 == oldCjR)
                continue;
            shadow.GetRoomOverlappingClasses(cj, kj, r3, st.Blockers2);
            if (st.Blockers2.Count != 1)
                continue;
            int ck = st.Blockers2[0];
            if (ck == ci || ck == cj ||
                model.HardSyncGroup[ck] >= 0 || model.HardSameRoomGroup[ck] >= 0)
                continue;
            int kk = shadow.GetChosenTime(ck);
            if (kk < 0)
                continue;
            st.Ignored.Clear();
            st.Ignored.Add(ci);
            st.Ignored.Add(cj);
            st.Ignored.Add(ck);
            int rC = FindBurstFreeRoomAvoiding(
                shadow, model, ck, kk, st.Ignored,
                forbiddenA: r2, kA: curK, forbiddenB: r3, kB: kj);
            if (rC < 0)
                continue;
            int cost = model.GetClassRoomPen(cj, r3) + model.GetClassRoomPen(ck, rC);
            if (cost < bestCost)
            {
                bestCost = cost;
                bestR3 = r3;
                bestRC = rC;
                bestCk = ck;
                bestKk = kk;
                bestCkR = shadow.GetChosenRoom(ck);
            }
        }
        if (bestR3 < 0)
            return BurstNoMove;

        st.MoveOld[0] = (ci, curK, oldR);
        st.MoveOld[1] = (cj, kj, oldCjR);
        st.MoveOld[2] = (bestCk, bestKk, bestCkR);
        st.MoveNew[0] = (ci, curK, r2);
        st.MoveNew[1] = (cj, kj, bestR3);
        st.MoveNew[2] = (bestCk, bestKk, bestRC);
        st.LastMoveCount = 3;
        shadow.ApplyClassStatesExact(st.MoveNew.AsSpan(0, 3));
        return shadow.CurrentScalarScore();
    }

    /// <summary>
    /// Fixed-time room eviction when the target room has two blockers. Both blockers move
    /// to the cheapest free rooms that do not overlap the target or each other; times do
    /// not change, so the time structure (and time cost) stays intact.
    /// </summary>
    internal static int TryBurstTwoRoomBlockerFixedTimeRoomMove(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow, ItcProblemModel model,
        int ci, int curK, int oldR, int r2)
    {
        if (st.Blockers.Count != 2)
            return BurstNoMove;
        int cj = st.Blockers[0];
        int ck = st.Blockers[1];
        if (cj == ck || cj == ci || ck == ci ||
            model.HardSameRoomGroup[cj] >= 0 || model.HardSameRoomGroup[ck] >= 0)
            return BurstNoMove;

        int kj = shadow.GetChosenTime(cj);
        int kk = shadow.GetChosenTime(ck);
        if (kj < 0 || kk < 0)
            return BurstNoMove;

        st.Ignored.Clear();
        st.Ignored.Add(ci);
        st.Ignored.Add(cj);
        st.Ignored.Add(ck);

        int oldCjR = shadow.GetChosenRoom(cj);
        int oldCkR = shadow.GetChosenRoom(ck);

        int candCjOld = oldCjR >= 0 && RoomAllowed(model, cj, kj, oldCjR) &&
                        shadow.IsRoomFreeIgnoring(cj, kj, oldCjR, st.Ignored) &&
                        !RoomMoveConflict(model, curK, r2, kj, oldCjR)
            ? oldCjR
            : -1;
        int candCjFree = FindBurstFreeRoomAvoiding(
            shadow, model, cj, kj, st.Ignored,
            forbiddenA: r2, kA: curK, forbiddenB: -1, kB: -1);
        int rB = ChooseCheaperRoom(model, cj, candCjOld, candCjFree);
        if (rB < 0 && model.HasRoom[cj])
            return BurstNoMove;
        if (RoomMoveConflict(model, curK, r2, kj, rB))
            return BurstNoMove;

        int candCkOld = oldCkR >= 0 && RoomAllowed(model, ck, kk, oldCkR) &&
                        shadow.IsRoomFreeIgnoring(ck, kk, oldCkR, st.Ignored) &&
                        !RoomMoveConflict(model, curK, r2, kk, oldCkR) &&
                        !RoomMoveConflict(model, kj, rB, kk, oldCkR)
            ? oldCkR
            : -1;
        int candCkFree = FindBurstFreeRoomAvoiding(
            shadow, model, ck, kk, st.Ignored,
            forbiddenA: r2, kA: curK, forbiddenB: rB, kB: kj);
        int rC = ChooseCheaperRoom(model, ck, candCkOld, candCkFree);
        if (rC < 0 && model.HasRoom[ck])
            return BurstNoMove;
        if (RoomMoveConflict(model, curK, r2, kk, rC) ||
            RoomMoveConflict(model, kj, rB, kk, rC))
            return BurstNoMove;

        st.MoveOld[0] = (ci, curK, oldR);
        st.MoveOld[1] = (cj, kj, oldCjR);
        st.MoveOld[2] = (ck, kk, oldCkR);
        st.MoveNew[0] = (ci, curK, r2);
        st.MoveNew[1] = (cj, kj, rB);
        st.MoveNew[2] = (ck, kk, rC);
        st.LastMoveCount = 3;
        shadow.ApplyClassStatesExact(st.MoveNew.AsSpan(0, 3));
        st.FixedTimeRoomEvictions++;
        return shadow.CurrentScalarScore();
    }

    private static int PickBurstRoomTarget(
        ItcProblemModel model, int ci, int[] rooms, int oldR, Random rng)
    {
        int oldPen = oldR >= 0 ? model.GetClassRoomPen(ci, oldR) : int.MaxValue;
        int pick = -1;
        if (rng.Next(100) < 75)
        {
            int count = 0;
            for (int i = 0; i < rooms.Length; i++)
            {
                int r = rooms[i];
                if (r == oldR || model.GetClassRoomPen(ci, r) >= oldPen)
                    continue;
                count++;
                if (rng.Next(count) == 0)
                    pick = r;
            }
        }
        if (pick < 0)
        {
            int count = 0;
            for (int i = 0; i < rooms.Length; i++)
            {
                int r = rooms[i];
                if (r == oldR)
                    continue;
                count++;
                if (rng.Next(count) == 0)
                    pick = r;
            }
        }
        return pick;
    }

    private static int ChooseCheaperRoom(ItcProblemModel model, int ci, int r1, int r2)
    {
        if (r1 < 0)
            return r2;
        if (r2 < 0)
            return r1;
        return model.GetClassRoomPen(ci, r1) <= model.GetClassRoomPen(ci, r2) ? r1 : r2;
    }

    private static int ApplyBurstSingleRoomMove(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow,
        int ci, int k, int oldR, int newR)
    {
        st.MoveOld[0] = (ci, k, oldR);
        st.MoveNew[0] = (ci, k, newR);
        st.LastMoveCount = 1;
        shadow.ApplyClassStatesExact(st.MoveNew.AsSpan(0, 1));
        return shadow.CurrentScalarScore();
    }

    private static int ApplyBurstTwoClassRoomMove(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow,
        int ci, int k, int oldR, int newR,
        int cj, int kj, int oldCjR, int newCjR)
    {
        st.MoveOld[0] = (ci, k, oldR);
        st.MoveOld[1] = (cj, kj, oldCjR);
        st.MoveNew[0] = (ci, k, newR);
        st.MoveNew[1] = (cj, kj, newCjR);
        st.LastMoveCount = 2;
        shadow.ApplyClassStatesExact(st.MoveNew.AsSpan(0, 2));
        return shadow.CurrentScalarScore();
    }

    /// <summary>True when two candidates share at least one (day, week, slot) cell.</summary>
    private static bool BurstTimesOverlap(ItcProblemModel model, int ka, int kb)
    {
        if (ka < 0 || kb < 0)
            return false;
        return model.CandStart[ka] < model.CandEnd[kb] &&
               model.CandStart[kb] < model.CandEnd[ka] &&
               (model.CandDays[ka] & model.CandDays[kb]) != 0 &&
               (model.CandWeeks[ka] & model.CandWeeks[kb]) != 0;
    }

    /// <summary>
    /// Cheapest free room while avoiding a forbidden room only when its time actually
    /// overlaps the target candidate (used by the three-class room chain; forbidding both
    /// rooms unconditionally would discard valid time-disjoint sharing).
    /// </summary>
    private static int FindBurstFreeRoomAvoiding(
        ItcIncrementalEvaluator shadow, ItcProblemModel model, int ci, int k,
        HashSet<int> ignored, int forbiddenA, int kA, int forbiddenB, int kB)
    {
        if (!model.HasRoom[ci] || k < 0 || model.CandAllRoomsBlocked[k])
            return -1;
        var rooms = model.CandAllowedRooms[k];
        int best = -1;
        int bestPen = int.MaxValue;
        int minPen = model.MinRoomPen[ci];
        bool avoidA = BurstTimesOverlap(model, k, kA);
        bool avoidB = BurstTimesOverlap(model, k, kB);
        for (int i = 0; i < rooms.Length; i++)
        {
            int r = rooms[i];
            if (avoidA && r == forbiddenA)
                continue;
            if (avoidB && r == forbiddenB)
                continue;
            if (!shadow.IsRoomFreeIgnoring(ci, k, r, ignored))
                continue;
            int pen = model.GetClassRoomPen(ci, r);
            if (pen < bestPen)
            {
                bestPen = pen;
                best = r;
                if (pen <= minPen)
                    return r;
            }
        }
        return best;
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
        if (curPen > model.MinTimePen[ci])
        {
            int span = hi - lo;
            int picked = -1;
            bool diversify = rng.Next(100) < 15;
            if (span <= 80)
            {
                int start = rng.Next(span);
                int scan = Math.Min(span, 24);
                for (int t = 0; t < scan; t++)
                {
                    int k = lo + (start + t) % span;
                    if (k == curK)
                        continue;
                    if (model.HasRoom[ci] && model.CandAllRoomsBlocked[k])
                        continue;
                    if (diversify || model.CandPenalty[k] < curPen)
                    {
                        picked = k;
                        break;
                    }
                }
            }
            else
            {
                for (int tries = 0; tries < 16; tries++)
                {
                    int k = lo + rng.Next(span);
                    if (k == curK)
                        continue;
                    if (model.HasRoom[ci] && model.CandAllRoomsBlocked[k])
                        continue;
                    if (model.CandPenalty[k] < curPen)
                    {
                        picked = k;
                        break;
                    }
                }
            }
            if (picked >= 0)
                kA = picked;
        }
        if (kA == curK)
        {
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
    /// Time move with zero hard blockers. First takes the cheapest free room; if that room
    /// is not at the class penalty floor (or none is free), it tries to evict the single
    /// blocker of a strictly cheaper room — first at the blocker's current time, then with
    /// up to four time candidates. This is what lets the burst trade a cheap-but-occupied
    /// room for a penalty room instead of settling for the first free index.
    /// </summary>
    private static int TryBurstRelocateWithRoomBlocker(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow, ItcProblemModel model,
        int ci, int curK, int kA, int curR, Random rng)
    {
        if (!model.HasRoom[ci])
            return ApplyBurstSingleJointMove(st, shadow, ci, curK, curR, kA, -1);

        int minPen = model.MinRoomPen[ci];
        int freeR = FindBurstFreeRoom(shadow, model, ci, kA, null, -1);
        int freePen = freeR >= 0 ? model.GetClassRoomPen(ci, freeR) : int.MaxValue;

        bool wantEvict = freeR < 0 || (freePen > minPen && rng.Next(100) < 75);
        if (!wantEvict)
            return ApplyBurstSingleJointMove(st, shadow, ci, curK, curR, kA, freeR);

        var rooms = model.CandAllowedRooms[kA];
        int rA = -1;
        if (freeR >= 0)
        {
            // Reservoir-sample among strictly cheaper occupied rooms.
            int count = 0;
            for (int i = 0; i < rooms.Length; i++)
            {
                int r = rooms[i];
                if (r == freeR || model.GetClassRoomPen(ci, r) >= freePen)
                    continue;
                count++;
                if (rng.Next(count) == 0)
                    rA = r;
            }
        }
        else if (rooms.Length > 0)
        {
            rA = rooms[rng.Next(rooms.Length)];
        }
        if (rA < 0)
            return freeR >= 0
                ? ApplyBurstSingleJointMove(st, shadow, ci, curK, curR, kA, freeR)
                : BurstNoMove;

        shadow.GetRoomOverlappingClasses(ci, kA, rA, st.Blockers);
        if (st.Blockers.Count == 0)
            return ApplyBurstSingleJointMove(st, shadow, ci, curK, curR, kA, rA);
        if (st.Blockers.Count == 2)
        {
            int moved = TryBurstTwoRoomBlockerMove(
                st, shadow, model, ci, curK, kA, curR, rA, rng);
            if (moved != BurstNoMove)
                return moved;
            return freeR >= 0
                ? ApplyBurstSingleJointMove(st, shadow, ci, curK, curR, kA, freeR)
                : BurstNoMove;
        }
        if (st.Blockers.Count != 1)
            return freeR >= 0
                ? ApplyBurstSingleJointMove(st, shadow, ci, curK, curR, kA, freeR)
                : BurstNoMove;

        int cj = st.Blockers[0];
        if (cj == ci || model.HardSyncGroup[cj] >= 0 || model.HardSameRoomGroup[cj] >= 0)
            return freeR >= 0
                ? ApplyBurstSingleJointMove(st, shadow, ci, curK, curR, kA, freeR)
                : BurstNoMove;
        int kj = shadow.GetChosenTime(cj);
        if (kj < 0)
            return freeR >= 0
                ? ApplyBurstSingleJointMove(st, shadow, ci, curK, curR, kA, freeR)
                : BurstNoMove;

        st.Ignored.Clear();
        st.Ignored.Add(ci);
        st.Ignored.Add(cj);
        int kjOld = kj;
        int oldCjR = shadow.GetChosenRoom(cj);
        int rB = FindBurstFreeRoom(shadow, model, cj, kj, st.Ignored, rA);

        bool smallRoomSet = model.ClassAllowedRooms[cj].Length <= 3;
        bool needTime = rB < 0 ||
            (rB >= 0 && oldCjR >= 0 &&
             model.GetClassRoomPen(cj, rB) > model.GetClassRoomPen(cj, oldCjR)) ||
            (smallRoomSet && rng.Next(100) < 40);
        if (needTime)
        {
            // Direct time swap: cj takes ci's vacated time/room, so a one-room lab no
            // longer needs a second free room at cj's current time.
            int direct = TryApplyDirectTimeSwap(
                st, shadow, model, ci, curK, kA, curR, rA, cj, kjOld, oldCjR);
            if (direct != BurstNoMove)
                return direct;

            int cjLo = model.CandOff[cj];
            int cjHi = model.CandOff[cj + 1];
            for (int t = 0; t < 8 && cjHi > cjLo; t++)
            {
                int kB = cjLo + rng.Next(cjHi - cjLo);
                if (kB == kj)
                    continue;
                if (model.HasRoom[cj] && model.CandAllRoomsBlocked[kB])
                    continue;
                if (!shadow.AreHardPairCompatibleTwo(ci, kA, cj, kB) ||
                    !shadow.AreHardTimePairsSatisfied(cj, kB, st.Ignored, null))
                    continue;
                int rB2 = FindBurstFreeRoom(shadow, model, cj, kB, st.Ignored, rA);
                if (rB2 < 0 && model.HasRoom[cj])
                    continue;
                rB = rB2;
                kj = kB;
                break;
            }
        }

        if (rB < 0 && model.HasRoom[cj])
            return freeR >= 0
                ? ApplyBurstSingleJointMove(st, shadow, ci, curK, curR, kA, freeR)
                : BurstNoMove;

        st.MoveOld[0] = (ci, curK, curR);
        st.MoveOld[1] = (cj, kjOld, oldCjR);
        st.MoveNew[0] = (ci, kA, rA);
        st.MoveNew[1] = (cj, kj, rB);
        st.LastMoveCount = 2;
        shadow.ApplyClassStatesExact(st.MoveNew.AsSpan(0, 2));
        return shadow.CurrentScalarScore();
    }

    private static bool RoomMoveConflict(
        ItcProblemModel model, int ka, int ra, int kb, int rb)
        => ra >= 0 && ra == rb && BurstTimesOverlap(model, ka, kb);

    /// <summary>
    /// Single-blocker time swap: the blocker takes ci's vacated time and, preferentially,
    /// ci's old room. This is the move that makes one-room labs movable when the blocker's
    /// current time has no second free room.
    /// </summary>
    private static int TryApplyDirectTimeSwap(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow, ItcProblemModel model,
        int ci, int curK, int kA, int curR, int rA,
        int cj, int kjOld, int oldCjR)
    {
        int kCjSwap = FindEquivalentCandidate(model, cj, curK);
        if (kCjSwap < 0 ||
            !shadow.AreHardPairCompatibleTwo(ci, kA, cj, kCjSwap) ||
            !shadow.AreHardTimePairsSatisfied(cj, kCjSwap, st.Ignored, null))
            return BurstNoMove;

        int rB = -1;
        if (curR >= 0 && RoomAllowed(model, cj, kCjSwap, curR) &&
            shadow.IsRoomFreeIgnoring(cj, kCjSwap, curR, st.Ignored) &&
            !RoomMoveConflict(model, kA, rA, kCjSwap, curR))
        {
            rB = curR;
        }
        else
        {
            rB = FindBurstFreeRoomAvoiding(
                shadow, model, cj, kCjSwap, st.Ignored,
                forbiddenA: rA, kA: kA, forbiddenB: -1, kB: -1);
        }
        if (rB < 0 && model.HasRoom[cj])
            return BurstNoMove;
        if (RoomMoveConflict(model, kA, rA, kCjSwap, rB))
            return BurstNoMove;

        st.MoveOld[0] = (ci, curK, curR);
        st.MoveOld[1] = (cj, kjOld, oldCjR);
        st.MoveNew[0] = (ci, kA, rA);
        st.MoveNew[1] = (cj, kCjSwap, rB);
        st.LastMoveCount = 2;
        shadow.ApplyClassStatesExact(st.MoveNew.AsSpan(0, 2));
        st.DirectTimeSwaps++;
        return shadow.CurrentScalarScore();
    }

    /// <summary>
    /// Two room blockers on the target room: place both blockers elsewhere in one atomic
    /// three-class move. Each blocker is tried at its current time, at ci's old time
    /// (preferring ci's vacated room), then at up to six random/cheap candidates.
    /// </summary>
    internal static int TryBurstTwoRoomBlockerMove(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow, ItcProblemModel model,
        int ci, int curK, int kA, int curR, int rA, Random rng)
    {
        if (st.Blockers.Count != 2)
            return BurstNoMove;
        int cj = st.Blockers[0];
        int ck = st.Blockers[1];
        if (cj == ck || cj == ci || ck == ci ||
            model.HardSyncGroup[cj] >= 0 || model.HardSameRoomGroup[cj] >= 0 ||
            model.HardSyncGroup[ck] >= 0 || model.HardSameRoomGroup[ck] >= 0)
            return BurstNoMove;

        int kj = shadow.GetChosenTime(cj);
        int kk = shadow.GetChosenTime(ck);
        if (kj < 0 || kk < 0)
            return BurstNoMove;

        st.Ignored.Clear();
        st.Ignored.Add(ci);
        st.Ignored.Add(cj);
        st.Ignored.Add(ck);

        if (!TryPlaceBlocker(
                st, shadow, model, ci, kA, rA, curR, cj, curK,
                other: -1, otherK: -1, otherR: -1, rng,
                out int kB, out int rB))
            return BurstNoMove;
        if (!TryPlaceBlocker(
                st, shadow, model, ci, kA, rA, curR, ck, curK,
                other: cj, otherK: kB, otherR: rB, rng,
                out int kC, out int rC))
            return BurstNoMove;

        int oldCjR = shadow.GetChosenRoom(cj);
        int oldCkR = shadow.GetChosenRoom(ck);
        st.MoveOld[0] = (ci, curK, curR);
        st.MoveOld[1] = (cj, kj, oldCjR);
        st.MoveOld[2] = (ck, kk, oldCkR);
        st.MoveNew[0] = (ci, kA, rA);
        st.MoveNew[1] = (cj, kB, rB);
        st.MoveNew[2] = (ck, kC, rC);
        st.LastMoveCount = 3;
        shadow.ApplyClassStatesExact(st.MoveNew.AsSpan(0, 3));
        st.TwoRoomBlockerMoves++;
        return shadow.CurrentScalarScore();
    }

    private static bool TryPlaceBlocker(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow, ItcProblemModel model,
        int ci, int kA, int rA, int ciOldRoom, int blocker, int curK,
        int other, int otherK, int otherR, Random rng,
        out int kPick, out int rPick)
    {
        kPick = -1;
        rPick = -1;

        bool TryCandidate(int k, int preferredRoom, out int chosenRoom)
        {
            chosenRoom = -1;
            if (k < 0 ||
                !shadow.AreHardPairCompatibleTwo(ci, kA, blocker, k) ||
                (other >= 0 &&
                 !shadow.AreHardPairCompatibleTwo(other, otherK, blocker, k)) ||
                !shadow.AreHardTimePairsSatisfied(blocker, k, st.Ignored, null))
                return false;

            if (preferredRoom >= 0 &&
                RoomAllowed(model, blocker, k, preferredRoom) &&
                shadow.IsRoomFreeIgnoring(blocker, k, preferredRoom, st.Ignored) &&
                !RoomMoveConflict(model, kA, rA, k, preferredRoom) &&
                (other < 0 ||
                 !RoomMoveConflict(model, otherK, otherR, k, preferredRoom)))
            {
                chosenRoom = preferredRoom;
                return true;
            }

            int rr = FindBurstFreeRoomAvoiding(
                shadow, model, blocker, k, st.Ignored,
                forbiddenA: rA, kA: kA,
                forbiddenB: other >= 0 ? otherR : -1,
                kB: other >= 0 ? otherK : -1);
            if (rr < 0 && model.HasRoom[blocker])
                return false;
            if (RoomMoveConflict(model, kA, rA, k, rr) ||
                (other >= 0 && RoomMoveConflict(model, otherK, otherR, k, rr)))
                return false;
            chosenRoom = rr;
            return true;
        }

        int kb = shadow.GetChosenTime(blocker);
        if (kb < 0)
            return false;
        if (TryCandidate(kb, preferredRoom: -1, out rPick))
        {
            kPick = kb;
            return true;
        }

        int kSwap = FindEquivalentCandidate(model, blocker, curK);
        if (kSwap >= 0 &&
            TryCandidate(kSwap, preferredRoom: ciOldRoom, out rPick))
        {
            kPick = kSwap;
            return true;
        }

        int lo = model.CandOff[blocker];
        int hi = model.CandOff[blocker + 1];
        for (int t = 0; t < 6 && hi > lo; t++)
        {
            int k = lo + rng.Next(hi - lo);
            if (k == kb)
                continue;
            if (model.HasRoom[blocker] && model.CandAllRoomsBlocked[k])
                continue;
            if (TryCandidate(k, preferredRoom: -1, out rPick))
            {
                kPick = k;
                return true;
            }
        }
        return false;
    }

    private static int ApplyBurstSingleJointMove(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow,
        int ci, int oldK, int oldR, int newK, int newR)
    {
        st.MoveOld[0] = (ci, oldK, oldR);
        st.MoveNew[0] = (ci, newK, newR);
        st.LastMoveCount = 1;
        shadow.ApplyClassStatesExact(st.MoveNew.AsSpan(0, 1));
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

        // Sequential, loss-free cluster labelling: every member sees the rooms/times already
        // chosen by the earlier members, so two classes of the cluster can never land in the
        // same (room, overlapping time) cell. Times are scored locally
        // (WeightTime*CandPenalty + WeightRoom*roomPen) over oldK plus five random candidates.
        var pending = st.PendingTimes;
        pending.Clear();
        int count = 0;
        for (int i = 0; i < ruin.Count; i++)
        {
            int ci = ruin[i];
            int oldK = shadow.GetChosenTime(ci);
            int oldR = shadow.GetChosenRoom(ci);
            if (oldK < 0)
                return BurstNoMove;
            st.RuinSnap[i] = (ci, oldK, oldR);
            st.MoveOld[i] = (ci, oldK, oldR);

            int lo = model.CandOff[ci];
            int hi = model.CandOff[ci + 1];
            int bestK = -1;
            int bestR = -1;
            long bestLocal = long.MaxValue;
            for (int t = 0; t < 6; t++)
            {
                int k;
                if (t == 0)
                {
                    k = oldK;
                }
                else
                {
                    if (hi - lo <= 1)
                        continue;
                    k = lo + rng.Next(hi - lo);
                    if (k == oldK)
                        continue;
                }
                if (model.HasRoom[ci] && model.CandAllRoomsBlocked[k])
                    continue;
                if (!shadow.AreHardTimePairsSatisfied(ci, k, st.Ignored, pending))
                    continue;
                bool hardOk = true;
                for (int p = 0; p < count; p++)
                {
                    var prev = st.MoveNew[p];
                    if (!shadow.AreHardPairCompatibleTwo(ci, k, prev.ClassIdx, prev.TimeK))
                    {
                        hardOk = false;
                        break;
                    }
                }
                if (!hardOk)
                    continue;

                int r = -1;
                if (model.HasRoom[ci])
                {
                    r = FindBurstFreeRoom(shadow, model, ci, k, st.Ignored, -1);
                    if (r < 0)
                        continue;
                    bool roomOk = true;
                    for (int p = 0; p < count; p++)
                    {
                        var prev = st.MoveNew[p];
                        if (prev.RoomR == r && BurstTimesOverlap(model, k, prev.TimeK))
                        {
                            roomOk = false;
                            break;
                        }
                    }
                    if (!roomOk)
                        continue;
                }

                long local = (long)model.WeightTime * model.CandPenalty[k]
                           + (long)model.WeightRoom *
                             (r >= 0 ? model.GetClassRoomPen(ci, r) : 0);
                if (local < bestLocal)
                {
                    bestLocal = local;
                    bestK = k;
                    bestR = r;
                }
            }
            if (bestK < 0)
                return BurstNoMove;

            st.MoveNew[i] = (ci, bestK, bestR);
            pending[ci] = bestK;
            count++;
        }

        st.LastMoveCount = count;
        shadow.ApplyClassStatesExact(st.MoveNew.AsSpan(0, count));
        return shadow.CurrentScalarScore();
    }

    // ── Move F: atomic HardSyncGroup time move (Move E's time twin) ──────────

    /// <summary>
    /// Moves a whole hard sync component (SameDays/SameTime/SameStart/SameWeeks) to a new
    /// time in one atomic transition. Members inside a HardSameRoom component get one common
    /// room (the current one if it stays legal, else the cheapest common room); the remaining
    /// members get their own cheapest free room, checked against the rooms already chosen in
    /// this same move so two members cannot end up in one room at overlapping times.
    /// </summary>
    internal static int TryBurstHardSyncMove(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow, ItcProblemModel model,
        Random rng, bool phase1)
    {
        if (model.HardSyncMembers.Length == 0)
            return BurstNoMove;
        int g = PickHardSyncGroup(st, shadow, model, rng);
        if (g < 0)
            return BurstNoMove;
        var members = model.HardSyncMembers[g];
        int n = members.Length;
        if (n < 2 || n > 12)
            return BurstNoMove;

        Span<int> newK = n <= 16 ? stackalloc int[n] : new int[n];
        Span<int> newR = n <= 16 ? stackalloc int[n] : new int[n];
        Span<bool> assigned = n <= 16 ? stackalloc bool[n] : new bool[n];

        int curK0 = shadow.GetChosenTime(members[0]);
        if (curK0 < 0)
            return BurstNoMove;
        st.Ignored.Clear();
        for (int i = 0; i < n; i++)
            st.Ignored.Add(members[i]);

        int k0 = PickSyncCandidate(shadow, model, members[0], curK0, st.Ignored, rng);
        if (k0 < 0)
            return BurstNoMove;
        newK[0] = k0;

        for (int i = 1; i < n; i++)
        {
            int m = members[i];
            if (shadow.GetChosenTime(m) < 0)
                return BurstNoMove;
            int lo = model.CandOff[m];
            int hi = model.CandOff[m + 1];
            int bestK = -1;
            int bestPen = int.MaxValue;
            for (int k = lo; k < hi; k++)
            {
                if (model.HasRoom[m] && model.CandAllRoomsBlocked[k])
                    continue;
                bool ok = true;
                for (int p = 0; p < i; p++)
                {
                    if (!shadow.AreHardPairCompatibleTwo(m, k, members[p], newK[p]))
                    {
                        ok = false;
                        break;
                    }
                }
                if (!ok)
                    continue;
                if (!shadow.AreHardTimePairsSatisfied(m, k, st.Ignored, null))
                    continue;
                int pen = model.CandPenalty[k];
                if (pen < bestPen)
                {
                    bestPen = pen;
                    bestK = k;
                }
            }
            if (bestK < 0)
                return BurstNoMove;
            newK[i] = bestK;
        }

        int count = 0;
        // HardSameRoom components touched by this sync group: one common room per component.
        for (int i = 0; i < n; i++)
        {
            int srg = model.HardSameRoomGroup[members[i]];
            if (srg < 0 || assigned[i])
                continue;
            var srMembers = model.HardSameRoomMembers[srg];
            bool allInSync = true;
            for (int si = 0; si < srMembers.Length; si++)
                if (MemberIndex(members, srMembers[si]) < 0)
                {
                    allInSync = false;
                    break;
                }

            int target = -1;
            if (allInSync)
            {
                var common = model.HardSameRoomCommonRooms[srg];
                for (int ci2 = 0; ci2 < common.Length && target < 0; ci2++)
                {
                    int r = common[ci2];
                    bool ok = true;
                    for (int si = 0; si < srMembers.Length; si++)
                    {
                        int idx = MemberIndex(members, srMembers[si]);
                        int k = newK[idx];
                        if (!RoomAllowed(model, srMembers[si], k, r) ||
                            !shadow.IsRoomFreeIgnoring(srMembers[si], k, r, st.Ignored) ||
                            SyncRoomConflicts(st, model, k, r, count))
                        {
                            ok = false;
                            break;
                        }
                    }
                    if (ok)
                        target = r;
                }
            }
            else
            {
                // Some SR members stay put: the moving subset must join their current room.
                int room = -1;
                for (int si = 0; si < srMembers.Length; si++)
                {
                    int r = shadow.GetChosenRoom(srMembers[si]);
                    if (r >= 0)
                    {
                        room = r;
                        break;
                    }
                }
                if (room >= 0)
                {
                    bool ok = true;
                    for (int si = 0; si < srMembers.Length; si++)
                    {
                        int idx = MemberIndex(members, srMembers[si]);
                        if (idx < 0)
                            continue;
                        int k = newK[idx];
                        if (!RoomAllowed(model, srMembers[si], k, room) ||
                            !shadow.IsRoomFreeIgnoring(srMembers[si], k, room, st.Ignored) ||
                            SyncRoomConflicts(st, model, k, room, count))
                        {
                            ok = false;
                            break;
                        }
                    }
                    if (ok)
                        target = room;
                }
            }
            if (target < 0)
                return BurstNoMove;

            for (int si = 0; si < srMembers.Length; si++)
            {
                int idx = MemberIndex(members, srMembers[si]);
                if (idx < 0 || assigned[idx])
                    continue;
                assigned[idx] = true;
                int m = members[idx];
                if (count >= st.MoveNew.Length)
                    return BurstNoMove;
                st.MoveOld[count] = (m, shadow.GetChosenTime(m), shadow.GetChosenRoom(m));
                st.MoveNew[count] = (m, newK[idx], target);
                count++;
            }
        }

        // Remaining members: their own cheapest free room, sequentially checked.
        for (int i = 0; i < n; i++)
        {
            if (assigned[i])
                continue;
            int m = members[i];
            int r = -1;
            if (model.HasRoom[m])
            {
                r = FindBurstFreeRoomSync(st, shadow, model, m, newK[i], st.Ignored, count);
                if (r < 0 && phase1)
                {
                    r = shadow.FindBestRoomIgnoring(m, newK[i], st.Ignored, out _);
                    if (r < 0 || SyncRoomConflicts(st, model, newK[i], r, count))
                        return BurstNoMove;
                }
                if (r < 0)
                    return BurstNoMove;
            }
            assigned[i] = true;
            if (count >= st.MoveNew.Length)
                return BurstNoMove;
            st.MoveOld[count] = (m, shadow.GetChosenTime(m), shadow.GetChosenRoom(m));
            st.MoveNew[count] = (m, newK[i], r);
            count++;
        }

        st.LastMoveCount = count;
        shadow.ApplyClassStatesExact(st.MoveNew.AsSpan(0, count));
        return shadow.CurrentScalarScore();
    }

    private static int PickHardSyncGroup(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow, ItcProblemModel model, Random rng)
    {
        int count = model.HardSyncMembers.Length;
        if (count == 0)
            return -1;
        bool wantPrefer = rng.Next(100) < 70;
        int pick = -1;
        int seen = 0;
        for (int g = 0; g < count; g++)
        {
            var members = model.HardSyncMembers[g];
            if (members.Length < 2 || members.Length > 12)
                continue;
            bool prefer = false;
            if (wantPrefer)
            {
                for (int i = 0; i < members.Length; i++)
                {
                    int k = shadow.GetChosenTime(members[i]);
                    if (k >= 0 &&
                        (model.CandPenalty[k] > model.MinTimePen[members[i]] ||
                         st.IsConflictClass(members[i])))
                    {
                        prefer = true;
                        break;
                    }
                }
            }
            if (wantPrefer && !prefer)
                continue;
            seen++;
            if (rng.Next(seen) == 0)
                pick = g;
        }
        if (pick < 0)
        {
            int valid = 0;
            for (int g = 0; g < count; g++)
            {
                int len = model.HardSyncMembers[g].Length;
                if (len < 2 || len > 12)
                    continue;
                valid++;
                if (rng.Next(valid) == 0)
                    pick = g;
            }
        }
        return pick;
    }

    private static int PickSyncCandidate(
        ItcIncrementalEvaluator shadow, ItcProblemModel model, int ci, int curK,
        HashSet<int> ignored, Random rng)
    {
        int lo = model.CandOff[ci];
        int hi = model.CandOff[ci + 1];
        if (hi - lo <= 1)
            return -1;
        int curPen = model.CandPenalty[curK];
        int best = -1;
        int bestPen = int.MaxValue;
        for (int t = 0; t < 8; t++)
        {
            int k = lo + rng.Next(hi - lo);
            if (k == curK)
                continue;
            if (model.HasRoom[ci] && model.CandAllRoomsBlocked[k])
                continue;
            if (!shadow.AreHardTimePairsSatisfied(ci, k, ignored, null))
                continue;
            int pen = model.CandPenalty[k];
            if (pen <= curPen)
                return k;
            if (pen < bestPen)
            {
                bestPen = pen;
                best = k;
            }
        }
        return best;
    }

    private static bool RoomAllowed(ItcProblemModel model, int ci, int k, int r)
    {
        if (!model.HasRoom[ci])
            return r < 0;
        if (k < 0 || model.CandAllRoomsBlocked[k] || r < 0)
            return false;
        return Array.IndexOf(model.CandAllowedRooms[k], r) >= 0;
    }

    private static bool SyncRoomConflicts(
        ItcJointBurstState st, ItcProblemModel model, int k, int r, int count)
    {
        if (r < 0)
            return false;
        for (int p = 0; p < count; p++)
        {
            var prev = st.MoveNew[p];
            if (prev.RoomR == r && BurstTimesOverlap(model, k, prev.TimeK))
                return true;
        }
        return false;
    }

    private static int FindBurstFreeRoomSync(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow, ItcProblemModel model, int ci, int k,
        HashSet<int>? ignored, int count)
    {
        if (!model.HasRoom[ci] || k < 0 || model.CandAllRoomsBlocked[k])
            return -1;
        var rooms = model.CandAllowedRooms[k];
        int best = -1;
        int bestPen = int.MaxValue;
        int minPen = model.MinRoomPen[ci];
        for (int i = 0; i < rooms.Length; i++)
        {
            int r = rooms[i];
            if (SyncRoomConflicts(st, model, k, r, count))
                continue;
            if (!shadow.IsRoomFreeIgnoring(ci, k, r, ignored))
                continue;
            int pen = model.GetClassRoomPen(ci, r);
            if (pen < bestPen)
            {
                bestPen = pen;
                best = r;
                if (pen <= minPen)
                    return r;
            }
        }
        return best;
    }

    private static int MemberIndex(int[] members, int ci)
    {
        for (int i = 0; i < members.Length; i++)
            if (members[i] == ci)
                return i;
        return -1;
    }

    // ── Phase 1: class-level feasibility-first inside the detached shadow ─────

    /// <summary>
    /// Repairs an infeasible individual entirely inside the detached evaluator. Nothing is
    /// written to the Individual while <c>BestInfeas &gt; 0</c>; the single commit happens when
    /// the shadow reaches zero hard/room violations, with a full classroom-index rebuild.
    /// </summary>
    private void RunPhase1(
        ItcJointBurstState st, ItcIncrementalEvaluator eval, ItcProblemModel model,
        Random rng, int budgetMs, int stepCap)
    {
        if (st.Shadow == null)
        {
            st.Shadow = eval.CloneDetached();
            st.P1InfeasStart = st.Shadow.CurrentInfeasibility(model.NrWeeks);
            st.BestInfeas = st.P1InfeasStart;
            st.P1InfeasBest = st.BestInfeas;
            st.BestSoft = st.Shadow.CurrentSoftCost();
            st.BestEst = st.Shadow.CurrentScalarScore();
            st.Shadow.CopyChosenState(st.BestTime, st.BestRoom);
            Array.Fill(st.P1Hist, st.P1InfeasStart);
            st.P1Steps = 0;
            st.P1SinceBest = 0;
            st.RefreshConflicts(st.Shadow, model);
        }
        else if (st.BestInfeas == 0)
        {
            // A feasible shadow best was found but the commit did not land (e.g. a
            // seed-matching validation failure): retry the commit before repairing again.
            CommitPhase1(st, eval, model);
            if (st.BestInfeas == 0)
                return;
        }

        var shadow = st.Shadow;
        long curInfeas = shadow.CurrentInfeasibility(model.NrWeeks);
        long curSoft = shadow.CurrentSoftCost();
        if (st.BestInfeas == long.MaxValue)
        {
            st.BestInfeas = curInfeas;
            st.BestSoft = curSoft;
            st.BestEst = shadow.CurrentScalarScore();
            shadow.CopyChosenState(st.BestTime, st.BestRoom);
            Array.Fill(st.P1Hist, curInfeas);
        }

        long t0 = Stopwatch.GetTimestamp();
        bool stepBounded = stepCap > 0;
        long deadline = stepBounded || Parameters?.ItcDeterministicEnabled == true
            ? long.MaxValue
            : t0 + budgetMs * Stopwatch.Frequency / 1000;
        int limit = stepBounded ? stepCap : int.MaxValue;
        int local = 0;
        int sinceConflict = 0;
        bool hasGroups = model.HardSameRoomMembers.Length > 0;
        bool hasSync = model.HardSyncMembers.Length > 0;

        while (local < limit)
        {
            if (deadline != long.MaxValue && (local & 15) == 0 &&
                Stopwatch.GetTimestamp() >= deadline)
                break;
            if (sinceConflict >= ItcJointBurstState.P1ConflictRefreshEvery)
            {
                st.RefreshConflicts(shadow, model);
                sinceConflict = 0;
            }

            int roll = rng.Next(100);
            int after;
            if (hasSync && roll < 10)
                after = TryBurstHardSyncMove(st, shadow, model, rng, phase1: true);
            else if (hasGroups && roll < 22)
                after = TryBurstHardSameRoomMove(st, shadow, model, rng, phase1: true);
            else if (roll < 50)
                after = TryP1Relocate(st, shadow, model, rng);
            else if (roll < 65)
                after = TryP1RoomMove(st, shadow, model, rng);
            else if (roll < 78)
                after = TryP1TwoClass(st, shadow, model, rng);
            else
                after = TryP1Ruin(st, shadow, model, rng);

            int v = (int)(st.P1Steps % ItcJointBurstState.P1LahcLength);
            if (after != BurstNoMove)
            {
                long infeas = shadow.CurrentInfeasibility(model.NrWeeks);
                long soft = shadow.CurrentSoftCost();
                bool accept = infeas < curInfeas ||
                              infeas <= st.P1Hist[v] ||
                              (infeas == curInfeas && soft <= curSoft);
                if (accept)
                {
                    curInfeas = infeas;
                    curSoft = soft;
                    st.P1Hist[v] = infeas;
                    if (infeas < st.BestInfeas ||
                        (infeas == st.BestInfeas && soft < st.BestSoft))
                    {
                        st.BestInfeas = infeas;
                        st.BestSoft = soft;
                        st.BestEst = shadow.CurrentScalarScore();
                        shadow.CopyChosenState(st.BestTime, st.BestRoom);
                        st.P1InfeasBest = infeas;
                        st.P1SinceBest = 0;
                        st.RefreshConflicts(shadow, model);
                        sinceConflict = 0;
                        if (infeas == 0)
                        {
                            CommitPhase1(st, eval, model);
                            break;
                        }
                    }
                    else
                    {
                        st.P1SinceBest++;
                    }
                }
                else
                {
                    shadow.RestoreClassStatesExact(st.MoveOld.AsSpan(0, st.LastMoveCount));
                    st.P1SinceBest++;
                }
            }

            st.P1Steps++;
            local++;
            sinceConflict++;

            if (st.P1SinceBest >= ItcJointBurstState.P1ReheatAfterSteps)
            {
                curInfeas = ReheatPhase1(st, shadow, model, rng);
                curSoft = shadow.CurrentSoftCost();
                if (curInfeas == 0)
                {
                    CommitPhase1(st, eval, model);
                    break;
                }
            }
        }

        long ms = (Stopwatch.GetTimestamp() - t0) * 1000 / Stopwatch.Frequency;
        st.Calls++;
        st.P1Calls++;
        st.P1Ms += ms;
        st.TotalSteps += local;
        st.TotalMs += ms;
        st.LastBestEst = st.BestEst;
    }

    private void CommitPhase1(
        ItcJointBurstState st, ItcIncrementalEvaluator eval, ItcProblemModel model)
    {
        var shadow = st.Shadow!;
        int n = model.ClassCount;
        for (int ci = 0; ci < n; ci++)
            st.AllStates[ci] = (ci, st.BestTime[ci], st.BestRoom[ci]);
        shadow.RestoreClassStatesExact(st.AllStates.AsSpan(0, n));

        if (shadow.CurrentInfeasibility(model.NrWeeks) != 0)
            return;

        st.BestEst = shadow.CurrentScalarScore();
        CommitBurst(st, eval, model, rebuildFullRoomIndex: true);
        st.BestInfeas = shadow.CurrentInfeasibility(model.NrWeeks);
        st.P1InfeasBest = st.BestInfeas;
        if (st.BestInfeas == 0)
        {
            Array.Fill(st.LahcHist, st.BestEst);
            st.StepsSinceBest = 0;
            st.P1SinceBest = 0;
            // The seed may have entered with an empty/conflicting classroom index (iku's
            // seed carries no rooms). The commit just exported every evaluator room and
            // rebuilt assignedClassrooms, so restart the probe at the feasible transition:
            // the pre-repair splits belong to the infeasible seed, not to the new schedule.
            ItcConsistency.Reset();
        }
    }

    private static long ReheatPhase1(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow, ItcProblemModel model, Random rng)
    {
        int n = model.ClassCount;
        for (int ci = 0; ci < n; ci++)
            st.AllStates[ci] = (ci, st.BestTime[ci], st.BestRoom[ci]);
        shadow.RestoreClassStatesExact(st.AllStates.AsSpan(0, n));
        st.RefreshConflicts(shadow, model);

        long threshold = st.BestInfeas + 2L * model.NrWeeks;
        Array.Fill(st.P1Hist, threshold);
        int tries = 4 + rng.Next(5);
        for (int i = 0; i < tries; i++)
        {
            int after = TryP1Relocate(st, shadow, model, rng);
            if (after == BurstNoMove)
                continue;
            long infeas = shadow.CurrentInfeasibility(model.NrWeeks);
            if (infeas <= threshold)
            {
                if (infeas < st.BestInfeas)
                {
                    st.BestInfeas = infeas;
                    st.P1InfeasBest = infeas;
                    st.BestSoft = shadow.CurrentSoftCost();
                    st.BestEst = shadow.CurrentScalarScore();
                    shadow.CopyChosenState(st.BestTime, st.BestRoom);
                }
            }
            else
            {
                shadow.RestoreClassStatesExact(st.MoveOld.AsSpan(0, st.LastMoveCount));
            }
        }

        st.P1SinceBest = 0;
        st.P1Reheats++;
        return shadow.CurrentInfeasibility(model.NrWeeks);
    }

    // ── Phase 1 moves (conflicts allowed; the InfeasMetric decides) ──────────

    private static int TryP1Relocate(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow, ItcProblemModel model, Random rng)
    {
        int ci = PickP1Class(st, model, rng);
        if (ci < 0)
            return BurstNoMove;
        int oldK = shadow.GetChosenTime(ci);
        int oldR = shadow.GetChosenRoom(ci);
        if (oldK < 0)
            return BurstNoMove;
        int lo = model.CandOff[ci];
        int hi = model.CandOff[ci + 1];
        if (hi - lo <= 1)
            return BurstNoMove;

        int bestK = -1;
        int bestR = -1;
        long bestKey = long.MaxValue;
        for (int t = 0; t < 6; t++)
        {
            int k = lo + rng.Next(hi - lo);
            if (k == oldK)
                continue;
            if (model.HasRoom[ci] && model.CandAllRoomsBlocked[k])
                continue;
            int r = -1;
            int conf = 0;
            if (model.HasRoom[ci])
            {
                r = shadow.FindBestRoomIgnoring(ci, k, null, out conf);
                if (r < 0)
                    continue;
            }
            long key = (long)conf * 1_000_000L
                     + (r >= 0 ? model.GetClassRoomPen(ci, r) : 0);
            if (key < bestKey)
            {
                bestKey = key;
                bestK = k;
                bestR = r;
            }
        }
        if (bestK < 0)
            return BurstNoMove;
        return ApplyBurstSingleJointMove(st, shadow, ci, oldK, oldR, bestK, bestR);
    }

    private static int TryP1RoomMove(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow, ItcProblemModel model, Random rng)
    {
        int ci = PickP1Class(st, model, rng);
        if (ci < 0 || !model.HasRoom[ci])
            return BurstNoMove;
        int curK = shadow.GetChosenTime(ci);
        int curR = shadow.GetChosenRoom(ci);
        if (curK < 0 || model.CandAllRoomsBlocked[curK])
            return BurstNoMove;

        int r = shadow.FindBestRoomIgnoring(ci, curK, null, out _);
        if (r < 0)
            return BurstNoMove;
        if (r == curR)
        {
            var rooms = model.CandAllowedRooms[curK];
            if (rooms.Length <= 1)
                return BurstNoMove;
            int pick = rng.Next(rooms.Length);
            r = rooms[pick];
            if (r == curR)
                r = rooms[(pick + 1) % rooms.Length];
            if (r == curR)
                return BurstNoMove;
        }
        return ApplyBurstSingleRoomMove(st, shadow, ci, curK, curR, r);
    }

    private static int TryP1TwoClass(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow, ItcProblemModel model, Random rng)
    {
        int ci = PickP1Class(st, model, rng);
        if (ci < 0 || !model.HasRoom[ci])
            return BurstNoMove;
        int curK = shadow.GetChosenTime(ci);
        int curR = shadow.GetChosenRoom(ci);
        if (curK < 0 || model.CandAllRoomsBlocked[curK])
            return BurstNoMove;

        int rA = shadow.FindBestRoomIgnoring(ci, curK, null, out _);
        if (rA < 0)
            return BurstNoMove;
        if (rA == curR)
        {
            var rooms = model.CandAllowedRooms[curK];
            if (rooms.Length <= 1)
                return BurstNoMove;
            int pick = rng.Next(rooms.Length);
            rA = rooms[pick];
            if (rA == curR)
                rA = rooms[(pick + 1) % rooms.Length];
            if (rA == curR)
                return BurstNoMove;
        }

        shadow.GetRoomOverlappingClasses(ci, curK, rA, st.Blockers);
        if (st.Blockers.Count == 0)
            return ApplyBurstSingleRoomMove(st, shadow, ci, curK, curR, rA);

        int cj = st.Blockers[rng.Next(st.Blockers.Count)];
        if (cj == ci || model.HardSameRoomGroup[cj] >= 0)
            return BurstNoMove;
        int kj = shadow.GetChosenTime(cj);
        if (kj < 0)
            return BurstNoMove;

        st.Ignored.Clear();
        st.Ignored.Add(ci);
        st.Ignored.Add(cj);
        int rB = FindBurstFreeRoom(shadow, model, cj, kj, st.Ignored, -1);
        if (rB < 0 && model.HasRoom[cj])
        {
            // Phase 1 deliberately accepts a room with remaining overlaps; the metric
            // decides whether the trade reduces the global conflict count.
            rB = shadow.FindBestRoomIgnoring(cj, kj, st.Ignored, out _);
            if (rB < 0)
                return BurstNoMove;
        }

        st.MoveOld[0] = (ci, curK, curR);
        st.MoveOld[1] = (cj, kj, shadow.GetChosenRoom(cj));
        st.MoveNew[0] = (ci, curK, rA);
        st.MoveNew[1] = (cj, kj, rB);
        st.LastMoveCount = 2;
        shadow.ApplyClassStatesExact(st.MoveNew.AsSpan(0, 2));
        return shadow.CurrentScalarScore();
    }

    private static int TryP1Ruin(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow, ItcProblemModel model, Random rng)
    {
        int anchor = PickP1Class(st, model, rng);
        if (anchor < 0)
            return BurstNoMove;
        int anchorK = shadow.GetChosenTime(anchor);
        if (anchorK < 0)
            return BurstNoMove;

        var ruin = st.RuinList;
        ruin.Clear();
        st.Ignored.Clear();
        st.Ignored.Add(anchor);
        ruin.Add(anchor);

        int anchorR = shadow.GetChosenRoom(anchor);
        if (anchorR >= 0)
        {
            shadow.GetRoomOverlappingClasses(anchor, anchorK, anchorR, st.Blockers);
            for (int i = 0; i < st.Blockers.Count && ruin.Count < 3; i++)
            {
                int b = st.Blockers[i];
                if (b != anchor && st.Ignored.Add(b) && model.HardSameRoomGroup[b] < 0)
                    ruin.Add(b);
            }
        }
        while (ruin.Count < 4 && rng.Next(100) < 70)
        {
            int b = PickP1Class(st, model, rng);
            if (b < 0 || !st.Ignored.Add(b) || model.HardSameRoomGroup[b] >= 0)
                break;
            ruin.Add(b);
        }
        if (ruin.Count < 2)
            return BurstNoMove;

        int count = 0;
        for (int i = 0; i < ruin.Count; i++)
        {
            int ci = ruin[i];
            int oldK = shadow.GetChosenTime(ci);
            int oldR = shadow.GetChosenRoom(ci);
            if (oldK < 0)
                return BurstNoMove;
            st.RuinSnap[i] = (ci, oldK, oldR);
            st.MoveOld[i] = (ci, oldK, oldR);

            int lo = model.CandOff[ci];
            int hi = model.CandOff[ci + 1];
            int bestK = oldK;
            int bestR = oldR;
            long bestKey = long.MaxValue;
            for (int t = 0; t < 5; t++)
            {
                int k;
                if (t == 0)
                {
                    k = oldK;
                }
                else
                {
                    if (hi - lo <= 1)
                        continue;
                    k = lo + rng.Next(hi - lo);
                    if (k == oldK)
                        continue;
                }
                if (model.HasRoom[ci] && model.CandAllRoomsBlocked[k])
                    continue;
                int r = -1;
                int conf = 0;
                if (model.HasRoom[ci])
                {
                    r = shadow.FindBestRoomIgnoring(ci, k, null, out conf);
                    if (r < 0)
                        continue;
                }
                long key = (long)conf * 1_000_000L
                         + (r >= 0 ? model.GetClassRoomPen(ci, r) : 0);
                if (key < bestKey)
                {
                    bestKey = key;
                    bestK = k;
                    bestR = r;
                }
            }
            st.MoveNew[i] = (ci, bestK, bestR);
            count++;
        }

        st.LastMoveCount = count;
        shadow.ApplyClassStatesExact(st.MoveNew.AsSpan(0, count));
        return shadow.CurrentScalarScore();
    }

    private static int PickP1Class(ItcJointBurstState st, ItcProblemModel model, Random rng)
    {
        if (st.ConflictCount > 0 && rng.Next(100) < 85)
            return st.ConflictClasses[rng.Next(st.ConflictCount)];
        return rng.Next(model.ClassCount);
    }

    // ── Move E: atomic HardSameRoom group moves ───────────────────────────────

    /// <summary>
    /// Group-aware move for hard SameRoom components: either the whole component changes
    /// to another common room (evicting at most one external blocker per member), or one
    /// member changes time while keeping the common room. Atomic by construction, so the
    /// group invariant is never broken in an intermediate state.
    /// </summary>
    internal static int TryBurstHardSameRoomMove(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow, ItcProblemModel model,
        Random rng, bool phase1)
    {
        int groupCount = model.HardSameRoomMembers.Length;
        if (groupCount == 0)
            return BurstNoMove;
        int g = PickHardSameRoomGroup(st, shadow, model, rng, phase1);
        if (g < 0)
            return BurstNoMove;
        var members = model.HardSameRoomMembers[g];
        var common = model.HardSameRoomCommonRooms[g];
        if (members.Length < 2 || common.Length == 0)
            return BurstNoMove;

        if (rng.Next(100) < 50)
            return TryBurstGroupRoomChange(st, shadow, model, rng, g, members, common, phase1);
        return TryBurstGroupMemberTimeShift(st, shadow, model, rng, members, phase1);
    }

    private static int PickHardSameRoomGroup(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow, ItcProblemModel model,
        Random rng, bool phase1)
    {
        int count = model.HardSameRoomMembers.Length;
        if (count == 0)
            return -1;
        if (!phase1 && model.ClassCount >= 1500 &&
            st.HotSameRoomGroupCount > 0 && rng.Next(100) < 75)
            return st.HotSameRoomGroups[rng.Next(st.HotSameRoomGroupCount)];
        int pick = -1;
        int seen = 0;
        for (int g = 0; g < count; g++)
        {
            var members = model.HardSameRoomMembers[g];
            int r0 = shadow.GetChosenRoom(members[0]);
            bool prefer = false;
            for (int i = 0; i < members.Length; i++)
            {
                int m = members[i];
                int r = shadow.GetChosenRoom(m);
                if (phase1)
                {
                    if (st.IsConflictClass(m) || r < 0 || r != r0)
                    {
                        prefer = true;
                        break;
                    }
                }
                else if (r < 0 || r != r0 ||
                         model.GetClassRoomPen(m, r) > model.MinRoomPen[m])
                {
                    prefer = true;
                    break;
                }
            }
            if (!prefer)
                continue;
            seen++;
            if (rng.Next(seen) == 0)
                pick = g;
        }
        return pick >= 0 ? pick : rng.Next(count);
    }

    private static int TryBurstGroupRoomChange(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow, ItcProblemModel model,
        Random rng, int g, int[] members, int[] common, bool phase1)
    {
        int curR = shadow.GetChosenRoom(members[0]);
        bool allInCur = true;
        for (int i = 1; i < members.Length; i++)
        {
            if (shadow.GetChosenRoom(members[i]) != curR)
            {
                allInCur = false;
                break;
            }
        }

        bool CommonAllowed(int r, out long sum)
        {
            sum = 0;
            for (int i = 0; i < members.Length; i++)
            {
                int k = shadow.GetChosenTime(members[i]);
                if (k < 0 || model.CandAllRoomsBlocked[k] ||
                    Array.IndexOf(model.CandAllowedRooms[k], r) < 0)
                    return false;
                int pen = model.GetClassRoomPen(members[i], r);
                if (pen < 0)
                    return false;
                sum += pen;
            }
            return true;
        }

        int target = -1;
        int curRank = Array.IndexOf(common, curR);
        if (!phase1 && model.ClassCount >= 1500 && curRank > 0 && rng.Next(100) < 75)
        {
            // common[] is sorted by PenSum, so any index below curRank is strictly
            // cheaper for the group. Fall back to the full scan if that room is illegal.
            int r = common[rng.Next(curRank)];
            if (r != curR && CommonAllowed(r, out _))
                target = r;
        }
        if (target < 0)
        {
            long bestSum = long.MaxValue;
            for (int ri = 0; ri < common.Length; ri++)
            {
                int r = common[ri];
                if (r == curR && allInCur)
                    continue;
                if (CommonAllowed(r, out long sum) && sum < bestSum)
                {
                    bestSum = sum;
                    target = r;
                }
            }
        }
        if (target < 0)
            return BurstNoMove;

        int count = 0;
        st.Ignored.Clear();
        for (int i = 0; i < members.Length; i++)
        {
            int m = members[i];
            int k = shadow.GetChosenTime(m);
            st.Ignored.Add(m);
            st.MoveOld[count] = (m, k, shadow.GetChosenRoom(m));
            st.MoveNew[count] = (m, k, target);
            count++;
        }

        for (int i = 0; i < members.Length; i++)
        {
            int m = members[i];
            int k = shadow.GetChosenTime(m);
            shadow.GetRoomOverlappingClasses(m, k, target, st.Blockers2);
            for (int bi = 0; bi < st.Blockers2.Count; bi++)
            {
                int cj = st.Blockers2[bi];
                if (cj == m || st.Ignored.Contains(cj))
                    continue;
                if (model.HardSameRoomGroup[cj] >= 0)
                    return BurstNoMove;
                if (count >= st.MoveNew.Length)
                    return BurstNoMove;
                int kj = shadow.GetChosenTime(cj);
                if (kj < 0)
                    return BurstNoMove;
                int rB = FindBurstFreeRoom(shadow, model, cj, kj, st.Ignored, -1);
                if (rB < 0 && model.HasRoom[cj])
                {
                    int lo = model.CandOff[cj];
                    int hi = model.CandOff[cj + 1];
                    for (int t = 0; t < 3 && hi > lo; t++)
                    {
                        int kB = lo + rng.Next(hi - lo);
                        if (kB == kj)
                            continue;
                        if (model.CandAllRoomsBlocked[kB])
                            continue;
                        if (!phase1 && !shadow.AreHardTimePairsSatisfied(cj, kB, st.Ignored, null))
                            continue;
                        int rB2 = FindBurstFreeRoom(shadow, model, cj, kB, st.Ignored, -1);
                        if (rB2 < 0)
                            continue;
                        rB = rB2;
                        kj = kB;
                        break;
                    }
                }
                if (rB < 0 && model.HasRoom[cj])
                    return BurstNoMove;
                st.Ignored.Add(cj);
                st.MoveOld[count] = (cj, kj, shadow.GetChosenRoom(cj));
                st.MoveNew[count] = (cj, kj, rB);
                count++;
            }
        }

        st.LastMoveCount = count;
        shadow.ApplyClassStatesExact(st.MoveNew.AsSpan(0, count));
        st.GroupRoomChanges++;
        return shadow.CurrentScalarScore();
    }

    private static int TryBurstGroupMemberTimeShift(
        ItcJointBurstState st, ItcIncrementalEvaluator shadow, ItcProblemModel model,
        Random rng, int[] members, bool phase1)
    {
        int ci = -1;
        int seen = 0;
        for (int i = 0; i < members.Length; i++)
        {
            int m = members[i];
            int r = shadow.GetChosenRoom(m);
            bool prefer = phase1
                ? st.IsConflictClass(m) || r < 0
                : r < 0 || model.GetClassRoomPen(m, r) > model.MinRoomPen[m];
            if (!prefer)
                continue;
            seen++;
            if (rng.Next(seen) == 0)
                ci = m;
        }
        if (ci < 0)
            ci = members[rng.Next(members.Length)];

        int curK = shadow.GetChosenTime(ci);
        if (curK < 0)
            return BurstNoMove;
        int curR = shadow.GetChosenRoom(ci);
        if (curR < 0)
        {
            for (int i = 0; i < members.Length; i++)
            {
                int r = shadow.GetChosenRoom(members[i]);
                if (r >= 0)
                {
                    curR = r;
                    break;
                }
            }
            if (curR < 0)
                return BurstNoMove;
        }

        int lo = model.CandOff[ci];
        int hi = model.CandOff[ci + 1];
        if (hi - lo <= 1)
            return BurstNoMove;

        for (int t = 0; t < 6; t++)
        {
            int k = lo + rng.Next(hi - lo);
            if (k == curK)
                continue;
            if (model.CandAllRoomsBlocked[k])
                continue;
            if (Array.IndexOf(model.CandAllowedRooms[k], curR) < 0)
                continue;
            if (!phase1 && !shadow.AreHardTimePairsSatisfied(ci, k))
                continue;

            shadow.GetRoomOverlappingClasses(ci, k, curR, st.Blockers);
            if (st.Blockers.Count == 0)
                return ApplyBurstSingleJointMove(
                    st, shadow, ci, curK, shadow.GetChosenRoom(ci), k, curR);
            if (st.Blockers.Count != 1)
                continue;

            int cj = st.Blockers[0];
            if (cj == ci || model.HardSameRoomGroup[cj] >= 0)
                continue;
            int kj = shadow.GetChosenTime(cj);
            if (kj < 0)
                continue;

            st.Ignored.Clear();
            st.Ignored.Add(ci);
            st.Ignored.Add(cj);
            int rB = FindBurstFreeRoom(shadow, model, cj, kj, st.Ignored, curR);
            if (rB < 0 && model.HasRoom[cj])
            {
                int cjLo = model.CandOff[cj];
                int cjHi = model.CandOff[cj + 1];
                for (int q = 0; q < 4 && cjHi > cjLo; q++)
                {
                    int kB = cjLo + rng.Next(cjHi - cjLo);
                    if (kB == kj || (model.HasRoom[cj] && model.CandAllRoomsBlocked[kB]))
                        continue;
                    if (!phase1 &&
                        !shadow.AreHardTimePairsSatisfied(cj, kB, st.Ignored, null))
                        continue;
                    int rB2 = FindBurstFreeRoom(shadow, model, cj, kB, st.Ignored, curR);
                    if (rB2 < 0)
                        continue;
                    rB = rB2;
                    kj = kB;
                    break;
                }
            }
            if (rB < 0 && model.HasRoom[cj])
                continue;

            st.MoveOld[0] = (ci, curK, shadow.GetChosenRoom(ci));
            st.MoveOld[1] = (cj, kj, shadow.GetChosenRoom(cj));
            st.MoveNew[0] = (ci, k, curR);
            st.MoveNew[1] = (cj, kj, rB);
            st.LastMoveCount = 2;
            shadow.ApplyClassStatesExact(st.MoveNew.AsSpan(0, 2));
            return shadow.CurrentScalarScore();
        }
        return BurstNoMove;
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    private static int PickBurstClass(ItcJointBurstState st, ItcProblemModel model, Random rng)
    {
        int roll = rng.Next(100);
        if (roll < 40 && st.TopHotCount > 0)
            return st.TopHotClasses[rng.Next(st.TopHotCount)];
        if (roll < 75 && st.HotCount > 0)
            return st.HotClasses[rng.Next(st.HotCount)];
        return rng.Next(model.ClassCount);
    }

    private static int PickBurstRoomClass(ItcJointBurstState st, ItcProblemModel model, Random rng)
    {
        // The room-regret pools target the 1500+-class iku landscape. Smaller lums/tg
        // instances keep the 6d73476 selection, where their room cost was lower.
        if (model.ClassCount < 1500)
        {
            for (int attempt = 0; attempt < 8; attempt++)
            {
                int ci = PickBurstClass(st, model, rng);
                if (ci >= 0 && model.HasRoom[ci])
                    return ci;
            }
            return -1;
        }
        int roll = rng.Next(100);
        if (roll < 45 && st.TopRoomHotCount > 0)
            return st.TopRoomHotClasses[rng.Next(st.TopRoomHotCount)];
        if (roll < 80 && st.RoomHotCount > 0)
            return st.RoomHotClasses[rng.Next(st.RoomHotCount)];
        for (int attempt = 0; attempt < 8; attempt++)
        {
            int ci = rng.Next(model.ClassCount);
            if (IsBurstRoomClass(model, ci))
                return ci;
        }
        return -1;
    }

    private static bool IsBurstRoomClass(ItcProblemModel model, int ci)
        => ci >= 0 && ci < model.ClassCount &&
           model.HasRoom[ci] && model.HardSameRoomGroup[ci] < 0 &&
           model.ClassAllowedRooms[ci].Length > 1;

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
    /// Cheapest allowed room for <paramref name="ci"/> at <paramref name="k"/> that is free
    /// outside <paramref name="ignored"/> and is not <paramref name="forbidden"/>. Returns
    /// immediately when the room-penalty floor <see cref="ItcProblemModel.MinRoomPen"/> is
    /// reached; otherwise scans every allowed room and keeps the minimum
    /// <c>GetClassRoomPen(ci, r)</c> (the old "first free in index order" was wasting the
    /// room component on lums).
    /// </summary>
    private static int FindBurstFreeRoom(
        ItcIncrementalEvaluator shadow, ItcProblemModel model, int ci, int k,
        HashSet<int>? ignored, int forbidden)
    {
        if (!model.HasRoom[ci] || k < 0 || model.CandAllRoomsBlocked[k])
            return -1;
        var rooms = model.CandAllowedRooms[k];
        int best = -1;
        int bestPen = int.MaxValue;
        int minPen = model.MinRoomPen[ci];
        for (int i = 0; i < rooms.Length; i++)
        {
            int r = rooms[i];
            if (r == forbidden)
                continue;
            if (!shadow.IsRoomFreeIgnoring(ci, k, r, ignored))
                continue;
            int pen = model.GetClassRoomPen(ci, r);
            if (pen < bestPen)
            {
                bestPen = pen;
                best = r;
                if (pen <= minPen)
                    return r;
            }
        }
        return best;
    }
}
