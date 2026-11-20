#!/usr/bin/env python3
"""Collect late-checkpoint counterfactuals for the Jev runtime gate.

At each checkpoint the solver forks the current best state and measures
`continue` and `perturb` for a fixed wall-clock budget plus a recovery
horizon. The live search is untouched; the exact solver produces the labels.

Usage:
    python3 experiments/learned-search/collect_checkpoints.py \
      --runs 20 --workers 4 --timeout 60 \
      --out-root experiments/learned-search/data/runtime-checkpoints
"""

from __future__ import annotations

import argparse
import json
import os
import shutil
import subprocess
from concurrent.futures import ThreadPoolExecutor, as_completed
from dataclasses import dataclass
from typing import Any

PRODUCTION_DATA = "benchmark-results/cheapeval-bench-20260830/api-scheduledata.json"


@dataclass
class Job:
    index: int
    out_dir: str
    run_id: str


def make_jobs(root: str, out_root: str, runs: int) -> list[Job]:
    jobs = []
    for index in range(runs):
        run_id = f"checkpoint-s{index + 1:02d}"
        out_dir = os.path.join(root, out_root, run_id)
        jobs.append(Job(index=index, out_dir=out_dir, run_id=run_id))
    return jobs


def run_job(
    job: Job,
    root: str,
    data: str,
    timeout: int,
    budget_ms: int,
    recovery_ms: int,
    checkpoints: int,
    interval_ms: int,
    actions: str,
) -> dict[str, Any]:
    shutil.rmtree(job.out_dir, ignore_errors=True)
    os.makedirs(job.out_dir, exist_ok=True)

    params = {
        "MaxIterations": "1",
        "TimeoutInSeconds": str(timeout),
        "ResultsCount": "1",
        "InitialPopulationSize": "1",
        "GeneticIterations": "100000",
        "IgnoreClassrooms": "true",
        "Adapter": "itc",
        "ExtraItcOperators": "4",
        "CheapEvaluation": "true",
        "StrategicActionsEnabled": "true",
        "StrategicActionSet": actions,
        "StrategicActionBudgetMs": str(budget_ms),
        "StrategicActionRepeats": "1",
        "StrategicActionMaxStates": str(checkpoints),
        "StrategicActionEveryNIterations": "1",
        "StrategicActionMinStagnation": "10",
        "StrategicActionMinIntervalMs": str(interval_ms),
        "StrategicActionMaxMilliseconds": "30000",
        "StrategicActionRecoveryMs": str(recovery_ms),
        "SnapshotDirectory": job.out_dir,
        "SnapshotRunId": job.run_id,
    }
    command = [
        "dotnet",
        "run",
        "--project",
        "itc2019-benchmark/runner",
        "-c",
        "Release",
        "--no-build",
        "--",
        data,
        job.out_dir,
        "genetic",
        *[f"{key}={value}" for key, value in params.items()],
    ]
    log_path = os.path.join(job.out_dir, "run.log")
    try:
        with open(log_path, "w", encoding="utf-8") as log:
            completed = subprocess.run(
                command,
                cwd=root,
                stdout=log,
                stderr=subprocess.STDOUT,
                text=True,
                timeout=timeout + 180,
            )
        returncode = completed.returncode
        error = None
    except subprocess.TimeoutExpired:
        returncode = None
        error = "process_timeout"

    decisions = [
        name
        for name in os.listdir(job.out_dir)
        if name.startswith("action-decisions-") and name.endswith(".jsonl")
    ]
    states = 0
    for name in decisions:
        with open(os.path.join(job.out_dir, name), encoding="utf-8") as handle:
            states += sum(1 for line in handle if line.strip())

    return {
        "index": job.index,
        "run_id": job.run_id,
        "out_dir": job.out_dir,
        "returncode": returncode,
        "error": error,
        "states": states,
    }


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--runs", type=int, default=20)
    parser.add_argument("--workers", type=int, default=4)
    parser.add_argument("--timeout", type=int, default=60)
    parser.add_argument("--budget-ms", type=int, default=1000)
    parser.add_argument("--recovery-ms", type=int, default=2000)
    parser.add_argument("--checkpoints", type=int, default=3)
    parser.add_argument("--interval-ms", type=int, default=15000)
    parser.add_argument("--actions", default="continue,perturb")
    parser.add_argument("--data", default=PRODUCTION_DATA)
    parser.add_argument(
        "--out-root",
        default="experiments/learned-search/data/runtime-checkpoints",
    )
    parser.add_argument("--root", default=os.getcwd())
    parser.add_argument("--resume", action="store_true")
    args = parser.parse_args()

    root = os.path.abspath(args.root)
    jobs = make_jobs(root, args.out_root, args.runs)
    if args.resume:
        jobs = [
            job
            for job in jobs
            if not (
                os.path.isdir(job.out_dir)
                and any(
                    name.startswith("action-decisions-") and name.endswith(".jsonl")
                    for name in os.listdir(job.out_dir)
                )
            )
        ]

    os.makedirs(os.path.join(root, args.out_root), exist_ok=True)
    print(f"collecting {len(jobs)} checkpoint runs with {args.workers} workers")
    rows = []
    with ThreadPoolExecutor(max_workers=args.workers) as pool:
        futures = {
            pool.submit(
                run_job,
                job,
                root,
                args.data,
                args.timeout,
                args.budget_ms,
                args.recovery_ms,
                args.checkpoints,
                args.interval_ms,
                args.actions,
            ): job
            for job in jobs
        }
        for done, future in enumerate(as_completed(futures), 1):
            row = future.result()
            rows.append(row)
            print(
                f"[{done}/{len(jobs)}] {row['run_id']} states={row['states']} "
                f"rc={row['returncode']} err={row['error']}"
            )

    manifest_path = os.path.join(root, args.out_root, "manifest.json")
    with open(manifest_path, "w", encoding="utf-8") as handle:
        json.dump(sorted(rows, key=lambda row: row["index"]), handle, indent=2)
    print(f"wrote {manifest_path}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
