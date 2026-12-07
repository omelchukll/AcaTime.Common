#!/usr/bin/env python3
"""Sprint 2C report: 5 arms x 6 datasets with equal-time macro blocks.

    python3 experiments/learned-search/report_jepa2c.py [--seeds 1 2 3 4 5]

ITC datasets are scored through experiments/learned-search/direct_score.py (exact slot.room,
no post.py); the two AcaTime snapshots through the runner's own STATS score (higher = better).
"""
import argparse
import json
import os
import re
import subprocess
import sys

REPO = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
ROOT = os.path.join(REPO, "experiments", "learned-search", "data", "jepa2c-20261208")
ARMS = ["ga_base", "ga_hand_tuned", "ga_all_fixed", "ga_ucb", "jev_jepa_meta"]
DATASETS = [
    ("tg-fal17", "itc"),
    ("tg-spr18", "itc"),
    ("lums-fal17", "itc"),
    ("lums-spr18", "itc"),
    ("acatime_a", "acatime"),
    ("acatime_b", "acatime"),
]
REF_2B = {  # 2B, 3 seeds, best per dataset (reference column)
    "tg-fal17": 6519.7, "tg-spr18": 20630.7, "lums-fal17": 1544.0,
    "lums-spr18": 761.0, "acatime_a": 1685083, "acatime_b": 233343,
}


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


def brackets(txt, key):
    m = re.search(rf"{key}=\[([^\]]*)\]", txt)
    return m.group(1) if m else None


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--seeds", nargs="+", type=int, default=[1, 2, 3, 4, 5])
    args = ap.parse_args()
    seeds = args.seeds

    rows = []
    for ds, kind in DATASETS:
        for arm in ARMS:
            for seed in seeds:
                tag = f"{ds}__{arm}__s{seed}"
                run_dir = os.path.join(ROOT, tag)
                log_path = os.path.join(run_dir, "stdout.log")
                rec = {"ds": ds, "kind": kind, "arm": arm, "seed": seed}
                if not os.path.exists(log_path):
                    rec["missing"] = True
                    rows.append(rec)
                    continue
                log = open(log_path, encoding="utf-8", errors="replace").read()
                if kind == "itc":
                    try:
                        sc = direct_score(ds, run_dir, f"/tmp/jepa2c-{tag}.json")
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
                rec["drifts0"] = "verifyDrifts=0" in log
                meta = re.search(r"META-JEPA: (.*)", log)
                mt = meta.group(1) if meta else ""
                rec["calls"] = brackets(mt, "calls")
                rec["ms"] = brackets(mt, "ms")
                rec["wins"] = brackets(mt, "wins")
                rec["modelMs"] = grab(mt, "modelMs")
                # ITC пише "JEPA-RUIN:", AcaTime — "JEPA-RUIN13:"; перший матч у лозі може
                # належати іншому адаптеру, тому беремо саме свій варіант.
                ruin_pat = r"JEPA-RUIN: (.*)" if kind == "itc" else r"JEPA-RUIN13: (.*)"
                ruin = re.search(ruin_pat, log)
                rt = ruin.group(1) if ruin else ""
                rec["pairs"] = grab(rt, "pairs")
                rec["batches"] = grab(rt, "batches")
                rec["exec"] = grab(rt, "exec")
                rec["accept"] = grab(rt, "accept")
                rec["throttled"] = grab(rt, "throttled")
                itc_ruin = re.search(r"ITC-RUIN: (.*)", log)
                rec["ruinCalls"] = grab(itc_ruin.group(1), "ruinCalls") if itc_ruin else None
                rows.append(rec)

    def mean(vals):
        return sum(vals) / len(vals) if vals else None

    print("## Оцінки (ITC — direct score.py, менше = краще; AcaTime — STATS, більше = краще)")
    print()
    hdr = ("| датасет | arm | " + " | ".join(f"s{s}" for s in seeds) +
           " | mean | sd | vs base | win/base | win/fixed | win/ucb | win/hand |")
    print(hdr)
    print("|---|---|" + "---|" * len(seeds) + "---|---|---|---|---|---|")
    summary = {}
    for ds, kind in DATASETS:
        base = {r["seed"]: r["score"] for r in rows
                if r["ds"] == ds and r["arm"] == "ga_base" and not r.get("missing")}
        base_mean = mean(list(base.values()))
        ucb = {r["seed"]: r["score"] for r in rows
               if r["ds"] == ds and r["arm"] == "ga_ucb" and not r.get("missing")}
        others = {}
        for other in ARMS:
            if other != "ga_base":
                others[other] = {r["seed"]: r["score"] for r in rows
                                 if r["ds"] == ds and r["arm"] == other and not r.get("missing")}
        for arm in ARMS:
            sel = [r for r in rows if r["ds"] == ds and r["arm"] == arm and not r.get("missing")]
            per = {r["seed"]: r["score"] for r in sel}
            sign = 1.0 if kind == "acatime" else -1.0

            def win_against(ref):
                return sum(1 for s, v in per.items() if s in ref and sign * (v - ref[s]) > 0)
            m = mean(list(per.values()))
            vals = list(per.values())
            sd = (sum((v - m) ** 2 for v in vals) / (len(vals) - 1)) ** 0.5 if len(vals) > 1 else 0.0
            diff = (m - base_mean) if (m is not None and base_mean is not None) else None
            cells = " | ".join(str(per[s]) if s in per else "—" for s in seeds)
            print(f"| {ds} | {arm} | {cells} | "
                  f"{('%.1f' % m) if m is not None else '—'} | "
                  f"{('%.1f' % sd) if m is not None else '—'} | "
                  f"{('%+.1f' % diff) if diff is not None else '—'} | "
                  f"{win_against(base)}/{len(per)} | "
                  f"{win_against(others['ga_all_fixed'])}/{len(per)} | "
                  f"{win_against(others['ga_ucb'])}/{len(per)} | "
                  f"{win_against(others['ga_hand_tuned'])}/{len(per)} |")
            summary[(ds, arm)] = (m, per, ucb, kind)
        print(f"| {ds} | _довідка 2B (ga_base)_ | — | — | — | — | {REF_2B[ds]} | — | — |")
        print()

    print("## Розподіл ручок і JEPA (mean по сідах)")
    print()
    print("| датасет | arm | calls | ms | wins | JEPA pairs | batches | exec | accept | throttled | modelMs |")
    print("|---|---|---|---|---|---|---|---|---|---|---|")
    for ds, kind in DATASETS:
        for arm in ARMS:
            sel = [r for r in rows if r["ds"] == ds and r["arm"] == arm and not r.get("missing")]
            if not sel:
                continue
            def avg(key):
                vals = [r.get(key) for r in sel if isinstance(r.get(key), (int, float))]
                return f"{mean(vals):.0f}" if vals else "—"
            first = sel[0]
            print(f"| {ds} | {arm} | {first.get('calls') or '—'} | {first.get('ms') or '—'} | "
                  f"{first.get('wins') or '—'} | {avg('pairs')} | {avg('batches')} | {avg('exec')} | "
                  f"{avg('accept')} | {avg('throttled')} | {avg('modelMs')} |")
        print()

    bad = [r for r in rows if not r.get("missing") and (not r.get("drifts0") or not r.get("exact")
                                                        or not r.get("feasible"))]
    print(f"runs missing: {sum(1 for r in rows if r.get('missing'))} / {len(rows)}; "
          f"runs with drifts/exact/feasible проблемою: {len(bad)}")


if __name__ == "__main__":
    main()
