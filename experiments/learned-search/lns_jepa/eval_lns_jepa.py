#!/usr/bin/env python3
"""Live Equal-Step (150 steps) and Real Wall-Clock (15s) A/B evaluation for JEPA-LNS.

Evaluates 5 arms across 4 ITC-2019 scenarios (3 strict zero-shot + 1 in-dist) and 3 seeds:
  1. baseline_lns_greedy
  2. structured_random
  3. value_only_lns      (B=16, Module A + Module D)
  4. jepa_lns            (B=16, Module A + Module C + Module D)
  5. jepa_lns_b8         (B=8,  Module A + Module C + Module D)
"""

from __future__ import annotations

import json
import os
import random
import statistics
import time
from typing import Dict, List, Optional, Tuple

import numpy as np
import torch

from lns_env import LnsEnv
from lns_features import extract_batch_features
from model_lns_jepa import (
    LatentSubgraphTabu,
    LnsJepaNet,
    OnlineLnsAdapter,
    build_model,
    compute_acquisition,
)

SCENARIOS = [
    (
        "tg-spr18-cold",
        "eval-zeroshot",
        "itc2019-benchmark/out/tg-spr18/meta.json",
        "itc2019-benchmark/out/tg-spr18/test/sol-ls-fixed.json",
    ),
    (
        "tg-spr18-warm",
        "eval-zeroshot",
        "itc2019-benchmark/out/tg-spr18/meta.json",
        "itc2019-benchmark/out/tg-spr18/seed-23148-sol.json",
    ),
    (
        "lums-spr18-cold",
        "eval-zeroshot",
        "itc2019-benchmark/out/lums-spr18/meta.json",
        "itc2019-benchmark/out/lums-spr18/test/sol-fb-120.json",
    ),
    (
        "tg-fal17-cold",
        "in-dist",
        "itc2019-benchmark/out/tg-fal17/meta.json",
        "itc2019-benchmark/out/tg-fal17/sol-localsearch-full.json",
    ),
]

SEEDS = [1, 2, 3]
ARMS = [
    "baseline_lns_greedy",
    "structured_random",
    "value_only_lns",
    "jepa_lns",
    "jepa_lns_b8",
]

JEPA_CKPT = "experiments/learned-search/data/lns-jepa/checkpoints/jepa_lns_best.pt"
VALUE_CKPT = "experiments/learned-search/data/lns-jepa/checkpoints/value_only_lns_best.pt"
REPORT_PATH = "experiments/learned-search/data/lns-jepa/live-ab-report.json"
OUT_SOL_PATHS = {
    "tg-spr18-cold": "experiments/learned-search/data/lns-jepa/sol-jepa-tg-spr18-cold.json",
    "lums-spr18-cold": "experiments/learned-search/data/lns-jepa/sol-jepa-lums-spr18-cold.json",
}


def run_single_episode(
    scenario_name: str,
    split: str,
    meta_path: str,
    sol_path: str,
    arm: str,
    mode: str,
    seed: int,
    jepa_model: LnsJepaNet,
    value_model: LnsJepaNet,
    max_steps: int = 150,
    wall_budget_s: float = 15.0,
    export_candidate_path: Optional[str] = None,
) -> Dict[str, object]:
    """Execute one seeded run of a given arm in either equal_step or wall_clock mode."""
    env = LnsEnv(meta_path, sol_path)
    rng = random.Random(seed)
    init_cost = int(env.init_cost)

    lambda_cost = 0.0 if mode == "equal_step" else 0.25
    is_neural = arm in ("value_only_lns", "jepa_lns", "jepa_lns_b8")
    num_cands = 8 if arm == "jepa_lns_b8" else 16
    use_tabu = arm in ("jepa_lns", "jepa_lns_b8")
    model = value_model if arm == "value_only_lns" else jepa_model

    adapter = OnlineLnsAdapter() if is_neural else None
    tabu = LatentSubgraphTabu(maxlen=32, dim=48) if use_tabu else None

    propose_s = 0.0
    feat_s = 0.0
    infer_s = 0.0
    tta_tabu_s = 0.0
    repair_s = 0.0
    steps = 0
    accepted_steps = 0
    feasible_steps = 0
    stagnation = 0

    t0 = time.perf_counter()
    while True:
        elapsed = time.perf_counter() - t0
        if mode == "equal_step":
            if steps >= max_steps:
                break
            step_frac = min(1.0, steps / float(max_steps))
        else:
            if elapsed >= wall_budget_s:
                break
            step_frac = min(1.0, elapsed / wall_budget_s)
        stag_norm = min(1.0, stagnation / 30.0)

        if arm == "baseline_lns_greedy":
            tp0 = time.perf_counter()
            cand = env.sample_lns_baseline_candidate(
                rng, ruin_min=4, ruin_max=10, group_ruin=True, group_prob=0.5
            )
            propose_s += time.perf_counter() - tp0

            tr0 = time.perf_counter()
            res = env.evaluate_destroy_trial(cand.classes, rng, cand_cap=40, repair_mode="greedy", commit=False)
            if res.feasible and res.delta_cost < 0 and res.chosen_map is not None:
                env.apply_chosen_map(res.chosen_map, update_best=True)
                accepted_steps += 1
                stagnation = 0
            else:
                stagnation += 1
            if res.feasible:
                feasible_steps += 1
            repair_s += time.perf_counter() - tr0

        elif arm == "structured_random":
            tp0 = time.perf_counter()
            cands = env.propose_candidates(rng, num_candidates=16, ruin_min=4, ruin_max=10)
            cand = cands[rng.randrange(len(cands))]
            propose_s += time.perf_counter() - tp0

            tr0 = time.perf_counter()
            res = env.evaluate_destroy_trial(cand.classes, rng, cand_cap=40, repair_mode="smart3", commit=False)
            if res.feasible and res.delta_cost < 0 and res.chosen_map is not None:
                env.apply_chosen_map(res.chosen_map, update_best=True)
                accepted_steps += 1
                stagnation = 0
            else:
                stagnation += 1
            if res.feasible:
                feasible_steps += 1
            repair_s += time.perf_counter() - tr0

        else:
            assert adapter is not None
            tp0 = time.perf_counter()
            cands = env.propose_candidates(rng, num_candidates=num_cands, ruin_min=4, ruin_max=10)
            propose_s += time.perf_counter() - tp0

            tf0 = time.perf_counter()
            nodes_np, mask_np, adj_np, act_np, state_scale, _ = extract_batch_features(
                env, cands, step_frac=step_frac, stag_norm=stag_norm
            )
            feat_s += time.perf_counter() - tf0

            ti0 = time.perf_counter()
            with torch.inference_mode():
                out = model(
                    torch.from_numpy(nodes_np),
                    torch.from_numpy(mask_np),
                    torch.from_numpy(adj_np),
                    torch.from_numpy(act_np),
                    group_size=len(cands),
                )
                heads_t = out["heads"]
                base_acq_np = compute_acquisition(heads_t, lambda_cost=lambda_cost).numpy()
                heads_np = heads_t.numpy()
                z_s_np = out["z_s"].numpy()
            infer_s += time.perf_counter() - ti0

            tt0 = time.perf_counter()
            tta_adj, phi = adapter.score_adjustments(heads_np, act_np)
            total_scores = base_acq_np + tta_adj
            if tabu is not None:
                max_cos = tabu.max_cosine(z_s_np)
                total_scores = total_scores - 0.60 * np.maximum(0.0, max_cos - 0.90)
            best_idx = int(np.argmax(total_scores))
            tta_tabu_s += time.perf_counter() - tt0

            cand = cands[best_idx]
            tr0 = time.perf_counter()
            res = env.evaluate_destroy_trial(cand.classes, rng, cand_cap=40, repair_mode="smart3", commit=False)
            if res.feasible and res.delta_cost < 0 and res.chosen_map is not None:
                env.apply_chosen_map(res.chosen_map, update_best=True)
                accepted_steps += 1
                stagnation = 0
            else:
                stagnation += 1
            if res.feasible:
                feasible_steps += 1
            repair_s += time.perf_counter() - tr0

            tu0 = time.perf_counter()
            gain = float(-res.delta_cost) if res.feasible else 0.0
            adapter.update(
                phi_row=phi[best_idx],
                base_acq_scalar=float(base_acq_np[best_idx]),
                feasible=res.feasible,
                gain=gain,
                state_scale=state_scale,
            )
            if tabu is not None and (not res.feasible or res.delta_cost >= 0):
                tabu.add(z_s_np[best_idx])
            tta_tabu_s += time.perf_counter() - tu0

        steps += 1

    elapsed_s = time.perf_counter() - t0
    drift = env.verify_incremental_cost()
    assert drift == 0, f"Incremental cost drift={drift} on {scenario_name} arm={arm} seed={seed}"

    best_cost = int(env.best_cost)
    if export_candidate_path is not None:
        env.restore_best()
        assert env.verify_incremental_cost() == 0
        env.export_sol(export_candidate_path)

    cost_drop = init_cost - best_cost
    pct_reduction = 100.0 * cost_drop / float(max(1, init_cost))

    return {
        "scenario": scenario_name,
        "split": split,
        "arm": arm,
        "mode": mode,
        "seed": seed,
        "init_cost": init_cost,
        "best_cost": best_cost,
        "cost_drop": cost_drop,
        "pct_reduction": pct_reduction,
        "steps": steps,
        "accepted_steps": accepted_steps,
        "feasible_steps": feasible_steps,
        "elapsed_s": elapsed_s,
        "propose_s": propose_s,
        "feat_s": feat_s,
        "infer_s": infer_s,
        "tta_tabu_s": tta_tabu_s,
        "repair_s": repair_s,
    }


def _paired_wtl(runs_a: List[Dict[str, object]], runs_b: List[Dict[str, object]]) -> Dict[str, int]:
    """Compare paired runs by lower best_cost (win if a < b)."""
    by_key_b = {(r["scenario"], r["seed"]): int(r["best_cost"]) for r in runs_b}
    wins, ties, losses = 0, 0, 0
    for r in runs_a:
        key = (r["scenario"], r["seed"])
        ca = int(r["best_cost"])
        cb = by_key_b[key]
        if ca < cb:
            wins += 1
        elif ca == cb:
            ties += 1
        else:
            losses += 1
    return {"W": wins, "T": ties, "L": losses}


def _summarize_group(runs: List[Dict[str, object]]) -> Dict[str, float]:
    return {
        "n": len(runs),
        "init_cost": float(statistics.mean(r["init_cost"] for r in runs)),
        "mean_best_cost": float(statistics.mean(r["best_cost"] for r in runs)),
        "min_best_cost": float(min(r["best_cost"] for r in runs)),
        "mean_drop": float(statistics.mean(r["cost_drop"] for r in runs)),
        "mean_pct_reduction": float(statistics.mean(r["pct_reduction"] for r in runs)),
        "mean_steps": float(statistics.mean(r["steps"] for r in runs)),
        "mean_accepted": float(statistics.mean(r["accepted_steps"] for r in runs)),
        "mean_feas_rate": float(statistics.mean(r["feasible_steps"] / max(1, r["steps"]) for r in runs)),
        "mean_elapsed_s": float(statistics.mean(r["elapsed_s"] for r in runs)),
        "mean_propose_s": float(statistics.mean(r["propose_s"] for r in runs)),
        "mean_feat_s": float(statistics.mean(r["feat_s"] for r in runs)),
        "mean_infer_s": float(statistics.mean(r["infer_s"] for r in runs)),
        "mean_tta_tabu_s": float(statistics.mean(r["tta_tabu_s"] for r in runs)),
        "mean_repair_s": float(statistics.mean(r["repair_s"] for r in runs)),
    }


def main() -> None:
    torch.set_num_threads(1)
    print(f"Running live A/B eval (threads={torch.get_num_threads()})...", flush=True)
    jepa_model = build_model(JEPA_CKPT).eval()
    value_model = build_model(VALUE_CKPT).eval()

    all_runs: List[Dict[str, object]] = []
    best_wc_exports: Dict[str, Tuple[int, str]] = {}

    for mode in ("equal_step", "wall_clock"):
        print(f"\n==================== MODE: {mode} ====================", flush=True)
        for scen_name, split, meta_path, sol_path in SCENARIOS:
            print(f"\n--- Scenario: {scen_name} ({split}) ---", flush=True)
            scen_runs: List[Dict[str, object]] = []
            for arm in ARMS:
                for seed in SEEDS:
                    export_tmp = None
                    if mode == "wall_clock" and arm == "jepa_lns" and scen_name in OUT_SOL_PATHS:
                        export_tmp = f"{OUT_SOL_PATHS[scen_name]}.seed{seed}.tmp"
                    res = run_single_episode(
                        scenario_name=scen_name,
                        split=split,
                        meta_path=meta_path,
                        sol_path=sol_path,
                        arm=arm,
                        mode=mode,
                        seed=seed,
                        jepa_model=jepa_model,
                        value_model=value_model,
                        max_steps=150,
                        wall_budget_s=15.0,
                        export_candidate_path=export_tmp,
                    )
                    all_runs.append(res)
                    scen_runs.append(res)

                    if export_tmp is not None:
                        bc = int(res["best_cost"])
                        if scen_name not in best_wc_exports or bc < best_wc_exports[scen_name][0]:
                            best_wc_exports[scen_name] = (bc, export_tmp)

                arm_runs = [r for r in scen_runs if r["arm"] == arm]
                sm = _summarize_group(arm_runs)
                print(
                    f"  {arm:20s}: best={sm['mean_best_cost']:8.1f} (min={sm['min_best_cost']:7.0f}, "
                    f"-{sm['mean_pct_reduction']:5.2f}%), steps={sm['mean_steps']:5.1f}, "
                    f"acc={sm['mean_accepted']:4.1f}, t={sm['mean_elapsed_s']:5.2f}s "
                    f"[feat={sm['mean_feat_s']:.2f}s inf={sm['mean_infer_s']:.2f}s rep={sm['mean_repair_s']:.2f}s]",
                    flush=True,
                )

    # Keep only best wall-clock jepa_lns solution for the requested zero-shot cold instances
    exported_files: Dict[str, Dict[str, object]] = {}
    for scen_name, target_path in OUT_SOL_PATHS.items():
        if scen_name in best_wc_exports:
            best_c, best_tmp = best_wc_exports[scen_name]
            os.replace(best_tmp, target_path)
            for s in SEEDS:
                leftover = f"{target_path}.seed{s}.tmp"
                if os.path.exists(leftover):
                    os.remove(leftover)
            exported_files[scen_name] = {"path": target_path, "best_cost": best_c}
            print(f"Exported best wall-clock solution -> {target_path} (cost={best_c})", flush=True)

    summary_tables: Dict[str, Dict[str, Dict[str, Dict[str, float]]]] = {}
    wtl_tables: Dict[str, Dict[str, Dict[str, object]]] = {}

    for mode in ("equal_step", "wall_clock"):
        summary_tables[mode] = {}
        wtl_tables[mode] = {}
        mode_runs = [r for r in all_runs if r["mode"] == mode]

        for scen_name, _, _, _ in SCENARIOS:
            summary_tables[mode][scen_name] = {}
            for arm in ARMS:
                sub = [r for r in mode_runs if r["scenario"] == scen_name and r["arm"] == arm]
                summary_tables[mode][scen_name][arm] = _summarize_group(sub)

        for cand_arm in ("jepa_lns", "jepa_lns_b8"):
            wtl_tables[mode][cand_arm] = {}
            cand_all = [r for r in mode_runs if r["arm"] == cand_arm]
            cand_zs = [r for r in cand_all if r["split"] == "eval-zeroshot"]
            for base_arm in ("baseline_lns_greedy", "structured_random", "value_only_lns"):
                base_all = [r for r in mode_runs if r["arm"] == base_arm]
                base_zs = [r for r in base_all if r["split"] == "eval-zeroshot"]
                per_scen = {}
                for scen_name, _, _, _ in SCENARIOS:
                    per_scen[scen_name] = _paired_wtl(
                        [r for r in cand_all if r["scenario"] == scen_name],
                        [r for r in base_all if r["scenario"] == scen_name],
                    )
                wtl_tables[mode][cand_arm][base_arm] = {
                    "all_12": _paired_wtl(cand_all, base_all),
                    "zeroshot_9": _paired_wtl(cand_zs, base_zs),
                    "per_scenario": per_scen,
                }

    report = {
        "config": {
            "threads": 1,
            "equal_step_budget": 150,
            "wall_clock_budget_s": 15.0,
            "seeds": SEEDS,
            "arms": ARMS,
            "jepa_ckpt": JEPA_CKPT,
            "value_ckpt": VALUE_CKPT,
        },
        "exported_solutions": exported_files,
        "summary_tables": summary_tables,
        "wtl_tables": wtl_tables,
        "runs": all_runs,
    }
    with open(REPORT_PATH, "w", encoding="utf-8") as f:
        json.dump(report, f, indent=2)
    print(f"\nSaved live A/B report -> {REPORT_PATH}", flush=True)


if __name__ == "__main__":
    main()
