# lums-fal17: certified seed improvement (2026-11-05)

Instance (competition-reduced): 502 classes, 97 room records, 20 weeks,
0 students, 12,821 meetings, 21,248 candidate patterns; 3,914 hard pairs
(SameAttendees/NotOverlap plus 3 hard SameDays and 3 hard SameTime); no hard
SameRoom. Cost weights: time 2, room 1, distribution 5.

Reference values: best known 349, lower bound 254; UniTime 2-h best 398 /
average 411.1; finalists 349 / 386 / 486 / 558 / 813.

## Result

**Feasible and officially certified: cost 1,602**

| stage | time | room | distribution | total |
|---|---:|---:|---:|---:|
| first feasible seed | 663 | 467 | 161 | 2,598 |
| **improved seed** | **300** | **517** | **97** | **1,602** |

`score.py`: 0 violations, 0 hard violations, 0 room collisions. Soft:
`NotOverlap=58`.

The 2,598 -> 1,602 improvement is **38.3%**. It is still above the reference
values (349 best known; 398 UniTime best), but the seed is now much better.

## Path to the improved seed

1. Full-soft LNS 300 s from the 2,598 seed: time proxy 2,131 -> **170**
   (time 45, dist 16 before room assignment), but roomsearch left 4,911
   collisions.
2. Peak-only roomrepair: peak excess 4,911 -> **11** in 23 s; roomsearch left
   2,907 collisions.
3. Matching roomrepair (120 s): matching deficiency 5,526; roomsearch left
   2,127 collisions.
4. Two room-feedback passes: 2,127 -> 15; the remaining collisions were the
   fixed class 319 (one candidate, one room 83) against class 489.
5. Exact targeted repair for 319/489: moved 489 to candidate 71 / room 33 and
   evicted/reinserted classes 39 and 114. Result: 0 collisions, **1,602**.

The earlier 2,598 solution was obtained with peak-only repair, matching repair,
feedback, and a 3-class joint repair for 319/413.

## GA attempt

A 300 s room-aware GA from the 2,598 seed terminated early and its roomsearch
output had 90 collisions; it did not improve the seed. The certified seed is
still the best state. A GA from the new 1,602 seed has not been prioritized
yet because the room-aware objective is still weak on this instance.

## Artifacts

- `out/lums-fal17/test/run-ls-60.json` / `sol-ls-60.json` — room-blind seed
- `out/lums-fal17/seed/lns-300.json` / `lns-300-run.json` — full-soft LNS
- `out/lums-fal17/seed/lns-300-peak.json` / `lns-300-match.json`
- `out/lums-fal17/seed/lns-300-fb.json` / `lns-300-fb.json.sol.json`
- `out/lums-fal17/test/run-seed-1602.json` — canonical GA seed
- `out/lums-fal17/test/sol-seed-1602.json` — **certified 1,602**
- `out/lums-fal17/test/score-seed-1602.json` /
  `solution-seed-1602.xml`
- `out/lums-fal17/test/lums_repair489.py` — targeted repair used for the
  319/489 pair
- `out/lums-fal17/SEED-1602.md` — seed manifest

## Room-aware GA infrastructure (2026-11-06)

The prerequisites for the room-aware GA are now implemented and validated:

- `ApplySeedSchedule` accepts optional `room` fields and sets the classroom;
- `run_from_solution.py` emits per-slot rooms;
- `--seed-rooms <sol.json>` bakes the seed room/candidate hint into the
  generated objective;
- `--room-aware-exact` now works for **>31 rooms** using the word-packed
  one-room-per-class evaluator (97 rooms for lums-fal17).

Smoke validation with the 1,602 seed now reports:

- generated score: **998,398** = `1,000,000 - 1,602`;
- `Population seeds: 1/1`.

A 300 s room-aware-exact GA from the seed ran, but **accepted no moves**
(`base = best = 998,398`). Its raw output still needs roomsearch (233
collisions), so the seed remains the certified 1,602 result. The next problem
is GA operator/mutation viability on this dense roomed instance, not seed
initialisation.

An opt-in `ExtraItcOperators=4` batch room-aware eviction operator (op 12,
`EvictChainAttempts=4`) was also tried for 300 s. It executed ~480 batches,
but still accepted no move. The seed is a strong local optimum for the current
time-only eviction logic; a genuinely room-aware target selection (or an
external room-aware perturbation) is still needed.

## Next

Tune/validate ITC GA operators and room-aware moves for lums-fal17; then run
the controlled 300/600 s experiments. The remaining cost gap is dominated by
room (517) and time (600), not distribution (485).
