# Path 1 Plan: Action-Conditioned Local Conflict-Graph Jev-JEPA inside `itc4`

Date: 2026-11-30  
Branch: `learned-decision-models` (base commit: `f8f8c65`)  
Status: Active roadmap (**Stage 4b `inst1` (`N=12`, `+5,351.7` / `+2.36%`, `8W/4L`, `p=0.1948`) & Stage 4c partial `inst2-s3` (`N=7` clean `LPM=0` pairs before battery outage at `seed=8`: `+11,664.3` / `+0.71%`, `4W/3L`, `p=0.7774`, zero-shot `236.2 µs/call`, zero drifts) audited**)  
Next-Gen Design Spec: **[JEV-JEPA-V3-METASOLVER-DESIGN.md](JEV-JEPA-V3-METASOLVER-DESIGN.md)** (v3 Meta-Solver architecture, Modules A–D, ITC-2019 + AcaTime protocol, Milestones 1–2, paper blueprint).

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
| **Stage 2: Dense Local Transition Collector — DONE** | Implemented shared `LocalMoveFeatures.cs` (`move-jepa-v1`: `MaxNodes=16`, `NodeFeatDim=20`, `ActionFeatDim=22`, `ContextFeatDim=3`), `MoveTransitionCollector.cs`, `CheapEvaluationEngine.GetSeriesDateCellSummary`, and `ProbeMoveTransitionGroup` (`f8f8c65`). Collected `data/move-transitions-v1/` (`collect_move_transitions.sh`): **12 `inst1` runs (`3,200` groups, `23,390` candidates, `91.74%` feasible) + 6 `inst2-s3` runs (`1,151` groups, `10,502` candidates, `87.98%` feasible) = `33,892` transitions (`30,699` feasible with aligned `post_nodes`), 0 NaN/Inf, 0 CheapEval warnings.** | **Offline Stage 1 Heuristic Bar vs Oracle:**<br>• `inst1` `delta_1`: `stage1_heur` top-1 **`0.136`** (regret `9,748.0`) vs `random` `0.175` (regret `9,168.1`) vs `oracle` (`-9,366.4`); `delta_1+delta_2`: `stage1_heur` top-1 **`0.220`** (regret `8,549.0`).<br>• `inst2-s3` `delta_1`: `stage1_heur` top-1 **`0.157`** (regret `130,507.3`) vs `random` `0.181` (regret `118,701.6`); `delta_1+delta_2`: `stage1_heur` top-1 **`0.260`** (regret `62,328.3`).<br>Stage 1 heuristic won live purely by speed; its domain ranking is blind to soft rules (**huge learnable gap!**). |
| **Stage 3: Offline Jev-JEPA Gate & 6-Way Ablation (PyTorch) — AUDITED (CONDITIONAL GATE)** | Implemented [train_move_jepa.py](train_move_jepa.py) (`d_model=48`, 2-layer Pre-LN Set-Transformer + EMA target encoder + 4-head Action Cross-Attention Predictor + VICReg, `epochs=35`, 4-fold grouped CV × 3 seeds + 12-model zero-shot on `inst2-s3`; report: `data/move-jepa-stage3-report.json`). Compared `random`, `stage1_heur`, `soft_heur`, `hgb`, `value_only (jepa_w=0, vicreg_w=0)`, and `jev_jepa (jepa_w=1.0, vicreg_w=0.25)`. | **Strong PASS on `inst1` & latent physics; CONDITIONAL / MIXED on zero-shot `inst2-s3` (Hold Stage 4 until decision):**<br>• **`inst1` OOF (`3,126` full groups):** `jev_jepa` is **#1 across all 6 methods**: `AccG@3 = 46.0±3.2` (**`74.4%` oracle**, `p=1.25e-4` Wilcoxon vs `stage1_heur` `31.4`), `PosHit@1/3 = 0.579/0.772`, `fD1 Top-1 = 0.661±0.010` vs `0.135`, `fD1 Regret = 993.0±49.5` vs `9,738.3` (**`-89.8%`**, `12/12` runs, `p=2.49e-10`), `fD12 Top-1 = 0.404` vs `0.389` (`value_only`) vs `0.376` (`hgb`).<br>• **Anti-collapse & JEPA Physics:** Zero collapse (`z_s` min dim std `0.801`/`0.624`); `jev_jepa` achieves **`delta_R2 = +0.691`** (`cos_dz = +0.816`) on `inst1` and **`+0.305`** (`cos_dz = +0.559`) zero-shot on `inst2-s3`, vs `value_only` **`-1.830` / `-1.320`** (`cos_dz = +0.014` / `+0.005`).<br>• **`inst2-s3` Zero-Shot (`1,151` groups):** `jev_jepa` beats `stage1_heur` by `-49.6%` regret (`66,291±9,532` vs `131,522`, `p=3.26e-80`, `6/6` runs) and `+117.1` `AccG@3` (`1,273.6±125.7` vs `1,156.6`, Wilcoxon `p=0.0022`, `4/6` runs, t-test `p=0.532`), **but trails `hgb` (`1,439.2` / `52,281`), `value_only` (`1,366.9` / `58,080`), and `soft_heur` (`1,368.7` `AccG@3`)** due to **`context[2]` (`score_gap`) 12× out-of-distribution linear extrapolation (`0.300 -> 3.656`, max `4.036`)** + 35-epoch single-instance memorization. See §5. |
| **Stage 3b: Domain-Invariant Relational Jev-JEPA (PyTorch) — PASS** | Implemented [train_move_jepa_v2.py](train_move_jepa_v2.py) ($S_6$ `dow=0`, pre-move `asinh/S_g` heat scaling, zero `context`, 3 diff features, pairwise `same_day` + `(match_day, match_slot)` cross-attention biases, `wd=0.01`, jitter `0.03`, `epochs=20`, `jepa_w=0.5`, `vicreg_w=0.15`, **0%-overlap Disjoint-Series 4-Fold CV × 3 seeds** + 12-model zero-shot `inst2-s3`; report: `data/move-jepa-stage3b-report.json`). | **Cleared zero-shot domain shift & anti-collapse:**<br>• **`inst1` Disjoint-Series OOF (`3,126` groups):** `-85.9%` `fD1 Regret` vs `stage1_heur` (`1,372.4±74.7` vs `9,738.3`, `12/12` runs, `p=0.0`), `NonNegHit@1/3 = 0.602/0.788` (#1), `fD1 Top-3 = 0.864` (#1), `NDCG@3 = 0.906` (#1).<br>• **`inst2-s3` Zero-Shot (`1,151` groups):** `AccG@1 = 762.7` (#1 among learned), `AccG@3 = 1,376.8±184.2` (`63.1%`, **`+144.1` vs `value_only` `p=0.0284`**), `PosHit@3 = 0.619` (#1 of all 7), `fD1 Top-3 = 0.684` (#1), `NDCG@3 = 0.815` (#1), `Spearman = +0.414` (#1), `fD1 Regret = 52,896±5,271` (`-59.8%` vs `stage1_heur`, `p=1.17e-92`, ties `hgb_inv` `52,436`).<br>• **World Model:** `z_s` std min `0.543`/`0.503` (vs `0.243`/`0.246` `value_only`); **`delta_R2 = +0.557` (`inst1`) / `+0.375` (`inst2-s3`)** (`cos_dz = +0.730` / `+0.602`). See §6. |
| **Stage 4a/4b/4c: C# Export, Parity, Live `inst1` (12v12) & Zero-Shot `inst2-s3` (7v7 Clean before Outage) — DONE (Seed-8..12 Interrupted by Power Switch)** | Exported `jev_jepa_v2_best.pt` (`86,054` online params -> `move-jepa-v2-model.json`) via [export_move_jepa.py](export_move_jepa.py), built SIMD pure-C# [MoveJevJepaModel.cs](../AcaTime.Algorithm.Genetic/Diagnostics/MoveJevJepaModel.cs), wired opt-in `MoveJevJepaEnabled` into [Individual.cs](../AcaTime.Algorithm.Genetic/Models/Genetic/Individual.cs) / [AlgorithmParams.cs](../AcaTime.Algorithm.Genetic/Models/AlgorithmParams.cs). All `17/17` C# unit tests pass (`z_s` parity `9.54e-7`, `score_d1` `9.54e-6`, 20/20 exact Top-1/Top-3 match). Ran `lowpowermode=0` guarded interleaved 60 s A/B on `inst1` (`12v12`) and zero-shot `inst2-s3` (`7v7` clean before `ABORTED-LPM-MISMATCH` at `seed=8`). | **`inst1` 12v12 @ 60 s (`LPM=0`):**<br>• `stage1`: mean `226,869.2`, median `228,045.0`<br>• `jepa`: mean `232,220.8`, median `232,890.0`<br>• Delta: **`+5,351.7` (`+2.36%`)**, **`8W/4L`**, $p=0.1948$, `193.6 µs/call`.<br><br>**Zero-Shot `inst2-s3` `N=7` Clean Pairs (`seeds 1..7`, `LPM=0`):**<br>• `stage1`: mean `1,635,868.6`, median `1,664,590.0`<br>• `jepa`: mean `1,647,532.9`, median `1,670,830.0`<br>• Delta: **`+11,664.3` (`+0.71%`)**, median diff `+28,160`, **`4W/0T/3L`**, $p=0.7774$ (`t=0.296`, Wilcoxon $p=0.6875$, CI `[-84.9k, +108.2k]`).<br>• Early slope: **`+57,784` (`+4.02%`) at `t=5s`**, plateauing after `20s`.<br>• Telemetry: `236.2 µs/call` (`1.99%` budget), `grp_std=3.500`, `diff_tier_top1=86.8%`, `0` drifts. |

---

## 4. Pre-Registered Anti-Mirage & Verification Contract

To prevent repeating earlier evaluation artifacts, every model and experiment in Path 1 must obey five mandatory rules:
1. **No budget or power-regime mixing:** Every offline correlation/ranking metric must be computed strictly within a single fixed wall-clock budget and power regime.
2. **No single-seed LOO claims:** All offline neural results must use **grouped k-fold CV by run** across **at least 3 random training seeds** (mean ± std reported).
3. **Mandatory trivial-baseline comparison:** Always benchmark every learned model against the simplest zero-ML heuristic (`heat + D0/D1` or `argmax(imm_gain)`) on the exact same splits.
4. **Zero train/serve skew:** One shared C# feature-extraction struct produces both training logs and live inference vectors, verified by automated parity tests (`< 1e-6`).
5. **Anti-collapse check:** Explicitly log `std(pred)` and prediction range during both offline evaluation and live C# runs so a constant-offset collapse is caught immediately.

---

## 5. Audited Stage 3 Results & Domain-Shift Diagnosis (2026-11-30)

Full output logged in `data/move-jepa-stage3.log` and `data/move-jepa-stage3-report.json` (`1,316.9 s` CPU, 4 folds × 3 seeds = 12 models per method). Note: `n_full_groups = 3,126` (`>=2` candidates out of `3,200` `inst1` groups), `n_feas_d1_groups = 2,812` on `inst1`; `1,151` / `1,071` on `inst2-s3`.

| Method | `inst1` AccG@3 (%Orac) | `inst1` PosHit@1 / @3 | `inst1` fD1 Top1 / Regret | `inst1` fD12 Top1 | `inst2-s3` AccG@3 (%Orac) | `inst2-s3` PosHit@1 / @3 | `inst2-s3` fD1 Top1 / Regret |
|---|---:|---:|---:|---:|---:|---:|---:|
| `random` | `34.8` (`56.2%`) | `0.184 / 0.464` | `0.174 / 9,150.3` | `0.179` | `1,136.3` (`52.1%`) | `0.172 / 0.455` | `0.178 / 119,556` |
| `stage1_heur` | `31.4` (`50.8%`) | `0.221 / 0.503` | `0.135 / 9,738.3` | `0.219` | `1,156.6` (`53.0%`) | `0.161 / 0.414` | `0.155 / 131,522` |
| `soft_heur` | `29.0` (`46.9%`) | `0.337 / 0.484` | `0.276 / 5,275.4` | `0.218` | `1,368.7` (`62.8%`) | `0.219 / 0.514` | `0.218 / 79,343` |
| `hgb` | `36.1±2.0` (`58.4%`) | `0.509 / 0.702` | `0.658 / 1,008.5` | `0.376` | **`1,439.2±105.4`** (`66.0%`) | **`0.301 / 0.612`** | **`0.388 / 52,281`** |
| `value_only` | `45.3±0.8` (`73.3%`) | `0.533 / 0.737` | `0.659 / 1,087.8` | `0.389` | `1,366.9±106.0` (`62.7%`) | `0.269 / 0.581` | `0.344 / 58,080` |
| **`jev_jepa`** | **`46.0±3.2` (`74.4%`)** | **`0.579 / 0.772`** | **`0.661 / 993.0`** | **`0.404`** | `1,273.6±125.7` (`58.4%`) | `0.255 / 0.563` | `0.319 / 66,291` |

**Latent Transition & Anti-Collapse Diagnostics (`inst1` / `inst2-s3`):**
- `value_only`: `z_s` std min `0.373 / 0.346`, `|corr| = 0.308 / 0.313`, `cos(delta_z_hat, delta_z_true) = +0.014 / +0.005`, `delta_R2 = -1.830 / -1.320`.
- `jev_jepa`: `z_s` std min **`0.801 / 0.624`** (mean `0.908 / 0.914`), `|corr| = 0.181 / 0.254`, `cos(z_hat', z_bar') = +0.948 / +0.871` (vs random pair `+0.778 / +0.736`), **`cos(delta_z_hat, delta_z_true) = +0.816 / +0.559`**, **`delta_R2 = +0.691 / +0.305`**.

**Verified Root Cause of Zero-Shot Drop on `inst2-s3` (Epoch 3 `70.4%` -> Epoch 35 `58.4%`):**
1. **`context[2]` (`score_gap = (curEst - baseEst) / |baseEst|`) shifts 12× out-of-distribution:** `inst1` mean `0.300` (max `0.575`) vs `inst2-s3` mean `3.656` (max `4.036`). In neural models, `context[2]` enters linear `act_proj` (`Linear(25 -> 48)`) directly, causing 7–12× linear extrapolation once trained 35 epochs on `inst1`, whereas tree-based `HGB` naturally saturates out-of-range thresholds at leaf boundaries.
2. **Single-instance training (`12` runs from one timetable `inst1`):** Forcing 35 epochs of JEPA next-state latent matching (`jepa_w = 1.0`) on a single instance causes `E_theta` + `P_theta` to memorize `inst1`-specific neighborhood motifs (`z_s` max dim std rises `1.028 -> 1.328` on `inst2-s3`, `delta_R2` halves from `+0.691 -> +0.305`).

**Before Stage 4 (Recommended Stage 3b Refinement):**
- Apply `asinh` (or clamp `[0, 1]` + `asinh`) to `context[2]`, test weight decay / shorter schedule or lower `jepa_w`, and collect transitions from `>= 2–3` distinct training instances (leaving `inst2-s3` strictly held out as unseen test).

---

## 6. Audited Stage 3b Results: Domain-Invariant Relational Jev-JEPA (2026-11-30)

Logged in `data/move-jepa-stage3b.log` and `data/move-jepa-stage3b-report.json` (`988.3 s` CPU, **Disjoint-Series 4-Fold CV** on `inst1` with `0/592` overlapping `target_series_key`s across train/val, vs `89.4%` overlap in Stage 3a's run split, × 3 seeds = 12 models evaluated zero-shot on `inst2-s3`).

| Method | `inst1` AccG@1 / @3 (%Orac) | `inst1` NonNegHit@3 | `inst1` fD1 Top1 / Regret | `inst2-s3` AccG@1 / @3 (%Orac) | `inst2-s3` PosHit@1 / @3 | `inst2-s3` fD1 Top1 / Top3 / Regret | `inst2-s3` Sp / FeasAUC |
|---|---:|---:|---:|---:|---:|---:|---:|
| `random` | `14.1 / 34.8` (`56.2%`) | `0.458` | `0.174 / 9,150.3` | `481.6 / 1,136.3` (`52.1%`) | `0.172 / 0.455` | `0.178 / 0.474 / 119,556` | `-0.003 / 0.500` |
| `stage1_heur` | `17.4 / 31.4` (`50.8%`) | `0.430` | `0.135 / 9,738.3` | `566.4 / 1,156.6` (`53.0%`) | `0.161 / 0.414` | `0.155 / 0.470 / 131,522` | `-0.046 / 0.789` |
| `soft_heur` | `16.5 / 29.0` (`46.9%`) | `0.528` | `0.276 / 5,275.4` | **`953.8`** / `1,368.7` (`62.8%`) | `0.219 / 0.514` | `0.218 / 0.567 / 79,343` | `+0.230 / 0.691` |
| `hgb_raw` | `22.2 / 31.6±2.2` (`51.1%`) | `0.747` | **`0.638 / 1,124.8`** | `695.1 / 1,383.5±192.9` (`63.4%`) | `0.299 / 0.604` | `0.382 / 0.666 / 52,500` | `+0.371 / 0.979` |
| `hgb_inv` | **`23.7`** / `33.7±1.1` (`54.4%`) | `0.704` | `0.625 / 1,211.0` | `666.6` / **`1,478.8±186.1`** (`67.8%`) | **`0.309`** / `0.611` | `0.376 / 0.671` / **`52,436`** | `+0.348 / 0.981` |
| `value_only` | `21.0 / 33.8±2.0` (`54.8%`) | `0.750` | `0.583 / 1,403.9` | `656.8 / 1,232.7±197.2` (`56.5%`) | `0.286 / 0.614` | `0.380 / 0.678 / 53,648` | `+0.405 /` **`0.982`** |
| **`jev_jepa`** | `21.6` / **`34.1±2.8` (`55.2%`)** | **`0.788`** | `0.586 / 1,372.4` | `762.7` / `1,376.8±184.2` (`63.1%`) | `0.295` / **`0.619`** | **`0.382 / 0.684`** / `52,896` | **`+0.414`** / `0.980` |

**Key Scientific Takeaways from Stage 3b:**
1. **Heavy-tail `inst1` `AccG@3` explained:** Only `95 / 3,126` (`3.0%`) `inst1` groups have `delta_1 > 0`, and the top 10 outlier groups carry `62.2%` of total oracle mass (top-2 carry `25.4%`: `+26,030` and `+23,080`, median `max_d1 = +260`). Once series overlap between train and val is eliminated, global `inst1` `AccG@3` is noisy across all 7 methods (`31.4..34.8`), whereas full-distribution metrics (`fD1 Regret = 1,372` vs `9,738` `-85.9%`, `PosHit@3 = 0.660`, `NonNegHit@3 = 0.788`, `NDCG@3 = 0.906`) show huge, tight signal (`12/12` runs, `p = 0.0`).
2. **JEPA genuinely helps out-of-distribution generalization (`inst2-s3`):** With identical invariant features, architecture, and combined scoring (`0.5*rank + 1.0*pred + 0.5*nonneg + 2.0*log(p_feas)`), `jev_jepa` beats `value_only` (`jepa_w = 0`) on unseen `inst2-s3` by **`+144.1` `AccG@3`** (`1,376.8` vs `1,232.7`, paired `p = 0.0284`), **`+105.9` `AccG@1`** (`762.7` vs `656.8`), and **`1,376.8` vs `1,275.4`** over Stage-3b `rank_d1_only` alone!
3. **Zero collapse & genuine relational physics:** `jev_jepa` achieves `z_s` min std `0.543 / 0.503` (vs `0.243 / 0.246` `value_only`), `delta_R2 = +0.557` (`inst1` unseen series) and **`+0.375` (`inst2-s3` zero-shot)** vs `-0.312 / -0.289`, and learned non-trivial cross-attention relational biases (`rel|day/slot| = 0.41 / 0.55`, `same_day_bias` & slot eviction pointer).
4. **Gate Verdict:** **`jev_jepa` v2 clears the Stage 3/3b offline gate** — massive, statistically robust gains over `stage1_heur` and `soft_heur` on both unseen `inst1` series and zero-shot `inst2-s3`, clear ablation win over `value_only` OOD, and statistical parity with tabular `hgb_inv` (while `jev_jepa` ranks #1 on `inst2-s3` `PosHit@3`, `fD1 Top-1/Top-3/NDCG@3/Spearman`, `NonNeg AUC`, and `Pos AUC`). Proceeds to **Stage 4**.

---

## 7. Audited Stage 4b Live 60 s A/B on `inst1` (`api-scheduledata.json`, `lowpowermode=0`, 2026-11-30)

Logged in `data/ab-stage4/ab-stage4-inst1.log` (`12` interleaved pairs, `EvictChainTopologyHeuristic=true` vs `+ MoveJevJepaEnabled=true` using `data/move-jepa-v2-model.json`, `MaxCandidates=12`, `TopK=3`, `UseDelta12=false`).

- **Scores & Paired Statistics (`N = 12`):**
  - `stage1`: mean **`226,869.2`**, median **`228,045.0`**, std `11,344.8`, range `[207,280, 246,410]`, mean `2,697` iters, mean `OP:12` reward `50,781.7` (note: `seed=2` `stage1` hit `2` CheapEval decomposition fallbacks).
  - `jepa`: mean **`232,220.8`**, median **`232,890.0`**, std `11,488.3`, range `[209,670, 246,410]`, mean `2,740` iters, mean `OP:12` reward `52,281.7`, `0` CheapEval fallbacks / `0` drifts across all 12 runs.
  - Paired delta (`jepa - stage1`): **`+5,351.7` (`+2.36%` of `stage1` mean, paired `% = +2.52%`)**, median diff **`+10,530.0`**, **`8W / 0T / 4L`**, paired $t = 1.381$, $p = 0.1948$ (Wilcoxon $p = 0.2661$), 95% CI `[-3,179.5, +13,882.8]` (`[-1.23%, +6.26%]`).
- **Per-Seed Pairs (`stage1` -> `jepa`, diff):** `s1: 227,750->227,570 (-180)`, `s2: 215,310->218,370 (+3,060)`, `s3: 217,440->240,890 (+23,450)`, `s4: 219,930->231,140 (+11,210)`, `s5: 207,280->220,660 (+13,380)`, `s6: 230,810->209,670 (-21,140)`, `s7: 228,340->245,540 (+17,200)`, `s8: 221,640->234,300 (+12,660)`, `s9: 246,410->231,480 (-14,930)`, `s10: 231,750->246,410 (+14,660)`, `s11: 232,090->241,940 (+9,850)`, `s12: 243,680->238,680 (-5,000)`.
- **Live Overhead & Anti-Collapse Telemetry (mean across `12` `jepa` runs):**
  - `calls = 2,991` (`skip = 433`), `feat_ms = 707.0 ms` (`1.18%`), `infer_ms = 577.4 ms` (`0.96%`), **`193.6 µs/call`**.
  - `pred_std = 5.987`, `grp_std = 3.001`, **`diff_tier_top1 = 83.3%`** (`jepa` top-1 diverges from Stage 1 blocker tier on 83.3% of calls).
- **Interpretation:** On `inst1` (where Stage 1 heuristic is already strong at `226,869` and offline `inst1` `AccG@3` oracle mass sits in sparse 3% outliers), `jepa` delivers a consistent positive directional gain (**`+5,352` mean, `+10,530` median, `8/12` wins, peak `246,410`, zero runtime slowdown**) with $p = 0.195$ (underpowered vs `±11.4k` run-to-run seed std at `N=12`). Crucial next test: zero-shot paired A/B on **`inst2-s3`**, where Stage 1's offline regret is **13.5× larger (`131,522` vs `9,738`)** and Jev-JEPA cut regret by **`-59.8%`**.

---

## 8. Audited Stage 4c Zero-Shot Live A/B (`inst2-s3`, Clean `N=7` Under `lowpowermode=0`)

Audited from [ab-stage4-inst2-s3.log](data/ab-stage4/ab-stage4-inst2-s3.log) (`EXPECTED_LPM=0`).
Unseen large instance (`992` groups, `10,363` slots, `48` classrooms, `base = 332,800`), 60 s genetic budget per run, interleaved per seed, zero CheapEval drifts/fallbacks across all runs.

### Power-Outage Guard Execution
- Pairs `seed=1..7` completed cleanly under `lowpowermode=0`.
- `stage1 seed=8` (`1,674,500`) completed under `lowpowermode=0`; during `jepa seed=8` (`1,688,710`, `261.3 µs/call`), mains power disconnected and the machine switched to battery + Low Power Mode (`lowpowermode=1`).
- [ab_stage4_move_jepa.sh](ab_stage4_move_jepa.sh) exited cleanly with code `2` (`ABORTED-LPM-MISMATCH expected=0 actual=1 phase='after jepa seed=8'`) **before** logging `jepa seed=8`, isolating `N=7` uncontaminated `LPM=0` pairs (both `seed=8` runs excluded from paired statistics).

### Aggregate Paired Comparison (`N=7`, `seeds 1..7`, `LPM=0`)
| Arm | Mean | Median | Std (`ddof=1`) | Range `[min, max]` | Mean Iters | `OP:12` Att / Pos (`rate`) | `OP:12` Rew | `ilsActive` | `rbCalls` |
|---|---:|---:|---:|---|---:|---:|---:|---:|---:|
| **`stage1`** | `1,635,868.6` | `1,664,590.0` | `63,045.8` | `[1,537,800, 1,697,470]` | `1,862.9` | `465.4 / 54.4 (11.7%)` | `1,035,085.7` | `2/7` | `5,337,352` |
| **`jepa`** | `1,647,532.9` | `1,670,830.0` | `65,800.4` | `[1,536,960, 1,715,680]` | `1,794.0` | `448.3 / 51.1 (11.4%)` | `1,007,118.6` | `5/7` | `15,458,856` |

- **Paired difference (`jepa - stage1`):** mean **`+11,664.3`** (**`+0.71%`** of `stage1` mean; paired mean **`+0.89%`**), median diff **`+28,160.0`**, std **`104,371.2`**.
- **Significance (`N=7`):** **`4W / 0T / 3L`**, paired $t = 0.2957$, **$p = 0.7774$**, Wilcoxon signed-rank `stat=11.0`, **$p = 0.6875$**, 95% CI **`[-84,863.0, +108,191.6]`** (indistinguishable from seed noise at `N=7`).
- **Per-seed diffs (`jepa - stage1`):**
  `s=1`: `+156,260` (`+10.16%`), `s=2`: `-127,630` (`-7.67%`), `s=3`: `+38,010` (`+2.27%`), `s=4`: `-25,630` (`-1.51%`), `s=5`: `-100,140` (`-5.98%`), `s=6`: `+112,620` (`+7.24%`), `s=7`: `+28,160` (`+1.71%`).
- **Anytime Trajectory (`N=7` mean from GA start):** `t=2s`: `-9,671` (`-0.73%`), **`t=5s`: `+57,784` (`+4.02%`)**, **`t=10s`: `+42,991` (`+2.81%`)**, `t=20s`: `-8,519` (`-0.53%`), `t=40s`: `+12,534` (`+0.77%`), `t=58s`: `+11,710` (`+0.72%`).
- **Zero-Shot Telemetry (`N=7` `jepa` runs):** `calls = 1,971.1` (`skip = 270.6`), `feat_ms = 729.8 ms` (`1.22%`), `infer_ms = 465.5 ms` (`0.78%`), combined **`1.99%`** of 60 s (**`236.2 µs/call`**), `pred_mean = -6.219`, `pred_std = 5.477`, **`grp_std = 3.500`** (no zero-shot collapse), **`diff_tier_top1 = 86.8%`** (`80.9%–93.4%`).
- **Diagnostic Note & Combined Evidence (`inst1` + `inst2-s3`):**
  - Across **both** `inst1` (`N=12`, `+2.36%`, `8W/4L`, $p=0.195$) and zero-shot `inst2-s3` (`N=7`, `+0.71%`, `4W/3L`, $p=0.777$), `jepa` runs cleanly zero-drift at ~2% CPU budget, accelerates early `5–10 s` descent on `inst2-s3` (`+4.0%`), and chooses non-Stage-1 candidates on `~84–87%` of calls without collapsing.
  - However, once Stage 1 heuristic is strong (`1.64M` on `inst2-s3`, `227k` on `inst1`), 60 s final scores are dominated by late-stage plateau escape (`ilsActive` `5/7` vs `2/7`, `±63–104k` seed swings) rather than `d1` greedy move accuracy alone, so `jepa` delivers small positive point estimates (`+5.4k` / `+11.7k`) that do **not** clear statistical significance (`p >= 0.19`). Note also `3×` higher rollback count (`rbCalls` `15.5M` vs `5.3M`) from multi-candidate feature probing slightly reduces `OP:12` iterations (`448` vs `465` on `inst2-s3`), though `OP:11` recovered `+40k` (`281k` vs `241k`).
