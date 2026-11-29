using System.Text.Json;

namespace AcaTime.Algorithm.Genetic.Diagnostics;

/// <summary>
/// HGB recovery critic exported from experiments/learned-search
/// (e.g. data/step2_critic_v2_portable.json). Predicts the post-recovery
/// gain of a strategic action from post-perturbation transition features,
/// so the expensive recovery rollout can be spent only on the top-K
/// candidates (Step 2: Post-Perturbation Latent Lookahead Critic).
///
/// prediction = init + sum over boosting trees of the reached leaf value
/// (the exporter stores leaf values already scaled by learning_rate, so
/// the exported test vectors match init + sum(leaf) exactly).
/// Traversal: node 0; while not leaf, go left when
/// x[feature_idx] &lt;= num_threshold else right.
/// </summary>
public sealed class RecoveryCritic
{
    public string[] FeatureKeys = Array.Empty<string>();
    public double Lr;
    public double Init;
    private Tree[] _trees = Array.Empty<Tree>();

    private sealed class Tree
    {
        public double[] Value = Array.Empty<double>();
        public int[] FeatureIdx = Array.Empty<int>();
        public double[] Threshold = Array.Empty<double>();
        public int[] Left = Array.Empty<int>();
        public int[] Right = Array.Empty<int>();
        public bool[] IsLeaf = Array.Empty<bool>();
    }

    public static RecoveryCritic? TryLoad(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;
        var cfg = root.GetProperty("config");
        var critic = new RecoveryCritic
        {
            Lr = cfg.GetProperty("lr").GetDouble(),
            Init = cfg.GetProperty("init").GetDouble(),
            FeatureKeys = root.GetProperty("feature_keys")
                .EnumerateArray()
                .Select(x => x.GetString()!)
                .ToArray(),
        };
        critic._trees = root.GetProperty("trees").EnumerateArray().Select(LoadTree).ToArray();
        return critic;
    }

    // sklearn exports is_leaf as 0/1 numbers; accept both forms.
    private static bool BoolValue(JsonElement x) =>
        x.ValueKind == JsonValueKind.True ||
        (x.ValueKind == JsonValueKind.Number && x.GetDouble() != 0);

    private static Tree LoadTree(JsonElement e) => new()
    {
        Value = e.GetProperty("value").EnumerateArray().Select(x => x.GetDouble()).ToArray(),
        FeatureIdx = e.GetProperty("feature_idx").EnumerateArray().Select(x => x.GetInt32()).ToArray(),
        Threshold = e.GetProperty("num_threshold").EnumerateArray().Select(x => x.GetDouble()).ToArray(),
        Left = e.GetProperty("left").EnumerateArray().Select(x => x.GetInt32()).ToArray(),
        Right = e.GetProperty("right").EnumerateArray().Select(x => x.GetInt32()).ToArray(),
        IsLeaf = e.GetProperty("is_leaf").EnumerateArray().Select(BoolValue).ToArray(),
    };

    /// <summary>Build the model input vector from named features; missing keys default to 0.</summary>
    public double[] Vectorize(IReadOnlyDictionary<string, double> features)
    {
        var x = new double[FeatureKeys.Length];
        for (var i = 0; i < FeatureKeys.Length; i++)
            if (features.TryGetValue(FeatureKeys[i], out var v))
                x[i] = v;
        return x;
    }

    public double Predict(IReadOnlyDictionary<string, double> features) => Predict(Vectorize(features));

    public double Predict(double[] x)
    {
        var sum = Init;
        foreach (var tree in _trees)
        {
            var node = 0;
            while (!tree.IsLeaf[node])
                node = x[tree.FeatureIdx[node]] <= tree.Threshold[node]
                    ? tree.Left[node]
                    : tree.Right[node];
            sum += tree.Value[node];
        }
        return sum;
    }
}
