#!/usr/bin/env python3
"""Train JEPA-LNS and parameter-matched Value-Only-LNS purely on (tg-fal17, lums-fal17)
with zero-leakage per-seed trajectory splits, then evaluate on in-dist val and held-out
cross-university zero-shot datasets (tg-spr18, lums-spr18).
"""

from __future__ import annotations

import copy
import json
import math
import os
import random
import time
from dataclasses import dataclass
from typing import Dict, List, Optional, Tuple

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F

from model_lns_jepa import LnsJepaNet, compute_acquisition, compute_z_stats

TRAIN_FILES = {
    "tg-fal17": "experiments/learned-search/data/lns-jepa/transitions/train/tg-fal17.pt",
    "lums-fal17": "experiments/learned-search/data/lns-jepa/transitions/train/lums-fal17.pt",
}

ZEROSHOT_FILES = {
    "tg-spr18": "experiments/learned-search/data/lns-jepa/transitions/eval-zeroshot/tg-spr18.pt",
    "lums-spr18": "experiments/learned-search/data/lns-jepa/transitions/eval-zeroshot/lums-spr18.pt",
}

CKPT_DIR = "experiments/learned-search/data/lns-jepa/checkpoints"
REPORT_PATH = "experiments/learned-search/data/lns-jepa/train-report.json"


@dataclass
class GroupDataset:
    name: str
    pre_nodes: torch.Tensor
    post_nodes: torch.Tensor
    node_mask: torch.Tensor
    pre_adj: torch.Tensor
    post_adj: torch.Tensor
    act_feats: torch.Tensor
    feasible: torch.Tensor
    has_post: torch.Tensor
    gain: torch.Tensor
    repair_us: torch.Tensor
    heur_score: torch.Tensor
    state_scale: torch.Tensor
    seed: torch.Tensor
    step: torch.Tensor

    def __len__(self) -> int:
        return int(self.pre_nodes.shape[0])

    def slice_indices(self, idx: torch.Tensor, name_suffix: str = "") -> "GroupDataset":
        return GroupDataset(
            name=f"{self.name}{name_suffix}",
            pre_nodes=self.pre_nodes[idx],
            post_nodes=self.post_nodes[idx],
            node_mask=self.node_mask[idx],
            pre_adj=self.pre_adj[idx],
            post_adj=self.post_adj[idx],
            act_feats=self.act_feats[idx],
            feasible=self.feasible[idx],
            has_post=self.has_post[idx],
            gain=self.gain[idx],
            repair_us=self.repair_us[idx],
            heur_score=self.heur_score[idx],
            state_scale=self.state_scale[idx],
            seed=self.seed[idx],
            step=self.step[idx],
        )


def load_group_dataset(name: str, path: str) -> GroupDataset:
    d = torch.load(path, map_location="cpu", weights_only=False)
    return GroupDataset(
        name=name,
        pre_nodes=d["pre_nodes"].float(),
        post_nodes=d["post_nodes"].float(),
        node_mask=d["node_mask"].float(),
        pre_adj=d["pre_adj"].float(),
        post_adj=d["post_adj"].float(),
        act_feats=d["act_feats"].float(),
        feasible=d["feasible"].bool(),
        has_post=d["has_post"].bool(),
        gain=d["gain"].float(),
        repair_us=d["repair_us"].float(),
        heur_score=d["heur_score"].float(),
        state_scale=d["state_scale"].float(),
        seed=d["seed"].long(),
        step=d["step"].long(),
    )


def split_trajectory_val(ds: GroupDataset, val_frac: float = 0.20) -> Tuple[GroupDataset, GroupDataset]:
    """Stage-balanced contiguous block val split (~20%) with 4-step embargo buffers."""
    explicit_windows = {
        (0, 120): (60, 84),   # mid-late block; embargo [56..59], [84..87]
        (1, 120): (0, 24),    # early block;    embargo [24..27]
        (2, 100): (80, 100),  # late block;     embargo [76..79]
        (3, 100): (25, 45),   # early-mid;      embargo [21..24], [45..48]
    }
    embargo = 4
    train_indices: List[int] = []
    val_indices: List[int] = []
    for s in torch.unique(ds.seed, sorted=True).tolist():
        mask = torch.nonzero(ds.seed == s, as_tuple=False).view(-1)
        steps_s = ds.step[mask]
        order = torch.argsort(steps_s)
        sorted_idx = mask[order].tolist()
        n_total = len(sorted_idx)

        if (int(s), n_total) in explicit_windows:
            v_start, v_end = explicit_windows[(int(s), n_total)]
        else:
            n_val = max(1, int(round(n_total * val_frac)))
            v_start = ((int(s) % 4) * max(0, n_total - n_val)) // 3
            v_end = min(n_total, v_start + n_val)

        emb_lo = max(0, v_start - embargo)
        emb_hi = min(n_total, v_end + embargo)
        val_indices.extend(sorted_idx[v_start:v_end])
        train_indices.extend(sorted_idx[:emb_lo])
        train_indices.extend(sorted_idx[emb_hi:])

    train_t = torch.tensor(train_indices, dtype=torch.long)
    val_t = torch.tensor(val_indices, dtype=torch.long)
    return ds.slice_indices(train_t, ":train"), ds.slice_indices(val_t, ":val")


def _augment_train_batch(batch: Dict[str, torch.Tensor]) -> Dict[str, torch.Tensor]:
    """Apply group-consistent domain-generalization scaling, matched pre/post noise, and family dropout."""
    out = {k: v.clone() for k, v in batch.items()}
    pre_n = out["pre_nodes"]
    post_n = out["post_nodes"]
    mask_3d = out["node_mask"].unsqueeze(-1)
    act = out["act_feats"]
    gb, k_cand = pre_n.shape[0], pre_n.shape[1]

    # Per-group scale jittering applied identically to pre_nodes, post_nodes, and act_feats
    s_tr = torch.empty((gb, 1, 1), dtype=pre_n.dtype).uniform_(-0.4, 0.5).exp()
    s_sc = torch.empty((gb, 1, 1), dtype=pre_n.dtype).uniform_(-0.4, 0.9).exp()
    s_v = torch.empty((gb, 1, 1, 1), dtype=pre_n.dtype).uniform_(-0.3, 0.6).exp()
    s_deg = torch.empty((gb, 1, 1), dtype=pre_n.dtype).uniform_(-0.25, 0.25).exp()

    pre_n[..., 2] = (pre_n[..., 2] * s_tr).clamp(-5.0, 5.0)
    post_n[..., 2] = (post_n[..., 2] * s_tr).clamp(-5.0, 5.0)
    act[..., 6] = (act[..., 6] * s_tr.squeeze(-1)).clamp(-5.0, 5.0)

    pre_n[..., 3] = (pre_n[..., 3] * s_sc).clamp(-5.0, 5.0)
    post_n[..., 3] = (post_n[..., 3] * s_sc).clamp(-5.0, 5.0)
    act[..., 7] = (act[..., 7] * s_sc.squeeze(-1)).clamp(-5.0, 5.0)

    pre_n[..., 14:16] = (pre_n[..., 14:16] * s_v).clamp(0.0, 1.5)
    post_n[..., 14:16] = (post_n[..., 14:16] * s_v).clamp(0.0, 1.5)

    pre_n[..., 6] = pre_n[..., 6] * s_deg
    post_n[..., 6] = post_n[..., 6] * s_deg
    pre_n[..., 8:10] = pre_n[..., 8:10] * s_deg.unsqueeze(-1)
    post_n[..., 8:10] = post_n[..., 8:10] * s_deg.unsqueeze(-1)
    act[..., 9] = act[..., 9] * s_deg.squeeze(-1)

    # Identical Gaussian jitter on pre & post continuous node features keeps unchanged deltas zero
    node_noise = torch.randn_like(pre_n[..., 2:]) * 0.025 * mask_3d
    pre_n[..., 2:] = (pre_n[..., 2:] + node_noise) * mask_3d
    post_n[..., 2:] = (post_n[..., 2:] + node_noise) * mask_3d
    act[..., 5:14] = act[..., 5:14] + torch.randn_like(act[..., 5:14]) * 0.025

    # Dropout family one-hot bits so structural conflict features lead
    drop_fam = torch.rand((gb, k_cand, 1)) < 0.35
    act[..., 0:5] = torch.where(drop_fam, torch.zeros_like(act[..., 0:5]), act[..., 0:5])
    return out


def _vicreg_single(z: torch.Tensor) -> torch.Tensor:
    if z.shape[0] < 2:
        return z.new_zeros(())
    zc = z - z.mean(dim=0, keepdim=True)
    std = torch.sqrt(zc.var(dim=0, unbiased=False) + 1e-4)
    loss_var = F.relu(1.0 - std).mean()
    cov = (zc.T @ zc) / max(1, z.shape[0] - 1)
    off_diag = cov - torch.diag(torch.diag(cov))
    loss_cov = (off_diag * off_diag).sum() / float(z.shape[1])
    return loss_var + 0.04 * loss_cov


def _compute_batch_losses(
    model: LnsJepaNet,
    ema_model: Optional[LnsJepaNet],
    batch: Dict[str, torch.Tensor],
    w_jepa: float,
    w_vicreg: float,
    n_tg_groups: Optional[int] = None,
) -> Tuple[torch.Tensor, Dict[str, float]]:
    pre_nodes = batch["pre_nodes"]      # [Gb, K, N, 16]
    post_nodes = batch["post_nodes"]
    node_mask = batch["node_mask"]
    pre_adj = batch["pre_adj"]
    post_adj = batch["post_adj"]
    act_feats = batch["act_feats"]
    feasible = batch["feasible"]        # [Gb, K]
    has_post = batch["has_post"]        # [Gb, K]
    gain = batch["gain"]                # [Gb, K]
    repair_us = batch["repair_us"]      # [Gb, K]
    scale = batch["state_scale"].unsqueeze(-1).clamp_min(1.0)  # [Gb, 1]

    gb, k_cand = pre_nodes.shape[0], pre_nodes.shape[1]
    n_flat = gb * k_cand
    if n_tg_groups is None:
        n_tg_groups = gb // 2
    n_tg_flat = n_tg_groups * k_cand

    flat_pre_n = pre_nodes.view(n_flat, pre_nodes.shape[2], pre_nodes.shape[3])
    flat_mask = node_mask.view(n_flat, node_mask.shape[2])
    flat_pre_a = pre_adj.view(n_flat, pre_adj.shape[2], pre_adj.shape[3], pre_adj.shape[4])
    flat_act = act_feats.view(n_flat, act_feats.shape[2])

    out = model(flat_pre_n, flat_mask, flat_pre_a, flat_act, group_size=k_cand)
    z_s = out["z_s"]                 # [N_flat, 48]
    dz_hat = out["dz_hat"]           # [N_flat, 48]
    heads = out["heads"].view(gb, k_cand, 5)

    rank_score = heads[..., 0]
    pred_gain = heads[..., 1]
    logit_feas = heads[..., 2]
    logit_imp = heads[..., 3]
    pred_log_ms = heads[..., 4]

    # 1. Head targets
    y_feas = feasible.float()
    y_imp = (feasible & (gain > 0.0)).float()
    gain_asinh = torch.asinh(gain / scale)
    gain_target = torch.where(feasible, gain_asinh, torch.full_like(gain, -0.35))
    log_ms_target = torch.log1p((repair_us / 1000.0).clamp_min(0.0)).clamp(0.0, 6.0)

    loss_feas = F.binary_cross_entropy_with_logits(logit_feas, y_feas)
    loss_imp = F.binary_cross_entropy_with_logits(logit_imp, y_imp)
    loss_gain = F.smooth_l1_loss(pred_gain, gain_target, beta=0.5)
    loss_cost = F.smooth_l1_loss(pred_log_ms, log_ms_target, beta=0.3)

    # Strict-positive within-group utility for Top-1 ranking
    util = torch.where(
        feasible,
        torch.where(gain > 0.0, 0.5 + gain_asinh, gain_asinh.clamp_min(-0.5)),
        torch.full_like(gain, -1.0),
    )

    # Pairwise logistic preference loss across candidates inside each group
    diff_s = rank_score.unsqueeze(2) - rank_score.unsqueeze(1)  # [Gb, K, K]
    diff_u = util.unsqueeze(2) - util.unsqueeze(1)
    pair_mask = diff_u > 0.02
    if pair_mask.any():
        imp_boost = torch.where((feasible & (gain > 0.0)).unsqueeze(2), 1.5, 1.0)
        pair_w = (diff_u.clamp(0.0, 2.5) * imp_boost)[pair_mask].detach()
        pair_losses = F.softplus(-diff_s[pair_mask])
        loss_pair = (pair_losses * pair_w).sum() / pair_w.sum().clamp_min(1e-6)
    else:
        loss_pair = rank_score.new_zeros(())

    # ListNet KL distribution loss on non-degenerate groups
    u_span = util.max(dim=-1).values - util.min(dim=-1).values
    non_deg = u_span > 0.05
    if non_deg.any():
        p_t = F.softmax(util[non_deg] / 0.35, dim=-1)
        log_p = F.log_softmax(rank_score[non_deg], dim=-1)
        loss_list = -(p_t * log_p).sum(dim=-1).mean()
    else:
        loss_list = rank_score.new_zeros(())

    loss_rank = 0.7 * loss_pair + 0.3 * loss_list
    loss_heads = 1.25 * loss_rank + 0.65 * loss_gain + 0.45 * loss_feas + 0.55 * loss_imp + 0.40 * loss_cost

    # 2. JEPA dynamics + VICReg anti-collapse
    loss_jepa = z_s.new_zeros(())
    loss_vicreg = z_s.new_zeros(())
    if (w_jepa > 0.0 or w_vicreg > 0.0) and ema_model is not None:
        if w_jepa > 0.0:
            flat_hp = has_post.view(n_flat)
            with torch.no_grad():
                z_s_target = ema_model.encode_state(flat_pre_n, flat_mask, flat_pre_a)
                z_next_target = z_s_target.clone()
                if flat_hp.any():
                    flat_post_n = post_nodes.view(n_flat, post_nodes.shape[2], post_nodes.shape[3])[flat_hp]
                    flat_post_a = post_adj.view(
                        n_flat, post_adj.shape[2], post_adj.shape[3], post_adj.shape[4]
                    )[flat_hp]
                    z_next_target[flat_hp] = ema_model.encode_state(
                        flat_post_n, flat_mask[flat_hp], flat_post_a
                    )
                delta_target = z_next_target - z_s_target

            univ_losses: List[torch.Tensor] = []
            for s_sl in (slice(0, n_tg_flat), slice(n_tg_flat, n_flat)):
                if s_sl.stop <= s_sl.start:
                    continue
                hp_u = flat_hp[s_sl]
                dt_all_u = delta_target[s_sl]
                dh_all_u = dz_hat[s_sl]
                if int(hp_u.sum().item()) >= 4:
                    dt_u = dt_all_u[hp_u]
                    dh_u = dh_all_u[hp_u]
                    var_u = ((dt_u - dt_u.mean(dim=0, keepdim=True)) ** 2).mean().detach() + 0.02
                    loss_chg_u = ((dh_u - dt_u) ** 2).mean() / var_u
                else:
                    var_u = dt_all_u.new_tensor(1.0)
                    loss_chg_u = dz_hat.new_zeros(())
                loss_zero_u = (dh_all_u[~hp_u] ** 2).mean() / var_u if (~hp_u).any() else dz_hat.new_zeros(())
                univ_losses.append(loss_chg_u + 0.25 * loss_zero_u)
            if univ_losses:
                loss_jepa = sum(univ_losses) / float(len(univ_losses))

        if w_vicreg > 0.0:
            vic_losses: List[torch.Tensor] = []
            for s_sl in (slice(0, n_tg_flat), slice(n_tg_flat, n_flat)):
                if s_sl.stop - s_sl.start >= 2:
                    vic_losses.append(_vicreg_single(z_s[s_sl]))
            if vic_losses:
                loss_vicreg = sum(vic_losses) / float(len(vic_losses))

    total = loss_heads + w_jepa * loss_jepa + w_vicreg * loss_vicreg
    stats = {
        "total": float(total.item()),
        "heads": float(loss_heads.item()),
        "rank": float(loss_rank.item()),
        "gain": float(loss_gain.item()),
        "cost": float(loss_cost.item()),
        "jepa": float(loss_jepa.item()),
        "vicreg": float(loss_vicreg.item()),
    }
    return total, stats


def _sample_group_dict(ds: GroupDataset, idx: torch.Tensor) -> Dict[str, torch.Tensor]:
    return {
        "pre_nodes": ds.pre_nodes[idx],
        "post_nodes": ds.post_nodes[idx],
        "node_mask": ds.node_mask[idx],
        "pre_adj": ds.pre_adj[idx],
        "post_adj": ds.post_adj[idx],
        "act_feats": ds.act_feats[idx],
        "feasible": ds.feasible[idx],
        "has_post": ds.has_post[idx],
        "gain": ds.gain[idx],
        "repair_us": ds.repair_us[idx],
        "state_scale": ds.state_scale[idx],
    }


def _concat_batch_dicts(a: Dict[str, torch.Tensor], b: Dict[str, torch.Tensor]) -> Dict[str, torch.Tensor]:
    return {k: torch.cat([a[k], b[k]], dim=0) for k in a}


@torch.no_grad()
def evaluate_dataset(
    model: LnsJepaNet,
    ds: GroupDataset,
    ema_model: Optional[LnsJepaNet] = None,
) -> Dict[str, float]:
    """Compute policy quality, oracle ratios, compute efficiency, and JEPA latent diagnostics."""
    model.eval()
    g_cnt, k_cnt = ds.pre_nodes.shape[0], ds.pre_nodes.shape[1]

    all_heads: List[torch.Tensor] = []
    all_z_s: List[torch.Tensor] = []
    all_dz_hat: List[torch.Tensor] = []
    all_delta_target: List[torch.Tensor] = []

    target_enc = ema_model if ema_model is not None else model
    target_enc.eval()

    chunk = 64
    for start in range(0, g_cnt, chunk):
        end = min(g_cnt, start + chunk)
        gb = end - start
        n_flat = gb * k_cnt
        pre_n = ds.pre_nodes[start:end].reshape(n_flat, ds.pre_nodes.shape[2], ds.pre_nodes.shape[3])
        mask = ds.node_mask[start:end].reshape(n_flat, ds.node_mask.shape[2])
        pre_a = ds.pre_adj[start:end].reshape(n_flat, ds.pre_adj.shape[2], ds.pre_adj.shape[3], ds.pre_adj.shape[4])
        act = ds.act_feats[start:end].reshape(n_flat, ds.act_feats.shape[2])

        out = model(pre_n, mask, pre_a, act, group_size=k_cnt)
        all_heads.append(out["heads"].view(gb, k_cnt, 5))
        all_z_s.append(out["z_s"])
        all_dz_hat.append(out["dz_hat"])

        hp = ds.has_post[start:end].reshape(n_flat)
        z_s_t = target_enc.encode_state(pre_n, mask, pre_a)
        z_next_t = z_s_t.clone()
        if hp.any():
            post_n = ds.post_nodes[start:end].reshape(n_flat, ds.post_nodes.shape[2], ds.post_nodes.shape[3])[hp]
            post_a = ds.post_adj[start:end].reshape(
                n_flat, ds.post_adj.shape[2], ds.post_adj.shape[3], ds.post_adj.shape[4]
            )[hp]
            z_next_t[hp] = target_enc.encode_state(post_n, mask[hp], post_a)
        all_delta_target.append(z_next_t - z_s_t)

    heads = torch.cat(all_heads, dim=0)            # [G, K, 5]
    z_s = torch.cat(all_z_s, dim=0)                # [G*K, 48]
    dz_hat = torch.cat(all_dz_hat, dim=0)          # [G*K, 48]
    delta_target = torch.cat(all_delta_target, dim=0)

    feasible = ds.feasible                         # [G, K]
    gain = ds.gain                                 # [G, K]
    repair_us = ds.repair_us                       # [G, K]
    has_post_flat = ds.has_post.reshape(-1)

    # Latent diagnostics
    z_min_std, z_mean_std = compute_z_stats(z_s)
    if has_post_flat.sum() >= 10:
        dt_c = delta_target[has_post_flat]
        dh_c = dz_hat[has_post_flat]
        ss_res = ((dt_c - dh_c) ** 2).sum()
        ss_tot = ((dt_c - dt_c.mean(dim=0, keepdim=True)) ** 2).sum()
        delta_r2 = float((1.0 - ss_res / ss_tot.clamp_min(1e-8)).item())
    else:
        delta_r2 = 0.0

    # Cost head R2
    y_log_ms = torch.log1p((repair_us / 1000.0).clamp_min(0.0)).reshape(-1)
    p_log_ms = heads[..., 4].reshape(-1)
    ss_res_c = ((y_log_ms - p_log_ms) ** 2).sum()
    ss_tot_c = ((y_log_ms - y_log_ms.mean()) ** 2).sum()
    cost_r2 = float((1.0 - ss_res_c / ss_tot_c.clamp_min(1e-8)).item())

    # Selection helper
    imp_mask = feasible & (gain > 0.0)
    accept_gain_mat = torch.where(imp_mask, gain, torch.zeros_like(gain))
    oracle_accept = accept_gain_mat.max(dim=-1).values
    oracle_mean = float(oracle_accept.mean().item())

    row_idx = torch.arange(g_cnt)

    def _score_selector(idx: torch.Tensor, prefix: str) -> Dict[str, float]:
        g_raw = gain[row_idx, idx]
        g_acc = accept_gain_mat[row_idx, idx]
        f_pick = feasible[row_idx, idx].float()
        p_pick = imp_mask[row_idx, idx].float()
        sec_pick = repair_us[row_idx, idx].sum() / 1e6
        top1_acc = float(g_acc.mean().item())
        return {
            f"{prefix}Top1_RawGain": float(g_raw.mean().item()),
            f"{prefix}Top1_Gain": top1_acc,
            f"{prefix}Pct_Oracle": float(100.0 * top1_acc / max(1e-9, oracle_mean)),
            f"{prefix}Top1_Gain_Per_Sec": float(g_acc.sum().item() / max(1e-9, float(sec_pick.item()))),
            f"{prefix}PosHit@1": float(p_pick.mean().item()),
            f"{prefix}Feas@1": float(f_pick.mean().item()),
        }

    # Random expectation over the K=16 pool
    rand_acc_mean = float(accept_gain_mat.mean().item())
    rand_raw_mean = float(gain.mean().item())
    rand_sec_mean = float(repair_us.mean().item()) / 1e6
    metrics: Dict[str, float] = {
        "Oracle_Gain": oracle_mean,
        "Oracle_PosRate": float(imp_mask.any(dim=-1).float().mean().item()),
        "random_Top1_RawGain": rand_raw_mean,
        "random_Top1_Gain": rand_acc_mean,
        "random_Pct_Oracle": float(100.0 * rand_acc_mean / max(1e-9, oracle_mean)),
        "random_Top1_Gain_Per_Sec": float(rand_acc_mean / max(1e-9, rand_sec_mean)),
        "random_PosHit@1": float(imp_mask.float().mean().item()),
        "random_Feas@1": float(feasible.float().mean().item()),
    }

    heur_idx = ds.heur_score.argmax(dim=-1)
    metrics.update(_score_selector(heur_idx, "heuristic_"))

    acq_pure = compute_acquisition(heads, lambda_cost=0.0)
    acq_fast = compute_acquisition(heads, lambda_cost=0.25)
    metrics.update(_score_selector(acq_pure.argmax(dim=-1), ""))
    metrics.update(_score_selector(acq_fast.argmax(dim=-1), "costnorm_"))

    metrics["delta_R2"] = delta_r2
    metrics["z_min_std"] = z_min_std
    metrics["z_mean_std"] = z_mean_std
    metrics["cost_R2"] = cost_r2
    return metrics


def _update_ema(ema_model: LnsJepaNet, online_model: LnsJepaNet, tau: float = 0.99) -> None:
    with torch.no_grad():
        for p_ema, p_on in zip(ema_model.parameters(), online_model.parameters()):
            p_ema.data.mul_(tau).add_(p_on.data, alpha=1.0 - tau)


def train_single_run(
    variant: str,
    seed: int,
    tg_train: GroupDataset,
    lums_train: GroupDataset,
    tg_val: GroupDataset,
    lums_val: GroupDataset,
    w_jepa: float,
    w_vicreg: float,
    epochs: int = 30,
    batch_groups_per_ds: int = 8,
    lr: float = 1.5e-3,
    weight_decay: float = 5e-4,
) -> Dict[str, object]:
    random.seed(seed)
    np.random.seed(seed)
    torch.manual_seed(seed)

    model = LnsJepaNet(d_model=48, num_heads=4, num_layers=2, d_ff=96, dropout=0.10)
    ema_model = copy.deepcopy(model) if (w_jepa > 0.0 or w_vicreg > 0.0) else None
    if ema_model is not None:
        for p in ema_model.parameters():
            p.requires_grad_(False)

    optimizer = torch.optim.AdamW(model.parameters(), lr=lr, weight_decay=weight_decay)
    steps_per_epoch = max(
        math.ceil(len(tg_train) / batch_groups_per_ds),
        math.ceil(len(lums_train) / batch_groups_per_ds),
    )
    scheduler = torch.optim.lr_scheduler.CosineAnnealingLR(
        optimizer, T_max=max(1, epochs * steps_per_epoch), eta_min=1e-4
    )

    best_score = -1.0
    best_epoch = -1
    best_state: Optional[Dict[str, torch.Tensor]] = None
    best_ema_state: Optional[Dict[str, torch.Tensor]] = None
    best_val_metrics: Dict[str, Dict[str, float]] = {}

    t0 = time.perf_counter()
    for epoch in range(1, epochs + 1):
        model.train()
        perm_tg = torch.randperm(len(tg_train))
        perm_lu = torch.randperm(len(lums_train))
        ep_losses: List[float] = []

        for step in range(steps_per_epoch):
            # Balanced batch: cycle cleanly over shuffled indices for both universities
            s_tg = (step * batch_groups_per_ds) % len(tg_train)
            idx_tg = torch.cat([perm_tg, perm_tg])[s_tg : s_tg + batch_groups_per_ds]
            s_lu = (step * batch_groups_per_ds) % len(lums_train)
            idx_lu = torch.cat([perm_lu, perm_lu])[s_lu : s_lu + batch_groups_per_ds]

            b_tg = _sample_group_dict(tg_train, idx_tg)
            b_lu = _sample_group_dict(lums_train, idx_lu)
            batch = _augment_train_batch(_concat_batch_dicts(b_tg, b_lu))

            optimizer.zero_grad(set_to_none=True)
            loss, _ = _compute_batch_losses(
                model,
                ema_model,
                batch,
                w_jepa=w_jepa,
                w_vicreg=w_vicreg,
                n_tg_groups=b_tg["pre_nodes"].shape[0],
            )
            loss.backward()
            nn.utils.clip_grad_norm_(model.parameters(), max_norm=2.0)
            optimizer.step()
            scheduler.step()
            if ema_model is not None:
                _update_ema(ema_model, model, tau=0.99)
            ep_losses.append(float(loss.item()))

        m_tg = evaluate_dataset(model, tg_val, ema_model=ema_model)
        m_lu = evaluate_dataset(model, lums_val, ema_model=ema_model)
        # Checkpoint selection uses ONLY in-distribution validation % of Oracle
        sel_score = 0.5 * (m_tg["Pct_Oracle"] + m_lu["Pct_Oracle"])
        if sel_score > best_score:
            best_score = sel_score
            best_epoch = epoch
            best_state = {k: v.detach().cpu().clone() for k, v in model.state_dict().items()}
            best_ema_state = (
                {k: v.detach().cpu().clone() for k, v in ema_model.state_dict().items()}
                if ema_model is not None
                else None
            )
            best_val_metrics = {"tg-fal17-val": m_tg, "lums-fal17-val": m_lu}

        if epoch in (1, 5, 10, 15, 20, epochs):
            print(
                f"  [{variant} seed={seed}] ep={epoch:2d}/{epochs} "
                f"loss={np.mean(ep_losses):.3f} | "
                f"tg-val=%Oracle={m_tg['Pct_Oracle']:.1f}% (rand={m_tg['random_Pct_Oracle']:.1f}% heur={m_tg['heuristic_Pct_Oracle']:.1f}%) | "
                f"lums-val=%Oracle={m_lu['Pct_Oracle']:.1f}% (rand={m_lu['random_Pct_Oracle']:.1f}% heur={m_lu['heuristic_Pct_Oracle']:.1f}%) | "
                f"dR2={0.5*(m_tg['delta_R2']+m_lu['delta_R2']):.3f} zmin={min(m_tg['z_min_std'], m_lu['z_min_std']):.3f}",
                flush=True,
            )

    elapsed_s = time.perf_counter() - t0
    assert best_state is not None
    model.load_state_dict(best_state)
    if ema_model is not None and best_ema_state is not None:
        ema_model.load_state_dict(best_ema_state)

    return {
        "variant": variant,
        "seed": seed,
        "w_jepa": w_jepa,
        "w_vicreg": w_vicreg,
        "best_epoch": best_epoch,
        "best_val_pct_oracle": best_score,
        "train_time_s": elapsed_s,
        "model": model,
        "ema_model": ema_model,
        "model_state": best_state,
        "ema_state": best_ema_state,
        "val_metrics": best_val_metrics,
    }


def measure_inference_ms(model: LnsJepaNet, ds: GroupDataset) -> float:
    """Benchmark exact B=16 single-thread CPU latency (heads + acquisition)."""
    prev_threads = torch.get_num_threads()
    torch.set_num_threads(1)
    model.eval()
    n_s = ds.pre_nodes[0]
    m_s = ds.node_mask[0]
    a_s = ds.pre_adj[0]
    act_s = ds.act_feats[0]
    with torch.inference_mode():
        for _ in range(25):
            out = model(n_s, m_s, a_s, act_s, group_size=16)
            _ = compute_acquisition(out["heads"], lambda_cost=0.25)
        t0 = time.perf_counter()
        iters = 300
        for _ in range(iters):
            out = model(n_s, m_s, a_s, act_s, group_size=16)
            _ = compute_acquisition(out["heads"], lambda_cost=0.25)
        ms = (time.perf_counter() - t0) * 1000.0 / iters
    torch.set_num_threads(prev_threads)
    return float(ms)


def main() -> None:
    os.makedirs(CKPT_DIR, exist_ok=True)
    print("Loading train datasets (held-out eval-zeroshot kept strictly isolated until evaluation)...")
    tg_full = load_group_dataset("tg-fal17", TRAIN_FILES["tg-fal17"])
    lums_full = load_group_dataset("lums-fal17", TRAIN_FILES["lums-fal17"])
    tg_train, tg_val = split_trajectory_val(tg_full, val_frac=0.20)
    lums_train, lums_val = split_trajectory_val(lums_full, val_frac=0.20)
    print(
        f"Split summary: tg=({len(tg_train)} train, {len(tg_val)} val), "
        f"lums=({len(lums_train)} train, {len(lums_val)} val)"
    )

    configs = [
        ("jepa_lns", 1.0, 0.6),
        ("value_only_lns", 0.0, 0.0),
    ]
    seeds = [0, 1]

    all_runs: Dict[str, List[Dict[str, object]]] = {"jepa_lns": [], "value_only_lns": []}
    for variant, w_jepa, w_vicreg in configs:
        print(f"\n=== Training {variant} (w_jepa={w_jepa}, w_vicreg={w_vicreg}) ===")
        for seed in seeds:
            run = train_single_run(
                variant=variant,
                seed=seed,
                tg_train=tg_train,
                lums_train=lums_train,
                tg_val=tg_val,
                lums_val=lums_val,
                w_jepa=w_jepa,
                w_vicreg=w_vicreg,
                epochs=30,
                batch_groups_per_ds=8,
                lr=1.5e-3,
                weight_decay=5e-4,
            )
            ckpt_seed_path = os.path.join(CKPT_DIR, f"{variant}_seed{seed}.pt")
            torch.save(
                {
                    "variant": variant,
                    "seed": seed,
                    "w_jepa": w_jepa,
                    "w_vicreg": w_vicreg,
                    "best_epoch": run["best_epoch"],
                    "best_val_pct_oracle": run["best_val_pct_oracle"],
                    "model_state": run["model_state"],
                    "ema_state": run["ema_state"],
                },
                ckpt_seed_path,
            )
            all_runs[variant].append(run)

    # Select best checkpoint per variant strictly by in-dist val %Oracle
    best_runs: Dict[str, Dict[str, object]] = {}
    for variant, runs in all_runs.items():
        best = max(runs, key=lambda r: float(r["best_val_pct_oracle"]))
        best_runs[variant] = best
        best_path = os.path.join(CKPT_DIR, f"{variant}_best.pt")
        torch.save(
            {
                "variant": variant,
                "seed": best["seed"],
                "w_jepa": best["w_jepa"],
                "w_vicreg": best["w_vicreg"],
                "best_epoch": best["best_epoch"],
                "best_val_pct_oracle": best["best_val_pct_oracle"],
                "model_state": best["model_state"],
                "ema_state": best["ema_state"],
            },
            best_path,
        )
        print(f"Saved {best_path} (seed={best['seed']}, ep={best['best_epoch']}, val_%Oracle={best['best_val_pct_oracle']:.2f}%)")

    # Now evaluate strictly held-out zero-shot datasets + in-dist val
    zs_datasets = {name: load_group_dataset(name, path) for name, path in ZEROSHOT_FILES.items()}
    eval_sets = {
        "in-dist-val:tg-fal17": tg_val,
        "in-dist-val:lums-fal17": lums_val,
        "zeroshot:tg-spr18": zs_datasets["tg-spr18"],
        "zeroshot:lums-spr18": zs_datasets["lums-spr18"],
    }

    report: Dict[str, object] = {
        "train_split": {
            "tg-fal17_train_groups": len(tg_train),
            "tg-fal17_val_groups": len(tg_val),
            "lums-fal17_train_groups": len(lums_train),
            "lums-fal17_val_groups": len(lums_val),
        },
        "runs": {},
        "best_checkpoints": {},
        "eval_tables": {},
    }

    for variant, runs in all_runs.items():
        report["runs"][variant] = []
        for r in runs:
            r_eval = {
                ds_name: evaluate_dataset(r["model"], ds, ema_model=r["ema_model"])
                for ds_name, ds in eval_sets.items()
            }
            report["runs"][variant].append(
                {
                    "seed": r["seed"],
                    "best_epoch": r["best_epoch"],
                    "best_val_pct_oracle": r["best_val_pct_oracle"],
                    "train_time_s": r["train_time_s"],
                    "eval": r_eval,
                }
            )

    print("\n=== Offline Evaluation Table (Best Checkpoints selected strictly on In-Dist Val) ===")
    for ds_name, ds in eval_sets.items():
        m_jepa = evaluate_dataset(best_runs["jepa_lns"]["model"], ds, ema_model=best_runs["jepa_lns"]["ema_model"])
        m_val = evaluate_dataset(best_runs["value_only_lns"]["model"], ds, ema_model=best_runs["value_only_lns"]["ema_model"])
        report["eval_tables"][ds_name] = {"jepa_lns": m_jepa, "value_only_lns": m_val}

        print(f"\n[{ds_name}] groups={len(ds)} | Oracle={m_jepa['Oracle_Gain']:.2f} (PosRate={m_jepa['Oracle_PosRate']*100:.1f}%)")
        print(
            f"  random        : Top1_Gain={m_jepa['random_Top1_Gain']:7.2f} ({m_jepa['random_Pct_Oracle']:5.1f}%), "
            f"Gain/s={m_jepa['random_Top1_Gain_Per_Sec']:8.1f}, PosHit={m_jepa['random_PosHit@1']*100:4.1f}%, Feas={m_jepa['random_Feas@1']*100:4.1f}%"
        )
        print(
            f"  heuristic_top1: Top1_Gain={m_jepa['heuristic_Top1_Gain']:7.2f} ({m_jepa['heuristic_Pct_Oracle']:5.1f}%), "
            f"Gain/s={m_jepa['heuristic_Top1_Gain_Per_Sec']:8.1f}, PosHit={m_jepa['heuristic_PosHit@1']*100:4.1f}%, Feas={m_jepa['heuristic_Feas@1']*100:4.1f}%"
        )
        print(
            f"  value_only_lns: Top1_Gain={m_val['Top1_Gain']:7.2f} ({m_val['Pct_Oracle']:5.1f}%), "
            f"Gain/s(l=0)={m_val['Top1_Gain_Per_Sec']:8.1f}, Gain/s(l=.25)={m_val['costnorm_Top1_Gain_Per_Sec']:8.1f}, "
            f"PosHit={m_val['PosHit@1']*100:4.1f}%, Feas={m_val['Feas@1']*100:4.1f}%, costR2={m_val['cost_R2']:.3f}"
        )
        print(
            f"  jepa_lns      : Top1_Gain={m_jepa['Top1_Gain']:7.2f} ({m_jepa['Pct_Oracle']:5.1f}%), "
            f"Gain/s(l=0)={m_jepa['Top1_Gain_Per_Sec']:8.1f}, Gain/s(l=.25)={m_jepa['costnorm_Top1_Gain_Per_Sec']:8.1f}, "
            f"PosHit={m_jepa['PosHit@1']*100:4.1f}%, Feas={m_jepa['Feas@1']*100:4.1f}%, "
            f"dR2={m_jepa['delta_R2']:.3f}, z_min_std={m_jepa['z_min_std']:.3f}, costR2={m_jepa['cost_R2']:.3f}"
        )

    infer_ms = measure_inference_ms(best_runs["jepa_lns"]["model"], zs_datasets["tg-spr18"])
    report["best_checkpoints"] = {
        v: {
            "path": os.path.join(CKPT_DIR, f"{v}_best.pt"),
            "seed": best_runs[v]["seed"],
            "best_epoch": best_runs[v]["best_epoch"],
            "best_val_pct_oracle": best_runs[v]["best_val_pct_oracle"],
        }
        for v in ("jepa_lns", "value_only_lns")
    }
    report["infer_ms_b16_1thread"] = infer_ms

    # Offline Gate Check
    tg_zs = report["eval_tables"]["zeroshot:tg-spr18"]["jepa_lns"]
    lu_zs = report["eval_tables"]["zeroshot:lums-spr18"]["jepa_lns"]
    gate = {
        "tg_spr18_beats_random": tg_zs["Top1_Gain"] > tg_zs["random_Top1_Gain"],
        "tg_spr18_beats_heur": tg_zs["Top1_Gain"] > tg_zs["heuristic_Top1_Gain"],
        "lums_spr18_beats_random": lu_zs["Top1_Gain"] > lu_zs["random_Top1_Gain"],
        "lums_spr18_beats_heur": lu_zs["Top1_Gain"] > lu_zs["heuristic_Top1_Gain"],
        "tg_spr18_delta_R2_gt_0": tg_zs["delta_R2"] > 0.0,
        "lums_spr18_delta_R2_gt_0": lu_zs["delta_R2"] > 0.0,
        "tg_spr18_z_min_std_gt_025": tg_zs["z_min_std"] > 0.25,
        "lums_spr18_z_min_std_gt_025": lu_zs["z_min_std"] > 0.25,
        "infer_ms_lt_3": infer_ms < 3.0,
    }
    gate["ALL_PASS"] = all(gate.values())
    report["offline_gate"] = gate

    with open(REPORT_PATH, "w", encoding="utf-8") as f:
        json.dump(report, f, indent=2)

    print(f"\nB=16 CPU latency (threads=1): {infer_ms:.3f} ms")
    print(f"Offline Gate Check: {json.dumps(gate, indent=2)}")
    print(f"Saved report -> {REPORT_PATH}")


if __name__ == "__main__":
    main()
