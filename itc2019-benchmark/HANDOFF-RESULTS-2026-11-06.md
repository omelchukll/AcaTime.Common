# ITC × AcaTime — handoff results (2026-11-06)

This is the consolidated handoff for the paper-writing agent. The authoritative
scorer is `itc2019-benchmark/tools/score.py`; all scores below were verified by
it on the competition-reduced DTU instances.

## Headline

- **4 certified ITC instances**: tg-fal17, tg-spr18, lums-fal17, lums-spr18.
- **2 are GA-success cases**: tg-fal17 and tg-spr18.
- lums-fal17 and lums-spr18 are **feasibility/seed results**, not GA
  improvements.
- iku-fal17 is **not certified** (70 room collisions remain).
- iku-spr18 is untried.
- 24 of the 30 ITC instances have students; they require student sectioning and
  are not directly comparable with the current pipeline.

## Certified results

| instance | official | time | room | dist | reference |
|---|---:|---:|---:|---:|---:|
| tg-fal17 | **6,889** best chained; 6,919 / 6,930 independent 600 s | — | — | — | optimum 4,215; UniTime 5,817 / 6,644 |
| tg-spr18 | **22,180** | 750 | 460 | 1,011 | optimum 12,704; UniTime 16,140 / 20,418 |
| lums-fal17 | **1,602** | 300 | 517 | 97 | best 349; UniTime 398 / 411.1 |
| lums-spr18 | **826** | 72 | 387 | 59 | best 95; LB 24 |

### tg-fal17

- GA room-aware W5 results: five 300 s runs 7,042–7,397 (median 7,325);
  independent 600 s 6,919 / 6,930; chained 6,889.
- Canonical seed: `out/tg-fal17/seed-6889-run.json`.
- The 6,889 result is the best chained run; report independent 600 s results
  separately.
- tg-fal17 is an **Early/Small** instance (711 classes, no students).

### tg-spr18

- First feasible seed 83,836; seed improved to 23,148 via full-soft LNS +
  group ruin + roomopt; GA 600 s + final roomopt → **22,180**.
- Relative: 1.75× optimum, 1.37× UniTime best, 1.09× UniTime average.
- Canonical seed: `out/tg-spr18/seed-23148-run.json` /
  `seed-23148-sol.json`; manifest `out/tg-spr18/SEED-23148.md`.
- Important caveat: the GA’s room-aware estimator treats soft SameRoom as
  invisible; final `roomopt` is required for the best result.

### lums-fal17

- 502 classes, 97 rooms, 20 weeks, no students; 12,821 meetings.
- First feasible 2,598 → LNS seed **1,602**.
- Relative: ~4.6× best known 349; ~3.9× UniTime average.
- The GA accepted **0 moves** on the 1,602 seed; this is a seed/repair result.
- Canonical seed: `out/lums-fal17/test/run-seed-1602.json` /
  `sol-seed-1602.json`; manifest `out/lums-fal17/SEED-1602.md`.
- Room-aware exact infrastructure was tested:
  - seed score 998,398 = 1,000,000 − 1,602;
  - `Population seeds: 1/1`;
  - 300 s exact GA accepted 0 moves.
- Reference: best 349, LB 254; finalists 349 / 386 / 486 / 558 / 813;
  UniTime 398 / 411.1.

### lums-spr18

- 487 classes, 73 rooms, 20 weeks, no students; 12,997 meetings.
- First feasible 1,417; LNS seed **826** (time 72, room 387, dist 59).
- Relative: ~8.7× best known 95; LB 24.
- No GA improvement claimed.
- Canonical seed: `out/lums-spr18/test/run-seed-826.json` /
  `sol-seed-826.json`; manifest `out/lums-spr18/SEED-826.md`.

### iku-fal17

- 2,641 classes, 214 rooms, 14 weeks, no students.
- Time-feasible; room feasibility blocked at **70 collisions** (5 unique
  pairs × 14 weeks).
- Fixed-time CP-SAT is infeasible; single/group greedy moves and targeted SA
  did not remove the last pairs.
- No official score. Exact joint time+room CP-SAT/LNS is the remaining route.
- Reference: best 18,968, LB 18,109, UniTime 27,867 / 29,553.

## Datasets and scope

ITC 2019 has **30 instances**: 10 Early, 10 Middle, 10 Late.

Only **6 are student-free** and directly comparable with the current pipeline:

- tg-fal17, tg-spr18, lums-fal17, lums-spr18 (all certified),
- iku-fal17 (blocked),
- iku-spr18 (untried).

The other **24** have students. Student sectioning is not modelled; running them
would be a handicapped/fixed-sectioning experiment and must not be compared to
published ITC results.

## Safe paper claims

Safe:

- An optimum-preserving ITC→AcaTime adapter plus independent scorer.
- Same GA core, opt-in ITC adapter; two successful ITC case studies.
- Room-light instances benefit from room-aware fitness; room-heavy instances
  expose the missing joint time+room optimization.
- Four certified feasible results; lums results are seed/repair results.
- AcaTime default behaviour was not intentionally changed; default ITC DTO is
  byte-identical (tg-fal17 MD5 `795c71aa82338945d00cd4ad4c6090e6`).

Do **not** claim:

- GA generalizes to all ITC instances.
- lums-fal17/lums-spr18 are GA improvements.
- student-bearing instances are comparable before sectioning is implemented.
- `IgnoreClassrooms=false` is sufficient for ITC room awareness; native
  AcaTime rooms do not encode ITC unavailability/penalties/one-room/SameRoom.

## Implementation status for room-aware work

Implemented (opt-in):

- per-slot room fields in ITC seed schedules;
- `--seed-rooms` room/candidate hint in the generated objective;
- `--room-aware-exact` for >31 rooms with word-packed one-room-per-class
  occupancy;
- opt-in `ExtraItcOperators=4` batch eviction operator.

Still missing:

- genuinely room-aware target selection;
- joint time+room moves with actual room blockers;
- repair-in-the-loop fitness;
- native AcaTime room model equivalence for ITC unavailability/penalties/SameRoom.

## Artifact index

- Top-level: `README.md`, `PLAN-ITC-GA.md`, `RESULTS-AND-FINDINGS.md`,
  `RESULTS-SNAPSHOT-2026-11-05.md`.
- Per-instance status: `out/*/STATUS.md`.
- Seeds/manifests: `out/tg-spr18/SEED-23148.md`,
  `out/lums-fal17/SEED-1602.md`, `out/lums-spr18/SEED-826.md`.
- Data provenance: `data/README.md`.
- Latest relevant commits:
  - `d07d476` — iku targeted group repair plateau;
  - `ad54e5d` — lums-spr18 826 seed;
  - `1b49b93` — opt-in room-aware eviction batch operator;
  - `7831655` — room-aware seed propagation and wide exact objective;
  - `d951ccc` — frozen pre-room-aware snapshot.
