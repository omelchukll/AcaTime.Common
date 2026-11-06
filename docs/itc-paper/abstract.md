# ITC 2019 paper — draft

**Working title:** BRIDGING ACATIME AND ITC 2019: CERTIFIED MULTI-INSTANCE RESULTS AND A DOMAIN-ADAPTIVE GENETIC ALGORITHM

**Author:** Daniil Miroshnykov, PhD student
**Affiliation:** Taras Shevchenko National University of Kyiv, Faculty of Computer Science and Cybernetics, Department of Theory and Technology of Programming
**Address:** 4d Akademika Hlushkova Ave., Kyiv 03022, Ukraine
**E-mail:** daniilmiroshnykov@knu.ua

## English abstract (10 rendered lines in the formatted draft)

ITC 2019 provides real-world instances and an official cost function, yet general timetabling systems are rarely evaluated on it. We adapt AcaTime, a curriculum-based system, to ITC 2019 with a semantics-preserving transformation and an independent scorer. On student-free instances we obtain four certified results. Two are GA-success cases: tg-fal17 reaches 6,889 (chained; 6,919/6,930 independent 600 s) and tg-spr18 reaches 22,180, after room-aware fitness and domain-specific operators. Two further instances, lums-fal17 and lums-spr18, are certified feasible seeds (1,602 and 826) but not GA improvements. The key lesson is that series-oriented operators are structurally blind to one-meeting classes; an opt-in class-pattern adapter fixes this, and room-aware fitness is the main quality lever. The tg-fal17 result is 1.7% above the best non-optimal finalist; tg-spr18 is 1.09× UniTime’s average. Student-bearing instances and the still-blocked iku-fal17 are left to the full study.

## Focus

This draft is deliberately **80% ITC / 20% AcaTime GA**. It reports a **multi-instance** result:

- two GA-success cases: `tg-fal17` and `tg-spr18`;
- two additional certified student-free seeds: `lums-fal17` and `lums-spr18`, explicitly not GA improvements;
- a short scope note for `iku-fal17` and the 24 student-bearing instances.

The full paper will carry the failure analysis, statistics and multi-instance ablations. This short paper keeps the failure analysis to a scope sentence so that the two success stories remain the focus.

The target venue and formatting requirements are not fixed yet. The current DOCX uses the TAAPSD-style two-page layout as a working format; adapt it to the target call when chosen.

## Files

- `paper.docx` — two-page draft (working format).
- `paper.pdf` — Word-exported preview, exactly 2 pages.
- `build_paper.py` — reproducible generator for the DOCX.

## Notes

- `tg-fal17`: 6,889 chained; 6,919/6,930 independent 600 s; 7,042 best 300 s (median 7,325). The 6,889 is 1.7% above the best non-optimal finalist 6,774 and better than the 7,358 and 8,044 finalists, but still behind 6,774, UniTime 5,817/6,644 and the 4,215 optimum.
- `tg-spr18`: 22,180 at 600 s + final roomopt; 1.75× optimum, 1.37× UniTime best, 1.09× UniTime average; beats only the weakest finalist (31,900).
- `lums-fal17` 1,602 and `lums-spr18` 826 are certified seeds/repair results, **not** GA improvements.
- `iku-fal17` remains blocked by joint room feasibility (70 room collisions); `iku-spr18` is untried. One scope sentence is enough for the short paper.
- The room-aware headline uses a per-meeting room relaxation plus a final one-room-per-class room pass; the exact one-room-per-class ablation is weaker (7,053/7,220 at 600 s).
- The paper uses the university e-mail `daniilmiroshnykov@knu.ua`.
