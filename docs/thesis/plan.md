# Thesis chapter plan (2-4) — for discussion, not yet written

Status: **planning**. Nothing here is drafted prose. Every claim below is
traceable to a file in this repo so it can be checked before it becomes a
sentence in the thesis.

## Algorithm identity

Working name: **«Генетичний алгоритм з горизонтальним переносом генів та
локальним пошуком»** (GA with horizontal gene transfer and local search).

This name is an asset, not a compromise — all three components are real and
independently attributable in the experimental record, and the name maps
directly onto the Ch. 1 literature structure (population metaheuristics → GA →
local search; HGT). It also pre-empts the obvious supervisor question ("where is
your genetic algorithm?") by answering it in the title.

Two honesty points the chapter must state plainly, because the code says so:

1. The population is **not** randomly initialised. It is seeded from
   `InitialPopulationSize` independent runs of the Default algorithm
   (`GeneticScheduleAlgorithm.cs:67-97`), each capped at
   `TimeoutInSeconds / InitialPopulationSize`.
2. Crossover in the classic sense does not run. Two *transfer* mechanisms exist
   and only one works — see §2.6.

## Chapter 2 — Метод

Target: what the algorithm **is** and why it is built that way. No timings, no
benchmark numbers — those are Ch. 4. Implementation mechanism goes to Ch. 3.

### 2.1 Постановка задачі у вигляді еволюційної задачі
Reuse Ch. 1's formalisation (HC1-HC9, SC1-SC3) as the *problem*, then state the
mapping: solution = schedule, fitness = objective. Keep it short; Ch. 1 already
did the work.

### 2.2 Структура хромосоми
The existing Ch. 2 draft (paras 226-248) is **good and should be kept** — the
gene = lesson, the `Tracker`, and the auxiliary dictionaries. Verify names
against `SlotTracker.cs`, `ScheduleGenome.cs`, `Individual.cs` before rewriting,
since the draft predates the current code.

Needs adding: a diagram. The draft's own note asks for UML diagrams of the data
structures — a class diagram of `Individual` / `SlotTracker` / `ScheduleGenome`
plus the auxiliary lookup dictionaries.

### 2.3 Ініціалізація популяції
**New section, currently absent.** Seeded from Default runs → ranked →
`bestSeedScore` sets `PopulationBranchMinimumScoreRatio` floor
(`GeneticScheduleAlgorithm.cs:236-273`). Justify: seeding beats random
initialisation because it starts the search inside a feasible region.

### 2.4 Цільова функція
Selection is `population.Sort` by `currentEstimation`; pool = best per lineage
(`GeneticScheduleAlgorithmUnit.cs:1413-1430`).

**Blocked on decision 1** (Ch. 1 formalisation vs implementation). Ch. 1 says the
fitness is built from SC1-SC3; the implementation scores arbitrary user-authored
Roslyn scripts (IDs 100/101/107/108/109/110). Proposed framing: fitness =
`F(σ) = Σⱼ Eⱼ(σ)` over user scripts, with SC1-SC3 as one instantiation.

### 2.5 Операції пошуку
**The biggest gap: 6 operators implemented, 2 described.** Current cycle is
`iteration % 9` (`GeneticScheduleAlgorithmUnit.cs:345-375`):

| Slot | Operator | Method |
|---|---|---|
| 0, 6, 7 | chain-relocate | `TryChainRelocate(600, 8)` / `TryChainRelocateRandom(600, 2)` |
| 1, 4 | long-series mutation | `TryBestDomainMutation` |
| 3 | short-series mutation | `TryBestDomainMutation` |
| 2 | swap | `PopulationSwapGroupSubjects` |
| 5 | destroy-repair | `TryDestroyRepair` |
| 8 | hotspot-relocate | `TryHotspotRelocate(30, 25)` |

Must also state the **best-improvement vs first-improvement** distinction
(`TryBestDomainMutation` = single-scan best-improvement with plateau drift;
`TryQuickImprovement` = first-improvement, used by destroy-repair re-descent).

Strong candidate material: the slot budget was **determined by bake-off, not
guessed** — chain at 4/8 slots gave +17066 (starves long-series), at 3/8 gave
+29108. That belongs in Ch. 2 as method justification and again in Ch. 4 as
evidence.

### 2.6 Горизонтальний переносом генів
Two mechanisms, opposite outcomes — this contrast is the most publishable
observation in the whole project:

| Mechanism | What moves | Result |
|---|---|---|
| delta-replay (`GeneticScheduleAlgorithm.cs:478-524`) | accepted *improvements* (lessons) | **falsified, 0.0% conversion** |
| gene-block (`Individual.TryTransplantBlockFrom:1728`) | whole `GroupSubject` block | **+7386** (single-variable) |

Gene-block mechanics worth describing: transplant the donor's whole discipline
block, place each series at the donor's domain with feasibility repair, accept
**only if the hybrid still clears `minAcceptableScore`**, else full rollback; an
accepted hybrid is then re-digested by the receiving line's own local search.

The lesson — *transfer genes, not lessons* — is stated in the code comment at
`Individual.cs:1733-1735` and in `ALGORITHM-NOTES-20260831-ANALYTICS.md` §5.

**This directly answers two inline TODOs in the current draft:**
- `(можна розрахувати середний % успішного перенесення)`
- `(розписати про різні варіанти ген алгоритму... що це дало у % значеннях)`

### 2.7 Модель островів
`EvaluatePopulations` keeps **one slot per lineage** (`LineageTag`), pool = best
of each line, so the leader's offspring cannot evict an exploring line. Fixed
diversity collapse: 140 no-op → 6 score-changing ops.

### 2.8 Висновки до розділу 2

## Chapter 3 — Програмна реалізація

This chapter **does not exist** and is where the strongest material currently has
nowhere to go. Task 4 of the intro ("програмна реалізація") is homeless today —
Ch. 2 currently mixes method and implementation.

### 3.1 Архітектура
`Individual` / `CombinedIndividual` / `ScheduleChromosome` /
`DefaultScheduleAlgorithmUnit` / `GeneticScheduleAlgorithm(Unit)`. ~11.3k lines.

### 3.2 Дельта-оцінка — the core contribution
`Services/CheapEval/` (`CheapEvaluationEngine` 715 lines, `SeasonSliceView`,
`RuleDeltaState`). Mechanism: run the *same compiled user script* on tiny subset
views, cache per-(unit, date) contributions, recompute only touched cells.

The part that makes it defensible: **three verification layers** (static
full-vs-sum → 12 random move probes → per-commit full re-estimate), with
automatic fallback to full evaluation on any failure. Measured **9.2× / 10.1×**,
exact (240/240 and 40/40), generalises across seasons.

Also record the counter-example honestly: COW is impossible for assignment
indexes (they hold per-individual trackers), so that path uses structural
replacement instead.

### 3.3 Точність оцінювання
The correctness gate: `diffMismatch=0` over `n=460986` checks, `VerifyAll`
self-heal, shadow comparison. Every speed optimisation was validated against the
old path. **This is a methodological strength worth its own subsection** — it is
what makes the speed numbers believable.

### 3.4 Клонування і пам'ять
COW domains (`DomainsOwned`/`RejectedOwned`), tournament clone elision. Answer
the draft's memory TODO here, not in 2.2.

### 3.5 Паралелізм
Parallel lineages (thread-local offspring, sync only at tournament selection),
Server GC. `MaxParallelBranches`, `MaxDegreeOfParallelism`.

### 3.6 Інструментування
`PROFILING ms:` line per run with tick accumulators (estimate / forwardCheck /
validate / unassign / pattern / clone + sub-parts). Every optimisation was aimed
at a measured hot bucket.

## Chapter 4 — Експериментальне дослідження

Covers intro tasks 5-7. All numbers traceable to
`benchmark-results/*/summary.csv` (146 runs, now git-tracked).

### 4.1 Методологія
`./run-genetic-benchmark.sh`; both scores from one run; Default = best of 3
seeds, Genetic reported only if strictly better.

**Must state the noise floor honestly**: Default seed variance up to ~15%, so
5-run means cannot resolve differences under ~±500 delta. Bake-offs use 10-15
runs. Stating this *increases* credibility.

### 4.2 Пропускна здатність
The ×90-100 story, decomposed into 6 mechanisms with per-mechanism attribution
(`ANALYTICS.md` §1, §4): ~50 → ~4800 ops per 60s run.

### 4.3 Якість розв'язання
+1-4k → +52466 mean (19-58%), records to +71040.

### 4.4 Узагальнення
Unseen season 2024-25: **+829786 / +850062 (106-445%)**. This is the
generalisation evidence the intro's task 6 demands.

### 4.5 Стабільність і масштабованість
Intro task 7. From 146 runs: win rate, spread, distribution. **Scalability to
larger faculties appears untested** — confirm before promising anything.

### 4.6 Спільні ефекти і заперечені гіпотези
Two tables from `ANALYTICS.md`: §4 (11 mechanisms that paid, with attribution)
and §5 (10 falsified with lessons). ~40 experiments, each with a falsifier
designed before the run.

## Open decisions

1. **Fitness formalisation** — Ch. 1's SC1-SC3 vs the 6 real user scripts.
   Proposed: reframe as `F(σ) = Σⱼ Eⱼ(σ)`, SC1-SC3 as one instantiation.
   *Deferred by decision; blocks §2.4.*
2. **UCTP benchmarks** (intro task 5) — agreed: referenced datasets or own
   anonymous datasets in future. Until then Ch. 4 compares against Default only,
   and the intro's task 5 wording should be reconciled with what is delivered.
3. **Memory figures** — the draft asks "85Мб при якій кількості занять". Not yet
   measured. Needs a run with memory instrumentation, or drop the claim.

## Inventory of what exists vs what is claimed

| Claim in current draft | Reality |
|---|---|
| 2 mutation variants | 6 operators |
| no initialisation described | seeded from Default runs |
| no selection model | islands by lineage |
| "Adaptation / knowledge transfer" | 2 mechanisms, 1 falsified, 1 +7386 |
| best-improvement not distinguished | 2 distinct strategies |
| fitness = SC1-SC3 | 6 user-authored Roslyn scripts |
| 85 MB / 3 MB memory figures | unmeasured placeholders |
| "Рисунок Х" ×4 placeholders | to be produced |
