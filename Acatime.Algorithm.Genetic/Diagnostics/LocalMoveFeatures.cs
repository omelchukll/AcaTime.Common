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

    internal static (float[][] PreNodes, float[][] Actions) ExtractForCandidates(
        Individual ind,
        SlotTracker targetU,
        IReadOnlyList<(int Tier, DomainValue Domain, List<SlotTracker> Blockers)> ordered,
        bool trustTierForTwoHop = false,
        int maxNodes = MaxNodes,
        LocalQueryCache? queryCache = null,
        IReadOnlyDictionary<(DateTime Date, int Pair), List<SlotTracker>>? preScreenedBlockers = null)
    {
        var activeCache = queryCache != null && ReferenceEquals(queryCache.Ind, ind) ? queryCache : null;
        if (activeCache == null)
            ind.EnsureConflictIndexes();

        var blockerKeys = new HashSet<(long GsId, int? SeriesId)>();
        var blockerAltDoms = new Dictionary<(long GsId, int? SeriesId), List<DomainValue>>();
        var nodes = CollectLocalNodesCore(ind, targetU, maxNodes, blockerKeys, blockerAltDoms, activeCache, preScreenedBlockers);

        var tierCache = activeCache != null
            ? activeCache.TierCache
            : new Dictionary<(long GsId, int? SeriesId), (int D0, int D1, int D2)>(maxNodes + 8);
        var preNodes = ExtractSubgraphCore(ind, targetU, nodes, blockerKeys, blockerAltDoms, tierCache, activeCache);

        var actions = new float[ordered.Count][];
        if (ordered.Count == 0)
            return (preNodes, actions);

        var batchCache = new ActionBatchCache(ind, targetU, tierCache, activeCache);
        for (var k = 0; k < ordered.Count; k++)
        {
            var (tier, dom, blockers) = ordered[k];
            bool? knownTwoHop = trustTierForTwoHop ? (tier == 0) : null;
            actions[k] = ExtractActionCore(ind, targetU, dom, blockers, knownTwoHop, batchCache);
        }

        return (preNodes, actions);
    }

    internal static List<SlotTracker> CollectLocalNodes(
        Individual ind,
        SlotTracker targetU,
        int maxNodes = MaxNodes)
    {
        ind.EnsureConflictIndexes();
        return CollectLocalNodesCore(ind, targetU, maxNodes, blockerKeys: null, blockerAltDoms: null, queryCache: null, preScreenedBlockers: null);
    }

    private static List<SlotTracker> CollectLocalNodesCore(
        Individual ind,
        SlotTracker targetU,
        int maxNodes,
        HashSet<(long GsId, int? SeriesId)>? blockerKeys,
        Dictionary<(long GsId, int? SeriesId), List<DomainValue>>? blockerAltDoms,
        LocalQueryCache? queryCache,
        IReadOnlyDictionary<(DateTime Date, int Pair), List<SlotTracker>>? preScreenedBlockers)
    {
        var byTeacher = queryCache?.ByTeacher ?? ind.assignedSlotsByTeacherDate;
        var byGroup = queryCache?.ByGroup ?? ind.assignedSlotsByGroupDate;

        var nodes = new List<SlotTracker>(Math.Min(maxNodes, 16)) { targetU };
        var uGs = targetU.ScheduleSlot.GroupSubject;
        var seen = new HashSet<(long GsId, int? SeriesId)> { (uGs.Id, targetU.SeriesId) };

        var blockers = new List<SlotTracker>();
        var buf = new List<SlotTracker>();
        var curDate = targetU.ScheduleSlot.Date.Date;
        var curPair = targetU.ScheduleSlot.PairNumber;

        foreach (var dom in targetU.AvailableDomains)
        {
            var domDate = dom.Date.Date;
            var domPair = dom.PairNumber;
            if (targetU.IsAssigned && domDate == curDate && domPair == curPair)
                continue;
            IReadOnlyList<SlotTracker> foundBlockers;
            if (preScreenedBlockers != null && preScreenedBlockers.TryGetValue((domDate, domPair), out var cachedBlockers))
            {
                foundBlockers = cachedBlockers;
            }
            else
            {
                LocalConflictQueries.FindBlockersForDomain(ind, targetU, dom, 8, buf, cache: queryCache);
                foundBlockers = buf;
            }
            for (var bi = 0; bi < foundBlockers.Count; bi++)
            {
                var b = foundBlockers[bi];
                var key = (b.ScheduleSlot.GroupSubject.Id, b.SeriesId);
                blockerKeys?.Add(key);
                if (blockerAltDoms != null)
                {
                    if (!blockerAltDoms.TryGetValue(key, out var list))
                        blockerAltDoms[key] = list = new List<DomainValue>();
                    list.Add(dom);
                }
                if (seen.Add(key))
                    blockers.Add(b);
            }
        }

        var peers = new List<SlotTracker>();
        if (targetU.IsAssigned)
        {
            var uTeacherId = uGs.Teacher?.Id ?? 0;
            if (uTeacherId != 0 &&
                byTeacher.TryGetValue(uTeacherId, out var tDates) &&
                tDates.TryGetValue(curDate, out var tSet))
            {
                foreach (var t in tSet)
                {
                    if (!t.IsAssigned) continue;
                    var ft = LocalConflictQueries.FirstTrackerOfSeries(ind, t, queryCache);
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
                    if (!byGroup.TryGetValue(group.Id, out var gDates) ||
                        !gDates.TryGetValue(curDate, out var gSet))
                        continue;
                    var isCluster = ConflictTopologyAnalyzer.IsItcHardClusterGroup(group);
                    var alwaysMatches = isCluster || !group.SubgroupVariantId.HasValue;
                    foreach (var t in gSet)
                    {
                        if (!t.IsAssigned) continue;
                        var otherGroups = t.ScheduleSlot.GroupSubject.Groups;
                        if (otherGroups == null) continue;
                        var matches = alwaysMatches;
                        if (!matches)
                        {
                            foreach (var og in otherGroups)
                            {
                                if (ConflictTopologyAnalyzer.GroupsConflict(group, og))
                                {
                                    matches = true;
                                    break;
                                }
                            }
                        }
                        if (!matches) continue;
                        var ft = LocalConflictQueries.FirstTrackerOfSeries(ind, t, queryCache);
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

        return ExtractSubgraphCore(ind, targetU, nodes, blockerKeys, blockerAltDoms, tierCache: null, queryCache: null);
    }

    private static float[][] ExtractSubgraphCore(
        Individual ind,
        SlotTracker targetU,
        IReadOnlyList<SlotTracker> nodes,
        HashSet<(long GsId, int? SeriesId)> blockerKeys,
        Dictionary<(long GsId, int? SeriesId), List<DomainValue>> blockerAltDoms,
        Dictionary<(long GsId, int? SeriesId), (int D0, int D1, int D2)>? tierCache,
        LocalQueryCache? queryCache)
    {
        var uGs = targetU.ScheduleSlot.GroupSubject;
        var uKey = (uGs.Id, targetU.SeriesId);
        var uTeacherId = uGs.Teacher?.Id ?? 0;
        var uDate0 = targetU.ScheduleSlot.Date.Date;
        var uLen = LocalConflictQueries.SeriesLength(ind, targetU, queryCache);
        var uStep = Math.Max(1, targetU.WeekShift) * 7;

        var twoCycleKeys = new HashSet<(long GsId, int? SeriesId)>();
        foreach (var v in nodes)
        {
            var vGs = v.ScheduleSlot.GroupSubject;
            var vKey = (vGs.Id, v.SeriesId);
            if (!blockerAltDoms.TryGetValue(vKey, out var uDomsForV))
                continue;

            var (canConflict, sharedCluster) = vKey == uKey
                ? (false, false)
                : LocalConflictQueries.ResolvePairConflictRelation(uGs, vGs);
            var vLen = LocalConflictQueries.SeriesLength(ind, v, queryCache);
            var vStep = Math.Max(1, v.WeekShift) * 7;

            var isCycle = false;
            foreach (var db in v.AvailableDomains)
            {
                var dbDate = db.Date.Date;
                var dbPair = db.PairNumber;
                if (v.IsAssigned && dbDate == v.ScheduleSlot.Date.Date && dbPair == v.ScheduleSlot.PairNumber)
                    continue;

                var hasNonConflictingDu = false;
                if (!canConflict)
                {
                    hasNonConflictingDu = uDomsForV.Count > 0;
                }
                else
                {
                    for (var ui = 0; ui < uDomsForV.Count; ui++)
                    {
                        var du = uDomsForV[ui];
                        if ((!sharedCluster && du.PairNumber != dbPair) ||
                            !LocalConflictQueries.SeriesDatesOverlap(du.Date.Date, uLen, uStep, dbDate, vLen, vStep))
                        {
                            hasNonConflictingDu = true;
                            break;
                        }
                    }
                }
                if (!hasNonConflictingDu)
                    continue;

                if (LocalConflictQueries.HasZeroBlockers(ind, v, db, ignoreSeries: uKey, cache: queryCache))
                {
                    isCycle = true;
                    break;
                }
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
                                 SeriesAppearsOnDate(ind, v, uDate0, queryCache);

            var sameGroupDay = !isTarget && targetU.IsAssigned && v.IsAssigned &&
                               SharesGroup(uGs.Groups, vGs.Groups) &&
                               SeriesAppearsOnDate(ind, v, uDate0, queryCache);

            var seriesLen = LocalConflictQueries.SeriesLength(ind, v, queryCache);
            var (d0, d1, d2) = GetOrCountDomainTiers(ind, v, tierCache, queryCache);

            var (tLoad, tGap) = v.IsAssigned && vTeacherId != 0
                ? TeacherDayLoadAndGap(ind, vTeacherId, vDate0, ignoreSeries: null, queryCache)
                : (0, false);

            var (gLoad, gGap) = v.IsAssigned
                ? MaxGroupDayLoadAndGap(ind, vGs.Groups, vDate0, ignoreSeries: null, queryCache)
                : (0, false);

            var cellSummary = v.IsAssigned
                ? ind.GetSeriesSlotHeatSummary(vGs.Id, vDate0, v.ScheduleSlot.PairNumber)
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
        return ExtractActionCore(ind, targetU, targetDom, blockers, knownTwoHop: null, cache: null);
    }

    private sealed class ActionBatchCache
    {
        public readonly GroupSubjectDTO UGs;
        public readonly (long GsId, int? SeriesId) UKey;
        public readonly DateTime SrcDate;
        public readonly int SrcPair;
        public readonly long UTeacherId;
        public readonly int SrcMaxGroupLoad;
        public readonly int USeriesLen;
        public readonly int StepDays;
        public readonly int UGroupCount;
        public readonly LocalQueryCache? QueryCache;
        public readonly Dictionary<(long GsId, int? SeriesId), (int D0, int D1, int D2)> TierCache;
        public readonly Dictionary<(long GsId, DateTime Date, int Pair), (double TeacherSigned, double TeacherNeg, double GroupSigned, double GroupNeg, double OtherSigned, double OtherNeg)> BlockerCellCache = new();
        public readonly Dictionary<(DateTime DestDate, bool SameDay), (int DestTLoad, int DestGLoad, (double TeacherSigned, double TeacherNeg, double GroupSigned, double GroupNeg, double OtherSigned, double OtherNeg) DestCell, float Ge3Frac)> DestDayCache = new();
        public bool HasSrcEmpty;
        public bool SrcTeacherEmpty;
        public bool SrcGroupEmpty;

        public ActionBatchCache(
            Individual ind,
            SlotTracker targetU,
            Dictionary<(long GsId, int? SeriesId), (int D0, int D1, int D2)> tierCache,
            LocalQueryCache? queryCache)
        {
            UGs = targetU.ScheduleSlot.GroupSubject;
            UKey = (UGs.Id, targetU.SeriesId);
            SrcDate = targetU.ScheduleSlot.Date.Date;
            SrcPair = targetU.ScheduleSlot.PairNumber;
            UTeacherId = UGs.Teacher?.Id ?? 0;
            TierCache = tierCache;
            QueryCache = queryCache;

            SrcMaxGroupLoad = targetU.IsAssigned
                ? MaxGroupDayLoadAndGap(ind, UGs.Groups, SrcDate, ignoreSeries: null, queryCache).Load
                : 0;
            USeriesLen = Math.Max(1, LocalConflictQueries.SeriesLength(ind, targetU, queryCache));
            StepDays = Math.Max(1, targetU.WeekShift) * 7;

            var uGroupCount = 0;
            if (UGs.Groups != null)
            {
                foreach (var g in UGs.Groups)
                {
                    if (!ConflictTopologyAnalyzer.IsSyntheticOwnGroup(g) &&
                        !ConflictTopologyAnalyzer.IsItcHardClusterGroup(g))
                        uGroupCount++;
                }
            }
            UGroupCount = uGroupCount;
        }

        public (bool TeacherEmpty, bool GroupEmpty) GetSrcEmpty(Individual ind, SlotTracker targetU)
        {
            if (HasSrcEmpty)
                return (SrcTeacherEmpty, SrcGroupEmpty);

            if (targetU.IsAssigned && UTeacherId != 0)
            {
                var (srcTLoad, _) = TeacherDayLoadAndGap(ind, UTeacherId, SrcDate, ignoreSeries: null, QueryCache);
                SrcTeacherEmpty = srcTLoad == 1;
            }
            if (targetU.IsAssigned && UGs.Groups != null)
            {
                foreach (var g in UGs.Groups)
                {
                    if (ConflictTopologyAnalyzer.IsSyntheticOwnGroup(g) ||
                        ConflictTopologyAnalyzer.IsItcHardClusterGroup(g))
                        continue;
                    var (gLoad, _) = GroupDayLoadAndGap(ind, g.Id, SrcDate, ignoreSeries: null, QueryCache);
                    if (gLoad == 1)
                    {
                        SrcGroupEmpty = true;
                        break;
                    }
                }
            }
            HasSrcEmpty = true;
            return (SrcTeacherEmpty, SrcGroupEmpty);
        }
    }

    private static float[] ExtractActionCore(
        Individual ind,
        SlotTracker targetU,
        DomainValue targetDom,
        IReadOnlyList<SlotTracker> blockers,
        bool? knownTwoHop,
        ActionBatchCache? cache)
    {
        var qCache = cache?.QueryCache;
        var uGs = cache?.UGs ?? targetU.ScheduleSlot.GroupSubject;
        var uKey = cache?.UKey ?? (uGs.Id, targetU.SeriesId);
        var srcDate = cache?.SrcDate ?? targetU.ScheduleSlot.Date.Date;
        var destDate = targetDom.Date.Date;
        var sameDay = targetU.IsAssigned && destDate == srcDate;
        var uTeacherId = cache?.UTeacherId ?? (uGs.Teacher?.Id ?? 0);

        var hasTwoHop = blockers.Count == 1 &&
                        (knownTwoHop ?? LocalConflictQueries.HasTwoHopEscape(ind, targetU, targetDom, blockers[0], qCache));

        float blocker0D0Norm = 0f;
        float blocker0NegHeat = 0f;
        if (blockers.Count >= 1)
        {
            var b0 = blockers[0];
            var (bd0, _, _) = GetOrCountDomainTiers(ind, b0, cache?.TierCache, qCache);
            blocker0D0Norm = ClampF(Math.Min(bd0, 20) / 20f, 0f, 1f);
            if (b0.IsAssigned)
            {
                var b0GsId = b0.ScheduleSlot.GroupSubject.Id;
                var b0Date = b0.ScheduleSlot.Date.Date;
                var b0Pair = b0.ScheduleSlot.PairNumber;
                (double TeacherSigned, double TeacherNeg, double GroupSigned, double GroupNeg, double OtherSigned, double OtherNeg) bs;
                if (cache != null)
                {
                    if (!cache.BlockerCellCache.TryGetValue((b0GsId, b0Date, b0Pair), out bs))
                    {
                        bs = ind.GetSeriesSlotHeatSummary(b0GsId, b0Date, b0Pair);
                        cache.BlockerCellCache[(b0GsId, b0Date, b0Pair)] = bs;
                    }
                }
                else
                {
                    bs = ind.GetSeriesSlotHeatSummary(b0GsId, b0Date, b0Pair);
                }
                blocker0NegHeat = ClampF((float)((bs.TeacherNeg + bs.GroupNeg) / 1000.0), 0f, 10f);
            }
        }

        int destTLoad;
        int destGLoad;
        (double TeacherSigned, double TeacherNeg, double GroupSigned, double GroupNeg, double OtherSigned, double OtherNeg) destCell;
        float destGroupGe3Frac;
        var uSeriesLen = cache?.USeriesLen ?? Math.Max(1, LocalConflictQueries.SeriesLength(ind, targetU, qCache));
        var stepDays = cache?.StepDays ?? (Math.Max(1, targetU.WeekShift) * 7);

        if (cache != null && cache.DestDayCache.TryGetValue((destDate, sameDay), out var dayStats))
        {
            destTLoad = dayStats.DestTLoad;
            destGLoad = dayStats.DestGLoad;
            destCell = ind.HasCheapEngine
                ? dayStats.DestCell
                : ind.GetSeriesSlotHeatSummary(uGs.Id, destDate, targetDom.PairNumber);
            destGroupGe3Frac = dayStats.Ge3Frac;
        }
        else
        {
            destTLoad = uTeacherId != 0
                ? TeacherDayLoadAndGap(ind, uTeacherId, destDate, sameDay ? uKey : null, qCache).Load
                : 0;
            destGLoad = MaxGroupDayLoadAndGap(ind, uGs.Groups, destDate, sameDay ? uKey : null, qCache).Load;
            destCell = ind.GetSeriesSlotHeatSummary(uGs.Id, destDate, targetDom.PairNumber);

            var ge3Weeks = 0;
            var ge3Ignore = sameDay ? uKey : ((long GsId, int? SeriesId)?)null;
            for (var k = 0; k < uSeriesLen; k++)
            {
                var d = destDate.AddDays(k * stepDays);
                if (MaxGroupDayLoadAndGap(ind, uGs.Groups, d, ge3Ignore, qCache).Load >= 3)
                    ge3Weeks++;
            }
            destGroupGe3Frac = ClampF(ge3Weeks / (float)uSeriesLen, 0f, 1f);

            if (cache != null)
                cache.DestDayCache[(destDate, sameDay)] = (destTLoad, destGLoad, destCell, destGroupGe3Frac);
        }

        var srcTeacherEmpty = false;
        var srcGroupEmpty = false;
        if (!sameDay && targetU.IsAssigned)
        {
            if (cache != null)
            {
                (srcTeacherEmpty, srcGroupEmpty) = cache.GetSrcEmpty(ind, targetU);
            }
            else
            {
                if (uTeacherId != 0)
                {
                    var (srcTLoad, _) = TeacherDayLoadAndGap(ind, uTeacherId, srcDate, ignoreSeries: null, qCache);
                    srcTeacherEmpty = srcTLoad == 1;
                }
                if (uGs.Groups != null)
                {
                    foreach (var g in uGs.Groups)
                    {
                        if (ConflictTopologyAnalyzer.IsSyntheticOwnGroup(g) ||
                            ConflictTopologyAnalyzer.IsItcHardClusterGroup(g))
                            continue;
                        var (gLoad, _) = GroupDayLoadAndGap(ind, g.Id, srcDate, ignoreSeries: null, qCache);
                        if (gLoad == 1)
                        {
                            srcGroupEmpty = true;
                            break;
                        }
                    }
                }
            }
        }

        var teacherPlugsGap = uTeacherId != 0 &&
                              TeacherPlugsGap(ind, uTeacherId, destDate, targetDom.PairNumber, sameDay ? uKey : null, qCache);
        var groupPlugsGap = GroupPlugsGap(ind, uGs.Groups, destDate, targetDom.PairNumber, sameDay ? uKey : null, qCache);

        var srcMaxGroupLoad = cache?.SrcMaxGroupLoad ??
                              (targetU.IsAssigned ? MaxGroupDayLoadAndGap(ind, uGs.Groups, srcDate, ignoreSeries: null, qCache).Load : 0);

        var blocker0SharesGroup = blockers.Count >= 1 &&
                                  SharesGroup(uGs.Groups, blockers[0].ScheduleSlot.GroupSubject.Groups);

        int uGroupCount;
        if (cache != null)
        {
            uGroupCount = cache.UGroupCount;
        }
        else
        {
            uGroupCount = 0;
            if (uGs.Groups != null)
            {
                foreach (var g in uGs.Groups)
                {
                    if (!ConflictTopologyAnalyzer.IsSyntheticOwnGroup(g) &&
                        !ConflictTopologyAnalyzer.IsItcHardClusterGroup(g))
                        uGroupCount++;
                }
            }
        }

        return new[]
        {
            DayOfWeekNorm(destDate),
            ClampF(targetDom.PairNumber / 8f, 0f, 2f),
            ClampF((targetDom.PairNumber - (cache?.SrcPair ?? targetU.ScheduleSlot.PairNumber)) / 8f, -2f, 2f),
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

    private static (int D0, int D1, int D2) GetOrCountDomainTiers(
        Individual ind,
        SlotTracker v,
        Dictionary<(long GsId, int? SeriesId), (int D0, int D1, int D2)>? tierCache,
        LocalQueryCache? queryCache)
    {
        if (tierCache == null)
            return CountDomainTiers(ind, v, queryCache);
        var key = (v.ScheduleSlot.GroupSubject.Id, v.SeriesId);
        if (!tierCache.TryGetValue(key, out var val))
        {
            val = CountDomainTiers(ind, v, queryCache);
            tierCache[key] = val;
        }
        return val;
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

    private static (int D0, int D1, int D2) CountDomainTiers(
        Individual ind,
        SlotTracker v,
        LocalQueryCache? queryCache = null)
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
            LocalConflictQueries.FindBlockersForDomain(ind, v, dom, 2, buf, cache: queryCache);
            if (buf.Count == 0) d0++;
            else if (buf.Count == 1) d1++;
            else d2++;

            if (++checkedDoms >= DomainCheckCap)
                break;
        }
        return (d0, d1, d2);
    }

    private static bool SeriesAppearsOnDate(
        Individual ind,
        SlotTracker first,
        DateTime date,
        LocalQueryCache? queryCache = null)
    {
        var len = LocalConflictQueries.SeriesLength(ind, first, queryCache);
        if (len <= 0)
            return false;
        var stepDays = Math.Max(1, first.WeekShift) * 7;
        var d0 = first.ScheduleSlot.Date.Date;
        var diff = (date.Date - d0).Days;
        return diff >= 0 && diff % stepDays == 0 && diff / stepDays < len;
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
        (long GsId, int? SeriesId)? ignoreSeries,
        LocalQueryCache? queryCache = null)
    {
        if (ignoreSeries == null && queryCache != null &&
            queryCache.TeacherLoadGap.TryGetValue((teacherId, date), out var cached))
        {
            return cached;
        }

        var byTeacher = queryCache?.ByTeacher ?? ind.assignedSlotsByTeacherDate;
        var res = (!byTeacher.TryGetValue(teacherId, out var tDates) || !tDates.TryGetValue(date, out var set))
            ? (0, false)
            : ComputeLoadAndGap(set, ignoreSeries);

        if (ignoreSeries == null && queryCache != null)
            queryCache.TeacherLoadGap[(teacherId, date)] = res;
        return res;
    }

    private static (int Load, bool HasGap) MaxGroupDayLoadAndGap(
        Individual ind,
        List<StudentLessonGroupDTO>? groups,
        DateTime date,
        (long GsId, int? SeriesId)? ignoreSeries,
        LocalQueryCache? queryCache = null)
    {
        if (groups == null) return (0, false);
        var maxLoad = 0;
        var anyGap = false;
        foreach (var g in groups)
        {
            if (ConflictTopologyAnalyzer.IsSyntheticOwnGroup(g) ||
                ConflictTopologyAnalyzer.IsItcHardClusterGroup(g))
                continue;
            var (load, gap) = GroupDayLoadAndGap(ind, g.Id, date, ignoreSeries, queryCache);
            if (load > maxLoad) maxLoad = load;
            if (gap) anyGap = true;
        }
        return (maxLoad, anyGap);
    }

    private static (int Load, bool HasGap) GroupDayLoadAndGap(
        Individual ind,
        long groupId,
        DateTime date,
        (long GsId, int? SeriesId)? ignoreSeries,
        LocalQueryCache? queryCache = null)
    {
        if (ignoreSeries == null && queryCache != null &&
            queryCache.GroupLoadGap.TryGetValue((groupId, date), out var cached))
        {
            return cached;
        }

        var byGroup = queryCache?.ByGroup ?? ind.assignedSlotsByGroupDate;
        var res = (!byGroup.TryGetValue(groupId, out var gDates) || !gDates.TryGetValue(date, out var set))
            ? (0, false)
            : ComputeLoadAndGap(set, ignoreSeries);

        if (ignoreSeries == null && queryCache != null)
            queryCache.GroupLoadGap[(groupId, date)] = res;
        return res;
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
        (long GsId, int? SeriesId)? ignoreSeries,
        LocalQueryCache? queryCache = null)
    {
        var byTeacher = queryCache?.ByTeacher ?? ind.assignedSlotsByTeacherDate;
        if (!byTeacher.TryGetValue(teacherId, out var tDates) ||
            !tDates.TryGetValue(date, out var set))
            return false;
        return SetPlugsGap(set, destPair, ignoreSeries);
    }

    private static bool GroupPlugsGap(
        Individual ind,
        List<StudentLessonGroupDTO>? groups,
        DateTime date,
        int destPair,
        (long GsId, int? SeriesId)? ignoreSeries,
        LocalQueryCache? queryCache = null)
    {
        if (groups == null) return false;
        var byGroup = queryCache?.ByGroup ?? ind.assignedSlotsByGroupDate;
        foreach (var g in groups)
        {
            if (ConflictTopologyAnalyzer.IsSyntheticOwnGroup(g) ||
                ConflictTopologyAnalyzer.IsItcHardClusterGroup(g))
                continue;
            if (!byGroup.TryGetValue(g.Id, out var gDates) ||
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
