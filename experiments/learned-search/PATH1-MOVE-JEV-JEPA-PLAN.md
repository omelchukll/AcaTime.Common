# Path 1 Plan: Action-Conditioned Local Conflict-Graph Jev-JEPA inside `itc4`

Date: 2026-11-30  
Branch: `learned-decision-models` (base commit: `7b4487d`)  
Status: Active roadmap (**Stage 1 complete — non-ML heuristic baseline measured at `227,480` (+17.45% over Step 1)**; Stage 2 next)

---

## 1. Why Path 1 (and Why Previous Runtime Meta-Models Stalled)

Rigorous auditing on 2026-11-29 showed why earlier learned runtime attempts failed to beat `itc4` at fixed 60 s wall-clock:
1. **Macro checkpoint forks (L2/L3/Step 2) operate at the wrong granularity:** only 35–300 states exist, 2 s rollouts are dominated by stochastic RNG noise, and with 250 ms recovery trivial `argmax(imm_gain)` already hits top-1 `0.853` (Spearman `+0.9106`), beating Critic v3 (`0.667` / `+0.692`).
2. **Run-level trajectory JEPA (`WorldModel.cs`) lacks structural state:** 6 scalar trajectory numbers cannot distinguish a run with easy $D_0/D_1$ headroom left from a run trapped in $D_{\ge 2}$ cliques; within any fixed budget (`15s`, `30s`, `60s`, or `300s` 4-fold CV), the world model did not beat naive `best@t`.
3. **Meanwhile, Step 1 (`7b4487d`) proved where the real wall-clock leverage lives:** adding 1-hop/2-hop conflict topology (`ConflictTopologyAnalyzer.cs`) and blocker-aware `TryEvictChainMove` inside `itc4`'s fast millisecond loop delivered **+13.97%** (`192,812 vs 169,178`, paired $t = 4.89$, $p = 0.00048$, 11/12 wins).
4. **Even after Step 1, `TryEvictChainMove` (`Individual.cs`) is still mostly blind:** it picks a uniformly random series out of 936, clones the entire 7,485-slot `Individual` *before* checking whether any domain is promising, and reinserts evicted blockers in random domain order. Even in `strat-step2fix`, hotspot-targeted `ejection_chain` beat `continue` by `+4,422` mean (`median +810`, 15W/8L).

Path 1 moves **Jev-JEPA directly into this fast move/eviction loop**, where:
- transitions take ~1–10 ms and are **nearly deterministic** (no 2 s RNG rollout noise),
- 20 short runs yield **50,000–100,000 exact local transitions**,
- evaluating candidate moves in latent space avoids cloning the full 7,485-slot schedule until top-1/top-2 are chosen for exact solver verification.

---

## 2. True Action-Conditioned Jev-JEPA Architecture

The system follows the canonical division of labour from [JEV-JEPA-GOAL.md](JEV-JEPA-GOAL.md):

1. **State $s$ — Local Conflict Subgraph (`M <= 16` typed tokens):**
   - Centered on a candidate/hotspot series $u$ and up to 15 of its 1-hop neighbors (blockers in alternative domains and same-day teacher/group peers).
   - **Strictly instance-agnostic relational features only** (no raw teacher/group/faculty/series IDs, enabling zero-shot transfer to `api-scheduledata-s3.json`):
     - node role (`target` vs `neighbor`), relational edge flags (`blocks_u`, `same_teacher_day`, `same_group_day`, `can_2cycle_swap`),
     - local soft penalty / heat & rule-family heat,
     - `D0` (`FreeDomainCount`), `D1_raw`, `D1_ejectable` (`EjectableDomainCount`), `D2` (`MultiBlockerDomainCount`), `DomainSize`, `MinBlockers`,
     - series length, teacher/group day load & gap indicators around the current slot,
     - global search progress (`elapsed_frac`, `stagnation`, `score_gap`).

2. **Action $a$ — Concrete Candidate Move `(u -> domain d, blocker b)`:**
   - Fixed action vector encoding: destination day/pair features, `delta_pair`, `same_day`, blocker count (`0` / `1` / `2+`), blocker heat & blocker `D0` / `D1`, closed 2-cycle swap flag (`can_2cycle_swap`), and destination teacher/group day load & gap hints (cheaply readable without full schedule cloning).

3. **JEPA World Model (Joint-Embedding Predictive Architecture):**
   - **Context Encoder $E_\theta(s) \to z_s \in \mathbb{R}^d$:** compact 2-layer Set-Transformer ($d = 48\text{–}64$) over the `M <= 16` local tokens.
   - **EMA Target Encoder $E_{\bar{\theta}}(s') \to \bar{z}_{s'}$:** exponential moving average copy of $E_\theta$ (stop-gradient) encoding the **actual post-move local conflict subgraph $s'$** observed after applying move $a$.
   - **Action-Conditioned Predictor $P_\theta(z_s, a) \to \hat{z}_{s'}$:** predicts the next latent conflict-graph representation in $< 0.05\text{ ms}$ without cloning the 7,485-slot schedule.
   - **Training Loss:**
     $$\mathcal{L} = \mathcal{L}_{\text{value}} + \lambda_{\text{jepa}} \|\text{norm}(\hat{z}_{s'}) - \text{stopgrad}(\text{norm}(\bar{z}_{s'}))\|_2^2 + \lambda_{\text{vicreg}} \mathcal{L}_{\text{VICReg}}(z)$$
     where VICReg variance + covariance regularization explicitly prevents representation collapse (fixing the constant-output failure seen in `WorldModel.cs`). Learning from $\bar{z}_{s'}$ lets the encoder learn conflict-graph restructuring physics even on zero-delta plateau moves or failed reinsertions.

4. **Jev Policy & Value Head $V_\psi(z_s, \hat{z}_{s'}) \to (\hat{\Delta}_1, \hat{\Delta}_2, \hat{p}_{\text{feasible}})$:**
   - Predicts immediate 1-step exact gain $\hat{\Delta}_1$, 2-step follow-up gain $\hat{\Delta}_2$ (capturing delayed unlocks that greedy heuristics miss), and blocker-reinsertion feasibility $\hat{p}_{\text{feasible}}$.
   - **Live C# Execution:** Encode $s$ once ($z_s$), score $K = 16\text{–}32$ candidate `(u, d, b)` moves in latent space in `< 0.1 ms` total with **zero schedule cloning**, then clone and exact-verify only the top-1/top-2 candidates in the exact solver.

---

## 3. Five-Stage Gated Execution Plan

| Stage | Scope & Deliverable | Gate / Kill Criterion |
|---|---|---|
| **Stage 0: Housekeeping & Audit Lock-in** | Archive uncommitted Step 2 `RecoveryCritic` files to `archive/step2/`, revert solver edits to clean `7b4487d`, record 2026-11-29 audit errata, and lock in this plan. | `dotnet test` (10/10) and Release runner build pass on clean `7b4487d`; `docs/` untouched. |
| **Stage 1: Strong Non-ML Heuristic Baseline — DONE** | Implemented opt-in `EvictChainTopologyHeuristic` (`LocalConflictQueries.cs`, `TryEvictChainMoveHeuristic`: hotspot+explore targeting, O(20) pre-screening + 2-hop ranking, in-place touched-only trials with 0 clones on miss, `D0`-first blocker reinsertion). Paired 12v12 @ 60 s A/B (`ab_stage1_heuristic.sh`, `ab-stage1-heuristic.log`): `off` mean **`193,690`** (median `189,965`) vs `on` mean **`227,480`** (median **`226,270`**) -> **`+33,790` (`+17.45%`, paired $t = 6.90$, $p = 2.60 \times 10^{-5}$, 95% CI `[+23,008, +44,572]`, `12/12` wins)**. | **Measured honest non-ML baseline bar: `227,480` mean (`226,270` median).** Any Stage 3/4 learned Jev-JEPA must strictly beat this bar at equal 60 s wall-clock. |
| **Stage 2: Dense Local Transition Collector** | Add opt-in lightweight C# transition logger recording `50k–100k` exact local moves `(subgraph s, action a, subgraph s', delta_1, delta_2, feasible)` across `api-scheduledata.json` (train/val) and `api-scheduledata-s3.json` (unseen test), using one shared C# feature struct for zero train/serve skew. | `>= 50k` valid transitions collected; 100% deterministic train/serve feature parity verified by unit test. |
| **Stage 3: Offline Jev-JEPA Gate & 4-Way Ablation (PyTorch)** | Train Local Conflict-Graph Jev-JEPA and run grouped k-fold CV by run (`>= 3` seeds) + **zero-shot evaluation on `api-scheduledata-s3.json`**, comparing:<br>1) Step-1 random<br>2) Strong Non-ML Heuristic (Stage 1)<br>3) HGB / MLP baseline<br>4) Supervised Value-only (`jepa_w = 0`)<br>5) Full Action-Conditioned Jev-JEPA (`jepa_w > 0` + VICReg) | **Hard Kill Switch:** Jev-JEPA must statistically beat the Stage 1 non-ML heuristic on held-out top-1 / regret AND transfer positively to `s3` before any C# weight export is built. Inspect prediction variance to confirm no constant-offset collapse. |
| **Stage 4: C# Export & Live 60 s Wall-Clock A/B** | Export weights to JSON, implement pure-C# amortized inference (`< 0.1 ms` per candidate batch) with parity `< 1e-6`, and run paired 12v12 @ 60 s A/B vs Stage 1 non-ML heuristic on both `api-scheduledata.json` and `api-scheduledata-s3.json`. | Statistically significant live 60 s wall-clock win over the Stage 1 non-ML heuristic on equal CPU budget. |

---

## 4. Pre-Registered Anti-Mirage & Verification Contract

To prevent repeating earlier evaluation artifacts, every model and experiment in Path 1 must obey five mandatory rules:
1. **No budget or power-regime mixing:** Every offline correlation/ranking metric must be computed strictly within a single fixed wall-clock budget and power regime.
2. **No single-seed LOO claims:** All offline neural results must use **grouped k-fold CV by run** across **at least 3 random training seeds** (mean ± std reported).
3. **Mandatory trivial-baseline comparison:** Always benchmark every learned model against the simplest zero-ML heuristic (`heat + D0/D1` or `argmax(imm_gain)`) on the exact same splits.
4. **Zero train/serve skew:** One shared C# feature-extraction struct produces both training logs and live inference vectors, verified by automated parity tests (`< 1e-6`).
5. **Anti-collapse check:** Explicitly log `std(pred)` and prediction range during both offline evaluation and live C# runs so a constant-offset collapse is caught immediately.
