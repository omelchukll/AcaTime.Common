#!/usr/bin/env python3
"""Candidate-level ranker for targeted LNS neighbourhoods.

The global action selector failed because it had 4–6 heterogeneous labels per
state. This script works one level down: each state has 8–12 concrete series
sets, all repaired by the same targeted-LNS action. The model ranks those
candidates; the exact solver verifies the top-k and keeps the best.

Usage:
    python3 experiments/learned-search/candidate_ranker.py \
      --data-dir experiments/learned-search/data \
      --pattern 'candidate-v1-s[1-6]/candidate-decisions-*.jsonl' \
      --out experiments/learned-search/data/candidate-ranker-v1.json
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

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from baseline_actions import state_features  # noqa: E402

LABEL_COLUMNS = {
    "gain",
    "recovery_gain",
    "recovery_best_gain",
    "time_ms",
    "recovery_time_ms",
    "total_time_ms",
    "changed_count",
    "accepted",
    "recovered",
    "unassigned",
}

ID_COLUMNS = {
    "state_id",
    "run_id",
    "snapshot_id",
    "candidate_id",
    "candidate_source",
    "iteration",
}


def load_candidate_rows(pattern: str) -> pd.DataFrame:
    rows: list[dict[str, Any]] = []
    for path in sorted(glob.glob(pattern, recursive=True)):
        with open(path, "r", encoding="utf-8") as handle:
            for line in handle:
                line = line.strip()
                if not line:
                    continue
                record = json.loads(line)
                state = record.get("state") or {}
                base = {
                    "state_id": (
                        f"{record.get('run_id', '')}:{record.get('snapshot_id', '')}:"
                        f"{record.get('population_index', 0)}"
                    ),
                    "run_id": str(record.get("run_id", "")),
                    "snapshot_id": str(record.get("snapshot_id", "")),
                    "iteration": float(record.get("iteration") or 0),
                }
                base.update(state_features(state))
                hotspots = state.get("hotspots") or []
                for candidate in record.get("candidates") or []:
                    spec = candidate.get("candidate") or {}
                    features = spec.get("features") or {}
                    series_keys = set(spec.get("series_keys") or [])
                    overlap = [
                        hotspot
                        for hotspot in hotspots
                        if hotspot.get("rule_id")
                        and series_keys
                        & set(hotspot.get("series_keys") or [])
                    ]
                    row = {
                        **base,
                        "candidate_id": spec.get("candidate_id", ""),
                        "candidate_source": spec.get("source", "unknown"),
                        "candidate_series_count": len(
                            spec.get("series_ids") or []
                        ),
                        "candidate_rule_overlap_count": len(overlap),
                        "candidate_rule_overlap_delta_sum": sum(
                            float(hotspot.get("rule_delta") or 0)
                            for hotspot in overlap
                        ),
                        "candidate_rule_overlap_weight_max": max(
                            [float(hotspot.get("weight") or 0) for hotspot in overlap]
                            or [0.0]
                        ),
                        "gain": float(candidate.get("gain") or 0),
                        "recovery_gain": float(
                            candidate.get("recovery_gain") or 0
                        ),
                        "recovery_best_gain": float(
                            candidate.get("recovery_best_gain") or 0
                        ),
                        "time_ms": float(candidate.get("time_ms") or 0),
                        "recovery_time_ms": float(
                            candidate.get("recovery_time_ms") or 0
                        ),
                        "total_time_ms": float(
                            candidate.get("total_time_ms") or 0
                        ),
                        "changed_count": float(
                            candidate.get("changed_count") or 0
                        ),
                        "accepted": 1.0 if candidate.get("accepted") else 0.0,
                        "recovered": 1.0 if candidate.get("recovered") else 0.0,
                        "unassigned": float(candidate.get("unassigned") or 0),
                    }
                    for key in [
                        "series_count",
                        "domain_mean",
                        "domain_min",
                        "heat_mean",
                        "conflict_mean",
                        "structural_mean",
                        "low_days_count",
                        "teacher_count",
                        "group_count",
                        "rule_weight_max",
                        "rule_delta_sum",
                    ]:
                        row[f"candidate_{key}"] = float(features.get(key) or 0)
                    for source in [
                        "rule_hotspot",
                        "structural_hotspot",
                        "random_related",
                    ]:
                        row[f"candidate_source_{source}"] = (
                            1.0 if spec.get("source") == source else 0.0
                        )
                    rows.append(row)
    return pd.DataFrame(rows)


def feature_columns(frame: pd.DataFrame) -> list[str]:
    return [
        column
        for column in frame.columns
        if column not in LABEL_COLUMNS
        and column not in ID_COLUMNS
        and pd.api.types.is_numeric_dtype(frame[column])
    ]


def evaluate_ranking(
    test: pd.DataFrame,
    score_column: str,
    top_k: int,
) -> dict[str, float]:
    chosen_gains: list[float] = []
    oracle_gains: list[float] = []
    hits = 0
    states = 0
    for _, group in test.groupby("state_id", sort=False):
        ordered = group.sort_values(score_column, ascending=False)
        top = ordered.head(top_k)
        chosen = float(top["recovery_best_gain"].max())
        oracle = float(group["recovery_best_gain"].max())
        chosen_gains.append(chosen)
        oracle_gains.append(oracle)
        hits += int(chosen > 0)
        states += 1
    return {
        "states": states,
        "top_k": top_k,
        "chosen_gain_mean": float(np.mean(chosen_gains)) if states else 0.0,
        "oracle_gain_mean": float(np.mean(oracle_gains)) if states else 0.0,
        "regret_mean": (
            float(np.mean(np.array(oracle_gains) - np.array(chosen_gains)))
            if states
            else 0.0
        ),
        "hit_rate": hits / states if states else 0.0,
    }


def evaluate_fixed(
    test: pd.DataFrame, column: str, value: Any, top_k: int = 1
) -> dict[str, float]:
    subset = test[test[column] == value]
    if subset.empty:
        return {"states": 0}
    chosen_gains = []
    oracle_gains = []
    for _, group in test.groupby("state_id", sort=False):
        candidates = group[group[column] == value]
        if candidates.empty:
            chosen = 0.0
        else:
            chosen = float(candidates["recovery_best_gain"].max())
        chosen_gains.append(chosen)
        oracle_gains.append(float(group["recovery_best_gain"].max()))
    return {
        "states": len(chosen_gains),
        "chosen_gain_mean": float(np.mean(chosen_gains)),
        "oracle_gain_mean": float(np.mean(oracle_gains)),
        "regret_mean": float(
            np.mean(np.array(oracle_gains) - np.array(chosen_gains))
        ),
        "hit_rate": float(np.mean(np.array(chosen_gains) > 0)),
    }


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--data-dir", default="experiments/learned-search/data")
    parser.add_argument(
        "--pattern",
        default="candidate-v1-s[1-6]/candidate-decisions-*.jsonl",
    )
    parser.add_argument("--out", default="")
    parser.add_argument("--max-iter", type=int, default=300)
    parser.add_argument("--max-leaf-nodes", type=int, default=15)
    parser.add_argument("--min-samples-leaf", type=int, default=10)
    parser.add_argument("--learning-rate", type=float, default=0.05)
    parser.add_argument("--seed", type=int, default=42)
    args = parser.parse_args()

    pattern = os.path.join(args.data_dir, args.pattern)
    frame = load_candidate_rows(pattern)
    if frame.empty:
        print(f"no candidate decisions found at {pattern}")
        return 1
    columns = feature_columns(frame)
    if not columns:
        print("no numeric candidate features")
        return 1

    print(
        f"candidate rows={len(frame)} states={frame['state_id'].nunique()} "
        f"runs={frame['run_id'].nunique()} features={len(columns)} "
        f"positive={(frame['recovery_best_gain'] > 0).mean():.1%}"
    )

    run_ids = sorted(frame["run_id"].unique())
    folds: dict[str, Any] = {}
    for held_out in run_ids:
        train = frame[frame["run_id"] != held_out].copy()
        test = frame[frame["run_id"] == held_out].copy()
        if train.empty or test.empty:
            continue

        x_train = train[columns].apply(pd.to_numeric, errors="coerce").fillna(0.0)
        x_test = test[columns].apply(pd.to_numeric, errors="coerce").fillna(0.0)
        y_train = train["recovery_best_gain"].to_numpy(dtype=float)
        y_positive = (y_train > 0).astype(int)

        regressor = HistGradientBoostingRegressor(
            max_iter=args.max_iter,
            learning_rate=args.learning_rate,
            max_leaf_nodes=args.max_leaf_nodes,
            min_samples_leaf=args.min_samples_leaf,
            l2_regularization=1.0,
            random_state=args.seed,
        )
        regressor.fit(x_train.to_numpy(dtype=float), y_train)
        test = test.copy()
        test["predicted_gain"] = regressor.predict(
            x_test.to_numpy(dtype=float)
        )

        classifier = HistGradientBoostingClassifier(
            max_iter=args.max_iter,
            learning_rate=args.learning_rate,
            max_leaf_nodes=args.max_leaf_nodes,
            min_samples_leaf=args.min_samples_leaf,
            l2_regularization=1.0,
            random_state=args.seed,
        )
        classifier.fit(x_train.to_numpy(dtype=float), y_positive)
        test["predicted_positive"] = classifier.predict_proba(
            x_test.to_numpy(dtype=float)
        )[:, 1]

        fold: dict[str, Any] = {
            "held_out": held_out,
            "train_rows": len(train),
            "test_rows": len(test),
            "test_states": test["state_id"].nunique(),
        }
        fold["regressor_top1"] = evaluate_ranking(test, "predicted_gain", 1)
        fold["regressor_top3"] = evaluate_ranking(test, "predicted_gain", 3)
        fold["classifier_top1"] = evaluate_ranking(
            test, "predicted_positive", 1
        )
        fold["classifier_top3"] = evaluate_ranking(
            test, "predicted_positive", 3
        )
        fold["first_candidate"] = evaluate_fixed(
            test, "candidate_id", sorted(test["candidate_id"].unique())[0]
        )
        fold["rule_hotspot"] = evaluate_fixed(
            test, "candidate_source", "rule_hotspot"
        )
        fold["random_related"] = evaluate_fixed(
            test, "candidate_source", "random_related"
        )
        fold["all_candidates_top3"] = evaluate_ranking(
            test, "recovery_best_gain", 3
        )
        folds[held_out] = fold
        print(
            f"\nheld_out={held_out} states={fold['test_states']} "
            f"reg_top1={fold['regressor_top1']['chosen_gain_mean']:.0f} "
            f"reg_top3={fold['regressor_top3']['chosen_gain_mean']:.0f} "
            f"rule={fold['rule_hotspot']['chosen_gain_mean']:.0f} "
            f"oracle={fold['regressor_top1']['oracle_gain_mean']:.0f}"
        )

    summary: dict[str, dict[str, float]] = {}
    for key in [
        "regressor_top1",
        "regressor_top3",
        "classifier_top1",
        "classifier_top3",
        "rule_hotspot",
        "random_related",
        "all_candidates_top3",
    ]:
        values = [fold[key] for fold in folds.values() if key in fold]
        if not values:
            continue
        summary[key] = {
            "chosen_gain_mean": float(
                np.mean([value["chosen_gain_mean"] for value in values])
            ),
            "oracle_gain_mean": float(
                np.mean([value["oracle_gain_mean"] for value in values])
            ),
            "regret_mean": float(
                np.mean([value["regret_mean"] for value in values])
            ),
            "hit_rate": float(
                np.mean([value["hit_rate"] for value in values])
            ),
        }

    print("\nsummary (mean across folds):")
    for key, value in sorted(
        summary.items(), key=lambda item: -item[1]["chosen_gain_mean"]
    ):
        print(
            f"  {key:20s} chosen={value['chosen_gain_mean']:8.1f} "
            f"oracle={value['oracle_gain_mean']:8.1f} "
            f"regret={value['regret_mean']:8.1f} "
            f"hit={value['hit_rate']:.2f}"
        )

    if args.out:
        os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
        with open(args.out, "w", encoding="utf-8") as handle:
            json.dump(
                {
                    "pattern": pattern,
                    "candidate_rows": len(frame),
                    "states": int(frame["state_id"].nunique()),
                    "runs": run_ids,
                    "features": columns,
                    "summary": summary,
                    "folds": folds,
                },
                handle,
                indent=2,
            )
        print(f"\nwrote {args.out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
