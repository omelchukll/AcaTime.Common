#!/usr/bin/env python3
"""Run-level Jev-JEPA controller: offline evaluation on existing trajectories.

Jev policy decisions (coarse, high-leverage), driven by the JEPA world model
(LOO predictions of final@60 from a prefix of length t):

  A. early-stop:   at t, stop if predicted final <= best@t + eps
  B. restart-bad:  at t, abandon the run if predicted final < tau and start a
                   fresh run with the remaining budget (simulated by drawing
                   from the empirical best@(60-t) distribution)
  C. race-kill:    k parallel lineages (server regime: no CPU split), at t
                   kill all but the top-m by model prediction (vs naive best@t)

usage:
  .venv/bin/python eval_run_policy.py \
      --dir data/trajectories/batch1 data/trajectories/batch2 data/trajectories/batch3 \
      --tag prod --budget 60 --epochs 30
"""
import argparse
import os
import sys

import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from analyze_trajectories import load_runs  # noqa: E402
from train_world_model import prefix_features, resample_seq, make_jepa  # noqa: E402


def loo_jepa_preds(runs, horizons, K, epochs, seed=0):
    """LOO predictions of final@budget from prefix@t, per horizon."""
    import torch
    finals = np.array([r["final_score"] for r in runs], dtype=float)
    out = {}
    for t in horizons:
        feats = [prefix_features(r["rows"], t) for r in runs]
        base = np.array([f["base"] for f in feats])
        b = np.array([f["best_at_t"] for f in feats])
        resid = (finals - b) / base
        Xs = np.stack([resample_seq(r["rows"], 0, t * 1000, K, f["base"])
                       for r, f in zip(runs, feats)])
        Xf = np.stack([resample_seq(r["rows"], t * 1000, 1e12, K, f["base"])
                       for r, f in zip(runs, feats)])
        Xt, Xft, yt = (torch.tensor(Xs, dtype=torch.float32),
                       torch.tensor(Xf, dtype=torch.float32),
                       torch.tensor(resid, dtype=torch.float32))
        import train_world_model as twm
        pred = np.zeros(len(runs))
        for i in range(len(runs)):
            m = np.arange(len(runs)) != i
            twm.Xte_future = Xft[m]
            net, fp = make_jepa(K, epochs=epochs, seed=seed)
            v = fp(Xt[m], yt[m], Xt[i:i + 1])
            pred[i] = b[i] + v[0] * base[i]
        out[t] = {"pred": pred, "best": b, "base": base}
    return finals, out


def best_at(runs, t_s):
    return np.array([prefix_features(r["rows"], t_s)["best_at_t"] for r in runs], dtype=float)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--dir", required=True, nargs="+")
    ap.add_argument("--tag", default="prod")
    ap.add_argument("--budget", type=float, default=60.0)
    ap.add_argument("--horizons", nargs="+", type=float, default=[5, 10, 20, 30])
    ap.add_argument("--K", type=int, default=24)
    ap.add_argument("--epochs", type=int, default=30)
    args = ap.parse_args()

    runs, skipped = load_runs(args.dir)
    runs = [r for r in runs if r["tag"] == args.tag
            and r["rows"][-1]["elapsed_ms"] >= (args.budget - 5) * 1000]
    print(f"runs (tag={args.tag}, budget={args.budget}s): {len(runs)}")
    finals, preds = loo_jepa_preds(runs, args.horizons, args.K, args.epochs)
    base = np.array([prefix_features(r["rows"], 0)["base"] for r in runs])
    solo_mean = finals.mean()
    print(f"solo {args.budget:.0f}s mean final: {solo_mean:.0f}  max: {finals.max():.0f} "
          f"(+{(finals.max() / solo_mean - 1) * 100:.1f}%)")

    # ── A. early stop ──────────────────────────────────────────────────────
    print("\nA. early-stop: stop at t if pred_final <= best@t * (1+eps)")
    print("  eps    | t=10s: stop%  mean loss% (per stopped) | t=20s: stop%  mean loss% (per stopped)")
    for eps in (0.0, 0.02, 0.05, 0.10, 0.15):
        row = f"  {eps:.2f}  |"
        for t in (10, 20):
            if t not in preds:
                continue
            p = preds[t]
            stop = p["pred"] <= p["best"] * (1 + eps)
            loss_all = np.where(stop, (finals - p["best"]) / finals, 0.0)  # positive = score given up
            per_stop = loss_all[stop].mean() if stop.any() else 0.0
            row += f"   {stop.mean() * 100:5.0f}%   {loss_all.mean() * 100:6.2f}% ({per_stop * 100:5.2f}%) |"
        print(row)

    # ── B. restart-if-bad at t ─────────────────────────────────────────────
    print("\nB. restart-if-bad at t (fresh run with remaining budget, simulated")
    print("   by drawing from empirical best@(budget-t) distribution)")
    rng = np.random.default_rng(0)
    for t in (10, 20):
        if t not in preds:
            continue
        p = preds[t]
        rem = args.budget - t
        pool = best_at(runs, rem)  # what a fresh run capped at 'rem' ends with
        print(f"  t={t}s  E[fresh {rem:.0f}s run]={pool.mean():.0f}")
        print("    tau-quantile  model restart%  E[outcome]  vs solo   | naive(best@t) restart%  E[outcome]")
        for q in (0.2, 0.35, 0.5):
            tau_m = np.quantile(p["pred"], q)
            tau_n = np.quantile(p["best"], q)
            restart_m = p["pred"] < tau_m
            restart_n = p["best"] < tau_n
            # average over several restart draws (full-size draw, masked by where)
            om = np.mean([np.where(restart_m, rng.choice(pool, size=len(runs), replace=True), finals).mean()
                          for _ in range(200)])
            on = np.mean([np.where(restart_n, rng.choice(pool, size=len(runs), replace=True), finals).mean()
                          for _ in range(200)])
            print(f"    q={q:.2f}        {restart_m.mean() * 100:5.1f}%      {om:8.0f}  ({(om / solo_mean - 1) * 100:+.2f}%)  |"
                  f"   {restart_n.mean() * 100:5.1f}%      {on:8.0f} ({(on / solo_mean - 1) * 100:+.2f}%)")

    # ── C. race-kill (server regime: lineages run at full speed) ───────────
    print("\nC. race-k lineages, at t kill all but top-m (server regime, no CPU split)")
    print("  k   m   t   oracle(E[max all])  model E[max kept]  naive E[max kept]  solo mean")
    for k in (4, 8, 16):
        for t in (10, 20):
            if t not in preds:
                continue
            p = preds[t]
            om_all, om_model, om_naive = [], [], []
            for _ in range(300):
                idx = rng.choice(len(runs), size=k, replace=False)
                om_all.append(finals[idx].max())
                keep_m = idx[np.argsort(-p["pred"][idx])[:1]]
                keep_n = idx[np.argsort(-p["best"][idx])[:1]]
                om_model.append(finals[keep_m].max())
                om_naive.append(finals[keep_n].max())
            print(f"  {k:>2}   1  {t:>2}s   {np.mean(om_all):10.0f}      {np.mean(om_model):10.0f}        {np.mean(om_naive):10.0f}       {solo_mean:.0f}")


if __name__ == "__main__":
    main()
