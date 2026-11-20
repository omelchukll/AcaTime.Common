# Runtime controller v1 — L2 safe online deviations

Status: implemented, 2026-11-14
Branch: `learned-decision-models`
Code: `Acatime.Algorithm.Genetic/Services/GeneticScheduleAlgorithmUnit.cs`,
`Acatime.Algorithm.Genetic/Diagnostics/StrategicActionRunner.cs`,
`Acatime.Algorithm.Genetic/Diagnostics/SnapshotWriter.cs`,
`Acatime.Algorithm.Genetic/Models/AlgorithmParams.cs`.

## 1. What it does

The runtime controller is the L2 rung of [JEV-JEPA-GOAL.md](JEV-JEPA-GOAL.md).
It wraps a strong base configuration (`itc4`) and, at a small number of
checkpoints, tries a strategic action on a **clone** of the current best
complete state.

The exact solver remains the executor and verifier:

1. clone the source state;
2. run one action for a fixed wall-clock budget;
3. optionally run a recovery horizon of normal search;
4. compare the best complete post-action state with the source using the exact
   score;
5. adopt the post-action state only if it is complete and beats the source by
   `RuntimeControllerMinGain`;
6. otherwise discard the clone and continue the live search.

The live search is never mutated by a losing trial. A learned policy can later
replace the action ranking; this layer guarantees that a bad proposal cannot
break feasibility or lower the verified score.

## 2. Parameters

| Parameter | Meaning | Default |
|---|---|---|
| `RuntimeControllerEnabled` | Enable the controller | `false` |
| `RuntimeControllerActionSet` | Comma-separated actions | `targeted_lns,perturb,diversify` |
| `RuntimeControllerBudgetMs` | Budget per action | `1000` |
| `RuntimeControllerRecoveryMs` | Normal-search recovery after the action | `0` |
| `RuntimeControllerMaxCheckpoints` | Maximum checkpoints per run | `3` |
| `RuntimeControllerEveryNIterations` | Iteration-modulo gate | `20` |
| `RuntimeControllerMinStagnation` | Minimum stagnation | `6` |
| `RuntimeControllerMinIntervalMs` | Minimum wall-clock spacing between checkpoints | `8000` |
| `RuntimeControllerMaxMilliseconds` | Total controller budget per run | `15000` |
| `RuntimeControllerMinGain` | Minimum exact score gain to adopt | `1` |
| `RuntimeControllerPerturbLoss` | Override perturb loss (`0` = solver) | `0` |
| `RuntimeControllerPerturbMoves` | Override perturb moves (`0` = solver) | `0` |
| `RuntimeControllerMaxRecentReward` | Only act when the recent reward sum is at most this (`-1` = off) | `-1` |
| `RuntimeControllerRecentRewardWindow` | Number of recent operations in the gate sum | `12` |

Action names are parsed by `StrategicActionParser`: `continue`, `repair`,
`targeted_lns`, `exact_sub`, `diversify`, `perturb`, `switch_portfolio`,
`series`, `itc`, `stop`.

## 3. Checkpoint scheduling

The first version triggered on stagnation alone and burned all checkpoints at
the start of the run. The current version adds `RuntimeControllerMinIntervalMs`
so checkpoints are spread across the run, e.g. at roughly 12 s, 24 s, 36 s, and
48 s of a 60 s run. The controller also skips checkpoints while ILS is active.

## 4. Decision record

When `SnapshotDirectory` is set, each checkpoint appends
`runtime-controller-<run>.jsonl`:

```json
{
  "schema_version": "0.1",
  "run_id": "runtime-diag-ctl3-L1",
  "instance_id": "13",
  "iteration": 114,
  "stagnation": 10,
  "score_before": 154310,
  "best_before": 154310,
  "elapsed_ms": 8120,
  "remaining_ms": 21880,
  "outcomes": [
    {"action": {"type": "targeted_lns", "budget_ms": 1000},
     "score_after": 154330, "recovery_after": 154330,
     "best_score": 154330, "gain": 20, "time_ms": 301,
     "recovery_time_ms": 0, "complete": true}
  ],
  "adopted_action": "targeted_lns",
  "adopted_score": 154330,
  "gain": 20,
  "time_ms": 1604
}
```

The record is an online analogue of the counterfactual strategic decision and
can be used to train a gate/ranker later.

## 5. Data collection mode

For offline training, use `StrategicActionsEnabled=true` with the same action
set and recovery horizon. The strategic collector runs the actions on clones,
writes `action-decisions-*.jsonl`, and **does not adopt** anything. This gives
paired `continue`/`perturb`/`targeted_lns` labels at late checkpoints.

`StrategicActionMinIntervalMs` was added for this purpose: it spaces the
counterfactual states across the run instead of taking them all at the first
stagnation.

## 6. What we measured

Production faculty, 60 s, `itc4` base, `IgnoreClassrooms=true`,
`CheapEvaluation=true`, fixed action budget 1 s and recovery 2 s unless noted.
All numbers are exact solver scores; higher is better.

### Late single checkpoint — perturb

12 runs with a single checkpoint at ~40 s:

| Policy | Mean | Median | Best |
|---|---:|---:|---:|
| `itc4` | 167,558 | 168,595 | 175,240 |
| `itc4` + late `perturb` | **170,185** | 169,325 | 182,690 |

The controller was **+1.6%** on mean and **+4.2%** on best, but the variance is
large. A separate late-`continue` batch did not confirm a robust mean shift.

### Late single checkpoint — continue / exact / LNS

| Policy | Runs | Mean | Comment |
|---|---:|---:|---|
| `itc4` | 6 | 170,168 | baseline batch |
| `itc4` + late `continue` | 6 | **173,688** | best in this batch |
| `itc4` + late `perturb` | 6 | 169,558 | neutral |
| `itc4` | 4 | 170,735 | baseline batch |
| `itc4` + late `exact_sub` | 4 | 170,718 | neutral |
| `itc4` + late `targeted_lns` | 4 | 172,492 | +1.0%, high variance |

A 16-run combined check of late `continue` was **170,593 vs 171,416** for
`itc4` (−0.5%): the positive batch did not survive.

### Gain threshold

Requiring a larger verified gain before adoption (`MinGain=1000` or `3000`)
did **not** improve the result. The bad tail is not caused only by +1/+100
adoptions.

### What the actions actually find

At late checkpoints the actions frequently return the source unchanged. When
they do improve, the gains are usually small (+20, +50, +120); the large final
scores come from the post-adoption trajectory, not from the immediate action
gain. The controller can change the basin, but it cannot reliably predict
whether that basin will be better.

### The Jev trajectory gate

The first learned gate uses a trajectory feature, not the static state card:
**perturb only when the last 12 operations produced zero reward** (i.e., the
base search is not currently improving). The collector measured paired
`continue`/`perturb` outcomes at 60 late checkpoints from 20 independent 60 s
runs.

| Policy | Mean recovery gain | vs continue |
|---|---:|---:|
| always continue | 790.2 | 0.0 |
| always perturb | 891.5 | +101.3 |
| **zero-recent-reward gate** | **1,001.8** | **+211.7** |
| oracle | 1,551.0 | +760.8 |

The gate chooses perturb on 83% of states and captures ~28% of the oracle
headroom under leave-one-run-out. A learned HGB/RF regressor was worse than the
simple gate on this 60-state dataset (best learned variant +55.5), so the
trajectory rule is the current Jev policy.

Online, on top of `itc4` with its own ILS, the gate was **neutral**
(169,473 vs 169,293 mean over 10 runs, +0.1%; best 185,070 vs 178,400). The
reason is structural: `itc4` already contains a hand-coded perturbation/ILS
escape, so the controller's `perturb` is mostly duplicative. Removing ILS made
the base worse (164,833 vs 170,459 over 10 runs), and adding the gate to the
no-ILS base also did not recover it (171,282 mean in a 6-run check).

This is the key L2 lesson: **the gate can find a real offline signal, but the
learned action must be non-redundant with the base solver's hand-coded
heuristics.** The next experiment is a three-action gate (`continue`,
`perturb`, `targeted_lns`) to see whether a stronger, less redundant action can
survive online.

### Three-action gate — targeted LNS

The three-action checkpoint dataset (60 states, 20 runs) measures `continue`,
`perturb`, and `targeted_lns` with 1 s action + 2 s recovery:

| Action | Mean recovery gain | Best |
|---|---:|---:|
| `continue` | 1,085.0 | 10,930 |
| `perturb` | 894.3 | 17,800 |
| `targeted_lns` | 1,173.5 | 10,770 |
| oracle | 2,765.5 | — |

The best simple policy is **`targeted_lns` only when the last 12 operations
produced zero reward**:

| Policy | Mean gain | vs continue |
|---|---:|---:|
| always continue | 1,085.0 | 0.0 |
| always LNS | 1,173.5 | +88.5 |
| **zero-reward LNS gate** | **1,205.5** | **+120.5** |
| ridge multi-action gate | 1,457.7 | +372.7 |

The ridge gate is better offline but uses many raw features and is not a
portable rule; the simple trajectory gate is the current Jev policy. On a
combined 20-run online A/B at 60 s:

| Policy | Runs | Mean | Median | Best |
|---|---:|---:|---:|---:|
| `itc4` | 20 | 167,992 | 167,620 | 179,440 |
| `itc4` + zero-reward LNS gate | 20 | **169,631** | **169,400** | **191,130** |

The 20-run A/B looked positive: `itc4` **167,992** vs gate **169,631**
(+1.0% mean, +1.1% median, +6.5% best). However, the 40-run confirmation did
not survive:

| Policy | Runs | Mean | Median | Best |
|---|---:|---:|---:|---:|
| `itc4` | 40 | 168,996 | 168,070 | 187,730 |
| `itc4` + zero-reward LNS gate | 40 | 168,542 | 167,510 | 191,130 |

The combined difference is **−0.3% mean / −0.6% median**, with bootstrap 95% CI
**−3.5k to +2.6k** and permutation p≈0.61. The 8-run +3.1% batch was noise.
The gate is **neutral, not a deployable win**.

**Mechanism caveat:** the controller triggers at stagnation 10, while the base
ILS triggers at stagnation 12. The gate can therefore preempt a late ILS
episode with LNS; the neutral average suggests this trade is not reliably
better. An ablation with `MinStagnation=12` (ILS-first) would be the next
mechanism check, but it is not worth scaling until a stronger action exists.


## 7. Conclusion

The L2 execution layer works: it is safe, exact-verified, and records useful
data. The first fixed policies and the trajectory-gated LNS policy are
**neutral/slightly positive, not robust**. The 40-run LNS gate confirmation is
−0.3% mean (CI includes zero). The bottleneck is the same as in L3:

- the action's absolute value over `continue` is small;
- the action cost is comparable to the expected gain;
- the rare wins are high-variance and not identifiable from the current state
  card alone;
- the base solver's hand-coded ILS already fills the escape role for perturb.

Do not scale this into a large learned runtime controller. The next move is a
**stronger repair primitive (L3b)** — CP-SAT/ILP reinsertion, ejection chains,
or room-aware repair — not a bigger policy model. The first L3 candidate
generator was tried and failed the headroom gate (`L3-ACTION-GENERATOR.md`).
The configuration portfolio remains the strongest validated lever.

## 8. Configuration baseline

The runtime controller is layered on `itc4`. The configuration itself remains
the strongest validated lever. Across all 60 s production runs recorded in
this folder (71 `itc4` runs from multiple experiment batches, not a single
controlled block):

| Config | Runs | Mean | Median | Max |
|---|---:|---:|---:|---:|
| `series-default` | 4 | 152,440 | 152,440 | 152,440 |
| `itc4` | 71 | **169,769** | 169,410 | 192,570 |

`itc4` is **+11.4%** on mean and **+11.1%** on median over `series-default`.
This is the current production recommendation and the base on which the runtime
controller is tested. The controller must beat this base, not `series-default`,
to count as a win.

## 9. Reproduce

```bash
# Safe runtime controller, late perturb checkpoint
dotnet run --project itc2019-benchmark/runner -c Release --no-build -- \
  benchmark-results/cheapeval-bench-20260830/api-scheduledata.json \
  experiments/learned-search/data/runtime-diag-late1 genetic \
  MaxIterations=1 TimeoutInSeconds=60 ResultsCount=1 InitialPopulationSize=1 \
  GeneticIterations=100000 IgnoreClassrooms=true Adapter=itc ExtraItcOperators=4 \
  CheapEvaluation=true RuntimeControllerEnabled=true \
  RuntimeControllerActionSet=perturb RuntimeControllerBudgetMs=2000 \
  RuntimeControllerMaxCheckpoints=1 RuntimeControllerEveryNIterations=1 \
  RuntimeControllerMinStagnation=10 RuntimeControllerMinIntervalMs=40000 \
  RuntimeControllerMaxMilliseconds=6000 RuntimeControllerRecoveryMs=3000 \
  SnapshotDirectory="$PWD/experiments/learned-search/data/runtime-diag-late1" \
  SnapshotRunId=runtime-diag-late1

# Online trajectory-gated targeted LNS
dotnet run --project itc2019-benchmark/runner -c Release --no-build -- \
  benchmark-results/cheapeval-bench-20260830/api-scheduledata.json \
  experiments/learned-search/data/runtime-gate-lns genetic \
  MaxIterations=1 TimeoutInSeconds=60 ResultsCount=1 InitialPopulationSize=1 \
  GeneticIterations=100000 IgnoreClassrooms=true Adapter=itc ExtraItcOperators=4 \
  CheapEvaluation=true RuntimeControllerEnabled=true \
  RuntimeControllerActionSet=targeted_lns RuntimeControllerBudgetMs=1000 \
  RuntimeControllerMaxCheckpoints=3 RuntimeControllerEveryNIterations=1 \
  RuntimeControllerMinStagnation=10 RuntimeControllerMinIntervalMs=15000 \
  RuntimeControllerMaxMilliseconds=16000 RuntimeControllerRecoveryMs=2000 \
  RuntimeControllerMaxRecentReward=0 RuntimeControllerRecentRewardWindow=12

# Collect late-checkpoint counterfactuals
experiments/learned-search/.venv/bin/python \
  experiments/learned-search/collect_checkpoints.py \
  --runs 20 --workers 4 --timeout 60 --checkpoints 3 --interval-ms 15000

# Evaluate a gate
experiments/learned-search/.venv/bin/python \
  experiments/learned-search/runtime_gate.py \
  --root experiments/learned-search/data/runtime-checkpoints \
  --out experiments/learned-search/data/runtime-gate.json
```
