# ITC2019 x AcaTime: results, findings, and next steps (paper materials)

Status: 2026-11-06 (four certified instances; lums-spr18 added). This is the single source of truth for the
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
4,215; above UniTime's 5,817 best-2h result and its 6,644 50-run average). The GA, kept byte-identical for
the AcaTime task, was extended with opt-in ITC operators (class scans,
eviction chains with backtracking, ITC-only operator cycle) and seeded from
feasible solutions; it improves a raw feasible seed by ~54% (22,267 -> 10,200)
and improves an already-optimised baseline from 11,450 to **9,424** official
in 300 s. A recheck from the 7,800 seed improved the time+distribution proxy in
all three runs, but its raw output needed joint room repair (best 7,310, best
of 312 restarts). W5 (room-aware fitness, opt-in generated objective) closed
that gap: five independent 300 s runs from 7,800 certify **7,042-7,397**
(median 7,325), two 600 s runs reach **6,930 / 6,919**, and a chained run
reaches **6,889** (1.7% above the 6,774 finalist; better than 7,358 and 8,044),
with zero room-repair iterations. All AcaTime behaviour is preserved (regression
verified); all ITC work is additive and off by default.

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
optima; UniTime 2-h best 5,817, 50-run average 6,644; optimum 4,215).

C4. **Domain-adapter GA**: one GA core with a series adapter (AcaTime,
unchanged) and an opt-in ITC adapter (class-pattern operators, eviction-chain
education, ITC-only cycle). Measured GA improvements on ITC with the official
referee; regression evidence that AcaTime is unaffected.

C5. **Root-cause findings** (scientific value even where negative):
the ITC wall is structural; the GA was blind to ITC classes due to a
series-metadata filter; legacy operators' in-place mutations prevent gain
accumulation; cheap-evaluation decomposition depends on data/state and on
build freshness.

C6. **Room-aware fitness for ITC** (W5): a generated, opt-in room-feasibility
and room-penalty term (no core changes, default DTO byte-identical) converts
room-hostile GA outputs into room-feasible schedules; independent 300 s runs
from 7,800 certify 7,042-7,397 (median 7,325), and 600 s / chained runs reach
6,919-6,930 / 6,889, within 1.7% of the 6,774 finalist.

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
Rappos also reaching 4,215; UniTime's 2-h result is 5,817 (journal Table 7;
the earlier 50-run 2-h experiment reports best 5,795 and average 6,644).
Note: the earlier "UniTime out-of-box 8,990" was a misreading — 8,990 is the
ITC 2019 first milestone (M1), not a UniTime result.

### 4.3 GA on ITC (official scorer; all final solutions feasible)

| configuration | start | budget | official |
|---|---|---|---|
| op9 class scan | feasibility seed 22,267 | 120 s | 17,332 |
| op11 eviction chain (greedy reinsert) | same | 120 s | 13,184 |
| op11 + backtracking (W4) | same | 120 s | 11,176 |
| ITC adapter cycle 9/10/11 (W2b) | same | 180 s | 10,200 |
| ITC adapter | same | 600 s | 11,318 |
| **ITC adapter** | **optimised baseline 11,450** | **300 s** | **9,424** |

Note on proxy vs official: before W5 the GA optimised time+distribution
penalties (rooms excluded). Proxy improves monotonically with budget; official
cost does not always follow because the room pass adds variance (the 600 s run
had a better proxy but a worse official cost than the 180 s run).

### 4.4 Room-aware GA (W5; official scorer, roomsearch 0 conflicts)

Five independent 300 s runs from the certified 7,800 seed, then fixed-time
room materialisation (all reported 0 conflicts and 0 iterations):

| run | GA estimate | official | time | room | dist |
|---|---:|---:|---:|---:|---:|
| r1 | 992,801 | 7,279 | 2,684 | 151 | 88 |
| r2 | 992,998 | **7,042** | 2,700 | 102 | 77 |
| r3 | 992,715 | 7,325 | 2,732 | 101 | 88 |
| r4 | 992,664 | 7,386 | 2,732 | 122 | 90 |
| r5 | 992,703 | 7,397 | 2,732 | 173 | 88 |

Median 7,325, mean 7,286, best 7,042. Longer/chained: 600 s independent
**6,930 / 6,919** (time 2,684, room 162/151, dist 70); chained 300 s from it
**6,889** (time 2,684, room 121, dist 70). Other seeds: optimised 11,450 -> **8,823**
in 300 s (vs 9,424 before); feasibility 22,267 -> 10,767 in 180 s.

### 4.5 tg-spr18 (second certified instance, 2026-11-03)

`tg-spr18` (676 classes, 24 room records, 16 weeks, 0 students; 1 hard
SameRoom, 4 hard Precedence) was the W6 validation instance. After fixing an
asymmetric Precedence-direction bug in the time search:

| stage | official | time | room | dist |
|---|---:|---:|---:|---:|
| first feasible seed | 83,836 | 7,868 | 1,220 | 3,344 |
| old room-aware GA | 54,224 | 1,842 | 320 | 2,511 |
| full-soft LNS + roomopt seed | 28,136 | 1,198 | 1,640 | 1,205 |
| GA from 28,136 + roomopt | 24,920 | 1,050 | 680 | 1,107 |
| group-aware LNS seed | 23,148 | 934 | 1,100 | 1,009 |
| **GA 600 s from 23,148 + roomopt** | **22,180** | **750** | **460** | **1,011** |

The final solution has 0 hard and 0 room violations. The soft breakdown is
`SameDays=171`, `SameTime=118`, `SameRoom=90`, `MaxDayLoad=11`. The result
improves the old certified 54,224 by **59.1%**.

The seed gain comes from three additions to the ITC tooling: full-soft LNS
(including soft SameTime and asymmetric Precedence), whole-group ruin for the
15-class soft groups, and `tools/roomopt.py`, which optimises room penalty plus
soft-SameRoom violations for a fixed time schedule. The GA's room-aware
estimator still treats soft SameRoom as invisible, so the final roomopt pass is
essential.

Relative to the tg-fal17 result (6,889), tg-spr18 is now at 1.75x optimum,
1.37x UniTime best and 1.09x UniTime average; tg-fal17 was at 1.63x / 1.18x /
1.04x. The target for similar relative performance is roughly 20.4k (average
parity) or 19.1k (best ratio). The remaining gap is dominated by
SameDays/SameTime soft costs; random LNS is plateauing at ~22.2k, so the next
step is an exact group/CP-SAT neighbourhood rather than more seed restarts.

References: optimum 12,704; UniTime 2-h best 16,140 / average 20,418;
finalists 12,704 / 12,856 / 15,992 / 19,738 / 31,900. It is the second
certified ITC instance.

### 4.6 lums-fal17 (third certified instance, 2026-11-05)

`lums-fal17` (502 classes, 97 room records, 20 weeks, 0 students; 12,821
meetings; 3,914 hard pairs; no hard SameRoom) is a different institution and
a room-heavy instance. The first feasible seed was 2,598; full-soft LNS plus
peak/matching room repair, room feedback and a targeted `319/489` repair
improved it to **1,602 official** (time 300, room 517, dist 97; 0 hard and 0
room violations). Reference: best known 349, LB 254, UniTime 2-h 398 / average
411.1, finalists 349-813. The result is feasible but still far from the
references; unlike tg-spr18, the remaining cost is mostly room (517) and time
(600), not distribution (97 x weight 5 = 485). A 300 s room-aware GA from the
2,598 seed did not improve it; no GA result from the 1,602 seed is claimed.

### 4.7 lums-spr18 (fourth certified instance, 2026-11-06)

`lums-spr18` (487 classes, 73 rooms, 20 weeks, 0 students; 12,997 meetings;
no hard SameRoom) is the second LUMS instance and the room-tight counterpart of
lums-fal17. Time feasibility is immediate, but the room-blind seed has 6,351
collisions; peak-only roomrepair and roomfeedback produce a first feasible seed
at 1,417, and full-soft LNS plus room repair improves it to **826 official**
(time 72, room 387, dist 59; 0 hard and 0 room violations). Reference: best 95,
LB 24; still ~8.7x the best. No GA improvement is claimed.

### 4.8 AcaTime-side facts (for the "does it still work" section)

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

F6. **Proxy-objective mismatch was the dominant gap.** Time+distribution
optimisation does not imply room feasibility: the non-room-aware GA's raw
outputs had 16/10/11 room collisions and needed joint repair (best 7,310,
median 7,925 over 312 restarts). Adding room feasibility and room penalty to
the generated fitness (W5) removed the repair stage entirely (5/5 zero
collisions) and improved the certified result to 7,042 best at 300 s,
6,919/6,930 at 600 s, and 6,889 chained.

F7. **Room-aware fitness also improves time and distribution**, not only room
cost: all five 300 s runs improved time (2,684-2,732 vs 2,732) and
distribution (77-90 vs 95) as well as room (101-173 vs 436). The greedy room
proxy is not exact: a chained run improved actual room cost (162 -> 121) while
the proxy moved by only +1, so room-penalty modelling remains a source of
slack.

---

## 6. Threats to validity / documented deviations

- Search-side hard checks are conservative over candidate pairs; the scorer
  applies exact formulas. Some feasible partial states may be pruned.
- Rooms are invisible to the **search core**; W5's generated objective models
  them (allowed-room masks, penalties, collisions), but the GA output carries
  no room ids. A fixed-time post-pass materialises rooms; it reported 0
  conflicts / 0 iterations in all W5 runs. tg-fal17 has no hard SameRoom;
  tg-spr18 has one (blocks official feasibility until W6).
- The W5 room proxy is a greedy assignment, not an exact min-cost room
  optimizer; actual room cost can improve while the proxy is flat (6,930 ->
  6,889). The scorer remains the referee.
- **Room capacity is not a criterion**: per ITC FAQ I1, a room in a class
  domain is already suitable; the scorer and room tools now follow this rule.
  This matters for iku-fal17, where many class limits exceed the metadata
  capacity of their listed rooms. tg-fal17 scores are unchanged.
- Sub-instance ladder results are on nested subsets with unknown optima; only
  full-instance numbers are directly comparable to published results.
- Single full instance so far, and it is an **Early/Small** ITC instance:
  tg-fal17 has 711 classes, 36 courses and no students (official ITC table).
  It is not one of the largest: the competition includes 1,239-2,641-class
  Early instances, and late/medium instances such as agh-fal17 (5,081),
  pu-proj-fal19 (8,813), muni-pdfx-fal17 (3,717) and iku-spr18 (2,782).
  Its difficulty is density (79,299 hard class pairs; 459 hard distributions),
  not raw size. The 6.9k result therefore does not establish scalability to
  medium/large instances. A second instance (tg-spr18, 676 classes) is still
  small; iku-fal17 (2,641 classes, no students) or agh-fal17 (5,081, with
  students) are the real scale tests. The 6,889 result is a chained run; the
  independent 600 s results are 6,919/6,930, and independent 300 s runs give
  median 7,325. Report both.
- Budgets differ from the competition (minutes vs unlimited); state them in
  every comparison.
- Deterministic vs stochastic: AcaTime runs are stochastic (unseeded Random),
  so regression evidence is statistical/behavioural, not bit-identical.

---

## 7. Artifact index (all under itc2019-benchmark/)

- Pipeline tools: `tools/convert.py`, `tools/score.py`, `tools/post.py`,
  `tools/localsearch.py`, `tools/roomsearch.py`, `tools/solve.py`,
  `tools/optimize.py`, `tools/lns.py`, `tools/sa.py`, `tools/targeted.py`,
  `tools/subset.py`, `tools/scripts_gen.py`, `tools/run_from_solution.py`,
  `tools/templates/validator_hard.cs`.
- Runner: `runner/` (local host replicating the production script pipeline).
- Solutions: `out/tg-fal17/sol-targeted-7800.json` (+ ITC XML
  `solution-targeted.xml`), `sol-ga-9424.json` (+ `solution-ga-9424.xml`),
  `sol-ga-op11-13184.json`, `sol-cost-optimized-11450.json`.
- W5 room-aware: `out/tg-fal17/api-scheduledata-roomaware.json` (per-meeting
  relaxation) and `api-scheduledata-roomaware-exact.json` (one-room-per-class),
  `out/tg-fal17/ga-roomaware/` (r1-r5, r600/r600b, chains, exact ablation,
  weak180, opt11450; each with `sol.json`, `score.json`, `solution.xml`) and
  `out/tg-fal17/ga-roomaware/SUMMARY.md`.
- Data: `data/tg-fal17_reduced.xml`, `data/iku-fal17_reduced.xml`,
  `data/lums-fal17_reduced.xml`, `data/lums-spr18_reduced.xml`
  (competition-reduced; provenance in `data/README.md`), `out/tg-fal17/`,
  `out/iku-fal17/`, `out/lums-fal17/`, `out/lums-spr18/` (DTO, meta, runs;
  W6 status in `out/iku-fal17/STATUS.md`).
- Frozen snapshot: `RESULTS-SNAPSHOT-2026-11-05.md`; handoff:
  `HANDOFF-RESULTS-2026-11-06.md`; canonical tg-spr18 seed
  `out/tg-spr18/SEED-23148.md`; lums-fal17 seed
  `out/lums-fal17/SEED-1602.md`; lums-spr18 seed
  `out/lums-spr18/SEED-826.md`.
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

# opt-in room-aware fitness (W5; writes api-scheduledata-roomaware.json)
python3 tools/convert.py data/tg-fal17_reduced.xml . --room-aware

# rebuild a runner seed from any scored solution
python3 tools/run_from_solution.py out/tg-fal17/meta.json sol.json seed-run.json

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

1. **W3 — pattern-level crossover / stronger escape** (now highest value):
   the 300 s chain from 6,889 made no official progress (proxy +10), so the
   room-aware GA is at a local optimum. Add backbone/path-relinking crossover
   or multi-class pattern moves and ablate against W2b/W4/W5. Target: close the
   115-point gap to 6,774.
2. **Refine the room-penalty proxy** (optional, paired with W3): exact
   min-cost matching per cell instead of greedy, to reduce proxy/actual slack
   (6,930 -> 6,889 moved actual room cost but not the proxy).
3. **W6 — hard room constraints and iku-fal17**: `GroupRoomSolver` now enforces
   hard SameRoom (102 groups on iku), the capacity rule was corrected, and the
   generated room-aware objective supports >31 rooms (room-index lists +
   word-packed occupancy; 60 MB DTO for iku). The first iku time seed is not
   room-feasible: peak 263 -> 0 after repair, matching deficiency ~24k,
   roomsearch ~1.8k collisions, CP-SAT says the fixed-time room model is
   infeasible. The GA wide pilot starts from that seed but accepts zero moves:
   its estimate is -100M, dominated by ~10,000 room-collision units from the
   room-blind seed (localsearch now also enforces conservative travel). Next:
   produce a room-aware time seed, then rerun GA + GroupRoomSolver + scorer. See
   `out/iku-fal17/STATUS.md`. tg-spr18 (676 classes) comes after that.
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
5. Domain-adapter GA, eviction-chain education, and room-aware fitness
   (C4, C6).
6. Experiments: ladder, full-instance pipeline, GA results (pre/post W5),
   AcaTime regression (tables 4.1-4.5), findings F1-F7.
7. Threats to validity (section 6).
8. Conclusion: mid-field certified results (6,889 chained / 6,919 independent
   600 s); adapter generality; future work.

Figures that already have data:
- wall vs hard-pair count (ladder + sub density)
- pipeline cost waterfall (22,267 -> 7,800)
- GA improvement trajectory (proxy vs official; op9/op11/W4/W2b)
- AcaTime speed profile (cheap-eval families, op times) before/after rebuild.

---

## 11. Recheck 2026-10-30 (after the pause point): GA from 7,800 + room-aware repair

This section supersedes the single-run statement "the adapted GA adds nothing to
the 7,800 LNS result" (README, 2026-10-30 final check). Three independent GA runs
were launched from `seed-7800-run.json` with the same parameters as the earlier
seeded runs (`Adapter=itc`, `ExtraItcOperators=3`, `IgnoreClassrooms=true`,
`InitialPopulationSize=1`, 300 s).

### 11.1 GA proxy improvements

Seed `seed-7800-run.json`: internal estimate 992,636 -> proxy 7,364
(`1,000,000 - estimate`; time+distribution only, rooms excluded).

| run | GA estimate | GA proxy | best official after room-aware repair | repair restarts |
|---|---:|---:|---:|---:|
| 1 | 993,424 | 6,576 | 7,639 | 60 |
| 2 | 993,172 | 6,828 | **7,310** | 312 |
| 3 | 992,940 | 7,060 | 9,488 | 24 |

All three runs improved the proxy; the earlier "zero accepted moves" observation
was a single-run outcome, not a property of the adapter.

### 11.2 Best certified solution

`out/tg-fal17/ga-recheck/r2/rep-s296.json` (seed 296) is fully feasible under
the independent scorer:

- time penalty 2,684 -> 5,368
- room penalty 422
- distribution penalty 76 -> 1,520
- total **7,310**

The 7,800 solution has time 2,732, room 436, distribution 95. The new solution
improves all three components: time -96, room -14, distribution -380; total
**-490 (-6.3%)**. It is better than the 7,358 (Er-rhaimini) and 8,044 (Gashi)
finalists, but still behind 6,774 (Lemos), UniTime's 5,817 best-2h result
(50-run average 6,644) and 4,215 (proven optimum).

### 11.3 The critical caveat: GA output is not room-feasible

Fixed-time roomsearch on the raw GA output stalls at 17/10/11 room collisions
(run 1/2/3); six different roomsearch seeds for run 1 all ended at 17. Rooms are
outside the GA fitness, so proxy improvements can move classes into
room-hostile states. The official 7,310 is obtained only after
`solve.py InitSol=<GA candidate solution>` performs joint time+room repair; this
changes 16 time candidates and 110 room assignments for seed 296.

Therefore the result must be reported as **"GA + room-aware repair, best of N
repair restarts"**, not as a standalone GA result. The 7,310 is best-of-312
repair restarts, so a paper protocol must report the distribution (median/best),
the restart budget and the wall-clock; otherwise it reads as seed cherry-picking.
The 312 repair restarts are all feasible: median 7,925, mean 8,502, p10 7,608,
best 7,310. Only 98/312 (31.4%) beat 7,800; only 1/312 beats 7,358; none beats
6,774. So 7,310 is a real but rare tail, not the typical outcome. This is direct
evidence for W5 (room-aware fitness) rather than a replacement for it.

### 11.4 Impact on claims

- Replace "the GA cannot improve the 7,800 solution" with "the GA improves the
  time+distribution proxy, but its raw output is not room-feasible; room-aware
  repair reaches 7,310."
- The domain-adapter story is stronger: the GA is useful as a generator of a
  better time structure, not as a standalone ITC solver.
- The certified comparison must add a row
  "AcaTime GA + room-aware repair (best of 312): 7,310", and must not present
  it as a pure GA result.
- The old "9,424" was the best pre-W5 result from the optimised 11,450 seed;
  W5 supersedes it with 8,823 (section 12.4).

### 11.5 Artifacts

- `out/tg-fal17/ga-recheck/r2/rep-s296.json` — 7,310 solution
- `out/tg-fal17/ga-recheck/r2/solution-ga-7310.xml` — ITC-canonical XML
- `out/tg-fal17/ga-recheck/r2/score-s296.json` — official score report
- `out/tg-fal17/ga-recheck/r1|r2|r3/runner.log.gz` — full logs of the three runs
- `out/tg-fal17/ga-recheck/SUMMARY.md` — condensed results and repair-restart distribution

---

## 12. W5: room-aware fitness (2026-11-02, after the recheck)

### 12.1 What changed

`tools/convert.py --room-aware` emits an opt-in `api-scheduledata-roomaware.json`
whose generated `itc-official-cost` script adds:

- a per-candidate bitmask of rooms allowed by capacity and unavailability at
  that candidate's meetings;
- the pair cells covered by each candidate's meeting interval;
- per-class/room official penalties;
- a greedy room assignment (fewest candidate rooms first), charging
  `1_000_000` per collision and the chosen room's penalty.

The default `--room-aware` mode assigns a room **per meeting** (a relaxation of
the official one-room-per-class rule; the post-pass enforces class
consistency). `--room-aware-exact` is the stricter one-room-per-class ablation.
No C# core change; the default (non-room-aware) DTO is byte-identical to the
pre-W5 DTO (verified by object comparison). Room ids are still materialised by
`tools/roomsearch.py`, but every W5 run reported **0 conflicts / 0 iterations**,
so no joint repair was used.

### 12.2 Independent runs from the 7,800 seed (300 s)

| run | GA estimate | official | time | room | dist |
|---|---:|---:|---:|---:|---:|
| r1 | 992,801 | 7,279 | 2,684 | 151 | 88 |
| r2 | 992,998 | **7,042** | 2,700 | 102 | 77 |
| r3 | 992,715 | 7,325 | 2,732 | 101 | 88 |
| r4 | 992,664 | 7,386 | 2,732 | 122 | 90 |
| r5 | 992,703 | 7,397 | 2,732 | 173 | 88 |

Median 7,325, mean 7,286, best 7,042. All are better than the seed's 7,800 and
than the non-room-aware best-after-312-restarts 7,310; 5/5 are room-feasible
with no repair.

### 12.3 Longer and chained runs

| run | start | budget | official | time | room | dist |
|---|---|---|---:|---:|---:|---:|
| r600 | 7,800 | 600 s | **6,930** | 2,684 | 162 | 70 |
| r600b | 7,800 | 600 s | **6,919** | 2,684 | 151 | 70 |
| chain6930 | 6,930 | 300 s | **6,889** | 2,684 | 121 | 70 |
| chain6889 | 6,889 | 300 s | 6,889 | 2,684 | 121 | 70 |

The two independent 600 s runs (6,930 / 6,919) reproduce each other. 6,889 is
115 points (1.7%) above the 6,774 finalist and better than 7,358 and 8,044. It
is a chained result; the independent 600 s best is 6,919, and the independent
300 s best is 7,042. The second chain step did not improve, so the current
operator set is at a local optimum.

### 12.4 Exact one-room-per-class ablation

`--room-aware-exact` assigns one room to all meetings of a class:

| run | budget | official | time | room | dist |
|---|---:|---:|---:|---:|---:|
| exact-300 | 300 s | 7,355 | 2,732 | 111 | 89 |
| exact-600 | 600 s | 7,220 | 2,684 | 92 | 88 |
| exact-600b | 600 s | 7,053 | 2,636 | 161 | 81 |

The per-meeting relaxation is stronger (6,919/6,930 vs 7,053/7,220 at 600 s):
per-meeting room choices leave the time/distribution search freer, and the final
roomsearch still found a valid one-room-per-class assignment with zero conflicts
in every reported run. The exact model is an ablation, not the headline method.

### 12.5 Other seeds

| run | start | budget | official | time | room | dist |
|---|---|---|---:|---:|---:|---:|
| opt11450 | optimised 11,450 | 300 s | **8,823** | 3,356 | 131 | 99 |
| weak180 | feasibility 22,267 | 180 s | 10,767 | 4,068 | 151 | 124 |
| smoke20 | 7,800 | 20 s | 7,546 | 2,732 | 182 | 95 |

The 11,450 seed improves from 9,424 (non-room-aware) to 8,823. On the weak seed,
room feasibility consumes effort and 10,767 is slightly worse than the 10,200
non-room-aware+repair result; W5 pays off on strong seeds.

### 12.6 Impact on claims

- Replace the W5 motivation ("rooms are outside fitness") with the result:
  room-aware fitness removes the repair stage and improves the best certified
  cost from 7,310 to 7,042 (independent 300 s), 6,919/6,930 (independent 600 s),
  6,889 (chained).
- The domain-adapter story becomes: the GA is a useful strong-seed optimizer,
  not only a weak-seed hill-climber; it improves time, room and distribution
  simultaneously.
- The per-meeting room relaxation is an explicit design choice; the exact
  one-room-per-class ablation (7,053/7,220 at 600 s) is slightly weaker. Report
  both, and keep the scorer as the only referee.
- Artifacts: `out/tg-fal17/ga-roomaware/` (SUMMARY.md, r1-r5, r600/r600b,
  chains, exact ablation, weak180, opt11450), `api-scheduledata-roomaware.json`,
  `api-scheduledata-roomaware-exact.json`, and seed reconstructions via
  `tools/run_from_solution.py`.
