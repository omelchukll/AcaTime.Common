#!/usr/bin/env python3
"""Contextual-bandit meta-controller for long-horizon strategic actions.

Offline supervised models (GBDT/k-NN) keep losing to always-continue because
the valuable action is rare and the state signal is weak. This script tests
the online alternative: a LinUCB bandit over `continue`, `targeted_lns`,
`perturb`, and `stop`, using the logged long-horizon rewards.

Evaluation is leave-one-run-out replay:
  - pretrain the bandit on the other runs with full feedback (all actions were
    measured by the counterfactual collector),
  - then process the held-out run's states in iteration order, choose an action
    with LinUCB, observe its logged recovery reward, and update only that arm.

This is still offline replay, but it tests the exploration mechanism that a
pure supervised policy lacks.

Usage:
    python3 experiments/learned-search/bandit_actions.py \
      --data-dir experiments/learned-search/data \
      --decisions-pattern 'production-longhorizon-s[0-9]*/action-decisions-*.jsonl' \
      --gain-field recovery_best_gain \
      --out experiments/learned-search/data/longhorizon-bandit12.json
"""

from __future__ import annotations

import argparse
import glob
import json
import os
import sys
from collections import defaultdict
from typing import Any

import numpy as np
import pandas as pd

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from baseline_actions import (  # noqa: E402
    ACTION_TYPES,
    aggregate_records,
    load_jsonl,
    numeric_feature_columns,
)

ACTIONS = ["continue", "targeted_lns", "perturb", "stop"]


class LinUCB:
    def __init__(self, n_features: int, alpha: float, l2: float):
        self.alpha = alpha
        self.A = {action: np.eye(n_features) * l2 for action in ACTIONS}
        self.b = {action: np.zeros(n_features) for action in ACTIONS}
        self.inv = {action: np.eye(n_features) / l2 for action in ACTIONS}

    def scores(self, x: np.ndarray) -> dict[str, float]:
        result = {}
        for action in ACTIONS:
            theta = self.inv[action] @ self.b[action]
            bonus = self.alpha * np.sqrt(max(0.0, x @ self.inv[action] @ x))
            result[action] = float(theta @ x + bonus)
        return result

    def update(self, action: str, x: np.ndarray, reward: float) -> None:
        self.A[action] += np.outer(x, x)
        self.b[action] += reward * x
        self.inv[action] = np.linalg.inv(self.A[action])


def build_state_matrix(
    train: pd.DataFrame, test: pd.DataFrame, relative_only: bool
) -> tuple[np.ndarray, np.ndarray, list[str]]:
    columns = numeric_feature_columns(train, relative_only=relative_only)
    columns = [column for column in columns if column in test.columns]
    x_train = (
        train[columns]
        .apply(pd.to_numeric, errors="coerce")
        .fillna(0.0)
        .to_numpy(dtype=float)
    )
    x_test = (
        test[columns]
        .apply(pd.to_numeric, errors="coerce")
        .fillna(0.0)
        .to_numpy(dtype=float)
    )
    mean = x_train.mean(axis=0)
    std = x_train.std(axis=0)
    std[std < 1e-6] = 1.0
    return (x_train - mean) / std, (x_test - mean) / std, columns


def evaluate_bandit(
    train_states: pd.DataFrame,
    test_states: pd.DataFrame,
    rewards: dict[tuple[str, str], float],
    alpha: float,
    l2: float,
    relative_only: bool,
    seed: int,
) -> dict[str, Any]:
    x_train, x_test, _ = build_state_matrix(
        train_states, test_states, relative_only
    )
    bandit = LinUCB(x_train.shape[1], alpha=alpha, l2=l2)

    # Pretrain with full feedback: the collector measured every action.
    for index, state in enumerate(train_states.itertuples()):
        x = x_train[index]
        for action in ACTIONS:
            reward = rewards.get((state.state_id, action))
            if reward is not None:
                bandit.update(action, x, reward)

    chosen_rewards: list[float] = []
    oracle_rewards: list[float] = []
    chosen_actions: list[str] = []
    for index, state in enumerate(
        test_states.sort_values("iteration").itertuples()
    ):
        available = {
            action: rewards[(state.state_id, action)]
            for action in ACTIONS
            if (state.state_id, action) in rewards
        }
        if not available:
            continue
        scores = bandit.scores(x_test[index])
        action = max(
            (name for name in scores if name in available),
            key=lambda name: scores[name],
        )
        reward = available[action]
        chosen_rewards.append(reward)
        oracle_rewards.append(max(available.values()))
        chosen_actions.append(action)
        bandit.update(action, x_test[index], reward)

    if not chosen_rewards:
        return {"states": 0}

    chosen = np.asarray(chosen_rewards)
    oracle = np.asarray(oracle_rewards)
    return {
        "states": len(chosen),
        "chosen_reward_mean": float(chosen.mean()),
        "oracle_reward_mean": float(oracle.mean()),
        "regret_mean": float((oracle - chosen).mean()),
        "chosen_median": float(np.median(chosen)),
        "action_counts": {
            action: chosen_actions.count(action) for action in ACTIONS
        },
    }


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--data-dir", default="experiments/learned-search/data")
    parser.add_argument(
        "--decisions-pattern",
        default="production-longhorizon-s[0-9]*/action-decisions-*.jsonl",
    )
    parser.add_argument("--gain-field", default="recovery_best_gain")
    parser.add_argument("--out", default="")
    parser.add_argument("--relative-only", action="store_true")
    parser.add_argument("--alpha", default="0.1,0.5,1.0,2.0")
    parser.add_argument("--l2", type=float, default=10.0)
    parser.add_argument("--seed", type=int, default=42)
    args = parser.parse_args()

    pattern = os.path.join(args.data_dir, args.decisions_pattern)
    records = load_jsonl(pattern)
    if not records:
        print(f"no records found at {pattern}")
        return 1
    states, actions, oracle = aggregate_records(
        records, gain_field=args.gain_field
    )
    if states.empty or actions.empty:
        print("no usable states/actions")
        return 1
    rewards = {
        (row.state_id, row.action_type): float(row.gain_mean)
        for row in actions.itertuples()
    }
    run_ids = sorted(states["run_id"].astype(str).unique())
    alphas = [float(value) for value in args.alpha.split(",") if value.strip()]
    print(
        f"states={len(states)} runs={len(run_ids)} "
        f"gain_field={args.gain_field} alphas={alphas}"
    )

    results: dict[str, Any] = {
        "data_dir": args.data_dir,
        "decisions_pattern": args.decisions_pattern,
        "states": len(states),
        "runs": run_ids,
        "gain_field": args.gain_field,
        "alpha": alphas,
        "folds": {},
        "summary": {},
    }

    for held_out in run_ids:
        train_states = states[states["run_id"].astype(str) != held_out].copy()
        test_states = states[states["run_id"].astype(str) == held_out].copy()
        if train_states.empty or test_states.empty:
            continue
        fold: dict[str, Any] = {}
        for alpha in alphas:
            key = f"linucb_alpha_{alpha:g}"
            fold[key] = evaluate_bandit(
                train_states,
                test_states,
                rewards,
                alpha=alpha,
                l2=args.l2,
                relative_only=args.relative_only,
                seed=args.seed,
            )
        results["folds"][held_out] = fold

    # Aggregate.
    for alpha in alphas:
        key = f"linucb_alpha_{alpha:g}"
        folds = [
            fold[key]
            for fold in results["folds"].values()
            if fold.get(key, {}).get("states", 0) > 0
        ]
        if not folds:
            continue
        results["summary"][key] = {
            "chosen_reward_mean": float(
                np.mean([f["chosen_reward_mean"] for f in folds])
            ),
            "oracle_reward_mean": float(
                np.mean([f["oracle_reward_mean"] for f in folds])
            ),
            "regret_mean": float(np.mean([f["regret_mean"] for f in folds])),
            "states": int(sum(f["states"] for f in folds)),
        }

    print("\nsummary (replay, mean across folds):")
    for key, value in sorted(
        results["summary"].items(), key=lambda item: item[1]["regret_mean"]
    ):
        print(
            f"  {key:20s} chosen={value['chosen_reward_mean']:8.1f} "
            f"oracle={value['oracle_reward_mean']:8.1f} "
            f"regret={value['regret_mean']:8.1f}"
        )

    # Fixed baselines on the same folds.
    fixed: dict[str, list[float]] = defaultdict(list)
    for held_out in run_ids:
        test_states = states[states["run_id"].astype(str) == held_out]
        for action in ACTIONS:
            values = [
                rewards[(state_id, action)]
                for state_id in test_states["state_id"]
                if (state_id, action) in rewards
            ]
            if values:
                fixed[f"always_{action}"].append(float(np.mean(values)))
    print("\nfixed baselines (mean reward):")
    for name, values in fixed.items():
        print(f"  {name:22s} {np.mean(values):8.1f}")

    if args.out:
        os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
        with open(args.out, "w", encoding="utf-8") as handle:
            json.dump(results, handle, indent=2)
        print(f"\nwrote {args.out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
