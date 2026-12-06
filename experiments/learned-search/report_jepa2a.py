#!/usr/bin/env python3
"""Phase 2A report: base / rand_ruin (1A), throttle (1B) and the faster throttle + Mode-3 gate (2A).

    python3 experiments/learned-search/report_jepa2a.py

Scores from experiments/learned-search/direct_score.py (exact slot.room, no post.py),
telemetry from each run's stdout.log (ITC-RUIN / JEPA-RUIN / FINISH-DIAG-ITC).
"""
import json
import os
import re
import subprocess
import sys

REPO = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
ROOT_1A = os.path.join(REPO, "experiments", "learned-search", "data", "jepa1a-20261207")
ROOT_1B = os.path.join(REPO, "experiments", "learned-search", "data", "jepa1b-20261207")
ROOT_2A = os.path.join(REPO, "experiments", "learned-search", "data", "jepa2a-20261207")
INSTANCES = ["lums-fal17", "lums-spr18", "tg-fal17", "tg-spr18"]
# (label, arm, root)
# (label, dir prefix, root). The gate prefix reproduces the base arm on the current binary
# (3 paired seeds on tg) so a regression shows up as base_1B vs base.
ARMS = [
    ("base", "{inst}__base", ROOT_1A),
    ("rand_ruin", "{inst}__rand_ruin", ROOT_1A),
    ("jepa_1A", "{inst}__jepa_ruin", ROOT_1A),
    ("throttle_1B", "{inst}__jepa_ruin_throttle", ROOT_1B),
    ("throttle_2A", "{inst}__jepa_throttle2", ROOT_2A),
    ("base_2A_gate", "gate__{inst}__base", ROOT_2A),
]
SEEDS = [1, 2, 3, 4, 5]


def direct_score(inst, run_dir, out_path):
    xml = os.path.join(REPO, "itc2019-benchmark", "data", f"{inst}_reduced.xml")
    meta = os.path.join(REPO, "itc2019-benchmark", "out", inst, "meta.json")
    script = os.path.join(REPO, "experiments", "learned-search", "direct_score.py")
    cmd = [sys.executable, script, "--instance", xml, "--meta", meta,
           "--run", run_dir, "--out", out_path, "--quiet"]
    subprocess.run(cmd, check=True, stdout=subprocess.DEVNULL)
    with open(out_path) as f:
        return json.load(f)


def grab(txt, key):
    m = re.search(rf"(?:^|\s){key}=([-\d.]+)", txt)
    return float(m.group(1)) if m else None


def grab_pair(txt, key):
    m = re.search(rf"(?:^|\s){key}=(\d+)/(\d+)", txt)
    return (int(m.group(1)), int(m.group(2))) if m else (None, None)


def main():
    rows = []
    for inst in INSTANCES:
        for label, arm, root in ARMS:
            for seed in SEEDS:
                tag = arm.format(inst=inst) + f"__s{seed}"
                run_dir = os.path.join(root, tag)
                log_path = os.path.join(run_dir, "stdout.log")
                if not os.path.isdir(run_dir) or not os.path.exists(log_path):
                    rows.append({"inst": inst, "arm": label, "seed": seed, "missing": True})
                    continue
                log = open(log_path, encoding="utf-8", errors="replace").read()
                try:
                    sc = direct_score(inst, run_dir, f"/tmp/jepa2a-{tag}.json")
                except subprocess.CalledProcessError:
                    rows.append({"inst": inst, "arm": label, "seed": seed, "missing": True})
                    continue
                jp = re.search(r"JEPA-RUIN: (.*)", log)
                jp_txt = jp.group(1) if jp else ""
                rk = re.search(r"ITC-RUIN: (.*)", log)
                rk_txt = rk.group(1) if rk else ""
                re_ok, re_tried = grab_pair(rk_txt, "reinsertOk")
                rows.append({
                    "inst": inst, "arm": label, "seed": seed,
                    "direct": sc["directTotal"], "exact": sc["exact"],
                    "feasible": sc["feasible"], "hard": sc["hardViolations"],
                    "conf": sc.get("roomConflicts"),
                    "ruin_calls": grab(rk_txt, "ruinCalls"),
                    "ruin_accept": grab(rk_txt, "accept"),
                    "reinsert_ok": re_ok, "reinsert_tried": re_tried,
                    "jepa_pairs": grab(jp_txt, "pairs"), "jepa_scored": grab(jp_txt, "scored"),
                    "jepa_skipped": grab(jp_txt, "skipped"), "jepa_exec": grab(jp_txt, "exec"),
                    "jepa_updates": grab(jp_txt, "updates"), "jepa_accept": grab(jp_txt, "accept"),
                    "jepa_strict": grab(jp_txt, "strict"), "jepa_pfeas": grab(jp_txt, "avgPFeas"),
                    "jepa_ms": grab(jp_txt, "ms"),
                    "usefulWins": grab(jp_txt, "usefulWins"), "closedWin": grab(jp_txt, "closedWin"),
                    "emaUseful": grab(jp_txt, "emaUseful"), "interval": grab(jp_txt, "interval"),
                    "throttled": grab(jp_txt, "throttled"),
                })

    def fmt(v, nd=0):
        if v is None:
            return "—"
        return f"{v:.{nd}f}" if isinstance(v, float) else str(v)

    label_order = [a[0] for a in ARMS]
    # Gate arm exists only for the tg instances (lums was not part of the regression gate).
    label_order = [l for l in label_order if l != "base_2A_gate"] + ["base_2A_gate"]
    print("| instance | arm | s1 | s2 | s3 | s4 | s5 | mean | vs base | wins/5 | exact | feas |")
    print("|---|---|---|---|---|---|---|---|---|---|---|---|")
    for inst in INSTANCES:
        base_by_seed = {r["seed"]: r["direct"] for r in rows
                        if r["inst"] == inst and r["arm"] == "base" and not r.get("missing")}
        for arm in label_order:
            sel = [r for r in rows if r["inst"] == inst and r["arm"] == arm and not r.get("missing")]
            if not sel:
                continue
            per_seed = {r["seed"]: r["direct"] for r in sel}
            cells = [fmt(per_seed.get(s)) for s in SEEDS]
            mean = sum(per_seed.values()) / len(per_seed) if per_seed else None
            base_mean = sum(base_by_seed.values()) / len(base_by_seed) if base_by_seed else None
            delta = f"{mean - base_mean:+.1f}" if mean is not None and base_mean is not None else "—"
            wins = sum(1 for s, v in per_seed.items()
                       if s in base_by_seed and v < base_by_seed[s])
            exact = all(r["exact"] for r in sel) if sel else False
            feas = all(r["feasible"] for r in sel) if sel else False
            print(f"| {inst} | {arm} | " + " | ".join(cells) +
                  f" | {fmt(mean, 1)} | {delta} | {wins}/{len(per_seed)} | {exact} | {feas} |")

    print()
    print("| instance | arm | ruin exec (mean) | throttled | interval | usefulWins | closedWin | emaUseful | ms/run |")
    print("|---|---|---|---|---|---|---|---|---|")
    for inst in INSTANCES:
        for arm in label_order:
            sel = [r for r in rows if r["inst"] == inst and r["arm"] == arm and not r.get("missing")]
            if not sel:
                continue

            def avg(key):
                vals = [r[key] for r in sel if r.get(key) is not None]
                return sum(vals) / len(vals) if vals else None

            def f1(v):
                return "—" if v is None else f"{v:.1f}"

            print(f"| {inst} | {arm} | {f1(avg('jepa_exec'))} | {f1(avg('throttled'))} | "
                  f"{f1(avg('interval'))} | {f1(avg('usefulWins'))}/{f1(avg('closedWin'))} | "
                  f"{f1(avg('closedWin'))} | {f1(avg('emaUseful'))} | {f1(avg('jepa_ms'))} |")

    bad = [r for r in rows if not r.get("missing") and (not r["exact"] or not r["feasible"])]
    print()
    print("all exact & feasible" if not bad else "!! not exact / not feasible:")
    for r in bad:
        print(f"   {r['inst']} {r['arm']} s{r['seed']}: exact={r['exact']} feas={r['feasible']} "
              f"hard={r['hard']} conf={r['conf']} direct={r['direct']}")


if __name__ == "__main__":
    main()
