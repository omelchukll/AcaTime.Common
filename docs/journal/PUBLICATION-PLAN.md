# Publication plan — AcaTime GA

Status: **planning only** (working drafts exist)
Date: 2026-10-30; updated 2026-11-13

> **Update (2026-11-06):** the new ITC handoff (`itc2019-benchmark/HANDOFF-RESULTS-2026-11-06.md`) supersedes some numbers below. Current certified student-free results: `tg-fal17` 6,889 chained (6,919/6,930 independent 600 s), `tg-spr18` 22,180, `lums-fal17` 1,602, `lums-spr18` 826. `iku-fal17` remains blocked. Reconcile this plan before reusing the older 7,310/7,800 figures.
>
> **Update (2026-11-13):** Paper A faculty-scale evidence is frozen at 17 validation runs: 22.41–80.79%, median 43.30%, mean 47.51%, all 17 improved; DOI `10.5281/zenodo.24199144`. The removed representative `199,180 → 256,450 (+28.7%)` and `186,550 → 247,750 (+33%)` runs are not part of that evidence and must not be used. Paper A uses the two GA-success ITC cases (`tg-fal17` 6,889; `tg-spr18` 22,180); Paper B owns the full four-instance study.

This folder records the publication strategy for the AcaTime Genetic Algorithm work. It is intentionally written before the first drafts so that scope, contributions, evidence and overlap are decided first.

## 1. Goal

Turn the AcaTime GA work into a coherent publication portfolio:

- a **Category A / Scopus Q4** applied paper in the KNU Visnyk;
- a **stronger Scopus** paper on the ITC 2019 adaptation and benchmarking;
- reuse the existing TAAPSD and ITC conference drafts as seeds, not as final text.

The two journal papers must be **complementary**, not a short and a long version of the same article.

### Assumptions

- A Category A / local Scopus publication is useful or required for the PhD; if it is not required, Paper A can be skipped in favour of Paper B.
- Paper B is intended for a stronger Scopus journal than the KNU Visnyk.
- The supervisor’s architecture paper is a separate companion; it is not to be duplicated.
- The TAAPSD and ITC conference drafts are preliminary versions, not final text.
- The first priority is Paper A; Paper B follows after the experimental gaps are closed.

## 2. Target venues

### Paper A — KNU Visnyk

*Bulletin of Taras Shevchenko National University of Kyiv. Physics and Mathematics*

- Category A Ukrainian professional publication.
- Scopus-indexed (2019–2026); current Ukrainian listings show SJR ~0.3 and Q4 — verify before submission.
- Specialties: 121 Software Engineering, 122 Computer Science, 123 Computer Engineering, 124 System Analysis.
- Languages: Ukrainian, English.
- Frequency: 2 issues per year.
- Original research article: **3,000–8,000 words** main text.
- Abstract: **1,800–2,500 characters** with spaces.
- IMRAD structure: Introduction, Methods, Results, Discussion and Conclusions.
- APA 7 references; at least **30%** of references from Scopus/WoS journals; self-citation **≤15%**.
- Double-blind review; submit two versions (with and without author metadata).
- Conference proceedings are allowed if the journal article is **significantly expanded** and the conference paper is cited. Journal-to-journal duplication is not allowed in general; the policy has only a narrow translation exception.

Links:

- <https://sciencejournals.knu.ua/visnyk-kyivskoho-natsionalnoho-universytetu-imeni-tarasa-shevchenka-fizyko-matematychni-nauky.html>
- <https://bphm.knu.ua/bphm/authors_guidelines>
- <https://bphm.knu.ua/bphm/plagiarism>

### Paper B — stronger Scopus journal

Baseline target: **Journal of Universal Computer Science (J.UCS)**.

- 20–25 pages maximum.
- Extended conference paper: about **50% new material**, clearly different title.
- Self-contained; not merely an extended abstract.
- Review/publication: roughly 6–12 months.
- CC BY 4.0; AI-use disclosure required.
- The supervisor’s architecture paper (J.UCS template) explicitly defers algorithmic details to a separate work — Paper B can be that companion, provided the boundary is clear and the paper is cited appropriately.

Alternative venues for Paper B (to decide later):

- Journal of Scheduling;
- OR Spectrum;
- another Scopus-indexed scheduling/optimisation or applied AI journal;
- a dedicated timetabling/benchmarking venue.

## 3. Decision

**Two complementary papers, split by contribution:**

| | Paper A — KNU Visnyk | Paper B — stronger Scopus |
|---|---|---|
| Core object | AcaTime GA for faculty-scale timetabling | ITC 2019 adaptation and benchmarking |
| Balance | ~80% AcaTime GA / ~20% ITC | ~80% ITC / ~20% AcaTime GA |
| Main evidence | faculty-scale case study, engineering measurements | certified ITC costs, transformation, comparison |
| Main contribution | design + engineering + deployment | benchmark bridge + domain adaptation + honest limits |
| Length | 6,500–7,000 words (max 8,000) | 20–25 pages (J.UCS) |
| Audience | applied CS / software engineering | timetabling / optimisation / benchmarking |
| Relationship | cites ITC paper as companion | cites Paper A for GA design |

This is **not**:

- a short KNU paper and a long J.UCS paper of the same study;
- a “everything” article plus a KNU duplicate;
- a KNU paper that contains the full ITC benchmark and a Scopus paper that repeats it.

### Fallback: one comprehensive Scopus article

If the KNU publication is not required, the alternative is **one** comprehensive 20–25-page Scopus article that combines the GA design, faculty-scale evaluation and ITC validation. In that case, skip Paper A; do not publish both a comprehensive article and a KNU paper with the same core. The comprehensive article would be an expanded version of Paper B with selected material from Paper A.

## 4. Paper A — summary

**Working title:** *The AcaTime Genetic Algorithm: Design, Engineering, and Faculty-Scale Evaluation*

Alternative: *Engineering a Faculty-Scale Hybrid Genetic Algorithm for University Course Timetabling: The AcaTime Experience*

**Thesis:** A general timetabling GA becomes deployment-ready when its search operators are co-designed with exact incremental evaluation and disciplined state management; the AcaTime case study shows how large the practical gains can be within a 60 s budget.

**Scope:**

- AcaTime task and institutional requirements;
- GA design: genome, constructive seeding, operator portfolio, islands/HGT, acceptance;
- engineering: cheap delta evaluation, COW state, clone consistency, parallel lineages;
- faculty-scale results: 830 groups, 7,485 slots, 17 validation runs, 22–81% (median 43.3%, mean 47.5%); engineering measurements;
- ablations/engineering measurements;
- ITC 2019 as a short external-validation paragraph only;
- lessons and limitations.

**What is deliberately excluded:** full ITC transformation, independent scorer, constructive-wall analysis, LNS pipeline, detailed benchmark comparison. Those belong to Paper B.

Detailed outline: [`PAPER-A-KNU-OUTLINE.md`](PAPER-A-KNU-OUTLINE.md)

Current status and claim ledger: [`PAPER-A-STATUS.md`](PAPER-A-STATUS.md)

## 5. Paper B — summary

> **Status (2026-11-13):** this section is still at the 2026-10-30 scope. Current certified results are four student-free instances: `tg-fal17` 6,889, `tg-spr18` 22,180, `lums-fal17` 1,602, `lums-spr18` 826. The old `7,310` / `9,424` single-instance framing must not be used as the Paper B headline. Rewrite this section around the current handoff before drafting.

**Working title:** *Bridging AcaTime and ITC 2019: A Certified Benchmark Pipeline and Domain-Adaptive Genetic Algorithm*

Alternative: *Domain Adaptation of a General Timetabling GA to ITC 2019: Transformation, Certified Evaluation, and Lessons*

**Thesis:** A semantics-preserving benchmark bridge can certify a general solver’s behaviour on ITC 2019; the constructive wall and the GA’s structural blindness reveal where a general design generalises and where domain-specific operators are still required.

**Scope:**

- ITC 2019 instance and AcaTime model;
- semantics-preserving transformation and independent scorer;
- constructive DFS wall and giant-clique diagnosis;
- feasibility-first min-conflicts + targeted LNS pipeline (7,800);
- domain-adapter GA: root causes, op9/op10/op11, eviction-chain education;
- recheck from the 7,800 seed: GA improves the proxy, raw output room-infeasible, GA + room-aware repair reaches 7,310 (best of 312 restarts);
- certified comparison: 4,215 optimum, 5,817 UniTime average, 6,774 / 7,358 / 8,044 finalists, 7,310 GA + repair, 9,424 early GA;
- negative results and threats to validity;
- ideally a second instance (`tg-spr18`) and additional ablations.

**What is deliberately excluded:** full deployment engineering detail and the complete AcaTime faculty-scale case study. Those belong to Paper A.

Detailed outline: [`PAPER-B-SCOPUS-OUTLINE.md`](PAPER-B-SCOPUS-OUTLINE.md)

## 6. Contribution matrix

Legend: **F** = full treatment; **S** = summary / cite; **B** = brief; **—** = not covered.

| Topic | TAAPSD paper | ITC draft | Paper A (KNU) | Paper B (Scopus) | Supervisor’s architecture paper |
|---|---|---|---|---|---|
| UCTP problem definition | B | B | F | F | B |
| AcaTime architecture | B | — | B | B | F |
| AcaTime GA design | F (short) | B | F | S / cite A | — |
| Deployment engineering | F (short) | — | F | S | — |
| Faculty-scale case study | F (short) | — | F | S | B |
| ITC transformation | B | F | — / B | F | B |
| Independent ITC scorer | B | F | — | F | — |
| Constructive wall | — | F | — | F | — |
| Feasibility-first LNS | — | F | — | F | — |
| Domain-adaptive GA | B | F | B | F | — |
| Certified comparison / negative results | B | F | — | F | — |
| Engineering/design lessons | F (short) | F | F | F | F (architecture lessons) |

## 7. Overlap and publication ethics

- **Paper A** is an expanded TAAPSD paper. Cite the TAAPSD paper in the introduction and disclose it in the KNU cover letter. KNU allows expanded conference papers if the journal version is significantly expanded.
- **Paper B** is an expanded ITC draft. Cite the ITC paper and disclose it. J.UCS requires ~50% new material and a clearly different title.
- **Paper A and Paper B must not duplicate each other.** Paper B cites Paper A for the GA design and faculty-scale results; Paper A cites Paper B only if it is accepted/published, otherwise “companion study under review.”
- **Supervisor’s architecture paper:** cite it; do not reuse its text/figures; keep the boundary “architecture vs algorithm.”
- **Titles must clearly differ** from both conference papers and from each other.
- **No text recycling:** paraphrase; do not copy the conference drafts verbatim. Reused figures need permission/credit.
- **AI disclosure:** J.UCS requires a statement naming the tool, version and purpose; AI cannot be an author. Check KNU policy and include a statement if applicable.
- **Authorship:** confirm co-authors and contributions before submission; prepare CRediT statements.
- **Self-citation:** keep below 15% (KNU requirement).
- **Reference base:** at least 30% Scopus/WoS sources for KNU; plan 40–60 references for Paper A and 60–80 for Paper B.

## 8. Evidence and experiments needed

### Paper A

Existing evidence:

- 830 groups, 7,485 slots;
- 183 benchmark runs for tuning;
- 17 validation runs, 22.41–80.79% over Default, median 43.30%, mean 47.51%, all 17 improved;
- validation evidence DOI `10.5281/zenodo.24199144` (summaries, configuration, sanitized logs, checksums);
- engineering measurements: cheap eval 6.5×–16.3×, COW clone 52 s → 13.6 s and 198 → 894 iterations, clone fix 894 → 1,361, parallel lineages +17%;
- brief ITC validation in Paper A: `tg-fal17` 6,889 best chained (6,919/6,930 independent 600 s), `tg-spr18` 22,180; full four-instance study in Paper B.

The old representative runs `199,180 → 256,450 (+28.7%)` and `186,550 → 247,750 (+33%)` are **not covered** by the 17-run validation evidence and are excluded.

Still needed for a journal article:

- a clean experimental protocol with fixed hardware for the **engineering ablations** (the 17-run faculty-scale validation set is frozen);
- 10–15 runs per ablation configuration;
- mean/median/best and confidence intervals for the ablations;
- ablations: cheap evaluation on/off, COW/clone, drift fix, parallel lineages, HGT/islands, operator portfolio;
- runtime breakdown;
- if possible, a second faculty/season to reduce single-institution bias;
- reproducibility package: aggregate faculty-scale validation evidence is available (DOI `10.5281/zenodo.24199144`); raw data is withheld; the public ITC artifact is `10.5281/zenodo.24083720`.

### Paper B

Existing evidence:

- tg-fal17: 711 classes, 829 meetings, 23 rooms, 14 weeks, 12,873 patterns;
- Default ladder: 0 / 200 / 710 / 5,564 / 6,124; wall at 550+;
- pipeline: 22,267 → 11,450 → 9,041 → 7,938 → 7,800;
- GA: op9 17,332; op11 13,184; op11 + backtracking 11,176; adapter 10,200; adapter from 11,450 → 9,424;
- GA from 7,800: three runs improve proxy; raw output room-infeasible; + room-aware repair → 7,310 (best of 312 restarts);
- comparison: 4,215 optimum; 5,817 UniTime average; 6,774 / 7,358 / 8,044 finalists.

Still needed:

- a second ITC instance (`tg-spr18` or another student-free instance), or an explicit case-study framing;
- multiple seeds/runs per configuration;
- ablations: op9 vs op10 vs op11, backtracking, room-aware fitness, pattern crossover;
- statistical analysis and effect sizes;
- clear budget/hardware statement;
- reproducibility package and canonical XML.

## 9. Figures and tables plan

### Paper A

- Fig. 1 — AcaTime GA architecture and data flow.
- Fig. 2 — operator neighbourhood / chain relocation.
- Fig. 3 — convergence or runtime/iterations plot.
- Table 1 — build-versus-adopt requirements.
- Table 2 — faculty-scale validation summary.
- Table 3 — engineering ablations.

### Paper B

- Fig. 1 — ITC → AcaTime transformation pipeline.
- Fig. 2 — constructive wall vs hard-pair count.
- Fig. 3 — cost waterfall 22,267 → 7,800.
- Fig. 4 — domain adapter / operator cycle.
- Table 1 — instance characteristics.
- Table 2 — pipeline results.
- Table 3 — GA results.
- Table 4 — comparison with published solvers.

Figures will be drawn later, using the same conventions as the thesis. The plan records only what each figure must show.

## 10. Timeline

| Phase | Work | Output |
|---|---|---|
| 0 | Confirm venues, authorship, scope; freeze this plan | this document |
| 1 | Define experimental protocol; collect missing faculty-scale/ITC runs | evidence tables |
| 2 | Draft Paper A; internal review; KNU formatting | Paper A draft |
| 3 | Submit Paper A to KNU Visnyk | submission |
| 4 | Run remaining ITC experiments; draft Paper B | Paper B draft |
| 5 | Submit Paper B to target Scopus journal | submission |
| 6 | Revisions and cross-citations | final papers |

Paper A should go first if a Category A publication is needed for the PhD. Paper B can be prepared in parallel but submitted after Paper A is accepted/published so the citation is stable.

## 11. Open decisions

1. Target Scopus journal for Paper B: J.UCS, Journal of Scheduling, OR Spectrum, or another.
2. Language of Paper A: English or Ukrainian.
3. Authorship: sole author or with supervisor/co-authors; CRediT roles.
4. ~~Whether Paper A includes a short ITC validation paragraph or only cites Paper B.~~ Resolved 2026-11-13: short two-instance paragraph in Paper A; full four-instance study in Paper B.
5. Whether to add `tg-spr18` before Paper B.
6. Which faculty datasets to include in Paper A.
7. Final titles.

## 12. Next actions

1. Approve the two-paper split and target venues.
2. Review the two detailed outlines.
3. Define the experimental protocol and missing runs.
4. Draft Paper A first.
5. Keep Paper B’s ITC material separate; do not let it leak into Paper A beyond the short validation paragraph.

## 13. Decision log

| Date | Decision |
|---|---|
| 2026-10-30 | Use two complementary papers: Paper A (KNU, faculty-scale GA) and Paper B (stronger Scopus, ITC benchmarking). |
| 2026-10-30 | Do not treat KNU Visnyk as “non-Scopus”; it is Scopus-indexed (Q4). |
| 2026-10-30 | Keep the full ITC comparison out of Paper A; only a short validation paragraph. |
| 2026-10-30 | Draft Paper A first; Paper B after the experimental gaps are closed. |
| 2026-10-30 | Paper A working draft v0.1 created (`PAPER-A-DRAFT.md`, ~4,400 words). |
| 2026-10-30 | Paper B working draft v0.1 created (`PAPER-B-DRAFT.md`, ~6,500 words, 17-page preview). |
| 2026-11-13 | Paper A updated to frozen 17-run faculty-scale evidence (22.41–80.79%, median 43.30%, mean 47.51%); removed representative runs. |
| 2026-11-13 | Paper A uses a short two-instance ITC paragraph (6,889; 22,180); Paper B owns the full four-instance study. |
| 2026-11-13 | Paper A Related Work drafted (timetabling, metaheuristics, systems, incremental evaluation); sections renumbered. |

## 14. Related files

- [`PAPER-A-KNU-OUTLINE.md`](PAPER-A-KNU-OUTLINE.md)
- [`PAPER-B-SCOPUS-OUTLINE.md`](PAPER-B-SCOPUS-OUTLINE.md)
- Conference drafts:
  - [`../taapsd17/paper.pdf`](../taapsd17/paper.pdf)
  - [`../itc-paper/paper.pdf`](../itc-paper/paper.pdf)
- Source notes:
  - [`../../itc2019-benchmark/RESULTS-AND-FINDINGS.md`](../../itc2019-benchmark/RESULTS-AND-FINDINGS.md)
  - [`../../ALGORITHM-NOTES.md`](../../ALGORITHM-NOTES.md)
