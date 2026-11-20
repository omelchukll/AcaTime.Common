#!/usr/bin/env python3
"""Render the config-level oracle summary as a Markdown report.

Usage:
    python3 experiments/learned-search/config_oracle_report.py \
      --summary experiments/learned-search/data/config-oracle.json \
      --out experiments/learned-search/CONFIG-ORACLE-RESULTS.md
"""

from __future__ import annotations

import argparse
import json
import os
from typing import Any


def fmt_score(value: Any) -> str:
    if value is None:
        return "—"
    return f"{float(value):,.0f}"


def fmt_pct(value: Any) -> str:
    if value is None:
        return "—"
    return f"{float(value):+.2f}%"


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument(
        "--summary",
        default="experiments/learned-search/data/config-oracle.json",
    )
    parser.add_argument(
        "--out",
        default="experiments/learned-search/CONFIG-ORACLE-RESULTS.md",
    )
    parser.add_argument("--root", default=os.getcwd())
    args = parser.parse_args()

    summary = json.load(open(os.path.join(args.root, args.summary), encoding="utf-8"))
    per_instance = summary.get("per_instance", {})
    per_config = summary.get("per_config", {})
    gate = summary.get("gate", {})
    protocol = summary.get("protocol", {})

    lines: list[str] = []
    lines.append("# Config-level oracle over `itc4` — results")
    lines.append("")
    lines.append("Status: measured, 2026-11-15  ")
    lines.append("Branch: `learned-decision-models`  ")
    lines.append("Rows: `experiments/learned-search/data/config-oracle-rows.jsonl`  ")
    lines.append("Summary: `experiments/learned-search/data/config-oracle.json`")
    lines.append("")
    lines.append("## 1. Question")
    lines.append("")
    lines.append(
        "Can a config-level selector beat fixed `itc4` by a worthwhile margin?"
    )
    lines.append(
        "The measured ceiling is the per-instance oracle: for each instance, "
        "the best config mean across the fixed portfolio. The selector only "
        "chooses a complete config; the exact solver still executes and verifies it."
    )
    lines.append("")
    lines.append("## 2. Protocol")
    lines.append("")
    lines.append(f"- Timeout: **{protocol.get('timeout_seconds', 60)} s** per run")
    lines.append(f"- Seeds: **{', '.join(map(str, protocol.get('seeds', [])))}**")
    lines.append(
        "- Configs: "
        + ", ".join(f"`{item['name']}`" for item in protocol.get("configs", []))
    )
    lines.append(
        "- Instances: "
        + ", ".join(f"`{item['name']}`" for item in protocol.get("instances", []))
    )
    lines.append("- Score: runner `totalEstimation`; higher is better.")
    lines.append(
        "- ITC: `IgnoreClassrooms=true`, matching the prior config portfolio "
        "pilot. The score is the solver-internal time/distribution estimate, "
        "not an official room-aware ITC score."
    )
    lines.append(
        "- Exact solver remains the executor/verifier; no learned model runs "
        "inside the solver in this experiment."
    )
    lines.append("")
    lines.append("## 3. Per-instance oracle vs fixed `itc4`")
    lines.append("")
    lines.append(
        "| Instance | n | `itc4` mean | Oracle mean | Oracle config | "
        "Oracle vs `itc4` | Paired 95% CI | Best single run |"
    )
    lines.append("|---|---:|---:|---:|---|---:|---:|---:|")
    for instance in summary.get("instances", []):
        item = per_instance.get(instance)
        if not item:
            continue
        n = sum(item.get("n", {}).values())
        ci = (
            f"[{fmt_pct(item.get('oracle_paired_ci_low_pct'))}, "
            f"{fmt_pct(item.get('oracle_paired_ci_high_pct'))}]"
        )
        lines.append(
            f"| `{instance}` | {n} | {fmt_score(item.get('itc4_mean'))} | "
            f"{fmt_score(item.get('oracle_mean'))} | "
            f"`{item.get('oracle_config')}` | "
            f"{fmt_pct(item.get('oracle_pct'))} | {ci} | "
            f"{fmt_pct(item.get('best_run_pct'))} |"
        )
    lines.append("")
    lines.append(
        "Note: the two `lums` rows are saturated at the seed score under "
        "`IgnoreClassrooms=true`; every config returns the same value, so they "
        "contribute no headroom and are not evidence of schedule quality."
    )
    lines.append("")
    lines.append(
        f"- Equal-weight instance oracle: **{fmt_pct(summary.get('instance_oracle_pct'))}**"
    )
    lines.append(
        f"- Production oracle: **{fmt_pct(summary.get('production_oracle_pct'))}**"
    )
    lines.append(f"- ITC oracle: **{fmt_pct(summary.get('itc_oracle_pct'))}**")
    lines.append(
        f"- Paired-seed oracle (diagnostic only; seeds are not selectable): "
        f"**{fmt_pct(summary.get('paired_seed_oracle_pct'))}**"
    )
    lines.append("")
    lines.append("## 4. Config means vs fixed `itc4`")
    lines.append("")
    lines.append("| Config | Instances | Mean vs `itc4` | Strict wins | Ties |")
    lines.append("|---|---:|---:|---:|---:|")
    for config in summary.get("configs", []):
        item = per_config.get(config, {})
        lines.append(
            f"| `{config}` | {item.get('instances', 0)} | "
            f"{fmt_pct(item.get('mean_pct_vs_itc4'))} | "
            f"{item.get('wins', 0)} | {item.get('ties', 0)} |"
        )
    lines.append("")
    lines.append(
        f"Best fixed config in this 5-seed sample: "
        f"**`{summary.get('best_fixed_config')}`** "
        f"({fmt_pct(summary.get('best_fixed_pct_vs_itc4'))} vs `itc4`); "
        f"leave-one-instance-out selector: "
        f"**{fmt_pct(summary.get('loo_mean_pct_vs_itc4'))}**."
    )
    rule = summary.get("domain_rule", {})
    if rule:
        lines.append(
            f"Simple domain rule: production `{rule.get('production_config')}` "
            f"({fmt_pct(rule.get('production_pct_vs_itc4'))}), ITC "
            f"`{rule.get('itc_config')}` "
            f"({fmt_pct(rule.get('itc_pct_vs_itc4'))}), mean "
            f"**{fmt_pct(rule.get('mean_pct_vs_itc4'))}**."
        )
    lines.append("")
    lines.append("## 5. Gate")
    lines.append("")
    lines.append(f"**Decision: `{gate.get('decision', 'unknown')}`**")
    lines.append("")
    lines.append(gate.get("reason", "No gate reason recorded."))
    lines.append("")
    lines.append(
        "The pre-registered gate was: `<3%` stop; `3–10%` train a selector; "
        "`>10%` +10% is theoretically possible. The gate uses the equal-weight "
        "per-instance oracle mean, not the best single run."
    )
    lines.append("")
    lines.append("## 6. Interpretation")
    lines.append("")
    lines.append(
        "The oracle is an upper bound over the measured config set. It is not "
        "a deployable policy, and the best single run is not a selector: a "
        "learner cannot choose a lucky seed."
    )
    lines.append("")
    lines.append(
        "If the gate is `stop`, do not train a config-level Jev/JEPA on this "
        "data. Keep `itc4` as the deployable configuration; it already gives "
        "+11.4% mean over plain GA. The next requirement is a stronger "
        "config/action library or more diverse institutions, not another "
        "ranker over the same five configs."
    )
    if summary.get("best_fixed_config") not in (None, "itc4"):
        lines.append("")
        lines.append(
            f"The apparent best fixed config (`{summary.get('best_fixed_config')}`) "
            "is not a deployment recommendation: its production advantage is a "
            "5-seed point estimate whose paired CI includes zero, and the "
            "larger 71-run `itc4` sample remains the stronger evidence. Do not "
            "switch the default on this experiment alone."
        )
    lines.append("")
    lines.append("## 7. Caveats")
    lines.append("")
    lines.append(
        "- One production institution; four ITC instances. This is not a "
        "broad multi-institution transfer test."
    )
    lines.append(
        "- ITC scores exclude rooms (`IgnoreClassrooms=true`). The command is "
        "the same as the earlier portfolio pilot; an official room-aware score "
        "would require post-hoc room repair and scoring."
    )
    lines.append(
        "- 60 s only. A 600 s run was not done because the 60 s gate did not "
        "show a capturable margin."
    )
    lines.append(
        "- Five seeds per cell. Production run variance is large; the 5-seed "
        "point estimates do not replace the larger 71-run `itc4` production "
        "sample. Do not switch the production default on this sample alone."
    )
    lines.append(
        "- The oracle uses the same measured actions/configs; it cannot reveal "
        "a better config that was never run."
    )
    lines.append("")

    out_path = os.path.join(args.root, args.out)
    os.makedirs(os.path.dirname(os.path.abspath(out_path)), exist_ok=True)
    with open(out_path, "w", encoding="utf-8") as handle:
        handle.write("\n".join(lines))
    print(f"wrote {out_path}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
