# TAAPSD 2026 — supervisor meeting brief (2026-11-13)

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
- English abstract: **10 rendered lines**
- **5 references** (limit: 5)
- table fits on page 2
- page 1 ends at 766.5 pt; page 2 at 728.4 pt

## Paper in one paragraph

The paper presents the AcaTime hybrid genetic algorithm for curriculum-based university
timetabling. It covers the production GA design, exact cheap delta evaluation,
copy-on-write/clone-elision engineering, and faculty-scale results: 17 validation runs
improve the Default schedule by 22–81%, with a representative run raising 199,180 to
256,450 (+28.7%) in 62.5 s. A short ITC 2019 external-validation paragraph reports
6,889 on `tg-fal17` (chained) and 22,180 on `tg-spr18`.

## Decisions for the supervisor

1. **Authorship** — keep single author, or add supervisor/co-authors?
2. **Final title** — current working title:
   `ACATIME HYBRID GENETIC ALGORITHM FOR UNIVERSITY COURSE TIMETABLING`
3. **Claim wording** — the conclusion currently says the design “is also competitive
   with other timetabling algorithms.” Given the ITC numbers, consider “is within the
   finalist range” or “approaches specialised solvers” instead.
4. **ITC scope** — the text says four student-free instances were mapped, but only
   `tg-fal17` and `tg-spr18` are reported in the paper. Keep it as a brief validation,
   or mention the two `lums` certified seeds too?
5. **Artifact DOI** — optional: add
   `Data/code: doi.org/10.5281/zenodo.24083720` before the references. It covers the GA
   code and ITC results, not the production faculty data.
6. **Track** — likely “Algorithmic solutions” (Computer Science) or “Software for AI
   systems” (Software Engineering).

## Application form still needs

- scientific topic/title;
- authors’ full names, academic titles, degrees and positions;
- full organisation name;
- mailing address including postal code;
- contact telephone with area code;
- email address.

We have the title, author, affiliation, address and email. **Phone number is missing.**

## Suggested meeting outcome

- confirm authorship and title;
- decide whether to soften the “competitive” sentence;
- decide whether to include the artifact DOI and the two `lums` seeds;
- provide the phone number for the application;
- confirm the track.
