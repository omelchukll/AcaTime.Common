# Scientific Synthesis & Next-Generation Breakthrough Roadmap for Jev-JEPA

Date: 2026-11-20 (Audit Errata added 2026-11-29)  
Scope: Synthesis of validated publishable findings across L1–L3 & Run-Level Jev-JEPA experiments, diagnosis of the four structural bottlenecks, and the four-step breakthrough implementation plan.

> [!WARNING]
> **Audit Errata (2026-11-29) — Active Successor: [PATH1-MOVE-JEV-JEPA-PLAN.md](PATH1-MOVE-JEV-JEPA-PLAN.md)**
>
> A code- and data-level audit (see [JEV-JEPA-MASTER-PLAN.md](JEV-JEPA-MASTER-PLAN.md) §2026-11-29) invalidated three claims below and shifted active development to **Path 1** ([PATH1-MOVE-JEV-JEPA-PLAN.md](PATH1-MOVE-JEV-JEPA-PLAN.md)):
> 1. **Run-level `WorldModel.cs` (Section 2.2 below):** The `+0.73 / +0.846` 60 s correlation resulted from mixing `15s/30s/60s/300s` budgets with total budget `T/3600` as an input feature; within every fixed budget at $t=10\text{s}$, JEPA lost to naive `best@10s` (`15s`: `+0.335` vs `+0.576`; `30s`: `+0.391` vs `+0.474`; `60s`: `+0.309` vs `+0.458`). The 300 s `+0.80` score was a `seed=0` LOO bifurcation artifact (4-fold CV across seeds `0/2/3/4` = `+0.082..+0.374` vs naive `+0.408`), and live logs emitted near-constant offsets (`best + 13,740 ± 20` at 60 s; `best + 19,700 ± 150` at 300 s).
> 2. **Phase-2 Changed-Token JEPA `5.1×` LNS claim (Section 2.3 & Trap 1 below):** `TRAIN-JEPA-RESULTS.md` records an equal-iteration (`5,000`) tie (`17,449` vs `17,452`); both policies hit the plateau before 5,000 iterations, so `5,211` vs `26,789` was a plateau tie, not a 5.1× sample-efficiency gain.
> 3. **Step 2 Post-Perturbation Recovery Critic (Part 3 Step 2 below):** Frozen and archived under `archive/step2/`. On `strat-step2fix` (250 ms recovery), `recovery_gain - imm_gain` had median `0`, so trivial `argmax(imm_gain)` achieved Spearman `+0.9106` / top-1 `0.853`, beating Critic v3 (`+0.692` / `0.667`), and the uncommitted C# hook contained budget double-counting and train/serve feature skew.
>
> **Remains Validated:** L1 `itc4` (`+11.12%` / `+66.4%` paired), ITC `students_per_cap` feasibility rule (`tg-fal17` -> `6,828`), Step 1 causal conflict topology (`7b4487d`, `+13.97%` paired, $p = 0.00048$, 11/12 wins), and the Oracle-Capture / Winner's Curse findings on macro forks.

---

## Part 1: What Is Already Scientifically Publishable (Validated Findings)

Across all controlled experiments at fixed wall-clock with exact solver verification, three core scientific contributions have already been established:

### 1. The Oracle-Capture Law & Winner's Curse in Runtime Meta-Control
In Learning-to-Optimize (L2O) and Neural Combinatorial Optimization (NCO), runtime operator selection is typically benchmarked against weak, non-adaptive baselines or at fixed iteration counts. When tested at **fixed wall-clock on top of a competition-grade adaptive solver (`itc4`)**, the realized gain decomposes as:

$$\text{Realized Gain} = \underbrace{(\text{Action Oracle} - \text{Best Fixed})}_{\text{State-Conditional Meta-Gap}} \times \text{Capture Rate} - \text{Inference/Fork Overhead}$$

Across **125 config-oracle runs**, **198 portfolio-gate states**, **200 shared-schema L3 states**, and **316 trajectory-fork checkpoints**, we proved that short in-run stochastic forks on top of an adaptive ILS exhibit an apparent per-checkpoint oracle (+1.4% to +1.7%) that is dominated by **rollout seed variance (Winner's Curse)** rather than state-conditional operator advantage. Consequently, three distinct model families (HGB, MLP value/listwise, and JEPA-value) yield $\le 0$ capture rate when predicting pre-action labels from aggregate state cards.

### 2. The Hierarchy Law of Learned Meta-Control (Where Learning Wins)
1. **Instance & Regime Level (L1 — High Leverage, High Identifiability):**
   - **AcaTime Config Portfolio (`itc4` vs `series-default`):** **+11.12% mean** ($p < 0.0001$, 95% CI $[+7.6\%, +14.7\%]$, 12/12 paired seed wins) on production instance 1 (830 groups), and **+66.4% mean** ($p = 0.002$, 95% CI $[+30\%, +103\%]$, 11/12 wins) on production instance 2 (`api-scheduledata-s3.json`, 992 groups).
   - **ITC2019 Zero-Budget Structural Regime Selector (`train_instance_selector.py`):** Predicting room-aware time search vs. plain regime from demand-to-capacity ratio (`students_per_cap > 5`) achieves **5/5 in-sample and 4/5 LOO accuracy**, flipping `tg-fal17` from infeasible to **6,828 feasible** at 300s full power (3/5 feasible vs 2/5 baseline, zero loss elsewhere).
2. **Run-Trajectory Level (JEPA Prefix World Model — Validated Ranker):**
   - **Temporal Mini-JEPA (`train_world_model.py`, `WorldModel.cs`):** Matching prefix latents to EMA-encoded future trajectory segments predicts final 60s run scores from early prefixes with **Spearman +0.60 at $t=5\text{s}$, +0.73 at $t=10\text{s}$, and +0.83 at $t=20\text{s}$** (vs. naive `best@t` at +0.22, +0.36, +0.64), and **+0.80 vs +0.41** at $t=20\text{s}$ on 32 full-power 300s runs.
3. **Micro-Neighborhood Level (Structured Changed-Token JEPA — 5.1× Sample Efficiency):**
   - **Changed-Token Target (`train_jepa_proposal.py --jepa-target changed`):** Predicting post-state latents of *moved classes only* outperforms pooled JEPA and heuristic strategy baselines on top-1 (0.684) and regret (199.8).
   - In online LNS (`TRAIN-JEPA-RESULTS.md` §Fixed wall-clock), the value shortlist reaches the same plateau (`17,444` vs `17,449`) in **5,211 iterations instead of 26,789 iterations — a 5.1× reduction in solver evaluations**, isolating the remaining wall-clock bottleneck strictly to per-step neural inference cost.

---

## Part 2: Diagnosis of the Four Structural Traps

1. **The Python Per-Step Inference Tax (Trap 1):** A 5.1× iteration-efficiency gain in LNS turns into a 1.0× wall-clock tie if a 4-layer Transformer re-encodes all $N=676$ tokens on every step.
2. **The Full-Restart Sunk-Cost Trap (Trap 2):** Even with Spearman +0.73 at $t=10\text{s}$, aborting a 60s single-machine run at $t=10\text{s}$ and restarting from `base_score` at $t=0$ loses 17% of wall-clock budget on a concave anytime curve and discards the evolved population.
3. **Pre-Action Aleatoric Noise vs. Post-Perturbation Determinism (Trap 3):** Predicting whether `"ejection_chain"` or `"perturb"` will recover *before* running the perturbation fails because the perturbation itself is stochastic. Evaluating the *actual landing state* $x'$ *after* a 10ms perturbation (before spending 2,000ms on recovery re-descent) removes the operator's internal randomness.
4. **Aggregate State Cards vs. 1-Hop/2-Hop Swapability Topology (Trap 4):** Mean/max pooling of series heat and domain sizes erases whether a blocked hotspot series has 0-blocker free slots ($D_0$), 1-blocker movable slots ($D_1$, where ejection chains succeed), or $\ge 2$-blocker coupled cycles ($D_{\ge 2}$, requiring exact sub-neighborhood search).

---

## Part 3: Four-Step Breakthrough Implementation Roadmap

### Step 1 (Breakthrough 4): Causal 1-Hop / 2-Hop Conflict-Chain Topology Features ($D_0, D_1, D_{\ge 2}$) — **DONE**
- **Goal:** Give Jev and JEPA the causal local swapability graph around hotspot series in C#.
- **Implemented (`Acatime.Algorithm.Genetic/Diagnostics/ConflictTopologyAnalyzer.cs`, `SnapshotWriter.cs`, `CandidateRunner.cs`, `GeneticScheduleAlgorithmUnit.cs`, `Individual.cs`, `meta_schema.py`, `train_jev_meta.py`):**
  - $D_0(s)$ (`FreeDomainCount`): count of valid alternative domains in `AvailableDomains` with 0 teacher/group/cluster blockers across the full multi-week series pattern.
  - $D_1^{\text{raw}}(s)$ (`SingleBlockerDomainCount`): count of alternative domains blocked by **exactly 1** other series $s'$.
  - $D_1(s)$ (`EjectableDomainCount`): 2-hop augmenting path count — 1-blocker domains where the unique blocker $s'$ either has $D_0(s') > 0$ (open 2-hop chain) OR can swap directly into $s$'s vacated slot (closed 2-cycle swap).
  - $D_{\ge 2}(s)$ (`MultiBlockerDomainCount`): alternative domains blocked by $\ge 2$ distinct series (coupled clusters).
  - `SameDayPeerCount` & ITC hard-cluster (`cluSA#`/`cluNO#`) same-date blocker detection across different start `PairNumber`s (fixing the all-zero `conflict_degree` and constraint summary bug on ITC2019).
  - Candidate neighborhood unlocking (`UnlockedDomainCount`, `ExternalBlockerCount`, `LockedSeriesCount`), plus topology-guided `AddRelatedSeries` (pulling actual 1-hop domain blockers into `exact_sub`/`targeted_lns` neighborhoods) and multi-week teacher/group 1-blocker prioritized `TryEvictChainMove`.
  - Verified with 10/10 C# xUnit tests (`ConflictTopologyTests.cs`) and 6/6 Python schema tests (`test_meta_schema.py`), plus live AcaTime and ITC2019 (`tg-spr18`) smoke runs showing `ejection_chain` immediate/recovery gains up to $+10,100$ / $+26,560$ on AcaTime and `exact_sub` $+340$ on ITC2019 when $D_1 > 0$ and `UnlockedDomainCount > 0`.

### Step 2 (Breakthrough 1): Post-Perturbation Latent Lookahead Critic (Fast Perturb $\to$ JEPA Score $\to$ Single Recovery)
- **Goal:** Replace blind pre-action selection + expensive 2,000ms multi-fork rollouts with a fast **Post-Perturbation Latent Recovery Critic** in C#.
- **Mechanism:**
  - At stagnation checkpoints, generate $K=4\text{–}6$ fast candidate perturbations/repairs $x'_1, \dots, x'_K$ (10–25ms each, **0ms recovery rollout**).
  - Extract the exact structural transition features $\phi(x, x'_k)$ (immediate delta, broken/resolved rule deltas, moved series $D_0/D_1$ flexibility delta, changed series count).
  - Score $\hat{V}_{\text{recovery}}(x, x'_k)$ in $<0.2\text{ms}$ in C# using an exported JEPA recovery critic.
  - Run the expensive re-descent / adoption **only** on the winning $x'^*$ if it clears the gate threshold.

### Step 3 (Breakthrough 3): In-Solver Multi-Lineage Micro-Probe & JEPA-Guided Island / HGT Allocation
- **Goal:** Convert `WorldModel.cs`'s +0.73 / +0.80 Spearman trajectory ranking skill into a **single-machine wall-clock gain** without the sunk-cost penalty of full restarts from $t=0$.
- **Mechanism:**
  - **Mode A (Successive Halving Micro-Probe):** Instead of running 1 lineage for 10s and throwing it away, run $M=3\text{–}4$ short independent micro-probes during the steep initial climb (or evaluate parallel islands/lineages inside `GeneticScheduleAlgorithmUnit`), score each prefix with `WorldModel.PredictFinal`, and allocate the remaining budget to the highest-potential lineage.
  - **Mode B (JEPA-Guided HGT / Elite Basin Transplant):** When `WorldModel.PredictFinal` flags a trajectory collapse mid-run, do not reset to `base_score`; inject Horizontal Gene Transfer (HGT) / structured crossover from a diverse elite individual + targeted basin kick, preserving accumulated schedule structure.

### Step 4 (Breakthrough 2): Amortized / Incremental C# Changed-Token JEPA for LNS Ruin Proposal
- **Goal:** Reclaim the **5.1× LNS iteration-efficiency win** (`5,211` vs `26,789` iterations in `TRAIN-JEPA-RESULTS.md`) without the Python per-step Transformer inference tax.
- **Mechanism:**
  - Export a compact changed-token / candidate-set JEPA encoder + bilinear/MLP value head to C# JSON weights (extending the `WorldModel.cs` pattern).
  - Compute per-series latent embeddings **once per stagnation epoch** (or update incrementally only for changed series $\|\Delta x\|_0 \ll N$), and score $K=16\text{–}32$ candidate destroy sets in $<0.1\text{ms}$ via vector pooling + value head in C#.
