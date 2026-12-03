#!/usr/bin/env python3
"""Collect multi-university LNS transition groups for JEPA-LNS training & zero-shot eval.

Outputs under `experiments/learned-search/data/lns-jepa/transitions/`:
  - `train/tg-fal17.pt`         (440 groups = 7,040 transitions)
  - `train/lums-fal17.pt`       (440 groups = 7,040 transitions)
  - `eval-zeroshot/tg-spr18.pt` (300 groups = 4,800 transitions)
  - `eval-zeroshot/lums-spr18.pt` (200 groups = 3,200 transitions)
  - `summary.json`

Sign convention:
  `gain = before_cost - after_cost = -delta_cost` (positive `gain > 0` means improvement!).
"""

from __future__ import annotations

import json
import os
import random
import statistics
import time
from typing import Dict, List, Tuple

import numpy as np
import torch

from lns_env import LnsEnv
from lns_features import (
    ACTION_FEAT_DIM,
    EDGE_FEAT_DIM,
    FAMILY_INDEX,
    MAX_NODES,
    NODE_FEAT_DIM,
    SCHEMA_VERSION,
    extract_batch_features,
    extract_post_subgraph_on_nodes,
)

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "..", ".."))
OUT_BASE = os.path.join(ROOT, "experiments", "learned-search", "data", "lns-jepa", "transitions")


COLLECTION_PLAN: Dict[str, Dict] = {
    "train": {
        "tg-fal17": [
            ("cold", "itc2019-benchmark/out/tg-fal17/meta.json", "itc2019-benchmark/out/tg-fal17/sol-localsearch-full.json", 0, 120),
            ("cold", "itc2019-benchmark/out/tg-fal17/meta.json", "itc2019-benchmark/out/tg-fal17/sol-localsearch-full.json", 1, 120),
            ("mid",  "itc2019-benchmark/out/tg-fal17/meta.json", "itc2019-benchmark/out/tg-fal17/sol-cost-optimized-11450.json", 2, 100),
            ("mid",  "itc2019-benchmark/out/tg-fal17/meta.json", "itc2019-benchmark/out/tg-fal17/sol-cost-optimized-11450.json", 3, 100),
        ],
        "lums-fal17": [
            ("cold", "itc2019-benchmark/out/lums-fal17/meta.json", "itc2019-benchmark/out/lums-fal17/test/sol-ls-60.json", 0, 120),
            ("cold", "itc2019-benchmark/out/lums-fal17/meta.json", "itc2019-benchmark/out/lums-fal17/test/sol-ls-60.json", 1, 120),
            ("warm", "itc2019-benchmark/out/lums-fal17/meta.json", "itc2019-benchmark/out/lums-fal17/seed/lns-300-fb-sol.json", 2, 100),
            ("warm", "itc2019-benchmark/out/lums-fal17/meta.json", "itc2019-benchmark/out/lums-fal17/seed/lns-300-fb-sol.json", 3, 100),
        ],
    },
    "eval-zeroshot": {
        "tg-spr18": [
            ("cold", "itc2019-benchmark/out/tg-spr18/meta.json", "itc2019-benchmark/out/tg-spr18/test/sol-ls-fixed.json", 0, 100),
            ("cold", "itc2019-benchmark/out/tg-spr18/meta.json", "itc2019-benchmark/out/tg-spr18/test/sol-ls-fixed.json", 1, 100),
            ("warm", "itc2019-benchmark/out/tg-spr18/meta.json", "itc2019-benchmark/out/tg-spr18/seed-23148-sol.json", 2, 100),
        ],
        "lums-spr18": [
            ("cold", "itc2019-benchmark/out/lums-spr18/meta.json", "itc2019-benchmark/out/lums-spr18/test/sol-fb-120.json", 0, 100),
            ("cold", "itc2019-benchmark/out/lums-spr18/meta.json", "itc2019-benchmark/out/lums-spr18/test/sol-fb-120.json", 1, 100),
        ],
    },
}


def collect_instance(split: str, ds: str, runs: List[Tuple[str, str, str, int, int]]) -> dict:
    num_cands = 16
    pre_nodes_all: List[np.ndarray] = []
    post_nodes_all: List[np.ndarray] = []
    node_mask_all: List[np.ndarray] = []
    pre_adj_all: List[np.ndarray] = []
    post_adj_all: List[np.ndarray] = []
    act_feats_all: List[np.ndarray] = []
    feasible_all: List[np.ndarray] = []
    has_post_all: List[np.ndarray] = []
    gain_all: List[np.ndarray] = []
    delta_time_all: List[np.ndarray] = []
    delta_soft_all: List[np.ndarray] = []
    repair_us_all: List[np.ndarray] = []
    n_changed_all: List[np.ndarray] = []
    family_id_all: List[np.ndarray] = []
    heur_score_all: List[np.ndarray] = []
    state_scale_all: List[float] = []
    cur_cost_all: List[int] = []
    seed_all: List[int] = []
    step_all: List[int] = []

    t_inst = time.perf_counter()
    feat_ms_samples: List[float] = []

    for tag, meta_rel, sol_rel, seed_id, n_steps in runs:
        env = LnsEnv(os.path.join(ROOT, meta_rel), os.path.join(ROOT, sol_rel))
        rng = random.Random(1000 * seed_id + sum(ord(c) for c in ds))
        traj_mode = "epsilon_oracle" if (seed_id % 2 == 0) else "baseline_like"
        stagnation = 0
        t_run = time.perf_counter()

        for step in range(n_steps):
            cands = env.propose_candidates(rng, num_candidates=num_cands, ruin_min=4, ruin_max=10)
            step_frac = step / float(max(1, n_steps - 1))
            stag_norm = min(1.0, stagnation / 30.0)

            tf0 = time.perf_counter()
            pre_n, n_mask, pre_a, act_f, scale, nodes_ids_list = extract_batch_features(
                env, cands, step_frac, stag_norm
            )
            feat_ms_samples.append((time.perf_counter() - tf0) * 1000.0)

            post_n = pre_n.copy()
            post_a = pre_a.copy()
            feas = np.zeros((num_cands,), dtype=np.bool_)
            has_post = np.zeros((num_cands,), dtype=np.bool_)
            gains = np.zeros((num_cands,), dtype=np.float32)
            d_time = np.zeros((num_cands,), dtype=np.float32)
            d_soft = np.zeros((num_cands,), dtype=np.float32)
            rep_us = np.zeros((num_cands,), dtype=np.float32)
            n_chg = np.zeros((num_cands,), dtype=np.int32)
            fam_id = np.array([FAMILY_INDEX[c.kind] for c in cands], dtype=np.int64)
            h_sc = np.array([c.heur_score for c in cands], dtype=np.float32)
            chosen_maps: List[Dict[int, int] | None] = [None] * num_cands

            t_cost_before = env.time_total * env.w_time
            s_cost_before = env.soft_total * env.w_dist

            for k, cand in enumerate(cands):
                res = env.evaluate_destroy_trial(cand.classes, rng, cand_cap=40, repair_mode="smart3", commit=False)
                rep_us[k] = float(res.repair_us)
                if not res.feasible or res.chosen_map is None:
                    continue
                feas[k] = True
                gains[k] = float(-res.delta_cost)
                n_chg[k] = int(res.n_changed)
                chosen_maps[k] = res.chosen_map

                if res.n_changed > 0:
                    old_map = {i: int(env.pb.chosen[i]) for i in res.chosen_map}
                    env.apply_chosen_map(res.chosen_map, update_best=False)
                    dt_k = float(t_cost_before - env.time_total * env.w_time)
                    ds_k = float(s_cost_before - env.soft_total * env.w_dist)
                    assert abs((dt_k + ds_k) - gains[k]) < 1e-3, f"delta split mismatch {dt_k}+{ds_k} != {gains[k]}"
                    d_time[k] = dt_k
                    d_soft[k] = ds_k
                    p_nf, p_ad = extract_post_subgraph_on_nodes(
                        env, nodes_ids_list[k], cand, scale
                    )
                    post_n[k] = p_nf
                    post_a[k] = p_ad
                    has_post[k] = True
                    env.apply_chosen_map(old_map, update_best=False)

            if (step + 1) % 20 == 0:
                assert env.verify_incremental_cost() == 0

            pre_nodes_all.append(pre_n)
            post_nodes_all.append(post_n)
            node_mask_all.append(n_mask)
            pre_adj_all.append(pre_a)
            post_adj_all.append(post_a)
            act_feats_all.append(act_f)
            feasible_all.append(feas)
            has_post_all.append(has_post)
            gain_all.append(gains)
            delta_time_all.append(d_time)
            delta_soft_all.append(d_soft)
            repair_us_all.append(rep_us)
            n_changed_all.append(n_chg)
            family_id_all.append(fam_id)
            heur_score_all.append(h_sc)
            state_scale_all.append(float(scale))
            cur_cost_all.append(int(env.cur_cost))
            seed_all.append(int(seed_id))
            step_all.append(int(step))

            # Advance state trajectory
            pick_idx = -1
            if traj_mode == "epsilon_oracle":
                imp = [k for k in range(num_cands) if feas[k] and gains[k] > 0.0]
                if imp:
                    if rng.random() < 0.5:
                        pick_idx = max(imp, key=lambda k: float(gains[k]))
                    else:
                        pick_idx = rng.choice(imp)
                else:
                    feas_idx = [k for k in range(num_cands) if feas[k]]
                    if feas_idx and rng.random() < 0.02:
                        pick_idx = rng.choice(feas_idx)
            else:
                cand_k = rng.randrange(num_cands)
                if feas[cand_k] and (gains[cand_k] > 0.0 or rng.random() < 0.02):
                    pick_idx = cand_k

            if pick_idx >= 0 and chosen_maps[pick_idx] is not None:
                applied_delta = env.apply_chosen_map(chosen_maps[pick_idx], update_best=True)
                stagnation = 0 if applied_delta < 0 else (stagnation + 1)
            else:
                stagnation += 1

        assert env.verify_incremental_cost() == 0
        print(
            f"  [{split}/{ds}] {tag:4s} seed={seed_id} ({traj_mode:14s}) steps={n_steps} "
            f"{env.init_cost} -> {env.cur_cost} (best={env.best_cost}) in {time.perf_counter()-t_run:.1f}s",
            flush=True,
        )

    bundle = {
        "schema_version": SCHEMA_VERSION,
        "dataset": ds,
        "split": split,
        "sign_convention": "gain = before_cost - after_cost = -delta_cost (>0 is improvement)",
        "pre_nodes": torch.from_numpy(np.stack(pre_nodes_all, axis=0)).float(),
        "post_nodes": torch.from_numpy(np.stack(post_nodes_all, axis=0)).float(),
        "node_mask": torch.from_numpy(np.stack(node_mask_all, axis=0)).float(),
        "pre_adj": torch.from_numpy(np.stack(pre_adj_all, axis=0)).float(),
        "post_adj": torch.from_numpy(np.stack(post_adj_all, axis=0)).float(),
        "act_feats": torch.from_numpy(np.stack(act_feats_all, axis=0)).float(),
        "feasible": torch.from_numpy(np.stack(feasible_all, axis=0)).bool(),
        "has_post": torch.from_numpy(np.stack(has_post_all, axis=0)).bool(),
        "gain": torch.from_numpy(np.stack(gain_all, axis=0)).float(),
        "delta_time": torch.from_numpy(np.stack(delta_time_all, axis=0)).float(),
        "delta_soft": torch.from_numpy(np.stack(delta_soft_all, axis=0)).float(),
        "repair_us": torch.from_numpy(np.stack(repair_us_all, axis=0)).float(),
        "n_changed": torch.from_numpy(np.stack(n_changed_all, axis=0)).int(),
        "family_id": torch.from_numpy(np.stack(family_id_all, axis=0)).long(),
        "heur_score": torch.from_numpy(np.stack(heur_score_all, axis=0)).float(),
        "state_scale": torch.tensor(state_scale_all, dtype=torch.float32),
        "cur_cost": torch.tensor(cur_cost_all, dtype=torch.int64),
        "seed": torch.tensor(seed_all, dtype=torch.int64),
        "step": torch.tensor(step_all, dtype=torch.int64),
    }

    for k, v in bundle.items():
        if isinstance(v, torch.Tensor) and v.is_floating_point():
            assert torch.isfinite(v).all(), f"Non-finite values in {ds}:{k}"

    out_dir = os.path.join(OUT_BASE, split)
    os.makedirs(out_dir, exist_ok=True)
    out_pt = os.path.join(out_dir, f"{ds}.pt")
    torch.save(bundle, out_pt)

    g_cnt = int(bundle["pre_nodes"].shape[0])
    t_cnt = g_cnt * num_cands
    feas_t = bundle["feasible"]
    gain_t = bundle["gain"]
    post_t = bundle["has_post"]
    imp_t = feas_t & (gain_t > 0)
    grp_any_imp = imp_t.any(dim=1)
    size_mb = os.path.getsize(out_pt) / (1024.0 * 1024.0)

    stats = {
        "file": out_pt,
        "size_mb": round(size_mb, 2),
        "groups": g_cnt,
        "transitions": t_cnt,
        "feas_pct": round(100.0 * float(feas_t.float().mean()), 2),
        "improve_pct": round(100.0 * float(imp_t.float().mean()), 2),
        "groups_with_improve_pct": round(100.0 * float(grp_any_imp.float().mean()), 2),
        "post_changed_pct": round(100.0 * float(post_t.float().mean()), 2),
        "median_state_scale": round(float(bundle["state_scale"].median()), 1),
        "mean_repair_ms": round(float(bundle["repair_us"].mean()) / 1000.0, 3),
        "mean_feat_batch_ms": round(statistics.mean(feat_ms_samples), 3),
        "elapsed_sec": round(time.perf_counter() - t_inst, 1),
    }
    print(f"-> Saved {out_pt} ({stats['size_mb']} MB): {stats}", flush=True)
    return stats


def main() -> None:
    os.makedirs(OUT_BASE, exist_ok=True)
    t0 = time.perf_counter()
    summary = {"schema_version": SCHEMA_VERSION, "splits": {}}
    total_g = 0
    total_t = 0

    for split, ds_map in COLLECTION_PLAN.items():
        summary["splits"][split] = {}
        for ds, runs in ds_map.items():
            st = collect_instance(split, ds, runs)
            summary["splits"][split][ds] = st
            total_g += st["groups"]
            total_t += st["transitions"]

    summary["total_groups"] = total_g
    summary["total_transitions"] = total_t
    summary["total_elapsed_sec"] = round(time.perf_counter() - t0, 1)

    sum_path = os.path.join(OUT_BASE, "summary.json")
    with open(sum_path, "w") as f:
        json.dump(summary, f, indent=2)
    print(f"\nDONE: total_groups={total_g}, total_transitions={total_t}, elapsed={summary['total_elapsed_sec']}s -> {sum_path}", flush=True)


if __name__ == "__main__":
    main()
