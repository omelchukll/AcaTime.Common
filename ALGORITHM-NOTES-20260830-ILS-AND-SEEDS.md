# 2026-08-30 (evening) — ILS experiment + worse-seeds off

Session log (post [cheap-eval integration](ALGORITHM-NOTES-20260830-CHEAP-EVAL.md)).

## What was built

**ILS skeleton** (plans §6 item 1) — implemented in `GeneticScheduleAlgorithmUnit.Run`:
- **Frozen best**: `best` = clone snapshot updated on every improvement; final result always extracted from `best` (was `population[0]`), `AcceptedDeltaEvents` from `best.DeltaEvents`.
- **ILS episodes**: after `IlsStagnationLimit` non-improving iterations (main lane only), the working incumbent is perturbed (`TryPerturb`) and becomes the search base for `IlsRepairIterations`; success (≥ best) exits the episode early, budget exhaustion restores best (`clone()` + explicit `currentEstimation` — `clone()` does NOT copy it).
- Params: `IlsStagnationLimit` (0 = off), `IlsRepairIterations`, `IlsKickSeriesCount` — parse defaults 12/20/2 + whitelist descriptors.
- New `Individual.TryPerturb(seriesCount, maxMs, attempts, maxAcceptedLoss)`: destroy N related series (reuses `TryDestroyRepairOnce`) + re-place each at a **random valid domain** (`TryAssignSeries(..., randomized: true)` = Fisher-Yates shuffle before first-fit scan). Accepts only complete candidates within `DestroyRepairMaxAcceptedLoss`. The destroy-repair OP itself stays deterministic.
- **Empty-population guard** after the `< baseEstimate` filter (restore from best).

## Bugs found on the way

1. **Pre-existing aliasing hazard (fixed, important):** `Individual.SwapTeacherSubjects` *deliberately keeps a worse swapped state in place* ("популяція просто потім видалиться" — throwaway assumption) and ops mutate `population[j]` members in place. Any code holding a reference to a population member (old result block used `population[0]`, kick search, my first `best = population[0]`) gets corrupted state → `IsComplete` fails → result null. **`best` is now a clone snapshot on every improvement** — this also fixes a pre-existing inconsistency where the result block used `population[0]`'s slots with `prevEstimate`'s number.
2. **My bug:** `Math.Max(1, IlsStagnationLimit)` broke the `0 = off` convention → ILS fired every stagnant iteration (30 episodes/run). Fixed: `Parameters.IlsStagnationLimit > 0 &&`.
3. `Kick` (random whole-series swaps) is **unusable as an ILS perturbation**: lands −33k…−95k; 26/27 episodes sat dead at the same score for the full budget.

## Results (60s test, season 13)

| Batch | Config | Mean delta | Comparable | Notes |
|---|---|---|---|---|
| `195809` | ILS + Kick(2) perturbation | +785 | 4/5 (1 stuck) | perturbation too deep (−50k..−90k cliffs) |
| `201623` | ILS + TryPerturb (≤3000 bound) | +834 | 5/5 | perturbation too shallow: mostly **score-twins** (loss=0) or "не знайдено" |
| `202438` | (intended ILS-off control) | +1403 | 3/5 (2 stuck) | **contaminated** by the `Max(1,·)` bug — ILS still fired ~30×/run |
| `203441` | clean smoke, ILS off | +180 | 1/1 | 0 ILS lines, 95 it, `Population seeds: 1/3` ✓ |

**Conclusion: ILS is mechanically correct but disabled (`IlsStagnationLimit: 0`).** The skeleton waits for a real perturbation primitive: with current ops, a perturbation is either a score-twin (wasted episode) or a cliff (unrecoverable). The missing −500…−3000 *genuinely different* basins need a **bounded 2-series relocation op** — same family as plans §6 item 4 (wider swaps).

**Strong evidence for wider swaps (§6 item 4):** in `195809` run-2, a random 2-series swap (inside `Kick`) found **+19130** where 12 consecutive greedy 1-series iterations had found *nothing*. The 2-series neighborhood contains wins unreachable by current mutation ops.

## Worse-seeds feature OFF (user decision)

`PopulationBranchMinimumScoreRatio: 0.85 → 1.0`, `PopulationBranches: 2 → 1` — only the best Default schedule becomes a lane ("Population seeds: 1/3" in logs). Rationale: short worse-seed branches never produced meaningful wins and consumed wall-clock. Re-enable by restoring both keys.

Also noted (not chased): best-seed `Fitness` (e.g. 164628) ≠ Default saved score (193680) — the lane re-estimates the genome to the exact Default score at start, so seeding is correct; `Fitness` semantics for Default genomes remain unclear (candidate for a future look).

## Benchmark practice

- **Smoke check** ("does it work"): `./run-genetic-benchmark.sh 1` (~80s). Verify: exit 0, `Genetic=<score>`, no `ILS:` lines (if off), `Population seeds: 1/3`, ~100+ iterations.
- **Comparisons**: 5+ runs (documented noise ±500 @5 runs).

## Config state (end of session)

`CheapEvaluation: true`, `GeneticIterations: 2000`, `PopulationBranches: 1`, `PopulationBranchMinimumScoreRatio: 1.0`, `IlsStagnationLimit: 0` (ILS built, off), rest as per cheap-eval doc §6. Rollback: restore `ratio: 0.85`, `branches: 2` for seeds; `IlsStagnationLimit: 12` to re-enable ILS.

## ILS v2 (chain-kick) — built and tested the same evening: negative result, parked

**Context.** The plateau measurement on dev-mode logs (`OP:… reward:` lines) showed 97-98% of
iterations with zero reward and 96-97% of wall time spent on them (longest streak 226). The doc's
conclusion above ("skeleton waits for a bounded 2-series relocation primitive") pointed exactly at
chain-relocate — so the skeleton got its primitive.

**Implementation** (~60 lines):
- `Individual.TryChainCore(maxMs, lossBudget, requireImprovement)` — shared core refactored from
  `TryChainRelocateOnce` (identical behavior in improvement mode); perturb mode accepts
  `res >= before - lossBudget` and A-only placements.
- `Individual.TryChainPerturb(maxMs, lossBudget, moves)` — up to `moves` stacked relocations,
  cumulative loss capped by `lossBudget` (rejects any move that overruns the budget).
- Unit trigger unchanged; `IlsChainKickLoss > 0` selects chain-kick over old `TryPerturb`.
- Params: `IlsChainKickLoss` (0 = old mode), `IlsChainKickMoves` (default 1) — property + parse +
  whitelist descriptors.

**A/B (dev mode, 30s genetic, 5v5; delta noise is high — weak 1-seed baselines):**

| Batch | Config | Mean delta | Episodes | New bests from episodes |
|---|---|---|---|---|
| `20260830-223007` | ILS off (control) | **+14944** | 0 | — |
| `20260830-222633` | v2: 1 move, stag 40 | +10182 | ~8/run | **0 / 41** |
| `20260830-223534` | v2.1: 3 moves, stag 60 | +12388 | ~3/run | **1 / 14** |

**What worked:** perturbation is genuinely bounded now (kick losses 0-2340 vs v1's −50k..−90k
cliffs); rollbacks are clean; best-of-run protection held throughout.

**What didn't:** episodes almost never produce a new best. They either climb back to the same level
(recovery-to-same ≈ 25-50% at stag 40) or roll back — a single (or ×3) series relocation lands in a
basin whose descent leads back home. The ~10-20% of iteration budget spent on kick+repair episodes
buys nothing measurable in this regime.

**Verdict: parked (`IlsStagnationLimit: 0`).** Machinery kept dormant — `IlsChainKickLoss: 3000`,
`IlsChainKickMoves: 3` in appsettings; re-enable = set `IlsStagnationLimit` > 0.
**Open question worth one future test:** the 60s/3-seed regime doubles the re-descent runway
(~1360 iterations vs ~780) — if episodes still yield zero new bests there, the basin structure
itself (not the budget) is the blocker and ILS can be retired for good.

## Directed chain-relocate — built, failed 3×, reverted to random (same evening)

**Idea:** chain is the strongest op but blind (random A, first-improvement acceptance). Apply the
TryBestDomainMutation tournament pattern: scan (A × domain × B) combos on the original
(self-restoring, zero clones during scan), keep the BEST delta, apply the winner to one clone.

**What was built:** `TryChainRelocate(maxMs, maxTrials)` tournament (winner re-apply on clone,
`TryChainRelocateRandom` = legacy path), `ChainDirected` param, and two engine-side keeps:
- **`ScanVerifyGuard` / `BeginTransientScan`** — suppress `VerifyAll` during transient scan states.
  Without it, the chain scan's transient states fail verification → `TryHeal` fails → rules die
  permanently → fallback storm (`fullRuns=16619, total=14.5s`, iterations collapsed to 158).
- **Deferred verify** — the counter counts ALL estimates but fires only on the first non-suppressed
  one (scans monopolize Estimate; "every 40th" would otherwise never fire — `verify=0` run
  20260830-225157). This guard pair is a NET KEEP: residual decomposition losses dropped 6-9 → 4/run.

**Failure timeline (dev mode):**
| Batch | Change | Result |
|---|---|---|
| `20260830-230242` | tournament, 8 A's pressure-ordered, caps | mean **+2095** vs control +14944; `chainWins=0` in 4/5 runs; losses 15-26, heals=0; run 3 below Default |
| `20260830-231601` | + engine settle before winner re-apply | Genetic below Default again |
| `20260830-231715` | reverted `ChainDirected: false` | **+47520 (29.5%) — best delta ever**; 4 chain wins, 4 losses, 711 it. |

**Root cause understanding (not fully fixed):** the scan drives ONE cheap-engine through ~64
series-move transitions per op call; winner clones inherit mid-transition (stale-cell) engine states
→ winner `Estimate()` gate reads wrong → rejects everything. Elevated rule losses suggest the
transition bookkeeping also degrades under this estimate/undo ratio. The clone-isolated flows
(random chain, destroy-repair) never hit this because each attempt dies with its clone.

**Verdict: dormant (`ChainDirected: false`).** A future attempt needs engine-level scan support:
per-trial engine state snapshot/restore, or trial-scoped engines. The 5v5 A/B of the tournament
itself (win-rate/cost economics) never got a fair test — the engine corruption dominated everything.
