# BRIDGING ACATIME AND ITC 2019: CERTIFIED MULTI-INSTANCE RESULTS FOR A GENERAL TIMETABLING GA

**Daniil Miroshnykov**
PhD student, Faculty of Computer Science and Cybernetics
Taras Shevchenko National University of Kyiv
e-mail: daniilmiroshnykov@knu.ua

**Introduction.** ITC 2019 (Müller et al., 2025) provides real-world university timetabling instances and an official cost function, but general timetabling systems are rarely evaluated on it. We adapted a curriculum-based timetabling system AcaTime to work on ITC 2019 problem, and report results for four its datasets with two GA-success cases, `tg-fal17` and `tg-spr18`, and two additional solutions, `lums-fal17` and `lums-spr18`.

**Why ITC 2019 and which data.** ITC 2019 is, so far, the last International Timetabling Competition devoted to university course timetabling; later timetabling competitions moved to sports (ITC 2021) and healthcare (IHTC 2024), so its 30 instances remain the reference benchmark for this problem (Müller et al., 2025; PATAT, n.d.). We use the competition-reduced DTU versions of the instances (Holm, 2022), not the raw competition XML: the reduction removes redundant variables without changing the official objective, and it is the version used in the published ITC 2019 comparisons.

**Bridge.** Candidate time patterns are encoded as slot domains while classes become GroupSubjects and meetings become one-lesson series. An independent scorer implements the official cost function and emits original ITC XML. Search-side hard checks are present and rooms are assigned in a post-pass. Of the 30 ITC 2019 instances, only six are student-free and directly comparable with the current Acatime student group + subject based method; we succesfully computed four, and the other 24 student-based instances require student sectioning and are outside this short paper.

**Why AcaTime GA, not UniTime.** AcaTime exists to timetable our faculty, not to win a competition. Its hard and soft rules are per-season user scripts; the Default constructive search produces a feasible start, but the GA is the production post-optimizer that improves it against those same scripts. In production the GA gets 60 s; main ITC runs use 600 s (900 s chained), while published UniTime uses 2 h. The GA is rule-agnostic: cheap delta evaluation lets it optimize arbitrary script rules, not a fixed objective. UniTime is mature and is the system behind the ITC 2019 instances and validator, but its solver rules are Java classes, not user scripts; adapting it would mean re-encoding our curriculum model and writing Java extensions. We test our AcaTime GA on ITC 2019 as a neutral external check. The point is not that AcaTime beats UniTime on score: it is that AcaTime is within the finalist range at a much shorter budget while matching the rules we actually use. For our university, that is the better institutional fit, and migration to a general system is hard to justify.

**Results.** On `tg-fal17` (711 classes), the local search initial solution reached 7,800. Room-aware fitness and the ITC adapter produced 7,042 best in 300s (median 7,325), 6,919/6,930 independent in 600s and 6,889 chained (600 + 300 s). Reference points: 4,215 optimum, 5,817/6,644 UniTime (Müller, 2020) and 6,774/7,358/8,044 finalists (Mikkelsen & Holm, 2022); 6,889 is 1.7% above the best non-optimal finalist and better than 7,358/8,044. On `tg-spr18` (676 classes, hard SameRoom and Precedence), initial solution was 23,148 and the GA + final room optimisation reached 22,180 at 600s. Reference points: 12,704 optimum, 16,140/20,418 UniTime (Müller, 2020) and 12,704–31,900 finalists (Mikkelsen & Holm, 2022). Our 22,180 is 1.75x the optimum, 1.37x UniTime’s best and 1.09x its average.

**Table 1.** Certified student-free ITC 2019 results on the competition-reduced DTU instances (official scorer; lower is better).

| Instance | Certified | Budget | Status |
|---|---:|---|---|
| `tg-fal17` | 6,889 chained; 6,919/6,930 independent | 600+300 / 600 s | GA success |
| `tg-spr18` | 22,180 | 600 s + roomopt | GA success |
| `lums-fal17` | 1,602 | local search seed | no GA improvement |
| `lums-spr18` | 826 | local search seed | no GA improvement |

**What made it work.** The original AcaTime GA `GroupAndFilterSeries` marks every one-meeting series as `IsLowDaysDanger`, and its operators filter such series. The opt-in adapter bypasses both filters and adds class-pattern mutation, double mutation and eviction-chain education with bounded backtracking. Room-aware fitness adds room feasibility and cost; the headline uses per-meeting room relaxation and a final one-room-per-class check. The stricter exact variant is weaker (7,053/7,220 at 600 s).

**Additional datasets and scope.** `lums-fal17` and `lums-spr18` reach 1,602 and 826 as feasibility/repair seeds, not GA improvements; the GA produced no positive moves. `iku-fal17`/`iku-spr18` remain for further study; student-bearing instances are out of scope. Data/code: doi.org/10.5281/zenodo.24083720.

**Conclusion.** The bridge works end-to-end to proof AcaTime GA algorithm at ITC task datasets: the transformation preserves semantics, the scorer certifies its results, and two GA-success cases show that a general GA made for our case study can be effective after domain and room-aware adaptation. The claims are bounded: 6,889 is chained, 22,180 is 1.09x UniTime’s average, and the `lums` results are initial result. Further research will improve the GA on ITC.

**References**

Holm, D. S. (2022). *ITC 2019 competition reduced datasets* [Data set]. Technical University of Denmark. https://doi.org/10.11583/DTU.20014127

Mikkelsen, R. Ø., & Holm, D. S. (2022). A parallelized matheuristic for the International Timetabling Competition 2019. *Journal of Scheduling, 25*(4), 429–452. https://doi.org/10.1007/s10951-022-00728-8

Müller, T. (2020). ITC 2019: Preliminary results using the UniTime solver. *Proceedings of PATAT 2020*, 1–5.

Müller, T., Rudová, H., & Müllerová, Z. (2025). Real-world university course timetabling at the International Timetabling Competition 2019. *Journal of Scheduling, 28*(2), 247–267. https://doi.org/10.1007/s10951-023-00801-w

PATAT. (n.d.). *International Timetabling Competition*. https://patatconference.org/communityService.html
