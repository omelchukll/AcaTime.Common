"""Validate Stage-2.1 macro traces (NDJSON from ItcMacroLnsTraceFile) and
write a leak-free split manifest: train/val from tg-fal17 + tg-fal17-cold
(split by run = instance+seed), tg-spr18 = held-out test only.

Usage: .venv/bin/python validate_macro_trace.py <trace-dir> [manifest-out]
"""
import glob, json, os, sys
import numpy as np

CALL_KEYS = {"call_seq", "iteration", "elapsed_ms", "stagnation", "before", "norm_cost",
             "progress_frac", "n_hot_classes", "n_hot_cliques", "hot_classes_frac",
             "hot_cliques_frac", "op14_calls", "op14_wins", "op14_win_rate"}
ATTEMPT_KEYS = {"call_seq", "attempt_seq", "mode", "delta", "is_win", "regret_norm",
                "regret_rank_pct", "wcost_norm", "unit_size", "clique_size", "clique_type",
                "has_sibling", "sibling_overlap", "domain_count_log", "has_same_attendees",
                "hard_degree", "room_slack"}
END_KEYS = {"call_seq", "n_attempts", "call_ms", "final_delta", "win_mode", "v_reject"}

def main():
    tdir = sys.argv[1]
    out_manifest = sys.argv[2] if len(sys.argv) > 2 else os.path.join(tdir, "split-manifest.json")
    files = sorted(glob.glob(os.path.join(tdir, "trace-*.ndjson")))
    assert files, f"no trace-*.ndjson in {tdir}"
    runs = {}   # run name -> {calls, attempts, wins, modes}
    schema_errors = []
    for path in files:
        run = os.path.basename(path)[len("trace-"):-len(".ndjson")]
        stats = {"calls": 0, "attempts": 0, "wins": 0, "modes": {}, "ends": 0}
        instance = None
        with open(path) as fh:
            for ln, line in enumerate(fh, 1):
                line = line.strip()
                if not line:
                    continue
                r = json.loads(line)
                t = r.get("type")
                if t == "header":
                    instance = r.get("instance_id")
                    assert r.get("schema") == "macro-lns-trace/1", f"{run}:{ln} bad schema"
                elif t == "call":
                    missing = CALL_KEYS - set(r.keys())
                    if missing: schema_errors.append(f"{run}:{ln} call missing {missing}")
                    stats["calls"] += 1
                elif t == "attempt":
                    missing = ATTEMPT_KEYS - set(r.keys())
                    if missing: schema_errors.append(f"{run}:{ln} attempt missing {missing}")
                    stats["attempts"] += 1
                    stats["modes"][r["mode"]] = stats["modes"].get(r["mode"], 0) + 1
                    if r["is_win"]:
                        stats["wins"] += 1
                    if r["is_win"] != (r["delta"] > 0):
                        schema_errors.append(f"{run}:{ln} is_win inconsistent with delta")
                elif t == "call_end":
                    missing = END_KEYS - set(r.keys())
                    if missing: schema_errors.append(f"{run}:{ln} call_end missing {missing}")
                    stats["ends"] += 1
                else:
                    schema_errors.append(f"{run}:{ln} unknown type {t}")
        stats["instance"] = instance
        runs[run] = stats

    assert not schema_errors, "schema errors:\n" + "\n".join(schema_errors[:20])

    tot_calls = sum(s["calls"] for s in runs.values())
    tot_att = sum(s["attempts"] for s in runs.values())
    tot_wins = sum(s["wins"] for s in runs.values())
    print(f"runs={len(runs)} calls={tot_calls} attempts={tot_att} wins={tot_wins} "
          f"win_rate={tot_wins / max(1, tot_att):.4f}")
    for run, s in sorted(runs.items()):
        modes = ",".join(f"m{m}:{c}" for m, c in sorted(s["modes"].items()))
        print(f"  {run:24s} inst={s['instance']} calls={s['calls']:4d} attempts={s['attempts']:5d} "
              f"wins={s['wins']:3d} [{modes}]")

    # Split: held-out = tg-spr18; train/val split over the rest by run.
    held = sorted(r for r in runs if r.startswith("tg-spr18"))
    rest = sorted(r for r in runs if not r.startswith("tg-spr18"))
    rng = np.random.default_rng(0)
    perm = rng.permutation(len(rest))
    n_val = max(1, int(round(0.2 * len(rest)))) if rest else 0
    val = sorted(rest[i] for i in perm[:n_val])
    train = sorted(rest[i] for i in perm[n_val:])
    manifest = {"schema": "macro-jepa-split/1", "heldout_test": held,
                "val": val, "train": train,
                "note": "tg-spr18 is held out; train/val split by whole runs (no leakage)"}
    with open(out_manifest, "w") as fh:
        json.dump(manifest, fh, indent=2)
    print(f"manifest -> {out_manifest}: train={len(train)} val={len(val)} heldout={len(held)}")

    # Mode coverage check (all 3 modes should appear somewhere).
    all_modes = set()
    for s in runs.values():
        all_modes.update(s["modes"].keys())
    print(f"modes present: {sorted(all_modes)}")
    assert all_modes == {1, 2, 3}, "expected attempts in all 3 modes"

if __name__ == "__main__":
    main()
