#!/usr/bin/env python3
"""Run a portfolio of complete solver configurations on several instances.

The per-state action controller failed because the available actions barely
beat `continue`. This script tests the higher-value meta-controller: choose a
complete solver configuration/portfolio per instance.

Usage:
    python3 experiments/learned-search/portfolio_bench.py \
      --repeats 1 --timeout 60 --workers 4 \
      --out experiments/learned-search/data/portfolio-bench-pilot.json
"""

from __future__ import annotations

import argparse
import glob
import json
import os
import shutil
import subprocess
from concurrent.futures import ThreadPoolExecutor, as_completed
from dataclasses import dataclass, field
from typing import Any


@dataclass
class Instance:
    name: str
    data: str
    seed: str | None = None


INSTANCES = [
    Instance(
        "tg-spr18",
        "itc2019-benchmark/out/tg-spr18/api-scheduledata.json",
        "itc2019-benchmark/out/tg-spr18/seed-23148-run.json",
    ),
    Instance(
        "tg-fal17",
        "itc2019-benchmark/out/tg-fal17/api-scheduledata.json",
        "itc2019-benchmark/out/tg-fal17/seed-7800-run.json",
    ),
    Instance(
        "lums-fal17",
        "itc2019-benchmark/out/lums-fal17/api-scheduledata.json",
        "itc2019-benchmark/out/lums-fal17/seed/lns-300-run.json",
    ),
    Instance(
        "lums-spr18",
        "itc2019-benchmark/out/lums-spr18/api-scheduledata.json",
        "itc2019-benchmark/out/lums-spr18/seed/lns-300-run.json",
    ),
    Instance(
        "iku-fal17",
        "itc2019-benchmark/out/iku-fal17/api-scheduledata.json",
    ),
    Instance(
        "production-faculty",
        "benchmark-results/cheapeval-bench-20260830/api-scheduledata.json",
    ),
]


@dataclass
class Config:
    name: str
    params: dict[str, str] = field(default_factory=dict)


CONFIGS = [
    Config(
        "series-default",
        {
            "Adapter": "series",
            "AdaptiveOperationPortfolio": "true",
            "ExtraItcOperators": "0",
            "CheapEvaluation": "true",
        },
    ),
    Config(
        "series-classic",
        {
            "Adapter": "series",
            "AdaptiveOperationPortfolio": "false",
            "ExtraItcOperators": "0",
            "CheapEvaluation": "false",
        },
    ),
    Config(
        "itc3",
        {
            "Adapter": "itc",
            "ExtraItcOperators": "3",
            "CheapEvaluation": "true",
        },
    ),
    Config(
        "itc4",
        {
            "Adapter": "itc",
            "ExtraItcOperators": "4",
            "CheapEvaluation": "true",
        },
    ),
    Config(
        "itc4-controller",
        {
            "Adapter": "itc",
            "ExtraItcOperators": "4",
            "CheapEvaluation": "true",
            "RuntimeControllerEnabled": "true",
            "RuntimeControllerActionSet": "perturb",
            "RuntimeControllerBudgetMs": "1000",
            "RuntimeControllerMaxCheckpoints": "4",
            "RuntimeControllerEveryNIterations": "1",
            "RuntimeControllerMinStagnation": "10",
            "RuntimeControllerMinIntervalMs": "12000",
            "RuntimeControllerMaxMilliseconds": "16000",
            "RuntimeControllerRecoveryMs": "2000",
            "RuntimeControllerMinGain": "1",
        },
    ),
    Config(
        "itc4-perturb-late1",
        {
            "Adapter": "itc",
            "ExtraItcOperators": "4",
            "CheapEvaluation": "true",
            "RuntimeControllerEnabled": "true",
            "RuntimeControllerActionSet": "perturb",
            "RuntimeControllerBudgetMs": "2000",
            "RuntimeControllerMaxCheckpoints": "1",
            "RuntimeControllerEveryNIterations": "1",
            "RuntimeControllerMinStagnation": "10",
            "RuntimeControllerMinIntervalMs": "40000",
            "RuntimeControllerMaxMilliseconds": "6000",
            "RuntimeControllerRecoveryMs": "3000",
            "RuntimeControllerMinGain": "1",
        },
    ),
    Config(
        "itc4-continue-late1",
        {
            "Adapter": "itc",
            "ExtraItcOperators": "4",
            "CheapEvaluation": "true",
            "RuntimeControllerEnabled": "true",
            "RuntimeControllerActionSet": "continue",
            "RuntimeControllerBudgetMs": "2000",
            "RuntimeControllerMaxCheckpoints": "1",
            "RuntimeControllerEveryNIterations": "1",
            "RuntimeControllerMinStagnation": "10",
            "RuntimeControllerMinIntervalMs": "40000",
            "RuntimeControllerMaxMilliseconds": "6000",
            "RuntimeControllerRecoveryMs": "3000",
            "RuntimeControllerMinGain": "1",
        },
    ),
    Config(
        "itc4-exact-late1",
        {
            "Adapter": "itc",
            "ExtraItcOperators": "4",
            "CheapEvaluation": "true",
            "RuntimeControllerEnabled": "true",
            "RuntimeControllerActionSet": "exact_sub",
            "RuntimeControllerBudgetMs": "3000",
            "RuntimeControllerMaxCheckpoints": "1",
            "RuntimeControllerEveryNIterations": "1",
            "RuntimeControllerMinStagnation": "10",
            "RuntimeControllerMinIntervalMs": "40000",
            "RuntimeControllerMaxMilliseconds": "7000",
            "RuntimeControllerRecoveryMs": "3000",
            "RuntimeControllerMinGain": "1",
        },
    ),
    Config(
        "itc4-continue-late1-g1000",
        {
            "Adapter": "itc",
            "ExtraItcOperators": "4",
            "CheapEvaluation": "true",
            "RuntimeControllerEnabled": "true",
            "RuntimeControllerActionSet": "continue",
            "RuntimeControllerBudgetMs": "2000",
            "RuntimeControllerMaxCheckpoints": "1",
            "RuntimeControllerEveryNIterations": "1",
            "RuntimeControllerMinStagnation": "10",
            "RuntimeControllerMinIntervalMs": "40000",
            "RuntimeControllerMaxMilliseconds": "6000",
            "RuntimeControllerRecoveryMs": "3000",
            "RuntimeControllerMinGain": "1000",
        },
    ),
    Config(
        "itc4-continue-late1-g3000",
        {
            "Adapter": "itc",
            "ExtraItcOperators": "4",
            "CheapEvaluation": "true",
            "RuntimeControllerEnabled": "true",
            "RuntimeControllerActionSet": "continue",
            "RuntimeControllerBudgetMs": "2000",
            "RuntimeControllerMaxCheckpoints": "1",
            "RuntimeControllerEveryNIterations": "1",
            "RuntimeControllerMinStagnation": "10",
            "RuntimeControllerMinIntervalMs": "40000",
            "RuntimeControllerMaxMilliseconds": "6000",
            "RuntimeControllerRecoveryMs": "3000",
            "RuntimeControllerMinGain": "3000",
        },
    ),
    Config(
        "itc4-lns-late1",
        {
            "Adapter": "itc",
            "ExtraItcOperators": "4",
            "CheapEvaluation": "true",
            "RuntimeControllerEnabled": "true",
            "RuntimeControllerActionSet": "targeted_lns",
            "RuntimeControllerBudgetMs": "3000",
            "RuntimeControllerMaxCheckpoints": "1",
            "RuntimeControllerEveryNIterations": "1",
            "RuntimeControllerMinStagnation": "10",
            "RuntimeControllerMinIntervalMs": "40000",
            "RuntimeControllerMaxMilliseconds": "7000",
            "RuntimeControllerRecoveryMs": "3000",
            "RuntimeControllerMinGain": "1",
        },
    ),
    Config(
        "itc4-switch-late1",
        {
            "Adapter": "itc",
            "ExtraItcOperators": "4",
            "CheapEvaluation": "true",
            "RuntimeControllerEnabled": "true",
            "RuntimeControllerActionSet": "switch_portfolio",
            "RuntimeControllerBudgetMs": "3000",
            "RuntimeControllerMaxCheckpoints": "1",
            "RuntimeControllerEveryNIterations": "1",
            "RuntimeControllerMinStagnation": "10",
            "RuntimeControllerMinIntervalMs": "40000",
            "RuntimeControllerMaxMilliseconds": "7000",
            "RuntimeControllerRecoveryMs": "3000",
            "RuntimeControllerMinGain": "1",
        },
    ),
    Config(
        "itc4-gate-zero",
        {
            "Adapter": "itc",
            "ExtraItcOperators": "4",
            "CheapEvaluation": "true",
            "RuntimeControllerEnabled": "true",
            "RuntimeControllerActionSet": "perturb",
            "RuntimeControllerBudgetMs": "1000",
            "RuntimeControllerMaxCheckpoints": "3",
            "RuntimeControllerEveryNIterations": "1",
            "RuntimeControllerMinStagnation": "10",
            "RuntimeControllerMinIntervalMs": "15000",
            "RuntimeControllerMaxMilliseconds": "16000",
            "RuntimeControllerRecoveryMs": "2000",
            "RuntimeControllerMaxRecentReward": "0",
            "RuntimeControllerRecentRewardWindow": "12",
            "RuntimeControllerMinGain": "1",
        },
    ),
    Config(
        "itc4-noils",
        {
            "Adapter": "itc",
            "ExtraItcOperators": "4",
            "CheapEvaluation": "true",
            "IlsStagnationLimit": "0",
        },
    ),
    Config(
        "itc4-noils-gate-zero",
        {
            "Adapter": "itc",
            "ExtraItcOperators": "4",
            "CheapEvaluation": "true",
            "IlsStagnationLimit": "0",
            "RuntimeControllerEnabled": "true",
            "RuntimeControllerActionSet": "perturb",
            "RuntimeControllerBudgetMs": "1000",
            "RuntimeControllerMaxCheckpoints": "3",
            "RuntimeControllerEveryNIterations": "1",
            "RuntimeControllerMinStagnation": "10",
            "RuntimeControllerMinIntervalMs": "15000",
            "RuntimeControllerMaxMilliseconds": "16000",
            "RuntimeControllerRecoveryMs": "2000",
            "RuntimeControllerMaxRecentReward": "0",
            "RuntimeControllerRecentRewardWindow": "12",
            "RuntimeControllerMinGain": "1",
        },
    ),
    Config(
        "itc4-gate-zero-lns",
        {
            "Adapter": "itc",
            "ExtraItcOperators": "4",
            "CheapEvaluation": "true",
            "RuntimeControllerEnabled": "true",
            "RuntimeControllerActionSet": "targeted_lns",
            "RuntimeControllerBudgetMs": "1000",
            "RuntimeControllerMaxCheckpoints": "3",
            "RuntimeControllerEveryNIterations": "1",
            "RuntimeControllerMinStagnation": "10",
            "RuntimeControllerMinIntervalMs": "15000",
            "RuntimeControllerMaxMilliseconds": "16000",
            "RuntimeControllerRecoveryMs": "2000",
            "RuntimeControllerMaxRecentReward": "0",
            "RuntimeControllerRecentRewardWindow": "12",
            "RuntimeControllerMinGain": "1",
        },
    ),
    Config(
        "itc4-lns-late3",
        {
            "Adapter": "itc",
            "ExtraItcOperators": "4",
            "CheapEvaluation": "true",
            "RuntimeControllerEnabled": "true",
            "RuntimeControllerActionSet": "targeted_lns",
            "RuntimeControllerBudgetMs": "1000",
            "RuntimeControllerMaxCheckpoints": "3",
            "RuntimeControllerEveryNIterations": "1",
            "RuntimeControllerMinStagnation": "10",
            "RuntimeControllerMinIntervalMs": "15000",
            "RuntimeControllerMaxMilliseconds": "16000",
            "RuntimeControllerRecoveryMs": "2000",
            "RuntimeControllerMinGain": "1",
        },
    ),
    Config(
        "itc4-perturb-late2",
        {
            "Adapter": "itc",
            "ExtraItcOperators": "4",
            "CheapEvaluation": "true",
            "RuntimeControllerEnabled": "true",
            "RuntimeControllerActionSet": "perturb",
            "RuntimeControllerBudgetMs": "1000",
            "RuntimeControllerMaxCheckpoints": "2",
            "RuntimeControllerEveryNIterations": "1",
            "RuntimeControllerMinStagnation": "10",
            "RuntimeControllerMinIntervalMs": "25000",
            "RuntimeControllerMaxMilliseconds": "12000",
            "RuntimeControllerRecoveryMs": "2000",
            "RuntimeControllerMinGain": "1",
        },
    ),
    Config(
        "itc3-ils",
        {
            "Adapter": "itc",
            "ExtraItcOperators": "3",
            "CheapEvaluation": "true",
            "IlsStagnationLimit": "10",
            "IlsChainKickLoss": "3000",
            "IlsChainKickMoves": "3",
        },
    ),
    Config(
        "series-ils",
        {
            "Adapter": "series",
            "AdaptiveOperationPortfolio": "true",
            "ExtraItcOperators": "0",
            "CheapEvaluation": "true",
            "IlsStagnationLimit": "10",
            "IlsChainKickLoss": "3000",
            "IlsChainKickMoves": "3",
        },
    ),
]


def run_cell(
    instance: Instance,
    config: Config,
    repeat: int,
    timeout: int,
    root: str,
) -> dict[str, Any]:
    out_dir = os.path.join(
        root,
        "experiments",
        "learned-search",
        "data",
        "portfolio-bench",
        instance.name,
        config.name,
        f"r{repeat}",
    )
    shutil.rmtree(out_dir, ignore_errors=True)
    os.makedirs(out_dir, exist_ok=True)

    params = {
        "MaxIterations": "1",
        "TimeoutInSeconds": str(timeout),
        "ResultsCount": "1",
        "InitialPopulationSize": "1",
        "GeneticIterations": "100000",
        "IgnoreClassrooms": "true",
    }
    params.update(config.params)
    if instance.seed:
        params["SeedSchedule"] = instance.seed

    command = [
        "dotnet",
        "run",
        "--project",
        "itc2019-benchmark/runner",
        "-c",
        "Release",
        "--no-build",
        "--",
        instance.data,
        out_dir,
        "genetic",
        *[f"{key}={value}" for key, value in params.items()],
    ]
    try:
        completed = subprocess.run(
            command,
            cwd=root,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            text=True,
            timeout=timeout + 180,
        )
    except subprocess.TimeoutExpired:
        return {
            "instance": instance.name,
            "config": config.name,
            "repeat": repeat,
            "score": None,
            "seconds": None,
            "error": "process_timeout",
            "out_dir": out_dir,
        }

    run_files = sorted(
        glob.glob(os.path.join(out_dir, "run-genetic-*.json")),
        key=os.path.getmtime,
    )
    score = None
    seconds = None
    error = None
    if run_files:
        try:
            payload = json.load(open(run_files[-1]))
            results = payload.get("results") or []
            if results:
                score = results[0].get("totalEstimation")
            seconds = payload.get("runSeconds")
        except (OSError, json.JSONDecodeError) as exc:
            error = f"parse: {exc}"
    else:
        error = "no_run_file"

    return {
        "instance": instance.name,
        "config": config.name,
        "repeat": repeat,
        "score": score,
        "seconds": seconds,
        "error": error,
        "out_dir": out_dir,
        "returncode": completed.returncode,
    }


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--repeats", type=int, default=1)
    parser.add_argument("--timeout", type=int, default=60)
    parser.add_argument("--workers", type=int, default=4)
    parser.add_argument("--instances", default="", help="comma-separated subset")
    parser.add_argument("--configs", default="", help="comma-separated subset")
    parser.add_argument(
        "--out", default="experiments/learned-search/data/portfolio-bench-pilot.json"
    )
    parser.add_argument("--root", default=os.getcwd())
    args = parser.parse_args()

    root = os.path.abspath(args.root)
    instances = INSTANCES
    configs = CONFIGS
    if args.instances:
        wanted = {value.strip() for value in args.instances.split(",") if value.strip()}
        instances = [instance for instance in INSTANCES if instance.name in wanted]
    if args.configs:
        wanted = {value.strip() for value in args.configs.split(",") if value.strip()}
        configs = [config for config in CONFIGS if config.name in wanted]
    if not instances or not configs:
        print("no instances/configs selected")
        return 1
    tasks = [
        (instance, config, repeat)
        for instance in instances
        for config in configs
        for repeat in range(args.repeats)
    ]
    print(f"running {len(tasks)} cells ({len(instances)} instances x {len(configs)} configs x {args.repeats})")
    rows: list[dict[str, Any]] = []
    with ThreadPoolExecutor(max_workers=args.workers) as pool:
        futures = {
            pool.submit(
                run_cell, instance, config, repeat, args.timeout, root
            ): (instance.name, config.name, repeat)
            for instance, config, repeat in tasks
        }
        for completed, future in enumerate(as_completed(futures), start=1):
            row = future.result()
            rows.append(row)
            print(
                f"[{completed}/{len(tasks)}] {row['instance']:18s} "
                f"{row['config']:16s} r{row['repeat']} "
                f"score={row['score']} secs={row['seconds']} err={row['error']}"
            )

    rows.sort(key=lambda row: (row["instance"], row["config"], row["repeat"]))
    os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
    with open(args.out, "w", encoding="utf-8") as handle:
        json.dump(rows, handle, indent=2)
    print(f"\nwrote {args.out}")

    # Quick summary: best config per instance.
    by_instance: dict[str, list[dict[str, Any]]] = {}
    for row in rows:
        by_instance.setdefault(row["instance"], []).append(row)
    print("\nbest config per instance:")
    for instance, items in sorted(by_instance.items()):
        valid = [item for item in items if item["score"] is not None]
        if not valid:
            print(f"  {instance:18s} no valid runs")
            continue
        best = max(valid, key=lambda item: item["score"])
        print(
            f"  {instance:18s} {best['config']:16s} score={best['score']}"
        )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
