# tg-spr18: certified result (2026-11-03)

Instance (competition-reduced): 676 classes, 24 room records, 16 weeks,
0 students, 9,657 candidate patterns; 71,851 hard pairs, including 1 hard
SameRoom and 4 hard Precedence constraints.

## Result

| stage | official cost | time | room | dist |
|---|---:|---:|---:|---:|
| first time-feasible seed | 83,836 | 7,868 | 1,220 | 3,344 |
| first room-aware GA (old) | 54,224 | 1,842 | 320 | 2,511 |
| full-soft LNS seed + roomopt | 28,136 | 1,198 | 1,640 | 1,205 |
| **GA 300 s from 28,136 + roomopt** | **24,920** | **1,050** | **680** | **1,107** |

The final solution is feasible according to `score.py`: **0 violations,
0 hard violations, 0 room collisions**. The soft breakdown is
`SameDays=204`, `SameTime=103`, `SameRoom=0`, `MaxDayLoad=11`,
`Precedence=0`.

This improves the previous certified tg-spr18 result by
**54,224 -> 24,920 (-54.0%)**, and the initial seed by **83,836 -> 24,920
(-70.3%)**.

References: proven optimum 12,704; UniTime 2020 2-h best 16,140 / average
20,418; finalists 12,704 (Holm), 12,856 (Rappos), 15,992 (Gashi),
19,738 (Er-rhaimini), 31,900 (Lemos). The result is feasible and much closer
to the reference values, though still above UniTime's best.

## What improved the seed

1. **Full-soft LNS** (`tools/lns.py`): now includes soft `SameTime` and
   asymmetric soft `Precedence` (in addition to SameAttendees/NotOverlap,
   SameDays, DifferentDays, SameWeeks, DifferentWeeks). A 300 s run from
   83,836 produced a 45,866 feasible seed after room repair.
2. **Room-cost optimisation** (`tools/roomopt.py`, new): a fixed-time room LNS
   that optimises
   `room penalty + weight_dist * soft-SameRoom violations`.
   On the 45,866 seed it reduced soft-SameRoom violations from 906 to 90 and
   produced a **29,876** feasible seed.
3. One more LNS pass (120 s) plus roomopt produced the **28,136** seed. The
   remaining soft-SameRoom violations are two low-penalty (1) groups; moving
   them to a common room costs more in room penalty than it saves.
4. The GA was then seeded from the 28,136 solution. The room-aware objective
   still treats soft SameRoom as invisible, so after the GA we reran
   `roomfeedback.py`, `roomsearch.py` and `roomopt.py`. That final room pass
   removed the remaining soft-SameRoom violations and brought the result to
   **24,920**.

## Critical bug fixed earlier

The time search added **Precedence pairs in both directions but always
evaluated them in the same direction**. Precedence is asymmetric, so this
created false violations (local SA stalled at 4 hard pairs). The pair checker
now stores and evaluates the forward/reverse direction correctly. After the
fix, the time search found 0 hard violations and certification became possible.

## Artifacts

- `out/tg-spr18/seed/lns-full-300.json` — 300 s full-soft LNS (45,866 seed)
- `out/tg-spr18/seed/lns-full-300-roomopt-sol.json` — 29,876 seed
- `out/tg-spr18/seed/lns-iter2-120-fb.json` / `...-fb-roomopt-sol.json` —
  **28,136 seed** (canonical seed for the new GA)
- `out/tg-spr18/ga-from-seed28136/run-genetic-20261103-125339.json` — GA output
- `out/tg-spr18/ga-from-seed28136/sol-roomopt.json` — **certified 24,920**
- `out/tg-spr18/ga-from-seed28136/score-roomopt.json` / `solution-roomopt.xml`
- `out/tg-spr18/ga-from-seed28136/score-feedback.json` — pre-roomopt 40,420
- `out/tg-spr18/ga-roomaware-300/` — old 54,224 result (for comparison)
