#!/usr/bin/env python3
"""Phase-0 baseline for the learned decision-model dataset.

Reads `decisions-*.jsonl` produced by AcaTime's SnapshotWriter, builds a
state-card feature matrix, and answers three questions before anyone
fine-tunes a 322M model:

1. Is the best operator predictable from the state card at all?
   (vs. majority / always-chain baselines, grouped by run to avoid leakage)
2. Which operators actually pay off in the counterfactual forks?
3. How much oracle headroom is there? (best_gain distribution)

Usage:
    python3 baseline.py --data-dir ../data --out baseline-results.json
"""

from __future__ import annotations

import argparse
import glob
import json
import os
from collections import Counter, defaultdict
from typing import Any

import numpy as np
import pandas as pd
from sklearn.ensemble import HistGradientBoostingClassifier
from sklearn.metrics import accuracy_score, confusion_matrix, f1_score
from sklearn.model_selection import GroupKFold, train_test_split
from sklearn.preprocessing import LabelEncoder


def load_records(data_dir: str) -> list[dict[str, Any]]:
    rows: list[dict[str, Any]] = []
    for path in sorted(glob.glob(os.path.join(data_dir, "decisions-*.jsonl"))):
        with open(path, "r", encoding="utf-8") as handle:
            for line in handle:
                line = line.strip()
                if line:
                    rows.append(json.loads(line))
    return rows


def build_features(record: dict[str, Any]) -> dict[str, float]:
    instance = record.get("instance") or {}
    hotspots = record.get("hotspots") or []
    recent = record.get("recent_ops") or []

    hotspot_weights = [float(h.get("weight", 0.0)) for h in hotspots]
    hotspot_teacher_counts = [len(h.get("teacher_ids") or []) for h in hotspots]
    hotspot_group_counts = [len(h.get("group_ids") or []) for h in hotspots]

    recent_ops = [int(r.get("operation", -1)) for r in recent]
    recent_ms = [float(r.get("milliseconds", 0)) for r in recent]
    recent_rewards = [float(r.get("reward", 0)) for r in recent]

    features: dict[str, float] = {
        "score": float(record.get("score", 0)),
        "best_score": float(record.get("best_score", 0)),
        "score_gap": float(record.get("best_score", 0) - record.get("score", 0)),
        "stagnation": float(record.get("stagnation", 0)),
        "elapsed_ms": float(record.get("elapsed_ms", 0)),
        "instance_group_subjects": float(instance.get("group_subjects", 0)),
        "instance_slots": float(instance.get("slots", 0)),
        "instance_series": float(instance.get("series", 0)),
        "instance_teachers": float(instance.get("teachers", 0)),
        "instance_student_groups": float(instance.get("student_groups", 0)),
        "instance_classrooms": float(instance.get("classrooms", 0)),
        "instance_days": float(instance.get("days", 0)),
        "instance_max_lessons_per_day": float(instance.get("max_lessons_per_day", 0)),
        "hotspot_count": float(len(hotspots)),
        "hotspot_max_weight": max(hotspot_weights, default=0.0),
        "hotspot_mean_weight": float(np.mean(hotspot_weights)) if hotspot_weights else 0.0,
        "hotspot_mean_teacher_count": float(np.mean(hotspot_teacher_counts)) if hotspot_teacher_counts else 0.0,
        "hotspot_mean_group_count": float(np.mean(hotspot_group_counts)) if hotspot_group_counts else 0.0,
        "recent_count": float(len(recent)),
        "recent_mean_ms": float(np.mean(recent_ms)) if recent_ms else 0.0,
        "recent_mean_reward": float(np.mean(recent_rewards)) if recent_rewards else 0.0,
        "recent_accept_rate": float(np.mean([r > 0 for r in recent_rewards])) if recent_rewards else 0.0,
    }
    for op in range(13):
        features[f"recent_op_{op}_count"] = float(sum(1 for value in recent_ops if value == op))
    return features


def top_k_accuracy(probabilities: np.ndarray, labels: np.ndarray, k: int) -> float:
    if len(labels) == 0:
        return 0.0
    k = min(k, probabilities.shape[1])
    top_k = np.argsort(-probabilities, axis=1)[:, :k]
    return float(np.mean([labels[i] in top_k[i] for i in range(len(labels))]))


def candidate_stats(records: list[dict[str, Any]]) -> dict[str, Any]:
    by_op: dict[str, list[tuple[int, int, bool]]] = defaultdict(list)
    for record in records:
        for candidate in record.get("candidates") or []:
            name = candidate.get("operation_name") or str(candidate.get("operation", "?"))
            by_op[name].append((
                int(candidate.get("gain", 0)),
                int(candidate.get("horizon_gain", candidate.get("gain", 0))),
                bool(candidate.get("accepted", False)),
            ))

    stats: dict[str, Any] = {}
    for name, values in sorted(by_op.items()):
        gains = [gain for gain, _, _ in values]
        horizon_gains = [horizon for _, horizon, _ in values]
        stats[name] = {
            "n": len(values),
            "mean_gain": float(np.mean(gains)) if gains else 0.0,
            "median_gain": float(np.median(gains)) if gains else 0.0,
            "p90_gain": float(np.percentile(gains, 90)) if gains else 0.0,
            "mean_horizon_gain": float(np.mean(horizon_gains)) if horizon_gains else 0.0,
            "median_horizon_gain": float(np.median(horizon_gains)) if horizon_gains else 0.0,
            "p90_horizon_gain": float(np.percentile(horizon_gains, 90)) if horizon_gains else 0.0,
            "accept_rate": float(np.mean([accepted for _, _, accepted in values])) if values else 0.0,
            "best_gain": int(max(gains)) if gains else 0,
            "best_horizon_gain": int(max(horizon_gains)) if horizon_gains else 0,
        }
    return stats


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--data-dir", default=os.path.join(os.path.dirname(__file__), "data"))
    parser.add_argument("--out", default=os.path.join(os.path.dirname(__file__), "baseline-results.json"))
    parser.add_argument("--test-size", type=float, default=0.25)
    parser.add_argument("--seed", type=int, default=0)
    parser.add_argument("--label", choices=["immediate", "horizon"], default="immediate",
                        help="Which counterfactual target to train on.")
    args = parser.parse_args()

    records = load_records(args.data_dir)
    if not records:
        raise SystemExit(f"No decisions-*.jsonl found in {args.data_dir}")

    label_key = "best_horizon_op" if args.label == "horizon" else "best_op"
    gain_key = "best_horizon_gain" if args.label == "horizon" else "best_gain"

    df = pd.DataFrame([build_features(record) for record in records])
    labels = [str(record.get(label_key, "none")) for record in records]
    groups = [str(record.get("run_id") or record.get("instance_id") or "unknown") for record in records]
    gains = [int(record.get(gain_key, 0)) for record in records]
    immediate_gains = [int(record.get("best_gain", 0)) for record in records]
    horizon_gains = [int(record.get("best_horizon_gain", 0)) for record in records]

    encoder = LabelEncoder()
    y = encoder.fit_transform(labels)
    feature_columns = list(df.columns)
    X = df.to_numpy(dtype=np.float64)

    unique_groups = sorted(set(groups))
    if len(y) < 2 or len(set(labels)) < 2:
        # Not enough data/classes for a meaningful holdout. Still report the
        # oracle gap and candidate stats, which is the real Phase-0 signal.
        train_idx = np.arange(len(y))
        test_idx = np.arange(len(y))
    elif len(unique_groups) >= 3:
        splitter = GroupKFold(n_splits=min(5, len(unique_groups)))
        train_idx, test_idx = next(iter(splitter.split(X, y, groups)))
    else:
        train_idx, test_idx = train_test_split(
            np.arange(len(y)), test_size=args.test_size, random_state=args.seed, stratify=y if len(set(y)) > 1 else None
        )

    if len(encoder.classes_) >= 2 and len(train_idx) >= 2 and len(test_idx) > 0:
        model = HistGradientBoostingClassifier(
            max_iter=250,
            learning_rate=0.05,
            max_leaf_nodes=15,
            l2_regularization=1.0,
            random_state=args.seed,
        )
        model.fit(X[train_idx], y[train_idx])
        probabilities = model.predict_proba(X[test_idx])
        predictions = model.predict(X[test_idx])

        test_labels = y[test_idx]
        majority_label = Counter(labels).most_common(1)[0][0]
        majority_accuracy = accuracy_score(test_labels, [encoder.transform([majority_label])[0]] * len(test_labels))
        always_chain_accuracy = (
            accuracy_score(test_labels, [encoder.transform(["chain"])[0]] * len(test_labels))
            if "chain" in encoder.classes_
            else float("nan")
        )
        model_result = {
            "accuracy": float(accuracy_score(test_labels, predictions)),
            "macro_f1": float(f1_score(test_labels, predictions, average="macro")),
            "top2_accuracy": top_k_accuracy(probabilities, test_labels, 2),
            "majority_accuracy": float(majority_accuracy),
            "always_chain_accuracy": float(always_chain_accuracy),
            "classes": list(encoder.classes_),
        }
        confusion = confusion_matrix(test_labels, predictions).tolist()
    else:
        model_result = {
            "accuracy": None,
            "macro_f1": None,
            "top2_accuracy": None,
            "majority_accuracy": 1.0,
            "always_chain_accuracy": None,
            "classes": list(encoder.classes_),
            "note": "single class — the dataset has no operator-selection headroom",
        }
        confusion = []

    result = {
        "n_records": len(records),
        "n_runs": len(unique_groups),
        "n_train": int(len(train_idx)),
        "n_test": int(len(test_idx)),
        "label_source": args.label,
        "label_distribution": dict(Counter(labels).most_common()),
        "immediate_label_distribution": dict(Counter(
            str(record.get("best_op", "none")) for record in records).most_common()),
        "horizon_label_distribution": dict(Counter(
            str(record.get("best_horizon_op", "none")) for record in records).most_common()),
        "best_gain": {
            "mean": float(np.mean(gains)),
            "median": float(np.median(gains)),
            "p90": float(np.percentile(gains, 90)),
            "share_positive": float(np.mean([gain > 0 for gain in gains])),
            "share_zero": float(np.mean([gain == 0 for gain in gains])),
        },
        "immediate_best_gain": {
            "mean": float(np.mean(immediate_gains)),
            "median": float(np.median(immediate_gains)),
            "p90": float(np.percentile(immediate_gains, 90)),
            "share_positive": float(np.mean([gain > 0 for gain in immediate_gains])),
        },
        "horizon_best_gain": {
            "mean": float(np.mean(horizon_gains)),
            "median": float(np.median(horizon_gains)),
            "p90": float(np.percentile(horizon_gains, 90)),
            "share_positive": float(np.mean([gain > 0 for gain in horizon_gains])),
        },
        "model": model_result,
        "confusion_matrix": confusion,
        "candidate_stats": candidate_stats(records),
        "features": feature_columns,
    }

    with open(args.out, "w", encoding="utf-8") as handle:
        json.dump(result, handle, indent=2)

    print(f"records: {result['n_records']}  runs: {result['n_runs']}")
    print(f"best_gain ({args.label}): mean={result['best_gain']['mean']:.1f} "
          f"median={result['best_gain']['median']:.1f} "
          f"p90={result['best_gain']['p90']:.1f} "
          f"positive={result['best_gain']['share_positive']:.1%}")
    print(f"immediate: positive={result['immediate_best_gain']['share_positive']:.1%} | "
          f"horizon: positive={result['horizon_best_gain']['share_positive']:.1%}")
    if result["model"]["accuracy"] is None:
        print("model: skipped (single class — no operator-selection headroom)")
    else:
        print(f"model accuracy={result['model']['accuracy']:.3f} "
              f"macro_f1={result['model']['macro_f1']:.3f} "
              f"top2={result['model']['top2_accuracy']:.3f} | "
              f"majority={result['model']['majority_accuracy']:.3f} "
              f"always_chain={result['model']['always_chain_accuracy']:.3f}")
    print(f"wrote {args.out}")


if __name__ == "__main__":
    main()
