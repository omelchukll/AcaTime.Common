#!/usr/bin/env python3
"""Exact incremental ITC-2019 LNS environment & structured destroy proposals.

Reproduces the incremental bitmask objective and hard/soft predicates of
`itc2019-benchmark/tools/lns.py`, while adding:
  - exact zero-drift trial + rollback evaluation,
  - multi-order (`smart3`) deterministic/randomized greedy repair,
  - 5 structured destroy-neighborhood families (`lns_baseline`, `hard_pocket`,
    `soft_group`, `soft_coupled`, `time_regret_pocket`).
"""

from __future__ import annotations

from dataclasses import dataclass
import json
import os
import random
import sys
import time
from typing import Dict, List, Optional, Sequence, Set, Tuple

import localsearch as LS

# soft constraint codes (matching tools/lns.py)
C_SA = 0  # SameAttendees / NotOverlap
C_SD = 1  # SameDays
C_DD = 2  # DifferentDays
C_WD = 3  # WorkDay(param)
C_SW = 4  # SameWeeks
C_DW = 5  # DifferentWeeks
C_ST = 6  # SameTime
C_PR = 7  # Precedence (asymmetric)


def norm_soft(meta: dict) -> List[List[Tuple[int, int, int, int, bool]]]:
    """Per class: list of (other_idx, code, param, penalty, reverse)."""
    idx = {c["classId"]: i for i, c in enumerate(meta["classes"])}
    rel: List[List[Tuple[int, int, int, int, bool]]] = [[] for _ in meta["classes"]]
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
        pen = int(d["penalty"])
        for a in range(len(ids)):
            for b in range(a + 1, len(ids)):
                i, j = ids[a], ids[b]
                rel[i].append((j, code, par, pen, False))
                rel[j].append((i, code, par, pen, True))
    return rel


@dataclass
class DestroyCandidate:
    kind: str
    seed_cls: int
    classes: Tuple[int, ...]
    raw_cost_score: float
    time_regret_sum: float
    soft_cost_sum: float
    heur_score: float


@dataclass
class TrialResult:
    feasible: bool
    delta_cost: int
    new_cost: int
    repair_us: float
    n_changed: int
    chosen_map: Optional[Dict[int, int]]


class LnsEnv:
    """Fast exact incremental ITC-2019 time+distribution LNS environment."""

    def __init__(self, meta_path: str, sol_path: str) -> None:
        self.meta_path = meta_path
        self.sol_path = sol_path
        with open(meta_path) as f:
            self.meta = json.load(f)
        with open(sol_path) as f:
            self.init_sol = json.load(f)

        self.pb = LS.Problem(self.meta)
        self.w_time = int(self.meta["weights"]["time"])
        self.w_dist = int(self.meta["weights"]["distribution"])
        self.n = len(self.pb.ids)

        self.tpen: List[List[int]] = [
            [int(t.get("penalty", 0)) for t in c["times"]]
            for c in self.meta["classes"]
        ]
        self.min_tpen: List[int] = [min(tps) if tps else 0 for tps in self.tpen]
        self.rel = norm_soft(self.meta)

        self.hard_nbrs: List[List[int]] = [
            [int(x) for x in self.pb.nbr[i]] for i in range(self.n)
        ]
        all_h: List[Set[int]] = [set(self.hard_nbrs[i]) for i in range(self.n)]
        for i in range(self.n):
            for (j, _tc, _par, _rev) in self.pb.spc[i]:
                all_h[i].add(j)
        self.all_hard_nbrs: List[List[int]] = [sorted(s) for s in all_h]
        self.soft_nbrs: List[List[int]] = [
            sorted({j for (j, _code, _par, _pen, _rev) in self.rel[i]})
            for i in range(self.n)
        ]

        # Precompute top-3 cheapest time candidate indices per class for regret-pocket mining.
        self.cheapest_cands: List[List[int]] = [
            sorted(range(len(self.tpen[i])), key=lambda k, tps=self.tpen[i]: (tps[k], int(self.pb.block_pen[i][k])))[:3]
            for i in range(self.n)
        ]

        self.soft_groups: List[List[int]] = []
        self.group_by_class: List[List[int]] = [[] for _ in range(self.n)]
        for d in self.meta["distributions"]:
            if d.get("required"):
                continue
            base, _par = LS.norm_type(d["type"])
            if base not in (
                "SameAttendees", "NotOverlap", "SameDays", "DifferentDays",
                "SameWeeks", "DifferentWeeks", "SameTime", "WorkDay", "Precedence",
            ):
                continue
            ids = [self.pb.idx[cid] for cid in d["classes"] if cid in self.pb.idx]
            if len(ids) >= 3:
                gi = len(self.soft_groups)
                self.soft_groups.append(ids)
                for i in ids:
                    self.group_by_class[i].append(gi)

        for sc_entry in self.init_sol["classes"]:
            cid = sc_entry["classId"]
            if cid in self.pb.idx:
                self.pb.set_candidate(self.pb.idx[cid], int(sc_entry["candidate"]))

        hard = self.pb.all_violating_pairs()
        if hard:
            raise ValueError(f"Seed {sol_path} has {len(hard)} hard violations")

        self.sc: List[int] = [self.soft_of(i, int(self.pb.chosen[i])) for i in range(self.n)]
        self.soft_total: int = sum(self.sc) // 2
        self.time_total: int = sum(self.tpen[i][int(self.pb.chosen[i])] for i in range(self.n))
        self.cur_cost: int = self.time_total * self.w_time + self.soft_total * self.w_dist
        self.init_cost: int = self.cur_cost
        self.best_cost: int = self.cur_cost
        self.best_chosen = self.pb.chosen.copy()

    def soft_viol(self, i: int, k: int, j: int, kj: int, code: int, par: int, reverse: bool = False) -> bool:
        pb = self.pb
        if reverse:
            i, j, k, kj = j, i, kj, k
        if code == C_SA:
            dm = pb.c_dmask[i][k] & pb.c_dmask[j][kj]
            if dm == 0:
                return False
            wm = pb.c_wmask[i][k] & pb.c_wmask[j][kj]
            if wm == 0:
                return False
            s = pb.c_start[i][k]
            l = pb.c_len[i][k]
            sj = pb.c_start[j][kj]
            lj = pb.c_len[j][kj]
            return bool(s < sj + lj and sj < s + l)
        if code == C_SD:
            a = pb.c_dmask[i][k]
            b = pb.c_dmask[j][kj]
            return not ((a & ~b) == 0 or (b & ~a) == 0)
        if code == C_DD:
            return (pb.c_dmask[i][k] & pb.c_dmask[j][kj]) != 0
        if code == C_WD:
            dm = pb.c_dmask[i][k] & pb.c_dmask[j][kj]
            if dm == 0:
                return False
            wm = pb.c_wmask[i][k] & pb.c_wmask[j][kj]
            if wm == 0:
                return False
            s = min(pb.c_start[i][k], pb.c_start[j][kj])
            e = max(pb.c_start[i][k] + pb.c_len[i][k], pb.c_start[j][kj] + pb.c_len[j][kj])
            return bool(e - s > par)
        if code == C_SW:
            a = pb.c_wmask[i][k]
            b = pb.c_wmask[j][kj]
            return not ((a & ~b) == 0 or (b & ~a) == 0)
        if code == C_DW:
            return (pb.c_wmask[i][k] & pb.c_wmask[j][kj]) != 0
        if code == C_ST:
            sa = int(pb.c_start[i][k])
            ea = sa + int(pb.c_len[i][k])
            sb = int(pb.c_start[j][kj])
            eb = sb + int(pb.c_len[j][kj])
            return not ((sa <= sb and eb <= ea) or (sb <= sa and ea <= eb))
        if code == C_PR:
            return bool(LS.SC.pair_violated("Precedence", pb.c_dicts[i][k], pb.c_dicts[j][kj], par, {}, None))
        return False

    def soft_of(self, i: int, k: int) -> int:
        c = 0
        chosen = self.pb.chosen
        for (j, code, par, pen, reverse) in self.rel[i]:
            kj = int(chosen[j])
            if kj < 0:
                continue
            if self.soft_viol(i, k, j, kj, code, par, reverse):
                c += pen
        return c

    def time_regret(self, i: int) -> int:
        return (self.tpen[i][int(self.pb.chosen[i])] - self.min_tpen[i]) * self.w_time

    def time_pen_cost(self, i: int) -> int:
        return self.tpen[i][int(self.pb.chosen[i])] * self.w_time

    def class_active_cost(self, i: int) -> int:
        return self.time_regret(i) + self.sc[i] * self.w_dist

    def verify_incremental_cost(self) -> int:
        """Recompute total cost & verify zero drift against incremental tracking."""
        full_sc = [self.soft_of(i, int(self.pb.chosen[i])) for i in range(self.n)]
        full_soft = sum(full_sc) // 2
        full_time = sum(self.tpen[i][int(self.pb.chosen[i])] for i in range(self.n))
        full_cost = full_time * self.w_time + full_soft * self.w_dist
        for i in range(self.n):
            if full_sc[i] != self.sc[i]:
                raise AssertionError(f"sc mismatch at {i}: cached={self.sc[i]} full={full_sc[i]}")
        if full_soft != self.soft_total or full_time != self.time_total or full_cost != self.cur_cost:
            raise AssertionError(
                f"cost mismatch: cached={self.cur_cost} (t={self.time_total}, s={self.soft_total}) "
                f"full={full_cost} (t={full_time}, s={full_soft})"
            )
        return self.cur_cost - full_cost

    def _build_candidate(self, kind: str, seed_cls: int, classes_seq: Sequence[int]) -> DestroyCandidate:
        uniq = tuple(dict.fromkeys(int(c) for c in classes_seq))
        t_reg = float(sum(self.time_regret(i) for i in uniq))
        s_sum = float(sum(self.sc[i] * self.w_dist for i in uniq))
        raw = t_reg + s_sum
        denom = max(1.0, len(uniq)) ** 0.5
        heur = (t_reg + 0.5 * s_sum) / denom
        return DestroyCandidate(
            kind=kind,
            seed_cls=int(seed_cls),
            classes=uniq,
            raw_cost_score=raw,
            time_regret_sum=t_reg,
            soft_cost_sum=s_sum,
            heur_score=heur,
        )

    def _active_lists(self) -> Tuple[List[int], List[float], List[int], List[int]]:
        active_cost: List[int] = []
        weights_cost: List[float] = []
        active_treg: List[int] = []
        active_soft: List[int] = []
        for i in range(self.n):
            tr = self.time_regret(i)
            sc_i = self.sc[i]
            if tr > 0 or sc_i > 0:
                active_cost.append(i)
                weights_cost.append(float(tr + sc_i * self.w_dist))
            if tr > 0:
                active_treg.append(i)
            if sc_i > 0:
                active_soft.append(i)
        return active_cost, weights_cost, active_treg, active_soft

    def sample_lns_baseline_candidate(
        self,
        rng: random.Random,
        ruin_min: int = 4,
        ruin_max: int = 10,
        group_ruin: bool = True,
        group_prob: float = 0.5,
    ) -> DestroyCandidate:
        active = [
            i for i in range(self.n)
            if self.tpen[i][int(self.pb.chosen[i])] > 0 or self.sc[i] > 0
        ]
        seed_i = rng.choice(active) if (active and rng.random() < 0.85) else rng.randrange(self.n)
        k_ruin = rng.randint(ruin_min, ruin_max)
        ruin = {seed_i}
        if group_ruin and self.soft_groups and rng.random() < group_prob:
            weights = [max(1, sum(self.sc[i] for i in g)) for g in self.soft_groups]
            gi = rng.choices(range(len(self.soft_groups)), weights=weights, k=1)[0]
            members = self.soft_groups[gi]
            seed_i = rng.choice(members)
            ruin = set(members)
            k_ruin = max(k_ruin, len(ruin))
        nbrs = self.hard_nbrs[seed_i]
        if nbrs:
            take = min(len(nbrs), max(1, k_ruin // 2))
            for j in rng.sample(nbrs, take):
                ruin.add(j)
        while len(ruin) < k_ruin:
            ruin.add(rng.randrange(self.n))
        return self._build_candidate("lns_baseline", seed_i, sorted(ruin))

    def propose_candidates(
        self,
        rng: random.Random,
        num_candidates: int = 16,
        ruin_min: int = 4,
        ruin_max: int = 10,
    ) -> List[DestroyCandidate]:
        active_cost, weights_cost, active_treg, active_soft = self._active_lists()
        violated_groups = [
            (gi, sum(self.sc[i] for i in g))
            for gi, g in enumerate(self.soft_groups)
            if any(self.sc[i] > 0 for i in g)
        ]

        families = ("lns_baseline", "hard_pocket", "soft_group", "soft_coupled", "time_regret_pocket")
        out: List[DestroyCandidate] = []
        seen: Set[frozenset] = set()
        attempts = 0
        max_attempts = max(num_candidates * 6, 40)

        while len(out) < num_candidates and attempts < max_attempts:
            kind = families[attempts % len(families)]
            attempts += 1
            cand: Optional[DestroyCandidate] = None

            if kind == "lns_baseline":
                cand = self.sample_lns_baseline_candidate(rng, ruin_min, ruin_max, group_ruin=True, group_prob=0.5)

            elif kind == "hard_pocket":
                seed_i = rng.choices(active_cost, weights=weights_cost, k=1)[0] if active_cost else rng.randrange(self.n)
                k_target = rng.randint(ruin_min, ruin_max)
                ruin = [seed_i]
                ruin_set = {seed_i}
                frontier = list(self.all_hard_nbrs[seed_i])
                rng.shuffle(frontier)
                # Rank frontier mildly toward higher active cost
                frontier.sort(key=lambda j: self.class_active_cost(j), reverse=True)
                for j in frontier:
                    if j not in ruin_set:
                        ruin_set.add(j)
                        ruin.append(j)
                        if len(ruin) >= k_target:
                            break
                if len(ruin) < k_target:
                    two_hop: List[int] = []
                    for mid in ruin[:4]:
                        for j in self.all_hard_nbrs[mid]:
                            if j not in ruin_set:
                                two_hop.append(j)
                    rng.shuffle(two_hop)
                    for j in two_hop:
                        if j not in ruin_set:
                            ruin_set.add(j)
                            ruin.append(j)
                            if len(ruin) >= k_target:
                                break
                cand = self._build_candidate("hard_pocket", seed_i, ruin)

            elif kind == "soft_group":
                if violated_groups:
                    gis = [x[0] for x in violated_groups]
                    gws = [max(1, x[1]) for x in violated_groups]
                    gi = rng.choices(gis, weights=gws, k=1)[0]
                elif self.soft_groups:
                    gi = rng.randrange(len(self.soft_groups))
                else:
                    gi = -1
                if gi >= 0:
                    members = list(self.soft_groups[gi])
                    ruin_set = set(members)
                    seed_i = max(members, key=self.class_active_cost)
                    # Add up to 2 shared hard blockers blocking members
                    blk_counts: Dict[int, int] = {}
                    for m in members:
                        for j in self.all_hard_nbrs[m]:
                            if j not in ruin_set:
                                blk_counts[j] = blk_counts.get(j, 0) + 1
                    extra = sorted(blk_counts.items(), key=lambda kv: (kv[1], self.class_active_cost(kv[0])), reverse=True)
                    for j, _cnt in extra[:2]:
                        ruin_set.add(j)
                        members.append(j)
                    cand = self._build_candidate("soft_group", seed_i, members)

            elif kind == "soft_coupled":
                if active_soft:
                    s_weights = [max(1, self.sc[i]) for i in active_soft]
                    seed_i = rng.choices(active_soft, weights=s_weights, k=1)[0]
                else:
                    seed_i = rng.randrange(self.n)
                k_target = rng.randint(ruin_min, ruin_max)
                ruin = [seed_i]
                ruin_set = {seed_i}
                k_seed = int(self.pb.chosen[seed_i])
                viol_partners: List[Tuple[int, int]] = []
                for (j, code, par, pen, reverse) in self.rel[seed_i]:
                    kj = int(self.pb.chosen[j])
                    if kj >= 0 and self.soft_viol(seed_i, k_seed, j, kj, code, par, reverse):
                        viol_partners.append((pen, j))
                viol_partners.sort(reverse=True)
                for _pen, j in viol_partners:
                    if j not in ruin_set:
                        ruin_set.add(j)
                        ruin.append(j)
                        if len(ruin) >= k_target:
                            break
                # Add shared hard blockers of the violated soft cluster
                if len(ruin) < k_target:
                    blk: Dict[int, int] = {}
                    for m in ruin:
                        for j in self.all_hard_nbrs[m]:
                            if j not in ruin_set:
                                blk[j] = blk.get(j, 0) + 1
                    for j, _ in sorted(blk.items(), key=lambda kv: (kv[1], self.class_active_cost(kv[0])), reverse=True):
                        ruin_set.add(j)
                        ruin.append(j)
                        if len(ruin) >= k_target:
                            break
                cand = self._build_candidate("soft_coupled", seed_i, ruin)

            elif kind == "time_regret_pocket":
                if active_treg:
                    tr_weights = [max(1, self.time_regret(i)) for i in active_treg]
                    seed_i = rng.choices(active_treg, weights=tr_weights, k=1)[0]
                elif active_cost:
                    seed_i = rng.choices(active_cost, weights=weights_cost, k=1)[0]
                else:
                    seed_i = rng.randrange(self.n)
                k_target = rng.randint(ruin_min, ruin_max)
                ruin = [seed_i]
                ruin_set = {seed_i}
                # Mine exact hard blockers currently occupying the seed's top-3 cheapest time slots!
                blk_freq: Dict[int, int] = {}
                for k_cheap in self.cheapest_cands[seed_i]:
                    for j in self.pb.violated_partners(seed_i, k_cheap):
                        if j not in ruin_set:
                            blk_freq[j] = blk_freq.get(j, 0) + 1
                for j, _cnt in sorted(blk_freq.items(), key=lambda kv: (kv[1], self.class_active_cost(kv[0])), reverse=True):
                    ruin_set.add(j)
                    ruin.append(j)
                    if len(ruin) >= k_target:
                        break
                if len(ruin) < k_target:
                    for j in sorted(self.all_hard_nbrs[seed_i], key=self.class_active_cost, reverse=True):
                        if j not in ruin_set:
                            ruin_set.add(j)
                            ruin.append(j)
                            if len(ruin) >= k_target:
                                break
                cand = self._build_candidate("time_regret_pocket", seed_i, ruin)

            if cand is None or len(cand.classes) == 0:
                continue
            key = frozenset(cand.classes)
            if key in seen:
                continue
            seen.add(key)
            out.append(cand)

        while len(out) < num_candidates:
            cand = self.sample_lns_baseline_candidate(rng, ruin_min, ruin_max, group_ruin=False, group_prob=0.0)
            key = frozenset(cand.classes)
            if key not in seen:
                seen.add(key)
                out.append(cand)

        return out

    def _unassign_all(self, ruin: Sequence[int]) -> None:
        pb = self.pb
        for i in ruin:
            pb.chosen[i] = -1
            pb.cur_start[i] = 0
            pb.cur_len[i] = 0
            pb.cur_dmask[i] = 0
            pb.cur_wmask[i] = 0

    def _restore_old(self, old: Dict[int, int]) -> None:
        pb = self.pb
        for i in old:
            pb.chosen[i] = -1
            pb.cur_start[i] = 0
            pb.cur_len[i] = 0
            pb.cur_dmask[i] = 0
            pb.cur_wmask[i] = 0
        for i, k in old.items():
            pb.set_candidate(i, k)

    def _affected_of(self, ruin: Sequence[int]) -> Set[int]:
        affected = set(ruin)
        for i in ruin:
            for (j, _code, _par, _pen, _rev) in self.rel[i]:
                affected.add(j)
        return affected

    def _single_greedy_repair(
        self,
        order_ruin: Sequence[int],
        rng: random.Random,
        cand_cap: int,
    ) -> Optional[Dict[int, int]]:
        pb = self.pb
        repaired: Dict[int, int] = {}
        for i in order_ruin:
            best_k: Optional[int] = None
            best_key: Optional[Tuple[int, int]] = None
            nc = len(pb.c_start[i])
            order_k = list(range(nc))
            if nc > cand_cap:
                rng.shuffle(order_k)
                order_k = order_k[:cand_cap]
            for k in order_k:
                if pb.violated_partners(i, k):
                    continue
                key = (self.tpen[i][k] * self.w_time + self.soft_of(i, k) * self.w_dist, int(pb.block_pen[i][k]))
                if best_key is None or key < best_key:
                    best_k, best_key = k, key
            if best_k is None:
                return None
            pb.set_candidate(i, best_k)
            repaired[i] = best_k
        return repaired

    def _compute_cost_for_affected(self, ruin: Sequence[int], affected: Set[int], old: Dict[int, int]) -> Tuple[int, Dict[int, int]]:
        new_tt = self.time_total - sum(self.tpen[i][old[i]] for i in old) + sum(self.tpen[i][int(self.pb.chosen[i])] for i in ruin)
        new_sc_map: Dict[int, int] = {}
        delta_sc_sum = 0
        for i in affected:
            val = self.soft_of(i, int(self.pb.chosen[i]))
            new_sc_map[i] = val
            delta_sc_sum += val - self.sc[i]
        new_st = self.soft_total + (delta_sc_sum // 2)
        new_cost = new_tt * self.w_time + new_st * self.w_dist
        return new_cost, new_sc_map

    def evaluate_destroy_trial(
        self,
        ruin_classes: Sequence[int],
        rng: random.Random,
        cand_cap: int = 40,
        repair_mode: str = "greedy",
        commit: bool = False,
    ) -> TrialResult:
        t0 = time.perf_counter()
        ruin = list(dict.fromkeys(int(i) for i in ruin_classes))
        old = {i: int(self.pb.chosen[i]) for i in ruin}
        affected = self._affected_of(ruin)

        if repair_mode == "greedy":
            ord_rand = list(ruin)
            rng.shuffle(ord_rand)
            orderings = [ord_rand]
        elif repair_mode == "smart3":
            ord_mrv = sorted(ruin, key=lambda i: (len(self.pb.c_start[i]), -len(self.hard_nbrs[i])))
            ord_cost = sorted(ruin, key=lambda i: self.class_active_cost(i), reverse=True)
            ord_rand = list(ruin)
            rng.shuffle(ord_rand)
            orderings = [ord_mrv]
            if ord_cost != ord_mrv:
                orderings.append(ord_cost)
            if ord_rand != ord_mrv and ord_rand != ord_cost:
                orderings.append(ord_rand)
        else:
            raise ValueError(f"Unknown repair_mode={repair_mode}")

        best_cost: Optional[int] = None
        best_map: Optional[Dict[int, int]] = None
        best_sc_map: Optional[Dict[int, int]] = None

        for ordering in orderings:
            self._unassign_all(ruin)
            repaired = self._single_greedy_repair(ordering, rng, cand_cap)
            if repaired is not None:
                cand_cost, cand_sc_map = self._compute_cost_for_affected(ruin, affected, old)
                if best_cost is None or cand_cost < best_cost:
                    best_cost = cand_cost
                    best_map = repaired
                    best_sc_map = cand_sc_map
            self._restore_old(old)

        repair_us = (time.perf_counter() - t0) * 1_000_000.0
        if best_map is None or best_cost is None or best_sc_map is None:
            return TrialResult(
                feasible=False,
                delta_cost=0,
                new_cost=self.cur_cost,
                repair_us=repair_us,
                n_changed=0,
                chosen_map=None,
            )

        delta_cost = best_cost - self.cur_cost
        n_changed = sum(1 for i, k in best_map.items() if k != old[i])

        if commit:
            self.apply_chosen_map(best_map, cached_sc_map=best_sc_map, cached_new_cost=best_cost)

        return TrialResult(
            feasible=True,
            delta_cost=delta_cost,
            new_cost=best_cost,
            repair_us=repair_us,
            n_changed=n_changed,
            chosen_map=best_map,
        )

    def apply_chosen_map(
        self,
        chosen_map: Dict[int, int],
        cached_sc_map: Optional[Dict[int, int]] = None,
        cached_new_cost: Optional[int] = None,
        update_best: bool = True,
    ) -> int:
        if not chosen_map:
            return 0
        before = self.cur_cost
        ruin = list(chosen_map.keys())
        old = {i: int(self.pb.chosen[i]) for i in ruin}
        affected = self._affected_of(ruin)

        for i, k in chosen_map.items():
            self.pb.set_candidate(i, k)

        if cached_sc_map is not None and cached_new_cost is not None:
            new_tt = self.time_total - sum(self.tpen[i][old[i]] for i in old) + sum(self.tpen[i][chosen_map[i]] for i in ruin)
            delta_sc = sum(cached_sc_map[i] - self.sc[i] for i in affected)
            self.time_total = new_tt
            for i, v in cached_sc_map.items():
                self.sc[i] = v
            self.soft_total += delta_sc // 2
            self.cur_cost = self.time_total * self.w_time + self.soft_total * self.w_dist
        else:
            new_cost, new_sc = self._compute_cost_for_affected(ruin, affected, old)
            new_tt = self.time_total - sum(self.tpen[i][old[i]] for i in old) + sum(self.tpen[i][chosen_map[i]] for i in ruin)
            delta_sc = sum(new_sc[i] - self.sc[i] for i in affected)
            self.time_total = new_tt
            for i, v in new_sc.items():
                self.sc[i] = v
            self.soft_total += delta_sc // 2
            self.cur_cost = new_cost

        if update_best and self.cur_cost < self.best_cost:
            self.best_cost = self.cur_cost
            self.best_chosen = self.pb.chosen.copy()

        return self.cur_cost - before

    def restore_best(self) -> None:
        for i in range(self.n):
            self.pb.set_candidate(i, int(self.best_chosen[i]))
        self.sc = [self.soft_of(i, int(self.pb.chosen[i])) for i in range(self.n)]
        self.soft_total = sum(self.sc) // 2
        self.time_total = sum(self.tpen[i][int(self.pb.chosen[i])] for i in range(self.n))
        self.cur_cost = self.time_total * self.w_time + self.soft_total * self.w_dist

    def export_sol(self, out_path: str) -> None:
        out = dict(classes=[])
        for i, cid in enumerate(self.pb.ids):
            k = int(self.pb.chosen[i])
            t = self.meta["classes"][i]["times"][k]
            out["classes"].append(
                dict(
                    classId=cid,
                    candidate=k,
                    days=t["days"],
                    start=t["start"],
                    length=t["length"],
                    weeks=t["weeks"],
                    room=None,
                )
            )
        os.makedirs(os.path.dirname(os.path.abspath(out_path)), exist_ok=True)
        with open(out_path, "w") as f:
            json.dump(out, f)


def _self_test() -> None:
    meta = "itc2019-benchmark/out/tg-fal17/meta.json"
    sol = "itc2019-benchmark/out/tg-fal17/sol-targeted-7800.json"
    env = LnsEnv(meta, sol)
    assert env.verify_incremental_cost() == 0
    rng = random.Random(42)

    commits = 0
    trials = 0
    for step in range(50):
        cands = env.propose_candidates(rng, num_candidates=8, ruin_min=4, ruin_max=10)
        assert len(cands) == 8
        for c in cands[:2]:
            snap_chosen = env.pb.chosen.copy()
            snap_cost = env.cur_cost
            snap_sc = list(env.sc)
            mode = "greedy" if (trials % 2 == 0) else "smart3"
            res = env.evaluate_destroy_trial(c.classes, rng, cand_cap=40, repair_mode=mode, commit=False)
            trials += 1
            # Rollback must leave state bit-for-bit identical
            assert (env.pb.chosen == snap_chosen).all()
            assert env.cur_cost == snap_cost
            assert env.sc == snap_sc
            assert env.verify_incremental_cost() == 0
            assert len(env.pb.all_violating_pairs()) == 0
            if res.feasible and res.delta_cost < 0 and res.chosen_map is not None:
                applied_delta = env.apply_chosen_map(res.chosen_map)
                assert applied_delta == res.delta_cost
                assert env.verify_incremental_cost() == 0
                assert len(env.pb.all_violating_pairs()) == 0
                commits += 1
                break

    print(
        f"LnsEnv self-test PASSED: init={env.init_cost} final={env.cur_cost} "
        f"trials={trials} commits={commits} hard=0 drift=0"
    )


if __name__ == "__main__":
    _self_test()
