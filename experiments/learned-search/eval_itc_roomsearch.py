#!/usr/bin/env python3
"""Evaluate the roomsearch post-pass as a room-aware ITC action.

For each portfolio-gate ITC run, take the solver's final time schedule, run
`tools/roomsearch.py` for a fixed budget, then score with the official
`tools/score.py`. This is a B2 validation: does a room-aware action create
official-score value that the time-only portfolio did not measure?

Usage:
    python3 experiments/learned-search/eval_itc_roomsearch.py \
      --time-limit 10 --workers 3 \
      --out experiments/learned-search/data/itc-roomsearch.json
"""

from __future__ import annotations

import argparse
import glob
import json
import os
import re
import subprocess
from concurrent.futures import ThreadPoolExecutor, as_completed
from typing import Any

INSTANCES = ["lums-spr18", "lums-fal17", "tg-spr18", "tg-fal17"]


def run_one(
    root: str,
    instance: str,
    seed: int,
    time_limit: float,
    score_seed: int,
) -> dict[str, Any]:
    run_files = sorted(
        glob.glob(
            os.path.join(
                root,
                "experiments",
                "learned-search",
                "data",
                "portfolio-v2-gate",
                f"{instance}-s{seed}",
                "run-genetic-*.json",
            )
        ),
        key=os.path.getmtime,
    )
    if not run_files:
        return {
            "instance": instance,
            "seed": seed,
            "error": "missing run file",
        }
    run_file = run_files[-1]
    out_sol = f"/tmp/{instance}-s{seed}-roomsearch-{int(time_limit)}.json"
    tools = os.path.join(root, "itc2019-benchmark", "tools")
    meta = os.path.join(root, "itc2019-benchmark", "out", instance, "meta.json")
    data = os.path.join(
        root, "itc2019-benchmark", "data", f"{instance}_reduced.xml"
    )
    command = [
        "python3",
        os.path.join(tools, "roomsearch.py"),
        meta,
        run_file,
        out_sol,
        f"TimeLimit={time_limit}",
        f"Seed={seed}",
        "Verbose=0",
    ]
    try:
        completed = subprocess.run(
            command,
            cwd=os.path.join(root, "itc2019-benchmark"),
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            text=True,
            timeout=time_limit + 120,
        )
    except subprocess.TimeoutExpired:
        return {"instance": instance, "seed": seed, "error": "roomsearch_timeout"}
    if completed.returncode != 0 or not os.path.exists(out_sol):
        return {
            "instance": instance,
            "seed": seed,
            "error": f"roomsearch_failed: {completed.stdout[-300:]}",
        }

    score = subprocess.run(
        [
            "python3",
            os.path.join(tools, "score.py"),
            data,
            out_sol,
        ],
        cwd=os.path.join(root, "itc2019-benchmark"),
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
        timeout=120,
    )
    text = score.stdout
    # score.py prints a JSON report after a short header; take the last JSON object.
    match = re.search(r"(\{.*\})\s*$", text, re.S)
    if not match:
        return {
            "instance": instance,
            "seed": seed,
            "error": f"score_parse_failed: {text[-300:]}",
            "roomsearch": completed.stdout[-300:],
        }
    try:
        report = json.loads(match.group(1))
    except json.JSONDecodeError as exc:
        return {
            "instance": instance,
            "seed": seed,
            "error": f"score_json_failed: {exc}",
            "roomsearch": completed.stdout[-300:],
        }
    return {
        "instance": instance,
        "seed": seed,
        "run_file": run_file,
        "official_total": report.get("cost", {}).get("total"),
        "hard_violations": report.get("hard_violations"),
        "n_violations": report.get("n_violations"),
        "room_collisions": sum(
            1
            for item in (report.get("violations") or [])
            if isinstance(item, list) and item and item[0] == "room-collision"
        ),
        "valid": (
            report.get("hard_violations") == 0
            and not any(
                isinstance(item, list) and item and item[0] == "room-collision"
                for item in (report.get("violations") or [])
            )
        ),
        "soft": report.get("soft_violation_counts"),
    }


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--time-limit", type=float, default=10.0)
    parser.add_argument("--workers", type=int, default=3)
    parser.add_argument("--seeds", default="1,2,3,4,5")
    parser.add_argument("--instances", default=",".join(INSTANCES))
    parser.add_argument(
        "--out", default="experiments/learned-search/data/itc-roomsearch.json"
    )
    parser.add_argument("--root", default=os.getcwd())
    args = parser.parse_args()

    root = os.path.abspath(args.root)
    seeds = [int(value) for value in args.seeds.split(",") if value.strip()]
    instances = [value for value in args.instances.split(",") if value.strip()]
    jobs = [(instance, seed) for instance in instances for seed in seeds]
    rows = []
    with ThreadPoolExecutor(max_workers=args.workers) as pool:
        futures = {
            pool.submit(run_one, root, instance, seed, args.time_limit, seed): (
                instance,
                seed,
            )
            for instance, seed in jobs
        }
        for completed, future in enumerate(as_completed(futures), 1):
            row = future.result()
            rows.append(row)
            print(
                f"[{completed}/{len(jobs)}] {row['instance']}-s{row['seed']} "
                f"total={row.get('official_total')} "
                f"hard={row.get('hard_violations')} err={row.get('error')}"
            )
    rows.sort(key=lambda row: (row["instance"], row["seed"]))
    with open(os.path.join(root, args.out), "w", encoding="utf-8") as handle:
        json.dump(rows, handle, indent=2)
    print(f"wrote {args.out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
