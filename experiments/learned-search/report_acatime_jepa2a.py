#!/usr/bin/env python3
"""Phase 2A step 2 report: AcaTime OP:13 with the hybrid (structural + latent) JEPA pool.

    python3 experiments/learned-search/report_acatime_jepa2a.py

AcaTime score: higher is better. Values come from the runner's STATS line of each run;
telemetry from the JEPA-RUIN13 line. Arms differ only in ExtraItcOperators (4 = no OP:13,
5 = OP:13) and AcaTimeJepaRuinEnabled.
"""
import os
import re
import sys

REPO = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
ROOT = os.path.join(REPO, "experiments", "learned-search", "data", "jepa2a-20261207")
SNAPSHOTS = [("A", "s3"), ("B", "full")]
ARMS = ["itc4", "rand_op13", "jepa_hybrid_op13"]
SEEDS = [1, 2, 3, 4, 5]


def grab(txt, key):
    m = re.search(rf"(?:^|\s){key}=([-\d.]+)", txt)
    return float(m.group(1)) if m else None


def main():
    rows = []
    for label, snap in SNAPSHOTS:
        for arm in ARMS:
            for seed in SEEDS:
                d = os.path.join(ROOT, f"acatime_{snap}__{arm}__s{seed}")
                log_path = os.path.join(d, "stdout.log")
                if not os.path.exists(log_path):
                    rows.append({"snap": label, "arm": arm, "seed": seed, "missing": True})
                    continue
                log = open(log_path, encoding="utf-8", errors="replace").read()
                st = re.findall(r"STATS algo=genetic best=(-?\d+)", log)
                jp = re.search(r"JEPA-RUIN13: (.*)", log)
                jp_txt = jp.group(1) if jp else ""
                rows.append({
                    "snap": label, "arm": arm, "seed": seed,
                    "best": int(st[-1]) if st else None,
                    "failed": "RUN FAILED" in log,
                    "pairs": grab(jp_txt, "pairs"), "scored": grab(jp_txt, "scored"),
                    "skipped": grab(jp_txt, "skipped"), "exec": grab(jp_txt, "exec"),
                    "updates": grab(jp_txt, "updates"), "reinsert": grab(jp_txt, "reinsertOk"),
                    "accept": grab(jp_txt, "accept"), "strict": grab(jp_txt, "strict"),
                    "pfeas": grab(jp_txt, "avgPFeas"), "ms": grab(jp_txt, "ms"),
                    "pickedStruct": grab(jp_txt, "pickedStruct"), "pickedJepa": grab(jp_txt, "pickedJepa"),
                    "useful": grab(jp_txt, "usefulWins"), "closed": grab(jp_txt, "closedWin"),
                    "ema": grab(jp_txt, "emaUseful"), "interval": grab(jp_txt, "interval"),
                })

    def fmt(v):
        return "—" if v is None else str(v)

    print("| snapshot | arm | s1 | s2 | s3 | s4 | s5 | mean | vs itc4 | wins/5 |")
    print("|---|---|---|---|---|---|---|---|---|---|")
    for label, _ in SNAPSHOTS:
        base = {r["seed"]: r["best"] for r in rows
                if r["snap"] == label and r["arm"] == "itc4" and r.get("best")}
        base_mean = sum(base.values()) / len(base) if base else None
        for arm in ARMS:
            sel = [r for r in rows if r["snap"] == label and r["arm"] == arm and r.get("best")]
            per = {r["seed"]: r["best"] for r in sel}
            cells = [fmt(per.get(s)) for s in SEEDS]
            mean = sum(per.values()) / len(per) if per else None
            delta = f"{mean - base_mean:+.0f}" if mean is not None and base_mean is not None else "—"
            wins = sum(1 for s, v in per.items() if s in base and v > base[s])
            print(f"| {label} | {arm} | " + " | ".join(cells) +
                  f" | {fmt(round(mean) if mean else None)} | {delta} | {wins}/{len(per)} |")

    print()
    print("| snapshot | arm | pairs | scored | skipped | exec | updates | reinsertOk | accept | strict | avgPFeas | model ms | pickedStruct | pickedJepa |")
    print("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|")
    for label, _ in SNAPSHOTS:
        for arm in ARMS:
            sel = [r for r in rows if r["snap"] == label and r["arm"] == arm and not r.get("missing")]
            if not sel:
                continue

            def avg(key):
                vals = [r[key] for r in sel if r.get(key) is not None]
                return sum(vals) / len(vals) if vals else None

            def f(v, nd=0):
                return "—" if v is None else f"{v:.{nd}f}"

            print(f"| {label} | {arm} | {f(avg('pairs'))} | {f(avg('scored'))} | {f(avg('skipped'))} | "
                  f"{f(avg('exec'))} | {f(avg('updates'))} | {f(avg('reinsert'))} | {f(avg('accept'))} | "
                  f"{f(avg('strict'))} | {f(avg('pfeas'), 3)} | {f(avg('ms'))} | "
                  f"{f(avg('pickedStruct'))} | {f(avg('pickedJepa'))} |")

    failed = [r for r in rows if r.get("failed")]
    if failed:
        print()
        print("!! RUN FAILED:")
        for r in failed:
            print(f"   {r['snap']} {r['arm']} s{r['seed']}")


if __name__ == "__main__":
    main()
