# tg-spr18: certified result (2026-11-03)

Instance (competition-reduced): 676 classes, 24 room records, 16 weeks,
0 students, 9,657 candidate patterns; 71,851 hard pairs, including 1 hard
SameRoom and 4 hard Precedence constraints.

## Result

| stage | official cost | time | room | dist |
|---|---:|---:|---:|---:|
| first time-feasible seed (after fixes) | 83,836 | 7,868 | 1,220 | 3,344 |
| **GA room-aware, 300 s** | **54,224** | **1,842** | **320** | **2,511** |

The GA run was seeded from the certified 83,836 solution with
`Adapter=itc ExtraItcOperators=3 IgnoreClassrooms=true`; after the GA,
`roomfeedback.py` removed 2 remaining room collisions and `roomsearch.py`
materialized rooms with **0 conflicts**. `score.py` reports feasible,
0 violations, 0 hard violations.

GA improvement: **83,836 -> 54,224 (-35.3%)**.

References: proven optimum 12,704; UniTime 2020 2-h best 16,140 / average
20,418; finalists 12,704 (Holm), 12,856 (Rappos), 15,992 (Gashi),
19,738 (Er-rhaimini), 31,900 (Lemos). The result is feasible but still far from
those values.

## Critical bug fixed

The time search added **Precedence pairs in both directions but always
evaluated them in the same direction**. Precedence is asymmetric, so this
created false violations (local SA stalled at 4 hard pairs). The pair checker
now stores and evaluates the forward/reverse direction correctly. After the
fix, the time search found 0 hard violations and certification became possible.

## Artifacts

- `out/tg-spr18/test/run-ls-fixed.json` — time-feasible seed
- `out/tg-spr18/test/sol-ls-fixed.json` — first feasible 83,836
- `out/tg-spr18/test/run-feedback-fixed.json` — room-cleared seed
- `out/tg-spr18/ga-roomaware-300/run-genetic-20261103-105333.json` — GA output
- `out/tg-spr18/ga-roomaware-300/sol-feedback.json` — certified 54,224 solution
- `out/tg-spr18/ga-roomaware-300/score-feedback.json` / `solution-feedback.xml`
- `out/tg-spr18/ga-roomaware-300/score.json` — pre-feedback 54,184 (2 room
  collisions, not feasible)
