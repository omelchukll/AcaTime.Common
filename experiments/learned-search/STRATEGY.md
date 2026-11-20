# Long-term strategy — learned schedule world models (Jev-JEPA)

Status: living document, v0.1 — updated 2026-11-15
Scope: AcaTime UCTP + ITC2019 benchmark.

> **North-star goal — read first:** [JEV-JEPA-GOAL.md](JEV-JEPA-GOAL.md).
> The destination is a **runtime move-level Jev-JEPA policy**, with the exact
> solver as the deterministic executor/verifier. Configuration, runtime
> regime, neighbourhood ranking, and move-level policy are ladder rungs; do
> not skip rungs and do not mistake a config-level win for the destination.
>
> **Bounded execution plan:** [GENERIC-META-ROADMAP.md](GENERIC-META-ROADMAP.md).
> Step 1 is one new action + one benchmark + one go/no-go, then steps 2–4
> proceed. No 1b/1c/1d loop. **Master handoff:**
> [JEV-JEPA-MASTER-PLAN.md](JEV-JEPA-MASTER-PLAN.md).

This is the research direction behind the Phase-0 dataset work. It is
deliberately staged: each phase has a measurable gate, and no phase starts
until the previous gate passes.

## 1. Vision

Build a **learned world model of timetables** that can:

- represent a schedule as a latent state;
- predict the effect of a decision without rolling it out;
- choose among strategies/neighbourhoods with a typed decision model;
- transfer across institutions and rule sets;
- keep the exact solver as the feasibility/score guarantee.

This is not an LLM that writes timetables. It is a **decision architecture**:

> **Jev proposes, JEPA predicts, the exact solver verifies.**

The long-term artefact is a reusable schedule encoder + decision policy, not a
single tuned solver.

The **north star** is the move-level runtime policy (L4 in
[JEV-JEPA-GOAL.md](JEV-JEPA-GOAL.md)). The current work is on the lower
rungs: configuration portfolio, runtime regime control, and neighbourhood
ranking. A config-level win is a foundation, not the destination.

## 2. What "thinking in schedules" means

The unit of thought is not a word or a pixel. It is a typed
assignment/constraint graph:

- entities: group-subject, series, teacher, student group, room, day, pair;
- relations: assignment, conflict, precedence, room eligibility;
- objective: hard feasibility + user-defined soft-rule costs;
- dynamics: what happens to the graph under a macro-action.

JEPA learns a latent state `z_t` and an action-conditioned predictor
`P(z_{t+1} | z_t, a_t)`. Jev learns a typed distribution over decisions from a
semantic state card. Neither generates a timetable token by token.

## 3. System architecture

```
Instance + rules
      │
      ▼
Schedule encoder (GNN / Graph-Transformer) ──► z_t
      │                                         │
      │                          JEPA predictor P(z_{t+1} | z_t, a_t)
      │                                         │
      ▼                                         ▼
Jev decision model ──► strategy / action ──► exact solver ──► new state
      ▲                                         │
      └──────────── outcome / value ◄───────────┘
```

Layers:

1. **Semantic state card** — compact, human/LLM-readable summary: instance
   stats, top violations, hotspots, recent decisions. Used by Jev.
2. **Schedule encoder** — graph/token representation of the full state. Used by
   JEPA and the value head.
3. **Jev decision model** — typed probabilistic choices: operation, destroy
   strategy, target region, accept/reject, prioritisation.
4. **JEPA world model** — predicts the latent effect of a macro-action; ranks
   expensive destroy/repair rollouts without executing them.
5. **Planner** — short-horizon top-k or CEM over a semantically plausible
   shortlist; replan after each executed action.
6. **Exact solver** — hard constraints, feasibility, official score. Never
   replaced by a learned component.

## 4. Research questions

RQ1. Can a self-supervised schedule encoder learn a representation that
transfers across instances and rule sets?

RQ2. Can an action-conditioned JEPA rank expensive destroy/repair macro-actions
well enough to improve anytime performance under a fixed wall-clock?

RQ3. Does a Jev-style typed decision model beat UCB / hand-tuned portfolios for
operator and neighbourhood selection?

RQ4. Does the combination (Jev prior + JEPA predictive critique) beat either
component alone?

RQ5. What is the data/compute threshold at which a domain-specific schedule
foundation model becomes better than a per-instance model?

## 5. Staged roadmap

### Phase 0 — data and oracle gap (now)

Goal: build unbiased data and measure headroom before training anything.

Deliverables:

- snapshot writer + counterfactual fork harness (C#, done);
- Python LNS transition collector (in progress);
- shared schedule/action/outcome schema;
- baseline: logistic regression / LightGBM on the state card;
- oracle-gap report: distribution of `best_gain` and `best_horizon_gain`.

Gate:

- non-zero headroom on the target action space (≥10–15% positive snapshots);
- a dumb baseline beats majority/always-chain;
- labels are counterfactual, not just on-policy imitation.

Kill criterion: if the oracle gap is ~0 even with a long repair horizon, the
bottleneck is not decision-making; pivot to a better neighbourhood/repair
mechanism before training a model.

### Phase 1 — Jev-style decision model

Goal: typed decisions over a small action space (operator / destroy strategy /
accept-reject).

Data: 5k–20k counterfactual decisions from production faculty + LNS.

Model: 322M–0.8B open decision model, fp16 LoRA on MPS; or a small local
multi-task classifier if the open model is unstable.

Gate: beats UCB / hand-tuned on held-out runs at equal wall-clock, with
calibrated probabilities (Brier/ECE).

Status 2026-11-13: real production DTO collected (7,485 slots, 4 runs, 55
counterfactual decisions). The state-card GBDT does **not** beat majority for
best-op classification (0.600 vs 0.667), horizon regression is worse than the
mean (MAE 1,033.7 vs 991.7), and recoverability is at chance (AUC 0.519). 43.6%
of states have tied best horizon gains at the 1,920 recovery plateau. Do not
train a Jev model on 55 states; either collect hundreds of runs with richer
features, or pivot to the repair mechanism.

### Phase 2 — JEPA world model

Goal: rank destroy sets / macro-actions without exact rollouts.

Data: 20k–50k `(state, action, post_state, delta)` transitions.

Model: slot-transformer or graph JEPA (1–10M params) + value head, trained on
MPS for the prototype.

Gate: top-k ranking beats a supervised transformer/MAE/from-scratch baseline;
the learned ranking improves official score at fixed wall-clock.

Status 2026-11-13: first run done (`TRAIN-JEPA-RESULTS.md`). Value prediction
beats the mean/strategy baselines, but the model does not rank the rare
improving action. Counterfactual coverage is now done: 8 seeds / 32k
counterfactual records / 1,183 states / 27 actions per state. A quick retrain
raised overall top-1 from 0.500 to 0.653 (random 0.587), but **improving top-1
is still 0.057 vs random 0.127** — the model avoids the rare improving actions.
More data alone is not enough.

The candidate-level proposal model is now implemented (`train_jepa_proposal.py`):
per-class destruction head, set score, padding masks, and an instance-agnostic
set encoder (no per-instance positional embedding). MIL-only: MAE improves
(182.7 vs 200.3), but improving top-1 is 0.057 vs random 0.127.

**Per-class marginal inclusion labels** are now implemented:
`effect(c) = mean(delta | c excluded) - mean(delta | c included)`, masked Huber,
positive effects weighted 3×. Quick 2-epoch run: MAE 177.9, improving top-1
0.086, any-improving 0.114 (random 0.127), and the set-score regret is the best
of all methods (214.1 vs strategy 218.2). This is the first positive signal from
direct class supervision, but still near chance.

A 5-epoch run **plateaus** at the same improving top-1 / any-improving
(0.086 / 0.114) while eval MAE oscillates and early stopping keeps the epoch-2
checkpoint. This is a representation/label ceiling, not underfitting.

A first relation-aware bundle (static degrees + dynamic one-hop aggregates +
action-level internal/boundary counts) is **negative**: improving top-1 drops to
0.000, MAE worsens. The feature-concatenation path is closed; only a GNN or
relation-attention bias is worth a later experiment.

The **online proposal test** with the class-score shortlist is also negative.
5 seeds, 5,000 iterations, same budget: random ruin 17,452; group 17,782;
model-ranked shortlist 17,884; free top-k 20,128 (0 improvements). The offline
class-score signal does not transfer to the LNS loop.

However, the **structured post-state JEPA** (`--jepa-target changed`) changes the
offline picture: MAE 211.5, overall top-1 **0.684**, regret **199.8**, improving
top-1 0.114, any-improving 0.143. It beats the strategy baseline on top-1 and
regret for the first time. The useful signal is in the **value head**, not the
class-mean set score. The earlier online test did not use the value head.

Decision point:

- **A (done):** value-based shortlist at stagnation. Result: **tie** — 17,444 vs
  random 17,449 at 60 s, using 5.2k vs 26.8k iterations. The model matches the
  plateau but does not beat it; inference cost eats the time saved.
- **B:** pivot to Jev-style operator selection / a contextual bandit on the
  production-faculty action space.
- **C:** accept the negative result and write it up.

The Phase-2 kill criterion is now applied for JEPA-as-LNS-ranker on `tg-spr18`.
Do not add more architecture to this task. A harder instance (`lums`,
`tg-fal17`) or a different decision layer (feasibility, construction) would be a
new hypothesis, not a continuation.

### Phase 3 — Jev-JEPA meta-controller

Goal: combine the semantic prior with the predictive model at the **strategic**
level: where to spend the next block of search budget.

V1 action set: `continue`, `repair`, `perturb`, `stop`; then
`switch_portfolio` (production), `room_repair` (ITC), `cp_sat` (exact
sub-neighbourhood).

Planner: Jev chooses the strategy, JEPA predicts its outcome/value, the exact
solver executes it; observe and replan.

Detailed schema, state card, outcome format, collection protocol, and timeline:
**[META-CONTROLLER-V1.md](META-CONTROLLER-V1.md)**.

Gate: beats the best single component and the same-wall-clock baseline
(“spend the time on more cheap moves / always-repair”).

Status 2026-11-13: v1 collector implemented (`StrategicActionRunner.cs`,
`StrategicActionsEnabled`, `action-decisions-*.jsonl`,
`action-transitions-*.jsonl`) and the offline baseline (`baseline_actions.py`)
is in place. First production smoke shows `switch_portfolio` as the only
reliably positive action (+1,700 on one state); repair/perturb mostly fail.
The collector now forks only complete individuals — the first smoke forked an
incomplete pool member and produced all-zero labels. Jev is still untrained;
the current production sample is too small (tens of states, few positive) to
pass the GBDT gate.

Updated: with the ITC portfolio as the main search, production runs produced a
66-state, 7-run dataset and a 60-state, 10-run cheap-eval/repeats dataset. An
initial LORO looked near-perfect, but it was an evaluation leak: `choose_actions`
tie-broke on `gain_mean` (an outcome column). Corrected results: on the 10-run
cheap-eval subset k-NN k=20 gives mean regret 635.0 vs always-perturb 669.5
(wins 6/10), but on the combined 18-run dataset always-perturb wins
(559.0 vs k-NN 603.6, GBDT 807.1). **Gate: negative/neutral overall.** The
action space has headroom, but the current state card does not robustly beat a
simple default. A rule-aware batch (36 states; rule id/value/baseline/delta)
shifted the best default to `continue` (mean regret 567.6 vs perturb 711.7),
while k-NN was 729.4 and GBDT 875.6: the learned layer still lost. The next
hypothesis is the state representation (JEPA latent metric over rule
cells/conflicts, or an explicit portfolio-switch decision), not a larger
policy model. `repair` is never positive and should be replaced by a stronger
exact sub-neighbourhood action.

**Strategic JEPA metric (2026-11-13).** `train_strategic_jepa.py` implements a
set encoder over series/rule-hotspot/global tokens with a value head and an
EMA-target post-state effect head. On the 10-run cheap-eval set, the latent
k-NN (k=15) reaches mean LORO regret **593.6** vs always-perturb **669.5** and
raw-feature k-NN **647.4** (6 wins, 2 ties, 2 losses). On the rule-aware 6-run
set it loses to always-continue (**702.1** vs **567.6**). The value-only
ablation is **608.7**; token ablations are full **593.6**, global-only
**675.8**, series-only **844.7**. The **multi-view set encoder** is the active
ingredient, not yet the JEPA effect objective. This is a positive pilot for
the latent **metric**, not a confirmed JEPA-specific gain.

**20-run scale-up (2026-11-14):** the 10-run gain did not survive. Raw k-NN
k=15 **608.8**, JEPA latent k=20 **643.7**, always-continue **706.9**; both
win only 8/20 folds and the median is slightly worse than continue (raw
−26.3, JEPA −20.0). The JEPA latent is not better than raw features. The
10-run pilot was outlier-driven. The structured changed-token JEPA is the
final representation check.

**Structured changed-token JEPA (2026-11-14):** also negative. Latent k=15
**675.9**, value policy **670.7**, raw k-NN **608.8**, always-continue
**706.9**. The structured objective is worse than both raw k-NN and the
mean-target JEPA. Final: no JEPA-specific or robust gain on the 20-run
production set.

**Portfolio-switch-only (2026-11-14):** also negative. Stay vs switch:
15.8% switch rate, mean switch delta **−462.3**; always-stay is best (0.0),
best high-precision learned threshold **−2.9**. The switch wins are rare and
high-variance; the state card cannot identify them. The safe policy is stay
unless a stronger trigger/action is found.

**Targeted LNS + long-horizon recovery (2026-11-14):** the action library
improved, but the decision layer still fails. `targeted_lns` destroys top
rule/hotspot series and repairs them; a 2 s recovery horizon labels the
delayed effect. 6-run pilot: `targeted_lns` mean recovery **1,226.9** (max
**13,720**, 511 ms), `perturb` 1,168.3, `continue` 806.7; k-NN **993.6** vs
best fixed **1,152.8** (wins 4/6). **12-run scale-up:** k-NN (dynamic
features) **1,226.8** vs always-continue **1,468.2**, but wins only **3/12**,
median −25.8; GBDT 1,684.0; LinUCB bandit 1,129.2 vs 1,491.2.

**Hotspot flexibility + full-series JEPA (2026-11-14):** no rescue. New
series flexibility features; 6 new runs k-NN **1,773.9** vs continue
**1,276.1**. 18-run k-NN **1,345.6** vs continue **1,404.2**, but wins only
**5/18** folds (median −5.0). Full-series JEPA (128 tokens) **1,456.6** vs
continue **1,404.2**, raw k-NN **1,435.6**. Final representation result: the
bottleneck is rare-win identifiability, not encoder capacity.

**V2 action set (2026-11-14):** added `exact_sub` (bounded exact DFS over
hotspot series) and `diversify` (large kick + search). Oracle mean recovery
rises to **3,714.2**, labels spread across four actions, but held-out LORO is
always-continue **2,043.1**, k-NN **2,104.7**, exact_sub **2,280.6**,
diversify **2,353.1**, GBDT **2,497.2**. More actions increased the ceiling,
not the learnability. Adding actions alone does not solve identifiability.

**Candidate-level ranking + gate (2026-11-14):** the rule-hotspot candidate is
near-oracle within the candidate set (951 vs 1,016, hit 83%), but its absolute
gain over continue is only **+38.6** (838.3 vs 799.7), and the first candidate
averages 0. The gate learns to never repair. The bottleneck is the action's
absolute value, not the ranker. This is the strongest evidence yet that the
current repair actions cannot beat `continue` enough to make a learned
controller useful.

**L2 safe runtime controller (2026-11-14):** implemented in C# and documented
in [RUNTIME-CONTROLLER-V1.md](RUNTIME-CONTROLLER-V1.md). It clones the current
best complete state, measures an action plus recovery, and adopts only an
exact-verified complete improvement. Fixed late-checkpoint policies are
**neutral**. A trajectory gate — **targeted LNS only when the last 12
operations produced zero reward** — was positive offline (+120.5 per checkpoint
over continue) and in an 8-run pilot, but the **40-run confirmation was
neutral**: 168,542 vs 168,996 mean (−0.3%, bootstrap CI −3.5k to +2.6k,
p≈0.61). The runtime gain did not survive. The bottleneck is the action's
absolute value and its redundancy with the base ILS. The next move is a
stronger action generator (L3), not a bigger policy model. The configuration
portfolio remains the strongest validated lever (+11.4% over `series-default`).

**L3 candidate generator (2026-11-14):** implemented in C# and documented in
[L3-ACTION-GENERATOR.md](L3-ACTION-GENERATOR.md). Added `rule_family` and
`multi_hotspot` candidates, exact DFS over rule-family clusters, and a
wall-clock candidate checkpoint (`CandidateMinIntervalMs`) that avoids the ILS
stagnation-reset trap. Full 20-state production result: `continue` **1,082.5**,
best candidate oracle **1,243.0**, **oracle delta only +160.5**, 45% positive
states; the best fixed exact candidate is negative. The L3 gate failed. The
large-neighbourhood targeted repairs return the source unchanged; exact DFS is
too weak on 20+ series. The next step is a stronger repair primitive
(CP-SAT/ejection chains/room-aware), not a ranker. Do not train Jev on this
data.

**L3 ejection-chain step 1 (2026-11-14):** implemented and benchmarked the
single new primitive. Production: fixed first ejection **+359.5**, oracle
**+477.0** over `continue` (20 states). ITC `tg-spr18`: fixed **+20.7**,
neutral (12 states). The primitive is frozen; no 1b/1c. The `itc4` config
action remains the strong AcaTime lever (+11.4%). Step 2 is the shared
action/state/constraint schema. See
[GENERIC-META-ROADMAP.md](GENERIC-META-ROADMAP.md).

**Step 4a — structured Jev ranker (2026-11-15):** trained on 200 shared-schema
states / 1,400 actions / 95 features. Grouped 5-fold CV: HGB **−110.6**, Jev
value **−112.0**, listwise **−143.0**, always-continue **0.0**, oracle
**+1,278.3**. The best post-hoc threshold was **+26.6** with 89% continue —
effectively `continue`. Leave-one-domain-out was negative. Three variants were
the budget; no fourth. JEPA 4b is blocked by missing post-state transitions.
Step 5 was not run because the offline gate failed. The configuration
portfolio remains the deployable success (`itc4` +11.4%).

**Config-level oracle gate (2026-11-15):** before training a config selector,
measured 5 configs × 5 instances × 5 paired seeds at 60 s (125/125 valid). The
equal-weight oracle over `itc4` is only **+0.37%**; production **+1.86%**
(paired 95% CI includes zero), ITC **+0.00%**, and the leave-one-instance-out
selector is **−0.03%**. Gate: **stop**; no selector trained. Keep `itc4`;
further config work needs a stronger library with a significant oracle above
3%. See [CONFIG-ORACLE-RESULTS.md](CONFIG-ORACLE-RESULTS.md).

**Runtime strategy-portfolio gate (2026-11-15):** 25 runs × 8 checkpoints × 6
existing strategies, 198 states. Cross-domain LORO meta-gap over the best
fixed/domain rule is **+0.30 pp** (95% CI +0.07 to +0.57); production is
**+1.41 pp** (all five folds positive), ITC ~0. A shallow HGB policy did not
capture it (all-instance −0.06 pp; production −0.11 pp). Gate: **cross-domain
stop**. The production signal is the first real state-dependent runtime
meta-gap, but the current representation cannot capture it. See
[PORTFOLIO-GATE-RESULTS.md](PORTFOLIO-GATE-RESULTS.md).

**Learning-curve check (2026-11-16):** training the same policy on 1→4
production runs gives held-out deltas **+0.00, +0.04, +0.09, −0.11 pp** (slope
**−0.028 pp/run**). More identical runs are **not** justified. The bottleneck
is the state/action representation; the next lever is richer causal features
or stronger/lower-variance actions, not another 50 runs.

**ITC room action (2026-11-16):** a roomsearch/roomrepair post-pass does not
produce a valid solution. The 10 s totals looked low, but `score.py` reports
**1,950–4,941 room collisions** on the lums instances; 300 s roomrepair +
30 s roomsearch still leaves 992. The time-only GA schedule is room-infeasible;
ITC needs a room-aware **time** search. See
[ITC-ROOM-ACTION-PILOT.md](ITC-ROOM-ACTION-PILOT.md).

### Phase 4 — multi-task / domain foundation model

Goal: one encoder, several decision heads, transfer across institutions.

Tasks: construction ordering, destroy/repair, perturbation, acceptance,
portfolio selection, rule prioritisation.

Gate: frozen/lightly fine-tuned encoder beats a from-scratch encoder on a
held-out faculty/rule set (sample efficiency or final score).

## 6. Data strategy

Every transition is:

```text
(instance, constraints, state_t, action, state_{t+1}, score_delta, outcome)
```

Sources:

1. **C# counterfactual forks** — production faculty + ITC; typed operator
   actions, exact solver outcomes.
2. **Python LNS** — random/group ruin, targeted eviction; dense transitions
   with real headroom.
3. **Synthetic perturbations** — masked assignments, random feasible moves,
   corrupted schedules; for self-supervised pretraining only.
4. **ITC2019 public instances** — standardised, externally scorable.

Splits: by run/instance, never by row. Train on some institutions, test on a
held-out institution/rule set. Public ITC instances are likely in LLM
pretraining data; use private faculty data for leakage-sensitive claims.

## 7. Evaluation protocol

- Fixed wall-clock, not fixed iterations.
- 10–15 seeds; paired comparisons; median/mean/IQR.
- Official ITC scorer as the only referee for ITC claims.
- Baselines: random, hotspot, UCB, hand-tuned, supervised transformer,
  Jev-style, JEPA, Jev-JEPA, and “same wall-clock on more moves”.
- Ablations: state features, model size, pretraining objective, planning
  horizon, call frequency, transfer.
- Cost accounting: inference latency, tokens/$ (if API), offline training cost.

## 8. Paper plan

**Paper 1 (now):** “Amortising Large Neighborhood Search with a Latent Schedule
World Model” — JEPA + value head for destroy-set ranking. Target: PATAT,
GECCO, CPAIOR, Journal of Scheduling.

**Paper 2:** “Jev-JEPA for University Course Timetabling” — semantic prior +
latent planning across multiple decision types. Target: ICAPS, IJCAI/AAAI
application track, PATAT.

**Paper 3:** “A Domain-Specific Schedule Foundation Model” — multi-task
pretraining + cross-institution transfer. Target: ML venue (NeurIPS/ICML) or
OR journal, depending on the strength of the transfer result.

The “first to combine Jev and JEPA” claim is not the contribution. The
contribution is the controlled evidence + released artefacts.

## 9. Compute plan

- **M1 Pro 16 GB:** verified 2026-11-13 with torch 2.15 / MPS. Tiny JEPA
  prototype ≈5.2k tokens/s; tiny GPT-2+LoRA ≈4.1k tokens/s. Use 322M–0.8B fp16
  LoRA, 1–10M JEPA prototypes, data processing, evaluation.
  - MPS SDPA does not support dropout in this PyTorch version: set
    `dropout=0.0` in the transformer encoder for the first runs.
  - Standard bitsandbytes 4-bit QLoRA is CUDA-first; use fp16/bf16 LoRA or MLX
    if quantization is needed.
- **Cloud GPU (4090/A100):** full JEPA pretraining, 7B+ models, large sweeps,
  final paper runs.
- The Mac is for Phase 0–2 prototypes; the final paper needs cloud compute for
  seeds/ablations.

## 10. Risks and kill criteria

| Risk | Mitigation / kill criterion |
|---|---|
| No oracle headroom on the target action space | Phase-0 gate; pivot to repair/neighbourhood design |
| Jev-style model only imitates UCB | Counterfactual data; group by run; held-out evaluation |
| JEPA only predicts the mean / collapses | Anti-collapse, value head, uncertainty, short horizon |
| Supervised GNN matches JEPA | If no transfer/sample-efficiency gain, drop JEPA; publish the simpler model |
| Learned planner exploits model errors | Short horizon, ensembles/uncertainty, exact validation |
| Proprietary Jev unavailable to reviewers | Distill into an open model; release state cards/cached decisions |
| Data too small / one institution | ITC + synthetic + production; report transfer honestly |
| Scooped by a fast-moving LLM paper | Publish the empirical result early; moat is data + certified evaluation |

## 11. Related JEPA ideas worth borrowing

**JEPA-Anything** (Gen-Verse, arXiv:2609.20800, Sep 2026) introduces
**Orthogonal Predictive Factorization (OPF)**: the latent state is decomposed
into `K` complementary factors of width `r` (`d = K × r`), each factor is
predicted by a dedicated pathway, and the factors are recombined for readout /
rollout. The core library also provides projector-orthogonality, coordinate-wise
factor-activity, statistical decorrelation, and capacity-matched
standard-vs-multi-head JEPA baselines.

Note: arXiv:2608.20065 ("Orthogonal JEPA") is the earlier version of the same
idea; it was withdrawn and superseded by 2609.20800, so cite the newer paper.

What is useful for us:

- **Factorized JEPA target** instead of one pooled vector. Our current JEPA
  auxiliary loss is weak; K factors with dedicated predictors are a principled
  alternative.
- **Orthogonality + activity + decorrelation regularizers** are better
  anti-collapse tools than our single variance hinge.
- **Capacity-matched baselines**: compare standard JEPA and factorized JEPA at
  equal predictor parameters/FLOPs, and report full-model parameter counts.
- **Task-design discipline**: explicit context/target views, instance identity
  keys, leakage checks, neutral factor names until evidence supports semantics.

What is *not* directly useful:

- There are no pretrained weights or timetable/CO domain adapters; the repo is
  a core library + synthetic structural example, not a model we can fine-tune.
- The seven reported domains do not include combinatorial optimization or
  timetabling; our application remains novel.
- OPF will not fix the current bottleneck (sparse counterfactual action data,
  action proposal). It is an architectural ablation to run **after** the data
  and action representation improve.

Planned experiment: add an `--opf-factors K` mode to `train_jepa.py`
(`K=4`, `r=d/4`, orthogonality + activity losses), compare against monolithic
JEPA and supervised at matched capacity, and report factor diagnostics. Keep it
as a controlled ablation, not a dependency.

## 12. What we do next

Done in v0.1:

1. `schedule_schema.py` — shared state/action/outcome schema.
2. `collect_lns.py` — instrumented Python LNS transition collector.
3. `lns_report.py` — quality/oracle-gap report; the `tg-spr18` LNS dataset has
   sparse but real improving mass (0.4%), a clear group-vs-random exploration
   trade-off, and a multi-action oracle gap of ~331 cost units.

Next:

4. Counterfactual ruin forks in `collect_lns.py` (same state, several alternative
   ruin sets) for unbiased Jev-style labels.
5. Room-aware LNS objective (or roomfeedback inside the loop) before room-heavy
   claims.
6. Run the C# production-faculty collection for the Jev-style dataset.
7. Build the MPS smoke-training scripts; only then start Phase 1/2 training.
