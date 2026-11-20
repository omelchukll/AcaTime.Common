# Generic meta-method roadmap — steps 1–5

Status: committed plan, updated 2026-11-15
Branch: `learned-decision-models`
Related: [JEV-JEPA-MASTER-PLAN.md](JEV-JEPA-MASTER-PLAN.md),
[JEV-JEPA-GOAL.md](JEV-JEPA-GOAL.md),
[L3-ACTION-GENERATOR.md](L3-ACTION-GENERATOR.md),
[RUNTIME-CONTROLLER-V1.md](RUNTIME-CONTROLLER-V1.md).

## 0. The goal

Build a **generic, constraint-aware meta-controller** that works on both:

- **AcaTime production faculty** (series, teachers, groups, rule hotspots),
- **ITC2019** (classes, rooms, distribution/time/room constraints),

while the exact solver remains the executor and verifier.

The meta-controller should choose:

- config / portfolio,
- neighbourhood / repair strategy,
- runtime action (continue, switch, perturb, stop).

Rules may differ, be added, or be absent. The model must consume **constraint
structure**, not institution-specific rule IDs.

## 1. The anti-loop contract

This is the part that prevents “1, then 1b, then 1c, then 1d…”.

| Rule | Commitment |
|---|---|
| One new action primitive | Implement **one**: ejection-chain repair. No 1b/1c/1d. |
| One benchmark | Measure it on AcaTime + ITC at equal wall-clock, fixed protocol. |
| One go/no-go | Decide after that benchmark. Do not keep tuning the primitive. |
| Forced handoff | If the new primitive is negative, freeze it and go to step 2 with the best available action. |
| Existing strong action | `itc4` config is included in the action registry. Step 1 therefore still has a positive lever on AcaTime even if the new primitive is negative. |
| Step 4 model budget | At most **three** model variants: structured Jev, JEPA value, combined. No infinite architecture search. |
| No action work after step 1 | Do not add another repair primitive until steps 2–4 have been trained and evaluated. |

**Honest promise:** I cannot promise a positive research result. I can promise
that step 1 is time-boxed, measured, and followed by steps 2–4 without an
infinite primitive hunt.

## 2. Step 1 — strongest available action

### Scope

Build a small **action registry** that both domains can expose:

| Action | AcaTime | ITC | Status |
|---|---|---|---|
| `continue` | yes | yes | existing |
| `targeted_lns` | yes | yes | existing |
| `exact_sub` | yes | yes | existing |
| `ejection_chain` | yes | yes | **one new implementation** |
| `config_itc4` | yes | yes | existing config, measured as a macro-action |
| `config_itc3` | yes | yes | existing config |

`config_itc4` is deliberately included. It already beats `series-default` by
**+11.4% mean / +11.1% median** on AcaTime. That guarantees step 1 has a real
positive lever even if ejection-chain does not beat `continue`.

### Deliverables

1. `ejection_chain` implementation in the solver:
   - destroy a target series set,
   - place a series,
   - eject a blocker,
   - reinsert the blocker recursively,
   - bounded loss and depth,
   - exact completeness check.
2. A common action invocation path (no per-domain branching in the model).
3. A benchmark report:
   - AcaTime production, 60 s,
   - ITC `tg-spr18` / `tg-fal17` (choose instances with score spread),
   - paired `continue` and config baselines,
   - at least 20 runs per arm where feasible,
   - exact score, feasibility, wall-clock.

**Status 2026-11-14:** step 1 is **closed**.

Production result (20 states, 2 s action + 2 s recovery):

| Policy | Mean gain | vs continue | W/T/L |
|---|---:|---:|---:|
| `continue` | 1,833.5 | 0.0 | — |
| fixed first `ejection_chain` | 2,193.0 | **+359.5** | 7/3/10 |
| oracle over ejection candidates | 2,310.5 | **+477.0** | — |
| oracle over all candidates | 4,569.0 | +2,735.5 | — |

ITC `tg-spr18` result (12 states, 2 s + 2 s, seed schedule,
`IgnoreClassrooms=true`):

| Policy | Mean gain | vs continue | W/T/L |
|---|---:|---:|---:|
| `continue` | 87.7 | 0.0 | — |
| fixed first `random_eject` | 108.3 | **+20.7** | 5/3/4 |
| oracle over ejection candidates | 133.3 | +45.7 | — |
| oracle over random targeted | 195.7 | +108.0 | — |

The ejection chain is a real but **modest** positive on AcaTime and
**neutral** on ITC. It does not reach the +1,000 fixed-action gate. The `itc4`
config lever remains the strong AcaTime action (+11.4%); the ITC config spread
is small (~+0.2% in the pilot).

**Step-1 decision:** freeze `ejection_chain` after this benchmark. Do **not**
add 1b/1c/1d. Keep it as an optional AcaTime candidate action, keep `itc4` as
the strong config action, and proceed to step 2.

**ITC note:** `tg-spr18` has no rule/structural hotspots under the cheap
evaluator, so the candidate generator falls back to random assigned series
(`random_eject`). This is a data-generation fallback, not a new primitive.

### Gate

- **AcaTime:** `config_itc4` retains at least **+10% mean** over
  `series-default`.
- **ITC:** at least one available action beats the default config by a
  measurable margin.
- **New primitive:** measured; no requirement to win.

If the new primitive is negative, record it and **move on**. Do not implement a
replacement primitive.

### Stop rule

After one implementation + one benchmark, step 1 is closed. The result is
either:

- **go**: ejection-chain or a config action is a usable lever; or
- **no-go**: new primitive negative; use the best available action and proceed.

## 3. Step 2 — shared schema and domain adapters

Define one schema, two adapters.

### Action schema

```json
{
  "type": "ejection_chain",
  "targets": ["series:9912", "series:9940"],
  "params": {"depth": 2, "loss_budget": 3000, "budget_ms": 2000},
  "available": true
}
```

### State schema

- global: normalized score, best, stagnation, elapsed/remaining;
- entities: series/classes, teachers, groups, rooms, time slots;
- constraints: family, scope, hardness, weight, baseline, violation;
- dynamics: recent actions, rewards, accepted/rejected;
- availability mask for actions.

### Reward schema

Normalize per instance:

```text
delta_norm = (post - pre) / max(1, abs(pre))
time_cost = budget_ms / remaining_ms
reward = delta_norm - lambda * time_cost
```

### Gate

- both AcaTime and ITC emit the same action/state/constraint schema;
- one dry-run produces valid rows from each domain;
- unit/schema tests pass.

**Status 2026-11-14: step 2 is closed.** `meta_schema.py` implements the
shared contract, both adapters, and validation. Real-data dry runs:
AcaTime 20 decisions / 0 invalid, ITC 12 decisions / 0 invalid. Schema tests
5/5 pass. See [META-SCHEMA-V1.md](META-SCHEMA-V1.md).

## 4. Step 3 — data collection

Collect **100–500 states per domain** with counterfactual action outcomes and
long-horizon recovery.

### Protocol

- fixed wall-clock per action + recovery;
- paired `continue` at the same total time;
- fixed seeds/repeats;
- exact solver labels;
- leave-one-run-out and leave-one-domain-out splits;
- record availability masks and constraint features.

### Gate

- at least 100 states per domain (200+ total);
- balanced action coverage;
- positive-action rate and oracle headroom reported;
- a fixed action or config action has a meaningful margin before training.

**Status 2026-11-15:** step 3 is **closed** at 100 AcaTime + 100 ITC states,
200/200 schema-valid. AcaTime oracle headroom **+2,466.8** (84% positive);
ITC combined **+89.8** (39%), `tg-spr18` +144.8, `tg-fal17` +34.7. Fixed first
ejection is +134.5 on AcaTime and negative on ITC. Action coverage is 7/state.
Constraint families remain narrow (`time`/teacher for AcaTime,
`structure`/teacher for ITC); that is a documented data limitation.

Next: step 4a — structured Jev ranker on the 200 states. Keep the narrow
constraint-family caveat explicit; add diversity before broad transfer claims.

If the oracle gap is still tiny, **do not train step 4 on that action set**.
Use the best available action and document the limitation.

## 5. Step 4 — Jev + JEPA

Train a constraint-conditioned policy/value model.

### Model budget

At most **three variants**:

1. **Structured Jev** — set/graph encoder + action head + gate.
2. **JEPA value** — latent action-conditioned value/effect model.
3. **Combined** — Jev prior + JEPA value + planner.

No further architecture variants until these three are evaluated.

### Training

- actions: continue, targeted_lns, exact_sub, ejection_chain, config actions;
- losses: listwise ranking + Huber value + gate BCE;
- leave-one-domain-out evaluation;
- baselines: continue, best fixed action, best config, oracle.

### Gate

- offline: chosen action beats `continue` and the best fixed action;
- online: fixed wall-clock A/B beats `itc4` and the best fixed action;
- if offline fails, do not tune the architecture indefinitely; write the
  negative result and proceed to step 5 with the best baseline.

**Status 2026-11-15: step 4a failed.** 200 states, 1,400 actions, 95 features,
grouped 5-fold CV. HGB **−110.6**, Jev value **−112.0**, listwise **−143.0**,
`continue` **0.0**, oracle **+1,278.3**. The best post-hoc threshold reached
**+26.6** with 89% continue — effectively `continue`. Leave-one-domain-out is
negative. Three model variants used; no fourth. JEPA step 4b is blocked by the
lack of full post-state transitions and the failed ranker. Step 5 online A/B is
not run. The configuration portfolio remains the deployable success.

**Status 2026-11-15: config-level oracle gate is closed.** 5 configs × 5
instances × 5 paired seeds at 60 s, 125/125 valid. Equal-weight oracle over
fixed `itc4` is only **+0.37%**; production **+1.86%** (paired 95% CI
[-3.44%, +7.15], includes zero), ITC **+0.00%**. Best fixed config in the
sample is `itc3` (+0.34%), but leave-one-instance-out selector is **−0.03%**.
Gate: **stop**. No config-level selector trained. Keep `itc4` (71-run mean
169,769). See [CONFIG-ORACLE-RESULTS.md](CONFIG-ORACLE-RESULTS.md).

**Status 2026-11-15: runtime strategy-portfolio gate is closed.** 25 main runs
(5 instances × 5 seeds), 8 checkpoints, six strategies, 198 states. Cross-domain
LORO meta-gap over the best fixed/domain rule is **+0.30 pp** (95% CI
+0.07 to +0.57); production is **+1.41 pp** (all five folds positive), ITC is
~0. A shallow HGB policy did not capture it (all-instance −0.06 pp;
production −0.11 pp). Gate: **cross-domain stop**. The production signal is
real but underpowered at 40 states. See
[PORTFOLIO-GATE-RESULTS.md](PORTFOLIO-GATE-RESULTS.md).

## 6. Step 5 — online evaluation on both domains

### AcaTime

- 60 s, paired seeds, 20+ runs per arm;
- `itc4` baseline, best fixed action, meta-controller;
- exact score, feasibility, wall-clock.

### ITC

- official scorer;
- `tg-spr18` / `tg-fal17` (and `lums` only if it has spread);
- same protocol.

### Gate

- meta-controller beats `itc4` on AcaTime, or
- meta-controller beats the best fixed action on ITC, or
- both are neutral and the negative result is documented.

A neutral result is a valid step-5 outcome. The project does not loop.

## 7. What “success” means

### Process success

Every step produces a written artifact and a decision:

```text
step -> attempt -> result -> decision -> next step
```

### Research success

At least one of:

1. a config/action lever with a meaningful margin on AcaTime and ITC;
2. a generic action that beats `continue` on both domains;
3. a Jev/JEPA policy that beats the best fixed policy offline and online;
4. a rigorous negative result that localizes the bottleneck.

The existing `itc4` **+11.4%** production result already satisfies (1) for
AcaTime. Step 1 must preserve or improve it.

## 8. Timeline / work blocks

Not calendar promises — work blocks:

| Step | Blocks | Output |
|---|---:|---|
| 1 | 2–3 | action registry, ejection-chain, benchmark, go/no-go |
| 2 | 1–2 | shared schema + adapters + tests |
| 3 | 2–3 | 100–500 states/domain |
| 4 | 3–5 | three model variants, LODO evaluation |
| 5 | 2–3 | online A/B on AcaTime + ITC |

No step may expand its own scope. If a step fails, the next step still starts.

## 9. Decision log

| Step | Attempt | Result | Decision | Next |
|---|---|---|---|---|
| 1 | ejection-chain + config action | production fixed +359.5, oracle +477; ITC fixed +20.7, neutral; config +11.4% AcaTime | **closed**: no 1b/1c; freeze primitive | 2 |
| 2 | shared schema | AcaTime 20/0 invalid; ITC 12/0 invalid; tests 5/5 | **closed**: schema + adapters validated | 3 |
| 3 | 100–500 states/domain | 100+100 states; 200/200 valid; AcaTime oracle +2,467 (84%); ITC +90 (39%); action coverage 7/state | **closed**; constraint families narrow; proceed to 4a | 4a |
| 4 | Jev/JEPA three variants | 4a: HGB −110.6, Jev value −112.0, listwise −143.0 vs continue 0; oracle +1,278; LODO negative | **closed negative**; no fourth variant; 4b blocked by no post-state transitions | 5 |
| 5 | online A/B | not run: offline gate failed | **closed**: config portfolio remains the deployable result | done |
| 6 | config-level oracle over `itc4` | 5 configs × 5 instances × 5 seeds, 125/125 valid; equal-weight oracle +0.37%; production +1.86% (CI includes zero), ITC +0.00%; LOO −0.03% | **closed**: gate stop, no selector; keep `itc4` | stop |
| 7 | runtime strategy portfolio | 25 runs × 8 checkpoints × 6 actions, 198 states; cross-domain LORO meta-gap +0.30 pp (CI +0.07 to +0.57); production +1.41 pp, ITC ~0; HGB policy −0.06 pp | **cross-domain stop**; production signal underpowered at 40 states | Stage 2 or stop |
| 8 | ITC room-aware action | roomsearch 10/120 s and roomrepair 60/300 s + roomsearch; lums totals looked low but score.py reports 1,950/4,941 room collisions; 300 s repair still leaves 992 | **B2 not validated**; room post-pass cannot fix room-blind time schedule | room-aware time search or stop |

## 10. Non-negotiables

- Exact solver remains the executor and verifier.
- No per-instance IDs or raw institution-specific rule IDs in the model.
- No new action primitive after step 1 until step 4 is evaluated.
- No infinite model architecture search: three variants maximum.
- Every claim is measured at fixed wall-clock with exact scores.
- The config portfolio is the current validated success; do not lose it while
  pursuing the meta-controller.
