#!/usr/bin/env python3
"""Quality report for collected LNS transitions.

Answers the Phase-0 gate for the JEPA action space:

- how often does the chosen ruin actually change the state?
- how often is the delta positive / negative / zero?
- which strategies (random / group) look promising?
- when the same state is visited more than once, how much better is the best
  action than the chosen one? (a crude oracle gap)

Usage:
  python3 experiments/learned-search/lns_report.py \
    --data-dir experiments/learned-search/data/lns-tg-spr18 \
    --out experiments/learned-search/data/lns-tg-spr18/report.json
"""

from __future__ import annotations

import argparse
import glob
import json
import os
from collections import Counter, defaultdict
from typing import Any

import numpy as np

import schedule_schema as schema


def load_rows(data_dir: str, pattern: str = "transitions-*.jsonl") -> list[dict[str, Any]]:
    rows: list[dict[str, Any]] = []
    for path in sorted(glob.glob(os.path.join(data_dir, pattern))):
        rows.extend(schema.iter_jsonl(path))
    return rows


def describe(values: list[float]) -> dict[str, float]:
    if not values:
        return {"n": 0}
    return {
        "n": len(values),
        "mean": float(np.mean(values)),
        "median": float(np.median(values)),
        "p90": float(np.percentile(values, 90)),
        "min": float(np.min(values)),
        "max": float(np.max(values)),
    }


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--data-dir", required=True)
    parser.add_argument("--pattern", default="transitions-*.jsonl",
                        help="glob under --data-dir (use counterfactual-*.jsonl for forks)")
    parser.add_argument("--higher-is-better", action="store_true",
                        help="score direction (default: LNS cost, lower is better)")
    parser.add_argument("--out", default=None)
    args = parser.parse_args()
    lower_is_better = not args.higher_is_better

    rows = load_rows(args.data_dir, args.pattern)
    if not rows:
        raise SystemExit(f"no {args.pattern} in {args.data_dir}")

    deltas = [float(r["outcome"]["delta"]) for r in rows]
    accepted = [bool(r["outcome"]["accepted"]) for r in rows]
    improved = [bool(r["outcome"]["best_improved"]) for r in rows]
    failed = [bool(r["outcome"].get("failed_repair", False)) for r in rows]
    changed_counts = [len(r["outcome"].get("changed", {})) for r in rows]

    by_strategy: dict[str, list[dict[str, Any]]] = defaultdict(list)
    for row in rows:
        by_strategy[str(row.get("action", {}).get("strategy", "unknown"))].append(row)

    strategy_report: dict[str, Any] = {}
    for name, group in sorted(by_strategy.items()):
        group_deltas = [float(r["outcome"]["delta"]) for r in group]
        improved_mask = [d < 0 for d in group_deltas] if lower_is_better else [d > 0 for d in group_deltas]
        worsened_mask = [d > 0 for d in group_deltas] if lower_is_better else [d < 0 for d in group_deltas]
        strategy_report[name] = {
            "n": len(group),
            "accepted_rate": float(np.mean([bool(r["outcome"]["accepted"]) for r in group])),
            "improved_rate": float(np.mean([bool(r["outcome"]["best_improved"]) for r in group])),
            "mean_delta": float(np.mean(group_deltas)),
            "improved_share": float(np.mean(improved_mask)),
            "worsened_share": float(np.mean(worsened_mask)),
            "delta_positive_share": float(np.mean([d > 0 for d in group_deltas])),
            "delta_negative_share": float(np.mean([d < 0 for d in group_deltas])),
            "zero_share": float(np.mean([d == 0 for d in group_deltas])),
            "mean_ruin_size": float(np.mean([int(r["action"].get("ruin_size", 0)) for r in group])),
        }

    # Crude oracle gap: states visited more than once, best delta vs each action.
    by_state: dict[str, list[float]] = defaultdict(list)
    for row in rows:
        digest = row.get("state_hash") or schema.state_hash(row["state_before"])
        by_state[str(digest)].append(float(row["outcome"]["delta"]))

    multi_state_gaps: list[float] = []
    multi_state_best_share: list[bool] = []
    for state_deltas in by_state.values():
        if len(state_deltas) < 2:
            continue
        best = min(state_deltas) if lower_is_better else max(state_deltas)
        for delta in state_deltas:
            gap = (delta - best) if lower_is_better else (best - delta)
            multi_state_gaps.append(gap)
            multi_state_best_share.append(delta == best)

    improved_mask = [d < 0 for d in deltas] if lower_is_better else [d > 0 for d in deltas]
    worsened_mask = [d > 0 for d in deltas] if lower_is_better else [d < 0 for d in deltas]
    report = {
        "pattern": args.pattern,
        "score_direction": "lower_is_better" if lower_is_better else "higher_is_better",
        "n": len(rows),
        "accepted": int(sum(accepted)),
        "accepted_rate": float(np.mean(accepted)),
        "improved": int(sum(improved)),
        "improved_rate": float(np.mean(improved)),
        "failed_repair": int(sum(failed)),
        "failed_repair_rate": float(np.mean(failed)),
        "delta": describe(deltas),
        "improved_share": float(np.mean(improved_mask)),
        "worsened_share": float(np.mean(worsened_mask)),
        "delta_positive_share": float(np.mean([d > 0 for d in deltas])),
        "delta_negative_share": float(np.mean([d < 0 for d in deltas])),
        "zero_share": float(np.mean([d == 0 for d in deltas])),
        "changed_classes": describe([float(x) for x in changed_counts]),
        "unique_states": len(by_state),
        "states_with_multiple_actions": sum(1 for v in by_state.values() if len(v) > 1),
        "multi_action_oracle_gap": describe(multi_state_gaps),
        "multi_action_chosen_best_share": float(np.mean(multi_state_best_share))
        if multi_state_best_share else None,
        "strategies": strategy_report,
        "runs": dict(Counter(str(r.get("run_id", "unknown")) for r in rows)),
        "instances": dict(Counter(str(r.get("instance_id", "unknown")) for r in rows)),
    }

    if args.out:
        schema.write_json(args.out, report)
        print(f"wrote {args.out}")

    print(f"transitions: {report['n']}  unique states: {report['unique_states']}  "
          f"multi-action states: {report['states_with_multiple_actions']}")
    print(f"accepted={report['accepted_rate']:.1%} improved={report['improved_rate']:.1%} "
          f"failed_repair={report['failed_repair_rate']:.1%}")
    print(f"delta: mean={report['delta']['mean']:.2f} median={report['delta']['median']:.2f} "
          f"p90={report['delta']['p90']:.2f} | improved={report['improved_share']:.1%} "
          f"worsened={report['worsened_share']:.1%} zero={report['zero_share']:.1%}")
    print(f"changed classes: mean={report['changed_classes']['mean']:.2f} "
          f"p90={report['changed_classes']['p90']:.2f}")
    if report["multi_action_oracle_gap"].get("n", 0) > 0:
        print(f"multi-action oracle gap: mean={report['multi_action_oracle_gap']['mean']:.2f} "
              f"p90={report['multi_action_oracle_gap']['p90']:.2f} | "
              f"chosen-best={report['multi_action_chosen_best_share']:.1%}")
    for name, stats in report["strategies"].items():
        print(f"  {name:8s} n={stats['n']:5d} "
              f"accepted={stats['accepted_rate']:.1%} "
              f"best_improved={stats['improved_rate']:.1%} "
              f"improved_delta={stats['improved_share']:.1%} "
              f"worsened_delta={stats['worsened_share']:.1%} "
              f"mean_delta={stats['mean_delta']:.2f} "
              f"ruin={stats['mean_ruin_size']:.1f}")


if __name__ == "__main__":
    main()
