#!/usr/bin/env python3
"""Analyze run trajectories for the learned world model (run racing).

Reads traj-*.jsonl files from a collection directory (see
collect_trajectories.sh), cross-checks each trajectory's final point against
the runner's result JSON, and answers the stage-1 question: can a small model
predict the FINAL score of a run from an early trajectory prefix?

Metrics:
  - Spearman correlation between best_score @ t and final score (per t);
  - capture: with N runs available, select top-m at time t by (a) current
    best_score (baseline) or (b) the model's predicted final; realized score =
    max final among selected. Compare to the best-of-N oracle.

usage:
  .venv/bin/python analyze_trajectories.py --dir data/trajectories/batch1 \
      --horizons 5 10 20 30 45 --select-k 2 4
"""
import argparse
import glob
import json
import os
import sys

import numpy as np


def load_runs(traj_dirs):
    runs = []
    skipped = []
    for traj_dir in traj_dirs:
        for path in sorted(glob.glob(os.path.join(traj_dir, "traj-*.jsonl"))):
            name = os.path.basename(path)[len("traj-"):-len(".jsonl")]
            rows = [json.loads(l) for l in open(path) if l.strip()]
            if not rows:
                continue
            final = [r for r in rows if r.get("final")]
            if not final:
                # interrupted run (e.g. power outage mid-batch): skip
                skipped.append(name)
                continue
            final_score = final[-1]["best_score"]
            # cross-check with runner output if present
            import glob as g
            m = (g.glob(os.path.join(traj_dir, f"run-{name}", "run-genetic-*.json"))
                 + g.glob(os.path.join(traj_dir, f"out-{name}", "run-genetic-*.json")))
            reported = None
            if m:
                d = json.load(open(m[0]))
                if d.get("results"):
                    reported = max(r.get("totalEstimation") or 0 for r in d["results"])
            runs.append({
                "name": name,
                "tag": name.split("-s")[0],
                "rows": [r for r in rows if not r.get("final")],
                "final_score": final_score,
                "reported": reported,
                "path": path,
            })
    return runs, skipped


def prefix_features(rows, t_s):
    """Features from the trajectory prefix up to t_s seconds."""
    t_ms = t_s * 1000
    pre = [r for r in rows if r["elapsed_ms"] <= t_ms]
    if not pre:
        pre = rows[:1]
    last = pre[-1]
    best = last["best_score"]
    score = last["score"]
    base = last["base_score"]
    # slope of best_score over the prefix (per second), and over the last half
    el = np.array([r["elapsed_ms"] for r in pre], dtype=float) / 1000.0
    bs = np.array([r["best_score"] for r in pre], dtype=float)
    slope = float(np.polyfit(el, bs, 1)[0]) if len(pre) >= 2 and el[-1] > el[0] else 0.0
    half = len(pre) // 2
    if len(pre) - half >= 2 and el[-1] > el[half]:
        slope_recent = float(np.polyfit(el[half:], bs[half:], 1)[0])
    else:
        slope_recent = slope
    improvements = int((np.diff(bs) > 0).sum())
    return {
        "best_at_t": best,
        "score_at_t": score,
        "gain_at_t": best - base,
        "stagnation_at_t": last["stagnation"],
        "iteration_at_t": last["iteration"],
        "slope": slope,
        "slope_recent": slope_recent,
        "improvements": improvements,
        "frac_elapsed": t_ms / max(1.0, rows[-1]["elapsed_ms"] * 1000.0 / 1000.0) if rows else 1.0,
    }


def spearman(a, b):
    a = np.asarray(a, dtype=float)
    b = np.asarray(b, dtype=float)
    if len(a) < 3 or np.std(a) == 0 or np.std(b) == 0:
        return float("nan")
    ra = np.argsort(np.argsort(a))
    rb = np.argsort(np.argsort(b))
    return float(np.corrcoef(ra, rb)[0, 1])


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--dir", required=True, nargs="+",
                    help="one or more collection dirs (batch1 batch2 ...)")
    ap.add_argument("--horizons", nargs="+", type=float, default=[5, 10, 20, 30, 45])
    ap.add_argument("--select-k", nargs="+", type=int, default=[2, 4])
    ap.add_argument("--budget-s", type=float, default=60.0,
                    help="wall-clock budget the final score corresponds to")
    ap.add_argument("--tag", default=None,
                    help="restrict analysis to one instance tag (e.g. prod)")
    args = ap.parse_args()

    runs, skipped = load_runs(args.dir)
    if args.tag:
        runs = [r for r in runs if r["tag"] == args.tag]
    if skipped:
        print("skipped incomplete (no final line):", ", ".join(skipped))
    if not runs:
        print("no complete trajectories found in", args.dir)
        sys.exit(1)

    print(f"runs: {len(runs)} (tags: {sorted(set(r['tag'] for r in runs))})")
    mismatch = [r["name"] for r in runs
                if r["reported"] is not None and r["reported"] != r["final_score"]]
    for r in runs:
        rep = f" reported={r['reported']}" if r["reported"] is not None else ""
        print(f"  {r['name']}: points={len(r['rows'])} final={r['final_score']}{rep}")
    if mismatch:
        print("WARNING final!=reported:", mismatch)

    finals = np.array([r["final_score"] for r in runs], dtype=float)
    print(f"\nfinal scores: mean={finals.mean():.0f} median={np.median(finals):.0f} "
          f"min={finals.min():.0f} max={finals.max():.0f} max/mean=+{(finals.max()/finals.mean()-1)*100:.1f}%")
    for tag in sorted(set(r["tag"] for r in runs)):
        tf = np.array([r["final_score"] for r in runs if r["tag"] == tag], dtype=float)
        print(f"  [{tag}] n={len(tf)} mean={tf.mean():.0f} min={tf.min():.0f} "
              f"max={tf.max():.0f} max/mean=+{(tf.max()/tf.mean()-1)*100:.1f}%")

    # oracle best-of-k on this sample
    srt = np.sort(finals)
    n = len(finals)
    for k in sorted(set(args.select_k + [n])):
        if k <= n:
            em = sum(s * ((i + 1) ** k - i ** k) / n ** k for i, s in enumerate(srt))
            print(f"  best-of-{k}: ~{em:.0f} (+{(em/finals.mean()-1)*100:.1f}% vs mean)")

    # per-horizon rank signal of the naive baseline (best_score @ t)
    print("\nhorizon  spearman(best@t, final)   spearman(gain@t, final)")
    for t in args.horizons:
        feats = [prefix_features(r["rows"], t) for r in runs]
        b = [f["best_at_t"] for f in feats]
        g = [f["gain_at_t"] for f in feats]
        print(f"  t={t:>4.0f}s  {spearman(b, finals):+.3f}                {spearman(g, finals):+.3f}")

    # capture simulation per horizon
    print("\ncapture (realized selected-max vs best-of-N oracle):")
    print("  t      top-m  baseline(best@t)  model(HGB, LOO)")
    try:
        from sklearn.ensemble import HistGradientBoostingRegressor
    except ImportError:
        print("  sklearn not available; baseline only")
        HistGradientBoostingRegressor = None

    feat_keys = ["best_at_t", "score_at_t", "gain_at_t", "stagnation_at_t",
                 "iteration_at_t", "slope", "slope_recent", "improvements"]
    for t in args.horizons:
        feats = [prefix_features(r["rows"], t) for r in runs]
        X = np.array([[f[k] for k in feat_keys] for f in feats])
        y = finals
        # LOO model predictions
        if HistGradientBoostingRegressor is not None and len(runs) >= 4:
            pred = np.zeros(len(runs))
            for i in range(len(runs)):
                m = np.arange(len(runs)) != i
                clf = HistGradientBoostingRegressor(max_iter=100, random_state=0)
                clf.fit(X[m], y[m])
                pred[i] = clf.predict(X[i:i + 1])[0]
            sp = spearman(pred, y)
        else:
            pred = None
            sp = float("nan")
        for m in args.select_k:
            if m >= len(runs):
                continue
            base_sel = np.argsort([-f["best_at_t"] for f in feats])[:m]
            base_real = finals[base_sel].max()
            line = f"  t={t:>4.0f}s  top-{m}  {base_real:.0f} ({base_real/finals.max():.0%} of oracle)"
            if pred is not None:
                model_sel = np.argsort(-pred)[:m]
                model_real = finals[model_sel].max()
                line += f"   model {model_real:.0f} ({model_real/finals.max():.0%})  spearman={sp:+.3f}"
            print(line)


if __name__ == "__main__":
    main()
