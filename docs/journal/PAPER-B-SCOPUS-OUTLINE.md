# Paper B — Scopus outline

Status: **planning only** — working draft exists
Baseline target: *Journal of Universal Computer Science* (J.UCS); alternative Scopus venues to be decided

> **Update (2026-11-06):** new certified results supersede the single-instance plan: `tg-fal17` 6,889 chained (6,919/6,930 independent 600 s), `tg-spr18` 22,180, `lums-fal17` 1,602, `lums-spr18` 826; `iku-fal17` blocked. Reconcile the outline with `itc2019-benchmark/HANDOFF-RESULTS-2026-11-06.md` before expanding.
Working title: **Bridging AcaTime and ITC 2019: A Certified Benchmark Pipeline and Domain-Adaptive Genetic Algorithm**

Alternative titles:

- *Domain Adaptation of a General Timetabling GA to ITC 2019: Transformation, Certified Evaluation, and Lessons*
- *From Campus to Benchmark: Certified Evaluation of a General Timetabling GA on ITC 2019*

## 1. Thesis

A semantics-preserving benchmark bridge can certify a general solver’s behaviour on ITC 2019. The constructive wall and the GA’s structural blindness reveal where a general design generalises and where domain-specific operators are still required. The contribution is the bridge, the certified comparison, and the domain-adaptation lessons — not a claim of benchmark superiority.

## 2. Target requirements

### J.UCS baseline

- 20–25 pages maximum.
- Extended conference paper: about **50% new material**, clearly different title.
- Self-contained; not merely an extended abstract.
- Review/publication: roughly 6–12 months.
- CC BY 4.0; AI-use disclosure required.
- The supervisor’s architecture paper (J.UCS template) is a companion; cite it and keep the architecture/algorithm boundary clear.

### Alternative venues

- Journal of Scheduling;
- OR Spectrum;
- another Scopus-indexed scheduling/optimisation or applied AI journal;
- a dedicated timetabling/benchmarking venue.

The final venue determines the exact length and reference style. The outline assumes J.UCS.

## 3. Contributions

1. A **semantics-preserving transformation** of the reduced ITC 2019 instance into AcaTime’s model.
2. An **independent scorer** implementing the official ITC 2019 cost function and emitting canonical XML.
3. An empirical characterisation of the **constructive DFS wall** and its structural cause.
4. A **feasibility-first pipeline** (min-conflicts + targeted LNS) that reaches a certified 7,800.
5. A **domain-adapter study**: why the original GA operators fail on the benchmark, and how class-pattern/eviction-chain operators fix them.
6. A **certified comparison** with published solvers and an honest account of the remaining gap.

## 4. Structure and page budget

Target: **23–24 pages** including references.

### 1. Introduction — 1.5–2 pages

- ITC 2019: real-world instances, official cost function, benchmark role.
- Gap: general timetabling systems are rarely evaluated on ITC; production systems and benchmark solvers optimise different models.
- AcaTime as a case study.
- Contributions and paper organisation.
- Statement of scope: one reduced instance, certified costs, honest comparison.

### 2. Related work — 2 pages

- University course timetabling: formulations and NP-hardness.
- Metaheuristics and GAs/memetic algorithms for timetabling.
- ITC 2019 and published solvers (MIP/matheuristic, UniTime, MaxSAT, SA).
- Benchmark transformation and evaluation methodology.
- Positioning: not a new competition solver; a certified bridge and domain-adaptation study.

### 3. AcaTime and ITC 2019 — 2.5 pages

- AcaTime model: season, weekly series, slots, user-defined scripts.
- ITC 2019 model: classes, candidate times, rooms, distribution constraints, weights.
- tg-fal17 characteristics: 711 classes, 829 meetings, 23 rooms, 14 weeks, 12,873 patterns; no students.
- Mapping decisions: candidate patterns → slots; classes → GroupSubjects; synthetic teachers/groups/room types; generated validators and estimator.
- Conservative search-side checks and documented deviations.
- Room-blind time search and post-pass room assignment.
- Why the mapping is semantics-preserving at the solution level.

### 4. Transformation and independent scorer — 2.5 pages

- Formal mapping and invariants.
- Validator generation; partner tables; cluster groups.
- Estimator: official-cost proxy; exclusions and conservative checks.
- Independent scorer: official PATAT-2018 formulas; validation; canonical XML.
- Why the scorer is the referee, not the solver.
- Mapping back: every AcaTime solution → valid ITC solution.
- Sources of mismatch and why they are conservative.

### 5. The constructive wall — 2 pages

- Default DFS with forward checking.
- Nested BFS cuts: 40, 100, 200, 400, 500 classes.
- Official costs: 0, 200, 710, 5,564, 6,124 (499/500 at 500).
- Failure at 550+.
- Hard-pair growth: ~6k at 400 → ~50k at 550.
- Giant SameAttendees/NotOverlap cliques.
- Mitigations tested: cluster groups, propagation, quantifier forms, slot priority; all leave the wall intact.
- Conclusion: structural, not tuning; constructive DFS is the wrong paradigm at this density.

### 6. Feasibility-first pipeline — 2.5 pages

- Min-conflicts time search; exact hard constraints; blocking-penalty tie-break.
- Room min-conflicts; capacity, unavailability, double-booking, penalties.
- Single-class cost optimiser.
- Targeted LNS: pick class with positive cost → cheaper candidate → evict exact blockers → pin target → reinsert evicted.
- Hard feasibility maintained at every accepted state.
- Pipeline results: 22,267 → 11,450 → 9,041 → 7,938 → 7,800.
- Cost decomposition: time, room, distribution.
- Why the result is mid-field among finalists but above UniTime.

### 7. Domain-adaptive GA — 3 pages

- AcaTime GA core: constructive seeding, mutation/swap/chain/destroy-repair, islands/HGT, acceptance.
- Why it initially failed on ITC:
  - `GroupAndFilterSeries` marks every one-meeting series `IsLowDaysDanger`;
  - legacy operators filter such series → every class invisible;
  - mutation scan prefers fewest-domain series → unmovable classes.
- ITC mode: bypass filters; scan movable pool.
- Operators: op9 class-pattern mutation; op10 double mutation; op11 eviction-chain education with bounded backtracking.
- Opt-in design: `ExtraItcOperators=0` reproduces the original nine-operator cycle.
- Results: 22,267 → 10,200 (180 s); 11,450 → 9,424 (300 s); from 7,800, proxy improves in 3/3 runs, raw output room-infeasible, GA + room-aware repair reaches 7,310 (best of 312 restarts; median 7,925).
- Negative results: legacy in-place operators prevent accumulation; portfolio mixing fails; proxy/official mismatch due to rooms; the 7,310 tail is rare (31.4% of repair restarts beat 7,800), so room-aware fitness is still needed.
- Architectural lesson: domain adaptation is not cosmetic.

### 8. Results and comparison — 3 pages

- Table: pipeline and GA results.
- Comparison: 4,215 optimum; 5,817 UniTime 2-h average; 6,774 / 7,358 / 8,044 finalists; 7,800 pipeline; 7,310 GA + room-aware repair (best of 312); 9,424 early GA.
- Budgets and hardware.
- Statistical protocol: multiple seeds/runs; mean/best; confidence intervals.
- Ablations: op9/op10/op11, backtracking, room-aware fitness, pattern crossover.
- Sensitivity: budget vs proxy vs official cost.
- What the results say about GA post-optimisation.

### 9. Discussion and threats to validity — 1.5 pages

- Single reduced instance; second instance needed for generality.
- Conservative search-side checks.
- Room-blind objective and proxy/official mismatch.
- Budgets differ from competition runs.
- Stochasticity and reproducibility.
- What generalises: transformation, scorer, wall diagnosis, adapter pattern.
- What does not: absolute competitiveness, direct cost comparison across budgets.
- Practical implications for general timetabling systems.

### 10. Conclusion — 0.75 page

- The bridge is sound end-to-end.
- The constructive wall is structural.
- LNS reaches 7,800.
- The GA works as a post-optimiser after a domain adapter but does not close the gap.
- Future work: room-aware fitness, pattern crossover, second instance, multi-instance benchmark.

### References — 2 pages

- 60–80 sources.
- Core: ITC 2019 journal paper; winning matheuristic; UniTime; timetabling surveys; metaheuristics; benchmark methodology.
- At least 30% recent Scopus/WoS sources.

## 5. Figures and tables

| Item | Content |
|---|---|
| Fig. 1 | ITC → AcaTime transformation pipeline |
| Fig. 2 | Constructive wall vs hard-pair count |
| Fig. 3 | Cost waterfall 22,267 → 7,800 |
| Fig. 4 | Domain adapter / operator cycle |
| Fig. 5 | Budget vs proxy vs official cost |
| Table 1 | Instance characteristics |
| Table 2 | Transformation mapping and deviations |
| Table 3 | Pipeline results |
| Table 4 | GA results and ablations |
| Table 5 | Comparison with published solvers |

Figures will be drawn later; the outline records only what each must show.

## 6. Required new work before submission

- **Second ITC instance:** `tg-spr18` or another student-free instance. If impossible, frame the paper explicitly as a single-instance case study and adjust the claims.
- Multiple seeds/runs per configuration; mean/best and confidence intervals.
- Ablations: op9 vs op10 vs op11; backtracking; room-aware fitness; pattern crossover.
- Statistical analysis and effect sizes.
- Clear hardware/budget statement.
- Reproducibility package: converter, scorer, runner, solutions, canonical XML.
- Updated comparison table with verified published values.
- A clear “what is new relative to the ITC conference paper” section in the cover letter.

## 7. Overlap with other outputs

- **ITC conference draft:** preliminary version; cite it; disclose in the cover letter; the journal article must add substantial new material (second instance, ablations, statistical analysis, full methodology).
- **Paper A (KNU):** cite for the AcaTime GA design and production results; do not repeat the full production case study.
- **TAAPSD paper:** cite only if relevant; it is the applied AcaTime GA paper, not the benchmark paper.
- **Supervisor’s architecture paper:** cite; do not duplicate architecture.
- **Titles must clearly differ** from both conference papers.
- **No text recycling:** paraphrase; new figures.

## 8. J.UCS submission checklist

- [ ] 20–25 pages.
- [ ] Clearly different title from the ITC conference paper.
- [ ] About 50% new material; list the new contributions in the cover letter.
- [ ] Self-contained.
- [ ] 60–80 references; 30%+ recent Scopus/WoS.
- [ ] AI-use disclosure (tool, version, purpose).
- [ ] CRediT contribution statement.
- [ ] Data/code availability statement.
- [ ] Figures at required resolution.
- [ ] Cover letter discloses the conference paper and explains the extension.
- [ ] Confirm no concurrent journal submission.

## 9. Open questions

1. Final target journal: J.UCS, Journal of Scheduling, OR Spectrum, or another?
2. Can we add `tg-spr18` before submission? If not, is a single-instance case study acceptable?
3. Which ablations are mandatory vs optional?
4. How much of the ITC methodology should be repeated in the journal vs cited to the conference paper?
5. Authorship and CRediT roles.
6. Final title.
