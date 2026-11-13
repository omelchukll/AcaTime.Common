# TAAPSD 2026 — AcaTime GA paper

**Title:** ACATIME HYBRID GENETIC ALGORITHM FOR UNIVERSITY COURSE TIMETABLING

**Author:** Daniil Miroshnykov, PhD student
**Affiliation:** Taras Shevchenko National University of Kyiv, Faculty of Computer Science and Cybernetics, Department of Theory and Technology of Programming
**Address:** 4d Akademika Hlushkova Ave., Kyiv 03022, Ukraine
**E-mail:** daniilmiroshnykov@knu.ua  
**Phone:** +380956234060

## English abstract (10 rendered lines in the formatted paper)

University course timetabling (UCTP) is a combinatorial problem in which practical solvers must balance quality with a short planning budget. We present the AcaTime hybrid genetic algorithm (GA), a solver for curriculum-based timetabling. The GA combines constructive seeding, series mutation, swaps, ejection-chain relocation, destroy-repair, islands, horizontal gene transfer and exact cheap delta evaluation. Copy-on-write state and clone elision keep the search within a 60s budget. On faculty-scale data (830 student groups, 7,485 lesson slots) validation runs improve the initial schedule by 22–81%; a representative run raises 199,180 to 256,450 (+28.7%) in 62 s. A brief ITC 2019 validation shows the design generalises: an opt-in class-pattern adapter and room-aware fitness yield 6,889 on tg-fal17 and 22,180 on tg-spr18. The paper discusses the engineering lessons and the boundary to specialised solvers.

## Focus

This paper is deliberately **80% AcaTime GA / 20% ITC**. It covers the GA design, the engineering that made it fast enough for production, and the faculty-scale results. ITC 2019 appears only as a short external-validation paragraph; the full transformation, scorer and benchmark comparison are in `docs/itc-paper/` and are intended for a separate venue.

## Files

- `paper.docx` — formatted two-page paper (A4, 2.5 cm margins, Times New Roman 11 pt, single spacing).
- `paper.pdf` — Word-exported preview, exactly 2 pages.
- `build_paper.py` — reproducible generator for the DOCX.

## Notes

- The title is a working title and can be changed without touching the body.
- The paper uses the university e-mail `daniilmiroshnykov@knu.ua`.
- The 22–81% range is from 17 validation runs; the representative +28.7% run and the +33% second run are reported separately in the paper.
- The ITC comparison is intentionally reduced to one paragraph; the full multi-instance comparison lives in the ITC draft (`docs/itc-paper/`).
- ITC headline: four certified student-free instances; `tg-fal17` 6,889 chained (6,919/6,930 independent 600 s), `tg-spr18` 22,180, and `lums-fal17`/`lums-spr18` as certified seeds (1,602/826), not GA improvements.
