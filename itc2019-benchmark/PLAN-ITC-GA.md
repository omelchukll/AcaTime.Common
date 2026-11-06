# PLAN: making the AcaTime GA competitive on ITC2019 (without touching AcaTime behaviour)

Status date: 2026-10-30. This document is the working brief for the next phase:
the user will assign ITC-improvement tasks; this records the plan, constraints,
evidence and acceptance criteria so nothing is lost between sessions.

---

## 0. Hard invariant (non-negotiable)

The AcaTime GA (real university scheduling) must behave EXACTLY as today.

- The series operators (`PopulationChainRelocate`, short/long-series mutations,
  swaps, destroy-repair, hotspot), their order, defaults and RNG consumption
  are NOT changed.
- All ITC work is additive and opt-in: new adapters/operators behind parameters
  with off-by-default semantics; `ExtraItcOperators=0` keeps the original
  `% 9` cycle; `SeedSchedule=null` keeps the original DFS start.
- Any refactor is a pure extraction first, proven by a regression run:
  the same season through the generator before/after, same config/seeds,
  identical schedules/scores (deterministic) or statistically identical
  (randomised).
- Changes to legacy operator behaviour (e.g. the known in-place destructive
  accumulation bug) are a SEPARATE, explicitly measured change — not bundled.

**Answer to "will ITC work improve AcaTime?":** No, by design. ITC improvements
live in ITC adapters/operators and will neither improve nor degrade AcaTime.
Any generic improvement (e.g. cheaper clones) is back-ported only deliberately,
as its own change, with its own AcaTime benchmark evidence.

---

## 1. Current certified state (what exists today)

### ITC pipeline (independent of the GA)
Feasibility + optimisation layer in `itc2019-benchmark/tools/`:
`localsearch.py` (hard-feasible min-conflicts) -> `solve.py`/`roomsearch.py`
(rooms) -> `opt711`/`targeted.py` (cost) -> `score.py` (official referee).

- tg-fal17 (reduced): **7,800 official**, fully feasible, ITC-canonical XML
  (`out/tg-fal17/solution-targeted.xml`).
  Components: time 2,732 (x2), room 436, dist 95 (x20).
- Baseline ladder: feasibility seed 22,267 -> optimizer 11,450 -> targeted LNS
  9,041 -> 7,938 -> **7,800**.
- Reference: proven optimum 4,215 (Holm/Mikkelsen); competition finalists
  6,774 / 7,358 / 8,044 (plus 4,215 for Holm and Rappos); UniTime 2-h best
  5,817, 50-run average 6,644. So 7,800 sits between the 7,358 and 8,044
  finalist values, but above both UniTime figures.

### GA on ITC (adapted operators, measured)
- `SeedSchedule` starts units from a feasible schedule without narrowing
  domains; GA founders come from Default units otherwise.
- Two opt-in operators: op9 ITC-CLASS-MUTATE (class domain scan, ITC mode),
  op10 ITC-DOUBLE-CLASS-MUTATE (two sequential scans).
- Root causes fixed for ITC mode only:
  1. `GroupAndFilterSeries` marks every 1-lesson series `IsLowDaysDanger=true`;
     all legacy operators filter `!IsLowDaysDanger` => every ITC class was
     invisible to the operator set.
  2. Mutation scan preferred the cheapest (fewest-domain) series, i.e. the
     unmovable single-domain classes in ITC; ITC mode scans the movable pool.
- Measurements:
  - weak feasibility seed (22,267 official): GA op9 600 s -> **16,008** official
    (-28%); 180 s -> 17,769.
  - optimised seed (11,450): op9 adds only +200 proxy.
  - saturated 7,800 seed: **zero** improvement (best = seed, no accepted moves).
  - portfolio mixing legacy ops -> no accumulation (legacy ops mutate
    population members in place and can leave them worse).
- Honest conclusion: the GA is a working but weak single-class hill-climber on
  ITC; it cannot compete with the LNS or the official solvers as-is.

### AcaTime side (regression evidence)
- Fresh-build behaviour equals the Aug-30/Sep-02 benchmarks: CheapEval
  decomposes all six rules (init ~0.8 s), ops 11-19 ms, loop time-bound ~60 s,
  ~3k mutations; e.g. seeds 175,100 / 143,430 / 186,550 -> GA 247,750 (+33%),
  saved via API (:5129), "Роботу завершено", calculate 62 s.
- LESSON: always `dotnet build -c Release` before generator runs; `--no-build`
  with stale binaries was the cause of the "cheap-eval is dead" scare.

---

## 2. Target architecture (one GA core + domain adapters)

```
GeneticScheduleAlgorithmUnit (core: population, selection, acceptance,
        diversity, HGT, islands)
        |
        +-- IScheduleSemantics (adapter interface)
              |-- SeriesAdapter  (existing AcaTime operators, byte-identical)
              |-- PatternAdapter (ITC: class->time-pattern genome,
                                  eviction education, pattern crossover)
```

Adapter responsibilities: enumerate feasible moves, delta-cost evaluation,
repair/education, crossover. Core knows nothing about series or patterns.

Acceptance: the same core binary runs both domains; only the adapter parameter
differs (`Adapter=series|itc`).

---

## 3. Work packages (ordered by expected value)

W1. Adapter interface extraction (pure refactor)
   - Wrap existing operators in SeriesAdapter; default selection unchanged.
   - Acceptance: generator regression identical on the same season/config.
   - No ITC behaviour change expected.

W2. Eviction-chain education operator (highest value)
   - Port targeted-LNS ruin&recreate (pick class -> cheaper candidate ->
     evict exact blockers -> reinsert greedily) into PatternAdapter as the
     GA mutation/education step for offspring.
   - Acceptance on tg-fal17: seeded from 22,267 -> beats 16,008 clearly;
     from 11,450 -> improves; from 7,800 -> improves or matches.

W3. Pattern-level crossover
   - Backbone/path-relinking: keep parent A's schedule, reinsert classes whose
     patterns differ in parent B; feasibility by construction via reinsertion.
   - Acceptance: ablation gain over W2 alone on tg-fal17.

W4. Exact sub-neighbourhood repair
   - Replace greedy reinsertion for small evicted sets (10-30 classes) with
     exact optimisation (exhaustive/branch-and-bound or OR-Tools CP-SAT).
   - Acceptance: cost gain per wall-clock on tg-fal17; document solver budget.

W5. Fitness completeness — DONE (2026-11-02)
   - Include room feasibility/penalty in the ITC objective (co-optimise rooms
     or at least penalise room-hostile states), and add soft-SD-aware moves
     (SameDays violations dominate remaining cost).
   - Acceptance: final official cost after room pass improves; no-room
     failures eliminated for seeded runs.

W6. Second instance: tg-spr18
   - Add hard SameRoom enforcement (room phase and/or time-search penalty) and
     validate Precedence/DifferentDays hard handling end-to-end.
   - Acceptance: certified feasible tg-spr18 solution with official cost and
     comparison to 12,704 (proven optimum).
   - Scale note: tg-fal17 (711 classes) and tg-spr18 (676) are both small.
     After W6, use iku-fal17 (2,641 classes, no students) as the first genuine
     scale test; agh-fal17 (5,081, with students) requires sectioning.

W7. Experimental protocol and write-up
   - Seeds x runs, mean+best, stated budgets/hardware; ablations: seed ->
     W2 -> W3 -> W4 -> W5; comparison table vs official solvers; report both
     domains; no per-domain retuning of the core.

---

## 4. Realistic targets

| level | official tg-fal17 | what it needs | confidence |
|---|---|---|---|
| current | 6,889 (room-aware GA chain), 6,919/6,930 (independent 600 s) | W2+W5 | done |
| mid-field | ~6,500-7,000 | W2 (+W5) | high, days |
| strong mid-field | ~5,500-6,000 | W2+W3+W4, long runs | good, 1-2 weeks |
| near-optimal | ~4,500-5,000 | W2-W5 + extensive tuning + multi-day compute | research scale |
| match optimum 4,215 | 4,215 | MIP/lower-bound method | not a GA target |

Competition context: winners 4,215 (proven optimal), finalists 6,774 / 7,358 /
8,044; UniTime 2-h best 5,817 (50-run average 6,644). "Competitive" should be stated as lower
mid-field among finalists with stated budgets, not as beating MIP solvers or
UniTime.

---

## 5. Commands / how to reproduce

- Build first: `dotnet build AcaTime.ScheduleGenerator/AcaTime.ScheduleGenerator.csproj -c Release`
- Real-task runs (API on :5129):
  `SERVER_URL=http://localhost:5129/ ALGORITHM_NAME=Genetic dotnet run -c Release --no-build`
  (env param overrides: `GENETIC_<PARAM>` e.g. `GENETIC_GENETICITERATIONS=80`)
- ITC pipeline:
  `python3 tools/localsearch.py out/tg-fal17/meta.json run.json`
  then `tools/roomsearch.py`, `tools/score.py`; LNS: `tools/targeted.py`.
- GA on ITC: runner with `SeedSchedule=<run.json>` and
  `OnlyOperation=9`/`ExtraItcOperators=N`.

---

## 6. Open items / known caveats

- Stale-build trap: always rebuild before generator runs.
- `tg-spr18` has HARD SameRoom (1 constraint) + hard Precedence; current room
  phase does not enforce hard SameRoom -> official feasibility blocked (W6).
- Legacy operators mutate in place; portfolio mixing prevents accumulation of
  gains. Fix only as a separate measured change.
- The ITC time+dist objective excludes rooms; final official cost depends on
  the room pass (W5 addresses this).
- Keep `score.py` as the only referee for reported ITC numbers.


---

## 7. PROGRESS LOG (implementation)

### W1 — adapter extraction: DONE (2026-10-30)
- `Services/Operations/IGeneticOperations.cs` + `SeriesOperations.cs`: the
  operator switch moved verbatim; core calls `_operations.Run(...)`.
- Operator methods made `internal` (visibility only); switch body unchanged;
  no RNG/order changes.
- Regression on the real AcaTime task (fresh build, regular config):
  CheapEval families identical (770-790 ms init: 108=studentGroup,
  101=teacher, 107=studentGroup, 100=studentGroup, 109=teacher,
  110=subgroupVariant); ops 13-25 ms; 2,866 mutations in 62.5 s; best 256,450
  (+28.7% over best seed); saved via API. Behaviour unchanged.

### W2 — eviction-chain education: FIRST VERSION DONE (2026-10-30)
- `Individual.TryEvictChainMove(maxEvict)`: pick class -> target candidate ->
  if blocked, evict classes sharing groups on the same date -> pin target ->
  greedy reinsert evicted -> accept if Estimate >= before (full snapshot
  rollback otherwise). Returns a clone; original state never mutated.
- Operator 11 `PopulationEvictChainItc` (guarded by `ExtraItcOperators >= 3`;
  falls back to chain when disabled => default behaviour unchanged).
- Param `EvictChainMaxClasses` (default 8).
- IMPORTANT: op11 needs shared groups in the DTO to identify blockers ->
  converter now uses `CLUSTER_CAP = 100000` (per-constraint SA/NO cliques;
  702/711 classes carry cluster groups). ITC-only; AcaTime untouched.

Measured (tg-fal17 full, same feasibility seed 22,267, 120 s, official scorer):

| op | est (proxy) | official after room repair |
|----|-------------|----------------------------|
| op9 (class scan) | 983,352 | 17,332 |
| op11 (evict chain) | 989,348 | **13,184 (-24%)** |

Artifacts: out/tg-fal17/sol-ga-op11-13184.json, solution-ga-op11.xml,
run-genetic-20261030-143739.json.

Next: W2b — fold eviction into the default ITC cycle and combine with op9/op10;
then W3 crossover, W4 exact sub-neighbourhood repair, W5 room-aware fitness.


### W2b — ITC adapter cycle: DONE (2026-10-30)
- Param `Adapter` ("series" default | "itc"): when "itc", the default cycle is
  ITC-only: 9 -> 10 -> 11 (class scan, double scan, eviction chain), bypassing
  the legacy series ops (which cannot accumulate gains on ITC).
- Measured (tg-fal17 full, feasibility seed 22,267, 180 s, official after room
  repair): **10,200** feasible (time 3336, room 748, dist 139).

### W4 — bounded backtracking reinsert in eviction: DONE (first version)
- Reinsertion of evicted classes is now a DFS with a node cap
  (`EvictChainNodeCap`, default 400) instead of one-shot greedy.
- Measured (op11-only, 120 s, same seed): official 13,184 -> **11,176**
  (time 4080, room 556, dist 123).

Pre-W5 GA-vs-pipeline scoreboard (tg-fal17 full, official scorer; see the W5
progress section below for room-aware results):

| method | budget | official |
|---|---|---|
| feasibility seed | - | 22,267 |
| GA op9 (class scan) | 120 s | 17,332 |
| GA op11 greedy | 120 s | 13,184 |
| GA op11 + backtracking | 120 s | 11,176 |
| GA Adapter=itc (9/10/11) | 180 s | **10,200** |
| pipeline (feasibility -> optimizer -> targeted LNS) | ~10 min | **7,800** |

The GA now improves the seed by ~54%; W5 (below) closed the room-feasibility
gap and reached 6,889 chained / 6,919-6,930 independent 600 s. Remaining gap
to the 6,774 finalist is the local optimum addressed by W3 crossover.


### Long-run outcomes (2026-10-30, final for this round)
| run | seed | budget | est (proxy) | official (feasible) |
|-----|------|--------|-------------|---------------------|
| Adapter=itc | feasibility 22,267 | 180 s | 990,700 (9,300) | 10,200 |
| Adapter=itc | feasibility 22,267 | 600 s | 991,616 (8,384) | 11,318 |
| Adapter=itc | optimised 11,450 | 300 s | 991,912 (8,088) | **9,424** |

Key observation: proxy (time+dist, rooms excluded) improves monotonically with
budget, but OFFICIAL cost does not, because room assignment/penalties are
outside the GA objective (room-pass variance between runs). This justified W5
(room-aware fitness), now implemented and measured below; W3 crossover is the
next lever.

Best GA official vs references: 9,424 (GA) vs 7,800 (LNS pipeline) vs 5,817
(UniTime 2-h best; 6,644 50-run average) vs 6,774 (best non-optimal finalist)
vs 4,215 (proven optimum). The GA improves a strong optimised baseline by 18%, but remains
behind all competition finalists and UniTime. The earlier "8,990 UniTime"
comparison was a misreading: 8,990 is the first ITC milestone, not a solver
result.

Artifacts: out/tg-fal17/sol-ga-9424.json, solution-ga-9424.xml, run jsons
run-genetic-20261030-145014.json / -145514.json.

### Recheck from the 7,800 LNS seed (2026-10-30 late) — W5 evidence
- Three independent 300 s runs from `seed-7800-run.json` (same params:
  `Adapter=itc`, `ExtraItcOperators=3`, `IgnoreClassrooms=true`,
  `InitialPopulationSize=1`).
- Seed estimate 992,636 (proxy 7,364). GA estimates: 993,424 / 993,172 /
  992,940 -> proxy 6,576 / 6,828 / 7,060. All three improved the proxy; the
  earlier "zero accepted moves" was a single-run outcome.
- Raw GA output is room-infeasible: fixed-time roomsearch stalls at 17/10/11
  collisions. Joint `solve.py InitSol=...` repair is required.
- Best certified after repair: **7,310** (time 2,684, room 422, dist 76),
  feasible, official scorer. This is 490 better than 7,800 and better than the
  7,358/8,044 finalists; still behind 6,774, UniTime's 5,817 best (6,644
  average) and 4,215.
- Status: "GA + room-aware repair, best of 312 repair restarts", not a pure GA
  result. Artifacts: out/tg-fal17/ga-recheck/r2/rep-s296.json,
  solution-ga-7310.xml. This makes W5 (room-aware fitness) the clear next step.

### W5 — room-aware fitness: DONE (first version, 2026-11-02)
- Opt-in converter flag `--room-aware`; writes `api-scheduledata-roomaware.json`
  and leaves the default DTO byte-identical (verified by object comparison).
- Generated `itc-official-cost` script now includes:
  - per-candidate allowed-room bitmask (capacity + unavailability at that
    candidate's meetings);
  - per-candidate pair cells covered by the meeting interval;
  - per-class/room official penalties;
  - greedy room assignment ordered by room-list size (fewest first), cost
    `roomPen + 1_000_000 * collisions`; default mode assigns per meeting
    (relaxation), `--room-aware-exact` assigns one room per class.
- No C# core changes; AcaTime default path untouched.
- Five independent 300 s runs from the 7,800 seed:
  7,279 / **7,042** / 7,325 / 7,386 / 7,397 (median 7,325, mean 7,286);
  all roomsearch runs had **0 conflicts / 0 iterations** (no joint repair).
- Two independent 600 s runs: **6,930 / 6,919**. Chained 300 s from 6,930:
  **6,889** (time 2,684, room 121, dist 70); another chain step did not improve.
- Exact one-room-per-class ablation: 7,355 (300 s), 7,220 / 7,053 (600 s);
  the per-meeting relaxation is stronger because it leaves time/dist freer,
  while the post-pass still found a valid one-room assignment (0 conflicts).
- Other seeds: optimised 11,450 -> **8,823** in 300 s (vs 9,424 before);
  feasibility 22,267 -> 10,767 in 180 s (room feasibility costs weak-seed time).
- Room-aware proxy is greedy, so actual room cost can move with a flat proxy
  (6,930 -> 6,889); the official scorer remains the referee.
- Artifacts: `out/tg-fal17/ga-roomaware/` (+ SUMMARY.md), both room-aware DTOs,
  seed reconstructions via `tools/run_from_solution.py`.
- Next: W3 pattern crossover / stronger moves to close the remaining 115-point
  gap to 6,774; W6 for tg-spr18 hard SameRoom.

### W6 — hard room constraints / iku-fal17: PARTIAL (2026-11-02)
- Capacity rule corrected: ITC FAQ I1 says class limit is not compared with room
  capacity; the room list is already suitable. Removed capacity filters from
  score.py, roomsearch.py, solve.py, roomrepair.py, post.py and the room-aware
  generator. tg-fal17 scores unchanged.
- W6a DONE: `GroupRoomSolver` in roomsearch.py enforces hard SameRoom groups
  (union-find, one room per group, allowed-room intersection); 102 groups
  recognized on iku.
- W6b PARTIAL: `roomrepair.py` reduces peak concurrency 263 -> 0 and has
  peak/no-room/SameRoom/matching-deficiency penalties, but the fixed time
  structure still has ~24k matching deficiency and ~1.8k room collisions;
  CP-SAT confirms the fixed-time room model is INFEASIBLE.
- `convert.py --room-aware` rejects >31 rooms explicitly (iku has 214; room
  masks are 32-bit); needs room-list arrays or a Python/CP-SAT room-aware path.
- iku status: time feasible in 44 s; no official score yet. Details:
  out/iku-fal17/STATUS.md.
- Next: room-aware time search (matching deficiency inside localsearch, or
  CP-SAT/LNS co-optimization), then GroupRoomSolver + score; then tg-spr18.

### W6 update — >31-room GA support (2026-11-03)
- Generated room-aware objective now supports >31 rooms: per-candidate
  room-index lists (`C_RALLOW_OFF/IDX`) + word-packed occupancy, no 32-bit mask.
  iku (214 rooms) converts to a 60 MB DTO and compiles. Default DTO is still
  byte-identical.
- Scaled the wide-instance collision penalty (1e4) and hard-violation penalty
  (1e5) so the int estimate does not saturate. Seed estimate is now
  -100,042,202 instead of int.MinValue; the dominant term is ~10,000 room
  collision units from the room-blind time structure.
- localsearch also enforces conservative SameAttendees travel now.
- `roomfeedback.py` improves the seed from 1,834 to **70 room collisions**
  (5 unique pairs × 14 weeks). CP-SAT still says the fixed time structure is
  infeasible; the last pairs need a multi-class/time-room move.
- GA pilot from the 70-conflict seed: estimate -72,547,214 (better than -100M)
  but **0 accepted moves**. No official iku score yet.
- Next: small CP-SAT/LNS neighborhood over time + rooms for the last five
  pairs, then rerun GA + GroupRoomSolver + scorer.
- tg-spr18 (2026-11-03): fixed asymmetric Precedence evaluation in
  localsearch. Full-soft LNS, whole-group ruin (`GroupRuin=1`) and
  soft-SameRoom roomopt produce a **23,148** seed; GA 600 s + final roomopt ->
  **22,180 official** (time 750, room 460, dist 1,011; 0 hard/room). Previous
  certified result was 54,224. Relative position: 1.75x optimum / 1.37x
  UniTime best / 1.09x UniTime average (tg-fal17: 1.63x / 1.18x / 1.04x). The
  remaining ~1.8k gap is mostly SameDays/SameTime; further random LNS is
  plateauing, so the next step would be exact group CP-SAT neighbourhoods.
- lums-fal17 (2026-11-05): third institution/dataset (502 classes, 97 rooms,
  20 weeks, no students). First certified seed 2,598; full-soft LNS + peak/
  matching repair + room feedback + targeted 319/489 repair improve it to
  **1,602** (time 300, room 517, dist 97; 0 hard/room). Reference: best 349,
  UniTime 398 / 411. GA attempt was unsuccessful; next is room-aware time
  optimization / better seed.
- lums-spr18 (2026-11-06): second LUMS instance, 487 classes / 73 rooms /
  20 weeks / no students; time-feasible in 0.46 s. Peak-only roomrepair +
  roomfeedback yields 1,417; full-soft LNS + room repair improves it to
  **826** (time 72, room 387, dist 59; 0 hard/room). Reference best 95 / LB 24;
  seed-only result so far.
