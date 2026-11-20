#!/usr/bin/env python3
"""Selective gate: run the reliable rule-hotspot repair or just continue.

The candidate ranker showed that the first rule-hotspot candidate is already
near-oracle (regret ~65 vs oracle, 83% hit rate). The remaining decision is
simpler and much more valuable:

    should we run that repair, or should we continue normal search?

Each candidate-decision record contains the repair outcomes and a paired
`continue` baseline at the same budget. This script trains a gate on the state
+ candidate features and evaluates leave-one-run-out.

Usage:
    python3 experiments/learned-search/candidate_gate.py \
      --data-dir experiments/learned-search/data \
      --pattern 'candidate-gate-s[1-6]/candidate-decisions-*.jsonl' \
      --out experiments/learned-search/data/candidate-gate-v1.json
"""

from __future__ import annotations

import argparse
import glob
import json
import os
import sys
from typing import Any

import numpy as np
import pandas as pd
from sklearn.ensemble import (
    HistGradientBoostingClassifier,
    HistGradientBoostingRegressor,
)

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from baseline_actions import state_features  # noqa: E402


def load_gate_rows(pattern: str) -> pd.DataFrame:
    rows: list[dict[str, Any]] = []
    for path in sorted(glob.glob(pattern, recursive=True)):
        with open(path, "r", encoding="utf-8") as handle:
            for line in handle:
                line = line.strip()
                if not line:
                    continue
                record = json.loads(line)
                state = record.get("state") or {}
                candidates = record.get("candidates") or []
                if not candidates:
                    continue

                rule = [
                    candidate
                    for candidate in candidates
                    if (candidate.get("candidate") or {}).get("source")
                    == "rule_hotspot"
                ]
                first = rule[0] if rule else candidates[0]
                spec = first.get("candidate") or {}
                features = spec.get("features") or {}
                repair_first = float(first.get("recovery_best_gain") or 0)
                repair_top2 = max(
                    [float(c.get("recovery_best_gain") or 0) for c in rule[:2]]
                    or [repair_first]
                )
                repair_best = max(
                    float(c.get("recovery_best_gain") or 0)
                    for c in candidates
                )
                continue_gain = float(
                    record.get("continue_recovery_best_gain") or 0
                )

                row = {
                    "state_id": (
                        f"{record.get('run_id', '')}:{record.get('snapshot_id', '')}:"
                        f"{record.get('population_index', 0)}"
                    ),
                    "run_id": str(record.get("run_id", "")),
                    "repair_first": repair_first,
                    "repair_top2": repair_top2,
                    "repair_best": repair_best,
                    "continue_gain": continue_gain,
                    "label": 1.0 if repair_top2 > continue_gain else 0.0,
                    "delta": repair_top2 - continue_gain,
                }
                row.update(state_features(state))
                row.update(
                    {
                        "cand_series_count": float(features.get("series_count") or 0),
                        "cand_domain_mean": float(features.get("domain_mean") or 0),
                        "cand_domain_min": float(features.get("domain_min") or 0),
                        "cand_heat_mean": float(features.get("heat_mean") or 0),
                        "cand_conflict_mean": float(features.get("conflict_mean") or 0),
                        "cand_structural_mean": float(features.get("structural_mean") or 0),
                        "cand_low_days": float(features.get("low_days_count") or 0),
                        "cand_teacher_count": float(features.get("teacher_count") or 0),
                        "cand_group_count": float(features.get("group_count") or 0),
                        "cand_rule_weight_max": float(features.get("rule_weight_max") or 0),
                        "cand_rule_delta_sum": float(features.get("rule_delta_sum") or 0),
                        "candidate_count": float(len(candidates)),
                        "candidate_rule_count": float(len(rule)),
                        "candidate_max_domain_mean": max(
                            float((c.get("candidate") or {}).get("features", {}).get("domain_mean") or 0)
                            for c in candidates
                        ),
                        "candidate_min_domain_min": min(
                            float((c.get("candidate") or {}).get("features", {}).get("domain_min") or 0)
                            for c in candidates
                        ),
                    }
                )
                rows.append(row)
    return pd.DataFrame(rows)


LABELS = {
    "repair_first",
    "repair_top2",
    "repair_best",
    "continue_gain",
    "label",
    "delta",
}
IDS = {"state_id", "run_id"}


def feature_columns(frame: pd.DataFrame) -> list[str]:
    return [
        column
        for column in frame.columns
        if column not in LABELS
        and column not in IDS
        and pd.api.types.is_numeric_dtype(frame[column])
    ]


def evaluate_gate(
    frame: pd.DataFrame, choose_repair: np.ndarray, repair_column: str
) -> dict[str, float]:
    choose_repair = np.asarray(choose_repair, dtype=bool)
    repair = frame[repair_column].to_numpy(dtype=float)
    cont = frame["continue_gain"].to_numpy(dtype=float)
    chosen = np.where(choose_repair, repair, cont)
    oracle = np.maximum(repair, cont)
    return {
        "states": int(len(frame)),
        "repair_rate": float(choose_repair.mean()),
        "accuracy": float(
            (choose_repair == frame["label"].to_numpy(dtype=bool)).mean()
        ),
        "chosen_gain_mean": float(chosen.mean()),
        "continue_gain_mean": float(cont.mean()),
        "repair_gain_mean": float(repair.mean()),
        "oracle_gain_mean": float(oracle.mean()),
        "gain_vs_continue_mean": float((chosen - cont).mean()),
        "gain_vs_continue_median": float(np.median(chosen - cont)),
        "regret_mean": float(np.mean(oracle - chosen)),
        "hit_rate": float((chosen > 0).mean()),
    }


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--data-dir", default="experiments/learned-search/data")
    parser.add_argument(
        "--pattern",
        default="candidate-gate-s[1-6]/candidate-decisions-*.jsonl",
    )
    parser.add_argument("--out", default="")
    parser.add_argument("--max-iter", type=int, default=300)
    parser.add_argument("--max-leaf-nodes", type=int, default=15)
    parser.add_argument("--min-samples-leaf", type=int, default=10)
    parser.add_argument("--learning-rate", type=float, default=0.05)
    parser.add_argument("--seed", type=int, default=42)
    args = parser.parse_args()

    pattern = os.path.join(args.data_dir, args.pattern)
    frame = load_gate_rows(pattern)
    if frame.empty:
        print(f"no gate records found at {pattern}")
        return 1
    columns = feature_columns(frame)
    if not columns:
        print("no numeric features")
        return 1

    print(
        f"states={len(frame)} runs={frame['run_id'].nunique()} "
        f"features={len(columns)} repair_rate={frame['label'].mean():.1%} "
        f"mean_delta={frame['delta'].mean():.1f}"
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
        y_label = train["label"].to_numpy(dtype=int)
        y_delta = train["delta"].to_numpy(dtype=float)

        classifier = HistGradientBoostingClassifier(
            max_iter=args.max_iter,
            learning_rate=args.learning_rate,
            max_leaf_nodes=args.max_leaf_nodes,
            min_samples_leaf=args.min_samples_leaf,
            l2_regularization=1.0,
            random_state=args.seed,
        )
        classifier.fit(x_train.to_numpy(dtype=float), y_label)
        probability = classifier.predict_proba(
            x_test.to_numpy(dtype=float)
        )[:, 1]

        regressor = HistGradientBoostingRegressor(
            max_iter=args.max_iter,
            learning_rate=args.learning_rate,
            max_leaf_nodes=args.max_leaf_nodes,
            min_samples_leaf=args.min_samples_leaf,
            l2_regularization=1.0,
            random_state=args.seed,
        )
        regressor.fit(x_train.to_numpy(dtype=float), y_delta)
        predicted_delta = regressor.predict(x_test.to_numpy(dtype=float))

        fold: dict[str, Any] = {
            "held_out": held_out,
            "train_states": len(train),
            "test_states": len(test),
        }
        fold["always_continue"] = evaluate_gate(
            test, np.zeros(len(test), dtype=bool), "repair_top2"
        )
        fold["always_repair"] = evaluate_gate(
            test, np.ones(len(test), dtype=bool), "repair_top2"
        )
        for threshold in [0.3, 0.4, 0.5, 0.6, 0.7]:
            fold[f"classifier_{threshold:g}"] = evaluate_gate(
                test, probability >= threshold, "repair_top2"
            )
        for threshold in [-500, 0, 100, 300]:
            fold[f"regressor_{threshold}"] = evaluate_gate(
                test, predicted_delta >= threshold, "repair_top2"
            )
        folds[held_out] = fold
        print(
            f"\nheld_out={held_out} test={len(test)} "
            f"repair_rate={test['label'].mean():.1%} "
            f"continue={fold['always_continue']['chosen_gain_mean']:.0f} "
            f"repair={fold['always_repair']['chosen_gain_mean']:.0f} "
            f"clf05={fold['classifier_0.5']['chosen_gain_mean']:.0f}"
        )

    summary: dict[str, dict[str, float]] = {}
    for key in next(iter(folds.values())).keys():
        if key in {"held_out", "train_states", "test_states"}:
            continue
        values = [fold[key] for fold in folds.values() if key in fold]
        if not values:
            continue
        summary[key] = {
            "chosen_gain_mean": float(
                np.mean([value["chosen_gain_mean"] for value in values])
            ),
            "gain_vs_continue_mean": float(
                np.mean([value["gain_vs_continue_mean"] for value in values])
            ),
            "gain_vs_continue_median": float(
                np.mean([value["gain_vs_continue_median"] for value in values])
            ),
            "regret_mean": float(
                np.mean([value["regret_mean"] for value in values])
            ),
            "repair_rate": float(
                np.mean([value["repair_rate"] for value in values])
            ),
            "accuracy": float(
                np.mean([value["accuracy"] for value in values])
            ),
        }

    print("\nsummary (mean across folds):")
    for key, value in sorted(
        summary.items(), key=lambda item: -item[1]["gain_vs_continue_mean"]
    ):
        print(
            f"  {key:20s} chosen={value['chosen_gain_mean']:8.1f} "
            f"vs_continue={value['gain_vs_continue_mean']:+8.1f} "
            f"regret={value['regret_mean']:8.1f} "
            f"repair={value['repair_rate']:.2f} "
            f"acc={value['accuracy']:.2f}"
        )

    if args.out:
        os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
        with open(args.out, "w", encoding="utf-8") as handle:
            json.dump(
                {
                    "pattern": pattern,
                    "states": len(frame),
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
