#!/usr/bin/env python3
"""Step-3 coverage/headroom report for the shared meta-schema.

Usage:
    python3 experiments/learned-search/meta_step3_report.py \
      --files experiments/learned-search/data/meta-pilot-acatime.jsonl,experiments/learned-search/data/meta-pilot-itc.jsonl \
      --out experiments/learned-search/data/meta-pilot-report.json
"""

from __future__ import annotations

import argparse
import json
import statistics
from collections import Counter, defaultdict
from typing import Any


def load(files: list[str]) -> list[dict[str, Any]]:
    rows: list[dict[str, Any]] = []
    for path in files:
        with open(path, encoding="utf-8") as handle:
            for line in handle:
                line = line.strip()
                if line:
                    rows.append(json.loads(line))
    return rows


def summarize_domain(rows: list[dict[str, Any]]) -> dict[str, Any]:
    states = len(rows)
    continue_gains = []
    oracles = []
    action_types = Counter()
    families = Counter()
    scopes = Counter()
    hardness = Counter()
    fixed = defaultdict(list)
    oracle_by_type = defaultdict(list)
    positive = Counter()
    action_counts = 0

    for row in rows:
        actions = row.get("actions") or []
        action_counts += len(actions)
        for action in actions:
            action_type = action.get("action_type", "unknown")
            action_types[action_type] += 1
            if action.get("outcome", {}).get("delta_vs_continue", 0) > 0:
                positive[action_type] += 1
        for constraint in row.get("constraints") or []:
            families[constraint.get("family", "other")] += 1
            scopes[constraint.get("scope", "global")] += 1
            hardness[constraint.get("hardness", "soft")] += 1

        by_type = defaultdict(list)
        continue_gain = 0.0
        for action in actions:
            action_type = action.get("action_type", "unknown")
            gain = float(action.get("outcome", {}).get("recovery_best_gain") or 0)
            if action_type == "continue":
                continue_gain = gain
            else:
                by_type[action_type].append(gain)
        continue_gains.append(continue_gain)
        candidates = [gain for gains in by_type.values() for gain in gains]
        oracle = max([continue_gain, *candidates]) if candidates else continue_gain
        oracles.append(oracle)

        for action_type, gains in by_type.items():
            fixed[action_type].append(gains[0])
            oracle_by_type[action_type].append(max(gains))

    def delta_summary(values: list[float], continue_values: list[float]) -> dict[str, Any]:
        deltas = [value - cont for value, cont in zip(values, continue_values)]
        return {
            "states": len(values),
            "mean_gain": statistics.mean(values) if values else 0.0,
            "mean_delta": statistics.mean(deltas) if deltas else 0.0,
            "median_delta": statistics.median(deltas) if deltas else 0.0,
            "wins": sum(1 for delta in deltas if delta > 0),
            "ties": sum(1 for delta in deltas if delta == 0),
            "losses": sum(1 for delta in deltas if delta < 0),
        }

    return {
        "domain": rows[0].get("domain") if rows else "unknown",
        "states": states,
        "runs": len({row.get("run_id") for row in rows}),
        "actions": action_counts,
        "mean_actions_per_state": action_counts / states if states else 0.0,
        "constraints": sum(families.values()),
        "families": dict(families),
        "scopes": dict(scopes),
        "hardness": dict(hardness),
        "action_types": dict(action_types),
        "positive_by_type": dict(positive),
        "continue_mean": statistics.mean(continue_gains) if continue_gains else 0.0,
        "oracle_mean": statistics.mean(oracles) if oracles else 0.0,
        "oracle_delta_mean": (
            statistics.mean([oracle - cont for oracle, cont in zip(oracles, continue_gains)])
            if oracles
            else 0.0
        ),
        "oracle_positive_rate": (
            sum(1 for oracle, cont in zip(oracles, continue_gains) if oracle > cont) / states
            if states
            else 0.0
        ),
        "fixed_first": {
            action_type: delta_summary(values, continue_gains[: len(values)])
            for action_type, values in sorted(fixed.items())
        },
        "oracle_by_type": {
            action_type: delta_summary(values, continue_gains[: len(values)])
            for action_type, values in sorted(oracle_by_type.items())
        },
    }


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--files", required=True)
    parser.add_argument("--out", default="")
    args = parser.parse_args()
    files = [value.strip() for value in args.files.split(",") if value.strip()]
    rows = load(files)
    by_domain: dict[str, list[dict[str, Any]]] = defaultdict(list)
    for row in rows:
        by_domain[row.get("domain", "unknown")].append(row)

    result = {
        "files": files,
        "domains": {
            domain: summarize_domain(domain_rows)
            for domain, domain_rows in sorted(by_domain.items())
        },
    }
    for domain, summary in result["domains"].items():
        print(
            f"\n{domain}: states={summary['states']} runs={summary['runs']} "
            f"actions={summary['actions']} ({summary['mean_actions_per_state']:.1f}/state)"
        )
        print(
            f"  continue={summary['continue_mean']:.1f} "
            f"oracle={summary['oracle_mean']:.1f} "
            f"oracle_delta={summary['oracle_delta_mean']:+.1f} "
            f"positive={summary['oracle_positive_rate']:.2f}"
        )
        print(f"  families={summary['families']}")
        print(f"  scopes={summary['scopes']}")
        print(f"  action_types={summary['action_types']}")
        for action_type, value in summary["fixed_first"].items():
            print(
                f"  fixed {action_type:16s} delta={value['mean_delta']:+7.1f} "
                f"w/t/l={value['wins']}/{value['ties']}/{value['losses']}"
            )

    if args.out:
        with open(args.out, "w", encoding="utf-8") as handle:
            json.dump(result, handle, indent=2)
        print(f"\nwrote {args.out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
