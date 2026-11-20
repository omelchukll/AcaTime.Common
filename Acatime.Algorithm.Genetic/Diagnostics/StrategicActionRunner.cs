using AcaTime.Algorithm.Genetic.Models;

namespace AcaTime.Algorithm.Genetic.Diagnostics;

/// <summary>
/// Strategic (meta-controller) action schema for the Jev-JEPA duo.
///
/// The action is deliberately <b>not</b> a micro-move: it chooses where to
/// spend the next block of search budget. The exact solver still executes and
/// validates every transition.
/// </summary>
internal sealed class StrategicActionSpec
{
    /// <summary>continue | repair | perturb | switch_portfolio | stop</summary>
    public string Type { get; set; } = "continue";

    /// <summary>Wall-clock budget for the action, milliseconds.</summary>
    public int BudgetMs { get; set; }

    /// <summary>Optional iteration cap (0 = time budget only).</summary>
    public int Iterations { get; set; }

    /// <summary>Destroy-repair series count (0 = solver parameter).</summary>
    public int SeriesCount { get; set; }

    /// <summary>Destroy-repair attempts (0 = solver parameter).</summary>
    public int Attempts { get; set; }

    /// <summary>Accepted loss for perturb-style actions (0 = solver parameter).</summary>
    public int MaxLoss { get; set; }

    /// <summary>Chain-kick moves for perturb (0 = solver parameter).</summary>
    public int Moves { get; set; }

    /// <summary>Light re-descent steps after the action (0 = solver parameter).</summary>
    public int RelocalIterations { get; set; }

    /// <summary>Portfolio for switch_portfolio: series | itc | adaptive.</summary>
    public string Portfolio { get; set; } = "";

    public Dictionary<string, string> Params { get; set; } = new();
}

internal static class StrategicActionParser
{
    public static List<StrategicActionSpec> Parse(
        string? spec, string? adapter, int defaultBudgetMs)
    {
        var budget = Math.Max(1, defaultBudgetMs);
        var tokens = (spec ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(x => x.Length > 0)
            .ToList();

        if (tokens.Count == 0)
            tokens = new List<string> { "continue", "repair", "perturb", "stop" };

        var result = new List<StrategicActionSpec>();
        foreach (var token in tokens)
        {
            // Allow "repair:2500" or "repair=2500" to override the budget.
            var parts = token.Split(new[] { ':', '=' }, 2, StringSplitOptions.TrimEntries);
            var name = parts[0].Trim().ToLowerInvariant();
            var actionBudget = budget;
            if (parts.Length == 2 && int.TryParse(parts[1], out var parsedBudget))
                actionBudget = Math.Max(1, parsedBudget);

            switch (name)
            {
                case "continue":
                case "local":
                    result.Add(new StrategicActionSpec
                    {
                        Type = "continue",
                        BudgetMs = actionBudget
                    });
                    break;
                case "repair":
                case "lns":
                    result.Add(new StrategicActionSpec
                    {
                        Type = "repair",
                        BudgetMs = actionBudget
                    });
                    break;
                case "targeted_lns":
                case "targeted":
                case "lns_targeted":
                    result.Add(new StrategicActionSpec
                    {
                        Type = "targeted_lns",
                        BudgetMs = actionBudget
                    });
                    break;
                case "exact_sub":
                case "cp_sat":
                case "exact":
                    result.Add(new StrategicActionSpec
                    {
                        Type = "exact_sub",
                        BudgetMs = actionBudget
                    });
                    break;
                case "ejection_chain":
                case "eject":
                case "evict":
                    result.Add(new StrategicActionSpec
                    {
                        Type = "ejection_chain",
                        BudgetMs = actionBudget
                    });
                    break;
                case "diversify":
                case "restart":
                case "kick_big":
                    result.Add(new StrategicActionSpec
                    {
                        Type = "diversify",
                        BudgetMs = actionBudget
                    });
                    break;
                case "perturb":
                case "kick":
                    result.Add(new StrategicActionSpec
                    {
                        Type = "perturb",
                        BudgetMs = actionBudget
                    });
                    break;
                case "switch_portfolio":
                case "portfolio":
                case "switch":
                    result.Add(new StrategicActionSpec
                    {
                        Type = "switch_portfolio",
                        BudgetMs = actionBudget,
                        Portfolio = AlternativePortfolio(adapter)
                    });
                    break;
                case "itc":
                    result.Add(new StrategicActionSpec
                    {
                        Type = "switch_portfolio",
                        BudgetMs = actionBudget,
                        Portfolio = "itc"
                    });
                    break;
                case "series":
                    result.Add(new StrategicActionSpec
                    {
                        Type = "switch_portfolio",
                        BudgetMs = actionBudget,
                        Portfolio = "series"
                    });
                    break;
                case "stop":
                case "halt":
                    result.Add(new StrategicActionSpec
                    {
                        Type = "stop",
                        BudgetMs = 0
                    });
                    break;
                default:
                    // Unknown token: keep the run alive but make the mistake
                    // visible in the decision schema.
                    result.Add(new StrategicActionSpec
                    {
                        Type = "unknown:" + name,
                        BudgetMs = actionBudget
                    });
                    break;
            }
        }

        return result;
    }

    private static string AlternativePortfolio(string? adapter) =>
        string.Equals(adapter, "itc", StringComparison.OrdinalIgnoreCase)
            ? "series"
            : "itc";
}

/// <summary>
/// Compact state card for Jev. The full state stays in snapshot-*.json; this
/// is the human/LLM-readable subset used by the decision model.
/// </summary>
internal sealed class StrategicStateCard
{
    public string SchemaVersion { get; set; } = "0.2";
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
    public long RemainingMs { get; set; }
    public int LineageTag { get; set; }
    public bool CheapEngineAvailable { get; set; }
    public string Portfolio { get; set; } = "series";
    public bool AdaptivePortfolio { get; set; }
    public InstanceSummary Instance { get; set; } = new();
    public List<PopulationCard> Population { get; set; } = new();
    public List<SeriesState> TopSeries { get; set; } = new();
    public List<HotspotInfo> Hotspots { get; set; } = new();
    public List<RecentOperationInfo> RecentOps { get; set; } = new();
    public List<StrategicActionSpec> Actions { get; set; } = new();
    public StrategicActionHistory? LastAction { get; set; }
    public string Question { get; set; } = "Which strategic action should be executed next?";
}

internal sealed class PopulationCard
{
    public int Index { get; set; }
    public int Score { get; set; }
    public int Lineage { get; set; }
}

internal sealed class StrategicActionHistory
{
    public string Type { get; set; } = "";
    public int Gain { get; set; }
    public long TimeMs { get; set; }
    public bool Accepted { get; set; }
}

internal sealed class StrategicActionOutcome
{
    public StrategicActionSpec Action { get; set; } = new();
    public int Repeat { get; set; }
    public int Seed { get; set; }
    public int ScoreBefore { get; set; }
    public int ImmediateScoreAfter { get; set; }
    public int ImmediateGain { get; set; }
    public int RecoveryScoreAfter { get; set; }
    public int RecoveryBestAfter { get; set; }
    public int RecoveryGain { get; set; }
    public int RecoveryBestGain { get; set; }
    public long RecoveryTimeMs { get; set; }
    public long TotalTimeMs { get; set; }
    public int ScoreAfter { get; set; }
    public int BestBefore { get; set; }
    public int BestAfter { get; set; }
    public int Gain { get; set; }
    public int BestGain { get; set; }
    public double GainPerSecond { get; set; }
    public long TimeMs { get; set; }
    public int Iterations { get; set; }
    public bool Accepted { get; set; }
    public bool Recovered { get; set; }
    public int Unassigned { get; set; }
    public int ChangedCount { get; set; }
    public List<string> ChangedSeries { get; set; } = new();
}

internal sealed class StrategicDecisionRecord
{
    public string SchemaVersion { get; set; } = "0.2";
    public string SnapshotId { get; set; } = "";
    public string RunId { get; set; } = "";
    public string InstanceId { get; set; } = "";
    public int PopulationIndex { get; set; }
    public int Iteration { get; set; }
    public StrategicStateCard State { get; set; } = new();
    public List<StrategicActionOutcome> Outcomes { get; set; } = new();
    public string BestAction { get; set; } = "stop";
    public string BestActionMode { get; set; } = "stop";
    public int BestRepeat { get; set; }
    public int BestGain { get; set; }
    public int BestBestGain { get; set; }
    public double BestGainPerSecond { get; set; }
    public string BestImmediateAction { get; set; } = "stop";
    public int BestImmediateGain { get; set; }
    public string BestRecoveryAction { get; set; } = "stop";
    public int BestRecoveryGain { get; set; }
    public int BestRecoveryBestGain { get; set; }
    public string LabelSource { get; set; } = "counterfactual_action";
}

/// <summary>
/// One row per (state, action, repeat). The pre-state is the snapshot; the
/// post-state is reconstructable from the snapshot plus the changed series
/// delta, which is what the JEPA trainer consumes.
/// </summary>
internal sealed class StrategicActionTransitionRecord
{
    public string SchemaVersion { get; set; } = "0.2";
    public string SnapshotId { get; set; } = "";
    public string RunId { get; set; } = "";
    public string InstanceId { get; set; } = "";
    public int PopulationIndex { get; set; }
    public int Iteration { get; set; }
    public StrategicActionSpec Action { get; set; } = new();
    public int Repeat { get; set; }
    public int Seed { get; set; }
    public int ScoreBefore { get; set; }
    public int ScoreAfter { get; set; }
    public int ImmediateScoreAfter { get; set; }
    public int RecoveryScoreAfter { get; set; }
    public int RecoveryBestAfter { get; set; }
    public int RecoveryGain { get; set; }
    public int RecoveryBestGain { get; set; }
    public long RecoveryTimeMs { get; set; }
    public int BestBefore { get; set; }
    public int BestAfter { get; set; }
    public int Gain { get; set; }
    public int BestGain { get; set; }
    public long Milliseconds { get; set; }
    public int Iterations { get; set; }
    public bool Accepted { get; set; }
    public bool Recovered { get; set; }
    public int Unassigned { get; set; }
    public List<string> ChangedSeries { get; set; } = new();
    public Dictionary<string, SeriesPosition> PostSeries { get; set; } = new();
}

/// <summary>
/// One action trial inside a runtime-controller checkpoint. The trial runs on
/// a clone; the live search is untouched unless this trial is adopted.
/// </summary>
internal sealed class RuntimeActionOutcome
{
    public StrategicActionSpec Action { get; set; } = new();
    public int Seed { get; set; }
    public int ScoreBefore { get; set; }
    public int ScoreAfter { get; set; }
    public int RecoveryAfter { get; set; }
    public int BestScore { get; set; }
    public int Gain { get; set; }
    public long TimeMs { get; set; }
    public long RecoveryTimeMs { get; set; }
    public int Iterations { get; set; }
    public bool Complete { get; set; }
}

/// <summary>
/// One runtime-controller checkpoint. This is the online analogue of the
/// counterfactual strategic decision: it records what was tried, what the
/// exact solver verified, and whether the live search adopted it.
/// </summary>
internal sealed class RuntimeControllerRecord
{
    public string SchemaVersion { get; set; } = "0.1";
    public string RunId { get; set; } = "";
    public string InstanceId { get; set; } = "";
    public int Iteration { get; set; }
    public int Stagnation { get; set; }
    public int ScoreBefore { get; set; }
    public int BestBefore { get; set; }
    public int ElapsedMs { get; set; }
    public long RemainingMs { get; set; }
    public int RecentRewardSum { get; set; }
    public int RecentRewardWindow { get; set; }
    public List<RuntimeActionOutcome> Outcomes { get; set; } = new();
    public string AdoptedAction { get; set; } = "";
    public int AdoptedScore { get; set; }
    public int Gain { get; set; }
    public long TimeMs { get; set; }
    public string LabelSource { get; set; } = "runtime_verified";
}
