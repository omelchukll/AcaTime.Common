# North star: a runtime move-level Jev-JEPA policy

Status: goal document, updated 2026-11-15
Branch: `learned-decision-models`

> **If the conversation context is compacted, read
> [JEV-JEPA-MASTER-PLAN.md](JEV-JEPA-MASTER-PLAN.md) first.** It captures the
> current status, the two-track plan, the anti-loop rules, and the next step.
> Then read this file for the long-term vision. This file defines the goal, the
> ladder, what has been validated, and what must not be forgotten.
>
> **Execution plan:** [GENERIC-META-ROADMAP.md](GENERIC-META-ROADMAP.md) — the
> bounded steps 1–5 and the anti-loop contract. Use it when deciding what to
> build next.
>
> **Scientific synthesis & next-gen breakthrough roadmap (2026-11-20):**
> **[SCIENTIFIC-FINDINGS-AND-BREAKTHROUGHS.md](SCIENTIFIC-FINDINGS-AND-BREAKTHROUGHS.md)** —
> documents the publishable laws (Oracle-Capture Law, Winner's Curse, Hierarchy Law),
> diagnoses the 4 structural traps, and defines the 4 Breakthrough Implementation Steps:
> 1. **Step 1:** Causal 1-Hop / 2-Hop Conflict-Chain Topology ($D_0, D_1, D_{\ge 2}$ & internal neighborhood unlocking)
> 2. **Step 2:** Post-Perturbation Latent Lookahead Critic (Fast Perturb $\to$ C# JEPA Score $\to$ Single Recovery)
> 3. **Step 3:** In-Solver Multi-Lineage Micro-Probe & JEPA-Guided HGT / Island Allocation
> 4. **Step 4:** Amortized / Incremental C# Changed-Token JEPA for LNS Ruin Proposal

## 1. The goal

Train a **Jev-JEPA policy that operates at runtime at the move/neighbourhood
level**, while the exact solver remains the deterministic executor and
verifier.

The intended division of labour:

| Component | Responsibility |
|---|---|
| **Solver** | Generates legal candidate actions, applies deterministic transitions, checks hard constraints, computes the exact score. Never replaced by a learned component. |
| **Jev** | Typed policy over actions / moves / neighbourhoods: a prior and a proposal distribution. |
| **JEPA** | Latent world model: action-conditioned prediction of the next state / value / risk. |
| **Planner** | Selects top-k actions using Jev + JEPA; may use search, rollouts, or CEM; replans after each verified outcome. |
| **Learner / adapter** | Learns from counterfactual and online verified trajectories; adapts to the current run. |

This is **not** a static configuration selector and **not** an LLM that writes
a timetable token by token. It is a learned control policy with an exact
symbolic executor.

A successful system would:

- propose moves/neighbourhoods the solver can execute,
- predict their delayed effect without exact rollout,
- choose when to explore, accept a loss, or stop,
- transfer across institutions and constraint sets,
- keep feasibility and score exact.

## 2. The ladder — do not skip rungs

The north star is Level 4. Each level needs a different state, action space,
and data scale.

| Level | Jev chooses | Solver does | Data scale | Status |
|---|---|---|---|---|
| **L1. Configuration** | Complete solver config / portfolio / budget | Runs the chosen config exactly | 10s–100s of runs | **Positive**: `itc4` improves production +11.4% mean at 60 s; config-level oracle over `itc4` only +0.37%, so no selector |
| **L2. Regime** | Continue / switch / perturb / stop at runtime | Executes the macro-action, verifies | 100s–1,000s of long-horizon states | **Controller built**: fixed policies neutral; 40-run LNS gate −0.3%; portfolio gate production **+1.41 pp**, ITC ~0, model not captured |
| **L3. Neighbourhood** | Which series/class set or candidate to repair | Generates legal candidates, exact repair | 1,000s–10,000s of candidates | **Step 1 closed**: ejection-chain +359 fixed / +477 oracle on AcaTime, neutral on ITC; config +11.4% remains the strong lever |
| **L4. Move** | Which specific series/date/pair/room change | Validates, applies, scores exactly | 10,000s–1,000,000s of trajectories | **Not started** |
| **L5. Foundation model** | Multi-task policy across institutions | Portfolio of exact solvers | Large multi-institution corpus | Not started |

The north star is **L4**: a move-level runtime policy. L1 is a real success and
a foundation; L2/L3 are de-risking steps; L4 is the destination.

**L1 status (2026-11-15):** the configuration portfolio remains the deployable
success (`itc4` +11.4% mean over `series-default`). The config-level oracle
gate is now measured: 5 configs × 5 instances × 5 paired seeds at 60 s, 125/125
valid. The equal-weight oracle over `itc4` is only **+0.37%**; production is
**+1.86%** (paired 95% CI −3.44% to +7.15%, includes zero) and ITC is
**+0.00%**. Gate: **stop**; no config-level selector was trained. Keep `itc4`;
do not switch to `itc3` on the 5-seed sample. See
[CONFIG-ORACLE-RESULTS.md](CONFIG-ORACLE-RESULTS.md).

**L2 status (2026-11-14):** the safe runtime controller is implemented and
documented in [RUNTIME-CONTROLLER-V1.md](RUNTIME-CONTROLLER-V1.md). It wraps
`itc4`, runs late-checkpoint actions on clones, and adopts only exact-verified
complete improvements. A trajectory gate (“targeted LNS only when the last 12
operations produced zero reward”) was positive offline (+120.5 per checkpoint
over continue) and in an 8-run online pilot, but the **40-run confirmation was
neutral**: 168,542 vs 168,996 mean (−0.3%, CI includes zero, p≈0.61). The
runtime gain did not survive. L2 remains unsolved; do not scale the learned
runtime policy. The validated success is still the `itc4` configuration
(+11.4% over `series-default`).

**L2 portfolio status (2026-11-15):** a six-strategy runtime portfolio
(`continue`, `perturb`, `targeted_lns`, `exact_sub`, `ejection_chain`,
`switch_portfolio`) was measured on 25 runs × 8 checkpoints. The cross-domain
leave-one-run-out meta-gap is **+0.30 pp** (95% CI +0.07 to +0.57), just below
the gate. Production alone has **+1.41 pp** (all five folds positive); ITC has
almost no action headroom. A shallow HGB policy did not capture the production
gap (−0.11 pp vs fixed `perturb`), so 40 production states are not enough. The
cross-domain gate stops; a production-only Stage 2 is the next option. See
[PORTFOLIO-GATE-RESULTS.md](PORTFOLIO-GATE-RESULTS.md).

A learning-curve check on 1→4 production training runs is flat/negative
(+0.00, +0.04, +0.09, −0.11 pp; slope **−0.028 pp/run**). More identical runs
are **not** justified; the next lever is state/action representation, not data
quantity.

The first ITC room-aware action attempt also failed: a 10/120 s roomsearch
post-pass and a 60/300 s roomrepair + roomsearch leave **992–4,941 room
collisions**. The low official totals are invalid. ITC needs a room-aware
**time** search, not a post-pass. See
[ITC-ROOM-ACTION-PILOT.md](ITC-ROOM-ACTION-PILOT.md).

**L3 status (2026-11-14):** step 1 of the bounded roadmap is complete. The
single new primitive, targeted `ejection_chain`, is **+359.5 fixed / +477.0
oracle** on AcaTime production (20 states) and **+20.7 fixed / +45.7 oracle**
on ITC `tg-spr18` (12 states): a real but modest AcaTime positive, neutral on
ITC. It does not reach the +1,000 fixed-action gate. The primitive is frozen;
no 1b/1c. The `itc4` config action remains the strong lever (+11.4% AcaTime).
Step 2 (shared schema) is **closed**: `meta_schema.py` validates AcaTime
(20 decisions) and ITC (12 decisions) with 0 invalid and 5/5 schema tests.
See [META-SCHEMA-V1.md](META-SCHEMA-V1.md). Step 3 is **closed** at 100
AcaTime + 100 ITC states, 200/200 valid. AcaTime oracle headroom **+2,467**
(84% positive), ITC **+90** (39%); fixed ejection is +134.5 on AcaTime and
negative on ITC. Constraint families are narrow (`time`/teacher vs
`structure`/teacher). Step 4a is **closed negative**: three Jev rankers
(HGB −110.6, value −112.0, listwise −143.0) do not beat `continue`; oracle
headroom is +1,278 but not learnable from the current features. No fourth
variant. JEPA 4b is blocked by missing post-state transitions. The config
portfolio remains the deployable success. See
[GENERIC-META-ROADMAP.md](GENERIC-META-ROADMAP.md).

## 3. Why move-level Jev-JEPA is achievable

- **The solver makes it safe.** A bad move is rejected by exact validation; the
  policy can explore without breaking feasibility. Wrong decisions cost trial
  time, not score.
- **Candidate generation makes it tractable.** The solver can generate a legal
  shortlist of moves/neighbourhoods; Jev-JEPA ranks them. Free-form action
  generation is not required.
- **There is precedent.** Neural combinatorial optimization, neural LNS, and
  AlphaZero-style policy + value + search are established research patterns.
- **The architecture is modular.** A graph/token encoder, a typed action head,
  a JEPA predictor, and an exact executor can be developed and evaluated
  independently.
- **Transfer is plausible** if the state is constraint-conditioned and
  instance-agnostic, not tied to one faculty or one encoding.

It is still a research program, not a guaranteed result. The exact solver
guarantees correctness, not that a learned policy will beat the hand-coded
heuristics.

## 4. What L4 needs

### State

- graph/token schedule: series/classes, teachers, groups, rooms, days, pairs;
- constraints and rule families, not raw scripts;
- conflict/eligibility graph;
- search dynamics: stagnation, improvement rate, lineage diversity, recent
  failures, remaining budget;
- legal-action masks.

### Action

- typed moves: move / swap / destroy-repair / reassign room / portfolio switch;
- target entities and parameters;
- candidate generator that includes high-value moves;
- legal masking and exact verification.

### Data

- many instances and constraint profiles, not one faculty;
- 10,000–1,000,000 trajectories;
- counterfactual forks and/or online self-play;
- long-horizon labels (recovery, best score after a horizon), not immediate
  gain;
- normalized rewards that are comparable across instances.

### Training

- imitation from strong solver configurations / CP-SAT / LNS trajectories;
- offline value learning and offline RL;
- online policy improvement with exact verification;
- policy prior (Jev) + world model/value (JEPA) + search/planner;
- leave-one-instance-out evaluation and online adaptation tests.

### Evaluation

- full solver at fixed wall-clock, not offline top-1 alone;
- leave-one-instance-out (unseen faculty/rule set);
- exact official score for ITC; exact production score for AcaTime;
- sample efficiency: how many verified trials to improve;
- adaptation: pretrained prior vs prior + online updates vs from scratch.

### Compute

- Mac M1 Pro / MPS for prototypes (1–10M parameter encoders, small policies);
- cloud GPU for large-scale pretraining, many seeds, and final paper runs.

## 5. What has been validated — and what has not

### Validated

- Exact solver + snapshot/counterfactual harness.
- Strategic action collection with long-horizon recovery labels.
- Candidate-level neighbourhood collection and ranking pipeline.
- Configuration portfolio: `itc4` / `itc3-ils` is a large production win at
  the same 60 s budget.
- Config-level oracle gate: the current five-config portfolio has only +0.37%
  headroom over `itc4` across 5 instances × 5 seeds; no selector is justified.
- Runtime portfolio on production: six existing strategies have a **+1.41 pp**
  leave-one-run-out meta-gap over fixed `perturb`; every held-out run is
  positive. This is the first real state-dependent runtime meta-gap.
- JEPA prototypes: structured changed-token JEPA, strategic set encoder,
  candidate ranker, selective gate, bandit.
- Safe runtime controller execution layer: clone, exact-verify, adopt only a
  complete improvement (`RUNTIME-CONTROLLER-V1.md`).
- Rigorous evaluation: leave-one-run-out, held-out configurations, exact
  scores, repeated runs.

### Not validated

- A statistically robust runtime regime controller; the trajectory-gated LNS
  policy was −0.3% mean over the 40-run confirmation (CI includes zero).
- A neighbourhood ranker whose chosen action beats `continue` by a meaningful
  margin; the current L3 oracle gap is only +160.5.
- A learned runtime policy that captures the production portfolio meta-gap;
  a shallow HGB policy lost to fixed `perturb` out of sample.
- Cross-domain runtime action value: ITC contributed ~0 in the six-strategy
  portfolio gate.
- A move-level policy.
- Cross-institution / cross-constraint transfer.
- Online adaptation with a learned prior.

### Key lessons

1. A policy cannot create an advantage the underlying action does not have.
2. The state must contain the causal variables; static score cards were not
   enough.
3. The horizon must capture delayed effects; immediate-gain labels penalise
   exactly the escape behaviour we want.
4. Simple defaults (`continue`, strong config) are hard to beat; the learned
   controller must be evaluated against the full solver, not a single action.
5. More actions increase the oracle ceiling but also the decision difficulty;
   curate distinct, reliable levers.

## 6. The route to the north star

1. **L1 — make the config portfolio robust.** Confirm official ITC
   score/feasibility, more production repeats, tune the ITC/ILS config.
   **Status:** `itc4` is the deployable production config (+11.4% over plain
   GA). The 5-config oracle over `itc4` is +0.37% (production +1.86%, CI
   includes zero; ITC 0.00%), so the config-level selector gate is **closed**.
   Further L1 work requires a stronger config/action library, not a ranker over
   the current five configs.
2. **L2 — runtime regime controller on top of `itc4`.** Start from the strong
   config; at checkpoints, try one deviation on a clone for a short budget;
   exact-verify; adopt only if better; update online. Target: +1–3% at equal
   wall-clock, or the same score with less time. **Status:** controller built;
   fixed policies neutral/slightly positive, not robust. The six-strategy
   portfolio has a **+1.41 pp production** LORO meta-gap (all folds positive),
   but ITC ~0 and a shallow policy did not capture it from 40 states. Next:
   production-only Stage 2 (100–150 runs) or stop.
3. **L3 — neighbourhood ranking with a stronger action generator.** Use
   CP-SAT/exact LNS candidates; gate the top-k against `continue`; require a
   meaningful absolute advantage before training a policy. **Status:** the
   first candidate set failed (oracle +160.5 over continue); the next step is
   a stronger repair primitive, not a ranker.
4. **L4 — move-level policy.** Graph/token encoder + typed action policy +
   JEPA value/world model + exact executor; imitation/RL; leave-one-instance-out
   transfer.
5. **L5 — multi-task / foundation model.** Cross-institution pretraining and
   adaptation.

## 7. Non-negotiables / what not to do

- Never replace the exact solver's feasibility or score with a learned model.
- Never train a move-level model on ~100 states.
- Do not add architecture before the action, state, and horizon are right.
- Do not optimise offline top-1 alone; the full solver score is the referee.
- Do not use per-instance IDs or hacks; use transferable constraint structure.
- Do not forget the north star when a smaller config-level result looks
  tempting.
- Do not skip L2/L3 to jump to L4; each rung builds the state/action/data
  foundation for the next.

## 8. Current assets / where to resume

C#:

- `AcaTime.Algorithm.Genetic/Diagnostics/SnapshotWriter.cs`
- `AcaTime.Algorithm.Genetic/Diagnostics/StrategicActionRunner.cs`
- `AcaTime.Algorithm.Genetic/Diagnostics/CandidateRunner.cs`
- `AcaTime.Algorithm.Genetic/Services/GeneticScheduleAlgorithmUnit.cs`
- `AcaTime.Algorithm.Genetic/Models/Genetic/Individual.cs`
- `AcaTime.Algorithm.Genetic/Services/CheapEval/CheapEvaluationEngine.cs`

Python:

- `experiments/learned-search/train_strategic_jepa.py`
- `experiments/learned-search/candidate_ranker.py`
- `experiments/learned-search/candidate_gate.py`
- `experiments/learned-search/portfolio_bench.py`
- `experiments/learned-search/portfolio_selector.py`
- `experiments/learned-search/collect_checkpoints.py`
- `experiments/learned-search/runtime_gate.py`
- `experiments/learned-search/collect_l3_candidates.py`
- `experiments/learned-search/l3_candidates.py`
- `experiments/learned-search/l3_gate.py`
- `experiments/learned-search/jev_l3_zero_shot.py`
- `experiments/learned-search/startlux_l3_zero_shot.py`
- `experiments/learned-search/startlux_l3_choice_only.py`
- `experiments/learned-search/meta_schema.py`
- `experiments/learned-search/test_meta_schema.py`
- `experiments/learned-search/analyze_gate_ab.py`
- `experiments/learned-search/baseline_actions.py`
- `experiments/learned-search/knn_actions.py`
- `experiments/learned-search/bandit_actions.py`
- `experiments/learned-search/train_jev.py`
- `experiments/learned-search/jev_prompt.py`

Docs:

- `experiments/learned-search/STRATEGY.md`
- `experiments/learned-search/JEV-JEPA-MASTER-PLAN.md`
- `experiments/learned-search/CONFIG-ORACLE-RESULTS.md`
- `experiments/learned-search/PORTFOLIO-GATE-RESULTS.md`
- `experiments/learned-search/ITC-ROOM-ACTION-PILOT.md`
- `experiments/learned-search/META-CONTROLLER-V1.md`
- `experiments/learned-search/RUNTIME-CONTROLLER-V1.md`
- `experiments/learned-search/L3-ACTION-GENERATOR.md`
- `experiments/learned-search/GENERIC-META-ROADMAP.md`
- `experiments/learned-search/META-SCHEMA-V1.md`
- `experiments/learned-search/TRAIN-JEPA-RESULTS.md`
- `experiments/learned-search/README.md`

Data:

- `experiments/learned-search/data/production-longhorizon-s*`
- `experiments/learned-search/data/candidate-v1-s*`
- `experiments/learned-search/data/candidate-gate-s*`
- `experiments/learned-search/data/portfolio-bench/`
- `experiments/learned-search/data/config-oracle-rows.jsonl`
- `experiments/learned-search/data/config-oracle.json`
- `experiments/learned-search/data/portfolio-v2-gate/`
- `experiments/learned-search/data/portfolio-v2-gate.json`
- `experiments/learned-search/data/portfolio-v2-policy*.json`
- `experiments/learned-search/data/production-v2-s*`
- `experiments/learned-search/data/l3-candidates/`

Build/test:

```bash
dotnet build AcaTime.Algorithm.Genetic/AcaTime.Algorithm.Genetic.csproj -c Release
dotnet test AcaTime.Algorithm.Genetic.Tests/AcaTime.Algorithm.Genetic.Tests.csproj -c Release
```

## 9. One-sentence memory

> **North star: a runtime move-level Jev-JEPA policy, with the solver as the
> deterministic executor/verifier. L1 configuration is positive (`itc4`
> +11.4% over plain GA), but the 5-config oracle over `itc4` is only +0.37%,
> so the config-selector gate is closed. L2 has a real production runtime
> meta-gap (+1.41 pp LORO over fixed `perturb`, all folds positive) but ITC ~0;
> the cross-domain LORO gap is +0.30 pp (gate stop) and a shallow policy did
> not capture it from 40 states. The learning curve is flat (−0.028 pp/run), so
> more identical runs will not help. The first ITC room action failed: room
> post-pass leaves 992–4,941 collisions; ITC needs room-aware time search. L3
> step 1 closed (ejection-chain +359 AcaTime, neutral ITC); step 4a Jev rankers
> are negative. The config portfolio remains the deployable success. Next:
> stop, or change the state/action representation and make ITC time search
> room-aware — not another 50 identical runs.**
