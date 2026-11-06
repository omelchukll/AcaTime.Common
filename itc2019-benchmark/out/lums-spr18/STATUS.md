# lums-spr18: certified seed (2026-11-06)

Instance (competition-reduced): 487 classes, 73 room records, 20 weeks,
0 students, 12,997 meetings, 20,291 candidate patterns; 2,942 hard pairs
(SameAttendees/NotOverlap only); no hard SameRoom. Cost weights: time 2,
room 1, distribution 5.

References: best known **95**, lower bound **24**.

## Result

| stage | time | room | dist | total |
|---|---:|---:|---:|---:|
| first feasible seed | 240 | 437 | 100 | 1,417 |
| **LNS-improved seed** | **72** | **387** | **59** | **826** |

`score.py`: 0 violations, 0 hard violations, 0 room collisions for the 826
seed. It improves the first seed by **41.7%**, but is still ~8.7x the best
known 95.

## Path to the improved seed

1. Room-blind time search: feasible in 0.46 s, but 6,351 room collisions.
2. Peak-only roomrepair: peak excess 6,351 -> 6; matching repair and
   roomsearch reduce it to 1,810 collisions.
3. Roomfeedback: 1,181 roomsearch collisions -> a feasible 1,417 seed.
4. Full-soft LNS 300 s from 1,417: time 240 -> 0, dist 100 -> 14 in the
   unroomed proxy.
5. Peak-only roomrepair (6 -> 12 peak excess), matching repair, roomsearch
   (928 collisions), roomfeedback -> **826** feasible (time 72, room 387,
   dist 59).

## Artifacts

- `out/lums-spr18/test/run-seed-826.json`
- `out/lums-spr18/test/sol-seed-826.json`
- `out/lums-spr18/test/score-seed-826.json`
- `out/lums-spr18/test/solution-seed-826.xml`
- `out/lums-spr18/SEED-826.md`
- Earlier 1,417 seed remains in `test/run-seed-1417.json` / `SEED-1417.md`.

## Next

Try a room-aware GA from the 826 seed after the room-aware objective/operator
work; 826 is a much better starting point than 1,417, but still far from 95.
