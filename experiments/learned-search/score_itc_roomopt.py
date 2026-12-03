#!/usr/bin/env python3
"""4-stage ITC-2019 room assignment, collision repair, and scoring pipeline:
  1. roomsearch.py (hard SameRoom + min-conflicts room placement)
  2. roomfeedback.py (only if conflicts > 0: time-feasible collision repair)
  3. roomopt.py (LNS room penalty + soft SameRoom optimization)
  4. score.py (official ITC-2019 validator & scorer)
"""

from __future__ import annotations

import argparse
import json
import os
import re
import subprocess
import sys
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]
TOOLS_DIR = ROOT / "itc2019-benchmark" / "tools"
EXCLUDED_SUFFIXES = (
    "-sol.json",
    "-rs-sol.json",
    "-ro-sol.json",
    "-fb-run.json",
    ".sol.json",
)
CONFLICTS_RE = re.compile(r"'conflicts':\s*(\d+)")
MOVED_RE = re.compile(r"\bmoved=(\d+)")


def find_latest_run_json(run_dir: Path) -> Path | None:
    """Return the newest raw run-genetic-*.json inside run_dir."""
    candidates = [
        p
        for p in run_dir.glob("run-genetic-*.json")
        if p.is_file() and not any(p.name.endswith(sfx) for sfx in EXCLUDED_SUFFIXES)
    ]
    if not candidates:
        return None
    candidates.sort(key=lambda p: (p.stat().st_mtime, p.name))
    return candidates[-1]


def find_numpy_python(override: str | None) -> str:
    """Locate a Python executable capable of importing numpy (needed by roomfeedback.py)."""
    if override:
        candidates = [override]
    else:
        raw = [
            sys.executable,
            "/Library/Frameworks/Python.framework/Versions/3.11/bin/python3",
            "/usr/bin/python3",
        ]
        candidates = []
        for item in raw:
            if item and item not in candidates:
                candidates.append(item)

    for cand in candidates:
        if not os.path.exists(cand) and os.path.sep in cand:
            continue
        try:
            proc = subprocess.run(
                [cand, "-c", "import numpy"],
                stdout=subprocess.DEVNULL,
                stderr=subprocess.DEVNULL,
                timeout=15,
            )
            if proc.returncode == 0:
                return cand
        except (OSError, subprocess.SubprocessError):
            continue

    raise RuntimeError(
        f"No Python interpreter with numpy found among candidates: {candidates}"
    )


def run_cmd(cmd: list[str], env: dict[str, str], capture: bool = False) -> str:
    """Run a command from repository root and return stdout when captured."""
    proc = subprocess.run(
        cmd,
        cwd=str(ROOT),
        env=env,
        text=True,
        stdout=subprocess.PIPE if capture else subprocess.DEVNULL,
        stderr=subprocess.PIPE,
    )
    if proc.returncode != 0:
        raise RuntimeError(
            f"Command failed ({proc.returncode}): {' '.join(cmd)}\n"
            f"STDERR:\n{proc.stderr}\nSTDOUT:\n{proc.stdout or ''}"
        )
    return proc.stdout if capture else ""


def parse_roomsearch_conflicts(raw_stdout: str) -> int:
    """Extract conflict count from roomsearch.py stdout."""
    match = CONFLICTS_RE.search(raw_stdout)
    if not match:
        raise RuntimeError(
            f"Could not parse 'conflicts' from roomsearch.py stdout:\n{raw_stdout}"
        )
    return int(match.group(1))


def parse_score_json(raw_stdout: str) -> dict:
    """Parse JSON emitted by itc2019-benchmark/tools/score.py."""
    text = raw_stdout.strip()
    try:
        return json.loads(text)
    except json.JSONDecodeError:
        start = text.find("{")
        end = text.rfind("}")
        if start >= 0 and end > start:
            return json.loads(text[start : end + 1])
        raise


def score_run_dir(
    run_dir: Path,
    meta_path: Path,
    xml_path: Path,
    rs_time: float,
    fb_time: float,
    ro_time: float,
    seed: int,
    numpy_py: str | None,
    env: dict[str, str],
) -> tuple[dict | None, str | None]:
    """Execute roomsearch -> [roomfeedback -> roomsearch] -> roomopt -> score."""
    run_json = find_latest_run_json(run_dir)
    if run_json is None:
        return None, numpy_py

    stem = run_json.name[:-5]
    rs_sol = run_dir / f"{stem}-rs-sol.json"
    fb_run = run_dir / f"{stem}-fb-run.json"
    ro_sol = run_dir / f"{stem}-ro-sol.json"

    py = sys.executable
    rs_out = run_cmd(
        [
            py,
            str(TOOLS_DIR / "roomsearch.py"),
            str(meta_path),
            str(run_json),
            str(rs_sol),
            f"Seed={seed}",
            f"TimeLimit={rs_time}",
            "Verbose=0",
        ],
        env=env,
        capture=True,
    )
    conflicts = parse_roomsearch_conflicts(rs_out)

    active_run = run_json
    used_roomfeedback = False
    fb_moved: int | None = None
    roomopt_skipped = False

    if conflicts > 0:
        if numpy_py is None:
            numpy_py = find_numpy_python(None)
        fb_out = run_cmd(
            [
                numpy_py,
                str(TOOLS_DIR / "roomfeedback.py"),
                str(meta_path),
                str(run_json),
                str(rs_sol),
                str(fb_run),
                f"Seed={seed}",
                f"TimeLimit={fb_time}",
                "Verbose=0",
            ],
            env=env,
            capture=True,
        )
        m_moved = MOVED_RE.search(fb_out)
        if m_moved:
            fb_moved = int(m_moved.group(1))
        fb_init_sol = Path(f"{fb_run}.sol.json")
        rs_args = [
            py,
            str(TOOLS_DIR / "roomsearch.py"),
            str(meta_path),
            str(fb_run),
            str(rs_sol),
            f"Seed={seed}",
            "TimeLimit=5.0",
        ]
        if fb_init_sol.is_file():
            rs_args.append(f"InitSol={fb_init_sol}")
        rs_args.append("Verbose=0")
        rs_out2 = run_cmd(rs_args, env=env, capture=True)
        conflicts = parse_roomsearch_conflicts(rs_out2)
        active_run = fb_run
        used_roomfeedback = True

    if conflicts == 0:
        run_cmd(
            [
                py,
                str(TOOLS_DIR / "roomopt.py"),
                str(meta_path),
                str(active_run),
                str(rs_sol),
                str(ro_sol),
                f"Seed={seed}",
                f"TimeLimit={ro_time}",
                "Verbose=0",
            ],
            env=env,
        )
        final_sol = ro_sol
    else:
        roomopt_skipped = True
        final_sol = rs_sol
        print(
            f"WARNING: {run_dir.name} still has {conflicts} roomsearch conflict(s) "
            "after roomfeedback; skipping roomopt",
            file=sys.stderr,
        )

    stdout = run_cmd(
        [
            py,
            str(TOOLS_DIR / "score.py"),
            str(xml_path),
            str(final_sol),
        ],
        env=env,
        capture=True,
    )
    parsed = parse_score_json(stdout)
    cost = parsed.get("cost") or {}
    rec = {
        "name": run_dir.name,
        "run": run_json.name,
        "feasible": bool(parsed.get("feasible", False)),
        "cost_total": cost.get("total"),
        "cost_time": cost.get("time"),
        "cost_room": cost.get("room"),
        "cost_dist": cost.get("distribution"),
        "cost_student": cost.get("student"),
        "n_violations": parsed.get("n_violations"),
        "hard_violations": parsed.get("hard_violations"),
        "soft_violation_counts": parsed.get("soft_violation_counts") or {},
        "roomsearch_conflicts": conflicts,
        "used_roomfeedback": used_roomfeedback,
        "fb_moved": fb_moved,
        "roomopt_skipped": roomopt_skipped,
    }
    return rec, numpy_py


def main() -> int:
    parser = argparse.ArgumentParser(
        description=(
            "Score ITC-2019 run-* directories with roomsearch + "
            "[roomfeedback] + roomopt + score.py"
        )
    )
    parser.add_argument("--dir", required=True, help="Directory containing run-* subdirectories")
    parser.add_argument("--instance-xml", required=True, help="Path to ITC instance XML")
    parser.add_argument("--meta", required=True, help="Path to ITC meta.json")
    parser.add_argument("--out", help="Output JSONL path (written cleanly in 'w' mode)")
    parser.add_argument("--python", help="Explicit Python executable with numpy for roomfeedback")
    parser.add_argument("--rs-time", type=float, default=3.0, help="roomsearch.py TimeLimit")
    parser.add_argument("--fb-time", type=float, default=10.0, help="roomfeedback.py TimeLimit")
    parser.add_argument("--ro-time", type=float, default=10.0, help="roomopt.py TimeLimit")
    parser.add_argument("--seed", type=int, default=1, help="Seed passed to roomsearch/roomfeedback/roomopt")
    args = parser.parse_args()

    target_dir = Path(args.dir).resolve()
    xml_path = Path(args.instance_xml).resolve()
    meta_path = Path(args.meta).resolve()

    if not target_dir.is_dir():
        print(f"ERROR: --dir not found: {target_dir}", file=sys.stderr)
        return 1
    if not xml_path.is_file():
        print(f"ERROR: --instance-xml not found: {xml_path}", file=sys.stderr)
        return 1
    if not meta_path.is_file():
        print(f"ERROR: --meta not found: {meta_path}", file=sys.stderr)
        return 1

    numpy_py = find_numpy_python(args.python) if args.python else None

    env = os.environ.copy()
    existing_pp = env.get("PYTHONPATH", "")
    env["PYTHONPATH"] = (
        f"{TOOLS_DIR}{os.pathsep}{existing_pp}" if existing_pp else str(TOOLS_DIR)
    )

    run_dirs = sorted(
        p for p in target_dir.iterdir() if p.is_dir() and p.name.startswith("run-")
    )
    if not run_dirs:
        print(f"ERROR: No run-* directories found in {target_dir}", file=sys.stderr)
        return 1

    records: list[dict] = []
    print(
        f"{'name':<28} {'feas':<5} {'hard':>4} {'fb':<2} {'moved':>5} "
        f"{'total':>7} {'time':>5} {'room':>5} {'dist':>5}"
    )
    for rdir in run_dirs:
        rec, numpy_py = score_run_dir(
            run_dir=rdir,
            meta_path=meta_path,
            xml_path=xml_path,
            rs_time=args.rs_time,
            fb_time=args.fb_time,
            ro_time=args.ro_time,
            seed=args.seed,
            numpy_py=numpy_py,
            env=env,
        )
        if rec is None:
            print(f"{rdir.name:<28} SKIP (no raw run-genetic-*.json)")
            continue
        records.append(rec)
        fb_flag = "Y" if rec["used_roomfeedback"] else "N"
        moved_str = "-" if rec["fb_moved"] is None else str(rec["fb_moved"])
        print(
            f"{rec['name']:<28} "
            f"{str(rec['feasible']):<5} "
            f"{str(rec['hard_violations']):>4} "
            f"{fb_flag:<2} "
            f"{moved_str:>5} "
            f"{str(rec['cost_total']):>7} "
            f"{str(rec['cost_time']):>5} "
            f"{str(rec['cost_room']):>5} "
            f"{str(rec['cost_dist']):>5}"
        )

    if not records:
        print(f"ERROR: Zero runnable results found in {target_dir}", file=sys.stderr)
        return 1

    if args.out:
        out_path = Path(args.out).resolve()
        out_path.parent.mkdir(parents=True, exist_ok=True)
        with out_path.open("w", encoding="utf-8") as fh:
            for rec in records:
                fh.write(json.dumps(rec, ensure_ascii=False) + "\n")
        print(f"Wrote {len(records)} records to {out_path}")

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
