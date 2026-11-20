# Learned decision / world models — Phase 0 data pipeline

> **If context is compacted, read
> [JEV-JEPA-MASTER-PLAN.md](JEV-JEPA-MASTER-PLAN.md) first.** It captures the
> current status, findings, two-track plan, and next step.

See **[JEV-JEPA-GOAL.md](JEV-JEPA-GOAL.md)** for the north-star goal and the
four-level ladder. See **[GENERIC-META-ROADMAP.md](GENERIC-META-ROADMAP.md)**
for the bounded steps 1–5, including the anti-loop contract, and
**[META-SCHEMA-V1.md](META-SCHEMA-V1.md)** for the shared AcaTime/ITC data
contract. See **[STRATEGY.md](STRATEGY.md)** for the long-term research
roadmap, **[RUNTIME-CONTROLLER-V1.md](RUNTIME-CONTROLLER-V1.md)** for the safe
L2 runtime controller, and **[L3-ACTION-GENERATOR.md](L3-ACTION-GENERATOR.md)**
for the current stronger action generator.

This folder is the first step toward two models:

- a **Jev-style typed decision model** that selects the next search operator;
- a **JEPA-style latent world model** that ranks expensive destroy/repair
  macro-actions without rolling each one out.

Both models need the same thing: unbiased, counterfactual data from the real
solver. This phase builds that data and a dumb baseline before anyone
fine-tunes a 322M model.

## Current status (2026-11-15)

- **Validated lever:** the `itc4` configuration beats `series-default` by
  **+11.4% mean / +11.1% median** on production at 60 s (71 vs 4 runs).
- **Safe runtime controller:** implemented; clone → action → exact verify →
  adopt only a complete improvement. See
  [RUNTIME-CONTROLLER-V1.md](RUNTIME-CONTROLLER-V1.md).
- **Jev trajectory gate:** `targeted_lns` only when the last 12 operations
  produced zero reward. Offline +120.5 per checkpoint, but the 40-run online
  confirmation was **neutral** (−0.3% mean, CI includes zero, p≈0.61). The
  runtime gain did not survive.
- **Step 1 closed:** `ejection_chain` adds **+359.5 fixed / +477.0 oracle**
  on AcaTime, but is neutral on ITC (+20.7 fixed). It is frozen; no 1b/1c.
  The `itc4` config remains the strong lever (+11.4% AcaTime).
- **Step 2 closed:** shared action/state/constraint schema for AcaTime + ITC.
  `META-SCHEMA-V1.md` validates 20 AcaTime + 12 ITC decisions with 0 invalid;
  schema tests 5/5.
- **Step 3 closed:** 100 AcaTime + 100 ITC states, 200/200 valid. AcaTime
  oracle **+2,467** (84% positive); ITC **+90** (39%). Fixed ejection is
  +134.5 on AcaTime, negative on ITC. Action coverage is 7/state. Constraint
  families are still narrow (`time`/teacher vs `structure`/teacher).
- **Step 4a closed negative:** 95-feature Jev rankers do not beat `continue`
  (HGB −110.6, value −112.0, listwise −143.0; oracle +1,278). No fourth model.
  JEPA 4b is blocked by missing post-state transitions. Step 5 not run.
- **Deployable result:** `itc4` configuration **+11.4% mean / +11.1% median**
  over `series-default`.
- **Config oracle gate closed:** 5 configs × 5 instances × 5 paired seeds at
  60 s, 125/125 valid. Equal-weight oracle over `itc4` is only **+0.37%**
  (production +1.86%, paired CI includes zero; ITC +0.00%; LOO selector
  −0.03%). Gate: **stop**; no config-level selector trained. See
  [CONFIG-ORACLE-RESULTS.md](CONFIG-ORACLE-RESULTS.md).
- **Runtime portfolio gate closed:** 25 runs × 8 checkpoints × 6 strategies,
  198 states. Cross-domain LORO meta-gap **+0.30 pp** (CI +0.07 to +0.57);
  production **+1.41 pp** (all folds positive), ITC ~0. A shallow HGB policy
  did not capture it (−0.06 pp; production −0.11 pp). Cross-domain gate:
  **stop**. See [PORTFOLIO-GATE-RESULTS.md](PORTFOLIO-GATE-RESULTS.md).
- **Learning curve flat:** training on 1→4 production runs gives held-out
  deltas **0.00, +0.04, +0.09, −0.11 pp**; slope **−0.028 pp/run**. More
  identical runs are not justified; the bottleneck is state/action
  representation.
- **ITC room action failed:** a 10 s/120 s roomsearch post-pass (and 60/300 s
  roomrepair + roomsearch) leaves **992–4,941 room collisions**. The tempting
  low official totals are invalid. ITC needs room-aware **time** search, not a
  post-pass. See [ITC-ROOM-ACTION-PILOT.md](ITC-ROOM-ACTION-PILOT.md).
- **Still missing:** a robust cross-domain runtime gain. The external
  zero-shot Jev checks failed (Jev-Style 0.8B 82.5 vs 1,082.5; StartLux 4B
  197.0 vs 1,082.5), so do not train Jev/JEPA on the current data.

## Config-level oracle gate (2026-11-15)

Before training a config selector we measured the ceiling: 5 configs
(`series-default`, `itc3`, `itc4`, `itc3-ils`, `series-ils`) × 5 instances
(production + `tg-spr18`, `tg-fal17`, `lums-spr18`, `lums-fal17`) × 5 paired
seeds at 60 s. 125/125 runs valid.

| Instance | `itc4` mean | Oracle | Oracle config | Oracle vs `itc4` |
|---|---:|---:|---|---:|
| production-faculty | 164,848 | 167,908 | `itc3` | +1.86% (CI −3.44% to +7.15%) |
| tg-spr18 | 968,565 | 968,565 | `itc4` | 0.00% |
| tg-fal17 | 992,972 | 992,972 | `itc4` | 0.00% |
| lums-spr18 | 999,930 | 999,930 | `itc4` | 0.00% |
| lums-fal17 | 999,830 | 999,830 | `itc4` | 0.00% |

Equal-weight oracle **+0.37%**; production **+1.86%** but not significant;
ITC **+0.00%**; LOO selector **−0.03%**. The gate says **stop**: no
config-level selector was trained, and `itc4` remains the deployable default.
Do not switch to `itc3` on this 5-seed sample; the 71-run `itc4` mean is
169,769. Full protocol and caveats:
[CONFIG-ORACLE-RESULTS.md](CONFIG-ORACLE-RESULTS.md).

## Runtime strategy-portfolio gate (2026-11-15)

25 main runs (5 instances × 5 seeds), 8 checkpoints per run, six existing
strategies (`continue`, `perturb`, `targeted_lns`, `exact_sub`,
`ejection_chain`, `switch_portfolio`), 2 s action + 2 s recovery, 198 states.
The live search was unchanged; every fork was exact-verified.

| Policy | Cross-domain | Production |
|---|---:|---:|
| always `continue` | +0.17% | +0.80% |
| best fixed | +0.21% | +1.00% (`perturb`) |
| per-state oracle | +0.51% | +2.41% |
| LORO meta-gap over fixed rule | **+0.30 pp** | **+1.41 pp** |

The cross-domain LORO meta-gap is **+0.30 pp** (95% CI +0.07 to +0.57); the
gate stops at the 0.3 pp threshold. Production is positive in all five
held-out runs, but the ITC instances have almost no action headroom. A shallow
HGB policy did not capture the production gap (−0.11 pp vs fixed `perturb`), so
40 production states are not enough. A learning-curve check on 1→4 training
runs is flat/negative (slope **−0.028 pp/run**), so **more identical runs are
not justified**. See [PORTFOLIO-GATE-RESULTS.md](PORTFOLIO-GATE-RESULTS.md).

## Shared transition schema

`schedule_schema.py` is the canonical format for Python LNS data:

```json
{
  "schema_version": "0.1",
  "source": "lns",
  "run_id": "lns-tg-spr18-s3",
  "instance_id": "tg-spr18",
  "iteration": 42,
  "elapsed_s": 0.13,
  "state_hash": "…",
  "state_before": [12, 4, 7, "…"],
  "action": {
    "type": "ruin_recreate",
    "strategy": "group",
    "seed_class_id": 129,
    "ruin_class_ids": [1, 2, 3],
    "group_id": 5,
    "ruin_size": 15,
    "noise": 0.02,
    "params": {"ruin_min": 4, "ruin_max": 10}
  },
  "outcome": {
    "accepted": true,
    "accepted_by_noise": false,
    "score_before": 20128.0,
    "score_after": 19828.0,
    "delta": -300.0,
    "best_score": 19828.0,
    "best_improved": true,
    "hard_violations": 0,
    "failed_repair": false,
    "changed": {"classId": 4},
    "changed_class_ids": [4]
  },
  "meta": {"solver": "lns", "seed": 3}
}
```

`state_before` is a list of candidate indices in `instance["class_order"]`;
`state_after` is reconstructed with
`schedule_schema.reconstruct_after(state_before, changed, class_order)`.
The C# SnapshotWriter emits the same snake_case style for production runs;
the two datasets can be joined on `instance_id`/`state_hash` later.

## What the C# side writes

Enable `SnapshotEnabled` and set `SnapshotDirectory`. At stagnation the solver
writes:

```text
instance-<runId>.json          static instance/series metadata (once)
snapshot-<runId>-<seq>.json    dynamic state: score, stagnation, series, hotspots, recent ops
decisions-<runId>.jsonl        one row per snapshot with per-op counterfactual gains
transitions-<runId>.jsonl      one row per (snapshot, op): score delta + changed series
```

A lane suffix (`-L1`, `-L2`, …) is appended automatically, so parallel branches
never overwrite each other.

The writer is **off by default**. With `SnapshotEnabled=false` the solver
behaviour is unchanged.

## Smoke test on `tg-spr18`

Run from the repository root. This is a *data collection* run, not a 60-second
benchmark, so the budget is intentionally generous.

```bash
mkdir -p experiments/learned-search/data/smoke

dotnet run --project itc2019-benchmark/runner -c Release -- \
  itc2019-benchmark/out/tg-spr18/api-scheduledata.json \
  itc2019-benchmark/out/tg-spr18/snapshot-smoke \
  genetic \
  MaxIterations=1 TimeoutInSeconds=30 ResultsCount=1 InitialPopulationSize=1 \
  GeneticIterations=1000 Adapter=itc ExtraItcOperators=3 IgnoreClassrooms=true \
  SeedSchedule=itc2019-benchmark/out/tg-spr18/seed-23148-run.json \
  SnapshotEnabled=true \
  SnapshotDirectory="$PWD/experiments/learned-search/data/smoke" \
  SnapshotRunId=tg-spr18-smoke \
  SnapshotEveryNIterations=1 SnapshotMinStagnation=0 SnapshotMaxStates=3 \
  CounterfactualEnabled=true CounterfactualOps=9,10,11 CounterfactualRepeats=1 \
  CounterfactualHorizon=3 CounterfactualMaxMilliseconds=30000 RandomSeed=42
```

If the runner writes a result at all, the snapshot should contain 3 decision
rows. Check:

```bash
ls experiments/learned-search/data/smoke
wc -l experiments/learned-search/data/smoke/decisions-*.jsonl
```

For a real dataset, raise `SnapshotMaxStates` (e.g. 100–300), run several seeds,
and use `CounterfactualOps=9,10,11` for ITC or the default series set
(`1,3,2,5,6,8`) for production faculty runs.

## Baseline

```bash
python3 -m venv .venv
source .venv/bin/activate
pip install -r experiments/learned-search/requirements.txt

python3 experiments/learned-search/baseline.py \
  --data-dir experiments/learned-search/data \
  --out experiments/learned-search/baseline-results.json
```

The script reports:

- oracle headroom: mean/median/p90 of `best_gain`, share of snapshots with any
  positive counterfactual;
- per-operator mean/median gain and acceptance rate;
- a grouped-by-run `HistGradientBoostingClassifier` baseline vs. majority and
  always-chain;
- accuracy, macro-F1, top-2 accuracy, confusion matrix.

## Decision gate

Before fine-tuning anything:

1. **Oracle headroom must be non-trivial.** If almost every snapshot has
   `best_gain = 0`, the bottleneck is repair, not operator selection; an LLM or
   Jev model cannot fix that.
2. **The dumb baseline must beat majority/always-chain.** If it does not, the
   state card or labels are wrong. Fix the features before scaling the model.
3. **Labels must be counterfactual.** On-policy logs only teach imitation of the
   current UCB/hand-tuned policy. The fork harness exists to avoid that.

Only after these pass should we move to Phase 1: LoRA on a 322M–0.8B open
decision model, and a slot-transformer JEPA with a value head.

## Pilot result — `tg-spr18`, 2026-11-13

Setup: ITC adapter (`9,10,11`), seed 23,148, `CheapEvaluation=true`,
snapshots at stagnation ≥ 10, 5 states, 1 repeat, horizon 3.

Result: **every counterfactual gain from the sampled states was 0** — for all
three ITC operators, for the series operators (`1,3,2,5,6,8`), with 5 repeats,
and with two islands (`CounterfactualSource=all`). A 3-step light re-descent
did not find a single improvement either. The main loop still improved from
979,872 to ~981,500, so the winning moves are rare stochastic events or states
between snapshots that the fixed-seed fork under-samples.

Implications:

- **Do not fine-tune the Jev-style selector on this best-state distribution.**
  There is nothing to learn from it: the label is always `none`.
- First fix the harness: add **per-lineage snapshots** or a
  `CounterfactualSource` option, and raise `CounterfactualRepeats` to 5–10.
  Then re-check the oracle gap before collecting a large dataset.
- The Jev-style dataset should also come from **production faculty runs**,
  where the GA improves scores.
- The JEPA world model should target the **Python LNS destroy/repair
  macro-actions** (`itc2019-benchmark/tools/lns.py`, `targeted.py`), where there
  is real headroom (23,148 → 22,180), not the C# GA operator set.
- Keep `CounterfactualHorizon` in the protocol: immediate gain is too myopic
  for destroy/repair, even though it was also 0 here.

Reproduce the exact smoke run with the command above (run id `tg-spr18-smoke6`).
The baseline prints `model: skipped` and `positive=0.0%`, which is the correct
Phase-0 outcome — a clean negative result, not a bug.

## Python LNS collector (JEPA-style dataset)

`collect_lns.py` mirrors `itc2019-benchmark/tools/lns.py` but writes every
transition in the shared schema (`schedule_schema.py`):

```bash
PYTHONPATH=itc2019-benchmark/tools \
python3 experiments/learned-search/collect_lns.py \
  --meta itc2019-benchmark/out/tg-spr18/meta.json \
  --sol-in itc2019-benchmark/out/tg-spr18/seed-23148-sol.json \
  --out-dir experiments/learned-search/data/lns-tg-spr18 \
  --run-id lns-tg-spr18-s3 \
  --time-limit 60 --seed 3 --max-records 5000 \
  --group-ruin 1 --group-prob 0.5 \
  --sol-out experiments/learned-search/data/lns-tg-spr18/lns-sol.json
```

Inspect the dataset:

```bash
python3 experiments/learned-search/lns_report.py \
  --data-dir experiments/learned-search/data/lns-tg-spr18 \
  --out experiments/learned-search/data/lns-tg-spr18/report.json
```

Counterfactual ruin forks (for Jev-style labels; written to a separate file so
the main state chain stays valid):

```bash
PYTHONPATH=itc2019-benchmark/tools \
python3 experiments/learned-search/collect_lns.py \
  --meta itc2019-benchmark/out/tg-spr18/meta.json \
  --sol-in itc2019-benchmark/out/tg-spr18/seed-23148-sol.json \
  --out-dir experiments/learned-search/data/lns-cf-tg-spr18 \
  --time-limit 120 --seed 4 --max-records 5000 \
  --group-ruin 1 --group-prob 0.5 \
  --counterfactual-k 4 --counterfactual-every 20

python3 experiments/learned-search/lns_report.py \
  --data-dir experiments/learned-search/data/lns-cf-tg-spr18 \
  --pattern 'counterfactual-*.jsonl' \
  --out experiments/learned-search/data/lns-cf-tg-spr18/cf-report.json
```

Smoke result (5,000 transitions, 35 unique states, seed 3, group ruin 0.5):

```text
accepted=2.0% best_improved=0.2% failed_repair=9.2%
delta: mean=+140.25 (cost increase) median=0.00 p90=256.00
improved (cost decreased)=0.4%  worsened=11.3%  zero=88.3%
group    n=2484  improved=0.5%  worsened=21.3%  mean_delta=+274.96  ruin=20.7
random   n=2516  improved=0.3%  worsened=1.5%   mean_delta=+7.25    ruin=7.0
multi-action oracle gap: mean=331.4  chosen-best=66.4%
proxy: 20128 -> 17476 (lower is better)
```

This is the first action space with real signal, but the signal is **sparse**:
only 0.4% of transitions improve the cost. Group ruin is more exploratory
(21.3% worsen, mean +275), not better on average; its improvement rate is only
slightly higher than random (0.5% vs 0.3%). The meaningful statistic is the
multi-action oracle gap: when a state is revisited, the chosen action is the
best only ~66% of the time, with a mean gap of ~331 cost units. That is what a
ranker/selector can learn from — but 5,000 transitions is a start, not enough
for a robust policy.

Counterfactual forks (`--counterfactual-k 4 --counterfactual-every 20`) write
`counterfactual-*.jsonl` with several alternative ruin sets from the same
state. Smoke: 20 records / 3 states, 0 improving, 2 worsening, 18 zero, 15%
failed repair. The mechanism works; the sample is too small to conclude. For
Jev-style labels, run many more states and alternatives.

Note: the LNS proxy excludes rooms, and the raw solution has `room=None`; the
official scorer rejects it with `no-room`. Do **not** compare 17,476 to the
official 22,180. A 30 s `roomsearch` left 9 collisions; a 60 s joint `solve.py`
reduced it to 1 but did not certify. Use roomfeedback/roomopt or a longer run,
and add a room-aware term to the collector before making room-heavy claims.

## MPS smoke test (verified 2026-11-13)

The PyTorch/MPS stack is installed and working on the 16 GB M1 Pro:

```bash
source experiments/learned-search/.venv/bin/activate
pip install -r experiments/learned-search/requirements-train.txt
python3 experiments/learned-search/smoke_mps.py --mode both --steps 10 --batch 4 --tokens 128
```

Result:

```text
torch=2.15.0 device=mps mps=True
[JEPA] 5,234 tokens/s  mem=16 MB
[JEV]  4,151 tokens/s  mem=2 MB
SMOKE OK
```

MPS caveats found by the smoke:

- **SDPA dropout is not supported on MPS** in this PyTorch version. Set
  `dropout=0.0` in `TransformerEncoderLayer` (or use a custom attention path)
  for the first real runs.
  - For HuggingFace models whose attention dropout is > 0, pass
    `attn_implementation="eager"` when loading; eager attention supports
    dropout on MPS. Most pretrained LLMs use 0.0 attention dropout, so the
    default SDPA path is usually fine.
  - Inference is unaffected: dropout is disabled in eval mode.
- GPT-2 LoRA targets `Conv1D`; PEFT warns about `fan_in_fan_out`. For real
  models, prefer architectures with `nn.Linear` projections (Qwen/Llama-style)
  or set the flag explicitly.
- The smoke uses random weights; it validates the stack, not learning.

`requirements-train.txt` is the training stack; the data scripts only need
`requirements.txt`.

## Counterfactual sweep (32k, 1,183 states)

```bash
python3 experiments/learned-search/collect_cf_sweep.py \
  --instances tg-spr18 \
  --seeds 1,2,3,4,5,6,7,8 \
  --time-limit 60 --max-records 5000 \
  --counterfactual-k 8 --counterfactual-every 10 \
  --noise 0.1 --clean
```

Result:

```text
counterfactual records: 32,000
unique states: 1,183
actions per state: mean 27.0, median 16, max 264
improved 2.1%  worsened 12.4%  zero 85.6%
oracle gap: mean 349.2  chosen-best 57.3%
```

The quick retrain still fails on the rare improving actions: `improving_top1 =
0.057` vs random `0.127`. More data increased the number of states but did not
solve the ranking problem; the next lever is candidate-level action proposal /
relation-aware features, not dataset size. Full analysis:
**[TRAIN-JEPA-RESULTS.md](TRAIN-JEPA-RESULTS.md)**.

## First JEPA training run

`train_jepa.py` trains a slot-transformer value model on the LNS transitions.
It supports a supervised ablation and an optional JEPA latent loss:

```bash
experiments/learned-search/.venv/bin/python experiments/learned-search/train_jepa.py \
  --data-dir experiments/learned-search/data/lns-tg-spr18 \
  --run-name jepa-rank-5ep --mode jepa --split group \
  --epochs 5 --batch-size 8 --d-model 128 --layers 4 --heads 8 \
  --jepa-weight 0.1 --ranking-weight 0.5 --nonzero-weight 5 \
  --test-fraction 0.4 --patience 3
```

First result (5,000 transitions, 14 test states):

```text
model       mae=160.15  spearman=0.402  top1=0.500  regret=317.7  improving_top1=0.00
supervised  mae=155.30  spearman=0.390  top1=0.500  regret=317.7  improving_top1=0.00
strategy    mae=226.77  spearman=0.310  top1=0.643  regret=290.6  improving_top1=0.29
linear      mae=239.57  spearman=0.350  top1=0.643  regret=290.6  improving_top1=0.29
```

The neural models predict deltas better, but **do not yet rank the rare
improving action**; the simple strategy baseline wins on top-1. JEPA does not
help yet. Full analysis and next steps: **[TRAIN-JEPA-RESULTS.md](TRAIN-JEPA-RESULTS.md)**.
The next data step is counterfactual coverage (`--counterfactual-k 8
--counterfactual-every 10`) so the model sees multiple alternative ruins per
state.

## Candidate-level proposal model

`train_jepa_proposal.py` adds a per-class destruction head, a set score, padding
masks, an instance-agnostic set encoder (no per-instance positional embedding),
and optional cross-instance evaluation:

```bash
experiments/learned-search/.venv/bin/python experiments/learned-search/train_jepa_proposal.py \
  --data-dir experiments/learned-search/data/cf-sweep/tg-spr18 \
  --transitions-pattern 'counterfactual-*.jsonl' \
  --run-name proposal-cf-quick --mode jepa --split group \
  --max-records 12000 --epochs 2 --batch-size 16 --d-model 128 --layers 4 --heads 8 \
  --jepa-weight 0.1 --ranking-weight 0.5 --proposal-weight 0.5 --nonzero-weight 5 \
  --test-fraction 0.2 --patience 2
```

First result (MIL only): MAE improves (182.7 vs 200.3 for the set encoder), but
the rare improving action is still not found (`improving_top1=0.057` vs random
`0.127`).

With **per-class marginal inclusion labels** (`effect(c) = mean(delta |
c excluded) - mean(delta | c included)` plus positive weighting), the same
2-epoch run improves to:

```text
MAE 177.9  improving_top1 0.086  any_improving 0.114
set-score regret 214.1 (best of all methods; strategy 218.2, random 328.9)
```

That is close to the random improving rate (0.127) and the first positive signal
from direct class supervision.

A 5-epoch run on the same subset **plateaus**: improving top-1 stays 0.086,
any-improving 0.114, while eval MAE oscillates and early stopping keeps the
epoch-2 checkpoint. This is a representation/label ceiling, not underfitting.

A relation-aware bundle (static degrees + dynamic neighbor aggregates +
action-level internal/boundary conflict counts) was tried and is **negative**:
it drops improving top-1 to 0.000 and worsens MAE. The best model remains the
class-effect model without handcrafted relation features. The next cheap lever
is a hard-negative/listwise objective, not more feature concatenation. See
`TRAIN-JEPA-RESULTS.md`.

Cross-instance evaluation is supported with `--eval-data-dir`; the `lums`
counterfactual data still needs to be collected.

## Structured post-state JEPA

Instead of a pooled target, the JEPA head now predicts the post-state embeddings
of the classes that actually moved (`--jepa-target changed`). 2 epochs on the
12k subset:

```text
Structured JEPA: MAE 211.5  top1 0.684  regret 199.8  improving 0.114  any 0.143
Class effect:    MAE 177.9  top1 0.643  regret 232.7  improving 0.086  any 0.114
Strategy:        MAE 236.5  top1 0.663  regret 218.2  improving 0.057  any 0.057
Random:          —          top1 0.587  regret 328.9  improving 0.127  any 0.127
```

This is the first time the model beats the strategy baseline on overall top-1
and regret. The value head is the useful part; the class set score remains poor.
The next test should use the **value head** to rank a shortlist at stagnation —
the earlier online test used the class-score ranking, so it did not test this
model fairly. See `TRAIN-JEPA-RESULTS.md`.

## Online proposal test — negative

The trained class-effect model was plugged into the LNS loop: random ruin,
group ruin, model-ranked shortlist of 8 candidates, and free top-k from the
model’s class scores. 5,000 iterations, 60 s cap, noise 0.1, 5 seeds:

| Policy | Mean proxy | Mean improvements |
|---|---:|---:|
| Random | **17,452** | 7.4 |
| Group | 17,782 | 7.2 |
| Shortlist (model-ranked) | 17,884 | 6.4 |
| Top-k (model-generated) | 20,128 (1 seed) | 0 |

The model-ranked shortlist is **worse than random**; free top-k is much worse.

A value-head shortlist at stagnation is a **tie**: 17,444 vs random 17,449 at
60 s, but it uses ~5× fewer iterations (5.2k vs 26.8k) and the model inference
eats the time saved. It matches the plateau, does not beat it.

This is the Phase-2 kill criterion for JEPA-as-LNS-ranker on `tg-spr18`: stop
adding architecture; pivot to Jev-style operator selection or write up the
negative result. See `TRAIN-JEPA-RESULTS.md`.

## Production AcaTime check — negative

The real faculty 2025-26 DTO was run through the local runner (7,485 slots,
4 runs, 55 counterfactual decisions, all operators, 3-step horizon):

```text
immediate positive: 32.7%   best immediate label: none 37/55
horizon positive:   67.3%   median 1,890   p90 1,920
horizon ties:       43.6%   (many ops reach the same 1,920 recovery)
best-op accuracy:   0.600 vs 0.667 majority
horizon regression: MAE 1,033.7 vs 991.7 mean, Spearman 0.033
recoverability:     acc 0.600 = majority, AUC 0.519 (chance)
```

`itc_class_mutation` is the most consistently positive operator (35.8% horizon
positive), but the state card cannot predict when it helps. The 1,920 plateau
suggests the **repair/re-descent** is doing the work, not the operator choice.
Do not train a model on 55 states. See `TRAIN-JEPA-RESULTS.md`.

## Production faculty run (Jev-style dataset)

Use the same parameters against a real faculty season, with the series action
set and a longer data-collection budget:

```text
SnapshotEnabled=true
SnapshotDirectory=<absolute path>
SnapshotEveryNIterations=10
SnapshotMinStagnation=3
SnapshotMaxStates=100
CounterfactualEnabled=true
CounterfactualOps=1,3,2,5,6,8
CounterfactualRepeats=2
CounterfactualHorizon=3
CounterfactualMaxMilliseconds=120000
RandomSeed=42
```

This is a data run, not a 60 s benchmark: set `TimeoutInSeconds` high enough
(e.g. 300–600 s) and record the actual budget in the analysis.

## Strategic (meta-controller) action dataset — v1

The micro-op dataset answers “which cheap operator?”. The strategic dataset
answers the actual meta-controller question: **where should the next block of
wall-clock budget go?**

Actions:

- `continue` — normal local-search cycle;
- `repair` — repeated destroy-repair bursts;
- `perturb` — chain-kick + bounded loss + re-descent;
- `switch_portfolio` — series ↔ ITC operator portfolio (production evidence:
  often the only positive action);
- `stop` — return best.

Enable it on top of the snapshot writer:

```text
StrategicActionsEnabled=true
CheapEvaluation=true
StrategicActionSet=continue,perturb,switch_portfolio,stop
StrategicActionBudgetMs=1500
StrategicActionRepeats=2
StrategicActionMaxStates=6
StrategicActionEveryNIterations=5
StrategicActionMinStagnation=2
StrategicActionMaxMilliseconds=90000
StrategicActionSource=best
```

`repair` is implemented but never positive in production; keep it out of the
default set. `CheapEvaluation=true` is important: it puts rule ids, cell
values, baselines, and deltas into the state-card hotspots. Single-repeat
labels are too noisy; use 2–3 repeats.

Output (per lane):

```text
snapshot-<runId>-<seq>.json          pre-state
action-decisions-<runId>.jsonl       one row per state: state card + all actions
action-transitions-<runId>.jsonl     one row per (state, action, repeat) + changed series
```

The collector only forks **complete** individuals. Operations mutate parents in
place, so `population[0]` can be a partial candidate; forking it made every
repair/perturb fail and produced all-zero labels in the first production smoke.

First production smoke (real faculty 2025-26, 3 states, 800 ms/action,
`IgnoreClassrooms=true`):

```text
switch_portfolio  +1,700 on one state (best action)
continue          +30 on one state, 0 otherwise
repair            0 or -4,120 (one attempt)
perturb           0
```

This is the expected direction: the bottleneck is the escape/portfolio
mechanism, not the choice among cheap operators.

Analyse the action dataset:

```bash
experiments/learned-search/.venv/bin/python \
  experiments/learned-search/baseline_actions.py \
  --data-dir experiments/learned-search/data \
  --decisions-pattern '**/action-decisions-*.jsonl' \
  --out experiments/learned-search/data/action-baseline.json
```

The baseline reports oracle headroom, per-action gain/time, majority,
always-continue/repair/perturb/switch/stop, random, and grouped GBDT
regressor/classifier. Gate: the regressor should beat majority and
always-repair on held-out runs before training Jev.

**Current gate (2026-11-13).** The strategic action space has real headroom,
but the learned layer is not yet robust:

- 10 cheap-eval runs (60 states, 2 repeats): k-NN k=20 mean LORO regret
  **635.0** vs always-perturb **669.5** (wins 6/10, ties 2, loses 2).
- Combined 18 runs: always-perturb **559.0**, k-NN k=10 **603.6**, GBDT
  **807.1**. The small k-NN gain does not survive heterogeneous data.
- An earlier near-perfect LORO was an evaluation leak: `choose_actions`
  tie-broke on `gain_mean` (an outcome column). It is fixed.

So: do **not** train a large Jev yet. The next hypothesis is the state
representation: rule-aware hotspot features (rule id, cell value/baseline/
delta) and a JEPA latent metric. The 10-run cheap-eval subset is a useful
positive signal, not a final result.

**Rule-aware check (latest).** With actual rule ids/values/baselines/deltas in
the state card (36 states, 2 repeats), the dominant rule is 107 (“more than 3
pairs/day”), and always-continue is the best default:

| Model | Mean LORO regret |
|---|---:|
| always-continue | **567.6** |
| always-perturb | 711.7 |
| k-NN, k=15 | 729.4 |
| GBDT | 875.6 |

The learned models still lose to the simple default. The action space has
headroom; the controller does not yet capture it.

## Strategic JEPA metric

`train_strategic_jepa.py` trains a permutation-invariant set encoder over
series, rule-hotspot, and global state tokens, with an action-conditioned
value head and an EMA-target post-state effect head. The encoder latent is used
for k-NN action selection, evaluated leave-one-run-out.

```bash
experiments/learned-search/.venv/bin/python \
  experiments/learned-search/train_strategic_jepa.py \
  --data-dir experiments/learned-search/data \
  --decisions-pattern 'production-strategic-cheap-s*/action-decisions-*.jsonl' \
  --transitions-pattern 'production-strategic-cheap-s*/action-transitions-*.jsonl' \
  --out experiments/learned-search/runs/strategic-jepa-cheap-10fold \
  --epochs 30 --d-model 64 --jepa-weight 0.5 --var-weight 0.1
```

10-run cheap-eval LORO:

| Representation | Mean regret |
|---|---:|
| full set-encoder latent, k=15 | **593.6** |
| value-only encoder | 608.7 |
| raw-feature k-NN, k=20 | 647.4 |
| always-perturb | 669.5 |
| global-only encoder | 675.8 |
| series-only encoder | 844.7 |

The full multi-view latent beats always-perturb by 11.3% and raw k-NN by 8.3%
(6 wins, 2 ties, 2 losses). The JEPA effect loss only changes one fold; the
multi-view set encoder is the active ingredient. On the rule-aware 6-run set
the same model loses to always-continue (702.1 vs 567.6), so the gain is not
universal. This is a positive pilot for the latent metric, not yet a
JEPA-specific or paper-grade result.

**20-run scale-up (final):** the 10-run gain did **not** survive.

| Model | Mean regret | Median | Wins vs continue |
|---|---:|---:|---:|
| raw-feature k-NN, k=15 | **608.8** | 359.6 | 8/20 |
| JEPA latent k-NN, k=20 | 643.7 | 365.4 | 8/20 |
| always-continue | 706.9 | 559.2 | — |
| structured JEPA latent, k=15 | 675.9 | — | — |
| structured JEPA value policy | 670.7 | — | — |

Both raw and JEPA win only 8/20 folds; median regret is slightly worse than
always-continue. The 10-run positive was outlier-driven. **No JEPA-specific
or robust gain on the current production set.** The infrastructure is reusable;
the bottleneck is the strategic state/action abstraction, not the encoder.

## Portfolio-switch decision layer

`portfolio_switch.py` narrows the decision to `stay` (`continue` on the
current portfolio) vs `switch_portfolio` (the alternative), with equal budget.

```bash
experiments/learned-search/.venv/bin/python \
  experiments/learned-search/portfolio_switch.py \
  --data-dir experiments/learned-search/data \
  --decisions-pattern 'production-strategic-cheap-s*/action-decisions-*.jsonl' \
  --relative-only --out experiments/learned-search/data/portfolio-switch-cheap20.json
```

20-run cheap-eval result:

- switch rate **15.8%**, mean switch delta **−462.3**, median −117.5,
  max +4,615; oracle headroom is real but rare.
- always-stay is best: gain vs stay **0.0**, regret 234.4.
- best high-precision learned policy: threshold 1,000 → **−2.9**;
  thresholds 0.9/2,000 never switch (tie stay).
- all other thresholds/models lose.

Rule-aware and ITC-main sets confirm: the switch wins are too rare and
high-variance for the state card to identify. The safe policy is **stay**
unless a stronger trigger or action is found.


