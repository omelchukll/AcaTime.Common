#!/usr/bin/env python3
"""L3 selective gate: run one candidate or continue.

The L3 collector measures several candidate strategies plus a paired `continue`
baseline. This script trains a Jev-style gate on state + candidate features and
evaluates leave-one-run-out:

    should we run this candidate, or should we continue normal search?

Usage:
    python3 experiments/learned-search/l3_gate.py \
      --root experiments/learned-search/data/l3-candidates \
      --out experiments/learned-search/data/l3-gate.json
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
from sklearn.linear_model import LogisticRegression, Ridge

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from runtime_gate import state_features  # noqa: E402


STRATEGIES = ("targeted_lns", "exact_sub")
SOURCES = (
    "rule_hotspot",
    "rule_hotspot_exact",
    "rule_hotspot_eject",
    "random_eject",
    "random_exact",
    "rule_family",
    "multi_hotspot",
    "rule_family_exact",
    "random_related",
)


def load_rows(root: str) -> pd.DataFrame:
    rows: list[dict[str, Any]] = []
    pattern = os.path.join(root, "**", "candidate-decisions-*.jsonl")
    for path in sorted(glob.glob(pattern, recursive=True)):
        with open(path, encoding="utf-8") as handle:
            for line in handle:
                line = line.strip()
                if not line:
                    continue
                record = json.loads(line)
                candidates = record.get("candidates") or []
                if not candidates:
                    continue
                state = record.get("state") or {}
                state_id = (
                    f"{record.get('run_id', '')}:{record.get('snapshot_id', '')}:"
                    f"{record.get('population_index', 0)}"
                )
                continue_gain = float(
                    record.get("continue_recovery_best_gain") or 0
                )
                base = {
                    "state_id": state_id,
                    "run_id": str(record.get("run_id", "")),
                    "continue_gain": continue_gain,
                    **state_features(state),
                }
                for candidate in candidates:
                    spec = candidate.get("candidate") or {}
                    features = spec.get("features") or {}
                    source = str(spec.get("source") or "unknown")
                    strategy = str(spec.get("strategy") or "targeted_lns")
                    gain = float(candidate.get("recovery_best_gain") or 0)
                    row = {
                        **base,
                        "candidate_id": str(spec.get("candidate_id") or ""),
                        "source": source,
                        "strategy": strategy,
                        "candidate_gain": gain,
                        "delta": gain - continue_gain,
                        "candidate_series_count": len(spec.get("series_ids") or []),
                    }
                    for key in (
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
                    ):
                        row[f"cand_{key}"] = float(features.get(key) or 0)
                    for value in STRATEGIES:
                        row[f"strategy_{value}"] = 1.0 if strategy == value else 0.0
                    for value in SOURCES:
                        row[f"source_{value}"] = 1.0 if source == value else 0.0
                    rows.append(row)
    return pd.DataFrame(rows)


def feature_columns(frame: pd.DataFrame) -> list[str]:
    excluded = {
        "state_id",
        "run_id",
        "candidate_id",
        "source",
        "strategy",
        "candidate_gain",
        "continue_gain",
        "delta",
    }
    return [
        column
        for column in frame.columns
        if column not in excluded and pd.api.types.is_numeric_dtype(frame[column])
    ]


def choose_rows(
    test: pd.DataFrame,
    score_column: str,
    threshold: float,
) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    chosen = []
    continue_values = []
    oracle_values = []
    for _, group in test.groupby("state_id", sort=False):
        best = group.sort_values(score_column, ascending=False).iloc[0]
        choose = float(best[score_column]) > threshold
        chosen.append(float(best["candidate_gain"]) if choose else float(best["continue_gain"]))
        continue_values.append(float(best["continue_gain"]))
        oracle_values.append(
            max(
                float(best["continue_gain"]),
                float(group["candidate_gain"].max()),
            )
        )
    return (
        np.asarray(chosen, dtype=float),
        np.asarray(continue_values, dtype=float),
        np.asarray(oracle_values, dtype=float),
    )


def evaluate(frame: pd.DataFrame, chosen: np.ndarray, cont: np.ndarray, oracle: np.ndarray) -> dict[str, Any]:
    delta = chosen - cont
    return {
        "states": int(len(chosen)),
        "chosen_gain_mean": float(chosen.mean()),
        "continue_gain_mean": float(cont.mean()),
        "oracle_gain_mean": float(oracle.mean()),
        "mean_delta": float(delta.mean()),
        "median_delta": float(np.median(delta)),
        "wins": int((delta > 1e-9).sum()),
        "ties": int((np.abs(delta) <= 1e-9).sum()),
        "losses": int((delta < -1e-9).sum()),
        "regret": float((oracle - chosen).mean()),
    }


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument(
        "--root",
        default="experiments/learned-search/data/l3-candidates",
    )
    parser.add_argument(
        "--out",
        default="experiments/learned-search/data/l3-gate.json",
    )
    parser.add_argument("--seed", type=int, default=42)
    args = parser.parse_args()

    frame = load_rows(args.root)
    if frame.empty:
        print("no L3 candidate rows found")
        return 1
    columns = feature_columns(frame)
    print(
        f"candidate_rows={len(frame)} states={frame['state_id'].nunique()} "
        f"runs={frame['run_id'].nunique()} features={len(columns)} "
        f"positive_delta={(frame['delta'] > 0).mean():.1%}"
    )

    # Deployable fixed baselines: first candidate of a source, or best exact
    # candidate (the latter is an oracle over exact candidates, useful as a
    # ceiling, not a deployable policy).
    def fixed_source(source: str) -> dict[str, Any]:
        chosen, cont, oracle = [], [], []
        for state_id, group in frame.groupby("state_id", sort=False):
            subset = group[group["source"] == source]
            best_continue = float(group["continue_gain"].iloc[0])
            # Deployable: run the first candidate of this source, not the
            # oracle-best one.
            candidate_gain = (
                float(subset.iloc[0]["candidate_gain"])
                if not subset.empty
                else best_continue
            )
            chosen.append(candidate_gain)
            cont.append(best_continue)
            oracle.append(max(best_continue, float(group["candidate_gain"].max())))
        return evaluate(
            frame,
            np.asarray(chosen, dtype=float),
            np.asarray(cont, dtype=float),
            np.asarray(oracle, dtype=float),
        )

    result: dict[str, Any] = {
        "rows": len(frame),
        "states": int(frame["state_id"].nunique()),
        "runs": int(frame["run_id"].nunique()),
        "positive_delta_rate": float((frame["delta"] > 0).mean()),
        "fixed_first": {},
        "oracle_source": {},
        "folds": {},
    }
    for source in SOURCES:
        if (frame["source"] == source).any():
            result["fixed_first"][source] = fixed_source(source)
            # Source oracle: best candidate of this source; a ceiling, not a
            # deployable policy.
            chosen, cont, oracle = [], [], []
            for state_id, group in frame.groupby("state_id", sort=False):
                subset = group[group["source"] == source]
                best_continue = float(group["continue_gain"].iloc[0])
                best_candidate = (
                    float(subset["candidate_gain"].max())
                    if not subset.empty
                    else best_continue
                )
                chosen.append(best_candidate)
                cont.append(best_continue)
                oracle.append(max(best_continue, float(group["candidate_gain"].max())))
            result["oracle_source"][source] = evaluate(
                frame,
                np.asarray(chosen, dtype=float),
                np.asarray(cont, dtype=float),
                np.asarray(oracle, dtype=float),
            )

    # Oracle over all candidates (can choose continue).
    chosen, cont, oracle = [], [], []
    for _, group in frame.groupby("state_id", sort=False):
        best_continue = float(group["continue_gain"].iloc[0])
        chosen.append(max(best_continue, float(group["candidate_gain"].max())))
        cont.append(best_continue)
        oracle.append(max(best_continue, float(group["candidate_gain"].max())))
    result["oracle_all"] = evaluate(
        frame,
        np.asarray(chosen, dtype=float),
        np.asarray(cont, dtype=float),
        np.asarray(oracle, dtype=float),
    )

    run_ids = sorted(frame["run_id"].unique())
    for held_out in run_ids:
        train = frame[frame["run_id"] != held_out]
        test = frame[frame["run_id"] == held_out]
        if train.empty or test.empty:
            continue
        x_train = train[columns].fillna(0.0).to_numpy(dtype=float)
        x_test = test[columns].fillna(0.0).to_numpy(dtype=float)
        y_delta = train["delta"].to_numpy(dtype=float)

        regressor = HistGradientBoostingRegressor(
            max_iter=200,
            learning_rate=0.05,
            max_leaf_nodes=7,
            min_samples_leaf=3,
            l2_regularization=2.0,
            random_state=args.seed,
        )
        regressor.fit(x_train, y_delta)
        predicted = regressor.predict(x_test)
        test = test.copy()
        test["predicted_delta"] = predicted
        for threshold in (-500.0, -100.0, 0.0, 100.0, 300.0):
            chosen, cont, oracle = choose_rows(test, "predicted_delta", threshold)
            result["folds"].setdefault(f"hgb_{threshold:+g}", {})[held_out] = evaluate(
                test, chosen, cont, oracle
            )

        classifier = HistGradientBoostingClassifier(
            max_iter=200,
            learning_rate=0.05,
            max_leaf_nodes=7,
            min_samples_leaf=3,
            l2_regularization=2.0,
            random_state=args.seed,
        )
        classifier.fit(x_train, (train["delta"] > 0).to_numpy(dtype=int))
        probability = classifier.predict_proba(x_test)[:, 1]
        test = test.copy()
        test["predicted_delta"] = probability
        for threshold in (0.3, 0.4, 0.5, 0.6, 0.7):
            chosen, cont, oracle = choose_rows(test, "predicted_delta", threshold)
            result["folds"].setdefault(f"clf_{threshold:g}", {})[held_out] = evaluate(
                test, chosen, cont, oracle
            )

    summary: dict[str, Any] = {}
    for key, folds in result["folds"].items():
        summary[key] = {
            "mean_delta": float(np.mean([fold["mean_delta"] for fold in folds.values()])),
            "median_delta": float(np.median([fold["median_delta"] for fold in folds.values()])),
            "wins": int(sum(fold["wins"] for fold in folds.values())),
            "losses": int(sum(fold["losses"] for fold in folds.values())),
            "ties": int(sum(fold["ties"] for fold in folds.values())),
            "mean_chosen": float(np.mean([fold["chosen_gain_mean"] for fold in folds.values()])),
            "mean_continue": float(np.mean([fold["continue_gain_mean"] for fold in folds.values()])),
            "mean_regret": float(np.mean([fold["regret"] for fold in folds.values()])),
        }
    result["summary"] = summary

    print("\nfixed / oracle:")
    for name, value in result["fixed_first"].items():
        print(
            f"  first {name:18s} chosen={value['chosen_gain_mean']:8.1f} "
            f"continue={value['continue_gain_mean']:8.1f} "
            f"delta={value['mean_delta']:+8.1f} "
            f"w/t/l={value['wins']}/{value['ties']}/{value['losses']}"
        )
    for name, value in result["oracle_source"].items():
        print(
            f"  oracle {name:17s} chosen={value['chosen_gain_mean']:8.1f} "
            f"continue={value['continue_gain_mean']:8.1f} "
            f"delta={value['mean_delta']:+8.1f} "
            f"w/t/l={value['wins']}/{value['ties']}/{value['losses']}"
        )
    print(
        f"  {'oracle_all':24s} chosen={result['oracle_all']['chosen_gain_mean']:8.1f} "
        f"continue={result['oracle_all']['continue_gain_mean']:8.1f} "
        f"delta={result['oracle_all']['mean_delta']:+8.1f}"
    )
    print("\nLOGO gates:")
    for name, value in sorted(summary.items(), key=lambda item: -item[1]["mean_delta"]):
        print(
            f"  {name:12s} delta={value['mean_delta']:+8.1f} "
            f"median={value['median_delta']:+8.1f} "
            f"w/t/l={value['wins']}/{value['ties']}/{value['losses']} "
            f"regret={value['mean_regret']:8.1f}"
        )

    with open(args.out, "w", encoding="utf-8") as handle:
        json.dump(result, handle, indent=2)
    print(f"\nwrote {args.out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
