#!/usr/bin/env python3
"""Phase 1A report: 3 arms x N seeds per instance, direct score.py + JEPA-RUIN telemetry.

    python3 experiments/learned-search/report_jepa1a.py [--root DIR] [--markdown]

Each run lives in <root>/<instance>__<arm>__s<seed>/. Scores come from
experiments/learned-search/direct_score.py (exact slot.room, no post.py), telemetry from the
run's stdout.log (ITC-RUIN / JEPA-RUIN / FINISH-DIAG-ITC lines).
"""
import argparse
import json
import os
import re
import subprocess
import sys

REPO = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
DEFAULT_ROOT = os.path.join(REPO, "experiments", "learned-search", "data", "jepa1a-20261207")
INSTANCES = ["lums-fal17", "lums-spr18", "tg-fal17", "tg-spr18"]
ARMS = ["base", "rand_ruin", "jepa_ruin"]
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


def grab(log_text, key):
    m = re.search(rf"{key}=([-\d.]+)", log_text)
    return float(m.group(1)) if m else None


def grab_pair(log_text, key):
    m = re.search(rf"{key}=(\d+)/(\d+)", log_text)
    return (int(m.group(1)), int(m.group(2))) if m else (None, None)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--root", default=DEFAULT_ROOT)
    ap.add_argument("--markdown", action="store_true")
    args = ap.parse_args()

    rows = []
    for inst in INSTANCES:
        for arm in ARMS:
            for seed in SEEDS:
                tag = f"{inst}__{arm}__s{seed}"
                run_dir = os.path.join(args.root, tag)
                log_path = os.path.join(run_dir, "stdout.log")
                if not os.path.isdir(run_dir) or not os.path.exists(log_path):
                    rows.append({"inst": inst, "arm": arm, "seed": seed, "missing": True})
                    continue
                log = open(log_path, encoding="utf-8", errors="replace").read()
                try:
                    sc = direct_score(inst, run_dir, f"/tmp/jepa1a-{tag}.json")
                except subprocess.CalledProcessError:
                    rows.append({"inst": inst, "arm": arm, "seed": seed, "missing": True})
                    continue
                jp = re.search(r"JEPA-RUIN: (.*)", log)
                jp_txt = jp.group(1) if jp else ""
                rk = re.search(r"ITC-RUIN: (.*)", log)
                rk_txt = rk.group(1) if rk else ""
                re_ok, re_tried = grab_pair(rk_txt, "reinsertOk")
                rows.append({
                    "inst": inst, "arm": arm, "seed": seed,
                    "direct": sc["directTotal"], "exact": sc["exact"],
                    "feasible": sc["feasible"], "hard": sc["hardViolations"],
                    "conf": sc.get("roomConflicts"),
                    "ruin_calls": grab(rk_txt, "ruinCalls"),
                    "ruin_accept": grab(rk_txt, "accept"),
                    "reinsert_ok": re_ok, "reinsert_tried": re_tried,
                    "jepa_pairs": grab(jp_txt, "pairs"), "jepa_batches": grab(jp_txt, "batches"),
                    "jepa_scored": grab(jp_txt, "scored"), "jepa_skipped": grab(jp_txt, "skipped"),
                    "jepa_exec": grab(jp_txt, "exec"), "jepa_updates": grab(jp_txt, "updates"),
                    "jepa_reinsert": grab(jp_txt, "reinsertOk"), "jepa_accept": grab(jp_txt, "accept"),
                    "jepa_strict": grab(jp_txt, "strict"), "jepa_pfeas": grab(jp_txt, "avgPFeas"),
                    "jepa_ms": grab(jp_txt, "ms"),
                })

    # ---- markdown ----
    def fmt(v, nd=0):
        if v is None:
            return "—"
        return f"{v:.{nd}f}" if isinstance(v, float) else str(v)

    print("| instance | arm | s1 | s2 | s3 | s4 | s5 | mean | wins | exact | feas |")
    print("|---|---|---|---|---|---|---|---|---|---|---|")
    for inst in INSTANCES:
        best_by_seed = {}
        for arm in ARMS:
            vals = {}
            for r in rows:
                if r["inst"] == inst and r["arm"] == arm and not r.get("missing"):
                    vals[r["seed"]] = r["direct"]
            for s, v in vals.items():
                cur = best_by_seed.get(s)
                if cur is None or v < cur:
                    best_by_seed[s] = v
        for arm in ARMS:
            sel = [r for r in rows if r["inst"] == inst and r["arm"] == arm and not r.get("missing")]
            per_seed = {r["seed"]: r["direct"] for r in sel}
            cells = [fmt(per_seed.get(s)) for s in SEEDS]
            mean = sum(per_seed.values()) / len(per_seed) if per_seed else None
            wins = sum(1 for s, v in per_seed.items() if best_by_seed.get(s) == v)
            exact = all(r["exact"] for r in sel) if sel else False
            feas = all(r["feasible"] for r in sel) if sel else False
            print(f"| {inst} | {arm} | " + " | ".join(cells) +
                  f" | {fmt(mean, 1)} | {wins}/{len(per_seed)} | {exact} | {feas} |")

    print()
    print("| instance | arm | ruin calls | ruin accept | reinsertOk | JEPA exec | scored | skipped | avgPFeas | updates | ms |")
    print("|---|---|---|---|---|---|---|---|---|---|---|")
    for inst in INSTANCES:
        for arm in ARMS:
            sel = [r for r in rows if r["inst"] == inst and r["arm"] == arm and not r.get("missing")]
            if not sel:
                continue

            def tot(key):
                vals = [r.get(key) for r in sel if r.get(key) is not None]
                return sum(vals) if vals else None

            calls = tot("ruin_calls")
            acc = tot("ruin_accept")
            rok = tot("reinsert_ok")
            rtried = tot("reinsert_tried")
            exec_ = tot("jepa_exec")
            scored = tot("jepa_scored")
            skipped = tot("jepa_skipped")
            pf = [r["jepa_pfeas"] for r in sel if r.get("jepa_pfeas") is not None]
            upd = tot("jepa_updates")
            ms = [r["jepa_ms"] for r in sel if r.get("jepa_ms") is not None]
            acc_pct = f"{100.0 * acc / calls:.1f}%" if calls and acc is not None else "—"
            rok_pct = f"{100.0 * rok / rtried:.1f}%" if rtried and rok is not None else "—"
            denom = (exec_ or 0) + (skipped or 0)
            sk_pct = f"{100.0 * (skipped or 0) / denom:.1f}%" if denom else "—"
            pf_mean = f"{sum(pf) / len(pf):.3f}" if pf else "—"
            ms_mean = f"{sum(ms) / len(ms) / 1000.0:.1f} s" if ms else "—"
            print(f"| {inst} | {arm} | {fmt(calls)} | {fmt(acc)} ({acc_pct}) | {rok_pct} | "
                  f"{fmt(exec_)} | {fmt(scored)} | {fmt(skipped)} ({sk_pct}) | {pf_mean} | "
                  f"{fmt(upd)} | {ms_mean} |")

    bad = [r for r in rows if not r.get("missing") and (not r["exact"] or not r["feasible"])]
    if bad:
        print()
        print("!! not exact / not feasible:")
        for r in bad:
            print(f"   {r['inst']} {r['arm']} s{r['seed']}: exact={r['exact']} feas={r['feasible']} "
                  f"hard={r['hard']} direct={r['direct']}")


if __name__ == "__main__":
    main()
