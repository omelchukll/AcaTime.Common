#!/usr/bin/env python3
"""Instrumented LNS collector for learned schedule world models.

This mirrors itc2019-benchmark/tools/lns.py (same RNG order, same ruin/recreate
policy) but logs every transition in the shared schema:

    (state_before, action=ruin_set, outcome={delta, accepted, changed}, ...)

The output is suitable for:
  - JEPA pretraining: (state, action, post_state, delta);
  - Jev-style decision data: state cards + action/outcome labels;
  - later counterfactual forks.

Usage:
  PYTHONPATH=itc2019-benchmark/tools \
  python3 experiments/learned-search/collect_lns.py \
    --meta itc2019-benchmark/out/tg-spr18/meta.json \
    --sol-in itc2019-benchmark/out/tg-spr18/seed-23148-sol.json \
    --out-dir experiments/learned-search/data/lns-tg-spr18 \
    --time-limit 120 --seed 1 --max-records 10000
"""

from __future__ import annotations

import argparse
import json
import os
import random
import sys
import time

import numpy as np

THIS_DIR = os.path.dirname(os.path.abspath(__file__))
REPO_ROOT = os.path.abspath(os.path.join(THIS_DIR, "..", ".."))
TOOLS_DIR = os.path.join(REPO_ROOT, "itc2019-benchmark", "tools")
if TOOLS_DIR not in sys.path:
    sys.path.insert(0, TOOLS_DIR)

import localsearch as LS  # noqa: E402
import schedule_schema as schema  # noqa: E402


C_SA = 0
C_SD = 1
C_DD = 2
C_WD = 3
C_SW = 4
C_DW = 5
C_ST = 6
C_PR = 7


def norm_soft(meta):
    idx = {c["classId"]: i for i, c in enumerate(meta["classes"])}
    rel = [[] for _ in meta["classes"]]
    for d in meta["distributions"]:
        if d.get("required"):
            continue
        base, par = LS.norm_type(d["type"])
        if base in ("SameAttendees", "NotOverlap"):
            code = C_SA
        elif base == "SameDays":
            code = C_SD
        elif base == "DifferentDays":
            code = C_DD
        elif base == "WorkDay":
            code = C_WD
        elif base == "SameWeeks":
            code = C_SW
        elif base == "DifferentWeeks":
            code = C_DW
        elif base == "SameTime":
            code = C_ST
        elif base == "Precedence":
            code = C_PR
        else:
            continue
        ids = [idx[cid] for cid in d["classes"] if cid in idx]
        for a in range(len(ids)):
            for b in range(a + 1, len(ids)):
                i, j = ids[a], ids[b]
                rel[i].append((j, code, par, d["penalty"], False))
                rel[j].append((i, code, par, d["penalty"], True))
    return rel


def parse_args():
    parser = argparse.ArgumentParser()
    parser.add_argument("--meta", required=True)
    parser.add_argument("--sol-in", required=True)
    parser.add_argument("--out-dir", required=True)
    parser.add_argument("--run-id", default=None)
    parser.add_argument("--instance-id", default=None)
    parser.add_argument("--seed", type=int, default=1)
    parser.add_argument("--time-limit", type=float, default=120.0)
    parser.add_argument("--ruin-min", type=int, default=4)
    parser.add_argument("--ruin-max", type=int, default=10)
    parser.add_argument("--noise", type=float, default=0.02)
    parser.add_argument("--cand-cap", type=int, default=40)
    parser.add_argument("--group-ruin", type=int, default=0)
    parser.add_argument("--group-prob", type=float, default=0.5)
    parser.add_argument("--max-records", type=int, default=0)
    parser.add_argument("--counterfactual-k", type=int, default=0,
                        help="alternative ruin sets to evaluate from the same state (0 = off)")
    parser.add_argument("--counterfactual-every", type=int, default=50,
                        help="evaluate counterfactuals every N iterations")
    parser.add_argument("--policy",
                        choices=["legacy", "random", "group", "model", "shortlist", "value_shortlist"],
                        default="legacy",
                        help="ruin policy; 'value_shortlist' ranks candidates with the value head at stagnation")
    parser.add_argument("--shortlist-size", type=int, default=8,
                        help="candidate ruins to score for --policy shortlist")
    parser.add_argument("--value-shortlist-size", type=int, default=8,
                        help="candidate ruins for --policy value_shortlist")
    parser.add_argument("--value-stagnation", type=int, default=50,
                        help="iterations without a new best before value_shortlist activates")
    parser.add_argument("--value-every", type=int, default=10,
                        help="run the value shortlist every N stagnation iterations")
    parser.add_argument("--model-dir", default=None,
                        help="directory with model.pt/config.json for --policy model")
    parser.add_argument("--model-data-dir", default=None,
                        help="counterfactual dataset dir used to build model features")
    parser.add_argument("--device", default="auto")
    parser.add_argument("--sol-out", default=None)
    parser.add_argument("--verbose", type=int, default=1)
    return parser.parse_args()


def main():
    args = parse_args()
    if args.policy == "random":
        args.group_ruin = 0
    elif args.policy == "group":
        args.group_ruin = 1
    meta = schema.load_json(args.meta)
    sol = schema.load_json(args.sol_in)
    pb = LS.Problem(meta)
    w_time = meta["weights"]["time"]
    w_dist = meta["weights"]["distribution"]
    n = len(pb.ids)

    tpen = [[int(t.get("penalty", 0)) for t in c["times"]] for c in meta["classes"]]
    rel = norm_soft(meta)

    soft_groups = []
    for d in meta["distributions"]:
        if d.get("required"):
            continue
        base, _par = LS.norm_type(d["type"])
        if base not in ("SameAttendees", "NotOverlap", "SameDays",
                        "DifferentDays", "SameWeeks", "DifferentWeeks",
                        "SameTime", "WorkDay", "Precedence"):
            continue
        ids = [pb.idx[cid] for cid in d["classes"] if cid in pb.idx]
        if len(ids) >= 3:
            soft_groups.append(ids)

    for sc in sol["classes"]:
        i = pb.idx[sc["classId"]]
        pb.set_candidate(i, int(sc["candidate"]))
    hard = pb.all_violating_pairs()
    if hard:
        raise SystemExit(f"input has {len(hard)} hard violations; aborting")

    def unassign(i):
        pb.chosen[i] = -1
        pb.cur_start[i] = 0
        pb.cur_len[i] = 0
        pb.cur_dmask[i] = 0
        pb.cur_wmask[i] = 0

    def soft_viol(i, k, j, kj, code, par, reverse=False):
        if reverse:
            i, j, k, kj = j, i, kj, k
        dm = pb.c_dmask[i][k] & pb.c_dmask[j][kj]
        wm = pb.c_wmask[i][k] & pb.c_wmask[j][kj]
        if code == C_SA:
            if dm == 0 or wm == 0:
                return False
            s = pb.c_start[i][k]
            length = pb.c_len[i][k]
            sj = pb.c_start[j][kj]
            lj = pb.c_len[j][kj]
            return bool(s < sj + lj and sj < s + length)
        if code == C_SD:
            a = pb.c_dmask[i][k]
            b = pb.c_dmask[j][kj]
            return not ((a & ~b) == 0 or (b & ~a) == 0)
        if code == C_DD:
            return dm != 0
        if code == C_WD:
            if dm == 0 or wm == 0:
                return False
            s = min(pb.c_start[i][k], pb.c_start[j][kj])
            e = max(pb.c_start[i][k] + pb.c_len[i][k],
                    pb.c_start[j][kj] + pb.c_len[j][kj])
            return bool(e - s > par)
        if code == C_SW:
            a = pb.c_wmask[i][k]
            b = pb.c_wmask[j][kj]
            return not ((a & ~b) == 0 or (b & ~a) == 0)
        if code == C_DW:
            return wm != 0
        if code == C_ST:
            sa, ea = int(pb.c_start[i][k]), int(pb.c_start[i][k] + pb.c_len[i][k])
            sb, eb = int(pb.c_start[j][kj]), int(pb.c_start[j][kj] + pb.c_len[j][kj])
            return not ((sa <= sb and eb <= ea) or (sb <= sa and ea <= eb))
        if code == C_PR:
            return bool(LS.SC.pair_violated("Precedence", pb.c_dicts[i][k],
                                            pb.c_dicts[j][kj], par, {}, None))
        return False

    def soft_of(i, k):
        total = 0
        for (j, code, par, pen, reverse) in rel[i]:
            kj = pb.chosen[j]
            if kj < 0:
                continue
            if soft_viol(i, k, j, int(kj), code, par, reverse):
                total += pen
        return total

    cf_records = 0

    def recreate(ruin, rng):
        """Mirror of the main recreate loop, but with a private RNG."""
        rng.shuffle(ruin)
        ok = True
        for i in ruin:
            best_k, best_key = None, None
            nc = len(pb.c_start[i])
            order = list(range(nc))
            if nc > args.cand_cap:
                rng.shuffle(order)
                order = order[:args.cand_cap]
            for k in order:
                if pb.violated_partners(i, k):
                    continue
                key = (tpen[i][k] * w_time + soft_of(i, k) * w_dist,
                       int(pb.block_pen[i][k]))
                if best_key is None or key < best_key:
                    best_k, best_key = k, key
            if best_k is None:
                ok = False
                break
            pb.set_candidate(i, best_k)
        return ok

    def total_cost():
        time_part = sum(tpen[i][int(pb.chosen[i])] for i in range(n)) * w_time
        soft_part = 0.5 * sum(soft_of(i, int(pb.chosen[i])) for i in range(n))
        return time_part + soft_part * w_dist

    def make_cf_action(rng):
        """Alternative ruin set from the current state, using a private RNG."""
        if args.group_ruin and soft_groups and rng.random() < args.group_prob:
            weights = [max(1, sum(sc[i] for i in g)) for g in soft_groups]
            group_id = rng.choices(range(len(soft_groups)), weights=weights, k=1)[0]
            members = soft_groups[group_id]
            seed_i = rng.choice(members)
            ruin = set(members)
            k_ruin = max(rng.randint(args.ruin_min, args.ruin_max), len(ruin))
            used_group = True
        else:
            seed_i = rng.randrange(n)
            k_ruin = rng.randint(args.ruin_min, args.ruin_max)
            ruin = {seed_i}
            group_id = None
            used_group = False

        nbrs = pb.nbr[seed_i]
        if len(nbrs):
            take = min(len(nbrs), max(1, k_ruin // 2))
            for j in rng.sample(list(nbrs), take):
                ruin.add(int(j))
        while len(ruin) < k_ruin:
            ruin.add(rng.randrange(n))
        return list(ruin), used_group, group_id, seed_i

    def run_counterfactual(state_before, iteration, alt):
        nonlocal cf_records
        cf_rng = random.Random(args.seed * 1000003 + iteration * 101 + alt)
        ruin, used_group, group_id, seed_i = make_cf_action(cf_rng)
        for i in ruin:
            unassign(i)
        ok = recreate(ruin, cf_rng)
        if ok:
            new_cost = total_cost()
            changed = schema.diff_assignment(
                state_before,
                [int(pb.chosen[i]) for i in range(n)],
                [int(x) for x in pb.ids],
            )
        else:
            new_cost = cur_cost
            changed = {}

        delta = new_cost - cur_cost
        action = schema.ActionRecord(
            type="ruin_recreate",
            strategy="group" if used_group else "random",
            seed_class_id=int(pb.ids[seed_i]),
            ruin_class_ids=sorted(int(pb.ids[i]) for i in ruin),
            group_id=group_id,
            ruin_size=len(ruin),
            noise=args.noise,
            params={
                "counterfactual_alt": alt,
                "ruin_min": args.ruin_min,
                "ruin_max": args.ruin_max,
                "cand_cap": args.cand_cap,
            },
        )
        schema.append_jsonl(cf_path, schema.make_transition(
            source="lns_counterfactual",
            run_id=run_id,
            instance_id=instance_id,
            iteration=iteration,
            elapsed_s=time.time() - t0,
            state_before=state_before,
            action=action,
            outcome=schema.OutcomeRecord(
                accepted=delta < 0,
                accepted_by_noise=False,
                score_before=cur_cost,
                score_after=new_cost,
                delta=delta,
                best_score=best_cost,
                best_improved=False,
                hard_violations=0,
                failed_repair=not ok,
                changed=changed,
                changed_class_ids=sorted(changed.keys()),
            ),
            meta={
                "solver": "lns",
                "counterfactual": True,
                "alternative": alt,
            },
        ))
        cf_records += 1

        # Restore the exact pre-fork state.
        for i in range(n):
            pb.set_candidate(i, state_before[i])

    sc = [soft_of(i, int(pb.chosen[i])) for i in range(n)]
    soft_total = 0.5 * sum(sc)
    time_total = sum(tpen[i][int(pb.chosen[i])] for i in range(n))
    cur_cost = time_total * w_time + soft_total * w_dist
    best_cost = cur_cost
    best = pb.chosen.copy()
    print(f"initial: hard=0 proxy={cur_cost} classes={n}")

    model = None
    model_dataset = None
    model_device = None
    score_cache: dict[tuple[int, ...], np.ndarray] = {}

    if args.policy in ("model", "shortlist", "value_shortlist"):
        if not args.model_dir or not args.model_data_dir:
            raise SystemExit(f"--policy {args.policy} requires --model-dir and --model-data-dir")
        import torch
        import train_jepa_proposal as proposal

        config_path = os.path.join(args.model_dir, "config.json")
        model_path = os.path.join(args.model_dir, "model.pt")
        if not os.path.exists(config_path) or not os.path.exists(model_path):
            raise SystemExit(f"missing {config_path} or {model_path}")
        config = schema.load_json(config_path)
        model_device = torch.device(
            "mps" if args.device == "auto" and torch.backends.mps.is_available()
            else ("cpu" if args.device == "auto" else args.device)
        )
        model_dataset = proposal.ProposalDataset(
            args.model_data_dir,
            max_records=1,
            transitions_pattern="counterfactual-*.jsonl",
            course_dim=int(config.get("course_dim", 384)),
            relation_mode=config.get("relation_mode", "none"),
        )
        if model_dataset.n_classes != n or [int(x) for x in model_dataset.class_order] != [int(x) for x in pb.ids]:
            raise SystemExit("model dataset class order does not match LNS instance")
        state = torch.load(model_path, map_location=model_device, weights_only=True)
        d_model = int(config["d_model"])
        # Old checkpoints predate the action-relation input; infer its width.
        action_input = int(state["action_encoder.0.weight"].shape[1])
        action_relation_dim = max(0, action_input - (3 * d_model + 8 + 2))
        model = proposal.ProposalJepaModel(
            in_features=model_dataset.feature_dim,
            d_model=d_model,
            layers=int(config["layers"]),
            heads=int(config["heads"]),
            action_relation_dim=action_relation_dim,
            jepa_target=config.get("jepa_target", "pooled"),
        )
        model.load_state_dict(state)
        model.to(model_device)
        model.eval()
        print(
            f"policy=model model_dir={args.model_dir} device={model_device} "
            f"action_relation_dim={action_relation_dim}"
        )

        def model_scores(state: list[int]) -> np.ndarray:
            key = tuple(int(x) for x in state)
            cached = score_cache.get(key)
            if cached is not None:
                return cached
            features = np.concatenate([
                model_dataset.static_features,
                model_dataset._dynamic(list(key)),
            ], axis=1)
            x = torch.from_numpy(features).unsqueeze(0).to(model_device)
            padding = torch.zeros(1, n, dtype=torch.bool, device=model_device)
            action_mask = torch.zeros(1, n, dtype=torch.bool, device=model_device)
            action_mask[0, 0] = True
            action_relation = torch.zeros(1, action_relation_dim, device=model_device)
            seed = torch.zeros(1, dtype=torch.long, device=model_device)
            strategy = torch.zeros(1, dtype=torch.long, device=model_device)
            ruin_size = torch.zeros(1, device=model_device)
            with torch.no_grad():
                _, _, class_score, _, _ = model(
                    x, None, action_mask, padding, seed, strategy,
                    ruin_size, action_relation, False,
                )
            scores = class_score[0].detach().cpu().numpy()
            score_cache[key] = scores
            return scores

        def model_values(
            state: list[int],
            candidates: list[tuple[list[int], bool, int | None, int]],
        ) -> np.ndarray:
            """Predict delta for each candidate ruin in one batched forward pass."""
            count = len(candidates)
            features = np.concatenate([
                model_dataset.static_features,
                model_dataset._dynamic([int(x) for x in state]),
            ], axis=1)
            x = torch.from_numpy(features).unsqueeze(0).repeat(count, 1, 1).to(model_device)
            action_mask = torch.zeros(count, n, dtype=torch.bool, device=model_device)
            padding = torch.zeros(count, n, dtype=torch.bool, device=model_device)
            action_relation = torch.zeros(count, action_relation_dim, device=model_device)
            seeds = []
            strategies = []
            ruin_sizes = []
            for i, (ruin, used_group, _group_id, seed_i) in enumerate(candidates):
                action_mask[i, ruin] = True
                seeds.append(int(seed_i))
                strategies.append(1 if used_group else 0)
                ruin_sizes.append(len(ruin) / max(1, n))
            with torch.no_grad():
                value, _, _, _, _ = model(
                    x, None, action_mask, padding,
                    torch.tensor(seeds, dtype=torch.long, device=model_device),
                    torch.tensor(strategies, dtype=torch.long, device=model_device),
                    torch.tensor(ruin_sizes, dtype=torch.float32, device=model_device),
                    action_relation, False,
                )
            return value.detach().cpu().numpy()
    else:
        def model_scores(state: list[int]) -> np.ndarray:
            raise RuntimeError("model_scores called with non-model policy")

        def model_values(
            state: list[int],
            candidates: list[tuple[list[int], bool, int | None, int]],
        ) -> np.ndarray:
            raise RuntimeError("model_values called with non-model policy")

    def sample_baseline_ruin(force_group: bool | None = None) -> tuple[list[int], bool, int | None, int]:
        seed_i = rng.choice(active) if (active and rng.random() < 0.85) else rng.randrange(n)
        k_ruin = rng.randint(args.ruin_min, args.ruin_max)
        ruin = {seed_i}
        used_group = False
        group_id = None
        use_group = int(args.group_ruin) if force_group is None else int(force_group)
        if use_group and soft_groups and rng.random() < args.group_prob:
            weights = [max(1, sum(sc[i] for i in g)) for g in soft_groups]
            group_id = rng.choices(range(len(soft_groups)), weights=weights, k=1)[0]
            members = soft_groups[group_id]
            seed_i = rng.choice(members)
            ruin = set(members)
            k_ruin = max(k_ruin, len(ruin))
            used_group = True

        nbrs = pb.nbr[seed_i]
        if len(nbrs):
            take = min(len(nbrs), max(1, k_ruin // 2))
            for j in rng.sample(list(nbrs), take):
                ruin.add(int(j))
        while len(ruin) < k_ruin:
            ruin.add(rng.randrange(n))
        return list(ruin), used_group, group_id, seed_i

    instance_id = (
        args.instance_id
        or meta.get("instance")
        or os.path.basename(os.path.dirname(os.path.abspath(args.meta)))
        or os.path.splitext(os.path.basename(args.meta))[0]
    )
    run_id = args.run_id or schema.now_run_id(f"lns-{instance_id}")
    os.makedirs(args.out_dir, exist_ok=True)

    instance_path = os.path.join(args.out_dir, f"instance-{run_id}.json")
    transitions_path = os.path.join(args.out_dir, f"transitions-{run_id}.jsonl")
    summary_path = os.path.join(args.out_dir, f"summary-{run_id}.json")
    cf_path = os.path.join(args.out_dir, f"counterfactual-{run_id}.jsonl")

    schema.write_json(instance_path, schema.build_instance_record(
        meta,
        instance_id=instance_id,
        source="lns",
        run_id=run_id,
        class_order=[int(x) for x in pb.ids],
        score_kind="proxy_time_dist",
        score_direction="lower_is_better",
    ))
    if os.path.exists(transitions_path):
        os.remove(transitions_path)
    if args.counterfactual_k > 0 and os.path.exists(cf_path):
        os.remove(cf_path)

    t0 = time.time()
    rng = random.Random(args.seed)
    iteration = 0
    accepted = 0
    improved = 0
    records = 0
    last_improvement_iteration = 0
    last_value_iteration = -10**9
    active = [i for i in range(n)
              if tpen[i][int(pb.chosen[i])] > 0 or sc[i] > 0]

    while time.time() - t0 < args.time_limit:
        iteration += 1
        if iteration % 300 == 0:
            active = [i for i in range(n)
                      if tpen[i][int(pb.chosen[i])] > 0 or sc[i] > 0]

        if args.counterfactual_k > 0 and iteration % max(1, args.counterfactual_every) == 0:
            cf_state = [int(pb.chosen[i]) for i in range(n)]
            for alt in range(args.counterfactual_k):
                run_counterfactual(cf_state, iteration, alt)

        used_model = False
        if args.policy == "model":
            scores = model_scores([int(x) for x in pb.chosen])
            k_ruin = rng.randint(args.ruin_min, args.ruin_max)
            order = np.argsort(-scores)
            ruin = [int(i) for i in order[:max(1, k_ruin)]]
            seed_i = ruin[0]
            used_group = False
            group_id = None
            used_model = True
        elif args.policy == "shortlist":
            scores = model_scores([int(x) for x in pb.chosen])
            candidates = []
            for alternative in range(max(1, args.shortlist_size)):
                force_group = (alternative % 2 == 1) if soft_groups else None
                candidates.append(sample_baseline_ruin(force_group))
            ruin, used_group, group_id, seed_i = max(
                candidates,
                key=lambda candidate: (
                    float(np.mean(scores[candidate[0]])) if candidate[0] else -1e9
                ),
            )
            used_model = True
        elif args.policy == "value_shortlist":
            stagnation = iteration - last_improvement_iteration
            if (
                stagnation >= args.value_stagnation
                and (iteration - last_value_iteration) >= args.value_every
            ):
                candidates = []
                for alternative in range(max(1, args.value_shortlist_size)):
                    force_group = (alternative % 2 == 1) if soft_groups else None
                    candidates.append(sample_baseline_ruin(force_group))
                values = model_values([int(x) for x in pb.chosen], candidates)
                best_index = int(np.argmin(values))
                ruin, used_group, group_id, seed_i = candidates[best_index]
                last_value_iteration = iteration
                used_model = True
            else:
                ruin, used_group, group_id, seed_i = sample_baseline_ruin()
        else:
            ruin, used_group, group_id, seed_i = sample_baseline_ruin()

        state_before = [int(pb.chosen[i]) for i in range(n)]
        score_before = cur_cost
        old = {i: int(pb.chosen[i]) for i in ruin}
        affected = set(ruin)
        for i in ruin:
            for (j, _code, _par, _pen, _reverse) in rel[i]:
                affected.add(j)
        old_sc = {i: sc[i] for i in affected}
        old_tt = time_total

        for i in ruin:
            unassign(i)

        rng.shuffle(ruin)
        ok = True
        for i in ruin:
            best_k, best_key = None, None
            nc = len(pb.c_start[i])
            order = list(range(nc))
            if nc > args.cand_cap:
                rng.shuffle(order)
                order = order[:args.cand_cap]
            for k in order:
                if pb.violated_partners(i, k):
                    continue
                key = (tpen[i][k] * w_time + soft_of(i, k) * w_dist,
                       int(pb.block_pen[i][k]))
                if best_key is None or key < best_key:
                    best_k, best_key = k, key
            if best_k is None:
                ok = False
                break
            pb.set_candidate(i, best_k)

        action = schema.ActionRecord(
            type="ruin_recreate",
            strategy=(
                "value_shortlist" if args.policy == "value_shortlist" and used_model
                else ("model" if args.policy == "model"
                      else ("shortlist" if args.policy == "shortlist"
                            else ("group" if used_group else "random")))
            ),
            seed_class_id=int(pb.ids[seed_i]),
            ruin_class_ids=[int(pb.ids[i]) for i in ruin],
            group_id=group_id,
            ruin_size=len(ruin),
            noise=args.noise,
            params={
                "policy": args.policy,
                "model_dir": args.model_dir,
                "shortlist_size": args.shortlist_size,
                "value_stagnation": args.value_stagnation,
                "value_every": args.value_every,
                "value_shortlist_size": args.value_shortlist_size,
                "ruin_min": args.ruin_min,
                "ruin_max": args.ruin_max,
                "cand_cap": args.cand_cap,
                "group_ruin": args.group_ruin,
                "group_prob": args.group_prob,
            },
        )

        if not ok:
            # Recreate failed: restore the pre-state and record the failed
            # macro-action (useful negative data for the world model).
            for i in ruin:
                unassign(i)
            for i, k in old.items():
                pb.set_candidate(i, k)
            outcome = schema.OutcomeRecord(
                accepted=False,
                accepted_by_noise=False,
                score_before=score_before,
                score_after=score_before,
                delta=0.0,
                best_score=best_cost,
                best_improved=False,
                hard_violations=0,
                failed_repair=True,
                changed={},
                changed_class_ids=[],
            )
            schema.append_jsonl(transitions_path, schema.make_transition(
                source="lns",
                run_id=run_id,
                instance_id=instance_id,
                iteration=iteration,
                elapsed_s=time.time() - t0,
                state_before=state_before,
                action=action,
                outcome=outcome,
                meta={"solver": "lns", "failed_repair": True},
            ))
            records += 1
            if args.max_records and records >= args.max_records:
                break
            continue

        time_total = old_tt - sum(tpen[i][old[i]] for i in old) \
                     + sum(tpen[i][int(pb.chosen[i])] for i in ruin)
        for i in affected:
            sc[i] = soft_of(i, int(pb.chosen[i])) if pb.chosen[i] >= 0 else 0
        soft_total += 0.5 * sum(sc[i] - old_sc[i] for i in affected)
        new_cost = time_total * w_time + soft_total * w_dist
        delta = new_cost - cur_cost

        if delta < 0:
            accept = True
            accepted_by_noise = False
        else:
            accepted_by_noise = rng.random() < args.noise
            accept = accepted_by_noise

        if accept:
            cur_cost = new_cost
            accepted += 1
            best_improved = new_cost < best_cost
            if best_improved:
                best_cost = new_cost
                best = pb.chosen.copy()
                improved += 1
                last_improvement_iteration = iteration
                if args.verbose:
                    print(f"  it={iteration} cost={new_cost} t={time.time() - t0:.1f}s",
                          flush=True)
        else:
            time_total = old_tt
            for i in affected:
                sc[i] = old_sc[i]
            soft_total = 0.5 * sum(sc)
            for i in ruin:
                unassign(i)
            for i, k in old.items():
                pb.set_candidate(i, k)
            best_improved = False

        state_after = [int(pb.chosen[i]) for i in range(n)]
        changed = schema.diff_assignment(state_before, state_after, [int(x) for x in pb.ids])
        outcome = schema.OutcomeRecord(
            accepted=accept,
            accepted_by_noise=accepted_by_noise,
            score_before=score_before,
            score_after=cur_cost,
            delta=delta,
            best_score=best_cost,
            best_improved=best_improved,
            hard_violations=0,
            failed_repair=False,
            changed=changed,
            changed_class_ids=sorted(changed.keys()),
        )
        schema.append_jsonl(transitions_path, schema.make_transition(
            source="lns",
            run_id=run_id,
            instance_id=instance_id,
            iteration=iteration,
            elapsed_s=time.time() - t0,
            state_before=state_before,
            action=action,
            outcome=outcome,
            meta={
                "solver": "lns",
                "time_limit": args.time_limit,
                "seed": args.seed,
                "accepted_total": accepted,
                "improved_total": improved,
            },
        ))
        records += 1
        if args.max_records and records >= args.max_records:
            break

    for i in range(n):
        pb.set_candidate(i, int(best[i]))
    hard = pb.all_violating_pairs()
    if hard:
        raise SystemExit(f"final best has {len(hard)} hard violations; aborting")

    summary = schema.summarize(schema.iter_jsonl(transitions_path), lower_is_better=True)
    summary.update({
        "run_id": run_id,
        "instance_id": instance_id,
        "source": "lns",
        "policy": args.policy,
        "model_dir": args.model_dir,
        "seed": args.seed,
        "time_limit": args.time_limit,
        "iterations": iteration,
        "accepted": accepted,
        "improved": improved,
        "final_best_proxy": best_cost,
        "final_hard_violations": len(hard),
        "counterfactual_records": cf_records,
        "wall_seconds": time.time() - t0,
    })
    schema.write_json(summary_path, summary)
    print(f"final: hard=0 proxy={best_cost} iterations={iteration} "
          f"accepted={accepted} improved={improved} records={records} "
          f"counterfactual={cf_records} seconds={time.time() - t0:.1f}")
    print(f"wrote {instance_path}")
    print(f"wrote {transitions_path}")
    print(f"wrote {summary_path}")
    if cf_records:
        print(f"wrote {cf_path}")

    if args.sol_out:
        out = {"classes": []}
        for i, cid in enumerate(pb.ids):
            k = int(best[i])
            t = meta["classes"][i]["times"][k]
            out["classes"].append({
                "classId": cid,
                "candidate": k,
                "days": t["days"],
                "start": t["start"],
                "length": t["length"],
                "weeks": t["weeks"],
                "room": None,
            })
        schema.write_json(args.sol_out, out)
        print(f"wrote {args.sol_out}")


if __name__ == "__main__":
    main()
