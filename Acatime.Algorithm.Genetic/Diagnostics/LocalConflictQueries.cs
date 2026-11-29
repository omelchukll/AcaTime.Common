using AcaTime.Algorithm.Genetic.Models;
using AcaTime.Algorithm.Genetic.Models.Genetic;
using AcaTime.ScheduleCommon.Models.Calc;
using AcaTime.ScriptModels;

namespace AcaTime.Algorithm.Genetic.Diagnostics;

/// <summary>
/// Fast O(20) indexed read-only conflict queries over an Individual's live
/// teacher/group slot dictionaries, without full-schedule scans or cloning.
/// Shared by Stage 1 heuristic move screening and Stage 2 local transition logging.
/// </summary>
internal static class LocalConflictQueries
{
    internal static int SeriesLength(Individual ind, SlotTracker first)
    {
        var gs = first.ScheduleSlot.GroupSubject;
        var count = 0;
        if (gs.ScheduleSlots != null)
        {
            foreach (var s in gs.ScheduleSlots)
            {
                if (ind.Slots.TryGetValue(s, out var tr) && tr.SeriesId == first.SeriesId)
                    count++;
            }
        }
        return count > 0 ? count : Math.Max(1, first.ScheduleSlot.LessonSeriesLength);
    }

    internal static SlotTracker FirstTrackerOfSeries(Individual ind, SlotTracker member)
    {
        var gs = member.ScheduleSlot.GroupSubject;
        if (gs.ScheduleSlots != null)
        {
            foreach (var s in gs.ScheduleSlots)
            {
                if (ind.Slots.TryGetValue(s, out var tr) &&
                    tr.SeriesId == member.SeriesId &&
                    tr.IsFirstTrackerInSeries)
                {
                    return tr;
                }
            }
        }
        return member;
    }

    internal static void FindBlockersForDomain(
        Individual ind,
        SlotTracker first,
        DomainValue dom,
        int maxBlockers,
        List<SlotTracker> output,
        (long GsId, int? SeriesId)? ignoreSeries = null)
    {
        ind.EnsureConflictIndexes();
        output.Clear();

        var gs = first.ScheduleSlot.GroupSubject;
        var selfKey = (gs.Id, first.SeriesId);
        var seriesLen = SeriesLength(ind, first);
        var stepDays = Math.Max(1, first.WeekShift) * 7;
        var teacherId = gs.Teacher?.Id ?? 0;
        var groups = gs.Groups;
        var baseDate = dom.Date.Date;

        for (var k = 0; k < seriesLen; k++)
        {
            var d = baseDate.AddDays(k * stepDays);

            if (teacherId != 0 &&
                ind.assignedSlotsByTeacherDate.TryGetValue(teacherId, out var tDates) &&
                tDates.TryGetValue(d, out var tSet))
            {
                foreach (var t in tSet)
                {
                    if (!t.IsAssigned || t.ScheduleSlot.PairNumber != dom.PairNumber)
                        continue;
                    var otherGs = t.ScheduleSlot.GroupSubject;
                    if (IsIgnored(otherGs.Id, t.SeriesId, selfKey, ignoreSeries))
                        continue;
                    if (AddDistinctBlocker(ind, t, otherGs.Id, t.SeriesId, output) &&
                        output.Count > maxBlockers)
                        return;
                }
            }

            if (groups == null)
                continue;

            foreach (var group in groups)
            {
                if (ConflictTopologyAnalyzer.IsSyntheticOwnGroup(group))
                    continue;
                if (!ind.assignedSlotsByGroupDate.TryGetValue(group.Id, out var gDates) ||
                    !gDates.TryGetValue(d, out var gSet))
                    continue;

                var isCluster = ConflictTopologyAnalyzer.IsItcHardClusterGroup(group);
                foreach (var t in gSet)
                {
                    if (!t.IsAssigned)
                        continue;
                    if (!isCluster && t.ScheduleSlot.PairNumber != dom.PairNumber)
                        continue;
                    var otherGs = t.ScheduleSlot.GroupSubject;
                    if (IsIgnored(otherGs.Id, t.SeriesId, selfKey, ignoreSeries))
                        continue;
                    if (!GroupsOverlap(group, isCluster, otherGs.Groups))
                        continue;
                    if (AddDistinctBlocker(ind, t, otherGs.Id, t.SeriesId, output) &&
                        output.Count > maxBlockers)
                        return;
                }
            }
        }
    }

    internal static bool HasZeroBlockers(
        Individual ind,
        SlotTracker first,
        DomainValue dom,
        (long GsId, int? SeriesId)? ignoreSeries = null)
    {
        ind.EnsureConflictIndexes();

        var gs = first.ScheduleSlot.GroupSubject;
        var selfKey = (gs.Id, first.SeriesId);
        var seriesLen = SeriesLength(ind, first);
        var stepDays = Math.Max(1, first.WeekShift) * 7;
        var teacherId = gs.Teacher?.Id ?? 0;
        var groups = gs.Groups;
        var baseDate = dom.Date.Date;

        for (var k = 0; k < seriesLen; k++)
        {
            var d = baseDate.AddDays(k * stepDays);

            if (teacherId != 0 &&
                ind.assignedSlotsByTeacherDate.TryGetValue(teacherId, out var tDates) &&
                tDates.TryGetValue(d, out var tSet))
            {
                foreach (var t in tSet)
                {
                    if (!t.IsAssigned || t.ScheduleSlot.PairNumber != dom.PairNumber)
                        continue;
                    if (!IsIgnored(t.ScheduleSlot.GroupSubject.Id, t.SeriesId, selfKey, ignoreSeries))
                        return false;
                }
            }

            if (groups == null)
                continue;

            foreach (var group in groups)
            {
                if (ConflictTopologyAnalyzer.IsSyntheticOwnGroup(group))
                    continue;
                if (!ind.assignedSlotsByGroupDate.TryGetValue(group.Id, out var gDates) ||
                    !gDates.TryGetValue(d, out var gSet))
                    continue;

                var isCluster = ConflictTopologyAnalyzer.IsItcHardClusterGroup(group);
                foreach (var t in gSet)
                {
                    if (!t.IsAssigned)
                        continue;
                    if (!isCluster && t.ScheduleSlot.PairNumber != dom.PairNumber)
                        continue;
                    var otherGs = t.ScheduleSlot.GroupSubject;
                    if (IsIgnored(otherGs.Id, t.SeriesId, selfKey, ignoreSeries))
                        continue;
                    if (GroupsOverlap(group, isCluster, otherGs.Groups))
                        return false;
                }
            }
        }

        return true;
    }

    internal static bool PlacementsConflict(
        Individual ind,
        SlotTracker a,
        DomainValue domA,
        SlotTracker b,
        DomainValue domB)
    {
        var gsA = a.ScheduleSlot.GroupSubject;
        var gsB = b.ScheduleSlot.GroupSubject;
        if (gsA.Id == gsB.Id && a.SeriesId == b.SeriesId)
            return false;

        var sameTeacher = (gsA.Teacher?.Id ?? 0) != 0 &&
                          gsA.Teacher!.Id == (gsB.Teacher?.Id ?? 0);
        var sharedCluster = false;
        var sharedRegularGroup = false;

        if (gsA.Groups != null && gsB.Groups != null)
        {
            foreach (var ga in gsA.Groups)
            {
                if (ConflictTopologyAnalyzer.IsSyntheticOwnGroup(ga))
                    continue;
                var clusterA = ConflictTopologyAnalyzer.IsItcHardClusterGroup(ga);
                foreach (var gb in gsB.Groups)
                {
                    if (ConflictTopologyAnalyzer.IsSyntheticOwnGroup(gb))
                        continue;
                    if (clusterA && ga.Id == gb.Id)
                        sharedCluster = true;
                    else if (!clusterA && ConflictTopologyAnalyzer.GroupsConflict(ga, gb))
                        sharedRegularGroup = true;
                }
            }
        }

        if (!sameTeacher && !sharedCluster && !sharedRegularGroup)
            return false;

        var lenA = SeriesLength(ind, a);
        var stepA = Math.Max(1, a.WeekShift) * 7;
        var dateA0 = domA.Date.Date;

        var lenB = SeriesLength(ind, b);
        var stepB = Math.Max(1, b.WeekShift) * 7;
        var dateB0 = domB.Date.Date;

        var samePair = domA.PairNumber == domB.PairNumber;
        if (!sharedCluster && !samePair)
            return false;

        for (var ka = 0; ka < lenA; ka++)
        {
            var da = dateA0.AddDays(ka * stepA);
            for (var kb = 0; kb < lenB; kb++)
            {
                if (da == dateB0.AddDays(kb * stepB))
                {
                    if (sharedCluster || (samePair && (sameTeacher || sharedRegularGroup)))
                        return true;
                }
            }
        }

        return false;
    }

    internal static bool HasTwoHopEscape(
        Individual ind,
        SlotTracker moverU,
        DomainValue targetDomU,
        SlotTracker blockerB)
    {
        var ignoreU = (moverU.ScheduleSlot.GroupSubject.Id, moverU.SeriesId);
        foreach (var db in blockerB.AvailableDomains)
        {
            if (blockerB.IsAssigned &&
                db.Date.Date == blockerB.ScheduleSlot.Date.Date &&
                db.PairNumber == blockerB.ScheduleSlot.PairNumber)
            {
                continue;
            }
            if (PlacementsConflict(ind, moverU, targetDomU, blockerB, db))
                continue;
            if (HasZeroBlockers(ind, blockerB, db, ignoreSeries: ignoreU))
                return true;
        }
        return false;
    }

    private static bool IsIgnored(
        long gsId,
        int? seriesId,
        (long GsId, int? SeriesId) selfKey,
        (long GsId, int? SeriesId)? ignoreSeries)
    {
        if (gsId == selfKey.GsId && seriesId == selfKey.SeriesId)
            return true;
        return ignoreSeries.HasValue &&
               gsId == ignoreSeries.Value.GsId &&
               seriesId == ignoreSeries.Value.SeriesId;
    }

    private static bool GroupsOverlap(
        StudentLessonGroupDTO group,
        bool isCluster,
        List<StudentLessonGroupDTO>? otherGroups)
    {
        if (otherGroups == null)
            return false;
        foreach (var og in otherGroups)
        {
            if (isCluster ? og.Id == group.Id : ConflictTopologyAnalyzer.GroupsConflict(group, og))
                return true;
        }
        return false;
    }

    private static bool AddDistinctBlocker(
        Individual ind,
        SlotTracker member,
        long gsId,
        int? seriesId,
        List<SlotTracker> output)
    {
        for (var i = 0; i < output.Count; i++)
        {
            var existing = output[i];
            if (existing.ScheduleSlot.GroupSubject.Id == gsId && existing.SeriesId == seriesId)
                return false;
        }
        output.Add(FirstTrackerOfSeries(ind, member));
        return true;
    }
}
