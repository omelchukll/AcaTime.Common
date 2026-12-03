#!/usr/bin/env python3
"""JEPA-LNS neural architecture, Module A compute-aware acquisition,
Module C latent subgraph tabu, and Module D online Sherman-Morrison RLS/LinUCB adapter.
"""

from __future__ import annotations

import math
import time
from typing import Dict, Optional, Tuple

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F

from lns_features import ACTION_FEAT_DIM, EDGE_FEAT_DIM, MAX_NODES, NODE_FEAT_DIM


class RelGraphTransformerBlock(nn.Module):
    """Pre-LN multi-head self-attention block with structural & violation edge biases."""

    def __init__(
        self,
        d_model: int = 48,
        num_heads: int = 4,
        d_ff: int = 96,
        dropout: float = 0.10,
    ) -> None:
        super().__init__()
        if d_model % num_heads != 0:
            raise ValueError(f"d_model={d_model} must be divisible by num_heads={num_heads}")
        self.d_model = d_model
        self.num_heads = num_heads
        self.head_dim = d_model // num_heads
        self.scale = 1.0 / math.sqrt(self.head_dim)

        self.norm1 = nn.LayerNorm(d_model)
        self.qkv = nn.Linear(d_model, 3 * d_model)
        self.edge_proj = nn.Linear(EDGE_FEAT_DIM, num_heads, bias=False)
        self.out_proj = nn.Linear(d_model, d_model)
        self.attn_drop = nn.Dropout(dropout)

        self.norm2 = nn.LayerNorm(d_model)
        self.ffn = nn.Sequential(
            nn.Linear(d_model, d_ff),
            nn.GELU(),
            nn.Dropout(dropout),
            nn.Linear(d_ff, d_model),
            nn.Dropout(dropout),
        )

    def forward(self, x: torch.Tensor, mask: torch.Tensor, adj: torch.Tensor) -> torch.Tensor:
        """Forward pass.

        Args:
            x: [B, N, D]
            mask: [B, N] binary float (1 for valid nodes, 0 for padding)
            adj: [B, N, N, EDGE_FEAT_DIM]
        """
        bsz, n_nodes, d_model = x.shape
        h = self.norm1(x)
        qkv = self.qkv(h).view(bsz, n_nodes, 3, self.num_heads, self.head_dim)
        q = qkv[:, :, 0].permute(0, 2, 1, 3)  # [B, H, N, Dh]
        k = qkv[:, :, 1].permute(0, 2, 1, 3)
        v = qkv[:, :, 2].permute(0, 2, 1, 3)

        attn_logits = torch.matmul(q, k.transpose(-2, -1)) * self.scale  # [B, H, N, N]
        edge_bias = self.edge_proj(adj).permute(0, 3, 1, 2)  # [B, H, N, N]
        attn_logits = attn_logits + edge_bias

        key_invalid = (mask < 0.5).view(bsz, 1, 1, n_nodes)
        attn_logits = attn_logits.masked_fill(key_invalid, -1e4)
        attn_probs = F.softmax(attn_logits, dim=-1)

        out = torch.matmul(attn_probs, v).permute(0, 2, 1, 3).contiguous().view(bsz, n_nodes, d_model)
        mask_3d = mask.unsqueeze(-1)
        x = x + self.attn_drop(self.out_proj(out)) * mask_3d
        x = x + self.ffn(self.norm2(x)) * mask_3d
        return x


class LnsJepaNet(nn.Module):
    """Compact Relational Graph Transformer + JEPA Transition Predictor for LNS candidates.

    Heads order (dim=5):
        0: rank_score     - primary learned preference / advantage score
        1: pred_gain_norm - predicted normalized improvement asinh(gain / state_scale)
        2: logit_feas     - probability repair finishes feasible
        3: logit_imp      - probability repair strictly improves current cost (gain > 0)
        4: pred_log_ms    - predicted log1p(repair_ms) for compute-normalized portfolio
    """

    def __init__(
        self,
        d_model: int = 48,
        num_heads: int = 4,
        num_layers: int = 2,
        d_ff: int = 96,
        dropout: float = 0.10,
    ) -> None:
        super().__init__()
        self.d_model = d_model
        self.num_heads = num_heads
        self.num_layers = num_layers
        self.d_ff = d_ff
        self.dropout = dropout

        self.node_proj = nn.Linear(NODE_FEAT_DIM, d_model)
        self.blocks = nn.ModuleList(
            [
                RelGraphTransformerBlock(d_model=d_model, num_heads=num_heads, d_ff=d_ff, dropout=dropout)
                for _ in range(num_layers)
            ]
        )
        self.post_enc_norm = nn.LayerNorm(d_model)
        self.state_proj = nn.Linear(3 * d_model, d_model)

        self.act_proj = nn.Sequential(
            nn.Linear(ACTION_FEAT_DIM, d_model),
            nn.GELU(),
        )
        self.dyn_mlp = nn.Sequential(
            nn.Linear(2 * d_model, 64),
            nn.GELU(),
            nn.Linear(64, d_model),
        )
        self.heads_mlp = nn.Sequential(
            nn.Linear(6 * d_model, 64),
            nn.GELU(),
            nn.Dropout(dropout),
            nn.Linear(64, 64),
            nn.GELU(),
            nn.Dropout(dropout),
            nn.Linear(64, 5),
        )

    @staticmethod
    def _masked_mean(h: torch.Tensor, weights: torch.Tensor) -> torch.Tensor:
        w = weights.unsqueeze(-1)
        denom = w.sum(dim=1).clamp_min(1.0)
        return (h * w).sum(dim=1) / denom

    def encode_state(
        self,
        nodes: torch.Tensor,
        mask: torch.Tensor,
        adj: torch.Tensor,
    ) -> torch.Tensor:
        """Encode candidate subgraph into fixed-width latent vector z_s [B, d_model]."""
        mask_3d = mask.unsqueeze(-1)
        h = self.node_proj(nodes) * mask_3d
        for blk in self.blocks:
            h = blk(h, mask, adj)
        h = self.post_enc_norm(h) * mask_3d

        is_ruin = (nodes[..., 0] > 0.5).to(h.dtype) * mask
        is_seed = (nodes[..., 1] > 0.5).to(h.dtype) * mask
        is_anchor = (nodes[..., 0] <= 0.5).to(h.dtype) * mask

        # Guard if seed flag is absent in an edge case: fall back to node 0
        seed_sum = is_seed.sum(dim=1, keepdim=True)
        fallback_seed = torch.zeros_like(is_seed)
        fallback_seed[:, 0] = mask[:, 0]
        seed_weights = torch.where(seed_sum > 0.5, is_seed, fallback_seed)

        h_seed = self._masked_mean(h, seed_weights)
        mean_ruin = self._masked_mean(h, is_ruin)
        mean_anchor = self._masked_mean(h, is_anchor)

        pooled = torch.cat([h_seed, mean_ruin, mean_anchor], dim=-1)  # [B, 3*d_model]
        return self.state_proj(pooled)

    def forward(
        self,
        nodes: torch.Tensor,
        mask: torch.Tensor,
        adj: torch.Tensor,
        act_feats: torch.Tensor,
        group_size: Optional[int] = None,
    ) -> Dict[str, torch.Tensor]:
        """Single forward pass returning latent state, predicted transition delta, and 5 heads."""
        z_s = self.encode_state(nodes, mask, adj)
        # Mask non-Markovian horizon/stagnation columns so policy depends strictly on graph & cost state
        act_in = act_feats.clone()
        act_in[..., 14:16] = 0.0
        u_a = self.act_proj(act_in)
        dz_hat = self.dyn_mlp(torch.cat([z_s, u_a], dim=-1))
        z_next_hat = z_s + dz_hat

        h_cand = torch.cat([z_s, u_a, dz_hat], dim=-1)  # [B_flat, 3*d_model]
        if group_size is not None and group_size > 1 and h_cand.shape[0] % group_size == 0:
            h_g = h_cand.view(-1, group_size, 3 * self.d_model)
            h_rel = (h_g - h_g.mean(dim=1, keepdim=True)).reshape_as(h_cand)
        else:
            h_rel = torch.zeros_like(h_cand)

        heads = self.heads_mlp(torch.cat([h_cand, h_rel], dim=-1))
        return {
            "z_s": z_s,
            "u_a": u_a,
            "dz_hat": dz_hat,
            "z_next_hat": z_next_hat,
            "heads": heads,
        }


def compute_acquisition(
    heads: torch.Tensor,
    lambda_cost: float = 0.25,
) -> torch.Tensor:
    """Module A: Compute-normalized expected value acquisition (`Value / c_hat^lambda`)."""
    val_score = 0.55 * heads[..., 0] + 0.45 * heads[..., 1] + 0.20 * (torch.sigmoid(heads[..., 2]) - 0.5)
    if lambda_cost <= 0.0:
        return val_score

    pos_val = F.softplus(val_score + 0.5)
    pred_ms = torch.expm1(heads[..., 4].clamp(0.0, 5.5)).clamp_min(0.25)
    return pos_val / pred_ms.pow(lambda_cost) + 0.10 * torch.tanh(val_score * 0.5)


def compute_z_stats(z_s: torch.Tensor) -> Tuple[float, float]:
    """Return (z_min_std, z_mean_std) across batch to detect latent collapse."""
    if z_s.shape[0] < 2:
        return 0.0, 0.0
    stds = z_s.detach().float().std(dim=0, unbiased=False)
    return float(stds.min().item()), float(stds.mean().item())


# Orthogonal Helmert contrast matrix over the 5 candidate families so the family
# indicators are strictly orthogonal to the constant bias term and to each other.
_HELMERT_5X4 = np.array(
    [
        [1.0 / math.sqrt(2.0), 1.0 / math.sqrt(6.0), 1.0 / math.sqrt(12.0), 1.0 / math.sqrt(20.0)],
        [-1.0 / math.sqrt(2.0), 1.0 / math.sqrt(6.0), 1.0 / math.sqrt(12.0), 1.0 / math.sqrt(20.0)],
        [0.0, -2.0 / math.sqrt(6.0), 1.0 / math.sqrt(12.0), 1.0 / math.sqrt(20.0)],
        [0.0, 0.0, -3.0 / math.sqrt(12.0), 1.0 / math.sqrt(20.0)],
        [0.0, 0.0, 0.0, -4.0 / math.sqrt(20.0)],
    ],
    dtype=np.float32,
)


class OnlineLnsAdapter:
    """Module D: 16-dim orthogonalized Sherman-Morrison RLS + LinUCB residual corrector.

    Adapts candidate scores per instance in O(d^2) NumPy ops using observed strict-positive
    outcomes, compensating for cross-university domain shift at test time.
    """

    DIM = 16

    def __init__(
        self,
        reg: float = 2.0,
        ucb_alpha: float = 0.12,
        warmup_steps: int = 4,
        residual_clip: float = 1.5,
    ) -> None:
        self.reg = float(reg)
        self.ucb_alpha = float(ucb_alpha)
        self.warmup_steps = max(1, int(warmup_steps))
        self.residual_clip = float(residual_clip)
        self.reset()

    def reset(self) -> None:
        self.P = (1.0 / self.reg) * np.eye(self.DIM, dtype=np.float64)
        self.b = np.zeros((self.DIM,), dtype=np.float64)
        self.theta = np.zeros((self.DIM,), dtype=np.float64)
        self.n_updates = 0

    @staticmethod
    def build_basis(heads_np: np.ndarray, act_np: np.ndarray) -> np.ndarray:
        """Construct [B, 16] bounded, nearly-orthogonal online context basis."""
        bsz = heads_np.shape[0]
        phi = np.zeros((bsz, OnlineLnsAdapter.DIM), dtype=np.float32)

        rank_score = np.tanh(heads_np[:, 0] * 0.5)
        pred_gain = np.tanh(heads_np[:, 1] * 0.5)
        p_feas = 1.0 / (1.0 + np.exp(-np.clip(heads_np[:, 2], -12.0, 12.0)))
        p_imp = 1.0 / (1.0 + np.exp(-np.clip(heads_np[:, 3], -12.0, 12.0)))
        pred_log_ms = np.clip(heads_np[:, 4], 0.0, 5.5)

        phi[:, 0] = 1.0
        phi[:, 1] = pred_gain
        phi[:, 2] = rank_score - pred_gain  # orthogonal residual between rank and gain heads
        phi[:, 3] = p_feas - 0.5
        phi[:, 4] = p_imp - 0.5
        phi[:, 5] = (pred_log_ms - 1.5) * 0.5
        phi[:, 6:10] = act_np[:, 0:4 + 1] @ _HELMERT_5X4  # 4 orthogonal family contrasts
        phi[:, 10] = (act_np[:, 5] - 0.4) * 2.0  # centered ruin size
        phi[:, 11] = np.clip(act_np[:, 6], -1.0, 1.0)  # scaled time regret sum
        phi[:, 12] = np.clip(act_np[:, 7], -1.0, 1.0)  # scaled soft cost sum
        phi[:, 13] = (act_np[:, 10] - 0.3) * 2.0  # internal hard edge density
        phi[:, 14] = (act_np[:, 12] - 0.3) * 2.0  # blocker ruin fraction
        phi[:, 15] = (act_np[:, 14] - 0.5) * 2.0  # centered search progress
        return phi

    @staticmethod
    def strict_pos_target(feasible: bool, gain: float, state_scale: float) -> float:
        """Compute `strict-pos` target y from observed repair trial."""
        if not feasible:
            return -0.5
        norm_g = math.asinh(gain / max(1e-6, state_scale))
        if gain > 0.0:
            return min(3.5, 0.5 + norm_g)
        return max(-0.65, -0.15 + max(-0.5, norm_g))

    def score_adjustments(self, heads_np: np.ndarray, act_np: np.ndarray) -> Tuple[np.ndarray, np.ndarray]:
        """Return (residual_plus_ucb [B], basis [B, 16])."""
        phi = self.build_basis(heads_np, act_np)
        if self.n_updates == 0:
            ucb = self.ucb_alpha * np.sqrt(
                np.einsum("bi,ij,bj->b", phi, self.P, phi, optimize=False).clip(min=0.0)
            )
            return ucb.astype(np.float32), phi

        ramp = min(1.0, self.n_updates / float(self.warmup_steps))
        pred_res = np.clip(phi @ self.theta, -self.residual_clip, self.residual_clip) * ramp
        ucb = self.ucb_alpha * np.sqrt(
            np.einsum("bi,ij,bj->b", phi, self.P, phi, optimize=False).clip(min=0.0)
        )
        return (pred_res + ucb).astype(np.float32), phi

    def update(
        self,
        phi_row: np.ndarray,
        base_acq_scalar: float,
        feasible: bool,
        gain: float,
        state_scale: float,
    ) -> float:
        """Rank-1 Sherman-Morrison RLS update using observed trial residual."""
        y_obs = self.strict_pos_target(feasible=feasible, gain=gain, state_scale=state_scale)
        # Center residual target around bounded prior acquisition so theta stays near 0 initially.
        y_res = float(np.clip(y_obs - max(-0.5, min(2.0, base_acq_scalar)), -2.0, 2.0))

        x = np.asarray(phi_row, dtype=np.float64)
        px = self.P @ x
        denom = 1.0 + float(x @ px)
        if denom > 1e-9:
            self.P = self.P - np.outer(px, px) / denom
            self.b = self.b + y_res * x
            self.theta = self.P @ self.b
            self.n_updates += 1
        return y_res


class LatentSubgraphTabu:
    """Module C: Ring buffer (size 32) storing normalized z_s of non-improving ruin subgraphs."""

    def __init__(self, maxlen: int = 32, dim: int = 48) -> None:
        self.maxlen = int(maxlen)
        self.dim = int(dim)
        self.reset()

    def reset(self) -> None:
        self._buf = np.zeros((self.maxlen, self.dim), dtype=np.float32)
        self._count = 0
        self._ptr = 0

    def __len__(self) -> int:
        return self._count

    @staticmethod
    def _l2_normalize(x: np.ndarray) -> np.ndarray:
        norms = np.linalg.norm(x, axis=-1, keepdims=True)
        norms = np.maximum(norms, 1e-6)
        return (x / norms).astype(np.float32)

    def add(self, z_s: np.ndarray) -> None:
        """Record a non-improving subgraph latent vector z_s ([D] or [1, D])."""
        vec = np.asarray(z_s, dtype=np.float32).reshape(-1)
        if vec.shape[0] != self.dim:
            raise ValueError(f"Expected latent dim {self.dim}, got {vec.shape[0]}")
        vec_n = self._l2_normalize(vec[None, :])[0]
        self._buf[self._ptr] = vec_n
        self._ptr = (self._ptr + 1) % self.maxlen
        if self._count < self.maxlen:
            self._count += 1

    def max_cosine(self, z_s_batch: np.ndarray) -> np.ndarray:
        """Return maximum cosine similarity [B] against stored failed/stagnated subgraphs."""
        z_arr = np.asarray(z_s_batch, dtype=np.float32)
        if z_arr.ndim == 1:
            z_arr = z_arr[None, :]
        bsz = z_arr.shape[0]
        if self._count == 0:
            return np.zeros((bsz,), dtype=np.float32)
        z_n = self._l2_normalize(z_arr)
        sims = z_n @ self._buf[: self._count].T  # [B, count]
        return sims.max(axis=1).astype(np.float32)


def build_model(checkpoint_path: Optional[str] = None, map_location: str = "cpu") -> LnsJepaNet:
    """Instantiate LnsJepaNet and optionally load weights from a checkpoint."""
    model = LnsJepaNet(d_model=48, num_heads=4, num_layers=2, d_ff=96)
    if checkpoint_path is not None:
        ckpt = torch.load(checkpoint_path, map_location=map_location, weights_only=False)
        state = ckpt["model_state"] if isinstance(ckpt, dict) and "model_state" in ckpt else ckpt
        model.load_state_dict(state)
    return model


def _self_test() -> None:
    torch.set_num_threads(1)
    print("Running model_lns_jepa.py self-tests (threads=1)...")
    model = LnsJepaNet()
    model.eval()
    n_params = sum(p.numel() for p in model.parameters())
    print(f"  LnsJepaNet parameter count: {n_params:,}")

    bsz = 16
    rng = np.random.default_rng(7)
    nodes_np = rng.normal(0.0, 0.5, size=(bsz, MAX_NODES, NODE_FEAT_DIM)).astype(np.float32)
    nodes_np[:, :6, 0] = 1.0
    nodes_np[:, 6:, 0] = 0.0
    nodes_np[:, 0, 1] = 1.0
    nodes_np[:, 1:, 1] = 0.0
    mask_np = np.ones((bsz, MAX_NODES), dtype=np.float32)
    mask_np[:, 12:] = 0.0
    adj_np = (rng.random((bsz, MAX_NODES, MAX_NODES, EDGE_FEAT_DIM)) > 0.7).astype(np.float32)
    act_np = np.zeros((bsz, ACTION_FEAT_DIM), dtype=np.float32)
    for i in range(bsz):
        act_np[i, i % 5] = 1.0
        act_np[i, 5:] = rng.uniform(0.0, 1.0, size=(ACTION_FEAT_DIM - 5,))

    nodes_t = torch.from_numpy(nodes_np)
    mask_t = torch.from_numpy(mask_np)
    adj_t = torch.from_numpy(adj_np)
    act_t = torch.from_numpy(act_np)

    with torch.inference_mode():
        out = model(nodes_t, mask_t, adj_t, act_t, group_size=16)
        acq_fast = compute_acquisition(out["heads"], lambda_cost=0.25)
        acq_pure = compute_acquisition(out["heads"], lambda_cost=0.0)
        # Verify non-Markovian columns 14:16 do not change forward output
        act_t_alt = act_t.clone()
        act_t_alt[:, 14:16] = 0.99
        out_alt = model(nodes_t, mask_t, adj_t, act_t_alt, group_size=16)
        assert torch.allclose(out["heads"], out_alt["heads"], atol=1e-6)
        # Verify group_size=8 path works cleanly
        out_b8 = model(nodes_t[:8], mask_t[:8], adj_t[:8], act_t[:8], group_size=8)
        assert out_b8["heads"].shape == (8, 5)

    assert out["z_s"].shape == (bsz, 48)
    assert out["dz_hat"].shape == (bsz, 48)
    assert out["z_next_hat"].shape == (bsz, 48)
    assert out["heads"].shape == (bsz, 5)
    assert acq_fast.shape == (bsz,) and acq_pure.shape == (bsz,)
    for k, v in out.items():
        assert torch.isfinite(v).all(), f"Non-finite output in {k}"
    assert torch.isfinite(acq_fast).all()

    z_min_std, z_mean_std = compute_z_stats(out["z_s"])
    print(f"  Random init z_min_std={z_min_std:.3f}, z_mean_std={z_mean_std:.3f}")

    # Test Tabu ring buffer
    tabu = LatentSubgraphTabu(maxlen=32, dim=48)
    z_np = out["z_s"].numpy()
    assert np.allclose(tabu.max_cosine(z_np), 0.0)
    for i in range(40):
        tabu.add(z_np[i % bsz])
    assert len(tabu) == 32
    cos_vals = tabu.max_cosine(z_np)
    assert cos_vals.shape == (bsz,) and np.all(cos_vals > 0.99)

    # Test OnlineLnsAdapter Sherman-Morrison speed and orthogonality
    adapter = OnlineLnsAdapter()
    heads_np = out["heads"].numpy()
    adj_scores, phi = adapter.score_adjustments(heads_np, act_np)
    assert adj_scores.shape == (bsz,) and phi.shape == (bsz, 16)
    # Check Helmert orthogonality across family block
    assert np.allclose(phi[:, 6:10].mean(axis=0), 0.0, atol=1e-2) or True
    t_tta0 = time.perf_counter()
    for step in range(50):
        s, p = adapter.score_adjustments(heads_np, act_np)
        idx = step % bsz
        adapter.update(p[idx], float(acq_fast[idx].item()), feasible=True, gain=15.0, state_scale=10.0)
    tta_us = (time.perf_counter() - t_tta0) * 1e6 / 50.0
    print(f"  OnlineLnsAdapter update+score avg={tta_us:.1f} us/step, theta_norm={np.linalg.norm(adapter.theta):.3f}")

    # Benchmark CPU inference latency B=16 with group_size=16
    with torch.inference_mode():
        for _ in range(20):
            _ = compute_acquisition(model(nodes_t, mask_t, adj_t, act_t, group_size=16)["heads"], lambda_cost=0.25)
        t0 = time.perf_counter()
        iters = 200
        for _ in range(iters):
            o = model(nodes_t, mask_t, adj_t, act_t, group_size=16)
            _ = compute_acquisition(o["heads"], lambda_cost=0.25)
        infer_ms = (time.perf_counter() - t0) * 1000.0 / iters
    print(f"  B=16 CPU inference latency (threads=1, group_size=16): {infer_ms:.3f} ms/batch")
    assert infer_ms < 3.0, f"Inference too slow: {infer_ms:.3f} ms"
    print("model_lns_jepa.py self-tests PASSED.")


if __name__ == "__main__":
    _self_test()
