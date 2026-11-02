# GA recheck from the 7,800 seed — 2026-10-30

Three independent 300 s GA runs from `seed-7800-run.json`:

```bash
Adapter=itc ExtraItcOperators=3 IgnoreClassrooms=true \
InitialPopulationSize=1 GeneticIterations=1000000 \
SeedSchedule=out/tg-fal17/seed-7800-run.json
```

Seed estimate 992,636 -> proxy 7,364 (time + distribution; rooms excluded).

| run | GA estimate | GA proxy | best official after room-aware repair | repair restarts |
|---|---:|---:|---:|---:|
| 1 | 993,424 | 6,576 | 7,639 | 60 |
| 2 | 993,172 | 6,828 | **7,310** | 312 |
| 3 | 992,940 | 7,060 | 9,488 | 24 |

All three runs improved the proxy. The raw GA output is room-infeasible
(fixed-time roomsearch: 17/10/11 collisions); official costs require
`solve.py InitSol=<GA output>`.

## Best solution: 7,310

`r2/rep-s296.json` (repair seed 296) is feasible under `tools/score.py`:

- time 2,684 -> 5,368
- room 422
- distribution 76 -> 1,520
- total **7,310**

The 7,800 solution has time 2,732, room 436, distribution 95. The 7,310
improves all three components: -96, -14, -380 = **-490 (-6.3%)**.

Comparison: 4,215 optimum; 5,817 UniTime 2-h average; 6,774 Lemos;
**7,310 GA + repair**; 7,358 Er-rhaimini; 8,044 Gashi.

## Distribution over 312 repair restarts (run 2)

All 312 feasible: min 7,310; p10 7,608; median 7,925; mean 8,502; max 11,991.
Only 98/312 (31.4%) beat 7,800; only 1/312 beat 7,358; none beat 6,774.
The 7,310 is a real but rare tail, not the typical repair outcome.

## Artifacts

- `r2/rep-s296.json` — 7,310 solution
- `r2/solution-ga-7310.xml` — ITC-canonical XML
- `r2/score-s296.json` — official scorer report
- `r2/run-genetic-*.json` — raw GA output for run 2
- `r1|r2|r3/runner.log.gz` — full runner logs for the three GA runs

Bulk per-restart JSON/log files were removed after the summary was written;
the numbers above are the retained record.
