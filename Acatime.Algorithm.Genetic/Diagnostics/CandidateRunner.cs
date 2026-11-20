namespace AcaTime.Algorithm.Genetic.Diagnostics;

/// <summary>
/// Candidate-level (neighbourhood-ranking) dataset.
///
/// Instead of one global action per state, the solver generates many concrete
/// series sets, runs the same repair action on each, and records the exact
/// long-horizon outcome. The decision model ranks candidates within a state.
/// </summary>
internal sealed class CandidateSpec
{
    public string CandidateId { get; set; } = "";
    public string Source { get; set; } = "unknown";
    public string Strategy { get; set; } = "targeted_lns";
    public List<int> SeriesIds { get; set; } = new();
    public List<string> SeriesKeys { get; set; } = new();
    public CandidateFeatureSet Features { get; set; } = new();
}

internal sealed class CandidateFeatureSet
{
    public int SeriesCount { get; set; }
    public double DomainMean { get; set; }
    public int DomainMin { get; set; }
    public double HeatMean { get; set; }
    public double ConflictMean { get; set; }
    public double StructuralMean { get; set; }
    public int LowDaysCount { get; set; }
    public int TeacherCount { get; set; }
    public int GroupCount { get; set; }
    public double RuleWeightMax { get; set; }
    public double RuleDeltaSum { get; set; }
    public double FreeDomainMean { get; set; }
    public int FreeDomainSum { get; set; }
    public double SingleBlockerDomainMean { get; set; }
    public double EjectableDomainMean { get; set; }
    public int EjectableDomainSum { get; set; }
    public double MultiBlockerDomainMean { get; set; }
    public double SameDayPeerMean { get; set; }
    public int LockedSeriesCount { get; set; }
    public int UnlockedDomainCount { get; set; }
    public int ExternalBlockerCount { get; set; }
}

internal sealed class CandidateOutcome
{
    public CandidateSpec Candidate { get; set; } = new();
    public int Gain { get; set; }
    public int RecoveryGain { get; set; }
    public int RecoveryBestGain { get; set; }
    public long TimeMs { get; set; }
    public long RecoveryTimeMs { get; set; }
    public long TotalTimeMs { get; set; }
    public int ChangedCount { get; set; }
    public bool Accepted { get; set; }
    public bool Recovered { get; set; }
    public int Unassigned { get; set; }
}

internal sealed class CandidateDecisionRecord
{
    public string SchemaVersion { get; set; } = "0.2";
    public string SnapshotId { get; set; } = "";
    public string RunId { get; set; } = "";
    public string InstanceId { get; set; } = "";
    public int PopulationIndex { get; set; }
    public int Iteration { get; set; }
    public StrategicStateCard State { get; set; } = new();
    public List<CandidateOutcome> Candidates { get; set; } = new();
    public string BestCandidateId { get; set; } = "";
    public int BestRecoveryBestGain { get; set; }
    public int ContinueGain { get; set; }
    public int ContinueRecoveryGain { get; set; }
    public int ContinueRecoveryBestGain { get; set; }
    public long ContinueTimeMs { get; set; }
    public string LabelSource { get; set; } = "candidate_long_horizon";
}
