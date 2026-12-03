#!/usr/bin/env python3
"""Scale- & university-invariant relational graph features for JEPA-LNS.

Schema: `lns-jepa-v1`
All penalty-derived features are normalized by per-state `state_scale`
(median active per-class cost) so models generalize across ITC-2019
universities with different rule weights (e.g. `tg` w_dist=20 vs `lums` w_dist=5).
"""

from __future__ import annotations

import heapq
import math
import random
import time
from typing import Dict, List, Optional, Sequence, Set, Tuple

import numpy as np

from lns_env import (
    C_DD,
    C_DW,
    C_PR,
    C_SA,
    C_SD,
    C_ST,
    C_SW,
    C_WD,
    DestroyCandidate,
    LnsEnv,
)
import localsearch as LS

SCHEMA_VERSION = "lns-jepa-v1"
MAX_NODES = 16
NODE_FEAT_DIM = 16
EDGE_FEAT_DIM = 3
ACTION_FEAT_DIM = 16

FAMILY_NAMES = ("lns_baseline", "hard_pocket", "soft_group", "soft_coupled", "time_regret_pocket")
FAMILY_INDEX: Dict[str, int] = {name: i for i, name in enumerate(FAMILY_NAMES)}


def _clamp(v: float, lo: float = -5.0, hi: float = 5.0) -> float:
    if not math.isfinite(v):
        return 0.0
    if v < lo:
        return lo
    if v > hi:
        return hi
    return v


class _StaticGraphCache:
    """Static class/graph lookups cached once per LnsEnv instance."""

    def __init__(self, env: LnsEnv) -> None:
        n = env.n
        self.hard_sets: List[Set[int]] = [set(env.all_hard_nbrs[i]) for i in range(n)]
        self.soft_sets: List[Set[int]] = [set(env.soft_nbrs[i]) for i in range(n)]
        self.ext_nbrs: List[List[int]] = [
            sorted(self.hard_sets[i] | self.soft_sets[i]) for i in range(n)
        ]
        self.n_cands: List[int] = [len(env.pb.c_start[i]) for i in range(n)]
        self.log_ncands_norm: List[float] = [math.log1p(c) / 6.0 for c in self.n_cands]
        self.is_fixed_dom: List[float] = [1.0 if c <= 1 else 0.0 for c in self.n_cands]
        self.log_hdeg_norm: List[float] = [math.log1p(len(self.hard_sets[i])) / 5.0 for i in range(n)]
        self.log_sdeg_norm: List[float] = [math.log1p(len(self.soft_sets[i])) / 4.0 for i in range(n)]
        self.inv_hdeg: List[float] = [1.0 / len(s) if s else 0.0 for s in self.hard_sets]
        self.inv_sdeg: List[float] = [1.0 / len(s) if s else 0.0 for s in self.soft_sets]


def _get_static(env: LnsEnv) -> _StaticGraphCache:
    sc = getattr(env, "_feat_static_cache", None)
    if sc is None:
        sc = _StaticGraphCache(env)
        setattr(env, "_feat_static_cache", sc)
    return sc


class StepFeatureCache:
    """Lazy per-state cache shared across all B=16 proposals at a step."""

    def __init__(self, env: LnsEnv, state_scale: float, precomputed_treg: Optional[List[int]] = None) -> None:
        self.env = env
        self.static = _get_static(env)
        self.state_scale = state_scale
        self.inv_scale = 1.0 / max(1e-6, state_scale)
        n = env.n
        w_time = env.w_time
        w_dist = env.w_dist
        if precomputed_treg is not None:
            self.treg_arr = precomputed_treg
        else:
            tpen = env.tpen
            min_tpen = env.min_tpen
            chosen = env.pb.chosen
            self.treg_arr = [(tpen[i][int(chosen[i])] - min_tpen[i]) * w_time for i in range(n)]
        sc = env.sc
        self.sc_cost_arr: List[int] = [sc[i] * w_dist for i in range(n)]
        self.active_cost_arr: List[int] = [self.treg_arr[i] + self.sc_cost_arr[i] for i in range(n)]

        inv_s = self.inv_scale
        self.asinh_tr: List[float] = [_clamp(math.asinh(tr * inv_s) / 3.0) for tr in self.treg_arr]
        self.asinh_sc: List[float] = [_clamp(math.asinh(sv * inv_s) / 3.0) for sv in self.sc_cost_arr]

        self.viol_soft_cache: List[Optional[Set[int]]] = [None] * n
        self.cheapest_blk_cache: List[Optional[List[Set[int]]]] = [None] * n

    def time_regret(self, i: int) -> int:
        return self.treg_arr[i]

    def active_cost(self, i: int) -> int:
        return self.active_cost_arr[i]

    def viol_soft_set(self, i: int) -> Set[int]:
        s = self.viol_soft_cache[i]
        if s is not None:
            return s
        env = self.env
        if env.sc[i] <= 0:
            s = set()
            self.viol_soft_cache[i] = s
            return s
        pb = env.pb
        chosen = pb.chosen
        ki = int(chosen[i])
        c_dmask = pb.c_dmask
        c_wmask = pb.c_wmask
        c_start = pb.c_start
        c_len = pb.c_len
        c_dicts = pb.c_dicts
        si, li = int(c_start[i][ki]), int(c_len[i][ki])
        dmi, wmi = int(c_dmask[i][ki]), int(c_wmask[i][ki])
        s = set()
        for (j, code, par, pen, reverse) in env.rel[i]:
            if pen <= 0 or j in s:
                continue
            kj = int(chosen[j])
            if kj < 0:
                continue
            if code == C_SA:
                if (dmi & int(c_dmask[j][kj])) != 0 and (wmi & int(c_wmask[j][kj])) != 0:
                    sj = int(c_start[j][kj])
                    if si < sj + int(c_len[j][kj]) and sj < si + li:
                        s.add(j)
            elif code == C_SD:
                a, b = (int(c_dmask[j][kj]), dmi) if reverse else (dmi, int(c_dmask[j][kj]))
                if (a & ~b) != 0 and (b & ~a) != 0:
                    s.add(j)
            elif code == C_DD:
                if (dmi & int(c_dmask[j][kj])) != 0:
                    s.add(j)
            elif code == C_WD:
                if (dmi & int(c_dmask[j][kj])) != 0 and (wmi & int(c_wmask[j][kj])) != 0:
                    sj = int(c_start[j][kj])
                    if max(si + li, sj + int(c_len[j][kj])) - min(si, sj) > par:
                        s.add(j)
            elif code == C_SW:
                a, b = (int(c_wmask[j][kj]), wmi) if reverse else (wmi, int(c_wmask[j][kj]))
                if (a & ~b) != 0 and (b & ~a) != 0:
                    s.add(j)
            elif code == C_DW:
                if (wmi & int(c_wmask[j][kj])) != 0:
                    s.add(j)
            elif code == C_ST:
                sj = int(c_start[j][kj])
                ej = sj + int(c_len[j][kj])
                ei = si + li
                if not ((si <= sj and ej <= ei) or (sj <= si and ei <= ej)):
                    s.add(j)
            elif code == C_PR:
                d_a, d_b = (c_dicts[j][kj], c_dicts[i][ki]) if reverse else (c_dicts[i][ki], c_dicts[j][kj])
                if LS.SC.pair_violated("Precedence", d_a, d_b, par, {}, None):
                    s.add(j)
        self.viol_soft_cache[i] = s
        return s

    def cheapest_blockers(self, i: int) -> List[Set[int]]:
        res = self.cheapest_blk_cache[i]
        if res is not None:
            return res
        env = self.env
        res = []
        for k in env.cheapest_cands[i]:
            bs = set(env.pb.violated_partners(i, k))
            bs.discard(i)
            res.append(bs)
        self.cheapest_blk_cache[i] = res
        return res


def _compute_scale_and_treg(env: LnsEnv) -> Tuple[float, List[int]]:
    w_time = env.w_time
    w_dist = env.w_dist
    tpen = env.tpen
    min_tpen = env.min_tpen
    chosen = env.pb.chosen
    sc = env.sc
    n = env.n
    treg_arr = [(tpen[i][int(chosen[i])] - min_tpen[i]) * w_time for i in range(n)]
    pos = [treg_arr[i] + sc[i] * w_dist for i in range(n)]
    pos_nz = [c for c in pos if c > 0]
    if pos_nz:
        return max(1.0, float(np.median(pos_nz))), treg_arr
    return max(1.0, float(w_time + w_dist)), treg_arr


def compute_state_scale(env: LnsEnv) -> float:
    scale, _ = _compute_scale_and_treg(env)
    return scale


def _select_nodes(
    env: LnsEnv,
    cand: DestroyCandidate,
    cache: StepFeatureCache,
) -> List[int]:
    ruin_list = cand.classes
    ruin_set = set(ruin_list)
    seed = cand.seed_cls if cand.seed_cls in ruin_set else ruin_list[0]
    ac = cache.active_cost_arr

    others = [c for c in ruin_list if c != seed]
    if len(others) > 1:
        others.sort(key=lambda c: (-ac[c], c))
    nodes = [seed] + others
    if len(nodes) >= MAX_NODES:
        return nodes[:MAX_NODES]

    touch_counts: Dict[int, int] = {}
    ext_nbrs = cache.static.ext_nbrs
    for c in ruin_list:
        for j in ext_nbrs[c]:
            if j not in ruin_set:
                touch_counts[j] = touch_counts.get(j, 0) + 1

    if touch_counts:
        need = MAX_NODES - len(nodes)
        if len(touch_counts) <= need:
            anchors = sorted(touch_counts.keys(), key=lambda j: (-touch_counts[j], -ac[j], j))
            nodes.extend(anchors)
        else:
            top = heapq.nlargest(need, touch_counts.items(), key=lambda kv: (kv[1], ac[kv[0]], -kv[0]))
            nodes.extend(j for j, _ in top)

    return nodes


def _extract_subgraph_on_nodes(
    env: LnsEnv,
    nodes_ids: Sequence[int],
    cand: DestroyCandidate,
    cache: StepFeatureCache,
) -> Tuple[np.ndarray, np.ndarray, np.ndarray]:
    m = len(nodes_ids)
    nf_rows = [[0.0] * NODE_FEAT_DIM for _ in range(MAX_NODES)]
    node_mask = np.zeros((MAX_NODES,), dtype=np.float32)
    node_mask[:m] = 1.0
    adj = np.zeros((MAX_NODES, MAX_NODES, EDGE_FEAT_DIM), dtype=np.float32)

    st = cache.static
    treg_arr = cache.treg_arr
    sc_cost_arr = cache.sc_cost_arr
    asinh_tr = cache.asinh_tr
    asinh_sc = cache.asinh_sc
    ruin_set = set(cand.classes)
    seed_cls = cand.seed_cls

    viol_sets = [cache.viol_soft_set(i) for i in nodes_ids]

    for row, i in enumerate(nodes_ids):
        tr = treg_arr[i]
        s_cost = sc_cost_arr[i]
        h_set = st.hard_sets[i]
        s_set = st.soft_sets[i]
        v_set = viol_sets[row]

        int_h = len(ruin_set & h_set) * st.inv_hdeg[i] if h_set else 0.0
        int_s = len(ruin_set & s_set) * st.inv_sdeg[i] if s_set else 0.0

        if tr > 0:
            blk_sets = cache.cheapest_blockers(i)
            tot_blk = 0
            int_blk = 0
            for bs in blk_sets:
                if bs:
                    tot_blk += len(bs)
                    int_blk += len(bs & ruin_set)
            if tot_blk == 0:
                blk_ruin_frac = 1.0
                ext_blk_norm = 0.0
            else:
                ext_blk = tot_blk - int_blk
                blk_ruin_frac = int_blk / float(tot_blk)
                avg_ext = ext_blk / float(len(blk_sets))
                ext_blk_norm = 1.0 if avg_ext >= 4.0 else (avg_ext * 0.25)
        else:
            blk_ruin_frac = 0.0
            ext_blk_norm = 0.0

        if v_set:
            v_int = len(v_set & ruin_set)
            v_ext = len(v_set) - v_int
            v_int_norm = 1.0 if v_int >= 6 else (v_int / 6.0)
            v_ext_norm = 1.0 if v_ext >= 6 else (v_ext / 6.0)
        else:
            v_int_norm = 0.0
            v_ext_norm = 0.0

        r_vals = nf_rows[row]
        r_vals[0] = 1.0 if i in ruin_set else 0.0
        r_vals[1] = 1.0 if i == seed_cls else 0.0
        r_vals[2] = asinh_tr[i]
        r_vals[3] = asinh_sc[i]
        r_vals[4] = 1.0 if tr > 0 else 0.0
        r_vals[5] = 1.0 if s_cost > 0 else 0.0
        r_vals[6] = st.log_ncands_norm[i]
        r_vals[7] = st.is_fixed_dom[i]
        r_vals[8] = st.log_hdeg_norm[i]
        r_vals[9] = st.log_sdeg_norm[i]
        r_vals[10] = int_h
        r_vals[11] = int_s
        r_vals[12] = blk_ruin_frac
        r_vals[13] = ext_blk_norm
        r_vals[14] = v_int_norm
        r_vals[15] = v_ext_norm

    node_feats = np.asarray(nf_rows, dtype=np.float32)

    for r1 in range(m):
        u = nodes_ids[r1]
        h_u = st.hard_sets[u]
        s_u = st.soft_sets[u]
        v_u = viol_sets[r1]
        for r2 in range(r1 + 1, m):
            v = nodes_ids[r2]
            if v in h_u:
                adj[r1, r2, 0] = 1.0
                adj[r2, r1, 0] = 1.0
            if v in s_u:
                adj[r1, r2, 1] = 1.0
                adj[r2, r1, 1] = 1.0
            if v in v_u:
                adj[r1, r2, 2] = 1.0
                adj[r2, r1, 2] = 1.0

    return node_feats, node_mask, adj


def _extract_action_feats(
    cand: DestroyCandidate,
    nodes_ids: Sequence[int],
    node_feats: np.ndarray,
    state_scale: float,
    step_frac: float,
    stag_norm: float,
) -> np.ndarray:
    act = np.zeros((ACTION_FEAT_DIM,), dtype=np.float32)
    f_idx = FAMILY_INDEX.get(cand.kind, 0)
    act[f_idx] = 1.0

    inv_scale = 1.0 / max(1e-6, state_scale)
    n_ruin = max(1, len(cand.classes))
    act[5] = min(1.0, len(cand.classes) / float(MAX_NODES))
    act[6] = _clamp(math.asinh(cand.time_regret_sum * inv_scale) / 4.0)
    act[7] = _clamp(math.asinh(cand.soft_cost_sum * inv_scale) / 4.0)

    # Aggregate over ruin nodes captured in the subgraph
    in_r_rows = [r for r in range(len(nodes_ids)) if node_feats[r, 0] > 0.5]
    if in_r_rows:
        n_ir = float(len(in_r_rows))
        act[8] = sum(1.0 for r in in_r_rows if (node_feats[r, 4] > 0.5 or node_feats[r, 5] > 0.5)) / n_ir
        act[9] = sum(float(node_feats[r, 6]) for r in in_r_rows) / n_ir
        act[10] = sum(float(node_feats[r, 10]) for r in in_r_rows) / n_ir
        act[11] = sum(float(node_feats[r, 11]) for r in in_r_rows) / n_ir
        reg_rows = [r for r in in_r_rows if node_feats[r, 4] > 0.5]
        if reg_rows:
            n_reg = float(len(reg_rows))
            act[12] = sum(float(node_feats[r, 12]) for r in reg_rows) / n_reg
            act[13] = sum(float(node_feats[r, 13]) for r in reg_rows) / n_reg

    act[14] = _clamp(step_frac, 0.0, 1.0)
    act[15] = _clamp(stag_norm, 0.0, 1.0)
    return act


def extract_candidate_subgraph(
    env: LnsEnv,
    cand: DestroyCandidate,
    state_scale: float,
    step_frac: float,
    stag_norm: float,
    precomputed_cache: Optional[StepFeatureCache] = None,
) -> Tuple[List[int], np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
    cache = precomputed_cache if precomputed_cache is not None else StepFeatureCache(env, state_scale)
    nodes_ids = _select_nodes(env, cand, cache)
    node_feats, node_mask, adj = _extract_subgraph_on_nodes(env, nodes_ids, cand, cache)
    act = _extract_action_feats(cand, nodes_ids, node_feats, state_scale, step_frac, stag_norm)
    return nodes_ids, node_feats, node_mask, adj, act


def extract_post_subgraph_on_nodes(
    env: LnsEnv,
    nodes_ids: Sequence[int],
    cand: DestroyCandidate,
    state_scale: float,
    step_frac: float = 0.0,
    stag_norm: float = 0.0,
    post_cache: Optional[StepFeatureCache] = None,
) -> Tuple[np.ndarray, np.ndarray]:
    """Extract post-move (node_feats, adj) on the exact same node order & pre-move scale."""
    del step_frac, stag_norm
    cache = post_cache if post_cache is not None else StepFeatureCache(env, state_scale)
    node_feats, _mask, adj = _extract_subgraph_on_nodes(env, nodes_ids, cand, cache)
    return node_feats, adj


def extract_batch_features(
    env: LnsEnv,
    candidates: Sequence[DestroyCandidate],
    step_frac: float,
    stag_norm: float,
) -> Tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray, float, List[List[int]]]:
    state_scale, treg_arr = _compute_scale_and_treg(env)
    cache = StepFeatureCache(env, state_scale, precomputed_treg=treg_arr)
    b = len(candidates)
    nodes = np.zeros((b, MAX_NODES, NODE_FEAT_DIM), dtype=np.float32)
    mask = np.zeros((b, MAX_NODES), dtype=np.float32)
    adj = np.zeros((b, MAX_NODES, MAX_NODES, EDGE_FEAT_DIM), dtype=np.float32)
    act = np.zeros((b, ACTION_FEAT_DIM), dtype=np.float32)
    nodes_ids_list: List[List[int]] = []

    for idx, cand in enumerate(candidates):
        n_ids, nf, nm, ad, af = extract_candidate_subgraph(
            env, cand, state_scale, step_frac, stag_norm, precomputed_cache=cache
        )
        nodes[idx] = nf
        mask[idx] = nm
        adj[idx] = ad
        act[idx] = af
        nodes_ids_list.append(n_ids)

    return nodes, mask, adj, act, state_scale, nodes_ids_list


def _self_test() -> None:
    print("Running lns_features.py self-tests...")
    for name, meta_path, sol_path in [
        ("tg-fal17-cold", "itc2019-benchmark/out/tg-fal17/meta.json", "itc2019-benchmark/out/tg-fal17/sol-localsearch-full.json"),
        ("tg-spr18-cold", "itc2019-benchmark/out/tg-spr18/meta.json", "itc2019-benchmark/out/tg-spr18/test/sol-ls-fixed.json"),
    ]:
        env = LnsEnv(meta_path, sol_path)
        rng = random.Random(1)
        # Warm static cache once before timing
        cands0 = env.propose_candidates(rng, num_candidates=16)
        _ = extract_batch_features(env, cands0, 0.1, 0.0)

        latencies_ms: List[float] = []
        for step in range(25):
            cands = env.propose_candidates(rng, num_candidates=16)
            t0 = time.perf_counter()
            nodes, mask, adj, act, scale, nids = extract_batch_features(env, cands, step / 25.0, 0.2)
            latencies_ms.append((time.perf_counter() - t0) * 1000.0)

            assert nodes.shape == (16, MAX_NODES, NODE_FEAT_DIM) and nodes.dtype == np.float32
            assert mask.shape == (16, MAX_NODES) and mask.dtype == np.float32
            assert adj.shape == (16, MAX_NODES, MAX_NODES, EDGE_FEAT_DIM) and adj.dtype == np.float32
            assert act.shape == (16, ACTION_FEAT_DIM) and act.dtype == np.float32
            assert np.isfinite(nodes).all() and np.isfinite(adj).all() and np.isfinite(act).all()

            if step == 0 and name == "tg-fal17-cold":
                # Scale invariance check: scale weights 10x -> features must match < 1e-6!
                env_scaled = LnsEnv(meta_path, sol_path)
                env_scaled.w_time *= 10
                env_scaled.w_dist *= 10
                env_scaled.cur_cost *= 10
                cands_scaled = [
                    DestroyCandidate(
                        kind=c.kind,
                        seed_cls=c.seed_cls,
                        classes=c.classes,
                        raw_cost_score=c.raw_cost_score * 10.0,
                        time_regret_sum=c.time_regret_sum * 10.0,
                        soft_cost_sum=c.soft_cost_sum * 10.0,
                        heur_score=c.heur_score * 10.0,
                    )
                    for c in cands
                ]
                ns, ms, ads, acs, sc_s, nid_s = extract_batch_features(env_scaled, cands_scaled, step / 25.0, 0.2)
                assert nid_s == nids, "node selection order drifted under uniform 10x weight scaling"
                diff_n = float(np.max(np.abs(nodes - ns)))
                diff_a = float(np.max(np.abs(adj - ads)))
                diff_act = float(np.max(np.abs(act - acs)))
                max_diff = max(diff_n, diff_a, diff_act)
                assert max_diff < 1e-6, f"scale invariance violated: max_diff={max_diff}"
                print(f"  [{name}] Scale invariance 10x PASSED: max_abs_diff={max_diff:.2e} (scale {scale:.1f} -> {sc_s:.1f})")

                # Post-state transition + rollback parity check
                tested_post = False
                for idx, c in enumerate(cands):
                    res = env.evaluate_destroy_trial(c.classes, rng, repair_mode="smart3", commit=False)
                    if res.feasible and res.delta_cost < 0 and res.chosen_map is not None:
                        old_map = {i: int(env.pb.chosen[i]) for i in res.chosen_map}
                        env.apply_chosen_map(res.chosen_map)
                        post_nf, post_adj = extract_post_subgraph_on_nodes(env, nids[idx], c, scale)
                        post_diff = float(np.max(np.abs(post_nf - nodes[idx])))
                        assert post_diff > 1e-4, "expected post_node_feats to reflect LNS transition"
                        # Restore and verify bit-exact recovery
                        env.apply_chosen_map(old_map)
                        rest_nf, rest_adj = extract_post_subgraph_on_nodes(env, nids[idx], c, scale)
                        assert float(np.max(np.abs(rest_nf - nodes[idx]))) == 0.0
                        assert float(np.max(np.abs(rest_adj - adj[idx]))) == 0.0
                        assert env.verify_incremental_cost() == 0
                        print(f"  [{name}] Post-state transition PASSED: post_max_diff={post_diff:.4f}, rollback_diff=0.0")
                        tested_post = True
                        break
                assert tested_post, "expected at least one improving move for post-state test"

        mean_ms = sum(latencies_ms) / len(latencies_ms)
        p90_ms = float(np.percentile(latencies_ms, 90))
        print(f"  [{name}] Batch(B=16) extraction latency: mean={mean_ms:.3f} ms, p90={p90_ms:.3f} ms")


if __name__ == "__main__":
    _self_test()
