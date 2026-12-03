#!/usr/bin/env python3
"""Stage 2.2: offline Macro-JEPA training + hard Go/No-Go gate on held-out tg-spr18.

Data: NDJSON macro traces from collect_macro_traces.sh (schema macro-lns-trace/1).
Per attempt: context features (global call state + target features) -> E_ctx -> z;
post-attempt target features -> E_post -> z' (EMA target, stop-grad);
predictor P([z, mode_onehot]) -> z_hat'; JEPA loss = cosine + smooth-L1 + VICReg.
Readout heads on [z, z_hat', z_hat'-z]: p_win (focal BCE), log_gain, log_ms.
Ranking score = p_win * expm1_clamped(log_gain) / max(1, exp(log_ms)).

Go/No-Go gate on HELD-OUT tg-spr18 (never trained on):
  1. AUROC(p_win, is_win) >= 0.72
  2. Top-3 lift >= 2.5x in realized win-rate AND gain/ms vs the per-call baseline
  3. no latent collapse (std of z_hat' healthy, not degenerate)

Usage: .venv/bin/python train_macro_jepa.py <trace-dir> [out-prefix]
"""
from __future__ import annotations

import glob, json, math, os, sys
import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F
from sklearn.metrics import roc_auc_score

LS = os.path.dirname(os.path.abspath(__file__))
D = 64
MODE_ONEHOT = 3
CLIQUE_TYPES = ["samedays", "sameroom", "samestart", "sametime", "sameweeks"]

CTX_KEYS = ["norm_cost", "progress_frac", "stagnation", "hot_classes_frac",
            "hot_cliques_frac", "op14_win_rate", "log_hot_classes", "log_hot_cliques",
            "mode_unit", "mode_clique", "mode_ruin", "regret_norm", "regret_rank_pct",
            "wcost_norm", "unit_size", "clique_size", "has_sibling", "sibling_overlap",
            "domain_count_log", "has_same_attendees", "hard_degree", "room_slack_norm",
            # within-call relative features (transfer across instances, unlike absolutes)
            "regret_z_in_call", "regret_pct_in_call", "is_top_regret_in_call",
            "wcost_pct_in_call", "domain_count_pct_in_call", "hard_degree_pct_in_call",
            "n_attempts_in_call",
            # mode x global-state interactions
            "mode_x_progress", "mode_x_hotfrac"]
POST_KEYS = ["post_regret_norm", "regret_delta_norm", "post_clique_vios", "clique_size",
             "mode_unit", "mode_clique", "mode_ruin"]
LOG1P_KEYS = {"regret_norm", "wcost_norm", "room_slack_norm", "post_regret_norm",
              "regret_delta_norm"}


def load_traces(tdir, runs):
    """Return dict of arrays for the given run names."""
    per_call = {}   # (run, call_seq) -> call record
    attempts = []   # rows
    for run in runs:
        path = os.path.join(tdir, f"trace-{run}.ndjson")
        if not os.path.exists(path):
            print(f"warn: missing {path}", file=sys.stderr)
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
        row["call_ms_per_attempt"] = ce.get("call_ms", 0) / max(1, ce.get("n_attempts", 1))
        rows.append(row)
    return rows


def featurize(rows):
    n = len(rows)
    # within-call aggregates (group by run+call_seq)
    import collections
    groups_idx = collections.defaultdict(list)
    for i, r in enumerate(rows):
        groups_idx[(r["run"], r["call_seq"])].append(i)
    reg = np.array([float(r.get("regret_norm", 0.0)) for r in rows])
    wcost = np.array([float(r.get("wcost_norm", 0.0)) for r in rows])
    dcl = np.array([float(r.get("domain_count_log", 0.0)) for r in rows])
    hdeg = np.array([float(r.get("hard_degree", 0.0)) for r in rows])
    reg_z = np.zeros(n); reg_pct = np.zeros(n); top_reg = np.zeros(n)
    wcost_pct = np.zeros(n); dcl_pct = np.zeros(n); hdeg_pct = np.zeros(n); n_att = np.zeros(n)
    for idxs in groups_idx.values():
        idxs = np.array(idxs)
        n_att[idxs] = len(idxs)
        for arr, src in ((reg_pct, reg), (wcost_pct, wcost), (dcl_pct, dcl), (hdeg_pct, hdeg)):
            order = np.argsort(src[idxs])
            ranks = np.empty(len(idxs)); ranks[order] = np.arange(len(idxs))
            arr[idxs] = ranks / max(1, len(idxs) - 1)
        mu, sd = reg[idxs].mean(), reg[idxs].std()
        reg_z[idxs] = (reg[idxs] - mu) / (sd if sd > 1e-12 else 1.0)
        top_reg[idxs[np.argmax(reg[idxs])]] = 1.0

    X = np.zeros((n, len(CTX_KEYS)), np.float32)
    P = np.zeros((n, len(POST_KEYS)), np.float32)
    y_win = np.zeros(n, np.float32)
    y_gain = np.zeros(n, np.float32)
    y_ms = np.zeros(n, np.float32)
    groups = []
    extra = {"regret_z_in_call": reg_z, "regret_pct_in_call": reg_pct,
             "is_top_regret_in_call": top_reg, "wcost_pct_in_call": wcost_pct,
             "domain_count_pct_in_call": dcl_pct, "hard_degree_pct_in_call": hdeg_pct,
             "n_attempts_in_call": n_att}
    for i, r in enumerate(rows):
        mode = r["mode"]
        progress = float(r.get("progress_frac", 0.0))
        hotf = float(r.get("hot_classes_frac", 0.0))
        for j, k in enumerate(CTX_KEYS):
            if k in extra:
                v = float(extra[k][i])
            elif k in ("mode_x_progress", "mode_x_hotfrac"):
                v = 0.0  # set properly below
            else:
                v = float(r.get(k, 0.0))
                if k in LOG1P_KEYS and v > 0:
                    v = math.log1p(v)
            X[i, j] = v
        # proper mode interactions (mode 1 = unit baseline)
        X[i, CTX_KEYS.index("mode_x_progress")] = progress * (1.0 if mode == 2 else 2.0 if mode == 3 else 0.0)
        X[i, CTX_KEYS.index("mode_x_hotfrac")] = hotf * (1.0 if mode == 2 else 2.0 if mode == 3 else 0.0)
        for j, k in enumerate(POST_KEYS):
            v = float(r.get(k, 0.0))
            if k in LOG1P_KEYS and v > 0:
                v = math.log1p(v)
            P[i, j] = v
        y_win[i] = 1.0 if r["is_win"] else 0.0
        y_gain[i] = math.log1p(max(0.0, float(r["delta"])))
        y_ms[i] = math.log1p(max(1.0, float(r["call_ms_per_attempt"])))
        groups.append((r["run"], r["call_seq"]))
    return X, P, y_win, y_gain, y_ms, groups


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
        self.post = MLP(n_post, 64, D)
        self.pred = MLP(D + MODE_ONEHOT, 128, D)
        self.head_win = nn.Linear(3 * D, 1)
        self.head_gain = nn.Linear(3 * D, 1)
        self.head_ms = nn.Linear(3 * D, 1)

    def forward(self, x, p):
        z = self.ctx(x)
        with torch.no_grad():
            z_t = self.post(p)
        mode = x[:, 8:11]
        z_hat = self.pred(torch.cat([z, mode], dim=1))
        cat = torch.cat([z, z_hat, z_hat - z], dim=1)
        return z, z_t, z_hat, self.head_win(cat).squeeze(1), self.head_gain(cat).squeeze(1), self.head_ms(cat).squeeze(1)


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


def main():
    tdir = sys.argv[1] if len(sys.argv) > 1 else os.path.join(LS, "data", "macro-traces-v2")
    out_prefix = sys.argv[2] if len(sys.argv) > 2 else os.path.join(LS, "data", "macro_jepa")
    manifest_path = os.path.join(tdir, "split-manifest.json")
    manifest = json.load(open(manifest_path)) if os.path.exists(manifest_path) else None
    if manifest is None:
        files = sorted(glob.glob(os.path.join(tdir, "trace-*.ndjson")))
        runs = [os.path.basename(f)[len("trace-"):-len(".ndjson")] for f in files]
        held = [r for r in runs if r.startswith("tg-spr18")]
        rest = [r for r in runs if not r.startswith("tg-spr18")]
        rng = np.random.default_rng(0)
        perm = rng.permutation(len(rest))
        n_val = max(1, int(round(0.2 * len(rest))))
        manifest = {"train": sorted(rest[i] for i in perm[n_val:]),
                    "val": sorted(rest[i] for i in perm[:n_val]),
                    "heldout_test": sorted(held)}
    print("split:", {k: len(v) for k, v in manifest.items()})

    print("loading traces...")
    tr_runs = list(manifest["train"])
    if os.environ.get("INCLUDE_VAL", "0") == "1":
        tr_runs += manifest["val"]
    tr_rows = load_traces(tdir, tr_runs)
    va_rows = load_traces(tdir, manifest["val"])
    te_rows = load_traces(tdir, manifest["heldout_test"])
    Xtr, Ptr, ywtr, ygtr, ymtr, gtr = featurize(tr_rows)
    Xva, Pva, ywva, ygva, ymva, gva = featurize(va_rows)
    Xte, Pte, ywte,ygte, ymte, gte = featurize(te_rows)
    print(f"attempts: train={len(ywtr)} (wins={int(ywtr.sum())}) val={len(ywva)} heldout={len(ywte)} (wins={int(ywte.sum())})")

    # standardize ctx/post features on train stats
    mu_x, sd_x = Xtr.mean(0), Xtr.std(0).clip(1e-3)
    mu_p, sd_p = Ptr.mean(0), Ptr.std(0).clip(1e-3)
    for X in (Xtr, Xva, Xte):
        pass
    Xtr = (Xtr - mu_x) / sd_x; Xva = (Xva - mu_x) / sd_x; Xte = (Xte - mu_x) / sd_x
    Ptr = (Ptr - mu_p) / sd_p; Pva = (Pva - mu_p) / sd_p; Pte = (Pte - mu_p) / sd_p

    dev = torch.device("cpu")
    torch.manual_seed(0)
    EPOCHS = int(os.environ.get("EPOCHS", "4"))
    LR = float(os.environ.get("LR", "1e-3"))
    JEPA_W = float(os.environ.get("JEPA_W", "1.0"))
    model = MacroJepa(len(CTX_KEYS), len(POST_KEYS)).to(dev)
    ema_post = MLP(len(POST_KEYS), 64, D).to(dev)
    ema_post.load_state_dict(model.post.state_dict())
    for p in ema_post.parameters():
        p.requires_grad_(False)
    opt = torch.optim.AdamW(model.parameters(), lr=LR, weight_decay=1e-4)

    def tens(X, P, y):
        return (torch.from_numpy(X), torch.from_numpy(P), torch.from_numpy(y))

    Xtr_t, Ptr_t, ywtr_t = tens(Xtr, Ptr, ywtr)
    Xva_t, Pva_t, ywva_t = tens(Xva, Pva, ywva)

    n = len(ywtr)
    BATCH = 4096
    for ep in range(EPOCHS):
        model.train()
        perm = torch.randperm(n)
        tot = 0.0
        for i in range(0, n, BATCH):
            idx = perm[i:i + BATCH]
            x, p, yw = Xtr_t[idx], Ptr_t[idx], ywtr_t[idx]
            z, z_t, z_hat, lw, lg, lm = model(x, p)
            with torch.no_grad():
                z_ema = ema_post(p)
            cos = 1 - F.cosine_similarity(z_hat, z_ema, dim=1).mean()
            sl1 = F.smooth_l1_loss(z_hat, z_ema)
            loss_jepa = cos + sl1 + 0.1 * vicreg(z_hat)
            loss_win = focal_bce(lw, yw)
            loss_gain = F.smooth_l1_loss(lg, torch.from_numpy(ygtr)[idx])
            loss_ms = F.smooth_l1_loss(lm, torch.from_numpy(ymtr)[idx])
            loss = JEPA_W * loss_jepa + loss_win + 0.5 * loss_gain + 0.1 * loss_ms
            opt.zero_grad()
            loss.backward()
            opt.step()
            tot += float(loss) * len(idx)
        # EMA update
        with torch.no_grad():
            for pe, pm in zip(ema_post.parameters(), model.post.parameters()):
                pe.mul_(0.99).add_(pm, alpha=0.01)
        # val AUROC
        model.eval()
        with torch.no_grad():
            _, _, _, lw, _, _ = model(Xva_t, Pva_t)
            auroc = roc_auc_score(ywva, torch.sigmoid(lw).numpy()) if ywva.sum() > 0 else float("nan")
        print(f"epoch {ep}: train_loss={tot / n:.4f} val_auroc={auroc:.4f}")

    # ── Gate on held-out tg-spr18 ──────────────────────────────────────────
    model.eval()
    Xte_t, Pte_t, ywte_t = tens(Xte, Pte, ywte)
    with torch.no_grad():
        z, z_t, z_hat, lw, lg, lm = model(Xte_t, Pte_t)
        p_win = torch.sigmoid(lw).numpy()
        pred_gain = np.expm1(lg.numpy().clip(0, 12))
        pred_ms = np.exp(lm.numpy()).clip(1.0)
        score = p_win * pred_gain / pred_ms
        zstd = z_hat.std(dim=0).mean().item()
    auroc = roc_auc_score(ywte, p_win)

    # top-3 lift per call on held-out
    import collections
    by_call = collections.defaultdict(list)
    for i, g in enumerate(gte):
        by_call[g].append(i)
    top3_win, top3_gain_ms, base_win, base_gain_ms, rand3_win = [], [], [], [], []
    rng = np.random.default_rng(1)
    for g, idx in by_call.items():
        idx = np.array(idx)
        base_win.append(ywte[idx].mean())
        gains = np.where(ywte[idx] > 0, np.expm1(ygte[idx]), 0.0)
        base_gain_ms.append(gains.sum() / max(1, len(idx)))
        order = np.argsort(-score[idx])
        top = idx[order[:3]]
        top3_win.append(ywte[top].mean())
        tg = np.where(ywte[top] > 0, np.expm1(ygte[top]), 0.0)
        top3_gain_ms.append(tg.sum() / 3.0)
        r = rng.choice(idx, size=min(3, len(idx)), replace=False)
        rand3_win.append(ywte[r].mean())
    lift_win = float(np.mean(top3_win) / max(1e-9, np.mean(base_win)))
    lift_gms = float(np.mean(top3_gain_ms) / max(1e-9, np.mean(base_gain_ms)))
    lift_rand = float(np.mean(top3_win) / max(1e-9, np.mean(rand3_win)))

    metrics = {
        "heldout_auroc": float(auroc),
        "heldout_top3_lift_win_vs_call_baseline": lift_win,
        "heldout_top3_lift_gainms_vs_call_baseline": lift_gms,
        "heldout_top3_lift_win_vs_random3": lift_rand,
        "heldout_win_rate": float(ywte.mean()),
        "top3_win_rate": float(np.mean(top3_win)),
        "latent_std": zstd,
        "gate": {"auroc>=0.72": bool(auroc >= 0.72),
                 "top3_lift>=2.5x": bool(lift_win >= 2.5 and lift_gms >= 2.5),
                 "no_collapse": bool(zstd > 0.05)},
    }
    metrics["GO"] = all(metrics["gate"].values())
    os.makedirs(os.path.dirname(out_prefix), exist_ok=True)
    with open(out_prefix + "-metrics.json", "w") as fh:
        json.dump(metrics, fh, indent=2)
    torch.save({"model": model.state_dict(), "ema_post": ema_post.state_dict(),
                "ctx_keys": CTX_KEYS, "post_keys": POST_KEYS,
                "mu_x": mu_x.tolist(), "sd_x": sd_x.tolist(),
                "mu_p": mu_p.tolist(), "sd_p": sd_p.tolist(), "d": D}, out_prefix + ".pt")
    print(json.dumps(metrics, indent=2))
    print("GO" if metrics["GO"] else "NO-GO", "->", out_prefix + "-metrics.json")


if __name__ == "__main__":
    main()
