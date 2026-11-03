# tg-spr18: first end-to-end attempt (2026-11-03)

Instance (competition-reduced): 676 classes, 24 room records, 16 weeks,
0 students, 9,657 candidate patterns; 71,851 hard pairs, including **1 hard
SameRoom** and **4 hard Precedence** constraints.

Run:

- time feasibility: **0 violations in 0.09 s** (localsearch, travel-aware);
- GroupRoomSolver: **3 room collisions** remaining;
- official scorer: **not feasible** — 2 hard Precedence violations plus 3 room
  collisions.

Best (invalid) cost from this run: 86,916 (time 8,748, room 1,240,
distribution 3,409).

The four Precedence pairs are mutually coupled; single-class and pair-level
moves did not reduce them, and a small 8-class CP-SAT neighborhood also failed
to produce a state with zero hard violations under the current model. No
official tg-spr18 score is claimed.

Next: exact hard-constraint LNS over the Precedence/SameRoom classes (or fix
the Precedence handling in the time model), then GroupRoomSolver + score.
