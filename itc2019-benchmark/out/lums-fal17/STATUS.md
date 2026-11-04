# lums-fal17: first certified solution (2026-11-04)

Instance (competition-reduced): 502 classes, 97 room records, 20 weeks,
0 students, 12,821 meetings, 21,248 candidate patterns; 3,914 hard pairs
(SameAttendees/NotOverlap plus 3 hard SameDays and 3 hard SameTime); no hard
SameRoom. Cost weights: time 2, room 1, distribution 5.

Reference values: best known 349, lower bound 254; UniTime 2-h best 398 /
average 411.1; finalists 349 / 386 / 486 / 558 / 813.

## Result

**Feasible and officially certified: cost 2,598**

| component | value |
|---|---:|
| time | 663 |
| room | 467 |
| distribution | 161 |
| total | **2,598** |

`score.py`: 0 violations, 0 hard violations, 0 room collisions. Soft:
`NotOverlap=83`.

This is feasible but far from the reference values (349 best known; 398
UniTime best). It is a third institution/dataset, not yet a competitive result.

## Path to feasibility

- Time feasibility: 0 hard violations in 0.03 s.
- Room-blind seed: `roomsearch.py` leaves **7,197 room collisions** after 60 s.
- **Peak-only room repair:** `roomrepair.py` with `MatchPenalty=0` reduces peak
  excess from 5,707 to **8** in 42.7 s. The peak-only mode skips the expensive
  matching-deficiency computation.
- Matching repair: from the peak-repaired seed, `MatchPenalty=200` (120 s)
  reaches peak 0 and matching deficiency 6,613; `roomsearch.py` leaves
  **2,087 room collisions**.
- Room feedback: two 120 s passes reduce this to **15** collisions
  (`sol-feedback-120b-300.json`, invalid cost 2,589).
- **Exact 3-class joint repair:** the last 15 collisions were the repeated
  `319/413` pair (class 319 has exactly one time candidate and one room).
  Moving 413 to candidate 30 and jointly moving hard blockers 167 and 67
  produced a fully feasible solution.

The GA was also tried from the feasible seed: the room-aware run terminated
early and its roomsearch output had 90 collisions; it is not competitive and
was discarded. The certified seed remains the best.

## Artifacts

- `out/lums-fal17/test/run-ls-60.json` / `sol-ls-60.json` — room-blind seed
- `out/lums-fal17/test/run-roomrepair-peak-fast-120.json` / `sol-...json`
- `out/lums-fal17/test/run-roomrepair-match-120.json` / `sol-...json`
- `out/lums-fal17/test/run-feedback-120b.json` / `sol-feedback-120b-300.json`
- `out/lums-fal17/test/run-joint3-2598.json` — feasible GA seed run
- `out/lums-fal17/test/sol-joint3-2598.json` — **certified 2,598**
- `out/lums-fal17/test/score-joint3-2598.json` /
  `solution-joint3-2598.xml`
- `out/lums-fal17/ga-roomaware-300/` — unsuccessful GA attempt

## Next

The certified seed is the first priority. To approach the LUMS references,
the next step is the same room-aware objective/seed work used for tg-spr18,
but the larger gap is the time/search objective: this instance has 12,821
meetings and only 97 rooms, so room-aware time optimization matters much more
than on tg-spr18.
