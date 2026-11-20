#!/usr/bin/env python3
"""Evaluate a multi-action runtime gate over late-checkpoint labels.

The collector measures `continue`, `perturb`, and `targeted_lns` on clones at
late checkpoints. This script compares fixed rules and learned multi-output
regressors under leave-one-run-out.

Usage:
    python3 experiments/learned-search/runtime_gate_multi.py \
      --root experiments/learned-search/data/runtime-checkpoints-3act \
      --out experiments/learned-search/data/runtime-gate-multi.json
"""

from __future__ import annotations

import argparse
import glob
import json
import os
from typing import Any

import numpy as np
import pandas as pd
from sklearn.ensemble import HistGradientBoostingRegressor, RandomForestRegressor
from sklearn.linear_model import Ridge
from sklearn.multioutput import MultiOutputRegressor
from sklearn.tree import DecisionTreeRegressor

from runtime_gate import mean, median, state_features


ACTIONS = ("continue", "perturb", "targeted_lns")


def load_rows(root: str) -> pd.DataFrame:
    rows: list[dict[str, Any]] = []
    pattern = os.path.join(root, "**", "action-decisions-*.jsonl")
    for path in sorted(glob.glob(pattern, recursive=True)):
        with open(path, encoding="utf-8") as handle:
            for line in handle:
                line = line.strip()
                if not line:
                    continue
                payload = json.loads(line)
                by_type = {
                    outcome["action"]["type"]: outcome
                    for outcome in payload.get("outcomes") or []
                }
                if not all(action in by_type for action in ACTIONS):
                    continue
                state = payload.get("state") or {}
                row = {
                    "run_id": payload.get("run_id") or payload.get("snapshot_id"),
                    "snapshot_id": payload.get("snapshot_id"),
                    "iteration": payload.get("iteration"),
                    **state_features(state),
                }
                for action in ACTIONS:
                    row[f"{action}_gain"] = float(
                        by_type[action].get("recovery_best_gain") or 0
                    )
                gains = [row[f"{action}_gain"] for action in ACTIONS]
                row["best_action"] = ACTIONS[int(np.argmax(gains))]
                row["best_gain"] = max(gains)
                rows.append(row)
    return pd.DataFrame(rows)


def chosen_gains(frame: pd.DataFrame, chosen: np.ndarray) -> np.ndarray:
    result = np.empty(len(frame), dtype=float)
    for index, action in enumerate(chosen):
        result[index] = frame.iloc[index][f"{action}_gain"]
    return result


def metrics(frame: pd.DataFrame, chosen: np.ndarray, name: str) -> dict[str, Any]:
    gains = chosen_gains(frame, chosen)
    always_continue = frame["continue_gain"].to_numpy(dtype=float)
    oracle = frame["best_gain"].to_numpy(dtype=float)
    per_run: dict[str, Any] = {}
    for run_id, group in frame.assign(_gain=gains, _continue=always_continue, _oracle=oracle).groupby("run_id"):
        per_run[run_id] = {
            "states": int(len(group)),
            "gain": float(group["_gain"].mean()),
            "continue": float(group["_continue"].mean()),
            "oracle": float(group["_oracle"].mean()),
        }
    return {
        "name": name,
        "mean_gain": float(gains.mean()),
        "mean_continue": float(always_continue.mean()),
        "mean_oracle": float(oracle.mean()),
        "mean_minus_continue": float(gains.mean() - always_continue.mean()),
        "mean_regret": float(oracle.mean() - gains.mean()),
        "wins": int(sum(1 for row in per_run.values() if row["gain"] > row["continue"] + 1e-9)),
        "ties": int(sum(1 for row in per_run.values() if abs(row["gain"] - row["continue"]) <= 1e-9)),
        "losses": int(sum(1 for row in per_run.values() if row["gain"] < row["continue"] - 1e-9)),
        "runs": per_run,
    }


def fixed_rule(frame: pd.DataFrame, name: str) -> np.ndarray:
    recent = frame["recent_reward_sum"].to_numpy(dtype=float)
    hotspots = frame["hotspot_count"].to_numpy(dtype=float)
    if name == "always_continue":
        return np.full(len(frame), "continue", dtype=object)
    if name == "always_perturb":
        return np.full(len(frame), "perturb", dtype=object)
    if name == "always_lns":
        return np.full(len(frame), "targeted_lns", dtype=object)
    if name == "zero_reward_lns_else_continue":
        return np.where(recent <= 0, "targeted_lns", "continue").astype(object)
    if name == "zero_reward_perturb_else_continue":
        return np.where(recent <= 0, "perturb", "continue").astype(object)
    if name == "zero_reward_lns_else_perturb":
        return np.where(recent <= 0, "targeted_lns", "perturb").astype(object)
    if name == "zero_reward_hotspot_lns_else_perturb":
        return np.where(
            recent <= 0,
            np.where(hotspots > 0, "targeted_lns", "perturb"),
            "continue",
        ).astype(object)
    if name == "zero_reward_hotspot_lns_else_perturb_no_continue":
        return np.where(
            hotspots > 0,
            "targeted_lns",
            np.where(recent <= 0, "perturb", "continue"),
        ).astype(object)
    raise ValueError(name)


def fit_model(kind: str, x_train: np.ndarray, y_train: np.ndarray, seed: int):
    if kind == "hgb":
        model = MultiOutputRegressor(
            HistGradientBoostingRegressor(
                max_iter=150,
                learning_rate=0.05,
                max_leaf_nodes=7,
                min_samples_leaf=3,
                l2_regularization=2.0,
                random_state=seed,
            )
        )
    elif kind == "rf":
        model = RandomForestRegressor(
            n_estimators=200,
            max_depth=3,
            min_samples_leaf=3,
            random_state=seed,
            n_jobs=-1,
        )
    elif kind == "dt":
        model = DecisionTreeRegressor(
            max_depth=3,
            min_samples_leaf=5,
            random_state=seed,
        )
    else:
        model = Ridge(alpha=10.0)
    model.fit(x_train, y_train)
    return model


def evaluate_model(frame: pd.DataFrame, kind: str, seed: int) -> dict[str, Any]:
    gain_columns = [f"{action}_gain" for action in ACTIONS]
    feature_columns = [
        column
        for column in frame.columns
        if column
        not in {
            "run_id",
            "snapshot_id",
            "iteration",
            "best_action",
            "best_gain",
            *gain_columns,
        }
        and pd.api.types.is_numeric_dtype(frame[column])
    ]
    runs = sorted(frame["run_id"].unique())
    folds: dict[str, Any] = {}
    for held_out in runs:
        train = frame[frame["run_id"] != held_out]
        test = frame[frame["run_id"] == held_out]
        if train.empty or test.empty:
            continue
        model = fit_model(
            kind,
            train[feature_columns].fillna(0.0).to_numpy(dtype=float),
            train[gain_columns].to_numpy(dtype=float),
            seed,
        )
        predicted = model.predict(test[feature_columns].fillna(0.0).to_numpy(dtype=float))
        chosen = np.asarray(ACTIONS, dtype=object)[np.argmax(predicted, axis=1)]
        gains = np.array(
            [test.iloc[index][f"{action}_gain"] for index, action in enumerate(chosen)],
            dtype=float,
        )
        continue_gains = test["continue_gain"].to_numpy(dtype=float)
        oracle = test["best_gain"].to_numpy(dtype=float)
        folds[held_out] = {
            "states": int(len(test)),
            "gain": float(gains.mean()),
            "continue": float(continue_gains.mean()),
            "oracle": float(oracle.mean()),
            "gain_minus_continue": float(gains.mean() - continue_gains.mean()),
            "regret": float(oracle.mean() - gains.mean()),
            "action_counts": {
                action: int((chosen == action).sum()) for action in ACTIONS
            },
        }
    return {
        "model": kind,
        "mean_gain": mean([fold["gain"] for fold in folds.values()]),
        "mean_continue": mean([fold["continue"] for fold in folds.values()]),
        "mean_oracle": mean([fold["oracle"] for fold in folds.values()]),
        "mean_minus_continue": mean(
            [fold["gain_minus_continue"] for fold in folds.values()]
        ),
        "mean_regret": mean([fold["regret"] for fold in folds.values()]),
        "wins": int(sum(1 for fold in folds.values() if fold["gain_minus_continue"] > 1e-9)),
        "ties": int(sum(1 for fold in folds.values() if abs(fold["gain_minus_continue"]) <= 1e-9)),
        "losses": int(sum(1 for fold in folds.values() if fold["gain_minus_continue"] < -1e-9)),
        "folds": folds,
    }


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument(
        "--root",
        default="experiments/learned-search/data/runtime-checkpoints-3act",
    )
    parser.add_argument(
        "--out",
        default="experiments/learned-search/data/runtime-gate-multi.json",
    )
    parser.add_argument("--seed", type=int, default=42)
    args = parser.parse_args()

    frame = load_rows(args.root)
    if frame.empty:
        print("no continue/perturb/targeted_lns rows found")
        return 1
    print(
        f"rows={len(frame)} runs={frame['run_id'].nunique()} "
        f"best_action_counts={frame['best_action'].value_counts().to_dict()}"
    )
    for action in ACTIONS:
        print(
            f"  {action:14s} mean={frame[f'{action}_gain'].mean():8.1f} "
            f"median={frame[f'{action}_gain'].median():8.1f} "
            f"best={frame[f'{action}_gain'].max():8.1f}"
        )
    print(f"  oracle         mean={frame['best_gain'].mean():8.1f}")

    results: dict[str, Any] = {
        "rows": len(frame),
        "runs": int(frame["run_id"].nunique()),
        "action_means": {
            action: float(frame[f"{action}_gain"].mean()) for action in ACTIONS
        },
        "oracle_mean": float(frame["best_gain"].mean()),
        "best_action_counts": {
            str(key): int(value) for key, value in frame["best_action"].value_counts().items()
        },
        "rules": [],
        "models": [],
    }

    for rule in (
        "always_continue",
        "always_perturb",
        "always_lns",
        "zero_reward_lns_else_continue",
        "zero_reward_perturb_else_continue",
        "zero_reward_lns_else_perturb",
        "zero_reward_hotspot_lns_else_perturb",
        "zero_reward_hotspot_lns_else_perturb_no_continue",
    ):
        chosen = fixed_rule(frame, rule)
        result = metrics(frame, chosen, rule)
        results["rules"].append(result)
        print(
            f"rule {rule:52s} gain={result['mean_gain']:8.1f} "
            f"continue={result['mean_continue']:8.1f} "
            f"oracle={result['mean_oracle']:8.1f} "
            f"delta={result['mean_minus_continue']:+8.1f} "
            f"regret={result['mean_regret']:8.1f} "
            f"w/t/l={result['wins']}/{result['ties']}/{result['losses']}"
        )

    for kind in ("hgb", "rf", "ridge", "dt"):
        result = evaluate_model(frame, kind, args.seed)
        results["models"].append(result)
        print(
            f"model {kind:6s} gain={result['mean_gain']:8.1f} "
            f"continue={result['mean_continue']:8.1f} "
            f"oracle={result['mean_oracle']:8.1f} "
            f"delta={result['mean_minus_continue']:+8.1f} "
            f"regret={result['mean_regret']:8.1f} "
            f"w/t/l={result['wins']}/{result['ties']}/{result['losses']}"
        )

    with open(args.out, "w", encoding="utf-8") as handle:
        json.dump(results, handle, indent=2)
    print(f"wrote {args.out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
