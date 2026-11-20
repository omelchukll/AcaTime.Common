#!/usr/bin/env python3
"""First real JEPA training run on the LNS transition dataset.

Task: predict the cost delta of a ruin/recreate macro-action and rank the best
action within a state. The model is a slot transformer over classes with:

  - static per-class features (candidate count, meetings, room count, relation
    degrees, course one-hot, ...);
  - dynamic features of the current candidate (start/length/days/weeks/penalty);
  - an action encoder over the ruin set + strategy + seed class;
  - a value head (main supervised target);
  - an optional JEPA head predicting the EMA target encoder's post-state
    embedding.

Both modes are supported so the JEPA loss can be ablated:

  --mode supervised   value head only
  --mode jepa         value head + JEPA latent prediction + variance regularizer

Usage:
  python3 experiments/learned-search/train_jepa.py \
    --data-dir experiments/learned-search/data/lns-tg-spr18 \
    --run-name jepa-first --mode jepa --split group --epochs 20

  # quick smoke
  python3 experiments/learned-search/train_jepa.py \
    --data-dir experiments/learned-search/data/lns-tg-spr18 \
    --run-name jepa-smoke --mode jepa --max-records 300 --epochs 2 --batch-size 4
"""

from __future__ import annotations

import argparse
import copy
import glob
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
from scipy.stats import spearmanr
from sklearn.linear_model import LinearRegression
from torch.utils.data import DataLoader, Dataset

import schedule_schema as schema


# ── Dataset ───────────────────────────────────────────────────────────────

class LnsDataset(Dataset):
    def __init__(
        self,
        data_dir: str,
        max_records: int = 0,
        transitions_pattern: str = "transitions-*.jsonl",
        course_dim: int | None = None,
    ):
        self.data_dir = data_dir
        self.transitions_pattern = transitions_pattern
        self.course_dim = course_dim
        self.instance = self._load_instance()
        self.meta = self.instance["meta"]
        self.class_order = [int(x) for x in self.instance["class_order"]]
        self.n_classes = len(self.class_order)
        self.class_index = {cid: i for i, cid in enumerate(self.class_order)}
        self.classes = [self._class_by_id(cid) for cid in self.class_order]
        self.nr_days = int(self.meta.get("nrDays", 7))
        self.nr_weeks = int(self.meta.get("nrWeeks", 1))
        self.slots_per_day = int(self.meta.get("slotsPerDay", 1))
        self.weights = self.meta.get("weights", {})
        self.max_candidates = max(1, max(len(c["times"]) for c in self.classes))
        self.cand_features, self.cand_mask = self._build_candidate_features()
        self.static_features = self._build_static_features()
        self.rows = self._load_transitions(max_records)

    def _load_instance(self) -> dict[str, Any]:
        paths = sorted(
            p for p in os.listdir(self.data_dir)
            if p.startswith("instance-") and p.endswith(".json")
        )
        if not paths:
            raise SystemExit(f"no instance-*.json in {self.data_dir}")
        return schema.load_json(os.path.join(self.data_dir, paths[-1]))

    def _class_by_id(self, cid: int) -> dict[str, Any]:
        for c in self.meta["classes"]:
            if int(c["classId"]) == cid:
                return c
        raise KeyError(f"class {cid} not in meta")

    def _load_transitions(self, max_records: int) -> list[dict[str, Any]]:
        rows: list[dict[str, Any]] = []
        paths = sorted(glob.glob(os.path.join(self.data_dir, self.transitions_pattern)))
        if not paths:
            raise SystemExit(f"no {self.transitions_pattern} in {self.data_dir}")
        for path in paths:
            for row in schema.iter_jsonl(path):
                if int(row.get("schema_version", "0.1").split(".")[0]) != 0:
                    continue
                if len(row["state_before"]) != self.n_classes:
                    raise ValueError(
                        f"state length {len(row['state_before'])} != {self.n_classes} "
                        f"in {path}"
                    )
                rows.append(row)
                if max_records and len(rows) >= max_records:
                    return rows
        return rows

    def _build_candidate_features(self) -> tuple[np.ndarray, np.ndarray]:
        f = 7
        tensor = np.zeros((self.n_classes, self.max_candidates, f), dtype=np.float32)
        mask = np.zeros((self.n_classes, self.max_candidates), dtype=bool)
        max_penalty = max(
            (int(t.get("penalty", 0)) for c in self.classes for t in c["times"]),
            default=0,
        )
        max_penalty = max(1, max_penalty)
        for i, c in enumerate(self.classes):
            count = max(1, len(c["times"]) - 1)
            for k, t in enumerate(c["times"]):
                tensor[i, k, 0] = k / count
                tensor[i, k, 1] = float(t["start"]) / max(1, self.slots_per_day)
                tensor[i, k, 2] = float(t["length"]) / max(1, self.slots_per_day)
                tensor[i, k, 3] = t["days"].count("1") / max(1, self.nr_days)
                tensor[i, k, 4] = t["weeks"].count("1") / max(1, self.nr_weeks)
                tensor[i, k, 5] = float(t.get("penalty", 0)) / max_penalty
                tensor[i, k, 6] = 1.0 if int(t.get("penalty", 0)) > 0 else 0.0
                mask[i, k] = True
        return tensor, mask

    def _build_static_features(self) -> np.ndarray:
        max_course = max(int(c.get("course", 0)) for c in self.classes)
        course_dim = self.course_dim if self.course_dim is not None else max_course + 1
        max_meetings = max(1, max(int(c.get("meetings", 1)) for c in self.classes))
        max_limit = max(1, max(int(c.get("limit", 0)) for c in self.classes))
        max_rooms = max(1, max(len(c.get("rooms", [])) for c in self.classes))
        max_cands = max(1, max(len(c["times"]) for c in self.classes))
        max_mean_penalty = max(
            1,
            max(
                (sum(int(t.get("penalty", 0)) for t in c["times"]) / max(1, len(c["times"]))
                 for c in self.classes),
                default=0,
            ),
        )
        max_mean_room_penalty = max(
            1,
            max(
                (sum(int(r.get("penalty", 0)) for r in c.get("rooms", [])) / max(1, len(c.get("rooms", [])))
                 for c in self.classes),
                default=0,
            ),
        )
        rows = []
        for c in self.classes:
            times = c["times"]
            course = np.zeros(course_dim, dtype=np.float32)
            course_id = int(c.get("course", 0))
            if 0 <= course_id < course_dim:
                course[course_id] = 1.0
            mean_pen = sum(int(t.get("penalty", 0)) for t in times) / max(1, len(times))
            min_pen = min((int(t.get("penalty", 0)) for t in times), default=0)
            rooms = c.get("rooms", [])
            mean_room_pen = sum(int(r.get("penalty", 0)) for r in rooms) / max(1, len(rooms))
            numeric = np.array([
                int(c.get("meetings", 1)) / max_meetings,
                int(c.get("limit", 0)) / max_limit,
                1.0 if c.get("hasRoom") else 0.0,
                len(rooms) / max_rooms,
                len(times) / max_cands,
                mean_pen / max_mean_penalty,
                min_pen / max_mean_penalty,
                mean_room_pen / max_mean_room_penalty,
                len(c.get("saPartners", [])) / self.n_classes,
                len(c.get("noPartners", [])) / self.n_classes,
                len(c.get("sameTimePartners", [])) / self.n_classes,
                len(c.get("sameDaysPartners", [])) / self.n_classes,
                len(c.get("travelMax", {})) / self.n_classes,
            ], dtype=np.float32)
            rows.append(np.concatenate([numeric, course]))
        return np.stack(rows, axis=0)

    def _dynamic(self, state: list[int]) -> np.ndarray:
        state_arr = np.asarray(state, dtype=np.int64)
        return self.cand_features[np.arange(self.n_classes), state_arr]

    def __len__(self) -> int:
        return len(self.rows)

    def __getitem__(self, index: int) -> dict[str, Any]:
        row = self.rows[index]
        state = [int(x) for x in row["state_before"]]
        changed = row["outcome"].get("changed", {})
        post_state = schema.reconstruct_after(state, changed, self.class_order)
        features = np.concatenate([self.static_features, self._dynamic(state)], axis=1)
        post_features = np.concatenate([self.static_features, self._dynamic(post_state)], axis=1)

        mask = np.zeros(self.n_classes, dtype=bool)
        for cid in row["action"].get("ruin_class_ids", []):
            idx = self.class_index.get(int(cid))
            if idx is not None:
                mask[idx] = True
        seed_id = row["action"].get("seed_class_id")
        seed_index = self.class_index.get(int(seed_id), 0) if seed_id is not None else 0
        if not mask.any():
            mask[seed_index] = True

        return {
            "features": torch.from_numpy(features),
            "post_features": torch.from_numpy(post_features),
            "action_mask": torch.from_numpy(mask),
            "seed_index": seed_index,
            "strategy": 1 if row["action"].get("strategy") == "group" else 0,
            "ruin_size": float(row["action"].get("ruin_size", 0)) / max(1, self.n_classes),
            "raw_delta": float(row["outcome"]["delta"]),
            "state_hash": row.get("state_hash") or schema.state_hash(state),
            "instance_id": self.instance.get("instance_id", "unknown"),
            "iteration": int(row["iteration"]),
            "changed_count": len(changed),
        }


# ── Model ─────────────────────────────────────────────────────────────────

class Encoder(nn.Module):
    def __init__(self, in_features: int, n_classes: int, d_model: int, layers: int, heads: int):
        super().__init__()
        self.input_proj = nn.Linear(in_features, d_model)
        self.pos = nn.Parameter(torch.randn(1, n_classes, d_model) * 0.02)
        layer = nn.TransformerEncoderLayer(
            d_model=d_model,
            nhead=heads,
            dim_feedforward=4 * d_model,
            dropout=0.0,  # MPS SDPA does not support dropout
            activation="gelu",
            batch_first=True,
            norm_first=True,
        )
        self.transformer = nn.TransformerEncoder(
            layer, num_layers=layers, enable_nested_tensor=False
        )

    def forward(self, x: torch.Tensor) -> torch.Tensor:
        h = self.input_proj(x) + self.pos[:, : x.size(1)]
        return self.transformer(h)


class JepaModel(nn.Module):
    def __init__(self, in_features: int, n_classes: int, d_model: int, layers: int, heads: int):
        super().__init__()
        self.encoder = Encoder(in_features, n_classes, d_model, layers, heads)
        self.target_encoder = copy.deepcopy(self.encoder)
        for p in self.target_encoder.parameters():
            p.requires_grad_(False)

        self.strategy_embed = nn.Embedding(2, 8)
        action_dim = 3 * d_model + 8 + 2
        self.action_encoder = nn.Sequential(
            nn.Linear(action_dim, d_model),
            nn.GELU(),
            nn.Linear(d_model, d_model),
        )
        self.value_head = nn.Sequential(
            nn.Linear(2 * d_model, d_model),
            nn.GELU(),
            nn.Dropout(0.1),
            nn.Linear(d_model, 1),
        )
        self.jepa_head = nn.Sequential(
            nn.Linear(2 * d_model, d_model),
            nn.GELU(),
            nn.Linear(d_model, d_model),
        )

    def encode_action(
        self,
        z: torch.Tensor,
        mask: torch.Tensor,
        seed_index: torch.Tensor,
        strategy: torch.Tensor,
        ruin_size: torch.Tensor,
    ) -> torch.Tensor:
        m = mask.float().unsqueeze(-1)
        mean = (z * m).sum(dim=1) / m.sum(dim=1).clamp(min=1.0)
        maxed = z.masked_fill(~mask.unsqueeze(-1), -1e9).max(dim=1).values
        seed = z[torch.arange(z.size(0), device=z.device), seed_index]
        scalar = torch.stack([ruin_size, 1.0 - ruin_size], dim=-1)
        action = torch.cat([mean, maxed, seed, self.strategy_embed(strategy), scalar], dim=-1)
        return self.action_encoder(action)

    def forward(
        self,
        features: torch.Tensor,
        post_features: torch.Tensor | None,
        mask: torch.Tensor,
        seed_index: torch.Tensor,
        strategy: torch.Tensor,
        ruin_size: torch.Tensor,
        compute_jepa: bool,
    ) -> tuple[torch.Tensor, torch.Tensor | None, torch.Tensor | None, torch.Tensor | None]:
        z = self.encoder(features)
        z_t = z.mean(dim=1)
        action = self.encode_action(z, mask, seed_index, strategy, ruin_size)
        value = self.value_head(torch.cat([z_t, action], dim=-1)).squeeze(-1)

        if not compute_jepa:
            return value, None, z_t, None

        with torch.no_grad():
            target_tokens = self.target_encoder(post_features)
            z_target = target_tokens.mean(dim=1)
        predicted = self.jepa_head(torch.cat([z_t, action], dim=-1))
        return value, predicted, z_t, z_target

    @torch.no_grad()
    def ema_update(self, momentum: float = 0.99) -> None:
        for source, target in zip(self.encoder.parameters(), self.target_encoder.parameters()):
            target.mul_(momentum).add_(source, alpha=1.0 - momentum)


def variance_loss(z: torch.Tensor) -> torch.Tensor:
    std = torch.sqrt(z.var(dim=0) + 1e-4)
    return F.relu(1.0 - std).mean()


# ── Split / metrics ───────────────────────────────────────────────────────

def split_rows(
    rows: list[dict[str, Any]], split: str, seed: int, test_fraction: float = 0.2
) -> tuple[list[int], list[int]]:
    rng = random.Random(seed)
    if split == "time":
        order = sorted(range(len(rows)), key=lambda i: rows[i]["iteration"])
        cut = max(1, int((1.0 - test_fraction) * len(order)))
        return order[:cut], order[cut:]

    by_state: dict[str, list[int]] = defaultdict(list)
    for i, row in enumerate(rows):
        key = row.get("state_hash") or schema.state_hash(row["state_before"])
        by_state[key].append(i)
    states = sorted(by_state)
    rng.shuffle(states)
    n_test = max(1, int(test_fraction * len(states)))
    test_states = set(states[:n_test])
    train_idx, test_idx = [], []
    for i, row in enumerate(rows):
        key = row.get("state_hash") or schema.state_hash(row["state_before"])
        (test_idx if key in test_states else train_idx).append(i)
    return train_idx, test_idx


def spearman(a: np.ndarray, b: np.ndarray) -> float:
    if len(a) < 2 or len(np.unique(a)) < 2 or len(np.unique(b)) < 2:
        return 0.0
    return float(spearmanr(a, b).statistic)


def ranking_metrics(rows: list[dict[str, Any]], pred_key: str) -> dict[str, Any]:
    groups: dict[str, list[dict[str, Any]]] = defaultdict(list)
    for row in rows:
        groups[row["state_hash"]].append(row)

    top1 = 0
    n = 0
    regrets: list[float] = []
    random_regrets: list[float] = []
    random_top1_terms: list[float] = []
    improving_top1 = 0
    improving_any = 0
    improving_n = 0
    random_improving_terms: list[float] = []
    for group in groups.values():
        if len(group) < 2:
            continue
        best = min(group, key=lambda r: r["raw_delta"])
        chosen = min(group, key=lambda r: r[pred_key])
        n += 1
        correct = chosen["raw_delta"] <= best["raw_delta"] + 1e-9
        top1 += int(correct)
        regrets.append(chosen["raw_delta"] - best["raw_delta"])
        random_regrets.append(float(np.mean([r["raw_delta"] - best["raw_delta"] for r in group])))
        n_best = sum(1 for r in group if r["raw_delta"] <= best["raw_delta"] + 1e-9)
        random_top1_terms.append(n_best / len(group))
        if best["raw_delta"] < 0:
            improving_n += 1
            improving_top1 += int(correct)
            improving_any += int(chosen["raw_delta"] < 0)
            n_improving = sum(1 for r in group if r["raw_delta"] < 0)
            random_improving_terms.append(n_improving / len(group))

    return {
        "n_states": n,
        "top1": top1 / n if n else None,
        "random_top1": float(np.mean(random_top1_terms)) if random_top1_terms else None,
        "mean_regret": float(np.mean(regrets)) if regrets else None,
        "random_mean_regret": float(np.mean(random_regrets)) if random_regrets else None,
        "improving_states": improving_n,
        "improving_top1": improving_top1 / improving_n if improving_n else None,
        "improving_any": improving_any / improving_n if improving_n else None,
        "random_improving_top1": float(np.mean(random_improving_terms)) if random_improving_terms else None,
        "random_improving_any": float(np.mean(random_improving_terms)) if random_improving_terms else None,
    }


def metrics(rows: list[dict[str, Any]], pred_key: str) -> dict[str, Any]:
    raw = np.array([r["raw_delta"] for r in rows], dtype=np.float64)
    pred = np.array([r[pred_key] for r in rows], dtype=np.float64)
    nonzero = raw != 0
    return {
        "n": len(rows),
        "mae": float(np.mean(np.abs(pred - raw))),
        "rmse": float(np.sqrt(np.mean((pred - raw) ** 2))),
        "mae_nonzero": float(np.mean(np.abs(pred[nonzero] - raw[nonzero]))) if nonzero.any() else None,
        "spearman": spearman(raw, pred),
        "ranking": ranking_metrics(rows, pred_key),
    }


# ── Training ──────────────────────────────────────────────────────────────

def collate(batch: list[dict[str, Any]]) -> dict[str, Any]:
    return {
        "features": torch.stack([b["features"] for b in batch]),
        "post_features": torch.stack([b["post_features"] for b in batch]),
        "action_mask": torch.stack([b["action_mask"] for b in batch]),
        "seed_index": torch.tensor([b["seed_index"] for b in batch], dtype=torch.long),
        "strategy": torch.tensor([b["strategy"] for b in batch], dtype=torch.long),
        "ruin_size": torch.tensor([b["ruin_size"] for b in batch], dtype=torch.float32),
        "raw_delta": torch.tensor([b["raw_delta"] for b in batch], dtype=torch.float32),
        "state_hash": [b["state_hash"] for b in batch],
        "instance_id": [b["instance_id"] for b in batch],
        "iteration": [b["iteration"] for b in batch],
        "changed_count": [b["changed_count"] for b in batch],
    }


def pairwise_ranking_loss(
    prediction: torch.Tensor,
    target: torch.Tensor,
    groups: list[str],
    margin: float = 0.1,
) -> torch.Tensor:
    """Lower target = better action; encourage the same order in prediction."""
    by_group: dict[str, list[int]] = defaultdict(list)
    for i, key in enumerate(groups):
        by_group[key].append(i)

    terms: list[torch.Tensor] = []
    for indices in by_group.values():
        if len(indices) < 2:
            continue
        for a in range(len(indices)):
            for b in range(a + 1, len(indices)):
                i, j = indices[a], indices[b]
                diff = target[i] - target[j]
                if abs(float(diff)) < 1e-9:
                    continue
                # If target_i < target_j (i better), we want pred_i < pred_j.
                sign = 1.0 if float(diff) < 0 else -1.0
                terms.append(F.softplus(margin - sign * (prediction[j] - prediction[i])))
    if not terms:
        return prediction.new_zeros(())
    return torch.stack(terms).mean()


def run_epoch(
    model: JepaModel,
    loader: DataLoader,
    optimizer: torch.optim.Optimizer | None,
    device: torch.device,
    mode: str,
    jepa_weight: float,
    ranking_weight: float,
    delta_mean: float,
    delta_std: float,
    nonzero_weight: float,
) -> dict[str, float]:
    training = optimizer is not None
    model.train(training)
    totals = {"total": 0.0, "value": 0.0, "ranking": 0.0, "jepa": 0.0}
    count = 0
    for batch in loader:
        features = batch["features"].to(device)
        post_features = batch["post_features"].to(device)
        mask = batch["action_mask"].to(device)
        seed_index = batch["seed_index"].to(device)
        strategy = batch["strategy"].to(device)
        ruin_size = batch["ruin_size"].to(device)
        raw_delta = batch["raw_delta"].to(device)
        target = (raw_delta - delta_mean) / delta_std

        compute_jepa = mode == "jepa"
        value, predicted, z_t, z_target = model(
            features, post_features, mask, seed_index, strategy, ruin_size, compute_jepa
        )
        weights = 1.0 + (raw_delta != 0).float() * (nonzero_weight - 1.0)
        value_loss = (F.smooth_l1_loss(value, target, reduction="none") * weights).mean()
        rank_loss = pairwise_ranking_loss(value, target, batch["state_hash"])

        loss = value_loss + ranking_weight * rank_loss
        jepa_loss = value.new_zeros(())
        if compute_jepa:
            jepa_loss = F.smooth_l1_loss(predicted, z_target.detach())
            var = variance_loss(z_t) + variance_loss(z_target)
            loss = loss + jepa_weight * (jepa_loss + 0.04 * var)

        if training:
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
        count += batch_count
    return {key: value / max(1, count) for key, value in totals.items()}


@torch.no_grad()
def predict(
    model: JepaModel,
    loader: DataLoader,
    device: torch.device,
    delta_mean: float,
    delta_std: float,
) -> list[dict[str, Any]]:
    model.eval()
    rows: list[dict[str, Any]] = []
    for batch in loader:
        features = batch["features"].to(device)
        mask = batch["action_mask"].to(device)
        seed_index = batch["seed_index"].to(device)
        strategy = batch["strategy"].to(device)
        ruin_size = batch["ruin_size"].to(device)
        value, _, _, _ = model(
            features, None, mask, seed_index, strategy, ruin_size, compute_jepa=False
        )
        pred = value.cpu().numpy() * delta_std + delta_mean
        for i in range(len(pred)):
            rows.append({
                "state_hash": batch["state_hash"][i],
                "iteration": batch["iteration"][i],
                "raw_delta": float(batch["raw_delta"][i]),
                "pred_delta": float(pred[i]),
                "changed_count": batch["changed_count"][i],
            })
    return rows


def fit_baselines(train_rows: list[dict[str, Any]], test_rows: list[dict[str, Any]]) -> dict[str, Any]:
    train_delta = np.array([r["raw_delta"] for r in train_rows], dtype=np.float64)
    mean = float(train_delta.mean())
    strategy_means: dict[int, float] = {}
    for strategy in (0, 1):
        vals = [r["raw_delta"] for r in train_rows if r["strategy"] == strategy]
        strategy_means[strategy] = float(np.mean(vals)) if vals else mean

    X_train = np.array([[r["strategy"], r["ruin_size"]] for r in train_rows], dtype=np.float64)
    X_test = np.array([[r["strategy"], r["ruin_size"]] for r in test_rows], dtype=np.float64)
    linear = LinearRegression().fit(X_train, train_delta)
    linear_pred = linear.predict(X_test)

    for i, row in enumerate(test_rows):
        row["pred_mean"] = mean
        row["pred_strategy"] = strategy_means.get(row["strategy"], mean)
        row["pred_linear"] = float(linear_pred[i])

    mean_metrics = metrics(test_rows, "pred_mean")
    random_ranking = mean_metrics["ranking"]
    return {
        "mean": mean_metrics,
        "strategy": metrics(test_rows, "pred_strategy"),
        "linear": metrics(test_rows, "pred_linear"),
        "random": {
            "mae": None,
            "spearman": None,
            "ranking": {
                "n_states": random_ranking["n_states"],
                "top1": random_ranking["random_top1"],
                "mean_regret": random_ranking["random_mean_regret"],
                "improving_states": random_ranking["improving_states"],
                "improving_top1": random_ranking["random_improving_top1"],
                "improving_any": random_ranking["random_improving_any"],
            },
        },
    }


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--data-dir", required=True)
    parser.add_argument("--transitions-pattern", default="transitions-*.jsonl",
                        help="glob for transition files (use counterfactual-*.jsonl for forks)")
    parser.add_argument("--out-dir", default=os.path.join(os.path.dirname(__file__), "runs"))
    parser.add_argument("--run-name", default=None)
    parser.add_argument("--mode", choices=["supervised", "jepa"], default="jepa")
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
    parser.add_argument("--nonzero-weight", type=float, default=5.0)
    parser.add_argument("--test-fraction", type=float, default=0.2)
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

    dataset = LnsDataset(
        args.data_dir,
        max_records=args.max_records,
        transitions_pattern=args.transitions_pattern,
    )
    if len(dataset) == 0:
        raise SystemExit("no transitions loaded")
    rows = dataset.rows
    train_idx, test_idx = split_rows(rows, args.split, args.seed, args.test_fraction)
    if len(train_idx) < 2 or len(test_idx) < 2:
        print("group/time split too small; falling back to time split")
        train_idx, test_idx = split_rows(rows, "time", args.seed, args.test_fraction)

    class IndexedDataset(Dataset):
        def __init__(self, base: LnsDataset, indices: list[int]):
            self.base = base
            self.indices = indices
        def __len__(self) -> int:
            return len(self.indices)
        def __getitem__(self, i: int) -> dict[str, Any]:
            return self.base[self.indices[i]]

    train_loader = DataLoader(IndexedDataset(dataset, train_idx), batch_size=args.batch_size,
                              shuffle=True, collate_fn=collate, num_workers=0)
    test_loader = DataLoader(IndexedDataset(dataset, test_idx), batch_size=args.batch_size,
                             shuffle=False, collate_fn=collate, num_workers=0)

    train_delta = np.array([rows[i]["outcome"]["delta"] for i in train_idx], dtype=np.float64)
    delta_mean = float(train_delta.mean())
    delta_std = float(train_delta.std())
    if delta_std < 1e-6:
        delta_std = 1.0
    print(f"records={len(dataset)} train={len(train_idx)} test={len(test_idx)} "
          f"delta_mean={delta_mean:.2f} delta_std={delta_std:.2f}")

    model = JepaModel(
        in_features=dataset.static_features.shape[1] + dataset.cand_features.shape[2],
        n_classes=dataset.n_classes,
        d_model=args.d_model,
        layers=args.layers,
        heads=args.heads,
    ).to(device)
    optimizer = torch.optim.AdamW(model.parameters(), lr=args.lr, weight_decay=args.weight_decay)

    run_name = args.run_name or f"{args.mode}-{time.strftime('%Y%m%d-%H%M%S')}"
    out_dir = os.path.join(args.out_dir, run_name)
    os.makedirs(out_dir, exist_ok=True)

    best_val = float("inf")
    best_state = None
    stale = 0
    history: list[dict[str, Any]] = []
    start = time.time()
    for epoch in range(1, args.epochs + 1):
        train_metrics = run_epoch(
            model, train_loader, optimizer, device, args.mode, args.jepa_weight,
            args.ranking_weight, delta_mean, delta_std, args.nonzero_weight,
        )
        val_rows = predict(model, test_loader, device, delta_mean, delta_std)
        val_mae = float(np.mean([abs(r["pred_delta"] - r["raw_delta"]) for r in val_rows]))
        history.append({"epoch": epoch, **train_metrics, "val_mae": val_mae})
        print(f"epoch {epoch:3d} loss={train_metrics['total']:.4f} "
              f"value={train_metrics['value']:.4f} rank={train_metrics['ranking']:.4f} "
              f"jepa={train_metrics['jepa']:.4f} val_mae={val_mae:.2f} "
              f"({time.time() - start:.1f}s)")
        if val_mae < best_val - 1e-6:
            best_val = val_mae
            best_state = copy.deepcopy(model.state_dict())
            stale = 0
        else:
            stale += 1
            if stale >= args.patience:
                print(f"early stop at epoch {epoch} (best val_mae={best_val:.2f})")
                break

    if best_state is not None:
        model.load_state_dict(best_state)

    test_rows = predict(model, test_loader, device, delta_mean, delta_std)
    for row, idx in zip(test_rows, test_idx):
        row["strategy"] = 1 if rows[idx]["action"].get("strategy") == "group" else 0
        row["ruin_size"] = float(rows[idx]["action"].get("ruin_size", 0)) / max(1, dataset.n_classes)
    baselines = fit_baselines(
        [{
            "raw_delta": rows[i]["outcome"]["delta"],
            "strategy": 1 if rows[i]["action"].get("strategy") == "group" else 0,
            "ruin_size": float(rows[i]["action"].get("ruin_size", 0)) / max(1, dataset.n_classes),
        } for i in train_idx],
        test_rows,
    )

    model_metrics = metrics(test_rows, "pred_delta")
    result = {
        "config": vars(args),
        "device": str(device),
        "data_dir": args.data_dir,
        "records": len(dataset),
        "train": len(train_idx),
        "test": len(test_idx),
        "unique_train_states": len({rows[i].get("state_hash") or schema.state_hash(rows[i]["state_before"]) for i in train_idx}),
        "unique_test_states": len({r["state_hash"] for r in test_rows}),
        "delta_mean": delta_mean,
        "delta_std": delta_std,
        "history": history,
        "model": model_metrics,
        "baselines": baselines,
        "wall_seconds": time.time() - start,
    }
    schema.write_json(os.path.join(out_dir, "metrics.json"), result)
    with open(os.path.join(out_dir, "predictions.jsonl"), "w", encoding="utf-8") as handle:
        for row in test_rows:
            handle.write(json.dumps(row, ensure_ascii=False) + "\n")
    torch.save(model.state_dict(), os.path.join(out_dir, "model.pt"))
    schema.write_json(os.path.join(out_dir, "config.json"), vars(args))

    def fmt(value: Any, digits: int = 2) -> str:
        return "n/a" if value is None else f"{value:.{digits}f}"

    print("\nfinal:")
    print(f"  model      mae={model_metrics['mae']:.2f} spearman={model_metrics['spearman']:.3f} "
          f"top1={fmt(model_metrics['ranking']['top1'], 3)} "
          f"improving={fmt(model_metrics['ranking']['improving_top1'], 3)} "
          f"any_improving={fmt(model_metrics['ranking']['improving_any'], 3)} "
          f"regret={fmt(model_metrics['ranking']['mean_regret'])}")
    for name, m in baselines.items():
        print(f"  {name:9s} mae={fmt(m['mae'])} spearman={fmt(m['spearman'], 3)} "
              f"top1={fmt(m['ranking']['top1'], 3)} "
              f"improving={fmt(m['ranking'].get('improving_top1'), 3)} "
              f"any_improving={fmt(m['ranking'].get('improving_any'), 3)} "
              f"regret={fmt(m['ranking']['mean_regret'])}")
    print(f"wrote {out_dir}")


if __name__ == "__main__":
    main()
