#!/usr/bin/env python3
"""Phase 0 audit for JEPA-LNS across 4 ITC-2019 university instances (7 scenarios).

Suite A: Baseline wall-clock LNS profile (`15s` per scenario, `greedy` vs `smart3`)
         measuring throughput, feasibility rate, improving rate, and wasted work.
Suite B: Equal-step (`150` steps, `B=16`) Destroy Policy upper-bound audit comparing:
           1. `baseline_lns`       (tools/lns.py random ruin + GroupRuin)
           2. `structured_random`  (uniform random pick from B=16 proposals)
           3. `heuristic_top1`     (highest heur_score out of B=16 proposals)
           4. `oracle_best_of_16`  (exact best of B=16 proposals — World Model ceiling)
         Also tracks per-family hit rates across all 5 destroy neighborhood families.
"""

from __future__ import annotations

from collections import defaultdict
import json
import os
import random
import statistics
import sys
import time
from typing import Dict, List, Tuple

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "..", ".."))
TOOLS = os.path.join(ROOT, "itc2019-benchmark", "tools")
OUT_DIR = os.path.join(ROOT, "experiments", "learned-search", "data", "lns-jepa")

if TOOLS not in sys.path:
    sys.path.insert(0, TOOLS)

import score as itc_score  # noqa: E402
from lns_env import LnsEnv  # noqa: E402


SCENARIOS: List[Tuple[str, str, str, str]] = [
    ("tg-fal17-cold", "tg-fal17", "itc2019-benchmark/out/tg-fal17/meta.json", "itc2019-benchmark/out/tg-fal17/sol-localsearch-full.json"),
    ("tg-fal17-warm", "tg-fal17", "itc2019-benchmark/out/tg-fal17/meta.json", "itc2019-benchmark/out/tg-fal17/sol-targeted-7800.json"),
    ("tg-spr18-cold", "tg-spr18", "itc2019-benchmark/out/tg-spr18/meta.json", "itc2019-benchmark/out/tg-spr18/test/sol-ls-fixed.json"),
    ("tg-spr18-warm", "tg-spr18", "itc2019-benchmark/out/tg-spr18/meta.json", "itc2019-benchmark/out/tg-spr18/seed-23148-sol.json"),
    ("lums-fal17-cold", "lums-fal17", "itc2019-benchmark/out/lums-fal17/meta.json", "itc2019-benchmark/out/lums-fal17/test/sol-ls-60.json"),
    ("lums-fal17-warm", "lums-fal17", "itc2019-benchmark/out/lums-fal17/meta.json", "itc2019-benchmark/out/lums-fal17/seed/lns-300-fb-sol.json"),
    ("lums-spr18-cold", "lums-spr18", "itc2019-benchmark/out/lums-spr18/meta.json", "itc2019-benchmark/out/lums-spr18/test/sol-fb-120.json"),
]


def percentile(vals: List[float], q: float) -> float:
    if not vals:
        return 0.0
    s = sorted(vals)
    pos = (q / 100.0) * (len(s) - 1)
    lo = int(pos)
    hi = min(len(s) - 1, lo + 1)
    frac = pos - lo
    return s[lo] * (1.0 - frac) + s[hi] * frac


def run_suite_a_baseline(meta_path: str, sol_path: str, repair_mode: str, seconds: float = 15.0, seed: int = 1) -> dict:
    env = LnsEnv(meta_path, sol_path)
    rng = random.Random(seed)
    init_cost = env.cur_cost
    init_time_cost = env.time_total * env.w_time
    init_soft_cost = env.soft_total * env.w_dist

    t0 = time.perf_counter()
    iters = 0
    feas = 0
    improved = 0
    accepted = 0
    repair_us_list: List[float] = []

    while (time.perf_counter() - t0) < seconds:
        iters += 1
        cand = env.sample_lns_baseline_candidate(rng, ruin_min=4, ruin_max=10, group_ruin=True, group_prob=0.5)
        res = env.evaluate_destroy_trial(cand.classes, rng, cand_cap=40, repair_mode=repair_mode, commit=False)
        repair_us_list.append(res.repair_us)
        if not res.feasible:
            continue
        feas += 1
        if res.delta_cost < 0:
            improved += 1
        if res.delta_cost < 0 or rng.random() < 0.02:
            env.apply_chosen_map(res.chosen_map)
            accepted += 1

    elapsed = max(1e-6, time.perf_counter() - t0)
    env.restore_best()
    env.verify_incremental_cost()

    drop = init_cost - env.best_cost
    wasted = iters - improved
    return {
        "repair_mode": repair_mode,
        "seconds": round(elapsed, 2),
        "init_cost": init_cost,
        "final_best_cost": env.best_cost,
        "drop": drop,
        "drop_pct": round(100.0 * drop / max(1, init_cost), 2),
        "time_cost_drop": init_time_cost - env.time_total * env.w_time,
        "soft_cost_drop": init_soft_cost - env.soft_total * env.w_dist,
        "iters": iters,
        "iters_per_sec": round(iters / elapsed, 1),
        "us_per_iter": round(1e6 * elapsed / max(1, iters), 1),
        "repair_us_p50": round(percentile(repair_us_list, 50), 1),
        "repair_us_p90": round(percentile(repair_us_list, 90), 1),
        "feas_pct": round(100.0 * feas / max(1, iters), 1),
        "improve_pct": round(100.0 * improved / max(1, iters), 2),
        "wasted_pct": round(100.0 * wasted / max(1, iters), 2),
    }


def run_suite_b_policy(
    meta_path: str,
    sol_path: str,
    policy: str,
    steps: int = 150,
    num_candidates: int = 16,
    seed: int = 1,
    export_sol_path: str | None = None,
) -> dict:
    env = LnsEnv(meta_path, sol_path)
    rng = random.Random(seed)
    init_cost = env.cur_cost
    init_time_cost = env.time_total * env.w_time
    init_soft_cost = env.soft_total * env.w_dist

    feas = 0
    improved = 0
    any_improve = 0
    repair_us_list: List[float] = []
    committed_deltas: List[int] = []
    family_stats: Dict[str, dict] = defaultdict(lambda: {
        "trials": 0, "feas": 0, "improve": 0, "imp_deltas": [], "oracle_wins": 0
    })

    for _step in range(steps):
        if policy == "baseline_lns":
            cand = env.sample_lns_baseline_candidate(rng, ruin_min=4, ruin_max=10, group_ruin=True, group_prob=0.5)
            res = env.evaluate_destroy_trial(cand.classes, rng, cand_cap=40, repair_mode="smart3", commit=False)
            repair_us_list.append(res.repair_us)
            fs = family_stats[cand.kind]
            fs["trials"] += 1
            if res.feasible:
                feas += 1
                fs["feas"] += 1
                if res.delta_cost < 0 and res.chosen_map is not None:
                    improved += 1
                    fs["improve"] += 1
                    fs["imp_deltas"].append(res.delta_cost)
                    committed_deltas.append(res.delta_cost)
                    env.apply_chosen_map(res.chosen_map)
        else:
            cands = env.propose_candidates(rng, num_candidates=num_candidates, ruin_min=4, ruin_max=10)
            if policy == "structured_random":
                chosen = rng.choice(cands)
                res = env.evaluate_destroy_trial(chosen.classes, rng, cand_cap=40, repair_mode="smart3", commit=False)
                repair_us_list.append(res.repair_us)
                fs = family_stats[chosen.kind]
                fs["trials"] += 1
                if res.feasible:
                    feas += 1
                    fs["feas"] += 1
                    if res.delta_cost < 0 and res.chosen_map is not None:
                        improved += 1
                        fs["improve"] += 1
                        fs["imp_deltas"].append(res.delta_cost)
                        committed_deltas.append(res.delta_cost)
                        env.apply_chosen_map(res.chosen_map)
            elif policy == "heuristic_top1":
                chosen = max(cands, key=lambda c: c.heur_score)
                res = env.evaluate_destroy_trial(chosen.classes, rng, cand_cap=40, repair_mode="smart3", commit=False)
                repair_us_list.append(res.repair_us)
                fs = family_stats[chosen.kind]
                fs["trials"] += 1
                if res.feasible:
                    feas += 1
                    fs["feas"] += 1
                    if res.delta_cost < 0 and res.chosen_map is not None:
                        improved += 1
                        fs["improve"] += 1
                        fs["imp_deltas"].append(res.delta_cost)
                        committed_deltas.append(res.delta_cost)
                        env.apply_chosen_map(res.chosen_map)
            elif policy == "oracle_best_of_16":
                best_cand = None
                best_res = None
                step_feas = False
                for c in cands:
                    res = env.evaluate_destroy_trial(c.classes, rng, cand_cap=40, repair_mode="smart3", commit=False)
                    repair_us_list.append(res.repair_us)
                    fs = family_stats[c.kind]
                    fs["trials"] += 1
                    if res.feasible:
                        step_feas = True
                        fs["feas"] += 1
                        if res.delta_cost < 0:
                            fs["improve"] += 1
                            fs["imp_deltas"].append(res.delta_cost)
                        if best_res is None or res.delta_cost < best_res.delta_cost:
                            best_res = res
                            best_cand = c
                if step_feas:
                    feas += 1
                if best_res is not None and best_res.feasible and best_res.delta_cost < 0 and best_res.chosen_map is not None:
                    any_improve += 1
                    improved += 1
                    family_stats[best_cand.kind]["oracle_wins"] += 1
                    committed_deltas.append(best_res.delta_cost)
                    env.apply_chosen_map(best_res.chosen_map)
            else:
                raise ValueError(f"Unknown policy={policy}")

    env.verify_incremental_cost()
    if export_sol_path:
        env.export_sol(export_sol_path)

    drop = init_cost - env.cur_cost
    fam_out = {}
    for k, fs in family_stats.items():
        tr = max(1, fs["trials"])
        fam_out[k] = {
            "trials": fs["trials"],
            "feas_pct": round(100.0 * fs["feas"] / tr, 1),
            "improve_pct": round(100.0 * fs["improve"] / tr, 2),
            "mean_delta_imp": round(statistics.mean(fs["imp_deltas"]), 1) if fs["imp_deltas"] else 0.0,
            "oracle_wins": fs["oracle_wins"],
        }

    return {
        "policy": policy,
        "steps": steps,
        "init_cost": init_cost,
        "final_cost": env.cur_cost,
        "drop": drop,
        "drop_pct": round(100.0 * drop / max(1, init_cost), 2),
        "time_cost_drop": init_time_cost - env.time_total * env.w_time,
        "soft_cost_drop": init_soft_cost - env.soft_total * env.w_dist,
        "feas_steps": feas,
        "improve_steps": improved,
        "improve_pct": round(100.0 * improved / max(1, steps), 1),
        "any_of_16_improve_pct": round(100.0 * any_improve / max(1, steps), 1) if policy == "oracle_best_of_16" else None,
        "mean_committed_delta": round(statistics.mean(committed_deltas), 1) if committed_deltas else 0.0,
        "repair_us_p50": round(percentile(repair_us_list, 50), 1),
        "repair_us_p90": round(percentile(repair_us_list, 90), 1),
        "families": fam_out,
    }


def main() -> None:
    os.makedirs(OUT_DIR, exist_ok=True)
    report: dict = {"scenarios": {}}
    global_fam = defaultdict(lambda: {"trials": 0, "feas": 0, "improve": 0, "imp_deltas": [], "oracle_wins": 0})
    t_all = time.perf_counter()

    for name, ds, meta_rel, sol_rel in SCENARIOS:
        meta_path = os.path.join(ROOT, meta_rel)
        sol_path = os.path.join(ROOT, sol_rel)
        print(f"\n==================== {name} ====================", flush=True)

        sa_greedy = run_suite_a_baseline(meta_path, sol_path, "greedy", seconds=15.0, seed=1)
        print(
            f"  [Suite A greedy 15s] {sa_greedy['init_cost']} -> {sa_greedy['final_best_cost']} "
            f"(drop={sa_greedy['drop']}, {sa_greedy['drop_pct']}% | t_drop={sa_greedy['time_cost_drop']}, s_drop={sa_greedy['soft_cost_drop']}) | "
            f"iters={sa_greedy['iters']} ({sa_greedy['iters_per_sec']}/s, {sa_greedy['us_per_iter']}us) | "
            f"feas={sa_greedy['feas_pct']}% imp={sa_greedy['improve_pct']}% wasted={sa_greedy['wasted_pct']}%",
            flush=True,
        )
        sa_smart = run_suite_a_baseline(meta_path, sol_path, "smart3", seconds=15.0, seed=1)
        print(
            f"  [Suite A smart3 15s] {sa_smart['init_cost']} -> {sa_smart['final_best_cost']} "
            f"(drop={sa_smart['drop']}, {sa_smart['drop_pct']}% | t_drop={sa_smart['time_cost_drop']}, s_drop={sa_smart['soft_cost_drop']}) | "
            f"iters={sa_smart['iters']} ({sa_smart['iters_per_sec']}/s, {sa_smart['us_per_iter']}us) | "
            f"feas={sa_smart['feas_pct']}% imp={sa_smart['improve_pct']}% wasted={sa_smart['wasted_pct']}%",
            flush=True,
        )

        suite_b = {}
        for pol in ("baseline_lns", "structured_random", "heuristic_top1", "oracle_best_of_16"):
            export_path = None
            if pol == "oracle_best_of_16" and name in ("tg-fal17-warm", "tg-spr18-warm"):
                export_path = os.path.join(OUT_DIR, f"phase0-oracle-{name}-sol.json")
            res_b = run_suite_b_policy(meta_path, sol_path, pol, steps=150, num_candidates=16, seed=1, export_sol_path=export_path)
            suite_b[pol] = res_b
            print(
                f"  [Suite B {pol:17s}] {res_b['init_cost']} -> {res_b['final_cost']} "
                f"(drop={res_b['drop']:+d}, {res_b['drop_pct']}% | t={res_b['time_cost_drop']}, s={res_b['soft_cost_drop']}) | "
                f"imp_steps={res_b['improve_steps']}/150 ({res_b['improve_pct']}%) | p50={res_b['repair_us_p50']}us p90={res_b['repair_us_p90']}us",
                flush=True,
            )
            if pol == "oracle_best_of_16":
                for fk, fv in res_b["families"].items():
                    gf = global_fam[fk]
                    gf["trials"] += fv["trials"]
                    gf["feas"] += round(fv["feas_pct"] * fv["trials"] / 100.0)
                    n_imp = round(fv["improve_pct"] * fv["trials"] / 100.0)
                    gf["improve"] += n_imp
                    if fv["mean_delta_imp"] < 0 and n_imp > 0:
                        gf["imp_deltas"].extend([fv["mean_delta_imp"]] * n_imp)
                    gf["oracle_wins"] += fv["oracle_wins"]

        report["scenarios"][name] = {
            "dataset": ds,
            "suite_a": {"greedy": sa_greedy, "smart3": sa_smart},
            "suite_b": suite_b,
        }

    # Verify exported oracle solutions with tools/score.py
    score_checks = {}
    for name, xml_rel in [
        ("tg-fal17-warm", "itc2019-benchmark/data/tg-fal17_reduced.xml"),
        ("tg-spr18-warm", "itc2019-benchmark/data/tg-spr18_reduced.xml"),
    ]:
        sol_p = os.path.join(OUT_DIR, f"phase0-oracle-{name}-sol.json")
        if os.path.exists(sol_p):
            inst = itc_score.parse_instance(os.path.join(ROOT, xml_rel))
            with open(sol_p) as f:
                sol_obj = json.load(f)
            rep = itc_score.score(inst, sol_obj)
            score_checks[name] = {
                "feasible": rep["feasible"],
                "hard_violations": rep["hard_violations"],
                "n_violations": rep["n_violations"],
                "sample_violations": rep["violations"][:3],
                "cost": rep["cost"],
            }
            print(f"\n[score.py {name}] feasible={rep['feasible']} hard={rep['hard_violations']} cost={rep['cost']}", flush=True)

    print("\n=== AGGREGATE ORACLE PER-FAMILY STATS (ACROSS ALL 7 SCENARIOS) ===", flush=True)
    agg_fam = {}
    for fk, gf in sorted(global_fam.items()):
        tr = max(1, gf["trials"])
        mean_d = statistics.mean(gf["imp_deltas"]) if gf["imp_deltas"] else 0.0
        agg_fam[fk] = {
            "trials": gf["trials"],
            "feas_pct": round(100.0 * gf["feas"] / tr, 1),
            "improve_pct": round(100.0 * gf["improve"] / tr, 2),
            "mean_delta_imp": round(mean_d, 1),
            "oracle_wins": gf["oracle_wins"],
        }
        print(f"  {fk:20s}: trials={gf['trials']:4d} feas={agg_fam[fk]['feas_pct']:5.1f}% imp={agg_fam[fk]['improve_pct']:5.2f}% mean_d={mean_d:8.1f} oracle_wins={gf['oracle_wins']}", flush=True)

    report["aggregate_families"] = agg_fam
    report["score_checks"] = score_checks
    report["total_elapsed_sec"] = round(time.perf_counter() - t_all, 1)

    out_json = os.path.join(OUT_DIR, "phase0-audit.json")
    with open(out_json, "w") as f:
        json.dump(report, f, indent=2)
    print(f"\nSaved Phase 0 report to {out_json} in {report['total_elapsed_sec']}s", flush=True)


if __name__ == "__main__":
    main()
