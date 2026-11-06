# BRIDGING ACATIME AND ITC 2019: CERTIFIED MULTI-INSTANCE RESULTS FOR A GENERAL TIMETABLING GA

**Daniil Miroshnykov**
PhD student, Faculty of Computer Science and Cybernetics
Taras Shevchenko National University of Kyiv
e-mail: daniilmiroshnykov@knu.ua

**Introduction.** ITC 2019 provides real-world university timetabling instances and an official cost function, but general timetabling systems are rarely evaluated on it. We adapted a curriculum-based timetabling system AcaTime to work on ITC 2019 problem, and report results for four its datasets with two GA-success cases, `tg-fal17` and `tg-spr18`, and two additional solutions, `lums-fal17` and `lums-spr18`.

**Bridge.** Candidate time patterns are encoded as slot domains while classes become GroupSubjects and meetings become one-lesson series. An independent scorer implements the official cost function and emits original ITC XML. Search-side hard checks are present and rooms are assigned in a post-pass. Of the 30 ITC 2019 instances, only six are student-free and directly comparable with the current Acatime student group + subject based method. We succesfully computed four of them, and the other 24 student-based instances require student sectioning, and therefore are outside this short paper.

**Results.** On `tg-fal17` (711 classes), the local search initial solution reached 7,800. Room-aware fitness and the ITC adapter produced 7,042 best in 300s (median 7,325), 6,919/6,930 independent in 600s and 6,889 chained (600 + 300 s). The references are 4,215 optimum, 5,817/6,644 UniTime and 6,774/7,358/8,044 finalists; 6,889 is 1.7% above the best non-optimal finalist and better than the 7,358 and 8,044 finalists. On `tg-spr18` (676 classes, hard SameRoom and Precedence), initial solution was 23,148 and the GA + final room optimisation reached 22,180 at 600s. The references are 12,704 optimum, 16,140/20,418 UniTime and 12,704–31,900 finalists. Our 22,180 is 1.75x the optimum, 1.37x UniTime’s best and 1.09x its average.

**Table 1.** Certified student-free ITC 2019 results (official scorer; lower is better).

| Instance | Certified | Budget | Status |
|---|---:|---|---|
| `tg-fal17` | 6,889 chained; 6,919/6,930 independent | 600+300 / 600 s | GA success |
| `tg-spr18` | 22,180 | 600 s + roomopt | GA success |
| `lums-fal17` | 1,602 | local search seed | no GA improvement |
| `lums-spr18` | 826 | local search seed | no GA improvement |

**What made it work.** The original AcaTime GA `GroupAndFilterSeries` marks every one-meeting series as `IsLowDaysDanger`, and all its operators filter such series. The opt-in adapter bypasses both filters and adds class-pattern mutation, double mutation and eviction-chain education with bounded backtracking. Room-aware fitness adds room feasibility and cost and the headline uses a per-meeting restriction relaxation and a final one-room-per-class check. The stricter exact one-room-per-class constraint varient is has lower result (7,053/7,220 at 600 s).

**Additional datasets and scope.** `lums-fal17` and `lums-spr18` reach initial results of 1,602 and 826. They are feasibility/repair results and not a GA improvements as the GA produced no positive moves on those instances. `iku-fal17` and `iku-spr18` remains for a further study due to joint room feasibility, and student-bearing instances are left to the full study.

**Conclusion.** The bridge works end-to-end to proof AcaTime GA algorithm at ITC task datasets: the transformation preserves semantics, the scorer certifies its results, and two GA-success cases show that a general GA made for our case study can be effective after domain and room-aware adaptation. The claims are bounded: 6,889 is chained, 22,180 is 1.09x UniTime’s average, and the `lums` results are initial result. The further reseach will go to improve the results of GA application on ITC for competitive results with other methods.

**References**

Mikkelsen, R. Ø., & Holm, D. S. (2022). A parallelized matheuristic for the International Timetabling Competition 2019. *Journal of Scheduling, 25*(4), 429–452. https://doi.org/10.1007/s10951-022-00728-8

Müller, T. (2020). ITC 2019: Preliminary results using the UniTime solver. *Proceedings of PATAT 2020*, 1–5.

Müller, T., Rudová, H., & Müllerová, Z. (2025). Real-world university course timetabling at the International Timetabling Competition 2019. *Journal of Scheduling, 28*(2), 247–267. https://doi.org/10.1007/s10951-023-00801-w

Lewis, R. (2008). A survey of metaheuristic-based techniques for university timetabling problems. *OR Spectrum, 30*(1), 167–190. https://doi.org/10.1007/s00291-007-0097-0
