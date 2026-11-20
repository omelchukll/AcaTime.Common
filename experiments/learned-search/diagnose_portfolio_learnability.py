#!/usr/bin/env python3
"""Diagnose whether more production states are likely to help the policy.

Uses the existing 25-run portfolio gate. For each held-out production run,
train the same small HGB policy on 1, 2, 3, or 4 of the other runs and evaluate
on the held-out run. If held-out performance does not improve with more
training runs, adding 50 more runs is unlikely to fix the identifiability
problem.

Usage:
    experiments/learned-search/.venv/bin/python \
      experiments/learned-search/diagnose_portfolio_learnability.py
"""

from __future__ import annotations

import argparse
import itertools
import json
import os
import sys
from collections import defaultdict
from typing import Any

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from analyze_portfolio_gate import load_states, mean, relative  # noqa: E402
from train_portfolio_policy import (  # noqa: E402
    evaluate_action,
    evaluate_policy,
    fit_models,
    select_fixed,
    state_features,
)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument(
        "--root", default="experiments/learned-search/data/portfolio-v2-gate"
    )
    parser.add_argument(
        "--out", default="experiments/learned-search/data/portfolio-learnability.json"
    )
    parser.add_argument("--root-dir", default=os.getcwd())
    parser.add_argument("--seed", type=int, default=42)
    args = parser.parse_args()

    states, _ = load_states(os.path.join(args.root_dir, args.root))
    states = [state for state in states if state["instance"] == "production-faculty"]
    if len(states) < 20:
        print(f"only {len(states)} production states")
        return 1

    actions = sorted({action for state in states for action in state["outcomes"]})
    feature_names = sorted(state_features(states[0]["state"]))
    runs = sorted({state["base_run_id"] for state in states})
    print(f"production states={len(states)} runs={len(runs)}")

    records: list[dict[str, Any]] = []
    for held_out in runs:
        test = [state for state in states if state["base_run_id"] == held_out]
        if not test:
            continue
        train_runs = [run for run in runs if run != held_out]
        oracle = 100.0 * mean(
            [relative(state["oracle"], state["score"]) for state in test]
        )
        continue_pct = evaluate_action(test, "continue")
        for k in range(1, len(train_runs) + 1):
            for subset in itertools.combinations(train_runs, k):
                train = [
                    state
                    for state in states
                    if state["base_run_id"] in subset
                ]
                if not train:
                    continue
                domain_action = select_fixed(train, actions)
                domain_pct = evaluate_action(test, domain_action)
                models = fit_models(train, actions, feature_names, args.seed)
                model_pct = evaluate_policy(models, test, actions, feature_names)
                records.append(
                    {
                        "held_out": held_out,
                        "train_runs": k,
                        "model_pct": model_pct,
                        "domain_pct": domain_pct,
                        "continue_pct": continue_pct,
                        "oracle_pct": oracle,
                        "model_vs_domain_pct_points": model_pct - domain_pct,
                        "capture_vs_domain": (
                            (model_pct - domain_pct) / (oracle - domain_pct)
                            if oracle > domain_pct
                            else 0.0
                        ),
                    }
                )

    by_k: dict[int, list[dict[str, Any]]] = defaultdict(list)
    for record in records:
        by_k[record["train_runs"]].append(record)

    summary = {}
    for k, items in sorted(by_k.items()):
        summary[k] = {
            "folds": len(items),
            "model_pct": mean([item["model_pct"] for item in items]),
            "domain_pct": mean([item["domain_pct"] for item in items]),
            "continue_pct": mean([item["continue_pct"] for item in items]),
            "oracle_pct": mean([item["oracle_pct"] for item in items]),
            "model_vs_domain_pct_points": mean(
                [item["model_vs_domain_pct_points"] for item in items]
            ),
            "capture_vs_domain": mean(
                [item["capture_vs_domain"] for item in items]
            ),
        }

    # A simple slope over training-set size. Positive slope means more runs are
    # associated with better held-out policy performance.
    xs = list(summary)
    ys = [summary[k]["model_vs_domain_pct_points"] for k in xs]
    if len(xs) >= 2:
        x_mean = mean([float(x) for x in xs])
        y_mean = mean(ys)
        denom = sum((x - x_mean) ** 2 for x in xs)
        slope = (
            sum((x - x_mean) * (y - y_mean) for x, y in zip(xs, ys)) / denom
            if denom
            else 0.0
        )
    else:
        slope = 0.0

    payload = {
        "states": len(states),
        "runs": len(runs),
        "records": records,
        "summary_by_train_runs": {str(k): value for k, value in summary.items()},
        "slope_pct_points_per_run": slope,
        "interpretation": (
            "positive slope: more runs may help; flat/negative: more runs unlikely to help"
        ),
    }
    with open(os.path.join(args.root_dir, args.out), "w", encoding="utf-8") as handle:
        json.dump(payload, handle, indent=2)

    print("\ntraining runs -> held-out policy")
    for k, item in summary.items():
        print(
            f"  {k} runs: model={item['model_pct']:+.2f}% "
            f"domain={item['domain_pct']:+.2f}% "
            f"delta={item['model_vs_domain_pct_points']:+.2f}pp "
            f"capture={item['capture_vs_domain']:+.1%} "
            f"(n={item['folds']})"
        )
    print(f"\nslope: {slope:+.3f} pp per additional run")
    print(f"wrote {args.out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
