# AcaTime × ITC 2019 benchmark bridge

Adaptation of ITC 2019 (PATAT 2018; Müller, Rudová, Müllerová) competition
instances to AcaTime's solver. The transformation itself needs no algorithm
changes; the later GA adaptation is strictly opt-in (defaults preserve the
original AcaTime behaviour — see the GA sections below). All artifacts live here.

## Scientific framing

This is an *optimum-preserving transformation*: the instance semantics (candidate
times `(days,start,length,weeks)` with penalties, candidate rooms with penalties,
room unavailability/travel, distribution constraints, weighted cost) are mapped
1:1 onto AcaTime's season/slot/script model. Any timetable AcaTime produces maps
back to exactly one ITC solution, scored by `tools/score.py` implementing the
official PATAT-2018 formulas. Results are therefore **official ITC 2019 costs**.

**Instance scale.** tg-fal17 is an **Early/Small** ITC 2019 instance: 711
classes, 36 courses, no students (official table). It is not one of the largest:
the Early set alone goes up to 2,641 classes, and the medium/late sets include
agh-fal17 (5,081), pu-proj-fal19 (8,813), muni-pdfx-fal17 (3,717) and
iku-spr18 (2,782). Its difficulty comes from constraint density (79,299 hard
class pairs, 459 hard distributions), not raw size. The 6.9k result is a
small-instance result; iku-fal17 (2,641, no students) is the natural next scale
test.

Known deviations (documented, all conservative / guidance-level only):

1. **Search-side hard-constraint checks are conservative.** The solver rejects a
   candidate if *any* pair of matching candidate patterns violates the formula;
   the official check uses the finally chosen pattern. This can forbid some valid
   solutions but never admits an invalid one.
2. **SameAttendees travel:** rooms are not visible to constraint scripts, so the
   solver enforces `gap >= max_travel(candidate rooms)`; the scorer applies the
   exact room-dependent rule.
3. **Room preference is not optimized by default.** The standard conversion and
   post-pass (`tools/post.py`) assign rooms at class granularity (one room per
   class, respecting unavailability and occupancy), and the default GA objective
   excludes the room criterion (weight 1 in tg-fal17). The opt-in
   `--room-aware` conversion adds a room-feasibility/penalty proxy to the GA
   fitness; the official room assignment still happens in the post-pass and the
   scorer remains the referee (see W5 below).
4. **Student sectioning**: not modeled. For tg-fal17 the student weight is 0 and
   there are no students, so costs are exact. Student-bearing instances would be
   "handicapped" runs (fixed external sectioning) and must be labeled as such.
5. **Room capacity is not compared with class limit.** Per ITC FAQ I1, a room
   listed in a class domain is already suitable; the competition data has
   already applied capacity/equipment filters. The scorer and room tools now
   follow this rule. This matters for `iku-fal17` (many class limits exceed the
   metadata capacity of their listed rooms), and it is required for official
   comparability.

## Encoding (see `tools/scripts_gen.py` docstring)

* Season grid: `nrWeeks × 7` days from a nominal Monday; pairs = distinct
  candidate start times (11 for tg-fal17).
* One class = one GroupSubject (`Id = classId`); `NumberOfLessons` = meetings of
  one chosen candidate; slots `LessonNumber` 1..m; one DefinedSeries entry per
  slot (`NumberOfLessons=1`, `StartInAnyWeek=true`) so the weekly-series
  machinery is neutralized.
* Synthetic per-class teacher (900_000+classId) ⇒ the built-in teacher-busy rule
  doubles as an intra-class slot index; synthetic per-class group (2_000_000+cid)
  and per-class classroom type (700_000+cid) restrict rooms to the class's
  candidate list.
* Inter-class semantics live in generated Roslyn scripts:
  * *Unitary constraint* shapes each slot's (date,pair) domain to the class's
    candidate patterns (Load-time pruning; avg 19 options/slot for tg-fal17).
  * *Slot validators*: hard SameAttendees/NotOverlap via cluster groups
    (3_000_000+i / 3_100_000+i, which also feed the built-in forward-checking
    index); hard SameTime/SameDays via per-class partner lists on the teacher
    index; intra-class pattern consistency (all meetings from ONE candidate).
  * *Schedule estimation*: official-cost proxi = 1_000_000 − w_time·ΣtimePen −
    w_dist·ΣsoftPairPen − 1e9·(mixed/hard violations) − 10M·(unsupported soft).
    With `--room-aware`, also − roomPen − 1e6·roomCollisions (W5).
  * *Slot value estimation*: candidate time-penalty guidance (higher = better).

## Pipeline

```
data/<instance>_reduced.xml          ITC 2019 reduced instance (DTU figshare)
tools/convert.py                     -> out/<inst>/api-scheduledata.json + meta.json
runner/ (AcaTime.ItcRunner)          local solver host (no server, no DB);
                                     replicates ScheduleGeneratorHost wiring
tools/post.py                        candidate pinning + room consolidation
                                     -> out/<inst>/run-...-sol.json
tools/run_from_solution.py           inverse: scored solution -> runner seed
tools/score.py                       official validation + cost
                                     (+ --emit-xml for ITC-canonical solution)
```

Example (deterministic DFS):

```
dotnet run --project itc2019-benchmark/runner -c Release -- \
  itc2019-benchmark/out/tg-fal17/api-scheduledata.json \
  itc2019-benchmark/out/tg-fal17 default \
  MaxIterations=2 TimeoutInSeconds=900 ResultsCount=2
python3 tools/post.py out/tg-fal17/meta.json out/tg-fal17/run-default-*.json
python3 tools/score.py data/tg-fal17_reduced.xml out/tg-fal17/run-default-...-sol.json
```

Runner parameters (AcaTime `AlgorithmParams`): `ResultsCount MaxIterations
TimeoutInSeconds SlotsTopK DomainsTopK SlotsTemperature DomainsTemperature`.
Note `TimeoutInSeconds` is the TOTAL budget; per-attempt budget =
`Timeout × parallelism / MaxIterations`. Deterministic when
`SlotsTopK<2 && DomainsTopK<2` (both parallel attempts then share one
trajectory). Randomized restarts: `SlotsTopK=3 DomainsTopK=3 SlotsTemperature=5
DomainsTemperature=5 MaxIterations=8` (uses `Random.Shared`).

## Reference values (tg-fal17)

* proven optimum 4215 (DSU matheuristic + MIP proof), competition weight set
  time=2 room=1 distribution=20 student=0; 711 classes, 23 rooms, 14×7×288 grid,
  12 873 candidate times, 829 meetings (after DTU reduction), 0 students.

## First results — tg-fal17 feasibility/cost ladder (2026-10-16)

All solutions validated by the independent scorer (`tools/score.py`, official
PATAT-2018 formulas). Subsets are BFS cuts over the constraint graph from the
highest-degree class (617); every subset contains the previous one.

| classes | feasible | official cost (t+r+d) | notes |
|---|---|---|---|
| 40   | yes | 0      | solved in 0.1 s (zero penalties found) |
| 100  | yes | 200    | 0.1 s |
| 200  | yes | 710    | 0.1 s |
| 400  | yes | 5564   | 2 of 4 parallel attempts completed in 120 s |
| 500  | 499/500 | 6124 (partial) | 2 of 8 attempts completed in 180 s; 1 class unplaced by depth-1 room repair |
| 550  | no | — | 0 complete assignments in 270 s (6 attempts) |
| 600  | no | — | 0 in 180 s |
| 698  | no | — | 0 in 180 s |
| 711 (full) | no | — | fixed validator, 900 s deterministic: 0 complete assignments, depth ~290/829 |

Parameters: DFS multi-start, `MaxIterations=4..8 SlotsTopK=3 DomainsTopK=3
SlotsTemperature=10 DomainsTemperature=10`, per-attempt budget ≈
`Timeout×cores/2/MaxIterations`. Room consolidation: greedy + repair
(alternative candidate times, depth-1 eviction); final referee = scorer.

Take-aways so far:
1. The transformation + scorer pipeline is **sound end-to-end** (independent
   scorer validates feasibility and computes official costs).
2. AcaTime's constructive DFS solves cut instances up to ~500 classes in
   seconds and finds zero-penalty solutions on small cuts.
3. A sharp feasibility wall appears between 500 and 550 classes of THIS cut
   ordering (the BFS pulls in the giant 100+ class SameAttendees clusters).
   This is the DFS's scalability limit under ~1 min/attempt budgets, not a
   pipeline soundness issue.

## GA vs Default (2026-10-16, same cuts, same estimation)

| cut | Default (best official proxi) | GA (same budget + kicks on) | GA effect |
|---|---|---|---|
| sub200 | 999520 (cost 710) | 999520 — converged in 2 s of GA lane, `ilsActive=False` | none |
| sub400 | 995156..995180 (cost ~5564) | 995180 — no improving move found | none |

Reading: on cuts where the constructive DFS already reaches near-optimal, the GA
confirms but cannot improve. Hypothesis (tested next): the GA's operators are
series-oriented (chain-relocate of weekly series); our ITC encoding uses
one-meeting series, so operators degrade to single-slot moves and the search
stagnates. Operator adaptation is algorithm-side work (currently out of scope
by the "do not change the algorithm" constraint).

## Incremental solving (pinning) — status

Naive pinning of a smaller cut's solution fails for two now-understood reasons:
1. constraint sets of growing BFS subsets are NOT monotone: new hard constraints
   activate between already-pinned classes (solved-class solution violates them
   by construction);
2. conservative search-side rules (max-travel for SameAttendees) over-reject
   legal pinned placements.
A pin-aware travel fix + fixpoint unpinning was implemented
(`tools/make_pin.py`), but the pinned phase still dies instantly: with fixed
times, any conservative rejection is fatal. Component decomposition does not
help: the hard-constraint graph of tg-fal17 has one 696-class component.
Conclusion: full-instance feasibility requires solver-side capability
(propagation or operator adaptation), not pipeline work.

## Second instance attempt: tg-spr18 (2026-10-16, later session)

tg-spr18 (676 classes, 16 weeks, proven opt. 12704) required extending the
constraint stack: DifferentDays and Precedence now enforced as hard constraints
in the validator (with the conservative ∀-form over candidate pairs), and the
estimator no longer penalizes room-based soft types (SameRoom) it cannot see —
the scorer accounts them exactly.

Status: full instance and a 300-class cut did not complete under ~1 min/attempt
multi-start (same propagation wall as tg-fal17; this instance is structurally
harder: hard DifferentDays/Precedence couples classes further). The tg-fal17
ladder results above stand; tg-spr18 needs the same solver-side work.

## Experiment: selective cluster groups / built-in FC pruning (2026-10-19)

Mechanism: each hard SameAttendees / NotOverlap distribution constraint with
<= CLUSTER_CAP classes shares an extra Group id (a clique of the must-not-
overlap graph, so the built-in same-group no-overlap check + ForwardCheck
prune exact (date, pair) collisions early). Own group stays first — the
slot-priority script reads Groups.First() for MRV metadata.

Results (DFS multi-start, MaxIterations=4, TopK=3, temps=10, 180 s; "depth"
= deepest assignment step of surviving attempts):

| cut | cap=0 (baseline) | cap=30 | cap=100 | cap=inf |
|-----|------------------|--------|---------|---------|
| sub500  | 6074 (1 no-room) | 7162 feasible | — | 7162 feasible |
| sub550  | infeasible | depth ~99-182 | depth ~196 | depth ~227 |
| sub600  | infeasible | depth ~117 | depth ~219 | depth ~138 |
| full 711 | depth ~290 | — | — | depth ~162, infeasible |

Findings:
1. Cluster groups do NOT lift the 550-class wall at any cap. The wall is
   structural: the 8 giant SA/NO constraints (67-174 classes) late-bind under
   shallow arc-consistency, and extra group pruning neither recovers them nor
   avoids doomed branches (full-instance depth actually drops to ~162 with
   clusters: branches fail earlier without recovering).
2. sub500 stays feasible in all configs (~6-7 k cost) — pipeline health
   confirmed after the pre-existing data refresh (validator now covers
   DifferentDays/Precedence hard, estimator skips room-based soft types).
3. Converter default: CLUSTER_CAP=0 (off). The mechanism stays available via
   one constant; giant-clique clustering is not useful as-is.

Conclusion: feasibility beyond ~500 classes requires algorithm-side work
(selective propagation over the giant constraints in the DFS validation arc,
or a restart/repair strategy sensibility to late-binding constraints).

## FULL INSTANCE FEASIBILITY — local-search layer (2026-10-30)

The constructive DFS wall (>=550 classes) was bypassed by a dedicated
feasibility layer in Python, following the paradigm that actually solved this
benchmark (matheuristic/local search, cf. DSU's 4215):

  tools/localsearch.py  min-conflicts over class -> candidate-time patterns
                        (hard constraints = exact official pairwise formulas,
                        imported from score.py; forced-room pairs for
                        singleton-room classes; blocking-penalty tie-break)
  tools/roomsearch.py   min-conflicts room assignment (capacity/unavailability,
                        no double-booking, penalty-aware)
  tools/solve.py        orchestrator: time LS -> room LS -> joint moves ->
                        deadlock breaker -> exhaustive depth-1 repair
  tools/score.py        independent referee (official PATAT-2018 formulas)

Result (tg-fal17 reduced, 711 classes):

| seed | feasible | official cost | time | room | dist |
|------|----------|---------------|------|------|------|
| 31   | YES (0 viol) | 22267 | 7628 | 591 | 321 |
| 33   | YES (0 viol) | 22890 | 8176 | 678 | 293 |
| others (8+ seeds) | no (exactly 1 room collision) | — | — | — | — |

Artifacts: out/tg-fal17/sol-localsearch-full.json and
out/tg-fal17/solution-localsearch.xml (ITC-canonical solution XML).

Key structural findings from the wall work:
1. The DFS wall appears exactly when the giant SA cliques enter the cut
   (sub400: ~6.2k pairs -> sub550: ~49.7k pairs). It is structural, not a
   propagation-tuning artifact: cluster groups (any cap), script-based domain
   propagation, quantifier semantics, slot priority and room-blind search all
   leave the wall intact.
2. Room feasibility must inform the TIME search: class 43 (singleton room 1)
   and class 57 (singleton room 2) sitting on the fixed slot of the forced
   pair 533/673 (identical single time candidate, room pool {1,2,7}) render the
   slot room-infeasible. A blocking-penalty tie-break plus joint moves resolve
   it; plain room min-conflicts cannot (no time freedom).
3. Feasibility success rate is seed-dependent (~2/12 full attempts); the
   remaining failures are a single stuck room collision at that cell.

Cost gap vs optimum 4215 is dominated by soft distribution penalties (weight
20): dist=321 costs 6420 of the 22267. The feasibility layer ignores the
official cost; a cost-aware local-search phase (or GA seeded inside the
feasible space) is the natural next step for gap reduction.

## GA on ITC2019 full instance — seeded measurement (2026-10-30)

Missing link identified in the code: GeneticScheduleAlgorithmUnit builds its
initial population by CloneFromUnit() on Default units — GA founders ARE
Default DFS outputs. On 711 classes that construction yields nothing. Data-side
pinning cannot fix it: 647/711 classes sit in giant hard constraints (630 have
>=50 hard partners), so pinning the hard core freezes ~90% of the instance.

Solution: SeedSchedule support in the algorithm layer (both copies of
DefaultScheduleAlgorithmUnit + AlgorithmParams, Default and Genetic projects):
when Parameters.SeedSchedule points to a runner-style JSON, the unit starts
from that assignment (all slots assigned) WITHOUT narrowing candidate domains,
so operators can explore. Seed candidates come from the local-search pipeline
(sol-cost-optimized-11450.json).

Results:

| run | result |
|-----|--------|
| default, seeded | 829/829 slots applied in <1s, proxy 989016 |
| genetic, seeded, 2000 iterations, 9 operators | best = seed score; every operator: reward 0, ~223 attempts each; ILS 166+ episodes "no acceptable perturbation" |
| official scorer on GA output | feasible, cost 11440 (seed baseline 11450) |

Conclusion: the current GA cannot improve a feasible ITC solution — its
operator set is structurally mismatched to the candidate-pattern encoding
(one-meeting series, distinct pattern candidates). The feature now exists to
re-run the same experiment after operator adaptations.

Artifacts: out/tg-fal17/seed-feasible-run.json,
out/tg-fal17/sol-cost-optimized-11450.json,
out/tg-fal17/run-genetic-20261030-112037.json (+ -sol.json).

## GA operator adaptation for ITC (2026-10-30)

Goal: make the GA able to improve ITC solutions WITHOUT changing the behaviour
of the original operators on the original task. Added, behind parameters:

* `SeedSchedule=<run.json>` — start units from an externally found feasible
  schedule (all slots assigned; candidate domains stay full). Both Default and
  Genetic unit copies support it.
* `ExtraItcOperators=N` — enables ITC operators 9..(8+N) in the GA cycle;
  default 0 keeps the original 9-op cycle byte-identical.
* `MutationDiagnostics=1` — temporary scan telemetry.

New operators (old ones untouched):
* op9 ITC-CLASS-MUTATE: domain scan of a whole class, ITC mode;
* op10 ITC-DOUBLE-CLASS-MUTATE: two sequential class scans (plateau escape).

Root causes found while adapting (both are structural, not tuning):
1. `GroupAndFilterSeries` marks EVERY 1-lesson series with
   `IsLowDaysDanger = true` (the "last week is incomplete" test is trivially
   true when the series occupies one cell). All mutation/chain operators filter
   `!IsLowDaysDanger` => in the ITC encoding EVERY class is invisible to the
   whole GA operator set. ITC mode bypasses this filter.
2. Mutation scanning prefers series with the FEWEST available domains
   (cheapest scan) and caps the pool at 8 — in ITC that selects exactly the
   unmovable single-domain classes. ITC mode scans the full movable pool.

Measured (seeded from the certified feasibility solution, proxy cost 21676,
official 22267):

| config | best est | proxy | official after room repair |
|--------|----------|-------|----------------------------|
| seed (no GA) | 978324 | 21676 | 22267 |
| op9, 180 s, 1 lineage | 985264 | 14736 | 17769 |
| op10, 180 s, 1 lineage | 982892 | 17012 | not scored |
| portfolio 0..12, 300 s | 978324 | 21676 | unchanged |
| op9, 600 s, 1 lineage | 986352 | 13648 | **16008** |
| op9 seeded from optimized solution (11450) | 989216 | 10784 | (pending room pass) |

Findings:
* The adapted operator DOES improve ITC solutions: proxy -32% in 3 minutes
  from the feasibility seed; official cost 22267 -> 17769 (feasible).
* Portfolio mixing fails to accumulate gains: legacy ops mutate population
  members IN PLACE and can leave them worse (their own comment), so op9's
  improvements are found on degraded states and the frozen best never rises.
  Operator isolation (OnlyOperation=9) is required until the legacy ops are
  made non-destructive.
* From the optimized seed (11450, already a near-local-optimum of the same
  proxy) the adapted GA gains only +200 proxy — consistent with hill-climbing
  from a strong baseline.
* Best certified adapted-GA result: official cost 16008 (feasible, scorer
  verified), i.e. -28% vs the feasibility seed, but still above the standalone
  cost-optimizer result 11450 — the GA is a working but slower hill-climber on
  this encoding.

Artifacts: out/tg-fal17/run-genetic-20261030-113621.json (+ -sol.json),
out/tg-fal17/sol-ga-op9-roomfixed.json,
out/tg-fal17/run-genetic-20261030-115755.json (+ -sol.json),
out/tg-fal17/sol-ga-op9long-roomfixed.json (official 16008).

## Pushing the official cost: targeted LNS (2026-10-30, later)

The feasibility layer's cost optimizer (single-class moves) plateaued at proxy
10984 / official 11450. Two follow-up searches were built:

* tools/lns.py — generic ruin & recreate (proxy 10260 in 60 s; slow progress).
* tools/sa.py — cost-weighted min-conflicts allowing temporary hard violations
  (no net gain; greedy coordinate descent).
* tools/targeted.py — TARGETED LNS: pick a class with positive cost, try each
  cheaper candidate, EVICT exactly the classes blocking that candidate
  (`violated_partners`), pin the target, greedily reinsert the evicted ones.
  Hard-feasible at every accepted state; soft constraints (bitmask formulas)
  are in the objective.

Results (tg-fal17 reduced, official scorer as referee):

| stage | official cost | time | room | dist |
|-------|---------------|------|------|------|
| feasibility seed (v31) | 22267 | 7628 | 591 | 321 |
| cost optimizer (opt711) | 11450 | 4132 | 466 | 136 |
| targeted LNS, 120 s | 9041 | 2836 | 529 | 142 |
| targeted LNS, warm-started 240 s | 7938 | 2796 | 446 | 95 |
| targeted LNS, second warm start (best) | **7800** | 2732 | 436 | 95 |

Context vs official ITC2019 (tg-fal17 reduced): proven optimum 4215
(Holm/Mikkelsen); competition finalists 6,774 (Lemos), 7,358 (Er-rhaimini),
8,044 (Gashi), with Holm and Rappos also reaching 4,215; UniTime's 2-h result
is 5,817 (journal Table 7; the earlier 50-run 2-h experiment reports best
5,795 and average 6,644). 7800 is between the 7,358 and 8,044 finalist results
— lower mid-field among finalists, 1.85x the optimum, but above both UniTime
figures. The earlier "UniTime out-of-box 8,990" was a misreading: 8,990 is the
ITC 2019 first milestone (M1), not a solver result.
Remaining gap is dominated by soft SameDays violations (83 units = 1660) and
time penalties 2732 (x2).

Artifacts: out/tg-fal17/sol-targeted-7800.json,
out/tg-fal17/solution-targeted.xml (ITC-canonical).

Neighborhood saturation: six independent 600 s warm-start runs from the 7800
solution found ZERO improvements (proxy 7364 unchanged, ~38k iterations each)
— the targeted single-eviction neighborhood is exhausted there. Further gains
require structurally richer moves (multi-level eviction chains, soft-SD-aware
pattern rewrites, or MIP-based large neighborhoods), not more repetitions.

GA on top of the 7800 solution (2026-10-30, final check): seeded op9 run,
300 s, 1 lineage — best stayed 992636 (= seed proxy 7364), zero accepted
mutations. This was a single-run outcome and is superseded by the recheck below.

## Recheck: 3 GA runs from 7,800 + room-aware repair (2026-10-30 late)

Three independent 300 s runs from `seed-7800-run.json` with `Adapter=itc`,
`ExtraItcOperators=3`, `IgnoreClassrooms=true`, `InitialPopulationSize=1`:

| run | GA estimate | GA proxy | best official after repair | repair restarts |
|---|---:|---:|---:|---:|
| 1 | 993,424 | 6,576 | 7,639 | 60 |
| 2 | 993,172 | 6,828 | **7,310** | 312 |
| 3 | 992,940 | 7,060 | 9,488 | 24 |

All three runs improved the time+distribution proxy (seed proxy 7,364), so the
adapter is not inert on the 7,800 solution. However, the raw GA output is
**room-infeasible**: fixed-time roomsearch stalls at 17/10/11 collisions. The
official cost appears only after `solve.py InitSol=<GA output>` performs joint
time+room repair. The best certified solution is **7,310** (time 2,684, room 422,
distribution 76), better than 7,800 by 490 points and better than the 7,358 and
8,044 finalists; it remains behind 6,774, UniTime's 5,817 best-2h result
(average 6,644) and the 4,215 optimum. This is a "GA + room-aware repair, best of 312 restarts" result, not a
standalone GA result; it is direct evidence for W5. Artifacts:
`out/tg-fal17/ga-recheck/r2/rep-s296.json` and `solution-ga-7310.xml`.

## W5: room-aware GA fitness (2026-11-02)

The recheck above showed the missing term: rooms are outside the GA objective,
so raw GA outputs are room-infeasible and only become scoreable after joint
repair. W5 adds an **opt-in room-aware ITC objective** at conversion time:

```bash
python3 tools/convert.py data/tg-fal17_reduced.xml . --room-aware
# writes api-scheduledata-roomaware.json; default DTO is unchanged
```

The generated `itc-official-cost` script now also computes a greedy room
assignment for the current time structure: allowed rooms (unavailability; room
capacity is not compared with class limit, per ITC FAQ I1) per candidate, pair
cells covered by each meeting interval, per-class/room penalties, `1e6` per
room collision on small instances. The default `--room-aware`
mode assigns a room per meeting (a relaxation of the official one-room-per-class
rule); `--room-aware-exact` is the stricter one-room-per-class ablation. It is
generated code only — no C# core change, no effect on the default DTO
(byte-identical object verified).

Five independent 300 s runs from the certified 7,800 seed, same GA parameters,
then `roomsearch.py` to materialise rooms (it reported **0 conflicts and 0
iterations** in all runs) and the official scorer:

| run | GA estimate | official | time | room | dist |
|---|---:|---:|---:|---:|---:|
| r1 | 992,801 | 7,279 | 2,684 | 151 | 88 |
| r2 | 992,998 | **7,042** | 2,700 | 102 | 77 |
| r3 | 992,715 | 7,325 | 2,732 | 101 | 88 |
| r4 | 992,664 | 7,386 | 2,732 | 122 | 90 |
| r5 | 992,703 | 7,397 | 2,732 | 173 | 88 |

Median **7,325**, best **7,042** — better than the non-room-aware best-after-312-
restarts result (7,310) and all five runs are room-feasible without repair. Two
independent 600 s runs reached **6,930** and **6,919** (time 2,684, room
162/151, dist 70). Two chained 300 s runs from the 6,930 solution reached
**6,889** (room 121), 115 points (1.7%) above the 6,774 finalist; the second
chain step made no official progress. Report the chain separately from
independent runs.

The exact one-room-per-class ablation (`--room-aware-exact`) is slightly weaker
at 600 s: 7,220 / 7,053. The per-meeting relaxation leaves the time/distribution
search freer; the final roomsearch still found a valid one-room-per-class
assignment with zero conflicts in every reported run.

Other seeds: optimised 11,450 -> **8,823** in 300 s (vs 9,424 non-room-aware);
feasibility 22,267 -> 10,767 in 180 s (slightly worse than the 10,200
non-room-aware/repair result — room feasibility consumes search effort on weak
seeds). Full tables and artifacts: `out/tg-fal17/ga-roomaware/SUMMARY.md`.

Caveats: the default GA room objective is a per-meeting relaxation, and it is a
greedy proxy (actual room penalty can move without a proxy move); room ids are
still materialised in the post-pass; the 6,889 chain is not an independent-run
statistic. This does not address tg-spr18's hard SameRoom (W6).

## W6: iku-fal17 and hard room constraints (2026-11-03, in progress)

`iku-fal17` (competition-reduced, 2,641 classes / 214 rooms / no students) was
converted successfully. Time feasibility is easy (0 violations in 44 s), but it
has **102 hard SameRoom groups** and a room-hostile time structure.

Done so far:

- **Capacity rule corrected**: the ITC FAQ says class limit is not compared with
  room capacity; room lists are already suitable. Capacity filters were removed
  from the scorer and room tools. tg-fal17 scores are unchanged.
- **W6a GroupRoomSolver** in `tools/roomsearch.py`: union-find of required
  SameRoom groups, one room per group, allowed-room intersection, group
  occupancy. It recognizes all 102 groups on iku.
- **W6b `tools/roomrepair.py`** prototype: peak-concurrency, no-room and
  SameRoom-common-room penalties, plus per-cell matching deficiency. It removes
  the 263-class peak overload, but the time structure still has ~24k matching
  deficiency and ~1.8k room collisions; the fixed-time room model is
  infeasible (CP-SAT confirms `INFEASIBLE`).
- **>31-room GA support implemented**: the generated objective now uses
  per-candidate room-index lists plus word-packed occupancy instead of a 32-bit
  mask. iku produces a 60 MB DTO and compiles. The default (non-room-aware) DTO
  remains byte-identical.
- **Room-feedback seed**: `tools/roomfeedback.py` cuts room collisions from
  1,834 to **70** (5 unique class pairs × 14 weeks). CP-SAT still says the fixed
  time structure is infeasible; the last pairs need a multi-class/time-room
  move.
- **GA pilot**: from the 70-conflict seed the estimate is `-72,547,214`
  (down from `-100,042,202`) but the GA still accepts **zero moves**. No
  official iku score.

**tg-spr18 certified** (2026-11-03): after fixing an asymmetric Precedence
bug in the time search, the first seed is feasible at 83,836. Full-soft LNS,
whole-group ruin (`GroupRuin=1`), and the soft-SameRoom room optimiser
(`tools/roomopt.py`) produce a **23,148** seed; a 600 s room-aware GA plus final
roomopt reaches **22,180 official** (time 750, room 460, dist 1,011), with
0 hard and 0 room violations. This is a 59.1% improvement over the earlier
54,224 result. Reference: optimum 12,704; UniTime 2-h best 16,140 / average
20,418. Relative position is now 1.75x / 1.37x / 1.09x (optimum / UniTime best
/ UniTime average), close to average parity but still behind tg-fal17's
1.63x / 1.18x / 1.04x. Details: `out/tg-spr18/STATUS.md`.

**lums-fal17 certified** (2026-11-05): third institution/dataset (502
classes, 97 rooms, 20 weeks, 0 students). The first feasible seed was 2,598;
full-soft LNS plus peak/matching room repair, room feedback and a targeted
319/489 repair improve it to **1,602** (time 300, room 517, distribution 97;
0 hard/room violations). Reference: best 349, UniTime 398 / 411; so this is
a feasible third instance but not yet competitive. Details:
`out/lums-fal17/STATUS.md`.

**lums-spr18 certified** (2026-11-06): 487 classes, 73 rooms, 20 weeks,
0 students, no hard SameRoom. Time-feasible in 0.46 s; peak-only roomrepair
and roomfeedback produce a feasible seed at 1,417, then full-soft LNS plus
room repair improves it to **826** (time 72, room 387, distribution 59;
0 hard/room). Reference best 95 / LB 24; still a feasibility/seed result, not
yet competitive. Details: `out/lums-spr18/STATUS.md`.

Next: resolve the last five room pairs with a small CP-SAT/LNS time+room
neighborhood, then rerun GA + GroupRoomSolver + scorer. Details:
`out/iku-fal17/STATUS.md`.

## Original-task regression status (2026-10-30)

Safety argument for the original GA (real university scheduling task):
all ITC-related additions are opt-in with proven-off defaults:
`SeedSchedule=null`, `ScriptForwardCheck=0`, `ExtraItcOperators=0` (original
`% 9` cycle), `MutationDiagnostics=false`. The series operators, their order
and RNG consumption are untouched; ops 9/10 are unreachable unless enabled.

Checks performed:
1. Original-task benchmark dataset (830 groups, 7485 slots)
   (benchmark-results/cheapeval-bench-20260830/api-scheduledata.json):
   Default -> 2 results (est 152440); Genetic -> 2 results (est 163060),
   with all ITC features off. Algorithms run normally.
2. Real API flow (Docker server on :5000, AcaTime.ScheduleGenerator):
   data loads, run aborts inside DefaultScheduleAlgorithm.GroupAndFilterSeries
   ("no available domain values") — code path NOT modified by this work; the
   failure is caused by the currently over-constrained test data set (user was
   testing the constraint generator). Regression comparison on clean season
   data remains to be done when that data is reset.

Second ITC instance (tg-spr18): converter/feasibility works (feasible in 0.2 s),
but the instance contains HARD SameRoom (1 constraint) and hard Precedence;
the room phase does not yet enforce hard SameRoom, so official feasibility
needs that extension. tg-fal17 results stand.
\nNext-phase plan (GA adapters, work packages, targets, invariants): see PLAN-ITC-GA.md.\n
Paper materials (consolidated results, findings, artifacts, next steps): see RESULTS-AND-FINDINGS.md.
