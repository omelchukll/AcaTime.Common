#!/usr/bin/env python3
"""Evaluate a runtime gate over late-checkpoint continue/perturb labels.

The dataset is produced by `collect_checkpoints.py`: at each late checkpoint
the exact solver measures `continue` and `perturb` on clones, including a
recovery horizon. The gate decides which of the two actions to run *instead
of* trying both, so its value is the action-selection gain over always-continue.

Usage:
    python3 experiments/learned-search/runtime_gate.py \
      --root experiments/learned-search/data/runtime-checkpoints \
      --out experiments/learned-search/data/runtime-gate.json
"""

from __future__ import annotations

import argparse
import glob
import json
import os
from collections import defaultdict
from typing import Any

import numpy as np
import pandas as pd
from sklearn.ensemble import HistGradientBoostingRegressor, RandomForestRegressor
from sklearn.linear_model import Ridge


def mean(values: list[float]) -> float:
    return float(np.mean(values)) if values else 0.0


def median(values: list[float]) -> float:
    return float(np.median(values)) if values else 0.0


def state_features(state: dict[str, Any]) -> dict[str, float]:
    score = float(state.get("score") or 0)
    best = float(state.get("best_score") or 0)
    base = float(state.get("base_score") or 0)
    elapsed = float(state.get("elapsed_ms") or 0) / 1000.0
    remaining = float(state.get("remaining_ms") or 0) / 1000.0
    total = max(1.0, elapsed + remaining)
    features: dict[str, float] = {
        "iteration": float(state.get("iteration") or 0),
        "stagnation": float(state.get("stagnation") or 0),
        "elapsed_s": elapsed,
        "remaining_s": remaining,
        "elapsed_fraction": elapsed / total,
        "score": score,
        "best_score": best,
        "base_score": base,
        "score_minus_best": score - best,
        "score_over_base": score / max(1.0, base),
        "population": float(len(state.get("population") or [])),
    }

    top = state.get("top_series") or []
    for key in ("heat", "domain_size", "conflict_degree", "structural_score"):
        values = [
            float(item[key])
            for item in top
            if isinstance(item, dict) and isinstance(item.get(key), (int, float))
        ]
        features[f"top_{key}_mean"] = mean(values)
        features[f"top_{key}_max"] = max(values) if values else 0.0
    features["top_low_days"] = float(
        sum(1 for item in top if isinstance(item, dict) and item.get("is_low_days_danger"))
    )

    hotspots = state.get("hotspots") or []
    features["hotspot_count"] = float(len(hotspots))
    for key in ("weight", "rule_delta", "series_count", "series_domain_mean",
                "series_domain_min", "series_heat_mean", "series_low_days_count"):
        values = [
            float(item[key])
            for item in hotspots
            if isinstance(item, dict) and isinstance(item.get(key), (int, float))
        ]
        features[f"hotspot_{key}_mean"] = mean(values)
        features[f"hotspot_{key}_max"] = max(values) if values else 0.0
    features["hotspot_rule108"] = float(
        sum(1 for item in hotspots if isinstance(item, dict) and item.get("rule_id") == 108)
    )
    features["hotspot_rule107"] = float(
        sum(1 for item in hotspots if isinstance(item, dict) and item.get("rule_id") == 107)
    )

    recent = state.get("recent_ops") or []
    rewards = [
        float(item.get("reward") or 0)
        for item in recent
        if isinstance(item, dict)
    ]
    times = [
        float(item.get("milliseconds") or 0)
        for item in recent
        if isinstance(item, dict)
    ]
    features.update(
        {
            "recent_n": float(len(recent)),
            "recent_reward_sum": float(sum(rewards)),
            "recent_reward_max": max(rewards) if rewards else 0.0,
            "recent_reward_last": rewards[0] if rewards else 0.0,
            "recent_ms_mean": mean(times),
            "recent_accept_rate": (
                float(sum(1 for item in recent if isinstance(item, dict) and item.get("accepted")))
                / max(1, len(recent))
            ),
        }
    )
    return features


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
                if "continue" not in by_type or "perturb" not in by_type:
                    continue
                state = payload.get("state") or {}
                cont = by_type["continue"]
                pert = by_type["perturb"]
                continue_gain = float(cont.get("recovery_best_gain") or 0)
                perturb_gain = float(pert.get("recovery_best_gain") or 0)
                rows.append(
                    {
                        "run_id": payload.get("run_id") or payload.get("snapshot_id"),
                        "snapshot_id": payload.get("snapshot_id"),
                        "iteration": payload.get("iteration"),
                        "continue_gain": continue_gain,
                        "perturb_gain": perturb_gain,
                        "delta": perturb_gain - continue_gain,
                        **state_features(state),
                    }
                )
    return pd.DataFrame(rows)


def fit_model(kind: str, x_train: np.ndarray, y_train: np.ndarray, seed: int):
    if kind == "hgb":
        model = HistGradientBoostingRegressor(
            max_iter=200,
            learning_rate=0.05,
            max_leaf_nodes=7,
            min_samples_leaf=3,
            l2_regularization=2.0,
            random_state=seed,
        )
    elif kind == "rf":
        model = RandomForestRegressor(
            n_estimators=200,
            max_depth=3,
            min_samples_leaf=3,
            random_state=seed,
            n_jobs=-1,
        )
    else:
        model = Ridge(alpha=10.0)
    model.fit(x_train, y_train)
    return model


def evaluate(frame: pd.DataFrame, model_kind: str, seed: int, threshold: float) -> dict[str, Any]:
    feature_columns = [
        column
        for column in frame.columns
        if column
        not in {
            "run_id",
            "snapshot_id",
            "iteration",
            "continue_gain",
            "perturb_gain",
            "delta",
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
            model_kind,
            train[feature_columns].fillna(0.0).to_numpy(dtype=float),
            train["delta"].to_numpy(dtype=float),
            seed,
        )
        predicted = model.predict(test[feature_columns].fillna(0.0).to_numpy(dtype=float))
        choose_perturb = predicted > threshold
        chosen = np.where(
            choose_perturb,
            test["perturb_gain"].to_numpy(dtype=float),
            test["continue_gain"].to_numpy(dtype=float),
        )
        always_continue = test["continue_gain"].to_numpy(dtype=float)
        always_perturb = test["perturb_gain"].to_numpy(dtype=float)
        oracle = np.maximum(always_continue, always_perturb)
        folds[held_out] = {
            "states": int(len(test)),
            "gate_gain": float(chosen.mean()),
            "continue_gain": float(always_continue.mean()),
            "perturb_gain": float(always_perturb.mean()),
            "oracle_gain": float(oracle.mean()),
            "gate_minus_continue": float(chosen.mean() - always_continue.mean()),
            "regret": float(oracle.mean() - chosen.mean()),
            "perturb_rate": float(choose_perturb.mean()),
            "states_perturb_chosen": int(choose_perturb.sum()),
        }

    gate_gains = [fold["gate_gain"] for fold in folds.values()]
    continue_gains = [fold["continue_gain"] for fold in folds.values()]
    perturb_gains = [fold["perturb_gain"] for fold in folds.values()]
    oracle_gains = [fold["oracle_gain"] for fold in folds.values()]
    wins = sum(
        1 for fold in folds.values() if fold["gate_minus_continue"] > 1e-9
    )
    ties = sum(
        1 for fold in folds.values() if abs(fold["gate_minus_continue"]) <= 1e-9
    )
    losses = len(folds) - wins - ties
    return {
        "model": model_kind,
        "threshold": threshold,
        "runs": len(folds),
        "states": int(len(frame)),
        "mean_gate_gain": mean(gate_gains),
        "mean_continue_gain": mean(continue_gains),
        "mean_perturb_gain": mean(perturb_gains),
        "mean_oracle_gain": mean(oracle_gains),
        "mean_gate_minus_continue": mean(
            [fold["gate_minus_continue"] for fold in folds.values()]
        ),
        "median_gate_minus_continue": median(
            [fold["gate_minus_continue"] for fold in folds.values()]
        ),
        "mean_regret": mean([fold["regret"] for fold in folds.values()]),
        "wins": wins,
        "ties": ties,
        "losses": losses,
        "folds": folds,
    }


def rule_metrics(frame: pd.DataFrame, rule: str) -> dict[str, Any]:
    if rule == "always_continue":
        choose = np.zeros(len(frame), dtype=bool)
    elif rule == "always_perturb":
        choose = np.ones(len(frame), dtype=bool)
    elif rule == "late_stagnation":
        choose = (frame["elapsed_s"] >= 30.0) & (frame["stagnation"] >= 15.0)
    elif rule == "zero_recent_reward":
        choose = frame["recent_reward_sum"] <= 0.0
    elif rule == "late_zero_reward":
        choose = (frame["elapsed_s"] >= 30.0) & (frame["recent_reward_sum"] <= 0.0)
    elif rule == "high_stagnation":
        choose = frame["stagnation"] >= 25.0
    else:
        raise ValueError(rule)
    chosen = np.where(
        choose.to_numpy() if hasattr(choose, "to_numpy") else choose,
        frame["perturb_gain"].to_numpy(dtype=float),
        frame["continue_gain"].to_numpy(dtype=float),
    )
    oracle = np.maximum(
        frame["continue_gain"].to_numpy(dtype=float),
        frame["perturb_gain"].to_numpy(dtype=float),
    )
    per_run = {}
    for run_id, group in frame.assign(_chosen=chosen, _oracle=oracle).groupby("run_id"):
        per_run[run_id] = {
            "states": int(len(group)),
            "gain": float(group["_chosen"].mean()),
            "continue": float(group["continue_gain"].mean()),
            "oracle": float(group["_oracle"].mean()),
            "perturb_rate": float(
                (
                    choose.to_numpy()[group.index]
                    if hasattr(choose, "to_numpy")
                    else choose[group.index]
                ).mean()
            ),
        }
    return {
        "rule": rule,
        "mean_gain": float(chosen.mean()),
        "mean_continue": float(frame["continue_gain"].mean()),
        "mean_perturb": float(frame["perturb_gain"].mean()),
        "mean_oracle": float(oracle.mean()),
        "mean_minus_continue": float(chosen.mean() - frame["continue_gain"].mean()),
        "perturb_rate": float(
            (
                choose.to_numpy()
                if hasattr(choose, "to_numpy")
                else choose
            ).mean()
        ),
        "runs": per_run,
    }


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument(
        "--root",
        default="experiments/learned-search/data/runtime-checkpoints",
    )
    parser.add_argument(
        "--out",
        default="experiments/learned-search/data/runtime-gate.json",
    )
    parser.add_argument("--seed", type=int, default=42)
    args = parser.parse_args()

    frame = load_rows(args.root)
    if frame.empty:
        print("no continue/perturb checkpoint rows found")
        return 1
    print(
        f"rows={len(frame)} runs={frame['run_id'].nunique()} "
        f"positive_delta={(frame['delta'] > 0).mean():.3f} "
        f"mean_delta={frame['delta'].mean():.1f} "
        f"median_delta={frame['delta'].median():.1f}"
    )
    print(
        f"mean continue={frame['continue_gain'].mean():.1f} "
        f"perturb={frame['perturb_gain'].mean():.1f} "
        f"oracle={np.maximum(frame['continue_gain'], frame['perturb_gain']).mean():.1f}"
    )

    results = {
        "rows": len(frame),
        "runs": int(frame["run_id"].nunique()),
        "positive_delta_rate": float((frame["delta"] > 0).mean()),
        "zero_delta_rate": float((frame["delta"] == 0).mean()),
        "mean_delta": float(frame["delta"].mean()),
        "median_delta": float(frame["delta"].median()),
        "rules": [],
        "models": [],
    }
    for rule in (
        "always_continue",
        "always_perturb",
        "late_stagnation",
        "zero_recent_reward",
        "late_zero_reward",
        "high_stagnation",
    ):
        result = rule_metrics(frame, rule)
        results["rules"].append(result)
        print(
            f"rule {rule:20s} gain={result['mean_gain']:8.1f} "
            f"continue={result['mean_continue']:8.1f} "
            f"perturb={result['mean_perturb']:8.1f} "
            f"oracle={result['mean_oracle']:8.1f} "
            f"delta={result['mean_minus_continue']:+8.1f} "
            f"rate={result['perturb_rate']:.2f}"
        )

    for kind in ("hgb", "rf", "ridge"):
        for threshold in (-500.0, -100.0, 0.0, 100.0, 500.0):
            result = evaluate(frame, kind, args.seed, threshold)
            results["models"].append(result)
            print(
                f"model {kind:6s} thr={threshold:+6.0f} "
                f"gain={result['mean_gate_gain']:8.1f} "
                f"continue={result['mean_continue_gain']:8.1f} "
                f"oracle={result['mean_oracle_gain']:8.1f} "
                f"delta={result['mean_gate_minus_continue']:+8.1f} "
                f"regret={result['mean_regret']:8.1f} "
                f"w/t/l={result['wins']}/{result['ties']}/{result['losses']}"
            )

    with open(args.out, "w", encoding="utf-8") as handle:
        json.dump(results, handle, indent=2)
    print(f"wrote {args.out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
