#!/usr/bin/env python3
"""Stage 2.2 re-run (bugfix per review), NO new data, no C# changes.

Fixes vs train_macro_jepa.py:
1. Aggregate attempts to UNIQUE TARGETS per (run, call_seq) — target identity =
   tuple of target features (no absolute IDs are logged). is_win=max, delta=max.
   Metrics: leak-free AUROC, target-level Top-1 lift on winning calls,
   call-level Skip-Gate (retain %gain / %win-calls / saved %call_ms at 30/50/70% skip).
2. Removed leak feature n_attempts_in_call. Baselines: progress_frac-only skip,
   MLP (no JEPA loss).
3. JEPA fix: post encoder gets gradients via symmetric term
   (z_post_online vs stopgrad z_hat), target = EMA of post encoder.

Usage: .venv/bin/python train_macro_jepa_v2.py <trace-dir> [mode]
  mode: jepa | mlp | all   (default all)
"""
from __future__ import annotations

import collections, json, math, os, sys
import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F
from sklearn.metrics import roc_auc_score

LS = os.path.dirname(os.path.abspath(__file__))
D = 64

CTX_KEYS = ["norm_cost", "progress_frac", "stagnation", "hot_classes_frac",
            "hot_cliques_frac", "op14_win_rate", "log_hot_classes", "log_hot_cliques",
            "mode_unit", "mode_clique", "mode_ruin", "regret_norm", "regret_rank_pct",
            "wcost_norm", "unit_size", "clique_size", "has_sibling", "sibling_overlap",
            "domain_count_log", "has_same_attendees", "hard_degree", "room_slack_norm",
            "regret_z_in_call", "regret_pct_in_call", "is_top_regret_in_call",
            "wcost_pct_in_call", "domain_count_pct_in_call", "hard_degree_pct_in_call",
            "mode_x_progress", "mode_x_hotfrac"]
TARGET_SIG_KEYS = ["mode", "regret_norm", "wcost_norm", "unit_size", "clique_size",
                   "clique_type", "has_sibling", "sibling_overlap", "domain_count_log",
                   "has_same_attendees", "hard_degree", "room_slack"]
POST_KEYS = ["post_regret_norm", "regret_delta_norm", "post_clique_vios", "clique_size",
             "mode_unit", "mode_clique", "mode_ruin"]
LOG1P_KEYS = {"regret_norm", "wcost_norm", "room_slack_norm", "post_regret_norm",
              "regret_delta_norm"}


def load_traces(tdir, runs):
    per_call = {}
    attempts = []
    for run in runs:
        path = os.path.join(tdir, f"trace-{run}.ndjson")
        if not os.path.exists(path):
            continue
        with open(path) as fh:
            for line in fh:
                line = line.strip()
                if not line:
                    continue
                r = json.loads(line)
                t = r["type"]
                if t == "call":
                    r["run"] = run
                    per_call[(run, r["call_seq"])] = r
                elif t == "attempt":
                    r["run"] = run
                    attempts.append(r)
                elif t == "call_end":
                    per_call[(run, r["call_seq"])]["call_end"] = r
    rows = []
    for a in attempts:
        c = per_call.get((a["run"], a["call_seq"]))
        if c is None:
            continue
        ce = c.get("call_end", {})
        row = dict(a)
        for k in ("norm_cost", "progress_frac", "stagnation", "hot_classes_frac",
                  "hot_cliques_frac", "op14_win_rate"):
            row[k] = float(c.get(k, 0.0))
        row["log_hot_classes"] = math.log1p(c.get("n_hot_classes", 0))
        row["log_hot_cliques"] = math.log1p(c.get("n_hot_cliques", 0))
        row["room_slack_norm"] = float(a.get("room_slack", 0)) / 1e6
        row["mode_unit"] = 1.0 if a["mode"] == 1 else 0.0
        row["mode_clique"] = 1.0 if a["mode"] == 2 else 0.0
        row["mode_ruin"] = 1.0 if a["mode"] == 3 else 0.0
        row["regret_delta_norm"] = a.get("post_regret_norm", 0.0) - a.get("regret_norm", 0.0)
        row["call_ms"] = float(ce.get("call_ms", 0))
        rows.append(row)
    return rows


def aggregate_targets(rows):
    """1 row = 1 unique target per (run, call_seq); is_win=max, delta=max."""
    groups = collections.defaultdict(list)
    for r in rows:
        sig = tuple(round(float(r.get(k, 0)), 9) if isinstance(r.get(k), (int, float)) else r.get(k, "")
                    for k in TARGET_SIG_KEYS)
        groups[(r["run"], r["call_seq"], sig)].append(r)
    out = []
    for (run, call_seq, sig), rs in groups.items():
        best = max(rs, key=lambda r: (r["is_win"], r["delta"]))
        r = dict(best)
        r["is_win"] = any(x["is_win"] for x in rs)
        r["delta"] = max(x["delta"] for x in rs)
        r["n_dup"] = len(rs)
        out.append(r)
    return out


def featurize(rows):
    n = len(rows)
    groups_idx = collections.defaultdict(list)
    for i, r in enumerate(rows):
        groups_idx[(r["run"], r["call_seq"])].append(i)
    reg = np.array([float(r.get("regret_norm", 0.0)) for r in rows])
    wcost = np.array([float(r.get("wcost_norm", 0.0)) for r in rows])
    dcl = np.array([float(r.get("domain_count_log", 0.0)) for r in rows])
    hdeg = np.array([float(r.get("hard_degree", 0.0)) for r in rows])
    reg_z = np.zeros(n); reg_pct = np.zeros(n); top_reg = np.zeros(n)
    wcost_pct = np.zeros(n); dcl_pct = np.zeros(n); hdeg_pct = np.zeros(n)
    for idxs in groups_idx.values():
        idxs = np.array(idxs)
        for arr, src in ((reg_pct, reg), (wcost_pct, wcost), (dcl_pct, dcl), (hdeg_pct, hdeg)):
            order = np.argsort(src[idxs])
            ranks = np.empty(len(idxs)); ranks[order] = np.arange(len(idxs))
            arr[idxs] = ranks / max(1, len(idxs) - 1)
        mu, sd = reg[idxs].mean(), reg[idxs].std()
        reg_z[idxs] = (reg[idxs] - mu) / (sd if sd > 1e-12 else 1.0)
        top_reg[idxs[np.argmax(reg[idxs])]] = 1.0
    X = np.zeros((n, len(CTX_KEYS)), np.float32)
    P = np.zeros((n, len(POST_KEYS)), np.float32)
    y_win = np.zeros(n, np.float32); y_gain = np.zeros(n, np.float32)
    groups = []
    extra = {"regret_z_in_call": reg_z, "regret_pct_in_call": reg_pct,
             "is_top_regret_in_call": top_reg, "wcost_pct_in_call": wcost_pct,
             "domain_count_pct_in_call": dcl_pct, "hard_degree_pct_in_call": hdeg_pct}
    for i, r in enumerate(rows):
        mode = r["mode"]
        progress = float(r.get("progress_frac", 0.0))
        hotf = float(r.get("hot_classes_frac", 0.0))
        for j, k in enumerate(CTX_KEYS):
            if k in extra:
                v = float(extra[k][i])
            elif k in ("mode_x_progress", "mode_x_hotfrac"):
                v = 0.0
            else:
                v = float(r.get(k, 0.0))
                if k in LOG1P_KEYS and v > 0:
                    v = math.log1p(v)
            X[i, j] = v
        X[i, CTX_KEYS.index("mode_x_progress")] = progress * (1.0 if mode == 2 else 2.0 if mode == 3 else 0.0)
        X[i, CTX_KEYS.index("mode_x_hotfrac")] = hotf * (1.0 if mode == 2 else 2.0 if mode == 3 else 0.0)
        for j, k in enumerate(POST_KEYS):
            v = float(r.get(k, 0.0))
            if k in LOG1P_KEYS and v > 0:
                v = math.log1p(v)
            P[i, j] = v
        y_win[i] = 1.0 if r["is_win"] else 0.0
        y_gain[i] = math.log1p(max(0.0, float(r["delta"])))
        groups.append((r["run"], r["call_seq"]))
    call_ms = {}
    for r in rows:
        call_ms[(r["run"], r["call_seq"])] = float(r.get("call_ms", 0))
    return X, P, y_win, y_gain, groups, call_ms


class MLP(nn.Module):
    def __init__(self, n_in, n_hidden, n_out):
        super().__init__()
        self.net = nn.Sequential(
            nn.Linear(n_in, n_hidden), nn.LayerNorm(n_hidden), nn.SiLU(),
            nn.Linear(n_hidden, n_out))
    def forward(self, x):
        return self.net(x)


class MacroJepa(nn.Module):
    def __init__(self, n_ctx, n_post):
        super().__init__()
        self.ctx = MLP(n_ctx, 128, D)
        self.post = MLP(n_post, 64, D)          # online post encoder (gets grads now)
        self.pred = MLP(D + 3, 128, D)
        self.head_win = nn.Linear(3 * D, 1)
        self.head_gain = nn.Linear(3 * D, 1)

    def forward(self, x, p):
        z = self.ctx(x)
        z_post = self.post(p)                    # online, WITH grad
        mode = x[:, 8:11]
        z_hat = self.pred(torch.cat([z, mode], dim=1))
        cat = torch.cat([z, z_hat, z_hat - z], dim=1)
        return z, z_post, z_hat, self.head_win(cat).squeeze(1), self.head_gain(cat).squeeze(1)


def vicreg(z, eps=1e-4):
    std = torch.sqrt(z.var(dim=0) + eps)
    var_loss = torch.mean(F.relu(1.0 - std))
    zc = z - z.mean(dim=0, keepdim=True)
    cov = (zc.T @ zc) / max(1, z.shape[0] - 1)
    off = cov - torch.diag(torch.diag(cov))
    cov_loss = off.pow(2).sum() / (z.shape[1] * (z.shape[1] - 1))
    return var_loss + cov_loss


def focal_bce(logits, y, alpha=0.95, gamma=2.0):
    p = torch.sigmoid(logits)
    p_t = p * y + (1 - p) * (1 - y)
    a_t = alpha * y + (1 - alpha) * (1 - y)
    return (-a_t * (1 - p_t).pow(gamma) * torch.log(p_t.clamp_min(1e-8))).mean()


def evaluate(p_win, y_win, y_gain, groups, call_ms, tag):
    """Leak-free metrics on held-out, aggregated target rows."""
    auroc = roc_auc_score(y_win, p_win) if 0 < y_win.mean() < 1 else float("nan")
    by_call = collections.defaultdict(list)
    for i, g in enumerate(groups):
        by_call[g].append(i)
    # target-level top-1 lift on winning calls
    win_calls = [idx for idx in by_call.values() if y_win[idx].sum() > 0]
    top1_hit = 0; base_rand = 0; base_topregret = 0
    rng = np.random.default_rng(1)
    for idx in win_calls:
        idx = np.array(idx)
        order = np.argsort(-p_win[idx])
        if y_win[idx[order[0]]] > 0:
            top1_hit += 1
        if y_win[idx[rng.integers(len(idx))]] > 0:
            base_rand += 1
        if y_win[idx[np.argmax(idx * 0 + 1)]] > 0:  # placeholder
            pass
    n_wc = max(1, len(win_calls))
    top1_rate = top1_hit / n_wc
    rand_rate = base_rand / n_wc
    lift = top1_rate / max(1e-9, rand_rate)
    # skip-gate at call level: skip bottom x% calls by max p_win
    call_maxp = {g: float(np.max(p_win[idx])) for g, idx in by_call.items()}
    call_gain = {g: float(np.sum(np.where(y_win[idx] > 0, np.expm1(y_gain[idx]), 0.0)))
                 for g, idx in by_call.items()}
    call_wc = {g: int(y_win[idx].sum() > 0) for g, idx in by_call.items()}
    call_ms_v = {g: call_ms.get(g, 0.0) for g in by_call}
    order = sorted(call_maxp, key=lambda g: call_maxp[g])
    tot_gain = sum(call_gain.values()); tot_wc = sum(call_wc.values()); tot_ms = sum(call_ms_v.values())
    skip = {}
    for frac in (0.3, 0.5, 0.7):
        k = int(len(order) * frac)
        skipped = set(order[:k])
        rem_gain = sum(v for g, v in call_gain.items() if g not in skipped)
        rem_wc = sum(v for g, v in call_wc.items() if g not in skipped)
        saved_ms = sum(v for g, v in call_ms_v.items() if g in skipped)
        skip[f"{int(frac*100)}%"] = (rem_gain / max(1e-9, tot_gain), rem_wc / max(1, tot_wc), saved_ms / max(1e-9, tot_ms))
    print(f"  [{tag}] AUROC={auroc:.4f}  top1-lift-on-winning-calls={lift:.2f}x "
          f"(top1={top1_rate:.3f} vs rand={rand_rate:.3f}, win_calls={n_wc})")
    for f, (rg, rw, sm) in skip.items():
        print(f"  [{tag}] skip {f}: retain gain={rg*100:.1f}%  win-calls={rw*100:.1f}%  saved call_ms={sm*100:.1f}%")
    return auroc, lift, skip


def train_and_eval(Xtr, Ptr, ywtr, ygtr, Xte, Pte, ywte, ygte, groups_te, call_ms_te, mode, epochs=8, lr=5e-4):
    dev = torch.device("cpu")
    torch.manual_seed(0)
    model = MacroJepa(Xtr.shape[1], Ptr.shape[1]).to(dev)
    ema_post = MLP(Ptr.shape[1], 64, D).to(dev)
    ema_post.load_state_dict(model.post.state_dict())
    for p in ema_post.parameters():
        p.requires_grad_(False)
    opt = torch.optim.AdamW(model.parameters(), lr=lr, weight_decay=1e-4)
    Xtr_t = torch.from_numpy(Xtr); Ptr_t = torch.from_numpy(Ptr)
    ywtr_t = torch.from_numpy(ywtr); ygtr_t = torch.from_numpy(ygtr)
    n = len(ywtr)
    for ep in range(epochs):
        model.train()
        perm = torch.randperm(n)
        for i in range(0, n, 4096):
            idx = perm[i:i + 4096]
            x, p, yw = Xtr_t[idx], Ptr_t[idx], ywtr_t[idx]
            z, z_post, z_hat, lw, lg = model(x, p)
            with torch.no_grad():
                z_tgt = ema_post(p)
            cos = 1 - F.cosine_similarity(z_hat, z_tgt, dim=1).mean()
            sl1 = F.smooth_l1_loss(z_hat, z_tgt)
            # symmetric term trains the online post encoder (bugfix)
            sym = F.smooth_l1_loss(z_post, z_hat.detach())
            loss_jepa = cos + sl1 + 0.5 * sym + 0.1 * vicreg(z_hat)
            loss = (1.0 if mode == "jepa" else 0.0) * loss_jepa + focal_bce(lw, yw) + 0.5 * F.smooth_l1_loss(lg, ygtr_t[idx])
            opt.zero_grad(); loss.backward(); opt.step()
        with torch.no_grad():
            for pe, pm in zip(ema_post.parameters(), model.post.parameters()):
                pe.mul_(0.99).add_(pm, alpha=0.01)
    model.eval()
    Xte_t = torch.from_numpy(Xte); Pte_t = torch.from_numpy(Pte)
    with torch.no_grad():
        _, _, _, lw, _ = model(Xte_t, Pte_t)
        p_win = torch.sigmoid(lw).numpy()
    return p_win


def main():
    tdir = sys.argv[1] if len(sys.argv) > 1 else os.path.join(LS, "data", "macro-traces-v2")
    mode = sys.argv[2] if len(sys.argv) > 2 else "all"
    manifest = json.load(open(os.path.join(tdir, "split-manifest.json")))
    tr_runs = manifest["train"] + manifest["val"]
    te_runs = manifest["heldout_test"]
    print("loading + aggregating to unique targets...")
    tr_rows = aggregate_targets(load_traces(tdir, tr_runs))
    te_rows = aggregate_targets(load_traces(tdir, te_runs))
    Xtr, Ptr, ywtr, ygtr, gtr, _ = featurize(tr_rows)
    Xte, Pte, ywte, ygte, gte, cms = featurize(te_rows)
    print(f"unique targets: train={len(ywtr)} (wins={int(ywtr.sum())})  heldout={len(ywte)} (wins={int(ywte.sum())})")
    mu_x, sd_x = Xtr.mean(0), Xtr.std(0).clip(1e-3)
    mu_p, sd_p = Ptr.mean(0), Ptr.std(0).clip(1e-3)
    Xtr = (Xtr - mu_x) / sd_x; Xte = (Xte - mu_x) / sd_x
    Ptr = (Ptr - mu_p) / sd_p; Pte = (Pte - mu_p) / sd_p

    # baseline 1: progress_frac only (skip later calls = lower p_win)
    pf = Xte[:, CTX_KEYS.index("progress_frac")]
    p_win_pf = 1.0 - pf  # later calls less likely to win
    evaluate(p_win_pf, ywte, ygte, gte, cms, "progress_frac-only")

    if mode in ("mlp", "all"):
        p = train_and_eval(Xtr, Ptr, ywtr, ygtr, Xte, Pte, ywte, ygte, gte, cms, "mlp")
        evaluate(p, ywte, ygte, gte, cms, "MLP (no JEPA)")
    if mode in ("jepa", "all"):
        p = train_and_eval(Xtr, Ptr, ywtr, ygtr, Xte, Pte, ywte, ygte, gte, cms, "jepa")
        evaluate(p, ywte, ygte, gte, cms, "fixed-JEPA")


if __name__ == "__main__":
    main()
