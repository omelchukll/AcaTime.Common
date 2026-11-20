#!/usr/bin/env python3
"""Compare two production configs across one or more benchmark JSON files.

The benchmark files are lists of rows from `portfolio_bench.py`. The script
filters to 60 s production runs, reports mean/median/best, and runs a
bootstrap CI + permutation test for the difference in means.

Usage:
    python3 experiments/learned-search/analyze_gate_ab.py \
      --files 'experiments/learned-search/data/runtime-*.json' \
      --baseline itc4 --treatment itc4-gate-zero-lns \
      --out experiments/learned-search/data/runtime-gate-zero-lns-stats.json
"""

from __future__ import annotations

import argparse
import glob
import json
import os
import random
import statistics
from typing import Any


def load_scores(files: list[str], config: str) -> list[float]:
    scores: list[float] = []
    for path in files:
        try:
            payload = json.load(open(path, encoding="utf-8"))
        except (OSError, json.JSONDecodeError):
            continue
        if not isinstance(payload, list):
            continue
        for row in payload:
            if row.get("instance") != "production-faculty":
                continue
            if row.get("config") != config:
                continue
            if row.get("score") is None:
                continue
            if (row.get("seconds") or 0) < 55:
                continue
            scores.append(float(row["score"]))
    return scores


def bootstrap_ci(
    baseline: list[float], treatment: list[float], rng: random.Random, draws: int = 20000
) -> tuple[float, float]:
    diffs: list[float] = []
    for _ in range(draws):
        left = rng.choices(treatment, k=len(treatment))
        right = rng.choices(baseline, k=len(baseline))
        diffs.append(statistics.mean(left) - statistics.mean(right))
    diffs.sort()
    return diffs[int(draws * 0.025)], diffs[int(draws * 0.975)]


def permutation_p(
    baseline: list[float], treatment: list[float], rng: random.Random, draws: int = 20000
) -> float:
    observed = statistics.mean(treatment) - statistics.mean(baseline)
    combined = baseline + treatment
    count = 0
    for _ in range(draws):
        rng.shuffle(combined)
        left = combined[: len(baseline)]
        right = combined[len(baseline) :]
        diff = statistics.mean(right) - statistics.mean(left)
        if diff >= observed:
            count += 1
    return count / draws


def summarize(values: list[float]) -> dict[str, Any]:
    return {
        "n": len(values),
        "mean": statistics.mean(values),
        "median": statistics.median(values),
        "min": min(values),
        "max": max(values),
        "stdev": statistics.stdev(values) if len(values) > 1 else 0.0,
    }


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--files", required=True, help="glob of benchmark JSON files")
    parser.add_argument("--baseline", default="itc4")
    parser.add_argument("--treatment", default="itc4-gate-zero-lns")
    parser.add_argument("--out", default="")
    parser.add_argument("--seed", type=int, default=42)
    args = parser.parse_args()

    files = sorted(
        {
            path
            for pattern in args.files.split(",")
            for path in glob.glob(pattern)
        }
    )
    baseline = load_scores(files, args.baseline)
    treatment = load_scores(files, args.treatment)
    if not baseline or not treatment:
        print("no scores for one of the configs")
        return 1

    rng = random.Random(args.seed)
    baseline_summary = summarize(baseline)
    treatment_summary = summarize(treatment)
    mean_diff = treatment_summary["mean"] - baseline_summary["mean"]
    median_diff = treatment_summary["median"] - baseline_summary["median"]
    ci_low, ci_high = bootstrap_ci(baseline, treatment, rng)
    p_value = permutation_p(baseline, treatment, rng)

    print(f"files: {len(files)}")
    for name, summary in ((args.baseline, baseline_summary), (args.treatment, treatment_summary)):
        print(
            f"  {name:28s} n={summary['n']:3d} mean={summary['mean']:9.1f} "
            f"median={summary['median']:9.1f} min={summary['min']:9.1f} "
            f"max={summary['max']:9.1f} sd={summary['stdev']:8.1f}"
        )
    print(
        f"  mean diff={mean_diff:+9.1f} median diff={median_diff:+9.1f} "
        f"bootstrap95=[{ci_low:+.1f}, {ci_high:+.1f}] p={p_value:.4f}"
    )

    result = {
        "files": files,
        "baseline": args.baseline,
        "treatment": args.treatment,
        "baseline_summary": baseline_summary,
        "treatment_summary": treatment_summary,
        "mean_diff": mean_diff,
        "median_diff": median_diff,
        "bootstrap_95": [ci_low, ci_high],
        "permutation_p": p_value,
        "baseline_scores": baseline,
        "treatment_scores": treatment,
    }
    if args.out:
        os.makedirs(os.path.dirname(args.out) or ".", exist_ok=True)
        with open(args.out, "w", encoding="utf-8") as handle:
            json.dump(result, handle, indent=2)
        print(f"wrote {args.out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
