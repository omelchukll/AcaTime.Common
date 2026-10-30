# Meeting brief — AcaTime × ITC 2019 benchmark (tg-fal17)
*2026-10-16. All numbers produced today; every solution validated by an independent scorer implementing the official ITC 2019 (PATAT-2018) formulas. No algorithm code was modified — all work is data/converter/tooling side.*

## What is built (reusable infrastructure)

1. **Loss-free conversion** ITC 2019 → AcaTime model (`itc2019-benchmark/tools/convert.py`).
   Candidate times `(days,start,length,weeks)` with penalties, candidate rooms with
   penalties, room unavailability/travel, distribution constraints — all preserved 1:1.
2. **Local solver runner** (no server/DB) driving the real `AcaTime.Algorithm.Default`
   and `.Genetic` through their standard script interfaces.
3. **Independent scorer** (`tools/score.py`): official validation + official cost
   `w_time·T + w_room·R + w_dist·D + w_student·S`; emits ITC-canonical solution XML.
   ⇒ **any solution AcaTime produces gets its official ITC 2019 cost.**
4. Instance toolkit: subset extractor (nested cuts), run aggregation, room-consolidation
   repair, incremental-pinning tooling.

## Results: official-cost ladder on tg-fal17 (711 classes, best known 4215 = proven opt.)

| classes | feasible | official cost | solver time |
|---|---|---|---|
| 40  | ✅ | **0 (provably optimal)** | 0.1 s |
| 100 | ✅ | 200 | 0.1 s |
| 200 | ✅ | 710 | 0.1 s |
| 400 | ✅ | 5564 | 120 s |
| 500 | 499/500 | 6124 | 180 s |
| 550–711 | ❌ | — | scalability wall (see below) |

Multi-start DFS, ≈1 min per attempt. Example ITC-format solution files:
`out/tg-fal17-sub*/solution.xml`.

## GA vs Default (same cuts, same budget)

- sub200: Default 710 → GA 710 (GA converged in 2 s, no improving moves).
- sub400: Default ~5564 → GA ~5564 (stagnation immediate, kick mechanism active).
- sub500: Default 6124 → GA ~6144-equivalent (995360 proxi; same stagnation).
- **Diagnosed hypothesis:** GA operators are weekly-series oriented
  (chain-relocate etc.); the ITC encoding uses one-meeting series, so operators
  degrade to single-slot moves that almost always violate a hard constraint.
  ⇒ GA improvement on this benchmark requires adapting operators to
  candidate-pattern semantics (this is algorithm-side work, currently excluded
  by the "don't touch the algorithm" constraint — first thing to unlock).

## The 550+ wall (full 711 instance) — diagnosed

- Not the transformation, not the scorer, not rooms, not the series encoding:
  with rooms fully disabled the wall is even shallower; every solution the DFS
  finishes is scorer-valid.
- Mechanism: the constructive DFS (backtracking + forward checking) has weak
  cross-class propagation. tg-fal17's hard constraints form one 696-class
  component (giant SameAttendees cluster). Forward checking only prunes own-class
  domains (teacher/group indexes), so conflicts surface late → exponential
  thrash at ~35 % depth. Measured: shifting compute between "strong but
  expensive" vs "cheap but weak" propagation moves the bottleneck but not the
  depth ceiling — signature of missing arc-consistency, not slow code.
- Rule out a false negative: sub-instances are solved to provably optimal (cost 0)
  — the pipeline is sound; the limit is solver capability on this density.
- Reference point: competition solvers (UniTime-based) maintain time-and-room
  arc consistency after every assignment — that is the missing ingredient.

## Path to full results (ordered, with nature of work)

1. **GA operator adaptation** (algorithm-side, ~1–2 weeks): candidate-time move /
   pattern swap / cluster-kick operators. Expected: measurable GA-vs-Default gains
   on solvable cuts (thesis core result), and a repair-style local search that can
   start from partially infeasible assignments.
2. **Selective propagation in the DFS** (algorithm-side, days): cluster-aware
   arc consistency only inside the active cluster; target = lift the 500-class
   wall to the full 711.
3. Once (2) yields a feasible full solution → **GA optimizes it** → official gap
   vs 4215 within stated budgets (10 min / 1 h, 1 CPU) → a real row in the
   ITC 2019 comparison table.
4. Transfer to the other 5 student-free instances (tg-spr18, iku-×2, lums-×2):
   small converter tweaks; lums-* have open best-known gaps (>3× above LB) —
   genuinely publishable territory.
5. Optional rigor: calibrate our scorer by reproducing a published solution's
   official cost (one run).

## Deliverables in repo

`itc2019-benchmark/` — README (methodology + deviations), `tools/` (converter,
scorer, subsetter, post/repair, aggregation), `runner/` (local solver host),
`out/` (all runs + official-format solution XMLs + per-run summaries).
Reproducible: one command per stage; seeds/parameters recorded in every run JSON.
