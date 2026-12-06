#!/usr/bin/env python3
"""Exactness check for the C# ITC runs: convert the runner output straight to a
solution and score it with the official scorer, with no post-processing.

Why this exists
---------------
tools/post.py can "consolidate" a schedule: it re-picks rooms and re-derives
candidate times. That makes the reported score a property of post.py rather than
of the search, which is useless for judging an operator. This converter instead
maps every C# slot to the ITC (days, start, weeks) of the class candidate it
literally occupies, keeps slot.room verbatim, and asks tools/score.py for the
cost. So

    1_000_000 - results[0].totalEstimation  ==  report.cost.total

must hold exactly for a feasible run. Any drift means the incremental evaluator
and the official objective disagree, and the run should not be trusted.

The mapping is independent of the C# code: it reads baseDate, starts[] and the
per-class candidate time lists from meta.json, so a bug in ItcProblemModel cannot
hide itself by being "consistent" on both sides.

Usage:
  python3 experiments/learned-search/direct_score.py \
      --instance itc2019-benchmark/data/lums-fal17.xml \
      --meta     itc2019-benchmark/out/lums-fal17/meta.json \
      --run      <dir or run-genetic-*.json> \
      [--emit-xml out.xml] [--expect-json out.json] [--room-penalty-column]

The +roomopt column is a *separate* number: run tools/roomopt.py on the emitted
XML (or experiments/learned-search/score_itc_roomopt.py) and compare. It is
reported here only as a hint, never mixed into the exact total.
"""

from __future__ import annotations

import argparse
import datetime as _dt
import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "itc2019-benchmark" / "tools"))

import score as itc_score  # noqa: E402  (tools/score.py, used read-only)


def find_run_json(path: Path) -> Path:
    if path.is_file():
        return path
    cands = sorted(
        p for p in path.glob("run-genetic-*.json")
        if not p.name.endswith(".sol.json")
    )
    if not cands:
        raise SystemExit(f"no run-genetic-*.json under {path}")
    return cands[-1]


def bitstring(bits: list[int], n: int) -> str:
    """'1' at each index present in bits, zero-padded to n."""
    out = ["0"] * n
    for b in bits:
        if 0 <= b < n:
            out[b] = "1"
    return "".join(out)


def convert(inst_meta: dict, run: dict) -> tuple[dict, list[str]]:
    """C# runner JSON -> tools/score.py solution JSON, slot.room preserved."""
    nr_days = int(inst_meta["nrDays"])
    nr_weeks = int(inst_meta["nrWeeks"])
    base_date = _dt.date(*inst_meta["baseDate"])
    starts = inst_meta["starts"]
    meta_classes = {}
    for c in inst_meta["classes"]:
        c = dict(c)
        c["room_pen"] = {int(r["id"]): int(r.get("penalty", 0)) for r in c.get("rooms", [])}
        meta_classes[c["classId"]] = c

    slots = run["results"][0]["slots"]
    per_class: dict[int, dict] = {}
    problems: list[str] = []

    for slot in slots:
        cid = int(slot["classId"])
        pair = int(slot["pair"])
        day_off = (_dt.date.fromisoformat(slot["date"]) - base_date).days
        if day_off < 0:
            problems.append(f"class {cid}: date {slot['date']} before baseDate")
            continue
        week, dow = divmod(day_off, nr_days)
        entry = per_class.setdefault(
            cid, {"weeks": set(), "dows": set(), "pairs": set(), "rooms": set()})
        entry["weeks"].add(week)
        entry["dows"].add(dow)
        entry["pairs"].add(pair)
        if slot.get("room") is not None:
            entry["rooms"].add(int(slot["room"]))

    classes = []
    for cid, e in sorted(per_class.items()):
        mc = meta_classes.get(cid)
        if mc is None:
            problems.append(f"class {cid}: not in meta.json")
            continue
        if len(e["pairs"]) != 1:
            problems.append(f"class {cid}: meetings span pairs {sorted(e['pairs'])}")
            continue
        pair = next(iter(e["pairs"]))
        if not (1 <= pair <= len(starts)):
            problems.append(f"class {cid}: pair {pair} outside starts[]")
            continue

        start = starts[pair - 1]
        days_mask = bitstring(sorted(e["dows"]), nr_days)
        weeks_mask = bitstring(sorted(e["weeks"]), nr_weeks)

        # Exact candidate: same day pattern, same weeks pattern, same start.
        # A class whose candidate list has no such entry would have been rejected
        # by the C# model, so treat it as a hard conversion error.
        cand = None
        for idx, t in enumerate(mc["times"]):
            if t["days"] == days_mask and t["weeks"] == weeks_mask and t["start"] == start:
                cand = idx
                break
        if cand is None:
            problems.append(
                f"class {cid}: no candidate for days={days_mask} start={start} weeks={weeks_mask}")
            continue

        room = next(iter(e["rooms"])) if len(e["rooms"]) == 1 else None
        if len(e["rooms"]) > 1:
            problems.append(f"class {cid}: meetings use rooms {sorted(e['rooms'])}")

        classes.append(dict(
            classId=cid,
            candidate=cand,
            days=days_mask,
            start=start,
            length=mc["times"][cand]["length"],
            weeks=weeks_mask,
            room=room,
            roomPenalty=mc["room_pen"].get(room, 0) if room is not None else 0,
        ))

    sol = {
        "instance": inst_meta.get("instance"),
        "classes": classes,
        "runtime": {
            "seconds": run.get("runSeconds", 0),
            "cores": 1,
            "technique": "AcaTime GA",
            "author": "AcaTime benchmark",
        },
    }
    return sol, problems


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--instance", required=True, help="ITC instance XML (ground truth)")
    ap.add_argument("--meta", required=True, help="out/<inst>/meta.json from tools/convert.py")
    ap.add_argument("--run", required=True, help="run-genetic-*.json or its directory")
    ap.add_argument("--emit-xml", default=None)
    ap.add_argument("--emit-sol", default=None)
    ap.add_argument("--out", default=None, help="write the report JSON here")
    ap.add_argument("--quiet", action="store_true")
    args = ap.parse_args()

    inst = itc_score.parse_instance(args.instance)
    meta = json.load(open(args.meta))
    run_path = find_run_json(Path(args.run))
    run = json.load(open(run_path))

    sol, problems = convert(meta, run)
    report = itc_score.score(inst, sol)
    total = report["cost"]["total"]
    best_est = run["results"][0]["totalEstimation"]
    expected = 1_000_000 - best_est

    result = {
        "run": str(run_path),
        "instance": meta.get("instance"),
        "bestEstimation": best_est,
        "expectedTotal": expected,
        "directTotal": total,
        "exact": total == expected,
        "feasible": report["feasible"],
        "nViolations": report["n_violations"],
        "hardViolations": report["hard_violations"],
        "cost": report["cost"],
        "softViolationCounts": report["soft_violation_counts"],
        "conversionProblems": problems[:20],
    }

    if args.emit_xml:
        itc_score.emit_itc_xml(inst, sol, args.emit_xml, runtime=sol["runtime"])
    if args.emit_sol:
        with open(args.emit_sol, "w") as f:
            json.dump(sol, f, indent=1)
    if args.out:
        with open(args.out, "w") as f:
            json.dump(result, f, indent=1)

    if not args.quiet:
        print(json.dumps(result, indent=1))
        print(
            f"\nEXACT={'True' if result['exact'] else 'False'}"
            f" bestEst={best_est} 1e6-bestEst={expected} direct={total}"
            f" feasible={report['feasible']}",
            file=sys.stderr,
        )
    return 0 if result["exact"] else 1


if __name__ == "__main__":
    sys.exit(main())
