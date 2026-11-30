using AcaTime.Algorithm.Genetic.Models;
using Xunit;

namespace AcaTime.Algorithm.Genetic.Tests;

public class AlgorithmParamsTests
{
    [Fact]
    public void RuntimeController_IsOffByDefault()
    {
        var parameters = new AlgorithmParams(new Dictionary<string, string>());

        Assert.False(parameters.RuntimeControllerEnabled);
        Assert.Equal(0, parameters.RuntimeControllerRecoveryMs);
        Assert.Equal(1, parameters.RuntimeControllerMinGain);
        Assert.Equal(1000, parameters.RuntimeControllerBudgetMs);
        Assert.Equal(8000, parameters.RuntimeControllerMinIntervalMs);
        Assert.Equal(-1, parameters.RuntimeControllerMaxRecentReward);
        Assert.Equal(12, parameters.RuntimeControllerRecentRewardWindow);
        Assert.Equal("", parameters.CandidateStrategySet);
        Assert.Equal(20000, parameters.CandidateExactMaxNodes);
        Assert.Equal(0, parameters.CandidateMinIntervalMs);
        Assert.Equal(0, parameters.StrategicActionMinIntervalMs);
        Assert.False(parameters.EvictChainTopologyHeuristic);
        Assert.False(parameters.MoveLogEnabled);
        Assert.Null(parameters.MoveLogFile);
        Assert.Equal(5, parameters.MoveLogEveryNIterations);
        Assert.Equal(500, parameters.MoveLogMaxGroups);
        Assert.Equal(8, parameters.MoveLogMaxCandidates);
        Assert.True(parameters.MoveLogComputeDelta2);
    }

    [Fact]
    public void RuntimeController_ParsesSafetyAndPortfolioOverrides()
    {
        var parameters = new AlgorithmParams(new Dictionary<string, string>
        {
            ["RuntimeControllerEnabled"] = "true",
            ["RuntimeControllerActionSet"] = "perturb",
            ["RuntimeControllerBudgetMs"] = "2500",
            ["RuntimeControllerRecoveryMs"] = "3000",
            ["RuntimeControllerMaxCheckpoints"] = "2",
            ["RuntimeControllerEveryNIterations"] = "5",
            ["RuntimeControllerMinStagnation"] = "12",
            ["RuntimeControllerMinIntervalMs"] = "20000",
            ["RuntimeControllerMaxMilliseconds"] = "9000",
            ["RuntimeControllerMinGain"] = "500",
            ["RuntimeControllerPerturbLoss"] = "3000",
            ["RuntimeControllerPerturbMoves"] = "3",
            ["RuntimeControllerMaxRecentReward"] = "0",
            ["RuntimeControllerRecentRewardWindow"] = "8",
            ["CandidateStrategySet"] = "targeted_lns,exact_sub",
            ["CandidateExactMaxNodes"] = "5000",
            ["CandidateMinIntervalMs"] = "12000",
            ["StrategicActionMinIntervalMs"] = "15000",
            ["EvictChainTopologyHeuristic"] = "true",
            ["MoveLogEnabled"] = "true",
            ["MoveLogFile"] = "/tmp/moves.jsonl",
            ["MoveLogEveryNIterations"] = "4",
            ["MoveLogMaxGroups"] = "250",
            ["MoveLogMaxCandidates"] = "12",
            ["MoveLogComputeDelta2"] = "false"
        });

        Assert.True(parameters.RuntimeControllerEnabled);
        Assert.Equal("perturb", parameters.RuntimeControllerActionSet);
        Assert.Equal(2500, parameters.RuntimeControllerBudgetMs);
        Assert.Equal(3000, parameters.RuntimeControllerRecoveryMs);
        Assert.Equal(2, parameters.RuntimeControllerMaxCheckpoints);
        Assert.Equal(5, parameters.RuntimeControllerEveryNIterations);
        Assert.Equal(12, parameters.RuntimeControllerMinStagnation);
        Assert.Equal(20000, parameters.RuntimeControllerMinIntervalMs);
        Assert.Equal(9000, parameters.RuntimeControllerMaxMilliseconds);
        Assert.Equal(500, parameters.RuntimeControllerMinGain);
        Assert.Equal(3000, parameters.RuntimeControllerPerturbLoss);
        Assert.Equal(3, parameters.RuntimeControllerPerturbMoves);
        Assert.Equal(0, parameters.RuntimeControllerMaxRecentReward);
        Assert.Equal(8, parameters.RuntimeControllerRecentRewardWindow);
        Assert.Equal("targeted_lns,exact_sub", parameters.CandidateStrategySet);
        Assert.Equal(5000, parameters.CandidateExactMaxNodes);
        Assert.Equal(12000, parameters.CandidateMinIntervalMs);
        Assert.Equal(15000, parameters.StrategicActionMinIntervalMs);
        Assert.True(parameters.EvictChainTopologyHeuristic);
        Assert.True(parameters.MoveLogEnabled);
        Assert.Equal("/tmp/moves.jsonl", parameters.MoveLogFile);
        Assert.Equal(4, parameters.MoveLogEveryNIterations);
        Assert.Equal(250, parameters.MoveLogMaxGroups);
        Assert.Equal(12, parameters.MoveLogMaxCandidates);
        Assert.False(parameters.MoveLogComputeDelta2);
    }
}
