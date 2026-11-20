#!/usr/bin/env python3
"""Collect the 25-run strategy-portfolio gate.

Each run starts from the `itc4` config, advances the search normally, and at
checkpoints forks the current best state for six existing strategies:

    continue, perturb, targeted_lns, exact_sub, ejection_chain, switch_portfolio

The live search is not changed. Each fork gets a 2 s action + 2 s recovery
budget. The exact solver writes the state card and all counterfactual outcomes
to `action-decisions-*.jsonl`.

This is the Stage-1 meta-gap gate: 5 instances x 5 seeds = 25 main runs.
If the oracle over these strategies is not meaningfully above the best fixed
strategy, no model is trained.

Usage:
    python3 experiments/learned-search/collect_portfolio_gate.py \
      --workers 3 --timeout 270 --checkpoints 8 \
      --out-root experiments/learned-search/data/portfolio-v2-gate
"""

from __future__ import annotations

import argparse
import glob
import json
import os
import shutil
import subprocess
import threading
from concurrent.futures import ThreadPoolExecutor, as_completed
from dataclasses import dataclass
from typing import Any


@dataclass(frozen=True)
class Instance:
    name: str
    data: str
    seed_schedule: str | None = None
    ignore_classrooms: bool = True


INSTANCES = [
    Instance(
        "production-faculty",
        "benchmark-results/cheapeval-bench-20260830/api-scheduledata.json",
        None,
        True,
    ),
    Instance(
        "tg-spr18",
        "itc2019-benchmark/out/tg-spr18/api-scheduledata.json",
        "itc2019-benchmark/out/tg-spr18/seed/lns-300-run.json",
        True,
    ),
    Instance(
        "tg-fal17",
        "itc2019-benchmark/out/tg-fal17/api-scheduledata.json",
        "itc2019-benchmark/out/tg-fal17/seed-7800-run.json",
        True,
    ),
    Instance(
        "lums-spr18",
        "itc2019-benchmark/out/lums-spr18/api-scheduledata.json",
        "itc2019-benchmark/out/lums-spr18/seed/lns-300-run.json",
        True,
    ),
    Instance(
        "lums-fal17",
        "itc2019-benchmark/out/lums-fal17/api-scheduledata.json",
        "itc2019-benchmark/out/lums-fal17/seed/lns-300-run.json",
        True,
    ),
]

ACTIONS = "continue,perturb,targeted_lns,exact_sub,ejection_chain,switch_portfolio"


@dataclass(frozen=True)
class Job:
    instance: Instance
    seed: int

    @property
    def run_id(self) -> str:
        return f"{self.instance.name}-s{self.seed}"


def run_job(
    job: Job,
    root: str,
    out_root: str,
    timeout: int,
    checkpoints: int,
    budget_ms: int,
    recovery_ms: int,
    interval_iterations: int,
    max_ms: int,
    actions: str,
    min_stagnation: int,
) -> dict[str, Any]:
    instance = job.instance
    out_dir = os.path.join(root, out_root, job.run_id)
    shutil.rmtree(out_dir, ignore_errors=True)
    os.makedirs(out_dir, exist_ok=True)

    data_path = os.path.join(root, instance.data)
    if not os.path.exists(data_path):
        return {
            "run_id": job.run_id,
            "instance": instance.name,
            "seed": job.seed,
            "out_dir": out_dir,
            "returncode": None,
            "error": f"missing data: {instance.data}",
            "states": 0,
            "score": None,
            "run_seconds": None,
        }

    params = {
        "MaxIterations": "1",
        "TimeoutInSeconds": str(timeout),
        "ResultsCount": "1",
        "InitialPopulationSize": "1",
        "GeneticIterations": "100000",
        "IgnoreClassrooms": "true" if instance.ignore_classrooms else "false",
        "RandomSeed": str(job.seed),
        "Adapter": "itc",
        "ExtraItcOperators": "4",
        "CheapEvaluation": "true",
        "StrategicActionsEnabled": "true",
        "StrategicActionSet": actions,
        "StrategicActionBudgetMs": str(budget_ms),
        "StrategicActionRecoveryMs": str(recovery_ms),
        "StrategicActionRepeats": "1",
        "StrategicActionMaxStates": str(checkpoints),
        "StrategicActionEveryNIterations": str(interval_iterations),
        "StrategicActionMinStagnation": str(min_stagnation),
        "StrategicActionMinIntervalMs": "0",
        "StrategicActionMaxMilliseconds": str(max_ms),
        "StrategicActionSource": "best",
        "SnapshotDirectory": out_dir,
        "SnapshotRunId": job.run_id,
    }
    if instance.seed_schedule:
        seed_path = os.path.join(root, instance.seed_schedule)
        if not os.path.exists(seed_path):
            return {
                "run_id": job.run_id,
                "instance": instance.name,
                "seed": job.seed,
                "out_dir": out_dir,
                "returncode": None,
                "error": f"missing seed schedule: {instance.seed_schedule}",
                "states": 0,
                "score": None,
                "run_seconds": None,
            }
        params["SeedSchedule"] = instance.seed_schedule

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
    log_path = os.path.join(out_dir, "run.log")
    try:
        with open(log_path, "w", encoding="utf-8") as log:
            completed = subprocess.run(
                command,
                cwd=root,
                stdout=log,
                stderr=subprocess.STDOUT,
                text=True,
                timeout=timeout + 300,
            )
        returncode = completed.returncode
        error = None
    except subprocess.TimeoutExpired:
        returncode = None
        error = "process_timeout"

    decisions = sorted(
        glob.glob(os.path.join(out_dir, "action-decisions-*.jsonl")),
        key=os.path.getmtime,
    )
    states = 0
    for path in decisions:
        with open(path, encoding="utf-8") as handle:
            states += sum(1 for line in handle if line.strip())

    run_files = sorted(
        glob.glob(os.path.join(out_dir, "run-genetic-*.json")),
        key=os.path.getmtime,
    )
    score = None
    run_seconds = None
    if run_files:
        try:
            payload = json.load(open(run_files[-1], encoding="utf-8"))
            results = payload.get("results") or []
            if results:
                score = max(
                    (item.get("totalEstimation") for item in results
                     if item.get("totalEstimation") is not None),
                    default=None,
                )
            run_seconds = payload.get("runSeconds")
        except (OSError, json.JSONDecodeError):
            pass

    return {
        "run_id": job.run_id,
        "instance": instance.name,
        "seed": job.seed,
        "out_dir": out_dir,
        "returncode": returncode,
        "error": error,
        "states": states,
        "score": score,
        "run_seconds": run_seconds,
        "params": params,
        "timeout": timeout,
        "checkpoints": checkpoints,
        "budget_ms": budget_ms,
        "recovery_ms": recovery_ms,
        "interval_iterations": interval_iterations,
        "min_stagnation": min_stagnation,
    }


def load_manifest(path: str) -> list[dict[str, Any]]:
    if not os.path.exists(path):
        return []
    try:
        data = json.load(open(path, encoding="utf-8"))
        return data if isinstance(data, list) else []
    except (OSError, json.JSONDecodeError):
        return []


def write_manifest(path: str, rows: list[dict[str, Any]]) -> None:
    os.makedirs(os.path.dirname(os.path.abspath(path)), exist_ok=True)
    tmp = f"{path}.tmp"
    with open(tmp, "w", encoding="utf-8") as handle:
        json.dump(sorted(rows, key=lambda row: (row["instance"], row["seed"])), handle, indent=2)
    os.replace(tmp, path)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--workers", type=int, default=3)
    parser.add_argument("--timeout", type=int, default=270)
    parser.add_argument("--checkpoints", type=int, default=8)
    parser.add_argument("--budget-ms", type=int, default=2000)
    parser.add_argument("--recovery-ms", type=int, default=2000)
    parser.add_argument("--interval-iterations", type=int, default=25)
    parser.add_argument("--min-stagnation", type=int, default=5)
    parser.add_argument("--max-ms", type=int, default=210000)
    parser.add_argument("--actions", default=ACTIONS)
    parser.add_argument("--seeds", default="1,2,3,4,5")
    parser.add_argument("--instances", default="", help="comma-separated subset")
    parser.add_argument(
        "--out-root",
        default="experiments/learned-search/data/portfolio-v2-gate",
    )
    parser.add_argument("--root", default=os.getcwd())
    parser.add_argument("--resume", action="store_true", default=True)
    parser.add_argument("--no-resume", dest="resume", action="store_false")
    args = parser.parse_args()

    root = os.path.abspath(args.root)
    seeds = [int(value) for value in args.seeds.split(",") if value.strip()]
    instances = INSTANCES
    if args.instances:
        wanted = {value.strip() for value in args.instances.split(",") if value.strip()}
        instances = [instance for instance in INSTANCES if instance.name in wanted]
    jobs = [Job(instance=instance, seed=seed) for instance in instances for seed in seeds]
    if not jobs:
        print("no jobs selected")
        return 1

    manifest_path = os.path.join(root, args.out_root, "manifest.json")
    existing = load_manifest(manifest_path)
    done = {
        row["run_id"]
        for row in existing
        if row.get("returncode") == 0
        and not row.get("error")
        and int(row.get("states") or 0) >= args.checkpoints
    }
    if args.resume:
        jobs = [job for job in jobs if job.run_id not in done]
    if not jobs:
        print("all runs already complete")
        return 0

    print(
        f"collecting {len(jobs)} strategy-portfolio runs with {args.workers} workers "
        f"({len(instances)} instances x {len(seeds)} seeds; "
        f"{args.checkpoints} checkpoints; {args.budget_ms}ms action + "
        f"{args.recovery_ms}ms recovery)"
    )
    rows = list(existing)
    lock = threading.Lock()
    with ThreadPoolExecutor(max_workers=args.workers) as pool:
        futures = {
            pool.submit(
                run_job,
                job,
                root,
                args.out_root,
                args.timeout,
                args.checkpoints,
                args.budget_ms,
                args.recovery_ms,
                args.interval_iterations,
                args.max_ms,
                args.actions,
                args.min_stagnation,
            ): job
            for job in jobs
        }
        for completed, future in enumerate(as_completed(futures), start=1):
            row = future.result()
            with lock:
                rows = [item for item in rows if item.get("run_id") != row["run_id"]]
                rows.append(row)
                write_manifest(manifest_path, rows)
            print(
                f"[{completed}/{len(jobs)}] {row['run_id']:28s} "
                f"states={row['states']} score={row['score']} "
                f"secs={row['run_seconds']} rc={row['returncode']} "
                f"err={row['error']}"
            )

    write_manifest(manifest_path, rows)
    print(f"wrote {manifest_path}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
