"""Shared schema for learned schedule world models.

The same transition format feeds both:
  - Jev-style typed decision models (state card -> action probabilities);
  - JEPA-style world models (state, action -> latent post-state / value).

Design rules:
  - snake_case everywhere (matches the C# SnapshotWriter JSON);
  - state is a list of candidate indices in `class_order`;
  - only changed classes are stored per transition (state_after is reconstructed);
  - every record carries enough metadata to reproduce the exact action.

Schema version: 0.1
"""

from __future__ import annotations

import hashlib
import json
import os
import time
from dataclasses import asdict, dataclass, field
from typing import Any, Iterable, Iterator

SCHEMA_VERSION = "0.1"


@dataclass
class ActionRecord:
    type: str = "ruin_recreate"
    strategy: str = "random"  # random | group | targeted | operator
    seed_class_id: int | None = None
    ruin_class_ids: list[int] = field(default_factory=list)
    group_id: int | None = None
    ruin_size: int = 0
    noise: float = 0.0
    params: dict[str, Any] = field(default_factory=dict)


@dataclass
class OutcomeRecord:
    accepted: bool = False
    accepted_by_noise: bool = False
    score_before: float = 0.0
    score_after: float = 0.0
    delta: float = 0.0
    best_score: float = 0.0
    best_improved: bool = False
    hard_violations: int = 0
    failed_repair: bool = False
    # class_id -> candidate index; only changed classes
    changed: dict[int, int] = field(default_factory=dict)
    changed_class_ids: list[int] = field(default_factory=list)


@dataclass
class TransitionRecord:
    schema_version: str = SCHEMA_VERSION
    source: str = "lns"
    run_id: str = ""
    instance_id: str = ""
    iteration: int = 0
    elapsed_s: float = 0.0
    state_hash: str = ""
    state_before: list[int] = field(default_factory=list)
    action: ActionRecord = field(default_factory=ActionRecord)
    outcome: OutcomeRecord = field(default_factory=OutcomeRecord)
    meta: dict[str, Any] = field(default_factory=dict)


# ── I/O ───────────────────────────────────────────────────────────────────

def now_run_id(prefix: str) -> str:
    return f"{prefix}-{time.strftime('%Y%m%d-%H%M%S')}"


def append_jsonl(path: str, record: dict[str, Any]) -> None:
    os.makedirs(os.path.dirname(os.path.abspath(path)) or ".", exist_ok=True)
    with open(path, "a", encoding="utf-8") as handle:
        handle.write(json.dumps(record, ensure_ascii=False, separators=(",", ":")))
        handle.write("\n")


def iter_jsonl(path: str) -> Iterator[dict[str, Any]]:
    with open(path, "r", encoding="utf-8") as handle:
        for line in handle:
            line = line.strip()
            if line:
                yield json.loads(line)


def read_jsonl(path: str) -> list[dict[str, Any]]:
    return list(iter_jsonl(path))


def write_json(path: str, value: Any) -> None:
    os.makedirs(os.path.dirname(os.path.abspath(path)) or ".", exist_ok=True)
    with open(path, "w", encoding="utf-8") as handle:
        json.dump(value, handle, ensure_ascii=False, indent=2)


def load_json(path: str) -> Any:
    with open(path, "r", encoding="utf-8") as handle:
        return json.load(handle)


# ── Instance / state helpers ─────────────────────────────────────────────

def build_instance_record(
    meta: dict[str, Any],
    *,
    instance_id: str,
    source: str,
    run_id: str,
    class_order: list[int],
    score_kind: str = "proxy_time_dist",
    score_direction: str = "lower_is_better",
) -> dict[str, Any]:
    """Self-contained static record. `meta` is copied so the dataset does not
    depend on the original files surviving."""
    return {
        "schema_version": SCHEMA_VERSION,
        "source": source,
        "run_id": run_id,
        "instance_id": instance_id,
        "created": time.strftime("%Y-%m-%dT%H:%M:%S"),
        "class_order": class_order,
        "state_encoding": "candidate_index_per_class_in_class_order",
        "score_kind": score_kind,
        "score_direction": score_direction,
        "weights": meta.get("weights", {}),
        "class_count": len(meta.get("classes", [])),
        "distribution_count": len(meta.get("distributions", [])),
        "room_count": len(meta.get("rooms", [])),
        "meta": meta,
    }


def diff_assignment(
    before: list[int],
    after: list[int],
    class_ids: list[int],
) -> dict[int, int]:
    if len(before) != len(after) or len(before) != len(class_ids):
        raise ValueError("assignment and class_ids lengths differ")
    return {
        class_ids[i]: int(after[i])
        for i in range(len(before))
        if int(before[i]) != int(after[i])
    }


def reconstruct_after(
    before: list[int],
    changed: dict[Any, Any],
    class_order: list[int],
) -> list[int]:
    """Reconstruct state_after from state_before + changed.

    `changed` keys may be ints (Python) or strings (JSON); `class_order` maps
    class ids to positions in the state list.
    """
    after = [int(x) for x in before]
    index = {int(cid): i for i, cid in enumerate(class_order)}
    for key, value in changed.items():
        cid = int(key)
        if cid not in index:
            raise KeyError(f"changed class {cid} not in class_order")
        after[index[cid]] = int(value)
    return after


def state_hash(state: list[int]) -> str:
    payload = ",".join(str(int(x)) for x in state).encode("ascii")
    return hashlib.blake2b(payload, digest_size=16).hexdigest()


# ── Records ──────────────────────────────────────────────────────────────

def make_transition(
    *,
    source: str,
    run_id: str,
    instance_id: str,
    iteration: int,
    elapsed_s: float,
    state_before: list[int],
    action: ActionRecord,
    outcome: OutcomeRecord,
    meta: dict[str, Any] | None = None,
) -> dict[str, Any]:
    digest = state_hash(state_before)
    record = TransitionRecord(
        source=source,
        run_id=run_id,
        instance_id=instance_id,
        iteration=iteration,
        elapsed_s=elapsed_s,
        state_hash=digest,
        state_before=[int(x) for x in state_before],
        action=action,
        outcome=outcome,
        meta=meta or {},
    )
    return asdict(record)


def summarize(records: Iterable[dict[str, Any]], lower_is_better: bool = True) -> dict[str, Any]:
    rows = list(records)
    if not rows:
        return {"n": 0}
    deltas = [float(r["outcome"]["delta"]) for r in rows]
    accepted = [bool(r["outcome"]["accepted"]) for r in rows]
    improved = [bool(r["outcome"]["best_improved"]) for r in rows]
    strategies: dict[str, int] = {}
    ruin_sizes: list[int] = []
    for row in rows:
        action = row.get("action", {})
        strategy = str(action.get("strategy", "unknown"))
        strategies[strategy] = strategies.get(strategy, 0) + 1
        ruin_sizes.append(int(action.get("ruin_size", 0)))
    return {
        "n": len(rows),
        "accepted": sum(accepted),
        "accepted_rate": sum(accepted) / len(rows),
        "improved": sum(improved),
        "improved_rate": sum(improved) / len(rows),
        "mean_delta": sum(deltas) / len(deltas),
        "score_direction": "lower_is_better" if lower_is_better else "higher_is_better",
        "improved_delta_share": (
            sum(1 for d in deltas if d < 0) / len(deltas)
            if lower_is_better
            else sum(1 for d in deltas if d > 0) / len(deltas)
        ),
        "worsened_delta_share": (
            sum(1 for d in deltas if d > 0) / len(deltas)
            if lower_is_better
            else sum(1 for d in deltas if d < 0) / len(deltas)
        ),
        "delta_positive_share": sum(1 for d in deltas if d > 0) / len(deltas),
        "delta_negative_share": sum(1 for d in deltas if d < 0) / len(deltas),
        "zero_delta_share": sum(1 for d in deltas if d == 0) / len(deltas),
        "strategies": strategies,
        "mean_ruin_size": sum(ruin_sizes) / len(ruin_sizes) if ruin_sizes else 0.0,
        "unique_states": len({state_hash(r["state_before"]) for r in rows}),
    }
