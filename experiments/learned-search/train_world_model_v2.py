#!/usr/bin/env python3
"""World model v2: bigger multi-horizon JEPA over all collected trajectories,
with domain/budget/power-regime context embeddings.

Quick test protocol (run in order):
  smoke       30 prod-60s runs, 10 epochs — pipeline sanity (train Spearman)
  continuity  LOO over 32 prod-60s runs at t=5/10/20/30 — must match/beat v1
              (v1 mini-JEPA: +0.598/+0.726/+0.827/+...; naive best@t:
               +0.224/+0.360/+0.635/+0.852)
  loio        leave-one-instance-out across {production, tg-fal17, tg-spr18,
              lums-fal17} at t=10/30 — pass = beats naive best@t on held-out
  ablation    loio with jepa_w=0 (value only) — isolates the JEPA latent loss

usage:
  .venv/bin/python train_world_model_v2.py smoke
  .venv/bin/python train_world_model_v2.py continuity --epochs 30
  .venv/bin/python train_world_model_v2.py loio --epochs 60
  .venv/bin/python train_world_model_v2.py ablation --epochs 60
"""
import argparse
import os
import sys

import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from analyze_trajectories import load_runs, spearman  # noqa: E402
from train_world_model import prefix_features, resample_seq  # noqa: E402

LS = os.path.dirname(os.path.abspath(__file__))
TRAJ = os.path.join(LS, "data", "trajectories")

FULL_POWER_DIRS = {"batch1", "batch2", "batch3", "grid-t30", "grid-t15",
                   "strat-batch1", "strat-batch2"}

DIRS = ["batch1", "batch2", "batch3", "grid-t30", "grid-t15",
        "strat-batch1", "strat-batch2", "strat-big1", "strat-big2",
        "m1-t300", "m2-t300",
        "itc-regimes/tgf-plain", "itc-regimes/tgf-ra",
        "itc-regimes/tgspr-plain", "itc-regimes/tgspr-ra",
        "itc-regimes/lumsfal-plain", "itc-regimes/lumsfal-ra"]

DOM_MAP = [("prod", "production"), ("tgf", "tg-fal17"), ("tgspr", "tg-spr18"),
           ("lumsfal", "lums-fal17"), ("lums", "lums-spr18"), ("iku", "iku-fal17")]
DOMAINS = ["production", "tg-fal17", "tg-spr18", "lums-fal17", "lums-spr18", "iku-fal17"]


def domain_of(name):
    for p, d in DOM_MAP:
        if name.startswith(p + "-") or name == p:
            return d
    return "production"


def load_all():
    runs, _ = load_runs([os.path.join(TRAJ, d) for d in DIRS])
    out = []
    for r in runs:
        d = os.path.dirname(r["path"])
        regime = 0 if os.path.basename(d) in FULL_POWER_DIRS else 1
        budget = r["rows"][-1]["elapsed_ms"] / 1000.0
        out.append({**r, "domain": domain_of(r["name"]),
                    "regime": regime, "budget": budget})
    return out


def build_batch(runs, t_of, K):
    """t_of: dict name->t_s. Returns X (n,K,F), ctx (n,3), resid, base, best."""
    Xs, ctx, resid, base, best = [], [], [], [], []
    for r in runs:
        t = t_of[r["name"]]
        f = prefix_features(r["rows"], t)
        b = f["base"]
        Xs.append(resample_seq(r["rows"], 0, t * 1000, K, b))
        ctx.append([DOMAINS.index(r["domain"]), r["regime"],
                    min(r["budget"], 600.0) / 600.0])
        resid.append((r["final_score"] - f["best_at_t"]) / b)
        base.append(b)
        best.append(f["best_at_t"])
    return (np.stack(Xs), np.array(ctx), np.array(resid),
            np.array(base), np.array(best))


def build_future(runs, t_of, K):
    Xs = []
    for r in runs:
        t = t_of[r["name"]]
        base = max(1.0, float(prefix_features(r["rows"], 0)["base"]))
        Xs.append(resample_seq(r["rows"], t * 1000, 1e12, K, base))
    return np.stack(Xs)


def make_model(K=48, d=128, nlayers=3, nheads=4, nfeat=6, seed=0):
    import torch
    from torch import nn
    torch.manual_seed(seed)

    class WM2(nn.Module):
        def __init__(self):
            super().__init__()
            self.proj = nn.Linear(nfeat, d)
            self.dom = nn.Embedding(len(DOMAINS), d)
            self.reg = nn.Embedding(2, d)
            self.bud = nn.Linear(1, d)
            layer = nn.TransformerEncoderLayer(d, nheads, dim_feedforward=2 * d,
                                               dropout=0.0, batch_first=True,
                                               norm_first=True)
            self.enc = nn.TransformerEncoder(layer, nlayers)
            self.pred = nn.Sequential(nn.Linear(d, d), nn.ReLU(), nn.Linear(d, d))
            self.value = nn.Sequential(nn.Linear(d, d), nn.ReLU(), nn.Linear(d, 1))

        def encode(self, x, ctx):
            # ctx: (B,3) float — col0 domain idx, col1 regime idx, col2 budget frac
            h = self.proj(x) + self.dom(ctx[:, 0].long())[:, None, :] \
                + self.reg(ctx[:, 1].long())[:, None, :] + self.bud(ctx[:, 2:3])[:, None, :]
            return self.enc(h).mean(dim=1)

        def forward(self, x, ctx):
            z = self.encode(x, ctx)
            return self.pred(z), self.value(z).squeeze(-1)

    return WM2()


def train(runs, epochs, K, jepa_w, seed=0, log_every=20):
    import torch
    net = make_model(K=K, seed=seed)
    teacher = make_model(K=K, seed=seed)
    teacher.load_state_dict(net.state_dict())
    for p in teacher.parameters():
        p.requires_grad_(False)
    opt = torch.optim.Adam(net.parameters(), lr=2e-3)
    rng = np.random.default_rng(seed)
    for ep in range(epochs):
        net.train()
        opt.zero_grad()
        t_of = {r["name"]: float(rng.uniform(5, max(6, 0.9 * r["budget"])))
                for r in runs}
        X, ctx, resid, base, best = build_batch(runs, t_of, K)
        Xf = build_future(runs, t_of, K)
        Xt = torch.tensor(X, dtype=torch.float32)
        ctx_t = torch.tensor(ctx, dtype=torch.float32)
        rt = torch.tensor(resid, dtype=torch.float32)
        pz, val = net(Xt, ctx_t)
        with torch.no_grad():
            tz = teacher.encode(torch.tensor(Xf, dtype=torch.float32), ctx_t)
        loss = torch.mean((val - rt) ** 2) + jepa_w * torch.mean((pz - tz) ** 2)
        loss.backward()
        opt.step()
        with torch.no_grad():
            for tp, p in zip(teacher.parameters(), net.parameters()):
                tp.mul_(0.99).add_(p, alpha=0.01)
        if log_every and (ep + 1) % log_every == 0:
            with torch.no_grad():
                print(f"    ep {ep+1}/{epochs} loss={loss.item():.4f}")
    return net


def eval_runs(net, runs, t, K):
    import torch
    t_of = {r["name"]: t for r in runs}
    X, ctx, resid, base, best = build_batch(runs, t_of, K)
    ctx_t = torch.tensor(ctx, dtype=torch.float32)
    net.eval()
    with torch.no_grad():
        _, v = net(torch.tensor(X, dtype=torch.float32), ctx_t)
    pred = best + v.numpy() * base
    return pred, np.array([r["final_score"] for r in runs]), best


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("mode", choices=["smoke", "continuity", "loio", "ablation"])
    ap.add_argument("--epochs", type=int, default=60)
    ap.add_argument("--K", type=int, default=48)
    ap.add_argument("--jepa-w", type=float, default=0.5)
    args = ap.parse_args()

    runs = load_all()
    print(f"loaded {len(runs)} complete trajectories")
    from collections import Counter
    print("  by domain:", dict(Counter(r["domain"] for r in runs)))
    print("  by regime:", dict(Counter("full" if r["regime"] == 0 else "low" for r in runs)))

    if args.mode == "smoke":
        sub = [r for r in runs if r["domain"] == "production" and 55 < r["budget"] < 65][:30]
        net = train(sub, epochs=10, K=args.K, jepa_w=args.jepa_w, log_every=5)
        pred, fin, best = eval_runs(net, sub, 10, args.K)
        print(f"smoke: train-domain Spearman(pred, final)@10s = {spearman(pred, fin):+.3f} "
              f"(naive best@t = {spearman(best, fin):+.3f})")
        return

    if args.mode == "continuity":
        sub = [r for r in runs if r["domain"] == "production" and 55 < r["budget"] < 65]
        print(f"continuity: LOO over {len(sub)} prod-60s runs")
        for t in (5, 10, 20, 30):
            sp_pred, sp_naive = [], []
            for i in range(len(sub)):
                tr = [r for j, r in enumerate(sub) if j != i]
                te = [sub[i]]
                net = train(tr, epochs=args.epochs, K=args.K, jepa_w=args.jepa_w)
                pred, fin, best = eval_runs(net, te, t, args.K)
                sp_pred.append((pred[0], fin[0]))
            preds = np.array([p for p, _ in sp_pred]); fins = np.array([f for _, f in sp_pred])
            # naive: need best@t per run
            naives = np.array([prefix_features(r["rows"], t)["best_at_t"] for r in sub])
            print(f"  t={t:>2}s: v2 LOO Spearman = {spearman(preds, fins):+.3f}   "
                  f"naive best@t = {spearman(naives, fins):+.3f}")
        return

    # loio / ablation
    domains = ["production", "tg-fal17", "tg-spr18", "lums-fal17"]
    jw = 0.0 if args.mode == "ablation" else args.jepa_w
    print(f"{'ablation(jepa_w=0)' if args.mode=='ablation' else 'loio'} "
          f"jepa_w={jw}, epochs={args.epochs}")
    for held in domains:
        tr = [r for r in runs if r["domain"] != held]
        te = [r for r in runs if r["domain"] == held]
        if len(te) < 3:
            print(f"  {held:>11}: skipped (n={len(te)})")
            continue
        net = train(tr, epochs=args.epochs, K=args.K, jepa_w=jw)
        for t in (10, 30):
            tes = [r for r in te if r["budget"] > t + 5]
            if len(tes) < 3:
                continue
            pred, fin, best = eval_runs(net, tes, t, args.K)
            print(f"  {held:>11} t={t:>2}s n={len(tes):>2}: v2 = {spearman(pred, fin):+.3f}   "
                  f"naive = {spearman(best, fin):+.3f}")


if __name__ == "__main__":
    main()
