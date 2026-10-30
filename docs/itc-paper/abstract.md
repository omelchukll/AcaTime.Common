# ITC 2019 paper — draft

**Working title:** BRIDGING ACATIME AND ITC 2019: A CERTIFIED BENCHMARK PIPELINE AND DOMAIN-ADAPTIVE GENETIC ALGORITHM

**Author:** Daniil Miroshnykov, PhD student
**Affiliation:** Taras Shevchenko National University of Kyiv, Faculty of Computer Science and Cybernetics, Department of Theory and Technology of Programming
**Address:** 4d Akademika Hlushkova Ave., Kyiv 03022, Ukraine
**E-mail:** daniilmiroshnykov@knu.ua

## English abstract (10 rendered lines in the formatted draft)

ITC 2019 provides real-world instances and an official cost function, yet general timetabling systems are rarely evaluated on it. We adapt AcaTime, a curriculum-based timetabling system, to the reduced instance tg-fal17 (711 classes, 829 meetings, 23 rooms, 14 weeks). A semantics-preserving transformation maps candidate patterns to AcaTime slots; an independent scorer implements the official cost function. The Default algorithm solves cuts through 400 classes but hits a structural wall at 550+; a feasibility-first pipeline with targeted large-neighbourhood search reaches 7,800. The original GA operators are blind to one-meeting series; an opt-in class-pattern adapter improves a feasible seed from 22,267 to 10,200 (−54%) and an optimised baseline from 11,450 to 9,424 (−18%). Absolute quality remains behind the finalists (6,774–8,044) and UniTime (5,817). We report the transformation, comparison, and negative findings.

## Focus

This draft is deliberately **80% ITC / 20% AcaTime GA**. It is the companion to the TAAPSD paper: the TAAPSD paper covers the GA design and production results, while this draft covers the benchmark transformation, the independent scorer, the constructive wall, the feasibility-first LNS pipeline, the domain adapter, and the honest comparison with published results.

The target venue and formatting requirements are not fixed yet. The current DOCX uses the TAAPSD-style two-page layout as a working format; adapt it to the target call when chosen.

## Files

- `paper.docx` — two-page draft (working format).
- `paper.pdf` — Word-exported preview, exactly 2 pages.
- `build_paper.py` — reproducible generator for the DOCX.

## Notes

- The comparison values are corrected against the J.UCS/ITC 2019 sources:
  - proven optimum: 4,215;
  - UniTime 2-h average: 5,817;
  - best non-optimal finalist: 6,774;
  - other finalists: 7,358 and 8,044;
  - 8,990 is the ITC 2019 first milestone, **not** a UniTime result.
- The draft uses the university e-mail `daniilmiroshnykov@knu.ua`.
- The TAAPSD paper cites the ITC validation only briefly; this draft carries the detailed comparison.
