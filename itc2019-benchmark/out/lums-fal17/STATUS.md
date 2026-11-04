# lums-fal17: first room-feasibility attempt (2026-11-04)

Instance (competition-reduced): 502 classes, 97 room records, 20 weeks,
0 students, 12,821 meetings, 21,248 candidate patterns; 3,914 hard pairs
(SameAttendees/NotOverlap plus 3 hard SameDays and 3 hard SameTime); no hard
SameRoom. Cost weights: time 2, room 1, distribution 5.

Reference values: best known 349, lower bound 254; UniTime 2-h best 398 /
average 411.1; finalists 349 / 386 / 486 / 558 / 813.

## Progress

- **Time feasibility:** 0 hard violations in 0.03 s.
- **Room-blind time seed:** `roomsearch.py` leaves **7,197 room collisions**
  after 60 s. The invalid cost is 4,031 (time 996, room 434, dist 321).
- **Peak-only room repair:** `roomrepair.py` with `MatchPenalty=0` reduces peak
  excess from 5,707 to **8** in 42.7 s. This is the key speed fix: peak-only
  mode no longer computes the expensive matching deficiency.
- **Matching repair:** starting from the peak-repaired seed, matching repair
  (`MatchPenalty=200`, 120 s) reaches peak 0 and matching deficiency 6,613;
  `roomsearch.py` then leaves **2,087 room collisions**.
- **Room feedback:** two 120 s passes reduce roomsearch collisions to **15**
  (`sol-feedback-120b-300.json`) and **75** after another roomsearch. The
  15-collision solution is the best state so far; invalid cost 2,589
  (time 660, room 464, dist 161).
- No official score yet: the remaining collisions are two repeated class
  pairs (319/413 and 362/492/497), not a general room-capacity problem.

## Blocker

The LUMS time structure is room-hostile: the time search packs classes into
too few time cells, and the peak-only repair is much more effective than the
full matching objective. The remaining 15 collisions are a small joint
time/room repair problem; a targeted exact neighbourhood (or a room-aware
LNS that can move both conflict classes) is the next step.

## Artifacts

- `out/lums-fal17/test/run-ls-60.json` / `sol-ls-60.json` — room-blind seed
- `out/lums-fal17/test/score-ls-60.json`
- `out/lums-fal17/test/run-roomrepair-peak-fast-120.json` / `sol-...json`
- `out/lums-fal17/test/run-roomrepair-match-120.json` / `sol-...json`
- `out/lums-fal17/test/run-feedback-120b.json` / `sol-feedback-120b-300.json`
  — best state, 15 collisions
- `out/lums-fal17/test/score-feedback-120b-300.json`

## Next

1. Exact two-pair time+room repair for 319/413 and 362/492/497.
2. Then roomsearch/roomopt and official score.
3. Only then run the GA; unlike tg-spr18, the room-aware seed must be
   feasible first.
