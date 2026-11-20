#!/usr/bin/env python3
"""Step 4a: structured Jev ranker on the shared meta-schema.

Three variants only:
  1. HGB value baseline
  2. neural Jev value ranker
  3. listwise Jev ranker

Evaluation:
  - stratified group 5-fold CV by run
  - leave-one-domain-out (AcaTime -> ITC and ITC -> AcaTime)
  - baselines: always continue, best fixed action type, oracle

Usage:
    python3 experiments/learned-search/train_jev_meta.py \
      --out experiments/learned-search/data/jev-step4a.json
"""

from __future__ import annotations

import argparse
import json
import math
import os
import random
from collections import Counter, defaultdict
from typing import Any

import numpy as np
import torch
from sklearn.ensemble import HistGradientBoostingRegressor
from sklearn.model_selection import StratifiedGroupKFold
from sklearn.preprocessing import StandardScaler
from torch import nn

FAMILIES = (
    "objective",
    "time",
    "room",
    "distribution",
    "teacher",
    "student",
    "preference",
    "structure",
    "other",
)
SCOPES = ("global", "series", "teacher", "student_group", "room", "time")
ACTION_TYPES = ("continue", "targeted_lns", "exact_sub", "ejection_chain")
SOURCES = (
    "baseline",
    "rule_hotspot",
    "rule_hotspot_exact",
    "rule_hotspot_eject",
    "random_eject",
    "random_exact",
    "random_related",
    "unknown",
)
CANDIDATE_KEYS = (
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
    "free_domain_mean",
    "free_domain_sum",
    "single_blocker_domain_mean",
    "ejectable_domain_mean",
    "ejectable_domain_sum",
    "multi_blocker_domain_mean",
    "same_day_peer_mean",
    "locked_series_count",
    "unlocked_domain_count",
    "external_blocker_count",
)


def mean(values: list[float]) -> float:
    return float(np.mean(values)) if values else 0.0


def median(values: list[float]) -> float:
    return float(np.median(values)) if values else 0.0


def state_features(record: dict[str, Any]) -> dict[str, float]:
    state = record.get("state") or {}
    instance = record.get("instance") or {}
    constraints = record.get("constraints") or []
    entities = record.get("entities") or []
    recent = state.get("recent_ops") or []
    families = Counter(c.get("family", "other") for c in constraints)
    scopes = Counter(c.get("scope", "global") for c in constraints)
    hardness = Counter(c.get("hardness", "soft") for c in constraints)

    features: dict[str, float] = {
        "score_ratio": float(state.get("score_ratio") or 0),
        "best_ratio": float(state.get("best_ratio") or 0),
        "stagnation": float(state.get("stagnation") or 0),
        "elapsed_s": float(state.get("elapsed_s") or 0),
        "remaining_s": float(state.get("remaining_s") or 0),
        "elapsed_fraction": float(state.get("elapsed_fraction") or 0),
        "population_size": float(state.get("population_size") or 0),
        "cheap_engine": float(bool(state.get("cheap_engine"))),
        "domain_acatime": 1.0 if record.get("domain") == "acatime" else 0.0,
        "domain_itc": 1.0 if record.get("domain") == "itc" else 0.0,
        "constraint_count": float(len(constraints)),
        "entity_count": float(len(entities)),
        "hard_count": float(hardness.get("hard", 0)),
        "soft_count": float(hardness.get("soft", 0)),
        "recent_count": float(len(recent)),
    }
    for key in (
        "group_subjects",
        "slots",
        "series",
        "teachers",
        "student_groups",
        "classrooms",
        "days",
        "max_lessons_per_day",
    ):
        features[f"instance_{key}"] = float(instance.get(key) or 0)
    for family in FAMILIES:
        features[f"family_{family}"] = float(families.get(family, 0))
    for scope in SCOPES:
        features[f"scope_{scope}"] = float(scopes.get(scope, 0))

    for prefix, values in (
        ("constraint_weight", [float(c.get("weight") or 0) for c in constraints]),
        ("constraint_delta", [float(c.get("delta") or 0) for c in constraints]),
        ("constraint_series_count", [float(c.get("series_count") or 0) for c in constraints]),
        ("constraint_domain_mean", [float(c.get("domain_mean") or 0) for c in constraints]),
        ("constraint_domain_min", [float(c.get("domain_min") or 0) for c in constraints]),
        ("constraint_heat_mean", [float(c.get("heat_mean") or 0) for c in constraints]),
        ("constraint_free_domain_mean", [float(c.get("free_domain_mean") or 0) for c in constraints]),
        ("constraint_ejectable_domain_mean", [float(c.get("ejectable_domain_mean") or 0) for c in constraints]),
        ("constraint_multi_blocker_mean", [float(c.get("multi_blocker_mean") or 0) for c in constraints]),
        ("constraint_same_day_peer_mean", [float(c.get("same_day_peer_mean") or 0) for c in constraints]),
    ):
        features[f"{prefix}_mean"] = mean(values)
        features[f"{prefix}_max"] = max(values) if values else 0.0
        features[f"{prefix}_sum"] = sum(values)
    features["constraint_low_days_sum"] = sum(
        float(c.get("low_days_count") or 0) for c in constraints
    )
    features["constraint_locked_sum"] = sum(
        float(c.get("locked_count") or 0) for c in constraints
    )

    for key in (
        "heat",
        "domain_size",
        "conflict_degree",
        "structural_score",
        "free_domain_count",
        "single_blocker_domain_count",
        "ejectable_domain_count",
        "multi_blocker_domain_count",
        "unique_blocker_count",
        "same_day_peer_count",
        "min_blockers",
    ):
        values = [
            float((entity.get("features") or {}).get(key) or 0)
            for entity in entities
        ]
        features[f"entity_{key}_mean"] = mean(values)
        features[f"entity_{key}_max"] = max(values) if values else 0.0
    features["entity_low_days_sum"] = sum(
        float((entity.get("features") or {}).get("low_days_danger") or 0)
        for entity in entities
    )

    rewards = [float(op.get("reward") or 0) for op in recent]
    times = [float(op.get("milliseconds") or 0) for op in recent]
    features["recent_reward_sum"] = sum(rewards)
    features["recent_reward_max"] = max(rewards) if rewards else 0.0
    features["recent_accept_rate"] = (
        sum(1 for op in recent if op.get("accepted")) / len(recent) if recent else 0.0
    )
    features["recent_ms_mean"] = mean(times)
    return features


def action_features(action: dict[str, Any]) -> dict[str, float]:
    action_type = action.get("action_type", "unknown")
    source = action.get("source", "unknown")
    candidate = action.get("features") or {}
    features: dict[str, float] = {
        "is_continue": 1.0 if action_type == "continue" else 0.0,
        "targets_count": float(len(action.get("targets") or [])),
    }
    for value in ACTION_TYPES:
        features[f"type_{value}"] = 1.0 if action_type == value else 0.0
    for value in SOURCES:
        features[f"source_{value}"] = 1.0 if source == value else 0.0
    for key in CANDIDATE_KEYS:
        features[f"cand_{key}"] = float(candidate.get(key) or 0)
    return features


def load_states(files: list[str]) -> list[dict[str, Any]]:
    states: list[dict[str, Any]] = []
    for path in files:
        with open(path, encoding="utf-8") as handle:
            for line in handle:
                line = line.strip()
                if not line:
                    continue
                record = json.loads(line)
                state_feat = state_features(record)
                actions = []
                for action in record.get("actions") or []:
                    actions.append(
                        {
                            "action_id": action.get("action_id"),
                            "action_type": action.get("action_type", "unknown"),
                            "source": action.get("source", "unknown"),
                            "features": {**state_feat, **action_features(action)},
                            "delta_raw": float(
                                action.get("outcome", {}).get("delta_vs_continue") or 0
                            ),
                            "delta_norm": float(
                                action.get("outcome", {}).get("delta_norm") or 0
                            ),
                            "recovery_best_gain": float(
                                action.get("outcome", {}).get("recovery_best_gain") or 0
                            ),
                        }
                    )
                states.append(
                    {
                        "state_id": str(record.get("snapshot_id") or record.get("run_id")),
                        "run_id": str(record.get("run_id") or ""),
                        "domain": str(record.get("domain") or ""),
                        "actions": actions,
                    }
                )
    return states


def feature_names(states: list[dict[str, Any]]) -> list[str]:
    return list(states[0]["actions"][0]["features"].keys())


def state_matrix(states: list[dict[str, Any]], names: list[str]) -> tuple[np.ndarray, np.ndarray]:
    rows = []
    masks = []
    for state in states:
        action_rows = []
        mask = []
        for action in state["actions"]:
            action_rows.append([float(action["features"].get(name, 0.0)) for name in names])
            mask.append(1.0)
        rows.append(action_rows)
        masks.append(mask)
    return np.asarray(rows, dtype=np.float32), np.asarray(masks, dtype=np.float32)


def flat_matrix(states: list[dict[str, Any]], names: list[str]) -> tuple[np.ndarray, np.ndarray]:
    rows = []
    labels = []
    for state in states:
        for action in state["actions"]:
            rows.append([float(action["features"].get(name, 0.0)) for name in names])
            labels.append(float(action["delta_norm"]) * 1000.0)
    return np.asarray(rows, dtype=np.float32), np.asarray(labels, dtype=np.float32)


def best_fixed_type(train_states: list[dict[str, Any]]) -> str:
    values: dict[str, list[float]] = defaultdict(list)
    for state in train_states:
        for action in state["actions"]:
            if action["action_type"] != "continue":
                values[action["action_type"]].append(action["delta_raw"])
    if not values:
        return "continue"
    return max(values, key=lambda action_type: mean(values[action_type]))


def first_of_type(state: dict[str, Any], action_type: str) -> int | None:
    for index, action in enumerate(state["actions"]):
        if action["action_type"] == action_type:
            return index
    return None


def choose_fixed(states: list[dict[str, Any]], action_type: str) -> list[int]:
    choices = []
    for state in states:
        index = first_of_type(state, action_type)
        choices.append(index if index is not None else 0)
    return choices


def choose_from_scores(states: list[dict[str, Any]], scores: np.ndarray) -> list[int]:
    choices = []
    for index, state in enumerate(states):
        count = len(state["actions"])
        choices.append(int(np.argmax(scores[index, :count])))
    return choices


def choose_with_threshold(
    states: list[dict[str, Any]],
    score_map: dict[str, np.ndarray],
    threshold: float,
) -> list[int]:
    choices = []
    for state in states:
        scores = score_map[state["state_id"]]
        best = int(np.argmax(scores))
        choices.append(best if scores[best] > threshold else 0)
    return choices


def evaluate(states: list[dict[str, Any]], choices: list[int]) -> dict[str, Any]:
    deltas = []
    chosen_gains = []
    oracle_gains = []
    counts = Counter()
    for state, choice in zip(states, choices):
        actions = state["actions"]
        chosen = actions[choice]
        deltas.append(chosen["delta_raw"])
        chosen_gains.append(chosen["recovery_best_gain"])
        oracle_gains.append(max(0.0, max(a["delta_raw"] for a in actions)))
        counts[chosen["action_type"]] += 1
    return {
        "states": len(states),
        "mean_delta": mean(deltas),
        "median_delta": median(deltas),
        "mean_chosen_gain": mean(chosen_gains),
        "oracle_delta": mean(oracle_gains),
        "mean_regret": mean([o - d for o, d in zip(oracle_gains, deltas)]),
        "wins": sum(1 for d in deltas if d > 1e-9),
        "ties": sum(1 for d in deltas if abs(d) <= 1e-9),
        "losses": sum(1 for d in deltas if d < -1e-9),
        "continue_rate": counts.get("continue", 0) / max(1, len(states)),
        "action_counts": dict(counts),
    }


class ValueJev(nn.Module):
    def __init__(self, input_dim: int, hidden: int = 64):
        super().__init__()
        self.net = nn.Sequential(
            nn.Linear(input_dim, hidden),
            nn.ReLU(),
            nn.Dropout(0.1),
            nn.Linear(hidden, hidden // 2),
            nn.ReLU(),
            nn.Linear(hidden // 2, 1),
        )

    def forward(self, x: torch.Tensor) -> torch.Tensor:
        return self.net(x).squeeze(-1)


class ListwiseJev(nn.Module):
    def __init__(self, input_dim: int, hidden: int = 64):
        super().__init__()
        self.scorer = nn.Sequential(
            nn.Linear(input_dim, hidden),
            nn.ReLU(),
            nn.Dropout(0.1),
            nn.Linear(hidden, hidden // 2),
            nn.ReLU(),
            nn.Linear(hidden // 2, 1),
        )

    def forward(self, x: torch.Tensor) -> torch.Tensor:
        return self.scorer(x).squeeze(-1)


def train_value_model(
    train_x: np.ndarray,
    train_y: np.ndarray,
    epochs: int,
    hidden: int,
    seed: int,
) -> tuple[ValueJev, StandardScaler]:
    scaler = StandardScaler()
    x = scaler.fit_transform(train_x).astype(np.float32)
    y = (train_y / 1000.0).astype(np.float32)
    model = ValueJev(x.shape[1], hidden)
    optimizer = torch.optim.AdamW(model.parameters(), lr=1e-3, weight_decay=1e-4)
    loss_fn = nn.HuberLoss(delta=1.0)
    dataset = torch.utils.data.TensorDataset(torch.from_numpy(x), torch.from_numpy(y))
    loader = torch.utils.data.DataLoader(dataset, batch_size=128, shuffle=True)
    rng = random.Random(seed)
    torch.manual_seed(seed)
    for _ in range(epochs):
        for batch_x, batch_y in loader:
            optimizer.zero_grad()
            loss = loss_fn(model(batch_x), batch_y)
            loss.backward()
            optimizer.step()
    model.eval()
    return model, scaler


def predict_value(
    model: ValueJev,
    scaler: StandardScaler,
    states: list[dict[str, Any]],
    names: list[str],
) -> np.ndarray:
    matrix, _ = state_matrix(states, names)
    flat = matrix.reshape(-1, matrix.shape[-1])
    scaled = scaler.transform(flat).astype(np.float32)
    with torch.no_grad():
        scores = model(torch.from_numpy(scaled)).numpy()
    return scores.reshape(matrix.shape[0], matrix.shape[1])


def train_listwise(
    states: list[dict[str, Any]],
    names: list[str],
    epochs: int,
    hidden: int,
    seed: int,
    tau: float = 0.5,
) -> tuple[ListwiseJev, StandardScaler]:
    matrix, mask = state_matrix(states, names)
    flat = matrix.reshape(-1, matrix.shape[-1])
    scaler = StandardScaler()
    scaled = scaler.fit_transform(flat).astype(np.float32).reshape(matrix.shape)
    targets = []
    for state in states:
        raw = np.asarray([a["delta_raw"] for a in state["actions"]], dtype=np.float32)
        if raw.std() > 1e-6:
            z = (raw - raw.mean()) / raw.std()
        else:
            z = raw
        exp = np.exp(z / tau - np.max(z / tau))
        targets.append(exp / exp.sum())
    target = np.asarray(targets, dtype=np.float32)
    model = ListwiseJev(matrix.shape[-1], hidden)
    optimizer = torch.optim.AdamW(model.parameters(), lr=1e-3, weight_decay=1e-4)
    loss_fn = nn.CrossEntropyLoss()
    rng = random.Random(seed)
    torch.manual_seed(seed)
    indices = list(range(len(states)))
    for _ in range(epochs):
        rng.shuffle(indices)
        for start in range(0, len(indices), 32):
            batch = indices[start : start + 32]
            x = torch.from_numpy(scaled[batch])
            y = torch.from_numpy(target[batch])
            optimizer.zero_grad()
            loss = loss_fn(model(x), y)
            loss.backward()
            optimizer.step()
    model.eval()
    return model, scaler


def predict_listwise(
    model: ListwiseJev,
    scaler: StandardScaler,
    states: list[dict[str, Any]],
    names: list[str],
) -> np.ndarray:
    matrix, _ = state_matrix(states, names)
    flat = matrix.reshape(-1, matrix.shape[-1])
    scaled = scaler.transform(flat).astype(np.float32).reshape(matrix.shape)
    with torch.no_grad():
        scores = model(torch.from_numpy(scaled)).numpy()
    return scores


def grouped_cv(
    states: list[dict[str, Any]],
    names: list[str],
    folds: int,
    epochs: int,
    hidden: int,
    seed: int,
) -> dict[str, Any]:
    state_domains = [state["domain"] for state in states]
    groups = [state["run_id"] for state in states]
    splitter = StratifiedGroupKFold(n_splits=folds, shuffle=True, random_state=seed)
    choices_hgb: dict[str, int] = {}
    choices_value: dict[str, int] = {}
    choices_listwise: dict[str, int] = {}
    choices_fixed: dict[str, int] = {}
    value_score_map: dict[str, np.ndarray] = {}
    hgb_score_map: dict[str, np.ndarray] = {}
    fold_rows = []

    for fold, (train_idx, test_idx) in enumerate(
        splitter.split(np.zeros(len(states)), state_domains, groups)
    ):
        train_states = [states[i] for i in train_idx]
        test_states = [states[i] for i in test_idx]
        train_x, train_y = flat_matrix(train_states, names)
        test_x, _ = flat_matrix(test_states, names)

        hgb = HistGradientBoostingRegressor(
            max_iter=250,
            learning_rate=0.05,
            max_leaf_nodes=15,
            min_samples_leaf=10,
            l2_regularization=1.0,
            random_state=seed,
        )
        hgb.fit(train_x, train_y)
        hgb_scores = hgb.predict(test_x).reshape(len(test_states), -1)
        hgb_choices = choose_from_scores(test_states, hgb_scores)

        value_model, value_scaler = train_value_model(
            train_x, train_y, epochs, hidden, seed + fold
        )
        value_scores = predict_value(value_model, value_scaler, test_states, names)
        value_choices = choose_from_scores(test_states, value_scores)

        listwise_model, listwise_scaler = train_listwise(
            train_states, names, epochs, hidden, seed + 100 + fold
        )
        listwise_scores = predict_listwise(
            listwise_model, listwise_scaler, test_states, names
        )
        listwise_choices = choose_from_scores(test_states, listwise_scores)

        fixed_type = best_fixed_type(train_states)
        fixed_choices = choose_fixed(test_states, fixed_type)
        for state, choice in zip(test_states, hgb_choices):
            choices_hgb[state["state_id"]] = choice
            hgb_index = test_states.index(state)
            hgb_score_map[state["state_id"]] = hgb_scores[hgb_index]
        for state, choice in zip(test_states, value_choices):
            choices_value[state["state_id"]] = choice
            value_index = test_states.index(state)
            value_score_map[state["state_id"]] = value_scores[value_index]
        for state, choice in zip(test_states, listwise_choices):
            choices_listwise[state["state_id"]] = choice
        for state, choice in zip(test_states, fixed_choices):
            choices_fixed[state["state_id"]] = choice

        fold_rows.append(
            {
                "fold": fold,
                "test_states": len(test_states),
                "fixed_type": fixed_type,
                "hgb": evaluate(test_states, hgb_choices),
                "value": evaluate(test_states, value_choices),
                "listwise": evaluate(test_states, listwise_choices),
                "fixed": evaluate(test_states, fixed_choices),
                "continue": evaluate(test_states, [0] * len(test_states)),
                "oracle": evaluate(
                    test_states,
                    [
                        max(
                            range(len(state["actions"])),
                            key=lambda i: state["actions"][i]["delta_raw"],
                        )
                        for state in test_states
                    ],
                ),
            }
        )

    def ordered_choices(choice_map: dict[str, int]) -> list[int]:
        return [choice_map[state["state_id"]] for state in states]

    value_thresholds = {
        str(threshold): evaluate(
            states, choose_with_threshold(states, value_score_map, threshold)
        )
        for threshold in (0.0, 0.0002, 0.0005, 0.001, 0.002, 0.005)
    }
    hgb_thresholds = {
        str(threshold): evaluate(
            states, choose_with_threshold(states, hgb_score_map, threshold)
        )
        for threshold in (0.0, 0.1, 0.25, 0.5, 1.0, 2.0, 5.0)
    }

    return {
        "folds": fold_rows,
        "hgb": evaluate(states, ordered_choices(choices_hgb)),
        "value": evaluate(states, ordered_choices(choices_value)),
        "listwise": evaluate(states, ordered_choices(choices_listwise)),
        "fixed": evaluate(states, ordered_choices(choices_fixed)),
        "continue": evaluate(states, [0] * len(states)),
        "value_thresholds": value_thresholds,
        "hgb_thresholds": hgb_thresholds,
        "oracle": evaluate(
            states,
            [
                max(
                    range(len(state["actions"])),
                    key=lambda i: state["actions"][i]["delta_raw"],
                )
                for state in states
            ],
        ),
    }


def lodo(
    states: list[dict[str, Any]],
    names: list[str],
    epochs: int,
    hidden: int,
    seed: int,
) -> dict[str, Any]:
    result = {}
    for train_domain, test_domain in (("acatime", "itc"), ("itc", "acatime")):
        train_states = [s for s in states if s["domain"] == train_domain]
        test_states = [s for s in states if s["domain"] == test_domain]
        train_x, train_y = flat_matrix(train_states, names)
        hgb = HistGradientBoostingRegressor(
            max_iter=250,
            learning_rate=0.05,
            max_leaf_nodes=15,
            min_samples_leaf=10,
            l2_regularization=1.0,
            random_state=seed,
        )
        hgb.fit(train_x, train_y)
        test_x, _ = flat_matrix(test_states, names)
        hgb_scores = hgb.predict(test_x).reshape(len(test_states), -1)
        hgb_choices = choose_from_scores(test_states, hgb_scores)

        value_model, value_scaler = train_value_model(
            train_x, train_y, epochs, hidden, seed
        )
        value_scores = predict_value(value_model, value_scaler, test_states, names)
        value_choices = choose_from_scores(test_states, value_scores)

        fixed_type = best_fixed_type(train_states)
        fixed_choices = choose_fixed(test_states, fixed_type)
        result[f"{train_domain}_to_{test_domain}"] = {
            "hgb": evaluate(test_states, hgb_choices),
            "value": evaluate(test_states, value_choices),
            "fixed": evaluate(test_states, fixed_choices),
            "continue": evaluate(test_states, [0] * len(test_states)),
        }
    return result


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument(
        "--files",
        default=(
            "experiments/learned-search/data/meta-step3-acatime.jsonl,"
            "experiments/learned-search/data/meta-step3-tg-spr18.jsonl,"
            "experiments/learned-search/data/meta-step3-tg-fal17.jsonl"
        ),
    )
    parser.add_argument(
        "--out",
        default="experiments/learned-search/data/jev-step4a.json",
    )
    parser.add_argument("--folds", type=int, default=5)
    parser.add_argument("--epochs", type=int, default=200)
    parser.add_argument("--hidden", type=int, default=64)
    parser.add_argument("--seed", type=int, default=42)
    args = parser.parse_args()

    files = [value.strip() for value in args.files.split(",") if value.strip()]
    states = load_states(files)
    if not states:
        print("no states loaded")
        return 1
    names = feature_names(states)
    print(
        f"states={len(states)} actions={sum(len(s['actions']) for s in states)} "
        f"features={len(names)} domains={Counter(s['domain'] for s in states)}"
    )

    cv = grouped_cv(
        states, names, args.folds, args.epochs, args.hidden, args.seed
    )
    transfer = lodo(states, names, args.epochs, args.hidden, args.seed)

    result = {
        "states": len(states),
        "features": len(names),
        "files": files,
        "cv": cv,
        "lodo": transfer,
    }
    with open(args.out, "w", encoding="utf-8") as handle:
        json.dump(result, handle, indent=2)

    print("\ngrouped 5-fold CV:")
    for name in ("continue", "fixed", "hgb", "value", "listwise", "oracle"):
        row = cv[name]
        print(
            f"  {name:8s} delta={row['mean_delta']:+8.1f} "
            f"median={row['median_delta']:+8.1f} "
            f"w/t/l={row['wins']}/{row['ties']}/{row['losses']} "
            f"continue={row['continue_rate']:.2f} "
            f"regret={row['mean_regret']:8.1f}"
        )
    print("\nthreshold sweep (post-hoc OOF):")
    for name in ("value_thresholds", "hgb_thresholds"):
        print(f"  {name}:")
        for threshold, row in cv[name].items():
            print(
                f"    {threshold:>8s} delta={row['mean_delta']:+8.1f} "
                f"w/t/l={row['wins']}/{row['ties']}/{row['losses']} "
                f"continue={row['continue_rate']:.2f}"
            )
    print("\nleave-one-domain-out:")
    for key, rows in transfer.items():
        print(f"  {key}:")
        for name in ("continue", "fixed", "hgb", "value"):
            row = rows[name]
            print(
                f"    {name:8s} delta={row['mean_delta']:+8.1f} "
                f"w/t/l={row['wins']}/{row['ties']}/{row['losses']} "
                f"continue={row['continue_rate']:.2f}"
            )
    print(f"\nwrote {args.out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
