#!/usr/bin/env python3
"""Phase-3 baseline for the strategic (meta-controller) action dataset.

Reads `action-decisions-*.jsonl` produced by the C# StrategicActionRunner and
answers the gate question before training Jev:

1. Is there oracle headroom? How often does any strategic action improve the
   state, and how large is the best gain?
2. Is the best action predictable from the compact state card?
   Compare majority / always-X / random against a grouped GBDT baseline.
3. Which action pays off per second of wall-clock?

The script aggregates repeated action runs per (state, action), then trains a
cost-sensitive regressor: features = state card + action specification,
target = mean gain. At evaluation it picks the action with the highest
predicted gain for each state. That is the simplest non-LLM "Jev-style"
baseline; if it cannot beat majority/always-repair, do not fine-tune a model.

Usage:
    python3 experiments/learned-search/baseline_actions.py \
      --data-dir experiments/learned-search/data/strategic-smoke \
      --out experiments/learned-search/data/strategic-smoke/baseline.json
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
from sklearn.ensemble import (
    HistGradientBoostingClassifier,
    HistGradientBoostingRegressor,
)
from sklearn.metrics import accuracy_score, f1_score
from sklearn.model_selection import GroupShuffleSplit, train_test_split
from sklearn.preprocessing import LabelEncoder

ACTION_TYPES = [
    "continue",
    "targeted_lns",
    "exact_sub",
    "diversify",
    "perturb",
    "switch_portfolio",
    "repair",
    "stop",
]

# Columns that are measured *after* executing an action. They must never be
# model inputs; otherwise the baseline leaks the target and looks perfect.
OUTCOME_COLUMNS = {
    "gain_mean",
    "gain_std",
    "gain_min",
    "gain_max",
    "gain_per_second_mean",
    "gain_per_second_max",
    "best_gain_mean",
    "best_gain_max",
    "time_ms_mean",
    "positive_rate",
    "accepted_rate",
    "recovered_rate",
    "unassigned_mean",
    "changed_mean",
    "n_repeats",
}

NON_FEATURE_COLUMNS = {
    "state_id",
    "run_id",
    "instance_id",
    "iteration",
    "oracle_action",
    "oracle_gain",
    "action_type",
    *OUTCOME_COLUMNS,
}

ABSOLUTE_SCORE_COLUMNS = {
    "score",
    "best_score",
    "base_score",
    "population_score_mean",
    "population_score_max",
    "population_score_min",
}


def numeric_feature_columns(
    frame: pd.DataFrame, relative_only: bool = False
) -> list[str]:
    columns = [
        column
        for column in frame.columns
        if column not in NON_FEATURE_COLUMNS
        and pd.api.types.is_numeric_dtype(frame[column])
    ]
    if relative_only:
        columns = [column for column in columns if column not in ABSOLUTE_SCORE_COLUMNS]
    return columns


def load_jsonl(pattern: str) -> list[dict[str, Any]]:
    rows: list[dict[str, Any]] = []
    for path in sorted(glob.glob(pattern, recursive=True)):
        with open(path, "r", encoding="utf-8") as handle:
            for line in handle:
                line = line.strip()
                if line:
                    rows.append(json.loads(line))
    return rows


def _finite(value: Any, default: float = 0.0) -> float:
    try:
        number = float(value)
        return number if np.isfinite(number) else default
    except (TypeError, ValueError):
        return default


def _mean(values: list[float]) -> float:
    return float(np.mean(values)) if values else 0.0


def _max(values: list[float]) -> float:
    return float(np.max(values)) if values else 0.0


def _min(values: list[float]) -> float:
    return float(np.min(values)) if values else 0.0


def state_features(state: dict[str, Any]) -> dict[str, float]:
    """Compact numeric state-card features; no instance-id memorisation."""
    score = _finite(state.get("score"))
    best_score = _finite(state.get("best_score"))
    base_score = _finite(state.get("base_score"))
    base_scale = max(1.0, abs(base_score))
    features: dict[str, float] = {
        "score": score,
        "best_score": best_score,
        "base_score": base_score,
        # Relative features: safer for cross-run / cross-institution transfer.
        "score_delta": score - base_score,
        "best_delta": best_score - base_score,
        "score_ratio": score / base_scale,
        "best_ratio": best_score / base_scale,
        "stagnation": _finite(state.get("stagnation")),
        "elapsed_ms": _finite(state.get("elapsed_ms")),
        "remaining_ms": _finite(state.get("remaining_ms")),
        "lineage_tag": _finite(state.get("lineage_tag")),
        "cheap_engine": 1.0 if state.get("cheap_engine_available") else 0.0,
        "adaptive_portfolio": 1.0 if state.get("adaptive_portfolio") else 0.0,
        "portfolio_series": 1.0
        if str(state.get("portfolio", "series")).lower() == "series"
        else 0.0,
        "portfolio_itc": 1.0
        if str(state.get("portfolio", "")).lower() == "itc"
        else 0.0,
    }

    instance = state.get("instance") or {}
    for key in [
        "group_subjects",
        "slots",
        "series",
        "teachers",
        "student_groups",
        "classrooms",
        "max_lessons_per_day",
        "days",
    ]:
        features[f"instance_{key}"] = _finite(instance.get(key))

    population = state.get("population") or []
    scores = [_finite(item.get("score")) for item in population]
    features.update(
        {
            "population_count": float(len(population)),
            "population_score_mean": _mean(scores),
            "population_score_max": _max(scores),
            "population_score_min": _min(scores),
            "population_score_spread": _max(scores) - _min(scores),
        }
    )

    series = state.get("top_series") or []
    heat = [_finite(item.get("heat")) for item in series]
    domain = [_finite(item.get("domain_size")) for item in series]
    conflict = [_finite(item.get("conflict_degree")) for item in series]
    structural = [_finite(item.get("structural_score")) for item in series]
    features.update(
        {
            "series_count": float(len(series)),
            "series_heat_mean": _mean(heat),
            "series_heat_max": _max(heat),
            "series_domain_mean": _mean(domain),
            "series_domain_min": _min(domain),
            "series_conflict_mean": _mean(conflict),
            "series_conflict_max": _max(conflict),
            "series_structural_mean": _mean(structural),
            "series_low_days": float(
                sum(1 for item in series if item.get("is_low_days_danger"))
            ),
            "series_unassigned": float(
                sum(1 for item in series if not item.get("assigned", True))
            ),
        }
    )

    hotspots = state.get("hotspots") or []
    weights = [_finite(item.get("weight")) for item in hotspots]
    hotspot_cheap = sum(
        1 for item in hotspots if str(item.get("source", "")) == "cheap_eval"
    )
    rule_ids = [_finite(item.get("rule_id")) for item in hotspots]
    rule_values = [_finite(item.get("rule_value")) for item in hotspots]
    rule_baselines = [_finite(item.get("rule_baseline")) for item in hotspots]
    rule_deltas = [_finite(item.get("rule_delta")) for item in hotspots]
    features.update(
        {
            "hotspot_count": float(len(hotspots)),
            "hotspot_weight_mean": _mean(weights),
            "hotspot_weight_max": _max(weights),
            "hotspot_cheap_share": hotspot_cheap / max(1, len(hotspots)),
            "hotspot_series_mean": _mean(
                [float(len(item.get("series_keys") or [])) for item in hotspots]
            ),
            "hotspot_teacher_mean": _mean(
                [float(len(item.get("teacher_ids") or [])) for item in hotspots]
            ),
            "hotspot_group_mean": _mean(
                [float(len(item.get("group_ids") or [])) for item in hotspots]
            ),
            "hotspot_series_count_mean": _mean(
                [float(item.get("series_count") or 0) for item in hotspots]
            ),
            "hotspot_series_domain_mean": _mean(
                [float(item.get("series_domain_mean") or 0) for item in hotspots]
            ),
            "hotspot_series_domain_min": _min(
                [float(item.get("series_domain_min") or 0) for item in hotspots]
            ),
            "hotspot_series_heat_mean": _mean(
                [float(item.get("series_heat_mean") or 0) for item in hotspots]
            ),
            "hotspot_series_low_days": float(
                sum(int(item.get("series_low_days_count") or 0) for item in hotspots)
            ),
            # Rule-aware cheap-eval features: which rule fires, and how far
            # the cell is from its baseline.
            "hotspot_rule_count": float(len({int(value) for value in rule_ids})),
            "hotspot_rule_id_mean": _mean(rule_ids),
            "hotspot_rule_id_max": _max(rule_ids),
            "hotspot_rule_value_mean": _mean(rule_values),
            "hotspot_rule_baseline_mean": _mean(rule_baselines),
            "hotspot_rule_delta_mean": _mean(rule_deltas),
            "hotspot_rule_delta_max": _max(rule_deltas),
            "hotspot_rule_delta_min": _min(rule_deltas),
            "hotspot_rule_delta_abs_sum": float(
                sum(abs(value) for value in rule_deltas)
            ),
            "hotspot_rule_delta_positive_sum": float(
                sum(max(0.0, value) for value in rule_deltas)
            ),
            "hotspot_rule_delta_negative_sum": float(
                sum(min(0.0, value) for value in rule_deltas)
            ),
        }
    )

    last = state.get("last_action") or {}
    features.update(
        {
            "has_last_action": 1.0 if last else 0.0,
            "last_gain": _finite(last.get("gain")),
            "last_time_ms": _finite(last.get("time_ms")),
            "last_gain_per_second": (
                _finite(last.get("gain")) * 1000.0 / max(1.0, _finite(last.get("time_ms")))
            ),
            "last_accepted": 1.0 if last.get("accepted") else 0.0,
        }
    )
    for action_type in ACTION_TYPES:
        features[f"last_action_{action_type}"] = (
            1.0 if str(last.get("type", "")) == action_type else 0.0
        )

    # Rule-id hash buckets: a compact categorical summary of which rule fires.
    # Avoids a 200-column one-hot while letting the model learn rule-specific
    # effects; unknown/structural hotspots fall into bucket 0 with zero delta.
    for bucket in range(8):
        bucket_deltas = [
            delta
            for rule_id, delta in zip(rule_ids, rule_deltas)
            if int(rule_id) % 8 == bucket and rule_id > 0
        ]
        features[f"rule_bucket_{bucket}_count"] = float(len(bucket_deltas))
        features[f"rule_bucket_{bucket}_delta_sum"] = float(
            sum(bucket_deltas)
        )

    recent = state.get("recent_ops") or []
    rewards = [_finite(item.get("reward")) for item in recent]
    accepted = [1.0 if item.get("accepted") else 0.0 for item in recent]
    itc_operations = {9, 10, 11, 12}
    recent_itc = [
        item for item in recent if int(_finite(item.get("operation"), -1)) in itc_operations
    ]
    recent_series = [
        item
        for item in recent
        if int(_finite(item.get("operation"), -1)) not in itc_operations
    ]
    features.update(
        {
            "recent_count": float(len(recent)),
            "recent_reward_mean": _mean(rewards),
            "recent_reward_max": _max(rewards),
            "recent_accepted_rate": _mean(accepted),
            "recent_ms_mean": _mean(
                [_finite(item.get("milliseconds")) for item in recent]
            ),
            # Portfolio-specific recent performance: the key signal for
            # switch_portfolio, which is the strongest production action so far.
            "recent_itc_share": len(recent_itc) / max(1, len(recent)),
            "recent_itc_reward_mean": _mean(
                [_finite(item.get("reward")) for item in recent_itc]
            ),
            "recent_itc_accepted_rate": _mean(
                [1.0 if item.get("accepted") else 0.0 for item in recent_itc]
            ),
            "recent_series_reward_mean": _mean(
                [_finite(item.get("reward")) for item in recent_series]
            ),
            "recent_series_accepted_rate": _mean(
                [1.0 if item.get("accepted") else 0.0 for item in recent_series]
            ),
        }
    )
    return features


def action_features(action: dict[str, Any]) -> dict[str, float]:
    action_type = str(action.get("type", "unknown"))
    features: dict[str, float] = {
        f"action_{name}": 1.0 if action_type == name else 0.0
        for name in ACTION_TYPES
    }
    features.update(
        {
            "action_unknown": 0.0 if action_type in ACTION_TYPES else 1.0,
            "action_budget_ms": _finite(action.get("budget_ms")),
            "action_iterations": _finite(action.get("iterations")),
            "action_series_count": _finite(action.get("series_count")),
            "action_attempts": _finite(action.get("attempts")),
            "action_max_loss": _finite(action.get("max_loss")),
            "action_moves": _finite(action.get("moves")),
            "action_relocal_iterations": _finite(
                action.get("relocal_iterations")
            ),
            "action_portfolio_series": 1.0
            if str(action.get("portfolio", "")).lower() == "series"
            else 0.0,
            "action_portfolio_itc": 1.0
            if str(action.get("portfolio", "")).lower() == "itc"
            else 0.0,
        }
    )
    return features


def aggregate_records(
    records: list[dict[str, Any]], gain_field: str = "gain"
) -> tuple[pd.DataFrame, pd.DataFrame, pd.DataFrame]:
    """Return (state rows, aggregated action rows, per-state oracle labels)."""
    state_rows: list[dict[str, Any]] = []
    action_rows: list[dict[str, Any]] = []
    oracle_rows: list[dict[str, Any]] = []

    records = sorted(
        records,
        key=lambda record: (
            str(record.get("run_id", "")),
            _finite(record.get("iteration")),
            str(record.get("snapshot_id", "")),
        ),
    )
    previous_by_run: dict[str, dict[str, Any]] = {}
    recent_gains_by_run: dict[str, list[float]] = defaultdict(list)

    for record in records:
        state = record.get("state") or {}
        outcomes = record.get("outcomes") or []
        if not outcomes:
            continue

        run_id = str(record.get("run_id", ""))
        state_score = _finite(state.get("score"))
        state_best = _finite(state.get("best_score"))
        state_iteration = _finite(record.get("iteration"))
        current_rules = {
            int(item.get("rule_id")): _finite(item.get("rule_delta"))
            for item in state.get("hotspots") or []
            if item.get("rule_id")
        }
        previous = previous_by_run.get(run_id)
        recent_gains = recent_gains_by_run[run_id]
        dynamic: dict[str, float] = {
            "score_delta_since_last": 0.0,
            "best_delta_since_last": 0.0,
            "iterations_since_last_decision": 0.0,
            "consecutive_non_improving": 0.0,
            "previous_decision_gain": 0.0,
            "recent_decision_gain_mean": _mean(recent_gains[-3:]),
            "rule_count": float(len(current_rules)),
            "rule_delta_change_mean": 0.0,
            "rule_delta_change_max": 0.0,
            "rule_delta_change_abs_sum": 0.0,
            "new_rule_count": 0.0,
            "disappeared_rule_count": 0.0,
        }
        if previous is not None:
            dynamic.update(
                {
                    "score_delta_since_last": state_score - previous["score"],
                    "best_delta_since_last": state_best - previous["best"],
                    "iterations_since_last_decision": (
                        state_iteration - previous["iteration"]
                    ),
                    "consecutive_non_improving": (
                        previous["consecutive"] + 1
                        if previous["best_gain"] <= 0
                        else 0.0
                    ),
                    "previous_decision_gain": previous["best_gain"],
                }
            )
            common_rules = current_rules.keys() & previous["rules"].keys()
            changes = [
                current_rules[rule_id] - previous["rules"][rule_id]
                for rule_id in common_rules
            ]
            if changes:
                dynamic["rule_delta_change_mean"] = _mean(changes)
                dynamic["rule_delta_change_max"] = max(
                    changes, key=abs
                )
                dynamic["rule_delta_change_abs_sum"] = float(
                    sum(abs(value) for value in changes)
                )
            dynamic["new_rule_count"] = float(
                len(current_rules.keys() - previous["rules"].keys())
            )
            dynamic["disappeared_rule_count"] = float(
                len(previous["rules"].keys() - current_rules.keys())
            )

        by_action: dict[str, list[dict[str, Any]]] = defaultdict(list)
        for outcome in outcomes:
            action = outcome.get("action") or {}
            action_type = str(action.get("type", "unknown"))
            by_action[action_type].append(outcome)

        aggregated: dict[str, dict[str, Any]] = {}
        for action_type, group in by_action.items():
            action = group[0].get("action") or {}
            gains = [
                _finite(item.get(gain_field, item.get("gain"))) for item in group
            ]
            gps = [_finite(item.get("gain_per_second")) for item in group]
            best_gains = [_finite(item.get("best_gain")) for item in group]
            times = [_finite(item.get("time_ms")) for item in group]
            aggregated[action_type] = {
                "action_type": action_type,
                "gain_mean": _mean(gains),
                "gain_std": float(np.std(gains)) if len(gains) > 1 else 0.0,
                "gain_min": _min(gains),
                "gain_max": _max(gains),
                "gain_per_second_mean": _mean(gps),
                "gain_per_second_max": _max(gps),
                "best_gain_mean": _mean(best_gains),
                "best_gain_max": _max(best_gains),
                "time_ms_mean": _mean(times),
                "positive_rate": _mean(
                    [1.0 if gain > 0 else 0.0 for gain in gains]
                ),
                "accepted_rate": _mean(
                    [1.0 if item.get("accepted") else 0.0 for item in group]
                ),
                "recovered_rate": _mean(
                    [1.0 if item.get("recovered") else 0.0 for item in group]
                ),
                "unassigned_mean": _mean(
                    [_finite(item.get("unassigned")) for item in group]
                ),
                "changed_mean": _mean(
                    [_finite(item.get("changed_count")) for item in group]
                ),
                "n_repeats": len(group),
                "action": action,
            }

        if not aggregated:
            continue

        action_gains = {name: row["gain_mean"] for name, row in aggregated.items()}
        oracle_action = max(action_gains, key=action_gains.get)
        oracle_gain = float(action_gains[oracle_action])
        if oracle_gain <= 0 and "stop" in aggregated:
            oracle_action = "stop"
            oracle_gain = 0.0

        state_id = (
            f"{record.get('run_id', '')}:{record.get('snapshot_id', '')}:"
            f"{record.get('population_index', 0)}"
        )
        base = {
            "state_id": state_id,
            "run_id": str(record.get("run_id", "")),
            "instance_id": str(record.get("instance_id", "")),
            "iteration": _finite(record.get("iteration")),
            "oracle_action": oracle_action,
            "oracle_gain": oracle_gain,
        }
        base.update(state_features(state))
        base.update(dynamic)
        state_rows.append(base)

        previous_by_run[run_id] = {
            "score": state_score,
            "best": state_best,
            "iteration": state_iteration,
            "rules": current_rules,
            "best_gain": float(record.get("best_gain") or 0.0),
            "consecutive": dynamic["consecutive_non_improving"],
        }
        recent_gains_by_run[run_id].append(
            float(record.get("best_gain") or 0.0)
        )
        if len(recent_gains_by_run[run_id]) > 5:
            recent_gains_by_run[run_id] = recent_gains_by_run[run_id][-5:]

        for action_type, row in aggregated.items():
            action_row = {
                **base,
                **row,
                **action_features(row["action"]),
            }
            # Drop the nested dict; the one-hot/params are already flattened.
            action_row.pop("action", None)
            action_rows.append(action_row)

        oracle_rows.append(
            {
                **base,
                "actions": sorted(aggregated),
                "gains": action_gains,
            }
        )

    return pd.DataFrame(state_rows), pd.DataFrame(action_rows), pd.DataFrame(oracle_rows)


def split_states(
    states: pd.DataFrame, test_fraction: float, seed: int
) -> tuple[np.ndarray, np.ndarray, str]:
    """Grouped split by run_id; fall back to time/random if only one run."""
    run_ids = states["run_id"].astype(str)
    unique_runs = sorted(run_ids.unique())
    if len(unique_runs) >= 3:
        splitter = GroupShuffleSplit(
            n_splits=1, test_size=test_fraction, random_state=seed
        )
        train_idx, test_idx = next(splitter.split(states, groups=run_ids))
        return np.asarray(train_idx), np.asarray(test_idx), "group_by_run"
    if len(unique_runs) == 2:
        test_run = unique_runs[-1]
        test_idx = np.where(run_ids == test_run)[0]
        train_idx = np.where(run_ids != test_run)[0]
        return train_idx, test_idx, f"held_out_run:{test_run}"
    # Single run: use the last fraction of iterations as a time split.
    order = np.argsort(states["iteration"].to_numpy())
    cut = max(1, int((1.0 - test_fraction) * len(order)))
    return order[:cut], order[cut:], "time_by_iteration"


def choose_actions(
    model: Any,
    test_rows: pd.DataFrame,
    action_rows: pd.DataFrame,
    feature_columns: list[str],
) -> pd.DataFrame:
    """Pick the argmax predicted gain per state; return chosen action rows."""
    predictions = model.predict(test_rows[feature_columns])
    scored = test_rows.copy()
    scored["predicted_gain"] = predictions

    chosen: list[pd.Series] = []
    for state_id, group in scored.groupby("state_id", sort=False):
        # Never tie-break on gain_mean: it is an outcome column and would leak
        # the oracle whenever the model predicts a constant. Use only the
        # prediction and the stable row order.
        row = group.sort_values(
            ["predicted_gain"], ascending=False, kind="mergesort"
        ).iloc[0]
        chosen.append(row)
    return pd.DataFrame(chosen)


def evaluate_choice(
    chosen: pd.DataFrame,
    oracle: pd.DataFrame,
    action_column: str,
) -> dict[str, float]:
    merged = chosen[["state_id", action_column]].merge(
        oracle[["state_id", "oracle_action", "oracle_gain"]], on="state_id", how="left"
    )
    actual = chosen[["state_id", "gain_mean"]].rename(columns={"gain_mean": "chosen_gain"})
    merged = merged.merge(actual, on="state_id", how="left")
    merged["chosen_gain"] = merged["chosen_gain"].fillna(0.0)
    merged["regret"] = merged["oracle_gain"] - merged["chosen_gain"]
    return {
        "states": int(len(merged)),
        "top1_accuracy": float(
            (merged[action_column] == merged["oracle_action"]).mean()
        ),
        "chosen_gain_mean": float(merged["chosen_gain"].mean()),
        "oracle_gain_mean": float(merged["oracle_gain"].mean()),
        "regret_mean": float(merged["regret"].mean()),
        "regret_median": float(merged["regret"].median()),
        "chosen_positive_rate": float((merged["chosen_gain"] > 0).mean()),
    }


def fixed_choice(
    test_states: pd.DataFrame, action_rows: pd.DataFrame, action_type: str
) -> pd.DataFrame:
    available = action_rows[action_rows["action_type"] == action_type]
    chosen = test_states[["state_id"]].merge(
        available[["state_id", "action_type", "gain_mean"]],
        on="state_id",
        how="left",
    )
    chosen["action_type"] = action_type
    chosen["gain_mean"] = chosen["gain_mean"].fillna(0.0)
    return chosen


def random_choice(
    test_states: pd.DataFrame,
    action_rows: pd.DataFrame,
    seed: int,
    draws: int = 200,
) -> dict[str, float]:
    rng = np.random.default_rng(seed)
    by_state = {
        state_id: group["gain_mean"].to_numpy()
        for state_id, group in action_rows.groupby("state_id", sort=False)
    }
    regrets: list[float] = []
    for _ in range(draws):
        gains: list[float] = []
        for state_id in test_states["state_id"]:
            values = by_state.get(state_id)
            gains.append(float(rng.choice(values)) if values is not None and len(values) else 0.0)
        gains_arr = np.asarray(gains)
        oracle = test_states["oracle_gain"].to_numpy()
        regrets.append(float(np.mean(oracle - gains_arr)))
    return {
        "draws": draws,
        "chosen_gain_mean": float(
            np.mean(test_states["oracle_gain"].to_numpy()) - np.mean(regrets)
        ),
        "regret_mean": float(np.mean(regrets)),
        "regret_std": float(np.std(regrets)),
    }


def markdown_table(rows: list[dict[str, Any]], columns: list[str]) -> str:
    lines = [
        "| " + " | ".join(columns) + " |",
        "|" + "|".join(["---"] * len(columns)) + "|",
    ]
    for row in rows:
        lines.append(
            "| "
            + " | ".join(
                f"{row.get(column, 0):.3f}"
                if isinstance(row.get(column), float)
                else str(row.get(column, ""))
                for column in columns
            )
            + " |"
        )
    return "\n".join(lines)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--data-dir", default="experiments/learned-search/data")
    parser.add_argument(
        "--decisions-pattern",
        default="**/action-decisions-*.jsonl",
        help="glob relative to --data-dir",
    )
    parser.add_argument("--out", default="")
    parser.add_argument("--test-fraction", type=float, default=0.25)
    parser.add_argument("--seed", type=int, default=42)
    parser.add_argument("--max-iter", type=int, default=200)
    parser.add_argument("--max-leaf-nodes", type=int, default=15)
    parser.add_argument("--min-samples-leaf", type=int, default=20)
    parser.add_argument("--learning-rate", type=float, default=0.05)
    parser.add_argument("--l2-regularization", type=float, default=1.0)
    parser.add_argument(
        "--relative-only",
        action="store_true",
        help="drop absolute score columns; test transferable state features",
    )
    parser.add_argument(
        "--test-run",
        default="",
        help="force one run_id as the held-out run (leave-one-run-out evaluation)",
    )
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

    print(f"loaded {len(records)} states, {len(actions)} (state, action) rows")
    print(
        f"runs={states['run_id'].nunique()} instances={states['instance_id'].nunique()} "
        f"actions={sorted(actions['action_type'].unique())}"
    )

    positive = float((states["oracle_gain"] > 0).mean())
    print(
        f"oracle positive={positive:.1%}  gain mean={states['oracle_gain'].mean():.1f} "
        f"median={states['oracle_gain'].median():.1f} "
        f"p90={states['oracle_gain'].quantile(0.9):.1f}"
    )
    print("oracle labels:", dict(Counter(states["oracle_action"])))

    per_action = []
    for action_type, group in actions.groupby("action_type"):
        per_action.append(
            {
                "action": action_type,
                "n": int(len(group)),
                "positive_rate": float((group["gain_mean"] > 0).mean()),
                "gain_mean": float(group["gain_mean"].mean()),
                "gain_median": float(group["gain_mean"].median()),
                "gain_max": float(group["gain_max"].max()),
                "gain_per_second_mean": float(
                    group["gain_per_second_mean"].mean()
                ),
                "time_ms_mean": float(group["time_ms_mean"].mean()),
                "recovered_rate": float(group["recovered_rate"].mean()),
            }
        )
    print("\nper-action:")
    print(
        markdown_table(
            per_action,
            [
                "action",
                "n",
                "positive_rate",
                "gain_mean",
                "gain_median",
                "gain_max",
                "gain_per_second_mean",
                "time_ms_mean",
                "recovered_rate",
            ],
        )
    )

    train_idx, test_idx, split_name = split_states(
        states, args.test_fraction, args.seed
    )
    if args.test_run:
        run_ids = states["run_id"].astype(str)
        if args.test_run not in set(run_ids):
            print(f"test run not found: {args.test_run}")
            print("available:", sorted(set(run_ids)))
            return 1
        test_idx = np.where(run_ids == args.test_run)[0]
        train_idx = np.where(run_ids != args.test_run)[0]
        split_name = f"held_out_run:{args.test_run}"
    train_states = states.iloc[train_idx].copy()
    test_states = states.iloc[test_idx].copy()
    train_ids = set(train_states["state_id"])
    test_ids = set(test_states["state_id"])
    train_actions = actions[actions["state_id"].isin(train_ids)].copy()
    test_actions = actions[actions["state_id"].isin(test_ids)].copy()

    print(
        f"\nsplit={split_name} train_states={len(train_states)} "
        f"test_states={len(test_states)} "
        f"train_actions={len(train_actions)} test_actions={len(test_actions)}"
    )
    if len(test_states) == 0 or len(train_states) == 0:
        print("split produced an empty side; lower --test-fraction")
        return 1

    # Need test rows for every state/action pair; keep only states with at
    # least one measured action in the test split.
    test_states = test_states[test_states["state_id"].isin(set(test_actions["state_id"]))]
    if test_states.empty:
        print("no test states with measured actions")
        return 1

    feature_columns = numeric_feature_columns(
        train_actions, relative_only=args.relative_only
    )
    # The same feature schema must exist in test rows.
    feature_columns = [c for c in feature_columns if c in test_actions.columns]

    results: dict[str, Any] = {
        "data_dir": args.data_dir,
        "decisions_pattern": args.decisions_pattern,
        "states": int(len(states)),
        "action_rows": int(len(actions)),
        "runs": int(states["run_id"].nunique()),
        "instances": int(states["instance_id"].nunique()),
        "oracle_positive_rate": positive,
        "oracle_gain_mean": float(states["oracle_gain"].mean()),
        "oracle_gain_median": float(states["oracle_gain"].median()),
        "oracle_gain_p90": float(states["oracle_gain"].quantile(0.9)),
        "oracle_label_counts": dict(Counter(states["oracle_action"])),
        "per_action": per_action,
        "split": split_name,
        "train_states": int(len(train_states)),
        "test_states": int(len(test_states)),
        "features": len(feature_columns),
    }

    # Majority action from the training split.
    majority_action = Counter(train_states["oracle_action"]).most_common(1)[0][0]
    majority_chosen = fixed_choice(test_states, test_actions, majority_action)
    majority_chosen["action_type"] = majority_action
    results["majority"] = {
        "action": majority_action,
        **evaluate_choice(majority_chosen, oracle, "action_type"),
    }
    print(
        f"\nmajority ({majority_action}): "
        f"top1={results['majority']['top1_accuracy']:.3f} "
        f"gain={results['majority']['chosen_gain_mean']:.1f} "
        f"regret={results['majority']['regret_mean']:.1f}"
    )

    for action_type in ACTION_TYPES:
        if action_type not in set(test_actions["action_type"]):
            continue
        chosen = fixed_choice(test_states, test_actions, action_type)
        results[f"always_{action_type}"] = evaluate_choice(
            chosen, oracle, "action_type"
        )
        print(
            f"always_{action_type}: "
            f"gain={results[f'always_{action_type}']['chosen_gain_mean']:.1f} "
            f"regret={results[f'always_{action_type}']['regret_mean']:.1f}"
        )

    results["random"] = random_choice(test_states, test_actions, args.seed)
    print(
        f"random: gain={results['random']['chosen_gain_mean']:.1f} "
        f"regret={results['random']['regret_mean']:.1f}"
    )

    # GBDT regressor: predict mean gain for each (state, action).
    if len(feature_columns) >= 3 and len(train_actions) >= 20:
        regressor = HistGradientBoostingRegressor(
            max_iter=args.max_iter,
            learning_rate=args.learning_rate,
            max_leaf_nodes=args.max_leaf_nodes,
            min_samples_leaf=args.min_samples_leaf,
            l2_regularization=args.l2_regularization,
            random_state=args.seed,
        )
        regressor.fit(
            train_actions[feature_columns].to_numpy(dtype=np.float64),
            train_actions["gain_mean"].to_numpy(dtype=np.float64),
        )
        chosen = choose_actions(
            regressor, test_actions, test_actions, feature_columns
        )
        results["gbdt_regressor"] = evaluate_choice(chosen, oracle, "action_type")
        print(
            f"gbdt_regressor: top1={results['gbdt_regressor']['top1_accuracy']:.3f} "
            f"gain={results['gbdt_regressor']['chosen_gain_mean']:.1f} "
            f"regret={results['gbdt_regressor']['regret_mean']:.1f}"
        )

        # GBDT classifier: predict the oracle action label directly.
        label_encoder = LabelEncoder()
        y_train = label_encoder.fit_transform(train_actions["oracle_action"])
        classifier = HistGradientBoostingClassifier(
            max_iter=args.max_iter,
            learning_rate=0.05,
            max_leaf_nodes=15,
            l2_regularization=1.0,
            random_state=args.seed,
        )
        classifier.fit(
            train_actions[feature_columns].to_numpy(dtype=np.float64), y_train
        )
        probabilities = classifier.predict_proba(
            test_actions[feature_columns].to_numpy(dtype=np.float64)
        )
        class_names = label_encoder.classes_
        scored = test_actions[["state_id", "action_type", "gain_mean"]].copy()
        # For each state/action row, probability of that action being oracle.
        action_index = {
            name: index for index, name in enumerate(class_names)
        }
        scored["predicted_probability"] = [
            probabilities[row_index, action_index.get(action_type, 0)]
            for row_index, action_type in enumerate(scored["action_type"])
        ]
        chosen_rows = [
            group.sort_values("predicted_probability", ascending=False).iloc[0]
            for _, group in scored.groupby("state_id", sort=False)
        ]
        chosen = pd.DataFrame(chosen_rows)
        results["gbdt_classifier"] = evaluate_choice(
            chosen, oracle, "action_type"
        )
        print(
            f"gbdt_classifier: top1={results['gbdt_classifier']['top1_accuracy']:.3f} "
            f"gain={results['gbdt_classifier']['chosen_gain_mean']:.1f} "
            f"regret={results['gbdt_classifier']['regret_mean']:.1f}"
        )
    else:
        results["gbdt_regressor"] = {"skipped": "too few rows/features"}
        results["gbdt_classifier"] = {"skipped": "too few rows/features"}

    if args.out:
        os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
        with open(args.out, "w", encoding="utf-8") as handle:
            json.dump(results, handle, indent=2)
        print(f"\nwrote {args.out}")

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
