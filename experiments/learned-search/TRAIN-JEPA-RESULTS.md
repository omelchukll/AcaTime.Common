# First JEPA training run — 2026-11-13

Dataset: 5,000 LNS transitions from `tg-spr18`, seed 3, group ruin 0.5.
Split: group by state, 60/40 (2,794 train / 2,206 test, 14 test states).
Model: slot transformer, d=128, 4 layers, 8 heads, 5 epochs, batch 8, MPS.
Loss: weighted Huber on normalized delta + pairwise ranking loss (0.5).
JEPA mode adds a latent post-state prediction (weight 0.1) + variance regularizer.

## Results

| Model | MAE | Spearman | top-1 | mean regret | improving states | improving top-1 |
|---|---:|---:|---:|---:|---:|---:|
| JEPA | 160.15 | 0.402 | 0.500 | 317.7 | 7 | **0.000** |
| Supervised (no JEPA) | 155.30 | 0.390 | 0.500 | 317.7 | 7 | **0.000** |
| Mean predictor | 254.66 | 0.000 | 0.429 | 547.7 | 7 | 0.000 |
| Strategy mean | 226.77 | 0.310 | 0.643 | 290.6 | 7 | 0.286 |
| Linear (strategy + ruin size) | 239.57 | 0.350 | 0.643 | 290.6 | 7 | 0.286 |

“Improving top-1” = on states with at least one action that decreases the cost,
did the model pick that action?

## What worked

- The full MPS training pipeline runs: 5,000 transitions, 676 class tokens,
  5 epochs in ~5–6 minutes.
- The neural models predict the cost delta much better than the mean/strategy
  baselines (MAE ~155–160 vs 227–255).
- The pairwise ranking loss is implemented and reduces the train ranking loss
  across epochs.

## What did not work yet

1. **Point prediction ≠ action ranking.** The neural models have better MAE and
   Spearman, but the simple strategy/linear baselines pick the best action more
   often (top-1 0.643 vs 0.500) and have lower regret.
2. **Improving actions are not identified.** On the 7 test states with a
   cost-improving action, both neural models have `improving_top1 = 0.0`;
   strategy/linear get 2/7. The model seems to learn the state-level average
   cost, not the action-specific advantage.
3. **JEPA does not help yet.** Under the same protocol, supervised is slightly
   better on MAE (155.3 vs 160.2); JEPA is slightly better on Spearman
   (0.402 vs 0.390), but ranking is identical. The auxiliary latent loss is not
   paying off on this dataset.
4. **The test set is small.** 14 states and 7 improving states make the ranking
   metrics noisy. This is a signal, not a final verdict.

## Why it likely fails

- **On-policy data is action-sparse.** The LNS chooses one ruin per iteration;
  a state is revisited only when the search stays in the same basin. The model
  sees ~143 actions per state at best, but most are no-ops. It lacks
  counterfactual coverage of *alternative* ruins from the same state.
- **The state features are aggregate.** Per-class candidate features and
  relation counts do not expose the actual conflict graph. The model cannot
  easily see that a specific ruin frees a specific blocked class.
- **The action encoder evaluates a given ruin set; it does not propose one.**
  A set encoder can learn “is this set good?” but rare good sets are hard to
  distinguish without candidate-level scoring.
- **The simple strategy baseline exploits a coarse correlation** (group vs
  random), which is easier than learning the rare state-specific action.

## Next experiments (ordered)

1. **Counterfactual dataset.** Run `collect_lns.py` with
   `--counterfactual-k 8 --counterfactual-every 10` across several seeds and
   instances. This gives multiple alternative ruins per state and much more
   improving examples. Target: ≥20k counterfactual transitions, ≥200 states.
2. **Candidate-level action proposal.** Score each class for “should be
   destroyed” and build the ruin set from the top-k; compare to the set encoder.
   This turns action ranking into a per-class scoring problem with much denser
   supervision.
3. **Relation-aware encoder.** Add graph edges (SameAttendees/NotOverlap,
   precedence, shared room) via a GNN or an attention bias. The current token
   transformer has no explicit graph structure.
4. **Listwise ranking loss.** Replace pairwise terms with a softmax/Plackett-Luce
   loss over actions within a state; tune the ranking weight (currently 0.5).
5. **More test states.** Use 5-fold group cross-validation or a larger test
   fraction; 14 states is too few for a stable top-1 estimate.

## Counterfactual dataset and quick retrain (2026-11-13, later)

`collect_cf_sweep.py` ran 8 seeds on `tg-spr18` with
`--counterfactual-k 8 --counterfactual-every 10 --noise 0.1`:

```text
counterfactual records: 32,000
runs: 8
unique states: 1,183
actions per state: mean 27.0, median 16, max 264
delta: mean +126.4  improved 2.1%  worsened 12.4%  zero 85.6%
multi-action oracle gap: mean 349.2  p90 1,140  chosen-best 57.3%
group: improved 3.4%  worsened 23.8%  mean +250.9
random: improved 0.7%  worsened 1.1%  mean +3.5
```

Quick retrain on a 12,000-record subset (98 test states, 35 with an improving
action), 2 epochs, d=128, 4 layers:

| Model | MAE | Spearman | top-1 | regret | improving top-1 | any improving |
|---|---:|---:|---:|---:|---:|---:|
| JEPA | 200.34 | 0.354 | 0.653 | 225.8 | 0.057 | 0.057 |
| Strategy mean | 236.46 | 0.287 | 0.663 | 218.2 | 0.057 | 0.057 |
| Linear | 255.50 | 0.294 | 0.643 | 220.7 | 0.000 | 0.000 |
| Mean predictor | 267.71 | 0.000 | 0.602 | 285.7 | 0.171* | 0.171* |
| Random expectation | — | — | 0.587 | 328.9 | 0.127 | 0.127 |

\* The mean predictor is constant, so its ranking is determined by row order;
this is an ordering artifact, not skill. Compare to the random expectation.

Interpretation:

- Counterfactual data **did** increase the number of states (35 → 1,183) and
  actions per state (27 on average), and the model's overall top-1 rose from
  0.500 to 0.653.
- But on the **improving** states, the model is at 0.057, **below the random
  expectation of 0.127**. It learned to avoid the rare improving actions, not to
  find them.
- The simple strategy baseline is also at 0.057; the improving actions are not
  explained by strategy/ruin-size alone.
- More data alone is not enough. The next leverage is the **action
  representation/objective**, not the dataset size.

## Candidate-level proposal — first attempt

`train_jepa_proposal.py` adds:

- an instance-agnostic **set encoder** (no per-instance positional embedding);
- padding masks for variable-size instances;
- a per-class **destruction head**;
- a set score = mean class score over the ruin set;
- a proposal loss training the set score to predict improvement (`-delta`);
- optional cross-instance evaluation via `--eval-data-dir`.

Quick run on the same 12,000-record counterfactual subset (98 test states, 35
with an improving action), 2 epochs:

| Model | MAE | Spearman | top-1 | regret | improving top-1 | any improving |
|---|---:|---:|---:|---:|---:|---:|
| Proposal | 182.73 | 0.330 | 0.643 | 225.2 | 0.057 | 0.086 |
| Set encoder (base) | 200.34 | 0.354 | 0.653 | 225.8 | 0.057 | 0.057 |
| Strategy mean | 236.46 | 0.287 | 0.663 | 218.2 | 0.057 | 0.057 |
| Linear | 255.50 | 0.294 | 0.643 | 220.7 | 0.000 | 0.000 |
| Random expectation | — | — | 0.587 | 328.9 | 0.127 | 0.127 |

The candidate-level head improves MAE (182.7 vs 200.3) but **does not improve
the rare improving action**: 0.057 vs random 0.127. The proposal set score alone
picks an improving action in 0 of 35 cases. The class head is trained only via
the set mean (multiple-instance learning), so credit assignment to individual
classes is weak.

## Per-class marginal inclusion effect — first positive signal

`train_jepa_proposal.py` now computes, for each state and class `c`:

```text
effect(c) = mean(delta | c not in ruin) - mean(delta | c in ruin)
```

Positive means including `c` is associated with a lower cost. The class head is
trained directly on this label (masked Huber, positive effects weighted 3×),
in addition to the set-level proposal loss.

Same 12,000-record subset, 98 test states, 35 improving, 2 epochs:

| Model | MAE | Spearman | top-1 | regret | improving top-1 | any improving |
|---|---:|---:|---:|---:|---:|---:|
| Proposal + class effect | **177.88** | 0.344 | 0.643 | 232.7 | 0.086 | 0.114 |
| Proposal (MIL only) | 182.73 | 0.330 | 0.643 | 225.2 | 0.057 | 0.086 |
| Set encoder (base) | 200.34 | 0.354 | 0.653 | 225.8 | 0.057 | 0.057 |
| Strategy mean | 236.46 | 0.287 | 0.663 | 218.2 | 0.057 | 0.057 |
| Random expectation | — | — | 0.587 | 328.9 | 0.127 | 0.127 |

The direct class label helps:

- MAE improves further (177.9, best so far).
- `improving_top1` rises 0.057 → 0.086; `improving_any` rises 0.057 → 0.114,
  now close to the random expectation (0.127).
- The **set score** has the best regret of all methods (214.1 vs 218.2 for
  strategy, 328.9 random), even though its improving top-1 is low.

Still not above random on the rare improving action, and 2 epochs is short.
This is the first signal that direct class-level supervision is the right
direction. The next run should use more epochs/data, then add relation-aware
edges and hard-negative weighting.

### Longer run: the signal plateaus

5 epochs on the same 12k subset (best checkpoint at epoch 2, early stop at 5):

| Run | Best eval MAE | top-1 | regret | improving top-1 | any improving | set-score regret |
|---|---:|---:|---:|---:|---:|---:|
| 2 epochs | 177.88 | 0.643 | 232.7 | 0.086 | 0.114 | **214.1** |
| 5 epochs | 190.87 | 0.633 | 229.2 | 0.086 | 0.114 | 229.0 |
| Random | — | 0.587 | 328.9 | 0.127 | 0.127 | — |

The extra epochs **did not improve the ranking signal**: improving top-1 stays
at 0.086, any-improving at 0.114, still just below the random rate (0.127). The
training loss keeps decreasing but the eval MAE oscillates (255.9 → 190.9 →
205.5 → 229.1 → 216.8), and early stopping keeps the epoch-2 checkpoint. This
looks like a **representation/label ceiling**, not underfitting.

So the next lever is not more epochs. It is a better state/action representation
(relation-aware edges), a harder objective (listwise/hard negatives), or more
diverse instances — not a bigger training run on the same data.

## Relation-aware features — negative

A first relation-aware bundle was added:

- static per-class hard/soft/same-day/same-time/precedence degrees;
- dynamic one-hop neighbor aggregates (neighbor penalty, hot count, domain size);
- action-level internal/boundary hard/soft conflict counts.

Same 12k subset, 2 epochs:

| Variant | MAE | top-1 | regret | improving top-1 | any improving | set-score regret |
|---|---:|---:|---:|---:|---:|---:|
| Class effect, no relations | **177.88** | 0.643 | 232.7 | **0.086** | **0.114** | **214.1** |
| Relations, all | 217.83 | 0.643 | 220.7 | 0.000 | 0.000 | 221.0 |
| Relations, action-only | 215.51 | 0.643 | 220.7 | 0.000 | 0.000 | 237.1 |
| Random | — | 0.587 | 328.9 | 0.127 | 0.127 | — |

Both relation variants **degrade** the key metric to zero and worsen MAE. The
handcrafted one-hop aggregates likely add noise/shortcuts rather than the right
structural signal; the class-effect labels remain the bottleneck. This does not
kill the relation-aware idea, but it kills this **feature-concatenation**
implementation. A GNN or relation-attention bias is a different experiment, not
the next cheap step.

## Structured post-state JEPA — first ranking improvement

Instead of predicting a pooled post-state vector, the JEPA head now predicts the
**post-state embeddings of the classes that actually moved** (`changed_mask`).
Same 12k subset, 2 epochs:

| Model | MAE | Spearman | top-1 | regret | improving top-1 | any improving |
|---|---:|---:|---:|---:|---:|---:|
| **Structured changed-token JEPA** | 211.48 | 0.365 | **0.684** | **199.8** | 0.114 | **0.143** |
| Class effect (pooled JEPA) | 177.88 | 0.344 | 0.643 | 232.7 | 0.086 | 0.114 |
| Strategy | 236.46 | 0.287 | 0.663 | 218.2 | 0.057 | 0.057 |
| Random | — | — | 0.587 | 328.9 | 0.127 | 0.127 |

This is the first time the learned model beats the strategy baseline on overall
top-1 and regret. The structured target improves the **value head/representation**
even though the scalar MAE is worse. `improving_any` is 0.143 vs random 0.127
(5/35 vs ~4.45/35) — promising but still within small-sample noise.

The class **set score** remains poor (`improving_top1=0.0`); the useful signal is
in the value head, not the mean class score. The online shortlist we tested
earlier used the class-score ranking, not the value head — so it did not test
this model fairly.

## Online proposal test — negative

*The following online test used the earlier class-effect model and its
class-score set ranking, not the structured value head.*

The class-effect model (`proposal-effect-quick`, offline MAE 177.9, set-score
regret 214.1) was plugged into the LNS loop:

- **random**: baseline random ruin;
- **group**: whole-soft-group ruin;
- **shortlist**: generate 8 candidate ruins (alternating random/group), score each
  by the model’s mean class score, execute the best;
- **top-k**: free generation from the model’s top-k class scores.

5,000 iterations, 60 s cap, noise 0.1, 5 seeds. Lower proxy is better.

| Policy | s1 | s2 | s3 | s4 | s5 | mean | improvements (mean) |
|---|---:|---:|---:|---:|---:|---:|---:|
| Random | 17,476 | 17,436 | 17,436 | 17,476 | 17,436 | **17,452** | 7.4 |
| Group | 18,444 | 17,476 | 17,436 | 18,076 | 17,476 | 17,782 | 7.2 |
| Shortlist (model-ranked) | 17,516 | 17,956 | 17,956 | 17,996 | 17,996 | 17,884 | 6.4 |
| Top-k (model-generated) | 20,128 | — | — | — | — | — | 0 |

The model-ranked shortlist is **worse than random** on average (17,884 vs
17,452), and free top-k is much worse (no improvements). The offline set-score
signal does not transfer to the online LNS.

Possible reasons:

- the shortlist pool is generated by the same random/group policy, so the model
  is ranking near-duplicates;
- the class-effect labels are correlational and noisy;
- the model's set score is not discriminative enough at the margin;
- the random ruin baseline is simply strong on this instance.

This is exactly the kill criterion in the strategy: **do not keep adding
architecture if the learned ranker does not beat random in the loop.**

### Fixed wall-clock: value shortlist ties random

3 seeds, 60 s, no iteration cap:

| Policy | Iterations (mean) | Proxy mean | Improvements (mean) |
|---|---:|---:|---:|
| Random | 26,789 | 17,449 | 7.33 |
| Value shortlist at stagnation | 5,211 | **17,444** | **7.67** |

The value shortlist reaches the same plateau with **~5× fewer iterations**
(5.2k vs 26.8k), but the model inference consumes the time saved. The final
proxy difference is 5 cost units (0.03%) — within noise. At equal iterations
(5,000) the result is also a tie (17,449 vs 17,452).

Conclusion: the structured value model is **not harmful**, but it does not
improve the final score on `tg-spr18`. The model’s ranking is good enough to
match random with fewer iterations, not good enough to beat the plateau.

## Production AcaTime check — negative

Real faculty 2025-26 DTO (`benchmark-results/cheapeval-bench-20260830/`),
7,485 slots. 4 production runs, 55 counterfactual decisions at stagnation,
all operators (`1,3,2,5,6,8,9,10,11`), 3-step horizon.

Immediate gains:

- 32.7% of snapshots have a positive best immediate gain;
- the best immediate label is `none` in **37/55** cases (67.3%);
- the state-card GBDT gets 0.600 accuracy vs 0.667 majority. **No signal.**

Horizon gains:

- 67.3% of states have a positive best horizon gain;
- median 1,890, p90 1,920;
- **43.6% of states have tied best horizon gains** — many operators reach the
  same 1,920 recovery;
- regression MAE **1,033.7 vs 991.7 mean baseline**, Spearman 0.033;
- recoverability classifier accuracy 0.600 = majority, AUC **0.519**. **Chance.**

Per-operator horizon-positive shares:

| Operator | Horizon positive |
|---|---:|
| `itc_class_mutation` | **35.8%** |
| `itc_evict_chain` | 18.9% |
| `short_mutation` | 16.7% |
| `destroy_repair` | 14.8% |
| `swap` | 13.0% |
| `hotspot_relocate` | 9.4% |
| `itc_double_class_mutation` | 9.4% |
| `chain` | 5.6% |
| `long_mutation` | 5.5% |

`itc_class_mutation` is the most consistently positive operator, but the state
card cannot predict *when* it helps, and 67% of immediate labels are `none`.
The 1,920 tie plateau strongly suggests the **re-descent/repair** is doing the
work, not the operator choice.

Conclusion: do **not** train a Jev/JEPA model on 55 production states. The
current state card has no predictive signal, and the operator label is
ambiguous. More data or richer features are needed before a production model.

## What this points to next

Option A is done: the value-based shortlist **ties random** at fixed wall-clock
(17,444 vs 17,449, within noise) while using ~5× fewer iterations. The model
matches the plateau but does not beat it. This triggers the Phase-2 kill
criterion for JEPA-as-LNS-ranker on `tg-spr18`.

The production check adds the same conclusion: the current state card does not
predict the best operator or recoverability. The consistent pattern across ITC
and production is that **the repair/escape mechanism is the bottleneck, not the
choice among existing moves**.

Next options:

- **Option B — pivot to the repair mechanism.** Invest in targeted CP-SAT/LNS
  sub-neighbourhoods and a stronger ejection/repair operator. Use a learned model
  only later to decide *when* to invoke the expensive repair, not which cheap op
  to run.
- **Option C — accept the negative/neutral result and write it up:** “A
  structured JEPA value model improves offline ranking and matches random LNS
  ruin with fewer iterations, but does not improve the final score; production
  operator/recoverability selection does not beat majority under the current
  state abstraction.”
- Optional: collect much more production data (hundreds of runs) and add richer
  features (per-rule violation breakdown, actual conflict graph, recent
  trajectory) before trying a production Jev model. 55 states is not enough.
- Optional: try a harder ITC instance (`lums`, `tg-fal17`) with the structured
  value model, but not more tuning on `tg-spr18`.
- **Option B — pivot to Jev-style operator selection / a contextual bandit** on
  the production-faculty action space, where the GA actually improves scores.
- **Option C — accept the negative result and write it up:** “A learned schedule
  world model predicts deltas, but does not beat random ruin in LNS under sparse
  counterfactual data.” This is a legitimate paper finding with the ablations we
  already have.

Only if Option A shows a signal should we revisit the model-side items below:

1. **Per-class marginal inclusion labels**: the candidate-level head exists,
   but it is trained only through the set mean (MIL). Next, compute a direct
   label per class: for each state, compare actions that include class `c` vs
   actions that exclude it; `effect_c = mean(delta_out) - mean(delta_in)`
   (positive = including `c` helps). Train the class head with a masked Huber
   loss and positive weighting. This directly targets “which class to destroy”.
2. **Listwise/hard-negative objective**: upweight improving actions and pairs
   where a zero-delta no-op is currently preferred; the current pairwise loss
   is dominated by the 85.6% zero-delta majority. This is the next cheap lever.
3. **Relation-aware, but not as feature concatenation**: the current handcrafted
   one-hop bundle is negative. Revisit only as a GNN or relation-attention bias,
   which is a different architecture experiment.
4. **Cross-instance**: add lums-spr18 / lums-fal17 to the counterfactual sweep;
   the proposal script already supports `--eval-data-dir`.
5. **Better labels**: matched/stratified counterfactual sets to reduce the
   correlational noise in `effect(c)`.
6. **OPF (JEPA-Anything)**: useful as a factorized-target ablation after the
   action representation improves.

## Strategic meta-controller — v1 data (2026-11-13)

The Phase-2 kill criterion moved the work up one level: instead of ranking cheap
operators, the duo now chooses a **strategic action** (where to spend the next
block of wall-clock).

Implemented:

- `AcaTime.Algorithm.Genetic/Diagnostics/StrategicActionRunner.cs` — action
  schema/parser and state-card/outcome/transition DTOs.
- `GeneticScheduleAlgorithmUnit` — `StrategicActionsEnabled` hook, complete-
  state source selection, action execution, `action-decisions-*.jsonl` /
  `action-transitions-*.jsonl`.
- `baseline_actions.py` — oracle headroom, per-action gains, majority/always-X,
  random, grouped GBDT regressor/classifier.
- `train_jev.py` — local multi-task Jev-style model (gain + positive + stop
  heads); scaffolding, not yet a result.

First production smoke (real faculty 2025-26, 3 states, 800 ms/action,
`IgnoreClassrooms=true`):

| Action | Result |
|---|---|
| `switch_portfolio` | **+1,700** on one state (best action) |
| `continue` | +30 on one state, 0 otherwise |
| `repair` | 0 (or a rejected loss) |
| `perturb` | 0 |

A second production run with the **ITC portfolio as the main search** found much
larger headroom (6 states, 1,000 ms/action, `Adapter=itc`):

| Action | Result |
|---|---|
| `switch_portfolio` → series | **+10,720** on one state |
| `perturb` | **+6,160** and **+6,400** on two states |
| `continue` | +50 on two states |
| `repair` | 0 |
| main search | 152,440 → 153,030 (+590) |

Oracle-positive states: 4/6 (66.7%). The main search leaves large gains on the
table; the strategic actions can reach them, but the collector currently forks
and discards them. This is the headroom the meta-controller is meant to capture.
The 6-state baseline was too small and was also affected by the tie-break
leak; do not cite its metrics. The action-level **headroom** is the valid
observation: the strategic actions can reach gains the main search leaves
behind.

### Leave-one-run-out gate — leak found and corrected

The first LORO run looked almost perfect: GBDT regret 16.7 / 0.0 / 0.0 on
three runs. That was **an evaluation leak, not a model result**.
`choose_actions` tie-broke equal predictions on `gain_mean`, an outcome
column. With a constant/tied model this selected the oracle action. The
tie-breaker is fixed (prediction + stable row order only), and the corrected
numbers are substantially worse.

Corrected 7-run ITC-portfolio LORO (66 states, single repeat, no cheap eval):

| Model | Mean regret | Mean top-1 |
|---|---:|---:|
| always-perturb | **480.9** | — |
| k-NN, k=10 | 410.3 | 0.176 |
| GBDT value regressor | 769.8 | 0.148 |
| always-switch | 809.2 | — |
| random | 959.4 | — |
| majority (stop) | 1,262.9 | — |

Corrected 4-run cheap-eval LORO (24 states, 2 repeats, rule-level hotspots):

| Model | Mean regret |
|---|---:|
| k-NN, k=15 | **675.6** |
| always-perturb | 732.7 |
| k-NN, k=10 | 753.3 |
| GBDT value regressor | 931.5 |
| always-continue | 931.5 |

A larger cheap-eval set (10 runs, 60 states, 2 repeats) looked mildly
positive for k-NN k=20: **635.0** vs always-perturb **669.5**, winning 6/10
held-out runs, tying 2, losing 2. Risk penalties (`mean − β·std`) hurt; β=0
was best.

### Combined 18-run check — the gain does not survive

Merging the 7 ITC-portfolio runs and the 10 cheap-eval runs (drop `repair`):

| Model | Mean regret |
|---|---:|
| always-perturb | **559.0** |
| k-NN, k=10 | 603.6 |
| GBDT value regressor | 807.1 |
| always-continue | 922.2 |
| random | 1,017.6 |
| always-switch | 1,141.6 |

The cheap-eval subset's k-NN improvement reverses on the combined data.
`perturb` is a very strong default, and the current state card does not
reliably beat it across settings.

### Rule-aware 6-run check — still negative

A final batch added the actual rule id, rule name, cell value, baseline, and
delta to every cheap-eval hotspot (36 states, 2 repeats). The dominant rule is
107, “penalty for more than 3 pairs per day” (value −2,000, baseline 0, delta
−2,000); in that regime `continue` is usually the right action.

| Model | Mean regret |
|---|---:|
| always-continue | **567.6** |
| always-perturb | 711.7 |
| k-NN, k=15 | 729.4 |
| GBDT value regressor | 875.6 |
| always-switch | 1,026.7 |
| random | 925.5 |

The rule-aware features shifted the best fixed action from `perturb` to
`continue`, but the learned models still did **not** beat it. Having the right
features is necessary but not sufficient: the controller must learn when a
rule-specific move will pay off, and 36 states are not enough to do that
reliably.

So the honest conclusion is:

- the strategic action space has real headroom (53.8%–100% oracle-positive;
  `perturb` up to +10,100, `switch_portfolio` up to +11,350);
- but no current state-card model (GBDT, MLP Jev, or k-NN) **robustly beats
  the best simple default** on held-out runs;
- the best default itself is state-dependent: `perturb` for the ITC-portfolio
  runs, `continue` when rule 107 dominates;
- the value-based layer is still the right shape (the pure classifier is
  worse), but the state representation and the amount of data are the
  bottlenecks.

**Phase-3 gate: negative/neutral overall.** Do not train a large Jev yet.
The next hypothesis is the state representation: a JEPA latent metric over
rule cells/conflicts, or an explicit portfolio-switch decision, then re-test
whether the learned layer beats the best default. The cheap-eval and
rule-aware subsets are useful positive signals to investigate, not a final
result.

## Strategic JEPA metric — first run

Implemented `train_strategic_jepa.py`: a permutation-invariant set encoder over
32 series tokens + 8 rule-hotspot tokens + a global state vector, an
action-conditioned value head, and an EMA-target JEPA effect head that predicts
the latent post-state of the series that moved. The state encoder's latent is
used for k-NN action selection; the exact solver still executes/validates.

### Rule-aware 6-run set — negative

| Model | Mean LORO regret |
|---|---:|
| always-continue | **567.6** |
| JEPA value policy | 593.1 |
| JEPA latent k-NN, k=20 | 702.1 |
| always-perturb | 711.7 |
| raw-feature k-NN, k=10 | 757.6 |

The JEPA latent beats raw k-NN at k=20 but not the best default. The value
policy ties/nears always-continue. A value-only ablation (`--jepa-weight 0`)
gave **identical** results, so the JEPA effect loss added nothing on this
6-run set.

### 10-run cheap-eval set — positive pilot

| Model | Mean LORO regret | Wins vs perturb |
|---|---:|---:|
| **JEPA latent k-NN, k=15** | **593.6** | **6/10 (2 ties, 2 losses)** |
| JEPA latent k-NN, k=10 | 624.2 | — |
| raw-feature k-NN, k=20 | 647.4 | — |
| always-perturb | 669.5 | — |
| raw-feature k-NN, k=10 | 714.5 | — |
| always-continue | 803.1 | — |
| JEPA value policy | 874.4 | — |

This is the first learned representation that beats the best fixed action on
a held-out set: **11.3% lower mean regret than always-perturb**, 8.3% lower
than raw-feature k-NN. But the variance is high: it loses two folds by large
margins (s1 −542, s5 −285) and wins others by +200..+523. It is a 60-state
pilot, not a paper result. The value head itself is poor; the useful signal is
the **latent metric**, not direct value ranking.

**Value-only ablation:** disabling the JEPA effect loss (`--jepa-weight 0`)
gives 608.7 vs 593.6; the two are identical on 9/10 folds and differ only on
s4 (55.0 vs 205.8). So the **set-encoder metric** is doing the work; the JEPA
objective adds a small, not-yet-robust improvement.

**Token ablations (10-fold cheap-eval, JEPA metric):**

| Representation | Mean LORO regret |
|---|---:|
| full: series + hotspots + global | **593.6** |
| value-only (same encoder, no JEPA loss) | 608.7 |
| global only | 675.8 |
| raw-feature k-NN | 647.4 |
| series only | 844.7 |
| always-perturb | 669.5 |

The combination of series, rule-hotspot, and global tokens is necessary; no
single view carries the gain. The JEPA effect loss is not yet the active
ingredient. This is a positive pilot for a **multi-view latent schedule
metric**, not a confirmed JEPA-specific effect. Do not claim the latter until
a stronger effect objective or more data separates them.

### 20-run scale-up

The cheap-eval set was doubled to 20 runs (120 states, 2 repeats). Fixed/raw
baselines:

| Model | Mean LORO regret |
|---|---:|
| raw-feature k-NN, k=20 | **676.7** |
| always-continue | 706.9 |
| always-perturb | 755.8 |
| GBDT value regressor | 804.7 |
| random | 1,029.7 |
| always-switch | 1,169.2 |

Raw k-NN wins only 7/20 folds against always-continue (mean +30.3, median
−22.9): the mean gain is driven by a few large wins (s5 +1,512, s3 +613). The
20-fold JEPA metric is running; this is the deciding test for whether the
10-run pilot survives scale-up.

**20-fold JEPA result:** the 10-run advantage did **not** survive.

| Model | Mean LORO regret | Median regret | Wins vs continue |
|---|---:|---:|---:|
| raw-feature k-NN, k=15 (JEPA-script features) | **608.8** | 359.6 | 8/20 |
| JEPA latent k-NN, k=20 | 643.7 | 365.4 | 8/20 |
| always-continue | 706.9 | 559.2 | — |
| JEPA value policy | 686.2 | — | — |
| always-perturb | 755.8 | — | — |

The mean regret still looks better than always-continue, but the **median is
slightly worse** (raw −26.3, JEPA −20.0 vs continue), and both models win only
8/20 folds. The gains are outlier-driven. The JEPA latent is also not better
than raw features (raw wins the mean by 34.9; JEPA−raw median 0). Conclusion:
the 10-run positive pilot was not robust; the multi-view JEPA metric does not
beat the simple default across 20 runs.

**Structured changed-token JEPA (step 2):** replacing the pooled effect target
with per-token chamfer prediction does **not** help:

| Model | Mean LORO regret |
|---|---:|
| raw-feature k-NN, k=15 | **608.8** |
| structured JEPA value policy | 670.7 |
| structured JEPA latent k-NN, k=15 | 675.9 |
| structured JEPA latent k-NN, k=20 | 685.9 |
| always-continue | 706.9 |
| mean-target JEPA latent k-NN, k=20 | 643.7 |

The structured objective is worse than both raw k-NN and the mean-target JEPA.
**Final: no JEPA-specific or robust gain on the current 20-run production
set.** The 10-run positive pilot was outlier-driven. The exact solver remains
untouched and the data/infrastructure are reusable, but the current strategic
state/action abstraction is not sufficient for a learned controller that
beats a simple default.

## Portfolio-switch decision layer — negative

`portfolio_switch.py` narrows the decision to the strongest single lever:
`stay` (`continue` on the current portfolio) vs `switch_portfolio` (the
alternative portfolio), with equal budget and the same counterfactual data.

20-run cheap-eval set (120 states, 2 repeats):

- switch rate **15.8%**; mean switch delta **−462.3**, median −117.5,
  max +4,615; the oracle headroom exists but is rare.
- always-stay is the best policy: gain vs stay **0.0**, regret 234.4.
- best high-precision learned policy: threshold 1,000 → **−2.9**;
  classifier 0.9 and regressor 2,000 never switch (tie stay).
- all other thresholds/models lose (classifier 0.8 −8.8, k-NN k=5 −4.7,
  regressor 0 −109.3).

Rule-aware 6-run set: always-stay wins; all learned policies are ≤0.
ITC-main 7-run set: a switch-mostly k-NN gets +405 mean, but it switches on
93% of states and the mean is driven by one +10,720 state; it is not a usable
policy.

Conclusion: portfolio switching has real oracle headroom, but the switch wins
are too rare and high-variance for the current state card to identify. The
safe production policy remains **stay** unless a stronger trigger is found.

## Targeted LNS + long-horizon recovery — first positive signal

Phase A+C of the plan: a stronger macro-action and a long-horizon label.

- `targeted_lns` destroys the series from the top rule/hotspot cells and
  repairs them (`TryTargetedDestroyRepair`), then the solver runs normal
  search for `StrategicActionRecoveryMs` (2,000 ms here).
- Immediate gains are often 0; recovery gains can be large. Example: one state
  had `targeted_lns` immediate **0**, recovery **+13,720**; another immediate
  **+2,160**, recovery **+9,240**.
- `stop` is a true no-op (0 time, 0 recovery).

6-run pilot (36 states, 1 repeat):

| Action | Mean recovery gain | Max | Mean action time |
|---|---:|---:|---:|
| `targeted_lns` | **1,226.9** | **13,720** | **511 ms** |
| `perturb` | 1,168.3 | 10,570 | 1,553 ms |
| `continue` | 806.7 | 6,170 | 1,541 ms |

Oracle labels: `continue` 15, `perturb` 11, `targeted_lns` 10.

Leave-one-run-out with long-horizon labels:

| Model | Mean regret |
|---|---:|
| k-NN, k=10 | **993.6** |
| always-`targeted_lns` | 1,152.8 |
| always-`perturb` | 1,211.4 |
| GBDT | 1,328.6 |
| always-`continue` | 1,573.1 |
| random | 1,574.4 |

The 6-run pilot looked positive: k-NN beat the best fixed action on 4/6
runs (median +508). **The 12-run scale-up did not hold.**

12-run long-horizon LORO (72 states, 1 repeat):

| Model | Mean regret | Wins vs continue | Median vs continue |
|---|---:|---:|---:|
| k-NN k=10 + dynamic features | **1,226.8** | **3/12** | −25.8 |
| always-`continue` | 1,468.2 | — | — |
| GBDT value regressor | 1,684.0 | 3/12 | — |
| always-`perturb` | 1,685.8 | 6/12 | — |
| always-`targeted_lns` | 1,699.0 | 3/12 | — |
| LinUCB contextual bandit | 1,129.2 chosen vs 1,491.2 continue | — | — |

The mean improvement is again outlier-driven: k-NN wins only 3/12 folds and
its median is slightly worse than always-continue. The bandit is also worse
than continue. Dynamic features (trajectory deltas, consecutive
non-improvement, rule-delta changes) improve the mean but not the win rate.

**Conclusion:** `targeted_lns` creates real delayed headroom (max recovery
+13,720), and long-horizon labels capture it, but the current state card still
cannot reliably identify when to use it. This is the same rare-win
identification problem, now with a stronger action. More data alone is
unlikely to fix it; the next hypothesis is the **hotspot-series flexibility**
state (whether the affected series can actually be moved) rather than more
model capacity.

### Hotspot flexibility + full-series JEPA — no rescue

- Added series flexibility to every hotspot: `series_domain_mean/min`,
  `series_heat_mean`, `series_low_days_count`.
- 6 new runs with the flexibility fields: k-NN **1,773.9** vs always-continue
  **1,276.1**; the new features did not make the new set learnable.
- 18-run combined: k-NN k=15 **1,345.6** vs always-continue **1,404.2**, but
  wins only **5/18** folds (median −5.0); the mean is carried by three large
  wins.
- Full-series JEPA (128 series tokens instead of 32): latent k=15 **1,456.6**
  vs always-continue **1,404.2** and raw k-NN **1,435.6**. The full-series
  representation does not help.

**Final representation result:** the compact card, dynamic features,
flexibility features, and full-series JEPA all fail to beat a simple default
with a robust win rate. The bottleneck is not encoder capacity; it is the
identifiability of the rare long-horizon wins from the current observations.

## V2 action set — more levers, same result

Added two genuinely different actions:

- `exact_sub` — bounded exact DFS over a small hotspot series set
  (`TryExactSubNeighbourhood`), then exact score;
- `diversify` — large kick + local search, a stronger basin escape.

6-run long-horizon pilot (36 states):

| Action | Mean recovery gain | Max | Mean action time |
|---|---:|---:|---:|
| `continue` | **1,671.1** | 11,820 | 1,550 ms |
| `targeted_lns` | 1,578.9 | 8,490 | 397 ms |
| `exact_sub` | 1,433.6 | 9,180 | 1,421 ms |
| `diversify` | 1,361.1 | 10,000 | 377 ms |

Oracle labels are now spread across all four actions (continue 10,
exact_sub 12, targeted 7, diversify 7), and oracle mean recovery rises to
**3,714.2**. But held-out performance does not improve:

| Model | Mean LORO regret |
|---|---:|
| always-continue | **2,043.1** |
| k-NN k=20 | 2,104.7 |
| always-targeted_lns | 2,135.3 |
| always-exact_sub | 2,280.6 |
| always-diversify | 2,353.1 |
| GBDT | 2,497.2 |

More actions increased the oracle ceiling but also the decision difficulty.
The learned controller still loses to always-continue. **Adding actions alone
does not solve the identifiability problem.**

## Candidate-level ranking and gate — the action, not the ranker, is the limit

The candidate-level pipeline generates ~10 concrete rule/hotspot series sets
per state, runs targeted repair on each, and records long-horizon recovery.
A ranker can choose among them; a gate decides whether to run the repair or
continue.

Candidate ranking (6 runs, 36 states, 360 candidates):

| Policy | Mean chosen gain | Oracle | Regret | Hit rate |
|---|---:|---:|---:|---:|
| all candidates, top-3 (upper bound) | 1,015.8 | 1,015.8 | 0.0 | 0.83 |
| rule-hotspot candidate (heuristic) | 951.1 | 1,015.8 | 64.7 | 0.83 |
| GBDT regressor, top-3 | 719.7 | 1,015.8 | 296.1 | 0.53 |
| GBDT classifier, top-3 | 689.4 | 1,015.8 | 326.4 | 0.72 |
| random-related candidate | 105.3 | 1,015.8 | 910.6 | 0.08 |

The rule-hotspot candidate is already near-oracle **within the candidate
set**. The learned ranker cannot improve it.

But the gate data shows the absolute comparison to `continue` at the same
budget:

- best candidate mean **838.3** vs continue **799.7** — only **+38.6**;
- first rule candidate mean **0.0**;
- 72% of states have some positive candidate, but the average advantage over
  continue is tiny.

The gate classifier learns to **never repair** (repair rate 0.0, gain vs
continue 0.0). The regression gate loses (638.6 vs 799.7). The candidate
repair is not a strong enough action: it mostly re-finds what normal search
already gets.

**Conclusion:** candidate ranking works, but the current repair action does
not beat `continue` by enough to matter. The bottleneck is now the **absolute
value of the action**, not the ranker or the state. A learned controller cannot
create an advantage that the action does not have.

Per-action means (7-run ITC set): `perturb` +775 (max 6,400),
`switch_portfolio` +567 (max 10,720), `continue` +9.6, `repair` 0. `repair` is
never positive in this production setting; drop it or replace it with a
stronger exact sub-neighbourhood action.

The first smoke also exposed a harness bug: operations mutate parents in place,
so `population[0]` can be an incomplete candidate (21 unassigned slots). Forking
it made every repair/perturb fail and labelled every state `stop`. The collector
now forks only complete individuals.

Aggregated smoke baseline (42 states, 7 runs, 7.1% oracle-positive):

```text
majority (stop):    top1 1.000  gain 0.0  regret 0.0
always_repair:      gain -6810.5
always_switch:      gain 0.0 (test split had no positive switch state)
random:             gain -1286.5
gbdt regressor:     top1 1.000  gain 0.0  regret 0.0
gbdt classifier:    top1 0.000
```

This is **not** a positive gate: the test split contains no positive states, so
majority/stop wins. The dataset is still too small and too concentrated. Do not
train Jev on it. Next: collect multi-run production data with the fixed repair
acceptance, then re-run the baseline; only if the regressor beats majority and
always-repair should `train_jev.py` be used.

## Artifacts

- `runs/jepa-rank-5ep/` — JEPA + ranking loss.
- `runs/supervised-rank-5ep/` — same protocol, no JEPA.
- `runs/jepa-real-5ep/` — earlier 80/20 run (7 test states).
- `runs/supervised-real-5ep/` — earlier 80/20 supervised run.
- `runs/jepa-smoke3/` — 300-record smoke.

Each run has `metrics.json`, `predictions.jsonl`, `config.json`, `model.pt`.

## Reproduce

```bash
# JEPA + ranking loss
experiments/learned-search/.venv/bin/python experiments/learned-search/train_jepa.py \
  --data-dir experiments/learned-search/data/lns-tg-spr18 \
  --run-name jepa-rank-5ep --mode jepa --split group \
  --epochs 5 --batch-size 8 --d-model 128 --layers 4 --heads 8 \
  --jepa-weight 0.1 --ranking-weight 0.5 --nonzero-weight 5 \
  --test-fraction 0.4 --patience 3

# supervised ablation (same protocol)
experiments/learned-search/.venv/bin/python experiments/learned-search/train_jepa.py \
  --data-dir experiments/learned-search/data/lns-tg-spr18 \
  --run-name supervised-rank-5ep --mode supervised --split group \
  --epochs 5 --batch-size 8 --d-model 128 --layers 4 --heads 8 \
  --ranking-weight 0.5 --nonzero-weight 5 \
  --test-fraction 0.4 --patience 3
```

## Runtime controller — L2 (2026-11-14)

The safe runtime controller is implemented in C# and documented in
[`RUNTIME-CONTROLLER-V1.md`](RUNTIME-CONTROLLER-V1.md). It clones the current
best state, measures an action plus recovery, and adopts only a complete state
that beats the source by an exact-verified margin.

Production faculty, 60 s, `itc4`, `IgnoreClassrooms=true`,
`CheapEvaluation=true`, action budget 1–2 s, recovery 2–3 s:

| Policy | Runs | Mean | Median | Best |
|---|---:|---:|---:|---:|
| `itc4` | 12 | 167,558 | 168,595 | 175,240 |
| `itc4` + late `perturb` | 12 | **170,185** | 169,325 | 182,690 |
| `itc4` | 6 | 170,168 | 170,780 | 175,530 |
| `itc4` + late `continue` | 6 | **173,688** | 175,635 | 182,720 |
| `itc4` + late `perturb` | 6 | 169,558 | 169,325 | 176,090 |
| `itc4` | 4 | 170,735 | 170,505 | 174,600 |
| `itc4` + late `exact_sub` | 4 | 170,718 | 169,580 | 176,670 |
| `itc4` + late `targeted_lns` | 4 | 172,492 | 170,780 | 188,570 |

The 16-run combined late-`continue` check was **170,593 vs 171,416** for
`itc4` (−0.5%), so the positive 6-run batch did not survive. A larger verified
gain threshold (`MinGain=1000/3000`) also did not help.

Conclusion: the L2 execution layer is safe and useful, but fixed late-checkpoint
actions are **neutral/slightly positive, not robust**. The bottleneck is still
the absolute action value and the action/cost ratio. The current experiment is a
learned gate over paired late-checkpoint `continue`/`perturb` labels
(`collect_checkpoints.py`, `runtime_gate.py`); do not train a large runtime
policy until that gate shows a real signal.

**Jev trajectory gate (2026-11-14):** 60 late-checkpoint states from 20 runs.
`continue` mean recovery **790.2**, `perturb` **891.5**, oracle **1,551.0**.
The rule **perturb only when the last 12 operations produced zero reward**
reaches **1,001.8** (+211.7 vs continue, +110.3 vs always-perturb), capturing
~28% of the oracle headroom under leave-one-run-out. A learned HGB/RF regressor
was worse on this 60-state set (best +55.5), so the trajectory rule is the
current Jev policy. Online, on top of `itc4` with its own ILS, the gate was
**neutral**: 169,473 vs 169,293 mean over 10 runs (+0.1%), best 185,070 vs
178,400. The likely cause is redundancy: `itc4` already has a hand-coded
perturbation/ILS escape. Removing ILS was worse (164,833 vs 170,459 over 10
runs), and adding the gate to the no-ILS base did not recover it (171,282 mean
in a 6-run check).

**Three-action gate — targeted LNS (2026-11-14):** 60 late-checkpoint states
from 20 runs. `continue` **1,085.0**, `perturb` **894.3**, `targeted_lns`
**1,173.5**, oracle **2,765.5**. The rule **targeted LNS only when the last 12
operations produced zero reward** reaches **1,205.5** (+120.5 vs continue, 13
wins / 6 losses / 1 tie). A ridge multi-action gate reaches **1,457.7**
(+372.7) offline, but it is not a portable rule. The 20-run online A/B looked
positive (`itc4` 167,992 vs gate 169,631, +1.0%), but the **40-run
confirmation was neutral**: `itc4` **168,996** vs gate **168,542** (−0.3% mean,
−0.6% median; bootstrap 95% CI −3.5k to +2.6k; p≈0.61). The 8-run +3.1% batch
was noise. The runtime gate is not a deployable win; the bottleneck is the
action's absolute value and its redundancy with the base ILS.

**Configuration baseline (2026-11-14):** across 71 recorded 60 s production
`itc4` runs, mean **169,769**, median **169,410**, max **192,570**, vs
`series-default` **152,440** (4 runs). The configuration is **+11.4% mean /
+11.1% median** and remains the strongest validated lever. Runtime control must
beat `itc4`, not `series-default`.

## L3 candidate generator (2026-11-14)

Added four candidate strategies to the collector:

- `targeted_lns` — current rule-hotspot destroy/repair;
- `exact_sub` — bounded exact DFS over a small series set;
- `rule_family` — all series contributing to the same rule, then targeted repair;
- `multi_hotspot` — union of two rule hotspots, then targeted repair.

Also added `CandidateMinIntervalMs`: the base ILS resets stagnation at 12, so a
pure late-stagnation threshold never fires. The collector now takes a
wall-clock checkpoint (20 s) and then the first state with stagnation ≥ 8.

Production, 20 late states, 2 s candidate + 2 s recovery + paired `continue`:

| Quantity | Value |
|---|---:|
| `continue` mean | 1,082.5 |
| best candidate oracle | 1,243.0 |
| **oracle delta** | **+160.5** |
| positive states | 45% |
| best fixed exact candidate | negative |
| oracle over exact candidates | +78.0 |
| oracle over `targeted_lns` | −561.5 |

Per strategy: `targeted_lns` −822.0, `exact_sub` −590.5, `rule_family` and
`multi_hotspot` return the source unchanged. The early 8-state slice showed
+1,690/+3,740 wins; those were outliers. The L3 gate **failed**: the best
candidate is only +160.5 over continue, and the best fixed strategy is
negative. A learned HGB gate (`l3_gate.py`, 140 candidate rows, LORO) reached
only **+211.5 mean / 0 median**, with 4 wins / 12 ties / 4 losses. The oracle
over all candidates is +1,051, but the features do not identify the winner.
Do not train a Jev ranker on this data.

The next step is a stronger repair primitive — CP-SAT/ILP reinsertion,
ejection chains, or room-aware repair — not a larger policy model.

### Jev-Style 0.8B zero-shot check (2026-11-14)

The open-weight `chaoliangUNSW/Jev-Style-0.8B-Decision-v3-MLX` model was run
locally on the M1 Pro (8-bit MLX, ~2 s per multi-question call). It is a real
Jev-style decision model: state + typed questions → calibrated probabilities.
It passes a billing sanity check.

On the 20 L3 timetabling states, it was asked to rank the 7 candidates
(candidate-only `choice`), answer `noul` (“will this candidate improve by at
least 500?”), and answer `score` (“much worse … much better”). Results:

| Variant | Mean chosen gain | Continue mean | Delta | W/T/L |
|---|---:|---:|---:|---:|
| `choice` always | 82.5 | 1,082.5 | −1,000.0 | 1/3/16 |
| `choice` gate 0.25 | 1,072.0 | 1,082.5 | −10.5 | 0/16/4 |
| `choice` gate 0.30 | 1,081.5 | 1,082.5 | −1.0 | 0/19/1 |
| `noul` always | 0.0 | 1,082.5 | −1,082.5 | 0/3/17 |
| `score` always | 4.0 | 1,082.5 | −1,078.5 | 1/3/16 |

The model chooses candidates, but almost all are bad; its confidence is not
informative. Gating by confidence just collapses to `continue`. This is a
**zero-shot domain-transfer failure**, not a runtime failure. It does not
justify fine-tuning yet: the action gate is still weak, and 20 states are far
too few for fine-tuning a 0.8B model.

### StartLux-Decision 4B zero-shot check (2026-11-14)

`startlux-models/StartLux-Decision-v1.1-4B-Instant-MLX-4bit` was run locally
(MLX 4-bit, ~2.8 GB, CC-BY-NC-4.0 for research; server via `startlux-decide`).
It passed a billing sanity check and is visibly stronger than Jev-Style 0.8B,
but still fails zero-shot on the L3 states:

| Variant | Mean chosen gain | Continue | Delta | W/T/L |
|---|---:|---:|---:|---:|
| `choice` all candidates | 197.0 | 1,082.5 | −885.5 | 1/3/16 |
| `choice` filtered candidates | 491.5 | 1,082.5 | −591.0 | 2/3/15 |

“Filtered” removes the `rule_family` and `multi_hotspot` candidates, which were
always zero-gain in the L3 data. The model still over-selects the large
`rule_family_exact` candidate because it looks thorough, even when it returns
zero gain. The 4B model improves the ranking over the 0.8B model, but the
domain gap is still too large. Do not fine-tune on 20 states.

## Step 4a — structured Jev ranker (2026-11-15)

Dataset: 200 shared-schema states (100 AcaTime, 100 ITC), 1,400 actions,
95 features. Evaluation: stratified group 5-fold CV by run, plus
leave-one-domain-out.

| Policy | Mean delta vs continue | Median | W/T/L | Continue rate |
|---|---:|---:|---:|---:|
| always continue | 0.0 | 0.0 | 0/200/0 | 1.00 |
| best fixed type | −178.3 | 0.0 | 35/66/99 | 0.00 |
| HGB value | −110.6 | 0.0 | 11/154/35 | 0.69 |
| Jev value MLP | −112.0 | 0.0 | 29/106/65 | 0.29 |
| Jev listwise MLP | −143.0 | 0.0 | 27/113/60 | 0.35 |
| oracle | **+1,278.3** | +96.0 | 123/77/0 | 0.39 |

Threshold sweep on out-of-fold scores: the best point is HGB at threshold 5.0,
**+26.6**, 7/179/14, 89% continue. That is effectively `continue`; it is not a
deployable policy. Lower thresholds are negative. Leave-one-domain-out is also
negative:

| Transfer | HGB delta | Jev value delta |
|---|---:|---:|
| AcaTime → ITC | −10.4 | −5.6 |
| ITC → AcaTime | −16.0 | −43.5 |

**Conclusion:** step 4a fails. The 95-feature ranker cannot identify the rare
positive candidates; the oracle gap is real but not learnable from this state /
action representation. Do not add a fourth model variant. JEPA step 4b is
blocked: the meta dataset has action outcomes but no full post-state
transitions, and a stronger world model cannot fix a ranker with no signal.
Step 5 online A/B is not run because the offline gate failed.

The configuration portfolio remains the deployable success: `itc4` **+11.4%**
mean / **+11.1%** median over `series-default`.







## Config-level oracle gate (2026-11-15)

Before training a config-level selector, measured the ceiling of the current
five-config portfolio: 5 configs × 5 instances × 5 paired seeds at 60 s,
125/125 valid. Equal-weight oracle over fixed `itc4` is **+0.37%**; production
is **+1.86%** (paired 95% CI −3.44% to +7.15%, includes zero), ITC is
**+0.00%**, and the leave-one-instance-out selector is **−0.03%**. The
two `lums` instances are saturated at the seed score under
`IgnoreClassrooms=true`; they add no headroom.

**Decision: stop.** No config-level Jev/JEPA selector was trained. Keep
`itc4`; do not switch to `itc3` on this 5-seed sample (the 71-run `itc4` mean
is 169,769 versus 164,848 here). Further config work requires a stronger
library with a statistically significant oracle above 3%. See
[CONFIG-ORACLE-RESULTS.md](CONFIG-ORACLE-RESULTS.md).

## Runtime strategy-portfolio gate (2026-11-15)

25 main runs (5 instances × 5 seeds), 8 checkpoints per run, six existing
strategies, 2 s action + 2 s recovery, 198 states. The live search was
unchanged; every fork was exact-verified.

| Policy | Cross-domain macro | Production only |
|---|---:|---:|
| always `continue` | +0.17% | +0.80% |
| best fixed | +0.21% | +1.00% (`perturb`) |
| per-state oracle | +0.51% | +2.41% |
| LORO meta-gap over fixed rule | **+0.30 pp** | **+1.41 pp** |

The cross-domain LORO meta-gap is **+0.30 pp** (95% CI +0.07 to +0.57), just
below the 0.3 pp gate. Production is positive in all five held-out runs
(+0.69 to +2.79 pp); ITC contributes ~0 (`tg-fal17` 0.00, `tg-spr18` +0.05,
both `lums` 0.00). A shallow HGB policy did not capture the production gap:
all-instance **−0.06 pp** vs the domain rule, production-only **−0.11 pp** vs
fixed `perturb`.

**Decision:** cross-domain stop. No Jev/JEPA training on 198 states. The
production meta-gap is real but underpowered at 40 states; the next option is a
production-only Stage 2 of 100–150 runs. See
[PORTFOLIO-GATE-RESULTS.md](PORTFOLIO-GATE-RESULTS.md).

**Learning-curve check (2026-11-16).** Training the same HGB policy on 1, 2, 3,
or 4 production runs gives held-out deltas vs the domain rule of **+0.00,
+0.04, +0.09, −0.11 pp** (slope **−0.028 pp/run**). More identical production
runs are therefore not justified; the bottleneck is the state/action
representation, not data quantity. See
`data/portfolio-learnability.json`.

## ITC room-aware action pilot (2026-11-16)

B2 attempt: take the time schedules from the 25-run runtime gate and apply
`roomsearch` (10/120 s) or `roomrepair` (60/300 s) + `roomsearch`.

The 10 s roomsearch official totals looked low (`lums-spr18` 362–424,
`lums-fal17` 575–599), but `score.py` reported **1,950 / 4,941 room
collisions**; all rows are `valid=false`. Longer passes do not fix it:
120 s roomsearch leaves 1,784 collisions on `lums-spr18`; 60 s roomrepair +
10 s roomsearch leaves 1,370; 300 s + 30 s leaves 992. `tg-fal17` has 8–16
collisions and `tg-spr18` 13–21.

**Conclusion:** a room post-pass cannot repair a room-blind time schedule.
ITC needs a room-aware **time** search (room-pressure penalty or the full-soft
LNS/room pipeline). The low official totals are invalid and must not be
reported as improvements. See [ITC-ROOM-ACTION-PILOT.md](ITC-ROOM-ACTION-PILOT.md).
