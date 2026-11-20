#!/usr/bin/env python3
"""Analyze the L3 candidate/strategy headroom dataset.

Each `candidate-decisions-*.jsonl` row contains a paired `continue` baseline
and several candidate strategies (targeted LNS, exact sub-neighbourhood,
rule-family, multi-hotspot). The key gate is:

    oracle candidate gain - continue gain

If that gap is small, no Jev ranker can help; improve the action generator.

Usage:
    python3 experiments/learned-search/l3_candidates.py \
      --root experiments/learned-search/data/l3-candidates \
      --out experiments/learned-search/data/l3-candidates-analysis.json
"""

from __future__ import annotations

import argparse
import glob
import json
import os
from collections import defaultdict
from typing import Any

import numpy as np


def load_rows(root: str) -> list[dict[str, Any]]:
    rows: list[dict[str, Any]] = []
    for path in sorted(glob.glob(os.path.join(root, "**", "candidate-decisions-*.jsonl"), recursive=True)):
        with open(path, encoding="utf-8") as handle:
            for line in handle:
                line = line.strip()
                if not line:
                    continue
                payload = json.loads(line)
                candidates = payload.get("candidates") or []
                if not candidates:
                    continue
                rows.append(
                    {
                        "run_id": payload.get("run_id") or payload.get("snapshot_id"),
                        "snapshot_id": payload.get("snapshot_id"),
                        "iteration": payload.get("iteration"),
                        "continue_gain": float(payload.get("continue_recovery_best_gain") or 0),
                        "candidates": candidates,
                    }
                )
    return rows


def summarize_flat(rows: list[dict[str, Any]]) -> dict[str, Any]:
    states = len(rows)
    continue_gain = np.array([row["continue_gain"] for row in rows], dtype=float)
    oracle_gain = np.array(
        [max(c["recovery_best_gain"] for c in row["candidates"]) for row in rows],
        dtype=float,
    )
    oracle_delta = oracle_gain - continue_gain
    best_candidate_positive = np.array(
        [any(c["recovery_best_gain"] > row["continue_gain"] for c in row["candidates"]) for row in rows],
        dtype=bool,
    )
    return {
        "states": states,
        "runs": len({row["run_id"] for row in rows}),
        "continue_mean": float(continue_gain.mean()),
        "oracle_mean": float(oracle_gain.mean()),
        "oracle_delta_mean": float(oracle_delta.mean()),
        "oracle_delta_median": float(np.median(oracle_delta)),
        "oracle_delta_positive_rate": float((oracle_delta > 0).mean()),
        "state_has_candidate_above_continue_rate": float(best_candidate_positive.mean()),
    }


def strategy_table(rows: list[dict[str, Any]]) -> list[dict[str, Any]]:
    by_strategy: dict[str, list[dict[str, Any]]] = defaultdict(list)
    for row in rows:
        for candidate in row["candidates"]:
            strategy = candidate["candidate"].get("strategy", "unknown")
            by_strategy[strategy].append(
                {
                    "gain": float(candidate["recovery_best_gain"]),
                    "continue": float(row["continue_gain"]),
                    "delta": float(candidate["recovery_best_gain"]) - float(row["continue_gain"]),
                    "time_ms": float(candidate.get("time_ms") or 0)
                    + float(candidate.get("recovery_time_ms") or 0),
                    "series": len(candidate["candidate"].get("series_ids") or []),
                }
            )
    result = []
    for strategy, values in sorted(by_strategy.items()):
        gains = np.array([v["gain"] for v in values], dtype=float)
        deltas = np.array([v["delta"] for v in values], dtype=float)
        times = np.array([v["time_ms"] for v in values], dtype=float)
        result.append(
            {
                "strategy": strategy,
                "count": len(values),
                "mean_gain": float(gains.mean()),
                "median_gain": float(np.median(gains)),
                "mean_delta_vs_continue": float(deltas.mean()),
                "median_delta_vs_continue": float(np.median(deltas)),
                "positive_delta_rate": float((deltas > 0).mean()),
                "mean_time_ms": float(times.mean()),
                "mean_series": float(np.mean([v["series"] for v in values])),
            }
        )
    return result


def source_table(rows: list[dict[str, Any]]) -> list[dict[str, Any]]:
    by_source: dict[str, list[dict[str, Any]]] = defaultdict(list)
    for row in rows:
        for candidate in row["candidates"]:
            source = candidate["candidate"].get("source", "unknown")
            by_source[source].append(
                {
                    "gain": float(candidate["recovery_best_gain"]),
                    "continue": float(row["continue_gain"]),
                    "delta": float(candidate["recovery_best_gain"]) - float(row["continue_gain"]),
                    "time_ms": float(candidate.get("time_ms") or 0)
                    + float(candidate.get("recovery_time_ms") or 0),
                    "series": len(candidate["candidate"].get("series_ids") or []),
                }
            )
    result = []
    for source, values in sorted(by_source.items()):
        gains = np.array([v["gain"] for v in values], dtype=float)
        deltas = np.array([v["delta"] for v in values], dtype=float)
        times = np.array([v["time_ms"] for v in values], dtype=float)
        result.append(
            {
                "source": source,
                "count": len(values),
                "mean_gain": float(gains.mean()),
                "mean_delta_vs_continue": float(deltas.mean()),
                "positive_delta_rate": float((deltas > 0).mean()),
                "mean_time_ms": float(times.mean()),
                "mean_series": float(np.mean([v["series"] for v in values])),
            }
        )
    return result


def strategy_choice(rows: list[dict[str, Any]], strategy: str) -> dict[str, Any]:
    chosen = []
    for row in rows:
        candidates = [
            c for c in row["candidates"]
            if c["candidate"].get("strategy") == strategy
        ]
        if not candidates:
            chosen.append(row["continue_gain"])
            continue
        best = max(candidates, key=lambda c: c["recovery_best_gain"])
        chosen.append(float(best["recovery_best_gain"]))
    chosen_array = np.array(chosen, dtype=float)
    continue_array = np.array([row["continue_gain"] for row in rows], dtype=float)
    return {
        "strategy": strategy,
        "mean_gain": float(chosen_array.mean()),
        "mean_continue": float(continue_array.mean()),
        "mean_delta": float((chosen_array - continue_array).mean()),
        "wins": int((chosen_array > continue_array).sum()),
        "ties": int((chosen_array == continue_array).sum()),
        "losses": int((chosen_array < continue_array).sum()),
    }


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument(
        "--root",
        default="experiments/learned-search/data/l3-candidates",
    )
    parser.add_argument(
        "--out",
        default="experiments/learned-search/data/l3-candidates-analysis.json",
    )
    args = parser.parse_args()

    rows = load_rows(args.root)
    if not rows:
        print("no candidate decision rows found")
        return 1

    result: dict[str, Any] = {
        "root": args.root,
        "summary": summarize_flat(rows),
        "strategies": strategy_table(rows),
        "sources": source_table(rows),
        "strategy_choices": [],
    }
    print(
        f"states={result['summary']['states']} runs={result['summary']['runs']} "
        f"continue={result['summary']['continue_mean']:.1f} "
        f"oracle={result['summary']['oracle_mean']:.1f} "
        f"oracle_delta={result['summary']['oracle_delta_mean']:.1f} "
        f"positive={result['summary']['oracle_delta_positive_rate']:.2f}"
    )
    print("\nper strategy:")
    for row in result["strategies"]:
        print(
            f"  {row['strategy']:18s} n={row['count']:3d} "
            f"gain={row['mean_gain']:8.1f} "
            f"delta={row['mean_delta_vs_continue']:+8.1f} "
            f"pos={row['positive_delta_rate']:.2f} "
            f"time={row['mean_time_ms']:7.0f}ms series={row['mean_series']:.1f}"
        )

    print("\nper source:")
    for row in result["sources"]:
        print(
            f"  {row['source']:32s} n={row['count']:3d} "
            f"gain={row['mean_gain']:8.1f} "
            f"delta={row['mean_delta_vs_continue']:+8.1f} "
            f"pos={row['positive_delta_rate']:.2f} "
            f"time={row['mean_time_ms']:7.0f}ms series={row['mean_series']:.1f}"
        )

    print("\nalways choose strategy:")
    for strategy in sorted({row["strategy"] for row in result["strategies"]}):
        choice = strategy_choice(rows, strategy)
        result["strategy_choices"].append(choice)
        print(
            f"  {strategy:18s} gain={choice['mean_gain']:8.1f} "
            f"delta={choice['mean_delta']:+8.1f} "
            f"w/t/l={choice['wins']}/{choice['ties']}/{choice['losses']}"
        )

    with open(args.out, "w", encoding="utf-8") as handle:
        json.dump(result, handle, indent=2)
    print(f"\nwrote {args.out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
