# Jev-JEPA master plan

Status: living handoff, 2026-11-18 (run-level trajectory world model added; action-level gates frozen negative)
Branch: `learned-decision-models`

> **Read this first after context compaction.** It captures the goal, what has
> been validated, what failed, the two-track plan, the anti-loop rules, and the
> next step. Then read [JEV-JEPA-GOAL.md](JEV-JEPA-GOAL.md) for the long-term
> vision, [GENERIC-META-ROADMAP.md](GENERIC-META-ROADMAP.md) for the
> step-by-step execution contract, and
> **[SCIENTIFIC-FINDINGS-AND-BREAKTHROUGHS.md](SCIENTIFIC-FINDINGS-AND-BREAKTHROUGHS.md)**
> for the scientific synthesis of validated findings and the 4-step breakthrough
> implementation roadmap (Steps 1–4).

## 1. The goal

Build a **Jev-JEPA meta-controller** that improves the AcaTime solver at
runtime while the **exact solver remains the executor and verifier**.

Jev = policy: choose config / action / neighbourhood.
JEPA = world model: predict delayed value / latent outcome / risk.
Solver = exact feasibility, score, and execution.
Planner = top-k / short rollout / verified adoption.
Self-improvement = verified successes become new training data.

The long-term target is a move-level policy, but the current work is below that.

## 2. What we have validated

### L1 configuration portfolio — the real success

Production, 60 s:

| Config | Runs | Mean | Median | Max |
|---|---:|---:|---:|---:|
| `series-default` (plain GA) | 4 | 152,440 | 152,440 | 152,440 |
| `itc4` | 71 | **169,769** | **169,410** | **192,570** |

`itc4` is **+11.4% mean / +11.1% median** over plain GA at the same wall-clock.
This is the deployable result. It is a **configuration-level** win, not a
runtime Jev-JEPA win.

### Config-level oracle gate — closed 2026-11-15

5 configs × 5 instances × 5 paired seeds, 60 s, **125/125 valid**:

| Instance | `itc4` mean | Oracle mean | Oracle config | Oracle vs `itc4` |
|---|---:|---:|---|---:|
| production-faculty | 164,848 | 167,908 | `itc3` | **+1.86%** |
| tg-spr18 | 968,565 | 968,565 | `itc4` | 0.00% |
| tg-fal17 | 992,972 | 992,972 | `itc4` | 0.00% |
| lums-spr18 | 999,930 | 999,930 | `itc4` | 0.00% |
| lums-fal17 | 999,830 | 999,830 | `itc4` | 0.00% |

- Equal-weight instance oracle: **+0.37%**
- Production oracle: **+1.86%**, paired 95% CI **[-3.44%, +7.15%]** (includes
  zero)
- ITC oracle: **+0.00%**
- Best fixed config in this 5-seed sample: `itc3` (+0.34%), but the LOO
  selector is **−0.03%**

**Gate: stop.** The config oracle is far below the 3% training threshold, and
the only positive production point estimate is not significant. No
config-level Jev/JEPA selector was trained. `itc4` remains the deployable
default; the 71-run production mean is **169,769** versus 164,848 in this
5-seed sample. Full protocol and caveats:
[CONFIG-ORACLE-RESULTS.md](CONFIG-ORACLE-RESULTS.md).

### Runtime strategy portfolio gate — closed 2026-11-15

25 main runs (5 instances × 5 seeds), 8 checkpoints per run, six runtime
strategies, **2 s action + 2 s recovery**, 198 states. The live search was
unchanged; each fork was exact-verified.

| Policy | Cross-domain macro | Production only |
|---|---:|---:|
| always `continue` | +0.17% | +0.80% |
| best fixed strategy | +0.21% | +1.00% (`perturb`) |
| per-state oracle | +0.51% | +2.41% |
| LORO meta-gap over fixed/domain rule | **+0.30 pp** | **+1.41 pp** |

- Cross-domain 95% CI for the LORO meta-gap: **[+0.07, +0.57] pp**.
- ITC contributed essentially zero: `tg-fal17` +0.00 pp, `tg-spr18` +0.05 pp,
  both `lums` 0.00 pp.
- Production was positive in **all five held-out runs** (+0.69 to +2.79 pp).
- A shallow HGB policy did **not** capture it: all-instance **−0.06 pp** vs the
  domain rule; production-only **−0.11 pp** vs fixed `perturb`. The oracle is
  real; 40 production states are not enough to identify it.

**Decision: cross-domain stop.** Do not train a generic multi-instance
meta-policy on this portfolio. The production signal is the first real
state-dependent runtime meta-gap, but it needs a production-only Stage 2 with
substantially more states. Full result:
[PORTFOLIO-GATE-RESULTS.md](PORTFOLIO-GATE-RESULTS.md).

### ITC room-aware action pilot — negative 2026-11-16

Attempted B2: a 10 s/120 s `roomsearch` post-pass and a 60 s/300 s
`roomrepair` + `roomsearch` on the ITC time schedules from the 25-run gate.

- The 10 s totals looked good (`lums-spr18` 362–424, `lums-fal17` 575–599)
  but `score.py` reported **1,950 / 4,941 room collisions** — invalid.
- 120 s roomsearch still left 1,784 collisions on `lums-spr18`.
- 60 s roomrepair + roomsearch left 1,370; 300 s + 30 s left 992.
- `tg-fal17` had 8–16 collisions and `tg-spr18` 13–21.

**B2 is not validated.** A room post-pass cannot repair a room-blind time
schedule. A valid ITC action must change the time search itself (room-pressure
penalty or the full-soft LNS/room pipeline), not just assign rooms afterward.
Full result: [ITC-ROOM-ACTION-PILOT.md](ITC-ROOM-ACTION-PILOT.md).

### L2 runtime controller

Safe clone → action → exact verify → adopt only a complete improvement.
Fixed late-checkpoint policies are neutral/slightly positive. The
trajectory-gated LNS policy was positive in an 8-run pilot but neutral in the
40-run confirmation (168,542 vs 168,996 mean, −0.3%, CI includes zero).
Do not scale this runtime action set.

### L3 step 1 — one new action, ejection-chain

Single new primitive implemented and frozen after one benchmark:

| Domain | Fixed first ejection | Oracle over ejection | W/T/L |
|---|---:|---:|---:|
| AcaTime (20 states) | **+359.5** | +477.0 | 7/3/10 |
| ITC `tg-spr18` (12 states) | +20.7 | +45.7 | 5/3/4 |

A real but modest AcaTime positive; neutral on ITC. No 1b/1c/1d.

### Step 3 — 200 shared-schema states

100 AcaTime + 100 ITC, 200/200 schema-valid, 7 actions/state.

| Domain | Continue | Oracle | Oracle gap | Positive |
|---|---:|---:|---:|---:|
| AcaTime | 1,004.1 | 3,470.9 | **+2,466.8** | 84% |
| ITC combined | 57.8 | 147.5 | +89.8 | 39% |
| `tg-spr18` | 99.0 | 243.8 | +144.8 | 50% |
| `tg-fal17` | 16.5 | 51.2 | +34.7 | 28% |

Fixed actions are weak: AcaTime ejection +134.5, exact −326.6, targeted −693.0.
The winners exist, but the fixed action cannot identify them.

Constraint-family coverage is narrow: AcaTime is `time`/teacher only; ITC is
`structure`/teacher only. This is a data limitation, not a schema bug.

### Step 4a — Jev ranker — negative

200 states, 1,400 actions, 95 features, grouped 5-fold CV:

| Policy | Mean delta vs continue | W/T/L | Continue rate |
|---|---:|---:|---:|
| always continue | 0.0 | 0/200/0 | 1.00 |
| best fixed type | −178.3 | 35/66/99 | 0.00 |
| HGB value | −110.6 | 11/154/35 | 0.69 |
| Jev value MLP | −112.0 | 29/106/65 | 0.29 |
| Jev listwise MLP | −143.0 | 27/113/60 | 0.35 |
| oracle | **+1,278.3** | 123/77/0 | 0.39 |

Best post-hoc threshold: HGB +26.6 with 89% continue — effectively continue.
Leave-one-domain-out is negative. Three variants used; **no fourth**.

### External Jev zero-shot — negative

`Jev-Style-0.8B` and `StartLux-4B` run technically but fail zero-shot on
timetabling candidate ranking. This is domain transfer failure, not runtime
failure. Do not fine-tune them on 200 states.

### Run-level trajectory world model (2026-11-18) — the validated learned component

New data layer: `TrajectoryEnabled`/`TrajectoryFile`/`TrajectoryEveryMs` params +
a hook in `GeneticScheduleAlgorithmUnit` (off by default; one JSON line per 100 ms
with `elapsed_ms/iteration/score/best_score/base_score/stagnation`, plus a
`final:true` line; verified `final == runner-reported best` on every run).
Collectors/analysis: `collect_trajectories.sh` (batched, resumable per seed,
`STRATEGIC=1` fork mode, `SEED_SCHEDULE` for ITC), `analyze_trajectories.py`,
`train_world_model.py` (mini-JEPA temporal encoder + linear/HGB baselines, LOO),
`train_meta_policy.py` (Jev action policy on the JEPA latent), `eval_run_policy.py`
(run-level policy simulation), `score_itc_runs.py` (official scorer per run).

Data in `experiments/learned-search/data/trajectories/`: batch1–3 (40 runs),
grid-t30/t15 (32 runs, 15/30 s), strat-batch1/2 (32 runs @120 s with 2 s forks),
strat-big1/2 (32 runs @270 s, **low-power regime**), m1-t300 (16 @300 s,
low-power), m2-t300 (8 @300 s, 10–15 s fork budgets, low-power), itc-unseeded
(40 @60 s, low-power), itc-regimes (21 @300 s, low-power, in progress).
**Regime caveat:** low-power mode ≈ 3.4× fewer iterations per wall-second
(measured); never mix low-power and full-power batches in one model.

Findings:

1. **World model (JEPA) validated at run level.** LOO over 64 prod 60 s runs,
   ranking by predicted final from prefix@t: naive `best@t` +0.41 mean Spearman
   vs **mini-JEPA +0.72** (t=5 s: +0.22 vs **+0.60**; t=10 s: +0.36 vs **+0.73**;
   t=20 s: +0.64 vs **+0.83**). Absolute: at t=10 s median rel err 4.6% vs naive
   6.6%. At a 300 s budget, early prediction only works from ~120 s
   (Spearman −0.18@30 s → +0.38@180 s, n=16).
2. **Run-level oracles:** prod 60 s seed variance **+12.1%** (best-of-32),
   300 s **+13.7%**. At fixed wall-clock on 8 cores, restarts/racing lose
   (concave anytime curve: 157.9k@15 s → 193.5k@300 s; best-of-2@150 s = −3.6%,
   best-of-5@60 s = −8.8% at 300 s; best-of-2@30 s = −2.2% at 60 s).
   **Server regime** (lineages at full speed): race-kill top-1 at t=10 s, k=8:
   model **+2.6%** vs solo, naive +2.1%, oracle +7.6%. Restart-if-bad at t=10 s:
   model **+1.0%** vs naive +0.3%.
3. **Action-level gates frozen negative** (anti-loop: 3 variants each).
   86 checkpoints @120 s: oracle +1.68 pp, jepa-value −0.06 pp.
   316 checkpoints @270 s: oracle +1.75 pp, best-fixed +0.11, jepa-value +0.11,
   hgb −0.24, jepa-pre −0.19 pp. Big budgets (10–15 s) at 300 s (m2): oracle
   +1.50 pp but **median +0.25 pp**, all actions negative vs continue
   (switch_portfolio −2.34 pp) — winner's curse. No capturable in-run action
   oracle at feasible data scale.
4. **ITC run level is empty; regime level measured (M4/M5, 2026-11-18,
   300 s, low-power, official `score.py`):** seeded runs plateau (0% variance);
   unseeded GA at 60 s returns **0 feasible results on all 5 instances**
   (constructive forward-check eats the whole budget — the structural wall).
   Same-core regime oracle at 300 s (plain vs room-aware DTO × seeds):
   - tg-fal17: room-aware **feasible** 6,903–7,200 (mean 7,098; seed spread ~4%);
     plain nominal 7,185–7,801 but **infeasible** (3–6 soft room violations).
   - lums-fal17: both regimes identical 1,240 (2 soft violations) — plateau.
   - tg-spr18: neither regime feasible at 300 s (hard violations 1–3,
     costs 33–38k) — needs longer budget or a room post-pass.
   So on ITC the same-core lever is **regime choice (room-aware DTO), which
   mainly buys feasibility** on tg-fal17, plus ~4% seed spread within a regime;
   the large W5-vs-plain gap (~17–25% on tg-fal17) is full-power and partly a
   feasibility effect (already paper claim C6).
5. **Improvement-rate profile** (prod 60 s): 7.5 → 2.3 improvements/10 s,
   big jumps (>2,000) vanish after 50 s; improvements/run correlate with final
   at +0.39 — runs that keep improving end better.
6. **World model v2 quick test (2026-11-18, 178 trajectories, 4 domains,
   2 power regimes): negative.** Bigger multi-horizon JEPA with
   domain/budget/regime embeddings: LOO prod-60s t=10 s = +0.354 (v1: +0.726,
   naive: +0.458) — v2 underperforms v1 in-domain; LOIO held-out domains do
   not beat naive (tg-fal17 +0.70 vs +0.73, tg-spr18 +0.32 vs +0.60,
   lums-fal17 NaN — plateau, zero variance). Ablation (jepa_w=0): value-only
   ≥ JEPA-loss variant (+0.46 vs +0.21 on prod held-out) — the latent loss
   does not pay at this scale. Conclusion: the world model is
   domain/budget-specific; no cross-instance transfer with current data;
   v1 (per-horizon, prod-only) remains the best model. Frozen per anti-loop.

## 3. The central law

```text
policy_gain ≤ oracle_gap
realized_gain = oracle_gap × capture_rate
```

- **Oracle gap** = mean(best measured action − continue) at a decision state.
- **Capture rate** = how much of that gap the policy actually gets.
- More action variety can raise the oracle gap, but it does not automatically
  raise capture.
- Adding redundant/noisy/expensive actions can raise the oracle while lowering
  the realized outcome.
- The current 95-feature ranker has a large AcaTime oracle (+2,467) but
  **negative capture**. The problem is identifiability, not architecture size.

## 4. Two-track plan

### Track A — config-level Jev-JEPA (gate closed)

**Status 2026-11-15: gate measured and closed.** The 5-seed oracle over
`itc4` is **+0.37%** equal-weight (production +1.86% with a CI that includes
zero; ITC +0.00%). This is below the 3% gate, so **no selector was trained**.
The rest of this section is kept as the protocol that would be used only if a
future config/action set clears the gate.

**Why this was tried:** config choices can have 10–25% differences; per-state
actions have 1–2%. The config level was expected to have the large,
capturable oracle. This particular five-config portfolio did not: the measured
spread was +0.37%.

**Target:** select/adapt configs per instance/constraint regime, at fixed
wall-clock, with the exact solver.

**Data:**

- configs: `series-default`, `itc4`, `itc3-ils`, `itc3`, `series-ils`;
- instances: production faculty, `tg-spr18`, `tg-fal17`, `lums-spr18`,
  `lums-fal17`; add more institutions if available;
- 5+ seeds per config × instance at 60 s (and optionally 600 s);
- exact score, feasibility, wall-clock.

**Analysis:**

1. per-instance config oracle vs fixed `itc4`;
2. best fixed config per domain;
3. leave-one-instance-out selector regret;
4. normalized score across instances.

**Gate:**

- if config oracle over `itc4` is **<3%**: a selector is not worth training;
- if **3–10%**: train a selector; expect a few percent;
- if **>10%**: +10% over `itc4` is theoretically possible; train Jev/JEPA.

**Model if the gate passes:**

- state: instance + constraint summary (not per-state);
- action: config token;
- Jev: select config/portfolio;
- JEPA: predict score/risk distribution;
- train with leave-one-instance-out;
- exact solver runs the chosen config.

This is the most realistic path to a **+10% meta-model**, because the choice
set is high-leverage and low-dimensional.

### Track B — action-level Jev-JEPA (long-term)

**Status 2026-11-15:** partially unblocked, not trainable yet. The runtime
portfolio has a real **production** oracle (+1.41 pp LORO), but ITC has no
action headroom and a small HGB policy failed to capture the production gap.
The data is 198 states / 40 production states, far below the 1,000+ state
precondition. Do not start Jev/JEPA training yet.

**Update 2026-11-16:** the first ITC room-aware action attempt failed: a
roomsearch/roomrepair post-pass leaves 992–4,941 room collisions because the
time-only GA schedule is room-infeasible. ITC needs a room-aware **time**
search, not a post-pass. See [ITC-ROOM-ACTION-PILOT.md](ITC-ROOM-ACTION-PILOT.md).

Do not start until the preconditions are met.

**Preconditions:**

1. a fixed action beats `continue` by a meaningful margin (≥1–2k) at equal
   wall-clock;
2. full post-state transitions are collected, not only scores;
3. 1,000+ states across diverse constraints/institutions;
4. 10k+ transitions for JEPA pretraining;
5. constraint families include room, distribution, student, teacher,
   preference — not only time/structure.

**Architecture:**

- heterogeneous graph/token state encoder (series/classes, teachers, groups,
  rooms, time, constraints, recent search dynamics);
- typed action tokens (type, target entities, parameters, budget);
- Jev policy: listwise ranking + value + gate;
- JEPA: action-conditioned latent predictor + value/effect head, EMA target;
- planner: top-k, exact verification, verified adoption;
- expert iteration: verified successes + counterfactuals retrain the policy.

**Training:**

- pretrain JEPA on transitions: `latent_loss + value_loss`;
- train Jev on counterfactual rankings: `listwise + Huber + pairwise + gate`;
- leave-one-run-out and leave-one-domain-out;
- online A/B at fixed wall-clock against `itc4` and best fixed action.

**Gate:**

- offline: chosen gain > continue and best fixed action;
- capture rate meaningful (e.g., >20–30% of oracle);
- online: beats `itc4` or the best fixed action at equal wall-clock;
- if not, document and stop; no infinite architecture search.

## 5. Anti-loop contract

- Step 1 is closed. No ejection 1b/1c/1d.
- Step 4a is closed. No fourth Jev model variant on 200 states.
- No new ranker on the current 200 states; the data cannot support it.
- No fine-tuning external Jev/LLMs on 200 states.
- Max **three** model variants per step.
- If a gate fails, freeze it, write the result, and move on.
- Every claim is measured at fixed wall-clock with exact scores.

## 6. Non-negotiables

- Exact solver remains the feasibility/score guarantee.
- Do not use per-instance IDs or raw institution-specific rule IDs as model
  features.
- Do not mistake a config-level win for a runtime Jev-JEPA win.
- Do not skip the config-level oracle measurement before training a selector.
- Do not start action-level Jev-JEPA without full post-state transitions and
  diverse constraints.
- The `itc4` config portfolio is the current deployable success; do not lose it.

## 7. Current assets / commands

Docs:

- `JEV-JEPA-GOAL.md` — north star and ladder.
- `GENERIC-META-ROADMAP.md` — bounded steps 1–5, decision log.
- `META-SCHEMA-V1.md` — shared AcaTime/ITC contract.
- `TRAIN-JEPA-RESULTS.md` — all results and caveats.
- `CONFIG-ORACLE-RESULTS.md` — config oracle gate result.
- `PORTFOLIO-GATE-RESULTS.md` — runtime strategy-portfolio gate result.
- `ITC-ROOM-ACTION-PILOT.md` — room-aware ITC action pilot (negative).
- `RUNTIME-CONTROLLER-V1.md` — L2 controller.
- `L3-ACTION-GENERATOR.md` — step 1 / candidate generator.

Data:

- `data/meta-step3-acatime.jsonl` — 100 states.
- `data/meta-step3-tg-spr18.jsonl` — 50 states.
- `data/meta-step3-tg-fal17.jsonl` — 50 states.
- `data/config-oracle-rows.jsonl` — 125 config×instance×seed rows.
- `data/config-oracle.json` — config oracle summary.
- `data/portfolio-v2-gate/` + `data/portfolio-v2-gate.json` — 25-run
  runtime-strategy gate.
- `data/portfolio-v2-policy*.json` — small HGB policy pilots.
- `data/portfolio-learnability.json` — learning-curve diagnostic (flat/negative).
- `data/itc-roomsearch.json` — roomsearch pilot, `valid=false` on all rows.
- `data/portfolio-bench/` and `data/portfolio-production-repeats.json` —
  config portfolio evidence.

Code:

- `collect_l3_candidates.py` — resumable collector.
- `run_step3_collection.sh` — resumable 100/50/50 collection.
- `meta_schema.py` + `test_meta_schema.py` — shared schema/adapters.
- `meta_step3_report.py` — coverage/headroom report.
- `train_jev_meta.py` — step 4a rankers (negative; keep as evidence).
- `portfolio_bench.py` / `portfolio_selector.py` — config portfolio.
- `config_oracle_bench.py` — resumable 5-seed config oracle benchmark.
- `config_oracle_report.py` — Markdown report from the oracle summary.
- `collect_portfolio_gate.py` — resumable 25-run strategy-portfolio collector.
- `analyze_portfolio_gate.py` — meta-gap/LORO analysis.
- `report_portfolio_gate.py` — Markdown report for the portfolio gate.
- `train_portfolio_policy.py` — shallow state-policy pilot (negative).
- `diagnose_portfolio_learnability.py` — learning-curve check.
- `eval_itc_roomsearch.py` — roomsearch/score harness (negative).

## 8. Next step

**2026-11-18 — representation changed; run-level world model validated; action-level gates frozen.**

The JEPA-latent representation was tried (see §2 run-level subsection): it wins
at run level (world model beats the `best@t` baseline at every horizon, LOO) and
fails at action level (316 checkpoints, 3 variants, all ≤ best-fixed; big-budget
forks at 300 s are winner's curse). Per the anti-loop contract those gates are
**frozen**; do not run more checkpoint-fork batches or a fourth action variant.

`itc4` remains the deployable default (+11.4% over plain GA on production).

**2026-11-18 (later) — restart-if-bad shipped in-solver, live A/B at 60 s is NULL.**

v1 world model exported to `data/world_model_t10.json` (portable JSON weights,
C# parity test within 0.5% on exported test vectors) and wired into
`GeneticScheduleAlgorithmUnit` via `RestartEnabled/RestartModelFile/RestartProbeMs/RestartThreshold`
(probe at t=10 s, restart = fresh lineage, best-so-far kept, monotone-safe).
First live A/B (12 paired seeds, 60 s, full power) fired **0/12 restarts**: the
exported threshold was q0.35 over mixed 15/30/60 s budgets (163,763) while 60 s
predictions run higher — recalibrated to per-budget `thresholds` in the JSON
(60 s → 167,848), C# picks the nearest budget. Second A/B: **4/12 restarts fired
(seeds 4,5,10,12), mean gain −0.04% (95% CI ±2.3%), p=0.97 — null.** Also noted:
the solver is not reproducible across invocations at the same seed (internal
parallelism), so paired-seed A/Bs carry run-level noise; and live probe
predictions skew high vs training (mean 171.8k vs 170.2k), so fewer restarts
fire than the offline q implies. Offline sim had said +1.0% (model) vs +0.3%
(naive) — live on 8 cores it does not materialize, consistent with
best-of-2@30 s = −2.2% measured earlier. **In-solver restart-if-bad on the Mac
is a frozen null gate.** The +5%-at-fixed-wall-clock path remains server-only
racing (k=8 lineages, model kill at t=10 s: offline +2.6–3.0% vs solo).

**2026-11-18 (night) — 300 s full-power data collected; run-level selection capped; pivot to instance-level meta model.**

- `t300-fp`: 16 prod 300 s **full-power** trajectories, all complete (seeds 41–56).
  Finals 179,310–219,010, mean 196,371 → **seed spread at 300 s = +11.5% (max vs mean)**.
- World model retrained on all 80 full-power runs (15/30/60/300 s): overall LOO
  Spearman @t=10 s **+0.846** (naive +0.259) — but restricted to the 16 300 s runs
  the model is **+0.41 vs naive +0.52** (trained on 16 alone: +0.17, t=30 even −0.62).
  **At the 300 s horizon the early trajectory does not predict the final** — the
  big seed gains arrive late.
- Offline restart-if-bad sim on the 16×300 s runs (replacement = empirical
  best@(300−t)): best policy naive t=10 s q=0.5 → **+1.7%**; model never beats
  naive; restarts after t=60 all negative; **oracle restart at t=10 caps at +2.6%**.
  → On one 8-core machine, run-level selection at fixed 300 s is capped at ~+2–3%;
  the +11.5% seed oracle needs parallel full-speed lineages (server-only).
- **ITC instance-level regime selector** (the pivot): per-instance features vs
  room-aware label (low-power itc-regimes official scores): `students_per_cap`
  separates perfectly — tg-fal17 13.96 (ra feasible 6,903–7,200) vs others
  ≤ 4.99 (ra no effect). Rule `students_per_cap > ~8 → room-aware` predicts
  iku-fal17 (4.55) and lums-spr18 (4.75) → plain; full-power labels for those two
  collecting now (`itc-regimes-fp`, 8 runs @300 s) to validate.

**2026-11-19 — ITC instance-level regime selector: PROVEN at full power (official 300 s scores).**

`itc-regimes-all-fp`: all 5 local ITC2019 instances x {plain, room-aware} x 2
seeds @300 s **full power**, official scores (`train_instance_selector.py`):

| instance | students/cap | plain | room-aware | selector picks |
|---|---|---|---|---|
| tg-fal17 | 13.96 | infeasible (7,369/7,171, viol 3–7) | **feasible 6,828/6,937** | ra |
| tg-spr18 | 0* | infeasible (36.7–38.1k) | infeasible (35.2k, viol 3) | plain |
| lums-fal17 | 4.99 | feasible 1,524 | feasible 1,524 | plain |
| lums-spr18 | 4.75 | feasible 787 | feasible 787 | plain |
| iku-fal17 | 4.55 | infeasible (118,094, viol 64) | identical | plain |

\*tg-spr18's data file carries no student counts (ratio reads 0).

Rule `students_per_cap > ~5 → room-aware`: in-sample 5/5, **LOO 4/5**. Selector
vs baselines on official costs: feasible **3/5 vs always-plain 2/5** — the whole
gain is the tg-fal17 feasibility flip (INF → 6,828), zero loss elsewhere.
iku-fal17 (12.3 events/room but 4.55 students/cap) shows the driver is
**demand/capacity, not room load**. Note: full power itself flips lums-fal17 to
feasible (1,524) vs low-power (1,240 infeasible) — power regime matters for
feasibility, keep regimes separate. Run-level jepa on ITC stays **empty**
(seeded runs plateau at the seed score; unseeded GA = 0 feasible at 60 s).

**2026-11-19 — powered live A/B (32 vs 32, 60 s, full power): restart-if-bad is a definitive LIVE NULL.**

`ab-restart/ab-t60-v3.log`: paired seeds 1–32, 10/32 restarts fired. Mean restart
171,247 vs solo 171,016 → **+0.13%, paired t p=0.93, 95% CI [−3.0%, +3.3%]**;
on the restarted subset itself the gain is **−1,226** (negative). The offline
+1.0% sim does not materialize live at 60 s: restarting at t=10 s spends 17% of
budget and the fresh 50 s lineage rarely beats continuing. Run-level world-model
control is now **frozen null on one machine at both 60 s and 300 s** (300 s cap
measured earlier: +1.3% naive / +2.6% oracle). The model's offline ranking skill
(LOO +0.73 vs +0.36) is real but not convertible to a live single-machine gain.

**Where the jev-jepa meta model stands (final measured map):** instance-level
selection is the replicated win — ITC regime selector (feasible 3/5 vs 2/5,
tg-fal17 → 6,828, LOO 4/5) and AcaTime config portfolio (+11.4% mean, 71 runs,
paired A/B still optional for the write-up). Run-level control: real as a
ranker, null as a live controller on one machine; server race-kill +2.6–3.0%
offline remains the only >+3% fixed-wall-clock path (needs ≥16 cores).

**2026-11-19 (evening) — paired GA-vs-jev-jepa A/B at 60 s confirms +11% with CI.**

`ab-restart/ab-ga-vs-jev-t60.log`: 12 paired seeds, plain GA (series-default)
vs jev-jepa arm (itc4 config + world-model restart hook, 4 restarts fired).
GA mean 152,602 vs jev 169,578 → **+11.12%, paired t=6.89, p<0.0001, 95% CI
[+7.6%, +14.7%], wins 12/12**. The +11.4% headline replicates as a paired
comparison; the restart hook inside the jev arm neither helped nor hurt (null,
as established). AcaTime claim is now: meta arm (itc4+jev hook) beats plain GA
by +11% with a paired CI on the same seeds.

**2026-11-19 (night) — config gain generalizes to a SECOND AcaTime instance.**

Paired 12v12 at 60 s on `api-scheduledata-s3.json` (992 groups, 48 rooms,
2024-2025 — a different instance from the 830-group bench): itc4(+hook) vs
series-default → **+66.4% mean** (724,502 vs 435,346), paired t=4.02, p=0.002,
95% CI [+30%, +103%], wins 11/12 (hook fired 0 times — inert, as expected).
Together with the first instance (+11.12%, p<0.0001, 12/12): the meta
config/portfolio arm beats plain GA on **both** AcaTime instances with paired
CIs — the gain is not run-count luck. jev run-level hook remains a measured
null in both.

**2026-11-19 (night, final run-level gate) — 300 s live A/B: restart-if-bad NULL-to-NEGATIVE even with the 2×-data model.**

32 full-power 300 s runs collected (t300-fp + t300-fp2); at t=20 s the model ranks
LOO **+0.80 vs naive +0.41** (first horizon where it clearly beats naive); offline
sim: restart t=20 s q=0.25 → +1.78% (naive +1.14%, oracle +2.0%). Exported
`world_model_t300_t20.json` (C# parity exact at probe 20 s). Live 8v8 paired at
300 s: restart arm 196,485 vs solo 208,969 → **−5.97%**, p=0.17, CI [−15.2%,
+3.2%], 2W/6L; both restarted seeds lost (−20k/−40k). The offline gain does not
materialize live (replacement-draw optimism). **Run-level jev-jepa control is
now closed null/negative at 60 s AND 300 s on one machine.** Final map stands:
wins are instance-level (ITC regime selector, feasible 3/5 vs 2/5) and
config-portfolio (+11.1% / +66.4% paired on two AcaTime instances); server
race-kill (+2.6–3.0% offline) remains the only in-run path, needs ≥16 cores.

**2026-11-20 — Step 1 (commit 7b4487d, blocker-aware conflict topology + repaired
primitives) is a REAL same-config win: +13.97% at 60 s.**

Paired 12v12 at 60 s, itc4 params, AcaTime bench: pre-Step-1 baseline (8fbb817,
worktree /tmp/acatime-base) mean 169,178 vs current committed code 192,812 →
**+23,633 (+13.97%), paired t=4.89, p=0.0005, 95% CI [+7.7%, +20.3%], 11/12 wins**
(`ab-restart/ab-step1.log`). The old TryEvictChainMove/AddRelatedSeries were
blind on AcaTime (1-slot ITC logic, random padding); the D0/D1/D2-aware versions
fix that. Combined with the config portfolio (+11.12% vs series-default measured
on pre-Step-1 code), the committed solver is roughly +27% over plain GA on the
bench instance. Smoke anecdotes from the other agent's log are now backed by a
paired A/B.

**Open next steps (in order):**

1. **M4/M5 done (2026-11-18):** ITC regime oracle at 300 s measured (§2.4) —
   room-aware buys feasibility on tg-fal17 (~7.1k feasible), not a clean +5%
   over a valid GA baseline; lums-fal17 plateaus; tg-spr18 infeasible at 300 s.
   If an ITC meta-model is built, it is a **regime selector** (instance features
   + short probe → room-aware vs plain), official scorer as referee — same GA
   core, fixed 300 s. Do not expect +5% on ITC from run-level control (none
   exists); expect feasibility + ~4% seed spread on tg-fal17.
2. **Server racing A/B for AcaTime**: ≥32 cores, k=8 lineages × 60 s (or 300 s),
   world-model kill at t=10 s vs solo `itc4`, paired seeds, exact scores.
   Offline simulation: model kill +2.6–3.0% vs solo, oracle +7.6–13.7%.
   This is the only measured path to **+5% on AcaTime at fixed wall-clock**;
   on the 8-core laptop restarts/racing lose (measured), so do not run it there.
3. **Write up**: world model (validated) + frozen negative gates (config oracle,
   L2 portfolio, L3 rankers, action-level forks incl. winner's-curse evidence)
   + the ITC unseeded infeasibility finding (GA from scratch = 0 results at
   60 s on all 5 ITC2019 instances).

Do not train action-level Jev on more checkpoint forks; do not mix low-power
and full-power trajectory batches in one model; do not claim fixed-wall-clock
racing wins on 8 cores.

**2026-11-20 — Step 2 implemented: post-perturbation recovery critic (Breakthrough 1) in C#, live A/B running.**

- `Diagnostics/RecoveryCritic.cs`: HGB JSON port (`config/feature_keys/trees`,
  prediction = `init + Σ leaf value` — exporter stores leaf values pre-scaled
  by lr; verified against exported `test_vectors`). Parity test
  `RecoveryCriticTests.cs`: 13/13 pass (`dotnet test -c Release`).
- Params (off by default): `RecoveryCriticEnabled`, `RecoveryCriticModelFile`,
  `RecoveryCriticTopK` (default 1).
- Wiring: `MaybeRunRuntimeController` is now two-phase when enabled — phase 1
  executes ALL `_runtimeActions` fast (0 ms recovery) and scores each landing
  state with the critic (portable 16 features, `BuildCriticFeatures`); phase 2
  gives the expensive `RuntimeControllerRecoveryMs` rollout only to the top-K
  by predicted recovery gain (others get `recoveryMs=0`). Adoption logic
  unchanged. Smoke 60 s: critic live, top-1 recovery per checkpoint.
- Model used: `data/step2_critic_v2_portable.json` (16 portable features,
  trained on strat-batch1/2 + strat-step2 forks; held-out spearman +0.481,
  top-1 null p=0.66 — the 135-feature topology critic v1 had top-1 p=0.017 on
  one split, so a topology-feature v3 retrained on strat-step2raw snapshots is
  the follow-up if this A/B is null). Versioned files, never overwritten.
- A/B: `ab_step2_critic.sh`, 12 paired seeds @60 s bench, itc4 + runtime
  controller (5 actions, recovery 2000 ms, max 30 s controller budget),
  arm off = recover all, arm on = critic top-1. Log:
  `data/ab-restart/ab-step2.log` (2 batches of 12, interleaved arms).
  **Result 2026-11-20: NULL — mean −0.18% (195,326 vs 195,677), paired
  t=−0.05, p=0.96, 95% CI [−15,174, +14,472], 5 wins / 7 losses.**
  Consistent with the portable critic's offline top-1 gate being null
  (p=0.66): the 16 portable features do not separate recovery winners live.
  Gate frozen per the anti-loop contract; the only remaining Step-2 variant
  is a topology-feature critic (v3, from strat-step2raw snapshots), whose
  offline top-1 was itself inconsistent (p=0.017 one split, p=0.33 another) —
  treat as low-probability.

**2026-11-20 (fix) — Step 2 rebuilt with the landing state actually visible; v3 critic shows real offline signal.**

Review of the null found the structural cause: `RunTargetedLnsAction` /
`RunExactSubAction` / `RunEjectionChainAction` returned `source` unchanged
unless the candidate *immediately* improved, so for most forks `run.After ==
source` and the 2 s "recovery" was just continue-from-source with a new seed
(RNG drift → unpredictable label). Fix (uncommitted): `KeepPerturbed` flag on
`StrategicActionSpec` (+ `StrategicActionKeepPerturbed` /
`RuntimeControllerKeepPerturbed` params) makes those executors return the true
perturbed x'; `BuildPostFeatures` adds imm_gain, post_unassigned,
changed_imm_count, changed_d0/d1/d2 sums of x' to both the live critic
features and the collected outcome records (`Post` field), keeping
train/serve symmetric. Collection `strat-step2fix` (14/16 runs complete
before a power cut; 314 forks, 290 with post, 48 negative-imm cases that
previously collapsed), RecoveryMs=250.
**Critic v3** (`data/step2_critic_v3.json`, 22 features, trained on
strat-step2fix only; v1/v2 files untouched): held-out **spearman +0.692,
top-1 0.667 vs random 0.111, p=0.0133** — first real fork-ranking signal.
C# parity test on its test_vectors passes (14/14). Live A/B
(`ab_step2_v3.sh`, 12 paired seeds @60 s, both arms KeepPerturbed +
250 ms recovery, on = v3 top-1) is ready but NOT run yet — needs full power
for clean wall-clock.

**2026-11-29 — Rigorous Audit of Prior Claims, Step 2 Freeze, and Pivot to Path 1.**

A code- and data-level audit uncovered **three evaluation mirages** in prior
reports and froze Step 2 in favour of a move-level architecture:

1. **Run-level `WorldModel.cs` is NOT better than `best@t` within a fixed budget:**
   - **60 s (`world_model_t10.json`):** `export_world_model.py` mixed
     `15s/30s/60s/300s` runs and leaked total budget `T/3600` as feature 5
     while naive `best@t` did not see `T`. Evaluated strictly within each fixed
     budget at $t=10\text{s}$, JEPA lost to naive `best@10s` on all three:
     15 s (`+0.335` vs `+0.576`), 30 s (`+0.391` vs `+0.474`), and 60 s
     (`+0.309` vs `+0.458`).
   - **300 s (`+0.795` vs `+0.408`):** Single-seed (`seed=0`) LOO bifurcation
     artifact (`pred_v` split bimodally between `~0.129` and `~0.194`). At
     `seed=1`, LOO drops to `+0.371`; under 4-fold CV across seeds `0/2/3/4`,
     JEPA scores `+0.324, +0.082, +0.364, +0.374` — all below naive `+0.408`.
   - **Live confirmation:** In `ab-ga-vs-jev-t60.log` and `ab-t300.log`, the
     deployed `WorldModel.cs` emitted near-constant offsets (`best + 13,740 ± 20`
     at 60 s; `best + 19,700 ± 150` at 300 s), behaving identically to
     thresholding `best@t`.
2. **Step 2 Critic v3 is weaker than trivial `argmax(imm_gain)` and had 4 implementation bugs:**
   - On `strat-step2fix` (350 outcomes, 35 states), 250 ms `recovery_gain - imm_gain`
     has **median `0`** (mean `+257`). Trivial `argmax(imm_gain)` already achieves
     Spearman **`+0.9106`** and top-1 **`29/34 = 0.853`**, beating Critic v3
     (`+0.692` / `0.667`).
   - Post features correlate null with recovery delta (`rec - imm`): `imm_gain`
     `-0.021` ($p=0.71$), `changed_d0_sum` `-0.045`, `changed_d1_sum` `-0.021`,
     `changed_d2_sum` `-0.023`. Only `4/56` negative-`imm` perturbations recovered
     above `0` in 250 ms.
   - Code audit found four bugs: (a) `_runtimeControllerElapsedMs` double-counted
     `run.TimeMs` across Phases 1 and 2, (b) `changed_count` and
     `changed_hotspot_*` used post-recovery state in training logs vs pre-recovery
     state in live inference (29.6% mismatch), (c) `2000ms` training action budget
     vs `500ms` in `ab_step2_v3.sh`, and (d) no tracked training script for
     `step2_critic_v3.json`.
   - **Resolution:** Step 2 solver wiring reverted cleanly to `7b4487d`;
     `RecoveryCritic.cs` and `RecoveryCriticTests.cs` archived under
     `experiments/learned-search/archive/step2/`. `ab_step2_v3.sh` cancelled.
3. **Phase-2 Changed-Token JEPA `5.1×` LNS claim was a plateau tie:**
   - `TRAIN-JEPA-RESULTS.md` explicitly records that at equal iterations
     (`5,000`), random LNS and the value model tied (`17,449 vs 17,452`);
     `5,211 vs 26,789` reflected plateau saturation plus 5× slower Python
     inference rather than 5.1× sample efficiency.
4. **Verified Bright Spot & Active Pivot (`PATH1-MOVE-JEV-JEPA-PLAN.md`):**
   - Even on top of Step 1 (`192,812`), hotspot-targeted `ejection_chain` beat
     `continue` by **`+4,422` mean** (median `+810`, 15W/8L) in `strat-step2fix`
     because `TryEvictChainMove` inside `itc4` still chooses random targets,
     clones the 7,485-slot schedule blindly, and reinserts blockers randomly.
   - Active roadmap shifts to **Path 1** ([PATH1-MOVE-JEV-JEPA-PLAN.md](PATH1-MOVE-JEV-JEPA-PLAN.md)):
     1) benchmark a strong non-ML heuristic baseline (`heat + D0/D1`, no-clone pre-filter),
     2) collect `50k–100k` dense local conflict-graph transitions with shared train/serve features,
     3) pass a strict offline PyTorch gate (`jepa_w > 0` + VICReg vs non-ML heuristic, multi-seed k-fold CV + zero-shot `s3`),
     4) export to C# (`< 0.1 ms`) for live 60 s A/B.

**2026-11-30 — Path 1 Stage 1 non-ML heuristic baseline (`EvictChainTopologyHeuristic`) beats Step 1 by +17.45% (12/12 wins).**

- Implemented opt-in `EvictChainTopologyHeuristic` (`LocalConflictQueries.cs`,
  `TryEvictChainMoveHeuristic` in `Individual.cs`, off by default): 75% hotspot
  + 25% exploration targeting, O(20) indexed blocker & 2-hop pre-screening
  before cloning, in-place touched-only trials under `ScanVerifyGuard` (0 clones
  on miss), and `D0`-first blocker reinsertion. Unit-tested (`12/12` pass).
- Paired 12v12 @ 60 s A/B (`ab_stage1_heuristic.sh`,
  `data/ab-restart/ab-stage1-heuristic.log`, seeds 1–12, interleaved batches
  of 6): `off` (`7b4487d` baseline) mean **`193,690`** (median `189,965`) vs
  `on` (`EvictChainTopologyHeuristic=true`) mean **`227,480`** (median
  **`226,270`**) → **`+33,790` (`+17.45%` of `off` mean; `+18.00%` mean paired
  %), paired $t = 6.90$, $p = 2.60 \times 10^{-5}$, 95% CI `[+23,008, +44,572]`
  pts (`[+11.88%, +23.01%]`), 12/12 wins**.
- Progression on AcaTime 830-group 60 s benchmark: plain GA (`~152.4k`) →
  `itc4` (`169.2k`) → Step 1 `7b4487d` (`193.7k`) → Stage 1 non-ML heuristic
  (**`227.5k`**). **`227,480`** is now the honest non-ML bar for Path 1 Stages
  2–4 (Jev-JEPA).

## 9. One-sentence handoff

> **Verified wins: `itc4` config portfolio (+11.12% / +66.4% paired on two
> AcaTime instances), Step 1 causal conflict-topology repairs (+13.97% paired
> at 60 s, `7b4487d`), Stage 1 fast non-ML heuristic baseline (`227,480` vs
> `193,690`, +17.45%, 12/12 wins), and the zero-budget ITC `students_per_cap`
> feasibility rule; all prior macro runtime rankers, run-level `WorldModel`
> ranking claims, and Step 2 recovery critic wiring are audited nulls/frozen,
> and active work is Path 1 move-level local conflict-graph Jev-JEPA inside
> `itc4` ([PATH1-MOVE-JEV-JEPA-PLAN.md](PATH1-MOVE-JEV-JEPA-PLAN.md)).**
