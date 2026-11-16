# TAAPSD 2026 — AcaTime GA paper

**Title:** ACATIME HYBRID GENETIC ALGORITHM FOR UNIVERSITY COURSE TIMETABLING

**Author:** Daniil Miroshnykov, PhD student
**Affiliation:** Taras Shevchenko National University of Kyiv, Faculty of Computer Science and Cybernetics, Department of Theory and Technology of Programming
**Address:** 4d Akademika Hlushkova Ave., Kyiv 03022, Ukraine
**E-mail:** daniilmiroshnykov@knu.ua
**Phone:** +380956234060

## English abstract (9 rendered lines in the formatted paper)

University course timetabling (UCTP) is a combinatorial problem in which practical solvers balance solution quality with a short timing budget. We present the AcaTime hybrid genetic algorithm (GA), a solver for the curriculum-based timetabling problem. The GA combines constructive seeding, series mutation, swaps, ejection-chain relocation, destroy-repair, islands, horizontal gene transfer and exact cheap delta evaluation. Copy-on-write state and clone elision keep the search within a 60 s budget. Using faculty data for problem (830 student groups, 7,485 lesson slots), final 17 validation runs improved the initial schedule by 22–81% (median 43.3%). An ITC 2019 validation shows that the design is verifiable on a generic problem, with results on tg-fal17 and tg-spr18 datasets. The paper discusses the engineering lessons and the boundaries of the GA solver.

## Focus

This paper is deliberately **80% AcaTime GA / 20% ITC**. It covers the GA design, the engineering that made it fast enough for practical deployment, and the faculty-scale results. ITC 2019 appears only as a short external-validation paragraph; the full transformation, scorer and benchmark comparison are in `docs/itis/` and are intended for a separate venue.

## Files

- `paper.docx` — formatted two-page paper (A4, 2.5 cm margins, Times New Roman 11 pt, single spacing).
- `paper.pdf` — Word-exported preview, exactly 2 pages.
- `build_paper.py` — reproducible generator for the DOCX.

## Notes

- The title is a working title and can be changed without touching the body.
- The paper uses the university e-mail `daniilmiroshnykov@knu.ua`.
- The 22–81% range is from 17 validation runs; all 17 are recorded in `acatime-production-evidence`.
- The ITC comparison is intentionally reduced to one paragraph; the full multi-instance comparison lives in the ITC draft (`docs/itc-paper/`).
- ITC headline: four certified student-free instances; `tg-fal17` 6,889 chained (6,919/6,930 independent 600 s), `tg-spr18` 22,180, and `lums-fal17`/`lums-spr18` as certified seeds (1,602/826), not GA improvements.

**Validation evidence DOI:** 10.5281/zenodo.24199144
