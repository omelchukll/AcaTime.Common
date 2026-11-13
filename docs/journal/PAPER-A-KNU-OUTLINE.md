# Paper A — KNU Visnyk outline

Status: **working draft v0.2** — draft exists, evidence snapshot updated 2026-11-13
Target: *Bulletin of Taras Shevchenko National University of Kyiv. Physics and Mathematics*
Working title: **The AcaTime Genetic Algorithm: Design, Engineering, and Faculty-Scale Evaluation**

Alternative titles:

- *Engineering a Faculty-Scale Hybrid Genetic Algorithm for University Course Timetabling: The AcaTime Experience*
- *A Faculty-Scale Hybrid Genetic Algorithm for University Course Timetabling*

## 1. Thesis

A general timetabling GA becomes deployment-ready when its search operators are co-designed with exact incremental evaluation and disciplined state management. The AcaTime case study shows how large the practical gains can be within a 60 s budget, and where the approach remains institution-specific.

## 2. Target requirements

- Category A, Scopus-indexed (Q4; verify current metrics).
- Specialties: 121 Software Engineering, 122 Computer Science, 123 Computer Engineering, 124 System Analysis.
- Main text: **3,000–8,000 words**; target **6,500–7,000** (max 8,000).
- Abstract: **1,800–2,500 characters** with spaces; structured as Background / Methods / Results / Conclusions.
- IMRAD structure: Introduction, Methods, Results, Discussion and Conclusions.
- APA 7 references; at least **30%** from Scopus/WoS journals; self-citation **≤15%**.
- Languages: English or Ukrainian.
- Double-blind review; submit two versions (with and without author metadata).
- Figures and tables placed in the text, numbered, with captions.
- Include UDC index, DOI (assigned by journal), ORCID, CRediT contribution statement, acknowledgments/funding, received/revised/accepted dates.
- For an English article, provide the Ukrainian title/abstract/keywords at the end as required.

## 3. Contributions

1. Requirements-driven design of a hybrid GA for curriculum-based university timetabling.
2. Exact cheap delta evaluation for user-defined rule scripts, with runtime verification.
3. State-management engineering (copy-on-write domains, clone consistency, frozen best snapshot) that makes a 60 s budget practical.
4. Faculty-scale case study on a real faculty dataset.
5. Engineering lessons on what made the GA usable and what did not.

ITC 2019 is **not** a main contribution here; it appears only as a short external-validation paragraph.

## 4. Structure and word budget

### Abstract — 1,800–2,500 characters

Structured:

- **Background:** UCTP; practical systems must fit short planning budgets; gap between research GAs and operational use.
- **Methods:** AcaTime task; GA design; exact delta evaluation; engineering; faculty dataset.
- **Results:** 830 groups / 7,485 slots; 17 validation runs; 22–81% over Default (median 43.3%, mean 47.5%); all 17 improved; engineering speedups. Brief ITC validation: 6,889 on `tg-fal17`, 22,180 on `tg-spr18`.
- **Conclusions:** what made the GA deployment-ready; limits; brief ITC validation.

### Keywords — 4–8

Examples: university course timetabling; genetic algorithm; memetic algorithm; incremental evaluation; faculty-scale scheduling; AcaTime.

### 1. Introduction — 1,200–1,400 words

- UCTP definition and NP-hardness.
- Practical requirements: short budgets, institution-specific rules, evolving curricula.
- Gap: research GAs vs operational timetabling systems; lack of engineering evidence.
- Design rationale: forward-looking comparison with UniTime — data fit, rule-change latency, manual workflow, ownership, risk; performance only as scientific credibility; no historical or sunk-cost claims.
- AcaTime context and the Default constructive algorithm.
- Contributions and paper organisation.
- Brief mention of ITC 2019 validation (one sentence; details in Paper B).

### 2. Related work — 1,100–1,300 words

- UCTP models and surveys; curriculum-based course timetabling.
- ITC 2019 and benchmark limitations.
- Metaheuristics and genetic/memetic algorithms for timetabling.
- Operational systems and rule extensibility: UniTime, system-level engineering.
- Incremental evaluation (delta evaluation, constraint-based local search), LNS/ruin-recreate, state management.
- Research gap: faculty-scale evidence, exact script-rule evaluation, build-versus-adopt/ownership.

### 3. Methods — 2,300–2,600 words

#### 3.1 Problem setting and AcaTime requirements — 700–850 words

- Formal model: sets of events/series, times, rooms, teachers, groups; hard/soft constraints.
- Curriculum-based timetabling (CB-CTT) and the Ukrainian institutional context.
- Weekly series representation; user-defined rule scripts.
- Deployment requirements: 60 s budget, determinism/robustness, ability to change rules without code changes.
- Design implications for the GA.

#### 3.2 AcaTime GA design — 900–1,100 words

- Genome: assignment of series to (day, slot) domains.
- Initialisation: population seeded from several Default runs.
- Operators:
  - short- and long-series mutation;
  - group and teacher swaps;
  - ejection-chain relocation;
  - destroy-repair;
  - hotspot-targeted moves.
- Selection/acceptance; frozen best snapshot; population trimming.
- Island model and horizontal gene transfer; diversity.
- Time-bound loop and parameterisation.
- Pseudocode (Algorithm 1).

#### 3.3 Engineering for deployment — 650–800 words

- Bottleneck: script evaluation in the inner loop.
- Cheap delta evaluation: cell-level decomposition; affected-term recomputation; runtime verification; exactness.
- Copy-on-write domain state and clone elision.
- Clone-drift bug and fix; cached-delta consistency.
- Parallel lineages.
- Complexity analysis of a move evaluation.
- What did not work: in-place legacy operators, naive portfolio mixing, destroy-repair state management.

#### 3.4 Experimental setup — 350–450 words

- Dataset: 830 groups, 7,485 slots; faculty/season.
- Hardware and runtime environment.
- Budgets and seeds.
- Baseline: Default algorithm; best of N seeds.
- Metrics: score improvement, runtime, iterations/moves, success rate.
- Repetitions and statistical tests.
- Reproducibility package.

### 4. Results — 1,000–1,200 words

#### 4.1 Faculty-scale performance

- 183 tuning runs; 17 validation runs.
- Improvement range 22.41–80.79%; median 43.30%; mean 47.51%; all 17 improved.
- Default score range 89,540–162,730; GA score range 154,540–231,630.
- 60 s budget; reported wall-clock 70–80 s per validation run.
- Per-run table (main text or appendix); evidence package DOI `10.5281/zenodo.24199144`.

#### 4.2 Engineering ablations

- Cheap evaluation: 6.5×–16.3× exact move-evaluation speedup.
- COW cloning: 52 s → 13.6 s; iterations 198 → 894.
- Clone-drift fix: 894 → 1,361 iterations.
- Parallel lineages: +17% mean delta.
- HGT/islands: measured effect; be explicit about which configurations.
- Operator portfolio: what helped, what did not.
- Table of ablations with fixed protocol (to be run for the journal).

#### 4.3 Runtime and search behaviour

- Iterations/moves per 60 s.
- Time breakdown: evaluation, cloning, validation, repair.
- Convergence/anytime behaviour.
- Sensitivity to budget and seed quality.

### 5. Discussion and Conclusions — 800–1,000 words

- **Design lessons:** exactness + state discipline + time-bound search.
- **Engineering lessons:** what generalized, what was problem-specific.
- **Practical impact:** deployment readiness, configurability, no degradation of Default.
- **ITC 2019 external validation (brief):** two GA-success instances; `tg-fal17` certified 6,889 best chained (6,919/6,930 independent 600 s), `tg-spr18` 22,180; transformation + independent scorer; series operators blind to one-meeting series; adapter fixes it; both remain above optima and behind strongest specialised solvers; full four-instance study in Paper B.
- **Limitations:** one institution; stochastic runs; script-defined objective; two GA-success ITC instances in Paper A (full four-instance study in Paper B); engineering ablations remain development measurements.
- **Future work:** multi-institution evaluation, room-aware fitness, pattern-level recombination.
- **Conclusions:** answer the thesis directly.

## 5. Figures and tables

| Item | Content |
|---|---|
| Fig. 1 | AcaTime GA architecture and data flow |
| Fig. 2 | Operator neighbourhood / chain relocation |
| Fig. 3 | Convergence or iterations/runtime plot |
| Table 1 | Requirements and trade-offs: AcaTime + GA vs UniTime |
| Table 2 | Faculty-scale validation summary |
| Table 3 | Engineering ablations |
| Table 4 | Per-rule delta evaluation |

Figures will be drawn later; the outline records only what each must show.

## 6. What to cite, not reproduce

- AcaTime architecture — cite the supervisor’s J.UCS article; do not duplicate its architecture description.
- Full ITC transformation/scorer — cite the ITC paper (Paper B); include only a short validation paragraph.
- Thesis chapters — use as source material, not as text to copy.
- Conference papers — cite TAAPSD as a preliminary version; disclose in the cover letter.

## 7. What not to include

- Full ITC benchmark methodology and comparison table.
- Detailed architecture diagrams and service descriptions.
- Exhaustive implementation war stories.
- Every negative experiment; select those that support the thesis.
- Unverified development numbers presented as a formal ablation.

## 8. Required new work before submission

- The 17-run faculty-scale validation set is frozen and must not be replaced by new headline claims; new runs are for ablations only.
- Clean experimental protocol and fixed hardware for the engineering ablations.
- 10–15 runs per ablation configuration.
- Statistical tests and effect sizes.
- A second faculty/season if possible.
- Reproducibility package (validation evidence DOI is already available).
- 40–60 references, at least 30% Scopus/WoS.
- Ukrainian title/abstract/keywords if submitting in English.

## 9. Submission checklist

- [ ] Main text 6,500–7,000 words (max 8,000).
- [ ] Abstract 1,800–2,500 characters, structured.
- [ ] 4–8 keywords.
- [ ] IMRAD sections.
- [ ] APA 7 references, 30% Scopus/WoS, self-citation ≤15%.
- [ ] UDC index, AMS 2020 classification.
- [ ] ORCID and corporate e-mail.
- [ ] CRediT contribution statement.
- [ ] Acknowledgments/funding statement.
- [ ] Figures/tables in text with captions.
- [ ] Two versions: with metadata and anonymised for review.
- [ ] Cover letter discloses TAAPSD paper and explains the expansion.
- [ ] AI-use disclosure if applicable.

## 10. Open questions

1. English or Ukrainian?
2. Sole author or with supervisor/co-authors?
3. Which faculty/season datasets beyond the current 830-group dataset?
4. How much ITC validation to include without duplicating Paper B?
5. Which engineering ablations are mandatory vs optional?
6. Final title.
