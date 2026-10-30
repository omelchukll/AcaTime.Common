# TAAPSD 2026 — AcaTime GA paper

**Working title:** THE ACATIME HYBRID GENETIC ALGORITHM FOR UNIVERSITY COURSE TIMETABLING: DESIGN, ENGINEERING, AND PRACTICAL RESULTS

**Author:** Daniil Miroshnykov, PhD student
**Affiliation:** Taras Shevchenko National University of Kyiv, Faculty of Computer Science and Cybernetics, Department of Theory and Technology of Programming
**Address:** 4d Akademika Hlushkova Ave., Kyiv 03022, Ukraine
**E-mail:** daniilmiroshnykov@knu.ua

## English abstract (10 rendered lines in the formatted paper)

University course timetabling (UCTP) is a hard combinatorial problem whose practical solvers must balance quality with a short planning budget. We present the AcaTime hybrid genetic algorithm (GA), a production solver for curriculum-based timetabling. The GA combines constructive seeding, series mutation, swaps, ejection-chain relocation, destroy-repair, islands, horizontal gene transfer and exact cheap delta evaluation. Copy-on-write state and clone elision keep the search within a 60 s budget. On faculty-scale data (830 groups, 7,485 slots), 17 validation runs improve the Default schedule by 22–81%; a representative run raises 199,180 to 256,450 (+28.7%) in 62.5 s. A brief ITC 2019 validation shows the design generalises but needs a class-pattern adapter; the adapted GA improves a feasible seed by 54% and an optimised baseline by 18%. The paper discusses the engineering lessons and the boundary to specialised solvers.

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
- The ITC comparison is intentionally reduced to one paragraph; the corrected full comparison lives in the ITC draft.
