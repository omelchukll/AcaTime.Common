#!/usr/bin/env python3
"""Sprint 2B report: 4 arms x 6 datasets, one unified meta-solver config.

    python3 experiments/learned-search/report_jepa2b.py [--seeds 1 2 3]

ITC datasets are scored through experiments/learned-search/direct_score.py (exact slot.room,
no post.py); the two AcaTime snapshots through the runner's own STATS score (higher = better).
META-JEPA telemetry comes from the FINISH-DIAG line and shows how the same controller
redistributed its five arms on each dataset.
"""
import argparse
import json
import os
import re
import subprocess
import sys

REPO = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
ROOT = os.path.join(REPO, "experiments", "learned-search", "data", "jepa2b-20261207")
ARMS = ["ga_plain", "ga_all_fixed", "ga_ucb_bandit", "ga_jev_jepa_meta"]
DATASETS = [
    ("tg-fal17", "itc"),
    ("tg-spr18", "itc"),
    ("lums-fal17", "itc"),
    ("lums-spr18", "itc"),
    ("acatime_a", "acatime"),
    ("acatime_b", "acatime"),
]
ITC_IDS = {"tg-fal17": "tg-fal17", "tg-spr18": "tg-spr18",
           "lums-fal17": "lums-fal17", "lums-spr18": "lums-spr18"}
# Найкращий ручний per-instance конфіг із 2A (довідкова колонка), mean по 5 сідах.
BEST_MANUAL_2A = {
    "tg-fal17": (6603.8, "jepa throttle, tg-профіль"),
    "tg-spr18": (20508.4, "jepa throttle, tg-профіль"),
    "lums-fal17": (1249.6, "jepa throttle, lums-профіль"),
    "lums-spr18": (548.4, "jepa throttle, lums-профіль"),
    "acatime_a": (1698130, "jepa_hybrid_op13"),
    "acatime_b": (229172, "rand_op13"),
}


def direct_score(inst, run_dir, out_path):
    xml = os.path.join(REPO, "itc2019-benchmark", "data", f"{ITC_IDS[inst]}_reduced.xml")
    meta = os.path.join(REPO, "itc2019-benchmark", "out", ITC_IDS[inst], "meta.json")
    script = os.path.join(REPO, "experiments", "learned-search", "direct_score.py")
    cmd = [sys.executable, script, "--instance", xml, "--meta", meta,
           "--run", run_dir, "--out", out_path, "--quiet"]
    subprocess.run(cmd, check=True, stdout=subprocess.DEVNULL)
    with open(out_path) as f:
        return json.load(f)


def grab(txt, key):
    m = re.search(rf"(?:^|\s){key}=([-\d.]+)", txt)
    return float(m.group(1)) if m else None


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--seeds", nargs="+", type=int, default=[1, 2, 3])
    args = ap.parse_args()
    seeds = args.seeds

    rows = []
    for ds, kind in DATASETS:
        for arm in ARMS:
            for seed in seeds:
                tag = f"{ds}__{arm}__s{seed}"
                run_dir = os.path.join(ROOT, tag)
                log_path = os.path.join(run_dir, "stdout.log")
                if not os.path.exists(log_path):
                    rows.append({"ds": ds, "kind": kind, "arm": arm, "seed": seed, "missing": True})
                    continue
                log = open(log_path, encoding="utf-8", errors="replace").read()
                rec = {"ds": ds, "kind": kind, "arm": arm, "seed": seed}
                if kind == "itc":
                    try:
                        sc = direct_score(ds, run_dir, f"/tmp/jepa2b-{tag}.json")
                    except subprocess.CalledProcessError:
                        rec["missing"] = True
                        rows.append(rec)
                        continue
                    rec.update(score=sc["directTotal"], exact=sc["exact"],
                               feasible=sc["feasible"], hard=sc["hardViolations"],
                               conf=sc.get("roomConflicts"))
                else:
                    st = re.findall(r"STATS algo=genetic best=(-?\d+)", log)
                    if not st:
                        rec["missing"] = True
                        rows.append(rec)
                        continue
                    rec.update(score=int(st[-1]), exact=True, feasible=True, hard=0, conf=0)
                meta = re.search(r"META-JEPA: (.*)", log)
                mt = meta.group(1) if meta else ""
                calls = re.search(r"calls=\[([\d,]+)\]", mt)
                ms = re.search(r"ms=\[([\d,]+)\]", mt)
                wins = re.search(r"wins=\[([\d,]+)\]", mt)
                delayed = re.search(r"delayed=\[([\d,]+)\]", mt)
                rec["calls"] = calls.group(1) if calls else None
                rec["arm_ms"] = ms.group(1) if ms else None
                rec["wins"] = wins.group(1) if wins else None
                rec["delayed"] = delayed.group(1) if delayed else None
                rec["modelMs"] = grab(mt, "modelMs")
                rows.append(rec)

    def mean(vals):
        return sum(vals) / len(vals) if vals else None

    print("## Оцінки (ITC — direct score.py, менше = краще; AcaTime — STATS, більше = краще)")
    print()
    print("| датасет | arm | " + " | ".join(f"s{s}" for s in seeds) +
          " | mean | vs ga_plain | перемог | exact | feas |")
    print("|---|---|" + "---|" * len(seeds) + "---|---|---|---|---|")
    for ds, kind in DATASETS:
        base = {r["seed"]: r["score"] for r in rows
                if r["ds"] == ds and r["arm"] == "ga_plain" and not r.get("missing")}
        base_mean = mean(list(base.values()))
        for arm in ARMS:
            sel = [r for r in rows if r["ds"] == ds and r["arm"] == arm and not r.get("missing")]
            per = {r["seed"]: r["score"] for r in sel}
            cells = [str(per.get(s, "—")) for s in seeds]
            m = mean(list(per.values()))
            if m is None:
                print(f"| {ds} | {arm} | " + " | ".join(cells) + " | — | — | — | — | — |")
                continue
            delta = m - base_mean
            wins = sum(1 for s, v in per.items()
                       if s in base and ((v < base[s]) if kind == "itc" else (v > base[s])))
            print(f"| {ds} | {arm} | " + " | ".join(cells) +
                  f" | {m:.1f} | {delta:+.1f} | {wins}/{len(per)} | "
                  f"{all(r['exact'] for r in sel)} | {all(r['feasible'] for r in sel)} |")
        best_manual, manual_name = BEST_MANUAL_2A[ds]
        print(f"| {ds} | _довідка 2A: {manual_name}_ | " + " | ".join(["—"] * len(seeds)) +
              f" | {best_manual:.1f} | — | — | — | — |")
        print()

    print("## Як один і той самий контролер розподілив п'ять ручок (calls / EMA ms / wins)")
    print()
    print("| датасет | arm | calls | ms | wins | delayed | modelMs |")
    print("|---|---|---|---|---|---|---|")
    for ds, kind in DATASETS:
        for arm in ARMS:
            sel = [r for r in rows if r["ds"] == ds and r["arm"] == arm and not r.get("missing")]
            if not sel:
                continue
            calls = [r["calls"] for r in sel if r.get("calls")]
            ms = [r["arm_ms"] for r in sel if r.get("arm_ms")]
            wins = [r["wins"] for r in sel if r.get("wins")]
            delayed = [r["delayed"] for r in sel if r.get("delayed")]
            model_ms = [r["modelMs"] for r in sel if r.get("modelMs") is not None]
            print(f"| {ds} | {arm} | {calls[0] if calls else '—'} | {ms[0] if ms else '—'} | "
                  f"{wins[0] if wins else '—'} | {delayed[0] if delayed else '—'} | "
                  f"{mean(model_ms):.1f} |" if model_ms else
                  f"| {ds} | {arm} | — | — | — | — | — |")

    bad = [r for r in rows if not r.get("missing") and (not r["exact"] or not r["feasible"])]
    print()
    print("all exact & feasible" if not bad else "!! not exact/feasible:")
    for r in bad:
        print(f"   {r['ds']} {r['arm']} s{r['seed']}: exact={r['exact']} feas={r['feasible']} "
              f"hard={r['hard']} conf={r['conf']} score={r['score']}")
    missing = [r for r in rows if r.get("missing")]
    if missing:
        print(f"missing runs: {len(missing)}")


if __name__ == "__main__":
    main()
