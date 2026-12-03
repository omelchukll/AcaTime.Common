using System.Text.Json;
using System.Text.Json.Serialization;

namespace AcaTime.Algorithm.Genetic.Diagnostics;

internal sealed class MoveDecisionGroupRecord
{
    [JsonPropertyName("schema_version")]
    public string SchemaVersion { get; set; } = LocalMoveFeatures.SchemaVersion;

    [JsonPropertyName("run_id")]
    public string RunId { get; set; } = "";

    [JsonPropertyName("instance_id")]
    public string InstanceId { get; set; } = "";

    [JsonPropertyName("seed")]
    public int Seed { get; set; }

    [JsonPropertyName("iteration")]
    public int Iteration { get; set; }

    [JsonPropertyName("elapsed_ms")]
    public long ElapsedMs { get; set; }

    [JsonPropertyName("base_score")]
    public int BaseScore { get; set; }

    [JsonPropertyName("current_score")]
    public int CurrentScore { get; set; }

    [JsonPropertyName("stagnation")]
    public int Stagnation { get; set; }

    [JsonPropertyName("target_source")]
    public string TargetSource { get; set; } = "";

    [JsonPropertyName("target_series_key")]
    public string TargetSeriesKey { get; set; } = "";

    [JsonPropertyName("context")]
    public float[] Context { get; set; } = Array.Empty<float>();

    [JsonPropertyName("pre_nodes")]
    public float[][] PreNodes { get; set; } = Array.Empty<float[]>();

    [JsonPropertyName("candidates")]
    public List<MoveCandidateOutcomeRecord> Candidates { get; set; } = new();
}

internal sealed class MoveCandidateOutcomeRecord
{
    [JsonPropertyName("heuristic_tier")]
    public int HeuristicTier { get; set; }

    [JsonPropertyName("blocker_count")]
    public int BlockerCount { get; set; }

    [JsonPropertyName("action")]
    public float[] Action { get; set; } = Array.Empty<float>();

    [JsonPropertyName("feasible")]
    public bool Feasible { get; set; }

    [JsonPropertyName("delta_1")]
    public int Delta1 { get; set; }

    [JsonPropertyName("delta_2")]
    public int Delta2 { get; set; }

    [JsonPropertyName("rb_nodes")]
    public int RbNodes { get; set; }

    [JsonPropertyName("rb_calls")]
    public long RbCalls { get; set; }

    [JsonPropertyName("trial_us")]
    public float TrialMicros { get; set; }

    [JsonPropertyName("post_nodes")]
    public float[][]? PostNodes { get; set; }
}

internal static class MoveTransitionCollector
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    internal static string Serialize(MoveDecisionGroupRecord record)
        => JsonSerializer.Serialize(record, JsonOptions);
}
