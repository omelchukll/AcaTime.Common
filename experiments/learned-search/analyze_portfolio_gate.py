#!/usr/bin/env python3
"""Analyse the 25-run strategy-portfolio gate.

Reads `action-decisions-*.jsonl` from `data/portfolio-v2-gate`, computes:

  * per-state oracle over six strategies;
  * best fixed strategy globally and per instance;
  * best domain rule (one strategy per instance);
  * meta-gap = oracle - best fixed rule.

The key distinction:

  oracle_gap_vs_continue = value of choosing any strategy vs always continue
  domain_gap            = value of a per-instance rule
  state_meta_gap        = extra value of choosing per state (what a model must learn)

Usage:
    python3 experiments/learned-search/analyze_portfolio_gate.py \
      --root experiments/learned-search/data/portfolio-v2-gate \
      --summary experiments/learned-search/data/portfolio-v2-gate.json
"""

from __future__ import annotations

import argparse
import glob
import json
import math
import os
import random
import re
from collections import defaultdict
from typing import Any


def load_manifest(root: str) -> tuple[dict[str, str], set[str] | None]:
    path = os.path.join(root, "manifest.json")
    if not os.path.exists(path):
        return {}, None
    try:
        rows = json.load(open(path, encoding="utf-8"))
    except (OSError, json.JSONDecodeError):
        return {}, None
    mapping = {
        row["run_id"]: row["instance"]
        for row in rows
        if row.get("run_id") and row.get("instance")
    }
    done = {
        row["run_id"]
        for row in rows
        if row.get("run_id")
        and row.get("returncode") == 0
        and not row.get("error")
        and int(row.get("states") or 0) > 0
    }
    return mapping, done


def instance_from_path(path: str, root: str) -> str:
    rel = os.path.relpath(os.path.dirname(path), root)
    name = rel.split(os.sep)[0]
    return re.sub(r"-s\d+$", "", name)


def load_states(root: str) -> tuple[list[dict[str, Any]], dict[str, str]]:
    manifest, done = load_manifest(root)
    paths = glob.glob(os.path.join(root, "**", "action-decisions-*.jsonl"), recursive=True)
    states: dict[tuple[str, str], dict[str, Any]] = {}
    for path in paths:
        instance = instance_from_path(path, root)
        with open(path, encoding="utf-8") as handle:
            for line in handle:
                line = line.strip()
                if not line:
                    continue
                try:
                    rec = json.loads(line)
                except json.JSONDecodeError:
                    continue
                run_id = rec.get("run_id") or ""
                snapshot_id = rec.get("snapshot_id") or ""
                key = (run_id, snapshot_id)
                if not run_id or not snapshot_id:
                    continue
                if key in states:
                    continue
                base_run_id = re.sub(r"-L\d+$", "", run_id)
                if done is not None and base_run_id not in done:
                    continue
                instance = manifest.get(base_run_id) or instance_from_path(path, root)
                state = rec.get("state") or {}
                score = state.get("score")
                if score is None or score <= 0:
                    continue
                outcomes = {}
                for outcome in rec.get("outcomes") or []:
                    action = (outcome.get("action") or {}).get("type")
                    if not action:
                        continue
                    gain = outcome.get("recovery_best_gain")
                    if gain is None:
                        gain = outcome.get("best_gain")
                    if gain is None:
                        gain = outcome.get("gain")
                    if gain is None:
                        continue
                    outcomes[action] = float(gain)
                if not outcomes:
                    continue
                if "continue" not in outcomes:
                    continue
                states[key] = {
                    "run_id": run_id,
                    "base_run_id": base_run_id,
                    "instance": instance,
                    "snapshot_id": snapshot_id,
                    "iteration": rec.get("iteration"),
                    "score": float(score),
                    "stagnation": state.get("stagnation"),
                    "elapsed_ms": state.get("elapsed_ms"),
                    "state": state,
                    "outcomes": outcomes,
                    "oracle": max(outcomes.values()),
                    "oracle_action": max(outcomes, key=outcomes.get),
                    "continue": outcomes["continue"],
                }
    return list(states.values()), manifest


def mean(values: list[float]) -> float:
    return sum(values) / len(values) if values else 0.0


def median(values: list[float]) -> float:
    if not values:
        return 0.0
    ordered = sorted(values)
    mid = len(ordered) // 2
    return ordered[mid] if len(ordered) % 2 else (ordered[mid - 1] + ordered[mid]) / 2.0


def percentile(values: list[float], q: float) -> float:
    if not values:
        return 0.0
    ordered = sorted(values)
    index = (len(ordered) - 1) * q
    low = int(math.floor(index))
    high = int(math.ceil(index))
    if low == high:
        return ordered[low]
    return ordered[low] * (high - index) + ordered[high] * (index - low)


def relative(value: float, score: float) -> float:
    return value / max(1.0, score)


def summarize_group(states: list[dict[str, Any]], actions: list[str]) -> dict[str, Any]:
    if not states:
        return {}
    score = mean([state["score"] for state in states])
    per_action = {}
    for action in actions:
        values = [state["outcomes"].get(action) for state in states]
        valid = [value for value in values if value is not None]
        if not valid:
            continue
        per_action[action] = {
            "n": len(valid),
            "mean_gain": mean(valid),
            "median_gain": median(valid),
            "mean_pct": 100.0 * mean([relative(value, state["score"]) for value, state in zip(values, states) if value is not None]),
            "wins": sum(1 for state in states if state["oracle_action"] == action),
        }
    if not per_action:
        return {}
    best_fixed = max(per_action, key=lambda action: per_action[action]["mean_gain"])
    oracle_gains = [state["oracle"] for state in states]
    continue_gains = [state["continue"] for state in states]
    oracle_pct = 100.0 * mean([relative(value, state["score"]) for value, state in zip(oracle_gains, states)])
    continue_pct = 100.0 * mean([relative(value, state["score"]) for value, state in zip(continue_gains, states)])
    best_fixed_pct = 100.0 * mean(
        [
            relative(state["outcomes"][best_fixed], state["score"])
            for state in states
            if best_fixed in state["outcomes"]
        ]
    )
    return {
        "states": len(states),
        "mean_score": score,
        "per_action": per_action,
        "best_fixed_action": best_fixed,
        "best_fixed_mean_gain": per_action[best_fixed]["mean_gain"],
        "best_fixed_pct": best_fixed_pct,
        "continue_mean_gain": mean(continue_gains),
        "continue_pct": continue_pct,
        "oracle_mean_gain": mean(oracle_gains),
        "oracle_pct": oracle_pct,
        "oracle_gap_vs_continue_pct_points": oracle_pct - continue_pct,
        "meta_gap_vs_best_fixed_pct_points": oracle_pct - best_fixed_pct,
        "meta_gap_vs_best_fixed_abs": mean(oracle_gains) - per_action[best_fixed]["mean_gain"],
    }


def loro_fixed_gap(
    states: list[dict[str, Any]], actions: list[str]
) -> dict[str, Any]:
    """Leave-one-run-out fixed/domain-rule evaluation.

    For each held-out run, choose the best fixed action on the other runs
    (global) and on the other runs of the same instance (domain rule), then
    evaluate on the held-out run. This removes in-sample action-selection bias.
    """
    by_run: dict[str, list[dict[str, Any]]] = defaultdict(list)
    for state in states:
        by_run[state["base_run_id"]].append(state)
    runs = sorted(by_run)
    gaps: list[float] = []
    rows: dict[str, Any] = {}
    for run in runs:
        test = by_run[run]
        train_global = [state for other in runs if other != run for state in by_run[other]]
        instance = test[0]["instance"]
        train_domain = [
            state
            for other in runs
            if other != run and by_run[other][0]["instance"] == instance
            for state in by_run[other]
        ]
        if not train_global or not train_domain:
            continue

        def choose(train: list[dict[str, Any]]) -> str:
            scores = {}
            for action in actions:
                values = [
                    relative(state["outcomes"][action], state["score"])
                    for state in train
                    if action in state["outcomes"]
                ]
                if values:
                    scores[action] = mean(values)
            return max(scores, key=scores.get) if scores else "continue"

        def evaluate(action: str) -> float:
            return 100.0 * mean(
                [
                    relative(state["outcomes"][action], state["score"])
                    for state in test
                    if action in state["outcomes"]
                ]
            )

        global_action = choose(train_global)
        domain_action = choose(train_domain)
        oracle_pct = 100.0 * mean(
            [relative(state["oracle"], state["score"]) for state in test]
        )
        global_pct = evaluate(global_action)
        domain_pct = evaluate(domain_action)
        gap = oracle_pct - domain_pct
        gaps.append(gap)
        rows[run] = {
            "instance": instance,
            "states": len(test),
            "global_action": global_action,
            "global_pct": global_pct,
            "domain_action": domain_action,
            "domain_pct": domain_pct,
            "oracle_pct": oracle_pct,
            "oracle_vs_domain_pct_points": gap,
        }
    if not gaps:
        return {}
    rng = random.Random(43)
    boot = []
    for _ in range(1000):
        sample = [rng.choice(gaps) for _ in gaps]
        boot.append(mean(sample))
    return {
        "runs": len(gaps),
        "per_run": rows,
        "global_fixed_pct": mean([row["global_pct"] for row in rows.values()]),
        "domain_rule_pct": mean([row["domain_pct"] for row in rows.values()]),
        "oracle_pct": mean([row["oracle_pct"] for row in rows.values()]),
        "state_meta_gap_vs_global_fixed_pct_points": mean(
            [row["oracle_pct"] - row["global_pct"] for row in rows.values()]
        ),
        "state_meta_gap_vs_domain_rule_pct_points": mean(gaps),
        "ci95_low_pct_points": percentile(boot, 0.025),
        "ci95_high_pct_points": percentile(boot, 0.975),
        "ci_excludes_zero": percentile(boot, 0.025) > 0.0,
    }


def bootstrap_domain_meta_gap(
    states: list[dict[str, Any]],
    instances: list[str],
    iterations: int = 1000,
    seed: int = 42,
) -> tuple[float, float]:
    """95% CI for (macro oracle - macro per-instance fixed rule).

    Resamples runs within each instance, so the macro weighting and the
    instance-specific fixed action are preserved.
    """
    if not states:
        return 0.0, 0.0
    actions = sorted({action for state in states for action in state["outcomes"]})
    by_instance: dict[str, dict[str, list[dict[str, Any]]]] = {
        instance: defaultdict(list) for instance in instances
    }
    for state in states:
        by_instance.setdefault(state["instance"], defaultdict(list))[
            state["run_id"]
        ].append(state)

    rng = random.Random(seed)
    values: list[float] = []
    for _ in range(iterations):
        oracle_values: list[float] = []
        domain_values: list[float] = []
        for instance in instances:
            runs = list(by_instance.get(instance, {}).values())
            if not runs:
                continue
            sample: list[dict[str, Any]] = []
            for _ in runs:
                sample.extend(rng.choice(runs))
            group = summarize_group(sample, actions)
            if not group:
                continue
            oracle_values.append(group["oracle_pct"])
            domain_values.append(group["best_fixed_pct"])
        if oracle_values:
            values.append(mean(oracle_values) - mean(domain_values))
    if not values:
        return 0.0, 0.0
    return percentile(values, 0.025), percentile(values, 0.975)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument(
        "--root",
        default="experiments/learned-search/data/portfolio-v2-gate",
    )
    parser.add_argument(
        "--summary",
        default="experiments/learned-search/data/portfolio-v2-gate.json",
    )
    parser.add_argument("--root-dir", default=os.getcwd())
    args = parser.parse_args()

    root = os.path.join(args.root_dir, args.root)
    states, manifest = load_states(root)
    if not states:
        print("no action-decision states found")
        return 1
    actions = sorted({action for state in states for action in state["outcomes"]})
    instances = sorted({state["instance"] for state in states})
    runs = sorted({state["base_run_id"] for state in states})

    report: dict[str, Any] = {
        "states": len(states),
        "runs": len(runs),
        "instances": instances,
        "actions": actions,
        "per_instance": {},
        "per_run": {},
        "macro": {},
    }

    for instance in instances:
        group = [state for state in states if state["instance"] == instance]
        report["per_instance"][instance] = summarize_group(group, actions)

    for run in runs:
        group = [state for state in states if state["base_run_id"] == run]
        report["per_run"][run] = summarize_group(group, actions)

    # Global best fixed strategy and global oracle.
    global_group = summarize_group(states, actions)
    report["global"] = global_group
    global_action = global_group.get("best_fixed_action")

    # Evaluate the global fixed action per instance, and compare it with the
    # per-instance best fixed action (a domain rule) and the per-state oracle.
    per_instance = report["per_instance"]
    macro_oracle = mean([item["oracle_pct"] for item in per_instance.values()])
    macro_continue = mean([item["continue_pct"] for item in per_instance.values()])
    macro_domain = mean([item["best_fixed_pct"] for item in per_instance.values()])
    macro_global_fixed = mean(
        [
            100.0
            * mean(
                [
                    relative(state["outcomes"][global_action], state["score"])
                    for state in states
                    if state["instance"] == instance
                    and global_action in state["outcomes"]
                ]
            )
            for instance in instances
        ]
    )
    report["macro"] = {
        "oracle_pct": macro_oracle,
        "continue_pct": macro_continue,
        "global_fixed_action": global_action,
        "global_fixed_pct": macro_global_fixed,
        "domain_rule_pct": macro_domain,
        "oracle_gap_vs_continue_pct_points": macro_oracle - macro_continue,
        "domain_gain_vs_global_fixed_pct_points": macro_domain - macro_global_fixed,
        "state_meta_gap_vs_global_fixed_pct_points": macro_oracle - macro_global_fixed,
        "state_meta_gap_vs_domain_rule_pct_points": macro_oracle - macro_domain,
    }

    ci_low, ci_high = bootstrap_domain_meta_gap(states, instances)
    report["meta_gap_ci95"] = {
        "low_pct_points": ci_low,
        "high_pct_points": ci_high,
        "excludes_zero": ci_low > 0.0,
    }
    report["loro"] = loro_fixed_gap(states, actions)

    # Gate: state-level meta-gap after a per-instance rule, evaluated
    # leave-one-run-out. The in-sample macro gap is reported for comparison.
    loro = report["loro"]
    state_gap = loro.get(
        "state_meta_gap_vs_domain_rule_pct_points", macro_oracle - macro_domain
    )
    loro_ci_low = loro.get("ci95_low_pct_points", ci_low)
    if state_gap >= 1.0 and loro_ci_low > 0.0:
        decision = "train-meta-policy"
        reason = "leave-one-run-out state meta-gap >=1% and CI excludes zero"
    elif state_gap >= 0.3:
        decision = "small-policy-pilot"
        reason = "leave-one-run-out state meta-gap 0.3-1%; only a small contextual policy is justified"
    else:
        decision = "stop"
        reason = (
            "leave-one-run-out cross-domain meta-gap <0.3%; ITC has no "
            "runtime headroom and the production signal needs more data"
        )
    report["gate"] = {
        "decision": decision,
        "reason": reason,
        "state_meta_gap_pct_points": state_gap,
        "thresholds_pct_points": {"stop_below": 0.3, "strong_above": 1.0},
    }

    os.makedirs(os.path.dirname(os.path.abspath(os.path.join(args.root_dir, args.summary))), exist_ok=True)
    with open(os.path.join(args.root_dir, args.summary), "w", encoding="utf-8") as handle:
        json.dump(report, handle, indent=2)

    print(f"states={len(states)} runs={len(runs)} instances={len(instances)}")
    print("\nper instance:")
    for instance, item in per_instance.items():
        print(
            f"  {instance:18s} n={item['states']:2d} "
            f"continue={item['continue_pct']:+.2f}% "
            f"fixed=({item['best_fixed_action']}) {item['best_fixed_pct']:+.2f}% "
            f"oracle={item['oracle_pct']:+.2f}% "
            f"gap={item['meta_gap_vs_best_fixed_pct_points']:+.2f}pp"
        )
    print("\nmacro:")
    for key, value in report["macro"].items():
        if isinstance(value, (int, float)):
            print(f"  {key:40s} {value:+.3f}")
        else:
            print(f"  {key:40s} {value}")
    print(
        f"  meta-gap 95% CI (run bootstrap): "
        f"[{ci_low:+.2f}, {ci_high:+.2f}] pp"
    )
    loro = report.get("loro", {})
    if loro:
        print("\nleave-one-run-out fixed/domain rule:")
        for key in [
            "global_fixed_pct",
            "domain_rule_pct",
            "oracle_pct",
            "state_meta_gap_vs_global_fixed_pct_points",
            "state_meta_gap_vs_domain_rule_pct_points",
        ]:
            print(f"  {key:48s} {loro.get(key, 0.0):+.3f}")
        print(
            f"  LORO state-gap 95% CI: "
            f"[{loro.get('ci95_low_pct_points', 0.0):+.2f}, "
            f"{loro.get('ci95_high_pct_points', 0.0):+.2f}] pp"
        )
    print(f"\ngate: {decision} — {reason}")
    print(f"wrote {os.path.join(args.root_dir, args.summary)}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
