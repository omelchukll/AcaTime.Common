#!/usr/bin/env python3
"""Strategic JEPA: a latent schedule metric for the meta-controller.

The model sees a compact, rule-aware schedule state:
  - a set of series tokens (top-K by heat/structural pressure),
  - a set of rule-hotspot tokens (rule id/value/baseline/delta),
  - a global state vector (relative score, stagnation, population, recent ops).

It is trained on strategic transitions:
  - value head: predict the action's immediate gain,
  - JEPA effect head: predict the latent post-state of the series that moved.

At evaluation the state encoder's latent vector is used as a metric for k-NN
action selection. We compare it, on the same leave-one-run-out split, with:
  - raw-feature k-NN,
  - the value head's direct action ranking,
  - always-continue / always-perturb / always-switch / best fixed action.

This is a *representation* experiment, not a policy fine-tune. If the latent
metric does not beat the raw metric or the best fixed action, the bottleneck
is not the encoder objective; it is the data/state abstraction.

Usage:
    experiments/learned-search/.venv/bin/python \
      experiments/learned-search/train_strategic_jepa.py \
      --data-dir experiments/learned-search/data \
      --decisions-pattern 'production-strategic-rules-s*/action-decisions-*.jsonl' \
      --out experiments/learned-search/runs/strategic-jepa-rules
"""

from __future__ import annotations

import argparse
import copy
import glob
import json
import os
import random
import sys
from collections import defaultdict
from datetime import datetime
from typing import Any

import numpy as np
import pandas as pd
import torch
import torch.nn as nn
import torch.nn.functional as F

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from baseline_actions import (  # noqa: E402
    ABSOLUTE_SCORE_COLUMNS,
    ACTION_TYPES,
    load_jsonl,
    state_features,
)

SERIES_DIM = 12
HOTSPOT_DIM = 12
MAX_SERIES_TOKENS = 32
MAX_HOTSPOT_TOKENS = 8
MAX_POST_TOKENS = 16


def set_seed(seed: int) -> None:
    random.seed(seed)
    np.random.seed(seed)
    torch.manual_seed(seed)


def parse_date_features(value: Any) -> tuple[float, float]:
    if not value:
        return 0.0, 0.0
    try:
        text = str(value).replace("Z", "+00:00")
        dt = datetime.fromisoformat(text)
        return dt.weekday() / 6.0, (dt.toordinal() % 365) / 365.0
    except ValueError:
        return 0.0, 0.0


def series_features(item: dict[str, Any]) -> list[float]:
    dow, doy = parse_date_features(item.get("date"))
    return [
        min(1.0, float(item.get("domain_size") or 0) / 20.0),
        min(1.0, float(item.get("heat") or 0) / 2000.0),
        min(1.0, float(item.get("conflict_degree") or 0) / 20.0),
        min(1.0, float(item.get("structural_score") or 0) / 200.0),
        1.0 if item.get("is_first") else 0.0,
        1.0 if item.get("is_low_days_danger") else 0.0,
        1.0 if item.get("assigned", True) else 0.0,
        dow,
        doy,
        min(1.0, float(item.get("pair") or 0) / 8.0),
        1.0 if item.get("classroom_id") else 0.0,
        1.0,
    ]


def hotspot_features(
    item: dict[str, Any], use_rule_features: bool = True
) -> list[float]:
    dow, doy = parse_date_features(item.get("date"))
    rule_id = min(1.0, float(item.get("rule_id") or 0) / 256.0)
    rule_value = max(-1.0, min(1.0, float(item.get("rule_value") or 0) / 2000.0))
    rule_baseline = max(
        -1.0, min(1.0, float(item.get("rule_baseline") or 0) / 2000.0)
    )
    rule_delta = max(-1.0, min(1.0, float(item.get("rule_delta") or 0) / 2000.0))
    if not use_rule_features:
        rule_id = rule_value = rule_baseline = rule_delta = 0.0
    return [
        min(1.0, float(item.get("weight") or 0) / 2000.0),
        rule_id,
        rule_value,
        rule_baseline,
        rule_delta,
        min(1.0, float(len(item.get("series_keys") or [])) / 10.0),
        min(1.0, float(len(item.get("teacher_ids") or [])) / 10.0),
        min(1.0, float(len(item.get("group_ids") or [])) / 20.0),
        1.0 if str(item.get("source", "")) == "cheap_eval" else 0.0,
        dow,
        doy,
        1.0,
    ]


def action_features(action: dict[str, Any]) -> list[float]:
    action_type = str(action.get("type", "unknown"))
    values = [1.0 if action_type == name else 0.0 for name in ACTION_TYPES]
    values.extend(
        [
            min(1.0, float(action.get("budget_ms") or 0) / 2000.0),
            min(1.0, float(action.get("iterations") or 0) / 100.0),
            min(1.0, float(action.get("series_count") or 0) / 10.0),
            min(1.0, float(action.get("attempts") or 0) / 10.0),
            min(1.0, float(action.get("max_loss") or 0) / 10000.0),
            min(1.0, float(action.get("moves") or 0) / 10.0),
            min(1.0, float(action.get("relocal_iterations") or 0) / 10.0),
            1.0 if str(action.get("portfolio", "")) == "series" else 0.0,
            1.0 if str(action.get("portfolio", "")) == "itc" else 0.0,
        ]
    )
    return values


def global_feature_keys(
    sample_state: dict[str, Any], use_rule_features: bool = True
) -> list[str]:
    keys = sorted(state_features(sample_state).keys())
    keys = [key for key in keys if key not in ABSOLUTE_SCORE_COLUMNS]
    if not use_rule_features:
        keys = [
            key
            for key in keys
            if not key.startswith("hotspot_rule_")
            and not key.startswith("rule_bucket_")
        ]
    return keys


def pad_tokens(
    tokens: list[list[float]], max_tokens: int, dim: int
) -> tuple[np.ndarray, np.ndarray]:
    array = np.zeros((max_tokens, dim), dtype=np.float32)
    mask = np.zeros(max_tokens, dtype=bool)
    for index, token in enumerate(tokens[:max_tokens]):
        array[index] = np.asarray(token, dtype=np.float32)
        mask[index] = True
    return array, mask


def load_snapshots(data_dir: str, pattern: str) -> dict[str, dict[str, Any]]:
    snapshots: dict[str, dict[str, Any]] = {}
    for path in glob.glob(
        os.path.join(data_dir, "**", "snapshot-*.json"), recursive=True
    ):
        try:
            with open(path, "r", encoding="utf-8") as handle:
                snapshot = json.load(handle)
            snapshots[snapshot["snapshot_id"]] = snapshot
        except (json.JSONDecodeError, KeyError, OSError):
            continue
    return snapshots


def build_state_cache(
    records: list[dict[str, Any]],
    snapshots: dict[str, dict[str, Any]],
    global_keys: list[str],
    use_rule_features: bool = True,
    max_series_tokens: int = MAX_SERIES_TOKENS,
) -> dict[str, dict[str, Any]]:
    cache: dict[str, dict[str, Any]] = {}
    for record in records:
        snapshot_id = record["snapshot_id"]
        if snapshot_id in cache:
            continue
        snapshot = snapshots.get(snapshot_id)
        if snapshot is None:
            continue

        series = snapshot.get("series") or []
        # Top-K by heat, then structural pressure. The full production
        # instance has ~900 series; 32 tokens keep the prototype small.
        ranked = sorted(
            series,
            key=lambda item: (
                float(item.get("heat") or 0),
                float(item.get("structural_score") or 0),
                float(item.get("conflict_degree") or 0),
            ),
            reverse=True,
        )
        series_tokens, series_mask = pad_tokens(
            [series_features(item) for item in ranked],
            max_series_tokens,
            SERIES_DIM,
        )
        hotspot_tokens, hotspot_mask = pad_tokens(
            [
                hotspot_features(item, use_rule_features=use_rule_features)
                for item in snapshot.get("hotspots") or []
            ],
            MAX_HOTSPOT_TOKENS,
            HOTSPOT_DIM,
        )
        state = record.get("state") or {}
        global_vector = np.asarray(
            [state_features(state).get(key, 0.0) for key in global_keys],
            dtype=np.float32,
        )
        by_key = {
            item.get("series_key"): item
            for item in series
            if item.get("series_key")
        }
        cache[snapshot_id] = {
            "series": series_tokens,
            "series_mask": series_mask,
            "hotspots": hotspot_tokens,
            "hotspot_mask": hotspot_mask,
            "global": global_vector,
            "by_key": by_key,
            "record": record,
        }
    return cache


def build_samples(
    records: list[dict[str, Any]],
    transitions: list[dict[str, Any]],
    state_cache: dict[str, dict[str, Any]],
    gain_field: str = "gain",
) -> list[dict[str, Any]]:
    post_by_key: dict[tuple[str, str, int], dict[str, Any]] = {}
    for transition in transitions:
        action = transition.get("action") or {}
        key = (
            transition.get("snapshot_id", ""),
            str(action.get("type", "")),
            int(transition.get("repeat", 0)),
        )
        post_by_key[key] = transition.get("post_series") or {}

    samples: list[dict[str, Any]] = []
    for record in records:
        snapshot_id = record["snapshot_id"]
        cached = state_cache.get(snapshot_id)
        if cached is None:
            continue
        for outcome in record.get("outcomes") or []:
            action = outcome.get("action") or {}
            action_type = str(action.get("type", ""))
            repeat = int(outcome.get("repeat", 0))
            post = post_by_key.get((snapshot_id, action_type, repeat), {})
            post_tokens: list[list[float]] = []
            for series_key, position in post.items():
                base = cached["by_key"].get(series_key)
                if base is None:
                    continue
                updated = dict(base)
                updated["date"] = position.get("date", base.get("date"))
                updated["pair"] = position.get("pair", base.get("pair"))
                updated["classroom_id"] = position.get(
                    "classroom_id", base.get("classroom_id")
                )
                post_tokens.append(series_features(updated))

            samples.append(
                {
                    "state_id": (
                        f"{record.get('run_id', '')}:{snapshot_id}:"
                        f"{record.get('population_index', 0)}"
                    ),
                    "run_id": str(record.get("run_id", "")),
                    "snapshot_id": snapshot_id,
                    "action_type": action_type,
                    "repeat": repeat,
                    "gain": float(
                        outcome.get(gain_field, outcome.get("gain")) or 0.0
                    ),
                    "action_features": np.asarray(
                        action_features(action), dtype=np.float32
                    ),
                    "state": cached,
                    "post_tokens": post_tokens,
                }
            )
    return samples


class StrategicJepa(nn.Module):
    def __init__(
        self,
        global_dim: int,
        action_dim: int,
        d_model: int = 64,
        dropout: float = 0.1,
        use_series: bool = True,
        use_hotspots: bool = True,
        use_global: bool = True,
        jepa_target: str = "mean",
    ):
        super().__init__()
        self.use_series = use_series
        self.use_hotspots = use_hotspots
        self.use_global = use_global
        self.jepa_target = jepa_target
        self.series_proj = nn.Linear(SERIES_DIM, d_model)
        self.hotspot_proj = nn.Linear(HOTSPOT_DIM, d_model)
        self.global_proj = nn.Linear(global_dim, d_model)
        self.state_norm = nn.LayerNorm(d_model)
        self.action_mlp = nn.Sequential(
            nn.Linear(action_dim, d_model),
            nn.GELU(),
            nn.Dropout(dropout),
            nn.Linear(d_model, d_model),
        )
        self.value_head = nn.Sequential(
            nn.Linear(2 * d_model, d_model),
            nn.GELU(),
            nn.Dropout(dropout),
            nn.Linear(d_model, 1),
        )
        self.effect_head = nn.Sequential(
            nn.Linear(2 * d_model, d_model),
            nn.GELU(),
            nn.Linear(d_model, d_model),
        )
        # Structured changed-token decoder: a fixed set of effect queries
        # cross-attends to the state tokens and the action.
        self.query_embedding = nn.Parameter(
            torch.randn(MAX_POST_TOKENS, d_model) * 0.02
        )
        self.effect_attn = nn.MultiheadAttention(
            d_model, 4, batch_first=True, dropout=0.0
        )
        self.effect_norm1 = nn.LayerNorm(d_model)
        self.effect_norm2 = nn.LayerNorm(d_model)
        self.effect_ff = nn.Sequential(
            nn.Linear(d_model, 2 * d_model),
            nn.GELU(),
            nn.Linear(2 * d_model, d_model),
        )
        self.target_series_proj = copy.deepcopy(self.series_proj)
        for parameter in self.target_series_proj.parameters():
            parameter.requires_grad_(False)

    @staticmethod
    def masked_mean(z: torch.Tensor, mask: torch.Tensor) -> torch.Tensor:
        weights = mask.float().unsqueeze(-1)
        return (z * weights).sum(dim=1) / weights.sum(dim=1).clamp(min=1.0)

    @staticmethod
    def masked_max(z: torch.Tensor, mask: torch.Tensor) -> torch.Tensor:
        maxed = z.masked_fill(~mask.unsqueeze(-1), -1e9).max(dim=1).values
        return torch.where(
            mask.any(dim=1, keepdim=True), maxed, torch.zeros_like(maxed)
        )

    def encode_state(
        self,
        series: torch.Tensor,
        series_mask: torch.Tensor,
        hotspots: torch.Tensor,
        hotspot_mask: torch.Tensor,
        global_features: torch.Tensor,
        return_memory: bool = False,
    ):
        if not self.use_series:
            series_mask = torch.zeros_like(series_mask)
        if not self.use_hotspots:
            hotspot_mask = torch.zeros_like(hotspot_mask)
        if not self.use_global:
            global_features = torch.zeros_like(global_features)
        series_z = self.series_proj(series)
        hotspot_z = self.hotspot_proj(hotspots)
        series_pool = self.masked_mean(series_z, series_mask) + self.masked_max(
            series_z, series_mask
        )
        hotspot_pool = self.masked_mean(
            hotspot_z, hotspot_mask
        ) + self.masked_max(hotspot_z, hotspot_mask)
        global_z = self.global_proj(global_features)
        z_state = self.state_norm(global_z + series_pool + hotspot_pool)
        if not return_memory:
            return z_state
        memory = torch.cat(
            [series_z, hotspot_z, global_z.unsqueeze(1)], dim=1
        )
        memory_mask = torch.cat(
            [
                series_mask,
                hotspot_mask,
                torch.ones(
                    series_mask.size(0), 1, dtype=torch.bool,
                    device=series_mask.device,
                ),
            ],
            dim=1,
        )
        return z_state, memory, memory_mask

    def forward(
        self,
        series: torch.Tensor,
        series_mask: torch.Tensor,
        hotspots: torch.Tensor,
        hotspot_mask: torch.Tensor,
        global_features: torch.Tensor,
        action: torch.Tensor,
        post_series: torch.Tensor,
        post_mask: torch.Tensor,
    ):
        z_state, memory, memory_mask = self.encode_state(
            series,
            series_mask,
            hotspots,
            hotspot_mask,
            global_features,
            return_memory=True,
        )
        z_action = self.action_mlp(action)
        z_sa = torch.cat([z_state, z_action], dim=-1)
        value = self.value_head(z_sa).squeeze(-1)
        if self.jepa_target == "structured":
            queries = self.query_embedding.unsqueeze(0) + z_action.unsqueeze(1)
            attended, _ = self.effect_attn(
                queries,
                memory,
                memory,
                key_padding_mask=~memory_mask,
                need_weights=False,
            )
            effect = self.effect_norm2(
                queries + self.effect_ff(self.effect_norm1(queries + attended))
            )
            target = self.target_series_proj(post_series)
        else:
            effect = self.effect_head(z_sa)
            target = self.masked_mean(
                self.target_series_proj(post_series), post_mask
            )
        return z_state, value, effect, target

    @torch.no_grad()
    def ema_update(self, momentum: float = 0.99) -> None:
        for source, target in zip(
            self.series_proj.parameters(),
            self.target_series_proj.parameters(),
        ):
            target.mul_(momentum).add_(source, alpha=1.0 - momentum)


def variance_loss(z: torch.Tensor, eps: float = 1e-4) -> torch.Tensor:
    std = torch.sqrt(z.var(dim=0) + eps)
    return F.relu(1.0 - std).mean()


def covariance_loss(z: torch.Tensor) -> torch.Tensor:
    centered = z - z.mean(dim=0, keepdim=True)
    cov = centered.T @ centered / max(1, z.size(0) - 1)
    off_diagonal = cov - torch.diag(torch.diag(cov))
    return off_diagonal.pow(2).sum() / z.size(1)


def stack_batch(samples: list[dict[str, Any]], indices: list[int], device: torch.device):
    batch = [samples[index] for index in indices]
    series = torch.from_numpy(
        np.stack([sample["state"]["series"] for sample in batch])
    ).to(device)
    series_mask = torch.from_numpy(
        np.stack([sample["state"]["series_mask"] for sample in batch])
    ).to(device)
    hotspots = torch.from_numpy(
        np.stack([sample["state"]["hotspots"] for sample in batch])
    ).to(device)
    hotspot_mask = torch.from_numpy(
        np.stack([sample["state"]["hotspot_mask"] for sample in batch])
    ).to(device)
    global_features = torch.from_numpy(
        np.stack([sample["state"]["global_scaled"] for sample in batch])
    ).to(device)
    action = torch.from_numpy(
        np.stack([sample["action_features"] for sample in batch])
    ).to(device)
    post_series = torch.from_numpy(
        np.stack([sample["post_padded"] for sample in batch])
    ).to(device)
    post_mask = torch.from_numpy(
        np.stack([sample["post_mask"] for sample in batch])
    ).to(device)
    gains = torch.tensor(
        [sample["gain_scaled"] for sample in batch], dtype=torch.float32
    ).to(device)
    return (
        series,
        series_mask,
        hotspots,
        hotspot_mask,
        global_features,
        action,
        post_series,
        post_mask,
        gains,
    )


def fit_model(
    train_samples: list[dict[str, Any]],
    global_dim: int,
    action_dim: int,
    device: torch.device,
    epochs: int,
    batch_size: int,
    lr: float,
    weight_decay: float,
    d_model: int,
    dropout: float,
    jepa_weight: float,
    var_weight: float,
    seed: int,
    use_series: bool = True,
    use_hotspots: bool = True,
    use_global: bool = True,
    jepa_target: str = "mean",
) -> StrategicJepa:
    set_seed(seed)
    model = StrategicJepa(
        global_dim=global_dim,
        action_dim=action_dim,
        d_model=d_model,
        dropout=dropout,
        use_series=use_series,
        use_hotspots=use_hotspots,
        use_global=use_global,
        jepa_target=jepa_target,
    ).to(device)
    optimizer = torch.optim.AdamW(
        model.parameters(), lr=lr, weight_decay=weight_decay
    )
    huber = nn.HuberLoss()
    for epoch in range(1, epochs + 1):
        model.train()
        order = list(range(len(train_samples)))
        random.shuffle(order)
        total = 0.0
        rows = 0
        for start in range(0, len(order), batch_size):
            indices = order[start : start + batch_size]
            (
                series,
                series_mask,
                hotspots,
                hotspot_mask,
                global_features,
                action,
                post_series,
                post_mask,
                gains,
            ) = stack_batch(train_samples, indices, device)
            _, value, effect, target = model(
                series,
                series_mask,
                hotspots,
                hotspot_mask,
                global_features,
                action,
                post_series,
                post_mask,
            )
            loss = huber(value, gains)
            has_post = post_mask.any(dim=1)
            if has_post.any() and jepa_weight > 0:
                if jepa_target == "structured":
                    predicted = F.normalize(effect[has_post], dim=-1)
                    target_tokens = F.normalize(
                        target[has_post].detach(), dim=-1
                    )
                    target_mask = post_mask[has_post]
                    distances = torch.cdist(predicted, target_tokens, p=2)
                    distances = distances.masked_fill(
                        ~target_mask.unsqueeze(1), 1e6
                    )
                    loss_pred = distances.min(dim=2).values.mean()
                    loss_target = (
                        distances.min(dim=1)
                        .values.masked_fill(~target_mask, 0.0)
                        .sum()
                        / target_mask.sum().clamp(min=1)
                    )
                    loss = loss + jepa_weight * (loss_pred + loss_target)
                    flat_target = target_tokens[target_mask]
                    if flat_target.size(0) > 1:
                        loss = loss + var_weight * (
                            variance_loss(flat_target)
                            + covariance_loss(flat_target)
                        )
                else:
                    predicted = F.normalize(effect[has_post], dim=-1)
                    target_norm = F.normalize(
                        target[has_post].detach(), dim=-1
                    )
                    loss = loss + jepa_weight * F.smooth_l1_loss(
                        predicted, target_norm
                    )
                    loss = loss + var_weight * (
                        variance_loss(target[has_post].detach())
                        + covariance_loss(target[has_post].detach())
                    )
            optimizer.zero_grad()
            loss.backward()
            nn.utils.clip_grad_norm_(model.parameters(), 5.0)
            optimizer.step()
            model.ema_update(0.99)
            total += float(loss.item()) * len(indices)
            rows += len(indices)
        if epoch == 1 or epoch % 10 == 0 or epoch == epochs:
            print(f"    epoch {epoch:3d} loss={total / max(1, rows):.4f}")
    model.eval()
    return model


@torch.no_grad()
def encode_states(
    model: StrategicJepa,
    states: list[dict[str, Any]],
    device: torch.device,
) -> np.ndarray:
    vectors: list[np.ndarray] = []
    for state in states:
        series = torch.from_numpy(state["series"][None]).to(device)
        series_mask = torch.from_numpy(state["series_mask"][None]).to(device)
        hotspots = torch.from_numpy(state["hotspots"][None]).to(device)
        hotspot_mask = torch.from_numpy(state["hotspot_mask"][None]).to(device)
        global_features = torch.from_numpy(state["global_scaled"][None]).to(device)
        z = model.encode_state(
            series, series_mask, hotspots, hotspot_mask, global_features
        )
        vectors.append(z.cpu().numpy()[0])
    return np.asarray(vectors, dtype=np.float32) if vectors else np.zeros((0, 1))


def state_mean_gains(samples: list[dict[str, Any]]) -> dict[tuple[str, str], float]:
    values: dict[tuple[str, str], list[float]] = defaultdict(list)
    for sample in samples:
        values[(sample["state_id"], sample["action_type"])].append(sample["gain"])
    return {key: float(np.mean(vals)) for key, vals in values.items()}


def oracle_for_states(
    state_ids: list[str], gains: dict[tuple[str, str], float]
) -> dict[str, dict[str, Any]]:
    oracle: dict[str, dict[str, Any]] = {}
    for state_id in state_ids:
        actions = {
            action_type: gains.get((state_id, action_type))
            for action_type in ACTION_TYPES
            if (state_id, action_type) in gains
        }
        if not actions:
            continue
        best = max(actions, key=actions.get)
        best_gain = float(actions[best])
        if best_gain <= 0 and "stop" in actions:
            best = "stop"
            best_gain = 0.0
        oracle[state_id] = {
            "action": best,
            "gain": best_gain,
            "actions": actions,
        }
    return oracle


def metrics_for_choice(
    chosen: dict[str, str],
    oracle: dict[str, dict[str, Any]],
    gains: dict[tuple[str, str], float],
) -> dict[str, float]:
    state_ids = [sid for sid in chosen if sid in oracle]
    if not state_ids:
        return {
            "states": 0,
            "top1_accuracy": 0.0,
            "chosen_gain_mean": 0.0,
            "oracle_gain_mean": 0.0,
            "regret_mean": 0.0,
            "chosen_positive_rate": 0.0,
        }
    top1 = np.mean(
        [1.0 if chosen[sid] == oracle[sid]["action"] else 0.0 for sid in state_ids]
    )
    chosen_gains = [gains.get((sid, chosen[sid]), 0.0) for sid in state_ids]
    oracle_gains = [oracle[sid]["gain"] for sid in state_ids]
    return {
        "states": len(state_ids),
        "top1_accuracy": float(top1),
        "chosen_gain_mean": float(np.mean(chosen_gains)),
        "oracle_gain_mean": float(np.mean(oracle_gains)),
        "regret_mean": float(np.mean(np.array(oracle_gains) - np.array(chosen_gains))),
        "chosen_positive_rate": float(np.mean(np.array(chosen_gains) > 0)),
    }


def knn_choice(
    train_vectors: np.ndarray,
    test_vectors: np.ndarray,
    train_state_ids: list[str],
    test_state_ids: list[str],
    train_gains: dict[tuple[str, str], float],
    k: int,
    metric: str,
) -> dict[str, str]:
    if len(train_vectors) == 0:
        return {sid: "stop" for sid in test_state_ids}
    if metric == "cosine":
        train_norm = train_vectors / np.linalg.norm(
            train_vectors, axis=1, keepdims=True
        ).clip(min=1e-6)
        test_norm = test_vectors / np.linalg.norm(
            test_vectors, axis=1, keepdims=True
        ).clip(min=1e-6)
        distances = 1.0 - test_norm @ train_norm.T
    else:
        distances = np.linalg.norm(
            test_vectors[:, None, :] - train_vectors[None, :, :], axis=2
        )

    chosen: dict[str, str] = {}
    for index, state_id in enumerate(test_state_ids):
        order = np.argsort(distances[index])[: min(k, len(train_state_ids))]
        neighbour_ids = [train_state_ids[i] for i in order]
        scores: dict[str, list[float]] = defaultdict(list)
        for neighbour in neighbour_ids:
            for action_type in ACTION_TYPES:
                value = train_gains.get((neighbour, action_type))
                if value is not None:
                    scores[action_type].append(value)
        if not scores:
            chosen[state_id] = "stop"
            continue
        means = {action: float(np.mean(values)) for action, values in scores.items()}
        best = max(means, key=means.get)
        if means[best] <= 0 and "stop" in means:
            best = "stop"
        chosen[state_id] = best
    return chosen


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--data-dir", default="experiments/learned-search/data")
    parser.add_argument(
        "--decisions-pattern",
        default="production-strategic-rules-s*/action-decisions-*.jsonl",
    )
    parser.add_argument(
        "--transitions-pattern",
        default="production-strategic-rules-s*/action-transitions-*.jsonl",
    )
    parser.add_argument("--out", default="experiments/learned-search/runs/strategic-jepa")
    parser.add_argument("--epochs", type=int, default=50)
    parser.add_argument("--batch-size", type=int, default=32)
    parser.add_argument("--lr", type=float, default=1e-3)
    parser.add_argument("--weight-decay", type=float, default=1e-3)
    parser.add_argument("--d-model", type=int, default=64)
    parser.add_argument("--dropout", type=float, default=0.1)
    parser.add_argument("--jepa-weight", type=float, default=0.5)
    parser.add_argument("--var-weight", type=float, default=0.1)
    parser.add_argument("--knn", default="5,10,15,20")
    parser.add_argument("--seed", type=int, default=42)
    parser.add_argument("--device", default="auto")
    parser.add_argument("--max-folds", type=int, default=0)
    parser.add_argument("--max-series-tokens", type=int, default=MAX_SERIES_TOKENS)
    parser.add_argument("--no-series", action="store_true")
    parser.add_argument("--no-hotspots", action="store_true")
    parser.add_argument("--no-global", action="store_true")
    parser.add_argument("--no-rule-features", action="store_true")
    parser.add_argument(
        "--jepa-target", choices=["mean", "structured"], default="mean"
    )
    parser.add_argument(
        "--gain-field",
        default="gain",
        help="value target field (gain, recovery_gain, recovery_best_gain)",
    )
    args = parser.parse_args()

    device = (
        torch.device("mps")
        if args.device == "auto" and torch.backends.mps.is_available()
        else torch.device("cpu" if args.device == "auto" else args.device)
    )
    set_seed(args.seed)

    decision_pattern = os.path.join(args.data_dir, args.decisions_pattern)
    transition_pattern = os.path.join(args.data_dir, args.transitions_pattern)
    records = load_jsonl(decision_pattern)
    transitions = load_jsonl(transition_pattern)
    if not records:
        print(f"no decisions found at {decision_pattern}")
        return 1
    print(
        f"loaded {len(records)} states, {len(transitions)} transitions "
        f"from {decision_pattern}"
    )

    snapshots = load_snapshots(args.data_dir, "**/snapshot-*.json")
    print(f"loaded {len(snapshots)} snapshots")
    if not snapshots:
        print("no snapshots found; cannot build series tokens")
        return 1

    sample_state = (records[0].get("state") or {})
    use_rule_features = not args.no_rule_features
    global_keys = global_feature_keys(
        sample_state, use_rule_features=use_rule_features
    )
    state_cache = build_state_cache(
        records,
        snapshots,
        global_keys,
        use_rule_features=use_rule_features,
        max_series_tokens=args.max_series_tokens,
    )
    samples = build_samples(
        records,
        transitions,
        state_cache,
        gain_field=args.gain_field,
    )
    if not samples:
        print("no samples with snapshots")
        return 1
    print(
        f"built {len(samples)} samples over {len(state_cache)} states; "
        f"global_features={len(global_keys)}"
    )

    run_ids = sorted({sample["run_id"] for sample in samples})
    print("runs:", run_ids)
    knn_values = [int(value) for value in args.knn.split(",") if value.strip()]

    # Fit the global scaler once per fold below; this is a placeholder for the
    # action dimension, which is fixed.
    action_dim = len(action_features({}))
    results: dict[str, Any] = {
        "data_dir": args.data_dir,
        "decisions_pattern": args.decisions_pattern,
        "states": len(state_cache),
        "samples": len(samples),
        "runs": run_ids,
        "global_features": len(global_keys),
        "folds": {},
        "summary": {},
    }

    fold_ids = run_ids[: args.max_folds] if args.max_folds > 0 else run_ids
    last_model: StrategicJepa | None = None
    last_mean: np.ndarray | None = None
    last_std: np.ndarray | None = None
    for fold_index, held_out in enumerate(fold_ids):
        train_samples = [s for s in samples if s["run_id"] != held_out]
        test_samples = [s for s in samples if s["run_id"] == held_out]
        if not train_samples or not test_samples:
            continue
        print(f"\n=== fold {fold_index + 1}/{len(fold_ids)} held_out={held_out} ===")

        # Standardise global features on training states only.
        train_state_ids = sorted({s["state_id"] for s in train_samples})
        test_state_ids = sorted({s["state_id"] for s in test_samples})
        train_state_vectors = np.stack(
            [
                next(s for s in train_samples if s["state_id"] == sid)["state"]["global"]
                for sid in train_state_ids
            ]
        )
        mean = train_state_vectors.mean(axis=0)
        std = train_state_vectors.std(axis=0)
        std[std < 1e-6] = 1.0
        for sample in samples:
            sample["state"]["global_scaled"] = (
                (sample["state"]["global"] - mean) / std
            ).astype(np.float32)

        # Per-sample post tokens and scaled gains.
        train_gains_raw = np.asarray(
            [s["gain"] for s in train_samples], dtype=np.float32
        )
        gain_scale = max(1.0, float(train_gains_raw.std()))
        for sample in train_samples + test_samples:
            tokens, mask = pad_tokens(
                sample["post_tokens"], MAX_POST_TOKENS, SERIES_DIM
            )
            sample["post_padded"] = tokens
            sample["post_mask"] = mask
            sample["gain_scaled"] = sample["gain"] / gain_scale

        model = fit_model(
            train_samples,
            global_dim=len(global_keys),
            action_dim=action_dim,
            device=device,
            epochs=args.epochs,
            batch_size=args.batch_size,
            lr=args.lr,
            weight_decay=args.weight_decay,
            d_model=args.d_model,
            dropout=args.dropout,
            jepa_weight=args.jepa_weight,
            var_weight=args.var_weight,
            seed=args.seed + fold_index,
            use_series=not args.no_series,
            use_hotspots=not args.no_hotspots,
            use_global=not args.no_global,
            jepa_target=args.jepa_target,
        )
        last_model = model
        last_mean = mean
        last_std = std

        train_states = [
            next(s for s in train_samples if s["state_id"] == sid)["state"]
            for sid in train_state_ids
        ]
        test_states = [
            next(s for s in test_samples if s["state_id"] == sid)["state"]
            for sid in test_state_ids
        ]
        train_latents = encode_states(model, train_states, device)
        test_latents = encode_states(model, test_states, device)
        raw_train = np.stack([s["global_scaled"] for s in train_states])
        raw_test = np.stack([s["global_scaled"] for s in test_states])

        train_gains = state_mean_gains(train_samples)
        test_gains = state_mean_gains(test_samples)
        oracle = oracle_for_states(test_state_ids, test_gains)

        fold: dict[str, Any] = {
            "held_out": held_out,
            "train_states": len(train_state_ids),
            "test_states": len(test_state_ids),
            "train_samples": len(train_samples),
            "test_samples": len(test_samples),
        }

        for k in knn_values:
            latent_choice = knn_choice(
                train_latents,
                test_latents,
                train_state_ids,
                test_state_ids,
                train_gains,
                k=k,
                metric="euclidean",
            )
            fold[f"jepa_knn_{k}"] = metrics_for_choice(
                latent_choice, oracle, test_gains
            )
            raw_choice = knn_choice(
                raw_train,
                raw_test,
                train_state_ids,
                test_state_ids,
                train_gains,
                k=k,
                metric="euclidean",
            )
            fold[f"raw_knn_{k}"] = metrics_for_choice(raw_choice, oracle, test_gains)
            print(
                f"  k={k}: latent regret={fold[f'jepa_knn_{k}']['regret_mean']:.1f} "
                f"raw regret={fold[f'raw_knn_{k}']['regret_mean']:.1f}"
            )

        # Value-head policy: score every available action.
        value_choice: dict[str, str] = {}
        model.eval()
        with torch.no_grad():
            for state_id in test_state_ids:
                state_samples = [s for s in test_samples if s["state_id"] == state_id]
                state = state_samples[0]["state"]
                series = torch.from_numpy(state["series"][None]).to(device)
                series_mask = torch.from_numpy(state["series_mask"][None]).to(device)
                hotspots = torch.from_numpy(state["hotspots"][None]).to(device)
                hotspot_mask = torch.from_numpy(state["hotspot_mask"][None]).to(device)
                global_features = torch.from_numpy(
                    state["global_scaled"][None]
                ).to(device)
                best_action, best_value = "stop", 0.0
                for sample in state_samples:
                    action = torch.from_numpy(
                        sample["action_features"][None]
                    ).to(device)
                    post = torch.from_numpy(sample["post_padded"][None]).to(device)
                    post_mask = torch.from_numpy(sample["post_mask"][None]).to(device)
                    _, value, _, _ = model(
                        series,
                        series_mask,
                        hotspots,
                        hotspot_mask,
                        global_features,
                        action,
                        post,
                        post_mask,
                    )
                    score = float(value.item())
                    if score > best_value:
                        best_action, best_value = sample["action_type"], score
                value_choice[state_id] = best_action
        fold["value_policy"] = metrics_for_choice(value_choice, oracle, test_gains)

        # Fixed baselines on the held-out run.
        for action_type in ACTION_TYPES:
            choice = {sid: action_type for sid in test_state_ids}
            fold[f"always_{action_type}"] = metrics_for_choice(
                choice, oracle, test_gains
            )
            print(
                f"  always_{action_type}: regret="
                f"{fold[f'always_{action_type}']['regret_mean']:.1f}"
            )
        print(
            f"  value policy: top1={fold['value_policy']['top1_accuracy']:.3f} "
            f"regret={fold['value_policy']['regret_mean']:.1f}"
        )

        results["folds"][held_out] = fold

    # Aggregate metrics across folds.
    summary: dict[str, dict[str, float]] = {}
    keys = [
        key
        for key in next(iter(results["folds"].values())).keys()
        if key
        not in {
            "held_out",
            "train_states",
            "test_states",
            "train_samples",
            "test_samples",
        }
    ]
    for key in keys:
        regrets = [
            fold[key]["regret_mean"]
            for fold in results["folds"].values()
            if key in fold
        ]
        top1 = [
            fold[key]["top1_accuracy"]
            for fold in results["folds"].values()
            if key in fold
        ]
        if regrets:
            summary[key] = {
                "mean_regret": float(np.mean(regrets)),
                "mean_top1": float(np.mean(top1)),
                "folds": len(regrets),
            }
    results["summary"] = summary

    print("\nsummary (mean LORO regret / top1):")
    for key, value in sorted(summary.items(), key=lambda item: item[1]["mean_regret"]):
        print(
            f"  {key:20s} regret={value['mean_regret']:8.1f} "
            f"top1={value['mean_top1']:.3f} folds={value['folds']}"
        )

    os.makedirs(args.out, exist_ok=True)
    with open(os.path.join(args.out, "metrics.json"), "w", encoding="utf-8") as handle:
        json.dump(results, handle, indent=2)
    if last_model is not None and last_mean is not None and last_std is not None:
        torch.save(
            {
                "state_dict": {
                    key: value.detach().cpu()
                    for key, value in last_model.state_dict().items()
                },
                "global_keys": global_keys,
                "global_mean": last_mean,
                "global_std": last_std,
                "action_dim": action_dim,
                "d_model": args.d_model,
                "dropout": args.dropout,
                "jepa_weight": args.jepa_weight,
                "jepa_target": args.jepa_target,
            },
            os.path.join(args.out, "model.pt"),
        )
    print(f"\nwrote {args.out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
