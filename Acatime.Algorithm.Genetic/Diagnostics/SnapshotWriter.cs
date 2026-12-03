using System.Text.Json;
using System.Text.Json.Serialization;
using AcaTime.Algorithm.Genetic.Models;
using AcaTime.ScheduleCommon.Models.Calc;
using Microsoft.Extensions.Logging;

namespace AcaTime.Algorithm.Genetic.Diagnostics;

/// <summary>
/// Dumps the solver state and counterfactual operator outcomes in a format
/// suitable for training Jev-style decision models and JEPA-style world models.
///
/// Files (per run):
///   instance-{runId}.json       — static instance/series metadata (once)
///   snapshot-{runId}-{seq}.json — dynamic state at stagnation
///   decisions-{runId}.jsonl     — one row per snapshot with per-op gains/labels
///   transitions-{runId}.jsonl   — one row per (snapshot, op) transition
///
/// The writer is deliberately dumb: it serializes DTOs built by the solver.
/// It never mutates the search state and never touches the RNG.
/// </summary>
internal sealed class SnapshotWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static int _writerCounter;

    private readonly string _directory;
    private readonly string _runId;
    private readonly ILogger _logger;
    private readonly object _writeLock = new();
    private bool _instanceWritten;

    public string RunId => _runId;

    private SnapshotWriter(string directory, string runId, ILogger logger)
    {
        _directory = directory;
        _runId = runId;
        _logger = logger;
    }

    public static SnapshotWriter? TryCreate(AlgorithmParams parameters, FacultySeasonDTO root, ILogger logger)
    {
        if ((!parameters.SnapshotEnabled &&
             !parameters.StrategicActionsEnabled &&
             !parameters.CandidateCollectionEnabled &&
             !parameters.RuntimeControllerEnabled) ||
            string.IsNullOrWhiteSpace(parameters.SnapshotDirectory))
            return null;

        try
        {
            var directory = Path.GetFullPath(parameters.SnapshotDirectory);
            Directory.CreateDirectory(directory);
            var baseId = string.IsNullOrWhiteSpace(parameters.SnapshotRunId)
                ? DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6]
                : parameters.SnapshotRunId;
            // Each solver unit gets its own lane suffix: parallel branches must
            // never append to the same decisions/transitions file.
            var lane = Interlocked.Increment(ref _writerCounter);
            var runId = $"{baseId}-L{lane}";
            var writer = new SnapshotWriter(directory, runId, logger);
            writer.WriteInstance(root);
            return writer;
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "SnapshotWriter: не вдалося ініціалізувати збір даних у {Directory}",
                parameters.SnapshotDirectory);
            return null;
        }
    }

    public void WriteSnapshot(StateSnapshot snapshot) =>
        WriteJson($"snapshot-{snapshot.SnapshotId}.json", snapshot);

    public void AppendDecision(DecisionRecord record) =>
        AppendJsonLine($"decisions-{_runId}.jsonl", record);

    public void AppendTransition(TransitionRecord record) =>
        AppendJsonLine($"transitions-{_runId}.jsonl", record);

    public void AppendActionDecision(StrategicDecisionRecord record) =>
        AppendJsonLine($"action-decisions-{_runId}.jsonl", record);

    public void AppendActionTransition(StrategicActionTransitionRecord record) =>
        AppendJsonLine($"action-transitions-{_runId}.jsonl", record);

    public void AppendCandidateDecision(CandidateDecisionRecord record) =>
        AppendJsonLine($"candidate-decisions-{_runId}.jsonl", record);

    public void AppendRuntimeControllerDecision(RuntimeControllerRecord record) =>
        AppendJsonLine($"runtime-controller-{_runId}.jsonl", record);

    private void WriteInstance(FacultySeasonDTO root)
    {
        if (_instanceWritten)
            return;

        var series = new List<SeriesInfo>();
        foreach (var groupSubject in root.GroupSubjects)
        {
            foreach (var group in groupSubject.ScheduleSlots
                         .GroupBy(s => s.LessonSeriesId ?? -(s.LessonNumber + 1)))
            {
                var slots = group.OrderBy(s => s.LessonNumber).ToList();
                var first = slots[0];
                series.Add(new SeriesInfo
                {
                    SeriesKey = SeriesKey(first),
                    GroupSubjectId = groupSubject.Id,
                    SeriesId = first.LessonSeriesId,
                    FirstLessonNumber = first.LessonNumber,
                    SeriesLength = first.LessonSeriesLength,
                    TeacherId = groupSubject.Teacher?.Id ?? 0,
                    SubjectId = groupSubject.Subject?.Id ?? 0,
                    GroupIds = groupSubject.Groups?.Select(g => g.Id).ToList() ?? new List<long>(),
                    StudentCount = groupSubject.StudentCount,
                    SlotKeys = slots.Select(SlotKey).ToList()
                });
            }
        }

        var instance = new InstanceInfo
        {
            RunId = _runId,
            InstanceId = root.Id.ToString(),
            Name = root.Name,
            BeginSeason = root.BeginSeason,
            EndSeason = root.EndSeason,
            MaxLessonsPerDay = root.MaxLessonsPerDay,
            GroupSubjectCount = root.GroupSubjects.Count,
            SlotCount = root.GroupSubjects.Sum(x => x.ScheduleSlots.Count),
            SeriesCount = series.Count,
            TeacherCount = root.GroupSubjects.Select(x => x.Teacher?.Id).Where(x => x.HasValue).Distinct().Count(),
            StudentGroupCount = root.GroupSubjects.SelectMany(x => x.Groups ?? new List<StudentLessonGroupDTO>())
                .Select(x => x.Id).Distinct().Count(),
            ClassroomCount = root.Classrooms.Count,
            Classrooms = root.Classrooms.Select(x => new ClassroomInfo
            {
                Id = x.Id,
                Name = x.Name,
                StudentCount = x.StudentCount
            }).ToList(),
            Series = series
        };

        WriteJson($"instance-{_runId}.json", instance);
        _instanceWritten = true;
    }

    private void WriteJson<T>(string fileName, T value)
    {
        try
        {
            lock (_writeLock)
            {
                File.WriteAllText(Path.Combine(_directory, fileName),
                    JsonSerializer.Serialize(value, JsonOptions));
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "SnapshotWriter: не вдалося записати {File}", fileName);
        }
    }

    private void AppendJsonLine<T>(string fileName, T value)
    {
        try
        {
            lock (_writeLock)
            {
                File.AppendAllText(Path.Combine(_directory, fileName),
                    JsonSerializer.Serialize(value, JsonOptions) + Environment.NewLine);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "SnapshotWriter: не вдалося дописати {File}", fileName);
        }
    }

    // ── Stable keys ────────────────────────────────────────────────────────

    public static string SlotKey(ScheduleSlotDTO slot) =>
        $"{slot.GroupSubject.Id}:{slot.Id}:{slot.LessonNumber}";

    public static string SeriesKey(ScheduleSlotDTO slot) =>
        $"{slot.GroupSubject.Id}:{slot.LessonSeriesId?.ToString() ?? ("L" + slot.LessonNumber)}";

    public static string OperationName(int operation) => operation switch
    {
        0 => "chain",
        1 => "long_mutation",
        2 => "swap",
        3 => "short_mutation",
        4 => "long_mutation",
        5 => "destroy_repair",
        6 => "chain",
        7 => "chain",
        8 => "hotspot_relocate",
        9 => "itc_class_mutation",
        10 => "itc_double_class_mutation",
        11 => "itc_evict_chain",
        12 => "itc_room_aware_evict_chain",
        13 => "cluster_ruin_repair",
        _ => $"op_{operation}"
    };

    public static List<int> ParseOps(string? ops, string? adapter)
    {
        if (!string.IsNullOrWhiteSpace(ops))
        {
            return ops.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => int.TryParse(x.Trim(), out var value) ? value : (int?)null)
                .Where(x => x.HasValue)
                .Select(x => x!.Value)
                .Distinct()
                .ToList();
        }

        return string.Equals(adapter, "itc", StringComparison.OrdinalIgnoreCase)
            ? new List<int> { 9, 10, 11 }
            : new List<int> { 1, 3, 2, 5, 6, 8 };
    }
}

// ── DTOs ──────────────────────────────────────────────────────────────────

internal sealed class InstanceInfo
{
    public string RunId { get; set; } = "";
    public string InstanceId { get; set; } = "";
    public string? Name { get; set; }
    public DateTime BeginSeason { get; set; }
    public DateTime EndSeason { get; set; }
    public int MaxLessonsPerDay { get; set; }
    public int GroupSubjectCount { get; set; }
    public int SlotCount { get; set; }
    public int SeriesCount { get; set; }
    public int TeacherCount { get; set; }
    public int StudentGroupCount { get; set; }
    public int ClassroomCount { get; set; }
    public List<ClassroomInfo> Classrooms { get; set; } = new();
    public List<SeriesInfo> Series { get; set; } = new();
}

internal sealed class ClassroomInfo
{
    public long Id { get; set; }
    public string? Name { get; set; }
    public int StudentCount { get; set; }
}

internal sealed class SeriesInfo
{
    public string SeriesKey { get; set; } = "";
    public long GroupSubjectId { get; set; }
    public int? SeriesId { get; set; }
    public int FirstLessonNumber { get; set; }
    public int SeriesLength { get; set; }
    public long TeacherId { get; set; }
    public long SubjectId { get; set; }
    public List<long> GroupIds { get; set; } = new();
    public int StudentCount { get; set; }
    public List<string> SlotKeys { get; set; } = new();
}

internal sealed class StateSnapshot
{
    public string SnapshotId { get; set; } = "";
    public string RunId { get; set; } = "";
    public string InstanceId { get; set; } = "";
    public int PopulationIndex { get; set; }
    public int Iteration { get; set; }
    public int Score { get; set; }
    public int BestScore { get; set; }
    public int BaseScore { get; set; }
    public int Stagnation { get; set; }
    public long ElapsedMs { get; set; }
    public int LineageTag { get; set; }
    public bool CheapEngineAvailable { get; set; }
    public List<SeriesState> Series { get; set; } = new();
    public List<HotspotInfo> Hotspots { get; set; } = new();
    public List<RecentOperationInfo> RecentOps { get; set; } = new();
}

internal sealed class SeriesState
{
    public string SeriesKey { get; set; } = "";
    public DateTime Date { get; set; }
    public int Pair { get; set; }
    public long? ClassroomId { get; set; }
    public bool Assigned { get; set; }
    public int DomainSize { get; set; }
    public double Heat { get; set; }
    public int ConflictDegree { get; set; }
    public int StructuralScore { get; set; }
    public bool IsFirst { get; set; }
    public bool IsLowDaysDanger { get; set; }
    public int FreeDomainCount { get; set; }
    public int SingleBlockerDomainCount { get; set; }
    public int EjectableDomainCount { get; set; }
    public int MultiBlockerDomainCount { get; set; }
    public int UniqueBlockerCount { get; set; }
    public int SameDayPeerCount { get; set; }
    public int MinBlockers { get; set; }
    public List<string> SingleBlockerSeriesKeys { get; set; } = new();
}

internal sealed class HotspotInfo
{
    public string Source { get; set; } = "cheap_eval";
    public double Weight { get; set; }
    public long RuleId { get; set; }
    public string? RuleName { get; set; }
    public int RuleValue { get; set; }
    public int RuleBaseline { get; set; }
    public int RuleDelta { get; set; }
    public long? Unit { get; set; }
    public int SeriesCount { get; set; }
    public double SeriesDomainMean { get; set; }
    public int SeriesDomainMin { get; set; }
    public double SeriesHeatMean { get; set; }
    public int SeriesLowDaysCount { get; set; }
    public double SeriesFreeDomainMean { get; set; }
    public int SeriesFreeDomainMax { get; set; }
    public double SeriesEjectableDomainMean { get; set; }
    public int SeriesEjectableDomainMax { get; set; }
    public double SeriesMultiBlockerMean { get; set; }
    public double SeriesSameDayPeerMean { get; set; }
    public int SeriesLockedCount { get; set; }
    public List<string> SeriesKeys { get; set; } = new();
    public List<string> SlotKeys { get; set; } = new();
    public List<long> TeacherIds { get; set; } = new();
    public List<long> GroupIds { get; set; } = new();
    public DateTime? Date { get; set; }
    public int? Pair { get; set; }
}

internal sealed class RecentOperationInfo
{
    public int Iteration { get; set; }
    public int Operation { get; set; }
    public string OperationName { get; set; } = "";
    public long Milliseconds { get; set; }
    public int Reward { get; set; }
    public int ScoreBefore { get; set; }
    public int ScoreAfter { get; set; }
    public bool Accepted { get; set; }
}

internal sealed class DecisionRecord
{
    public string SnapshotId { get; set; } = "";
    public string RunId { get; set; } = "";
    public string InstanceId { get; set; } = "";
    public int PopulationIndex { get; set; }
    public int Iteration { get; set; }
    public int Score { get; set; }
    public int BestScore { get; set; }
    public int Stagnation { get; set; }
    public long ElapsedMs { get; set; }
    public bool CheapEngineAvailable { get; set; }
    public string HotspotSource { get; set; } = "none";
    public InstanceSummary Instance { get; set; } = new();
    public List<HotspotInfo> Hotspots { get; set; } = new();
    public List<RecentOperationInfo> RecentOps { get; set; } = new();
    public List<CandidateRecord> Candidates { get; set; } = new();
    public string BestOp { get; set; } = "none";
    public int BestGain { get; set; }
    public string BestHorizonOp { get; set; } = "none";
    public int BestHorizonGain { get; set; }
    public string LabelSource { get; set; } = "counterfactual";
}

internal sealed class InstanceSummary
{
    public int GroupSubjects { get; set; }
    public int Slots { get; set; }
    public int Series { get; set; }
    public int Teachers { get; set; }
    public int StudentGroups { get; set; }
    public int Classrooms { get; set; }
    public int MaxLessonsPerDay { get; set; }
    public int Days { get; set; }
}

internal sealed class CandidateRecord
{
    public int Operation { get; set; }
    public string OperationName { get; set; } = "";
    public int ScoreAfter { get; set; }
    public int Gain { get; set; }
    public int HorizonScoreAfter { get; set; }
    public int HorizonGain { get; set; }
    public long Milliseconds { get; set; }
    public bool Accepted { get; set; }
    public List<int> RepeatGains { get; set; } = new();
}

internal sealed class TransitionRecord
{
    public string SnapshotId { get; set; } = "";
    public string RunId { get; set; } = "";
    public int PopulationIndex { get; set; }
    public int Iteration { get; set; }
    public int Operation { get; set; }
    public string OperationName { get; set; } = "";
    public int ScoreBefore { get; set; }
    public int ScoreAfter { get; set; }
    public int Gain { get; set; }
    public int HorizonScoreAfter { get; set; }
    public int HorizonGain { get; set; }
    public long Milliseconds { get; set; }
    public List<string> ChangedSeries { get; set; } = new();
    public Dictionary<string, SeriesPosition> PostSeries { get; set; } = new();
}

internal sealed class SeriesPosition
{
    public DateTime Date { get; set; }
    public int Pair { get; set; }
    public long? ClassroomId { get; set; }
}
