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

        // 75 %: a strictly cheaper allowed room (real improvement pressure); 25 %: uniform,
        // which keeps the LAHC free to drift into a different room neighbourhood.
        int r2 = PickBurstRoomTarget(model, ci, rooms, oldR, rng);
        if (r2 < 0 || r2 == oldR)
            return BurstNoMove;

        if (shadow.IsRoomFreeIgnoring(ci, curK, r2, null))
            return ApplyBurstSingleRoomMove(st, shadow, ci, curK, oldR, r2);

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

        bool needTime = rB < 0 ||
            (oldCjR >= 0 &&
             model.GetClassRoomPen(cj, rB) > model.GetClassRoomPen(cj, oldCjR) &&
             rng.Next(100) < 30);
        if (needTime)
        {
            int cjLo = model.CandOff[cj];
            int cjHi = model.CandOff[cj + 1];
            for (int t = 0; t < 4 && cjHi > cjLo; t++)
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
