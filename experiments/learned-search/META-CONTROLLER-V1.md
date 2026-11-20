# Jev-JEPA meta-controller — v1 definition

Status: v1 design, 2026-11-13
Branch: `learned-decision-models`

> **North-star goal:** [JEV-JEPA-GOAL.md](JEV-JEPA-GOAL.md) — a runtime
> move-level Jev-JEPA policy with the solver as deterministic executor. This
> document covers the lower rungs: strategic meta-controller, candidate
> ranking, and the configuration portfolio.
>
> **L2 runtime controller:** [RUNTIME-CONTROLLER-V1.md](RUNTIME-CONTROLLER-V1.md)
> — safe clone-test-adopt layer on top of `itc4`. Fixed and trajectory-gated
> policies are neutral; the 40-run LNS gate confirmation was −0.3% (CI includes
> zero). The next move is a stronger action generator, not a bigger policy.

> **Implementation status (2026-11-13):** the C# action-level collector and
> the first offline baseline are implemented.
>
> - `AcaTime.Algorithm.Genetic/Diagnostics/StrategicActionRunner.cs` — action
>   schema, parser, state-card/outcome/transition DTOs.
> - `GeneticScheduleAlgorithmUnit` — `StrategicActionsEnabled` hook, complete-
>   state source selection, action execution, `action-decisions-*.jsonl` and
>   `action-transitions-*.jsonl` output.
> - `AlgorithmParams` — `StrategicAction*` parameters (off by default).
> - `experiments/learned-search/baseline_actions.py` — oracle headroom,
>   per-action table, majority/always-X/random, GBDT regressor/classifier.
>
> First production smoke (real faculty 2025-26, 3 states, 800 ms/action,
> `IgnoreClassrooms=true`): `switch_portfolio` gained **+1,700** on one state;
> `continue` and `repair`/`perturb` were mostly zero; one repair attempt lost
> 4,120. The complete-state filter was added after the first smoke forked an
> incomplete pool member (21 unassigned slots) and produced all-zero labels.
>
> Second production run with the ITC portfolio as the main search (6 states,
> 1,000 ms/action): `switch_portfolio` → series gained **+10,720**,
> `perturb` gained **+6,160 / +6,400**, while the main search only moved
> +590. Oracle-positive states: 4/6. This is the first strong evidence that
> the strategic layer has real headroom; it is not yet enough data for a
> model.
>
> After two more ITC-portfolio runs (26 states, 3 runs), an initial LORO looked
> near-perfect — but that was an evaluation leak: `choose_actions` tie-broke
> equal predictions on `gain_mean`, an outcome column. With the leak fixed,
> the GBDT does **not** beat the best fixed action. Corrected 7-run LORO:
> always-perturb mean regret **480.9**, k-NN k=10 **410.3**, GBDT **769.8**.
> Corrected cheap-eval 4-run LORO: k-NN k=15 **675.6**, always-perturb
> **732.7**, GBDT **931.5**. A 10-run cheap-eval set looked mildly positive
> for k-NN k=20 (**635.0** vs always-perturb **669.5**), but the combined
> 18-run check reverses it: always-perturb **559.0**, k-NN k=10 **603.6**,
> GBDT **807.1**. The honest status is **negative/neutral overall**: the
> action space has headroom, but no current state-card model robustly beats
> always-perturb. Scale data and improve the state representation (JEPA
> latent/rule cells) before training Jev.
>
> **Strategic JEPA metric (first run):** a set encoder over series/hotspot/
> global tokens, trained with a value + post-state effect loss. On the 10-run
> cheap-eval set, its latent k-NN (k=15) reaches mean LORO regret **593.6** vs
> always-perturb **669.5** and raw-feature k-NN **647.4** (6 wins, 2 ties,
> 2 losses). On the rule-aware 6-run set it loses to always-continue
> (**702.1** vs **567.6**). Value-only ablation is **608.7**, identical on
> 9/10 folds; token ablations: full **593.6**, global-only **675.8**,
> series-only **844.7**. The **multi-view set encoder** is the active
> ingredient, not yet the JEPA effect objective. This is a positive pilot for
> the latent **metric**.
>
> **20-run scale-up (decisive):** the 10-run gain did not survive. Raw k-NN
> k=15 **608.8**, JEPA latent k=20 **643.7**, always-continue **706.9**; both
> models win only 8/20 folds, and the median is slightly worse than continue
> (raw −26.3, JEPA −20.0). The JEPA latent is not better than raw features
> (raw mean −34.9; JEPA−raw median 0). The 10-run pilot was outlier-driven.
> **Structured changed-token JEPA** (step 2) is also negative: latent k=15
> **675.9**, value policy **670.7**, raw k-NN **608.8**, always-continue
> **706.9**. Final: no JEPA-specific or robust gain on the 20-run set.
>
> **Portfolio-switch-only** is also negative. Stay vs switch has 15.8% switch
> rate and mean switch delta **−462.3**; always-stay is best (0.0), best
> high-precision learned threshold **−2.9**. The switch wins are real but too
> rare/high-variance for the state card to identify. The safe policy is stay
> unless a stronger trigger/action is found.
>
> **Targeted LNS + long-horizon recovery:** `targeted_lns` destroys the top
> rule/hotspot series and repairs them; `StrategicActionRecoveryMs` labels the
> delayed effect. 6-run pilot: `targeted_lns` mean recovery **1,226.9** (max
> **13,720**, action time 511 ms), `perturb` 1,168.3, `continue` 806.7.
> k-NN k=10 reached mean LORO regret **993.6** vs best fixed `targeted_lns`
> **1,152.8** (wins 4/6). **12-run scale-up:** k-NN (dynamic features)
> **1,226.8** vs always-continue **1,468.2**, but wins only **3/12**, median
> −25.8; GBDT 1,684.0; LinUCB bandit 1,129.2 chosen vs 1,491.2 continue.
> The delayed headroom is real; identifying *when* to take it is still the
> bottleneck. Next hypothesis: hotspot-series flexibility state.
>
> **V2 action set:** added `exact_sub` (bounded exact DFS over hotspot
> series) and `diversify` (large kick + search). Oracle mean recovery rises to
> **3,714.2**, labels spread across all four actions, but held-out LORO is
> always-continue **2,043.1**, k-NN **2,104.7**, exact_sub **2,280.6**,
> diversify **2,353.1**, GBDT **2,497.2**. More actions increased the ceiling,
> not the learnability. Adding actions alone does not solve identifiability.
>
> **Candidate-level ranking + gate:** the rule-hotspot candidate is near-oracle
> within the candidate set (chosen 951 vs oracle 1,016, hit 83%), but its
> absolute gain over continue is only **+38.6** (838.3 vs 799.7), and the first
> candidate averages 0. The gate learns to never repair. The bottleneck is the
> action's absolute value, not the ranker.

This is the concrete next experiment after the component tests. It defines the
**strategic action space**, the **state card**, the **outcome schema**, the
**data-collection protocol**, and the **Jev/JEPA roles**.

## 1. Why strategic actions

Our negative/neutral results came from asking the model to choose **micro-moves**
or **cheap operators**:

- cheap ruin/operator ranking: no signal, random is strong;
- production operator labels: 67% `none`, state card at chance;
- the 1,920 horizon plateau: the repair/re-descent does the work.

The duo should choose **where to spend the next block of search budget**:

| Level | Example | Who decides |
|---|---|---|
| Micro | move series 9912 to Tuesday slot 3 | exact/local search |
| Operator | run chain-relocate once | UCB / hand-tuned cycle |
| **Strategic** | spend 2 s on destroy-repair | **Jev** |
| **Strategic** | run CP-SAT on this blocked neighbourhood | **Jev** |
| **Strategic** | perturb + re-descend, accepting a loss | **Jev** |
| **Strategic** | switch portfolio / restart lineage / stop | **Jev** |

## 2. V1 action set

Production evidence (2026-11-13) says start with **four** actions:

`continue`, `perturb`, `switch_portfolio`, `stop`.

`repair` is implemented but never positive in the production dataset (26/26
states in the ITC-portfolio set). Keep it in the schema for comparison, but do
not include it in the default production set. `switch_portfolio` is only valid
for series-encoded production instances; on ITC-encoded instances the series
portfolio leaves slots unassigned, so use `continue`/`perturb` there.

| Action | What the solver does | Budget | Existing hook |
|---|---|---|---|
| `continue` | normal local-search cycle for K iterations | 1–2 s | `SeriesOperations` cycle / `GeneticAlgorithm` |
| `targeted_lns` | destroy the top rule/hotspot series, repair them, then re-descend | 1–2 s | `TryTargetedDestroyRepair` |
| `exact_sub` | bounded exact DFS over a small hotspot series set | 1–2 s | `TryExactSubNeighbourhood` |
| `diversify` | large kick + local search (strong basin escape) | 1–2 s | `Kick` + `RunContinueAction` |
| `perturb` | kick + bounded loss + re-descend | 1–2 s | `TryChainPerturb`, `TryPerturb`, `Kick` |
| `switch_portfolio` | series ↔ ITC portfolio (production only) | 1–2 s | `ChooseOperation` override |
| `stop` | return best, stop search | 0 | `Run` exit |
| `repair` | random destroy-repair (deprecated: never positive) | 1–2 s | `PopulationDestroyRepair`, `TryDestroyRepair` |

Production-specific (add in v1.1 because the evidence is strong):

| Action | What it does | Budget | Evidence |
|---|---|---|---|
| `switch_portfolio` | series ops vs ITC ops 9/10/11 vs UCB | immediate | series-only +20 vs adaptive +1,870/+7,680 |

ITC-specific:

| Action | What it does | Budget | Evidence |
|---|---|---|---|
| `room_repair` | roomsearch/roomopt/GroupRoomSolver | 5–30 s | room-heavy lums/tg-spr18 |
| `cp_sat` | exact reinsert of K blocked classes/series | 5–30 s | next exact sub-neighbourhood |

Action parameters:

```json
{
  "type": "repair",
  "budget_ms": 2000,
  "iterations": 0,
  "series_count": 4,
  "max_loss": 6000,
  "portfolio": "series",
  "params": {}
}
```

## 3. State card

Compact JSON, one per decision:

```json
{
  "schema_version": "0.2",
  "run_id": "faculty13-s42",
  "instance_id": "faculty13-2025-26",
  "iteration": 420,
  "score": 160120,
  "best_score": 160120,
  "stagnation": 40,
  "elapsed_ms": 38000,
  "remaining_ms": 22000,
  "population": [
    {"index": 0, "score": 160120, "lineage": 0},
    {"index": 1, "score": 158300, "lineage": 1}
  ],
  "portfolio": "adaptive",
  "last_action": {"type": "continue", "gain": 0, "time_ms": 1200},
  "top_cells": [
    {"rule": 108, "owner": "group:214", "date": "2025-10-07",
     "pair": 3, "value": 640, "baseline": 120, "delta": 520}
  ],
  "hotspots": [
    {"series": 9912, "heat": 480, "domain_size": 14,
     "conflict_degree": 23, "current": "Mon-3"}
  ],
  "recent_ops": [
    {"op": 9, "reward": 40, "ms": 305, "accepted": true}
  ],
  "actions": [
    {"type": "continue", "budget_ms": 1500},
    {"type": "repair", "budget_ms": 2500},
    {"type": "perturb", "budget_ms": 2500},
    {"type": "stop"}
  ],
  "question": "Which strategic action should be executed next?"
}
```

The state card is for **Jev**. The full token/graph state is for **JEPA**.

## 4. Outcome schema

One row per `(state, action, repeat)`:

```json
{
  "schema_version": "0.2",
  "run_id": "faculty13-s42",
  "instance_id": "faculty13-2025-26",
  "iteration": 420,
  "action": {"type": "repair", "budget_ms": 2500, "series_count": 4},
  "score_before": 160120,
  "score_after": 161340,
  "best_before": 160120,
  "best_after": 161340,
  "gain": 1220,
  "best_gain": 1220,
  "gain_per_second": 488.0,
  "time_ms": 2500,
  "iterations": 0,
  "accepted": true,
  "recovered": true,
  "hard_violations": 0,
  "changed_count": 37,
  "repeat": 0,
  "seed": 1417,
  "label_source": "counterfactual"
}
```

For `stop`: `gain = 0`, `time_ms = 0`, `accepted = true`.

## 5. Data-collection protocol

At a stagnation state (`stagnation >= min_stagnation`, every N iterations):

1. Snapshot the solver state (the existing `SnapshotWriter` format).
2. Fork the state K times (K = number of actions).
3. Run one action per fork for a **fixed wall-clock budget** (not a fixed op
   count), with a fixed RNG seed per fork.
4. Record `(state card, action, outcome)`.
5. Repeat stochastic actions 2–3 times; average gain, keep the distribution.
6. Label the best action by **gain per second** (or by gain at equal budget).
7. Cap states/time; write `action-decisions-*.jsonl`,
   `action-transitions-*.jsonl`, and the static `instance-*.json`.

This is the existing C# counterfactual harness, but **action-level** instead of
per-operator. The current `CounterfactualOps` can be reused for `repair`/
`perturb` sub-actions; a new `StrategicActionRunner` is needed for budgets.

## 6. Model roles

### Jev

Input: state card + action list.
Output: probability/expected gain per action.
Training: counterfactual action outcomes; typed questions:
`action` (choice), `accept_loss` (probability), `stop` (probability).
Baselines: majority, always-continue, always-repair, always-perturb, UCB.

### JEPA

Input: full schedule state + action embedding.
Output: latent post-action state / value.
Training: action transitions; structured changed-token target is the current
best variant (`--jepa-target changed`).
Use: rank expensive actions, predict recovery, short-horizon planning.

### Planner

Combine Jev prior and JEPA value:

```text
score(action) = log p_Jev(action | state) + λ * predicted_value(action, state)
```

Pick the best, execute, observe, replan. Start with top-1; later add top-k/CEM.

### Solver

Exact execution, hard constraints, official score. Never replaced.

## 7. Baselines and metrics

Offline:

- top-1 action accuracy vs counterfactual oracle;
- regret = oracle gain − chosen gain;
- gain per second;
- calibration (Brier/ECE) for Jev.

Online:

- fixed wall-clock score vs:
  - always-continue;
  - always-repair;
  - always-perturb;
  - UCB;
  - random action;
  - hand-tuned production config;
- 10–15 seeds, paired comparisons, median/mean/IQR;
- official ITC scorer for ITC; production run evidence for faculty.

## 8. Implementation

C# (implemented):

- `AcaTime.Algorithm.Genetic/Diagnostics/StrategicActionRunner.cs`
  - action schema + parser (`continue`, `repair`, `perturb`,
    `switch_portfolio`, `stop`);
  - state-card, outcome and transition DTOs.
- `GeneticScheduleAlgorithmUnit`
  - `StrategicActionsEnabled` hook after the stagnation update;
  - complete-state source selection (never fork a partial candidate);
  - action execution on a clone with a fixed wall-clock budget;
  - `continue` filters to complete candidates only;
  - writes `action-decisions-*.jsonl` and `action-transitions-*.jsonl`.
- `HotspotInfo` now carries `rule_id`, `rule_name`, `rule_value`,
  `rule_baseline`, `rule_delta`, `unit`, and the affected series' flexibility
  (`series_domain_mean/min`, `series_heat_mean`, `series_low_days_count`).
  Use `CheapEvaluation=true` for production data collection; the rule-level
  signal is materially richer than the structural fallback.
- `StrategicActionRepeats` should be 2–3. Single-repeat labels are too noisy:
  the same action often swings between 0 and +10,000.
- `StrategicActionRecoveryMs > 0` adds a **long-horizon label**: after the
  action, the solver runs normal search for that many milliseconds and records
  `recovery_gain` / `recovery_best_gain`. Use this to measure delayed escapes
  (perturb/targeted LNS can lose now and pay off later).
- The state card carries `last_action` (type/gain/time/accepted) from the
  previous strategic decision.
- `AlgorithmParams`:
  - `StrategicActionsEnabled`
  - `StrategicActionSet` (e.g. `continue,repair,perturb,switch_portfolio,stop`)
  - `StrategicActionBudgetMs`
  - `StrategicActionRepeats`
  - `StrategicActionMaxStates`
  - `StrategicActionEveryNIterations`
  - `StrategicActionMinStagnation`
  - `StrategicActionMaxMilliseconds`
  - `StrategicActionSource` (`best`/`worst`/`random`/`all`)

Python (implemented):

- `baseline_actions.py` — oracle headroom, per-action table,
  majority/always-X/random, grouped GBDT regressor/classifier.
- `baseline_actions.py` — oracle headroom, per-action table,
  majority/always-X/random, grouped GBDT regressor/classifier (implemented).
- `knn_actions.py` — k-NN/shrinkage/risk-aware value baselines (implemented).
- `portfolio_switch.py` — binary stay-vs-switch decision layer (implemented;
  negative on the 20-run production set).
- `train_jev.py` — local multi-task Jev-style model (implemented; **not
  trained for a result** because the gate is negative).
- `train_duo.py` — Jev prior + JEPA value, offline evaluation (next).
- `eval_duo.py` — online A/B vs baselines (later).

### Run the production collector

```bash
dotnet run --project itc2019-benchmark/runner -c Release -- \
  benchmark-results/cheapeval-bench-20260830/api-scheduledata.json \
  experiments/learned-search/data/production-strategic-rules-s1 genetic \
  MaxIterations=1 TimeoutInSeconds=240 ResultsCount=1 InitialPopulationSize=1 \
  GeneticIterations=400 Adapter=itc ExtraItcOperators=3 IgnoreClassrooms=true \
  CheapEvaluation=true SnapshotEnabled=true StrategicActionsEnabled=true \
  SnapshotDirectory="$PWD/experiments/learned-search/data/production-strategic-rules-s1" \
  SnapshotRunId=production-strategic-rules-s1 \
  StrategicActionSet=continue,perturb,switch_portfolio,stop \
  StrategicActionBudgetMs=1500 StrategicActionRepeats=2 \
  StrategicActionMaxStates=6 StrategicActionEveryNIterations=5 \
  StrategicActionMinStagnation=2 StrategicActionMaxMilliseconds=90000 \
  RandomSeed=71
```

### Analyse

```bash
experiments/learned-search/.venv/bin/python \
  experiments/learned-search/baseline_actions.py \
  --data-dir experiments/learned-search/data \
  --decisions-pattern 'production-strategic-rules-s*/action-decisions-*.jsonl' \
  --relative-only --drop-actions repair \
  --out experiments/learned-search/data/action-baseline.json

experiments/learned-search/.venv/bin/python \
  experiments/learned-search/knn_actions.py \
  --data-dir experiments/learned-search/data \
  --decisions-pattern 'production-strategic-rules-s*/action-decisions-*.jsonl' \
  --relative-only --drop-actions repair \
  --k 10,15,20 --out experiments/learned-search/data/knn-rules.json
```

## 9. Timeline and gates

Assumes the current paper deadlines are separate.

| When | Work | Gate |
|---|---|---|
| Week 1–2 | action schema, C# `StrategicActionRunner`, data collection on production + tg-spr18 | data has signal; simple baseline beats majority |
| Week 3–4 | GBDT/bandit baseline on action data; feature fixes | baseline beats always-continue/always-repair |
| Week 5–8 | Jev-style model (open-weight/local) | beats baseline offline |
| Week 9–12 | Jev-JEPA duo v1 online | beats best single component at equal wall-clock |
| Month 4–5 | multi-task/transfer or negative-result write-up | paper-grade evidence |
| 2027 | domain-specific schedule foundation model | data/compute |

Status 2026-11-13: data collection and the offline baseline are done, but the
gate is **negative/neutral**. The action space has headroom; the state-card
models do not beat the best simple default. Do not start the Week 5–8 Jev
training yet. The next experiment is the state representation (JEPA latent
over rule cells/conflicts, or a portfolio-switch decision), then re-run the
same leave-one-run-out gate.

If the Week 1–2 data has no signal, fix the state card/action labels before
training Jev. If the duo fails online, write the negative/analysis paper.

## 10. What not to do

- Do not train Jev on 55 production states.
- Do not rank cheap random/group ruins per iteration.
- Do not generate ruins from top-k class scores (proxy 20,128, 0 improvements).
- Do not replace exact constraints/evaluation.
- Do not add handcrafted relation features without an ablation.
- Do not use `switch_portfolio` on an ITC-encoded instance: the series
  portfolio expects series semantics and can leave 100+ slots unassigned. The
  ITC-specific strategic actions are `continue` (ITC ops), `perturb`, and later
  `room_repair`/`cp_sat`.
- Do not let an incomplete candidate win a greedy action step. Series
  operators can mutate a parent in place; `continue` now filters to complete
  states before comparing scores.

## 11. Current status

- JEPA component: tested. Structured changed-token JEPA gives offline top-1
  0.684, regret 199.8, improving 0.114/0.143; online it ties random with ~5×
  fewer iterations.
- Jev: **not tested**. No hosted Jev, no open-weight fine-tune, no local model.
- Jev-JEPA duo: **not built**.
- Production data: 4 runs / 55 decisions; state card at chance for operator and
  recoverability; repair plateau at 1,920.
- Next: build the action-level data pipeline, then a GBDT baseline, then Jev,
  then the duo.
