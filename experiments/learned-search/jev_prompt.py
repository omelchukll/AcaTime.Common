#!/usr/bin/env python3
"""Render a strategic state card as a typed Jev prompt.

This is the text interface for an open-weight Jev-style decision model. It
does not train anything; it turns the C# `action-decisions-*.jsonl` state card
into a compact prompt and parses the model's JSON answer.

Usage:
    python3 experiments/learned-search/jev_prompt.py \
      --data-dir experiments/learned-search/data/production-strategic-itc \
      --limit 3

The answer format is deliberately small and typed:

    {"action": "switch_portfolio", "confidence": 0.72, "reason": "..."}
"""

from __future__ import annotations

import argparse
import glob
import json
import os
from typing import Any

ACTION_HELP = {
    "continue": "run the normal local-search cycle for the action budget",
    "repair": "run repeated destroy-repair bursts; only improvements are kept",
    "perturb": "chain-kick, accept a bounded loss, then re-descend",
    "switch_portfolio": "switch between the series and ITC operator portfolios",
    "stop": "return the best schedule and stop searching",
}


def load_decisions(data_dir: str, pattern: str) -> list[dict[str, Any]]:
    rows: list[dict[str, Any]] = []
    for path in sorted(glob.glob(os.path.join(data_dir, pattern), recursive=True)):
        with open(path, "r", encoding="utf-8") as handle:
            for line in handle:
                line = line.strip()
                if line:
                    rows.append(json.loads(line))
    return rows


def render_prompt(record: dict[str, Any]) -> str:
    state = record.get("state") or {}
    actions = state.get("actions") or []
    instance = state.get("instance") or {}
    population = state.get("population") or []
    series = state.get("top_series") or []
    hotspots = state.get("hotspots") or []
    recent = state.get("recent_ops") or []

    lines = [
        "You are Jev, a typed decision model for a university timetabling",
        "solver. Choose the next strategic action. Do not invent actions.",
        "",
        "State card:",
        f"- score={state.get('score')} best={state.get('best_score')} "
        f"base={state.get('base_score')} stagnation={state.get('stagnation')}",
        f"- elapsed_ms={state.get('elapsed_ms')} remaining_ms={state.get('remaining_ms')}",
        f"- portfolio={state.get('portfolio')} "
        f"adaptive={state.get('adaptive_portfolio')}",
        f"- instance: slots={instance.get('slots')} series={instance.get('series')} "
        f"teachers={instance.get('teachers')} groups={instance.get('student_groups')} "
        f"days={instance.get('days')}",
        f"- population: {json.dumps(population[:8], ensure_ascii=False)}",
        "",
        "Top constrained series:",
    ]
    for item in series[:8]:
        lines.append(
            f"- {item.get('series_key')} date={item.get('date')} "
            f"pair={item.get('pair')} heat={item.get('heat'):.1f} "
            f"domain={item.get('domain_size')} conflict={item.get('conflict_degree')} "
            f"structural={item.get('structural_score')} "
            f"low_days={item.get('is_low_days_danger')}"
        )
    if not series:
        lines.append("- (none)")

    lines.extend(["", "Hotspots:"])
    for item in hotspots[:6]:
        rule = (
            f"rule={item.get('rule_id')} ({item.get('rule_name')}) "
            f"value={item.get('rule_value')} baseline={item.get('rule_baseline')} "
            f"delta={item.get('rule_delta')} "
            if item.get("rule_id")
            else ""
        )
        lines.append(
            f"- {rule}source={item.get('source')} weight={item.get('weight'):.1f} "
            f"series={item.get('series_keys')} date={item.get('date')} "
            f"pair={item.get('pair')}"
        )
    if not hotspots:
        lines.append("- (none)")

    lines.extend(["", "Recent operators:"])
    for item in recent[:8]:
        lines.append(
            f"- op={item.get('operation')} ({item.get('operation_name')}) "
            f"reward={item.get('reward')} ms={item.get('milliseconds')} "
            f"accepted={item.get('accepted')}"
        )
    if not recent:
        lines.append("- (none)")

    lines.extend(["", "Available actions:"])
    for action in actions:
        action_type = action.get("type", "unknown")
        lines.append(
            f"- {action_type}: {ACTION_HELP.get(action_type, 'unknown action')}; "
            f"budget_ms={action.get('budget_ms')}"
            + (
                f"; portfolio={action.get('portfolio')}"
                if action.get("portfolio")
                else ""
            )
        )

    lines.extend(
        [
            "",
            "Question: which strategic action should be executed next?",
            'Answer with JSON only: {"action": "<type>", "confidence": <0..1>, '
            '"reason": "<short>"}',
        ]
    )
    return "\n".join(lines)


def parse_answer(text: str) -> dict[str, Any] | None:
    text = text.strip()
    if not text:
        return None
    try:
        return json.loads(text)
    except json.JSONDecodeError:
        # Accept a bare action name or a fenced JSON block.
        if "```" in text:
            start = text.find("{")
            end = text.rfind("}")
            if start >= 0 and end > start:
                try:
                    return json.loads(text[start : end + 1])
                except json.JSONDecodeError:
                    pass
        for action in ACTION_HELP:
            if action in text:
                return {"action": action, "confidence": None, "reason": "bare"}
    return None


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--data-dir", required=True)
    parser.add_argument(
        "--decisions-pattern", default="**/action-decisions-*.jsonl"
    )
    parser.add_argument("--limit", type=int, default=3)
    parser.add_argument("--out", default="")
    args = parser.parse_args()

    records = load_decisions(args.data_dir, args.decisions_pattern)
    if not records:
        print("no decision records found")
        return 1

    prompts = [render_prompt(record) for record in records[: args.limit]]
    if args.out:
        os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
        with open(args.out, "w", encoding="utf-8") as handle:
            for index, prompt in enumerate(prompts):
                handle.write(f"### state {index}\n{prompt}\n\n")
        print(f"wrote {args.out}")
    else:
        for index, prompt in enumerate(prompts):
            print(f"### state {index}")
            print(prompt)
            print()

    # Sanity-check the parser on a canonical answer.
    assert parse_answer('{"action": "stop", "confidence": 0.9}')["action"] == "stop"
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
