#!/usr/bin/env python3
"""Tiny JEPA-style temporal world model over solver run trajectories.

Question (stage 1): can a small learned world model predict a run's FINAL
score from an early trajectory prefix better than the naive baseline
"current best score at t"?

Data: JSONL trajectories from collect_trajectories.sh (elapsed_ms, iteration,
score, best_score, base_score, stagnation per sample + final:true line).

Models (max 3 variants, per the anti-loop contract):
  - linear:  LinearRegression on handcrafted prefix features -> residual
             (final - best@t)/base; rank by best@t + pred
  - hgb:     HistGradientBoostingRegressor on the same features
  - jepa:    tiny temporal encoder over the resampled prefix sequence;
             value head predicts the normalized residual; JEPA latent loss
             matches a predictor output to an EMA-teacher encoding of the
             FUTURE segment of the trajectory (no schedule reconstruction)

Evaluation: leave-one-run-out over runs; per horizon t: Spearman(rank, final)
and top-m capture (max final among top-m ranked) vs the best-of-N oracle.

usage:
  .venv/bin/python train_world_model.py \
      --dir data/trajectories/batch1 data/trajectories/batch2 data/trajectories/batch3 \
      --tag prod --horizons 5 10 20 30 45 --select-k 4 8 16 --epochs 40
"""
import argparse
import os
import sys

import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from analyze_trajectories import load_runs, spearman  # noqa: E402

FEAT_KEYS = ["best_at_t", "score_at_t", "gain_at_t", "stagnation_at_t",
             "iteration_at_t", "slope", "slope_recent", "improvements", "budget_s"]


def prefix_features(rows, t_s):
    t_ms = t_s * 1000
    pre = [r for r in rows if r["elapsed_ms"] <= t_ms] or rows[:1]
    last = pre[-1]
    base = max(1.0, float(last["base_score"]))
    el = np.array([r["elapsed_ms"] for r in pre], dtype=float) / 1000.0
    bs = np.array([r["best_score"] for r in pre], dtype=float)
    slope = float(np.polyfit(el, bs, 1)[0]) if len(pre) >= 2 and el[-1] > el[0] else 0.0
    half = len(pre) // 2
    slope_recent = slope
    if len(pre) - half >= 2 and el[-1] > el[half]:
        slope_recent = float(np.polyfit(el[half:], bs[half:], 1)[0])
    return {
        "best_at_t": last["best_score"],
        "score_at_t": last["score"],
        "gain_at_t": last["best_score"] - last["base_score"],
        "stagnation_at_t": last["stagnation"],
        "iteration_at_t": last["iteration"],
        "slope": slope,
        "slope_recent": slope_recent,
        "improvements": int((np.diff(bs) > 0).sum()),
        "base": base,
        "budget_s": rows[-1]["elapsed_ms"] / 1000.0,
    }


def resample_seq(rows, lo_ms, hi_ms, K, base):
    """Resample the trajectory segment [lo_ms, hi_ms] to K points x F features."""
    seg = [r for r in rows if lo_ms <= r["elapsed_ms"] <= hi_ms]
    if not seg:
        seg = rows[:1] if lo_ms == 0 else rows[-1:]
    idx = np.linspace(0, len(seg) - 1, K).round().astype(int)
    seg = [seg[i] for i in idx]
    T = max(1.0, rows[-1]["elapsed_ms"])
    F = np.zeros((K, 6), dtype=np.float32)
    prev_b, prev_t = None, None
    for k, r in enumerate(seg):
        t = r["elapsed_ms"]
        rate = 0.0
        if prev_b is not None and t > prev_t:
            rate = (r["best_score"] - prev_b) / ((t - prev_t) / 1000.0) / base * 1000.0
        prev_b, prev_t = r["best_score"], t
        F[k] = [t / T, r["best_score"] / base, r["score"] / base,
                min(r["stagnation"], 200) / 200.0, np.clip(rate, -50, 500) / 500.0,
                T / 3600.0]
    return F


def loo_predict(mk_model, X, y):
    """Leave-one-out predictions; mk_model() -> estimator with fit/predict."""
    pred = np.zeros(len(y))
    for i in range(len(y)):
        m = np.arange(len(y)) != i
        est = mk_model()
        est.fit(X[m], y[m])
        pred[i] = est.predict(X[i:i + 1])[0]
    return pred


# ── tiny JEPA ──────────────────────────────────────────────────────────────
def make_jepa(K, d=64, nlayers=2, nheads=4, nfeat=6, epochs=40, lr=3e-3, jepa_w=0.5, seed=0):
    import torch
    from torch import nn

    torch.manual_seed(seed)

    class Net(nn.Module):
        def __init__(self):
            super().__init__()
            self.proj = nn.Linear(nfeat, d)
            layer = nn.TransformerEncoderLayer(d, nheads, dim_feedforward=2 * d,
                                               dropout=0.0, batch_first=True,
                                               norm_first=True)
            self.enc = nn.TransformerEncoder(layer, nlayers)
            self.pred = nn.Sequential(nn.Linear(d, d), nn.ReLU(), nn.Linear(d, d))
            self.value = nn.Sequential(nn.Linear(d, d), nn.ReLU(), nn.Linear(d, 1))

        def encode(self, x):
            return self.enc(self.proj(x)).mean(dim=1)

        def forward(self, x):
            z = self.encode(x)
            return self.pred(z), self.value(z).squeeze(-1)

    net = Net()
    teacher = Net()
    teacher.load_state_dict(net.state_dict())
    for p in teacher.parameters():
        p.requires_grad_(False)
    opt = torch.optim.Adam(net.parameters(), lr=lr)

    def fit_predict(Xtr, ytr, Xte):
        # Xtr: (n,K,F) torch, ytr: (n,) normalized residual
        for ep in range(epochs):
            net.train()
            opt.zero_grad()
            pred_z, val = net(Xtr)
            with torch.no_grad():
                tgt_z = teacher.encode(Xte_future)  # future segment latents
            loss = torch.mean((val - ytr) ** 2) + jepa_w * torch.mean((pred_z - tgt_z) ** 2)
            loss.backward()
            opt.step()
            with torch.no_grad():
                for tp, p in zip(teacher.parameters(), net.parameters()):
                    tp.mul_(0.99).add_(p, alpha=0.01)
        net.eval()
        with torch.no_grad():
            _, v = net(Xte)
        return v.numpy()

    return net, fit_predict


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--dir", required=True, nargs="+")
    ap.add_argument("--tag", default=None)
    ap.add_argument("--horizons", nargs="+", type=float, default=[5, 10, 20, 30, 45])
    ap.add_argument("--select-k", nargs="+", type=int, default=[4, 8, 16])
    ap.add_argument("--epochs", type=int, default=40)
    ap.add_argument("--K", type=int, default=24, help="sequence length after resampling")
    ap.add_argument("--seed", type=int, default=0)
    args = ap.parse_args()

    import torch

    runs, skipped = load_runs(args.dir)
    if args.tag:
        runs = [r for r in runs if r["tag"] == args.tag]
    if skipped:
        print("skipped incomplete:", ", ".join(skipped))
    print(f"runs: {len(runs)} (tag={args.tag or 'all'})")
    if len(runs) < 8:
        print("not enough runs")
        sys.exit(1)

    finals = np.array([r["final_score"] for r in runs], dtype=float)
    oracle = finals.max()
    print(f"final: mean={finals.mean():.0f} max={oracle:.0f} "
          f"max/mean=+{(oracle / finals.mean() - 1) * 100:.1f}%")

    from sklearn.ensemble import HistGradientBoostingRegressor
    from sklearn.linear_model import LinearRegression

    print("\nhorizon | spearman(rank vs final)          | capture top-m (realized/oracle)")
    print("  t     |  naive   linear   hgb   jepa    |  naive        linear        hgb          jepa")
    summary = {m: [] for m in ("naive", "linear", "hgb", "jepa")}
    for t in args.horizons:
        feats = [prefix_features(r["rows"], t) for r in runs]
        X = np.array([[f[k] for k in FEAT_KEYS] for f in feats])
        base = np.array([f["base"] for f in feats])
        b = np.array([f["best_at_t"] for f in feats])
        resid = (finals - b) / base  # normalized residual target

        preds = {}
        preds["naive"] = b.astype(float)
        preds["linear"] = b + loo_predict(lambda: LinearRegression(), X, resid) * base
        preds["hgb"] = b + loo_predict(
            lambda: HistGradientBoostingRegressor(max_iter=60, learning_rate=0.05,
                                                  random_state=0),
            X, resid) * base

        # JEPA: sequence prefix [0, t] -> residual; JEPA target = future segment [t, T]
        K = args.K
        Xseq = np.stack([resample_seq(r["rows"], 0, t * 1000, K, f["base"])
                         for r, f in zip(runs, feats)])
        Xfut = np.stack([resample_seq(r["rows"], t * 1000, 1e12, K, f["base"])
                         for r, f in zip(runs, feats)])
        global Xte_future
        Xt = torch.tensor(Xseq, dtype=torch.float32)
        Xf = torch.tensor(Xfut, dtype=torch.float32)
        yt = torch.tensor(resid, dtype=torch.float32)
        jepa_pred = np.zeros(len(runs))
        for i in range(len(runs)):
            m = np.arange(len(runs)) != i
            Xte_future = Xf[m]
            net, fit_predict = make_jepa(K, epochs=args.epochs, seed=args.seed)
            # NOTE: teacher target uses the training runs' future segments
            v = fit_predict(Xt[m], yt[m], Xt[i:i + 1])
            jepa_pred[i] = b[i] + v[0] * base[i]
        preds["jepa"] = jepa_pred

        row_sp, row_cap = [], []
        for name in ("naive", "linear", "hgb", "jepa"):
            sp = spearman(preds[name], finals)
            caps = []
            for m in args.select_k:
                if m >= len(runs):
                    continue
                sel = np.argsort(-preds[name])[:m]
                caps.append(f"{finals[sel].max() / oracle:.0%}")
            summary[name].append(sp)
            row_sp.append(f"{sp:+.3f}")
            row_cap.append(" ".join(caps))
        print(f"  t={t:>4.0f}s | " + "  ".join(f"{x:>7}" for x in row_sp) +
              " | " + "  ".join(f"{c:>10}" for c in row_cap))

    print("\nmean spearman over horizons:")
    for name in ("naive", "linear", "hgb", "jepa"):
        print(f"  {name:>6}: {np.nanmean(summary[name]):+.3f}")


if __name__ == "__main__":
    main()
