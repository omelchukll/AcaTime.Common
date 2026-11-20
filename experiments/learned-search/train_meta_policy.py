#!/usr/bin/env python3
"""Jev-style meta-policy over strategic actions, conditioned on the JEPA
trajectory latent (stage 2, option 2).

Data: runs collected with STRATEGIC=1 (see collect_trajectories.sh):
  <dir>/traj-<name>.jsonl                     live trajectory (100 ms samples)
  <dir>/snap-<name>/action-decisions-*.jsonl  one row per checkpoint (state card)
  <dir>/snap-<name>/action-transitions-*.jsonl per (checkpoint, action, repeat)

Task: at each checkpoint, choose one strategic action. Label per action =
mean recovery_best_gain over repeats (long-horizon, normalized by base score).

Policies (LOO over runs):
  continue        always continue (baseline)
  best-fixed      best single fixed action on train folds
  hgb             HGB value model on handcrafted state features (replicates
                  the portfolio-gate policy that failed to capture the gap)
  jepa-value      tiny transformer encoder over the trajectory prefix at the
                  checkpoint + per-action value head (the Jev-JEPA policy)
  oracle          per-state best measured action (upper bound)

Metric: mean over held-out checkpoints of (gain(chosen) - gain(continue)),
in percent of base score; plus win count vs continue per run.

usage:
  .venv/bin/python train_meta_policy.py --dir data/trajectories/strat-batch1 \
      [--dir ...] --epochs 30
"""
import argparse
import glob
import json
import os
import sys

import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from analyze_trajectories import spearman  # noqa: E402
from train_world_model import prefix_features, resample_seq  # noqa: E402


def load_checkpoints(dirs):
    """Return list of runs: {name, traj rows, checkpoints: [{state, actions:{type:gain}}]}."""
    runs = []
    for d in dirs:
        for traj in sorted(glob.glob(os.path.join(d, "traj-*.jsonl"))):
            name = os.path.basename(traj)[len("traj-"):-len(".jsonl")]
            rows = [json.loads(l) for l in open(traj) if l.strip()]
            if not any(r.get("final") for r in rows):
                continue  # interrupted run
            rows = [r for r in rows if not r.get("final")]
            dec_files = glob.glob(os.path.join(d, f"snap-{name}", "action-decisions-*.jsonl"))
            trn_files = glob.glob(os.path.join(d, f"snap-{name}", "action-transitions-*.jsonl"))
            if not dec_files or not trn_files:
                continue
            decisions = [json.loads(l) for f in dec_files for l in open(f) if l.strip()]
            transitions = [json.loads(l) for f in trn_files for l in open(f) if l.strip()]
            # per (snapshot_id, action.type): mean recovery_best_gain over repeats
            labels = {}
            for t in transitions:
                key = (t["snapshot_id"], t["action"]["type"])
                g = t.get("recovery_best_gain")
                if g is None or g == 0:
                    g = t.get("best_gain", 0)
                labels.setdefault(key, []).append(g)
            labels = {k: float(np.mean(v)) for k, v in labels.items()}
            checkpoints = []
            for dec in decisions:
                st = dec["state"]
                acts = {}
                for (sid, atype), g in labels.items():
                    if sid == dec["snapshot_id"]:
                        acts[atype] = g
                if acts:
                    checkpoints.append({"state": st, "actions": acts})
            if checkpoints:
                runs.append({"name": name, "tag": name.split("-s")[0],
                             "rows": rows, "checkpoints": checkpoints})
    return runs


def state_features(st):
    base = max(1.0, float(st.get("base_score") or 1))
    return {
        "score/base": st["score"] / base,
        "best/base": st["best_score"] / base,
        "gain/base": (st["best_score"] - st.get("base_score", st["best_score"])) / base,
        "stagnation": min(st.get("stagnation", 0), 500) / 500.0,
        "elapsed_frac": st.get("elapsed_ms", 0) / 60000.0,
        "remaining_frac": st.get("remaining_ms", 0) / 60000.0,
        "iteration": min(st.get("iteration", 0), 100000) / 100000.0,
        "base": base,
    }


HFEAT = ["score/base", "best/base", "gain/base", "stagnation",
         "elapsed_frac", "remaining_frac", "iteration"]


def build_xy(runs, K=24):
    """Flatten to per-checkpoint samples: X_seq (n,K,6), X_hand (n,H), A (n,n_actions),
    Y (n,n_actions) normalized gains, groups (run idx), base."""
    all_actions = sorted({a for r in runs for c in r["checkpoints"] for a in c["actions"]})
    aidx = {a: i for i, a in enumerate(all_actions)}
    Xs, Xh, A, Y, G, B = [], [], [], [], [], []
    for gi, r in enumerate(runs):
        for c in r["checkpoints"]:
            st = c["state"]
            base = max(1.0, float(st.get("base_score") or 1))
            t_ms = st.get("elapsed_ms", 0)
            seq = resample_seq(r["rows"], 0, t_ms, K, base)
            hf = state_features(st)
            Xs.append(seq)
            Xh.append([hf[k] for k in HFEAT])
            B.append(base)
            a = np.zeros(len(all_actions))
            y = np.zeros(len(all_actions))
            for atype, g in c["actions"].items():
                a[aidx[atype]] = 1.0
                y[aidx[atype]] = g / base * 100.0  # percent of base
            A.append(a)
            Y.append(y)
            G.append(gi)
    return (np.stack(Xs), np.array(Xh), np.stack(A), np.array(Y),
            np.array(G), np.array(B), all_actions)


def eval_policy(chosen, Y, G, continue_idx, n_runs):
    """chosen: (n,) action index per checkpoint. Returns per-run delta vs continue."""
    deltas = []
    for gi in range(n_runs):
        m = G == gi
        if not m.any():
            continue
        d = Y[m, chosen[m]] - Y[m, continue_idx]
        deltas.append(float(np.mean(d)))
    return np.array(deltas)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--dir", required=True, nargs="+")
    ap.add_argument("--K", type=int, default=24)
    ap.add_argument("--epochs", type=int, default=30)
    ap.add_argument("--d-model", type=int, default=64)
    args = ap.parse_args()

    import torch
    from torch import nn
    from sklearn.ensemble import HistGradientBoostingRegressor

    runs = load_checkpoints(args.dir)
    print(f"runs with strategic checkpoints: {len(runs)}")
    if len(runs) < 4:
        print("not enough runs")
        sys.exit(1)
    n_ck = sum(len(r["checkpoints"]) for r in runs)
    print(f"checkpoints: {n_ck}")

    Xs, Xh, A, Y, G, B, actions = build_xy(runs, args.K)
    n_runs = len(runs)
    ci = actions.index("continue") if "continue" in actions else 0
    print(f"actions: {actions}")

    oracle = eval_policy(np.argmax(Y, axis=1), Y, G, ci, n_runs)
    cont = eval_policy(np.full(len(Y), ci), Y, G, ci, n_runs)
    # best fixed action per train fold (LOO)
    fixed_chosen = np.zeros(len(Y), dtype=int)
    for gi in range(n_runs):
        tr = G != gi
        gain_over_cont = Y[tr] - Y[tr][:, [ci]]
        fixed_chosen[~tr] = int(np.argmax(np.mean(gain_over_cont, axis=0)))
    fixed = eval_policy(fixed_chosen, Y, G, ci, n_runs)

    # HGB per-action value on handcrafted features: train one regressor on
    # (handfeat + action one-hot) -> gain; LOO
    nA = len(actions)
    XhA = np.hstack([Xh, A])
    hgb_chosen = np.zeros(len(Y), dtype=int)
    for gi in range(n_runs):
        tr = G != gi
        te = ~tr
        # multi-output: train one HGB per action
        preds = np.zeros((te.sum(), nA))
        for a in range(nA):
            m = tr & (A[:, a] == 1)
            if m.sum() < 3:
                preds[:, a] = Y[tr, a].mean() if tr.any() else 0
                continue
            clf = HistGradientBoostingRegressor(max_iter=60, learning_rate=0.05, random_state=0)
            clf.fit(XhA[m], Y[m, a])
            preds[:, a] = clf.predict(XhA[te])
        hgb_chosen[te] = np.argmax(preds, axis=1)
    hgb = eval_policy(hgb_chosen, Y, G, ci, n_runs)

    # JEPA-latent action-value policy: transformer over prefix seq, action
    # one-hot appended to pooled latent, value head per action; LOO.
    # Variant "jepa-pre": encoder pretrained on all runs' trajectories with a
    # JEPA latent loss (predict future-segment latent via EMA teacher) before
    # the per-fold head training — the actual Jev-on-JEPA stack.
    d, K = args.d_model, args.K

    class Net(nn.Module):
        def __init__(self):
            super().__init__()
            self.proj = nn.Linear(6, d)
            layer = nn.TransformerEncoderLayer(d, 4, dim_feedforward=2 * d,
                                               dropout=0.0, batch_first=True,
                                               norm_first=True)
            self.enc = nn.TransformerEncoder(layer, 2)
            self.pred = nn.Sequential(nn.Linear(d, d), nn.ReLU(), nn.Linear(d, d))
            self.head = nn.Sequential(nn.Linear(d + nA, d), nn.ReLU(), nn.Linear(d, nA))

        def encode(self, x):
            return self.enc(self.proj(x)).mean(dim=1)

        def forward(self, x, a):
            z = self.encode(x)
            return self.head(torch.cat([z, a], dim=1))

    def make_net(seed=0):
        torch.manual_seed(seed)
        return Net()

    # phase A: JEPA pretraining of the encoder on all runs' trajectories
    # (prefix at each checkpoint -> future segment latent, EMA teacher)
    pre_net = make_net(0)
    teacher = make_net(0)
    teacher.load_state_dict(pre_net.state_dict())
    for p in teacher.parameters():
        p.requires_grad_(False)
    pre_opt = torch.optim.Adam(pre_net.parameters(), lr=3e-3)
    # build (prefix, future) pairs per checkpoint: split each run's trajectory
    # at the checkpoint's elapsed_ms
    pf, ff = [], []
    for r in runs:
        base = None
        for c in r["checkpoints"]:
            st = c["state"]
            b = max(1.0, float(st.get("base_score") or 1))
            t_ms = st.get("elapsed_ms", 0)
            pf.append(resample_seq(r["rows"], 0, t_ms, K, b))
            ff.append(resample_seq(r["rows"], t_ms, 1e12, K, b))
    PF = torch.tensor(np.stack(pf), dtype=torch.float32)
    FF = torch.tensor(np.stack(ff), dtype=torch.float32)
    for ep in range(args.epochs):
        pre_net.train()
        pre_opt.zero_grad()
        z = pre_net.encode(PF)
        pz = pre_net.pred(z)
        with torch.no_grad():
            tz = teacher.encode(FF)
        loss = torch.mean((pz - tz) ** 2)
        loss.backward()
        pre_opt.step()
        with torch.no_grad():
            for tp, p in zip(teacher.parameters(), pre_net.parameters()):
                tp.mul_(0.99).add_(p, alpha=0.01)

    def run_loo(pretrained):
        chosen = np.zeros(len(Y), dtype=int)
        for gi in range(n_runs):
            tr = G != gi
            te = ~tr
            net = make_net(0)
            if pretrained:
                net.load_state_dict(pre_net.state_dict())
            opt = torch.optim.Adam(net.parameters(), lr=3e-3)
            Xt = torch.tensor(Xs[tr], dtype=torch.float32)
            At = torch.tensor(A[tr], dtype=torch.float32)
            Yt = torch.tensor(Y[tr], dtype=torch.float32)
            for ep in range(args.epochs):
                net.train()
                opt.zero_grad()
                loss = torch.mean((net(Xt, At) - Yt) ** 2)
                loss.backward()
                opt.step()
            net.eval()
            with torch.no_grad():
                pred = net(torch.tensor(Xs[te], dtype=torch.float32),
                           torch.tensor(A[te], dtype=torch.float32)).numpy()
            chosen[te] = np.argmax(pred, axis=1)
        return eval_policy(chosen, Y, G, ci, n_runs)

    jepa = run_loo(pretrained=False)
    jepa_pre = run_loo(pretrained=True)

    def report(name, deltas):
        print(f"  {name:>12}: mean delta vs continue = {deltas.mean():+.3f} pp "
              f"(per-run: min {deltas.min():+.2f}, max {deltas.max():+.2f}, "
              f"wins {(deltas > 0).sum()}/{len(deltas)})")

    print(f"\nLOO over {n_runs} runs, {n_ck} checkpoints (pp of base score):")
    print(f"  oracle (per-state best action): {oracle.mean():+.3f} pp")
    report("continue", cont)
    report("best-fixed", fixed)
    report("hgb", hgb)
    report("jepa-value", jepa)
    report("jepa-pre", jepa_pre)


if __name__ == "__main__":
    main()
