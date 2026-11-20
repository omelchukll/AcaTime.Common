#!/usr/bin/env python3
"""Official-score every runner output under a collection dir.

Walks <dir>/run-*/run-genetic-*.json, runs tools/post.py (candidate pinning +
room consolidation) if the -sol.json is missing, then tools/score.py (official
PATAT-2018 referee), and appends one row per run to --out (jsonl):
{name, run_json, feasible, cost_total, n_violations, hard_violations}

usage (from repo root):
  python3 experiments/learned-search/score_itc_runs.py \
    --dir experiments/learned-search/data/trajectories/itc-regimes/tgf-plain \
    --instance-xml itc2019-benchmark/data/tg-fal17_reduced.xml \
    --meta itc2019-benchmark/out/tg-fal17/meta.json \
    --out experiments/learned-search/data/trajectories/itc-regimes/tgf-plain/scores.jsonl
"""
import argparse
import glob
import json
import os
import subprocess
import sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
TOOLS = os.path.join(ROOT, "itc2019-benchmark", "tools")


def run(cmd):
    return subprocess.run(cmd, capture_output=True, text=True,
                          cwd=ROOT, env={**os.environ, "PYTHONPATH": TOOLS})


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--dir", required=True)
    ap.add_argument("--instance-xml", required=True)
    ap.add_argument("--meta", required=True)
    ap.add_argument("--out", required=True)
    args = ap.parse_args()

    rows = []
    for rundir in sorted(glob.glob(os.path.join(args.dir, "run-*"))):
        runjsons = sorted(glob.glob(os.path.join(rundir, "run-genetic-*.json")))
        if not runjsons:
            continue
        runjson = runjsons[0]
        name = os.path.basename(rundir)[len("run-"):]
        sol = runjson.replace(".json", "-sol.json")
        if not os.path.exists(sol):
            r = run([sys.executable, os.path.join(TOOLS, "post.py"), args.meta, runjson])
            if not os.path.exists(sol):
                rows.append({"name": name, "run": runjson, "feasible": False,
                             "error": "post.py failed", "stderr": r.stderr[-300:]})
                continue
        r = run([sys.executable, os.path.join(TOOLS, "score.py"), args.instance_xml, sol])
        try:
            rep = json.loads(r.stdout)
            rows.append({"name": name, "run": runjson,
                         "feasible": rep["feasible"],
                         "cost_total": rep["cost"]["total"],
                         "n_violations": rep["n_violations"],
                         "hard_violations": rep["hard_violations"]})
        except Exception:
            rows.append({"name": name, "run": runjson, "feasible": False,
                         "error": "score.py failed", "stderr": r.stderr[-300:],
                         "stdout_tail": r.stdout[-300:]})

    os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
    with open(args.out, "a") as f:
        for row in rows:
            f.write(json.dumps(row) + "\n")
    for row in rows:
        cost = row.get("cost_total")
        print(f"{row['name']:>16}  feasible={row['feasible']}  cost={cost}  "
              f"viol={row.get('n_violations')}  {row.get('error', '')}")


if __name__ == "__main__":
    main()
