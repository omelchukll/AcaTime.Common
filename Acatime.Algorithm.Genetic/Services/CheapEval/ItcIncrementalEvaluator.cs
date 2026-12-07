using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using AcaTime.Algorithm.Genetic.Models;
using AcaTime.Algorithm.Genetic.Models.Genetic;
using AcaTime.ScheduleCommon.Models.Calc;
using Microsoft.Extensions.Logging;

namespace AcaTime.Algorithm.Genetic.Services.CheapEval;

internal enum ItcPairType : byte
{
    SameStart = 0,
    SameTime = 1,
    DifferentTime = 2,
    SameDays = 3,
    DifferentDays = 4,
    SameWeeks = 5,
    DifferentWeeks = 6,
    NotOverlap = 7,
    Overlap = 8,
    Precedence = 9,
    WorkDay = 10,
    MinGap = 11,
    SameAttendees = 12,
    SameRoom = 13,
    DifferentRoom = 14,
}

/// <summary>
/// Незмінна компактна модель ITC-2019 інстансу (завантажується з meta.json один раз
/// та безпечно розділяється всіма клонами й гілками).
/// </summary>
internal sealed class ItcProblemModel
{
    private readonly record struct RoomUnavail(uint DaysMask, int Start, int End, uint WeeksMask);
    private sealed record CachedModel(DateTime LastWriteUtc, long Length, ItcProblemModel Model);

    private static readonly ConcurrentDictionary<string, CachedModel> s_cache = new();

    internal int NrDays { get; private set; }
    internal int NrWeeks { get; private set; }
    internal int TotalDays { get; private set; }
    internal int SlotsPerDay { get; private set; }
    internal DateTime BaseDate { get; private set; }
    internal int[] Starts { get; private set; } = Array.Empty<int>();
    internal Dictionary<int, int> PairByStart { get; private set; } = new();

    internal long WeightTime { get; private set; }
    internal long WeightRoom { get; private set; }
    internal long WeightDist { get; private set; }

    internal int RoomCount { get; private set; }
    internal int[] RoomIds { get; private set; } = Array.Empty<int>();
    internal Dictionary<int, int> RoomIdToIdx { get; private set; } = new();
    internal int[] RoomTravel { get; private set; } = Array.Empty<int>();

    internal int ClassCount { get; private set; }
    internal long[] ClassIds { get; private set; } = Array.Empty<long>();
    internal Dictionary<long, int> ClassIdToIdx { get; private set; } = new();
    internal int[] ExpectedMeetings { get; private set; } = Array.Empty<int>();
    internal bool[] HasRoom { get; private set; } = Array.Empty<bool>();
    internal int[] ClassRoomPen { get; private set; } = Array.Empty<int>();
    internal int[][] ClassAllowedRooms { get; private set; } = Array.Empty<int[]>();

    internal int CandCount { get; private set; }
    internal int[] CandOff { get; private set; } = Array.Empty<int>();
    internal uint[] CandDays { get; private set; } = Array.Empty<uint>();
    internal uint[] CandWeeks { get; private set; } = Array.Empty<uint>();
    internal int[] CandStart { get; private set; } = Array.Empty<int>();
    internal int[] CandLength { get; private set; } = Array.Empty<int>();
    internal int[] CandEnd { get; private set; } = Array.Empty<int>();
    internal int[] CandPair { get; private set; } = Array.Empty<int>();
    internal int[] CandPenalty { get; private set; } = Array.Empty<int>();
    internal short[][] CandMeetingDays { get; private set; } = Array.Empty<short[]>();
    internal int[][] CandAllowedRooms { get; private set; } = Array.Empty<int[]>();
    internal bool[] CandAllRoomsBlocked { get; private set; } = Array.Empty<bool>();

    internal int[] HardSameRoomGroup { get; private set; } = Array.Empty<int>();
    internal int[][] HardSameRoomMembers { get; private set; } = Array.Empty<int[]>();
    internal int[][] HardSameRoomCommonRooms { get; private set; } = Array.Empty<int[]>();

    internal int PairCount { get; private set; }
    internal int[] PairA { get; private set; } = Array.Empty<int>();
    internal int[] PairB { get; private set; } = Array.Empty<int>();
    internal ItcPairType[] PairType { get; private set; } = Array.Empty<ItcPairType>();
    internal int[] PairParam { get; private set; } = Array.Empty<int>();
    internal int[] PairPenalty { get; private set; } = Array.Empty<int>();
    internal bool[] PairHard { get; private set; } = Array.Empty<bool>();

    internal int[] AdjOff { get; private set; } = Array.Empty<int>();
    internal int[] AdjPairs { get; private set; } = Array.Empty<int>();

    internal int[] RoomAdjOff { get; private set; } = Array.Empty<int>();
    internal int[] RoomAdjPairs { get; private set; } = Array.Empty<int>();

    internal int[][] SoftSameRoomGroups { get; private set; } = Array.Empty<int[]>();
    internal int[] SoftSameRoomPenalties { get; private set; } = Array.Empty<int>();

    internal int MdlCount { get; private set; }
    internal int[] MdlParam { get; private set; } = Array.Empty<int>();
    internal int[] MdlPenalty { get; private set; } = Array.Empty<int>();
    internal bool[] MdlHard { get; private set; } = Array.Empty<bool>();
    internal int[][] MdlClasses { get; private set; } = Array.Empty<int[]>();
    internal int[][] MdlOfClass { get; private set; } = Array.Empty<int[]>();

    internal int[] MinTimePen { get; private set; } = Array.Empty<int>();
    internal int[] MinRoomPen { get; private set; } = Array.Empty<int>();
    internal int[] HardSyncGroup { get; private set; } = Array.Empty<int>();
    internal int[][] HardSyncMembers { get; private set; } = Array.Empty<int[]>();
    internal int[][] HardNonRoomPairsOfClass { get; private set; } = Array.Empty<int[]>();

    internal int SoftCliqueCount { get; private set; }
    internal ItcPairType[] SoftCliqueType { get; private set; } = Array.Empty<ItcPairType>();
    internal int[] SoftCliquePenalty { get; private set; } = Array.Empty<int>();
    internal int[][] SoftCliqueClasses { get; private set; } = Array.Empty<int[]>();

    private ItcProblemModel() { }

    internal static ItcProblemModel LoadOrGet(string metaPath)
    {
        var fullPath = Path.GetFullPath(metaPath);
        var fi = new FileInfo(fullPath);
        if (!fi.Exists)
            throw new FileNotFoundException($"ITC meta.json not found: {fullPath}", fullPath);

        if (s_cache.TryGetValue(fullPath, out var cached) &&
            cached.LastWriteUtc == fi.LastWriteTimeUtc &&
            cached.Length == fi.Length)
        {
            return cached.Model;
        }

        var loaded = ParseFromJson(fullPath);
        s_cache[fullPath] = new CachedModel(fi.LastWriteTimeUtc, fi.Length, loaded);
        return loaded;
    }

    internal int GetClassRoomPen(int ci, int r)
        => ClassRoomPen[ci * RoomCount + r];

    internal int GetTravel(int ra, int rb)
        => (ra >= 0 && rb >= 0) ? RoomTravel[ra * RoomCount + rb] : 0;

    internal bool TryGetClassIdx(long classId, out int ci)
        => ClassIdToIdx.TryGetValue(classId, out ci);

    internal int FindCandidateForFirstDomain(int ci, DateTime firstDate, int pair)
    {
        int dayOff = (int)(firstDate.Date - BaseDate).TotalDays;
        if (dayOff < 0 || dayOff >= TotalDays || pair < 1)
            return -1;
        int start = CandOff[ci];
        int end = CandOff[ci + 1];
        for (int k = start; k < end; k++)
        {
            if (CandPair[k] == pair)
            {
                var md = CandMeetingDays[k];
                if (md.Length > 0 && md[0] == dayOff)
                    return k;
            }
        }
        return -1;
    }

    /// <summary>
    /// Expands candidate <paramref name="k"/> into one (date, pair) domain per
    /// meeting. An ITC class may span several weeks, so a time move has to write a
    /// distinct date to every tracker: handing all of them the first meeting's date
    /// makes the owner's <c>assignedClassrooms</c> index see the same room twice and
    /// throw "room already taken".
    /// </summary>
    internal bool TryGetCandidateDomains(int k, Span<DomainValue> outDomains)
    {
        if (k < 0 || k >= CandPair.Length)
            return false;
        var md = CandMeetingDays[k];
        if (md.Length != outDomains.Length)
            return false;
        int pair = CandPair[k];
        for (int i = 0; i < md.Length; i++)
            outDomains[i] = new DomainValue { Date = BaseDate.AddDays(md[i]), PairNumber = pair };
        return true;
    }

    internal DomainValue GetCandidateFirstDomain(int k)
        => new DomainValue
        {
            Date = BaseDate.AddDays(CandMeetingDays[k][0]),
            PairNumber = CandPair[k]
        };

    private static ItcProblemModel ParseFromJson(string fullPath)
    {
        using var fs = File.OpenRead(fullPath);
        using var doc = JsonDocument.Parse(fs);
        var root = doc.RootElement;
        var m = new ItcProblemModel();

        m.NrDays = root.GetProperty("nrDays").GetInt32();
        m.NrWeeks = root.GetProperty("nrWeeks").GetInt32();
        m.TotalDays = m.NrDays * m.NrWeeks;
        m.SlotsPerDay = root.GetProperty("slotsPerDay").GetInt32();

        var bd = root.GetProperty("baseDate");
        m.BaseDate = new DateTime(bd[0].GetInt32(), bd[1].GetInt32(), bd[2].GetInt32());

        var startsEl = root.GetProperty("starts");
        m.Starts = new int[startsEl.GetArrayLength()];
        m.PairByStart = new Dictionary<int, int>(m.Starts.Length);
        for (int i = 0; i < m.Starts.Length; i++)
        {
            int st = startsEl[i].GetInt32();
            m.Starts[i] = st;
            m.PairByStart[st] = i + 1;
        }

        var w = root.GetProperty("weights");
        m.WeightTime = w.GetProperty("time").GetInt64();
        m.WeightRoom = w.GetProperty("room").GetInt64();
        m.WeightDist = w.GetProperty("distribution").GetInt64();

        // Parse rooms sorted by numeric room id for compact indexing 0..RoomCount-1.
        var roomEntries = new List<(int RoomId, JsonElement El)>();
        foreach (var prop in root.GetProperty("rooms").EnumerateObject())
            roomEntries.Add((int.Parse(prop.Name), prop.Value));
        roomEntries.Sort((a, b) => a.RoomId.CompareTo(b.RoomId));

        m.RoomCount = roomEntries.Count;
        m.RoomIds = new int[m.RoomCount];
        m.RoomIdToIdx = new Dictionary<int, int>(m.RoomCount);
        for (int r = 0; r < m.RoomCount; r++)
        {
            m.RoomIds[r] = roomEntries[r].RoomId;
            m.RoomIdToIdx[m.RoomIds[r]] = r;
        }

        m.RoomTravel = new int[m.RoomCount * m.RoomCount];
        var roomUnavail = new RoomUnavail[m.RoomCount][];
        for (int ra = 0; ra < m.RoomCount; ra++)
        {
            var rEl = roomEntries[ra].El;
            if (rEl.TryGetProperty("unavailable", out var unEl) && unEl.ValueKind == JsonValueKind.Array)
            {
                var list = new List<RoomUnavail>(unEl.GetArrayLength());
                foreach (var u in unEl.EnumerateArray())
                {
                    uint uDays = ParseBitMask(u.GetProperty("days").GetString() ?? string.Empty);
                    int uStart = u.GetProperty("start").GetInt32();
                    int uLen = u.GetProperty("length").GetInt32();
                    uint uWeeks = ParseBitMask(u.GetProperty("weeks").GetString() ?? string.Empty);
                    list.Add(new RoomUnavail(uDays, uStart, uStart + uLen, uWeeks));
                }
                roomUnavail[ra] = list.ToArray();
            }
            else
            {
                roomUnavail[ra] = Array.Empty<RoomUnavail>();
            }

            if (rEl.TryGetProperty("travel", out var trEl) && trEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var tr in trEl.EnumerateObject())
                {
                    if (!int.TryParse(tr.Name, out int rbId) || !m.RoomIdToIdx.TryGetValue(rbId, out int rb))
                        continue;
                    int val = tr.Value.GetInt32();
                    int ab = ra * m.RoomCount + rb;
                    int ba = rb * m.RoomCount + ra;
                    if (val > m.RoomTravel[ab]) m.RoomTravel[ab] = val;
                    if (val > m.RoomTravel[ba]) m.RoomTravel[ba] = val;
                }
            }
        }

        // Parse classes and time candidates.
        var clsEl = root.GetProperty("classes");
        m.ClassCount = clsEl.GetArrayLength();
        m.ClassIds = new long[m.ClassCount];
        m.ClassIdToIdx = new Dictionary<long, int>(m.ClassCount);
        m.ExpectedMeetings = new int[m.ClassCount];
        m.HasRoom = new bool[m.ClassCount];
        m.ClassRoomPen = new int[m.ClassCount * m.RoomCount];
        Array.Fill(m.ClassRoomPen, -1);
        m.ClassAllowedRooms = new int[m.ClassCount][];
        m.CandOff = new int[m.ClassCount + 1];
        m.MinTimePen = new int[m.ClassCount];
        m.MinRoomPen = new int[m.ClassCount];

        var cDaysList = new List<uint>(m.ClassCount * 12);
        var cWeeksList = new List<uint>(m.ClassCount * 12);
        var cStartList = new List<int>(m.ClassCount * 12);
        var cLenList = new List<int>(m.ClassCount * 12);
        var cEndList = new List<int>(m.ClassCount * 12);
        var cPairList = new List<int>(m.ClassCount * 12);
        var cPenList = new List<int>(m.ClassCount * 12);
        var cMeetDaysList = new List<short[]>(m.ClassCount * 12);
        var cAllowedRoomsList = new List<int[]>(m.ClassCount * 12);
        var cAllBlockedList = new List<bool>(m.ClassCount * 12);

        int ci = 0;
        foreach (var cEl in clsEl.EnumerateArray())
        {
            long cid = cEl.GetProperty("classId").GetInt64();
            m.ClassIds[ci] = cid;
            m.ClassIdToIdx[cid] = ci;
            m.ExpectedMeetings[ci] = cEl.GetProperty("meetings").GetInt32();

            var roomPairs = new List<(int RoomIdx, int Pen)>();
            if (cEl.TryGetProperty("rooms", out var rmsEl) && rmsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var rObj in rmsEl.EnumerateArray())
                {
                    int rid = rObj.GetProperty("id").GetInt32();
                    if (!m.RoomIdToIdx.TryGetValue(rid, out int rIdx))
                        continue;
                    int pen = rObj.TryGetProperty("penalty", out var pEl) ? pEl.GetInt32() : 0;
                    m.ClassRoomPen[ci * m.RoomCount + rIdx] = pen;
                    roomPairs.Add((rIdx, pen));
                }
            }
            roomPairs.Sort((a, b) => a.Pen != b.Pen ? a.Pen.CompareTo(b.Pen) : a.RoomIdx.CompareTo(b.RoomIdx));
            int[] classAllowed = roomPairs.Select(x => x.RoomIdx).Distinct().ToArray();
            m.ClassAllowedRooms[ci] = classAllowed;
            m.HasRoom[ci] = classAllowed.Length > 0 && (!cEl.TryGetProperty("hasRoom", out var hrEl) || hrEl.GetBoolean());
            m.MinRoomPen[ci] = (m.HasRoom[ci] && classAllowed.Length > 0) ? Math.Max(0, m.GetClassRoomPen(ci, classAllowed[0])) : 0;

            m.CandOff[ci] = cDaysList.Count;
            int minTimePen = int.MaxValue;
            var timesEl = cEl.GetProperty("times");
            foreach (var tEl in timesEl.EnumerateArray())
            {
                uint dm = ParseBitMask(tEl.GetProperty("days").GetString() ?? string.Empty);
                uint wm = ParseBitMask(tEl.GetProperty("weeks").GetString() ?? string.Empty);
                int st = tEl.GetProperty("start").GetInt32();
                int len = tEl.GetProperty("length").GetInt32();
                int en = st + len;
                int pen = tEl.TryGetProperty("penalty", out var tpEl) ? tpEl.GetInt32() : 0;
                if (pen < minTimePen) minTimePen = pen;
                int pairNum = m.PairByStart.TryGetValue(st, out int pn) ? pn : -1;

                var meetDays = new List<short>(16);
                for (int wk = 0; wk < m.NrWeeks; wk++)
                {
                    if (((wm >> wk) & 1U) == 0) continue;
                    for (int dw = 0; dw < m.NrDays; dw++)
                    {
                        if (((dm >> dw) & 1U) == 0) continue;
                        meetDays.Add((short)(wk * m.NrDays + dw));
                    }
                }

                bool allBlocked = false;
                int[] candRooms;
                if (m.HasRoom[ci])
                {
                    var okRooms = new List<int>(classAllowed.Length);
                    foreach (int rIdx in classAllowed)
                    {
                        if (!IsRoomBlocked(roomUnavail[rIdx], dm, st, en, wm))
                            okRooms.Add(rIdx);
                    }
                    if (okRooms.Count > 0)
                    {
                        candRooms = okRooms.ToArray();
                    }
                    else
                    {
                        candRooms = classAllowed;
                        allBlocked = true;
                    }
                }
                else
                {
                    candRooms = Array.Empty<int>();
                }

                cDaysList.Add(dm);
                cWeeksList.Add(wm);
                cStartList.Add(st);
                cLenList.Add(len);
                cEndList.Add(en);
                cPairList.Add(pairNum);
                cPenList.Add(pen);
                cMeetDaysList.Add(meetDays.ToArray());
                cAllowedRoomsList.Add(candRooms);
                cAllBlockedList.Add(allBlocked);
            }
            m.MinTimePen[ci] = minTimePen == int.MaxValue ? 0 : minTimePen;
            ci++;
        }
        m.CandOff[m.ClassCount] = cDaysList.Count;
        m.CandCount = cDaysList.Count;
        m.CandDays = cDaysList.ToArray();
        m.CandWeeks = cWeeksList.ToArray();
        m.CandStart = cStartList.ToArray();
        m.CandLength = cLenList.ToArray();
        m.CandEnd = cEndList.ToArray();
        m.CandPair = cPairList.ToArray();
        m.CandPenalty = cPenList.ToArray();
        m.CandMeetingDays = cMeetDaysList.ToArray();
        m.CandAllowedRooms = cAllowedRoomsList.ToArray();
        m.CandAllRoomsBlocked = cAllBlockedList.ToArray();

        // Parse distributions: pairwise + MaxDayLoad + hard/soft SameRoom groups.
        var pairAList = new List<int>();
        var pairBList = new List<int>();
        var pairTypeList = new List<ItcPairType>();
        var pairParamList = new List<int>();
        var pairPenList = new List<int>();
        var pairHardList = new List<bool>();

        var mdlParamList = new List<int>();
        var mdlPenList = new List<int>();
        var mdlHardList = new List<bool>();
        var mdlClsList = new List<int[]>();
        var mdlPerClass = Enumerable.Range(0, m.ClassCount).Select(_ => new List<int>()).ToArray();

        var ufParent = new int[m.ClassCount];
        for (int i = 0; i < m.ClassCount; i++) ufParent[i] = i;
        int FindRoot(int x)
        {
            while (ufParent[x] != x)
            {
                ufParent[x] = ufParent[ufParent[x]];
                x = ufParent[x];
            }
            return x;
        }
        void UnionNodes(int a, int b)
        {
            int ra = FindRoot(a), rb = FindRoot(b);
            if (ra != rb) ufParent[rb] = ra;
        }

        var softSrGroups = new List<int[]>();
        var softSrPens = new List<int>();

        var syncParent = new int[m.ClassCount];
        for (int i = 0; i < m.ClassCount; i++) syncParent[i] = i;
        int FindSyncRoot(int x)
        {
            while (syncParent[x] != x)
            {
                syncParent[x] = syncParent[syncParent[x]];
                x = syncParent[x];
            }
            return x;
        }
        void UnionSync(int a, int b)
        {
            int ra = FindSyncRoot(a), rb = FindSyncRoot(b);
            if (ra != rb) syncParent[rb] = ra;
        }

        var softCliqueTypeList = new List<ItcPairType>();
        var softCliquePenList = new List<int>();
        var softCliqueClsList = new List<int[]>();

        foreach (var dEl in root.GetProperty("distributions").EnumerateArray())
        {
            string rawType = dEl.GetProperty("type").GetString() ?? string.Empty;
            int param = dEl.TryGetProperty("param", out var parEl) && parEl.ValueKind == JsonValueKind.Number
                ? parEl.GetInt32()
                : 0;
            int pIdxParen = rawType.IndexOf('(');
            string baseType = pIdxParen >= 0 ? rawType[..pIdxParen] : rawType;
            if (pIdxParen >= 0 && param == 0)
            {
                int closeIdx = rawType.IndexOf(')', pIdxParen + 1);
                if (closeIdx > pIdxParen + 1)
                    int.TryParse(rawType[(pIdxParen + 1)..closeIdx], out param);
            }

            bool req = dEl.GetProperty("required").GetBoolean();
            int pen = dEl.TryGetProperty("penalty", out var dpEl) ? dpEl.GetInt32() : 0;

            var cList = new List<int>();
            foreach (var ce in dEl.GetProperty("classes").EnumerateArray())
            {
                if (m.ClassIdToIdx.TryGetValue(ce.GetInt64(), out int cIdx))
                    cList.Add(cIdx);
            }

            if (baseType == "MaxDayLoad")
            {
                int mIdx = mdlParamList.Count;
                mdlParamList.Add(param);
                mdlPenList.Add(pen);
                mdlHardList.Add(req);
                int[] members = cList.Distinct().ToArray();
                mdlClsList.Add(members);
                foreach (int cIdx in members)
                    mdlPerClass[cIdx].Add(mIdx);
                continue;
            }

            if (!TryMapPairType(baseType, out var pt))
                throw new NotSupportedException($"Unsupported ITC distribution type '{rawType}' in {fullPath}");

            if (pt == ItcPairType.SameRoom)
            {
                if (req && cList.Count >= 2)
                {
                    for (int k = 1; k < cList.Count; k++)
                        UnionNodes(cList[0], cList[k]);
                }
                else if (!req && cList.Count >= 2 && pen > 0)
                {
                    softSrGroups.Add(cList.Distinct().ToArray());
                    softSrPens.Add(pen);
                }
            }

            if (req && cList.Count >= 2 &&
                pt is ItcPairType.SameDays or ItcPairType.SameTime or ItcPairType.SameStart or ItcPairType.SameWeeks)
            {
                for (int k = 1; k < cList.Count; k++)
                    UnionSync(cList[0], cList[k]);
            }
            if (!req && pen > 0 &&
                pt is ItcPairType.SameDays or ItcPairType.SameTime or ItcPairType.SameStart or ItcPairType.SameWeeks or ItcPairType.SameRoom)
            {
                int[] distinctCs = cList.Distinct().ToArray();
                if (distinctCs.Length >= 2)
                {
                    softCliqueTypeList.Add(pt);
                    softCliquePenList.Add(pen);
                    softCliqueClsList.Add(distinctCs);
                }
            }

            for (int i = 0; i < cList.Count; i++)
            {
                for (int j = i + 1; j < cList.Count; j++)
                {
                    int ca = cList[i], cb = cList[j];
                    if (ca == cb) continue;
                    pairAList.Add(ca);
                    pairBList.Add(cb);
                    pairTypeList.Add(pt);
                    pairParamList.Add(param);
                    pairPenList.Add(pen);
                    pairHardList.Add(req);
                }
            }
        }

        m.MdlCount = mdlParamList.Count;
        m.MdlParam = mdlParamList.ToArray();
        m.MdlPenalty = mdlPenList.ToArray();
        m.MdlHard = mdlHardList.ToArray();
        m.MdlClasses = mdlClsList.ToArray();
        m.MdlOfClass = mdlPerClass.Select(x => x.ToArray()).ToArray();

        m.SoftSameRoomGroups = softSrGroups.ToArray();
        m.SoftSameRoomPenalties = softSrPens.ToArray();

        // Build hard sync connected components (SameDays/SameTime/SameStart/SameWeeks).
        var syncMap = new Dictionary<int, List<int>>();
        for (int cIdx = 0; cIdx < m.ClassCount; cIdx++)
        {
            int rt = FindSyncRoot(cIdx);
            if (!syncMap.TryGetValue(rt, out var list))
                syncMap[rt] = list = new List<int>();
            list.Add(cIdx);
        }
        m.HardSyncGroup = new int[m.ClassCount];
        Array.Fill(m.HardSyncGroup, -1);
        var hsyncList = new List<int[]>();
        foreach (var list in syncMap.Values)
        {
            if (list.Count < 2) continue;
            list.Sort();
            int gIdx = hsyncList.Count;
            foreach (int cIdx in list)
                m.HardSyncGroup[cIdx] = gIdx;
            hsyncList.Add(list.ToArray());
        }
        m.HardSyncMembers = hsyncList.ToArray();

        m.SoftCliqueCount = softCliqueTypeList.Count;
        m.SoftCliqueType = softCliqueTypeList.ToArray();
        m.SoftCliquePenalty = softCliquePenList.ToArray();
        m.SoftCliqueClasses = softCliqueClsList.ToArray();

        // Build hard SameRoom connected components.
        var compMap = new Dictionary<int, List<int>>();
        for (int cIdx = 0; cIdx < m.ClassCount; cIdx++)
        {
            int rt = FindRoot(cIdx);
            if (!compMap.TryGetValue(rt, out var list))
                compMap[rt] = list = new List<int>();
            list.Add(cIdx);
        }
        m.HardSameRoomGroup = new int[m.ClassCount];
        Array.Fill(m.HardSameRoomGroup, -1);
        var hsrMembers = new List<int[]>();
        var hsrCommon = new List<int[]>();
        foreach (var list in compMap.Values)
        {
            if (list.Count < 2) continue;
            int gIdx = hsrMembers.Count;
            foreach (int cIdx in list)
                m.HardSameRoomGroup[cIdx] = gIdx;
            hsrMembers.Add(list.ToArray());

            var common = new List<(int RoomIdx, int PenSum)>();
            for (int r = 0; r < m.RoomCount; r++)
            {
                int sumPen = 0;
                bool allOk = true;
                foreach (int cIdx in list)
                {
                    int rp = m.ClassRoomPen[cIdx * m.RoomCount + r];
                    if (rp < 0) { allOk = false; break; }
                    sumPen += rp;
                }
                if (allOk) common.Add((r, sumPen));
            }
            common.Sort((a, b) => a.PenSum != b.PenSum ? a.PenSum.CompareTo(b.PenSum) : a.RoomIdx.CompareTo(b.RoomIdx));
            hsrCommon.Add(common.Select(x => x.RoomIdx).ToArray());
        }
        m.HardSameRoomMembers = hsrMembers.ToArray();
        m.HardSameRoomCommonRooms = hsrCommon.ToArray();

        // Build CSR adjacency for all pairs and room-dependent pairs.
        m.PairCount = pairAList.Count;
        m.PairA = pairAList.ToArray();
        m.PairB = pairBList.ToArray();
        m.PairType = pairTypeList.ToArray();
        m.PairParam = pairParamList.ToArray();
        m.PairPenalty = pairPenList.ToArray();
        m.PairHard = pairHardList.ToArray();

        var adjPerClass = Enumerable.Range(0, m.ClassCount).Select(_ => new List<int>()).ToArray();
        var roomAdjPerClass = Enumerable.Range(0, m.ClassCount).Select(_ => new List<int>()).ToArray();
        var hardNrPerClass = Enumerable.Range(0, m.ClassCount).Select(_ => new List<int>()).ToArray();
        for (int pIdx = 0; pIdx < m.PairCount; pIdx++)
        {
            int ca = m.PairA[pIdx], cb = m.PairB[pIdx];
            adjPerClass[ca].Add(pIdx);
            adjPerClass[cb].Add(pIdx);

            var pt = m.PairType[pIdx];
            if (pt is ItcPairType.SameRoom or ItcPairType.DifferentRoom ||
                (pt == ItcPairType.SameAttendees && m.HasPotentialTravel(ca, cb)))
            {
                roomAdjPerClass[ca].Add(pIdx);
                roomAdjPerClass[cb].Add(pIdx);
            }
            if (m.PairHard[pIdx] &&
                pt is not (ItcPairType.SameRoom or ItcPairType.DifferentRoom))
            {
                hardNrPerClass[ca].Add(pIdx);
                hardNrPerClass[cb].Add(pIdx);
            }
        }
        m.HardNonRoomPairsOfClass = hardNrPerClass.Select(x => x.ToArray()).ToArray();

        m.AdjOff = new int[m.ClassCount + 1];
        var adjFlat = new List<int>(m.PairCount * 2);
        for (int cIdx = 0; cIdx < m.ClassCount; cIdx++)
        {
            m.AdjOff[cIdx] = adjFlat.Count;
            adjFlat.AddRange(adjPerClass[cIdx]);
        }
        m.AdjOff[m.ClassCount] = adjFlat.Count;
        m.AdjPairs = adjFlat.ToArray();

        m.RoomAdjOff = new int[m.ClassCount + 1];
        var roomAdjFlat = new List<int>();
        for (int cIdx = 0; cIdx < m.ClassCount; cIdx++)
        {
            m.RoomAdjOff[cIdx] = roomAdjFlat.Count;
            roomAdjFlat.AddRange(roomAdjPerClass[cIdx]);
        }
        m.RoomAdjOff[m.ClassCount] = roomAdjFlat.Count;
        m.RoomAdjPairs = roomAdjFlat.ToArray();

        return m;
    }

    private bool HasPotentialTravel(int ca, int cb)
    {
        var raList = ClassAllowedRooms[ca];
        var rbList = ClassAllowedRooms[cb];
        for (int i = 0; i < raList.Length; i++)
        {
            int row = raList[i] * RoomCount;
            for (int j = 0; j < rbList.Length; j++)
            {
                if (RoomTravel[row + rbList[j]] > 0)
                    return true;
            }
        }
        return false;
    }

    internal int GetMinTravelBetween(int ca, int cb)
    {
        if (!HasRoom[ca] || !HasRoom[cb] || !HasPotentialTravel(ca, cb))
            return 0;

        var raList = ClassAllowedRooms[ca];
        var rbList = ClassAllowedRooms[cb];
        int minTv = int.MaxValue;
        for (int i = 0; i < raList.Length; i++)
        {
            int ra = raList[i];
            for (int j = 0; j < rbList.Length; j++)
            {
                int t = GetTravel(ra, rbList[j]);
                if (t == 0)
                    return 0;
                if (t < minTv)
                    minTv = t;
            }
        }
        return minTv == int.MaxValue ? 0 : minTv;
    }

    private static bool TryMapPairType(string name, out ItcPairType pt)
    {
        switch (name)
        {
            case "SameStart": pt = ItcPairType.SameStart; return true;
            case "SameTime": pt = ItcPairType.SameTime; return true;
            case "DifferentTime": pt = ItcPairType.DifferentTime; return true;
            case "SameDays": pt = ItcPairType.SameDays; return true;
            case "DifferentDays": pt = ItcPairType.DifferentDays; return true;
            case "SameWeeks": pt = ItcPairType.SameWeeks; return true;
            case "DifferentWeeks": pt = ItcPairType.DifferentWeeks; return true;
            case "NotOverlap": pt = ItcPairType.NotOverlap; return true;
            case "Overlap": pt = ItcPairType.Overlap; return true;
            case "Precedence": pt = ItcPairType.Precedence; return true;
            case "WorkDay": pt = ItcPairType.WorkDay; return true;
            case "MinGap": pt = ItcPairType.MinGap; return true;
            case "SameAttendees": pt = ItcPairType.SameAttendees; return true;
            case "SameRoom": pt = ItcPairType.SameRoom; return true;
            case "DifferentRoom": pt = ItcPairType.DifferentRoom; return true;
            default: pt = default; return false;
        }
    }

    private static uint ParseBitMask(string bits)
    {
        uint mask = 0;
        int lim = Math.Min(32, bits.Length);
        for (int i = 0; i < lim; i++)
        {
            if (bits[i] == '1')
                mask |= 1U << i;
        }
        return mask;
    }

    private static bool IsRoomBlocked(RoomUnavail[] unavail, uint dm, int st, int en, uint wm)
    {
        for (int i = 0; i < unavail.Length; i++)
        {
            var u = unavail[i];
            if ((u.DaysMask & dm) != 0 && (u.WeeksMask & wm) != 0 && st < u.End && u.Start < en)
                return true;
        }
        return false;
    }
}

/// <summary>
/// Нативний інкрементальний O(Δ) оцінювач ITC-2019 зі спільною оптимізацією аудиторій
/// (1-room-per-class, SameRoom, SameAttendees travel та MaxDayLoad) усередині Individual.
/// </summary>
public sealed class ItcIncrementalEvaluator
{
    private const int VerifyEveryNthEstimate = 256;

    internal static long NEstimates, NDirtyClasses, TicksEstimate, TicksClone, NVerifies, Drifts;

    internal static void ResetProfiling()
    {
        Interlocked.Exchange(ref NEstimates, 0);
        Interlocked.Exchange(ref NDirtyClasses, 0);
        Interlocked.Exchange(ref TicksEstimate, 0);
        Interlocked.Exchange(ref TicksClone, 0);
        Interlocked.Exchange(ref NVerifies, 0);
        Interlocked.Exchange(ref Drifts, 0);
    }

    internal static string ProfilingSummary()
    {
        long ests = Interlocked.Read(ref NEstimates);
        long ticksEst = Interlocked.Read(ref TicksEstimate);
        double msEst = ticksEst * 1000.0 / Stopwatch.Frequency;
        double msClone = Interlocked.Read(ref TicksClone) * 1000.0 / Stopwatch.Frequency;
        double usPerEst = ests > 0 ? (msEst * 1000.0 / ests) : 0.0;
        return $"est={ests} dirtyCls={Interlocked.Read(ref NDirtyClasses)} est_ms={msEst:F1} ({usPerEst:F2}us/est) clone_ms={msClone:F1} verifies={Interlocked.Read(ref NVerifies)} drifts={Interlocked.Read(ref Drifts)}";
    }

    private readonly Individual _owner;
    private readonly ItcProblemModel _model;
    private readonly bool _jointRooms;
    private readonly ILogger? _logger;
    private readonly ClassroomDTO?[] _roomDtos;
    private readonly SlotTracker[][] _classTrackers;
    private readonly SlotTracker?[] _classFirstTracker;

    private readonly int[] _chosenTime;
    private readonly int[] _chosenRoom;
    private readonly int[] _roomHead;
    private readonly int[] _roomPrev;
    private readonly int[] _roomNext;
    private readonly int[][] _mdlLoad;
    private readonly int[] _mdlOverSum;

    private readonly bool[] _dirtyFlags;
    private readonly int[] _dirtyList;
    private int _dirtyCount;

    private int _nMixed;
    private long _timePen;
    private long _roomPen;
    private long _roomConf;
    /// <summary>Classes without a matching time candidate on the last owner sync (diagnostics).</summary>
    internal int LastSyncMissingCandidates { get; private set; }
    /// <summary>Classes whose seed room could not be kept on the last owner sync (diagnostics).</summary>
    internal int LastSyncMissingRooms { get; private set; }
    private long _softDistPen;
    private long _hardDistVio;
    private long _hardSameRoomVio;
    private long _softSameRoomPen;
    private long _mdlSoftPen;
    private long _mdlHardVio;

    private long _initRoomDeadlineTicks;
    private int _transientScanDepth;
    private long _pendingVirtualDelta;
    private int _lastShiftBlocker = -1;
    private int _lastShiftPrevRoom = -1;
    private int _estimatesSinceVerify;

    private ItcIncrementalEvaluator(
        Individual owner,
        ItcProblemModel model,
        bool jointRooms,
        ILogger? logger,
        ClassroomDTO?[] roomDtos,
        SlotTracker[][] classTrackers,
        bool allocateFreshState)
    {
        _owner = owner;
        _model = model;
        _jointRooms = jointRooms;
        _logger = logger;
        _roomDtos = roomDtos;
        _classTrackers = classTrackers;

        int n = model.ClassCount;
        int rc = model.RoomCount;
        _classFirstTracker = new SlotTracker?[n];
        for (int ci = 0; ci < n; ci++)
        {
            var arr = classTrackers[ci];
            SlotTracker? ft = null;
            for (int j = 0; j < arr.Length; j++)
            {
                if (arr[j].IsFirstTrackerInSeries)
                {
                    ft = arr[j];
                    break;
                }
            }
            _classFirstTracker[ci] = ft ?? (arr.Length > 0 ? arr[0] : null);
        }
        _chosenTime = new int[n];
        _chosenRoom = new int[n];
        _roomHead = new int[rc];
        _roomPrev = new int[n];
        _roomNext = new int[n];
        _mdlLoad = new int[model.MdlCount][];
        _mdlOverSum = new int[model.MdlCount];
        _dirtyFlags = new bool[n];
        _roomSyncFlag = new bool[n];
        _roomSyncList.Capacity = Math.Max(16, n / 64);
        _roomSyncCount = 0;
        _dirtyList = new int[n];

        if (allocateFreshState)
        {
            Array.Fill(_chosenTime, -1);
            Array.Fill(_chosenRoom, -1);
            Array.Fill(_roomHead, -1);
            Array.Fill(_roomPrev, -1);
            Array.Fill(_roomNext, -1);
            for (int m = 0; m < model.MdlCount; m++)
                _mdlLoad[m] = new int[model.TotalDays];
        }
    }

    internal static ItcIncrementalEvaluator? TryCreate(
        Individual owner,
        string metaPath,
        bool jointRooms,
        ILogger? logger)
    {
        if (string.IsNullOrWhiteSpace(metaPath))
            return null;
        try
        {
            long tModel = Stopwatch.GetTimestamp();
            var model = ItcProblemModel.LoadOrGet(metaPath);
            Interlocked.Add(ref InitModelMs, (Stopwatch.GetTimestamp() - tModel) * 1000 / Stopwatch.Frequency);
            var roomDtos = BuildRoomDtos(owner.Root, model);
            var classTrackers = BuildClassTrackers(owner, model);
            var eval = new ItcIncrementalEvaluator(
                owner, model, jointRooms, logger, roomDtos, classTrackers, allocateFreshState: true);
            eval.SyncAllFromOwner();
            return eval;
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "ITC-INC: failed to initialize incremental evaluator from {MetaPath}", metaPath);
            return null;
        }
    }

    internal static int? EvaluateStatic(
        ScheduleCommon.Models.Calc.FacultySeasonDTO root,
        string metaPath,
        bool jointRooms,
        ILogger? logger)
    {
        if (string.IsNullOrWhiteSpace(metaPath))
            return null;
        try
        {
            long tModel = Stopwatch.GetTimestamp();
            var model = ItcProblemModel.LoadOrGet(metaPath);
            Interlocked.Add(ref InitModelMs, (Stopwatch.GetTimestamp() - tModel) * 1000 / Stopwatch.Frequency);
            var chosenTime = new int[model.ClassCount];
            var chosenRoom = new int[model.ClassCount];
            Array.Fill(chosenTime, -1);
            Array.Fill(chosenRoom, -1);

            foreach (var gs in root.GroupSubjects)
            {
                if (!model.TryGetClassIdx(gs.Id, out int ci))
                    continue;
                int k = MatchCandidate(model, ci, gs.ScheduleSlots);
                chosenTime[ci] = k;
                if (jointRooms && k >= 0 && model.HasRoom[ci] && gs.ScheduleSlots.Count > 0)
                {
                    var rid = gs.ScheduleSlots[0].Classroom?.Id;
                    if (rid.HasValue && model.RoomIdToIdx.TryGetValue((int)rid.Value, out int rIdx) &&
                        Array.IndexOf(model.CandAllowedRooms[k], rIdx) >= 0)
                    {
                        chosenRoom[ci] = rIdx;
                    }
                }
            }

            var dummyRoomDtos = BuildRoomDtos(root, model);
            var dummyTrackers = new SlotTracker[model.ClassCount][];
            for (int i = 0; i < model.ClassCount; i++) dummyTrackers[i] = Array.Empty<SlotTracker>();

            var temp = new ItcIncrementalEvaluator(
                owner: null!, model, jointRooms, logger, dummyRoomDtos, dummyTrackers, allocateFreshState: true);
            for (int ci = 0; ci < model.ClassCount; ci++)
            {
                temp._chosenTime[ci] = chosenTime[ci];
                if (jointRooms && chosenTime[ci] >= 0 && model.HasRoom[ci] && chosenRoom[ci] >= 0)
                    temp._chosenRoom[ci] = chosenRoom[ci];
            }

            if (jointRooms)
            {
                bool allAssigned = true;
                for (int ci = 0; ci < model.ClassCount; ci++)
                {
                    if (temp._chosenTime[ci] >= 0 && model.HasRoom[ci] && temp._chosenRoom[ci] < 0)
                    {
                        allAssigned = false;
                        break;
                    }
                }
                if (!allAssigned)
                {
                    Array.Fill(temp._chosenRoom, -1);
                    temp.AssignInitialRooms();
                }
                else
                {
                    temp.RebuildRoomListsAndTotals();
                }
            }
            else
            {
                temp.RebuildRoomListsAndTotals();
            }
            return temp.ComputeScalarScore();
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "ITC-INC: EvaluateStatic failed for {MetaPath}", metaPath);
            return null;
        }
    }

    internal ItcIncrementalEvaluator CloneFor(Individual newOwner, Dictionary<SlotTracker, SlotTracker> trackerMap)
    {
        long t0 = Stopwatch.GetTimestamp();
        try
        {
            int n = _model.ClassCount;
            var newClassTrackers = new SlotTracker[n][];
            for (int ci = 0; ci < n; ci++)
            {
                var srcArr = _classTrackers[ci];
                var dstArr = new SlotTracker[srcArr.Length];
                for (int j = 0; j < srcArr.Length; j++)
                    dstArr[j] = trackerMap[srcArr[j]];
                newClassTrackers[ci] = dstArr;
            }

            var copy = new ItcIncrementalEvaluator(
                newOwner, _model, _jointRooms, _logger, _roomDtos, newClassTrackers, allocateFreshState: false);

            Array.Copy(_chosenTime, copy._chosenTime, n);
            Array.Copy(_chosenRoom, copy._chosenRoom, n);
            Array.Copy(_roomHead, copy._roomHead, _model.RoomCount);
            Array.Copy(_roomPrev, copy._roomPrev, n);
            Array.Copy(_roomNext, copy._roomNext, n);
            for (int m = 0; m < _model.MdlCount; m++)
            {
                copy._mdlLoad[m] = new int[_model.TotalDays];
                Array.Copy(_mdlLoad[m], copy._mdlLoad[m], _model.TotalDays);
            }
            Array.Copy(_mdlOverSum, copy._mdlOverSum, _model.MdlCount);

            if (_dirtyCount > 0)
            {
                Array.Copy(_dirtyFlags, copy._dirtyFlags, n);
                Array.Copy(_dirtyList, copy._dirtyList, _dirtyCount);
                copy._dirtyCount = _dirtyCount;
            }

            copy._nMixed = _nMixed;
            copy._timePen = _timePen;
            copy._roomPen = _roomPen;
            copy._roomConf = _roomConf;
            copy._softDistPen = _softDistPen;
            copy._hardDistVio = _hardDistVio;
            copy._hardSameRoomVio = _hardSameRoomVio;
            copy._softSameRoomPen = _softSameRoomPen;
            copy._mdlSoftPen = _mdlSoftPen;
            copy._mdlHardVio = _mdlHardVio;
            copy._estimatesSinceVerify = _estimatesSinceVerify;

            for (int ci = 0; ci < n; ci++)
            {
                var arr = newClassTrackers[ci];
                for (int j = 0; j < arr.Length; j++)
                {
                    arr[j].ItcEvaluator = copy;
                    arr[j].ItcClassIdx = ci;
                }
            }
            return copy;
        }
        finally
        {
            Interlocked.Add(ref TicksClone, Stopwatch.GetTimestamp() - t0);
        }
    }

    /// <summary>
    /// Detached copy for the class-level joint burst (OP:20): same model and room DTOs,
    /// but no owner and no slot trackers. Only the class-level state is copied, so the
    /// copy can run thousands of <see cref="ApplyClassStatesExact"/> moves without any
    /// ScheduleSlotDTO / SlotTracker work. The detached copy must never call the owner
    /// sync paths; the burst only reads it and commits the winning state back to the
    /// real evaluator/owner at the end of the block.
    /// </summary>
    internal ItcIncrementalEvaluator CloneDetached()
    {
        if (_dirtyCount > 0)
            ProcessDirty();
        int n = _model.ClassCount;
        var empty = new SlotTracker[n][];
        for (int ci = 0; ci < n; ci++)
            empty[ci] = Array.Empty<SlotTracker>();
        var copy = new ItcIncrementalEvaluator(
            null!, _model, _jointRooms, _logger, _roomDtos, empty, allocateFreshState: false);
        copy.CopyStateFrom(this);
        return copy;
    }

    /// <summary>
    /// Re-synchronises a detached burst copy with a live evaluator without allocating the
    /// class arrays again: same <c>Array.Copy</c> set as <see cref="CloneFor"/>, minus the
    /// owner trackers. The source is flushed first so its scalars match its arrays.
    /// </summary>
    internal void CopyStateFrom(ItcIncrementalEvaluator src)
    {
        if (ReferenceEquals(src, this))
            return;
        if (src._dirtyCount > 0)
            src.ProcessDirty();

        int n = _model.ClassCount;
        if (src._model.ClassCount != n)
            throw new ArgumentException("CopyStateFrom: class count mismatch", nameof(src));

        Array.Copy(src._chosenTime, _chosenTime, n);
        Array.Copy(src._chosenRoom, _chosenRoom, n);

        for (int m = 0; m < _model.MdlCount; m++)
        {
            if (_mdlLoad[m] == null || _mdlLoad[m].Length != _model.TotalDays)
                _mdlLoad[m] = new int[_model.TotalDays];
        }

        // Rebuild the room chains, MaxDayLoad mirrors and every scalar total from the chosen
        // state in class-index order. Copying the source chains instead would carry the
        // insertion history: two runs with the same (time, room) assignment can still have a
        // different chain order, and the burst's room scans would then start differently.
        RebuildRoomListsAndTotals();
        _estimatesSinceVerify = 0;

        // The detached copy never accumulates dirty classes: every move is applied exact.
        _dirtyCount = 0;
        Array.Clear(_dirtyFlags);
        _pendingVirtualDelta = 0L;
        _lastShiftBlocker = -1;
        _lastShiftPrevRoom = -1;
    }

    /// <summary>Copies the chosen <c>(time, room)</c> state into caller buffers (no allocation).</summary>
    internal void CopyChosenState(int[] dstTime, int[] dstRoom)
    {
        if (_dirtyCount > 0)
            ProcessDirty();
        int n = _model.ClassCount;
        Array.Copy(_chosenTime, dstTime, n);
        Array.Copy(_chosenRoom, dstRoom, n);
    }

    /// <summary>
    /// O(1) scalar total for the burst inner loop. The detached copy is always dirty-free
    /// (moves are applied through <see cref="ApplyClassStatesExact"/>), so this deliberately
    /// skips the periodic full verify — the burst calls it thousands of times per block.
    /// </summary>
    internal int CurrentScalarScore() => ComputeScalarScore();

    internal void NoteDirty(int ci)
    {
        if (_dirtyFlags[ci]) return;
        _dirtyFlags[ci] = true;
        _dirtyList[_dirtyCount++] = ci;
    }

    internal void BeginTransientScan()
    {
        if (_transientScanDepth == 0 && _dirtyCount > 0)
            ProcessDirty();
        _transientScanDepth++;
    }

    internal void EndTransientScan()
    {
        if (_transientScanDepth > 0)
            _transientScanDepth--;
        if (_transientScanDepth == 0)
        {
            _pendingVirtualDelta = 0L;
            if (_dirtyCount > 0)
                ProcessDirty();
            if (_jointRooms && _roomConf > 0)
                TryRepairConflictingRooms();
        }
    }

    internal (int Blocker, int PrevRoom) CaptureLastShift() => (_lastShiftBlocker, _lastShiftPrevRoom);

    internal void FlushAfterUndo(bool revertLastShift, int overrideBlocker = -1, int overridePrevRoom = -1)
    {
        int shiftBlocker = overrideBlocker >= 0 ? overrideBlocker : _lastShiftBlocker;
        int shiftPrevRoom = overrideBlocker >= 0 ? overridePrevRoom : _lastShiftPrevRoom;
        _lastShiftBlocker = -1;
        _lastShiftPrevRoom = -1;

        if (_dirtyCount > 0)
            ProcessDirty();

        if (revertLastShift && _jointRooms && _transientScanDepth == 0 && shiftBlocker >= 0 && shiftPrevRoom >= 0)
        {
            int kj = _chosenTime[shiftBlocker];
            if (kj >= 0 && _chosenRoom[shiftBlocker] != shiftPrevRoom &&
                CountRoomOverlaps(shiftBlocker, kj, shiftPrevRoom, out _) == 0)
            {
                TransitionRoomOnly(shiftBlocker, shiftPrevRoom);
            }
        }
    }

    // ── Init profiling ────────────────────────────────────────────────────────
    // iku-fal17 spends 636 s before the first iteration, which silently consumed the whole
    // run budget. These counters break that phase down so the cost has a name.
    internal static long InitModelMs, InitSyncMs, InitFillMs, InitAssignMs, InitBfsMs, InitSyncCalls;
    /// <summary>Wall clock spent building (or fetching the cached) <see cref="ItcProblemModel"/>.</summary>
    internal static long ModelBuildMs => Interlocked.Read(ref InitModelMs);
    internal static long InitFillCalls, InitBfsCalls;

    internal static void ResetInitProfiling()
    {
        Interlocked.Exchange(ref InitModelMs, 0);
        Interlocked.Exchange(ref InitSyncMs, 0);
        Interlocked.Exchange(ref InitFillMs, 0);
        Interlocked.Exchange(ref InitAssignMs, 0);
        Interlocked.Exchange(ref InitBfsMs, 0);
        Interlocked.Exchange(ref InitSyncCalls, 0);
        Interlocked.Exchange(ref InitFillCalls, 0);
        Interlocked.Exchange(ref InitBfsCalls, 0);
    }

    internal static string InitProfilingSummary() =>
        $"syncMs={Interlocked.Read(ref InitSyncMs)} syncCalls={Interlocked.Read(ref InitSyncCalls)}" +
        $" fillMs={Interlocked.Read(ref InitFillMs)} fillCalls={Interlocked.Read(ref InitFillCalls)}" +
        $" assignMs={Interlocked.Read(ref InitAssignMs)}" +
        $" bfsMs={Interlocked.Read(ref InitBfsMs)} bfsCalls={Interlocked.Read(ref InitBfsCalls)}";

    /// <summary>
    /// True while the slow room repair (depth-N BFS) may still run during initialisation.
    /// Greedy placement is always allowed; the BFS is what costs seconds per call on iku.
    /// </summary>
    private bool InitRoomBfsAllowed()
    {
        if (_owner?.Parameters?.ItcInitFastFill != true)
            return true;
        return Stopwatch.GetTimestamp() < _initRoomDeadlineTicks;
    }

    private void StartInitRoomBudget()
    {
        if (_owner?.Parameters?.ItcInitFastFill != true)
        {
            _initRoomDeadlineTicks = long.MaxValue;
            return;
        }
        long ms = Math.Max(0, _owner.Parameters.ItcInitRoomBudgetMs);
        _initRoomDeadlineTicks = Stopwatch.GetTimestamp() + ms * Stopwatch.Frequency / 1000;
    }

    internal void SyncAllFromOwner()
    {
        StartInitRoomBudget();
        Array.Clear(_dirtyFlags, 0, _dirtyFlags.Length);
        _dirtyCount = 0;
        _pendingVirtualDelta = 0L;

        int n = _model.ClassCount;
        int missingCandidates = 0;
        int rejectedSeedRooms = 0;
        bool diag = _logger != null && Environment.GetEnvironmentVariable("ITC_DIAG_CONF") == "1";
        var rejectLog = diag ? new System.Text.StringBuilder() : null;
        for (int ci = 0; ci < n; ci++)
        {
            var trackers = _classTrackers[ci];
            for (int j = 0; j < trackers.Length; j++)
            {
                trackers[j].ItcEvaluator = this;
                trackers[j].ItcClassIdx = ci;
            }
            int k = MatchCandidate(_model, ci, trackers);
            _chosenTime[ci] = k;
            if (k < 0)
                missingCandidates++;

            if (_jointRooms && k >= 0 && _model.HasRoom[ci])
            {
                var roomObj = trackers.Length > 0 ? trackers[0].ScheduleSlot.Classroom : null;
                if (roomObj != null && _model.RoomIdToIdx.TryGetValue((int)roomObj.Id, out int rIdx) &&
                    Array.IndexOf(_model.CandAllowedRooms[k], rIdx) >= 0)
                {
                    _chosenRoom[ci] = rIdx;
                }
                else
                {
                    _chosenRoom[ci] = -1;
                    rejectedSeedRooms++;
                    if (rejectLog != null && rejectedSeedRooms <= 8)
                    {
                        int dtoRoomId = roomObj != null ? (int)roomObj.Id : -1;
                        bool inAllowedClass = dtoRoomId >= 0 &&
                            Array.IndexOf(_model.ClassAllowedRooms[ci], _model.RoomIdToIdx.TryGetValue(dtoRoomId, out int dbgR) ? dbgR : -1) >= 0;
                        rejectLog.Append(" | id=").Append(_model.ClassIds[ci])
                            .Append(" dtoRoom=").Append(dtoRoomId)
                            .Append(" k=").Append(k)
                            .Append(" candRooms=").Append(_model.CandAllowedRooms[k].Length)
                            .Append(" allowed=").Append(_model.ClassAllowedRooms[ci].Length)
                            .Append(" inAllowedSet=").Append(inAllowedClass ? 1 : 0)
                            .Append(" allBlocked=").Append(_model.CandAllRoomsBlocked[k] ? 1 : 0);
                    }
                }
            }
            else
            {
                _chosenRoom[ci] = -1;
            }
        }

        int missingRooms = 0;
        if (_jointRooms)
        {
            for (int ci = 0; ci < n; ci++)
            {
                if (_chosenTime[ci] >= 0 && _model.HasRoom[ci] && _chosenRoom[ci] < 0)
                    missingRooms++;
            }
        }

        LastSyncMissingCandidates = missingCandidates;
        LastSyncMissingRooms = missingRooms;

        if (_jointRooms)
        {
            // Keep every seed room that is still legal for the matched time and rebuild only
            // the classes that lost theirs. Previously a single unmatched class wiped the
            // whole (official-quality) seed assignment and a fresh greedy pass reintroduced
            // room conflicts the seed never had.
            RebuildRoomListsAndTotals();
            if (missingRooms > 0)
            {
                long tFill = Stopwatch.GetTimestamp();
                FillMissingRooms();
                Interlocked.Add(ref InitFillMs, (Stopwatch.GetTimestamp() - tFill) * 1000 / Stopwatch.Frequency);
                Interlocked.Increment(ref InitFillCalls);
            }
            if (_roomConf > 0 && InitRoomBfsAllowed())
            {
                long tBfs = Stopwatch.GetTimestamp();
                TryRepairConflictingRooms();
                Interlocked.Add(ref InitBfsMs, (Stopwatch.GetTimestamp() - tBfs) * 1000 / Stopwatch.Frequency);
                Interlocked.Increment(ref InitBfsCalls);
            }

            // The greedy rebuild is kept as a contender and only replaces the seed rooms when
            // it is strictly better on the room objective, so instances whose seeds carry no
            // rooms (or carry worse ones) behave exactly as before.
            int seedRoomsAssigned = 0;
            for (int ci = 0; ci < n; ci++)
                if (_chosenRoom[ci] >= 0) seedRoomsAssigned++;

            if (seedRoomsAssigned > 0)
            {
                long seedRoomScore = RoomStateScore();
                var seedRooms = (int[])_chosenRoom.Clone();
                Array.Fill(_chosenRoom, -1);
                long tAssign = Stopwatch.GetTimestamp();
                AssignInitialRooms();
                RebuildRoomListsAndTotals();
                Interlocked.Add(ref InitAssignMs, (Stopwatch.GetTimestamp() - tAssign) * 1000 / Stopwatch.Frequency);
                if (_roomConf > 0 && InitRoomBfsAllowed())
                {
                    long tBfs2 = Stopwatch.GetTimestamp();
                    // The init deadline must be passed in: the per-class loop below starts a
                    // fresh depth-5 BFS that can itself run for seconds, so guarding only the
                    // call site is not enough (measured 247 s for one call on iku).
                    TryRepairAllRoomConflictsBfs(maxDepth: 5, maxPasses: 2, deadlineTicks: _initRoomDeadlineTicks);
                    Interlocked.Add(ref InitBfsMs, (Stopwatch.GetTimestamp() - tBfs2) * 1000 / Stopwatch.Frequency);
                    Interlocked.Increment(ref InitBfsCalls);
                }
                long greedyRoomScore = RoomStateScore();
                if (seedRoomScore <= greedyRoomScore)
                {
                    Array.Copy(seedRooms, _chosenRoom, n);
                    RebuildRoomListsAndTotals();
                    if (_roomConf > 0)
                        TryRepairConflictingRooms();
                }
            }
        }
        else
        {
            RebuildRoomListsAndTotals();
        }

        // The invariant from here on: the owner's slots and assignedClassrooms must agree with
        // _chosenRoom. FillMissingRooms / the room repairs write only the evaluator, which left
        // 120 lums classes and 2395 iku classes with a room in the evaluator and null in the
        // DTO — the first SetSlotAssignedGenetic afterwards then hit "аудиторія вже зайнята".
        // Syncing here costs one pass over the slots and removes the drift at its source.
        if (_jointRooms)
        {
            // forceIndexRebuild: the seed path assigns through the algorithm unit's own
            // dictionaries, so the owner's assignedClassrooms is still empty here even when
            // the DTO already carries the evaluator's rooms (changed == 0).
            SyncOwnerRoomsFromEvaluator(forceIndexRebuild: true);
        }
        Interlocked.Increment(ref InitSyncCalls);
        if (diag && _logger != null && _jointRooms)
        {
            bool ok = CheckOwnerRoomIndex(out var syncDetail);
            _logger.LogInformation($"ITC-SYNC-PROBE: ok={ok} {(ok ? "" : "first=" + syncDetail)}");
        }
        if (diag && _logger != null)
            _logger.LogInformation($"ITC-SYNC: {BreakdownSummary()} missingCand={missingCandidates} missingRooms={missingRooms} rejectedSeedRooms={rejectedSeedRooms}{rejectLog}");
    }

    /// <summary>
    /// A tracked slot moved in time and kept its room. The owner's room index is keyed by
    /// (date, pair, room), so the entry has to follow the slot; otherwise the index keeps a
    /// stale claim on the previous (date, pair) and the next re-assign there throws.
    /// </summary>
    internal void NoteOwnerTimeMoved(SlotTracker tracker, DateTime prevDate, int prevPair)
    {
        // Точкове перенесення запису індексу лишається (його перевіряють юніт-тести і ним
        // користуються негайні читачі), але додатково позначаємо клас: на межі оператора індекс
        // один раз перебудовується, тож жоден легасі-письменник не лишить його застарілим.
        MarkRoomSyncDirty(tracker.ItcClassIdx);
        _owner.MoveRoomIndexEntry(tracker, prevDate, prevPair);
    }

    internal int Estimate()
    {
        long t0 = Stopwatch.GetTimestamp();
        Interlocked.Increment(ref NEstimates);
        try
        {
            if (_dirtyCount > 0)
                ProcessDirty();

            if (_transientScanDepth == 0 && ++_estimatesSinceVerify >= VerifyEveryNthEstimate)
            {
                _estimatesSinceVerify = 0;
                VerifyAgainstFull();
            }

            long rawScore = ComputeScalarScore();
            long effective = rawScore + (_transientScanDepth > 0 && _roomConf > 0 ? _pendingVirtualDelta : 0L);
            if (_transientScanDepth > 0 && effective > 1_000_000L)
                effective = 1_000_000L;
            return (int)Math.Clamp(effective, int.MinValue + 1L, int.MaxValue);
        }
        finally
        {
            Interlocked.Add(ref TicksEstimate, Stopwatch.GetTimestamp() - t0);
        }
    }

    /// <summary>
    /// Export integrity probe: how many placed meetings carry a <c>ScheduleSlot.Classroom</c>
    /// against how many are required to. The run JSON is written straight from the DTO, so a
    /// mismatch here means the exported schedule is not the one the evaluator scored (iku's
    /// seed has zero classrooms and only operators that write rooms ever fill the DTO).
    /// </summary>
    /// <summary>
    /// Cross-check the owner's <c>assignedClassrooms</c> index against the evaluator state. A
    /// mismatch here is what makes a later restore throw "аудиторія вже зайнята"; the point of
    /// the probe is to name the operator that broke it first.
    /// </summary>
    internal bool CheckOwnerRoomIndex(out string detail)
    {
        detail = string.Empty;
        for (int ci = 0; ci < _model.ClassCount; ci++)
        {
            var trackers = _classTrackers[ci];
            int r = _chosenRoom[ci];
            int k = _chosenTime[ci];
            for (int j = 0; j < trackers.Length; j++)
            {
                var t = trackers[j];
                if (!t.IsAssigned)
                    continue;
                var dto = t.ScheduleSlot.Classroom;
                // A class with no matching candidate is a seed-matching failure, already
                // reported as LastSyncMissingCandidates; it is not an index drift.
                if (k < 0)
                    continue;
                if (!_model.HasRoom[ci])
                {
                    if (dto != null)
                    {
                        detail = $"class {ci} needs no room but carries room {dto.Id}";
                        return false;
                    }
                    continue;
                }
                var expected = r >= 0 ? _roomDtos[r] : null;
                if (!ReferenceEquals(dto, expected))
                {
                    detail = $"class {ci} slot room={dto?.Id.ToString() ?? "null"} evaluator room={(expected?.Id.ToString() ?? "null")}";
                    return false;
                }
                if (dto != null && !_owner.IsRoomIndexedAs(t, dto))
                {
                    detail = $"class {ci} room {dto.Id} is not in assignedClassrooms";
                    return false;
                }
            }
        }
        return true;
    }

    internal void RoomExportCounts(out int withRoom, out int needRoom)
    {
        withRoom = 0;
        needRoom = 0;
        for (int ci = 0; ci < _model.ClassCount; ci++)
        {
            var trackers = _classTrackers[ci];
            bool needs = _model.HasRoom[ci] && _chosenTime[ci] >= 0;
            for (int j = 0; j < trackers.Length; j++)
            {
                if (!trackers[j].IsAssigned)
                    continue;
                if (needs)
                    needRoom++;
                if (trackers[j].ScheduleSlot.Classroom != null)
                    withRoom++;
            }
        }
    }

    internal void ApplyRoomsToOwner()
    {
        if (!_jointRooms) return;
        if (_dirtyCount > 0)
            ProcessDirty();
        for (int ci = 0; ci < _model.ClassCount; ci++)
        {
            int r = _chosenRoom[ci];
            ClassroomDTO? dto = (_model.HasRoom[ci] && r >= 0) ? _roomDtos[r] : null;
            var trackers = _classTrackers[ci];
            for (int j = 0; j < trackers.Length; j++)
                trackers[j].ScheduleSlot.Classroom = dto;
        }
    }

    /// <summary>
    /// Repair the DTO ↔ evaluator room split after a bulk room pass: every assigned slot gets
    /// the room the evaluator holds, and <c>assignedClassrooms</c> is rebuilt so the index is
    /// true again. Only slots that actually differ are written, and the (expensive) index
    /// rebuild is skipped when nothing changed.
    /// Returns the number of slots that were re-pointed.
    /// </summary>
    /// <summary>
    /// Інкрементальний варіант <see cref="SyncOwnerRoomsFromEvaluator"/>: синхронізує DTO і
    /// індекс кімнат лише для класів, у яких з моменту останнього виклику змінювались обрані
    /// час/кімната (0–12 класів замість повного скану). Індекс правиться за O(1) на запис через
    /// <c>Individual.UpdateRoomIndexEntry</c>, без RebuildClassroomIndex().
    /// </summary>
    internal int SyncOwnerRoomsDelta()
    {
        if (!_jointRooms)
            return 0;
        if (_dirtyCount > 0)
            ProcessDirty();
        int n = _roomSyncCount;
        if (n == 0)
            return 0;
        _roomSyncCount = 0;
        int changed = 0;
        for (int i = 0; i < n; i++)
        {
            int ci = _roomSyncList[i];
            _roomSyncFlag[ci] = false;
            if (_chosenTime[ci] < 0)
                continue;
            int r = _chosenRoom[ci];
            ClassroomDTO? dto = (_model.HasRoom[ci] && r >= 0) ? _roomDtos[r] : null;
            var trackers = _classTrackers[ci];
            for (int j = 0; j < trackers.Length; j++)
            {
                var t = trackers[j];
                if (!t.IsAssigned)
                    continue;
                var current = t.ScheduleSlot.Classroom;
                if (ReferenceEquals(current, dto))
                    continue;
                t.ScheduleSlot.Classroom = dto;
                _owner.UpdateRoomIndexEntry(t, current);
                changed++;
            }
        }
        _roomSyncList.Clear();
        // DTO-кімнати пишуть і інші легасі-шляхи (ApplyRoomsToOwner, room polish), які не
        // позначають класи dirty, тож точкового оновлення індексу недостатньо для інваріанта
        // CheckOwnerRoomIndex. Повний rebuild робимо ЛИШЕ коли щось реально змінилось:
        // саме «rebuild на кожному операторі» коштувало −34 % ітерацій у 20c71c0.
        if (changed > 0)
            _owner.RebuildClassroomIndex();
        return changed;
    }

    internal int SyncOwnerRoomsFromEvaluator(bool forceIndexRebuild = false)
    {
        if (!_jointRooms)
            return 0;
        if (_dirtyCount > 0)
            ProcessDirty();

        int changed = 0;
        for (int ci = 0; ci < _model.ClassCount; ci++)
        {
            // A class without a matched candidate keeps whatever it had: it is not placed by
            // us, so rewriting its room would be a guess, not a sync.
            if (_chosenTime[ci] < 0)
                continue;
            int r = _chosenRoom[ci];
            ClassroomDTO? dto = (_model.HasRoom[ci] && r >= 0) ? _roomDtos[r] : null;
            var trackers = _classTrackers[ci];
            for (int j = 0; j < trackers.Length; j++)
            {
                var t = trackers[j];
                if (!t.IsAssigned)
                    continue;
                var current = t.ScheduleSlot.Classroom;
                if (ReferenceEquals(current, dto))
                    continue;
                t.ScheduleSlot.Classroom = dto;
                changed++;
            }
        }

        bool anyTimeMoved = _roomSyncCount > 0;
        if (anyTimeMoved)
        {
            for (int i = 0; i < _roomSyncCount; i++)
                _roomSyncFlag[_roomSyncList[i]] = false;
            _roomSyncList.Clear();
            _roomSyncCount = 0;
        }
        if (changed > 0 || forceIndexRebuild || anyTimeMoved)
            _owner.RebuildClassroomIndex();
        return changed;
    }

    /// <summary>
    /// Write the evaluator's rooms into the owner's slots and refresh
    /// <c>assignedClassrooms</c> so the index matches what the run JSON will contain. Call this
    /// before export; <see cref="ApplyRoomsToOwner"/> alone leaves the index stale.
    /// </summary>
    internal void ApplyRoomsToOwnerAndRebuildIndex()
    {
        ApplyRoomsToOwner();
        if (_jointRooms)
            _owner.RebuildClassroomIndex();
    }

    internal string BreakdownSummary()
        => $"score={ComputeScalarScore()} mixed={_nMixed} time={_timePen} room={_roomPen} roomConf={_roomConf} dist={_softDistPen} hardVio={_hardDistVio} hardSR={_hardSameRoomVio} softSR={_softSameRoomPen} mdlSoft={_mdlSoftPen} mdlHard={_mdlHardVio}";

    /// <summary>
    /// Sum of the components whose weight is 1e6 or 1e7 in
    /// <see cref="ComputeScalarScore"/>: unassigned classes, hard dist violations and
    /// hard SameRoom violations. A neutral (score-preserving) move is only worth
    /// keeping when this did not grow.
    /// </summary>
    internal long HardPenaltyTotal => _nMixed + _hardDistVio + _hardSameRoomVio;

    /// <summary>
    /// Soft non-room (distribution) penalty, exactly the term
    /// <c>weights.distribution</c> multiplies. Exposed so a test can pin our
    /// Precedence verdicts against tools/score.py without parsing log strings.
    /// </summary>
    internal long SoftDistPenalty => _softDistPen;

    /// <summary>Live room-conflict count (0 for a room-feasible schedule).</summary>
    internal long RoomConflicts => _roomConf;

    /// <summary>
    /// Opt-in (ITC_DIAG_CONF=1) dump of the classes that currently carry a room conflict.
    /// Diagnostic only: it explains a rejected seed whose official score is clean.
    /// </summary>
    internal string ConflictedClassSummary(int max)
    {
        if (_roomConf == 0)
            return "roomConf 0 (none)";
        var sb = new System.Text.StringBuilder("roomConf=").Append(_roomConf);
        int shown = 0;
        for (int ci = 0; ci < _model.ClassCount && shown < max; ci++)
        {
            int k = _chosenTime[ci], r = _chosenRoom[ci];
            if (k < 0 || r < 0) continue;
            int overlaps = CountRoomOverlaps(ci, k, r, out int blocker);
            bool allBlocked = _model.CandAllRoomsBlocked[k];
            if (overlaps == 0 && !allBlocked) continue;
            sb.Append(" | id=").Append(_model.ClassIds[ci])
              .Append(" k=").Append(k)
              .Append(" room=").Append(_model.RoomIds[r])
              .Append(" start=").Append(_model.CandStart[k])
              .Append(" len=").Append(_model.CandEnd[k] - _model.CandStart[k])
              .Append(" overlaps=").Append(overlaps)
              .Append(" blockerId=").Append(blocker >= 0 ? _model.ClassIds[blocker] : -1)
              .Append(" allBlocked=").Append(allBlocked ? 1 : 0);
            shown++;
        }
        return sb.ToString();
    }

    internal ItcProblemModel Model => _model;
    internal bool JointRooms => _jointRooms;
    internal long CurrentRoomConflicts => _roomConf;
    internal long CurrentHardViolations => _nMixed + _hardDistVio + _hardSameRoomVio + _mdlHardVio;

    /// <summary>
    /// Feasibility distance in one comparable unit: one hard violation costs one full week
    /// (a hard pair fails every week), one room conflict costs one week. iku has NrWeeks=14,
    /// so 1 hardSR == 14 roomConf and LAHC may trade one for the other while repairing.
    /// </summary>
    internal long CurrentInfeasibility(int nrWeeks)
        => (long)nrWeeks * CurrentHardViolations + CurrentRoomConflicts;

    /// <summary>Soft objective (time + room + distribution), excluding every hard penalty.</summary>
    internal long CurrentSoftCost()
        => _model.WeightTime * _timePen
         + _model.WeightRoom * _roomPen
         + _model.WeightDist * (_softDistPen + _softSameRoomPen + _mdlSoftPen);

    /// <summary>
    /// Classes taking part in a room overlap (or carrying an all-rooms-blocked candidate).
    /// Walks the room chains and the (day, week, slot) overlap test; no allocations beyond
    /// the caller's list. Used by the Phase-1 conflict pool of OP:20.
    /// </summary>
    internal int CollectRoomConflictedClasses(List<int> outClasses, int cap)
    {
        outClasses.Clear();
        if (_dirtyCount > 0)
            ProcessDirty();
        if (!_jointRooms || cap <= 0)
            return 0;

        for (int r = 0; r < _model.RoomCount && outClasses.Count < cap; r++)
        {
            for (int ca = _roomHead[r]; ca >= 0 && outClasses.Count < cap; ca = _roomNext[ca])
            {
                int ka = _chosenTime[ca];
                if (ka < 0)
                    continue;
                for (int cb = _roomNext[ca]; cb >= 0 && outClasses.Count < cap; cb = _roomNext[cb])
                {
                    int kb = _chosenTime[cb];
                    if (kb < 0)
                        continue;
                    if (!TimesOverlap(ka, kb))
                        continue;
                    if (!outClasses.Contains(ca)) outClasses.Add(ca);
                    if (outClasses.Count < cap && !outClasses.Contains(cb)) outClasses.Add(cb);
                }
            }
        }

        for (int ci = 0; ci < _model.ClassCount && outClasses.Count < cap; ci++)
        {
            int k = _chosenTime[ci];
            if (k < 0 || !_model.HasRoom[ci])
                continue;
            if (_chosenRoom[ci] < 0 || _model.CandAllRoomsBlocked[k])
                if (!outClasses.Contains(ci))
                    outClasses.Add(ci);
        }
        return outClasses.Count;
    }

    private bool TimesOverlap(int ka, int kb)
        => _model.CandStart[ka] < _model.CandEnd[kb] &&
           _model.CandStart[kb] < _model.CandEnd[ka] &&
           (_model.CandDays[ka] & _model.CandDays[kb]) != 0 &&
           (_model.CandWeeks[ka] & _model.CandWeeks[kb]) != 0;
    internal int GetChosenTime(int ci) => _chosenTime[ci];
    internal int GetChosenRoom(int ci) => _chosenRoom[ci];

    /// <summary>
    /// True when the evaluator's chosen (time, room) state equals the caller's snapshot.
    /// Used by the lazy ITC best materialisation to clone the live population head only when
    /// it already *is* the best (one clone at FINISH instead of one per improvement).
    /// </summary>
    internal bool ChosenStateEquals(int[] time, int[] room)
    {
        if (_dirtyCount > 0)
            ProcessDirty();
        int n = _model.ClassCount;
        if (time.Length < n || room.Length < n)
            return false;
        for (int ci = 0; ci < n; ci++)
            if (_chosenTime[ci] != time[ci] || _chosenRoom[ci] != room[ci])
                return false;
        return true;
    }
    internal ClassroomDTO? GetRoomDto(int r) => (r >= 0 && r < _roomDtos.Length) ? _roomDtos[r] : null;
    internal SlotTracker? GetClassFirstTracker(int ci) => _classFirstTracker[ci];
    internal SlotTracker[] GetClassTrackers(int ci) => _classTrackers[ci];
    internal bool IsPairViolatedTime(int pIdx, int ka, int kb) => IsHardPairTimeConflict(pIdx, ka, kb);

    /// <summary>Violation of one distribution pair at the current chosen state (hot-class scan).</summary>
    internal bool IsPairViolatedNow(int pIdx)
    {
        int a = _model.PairA[pIdx];
        int b = _model.PairB[pIdx];
        return IsPairViolated(pIdx, _chosenTime[a], _chosenTime[b], _chosenRoom[a], _chosenRoom[b]);
    }

    internal bool IsHardPairTimeConflict(int pIdx, int ka, int kb)
    {
        if (ka < 0 || kb < 0) return false;
        if (_model.PairType[pIdx] != ItcPairType.SameAttendees)
            return IsPairViolated(pIdx, ka, kb, -1, -1);

        uint da = _model.CandDays[ka], db = _model.CandDays[kb];
        if ((da & db) == 0) return false;
        uint wa = _model.CandWeeks[ka], wb = _model.CandWeeks[kb];
        if ((wa & wb) == 0) return false;
        int sa = _model.CandStart[ka], ea = _model.CandEnd[ka];
        int sb = _model.CandStart[kb], eb = _model.CandEnd[kb];
        if (sa < eb && sb < ea) return true;
        int minTv = _model.GetMinTravelBetween(_model.PairA[pIdx], _model.PairB[pIdx]);
        return minTv > 0 && !((ea + minTv <= sb) || (eb + minTv <= sa));
    }

    internal void FlushDirtyInScan()
    {
        if (_dirtyCount > 0)
            ProcessDirty();
    }

    internal (int ClassIdx, int TimeK, int RoomR)[] CaptureClassStates(IReadOnlyList<int> classes)
    {
        if (_dirtyCount > 0)
            ProcessDirty();

        var result = new (int ClassIdx, int TimeK, int RoomR)[classes.Count];
        int count = 0;
        for (int i = 0; i < classes.Count; i++)
        {
            int ci = classes[i];
            bool dup = false;
            for (int j = 0; j < count; j++)
            {
                if (result[j].ClassIdx == ci)
                {
                    dup = true;
                    break;
                }
            }
            if (!dup)
                result[count++] = (ci, _chosenTime[ci], _chosenRoom[ci]);
        }
        if (count < result.Length)
            Array.Resize(ref result, count);
        return result;
    }

    internal void RestoreClassStatesExact(ReadOnlySpan<(int ClassIdx, int TimeK, int RoomR)> saved)
    {
        if (saved.Length == 0)
            return;

        if (_dirtyCount > 0)
        {
            int write = 0;
            for (int i = 0; i < _dirtyCount; i++)
            {
                int ci = _dirtyList[i];
                bool inSaved = false;
                for (int j = 0; j < saved.Length; j++)
                {
                    if (saved[j].ClassIdx == ci)
                    {
                        inSaved = true;
                        break;
                    }
                }
                if (inSaved)
                    _dirtyFlags[ci] = false;
                else
                    _dirtyList[write++] = ci;
            }
            for (int i = write; i < _dirtyCount; i++)
                _dirtyList[i] = 0;
            _dirtyCount = write;

            if (_dirtyCount > 0)
                ProcessDirty();
        }

        _pendingVirtualDelta = 0L;
        _lastShiftBlocker = -1;
        _lastShiftPrevRoom = -1;

        for (int i = 0; i < saved.Length; i++)
        {
            int ci = saved[i].ClassIdx;
            RemoveClassState(ci, _chosenTime[ci], _chosenRoom[ci]);
        }

        for (int i = 0; i < saved.Length; i++)
        {
            var (ci, origK, origR) = saved[i];
            PlaceClassStateExact(ci, origK, origR);
        }
    }

    /// <summary>
    /// Atomic multi-class <c>(time, room)</c> transition: every class in
    /// <paramref name="states"/> is removed from the incremental structures
    /// <em>before</em> any of them is re-placed.
    /// <para>
    /// This is the primitive a pairwise time swap needs. Removing and
    /// re-placing one class at a time would expose an intermediate state where
    /// A already moved and B has not, which (a) inflates the transient hard
    /// penalty and (b) makes the room-overlap bookkeeping see a conflict that
    /// the final configuration does not have. Both phases only touch the
    /// classes in <paramref name="states"/>, so the running totals stay
    /// drift-free (<c>drifts=0</c>) exactly like
    /// <see cref="RestoreClassStatesExact"/>.
    /// </para>
    /// <para>
    /// Pending dirty flags of the same classes are dropped instead of processed: the
    /// caller has already decided the exact landing state, and letting
    /// <c>ProcessDirty</c> re-derive it would let <see cref="PlaceClassState"/> pick a
    /// different room than the one written to the owner DTO.
    /// </para>
    /// </summary>
    internal void ApplyClassStatesExact(ReadOnlySpan<(int ClassIdx, int TimeK, int RoomR)> states)
    {
        if (states.Length == 0)
            return;

        DropPendingDirty(states);

        _pendingVirtualDelta = 0L;
        _lastShiftBlocker = -1;
        _lastShiftPrevRoom = -1;

        for (int i = 0; i < states.Length; i++)
        {
            int ci = states[i].ClassIdx;
            RemoveClassState(ci, _chosenTime[ci], _chosenRoom[ci]);
        }

        for (int i = 0; i < states.Length; i++)
            PlaceClassStateExact(states[i].ClassIdx, states[i].TimeK, states[i].RoomR);
    }

    /// <summary>
    /// Removes the given classes from the pending-dirty queue (they are about to be
    /// placed explicitly) and flushes whatever else was queued.
    /// </summary>
    private void DropPendingDirty(ReadOnlySpan<(int ClassIdx, int TimeK, int RoomR)> states)
    {
        if (_dirtyCount == 0)
            return;

        int write = 0;
        for (int i = 0; i < _dirtyCount; i++)
        {
            int ci = _dirtyList[i];
            bool drop = false;
            for (int j = 0; j < states.Length; j++)
            {
                if (states[j].ClassIdx == ci)
                {
                    drop = true;
                    break;
                }
            }
            if (drop)
                _dirtyFlags[ci] = false;
            else
                _dirtyList[write++] = ci;
        }
        for (int i = write; i < _dirtyCount; i++)
            _dirtyList[i] = 0;
        _dirtyCount = write;

        if (_dirtyCount > 0)
            ProcessDirty();
    }

    /// <summary>
    /// Picks the room with the fewest overlapping classes at <paramref name="k"/>
    /// while treating every class in <paramref name="ignored"/> as already moved
    /// away. Returns <c>-1</c> when the class needs no room or has no allowed
    /// room left; <paramref name="conflicts"/> is the overlap count of the
    /// returned room (<c>int.MaxValue</c> when nothing is placeable).
    /// </summary>
    /// <summary>
    /// Classes currently placed in <paramref name="r"/>, in room-chain order, at most
    /// <paramref name="cap"/> of them. This is the ruin seed for the ITC ruin-and-recreate:
    /// one room is a natural cluster because every member competes for the same resource.
    /// </summary>
    internal int CollectClassesInRoom(int r, List<int> into, HashSet<int> seen, int cap)
    {
        if (r < 0 || r >= _roomHead.Length)
            return 0;
        int added = 0;
        for (int cj = _roomHead[r]; cj >= 0 && added < cap; cj = _roomNext[cj])
        {
            if (!seen.Add(cj))
                continue;
            into.Add(cj);
            added++;
        }
        return added;
    }

    internal int FindBestRoomIgnoring(int ci, int k, HashSet<int>? ignored, out int conflicts)
    {
        conflicts = int.MaxValue;
        if (k < 0 || !_jointRooms || !_model.HasRoom[ci])
            return -1;
        if (_model.CandAllRoomsBlocked[k])
            return -1;

        var rooms = _model.CandAllowedRooms[k];
        int best = -1;
        long bestTie = long.MaxValue;
        for (int i = 0; i < rooms.Length; i++)
        {
            int r = rooms[i];
            int conf = CountRoomOverlapsExcluding(ci, k, r, ignored, out _);
            long tie = _model.WeightRoom * _model.GetClassRoomPen(ci, r) + EvalRoomChoiceCost(ci, k, r);
            if (conf < conflicts || (conf == conflicts && tie < bestTie))
            {
                conflicts = conf;
                best = r;
                bestTie = tie;
            }
        }
        return best;
    }

    /// <summary>
    /// Converts hard SameRoom pairs into a room assignment the schedule can actually
    /// satisfy: for every violated hard SameRoom pair, returns the two class indices
    /// and the pair index. Used only by the feasibility repair, which is gated on a
    /// non-empty violation count.
    /// </summary>
    internal int CollectViolatedHardSameRoomPairs(List<(int PairIdx, int A, int B)> outPairs, int cap)
    {
        outPairs.Clear();
        if (_dirtyCount > 0)
            ProcessDirty();
        for (int pIdx = 0; pIdx < _model.PairType.Length; pIdx++)
        {
            if (_model.PairType[pIdx] != ItcPairType.SameRoom || !_model.PairHard[pIdx])
                continue;
            int a = _model.PairA[pIdx];
            int b = _model.PairB[pIdx];
            if (_chosenTime[a] < 0 || _chosenTime[b] < 0)
                continue;
            if (!IsPairViolated(pIdx, _chosenTime[a], _chosenTime[b], _chosenRoom[a], _chosenRoom[b]))
                continue;
            outPairs.Add((pIdx, a, b));
            if (outPairs.Count >= cap)
                break;
        }
        return outPairs.Count;
    }

    /// <summary>
    /// Room that is allowed for both classes at their chosen times and free of classes
    /// outside <paramref name="ignored"/>. Returns <c>-1</c> when the two allowed-room
    /// sets do not intersect on anything free.
    /// </summary>
    internal int FindCommonFreeRoom(int ci, int ki, int cj, int kj, HashSet<int>? ignored)
    {
        if (!_jointRooms || ki < 0 || kj < 0)
            return -1;
        if (_model.CandAllRoomsBlocked[ki] || _model.CandAllRoomsBlocked[kj])
            return -1;

        var ra = _model.CandAllowedRooms[ki];
        var rb = _model.CandAllowedRooms[kj];
        if (ra.Length > rb.Length)
        {
            (ra, rb) = (rb, ra);
        }

        int best = -1;
        long bestTie = long.MaxValue;
        for (int i = 0; i < ra.Length; i++)
        {
            int r = ra[i];
            bool inOther = false;
            for (int j = 0; j < rb.Length; j++)
            {
                if (rb[j] == r)
                {
                    inOther = true;
                    break;
                }
            }
            if (!inOther)
                continue;
            if (CountRoomOverlapsExcluding(ci, ki, r, ignored, out _) != 0)
                continue;
            if (CountRoomOverlapsExcluding(cj, kj, r, ignored, out _) != 0)
                continue;
            long tie = _model.WeightRoom * (_model.GetClassRoomPen(ci, r) + _model.GetClassRoomPen(cj, r))
                       + EvalRoomChoiceCost(ci, ki, r) + EvalRoomChoiceCost(cj, kj, r);
            if (tie < bestTie)
            {
                bestTie = tie;
                best = r;
            }
        }
        return best;
    }

    /// <summary>
    /// Classes that take part in at least one violated hard (non SameRoom) pair.
    /// </summary>
    internal int CollectHardDistViolatedClasses(List<int> outClasses, int cap)
    {
        outClasses.Clear();
        if (_dirtyCount > 0)
            ProcessDirty();
        for (int pIdx = 0; pIdx < _model.PairType.Length; pIdx++)
        {
            if (!_model.PairHard[pIdx] || _model.PairType[pIdx] == ItcPairType.SameRoom)
                continue;
            int a = _model.PairA[pIdx];
            int b = _model.PairB[pIdx];
            if (_chosenTime[a] < 0 || _chosenTime[b] < 0)
                continue;
            if (!IsPairViolated(pIdx, _chosenTime[a], _chosenTime[b], _chosenRoom[a], _chosenRoom[b]))
                continue;
            if (!outClasses.Contains(a)) outClasses.Add(a);
            if (!outClasses.Contains(b)) outClasses.Add(b);
            if (outClasses.Count >= cap)
                break;
        }
        return outClasses.Count;
    }

    /// <summary>
    /// Public entry point of the multi-hop room augmenting-path repair, so the
    /// feasibility operator can run it with a larger pass budget than the in-search
    /// polish. Every step goes through <see cref="TransitionRoomOnly"/>, so the
    /// running room totals stay exact.
    /// </summary>
    internal long RunRoomConflictRepairBfs(int maxDepth = 5, int maxPasses = 64, long deadlineTicks = long.MaxValue)
        => TryRepairAllRoomConflictsBfs(maxDepth, maxPasses, deadlineTicks);

    /// <summary>
    /// True when <paramref name="r"/> is an allowed room for <paramref name="ci"/> at
    /// <paramref name="k"/> and no class outside <paramref name="ignored"/> occupies it
    /// in an overlapping time. Used by the OP:15 exchange, which hands each side the
    /// room the other one just vacated: that is the only way to stay room-feasible on
    /// a grid where nearly every (time, room) pair is already taken.
    /// </summary>
    internal bool IsRoomFreeIgnoring(int ci, int k, int r, HashSet<int>? ignored)
    {
        if (!_jointRooms || !_model.HasRoom[ci] || k < 0 || r < 0)
            return false;
        if (_model.CandAllRoomsBlocked[k])
            return false;

        bool allowed = false;
        var rooms = _model.CandAllowedRooms[k];
        for (int i = 0; i < rooms.Length; i++)
        {
            if (rooms[i] == r)
            {
                allowed = true;
                break;
            }
        }
        if (!allowed)
            return false;

        return CountRoomOverlapsExcluding(ci, k, r, ignored, out _) == 0;
    }

    /// <summary>
    /// Blocking classes of <paramref name="candK"/> on <paramref name="ci"/>'s hard
    /// non-room pairs, capped at <paramref name="cap"/>. The listing counterpart of
    /// <see cref="CountHardTimeBlockers"/>: a swap needs the blocker identity, not
    /// just how many there are.
    /// </summary>
    internal int CollectHardTimeBlockers(
        int ci,
        int candK,
        HashSet<int>? ignoreClasses,
        Dictionary<int, int>? pendingTimes,
        int cap,
        List<int> outBlockers)
    {
        outBlockers.Clear();
        if (candK < 0 || cap <= 0)
            return 0;

        var pairs = _model.HardNonRoomPairsOfClass[ci];
        for (int i = 0; i < pairs.Length; i++)
        {
            int pIdx = pairs[i];
            int a = _model.PairA[pIdx];
            int b = _model.PairB[pIdx];
            int other = a == ci ? b : a;

            int ko;
            if (pendingTimes != null && pendingTimes.TryGetValue(other, out int pk))
                ko = pk;
            else if (ignoreClasses != null && ignoreClasses.Contains(other))
                continue;
            else
                ko = _chosenTime[other];
            if (ko < 0)
                continue;

            int ka = a == ci ? candK : ko;
            int kb = b == ci ? candK : ko;
            if (!IsHardPairTimeConflict(pIdx, ka, kb))
                continue;

            if (!outBlockers.Contains(other))
            {
                outBlockers.Add(other);
                if (outBlockers.Count >= cap)
                    return outBlockers.Count;
            }
        }
        return outBlockers.Count;
    }

    private void PlaceClassStateExact(int ci, int origK, int origR)
    {
        if (origK < 0)
        {
            _chosenTime[ci] = -1;
            _chosenRoom[ci] = -1;
            _nMixed++;
            return;
        }

        _timePen += _model.CandPenalty[origK];
        _chosenTime[ci] = origK;
        _chosenRoom[ci] = origR;
        if (_jointRooms && origR >= 0)
        {
            int addConf = CountRoomOverlaps(ci, origK, origR, out _);
            if (_model.CandAllRoomsBlocked[origK]) addConf++;
            _roomConf += addConf;
            _roomPen += _model.GetClassRoomPen(ci, origR);
            LinkIntoRoom(ci, origR);
        }

        ApplyClassPairsDelta(ci, sign: 1);
        ApplyClassMdlDelta(ci, origK, sign: 1);
    }

    internal void TryRevertRoomShift(int shiftBlocker, int shiftPrevRoom)
    {
        if (!_jointRooms || _transientScanDepth != 0 || shiftBlocker < 0 || shiftPrevRoom < 0)
            return;

        int kj = _chosenTime[shiftBlocker];
        if (kj >= 0 && _chosenRoom[shiftBlocker] != shiftPrevRoom &&
            CountRoomOverlaps(shiftBlocker, kj, shiftPrevRoom, out _) == 0)
        {
            TransitionRoomOnly(shiftBlocker, shiftPrevRoom);
        }
    }

    internal int CountHardTimeBlockers(
        int ci,
        int candK,
        HashSet<int>? ignoreClasses,
        Dictionary<int, int>? pendingTimes,
        int stopAfter)
    {
        if (candK < 0) return 0;
        var pairs = _model.HardNonRoomPairsOfClass[ci];
        if (pairs.Length == 0) return 0;

        int cap = Math.Max(0, stopAfter) + 1;
        Span<int> seen = cap <= 64 ? stackalloc int[cap] : new int[cap];
        int count = 0;

        for (int i = 0; i < pairs.Length; i++)
        {
            int pIdx = pairs[i];
            int a = _model.PairA[pIdx];
            int b = _model.PairB[pIdx];
            int other = a == ci ? b : a;

            bool isPending = false;
            int ko;
            if (pendingTimes != null && pendingTimes.TryGetValue(other, out int pk))
            {
                ko = pk;
                isPending = true;
            }
            else if (ignoreClasses != null && ignoreClasses.Contains(other))
            {
                continue;
            }
            else
            {
                ko = _chosenTime[other];
            }
            if (ko < 0) continue;

            int ka = a == ci ? candK : ko;
            int kb = b == ci ? candK : ko;
            if (!IsHardPairTimeConflict(pIdx, ka, kb))
                continue;

            if (isPending)
                return stopAfter + 1;

            bool alreadySeen = false;
            for (int s = 0; s < count; s++)
            {
                if (seen[s] == other)
                {
                    alreadySeen = true;
                    break;
                }
            }
            if (!alreadySeen)
            {
                if (count >= cap)
                    return count;
                seen[count++] = other;
                if (count > stopAfter)
                    return count;
            }
        }
        return count;
    }

    private int CountRoomOverlapsExcluding(int ci, int k, int r, HashSet<int>? ignoreClasses, out int singleBlocker)
    {
        if (ignoreClasses == null)
            return CountRoomOverlaps(ci, k, r, out singleBlocker);

        singleBlocker = -1;
        if (r < 0 || k < 0) return 0;

        int st = _model.CandStart[k], en = _model.CandEnd[k];
        uint dm = _model.CandDays[k], wm = _model.CandWeeks[k];
        int conf = 0;
        for (int cj = _roomHead[r]; cj >= 0; cj = _roomNext[cj])
        {
            if (cj == ci || ignoreClasses.Contains(cj))
                continue;
            int kj = _chosenTime[cj];
            if (kj < 0) continue;
            if (st < _model.CandEnd[kj] && _model.CandStart[kj] < en &&
                (dm & _model.CandDays[kj]) != 0 && (wm & _model.CandWeeks[kj]) != 0)
            {
                conf++;
                singleBlocker = conf == 1 ? cj : -1;
            }
        }
        return conf;
    }

    internal void GetRoomOverlappingClasses(int ci, int k, int r, List<int> outBlockers)
    {
        outBlockers.Clear();
        if (k < 0 || r < 0) return;
        int st = _model.CandStart[k], en = _model.CandEnd[k];
        uint dm = _model.CandDays[k], wm = _model.CandWeeks[k];
        for (int cj = _roomHead[r]; cj >= 0; cj = _roomNext[cj])
        {
            if (cj == ci) continue;
            int kj = _chosenTime[cj];
            if (kj < 0) continue;
            if (st < _model.CandEnd[kj] && _model.CandStart[kj] < en &&
                (dm & _model.CandDays[kj]) != 0 && (wm & _model.CandWeeks[kj]) != 0)
            {
                if (!outBlockers.Contains(cj))
                    outBlockers.Add(cj);
            }
        }
    }

    internal bool HasFreeRoomExcluding(int ci, int k, int forbiddenRoom)
    {
        if (!_jointRooms || !_model.HasRoom[ci]) return true;
        if (k < 0 || _model.CandAllRoomsBlocked[k]) return false;
        var rooms = _model.CandAllowedRooms[k];
        for (int i = 0; i < rooms.Length; i++)
        {
            int r = rooms[i];
            if (r == forbiddenRoom) continue;
            if (!HasAnyRoomOverlap(ci, k, r))
                return true;
        }
        return false;
    }

    internal bool AreHardPairCompatibleTwo(int ci, int ki, int cj, int kj)
    {
        if (ki < 0 || kj < 0) return true;
        var pairs = _model.HardNonRoomPairsOfClass[ci];
        for (int i = 0; i < pairs.Length; i++)
        {
            int pIdx = pairs[i];
            int a = _model.PairA[pIdx];
            int b = _model.PairB[pIdx];
            int other = a == ci ? b : a;
            if (other != cj) continue;
            int ka = a == ci ? ki : kj;
            int kb = b == ci ? ki : kj;
            if (IsHardPairTimeConflict(pIdx, ka, kb))
                return false;
        }
        return true;
    }

    internal bool AreHardTimePairsSatisfied(
        int ci,
        int candK,
        HashSet<int>? ignoreClasses = null,
        Dictionary<int, int>? pendingTimes = null)
    {
        if (candK < 0) return true;
        var pairs = _model.HardNonRoomPairsOfClass[ci];
        for (int i = 0; i < pairs.Length; i++)
        {
            int pIdx = pairs[i];
            int a = _model.PairA[pIdx];
            int b = _model.PairB[pIdx];
            int other = a == ci ? b : a;
            int ko;
            if (pendingTimes != null && pendingTimes.TryGetValue(other, out int pk))
                ko = pk;
            else if (ignoreClasses != null && ignoreClasses.Contains(other))
                continue;
            else
                ko = _chosenTime[other];
            if (ko < 0) continue;

            int ka = a == ci ? candK : ko;
            int kb = b == ci ? candK : ko;
            if (IsHardPairTimeConflict(pIdx, ka, kb))
                return false;
        }
        return true;
    }

    internal int GetMinConflictRoomBlockers(
        int ci,
        int candK,
        List<int> outBlockers,
        HashSet<int>? ignoreClasses = null)
    {
        if (!_jointRooms || !_model.HasRoom[ci] || candK < 0 || _model.CandAllRoomsBlocked[candK])
            return 0;

        var candRooms = _model.CandAllowedRooms[candK];
        if (candRooms.Length == 0)
            return 0;

        int st = _model.CandStart[candK], en = _model.CandEnd[candK];
        uint dm = _model.CandDays[candK], wm = _model.CandWeeks[candK];

        int bestConf = int.MaxValue;
        int bestRoom = -1;
        long bestTieCost = long.MaxValue;

        for (int ri = 0; ri < candRooms.Length; ri++)
        {
            int r = candRooms[ri];
            int conf = 0;
            int onlyBlocker = -1;
            for (int cj = _roomHead[r]; cj >= 0; cj = _roomNext[cj])
            {
                if (cj == ci || (ignoreClasses != null && ignoreClasses.Contains(cj)))
                    continue;
                int kj = _chosenTime[cj];
                if (kj < 0) continue;
                if (st < _model.CandEnd[kj] && _model.CandStart[kj] < en &&
                    (dm & _model.CandDays[kj]) != 0 && (wm & _model.CandWeeks[kj]) != 0)
                {
                    conf++;
                    onlyBlocker = conf == 1 ? cj : -1;
                }
            }

            if (conf == 0)
                return 0;

            if (conf == 1 && onlyBlocker >= 0 && _model.HardSameRoomGroup[onlyBlocker] < 0 &&
                TryFindBestFreeRoomForShift(onlyBlocker, _chosenTime[onlyBlocker], r, out _, out _))
                return 0;

            long tieCost = _model.WeightRoom * _model.GetClassRoomPen(ci, r) + EvalRoomChoiceCost(ci, candK, r);
            if (conf < bestConf || (conf == bestConf && tieCost < bestTieCost))
            {
                bestConf = conf;
                bestRoom = r;
                bestTieCost = tieCost;
            }
        }

        if (bestRoom >= 0)
        {
            for (int cj = _roomHead[bestRoom]; cj >= 0; cj = _roomNext[cj])
            {
                if (cj == ci || (ignoreClasses != null && ignoreClasses.Contains(cj)))
                    continue;
                int kj = _chosenTime[cj];
                if (kj < 0) continue;
                if (st < _model.CandEnd[kj] && _model.CandStart[kj] < en &&
                    (dm & _model.CandDays[kj]) != 0 && (wm & _model.CandWeeks[kj]) != 0)
                {
                    if (!outBlockers.Contains(cj))
                        outBlockers.Add(cj);
                }
            }
        }
        return bestConf == int.MaxValue ? 0 : bestConf;
    }

    internal long ComputeCandidateLocalSoftScore(
        int ci,
        int candK,
        HashSet<int>? ignoreClasses = null,
        Dictionary<int, int>? pendingTimes = null,
        bool penalizeBusyRoomHeavy = true)
    {
        if (candK < 0) return 10_000_000L;
        long score = _model.WeightTime * _model.CandPenalty[candK];

        int start = _model.AdjOff[ci];
        int end = _model.AdjOff[ci + 1];
        for (int idx = start; idx < end; idx++)
        {
            int pIdx = _model.AdjPairs[idx];
            if (_model.PairHard[pIdx]) continue;
            var pt = _model.PairType[pIdx];
            if (pt is ItcPairType.SameRoom or ItcPairType.DifferentRoom) continue;

            int a = _model.PairA[pIdx];
            int b = _model.PairB[pIdx];
            int other = a == ci ? b : a;
            int ko;
            if (pendingTimes != null && pendingTimes.TryGetValue(other, out int pk))
                ko = pk;
            else if (ignoreClasses != null && ignoreClasses.Contains(other))
                continue;
            else
                ko = _chosenTime[other];
            if (ko < 0) continue;

            int ka = a == ci ? candK : ko;
            int kb = b == ci ? candK : ko;
            int ra = _chosenRoom[a], rb = _chosenRoom[b];
            if (IsPairViolated(pIdx, ka, kb, ra, rb))
                score += _model.WeightDist * _model.PairPenalty[pIdx];
        }

        if (_jointRooms && _model.HasRoom[ci])
        {
            var rooms = _model.CandAllowedRooms[candK];
            if (rooms.Length > 0)
            {
                bool hasFree = false;
                long minFreeRoomCost = long.MaxValue;
                int minConf = int.MaxValue;
                long minBusyRoomCost = long.MaxValue;
                bool canShift = !_model.CandAllRoomsBlocked[candK];

                for (int ri = 0; ri < rooms.Length; ri++)
                {
                    int r = rooms[ri];
                    int conf = CountRoomOverlapsExcluding(ci, candK, r, ignoreClasses, out int onlyBlocker);
                    if (_model.CandAllRoomsBlocked[candK]) conf++;
                    long rc = _model.WeightRoom * _model.GetClassRoomPen(ci, r) + EvalRoomChoiceCost(ci, candK, r);

                    if (canShift && conf == 0)
                    {
                        hasFree = true;
                        if (rc < minFreeRoomCost)
                            minFreeRoomCost = rc;
                    }
                    else if (canShift && conf == 1 && onlyBlocker >= 0 &&
                             _chosenTime[onlyBlocker] >= 0 &&
                             _model.HardSameRoomGroup[onlyBlocker] < 0 &&
                             TryFindBestFreeRoomForShift(onlyBlocker, _chosenTime[onlyBlocker], r, out _, out long bDelta))
                    {
                        hasFree = true;
                        long scShift = rc + bDelta;
                        if (scShift < minFreeRoomCost)
                            minFreeRoomCost = scShift;
                    }

                    if (conf < minConf || (conf == minConf && rc < minBusyRoomCost))
                    {
                        minConf = conf;
                        minBusyRoomCost = rc;
                    }
                }

                if (hasFree)
                    score += minFreeRoomCost;
                else if (penalizeBusyRoomHeavy)
                    score += 1_000_000L + (long)minConf * 10_000L + minBusyRoomCost;
                else
                    score += (long)minConf * 250L + minBusyRoomCost;
            }
        }

        return score;
    }

    internal void CollectLiveHotspots(
        List<(int ClassIdx, long Regret)> topClasses,
        List<(int CliqueIdx, long WCost)> topCliques)
    {
        if (_dirtyCount > 0)
            ProcessDirty();

        topClasses.Clear();
        topCliques.Clear();

        for (int ci = 0; ci < _model.ClassCount; ci++)
        {
            int k = _chosenTime[ci];
            if (k < 0) continue;

            long timeGap = _model.WeightTime * Math.Max(0, _model.CandPenalty[k] - _model.MinTimePen[ci]);
            int r = _chosenRoom[ci];
            long roomGap = (_jointRooms && _model.HasRoom[ci] && r >= 0)
                ? _model.WeightRoom * Math.Max(0, _model.GetClassRoomPen(ci, r) - _model.MinRoomPen[ci])
                : 0L;

            long distPen = 0L;
            int start = _model.AdjOff[ci];
            int end = _model.AdjOff[ci + 1];
            for (int idx = start; idx < end; idx++)
            {
                int pIdx = _model.AdjPairs[idx];
                if (_model.PairHard[pIdx]) continue;
                int a = _model.PairA[pIdx];
                int b = _model.PairB[pIdx];
                if (IsPairViolated(pIdx, _chosenTime[a], _chosenTime[b], _chosenRoom[a], _chosenRoom[b]))
                    distPen += _model.WeightDist * _model.PairPenalty[pIdx];
            }

            var mdls = _model.MdlOfClass[ci];
            for (int mi = 0; mi < mdls.Length; mi++)
            {
                int m = mdls[mi];
                if (_model.MdlHard[m]) continue;
                int vio = _mdlOverSum[m] / _model.NrWeeks;
                if (vio > 0)
                    distPen += _model.WeightDist * vio * _model.MdlPenalty[m];
            }

            long regret = timeGap + roomGap + distPen;
            if (regret > 0)
                topClasses.Add((ci, regret));
        }

        topClasses.Sort((a, b) => b.Regret.CompareTo(a.Regret));

        for (int g = 0; g < _model.SoftCliqueCount; g++)
        {
            var pt = _model.SoftCliqueType[g];
            if (pt == ItcPairType.SameRoom && !_jointRooms)
                continue;
            var cs = _model.SoftCliqueClasses[g];
            int vios = 0;
            for (int i = 0; i < cs.Length; i++)
            {
                int ca = cs[i];
                int ka = _chosenTime[ca];
                if (ka < 0) continue;
                int ra = _chosenRoom[ca];
                for (int j = i + 1; j < cs.Length; j++)
                {
                    int cb = cs[j];
                    int kb = _chosenTime[cb];
                    if (kb < 0) continue;
                    int rb = _chosenRoom[cb];
                    if (IsCliquePairViolated(pt, ka, kb, ra, rb))
                        vios++;
                }
            }
            if (vios > 0)
            {
                long wCost = _model.WeightDist * _model.SoftCliquePenalty[g] * vios;
                topCliques.Add((g, wCost));
            }
        }

        topCliques.Sort((a, b) => b.WCost.CompareTo(a.WCost));
    }

    // ── Stage 2.1 trace support: read-only post-attempt views (no state changes).

    /// <summary>Current regret of one class (same formula as CollectLiveHotspots, single class).</summary>
    internal long ClassRegretNow(int ci)
    {
        if (_dirtyCount > 0)
            ProcessDirty();
        int k = _chosenTime[ci];
        if (k < 0)
            return 0;

        long timeGap = _model.WeightTime * Math.Max(0, _model.CandPenalty[k] - _model.MinTimePen[ci]);
        int r = _chosenRoom[ci];
        long roomGap = (_jointRooms && _model.HasRoom[ci] && r >= 0)
            ? _model.WeightRoom * Math.Max(0, _model.GetClassRoomPen(ci, r) - _model.MinRoomPen[ci])
            : 0L;

        long distPen = 0;
        int start = _model.AdjOff[ci];
        int end = _model.AdjOff[ci + 1];
        for (int idx = start; idx < end; idx++)
        {
            int pIdx = _model.AdjPairs[idx];
            if (_model.PairHard[pIdx]) continue;
            int a = _model.PairA[pIdx];
            int b = _model.PairB[pIdx];
            if (IsPairViolated(pIdx, _chosenTime[a], _chosenTime[b], _chosenRoom[a], _chosenRoom[b]))
                distPen += _model.WeightDist * _model.PairPenalty[pIdx];
        }
        return timeGap + roomGap + distPen;
    }

    /// <summary>Current violation count of one soft clique (same formula as CollectLiveHotspots).</summary>
    internal int CliqueViosNow(int g)
    {
        if (_dirtyCount > 0)
            ProcessDirty();
        var pt = _model.SoftCliqueType[g];
        if (pt == ItcPairType.SameRoom && !_jointRooms)
            return 0;
        var cs = _model.SoftCliqueClasses[g];
        int vios = 0;
        for (int i = 0; i < cs.Length; i++)
        {
            int ca = cs[i];
            int ka = _chosenTime[ca];
            if (ka < 0) continue;
            int ra = _chosenRoom[ca];
            for (int j = i + 1; j < cs.Length; j++)
            {
                int cb = cs[j];
                int kb = _chosenTime[cb];
                if (kb < 0) continue;
                int rb = _chosenRoom[cb];
                if (IsCliquePairViolated(pt, ka, kb, ra, rb))
                    vios++;
            }
        }
        return vios;
    }

    private bool IsCliquePairViolated(ItcPairType pt, int ka, int kb, int ra, int rb)
    {
        switch (pt)
        {
            case ItcPairType.SameStart:
                return _model.CandStart[ka] != _model.CandStart[kb];
            case ItcPairType.SameTime:
            {
                int sa = _model.CandStart[ka], ea = _model.CandEnd[ka];
                int sb = _model.CandStart[kb], eb = _model.CandEnd[kb];
                return !((sa <= sb && eb <= ea) || (sb <= sa && ea <= eb));
            }
            case ItcPairType.SameDays:
            {
                uint da = _model.CandDays[ka], db = _model.CandDays[kb];
                uint orD = da | db;
                return !(orD == da || orD == db);
            }
            case ItcPairType.SameWeeks:
            {
                uint wa = _model.CandWeeks[ka], wb = _model.CandWeeks[kb];
                uint orW = wa | wb;
                return !(orW == wa || orW == wb);
            }
            case ItcPairType.SameRoom:
                return ra != rb;
            default:
                return false;
        }
    }

    private int ComputeScalarScore()
    {
        long score = 1_000_000L
            - _model.WeightTime * _timePen
            - _model.WeightRoom * _roomPen
            - _model.WeightDist * (_softDistPen + _softSameRoomPen + _mdlSoftPen)
            - 1_000_000L * (_roomConf + _hardSameRoomVio)
            - 10_000_000L * (_nMixed + _hardDistVio + _mdlHardVio);
        return (int)Math.Clamp(score, int.MinValue + 1L, int.MaxValue);
    }

    // 2C-fix: класи, у яких з моменту останнього sync МІГ змінитись _chosenRoom/_chosenTime.
    // Замість O(N)-скану всіх класів після кожного оператора (20c71c0 коштував −34 % ітерацій)
    // синхронізуємо DTO лише для цих 0–12 класів і правимо індекс кімнат за O(1) на запис.
    private readonly List<int> _roomSyncList = new();
    private readonly bool[] _roomSyncFlag = Array.Empty<bool>();
    private int _roomSyncCount;

    private void MarkRoomSyncDirty(int ci)
    {
        if (ci < 0 || ci >= _roomSyncFlag.Length || _roomSyncFlag[ci])
            return;
        _roomSyncFlag[ci] = true;
        _roomSyncList.Add(ci);
        _roomSyncCount++;
    }

    private void ProcessDirty()
    {
        _pendingVirtualDelta = 0L;
        _lastShiftBlocker = -1;
        _lastShiftPrevRoom = -1;
        int cnt = _dirtyCount;
        if (cnt == 0) return;

        Interlocked.Add(ref NDirtyClasses, cnt);
        // Кожен оброблений клас може змінити обрані час/кімнату — саме він і потребує sync.
        for (int i = 0; i < cnt; i++)
            MarkRoomSyncDirty(_dirtyList[i]);

        if (cnt == 1)
        {
            int ci = _dirtyList[0];
            _dirtyList[0] = 0;
            _dirtyCount = 0;
            int newK = MatchCandidate(_model, ci, _classTrackers[ci]);
            _dirtyFlags[ci] = false;

            int oldK = _chosenTime[ci];
            int oldR = _chosenRoom[ci];
            if (oldK == newK && (!_jointRooms || oldK < 0 || !_model.HasRoom[ci] || oldR >= 0))
                return;

            RemoveClassState(ci, oldK, oldR);
            PlaceClassState(ci, newK, oldR, ref _pendingVirtualDelta, ReadOnlySpan<int>.Empty, out _);
            return;
        }

        // Two-phase transition: remove all moving classes first so a placing class never
        // collides against another moving class's vacated time/room before it clears.
        Span<int> movingCi = cnt <= 128 ? stackalloc int[cnt] : new int[cnt];
        Span<int> movingNewK = cnt <= 128 ? stackalloc int[cnt] : new int[cnt];
        Span<int> movingOldR = cnt <= 128 ? stackalloc int[cnt] : new int[cnt];
        Span<int> usedVirtualBlockers = cnt <= 128 ? stackalloc int[cnt] : new int[cnt];
        int movingCount = 0;
        int usedVirtualCount = 0;

        for (int i = 0; i < cnt; i++)
        {
            int ci = _dirtyList[i];
            _dirtyList[i] = 0;
            _dirtyFlags[ci] = false;
            int newK = MatchCandidate(_model, ci, _classTrackers[ci]);
            int oldK = _chosenTime[ci];
            int oldR = _chosenRoom[ci];
            if (oldK == newK && (!_jointRooms || oldK < 0 || !_model.HasRoom[ci] || oldR >= 0))
                continue;

            movingCi[movingCount] = ci;
            movingNewK[movingCount] = newK;
            movingOldR[movingCount] = oldR;
            movingCount++;
            RemoveClassState(ci, oldK, oldR);
        }
        _dirtyCount = 0;

        for (int m = 0; m < movingCount; m++)
        {
            PlaceClassState(
                movingCi[m],
                movingNewK[m],
                movingOldR[m],
                ref _pendingVirtualDelta,
                usedVirtualBlockers[..usedVirtualCount],
                out int usedBlocker);
            if (usedBlocker >= 0 && usedVirtualCount < usedVirtualBlockers.Length)
                usedVirtualBlockers[usedVirtualCount++] = usedBlocker;
        }
    }

    private void PlaceClassState(
        int ci,
        int newK,
        int oldR,
        ref long virtualDelta,
        ReadOnlySpan<int> usedVirtualBlockers,
        out int virtualBlockerUsed)
    {
        virtualBlockerUsed = -1;
        if (newK < 0)
        {
            _chosenTime[ci] = -1;
            _chosenRoom[ci] = -1;
            _nMixed++;
            return;
        }

        _timePen += _model.CandPenalty[newK];

        int newR = -1;
        if (_jointRooms && _model.HasRoom[ci])
        {
            var candRooms = _model.CandAllowedRooms[newK];
            if (candRooms.Length > 0)
            {
                long bestCost = long.MaxValue;
                int bestConf = int.MaxValue;

                int bestShiftRoom = -1;
                int bestShiftBlocker = -1;
                int bestShiftBlockerRoom = -1;
                long bestShiftCombinedCost = long.MaxValue;

                for (int ri = 0; ri < candRooms.Length; ri++)
                {
                    int r = candRooms[ri];
                    int conf = CountRoomOverlaps(ci, newK, r, out int onlyBlocker);
                    if (_model.CandAllRoomsBlocked[newK]) conf++;

                    long roomPairCost = EvalRoomChoiceCost(ci, newK, r);
                    long totalCost = (long)conf * 1_000_000L
                        + _model.WeightRoom * _model.GetClassRoomPen(ci, r)
                        + roomPairCost;

                    bool better = totalCost < bestCost || (totalCost == bestCost && r == oldR);
                    if (better)
                    {
                        bestCost = totalCost;
                        bestConf = conf;
                        newR = r;
                    }

                    if (conf == 1 && !_model.CandAllRoomsBlocked[newK] && onlyBlocker >= 0 &&
                        !_dirtyFlags[onlyBlocker] && _model.HardSameRoomGroup[onlyBlocker] < 0 &&
                        (_transientScanDepth == 0 || !ContainsInt(usedVirtualBlockers, onlyBlocker)))
                    {
                        int kj = _chosenTime[onlyBlocker];
                        if (kj >= 0 && TryFindBestFreeRoomForShift(onlyBlocker, kj, r, out int r2, out long blockerDelta))
                        {
                            long shiftedCost = _model.WeightRoom * _model.GetClassRoomPen(ci, r)
                                + roomPairCost
                                + blockerDelta;
                            if (shiftedCost < bestShiftCombinedCost)
                            {
                                bestShiftCombinedCost = shiftedCost;
                                bestShiftRoom = r;
                                bestShiftBlocker = onlyBlocker;
                                bestShiftBlockerRoom = r2;
                            }
                        }
                    }
                }

                if (bestConf > 0 && bestShiftBlocker >= 0 && bestShiftCombinedCost < bestCost)
                {
                    if (_transientScanDepth == 0)
                    {
                        _lastShiftBlocker = bestShiftBlocker;
                        _lastShiftPrevRoom = _chosenRoom[bestShiftBlocker];
                        // Execute 1-hop shift while _chosenTime[ci] is still -1 so blocker's pair deltas stay exact.
                        TransitionRoomOnly(bestShiftBlocker, bestShiftBlockerRoom);
                        newR = bestShiftRoom;
                    }
                    else
                    {
                        virtualDelta += bestCost - bestShiftCombinedCost;
                        virtualBlockerUsed = bestShiftBlocker;
                    }
                }
            }
        }

        _chosenTime[ci] = newK;
        _chosenRoom[ci] = newR;
        if (_jointRooms && newR >= 0)
        {
            int addConf = CountRoomOverlaps(ci, newK, newR, out _);
            if (_model.CandAllRoomsBlocked[newK]) addConf++;
            _roomConf += addConf;
            _roomPen += _model.GetClassRoomPen(ci, newR);
            LinkIntoRoom(ci, newR);
        }

        ApplyClassPairsDelta(ci, sign: 1);
        ApplyClassMdlDelta(ci, newK, sign: 1);
    }

    private static bool ContainsInt(ReadOnlySpan<int> span, int val)
    {
        for (int i = 0; i < span.Length; i++)
        {
            if (span[i] == val)
                return true;
        }
        return false;
    }

    private void RemoveClassState(int ci, int oldK, int oldR)
    {
        if (oldK < 0)
        {
            _nMixed--;
            return;
        }

        ApplyClassPairsDelta(ci, sign: -1);
        ApplyClassMdlDelta(ci, oldK, sign: -1);
        _timePen -= _model.CandPenalty[oldK];

        if (_jointRooms && oldR >= 0)
        {
            UnlinkFromRoom(ci, oldR);
            int remConf = CountRoomOverlaps(ci, oldK, oldR, out _);
            if (_model.CandAllRoomsBlocked[oldK]) remConf++;
            _roomConf -= remConf;
            _roomPen -= _model.GetClassRoomPen(ci, oldR);
        }

        _chosenTime[ci] = -1;
        _chosenRoom[ci] = -1;
    }

    private void TransitionRoomOnly(int ci, int newR)
    {
        int oldR = _chosenRoom[ci];
        int k = _chosenTime[ci];
        if (oldR == newR || k < 0) return;

        ApplyRoomPairsDelta(ci, sign: -1);
        if (oldR >= 0)
        {
            UnlinkFromRoom(ci, oldR);
            int remConf = CountRoomOverlaps(ci, k, oldR, out _);
            if (_model.CandAllRoomsBlocked[k]) remConf++;
            _roomConf -= remConf;
            _roomPen -= _model.GetClassRoomPen(ci, oldR);
        }

        _chosenRoom[ci] = newR;
        if (newR >= 0)
        {
            int addConf = CountRoomOverlaps(ci, k, newR, out _);
            if (_model.CandAllRoomsBlocked[k]) addConf++;
            _roomConf += addConf;
            _roomPen += _model.GetClassRoomPen(ci, newR);
            LinkIntoRoom(ci, newR);
        }

        ApplyRoomPairsDelta(ci, sign: 1);
    }

    private long EvalRoomChoiceCost(int ci, int k, int r)
    {
        long cost = 0L;
        int start = _model.RoomAdjOff[ci];
        int end = _model.RoomAdjOff[ci + 1];
        for (int idx = start; idx < end; idx++)
        {
            int pIdx = _model.RoomAdjPairs[idx];
            int a = _model.PairA[pIdx];
            int b = _model.PairB[pIdx];
            int ka, kb, ra, rb;
            if (a == ci)
            {
                if (_chosenTime[b] < 0) continue;
                ka = k; ra = r;
                kb = _chosenTime[b]; rb = _chosenRoom[b];
            }
            else
            {
                if (_chosenTime[a] < 0) continue;
                ka = _chosenTime[a]; ra = _chosenRoom[a];
                kb = k; rb = r;
            }
            if (IsPairViolated(pIdx, ka, kb, ra, rb))
            {
                if (_model.PairHard[pIdx])
                    cost += _model.PairType[pIdx] == ItcPairType.SameRoom ? 1_000_000L : 10_000_000L;
                else
                    cost += _model.WeightDist * _model.PairPenalty[pIdx];
            }
        }
        return cost;
    }

    private bool TryFindBestFreeRoomForShift(
        int cj,
        int kj,
        int forbiddenRoom,
        out int bestRoom2,
        out long deltaCost)
    {
        bestRoom2 = -1;
        deltaCost = long.MaxValue;
        if (_model.CandAllRoomsBlocked[kj])
            return false;

        int curR = _chosenRoom[cj];
        long curCost = (curR >= 0 ? _model.WeightRoom * _model.GetClassRoomPen(cj, curR) : 0L)
            + (curR >= 0 ? EvalRoomChoiceCost(cj, kj, curR) : 0L);

        var rooms = _model.CandAllowedRooms[kj];
        for (int i = 0; i < rooms.Length; i++)
        {
            int r2 = rooms[i];
            if (r2 == forbiddenRoom || r2 == curR) continue;
            if (HasAnyRoomOverlap(cj, kj, r2)) continue;

            long candCost = _model.WeightRoom * _model.GetClassRoomPen(cj, r2) + EvalRoomChoiceCost(cj, kj, r2);
            if (candCost >= 1_000_000L && candCost > curCost) continue;
            long diff = candCost - curCost;
            if (diff < deltaCost)
            {
                deltaCost = diff;
                bestRoom2 = r2;
            }
        }
        return bestRoom2 >= 0;
    }

    private void TryRepairConflictingRooms()
    {
        for (int ci = 0; ci < _model.ClassCount && _roomConf > 0; ci++)
        {
            int k = _chosenTime[ci];
            int r = _chosenRoom[ci];
            if (k < 0 || !_model.HasRoom[ci] || r < 0 || _model.HardSameRoomGroup[ci] >= 0) continue;
            if (CountRoomOverlaps(ci, k, r, out _) == 0) continue;

            var candRooms = _model.CandAllowedRooms[k];
            for (int ri = 0; ri < candRooms.Length; ri++)
            {
                int rCand = candRooms[ri];
                if (rCand == r) continue;
                int conf = CountRoomOverlaps(ci, k, rCand, out int blocker);
                if (conf == 0 && EvalRoomChoiceCost(ci, k, rCand) < 1_000_000L)
                {
                    TransitionRoomOnly(ci, rCand);
                    break;
                }
                if (conf == 1 && blocker >= 0 && _model.HardSameRoomGroup[blocker] < 0 &&
                    TryFindBestFreeRoomForShift(blocker, _chosenTime[blocker], rCand, out int r2, out _))
                {
                    TransitionRoomOnly(blocker, r2);
                    TransitionRoomOnly(ci, rCand);
                    break;
                }
            }
        }
    }

    private void ApplyClassPairsDelta(int ci, int sign)
    {
        int start = _model.AdjOff[ci];
        int end = _model.AdjOff[ci + 1];
        for (int idx = start; idx < end; idx++)
        {
            int pIdx = _model.AdjPairs[idx];
            int a = _model.PairA[pIdx];
            int b = _model.PairB[pIdx];
            int other = a == ci ? b : a;
            int ko = _chosenTime[other];
            if (ko < 0) continue;

            if (IsPairViolated(pIdx, _chosenTime[a], _chosenTime[b], _chosenRoom[a], _chosenRoom[b]))
                AddPairCost(pIdx, sign);
        }
    }

    private void ApplyRoomPairsDelta(int ci, int sign)
    {
        int start = _model.RoomAdjOff[ci];
        int end = _model.RoomAdjOff[ci + 1];
        for (int idx = start; idx < end; idx++)
        {
            int pIdx = _model.RoomAdjPairs[idx];
            int a = _model.PairA[pIdx];
            int b = _model.PairB[pIdx];
            if (_chosenTime[a] < 0 || _chosenTime[b] < 0) continue;

            if (IsPairViolated(pIdx, _chosenTime[a], _chosenTime[b], _chosenRoom[a], _chosenRoom[b]))
                AddPairCost(pIdx, sign);
        }
    }

    private void AddPairCost(int pIdx, int sign)
    {
        if (_model.PairType[pIdx] == ItcPairType.SameRoom)
        {
            if (_model.PairHard[pIdx])
                _hardSameRoomVio += sign;
            else
                _softSameRoomPen += (long)sign * _model.PairPenalty[pIdx];
        }
        else
        {
            if (_model.PairHard[pIdx])
                _hardDistVio += sign;
            else
                _softDistPen += (long)sign * _model.PairPenalty[pIdx];
        }
    }

    private void ApplyClassMdlDelta(int ci, int k, int sign)
    {
        var mdls = _model.MdlOfClass[ci];
        if (mdls.Length == 0) return;

        int deltaLen = sign * _model.CandLength[k];
        var meetDays = _model.CandMeetingDays[k];

        for (int mi = 0; mi < mdls.Length; mi++)
        {
            int m = mdls[mi];
            int s = _model.MdlParam[m];
            var loads = _mdlLoad[m];
            int oldVio = _mdlOverSum[m] / _model.NrWeeks;
            int overDelta = 0;

            for (int i = 0; i < meetDays.Length; i++)
            {
                int d = meetDays[i];
                int oldDay = loads[d];
                int newDay = oldDay + deltaLen;
                loads[d] = newDay;
                int oldOver = oldDay > s ? oldDay - s : 0;
                int newOver = newDay > s ? newDay - s : 0;
                overDelta += newOver - oldOver;
            }

            _mdlOverSum[m] += overDelta;
            int newVio = _mdlOverSum[m] / _model.NrWeeks;
            int vioDiff = newVio - oldVio;
            if (vioDiff != 0)
            {
                if (_model.MdlHard[m])
                    _mdlHardVio += vioDiff;
                else
                    _mdlSoftPen += (long)vioDiff * _model.MdlPenalty[m];
            }
        }
    }

    private bool IsPairViolated(int pIdx, int ka, int kb, int ra, int rb)
    {
        if (ka < 0 || kb < 0) return false;
        uint da = _model.CandDays[ka], db = _model.CandDays[kb];
        uint wa = _model.CandWeeks[ka], wb = _model.CandWeeks[kb];
        int sa = _model.CandStart[ka], ea = _model.CandEnd[ka];
        int sb = _model.CandStart[kb], eb = _model.CandEnd[kb];

        switch (_model.PairType[pIdx])
        {
            case ItcPairType.SameStart:
                return sa != sb;
            case ItcPairType.SameTime:
                return !((sa <= sb && eb <= ea) || (sb <= sa && ea <= eb));
            case ItcPairType.DifferentTime:
                return sa < eb && sb < ea;
            case ItcPairType.SameDays:
            {
                uint orD = da | db;
                return !(orD == da || orD == db);
            }
            case ItcPairType.DifferentDays:
                return (da & db) != 0;
            case ItcPairType.SameWeeks:
            {
                uint orW = wa | wb;
                return !(orW == wa || orW == wb);
            }
            case ItcPairType.DifferentWeeks:
                return (wa & wb) != 0;
            case ItcPairType.NotOverlap:
            case ItcPairType.Overlap:
                return (sa < eb && sb < ea) && (da & db) != 0 && (wa & wb) != 0;
            case ItcPairType.Precedence:
            {
                int fwa = BitOperations.TrailingZeroCount(wa);
                int fwb = BitOperations.TrailingZeroCount(wb);
                if (fwa != fwb) return !(fwa < fwb);
                int fda = BitOperations.TrailingZeroCount(da);
                int fdb = BitOperations.TrailingZeroCount(db);
                if (fda != fdb) return !(fda < fdb);
                return !(ea <= sb);
            }
            case ItcPairType.WorkDay:
            {
                if ((da & db) == 0 || (wa & wb) == 0) return false;
                int s = sa < sb ? sa : sb;
                int e = ea > eb ? ea : eb;
                return (e - s) > _model.PairParam[pIdx];
            }
            case ItcPairType.MinGap:
            {
                if ((da & db) == 0 || (wa & wb) == 0) return false;
                int gap = _model.PairParam[pIdx];
                return !((ea + gap <= sb) || (eb + gap <= sa));
            }
            case ItcPairType.SameAttendees:
            {
                if ((da & db) == 0 || (wa & wb) == 0 || !(sa < eb && sb < ea)) return false;
                int tv = (_jointRooms && ra >= 0 && rb >= 0) ? _model.GetTravel(ra, rb) : 0;
                return !((ea + tv <= sb) || (eb + tv <= sa));
            }
            case ItcPairType.SameRoom:
                if (!_jointRooms) return false;
                if (!_model.HasRoom[_model.PairA[pIdx]] && !_model.HasRoom[_model.PairB[pIdx]]) return false;
                return ra != rb;
            case ItcPairType.DifferentRoom:
                if (!_jointRooms || ra < 0 || rb < 0) return false;
                return ra == rb;
            default:
                return false;
        }
    }

    private int CountRoomOverlaps(int ci, int k, int r, out int singleBlocker)
    {
        singleBlocker = -1;
        if (r < 0 || k < 0) return 0;

        int st = _model.CandStart[k], en = _model.CandEnd[k];
        uint dm = _model.CandDays[k], wm = _model.CandWeeks[k];
        int conf = 0;
        for (int cj = _roomHead[r]; cj >= 0; cj = _roomNext[cj])
        {
            if (cj == ci) continue;
            int kj = _chosenTime[cj];
            if (kj < 0) continue;
            if (st < _model.CandEnd[kj] && _model.CandStart[kj] < en &&
                (dm & _model.CandDays[kj]) != 0 && (wm & _model.CandWeeks[kj]) != 0)
            {
                conf++;
                singleBlocker = conf == 1 ? cj : -1;
            }
        }
        return conf;
    }

    private bool HasAnyRoomOverlap(int ci, int k, int r)
    {
        int st = _model.CandStart[k], en = _model.CandEnd[k];
        uint dm = _model.CandDays[k], wm = _model.CandWeeks[k];
        for (int cj = _roomHead[r]; cj >= 0; cj = _roomNext[cj])
        {
            if (cj == ci) continue;
            int kj = _chosenTime[cj];
            if (kj >= 0 && st < _model.CandEnd[kj] && _model.CandStart[kj] < en &&
                (dm & _model.CandDays[kj]) != 0 && (wm & _model.CandWeeks[kj]) != 0)
                return true;
        }
        return false;
    }

    private void LinkIntoRoom(int ci, int r)
    {
        int head = _roomHead[r];
        _roomPrev[ci] = -1;
        _roomNext[ci] = head;
        if (head >= 0)
            _roomPrev[head] = ci;
        _roomHead[r] = ci;
    }

    private void UnlinkFromRoom(int ci, int r)
    {
        int prev = _roomPrev[ci];
        int next = _roomNext[ci];
        if (prev >= 0) _roomNext[prev] = next;
        else if (_roomHead[r] == ci) _roomHead[r] = next;
        if (next >= 0) _roomPrev[next] = prev;
        _roomPrev[ci] = -1;
        _roomNext[ci] = -1;
    }

    /// <summary>
    /// Places rooms only for the classes that have none (<c>_chosenRoom[ci] &lt; 0</c>) while
    /// keeping every already accepted assignment and its room lists intact. Used when a seed
    /// carries rooms for most classes: rebuilding everything would discard a legal seed and
    /// recreate conflicts that the official scorer does not see.
    /// </summary>
    private void FillMissingRooms()
    {
        var order = new List<int>();
        for (int ci = 0; ci < _model.ClassCount; ci++)
        {
            if (_chosenTime[ci] >= 0 && _model.HasRoom[ci] && _chosenRoom[ci] < 0)
                order.Add(ci);
        }
        if (order.Count == 0)
            return;

        // Tightest domain first, then the busiest class: the usual MRV/Fail-First rule.
        order.Sort((a, b) =>
        {
            int la = _model.CandAllowedRooms[_chosenTime[a]].Length;
            int lb = _model.CandAllowedRooms[_chosenTime[b]].Length;
            if (la != lb) return la.CompareTo(lb);
            int ma = _model.ExpectedMeetings[b].CompareTo(_model.ExpectedMeetings[a]);
            return ma != 0 ? ma : a.CompareTo(b);
        });

        bool fastFill = _owner?.Parameters?.ItcInitFastFill == true;
        int bfsCap = fastFill ? Math.Max(0, _owner!.Parameters!.ItcInitBfsCap) : int.MaxValue;
        int bfsUsed = 0;

        Span<int> peerRooms = stackalloc int[16];
        foreach (int ci in order)
        {
            int k0 = _chosenTime[ci];
            int pickedCheap = -1;
            if (fastFill)
            {
                // A free room first. The historical order ran a depth-5 BFS for every single
                // class without a room, which is ~2400 BFS runs on iku-fal17 and consumed the
                // whole 60/180 s budget before the search even started.
                var free = _model.CandAllowedRooms[k0];
                if (!InitRoomBfsAllowed())
                {
                    // Out of init budget: take the cheapest allowed room without scanning. The
                    // schedule stays complete and OP:16 repairs the conflicts during the search,
                    // which is far better than burning the whole run budget before iteration 0.
                    pickedCheap = free.Length > 0 ? free[0] : -1;
                    if (pickedCheap >= 0)
                    {
                        _chosenRoom[ci] = pickedCheap;
                        LinkIntoRoom(ci, pickedCheap);
                        continue;
                    }
                }
                int picked = -1;
                // The room chain is long on iku (173 meetings per room over the season), so the
                // overlap probe is not free; a bounded prefix of the allowed set is the whole
                // point of the fast path.
                int scan = Math.Min(free.Length, 32);
                for (int fi = 0; fi < scan; fi++)
                {
                    if (CountRoomOverlaps(ci, k0, free[fi], out _) == 0)
                    {
                        picked = free[fi];
                        break;
                    }
                }
                if (picked >= 0)
                {
                    _chosenRoom[ci] = picked;
                    LinkIntoRoom(ci, picked);
                    continue;
                }
                if (bfsUsed < bfsCap && InitRoomBfsAllowed())
                {
                    bfsUsed++;
                    if (TryRepairRoomConflictsBfs(ci, 5))
                        continue;
                }
                // Greedy fallback, also bounded.
                if (free.Length > 0)
                {
                    _chosenRoom[ci] = free[0];
                    LinkIntoRoom(ci, free[0]);
                    continue;
                }
            }
            // Chain first: a short augmenting path beats a greedy pick that steals a room.
            else if (TryRepairRoomConflictsBfs(ci, 5))
                continue;

            int k = _chosenTime[ci];
            var candRooms = _model.CandAllowedRooms[k];
            int bestR = candRooms.Length > 0 ? candRooms[0] : -1;
            long bestCost = long.MaxValue;

            // A Hard SameRoom member should join the room its peers already hold.
            int peerCount = 0;
            int group = _model.HardSameRoomGroup[ci];
            if (group >= 0 && group < _model.HardSameRoomMembers.Length)
            {
                var members = _model.HardSameRoomMembers[group];
                for (int mi = 0; mi < members.Length && peerCount < peerRooms.Length; mi++)
                {
                    int peer = members[mi];
                    if (peer == ci) continue;
                    int pr = _chosenRoom[peer];
                    if (pr < 0 || Array.IndexOf(candRooms, pr) < 0) continue;
                    bool known = false;
                    for (int qi = 0; qi < peerCount; qi++)
                    {
                        if (peerRooms[qi] == pr) { known = true; break; }
                    }
                    if (!known)
                        peerRooms[peerCount++] = pr;
                }
            }

            if (peerCount > 0)
            {
                for (int i = 0; i < peerCount; i++)
                {
                    int r = peerRooms[i];
                    long cost = (long)CountRoomOverlaps(ci, k, r, out _) * 1_000_000L
                        + _model.WeightRoom * _model.GetClassRoomPen(ci, r)
                        + EvalRoomChoiceCost(ci, k, r);
                    if (cost < bestCost)
                    {
                        bestCost = cost;
                        bestR = r;
                    }
                }
            }
            else
            {
                for (int ri = 0; ri < candRooms.Length; ri++)
                {
                    int r = candRooms[ri];
                    int conf = CountRoomOverlaps(ci, k, r, out _);
                    if (_model.CandAllRoomsBlocked[k]) conf++;
                    long cost = (long)conf * 1_000_000L
                        + _model.WeightRoom * _model.GetClassRoomPen(ci, r)
                        + EvalRoomChoiceCost(ci, k, r);
                    if (cost < bestCost)
                    {
                        bestCost = cost;
                        bestR = r;
                    }
                }
            }

            if (bestR >= 0)
                TransitionRoomOnly(ci, bestR);
        }

        // Whatever the greedy picks left behind gets one more chance through chains.
        TryRepairAllRoomConflictsBfs(maxDepth: 5);
    }

    /// <summary>
    /// Room part of the objective, comparable between two complete assignments: hard and
    /// SameRoom violations dominate, soft room and SameRoom penalties decide the rest.
    /// </summary>
    private long RoomStateScore()
        => 1_000_000L * (_roomConf + _hardSameRoomVio)
           + (long)_model.WeightRoom * _roomPen
           + (long)_model.WeightDist * _softSameRoomPen;

    /// <summary>
    /// Multi-hop room augmenting-path repair (BFS over "move this blocker into another
    /// room" links, depth &lt;= <paramref name="maxDepth"/>). A chain ends in a room that is
    /// free for the last class of the chain, after which every previous class slides one
    /// step back. Hard SameRoom members are never moved on their own, so cliques stay
    /// intact. Every step goes through <see cref="TransitionRoomOnly"/> and failed chains
    /// are rolled back in reverse order, which keeps the incremental totals drift-free.
    /// </summary>
    private bool TryRepairRoomConflictsBfs(int ci, int maxDepth)
    {
        if (_chosenTime[ci] < 0 || !_model.HasRoom[ci])
            return false;
        if (_chosenRoom[ci] >= 0 && CountRoomOverlaps(ci, _chosenTime[ci], _chosenRoom[ci], out _) == 0)
            return false;

        var visited = new HashSet<int>();
        var undo = new List<(int Ci, int PrevRoom)>(maxDepth + 1);
        visited.Add(ci);
        if (!TryPlaceViaChain(ci, maxDepth, visited, undo))
            return false;
        return true;
    }

    private bool TryPlaceViaChain(int ci, int depth, HashSet<int> visited, List<(int Ci, int PrevRoom)> undo)
    {
        int k = _chosenTime[ci];
        if (k < 0 || !_model.HasRoom[ci] || _model.CandAllRoomsBlocked[k])
            return false;
        // A single-class chain move must never split a hard SameRoom clique: moving one
        // member alone turns a room conflict into a hard violation, which costs 1e6 and
        // is strictly worse for the instance. Cliques are aligned as a whole by the
        // caller instead.
        if (_model.HardSameRoomGroup[ci] >= 0)
            return false;

        var cand = _model.CandAllowedRooms[k];
        // The room the class already sits in is not a placement: CountRoomOverlaps
        // skips the class itself, so it would report that room as free and this call
        // would "succeed" without vacating anything. The caller then re-checks the room
        // it wanted freed, finds it still occupied, and the whole chain collapses.
        int ownRoom = _chosenRoom[ci];

        // 1. Direct placement into a free room.
        for (int ri = 0; ri < cand.Length; ri++)
        {
            int r = cand[ri];
            if (r == ownRoom)
                continue;
            if (CountRoomOverlaps(ci, k, r, out _) == 0)
            {
                undo.Add((ci, ownRoom));
                TransitionRoomOnly(ci, r);
                return true;
            }
        }

        if (depth <= 0)
            return false;

        // 2. Evict a single blocker, recursively.
        var blockers = new List<int>(2);
        for (int ri = 0; ri < cand.Length; ri++)
        {
            int r = cand[ri];
            if (r == ownRoom)
                continue;
            if (CountRoomOverlaps(ci, k, r, out _) != 1)
                continue;
            GetRoomOverlappingClasses(ci, k, r, blockers);
            if (blockers.Count != 1)
                continue;

            int b = blockers[0];
            if (visited.Contains(b) || _model.HardSameRoomGroup[b] >= 0 || _chosenTime[b] < 0)
                continue;

            visited.Add(b);
            int undoStart = undo.Count;
            if (TryPlaceViaChain(b, depth - 1, visited, undo) &&
                CountRoomOverlaps(ci, k, r, out _) == 0)
            {
                undo.Add((ci, _chosenRoom[ci]));
                TransitionRoomOnly(ci, r);
                return true;
            }

            for (int u = undo.Count - 1; u >= undoStart; u--)
            {
                var (uCi, uPrev) = undo[u];
                undo.RemoveAt(u);
                TransitionRoomOnly(uCi, uPrev);
            }
            visited.Remove(b);
        }

        return false;
    }

    /// <summary>
    /// Runs the augmenting-path repair over every class that still conflicts.
    /// Returns how many conflicts were removed.
    /// </summary>
    private long TryRepairAllRoomConflictsBfs(int maxDepth, int maxPasses = 2, long deadlineTicks = long.MaxValue)
    {
        if (!_jointRooms || _roomConf <= 0)
            return 0;
        long start = _roomConf;
        for (int pass = 0; pass < maxPasses && _roomConf > 0; pass++)
        {
            if (Stopwatch.GetTimestamp() >= deadlineTicks)
                break;
            bool moved = false;
            for (int ci = 0; ci < _model.ClassCount && _roomConf > 0; ci++)
            {
                // One depth-N BFS costs ~1.2 s on iku-fal17 (214 rooms, 37044 meetings).
                // Without a per-call deadline a single OP:16 call ran for 123 s and the whole
                // 60 s search budget was spent inside iteration 0.
                if (Stopwatch.GetTimestamp() >= deadlineTicks)
                    break;
                int k = _chosenTime[ci];
                int r = _chosenRoom[ci];
                if (k < 0 || r < 0 || !_model.HasRoom[ci]) continue;
                if (CountRoomOverlaps(ci, k, r, out _) == 0) continue;
                if (TryRepairRoomConflictsBfs(ci, maxDepth))
                    moved = true;
            }
            if (!moved)
                break;
        }
        return start - _roomConf;
    }

    private void AssignInitialRooms()
    {
        Array.Fill(_roomHead, -1);
        Array.Fill(_roomPrev, -1);
        Array.Fill(_roomNext, -1);

        // 0. Place forced single-room classes first so Hard SameRoom groups see their occupancy.
        for (int ci = 0; ci < _model.ClassCount; ci++)
        {
            int k = _chosenTime[ci];
            if (k < 0 || !_model.HasRoom[ci] || _model.HardSameRoomGroup[ci] >= 0) continue;
            var candRooms = _model.CandAllowedRooms[k];
            if (candRooms.Length == 1)
            {
                int r = candRooms[0];
                _chosenRoom[ci] = r;
                LinkIntoRoom(ci, r);
            }
        }

        // 1. Place hard SameRoom groups as cohesive units.
        for (int g = 0; g < _model.HardSameRoomMembers.Length; g++)
        {
            var members = _model.HardSameRoomMembers[g];
            var common = _model.HardSameRoomCommonRooms[g];
            if (common.Length == 0)
                common = _model.ClassAllowedRooms[members[0]];

            int bestR = common.Length > 0 ? common[0] : -1;
            long bestCost = long.MaxValue;
            for (int ri = 0; ri < common.Length; ri++)
            {
                int r = common[ri];
                int conf = 0;
                long penSum = 0;
                for (int mi = 0; mi < members.Length; mi++)
                {
                    int ci = members[mi];
                    int k = _chosenTime[ci];
                    if (k < 0) continue;
                    int rp = _model.GetClassRoomPen(ci, r);
                    if (rp < 0) { conf += 1000; continue; }
                    penSum += rp;
                    if (Array.IndexOf(_model.CandAllowedRooms[k], r) < 0 || _model.CandAllRoomsBlocked[k])
                        conf++;
                    conf += CountRoomOverlaps(ci, k, r, out _);
                }
                long score = conf * 1_000_000L + _model.WeightRoom * penSum;
                if (score < bestCost)
                {
                    bestCost = score;
                    bestR = r;
                }
            }

            if (bestR >= 0)
            {
                foreach (int ci in members)
                {
                    if (_chosenTime[ci] >= 0 && _model.HasRoom[ci])
                    {
                        _chosenRoom[ci] = bestR;
                        LinkIntoRoom(ci, bestR);
                    }
                }
            }
        }

        // 2. Place remaining classes ordered by tightest domain first (MRV).
        var order = new List<int>(_model.ClassCount);
        for (int ci = 0; ci < _model.ClassCount; ci++)
        {
            if (_chosenTime[ci] >= 0 && _model.HasRoom[ci] && _chosenRoom[ci] < 0)
                order.Add(ci);
        }
        order.Sort((a, b) =>
        {
            int la = _model.CandAllowedRooms[_chosenTime[a]].Length;
            int lb = _model.CandAllowedRooms[_chosenTime[b]].Length;
            if (la != lb) return la.CompareTo(lb);
            int ma = _model.ExpectedMeetings[b].CompareTo(_model.ExpectedMeetings[a]);
            return ma != 0 ? ma : a.CompareTo(b);
        });

        foreach (int ci in order)
        {
            int k = _chosenTime[ci];
            var candRooms = _model.CandAllowedRooms[k];
            int bestR = candRooms.Length > 0 ? candRooms[0] : -1;
            long bestCost = long.MaxValue;
            for (int ri = 0; ri < candRooms.Length; ri++)
            {
                int r = candRooms[ri];
                int conf = CountRoomOverlaps(ci, k, r, out _) + (_model.CandAllRoomsBlocked[k] ? 1 : 0);
                long cost = conf * 1_000_000L + _model.WeightRoom * _model.GetClassRoomPen(ci, r);
                if (cost < bestCost)
                {
                    bestCost = cost;
                    bestR = r;
                }
            }
            if (bestR >= 0)
            {
                _chosenRoom[ci] = bestR;
                LinkIntoRoom(ci, bestR);
            }
        }

        RebuildRoomListsAndTotals();

        // 3. Conflict repair + greedy per-class & soft SameRoom group polish.
        if (_roomConf > 0)
            TryRepairConflictingRooms();
        if (_roomConf > 0)
            RunMinConflictsInitialRoomRepair(maxSteps: 600);

        for (int pass = 0; pass < 2; pass++)
        {
            bool changed = false;
            foreach (int ci in order)
            {
                if (_model.HardSameRoomGroup[ci] >= 0) continue;
                int k = _chosenTime[ci];
                int curR = _chosenRoom[ci];
                if (k < 0 || curR < 0) continue;
                long curCost = _model.WeightRoom * _model.GetClassRoomPen(ci, curR) + EvalRoomChoiceCost(ci, k, curR);
                int curConf = CountRoomOverlaps(ci, k, curR, out _);

                int bestR = curR;
                long bestScore = curConf * 1_000_000L + curCost;
                var candRooms = _model.CandAllowedRooms[k];
                for (int ri = 0; ri < candRooms.Length; ri++)
                {
                    int r = candRooms[ri];
                    if (r == curR) continue;
                    int conf = CountRoomOverlaps(ci, k, r, out _);
                    if (conf > curConf) continue;
                    long sc = conf * 1_000_000L + _model.WeightRoom * _model.GetClassRoomPen(ci, r) + EvalRoomChoiceCost(ci, k, r);
                    if (sc < bestScore)
                    {
                        bestScore = sc;
                        bestR = r;
                    }
                }
                if (bestR != curR)
                {
                    TransitionRoomOnly(ci, bestR);
                    changed = true;
                }
            }
            if (!changed) break;
        }

        PolishSoftSameRoomGroups();
    }

    /// <summary>
    /// Трек B1: внутрішньопошуковий Room Polish. 1-move re-opt кімнати для
    /// класів, що платять room-penalty (чи сидять у конфліктній кімнаті), плюс
    /// 2-opt обмін кімнатами між класами-кандидатами. Приймає лише ходи з
    /// conf == 0 (інваріант roomConf = 0) і не чіпає класи hard SameRoom-груп
    /// (ими рухає лише груповий polish). Повертає кількість прийнятих ходів.
    /// </summary>
    internal int RunRoomPolish(int maxClasses, long budgetMs, List<int>? changedOut = null)
    {
        if (!_jointRooms || maxClasses <= 0)
            return 0;
        if (_dirtyCount > 0)
            ProcessDirty();
        var model = _model;
        // long.MaxValue is the deterministic-mode "no wall-clock budget" sentinel; the old
        // multiplication overflowed and produced a varying deadline (room polish then stopped
        // at different points in two runs of one seed).
        long deadline = budgetMs > 0 && budgetMs < long.MaxValue / Stopwatch.Frequency
            ? Stopwatch.GetTimestamp() + budgetMs * Stopwatch.Frequency / 1000
            : 0L;

        var cands = new List<int>(Math.Min(maxClasses * 2, 64));
        for (int ci = 0; ci < model.ClassCount; ci++)
        {
            int k = _chosenTime[ci];
            int r = _chosenRoom[ci];
            if (k < 0 || r < 0) continue;
            if (model.HardSameRoomGroup[ci] >= 0) continue;
            long pen = model.GetClassRoomPen(ci, r);
            int conf = CountRoomOverlaps(ci, k, r, out _);
            if (pen > 0 || conf > 0)
                cands.Add(ci);
        }
        if (cands.Count == 0)
            return 0;
        cands.Sort((a, b) =>
            model.GetClassRoomPen(b, _chosenRoom[b]).CompareTo(model.GetClassRoomPen(a, _chosenRoom[a])));
        if (cands.Count > maxClasses)
            cands.RemoveRange(maxClasses, cands.Count - maxClasses);

        int moves = 0;

        // 1-move room re-opt (greedy, до 2 проходів як у initial polish).
        for (int pass = 0; pass < 2 && cands.Count > 0; pass++)
        {
            bool changed = false;
            foreach (int ci in cands)
            {
                if (deadline != 0 && Stopwatch.GetTimestamp() > deadline)
                    return moves;
                int k = _chosenTime[ci];
                int curR = _chosenRoom[ci];
                if (k < 0 || curR < 0) continue;
                int curConf = CountRoomOverlaps(ci, k, curR, out _);
                long curScore = curConf * 1_000_000L
                    + model.WeightRoom * model.GetClassRoomPen(ci, curR)
                    + EvalRoomChoiceCost(ci, k, curR);
                int bestR = curR;
                long bestScore = curScore;
                var candRooms = model.CandAllowedRooms[k];
                for (int ri = 0; ri < candRooms.Length; ri++)
                {
                    int r = candRooms[ri];
                    if (r == curR) continue;
                    int conf = CountRoomOverlaps(ci, k, r, out _)
                        + (model.CandAllRoomsBlocked[k] ? 1 : 0);
                    if (conf > 0) continue; // інваріант roomConf = 0
                    long sc = conf * 1_000_000L
                        + model.WeightRoom * model.GetClassRoomPen(ci, r)
                        + EvalRoomChoiceCost(ci, k, r);
                    if (sc < bestScore)
                    {
                        bestScore = sc;
                        bestR = r;
                    }
                }
                if (bestR != curR)
                {
                    TransitionRoomOnly(ci, bestR);
                    moves++;
                    changed = true;
                    changedOut?.Add(ci);
                }
            }
            if (!changed) break;
        }

        // 2-opt обмін кімнатами: застосовуємо обидва TransitionRoomOnly і
        // відкочуємо через точний снепшот, якщо scalar-скор не виріс.
        var ignore = new HashSet<int>(2);
        for (int i = 0; i < cands.Count; i++)
        {
            if (deadline != 0 && Stopwatch.GetTimestamp() > deadline)
                break;
            int ca = cands[i];
            int ka = _chosenTime[ca];
            int ra = _chosenRoom[ca];
            if (ka < 0 || ra < 0) continue;
            for (int j = i + 1; j < cands.Count; j++)
            {
                if (deadline != 0 && (j & 7) == 0 && Stopwatch.GetTimestamp() > deadline)
                    return moves;
                int cb = cands[j];
                int kb = _chosenTime[cb];
                int rb = _chosenRoom[cb];
                if (kb < 0 || rb < 0 || ra == rb) continue;
                if (!ContainsInt(model.CandAllowedRooms[ka], rb)) continue;
                if (!ContainsInt(model.CandAllowedRooms[kb], ra)) continue;
                ignore.Clear();
                ignore.Add(cb);
                int confA = CountRoomOverlapsExcluding(ca, ka, rb, ignore, out _)
                    + (model.CandAllRoomsBlocked[ka] ? 1 : 0);
                ignore.Clear();
                ignore.Add(ca);
                int confB = CountRoomOverlapsExcluding(cb, kb, ra, ignore, out _)
                    + (model.CandAllRoomsBlocked[kb] ? 1 : 0);
                if (confA > 0 || confB > 0) continue;

                int before = ComputeScalarScore();
                var saved = CaptureClassStates(new[] { ca, cb });
                TransitionRoomOnly(ca, rb);
                TransitionRoomOnly(cb, ra);
                int after = ComputeScalarScore();
                if (after > before && _roomConf == 0)
                {
                    moves++;
                    changedOut?.Add(ca);
                    changedOut?.Add(cb);
                }
                else
                {
                    RestoreClassStatesExact(saved);
                }
            }
        }
        return moves;
    }

    private void RunMinConflictsInitialRoomRepair(int maxSteps)
    {
        var rng = new Random(42);
        long bestConf = _roomConf;
        int[] bestRooms = (int[])_chosenRoom.Clone();
        var bad = new List<int>(32);

        for (int step = 0; step < maxSteps && _roomConf > 0; step++)
        {
            bad.Clear();
            for (int r = 0; r < _model.RoomCount; r++)
            {
                for (int ca = _roomHead[r]; ca >= 0; ca = _roomNext[ca])
                {
                    int ka = _chosenTime[ca];
                    if (ka < 0) continue;
                    for (int cb = _roomNext[ca]; cb >= 0; cb = _roomNext[cb])
                    {
                        int kb = _chosenTime[cb];
                        if (kb < 0) continue;
                        if (_model.CandStart[ka] < _model.CandEnd[kb] && _model.CandStart[kb] < _model.CandEnd[ka] &&
                            (_model.CandDays[ka] & _model.CandDays[kb]) != 0 &&
                            (_model.CandWeeks[ka] & _model.CandWeeks[kb]) != 0)
                        {
                            int ga = _model.HardSameRoomGroup[ca];
                            if (ga >= 0)
                            {
                                if (_model.HardSameRoomCommonRooms[ga].Length > 1) bad.Add(-ga - 1);
                            }
                            else if (_model.CandAllowedRooms[ka].Length > 1)
                            {
                                bad.Add(ca);
                            }

                            int gb = _model.HardSameRoomGroup[cb];
                            if (gb >= 0)
                            {
                                if (_model.HardSameRoomCommonRooms[gb].Length > 1) bad.Add(-gb - 1);
                            }
                            else if (_model.CandAllowedRooms[kb].Length > 1)
                            {
                                bad.Add(cb);
                            }
                        }
                    }
                }
            }

            if (bad.Count == 0)
                break;

            int item = bad[rng.Next(bad.Count)];
            if (item < 0)
            {
                int g = -item - 1;
                var members = _model.HardSameRoomMembers[g];
                var common = _model.HardSameRoomCommonRooms[g];
                int curGroupRoom = _chosenRoom[members[0]];
                int nextGroupRoom;
                if (rng.NextDouble() < 0.12)
                {
                    nextGroupRoom = common[rng.Next(common.Length)];
                }
                else
                {
                    nextGroupRoom = curGroupRoom;
                    long bestCost = long.MaxValue;
                    for (int ri = 0; ri < common.Length; ri++)
                    {
                        int r = common[ri];
                        int conf = 0;
                        long penSum = 0;
                        for (int mi = 0; mi < members.Length; mi++)
                        {
                            int mci = members[mi];
                            int mk = _chosenTime[mci];
                            if (mk < 0) continue;
                            int rp = _model.GetClassRoomPen(mci, r);
                            if (rp < 0 || Array.IndexOf(_model.CandAllowedRooms[mk], r) < 0 || _model.CandAllRoomsBlocked[mk])
                                conf++;
                            penSum += Math.Max(0, rp);
                            for (int cj = _roomHead[r]; cj >= 0; cj = _roomNext[cj])
                            {
                                if (_model.HardSameRoomGroup[cj] == g) continue;
                                int kj = _chosenTime[cj];
                                if (kj >= 0 && _model.CandStart[mk] < _model.CandEnd[kj] && _model.CandStart[kj] < _model.CandEnd[mk] &&
                                    (_model.CandDays[mk] & _model.CandDays[kj]) != 0 &&
                                    (_model.CandWeeks[mk] & _model.CandWeeks[kj]) != 0)
                                    conf++;
                            }
                        }
                        long sc = conf * 1_000_000L + _model.WeightRoom * penSum;
                        if (sc < bestCost)
                        {
                            bestCost = sc;
                            nextGroupRoom = r;
                        }
                    }
                }
                if (nextGroupRoom != curGroupRoom)
                {
                    for (int mi = 0; mi < members.Length; mi++)
                    {
                        if (_chosenTime[members[mi]] >= 0 && _model.HasRoom[members[mi]])
                            TransitionRoomOnly(members[mi], nextGroupRoom);
                    }
                    if (_roomConf < bestConf)
                    {
                        bestConf = _roomConf;
                        Array.Copy(_chosenRoom, bestRooms, bestRooms.Length);
                    }
                }
                continue;
            }

            int ci = item;
            int k = _chosenTime[ci];
            int curR = _chosenRoom[ci];
            var candRooms = _model.CandAllowedRooms[k];

            int nextR;
            if (rng.NextDouble() < 0.12)
            {
                nextR = candRooms[rng.Next(candRooms.Length)];
            }
            else
            {
                nextR = curR;
                long bestScore = long.MaxValue;
                int ties = 0;
                for (int ri = 0; ri < candRooms.Length; ri++)
                {
                    int r = candRooms[ri];
                    int conf = CountRoomOverlaps(ci, k, r, out _);
                    long sc = conf * 1_000_000L + _model.WeightRoom * _model.GetClassRoomPen(ci, r) + EvalRoomChoiceCost(ci, k, r);
                    if (sc < bestScore)
                    {
                        bestScore = sc;
                        nextR = r;
                        ties = 1;
                    }
                    else if (sc == bestScore && rng.Next(++ties) == 0)
                    {
                        nextR = r;
                    }
                }
            }

            if (nextR != curR)
            {
                TransitionRoomOnly(ci, nextR);
                if (_roomConf < bestConf)
                {
                    bestConf = _roomConf;
                    Array.Copy(_chosenRoom, bestRooms, bestRooms.Length);
                }
            }
        }

        if (_roomConf > bestConf)
        {
            Array.Copy(bestRooms, _chosenRoom, bestRooms.Length);
            RebuildRoomListsAndTotals();
        }
    }

    private void PolishSoftSameRoomGroups()
    {
        for (int g = 0; g < _model.SoftSameRoomGroups.Length; g++)
        {
            var members = _model.SoftSameRoomGroups[g];
            if (members.Length < 2) continue;

            bool skip = false;
            for (int i = 0; i < members.Length && !skip; i++)
            {
                int ci = members[i];
                if (_chosenTime[ci] < 0 || !_model.HasRoom[ci] || _model.HardSameRoomGroup[ci] >= 0)
                    skip = true;
            }
            if (skip) continue;

            // Skip groups whose times internally overlap each other.
            for (int i = 0; i < members.Length && !skip; i++)
            {
                int ki = _chosenTime[members[i]];
                for (int j = i + 1; j < members.Length; j++)
                {
                    int kj = _chosenTime[members[j]];
                    if (_model.CandStart[ki] < _model.CandEnd[kj] && _model.CandStart[kj] < _model.CandEnd[ki] &&
                        (_model.CandDays[ki] & _model.CandDays[kj]) != 0 &&
                        (_model.CandWeeks[ki] & _model.CandWeeks[kj]) != 0)
                    {
                        skip = true;
                        break;
                    }
                }
            }
            if (skip) continue;

            int baseTotal = ComputeScalarScore();
            var candRooms = _model.CandAllowedRooms[_chosenTime[members[0]]];
            int bestTargetRoom = -1;
            int bestGain = 0;

            for (int ri = 0; ri < candRooms.Length; ri++)
            {
                int r = candRooms[ri];
                bool validCommon = true;
                for (int i = 0; i < members.Length; i++)
                {
                    int ci = members[i];
                    if (Array.IndexOf(_model.CandAllowedRooms[_chosenTime[ci]], r) < 0 || _model.CandAllRoomsBlocked[_chosenTime[ci]])
                    {
                        validCommon = false;
                        break;
                    }
                }
                if (!validCommon) continue;

                // Save original rooms of members + any non-hard blockers in room r.
                var saved = new List<(int Cls, int OldRoom)>(members.Length + 4);
                var blockers = new List<int>();
                for (int i = 0; i < members.Length; i++)
                {
                    int ci = members[i];
                    saved.Add((ci, _chosenRoom[ci]));
                    int k = _chosenTime[ci];
                    for (int cj = _roomHead[r]; cj >= 0; cj = _roomNext[cj])
                    {
                        if (Array.IndexOf(members, cj) >= 0) continue;
                        int kj = _chosenTime[cj];
                        if (kj >= 0 && _model.CandStart[k] < _model.CandEnd[kj] && _model.CandStart[kj] < _model.CandEnd[k] &&
                            (_model.CandDays[k] & _model.CandDays[kj]) != 0 &&
                            (_model.CandWeeks[k] & _model.CandWeeks[kj]) != 0 &&
                            !blockers.Contains(cj))
                        {
                            blockers.Add(cj);
                        }
                    }
                }

                bool canMove = blockers.All(b => _model.HardSameRoomGroup[b] < 0);
                if (!canMove) continue;

                foreach (int b in blockers)
                    saved.Add((b, _chosenRoom[b]));

                foreach (int b in blockers)
                {
                    if (!TryFindBestFreeRoomForShift(b, _chosenTime[b], r, out int r2, out _))
                    {
                        canMove = false;
                        break;
                    }
                    TransitionRoomOnly(b, r2);
                }

                if (canMove)
                {
                    foreach (int ci in members)
                        TransitionRoomOnly(ci, r);
                    int gain = ComputeScalarScore() - baseTotal;
                    if (_roomConf == 0 && gain > bestGain)
                    {
                        bestGain = gain;
                        bestTargetRoom = r;
                    }
                }

                for (int i = saved.Count - 1; i >= 0; i--)
                    TransitionRoomOnly(saved[i].Cls, saved[i].OldRoom);
            }

            if (bestTargetRoom >= 0)
            {
                var blockers = new List<int>();
                foreach (int ci in members)
                {
                    int k = _chosenTime[ci];
                    for (int cj = _roomHead[bestTargetRoom]; cj >= 0; cj = _roomNext[cj])
                    {
                        if (Array.IndexOf(members, cj) >= 0) continue;
                        int kj = _chosenTime[cj];
                        if (kj >= 0 && _model.CandStart[k] < _model.CandEnd[kj] && _model.CandStart[kj] < _model.CandEnd[k] &&
                            (_model.CandDays[k] & _model.CandDays[kj]) != 0 &&
                            (_model.CandWeeks[k] & _model.CandWeeks[kj]) != 0 &&
                            !blockers.Contains(cj))
                        {
                            blockers.Add(cj);
                        }
                    }
                }
                foreach (int b in blockers)
                {
                    if (TryFindBestFreeRoomForShift(b, _chosenTime[b], bestTargetRoom, out int r2, out _))
                        TransitionRoomOnly(b, r2);
                }
                foreach (int ci in members)
                    TransitionRoomOnly(ci, bestTargetRoom);
            }
        }
    }

    private void RebuildRoomListsAndTotals()
    {
        RecomputeFullTotals(
            out _nMixed, out _timePen, out _roomPen, out _roomConf,
            out _softDistPen, out _hardDistVio, out _hardSameRoomVio, out _softSameRoomPen,
            out _mdlSoftPen, out _mdlHardVio, updateRoomListsAndMdl: true);
    }

    internal bool VerifyAgainstFull(out string? mismatchMessage)
    {
        Interlocked.Increment(ref NVerifies);
        if (_dirtyCount > 0)
            ProcessDirty();

        RecomputeFullTotals(
            out int fMixed, out long fTime, out long fRoom, out long fRoomConf,
            out long fSoftDist, out long fHardDist, out long fHardSr, out long fSoftSr,
            out long fMdlSoft, out long fMdlHard, updateRoomListsAndMdl: false);

        if (fMixed != _nMixed || fTime != _timePen || fRoom != _roomPen || fRoomConf != _roomConf ||
            fSoftDist != _softDistPen || fHardDist != _hardDistVio || fHardSr != _hardSameRoomVio ||
            fSoftSr != _softSameRoomPen || fMdlSoft != _mdlSoftPen || fMdlHard != _mdlHardVio)
        {
            Interlocked.Increment(ref Drifts);
            mismatchMessage =
                $"ITC-INC-DRIFT: inc=({BreakdownSummary()}) vs full=(mixed={fMixed} time={fTime} room={fRoom} conf={fRoomConf} dist={fSoftDist} hard={fHardDist} hsr={fHardSr} ssr={fSoftSr} mdlS={fMdlSoft} mdlH={fMdlHard})";
            _logger?.LogWarning(mismatchMessage);
            RebuildRoomListsAndTotals();
            return false;
        }
        mismatchMessage = null;
        return true;
    }

    private void VerifyAgainstFull() => VerifyAgainstFull(out _);

    private void RecomputeFullTotals(
        out int nMixed,
        out long timePen,
        out long roomPen,
        out long roomConf,
        out long softDistPen,
        out long hardDistVio,
        out long hardSameRoomVio,
        out long softSameRoomPen,
        out long mdlSoftPen,
        out long mdlHardVio,
        bool updateRoomListsAndMdl)
    {
        nMixed = 0;
        timePen = 0;
        roomPen = 0;
        roomConf = 0;
        softDistPen = 0;
        hardDistVio = 0;
        hardSameRoomVio = 0;
        softSameRoomPen = 0;
        mdlSoftPen = 0;
        mdlHardVio = 0;

        if (updateRoomListsAndMdl)
        {
            Array.Fill(_roomHead, -1);
            Array.Fill(_roomPrev, -1);
            Array.Fill(_roomNext, -1);
        }

        for (int ci = 0; ci < _model.ClassCount; ci++)
        {
            int k = _chosenTime[ci];
            if (k < 0)
            {
                nMixed++;
                continue;
            }
            timePen += _model.CandPenalty[k];
            if (_jointRooms && _chosenRoom[ci] >= 0)
            {
                int r = _chosenRoom[ci];
                roomPen += _model.GetClassRoomPen(ci, r);
                if (_model.CandAllRoomsBlocked[k])
                    roomConf++;
                if (updateRoomListsAndMdl)
                {
                    roomConf += CountRoomOverlaps(ci, k, r, out _);
                    LinkIntoRoom(ci, r);
                }
            }
        }

        if (_jointRooms && !updateRoomListsAndMdl)
        {
            for (int r = 0; r < _model.RoomCount; r++)
            {
                for (int ca = _roomHead[r]; ca >= 0; ca = _roomNext[ca])
                {
                    int ka = _chosenTime[ca];
                    if (ka < 0) continue;
                    for (int cb = _roomNext[ca]; cb >= 0; cb = _roomNext[cb])
                    {
                        int kb = _chosenTime[cb];
                        if (kb < 0) continue;
                        if (_model.CandStart[ka] < _model.CandEnd[kb] && _model.CandStart[kb] < _model.CandEnd[ka] &&
                            (_model.CandDays[ka] & _model.CandDays[kb]) != 0 &&
                            (_model.CandWeeks[ka] & _model.CandWeeks[kb]) != 0)
                        {
                            roomConf++;
                        }
                    }
                }
            }
        }

        for (int pIdx = 0; pIdx < _model.PairCount; pIdx++)
        {
            int a = _model.PairA[pIdx];
            int b = _model.PairB[pIdx];
            if (!IsPairViolated(pIdx, _chosenTime[a], _chosenTime[b], _chosenRoom[a], _chosenRoom[b]))
                continue;
            if (_model.PairType[pIdx] == ItcPairType.SameRoom)
            {
                if (_model.PairHard[pIdx]) hardSameRoomVio++;
                else softSameRoomPen += _model.PairPenalty[pIdx];
            }
            else
            {
                if (_model.PairHard[pIdx]) hardDistVio++;
                else softDistPen += _model.PairPenalty[pIdx];
            }
        }

        Span<int> loads = (_model.MdlCount > 0 && _model.TotalDays <= 256)
            ? stackalloc int[_model.TotalDays]
            : (_model.MdlCount > 0 ? new int[_model.TotalDays] : Span<int>.Empty);
        for (int m = 0; m < _model.MdlCount; m++)
        {
            int s = _model.MdlParam[m];
            var members = _model.MdlClasses[m];
            loads.Clear();
            for (int mi = 0; mi < members.Length; mi++)
            {
                int ci = members[mi];
                int k = _chosenTime[ci];
                if (k < 0) continue;
                int len = _model.CandLength[k];
                var meetDays = _model.CandMeetingDays[k];
                for (int i = 0; i < meetDays.Length; i++)
                    loads[meetDays[i]] += len;
            }
            int over = 0;
            for (int d = 0; d < _model.TotalDays; d++)
            {
                if (loads[d] > s)
                    over += loads[d] - s;
            }
            if (updateRoomListsAndMdl)
            {
                loads.CopyTo(_mdlLoad[m]);
                _mdlOverSum[m] = over;
            }
            int vio = over / _model.NrWeeks;
            if (_model.MdlHard[m]) mdlHardVio += vio;
            else mdlSoftPen += (long)vio * _model.MdlPenalty[m];
        }
    }

    private static int MatchCandidate(ItcProblemModel model, int ci, IReadOnlyList<SlotTracker> trackers)
    {
        int expected = model.ExpectedMeetings[ci];
        if (expected == 0 || trackers.Count != expected) return -1;

        int seenWords = (model.TotalDays + 63) >> 6;
        Span<ulong> seen = seenWords <= 8 ? stackalloc ulong[seenWords] : new ulong[seenWords];
        seen.Clear();

        uint daysMask = 0;
        uint weeksMask = 0;
        int pair0 = -1;
        for (int i = 0; i < expected; i++)
        {
            var tracker = trackers[i];
            if (!tracker.IsAssigned || !AccumulateSlot(model, tracker.ScheduleSlot, seen, ref daysMask, ref weeksMask, ref pair0))
                return -1;
        }
        return LookupCandidateByMasks(model, ci, expected, daysMask, weeksMask, pair0);
    }

    private static int MatchCandidate(ItcProblemModel model, int ci, IReadOnlyList<ScheduleSlotDTO> slots)
    {
        int expected = model.ExpectedMeetings[ci];
        if (expected == 0 || slots.Count != expected) return -1;

        int seenWords = (model.TotalDays + 63) >> 6;
        Span<ulong> seen = seenWords <= 8 ? stackalloc ulong[seenWords] : new ulong[seenWords];
        seen.Clear();

        uint daysMask = 0;
        uint weeksMask = 0;
        int pair0 = -1;
        for (int i = 0; i < expected; i++)
        {
            if (!AccumulateSlot(model, slots[i], seen, ref daysMask, ref weeksMask, ref pair0))
                return -1;
        }
        return LookupCandidateByMasks(model, ci, expected, daysMask, weeksMask, pair0);
    }

    private static bool AccumulateSlot(
        ItcProblemModel model,
        ScheduleSlotDTO slot,
        Span<ulong> seen,
        ref uint daysMask,
        ref uint weeksMask,
        ref int pair0)
    {
        if (slot.Date == DateTime.MinValue) return false;
        int p = slot.PairNumber;
        if (p < 1 || p > model.Starts.Length) return false;
        if (pair0 < 0) pair0 = p;
        else if (pair0 != p) return false;

        int di = (int)(slot.Date.Date - model.BaseDate).TotalDays;
        if (di < 0 || di >= model.TotalDays) return false;

        int wIdx = di >> 6;
        ulong bit = 1UL << (di & 63);
        if ((seen[wIdx] & bit) != 0) return false;
        seen[wIdx] |= bit;

        int w = di / model.NrDays;
        int d = di % model.NrDays;
        daysMask |= 1U << d;
        weeksMask |= 1U << w;
        return true;
    }

    private static int LookupCandidateByMasks(
        ItcProblemModel model,
        int ci,
        int expected,
        uint daysMask,
        uint weeksMask,
        int pair0)
    {
        if (BitOperations.PopCount(daysMask) * BitOperations.PopCount(weeksMask) != expected)
            return -1;

        int start = model.CandOff[ci];
        int end = model.CandOff[ci + 1];
        for (int k = start; k < end; k++)
        {
            if (model.CandPair[k] == pair0 &&
                model.CandDays[k] == daysMask &&
                model.CandWeeks[k] == weeksMask)
            {
                return k;
            }
        }
        return -1;
    }

    private static ClassroomDTO?[] BuildRoomDtos(FacultySeasonDTO root, ItcProblemModel model)
    {
        var arr = new ClassroomDTO?[model.RoomCount];
        foreach (var cr in root.Classrooms)
        {
            if (model.RoomIdToIdx.TryGetValue((int)cr.Id, out int rIdx))
                arr[rIdx] = cr;
        }
        return arr;
    }

    private static SlotTracker[][] BuildClassTrackers(Individual owner, ItcProblemModel model)
    {
        var lists = new List<SlotTracker>[model.ClassCount];
        for (int i = 0; i < lists.Length; i++)
            lists[i] = new List<SlotTracker>(Math.Max(1, model.ExpectedMeetings[i]));

        foreach (var t in owner.Slots.Values)
        {
            if (model.TryGetClassIdx(t.ScheduleSlot.GroupSubject.Id, out int ci))
                lists[ci].Add(t);
        }

        var res = new SlotTracker[model.ClassCount][];
        for (int i = 0; i < model.ClassCount; i++)
            res[i] = lists[i].ToArray();
        return res;
    }
}
