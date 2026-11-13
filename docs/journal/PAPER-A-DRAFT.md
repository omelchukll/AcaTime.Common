> **Draft status (updated 2026-11-13).** Working manuscript for Paper A (KNU Visnyk). Current main text is about 6,850 words; target 6,500–7,000 (max 8,000). The faculty-scale section now uses only the verified **17-run validation set** (22–81%, median 43.3%, mean 47.5%), documented at <https://doi.org/10.5281/zenodo.24199144>. The old representative `199,180 → 256,450 (+28.7%)` and `186,550 → 247,750 (+33%)` runs are excluded because they are not covered by that evidence package. Engineering ablations remain development measurements. `[TBD]` marks data, experiments, figures or metadata that still need to be finalised. References are a starter set and must be expanded to 40–60 entries, with at least 30% from Scopus/WoS journals. The Ukrainian abstract is a draft translation. The citation to the supervisor’s architecture paper must be updated to its actual publication status.

**UDC:** 004.42:519.8 `[TBD: confirm with the library]`
**DOI:** `[assigned by the journal]`

**Daniil MIROSHNYKOV**, PhD Student
ORCID ID: `[TBD]`
e-mail: daniilmiroshnykov@knu.ua
Taras Shevchenko National University of Kyiv, Kyiv, Ukraine

# THE ACATIME GENETIC ALGORITHM: DESIGN, ENGINEERING, AND FACULTY-SCALE EVALUATION

## Abstract

University course timetabling (UCTP) is a hard combinatorial optimisation problem that higher education institutions solve under tight planning deadlines, heterogeneous curricula and institution-specific regulations. Genetic algorithms (GAs) are widely studied for UCTP, but most published results focus on benchmark quality and provide limited evidence about the engineering required for operational deployment. This paper presents the AcaTime GA, a hybrid genetic algorithm designed as an optional post-optimiser for a curriculum-based timetabling system. The algorithm seeds a population from constructive schedules, applies series-level mutation, group and teacher swaps, ejection-chain relocation, destroy-repair and hotspot-targeted moves, and maintains diversity through an island model and horizontal gene transfer. Its main engineering contribution is an exact cheap delta-evaluation mechanism for user-defined rule scripts: the rule is decomposed into cell-level contributions, only affected terms are recomputed, and the decomposition is verified at runtime with fallback to full evaluation. Copy-on-write domain state, clone elision and a clone-consistency fix make the search practical within a 60 s budget. On a faculty-scale dataset with 830 groups and 7,485 slots, 17 validation runs improved the best constructive schedule by 22–81% (median 43.3%, mean 47.5%), and every run produced an improvement. A brief external validation on two GA-success ITC 2019 instances produced certified costs of 6,889 on `tg-fal17` (best chained; 6,919/6,930 independent 600 s) and 22,180 on `tg-spr18`; the full four-instance benchmark, including seed-only results and negative cases, is reported in a companion paper. The paper discusses the design and engineering lessons, the boundary between faculty-scale and benchmark-oriented search, and directions for multi-institution evaluation.

**Keywords:** university course timetabling, genetic algorithm, memetic algorithm, incremental evaluation, faculty-scale scheduling, AcaTime

**AMS 2020 classification:** 90B35, 90C59, 68T20

## 1. Introduction

University course timetabling (UCTP) assigns classes to time slots and rooms under a set of hard constraints while minimising soft penalties that reflect institutional preferences. The problem is NP-hard and strongly institution-specific: curricula, group structures, teacher availability, room stock and regulations differ between universities and often change between academic periods (de Werra, 1985; Schaerf, 1999; Burke & Petrovic, 2002). Metaheuristics, including genetic algorithms (GAs), simulated annealing, tabu search and memetic algorithms, are the dominant practical approaches (Lewis, 2008; Blum & Roli, 2003; Hoos & Stützle, 2005). International benchmarks, especially the International Timetabling Competition (ITC) series, have made it possible to compare algorithms on shared instances and cost functions (Müller et al., 2025).

Most published GA studies, however, evaluate solution quality on benchmark instances and report limited detail about the engineering required to operate the algorithm in an operational timetabling system. Operational timetabling has different constraints: the search must finish within a short, predictable budget; the objective is often defined by institution-specific rules rather than a fixed formula; the data are large and heterogeneous; and the algorithm must be robust to changes in curricula, group structures and room availability. A solver that performs well on a benchmark may therefore be difficult to deploy, while a deployed solver may lack the external validation that makes its results comparable.

This paper addresses that gap for the AcaTime system, a curriculum-based timetabling platform developed for higher education institutions. AcaTime separates the scheduling domain, institutional policy and optimisation execution; the architecture is described elsewhere (Omelchuk, 2026). The present paper treats the architecture as a given and focuses on the Genetic algorithm that operates inside it. The Default algorithm is a constructive depth-first search with forward checking; the GA is an optional post-optimiser that starts from constructive schedules and improves them within a 60 s budget.

### 1.1. Why AcaTime + GA rather than adopting UniTime

The design choice evaluated in this paper is not only an algorithm choice; it is a platform choice. AcaTime is a locally designed, script-extensible timetabling system, and the GA is an optional post-optimiser inside it. The most relevant alternative is UniTime, a mature Apache-2.0 system that supports curriculum-based timetabling, student scheduling, examinations and events and has strong published ITC 2019 results (Rudová et al., 2011; Müller & Rudová, 2016; Müller, 2020; Müller et al., 2025). The question is whether adopting UniTime would better serve this faculty’s requirements.

AcaTime consumes a ZIP archive of Triton Excel files containing the faculty’s curriculum plans and teacher workload distributions. UniTime’s documented import path is XML (UniTime, 2026b). Adoption would therefore require an ETL layer, a mapping of programmes, curricula, groups, weekly series, rooms and workload, validation of incomplete source files, parallel operation and ongoing synchronisation as plans and rules change. This is not a one-time file conversion: it is a second data pipeline that must be maintained every semester.

AcaTime’s soft rules are per-season C# scripts compiled at runtime, supported by a script wizard and templates and used alongside the manual schedule editor. UniTime provides a broad constraint catalogue, and existing distribution types can be configured and registered. However, genuinely new local constraint semantics are implemented as Java classes (UniTime, 2026d) and require a build/deploy cycle, while nontrivial customisation, training and support services are commercial. The relevant difference is not whether UniTime can express a rule, but who can change it, how quickly, and at what maintenance cost.

Licensing is not the differentiator: UniTime 4.x is Apache 2.0 and free e-mail support is available (UniTime, 2026a, 2026c). The difference is ownership. AcaTime is developed and maintained in-house by the team that understands the local data and rules; UniTime moves customisation into Java extensions or commercial services. In-house maintenance is not free, but it gives the faculty direct control over the roadmap and rule-change latency. The GA is optional and Default remains the fallback, so the optimisation layer can be introduced without a platform migration.

The ITC 2019 results show that the in-house system is scientifically credible: `tg-fal17` reaches 6,889 chained and 6,919/6,930 independent at 600 s, and `tg-spr18` reaches 22,180. These are within the finalist range at a shorter budget than UniTime’s published 2-hour runs. They do not establish superiority: UniTime’s published results are stronger (5,817/6,644 and 16,140/20,418, respectively), and the budgets and hardware differ. We use ITC as an external check, not as a claim that AcaTime beats UniTime.

UniTime would be preferable if the institution needed a comprehensive student-sectioning and examination platform, had a Java team or a commercial customisation budget, and prioritised benchmark-optimal solver quality over local rule-change latency. AcaTime + GA is preferable here because the Triton plans, local rules, manual editor and in-house control are the binding requirements. The table summarises the trade-off; it is a qualitative design assessment, not a measured total-cost comparison.

**Table 1.** Requirements and trade-offs in the AcaTime-versus-UniTime decision.

| Requirement | Why it matters | AcaTime + GA | UniTime adoption |
|---|---|---|---|
| Triton Excel/ZIP intake | plans and workload are the source of truth each semester | native importer | XML ETL + ongoing synchronisation |
| Local rule evolution | rules change by faculty and season | C# scripts and templates; no solver rebuild | catalogue; new semantics need Java |
| Manual schedule workflow | schedulers edit and validate generated results | integrated AcaTime editor | replace or integrate with UniTime workflow |
| Short post-optimisation | improve the Default schedule within 60 s | optional GA; Default fallback | configurable; published ITC runs use 2 h |
| Ownership and support | who can change the system, and how fast? | in-house team | Apache 2.0 + commercial services |
| Comprehensive scheduling | student sectioning, exams and events | out of scope | explicit strength |

The final row is a genuine limitation: AcaTime is not a comprehensive academic scheduling platform. The argument is that the earlier rows are the binding requirements for this faculty, while the final row is outside the scope of the present study.

The object of the study is the process of generating university timetables; the subject is the genetic search and the engineering support required for its deployment-oriented use. The aim is to design, implement and evaluate a deployment-oriented GA that improves constructive AcaTime schedules within a 60 s budget without changing the rule semantics. The objectives are to (i) formalise the AcaTime GA and its evaluation model, (ii) design the search operators and the incremental evaluation mechanism, (iii) engineer the state management required within the deployment budget, (iv) evaluate the result on a faculty-scale dataset, and (v) test the design on the ITC 2019 benchmark.

The paper is guided by three research questions:

- **RQ1.** Can a general GA improve constructive AcaTime schedules consistently within a 60 s budget?
- **RQ2.** Which engineering mechanisms are necessary to make exact evaluation of user-defined rules affordable at this scale?
- **RQ3.** Does the design generalise to the ITC 2019 benchmark, and what breaks when it is moved outside its home domain?

The contributions are:

1. a requirements-driven design of a hybrid GA for curriculum-based university timetabling;
2. an exact cheap delta-evaluation mechanism for user-defined rule scripts, with runtime verification and fallback;
3. state-management techniques (copy-on-write domains, clone elision, clone-consistency repair, frozen best snapshot) that make the search practical within a 60 s budget;
4. a faculty-scale case study with 17 validation runs and engineering ablations;
5. a brief external validation on ITC 2019 and a discussion of the boundary between faculty-scale and benchmark-oriented search.

The remainder of the paper is organised as follows. Section 2 reviews related work and positions the contribution. Section 3 describes the problem setting, the GA design, the delta-evaluation mechanism, the state-management engineering and the experimental setup. Section 4 reports the faculty-scale results and ablations. Section 5 discusses the lessons, the ITC validation, the limitations and the conclusions.

## 2. Related Work

### 2.1. University course timetabling and curriculum-based models

University course timetabling assigns lectures to time periods and rooms under hard constraints, such as teacher and group conflicts and room capacity, while minimising soft penalties that encode institutional preferences (de Werra, 1985; Schaerf, 1999; Burke & Petrovic, 2002). The problem is NP-hard and appears in many variants, including examination timetabling, post-enrolment course timetabling and curriculum-based course timetabling (Petrovic & Burke, 2004; Lewis, 2008). Curriculum-based course timetabling (CB-CTT) groups lectures by curricula and seeks a weekly assignment that satisfies room and time constraints while reducing conflicts between courses in the same curriculum (Bettinelli et al., 2015).

The International Timetabling Competition (ITC) series has provided shared instances and cost functions, most recently ITC 2019 for complex university course timetabling (Müller et al., 2025). ITC 2019 includes real-world instances, an official cost function and both student-free and student-bearing cases; the competition results provide a useful external reference for solver quality (Mikkelsen & Holm, 2022). However, benchmark cost functions encode a fixed problem model. They do not capture institution-specific rules, local data formats, manual schedule editing or the maintenance of a deployed system.

AcaTime follows the curriculum-based tradition but uses a different representation: a season is a set of weekly lesson series, and soft rules are written by the institution as scripts rather than fixed in the solver. This design makes the objective extensible, but it also means that benchmark performance alone cannot establish that the system is usable in practice.

### 2.2. Metaheuristics and genetic algorithms for timetabling

Metaheuristics are the dominant practical approach to timetabling (Blum & Roli, 2003; Hoos & Stützle, 2005; Lewis, 2008). Simulated annealing, tabu search, evolutionary algorithms and memetic algorithms have all been applied to course and examination timetabling (Abramson, 1991; Thompson & Dowsland, 1996; Moscato, 1989). Genetic algorithms provide a population-based search with recombination and mutation (Holland, 1975; Goldberg, 1989; Davis, 1991; Michalewicz, 1996), while memetic algorithms combine evolutionary exploration with local improvement (Moscato, 1989; Eiben & Smith, 2015). In timetabling, solution quality depends strongly on the representation, the feasibility-preserving operators and the amount of local search applied to each candidate (Burke & Petrovic, 2002; Lewis, 2008).

ITC 2019 has raised the bar for benchmark performance: the strongest entries combine specialised construction, local search and large-neighbourhood techniques rather than a single generic search strategy (Müller et al., 2025; Mikkelsen & Holm, 2022). This is consistent with the no-free-lunch perspective: a general search strategy cannot be expected to dominate across problem structures without problem-specific knowledge (Wolpert & Macready, 1997). The relevant engineering question is therefore not whether a generic GA can win a benchmark, but whether it can improve a faculty schedule under the constraints and objective of a particular institution.

Most timetabling papers report final solution quality and runtime; fewer report how the objective is evaluated, how state is copied between candidates, how the rule set is maintained, or how the solver is integrated into an operational workflow. These concerns become central when the objective is defined by user scripts and the search must fit a short post-optimisation budget. AcaTime is designed around that setting: the GA is a post-optimiser for the Default constructive schedule, and its operators are co-designed with an exact incremental evaluator.

### 2.3. Operational timetabling systems and rule extensibility

Operational timetabling systems must handle more than a solver: data ingestion, institutional rules, manual editing, user roles, change management and integration with student records. UniTime is a mature open-source example that supports curriculum-based timetabling, student scheduling, examinations and event management, and it provides a configurable constraint model and XML interfaces (Rudová et al., 2011; Müller & Rudová, 2016; Müller, 2020; Müller et al., 2025; UniTime, 2026b). It is a strong comparator for AcaTime and is discussed further in Section 1.1.

The literature on timetabling algorithms is much larger than the literature on the engineering and ownership of operational timetabling systems. System papers describe architectures and constraint models, but they rarely quantify the cost of local data migration, institution-specific rule changes, manual workflow integration or long-term maintenance. These are precisely the concerns that determine whether a system can absorb changes in curricula and regulations without a major software release.

AcaTime addresses this setting with a locally owned architecture, a Triton Excel/ZIP intake for curriculum plans and teacher workload, a manual schedule editor and per-season C# rule scripts with templates. The GA is an optional layer inside that system rather than a replacement platform. This distinction matters for the build-versus-adopt decision and for the interpretation of the benchmark results.

### 2.4. Incremental evaluation and state management

Local search and evolutionary search spend most of their time evaluating candidate moves. Constraint-based local search therefore maintains incremental state and recomputes only the parts of the objective affected by a move (Van Hentenryck & Michel, 2005). Incremental constraint solvers apply the same principle to constraint propagation and solution maintenance (Freeman-Benson et al., 1990). Large-neighbourhood and ruin-and-recreate methods complement these ideas by destroying and repairing selected parts of a solution rather than evaluating complete rebuilds (Schrimpf et al., 2000; Ropke & Pisinger, 2006).

In timetabling, incremental evaluation is usually designed around a known objective: the solver knows which constraints depend on which variables and can update their contributions directly. AcaTime faces a harder case because the soft rules are arbitrary user scripts. The system cannot assume a fixed rule structure; it discovers a cell-level decomposition, verifies it with probe moves and runtime reconciliation, and falls back to full evaluation when the decomposition fails. This makes exact delta evaluation possible for script-defined rules without changing their semantics.

State management is the second half of the problem. Candidate moves require cloned schedules, and a naive deep copy dominates runtime once evaluation becomes cheap. AcaTime uses copy-on-write domain collections, clone elision and a clone-consistency repair; the last of these ensures that cached delta state is not silently inherited by a clone. These techniques are engineering contributions rather than new metaheuristic operators, and they are essential for making a 60 s budget useful.

### 2.5. Research gap

The reviewed literature leaves three gaps. First, most timetabling evaluations report benchmark quality, while faculty-scale evidence for a script-extensible system with local data and a manual workflow is scarce. Second, incremental evaluation is usually tied to a fixed objective, whereas AcaTime must preserve exactness for arbitrary user scripts. Third, the build-versus-adopt and maintenance costs of operational timetabling systems are rarely analysed alongside algorithm quality.

This paper addresses these gaps through a design-science study (Hevner et al., 2004; Peffers et al., 2007): it designs and evaluates an optional GA inside AcaTime, reports the engineering required for exact script evaluation and state management, and validates the resulting solver externally on ITC 2019. The contribution is not a claim of benchmark superiority; it is evidence that a locally owned, script-extensible system can improve faculty schedules within a short budget and remain scientifically comparable on a public benchmark.

## 3. Methods

### 3.1. Problem setting and AcaTime requirements

AcaTime represents an academic period as a set of weekly lesson series. A series $s \in S$ groups the meetings of one subject for one student group and one teacher; each meeting occupies a slot that must be assigned a date and a pair number. Let

$$
D = \{(d,p) \mid d \in \text{Days},\ p \in \text{Pairs}\}
$$

be the set of candidate time positions, and let $a: S \to D$ be a complete assignment. Rooms are attached to slots and are handled by a dedicated reassignment pass after the time search; the GA neighbourhood therefore operates on the time assignment, while validation checks the resulting room allocation.

Hard constraints $H(a)$ encode conditions that every feasible schedule must satisfy: a teacher cannot teach two series at the same time, a student group cannot attend two series at the same time, room capacity and room type must match the subject, and room double-booking is forbidden. Soft constraints are defined by the institution. AcaTime does not hard-code a single objective; instead, the institution writes estimation rules as C# scripts that are compiled once and evaluated during search. The objective is

$$
f(a) = \sum_{k=1}^{K} w_k f_k(a),
$$

where $f_k$ is the $k$-th rule and $w_k$ is its weight. This design allows the institution to express rules that are not part of any standard benchmark model, but it also makes evaluation a first-class engineering problem: the solver does not know the internal structure of $f_k$.

The deployment requirements that shaped the design were:

- **Short budget.** A faculty-scale run should complete in about 60 s, so the search must evaluate thousands of candidates rather than tens.
- **Configurable rules.** Institutional constraints and preferences must be changeable without recompiling the algorithm.
- **Stable baseline.** The GA must not degrade the constructive schedule; it is an optional improvement layer.
- **Robustness.** The algorithm must handle thousands of slots, incomplete data and heterogeneous rule sets.
- **Auditability.** The final score must be reproducible and must correspond to the same rule semantics that the institution configured.

These requirements imply that the main engineering challenge is not the genetic operators themselves but the cost and correctness of evaluation, and the cost of copying state between candidate moves.

### 3.2. The AcaTime genetic algorithm

The GA is a memetic post-optimiser. It does not build a schedule from scratch; it seeds a population from several independent runs of the Default constructive algorithm. This choice has two consequences. First, the GA starts from feasible schedules, so it can focus on improving quality rather than repairing feasibility. Second, the comparison with Default is a comparison between “the same constructive schedule with and without improvement”, not between two independent solvers.

An individual contains a deep copy of the season in which the mutable fields are the date and pair number of each slot; static entities such as teachers, subjects, groups and classrooms are shared by reference. The genome is therefore an assignment of series to time positions, while the surrounding domain objects remain common. A `SlotTracker` wraps each slot and stores its current domain value, the set of available domains and a per-step dictionary of rejected values. The rejected-domain dictionary is part of the search history of an individual, not a property of the schedule, which is why it must be cloned with the individual.

The search cycle is time-bound. In each iteration the algorithm selects an operation, chooses a series or a pair of series, scans candidate domains, evaluates the resulting candidates and accepts an improvement according to the selection rule. The best individual is frozen as a clone snapshot, so operators that mutate population members in place cannot erode the incumbent. The operation portfolio contains:

- **Short-series mutation.** Reassigns a series with a small number of meetings to another feasible time position.
- **Long-series mutation.** Reassigns a longer series; it is more expensive but produces larger structural changes.
- **Group swap.** Exchanges the time positions of two series that share a student group.
- **Teacher swap.** Exchanges the time positions of two series taught by the same teacher.
- **Ejection-chain relocation.** Moves a series to a new position and relocates a conflicting series into the vacated position, forming a short chain.
- **Destroy-repair.** Removes a set of series and reconstructs them with a repair procedure, then re-descends while the candidate is not worse than the starting point.
- **Hotspot-targeted moves.** Selects series in the most contested cells of the schedule and attempts targeted relocation.

An island model and horizontal gene transfer (HGT) maintain diversity. Each lineage keeps a tag that survives cloning; when branches exchange genetic material, the tag identifies the origin of the transferred block. The implementation also uses a flat genome index, copy-on-write domain collections and clone elision, which are described in Section 3.4.

`[Figure 1 about here: AcaTime GA architecture and data flow. To be drawn.]`

`[Figure 2 about here: operator neighbourhood / ejection-chain relocation. To be drawn.]`

Algorithm 1 summarises the search loop.

```
Algorithm 1. AcaTime GA (simplified)
Input: season, rules, budget T, population size N
Output: best feasible schedule
1: seeds ← run Default algorithm N times
2: population ← clone seeds
3: best ← clone of the best seed
4: while time < T do
5:     operation ← select_operation()
6:     candidate ← apply(operation, population)
7:     if candidate is feasible then
8:         score ← evaluate(candidate)
9:         if accept(candidate, score) then
10:            population ← update(population, candidate)
11:            if score > best.score then
12:                best ← clone(candidate)
13: return best
```

The parameters are read from configuration rather than hard-coded: population size, timeout, number of branches, mutation tournament size, domain candidate limit, destroy-repair thresholds and the operation cycle. This made it possible to compare configurations on the same data without changing the implementation.

### 3.3. Exact cheap delta evaluation

The original bottleneck was the cost of evaluating user scripts. A rule is executed on the whole season, so a full evaluation of a realistic faculty schedule takes milliseconds per rule. A single mutation may need dozens of candidate comparisons, and a 60 s run may need thousands of mutations; the resulting cost leaves only a few dozen operations per run. Increasing the timeout only postpones the problem, and users expect a result in minutes, not hours.

The solution is an incremental evaluation mechanism that treats each rule as a black box. The key assumption is that the rule can be decomposed into independent contributions identified by an **owner** and a **date**. The owner is the entity on whose behalf the rule exists: a student group, a teacher, or a specific subject of a group. The value of the rule is then the sum of cell contributions minus the contribution of the empty schedule:

$$
f_k(a) \approx \sum_{o \in O} \sum_{d \in \text{Days}} c_k(o,d) - c_k(\varnothing).
$$

The algorithm does not inspect the rule’s code. It executes the same compiled script on a **season slice** that exposes only the slots of one owner on one date. The slice implements the season interface, filters both slots and groups, and returns references rather than copying data. If the sum of the cell values matches the full evaluation on the current state, the decomposition is accepted; otherwise the rule is marked as non-decomposable and is evaluated fully.

Three verification layers protect correctness:

1. **Static activation.** On first use, the algorithm tries the available decomposition families (subject group, subgroup variant, subgroup, student group, teacher, course year) and checks whether the sum of cells equals the full value on the initial state. A rule that does not fit any family is evaluated fully.
2. **Probe mutations.** Before activation, twelve random moves are evaluated both cheaply and fully. The rule is activated only if all probes agree.
3. **Runtime reconciliation.** Every forty evaluations, and after state-changing transactions, the accumulated cheap value is compared with a full recomputation. A mismatch triggers a repair attempt; if repair fails, the rule is permanently switched to full evaluation.

The important property is that the auxiliary engine never supplies the final objective value. The cheap estimate is used only to compare candidates; the value that is accepted into the population is confirmed by the full evaluator. If the decomposition is wrong, the search becomes slower but not incorrect. This is a deliberate design choice: an approximate objective would be cheaper but would silently change the problem.

The cost of a move is reduced from a full pass over the season to the cells affected by the changed slots. In the current season, the measured speedup varies by rule from 3.2× to 34.7×, with an average of 9.2× per candidate; the second measured season gives 10.1×. The cell table is built once per rule on the initial state and is inherited by clones, so the cost of building it is amortised over the run. The mechanism is not universal: rules that depend on the whole schedule do not decompose, and for them the speedup is 1× with no loss of correctness.

### 3.4. State cloning and parallel search

Cloning is not an optimisation detail; it is the mechanism that makes the search robust. Every operation tries a change on a copy and keeps the original if the change is worse. The naive implementation copied the full season for every candidate. Profiling showed that cloning consumed about three quarters of the measured search time, while candidate evaluation consumed about one eighth; cloning had become the bottleneck after evaluation was accelerated.

The first optimisation was **copy-on-write (COW) for domain collections**. A clone shares the `AvailableDomains` and `RejectedDomains` collections with its source and copies them only when a mutator writes. This reduced the clone cost from 52.1 s to 13.6 s per run and increased the number of completed operations by a factor of 4.5.

The second optimisation was **clone elision in tournament selection**. The domain scan evaluates candidates on the original and clones only accepted candidates, instead of cloning every trial. This reduced the number of copies per mutation from two to one.

A subtle correctness problem appeared during this work. Clones inherited cached delta state that could be stale, so a rule could be permanently disabled after a failed reconciliation. The fix was to snapshot the pending dirty state in `SlotTracker.Clone`, transfer it through `CloneFor`, and make `ConsumeDirtyToIndex` idempotent. After the fix, the full-recomputation cost fell from 42.4 s to 0.03 s per run, and the iteration count in the development benchmark rose from 894 to 1,361. The lesson is that incremental evaluation and cloning must be designed together: a cache that is correct in a single individual can be wrong in a clone.

Parallelism was introduced at two levels. Parallel generation of initial schedules was rejected because clones of the Default unit share mutable state that is not safe under concurrent execution. Parallel **lineages** were safe: each branch owns its population and exchanges material only at defined points. Two branches instead of one produced about +49% operations per run and +17% mean score delta. The implementation also switched to server garbage collection, because stop-the-world pauses were consuming a significant fraction of wall-clock time in some runs.

### 3.5. Experimental setup

The study follows a design-science approach: requirements are derived from the faculty setting, the artifact is designed and implemented, its behaviour is measured on real data, and the design is then tested on an external benchmark.

The evaluation used a faculty-scale dataset with 830 student groups and 7,485 slots. The dataset is representative of a real faculty timetable: it includes weekly series of different lengths, shared teachers and groups, room constraints and institution-specific estimation rules. The validation evidence package is public (Miroshnykov, 2026c); raw faculty data and schedules are withheld because they contain institutional and personal information.

The GA was run with the standard configuration: a 60 s budget, several Default seeds, the standard operation cycle and the faculty rule set. The August–September 2026 campaign used 183 benchmark runs for tuning; the final validation set contains 17 runs. The baseline is the best of the Default seeds used to initialise the GA; the reported improvement is the difference between the GA result and that baseline. The main metric is the schedule score reported by the AcaTime evaluator, where a higher score is better. Secondary metrics are wall-clock time, completed mutations and the number of accepted improvements.

The 17-run set is the frozen validation evidence for the faculty-scale claim. The engineering ablations in Section 4.2 are development measurements collected during implementation, not a controlled ablation campaign; the paper reports them as such. A fixed-hardware campaign with repeated configurations remains future work `[TBD: protocol, hardware, repetitions]`.

The implementation is written in C# on .NET and is integrated into the AcaTime generator through the `IScheduleAlgorithm` interface. The genetic algorithm is an optional algorithm: the Default algorithm and existing workflows and the Default algorithm are unaffected. The validation evidence package (summaries, configuration, sanitized logs and checksums) is available at <https://doi.org/10.5281/zenodo.24199144>; the public ITC artifact is available at <https://doi.org/10.5281/zenodo.24083720> (Miroshnykov, 2026c, 2026d).

## 4. Results

### 4.1. Faculty-scale performance

Across the 17 validation runs, the GA improved the best Default schedule by between 22.41% and 80.79%, with a median of 43.30% and a mean of 47.51%. Every validation run produced an improvement. The range is wide because the Default seed quality varies between runs and because the GA is stochastic; the important observation is that all runs improved, not that the mean is a precise estimate of the expected gain across institutions.

**Table 2.** Faculty-scale validation summary over 17 runs.

| Metric | Value |
|---|---:|
| Validation runs | 17 |
| Default score range | 89,540–162,730 |
| GA score range | 154,540–231,630 |
| Improvement range | 22.41–80.79% |
| Median improvement | 43.30% |
| Mean improvement | 47.51% |
| Runs improved | 17/17 |
| Wall-clock time per run | 70–80 s |

The validation runs used a 60 s search budget; the reported wall-clock time includes process startup and output. The per-run table, shared configuration and sanitized logs are available in the evidence package (Miroshnykov, 2026c). The distribution is a faculty-scale validation result, not a controlled comparison across faculties.

The GA is an optional post-optimiser. It does not replace the constructive algorithm; it starts from its output and returns the best schedule found within the budget. This matters for deployment: the Default algorithm remains the fallback, and the GA can be enabled per faculty or per season without changing the rest of the system.

### 4.2. Engineering ablations

Table 3 summarises the measured effects of the main engineering changes. These are development measurements from the current implementation; the final paper will rerun them under a fixed protocol.

**Table 3.** Engineering measurements from the development implementation.

| Mechanism | Measurement | Effect |
|---|---|---|
| Cheap delta evaluation | Exact move-evaluation speedup | 6.5×–16.3×; average 9.2× (season 1), 10.1× (season 2) |
| Copy-on-write domains | Clone time per run | 52.1 s → 13.6 s |
| Copy-on-write domains | Completed operations | ×4.5 |
| Clone elision | Copies per mutation | 2 → 1 |
| Clone-consistency fix | Full recomputation per run | 42.4 s → 0.03 s |
| Clone-consistency fix | Iterations (development benchmark) | 894 → 1,361 |
| Parallel lineages | Operations / mean delta | +49% / +17% |
| Server GC | Stop-the-world pauses | Reduced `[TBD: exact measurement]` |

The per-rule delta-evaluation results are shown in Table 4. The speedup is not uniform: rules that read a small number of slots benefit most, while rules that depend on the whole schedule benefit least. The average is therefore a better summary than the best case, and the fallback to full evaluation is essential for the rules that do not decompose.

**Table 4.** Per-rule cheap-delta evaluation against full evaluation.

| Rule | Decomposition | Delta (ms) | Full (ms) | Speedup | Agreement |
|---|---|---:|---:|---:|---:|
| 108, student windows | student group | 0.299 | 1.88 | 6.3× | 40/40 |
| 101, teacher free days | teacher | 0.184 | 1.80 | 9.8× | 40/40 |
| 107, more than three pairs | student group | 0.157 | 2.50 | 15.9× | 40/40 |
| 100, student free days | student group | 0.211 | 0.68 | 3.2× | 40/40 |
| 109, teacher windows | teacher | 0.065 | 2.25 | 34.7× | 40/40 |
| 110, subgroup fill | student group | 0.126 | 0.48 | 3.8× | 40/40 |
| 47–52, season 2 | five group/teacher, one subject | 1.19 | 12.07 | 10.1× | 5 × 40/40, 1 × 24/40 |

The last row is a useful negative case. One rule passed the static check but agreed on only 24 of 40 probe mutations; the runtime layer therefore kept it on full evaluation. This is exactly the failure mode that the three-layer verification is designed to catch: without it, the search would have compared candidates using an incorrect relative estimate and the final quality would have degraded without any visible error.

### 4.3. Runtime and search behaviour

Within the 60 s search budget, the validation runs complete thousands of mutations rather than tens. The 17 validation runs completed in 70–80 s wall-clock time. The time is distributed across candidate evaluation, forward checking, validation, series placement and cloning; the exact breakdown will be reported in the final paper `[TBD: profiling table]`.

The search is anytime: the best snapshot is updated whenever a better schedule is accepted, and the result can be returned at any point after the first feasible seed. A representative convergence curve will be added as Figure 3 `[TBD: convergence data]`. The engineering results suggest that the marginal value of a longer budget is not uniform: once the cheap-evaluation and cloning bottlenecks are removed, the search becomes limited by placement and validation work, not by the script interpreter.

`[Figure 3 about here: representative convergence curve. Data to be generated.]`

## 5. Discussion and conclusions

### 5.1. Design lessons

Three engineering choices mattered most.

First, **exact incremental evaluation** removed the script interpreter from the inner loop without changing the objective. The mechanism is rule-agnostic: it does not require the institution to rewrite its rules or to adopt a fixed constraint language. The price is a verification layer and a fallback path, but the fallback preserves correctness when the decomposition assumption fails.

Second, **state management** was as important as evaluation. Copy-on-write domains, clone elision and the clone-consistency fix turned cloning from the dominant cost into a manageable one. The clone-drift bug is a useful warning: an incremental cache that is correct in a single individual can become inconsistent when the state is copied. The fix required treating the pending delta state as part of the cloned state, not as a derived cache that can be rebuilt lazily.

Third, **a time-bound loop with a frozen best snapshot** made the search robust to in-place operators. The best individual is never modified by an operator, so a bad move cannot destroy the incumbent. This is a simple design choice, but it changes the failure mode of the search: a bad move costs time, not quality.

Not every mechanism paid off. Destroy-repair and horizontal gene transfer were sensitive to state management, and naive portfolio mixing prevented gains from accumulating because legacy operators mutate population members in place. The standard configuration therefore favours a small, well-understood operator set over a larger adaptive portfolio.

### 5.2. External validation on ITC 2019

A brief external validation tested whether the design generalises beyond the home institution. We used two of the four certified student-free ITC 2019 instances — the two on which the GA improved the solution. `tg-fal17` contains 711 classes, 829 meetings, 23 rooms, 14 weeks and 12,873 candidate time patterns; `tg-spr18` is a second student-free instance with a different structure. Both were mapped to AcaTime with a semantics-preserving transformation, and all reported solutions were scored by an independent implementation of the official ITC 2019 cost function.

On `tg-fal17`, the Default constructive algorithm solves cuts through 400 classes but fails at 550 and above; the wall is structural and coincides with the giant SameAttendees/NotOverlap cliques. The GA’s original series operators are blind to the benchmark’s one-meeting series because every one-meeting series is marked as a low-days-danger series and filtered by the legacy operators. An opt-in class-pattern adapter bypasses this filter and adds class-pattern mutation, double mutation and ejection-chain education with bounded backtracking; room-aware fitness was added for the final search. The room-aware GA reached a certified **6,889** (best chained run; independent 600 s runs reached 6,919 and 6,930). On `tg-spr18`, the GA with final room optimisation reached a certified **22,180**. These are certified results, but they are not a claim of benchmark superiority: both remain above the proven optima of 4,215 and 12,704 (Müller et al., 2025) and behind the strongest specialised solvers. The full four-instance bridge, including the two seed/repair results and the infeasible case, is reported in the companion paper (Miroshnykov, 2026b).

The ITC validation reinforces the main lesson of the paper: domain adaptation is not cosmetic. A general GA can be structurally blind to a benchmark encoding even when its operators are mathematically applicable. The adapter is small, but it is the difference between a search that does nothing and a search that improves the solution.

### 5.3. Limitations

The faculty-scale evidence comes from one institution and a stochastic search. The 22–81% range (median 43.3%) reflects run-to-run and seed variability, not a controlled comparison across universities. The objective is defined by user scripts, so the measured gains depend on the rule set and on the quality of the Default seeds. The engineering ablations are development measurements; a fixed-hardware campaign with repeated runs and paired statistical tests remains future work.

The ITC validation uses the two GA-success instances; the full study covers four certified student-free instances. The two LUMS results are seed/repair results, not GA improvements, and `iku-fal17` remains blocked by room feasibility. The ITC evidence is a generality test, not a claim of benchmark competitiveness. A multi-institution study and a room-aware fitness function for deployment are left for future work.

### 5.4. Conclusions

The AcaTime GA combines constructive seeding, local search, population diversity and exact delta evaluation into a practical post-optimiser. The engineering work, rather than a new operator, was the main enabler: exact cheap evaluation and disciplined state management raised the number of evaluated moves by an order of magnitude within the same 60 s budget. On a faculty-scale dataset, the GA improved the best Default schedule in every one of 17 validation runs, with a median improvement of 43.3% and a range of 22–81%. The ITC 2019 validation on two GA-success instances shows that the design generalises, but also that a general GA can be structurally blind to a benchmark encoding; the full four-instance study is reported separately. Future work targets multi-institution evaluation, room-aware fitness and pattern-level recombination.

## Author contributions

Daniil Miroshnykov — conceptualization, methodology, software, formal analysis, data validation, writing — original draft, writing — review and editing.

`[TBD: add co-authors and CRediT roles if applicable.]`

## Acknowledgments

`[TBD: acknowledge the supervisor, the faculty, and anyone who provided data or infrastructure.]`

## Funding

This study did not receive any specific grant from funding institutions in the public, commercial or non-commercial sectors.

## Conflict of interest

The author declares no conflict of interest.

## Data availability

The faculty-scale validation evidence (17 runs, per-run summaries, shared configuration, sanitized logs and checksums) is available at <https://doi.org/10.5281/zenodo.24199144> (Miroshnykov, 2026c). Raw faculty data and schedules are withheld because they contain institutional and personal information. The ITC 2019 reproducibility artifact is available at <https://doi.org/10.5281/zenodo.24083720> (Miroshnykov, 2026d). The full four-instance benchmark study is described in the companion paper (Miroshnykov, 2026b).

## References

> **Draft note.** This is a starter reference list. The final paper must contain 40–60 sources, at least 30% from Scopus/WoS journals, with self-citation ≤15%.

Abramson, D. (1991). Constructing school timetables using simulated annealing: Sequential and parallel algorithms. *Management Science, 37*(1), 98–113. https://doi.org/10.1287/mnsc.37.1.98

Bettinelli, A., Cacchiani, V., Roberti, R., & Toth, P. (2015). An overview of curriculum-based course timetabling. *TOP, 23*(2), 313–349. https://doi.org/10.1007/s11750-015-0366-z

Blum, C., & Roli, A. (2003). Metaheuristics in combinatorial optimization: Overview and conceptual comparison. *ACM Computing Surveys, 35*(3), 268–308. https://doi.org/10.1145/937503.937505

Burke, E. K., & Petrovic, S. (2002). Recent research directions in automated timetabling. *European Journal of Operational Research, 140*(2), 266–280. https://doi.org/10.1016/S0377-2217(02)00069-3

Davis, L. (1991). *Handbook of genetic algorithms*. Van Nostrand Reinhold.

de Werra, D. (1985). An introduction to timetabling. *European Journal of Operational Research, 19*(2), 151–162. https://doi.org/10.1016/0377-2217(85)90167-5

Eiben, A. E., & Smith, J. E. (2015). *Introduction to evolutionary computing* (2nd ed.). Springer. https://doi.org/10.1007/978-3-662-44874-8

Freeman-Benson, B. N., Maloney, J., & Borning, A. (1990). An incremental constraint solver. *Communications of the ACM, 33*(1), 54–63. https://doi.org/10.1145/76372.77531

Goldberg, D. E. (1989). *Genetic algorithms in search, optimization, and machine learning*. Addison-Wesley.

Hevner, A. R., March, S. T., Park, J., & Ram, S. (2004). Design science in information systems research. *MIS Quarterly, 28*(1), 75–105. https://doi.org/10.2307/25148625

Holland, J. H. (1975). *Adaptation in natural and artificial systems*. University of Michigan Press.

Hoos, H. H., & Stützle, T. (2005). *Stochastic local search: Foundations and applications*. Morgan Kaufmann.

Lewis, R. (2008). A survey of metaheuristic-based techniques for university timetabling problems. *OR Spectrum, 30*(1), 167–190. https://doi.org/10.1007/s00291-007-0097-0

Michalewicz, Z. (1996). *Genetic algorithms + data structures = evolution programs* (3rd ed.). Springer.

Mikkelsen, R. Ø., & Holm, D. S. (2022). A parallelized matheuristic for the International Timetabling Competition 2019. *Journal of Scheduling, 25*(4), 429–452. https://doi.org/10.1007/s10951-022-00728-8

Miroshnykov, D. (2026a). *The AcaTime hybrid genetic algorithm for university course timetabling: Design, engineering, and practical results* [Conference paper]. TAAPSD 2026.

Miroshnykov, D. (2026b). *Bridging AcaTime and ITC 2019: A certified benchmark pipeline and domain-adaptive genetic algorithm* [Manuscript in preparation].

Miroshnykov, D. (2026c). *AcaTime production validation evidence* (Version 0.1.0) [Data set]. Zenodo. https://doi.org/10.5281/zenodo.24199144

Miroshnykov, D. (2026d). *AcaTime ITC 2019 reproducibility artifact* (Version 0.1.0) [Computer software]. Zenodo. https://doi.org/10.5281/zenodo.24083720

Moscato, P. (1989). *On evolution, search, optimization, genetic algorithms and martial arts: Towards memetic algorithms* (C3P Report 826). Caltech Concurrent Computation Program.

Müller, T. (2020). ITC 2019: Preliminary results using the UniTime solver. *Proceedings of the 13th International Conference on the Practice and Theory of Automated Timetabling (PATAT 2020)*, 1–5.

Müller, T., & Rudová, H. (2016). Real-life curriculum-based timetabling with elective courses and course sections. *Annals of Operations Research, 239*(1), 153–170. https://doi.org/10.1007/s10479-014-1643-1

Müller, T., Rudová, H., & Müllerová, Z. (2025). Real-world university course timetabling at the International Timetabling Competition 2019. *Journal of Scheduling, 28*(2), 247–267. https://doi.org/10.1007/s10951-023-00801-w

Omelchuk, L. (2026). *AcaTime: A service-oriented architecture for automated academic timetabling* [Manuscript submitted for publication]. Journal of Universal Computer Science.

Peffers, K., Tuunanen, T., Rothenberger, M. A., & Chatterjee, S. (2007). A design science research methodology for information systems research. *Journal of Management Information Systems, 24*(3), 45–77. https://doi.org/10.2753/MIS0742-1222240302

Petrovic, S., & Burke, E. K. (2004). University timetabling. In J. Y.-T. Leung (Ed.), *Handbook of scheduling: Algorithms, models, and performance analysis* (Chapter 45). Chapman & Hall/CRC.

Ropke, S., & Pisinger, D. (2006). An adaptive large neighborhood search heuristic for the pickup and delivery problem with time windows. *Transportation Science, 40*(4), 455–472. https://doi.org/10.1287/trsc.1050.0135

Rudová, H., Müller, T., & Murray, K. (2011). Complex university course timetabling. *Journal of Scheduling, 14*(2), 187–207. https://doi.org/10.1007/s10951-010-0171-3

Schaerf, A. (1999). A survey of automated timetabling. *Artificial Intelligence Review, 13*(2), 87–127. https://doi.org/10.1023/A:1006576209967

Schrimpf, G., Schneider, J., Stamm-Wilbrandt, H., & Dueck, G. (2000). Record breaking optimization results using the ruin and recreate principle. *Journal of Computational Physics, 159*(2), 139–171. https://doi.org/10.1006/jcph.1999.6413

Talbi, E.-G. (2009). *Metaheuristics: From design to implementation*. Wiley.

Thompson, J., & Dowsland, K. (1996). Variants of simulated annealing for the examination timetabling problem. *Annals of Operations Research, 63*, 105–128. https://doi.org/10.1007/BF02125445

UniTime. (2026a). *License agreements*. https://www.unitime.org/uct_license.php

UniTime. (2026b). *XML interfaces*. https://help.unitime.org/xml

UniTime. (2026c). *Commercial services*. https://www.unitime.org/services.php

UniTime. (2026d). *Constraint solver API documentation*. https://www.unitime.org/api/cpsolver-1.4/

Van Hentenryck, P., & Michel, L. (2005). *Constraint-based local search*. MIT Press.

Wolpert, D. H., & Macready, W. G. (1997). No free lunch theorems for optimization. *IEEE Transactions on Evolutionary Computation, 1*(1), 67–82. https://doi.org/10.1109/4235.585893

## Анотація українською

Проблема формування навчального розкладу в закладах вищої освіти (ЗВО) є складною комбінаторною задачею оптимізації, яку заклади розв’язують в умовах жорстких термінів, різнорідних навчальних планів та інституційно специфічних регламентів. Генетичні алгоритми (ГА) широко досліджуються для цієї задачі, однак більшість публікацій зосереджена на якості розв’язків на еталонних наборах даних і майже не висвітлює інженерні рішення, потрібні для практичного впровадження. У статті представлено генетичний алгоритм AcaTime — гібридний ГА, призначений для необов’язкового пост-оптимізування розкладу в системі формування розкладу на основі навчальних планів. Алгоритм формує початкову популяцію з конструктивних розкладів, застосовує мутації серій занять, обміни між групами та викладачами, переміщення ланцюжком, операції «знищення–відновлення» та переміщення до «гарячих» комірок, а різноманітність популяції підтримує за допомогою острівної моделі та горизонтального перенесення генів. Основне інженерне рішення — точна дешева дельта-оцінка правил, заданих користувачем: правило розкладається на внески клітинок, перераховуються лише змінені доданки, а припущення перевіряється під час виконання з поверненням до повного перерахування в разі потреби. Копіювання доменів із копіюванням при записі, усунення зайвих клонувань і виправлення узгодженості клонів роблять пошук практичним у межах 60 с. На наборі даних рівня факультету (830 груп, 7 485 слотів) 17 валідаційних запусків покращили найкращий конструктивний розклад на 22–81% (медіана 43,3%, середнє 47,5%); усі запуски дали покращення. Коротка зовнішня валідація на двох наборах ITC 2019, де ГА покращив розв’язок, дала сертифіковані оцінки 6 889 для tg-fal17 (найкращий ланцюжковий запуск; 6 919/6 930 для незалежних 600-секундних запусків) і 22 180 для tg-spr18; повне дослідження чотирьох сертифікованих наборів, включно з результатами лише для початкових розв’язків і негативними випадками, наведено в окремій статті. Обговорено інженерні уроки, межу між практичним і бенчмарк-орієнтованим пошуком та напрями подальших досліджень.

**Ключові слова:** формування навчального розкладу, генетичний алгоритм, меметичний алгоритм, інкрементальне оцінювання, планування в закладах вищої освіти, AcaTime

*Отримано редакцією журналу / Received:* `[TBD]`
*Прорецензовано / Revised:* `[TBD]`
*Схвалено до друку / Accepted:* `[TBD]`

---

## Draft notes and gaps (remove before submission)

- **Length:** the main text is currently about 6,850 words; the target is 6,500–7,000 (max 8,000).
- **Evidence freeze:** use only the 17-run faculty-scale set (22.41–80.79%, median 43.30%, mean 47.51%) and the two GA-success ITC results (6,889 on `tg-fal17`, 22,180 on `tg-spr18`). Do **not** reintroduce the removed `199,180 → 256,450 (+28.7%)` or `186,550 → 247,750 (+33%)` runs.
- **Expand Introduction / Related Work:** GA and memetic-algorithm literature for timetabling; operational timetabling systems; benchmark competitions.
- **Expand Methods:** formal constraint model; operator details; complexity of delta evaluation; exactness argument; cloning/memory analysis.
- **Expand Results:** per-run table or appendix; convergence curve; runtime breakdown; formal ablations. Mark engineering measurements as development results unless rerun.
- **Add Figures 1–3:** GA architecture; operator neighbourhood/chain relocation; convergence or runtime plot.
- **Finalise metadata:** UDC, ORCID, co-authors, CRediT, acknowledgments, funding, repository DOIs.
- **References:** expand to 40–60, at least 30% Scopus/WoS, self-citation ≤15%; verify every entry.
- **KNU template:** move the text into the journal’s DOCX/LaTeX template; check Arial 10, margins, abstract length and APA style.
- **Ukrainian abstract:** verify the translation and terminology with the author.
- **ITC paragraph:** keep it to the two GA-success cases; the full four-instance benchmark belongs to Paper B.
- **Remove meta text:** phrases such as “this draft” and “the final paper will” must be removed before submission.
