#!/usr/bin/env python3
"""Choice-only StartLux 4B zero-shot run on the L3 states.

The full choice/noul/score run is slow on MLX. This variant asks only the
candidate-ranking question, which is the one that matters for the ranker.

Run against the local StartLux server:
    experiments/learned-search/.venv-startlux/bin/python -u \
      experiments/learned-search/startlux_l3_choice_only.py \
      --out experiments/learned-search/data/startlux-l3-choice-only.json
"""

from __future__ import annotations

import argparse
import json
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

from startlux_l3_zero_shot import (  # noqa: E402
    DEFAULT_URL,
    decide,
    evaluate,
    load_states,
    option_map,
    state_text,
)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument(
        "--root",
        default="experiments/learned-search/data/l3-candidates",
    )
    parser.add_argument("--url", default=DEFAULT_URL)
    parser.add_argument(
        "--out",
        default="experiments/learned-search/data/startlux-l3-choice-only.json",
    )
    parser.add_argument("--limit", type=int, default=0)
    parser.add_argument(
        "--exclude-sources",
        default="rule_family,multi_hotspot",
        help="Comma-separated candidate sources to hide from the model",
    )
    args = parser.parse_args()
    excluded = {
        value.strip()
        for value in args.exclude_sources.split(",")
        if value.strip()
    }

    records = load_states(args.root)
    if args.limit:
        records = records[: args.limit]
    if not records:
        print("no L3 states found")
        return 1
    print(f"states={len(records)} url={args.url}")

    choices: list[str] = []
    probabilities: list[dict[str, float]] = []
    details: list[dict] = []
    question = (
        "Which candidate is most likely to produce the highest final schedule score? "
        "The score is higher-is-better. Each candidate runs 2 seconds of repair plus "
        "2 seconds of recovery. The candidates target known rule violations and can "
        "improve the score by thousands of points. Choose the candidate with the "
        "highest expected gain, not the safest option."
    )
    for index, record in enumerate(records, 1):
        state = state_text(record)
        allowed = {
            f"C{candidate_index}"
            for candidate_index, candidate in enumerate(record["candidates"])
            if not any(
                (candidate.get("candidate") or {}).get("source", "").startswith(f"{source}:")
                or (candidate.get("candidate") or {}).get("source") == source
                for source in excluded
            )
        }
        options = {
            option: description
            for option, description in option_map(record).items()
            if option in allowed
        }
        if not options:
            print(f"[{index}/{len(records)}] {record.get('snapshot_id')} no options")
            continue
        result = decide(
            args.url,
            state,
            {
                "best": {
                    "type": "choice",
                    "instructions": question,
                    "criteria": options,
                }
            },
        )
        answer = result["answers"]["best"]
        choice = answer["choice"]
        choices.append(choice)
        probabilities.append(
            {option: float(p) for option, p in (answer.get("probabilities") or {}).items()}
        )
        details.append(
            {
                "snapshot_id": record.get("snapshot_id"),
                "choice": choice,
                "probability": probabilities[-1].get(choice),
                "probabilities": probabilities[-1],
                "continue_gain": float(record.get("continue_recovery_best_gain") or 0),
                "candidates": {
                    option: {
                        "description": description,
                        "gain": float(record["candidates"][int(option[1:])].get("recovery_best_gain") or 0),
                    }
                    for option, description in options.items()
                },
            }
        )
        print(
            f"[{index}/{len(records)}] {record.get('snapshot_id')} "
            f"choice={choice} p={probabilities[-1].get(choice, 0):.3f}"
        )

    variants = [evaluate(records, choices, "choice_always")]
    for threshold in (0.15, 0.20, 0.25, 0.30, 0.35, 0.40):
        gated = [
            top if probabilities[i].get(top, 0.0) > threshold else "continue"
            for i, top in enumerate(choices)
        ]
        variants.append(evaluate(records, gated, f"choice_gate_{threshold:g}"))

    result = {
        "model": "StartLux-Decision-v1.1-4B-Instant-MLX-4bit",
        "url": args.url,
        "states": len(records),
        "variants": variants,
        "details": details,
    }
    with open(args.out, "w", encoding="utf-8") as handle:
        json.dump(result, handle, indent=2)
    print("\nsummary:")
    for variant in variants:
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
