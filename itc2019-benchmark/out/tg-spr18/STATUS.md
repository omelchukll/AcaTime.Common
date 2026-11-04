# tg-spr18: certified result (2026-11-03)

Instance (competition-reduced): 676 classes, 24 room records, 16 weeks,
0 students, 9,657 candidate patterns; 71,851 hard pairs, including 1 hard
SameRoom and 4 hard Precedence constraints.

## Result

| stage | official cost | time | room | dist |
|---|---:|---:|---:|---:|
| first time-feasible seed | 83,836 | 7,868 | 1,220 | 3,344 |
| old room-aware GA | 54,224 | 1,842 | 320 | 2,511 |
| full-soft LNS + roomopt seed | 28,136 | 1,198 | 1,640 | 1,205 |
| GA from 28,136 + roomopt | 24,920 | 1,050 | 680 | 1,107 |
| **group-aware LNS seed** | **23,148** | 934 | 1,100 | 1,009 |
| GA 300 s from 23,148 + roomopt | 22,210 | 850 | 450 | 1,003 |
| **GA 600 s, final roomopt** | **22,180** | **750** | **460** | **1,011** |

The final solution is feasible according to `score.py`: **0 violations,
0 hard violations, 0 room collisions**. Soft breakdown:
`SameDays=171`, `SameTime=118`, `SameRoom=90`, `MaxDayLoad=11`.

This improves the previous certified tg-spr18 result by
**54,224 -> 22,180 (-59.1%)** and the first seed by **83,836 -> 22,180
(-73.5%)**.

References: proven optimum 12,704; UniTime 2020 2-h best 16,140 / average
20,418; finalists 12,704 (Holm), 12,856 (Rappos), 15,992 (Gashi),
19,738 (Er-rhaimini), 31,900 (Lemos). Relative to the tg-fal17 result
(6,889): optimum ratio 1.63x, UniTime-best ratio 1.18x, UniTime-average
ratio 1.04x. tg-spr18 is now at 1.75x / 1.37x / 1.09x respectively, so it is
close to average parity but still behind the tg-fal17 relative position.

## What improved the seed

1. **Full-soft LNS** (`tools/lns.py`): includes soft `SameTime`, asymmetric
   `Precedence`, and all pairwise types used by the official score.
2. **Room-cost optimisation** (`tools/roomopt.py`): fixed-time room LNS for
   `room penalty + weight_dist * soft-SameRoom`. It removed most soft-SameRoom
   violations and was essential after every GA run.
3. **Group-aware ruin** (`lns.py GroupRuin=1`): the expensive soft groups have
   15 classes; the old LNS ruined 4-14 classes and rarely rebuilt a whole
   group. Whole-distribution ruin produced the 23,148 seed.
4. GA 300/600 s from that seed improved time to 750; the final roomopt removed
   most remaining SameRoom violations.

## Remaining gap

The target for tg-fal17-like relative performance is about **20.4k**
(UniTime-average parity) or **19.1k** (UniTime-best ratio). The remaining
cost is dominated by non-room soft distributions (SameDays/SameTime), not
feasibility. More seed iterations alone are plateauing at ~22.2k; closing the
last ~1.8k likely needs a stronger time/group co-optimizer (e.g. exact CP-SAT
neighbourhoods for the 15-class soft groups) rather than more random LNS.

## Artifacts

- `out/tg-spr18/seed-23148-run.json` / `seed-23148-sol.json` — **canonical
  saved 23,148 seed** (see `SEED-23148.md`)
- `out/tg-spr18/seed/lns-iter2-120-fb.json` / `...-fb-roomopt-sol.json` —
  28,136 seed
- `out/tg-spr18/seed-group/lns-group-300-fb.json` / `...-roomopt-sol.json` —
  **23,148 seed** (canonical group-aware seed)
- `out/tg-spr18/seed-group/lns-group-300.json` — group-aware LNS output
- `out/tg-spr18/ga-from-group-seed/run-genetic-20261103-131437.json` — GA 300 s
- `out/tg-spr18/ga-from-group-seed/sol-roomopt.json` — 22,210
- `out/tg-spr18/ga-from-group-seed-600/run-genetic-20261103-133303.json` — GA 600 s
- `out/tg-spr18/ga-from-group-seed-600/sol-roomopt.json` — **certified 22,180**
- `out/tg-spr18/ga-from-group-seed-600/score-roomopt.json` /
  `solution-roomopt.xml`
- `out/tg-spr18/seed-group-iter2/` — second group-aware seed (22,968)
