#!/usr/bin/env python3
"""Instance-level meta model for ITC: predict whether the room-aware regime
helps, from instance structure only (t=0, zero solver budget).

Two encoders compared under leave-one-instance-out over the 5 local ITC2019
instances (tg-fal17, tg-spr18, lums-fal17, lums-spr18, iku-fal17):

  A. feature rule: students_per_cap (total student demand / total room capacity)
     — mechanistic: room-aware pays when rooms are tight relative to demand.
  B. token encoder (JEPA-style): one token per GroupSubject event (teacher-id,
     subject-id, required room-type, student count embeddings) -> transformer
     encoder -> pooled -> regime logit. The instance-as-a-sequence encoder.

Labels: official 300 s scores per instance x regime from
  data/trajectories/itc-regimes-all-fp/<inst>-<plain|ra>/scores.jsonl
  label(ra) = 1 if ra feasible and plain not (feasibility flip), else 0.

usage: .venv/bin/python train_instance_selector.py
"""
import json
import glob
import os
import sys

import numpy as np

LS = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.abspath(os.path.join(LS, "..", ".."))
OUT = os.path.join(ROOT, "itc2019-benchmark", "out")
LABELS = os.path.join(LS, "data", "trajectories", "itc-regimes-all-fp")

INSTANCES = ["tg-fal17", "tg-spr18", "lums-fal17", "lums-spr18", "iku-fal17"]
DATA = {
    "tg-fal17": f"{OUT}/tg-fal17/api-scheduledata.json",
    "tg-spr18": f"{OUT}/tg-spr18/api-scheduledata.json",
    "lums-fal17": f"{OUT}/lums-fal17/api-scheduledata.json",
    "lums-spr18": f"{OUT}/lums-spr18/api-scheduledata.json",
    "iku-fal17": f"{OUT}/iku-fal17/api-scheduledata.json",
}


def instance_features(path):
    fs = json.load(open(path))["FacultySeason"]
    gs = fs.get("GroupSubjects") or []
    rooms = fs.get("Classrooms") or []
    students = sum(g.get("StudentCount", 0) for g in gs)
    caps = [r.get("StudentCount", 0) for r in rooms]
    events = len(gs)
    return {
        "events": events,
        "rooms": len(rooms),
        "events_per_room": events / max(1, len(rooms)),
        "students": students,
        "cap_total": sum(caps),
        "students_per_cap": students / max(1, sum(caps)),
        "cap_mean": float(np.mean(caps)) if caps else 0.0,
    }


def cell_stats(inst, regime):
    """Official 300 s scores for one instance x regime cell."""
    rows = []
    p = os.path.join(LABELS, f"{inst}-{regime}", "scores.jsonl")
    if os.path.exists(p):
        for l in open(p):
            r = json.loads(l)
            if "cost_total" in r:
                rows.append(r)
    feas = [r for r in rows if r["feasible"]]
    return {
        "n": len(rows),
        "n_feas": len(feas),
        "best_feas": min((r["cost_total"] for r in feas), default=None),
        "min_viol": min((r["n_violations"] for r in rows), default=None),
    }


def main():
    feats = {i: instance_features(DATA[i]) for i in INSTANCES}
    cells = {(i, reg): cell_stats(i, reg) for i in INSTANCES for reg in ("plain", "ra")}

    print("=== full-power 300 s official scores per instance x regime ===")
    for i in INSTANCES:
        p, r = cells[(i, "plain")], cells[(i, "ra")]
        print(f"{i:11s} students/cap={feats[i]['students_per_cap']:5.2f} "
              f"plain: feas={p['n_feas']}/{p['n']} best={p['best_feas']} viol={p['min_viol']} | "
              f"ra: feas={r['n_feas']}/{r['n']} best={r['best_feas']} viol={r['min_viol']}")

    # label: 1 if ra strictly improves feasibility (feasible when plain is not)
    labels = {}
    for i in INSTANCES:
        p, r = cells[(i, "plain")], cells[(i, "ra")]
        if p["n"] == 0 or r["n"] == 0:
            continue  # labels not collected yet
        labels[i] = 1 if (r["n_feas"] > 0 and p["n_feas"] == 0) else 0
    if len(labels) < 3:
        print("\nlabels incomplete; run collect_itc_regimes_all_fp.sh first")
        return
    print(f"\nlabels (ra helps): {labels}")

    # A. feature rule with LOO-chosen threshold on students_per_cap
    xs = np.array([feats[i]["students_per_cap"] for i in labels])
    ys = np.array([labels[i] for i in labels])
    best_thr, best_acc = None, -1
    for thr in np.linspace(0, max(xs.max(), 1) + 1, 200):
        acc = float(np.mean((xs > thr).astype(int) == ys))
        if acc > best_acc:
            best_acc, best_thr = acc, thr
    print(f"\nA. rule students_per_cap > {best_thr:.2f}: LOO-ish accuracy {best_acc:.2f} "
          f"(in-sample; LOO below)")
    loo_correct = 0
    for i in labels:
        rest = [j for j in labels if j != i]
        xr = np.array([feats[j]["students_per_cap"] for j in rest])
        yr = np.array([labels[j] for j in rest])
        thr = None; acc = -1
        for t in np.linspace(0, max(xr.max(), 1) + 1, 200):
            a = float(np.mean((xr > t).astype(int) == yr))
            if a > acc:
                acc, thr = a, t
        if (feats[i]["students_per_cap"] > thr) == bool(labels[i]):
            loo_correct += 1
    print(f"   LOO accuracy: {loo_correct}/{len(labels)}")

    # B. token encoder (small transformer over event tokens), LOO
    try:
        import torch
        from torch import nn
        torch.manual_seed(0)

        def tokens_for(inst):
            fs = json.load(open(DATA[inst]))["FacultySeason"]
            gs = fs.get("GroupSubjects") or []
            teachers = sorted({(g.get("Teacher") or {}).get("Id", 0) for g in gs})
            subjects = sorted({(g.get("Subject") or {}).get("Id", 0) for g in gs})
            tid = {t: k for k, t in enumerate(teachers)}
            sid = {s: k for k, s in enumerate(subjects)}
            toks = []
            for g in gs:
                subj = g.get("Subject") or {}
                rtypes = [t["ClassroomTypeId"] for t in (subj.get("ClassroomTypes") or [])]
                toks.append([
                    tid.get((g.get("Teacher") or {}).get("Id", 0), 0) / max(1, len(teachers)),
                    sid.get(subj.get("Id", 0), 0) / max(1, len(subjects)),
                    len(rtypes) / 20.0,
                    (g.get("StudentCount", 0) or 0) / 100.0,
                ])
            return np.array(toks, dtype=np.float32), len(teachers), len(subjects)

        class Enc(nn.Module):
            def __init__(self, d=32):
                super().__init__()
                self.emb = nn.Linear(4, d)
                layer = nn.TransformerEncoderLayer(d, 4, dim_feedforward=2 * d,
                                                   dropout=0.0, batch_first=True, norm_first=True)
                self.enc = nn.TransformerEncoder(layer, 2)
                self.head = nn.Sequential(nn.Linear(d, d), nn.ReLU(), nn.Linear(d, 1))

            def forward(self, x):
                return self.head(self.enc(self.emb(x)).mean(1)).squeeze(-1)

        tok = {i: tokens_for(i) for i in labels}
        loo_correct = 0
        for i in labels:
            rest = [j for j in labels if j != i]
            net = Enc()
            opt = torch.optim.Adam(net.parameters(), lr=5e-3)
            Xtr = torch.cat([torch.tensor(tok[j][0]) for j in rest])
            ytr = torch.tensor([labels[j] for j in rest], dtype=torch.float32)
            for ep in range(300):
                opt.zero_grad()
                loss = nn.functional.binary_cross_entropy_with_logits(net(Xtr), ytr)
                loss.backward(); opt.step()
            with torch.no_grad():
                p = torch.sigmoid(net(torch.tensor(tok[i][0]))).item()
            if (p > 0.5) == bool(labels[i]):
                loo_correct += 1
        print(f"B. token-encoder (JEPA-style instance encoder) LOO accuracy: {loo_correct}/{len(labels)}")
    except Exception as e:
        print(f"B. token encoder skipped: {e}")

    # selector evaluation: selector vs always-plain vs always-ra on official costs
    print("\n=== selector evaluation (300 s, official; infeasible = INF) ===")
    def score_of(inst, regime):
        c = cells[(inst, regime)]
        return c["best_feas"] if c["best_feas"] is not None else float("inf")
    sel, plain, ra = [], [], []
    for i in labels:
        pred = 1 if feats[i]["students_per_cap"] > best_thr else 0
        reg = "ra" if pred else "plain"
        sel.append(score_of(i, reg)); plain.append(score_of(i, "plain")); ra.append(score_of(i, "ra"))
        print(f"{i:11s} selector->{reg:5s} cost={score_of(i, reg)}  (plain={score_of(i, 'plain')}, ra={score_of(i, 'ra')})")
    def agg(v):
        v = np.array(v, float)
        return f"mean={np.mean(v):.0f} feasible={int(np.sum(np.isfinite(v)))}/{len(v)}"
    print(f"selector: {agg(sel)}")
    print(f"always-plain: {agg(plain)}")
    print(f"always-ra:    {agg(ra)}")


if __name__ == "__main__":
    main()
