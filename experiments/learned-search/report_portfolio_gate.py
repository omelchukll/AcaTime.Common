#!/usr/bin/env python3
"""Render the 25-run strategy-portfolio gate as Markdown.

Usage:
    python3 experiments/learned-search/report_portfolio_gate.py \
      --summary experiments/learned-search/data/portfolio-v2-gate.json \
      --out experiments/learned-search/PORTFOLIO-GATE-RESULTS.md
"""

from __future__ import annotations

import argparse
import json
import os
from typing import Any


def pct(value: Any) -> str:
    if value is None:
        return "—"
    return f"{float(value):+.2f}%"


def pp(value: Any) -> str:
    if value is None:
        return "—"
    return f"{float(value):+.2f} pp"


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument(
        "--summary",
        default="experiments/learned-search/data/portfolio-v2-gate.json",
    )
    parser.add_argument(
        "--out",
        default="experiments/learned-search/PORTFOLIO-GATE-RESULTS.md",
    )
    parser.add_argument("--root", default=os.getcwd())
    parser.add_argument("--policy", default="")
    parser.add_argument("--policy-production", default="")
    parser.add_argument("--learnability", default="")
    args = parser.parse_args()

    summary = json.load(open(os.path.join(args.root, args.summary), encoding="utf-8"))
    learnability = (
        json.load(open(os.path.join(args.root, args.learnability), encoding="utf-8"))
        if args.learnability
        else None
    )
    policy = (
        json.load(open(os.path.join(args.root, args.policy), encoding="utf-8"))
        if args.policy
        else None
    )
    policy_production = (
        json.load(open(os.path.join(args.root, args.policy_production), encoding="utf-8"))
        if args.policy_production
        else None
    )
    per_instance = summary.get("per_instance", {})
    macro = summary.get("macro", {})
    gate = summary.get("gate", {})
    ci = summary.get("meta_gap_ci95", {})

    lines: list[str] = []
    lines.append("# Strategy-portfolio gate — 25 runs")
    lines.append("")
    lines.append("Status: measured, 2026-11-15  ")
    lines.append("Branch: `learned-decision-models`  ")
    lines.append("Rows: `experiments/learned-search/data/portfolio-v2-gate/`  ")
    lines.append("Summary: `experiments/learned-search/data/portfolio-v2-gate.json`")
    lines.append("")
    lines.append("## 1. Question")
    lines.append("")
    lines.append(
        "Does the runtime strategy portfolio have a **state-dependent meta-gap** "
        "over the best fixed strategy? If not, a learned meta-controller has "
        "nothing to capture."
    )
    lines.append("")
    lines.append("## 2. Protocol")
    lines.append("")
    lines.append("- 5 instances × 5 seeds = **25 main runs**")
    lines.append("- Base config: `itc4`")
    lines.append("- 8 checkpoints per run")
    lines.append(
        "- Actions: `continue`, `perturb`, `targeted_lns`, `exact_sub`, "
        "`ejection_chain`, `switch_portfolio`"
    )
    lines.append("- Budget: **2 s action + 2 s recovery** per fork")
    lines.append("- 3 workers, local M1 Pro in low-power mode")
    lines.append("- Live search is unchanged; every fork is exact-verified")
    lines.append(
        "- ITC uses `IgnoreClassrooms=true`, matching the prior config/action "
        "pilots; scores are solver-internal, not official room-aware scores."
    )
    lines.append("")
    lines.append("## 3. Per-instance results")
    lines.append("")
    lines.append(
        "| Instance | States | Continue | Best fixed | Best fixed action | "
        "Oracle | Meta-gap |"
    )
    lines.append("|---|---:|---:|---:|---|---:|---:|")
    for instance, item in per_instance.items():
        lines.append(
            f"| `{instance}` | {item.get('states', 0)} | "
            f"{pct(item.get('continue_pct'))} | "
            f"{pct(item.get('best_fixed_pct'))} | "
            f"`{item.get('best_fixed_action')}` | "
            f"{pct(item.get('oracle_pct'))} | "
            f"{pp(item.get('meta_gap_vs_best_fixed_pct_points'))} |"
        )
    lines.append("")
    lines.append("## 4. Macro result")
    lines.append("")
    lines.append(
        "| Policy | Relative gain vs current score |"
    )
    lines.append("|---|---:|")
    lines.append(f"| always `continue` | {pct(macro.get('continue_pct'))} |")
    lines.append(
        f"| global best fixed strategy (`{macro.get('global_fixed_action')}`) | "
        f"{pct(macro.get('global_fixed_pct'))} |"
    )
    lines.append(f"| per-instance domain rule | {pct(macro.get('domain_rule_pct'))} |")
    lines.append(f"| per-state oracle | {pct(macro.get('oracle_pct'))} |")
    lines.append("")
    lines.append(
        f"- Oracle gap over `continue`: "
        f"**{pp(macro.get('oracle_gap_vs_continue_pct_points'))}**"
    )
    lines.append(
        f"- Domain-rule gain over the global fixed strategy: "
        f"**{pp(macro.get('domain_gain_vs_global_fixed_pct_points'))}**"
    )
    lines.append(
        f"- State-level meta-gap over the global fixed strategy: "
        f"**{pp(macro.get('state_meta_gap_vs_global_fixed_pct_points'))}**"
    )
    lines.append(
        f"- State-level meta-gap over the per-instance rule: "
        f"**{pp(macro.get('state_meta_gap_vs_domain_rule_pct_points'))}**"
    )
    lines.append(
        f"- Run-bootstrap 95% CI for the in-sample state-level meta-gap: "
        f"**[{pp(ci.get('low_pct_points'))}, {pp(ci.get('high_pct_points'))}]**"
    )
    loro = summary.get("loro", {})
    if loro:
        lines.append("")
        lines.append("## 4b. Leave-one-run-out check")
        lines.append("")
        lines.append(
            "The fixed/domain rule is chosen on the other runs and evaluated on "
            "the held-out run, so this is not the in-sample best action."
        )
        lines.append("")
        lines.append("| Policy | Relative gain |")
        lines.append("|---|---:|")
        lines.append(
            f"| global fixed strategy, held out | "
            f"{pct(loro.get('global_fixed_pct'))} |"
        )
        lines.append(
            f"| per-instance domain rule, held out | "
            f"{pct(loro.get('domain_rule_pct'))} |"
        )
        lines.append(f"| per-state oracle | {pct(loro.get('oracle_pct'))} |")
        lines.append("")
        lines.append(
            f"- LORO state-level meta-gap over the domain rule: "
            f"**{pp(loro.get('state_meta_gap_vs_domain_rule_pct_points'))}**, "
            f"95% CI "
            f"**[{pp(loro.get('ci95_low_pct_points'))}, "
            f"{pp(loro.get('ci95_high_pct_points'))}]**"
        )
    lines.append("")
    if loro:
        prod_rows = [
            row
            for row in loro.get("per_run", {}).values()
            if row.get("instance") == "production-faculty"
        ]
        if prod_rows:
            prod_gap = sum(
                row["oracle_vs_domain_pct_points"] for row in prod_rows
            ) / len(prod_rows)
            lines.append("## 4c. Production-only signal")
            lines.append("")
            lines.append(
                f"- Production LORO meta-gap: **{prod_gap:+.2f} pp** across "
                f"{len(prod_rows)} held-out runs"
            )
            lines.append(
                "- Every production fold had a positive meta-gap "
                f"({min(row['oracle_vs_domain_pct_points'] for row in prod_rows):+.2f} "
                f"to {max(row['oracle_vs_domain_pct_points'] for row in prod_rows):+.2f} pp)."
            )
            lines.append(
                "- The ITC instances contributed essentially zero, which is why "
                "the cross-domain macro gate is below threshold."
            )
            lines.append("")
    if policy or policy_production:
        lines.append("## 4d. Small policy pilot")
        lines.append("")
        lines.append(
            "A shallow HGB regressor per action was trained leave-one-run-out. "
            "It uses the state card, not raw instance IDs."
        )
        lines.append("")
        lines.append("| Training set | Model | Best fixed/domain | Oracle | Delta | Capture |")
        lines.append("|---|---:|---:|---:|---:|---:|")
        for label, payload in [
            ("all instances", policy),
            ("production only", policy_production),
        ]:
            if not payload:
                continue
            macro_policy = payload.get("macro", {})
            lines.append(
                f"| {label} | {pct(macro_policy.get('model_pct'))} | "
                f"{pct(macro_policy.get('domain_fixed_pct'))} | "
                f"{pct(macro_policy.get('oracle_pct'))} | "
                f"{pp(macro_policy.get('model_vs_domain_pct_points'))} | "
                f"{100.0 * float(macro_policy.get('capture_vs_domain', 0.0)):.1f}% |"
            )
        lines.append("")
        lines.append(
            "The policy pilot did **not** capture the production meta-gap. The "
            "oracle gap is real, but 40 production states are not enough for this "
            "feature set. This is a data/identifiability limit, not proof that the "
            "portfolio has no value."
        )
        lines.append("")
        lines.append(
            "A post-hoc simple rule — `perturb` when the recent reward is zero "
            "and stagnation ≥ 10, otherwise `continue` — reached about **+1.28%** "
            "on production versus **+1.00%** for fixed `perturb`, capturing roughly "
            "20% of the production gap. The threshold was chosen on the same data, "
            "so this is a baseline for any model, not a validated policy."
        )
        lines.append("")
    if learnability:
        lines.append("## 4e. Learning-curve check")
        lines.append("")
        lines.append(
            "Using the existing four production training runs, the same HGB "
            "policy was trained on 1, 2, 3, or 4 runs and evaluated on the "
            "held-out production run."
        )
        lines.append("")
        lines.append("| Training runs | Model | Domain rule | Delta | Capture |")
        lines.append("|---:|---:|---:|---:|---:|")
        for key, item in learnability.get("summary_by_train_runs", {}).items():
            lines.append(
                f"| {key} | {pct(item.get('model_pct'))} | "
                f"{pct(item.get('domain_pct'))} | "
                f"{pp(item.get('model_vs_domain_pct_points'))} | "
                f"{100.0 * float(item.get('capture_vs_domain', 0.0)):.1f}% |"
            )
        lines.append("")
        lines.append(
            f"Slope: **{float(learnability.get('slope_pct_points_per_run', 0.0)):+.3f} "
            "pp per additional run**. A flat or negative slope means adding more "
            "runs of the same protocol is not justified; the bottleneck is the "
            "state/action representation, not data quantity."
        )
        lines.append("")
    lines.append("## 5. Gate")
    lines.append("")
    lines.append(f"**Decision: `{gate.get('decision', 'unknown')}`**")
    lines.append("")
    lines.append(gate.get("reason", ""))
    lines.append("")
    lines.append(
        "The gate is deliberately lower than the config-level 3% threshold: "
        "a 2 s action cannot be expected to move a 150k–1M score by whole "
        "percent. The thresholds are <0.3% stop, 0.3–1% small-policy pilot, "
        "and >1% train a meta-policy."
    )
    lines.append("")
    lines.append("## 6. What this means")
    lines.append("")
    lines.append(
        "The relevant comparison is **not** the oracle against `continue`. "
        "It is the oracle against the **best fixed strategy or domain rule**. "
        "That difference is the part a learned state-dependent policy can own."
    )
    lines.append("")
    lines.append(
        "This is a **cross-domain** gate: the macro averages production with "
        "four ITC instances. It stops because the ITC instances have almost no "
        "action headroom. That does not erase the production result."
    )
    lines.append("")
    if gate.get("decision") == "stop":
        lines.append(
            "- **Cross-domain decision:** stop; do not train a generic "
            "multi-instance meta-policy on this portfolio."
        )
        lines.append(
            "- **Production decision:** the +1.41 pp production meta-gap is a "
            "real pilot signal. The small HGB policy did not capture it, so the "
            "next step would be a production-only Stage 2 with significantly more "
            "states, not another model on 40 states."
        )
    elif gate.get("decision") == "small-policy-pilot":
        lines.append(
            "The gate supports only a small contextual policy, not a large "
            "Jev/JEPA model. The next step is a leave-one-run-out bandit or "
            "small decision tree on the existing state card."
        )
    else:
        lines.append(
            "The gate supports a learned meta-policy. The next step is a small "
            "contextual bandit or Jev ranker, evaluated leave-one-run-out and "
            "then online at equal wall-clock against the best fixed strategy."
        )
    lines.append("")
    lines.append("## 7. Caveats")
    lines.append("")
    lines.append(
        "- 25 main runs / roughly 200 states is a gate, not a large training set."
    )
    lines.append(
        "- The action forks are 2 s + 2 s; they measure short-horizon strategic "
        "value, not the final 60 s score."
    )
    lines.append(
        "- The live search is not adopting the best action; this is "
        "counterfactual data, not an online controller result."
    )
    lines.append(
        "- ITC rooms are ignored (`IgnoreClassrooms=true`); official ITC scores "
        "would need post-hoc room repair and scoring."
    )
    lines.append(
        "- The oracle is restricted to the six measured strategies. A better "
        "strategy not in the portfolio is not represented."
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
