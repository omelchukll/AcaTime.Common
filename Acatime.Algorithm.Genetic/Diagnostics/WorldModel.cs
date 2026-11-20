using System.Text.Json;

namespace AcaTime.Algorithm.Genetic.Diagnostics;

/// <summary>
/// Tiny temporal world model (JEPA-style transformer encoder + value head)
/// exported from experiments/learned-search/export_world_model.py.
///
/// Input: a K x 6 prefix sequence of the run trajectory, resampled by
/// <see cref="BuildPrefix"/> exactly like train_world_model.resample_seq:
///   [elapsed/T, best/base, score/base, min(stag,200)/200, clipped gain-rate/500, T/3600]
/// Output: predicted normalized residual; predicted final = bestAtT + resid * base.
///
/// Used by the restart-if-bad hook: at RestartProbeMs, if the predicted final
/// is below the exported threshold, the live lineage is abandoned and a fresh
/// one is started with the remaining budget (best-so-far is kept, so the final
/// result is never worse than without the hook).
/// </summary>
public sealed class WorldModel
{
    public int K, D, Layers, Heads, NFeat;
    public double Threshold;
    /// <summary>Per-budget restart thresholds (budget seconds -> q0.35 of predicted finals).</summary>
    public Dictionary<long, double> Thresholds = new();

    private double[][] _projW; private double[] _projB;
    private Layer[] _layers;
    private double[][] _valW1; private double[] _valB1;
    private double[][] _valW2; private double[] _valB2;

    private sealed class Layer
    {
        public double[][] InProjW; public double[] InProjB;
        public double[][] OutW; public double[] OutB;
        public double[] N1W, N1B, N2W, N2B;
        public double[][] L1W; public double[] L1B;
        public double[][] L2W; public double[] L2B;
    }

    public static WorldModel? TryLoad(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;
        var cfg = root.GetProperty("config");
        var m = new WorldModel
        {
            K = cfg.GetProperty("K").GetInt32(),
            D = cfg.GetProperty("d").GetInt32(),
            Layers = cfg.GetProperty("nlayers").GetInt32(),
            Heads = cfg.GetProperty("nheads").GetInt32(),
            NFeat = cfg.GetProperty("nfeat").GetInt32(),
            Threshold = root.GetProperty("threshold").GetDouble(),
        };
        if (root.TryGetProperty("thresholds", out var ths))
            foreach (var p in ths.EnumerateObject())
                m.Thresholds[long.Parse(p.Name)] = p.Value.GetDouble();
        var w = root.GetProperty("weights");
        m._projW = Mat(w.GetProperty("proj_w"));
        m._projB = Vec(w.GetProperty("proj_b"));
        m._layers = new Layer[m.Layers];
        var layers = w.GetProperty("layers");
        for (int i = 0; i < m.Layers; i++)
        {
            var l = layers[i];
            m._layers[i] = new Layer
            {
                InProjW = Mat(l.GetProperty("in_proj_w")),
                InProjB = Vec(l.GetProperty("in_proj_b")),
                OutW = Mat(l.GetProperty("out_w")),
                OutB = Vec(l.GetProperty("out_b")),
                N1W = Vec(l.GetProperty("norm1_w")),
                N1B = Vec(l.GetProperty("norm1_b")),
                L1W = Mat(l.GetProperty("lin1_w")),
                L1B = Vec(l.GetProperty("lin1_b")),
                L2W = Mat(l.GetProperty("lin2_w")),
                L2B = Vec(l.GetProperty("lin2_b")),
                N2W = Vec(l.GetProperty("norm2_w")),
                N2B = Vec(l.GetProperty("norm2_b")),
            };
        }
        m._valW1 = Mat(w.GetProperty("val_lin1_w"));
        m._valB1 = Vec(w.GetProperty("val_lin1_b"));
        m._valW2 = Mat(w.GetProperty("val_lin2_w"));
        m._valB2 = Vec(w.GetProperty("val_lin2_b"));
        return m;
    }

    private static double[][] Mat(JsonElement e)
    {
        var rows = e.EnumerateArray().Select(r => r.EnumerateArray().Select(x => x.GetDouble()).ToArray()).ToArray();
        return rows;
    }

    private static double[] Vec(JsonElement e) => e.EnumerateArray().Select(x => x.GetDouble()).ToArray();

    /// <summary>
    /// Build the K x NFeat prefix sequence from trajectory points, mirroring
    /// train_world_model.resample_seq(rows, 0, probeMs, K, base) with T = totalBudgetMs.
    /// points: (elapsedMs, score, bestScore, stagnation).
    /// </summary>
    public static double[][] BuildPrefix(IReadOnlyList<(long ms, int score, int best, int stag)> points,
        long probeMs, int k, double baseScore, long totalBudgetMs)
    {
        var seg = points.Where(p => p.ms <= probeMs).ToList();
        if (seg.Count == 0)
            seg = points.Take(1).ToList();
        var idx = new int[k];
        for (int i = 0; i < k; i++)
            idx[i] = (int)Math.Round((seg.Count - 1) * (double)i / (k - 1)); // round-half-even like numpy
        double T = Math.Max(1.0, totalBudgetMs);
        var F = new double[k][];
        double prevB = 0, prevT = 0;
        for (int i = 0; i < k; i++)
        {
            var p = seg[idx[i]];
            double rate = 0.0;
            if (i > 0 && p.ms > prevT)
                rate = (p.best - prevB) / ((p.ms - prevT) / 1000.0) / baseScore * 1000.0;
            prevB = p.best; prevT = p.ms;
            F[i] = new double[]
            {
                p.ms / T,
                p.best / baseScore,
                p.score / baseScore,
                Math.Min(p.stag, 200) / 200.0,
                Math.Clamp(rate, -50, 500) / 500.0,
                T / 3600.0,
            };
        }
        return F;
    }

    /// <summary>
    /// Restart threshold for a given total budget: nearest calibrated per-budget
    /// quantile if available, else the global <see cref="Threshold"/>.
    /// </summary>
    public double ThresholdForBudget(long budgetMs)
    {
        if (Thresholds.Count == 0)
            return Threshold;
        var budgetS = budgetMs / 1000.0;
        var bestKey = Thresholds.Keys.OrderBy(k => Math.Abs(k - budgetS)).First();
        return Thresholds[bestKey];
    }

    /// <summary>Predicted final score = bestAtT + value(encode(prefix)) * base.</summary>
    public double PredictFinal(double[][] prefix, double bestAtT, double baseScore)
    {
        var h = Encode(prefix);
        var z = new double[D];
        for (int i = 0; i < K; i++)
            for (int j = 0; j < D; j++)
                z[j] += h[i][j];
        for (int j = 0; j < D; j++)
            z[j] /= K;
        var a1 = Add(MatVec(_valW1, z), _valB1);
        for (int j = 0; j < D; j++) a1[j] = Math.Max(0, a1[j]); // relu
        var resid = MatVec(_valW2, a1)[0] + _valB2[0];
        return bestAtT + resid * baseScore;
    }

    private double[][] Encode(double[][] x)
    {
        int K = x.Length, D = this.D;
        var h = new double[K][];
        for (int i = 0; i < K; i++)
            h[i] = Add(MatVec(_projW, x[i]), _projB);
        foreach (var l in _layers)
        {
            var normed = LayerNorm(h, l.N1W, l.N1B);
            var attn = MultiheadAttention(normed, l);
            for (int i = 0; i < K; i++)
                for (int j = 0; j < D; j++)
                    h[i][j] += attn[i][j];
            normed = LayerNorm(h, l.N2W, l.N2B);
            var ffn = new double[K][];
            for (int i = 0; i < K; i++)
            {
                var l1 = Add(MatVec(l.L1W, normed[i]), l.L1B);
                for (int j = 0; j < l1.Length; j++) l1[j] = Math.Max(0, l1[j]);
                ffn[i] = Add(MatVec(l.L2W, l1), l.L2B);
            }
            for (int i = 0; i < K; i++)
                for (int j = 0; j < D; j++)
                    h[i][j] += ffn[i][j];
        }
        return h;
    }

    private static double[][] LayerNorm(double[][] h, double[] w, double[] b)
    {
        int K = h.Length, D = h[0].Length;
        var o = new double[K][];
        for (int i = 0; i < K; i++)
        {
            double mean = h[i].Average();
            double var = h[i].Select(v => (v - mean) * (v - mean)).Average();
            double inv = 1.0 / Math.Sqrt(var + 1e-5);
            o[i] = new double[D];
            for (int j = 0; j < D; j++)
                o[i][j] = (h[i][j] - mean) * inv * w[j] + b[j];
        }
        return o;
    }

    private double[][] MultiheadAttention(double[][] h, Layer l)
    {
        int K = h.Length, D = this.D, H = Heads, Hd = D / H;
        // qkv projection: in_proj is (3D x D)
        var qkv = new double[K][];
        for (int i = 0; i < K; i++)
            qkv[i] = Add(MatVec(l.InProjW, h[i]), l.InProjB);
        var outH = new double[K][];
        for (int i = 0; i < K; i++) outH[i] = new double[D];
        var scale = 1.0 / Math.Sqrt(Hd);
        for (int head = 0; head < H; head++)
        {
            int off = head * Hd;
            // scores
            var scores = new double[K][];
            for (int i = 0; i < K; i++)
            {
                scores[i] = new double[K];
                for (int j = 0; j < K; j++)
                {
                    double s = 0;
                    for (int d = 0; d < Hd; d++)
                        s += qkv[i][off + d] * qkv[j][D + off + d];
                    scores[i][j] = s * scale;
                }
                // softmax
                double mx = scores[i].Max();
                double sum = 0;
                for (int j = 0; j < K; j++) { scores[i][j] = Math.Exp(scores[i][j] - mx); sum += scores[i][j]; }
                for (int j = 0; j < K; j++) scores[i][j] /= sum;
            }
            for (int i = 0; i < K; i++)
            {
                for (int d = 0; d < Hd; d++)
                {
                    double acc = 0;
                    for (int j = 0; j < K; j++)
                        acc += scores[i][j] * qkv[j][2 * D + off + d];
                    outH[i][off + d] = acc;
                }
            }
        }
        var o = new double[K][];
        for (int i = 0; i < K; i++)
            o[i] = Add(MatVec(l.OutW, outH[i]), l.OutB);
        return o;
    }

    private static double[] MatVec(double[][] w, double[] x)
    {
        var o = new double[w.Length];
        for (int i = 0; i < w.Length; i++)
        {
            double s = 0;
            var row = w[i];
            for (int j = 0; j < row.Length; j++)
                s += row[j] * x[j];
            o[i] = s;
        }
        return o;
    }

    private static double[] Add(double[] a, double[] b)
    {
        var o = new double[a.Length];
        for (int i = 0; i < a.Length; i++) o[i] = a[i] + b[i];
        return o;
    }
}
