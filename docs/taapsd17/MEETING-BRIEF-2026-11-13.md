# TAAPSD 2026 — supervisor meeting brief (2026-11-13)


## Resolved 2026-11-13

- **Authorship:** single author — Daniil Miroshnykov.
- **Title:** confirmed as `ACATIME HYBRID GENETIC ALGORITHM FOR UNIVERSITY COURSE TIMETABLING`.
- **Claim:** changed from “competitive with other timetabling algorithms” to “within the finalist range.”
- **ITC scope:** only the two GA-success cases, `tg-fal17` and `tg-spr18`; no extra ITC rows.
- **Track:** Computer Science — Algorithmic solutions.
- **Phone:** +380956234060.
- **DOI:** do **not** add the ITC artifact DOI to this paper as if it covered the production study. The existing DOI covers the ITC benchmark/code only. A separate anonymised AcaTime production-data artifact is future work and should not block this submission.

## Submission target

- Conference: **17th International Scientific Conference “Theoretical and Applied Aspects of Program Systems Development” (TAAPSD 2026)**
- Dates: **25–26 November 2026**, NaUKMA, Kyiv (hybrid)
- Deadline: **17 November 2026**
- Submission: paper in `.docx` + participation application to `taapsd_mail@ukma.edu.ua`
- Participation: free
- Language: English or Ukrainian; our paper is English

## Current paper status

Files:

- `docs/taapsd17/paper.md` — editable source
- `docs/taapsd17/paper.docx` — submission DOCX
- `docs/taapsd17/paper.pdf` — 2-page preview

Verified:

- exactly **2 pages**
- A4, 2.5 cm margins, Times New Roman 11 pt, single spacing, 1 cm indent
- English abstract: **9 rendered lines**
- **5 references** (limit: 5)
- table fits on page 2
- page 1 ends at 766.5 pt; page 2 at 728.4 pt

## Paper in one paragraph

The paper presents the AcaTime hybrid genetic algorithm for curriculum-based university
timetabling. It covers the production GA design, exact cheap delta evaluation,
copy-on-write/clone-elision engineering, and faculty-scale results: 17 validation runs
improve the Default schedule by 22–81% (median 43.3%). A short ITC 2019
external-validation paragraph reports 6,889 on `tg-fal17` (chained) and 22,180 on
`tg-spr18`. The unsupported representative 199k→256k run was removed.

## Open items

- **DOI:** keep the ITC artifact DOI out of the TAAPSD paper because it covers the
  ITC code/results, not the production faculty data. A separate anonymised AcaTime
  production-data artifact is future work.
- **Application:** all required fields are now available in `APPLICATION.md`.
- **Validation evidence:** `https://doi.org/10.5281/zenodo.24199144` (17 runs, sanitized logs).

## Application form

Fields are prepared in [`APPLICATION.md`](APPLICATION.md):

- title: `ACATIME HYBRID GENETIC ALGORITHM FOR UNIVERSITY COURSE TIMETABLING`
- author: Daniil Miroshnykov, PhD student
- organisation and mailing address
- telephone: `+380956234060`
- e-mail: `daniilmiroshnykov@knu.ua`
- track: Computer Science — Algorithmic solutions

## Next action

Send `paper.docx` and the application to `taapsd_mail@ukma.edu.ua` by
**17 November 2026**.
