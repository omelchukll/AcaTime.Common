# ACATIME HYBRID GENETIC ALGORITHM FOR UNIVERSITY COURSE TIMETABLING

**Daniil Miroshnykov, PhD student**
Taras Shevchenko National University of Kyiv, Faculty of Computer Science and Cybernetics, Department of Theory and Technology of Programming
4d Akademika Hlushkova Ave., Kyiv 03022, Ukraine
E-mail: daniilmiroshnykov@knu.ua; tel. +380956234060

University course timetabling (UCTP) is a combinatorial problem in which practical solvers balance solution quality with a short timing budget. We present the AcaTime hybrid genetic algorithm (GA), a solver for the curriculum-based timetabling problem. The GA combines constructive seeding, series mutation, swaps, ejection-chain relocation, destroy-repair, islands, horizontal gene transfer and exact cheap delta evaluation. Copy-on-write state and clone elision keep the search within a 60 s budget. On faculty-scale data (830 student groups, 7,485 lesson slots), 17 validation runs improve the initial schedule by 22–81% (median 43.3%). A brief ITC 2019 validation shows that the design is verifiable on a generic problem, with results of 6,889 on tg-fal17 and 22,180 on tg-spr18. The paper discusses the engineering lessons and the boundaries of the GA solver.

**Introduction.** In UCTP, solvers assign classes to time slots and rooms under hard constraints while minimising soft constraint penalties when evaluating schedule quality. It is an NP-hard, institution-specific problem. Practical systems must produce acceptable schedules within reasonable time, and must rely on institutional rules that change between faculties and semesters [1, 2]. Metaheuristics are the dominant practical approach, but a solver tuned for one university is rarely validated outside its domain. This paper describes the AcaTime hybrid genetic algorithm (GA), a post-optimiser solver for case-study curriculum-based timetabling, the engineering that made it fast enough for practical deployment, and the measured gains on a faculty-scale dataset. External validation on ITC 2019 is also included to compare our case study GA with results of algorithms designed for the ITC problem.

**The AcaTime Genetic Algorithm.** AcaTime represents a semester season as weekly series of lessons and keeps both hard and soft constraints in user-defined scripts. The Default algorithm used in AcaTime is a depth-first search with forward checking to produce an initial solution. The GA is a post-optimiser [3]; it seeds a population from several Default algorithm runs and applies short- and long-series mutations, group and teacher swaps, ejection-chain relocation, destroy-repair and hotspot-targeted moves. An island model and horizontal gene transfer maintain diversity, while the best individual is frozen as a clone schedule so in-place operators cannot degrade it. The genome is an assignment of series to day-slot domains; the search is time-bound and uses a 60 s budget.

**Algorithm Optimization.** The main obstacle to making the GA efficient and fast was the cost of evaluating user scripts. Cheap delta evaluation decomposes script-defined rules into cell-level contributions and recomputes only affected terms while runtime verification keeps the result exact. On the current season, this makes each move evaluation 6.5–16.3 times faster. Copy-on-write schedule state and clone elision reduced cloning cost from 52 s to 13.6 s and raised the iteration count from 198 to 894 in the same budget, while a clone-drift fix raised it further to 1,361. Parallel lineages add 17% to the mean delta. All these changes let a 60 s run evaluate thousands of moves instead of tens, without changing the core of the algorithm.

**Measured Results.** For a faculty-scale dataset with 830 student groups and 7,485 lesson slots, 183 benchmark runs were performed during algorithm refinement. The final 17 validation runs improved the best Default schedule by 22–81% (median 43.3%); all 17 runs completed successfully. Table 1 summarises the results from these runs.

**Design Lessons.** Three engineering choices mattered most in producing a better algorithm. Firstly, the exact delta evaluation (difference between current and previous GA iteration) removed the script interpreter from the GA inner loop while keeping scores exact. Secondly, copy-on-write state and clone elision made deep copies cheap enough for a large neighbourhood, while the clone-drift fix kept cached deltas consistent. Thirdly, a time-bound loop with a frozen best schedule prevented GA operators from retaining worse results. Not every mechanism was always productive during the experiments, for example, destroy-repair and horizontal gene transfer were sensitive to state management, and portfolio mixing prevented gains from accumulating. The deployment configuration selected from these experiments therefore favours a small, well-understood operator set over a larger adaptive portfolio.

**External Validation on ITC 2019.** To test generality, we mapped two student-free ITC 2019 instances [4, 5] to AcaTime and scored every solution with an independent implementation of the official cost function. On tg-fal17, the Default algorithm hits a structural wall at 550 classes; the GA’s series operators are blind to the benchmark’s one-meeting classes, so a class-pattern adapter and room-aware fitness were added to make the GA work with ITC. On tg-fal17 the room-aware GA reached 6,889 chained (6,919/6,930 independent 600s); on tg-spr18 it reached 22,180. The 6,889 result is 1.7% above the best non-optimal finalist, close to UniTime and behind the optimum, while keeping its original low time budget.

**Limitations.** The faculty-scale evidence comes from one institution and a stochastic search. The 22–81% range reflects run-to-run and the seed variability. The problem constraints are defined by user scripts, so the exact percentage of measured gains depends on the timetable rules set by the AcaTime operator and on the quality of the initial solution from the Default algorithm. The ITC validation uses two student-free instances; the 24 instances that rely on student choices rather than curriculum plans require student sectioning and are outside this study, as they represent a different type of problem — student-based UCTP, whereas we study curriculum-based UCTP.

**Conclusion.** The AcaTime GA combines constructive seeding, local search, population diversity and exact delta evaluation into a practical post-optimiser. The engineering work on exact cheap evaluation and disciplined state management raised the number of evaluated moves to stay within the same 60 s budget. The ITC validation shows that the design developed for a case-study algorithm can be applied to and measured on a generic problem, and is within the finalist range of other timetabling algorithms. Future work should target improvements in time+room moves for room-heavy instances and better multi-institution evaluation with new datasets and more solved ITC instances.

**Validation evidence.** doi.org/10.5281/zenodo.24199144

**Table 1.** Engineering and faculty-scale measurements.

| Area | Measurement | Result |
|---|---|---|
| Evaluation | Cheap delta evaluation | 6.5–16.3 times faster exact move evaluation |
| State | Copy-on-write cloning | clone from 52 s to 13.6 s; iterations from 198 to 894 |
| Correctness | Clone-drift fix | iterations from 894 to 1,361 |
| Parallelism | Parallel lineages | +17% mean delta |
| Dataset | Faculty-scale season | 830 groups, 7,485 slots; 17 validation runs, ~60 s |
| Validation | 17 validation runs | 22–81% improvement (median 43.3%) |

**References**

[1] de Werra D. An introduction to timetabling // European Journal of Operational Research. 1985. Vol. 19, No. 2. P. 151–162. DOI: 10.1016/0377-2217(85)90167-5.

[2] Lewis R. A survey of metaheuristic-based techniques for university timetabling problems // OR Spectrum. 2008. Vol. 30, No. 1. P. 167–190. DOI: 10.1007/s00291-007-0097-0.

[3] Holland J. H. Adaptation in Natural and Artificial Systems. Ann Arbor: University of Michigan Press, 1975. 183 p.

[4] Müller T., Rudová H., Müllerová Z. Real-world university course timetabling at the International Timetabling Competition 2019 // Journal of Scheduling. 2025. Vol. 28, No. 2. P. 247–267. DOI: 10.1007/s10951-023-00801-w.

[5] Mikkelsen R. Ø., Holm D. S. A parallelized matheuristic for the International Timetabling Competition 2019 // Journal of Scheduling. 2022. Vol. 25, No. 4. P. 429–452. DOI: 10.1007/s10951-022-00728-8.
