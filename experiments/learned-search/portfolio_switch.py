#!/usr/bin/env python3
"""Portfolio-switch decision layer: stay on the current portfolio vs switch.

The full strategic action set was hard to learn because `continue`, `perturb`,
and `switch_portfolio` all had high-variance outcomes. This script narrows the
decision to the single strongest lever observed in production: the portfolio
itself.

For every state we compare two equal-budget counterfactual arms:

    stay   = `continue` on the current portfolio
    switch = `switch_portfolio` to the alternative portfolio

The label is `switch` iff mean(switch_gain) > mean(stay_gain); ties stay. The
model predicts the delta and/or the switch probability. We evaluate with
leave-one-run-out and compare with always-stay, always-switch, random, and an
oracle.

Usage:
    python3 experiments/learned-search/portfolio_switch.py \
      --data-dir experiments/learned-search/data \
      --decisions-pattern 'production-strategic-cheap-s*/action-decisions-*.jsonl' \
      --out experiments/learned-search/data/portfolio-switch-cheap20.json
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
from sklearn.ensemble import (
    HistGradientBoostingClassifier,
    HistGradientBoostingRegressor,
)
from sklearn.metrics import accuracy_score, precision_score, recall_score
from sklearn.preprocessing import LabelEncoder

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from baseline_actions import (  # noqa: E402
    ACTION_TYPES,
    load_jsonl,
    state_features,
)

OUTCOME_COLUMNS = {
    "stay_gain",
    "switch_gain",
    "delta",
    "label",
    "oracle_gain",
    "oracle_delta",
    "stay_time",
    "switch_time",
    "stay_repeats",
    "switch_repeats",
    "stay_unassigned",
    "switch_unassigned",
}


def _mean(values: list[float]) -> float:
    return float(np.mean(values)) if values else 0.0


def build_rows(records: list[dict[str, Any]]) -> pd.DataFrame:
    rows: list[dict[str, Any]] = []
    for record in records:
        state = record.get("state") or {}
        by_type: dict[str, list[dict[str, Any]]] = defaultdict(list)
        for outcome in record.get("outcomes") or []:
            action = outcome.get("action") or {}
            by_type[str(action.get("type", ""))].append(outcome)
        if not by_type.get("continue") or not by_type.get("switch_portfolio"):
            continue

        stay = by_type["continue"]
        switch = by_type["switch_portfolio"]
        # Reject any arm that produced an incomplete schedule; its score is
        # not comparable (and the early ITC runs had this failure mode).
        if any(int(item.get("unassigned") or 0) > 0 for item in stay + switch):
            continue

        stay_gain = _mean([float(item.get("gain") or 0) for item in stay])
        switch_gain = _mean([float(item.get("gain") or 0) for item in switch])
        delta = switch_gain - stay_gain
        row = {
            "state_id": (
                f"{record.get('run_id', '')}:{record.get('snapshot_id', '')}:"
                f"{record.get('population_index', 0)}"
            ),
            "run_id": str(record.get("run_id", "")),
            "instance_id": str(record.get("instance_id", "")),
            "stay_gain": stay_gain,
            "switch_gain": switch_gain,
            "delta": delta,
            "label": "switch" if delta > 0 else "stay",
            "oracle_gain": max(stay_gain, switch_gain),
            "oracle_delta": max(0.0, delta),
            "stay_time": _mean([float(item.get("time_ms") or 0) for item in stay]),
            "switch_time": _mean(
                [float(item.get("time_ms") or 0) for item in switch]
            ),
            "stay_repeats": len(stay),
            "switch_repeats": len(switch),
            "stay_unassigned": int(stay[0].get("unassigned") or 0),
            "switch_unassigned": int(switch[0].get("unassigned") or 0),
        }
        row.update(state_features(state))
        rows.append(row)
    return pd.DataFrame(rows)


def feature_columns(frame: pd.DataFrame, relative_only: bool) -> list[str]:
    columns = [
        column
        for column in frame.columns
        if column not in OUTCOME_COLUMNS
        and column not in {"state_id", "run_id", "instance_id"}
        and pd.api.types.is_numeric_dtype(frame[column])
    ]
    if relative_only:
        columns = [
            column
            for column in columns
            if column
            not in {
                "score",
                "best_score",
                "base_score",
                "population_score_mean",
                "population_score_max",
                "population_score_min",
            }
        ]
    return columns


def evaluate_choice(
    frame: pd.DataFrame, chosen: np.ndarray, name: str
) -> dict[str, float]:
    chosen = np.asarray(chosen, dtype=bool)
    chosen_gain = np.where(
        chosen, frame["switch_gain"].to_numpy(), frame["stay_gain"].to_numpy()
    )
    stay_gain = frame["stay_gain"].to_numpy()
    oracle_gain = frame["oracle_gain"].to_numpy()
    labels = (frame["label"].to_numpy() == "switch")
    return {
        "name": name,
        "states": int(len(frame)),
        "switch_rate": float(chosen.mean()),
        "accuracy": float((chosen == labels).mean()),
        "switch_precision": float(
            precision_score(labels, chosen, zero_division=0)
        ),
        "switch_recall": float(recall_score(labels, chosen, zero_division=0)),
        "chosen_gain_mean": float(chosen_gain.mean()),
        "stay_gain_mean": float(stay_gain.mean()),
        "gain_vs_stay_mean": float((chosen_gain - stay_gain).mean()),
        "gain_vs_stay_median": float(np.median(chosen_gain - stay_gain)),
        "oracle_gain_mean": float(oracle_gain.mean()),
        "regret_mean": float(np.mean(oracle_gain - chosen_gain)),
        "positive_choice_rate": float((chosen_gain > 0).mean()),
    }


def fit_fold(
    train: pd.DataFrame,
    test: pd.DataFrame,
    columns: list[str],
    seed: int,
    max_iter: int,
    max_leaf_nodes: int,
    min_samples_leaf: int,
    learning_rate: float,
) -> dict[str, Any]:
    x_train = train[columns].apply(pd.to_numeric, errors="coerce").fillna(0.0)
    x_test = test[columns].apply(pd.to_numeric, errors="coerce").fillna(0.0)
    y_label = (train["label"].to_numpy() == "switch").astype(int)
    y_delta = train["delta"].to_numpy(dtype=float)

    results: dict[str, Any] = {}
    majority_switch = bool(y_label.mean() > 0.5)
    results["majority"] = evaluate_choice(
        test, np.full(len(test), majority_switch), "majority"
    )

    classifier = HistGradientBoostingClassifier(
        max_iter=max_iter,
        learning_rate=learning_rate,
        max_leaf_nodes=max_leaf_nodes,
        min_samples_leaf=min_samples_leaf,
        l2_regularization=1.0,
        random_state=seed,
    )
    classifier.fit(x_train.to_numpy(dtype=float), y_label)
    probability = classifier.predict_proba(x_test.to_numpy(dtype=float))[:, 1]
    results["classifier_05"] = evaluate_choice(
        test, probability >= 0.5, "classifier_05"
    )
    results["classifier_04"] = evaluate_choice(
        test, probability >= 0.4, "classifier_04"
    )
    results["classifier_06"] = evaluate_choice(
        test, probability >= 0.6, "classifier_06"
    )
    results["classifier_07"] = evaluate_choice(
        test, probability >= 0.7, "classifier_07"
    )
    results["classifier_08"] = evaluate_choice(
        test, probability >= 0.8, "classifier_08"
    )
    results["classifier_09"] = evaluate_choice(
        test, probability >= 0.9, "classifier_09"
    )

    regressor = HistGradientBoostingRegressor(
        max_iter=max_iter,
        learning_rate=learning_rate,
        max_leaf_nodes=max_leaf_nodes,
        min_samples_leaf=min_samples_leaf,
        l2_regularization=1.0,
        random_state=seed,
    )
    regressor.fit(x_train.to_numpy(dtype=float), y_delta)
    predicted_delta = regressor.predict(x_test.to_numpy(dtype=float))
    results["regressor_0"] = evaluate_choice(
        test, predicted_delta > 0.0, "regressor_0"
    )
    results["regressor_100"] = evaluate_choice(
        test, predicted_delta > 100.0, "regressor_100"
    )
    results["regressor_500"] = evaluate_choice(
        test, predicted_delta > 500.0, "regressor_500"
    )
    results["regressor_1000"] = evaluate_choice(
        test, predicted_delta > 1000.0, "regressor_1000"
    )
    results["regressor_2000"] = evaluate_choice(
        test, predicted_delta > 2000.0, "regressor_2000"
    )

    # k-NN on standardised state features (regression of delta).
    mean = x_train.mean(axis=0)
    std = x_train.std(axis=0)
    std[std < 1e-6] = 1.0
    train_scaled = ((x_train - mean) / std).to_numpy(dtype=float)
    test_scaled = ((x_test - mean) / std).to_numpy(dtype=float)
    train_delta = train["delta"].to_numpy(dtype=float)
    for k in [5, 10, 15, 20]:
        chosen = np.zeros(len(test), dtype=bool)
        for index in range(len(test)):
            distances = np.linalg.norm(train_scaled - test_scaled[index], axis=1)
            order = np.argsort(distances)[: min(k, len(distances))]
            chosen[index] = float(np.mean(train_delta[order])) > 0
        results[f"knn_delta_{k}"] = evaluate_choice(
            test, chosen, f"knn_delta_{k}"
        )

    return results


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--data-dir", default="experiments/learned-search/data")
    parser.add_argument(
        "--decisions-pattern",
        default="production-strategic-cheap-s*/action-decisions-*.jsonl",
    )
    parser.add_argument("--out", default="")
    parser.add_argument("--relative-only", action="store_true")
    parser.add_argument("--max-iter", type=int, default=200)
    parser.add_argument("--max-leaf-nodes", type=int, default=15)
    parser.add_argument("--min-samples-leaf", type=int, default=20)
    parser.add_argument("--learning-rate", type=float, default=0.05)
    parser.add_argument("--seed", type=int, default=42)
    args = parser.parse_args()

    pattern = os.path.join(args.data_dir, args.decisions_pattern)
    records = load_jsonl(pattern)
    if not records:
        print(f"no decisions found at {pattern}")
        return 1
    frame = build_rows(records)
    if frame.empty:
        print("no states with both continue and switch_portfolio arms")
        return 1
    columns = feature_columns(frame, args.relative_only)
    if not columns:
        print("no numeric features")
        return 1

    print(
        f"states={len(frame)} runs={frame['run_id'].nunique()} "
        f"features={len(columns)} "
        f"switch_rate={(frame['label'] == 'switch').mean():.1%} "
        f"mean_delta={frame['delta'].mean():.1f} "
        f"median_delta={frame['delta'].median():.1f}"
    )

    run_ids = sorted(frame["run_id"].astype(str).unique())
    fold_results: dict[str, dict[str, Any]] = {}
    for held_out in run_ids:
        train = frame[frame["run_id"].astype(str) != held_out].copy()
        test = frame[frame["run_id"].astype(str) == held_out].copy()
        if train.empty or test.empty:
            continue
        results = fit_fold(
            train,
            test,
            columns,
            seed=args.seed,
            max_iter=args.max_iter,
            max_leaf_nodes=args.max_leaf_nodes,
            min_samples_leaf=args.min_samples_leaf,
            learning_rate=args.learning_rate,
        )
        fold_results[held_out] = results
        print(
            f"\nheld_out={held_out} test={len(test)} "
            f"switch_rate={(test['label'] == 'switch').mean():.1%} "
            f"delta={test['delta'].mean():.1f}"
        )
        for name in [
            "majority",
            "classifier_06",
            "classifier_08",
            "regressor_500",
            "regressor_1000",
            "knn_delta_10",
            "knn_delta_15",
        ]:
            result = results[name]
            print(
                f"  {name:16s} acc={result['accuracy']:.3f} "
                f"gain_vs_stay={result['gain_vs_stay_mean']:8.1f} "
                f"regret={result['regret_mean']:8.1f} "
                f"switch={result['switch_rate']:.2f}"
            )

    # Aggregate metrics across folds.
    summary: dict[str, dict[str, float]] = {}
    for held_out, results in fold_results.items():
        for name, result in results.items():
            bucket = summary.setdefault(name, defaultdict(list))
            for key in [
                "accuracy",
                "switch_rate",
                "gain_vs_stay_mean",
                "regret_mean",
                "switch_precision",
                "switch_recall",
            ]:
                bucket[key].append(result[key])
    summary_out: dict[str, dict[str, float]] = {}
    for name, values in summary.items():
        summary_out[name] = {
            key: float(np.mean(value)) for key, value in values.items()
        }
        summary_out[name]["folds"] = float(len(values["accuracy"]))

    print("\nsummary (mean across folds):")
    for name, value in sorted(
        summary_out.items(), key=lambda item: -item[1]["gain_vs_stay_mean"]
    ):
        print(
            f"  {name:18s} acc={value['accuracy']:.3f} "
            f"gain_vs_stay={value['gain_vs_stay_mean']:8.1f} "
            f"regret={value['regret_mean']:8.1f} "
            f"switch={value['switch_rate']:.2f} "
            f"folds={int(value['folds'])}"
        )

    if args.out:
        os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
        with open(args.out, "w", encoding="utf-8") as handle:
            json.dump(
                {
                    "data_dir": args.data_dir,
                    "decisions_pattern": args.decisions_pattern,
                    "states": len(frame),
                    "runs": run_ids,
                    "features": columns,
                    "relative_only": args.relative_only,
                    "summary": summary_out,
                    "folds": {
                        run: {
                            name: result
                            for name, result in results.items()
                        }
                        for run, results in fold_results.items()
                    },
                },
                handle,
                indent=2,
            )
        print(f"\nwrote {args.out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
