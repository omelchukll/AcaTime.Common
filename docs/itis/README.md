# IT&I(s) 2026 — short-paper submission

Target: **XIII International Satellite Conference “Information Technology and Implementation” (IT&I(s)-2026)**, 20 November 2026, Kyiv.

> **Status update — 19 November 2026:** a draft IT&Is satellite proceedings TOC was
> posted in the Facebook group; it does **not** list the AcaTime paper. The post invites
> corrections to `iti.fit@knu.ua` before the program is published. See
> [`FOLLOW-UP-2026-11-18.md`](FOLLOW-UP-2026-11-18.md) for the short correction message.
>
> **Previous update — 18 November:** no acceptance notification and no published
> IT&I(s) program yet (the site says “Will be soon…”). The main IT&I conference is
> 19–20 November; the satellite is 20 November only.

## Status

- Short-paper / “тези” track: **1–2 pages**.
- Submission deadline extended to **10 November 2026** (per organisers’ message).
- Conference language: English.
- Submission e-mail: `iti.fit@knu.ua`.
- Fee: 200 UAH; 100 UAH for postgraduate students.

This is **not** the main IT&I Springer CCIS full-paper track; that track’s deadline has passed.

## Template facts

From the working 2026 template and its rendered PDF:

- A4, 2 pages.
- Margins: 2 cm.
- Body: Times New Roman **14 pt**, justified.
- Title: 14 pt, bold, uppercase, centred.
- Author: 14 pt bold italic; position 14 pt; university 14 pt italic.
- References: 12 pt, numeric [1] style (matching the template).
- Header: “Information Technology and Implementation (IT&Is-2026)” + page number.
- No abstract section in the sample.
- The sample fits roughly 550–650 words plus a compact table.

Note: the file downloaded from the conference site on 2026-11-09 is a **4-page
sample** with US-Letter geometry and a stale 2025 header. See
[`FORMAT-CHECK.md`](FORMAT-CHECK.md) for the comparison and recommendation.

## Files

- `paper-itis.md` — condensed Markdown source (**source of truth**).
- `paper-itis.docx` — submission-style DOCX (A4, 14 pt body, 12 pt references).
- `paper-itis.pdf` — preview, exactly 2 pages.
- `build_paper.py` — reproducible generator; it parses `paper-itis.md` and preserves the author’s wording (no grammar or typo corrections).

## Current length

- 2 pages, about 710 words excluding references (about 837 including references and table).
- Page 1: title, author block, Introduction, why ITC 2019 / data provenance, Bridge, why AcaTime rather than UniTime, start of Results.
- Page 2: rest of Results, table, What made it work, Additional datasets and scope, Conclusion, references.

## Content

> **Correction note (2026-11-13):** the submitted ITI(s) text says “possible licenses issues” and “rewriting Unitime codebase”. Both are inaccurate/too strong: UniTime 4.x is Apache 2.0, support exists, and new local constraints require Java extensions rather than a full rewrite. Do not reuse this wording. See `docs/journal/PAPER-A-BUILD-VS-ADOPT.md` for the verified facts.

- Why ITC 2019: last competition devoted to university course timetabling; later competitions moved to sports (ITC 2021) and healthcare (IHTC 2024).
- Data provenance: competition-reduced DTU instances, not the raw competition XML; cites the DTU dataset DOI.
- Why AcaTime GA exists: rules are per-season user scripts; the Default constructive search gives a feasible start, but the GA is the production post-optimizer (60 s in production; 600 s in the ITC runs, 900 s chained) and is rule-agnostic thanks to cheap delta evaluation. The published UniTime reference uses 2 h. UniTime’s solver rules are Java classes, not user scripts; adapting it would require re-encoding our curriculum model and writing Java extensions. ITC 2019 is the neutral check: not a claim that AcaTime beats UniTime on score, but that it is within the finalist range at a much shorter budget while matching our rules, making it the better institutional fit.
- Bridge + independent scorer, briefly.
- Two GA-success cases: `tg-fal17` 6,889 chained (6,919/6,930 independent 600 s) and `tg-spr18` 22,180.
- Four-row certified table, including `lums-fal17` 1,602 and `lums-spr18` 826 as certified seeds.
- One scope sentence for `iku-fal17` and the 24 student-bearing instances.
- Data/code DOI: `10.5281/zenodo.24083720` (artifact `v0.1.0`).
- Five references, numbered 1.–5. with [n] in-text.

## Before sending

- Confirm with `iti.fit@knu.ua` that the 10 November extension is for paper submission.
- Confirm whether they require the exact `.doc` template or accept `.docx`.
- Check the final fee for postgraduate authors.
- Attach the DOCX (and PDF if requested).
