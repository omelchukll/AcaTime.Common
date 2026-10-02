# ALGORITHM NOTES — AcaTime.Algorithm.Genetic

> **Convention:** this file is the living **index** (goal, methodology, current config, full log).
> Each future observation/experiment session gets its **own dated file**: `ALGORITHM-NOTES-YYYYMMDD.md`
> (e.g. `ALGORITHM-NOTES-20260902.md`) and is linked from the log table below.
> Never rewrite old entries — append new docs.
>
> Session history: **[2026-08-30](#log)** (this document) — Step 1 fixes, 60s benchmark, portfolio rebalance + destroy-repair escape, param-whitelist bug, repair diagnostics.
> Research: **[2026-08-30 — Cheap (delta) evaluation feasibility](ALGORITHM-NOTES-20260830-CHEAP-EVAL.md)** — black-box decomposition-family search with runtime verification; proven on 2 seasons (6/6 rules, ~10× per candidate, exact); **integrated + validated in production** (see §6 of that doc, incl. post-integration profiling and next levers).
> Session log: **[2026-08-31 — ПОВНА АНАЛІТИКА 3 днів](ALGORITHM-NOTES-20260831-ANALYTICS.md)** — як ~50 → ~4800 ops (×6 механізмів: cheap-eval, COW, drift fix, Server GC, паралелізм) і ~+1-4k → +44-52k (chain 3/8, hotspot targeting, ген-HGT +7386, parallel lineages); 10 зафальшивлених напрямків з уроками; 6 правил дизайну. **[2026-08-31 night — islands + HGT](ALGORITHM-NOTES-20260831-ISLANDS-HGT.md)** — Phase 1 pool (neutral), Phase 2 delta-HGT (falsified 0.0%), gene-block HGT (attribution +7386 ✓), parallel lineages (+17%), узагальнення на unseen сезоні (+106-445%).
> **[2026-08-30 evening — ILS experiment + worse-seeds off](ALGORITHM-NOTES-20260830-ILS-AND-SEEDS.md)** — ILS skeleton built then disabled (perturbation primitive missing); worse-seeds lanes off; benchmark smoke-vs-comparison practice. **Late additions (same doc):** ILS v2 chain-kick (built, A/B'd, no benefit → parked); directed chain-relocate (built, failed 3× on engine stale-cell corruption → dormant; its **ScanVerifyGuard + deferred verify** are net keeps — residual decomposition losses 6-9 → 4/run). **Session finale: reference regime re-verified (`20260830-232516`): mean +18154, 5/5, worst +11240 > old record +15130 — ~4-15× above historical 5-run means. Chain share bake-off (`20260830-233517`): 3/8 слотів → mean +29108 (найкращий score взагалі 245720). Clone rebuild micro-opt: indexes 12.1→7.0s (COW для assigned-index неможливий — трекери пер-індивідуальні). Проба конвергенції (20260831): кап 2000 був капом → піднято до 4000; справжні 120s = **+41610 — новий рекорд**, 2942 ітерації, win на #2884/2942 — ландшафт далекий від збіжності.**
> Session log: **[2026-08-30 late — chain-relocate op](ALGORITHM-NOTES-20260830-CHAIN-RELOCATE.md)** — wider swap neighborhood built (plan #4): solo test +3890; mixed cycle now 2:2:1:1:2; mean-effect bake-off parked. **Same-session throughput batch:** profiling instrumentation (PROFILING ms + CHEAP-PROFILING), tournament clone elision, **COW domain collections** (clone 52s → 13.6s, iterations 198 → 894), then **the clone-mid-dirty drift bug found and fixed + VerifyAll self-heal** (fallback cost 42.4s → 0.03s, iterations → 1361). Per-run iteration trajectory today: 50 → 120 → 200 → 894 → **1361**.

---

## 1. Goal

Beat the Default algorithm's schedule score consistently and meaningfully within a **60-second** budget, so the approach can later be expanded (longer budgets, bigger faculties).

The "genetic" algorithm is actually a **memetic / ILS-style post-optimizer**: it seeds a population from N independent Default-algorithm runs, then improves the best seed with mutation/swap/destroy-repair operations (local search is the main driver; HGT/delta-transfer exist but have never paid off — see findings).

## 2. Benchmark methodology

- Script: `./run-genetic-benchmark.sh <runs>` → writes `benchmark-results/<timestamp>/summary.csv` + per-run logs.
- Both scores come from **one run**: `Default` = best of the 3 initial Default seeds (each capped at `TimeoutInSeconds × parallelism / InitialPopulationSize` sec); `Genetic` = best improved result (only reported if strictly better than the seed).
- Scores are parsed from log lines `Збереження розкладу Default/Genetic з <N> балами`.
- **Caveat:** Default seed variance is huge (observed spread up to ~15% between seeds in one run), so **5-run means are noisy** — differences under ~±500 mean delta are not resolvable with 5 runs. Use 10–15 runs for bake-offs.
- Rules (estimation scripts) are user-defined C# scripts (Roslyn), fetched at runtime from the API: `POST /api/scheduledata {"apiKey": ...}`. The 6 rules of the current dataset were dumped and analyzed on 2026-08-30 (see findings #6).

## 3. Current configuration (updated 2026-08-30 late — after chain-relocate + lanes off)

**⚠️ РЕЖИМ РОЗРОБКИ (використовувався 2026-08-30 увечері, тепер ВИМКНЕНО):** `TimeoutInSeconds: 30`,
`InitialPopulationSize: 1` — цикл ~41с. **Повернуто референсний режим `60с / 3 сіди`**
(верифікація `20260830-232516`: **середнє +18154, 5/5, найгірший +11240 > старий рекорд +15130**;
~1500 ітерацій, chain ~8 win/ран, ~1500 іт.). Дельти dev-режиму (30с/1 сід) НЕПОРІВНЯНІ з історичними.

`AcaTime.ScheduleGenerator/appsettings.json` → `Algorithms:Genetic`:

| Param | Value | Note |
|---|---|---|
| TimeoutInSeconds | 30 | РЕЖИМ РОЗРОБКИ; фінал = 60. Керує і генетичною фазою (окремий таймер лейни), і капом Default-сідів (TimeoutInSeconds/InitialPopulationSize кожен; фази стекуються) |
| GeneticIterations | 2000 | loop is time-bound (lane token check), iteration count is a ceiling |
| CheapEvaluation | true | cheap delta eval, integrated 2026-08-30 evening (see cheap-eval doc §6); `false` = classic full eval |
| InitialPopulationSize | 1 | РЕЖИМ РОЗРОБКИ; фінал = 3 sequential Default seeds |
| PopulationBranches / BranchIterations | 1 / 8 | worse-Default-seed lanes **OFF** (`PopulationBranchMinimumScoreRatio: 1.0`) — see ILS doc |
| OperationAttemptsPerIteration | 1 | |
| MutationTournamentAttempts | 2 | per op |
| MutationDomainCandidates | 0 | 0 = full domain scan (argmax) |
| AdaptiveOperationPortfolio | false | round-robin remap active (see below) |
| OnlyOperation | -1 | diagnostic: run only one op (chain-relocate solo test used 6) |
| DestroyRepairSeriesCount | 4 | |
| DestroyRepairMaxMilliseconds | 800 | |
| DestroyRepairMaxAcceptedLoss | 3000 | |
| DestroyRepairAttempts | 3 | |
| DestroyRepairRelocalIterations | 3 | re-descent steps after accepted loss |
| IlsStagnationLimit | 0 | ILS **built but OFF**; v2 chain-kick tested 2026-08-30 late — not better than control in dev mode (see ILS doc §ILS v2); 60s-regime test = open question |
| ChainDirected | false | directed chain-relocate **FAILED 3×** (engine stale-cell corruption from scan churn) — dormant; random chain is the keeper (see ILS doc §directed-chain) |
| IlsRepairIterations / IlsKickSeriesCount | 20 / 2 | |
| KickBranches | 0 | kicks disabled |
| DeltaTransferIterations | 8 | stage still runs, never accepted |
| MaxParallelBranches | 1 | everything sequential |
| IntraBranchPopulationSize | 1 | population trimmed to best |

**Code state (2026-08-30):**
- Operation cycle remapped to **1 short : 2 long : 1 swap : 1 destroy : 3 chain : 1 hotspot** (mod 9; op 7 = chain alias of slot 6 in stats/UCB). **Hotspot-relocate (20260831-044254): first TARGETED op — engine's hottest cells → series relocation; +44372 mean (all-time high), +62710 record run.** See [islands doc](ALGORITHM-NOTES-20260831-ISLANDS-HGT.md).
- **Profiling instrumentation** (permanent): `PROFILING ms:` log line per run — tick accumulators on Estimate/ForwardCheck/Validate/Unassign/Pattern/clone (+clone sub-parts). Use it before any perf work.
- **Clone economics (2026-08-30 late):** tournament elision (scan on original, clone only accepted candidates) + **COW for `AvailableDomains`/`RejectedDomains`** (`SlotTracker.DomainsOwned/RejectedOwned`, default exclusive; `SlotTracker.Clone` shares; mutators = `ForwardCheckInner` reference-replace + `RestoreRejectedDomains`/`AddRejectedDomains` forWrite). Clone cost 52s → 13.6s per 80s run; iterations 198 → 894. **Post-COW bottleneck: cheap-eval Estimate (~43s ≈ 50%).**
- **Cheap-eval drift fix (2026-08-30 late, see chain-relocate doc §7):** clones now snapshot the pending dirty state (`CheapDirty/CheapPrev*` copied in `SlotTracker.Clone`, `CloneFor(owner, trackerMap)` transfers `_dirty`, `ConsumeDirtyToIndex` idempotent) — kills the silent stale-cells class that permanently disabled rules (fallback cost 42.4s → 0.03s, iterations 894 → 1361). `VerifyAll` self-heals by rebuilding the table before falling back to permanent FULL.
- `Individual.TryBestDomainMutation` = single-scan **best-improvement** (evaluates every feasible domain of one chosen series, restores original placement between trials, random tie-break among equals → plateau drift). Helpers: `SelectMutationSeries`, `SelectCandidateDomains`, `TryPlaceSeries`, `RestoreSeriesPlacement`.
- `Individual.TryQuickImprovement` = light **first-improvement** mutation (used by destroy-repair re-descent).
- `Individual.TryChainRelocate` = ejection-chain op (A → random valid domain, B → A's vacated spot).
- `PopulationDestroyRepair` = compound: destroy → repair → re-descend while ≤ start → keep **only if strictly better**; full rejection/acceptance logging.
- `usedSeries` burn bug fixed: series exclusion is scoped to a single op (fresh `HashSet` per op); tournament gate accepts sideways (`>=`).
- Aliasing hazard fixed: ops mutate population members in place → `best` is a clone snapshot (`Run` loop).

## 4. Log

| Date | Benchmark | Config delta | Deltas per run | Mean | Verdict |
|---|---|---|---|---|---|
| 2026-08-30 | `20260830-145021` | **Step 1 landed** (40s/25it): usedSeries fix, sideways moves, single-scan argmax | +50, +530, +2200, +700, 0 (1 stuck) | +700 | First real win: median +530 vs ~+80 over all 29 pre-session runs; wall time 110s → 40s |
| 2026-08-30 | `20260830-150602` | 60s timeout, 50 iterations | +430, +380, +4820, 0, 0 (2 stuck) | +1126 | Best case 3.63%; stuck runs exposed the plateau problem |
| 2026-08-30 | `20260830-160911` | 1+2: remap 2:2:1:1, destroy 6/loss 3000/relocal 3 — **relocal silently OFF** (whitelist bug) | +810, 0, +130, +90, +60 | +218 | Damaged states added below start → proof the param never loaded |
| 2026-08-30 | `20260830-161718` | whitelist fixed | +910, +50, +2820, +20, +60 | +772 | 5/5 improved, but destroy-repair never fired (destroy 6 too big) |
| 2026-08-30 | `20260830-162440` | destroy 6→4 + rejection diagnostics | +1060, +2200, +140, +4090, +60 | **+1510** | **Current best. 5/5 improved, no stuck runs.** Escape fired only as near-misses |
| 2026-08-30 | `20260830-163251` | randomized repair (random domain among first 10 valid) | +990, +320, +30, +100, +520 | +392 | Escape fired 40×, accepted **0/40**; failed attempts ate budget → **reverted** |

Pre-session baseline (29 comparable runs, 2026-08-26…28, mixed configs): median ~+80 (0.02–0.2%), rare lucky outliers up to +17.7% (single structural moves found by chance).

## 5. Key findings (2026-08-30)

1. **Param whitelist gotcha.** Parameters only reach `AlgorithmParams` if declared in `GeneticScheduleAlgorithm.GetParameters()` (`AlgorithmParameterDTO` list). New keys in `appsettings.json` are **silently dropped** (default value used). Cost us one benchmark. Any new param needs: property in `AlgorithmParams` + parse line + descriptor in `GetParameters()`.
2. **Throughput was the original killer.** Full-schedule `Estimate()` (~17–38ms) inside the domain loop + full `Individual.clone()` per trial meant ~25–50 moves per 40s budget. Step 1 (argmax single scan, no probe-rescan, no dead ops) cut op time to ~0.2–1.6s and made ops ~2–3× faster — but per-candidate cost is still dominated by script `Estimate()`.
3. **Structural ops deliver the big gains.** Across runs: long-series mutation +1870/+3910/+1770, group swaps +250/+420/+300/+630/+1050. Short-series mutations harvest +20–140 crumbs. This is why the cycle was remapped to 2:2:1:1.
4. **Stuck runs are strict local optima.** In stuck runs every single-series move is strictly worse (no tie even exists), so sideways drift can't fire and all iterations are wasted scanning+rejecting. Observed in 1–2 runs of every benchmark.
5. **Destroy-repair escape cannot fire — two independent reasons, both proven by logs:**
   - Deterministic first-fit repair reconstructs destroyed series into their **original** domains → `X -> X` no-ops (diagnostic: "Destroy-repair без покращення: 159580 -> 159580").
   - Randomized repair lands in genuinely different basins (−1000…−3000), but the 3-step `TryQuickImprovement` re-descent is far too weak to climb back → **0/40 acceptances** and wasted seconds per attempt.
   - Root design flaw behind both: the population machinery trims to `population[0]` = best (`EvaluatePopulations`), so an accepted damaged state is discarded before any op can search from it. **Likely the same reason kicks "never worked" earlier** — the perturbed state never becomes the search base.
6. **Rules are user scripts, not fixed code.** All 6 current estimations (ids 100/101/107/108/109/110: student/teacher windows, free-day bonuses, >3-pairs/day, group-not-full) are per-(owner, date) **cell-decomposable** — delta evaluation is mathematically possible. But hardcoding a shadow estimator to these ids was rejected as fragile (users write their own rules; ids/values/structure will differ). Generalizable path: a **cell API contract** for rules (see plans).
7. **Delta-transfer & HGT never paid.** Delta transfer was rejected in every observed run and costs ~20s. HGT/swap-crossover machinery exists but is dead weight so far.

## 6. Plans & possibilities (ordered by recommendation)

1. **ILS fix — decouple "working" from "best" (BUILT 2026-08-30 evening, currently OFF).** Skeleton implemented (frozen best as clone snapshot, perturbation episodes, restore-on-abandon) — see [ILS session doc](ALGORITHM-NOTES-20260830-ILS-AND-SEEDS.md). **v2 update (same evening, after chain-relocate landed):** chain-kick perturbation built (`TryChainPerturb`, bounded cumulative loss, stacked moves) — kills v1's cliff failure mode, but 5v5 dev-mode A/B showed **no benefit** (0-1 new bests across 55 episodes; control +14944 vs v2 +10182 / v2.1 +12388). Parked at `IlsStagnationLimit: 0`; one open test = 60s regime (2× re-descent runway), then retire if still flat.
2. **Budget hygiene (independent, low risk).** Parallelize the 3 seeds (each already clones its own solver state; `MaxDegreeOfParallelism=1` is artificial), delete the delta-transfer stage (~20s saved), one global deadline (phases currently stack past the nominal timeout). Frees search time within the same wall clock. **UPDATE after cheap-eval integration:** the genetic loop is now time-bound (`Run` stores the lane token and checks it; `GeneticIterations: 2000`), and profiling shows the *new* bottleneck is non-eval work per candidate — tournament clones (~7.5k-slot deep copy each), `ForwardCheck`/`ValidateAssignment`/series re-placement machinery, destroy's fixed 800ms budget. Op-level tables in cheap-eval doc §6 "Post-integration profiling".
3. **Threshold acceptance (SA-lite).** Allow the argmax scan to accept a move losing ≤ ~300 (below the 2000-point ">3 pairs" ridge) with a cap on consecutive losses. Cheapest experiment against stuck runs; risk: wasted ops in a tiny op budget.
4. **Wider swap neighborhood — BUILT 2026-08-30 late as "chain-relocate" (see [session doc](ALGORITHM-NOTES-20260830-CHAIN-RELOCATE.md)).** A → random valid domain, B (sharing teacher/group) → A's vacated spot. Solo test +3890; share bake-off DONE same evening: **3/8 slots accepted (+29108 mean vs +18154 at 2/8)**; next threshold question = 4/8. Also the natural ILS perturbation primitive (bounded-loss chain kick; v2 tested — see ILS doc).
5. **Delta evaluation via rule contract (the big prize, parked).** Instead of reimplementing rules, evolve the contract: give scripts a cell API (`Day(group, date)`, `Day(teacher, date)` helpers the rules wizard can emit), so *any* rule is natively delta-able/cacheable; rules not using the API fall back to full estimate. 10–100× more moves — makes everything above easier. Bigger design commitment. **UPDATE 2026-08-30:** feasibility solved WITHOUT a contract — see [cheap-eval research](ALGORITHM-NOTES-20260830-CHEAP-EVAL.md): black-box subset-view decomposition + runtime verification, ~10× per candidate measured, exact, rule-agnostic.
6. **Statistical certainty.** 10–15-run bake-offs when comparing configs; 5-run means cannot resolve <±500.

## 7. Rollback notes

- **Operation remap:** revert the `switch` block in `GeneticScheduleAlgorithmUnit.GeneticAlgorithm` to `case 0,1,3 = short; 2 = swap; 4 = long; 5 = destroy`.
- **Escape mechanism:** set `DestroyRepairRelocalIterations: 0` (default; old behavior = add repaired state, trim discards it).
- **Destroy thresholds:** all config keys (`DestroyRepairSeriesCount`, `DestroyRepairMaxAcceptedLoss`).
- **Randomized repair:** already reverted (2026-08-30); deterministic first-fit restored in `Individual.TryAssignSeries`.
- **UCB constant:** back to `1500d` in `SelectOperation` if ever needed (adaptive portfolio is off anyway).

## 8. Parked / explicitly rejected

- **Kicks** — user tried earlier, "didn't really work"; revisit only after the ILS fix (finding #5 suggests the trim was the real culprit, not the idea).
- **Shadow estimator keyed to rule ids** — rejected 2026-08-30 as overfitting to one dataset's rules; superseded by plan #5 (rule contract).
- **Delta evaluation in general** — deferred until the contract question is decided; revisit when search quality plateaus or budgets shrink.
