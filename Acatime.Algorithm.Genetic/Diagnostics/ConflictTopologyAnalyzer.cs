using AcaTime.Algorithm.Genetic.Models;
using AcaTime.Algorithm.Genetic.Models.Genetic;
using AcaTime.ScheduleCommon.Models.Calc;
using AcaTime.ScriptModels;

namespace AcaTime.Algorithm.Genetic.Diagnostics;

/// <summary>
/// Computes 1-hop and 2-hop causal conflict-chain topology (D0 free domains,
/// D1 2-hop ejectable/swappable domains, D>=2 multi-blocker coupled domains,
/// same-day peer congestion, and candidate-neighborhood internal unlocking).
///
/// This replaces blind aggregate state cards with the exact local swapability
/// structure of the assignment-conflict graph without mutating or cloning
/// the schedule.
/// </summary>
internal static class ConflictTopologyAnalyzer
{
    public static List<SeriesState> BuildSeriesStates(
        Individual individual,
        IReadOnlyDictionary<IScheduleSlot, double>? heatBySlot = null)
    {
        var teacherAtSlot = new Dictionary<(long TeacherId, DateTime Date, int Pair), HashSet<string>>();
        var teacherOnDate = new Dictionary<(long TeacherId, DateTime Date), HashSet<string>>();
        var groupAtSlot = new Dictionary<(long GroupId, DateTime Date, int Pair), List<(string SeriesKey, StudentLessonGroupDTO Group)>>();
        var groupOnDate = new Dictionary<(long GroupId, DateTime Date), HashSet<string>>();
        var clusterOnDate = new Dictionary<(long GroupId, DateTime Date), HashSet<string>>();
        var seriesLengthByKey = new Dictionary<string, int>();

        foreach (var tracker in individual.Slots.Values)
        {
            var slot = tracker.ScheduleSlot;
            var sKey = SnapshotWriter.SeriesKey(slot);
            seriesLengthByKey[sKey] = seriesLengthByKey.TryGetValue(sKey, out var len) ? len + 1 : 1;

            if (!tracker.IsAssigned)
                continue;

            var date = slot.Date.Date;
            var pair = slot.PairNumber;
            var teacherId = slot.GroupSubject.Teacher?.Id ?? 0;

            if (teacherId != 0)
            {
                var tSlotKey = (teacherId, date, pair);
                if (!teacherAtSlot.TryGetValue(tSlotKey, out var tSlotSet))
                    teacherAtSlot[tSlotKey] = tSlotSet = new HashSet<string>();
                tSlotSet.Add(sKey);

                var tDateKey = (teacherId, date);
                if (!teacherOnDate.TryGetValue(tDateKey, out var tDateSet))
                    teacherOnDate[tDateKey] = tDateSet = new HashSet<string>();
                tDateSet.Add(sKey);
            }

            var groups = slot.GroupSubject.Groups;
            if (groups == null)
                continue;

            foreach (var group in groups)
            {
                if (IsSyntheticOwnGroup(group))
                    continue;

                var gSlotKey = (group.Id, date, pair);
                if (!groupAtSlot.TryGetValue(gSlotKey, out var gSlotList))
                    groupAtSlot[gSlotKey] = gSlotList = new List<(string, StudentLessonGroupDTO)>();
                gSlotList.Add((sKey, group));

                var gDateKey = (group.Id, date);
                if (!groupOnDate.TryGetValue(gDateKey, out var gDateSet))
                    groupOnDate[gDateKey] = gDateSet = new HashSet<string>();
                gDateSet.Add(sKey);

                if (IsItcHardClusterGroup(group))
                {
                    if (!clusterOnDate.TryGetValue(gDateKey, out var cDateSet))
                        clusterOnDate[gDateKey] = cDateSet = new HashSet<string>();
                    cDateSet.Add(sKey);
                }
            }
        }

        var result = new List<SeriesState>();
        var stateByKey = new Dictionary<string, SeriesState>();
        var singleBlockerListByKey = new Dictionary<string, List<string>>();
        var canMoveIntoVacatedOf = new HashSet<(string MoverKey, string BlockerKey)>();

        var firsts = individual.Slots.Values.Where(x => x.IsFirstTrackerInSeries).ToList();
        if (firsts.Count == 0)
            firsts = individual.Slots.Values.ToList();
        var maxDomainSize = firsts.Select(x => x.AvailableDomains.Count).DefaultIfEmpty(0).Max();

        var seen = new HashSet<string>();
        var domainBlockers = new HashSet<string>();
        var uniqueBlockers = new HashSet<string>();
        var uniqueSingleBlockers = new HashSet<string>();
        var sameDayPeers = new HashSet<string>();

        foreach (var tracker in firsts)
        {
            var slot = tracker.ScheduleSlot;
            var seriesKey = SnapshotWriter.SeriesKey(slot);
            if (!seen.Add(seriesKey))
                continue;

            var teacherId = slot.GroupSubject.Teacher?.Id ?? 0;
            var groups = slot.GroupSubject.Groups ?? new List<StudentLessonGroupDTO>();
            var seriesLen = Math.Max(1, seriesLengthByKey.GetValueOrDefault(seriesKey, Math.Max(1, slot.LessonSeriesLength)));
            var stepDays = Math.Max(1, tracker.WeekShift) * 7;

            var conflictDegree = 0;
            sameDayPeers.Clear();

            if (tracker.IsAssigned)
            {
                var curDate0 = slot.Date.Date;
                var curPair = slot.PairNumber;

                if (teacherId != 0 &&
                    teacherAtSlot.TryGetValue((teacherId, curDate0, curPair), out var tCurSlot))
                {
                    conflictDegree += Math.Max(0, tCurSlot.Count - 1);
                }

                foreach (var group in groups)
                {
                    if (IsSyntheticOwnGroup(group))
                        continue;
                    if (groupAtSlot.TryGetValue((group.Id, curDate0, curPair), out var gCurSlot))
                    {
                        var gConflicts = 0;
                        foreach (var (otherKey, otherGroup) in gCurSlot)
                        {
                            if (otherKey != seriesKey && GroupsConflict(group, otherGroup))
                                gConflicts++;
                        }
                        conflictDegree += gConflicts;
                    }
                }

                for (var k = 0; k < seriesLen; k++)
                {
                    var d = curDate0.AddDays(k * stepDays);
                    if (teacherId != 0 && teacherOnDate.TryGetValue((teacherId, d), out var tPeers))
                    {
                        foreach (var otherKey in tPeers)
                            if (otherKey != seriesKey)
                                sameDayPeers.Add(otherKey);
                    }
                    foreach (var group in groups)
                    {
                        if (IsSyntheticOwnGroup(group))
                            continue;
                        if (groupOnDate.TryGetValue((group.Id, d), out var gPeers))
                        {
                            foreach (var otherKey in gPeers)
                                if (otherKey != seriesKey)
                                    sameDayPeers.Add(otherKey);
                        }
                    }
                }
            }

            var freeDomains = 0;
            var singleBlockerDomains = 0;
            var multiBlockerDomains = 0;
            var minBlockers = int.MaxValue;
            var altDomainCount = 0;

            uniqueBlockers.Clear();
            uniqueSingleBlockers.Clear();
            var singleBlockersForSeries = new List<string>();

            foreach (var dom in tracker.AvailableDomains)
            {
                var domDate0 = dom.Date.Date;
                var domPair = dom.PairNumber;
                if (tracker.IsAssigned && domDate0 == slot.Date.Date && domPair == slot.PairNumber)
                    continue;

                altDomainCount++;
                domainBlockers.Clear();

                for (var k = 0; k < seriesLen; k++)
                {
                    var d = domDate0.AddDays(k * stepDays);
                    if (teacherId != 0 &&
                        teacherAtSlot.TryGetValue((teacherId, d, domPair), out var tOcc))
                    {
                        foreach (var otherKey in tOcc)
                            if (otherKey != seriesKey)
                                domainBlockers.Add(otherKey);
                    }

                    foreach (var group in groups)
                    {
                        if (IsSyntheticOwnGroup(group))
                            continue;
                        if (groupAtSlot.TryGetValue((group.Id, d, domPair), out var gOcc))
                        {
                            foreach (var (otherKey, otherGroup) in gOcc)
                            {
                                if (otherKey != seriesKey && GroupsConflict(group, otherGroup))
                                    domainBlockers.Add(otherKey);
                            }
                        }
                        if (IsItcHardClusterGroup(group) &&
                            clusterOnDate.TryGetValue((group.Id, d), out var cOcc))
                        {
                            foreach (var otherKey in cOcc)
                                if (otherKey != seriesKey)
                                    domainBlockers.Add(otherKey);
                        }
                    }
                }

                var bCount = domainBlockers.Count;
                if (bCount < minBlockers)
                    minBlockers = bCount;

                if (bCount == 0)
                {
                    freeDomains++;
                }
                else if (bCount == 1)
                {
                    singleBlockerDomains++;
                    var onlyBlocker = domainBlockers.First();
                    singleBlockersForSeries.Add(onlyBlocker);
                    uniqueSingleBlockers.Add(onlyBlocker);
                    uniqueBlockers.Add(onlyBlocker);
                    canMoveIntoVacatedOf.Add((seriesKey, onlyBlocker));
                }
                else
                {
                    multiBlockerDomains++;
                    foreach (var b in domainBlockers)
                        uniqueBlockers.Add(b);
                }
            }

            if (altDomainCount == 0)
                minBlockers = 0;

            singleBlockerListByKey[seriesKey] = singleBlockersForSeries;

            var heat = heatBySlot != null && heatBySlot.TryGetValue(slot, out var hVal) ? hVal : 0d;
            var effectiveConflict = conflictDegree > 0 ? conflictDegree : sameDayPeers.Count;

            var state = new SeriesState
            {
                SeriesKey = seriesKey,
                Date = slot.Date,
                Pair = slot.PairNumber,
                ClassroomId = slot.Classroom?.Id,
                Assigned = tracker.IsAssigned,
                DomainSize = tracker.AvailableDomains.Count,
                Heat = heat,
                ConflictDegree = effectiveConflict,
                StructuralScore = effectiveConflict + Math.Max(0, maxDomainSize - tracker.AvailableDomains.Count),
                IsFirst = tracker.IsFirstTrackerInSeries,
                IsLowDaysDanger = tracker.IsLowDaysDanger,
                FreeDomainCount = freeDomains,
                SingleBlockerDomainCount = singleBlockerDomains,
                MultiBlockerDomainCount = multiBlockerDomains,
                UniqueBlockerCount = uniqueBlockers.Count,
                SameDayPeerCount = sameDayPeers.Count,
                MinBlockers = minBlockers,
                SingleBlockerSeriesKeys = uniqueSingleBlockers.OrderBy(x => x, StringComparer.Ordinal).Take(16).ToList()
            };

            result.Add(state);
            stateByKey[seriesKey] = state;
        }

        // Pass 2: 2-hop augmenting path check (D1 EjectableDomainCount).
        // A 1-blocker domain of S blocked by B is 2-hop ejectable if:
        //   (a) B itself has at least one 0-blocker free domain (D0(B) > 0), OR
        //   (b) B can move into a domain where S was B's only blocker (closed 2-cycle swap).
        foreach (var state in result)
        {
            if (!singleBlockerListByKey.TryGetValue(state.SeriesKey, out var blockers) || blockers.Count == 0)
                continue;

            var ejectable = 0;
            foreach (var blockerKey in blockers)
            {
                var hasOpenPath = stateByKey.TryGetValue(blockerKey, out var blockerState) &&
                                  blockerState.FreeDomainCount > 0;
                var hasSwapCycle = canMoveIntoVacatedOf.Contains((blockerKey, state.SeriesKey));
                if (hasOpenPath || hasSwapCycle)
                    ejectable++;
            }
            state.EjectableDomainCount = ejectable;
        }

        return result;
    }

    internal static bool IsSyntheticOwnGroup(StudentLessonGroupDTO group) =>
        (group.Id >= 2_000_000 && group.Id < 3_000_000) ||
        (group.Name != null && group.Name.StartsWith("own#", StringComparison.Ordinal));

    internal static bool IsItcHardClusterGroup(StudentLessonGroupDTO group) =>
        group.Id >= 3_000_000 ||
        (group.Name != null &&
         (group.Name.StartsWith("cluSA#", StringComparison.Ordinal) ||
          group.Name.StartsWith("cluNO#", StringComparison.Ordinal)));

    internal static bool GroupsConflict(StudentLessonGroupDTO a, StudentLessonGroupDTO b)
    {
        if (a.Id != b.Id)
            return false;
        if (!a.SubgroupVariantId.HasValue || !b.SubgroupVariantId.HasValue)
            return true;
        return a.SubgroupVariantId != b.SubgroupVariantId || a.SubgroupId == b.SubgroupId;
    }
}
