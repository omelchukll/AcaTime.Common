# IT&I(s) 2026 — short-paper submission

Target: **XIII International Satellite Conference “Information Technology and Implementation” (IT&I(s)-2026)**, 20 November 2026, Kyiv.

## Status

- Short-paper / “тези” track: **1–2 pages**.
- Submission deadline extended to **10 November 2026** (per organisers’ message).
- Conference language: English.
- Submission e-mail: `iti.fit@knu.ua`.
- Fee: 200 UAH; 100 UAH for postgraduate students.

This is **not** the main IT&I Springer CCIS full-paper track; that track’s deadline has passed.

## Template facts

From the official `.doc` template and its rendered PDF:

- A4, 2 pages.
- Margins: 2 cm.
- Body: Times New Roman **14 pt**, justified.
- Title: 14 pt, bold, uppercase, centred.
- Author: 14 pt bold italic; position 14 pt; university 14 pt italic.
- References: 12 pt, APA style.
- Header: “Information Technology and Implementation (IT&Is-2026)” + page number.
- No abstract section in the sample.
- The sample fits roughly 550–650 words plus a compact table.

## Files

- `paper-itis.md` — condensed Markdown source (**source of truth**).
- `paper-itis.docx` — submission-style DOCX (A4, 14 pt body, 12 pt references).
- `paper-itis.pdf` — preview, exactly 2 pages.
- `build_paper.py` — reproducible generator; it parses `paper-itis.md` and preserves the author’s wording (no grammar or typo corrections).

## Current length

- 2 pages, about 648 words including references.
- Page 1: title, author block, Introduction, Bridge, Results, table.
- Page 2: What made it work, Additional datasets and scope, Conclusion, references.

## Content

- Bridge + independent scorer, briefly.
- Two GA-success cases: `tg-fal17` 6,889 chained (6,919/6,930 independent 600 s) and `tg-spr18` 22,180.
- Four-row certified table, including `lums-fal17` 1,602 and `lums-spr18` 826 as certified seeds.
- One scope sentence for `iku-fal17` and the 24 student-bearing instances.
- Four references.

## Before sending

- Confirm with `iti.fit@knu.ua` that the 10 November extension is for paper submission.
- Confirm whether they require the exact `.doc` template or accept `.docx`.
- Check the final fee for postgraduate authors.
- Attach the DOCX (and PDF if requested).
