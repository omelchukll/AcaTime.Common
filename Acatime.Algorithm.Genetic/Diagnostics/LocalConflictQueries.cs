using AcaTime.Algorithm.Genetic.Models;
using AcaTime.Algorithm.Genetic.Models.Genetic;
using AcaTime.ScheduleCommon.Models.Calc;
using AcaTime.ScriptModels;

namespace AcaTime.Algorithm.Genetic.Diagnostics;

internal sealed class LocalQueryCache
{
    public Individual? Ind;
    public Dictionary<long, Dictionary<DateTime, HashSet<SlotTracker>>>? ByTeacher;
    public Dictionary<long, Dictionary<DateTime, HashSet<SlotTracker>>>? ByGroup;
    public readonly Dictionary<(long GsId, int? SeriesId), (SlotTracker First, int Length)> SeriesInfo = new(128);
    public readonly Dictionary<(long GsId, int? SeriesId), (int D0, int D1, int D2)> TierCache = new(128);
    public readonly Dictionary<(long TeacherId, DateTime Date), (int Load, bool HasGap)> TeacherLoadGap = new(128);
    public readonly Dictionary<(long GroupId, DateTime Date), (int Load, bool HasGap)> GroupLoadGap = new(256);
    public readonly List<(StudentLessonGroupDTO Group, Dictionary<DateTime, HashSet<SlotTracker>> Dates, bool NeedSubgroupCheck, bool IsCluster)> ActiveGroups = new(16);

    public void Reset(Individual ind)
    {
        ind.EnsureConflictIndexes();
        Ind = ind;
        ByTeacher = ind.assignedSlotsByTeacherDate;
        ByGroup = ind.assignedSlotsByGroupDate;
        SeriesInfo.Clear();
        TierCache.Clear();
        TeacherLoadGap.Clear();
        GroupLoadGap.Clear();
        ActiveGroups.Clear();
    }
}

/// <summary>
/// Fast O(20) indexed read-only conflict queries over an Individual's live
/// teacher/group slot dictionaries, without full-schedule scans or cloning.
/// Shared by Stage 1 heuristic move screening and Stage 2 local transition logging.
/// </summary>
internal static class LocalConflictQueries
{
    internal static (SlotTracker First, int Length) GetSeriesInfo(
        Individual ind,
        SlotTracker member,
        LocalQueryCache cache)
    {
        var gs = member.ScheduleSlot.GroupSubject;
        var key = (gs.Id, member.SeriesId);
        if (cache.SeriesInfo.TryGetValue(key, out var info))
            return info;

        var count = 0;
        SlotTracker? firstFound = null;
        if (gs.ScheduleSlots != null)
        {
            foreach (var s in gs.ScheduleSlots)
            {
                if (ind.Slots.TryGetValue(s, out var tr) && tr.SeriesId == member.SeriesId)
                {
                    count++;
                    if (firstFound == null && tr.IsFirstTrackerInSeries)
                        firstFound = tr;
                }
            }
        }

        var length = count > 0 ? count : Math.Max(1, member.ScheduleSlot.LessonSeriesLength);
        var resolvedFirst = firstFound ?? member;
        if (count > 0 && firstFound != null)
            cache.SeriesInfo[key] = (resolvedFirst, length);
        return (resolvedFirst, length);
    }

    internal static int SeriesLength(Individual ind, SlotTracker first, LocalQueryCache? cache = null)
    {
        if (cache != null && ReferenceEquals(cache.Ind, ind))
            return GetSeriesInfo(ind, first, cache).Length;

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

    internal static SlotTracker FirstTrackerOfSeries(Individual ind, SlotTracker member, LocalQueryCache? cache = null)
    {
        if (member.IsFirstTrackerInSeries)
            return member;
        if (cache != null && ReferenceEquals(cache.Ind, ind))
            return GetSeriesInfo(ind, member, cache).First;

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
        (long GsId, int? SeriesId)? ignoreSeries = null,
        LocalQueryCache? cache = null)
    {
        var activeCache = cache != null && ReferenceEquals(cache.Ind, ind) ? cache : null;
        Dictionary<long, Dictionary<DateTime, HashSet<SlotTracker>>> byTeacher;
        Dictionary<long, Dictionary<DateTime, HashSet<SlotTracker>>> byGroup;
        if (activeCache?.ByTeacher != null && activeCache.ByGroup != null)
        {
            byTeacher = activeCache.ByTeacher;
            byGroup = activeCache.ByGroup;
        }
        else
        {
            ind.EnsureConflictIndexes();
            byTeacher = ind.assignedSlotsByTeacherDate;
            byGroup = ind.assignedSlotsByGroupDate;
        }

        output.Clear();

        var gs = first.ScheduleSlot.GroupSubject;
        var selfKey = (gs.Id, first.SeriesId);
        var seriesLen = SeriesLength(ind, first, activeCache);
        var stepDays = Math.Max(1, first.WeekShift) * 7;
        var teacherId = gs.Teacher?.Id ?? 0;
        var groups = gs.Groups;
        var baseDate = dom.Date.Date;

        Dictionary<DateTime, HashSet<SlotTracker>>? tDates = null;
        if (teacherId != 0)
            byTeacher.TryGetValue(teacherId, out tDates);

        List<(StudentLessonGroupDTO Group, Dictionary<DateTime, HashSet<SlotTracker>> Dates, bool NeedSubgroupCheck, bool IsCluster)>? activeGroups = null;
        if (groups != null && groups.Count > 0)
        {
            if (activeCache != null)
            {
                activeGroups = activeCache.ActiveGroups;
                activeGroups.Clear();
            }
            else
            {
                activeGroups = new List<(StudentLessonGroupDTO, Dictionary<DateTime, HashSet<SlotTracker>>, bool, bool)>(groups.Count);
            }

            foreach (var group in groups)
            {
                if (ConflictTopologyAnalyzer.IsSyntheticOwnGroup(group))
                    continue;
                if (!byGroup.TryGetValue(group.Id, out var gDates))
                    continue;
                var isCluster = ConflictTopologyAnalyzer.IsItcHardClusterGroup(group);
                var needSubgroupCheck = !isCluster && group.SubgroupVariantId.HasValue;
                activeGroups.Add((group, gDates, needSubgroupCheck, isCluster));
            }
        }

        for (var k = 0; k < seriesLen; k++)
        {
            var d = baseDate.AddDays(k * stepDays);

            if (tDates != null && tDates.TryGetValue(d, out var tSet))
            {
                foreach (var t in tSet)
                {
                    if (!t.IsAssigned || t.ScheduleSlot.PairNumber != dom.PairNumber)
                        continue;
                    var otherGs = t.ScheduleSlot.GroupSubject;
                    if (IsIgnored(otherGs.Id, t.SeriesId, selfKey, ignoreSeries))
                        continue;
                    if (AddDistinctBlocker(ind, t, otherGs.Id, t.SeriesId, output, activeCache) &&
                        output.Count > maxBlockers)
                        return;
                }
            }

            if (activeGroups == null)
                continue;

            for (var gi = 0; gi < activeGroups.Count; gi++)
            {
                var (group, gDates, needSubgroupCheck, isCluster) = activeGroups[gi];
                if (!gDates.TryGetValue(d, out var gSet))
                    continue;

                foreach (var t in gSet)
                {
                    if (!t.IsAssigned)
                        continue;
                    if (!isCluster && t.ScheduleSlot.PairNumber != dom.PairNumber)
                        continue;
                    var otherGs = t.ScheduleSlot.GroupSubject;
                    if (IsIgnored(otherGs.Id, t.SeriesId, selfKey, ignoreSeries))
                        continue;
                    if (needSubgroupCheck && !GroupsOverlap(group, false, otherGs.Groups))
                        continue;
                    if (AddDistinctBlocker(ind, t, otherGs.Id, t.SeriesId, output, activeCache) &&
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
        (long GsId, int? SeriesId)? ignoreSeries = null,
        LocalQueryCache? cache = null)
    {
        var activeCache = cache != null && ReferenceEquals(cache.Ind, ind) ? cache : null;
        Dictionary<long, Dictionary<DateTime, HashSet<SlotTracker>>> byTeacher;
        Dictionary<long, Dictionary<DateTime, HashSet<SlotTracker>>> byGroup;
        if (activeCache?.ByTeacher != null && activeCache.ByGroup != null)
        {
            byTeacher = activeCache.ByTeacher;
            byGroup = activeCache.ByGroup;
        }
        else
        {
            ind.EnsureConflictIndexes();
            byTeacher = ind.assignedSlotsByTeacherDate;
            byGroup = ind.assignedSlotsByGroupDate;
        }

        var gs = first.ScheduleSlot.GroupSubject;
        var selfKey = (gs.Id, first.SeriesId);
        var seriesLen = SeriesLength(ind, first, activeCache);
        var stepDays = Math.Max(1, first.WeekShift) * 7;
        var teacherId = gs.Teacher?.Id ?? 0;
        var groups = gs.Groups;
        var baseDate = dom.Date.Date;

        Dictionary<DateTime, HashSet<SlotTracker>>? tDates = null;
        if (teacherId != 0)
            byTeacher.TryGetValue(teacherId, out tDates);

        List<(StudentLessonGroupDTO Group, Dictionary<DateTime, HashSet<SlotTracker>> Dates, bool NeedSubgroupCheck, bool IsCluster)>? activeGroups = null;
        if (groups != null && groups.Count > 0)
        {
            if (activeCache != null)
            {
                activeGroups = activeCache.ActiveGroups;
                activeGroups.Clear();
            }
            else
            {
                activeGroups = new List<(StudentLessonGroupDTO, Dictionary<DateTime, HashSet<SlotTracker>>, bool, bool)>(groups.Count);
            }

            foreach (var group in groups)
            {
                if (ConflictTopologyAnalyzer.IsSyntheticOwnGroup(group))
                    continue;
                if (!byGroup.TryGetValue(group.Id, out var gDates))
                    continue;
                var isCluster = ConflictTopologyAnalyzer.IsItcHardClusterGroup(group);
                var needSubgroupCheck = !isCluster && group.SubgroupVariantId.HasValue;
                activeGroups.Add((group, gDates, needSubgroupCheck, isCluster));
            }
        }

        for (var k = 0; k < seriesLen; k++)
        {
            var d = baseDate.AddDays(k * stepDays);

            if (tDates != null && tDates.TryGetValue(d, out var tSet))
            {
                foreach (var t in tSet)
                {
                    if (!t.IsAssigned || t.ScheduleSlot.PairNumber != dom.PairNumber)
                        continue;
                    if (!IsIgnored(t.ScheduleSlot.GroupSubject.Id, t.SeriesId, selfKey, ignoreSeries))
                        return false;
                }
            }

            if (activeGroups == null)
                continue;

            for (var gi = 0; gi < activeGroups.Count; gi++)
            {
                var (group, gDates, needSubgroupCheck, isCluster) = activeGroups[gi];
                if (!gDates.TryGetValue(d, out var gSet))
                    continue;

                foreach (var t in gSet)
                {
                    if (!t.IsAssigned)
                        continue;
                    if (!isCluster && t.ScheduleSlot.PairNumber != dom.PairNumber)
                        continue;
                    var otherGs = t.ScheduleSlot.GroupSubject;
                    if (IsIgnored(otherGs.Id, t.SeriesId, selfKey, ignoreSeries))
                        continue;
                    if (!needSubgroupCheck || GroupsOverlap(group, false, otherGs.Groups))
                        return false;
                }
            }
        }

        return true;
    }

    internal static (bool CanConflict, bool SharedCluster) ResolvePairConflictRelation(
        GroupSubjectDTO gsA,
        GroupSubjectDTO gsB)
    {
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

        return (sameTeacher || sharedCluster || sharedRegularGroup, sharedCluster);
    }

    internal static bool SeriesDatesOverlap(
        DateTime dateA0,
        int lenA,
        int stepA,
        DateTime dateB0,
        int lenB,
        int stepB)
    {
        if (lenA <= 0 || lenB <= 0)
            return false;

        if (stepA == stepB && stepA > 0)
        {
            var diffDays = (dateB0.Date - dateA0.Date).Days;
            if (diffDays % stepA != 0)
                return false;
            var offset = diffDays / stepA;
            return Math.Max(0, offset) <= Math.Min(lenA - 1, offset + lenB - 1);
        }

        var dA0 = dateA0.Date;
        var dB0 = dateB0.Date;
        for (var ka = 0; ka < lenA; ka++)
        {
            var da = dA0.AddDays(ka * stepA);
            for (var kb = 0; kb < lenB; kb++)
            {
                if (da == dB0.AddDays(kb * stepB))
                    return true;
            }
        }

        return false;
    }

    internal static bool PlacementsConflict(
        Individual ind,
        SlotTracker a,
        DomainValue domA,
        SlotTracker b,
        DomainValue domB,
        LocalQueryCache? cache = null)
    {
        var gsA = a.ScheduleSlot.GroupSubject;
        var gsB = b.ScheduleSlot.GroupSubject;
        if (gsA.Id == gsB.Id && a.SeriesId == b.SeriesId)
            return false;

        var (canConflict, sharedCluster) = ResolvePairConflictRelation(gsA, gsB);
        if (!canConflict)
            return false;

        var samePair = domA.PairNumber == domB.PairNumber;
        if (!sharedCluster && !samePair)
            return false;

        var activeCache = cache != null && ReferenceEquals(cache.Ind, ind) ? cache : null;
        var lenA = SeriesLength(ind, a, activeCache);
        var stepA = Math.Max(1, a.WeekShift) * 7;
        var lenB = SeriesLength(ind, b, activeCache);
        var stepB = Math.Max(1, b.WeekShift) * 7;

        return SeriesDatesOverlap(domA.Date.Date, lenA, stepA, domB.Date.Date, lenB, stepB);
    }

    internal static bool HasTwoHopEscape(
        Individual ind,
        SlotTracker moverU,
        DomainValue targetDomU,
        SlotTracker blockerB,
        LocalQueryCache? cache = null)
    {
        var activeCache = cache != null && ReferenceEquals(cache.Ind, ind) ? cache : null;
        var gsU = moverU.ScheduleSlot.GroupSubject;
        var gsB = blockerB.ScheduleSlot.GroupSubject;
        var ignoreU = (gsU.Id, moverU.SeriesId);
        var sameSeries = gsU.Id == gsB.Id && moverU.SeriesId == blockerB.SeriesId;

        var (canConflict, sharedCluster) = sameSeries
            ? (false, false)
            : ResolvePairConflictRelation(gsU, gsB);
        var lenU = canConflict ? SeriesLength(ind, moverU, activeCache) : 0;
        var stepU = Math.Max(1, moverU.WeekShift) * 7;
        var lenB = canConflict ? SeriesLength(ind, blockerB, activeCache) : 0;
        var stepB = Math.Max(1, blockerB.WeekShift) * 7;
        var uDate0 = targetDomU.Date.Date;
        var uPair = targetDomU.PairNumber;

        foreach (var db in blockerB.AvailableDomains)
        {
            if (blockerB.IsAssigned &&
                db.Date.Date == blockerB.ScheduleSlot.Date.Date &&
                db.PairNumber == blockerB.ScheduleSlot.PairNumber)
            {
                continue;
            }
            if (canConflict &&
                (sharedCluster || uPair == db.PairNumber) &&
                SeriesDatesOverlap(uDate0, lenU, stepU, db.Date.Date, lenB, stepB))
            {
                continue;
            }
            if (HasZeroBlockers(ind, blockerB, db, ignoreSeries: ignoreU, cache: activeCache))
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
        List<SlotTracker> output,
        LocalQueryCache? cache)
    {
        for (var i = 0; i < output.Count; i++)
        {
            var existing = output[i];
            if (existing.ScheduleSlot.GroupSubject.Id == gsId && existing.SeriesId == seriesId)
                return false;
        }
        output.Add(FirstTrackerOfSeries(ind, member, cache));
        return true;
    }
}
