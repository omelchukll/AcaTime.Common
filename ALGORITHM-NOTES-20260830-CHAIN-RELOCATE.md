# ALGORITHM NOTES — 2026-08-30: Chain-relocate op (wider swap neighborhood)

> Implements plan item #4 from [the index](ALGORITHM-NOTES.md): relax the swap neighborhood
> from "identical group sets" to "two series sharing a teacher or a group".
> Companion docs: [cheap-eval §6](ALGORITHM-NOTES-20260830-CHEAP-EVAL.md) (post-integration profiling),
> [ILS + seeds](ALGORITHM-NOTES-20260830-ILS-AND-SEEDS.md).

## 1. Motivation

- Measured evidence (ILS doc): a **random 2-series swap** found **+19130** where 12 greedy
  single-series iterations found nothing. Single-move plateaus are the root cause of stuck runs.
- The old swap op required identical group sets (`A↔B`), which almost never exists in real data.
- New op (**chain-relocate**): instead of swapping two identical shapes, **eject** one series and
  let another take its spot — a 1-step ejection chain.

## 2. Design

`Individual.TryChainRelocate(maxMilliseconds, attempts)` → `TryChainRelocateOnce`:

1. Clone self (`CloneHelper.clone(this)`), set `currentEstimation` explicitly (clone does NOT copy it).
2. Pick a random series **A** (from first-in-series trackers; `!IsLowDaysDanger`).
3. Unassign all A's series slots; place A at a **random valid domain**
   (Fisher-Yates shuffle over `AvailableDomains`; first feasible wins: `ValidateAssignment` →
   `SetSlotAssignedGenetic` → `ApplySynchronizedDomainPatternGenetic`; rollback on pattern failure).
4. Find series **B** sharing a teacher or a group with A (up to 3 shuffled candidates).
5. Unassign B; try B at A's vacated spot first (**exact date + pair** of A's first slot), then at
   B's own synchronized pattern from its current first slot. All placement checks run normally.
6. Accept **only if** `res > before` and **every series slot is assigned** (strict improvement +
   completeness). On any failure: restore B (`CacheSeries`/`RestoreSeries` pattern), try next B;
   if none worked, restore A and return null.

Safety properties: every placement routes through `SetDomain` → `SetDomainRaw` (cheap-eval dirty
capture ✓); `SetSlotUnAssigned` leaves `Date`/`PairNumber` intact (dirty capture unaffected);
restore pattern mirrors the battle-tested `SwapGroupSubjects`; per-op wall-clock budget 600ms × 2 attempts.

## 3. Integration into the op cycle

- Cycle changed `2:2:1:1` (mod 6) → **`2:2:1:1:2` (mod 8)**: slots 6 and 7 = chain-relocate (~25% of ops).
  Rationale: solo profile showed ~2.7% acceptance rate with large payoffs — needs attempt volume.
- Stats/UCB: op index 7 is an **alias of 6** (`trackedOperation = operation == 7 ? 6 : operation`)
  — stats arrays stay sized 7 and `SelectOperation` (adaptive portfolio, currently off) stays consistent.
  ⚠️ Future OP-log analysis: OP6 attempt counts include both mod-8 slots; OP7 never appears in logs.
- Diagnostic param **`OnlyOperation`** (`-1` = normal cycle, `0..7` = run only that op): used to
  isolate ops in benchmarks; keep at `-1` in production config.
- Wrapper `PopulationChainRelocate`: strict gate (`IsComplete` + strict improvement) before adding
  to `newGeneration`.

## 4. Benchmark evidence (2026-08-30)

| Run | Config | Result | Notes |
|---|---|---|---|
| `20260830-205045` | mixed 1/7 share (mod 7, first attempt) | +540, **0/13 acceptances** | op ran, never fired — not enough attempts |
| `20260830-205558` | **solo** (`OnlyOperation: 6`) | **+3890** (191020 → 192970 → 193130 → 194910) | **Biggest delta in project history.** 113 attempts → 3 accepted wins (+1950, +160, +1780). ~2.7% hit rate, ~+1300 avg win, ~530ms/attempt |
| `20260830-205820` | mixed mod 8, first build | **crash** at 20s | `IndexOutOfRangeException`: remap emitted op 7, stats arrays sized 7. Fixed by the alias above |
| `20260830-205923` | mixed 2:2:1:1:2 | +720 | smoke OK; single-run numbers are within the ±500 noise band |

**Conclusion:** the op works and reaches improvements no other op can (qualitatively proven).
**Not yet proven:** effect on the 5-run mean (dilution of other ops' share vs new wins).
5–10-run bake-off vs +1310/+1510 references **parked for future tuning** (user decision, 2026-08-30):
config left as-is; chain budget (600ms×2), B-candidate limit (3), and cycle share (2/8) are the knobs.

## 5. Rollback notes

- Remove chain from cycle: revert remap to mod 6 (`case 5: destroy; default: chain` → `case 5: destroy`)
  or set cycle share to 1 slot.
- Disable op entirely: `OnlyOperation: -1` + remap back to mod 7 with `default: PopulationDestroyRepair`.
- Keep stats arrays at 7 if reverting the mod-8 remap (op 7 alias becomes dead code, harmless).

## 6. Follow-up (same session): throughput batch — tournament elision + domain COW

### 6.1 Profiling instrumentation (permanent, cheap)

Tick accumulators on the six hot sites (non-nested), logged once per run:
`PROFILING ms: estimate=… forwardCheck=… validate=… unassign=… pattern=… clone=… (root=… groups=… trackers=… domains=…)`
— `Individual` statics + `ProfilingSummary()`, logged in `Run`'s result block. **This killed all guessing:**
of the hypothesized bottlenecks (ForwardCheck trim, destroy budget, placement machinery), all proved
**tiny** (≤0.7s total); the real monster was hiding elsewhere.

### 6.2 Tournament clone elision (landed)

`TryMutationTournament` used to `clone()` the individual **before** each of its 2 attempts; the scan
(`TryBestDomainMutation`) is fully self-restoring, so the scan now runs **on the original** and a clone is
materialized only for an **accepted** candidate (`TryBestDomainMutation` gained
`appliedTrackers`/`appliedOriginalDomains` outs + `UndoSeriesPlacement` to restore the original after
apply-winner; `currentEstimation` reset explicitly). Clones per mutation op: 2 → ≤1 (0 in stuck runs).

### 6.3 Copy-on-write domain collections (landed — the big one)

Profiling inside `clone` showed **88% of all clone time** (45.6s of 52.1s per 80s run) was
`new SortedSet<DomainValue>(AvailableDomains)` + `RejectedDomains` deep copy per tracker (7.5k slots ×
~100–400 domains each). Fix — COW on exactly these two collections:

- `SlotTracker`: `DomainsOwned`/`RejectedOwned` flags (default **true** = exclusive, safe for all
  construction sites) + private `AvailableDomainsForWrite()`/`RejectedDomainsForWrite()` +
  `internal AddRejectedDomains(step, removed)`.
- `CloneHelper.SlotTracker.Clone`: **share** both collections, flags = false. (All other clone variants
  and `CloneReplace` untouched.)
- Mutator audit (complete): `Individual.ForwardCheckInner` replaces `AvailableDomains` **by reference**
  (new set → mark owned; old set stays shared — sibling-safe) + rejected via `AddRejectedDomains`;
  `SlotTracker.RestoreRejectedDomains` via forWrite. All other `AvailableDomains.Remove` sites are
  **seed-construction only** (pre-clone, frozen sources afterwards). CombinedIndividual (HGT, dead code)
  untouched.

### 6.4 Results (single runs, instance noise applies)

| Run | Change | Iterations | clone | estimate | Delta |
|---|---|---|---|---|---|
| `20260830-212640` | elision only | 198 | 52.1s (88% of it = domains) | 6.5s | +510 |
| `20260830-213228` | + COW | **894 (4.5×)** | 13.6s (domains=0) | **43.1s** | **+4580 — all-time record** |

Verification clean both runs (all `static FAIL`/decomposition-loss fallbacks caught, scores exact).

**New bottleneck: cheap-eval `Estimate()` itself (43.1s ≈ 50% of wall).** Next levers (future session):
per-family cross-candidate caching / CoW engine cells (see cheap-eval doc §6 batch 1), fallback-rate
reduction (80 full-eval fallbacks ≈ 2s — minor). Destroy's 800ms budget self-resolved (55ms mean —
repairs now succeed fast); ForwardCheck trim cancelled (43ms total).

## 7. Follow-up 2: cheap-eval profiling → the drift bug (root cause) + self-heal

### 7.1 Engine instrumentation (permanent)

`CHEAP-PROFILING:` log line — `estimates / scriptCalls / fullRuns` counters + ms for
`build / cloneFor / processDirty (consume, recompute, script) / verify / total`. Statics on
`CheapEvaluationEngine`, logged next to `PROFILING ms`.

### 7.2 The 42s TotalScore disaster and its root cause

First instrumented run (`20260830-214112`, +15130): **`total=42368ms`** — `TotalScore` dominated because
rules that "lost decomposition" re-ran their **full script on every estimate** (fallback cache is keyed
on `_stateGeneration`, which bumps per mutation; ~2.1 full runs/estimate × 2.3ms). 57 loss events.

**Root cause (clone-mid-dirty staleness):** `TryBestDomainMutation` applies the winner on the original,
then `UndoSeriesPlacement` restores it — leaving **pending dirty entries** and cells reflecting the
*winner* state. Cloning in that state (`SlotTracker.Clone` dropped `CheapDirty/CheapPrev*`;
`CloneFor` started with an empty `_dirty` list) produced an engine with **winner-state cells,
original-state placements, and no markers** — silent drift until `VerifyAll` permanently disabled the
rule. The tournament elision (§6.2) made this the *normal* clone situation.

**Fixes (landed):**
1. `SlotTracker.Clone` copies `CheapDirty/CheapPrevDate/CheapPrevPair`; `CloneFor(owner, trackerMap)`
   transfers the pending `_dirty` list (mapped to clone trackers); `ConsumeDirtyToIndex` made
   **idempotent** (the clone's fresh index is built at the restored state — the inherited transition may
   reference the previous state: `Remove` no-op + `Contains` guard before `Add`).
2. **Self-heal in `VerifyAll`**: on mismatch, rebuild the table on the current state (`TryHeal`, static
   check vs full; no re-probes — the family was probe-validated at activation). Success → re-enabled
   with fresh cells; failure → permanent FULL (genuinely state-dependent rule).

### 7.3 Results

| Run | Change | Iterations | estimate | total(fallback) | Delta |
|---|---|---|---|---|---|
| `20260830-214112` | instrumentation | 590 | 49.1s | **42.4s** | +15130 |
| `20260830-215343` | drift fix + self-heal | **1361** | 28.7s (verify 13.5 + recompute 14.1) | **0.03s** | +6020 |

**Reference-regime verification (60s / 3 seeds, `20260830-232516`, after scan guards + deferred verify):**
**mean +18154, 5/5 improved, worst +11240 (> old single-run record +15130)**, ~1500 iterations/run,
chain ~8 wins/run (was ~2), decomposition losses 0-34/run (variance; heal still never succeeds —
bounded cost, future investigation). New clone profile: **indexes=12.1s** (the parked COW target),
trackers=6.5s, maps=3.0s of clone=26.9s; estimate=27.4s.

Residual: 9 decomposition losses with 0 successful heals → genuinely state-dependent decomposition for
those scripts at those states (investigate later; cost is now bounded).

### 7.4 Next levers (measured, future session)

1. **Clone inner allocations — MEASURED + DONE (20260830-235609)**: `indexes 12.1s → 7.0s` (−42%),
   clone 26.9s → 24.4s — ручні пресайзнуті ребілди замість LINQ-ланцюгів (`CloneAssignedIndex`,
   `teacherSlots/groupsSlots/Slots`). **ВАЖЛИВИЙ ВИСНОВОК: повноцінний COW для assigned-index
   НЕМОЖЛИВИЙ** — сетки містять трекери конкретного individual (пер-індивідуальна ідентичність),
   спільна структура між клонами давала б стале читання (на відміну від AvailableDomains —
   імутабельні value-структури). Ребілд — єдиний шлях; далі лише map-bucket (3.0s).
2. **Cell recompute memoization**: bucket-content versioning to skip script calls on unchanged
   (unit,date) cells (`recompute≈7s` per dev run, ~39 calls/estimate) — medium, parked.
3. **Verify cadence** 40 → 100 saves ~2-3s per dev run (safety-net tradeoff — kept at 40).
4. Then: ILS v2 with chain as perturbation primitive (search-behavior lever) — **NEXT**.

## 8. Chain share bake-off (20260830-233517): 3/8 слотів — прийнято

Гіпотеза: після scan-guards chain — найздоровіша операція (~8 win/ран при 2/8 слотах),
а частка 2/8 була інтуїтивною. Зміна: слот 0 (короткі мутації) → chain; цикл **2:2:1:1:2 → 1:2:1:1:3**
(`case 0` в switch тепер chain-relocate).

| Batch (60s/3 seeds) | Cycle | Mean delta | Best | Worst | chain wins/ран |
|---|---|---|---|---|---|
| `20260830-232516` (anchor) | 2:2:1:1:2 | +18154 | +21970 | +11240 | ~7.8 |
| `20260830-233517` | **1:2:1:1:3** | **+29108** | **+45580 (Genetic=245720 — найвищий score взагалі)** | +7350 | ~10.4 |

**+60% до середнього.** Win-rate на слот ледь розбавився (3.5 vs 3.9), але сумарні wins і цінність
покращень виросли. Ітерації ~1300-1450 (chain-опи дорожчі за короткі мутації — очікувано).
Порогова ітерація: чи витримає 4/8? (наступний крок bake-off, якщо знадобиться).

## 9. Probe конвергенції (20260831): ландшафт багатий, кап ітерацій був капом

Проба подвійного бюджету (120s) виявила: спершу ран вперся в `GeneticIterations: 2000`
(`001622`: 2000/2000 ітерацій за ~80с, стіна 90с, +34960, останній win на #1991).
Після підйому капа до 4000 — справжні 120s (`003049`): **+41610 (22.5%) — найбільша дельта взагалі**,
2942 ітерації, останній win на #2884/2942 (хвіст останньої третини +5720).

| Ітерації | Бюджет | Дельта |
|---|---|---|
| ~1500 | 60s | +30416 (5-ран mean) |
| 2000 (кап) | ~80s | +34960 |
| 2942 | 120s | **+41610** |

Подвоєння ітерацій = +37% — спадна, але сильно позитивна маржинальна віддача. **Висновок: не
збіглися аж ніяк; час — єдине обмеження.** ILS-урок (мілкі kicks повертаються додому) + крива
= острови/HGT (ефективність) — правильний напрям; глибокі втечі — запарковані.
⚠️ Конфіг після проби: `TimeoutInSeconds: 120`, `GeneticIterations: 4000` (референс для
порівнянь залишався 60s/3 сіди — повернути для bake-off'ів за потреби).
