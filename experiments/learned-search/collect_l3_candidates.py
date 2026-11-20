#!/usr/bin/env python3
"""Collect L3 candidate/strategy headroom data on production.

Each run captures one late-stagnation state and measures several candidate
strategies plus a paired `continue` baseline at equal wall-clock.

Usage:
    python3 experiments/learned-search/collect_l3_candidates.py \
      --runs 20 --workers 4 --timeout 60 \
      --out-root experiments/learned-search/data/l3-candidates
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


def run_job(
    job: Job,
    root: str,
    data: str,
    timeout: int,
    budget_ms: int,
    recovery_ms: int,
    max_per_state: int,
    min_stagnation: int,
    min_interval_ms: int,
    adapter: str,
    ignore_classrooms: bool,
    strategy_set: str,
    seed_schedule: str,
) -> dict[str, Any]:
    shutil.rmtree(job.out_dir, ignore_errors=True)
    os.makedirs(job.out_dir, exist_ok=True)

    params = {
        "MaxIterations": "1",
        "TimeoutInSeconds": str(timeout),
        "ResultsCount": "1",
        "InitialPopulationSize": "1",
        "GeneticIterations": "100000",
        "IgnoreClassrooms": "true" if ignore_classrooms else "false",
        "Adapter": adapter,
        "ExtraItcOperators": "4",
        "CheapEvaluation": "true",
        "CandidateCollectionEnabled": "true",
        "CandidateMaxPerState": str(max_per_state),
        "CandidateBudgetMs": str(budget_ms),
        "CandidateRecoveryMs": str(recovery_ms),
        "CandidateSeriesCount": "6",
        "CandidateRandomCount": "4",
        "CandidateMaxStates": "1",
        "CandidateEveryNIterations": "1",
        "CandidateMinStagnation": str(min_stagnation),
        "CandidateMinIntervalMs": str(min_interval_ms),
        "CandidateMaxMilliseconds": "50000",
        "CandidateSource": "best",
        "CandidateExactMaxNodes": "30000",
        "CandidateStrategySet": strategy_set,
        "SnapshotDirectory": job.out_dir,
        "SnapshotRunId": job.run_id,
    }
    if seed_schedule:
        params["SeedSchedule"] = seed_schedule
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
        if name.startswith("candidate-decisions-") and name.endswith(".jsonl")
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
    parser.add_argument("--budget-ms", type=int, default=2000)
    parser.add_argument("--recovery-ms", type=int, default=2000)
    parser.add_argument("--max-per-state", type=int, default=8)
    parser.add_argument("--min-stagnation", type=int, default=8)
    parser.add_argument("--min-interval-ms", type=int, default=20000)
    parser.add_argument("--data", default=PRODUCTION_DATA)
    parser.add_argument("--adapter", default="itc")
    parser.add_argument(
        "--ignore-classrooms",
        action="store_true",
        default=True,
        help="Pass IgnoreClassrooms=true (default; use --no-ignore-classrooms for ITC rooms)",
    )
    parser.add_argument(
        "--no-ignore-classrooms",
        dest="ignore_classrooms",
        action="store_false",
        help="Keep classroom constraints (ITC)",
    )
    parser.add_argument(
        "--strategy-set",
        default="",
        help="Comma-separated CandidateStrategySet (empty = all)",
    )
    parser.add_argument(
        "--seed-schedule",
        default="",
        help="Optional SeedSchedule JSON path (ITC seed run)",
    )
    parser.add_argument(
        "--resume",
        action="store_true",
        help="Skip runs that already have a candidate-decisions JSONL",
    )
    parser.add_argument(
        "--out-root",
        default="experiments/learned-search/data/l3-candidates",
    )
    parser.add_argument("--root", default=os.getcwd())
    args = parser.parse_args()

    root = os.path.abspath(args.root)
    jobs = []
    for index in range(args.runs):
        run_id = f"l3-s{index + 1:02d}"
        jobs.append(
            Job(
                index=index,
                out_dir=os.path.join(root, args.out_root, run_id),
                run_id=run_id,
            )
        )

    os.makedirs(os.path.join(root, args.out_root), exist_ok=True)

    def has_completed_decisions(out_dir: str) -> bool:
        if not os.path.isdir(out_dir):
            return False
        return any(
            name.startswith("candidate-decisions-")
            and name.endswith(".jsonl")
            and os.path.getsize(os.path.join(out_dir, name)) > 0
            for name in os.listdir(out_dir)
        )

    if args.resume:
        before = len(jobs)
        jobs = [job for job in jobs if not has_completed_decisions(job.out_dir)]
        print(f"resume: {before - len(jobs)} already complete, {len(jobs)} remaining")
    if not jobs:
        print("nothing to do")
        return 0

    print(f"collecting {len(jobs)} L3 candidate runs with {args.workers} workers")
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
                args.max_per_state,
                args.min_stagnation,
                args.min_interval_ms,
                args.adapter,
                args.ignore_classrooms,
                args.strategy_set,
                args.seed_schedule,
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
