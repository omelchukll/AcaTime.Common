using System.Text;
using System.Text.Json;
using AcaTime.Algorithm.Genetic.Services.CheapEval;

namespace AcaTime.Algorithm.Genetic.Diagnostics;

/// <summary>
/// Stage 2.1 (Macro-JEPA) collector: NDJSON trace of every OP:14 macro
/// attempt inside <c>TryItcMacroLns</c>. Created only when
/// <c>AlgorithmParams.ItcMacroLnsTraceFile</c> is non-empty, so production
/// runs pay nothing (null tracer, one null-check per attempt, no I/O).
/// All features are scale-invariant; no absolute class/day IDs are logged.
///
/// Record types: "header", "call" (pre-state of one OP:14 call),
/// "attempt" (one macro-candidate attempt with realized delta),
/// "call_end" (outcome of the whole call).
/// </summary>
internal sealed class ItcMacroLnsTracer : IDisposable
{
    /// <summary>Target-side features of one macro attempt, filled by the solver.</summary>
    internal struct MacroTarget
    {
        public int Mode;              // 1=unit, 2=clique, 3=ruin
        public int Delta;             // after - before of the attempt
        public bool IsWin;            // delta > 0
        public long Regret;           // anchor class regret (raw)
        public double RegretRankPct;  // rank of anchor in topClasses, 0..1
        public long WCost;            // clique wcost (raw), mode 2
        public int UnitSize;          // coupled-unit size, mode 1
        public int CliqueSize;        // clique size, mode 2
        public string CliqueType;     // same_room / same_time / ... (set by builder)
        public bool HasSibling;
        public int SiblingOverlap;
        public double DomainCountLog; // log(1 + anchor domain count)
        public bool HasSameAttendees; // anchor belongs to a hard sync group
        public int HardDegree;        // hard adjacent pairs of anchor
        public long RoomSlack;        // room gap of anchor (0 if no rooms)
        public int AnchorCi = -1;     // anchor class index (modes 1/3, or first clique member)
        public int CliqueIdx = -1;    // clique index (mode 2)
        // Post-attempt views of the target, computed while the trial is
        // applied (tracer-only; zero cost in production).
        public long PostRegret;       // anchor class regret after the attempt
        public int PostCliqueVios;    // clique violations after the attempt

        public MacroTarget()
        {
            CliqueType = "";
        }
    }

    private readonly object _gate = new();
    private readonly StreamWriter _writer;
    private long _callSeq;
    private long _attemptSeq;
    private long _linesSinceFlush;

    public string InstanceId { get; }
    public int Seed { get; }
    // Mutable per-iteration context, set by the algorithm unit before OP:14.
    public int Iteration;
    public int Stagnation;
    public long ElapsedMs;
    public double NormBase = 1.0;
    public double TimeoutMs = 60000.0;

    public ItcMacroLnsTracer(string path, string instanceId, int seed)
    {
        InstanceId = instanceId;
        Seed = seed;
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        _writer = new StreamWriter(
            new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read),
            new UTF8Encoding(false))
        { AutoFlush = false };
        Write(new Dictionary<string, object?>
        {
            ["type"] = "header",
            ["schema"] = "macro-lns-trace/1",
            ["instance_id"] = instanceId,
            ["seed"] = seed,
        });
    }

    public long BeginCall(int before, int nHotClasses, int nHotCliques,
        int classCount, int cliqueCount, long op14Calls, long op14Wins)
    {
        long seq;
        lock (_gate)
        {
            seq = ++_callSeq;
            Write(new Dictionary<string, object?>
            {
                ["type"] = "call",
                ["call_seq"] = seq,
                ["iteration"] = Iteration,
                ["elapsed_ms"] = ElapsedMs,
                ["stagnation"] = Stagnation,
                ["before"] = before,
                ["norm_cost"] = before / Math.Max(1.0, NormBase),
                ["progress_frac"] = ElapsedMs / Math.Max(1.0, TimeoutMs),
                ["n_hot_classes"] = nHotClasses,
                ["n_hot_cliques"] = nHotCliques,
                ["hot_classes_frac"] = classCount > 0 ? (double)nHotClasses / classCount : 0.0,
                ["hot_cliques_frac"] = cliqueCount > 0 ? (double)nHotCliques / cliqueCount : 0.0,
                ["op14_calls"] = op14Calls,
                ["op14_wins"] = op14Wins,
                ["op14_win_rate"] = op14Calls > 0 ? (double)op14Wins / op14Calls : 0.0,
            });
        }
        return seq;
    }

    public void WriteAttempt(long callSeq, MacroTarget t)
    {
        lock (_gate)
        {
            Write(new Dictionary<string, object?>
            {
                ["type"] = "attempt",
                ["call_seq"] = callSeq,
                ["attempt_seq"] = ++_attemptSeq,
                ["mode"] = t.Mode,
                ["delta"] = t.Delta,
                ["is_win"] = t.IsWin,
                ["regret_norm"] = t.Regret / Math.Max(1.0, NormBase),
                ["regret_rank_pct"] = t.RegretRankPct,
                ["wcost_norm"] = t.WCost / Math.Max(1.0, NormBase),
                ["unit_size"] = t.UnitSize,
                ["clique_size"] = t.CliqueSize,
                ["clique_type"] = t.CliqueType,
                ["has_sibling"] = t.HasSibling,
                ["sibling_overlap"] = t.SiblingOverlap,
                ["domain_count_log"] = t.DomainCountLog,
                ["has_same_attendees"] = t.HasSameAttendees,
                ["hard_degree"] = t.HardDegree,
                ["room_slack"] = t.RoomSlack,
                ["post_regret_norm"] = t.PostRegret / Math.Max(1.0, NormBase),
                ["post_clique_vios"] = t.PostCliqueVios,
            });
        }
    }

    public void EndCall(long callSeq, int nAttempts, long callMs,
        int finalDelta, int winMode, bool virtualReject)
    {
        lock (_gate)
        {
            Write(new Dictionary<string, object?>
            {
                ["type"] = "call_end",
                ["call_seq"] = callSeq,
                ["n_attempts"] = nAttempts,
                ["call_ms"] = callMs,
                ["final_delta"] = finalDelta,
                ["win_mode"] = winMode,
                ["v_reject"] = virtualReject,
            });
        }
    }

    private void Write(Dictionary<string, object?> record)
    {
        _writer.WriteLine(JsonSerializer.Serialize(record));
        if (++_linesSinceFlush >= 256)
        {
            _writer.Flush();
            _linesSinceFlush = 0;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            try { _writer.Flush(); } catch { /* best effort */ }
            _writer.Dispose();
        }
    }

    // ── Target feature builders (scale-invariant, no absolute IDs) ──────

    internal static class MacroTargetFeatures
    {
        public static MacroTarget Unit(
            ItcIncrementalEvaluator eval, ItcProblemModel model, int ci, int[] unit,
            List<(int ClassIdx, long Regret)> topClasses, int before)
        {
            var t = AnchorBase(eval, model, ci, topClasses, before);
            t.Mode = 1;
            t.UnitSize = unit.Length;
            t.HasSameAttendees = model.HardSyncGroup[ci] >= 0;
            t.AnchorCi = ci;
            return t;
        }

        public static MacroTarget Clique(
            ItcIncrementalEvaluator eval, ItcProblemModel model, int cliqueIdx,
            int siblingIdx, List<(int CliqueIdx, long WCost)> topCliques, int before)
        {
            var t = new MacroTarget { Mode = 2, CliqueIdx = cliqueIdx };
            var cs = model.SoftCliqueClasses[cliqueIdx];
            t.CliqueSize = cs.Length;
            t.AnchorCi = cs.Length > 0 ? cs[0] : -1;
            t.CliqueType = model.SoftCliqueType[cliqueIdx].ToString().ToLowerInvariant();
            for (int i = 0; i < topCliques.Count; i++)
                if (topCliques[i].CliqueIdx == cliqueIdx)
                {
                    t.WCost = topCliques[i].WCost;
                    t.RegretRankPct = topCliques.Count > 0 ? (double)i / topCliques.Count : 0.0;
                    break;
                }
            t.HasSibling = siblingIdx >= 0;
            if (siblingIdx >= 0)
            {
                var other = model.SoftCliqueClasses[siblingIdx];
                var set = new HashSet<int>(other);
                int overlap = 0;
                foreach (var c in cs)
                    if (set.Contains(c)) overlap++;
                t.SiblingOverlap = overlap;
            }
            // Anchor-ish extras from the first clique member.
            if (cs.Length > 0)
            {
                var a = AnchorBase(eval, model, cs[0], new List<(int, long)>(), before);
                t.DomainCountLog = a.DomainCountLog;
                t.HardDegree = a.HardDegree;
                t.RoomSlack = a.RoomSlack;
            }
            return t;
        }

        public static MacroTarget Anchor(
            ItcIncrementalEvaluator eval, ItcProblemModel model, int ci,
            List<(int ClassIdx, long Regret)> topClasses, int before)
        {
            var t = AnchorBase(eval, model, ci, topClasses, before);
            t.Mode = 3;
            t.AnchorCi = ci;
            return t;
        }

        private static MacroTarget AnchorBase(
            ItcIncrementalEvaluator eval, ItcProblemModel model, int ci,
            List<(int ClassIdx, long Regret)> topClasses, int before)
        {
            var t = new MacroTarget();
            for (int i = 0; i < topClasses.Count; i++)
                if (topClasses[i].ClassIdx == ci)
                {
                    t.Regret = topClasses[i].Regret;
                    t.RegretRankPct = topClasses.Count > 0 ? (double)i / topClasses.Count : 0.0;
                    break;
                }
            var ft = eval.GetClassFirstTracker(ci);
            t.DomainCountLog = Math.Log(1.0 + (ft?.AvailableDomains.Count ?? 1));
            int start = model.AdjOff[ci], end = model.AdjOff[ci + 1];
            int hard = 0;
            for (int idx = start; idx < end; idx++)
                if (model.PairHard[model.AdjPairs[idx]]) hard++;
            t.HardDegree = hard;
            int r = eval.GetChosenRoom(ci);
            t.RoomSlack = model.HasRoom[ci] && r >= 0
                ? model.GetClassRoomPen(ci, r) - model.MinRoomPen[ci]
                : 0L;
            return t;
        }
    }
}
