# Phase 0 — first dataset and the `tg-spr18` negative result

Date: 2026-11-13
Branch: `learned-decision-models`
Scope: C# snapshot writer + counterfactual fork harness + Python baseline.

## What was built

- `AcaTime.Algorithm.Genetic/Diagnostics/SnapshotWriter.cs`
  - `instance-<runId>.json` — static instance/series metadata, written once.
  - `snapshot-<runId>-<seq>.json` — dynamic state: score, stagnation, series
    assignment/domain/heat/conflict degree, hotspots, recent operations.
  - `decisions-<runId>.jsonl` — one row per snapshot with per-operator
    counterfactual gains and labels.
  - `transitions-<runId>.jsonl` — one row per `(snapshot, operator)` with the
    score delta and changed series.
- Parameters (off by default): `SnapshotEnabled`, `SnapshotDirectory`,
  `SnapshotRunId`, `SnapshotEveryNIterations`, `SnapshotMinStagnation`,
  `SnapshotMaxStates`, `CounterfactualEnabled`, `CounterfactualOps`,
  `CounterfactualRepeats`, `CounterfactualHorizon`,
  `CounterfactualMaxMilliseconds`, `RandomSeed`.
- `Individual.ReseedRandom` for reproducible forks; `GetHotspotDetails` for
  weighted cheap-eval hotspots; structural fallback when the generated scripts
  are not cell-decomposable.
- `experiments/learned-search/baseline.py` — state-card baseline, grouped by
  run, with oracle-gap and per-operator gain stats.

Production behaviour is unchanged when `SnapshotEnabled=false`; the build is
clean (0 errors).

## What was run

`tg-spr18`, seed 23,148 (`seed-23148-run.json`), ITC adapter, `CheapEvaluation=true`,
30 s data budget, snapshots at stagnation ≥ 10, `CounterfactualHorizon=3`.

Two action sets were tested:

- ITC operators: `9,10,11` (`itc_class_mutation`,
  `itc_double_class_mutation`, `itc_evict_chain`).
- Series operators: `1,3,2,5,6,8` (`long_mutation`, `short_mutation`, `swap`,
  `destroy_repair`, `chain`, `hotspot_relocate`).

Additional controls: 5 repeats per operator; horizon 3; and a two-island
configuration (`IntraBranchPopulationSize=2`, `CounterfactualSource=all`) to
check whether a worse lineage has headroom.

## Result

**All counterfactual gains were 0.**

- ITC ops: 5 snapshots, 15 decisions, `best_gain=0`, `best_horizon_gain=0`.
- Series ops: 1 snapshot, 6 decisions, every gain 0.
- With `CounterfactualRepeats=5`, all 15 repeat outcomes were still 0.
- With two islands and `CounterfactualSource=all`, both `P0` and `P1` were
  identical at each sampled state and all gains were 0.
- The `tg-spr18` search sits at ~979.9k–981.5k internal score on this seed. The
  structural hotspots are identical across snapshots (`21:91`, `111:206`,
  `112:207`, …), i.e. the state is not moving.
- `CheapEvaluation` built, but the ITC generated scripts are not
  cell-decomposable; hotspot source is `structural` (dense + constrained
  series), not `cheap_eval`.

The Python baseline correctly reports:

```text
records: 1  runs: 1
best_gain (horizon): mean=0.0 median=0.0 p90=0.0 positive=0.0%
immediate: positive=0.0% | horizon: positive=0.0%
model: skipped (single class — no operator-selection headroom)
```

## Interpretation

This is a **clean negative result for the best-state fork**, not a proof that
the operators are useless everywhere:

1. The snapshot/fork/JSON/baseline plumbing works end-to-end.
2. On this instance and seed, the **best state** (`population[0]`) has no
   immediate or 3-step headroom. A Jev-style selector trained only on this
   state distribution would learn `none` for every row.
3. The main loop still improved from 979,872 to ~981,500. The two-island test
   did not reveal a divergent worse lineage at the sampled points; the
   improvement most likely came from a **rare stochastic move** that the
   fixed-seed fork under-samples, or from a state between snapshots.
4. With only 1–5 repeats, the fork cannot estimate a move whose success
   probability is ~1/100. The main loop's 400 iterations can find it; 3×5 fork
   trials often cannot.
5. Either way, the missing capability is not "pick a better existing operator
   from the best state"; it is a **neighborhood that can accept a loss and
   recover** (destroy/repair, ejection chains, group-aware LNS). That matches
   the earlier finding that random destroy-repair fails and that the Python LNS
   is the effective escape.

### Harness caveat to fix next

The fork source is `population[0]` (best). The main loop applies operators to
every lineage. Before drawing a final conclusion, add one of:

- **per-lineage snapshots** (`SnapshotAllLineages=true`), capturing each
  `population[j]` with its own stagnation counter; or
- a **`CounterfactualSource`** parameter (best / worst / random lineage / all),
  so we can compare headroom across the pool.

Also raise `CounterfactualRepeats` to 5–10 for the real dataset, or use the
actual main-loop op outcome as a labelled sample instead of only forked moves.

## Python LNS collector — the action space with signal

`collect_lns.py` was added and run on `tg-spr18` from the 23,148 seed
(5,000 transitions, seed 3, group ruin 0.5):

```text
accepted=2.0% best_improved=0.2% failed_repair=9.2%
delta: mean=+140.25 (cost increase) median=0.00 p90=256.00
improved (cost decreased)=0.4%  worsened=11.3%  zero=88.3%
group    n=2484  improved=0.5%  worsened=21.3%  mean_delta=+274.96  ruin=20.7
random   n=2516  improved=0.3%  worsened=1.5%   mean_delta=+7.25    ruin=7.0
multi-action oracle gap: mean=331.4  chosen-best=66.4%
proxy: 20128 -> 17476 (lower is better)
```

Interpretation:

- The LNS action space has **real but sparse** signal: only 0.4% of transitions
  decrease the cost. That is still far better than the C# GA operator set,
  where every counterfactual gain was 0.
- Group ruin is **exploratory**, not better on average: it worsens 21.3% of the
  time (mean +275) vs random 1.5% (mean +7), while improving only slightly more
  often (0.5% vs 0.3%). This is exactly the kind of state-dependent trade-off a
  selector can learn.
- The multi-action oracle gap is meaningful: when a state is revisited, the
  chosen action is the best only ~66% of the time, with a mean gap of ~331 cost
  units. That is the target for a JEPA ranker.
- The dataset is still on-policy. Counterfactual forks are implemented and
  write `counterfactual-*.jsonl`; a 20-record smoke found 0 improving, 2
  worsening, 18 zero, 15% failed repair. Increase states/alternatives before
  drawing conclusions.
- The LNS proxy excludes rooms. The raw solution has `room=None` and the official
  scorer rejects it with `no-room`; a 30 s `roomsearch` left 9 collisions, and a
  60 s joint `solve.py` left 1. The 17,476 proxy is **not** an official score.
  Add a room-aware objective / roomfeedback before room-heavy claims.

Artifacts:

- `experiments/learned-search/data/lns-tg-spr18/`
  (`instance-*.json`, `transitions-*.jsonl`, `summary-*.json`, `report.json`).
- `experiments/learned-search/data/lns-smoke*` for the small runs.

## Counterfactual dataset and quick retrain

`collect_cf_sweep.py`, 8 seeds on `tg-spr18`, `--counterfactual-k 8
--counterfactual-every 10 --noise 0.1`:

```text
counterfactual records: 32,000
runs: 8
unique states: 1,183
actions/state: mean 27.0, median 16, max 264
delta: mean +126.4  improved 2.1%  worsened 12.4%  zero 85.6%
multi-action oracle gap: mean 349.2  p90 1,140  chosen-best 57.3%
group: improved 3.4%  worsened 23.8%  mean +250.9
random: improved 0.7%  worsened 1.1%  mean +3.5
```

Quick retrain on 12,000 records (98 test states, 35 improving), 2 epochs:

| Model | MAE | top-1 | regret | improving top-1 |
|---|---:|---:|---:|---:|
| JEPA | 200.34 | 0.653 | 225.8 | 0.057 |
| Strategy | 236.46 | 0.663 | 218.2 | 0.057 |
| Linear | 255.50 | 0.643 | 220.7 | 0.000 |
| Mean | 267.71 | 0.602 | 285.7 | 0.171* |
| Random | — | 0.587 | 328.9 | 0.127 |

\* Constant predictor; ranking is determined by row order, not skill. Compare
to the random expectation.

Counterfactual data increased the number of states and actions per state, but
the model is still **below random** on the improving actions. More data alone
does not solve the ranking problem; the next lever is candidate-level action
proposal + relation-aware features + hard-negative/listwise objectives.

## MPS training stack — verified

`smoke_mps.py` ran on the 16 GB M1 Pro:

```text
torch=2.15.0 device=mps mps=True
[JEPA] 5,234 tokens/s  mem=16 MB
[JEV]  4,151 tokens/s  mem=2 MB
SMOKE OK
```

This validates PyTorch/MPS, a slot-transformer JEPA with an EMA target, and a
GPT-2+LoRA+decision-head path. Caveat: MPS SDPA does not support dropout in this
version, so the first real runs use `dropout=0.0`; GPT-2 LoRA hits the `Conv1D`
`fan_in_fan_out` warning, so prefer Qwen/Llama-style models for the real Jev
fine-tune.

## First JEPA training run

5,000 LNS transitions, group split 60/40 (14 test states), d=128, 4 layers,
5 epochs, MPS, ranking loss 0.5.

| Model | MAE | Spearman | top-1 | regret | improving top-1 |
|---|---:|---:|---:|---:|---:|
| JEPA | 160.15 | 0.402 | 0.500 | 317.7 | 0.000 |
| Supervised | 155.30 | 0.390 | 0.500 | 317.7 | 0.000 |
| Strategy mean | 226.77 | 0.310 | 0.643 | 290.6 | 0.286 |
| Linear | 239.57 | 0.350 | 0.643 | 290.6 | 0.286 |

The neural models predict deltas better than the baselines, but **the simple
strategy baseline picks the best action more often**; neither neural model finds
the rare improving action on the 7 improving test states. JEPA does not help yet
under the same protocol. This is the core Phase-2 finding: **point prediction is
not action ranking**. See `TRAIN-JEPA-RESULTS.md` for the full analysis.

## Next steps

1. **Jev-style dataset from production faculty runs.** The GA improves scores
   there (+22–81% in the 17-run evidence), so some stagnation states should have
   non-zero operator gains. Use `CounterfactualOps=1,3,2,5,6,8`,
   `CounterfactualHorizon=3`, `SnapshotMaxStates=100`, 300–600 s data budget.
2. **JEPA-style dataset from Python LNS.** Done: `collect_lns.py` +
   `schedule_schema.py` + `lns_report.py`. The next collector upgrade is
   **counterfactual ruin forks** (same state, several alternative ruin sets) so
   Jev-style labels are not just on-policy imitation.
3. **Room-aware LNS.** The current proxy excludes rooms; the raw solution is
   `no-room` for the official scorer. Add the room penalty/collision term
   (or run roomfeedback/roomopt inside the loop) before room-heavy claims.
4. **Longer horizon / full repair rollout.** Three quick-improvement steps were
   not enough for the C# ops. For destroy/repair, evaluate the operator after a
   full repair budget (e.g. 200–800 ms), not after 3 light mutations.
5. **Start the first real training run.** MPS is verified; the LNS dataset has
   sparse but non-zero signal. Build `train_jepa.py` on the 5,000 transitions:
   predict normalized delta, evaluate top-k ranking on held-out runs, then use
   the value head to rank destroy sets at fixed wall-clock.
6. **Then** fine-tune a 322M–0.8B open decision model (`train_jev.py`) on the
   production-faculty / counterfactual data. The Phase-0 gate says: no model
   training until the oracle gap is non-zero on the target dataset — the LNS
   action space now passes that gate.

## Artifacts

- `experiments/learned-search/STRATEGY.md` — long-term Jev-JEPA roadmap.
- `experiments/learned-search/schedule_schema.py` — shared transition schema.
- `experiments/learned-search/collect_lns.py` — instrumented LNS collector.
- `experiments/learned-search/lns_report.py` — dataset quality/oracle-gap report.
- `experiments/learned-search/data/lns-tg-spr18/` — 5,000 transitions, report.
- `experiments/learned-search/data/smoke4` — ITC ops, structural hotspots.
- `experiments/learned-search/data/smoke5` — series ops, all gains 0.
- `experiments/learned-search/data/smoke6` — horizon 3, all gains 0.
- `itc2019-benchmark/out/tg-spr18/snapshot-smoke{4,5,6}/` — runner outputs.
