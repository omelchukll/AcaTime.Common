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
        Assert.False(parameters.MoveJevJepaEnabled);
        Assert.Null(parameters.MoveJevJepaModelFile);
        Assert.Equal(12, parameters.MoveJevJepaMaxCandidates);
        Assert.Equal(3, parameters.MoveJevJepaTopK);
        Assert.False(parameters.MoveJevJepaUseDelta12);
        Assert.False(parameters.EvictChainSingleClone);
        Assert.False(parameters.MoveJevJepaPortfolioEnabled);
        Assert.Equal(8, parameters.MoveJevJepaPortfolioSeries);
        Assert.Equal(3, parameters.MoveJevJepaGlobalTopK);
        Assert.Equal(0.35, parameters.MoveJevJepaCostPenalty, precision: 6);
        Assert.Equal(-1e9, parameters.MoveJevJepaSkipThreshold);
        Assert.False(parameters.MoveJevJepaAdaptiveTopK);
        Assert.Equal(10, parameters.MoveJevJepaMaxGlobalTopK);
        Assert.False(parameters.MoveJevJepaOnlineAdapterEnabled);
        Assert.Equal(0.995, parameters.MoveJevJepaTtaForgetting, precision: 6);
        Assert.Equal(0.25, parameters.MoveJevJepaTtaUcbBeta, precision: 6);
        Assert.Equal(10.0, parameters.MoveJevJepaTtaReg, precision: 6);
        Assert.False(parameters.MoveJevJepaTunnelEnabled);
        Assert.Equal(8, parameters.MoveJevJepaTunnelMinStagnation);
        Assert.Equal(3, parameters.MoveJevJepaTunnelMaxFollowUps);
        Assert.Equal(0.05, parameters.MoveJevJepaTunnelMinNetPred, precision: 6);
        Assert.False(parameters.MoveJevJepaLatentIlsEnabled);
        Assert.Equal(8, parameters.MoveJevJepaLatentIlsCandidates);
        Assert.Equal(1.0, parameters.MoveJevJepaLatentIlsEscapeWeight, precision: 6);
        Assert.Equal(0.75, parameters.MoveJevJepaLatentIlsUnlockWeight, precision: 6);
        Assert.Equal(1.5, parameters.MoveJevJepaLatentIlsTabuWeight, precision: 6);
        Assert.False(parameters.MoveJevJepaAutoGate);
        Assert.Equal(40, parameters.MoveJevJepaLatentIlsMinStagnation);
        Assert.False(parameters.MoveJevJepaSlotValueHeatEnabled);
        Assert.False(parameters.MoveJevJepaSeriesMemoryEnabled);
        Assert.False(parameters.MoveJevJepaSkipOp11);
        Assert.False(parameters.MoveJevJepaStrictPosTta);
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
            ["MoveLogComputeDelta2"] = "false",
            ["MoveJevJepaEnabled"] = "true",
            ["MoveJevJepaModelFile"] = "/tmp/move-jepa-v2-model.json",
            ["MoveJevJepaMaxCandidates"] = "16",
            ["MoveJevJepaTopK"] = "2",
            ["MoveJevJepaUseDelta12"] = "true",
            ["EvictChainSingleClone"] = "true",
            ["MoveJevJepaPortfolioEnabled"] = "true",
            ["MoveJevJepaPortfolioSeries"] = "10",
            ["MoveJevJepaGlobalTopK"] = "4",
            ["MoveJevJepaCostPenalty"] = "0.55",
            ["MoveJevJepaSkipThreshold"] = "-1.5",
            ["MoveJevJepaAdaptiveTopK"] = "true",
            ["MoveJevJepaMaxGlobalTopK"] = "12",
            ["MoveJevJepaOnlineAdapterEnabled"] = "true",
            ["MoveJevJepaTtaForgetting"] = "0.985",
            ["MoveJevJepaTtaUcbBeta"] = "0.4",
            ["MoveJevJepaTtaReg"] = "5.0",
            ["MoveJevJepaTunnelEnabled"] = "true",
            ["MoveJevJepaTunnelMinStagnation"] = "7",
            ["MoveJevJepaTunnelMaxFollowUps"] = "5",
            ["MoveJevJepaTunnelMinNetPred"] = "0.25",
            ["MoveJevJepaLatentIlsEnabled"] = "true",
            ["MoveJevJepaLatentIlsCandidates"] = "12",
            ["MoveJevJepaLatentIlsEscapeWeight"] = "1.4",
            ["MoveJevJepaLatentIlsUnlockWeight"] = "0.9",
            ["MoveJevJepaLatentIlsTabuWeight"] = "2.1",
            ["MoveJevJepaAutoGate"] = "true",
            ["MoveJevJepaLatentIlsMinStagnation"] = "55",
            ["MoveJevJepaSlotValueHeatEnabled"] = "true",
            ["MoveJevJepaSeriesMemoryEnabled"] = "true",
            ["MoveJevJepaSkipOp11"] = "true",
            ["MoveJevJepaStrictPosTta"] = "true"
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
        Assert.True(parameters.MoveJevJepaEnabled);
        Assert.Equal("/tmp/move-jepa-v2-model.json", parameters.MoveJevJepaModelFile);
        Assert.Equal(16, parameters.MoveJevJepaMaxCandidates);
        Assert.Equal(2, parameters.MoveJevJepaTopK);
        Assert.True(parameters.MoveJevJepaUseDelta12);
        Assert.True(parameters.EvictChainSingleClone);
        Assert.True(parameters.MoveJevJepaPortfolioEnabled);
        Assert.Equal(10, parameters.MoveJevJepaPortfolioSeries);
        Assert.Equal(4, parameters.MoveJevJepaGlobalTopK);
        Assert.Equal(0.55, parameters.MoveJevJepaCostPenalty, precision: 6);
        Assert.Equal(-1.5, parameters.MoveJevJepaSkipThreshold, precision: 6);
        Assert.True(parameters.MoveJevJepaAdaptiveTopK);
        Assert.Equal(12, parameters.MoveJevJepaMaxGlobalTopK);
        Assert.True(parameters.MoveJevJepaOnlineAdapterEnabled);
        Assert.Equal(0.985, parameters.MoveJevJepaTtaForgetting, precision: 6);
        Assert.Equal(0.4, parameters.MoveJevJepaTtaUcbBeta, precision: 6);
        Assert.Equal(5.0, parameters.MoveJevJepaTtaReg, precision: 6);
        Assert.True(parameters.MoveJevJepaTunnelEnabled);
        Assert.Equal(7, parameters.MoveJevJepaTunnelMinStagnation);
        Assert.Equal(5, parameters.MoveJevJepaTunnelMaxFollowUps);
        Assert.Equal(0.25, parameters.MoveJevJepaTunnelMinNetPred, precision: 6);
        Assert.True(parameters.MoveJevJepaLatentIlsEnabled);
        Assert.Equal(12, parameters.MoveJevJepaLatentIlsCandidates);
        Assert.Equal(1.4, parameters.MoveJevJepaLatentIlsEscapeWeight, precision: 6);
        Assert.Equal(0.9, parameters.MoveJevJepaLatentIlsUnlockWeight, precision: 6);
        Assert.Equal(2.1, parameters.MoveJevJepaLatentIlsTabuWeight, precision: 6);
        Assert.True(parameters.MoveJevJepaAutoGate);
        Assert.Equal(55, parameters.MoveJevJepaLatentIlsMinStagnation);
        Assert.True(parameters.MoveJevJepaSlotValueHeatEnabled);
        Assert.True(parameters.MoveJevJepaSeriesMemoryEnabled);
        Assert.True(parameters.MoveJevJepaSkipOp11);
        Assert.True(parameters.MoveJevJepaStrictPosTta);
    }
}
