#!/usr/bin/env python3
"""Train the v1-style world model at a fixed probe horizon and export portable
weights for the C# restart-if-bad hook.

Trains on all production 60 s full-power runs (batch1-3), horizon t=10 s,
v1 architecture (K=24 tokens, d=64, 2 layers, 4 heads, value head; JEPA
latent loss during training only). Exports:

  <out>.json         config + all weights + restart threshold + test vectors
  <out>.report.txt   LOO Spearman at t=10 for the record

The restart threshold = 35th percentile of predicted finals over the training
runs at t=10 (matches the offline restart-if-bad policy at q=0.35).

usage:
  .venv/bin/python export_world_model.py \
    --out experiments/learned-search/data/world_model_t10.json --epochs 40
"""
import argparse
import json
import os
import sys

import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from analyze_trajectories import load_runs, spearman  # noqa: E402
from train_world_model import prefix_features, resample_seq, make_jepa  # noqa: E402

LS = os.path.dirname(os.path.abspath(__file__))
TRAJ = os.path.join(LS, "data", "trajectories")


def prod_full_power():
    """All production runs collected at full power (15/30/60/300 s budgets)."""
    runs, _ = load_runs([os.path.join(TRAJ, d) for d in
                         ("batch1", "batch2", "batch3", "grid-t30", "grid-t15",
                          "t300-fp")])
    return [r for r in runs if r["tag"] in ("prod", "t300")]


def train_at(runs, t, K, epochs, jepa_w=0.5, seed=0, loo=False):
    import torch
    finals = np.array([r["final_score"] for r in runs], dtype=float)
    feats = [prefix_features(r["rows"], t) for r in runs]
    base = np.array([f["base"] for f in feats])
    b = np.array([f["best_at_t"] for f in feats])
    resid = (finals - b) / base
    Xs = np.stack([resample_seq(r["rows"], 0, t * 1000, K, f["base"])
                   for r, f in zip(runs, feats)])
    Xf = np.stack([resample_seq(r["rows"], t * 1000, 1e12, K, f["base"])
                   for r, f in zip(runs, feats)])
    Xt = torch.tensor(Xs, dtype=torch.float32)
    Xft = torch.tensor(Xf, dtype=torch.float32)
    yt = torch.tensor(resid, dtype=torch.float32)

    if loo:
        import train_world_model as twm
        pred = np.zeros(len(runs))
        for i in range(len(runs)):
            m = np.arange(len(runs)) != i
            twm.Xte_future = Xft[m]
            net, fp = make_jepa(K, epochs=epochs, seed=seed)
            v = fp(Xt[m], yt[m], Xt[i:i + 1])
            pred[i] = b[i] + v[0] * base[i]
        return pred, finals, b

    net, fp = make_jepa(K, epochs=epochs, jepa_w=jepa_w, seed=seed)
    # manual training loop identical to make_jepa's fit_predict but on all data
    import torch as th
    teacher = make_jepa(K, seed=seed)[0]
    teacher.load_state_dict(net.state_dict())
    for p in teacher.parameters():
        p.requires_grad_(False)
    opt = th.optim.Adam(net.parameters(), lr=3e-3)
    for ep in range(epochs):
        net.train()
        opt.zero_grad()
        pz, val = net(Xt)
        with th.no_grad():
            tz = teacher.encode(Xft)
        loss = th.mean((val - yt) ** 2) + jepa_w * th.mean((pz - tz) ** 2)
        loss.backward()
        opt.step()
        with th.no_grad():
            for tp, p in zip(teacher.parameters(), net.parameters()):
                tp.mul_(0.99).add_(p, alpha=0.01)
    net.eval()
    with th.no_grad():
        _, v = net(Xt)
    pred = b + v.numpy() * base
    return net, pred, finals, b


def export_weights(net, K, d, nlayers, nheads, nfeat):
    w = {}
    w["proj_w"] = net.proj.weight.detach().numpy().tolist()
    w["proj_b"] = net.proj.bias.detach().numpy().tolist()
    layers = []
    for layer in net.enc.layers:
        attn = layer.self_attn
        layers.append({
            "in_proj_w": attn.in_proj_weight.detach().numpy().tolist(),
            "in_proj_b": attn.in_proj_bias.detach().numpy().tolist(),
            "out_w": attn.out_proj.weight.detach().numpy().tolist(),
            "out_b": attn.out_proj.bias.detach().numpy().tolist(),
            "norm1_w": layer.norm1.weight.detach().numpy().tolist(),
            "norm1_b": layer.norm1.bias.detach().numpy().tolist(),
            "lin1_w": layer.linear1.weight.detach().numpy().tolist(),
            "lin1_b": layer.linear1.bias.detach().numpy().tolist(),
            "lin2_w": layer.linear2.weight.detach().numpy().tolist(),
            "lin2_b": layer.linear2.bias.detach().numpy().tolist(),
            "norm2_w": layer.norm2.weight.detach().numpy().tolist(),
            "norm2_b": layer.norm2.bias.detach().numpy().tolist(),
        })
    w["layers"] = layers
    w["val_lin1_w"] = net.value[0].weight.detach().numpy().tolist()
    w["val_lin1_b"] = net.value[0].bias.detach().numpy().tolist()
    w["val_lin2_w"] = net.value[2].weight.detach().numpy().tolist()
    w["val_lin2_b"] = net.value[2].bias.detach().numpy().tolist()
    return {
        "config": {"K": K, "d": d, "nlayers": nlayers, "nheads": nheads, "nfeat": nfeat,
                   "probe_s": 10.0, "act": "relu"},
        "weights": w,
    }


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", required=True)
    ap.add_argument("--epochs", type=int, default=40)
    ap.add_argument("--K", type=int, default=24)
    ap.add_argument("--t", type=float, default=10.0)
    args = ap.parse_args()

    runs = prod_full_power()
    print(f"training on {len(runs)} prod full-power runs (15/30/60s), "
          f"t={args.t}s, K={args.K}, epochs={args.epochs}")

    # LOO for the record
    pred_loo, finals, b = train_at(runs, args.t, args.K, epochs=args.epochs, loo=True)
    print(f"LOO Spearman(pred, final) @ t={args.t}s = {spearman(pred_loo, finals):+.3f} "
          f"(naive best@t = {spearman(b, finals):+.3f})")

    net, pred, finals, b = train_at(runs, args.t, args.K, epochs=args.epochs)
    threshold = float(np.quantile(pred, 0.35))
    print(f"deploy model: pred final @t={args.t}s mean={pred.mean():.0f}; "
          f"restart threshold (q=0.35, mixed budgets) = {threshold:.0f}")

    # per-budget restart thresholds (q=0.35 of predicted finals among runs
    # with that budget) — the live hook picks the one matching its TimeoutInSeconds
    Ts = np.array([r["rows"][-1]["elapsed_ms"] / 1000.0 for r in runs])
    thresholds = {}
    for budget in (15, 30, 60, 300):
        m = np.abs(Ts - budget) < 5
        if m.sum() >= 8:
            thresholds[str(budget)] = float(np.quantile(pred[m], 0.35))
            print(f"  threshold[{budget}s] = {thresholds[str(budget)]:.0f} (n={m.sum()})")
    # LOO restricted to 300 s runs: does the model rank at the horizon that matters?
    m300 = np.abs(Ts - 300) < 5
    if m300.sum() >= 8:
        pred_loo, _, _ = train_at(runs, args.t, args.K, epochs=args.epochs, loo=True)
        from analyze_trajectories import spearman as sp
        print(f"LOO Spearman @t={args.t}s on 300s runs (n={m300.sum()}): "
              f"{sp(pred_loo[m300], finals[m300]):+.3f} "
              f"(naive best@t {sp(b[m300], finals[m300]):+.3f})")

    payload = export_weights(net, args.K, 64, 2, 4, 6)
    payload["threshold"] = threshold
    payload["thresholds"] = thresholds
    payload["probe_s"] = args.t

    # test vectors: 3 runs' prefix rows + expected pred_final
    vecs = []
    for r in runs[:3]:
        rows = [x for x in r["rows"] if x["elapsed_ms"] <= args.t * 1000]
        f = prefix_features(r["rows"], args.t)
        T = r["rows"][-1]["elapsed_ms"]
        i = runs.index(r)
        vecs.append({
            "rows": [{k: x[k] for k in ("elapsed_ms", "score", "best_score", "stagnation")}
                     for x in rows],
            "base": f["base"], "T": T, "budget_s": T / 1000.0,
            "best_at_t": f["best_at_t"],
            "expected_pred_final": float(pred[i]),
        })
    payload["test_vectors"] = vecs

    os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
    with open(args.out, "w") as f:
        json.dump(payload, f)
    with open(args.out.replace(".json", ".report.txt"), "w") as f:
        f.write(f"LOO Spearman @ t={args.t}s: {spearman(pred_loo, finals):+.4f} "
                f"(naive {spearman(b, finals):+.4f})\nthreshold={threshold:.1f}\n")
    print("wrote", args.out, f"({os.path.getsize(args.out)//1024} KB)")


if __name__ == "__main__":
    main()
