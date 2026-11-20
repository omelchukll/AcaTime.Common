#!/usr/bin/env python3
"""Local Jev-style decision model for the strategic action dataset.

This is the small, local variant of Jev: a multi-task MLP over the compact
state card + action specification. It predicts:

- expected immediate gain (Huber regression),
- probability that the action improves the state (BCE),
- probability that stopping is the right action (BCE).

At evaluation it picks the action with the highest predicted gain, with a
"stop if nothing is predicted positive" rule. This is intentionally a small
model: the production action dataset is still measured in tens of states, so
the GBDT baseline in `baseline_actions.py` is the gate. Train this only after
the gate passes; the script is here so the next phase is reproducible.

Usage:
    experiments/learned-search/.venv/bin/python \
      experiments/learned-search/train_jev.py \
      --data-dir experiments/learned-search/data/production-strategic-s2 \
      --decisions-pattern '**/action-decisions-*.jsonl' \
      --out experiments/learned-search/runs/jev-strategic-v1
"""

from __future__ import annotations

import argparse
import json
import os
import random
import sys
from typing import Any

import numpy as np
import pandas as pd
import torch
from torch import nn
from torch.utils.data import DataLoader, TensorDataset

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from baseline_actions import (  # noqa: E402
    ACTION_TYPES,
    aggregate_records,
    evaluate_choice,
    fixed_choice,
    load_jsonl,
    numeric_feature_columns,
    random_choice,
    split_states,
)


class JevNet(nn.Module):
    def __init__(self, state_dim: int, action_dim: int, hidden: int = 128):
        super().__init__()
        self.state_encoder = nn.Sequential(
            nn.Linear(state_dim, hidden),
            nn.ReLU(),
            nn.Linear(hidden, hidden),
            nn.ReLU(),
        )
        self.action_encoder = nn.Sequential(
            nn.Linear(action_dim, hidden),
            nn.ReLU(),
            nn.Linear(hidden, hidden),
            nn.ReLU(),
        )
        self.trunk = nn.Sequential(
            nn.Linear(2 * hidden, hidden),
            nn.ReLU(),
        )
        self.gain_head = nn.Linear(hidden, 1)
        self.positive_head = nn.Linear(hidden, 1)
        self.stop_head = nn.Linear(hidden, 1)

    def forward(self, state: torch.Tensor, action: torch.Tensor):
        z = self.trunk(
            torch.cat([self.state_encoder(state), self.action_encoder(action)], dim=-1)
        )
        return (
            self.gain_head(z).squeeze(-1),
            self.positive_head(z).squeeze(-1),
            self.stop_head(z).squeeze(-1),
        )


def set_seed(seed: int) -> None:
    random.seed(seed)
    np.random.seed(seed)
    torch.manual_seed(seed)


def select_device(requested: str) -> torch.device:
    if requested != "auto":
        return torch.device(requested)
    if torch.backends.mps.is_available():
        return torch.device("mps")
    return torch.device("cpu")


def prepare_features(
    train_actions: pd.DataFrame, test_actions: pd.DataFrame, relative_only: bool = False
) -> tuple[list[str], np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
    feature_columns = numeric_feature_columns(
        train_actions, relative_only=relative_only
    )
    feature_columns = [c for c in feature_columns if c not in ("oracle_gain",)]

    # Make the test schema identical to train.
    for column in feature_columns:
        if column not in test_actions.columns:
            test_actions[column] = 0.0

    x_train = (
        train_actions[feature_columns]
        .apply(pd.to_numeric, errors="coerce")
        .fillna(0.0)
        .to_numpy(dtype=np.float32)
    )
    x_test = (
        test_actions[feature_columns]
        .apply(pd.to_numeric, errors="coerce")
        .fillna(0.0)
        .to_numpy(dtype=np.float32)
    )

    mean = x_train.mean(axis=0)
    std = x_train.std(axis=0)
    std[std < 1e-6] = 1.0
    x_train = (x_train - mean) / std
    x_test = (x_test - mean) / std
    return feature_columns, x_train, x_test, mean, std


def choose_with_stop(
    test_actions: pd.DataFrame,
    predicted_gain: np.ndarray,
    predicted_positive: np.ndarray | None = None,
    rule: str = "gain",
    threshold: float = 0.0,
) -> pd.DataFrame:
    scored = test_actions.copy()
    scored["predicted_gain"] = predicted_gain
    if rule == "positive_gain" and predicted_positive is not None:
        scored["decision_score"] = (
            np.maximum(predicted_gain, 0.0) * predicted_positive
        )
    elif rule == "expected_gain" and predicted_positive is not None:
        scored["decision_score"] = predicted_gain * predicted_positive
    else:
        scored["decision_score"] = predicted_gain

    chosen: list[pd.Series] = []
    for _, group in scored.groupby("state_id", sort=False):
        best = group.sort_values("decision_score", ascending=False).iloc[0]
        stop = group[group["action_type"] == "stop"]
        if best["decision_score"] <= threshold and not stop.empty:
            chosen.append(stop.iloc[0])
        else:
            chosen.append(best)
    return pd.DataFrame(chosen)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--data-dir", default="experiments/learned-search/data")
    parser.add_argument(
        "--decisions-pattern", default="**/action-decisions-*.jsonl"
    )
    parser.add_argument("--out", default="experiments/learned-search/runs/jev-strategic-v1")
    parser.add_argument("--test-fraction", type=float, default=0.25)
    parser.add_argument("--seed", type=int, default=42)
    parser.add_argument("--epochs", type=int, default=300)
    parser.add_argument("--batch-size", type=int, default=64)
    parser.add_argument("--hidden", type=int, default=128)
    parser.add_argument("--lr", type=float, default=1e-3)
    parser.add_argument("--weight-decay", type=float, default=1e-4)
    parser.add_argument("--device", default="auto")
    parser.add_argument("--patience", type=int, default=0)
    parser.add_argument("--relative-only", action="store_true")
    parser.add_argument("--test-run", default="")
    parser.add_argument("--positive-weight", type=float, default=1.0)
    parser.add_argument(
        "--decision-rules",
        default="gain,positive_gain,expected_gain",
        help="comma-separated: gain, positive_gain, expected_gain",
    )
    args = parser.parse_args()

    set_seed(args.seed)
    device = select_device(args.device)

    pattern = os.path.join(args.data_dir, args.decisions_pattern)
    records = load_jsonl(pattern)
    if not records:
        print(f"no action decisions found at {pattern}")
        return 1

    states, actions, oracle = aggregate_records(records)
    if states.empty or actions.empty:
        print("no usable action outcomes")
        return 1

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
    test_states = test_states[
        test_states["state_id"].isin(set(test_actions["state_id"]))
    ]
    test_actions = test_actions[
        test_actions["state_id"].isin(set(test_states["state_id"]))
    ]

    if train_actions.empty or test_actions.empty:
        print(
            f"split {split_name} produced empty data "
            f"(train={len(train_actions)}, test={len(test_actions)})"
        )
        return 1

    feature_columns, x_train, x_test, mean, std = prepare_features(
        train_actions, test_actions, relative_only=args.relative_only
    )

    # State features are the same across actions of a state, but the MLP sees
    # a state/action pair. Split the columns by prefix for clarity.
    state_columns = [
        c for c in feature_columns if not c.startswith("action_")
    ]
    action_columns = [c for c in feature_columns if c.startswith("action_")]
    state_idx = [feature_columns.index(c) for c in state_columns]
    action_idx = [feature_columns.index(c) for c in action_columns]

    x_state_train = torch.from_numpy(x_train[:, state_idx]).float()
    x_action_train = torch.from_numpy(x_train[:, action_idx]).float()
    x_state_test = torch.from_numpy(x_test[:, state_idx]).float()
    x_action_test = torch.from_numpy(x_test[:, action_idx]).float()

    gain = train_actions["gain_mean"].to_numpy(dtype=np.float32)
    gain_scale = max(1.0, float(np.std(gain)))
    y_gain = torch.from_numpy(gain / gain_scale).float()
    y_positive = torch.from_numpy((gain > 0).astype(np.float32)).float()
    y_stop = torch.from_numpy(
        (train_actions["action_type"] == "stop").to_numpy(dtype=np.float32)
    ).float()

    dataset = TensorDataset(
        x_state_train, x_action_train, y_gain, y_positive, y_stop
    )
    loader = DataLoader(
        dataset, batch_size=min(args.batch_size, len(dataset)), shuffle=True
    )

    model = JevNet(
        state_dim=len(state_idx),
        action_dim=len(action_idx),
        hidden=args.hidden,
    ).to(device)
    optimizer = torch.optim.AdamW(
        model.parameters(), lr=args.lr, weight_decay=args.weight_decay
    )
    huber = nn.HuberLoss()
    bce = nn.BCEWithLogitsLoss()
    positive_weight = torch.tensor(
        [max(1e-3, args.positive_weight)], device=device
    )
    bce_positive = nn.BCEWithLogitsLoss(pos_weight=positive_weight)

    best_loss = float("inf")
    best_state: dict[str, torch.Tensor] | None = None
    epochs_without_improvement = 0
    history: list[dict[str, float]] = []

    for epoch in range(1, args.epochs + 1):
        model.train()
        total_loss = 0.0
        total_rows = 0
        for batch_state, batch_action, batch_gain, batch_positive, batch_stop in loader:
            batch_state = batch_state.to(device)
            batch_action = batch_action.to(device)
            batch_gain = batch_gain.to(device)
            batch_positive = batch_positive.to(device)
            batch_stop = batch_stop.to(device)

            gain_pred, positive_logit, stop_logit = model(
                batch_state, batch_action
            )
            loss = (
                huber(gain_pred, batch_gain)
                + 0.5 * bce_positive(positive_logit, batch_positive)
                + 0.5 * bce(stop_logit, batch_stop)
            )
            optimizer.zero_grad()
            loss.backward()
            optimizer.step()

            total_loss += float(loss.item()) * len(batch_gain)
            total_rows += len(batch_gain)

        train_loss = total_loss / max(1, total_rows)
        history.append({"epoch": epoch, "train_loss": train_loss})
        if train_loss < best_loss - 1e-5:
            best_loss = train_loss
            best_state = {
                key: value.detach().cpu().clone()
                for key, value in model.state_dict().items()
            }
            epochs_without_improvement = 0
        else:
            epochs_without_improvement += 1
            if args.patience > 0 and epochs_without_improvement >= args.patience:
                break

    if best_state is not None:
        model.load_state_dict(best_state)
    model.eval()

    with torch.no_grad():
        gain_pred, positive_logit, stop_logit = model(
            x_state_test.to(device), x_action_test.to(device)
        )
    predicted_gain = gain_pred.detach().cpu().numpy() * gain_scale
    predicted_positive = torch.sigmoid(positive_logit).detach().cpu().numpy()
    predicted_stop = torch.sigmoid(stop_logit).detach().cpu().numpy()

    test_actions = test_actions.reset_index(drop=True)
    test_actions["predicted_gain"] = predicted_gain
    test_actions["predicted_positive"] = predicted_positive
    test_actions["predicted_stop"] = predicted_stop

    rules = [rule.strip() for rule in args.decision_rules.split(",") if rule.strip()]
    if not rules:
        rules = ["gain"]
    rule_metrics: dict[str, dict[str, float]] = {}
    for rule in rules:
        threshold = 0.05 if rule in ("positive_gain", "expected_gain") else 0.0
        chosen = choose_with_stop(
            test_actions,
            predicted_gain,
            predicted_positive=predicted_positive,
            rule=rule,
            threshold=threshold,
        )
        rule_metrics[rule] = evaluate_choice(chosen, oracle, "action_type")

    metrics = rule_metrics.get("gain", next(iter(rule_metrics.values())))

    majority_action = (
        train_states["oracle_action"].value_counts().idxmax()
        if not train_states.empty
        else "stop"
    )
    majority_chosen = fixed_choice(test_states, test_actions, majority_action)
    majority_chosen["action_type"] = majority_action
    majority = evaluate_choice(majority_chosen, oracle, "action_type")

    random_metrics = random_choice(test_states, test_actions, args.seed)

    result: dict[str, Any] = {
        "data_dir": args.data_dir,
        "decisions_pattern": args.decisions_pattern,
        "split": split_name,
        "train_states": int(len(train_states)),
        "test_states": int(len(test_states)),
        "train_action_rows": int(len(train_actions)),
        "test_action_rows": int(len(test_actions)),
        "state_features": len(state_idx),
        "action_features": len(action_idx),
        "gain_scale": gain_scale,
        "device": str(device),
        "relative_only": args.relative_only,
        "positive_weight": args.positive_weight,
        "epochs": len(history),
        "best_train_loss": best_loss,
        "jev": metrics,
        "jev_rules": rule_metrics,
        "majority": {"action": majority_action, **majority},
        "random": random_metrics,
        "history": history,
    }

    for rule, rule_result in rule_metrics.items():
        print(
            f"Jev[{rule}]: top1={rule_result['top1_accuracy']:.3f} "
            f"gain={rule_result['chosen_gain_mean']:.1f} "
            f"regret={rule_result['regret_mean']:.1f} "
            f"chosen_positive={rule_result['chosen_positive_rate']:.1%}"
        )
    print(
        f"majority ({majority_action}): top1={majority['top1_accuracy']:.3f} "
        f"gain={majority['chosen_gain_mean']:.1f} "
        f"regret={majority['regret_mean']:.1f}"
    )
    print(
        f"random: gain={random_metrics['chosen_gain_mean']:.1f} "
        f"regret={random_metrics['regret_mean']:.1f}"
    )

    os.makedirs(args.out, exist_ok=True)
    with open(os.path.join(args.out, "metrics.json"), "w", encoding="utf-8") as handle:
        json.dump(result, handle, indent=2)
    torch.save(
        {
            "state_dict": {
                key: value.detach().cpu()
                for key, value in model.state_dict().items()
            },
            "feature_columns": feature_columns,
            "state_columns": state_columns,
            "action_columns": action_columns,
            "mean": mean,
            "std": std,
            "gain_scale": gain_scale,
            "hidden": args.hidden,
            "action_types": ACTION_TYPES,
        },
        os.path.join(args.out, "jev.pt"),
    )
    print(f"wrote {args.out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
