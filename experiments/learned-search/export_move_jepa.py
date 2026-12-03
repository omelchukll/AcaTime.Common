#!/usr/bin/env python3
"""Export Stage 3b/3c MoveJevJepaNetV2 or MoveJevJepaNetV3 weights to JSON + golden parity fixture."""

from __future__ import annotations

import argparse
import glob
import json
import os
import sys
from typing import Any, Dict, List

import numpy as np
import torch

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import train_move_jepa_v2 as m2
import train_move_jepa_v3 as m3


def linear_dict(layer: torch.nn.Linear) -> Dict[str, Any]:
    return {
        "w": layer.weight.detach().cpu().to(torch.float32).tolist(),
        "b": layer.bias.detach().cpu().to(torch.float32).tolist(),
    }


def ln_dict(layer: torch.nn.LayerNorm) -> Dict[str, Any]:
    return {
        "w": layer.weight.detach().cpu().to(torch.float32).tolist(),
        "b": layer.bias.detach().cpu().to(torch.float32).tolist(),
    }


def load_raw_groups_index(data_dir: str, pattern: str) -> List[Dict[str, Any]]:
    out: List[Dict[str, Any]] = []
    for path in sorted(glob.glob(os.path.join(data_dir, pattern))):
        with open(path, "r", encoding="utf-8") as fh:
            for line in fh:
                out.append(json.loads(line))
    return out


def select_diverse_indices(ds: m2.MoveDatasetV2, count: int = 10) -> List[int]:
    """Deterministically picks diverse groups covering M in [2, 16] and K in [2, 12]."""
    cands = []
    for g in range(ds.num_groups):
        m_nodes = int(ds.node_mask[g].sum())
        k_cands = int(ds.cand_end[g] - ds.cand_start[g])
        if k_cands >= 2 and m_nodes >= 2:
            s, e = int(ds.cand_start[g]), int(ds.cand_end[g])
            has_feas_and_infeas = bool(ds.feasible[s:e].any() and (~ds.feasible[s:e]).any())
            cands.append((m_nodes, k_cands, has_feas_and_infeas, g))

    # Pick stratified indices spread across sorted (m_nodes, k_cands) plus at least 2 mixed feasibility groups.
    cands.sort(key=lambda x: (x[0], x[1], x[3]))
    chosen: List[int] = []
    used = set()
    mixed = [x for x in cands if x[2]]
    if mixed:
        for idx in (0, len(mixed) // 2, len(mixed) - 1):
            g = mixed[idx][3]
            if g not in used:
                chosen.append(g)
                used.add(g)

    step = max(1, len(cands) // count)
    pos = 0
    while len(chosen) < count and pos < len(cands):
        g = cands[pos][3]
        if g not in used:
            chosen.append(g)
            used.add(g)
        pos += step
    pos = 0
    while len(chosen) < count and pos < len(cands):
        g = cands[pos][3]
        if g not in used:
            chosen.append(g)
            used.add(g)
        pos += 1
    return sorted(chosen[:count])


def main() -> None:
    parser = argparse.ArgumentParser(description="Export MoveJevJepa v2 (6-head) or v3 (7-head) model to C# JSON.")
    parser.add_argument("--version", choices=("v2", "v3"), default="v2")
    parser.add_argument("--ckpt", default=None)
    parser.add_argument("--out-model", default=None)
    parser.add_argument("--out-parity", default=None)
    parser.add_argument("--data-dir", default=None)
    parser.add_argument("--parity-count", type=int, default=10)
    args = parser.parse_args()

    repo_root = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))
    data_dir = args.data_dir or os.path.join(repo_root, "experiments", "learned-search", "data", "move-transitions-v1")

    if args.version == "v2":
        ckpt_path = args.ckpt or os.path.join(
            repo_root, "experiments", "learned-search", "data", "move-jepa-v2-checkpoints", "jev_jepa_v2_best.pt"
        )
        out_model_path = args.out_model or os.path.join(
            repo_root, "experiments", "learned-search", "data", "move-jepa-v2-model.json"
        )
        out_parity_path = args.out_parity or os.path.join(
            repo_root, "experiments", "learned-search", "data", "move-jepa-v2-parity.json"
        )
        net: Any = m2.MoveJevJepaNetV2()
        schema_ver = "move-jepa-v2"
        num_heads = 6
    else:
        ckpt_path = args.ckpt or os.path.join(
            repo_root, "experiments", "learned-search", "data", "move-jepa-v3-checkpoints", "jev_jepa_v3_best.pt"
        )
        out_model_path = args.out_model or os.path.join(
            repo_root, "experiments", "learned-search", "data", "move-jepa-v3-model.json"
        )
        out_parity_path = args.out_parity or os.path.join(
            repo_root, "experiments", "learned-search", "data", "move-jepa-v3-parity.json"
        )
        net = m3.MoveJevJepaNetV3()
        schema_ver = "move-jepa-v3"
        num_heads = 7

    ckpt = torch.load(ckpt_path, map_location="cpu", weights_only=False)
    net.load_state_dict(ckpt["state_dict"])
    net.eval()

    enc = net.encoder
    pred = net.predictor
    weights_payload = {
        "encoder": {
            "in_proj": linear_dict(enc.in_proj),
            "in_ln": ln_dict(enc.in_ln),
            "blocks": [
                {
                    "ln1": ln_dict(blk.ln1),
                    "q_proj": linear_dict(blk.q_proj),
                    "k_proj": linear_dict(blk.k_proj),
                    "v_proj": linear_dict(blk.v_proj),
                    "out_proj": linear_dict(blk.out_proj),
                    "same_day_bias": blk.same_day_bias.detach().cpu().to(torch.float32).tolist(),
                    "ln2": ln_dict(blk.ln2),
                    "ff1": linear_dict(blk.ff1),
                    "ff2": linear_dict(blk.ff2),
                }
                for blk in enc.blocks
            ],
            "final_ln": ln_dict(enc.final_ln),
            "state_proj": linear_dict(enc.state_proj),
        },
        "predictor": {
            "k_proj": linear_dict(pred.k_proj),
            "v_proj": linear_dict(pred.v_proj),
            "act_proj": linear_dict(pred.act_proj),
            "q_proj": linear_dict(pred.q_proj),
            "o_proj": linear_dict(pred.o_proj),
            "rel_bias": pred.rel_bias.detach().cpu().to(torch.float32).tolist(),
            "dyn_fc1": linear_dict(pred.dyn_fc1),
            "dyn_fc2": linear_dict(pred.dyn_fc2),
        },
        "value": {
            "fc1": linear_dict(net.value_fc1),
            "fc2": linear_dict(net.value_fc2),
            "out": linear_dict(net.value_out),
        },
    }

    # Count only online weights (target_encoder intentionally excluded from runtime export).
    n_online_params = (
        sum(p.numel() for p in net.encoder.parameters())
        + sum(p.numel() for p in net.predictor.parameters())
        + sum(p.numel() for p in net.value_fc1.parameters())
        + sum(p.numel() for p in net.value_fc2.parameters())
        + sum(p.numel() for p in net.value_out.parameters())
    )

    default_pw = {
        "rank_d1": 0.5,
        "pred_d1": 1.0,
        "nonneg": 0.5,
        "log_p_feas": 2.0,
        "rank_d12": 0.5,
        "pred_d12_sum": 1.0,
    }
    meta_doc = ckpt.get("meta", {}) or {}
    meta_pw = meta_doc.get("policy_weights") or {}
    pw = {k: float(meta_pw.get(k, v)) for k, v in default_pw.items()}

    model_doc = {
        "schema_version": schema_ver,
        "config": {
            "d_model": 48,
            "n_heads": 4,
            "d_ff": 96,
            "n_layers": 2,
            "node_feat_dim": 20,
            "raw_action_dim": 22,
            "inv_action_dim": 25,
            "max_nodes": 16,
            "num_heads_out": num_heads,
            "ln_eps": 1e-5,
            "online_param_count": int(n_online_params),
        },
        "policy_weights": pw,
        "meta": meta_doc,
        "weights": weights_payload,
    }

    # Sanity-check zero NaNs/Infs in exported weights.
    def assert_finite(obj: Any, path: str = "") -> None:
        if isinstance(obj, dict):
            for k, v in obj.items():
                assert_finite(v, f"{path}.{k}")
        elif isinstance(obj, list):
            for idx, v in enumerate(obj):
                assert_finite(v, f"{path}[{idx}]")
        elif isinstance(obj, (float, int)):
            if not np.isfinite(obj):
                raise ValueError(f"Non-finite value at {path}: {obj}")

    assert_finite(weights_payload, "weights")
    os.makedirs(os.path.dirname(os.path.abspath(out_model_path)), exist_ok=True)
    with open(out_model_path, "w", encoding="utf-8") as fh:
        json.dump(model_doc, fh)

    # Export golden parity fixture using raw pre_nodes & raw actions directly from JSONL.
    ds1 = m2.load_dataset_v2(data_dir, "inst1-s*.jsonl", "inst1")
    ds3 = m2.load_dataset_v2(data_dir, "inst2-s3-s*.jsonl", "inst2-s3")
    raw1 = load_raw_groups_index(data_dir, "inst1-s*.jsonl")
    raw3 = load_raw_groups_index(data_dir, "inst2-s3-s*.jsonl")

    packed1 = m2.pack_dataset_tensors_v2(ds1, torch.device("cpu"))
    packed3 = m2.pack_dataset_tensors_v2(ds3, torch.device("cpu"))

    sel1 = select_diverse_indices(ds1, count=args.parity_count)
    sel3 = select_diverse_indices(ds3, count=args.parity_count)

    fixture_groups = []
    for ds_name, ds, raw_list, packed, idxs in (
        ("inst1", ds1, raw1, packed1, sel1),
        ("inst2-s3", ds3, raw3, packed3, sel3),
    ):
        for g in idxs:
            rec = raw_list[g]
            m_nodes = len(rec["pre_nodes"])
            k_cands = len(rec["candidates"])
            s, e = int(ds.cand_start[g]), int(ds.cand_end[g])
            assert m_nodes == int(ds.node_mask[g].sum())
            assert k_cands == e - s

            with torch.no_grad():
                pre_t = packed.pre_nodes[g : g + 1, :m_nodes, :]
                mask_t = packed.node_mask[g : g + 1, :m_nodes]
                sd_t = packed.pre_same_day[g : g + 1, :m_nodes, :m_nodes]
                act_t = packed.actions[g : g + 1, :k_cands, :]
                md_t = packed.match_day[g : g + 1, :k_cands, :m_nodes]
                ms_t = packed.match_slot[g : g + 1, :k_cands, :m_nodes]
                heads_t, z_s_t, _, dz_hat_t = net.forward_candidates(pre_t, mask_t, sd_t, act_t, md_t, ms_t)

            heads_np = heads_t[0].cpu().to(torch.float32).numpy()
            z_s_np = z_s_t[0].cpu().to(torch.float32).numpy()
            dz_norms_np = np.linalg.norm(dz_hat_t[0].cpu().to(torch.float32).numpy(), axis=-1)
            p_feas = 1.0 / (1.0 + np.exp(-np.clip(heads_np[:, 4], -20.0, 20.0)))
            log_pf = np.log(np.clip(p_feas, 1e-4, 1.0))
            score_d1 = (
                pw["rank_d1"] * heads_np[:, 0]
                + pw["pred_d1"] * heads_np[:, 2]
                + pw["nonneg"] * heads_np[:, 5]
                + pw["log_p_feas"] * log_pf
            ).astype(np.float32)
            score_d12 = (
                pw["rank_d12"] * heads_np[:, 1]
                + pw["pred_d12_sum"] * (heads_np[:, 2] + heads_np[:, 3])
                + pw["log_p_feas"] * log_pf
            ).astype(np.float32)

            order_d1 = np.argsort(-score_d1, kind="mergesort").tolist()
            entry_doc: Dict[str, Any] = {
                "dataset": ds_name,
                "run_id": rec["run_id"],
                "group_idx": int(g),
                "m_nodes": m_nodes,
                "k_cands": k_cands,
                "pre_nodes_raw": rec["pre_nodes"],
                "actions_raw": [c["action"] for c in rec["candidates"]],
                "expected_z_s": z_s_np.tolist(),
                "expected_heads": heads_np.tolist(),
                "expected_score_d1": score_d1.tolist(),
                "expected_score_d12": score_d12.tolist(),
                "expected_top1_d1": int(order_d1[0]),
                "expected_top3_d1": [int(i) for i in order_d1[: min(3, len(order_d1))]],
            }
            if args.version == "v3":
                entry_doc["expected_dz_hat_norm"] = dz_norms_np.tolist()
            fixture_groups.append(entry_doc)

    os.makedirs(os.path.dirname(os.path.abspath(out_parity_path)), exist_ok=True)
    with open(out_parity_path, "w", encoding="utf-8") as fh:
        json.dump({"schema_version": f"{schema_ver}-parity", "groups": fixture_groups}, fh)

    print(
        f"Exported {out_model_path} ({schema_ver}, {os.path.getsize(out_model_path) / 1024:.1f} KB, "
        f"{n_online_params} online float params) and {out_parity_path} "
        f"({len(fixture_groups)} groups, M={[g['m_nodes'] for g in fixture_groups]}, K={[g['k_cands'] for g in fixture_groups]})"
    )


if __name__ == "__main__":
    main()
