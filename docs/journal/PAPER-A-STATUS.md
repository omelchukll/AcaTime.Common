# Paper A — status and evidence snapshot

**Updated:** 2026-11-13
**Status:** working draft v0.2; not submission-ready
**Target:** *Bulletin of Taras Shevchenko National University of Kyiv. Physics and Mathematics* (KNU Visnyk)
**Working title:** *The AcaTime Genetic Algorithm: Design, Engineering, and Production Evaluation*

## Bottom line

Paper A is viable as a design-science case study of a faculty-scale timetabling system.
The core 17-run validation evidence is now frozen and public, and the manuscript can be
expanded from the TAAPSD paper without inventing new claims.

The main remaining gap is not more headline results. It is a **formal experimental
protocol**: fixed hardware, repeated configurations, engineering ablations with
statistical summaries, and careful separation between faculty-scale measurements and
controlled experiments.

**Build-versus-adopt evidence:** [`PAPER-A-BUILD-VS-ADOPT.md`](PAPER-A-BUILD-VS-ADOPT.md)
records the verified UniTime facts and the stronger forward-looking argument: AcaTime+GA
is evaluated against UniTime on data fit, rule-change latency, workflow, ownership and
risk, not on sunk cost or prior deployment. Licensing and support are **not** valid
objections: UniTime 4.x is Apache 2.0 and free/commercial support exists. Performance is
treated as scientific credibility, not superiority.

## Current evidence

### Faculty-scale case study

- Dataset: 830 student groups, 7,485 lesson slots, one faculty-scale season.
- Campaign: August–September 2026; 183 tuning runs; **17 final validation runs**
  from 2026-09-02.
- Budget: 60 s search budget; reported wall-clock duration 70–80 s per run.
- All 17 runs exited successfully.
- Improvement over the best Default seed:
  - range: **22.41%–80.79%**;
  - median: **43.30%**;
  - mean: **47.51%**;
  - **17/17 runs improved**.
- Evidence package: <https://doi.org/10.5281/zenodo.24199144>
  (version `v0.1.0`, concept DOI `10.5281/zenodo.24199143`).
- Contains: per-run summaries, `runs.csv`, shared configuration, sanitized logs,
  checksums, claim map and verification script.
- Does **not** contain raw faculty data or schedules.

**Removed from Paper A:** the representative `199,180 → 256,450 (+28.7%)` run and
the `186,550 → 247,750 (+33%)` run. They are not part of the 17-run validation set
and are not covered by the public evidence package.

### ITC 2019 external validation

Four student-free instances are certified:

| Instance | Certified result | Status |
|---|---:|---|
| `tg-fal17` | **6,889** best chained; 6,919 / 6,930 independent 600 s | GA-success case |
| `tg-spr18` | **22,180** | GA-success case |
| `lums-fal17` | **1,602** | seed/repair result; GA accepted 0 moves |
| `lums-spr18` | **826** | seed/repair result; no GA improvement claimed |
| `iku-fal17` | — | blocked; 70 room collisions remain |

- Artifact: <https://doi.org/10.5281/zenodo.24083720>
  (version `v0.1.0`, concept DOI `10.5281/zenodo.24083719`).
- Paper A uses only the **two GA-success cases** in a short external-validation
  paragraph: `tg-fal17` 6,889 and `tg-spr18` 22,180.
- Paper B owns the full four-instance bridge, seed/repair distinctions, negative
  results and comparison.
- Do not describe `lums-fal17` or `lums-spr18` as GA wins.
- Do not claim the ITC artifact covers production data.

### Engineering measurements

The cheap-delta speedup, copy-on-write timings, clone-consistency fix and parallel
lineage gains remain **development measurements** from the implementation work.
They are useful evidence for the engineering thesis, but they were not collected
under a single controlled protocol. Paper A must label them accordingly unless
they are rerun.

## What changed since the 2026-10-30 draft

- The 17-run validation set replaced the two representative production runs.
- The validation range and median are now fixed: 22–81% and 43.3%.
- The production evidence DOI is available and should be cited.
- The ITC results advanced from the old single-instance `7,310` / `9,424` framing
  to four certified student-free instances, including `6,889` and `22,180`.
- The TAAPSD paper was finalized and can be cited as the preliminary conference
  version.
- The old `+28.7%` / `+33%` claims must not reappear in the journal version.

## Manuscript status

- Main text: approximately **5,700 words** (target 6,500–7,000; maximum 8,000).
- References: **27 starter entries**; target 40–60, at least 30% Scopus/WoS.
- Structure: IMRAD, with separate Methods, Results, Discussion and Conclusions.
- Figures: three planned; none final.
- Tables: build-versus-adopt requirements, production summary, engineering ablations,
  per-rule speedups; need final formatting and a per-run table or appendix.
- Abstract: English draft is 1,884 characters with spaces; Ukrainian draft is
  2,091. Both are within the 1,800–2,500 limit but still need author verification
  and journal-style structuring.
- Metadata: UDC, ORCID, co-authors, CRediT, acknowledgments, funding and final
  repository links remain open.
- Terminology: the working title and abstract currently say “production evaluation”.
  If AcaTime is not yet deployed, use “faculty-scale evaluation” or
  “deployment-oriented evaluation” and avoid claiming an installed production system.

## Claim ledger for Paper A

| Claim | Status | Source |
|---|---|---|
| 830 groups / 7,485 slots | verified | production evidence README |
| 17 validation runs, all improved | verified | `runs.csv` |
| 22.41–80.79%, median 43.30%, mean 47.51% | verified | `runs.csv`, verifier |
| 183 tuning runs | internal campaign record | benchmark-results |
| 60 s budget; 70–80 s wall-clock | verified per-run summaries | `runs.csv` |
| Cheap delta speedup 6.5×–16.3× (avg 9.2×) | development measurement | implementation notes |
| COW clone 52.1 s → 13.6 s; operations ×4.5 | development measurement | implementation notes |
| Clone fix 894 → 1,361 iterations | development measurement | implementation notes |
| Parallel lineages +17% mean delta | development measurement | implementation notes |
| `tg-fal17` 6,889; 6,919/6,930 independent 600 s | certified | ITC artifact; handoff |
| `tg-spr18` 22,180 | certified | ITC artifact; handoff |
| `lums-fal17` 1,602; `lums-spr18` 826 | certified seed/repair | ITC artifact; handoff |
| `199,180 → 256,450`; `186,550 → 247,750` | **not covered** | removed |

## Required decisions

1. **Authorship:** sole author or supervisor/co-authors; CRediT roles.
2. **Language:** English or Ukrainian.
3. **Venue confirmation:** KNU Visnyk current Scopus/Q4 status and whether a
   Category A publication is required for the PhD.
4. **ITC scope:** keep the short two-instance paragraph in Paper A and reserve the
   four-instance analysis for Paper B.
5. **Experimental ambition:** whether to run a formal ablation campaign or present
   Paper A as a design-science case study with development measurements clearly
   labelled.

## Next actions

1. Expand `PAPER-A-DRAFT.md` from ~5,700 to 6,500–7,000 words:
   - related work and research gap;
   - formal model and operator details;
   - engineering complexity/exactness argument;
   - faculty-scale results with the 17-run distribution;
   - limitations and threats to validity.
2. ~~Insert the build-versus-adopt rationale as an Introduction subsection with a qualitative decision table.~~ Done 2026-11-13 (`§1.1`, Table 1); retain the forward-looking framing.
3. Build the final per-run table or appendix (the summary table is now Table 2).
4. Verify that Section 4.2 and Data Availability stay aligned with the final ITC and production DOIs.
5. Add the planned figures (architecture, operator neighbourhood, convergence/runtime).
6. Expand the bibliography and verify all references.
7. Decide whether the engineering ablations can be rerun under one protocol; if
   not, present them explicitly as development measurements.
8. Move the manuscript into the KNU template and prepare the blinded version.
