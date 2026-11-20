#!/usr/bin/env python3
"""Case-based (k-NN) baseline for the strategic action dataset.

For each held-out state, find the k nearest training states in the compact
state-card feature space, average each action's measured gain across those
neighbours (distance-weighted), and choose the best action. This tests whether
the state card has *local* structure before adding a neural model.

Usage:
    python3 experiments/learned-search/knn_actions.py \
      --data-dir experiments/learned-search/data \
      --decisions-pattern 'production-strategic-*/*action-decisions-*.jsonl'

Runs leave-one-run-out by default.
"""

from __future__ import annotations

import argparse
import glob
import json
import os
import sys

import numpy as np
import pandas as pd

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from baseline_actions import (  # noqa: E402
    ACTION_TYPES,
    aggregate_records,
    evaluate_choice,
    load_jsonl,
    numeric_feature_columns,
)


def prepare_state_matrix(
    train_states: pd.DataFrame, test_states: pd.DataFrame, relative_only: bool
) -> tuple[np.ndarray, np.ndarray, list[str]]:
    feature_columns = numeric_feature_columns(
        train_states, relative_only=relative_only
    )
    feature_columns = [
        column
        for column in feature_columns
        if column in test_states.columns
    ]
    x_train = (
        train_states[feature_columns]
        .apply(pd.to_numeric, errors="coerce")
        .fillna(0.0)
        .to_numpy(dtype=np.float64)
    )
    x_test = (
        test_states[feature_columns]
        .apply(pd.to_numeric, errors="coerce")
        .fillna(0.0)
        .to_numpy(dtype=np.float64)
    )
    mean = x_train.mean(axis=0)
    std = x_train.std(axis=0)
    std[std < 1e-6] = 1.0
    return (x_train - mean) / std, (x_test - mean) / std, feature_columns


def choose_knn(
    train_states: pd.DataFrame,
    test_states: pd.DataFrame,
    actions: pd.DataFrame,
    k: int,
    relative_only: bool,
    shrinkage: float = 0.0,
    risk_beta: float = 0.0,
) -> pd.DataFrame:
    x_train, x_test, _ = prepare_state_matrix(
        train_states, test_states, relative_only
    )
    train_state_ids = train_states["state_id"].to_numpy()
    action_gain = {
        (row.state_id, row.action_type): float(row.gain_mean)
        for row in actions.itertuples()
    }
    action_std = {
        (row.state_id, row.action_type): float(
            getattr(row, "gain_std", 0.0) or 0.0
        )
        for row in actions.itertuples()
    }
    train_state_id_set = set(train_state_ids)
    global_gain_rows = actions[
        actions["state_id"].isin(train_state_id_set)
    ]
    global_gain = {
        action_type: float(group["gain_mean"].mean())
        for action_type, group in global_gain_rows.groupby("action_type")
    }

    chosen_rows: list[dict[str, object]] = []
    for index, test_state in enumerate(test_states.itertuples()):
        distances = np.linalg.norm(x_train - x_test[index], axis=1)
        order = np.argsort(distances)[: min(k, len(distances))]
        neighbour_ids = train_state_ids[order]
        neighbour_distance = distances[order]
        weights = 1.0 / (neighbour_distance + 1e-6)

        gains: dict[str, float] = {}
        for action_type in ACTION_TYPES:
            values = []
            value_weights = []
            value_stds = []
            for neighbour_id, weight in zip(neighbour_ids, weights):
                value = action_gain.get((neighbour_id, action_type))
                if value is not None:
                    values.append(value)
                    value_weights.append(weight)
                    value_stds.append(
                        action_std.get((neighbour_id, action_type), 0.0)
                    )
            if not values:
                continue
            local_mean = float(np.average(values, weights=value_weights))
            if risk_beta > 0:
                # Total variance = within-state variance + spread of the
                # neighbour means. This penalises actions that are sometimes
                # great and sometimes zero, not just actions with a low mean.
                variances = [
                    std * std + (value - local_mean) ** 2
                    for value, std in zip(values, value_stds)
                ]
                local_std = float(
                    np.sqrt(np.average(variances, weights=value_weights))
                )
                local_mean -= risk_beta * local_std
            if shrinkage > 0:
                prior = global_gain.get(action_type, 0.0)
                gains[action_type] = (
                    len(values) * local_mean + shrinkage * prior
                ) / (len(values) + shrinkage)
            else:
                gains[action_type] = local_mean

        if not gains:
            action_type = "stop"
        else:
            action_type = max(gains, key=gains.get)
            if gains[action_type] <= 0 and "stop" in gains:
                action_type = "stop"

        chosen_rows.append(
            {
                "state_id": test_state.state_id,
                "action_type": action_type,
                "gain_mean": action_gain.get(
                    (test_state.state_id, action_type), 0.0
                ),
            }
        )
    return pd.DataFrame(chosen_rows)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--data-dir", default="experiments/learned-search/data")
    parser.add_argument(
        "--decisions-pattern",
        default="production-strategic-*/*action-decisions-*.jsonl",
    )
    parser.add_argument("--out", default="")
    parser.add_argument("--relative-only", action="store_true")
    parser.add_argument("--k", default="1,3,5,10")
    parser.add_argument(
        "--drop-actions",
        default="",
        help="comma-separated action types to exclude (e.g. repair)",
    )
    parser.add_argument(
        "--gain-field",
        default="gain",
        help="outcome field used as the label (gain, recovery_gain, recovery_best_gain)",
    )
    parser.add_argument(
        "--shrinkage",
        default="0",
        help="comma-separated local/global blend strengths (0 = raw k-NN)",
    )
    parser.add_argument(
        "--risk-beta",
        default="0",
        help="comma-separated risk penalties (score = mean - beta*std)",
    )
    args = parser.parse_args()

    pattern = os.path.join(args.data_dir, args.decisions_pattern)
    records = load_jsonl(pattern)
    if not records:
        print(f"no action decisions found at {pattern}")
        return 1

    states, actions, oracle = aggregate_records(
        records, gain_field=args.gain_field
    )
    if states.empty or actions.empty:
        print("no usable action outcomes")
        return 1
    drop_actions = {
        value.strip() for value in args.drop_actions.split(",") if value.strip()
    }
    if drop_actions:
        actions = actions[~actions["action_type"].isin(drop_actions)].copy()

    run_ids = sorted(states["run_id"].astype(str).unique())
    ks = [int(value) for value in args.k.split(",") if value.strip()]
    shrinkages = [
        float(value) for value in args.shrinkage.split(",") if value.strip()
    ]
    risk_betas = [
        float(value) for value in args.risk_beta.split(",") if value.strip()
    ]
    results: dict[str, object] = {
        "data_dir": args.data_dir,
        "decisions_pattern": args.decisions_pattern,
        "states": int(len(states)),
        "runs": run_ids,
        "relative_only": args.relative_only,
        "folds": {},
        "summary": {},
    }

    for held_out in run_ids:
        test_mask = states["run_id"].astype(str) == held_out
        train_states = states[~test_mask].copy()
        test_states = states[test_mask].copy()
        if train_states.empty or test_states.empty:
            continue

        fold: dict[str, object] = {
            "train_states": int(len(train_states)),
            "test_states": int(len(test_states)),
        }
        print(f"\nheld_out_run={held_out} test_states={len(test_states)}")
        for k in ks:
            for shrinkage in shrinkages:
                for risk_beta in risk_betas:
                    key = f"knn_k{k}_s{shrinkage:g}_b{risk_beta:g}"
                    chosen = choose_knn(
                        train_states,
                        test_states,
                        actions,
                        k=k,
                        relative_only=args.relative_only,
                        shrinkage=shrinkage,
                        risk_beta=risk_beta,
                    )
                    metrics = evaluate_choice(chosen, oracle, "action_type")
                    fold[key] = metrics
                    print(
                        f"  k={k} s={shrinkage:g} b={risk_beta:g}: "
                        f"top1={metrics['top1_accuracy']:.3f} "
                        f"gain={metrics['chosen_gain_mean']:.1f} "
                        f"regret={metrics['regret_mean']:.1f}"
                    )
        results["folds"][held_out] = fold

    # Aggregate across folds.
    summary: dict[str, dict[str, float]] = {}
    for k in ks:
        for shrinkage in shrinkages:
            for risk_beta in risk_betas:
                key = f"knn_k{k}_s{shrinkage:g}_b{risk_beta:g}"
                regrets = [
                    fold[key]["regret_mean"]
                    for fold in results["folds"].values()
                    if key in fold
                ]
                top1 = [
                    fold[key]["top1_accuracy"]
                    for fold in results["folds"].values()
                    if key in fold
                ]
                if regrets:
                    summary[key] = {
                        "mean_regret": float(np.mean(regrets)),
                        "mean_top1": float(np.mean(top1)),
                        "folds": len(regrets),
                    }
    results["summary"] = summary

    print("\nsummary:")
    for key, value in sorted(
        summary.items(), key=lambda item: item[1]["mean_regret"]
    ):
        print(
            f"  {key}: regret={value['mean_regret']:.1f} "
            f"top1={value['mean_top1']:.3f} folds={value['folds']}"
        )

    if args.out:
        os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
        with open(args.out, "w", encoding="utf-8") as handle:
            json.dump(results, handle, indent=2)
        print(f"\nwrote {args.out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
