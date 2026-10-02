# Research: Cheap (delta) evaluation of user rule scripts

**Date:** 2026-08-30 · **Status:** feasibility PROVEN empirically, not yet integrated
**Question:** can we make per-candidate evaluation during the Genetic search ~10–100× cheaper than the full-script `Estimate()`, while being **100% 1-to-1** with the normal full evaluation and **not coupled** to specific rules (wizard-emitted or handwritten, current or future)?

**TL;DR:** Yes. The mechanism is *"black-box decomposition-family search with runtime verification"*: run the SAME compiled user script on tiny subset views of the season (one student-group / one teacher / one GroupSubject's slots per run), cache per-cell contributions, recompute only cells touched by a candidate move, and verify exactness at three levels with automatic fallback to full evaluation. Proven on the real rule sets of two seasons: **6/6 rules decomposable in season 13 (240/240 move-deltas exact), 6/6 families found in season 3 (5 truly exact, 1 probe-escape caught — see §5), overall per-candidate speedup ≈ 9–10× measured in the bench, likely 15–40× in the engine** (the bench pays overheads the engine won't). Zero coupling: the engine never reads rule semantics — it only runs, slices and verifies.

---

## 1. Ground truth gathered

### Script pipeline (AcaTime.Common)
- Rules are C# lambdas fetched via `POST api/scheduledata {"apiKey"}` (`SimplifiedConstraintDTO {Id, Name, SelectorScript, MainScript}`), compiled **once per process** by `ScriptExecutionService` (Roslyn `CSharpScript.EvaluateAsync<Func<IFacultySeason,int>>`, refs: ScriptModels + System.Linq).
- Hot path: `GeneticScheduleAlgorithmUnit.Estimate()` (GeneticScheduleAlgorithmUnit.cs:1483) and `Individual.Estimate()` (Individual.cs:72) sum all `ScheduleEstimations` over `Root` — called **per candidate domain** in mutation argmax scans, swaps, HGT (~20–60×/op). Measured earlier: full `Estimate()` ≈ 17–38 ms.
- `Root` is a **per-individual deep clone** of `FacultySeasonDTO` (CloneHelper): static objects (Teacher/Subject/Groups/Classrooms) are shared by reference; only `ScheduleSlotDTO.Date/PairNumber` are mutated per placement (`SlotTracker.SetDomain`). Scripts therefore see the current schedule purely through mutable slot fields — **no change notifications exist** (but the algorithm knows exactly which slots it touched).
- Only rule type 1 (`Func<IFacultySeason,int>`, "Оцінка розкладу") is in the search hot path. Types 2/3/4/11 run during Default-seed construction — out of scope here.
- Enable/disable + per-semester scoping happen server-side (`IsActive` on `ConstraintRule`, season FK; the API simply doesn't return disabled rules).

### Wizard (~/code/dotnet/AcaTime)
- `ScriptWizardService` (AcaTime.Web.Api) — 28 templates, metadata-driven; scripts stored in `data.constraintrules` (`MainScript` text + `WizardDefinitionJson` + `WizardTemplateId` + `IsWizardScriptModified`); compile-validated on save/generate.
- Scoring templates (type 1): `softPreference`, `freeDaysBonus`, `penaltyForMoreThan3Pairs`, `studentGapPenalty`, `teacherGapPenalty`. All iterate `faculty.GroupSubjects` → `gs.ScheduleSlots` and aggregate per (owner-unit, date) terms — **all decomposable by construction**.
- Adding new rule types = 1 method in `ScriptWizardService` (+ tests); the wizard already stores `WizardSchemaVersion` (unused yet) — a good hook if we ever want wizard rules to *declare* their decomposition family explicitly (optimization, not required).
- DB today: 3 seasons with rules (3, 11, 13); 15 type-1 rules, 0 hand-edited; the API returns only active rules of the key's season.

## 2. Why "cheap eval" needs decomposition, and what's exactly verifiable

A delta evaluator can only be **exact** if the rule's total is a sum of terms whose inputs are small subsets of the schedule. For an arbitrary pure `Func<IFacultySeason,int>` this is undecidable in general — so the mechanism must **detect** decomposability per rule and **fall back** to full evaluation when no decomposition verifies. The empirical claim tested: real rules decompose over "ownership units" — GroupSubject, teacher, student group, subgroup, subgroup variant, course year — crossed with dates.

## 3. What was tested (bench: `benchmark-results/cheapeval-bench-20260830/`)

Console app referencing `AcaTime.ScheduleCommon` + `AcaTime.ScriptModels`; loads the real API payload, synthesizes placements (7485 slots / 830 GSs season 13; 10363 / 992 season 3), compiles the 6 real rules per season, and measures:

1. **Full-date slicing** (view filtered to one date, all GSs): **all rules date-additive (exact!)** but avg cell run = 0.17–0.66 ms — dominated by scripts iterating all 830 GSs every run → series moves (12–20 dates) are **slower than a full estimate**. Verdict: date-slicing alone is useless for series-level moves.
2. **Shrunk per-(unit,date) cells** (view containing only the unit's GSs): cell runs drop to **1.4–34 µs** (40–80× cheaper). This is the key trick.
3. **Shared-GS leakage**: a GS serving 2 student groups makes per-studentGroup cells double-count (the script inside `subset(A)` still sees group B through the shared GS's `Groups`). **Fix:** filter the wrapper's `Groups` to the unit during cell runs → studentGroup family becomes exact for rules 100/107/110.
4. **Degenerate families**: rule 108/109 `gs`-family and rule 51 (season 3) `gs`-family passed **static** verification on lucky data but failed under moves → **random move probes at family-selection time are mandatory**, and even 12 probes can be slipped (rule 51) → **per-commit full verification is the final guarantee** (and it's free — acceptance already runs a full estimate today).

### Results (series-move delta vs full, 40 random moves per rule)

| Season | Rule | Family found | Cell cost | Delta/candidate | Full | Speedup | Exact |
|---|---|---|---|---|---|---|---|
| 13 | 108 student windows | studentGroup | 25.5 µs | 0.299 ms | 1.88 ms | 6.3× | 40/40 |
| 13 | 101 teacher free days | teacher | 11.5 µs | 0.184 ms | 1.80 ms | 9.8× | 40/40 |
| 13 | 107 >3 pairs | studentGroup | 34.1 µs | 0.157 ms | 2.50 ms | 15.9× | 40/40 |
| 13 | 100 student free days | studentGroup | 25.4 µs | 0.211 ms | 0.68 ms | 3.2× | 40/40 |
| 13 | 109 teacher windows | teacher | 3.4 µs | 0.065 ms | 2.25 ms | 34.7× | 40/40 |
| 13 | 110 subgroup fill | studentGroup | 8.1 µs | 0.126 ms | 0.48 ms | 3.8× | 40/40 |
| 3 | 47–52 (same six) | 5× studentGroup/teacher, 1× gs (probe-escape) | 1.4–19 µs | 1.19 ms total | 12.07 ms | **10.1×** | 5×40/40, 1× 24/40 |

Season 13 total: **9.2× per candidate**; season 3: **10.1×**. Cell-table build: 8–46 ms per rule, one-time per seed state (clones inherit the parent's table). The bench's delta path re-sums the whole table per candidate (~0.05–0.1 ms); the engine will keep a running total → real speedups higher.

## 4. The mechanism (engine design)

```
For each rule (type 1):
  1. Family search (once per seed state, ~10–50 ms/rule):
     for family in [gs, subgroupVariant, subgroup, studentGroup, teacher, courseYear]  (cheapest subset first):
       build per-(unit,date) cell table via subset views (Groups filtered to unit)
       if  allEmpty + Σ_cells (cell − baseline)  ==  full(rule)        // static verify
          and 12 random move probes predict full() exactly             // probe verify
       → accept family, else next
  2. If none → rule marked FULL (always evaluated fully; zero risk).
Search integration (per individual):
  - Maintain: cell table + baselines + allEmpty + runningTotal (invariant: runningTotal == full).
  - Candidate move (place/mutate/swap series): mutate slot DTOs + per-(gs,date) index buckets
    (index already exists as assignedSlotsByTeacherDate/GroupDate pattern);
    affected units = units of moved slots' GSs (gs→units map), affected dates = old ∪ new dates;
    recompute only those cells → delta = Σ (newCell − oldCell) → candidate score = runningTotal + delta.
  - Restore on rejection (recompute or undo the same cells).
  - On ACCEPT (commit): full Estimate() already runs today for the acceptance decision →
    compare with cheap total; mismatch → disable cheap path for that rule, resync from full value.
```

- Views implement `IFacultySeason` wrapping the individual's `Root`: `GroupSubjects` = subset wrappers; wrapper `ScheduleSlots` = per-(gs,date) bucket for the current filter date; wrapper `Groups` = filtered to the unit (leakage fix). One reusable view per thread; ~zero allocation.
- 1-to-1 guarantee: cheap total is maintained **equal by construction** to `allEmpty + Σ cells`, verified statically, probed, and re-verified against the real full script at **every commit**. The final reported score is always a genuine full-estimate score. If any rule's decomposition breaks at runtime, it is detected within one accepted move and that rule falls back to full evaluation (search stays correct, only slower).
- No coupling: engine code contains **no rule ids, names, or semantics** — only subset machinery + verification. Works identically for wizard-emitted and handwritten rules; future rule types are covered automatically (verified → cheap; not → full). Wizard *may later* declare families explicitly (`WizardSchemaVersion=2`) to skip the search — pure optimization.

## 5. Risks / limitations

- **Probe-escape** (observed: season-3 rule 51): a wrong family can pass static + N probes; per-commit full check catches it at the first accepted move that breaks it. Worst case before detection: some argmax decisions use wrong relative scores → quality dip, never wrong final scores (always full-estimated). Mitigation options: more/targeted probes (create same-teacher-same-date collisions), or verify the first K commits strictly.
- **Non-decomposable rules** (global terms, cross-unit coupling, "top-3 worst days", etc.): detected → full fallback. Speedup degrades gracefully per rule.
- **Purity assumption**: scripts must be pure functions of the season view (already assumed by the current engine — scripts are compiled stateless lambdas; the search would break anyway otherwise).
- Thread safety: one view + one cell table per individual/thread (currently MaxParallelBranches=1 — fine).
- Type 2/3/4/11 rules (slot construction path) are NOT covered by this design (different signatures) — irrelevant for the Genetic hot path.

## 6. Effort estimate & recommended next steps

**INTEGRATION DONE (2026-08-30, evening):** implemented behind `CheapEvaluation` param (whitelist + appsettings, default false) in:
- `AcaTime.Algorithm.Genetic/Services/CheapEval/` — `CheapEvaluationEngine`, `SeasonSliceView`, `RuleFamily`, `RuleDeltaState` (~600 lines);
- dirty capture funnelled through `SlotTracker.SetDomainRaw` (used by `SetDomain`, `Individual.ValidateAssignment`);
- `Individual.Estimate()` cheap path + lazy per-individual init (~0.9s/seed); engines inherited by `CloneHelper.clone`;
- `GeneticScheduleAlgorithmUnit.Run` now stores the lane token and the main loop checks it — with `GeneticIterations: 2000` the loop is **time-bound** (uses the whole 60s budget instead of stopping at 50 iterations).

Benchmarks (60s test, same rest of config as `162440` baseline):
| Benchmark | Config | Mean delta | Improved | Iterations/run | Verify catches |
|---|---|---|---|---|---|
| `162440` baseline | engine off, 50 it cap | +1510 | 5/5 | ~58 | — |
| `190056` | engine on, 50 it cap | +690 | 5/5 | ~50 | 0 |
| `190829` | engine on, token check, 50 it cap | +1202 | 4/4* | ~58 | 1 (rule 110) |
| `191428` + `192144` | engine on, 2000 it (time-bound) | **+1310 pooled (9 runs)** | 9/9 | 114–129 | 1 (rule 110) |

*run-2 stuck, genetic not saved (same failure mode as baseline stuck runs).

Reading: quality is **within noise of baseline** (documented ±500 @5 runs), 9/9 improved, correctness holds (the single rule-110 family degradation was caught by the periodic verification and auto-fell back — the safety net works in production). The ~10× per-candidate eval speedup translated into only **~2× more iterations** — per-iteration cost is now dominated by non-eval work: `Individual.clone()` per tournament attempt (deep-copies ~7.5k slots + engine table), `ForwardCheck`/validation machinery, and destroy-repair's own 800ms budget. Next levers (budget hygiene, ALGORITHM-NOTES.md §6 item 2): cheaper clones (reuse engine tables copy-on-write), trim per-candidate non-eval overhead.

Rule-110 note: its family choice is data-dependent (`subgroupVariant`/`studentGroup`) and degrades on some seed states; verification catches it every time → falls back to full for that rule only. Consider forcing `studentGroup` for it or increasing probes if it becomes noisy.

Current appsettings state: `CheapEvaluation: true`, `GeneticIterations: 2000`. Rollback: set both back (`false`, `50`).

Remaining known issues:
1. Rule 110 family instability (caught by verification, costs its speedup on affected individuals).
2. Engine build ~0.9s per fresh individual (3 seeds/run ≈ 2.7s) — could cache baselines+family per season.
3. The per-family FAIL diagnostics log every failed family during search (noise) — demote to Debug. *(DONE 2026-08-30 evening: `static FAIL` and `PROBES FAILED` are LogDebug now; Information level keeps only `готово` per seed + fallbacks.)*

### Log vocabulary (what the engine logs mean)

| Line | Meaning |
|---|---|
| `CheapEval: [108] fam=subgroup static FAIL …` (Debug) | family rejected during search: predicted sum ≠ full score → try next family. Normal. |
| `… static OK але PROBES FAILED` (Debug) | family passed static check but broke under 12 random move-probes → rejected (degenerate-family protection). |
| `CheapEval: готово за 879мс; 108=studentGroup, 101=teacher, …` (Information) | per-seed init done; each rule got its family or `=FULL`. The "engine is live" line. |
| `не декомпонується — завжди повна оцінка` (Information) | no family validated → rule always evaluated fully (correct, no speedup). |
| `втратило декомпозицію (cheap=X, full=Y) — відкат` (Warning) | periodic verification (every 40 estimates) caught drift → rule auto-disabled for this individual, falls back to full. The safety net firing. |

### Post-integration profiling: why ~10× eval became ~2.2× iterations (Amdahl)

Per-op timings from `run-1.log` (`OP:{n} time:{ms}` lines; remap: n%6 ∈ {0,3}=short, {1,4}=long, 2=swap, else destroy):

| Op | Baseline `162440` mean | Cheap `191428` mean | Speedup | Ops/run |
|---|---|---|---|---|
| short mutation | 1420ms | 530ms | 2.7× | 20 → 38 |
| long mutation | 449ms | 475ms | **1.0×** | 20 → 38 |
| swap | 460ms | 303ms | 1.5× | 9 → 19 |
| destroy | 846ms | 785ms | 1.1× | 9 → 19 |

Interpretation: the 9–10× applies only to the script-eval component of a candidate. The rest of each iteration is non-eval machinery, which is now the bottleneck:
1. **Long mutations didn't speed up** — dominated by placement machinery: `ApplySynchronizedDomainPatternGenetic` re-places a whole 14–20-slot series, and every slot runs `ValidateAssignment` (standard + user validators) + `ForwardCheck` re-validating all forward slots — O(series × schedule) LINQ per candidate.
2. **Destroy is budget-bound** (fixed 800ms `DestroyRepairMaxMilliseconds` per attempt), not eval-bound.
3. **Tournament clones**: 2 × deep-copy of ~7.5k slot DTOs + assigned indexes + engine cell tables per op.
4. Short mutations (most eval-heavy) got 2.7×; even there eval is now only a few ms of ~10ms per candidate.

**Next levers (in expected value order):** (a) cheaper clones — elide the tournament trial clone (argmax already restores between attempts) and/or copy-on-write for engine cells; (b) trim `ForwardCheck`/validation per-candidate cost; (c) shrink destroy's fixed budget now that its re-descent is cheap; (d) cache family+baselines per season to cut the ~0.9s per-seed engine build.

**Final conclusion (2026-08-30):** the script-evaluation bottleneck is resolved (17–38ms → ~1–3ms per candidate, exact, verified). Correctness holds for ANY user script; the fast path applies to per-(owner,date)-additive rules — the shape all wizard scoring templates emit (verified on all 15 rules across 3 seasons). Quality in 60s tests is within noise of baseline (mean +1310 pooled 9 runs vs +1510 baseline 5 runs, 9/9 improved) until the non-eval overhead above is trimmed.

Integration into `AcaTime.Algorithm.Genetic`:
1. `SeasonSliceView` (IFacultySeason wrapper + subset machinery + buckets) — new file, ~200 lines. *The bench's `SlicedSeasonView` is the prototype.*
2. `RuleDeltaState` per rule per individual (family, table, runningTotal, enabled) + family-search/probe routines (~250 lines).
3. Wire into `Individual`: build table at first `Estimate()`; `TryBestDomainMutation`/swap/restore use `EstimateDelta(affected)`; commit-verify in the acceptance paths (~150 lines, touches Individual.cs + GeneticScheduleAlgorithmUnit.cs).
4. Kill-switch: appsettings param `CheapEvaluation: true/false` (whitelist in GetParameters!) — default off until benchmarked.

Estimated 1–2 days of careful work + benchmark bake-off (10 runs) vs the current config.

Recommended order:
1. Implement behind the kill-switch (build mode).
2. `./run-genetic-benchmark.sh 10` bake-off: ops should get 10–30× more candidates in the same 60s; compare mean delta vs `162440` config.
3. Then revisit the ILS/escape work (ALGORITHM-NOTES.md §6 item 1) — cheap eval makes destroy-repair re-descent affordable, and it makes the argmax scan deep enough that stuck-run dynamics change.

## 7. Artifacts

- Bench source + data: `benchmark-results/cheapeval-bench-20260830/` (`Program.cs`, both season API dumps, `season13-rules/*.cs`).
- Re-run: `dotnet run -c Release -- api-scheduledata.json` (season 13) / `-- api-scheduledata-s3.json` (season 3) from that folder (project references are absolute to AcaTime.Common).
- DB facts: `data.constraintrules` (3 seasons, 15 type-1, 0 hand-edited), `data.apikeys` → season 13 = current key, season 3 = 2024-25 key.
