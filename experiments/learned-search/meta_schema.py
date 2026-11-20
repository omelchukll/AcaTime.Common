#!/usr/bin/env python3
"""Shared meta-schema for AcaTime and ITC decision data.

Step 2 of GENERIC-META-ROADMAP.md. The schema is the common contract for the
Jev policy and the JEPA world model:

    state + entities + constraints + actions + outcomes

The exact solver still owns feasibility and score. This module only normalizes
the data so a model can train across domains.

Usage:
    python3 experiments/learned-search/meta_schema.py \
      --domain acatime \
      --candidate-root experiments/learned-search/data/l3-eject-production \
      --out experiments/learned-search/data/meta-acatime.jsonl

    python3 experiments/learned-search/meta_schema.py \
      --domain itc \
      --candidate-root experiments/learned-search/data/l3-eject-tg-spr18 \
      --out experiments/learned-search/data/meta-itc.jsonl
"""

from __future__ import annotations

import argparse
import glob
import json
import os
from typing import Any, Iterable

SCHEMA_VERSION = "1.0"

FAMILIES = (
    "objective",
    "time",
    "room",
    "distribution",
    "teacher",
    "student",
    "preference",
    "structure",
    "other",
)

FAMILY_KEYWORDS = (
    ("room", ("room", "classroom", "аудитор", "клас")),
    ("distribution", ("distribution", "розпод", "spread", "sequence", "послідов")),
    ("time", ("window", "вікн", "pair", "пар", "day", "день", "time", "час")),
    ("teacher", ("teacher", "виклад")),
    ("student", ("student", "студент", "group", "груп")),
    ("preference", ("preference", "побаж", "preferred")),
    ("objective", ("cost", "objective", "score", "оцін")),
)


def _text(value: Any) -> str:
    return str(value or "").strip().lower()


def constraint_family(rule_name: Any, rule_id: Any = 0, source: Any = "") -> str:
    """Map a domain-specific rule to a transferable constraint family."""
    text = _text(rule_name)
    for family, keywords in FAMILY_KEYWORDS:
        if any(keyword in text for keyword in keywords):
            return family
    source_text = _text(source)
    if source_text == "structural":
        return "structure"
    if rule_id and str(rule_id) == "1":
        return "objective"
    return "other"


def constraint_scope(hotspot: dict[str, Any], family: str) -> str:
    if family == "room":
        return "room"
    if hotspot.get("teacher_ids"):
        return "teacher"
    if hotspot.get("group_ids"):
        return "student_group"
    if hotspot.get("date") or hotspot.get("pair"):
        return "time"
    if hotspot.get("series_keys"):
        return "series"
    return "global"


def constraint_hardness(rule_name: Any, family: str) -> str:
    text = _text(rule_name)
    if any(word in text for word in ("hard", "conflict", "unassigned", "поруш", "жорст")):
        return "hard"
    if family in ("objective", "structure"):
        return "soft"
    return "soft"


def _float(value: Any, default: float = 0.0) -> float:
    try:
        if value is None:
            return default
        return float(value)
    except (TypeError, ValueError):
        return default


def _int(value: Any, default: int = 0) -> int:
    try:
        if value is None:
            return default
        return int(value)
    except (TypeError, ValueError):
        return default


def _safe_ratio(numerator: float, denominator: float) -> float:
    return numerator / max(1.0, abs(denominator))


def constraint_from_hotspot(hotspot: dict[str, Any], domain: str) -> dict[str, Any]:
    family = constraint_family(
        hotspot.get("rule_name"),
        hotspot.get("rule_id"),
        hotspot.get("source"),
    )
    rule_id = _int(hotspot.get("rule_id"))
    constraint_id = (
        f"rule:{rule_id}" if rule_id > 0 else f"structural:{hotspot.get('source', 'unknown')}"
    )
    return {
        "constraint_id": constraint_id,
        "family": family,
        "scope": constraint_scope(hotspot, family),
        "hardness": constraint_hardness(hotspot.get("rule_name"), family),
        "source": str(hotspot.get("source") or ("cheap_eval" if domain == "acatime" else "structural")),
        "weight": _float(hotspot.get("weight")),
        "value": _float(hotspot.get("rule_value")),
        "baseline": _float(hotspot.get("rule_baseline")),
        "delta": _float(hotspot.get("rule_delta")),
        "unit": _float(hotspot.get("unit")),
        "affected_series": list(hotspot.get("series_keys") or []),
        "affected_teachers": [str(x) for x in (hotspot.get("teacher_ids") or [])],
        "affected_groups": [str(x) for x in (hotspot.get("group_ids") or [])],
        "date": hotspot.get("date"),
        "pair": _int(hotspot.get("pair")),
        "series_count": _int(hotspot.get("series_count")),
        "domain_mean": _float(hotspot.get("series_domain_mean")),
        "domain_min": _float(hotspot.get("series_domain_min")),
        "heat_mean": _float(hotspot.get("series_heat_mean")),
        "low_days_count": _int(hotspot.get("series_low_days_count")),
        "free_domain_mean": _float(hotspot.get("series_free_domain_mean")),
        "free_domain_max": _int(hotspot.get("series_free_domain_max")),
        "ejectable_domain_mean": _float(hotspot.get("series_ejectable_domain_mean")),
        "ejectable_domain_max": _int(hotspot.get("series_ejectable_domain_max")),
        "multi_blocker_mean": _float(hotspot.get("series_multi_blocker_mean")),
        "same_day_peer_mean": _float(hotspot.get("series_same_day_peer_mean")),
        "locked_count": _int(hotspot.get("series_locked_count")),
        "metadata": {
            "rule_id": rule_id,
            "rule_name": hotspot.get("rule_name"),
            "domain": domain,
        },
    }


def entity_from_series(series: dict[str, Any]) -> dict[str, Any]:
    return {
        "entity_type": "series" if "series_key" in series else "class",
        "entity_id": str(series.get("series_key") or series.get("series_id") or ""),
        "features": {
            "domain_size": _float(series.get("domain_size")),
            "heat": _float(series.get("heat")),
            "conflict_degree": _float(series.get("conflict_degree")),
            "structural_score": _float(series.get("structural_score")),
            "low_days_danger": 1.0 if series.get("is_low_days_danger") else 0.0,
            "free_domain_count": _float(series.get("free_domain_count")),
            "single_blocker_domain_count": _float(series.get("single_blocker_domain_count")),
            "ejectable_domain_count": _float(series.get("ejectable_domain_count")),
            "multi_blocker_domain_count": _float(series.get("multi_blocker_domain_count")),
            "unique_blocker_count": _float(series.get("unique_blocker_count")),
            "same_day_peer_count": _float(series.get("same_day_peer_count")),
            "min_blockers": _float(series.get("min_blockers")),
        },
        "metadata": {
            "date": series.get("date"),
            "pair": series.get("pair"),
            "assigned": bool(series.get("assigned", True)),
            "single_blocker_series_keys": list(series.get("single_blocker_series_keys") or []),
        },
    }


def action_availability(instance: dict[str, Any], domain: str) -> dict[str, bool]:
    classrooms = _int(instance.get("classrooms"))
    return {
        "continue": True,
        "targeted_lns": True,
        "exact_sub": True,
        "ejection_chain": True,
        "room_repair": classrooms > 0,
        "config_switch": True,
        "stop": True,
    }


def action_from_candidate(
    candidate: dict[str, Any],
    continue_gain: float,
    base_score: float,
    remaining_ms: float,
) -> dict[str, Any]:
    spec = candidate.get("candidate") or {}
    features = spec.get("features") or {}
    gain = _float(candidate.get("gain"))
    recovery_gain = _float(candidate.get("recovery_gain"))
    recovery_best_gain = _float(candidate.get("recovery_best_gain"))
    time_ms = _float(candidate.get("time_ms"))
    recovery_time_ms = _float(candidate.get("recovery_time_ms"))
    return {
        "action_id": str(spec.get("candidate_id") or ""),
        "action_type": str(spec.get("strategy") or "targeted_lns"),
        "source": str(spec.get("source") or "unknown"),
        "targets": list(spec.get("series_keys") or []),
        "params": {
            "strategy": spec.get("strategy"),
            "series_count": len(spec.get("series_ids") or []),
        },
        "features": {
            "series_count": _float(features.get("series_count")),
            "domain_mean": _float(features.get("domain_mean")),
            "domain_min": _float(features.get("domain_min")),
            "heat_mean": _float(features.get("heat_mean")),
            "conflict_mean": _float(features.get("conflict_mean")),
            "structural_mean": _float(features.get("structural_mean")),
            "low_days_count": _float(features.get("low_days_count")),
            "teacher_count": _float(features.get("teacher_count")),
            "group_count": _float(features.get("group_count")),
            "rule_weight_max": _float(features.get("rule_weight_max")),
            "rule_delta_sum": _float(features.get("rule_delta_sum")),
            "free_domain_mean": _float(features.get("free_domain_mean")),
            "free_domain_sum": _float(features.get("free_domain_sum")),
            "single_blocker_domain_mean": _float(features.get("single_blocker_domain_mean")),
            "ejectable_domain_mean": _float(features.get("ejectable_domain_mean")),
            "ejectable_domain_sum": _float(features.get("ejectable_domain_sum")),
            "multi_blocker_domain_mean": _float(features.get("multi_blocker_domain_mean")),
            "same_day_peer_mean": _float(features.get("same_day_peer_mean")),
            "locked_series_count": _float(features.get("locked_series_count")),
            "unlocked_domain_count": _float(features.get("unlocked_domain_count")),
            "external_blocker_count": _float(features.get("external_blocker_count")),
        },
        "available": True,
        "outcome": {
            "gain": gain,
            "recovery_gain": recovery_gain,
            "recovery_best_gain": recovery_best_gain,
            "delta_vs_continue": recovery_best_gain - continue_gain,
            "delta_norm": _safe_ratio(recovery_best_gain - continue_gain, base_score),
            "time_ms": time_ms,
            "recovery_time_ms": recovery_time_ms,
            "time_norm": _safe_ratio(time_ms + recovery_time_ms, remaining_ms),
            "accepted": bool(candidate.get("accepted")),
            "recovered": bool(candidate.get("recovered")),
            "complete": _int(candidate.get("unassigned")) == 0,
            "changed_count": _int(candidate.get("changed_count")),
        },
    }


def continue_action(record: dict[str, Any], base_score: float, remaining_ms: float) -> dict[str, Any]:
    gain = _float(record.get("continue_gain"))
    recovery_gain = _float(record.get("continue_recovery_gain"))
    recovery_best_gain = _float(record.get("continue_recovery_best_gain"))
    time_ms = _float(record.get("continue_time_ms"))
    return {
        "action_id": "continue",
        "action_type": "continue",
        "source": "baseline",
        "targets": [],
        "params": {},
        "features": {},
        "available": True,
        "outcome": {
            "gain": gain,
            "recovery_gain": recovery_gain,
            "recovery_best_gain": recovery_best_gain,
            "delta_vs_continue": 0.0,
            "delta_norm": 0.0,
            "time_ms": time_ms,
            "recovery_time_ms": 0.0,
            "time_norm": _safe_ratio(time_ms, remaining_ms),
            "accepted": recovery_best_gain > 0,
            "recovered": recovery_gain >= 0,
            "complete": True,
            "changed_count": 0,
        },
    }


def adapt_decision(record: dict[str, Any], domain: str) -> dict[str, Any]:
    state = record.get("state") or {}
    instance = state.get("instance") or {}
    base_score = _float(state.get("base_score"))
    score = _float(state.get("score"))
    best = _float(state.get("best_score"))
    elapsed_ms = _float(state.get("elapsed_ms"))
    remaining_ms = _float(state.get("remaining_ms"))
    continue_gain = _float(record.get("continue_recovery_best_gain"))
    constraints = [
        constraint_from_hotspot(hotspot, domain)
        for hotspot in (state.get("hotspots") or [])
    ]
    entities = [
        entity_from_series(series)
        for series in (state.get("top_series") or [])
    ]
    actions = [continue_action(record, base_score, remaining_ms)]
    actions.extend(
        action_from_candidate(candidate, continue_gain, base_score, remaining_ms)
        for candidate in (record.get("candidates") or [])
    )
    return {
        "schema_version": SCHEMA_VERSION,
        "domain": domain,
        "run_id": str(record.get("run_id") or ""),
        "snapshot_id": str(record.get("snapshot_id") or ""),
        "iteration": _int(record.get("iteration")),
        "state": {
            "score": score,
            "best_score": best,
            "base_score": base_score,
            "score_ratio": _safe_ratio(score, base_score),
            "best_ratio": _safe_ratio(best, base_score),
            "stagnation": _int(state.get("stagnation")),
            "elapsed_s": elapsed_ms / 1000.0,
            "remaining_s": remaining_ms / 1000.0,
            "elapsed_fraction": _safe_ratio(elapsed_ms, elapsed_ms + remaining_ms),
            "population_size": len(state.get("population") or []),
            "cheap_engine": bool(state.get("cheap_engine_available")),
            "portfolio": state.get("portfolio"),
            "adaptive_portfolio": bool(state.get("adaptive_portfolio")),
            "recent_ops": [
                {
                    "operation": operation.get("operation_name"),
                    "reward": _float(operation.get("reward")),
                    "accepted": bool(operation.get("accepted")),
                    "milliseconds": _float(operation.get("milliseconds")),
                }
                for operation in (state.get("recent_ops") or [])[:12]
            ],
        },
        "instance": {
            "group_subjects": _int(instance.get("group_subjects")),
            "slots": _int(instance.get("slots")),
            "series": _int(instance.get("series")),
            "teachers": _int(instance.get("teachers")),
            "student_groups": _int(instance.get("student_groups")),
            "classrooms": _int(instance.get("classrooms")),
            "days": _int(instance.get("days")),
            "max_lessons_per_day": _int(instance.get("max_lessons_per_day")),
        },
        "constraints": constraints,
        "entities": entities,
        "action_availability": action_availability(instance, domain),
        "actions": actions,
        "metadata": {
            "source_schema": "candidate-decisions",
            "constraint_count": len(constraints),
            "entity_count": len(entities),
            "action_count": len(actions),
        },
    }


def adapt_snapshot(instance: dict[str, Any], snapshot: dict[str, Any], domain: str) -> dict[str, Any]:
    """Adapt a C# snapshot (state without candidate actions)."""
    instance_info = snapshot.get("instance") or instance or {}
    base_score = _float(snapshot.get("base_score"))
    score = _float(snapshot.get("score"))
    remaining_ms = max(
        0.0,
        _float(instance_info.get("timeout_ms"))
        - _float(snapshot.get("elapsed_ms")),
    )
    constraints = [
        constraint_from_hotspot(hotspot, domain)
        for hotspot in (snapshot.get("hotspots") or [])
    ]
    entities = [
        entity_from_series(series)
        for series in (snapshot.get("series") or [])
    ]
    return {
        "schema_version": SCHEMA_VERSION,
        "domain": domain,
        "run_id": str(snapshot.get("run_id") or ""),
        "snapshot_id": str(snapshot.get("snapshot_id") or ""),
        "iteration": _int(snapshot.get("iteration")),
        "state": {
            "score": score,
            "best_score": _float(snapshot.get("best_score")),
            "base_score": base_score,
            "score_ratio": _safe_ratio(score, base_score),
            "best_ratio": _safe_ratio(_float(snapshot.get("best_score")), base_score),
            "stagnation": _int(snapshot.get("stagnation")),
            "elapsed_s": _float(snapshot.get("elapsed_ms")) / 1000.0,
            "remaining_s": remaining_ms / 1000.0,
            "elapsed_fraction": _safe_ratio(
                _float(snapshot.get("elapsed_ms")),
                _float(snapshot.get("elapsed_ms")) + remaining_ms,
            ),
            "population_size": len(snapshot.get("population") or []),
            "cheap_engine": bool(snapshot.get("cheap_engine_available")),
            "portfolio": None,
            "adaptive_portfolio": False,
            "recent_ops": [
                {
                    "operation": operation.get("operation_name"),
                    "reward": _float(operation.get("reward")),
                    "accepted": bool(operation.get("accepted")),
                    "milliseconds": _float(operation.get("milliseconds")),
                }
                for operation in (snapshot.get("recent_ops") or [])[:12]
            ],
        },
        "instance": {
            "group_subjects": _int(instance_info.get("group_subjects")),
            "slots": _int(instance_info.get("slots")),
            "series": _int(instance_info.get("series")),
            "teachers": _int(instance_info.get("teachers")),
            "student_groups": _int(instance_info.get("student_groups")),
            "classrooms": _int(instance_info.get("classrooms")),
            "days": _int(instance_info.get("days")),
            "max_lessons_per_day": _int(instance_info.get("max_lessons_per_day")),
        },
        "constraints": constraints,
        "entities": entities,
        "action_availability": action_availability(instance_info, domain),
        "actions": [],
        "metadata": {
            "source_schema": "snapshot",
            "constraint_count": len(constraints),
            "entity_count": len(entities),
            "action_count": 0,
        },
    }


def validate_decision(decision: dict[str, Any]) -> list[str]:
    errors: list[str] = []
    if decision.get("schema_version") != SCHEMA_VERSION:
        errors.append("schema_version")
    if decision.get("domain") not in ("acatime", "itc"):
        errors.append("domain")
    state = decision.get("state") or {}
    for key in ("score", "best_score", "base_score", "score_ratio", "stagnation"):
        if key not in state:
            errors.append(f"state.{key}")
    for constraint in decision.get("constraints") or []:
        if constraint.get("family") not in FAMILIES:
            errors.append("constraint.family")
        if constraint.get("scope") not in (
            "global",
            "series",
            "teacher",
            "student_group",
            "room",
            "time",
        ):
            errors.append("constraint.scope")
        if constraint.get("hardness") not in ("hard", "soft"):
            errors.append("constraint.hardness")
    for action in decision.get("actions") or []:
        if action.get("action_type") not in (
            "continue",
            "targeted_lns",
            "exact_sub",
            "ejection_chain",
            "room_repair",
            "config_switch",
            "stop",
        ):
            errors.append("action.type")
        outcome = action.get("outcome") or {}
        for key in ("gain", "recovery_best_gain", "delta_norm", "time_norm"):
            if key not in outcome:
                errors.append(f"action.outcome.{key}")
    return errors


def iter_decisions(root: str) -> Iterable[dict[str, Any]]:
    pattern = os.path.join(root, "**", "candidate-decisions-*.jsonl")
    for path in sorted(glob.glob(pattern, recursive=True)):
        with open(path, encoding="utf-8") as handle:
            for line in handle:
                line = line.strip()
                if line:
                    yield json.loads(line)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--domain", choices=("acatime", "itc"), required=True)
    parser.add_argument("--candidate-root", required=True)
    parser.add_argument("--out", required=True)
    parser.add_argument("--limit", type=int, default=0)
    args = parser.parse_args()

    count = 0
    errors = 0
    with open(args.out, "w", encoding="utf-8") as output:
        for record in iter_decisions(args.candidate_root):
            if args.limit and count >= args.limit:
                break
            decision = adapt_decision(record, args.domain)
            problems = validate_decision(decision)
            if problems:
                errors += 1
                print(f"invalid {decision.get('snapshot_id')}: {problems[:5]}")
                continue
            output.write(json.dumps(decision, ensure_ascii=False) + "\n")
            count += 1
    print(f"wrote {count} decisions to {args.out} ({errors} invalid)")
    return 0 if errors == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
