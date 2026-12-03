using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace AcaTime.Algorithm.Genetic.Diagnostics;

/// <summary>
/// Thread-local / per-caller scratch buffers so live Stage 4 amortized
/// Move-Jev-JEPA inference runs with zero per-call heap allocations.
/// </summary>
internal sealed class MoveJevJepaScratch
{
    internal readonly float[] PreInv = new float[MoveJevJepaModel.MaxNodes * MoveJevJepaModel.NodeFeatDim];
    internal readonly float[] SameDay = new float[MoveJevJepaModel.MaxNodes * MoveJevJepaModel.MaxNodes];
    internal readonly float[] H = new float[MoveJevJepaModel.MaxNodes * MoveJevJepaModel.DModel];
    internal readonly float[] XNorm = new float[MoveJevJepaModel.MaxNodes * MoveJevJepaModel.DModel];
    internal readonly float[] Q = new float[MoveJevJepaModel.MaxNodes * MoveJevJepaModel.DModel];
    internal readonly float[] K = new float[MoveJevJepaModel.MaxNodes * MoveJevJepaModel.DModel];
    internal readonly float[] V = new float[MoveJevJepaModel.MaxNodes * MoveJevJepaModel.DModel];
    internal readonly float[] Ctx = new float[MoveJevJepaModel.MaxNodes * MoveJevJepaModel.DModel];
    internal readonly float[] Ffn = new float[MoveJevJepaModel.MaxNodes * MoveJevJepaModel.DFf];
    internal readonly float[] ScoresBuf = new float[MoveJevJepaModel.MaxNodes];
    internal readonly float[] HMean = new float[MoveJevJepaModel.DModel];
    internal readonly float[] StateConcat = new float[2 * MoveJevJepaModel.DModel];
    internal readonly float[] ZS = new float[MoveJevJepaModel.DModel];
    internal readonly float[] KPre = new float[MoveJevJepaModel.MaxNodes * MoveJevJepaModel.DModel];
    internal readonly float[] VPre = new float[MoveJevJepaModel.MaxNodes * MoveJevJepaModel.DModel];

    internal float[] ActInv = new float[32 * MoveJevJepaModel.InvActionDim];
    internal float[] MatchDay = new float[32 * MoveJevJepaModel.MaxNodes];
    internal float[] MatchSlot = new float[32 * MoveJevJepaModel.MaxNodes];
    internal readonly float[] AEmb = new float[MoveJevJepaModel.DModel];
    internal readonly float[] QK = new float[MoveJevJepaModel.DModel];
    internal readonly float[] CKPre = new float[MoveJevJepaModel.DModel];
    internal readonly float[] CK = new float[MoveJevJepaModel.DModel];
    internal readonly float[] DynIn = new float[3 * MoveJevJepaModel.DModel];
    internal readonly float[] DynH = new float[64];
    internal readonly float[] DZHat = new float[MoveJevJepaModel.DModel];
    internal readonly float[] ValIn = new float[4 * MoveJevJepaModel.DModel];
    internal readonly float[] Val1 = new float[64];
    internal readonly float[] Val2 = new float[64];
    internal readonly float[] Heads = new float[MoveJevJepaModel.MaxHeadsOut];

    internal void EnsureCandidateCapacity(int kCands)
    {
        var needAct = kCands * MoveJevJepaModel.InvActionDim;
        if (ActInv.Length < needAct)
        {
            var cap = Math.Max(kCands, ActInv.Length / MoveJevJepaModel.InvActionDim * 2);
            ActInv = new float[cap * MoveJevJepaModel.InvActionDim];
            MatchDay = new float[cap * MoveJevJepaModel.MaxNodes];
            MatchSlot = new float[cap * MoveJevJepaModel.MaxNodes];
        }
    }
}

/// <summary>
/// Pure-C# amortized inference engine for Stage 3b Action-Conditioned Local
/// Conflict-Graph Jev-JEPA (`MoveJevJepaNetV2`), exported via
/// `experiments/learned-search/export_move_jepa.py`.
///
/// Symmetry & scale-invariant preprocessing (`dow_norm=0`, pre-move per-group
/// `asinh / S_g` heat scaling, `same_day` / `match_day` / `match_slot` matrices,
/// 3 differential features) matches `train_move_jepa_v2.py` to &lt; 1e-5f.
/// </summary>
public sealed class MoveJevJepaModel
{
    internal const int MaxNodes = 16;
    internal const int NodeFeatDim = 20;
    internal const int RawActionDim = 22;
    internal const int InvActionDim = 25;
    internal const int DModel = 48;
    internal const int NumAttnHeads = 4;
    internal const int DHead = DModel / NumAttnHeads;
    internal const int DFf = 96;
    internal const int NumLayers = 2;
    internal const int NumHeadsOut = 6;
    internal const int MaxHeadsOut = 7;

    private static readonly ConcurrentDictionary<string, MoveJevJepaModel?> ModelCache = new();
    private static readonly float HeadScale = 1f / MathF.Sqrt(DHead);

    // ── Telemetry counters (reset per GA run) ──────────────────────────
    private static readonly object TelemetryLock = new();
    private static long _calls;
    private static long _skipSmall;
    private static long _featTicks;
    private static long _inferTicks;
    private static long _differsFromTierTop1;
    private static long _scoreCount;
    private static double _scoreSum;
    private static double _scoreSqSum;
    private static float _scoreMin = float.PositiveInfinity;
    private static float _scoreMax = float.NegativeInfinity;
    private static double _grpStdSum;
    private static long _grpStdCount;
    private static long _portfolioCalls;
    private static long _skipDeadEnd;
    private static long _tunnelTries;
    private static long _tunnelWins;
    private static long _telemetryGeneration;

    internal static long TelemetryGeneration => Volatile.Read(ref _telemetryGeneration);

    private readonly float _lnEps;
    private readonly float _wRankD1;
    private readonly float _wPredD1;
    private readonly float _wNonNeg;
    private readonly float _wLogPFeas;
    private readonly float _wRankD12;
    private readonly float _wPredD12Sum;
    private readonly int _numHeads;

    internal int NumHeads => _numHeads;
    internal bool HasLearnedCostHead => _numHeads >= MaxHeadsOut;
    internal float WRankD1 => _wRankD1;
    internal float WPredD1 => _wPredD1;
    internal float WNonNeg => _wNonNeg;
    internal float WLogPFeas => _wLogPFeas;
    internal float WRankD12 => _wRankD12;
    internal float WPredD12Sum => _wPredD12Sum;

    // Encoder weights
    private readonly float[] _encInProjW;
    private readonly float[] _encInProjB;
    private readonly float[] _encInLnW;
    private readonly float[] _encInLnB;
    private readonly EncoderBlock[] _blocks;
    private readonly float[] _encFinalLnW;
    private readonly float[] _encFinalLnB;
    private readonly float[] _encStateProjW;
    private readonly float[] _encStateProjB;

    // Predictor weights
    private readonly float[] _predKProjW;
    private readonly float[] _predKProjB;
    private readonly float[] _predVProjW;
    private readonly float[] _predVProjB;
    private readonly float[] _predActProjW;
    private readonly float[] _predActProjB;
    private readonly float[] _predQProjW;
    private readonly float[] _predQProjB;
    private readonly float[] _predOProjW;
    private readonly float[] _predOProjB;
    private readonly float[] _predRelBias; // [NumAttnHeads * 2]
    private readonly float[] _predDyn1W;
    private readonly float[] _predDyn1B;
    private readonly float[] _predDyn2W;
    private readonly float[] _predDyn2B;

    // Value head weights
    private readonly float[] _val1W;
    private readonly float[] _val1B;
    private readonly float[] _val2W;
    private readonly float[] _val2B;
    private readonly float[] _valOutW;
    private readonly float[] _valOutB;

    private sealed class EncoderBlock
    {
        public required float[] Ln1W;
        public required float[] Ln1B;
        public required float[] QProjW;
        public required float[] QProjB;
        public required float[] KProjW;
        public required float[] KProjB;
        public required float[] VProjW;
        public required float[] VProjB;
        public required float[] OutProjW;
        public required float[] OutProjB;
        public required float[] SameDayBias;
        public required float[] Ln2W;
        public required float[] Ln2B;
        public required float[] Ff1W;
        public required float[] Ff1B;
        public required float[] Ff2W;
        public required float[] Ff2B;
    }

    private MoveJevJepaModel(
        int numHeads,
        float lnEps,
        float wRankD1, float wPredD1, float wNonNeg, float wLogPFeas, float wRankD12, float wPredD12Sum,
        float[] encInProjW, float[] encInProjB, float[] encInLnW, float[] encInLnB,
        EncoderBlock[] blocks,
        float[] encFinalLnW, float[] encFinalLnB, float[] encStateProjW, float[] encStateProjB,
        float[] predKProjW, float[] predKProjB, float[] predVProjW, float[] predVProjB,
        float[] predActProjW, float[] predActProjB, float[] predQProjW, float[] predQProjB,
        float[] predOProjW, float[] predOProjB, float[] predRelBias,
        float[] predDyn1W, float[] predDyn1B, float[] predDyn2W, float[] predDyn2B,
        float[] val1W, float[] val1B, float[] val2W, float[] val2B, float[] valOutW, float[] valOutB)
    {
        _numHeads = numHeads;
        _lnEps = lnEps;
        _wRankD1 = wRankD1;
        _wPredD1 = wPredD1;
        _wNonNeg = wNonNeg;
        _wLogPFeas = wLogPFeas;
        _wRankD12 = wRankD12;
        _wPredD12Sum = wPredD12Sum;
        _encInProjW = encInProjW;
        _encInProjB = encInProjB;
        _encInLnW = encInLnW;
        _encInLnB = encInLnB;
        _blocks = blocks;
        _encFinalLnW = encFinalLnW;
        _encFinalLnB = encFinalLnB;
        _encStateProjW = encStateProjW;
        _encStateProjB = encStateProjB;
        _predKProjW = predKProjW;
        _predKProjB = predKProjB;
        _predVProjW = predVProjW;
        _predVProjB = predVProjB;
        _predActProjW = predActProjW;
        _predActProjB = predActProjB;
        _predQProjW = predQProjW;
        _predQProjB = predQProjB;
        _predOProjW = predOProjW;
        _predOProjB = predOProjB;
        _predRelBias = predRelBias;
        _predDyn1W = predDyn1W;
        _predDyn1B = predDyn1B;
        _predDyn2W = predDyn2W;
        _predDyn2B = predDyn2B;
        _val1W = val1W;
        _val1B = val1B;
        _val2W = val2W;
        _val2B = val2B;
        _valOutW = valOutW;
        _valOutB = valOutB;
    }

    public static MoveJevJepaModel? TryLoad(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        var fullPath = Path.GetFullPath(path);
        return ModelCache.GetOrAdd(fullPath, static p => LoadInternal(p));
    }

    private static MoveJevJepaModel? LoadInternal(string path)
    {
        if (!File.Exists(path))
            return null;
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;
        var schema = root.GetProperty("schema_version").GetString();
        int numHeads;
        if (schema == "move-jepa-v2")
            numHeads = NumHeadsOut;
        else if (schema == "move-jepa-v3")
            numHeads = MaxHeadsOut;
        else
            return null;

        var cfg = root.GetProperty("config");
        var lnEps = cfg.TryGetProperty("ln_eps", out var epsEl) ? (float)epsEl.GetDouble() : 1e-5f;

        var pw = root.GetProperty("policy_weights");
        var wRankD1 = (float)pw.GetProperty("rank_d1").GetDouble();
        var wPredD1 = (float)pw.GetProperty("pred_d1").GetDouble();
        var wNonNeg = (float)pw.GetProperty("nonneg").GetDouble();
        var wLogPFeas = (float)pw.GetProperty("log_p_feas").GetDouble();
        var wRankD12 = (float)pw.GetProperty("rank_d12").GetDouble();
        var wPredD12Sum = (float)pw.GetProperty("pred_d12_sum").GetDouble();

        var weights = root.GetProperty("weights");
        var enc = weights.GetProperty("encoder");
        var (encInProjW, encInProjB) = ReadLinear(enc.GetProperty("in_proj"), DModel, NodeFeatDim);
        var (encInLnW, encInLnB) = ReadLayerNorm(enc.GetProperty("in_ln"), DModel);

        var blocksEl = enc.GetProperty("blocks");
        var blocks = new EncoderBlock[NumLayers];
        for (var i = 0; i < NumLayers; i++)
        {
            var b = blocksEl[i];
            var (ln1W, ln1B) = ReadLayerNorm(b.GetProperty("ln1"), DModel);
            var (qW, qB) = ReadLinear(b.GetProperty("q_proj"), DModel, DModel);
            var (kW, kB) = ReadLinear(b.GetProperty("k_proj"), DModel, DModel);
            var (vW, vB) = ReadLinear(b.GetProperty("v_proj"), DModel, DModel);
            var (oW, oB) = ReadLinear(b.GetProperty("out_proj"), DModel, DModel);
            var sdBias = ReadVec(b.GetProperty("same_day_bias"), NumAttnHeads);
            var (ln2W, ln2B) = ReadLayerNorm(b.GetProperty("ln2"), DModel);
            var (f1W, f1B) = ReadLinear(b.GetProperty("ff1"), DFf, DModel);
            var (f2W, f2B) = ReadLinear(b.GetProperty("ff2"), DModel, DFf);
            blocks[i] = new EncoderBlock
            {
                Ln1W = ln1W, Ln1B = ln1B,
                QProjW = qW, QProjB = qB,
                KProjW = kW, KProjB = kB,
                VProjW = vW, VProjB = vB,
                OutProjW = oW, OutProjB = oB,
                SameDayBias = sdBias,
                Ln2W = ln2W, Ln2B = ln2B,
                Ff1W = f1W, Ff1B = f1B,
                Ff2W = f2W, Ff2B = f2B,
            };
        }

        var (encFinalLnW, encFinalLnB) = ReadLayerNorm(enc.GetProperty("final_ln"), DModel);
        var (encStateProjW, encStateProjB) = ReadLinear(enc.GetProperty("state_proj"), DModel, 2 * DModel);

        var pred = weights.GetProperty("predictor");
        var (pkW, pkB) = ReadLinear(pred.GetProperty("k_proj"), DModel, DModel);
        var (pvW, pvB) = ReadLinear(pred.GetProperty("v_proj"), DModel, DModel);
        var (paW, paB) = ReadLinear(pred.GetProperty("act_proj"), DModel, InvActionDim);
        var (pqW, pqB) = ReadLinear(pred.GetProperty("q_proj"), DModel, 2 * DModel);
        var (poW, poB) = ReadLinear(pred.GetProperty("o_proj"), DModel, DModel);
        var relBias = ReadFlatMat(pred.GetProperty("rel_bias"), NumAttnHeads, 2);
        var (pd1W, pd1B) = ReadLinear(pred.GetProperty("dyn_fc1"), 64, 3 * DModel);
        var (pd2W, pd2B) = ReadLinear(pred.GetProperty("dyn_fc2"), DModel, 64);

        var val = weights.GetProperty("value");
        var (v1W, v1B) = ReadLinear(val.GetProperty("fc1"), 64, 4 * DModel);
        var (v2W, v2B) = ReadLinear(val.GetProperty("fc2"), 64, 64);
        var (voW, voB) = ReadLinear(val.GetProperty("out"), numHeads, 64);

        return new MoveJevJepaModel(
            numHeads,
            lnEps,
            wRankD1, wPredD1, wNonNeg, wLogPFeas, wRankD12, wPredD12Sum,
            encInProjW, encInProjB, encInLnW, encInLnB,
            blocks,
            encFinalLnW, encFinalLnB, encStateProjW, encStateProjB,
            pkW, pkB, pvW, pvB, paW, paB, pqW, pqB, poW, poB, relBias,
            pd1W, pd1B, pd2W, pd2B,
            v1W, v1B, v2W, v2B, voW, voB);
    }

    private static (float[] W, float[] B) ReadLinear(JsonElement el, int outDim, int inDim)
    {
        var w = ReadFlatMat(el.GetProperty("w"), outDim, inDim);
        var b = ReadVec(el.GetProperty("b"), outDim);
        return (w, b);
    }

    private static (float[] W, float[] B) ReadLayerNorm(JsonElement el, int dim) =>
        (ReadVec(el.GetProperty("w"), dim), ReadVec(el.GetProperty("b"), dim));

    private static float[] ReadVec(JsonElement el, int expectedLen)
    {
        var arr = new float[expectedLen];
        var i = 0;
        foreach (var v in el.EnumerateArray())
        {
            if (i >= expectedLen) throw new InvalidDataException($"Vector length exceeds {expectedLen}");
            arr[i++] = (float)v.GetDouble();
        }
        if (i != expectedLen) throw new InvalidDataException($"Expected vector len {expectedLen}, got {i}");
        return arr;
    }

    private static float[] ReadFlatMat(JsonElement el, int rows, int cols)
    {
        var flat = new float[rows * cols];
        var r = 0;
        foreach (var rowEl in el.EnumerateArray())
        {
            if (r >= rows) throw new InvalidDataException($"Matrix rows exceed {rows}");
            var c = 0;
            foreach (var v in rowEl.EnumerateArray())
            {
                if (c >= cols) throw new InvalidDataException($"Matrix cols exceed {cols}");
                flat[r * cols + c] = (float)v.GetDouble();
                c++;
            }
            if (c != cols) throw new InvalidDataException($"Expected {cols} cols in row {r}, got {c}");
            r++;
        }
        if (r != rows) throw new InvalidDataException($"Expected {rows} rows, got {r}");
        return flat;
    }

    // ── Amortized Live Inference ───────────────────────────────────────

    internal void ScoreCandidates(
        float[][] preNodesRaw,
        float[][] actionsRaw,
        MoveJevJepaScratch scratch,
        bool useDelta12,
        Span<float> outScores)
    {
        ScoreCandidatesCore(
            preNodesRaw, actionsRaw, scratch,
            outZS: Span<float>.Empty,
            outDZHatFlat: Span<float>.Empty,
            outHeads: Span<float>.Empty,
            outScoresD1: useDelta12 ? Span<float>.Empty : outScores,
            outScoresD12: useDelta12 ? outScores : Span<float>.Empty,
            outSG: out _);
    }

    internal void ScoreCandidatesDetailed(
        float[][] preNodesRaw,
        float[][] actionsRaw,
        MoveJevJepaScratch scratch,
        Span<float> outZS,
        Span<float> outHeadsFlat,
        Span<float> outScoresD1,
        Span<float> outScoresD12)
    {
        ScoreCandidatesCore(
            preNodesRaw, actionsRaw, scratch,
            outZS: outZS,
            outDZHatFlat: Span<float>.Empty,
            outHeads: outHeadsFlat,
            outScoresD1: outScoresD1,
            outScoresD12: outScoresD12,
            outSG: out _);
    }

    internal void ScoreCandidatesWithLatents(
        float[][] preNodesRaw,
        float[][] actionsRaw,
        MoveJevJepaScratch scratch,
        Span<float> outZS,
        Span<float> outDZHatFlat,
        Span<float> outHeadsFlat,
        out float outSG)
    {
        ScoreCandidatesCore(
            preNodesRaw, actionsRaw, scratch,
            outZS: outZS,
            outDZHatFlat: outDZHatFlat,
            outHeads: outHeadsFlat,
            outScoresD1: Span<float>.Empty,
            outScoresD12: Span<float>.Empty,
            outSG: out outSG);
    }

    internal static float ComputeBlockerCostProxy(int tier, int blockerCount)
    {
        if (blockerCount <= 0)
            return 0f;
        if (tier == 0)
            return 0.25f;
        if (tier == 2)
            return 1.0f;
        return 1.5f + 0.5f * Math.Max(0, blockerCount - 2);
    }

    internal static float ComputeCostNormalizedAcquisition(float value, float costProxy, float lambdaCost)
    {
        if (lambdaCost <= 0f || costProxy <= 0f)
            return value;
        var d = 1f + lambdaCost * costProxy;
        var penalty = 0.25f * lambdaCost * costProxy;
        return value >= 0f ? (value / d) - penalty : (value * d) - penalty;
    }

    internal float ComputeCrossSeriesBaseScore(
        ReadOnlySpan<float> heads,
        float meanGroupRank,
        float sG,
        bool useDelta12)
    {
        var pFeas = 1f / (1f + MathF.Exp(-Math.Clamp(heads[4], -20f, 20f)));
        var logPFeas = MathF.Log(Math.Clamp(pFeas, 1e-4f, 1f));
        var heatTerm = 0.25f * MathF.Log(1f + MathF.Max(0f, sG));
        if (!useDelta12)
        {
            return _wRankD1 * (heads[0] - meanGroupRank)
                 + _wPredD1 * heads[2]
                 + _wNonNeg * heads[5]
                 + _wLogPFeas * logPFeas
                 + heatTerm;
        }
        return _wRankD12 * (heads[1] - meanGroupRank)
             + _wPredD12Sum * (heads[2] + heads[3])
             + _wLogPFeas * logPFeas
             + heatTerm;
    }

    internal float ComputeTunnelScore(ReadOnlySpan<float> heads, float meanGroupRank12)
    {
        var pFeas = 1f / (1f + MathF.Exp(-Math.Clamp(heads[4], -20f, 20f)));
        var logPFeas = MathF.Log(Math.Clamp(pFeas, 1e-4f, 1f));
        return _wRankD12 * (heads[1] - meanGroupRank12)
             + _wPredD12Sum * (heads[2] + heads[3])
             + _wLogPFeas * logPFeas
             - 0.5f * MathF.Max(0f, -heads[2]);
    }

    internal static float ComputeLatentKickScore(
        float escapeNorm,
        float predD1Norm,
        float predD2Norm,
        float centeredRank12,
        float logPFeas,
        float budgetNorm,
        float maxTabuCos,
        float alphaEscape,
        float betaUnlock,
        float etaTabu)
    {
        var vUnlock = predD2Norm + 0.5f * centeredRank12 + 1.5f * logPFeas;
        var cliff = MathF.Max(0f, -predD1Norm - budgetNorm);
        var tabuPenalty = MathF.Max(0f, maxTabuCos);
        return alphaEscape * escapeNorm + betaUnlock * vUnlock - 2.0f * cliff - etaTabu * tabuPenalty;
    }

    internal static float ComputeL2Norm(ReadOnlySpan<float> v) =>
        MathF.Sqrt(MathF.Max(0f, Dot(v, v)));

    private void ScoreCandidatesCore(
        float[][] preNodesRaw,
        float[][] actionsRaw,
        MoveJevJepaScratch scratch,
        Span<float> outZS,
        Span<float> outDZHatFlat,
        Span<float> outHeads,
        Span<float> outScoresD1,
        Span<float> outScoresD12,
        out float outSG)
    {
        var m = preNodesRaw.Length;
        var kCands = actionsRaw.Length;
        if (m < 1 || m > MaxNodes)
            throw new ArgumentOutOfRangeException(nameof(preNodesRaw), $"Expected 1..{MaxNodes} nodes, got {m}");
        if (kCands < 1)
            throw new ArgumentOutOfRangeException(nameof(actionsRaw), "Expected at least 1 candidate");

        scratch.EnsureCandidateCapacity(kCands);

        // 1. Relational matrices + S_6 day invariance + dimensionless heat / S_g
        var preInv = scratch.PreInv;
        var sameDay = scratch.SameDay;
        var actInv = scratch.ActInv;
        var matchDay = scratch.MatchDay;
        var matchSlot = scratch.MatchSlot;

        for (var i = 0; i < m; i++)
        {
            var srcI = preNodesRaw[i];
            var dowI = srcI[5];
            for (var j = 0; j < m; j++)
            {
                sameDay[i * m + j] = MathF.Abs(dowI - preNodesRaw[j][5]) < 1e-3f ? 1f : 0f;
            }
        }

        var sG = 0.5f;
        for (var i = 0; i < m; i++)
        {
            var src = preNodesRaw[i];
            var baseOff = i * NodeFeatDim;
            src.AsSpan(0, NodeFeatDim).CopyTo(preInv.AsSpan(baseOff, NodeFeatDim));
            preInv[baseOff + 5] = 0f; // S_6 invariance: zero dow_norm

            var h16 = MathF.Asinh(src[16]);
            var h17 = MathF.Asinh(src[17]);
            var h18 = MathF.Asinh(src[18]);
            var h19 = MathF.Asinh(src[19]);
            preInv[baseOff + 16] = h16;
            preInv[baseOff + 17] = h17;
            preInv[baseOff + 18] = h18;
            preInv[baseOff + 19] = h19;

            sG = MathF.Max(sG, MathF.Abs(h16));
            sG = MathF.Max(sG, MathF.Abs(h17));
            sG = MathF.Max(sG, MathF.Abs(h18));
            sG = MathF.Max(sG, MathF.Abs(h19));
        }

        for (var k = 0; k < kCands; k++)
        {
            var aSrc = actionsRaw[k];
            var aDow = aSrc[0];
            var aPair = aSrc[1];
            var kmOff = k * m;
            for (var j = 0; j < m; j++)
            {
                var md = MathF.Abs(aDow - preNodesRaw[j][5]) < 1e-3f ? 1f : 0f;
                matchDay[kmOff + j] = md;
                matchSlot[kmOff + j] = (md > 0.5f && MathF.Abs(aPair - preNodesRaw[j][6]) < 1e-3f) ? 1f : 0f;
            }

            var aOff = k * InvActionDim;
            aSrc.AsSpan(0, RawActionDim).CopyTo(actInv.AsSpan(aOff, RawActionDim));
            actInv[aOff + 0] = 0f; // S_6 invariance: zero dest_dow_norm

            var ah9 = MathF.Asinh(aSrc[9]);
            var ah16 = MathF.Asinh(aSrc[16]);
            var ah17 = MathF.Asinh(aSrc[17]);
            actInv[aOff + 9] = ah9;
            actInv[aOff + 16] = ah16;
            actInv[aOff + 17] = ah17;

            sG = MathF.Max(sG, MathF.Abs(ah9));
            sG = MathF.Max(sG, MathF.Abs(ah16));
            sG = MathF.Max(sG, MathF.Abs(ah17));
        }

        outSG = sG;
        var invSG = 1f / sG;
        for (var i = 0; i < m; i++)
        {
            var baseOff = i * NodeFeatDim;
            preInv[baseOff + 16] *= invSG;
            preInv[baseOff + 17] *= invSG;
            preInv[baseOff + 18] *= invSG;
            preInv[baseOff + 19] *= invSG;
        }

        var pre0H16 = preInv[16];
        var pre0H18 = preInv[18];
        for (var k = 0; k < kCands; k++)
        {
            var aOff = k * InvActionDim;
            actInv[aOff + 9] *= invSG;
            actInv[aOff + 16] *= invSG;
            actInv[aOff + 17] *= invSG;
            actInv[aOff + 22] = actInv[aOff + 17] - pre0H18;
            actInv[aOff + 23] = actInv[aOff + 16] - pre0H16;
            actInv[aOff + 24] = actInv[aOff + 11] - actInv[aOff + 18];
        }

        // 2. ContextEncoderV2 ONCE over M local nodes
        var h = scratch.H;
        var xNorm = scratch.XNorm;
        var q = scratch.Q;
        var kBuf = scratch.K;
        var vBuf = scratch.V;
        var ctx = scratch.Ctx;
        var ffn = scratch.Ffn;
        var scoresBuf = scratch.ScoresBuf;

        for (var i = 0; i < m; i++)
        {
            var hSpan = h.AsSpan(i * DModel, DModel);
            var tmpSpan = xNorm.AsSpan(i * DModel, DModel);
            Linear(preInv.AsSpan(i * NodeFeatDim, NodeFeatDim), _encInProjW, _encInProjB, tmpSpan, NodeFeatDim, DModel);
            LayerNorm(tmpSpan, _encInLnW, _encInLnB, hSpan, DModel, _lnEps);
        }

        for (var b = 0; b < NumLayers; b++)
        {
            var blk = _blocks[b];
            for (var i = 0; i < m; i++)
            {
                var iOff = i * DModel;
                var xn = xNorm.AsSpan(iOff, DModel);
                LayerNorm(h.AsSpan(iOff, DModel), blk.Ln1W, blk.Ln1B, xn, DModel, _lnEps);
                Linear(xn, blk.QProjW, blk.QProjB, q.AsSpan(iOff, DModel), DModel, DModel);
                Linear(xn, blk.KProjW, blk.KProjB, kBuf.AsSpan(iOff, DModel), DModel, DModel);
                Linear(xn, blk.VProjW, blk.VProjB, vBuf.AsSpan(iOff, DModel), DModel, DModel);
            }

            for (var i = 0; i < m; i++)
            {
                var iOff = i * DModel;
                var ctxSpan = ctx.AsSpan(iOff, DModel);
                ctxSpan.Clear();

                for (var hd = 0; hd < NumAttnHeads; hd++)
                {
                    var hdOff = hd * DHead;
                    var sdBias = blk.SameDayBias[hd];
                    var qHead = q.AsSpan(iOff + hdOff, DHead);
                    var maxS = float.NegativeInfinity;
                    var imOff = i * m;

                    for (var j = 0; j < m; j++)
                    {
                        var dot = Dot(qHead, kBuf.AsSpan(j * DModel + hdOff, DHead));
                        var s = dot * HeadScale + sdBias * sameDay[imOff + j];
                        scoresBuf[j] = s;
                        if (s > maxS) maxS = s;
                    }

                    var sumExp = 0f;
                    for (var j = 0; j < m; j++)
                    {
                        var e = MathF.Exp(scoresBuf[j] - maxS);
                        scoresBuf[j] = e;
                        sumExp += e;
                    }
                    var invSum = 1f / sumExp;
                    var ctxHead = ctxSpan.Slice(hdOff, DHead);
                    for (var j = 0; j < m; j++)
                    {
                        var w = scoresBuf[j] * invSum;
                        AddScaled(ctxHead, vBuf.AsSpan(j * DModel + hdOff, DHead), w);
                    }
                }

                // Residual 1: H[i] += OutProj(ctx[i])
                var projOut = xNorm.AsSpan(iOff, DModel);
                Linear(ctxSpan, blk.OutProjW, blk.OutProjB, projOut, DModel, DModel);
                var hSpan = h.AsSpan(iOff, DModel);
                AddInPlace(hSpan, projOut);

                // FFN + Residual 2
                var xn2 = ctxSpan;
                LayerNorm(hSpan, blk.Ln2W, blk.Ln2B, xn2, DModel, _lnEps);
                var ff1Span = ffn.AsSpan(i * DFf, DFf);
                LinearReLU(xn2, blk.Ff1W, blk.Ff1B, ff1Span, DModel, DFf);
                Linear(ff1Span, blk.Ff2W, blk.Ff2B, projOut, DFf, DModel);
                AddInPlace(hSpan, projOut);
            }
        }

        // Final LayerNorm & mean pool + state_proj
        var hMean = scratch.HMean;
        hMean.AsSpan().Clear();
        for (var i = 0; i < m; i++)
        {
            var iOff = i * DModel;
            var dst = xNorm.AsSpan(iOff, DModel);
            LayerNorm(h.AsSpan(iOff, DModel), _encFinalLnW, _encFinalLnB, dst, DModel, _lnEps);
            AddInPlace(hMean, dst);
        }
        // Copy normalized H back into h[0..m*DModel) and normalize HMean
        xNorm.AsSpan(0, m * DModel).CopyTo(h);
        var invM = 1f / m;
        for (var d = 0; d < DModel; d++)
            hMean[d] *= invM;

        var stateConcat = scratch.StateConcat;
        h.AsSpan(0, DModel).CopyTo(stateConcat.AsSpan(0, DModel));
        hMean.AsSpan(0, DModel).CopyTo(stateConcat.AsSpan(DModel, DModel));
        var zS = scratch.ZS;
        Linear(stateConcat, _encStateProjW, _encStateProjB, zS, 2 * DModel, DModel);
        if (!outZS.IsEmpty)
            zS.AsSpan().CopyTo(outZS);

        // 3. Precompute K_pre, V_pre ONCE over M nodes
        var kPre = scratch.KPre;
        var vPre = scratch.VPre;
        for (var j = 0; j < m; j++)
        {
            var jOff = j * DModel;
            var hNode = h.AsSpan(jOff, DModel);
            Linear(hNode, _predKProjW, _predKProjB, kPre.AsSpan(jOff, DModel), DModel, DModel);
            Linear(hNode, _predVProjW, _predVProjB, vPre.AsSpan(jOff, DModel), DModel, DModel);
        }

        // 4. Score K candidates with amortized predictor + value heads
        var aEmb = scratch.AEmb;
        var qK = scratch.QK;
        var cKPre = scratch.CKPre;
        var cK = scratch.CK;
        var dynIn = scratch.DynIn;
        var dynH = scratch.DynH;
        var dzHat = scratch.DZHat;
        var valIn = scratch.ValIn;
        var val1 = scratch.Val1;
        var val2 = scratch.Val2;
        var heads = scratch.Heads;

        zS.AsSpan().CopyTo(stateConcat.AsSpan(0, DModel));
        zS.AsSpan().CopyTo(dynIn.AsSpan(0, DModel));
        zS.AsSpan().CopyTo(valIn.AsSpan(0, DModel));

        for (var k = 0; k < kCands; k++)
        {
            LinearReLU(actInv.AsSpan(k * InvActionDim, InvActionDim), _predActProjW, _predActProjB, aEmb, InvActionDim, DModel);

            aEmb.AsSpan().CopyTo(stateConcat.AsSpan(DModel, DModel));
            Linear(stateConcat, _predQProjW, _predQProjB, qK, 2 * DModel, DModel);

            cKPre.AsSpan().Clear();
            var kmOff = k * m;
            for (var hd = 0; hd < NumAttnHeads; hd++)
            {
                var hdOff = hd * DHead;
                var rbDay = _predRelBias[hd * 2 + 0];
                var rbSlot = _predRelBias[hd * 2 + 1];
                var qHead = qK.AsSpan(hdOff, DHead);
                var maxS = float.NegativeInfinity;

                for (var j = 0; j < m; j++)
                {
                    var dot = Dot(qHead, kPre.AsSpan(j * DModel + hdOff, DHead));
                    var s = dot * HeadScale + rbDay * matchDay[kmOff + j] + rbSlot * matchSlot[kmOff + j];
                    scoresBuf[j] = s;
                    if (s > maxS) maxS = s;
                }

                var sumExp = 0f;
                for (var j = 0; j < m; j++)
                {
                    var e = MathF.Exp(scoresBuf[j] - maxS);
                    scoresBuf[j] = e;
                    sumExp += e;
                }
                var invSum = 1f / sumExp;
                var cHead = cKPre.AsSpan(hdOff, DHead);
                for (var j = 0; j < m; j++)
                {
                    AddScaled(cHead, vPre.AsSpan(j * DModel + hdOff, DHead), scoresBuf[j] * invSum);
                }
            }

            Linear(cKPre, _predOProjW, _predOProjB, cK, DModel, DModel);

            cK.AsSpan().CopyTo(dynIn.AsSpan(DModel, DModel));
            aEmb.AsSpan().CopyTo(dynIn.AsSpan(2 * DModel, DModel));
            LinearReLU(dynIn, _predDyn1W, _predDyn1B, dynH, 3 * DModel, 64);
            Linear(dynH, _predDyn2W, _predDyn2B, dzHat, 64, DModel);
            if (!outDZHatFlat.IsEmpty)
                dzHat.AsSpan().CopyTo(outDZHatFlat.Slice(k * DModel, DModel));

            dzHat.AsSpan().CopyTo(valIn.AsSpan(DModel, DModel));
            cK.AsSpan().CopyTo(valIn.AsSpan(2 * DModel, DModel));
            aEmb.AsSpan().CopyTo(valIn.AsSpan(3 * DModel, DModel));
            LinearReLU(valIn, _val1W, _val1B, val1, 4 * DModel, 64);
            LinearReLU(val1, _val2W, _val2B, val2, 64, 64);
            Linear(val2, _valOutW, _valOutB, heads.AsSpan(0, _numHeads), 64, _numHeads);

            if (!outHeads.IsEmpty)
                heads.AsSpan(0, _numHeads).CopyTo(outHeads.Slice(k * _numHeads, _numHeads));

            var pFeas = 1f / (1f + MathF.Exp(-Math.Clamp(heads[4], -20f, 20f)));
            var logPFeas = MathF.Log(Math.Clamp(pFeas, 1e-4f, 1f));

            if (!outScoresD1.IsEmpty)
            {
                outScoresD1[k] = _wRankD1 * heads[0]
                               + _wPredD1 * heads[2]
                               + _wNonNeg * heads[5]
                               + _wLogPFeas * logPFeas;
            }
            if (!outScoresD12.IsEmpty)
            {
                outScoresD12[k] = _wRankD12 * heads[1]
                                + _wPredD12Sum * (heads[2] + heads[3])
                                + _wLogPFeas * logPFeas;
            }
        }
    }

    // ── Telemetry ──────────────────────────────────────────────────────

    internal static void ResetTelemetry()
    {
        lock (TelemetryLock)
        {
            _calls = 0;
            _skipSmall = 0;
            _featTicks = 0;
            _inferTicks = 0;
            _differsFromTierTop1 = 0;
            _scoreCount = 0;
            _scoreSum = 0;
            _scoreSqSum = 0;
            _scoreMin = float.PositiveInfinity;
            _scoreMax = float.NegativeInfinity;
            _grpStdSum = 0;
            _grpStdCount = 0;
            _portfolioCalls = 0;
            _skipDeadEnd = 0;
            _tunnelTries = 0;
            _tunnelWins = 0;
            Interlocked.Increment(ref _telemetryGeneration);
        }
    }

    internal static void RecordTunnelAttempt(bool won)
    {
        lock (TelemetryLock)
        {
            _tunnelTries++;
            if (won)
                _tunnelWins++;
        }
    }

    internal static void RecordSkipSmall()
    {
        Interlocked.Increment(ref _skipSmall);
    }

    internal static void RecordInvocation(
        long featTicks,
        long inferTicks,
        ReadOnlySpan<float> scores,
        int bestCandIdx)
    {
        RecordInvocationCore(
            featTicks,
            inferTicks,
            scores,
            nonDefaultPick: bestCandIdx != 0,
            isPortfolio: false,
            skippedDeadEnd: false);
    }

    internal static void RecordPortfolioInvocation(
        long featTicks,
        long inferTicks,
        ReadOnlySpan<float> scores,
        bool bestIsNonTier01,
        bool skippedDeadEnd)
    {
        RecordInvocationCore(
            featTicks,
            inferTicks,
            scores,
            nonDefaultPick: bestIsNonTier01,
            isPortfolio: true,
            skippedDeadEnd: skippedDeadEnd);
    }

    private static void RecordInvocationCore(
        long featTicks,
        long inferTicks,
        ReadOnlySpan<float> scores,
        bool nonDefaultPick,
        bool isPortfolio,
        bool skippedDeadEnd)
    {
        var count = scores.Length;
        double sum = 0, sq = 0;
        var min = float.PositiveInfinity;
        var max = float.NegativeInfinity;
        for (var i = 0; i < count; i++)
        {
            var v = scores[i];
            sum += v;
            sq += (double)v * v;
            if (v < min) min = v;
            if (v > max) max = v;
        }
        var mean = count > 0 ? sum / count : 0.0;
        var grpVar = count > 0 ? Math.Max(0.0, sq / count - mean * mean) : 0.0;
        var grpStd = Math.Sqrt(grpVar);

        lock (TelemetryLock)
        {
            _calls++;
            _featTicks += featTicks;
            _inferTicks += inferTicks;
            if (nonDefaultPick)
                _differsFromTierTop1++;
            _scoreCount += count;
            _scoreSum += sum;
            _scoreSqSum += sq;
            if (min < _scoreMin) _scoreMin = min;
            if (max > _scoreMax) _scoreMax = max;
            _grpStdSum += grpStd;
            _grpStdCount++;
            if (isPortfolio)
                _portfolioCalls++;
            if (skippedDeadEnd)
                _skipDeadEnd++;
        }
    }

    internal static string TelemetrySummary()
    {
        lock (TelemetryLock)
        {
            var tickScale = 1000.0 / Stopwatch.Frequency;
            var featMs = _featTicks * tickScale;
            var inferMs = _inferTicks * tickScale;
            var usPerCall = _calls > 0 ? inferMs * 1000.0 / _calls : 0.0;
            var mean = _scoreCount > 0 ? _scoreSum / _scoreCount : 0.0;
            var varG = _scoreCount > 0 ? Math.Max(0.0, _scoreSqSum / _scoreCount - mean * mean) : 0.0;
            var predStd = Math.Sqrt(varG);
            var grpStd = _grpStdCount > 0 ? _grpStdSum / _grpStdCount : 0.0;
            var diffPct = _calls > 0 ? 100.0 * _differsFromTierTop1 / _calls : 0.0;
            var minStr = _scoreCount > 0 ? _scoreMin.ToString("F3", CultureInfo.InvariantCulture) : "n/a";
            var maxStr = _scoreCount > 0 ? _scoreMax.ToString("F3", CultureInfo.InvariantCulture) : "n/a";
            var portSuffix = _portfolioCalls > 0 || _skipDeadEnd > 0
                ? string.Create(CultureInfo.InvariantCulture, $" port_calls={_portfolioCalls} skip_deadend={_skipDeadEnd}")
                : "";
            var tunnelSuffix = _tunnelTries > 0
                ? string.Create(CultureInfo.InvariantCulture, $" tunnel={_tunnelWins}/{_tunnelTries}")
                : "";
            return string.Create(
                CultureInfo.InvariantCulture,
                $"calls={_calls} skip={_skipSmall} feat_ms={featMs:F1} infer_ms={inferMs:F1} " +
                $"us_per_call={usPerCall:F1} pred_mean={mean:F3} pred_std={predStd:F3} " +
                $"grp_std={grpStd:F3} range=[{minStr},{maxStr}] diff_tier_top1={diffPct:F1}%{portSuffix}{tunnelSuffix}");
        }
    }

    // ── Tensor Primitives ──────────────────────────────────────────────

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float DotFast(ref float rA, ref float rB, int len)
    {
        var i = 0;
        if (Vector.IsHardwareAccelerated && len >= Vector<float>.Count)
        {
            var stride = Vector<float>.Count;
            var vSum0 = Vector<float>.Zero;
            var stride2 = stride * 2;
            if (len >= stride2)
            {
                var vSum1 = Vector<float>.Zero;
                var limit2 = len - stride2;
                for (; i <= limit2; i += stride2)
                {
                    vSum0 += Vector.LoadUnsafe(ref Unsafe.Add(ref rA, i)) * Vector.LoadUnsafe(ref Unsafe.Add(ref rB, i));
                    vSum1 += Vector.LoadUnsafe(ref Unsafe.Add(ref rA, i + stride)) * Vector.LoadUnsafe(ref Unsafe.Add(ref rB, i + stride));
                }
                vSum0 += vSum1;
            }
            var limit = len - stride;
            for (; i <= limit; i += stride)
                vSum0 += Vector.LoadUnsafe(ref Unsafe.Add(ref rA, i)) * Vector.LoadUnsafe(ref Unsafe.Add(ref rB, i));
            var sum = Vector.Sum(vSum0);
            for (; i < len; i++)
                sum += Unsafe.Add(ref rA, i) * Unsafe.Add(ref rB, i);
            return sum;
        }
        var acc = 0f;
        for (; i < len; i++)
            acc += Unsafe.Add(ref rA, i) * Unsafe.Add(ref rB, i);
        return acc;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b) =>
        DotFast(ref MemoryMarshal.GetReference(a), ref MemoryMarshal.GetReference(b), a.Length);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddScaled(Span<float> dst, ReadOnlySpan<float> src, float scale)
    {
        for (var i = 0; i < dst.Length; i++)
            dst[i] += src[i] * scale;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddInPlace(Span<float> dst, ReadOnlySpan<float> src)
    {
        for (var i = 0; i < dst.Length; i++)
            dst[i] += src[i];
    }

    private static void Linear(
        ReadOnlySpan<float> x,
        ReadOnlySpan<float> w,
        ReadOnlySpan<float> b,
        Span<float> y,
        int inDim,
        int outDim)
    {
        ref var rX = ref MemoryMarshal.GetReference(x);
        ref var rW = ref MemoryMarshal.GetReference(w);
        ref var rB = ref MemoryMarshal.GetReference(b);
        ref var rY = ref MemoryMarshal.GetReference(y);
        for (var o = 0; o < outDim; o++)
        {
            var acc = Unsafe.Add(ref rB, o) + DotFast(ref Unsafe.Add(ref rW, o * inDim), ref rX, inDim);
            Unsafe.Add(ref rY, o) = acc;
        }
    }

    private static void LinearReLU(
        ReadOnlySpan<float> x,
        ReadOnlySpan<float> w,
        ReadOnlySpan<float> b,
        Span<float> y,
        int inDim,
        int outDim)
    {
        ref var rX = ref MemoryMarshal.GetReference(x);
        ref var rW = ref MemoryMarshal.GetReference(w);
        ref var rB = ref MemoryMarshal.GetReference(b);
        ref var rY = ref MemoryMarshal.GetReference(y);
        for (var o = 0; o < outDim; o++)
        {
            var acc = Unsafe.Add(ref rB, o) + DotFast(ref Unsafe.Add(ref rW, o * inDim), ref rX, inDim);
            Unsafe.Add(ref rY, o) = acc > 0f ? acc : 0f;
        }
    }

    private static void LayerNorm(
        ReadOnlySpan<float> x,
        ReadOnlySpan<float> gamma,
        ReadOnlySpan<float> beta,
        Span<float> y,
        int dim,
        float eps)
    {
        var sum = 0f;
        for (var i = 0; i < dim; i++)
            sum += x[i];
        var mean = sum / dim;

        var varSum = 0f;
        for (var i = 0; i < dim; i++)
        {
            var d = x[i] - mean;
            varSum += d * d;
        }
        var invStd = 1f / MathF.Sqrt(varSum / dim + eps);

        for (var i = 0; i < dim; i++)
            y[i] = ((x[i] - mean) * invStd) * gamma[i] + beta[i];
    }
}
