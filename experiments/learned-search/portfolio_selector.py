#!/usr/bin/env python3
"""Learn an instance-level solver-configuration portfolio.

The per-state controller failed because the actions barely beat `continue`.
This selector chooses a complete configuration per instance, which has a much
stronger signal.

Usage:
    python3 experiments/learned-search/portfolio_selector.py \
      --rows experiments/learned-search/data/portfolio-bench-pilot.json \
      --out experiments/learned-search/data/portfolio-selector-pilot.json
"""

from __future__ import annotations

import argparse
import json
import os
from typing import Any

import numpy as np
import pandas as pd
from sklearn.ensemble import HistGradientBoostingRegressor


def load_itc_features(instance: str, root: str) -> dict[str, float]:
    base = os.path.join(root, "itc2019-benchmark", "out", instance)
    meta_path = os.path.join(base, "meta.json")
    summary_path = os.path.join(base, "summary.json")
    if not os.path.exists(meta_path):
        return {}
    meta = json.load(open(meta_path, encoding="utf-8"))
    summary: dict[str, Any] = {}
    if os.path.exists(summary_path):
        try:
            summary = json.load(open(summary_path, encoding="utf-8"))
        except json.JSONDecodeError:
            summary = {}

    def size(value: Any) -> float:
        if isinstance(value, (list, dict)):
            return float(len(value))
        try:
            return float(value)
        except (TypeError, ValueError):
            return 0.0

    weights = meta.get("weights") or summary.get("weights") or {}
    distributions = summary.get("distributions_by") or []
    hard = sum(
        float(count)
        for name, count in distributions
        if "HARD" in str(name).upper()
    )
    soft = sum(
        float(count)
        for name, count in distributions
        if "SOFT" in str(name).upper()
    )
    return {
        "classes": size(summary.get("classes", meta.get("classes"))),
        "meetings": float(
            summary.get("meetings_total")
            or sum(
                len(item.get("meetings") or [])
                for item in (meta.get("classes") or [])
                if isinstance(item, dict)
            )
            or 0
        ),
        "rooms": size(summary.get("rooms", meta.get("rooms"))),
        "roomless": float(summary.get("roomless") or 0),
        "time_candidates": float(summary.get("time_candidates") or 0),
        "weight_time": float(weights.get("time") or 0),
        "weight_room": float(weights.get("room") or 0),
        "weight_distribution": float(weights.get("distribution") or 0),
        "weight_student": float(weights.get("student") or 0),
        "hard_constraints": hard,
        "soft_constraints": soft,
        "distribution_count": float(len(distributions)),
        "days": float(meta.get("nrDays") or 0),
        "weeks": float(meta.get("nrWeeks") or 0),
        "slots_per_day": float(meta.get("slotsPerDay") or 0),
    }


def load_production_features(root: str) -> dict[str, float]:
    path = os.path.join(
        root,
        "benchmark-results",
        "cheapeval-bench-20260830",
        "api-scheduledata.json",
    )
    if not os.path.exists(path):
        return {}
    dto = json.load(open(path, encoding="utf-8"))
    season = dto.get("facultySeason") or {}
    subjects = season.get("groupSubjects") or []
    slots = [
        slot
        for subject in subjects
        for slot in (subject.get("scheduleSlots") or [])
    ]
    teachers = {
        (subject.get("teacher") or {}).get("id")
        for subject in subjects
        if (subject.get("teacher") or {}).get("id")
    }
    groups = {
        group.get("id")
        for subject in subjects
        for group in (subject.get("groups") or [])
        if group.get("id")
    }
    begin = season.get("beginSeason")
    end = season.get("endSeason")
    days = 0
    if begin and end:
        try:
            days = (
                pd.Timestamp(end).date() - pd.Timestamp(begin).date()
            ).days + 1
        except ValueError:
            days = 0
    return {
        "group_subjects": float(len(subjects)),
        "slots": float(len(slots)),
        "teachers": float(len(teachers)),
        "student_groups": float(len(groups)),
        "classrooms": float(len(season.get("classrooms") or [])),
        "days": float(days),
    }


def instance_features(instance: str, root: str) -> dict[str, float]:
    features = {
        "is_production": 1.0 if instance == "production-faculty" else 0.0,
        "is_itc": 0.0 if instance == "production-faculty" else 1.0,
    }
    if instance == "production-faculty":
        features.update(load_production_features(root))
    else:
        features.update(load_itc_features(instance, root))
    return features


def config_features(config: str) -> dict[str, float]:
    return {
        "cfg_itc": 1.0 if config.startswith("itc") else 0.0,
        "cfg_ils": 1.0 if "ils" in config else 0.0,
        "cfg_extra": 4.0 if config == "itc4" else (3.0 if "itc3" in config else 0.0),
        "cfg_cheap": 1.0 if config != "series-classic" else 0.0,
    }


def build_frame(rows: list[dict[str, Any]], root: str) -> pd.DataFrame:
    cache: dict[str, dict[str, float]] = {}
    result = []
    for row in rows:
        if row.get("score") is None:
            continue
        instance = row["instance"]
        if instance not in cache:
            cache[instance] = instance_features(instance, root)
        result.append(
            {
                "instance": instance,
                "config": row["config"],
                "score": float(row["score"]),
                "seconds": float(row.get("seconds") or 0),
                **cache[instance],
                **config_features(row["config"]),
            }
        )
    frame = pd.DataFrame(result)
    if frame.empty:
        return frame
    # Normalise within each instance so scores from different scales are
    # comparable: 1.0 = best observed config on that instance.
    max_score = frame.groupby("instance")["score"].transform("max")
    frame["score_norm"] = frame["score"] / max_score.clip(lower=1.0)
    return frame


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument(
        "--rows",
        default="experiments/learned-search/data/portfolio-bench-pilot.json",
    )
    parser.add_argument("--out", default="")
    parser.add_argument("--root", default=os.getcwd())
    parser.add_argument("--seed", type=int, default=42)
    args = parser.parse_args()

    rows = json.load(open(args.rows, encoding="utf-8"))
    frame = build_frame(rows, os.path.abspath(args.root))
    if frame.empty:
        print("no valid portfolio rows")
        return 1

    print(
        f"rows={len(frame)} instances={frame['instance'].nunique()} "
        f"configs={frame['config'].nunique()}"
    )
    print("\nbest config per instance:")
    for instance, group in frame.groupby("instance"):
        best = group.loc[group["score"].idxmax()]
        print(
            f"  {instance:18s} {best['config']:16s} "
            f"score={best['score']:.0f} norm={best['score_norm']:.4f}"
        )

    feature_columns = [
        column
        for column in frame.columns
        if column
        not in {"instance", "config", "score", "score_norm", "seconds"}
        and pd.api.types.is_numeric_dtype(frame[column])
    ]
    instances = sorted(frame["instance"].unique())
    folds: dict[str, Any] = {}
    for held_out in instances:
        train = frame[frame["instance"] != held_out].copy()
        test = frame[frame["instance"] == held_out].copy()
        if train.empty or test.empty:
            continue

        x_train = train[feature_columns].apply(pd.to_numeric, errors="coerce").fillna(0.0)
        x_test = test[feature_columns].apply(pd.to_numeric, errors="coerce").fillna(0.0)
        model = HistGradientBoostingRegressor(
            max_iter=300,
            learning_rate=0.05,
            max_leaf_nodes=15,
            min_samples_leaf=3,
            l2_regularization=1.0,
            random_state=args.seed,
        )
        model.fit(x_train.to_numpy(dtype=float), train["score_norm"].to_numpy(dtype=float))
        test = test.copy()
        test["predicted"] = model.predict(x_test.to_numpy(dtype=float))
        chosen = test.loc[test["predicted"].idxmax()]

        # Best single config on training instances.
        means = train.groupby("config")["score_norm"].mean().sort_values(ascending=False)
        best_single = means.index[0]
        best_single_row = test[test["config"] == best_single].iloc[0]

        # Simple rule: production -> best series config; ITC -> best ITC config.
        if chosen["is_production"] > 0.5:
            pool = train[train["cfg_itc"] < 0.5]
        else:
            pool = train[train["cfg_itc"] > 0.5]
        if pool.empty:
            pool = train
        rule_config = pool.groupby("config")["score_norm"].mean().idxmax()
        rule_row = test[test["config"] == rule_config].iloc[0]

        oracle = test.loc[test["score_norm"].idxmax()]
        folds[held_out] = {
            "chosen_config": chosen["config"],
            "chosen_score_norm": float(chosen["score_norm"]),
            "chosen_score": float(chosen["score"]),
            "oracle_config": oracle["config"],
            "oracle_score_norm": float(oracle["score_norm"]),
            "best_single_config": best_single,
            "best_single_score_norm": float(best_single_row["score_norm"]),
            "rule_config": rule_config,
            "rule_score_norm": float(rule_row["score_norm"]),
            "regret_vs_oracle": float(oracle["score_norm"] - chosen["score_norm"]),
            "gain_vs_best_single": float(
                chosen["score_norm"] - best_single_row["score_norm"]
            ),
            "gain_vs_rule": float(chosen["score_norm"] - rule_row["score_norm"]),
        }
        print(
            f"\nheld_out={held_out:18s} chosen={chosen['config']:16s} "
            f"oracle={oracle['config']:16s} "
            f"best_single={best_single:16s} "
            f"norm={chosen['score_norm']:.4f} "
            f"gain_vs_single={folds[held_out]['gain_vs_best_single']:+.4f}"
        )

    summary = {
        "chosen_norm_mean": float(
            np.mean([fold["chosen_score_norm"] for fold in folds.values()])
        ),
        "oracle_norm_mean": float(
            np.mean([fold["oracle_score_norm"] for fold in folds.values()])
        ),
        "best_single_norm_mean": float(
            np.mean([fold["best_single_score_norm"] for fold in folds.values()])
        ),
        "rule_norm_mean": float(
            np.mean([fold["rule_score_norm"] for fold in folds.values()])
        ),
        "regret_mean": float(
            np.mean([fold["regret_vs_oracle"] for fold in folds.values()])
        ),
        "gain_vs_best_single_mean": float(
            np.mean([fold["gain_vs_best_single"] for fold in folds.values()])
        ),
        "gain_vs_rule_mean": float(
            np.mean([fold["gain_vs_rule"] for fold in folds.values()])
        ),
    }
    print("\nsummary:")
    for key, value in summary.items():
        print(f"  {key:30s} {value:+.4f}")

    if args.out:
        os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
        with open(args.out, "w", encoding="utf-8") as handle:
            json.dump(
                {
                    "rows": len(frame),
                    "instances": instances,
                    "features": feature_columns,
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
