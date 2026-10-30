# ITC2019 x AcaTime: results, findings, and next steps (paper materials)

Status: 2026-10-30 (pause point). This is the single source of truth for the
conference-paper draft. It aggregates the pipeline results, the GA adaptation
experiments, the AcaTime-side benchmarking facts, threats to validity, artifact
paths, reproduction commands, and the next steps. Numbers marked "feasible"
were verified by the independent official scorer; the scorer is always the
referee, never the solver's internal estimate.

---

## 1. One-paragraph summary

We transformed the ITC2019 "reduced" benchmark (tg-fal17) into AcaTime's
scheduling model with an optimum-preserving encoding, kept an independent
scorer implementing the official PATAT-2018 formulas, and measured both the
existing AcaTime algorithms and our extensions on it. The constructive
Default DFS hits a structural wall at ~500 classes; a dedicated feasibility
layer (min-conflicts) plus cost optimisation (targeted large-neighbourhood
search) solves the full 711-class instance at **7,800 official cost**
(feasible; between the 7,358 and 8,044 competition-finalist results; optimum
4,215; above UniTime's 2-h average of 5,817). The GA, kept byte-identical for
the AcaTime task, was extended with opt-in ITC operators (class scans,
eviction chains with backtracking, ITC-only operator cycle) and seeded from
feasible solutions; it improves a raw feasible seed by ~54% (22,267 -> 10,200)
and improves an already-optimised baseline from 11,450 to **9,424** official
in 300 s, though it remains behind all five competition finalists and
UniTime. All AcaTime behaviour is preserved (regression verified); all ITC
work is additive and off by default.

---

## 2. Contributions (paper-ready claims)

C1. **Optimum-preserving transformation** of ITC2019 reduced instances into a
general university-timetabling model (AcaTime), with a certified independent
scorer and documented conservative search-side deviations.

C2. **Empirical scalability characterisation** of the constructive algorithms
on ITC-density instances: solvable up to ~500 classes; the wall appears
exactly when giant SameAttendees/NotOverlap cliques enter the cut
(~6k hard pairs at 400 classes -> ~50k at 550). Propagation/ordering
mitigations tested and shown ineffective (see F1).

C3. **Feasibility-first optimisation pipeline**: min-conflicts feasibility +
room assignment + targeted LNS reaches a certified result of 7,800 on the
full instance (competition finalists 6,774 / 7,358 / 8,044, plus two 4,215
optima; UniTime 2-h average 5,817; optimum 4,215).

C4. **Domain-adapter GA**: one GA core with a series adapter (AcaTime,
unchanged) and an opt-in ITC adapter (class-pattern operators, eviction-chain
education, ITC-only cycle). Measured GA improvements on ITC with the official
referee; regression evidence that AcaTime is unaffected.

C5. **Root-cause findings** (scientific value even where negative):
the ITC wall is structural; the GA was blind to ITC classes due to a
series-metadata filter; legacy operators' in-place mutations prevent gain
accumulation; cheap-evaluation decomposition depends on data/state and on
build freshness.

---

## 3. Methodology (for the paper's Method section)

- Instance: ITC2019 reduced **tg-fal17** (711 classes, 829 meetings, 23 rooms,
  14 weeks, 11 distinct starts, weights time=2, room=1, distribution=20,
  student=0; proven optimum 4,215 by Holm/Mikkelsen).
- Encoding: one class = one GroupSubject; one 1-lesson DefinedSeries per
  meeting (StartInAnyWeek=true); synthetic per-class teacher (900_000+cid),
  own group (2_000_000+cid), one classroom type per distinct room list
  (700_000+t); pair index = start index (11); base date 2025-09-01.
- Search-side hard constraints: generated C# slot validators (partner tables,
  cell-index arrays). Conservative over candidate pairs; exact formulas are
  applied by the scorer on final assignments. Rooms are invisible to the
  scripts: room feasibility is handled by a post-pass (roomsearch/solve).
- Referee: `tools/score.py`, independent implementation of the official
  PATAT-2018 objective and hard constraints; emits ITC-canonical solution XML.
- GA: production AcaTime GA; ITC additions are opt-in:
  `SeedSchedule` (start from a feasible schedule, domains stay full),
  `Adapter=itc` (cycle ops 9/10/11), `ExtraItcOperators` (legacy-compatible
  extension), `EvictChainMaxClasses`, `EvictChainNodeCap`.
- AcaTime side unchanged: series operators, defaults and RNG order untouched;
  regression verified in the real API flow after a clean build.

---

## 4. Results

### 4.1 Feasibility / cost ladder on nested BFS cuts (earlier phase)
Default DFS multi-start, official scorer. Cuts nested by BFS from the
highest-degree class; every subset contains the previous one.

| classes | official cost | note |
|---|---|---|
| 40  | 0     | trivially optimal |
| 100 | 200   | feasible |
| 200 | 710   | feasible |
| 400 | 5,564 | feasible |
| 500 | 6,124 | 499/500 classes |
| >=550 | infeasible | structural wall |

### 4.2 Full-instance pipeline (tg-fal17, 711 classes)

| stage | official | time | room | dist |
|---|---|---|---|---|
| feasibility seed (min-conflicts) | 22,267 | 7,628 | 591 | 321 |
| + cost optimiser (single-class moves) | 11,450 | 4,132 | 466 | 136 |
| + targeted LNS | 9,041 | 2,836 | 529 | 142 |
| + warm-started LNS | 7,938 | 2,796 | 446 | 95 |
| **best (targeted LNS)** | **7,800** | 2,732 | 436 | 95 |

Artifacts: `sol-targeted-7800.json`, `solution-targeted.xml`.

Reference points (official ITC2019): proven optimum 4,215; competition
finalists 6,774 (Lemos), 7,358 (Er-rhaimini), 8,044 (Gashi), with Holm and
Rappos also reaching 4,215; UniTime 2-h average 5,817 (10 runs, journal
Table 7). Note: the earlier "UniTime out-of-box 8,990" was a misreading —
8,990 is the ITC 2019 first milestone (M1), not a UniTime result.

### 4.3 GA on ITC (official scorer; all final solutions feasible)

| configuration | start | budget | official |
|---|---|---|---|
| op9 class scan | feasibility seed 22,267 | 120 s | 17,332 |
| op11 eviction chain (greedy reinsert) | same | 120 s | 13,184 |
| op11 + backtracking (W4) | same | 120 s | 11,176 |
| ITC adapter cycle 9/10/11 (W2b) | same | 180 s | 10,200 |
| ITC adapter | same | 600 s | 11,318 |
| **ITC adapter** | **optimised baseline 11,450** | **300 s** | **9,424** |

Note on proxy vs official: the GA optimises time+distribution penalties
(rooms excluded). Proxy improves monotonically with budget; official cost does
not always follow because the room pass adds variance (the 600 s run had a
better proxy but a worse official cost than the 180 s run). This motivates W5.

### 4.4 AcaTime-side facts (for the "does it still work" section)

- Aug 2026: 183 benchmark runs; Sept 2: 17 validation runs (70-80 s each, GA
  +22% to +81% over Default).
- 2026-10-30 fresh build, regular config: cheap-eval decomposes all six rules
  (`108=studentGroup, 101=teacher, 107=studentGroup, 100=studentGroup,
  109=teacher, 110=subgroupVariant`), init ~0.77-0.79 s, ops 11-25 ms,
  2,866 mutations in 62.5 s; seeds 148,990 / 126,310 / 199,180 -> GA 256,450
  (+28.7%), saved via API.
- Earlier same-day run: seeds 175,100 / 143,430 / 186,550 -> 247,750 (+33%).

---

## 5. Findings (including negative results)

F1. **The ITC wall is structural, not tuning.** Cluster groups (caps 30/100/
all), script-based domain propagation, existential vs universal validator
forms, slot-priority changes and room-blind search all leave the >=550-class
wall intact. The wall coincides with the entry of the giant SA/NO cliques.

F2. **Constructive DFS is the wrong paradigm at this density**; local search
is the right one (consistent with how the benchmark was solved by the
winners). Targeted LNS (evict the exact blockers of a cheaper candidate,
reinsert) is dramatically effective: 11,450 -> 7,800.

F3. **The GA was structurally blind to ITC classes.** `GroupAndFilterSeries`
marks every 1-lesson series `IsLowDaysDanger=true` (its "incomplete last
week" test is trivially true), and all mutation/chain operators filter
`!IsLowDaysDanger`. Additionally, the mutation scan preferred the
fewest-domain series (cheapest scan) — exactly the unmovable single-domain
classes in ITC. Fixing both in ITC mode made the operators work (op9 rewards
became positive; improvements materialised).

F4. **Legacy GA operators mutate population members in place and can leave
them worse**, so mixing them with the new ITC operators prevents gains from
accumulating (portfolio ran but best never rose). Isolation (`OnlyOperation`)
or an ITC-only cycle is required. This is an architectural finding, not a
parameter issue.

F5. **Cheap-evaluation decomposition is state/data dependent — and builds
matter.** With a fresh build the six AcaTime estimation rules decompose in
~0.8 s and ops run in ~11-25 ms; with a stale binary (`--no-build`) the same
data/scripts reported "all rules FULL", 20-26 s init and 0.24-0.94 s ops.
Always rebuild before generator runs. (The Aug-30 harness reproduces the same
families on the current season: 6.5x-16.3x exact move-delta speedups.)

F6. **Proxy-objective mismatch.** Time+distribution optimisation does not
monotonically improve the official cost because room feasibility/penalties
are outside the GA objective (room pass variance). Room-aware fitness (W5)
is the principled fix.

---

## 6. Threats to validity / documented deviations

- Search-side hard checks are conservative over candidate pairs; the scorer
  applies exact formulas. Some feasible partial states may be pruned.
- Rooms are invisible to the generated scripts; time search is room-blind and
  a post-pass assigns rooms (feasibility restored by construction/repair).
  tg-fal17 has no hard SameRoom; tg-spr18 has one (blocks official feasibility
  until W6).
- Sub-instance ladder results are on nested subsets with unknown optima; only
  full-instance numbers are directly comparable to published results.
- Single full instance so far (tg-fal17); a second instance is required for a
  generality claim (tg-spr18; W6).
- Budgets differ from the competition (minutes vs unlimited); state them in
  every comparison.
- Deterministic vs stochastic: AcaTime runs are stochastic (unseeded Random),
  so regression evidence is statistical/behavioural, not bit-identical.

---

## 7. Artifact index (all under itc2019-benchmark/)

- Pipeline tools: `tools/convert.py`, `tools/score.py`, `tools/post.py`,
  `tools/localsearch.py`, `tools/roomsearch.py`, `tools/solve.py`,
  `tools/optimize.py`, `tools/lns.py`, `tools/sa.py`, `tools/targeted.py`,
  `tools/subset.py`, `tools/scripts_gen.py`, `tools/templates/validator_hard.cs`.
- Runner: `runner/` (local host replicating the production script pipeline).
- Solutions: `out/tg-fal17/sol-targeted-7800.json` (+ ITC XML
  `solution-targeted.xml`), `sol-ga-9424.json` (+ `solution-ga-9424.xml`),
  `sol-ga-op11-13184.json`, `sol-cost-optimized-11450.json`.
- Data: `data/tg-fal17_reduced.xml`, `out/tg-fal17/` (DTO, meta, runs).
- Docs: `README.md` (methodology/results log), `PLAN-ITC-GA.md` (plan +
  progress log), this file (paper materials).
- GA code: `AcaTime.Algorithm.Genetic/Services/Operations/`
  (`IGeneticOperations`, `SeriesOperations`), `Individual.TryEvictChainMove`,
  unit ops `Population*Itc`, params `Adapter`, `ExtraItcOperators`,
  `SeedSchedule`, `EvictChain*`.

---

## 8. Reproduction commands (summary)

```
# ITC instance conversion (CLUSTER_CAP>0 enables group adjacency for the GA)
python3 tools/convert.py data/tg-fal17_reduced.xml .

# feasibility + rooms + official score
python3 tools/localsearch.py out/tg-fal17/meta.json /tmp/run.json
python3 tools/roomsearch.py out/tg-fal17/meta.json /tmp/run.json /tmp/sol.json
python3 tools/score.py data/tg-fal17_reduced.xml /tmp/sol.json

# targeted LNS from an optimised solution
python3 tools/targeted.py out/tg-fal17/meta.json sol.json out.json

# GA on ITC (runner), seeded + ITC adapter cycle
dotnet run --project runner -c Release -- out/tg-fal17/api-scheduledata.json \
  out/tg-fal17 genetic MaxIterations=1 TimeoutInSeconds=300 ResultsCount=1 \
  InitialPopulationSize=1 GeneticIterations=1000000 Adapter=itc \
  ExtraItcOperators=3 IgnoreClassrooms=true SeedSchedule=<seed-run.json>

# AcaTime real task (ALWAYS build first; API on :5129)
dotnet build AcaTime.ScheduleGenerator/AcaTime.ScheduleGenerator.csproj -c Release
SERVER_URL=http://localhost:5129/ ALGORITHM_NAME=Genetic \
  dotnet run -c Release --no-build   # in AcaTime.ScheduleGenerator/
```

---

## 9. Next steps (ordered)

1. **W5 — room-aware fitness** (highest value): include room feasibility and
   room penalty in the ITC objective (or penalise room-hostile states), so
   official cost tracks proxy improvements and run variance drops.
2. **W3 — pattern-level crossover** (backbone/path-relinking) between feasible
   parents, with feasibility by reinsertion; ablate against W2b/W4.
3. **W6 — second instance tg-spr18**: enforce hard SameRoom (room phase and/or
   time-search penalty), validate Precedence/DifferentDays hard handling;
   produce a certified tg-spr18 result vs the 12,704 optimum.
4. **Experimental protocol for the paper**: multiple seeds/runs, mean+best,
   stated budgets/hardware, ablations (seed -> W2 -> W4 -> W2b -> W5 -> W3),
   and a comparison table vs official solvers for both instances.
5. Optional: exact sub-neighbourhood repair with OR-Tools CP-SAT for 10-30
   class evictions (stronger than bounded backtracking).
6. Optional: back-port proven generic improvements (e.g. cheaper clones) to
   AcaTime as a separate, benchmarked change.

---

## 10. Suggested paper skeleton

Title candidates:
- "Adapting a General University Timetabling Solver to ITC2019: Transformation,
  Certified Evaluation, and a Domain-Adapter Genetic Algorithm"

Sections:
1. Introduction: benchmark reuse for a general solver; certification needs.
2. The AcaTime model and the ITC2019 reduced benchmark.
3. Optimum-preserving transformation + independent scorer (C1).
4. Constructive limits and feasibility-first search (C2, C3).
5. Domain-adapter GA and eviction-chain education (C4).
6. Experiments: ladder, full-instance pipeline, GA results, AcaTime regression
   (tables 4.1-4.4), findings F1-F6.
7. Threats to validity (section 6).
8. Conclusion: mid-field certified results; adapter generality; future work.

Figures that already have data:
- wall vs hard-pair count (ladder + sub density)
- pipeline cost waterfall (22,267 -> 7,800)
- GA improvement trajectory (proxy vs official; op9/op11/W4/W2b)
- AcaTime speed profile (cheap-eval families, op times) before/after rebuild.
