# lums-spr18: first certified solution (2026-11-06)

Instance (competition-reduced): 487 classes, 73 room records, 20 weeks,
0 students, 12,997 meetings, 20,291 candidate patterns; 2,942 hard pairs
(SameAttendees/NotOverlap only); no hard SameRoom. Cost weights: time 2,
room 1, distribution 5.

References: best known **95**, lower bound **24**; lums-spr18 is the second
LUMS instance and the room-tight counterpart of lums-fal17.

## Result

**Feasible and officially certified: 1,417**

| component | value |
|---|---:|
| time | 240 |
| room | 437 |
| distribution | 100 |
| total | **1,417** |

`score.py`: 0 violations, 0 hard violations, 0 room collisions.

This is feasible but far from the reference (95). Relative to the best known
solution it is ~14.9x worse; it is not a competitive result.

## Path

- Time feasibility: 0 hard violations in 0.46 s.
- Room-blind seed: 6,351 room collisions.
- Peak-only roomrepair: 6,351 -> peak excess 6.
- Matching roomrepair + roomsearch: 1,810 collisions.
- Roomfeedback: roomsearch 1,181 -> a room-feasible state with **0**
  collisions. The feedback solution itself is feasible; no targeted repair was
  needed.
- Official seed: **1,417** (time 240, room 437, distribution 100).

## Artifacts

- `out/lums-spr18/test/run-ls-60.json` / `sol-ls-60.json`
- `out/lums-spr18/test/run-peak-120.json` / `sol-peak-120.json`
- `out/lums-spr18/test/run-match-120.json` / `sol-match-120.json`
- `out/lums-spr18/test/run-fb-120.json` / `run-fb-120.json.sol.json`
- `out/lums-spr18/test/run-seed-1417.json` / `sol-seed-1417.json`
- `out/lums-spr18/test/score-seed-1417.json` /
  `solution-seed-1417.xml`

## Next

The seed is certified but weak relative to 95. The room-aware GA has not yet
been run to completion from this seed. The next step is the same room-aware
seed/GA work as lums-fal17, not more blind roomsearch.
