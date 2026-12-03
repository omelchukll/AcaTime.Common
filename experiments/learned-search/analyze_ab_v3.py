#!/usr/bin/env python3
"""Pure-stdlib statistical analyzer for Jev-JEPA v3 A/B benchmark logs."""

from __future__ import annotations

import argparse
from collections import defaultdict
import math
from pathlib import Path
import random
import re
import statistics
from typing import Dict, List, Optional, Tuple


BASE_SCORES = {
    "inst2-s3": 332800,
    "tg-spr18": 978562,
    "tg-fal17": 992120,
}


def percentile_linear(vals: List[float], q: float) -> float:
    s = sorted(vals)
    if not s:
        return 0.0
    if len(s) == 1:
        return float(s[0])
    pos = (q / 100.0) * (len(s) - 1)
    lo = int(math.floor(pos))
    hi = int(math.ceil(pos))
    if lo == hi:
        return float(s[lo])
    frac = pos - lo
    return s[lo] * (1.0 - frac) + s[hi] * frac


def student_t_two_sided_p(t_abs: float, df: int) -> float:
    if df <= 0:
        return 1.0
    if t_abs <= 0.0:
        return 1.0
    log_norm = math.lgamma(0.5 * (df + 1.0)) - math.lgamma(0.5 * df) - 0.5 * math.log(df * math.pi)
    norm = math.exp(log_norm)

    def pdf(x: float) -> float:
        return norm * ((1.0 + (x * x) / df) ** (-0.5 * (df + 1.0)))

    steps = 2000
    h = t_abs / steps
    acc = pdf(0.0) + pdf(t_abs)
    for k in range(1, steps):
        x = k * h
        acc += (4.0 if k % 2 == 1 else 2.0) * pdf(x)
    cdf_half = (h / 3.0) * acc
    return max(0.0, min(1.0, 1.0 - 2.0 * cdf_half))


def wilcoxon_signed_rank_two_sided_p(diffs: List[float]) -> float:
    nz = [d for d in diffs if d != 0.0]
    m = len(nz)
    if m == 0:
        return 1.0

    items = sorted(((abs(d), d > 0.0) for d in nz), key=lambda x: x[0])
    ranks_x2: List[int] = []
    pos_flags: List[bool] = []
    idx = 0
    while idx < m:
        end = idx + 1
        while end < m and items[end][0] == items[idx][0]:
            end += 1
        avg_rank = 0.5 * ((idx + 1) + end)
        rank_x2 = int(round(2.0 * avg_rank))
        for j in range(idx, end):
            ranks_x2.append(rank_x2)
            pos_flags.append(items[j][1])
        idx = end

    total_x2 = sum(ranks_x2)
    w_pos_x2 = sum(r for r, is_pos in zip(ranks_x2, pos_flags) if is_pos)
    w_obs_x2 = min(w_pos_x2, total_x2 - w_pos_x2)

    if m <= 25:
        dp = [0] * (total_x2 + 1)
        dp[0] = 1
        for r in ranks_x2:
            for s in range(total_x2, r - 1, -1):
                dp[s] += dp[s - r]
        tail = sum(dp[s] for s in range(0, w_obs_x2 + 1))
        total_comb = 1 << m
        if 2 * w_obs_x2 == total_x2:
            return 1.0
        return min(1.0, 2.0 * tail / total_comb)

    # Normal approximation for m > 25
    w_pos = 0.5 * w_pos_x2
    mean_w = 0.25 * m * (m + 1)
    sd_w = math.sqrt(m * (m + 1) * (2 * m + 1) / 24.0)
    if sd_w <= 0.0:
        return 1.0
    z = (abs(w_pos - mean_w) - 0.5) / sd_w
    if z <= 0.0:
        return 1.0
    return max(0.0, min(1.0, math.erfc(z / math.sqrt(2.0))))


def fisher_exact_two_sided_p(k1: int, n1: int, k2: int, n2: int) -> float:
    total = n1 + n2
    row_k = k1 + k2
    if total == 0 or row_k == 0 or row_k == total:
        return 1.0
    denom = math.comb(total, n1)
    lo = max(0, row_k - n2)
    hi = min(n1, row_k)
    p_obs = math.comb(row_k, k1) * math.comb(total - row_k, n1 - k1) / denom
    p_sum = 0.0
    for x in range(lo, hi + 1):
        px = math.comb(row_k, x) * math.comb(total - row_k, n1 - x) / denom
        if px <= p_obs + 1e-12:
            p_sum += px
    return min(1.0, p_sum)


def bootstrap_ci(diffs: List[float], seed: int = 42, n_boot: int = 10000) -> Tuple[float, float]:
    if not diffs:
        return 0.0, 0.0
    if len(diffs) == 1:
        return diffs[0], diffs[0]
    rng = random.Random(seed)
    n = len(diffs)
    means: List[float] = []
    for _ in range(n_boot):
        s = 0.0
        for _ in range(n):
            s += diffs[rng.randrange(n)]
        means.append(s / n)
    means.sort()
    return percentile_linear(means, 2.5), percentile_linear(means, 97.5)


def parse_main_log(log_path: Path) -> Dict[str, Dict[int, int]]:
    results: Dict[str, Dict[int, int]] = defaultdict(dict)
    pat = re.compile(r"^\[(\S+) seed=(\d+)\] STATS algo=genetic best=(-?\d+)")
    with log_path.open() as fh:
        for line in fh:
            if "SKIP-ALREADY-COMPLETE" in line:
                continue
            m = pat.match(line)
            if m:
                results[m.group(1)][int(m.group(2))] = int(m.group(3))
    return dict(results)


def parse_stdout_telemetry(stdout_path: Path) -> Dict[str, float]:
    out: Dict[str, float] = {}
    if not stdout_path.is_file():
        return out
    txt = stdout_path.read_text(errors="replace")
    op12_w = 0
    op12_rew = 0
    for m in re.finditer(r"OP:12 time:\d+ms reward:(\d+) attempts:\d+ totalReward:(\d+)", txt):
        if int(m.group(1)) > 0:
            op12_w += 1
        op12_rew = int(m.group(2))
    out["op12_wins"] = float(op12_w)
    out["op12_rew"] = float(op12_rew)

    m_tta = re.search(r"MOVE-JEPA-TTA:[^\n]*rmse=([0-9.eE+-]+)", txt)
    if m_tta:
        out["tta_rmse"] = float(m_tta.group(1))
    m_sc = re.search(r"MOVE-JEPA-TTA:[^\n]*scale=([0-9.eE+-]+)", txt)
    if m_sc:
        out["tta_scale"] = float(m_sc.group(1))
    m_gate = re.search(r"MOVE-JEPA-GATE: jepa_calls=\d+/\d+ \(([0-9.]+)%\)", txt)
    if m_gate:
        out["gate_pct"] = float(m_gate.group(1))
    return out


def analyze(dataset: str, timeout: int, arms_filter: Optional[List[str]], pairs: Optional[List[Tuple[str, str]]], ab_dir: Path) -> None:
    log_path = ab_dir / f"ab-v3-{dataset}-t{timeout}.log"
    if not log_path.is_file():
        raise FileNotFoundError(f"Log not found: {log_path}")

    scores_by_arm = parse_main_log(log_path)
    base = BASE_SCORES.get(dataset, 0)
    if base == 0:
        m_base = re.search(r"FINISH-DIAG:[^\n]*\bbase=(-?\d+)", log_path.read_text(errors="replace"))
        if m_base:
            base = int(m_base.group(1))
    arms = arms_filter if arms_filter else sorted(scores_by_arm.keys())

    print(f"=== Dataset: {dataset} | Timeout: {timeout}s | Base: {base:,} ===")
    hdr = f"{'Arm':16s} {'N':>3s} {'Mean':>11s} {'Median':>11s} {'Std':>9s} {'IQR':>9s} {'Min':>9s} {'Max':>9s} {'Gain':>11s}"
    if dataset == "inst2-s3":
        hdr += f" {'>=1.65M':>8s} {'>=1.70M':>8s}"
    hdr += f" {'OP12_W':>7s} {'OP12_Rew':>10s} {'RMSE':>6s} {'Scale':>8s} {'Gate%':>6s}"
    print(hdr)
    print("-" * len(hdr))

    for arm in arms:
        d = scores_by_arm.get(arm, {})
        if not d:
            continue
        seeds = sorted(d.keys())
        vals = [float(d[s]) for s in seeds]
        n = len(vals)
        mean = statistics.mean(vals)
        med = statistics.median(vals)
        sd = statistics.stdev(vals) if n > 1 else 0.0
        iqr = percentile_linear(vals, 75.0) - percentile_linear(vals, 25.0)
        mn, mx = min(vals), max(vals)
        gain = mean - base

        telem_rows = [
            parse_stdout_telemetry(ab_dir / f"run-{dataset}-t{timeout}-{arm}-s{s}" / "stdout.log")
            for s in seeds
        ]
        op12_w_vals = [r["op12_wins"] for r in telem_rows if "op12_wins" in r]
        op12_r_vals = [r["op12_rew"] for r in telem_rows if "op12_rew" in r]
        rmse_vals = [r["tta_rmse"] for r in telem_rows if "tta_rmse" in r]
        scale_vals = [r["tta_scale"] for r in telem_rows if "tta_scale" in r]
        gate_vals = [r["gate_pct"] for r in telem_rows if "gate_pct" in r]

        row = f"{arm:16s} {n:3d} {mean:11,.1f} {med:11,.1f} {sd:9,.1f} {iqr:9,.1f} {mn:9,.0f} {mx:9,.0f} {gain:+11,.1f}"
        if dataset == "inst2-s3":
            h165 = sum(1 for v in vals if v >= 1_650_000)
            h170 = sum(1 for v in vals if v >= 1_700_000)
            row += f" {f'{h165}/{n}':>8s} {f'{h170}/{n}':>8s}"
        row += f" {statistics.mean(op12_w_vals) if op12_w_vals else 0.0:7.1f}"
        row += f" {statistics.mean(op12_r_vals) if op12_r_vals else 0.0:10,.0f}"
        row += f" {f'{statistics.mean(rmse_vals):.3f}' if rmse_vals else '-':>6s}"
        row += f" {f'{statistics.mean(scale_vals):,.0f}' if scale_vals else '-':>8s}"
        row += f" {f'{statistics.mean(gate_vals):.1f}%' if gate_vals else '-':>6s}"
        print(row)

    if pairs:
        print("\n=== Paired Comparisons (Shared Seeds) ===")
        for a, b in pairs:
            da = scores_by_arm.get(a, {})
            db = scores_by_arm.get(b, {})
            shared = sorted(set(da.keys()) & set(db.keys()))
            if not shared:
                print(f"{a} vs {b}: NO SHARED SEEDS")
                continue
            va = [float(da[s]) for s in shared]
            vb = [float(db[s]) for s in shared]
            diffs = [x - y for x, y in zip(va, vb)]
            n = len(shared)
            w = sum(1 for d in diffs if d > 0)
            t = sum(1 for d in diffs if d == 0)
            l = sum(1 for d in diffs if d < 0)
            md = statistics.mean(diffs)
            mb = statistics.mean(vb)
            pct_score = (100.0 * md / mb) if mb != 0 else 0.0
            gain_b = mb - base
            pct_gain = (100.0 * md / gain_b) if gain_b != 0 else 0.0
            sd = statistics.stdev(diffs) if n > 1 else 0.0
            d_cohen = (md / sd) if sd > 0 else 0.0
            t_stat = (md / (sd / math.sqrt(n))) if (n > 1 and sd > 0) else 0.0
            t_p = student_t_two_sided_p(abs(t_stat), n - 1) if n > 1 else 1.0
            w_p = wilcoxon_signed_rank_two_sided_p(diffs)
            ci_lo, ci_hi = bootstrap_ci(diffs, seed=42, n_boot=10000)
            extra = ""
            if dataset == "inst2-s3":
                k1_165 = sum(1 for v in va if v >= 1_650_000)
                k2_165 = sum(1 for v in vb if v >= 1_650_000)
                f165 = fisher_exact_two_sided_p(k1_165, n, k2_165, n)
                k1_170 = sum(1 for v in va if v >= 1_700_000)
                k2_170 = sum(1 for v in vb if v >= 1_700_000)
                f170 = fisher_exact_two_sided_p(k1_170, n, k2_170, n)
                extra = f" | >=1.65M: {k1_165}/{n} vs {k2_165}/{n} (Fisher p={f165:.4f}) | >=1.70M: {k1_170}/{n} vs {k2_170}/{n} (Fisher p={f170:.4f})"
            print(
                f"{a} vs {b} (N={n}, seeds={shared[0]}..{shared[-1]}): "
                f"W/T/L={w}/{t}/{l}, diff={md:+,.1f} ({pct_score:+.2f}% score, {pct_gain:+.2f}% gain), "
                f"d={d_cohen:+.3f}, t={t_stat:+.3f} (p={t_p:.4f}), Wilcoxon p={w_p:.4f}, "
                f"95% CI=[{ci_lo:+,.1f}, {ci_hi:+,.1f}]{extra}"
            )


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--dataset", required=True)
    ap.add_argument("--timeout", type=int, default=60)
    ap.add_argument("--arms", default="")
    ap.add_argument("--pairs", default="")
    ap.add_argument("--ab-dir", default="experiments/learned-search/data/ab-v3")
    args = ap.parse_args()

    arms_filter = [x.strip() for x in args.arms.split(",") if x.strip()] or None
    pairs: List[Tuple[str, str]] = []
    for p in args.pairs.split(","):
        p = p.strip()
        if ":" in p:
            a, b = p.split(":", 1)
            pairs.append((a.strip(), b.strip()))

    analyze(args.dataset, args.timeout, arms_filter, pairs or None, Path(args.ab_dir))


if __name__ == "__main__":
    main()
