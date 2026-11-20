#!/usr/bin/env python3
"""Candidate-level JEPA proposal model.

Difference from train_jepa.py:
  - the encoder has no per-instance positional embedding (set transformer);
  - a per-class destruction head scores every class;
  - the set score is the mean class score over the ruin set;
  - the value head consumes the set score, and a proposal loss trains it to
    predict improvement (-delta);
  - padding masks support variable-size instances;
  - optional cross-instance evaluation (train on one instance, test on another).

Usage:
  # within-instance
  python3 experiments/learned-search/train_jepa_proposal.py \
    --data-dir experiments/learned-search/data/cf-sweep/tg-spr18 \
    --transitions-pattern 'counterfactual-*.jsonl' \
    --run-name proposal-tg --epochs 3 --max-records 12000

  # cross-instance
  python3 experiments/learned-search/train_jepa_proposal.py \
    --data-dir experiments/learned-search/data/cf-sweep/tg-spr18 \
    --eval-data-dir experiments/learned-search/data/cf-sweep/lums-spr18 \
    --transitions-pattern 'counterfactual-*.jsonl' \
    --run-name proposal-transfer --epochs 3
"""

from __future__ import annotations

import argparse
import copy
import json
import os
import random
import time
from collections import defaultdict
from typing import Any

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F
from torch.utils.data import DataLoader, Dataset

import schedule_schema as schema
import train_jepa as base


# ── Dataset / padding ─────────────────────────────────────────────────────

def fmt(value: Any, digits: int = 2) -> str:
    return "n/a" if value is None else f"{value:.{digits}f}"


class ProposalDataset(base.LnsDataset):
    def __init__(self, *args: Any, relation_mode: str = "all", **kwargs: Any):
        self.relation_mode = relation_mode
        super().__init__(*args, **kwargs)
        self._build_relation_graph()
        self.state_groups: dict[str, list[int]] = defaultdict(list)
        for i, row in enumerate(self.rows):
            key = row.get("state_hash") or schema.state_hash(row["state_before"])
            self.state_groups[key].append(i)
        self._effect_cache: dict[str, tuple[np.ndarray, np.ndarray]] = {}
        self.feature_dim = self.static_features.shape[1] + self._dynamic(
            [0] * self.n_classes
        ).shape[1]

    def _build_relation_graph(self) -> None:
        n = self.n_classes
        hard = np.zeros((n, n), dtype=np.float32)
        same_days = np.zeros((n, n), dtype=np.float32)
        same_time = np.zeros((n, n), dtype=np.float32)
        precedence = np.zeros((n, n), dtype=np.float32)
        soft_other = np.zeros((n, n), dtype=np.float32)

        def add(matrix: np.ndarray, i: int | None, j: int | None) -> None:
            if i is None or j is None or i == j:
                return
            matrix[i, j] = 1.0
            matrix[j, i] = 1.0

        for i, c in enumerate(self.classes):
            for partner in c.get("saPartners", []):
                add(hard, i, self.class_index.get(int(partner)))
            for partner in c.get("noPartners", []):
                add(hard, i, self.class_index.get(int(partner)))
            for partner in c.get("travelMax", {}):
                add(hard, i, self.class_index.get(int(partner)))
            for partner in c.get("sameDaysPartners", []):
                add(same_days, i, self.class_index.get(int(partner)))
            for partner in c.get("sameTimePartners", []):
                add(same_time, i, self.class_index.get(int(partner)))

        for distribution in self.meta.get("distributions", []):
            ids = [
                self.class_index[int(cid)]
                for cid in distribution.get("classes", [])
                if int(cid) in self.class_index
            ]
            if len(ids) < 2:
                continue
            base_type = str(distribution.get("type", "")).split("(")[0]
            required = bool(distribution.get("required", False))
            if base_type in ("SameAttendees", "NotOverlap", "SameRoom"):
                target = hard if required else soft_other
            elif base_type == "Precedence":
                target = precedence
            elif base_type == "SameDays":
                target = same_days
            elif base_type == "SameTime":
                target = same_time
            else:
                target = soft_other
            for a in range(len(ids)):
                for b in range(a + 1, len(ids)):
                    add(target, ids[a], ids[b])

        self.hard_adj = hard
        self.same_days_adj = same_days
        self.same_time_adj = same_time
        self.precedence_adj = precedence
        self.soft_adj = np.clip(same_days + same_time + precedence + soft_other, 0.0, 1.0)
        self.candidate_counts = np.array(
            [len(c["times"]) for c in self.classes], dtype=np.float32
        )
        self._max_candidate_count = max(1.0, float(self.candidate_counts.max()))

        degree_denom = max(1, n - 1)
        relation_static = np.stack([
            hard.sum(axis=1) / degree_denom,
            self.soft_adj.sum(axis=1) / degree_denom,
            same_days.sum(axis=1) / degree_denom,
            same_time.sum(axis=1) / degree_denom,
            precedence.sum(axis=1) / degree_denom,
        ], axis=1).astype(np.float32)
        if self.relation_mode in ("static", "all"):
            self.static_features = np.concatenate(
                [self.static_features, relation_static], axis=1
            )

    def _dynamic(self, state: list[int]) -> np.ndarray:
        base_dynamic = super()._dynamic(state)
        penalty = base_dynamic[:, 5]
        hot = (penalty > 0).astype(np.float32)
        domain = self.candidate_counts / self._max_candidate_count
        hard_degree = np.maximum(1.0, self.hard_adj.sum(axis=1))
        soft_degree = np.maximum(1.0, self.soft_adj.sum(axis=1))
        if self.relation_mode not in ("dynamic", "all"):
            return base_dynamic
        relation_dynamic = np.stack([
            (self.hard_adj @ penalty) / hard_degree,
            (self.soft_adj @ penalty) / soft_degree,
            (self.hard_adj @ hot) / hard_degree,
            (self.soft_adj @ hot) / soft_degree,
            (self.hard_adj @ domain) / hard_degree,
            (self.soft_adj @ domain) / soft_degree,
        ], axis=1).astype(np.float32)
        return np.concatenate([base_dynamic, relation_dynamic], axis=1)

    def _action_relation(self, mask: np.ndarray) -> np.ndarray:
        mask = mask.astype(np.float32)
        n = self.n_classes
        size = float(mask.sum())
        if size == 0:
            return np.zeros(6, dtype=np.float32)
        rest = 1.0 - mask
        inv_size = 1.0 / size
        inv_rest = 1.0 / max(1.0, n - size)
        hard_in = float(mask @ self.hard_adj @ mask) * inv_size * inv_size
        hard_out = float(mask @ self.hard_adj @ rest) * inv_size * inv_rest
        soft_in = float(mask @ self.soft_adj @ mask) * inv_size * inv_size
        soft_out = float(mask @ self.soft_adj @ rest) * inv_size * inv_rest
        hard_ratio = hard_in / (hard_in + hard_out + 1e-6)
        soft_ratio = soft_in / (soft_in + soft_out + 1e-6)
        return np.array(
            [hard_in, hard_out, soft_in, soft_out, hard_ratio, soft_ratio],
            dtype=np.float32,
        )

    def _state_effects(self, key: str) -> tuple[np.ndarray, np.ndarray]:
        """Marginal inclusion effect per class.

        effect(c) = mean(delta | c not in ruin) - mean(delta | c in ruin)

        Positive means including c is associated with a lower cost (better).
        The estimate is correlational: sets differ in more than one class.
        """
        if key in self._effect_cache:
            return self._effect_cache[key]

        indices = self.state_groups.get(key, [])
        n = self.n_classes
        if len(indices) < 2:
            effect = np.zeros(n, dtype=np.float32)
            mask = np.zeros(n, dtype=bool)
            self._effect_cache[key] = (effect, mask)
            return effect, mask

        masks = np.zeros((len(indices), n), dtype=np.float32)
        deltas = np.zeros(len(indices), dtype=np.float32)
        for j, row_index in enumerate(indices):
            row = self.rows[row_index]
            deltas[j] = float(row["outcome"]["delta"])
            for cid in row["action"].get("ruin_class_ids", []):
                class_index = self.class_index.get(int(cid))
                if class_index is not None:
                    masks[j, class_index] = 1.0

        in_count = masks.sum(axis=0)
        in_sum = masks.T @ deltas
        total_count = len(indices)
        total_sum = float(deltas.sum())
        out_count = total_count - in_count
        out_sum = total_sum - in_sum
        valid = (in_count > 0) & (out_count > 0)
        effect = np.zeros(n, dtype=np.float32)
        effect[valid] = out_sum[valid] / out_count[valid] - in_sum[valid] / in_count[valid]
        if float(deltas.max() - deltas.min()) < 1e-9:
            valid[:] = False

        self._effect_cache[key] = (effect, valid)
        return effect, valid

    def __getitem__(self, index: int) -> dict[str, Any]:
        item = super().__getitem__(index)
        row = self.rows[index]
        key = row.get("state_hash") or schema.state_hash(row["state_before"])
        effect, effect_mask = self._state_effects(key)
        item["class_effect"] = torch.from_numpy(effect)
        item["class_effect_mask"] = torch.from_numpy(effect_mask)
        if self.relation_mode in ("action", "all"):
            item["action_relation"] = torch.from_numpy(
                self._action_relation(item["action_mask"].numpy())
            )
        else:
            item["action_relation"] = torch.zeros(6, dtype=torch.float32)

        changed_mask = np.zeros(self.n_classes, dtype=bool)
        for class_id in row["outcome"].get("changed", {}):
            class_index = self.class_index.get(int(class_id))
            if class_index is not None:
                changed_mask[class_index] = True
        item["changed_mask"] = torch.from_numpy(changed_mask)
        item["state_hash"] = f"{item['instance_id']}:{item['state_hash']}"
        return item


def pad_collate(batch: list[dict[str, Any]]) -> dict[str, Any]:
    n_max = max(int(item["features"].shape[0]) for item in batch)
    n_features = int(batch[0]["features"].shape[1])
    size = len(batch)
    features = torch.zeros(size, n_max, n_features, dtype=torch.float32)
    post_features = torch.zeros(size, n_max, n_features, dtype=torch.float32)
    action_mask = torch.zeros(size, n_max, dtype=torch.bool)
    padding_mask = torch.ones(size, n_max, dtype=torch.bool)
    class_effect = torch.zeros(size, n_max, dtype=torch.float32)
    class_effect_mask = torch.zeros(size, n_max, dtype=torch.bool)
    changed_mask = torch.zeros(size, n_max, dtype=torch.bool)
    for i, item in enumerate(batch):
        n = int(item["features"].shape[0])
        features[i, :n] = item["features"]
        post_features[i, :n] = item["post_features"]
        action_mask[i, :n] = item["action_mask"]
        padding_mask[i, :n] = False
        class_effect[i, :n] = item["class_effect"]
        class_effect_mask[i, :n] = item["class_effect_mask"]
        changed_mask[i, :n] = item["changed_mask"]
    return {
        "features": features,
        "post_features": post_features,
        "action_mask": action_mask,
        "padding_mask": padding_mask,
        "class_effect": class_effect,
        "class_effect_mask": class_effect_mask,
        "changed_mask": changed_mask,
        "action_relation": torch.stack([b["action_relation"] for b in batch]),
        "seed_index": torch.tensor([b["seed_index"] for b in batch], dtype=torch.long),
        "strategy": torch.tensor([b["strategy"] for b in batch], dtype=torch.long),
        "ruin_size": torch.tensor([b["ruin_size"] for b in batch], dtype=torch.float32),
        "raw_delta": torch.tensor([b["raw_delta"] for b in batch], dtype=torch.float32),
        "state_hash": [b["state_hash"] for b in batch],
        "instance_id": [b["instance_id"] for b in batch],
        "iteration": [b["iteration"] for b in batch],
        "changed_count": [b["changed_count"] for b in batch],
    }


# ── Model ─────────────────────────────────────────────────────────────────

class SetEncoder(nn.Module):
    """Permutation-invariant encoder: no per-instance positional embedding."""

    def __init__(self, in_features: int, d_model: int, layers: int, heads: int):
        super().__init__()
        self.input_proj = nn.Linear(in_features, d_model)
        layer = nn.TransformerEncoderLayer(
            d_model=d_model,
            nhead=heads,
            dim_feedforward=4 * d_model,
            dropout=0.0,
            activation="gelu",
            batch_first=True,
            norm_first=True,
        )
        self.transformer = nn.TransformerEncoder(
            layer, num_layers=layers, enable_nested_tensor=False
        )

    def forward(self, x: torch.Tensor, padding_mask: torch.Tensor | None = None) -> torch.Tensor:
        return self.transformer(self.input_proj(x), src_key_padding_mask=padding_mask)


class ProposalJepaModel(nn.Module):
    def __init__(
        self,
        in_features: int,
        d_model: int,
        layers: int,
        heads: int,
        action_relation_dim: int = 6,
        jepa_target: str = "pooled",
    ):
        super().__init__()
        self.jepa_target = jepa_target
        self.encoder = SetEncoder(in_features, d_model, layers, heads)
        self.target_encoder = copy.deepcopy(self.encoder)
        for parameter in self.target_encoder.parameters():
            parameter.requires_grad_(False)

        self.strategy_embed = nn.Embedding(2, 8)
        action_dim = 3 * d_model + 8 + 2 + action_relation_dim
        self.action_encoder = nn.Sequential(
            nn.Linear(action_dim, d_model),
            nn.GELU(),
            nn.Linear(d_model, d_model),
        )
        self.class_head = nn.Sequential(
            nn.Linear(d_model, d_model),
            nn.GELU(),
            nn.Linear(d_model, 1),
        )
        self.value_head = nn.Sequential(
            nn.Linear(2 * d_model + 1, d_model),
            nn.GELU(),
            nn.Dropout(0.1),
            nn.Linear(d_model, 1),
        )
        if jepa_target == "changed":
            self.token_jepa_head = nn.Sequential(
                nn.Linear(2 * d_model, d_model),
                nn.GELU(),
                nn.Linear(d_model, d_model),
            )
        else:
            self.jepa_head = nn.Sequential(
                nn.Linear(2 * d_model, d_model),
                nn.GELU(),
                nn.Linear(d_model, d_model),
            )

    @staticmethod
    def masked_mean(z: torch.Tensor, valid: torch.Tensor) -> torch.Tensor:
        weights = valid.float().unsqueeze(-1)
        return (z * weights).sum(dim=1) / weights.sum(dim=1).clamp(min=1.0)

    def encode_action(
        self,
        z: torch.Tensor,
        mask: torch.Tensor,
        seed_index: torch.Tensor,
        strategy: torch.Tensor,
        ruin_size: torch.Tensor,
        action_relation: torch.Tensor,
    ) -> torch.Tensor:
        m = mask.float().unsqueeze(-1)
        mean = (z * m).sum(dim=1) / m.sum(dim=1).clamp(min=1.0)
        maxed = z.masked_fill(~mask.unsqueeze(-1), -1e9).max(dim=1).values
        seed = z[torch.arange(z.size(0), device=z.device), seed_index]
        scalar = torch.stack([ruin_size, 1.0 - ruin_size], dim=-1)
        action = torch.cat(
            [mean, maxed, seed, self.strategy_embed(strategy), scalar, action_relation],
            dim=-1,
        )
        return self.action_encoder(action)

    def forward(
        self,
        features: torch.Tensor,
        post_features: torch.Tensor | None,
        action_mask: torch.Tensor,
        padding_mask: torch.Tensor,
        seed_index: torch.Tensor,
        strategy: torch.Tensor,
        ruin_size: torch.Tensor,
        action_relation: torch.Tensor,
        compute_jepa: bool,
    ) -> tuple[torch.Tensor, torch.Tensor, torch.Tensor | None, torch.Tensor | None, torch.Tensor | None]:
        valid = ~padding_mask
        z = self.encoder(features, padding_mask)
        z_t = self.masked_mean(z, valid)

        class_score = self.class_head(z).squeeze(-1)
        selected = action_mask & valid
        set_score = (class_score * selected.float()).sum(dim=1) / selected.float().sum(dim=1).clamp(min=1.0)

        action = self.encode_action(
            z, selected, seed_index, strategy, ruin_size, action_relation
        )
        value = self.value_head(
            torch.cat([z_t, action, set_score.unsqueeze(-1)], dim=-1)
        ).squeeze(-1)

        if not compute_jepa:
            return value, set_score, class_score, None, None

        with torch.no_grad():
            target_tokens = self.target_encoder(post_features, padding_mask)

        if self.jepa_target == "changed":
            action_expanded = action.unsqueeze(1).expand(-1, z.size(1), -1)
            predicted = self.token_jepa_head(
                torch.cat([z, action_expanded], dim=-1)
            )
            return value, set_score, class_score, predicted, target_tokens

        z_target = self.masked_mean(target_tokens, valid)
        predicted = self.jepa_head(torch.cat([z_t, action], dim=-1))
        return value, set_score, class_score, predicted, z_target

    @torch.no_grad()
    def ema_update(self, momentum: float = 0.99) -> None:
        for source, target in zip(self.encoder.parameters(), self.target_encoder.parameters()):
            target.mul_(momentum).add_(source, alpha=1.0 - momentum)


# ── Training / evaluation ─────────────────────────────────────────────────

def run_epoch(
    model: ProposalJepaModel,
    loader: DataLoader,
    optimizer: torch.optim.Optimizer | None,
    device: torch.device,
    mode: str,
    jepa_weight: float,
    ranking_weight: float,
    proposal_weight: float,
    class_effect_weight: float,
    effect_positive_weight: float,
    delta_mean: float,
    delta_std: float,
    nonzero_weight: float,
) -> dict[str, float]:
    model.train(optimizer is not None)
    totals = {
        "total": 0.0, "value": 0.0, "ranking": 0.0,
        "jepa": 0.0, "proposal": 0.0, "class": 0.0,
    }
    count = 0
    for batch in loader:
        features = batch["features"].to(device)
        post_features = batch["post_features"].to(device)
        action_mask = batch["action_mask"].to(device)
        padding_mask = batch["padding_mask"].to(device)
        class_effect = batch["class_effect"].to(device)
        class_effect_mask = batch["class_effect_mask"].to(device) & (~padding_mask)
        changed_mask = batch["changed_mask"].to(device) & (~padding_mask)
        action_relation = batch["action_relation"].to(device)
        seed_index = batch["seed_index"].to(device)
        strategy = batch["strategy"].to(device)
        ruin_size = batch["ruin_size"].to(device)
        raw_delta = batch["raw_delta"].to(device)
        target = (raw_delta - delta_mean) / delta_std

        value, set_score, class_score, predicted, jepa_target = model(
            features, post_features, action_mask, padding_mask,
            seed_index, strategy, ruin_size, action_relation, mode == "jepa",
        )
        weights = 1.0 + (raw_delta != 0).float() * (nonzero_weight - 1.0)
        value_loss = (F.smooth_l1_loss(value, target, reduction="none") * weights).mean()
        rank_loss = base.pairwise_ranking_loss(value, target, batch["state_hash"])
        proposal_loss = F.smooth_l1_loss(set_score, -target)

        effect_target = torch.clamp(class_effect / delta_std, -3.0, 3.0)
        effect_weights = class_effect_mask.float() * (
            1.0 + effect_positive_weight * (effect_target > 0).float()
        )
        class_loss = (
            F.smooth_l1_loss(class_score, effect_target, reduction="none") * effect_weights
        ).sum() / effect_weights.sum().clamp(min=1.0)

        loss = (
            value_loss
            + ranking_weight * rank_loss
            + proposal_weight * proposal_loss
            + class_effect_weight * class_loss
        )
        jepa_loss = value.new_zeros(())
        if mode == "jepa":
            if model.jepa_target == "changed":
                if changed_mask.any():
                    jepa_loss = F.smooth_l1_loss(
                        predicted[changed_mask], jepa_target[changed_mask].detach()
                    )
                var = (
                    base.variance_loss(class_score)
                    + base.variance_loss(jepa_target.mean(dim=1))
                )
            else:
                jepa_loss = F.smooth_l1_loss(predicted, jepa_target.detach())
                var = base.variance_loss(class_score) + base.variance_loss(jepa_target)
            loss = loss + jepa_weight * (jepa_loss + 0.04 * var)

        if optimizer is not None:
            optimizer.zero_grad(set_to_none=True)
            loss.backward()
            torch.nn.utils.clip_grad_norm_(model.parameters(), 1.0)
            optimizer.step()
            model.ema_update()

        batch_count = len(raw_delta)
        totals["total"] += float(loss.detach()) * batch_count
        totals["value"] += float(value_loss.detach()) * batch_count
        totals["ranking"] += float(rank_loss.detach()) * batch_count
        totals["jepa"] += float(jepa_loss.detach()) * batch_count
        totals["proposal"] += float(proposal_loss.detach()) * batch_count
        totals["class"] += float(class_loss.detach()) * batch_count
        count += batch_count
    return {key: value / max(1, count) for key, value in totals.items()}


@torch.no_grad()
def predict(
    model: ProposalJepaModel,
    loader: DataLoader,
    device: torch.device,
    delta_mean: float,
    delta_std: float,
) -> list[dict[str, Any]]:
    model.eval()
    rows: list[dict[str, Any]] = []
    for batch in loader:
        features = batch["features"].to(device)
        action_mask = batch["action_mask"].to(device)
        padding_mask = batch["padding_mask"].to(device)
        action_relation = batch["action_relation"].to(device)
        seed_index = batch["seed_index"].to(device)
        strategy = batch["strategy"].to(device)
        ruin_size = batch["ruin_size"].to(device)
        value, set_score, _, _, _ = model(
            features, None, action_mask, padding_mask,
            seed_index, strategy, ruin_size, action_relation, False,
        )
        pred = value.cpu().numpy() * delta_std + delta_mean
        set_raw = set_score.cpu().numpy()
        for i in range(len(pred)):
            rows.append({
                "state_hash": batch["state_hash"][i],
                "instance_id": batch["instance_id"][i],
                "iteration": batch["iteration"][i],
                "strategy": int(batch["strategy"][i]),
                "ruin_size": float(batch["ruin_size"][i]),
                "raw_delta": float(batch["raw_delta"][i]),
                "pred_delta": float(pred[i]),
                # higher set score = better; negate so ranking_metrics can use
                # the "lower prediction is better" convention.
                "pred_set_score": -float(set_raw[i]),
                "changed_count": batch["changed_count"][i],
            })
    return rows


def training_rows(dataset: ProposalDataset, indices: list[int]) -> list[dict[str, Any]]:
    rows = []
    for i in indices:
        row = dataset.rows[i]
        rows.append({
            "raw_delta": row["outcome"]["delta"],
            "strategy": 1 if row["action"].get("strategy") == "group" else 0,
            "ruin_size": float(row["action"].get("ruin_size", 0)) / max(1, dataset.n_classes),
        })
    return rows


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--data-dir", required=True)
    parser.add_argument("--transitions-pattern", default="counterfactual-*.jsonl")
    parser.add_argument("--eval-data-dir", default=None)
    parser.add_argument("--eval-transitions-pattern", default="counterfactual-*.jsonl")
    parser.add_argument("--out-dir", default=os.path.join(os.path.dirname(__file__), "runs"))
    parser.add_argument("--run-name", default=None)
    parser.add_argument("--mode", choices=["supervised", "jepa"], default="jepa")
    parser.add_argument("--jepa-target", choices=["pooled", "changed"], default="pooled",
                        help="pooled = old target; changed = predict moved-class post-state tokens")
    parser.add_argument("--split", choices=["group", "time"], default="group")
    parser.add_argument("--epochs", type=int, default=20)
    parser.add_argument("--batch-size", type=int, default=8)
    parser.add_argument("--lr", type=float, default=3e-4)
    parser.add_argument("--weight-decay", type=float, default=0.05)
    parser.add_argument("--d-model", type=int, default=128)
    parser.add_argument("--layers", type=int, default=4)
    parser.add_argument("--heads", type=int, default=8)
    parser.add_argument("--jepa-weight", type=float, default=0.1)
    parser.add_argument("--ranking-weight", type=float, default=0.5)
    parser.add_argument("--proposal-weight", type=float, default=0.5)
    parser.add_argument("--class-effect-weight", type=float, default=0.5)
    parser.add_argument("--effect-positive-weight", type=float, default=3.0)
    parser.add_argument("--nonzero-weight", type=float, default=5.0)
    parser.add_argument("--test-fraction", type=float, default=0.2)
    parser.add_argument("--course-dim", type=int, default=384)
    parser.add_argument("--relation-mode", choices=["none", "static", "dynamic", "action", "all"],
                        default="all")
    parser.add_argument("--patience", type=int, default=5)
    parser.add_argument("--max-records", type=int, default=0)
    parser.add_argument("--seed", type=int, default=42)
    parser.add_argument("--device", default="auto")
    args = parser.parse_args()

    torch.manual_seed(args.seed)
    np.random.seed(args.seed)
    random.seed(args.seed)

    if args.device == "auto":
        device = torch.device("mps" if torch.backends.mps.is_available() else "cpu")
    else:
        device = torch.device(args.device)
    print(f"device={device} mode={args.mode} split={args.split}")

    dataset = ProposalDataset(
        args.data_dir,
        max_records=args.max_records,
        transitions_pattern=args.transitions_pattern,
        course_dim=args.course_dim,
        relation_mode=args.relation_mode,
    )
    rows = dataset.rows
    train_idx, test_idx = base.split_rows(rows, args.split, args.seed, args.test_fraction)
    if len(train_idx) < 2 or len(test_idx) < 2:
        train_idx, test_idx = base.split_rows(rows, "time", args.seed, args.test_fraction)

    if args.eval_data_dir:
        eval_dataset = ProposalDataset(
            args.eval_data_dir,
            max_records=0,
            transitions_pattern=args.eval_transitions_pattern,
            course_dim=args.course_dim,
            relation_mode=args.relation_mode,
        )
        eval_idx = list(range(len(eval_dataset)))
        print(f"eval dataset: {len(eval_dataset)} rows from {args.eval_data_dir}")
    else:
        eval_dataset = dataset
        eval_idx = test_idx

    class IndexedDataset(Dataset):
        def __init__(self, base_dataset: Dataset, indices: list[int]):
            self.base_dataset = base_dataset
            self.indices = indices

        def __len__(self) -> int:
            return len(self.indices)

        def __getitem__(self, i: int) -> dict[str, Any]:
            return self.base_dataset[self.indices[i]]

    train_loader = DataLoader(
        IndexedDataset(dataset, train_idx), batch_size=args.batch_size,
        shuffle=True, collate_fn=pad_collate, num_workers=0,
    )
    eval_loader = DataLoader(
        IndexedDataset(eval_dataset, eval_idx), batch_size=args.batch_size,
        shuffle=False, collate_fn=pad_collate, num_workers=0,
    )

    train_delta = np.array([rows[i]["outcome"]["delta"] for i in train_idx], dtype=np.float64)
    delta_mean = float(train_delta.mean())
    delta_std = float(train_delta.std())
    if delta_std < 1e-6:
        delta_std = 1.0
    print(f"records={len(dataset)} train={len(train_idx)} eval={len(eval_idx)} "
          f"delta_mean={delta_mean:.2f} delta_std={delta_std:.2f}")

    model = ProposalJepaModel(
        in_features=dataset.feature_dim,
        d_model=args.d_model,
        layers=args.layers,
        heads=args.heads,
        action_relation_dim=6,
        jepa_target=args.jepa_target,
    ).to(device)
    optimizer = torch.optim.AdamW(model.parameters(), lr=args.lr, weight_decay=args.weight_decay)

    run_name = args.run_name or f"{args.mode}-{time.strftime('%Y%m%d-%H%M%S')}"
    out_dir = os.path.join(args.out_dir, run_name)
    os.makedirs(out_dir, exist_ok=True)

    best_eval = float("inf")
    best_state = None
    stale = 0
    history: list[dict[str, Any]] = []
    start = time.time()
    for epoch in range(1, args.epochs + 1):
        train_metrics = run_epoch(
            model, train_loader, optimizer, device, args.mode,
            args.jepa_weight, args.ranking_weight, args.proposal_weight,
            args.class_effect_weight, args.effect_positive_weight,
            delta_mean, delta_std, args.nonzero_weight,
        )
        eval_rows = predict(model, eval_loader, device, delta_mean, delta_std)
        eval_mae = float(np.mean([abs(r["pred_delta"] - r["raw_delta"]) for r in eval_rows]))
        history.append({"epoch": epoch, **train_metrics, "eval_mae": eval_mae})
        print(
            f"epoch {epoch:3d} loss={train_metrics['total']:.4f} "
            f"value={train_metrics['value']:.4f} rank={train_metrics['ranking']:.4f} "
            f"proposal={train_metrics['proposal']:.4f} class={train_metrics['class']:.4f} "
            f"jepa={train_metrics['jepa']:.4f} "
            f"eval_mae={eval_mae:.2f} ({time.time() - start:.1f}s)"
        )
        if eval_mae < best_eval - 1e-6:
            best_eval = eval_mae
            best_state = copy.deepcopy(model.state_dict())
            stale = 0
        else:
            stale += 1
            if stale >= args.patience:
                print(f"early stop at epoch {epoch} (best eval_mae={best_eval:.2f})")
                break

    if best_state is not None:
        model.load_state_dict(best_state)

    eval_rows = predict(model, eval_loader, device, delta_mean, delta_std)
    baselines = base.fit_baselines(training_rows(dataset, train_idx), eval_rows)
    baselines["proposal_set_score"] = {
        "mae": None,
        "spearman": None,
        "ranking": base.ranking_metrics(eval_rows, "pred_set_score"),
    }

    result = {
        "config": vars(args),
        "device": str(device),
        "data_dir": args.data_dir,
        "eval_data_dir": args.eval_data_dir,
        "records": len(dataset),
        "train": len(train_idx),
        "eval": len(eval_idx),
        "unique_train_states": len({
            f"{dataset.instance.get('instance_id')}:"
            f"{rows[i].get('state_hash') or schema.state_hash(rows[i]['state_before'])}"
            for i in train_idx
        }),
        "unique_eval_states": len({r["state_hash"] for r in eval_rows}),
        "delta_mean": delta_mean,
        "delta_std": delta_std,
        "history": history,
        "model": base.metrics(eval_rows, "pred_delta"),
        "baselines": baselines,
        "wall_seconds": time.time() - start,
    }
    schema.write_json(os.path.join(out_dir, "metrics.json"), result)
    with open(os.path.join(out_dir, "predictions.jsonl"), "w", encoding="utf-8") as handle:
        for row in eval_rows:
            handle.write(json.dumps(row, ensure_ascii=False) + "\n")
    torch.save(model.state_dict(), os.path.join(out_dir, "model.pt"))
    schema.write_json(os.path.join(out_dir, "config.json"), vars(args))

    print("\nfinal:")
    metrics = result["model"]
    print(
        f"  model      mae={metrics['mae']:.2f} spearman={metrics['spearman']:.3f} "
        f"top1={fmt(metrics['ranking']['top1'], 3)} "
        f"improving={fmt(metrics['ranking']['improving_top1'], 3)} "
        f"regret={fmt(metrics['ranking']['mean_regret'])}"
    )
    for name, value in baselines.items():
        print(
            f"  {name:18s} mae={fmt(value['mae'])} "
            f"top1={fmt(value['ranking']['top1'], 3)} "
            f"improving={fmt(value['ranking'].get('improving_top1'), 3)} "
            f"regret={fmt(value['ranking']['mean_regret'])}"
        )
    print(f"wrote {out_dir}")


if __name__ == "__main__":
    main()
