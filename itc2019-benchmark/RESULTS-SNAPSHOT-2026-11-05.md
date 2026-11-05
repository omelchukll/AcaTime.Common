# Frozen ITC results snapshot — 2026-11-05

This is the frozen comparison point **before** the room-aware GA experiments on
`lums-fal17`. All results below were verified by the independent scorer
(`tools/score.py`) using the competition-reduced DTU instances. All AcaTime
core behaviour is unchanged; ITC support remains opt-in.

## Certified results

| instance | status | official cost | time | room | dist | reference |
|---|---|---:|---:|---:|---:|---|
| `tg-fal17` | certified | **6,889** best chained; 6,919 / 6,930 independent 600 s | — | — | — | optimum 4,215; UniTime 5,817 / 6,644 |
| `tg-spr18` | certified | **22,180** | 750 | 460 | 1,011 | optimum 12,704; UniTime 16,140 / 20,418 |
| `lums-fal17` | certified | **1,602** | 300 | 517 | 97 | best 349; UniTime 398 / 411 |
| `iku-fal17` | not feasible yet | — | — | — | — | still blocked at 70 room collisions |

`lums-fal17` first became feasible at 2,598; the improved seed is 1,602. The
remaining gap on LUMS is dominated by room (517) and time (600), not
distribution (97 × weight 5 = 485).

## Frozen seed files

- `tg-fal17`: `out/tg-fal17/seed-6889-run.json` and the W5 artifacts in
  `out/tg-fal17/ga-roomaware/`
- `tg-spr18`: `out/tg-spr18/seed-23148-run.json` /
  `seed-23148-sol.json`, manifest `out/tg-spr18/SEED-23148.md`
- `lums-fal17`: `out/lums-fal17/test/run-seed-1602.json` /
  `sol-seed-1602.json`, manifest `out/lums-fal17/SEED-1602.md`

## Frozen references

- `tg-fal17`: optimum 4,215 (Holm/Mikkelsen); finalists 6,774 / 7,358 / 8,044;
  UniTime 2-h best 5,817, 50-run average 6,644. Our best is 6,889 (chained),
  independent 600 s 6,919 / 6,930, 300 s best 7,042 / median 7,325.
- `tg-spr18`: optimum 12,704; finalists 12,704 / 12,856 / 15,992 / 19,738 /
  31,900; UniTime 2-h best 16,140, average 20,418. Our best is 22,180.
- `lums-fal17`: best known 349; LB 254; finalists 349 / 386 / 486 / 558 / 813;
  UniTime 2-h best 398, average 411.1. Our best is 1,602.

## Invariants to preserve while experimenting

1. Default (non-ITC) AcaTime DTO and GA behaviour must remain unchanged.
2. ITC changes stay opt-in/additive; default ITC DTO should remain
   byte-identical.
3. `score.py` is the only referee; internal estimates are not results.
4. Do not overwrite the user's paper/journal drafts in `docs/`.

## Git state

Frozen at tag `itc-results-2026-11-05` (base results commit `1eabeec`, lums-fal17 seed 1,602). The room-aware GA work
starts after this snapshot.
