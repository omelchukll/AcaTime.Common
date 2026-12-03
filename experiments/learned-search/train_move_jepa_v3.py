#!/usr/bin/env python3
"""Milestone 2B: Multi-Instance Cost- & Cross-Series-Calibrated Jev-JEPA v3 Trainer."""

from __future__ import annotations

import argparse
import copy
import glob
import json
import math
import os
import random
import time
from dataclasses import dataclass
from typing import Any, Dict, List, Optional, Sequence, Tuple

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F
from scipy.stats import rankdata, spearmanr

import train_move_jepa_v2 as m2


MAX_NODES = m2.MAX_NODES
NODE_FEAT_DIM = m2.NODE_FEAT_DIM
RAW_ACTION_DIM = m2.RAW_ACTION_DIM
INV_ACTION_DIM = m2.INV_ACTION_DIM
CONTEXT_FEAT_DIM = m2.CONTEXT_FEAT_DIM
NODE_ASINH_COLS = m2.NODE_ASINH_COLS
ACTION_ASINH_COLS = m2.ACTION_ASINH_COLS
NODE_JITTER_COLS = m2.NODE_JITTER_COLS
ACT_JITTER_COLS = m2.ACT_JITTER_COLS


def blocker_cost_proxy_np(tier: int, blockers: int) -> float:
    if blockers <= 0:
        return 0.0
    if tier == 0:
        return 0.25
    if tier == 2:
        return 1.0
    return 1.5 + 0.5 * max(0, blockers - 2)


@dataclass
class MoveDatasetV3:
    name: str
    instance_ids: np.ndarray  # [G] str
    run_ids: np.ndarray  # [G] str
    unique_runs: List[str]
    target_source: np.ndarray  # [G] str
    target_series_key: np.ndarray  # [G] str
    node_mask: np.ndarray  # [G, 16] bool
    context: np.ndarray  # [G, 3] float32
    base_score: np.ndarray  # [G] float32
    delta_scale: np.ndarray  # [G] float32
    inst_code: np.ndarray  # [G] int64
    group_heat_scale: np.ndarray  # [G] float32
    cand_start: np.ndarray  # [G] int64
    cand_end: np.ndarray  # [G] int64
    cand_group_idx: np.ndarray  # [C] int64
    pre_nodes_raw_asinh: np.ndarray  # [G, 16, 20] float32
    actions_raw: np.ndarray  # [C, 22] float32
    actions_raw_asinh: np.ndarray  # [C, 22] float32
    pre_nodes_inv: np.ndarray  # [G, 16, 20] float32
    actions_inv: np.ndarray  # [C, 25] float32
    post_nodes_inv: np.ndarray  # [C_feas, 16, 20] float32
    pre_same_day: np.ndarray  # [G, 16, 16] float32
    post_same_day: np.ndarray  # [C_feas, 16, 16] float32
    match_day: np.ndarray  # [C, 16] float32
    match_slot: np.ndarray  # [C, 16] float32
    heuristic_tier: np.ndarray  # [C] int32
    blocker_count: np.ndarray  # [C] int32
    feasible: np.ndarray  # [C] bool
    delta_1: np.ndarray  # [C] float32
    delta_2: np.ndarray  # [C] float32
    cost_target: np.ndarray  # [C] float32
    has_logged_cost: np.ndarray  # [C] bool
    feas_post_idx: np.ndarray  # [C] int64

    @property
    def num_groups(self) -> int:
        return int(len(self.base_score))

    @property
    def num_cands(self) -> int:
        return int(len(self.feasible))


def expand_globs(patterns: Sequence[str], base_dir: Optional[str] = None) -> List[str]:
    files: List[str] = []
    seen = set()
    for pat in patterns:
        full_pat = pat if (base_dir is None or os.path.isabs(pat)) else os.path.join(base_dir, pat)
        matched = sorted(glob.glob(full_pat))
        if not matched and os.path.isfile(full_pat):
            matched = [full_pat]
        for p in matched:
            ap = os.path.abspath(p)
            if ap not in seen:
                seen.add(ap)
                files.append(ap)
    return files


def load_multi_dataset_v3(
    globs_list: Sequence[str],
    name: str,
    base_dir: Optional[str] = None,
    max_groups: int = 0,
    keep_raw_records: bool = False,
) -> Tuple[MoveDatasetV3, Optional[List[Dict[str, Any]]]]:
    files = expand_globs(globs_list, base_dir=base_dir)
    if not files:
        raise FileNotFoundError(f"{name}: no files matched patterns {globs_list}")

    groups_raw: List[Dict[str, Any]] = []
    total_cands = 0
    total_feas = 0

    stop = False
    for path in files:
        with open(path, "r", encoding="utf-8") as fh:
            for line_no, line in enumerate(fh, 1):
                if not line.strip():
                    continue
                rec = json.loads(line)
                schema = rec.get("schema_version")
                if schema not in ("move-jepa-v1", "move-jepa-v3"):
                    raise ValueError(f"{path}:{line_no}: unsupported schema_version={schema}")
                pre = rec["pre_nodes"]
                ctx = rec["context"]
                cands = rec["candidates"]
                if not (1 <= len(pre) <= MAX_NODES):
                    raise ValueError(f"{path}:{line_no}: invalid pre_nodes len {len(pre)}")
                if len(ctx) != CONTEXT_FEAT_DIM:
                    raise ValueError(f"{path}:{line_no}: invalid context dim {len(ctx)}")
                for row in pre:
                    if len(row) != NODE_FEAT_DIM:
                        raise ValueError(f"{path}:{line_no}: invalid pre_nodes dim {len(row)}")
                for c in cands:
                    if len(c["action"]) != RAW_ACTION_DIM:
                        raise ValueError(f"{path}:{line_no}: invalid action dim {len(c['action'])}")
                    if c["feasible"]:
                        post = c.get("post_nodes")
                        if post is None or len(post) != len(pre):
                            raise ValueError(f"{path}:{line_no}: feasible move missing/mismatched post_nodes")
                        total_feas += 1
                    total_cands += 1
                groups_raw.append(rec)
                if max_groups > 0 and len(groups_raw) >= max_groups:
                    stop = True
                    break
        if stop:
            break

    if not groups_raw:
        raise ValueError(f"{name}: loaded 0 groups from {files}")

    num_g = len(groups_raw)
    pre_nodes_raw = np.zeros((num_g, MAX_NODES, NODE_FEAT_DIM), dtype=np.float32)
    node_mask = np.zeros((num_g, MAX_NODES), dtype=bool)
    context = np.zeros((num_g, CONTEXT_FEAT_DIM), dtype=np.float32)
    base_score = np.zeros(num_g, dtype=np.float32)
    instance_ids = np.empty(num_g, dtype=object)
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
    cost_target = np.zeros(total_cands, dtype=np.float32)
    has_logged_cost = np.zeros(total_cands, dtype=bool)
    feas_post_idx = np.full(total_cands, -1, dtype=np.int64)
    post_nodes_raw = np.zeros((total_feas, MAX_NODES, NODE_FEAT_DIM), dtype=np.float32)

    c_ptr = 0
    f_ptr = 0
    for g_idx, rec in enumerate(groups_raw):
        inst_id = str(rec.get("instance_id", "unknown"))
        instance_ids[g_idx] = inst_id
        run_ids[g_idx] = str(rec["run_id"])
        target_source[g_idx] = str(rec["target_source"])
        # Namespace series key by instance_id so distinct universities never collide
        target_series_key[g_idx] = f"{inst_id}::{rec['target_series_key']}"
        base_score[g_idx] = float(rec["base_score"])
        context[g_idx] = np.asarray(rec["context"], dtype=np.float32)
        m = len(rec["pre_nodes"])
        pre_nodes_raw[g_idx, :m] = np.asarray(rec["pre_nodes"], dtype=np.float32)
        node_mask[g_idx, :m] = True

        cand_start[g_idx] = c_ptr
        for c in rec["candidates"]:
            cand_group_idx[c_ptr] = g_idx
            actions_raw[c_ptr] = np.asarray(c["action"], dtype=np.float32)
            tier = int(c["heuristic_tier"])
            blockers = int(c["blocker_count"])
            heuristic_tier[c_ptr] = tier
            blocker_count[c_ptr] = blockers
            is_f = bool(c["feasible"])
            feasible[c_ptr] = is_f
            delta_1[c_ptr] = float(c["delta_1"])
            delta_2[c_ptr] = float(c["delta_2"])

            if "rb_nodes" in c or "rb_calls" in c:
                rb_n = max(0.0, float(c.get("rb_nodes", 0)))
                rb_c = max(0.0, float(c.get("rb_calls", 0)))
                cost_target[c_ptr] = float(np.log1p(rb_n + 0.01 * rb_c))
                has_logged_cost[c_ptr] = True
            else:
                cost_target[c_ptr] = blocker_cost_proxy_np(tier, blockers)
                has_logged_cost[c_ptr] = False

            if is_f:
                post_nodes_raw[f_ptr, :m] = np.asarray(c["post_nodes"], dtype=np.float32)
                feas_post_idx[c_ptr] = f_ptr
                f_ptr += 1
            c_ptr += 1
        cand_end[g_idx] = c_ptr

    # Exact Stage 3b S_6 day invariance & pre-move per-group S_g scaling
    pre_dow = pre_nodes_raw[:, :, 5]
    pre_pair = pre_nodes_raw[:, :, 6]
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
    c_mask_m = node_mask[cand_group_idx]
    match_day = ((np.abs(act_dow[:, None] - pre_dow[cand_group_idx]) < 1e-3) & c_mask_m).astype(np.float32)
    match_slot = ((match_day > 0.5) & (np.abs(act_pair[:, None] - pre_pair[cand_group_idx]) < 1e-3)).astype(np.float32)

    pre_nodes_raw_asinh = pre_nodes_raw.copy()
    pre_nodes_raw_asinh[:, :, NODE_ASINH_COLS] = np.arcsinh(pre_nodes_raw_asinh[:, :, NODE_ASINH_COLS])
    pre_nodes_raw_asinh[~node_mask] = 0.0

    actions_raw_asinh = actions_raw.copy()
    actions_raw_asinh[:, ACTION_ASINH_COLS] = np.arcsinh(actions_raw_asinh[:, ACTION_ASINH_COLS])

    post_nodes_asinh = post_nodes_raw.copy()
    post_nodes_asinh[:, :, NODE_ASINH_COLS] = np.arcsinh(post_nodes_asinh[:, :, NODE_ASINH_COLS])
    post_nodes_asinh[~post_mask] = 0.0

    group_heat_scale = np.zeros(num_g, dtype=np.float32)
    for g in range(num_g):
        s, e = int(cand_start[g]), int(cand_end[g])
        pre_h = np.abs(pre_nodes_raw_asinh[g, node_mask[g]][:, NODE_ASINH_COLS])
        pre_max = float(pre_h.max()) if pre_h.size > 0 else 0.0
        act_h = np.abs(actions_raw_asinh[s:e][:, ACTION_ASINH_COLS])
        act_max = float(act_h.max()) if act_h.size > 0 else 0.0
        group_heat_scale[g] = max(pre_max, act_max, 0.5)

    pre_nodes_inv = pre_nodes_raw_asinh.copy()
    pre_nodes_inv[:, :, 5] = 0.0
    pre_nodes_inv[:, :, NODE_ASINH_COLS] /= group_heat_scale[:, None, None]
    pre_nodes_inv[~node_mask] = 0.0

    post_nodes_inv = post_nodes_asinh.copy()
    post_nodes_inv[:, :, 5] = 0.0
    post_nodes_inv[:, :, NODE_ASINH_COLS] /= group_heat_scale[feas_g_idx][:, None, None]
    post_nodes_inv[~post_mask] = 0.0

    act_norm_22 = actions_raw_asinh.copy()
    act_norm_22[:, 0] = 0.0
    act_norm_22[:, ACTION_ASINH_COLS] /= group_heat_scale[cand_group_idx][:, None]

    diff_g_cell = (act_norm_22[:, 17] - pre_nodes_inv[cand_group_idx, 0, 18])[:, None]
    diff_t_cell = (act_norm_22[:, 16] - pre_nodes_inv[cand_group_idx, 0, 16])[:, None]
    diff_g_load = (act_norm_22[:, 11] - act_norm_22[:, 18])[:, None]
    actions_inv = np.concatenate([act_norm_22, diff_g_cell, diff_t_cell, diff_g_load], axis=1).astype(np.float32)

    unique_insts = sorted(set(instance_ids.tolist()))
    inst_to_code = {iid: idx for idx, iid in enumerate(unique_insts)}
    inst_code = np.array([inst_to_code[str(iid)] for iid in instance_ids], dtype=np.int64)

    delta_scale = np.ones(num_g, dtype=np.float32)
    for iid in unique_insts:
        g_indices = np.where(instance_ids == iid)[0]
        nz_vals: List[float] = []
        for g in g_indices:
            s, e = int(cand_start[g]), int(cand_end[g])
            mask_nz = feasible[s:e] & (delta_1[s:e] != 0.0)
            if bool(mask_nz.any()):
                nz_vals.extend(np.abs(delta_1[s:e][mask_nz]).tolist())
        if nz_vals:
            nz = np.asarray(nz_vals, dtype=np.float64)
            cutoff = float(np.percentile(nz, 85))
            trimmed = nz[nz <= cutoff]
            inst_scale = max(1.0, float(np.median(trimmed))) if trimmed.size > 0 else max(1.0, float(np.median(nz)))
        else:
            inst_scale = 1.0
        delta_scale[g_indices] = float(inst_scale)
        print(f"[{name}] instance_id={iid} groups={len(g_indices)} inst_scale={inst_scale:.1f}")

    ds = MoveDatasetV3(
        name=name,
        instance_ids=instance_ids,
        run_ids=run_ids,
        unique_runs=sorted(set(run_ids.tolist())),
        target_source=target_source,
        target_series_key=target_series_key,
        node_mask=node_mask,
        context=context,
        base_score=base_score,
        delta_scale=delta_scale,
        inst_code=inst_code,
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
        cost_target=cost_target,
        has_logged_cost=has_logged_cost,
        feas_post_idx=feas_post_idx,
    )
    return ds, (groups_raw if keep_raw_records else None)


class MoveJevJepaNetV3(nn.Module):
    """7-head Relational Move-Jev-JEPA (adds head 6: pred_log_cost)."""

    def __init__(self, d_model: int = 48, n_heads: int = 4, d_ff: int = 96, dropout: float = 0.15) -> None:
        super().__init__()
        self.d_model = d_model
        self.encoder = m2.ContextEncoderV2(NODE_FEAT_DIM, d_model, n_heads, d_ff, n_layers=2, dropout=dropout)
        self.predictor = m2.ActionCrossAttentionPredictorV2(d_model, n_heads, INV_ACTION_DIM, dropout=dropout)
        self.value_fc1 = nn.Linear(4 * d_model, 64)
        self.value_drop = nn.Dropout(dropout)
        self.value_fc2 = nn.Linear(64, 64)
        self.value_out = nn.Linear(64, 7)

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


@dataclass
class PackedGroupTensorsV3:
    base: m2.PackedGroupTensorsV2
    delta_scale: torch.Tensor  # [G]
    inst_code: torch.Tensor  # [G]
    group_heat_scale: torch.Tensor  # [G]
    cost_target: torch.Tensor  # [G, K_max]


def pack_dataset_tensors_v3(ds: MoveDatasetV3, device: torch.device) -> PackedGroupTensorsV3:
    base = m2.pack_dataset_tensors_v2(ds, device)  # type: ignore[arg-type]
    num_g = ds.num_groups
    k_max = int((ds.cand_end - ds.cand_start).max())
    cost_np = np.zeros((num_g, k_max), dtype=np.float32)
    for g in range(num_g):
        s, e = int(ds.cand_start[g]), int(ds.cand_end[g])
        cost_np[g, : e - s] = ds.cost_target[s:e]
    return PackedGroupTensorsV3(
        base=base,
        delta_scale=torch.from_numpy(ds.delta_scale).to(device),
        inst_code=torch.from_numpy(ds.inst_code).to(device=device, dtype=torch.long),
        group_heat_scale=torch.from_numpy(ds.group_heat_scale).to(device),
        cost_target=torch.from_numpy(cost_np).to(device),
    )


def pairwise_ranking_loss_v3(
    scores: torch.Tensor,
    y: torch.Tensor,
    feas: torch.Tensor,
    cand_mask: torch.Tensor,
    delta_scale: torch.Tensor,
    strict_pos: bool = False,
) -> torch.Tensor:
    b_scale = (0.5 * delta_scale).clamp(min=1.0).view(-1, 1, 1)
    y_i = y.unsqueeze(2)
    y_j = y.unsqueeze(1)
    feas_i = feas.unsqueeze(2)
    feas_j = feas.unsqueeze(1)
    mask_j = cand_mask.unsqueeze(1)

    both_feas = feas_i & feas_j & (y_i > y_j)
    gap_w = torch.clamp(torch.asinh((y_i - y_j) / b_scale), min=0.1, max=3.0)
    if strict_pos:
        pos_boost_both = torch.where(y_i > 0.0, 5.0, torch.where(y_i == 0.0, 0.2, 0.5))
        w_infeas = torch.where(y_i > 0.0, 4.0, torch.where(y_i == 0.0, 0.1, 0.3))
    else:
        pos_boost_both = torch.where(y_i > 0.0, 3.0, torch.where(y_i >= 0.0, 2.0, 1.0))
        w_infeas = torch.where(y_i > 0.0, 3.0, torch.where(y_i >= 0.0, 2.0, 0.5))
    w_both = gap_w * pos_boost_both

    feas_vs_infeas = feas_i & (~feas_j) & mask_j

    w = torch.where(both_feas, w_both, torch.where(feas_vs_infeas, w_infeas, 0.0))
    diff = scores.unsqueeze(2) - scores.unsqueeze(1)
    total_w = w.sum()
    if float(total_w.detach()) <= 0.0:
        return scores.sum() * 0.0
    return (w * F.softplus(-diff)).sum() / total_w.clamp(min=1e-6)


def _cross_group_roll_loss(
    scores: torch.Tensor,
    util: torch.Tensor,
    valid: torch.Tensor,
    inst_code: torch.Tensor,
    min_gap: float,
    high_mask: Optional[torch.Tensor] = None,
    mid_mask: Optional[torch.Tensor] = None,
    high_w: float = 1.0,
    mid_w: float = 1.0,
    low_w: float = 1.0,
    high_cap: float = 3.0,
    low_cap: float = 1.5,
) -> torch.Tensor:
    b_size = int(scores.shape[0])
    if b_size < 2:
        return scores.sum() * 0.0

    s_a = scores.unsqueeze(2)
    u_a = util.unsqueeze(2)
    m_a = valid.unsqueeze(2)

    loss_num = scores.sum() * 0.0
    loss_den = scores.sum() * 0.0
    for sh in (-1, -2, -3, -4):
        if abs(sh) >= b_size:
            continue
        same_inst = (inst_code == torch.roll(inst_code, shifts=sh, dims=0)).view(-1, 1, 1)
        s_b = torch.roll(scores, shifts=sh, dims=0).unsqueeze(1)
        u_b = torch.roll(util, shifts=sh, dims=0).unsqueeze(1)
        m_b = torch.roll(valid, shifts=sh, dims=0).unsqueeze(1)

        gap = (u_a - u_b).abs()
        pair_mask = same_inst & m_a & m_b & (gap >= min_gap)
        if not bool(pair_mask.any()):
            continue
        signed_diff = torch.where(u_a > u_b, s_a - s_b, s_b - s_a)

        if high_mask is not None:
            has_high = high_mask.unsqueeze(2) | torch.roll(high_mask, shifts=sh, dims=0).unsqueeze(1)
            raw_w = torch.where(has_high, high_w * gap.clamp(max=high_cap), low_w * gap.clamp(max=low_cap))
            if mid_mask is not None:
                has_mid = mid_mask.unsqueeze(2) | torch.roll(mid_mask, shifts=sh, dims=0).unsqueeze(1)
                raw_w = torch.where(
                    has_high,
                    raw_w,
                    torch.where(has_mid, mid_w * gap.clamp(max=high_cap), low_w * gap.clamp(max=low_cap)),
                )
        else:
            raw_w = gap.clamp(max=high_cap)

        w = torch.where(pair_mask, raw_w, 0.0)
        loss_num = loss_num + (w * F.softplus(-signed_diff)).sum()
        loss_den = loss_den + w.sum()

    if float(loss_den.detach()) <= 0.0:
        return scores.sum() * 0.0
    return loss_num / loss_den.clamp(min=1e-6)


def cross_group_pairwise_loss(
    pred_d1_norm: torch.Tensor,
    nonneg_logit: torch.Tensor,
    feas_logit: torch.Tensor,
    group_heat_scale: torch.Tensor,
    d1: torch.Tensor,
    feas: torch.Tensor,
    delta_scale: torch.Tensor,
    inst_code: torch.Tensor,
    cand_mask: torch.Tensor,
    strict_pos: bool = False,
) -> torch.Tensor:
    """Calibrates shift-sensitive cross-series score across pairs of distinct same-instance series."""
    if int(pred_d1_norm.shape[0]) < 2:
        return pred_d1_norm.sum() * 0.0

    p_feas = torch.sigmoid(feas_logit.clamp(-20.0, 20.0))
    log_p_feas = torch.log(p_feas.clamp(min=1e-4))
    heat_term = 0.25 * torch.log1p(group_heat_scale.clamp(min=0.0)).unsqueeze(1)
    scale_v = delta_scale.clamp(min=1.0).unsqueeze(1)

    if strict_pos:
        s_xg = pred_d1_norm + 1.0 * nonneg_logit + 1.0 * log_p_feas + heat_term
        is_pos = feas & (d1 > 0.0)
        is_cliff = (~feas) | (d1 < -10.0 * scale_v)
        util = torch.where(
            is_pos,
            1.0 + torch.asinh(d1.clamp(min=0.0) / scale_v),
            torch.where(is_cliff, torch.full_like(d1, -0.5), torch.zeros_like(d1)),
        )
        return _cross_group_roll_loss(
            s_xg,
            util,
            cand_mask,
            inst_code,
            min_gap=0.4,
            high_mask=(util > 0.5),
            high_w=6.0,
            low_w=0.2,
            high_cap=3.0,
            low_cap=1.5,
        )

    s_xg = pred_d1_norm + 0.5 * nonneg_logit + 2.0 * log_p_feas + heat_term
    tgt = torch.asinh(d1 / scale_v)
    valid = feas & cand_mask
    return _cross_group_roll_loss(
        s_xg,
        tgt,
        valid,
        inst_code,
        min_gap=0.15,
        high_cap=3.0,
    )


def compute_tunnel_score_torch(
    rank_d12: torch.Tensor,
    pred_d1_norm: torch.Tensor,
    pred_d2_norm: torch.Tensor,
    feas_logit: torch.Tensor,
    cand_mask: torch.Tensor,
    strict_pos: bool = False,
) -> torch.Tensor:
    """Computes the exact C# MoveJevJepaModel.ComputeTunnelScore formula for differentiable training."""
    cnt = cand_mask.sum(dim=1, keepdim=True).clamp(min=1).to(rank_d12.dtype)
    mean_r12 = (rank_d12 * cand_mask.to(rank_d12.dtype)).sum(dim=1, keepdim=True) / cnt
    p_feas = torch.sigmoid(feas_logit.clamp(-20.0, 20.0))
    log_p_feas = torch.log(p_feas.clamp(min=1e-4))
    w_lpf = 1.0 if strict_pos else 2.0
    return (
        0.5 * (rank_d12 - mean_r12)
        + 1.0 * (pred_d1_norm + pred_d2_norm)
        + w_lpf * log_p_feas
        - 0.5 * F.relu(-pred_d1_norm)
    )


def tunnel_cross_group_loss(
    s_tun: torch.Tensor,
    d1: torch.Tensor,
    d2: torch.Tensor,
    feas: torch.Tensor,
    delta_scale: torch.Tensor,
    inst_code: torch.Tensor,
    cand_mask: torch.Tensor,
) -> torch.Tensor:
    """Calibrates cross-series tunnel score so genuine barrier escapes outrank dead-ends and cliffs."""
    net = d1 + d2
    scale_v = delta_scale.clamp(min=1.0).unsqueeze(1)
    is_true_tunnel = feas & (d1 <= 0.0) & (net > 0.0)
    is_pos_net = feas & (net > 0.0)
    is_cliff = (~feas) | (net < -5.0 * scale_v)
    util_tun = torch.where(
        is_true_tunnel,
        1.5 + torch.asinh(net.clamp(min=0.0) / scale_v),
        torch.where(
            is_pos_net,
            1.0 + torch.asinh(net.clamp(min=0.0) / scale_v),
            torch.where(is_cliff, torch.full_like(net, -0.5), torch.zeros_like(net)),
        ),
    )
    return _cross_group_roll_loss(
        s_tun,
        util_tun,
        cand_mask,
        inst_code,
        min_gap=0.4,
        high_mask=is_true_tunnel,
        mid_mask=is_pos_net,
        high_w=6.0,
        mid_w=2.5,
        low_w=0.2,
        high_cap=3.0,
        low_cap=1.5,
    )


def train_model_v3(
    packed: PackedGroupTensorsV3,
    train_groups: np.ndarray,
    jepa_w: float,
    vicreg_w: float,
    lambda_xg: float,
    lambda_cost: float,
    epochs: int,
    batch_size: int,
    lr: float,
    weight_decay: float,
    jitter_std: float,
    seed: int,
    device: torch.device,
    strict_pos: bool = False,
    tunnel_focus: bool = False,
) -> MoveJevJepaNetV3:
    random.seed(seed)
    np.random.seed(seed)
    torch.manual_seed(seed)

    model = MoveJevJepaNetV3().to(device)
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

    b_tns = packed.base
    global_step = 0
    tau_start, tau_end = 0.985, 0.996

    for _epoch in range(epochs):
        model.train()
        model.target_encoder.eval()
        perm = rng.permutation(train_groups)
        for start in range(0, n_train, batch_size):
            batch_g_np = perm[start : start + batch_size]
            batch_g = torch.from_numpy(batch_g_np).to(device=device, dtype=torch.long)

            pre_nodes = b_tns.pre_nodes[batch_g]
            node_mask = b_tns.node_mask[batch_g]
            pre_same_day = b_tns.pre_same_day[batch_g]
            actions = b_tns.actions[batch_g]
            match_day = b_tns.match_day[batch_g]
            match_slot = b_tns.match_slot[batch_g]
            cand_mask = b_tns.cand_mask[batch_g]
            feas = b_tns.feas[batch_g]
            d1 = b_tns.d1[batch_g]
            d2 = b_tns.d2[batch_g]
            base_score = b_tns.base_score[batch_g]
            post_idx_b = b_tns.post_idx[batch_g]
            dscale_b = packed.delta_scale[batch_g]
            inst_b = packed.inst_code[batch_g]
            s_g_batch = packed.group_heat_scale[batch_g]
            cost_tgt = packed.cost_target[batch_g]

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
            pred_log_cost = heads[:, :, 6]

            l_rank_d1 = pairwise_ranking_loss_v3(rank_d1, d1, feas, cand_mask, dscale_b, strict_pos=strict_pos)
            l_rank_d12 = pairwise_ranking_loss_v3(rank_d12, d1 + d2, feas, cand_mask, dscale_b, strict_pos=strict_pos)

            feas_mask_f = feas & cand_mask
            if bool(feas_mask_f.any()):
                scale_v = dscale_b.clamp(min=1.0).unsqueeze(1)
                tgt_d1_norm = torch.asinh(d1 / scale_v)[feas_mask_f]
                tgt_d2_norm = torch.asinh(d2 / scale_v)[feas_mask_f]
                if strict_pos:
                    rw = torch.where(d1[feas_mask_f] > 0.0, 6.0, torch.where(d1[feas_mask_f] == 0.0, 0.2, 1.0))
                    l_reg_d1 = (
                        rw * F.smooth_l1_loss(pred_d1_norm[feas_mask_f], tgt_d1_norm, reduction="none")
                    ).sum() / rw.sum()
                else:
                    l_reg_d1 = F.smooth_l1_loss(pred_d1_norm[feas_mask_f], tgt_d1_norm)
                if tunnel_focus:
                    d1_f = d1[feas_mask_f]
                    d2_f = d2[feas_mask_f]
                    net_f = d1_f + d2_f
                    tgt_net_norm = torch.asinh((d1 + d2) / scale_v)[feas_mask_f]
                    is_tun_f = (d1_f <= 0.0) & (net_f > 0.0)
                    rw_d2 = torch.where(is_tun_f, 8.0, torch.where(d2_f > 0.0, 4.0, torch.where(d2_f == 0.0, 0.25, 1.0)))
                    l_reg_d2 = (
                        rw_d2 * F.smooth_l1_loss(pred_d2_norm[feas_mask_f], tgt_d2_norm, reduction="none")
                    ).sum() / rw_d2.sum().clamp(min=1e-6)
                    rw_net = torch.where(is_tun_f, 6.0, torch.where(net_f > 0.0, 3.0, torch.where(net_f == 0.0, 0.25, 1.0)))
                    l_reg_net = (
                        rw_net
                        * F.smooth_l1_loss(
                            (pred_d1_norm + pred_d2_norm)[feas_mask_f], tgt_net_norm, reduction="none"
                        )
                    ).sum() / rw_net.sum().clamp(min=1e-6)
                else:
                    l_reg_d2 = F.smooth_l1_loss(pred_d2_norm[feas_mask_f], tgt_d2_norm)
                    l_reg_net = pred_d1_norm.sum() * 0.0
            else:
                l_reg_d1 = pred_d1_norm.sum() * 0.0
                l_reg_d2 = pred_d2_norm.sum() * 0.0
                l_reg_net = pred_d1_norm.sum() * 0.0

            l_feas = F.binary_cross_entropy_with_logits(feas_logit[cand_mask], feas[cand_mask].float())
            if strict_pos:
                nonneg_target = (feas & (d1 > 0.0))[cand_mask].float()
                l_nonneg = F.binary_cross_entropy_with_logits(
                    nonneg_logit[cand_mask], nonneg_target, pos_weight=torch.tensor(20.0, device=device)
                )
            else:
                nonneg_target = (feas & (d1 >= 0.0))[cand_mask].float()
                l_nonneg = F.binary_cross_entropy_with_logits(nonneg_logit[cand_mask], nonneg_target)

            l_xg = cross_group_pairwise_loss(
                pred_d1_norm, nonneg_logit, feas_logit, s_g_batch, d1, feas, dscale_b, inst_b, cand_mask,
                strict_pos=strict_pos,
            )
            l_cost = F.smooth_l1_loss(pred_log_cost[cand_mask], cost_tgt[cand_mask])

            l_nonneg_w = 1.0 if strict_pos else 0.5
            l_rank_d12_w = 0.8 if tunnel_focus else 0.5
            l_reg_d2_w = 0.5 if tunnel_focus else 0.25
            loss = (
                1.0 * l_rank_d1
                + l_rank_d12_w * l_rank_d12
                + 0.5 * l_reg_d1
                + l_reg_d2_w * l_reg_d2
                + 0.5 * l_feas
                + l_nonneg_w * l_nonneg
                + lambda_xg * l_xg
                + lambda_cost * l_cost
            )
            if tunnel_focus:
                s_tun = compute_tunnel_score_torch(
                    rank_d12, pred_d1_norm, pred_d2_norm, feas_logit, cand_mask, strict_pos=strict_pos
                )
                l_tun_xg = tunnel_cross_group_loss(s_tun, d1, d2, feas, dscale_b, inst_b, cand_mask)
                barrier_mask = cand_mask & ((~feas) | (d1 <= 0.0))
                if bool(barrier_mask.any()):
                    tun_tgt = (feas & (d1 <= 0.0) & ((d1 + d2) > 0.0))[barrier_mask].float()
                    l_tunnel_det = F.binary_cross_entropy_with_logits(
                        s_tun[barrier_mask], tun_tgt, pos_weight=torch.tensor(16.0, device=device)
                    )
                else:
                    l_tunnel_det = pred_d1_norm.sum() * 0.0
                loss = loss + 0.4 * l_reg_net + lambda_xg * l_tun_xg + 0.5 * l_tunnel_det

            feas_b_idx, feas_k_idx = torch.where(feas_mask_f)
            if jepa_w > 0.0 and len(feas_b_idx) > 0:
                with torch.no_grad():
                    _, z_bar_pre = model.target_encoder(pre_nodes, node_mask, pre_same_day)
                    p_ids = post_idx_b[feas_b_idx, feas_k_idx]
                    post_nodes_feas = b_tns.post_nodes[p_ids]
                    post_mask_feas = node_mask[feas_b_idx]
                    post_sd_feas = b_tns.post_same_day[p_ids]
                    _, z_bar_post = model.target_encoder(post_nodes_feas, post_mask_feas, post_sd_feas)

                z_hat_feas = z_hat_post[feas_b_idx, feas_k_idx]
                delta_z_hat_feas = delta_z_hat[feas_b_idx, feas_k_idx]
                z_bar_pre_feas = z_bar_pre[feas_b_idx]

                l_next_vec = (
                    (F.normalize(z_hat_feas, dim=-1, eps=1e-8) - F.normalize(z_bar_post, dim=-1, eps=1e-8)) ** 2
                ).sum(dim=-1)

                delta_z_bar = z_bar_post - z_bar_pre_feas
                l_delta_cos_vec = (
                    (F.normalize(delta_z_hat_feas, dim=-1, eps=1e-8) - F.normalize(delta_z_bar, dim=-1, eps=1e-8)) ** 2
                ).sum(dim=-1)
                l_delta_vec = l_delta_cos_vec + 0.5 * F.smooth_l1_loss(
                    delta_z_hat_feas, delta_z_bar, reduction="none"
                ).mean(dim=-1)

                if tunnel_focus:
                    d1_fb = d1[feas_b_idx, feas_k_idx]
                    net_fb = d1_fb + d2[feas_b_idx, feas_k_idx]
                    jw_vec = torch.where((d1_fb <= 0.0) & (net_fb > 0.0), 4.0, torch.where(net_fb > 0.0, 2.5, 1.0))
                    l_next = (jw_vec * l_next_vec).sum() / jw_vec.sum().clamp(min=1e-6)
                    l_delta = (jw_vec * l_delta_vec).sum() / jw_vec.sum().clamp(min=1e-6)
                else:
                    l_next = l_next_vec.mean()
                    l_delta = l_delta_vec.mean()
                loss = loss + jepa_w * (0.5 * l_next + 0.5 * l_delta)

            if vicreg_w > 0.0:
                l_vic_z = m2.vicreg_loss(z_s, cov_weight=0.1)
                if len(feas_b_idx) >= 2:
                    dz_feas = delta_z_hat[feas_b_idx, feas_k_idx]
                    l_vic_dz = 0.5 * m2.vicreg_loss(dz_feas, cov_weight=0.1)
                else:
                    l_vic_dz = z_s.sum() * 0.0
                loss = loss + vicreg_w * (l_vic_z + l_vic_dz)

            if not torch.isfinite(loss):
                raise RuntimeError(f"Non-finite v3 training loss at step {global_step}: {loss.item()}")

            optimizer.zero_grad(set_to_none=True)
            loss.backward()
            torch.nn.utils.clip_grad_norm_(model.parameters(), 2.0)
            optimizer.step()
            scheduler.step()

            frac = float(global_step + 1) / float(max(1, total_steps))
            tau = tau_start + (tau_end - tau_start) * frac
            model.update_ema(tau)
            global_step += 1

    return model


def compute_tunnel_diag(
    ds: MoveDatasetV3,
    group_indices: np.ndarray,
    tunnel_score: np.ndarray,
) -> Dict[str, float]:
    """Computes threshold-free and zero-threshold tunnel navigation diagnostics on group_indices."""
    eval_c = np.array(
        [c for g in group_indices for c in range(int(ds.cand_start[g]), int(ds.cand_end[g]))],
        dtype=np.int64,
    )
    if len(eval_c) == 0:
        return {
            "tunnel_auroc": 0.5,
            "tunnel_win8_top1": 0.0,
            "tunnel_trig_prec": 0.0,
            "tunnel_trig_rec": 0.0,
            "tunnel_n_true": 0.0,
        }

    f_ev = ds.feasible[eval_c]
    d1_ev = ds.delta_1[eval_c]
    net_ev = d1_ev + ds.delta_2[eval_c]
    barrier = (~f_ev) | (d1_ev <= 0.0)
    tun_true = f_ev & (d1_ev <= 0.0) & (net_ev > 0.0)

    n_true = int(tun_true.sum())
    s_b = tunnel_score[eval_c][barrier]
    y_b = tun_true[barrier]
    n_pos = int(y_b.sum())
    n_neg = int((~y_b).sum())
    if n_pos > 0 and n_neg > 0:
        ranks = rankdata(s_b)
        u_pos = float(ranks[y_b].sum()) - n_pos * (n_pos + 1) / 2.0
        auroc = u_pos / float(n_pos * n_neg)
    else:
        auroc = 0.5

    trig = s_b > 0.0
    tp = float((trig & y_b).sum())
    fp = float((trig & (~y_b)).sum())
    fn = float(((~trig) & y_b).sum())
    trig_prec = tp / (tp + fp) if (tp + fp) > 0.0 else 0.0
    trig_rec = tp / (tp + fn) if (tp + fn) > 0.0 else 0.0

    tun_wins = 0
    tun_cnt = 0
    for w_start in range(0, len(group_indices) - 7, 8):
        win_g = group_indices[w_start : w_start + 8]
        win_c = [c for g in win_g for c in range(int(ds.cand_start[g]), int(ds.cand_end[g]))]
        c_arr = np.asarray(win_c, dtype=np.int64)
        b_mask = (~ds.feasible[c_arr]) | (ds.delta_1[c_arr] <= 0.0)
        b_c = c_arr[b_mask]
        if len(b_c) == 0:
            continue
        b_tun = ds.feasible[b_c] & (ds.delta_1[b_c] <= 0.0) & ((ds.delta_1[b_c] + ds.delta_2[b_c]) > 0.0)
        if not bool(b_tun.any()):
            continue
        pick = int(b_c[int(np.argmax(tunnel_score[b_c]))])
        if ds.feasible[pick] and ds.delta_1[pick] <= 0.0 and (ds.delta_1[pick] + ds.delta_2[pick]) > 0.0:
            tun_wins += 1
        tun_cnt += 1

    return {
        "tunnel_auroc": float(auroc),
        "tunnel_win8_top1": float(tun_wins / tun_cnt) if tun_cnt > 0 else 0.0,
        "tunnel_trig_prec": float(trig_prec),
        "tunnel_trig_rec": float(trig_rec),
        "tunnel_n_true": float(n_true),
    }


@torch.no_grad()
def predict_dataset_v3(
    model: MoveJevJepaNetV3,
    ds: MoveDatasetV3,
    packed: PackedGroupTensorsV3,
    group_indices: np.ndarray,
    device: torch.device,
    batch_size: int = 128,
    strict_pos: bool = False,
) -> Tuple[Dict[str, np.ndarray], Dict[str, float]]:
    model.eval()
    model.target_encoder.eval()

    n_c = ds.num_cands
    heads_all = np.zeros((n_c, 7), dtype=np.float32)
    z_s_list: List[np.ndarray] = []
    z_hat_list: List[np.ndarray] = []
    dz_hat_list: List[np.ndarray] = []
    z_bar_pre_list: List[np.ndarray] = []
    z_bar_post_list: List[np.ndarray] = []

    b_tns = packed.base
    for start in range(0, len(group_indices), batch_size):
        batch_g_np = group_indices[start : start + batch_size]
        batch_g = torch.from_numpy(batch_g_np).to(device=device, dtype=torch.long)

        pre_nodes = b_tns.pre_nodes[batch_g]
        node_mask = b_tns.node_mask[batch_g]
        pre_same_day = b_tns.pre_same_day[batch_g]
        actions = b_tns.actions[batch_g]
        match_day = b_tns.match_day[batch_g]
        match_slot = b_tns.match_slot[batch_g]
        cand_mask = b_tns.cand_mask[batch_g]
        feas = b_tns.feas[batch_g]
        post_idx_b = b_tns.post_idx[batch_g]

        heads, z_s, z_hat_post, delta_z_hat = model.forward_candidates(
            pre_nodes, node_mask, pre_same_day, actions, match_day, match_slot
        )
        heads_np = heads.cpu().numpy()
        z_s_list.append(z_s.cpu().numpy())

        for b, g in enumerate(batch_g_np):
            s, e = int(ds.cand_start[g]), int(ds.cand_end[g])
            heads_all[s:e] = heads_np[b, : e - s]

        feas_b_idx, feas_k_idx = torch.where(feas & cand_mask)
        if len(feas_b_idx) > 0:
            _, z_bar_pre = model.target_encoder(pre_nodes, node_mask, pre_same_day)
            p_ids = post_idx_b[feas_b_idx, feas_k_idx]
            _, z_bar_post = model.target_encoder(
                b_tns.post_nodes[p_ids], node_mask[feas_b_idx], b_tns.post_same_day[p_ids]
            )
            z_hat_list.append(z_hat_post[feas_b_idx, feas_k_idx].cpu().numpy())
            dz_hat_list.append(delta_z_hat[feas_b_idx, feas_k_idx].cpu().numpy())
            z_bar_pre_list.append(z_bar_pre[feas_b_idx].cpu().numpy())
            z_bar_post_list.append(z_bar_post.cpu().numpy())

    rank_d1 = heads_all[:, 0]
    rank_d12 = heads_all[:, 1]
    pred_d1 = heads_all[:, 2]
    pred_d2 = heads_all[:, 3]
    feas_logit = heads_all[:, 4]
    nonneg_logit = heads_all[:, 5]
    pred_cost = heads_all[:, 6]

    p_feas = 1.0 / (1.0 + np.exp(-np.clip(feas_logit, -20.0, 20.0)))
    log_p_feas = np.log(np.clip(p_feas, 1e-4, 1.0)).astype(np.float32)

    w_nn = 1.0 if strict_pos else 0.5
    w_lpf = 1.0 if strict_pos else 2.0
    score_d1 = (0.5 * rank_d1 + 1.0 * pred_d1 + w_nn * nonneg_logit + w_lpf * log_p_feas).astype(np.float32)
    score_d12 = (0.5 * rank_d12 + 1.0 * (pred_d1 + pred_d2) + w_lpf * log_p_feas).astype(np.float32)

    # Compute cross-series portfolio score and tunnel score matching C# MoveJevJepaModel
    xg_score = np.zeros(n_c, dtype=np.float32)
    s_tun = np.zeros(n_c, dtype=np.float32)
    for g in group_indices:
        s, e = int(ds.cand_start[g]), int(ds.cand_end[g])
        if e <= s:
            continue
        r_centered = rank_d1[s:e] - rank_d1[s:e].mean()
        r12_centered = rank_d12[s:e] - rank_d12[s:e].mean()
        heat_term = 0.25 * math.log1p(max(0.0, float(ds.group_heat_scale[g])))
        xg_score[s:e] = (
            0.5 * r_centered + 1.0 * pred_d1[s:e] + w_nn * nonneg_logit[s:e] + w_lpf * log_p_feas[s:e] + heat_term
        )
        s_tun[s:e] = (
            0.5 * r12_centered
            + 1.0 * (pred_d1[s:e] + pred_d2[s:e])
            + w_lpf * log_p_feas[s:e]
            - 0.5 * np.maximum(0.0, -pred_d1[s:e])
        )

    eval_c = np.array([c for g in group_indices for c in range(int(ds.cand_start[g]), int(ds.cand_end[g]))], dtype=np.int64)
    z_all = np.concatenate(z_s_list, axis=0)
    z_dim_std = z_all.std(axis=0)
    diag: Dict[str, float] = {
        "n_eval_cands": float(len(eval_c)),
        "z_s_dim_std_min": float(z_dim_std.min()),
        "z_s_dim_std_mean": float(z_dim_std.mean()),
        "cost_mae": float(np.abs(pred_cost[eval_c] - ds.cost_target[eval_c]).mean()),
    }
    cost_sp = spearmanr(pred_cost[eval_c], ds.cost_target[eval_c]).statistic
    diag["cost_spearman"] = float(cost_sp) if np.isfinite(cost_sp) else 0.0

    # Simulated B=8 cross-series portfolio AccG@1 & regret vs best feasible across window
    port_oracle = 0.0
    port_got = 0.0
    port_wins = 0
    port_cnt = 0
    for w_start in range(0, len(group_indices) - 7, 8):
        win_g = group_indices[w_start : w_start + 8]
        win_c = [c for g in win_g for c in range(int(ds.cand_start[g]), int(ds.cand_end[g]))]
        c_arr = np.asarray(win_c, dtype=np.int64)
        f_mask = ds.feasible[c_arr]
        if not bool(f_mask.any()):
            continue
        orac = max(0.0, float(ds.delta_1[c_arr[f_mask]].max()))
        pick = int(c_arr[int(np.argmax(xg_score[c_arr]))])
        gain = float(ds.delta_1[pick]) if ds.feasible[pick] else 0.0
        port_oracle += orac
        port_got += max(0.0, gain)
        if abs(gain - float(ds.delta_1[c_arr[f_mask]].max())) <= 1e-6:
            port_wins += 1
        port_cnt += 1

    diag["port8_accg1"] = port_got / max(1, port_cnt)
    diag["port8_oracle_pct"] = (100.0 * port_got / port_oracle) if port_oracle > 0 else 0.0
    diag["port8_top1_rate"] = port_wins / max(1, port_cnt)
    diag.update(compute_tunnel_diag(ds, group_indices, s_tun))

    if z_hat_list:
        zh = np.concatenate(z_hat_list, axis=0)
        dzh = np.concatenate(dz_hat_list, axis=0)
        zb_pre = np.concatenate(z_bar_pre_list, axis=0)
        zb_post = np.concatenate(z_bar_post_list, axis=0)

        def row_norm(x: np.ndarray) -> np.ndarray:
            return x / np.maximum(np.linalg.norm(x, axis=1, keepdims=True), 1e-8)

        cos_delta = float((row_norm(dzh) * row_norm(zb_post - zb_pre)).sum(axis=1).mean())
        mse_pred = float(((zh - zb_post) ** 2).mean())
        mse_ident = float(((zb_pre - zb_post) ** 2).mean())
        diag["jepa_cos_delta"] = cos_delta
        diag["jepa_delta_r2"] = 1.0 - mse_pred / max(mse_ident, 1e-12)

    preds = {
        "score_d1": score_d1,
        "score_d12": score_d12,
        "tunnel_score": s_tun,
        "feas_score": feas_logit,
        "nonneg_score": nonneg_logit,
        "pos_score": (pred_d1 + w_lpf * log_p_feas + (w_nn * nonneg_logit if strict_pos else 0.0)).astype(np.float32),
    }
    return preds, diag


def main() -> None:
    parser = argparse.ArgumentParser(description="Train Milestone 2B MoveJevJepa v3 + value_only_v3 ablation.")
    parser.add_argument("--train-globs", nargs="+", default=["data/move-transitions-v1/inst1-s*.jsonl"])
    parser.add_argument("--test-globs", nargs="+", default=["data/move-transitions-v1/inst2-s3-s*.jsonl"])
    parser.add_argument("--epochs", type=int, default=20)
    parser.add_argument("--batch-size", type=int, default=64)
    parser.add_argument("--lr", type=float, default=1e-3)
    parser.add_argument("--weight-decay", type=float, default=0.01)
    parser.add_argument("--jitter-std", type=float, default=0.03)
    parser.add_argument("--lambda-xg", type=float, default=0.35)
    parser.add_argument("--lambda-cost", type=float, default=0.25)
    parser.add_argument("--jepa-w", type=float, default=0.5)
    parser.add_argument("--vicreg-w", type=float, default=0.15)
    parser.add_argument("--folds", type=int, default=4)
    parser.add_argument("--seeds", nargs="+", type=int, default=[0, 1, 2])
    parser.add_argument("--methods", nargs="+", default=["jev_jepa_v3", "value_only_v3"])
    parser.add_argument("--device", default="cpu")
    parser.add_argument("--max-groups", type=int, default=0)
    parser.add_argument("--dry-run", action="store_true")
    parser.add_argument("--strict-pos", action="store_true")
    parser.add_argument("--tunnel-focus", action="store_true")
    parser.add_argument("--out-dir", default="data/move-jepa-v3-checkpoints")
    parser.add_argument("--report", default="data/move-jepa-stage3c-v3-report.json")
    args = parser.parse_args()

    script_dir = os.path.dirname(os.path.abspath(__file__))
    t0 = time.time()
    device = m2.resolve_device(args.device)

    ds_train, _ = load_multi_dataset_v3(args.train_globs, "train", base_dir=script_dir, max_groups=args.max_groups)
    ds_test, _ = load_multi_dataset_v3(args.test_globs, "eval_zeroshot", base_dir=script_dir, max_groups=args.max_groups)
    packed_tr = pack_dataset_tensors_v3(ds_train, device)
    packed_te = pack_dataset_tensors_v3(ds_test, device)

    os.makedirs(os.path.join(script_dir, args.out_dir) if not os.path.isabs(args.out_dir) else args.out_dir, exist_ok=True)
    out_dir = args.out_dir if os.path.isabs(args.out_dir) else os.path.join(script_dir, args.out_dir)

    folds = m2.make_cv_folds_v2(ds_train, "series", n_folds=args.folds)  # type: ignore[arg-type]
    if args.dry_run:
        folds = folds[:1]

    test_all = np.arange(ds_test.num_groups, dtype=np.int64)
    test_inst_indices = {
        str(iid): np.where(ds_test.instance_ids == iid)[0]
        for iid in sorted(set(ds_test.instance_ids.tolist()))
    }
    report: Dict[str, Any] = {
        "schema_version": "move-jepa-v3",
        "strict_pos": bool(args.strict_pos),
        "tunnel_focus": bool(args.tunnel_focus),
        "train_groups": ds_train.num_groups,
        "test_groups": ds_test.num_groups,
        "logged_cost_frac_train": float(ds_train.has_logged_cost.mean()),
        "methods": {},
    }

    policy_weights = {
        "rank_d1": 0.5,
        "pred_d1": 1.0,
        "nonneg": 1.0 if args.strict_pos else 0.5,
        "log_p_feas": 1.0 if args.strict_pos else 2.0,
        "rank_d12": 0.5,
        "pred_d12_sum": 1.0,
    }

    for method in args.methods:
        if method == "jev_jepa_v3":
            jw, vw = args.jepa_w, args.vicreg_w
        elif method == "value_only_v3":
            jw, vw = 0.0, 0.0
        else:
            raise ValueError(f"Unknown method: {method}")

        best_val = -1e18
        best_state: Optional[Dict[str, torch.Tensor]] = None
        best_meta: Dict[str, Any] = {}
        seed_test_metrics: List[Dict[str, float]] = []
        seed_inst_metrics: Dict[str, List[Dict[str, float]]] = {iid: [] for iid in test_inst_indices}

        for seed in args.seeds:
            oof_metrics: List[Dict[str, float]] = []
            test_fold_metrics: List[Dict[str, float]] = []
            fold_inst_metrics: Dict[str, List[Dict[str, float]]] = {iid: [] for iid in test_inst_indices}
            for f_idx, (tr_idx, va_idx, _) in enumerate(folds):
                net = train_model_v3(
                    packed_tr, tr_idx,
                    jepa_w=jw, vicreg_w=vw,
                    lambda_xg=args.lambda_xg, lambda_cost=args.lambda_cost,
                    epochs=args.epochs, batch_size=args.batch_size,
                    lr=args.lr, weight_decay=args.weight_decay,
                    jitter_std=args.jitter_std, seed=100 * seed + f_idx, device=device,
                    strict_pos=args.strict_pos,
                    tunnel_focus=args.tunnel_focus,
                )
                preds_va, diag_va = predict_dataset_v3(net, ds_train, packed_tr, va_idx, device, strict_pos=args.strict_pos)
                m_va, _ = m2.evaluate_predictions(
                    ds_train, va_idx,
                    preds_va["score_d1"], preds_va["score_d12"],
                    preds_va["feas_score"], preds_va["nonneg_score"], preds_va["pos_score"],
                )
                m_va.update(diag_va)
                oof_metrics.append(m_va)

                preds_te, diag_te = predict_dataset_v3(net, ds_test, packed_te, test_all, device, strict_pos=args.strict_pos)
                m_te, _ = m2.evaluate_predictions(
                    ds_test, test_all,
                    preds_te["score_d1"], preds_te["score_d12"],
                    preds_te["feas_score"], preds_te["nonneg_score"], preds_te["pos_score"],
                )
                m_te.update(diag_te)
                test_fold_metrics.append(m_te)

                for iid, inst_idx in test_inst_indices.items():
                    preds_i, diag_i = predict_dataset_v3(net, ds_test, packed_te, inst_idx, device, strict_pos=args.strict_pos)
                    m_i, _ = m2.evaluate_predictions(
                        ds_test, inst_idx,
                        preds_i["score_d1"], preds_i["score_d12"],
                        preds_i["feas_score"], preds_i["nonneg_score"], preds_i["pos_score"],
                    )
                    m_i.update(diag_i)
                    fold_inst_metrics[iid].append(m_i)

                va_insts = sorted(set(ds_train.instance_ids[va_idx].tolist()))
                inst_sels: List[float] = []
                for iid in va_insts:
                    va_sub = va_idx[ds_train.instance_ids[va_idx] == iid]
                    m_sub, _ = m2.evaluate_predictions(
                        ds_train, va_sub,
                        preds_va["score_d1"], preds_va["score_d12"],
                        preds_va["feas_score"], preds_va["nonneg_score"], preds_va["pos_score"],
                    )
                    sel_i = (
                        float(m_sub.get("acc_gain_d1@3_pct_oracle", 0.0))
                        + 0.5 * float(m_sub.get("acc_gain_d12@3_pct_oracle", 0.0))
                        + 100.0 * float(m_sub.get("pos_hit_d1@3", 0.0))
                    )
                    if args.tunnel_focus:
                        t_sub = compute_tunnel_diag(ds_train, va_sub, preds_va["tunnel_score"])
                        sel_i += 50.0 * float(t_sub["tunnel_auroc"]) + 50.0 * float(t_sub["tunnel_win8_top1"])
                    inst_sels.append(sel_i)
                sel = float(np.mean(inst_sels)) if inst_sels else 0.0
                if sel > best_val or best_state is None:
                    best_val = sel
                    best_state = {k: v.detach().cpu().clone() for k, v in net.state_dict().items()}
                    best_meta = {
                        "method": method,
                        "fold": int(f_idx),
                        "seed": int(seed),
                        "val_score": sel,
                        "strict_pos": bool(args.strict_pos),
                        "tunnel_focus": bool(args.tunnel_focus),
                        "policy_weights": policy_weights,
                    }

            avg_te = {k: float(np.mean([d[k] for d in test_fold_metrics])) for k in test_fold_metrics[0]}
            seed_test_metrics.append(avg_te)
            for iid in test_inst_indices:
                avg_i = {k: float(np.mean([d[k] for d in fold_inst_metrics[iid]])) for k in fold_inst_metrics[iid][0]}
                seed_inst_metrics[iid].append(avg_i)

        ckpt_path = os.path.join(out_dir, f"{method}_best.pt")
        torch.save({"version": "v3", "num_heads": 7, "state_dict": best_state, "meta": best_meta}, ckpt_path)
        agg_te = m2.aggregate_seed_dicts(seed_test_metrics)
        agg_by_inst = {iid: m2.aggregate_seed_dicts(seed_inst_metrics[iid]) for iid in test_inst_indices}
        report["methods"][method] = {
            "checkpoint": ckpt_path,
            "best_meta": best_meta,
            "eval_zeroshot": agg_te,
            "eval_by_instance": agg_by_inst,
        }
        print(
            f"[{method}] ckpt={ckpt_path} zero-shot AccG@3={agg_te['acc_gain_d1@3']['mean']:.2f} "
            f"Port8Top1={agg_te['port8_top1_rate']['mean']:.3f} "
            f"TunAUC={agg_te['tunnel_auroc']['mean']:.3f} "
            f"TunW8={agg_te['tunnel_win8_top1']['mean']:.3f} "
            f"TunP/R={agg_te['tunnel_trig_prec']['mean']:.2f}/{agg_te['tunnel_trig_rec']['mean']:.2f} "
            f"CostMAE={agg_te['cost_mae']['mean']:.4f} "
            f"deltaR2={agg_te.get('jepa_delta_r2', {}).get('mean', 0.0):+.3f} "
            f"zMinStd={agg_te['z_s_dim_std_min']['mean']:.3f}"
        )
        for iid, ag in agg_by_inst.items():
            print(
                f"  [{method} inst={iid}] AccG@3={ag['acc_gain_d1@3']['mean']:.2f} "
                f"({ag['acc_gain_d1@3_pct_oracle']['mean']:.1f}%orac) "
                f"AccG12@3={ag['acc_gain_d12@3']['mean']:.2f} "
                f"PosHit@3={ag['pos_hit_d1@3']['mean']:.3f} "
                f"Port8Top1={ag['port8_top1_rate']['mean']:.3f} "
                f"TunAUC={ag['tunnel_auroc']['mean']:.3f} "
                f"TunW8={ag['tunnel_win8_top1']['mean']:.3f} "
                f"TunP/R={ag['tunnel_trig_prec']['mean']:.2f}/{ag['tunnel_trig_rec']['mean']:.2f} "
                f"(n={ag['tunnel_n_true']['mean']:.0f}) "
                f"deltaR2={ag.get('jepa_delta_r2', {}).get('mean', 0.0):+.3f} "
                f"CostSp={ag['cost_spearman']['mean']:.3f}"
            )

    report["elapsed_sec"] = time.time() - t0
    report_path = args.report if os.path.isabs(args.report) else os.path.join(script_dir, args.report)
    os.makedirs(os.path.dirname(report_path), exist_ok=True)
    with open(report_path, "w", encoding="utf-8") as fh:
        json.dump(report, fh, indent=2)
    print(f"Saved v3 report to {report_path} in {report['elapsed_sec']:.2f}s")


if __name__ == "__main__":
    main()
