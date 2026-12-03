# Jev-JEPA v3 Meta-Solver: Architectural Specification & Publication Blueprint

Date: 2026-11-30  
Branch: `learned-decision-models` (built on Stage 4 verified `v2` engine)  
Status: **Approved Design Spec (Pre-Milestone 1)**  
Lineage: [JEV-JEPA-GOAL.md](JEV-JEPA-GOAL.md) $\to$ [SCIENTIFIC-FINDINGS-AND-BREAKTHROUGHS.md](SCIENTIFIC-FINDINGS-AND-BREAKTHROUGHS.md) $\to$ [PATH1-MOVE-JEV-JEPA-PLAN.md](PATH1-MOVE-JEV-JEPA-PLAN.md) $\to$ **v3 Meta-Solver**

---

## Executive Summary

Stages 1–4 of Path 1 proved that a **pure-C# Relational Joint-Embedding Predictive Architecture (`MoveJevJepaModel.cs`)** learns genuine conflict-graph transition physics without representation collapse (`delta_R2 = +0.557` in-distribution / `+0.375` zero-shot vs `-0.312 / -0.289` for `value_only`), transfers zero-shot to an unseen 10,363-slot timetable (`+144.1 AccG@3` over `value_only`, paired $p = 0.0284$), and executes live in `~194–236 µs/call` (`~2%` CPU budget) with zero CheapEval drifts.

However, live 60 s A/B runs on `inst1` (`N = 12`, `+2.36%`, $p = 0.1948$) and zero-shot `inst2-s3` (`N = 7` clean `lowpowermode=0` pairs before battery outage at `seed=8`: `+4.02%` early at `t = 5 s`, `+0.71%` at `t = 60 s`, $p = 0.7774$) exposed why a strong offline world model stalled short of a statistically decisive live win: **we trained a world model and used it merely as a 1-step greedy reranker inside a 4-clone operator loop**, leaving late-stage stagnation (`20 s–60 s`) completely unguided.

**Jev-JEPA v3** closes the full 5-component meta-solver architecture defined in [JEV-JEPA-GOAL.md](JEV-JEPA-GOAL.md) (**Exact Solver + Jev Proposal + JEPA World Model + Latent Planner + Online Test-Time Adapter**):

```
┌─────────────────────────────────────────────────────────────────────────────┐
│                 EXACT DETERMINISTIC SOLVER (AcaTime / ITC-2019)             │
│   Legal Domain Candidates  │  In-Place Trial + Rollback  │  Exact CheapEval │
└───────────┬────────────────────────────────────────────────────▲────────────┘
            │ B local conflict subgraphs {s(u_1)..s(u_B)}        │ commit 1
            ▼                                                    │ verified move
┌─────────────────────────────────────────────────────────────────────────────┐
│   1. INVARIANT RELATIONAL JEPA WORLD MODEL (E_θ, P_θ — C# SIMD float32)     │
│      • S_6 day-invariant, scale-normalized subgraph encoder -> z_s ∈ R^48   │
│      • Action-conditioned predictor -> Δẑ = P_θ(z_s, a),  ẑ' = z_s + Δẑ    │
│      • Heads: (rank_d1, rank_d12, pred_d1, pred_d2, p̂_feas, p̂_nn, ĉ_rb)   │
└───────────┬───────────────────────────┬─────────────────────────┬───────────┘
            │                           │                         │
            ▼                           ▼                         ▼
┌───────────────────────┐  ┌─────────────────────────┐  ┌─────────────────────┐
│ 2. MODULE A:          │  │ 3. MODULES B & C:       │  │ 4. MODULE D:        │
│ CROSS-SERIES          │  │ LATENT PLATEAU BREAKERS │  │ ONLINE TEST-TIME    │
│ COST-AWARE PLANNER    │  │ (JEPA-UNIQUE NOVELTY)   │  │ ADAPTER (TTA)       │
│                       │  │                         │  │                     │
│ • Screen B=8..10      │  │ B) 2-Step Non-Monotone  │  │ • Frozen z_s, Δẑ    │
│   hotspot series      │  │    Tunneling (Δ_1 < 0   │  │ • 16-dim discounted │
│ • Global Top-K=3..4   │  │    if Δ̂_1 + Δ̂_2 > τ)    │  │   RLS / LinUCB      │
│ • Calibrated Value /  │  │ C) JEPA-Guided ILS:     │  │   (< 5 µs/trial)    │
│   (1 + λ ĉ_cost)      │  │    max ||Δẑ||_2 + V_un  │  │ • Learns unseen     │
│ • Dead-end pruning    │  │    - cliff - TabuSim    │  │   university soft   │
│ • Single clone max    │  │    w/ R^48 Tabu Ring    │  │   weights online    │
└───────────────────────┘  └─────────────────────────┘  └─────────────────────┘
```

---

## 1. Intuitive Guide to Latent World-Model Concepts (Plain English + Українською)

This section serves two purposes: intuitive intuition for discussing or presenting the architecture, and exact formal framing for a future paper's conceptual overview.

### 1.1 Plain-English Timetabling Analogy

- **Latent State $z_s \in \mathbb{R}^{48}$ ("Conflict Knot Fingerprint"):**
  Raw schedules have 7,485–10,363 slots and hundreds of groups/teachers, so raw slot IDs cannot generalize across universities. Instead, `LocalMoveFeatures.CollectLocalNodes` extracts the 16-series local neighborhood around target series $u$ (alternative-slot blockers + same-day peers). The Set-Transformer encoder $E_\theta$ compresses that tiny conflict knot into a **48-number geometric summary $z_s$**: how tight the knot is, whether blockers have free $D_0$ exits, where teacher/group load stacks up on that day, and how much soft-penalty heat is trapped locally.
- **Why EMA Target Encoder + VICReg Matters (`JEPA` vs `value_only`):**
  If a neural network is trained *only* to predict scalar score deltas (`value_only`), it throws away structural details that do not show up in a 1-step greedy delta — or worse, different latent dimensions collapse onto nearly identical numbers (`z_s` min std dropped to `0.243` / `0.246` on Stage 3b, with transition `delta_R2 = -0.312 / -0.289`). In **JEPA**, a slow-moving copy of the encoder ($E_{\bar{\theta}}$, updated by exponential moving average with stop-gradient) computes the true post-move conflict fingerprint $\bar{z}_{s'}$, while **VICReg** forces all 48 coordinates of $z$ to stay spread out and non-redundant. That forces $E_\theta$ and predictor $P_\theta$ to learn *how conflict topology physically transforms* after a move (`delta_R2 = +0.557` in-distribution, `+0.375` zero-shot).
- **Action-Conditioned Predictor $\Delta\hat{z} = P_\theta(z_s, a)$ ("Mental Move Simulation in 0.2 ms"):**
  Instead of cloning the 10,363-slot schedule and running incremental propagation just to see what happens when moving $u \to d$ and evicting blockers $b$, JEPA attends over the 16 pre-move node tokens and predicts the **latent displacement vector $\Delta\hat{z}$** and predicted post-move conflict knot $\hat{z}_{s'} = z_s + \Delta\hat{z}$.
- **Latent Escape Distance $\|\Delta\hat{z}\|_2$ and Latent Tabu Memory $\mathcal{M}_{\text{tabu}} \subset \mathbb{R}^{48}$ ("Escaping Basins, Not Just Shuffling Slots"):**
  Random perturbation (`TryChainPerturb`) often swaps two classes without changing the structural bottleneck, so local search immediately slides back into the exact same local optimum ("twin basin trap"). Because JEPA's latent space tracks actual conflict structure (`cos_dz = +0.73 / +0.60`), $\|\Delta\hat{z}\|_2$ measures *how strongly a perturbation restructures the conflict knot*, and storing recent stagnated states in a 32-entry ring buffer $\mathcal{M}_{\text{tabu}}$ lets ILS reject kicks whose predicted landing spot $\hat{z}_{s'}$ looks too similar ($\max_k \cos(\hat{z}_{s'}, z^{(k)})$) to basins already stuck on.
- **Online Test-Time Adapter ("Frozen Universal Eyes, Rapid Local Calibration Lens"):**
  Every university weights free days, student gaps, and >3-classes/day penalties differently. Rather than backpropagating a Transformer mid-run, Module D freezes the universal relational eyes ($E_\theta, P_\theta$) and adjusts a tiny 16-parameter linear lens (`256` float ops / trial) via discounted Recursive Least Squares (RLS) using exact CheapEval feedback from the *current* run.

### 1.2 Коротке інтуїтивне пояснення українською

- **Латентний вектор $z_s \in \mathbb{R}^{48}$** — це компактний «відбиток структури конфліктного вузла» навколо однієї серії занять: хто кого блокує, скільки є вільних слотів $D_0$, де накопичились «вікна» викладачів і студентів. Замість ID викладачів чи груп (які не переносяться між університетами) кодер $E_\theta$ бачить чисту геометрію конфлікту.
- **Чому `JEPA + VICReg` принципово відрізняється від звичайної нейронки `value_only`:** якщо вчити лише прогноз `+Δscore`, модель «осліплюється» щодо того, *як саме змінився розклад* після ходу (`delta_R2 = -0.289` на незнайомому інстансі). Натомість JEPA мусить передбачити справжній пост-стан $\hat{z}_{s'}$ у латентному просторі, а VICReg не дає координатам злипнутися в константу (`delta_R2 = +0.375` zero-shot).
- **Латентний прогноз $\hat{z}_{s'} = z_s + \Delta\hat{z}$** працює як «уявна симуляція» за 0.2 мс без клонування 10k-слотового розкладу. Завдяки цьому в `v3` стають можливими дві речі, недоступні звичайним класифікаторам: (1) бачити, чи окупиться тимчасовий малий мінус на наступному кроці (**тунелювання**), і (2) міряти латентну дистанцію виходу з локального мінімуму та уникати басейнів, де пошук уже застрягав (**Latent ILS + Tabu Memory**).
- **Онлайн-адаптер (RLS/LinUCB)** залишає універсальний зір JEPA замороженим, але за <5 мкс після кожної точної перевірки підкручує маленьку 16-параметрову лінійну поправку під конкретні ваги м’яких штрафів поточного університету.

---

## 2. Verified Baseline Audit & Code-Level Bottlenecks (Motivation for v3)

### 2.1 Established Empirical Numbers (Stage 3b & Stage 4b/4c)

- **Stage 3b Offline Validation** ([move-jepa-stage3b-report.json](data/move-jepa-stage3b-report.json), Disjoint-Series 4-fold CV × 3 seeds):
  - `inst1` unseen series (`3,126` groups): `jev_jepa` cuts `fD1 Regret` by **`-85.9%`** vs `stage1_heur` (`1,372.4 ± 74.7` vs `9,738.3`, `12/12` runs, $p = 0.0$), achieving `NonNegHit@3 = 0.788` (#1), `fD1 Top-3 = 0.864` (#1), `NDCG@3 = 0.906` (#1), `delta_R2 = +0.557` (`cos_dz = +0.730`).
  - `inst2-s3` strict zero-shot (`1,151` groups): `jev_jepa` achieves `AccG@1 = 762.7`, `AccG@3 = 1,376.8 ± 184.2` (`+144.1` vs `value_only` `1,232.7`, paired $p = 0.0284$), `fD1 Regret = 52,896 ± 5,271` (`-59.8%` vs `stage1_heur` `131,522`, $p = 1.17 \times 10^{-92}$), `PosHit@3 = 0.619` (#1 of 7), `NDCG@3 = 0.815` (#1), `Spearman = +0.414` (#1), `delta_R2 = +0.375` (vs `value_only` `-0.289`), `z_s` min dim std `0.503` (vs `0.246`).
- **Stage 4b Live 60 s A/B on `inst1`** (`N = 12` interleaved pairs, `lowpowermode=0`, [ab-stage4-inst1.log](data/ab-stage4/ab-stage4-inst1.log)):
  - `stage1`: mean `226,869.2`, median `228,045.0` (`2,698.2` mean iters, `rbCalls = 6,376,067`).
  - `jepa`: mean `232,220.8`, median `232,890.0` (`2,740.7` mean iters, `rbCalls = 15,759,463`, `193.6 µs/call`, `0` drifts).
  - Delta: **`+5,351.7` (`+2.36%`)**, median diff `+10,530.0`, `8W / 0T / 4L`, $t = 1.381$, $p = 0.1948$, Wilcoxon $p = 0.2661$, 95% CI `[-3,179.5, +13,882.8]`.
- **Stage 4c Zero-Shot Live 60 s A/B on `inst2-s3`** (`N = 7` clean `lowpowermode=0` pairs before battery outage at `seed=8`, [ab-stage4-inst2-s3.log](data/ab-stage4/ab-stage4-inst2-s3.log)):
  - `stage1`: mean `1,635,868.6`, median `1,664,590.0`, std `63,045.8`, `1,862.9` iters, `OP:12` rew `1,035,085.7`, `ilsActive = 2/7`, `rbCalls = 5,337,352`.
  - `jepa`: mean `1,647,532.9`, median `1,670,830.0`, std `65,800.4`, `1,794.0` iters, `OP:12` rew `1,007,118.6`, `ilsActive = 5/7`, `rbCalls = 15,458,856`, `236.2 µs/call` (`1.99%` budget), `grp_std = 3.500`, `diff_tier_top1 = 86.8%`, `0` drifts.
  - Delta: **`+11,664.3` (`+0.71%`)**, median diff `+28,160.0`, `4W / 0T / 3L`, $t = 0.2957$, $p = 0.7774$, Wilcoxon $p = 0.6875$, 95% CI `[-84,863.0, +108,191.6]`.
  - Anytime curve (`N = 7`): **`t=5s: +57,784 (+4.02%)`**, **`t=10s: +42,991 (+2.81%)`**, `t=20s: -8,519`, `t=58s: +11,710 (+0.72%)`.

### 2.2 Three Exact Code-Level Bottlenecks Found in Audit

1. **The Hidden 4-Clone Tax ([Individual.cs:876–898](file:///Users/daniilmiroshnykov/code/dotnet/AcaTime.Common/AcaTime.Algorithm.Genetic/Models/Genetic/Individual.cs#L876-L898), [1027](file:///Users/daniilmiroshnykov/code/dotnet/AcaTime.Common/AcaTime.Algorithm.Genetic/Models/Genetic/Individual.cs#L1027), [1050](file:///Users/daniilmiroshnykov/code/dotnet/AcaTime.Common/AcaTime.Algorithm.Genetic/Models/Genetic/Individual.cs#L1050)):**
   `TryRoomAwareEvictChainMove` calls `TryEvictChainMoveHeuristic` `attempts = 4` times independently on 4 random series. Inside each attempt, whenever *any* move satisfies `after >= before` (including `0`-gain ties!), line 1050 executes a full `CloneHelper.clone(this)` on all 7,485–10,363 slots — discarding up to 3 full clones per `OP:12` step. Because JEPA selects non-negative moves far more reliably (`NonNegHit@3 = 0.788` vs `0.430`), JEPA triggered clones more frequently (`clone` time on `inst2-s3` rose `+1,562 ms`: `16,164 ms` vs `14,602 ms`, eating `27%` of wall-clock).
2. **The `3×` Rollback Tax (`rbCalls` `15.5M` vs `5.3M`):**
   Stage 1 prioritizes `Tier 0/1` (`0–1` blocker, fast reinsertion). JEPA chooses non-Tier-0/1 moves `86.8%` of the time (`Tier 2/3+` multi-blocker evictions inside `TryExecuteEvictChainMoveInPlace` with `nodeCap = 400`) without any expected-cost penalty, while still verifying `TopK = 3` trials per series (`4 × 3 = 12` exact trials per `OP:12`).
3. **Blind Stagnation / ILS (`20 s–60 s`) & Blind `delta_2` Labels:**
   In [TryChainPerturb / TryChainCore](file:///Users/daniilmiroshnykov/code/dotnet/AcaTime.Common/AcaTime.Algorithm.Genetic/Models/Genetic/Individual.cs#L2754-L2860), ILS kicks pick a uniformly random series `a`, shuffle its domains randomly, and test 3 random teacher/group neighbors `b`. Meanwhile, `ProbeMoveTransitionGroup` ([line 1174](file:///Users/daniilmiroshnykov/code/dotnet/AcaTime.Common/AcaTime.Algorithm.Genetic/Models/Genetic/Individual.cs#L1174)) computes offline `delta_2` labels using Stage 1's blind `fuRanked.OrderBy(x => x.Tier).First()`, hiding true 2-step unlocks.

---

## 3. Formal Mathematical Specification of Jev-JEPA v3

### 3.1 Invariant Relational World Model (`MoveJevJepaModel` Tensor Contract)

Currently in [MoveJevJepaModel.cs](file:///Users/daniilmiroshnykov/code/dotnet/AcaTime.Common/AcaTime.Algorithm.Genetic/Diagnostics/MoveJevJepaModel.cs#L70-L82) (`v2`):
- `MaxNodes = 16`, `NodeFeatDim = 20`, `RawActionDim = 22`, `InvActionDim = 25`, `DModel = 48` (`4` attention heads × `12`), `NumHeadsOut = 6`:
  - `heads[0] = rank_d1`, `heads[1] = rank_d12`, `heads[2] = pred_d1`, `heads[3] = pred_d2`, `heads[4] = logit_feas`, `heads[5] = logit_nonneg`.
- Pre-move symmetries & scale invariance:
  1. $S_6$ day permutation invariance: zero raw `dow_norm` (`pre[5] = 0`, `act[0] = 0`) and inject relational adjacency matrices `same_day[i,j]` in self-attention and `(match_day[k,j], match_slot[k,j])` in predictor cross-attention.
  2. Dimensionless group-scaled heat: transform signed heat features $h$ via $\tilde{h} = \text{asinh}(h) / S_g$, where
     $$S_g = \max\Big(0.5,\; \max_{\text{pre}, \text{act}} |\text{asinh}(h)|\Big)$$
     computed strictly from pre-move + candidate features, plus 3 differential features (`actInv[22..24]`).
- Latent state & action-conditioned dynamics:
  $$z_s = E_\theta(s) \in \mathbb{R}^{48}, \qquad \Delta\hat{z}(s, a) = P_\theta(z_s, a) \in \mathbb{R}^{48}, \qquad \hat{z}_{s'}(s, a) = z_s + \Delta\hat{z}(s, a)$$

**Upgrades for `v3` Model Training (Milestone 2):**
1. **Cross-Series Calibrated Head:** Train `pred_d1` ($h_2$) and a global pairwise margin loss $\mathcal{L}_{\text{cross-grp}}$ across candidate moves from *different* series in the same batch (resolving shift invariance of within-group listwise softmax `rank_d1`).
2. **Expected Backtrack Cost Head $\hat{c}_{\text{rb}}(s, a)$ (`heads[6]`):** Predict $\log(1 + \Delta\text{rbCalls}_{\text{trial}})$ so the planner anticipates expensive multi-blocker chains natively.
3. **Improved Follow-Up Labels ($\Delta_2^*$):** Label `delta_2` in `ProbeMoveTransitionGroup` using best-of-3 soft-aware / Stage-4-policy follow-ups on `blockers ∪ neighbors` rather than Stage 1's blind `Tier`-first follow-up.
4. **Combined Training Objective:**
   $$\mathcal{L}_{\text{v3}} = \mathcal{L}_{\text{val}} + \lambda_{\text{xg}}\mathcal{L}_{\text{cross-grp}} + \lambda_c \mathcal{L}_{\text{cost}} + \lambda_{\text{jepa}}\|\text{norm}(\hat{z}_{s'}) - \text{sg}(\text{norm}(\bar{z}_{s'}))\|_2^2 + \lambda_{\text{vicreg}}\mathcal{L}_{\text{VICReg}}(z)$$

---

### 3.2 Module A — Cross-Series Cost-Aware Portfolio Planner (`OP:12`, Single-Clone)

- **Operator Scope Decision:** Target **`OP:12` (`TryRoomAwareEvictChainMove`) + ILS (`TryChainPerturb`)** first. On `inst2-s3`, `OP:12` generates `~1.04M` (`~77%`) of net operator reward (`~66%` on `inst1`), making it the primary structural lever; defer `OP:11` (double-class mutation) until `OP:12 + ILS` gains are established, keeping causal attribution clean.
- **Fair Single-Clone Baseline Rule:** Refactor `TryRoomAwareEvictChainMove` so *both* `stage1_heur` and `jepa` track only the single best `(touched, applied)` in-place snapshot across attempts and call `CloneHelper.clone(this)` **at most once** per `OP:12` invocation (and `0` times on dead ends). Systems refactors apply to the baseline too so we **never** mistake a cloning bugfix for an ML effect.
- **Cross-Series Score Calibration:** Within series $u_b$ with $K_b$ candidates, within-group listwise logit $h_{0,b,k}$ (`rank_d1`) is only defined up to an arbitrary per-group constant! To compare $(u_b, a_k)$ globally against $(u_{b'}, a_{k'})$:
  1. Zero-center the within-group rank term: $\tilde{r}_{b,k} = h_{0,b,k} - \frac{1}{K_b}\sum_{j=1}^{K_b} h_{0,b,j}$.
  2. Anchor cross-series priority using shift-sensitive quantities — calibrated return $h_{2,b,k}$ (`pred_d1`), feasibility $\log \hat{p}_{\text{feas},b,k}$, non-negativity $\sigma(h_{5,b,k})$, and series heat headroom $\log(1 + S_g(u_b))$:
     $$\tilde{V}_{\text{base}}(u_b, a_k) = w_r \tilde{r}_{b,k} + w_p h_{2,b,k} + w_n \sigma(h_{5,b,k}) + w_f \log\hat{p}_{\text{feas},b,k} + w_h \log(1 + S_g(u_b))$$
- **Compute-Normalized Acquisition Function (Sign-Safe Continuous Form):**
  $$d(u_b, a_k) = 1 + \lambda_{\text{cost}}\,\hat{c}_{\text{rb}}(u_b, a_k), \qquad v_{b,k} = \tilde{V}_{\text{base}}(u_b, a_k) + \hat{r}_{\text{tta}}(\psi_{b,k}) + \beta_t \sigma_{\text{tta}}(\psi_{b,k})$$
  $$U(u_b, a_k) = \begin{cases} \dfrac{v_{b,k}}{d(u_b, a_k)} - 0.25\,\lambda_{\text{cost}}\,\hat{c}_{\text{rb}}(u_b, a_k), & v_{b,k} \ge 0 \\[6pt] v_{b,k}\,d(u_b, a_k) - 0.25\,\lambda_{\text{cost}}\,\hat{c}_{\text{rb}}(u_b, a_k), & v_{b,k} < 0 \end{cases}$$
  *(Crucial sign safety: dividing a negative $v_{b,k}$ by $d > 1$ would shrink a negative score toward $0$ and accidentally reward expensive bad moves; multiplying by $d > 1$ when $v_{b,k} < 0$ ensures $U$ decreases monotonically with $\hat{c}_{\text{rb}}$ across both positive and negative values.)*
  In **Milestone 1** (using existing `v2` weights), $\hat{c}_{\text{rb}}$ uses a deterministic blocker-topology proxy:
  $$\hat{c}_{\text{rb}}^{\text{proxy}} = \begin{cases} 0.00 & \text{blockers} = 0 \\ 0.25 & \text{Tier } 0 \text{ (1 blocker, } D_0 > 0 \text{ or 2-cycle)} \\ 1.00 & \text{Tier } 2 \text{ (1 blocker without fast escape)} \\ 1.50 + 0.50\,(|\text{blockers}| - 2) & |\text{blockers}| \ge 2 \end{cases}$$
  In **Milestone 2**, $\hat{c}_{\text{rb}}$ is replaced by the trained JEPA cost head `heads[6]`.
- **Single-Pass Portfolio Execution:**
  1. Sample `B = 8..10` distinct series (`~75%` from `GetHotspotDetails(16)` + `~25%` unexplored series).
  2. Run amortized JEPA (`MoveJevJepaModel`) across up to `8–12` candidates per series (`~1.0–1.5 ms` total, **zero schedule clones, zero rollbacks**).
  3. **Dead-End Skip:** If $\max_{b,k} U(u_b, a_k) < \tau_{\text{skip}}$, return `null` cleanly (0 exact trials, 0 clones).
  4. **Global Top-`K` Verification:** Verify **only the global Top-`K` (`K = 3..4`)** `(u_b, a_k)` pairs across *all `B` series*, feed every verified `(exactDelta, touched)` trial to Module D (TTA), keep only the winning `(touched, applied)` delta, and call `CloneHelper.clone(this)` at most **once**.

---

### 3.3 Module B — 2-Step Non-Monotone Latent Tunneling (`JEPA-Unique Novelty #1`)

Current line `1027` (`after >= before`) strictly rejects every move with any negative immediate delta, even `-200` moves that unblock a `+20,000` cascade. Enumerating 2-step move pairs exactly is $O(K^2)$ and infeasible inside a millisecond budget.

**Latent Tunneling Protocol:**
1. Trigger when standard 1-step `OP:12` fails to find a strictly improving move (`bestAfter <= before`) or when `stagnation >= S_tunnel`.
2. Scan JEPA's latent 2-step unlock score over scored candidates satisfying bounded dip $-\!L_{\text{dip}} \le \hat{\Delta}_1 < 0$ and positive horizon lookahead $\hat{V}_{12}(u, a_1) = w_{r12} h_1 + w_{p12}(h_2 + h_3) + w_f \log\hat{p}_{\text{feas}} > \tau_{\text{tunnel}}$.
3. Apply the top tunnel trigger $a_1$ in-place (`after_1 < before`, **no clone yet**).
4. Extract follow-up targets strictly from the **locally affected knot**: `blockers(a_1) ∪ CollectLocalNodes(u)` (`<= 4` series), run amortized JEPA over their candidates (`< 0.4 ms`), and verify top `2–3` follow-up moves $a_2$.
5. **Exact Monotonicity of the Pair:** Commit and clone ONCE **if and only if `after_step2 > before`**; otherwise restore `a_1` cleanly via `RestoreTouchedSnapshot` (`0` score risk, `100%` hard-constraint feasibility preserved).

---

### 3.4 Module C — JEPA-Guided Strategic ILS + Latent Tabu Memory (`JEPA-Unique Novelty #2`)

Stage 4c showed `5/7` JEPA runs hit stagnation / ILS (`20 s–60 s`) after surging early (`+4.02%` at `t = 5 s`), and current `TryChainPerturb` kicks uniformly random series into random slots. Notice that **`value_only` cannot guide basin escape**: its latent space lacks metric transition geometry (`delta_R2 = -0.312 / -0.289`, collapsed `z_s` std `0.24`). Only JEPA provides calibrated transition geometry $\hat{z}_{s'} = z_s + \Delta\hat{z}$ (`delta_R2 = +0.557 / +0.375`, `z_s` std `> 0.50`).

**Mechanism:**
1. Maintain `LatentTabuMemory` as a compact ring buffer $\mathcal{M}_{\text{tabu}} = \{z^{(1)}, \dots, z^{(L)}\} \subset \mathbb{R}^{48}$ ($L = 32$, unit-normalized pooled hotspot latents of recent stagnated states, `6 KB` RAM).
2. When ILS activates (`stagnation >= IlsStagnationLimit`), sample `M = 8..12` candidate perturbation anchors `(u_m, a_m)` across hotspot cliques and compute their latent landing states $\hat{z}_{s'}(u_m, a_m) = z_s(u_m) + \Delta\hat{z}(u_m, a_m)$ in `< 1 ms`:
   $$\text{KickScore}(u_m, a_m) = \alpha \|\Delta\hat{z}\|_2 + \beta \hat{V}_{\text{unlock}}(\hat{z}_{s'}) - \gamma \max\big(0,\; -\hat{\Delta}_1 - B_{\text{loss}}\big) - \eta \max_{z \in \mathcal{M}_{\text{tabu}}} \cos(\hat{z}_{s'}, z)$$
   - $\alpha \|\Delta\hat{z}\|_2$: prefers moves that genuinely alter local conflict topology (avoiding cosmetic zero-escape twins).
   - $\beta \hat{V}_{\text{unlock}}(\hat{z}_{s'})$: prefers landing states with high predicted 2-step recoverability (`UseDelta12` / `v3` unlock head).
   - $-\gamma \max(0, -\hat{\Delta}_1 - B_{\text{loss}})$: prevents falling off unrecoverable `-50k..-90k` cliffs (`IlsChainKickLoss`).
   - $-\eta \max_{z \in \mathcal{M}_{\text{tabu}}} \cos(\hat{z}_{s'}, z)$: penalizes landing back near previously stagnated conflict basins.
3. Push the pre-kick basin representation into $\mathcal{M}_{\text{tabu}}$, execute top `1–2` sequential JEPA kicks in `TryChainPerturb`, and enter ILS repair with the exact solver.

---

### 3.5 Module D — Online Test-Time Latent Adapter (Discounted RLS + LinUCB)

Pretraining cannot know an unseen institution's exact soft-rule weights (`100` vs `1,000` vs `10,000` per gap/free-day), nor how move payoffs shift between `t = 2 s` and `t = 50 s`. Module D adapts online in **pure `float32` (`< 5 µs`, zero backprop)** on top of frozen $(E_\theta, P_\theta)$ representations:

1. **Compact Orthogonalized Latent Basis $\psi(s, a) \in \mathbb{R}^{16}$:**
   $$\psi(s, a) = \big[1,\; \text{heads}_{0..5}(s, a),\; \log(1 + S_g),\; \hat{c}_{\text{rb}},\; (R\,\Delta\hat{z})_{1..4},\; (R'\,z_s)_{1..3}\big]^\top$$
   where $R \in \mathbb{R}^{4 \times 48}, R' \in \mathbb{R}^{3 \times 48}$ are fixed deterministic orthogonal Hadamard/QR projections (initialized once with fixed seed, zero extra learned parameters).
2. **Discounted Sherman–Morrison RLS Update (After Each Exact Trial $t$):**
   Observe exact residual target clipped for outlier safety:
   $$y_t = \text{clip}\Big(\text{asinh}\big(\tfrac{\Delta_{\text{exact}, t}}{S_{\text{ref}}}\big) - \hat{\Delta}_{\text{prior}, t},\; -5,\; +5\Big)$$
   Update weight vector $w_t \in \mathbb{R}^{16}$ and inverse covariance $P_t \in \mathbb{R}^{16 \times 16}$ (`w_0 = 0`, `P_0 = (1/\lambda_{\text{reg}}) I`, forgetting factor $\gamma \in [0.990, 0.998]$):
   $$k_t = \frac{P_{t-1}\psi_t}{\gamma + \psi_t^\top P_{t-1}\psi_t}, \qquad w_t = w_{t-1} + k_t\big(y_t - w_{t-1}^\top \psi_t\big), \qquad P_t = \frac{1}{\gamma}\Big(P_{t-1} - k_t \psi_t^\top P_{t-1}\Big)$$
3. **Prediction & LinUCB Exploration Bonus:**
   $$\hat{r}_{\text{tta}}(\psi) = \text{clip}(w_t^\top \psi,\; -3,\; +3), \qquad \sigma_{\text{tta}}(\psi) = \sqrt{\max(0, \psi^\top P_t \psi)}, \qquad \beta_t = \beta_0 \cdot \min\Big(1,\; \frac{\text{stagnation}}{S_{\text{stagn}}}\Big)$$
   When stagnation is zero, the solver stays near zero-shot prior + calibrated residual; as stagnation rises, $\beta_t \sigma_{\text{tta}}$ shifts exploration cleanly toward uncertain latent conflict transitions.

---

## 4. Concrete C# Interfaces & Opt-In Contract

All v3 modules remain strictly **opt-in** behind `AlgorithmParams` (all flags `false` by default, zero risk to production defaults):

| File | Role | Contract Details |
|---|---|---|
| [MoveJevJepaModel.cs](../../AcaTime.Algorithm.Genetic/Diagnostics/MoveJevJepaModel.cs) | Add `ScoreCandidatesWithLatents(...)` | Zero-alloc using existing `MoveJevJepaScratch`; outputs `outZS [48]`, `outDZHat [K * 48]`, `outHeads [K * H]`, `outSG` (`heads=6` in v2, `7` in v3). |
| `AcaTime.Algorithm.Genetic/Diagnostics/OnlineLatentAdapter.cs` *(new)* | Module D RLS / LinUCB | `< 150` LOC pure `float[]` (`16×16` `P` matrix), Sherman–Morrison `Update(psi, target)`, `ScoreResidualAndStd(psi)`, unit-tested against exact `16×16` Gaussian elimination. |
| `AcaTime.Algorithm.Genetic/Diagnostics/LatentTabuMemory.cs` *(new)* | Module C Ring Buffer | `< 80` LOC circular buffer ($L = 32$, $\mathbb{R}^{48}$), `Push(z)`, `MaxCosineSimilarity(z)`. |
| [Individual.cs](../../AcaTime.Algorithm.Genetic/Models/Genetic/Individual.cs) | Single-clone `OP:12`, Modules A–C | Shared single-clone helper in `TryRoomAwareEvictChainMove`; `TryEvictChainPortfolioJepa` (Module A); `TryEvictChainTunnelJepa` (Module B); JEPA-guided `TryChainPerturb` (Module C); upgraded `delta_2` probing in `ProbeMoveTransitionGroup`. |
| [AlgorithmParams.cs](../../AcaTime.Algorithm.Genetic/Models/AlgorithmParams.cs) | Opt-in CLI / JSON flags | `EvictChainSingleClone` (fair baseline switch), `MoveJevJepaPortfolioEnabled`, `MoveJevJepaPortfolioSeries` (`8`), `MoveJevJepaCostPenalty` (`0.35`), `MoveJevJepaSkipThreshold`, `MoveJevJepaOnlineAdapterEnabled`, `MoveJevJepaTtaForgetting` (`0.995`), `MoveJevJepaTtaUcbBeta` (`0.25`), `MoveJevJepaTunnelEnabled`, `MoveJevJepaLatentIlsEnabled`. |

---

## 5. Cross-Domain Benchmark Suite: AcaTime + Certified ITC-2019

Grounded strictly in verified repository datasets and [HANDOFF-RESULTS-2026-11-06.md](../../itc2019-benchmark/HANDOFF-RESULTS-2026-11-06.md):

| Benchmark Track | Instances | Role in Training / Evaluation | Known Reference & Scope Rules |
|---|---|---|---|
| **AcaTime Production** | • `inst1`: `api-scheduledata.json` (`830` groups / `7,485` slots)<br>• `inst2-s3`: `api-scheduledata-s3.json` (`992` groups / `10,363` slots) | `inst1` in training pool; **`inst2-s3` strictly held-out zero-shot** (never trained on) | Measured exact CheapEval score (`itc4` / Stage 1 baseline: `227k` / `1.64M`). |
| **ITC-2019 Certified GA-Active** | • `tg-fal17` (`711` classes, no students)<br>• `tg-spr18` (no students)<br>• Reduced sub-instances in `itc2019-benchmark/out/`: `tg-fal17-sub{40,200,600,698}`, `spr18-sub{300,450}`, `sub{100..700}.xml` | Leave-institution-out training on selected sub/train instances + **held-out zero-shot eval** on unseen school (`tg-spr18` or `tg-fal17`) + official scorer `itc2019-benchmark/tools/score.py` | `tg-fal17` ref: `6,889–7,397` (opt `4,215`, UniTime `5,817`); `tg-spr18` ref: `22,180` / seed `23,148` (opt `12,704`, UniTime `16,140`). Final `roomopt` applied consistently when measuring official ITC score (same protocol for all arms). |
| **ITC-2019 Hard-Plateau Stress Test** | • `lums-fal17` (`502` classes, `97` rooms, `12,821` meetings, seed `1,602`)<br>• `lums-spr18` (`487` classes, `73` rooms, `12,997` meetings, seed `826`) | Held-out **hard plateau test** for Modules B (2-step non-monotone tunneling) & C (Latent ILS) | Baseline monotone exact GA accepted **0 moves** on `lums-fal17` seed `1,602`! Any verified improvement over `1,602` / `826` is clean proof of non-monotone / plateau-breaking power. |
| **Explicitly Excluded from Comparative Claims** | • 24 student-bearing ITC-2019 instances<br>• `iku-fal17` (time-feasible, 70 unresolved room collisions) | **Never** compared to published ITC scores (student sectioning not modeled) | Strict adherence to safe-claims rules in `HANDOFF-RESULTS-2026-11-06.md`. |

---

## 6. Two-Milestone Execution Plan & Pre-Registered Pass Gates

### Milestone 1 — Pure C# Upgrade on Frozen `v2` Weights (Zero Retraining Required)
- **Deliverables:**
  1. Refactor `TryRoomAwareEvictChainMove` for **single-clone execution** (`EvictChainSingleClone=true` enabled identically on **both** `stage1_heur` and `jepa`).
  2. Implement **Module A** (`MoveJevJepaPortfolioEnabled`: cross-series `B=8` amortized screening, centered-rank + calibrated `pred_d1` + heat headroom + blocker cost proxy $\hat{c}_{\text{rb}}^{\text{proxy}}$, dead-end skip, global `TopK=3`).
  3. Implement **Module D** (`OnlineLatentAdapter.cs`: 16-dim discounted RLS + LinUCB exploration bonus, initialized from `v2` heads + `ScoreCandidatesWithLatents`), plus xUnit parity tests (`P` inverse check, zero heap allocations, thread safety).
- **Live Verification (`lowpowermode`-locked once AC power returns, `N >= 12` paired seeds @ 60 s):**
  - Paired 3-way run on `inst1`, unseen `inst2-s3`, and `tg-fal17` / `tg-spr18`:
    1. `stage1_fair` (`EvictChainSingleClone=true`)
    2. `jepa_v2_port` (`+ Module A`)
    3. `jepa_v2_port_tta` (`+ Module A + Module D`)
- **Milestone 1 Pass Gate:**
  - `rbCalls` drops from `15.5M` back near/below `stage1_fair`, `clone` ms matches or beats `stage1_fair`, zero CheapEval drifts, **and** paired win over `stage1_fair` reaches statistical significance ($p < 0.05$ on final score or Anytime AUC) OR demonstrates clear `TTA > port > stage1_fair` monotonic progression justifying Milestone 2.

### Milestone 2 — Multi-Instance `v3` World Model + Latent Plateau Breakers (Modules B & C)
- **Deliverables:**
  1. Upgrade `ProbeMoveTransitionGroup` to log trial `rb_calls_delta` cost and improved best-of-3 soft-aware `delta_2` unlock labels.
  2. Collect multi-instance transition corpus (**AcaTime `inst1` + reduced/full ITC-2019 train subset** + **Round-2 on-policy DAgger transitions** generated by running Milestone 1's planner into deeper `20 s–60 s` plateaus), leaving `inst2-s3` + held-out ITC school strictly unseen.
  3. Train **`jev_jepa_v3`** (with cost head $\hat{c}_{\text{rb}}$ + cross-series pairwise loss $\mathcal{L}_{\text{cross-grp}}$ + JEPA + VICReg) AND **`value_only_v3`** (identical architecture, exact same v3 dataset & losses except `jepa_w = 0, vicreg_w = 0`).
  4. Implement **Module B** (2-step non-monotone latent tunneling) + **Module C** (Latent ILS + `LatentTabuMemory`), and export both `jev_jepa_v3` and `value_only_v3` to C# JSON checkpoints.
- **Milestone 2 Pass Gate (Scientific Novelty Gate):**
  - `jev_jepa_v3` strictly outperforms **both `stage1_fair` AND `value_only_v3`** live at equal wall-clock on held-out unseen `inst2-s3` and unseen ITC-2019 (`lums` / `tg-spr18`), with measurable late-horizon (`20 s–60 s` / `300 s`) plateau escape gain attributable to Modules B & C.

---

## 7. Publication Blueprint & 5-Arm Causal Ablation Protocol (Saved for Paper)

### 7.1 Working Title & Core Contribution Claims
- **Working Title:** *"Action-Conditioned Relational JEPA as a Latent World-Model Meta-Solver for Combinatorial Timetabling"* (working draft).
- **Four Publishable Contributions:**
  1. **Relational Conflict-Graph JEPA (`E_θ, P_θ`) with Exact Algebraic Symmetries:** $S_6$ day-permutation invariance + pre-move group-normalized `asinh` heat scaling eliminates the 12× OOD breakdown and yields real zero-shot transition dynamics (`delta_R2 = +0.375` vs `-0.289` `value_only`, `p = 0.0284`).
  2. **Compute-Normalized Cross-Series Portfolio Planning & Online Latent TTA (`Module A + D`):** Solves the 4-clone and 3× rollback bottlenecks in amortized `< 1.5 ms` latent screening and calibrates online in `< 5 µs` via Sherman–Morrison RLS + LinUCB on frozen JEPA latents.
  3. **Latent Non-Monotone Tunneling & Tabu Basin-Escape ILS (`Module B + C`):** Exploits metric JEPA transition geometry ($\hat{z}_{s'} = z_s + \Delta\hat{z}$) — impossible for non-JEPA value networks whose latents collapse — to safely unlock 2-step gains and escape stagnated optima.
  4. **Anti-Mirage Experimental Protocol Across Real Enterprise + ITC-2019 Timetables:** Proves causal world-model utility at equal wall-clock time against an equally refactored strong topology heuristic (`stage1_fair`) and an identical-plumbing `value_only_v3` control.

### 7.2 Full 5-Arm Live Wall-Clock Ablation Matrix (`5 s`, `15 s`, `60 s`, `300 s`, `N >= 15–20` Paired Seeds)

| Arm | Refactor Parity (`SingleClone`) | Learned Ranking + Module A + D | Latent World Model (`jepa_w + vicreg`) | Latent Tunneling + Latent ILS (B + C) | Scientific Role |
|---|:---:|:---:|:---:|:---:|---|
| 1. `default` | — | — | — | — | Vanilla GA baseline (`itc4` without Step 1 topology heuristic) |
| 2. `stage1_fair` | Yes | — | — | — | Strong non-ML topology heuristic with identical single-clone optimization |
| 3. `surrogate_live` | Yes | HGB / Linear | — | — | Fast tabular baseline inside Module A planner |
| 4. **`value_only_v3`** | Yes | Yes | **No (`0`)** | No (or norm fallback) | **Decisive causal ablation:** isolates whether JEPA latent world-model loss itself improves live search |
| 5. **`jev_jepa_v3`** | Yes | Yes | **Yes** | **Yes** | Complete Jev-JEPA v3 Meta-Solver (+ leave-one-module-out `-A/-B/-C/-D` rows) |

**Required Reporting Metrics & Safeguards:**
- **Metrics:** Final exact score (AcaTime CheapEval / official ITC `score.py`), Anytime Normalized AUC (`0..60 s` / `0..300 s`), paired Wilcoxon signed-rank + paired bootstrap 95% CIs, Holm–Bonferroni multiple-comparison correction, `rbCalls`, clone counts, and zero-shot scaling curve (`1 -> 3 -> 6+` training instances).
- **Mandatory Integrity Rules:** Keep [PATH1-MOVE-JEV-JEPA-PLAN.md §4](PATH1-MOVE-JEV-JEPA-PLAN.md#L67-L75) Anti-Mirage rules (no budget or `lowpowermode` mixing, `>= 3` seeds for all offline/online claims, zero-leakage leave-institution-out splits, live collapse monitoring `grp_std`, no student-bearing or collision-blocked `iku-fal17` ITC claims).
