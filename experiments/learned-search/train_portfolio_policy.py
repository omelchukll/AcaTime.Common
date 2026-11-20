#!/usr/bin/env python3
"""Small state-conditional policy pilot for the strategy-portfolio gate.

This is intentionally not a Jev/JEPA model. It tests whether the existing
state card can identify the winning strategy better than:

  * always continue,
  * the best global fixed strategy,
  * the best per-instance fixed strategy,
  * a simple stagnation rule.

Evaluation is leave-one-run-out. A model is useful only if it beats the
strongest fixed/domain rule out of sample.

Usage:
    python3 experiments/learned-search/train_portfolio_policy.py \
      --root experiments/learned-search/data/portfolio-v2-gate \
      --out experiments/learned-search/data/portfolio-v2-policy.json
"""

from __future__ import annotations

import argparse
import json
import math
import os
import random
import sys
from collections import defaultdict
from typing import Any

import numpy as np
from sklearn.ensemble import HistGradientBoostingRegressor

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from analyze_portfolio_gate import load_states, mean, percentile, relative  # noqa: E402


def number(value: Any, default: float = 0.0) -> float:
    try:
        return float(value)
    except (TypeError, ValueError):
        return default


def state_features(state: dict[str, Any]) -> dict[str, float]:
    f: dict[str, float] = {}
    for key in ["score", "best_score", "base_score", "stagnation", "iteration", "lineage_tag"]:
        f[key] = number(state.get(key))
    score = f["score"]
    f["score_minus_base"] = f["score"] - f["base_score"]
    f["best_minus_score"] = f["best_score"] - f["score"]
    f["log_score"] = math.log1p(max(0.0, score))
    f["portfolio_itc"] = 1.0 if state.get("portfolio") == "itc" else 0.0
    f["adaptive_portfolio"] = 1.0 if state.get("adaptive_portfolio") else 0.0
    f["cheap_engine"] = 1.0 if state.get("cheap_engine_available") else 0.0

    instance = state.get("instance") or {}
    for key in [
        "group_subjects",
        "slots",
        "series",
        "teachers",
        "student_groups",
        "classrooms",
        "max_lessons_per_day",
        "days",
    ]:
        f[f"inst_{key}"] = number(instance.get(key))

    population = state.get("population") or []
    scores = [number(item.get("score")) for item in population]
    f["pop_count"] = float(len(population))
    f["pop_score_max"] = max(scores) if scores else 0.0
    f["pop_score_min"] = min(scores) if scores else 0.0
    f["pop_score_mean"] = mean(scores)
    f["pop_score_spread"] = f["pop_score_max"] - f["pop_score_min"]

    top = state.get("top_series") or []
    f["top_count"] = float(len(top))
    for key in ["domain_size", "heat", "conflict_degree", "structural_score"]:
        values = [number(item.get(key)) for item in top]
        f[f"top_{key}_mean"] = mean(values)
        f[f"top_{key}_max"] = max(values) if values else 0.0
        f[f"top_{key}_min"] = min(values) if values else 0.0
    f["top_low_days"] = float(sum(1 for item in top if item.get("is_low_days_danger")))

    hotspots = state.get("hotspots") or []
    f["hot_count"] = float(len(hotspots))
    f["hot_weight_sum"] = sum(number(item.get("weight")) for item in hotspots)
    f["hot_weight_max"] = max((number(item.get("weight")) for item in hotspots), default=0.0)
    f["hot_delta_sum"] = sum(number(item.get("rule_delta")) for item in hotspots)
    f["hot_delta_min"] = min((number(item.get("rule_delta")) for item in hotspots), default=0.0)
    f["hot_series_count_mean"] = mean([number(item.get("series_count")) for item in hotspots])
    f["hot_series_count_max"] = max(
        (number(item.get("series_count")) for item in hotspots), default=0.0
    )
    f["hot_domain_mean"] = mean(
        [number(item.get("series_domain_mean")) for item in hotspots]
    )
    f["hot_domain_min"] = min(
        (number(item.get("series_domain_min")) for item in hotspots), default=0.0
    )
    f["hot_low_days"] = float(
        sum(number(item.get("series_low_days_count")) for item in hotspots)
    )
    f["hot_rule_count"] = float(
        len({item.get("rule_id") for item in hotspots if item.get("rule_id")})
    )
    f["hot_teacher_count"] = float(
        len({teacher for item in hotspots for teacher in (item.get("teacher_ids") or [])})
    )
    f["hot_group_count"] = float(
        len({group for item in hotspots for group in (item.get("group_ids") or [])})
    )

    recent = state.get("recent_ops") or []
    rewards = [number(item.get("reward")) for item in recent]
    times = [number(item.get("milliseconds")) for item in recent]
    accepted = [1.0 if item.get("accepted") else 0.0 for item in recent]
    f["recent_count"] = float(len(recent))
    f["recent_reward_sum"] = sum(rewards)
    f["recent_reward_mean"] = mean(rewards)
    f["recent_reward_max"] = max(rewards) if rewards else 0.0
    f["recent_zero_rate"] = (
        sum(1 for reward in rewards if reward <= 0) / len(rewards) if rewards else 0.0
    )
    f["recent_accept_rate"] = mean(accepted)
    f["recent_ms_mean"] = mean(times)
    f["recent_last_reward"] = rewards[-1] if rewards else 0.0
    return f


def select_fixed(train: list[dict[str, Any]], actions: list[str]) -> str:
    scores = {}
    for action in actions:
        values = [
            relative(state["outcomes"][action], state["score"])
            for state in train
            if action in state["outcomes"]
        ]
        if values:
            scores[action] = mean(values)
    return max(scores, key=scores.get) if scores else "continue"


def evaluate_action(states: list[dict[str, Any]], action: str) -> float:
    return 100.0 * mean(
        [
            relative(
                state["outcomes"].get(
                    action, state["outcomes"].get("continue", 0.0)
                ),
                state["score"],
            )
            for state in states
        ]
    )


def evaluate_policy(
    model: Any,
    states: list[dict[str, Any]],
    actions: list[str],
    feature_names: list[str],
) -> float:
    if not states:
        return 0.0
    x = np.array(
        [[state_features(state["state"])[name] for name in feature_names] for state in states],
        dtype=float,
    )
    predictions = np.column_stack([model[action].predict(x) for action in actions])
    chosen = [actions[index] for index in predictions.argmax(axis=1)]
    return 100.0 * mean(
        [
            relative(
                state["outcomes"].get(
                    action, state["outcomes"].get("continue", 0.0)
                ),
                state["score"],
            )
            for state, action in zip(states, chosen)
        ]
    )


def fit_models(
    train: list[dict[str, Any]],
    actions: list[str],
    feature_names: list[str],
    seed: int,
) -> dict[str, HistGradientBoostingRegressor]:
    x = np.array(
        [[state_features(state["state"])[name] for name in feature_names] for state in train],
        dtype=float,
    )
    models = {}
    for action in actions:
        y = np.array(
            [
                relative(state["outcomes"].get(action, 0.0), state["score"])
                for state in train
            ],
            dtype=float,
        )
        model = HistGradientBoostingRegressor(
            max_iter=60,
            learning_rate=0.05,
            max_depth=3,
            min_samples_leaf=8,
            l2_regularization=1.0,
            random_state=seed,
        )
        model.fit(x, y)
        models[action] = model
    return models


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument(
        "--root", default="experiments/learned-search/data/portfolio-v2-gate"
    )
    parser.add_argument(
        "--out", default="experiments/learned-search/data/portfolio-v2-policy.json"
    )
    parser.add_argument("--root-dir", default=os.getcwd())
    parser.add_argument("--seed", type=int, default=42)
    parser.add_argument(
        "--instances",
        default="",
        help="comma-separated instance subset (default: all)",
    )
    args = parser.parse_args()

    root = os.path.join(args.root_dir, args.root)
    states, _ = load_states(root)
    if args.instances:
        wanted = {value.strip() for value in args.instances.split(",") if value.strip()}
        states = [state for state in states if state["instance"] in wanted]
    if len(states) < 20:
        print(f"only {len(states)} states; need the completed 25-run gate")
        return 1
    actions = sorted({action for state in states for action in state["outcomes"]})
    feature_names = sorted(state_features(states[0]["state"]))
    runs = sorted({state["base_run_id"] for state in states})
    if len(runs) < 3:
        print("need at least 3 completed runs for leave-one-run-out")
        return 1

    rows = []
    for held_out in runs:
        train = [state for state in states if state["base_run_id"] != held_out]
        test = [state for state in states if state["base_run_id"] == held_out]
        if not train or not test:
            continue
        instance = test[0]["instance"]
        train_domain = [state for state in train if state["instance"] == instance]
        if not train_domain:
            train_domain = train

        oracle = 100.0 * mean(
            [relative(state["oracle"], state["score"]) for state in test]
        )
        continue_pct = evaluate_action(test, "continue")
        global_fixed = select_fixed(train, actions)
        domain_fixed = select_fixed(train_domain, actions)
        global_pct = evaluate_action(test, global_fixed)
        domain_pct = evaluate_action(test, domain_fixed)

        models = fit_models(train, actions, feature_names, args.seed)
        model_pct = evaluate_policy(models, test, actions, feature_names)

        rows.append(
            {
                "run": held_out,
                "instance": instance,
                "states": len(test),
                "model_pct": model_pct,
                "continue_pct": continue_pct,
                "global_fixed_action": global_fixed,
                "global_fixed_pct": global_pct,
                "domain_fixed_action": domain_fixed,
                "domain_fixed_pct": domain_pct,
                "oracle_pct": oracle,
                "model_vs_domain_pct_points": model_pct - domain_pct,
                "capture_vs_domain": (
                    (model_pct - domain_pct) / (oracle - domain_pct)
                    if oracle > domain_pct
                    else 0.0
                ),
            }
        )

    macro = {
        "runs": len(rows),
        "states": sum(row["states"] for row in rows),
        "model_pct": mean([row["model_pct"] for row in rows]),
        "continue_pct": mean([row["continue_pct"] for row in rows]),
        "global_fixed_pct": mean([row["global_fixed_pct"] for row in rows]),
        "domain_fixed_pct": mean([row["domain_fixed_pct"] for row in rows]),
        "oracle_pct": mean([row["oracle_pct"] for row in rows]),
    }
    macro["model_vs_domain_pct_points"] = macro["model_pct"] - macro["domain_fixed_pct"]
    macro["capture_vs_domain"] = (
        (macro["model_pct"] - macro["domain_fixed_pct"])
        / (macro["oracle_pct"] - macro["domain_fixed_pct"])
        if macro["oracle_pct"] > macro["domain_fixed_pct"]
        else 0.0
    )
    diffs = [row["model_vs_domain_pct_points"] for row in rows]
    rng = random.Random(args.seed)
    boot = [mean([rng.choice(diffs) for _ in diffs]) for _ in range(1000)]
    macro["model_vs_domain_ci95_low"] = percentile(boot, 0.025)
    macro["model_vs_domain_ci95_high"] = percentile(boot, 0.975)

    report = {
        "rows": rows,
        "macro": macro,
        "features": feature_names,
        "actions": actions,
        "decision": "model_beats_fixed" if macro["model_vs_domain_ci95_low"] > 0 else "no_model_gain",
    }
    with open(os.path.join(args.root_dir, args.out), "w", encoding="utf-8") as handle:
        json.dump(report, handle, indent=2)
    print(
        f"runs={macro['runs']} states={macro['states']} "
        f"model={macro['model_pct']:+.2f}% "
        f"domain={macro['domain_fixed_pct']:+.2f}% "
        f"oracle={macro['oracle_pct']:+.2f}% "
        f"delta={macro['model_vs_domain_pct_points']:+.2f}pp "
        f"capture={macro['capture_vs_domain']:.1%} "
        f"CI=[{macro['model_vs_domain_ci95_low']:+.2f},"
        f"{macro['model_vs_domain_ci95_high']:+.2f}]"
    )
    print(f"decision: {report['decision']}")
    print(f"wrote {args.out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
