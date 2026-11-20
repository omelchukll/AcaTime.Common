#!/usr/bin/env python3
"""Measure the config-level oracle against fixed `itc4`.

This is the gate before training a config-level Jev selector. It runs a
portfolio of complete solver configurations on production + ITC instances with
paired random seeds, then reports:

  * per-instance config means;
  * the per-instance oracle mean vs fixed `itc4`;
  * the paired-seed oracle vs fixed `itc4`;
  * best fixed config and leave-one-instance-out selector regret.

The exact solver remains the executor and verifier. This script only changes
the configuration passed to the same GA/exact-check pipeline; it does not add a
learned model or a new action primitive.

Usage:
    python3 experiments/learned-search/config_oracle_bench.py \
      --seeds 1,2,3,4,5 --timeout 60 --workers 5 \
      --rows experiments/learned-search/data/config-oracle-rows.jsonl \
      --summary experiments/learned-search/data/config-oracle.json

Resume after an interruption with the same command; completed
(instance, config, seed) cells are skipped.
"""

from __future__ import annotations

import argparse
import glob
import json
import math
import os
import shutil
import subprocess
import threading
from concurrent.futures import ThreadPoolExecutor, as_completed
from dataclasses import dataclass, field
from typing import Any


@dataclass(frozen=True)
class Instance:
    name: str
    data: str
    seed_schedule: str | None = None
    ignore_classrooms: bool = True


@dataclass(frozen=True)
class Config:
    name: str
    params: dict[str, str] = field(default_factory=dict)


# The Track A portfolio from JEV-JEPA-MASTER-PLAN.md. Keep this list fixed for
# the gate; do not add configs after seeing the results.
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


def cell_out_dir(root: str, instance: str, config: str, seed: int) -> str:
    return os.path.join(
        root,
        "experiments",
        "learned-search",
        "data",
        "config-oracle-runs",
        instance,
        config,
        f"s{seed}",
    )


def run_cell(
    instance: Instance,
    config: Config,
    seed: int,
    timeout: int,
    root: str,
) -> dict[str, Any]:
    data_path = os.path.join(root, instance.data)
    out_dir = cell_out_dir(root, instance.name, config.name, seed)
    if not os.path.exists(data_path):
        return {
            "instance": instance.name,
            "config": config.name,
            "seed": seed,
            "score": None,
            "seconds": None,
            "total_seconds": None,
            "error": f"missing data: {instance.data}",
            "out_dir": out_dir,
            "returncode": None,
        }

    shutil.rmtree(out_dir, ignore_errors=True)
    os.makedirs(out_dir, exist_ok=True)

    params = {
        "MaxIterations": "1",
        "TimeoutInSeconds": str(timeout),
        "ResultsCount": "1",
        "InitialPopulationSize": "1",
        "GeneticIterations": "100000",
        "IgnoreClassrooms": "true" if instance.ignore_classrooms else "false",
        "RandomSeed": str(seed),
    }
    params.update(config.params)
    if instance.seed_schedule:
        seed_path = os.path.join(root, instance.seed_schedule)
        if not os.path.exists(seed_path):
            return {
                "instance": instance.name,
                "config": config.name,
                "seed": seed,
                "score": None,
                "seconds": None,
                "total_seconds": None,
                "error": f"missing seed schedule: {instance.seed_schedule}",
                "out_dir": out_dir,
                "returncode": None,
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
        process_error = None
    except subprocess.TimeoutExpired:
        returncode = None
        process_error = "process_timeout"

    run_files = sorted(
        glob.glob(os.path.join(out_dir, "run-genetic-*.json")),
        key=os.path.getmtime,
    )
    score = None
    seconds = None
    total_seconds = None
    error = process_error
    if run_files:
        try:
            with open(run_files[-1], encoding="utf-8") as handle:
                payload = json.load(handle)
            total_seconds = payload.get("totalSeconds")
            results = payload.get("results") or []
            if results:
                # The runner sorts results best-first by TotalEstimation
                # (higher is better). Keep the best usable result.
                usable = [
                    item.get("totalEstimation")
                    for item in results
                    if item.get("totalEstimation") is not None
                    and float(item.get("totalEstimation")) > -1_000_000_000.0
                    and not item.get("error")
                ]
                score = max(usable, default=None)
                seconds = payload.get("runSeconds")
                if score is not None:
                    # A usable result exists even if the process hit its outer
                    # guard; the exact runner wrote a complete result.
                    error = None
                else:
                    error = error or "invalid_result"
            else:
                error = error or "no_results"
        except (OSError, json.JSONDecodeError) as exc:
            error = f"parse: {exc}"
    else:
        error = error or "no_run_file"

    return {
        "instance": instance.name,
        "config": config.name,
        "seed": seed,
        "score": score,
        "seconds": seconds,
        "total_seconds": total_seconds,
        "error": error,
        "out_dir": out_dir,
        "returncode": returncode,
        "params": params,
        "timeout": timeout,
        "ignore_classrooms": instance.ignore_classrooms,
    }


def load_rows(path: str) -> list[dict[str, Any]]:
    if not path or not os.path.exists(path):
        return []
    rows: list[dict[str, Any]] = []
    if path.endswith(".jsonl"):
        with open(path, encoding="utf-8") as handle:
            for line in handle:
                line = line.strip()
                if not line:
                    continue
                try:
                    rows.append(json.loads(line))
                except json.JSONDecodeError:
                    continue
    else:
        with open(path, encoding="utf-8") as handle:
            payload = json.load(handle)
        if isinstance(payload, dict):
            rows = payload.get("rows") or []
        elif isinstance(payload, list):
            rows = payload
    return rows


def row_key(row: dict[str, Any]) -> tuple[str, str, int] | None:
    try:
        return (str(row["instance"]), str(row["config"]), int(row["seed"]))
    except (KeyError, TypeError, ValueError):
        return None


def valid_row(row: dict[str, Any]) -> bool:
    score = row.get("score")
    return (
        score is not None
        and not row.get("error")
        and float(score) > -1_000_000_000.0
    )


def dedupe_rows(rows: list[dict[str, Any]]) -> list[dict[str, Any]]:
    """Keep one row per (instance, config, seed); prefer a valid row."""
    latest: dict[tuple[str, str, int], dict[str, Any]] = {}
    for row in rows:
        key = row_key(row)
        if key is None:
            continue
        prior = latest.get(key)
        if prior is None or (valid_row(row) and not valid_row(prior)):
            latest[key] = row
    return list(latest.values())


def mean(values: list[float]) -> float:
    return sum(values) / len(values) if values else 0.0


def median(values: list[float]) -> float:
    if not values:
        return 0.0
    ordered = sorted(values)
    mid = len(ordered) // 2
    if len(ordered) % 2:
        return ordered[mid]
    return (ordered[mid - 1] + ordered[mid]) / 2.0


def paired_ci_pct(
    pairs: list[tuple[float, float]], baseline_mean: float
) -> tuple[float, float, bool]:
    """95% paired t-CI for (oracle - itc4), as a percentage of itc4 mean."""
    if not pairs or baseline_mean == 0:
        return 0.0, 0.0, False
    diffs = [oracle - base for oracle, base in pairs]
    n = len(diffs)
    center = mean(diffs)
    if n < 2:
        return 100.0 * center / baseline_mean, 100.0 * center / baseline_mean, False
    variance = sum((value - center) ** 2 for value in diffs) / (n - 1)
    sem = math.sqrt(variance / n)
    t_crit = {
        2: 12.706,
        3: 4.303,
        4: 3.182,
        5: 2.776,
        6: 2.571,
        7: 2.447,
        8: 2.365,
        9: 2.306,
        10: 2.262,
    }.get(n, 1.96)
    low = 100.0 * (center - t_crit * sem) / baseline_mean
    high = 100.0 * (center + t_crit * sem) / baseline_mean
    return low, high, low > 0.0


def analyze(rows: list[dict[str, Any]]) -> dict[str, Any]:
    """Compute config oracle and selector baselines from paired rows.

    Scores are `totalEstimation`; higher is better for both production and ITC
    (the ITC proxy is 1,000,000 - totalEstimation, so higher estimation is
    better). We report relative deltas against fixed `itc4` within each
    instance; do not pool raw scores across differently scaled instances.
    """
    good = [row for row in dedupe_rows(rows) if valid_row(row)]
    by_instance: dict[str, dict[str, list[dict[str, Any]]]] = {}
    for row in good:
        by_instance.setdefault(row["instance"], {}).setdefault(row["config"], []).append(row)

    instances = sorted(by_instance)
    config_names = sorted({row["config"] for row in good})
    report: dict[str, Any] = {
        "rows": len(good),
        "instances": instances,
        "configs": config_names,
        "per_instance": {},
        "per_config": {},
        "paired_seed_oracle_pct": None,
        "instance_oracle_pct": None,
        "gate": {},
    }

    per_instance: dict[str, Any] = {}
    for instance in instances:
        configs = by_instance[instance]
        means = {
            config: mean([float(row["score"]) for row in items])
            for config, items in configs.items()
        }
        medians = {
            config: median([float(row["score"]) for row in items])
            for config, items in configs.items()
        }
        base = means.get("itc4")
        if base is None:
            continue
        oracle_config = max(means, key=lambda config: (means[config], config == "itc4"))
        oracle_mean = means[oracle_config]
        oracle_delta = oracle_mean - base
        oracle_pct = 100.0 * oracle_delta / base if base else 0.0

        # Paired-seed oracle: same seed, best config vs itc4.
        seed_values: dict[int, dict[str, float]] = {}
        for config, items in configs.items():
            for row in items:
                seed_values.setdefault(int(row["seed"]), {})[config] = float(row["score"])
        paired = []
        paired_raw: list[tuple[float, float]] = []
        for seed, values in sorted(seed_values.items()):
            if "itc4" not in values:
                continue
            best = max(values.values())
            paired.append(100.0 * (best - values["itc4"]) / values["itc4"])
            if oracle_config in values:
                paired_raw.append((values[oracle_config], values["itc4"]))
        paired_oracle_pct = mean(paired)
        ci_low, ci_high, significant = paired_ci_pct(paired_raw, base)

        best_run = max(float(row["score"]) for items in configs.values() for row in items)
        best_run_pct = 100.0 * (best_run - base) / base if base else 0.0

        counts = {config: len(items) for config, items in configs.items()}
        per_instance[instance] = {
            "n": {config: counts[config] for config in sorted(configs)},
            "means": {config: means[config] for config in sorted(means)},
            "medians": {config: medians[config] for config in sorted(medians)},
            "itc4_mean": base,
            "oracle_config": oracle_config,
            "oracle_mean": oracle_mean,
            "oracle_delta": oracle_delta,
            "oracle_pct": oracle_pct,
            "oracle_paired_ci_low_pct": ci_low,
            "oracle_paired_ci_high_pct": ci_high,
            "oracle_significant": significant,
            "paired_seed_oracle_pct": paired_oracle_pct,
            "best_run": best_run,
            "best_run_pct": best_run_pct,
            "best_configs": sorted(
                config for config, value in means.items() if value == oracle_mean
            ),
        }

    if not per_instance:
        return report

    instance_oracle_pct = mean(
        [item["oracle_pct"] for item in per_instance.values()]
    )
    paired_oracle_pct = mean(
        [item["paired_seed_oracle_pct"] for item in per_instance.values()]
    )
    report["per_instance"] = per_instance
    report["instance_oracle_pct"] = instance_oracle_pct
    report["paired_seed_oracle_pct"] = paired_oracle_pct
    report["production_oracle_pct"] = mean(
        [item["oracle_pct"] for name, item in per_instance.items() if name == "production-faculty"]
    )
    report["itc_oracle_pct"] = mean(
        [item["oracle_pct"] for name, item in per_instance.items() if name != "production-faculty"]
    )

    # Pooled per-config relative performance (equal weight per instance).
    per_config: dict[str, dict[str, Any]] = {}
    for config in config_names:
        ratios: list[float] = []
        deltas: list[float] = []
        for instance, item in per_instance.items():
            if config in item["means"]:
                value = item["means"][config]
                base = item["itc4_mean"]
                ratios.append(value / base if base else 0.0)
                deltas.append(100.0 * (value - base) / base if base else 0.0)
        per_config[config] = {
            "instances": len(ratios),
            "mean_ratio_vs_itc4": mean(ratios),
            "mean_pct_vs_itc4": mean(deltas),
            "wins": sum(
                1
                for item in per_instance.values()
                if config in item.get("best_configs", [])
                and len(item.get("best_configs", [])) == 1
            ),
            "ties": sum(
                1
                for item in per_instance.values()
                if config in item.get("best_configs", [])
                and len(item.get("best_configs", [])) > 1
            ),
        }
    report["per_config"] = per_config

    # Simple domain rule: production -> best production config; ITC -> best
    # ITC config. This is the deployable baseline a learned selector must beat.
    ordered_instances = list(per_instance)
    itc_instances = [name for name in ordered_instances if name != "production-faculty"]
    production_instances = [
        name for name in ordered_instances if name == "production-faculty"
    ]
    domain_rule: dict[str, Any] = {}
    if itc_instances:
        itc_best = max(
            config_names,
            key=lambda config: mean(
                [
                    per_instance[name]["means"][config]
                    / per_instance[name]["itc4_mean"]
                    for name in itc_instances
                    if config in per_instance[name]["means"]
                ]
            ),
        )
        domain_rule["itc_config"] = itc_best
        domain_rule["itc_pct_vs_itc4"] = mean(
            [
                100.0
                * (
                    per_instance[name]["means"][itc_best]
                    - per_instance[name]["itc4_mean"]
                )
                / per_instance[name]["itc4_mean"]
                for name in itc_instances
            ]
        )
    if production_instances:
        production_best = max(
            config_names,
            key=lambda config: per_instance["production-faculty"]["means"].get(
                config, 0.0
            ),
        )
        domain_rule["production_config"] = production_best
        domain_rule["production_pct_vs_itc4"] = 100.0 * (
            per_instance["production-faculty"]["means"][production_best]
            - per_instance["production-faculty"]["itc4_mean"]
        ) / per_instance["production-faculty"]["itc4_mean"]
    if domain_rule:
        rule_pcts = []
        for instance, item in per_instance.items():
            config = (
                domain_rule.get("production_config")
                if instance == "production-faculty"
                else domain_rule.get("itc_config")
            )
            if config is None:
                continue
            if config not in item["means"]:
                continue
            value = item["means"][config]
            rule_pcts.append(100.0 * (value - item["itc4_mean"]) / item["itc4_mean"])
        domain_rule["mean_pct_vs_itc4"] = mean(rule_pcts)
    report["domain_rule"] = domain_rule

    # Best fixed config and leave-one-instance-out selector.
    best_fixed = max(
        config_names,
        key=lambda config: (
            per_config.get(config, {}).get("mean_ratio_vs_itc4", 0.0),
            config == "itc4",
        ),
    )
    loo: dict[str, Any] = {}
    for held_out in ordered_instances:
        train = [name for name in ordered_instances if name != held_out]
        train_scores = {
            config: mean(
                [
                    per_instance[name]["means"][config] / per_instance[name]["itc4_mean"]
                    for name in train
                    if config in per_instance[name]["means"]
                ]
            )
            for config in config_names
        }
        chosen = max(train_scores, key=train_scores.get)
        test = per_instance[held_out]
        chosen_mean = test["means"].get(chosen)
        if chosen_mean is None:
            continue
        loo[held_out] = {
            "chosen_config": chosen,
            "chosen_pct_vs_itc4": 100.0
            * (chosen_mean - test["itc4_mean"])
            / test["itc4_mean"],
            "oracle_config": test["oracle_config"],
            "oracle_pct": test["oracle_pct"],
        }
    report["best_fixed_config"] = best_fixed
    report["best_fixed_pct_vs_itc4"] = per_config.get(best_fixed, {}).get(
        "mean_pct_vs_itc4", 0.0
    )
    report["loo"] = loo
    report["loo_mean_pct_vs_itc4"] = mean(
        [item["chosen_pct_vs_itc4"] for item in loo.values()]
    )

    # Gate from JEV-JEPA-MASTER-PLAN.md.
    if instance_oracle_pct < 3.0:
        decision = "stop"
        reason = "config oracle <3% over itc4; selector not worth training"
    elif instance_oracle_pct <= 10.0:
        decision = "train-selector"
        reason = "config oracle 3-10% over itc4; small selector may capture a few percent"
    else:
        decision = "train-selector-strong"
        reason = "config oracle >10% over itc4; +10% is theoretically possible"
    report["gate"] = {
        "decision": decision,
        "reason": reason,
        "instance_oracle_pct": instance_oracle_pct,
        "paired_seed_oracle_pct": paired_oracle_pct,
        "significant_instances": [
            name
            for name, item in per_instance.items()
            if item.get("oracle_significant")
        ],
        "thresholds_pct": {"stop_below": 3.0, "strong_above": 10.0},
    }
    if decision != "stop" and not report["gate"]["significant_instances"]:
        report["gate"]["decision"] = "stop-noisy"
        report["gate"]["reason"] = (
            "config oracle is above 3% by point estimate, but no instance has a "
            "paired 95% CI that excludes zero; do not train on noise"
        )
    return report


def protocol_payload(
    instances: list[Instance],
    configs: list[Config],
    seeds: list[int],
    timeout: int,
) -> dict[str, Any]:
    return {
        "created": "2026-11-15",
        "timeout_seconds": timeout,
        "seeds": seeds,
        "instances": [
            {
                "name": instance.name,
                "data": instance.data,
                "seed_schedule": instance.seed_schedule,
                "ignore_classrooms": instance.ignore_classrooms,
            }
            for instance in instances
        ],
        "configs": [
            {"name": config.name, "params": config.params} for config in configs
        ],
        "score": "runner totalEstimation; higher is better",
        "itc_note": (
            "ITC runs use IgnoreClassrooms=true, matching the prior config "
            "portfolio pilot; the score is the solver-internal time/distribution "
            "estimate, not an official room-aware ITC score."
        ),
    }


def write_json_atomic(path: str, payload: Any) -> None:
    os.makedirs(os.path.dirname(os.path.abspath(path)), exist_ok=True)
    tmp = f"{path}.tmp"
    with open(tmp, "w", encoding="utf-8") as handle:
        json.dump(payload, handle, indent=2)
    os.replace(tmp, path)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--seeds", default="1,2,3,4,5")
    parser.add_argument("--timeout", type=int, default=60)
    parser.add_argument("--workers", type=int, default=5)
    parser.add_argument("--instances", default="", help="comma-separated subset")
    parser.add_argument("--configs", default="", help="comma-separated subset")
    parser.add_argument(
        "--rows",
        default="experiments/learned-search/data/config-oracle-rows.jsonl",
    )
    parser.add_argument(
        "--summary",
        default="experiments/learned-search/data/config-oracle.json",
    )
    parser.add_argument("--root", default=os.getcwd())
    parser.add_argument("--resume", action="store_true", default=True)
    parser.add_argument("--no-resume", dest="resume", action="store_false")
    parser.add_argument("--analyze-only", action="store_true")
    args = parser.parse_args()

    root = os.path.abspath(args.root)
    seeds = [int(value) for value in args.seeds.split(",") if value.strip()]
    instances = INSTANCES
    configs = CONFIGS
    if args.instances:
        wanted = {value.strip() for value in args.instances.split(",") if value.strip()}
        instances = [instance for instance in INSTANCES if instance.name in wanted]
    if args.configs:
        wanted = {value.strip() for value in args.configs.split(",") if value.strip()}
        configs = [config for config in CONFIGS if config.name in wanted]
    if not instances or not configs or not seeds:
        print("no instances/configs/seeds selected")
        return 1

    existing = load_rows(os.path.join(root, args.rows))
    deduped_existing = dedupe_rows(existing)
    done = {
        key
        for row in deduped_existing
        if valid_row(row)
        for key in [row_key(row)]
        if key is not None
    }

    if args.analyze_only:
        report = analyze(existing)
        report["protocol"] = protocol_payload(instances, configs, seeds, args.timeout)
        write_json_atomic(os.path.join(root, args.summary), report)
        print_summary(report)
        return 0

    tasks = [
        (instance, config, seed)
        for instance in instances
        for config in configs
        for seed in seeds
        if (instance.name, config.name, seed) not in done
    ]
    if not tasks:
        print("all cells already complete")
        report = analyze(existing)
        report["protocol"] = protocol_payload(instances, configs, seeds, args.timeout)
        write_json_atomic(os.path.join(root, args.summary), report)
        print_summary(report)
        return 0

    print(
        f"running {len(tasks)} cells "
        f"({len(instances)} instances x {len(configs)} configs x {len(seeds)} seeds; "
        f"{len(done)} already complete)"
    )
    rows_path = os.path.join(root, args.rows)
    os.makedirs(os.path.dirname(os.path.abspath(rows_path)), exist_ok=True)
    write_lock = threading.Lock()
    all_rows = list(existing)

    with open(rows_path, "a", encoding="utf-8") as rows_handle:
        with ThreadPoolExecutor(max_workers=args.workers) as pool:
            futures = {
                pool.submit(
                    run_cell, instance, config, seed, args.timeout, root
                ): (instance.name, config.name, seed)
                for instance, config, seed in tasks
            }
            for completed, future in enumerate(as_completed(futures), start=1):
                row = future.result()
                with write_lock:
                    rows_handle.write(json.dumps(row, sort_keys=True) + "\n")
                    rows_handle.flush()
                    os.fsync(rows_handle.fileno())
                    all_rows.append(row)
                print(
                    f"[{completed}/{len(tasks)}] {row['instance']:18s} "
                    f"{row['config']:16s} s{row['seed']} "
                    f"score={row['score']} secs={row['seconds']} "
                    f"err={row['error']}"
                )

    report = analyze(all_rows)
    report["protocol"] = protocol_payload(instances, configs, seeds, args.timeout)
    write_json_atomic(os.path.join(root, args.summary), report)
    print_summary(report)
    return 0


def print_summary(report: dict[str, Any]) -> None:
    print("\n=== config oracle ===")
    for instance, item in report.get("per_instance", {}).items():
        print(
            f"{instance:18s} n={sum(item['n'].values()):3d} "
            f"itc4={item['itc4_mean']:.0f} "
            f"oracle={item['oracle_mean']:.0f} ({item['oracle_config']}) "
            f"delta={item['oracle_pct']:+.2f}% "
            f"CI=[{item['oracle_paired_ci_low_pct']:+.2f},"
            f"{item['oracle_paired_ci_high_pct']:+.2f}] "
            f"paired={item['paired_seed_oracle_pct']:+.2f}% "
            f"best_run={item['best_run_pct']:+.2f}%"
        )
    print(
        f"\ninstance-oracle mean: {report.get('instance_oracle_pct', 0.0):+.2f}%  "
        f"paired-seed oracle mean: {report.get('paired_seed_oracle_pct', 0.0):+.2f}%"
    )
    print(
        f"production oracle: {report.get('production_oracle_pct', 0.0):+.2f}%  "
        f"ITC oracle: {report.get('itc_oracle_pct', 0.0):+.2f}%"
    )
    print(
        f"best fixed config (5-seed sample): {report.get('best_fixed_config')} "
        f"({report.get('best_fixed_pct_vs_itc4', 0.0):+.2f}% vs itc4)  "
        f"LOO selector: {report.get('loo_mean_pct_vs_itc4', 0.0):+.2f}%"
    )
    rule = report.get("domain_rule", {})
    if rule:
        print(
            f"domain rule: production={rule.get('production_config')} "
            f"({rule.get('production_pct_vs_itc4', 0.0):+.2f}%), "
            f"ITC={rule.get('itc_config')} "
            f"({rule.get('itc_pct_vs_itc4', 0.0):+.2f}%), "
            f"mean={rule.get('mean_pct_vs_itc4', 0.0):+.2f}%"
        )
    gate = report.get("gate", {})
    print(f"gate: {gate.get('decision')} — {gate.get('reason')}")


if __name__ == "__main__":
    raise SystemExit(main())
