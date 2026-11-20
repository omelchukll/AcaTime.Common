#!/usr/bin/env python3
"""Production decision-data report.

The C# counterfactual decisions contain per-operator gains. This report checks:

1. label distribution and tie rate (how often several ops share the best gain);
2. per-operator immediate/horizon statistics;
3. whether the state card predicts the horizon gain (regression);
4. whether it predicts recoverability (best_horizon_gain > 0).

Usage:
  python3 experiments/learned-search/production_report.py \
    --data-dir experiments/learned-search/data/production-faculty13-sweep \
    --out .../production-report.json
"""

from __future__ import annotations

import argparse
import json
import os
from collections import Counter, defaultdict

import numpy as np
import pandas as pd
from scipy.stats import spearmanr
from sklearn.ensemble import HistGradientBoostingClassifier, HistGradientBoostingRegressor
from sklearn.metrics import accuracy_score, roc_auc_score
from sklearn.model_selection import GroupKFold, train_test_split

import baseline


def split_indices(groups: list[str], y: np.ndarray, seed: int = 42) -> tuple[np.ndarray, np.ndarray]:
    unique = sorted(set(groups))
    if len(unique) >= 3:
        splitter = GroupKFold(n_splits=min(4, len(unique)))
        return next(iter(splitter.split(np.zeros(len(y)), y, groups)))
    return train_test_split(
        np.arange(len(y)), test_size=0.25, random_state=seed,
        stratify=y if len(set(y)) > 1 else None,
    )


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--data-dir", required=True)
    parser.add_argument("--out", default=None)
    args = parser.parse_args()

    records = baseline.load_records(args.data_dir)
    if not records:
        raise SystemExit(f"no decisions in {args.data_dir}")
    df = pd.DataFrame([baseline.build_features(r) for r in records])
    groups = [str(r.get("run_id") or r.get("instance_id") or "unknown") for r in records]
    X = df.to_numpy(dtype=np.float64)

    immediate = np.array([float(r.get("best_gain", 0)) for r in records])
    horizon = np.array([float(r.get("best_horizon_gain", 0)) for r in records])
    labels = [str(r.get("best_op", "none")) for r in records]
    horizon_labels = [str(r.get("best_horizon_op", "none")) for r in records]

    tie_count = 0
    horizon_positive_states = 0
    for r in records:
        values = [float(c.get("horizon_gain", 0)) for c in r.get("candidates", [])]
        if values:
            best = max(values)
            if sum(1 for v in values if v == best) > 1:
                tie_count += 1
            if best > 0:
                horizon_positive_states += 1

    per_op: dict[str, dict] = {}
    by_op: dict[str, list[tuple[float, float]]] = defaultdict(list)
    for r in records:
        for c in r.get("candidates", []):
            by_op[str(c.get("operation_name", "?"))].append(
                (float(c.get("gain", 0)), float(c.get("horizon_gain", 0)))
            )
    for name, values in sorted(by_op.items()):
        gains = [v[0] for v in values]
        hgains = [v[1] for v in values]
        per_op[name] = {
            "n": len(values),
            "immediate_mean": float(np.mean(gains)),
            "immediate_positive_share": float(np.mean([g > 0 for g in gains])),
            "horizon_mean": float(np.mean(hgains)),
            "horizon_median": float(np.median(hgains)),
            "horizon_positive_share": float(np.mean([g > 0 for g in hgains])),
        }

    train_idx, test_idx = split_indices(groups, horizon)
    mean_baseline = float(horizon[train_idx].mean())
    regression = HistGradientBoostingRegressor(
        max_iter=250, learning_rate=0.05, max_leaf_nodes=15,
        l2_regularization=1.0, random_state=42,
    )
    regression.fit(X[train_idx], horizon[train_idx])
    pred = regression.predict(X[test_idx])
    reg_mae = float(np.mean(np.abs(pred - horizon[test_idx])))
    mean_mae = float(np.mean(np.abs(mean_baseline - horizon[test_idx])))
    reg_spearman = (
        float(spearmanr(pred, horizon[test_idx]).statistic)
        if len(np.unique(pred)) > 1 and len(np.unique(horizon[test_idx])) > 1
        else 0.0
    )

    recoverable = (horizon > 0).astype(int)
    rec_metrics = {"note": "single class"}
    if len(set(recoverable[train_idx])) > 1 and len(set(recoverable[test_idx])) > 1:
        classifier = HistGradientBoostingClassifier(
            max_iter=250, learning_rate=0.05, max_leaf_nodes=15,
            l2_regularization=1.0, random_state=42,
        )
        classifier.fit(X[train_idx], recoverable[train_idx])
        rec_pred = classifier.predict(X[test_idx])
        rec_prob = classifier.predict_proba(X[test_idx])[:, 1]
        majority = int(round(float(recoverable[train_idx].mean())))
        rec_metrics = {
            "accuracy": float(accuracy_score(recoverable[test_idx], rec_pred)),
            "majority_accuracy": float(accuracy_score(recoverable[test_idx], [majority] * len(test_idx))),
            "auc": float(roc_auc_score(recoverable[test_idx], rec_prob)),
            "test_positive_share": float(recoverable[test_idx].mean()),
        }

    result = {
        "n": len(records),
        "runs": len(set(groups)),
        "immediate_positive_share": float(np.mean(immediate > 0)),
        "horizon_positive_share": float(np.mean(horizon > 0)),
        "horizon_positive_states": horizon_positive_states,
        "horizon_mean": float(horizon.mean()),
        "horizon_median": float(np.median(horizon)),
        "horizon_p90": float(np.percentile(horizon, 90)),
        "label_distribution": dict(Counter(labels).most_common()),
        "horizon_label_distribution": dict(Counter(horizon_labels).most_common()),
        "horizon_tie_states": tie_count,
        "horizon_tie_share": tie_count / max(1, len(records)),
        "per_operator": per_op,
        "regression": {
            "mae": reg_mae,
            "mean_baseline_mae": mean_mae,
            "spearman": reg_spearman,
        },
        "recoverability": rec_metrics,
    }

    if args.out:
        with open(args.out, "w", encoding="utf-8") as handle:
            json.dump(result, handle, indent=2)
        print(f"wrote {args.out}")

    print(f"records={result['n']} runs={result['runs']} "
          f"immediate_positive={result['immediate_positive_share']:.1%} "
          f"horizon_positive={result['horizon_positive_share']:.1%}")
    print(f"horizon gain: mean={result['horizon_mean']:.1f} "
          f"median={result['horizon_median']:.1f} p90={result['horizon_p90']:.1f} "
          f"ties={result['horizon_tie_share']:.1%}")
    print(f"regression MAE={reg_mae:.1f} (mean baseline {mean_mae:.1f}) "
          f"spearman={reg_spearman:.3f}")
    if "accuracy" in rec_metrics:
        print(f"recoverability: acc={rec_metrics['accuracy']:.3f} "
              f"majority={rec_metrics['majority_accuracy']:.3f} "
              f"auc={rec_metrics['auc']:.3f}")
    print("per-op horizon mean / positive share:")
    for name, stats in per_op.items():
        print(f"  {name:28s} mean={stats['horizon_mean']:7.1f} "
              f"pos={stats['horizon_positive_share']:.1%} n={stats['n']}")


if __name__ == "__main__":
    main()
