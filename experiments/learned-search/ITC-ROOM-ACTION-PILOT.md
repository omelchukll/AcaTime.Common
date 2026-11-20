# ITC room-aware action pilot — negative

Status: measured, 2026-11-16
Branch: `learned-decision-models`

## 1. Goal

B2 of the meta-model plan: test whether a room-aware post-pass can turn the
existing time-only ITC schedules into a valid official-score action. If it
could, the runtime portfolio would gain a second constraint dimension
(rooms vs time), which is necessary for a cross-domain meta-controller.

## 2. What was tried

Input: the final time schedules from the 25-run runtime portfolio gate
(`data/portfolio-v2-gate/<instance>-s<seed>/run-genetic-*.json`).

Actions:

- `roomsearch` for 10 s and 120 s;
- `roomrepair` for 60 s and 300 s, followed by `roomsearch`;
- official scoring via `itc2019-benchmark/tools/score.py`.

Instances: `lums-spr18`, `lums-fal17`, `tg-spr18`, `tg-fal17`.

## 3. Result

The 10 s roomsearch pass produced tempting official totals:

| Instance | 10 s roomsearch total (5 seeds) | Prior certified best |
|---|---:|---:|
| `lums-spr18` | 362–424 | 826 |
| `lums-fal17` | 575–599 | 1,602 |
| `tg-fal17` | 7,270–7,632 | 6,889 |
| `tg-spr18` | 44,206–49,168 | 22,180 |

But **these solutions are not room-feasible**:

- `score.py` reports **1,950** violations on `lums-spr18` and **4,941** on
  `lums-fal17`; the examples are all `room-collision`.
- `tg-fal17` has 8–16 room collisions and `tg-spr18` has 13–21.
- The project's certification standard requires **0 hard and 0 room
  collisions**.

Longer room passes do not fix it:

| Attempt | `lums-spr18` room collisions |
|---|---:|
| `roomsearch` 10 s | 1,950 |
| `roomsearch` 120 s | 1,784 |
| `roomrepair` 60 s + `roomsearch` 10 s | 1,370 |
| `roomrepair` 300 s + `roomsearch` 30 s | 992 |

The time-only GA schedule is too room-infeasible for a post-pass to repair.

## 4. Conclusion

**B2 is not validated.** A 10 s or 120 s room post-pass does not create a valid
ITC action. The low official sums are invalid and must not be reported as
improvements.

The real blocker is earlier: the time search itself is room-blind. A room-aware
action has to change the time assignment (avoid peak room overload) or use the
existing full-soft LNS/room pipeline. That is a larger change than a 2 s
runtime action.

## 5. What this means for the meta-model

- The production runtime signal (+1.41 pp) remains the only valid meta-gap.
- ITC still has no measured, feasible runtime action headroom.
- Do not add `roomsearch` as a 2 s action; it is neither feasible nor fast
  enough.
- A verifiable ITC meta-model needs a **room-aware time search** first. Until
  then, ITC cannot be used as a positive cross-domain test.

## 6. Files

- `data/itc-roomsearch.json` — official totals with `valid=false` and
  `room_collisions` fields.
- `eval_itc_roomsearch.py` — roomsearch/score harness.
- Raw `/tmp` solutions were used only for the diagnosis and are not results.
