using AcaTime.Algorithm.Genetic.Models;
using AcaTime.Algorithm.Genetic.Models.Genetic;
using AcaTime.ScheduleCommon.Models.Calc;
using AcaTime.ScriptModels;

namespace AcaTime.Algorithm.Genetic.Diagnostics;

/// <summary>
/// Shared instance-agnostic local conflict-graph feature extractor for Stage 2
/// transition collection and Stage 4 live C# Jev-JEPA inference.
/// Every value is strictly finite, clamped, and read-only (zero mutation).
/// </summary>
internal static class LocalMoveFeatures
{
    internal const string SchemaVersion = "move-jepa-v1";
    internal const int MaxNodes = 16;
    internal const int NodeFeatDim = 20;
    internal const int ActionFeatDim = 22;
    internal const int ContextFeatDim = 3;

    private const int DomainCheckCap = 24;

    internal static List<SlotTracker> CollectLocalNodes(
        Individual ind,
        SlotTracker targetU,
        int maxNodes = MaxNodes)
    {
        ind.EnsureConflictIndexes();

        var nodes = new List<SlotTracker>(Math.Min(maxNodes, 16)) { targetU };
        var uGs = targetU.ScheduleSlot.GroupSubject;
        var seen = new HashSet<(long GsId, int? SeriesId)> { (uGs.Id, targetU.SeriesId) };

        var blockers = new List<SlotTracker>();
        var buf = new List<SlotTracker>();
        var curDate = targetU.ScheduleSlot.Date.Date;
        var curPair = targetU.ScheduleSlot.PairNumber;

        foreach (var dom in targetU.AvailableDomains)
        {
            if (targetU.IsAssigned && dom.Date.Date == curDate && dom.PairNumber == curPair)
                continue;
            LocalConflictQueries.FindBlockersForDomain(ind, targetU, dom, 8, buf);
            foreach (var b in buf)
            {
                var key = (b.ScheduleSlot.GroupSubject.Id, b.SeriesId);
                if (seen.Add(key))
                    blockers.Add(b);
            }
        }

        var peers = new List<SlotTracker>();
        if (targetU.IsAssigned)
        {
            var uTeacherId = uGs.Teacher?.Id ?? 0;
            if (uTeacherId != 0 &&
                ind.assignedSlotsByTeacherDate.TryGetValue(uTeacherId, out var tDates) &&
                tDates.TryGetValue(curDate, out var tSet))
            {
                foreach (var t in tSet)
                {
                    if (!t.IsAssigned) continue;
                    var ft = LocalConflictQueries.FirstTrackerOfSeries(ind, t);
                    var key = (ft.ScheduleSlot.GroupSubject.Id, ft.SeriesId);
                    if (seen.Add(key))
                        peers.Add(ft);
                }
            }

            if (uGs.Groups != null)
            {
                foreach (var group in uGs.Groups)
                {
                    if (ConflictTopologyAnalyzer.IsSyntheticOwnGroup(group))
                        continue;
                    if (!ind.assignedSlotsByGroupDate.TryGetValue(group.Id, out var gDates) ||
                        !gDates.TryGetValue(curDate, out var gSet))
                        continue;
                    var isCluster = ConflictTopologyAnalyzer.IsItcHardClusterGroup(group);
                    foreach (var t in gSet)
                    {
                        if (!t.IsAssigned) continue;
                        var otherGroups = t.ScheduleSlot.GroupSubject.Groups;
                        if (otherGroups == null) continue;
                        var matches = false;
                        foreach (var og in otherGroups)
                        {
                            if (isCluster ? og.Id == group.Id : ConflictTopologyAnalyzer.GroupsConflict(group, og))
                            {
                                matches = true;
                                break;
                            }
                        }
                        if (!matches) continue;
                        var ft = LocalConflictQueries.FirstTrackerOfSeries(ind, t);
                        var key = (ft.ScheduleSlot.GroupSubject.Id, ft.SeriesId);
                        if (seen.Add(key))
                            peers.Add(ft);
                    }
                }
            }
        }

        blockers.Sort(CompareSeries);
        peers.Sort(CompareSeries);

        foreach (var b in blockers)
        {
            if (nodes.Count >= maxNodes) break;
            nodes.Add(b);
        }
        foreach (var p in peers)
        {
            if (nodes.Count >= maxNodes) break;
            nodes.Add(p);
        }

        return nodes;
    }

    internal static float[][] ExtractSubgraph(
        Individual ind,
        SlotTracker targetU,
        IReadOnlyList<SlotTracker> nodes)
    {
        ind.EnsureConflictIndexes();

        var uGs = targetU.ScheduleSlot.GroupSubject;
        var uKey = (uGs.Id, targetU.SeriesId);
        var uTeacherId = uGs.Teacher?.Id ?? 0;
        var uDate0 = targetU.ScheduleSlot.Date.Date;
        var uPair = targetU.ScheduleSlot.PairNumber;

        // Precompute which nodes block at least one alternative domain of targetU
        // and which form a closed 2-cycle swap with targetU.
        var blockerKeys = new HashSet<(long GsId, int? SeriesId)>();
        var blockerAltDoms = new Dictionary<(long GsId, int? SeriesId), List<DomainValue>>();
        var buf = new List<SlotTracker>();

        foreach (var dom in targetU.AvailableDomains)
        {
            if (targetU.IsAssigned && dom.Date.Date == uDate0 && dom.PairNumber == uPair)
                continue;
            LocalConflictQueries.FindBlockersForDomain(ind, targetU, dom, 8, buf);
            foreach (var b in buf)
            {
                var key = (b.ScheduleSlot.GroupSubject.Id, b.SeriesId);
                blockerKeys.Add(key);
                if (!blockerAltDoms.TryGetValue(key, out var list))
                    blockerAltDoms[key] = list = new List<DomainValue>();
                list.Add(dom);
            }
        }

        var twoCycleKeys = new HashSet<(long GsId, int? SeriesId)>();
        foreach (var v in nodes)
        {
            var vKey = (v.ScheduleSlot.GroupSubject.Id, v.SeriesId);
            if (!blockerAltDoms.TryGetValue(vKey, out var uDomsForV))
                continue;
            var isCycle = false;
            foreach (var db in v.AvailableDomains)
            {
                if (v.IsAssigned && db.Date.Date == v.ScheduleSlot.Date.Date && db.PairNumber == v.ScheduleSlot.PairNumber)
                    continue;
                if (!LocalConflictQueries.HasZeroBlockers(ind, v, db, ignoreSeries: uKey))
                    continue;
                // Must also not collide with at least one domain where v blocked u
                foreach (var du in uDomsForV)
                {
                    if (!LocalConflictQueries.PlacementsConflict(ind, targetU, du, v, db))
                    {
                        isCycle = true;
                        break;
                    }
                }
                if (isCycle) break;
            }
            if (isCycle)
                twoCycleKeys.Add(vKey);
        }

        var result = new float[nodes.Count][];
        for (var idx = 0; idx < nodes.Count; idx++)
        {
            var v = nodes[idx];
            var vGs = v.ScheduleSlot.GroupSubject;
            var vKey = (vGs.Id, v.SeriesId);
            var isTarget = ReferenceEquals(v, targetU) || vKey == uKey;
            var vDate0 = v.ScheduleSlot.Date.Date;
            var vTeacherId = vGs.Teacher?.Id ?? 0;

            var sameTeacherDay = !isTarget && targetU.IsAssigned && v.IsAssigned &&
                                 uTeacherId != 0 && uTeacherId == vTeacherId &&
                                 SeriesAppearsOnDate(ind, v, uDate0);

            var sameGroupDay = !isTarget && targetU.IsAssigned && v.IsAssigned &&
                               SharesGroup(uGs.Groups, vGs.Groups) &&
                               SeriesAppearsOnDate(ind, v, uDate0);

            var seriesLen = LocalConflictQueries.SeriesLength(ind, v);
            var (d0, d1, d2) = CountDomainTiers(ind, v);

            var (tLoad, tGap) = v.IsAssigned && vTeacherId != 0
                ? TeacherDayLoadAndGap(ind, vTeacherId, vDate0, ignoreSeries: null)
                : (0, false);

            var (gLoad, gGap) = v.IsAssigned
                ? MaxGroupDayLoadAndGap(ind, vGs.Groups, vDate0, ignoreSeries: null)
                : (0, false);

            var cellSummary = v.IsAssigned
                ? ind.GetSeriesDateCellSummary(vGs.Id, vDate0)
                : default;

            result[idx] = new[]
            {
                isTarget ? 1f : 0f,
                (!isTarget && blockerKeys.Contains(vKey)) ? 1f : 0f,
                sameTeacherDay ? 1f : 0f,
                sameGroupDay ? 1f : 0f,
                (!isTarget && twoCycleKeys.Contains(vKey)) ? 1f : 0f,
                v.IsAssigned ? DayOfWeekNorm(vDate0) : 0f,
                v.IsAssigned ? ClampF(v.ScheduleSlot.PairNumber / 8f, 0f, 2f) : 0f,
                ClampF(Math.Min(seriesLen, 20) / 20f, 0f, 1f),
                ClampF(Math.Min(v.AvailableDomains.Count, 40) / 40f, 0f, 1f),
                ClampF(Math.Min(d0, 20) / 20f, 0f, 1f),
                ClampF(Math.Min(d1, 20) / 20f, 0f, 1f),
                ClampF(Math.Min(d2, 20) / 20f, 0f, 1f),
                ClampF(tLoad / 6f, 0f, 2f),
                ClampF(gLoad / 6f, 0f, 2f),
                tGap ? 1f : 0f,
                gGap ? 1f : 0f,
                ClampF((float)(cellSummary.TeacherSigned / 1000.0), -10f, 10f),
                ClampF((float)(cellSummary.TeacherNeg / 1000.0), 0f, 10f),
                ClampF((float)(cellSummary.GroupSigned / 1000.0), -10f, 10f),
                ClampF((float)(cellSummary.GroupNeg / 1000.0), 0f, 10f),
            };
        }

        return result;
    }

    internal static float[] ExtractAction(
        Individual ind,
        SlotTracker targetU,
        DomainValue targetDom,
        IReadOnlyList<SlotTracker> blockers)
    {
        ind.EnsureConflictIndexes();

        var uGs = targetU.ScheduleSlot.GroupSubject;
        var uKey = (uGs.Id, targetU.SeriesId);
        var srcDate = targetU.ScheduleSlot.Date.Date;
        var destDate = targetDom.Date.Date;
        var sameDay = targetU.IsAssigned && destDate == srcDate;
        var uTeacherId = uGs.Teacher?.Id ?? 0;

        var hasTwoHop = blockers.Count == 1 &&
                        LocalConflictQueries.HasTwoHopEscape(ind, targetU, targetDom, blockers[0]);

        float blocker0D0Norm = 0f;
        float blocker0NegHeat = 0f;
        if (blockers.Count >= 1)
        {
            var b0 = blockers[0];
            var (bd0, _, _) = CountDomainTiers(ind, b0);
            blocker0D0Norm = ClampF(Math.Min(bd0, 20) / 20f, 0f, 1f);
            if (b0.IsAssigned)
            {
                var bs = ind.GetSeriesDateCellSummary(b0.ScheduleSlot.GroupSubject.Id, b0.ScheduleSlot.Date.Date);
                blocker0NegHeat = ClampF((float)((bs.TeacherNeg + bs.GroupNeg) / 1000.0), 0f, 10f);
            }
        }

        var (destTLoad, _) = uTeacherId != 0
            ? TeacherDayLoadAndGap(ind, uTeacherId, destDate, sameDay ? uKey : null)
            : (0, false);
        var (destGLoad, _) = MaxGroupDayLoadAndGap(ind, uGs.Groups, destDate, sameDay ? uKey : null);

        var srcTeacherEmpty = false;
        if (!sameDay && targetU.IsAssigned && uTeacherId != 0)
        {
            var (srcTLoad, _) = TeacherDayLoadAndGap(ind, uTeacherId, srcDate, ignoreSeries: null);
            srcTeacherEmpty = srcTLoad == 1;
        }

        var srcGroupEmpty = false;
        if (!sameDay && targetU.IsAssigned && uGs.Groups != null)
        {
            foreach (var g in uGs.Groups)
            {
                if (ConflictTopologyAnalyzer.IsSyntheticOwnGroup(g) ||
                    ConflictTopologyAnalyzer.IsItcHardClusterGroup(g))
                    continue;
                var (gLoad, _) = GroupDayLoadAndGap(ind, g.Id, srcDate, ignoreSeries: null);
                if (gLoad == 1)
                {
                    srcGroupEmpty = true;
                    break;
                }
            }
        }

        var teacherPlugsGap = uTeacherId != 0 &&
                              TeacherPlugsGap(ind, uTeacherId, destDate, targetDom.PairNumber, sameDay ? uKey : null);
        var groupPlugsGap = GroupPlugsGap(ind, uGs.Groups, destDate, targetDom.PairNumber, sameDay ? uKey : null);

        var destCell = ind.GetSeriesDateCellSummary(uGs.Id, destDate);

        var srcMaxGroupLoad = targetU.IsAssigned
            ? MaxGroupDayLoadAndGap(ind, uGs.Groups, srcDate, ignoreSeries: null).Load
            : 0;

        var uSeriesLen = Math.Max(1, LocalConflictQueries.SeriesLength(ind, targetU));
        var stepDays = Math.Max(1, targetU.WeekShift) * 7;
        var ge3Weeks = 0;
        var ge3Ignore = sameDay ? uKey : ((long GsId, int? SeriesId)?)null;
        for (var k = 0; k < uSeriesLen; k++)
        {
            var d = destDate.AddDays(k * stepDays);
            if (MaxGroupDayLoadAndGap(ind, uGs.Groups, d, ge3Ignore).Load >= 3)
                ge3Weeks++;
        }
        var destGroupGe3Frac = ClampF(ge3Weeks / (float)uSeriesLen, 0f, 1f);

        var blocker0SharesGroup = blockers.Count >= 1 &&
                                  SharesGroup(uGs.Groups, blockers[0].ScheduleSlot.GroupSubject.Groups);

        var uGroupCount = 0;
        if (uGs.Groups != null)
        {
            foreach (var g in uGs.Groups)
            {
                if (!ConflictTopologyAnalyzer.IsSyntheticOwnGroup(g) &&
                    !ConflictTopologyAnalyzer.IsItcHardClusterGroup(g))
                    uGroupCount++;
            }
        }

        return new[]
        {
            DayOfWeekNorm(destDate),
            ClampF(targetDom.PairNumber / 8f, 0f, 2f),
            ClampF((targetDom.PairNumber - targetU.ScheduleSlot.PairNumber) / 8f, -2f, 2f),
            sameDay ? 1f : 0f,
            ClampF(Math.Min(blockers.Count, 8) / 8f, 0f, 1f),
            blockers.Count == 0 ? 1f : 0f,
            blockers.Count == 1 ? 1f : 0f,
            hasTwoHop ? 1f : 0f,
            blocker0D0Norm,
            blocker0NegHeat,
            ClampF(destTLoad / 6f, 0f, 2f),
            ClampF(destGLoad / 6f, 0f, 2f),
            srcTeacherEmpty ? 1f : 0f,
            srcGroupEmpty ? 1f : 0f,
            teacherPlugsGap ? 1f : 0f,
            groupPlugsGap ? 1f : 0f,
            ClampF((float)(destCell.TeacherSigned / 1000.0), -10f, 10f),
            ClampF((float)(destCell.GroupSigned / 1000.0), -10f, 10f),
            ClampF(srcMaxGroupLoad / 6f, 0f, 2f),
            destGroupGe3Frac,
            blocker0SharesGroup ? 1f : 0f,
            ClampF(uGroupCount / 6f, 0f, 2f),
        };
    }

    internal static float[] ExtractContext(
        long elapsedMs,
        long timeoutMs,
        int stagnation,
        int curEst,
        int baseEst)
    {
        return new[]
        {
            ClampF(elapsedMs / (float)Math.Max(1L, timeoutMs), 0f, 2f),
            ClampF(Math.Min(stagnation, 200) / 200f, 0f, 1f),
            ClampF((curEst - baseEst) / (float)Math.Max(1, Math.Abs(baseEst)), -1f, 5f),
        };
    }

    private static (int D0, int D1, int D2) CountDomainTiers(Individual ind, SlotTracker v)
    {
        int d0 = 0, d1 = 0, d2 = 0;
        var curDate = v.ScheduleSlot.Date.Date;
        var curPair = v.ScheduleSlot.PairNumber;
        var buf = new List<SlotTracker>(3);
        var checkedDoms = 0;

        foreach (var dom in v.AvailableDomains)
        {
            if (v.IsAssigned && dom.Date.Date == curDate && dom.PairNumber == curPair)
                continue;
            LocalConflictQueries.FindBlockersForDomain(ind, v, dom, 2, buf);
            if (buf.Count == 0) d0++;
            else if (buf.Count == 1) d1++;
            else d2++;

            if (++checkedDoms >= DomainCheckCap)
                break;
        }
        return (d0, d1, d2);
    }

    private static bool SeriesAppearsOnDate(Individual ind, SlotTracker first, DateTime date)
    {
        var len = LocalConflictQueries.SeriesLength(ind, first);
        var stepDays = Math.Max(1, first.WeekShift) * 7;
        var d0 = first.ScheduleSlot.Date.Date;
        for (var k = 0; k < len; k++)
        {
            if (d0.AddDays(k * stepDays) == date)
                return true;
        }
        return false;
    }

    private static bool SharesGroup(List<StudentLessonGroupDTO>? a, List<StudentLessonGroupDTO>? b)
    {
        if (a == null || b == null) return false;
        foreach (var ga in a)
        {
            if (ConflictTopologyAnalyzer.IsSyntheticOwnGroup(ga)) continue;
            var clusterA = ConflictTopologyAnalyzer.IsItcHardClusterGroup(ga);
            foreach (var gb in b)
            {
                if (ConflictTopologyAnalyzer.IsSyntheticOwnGroup(gb)) continue;
                if (clusterA ? ga.Id == gb.Id : ConflictTopologyAnalyzer.GroupsConflict(ga, gb))
                    return true;
            }
        }
        return false;
    }

    private static (int Load, bool HasGap) TeacherDayLoadAndGap(
        Individual ind,
        long teacherId,
        DateTime date,
        (long GsId, int? SeriesId)? ignoreSeries)
    {
        if (!ind.assignedSlotsByTeacherDate.TryGetValue(teacherId, out var tDates) ||
            !tDates.TryGetValue(date, out var set))
            return (0, false);
        return ComputeLoadAndGap(set, ignoreSeries);
    }

    private static (int Load, bool HasGap) MaxGroupDayLoadAndGap(
        Individual ind,
        List<StudentLessonGroupDTO>? groups,
        DateTime date,
        (long GsId, int? SeriesId)? ignoreSeries)
    {
        if (groups == null) return (0, false);
        var maxLoad = 0;
        var anyGap = false;
        foreach (var g in groups)
        {
            if (ConflictTopologyAnalyzer.IsSyntheticOwnGroup(g) ||
                ConflictTopologyAnalyzer.IsItcHardClusterGroup(g))
                continue;
            var (load, gap) = GroupDayLoadAndGap(ind, g.Id, date, ignoreSeries);
            if (load > maxLoad) maxLoad = load;
            if (gap) anyGap = true;
        }
        return (maxLoad, anyGap);
    }

    private static (int Load, bool HasGap) GroupDayLoadAndGap(
        Individual ind,
        long groupId,
        DateTime date,
        (long GsId, int? SeriesId)? ignoreSeries)
    {
        if (!ind.assignedSlotsByGroupDate.TryGetValue(groupId, out var gDates) ||
            !gDates.TryGetValue(date, out var set))
            return (0, false);
        return ComputeLoadAndGap(set, ignoreSeries);
    }

    private static (int Load, bool HasGap) ComputeLoadAndGap(
        HashSet<SlotTracker> set,
        (long GsId, int? SeriesId)? ignoreSeries)
    {
        var count = 0;
        var minPair = int.MaxValue;
        var maxPair = int.MinValue;
        var distinctMask = 0UL;
        var overflowPairs = (HashSet<int>?)null;

        foreach (var t in set)
        {
            if (!t.IsAssigned) continue;
            if (ignoreSeries.HasValue &&
                t.ScheduleSlot.GroupSubject.Id == ignoreSeries.Value.GsId &&
                t.SeriesId == ignoreSeries.Value.SeriesId)
                continue;

            count++;
            var p = t.ScheduleSlot.PairNumber;
            if (p < minPair) minPair = p;
            if (p > maxPair) maxPair = p;
            if ((uint)p < 64u)
                distinctMask |= 1UL << p;
            else
            {
                overflowPairs ??= new HashSet<int>();
                overflowPairs.Add(p);
            }
        }

        if (count == 0)
            return (0, false);

        var distinctCount = System.Numerics.BitOperations.PopCount(distinctMask) + (overflowPairs?.Count ?? 0);
        var hasGap = distinctCount >= 2 && (maxPair - minPair + 1) > distinctCount;
        return (count, hasGap);
    }

    private static bool TeacherPlugsGap(
        Individual ind,
        long teacherId,
        DateTime date,
        int destPair,
        (long GsId, int? SeriesId)? ignoreSeries)
    {
        if (!ind.assignedSlotsByTeacherDate.TryGetValue(teacherId, out var tDates) ||
            !tDates.TryGetValue(date, out var set))
            return false;
        return SetPlugsGap(set, destPair, ignoreSeries);
    }

    private static bool GroupPlugsGap(
        Individual ind,
        List<StudentLessonGroupDTO>? groups,
        DateTime date,
        int destPair,
        (long GsId, int? SeriesId)? ignoreSeries)
    {
        if (groups == null) return false;
        foreach (var g in groups)
        {
            if (ConflictTopologyAnalyzer.IsSyntheticOwnGroup(g) ||
                ConflictTopologyAnalyzer.IsItcHardClusterGroup(g))
                continue;
            if (!ind.assignedSlotsByGroupDate.TryGetValue(g.Id, out var gDates) ||
                !gDates.TryGetValue(date, out var set))
                continue;
            if (SetPlugsGap(set, destPair, ignoreSeries))
                return true;
        }
        return false;
    }

    private static bool SetPlugsGap(
        HashSet<SlotTracker> set,
        int destPair,
        (long GsId, int? SeriesId)? ignoreSeries)
    {
        var hasBefore = false;
        var hasAfter = false;
        foreach (var t in set)
        {
            if (!t.IsAssigned) continue;
            if (ignoreSeries.HasValue &&
                t.ScheduleSlot.GroupSubject.Id == ignoreSeries.Value.GsId &&
                t.SeriesId == ignoreSeries.Value.SeriesId)
                continue;
            var p = t.ScheduleSlot.PairNumber;
            if (p < destPair) hasBefore = true;
            else if (p > destPair) hasAfter = true;
            if (hasBefore && hasAfter)
                return true;
        }
        return false;
    }

    private static int CompareSeries(SlotTracker a, SlotTracker b)
    {
        var cmp = a.ScheduleSlot.GroupSubject.Id.CompareTo(b.ScheduleSlot.GroupSubject.Id);
        return cmp != 0 ? cmp : (a.SeriesId ?? 0).CompareTo(b.SeriesId ?? 0);
    }

    private static float DayOfWeekNorm(DateTime d)
        => ClampF(((int)d.DayOfWeek % 7) / 6f, 0f, 1f);

    private static float ClampF(float value, float min, float max)
    {
        if (!float.IsFinite(value)) return 0f;
        return value < min ? min : (value > max ? max : value);
    }
}
