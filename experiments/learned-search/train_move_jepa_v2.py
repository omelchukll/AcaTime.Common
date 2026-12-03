#!/usr/bin/env python3
"""Stage 3b: Domain-Invariant Relational Jev-JEPA & Disjoint-Series 7-Way Ablation."""

from __future__ import annotations

import argparse
import copy
import glob
import json
import math
import os
import random
import time
from collections import Counter
from dataclasses import dataclass
from typing import Dict, List, Optional, Tuple

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F
from scipy.stats import spearmanr, ttest_rel, wilcoxon
from sklearn.ensemble import HistGradientBoostingClassifier, HistGradientBoostingRegressor
from sklearn.metrics import average_precision_score, roc_auc_score


MAX_NODES = 16
NODE_FEAT_DIM = 20
RAW_ACTION_DIM = 22
INV_ACTION_DIM = 25
CONTEXT_FEAT_DIM = 3

NODE_ASINH_COLS = (16, 17, 18, 19)
ACTION_ASINH_COLS = (9, 16, 17)
NODE_JITTER_COLS = [6, 7, 8, 9, 10, 11, 12, 13, 16, 17, 18, 19]
ACT_JITTER_COLS = [1, 2, 4, 8, 9, 10, 11, 16, 17, 18, 19, 21, 22, 23, 24]


@dataclass
class MoveDatasetV2:
    name: str
    run_ids: np.ndarray  # [G] str
    unique_runs: List[str]
    target_source: np.ndarray  # [G] str
    target_series_key: np.ndarray  # [G] str
    node_mask: np.ndarray  # [G, 16] bool
    context: np.ndarray  # [G, 3] float32 (only for hgb_raw)
    base_score: np.ndarray  # [G] float32
    group_heat_scale: np.ndarray  # [G] float32
    cand_start: np.ndarray  # [G] int64
    cand_end: np.ndarray  # [G] int64
    cand_group_idx: np.ndarray  # [C] int64
    # Raw+asinh Stage 3a features (for hgb_raw & soft_heur)
    pre_nodes_raw_asinh: np.ndarray  # [G, 16, 20] float32
    actions_raw: np.ndarray  # [C, 22] float32
    actions_raw_asinh: np.ndarray  # [C, 22] float32
    # Stage 3b domain-invariant + relational features (dow_norm=0, heat/S_g, no context, +3 diffs)
    pre_nodes_inv: np.ndarray  # [G, 16, 20] float32
    actions_inv: np.ndarray  # [C, 25] float32
    post_nodes_inv: np.ndarray  # [C_feas, 16, 20] float32
    pre_same_day: np.ndarray  # [G, 16, 16] float32
    post_same_day: np.ndarray  # [C_feas, 16, 16] float32
    match_day: np.ndarray  # [C, 16] float32
    match_slot: np.ndarray  # [C, 16] float32
    # Outcomes & metadata
    heuristic_tier: np.ndarray  # [C] int32
    blocker_count: np.ndarray  # [C] int32
    feasible: np.ndarray  # [C] bool
    delta_1: np.ndarray  # [C] float32
    delta_2: np.ndarray  # [C] float32
    feas_post_idx: np.ndarray  # [C] int64 (-1 if infeasible)

    @property
    def num_groups(self) -> int:
        return int(len(self.base_score))

    @property
    def num_cands(self) -> int:
        return int(len(self.feasible))


def load_dataset_v2(data_dir: str, pattern: str, name: str) -> MoveDatasetV2:
    files = sorted(glob.glob(os.path.join(data_dir, pattern)))
    if not files:
        raise FileNotFoundError(f"No files matching {pattern} in {data_dir}")

    groups_raw = []
    total_cands = 0
    total_feas = 0
    for path in files:
        with open(path, "r", encoding="utf-8") as fh:
            for line_no, line in enumerate(fh, 1):
                rec = json.loads(line)
                if rec.get("schema_version") != "move-jepa-v1":
                    raise ValueError(f"{path}:{line_no}: bad schema_version={rec.get('schema_version')}")
                pre = rec["pre_nodes"]
                ctx = rec["context"]
                cands = rec["candidates"]
                if not (1 <= len(pre) <= MAX_NODES):
                    raise ValueError(f"{path}:{line_no}: invalid pre_nodes len {len(pre)}")
                if len(ctx) != CONTEXT_FEAT_DIM:
                    raise ValueError(f"{path}:{line_no}: invalid context dim {len(ctx)}")
                for row in pre:
                    if len(row) != NODE_FEAT_DIM:
                        raise ValueError(f"{path}:{line_no}: invalid pre_nodes row dim {len(row)}")
                for c in cands:
                    if len(c["action"]) != RAW_ACTION_DIM:
                        raise ValueError(f"{path}:{line_no}: invalid action dim {len(c['action'])}")
                    if c["feasible"]:
                        post = c.get("post_nodes")
                        if post is None or len(post) != len(pre):
                            raise ValueError(f"{path}:{line_no}: feasible move missing/mismatched post_nodes")
                        for row in post:
                            if len(row) != NODE_FEAT_DIM:
                                raise ValueError(f"{path}:{line_no}: invalid post_nodes row dim {len(row)}")
                        total_feas += 1
                    total_cands += 1
                groups_raw.append(rec)

    num_g = len(groups_raw)
    pre_nodes_raw = np.zeros((num_g, MAX_NODES, NODE_FEAT_DIM), dtype=np.float32)
    node_mask = np.zeros((num_g, MAX_NODES), dtype=bool)
    context = np.zeros((num_g, CONTEXT_FEAT_DIM), dtype=np.float32)
    base_score = np.zeros(num_g, dtype=np.float32)
    run_ids = np.empty(num_g, dtype=object)
    target_source = np.empty(num_g, dtype=object)
    target_series_key = np.empty(num_g, dtype=object)
    cand_start = np.zeros(num_g, dtype=np.int64)
    cand_end = np.zeros(num_g, dtype=np.int64)

    cand_group_idx = np.zeros(total_cands, dtype=np.int64)
    actions_raw = np.zeros((total_cands, RAW_ACTION_DIM), dtype=np.float32)
    heuristic_tier = np.zeros(total_cands, dtype=np.int32)
    blocker_count = np.zeros(total_cands, dtype=np.int32)
    feasible = np.zeros(total_cands, dtype=bool)
    delta_1 = np.zeros(total_cands, dtype=np.float32)
    delta_2 = np.zeros(total_cands, dtype=np.float32)
    feas_post_idx = np.full(total_cands, -1, dtype=np.int64)
    post_nodes_raw = np.zeros((total_feas, MAX_NODES, NODE_FEAT_DIM), dtype=np.float32)

    c_ptr = 0
    f_ptr = 0
    for g_idx, rec in enumerate(groups_raw):
        run_ids[g_idx] = rec["run_id"]
        target_source[g_idx] = rec["target_source"]
        target_series_key[g_idx] = rec["target_series_key"]
        base_score[g_idx] = float(rec["base_score"])
        context[g_idx] = np.asarray(rec["context"], dtype=np.float32)
        m = len(rec["pre_nodes"])
        pre_nodes_raw[g_idx, :m] = np.asarray(rec["pre_nodes"], dtype=np.float32)
        node_mask[g_idx, :m] = True

        cand_start[g_idx] = c_ptr
        for c in rec["candidates"]:
            cand_group_idx[c_ptr] = g_idx
            actions_raw[c_ptr] = np.asarray(c["action"], dtype=np.float32)
            heuristic_tier[c_ptr] = int(c["heuristic_tier"])
            blocker_count[c_ptr] = int(c["blocker_count"])
            is_f = bool(c["feasible"])
            feasible[c_ptr] = is_f
            delta_1[c_ptr] = float(c["delta_1"])
            delta_2[c_ptr] = float(c["delta_2"])
            if is_f:
                post_nodes_raw[f_ptr, :m] = np.asarray(c["post_nodes"], dtype=np.float32)
                feas_post_idx[c_ptr] = f_ptr
                f_ptr += 1
            c_ptr += 1
        cand_end[g_idx] = c_ptr

    for arr_name, arr in (
        ("pre_nodes_raw", pre_nodes_raw),
        ("context", context),
        ("base_score", base_score),
        ("actions_raw", actions_raw),
        ("delta_1", delta_1),
        ("delta_2", delta_2),
        ("post_nodes_raw", post_nodes_raw),
    ):
        if not np.all(np.isfinite(arr)):
            raise ValueError(f"{name}: non-finite values detected in {arr_name}")

    # 1. Exact relational day & slot matrices extracted BEFORE zeroing dow_norm.
    pre_dow = pre_nodes_raw[:, :, 5]  # [G, 16]
    pre_pair = pre_nodes_raw[:, :, 6]  # [G, 16]
    valid_pair_mask = node_mask[:, :, None] & node_mask[:, None, :]
    pre_same_day = (
        (np.abs(pre_dow[:, :, None] - pre_dow[:, None, :]) < 1e-3) & valid_pair_mask
    ).astype(np.float32)

    feas_c_idx = np.where(feasible)[0]
    feas_g_idx = cand_group_idx[feas_c_idx]
    post_mask = node_mask[feas_g_idx]
    post_dow = post_nodes_raw[:, :, 5]
    post_same_day = (
        (np.abs(post_dow[:, :, None] - post_dow[:, None, :]) < 1e-3)
        & (post_mask[:, :, None] & post_mask[:, None, :])
    ).astype(np.float32)

    act_dow = actions_raw[:, 0]
    act_pair = actions_raw[:, 1]
    c_mask_m = node_mask[cand_group_idx]  # [C, 16]
    match_day = (
        (np.abs(act_dow[:, None] - pre_dow[cand_group_idx]) < 1e-3) & c_mask_m
    ).astype(np.float32)
    match_slot = (
        (match_day > 0.5) & (np.abs(act_pair[:, None] - pre_pair[cand_group_idx]) < 1e-3)
    ).astype(np.float32)

    # 2. Stage-3a style asinh features (kept for hgb_raw continuity comparison).
    pre_nodes_raw_asinh = pre_nodes_raw.copy()
    pre_nodes_raw_asinh[:, :, NODE_ASINH_COLS] = np.arcsinh(pre_nodes_raw_asinh[:, :, NODE_ASINH_COLS])
    pre_nodes_raw_asinh[~node_mask] = 0.0

    actions_raw_asinh = actions_raw.copy()
    actions_raw_asinh[:, ACTION_ASINH_COLS] = np.arcsinh(actions_raw_asinh[:, ACTION_ASINH_COLS])

    post_nodes_asinh = post_nodes_raw.copy()
    post_nodes_asinh[:, :, NODE_ASINH_COLS] = np.arcsinh(post_nodes_asinh[:, :, NODE_ASINH_COLS])
    post_nodes_asinh[~post_mask] = 0.0

    # 3. Pre-move per-group dimensionless heat scale S_g (strictly read-only from pre_nodes & actions).
    group_heat_scale = np.zeros(num_g, dtype=np.float32)
    for g in range(num_g):
        s, e = int(cand_start[g]), int(cand_end[g])
        pre_h = np.abs(pre_nodes_raw_asinh[g, node_mask[g]][:, NODE_ASINH_COLS])
        pre_max = float(pre_h.max()) if pre_h.size > 0 else 0.0
        act_h = np.abs(actions_raw_asinh[s:e][:, ACTION_ASINH_COLS])
        act_max = float(act_h.max()) if act_h.size > 0 else 0.0
        group_heat_scale[g] = max(pre_max, act_max, 0.5)

    # 4. Build S_6-day-invariant & scale-invariant pre/post nodes and 25-dim action_inv.
    pre_nodes_inv = pre_nodes_raw_asinh.copy()
    pre_nodes_inv[:, :, 5] = 0.0  # zero dow_norm
    pre_nodes_inv[:, :, NODE_ASINH_COLS] /= group_heat_scale[:, None, None]
    pre_nodes_inv[~node_mask] = 0.0

    post_nodes_inv = post_nodes_asinh.copy()
    post_nodes_inv[:, :, 5] = 0.0  # zero dow_norm
    post_nodes_inv[:, :, NODE_ASINH_COLS] /= group_heat_scale[feas_g_idx][:, None, None]
    post_nodes_inv[~post_mask] = 0.0

    act_norm_22 = actions_raw_asinh.copy()
    act_norm_22[:, 0] = 0.0  # zero dest_dow_norm
    act_norm_22[:, ACTION_ASINH_COLS] /= group_heat_scale[cand_group_idx][:, None]

    diff_g_cell = (act_norm_22[:, 17] - pre_nodes_inv[cand_group_idx, 0, 18])[:, None]
    diff_t_cell = (act_norm_22[:, 16] - pre_nodes_inv[cand_group_idx, 0, 16])[:, None]
    diff_g_load = (act_norm_22[:, 11] - act_norm_22[:, 18])[:, None]
    actions_inv = np.concatenate([act_norm_22, diff_g_cell, diff_t_cell, diff_g_load], axis=1).astype(np.float32)

    for arr_name, arr in (
        ("pre_nodes_inv", pre_nodes_inv),
        ("actions_inv", actions_inv),
        ("post_nodes_inv", post_nodes_inv),
        ("pre_same_day", pre_same_day),
        ("post_same_day", post_same_day),
        ("match_day", match_day),
        ("match_slot", match_slot),
    ):
        if not np.all(np.isfinite(arr)):
            raise ValueError(f"{name}: non-finite transformed values in {arr_name}")

    unique_runs = sorted(set(run_ids.tolist()))
    return MoveDatasetV2(
        name=name,
        run_ids=run_ids,
        unique_runs=unique_runs,
        target_source=target_source,
        target_series_key=target_series_key,
        node_mask=node_mask,
        context=context,
        base_score=base_score,
        group_heat_scale=group_heat_scale,
        cand_start=cand_start,
        cand_end=cand_end,
        cand_group_idx=cand_group_idx,
        pre_nodes_raw_asinh=pre_nodes_raw_asinh,
        actions_raw=actions_raw,
        actions_raw_asinh=actions_raw_asinh,
        pre_nodes_inv=pre_nodes_inv,
        actions_inv=actions_inv,
        post_nodes_inv=post_nodes_inv,
        pre_same_day=pre_same_day,
        post_same_day=post_same_day,
        match_day=match_day,
        match_slot=match_slot,
        heuristic_tier=heuristic_tier,
        blocker_count=blocker_count,
        feasible=feasible,
        delta_1=delta_1,
        delta_2=delta_2,
        feas_post_idx=feas_post_idx,
    )


def compute_soft_heur_scores(actions_raw: np.ndarray) -> np.ndarray:
    a = actions_raw
    return (
        -2.0 * a[:, 19]
        - 1.0 * a[:, 11]
        + 0.5 * np.arcsinh(a[:, 17])
        + 0.25 * np.arcsinh(a[:, 16])
        + 0.6 * a[:, 5]
        - 0.8 * a[:, 4]
        - 0.4 * np.arcsinh(a[:, 9])
        + 0.3 * a[:, 7]
        + 0.25 * a[:, 8]
        + 0.3 * (a[:, 12] + a[:, 13])
        + 0.2 * (a[:, 14] + a[:, 15])
        - 0.2 * a[:, 10]
    ).astype(np.float32)


def build_hgb_features_raw(ds: MoveDatasetV2) -> np.ndarray:
    """85-dim Stage 3a raw tabular features: [target(20), mean_nbr(20), max_nbr(20), action(22), ctx(3)]."""
    return _pool_hgb(ds.pre_nodes_raw_asinh, ds.node_mask, ds.actions_raw_asinh, ds.cand_group_idx, ds.context)


def build_hgb_features_inv(ds: MoveDatasetV2) -> np.ndarray:
    """85-dim Stage 3b invariant tabular features: [target_inv(20), mean_nbr_inv(20), max_nbr_inv(20), action_inv(25)]."""
    return _pool_hgb(ds.pre_nodes_inv, ds.node_mask, ds.actions_inv, ds.cand_group_idx, context=None)


def _pool_hgb(
    pre_nodes: np.ndarray,
    node_mask: np.ndarray,
    actions: np.ndarray,
    cand_group_idx: np.ndarray,
    context: Optional[np.ndarray],
) -> np.ndarray:
    num_g = pre_nodes.shape[0]
    target_f = pre_nodes[:, 0, :]
    nbr_nodes = pre_nodes[:, 1:, :]
    nbr_mask = node_mask[:, 1:]
    nbr_cnt = nbr_mask.sum(axis=1, keepdims=True)

    mean_nbr = np.zeros((num_g, NODE_FEAT_DIM), dtype=np.float32)
    has_nbr = nbr_cnt[:, 0] > 0
    mean_nbr[has_nbr] = (nbr_nodes[has_nbr] * nbr_mask[has_nbr, :, None]).sum(axis=1) / nbr_cnt[has_nbr]

    max_nbr = np.zeros((num_g, NODE_FEAT_DIM), dtype=np.float32)
    masked_nbr = np.where(nbr_mask[:, :, None], nbr_nodes, -1e9)
    max_nbr[has_nbr] = masked_nbr[has_nbr].max(axis=1)

    if context is not None:
        g_rep = np.concatenate([target_f, mean_nbr, max_nbr, context], axis=1)[cand_group_idx]
        return np.concatenate([g_rep[:, :60], actions, g_rep[:, 60:]], axis=1).astype(np.float32)
    g_rep = np.concatenate([target_f, mean_nbr, max_nbr], axis=1)[cand_group_idx]
    return np.concatenate([g_rep, actions], axis=1).astype(np.float32)


class MultiHeadAttentionBlockV2(nn.Module):
    def __init__(self, d_model: int, n_heads: int, d_ff: int, dropout: float) -> None:
        super().__init__()
        if d_model % n_heads != 0:
            raise ValueError("d_model must be divisible by n_heads")
        self.d_model = d_model
        self.n_heads = n_heads
        self.d_head = d_model // n_heads

        self.ln1 = nn.LayerNorm(d_model)
        self.q_proj = nn.Linear(d_model, d_model)
        self.k_proj = nn.Linear(d_model, d_model)
        self.v_proj = nn.Linear(d_model, d_model)
        self.out_proj = nn.Linear(d_model, d_model)
        self.same_day_bias = nn.Parameter(torch.zeros(n_heads))

        self.ln2 = nn.LayerNorm(d_model)
        self.ff1 = nn.Linear(d_model, d_ff)
        self.ff2 = nn.Linear(d_ff, d_model)
        self.drop = nn.Dropout(dropout)

    def forward(self, x: torch.Tensor, key_mask: torch.Tensor, same_day: torch.Tensor) -> torch.Tensor:
        # x: [B, M, D], key_mask: [B, M] bool, same_day: [B, M, M] float
        b, m, d = x.shape
        x1 = self.ln1(x)
        q = self.q_proj(x1).view(b, m, self.n_heads, self.d_head).transpose(1, 2)
        k = self.k_proj(x1).view(b, m, self.n_heads, self.d_head).transpose(1, 2)
        v = self.v_proj(x1).view(b, m, self.n_heads, self.d_head).transpose(1, 2)

        scores = torch.matmul(q, k.transpose(-2, -1)) / math.sqrt(self.d_head)
        scores = scores + self.same_day_bias.view(1, self.n_heads, 1, 1) * same_day[:, None, :, :]
        scores = scores.masked_fill(~key_mask[:, None, None, :], -1e9)
        attn = self.drop(F.softmax(scores, dim=-1))
        ctx = torch.matmul(attn, v).transpose(1, 2).contiguous().view(b, m, d)
        x = x + self.drop(self.out_proj(ctx))

        x2 = self.ln2(x)
        ff = self.ff2(self.drop(F.relu(self.ff1(x2))))
        return x + self.drop(ff)


class ContextEncoderV2(nn.Module):
    def __init__(
        self,
        node_dim: int = NODE_FEAT_DIM,
        d_model: int = 48,
        n_heads: int = 4,
        d_ff: int = 96,
        n_layers: int = 2,
        dropout: float = 0.15,
    ) -> None:
        super().__init__()
        self.in_proj = nn.Linear(node_dim, d_model)
        self.in_ln = nn.LayerNorm(d_model)
        self.blocks = nn.ModuleList(
            [MultiHeadAttentionBlockV2(d_model, n_heads, d_ff, dropout) for _ in range(n_layers)]
        )
        self.final_ln = nn.LayerNorm(d_model)
        self.state_proj = nn.Linear(2 * d_model, d_model)

    def forward(
        self,
        nodes: torch.Tensor,
        node_mask: torch.Tensor,
        same_day: torch.Tensor,
    ) -> Tuple[torch.Tensor, torch.Tensor]:
        h = self.in_ln(self.in_proj(nodes))
        for blk in self.blocks:
            h = blk(h, node_mask, same_day)
        h = self.final_ln(h)
        mask_f = node_mask.unsqueeze(-1).to(h.dtype)
        h = h * mask_f
        h_mean = h.sum(dim=1) / mask_f.sum(dim=1).clamp(min=1.0)
        z_s = self.state_proj(torch.cat([h[:, 0, :], h_mean], dim=-1))
        return h, z_s


class ActionCrossAttentionPredictorV2(nn.Module):
    def __init__(
        self,
        d_model: int = 48,
        n_heads: int = 4,
        action_dim: int = INV_ACTION_DIM,
        dropout: float = 0.15,
    ) -> None:
        super().__init__()
        self.d_model = d_model
        self.n_heads = n_heads
        self.d_head = d_model // n_heads

        self.k_proj = nn.Linear(d_model, d_model)
        self.v_proj = nn.Linear(d_model, d_model)
        self.act_proj = nn.Linear(action_dim, d_model)
        self.q_proj = nn.Linear(2 * d_model, d_model)
        self.o_proj = nn.Linear(d_model, d_model)
        self.rel_bias = nn.Parameter(torch.zeros(n_heads, 2))
        self.drop = nn.Dropout(dropout)

        self.dyn_fc1 = nn.Linear(3 * d_model, 64)
        self.dyn_fc2 = nn.Linear(64, d_model)

    def precompute_kv(self, h_pre: torch.Tensor) -> Tuple[torch.Tensor, torch.Tensor]:
        return self.k_proj(h_pre), self.v_proj(h_pre)

    def forward_candidates(
        self,
        z_s: torch.Tensor,  # [B, D]
        k_pre: torch.Tensor,  # [B, M, D]
        v_pre: torch.Tensor,  # [B, M, D]
        node_mask: torch.Tensor,  # [B, M] bool
        actions_inv: torch.Tensor,  # [B, K, 25]
        match_day: torch.Tensor,  # [B, K, M]
        match_slot: torch.Tensor,  # [B, K, M]
    ) -> Tuple[torch.Tensor, torch.Tensor, torch.Tensor, torch.Tensor]:
        b, kc, _ = actions_inv.shape
        m = k_pre.shape[1]
        d = self.d_model

        a_emb = F.relu(self.act_proj(actions_inv))
        z_exp = z_s.unsqueeze(1).expand(b, kc, d)

        q = self.q_proj(torch.cat([z_exp, a_emb], dim=-1))
        q = q.view(b, kc, self.n_heads, self.d_head).transpose(1, 2)  # [B, H, K, dh]
        k = k_pre.view(b, m, self.n_heads, self.d_head).transpose(1, 2)
        v = v_pre.view(b, m, self.n_heads, self.d_head).transpose(1, 2)

        scores = torch.matmul(q, k.transpose(-2, -1)) / math.sqrt(self.d_head)
        scores = (
            scores
            + self.rel_bias[:, 0].view(1, self.n_heads, 1, 1) * match_day[:, None, :, :]
            + self.rel_bias[:, 1].view(1, self.n_heads, 1, 1) * match_slot[:, None, :, :]
        )
        scores = scores.masked_fill(~node_mask[:, None, None, :], -1e9)
        attn = self.drop(F.softmax(scores, dim=-1))
        c_k = torch.matmul(attn, v).transpose(1, 2).contiguous().view(b, kc, d)
        c_k = self.o_proj(c_k)

        dyn_in = torch.cat([z_exp, c_k, a_emb], dim=-1)
        delta_z_hat = self.dyn_fc2(self.drop(F.relu(self.dyn_fc1(dyn_in))))
        z_hat_post = z_exp + delta_z_hat
        return z_hat_post, delta_z_hat, c_k, a_emb


class MoveJevJepaNetV2(nn.Module):
    def __init__(self, d_model: int = 48, n_heads: int = 4, d_ff: int = 96, dropout: float = 0.15) -> None:
        super().__init__()
        self.d_model = d_model
        self.encoder = ContextEncoderV2(NODE_FEAT_DIM, d_model, n_heads, d_ff, n_layers=2, dropout=dropout)
        self.predictor = ActionCrossAttentionPredictorV2(d_model, n_heads, INV_ACTION_DIM, dropout=dropout)
        self.value_fc1 = nn.Linear(4 * d_model, 64)
        self.value_drop = nn.Dropout(dropout)
        self.value_fc2 = nn.Linear(64, 64)
        self.value_out = nn.Linear(64, 6)

        self.target_encoder = copy.deepcopy(self.encoder)
        for p in self.target_encoder.parameters():
            p.requires_grad_(False)
        self.target_encoder.eval()

    def forward_candidates(
        self,
        pre_nodes: torch.Tensor,
        node_mask: torch.Tensor,
        pre_same_day: torch.Tensor,
        actions_inv: torch.Tensor,
        match_day: torch.Tensor,
        match_slot: torch.Tensor,
    ) -> Tuple[torch.Tensor, torch.Tensor, torch.Tensor, torch.Tensor]:
        h_pre, z_s = self.encoder(pre_nodes, node_mask, pre_same_day)
        k_pre, v_pre = self.predictor.precompute_kv(h_pre)
        z_hat_post, delta_z_hat, c_k, a_emb = self.predictor.forward_candidates(
            z_s, k_pre, v_pre, node_mask, actions_inv, match_day, match_slot
        )
        b, kc, _ = actions_inv.shape
        z_exp = z_s.unsqueeze(1).expand(b, kc, self.d_model)
        val_in = torch.cat([z_exp, delta_z_hat, c_k, a_emb], dim=-1)
        h_v = self.value_drop(F.relu(self.value_fc1(val_in)))
        h_v = F.relu(self.value_fc2(h_v))
        heads = self.value_out(h_v)
        return heads, z_s, z_hat_post, delta_z_hat

    @torch.no_grad()
    def update_ema(self, tau: float) -> None:
        for p_online, p_ema in zip(self.encoder.parameters(), self.target_encoder.parameters()):
            p_ema.data.mul_(tau).add_(p_online.data, alpha=1.0 - tau)


def pairwise_ranking_loss(
    scores: torch.Tensor,
    y: torch.Tensor,
    feas: torch.Tensor,
    cand_mask: torch.Tensor,
    base_score: torch.Tensor,
) -> torch.Tensor:
    b_scale = (0.02 * base_score.abs()).clamp(min=1.0).view(-1, 1, 1)
    y_i = y.unsqueeze(2)
    y_j = y.unsqueeze(1)
    feas_i = feas.unsqueeze(2)
    feas_j = feas.unsqueeze(1)
    mask_j = cand_mask.unsqueeze(1)

    both_feas = feas_i & feas_j & (y_i > y_j)
    gap_w = torch.clamp(torch.asinh((y_i - y_j) / b_scale), min=0.1, max=3.0)
    pos_boost_both = torch.where(y_i > 0.0, 3.0, torch.where(y_i >= 0.0, 2.0, 1.0))
    w_both = gap_w * pos_boost_both

    feas_vs_infeas = feas_i & (~feas_j) & mask_j
    w_infeas = torch.where(y_i > 0.0, 3.0, torch.where(y_i >= 0.0, 2.0, 0.5))

    w = torch.where(both_feas, w_both, torch.where(feas_vs_infeas, w_infeas, 0.0))
    diff = scores.unsqueeze(2) - scores.unsqueeze(1)
    total_w = w.sum()
    if float(total_w.detach()) <= 0.0:
        return scores.sum() * 0.0
    return (w * F.softplus(-diff)).sum() / total_w.clamp(min=1e-6)


def vicreg_loss(z: torch.Tensor, cov_weight: float) -> torch.Tensor:
    n, d = z.shape
    if n < 2:
        return z.sum() * 0.0
    std = torch.sqrt(z.var(dim=0, unbiased=False) + 1e-4)
    var_l = F.relu(1.0 - std).mean()
    if n < 4:
        return var_l
    zc = z - z.mean(dim=0, keepdim=True)
    cov = (zc.T @ zc) / float(n - 1)
    off_diag = cov - torch.diag(torch.diag(cov))
    cov_l = (off_diag ** 2).sum() / float(d)
    return var_l + cov_weight * cov_l


@dataclass
class PackedGroupTensorsV2:
    pre_nodes: torch.Tensor  # [G, 16, 20]
    node_mask: torch.Tensor  # [G, 16] bool
    pre_same_day: torch.Tensor  # [G, 16, 16]
    base_score: torch.Tensor  # [G]
    actions: torch.Tensor  # [G, K_max, 25]
    match_day: torch.Tensor  # [G, K_max, 16]
    match_slot: torch.Tensor  # [G, K_max, 16]
    cand_mask: torch.Tensor  # [G, K_max] bool
    feas: torch.Tensor  # [G, K_max] bool
    d1: torch.Tensor  # [G, K_max]
    d2: torch.Tensor  # [G, K_max]
    post_idx: torch.Tensor  # [G, K_max] int64
    post_nodes: torch.Tensor  # [C_feas, 16, 20]
    post_same_day: torch.Tensor  # [C_feas, 16, 16]


def pack_dataset_tensors_v2(ds: MoveDatasetV2, device: torch.device) -> PackedGroupTensorsV2:
    num_g = ds.num_groups
    counts = ds.cand_end - ds.cand_start
    k_max = int(counts.max())

    actions_np = np.zeros((num_g, k_max, INV_ACTION_DIM), dtype=np.float32)
    match_day_np = np.zeros((num_g, k_max, MAX_NODES), dtype=np.float32)
    match_slot_np = np.zeros((num_g, k_max, MAX_NODES), dtype=np.float32)
    cand_mask_np = np.zeros((num_g, k_max), dtype=bool)
    feas_np = np.zeros((num_g, k_max), dtype=bool)
    d1_np = np.zeros((num_g, k_max), dtype=np.float32)
    d2_np = np.zeros((num_g, k_max), dtype=np.float32)
    post_idx_np = np.full((num_g, k_max), -1, dtype=np.int64)

    for g in range(num_g):
        s, e = int(ds.cand_start[g]), int(ds.cand_end[g])
        kc = e - s
        actions_np[g, :kc] = ds.actions_inv[s:e]
        match_day_np[g, :kc] = ds.match_day[s:e]
        match_slot_np[g, :kc] = ds.match_slot[s:e]
        cand_mask_np[g, :kc] = True
        feas_np[g, :kc] = ds.feasible[s:e]
        d1_np[g, :kc] = ds.delta_1[s:e]
        d2_np[g, :kc] = ds.delta_2[s:e]
        post_idx_np[g, :kc] = ds.feas_post_idx[s:e]

    return PackedGroupTensorsV2(
        pre_nodes=torch.from_numpy(ds.pre_nodes_inv).to(device),
        node_mask=torch.from_numpy(ds.node_mask).to(device),
        pre_same_day=torch.from_numpy(ds.pre_same_day).to(device),
        base_score=torch.from_numpy(ds.base_score).to(device),
        actions=torch.from_numpy(actions_np).to(device),
        match_day=torch.from_numpy(match_day_np).to(device),
        match_slot=torch.from_numpy(match_slot_np).to(device),
        cand_mask=torch.from_numpy(cand_mask_np).to(device),
        feas=torch.from_numpy(feas_np).to(device),
        d1=torch.from_numpy(d1_np).to(device),
        d2=torch.from_numpy(d2_np).to(device),
        post_idx=torch.from_numpy(post_idx_np).to(device),
        post_nodes=torch.from_numpy(ds.post_nodes_inv).to(device),
        post_same_day=torch.from_numpy(ds.post_same_day).to(device),
    )


def train_neural_model_v2(
    packed: PackedGroupTensorsV2,
    train_groups: np.ndarray,
    jepa_w: float,
    vicreg_w: float,
    epochs: int,
    batch_size: int,
    lr: float,
    weight_decay: float,
    jitter_std: float,
    seed: int,
    device: torch.device,
) -> MoveJevJepaNetV2:
    random.seed(seed)
    np.random.seed(seed)
    torch.manual_seed(seed)

    model = MoveJevJepaNetV2().to(device)
    model.target_encoder.eval()
    optimizer = torch.optim.AdamW(model.parameters(), lr=lr, weight_decay=weight_decay)

    n_train = len(train_groups)
    steps_per_epoch = max(1, (n_train + batch_size - 1) // batch_size)
    total_steps = epochs * steps_per_epoch
    warmup_steps = min(total_steps, 2 * steps_per_epoch)

    def lr_lambda(step: int) -> float:
        if step < warmup_steps:
            return float(step + 1) / float(max(1, warmup_steps))
        progress = float(step - warmup_steps) / float(max(1, total_steps - warmup_steps))
        cosine = 0.5 * (1.0 + math.cos(math.pi * progress))
        min_ratio = 1e-5 / lr
        return min_ratio + (1.0 - min_ratio) * cosine

    scheduler = torch.optim.lr_scheduler.LambdaLR(optimizer, lr_lambda)
    rng = np.random.default_rng(seed)

    node_jit_idx = torch.tensor(NODE_JITTER_COLS, device=device, dtype=torch.long)
    act_jit_idx = torch.tensor(ACT_JITTER_COLS, device=device, dtype=torch.long)

    global_step = 0
    tau_start, tau_end = 0.985, 0.996

    for _epoch in range(epochs):
        model.train()
        model.target_encoder.eval()
        perm = rng.permutation(train_groups)
        for start in range(0, n_train, batch_size):
            batch_g_np = perm[start : start + batch_size]
            batch_g = torch.from_numpy(batch_g_np).to(device=device, dtype=torch.long)

            pre_nodes = packed.pre_nodes[batch_g]
            node_mask = packed.node_mask[batch_g]
            pre_same_day = packed.pre_same_day[batch_g]
            actions = packed.actions[batch_g]
            match_day = packed.match_day[batch_g]
            match_slot = packed.match_slot[batch_g]
            cand_mask = packed.cand_mask[batch_g]
            feas = packed.feas[batch_g]
            d1 = packed.d1[batch_g]
            d2 = packed.d2[batch_g]
            base_score = packed.base_score[batch_g]
            post_idx_b = packed.post_idx[batch_g]

            if jitter_std > 0.0:
                pre_in = pre_nodes.clone()
                act_in = actions.clone()
                jn = torch.randn(
                    (pre_in.shape[0], pre_in.shape[1], len(NODE_JITTER_COLS)),
                    device=device,
                    dtype=pre_in.dtype,
                ) * jitter_std
                pre_in[:, :, node_jit_idx] += jn * node_mask.unsqueeze(-1).to(pre_in.dtype)

                ja = torch.randn(
                    (act_in.shape[0], act_in.shape[1], len(ACT_JITTER_COLS)),
                    device=device,
                    dtype=act_in.dtype,
                ) * jitter_std
                act_in[:, :, act_jit_idx] += ja * cand_mask.unsqueeze(-1).to(act_in.dtype)
            else:
                pre_in = pre_nodes
                act_in = actions

            heads, z_s, z_hat_post, delta_z_hat = model.forward_candidates(
                pre_in, node_mask, pre_same_day, act_in, match_day, match_slot
            )

            rank_d1 = heads[:, :, 0]
            rank_d12 = heads[:, :, 1]
            pred_d1_norm = heads[:, :, 2]
            pred_d2_norm = heads[:, :, 3]
            feas_logit = heads[:, :, 4]
            nonneg_logit = heads[:, :, 5]

            l_rank_d1 = pairwise_ranking_loss(rank_d1, d1, feas, cand_mask, base_score)
            l_rank_d12 = pairwise_ranking_loss(rank_d12, d1 + d2, feas, cand_mask, base_score)

            feas_mask_f = feas & cand_mask
            if bool(feas_mask_f.any()):
                scale_v = (0.05 * base_score.abs()).clamp(min=1.0).unsqueeze(1)
                tgt_d1_norm = torch.asinh(d1 / scale_v)[feas_mask_f]
                tgt_d2_norm = torch.asinh(d2 / scale_v)[feas_mask_f]
                l_reg_d1 = F.smooth_l1_loss(pred_d1_norm[feas_mask_f], tgt_d1_norm)
                l_reg_d2 = F.smooth_l1_loss(pred_d2_norm[feas_mask_f], tgt_d2_norm)
            else:
                l_reg_d1 = pred_d1_norm.sum() * 0.0
                l_reg_d2 = pred_d2_norm.sum() * 0.0

            l_feas = F.binary_cross_entropy_with_logits(
                feas_logit[cand_mask], feas[cand_mask].float()
            )
            nonneg_target = (feas & (d1 >= 0.0))[cand_mask].float()
            l_nonneg = F.binary_cross_entropy_with_logits(nonneg_logit[cand_mask], nonneg_target)

            loss = (
                1.0 * l_rank_d1
                + 0.5 * l_rank_d12
                + 0.5 * l_reg_d1
                + 0.25 * l_reg_d2
                + 0.5 * l_feas
                + 0.5 * l_nonneg
            )

            feas_b_idx, feas_k_idx = torch.where(feas_mask_f)
            if jepa_w > 0.0 and len(feas_b_idx) > 0:
                with torch.no_grad():
                    _, z_bar_pre = model.target_encoder(pre_nodes, node_mask, pre_same_day)
                    p_ids = post_idx_b[feas_b_idx, feas_k_idx]
                    post_nodes_feas = packed.post_nodes[p_ids]
                    post_mask_feas = node_mask[feas_b_idx]
                    post_sd_feas = packed.post_same_day[p_ids]
                    _, z_bar_post = model.target_encoder(post_nodes_feas, post_mask_feas, post_sd_feas)

                z_hat_feas = z_hat_post[feas_b_idx, feas_k_idx]
                delta_z_hat_feas = delta_z_hat[feas_b_idx, feas_k_idx]
                z_bar_pre_feas = z_bar_pre[feas_b_idx]

                l_next = (
                    (
                        F.normalize(z_hat_feas, dim=-1, eps=1e-8)
                        - F.normalize(z_bar_post, dim=-1, eps=1e-8)
                    )
                    ** 2
                ).sum(dim=-1).mean()

                delta_z_bar = z_bar_post - z_bar_pre_feas
                l_delta_cos = (
                    (
                        F.normalize(delta_z_hat_feas, dim=-1, eps=1e-8)
                        - F.normalize(delta_z_bar, dim=-1, eps=1e-8)
                    )
                    ** 2
                ).sum(dim=-1).mean()
                l_delta = l_delta_cos + 0.5 * F.smooth_l1_loss(delta_z_hat_feas, delta_z_bar)
                loss = loss + jepa_w * (0.5 * l_next + 0.5 * l_delta)

            if vicreg_w > 0.0:
                l_vic_z = vicreg_loss(z_s, cov_weight=0.1)
                if len(feas_b_idx) >= 2:
                    dz_feas = delta_z_hat[feas_b_idx, feas_k_idx]
                    l_vic_dz = 0.5 * vicreg_loss(dz_feas, cov_weight=0.1)
                else:
                    l_vic_dz = z_s.sum() * 0.0
                loss = loss + vicreg_w * (l_vic_z + l_vic_dz)

            if not torch.isfinite(loss):
                raise RuntimeError(f"Non-finite training loss at step {global_step}: {loss.item()}")

            optimizer.zero_grad(set_to_none=True)
            loss.backward()
            torch.nn.utils.clip_grad_norm_(model.parameters(), 1.0)
            optimizer.step()
            scheduler.step()

            progress = float(global_step) / float(max(1, total_steps - 1))
            tau = tau_start + (tau_end - tau_start) * 0.5 * (1.0 - math.cos(math.pi * progress))
            model.update_ema(tau)
            global_step += 1

    model.eval()
    return model


@torch.no_grad()
def predict_neural_dataset_v2(
    model: MoveJevJepaNetV2,
    ds: MoveDatasetV2,
    packed: PackedGroupTensorsV2,
    group_indices: np.ndarray,
    device: torch.device,
    batch_size: int = 128,
    compute_latent_diag: bool = True,
) -> Tuple[Dict[str, np.ndarray], Dict[str, float]]:
    model.eval()
    model.target_encoder.eval()

    cand_idx_list: List[int] = []
    for g in group_indices:
        cand_idx_list.extend(range(int(ds.cand_start[g]), int(ds.cand_end[g])))
    total_eval_c = len(cand_idx_list)

    rank_d1_all = np.zeros(ds.num_cands, dtype=np.float32)
    rank_d12_all = np.zeros(ds.num_cands, dtype=np.float32)
    pred_d1_norm_all = np.zeros(ds.num_cands, dtype=np.float32)
    pred_d2_norm_all = np.zeros(ds.num_cands, dtype=np.float32)
    feas_logit_all = np.zeros(ds.num_cands, dtype=np.float32)
    nonneg_logit_all = np.zeros(ds.num_cands, dtype=np.float32)

    z_s_list: List[np.ndarray] = []
    z_hat_list: List[np.ndarray] = []
    z_bar_pre_list: List[np.ndarray] = []
    z_bar_post_list: List[np.ndarray] = []
    dz_hat_list: List[np.ndarray] = []

    for start in range(0, len(group_indices), batch_size):
        batch_g_np = group_indices[start : start + batch_size]
        batch_g = torch.from_numpy(batch_g_np).to(device=device, dtype=torch.long)

        pre_nodes = packed.pre_nodes[batch_g]
        node_mask = packed.node_mask[batch_g]
        pre_same_day = packed.pre_same_day[batch_g]
        actions = packed.actions[batch_g]
        match_day = packed.match_day[batch_g]
        match_slot = packed.match_slot[batch_g]
        cand_mask = packed.cand_mask[batch_g]
        feas = packed.feas[batch_g]
        post_idx_b = packed.post_idx[batch_g]

        heads, z_s, z_hat_post, delta_z_hat = model.forward_candidates(
            pre_nodes, node_mask, pre_same_day, actions, match_day, match_slot
        )
        heads_np = heads.cpu().numpy()
        z_s_list.append(z_s.cpu().numpy())

        for b, g in enumerate(batch_g_np):
            s, e = int(ds.cand_start[g]), int(ds.cand_end[g])
            kc = e - s
            rank_d1_all[s:e] = heads_np[b, :kc, 0]
            rank_d12_all[s:e] = heads_np[b, :kc, 1]
            pred_d1_norm_all[s:e] = heads_np[b, :kc, 2]
            pred_d2_norm_all[s:e] = heads_np[b, :kc, 3]
            feas_logit_all[s:e] = heads_np[b, :kc, 4]
            nonneg_logit_all[s:e] = heads_np[b, :kc, 5]

        if compute_latent_diag:
            feas_mask_f = feas & cand_mask
            feas_b_idx, feas_k_idx = torch.where(feas_mask_f)
            if len(feas_b_idx) > 0:
                _, z_bar_pre = model.target_encoder(pre_nodes, node_mask, pre_same_day)
                p_ids = post_idx_b[feas_b_idx, feas_k_idx]
                post_nodes_feas = packed.post_nodes[p_ids]
                post_mask_feas = node_mask[feas_b_idx]
                post_sd_feas = packed.post_same_day[p_ids]
                _, z_bar_post = model.target_encoder(post_nodes_feas, post_mask_feas, post_sd_feas)

                z_hat_list.append(z_hat_post[feas_b_idx, feas_k_idx].cpu().numpy())
                dz_hat_list.append(delta_z_hat[feas_b_idx, feas_k_idx].cpu().numpy())
                z_bar_pre_list.append(z_bar_pre[feas_b_idx].cpu().numpy())
                z_bar_post_list.append(z_bar_post.cpu().numpy())

    p_feas = 1.0 / (1.0 + np.exp(-np.clip(feas_logit_all, -20.0, 20.0)))
    log_p_feas = np.log(np.clip(p_feas, 1e-4, 1.0)).astype(np.float32)
    score_d1 = (0.5 * rank_d1_all + 1.0 * pred_d1_norm_all + 0.5 * nonneg_logit_all + 2.0 * log_p_feas).astype(np.float32)
    score_d12 = (0.5 * rank_d12_all + 1.0 * (pred_d1_norm_all + pred_d2_norm_all) + 2.0 * log_p_feas).astype(np.float32)

    ev_cands = np.array(cand_idx_list, dtype=np.int64)
    ev_s1 = score_d1[ev_cands]
    within_stds = []
    for g in group_indices:
        s, e = int(ds.cand_start[g]), int(ds.cand_end[g])
        if e - s >= 2:
            within_stds.append(float(np.std(score_d1[s:e])))

    z_all = np.concatenate(z_s_list, axis=0)
    z_dim_std = z_all.std(axis=0)
    zc = z_all - z_all.mean(axis=0, keepdims=True)
    cov = np.cov(zc, rowvar=False)
    denom = np.outer(np.maximum(z_dim_std, 1e-8), np.maximum(z_dim_std, 1e-8))
    corr = cov / denom
    off_mask = ~np.eye(corr.shape[0], dtype=bool)

    rel_b = model.predictor.rel_bias.detach().cpu().numpy()
    sd_b0 = model.encoder.blocks[0].same_day_bias.detach().cpu().numpy()
    sd_b1 = model.encoder.blocks[1].same_day_bias.detach().cpu().numpy()

    diag: Dict[str, float] = {
        "n_eval_cands": float(total_eval_c),
        "score_d1_global_std": float(np.std(ev_s1)),
        "score_d1_within_group_std": float(np.mean(within_stds)) if within_stds else 0.0,
        "z_s_dim_std_min": float(z_dim_std.min()),
        "z_s_dim_std_mean": float(z_dim_std.mean()),
        "z_s_dim_std_max": float(z_dim_std.max()),
        "z_s_mean_abs_offdiag_corr": float(np.abs(corr[off_mask]).mean()),
        "rel_bias_day_mean_abs": float(np.abs(rel_b[:, 0]).mean()),
        "rel_bias_slot_mean_abs": float(np.abs(rel_b[:, 1]).mean()),
        "rel_bias_day_max": float(rel_b[:, 0].max()),
        "rel_bias_slot_min": float(rel_b[:, 1].min()),
        "rel_bias_slot_max": float(rel_b[:, 1].max()),
        "same_day_bias_l0_mean_abs": float(np.abs(sd_b0).mean()),
        "same_day_bias_l1_mean_abs": float(np.abs(sd_b1).mean()),
    }

    if compute_latent_diag and z_hat_list:
        zh = np.concatenate(z_hat_list, axis=0)
        dzh = np.concatenate(dz_hat_list, axis=0)
        zb_pre = np.concatenate(z_bar_pre_list, axis=0)
        zb_post = np.concatenate(z_bar_post_list, axis=0)

        def row_norm(x: np.ndarray) -> np.ndarray:
            return x / np.maximum(np.linalg.norm(x, axis=1, keepdims=True), 1e-8)

        zh_n = row_norm(zh)
        zbp_n = row_norm(zb_post)
        cos_next = float((zh_n * zbp_n).sum(axis=1).mean())
        rng_perm = np.random.default_rng(12345).permutation(len(zb_post))
        cos_rand = float((zh_n * zbp_n[rng_perm]).sum(axis=1).mean())

        dz_true = zb_post - zb_pre
        dzh_n = row_norm(dzh)
        dzt_n = row_norm(dz_true)
        cos_delta = float((dzh_n * dzt_n).sum(axis=1).mean())

        mse_pred = float(((zh - zb_post) ** 2).mean())
        mse_ident = float(((zb_pre - zb_post) ** 2).mean())
        delta_r2 = 1.0 - mse_pred / max(mse_ident, 1e-12)

        diag["jepa_cos_next"] = cos_next
        diag["jepa_cos_random_pair"] = cos_rand
        diag["jepa_cos_delta"] = cos_delta
        diag["jepa_delta_r2"] = float(delta_r2)

    preds = {
        "score_d1": score_d1,
        "score_d12": score_d12,
        "rank_d1_only": rank_d1_all,
        "rank_d12_only": rank_d12_all,
        "feas_score": feas_logit_all,
        "nonneg_score": nonneg_logit_all,
        "pos_score": (pred_d1_norm_all + 2.0 * log_p_feas).astype(np.float32),
    }
    return preds, diag


def evaluate_predictions(
    ds: MoveDatasetV2,
    group_indices: np.ndarray,
    score_d1: np.ndarray,
    score_d12: np.ndarray,
    feas_score: np.ndarray,
    nonneg_score: np.ndarray,
    pos_score: np.ndarray,
    random_tiebreak: bool = False,
    pure_random: bool = False,
    n_tiebreak_reps: int = 50,
    seed: int = 777,
) -> Tuple[Dict[str, float], Dict[int, Dict[str, float]]]:
    reps = n_tiebreak_reps if (random_tiebreak or pure_random) else 1
    rng = np.random.default_rng(seed)

    full_groups: List[int] = []
    pos_d1_groups: List[int] = []
    nonneg_d1_groups: List[int] = []
    pos_d12_groups: List[int] = []
    feas_d1_groups: List[int] = []
    feas_d12_groups: List[int] = []

    all_cands: List[int] = []
    oracle_acc_d1_sum = 0.0
    oracle_acc_d12_sum = 0.0

    for g in group_indices:
        g_int = int(g)
        s, e = int(ds.cand_start[g_int]), int(ds.cand_end[g_int])
        all_cands.extend(range(s, e))
        if e - s < 2:
            continue
        full_groups.append(g_int)
        feas_m = ds.feasible[s:e]
        if bool(feas_m.any()):
            d1_f = ds.delta_1[s:e][feas_m]
            d12_f = (ds.delta_1[s:e] + ds.delta_2[s:e])[feas_m]
            max_d1_f = float(d1_f.max())
            max_d12_f = float(d12_f.max())
            oracle_acc_d1_sum += max(0.0, max_d1_f)
            oracle_acc_d12_sum += max(0.0, max_d12_f)
            if max_d1_f > 0.0:
                pos_d1_groups.append(g_int)
            if max_d1_f >= 0.0:
                nonneg_d1_groups.append(g_int)
            if max_d12_f > 0.0:
                pos_d12_groups.append(g_int)
            if int(feas_m.sum()) >= 2:
                if float(d1_f.max()) > float(d1_f.min()):
                    feas_d1_groups.append(g_int)
                if float(d12_f.max()) > float(d12_f.min()):
                    feas_d12_groups.append(g_int)

    pos_d1_set = set(pos_d1_groups)
    nonneg_d1_set = set(nonneg_d1_groups)
    pos_d12_set = set(pos_d12_groups)
    feas_d1_set = set(feas_d1_groups)
    feas_d12_set = set(feas_d12_groups)

    per_group_acc3 = np.zeros(len(full_groups), dtype=np.float64)
    per_group_regret_d1 = np.zeros(len(feas_d1_groups), dtype=np.float64)

    accum_names = [
        "acc_gain_d1@1", "acc_gain_d1@3",
        "pos_hit_d1@1", "pos_hit_d1@3",
        "nonneg_hit_d1@1", "nonneg_hit_d1@3",
        "acc_gain_d12@1", "acc_gain_d12@3",
        "pos_hit_d12@1", "pos_hit_d12@3",
        "feas_d1_top1", "feas_d1_top3", "feas_d1_mean", "feas_d1_regret", "feas_d1_ndcg3", "feas_d1_spearman",
        "feas_d12_top1", "feas_d12_top3", "feas_d12_mean", "feas_d12_regret", "feas_d12_ndcg3", "feas_d12_spearman",
    ]
    sums = {k: 0.0 for k in accum_names}
    sp_d1_cnt = 0
    sp_d12_cnt = 0

    for _rep in range(reps):
        if pure_random:
            tie_noise = rng.random(ds.num_cands)
            cur_s1 = tie_noise
            cur_s12 = tie_noise
        elif random_tiebreak:
            eps = rng.uniform(0.0, 1e-4, size=ds.num_cands)
            cur_s1 = score_d1 + eps
            cur_s12 = score_d12 + eps
        else:
            cur_s1 = score_d1
            cur_s12 = score_d12

        fd1_idx = 0
        for f_i, g_int in enumerate(full_groups):
            s, e = int(ds.cand_start[g_int]), int(ds.cand_end[g_int])
            feas_m = ds.feasible[s:e]
            d1_g = ds.delta_1[s:e]
            d12_g = d1_g + ds.delta_2[s:e]
            s1_g = cur_s1[s:e]
            s12_g = cur_s12[s:e]

            order1 = np.argsort(-s1_g, kind="mergesort")
            top1_i = order1[0]
            top3_i = order1[: min(3, len(order1))]
            ag1 = float(d1_g[top1_i]) if feas_m[top1_i] and d1_g[top1_i] > 0.0 else 0.0
            feas_top3_d1 = d1_g[top3_i][feas_m[top3_i]]
            ag3 = float(max(0.0, feas_top3_d1.max())) if len(feas_top3_d1) > 0 else 0.0
            sums["acc_gain_d1@1"] += ag1
            sums["acc_gain_d1@3"] += ag3
            per_group_acc3[f_i] += ag3

            if g_int in pos_d1_set:
                if feas_m[top1_i] and d1_g[top1_i] > 0.0:
                    sums["pos_hit_d1@1"] += 1.0
                if len(feas_top3_d1) > 0 and float(feas_top3_d1.max()) > 0.0:
                    sums["pos_hit_d1@3"] += 1.0

            if g_int in nonneg_d1_set:
                if feas_m[top1_i] and d1_g[top1_i] >= 0.0:
                    sums["nonneg_hit_d1@1"] += 1.0
                if len(feas_top3_d1) > 0 and float(feas_top3_d1.max()) >= 0.0:
                    sums["nonneg_hit_d1@3"] += 1.0

            order12 = np.argsort(-s12_g, kind="mergesort")
            top1_12 = order12[0]
            top3_12 = order12[: min(3, len(order12))]
            ag1_12 = float(d12_g[top1_12]) if feas_m[top1_12] and d12_g[top1_12] > 0.0 else 0.0
            feas_top3_d12 = d12_g[top3_12][feas_m[top3_12]]
            ag3_12 = float(max(0.0, feas_top3_d12.max())) if len(feas_top3_d12) > 0 else 0.0
            sums["acc_gain_d12@1"] += ag1_12
            sums["acc_gain_d12@3"] += ag3_12

            if g_int in pos_d12_set:
                if feas_m[top1_12] and d12_g[top1_12] > 0.0:
                    sums["pos_hit_d12@1"] += 1.0
                if len(feas_top3_d12) > 0 and float(feas_top3_d12.max()) > 0.0:
                    sums["pos_hit_d12@3"] += 1.0

            if g_int in feas_d1_set:
                yf = d1_g[feas_m]
                sf = s1_g[feas_m]
                ford = np.argsort(-sf, kind="mergesort")
                ymax = float(yf.max())
                ymin = float(yf.min())
                best1 = float(yf[ford[0]])
                top3_f = yf[ford[: min(3, len(ford))]]
                if abs(best1 - ymax) <= 1e-6:
                    sums["feas_d1_top1"] += 1.0
                if abs(float(top3_f.max()) - ymax) <= 1e-6:
                    sums["feas_d1_top3"] += 1.0
                sums["feas_d1_mean"] += best1
                reg = ymax - best1
                sums["feas_d1_regret"] += reg
                per_group_regret_d1[fd1_idx] += reg
                fd1_idx += 1

                rel = (yf - ymin) / (ymax - ymin)
                rel_ord = rel[ford[: min(3, len(ford))]]
                rel_ideal = np.sort(rel)[::-1][: min(3, len(rel))]
                discounts = 1.0 / np.log2(np.arange(2, 2 + len(rel_ord)))
                dcg = float((rel_ord * discounts).sum())
                idcg = float((rel_ideal * discounts).sum())
                sums["feas_d1_ndcg3"] += (dcg / idcg) if idcg > 0.0 else 0.0

                if len(yf) >= 3:
                    sp = spearmanr(sf, yf).statistic
                    if np.isfinite(sp):
                        sums["feas_d1_spearman"] += float(sp)
                    sp_d1_cnt += 1

            if g_int in feas_d12_set:
                yf = d12_g[feas_m]
                sf = s12_g[feas_m]
                ford = np.argsort(-sf, kind="mergesort")
                ymax = float(yf.max())
                ymin = float(yf.min())
                best1 = float(yf[ford[0]])
                top3_f = yf[ford[: min(3, len(ford))]]
                if abs(best1 - ymax) <= 1e-6:
                    sums["feas_d12_top1"] += 1.0
                if abs(float(top3_f.max()) - ymax) <= 1e-6:
                    sums["feas_d12_top3"] += 1.0
                sums["feas_d12_mean"] += best1
                sums["feas_d12_regret"] += (ymax - best1)

                rel = (yf - ymin) / (ymax - ymin)
                rel_ord = rel[ford[: min(3, len(ford))]]
                rel_ideal = np.sort(rel)[::-1][: min(3, len(rel))]
                discounts = 1.0 / np.log2(np.arange(2, 2 + len(rel_ord)))
                dcg = float((rel_ord * discounts).sum())
                idcg = float((rel_ideal * discounts).sum())
                sums["feas_d12_ndcg3"] += (dcg / idcg) if idcg > 0.0 else 0.0

                if len(yf) >= 3:
                    sp = spearmanr(sf, yf).statistic
                    if np.isfinite(sp):
                        sums["feas_d12_spearman"] += float(sp)
                    sp_d12_cnt += 1

    n_full = max(1, len(full_groups))
    n_pos1 = max(1, len(pos_d1_groups))
    n_nonneg1 = max(1, len(nonneg_d1_groups))
    n_pos12 = max(1, len(pos_d12_groups))
    n_fd1 = max(1, len(feas_d1_groups))
    n_fd12 = max(1, len(feas_d12_groups))

    oracle_ag1_mean = oracle_acc_d1_sum / n_full
    oracle_ag12_mean = oracle_acc_d12_sum / n_full

    summary = {
        "n_full_groups": float(len(full_groups)),
        "n_pos_d1_groups": float(len(pos_d1_groups)),
        "n_nonneg_d1_groups": float(len(nonneg_d1_groups)),
        "n_pos_d12_groups": float(len(pos_d12_groups)),
        "n_feas_d1_groups": float(len(feas_d1_groups)),
        "n_feas_d12_groups": float(len(feas_d12_groups)),
        "oracle_acc_gain_d1": oracle_ag1_mean,
        "oracle_acc_gain_d12": oracle_ag12_mean,
        "acc_gain_d1@1": sums["acc_gain_d1@1"] / (reps * n_full),
        "acc_gain_d1@3": sums["acc_gain_d1@3"] / (reps * n_full),
        "acc_gain_d1@1_pct_oracle": 100.0 * (sums["acc_gain_d1@1"] / (reps * n_full)) / max(oracle_ag1_mean, 1e-9),
        "acc_gain_d1@3_pct_oracle": 100.0 * (sums["acc_gain_d1@3"] / (reps * n_full)) / max(oracle_ag1_mean, 1e-9),
        "pos_hit_d1@1": sums["pos_hit_d1@1"] / (reps * n_pos1),
        "pos_hit_d1@3": sums["pos_hit_d1@3"] / (reps * n_pos1),
        "nonneg_hit_d1@1": sums["nonneg_hit_d1@1"] / (reps * n_nonneg1),
        "nonneg_hit_d1@3": sums["nonneg_hit_d1@3"] / (reps * n_nonneg1),
        "acc_gain_d12@1": sums["acc_gain_d12@1"] / (reps * n_full),
        "acc_gain_d12@3": sums["acc_gain_d12@3"] / (reps * n_full),
        "pos_hit_d12@1": sums["pos_hit_d12@1"] / (reps * n_pos12),
        "pos_hit_d12@3": sums["pos_hit_d12@3"] / (reps * n_pos12),
        "feas_d1_top1": sums["feas_d1_top1"] / (reps * n_fd1),
        "feas_d1_top3": sums["feas_d1_top3"] / (reps * n_fd1),
        "feas_d1_mean": sums["feas_d1_mean"] / (reps * n_fd1),
        "feas_d1_regret": sums["feas_d1_regret"] / (reps * n_fd1),
        "feas_d1_ndcg3": sums["feas_d1_ndcg3"] / (reps * n_fd1),
        "feas_d1_spearman": sums["feas_d1_spearman"] / max(1, sp_d1_cnt),
        "feas_d12_top1": sums["feas_d12_top1"] / (reps * n_fd12),
        "feas_d12_top3": sums["feas_d12_top3"] / (reps * n_fd12),
        "feas_d12_mean": sums["feas_d12_mean"] / (reps * n_fd12),
        "feas_d12_regret": sums["feas_d12_regret"] / (reps * n_fd12),
        "feas_d12_ndcg3": sums["feas_d12_ndcg3"] / (reps * n_fd12),
        "feas_d12_spearman": sums["feas_d12_spearman"] / max(1, sp_d12_cnt),
    }

    c_arr = np.asarray(all_cands, dtype=np.int64)
    y_feas = ds.feasible[c_arr].astype(np.int32)
    y_nonneg = (ds.feasible[c_arr] & (ds.delta_1[c_arr] >= 0.0)).astype(np.int32)
    y_pos = (ds.feasible[c_arr] & (ds.delta_1[c_arr] > 0.0)).astype(np.int32)

    if pure_random:
        summary["feas_roc_auc"] = 0.5
        summary["nonneg_roc_auc"] = 0.5
        summary["nonneg_pr_auc"] = float(y_nonneg.mean())
        summary["pos_roc_auc"] = 0.5
        summary["pos_pr_auc"] = float(y_pos.mean())
    else:
        summary["feas_roc_auc"] = float(roc_auc_score(y_feas, feas_score[c_arr])) if len(np.unique(y_feas)) > 1 else 0.5
        summary["nonneg_roc_auc"] = float(roc_auc_score(y_nonneg, nonneg_score[c_arr])) if len(np.unique(y_nonneg)) > 1 else 0.5
        summary["nonneg_pr_auc"] = float(average_precision_score(y_nonneg, nonneg_score[c_arr])) if y_nonneg.sum() > 0 else 0.0
        summary["pos_roc_auc"] = float(roc_auc_score(y_pos, pos_score[c_arr])) if len(np.unique(y_pos)) > 1 else 0.5
        summary["pos_pr_auc"] = float(average_precision_score(y_pos, pos_score[c_arr])) if y_pos.sum() > 0 else 0.0

    per_group_map: Dict[int, Dict[str, float]] = {}
    per_group_acc3 /= reps
    per_group_regret_d1 /= reps
    for f_i, g_int in enumerate(full_groups):
        per_group_map[g_int] = {"acc_gain_d1@3": float(per_group_acc3[f_i])}
    for r_i, g_int in enumerate(feas_d1_groups):
        per_group_map[g_int]["feas_d1_regret"] = float(per_group_regret_d1[r_i])

    return summary, per_group_map


def fit_hgb_and_predict_pair(
    ds_train: MoveDatasetV2,
    x_train_full: np.ndarray,
    train_groups: np.ndarray,
    x_eval1_full: np.ndarray,
    x_eval3_full: np.ndarray,
    seed: int,
) -> Tuple[Dict[str, np.ndarray], Dict[str, np.ndarray]]:
    train_c_list: List[int] = []
    for g in train_groups:
        train_c_list.extend(range(int(ds_train.cand_start[g]), int(ds_train.cand_end[g])))
    tr_idx = np.asarray(train_c_list, dtype=np.int64)

    x_tr = x_train_full[tr_idx]
    y_feas = ds_train.feasible[tr_idx].astype(np.int32)
    y_nonneg = (ds_train.feasible[tr_idx] & (ds_train.delta_1[tr_idx] >= 0.0)).astype(np.int32)
    y_pos = (ds_train.feasible[tr_idx] & (ds_train.delta_1[tr_idx] > 0.0)).astype(np.int32)

    clf_kwargs = dict(max_iter=200, max_depth=6, learning_rate=0.05, random_state=seed)
    reg_kwargs = dict(max_iter=200, max_depth=6, learning_rate=0.05, random_state=seed)

    clf_feas = HistGradientBoostingClassifier(**clf_kwargs).fit(x_tr, y_feas)
    clf_nonneg = HistGradientBoostingClassifier(**clf_kwargs).fit(x_tr, y_nonneg)
    clf_pos = HistGradientBoostingClassifier(**clf_kwargs).fit(x_tr, y_pos)

    feas_tr_mask = ds_train.feasible[tr_idx]
    tr_feas_idx = tr_idx[feas_tr_mask]
    x_tr_f = x_train_full[tr_feas_idx]
    scale_tr = np.maximum(0.05 * np.abs(ds_train.base_score[ds_train.cand_group_idx[tr_feas_idx]]), 1.0)
    y_d1_norm = np.arcsinh(ds_train.delta_1[tr_feas_idx] / scale_tr)
    y_d12_norm = np.arcsinh((ds_train.delta_1[tr_feas_idx] + ds_train.delta_2[tr_feas_idx]) / scale_tr)

    reg_d1 = HistGradientBoostingRegressor(**reg_kwargs).fit(x_tr_f, y_d1_norm)
    reg_d12 = HistGradientBoostingRegressor(**reg_kwargs).fit(x_tr_f, y_d12_norm)

    def predict_on(x_eval: np.ndarray) -> Dict[str, np.ndarray]:
        p_feas = clf_feas.predict_proba(x_eval)[:, 1].astype(np.float32)
        p_nonneg = clf_nonneg.predict_proba(x_eval)[:, 1].astype(np.float32)
        p_pos = clf_pos.predict_proba(x_eval)[:, 1].astype(np.float32)
        pred_d1 = reg_d1.predict(x_eval).astype(np.float32)
        pred_d12 = reg_d12.predict(x_eval).astype(np.float32)
        log_p_feas = 2.0 * np.log(np.clip(p_feas, 1e-4, 1.0)).astype(np.float32)
        return {
            "score_d1": pred_d1 + log_p_feas,
            "score_d12": pred_d12 + log_p_feas,
            "feas_score": p_feas,
            "nonneg_score": p_nonneg,
            "pos_score": p_pos,
        }

    return predict_on(x_eval1_full), predict_on(x_eval3_full)


def make_cv_folds_v2(
    ds: MoveDatasetV2,
    split_mode: str,
    n_folds: int = 4,
) -> List[Tuple[np.ndarray, np.ndarray, str]]:
    if split_mode == "run":
        runs = ds.unique_runs
        if len(runs) % n_folds != 0:
            raise ValueError(f"Expected run count divisible by {n_folds}, got {len(runs)}")
        per_fold = len(runs) // n_folds
        folds = []
        for f in range(n_folds):
            val_runs = runs[f * per_fold : (f + 1) * per_fold]
            val_set = set(val_runs)
            is_val = np.array([r in val_set for r in ds.run_ids], dtype=bool)
            folds.append((np.where(~is_val)[0], np.where(is_val)[0], f"runs:{val_runs[0]}..{val_runs[-1]}"))
        return folds

    if split_mode == "series":
        key_counts = Counter(ds.target_series_key.tolist())
        sorted_keys = sorted(key_counts.keys(), key=lambda k: (-key_counts[k], k))
        fold_counts = [0] * n_folds
        key_to_fold: Dict[str, int] = {}
        for k in sorted_keys:
            f = min(range(n_folds), key=lambda i: fold_counts[i])
            key_to_fold[k] = f
            fold_counts[f] += key_counts[k]

        folds = []
        group_folds = np.array([key_to_fold[k] for k in ds.target_series_key], dtype=np.int32)
        for f in range(n_folds):
            is_val = group_folds == f
            tr_idx = np.where(~is_val)[0]
            va_idx = np.where(is_val)[0]
            tr_series = set(ds.target_series_key[tr_idx].tolist())
            va_series = set(ds.target_series_key[va_idx].tolist())
            overlap = tr_series & va_series
            if overlap:
                raise AssertionError(f"Series leakage in fold {f}: {len(overlap)} overlapping series")
            folds.append((tr_idx, va_idx, f"series_f{f}({len(va_series)}keys,{len(va_idx)}g)"))
        return folds

    raise ValueError(f"Unknown split_mode: {split_mode}")


def paired_tests_report(
    ds: MoveDatasetV2,
    a_per_group: Dict[int, Dict[str, float]],
    b_per_group: Dict[int, Dict[str, float]],
    metric: str,
    higher_is_better: bool,
) -> Dict[str, float]:
    common_g = sorted(g for g in a_per_group if g in b_per_group and metric in a_per_group[g] and metric in b_per_group[g])
    a_vals = np.array([a_per_group[g][metric] for g in common_g], dtype=np.float64)
    b_vals = np.array([b_per_group[g][metric] for g in common_g], dtype=np.float64)
    diff = (a_vals - b_vals) if higher_is_better else (b_vals - a_vals)

    if np.all(np.abs(diff) < 1e-12):
        t_stat, t_p, w_p = 0.0, 1.0, 1.0
    else:
        t_res = ttest_rel(diff, np.zeros_like(diff))
        t_stat, t_p = float(t_res.statistic), float(t_res.pvalue)
        nz = diff[np.abs(diff) > 1e-12]
        w_p = float(wilcoxon(nz).pvalue) if len(nz) >= 1 else 1.0

    runs = sorted(set(ds.run_ids[g] for g in common_g))
    run_diffs = []
    for r in runs:
        idxs = [i for i, g in enumerate(common_g) if ds.run_ids[g] == r]
        run_diffs.append(float(diff[idxs].mean()))
    run_diffs_arr = np.asarray(run_diffs, dtype=np.float64)
    rt_p = 1.0 if np.all(np.abs(run_diffs_arr) < 1e-12) else float(ttest_rel(run_diffs_arr, np.zeros_like(run_diffs_arr)).pvalue)

    return {
        "n_groups": float(len(common_g)),
        "mean_diff_A_better": float(diff.mean()),
        "group_t_stat": t_stat,
        "group_t_p": t_p,
        "group_wilcoxon_p": w_p,
        "n_runs": float(len(runs)),
        "run_wins": float((run_diffs_arr > 0.0).sum()),
        "run_t_p": rt_p,
    }


def aggregate_seed_dicts(dicts: List[Dict[str, float]]) -> Dict[str, Dict[str, float]]:
    keys = list(dicts[0].keys())
    out = {}
    for k in keys:
        vals = np.array([d[k] for d in dicts], dtype=np.float64)
        out[k] = {"mean": float(vals.mean()), "std": float(vals.std(ddof=0))}
    return out


def average_per_group_maps(maps: List[Dict[int, Dict[str, float]]]) -> Dict[int, Dict[str, float]]:
    all_g = sorted(maps[0].keys())
    out: Dict[int, Dict[str, float]] = {}
    for g in all_g:
        out[g] = {}
        for m in maps[0][g]:
            out[g][m] = float(np.mean([mp[g][m] for mp in maps]))
    return out


def format_ms(agg: Dict[str, Dict[str, float]], key: str, fmt: str = ".4f") -> str:
    m = agg[key]["mean"]
    s = agg[key]["std"]
    if s > 0.0:
        return f"{format(m, fmt)}±{format(s, fmt)}"
    return format(m, fmt)


def print_summary_table(title: str, results: Dict[str, Dict[str, Dict[str, float]]]) -> None:
    print(f"\n=== {title} ===")
    header = (
        f"{'Method':12s} | {'AccG@3':16s} | {'%Orac':6s} | {'PosHit@1':13s} | {'PosHit@3':13s} | "
        f"{'fD1 Top1':13s} | {'fD1 Top3':13s} | {'fD1 Regret':17s} | {'fD1 NDCG3':13s} | {'Sp(d1)':13s} | {'fD12 Top1':13s} | {'FeasAUC':13s}"
    )
    print(header)
    print("-" * len(header))
    for name, agg in results.items():
        print(
            f"{name:12s} | "
            f"{format_ms(agg, 'acc_gain_d1@3', '.1f'):16s} | "
            f"{agg['acc_gain_d1@3_pct_oracle']['mean']:5.1f}% | "
            f"{format_ms(agg, 'pos_hit_d1@1', '.3f'):13s} | "
            f"{format_ms(agg, 'pos_hit_d1@3', '.3f'):13s} | "
            f"{format_ms(agg, 'feas_d1_top1', '.3f'):13s} | "
            f"{format_ms(agg, 'feas_d1_top3', '.3f'):13s} | "
            f"{format_ms(agg, 'feas_d1_regret', '.1f'):17s} | "
            f"{format_ms(agg, 'feas_d1_ndcg3', '.3f'):13s} | "
            f"{format_ms(agg, 'feas_d1_spearman', '+.3f'):13s} | "
            f"{format_ms(agg, 'feas_d12_top1', '.3f'):13s} | "
            f"{format_ms(agg, 'feas_roc_auc', '.3f'):13s}"
        )


def resolve_device(req: str) -> torch.device:
    if req == "cpu":
        return torch.device("cpu")
    if req == "mps":
        if not torch.backends.mps.is_available():
            raise RuntimeError("MPS requested but not available")
        return torch.device("mps")
    return torch.device("cpu")


def main() -> None:
    parser = argparse.ArgumentParser(description="Stage 3b: Domain-Invariant Relational Jev-JEPA.")
    parser.add_argument("--data-dir", default="experiments/learned-search/data/move-transitions-v1")
    parser.add_argument("--out-report", default="experiments/learned-search/data/move-jepa-stage3b-report.json")
    parser.add_argument("--ckpt-dir", default="experiments/learned-search/data/move-jepa-v2-checkpoints")
    parser.add_argument("--split-mode", choices=("series", "run"), default="series")
    parser.add_argument("--device", choices=("auto", "cpu", "mps"), default="cpu")
    parser.add_argument("--epochs", type=int, default=20)
    parser.add_argument("--batch-size", type=int, default=64)
    parser.add_argument("--lr", type=float, default=1.5e-3)
    parser.add_argument("--weight-decay", type=float, default=1e-2)
    parser.add_argument("--jitter-std", type=float, default=0.03)
    parser.add_argument("--seeds", type=int, nargs="+", default=[0, 1, 2])
    parser.add_argument("--jepa-w", type=float, default=0.5)
    parser.add_argument("--vicreg-w", type=float, default=0.15)
    parser.add_argument("--smoke", action="store_true", help="1 fold, 1 seed, 3 epochs sanity check.")
    args = parser.parse_args()

    t0 = time.time()
    device = resolve_device(args.device)
    epochs = 3 if args.smoke else args.epochs
    seeds = [args.seeds[0]] if args.smoke else args.seeds
    n_folds_to_run = 1 if args.smoke else 4

    print(
        f"Stage 3b Relational Jev-JEPA | split={args.split_mode} | device={device} | smoke={args.smoke} | "
        f"epochs={epochs} | seeds={seeds} | jepa_w={args.jepa_w} | vicreg_w={args.vicreg_w} | "
        f"wd={args.weight_decay} | jitter={args.jitter_std}"
    )

    ds1 = load_dataset_v2(args.data_dir, "inst1-s*.jsonl", "inst1")
    ds3 = load_dataset_v2(args.data_dir, "inst2-s3-s*.jsonl", "inst2-s3")
    print(f"Loaded {ds1.name}: {len(ds1.unique_runs)} runs, {ds1.num_groups} groups, {len(set(ds1.target_series_key.tolist()))} unique series, {ds1.num_cands} cands ({int(ds1.feasible.sum())} feas)")
    print(f"Loaded {ds3.name}: {len(ds3.unique_runs)} runs, {ds3.num_groups} groups, {len(set(ds3.target_series_key.tolist()))} unique series, {ds3.num_cands} cands ({int(ds3.feasible.sum())} feas)")

    folds = make_cv_folds_v2(ds1, split_mode=args.split_mode, n_folds=4)
    active_folds = folds[:n_folds_to_run]
    inst1_eval_groups = np.concatenate([va for _, va, _ in active_folds])
    inst3_all_groups = np.arange(ds3.num_groups, dtype=np.int64)

    x1_hgb_raw = build_hgb_features_raw(ds1)
    x3_hgb_raw = build_hgb_features_raw(ds3)
    x1_hgb_inv = build_hgb_features_inv(ds1)
    x3_hgb_inv = build_hgb_features_inv(ds3)

    packed1 = pack_dataset_tensors_v2(ds1, device)
    packed3 = pack_dataset_tensors_v2(ds3, device)

    methods_order = ["random", "stage1_heur", "soft_heur", "hgb_raw", "hgb_inv", "value_only", "jev_jepa"]
    inst1_seed_summaries: Dict[str, List[Dict[str, float]]] = {m: [] for m in methods_order}
    inst3_model_summaries: Dict[str, List[Dict[str, float]]] = {m: [] for m in methods_order}
    inst1_per_group_maps: Dict[str, List[Dict[int, Dict[str, float]]]] = {m: [] for m in methods_order}
    inst3_per_group_maps: Dict[str, List[Dict[int, Dict[str, float]]]] = {m: [] for m in methods_order}

    scoring_diag: Dict[str, Dict[str, List[Dict[str, float]]]] = {
        "value_only": {"inst1_combined": [], "inst1_rank_only": [], "inst3_combined": [], "inst3_rank_only": []},
        "jev_jepa": {"inst1_combined": [], "inst1_rank_only": [], "inst3_combined": [], "inst3_rank_only": []},
    }
    latent_diags: Dict[str, Dict[str, List[Dict[str, float]]]] = {
        "value_only": {"inst1": [], "inst3": []},
        "jev_jepa": {"inst1": [], "inst3": []},
    }

    for ds_cur, g_cur, s_store, pg_store in (
        (ds1, inst1_eval_groups, inst1_seed_summaries, inst1_per_group_maps),
        (ds3, inst3_all_groups, inst3_model_summaries, inst3_per_group_maps),
    ):
        zeros = np.zeros(ds_cur.num_cands, dtype=np.float32)
        m_rand, pg_rand = evaluate_predictions(ds_cur, g_cur, zeros, zeros, zeros, zeros, zeros, pure_random=True)
        s_store["random"].append(m_rand)
        pg_store["random"].append(pg_rand)

        s1_tier = (-ds_cur.heuristic_tier).astype(np.float32)
        m_s1, pg_s1 = evaluate_predictions(ds_cur, g_cur, s1_tier, s1_tier, s1_tier, s1_tier, s1_tier, random_tiebreak=True)
        s_store["stage1_heur"].append(m_s1)
        pg_store["stage1_heur"].append(pg_s1)

        s_soft = compute_soft_heur_scores(ds_cur.actions_raw)
        m_soft, pg_soft = evaluate_predictions(ds_cur, g_cur, s_soft, s_soft, s_soft, s_soft, s_soft)
        s_store["soft_heur"].append(m_soft)
        pg_store["soft_heur"].append(pg_soft)

    os.makedirs(args.ckpt_dir, exist_ok=True)
    best_jepa_score = -1e18
    best_jepa_meta: Optional[Dict[str, object]] = None
    best_jepa_state: Optional[Dict[str, torch.Tensor]] = None

    for seed in seeds:
        oof_preds = {
            m: {
                k: np.zeros(ds1.num_cands, dtype=np.float32)
                for k in ("score_d1", "score_d12", "rank_d1_only", "rank_d12_only", "feas_score", "nonneg_score", "pos_score")
            }
            for m in ("hgb_raw", "hgb_inv", "value_only", "jev_jepa")
        }

        for f_idx, (tr_g, va_g, fold_desc) in enumerate(active_folds):
            t_fold = time.time()

            for hgb_name, x1_h, x3_h in (("hgb_raw", x1_hgb_raw, x3_hgb_raw), ("hgb_inv", x1_hgb_inv, x3_hgb_inv)):
                hp1, hp3 = fit_hgb_and_predict_pair(ds1, x1_h, tr_g, x1_h, x3_h, seed=seed * 100 + f_idx)
                for g in va_g:
                    s, e = int(ds1.cand_start[g]), int(ds1.cand_end[g])
                    for k in ("score_d1", "score_d12", "feas_score", "nonneg_score", "pos_score"):
                        oof_preds[hgb_name][k][s:e] = hp1[k][s:e]
                mh3, pgh3 = evaluate_predictions(
                    ds3, inst3_all_groups, hp3["score_d1"], hp3["score_d12"], hp3["feas_score"], hp3["nonneg_score"], hp3["pos_score"]
                )
                inst3_model_summaries[hgb_name].append(mh3)
                inst3_per_group_maps[hgb_name].append(pgh3)

            for m_name, jw, vw in (("value_only", 0.0, 0.0), ("jev_jepa", args.jepa_w, args.vicreg_w)):
                t_m = time.time()
                net = train_neural_model_v2(
                    packed1,
                    tr_g,
                    jepa_w=jw,
                    vicreg_w=vw,
                    epochs=epochs,
                    batch_size=args.batch_size,
                    lr=args.lr,
                    weight_decay=args.weight_decay,
                    jitter_std=args.jitter_std,
                    seed=seed * 100 + f_idx,
                    device=device,
                )
                p1, d1_diag = predict_neural_dataset_v2(net, ds1, packed1, va_g, device=device, compute_latent_diag=True)
                p3, d3_diag = predict_neural_dataset_v2(net, ds3, packed3, inst3_all_groups, device=device, compute_latent_diag=True)

                for g in va_g:
                    s, e = int(ds1.cand_start[g]), int(ds1.cand_end[g])
                    for k in oof_preds[m_name]:
                        oof_preds[m_name][k][s:e] = p1[k][s:e]

                latent_diags[m_name]["inst1"].append(d1_diag)
                latent_diags[m_name]["inst3"].append(d3_diag)

                m_3, pg_3 = evaluate_predictions(
                    ds3, inst3_all_groups, p3["score_d1"], p3["score_d12"], p3["feas_score"], p3["nonneg_score"], p3["pos_score"]
                )
                m_3_ro, _ = evaluate_predictions(
                    ds3, inst3_all_groups, p3["rank_d1_only"], p3["rank_d12_only"], p3["feas_score"], p3["nonneg_score"], p3["pos_score"]
                )
                inst3_model_summaries[m_name].append(m_3)
                inst3_per_group_maps[m_name].append(pg_3)
                scoring_diag[m_name]["inst3_combined"].append(m_3)
                scoring_diag[m_name]["inst3_rank_only"].append(m_3_ro)

                if m_name == "jev_jepa" and not args.smoke:
                    if seed == seeds[0]:
                        torch.save(
                            {
                                "state_dict": {k: v.cpu() for k, v in net.state_dict().items()},
                                "fold": f_idx,
                                "seed": seed,
                                "fold_desc": fold_desc,
                                "inst3_acc_gain_d1@3": m_3["acc_gain_d1@3"],
                            },
                            os.path.join(args.ckpt_dir, f"jev_jepa_v2_fold{f_idx}_seed{seed}.pt"),
                        )
                    m_va_fold, _ = evaluate_predictions(
                        ds1, va_g, p1["score_d1"], p1["score_d12"], p1["feas_score"], p1["nonneg_score"], p1["pos_score"]
                    )
                    if m_va_fold["acc_gain_d1@3"] > best_jepa_score:
                        best_jepa_score = m_va_fold["acc_gain_d1@3"]
                        best_jepa_meta = {
                            "fold": f_idx,
                            "seed": seed,
                            "fold_desc": fold_desc,
                            "fold_acc_gain_d1@3": m_va_fold["acc_gain_d1@3"],
                            "inst3_acc_gain_d1@3": m_3["acc_gain_d1@3"],
                        }
                        best_jepa_state = {k: v.cpu() for k, v in net.state_dict().items()}

                print(
                    f"  [seed={seed} fold={f_idx} {fold_desc}] {m_name:10s} ({time.time() - t_m:.1f}s) | "
                    f"z_min={d1_diag['z_s_dim_std_min']:.3f} R2={d1_diag['jepa_delta_r2']:+.3f} "
                    f"s3_R2={d3_diag['jepa_delta_r2']:+.3f} slotB={d1_diag['rel_bias_slot_mean_abs']:.2f} | "
                    f"s3 AccG@3={m_3['acc_gain_d1@3']:.1f} (ro={m_3_ro['acc_gain_d1@3']:.1f}) Reg={m_3['feas_d1_regret']:.0f}"
                )

            print(f"[seed={seed} fold={f_idx}] finished in {time.time() - t_fold:.1f}s")

        for m_name in ("hgb_raw", "hgb_inv", "value_only", "jev_jepa"):
            p = oof_preds[m_name]
            m_oof, pg_oof = evaluate_predictions(
                ds1, inst1_eval_groups, p["score_d1"], p["score_d12"], p["feas_score"], p["nonneg_score"], p["pos_score"]
            )
            inst1_seed_summaries[m_name].append(m_oof)
            inst1_per_group_maps[m_name].append(pg_oof)
            if m_name in ("value_only", "jev_jepa"):
                m_oof_ro, _ = evaluate_predictions(
                    ds1, inst1_eval_groups, p["rank_d1_only"], p["rank_d12_only"], p["feas_score"], p["nonneg_score"], p["pos_score"]
                )
                scoring_diag[m_name]["inst1_combined"].append(m_oof)
                scoring_diag[m_name]["inst1_rank_only"].append(m_oof_ro)

    if best_jepa_state is not None and not args.smoke:
        torch.save(
            {"state_dict": best_jepa_state, "meta": best_jepa_meta},
            os.path.join(args.ckpt_dir, "jev_jepa_v2_best.pt"),
        )

    inst1_agg = {m: aggregate_seed_dicts(inst1_seed_summaries[m]) for m in methods_order}
    inst3_agg = {m: aggregate_seed_dicts(inst3_model_summaries[m]) for m in methods_order}

    print_summary_table(f"inst1 OOF Results ({args.split_mode} split, {len(inst1_eval_groups)} full groups)", inst1_agg)
    print_summary_table(f"inst2-s3 Zero-Shot Transfer ({len(inst3_all_groups)} full groups)", inst3_agg)

    print("\n=== Policy Scoring Diagnostic (combined vs rank_d1_only) ===")
    for m_name in ("value_only", "jev_jepa"):
        for sp_key in ("inst1_combined", "inst1_rank_only", "inst3_combined", "inst3_rank_only"):
            ag = aggregate_seed_dicts(scoring_diag[m_name][sp_key])
            print(
                f"  {m_name:10s} {sp_key:16s} | AccG@3={format_ms(ag, 'acc_gain_d1@3', '.1f')} "
                f"({ag['acc_gain_d1@3_pct_oracle']['mean']:.1f}%) | PosHit@1/3={ag['pos_hit_d1@1']['mean']:.3f}/{ag['pos_hit_d1@3']['mean']:.3f} | "
                f"fD1 Top1={ag['feas_d1_top1']['mean']:.3f} | Regret={format_ms(ag, 'feas_d1_regret', '.1f')}"
            )

    latent_agg = {
        m_name: {
            split: aggregate_seed_dicts(latent_diags[m_name][split])
            for split in ("inst1", "inst3")
        }
        for m_name in ("value_only", "jev_jepa")
    }
    print("\n=== Anti-Collapse, JEPA Transition Physics & Learned Relational Biases ===")
    for m_name in ("value_only", "jev_jepa"):
        for split in ("inst1", "inst3"):
            la = latent_agg[m_name][split]
            print(
                f"  {m_name:10s} [{split:5s}] | "
                f"z_s std(min/mean)=({la['z_s_dim_std_min']['mean']:.3f}/{la['z_s_dim_std_mean']['mean']:.3f}) | "
                f"|corr|={la['z_s_mean_abs_offdiag_corr']['mean']:.3f} | "
                f"cos_next={la['jepa_cos_next']['mean']:+.3f} (rand {la['jepa_cos_random_pair']['mean']:+.3f}) | "
                f"cos_dz={la['jepa_cos_delta']['mean']:+.3f} | delta_R2={la['jepa_delta_r2']['mean']:+.3f} | "
                f"rel|day/slot|=({la['rel_bias_day_mean_abs']['mean']:.2f}/{la['rel_bias_slot_mean_abs']['mean']:.2f})"
            )

    avg_pg1 = {m: average_per_group_maps(inst1_per_group_maps[m]) for m in methods_order}
    avg_pg3 = {m: average_per_group_maps(inst3_per_group_maps[m]) for m in methods_order}

    sig_tests: Dict[str, Dict[str, Dict[str, float]]] = {"inst1": {}, "inst2-s3": {}}
    print("\n=== Paired Statistical Tests (jev_jepa vs baselines, seed-averaged per-group) ===")
    for split_name, ds_cur, pg_cur in (("inst1", ds1, avg_pg1), ("inst2-s3", ds3, avg_pg3)):
        for baseline in ("stage1_heur", "soft_heur", "hgb_raw", "hgb_inv", "value_only"):
            res_ag = paired_tests_report(ds_cur, pg_cur["jev_jepa"], pg_cur[baseline], "acc_gain_d1@3", True)
            res_reg = paired_tests_report(ds_cur, pg_cur["jev_jepa"], pg_cur[baseline], "feas_d1_regret", False)
            sig_tests[split_name][f"vs_{baseline}_acc_gain@3"] = res_ag
            sig_tests[split_name][f"vs_{baseline}_regret_d1"] = res_reg
            print(
                f"  {split_name:8s} vs {baseline:10s} | "
                f"AccG@3 diff={res_ag['mean_diff_A_better']:+.1f} (p={res_ag['group_t_p']:.2e}, W_p={res_ag['group_wilcoxon_p']:.2e}, wins={int(res_ag['run_wins'])}/{int(res_ag['n_runs'])}) | "
                f"Regret reduction={res_reg['mean_diff_A_better']:+.1f} (p={res_reg['group_t_p']:.2e}, W_p={res_reg['group_wilcoxon_p']:.2e}, wins={int(res_reg['run_wins'])}/{int(res_reg['n_runs'])})"
            )

    report = {
        "config": {
            "split_mode": args.split_mode,
            "smoke": args.smoke,
            "device": str(device),
            "epochs": epochs,
            "batch_size": args.batch_size,
            "lr": args.lr,
            "weight_decay": args.weight_decay,
            "jitter_std": args.jitter_std,
            "seeds": seeds,
            "n_folds_run": n_folds_to_run,
            "jepa_w": args.jepa_w,
            "vicreg_w": args.vicreg_w,
            "wall_sec": round(time.time() - t0, 2),
        },
        "inst1_oof": inst1_agg,
        "inst2_s3_zeroshot": inst3_agg,
        "scoring_diagnostic": {
            m: {k: aggregate_seed_dicts(v) for k, v in d.items()}
            for m, d in scoring_diag.items()
        },
        "latent_diagnostics": latent_agg,
        "paired_tests": sig_tests,
        "best_checkpoint": best_jepa_meta,
    }
    os.makedirs(os.path.dirname(args.out_report), exist_ok=True)
    with open(args.out_report, "w", encoding="utf-8") as fh:
        json.dump(report, fh, indent=2)
    print(f"\nReport saved to {args.out_report} (total wall={time.time() - t0:.1f}s)")


if __name__ == "__main__":
    main()
