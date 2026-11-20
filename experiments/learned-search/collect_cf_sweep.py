#!/usr/bin/env python3
"""Run the counterfactual LNS collector across instances and seeds, then
summarize the combined counterfactual dataset.

Each instance writes into its own directory:
  <out-root>/<instance>/instance-*.json
  <out-root>/<instance>/transitions-*.jsonl
  <out-root>/<instance>/counterfactual-*.jsonl

Usage:
  python3 experiments/learned-search/collect_cf_sweep.py \
    --instances tg-spr18 \
    --seeds 1,2,3,4,5,6,7,8 \
    --time-limit 60 --max-records 5000 \
    --counterfactual-k 8 --counterfactual-every 10 \
    --noise 0.1 --clean
"""

from __future__ import annotations

import argparse
import glob
import json
import os
import subprocess
import sys
from collections import Counter, defaultdict

import numpy as np

import schedule_schema as schema

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.abspath(os.path.join(HERE, "..", ".."))
COLLECT = os.path.join(HERE, "collect_lns.py")
TOOLS = os.path.join(ROOT, "itc2019-benchmark", "tools")

INSTANCES = {
    "tg-spr18": {
        "meta": "itc2019-benchmark/out/tg-spr18/meta.json",
        "sol": "itc2019-benchmark/out/tg-spr18/seed-23148-sol.json",
    },
    "lums-spr18": {
        "meta": "itc2019-benchmark/out/lums-spr18/meta.json",
        "sol": "itc2019-benchmark/out/lums-spr18/seed/lns-300-fb.json.sol.json",
    },
    "lums-fal17": {
        "meta": "itc2019-benchmark/out/lums-fal17/meta.json",
        "sol": "itc2019-benchmark/out/lums-fal17/seed/lns-300-fb-sol.json",
    },
    "tg-fal17": {
        "meta": "itc2019-benchmark/out/tg-fal17/meta.json",
        "sol": "itc2019-benchmark/out/tg-fal17/sol-targeted-7800.json",
    },
}


def parse_args():
    parser = argparse.ArgumentParser()
    parser.add_argument("--instances", default="tg-spr18")
    parser.add_argument("--seeds", default="1,2,3,4,5,6,7,8")
    parser.add_argument("--out-root", default=os.path.join(HERE, "data", "cf-sweep"))
    parser.add_argument("--time-limit", type=float, default=60.0)
    parser.add_argument("--max-records", type=int, default=5000)
    parser.add_argument("--counterfactual-k", type=int, default=8)
    parser.add_argument("--counterfactual-every", type=int, default=10)
    parser.add_argument("--noise", type=float, default=0.1)
    parser.add_argument("--group-ruin", type=int, default=1)
    parser.add_argument("--group-prob", type=float, default=0.5)
    parser.add_argument("--clean", action="store_true")
    return parser.parse_args()


def clean_generated(directory: str) -> None:
    if not os.path.isdir(directory):
        return
    for pattern in ("instance-*.json", "transitions-*.jsonl", "counterfactual-*.jsonl",
                    "summary-*.json", "cf-report.json", "sweep-summary.json"):
        for path in glob.glob(os.path.join(directory, pattern)):
            os.remove(path)


def summarize(directory: str) -> dict:
    cf_paths = sorted(glob.glob(os.path.join(directory, "counterfactual-*.jsonl")))
    transition_paths = sorted(glob.glob(os.path.join(directory, "transitions-*.jsonl")))
    rows = [row for path in cf_paths for row in schema.iter_jsonl(path)]
    transitions = [row for path in transition_paths for row in schema.iter_jsonl(path)]

    if not rows:
        return {"n": 0, "runs": 0, "states": 0}

    by_state: dict[str, list[float]] = defaultdict(list)
    by_strategy: dict[str, list[float]] = defaultdict(list)
    deltas = []
    for row in rows:
        delta = float(row["outcome"]["delta"])
        deltas.append(delta)
        digest = row.get("state_hash") or schema.state_hash(row["state_before"])
        by_state[digest].append(delta)
        by_strategy[str(row["action"].get("strategy", "unknown"))].append(delta)

    actions_per_state = [len(v) for v in by_state.values()]
    gaps = []
    best_count = 0
    for values in by_state.values():
        if len(values) < 2:
            continue
        best = min(values)
        for value in values:
            gaps.append(value - best)
            if value == best:
                best_count += 1

    def strategy_stats(values: list[float]) -> dict:
        arr = np.asarray(values, dtype=np.float64)
        return {
            "n": len(values),
            "mean_delta": float(arr.mean()),
            "improved_share": float(np.mean(arr < 0)),
            "worsened_share": float(np.mean(arr > 0)),
            "zero_share": float(np.mean(arr == 0)),
        }

    return {
        "n": len(rows),
        "runs": len({row.get("run_id") for row in rows}),
        "states": len(by_state),
        "transitions": len(transitions),
        "actions_per_state_mean": float(np.mean(actions_per_state)),
        "actions_per_state_median": float(np.median(actions_per_state)),
        "actions_per_state_max": int(np.max(actions_per_state)),
        "delta_mean": float(np.mean(deltas)),
        "delta_p90": float(np.percentile(deltas, 90)),
        "improved_share": float(np.mean([d < 0 for d in deltas])),
        "worsened_share": float(np.mean([d > 0 for d in deltas])),
        "zero_share": float(np.mean([d == 0 for d in deltas])),
        "oracle_gap_mean": float(np.mean(gaps)) if gaps else None,
        "oracle_gap_p90": float(np.percentile(gaps, 90)) if gaps else None,
        "chosen_best_share": best_count / len(gaps) if gaps else None,
        "strategies": {name: strategy_stats(values) for name, values in sorted(by_strategy.items())},
    }


def main() -> None:
    args = parse_args()
    instances = [x.strip() for x in args.instances.split(",") if x.strip()]
    seeds = [int(x) for x in args.seeds.split(",") if x.strip()]
    total = len(instances) * len(seeds)
    done = 0
    summary = {}

    for instance in instances:
        if instance not in INSTANCES:
            raise SystemExit(f"unknown instance {instance}; choose from {sorted(INSTANCES)}")
        config = INSTANCES[instance]
        meta = os.path.join(ROOT, config["meta"])
        sol = os.path.join(ROOT, config["sol"])
        if not os.path.exists(meta) or not os.path.exists(sol):
            raise SystemExit(f"missing meta/sol for {instance}: {meta} / {sol}")
        out_dir = os.path.join(args.out_root, instance)
        os.makedirs(out_dir, exist_ok=True)
        if args.clean:
            clean_generated(out_dir)

        for seed in seeds:
            done += 1
            run_id = f"cf-{instance}-s{seed}"
            cmd = [
                sys.executable, COLLECT,
                "--meta", meta,
                "--sol-in", sol,
                "--out-dir", out_dir,
                "--run-id", run_id,
                "--instance-id", instance,
                "--seed", str(seed),
                "--time-limit", str(args.time_limit),
                "--max-records", str(args.max_records),
                "--noise", str(args.noise),
                "--group-ruin", str(args.group_ruin),
                "--group-prob", str(args.group_prob),
                "--counterfactual-k", str(args.counterfactual_k),
                "--counterfactual-every", str(args.counterfactual_every),
                "--verbose", "0",
            ]
            env = os.environ.copy()
            env["PYTHONPATH"] = TOOLS + os.pathsep + env.get("PYTHONPATH", "")
            print(f"[{done}/{total}] {instance} seed={seed} -> {out_dir}", flush=True)
            result = subprocess.run(
                cmd, cwd=ROOT, env=env, capture_output=True, text=True
            )
            if result.returncode != 0:
                print(result.stdout[-2000:])
                print(result.stderr[-2000:])
                raise SystemExit(f"collector failed for {instance} seed {seed}")
            tail = [line for line in result.stdout.splitlines() if line.startswith("final:")]
            print(f"  {tail[-1] if tail else result.stdout.splitlines()[-1]}", flush=True)

        summary[instance] = summarize(out_dir)
        report_path = os.path.join(out_dir, "cf-report.json")
        schema.write_json(report_path, summary[instance])
        print(f"  summary: {json.dumps(summary[instance], ensure_ascii=False)}", flush=True)

    summary_path = os.path.join(args.out_root, "sweep-summary.json")
    schema.write_json(summary_path, summary)
    print(f"\nwrote {summary_path}")
    for instance, stats in summary.items():
        print(
            f"{instance}: n={stats.get('n', 0)} runs={stats.get('runs', 0)} "
            f"states={stats.get('states', 0)} actions/state="
            f"{stats.get('actions_per_state_mean', 0):.1f} "
            f"improved={stats.get('improved_share', 0):.1%} "
            f"oracle_gap={stats.get('oracle_gap_mean')}"
        )


if __name__ == "__main__":
    main()
