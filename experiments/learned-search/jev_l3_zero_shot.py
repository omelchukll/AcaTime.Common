#!/usr/bin/env python3
"""Zero-shot Jev-Style candidate ranking on the L3 timetabling states.

This is a plumbing/transfer test, not a training run. It asks the local
Jev-Style 0.8B decision model to choose between concrete repair candidates and
`continue`, then compares the choice with the exact counterfactual labels.

Run with the isolated Jev venv:
    experiments/learned-search/.venv-jev/bin/python \
      experiments/learned-search/jev_l3_zero_shot.py \
      --out experiments/learned-search/data/jev-l3-zero-shot.json
"""

from __future__ import annotations

import argparse
import glob
import json
import os
import statistics
from typing import Any

from jev_style import JevStyle, choice, noul, score

DEFAULT_MODEL = "chaoliangUNSW/Jev-Style-0.8B-Decision-v3-MLX"


def load_states(root: str) -> list[dict[str, Any]]:
    rows: list[dict[str, Any]] = []
    pattern = os.path.join(root, "**", "candidate-decisions-*.jsonl")
    for path in sorted(glob.glob(pattern, recursive=True)):
        with open(path, encoding="utf-8") as handle:
            for line in handle:
                line = line.strip()
                if not line:
                    continue
                record = json.loads(line)
                if record.get("candidates"):
                    rows.append(record)
    return rows


def state_text(record: dict[str, Any]) -> str:
    state = record.get("state") or {}
    lines = [
        "Task: university timetabling. A local-search solver is deciding whether to run a repair candidate or continue normal search.",
        "The score is higher-is-better. The current state is complete and feasible.",
        f"Instance: {state.get('instance')}",
        f"Current score: {state.get('score')}; best score: {state.get('best_score')}; base score: {state.get('base_score')}.",
        f"Stagnation: {state.get('stagnation')} iterations without improvement.",
        f"Elapsed: {float(state.get('elapsed_ms') or 0) / 1000:.1f}s; remaining: {float(state.get('remaining_ms') or 0) / 1000:.1f}s.",
        "Top rule hotspots:",
    ]
    for hotspot in (state.get("hotspots") or [])[:6]:
        lines.append(
            f"- rule {hotspot.get('rule_id')} {hotspot.get('rule_name')}: "
            f"value {hotspot.get('rule_value')}, baseline {hotspot.get('rule_baseline')}, "
            f"delta {hotspot.get('rule_delta')}, unit {hotspot.get('unit')}, "
            f"affected series {hotspot.get('series_count')}, "
            f"domain mean {hotspot.get('series_domain_mean')}, "
            f"domain min {hotspot.get('series_domain_min')}, "
            f"heat {hotspot.get('series_heat_mean')}"
        )
    lines.append("Top series:")
    for series in (state.get("top_series") or [])[:8]:
        lines.append(
            f"- {series.get('series_key')}: heat {series.get('heat')}, "
            f"domain {series.get('domain_size')}, conflict {series.get('conflict_degree')}, "
            f"structural {series.get('structural_score')}, "
            f"low-days-danger {series.get('is_low_days_danger')}"
        )
    lines.append("Recent operations:")
    for operation in (state.get("recent_ops") or [])[:8]:
        lines.append(
            f"- {operation.get('operation_name')}: reward {operation.get('reward')}, "
            f"accepted {operation.get('accepted')}, {operation.get('milliseconds')}ms"
        )
    return "\n".join(lines)


def candidate_text(candidate: dict[str, Any], state: dict[str, Any]) -> str:
    spec = candidate.get("candidate") or {}
    features = spec.get("features") or {}
    series_keys = set(spec.get("series_keys") or [])
    overlaps = [
        hotspot
        for hotspot in (state.get("hotspots") or [])
        if hotspot.get("rule_id") and series_keys & set(hotspot.get("series_keys") or [])
    ]
    rule_text = ",".join(
        f"{hotspot.get('rule_id')}:{hotspot.get('rule_delta')}"
        for hotspot in overlaps[:3]
    )
    if not rule_text:
        rule_text = "none"
    return (
        f"{spec.get('strategy')}/{spec.get('source')}; {len(spec.get('series_ids') or [])} series; "
        f"rules {rule_text}; domain {float(features.get('domain_mean') or 0):.1f}/"
        f"{float(features.get('domain_min') or 0):.0f}; heat {float(features.get('heat_mean') or 0):.0f}; "
        f"conflict {float(features.get('conflict_mean') or 0):.1f}; "
        f"rule delta {float(features.get('rule_delta_sum') or 0):.0f}"
    )


def option_map(record: dict[str, Any], include_continue: bool = True) -> dict[str, str]:
    state = record.get("state") or {}
    options = {
        f"C{index}": candidate_text(candidate, state)
        for index, candidate in enumerate(record["candidates"])
    }
    if include_continue:
        options["continue"] = (
            "continue normal local search for the same 4 seconds; no destroy/repair candidate"
        )
    return options


def load_actual(record: dict[str, Any], option: str) -> float:
    if option == "continue":
        return float(record.get("continue_recovery_best_gain") or 0)
    index = int(option[1:])
    return float(record["candidates"][index].get("recovery_best_gain") or 0)


def oracle(record: dict[str, Any]) -> float:
    values = [float(record.get("continue_recovery_best_gain") or 0)]
    values.extend(float(c.get("recovery_best_gain") or 0) for c in record["candidates"])
    return max(values)


def evaluate(
    records: list[dict[str, Any]],
    choices: list[str],
    variant: str,
) -> dict[str, Any]:
    chosen = [load_actual(record, option) for record, option in zip(records, choices)]
    continue_values = [float(record.get("continue_recovery_best_gain") or 0) for record in records]
    oracle_values = [oracle(record) for record in records]
    deltas = [a - b for a, b in zip(chosen, continue_values)]
    per_state = []
    for record, option, gain, cont, orc in zip(records, choices, chosen, continue_values, oracle_values):
        per_state.append(
            {
                "snapshot_id": record.get("snapshot_id"),
                "run_id": record.get("run_id"),
                "choice": option,
                "choice_gain": gain,
                "continue_gain": cont,
                "oracle_gain": orc,
                "delta": gain - cont,
            }
        )
    return {
        "variant": variant,
        "states": len(records),
        "mean_chosen": statistics.mean(chosen),
        "mean_continue": statistics.mean(continue_values),
        "mean_oracle": statistics.mean(oracle_values),
        "mean_delta": statistics.mean(deltas),
        "median_delta": statistics.median(deltas),
        "wins": sum(1 for d in deltas if d > 0),
        "ties": sum(1 for d in deltas if d == 0),
        "losses": sum(1 for d in deltas if d < 0),
        "continue_rate": sum(1 for option in choices if option == "continue") / len(choices),
        "chosen_sources": {
            source: sum(
                1
                for record, option in zip(records, choices)
                if option != "continue"
                and (record["candidates"][int(option[1:])].get("candidate") or {}).get("source") == source
            )
            for source in sorted(
                {
                    (candidate.get("candidate") or {}).get("source", "unknown")
                    for record in records
                    for candidate in record["candidates"]
                }
            )
        },
        "per_state": per_state,
    }


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument(
        "--root",
        default="experiments/learned-search/data/l3-candidates",
    )
    parser.add_argument("--model", default=DEFAULT_MODEL)
    parser.add_argument(
        "--out",
        default="experiments/learned-search/data/jev-l3-zero-shot.json",
    )
    parser.add_argument("--limit", type=int, default=0)
    args = parser.parse_args()

    records = load_states(args.root)
    if args.limit:
        records = records[: args.limit]
    if not records:
        print("no L3 states found")
        return 1
    print(f"states={len(records)} model={args.model}")
    print("loading Jev-Style...")
    js = JevStyle.from_pretrained(args.model, precision="8bit")
    print("loaded")

    choice_choices: list[str] = []
    noul_choices: list[str] = []
    score_choices: list[str] = []
    choice_probabilities: list[dict[str, float]] = []
    noul_probabilities_list: list[dict[str, float]] = []
    score_values_list: list[dict[str, float]] = []
    details: list[dict[str, Any]] = []

    for index, record in enumerate(records, 1):
        state = state_text(record)
        candidate_options = option_map(record, include_continue=False)
        question = (
            "Which candidate is most likely to produce the highest final schedule score? "
            "The score is higher-is-better. Each candidate runs 2 seconds of repair plus "
            "2 seconds of recovery. The candidates target known rule violations and can "
            "improve the score by thousands of points. Choose the candidate with the "
            "highest expected gain, not the safest option."
        )
        result = js.decide(
            state,
            {"best": choice(question, candidate_options)},
        )
        choice_answer = result["answers"]["best"]
        choice_option = choice_answer["choice"]
        choice_choices.append(choice_option)
        choice_probabilities.append(
            {
                option: float(probability)
                for option, probability in (choice_answer.get("probabilities") or {}).items()
            }
        )

        # Independent yes/no per candidate: will it improve by at least 500?
        noul_questions = {
            option: noul(
                f"Candidate {option}: {description}. "
                "Will this candidate improve the final score by at least 500 points "
                "compared with continuing normal search for the same total time?"
            )
            for option, description in candidate_options.items()
        }
        noul_result = js.decide(state, noul_questions)
        noul_probabilities = {
            option: float(noul_result["answers"][option]["noul"])
            for option in noul_questions
        }
        noul_probabilities_list.append(noul_probabilities)
        best_noul = max(noul_probabilities, key=noul_probabilities.get)
        noul_choices.append(best_noul)

        # Ordered score per candidate.
        score_questions = {
            option: score(
                f"Candidate {option}: {description}. "
                "How will this candidate affect the final score compared with continuing "
                "normal search for the same total time?",
                ["much worse", "worse", "same", "better", "much better"],
            )
            for option, description in candidate_options.items()
        }
        score_result = js.decide(state, score_questions)
        score_values = {
            option: float(score_result["answers"][option]["score"])
            for option in score_questions
        }
        score_values_list.append(score_values)
        best_score = max(score_values, key=score_values.get)
        score_choices.append(best_score)

        details.append(
            {
                "snapshot_id": record.get("snapshot_id"),
                "run_id": record.get("run_id"),
                "continue_gain": float(record.get("continue_recovery_best_gain") or 0),
                "oracle_gain": oracle(record),
                "candidates": {
                    option: {
                        "description": description,
                        "gain": load_actual(record, option),
                    }
                    for option, description in candidate_options.items()
                },
                "choice": {
                    "option": choice_option,
                    "probabilities": choice_probabilities[-1],
                    "confidence": choice_answer.get("confidence"),
                },
                "noul": {
                    "probabilities": noul_probabilities,
                    "choice": best_noul,
                },
                "score": {
                    "values": score_values,
                    "choice": best_score,
                },
            }
        )
        print(
            f"[{index}/{len(records)}] {record.get('snapshot_id')} "
            f"choice={choice_option} p={choice_probabilities[-1].get(choice_option, 0):.3f} "
            f"noul={best_noul} p={noul_probabilities[best_noul]:.3f} "
            f"score={best_score} v={score_values[best_score]:.2f} "
            f"continue={record.get('continue_recovery_best_gain')}"
        )

    variants = [
        evaluate(records, choice_choices, "choice_always"),
        evaluate(records, noul_choices, "noul_always"),
        evaluate(records, score_choices, "score_always"),
    ]
    for threshold in (0.15, 0.20, 0.25, 0.30):
        choices = [
            top if choice_probabilities[index].get(top, 0.0) > threshold else "continue"
            for index, top in enumerate(choice_choices)
        ]
        variants.append(evaluate(records, choices, f"choice_gate_{threshold:g}"))
    for threshold in (0.15, 0.20, 0.25, 0.30):
        choices = [
            top if noul_probabilities_list[index].get(top, 0.0) > threshold else "continue"
            for index, top in enumerate(noul_choices)
        ]
        variants.append(evaluate(records, choices, f"noul_gate_{threshold:g}"))
    for threshold in (1.5, 1.8, 2.0, 2.2):
        choices = [
            top if score_values_list[index].get(top, 0.0) > threshold else "continue"
            for index, top in enumerate(score_choices)
        ]
        variants.append(evaluate(records, choices, f"score_gate_{threshold:g}"))

    result = {
        "model": args.model,
        "states": len(records),
        "variants": variants,
        "details": details,
    }
    with open(args.out, "w", encoding="utf-8") as handle:
        json.dump(result, handle, indent=2)
    print("\nsummary:")
    for variant in result["variants"]:
        print(
            f"  {variant['variant']:22s} chosen={variant['mean_chosen']:8.1f} "
            f"continue={variant['mean_continue']:8.1f} "
            f"oracle={variant['mean_oracle']:8.1f} "
            f"delta={variant['mean_delta']:+8.1f} "
            f"w/t/l={variant['wins']}/{variant['ties']}/{variant['losses']} "
            f"continue_rate={variant['continue_rate']:.2f}"
        )
    print(f"wrote {args.out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
