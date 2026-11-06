# Bridging AcaTime and ITC 2019: A Certified Benchmark Pipeline and Domain-Adaptive Genetic Algorithm

> **Update needed (2026-11-06).** The ITC results have advanced to four certified student-free instances: `tg-fal17` 6,889 chained (6,919/6,930 independent 600 s), `tg-spr18` 22,180, `lums-fal17` 1,602 and `lums-spr18` 826. This draft still uses the earlier 7,310 single-instance headline and must be reconciled with `itc2019-benchmark/HANDOFF-RESULTS-2026-11-06.md` before further work.
>
> **Draft status.** Working manuscript for Paper B (stronger Scopus target, J.UCS baseline). Current main text is about 6,500 words; the 20–25-page target will require roughly 8,000–9,000 words plus figures and tables. `[TBD]` marks data, experiments, figures or metadata that still need to be finalised. References are a starter set and must be expanded to 60–80 entries. The manuscript is not submission-ready.

**Author:** Daniil Miroshnykov, PhD Student
**Affiliation:** Taras Shevchenko National University of Kyiv, Faculty of Computer Science and Cybernetics, Department of Theory and Technology of Programming, Kyiv, Ukraine
**E-mail:** daniilmiroshnykov@knu.ua
**ORCID:** `[TBD]`

## Abstract

ITC 2019 provides real-world university timetabling instances and an official cost function, but general timetabling systems are rarely evaluated on it. We present an end-to-end adaptation of AcaTime, a curriculum-based timetabling system, to the reduced ITC 2019 instance `tg-fal17`. A semantics-preserving transformation maps candidate time patterns to AcaTime slots, and an independent scorer implements the official ITC 2019 cost function and emits canonical XML. The constructive Default algorithm solves nested cuts through 400 classes but hits a structural wall at 550+, coinciding with giant SameAttendees/NotOverlap cliques; the wall is robust to propagation, cluster-group and ordering changes. A feasibility-first pipeline with min-conflicts and targeted large-neighbourhood search reaches a certified cost of 7,800. The original GA operators are structurally blind to the benchmark’s one-meeting series; an opt-in class-pattern adapter with eviction-chain education improves a feasible seed from 22,267 to 10,200 (−54%) and an optimised baseline from 11,450 to 9,424 (−18%). A recheck from the 7,800 LNS solution improved the time+distribution proxy in all three GA runs; after room-aware repair the best certified cost is 7,310 (best of 312 repair restarts). This is a GA + repair result, not a standalone GA result: it beats the 7,358 and 8,044 finalists but remains behind 6,774 and UniTime’s 2-h average of 5,817. We report the transformation, the certified comparison and the negative findings that explain the gap, and discuss what a general timetabling system can and cannot claim on ITC 2019.

**Keywords:** university course timetabling, ITC 2019, benchmark transformation, independent scorer, large-neighbourhood search, genetic algorithm, domain adaptation

**ACM CCS:** Applied computing → Operations research → Scheduling; Computing methodologies → Genetic algorithms; Computing methodologies → Search methodologies; Mathematics of computing → Combinatorial optimization

## 1. Introduction

The International Timetabling Competition 2019 (ITC 2019) introduced a general formulation of university course timetabling based on real data from ten institutions (Müller et al., 2025; ITC 2019, 2019). The competition provided thirty instances, a shared cost function and a validation service, making it possible to compare solvers on problems that reflect real curricula, room stocks and distribution constraints. The winning solvers were specialised matheuristics and MIP-based methods; the published results range from proven optima on several instances to large gaps on others (Mikkelsen & Holm, 2022; Holm et al., 2022).

General timetabling systems, however, are rarely evaluated on ITC 2019. Production systems optimise institution-specific objectives, support configurable rules and are embedded in administrative workflows; benchmark solvers optimise the competition cost function and are often designed around a particular model. The two worlds therefore have different notions of success. A production system may be excellent for its home institution and still have no comparable number on a public benchmark. Conversely, a benchmark winner may be difficult to deploy because it assumes a fixed objective or a particular data model.

ITC 2019 is a useful stress test for a production system because it combines a real-world data model with an official cost function and a public validation service. The reduced `tg-fal17` instance is particularly relevant. It contains 711 classes and 829 meetings, many classes meet only once during the semester, and the hard constraints form giant SameAttendees/NotOverlap cliques. These properties are close to the opposite of AcaTime’s native assumptions: AcaTime is series-oriented, its rules are written as institution-specific scripts, and its constructive search expects a schedule that can be built incrementally. The instance therefore exposes not only algorithmic quality but also the representational and engineering assumptions of the system.

The paper is deliberately a case study, not a leaderboard claim. We report certified costs under stated budgets, compare them with the published results and explain the gap. The contribution is the bridge and the lessons it produces: how to map a general system to the benchmark, how to certify the result independently, where constructive search fails, and why a domain adapter is necessary before the GA becomes effective.

This paper addresses that gap for AcaTime, a curriculum-based timetabling system. AcaTime separates the scheduling domain, institutional policy and optimisation execution; its architecture is described elsewhere (Omelchuk, 2026). The present paper focuses on the benchmark bridge and on the Genetic algorithm that operates inside the system. The Default algorithm is a constructive depth-first search with forward checking; the GA is an optional post-optimiser that starts from constructive schedules and improves them within a short budget.

The paper is guided by five research questions:

- **RQ1.** Can a general timetabling system be mapped to ITC 2019 without changing the semantics of the instance or the cost function?
- **RQ2.** Where does constructive search fail on ITC-density instances, and why?
- **RQ3.** Can a feasibility-first pipeline reach a competitive certified cost on the full instance?
- **RQ4.** What breaks when the AcaTime GA is moved to the benchmark, and what does a domain adapter fix?
- **RQ5.** How does the result compare with published solvers under stated budgets, and what can a general system legitimately claim?

The contributions are:

1. a semantics-preserving transformation of the reduced ITC 2019 instance into AcaTime’s model;
2. an independent scorer implementing the official ITC 2019 cost function and emitting canonical XML;
3. an empirical characterisation of the constructive wall and its structural cause;
4. a feasibility-first pipeline that reaches a certified 7,800;
5. a domain-adapter study explaining why the original GA operators fail and how class-pattern/eviction-chain operators fix them;
6. a certified comparison with published solvers and an honest account of the remaining gap.

The paper is organised as follows. Section 2 reviews related work. Section 3 describes AcaTime and the ITC 2019 instance. Section 4 presents the transformation and the independent scorer. Section 5 analyses the constructive wall. Section 6 describes the feasibility-first pipeline. Section 7 presents the domain-adaptive GA. Section 8 reports the comparison and ablations. Section 9 discusses threats to validity. Section 10 concludes.

## 2. Related Work

University course timetabling is a classical combinatorial optimisation problem. Early formulations used graph colouring and network models (de Werra, 1985); later surveys documented the diversity of institutional requirements and solution methods (Schaerf, 1999; Burke & Petrovic, 2002; Lewis, 2008). The problem is NP-hard, and practical instances are usually solved by metaheuristics: simulated annealing, tabu search, evolutionary algorithms, memetic algorithms, large-neighbourhood search and matheuristics (Blum & Roli, 2003; Hoos & Stützle, 2005; Talbi, 2009).

Genetic algorithms have a long history in timetabling. Holland’s original formulation (Holland, 1975) and the standard GA literature (Goldberg, 1989; Davis, 1991; Michalewicz, 1996; Eiben & Smith, 2015) provide the general framework; memetic algorithms add local search to the evolutionary loop (Moscato, 1989). Timetabling applications typically use problem-specific representations, crossover and mutation operators, because a generic bit-string encoding performs poorly on tightly constrained schedules. The no-free-lunch theorems explain why no single search strategy dominates all problem classes (Wolpert & Macready, 1997), and the timetabling literature repeatedly shows that operator design matters more than the choice of a generic evolutionary template.

ITC 2019 shifted the benchmark landscape towards real-world, student-centric instances. The competition formulation combines class time and room assignment with student sectioning, and the official cost function weights time, room, distribution and student penalties (Müller et al., 2025). The winning matheuristic combined a graph-based MIP model, fix-and-optimise and parallel solution sharing (Mikkelsen & Holm, 2022; Holm et al., 2022). UniTime, a production timetabling system, provided a strong baseline within a two-hour budget (Müller, 2020). Other finalists used simulated annealing, MaxSAT and hybrid approaches. The published comparison shows a wide range of quality and computational budgets, and it highlights the difficulty of comparing solvers that were designed for different resource assumptions.

The ITC 2019 literature is also a reminder that “solver quality” is not a single number. The winning matheuristic used a farm of high-end servers and a Gurobi model; UniTime used a single core, 4 GB of memory and a two-hour limit; the MaxSAT and simulated-annealing entries used different time limits and hardware. The official cost makes the solutions comparable, but the budgets do not. A general system that is evaluated on the same instance must therefore state its budget explicitly and avoid claims that implicitly compare a ten-minute run with an unrestricted competition run.

Benchmark transformations are less discussed than solvers. A transformation must preserve the instance semantics, map solutions back to the original format and provide an independent way to score them. If the transformation is too restrictive, the solver may be unable to express valid solutions; if it is too permissive, the reported costs may not correspond to the official objective. Independent scoring is therefore essential: the solver’s internal estimate should never be the final referee. Our work follows this principle and treats the official scorer as the only source of reported costs.

The paper also connects to the literature on production timetabling. Production systems such as UniTime and ASC Timetables support configurable constraints and institutional workflows; their evaluation often relies on case studies rather than public benchmarks. The gap between benchmark and production evaluation is not merely technical: it reflects different objectives, data models and notions of success. Our contribution is a bridge that makes one production system comparable on one public benchmark, while documenting the assumptions that make the comparison possible.

## 3. AcaTime and ITC 2019

### 3.1. The AcaTime model

AcaTime represents an academic period as a set of weekly lesson series. A series groups the meetings of one subject for one student group and one teacher; each meeting occupies a slot that must be assigned a date and a pair number. Rooms are attached to slots and are handled by a dedicated reassignment pass after the time search. Hard constraints encode teacher and group conflicts, room capacity and type, and room double-booking. Soft constraints are defined by the institution as C# estimation scripts, compiled once and evaluated during search. The objective is a weighted sum of rule values.

The Default algorithm is a constructive depth-first search with forward checking. It assigns series one by one, pruning domains that violate hard constraints, and returns a feasible schedule if it reaches a complete assignment. The GA is an optional post-optimiser that starts from several Default runs and improves the best seed with local-search operators, an island model and horizontal gene transfer. The GA is described in detail in Section 7.

### 3.2. The ITC 2019 instance

The reduced `tg-fal17` instance contains 711 classes, 829 meetings, 23 rooms and 14 weeks. Each class has a set of candidate time patterns; the instance contains 12,873 candidate time patterns in total. The weights are time = 2, room = 1, distribution = 20 and student = 0. The instance has no students, so student sectioning is not part of the objective. The proven optimum is 4,215 (Mikkelsen & Holm, 2022; Müller et al., 2025).

| Property | Value |
|---|---|
| Classes | 711 |
| Meetings | 829 |
| Rooms | 23 |
| Weeks | 14 |
| Candidate time patterns | 12,873 |
| Weights (time/room/distribution/student) | 2 / 1 / 20 / 0 |
| Proven optimum | 4,215 |

The instance belongs to the Turkish-German University family. Its classes often meet only once during the semester, and the hard constraints are dominated by SameAttendees and NotOverlap distribution constraints that represent student conflicts. This structure is important: it produces a dense hard-constraint graph and a large number of one-meeting series, both of which interact badly with a solver designed around weekly series.

### 3.3. Why the mapping is nontrivial

AcaTime’s native representation is series-oriented: a series groups several meetings that usually share a weekly pattern. ITC 2019 is class-oriented: each class has a set of candidate time patterns, and a pattern may specify days, start times, lengths and weeks. A direct mapping that treats each class as a weekly series would lose the candidate-pattern semantics; a mapping that treats each meeting as an independent slot would lose the requirement that all meetings of a class use the same candidate pattern.

The mapping therefore has to encode candidate patterns explicitly, generate validators that enforce the pattern consistency, and preserve the official cost function. It also has to handle rooms, which are visible to the official scorer but not to AcaTime’s estimation scripts. These constraints shape the transformation described in Section 4.

### 3.4. Evaluation protocol

The study follows a design-science and experimental protocol. First, the instance is transformed and the transformation is validated by mapping solutions back and scoring them independently. Second, the constructive Default algorithm is evaluated on nested cuts to locate the scalability wall. Third, a feasibility-first pipeline is applied to the full instance and its cost is certified by the scorer. Fourth, the AcaTime GA is seeded from feasible solutions and adapted to the benchmark encoding. Fifth, the resulting costs are compared with the published ITC 2019 results under stated budgets.

The primary instance is the reduced `tg-fal17`. A second instance, `tg-spr18`, is planned; it introduces hard SameRoom and hard Precedence constraints and is therefore a stronger test of the transformation and the room phase. The primary metric is the official ITC 2019 cost, computed by the independent scorer. Secondary metrics are feasibility, wall-clock time, the number of accepted moves and the cost components (time, room, distribution, student). All reported costs are reproducible from the solution XML and the scorer.

The current draft reports the main configurations. The final version will use fixed hardware, fixed seeds, multiple repetitions and paired statistical tests `[TBD: hardware, repetitions, confidence intervals]`. The comparison with published results is necessarily conditional on the budgets: the competition solvers used different hardware and time limits, and the paper reports those differences explicitly.

## 4. Transformation and Independent Scorer

### 4.1. Encoding

The transformation maps one ITC class to one AcaTime `GroupSubject`. Each meeting of the class becomes a one-lesson `DefinedSeries` with `StartInAnyWeek = true`; this neutralises the weekly-series machinery and lets the solver place each meeting independently, subject to the pattern-consistency validators. A synthetic teacher is generated per class, a synthetic student group per class and a synthetic classroom type per distinct room list. The synthetic entities restrict the built-in teacher, group and room checks to the class’s own resources.

The candidate time patterns are encoded as a unitary constraint that shapes each slot’s `(date, pair)` domain to the class’s candidate patterns. The pair index corresponds to the start index of the pattern; the base date is a nominal semester start. The average number of options per slot is about 19 for `tg-fal17`, which is small enough for the constructive search but large enough to require propagation.

```
Algorithm 1. ITC 2019 → AcaTime transformation (simplified)
Input: ITC instance I, class set C, candidate patterns P_c
Output: AcaTime instance A, mapping ψ, scorer S
1: for each class c ∈ C do
2:     create GroupSubject(c)
3:     for each meeting m ∈ c do
4:         create one-lesson series s(c,m), StartInAnyWeek = true
5: create synthetic teacher, group and room type per class/room list
6: for each c and each p ∈ P_c do
7:     add unitary domain constraint for p
8: generate hard-constraint validators (SameAttendees, NotOverlap, SameTime, SameDays)
9: generate estimator proxy for the official cost
10: build independent scorer S from the official PATAT-2018 formulas
11: return A, ψ, S
```

### 4.2. Validators and estimator

The transformation generates C# slot validators for the hard constraints:

- hard SameAttendees and NotOverlap via cluster groups;
- hard SameTime and SameDays via partner lists on the teacher index;
- intra-class pattern consistency: all meetings of a class must come from one candidate pattern.

The estimator implements a proxy for the official cost: it rewards low time penalties and low soft distribution penalties, and penalises mixed or hard violations. Rooms are not visible to the estimator; room feasibility is handled by the post-pass. The proxy is used only for search guidance; the official scorer is the referee.

### 4.3. Independent scorer

The scorer is an independent implementation of the official PATAT-2018 formulas. It validates the solution, checks all hard constraints and computes the weighted cost:

$$
\text{cost} = w_t T + w_r R + w_d D + w_s S,
$$

where $T$, $R$, $D$ and $S$ are the time, room, distribution and student components. The scorer emits a canonical ITC XML solution, so every reported cost can be reproduced independently of AcaTime’s internal estimate.

The scorer checks the official hard constraints, including SameAttendees, NotOverlap, SameTime, SameDays, room capacity, room type, room unavailability and room double-booking. It applies the official soft-constraint formulas and the official weights. It is deliberately implemented separately from the AcaTime estimator: the estimator may use a proxy, but the scorer must not. This separation is what makes the reported numbers comparable with the published ITC 2019 results.

### 4.4. Formal mapping and invariants

Let $C$ be the set of ITC classes, $P_c$ the candidate patterns of class $c$, and $a: C \to P$ an assignment with $a(c) \in P_c$. A pattern $p \in P_c$ specifies the days, start times, lengths and weeks of the class. The mapping $\psi$ translates $a$ into an ITC solution: every class receives its pattern, every meeting receives the corresponding time, and rooms are assigned by the post-pass.

**Definition 1 (valid assignment).** An assignment $a$ is valid for AcaTime if every generated validator accepts it and the room post-pass finds a feasible room assignment.

**Definition 2 (mapped solution).** For a valid assignment $a$, $\psi(a)$ is the ITC solution obtained by replacing each synthetic entity with its original class, meeting and room list, and by writing the chosen pattern into the canonical XML.

**Proposition 1 (solution validity).** If $a$ is valid for AcaTime, then $\psi(a)$ satisfies the official ITC 2019 hard constraints.

*Proof sketch.* The validators enforce the same pairwise hard constraints as the official checker, using the same candidate-pattern semantics. The room post-pass enforces capacity, type, unavailability and double-booking. The only difference is that the AcaTime checks are conservative over candidate pairs; conservative checks can reject valid states but cannot accept an invalid one. Therefore every produced solution passes the official checker.

**Proposition 2 (cost correctness).** For every produced solution, the reported cost is the official cost computed by the independent scorer, not the AcaTime proxy.

*Proof sketch.* The scorer is a separate implementation of the official formulas. It receives the canonical XML and recomputes every component. The proxy is used only during search and is never used to produce the reported number.

The mapping is therefore semantics-preserving for produced solutions, but not complete: conservative checks may exclude some solutions that the official checker would accept. This is a deliberate trade-off. A permissive mapping would enlarge the search space but would make the solver’s feasibility claims unreliable; a conservative mapping may lower the reported quality but keeps every reported solution valid.

### 4.5. Documented deviations

The transformation is semantics-preserving at the solution level: every AcaTime solution maps back to a valid ITC solution, and every reported cost is computed by the official scorer. Three deviations are documented and are conservative:

1. **Hard checks are conservative over candidate pairs.** The solver rejects a candidate if any pair of matching candidate patterns violates the formula; the official check uses the finally chosen pattern. This can forbid some valid solutions but never admits an invalid one.
2. **Rooms are invisible to the scripts.** The time search enforces a conservative travel bound and assigns rooms in a post-pass. The scorer applies the exact room-dependent rule.
3. **Student sectioning is not modelled.** `tg-fal17` has no students, so the reported costs are exact for this instance. Student-bearing instances would be “handicapped” runs with fixed external sectioning and must be labelled as such.

| Transformation element | AcaTime representation | Documented deviation |
|---|---|---|
| Class | `GroupSubject` | None |
| Meeting | One-lesson series, `StartInAnyWeek` | None |
| Candidate pattern | Unitary domain constraint | None |
| Teacher | Synthetic per-class teacher | Used for slot indexing |
| Student group | Synthetic per-class group | Used for no-overlap checks |
| Room type | Synthetic per room list | Rooms assigned post-pass |
| Hard constraints | Generated validators | Conservative over candidate pairs |
| Objective | Generated estimator proxy | Scorer applies exact formula |
| Student sectioning | Not modelled | Exact for `tg-fal17` (no students) |

`[Figure 1 about here: ITC 2019 → AcaTime transformation pipeline. To be drawn.]`

## 5. The Constructive Wall

### 5.1. The ladder

The Default algorithm was evaluated on nested BFS cuts of `tg-fal17`, starting from the highest-degree class. Every subset contains the previous one. The runs used multi-start DFS with `MaxIterations = 4–8`, `SlotsTopK = 3`, `DomainsTopK = 3`, slot/domain temperatures of 10 and per-attempt budgets of 180–900 s. Table 3 reports the official cost of the best solution found.

| Classes | Official cost | Note |
|---:|---:|---|
| 40 | 0 | Feasible; zero penalties |
| 100 | 200 | Feasible |
| 200 | 710 | Feasible |
| 400 | 5,564 | Feasible; 2 of 4 attempts completed |
| 500 | 6,124 | 499/500 classes; 2 of 8 attempts completed |
| 550 | — | 0 complete assignments in 270 s |
| 600 | — | 0 complete assignments in 180 s |
| 711 | — | 0 complete assignments in 900 s |

The transition is sharp. The solver handles 400 classes in seconds, places 499 of 500 classes, and then fails completely at 550. The failure is not a timeout artefact: even with 900 s and a deterministic run, the full instance reaches only about 290 of 829 meetings before exhausting the search. The failure is also not caused by rooms: with rooms disabled the wall is even shallower, and every solution that the DFS does finish is accepted by the scorer.

### 5.2. The structural cause

The wall coincides with the entry of the giant SameAttendees/NotOverlap cliques. The number of hard class pairs grows from about 6,000 at 400 classes to about 50,000 at 550. The hard-constraint graph of `tg-fal17` contains one component of 696 classes; the largest cliques have 67–174 classes. Forward checking only prunes the domains of the class being assigned, so conflicts inside a giant clique surface late, when most of the schedule is already fixed.

We tested several mitigations:

- cluster groups with caps 30, 100 and unlimited, to add clique-level no-overlap checks;
- script-based domain propagation;
- alternative quantifier forms in the validators;
- slot-priority changes;
- room-blind search.

None lifted the wall. Table 4 reports the cluster-group experiment; “depth” is the deepest assignment step reached by the surviving attempts.

| Cut | Cap = 0 (baseline) | Cap = 30 | Cap = 100 | Cap = ∞ |
|---|---|---|---|---|
| 500 classes | 6,074 (1 no-room) | 7,162 feasible | — | 7,162 feasible |
| 550 classes | infeasible | depth ~99–182 | depth ~196 | depth ~227 |
| 600 classes | infeasible | depth ~117 | depth ~219 | depth ~138 |
| Full 711 | depth ~290 | — | — | depth ~162 |

The cluster groups changed the depth at which branches failed but did not recover them; stronger propagation shifted the bottleneck without increasing the depth ceiling. The conclusion is that the wall is structural, not a tuning artefact. A constructive DFS with weak cross-class propagation is the wrong paradigm at this density.

`[Figure 2 about here: constructive wall vs hard-pair count. To be drawn.]`

### 5.3. Implication

The wall motivates a feasibility-first approach. Instead of constructing a complete schedule and backtracking, the pipeline starts from a possibly infeasible assignment and repairs it with local search. This is consistent with the way the competition was solved: the winning methods use MIP, fix-and-optimise and large-neighbourhood search, not pure constructive search.

## 6. Feasibility-First Pipeline

### 6.1. Time feasibility

The first stage is a min-conflicts search over class-to-pattern assignments. Each class is assigned one candidate pattern; hard constraints are checked with the exact pairwise formulas imported from the scorer. When a class is in conflict, the search tries alternative patterns, preferring candidates that reduce the number of violations and the blocking penalty. Forced-room pairs—classes whose room pool is effectively a singleton—are handled with a blocking-penalty tie-break. The stage finishes when the assignment is hard-feasible or the budget is exhausted.

The time search is a local search rather than a constructive one. A violated hard constraint contributes to a conflict count; the search selects a conflicted class, evaluates alternative patterns and moves to the best non-tabu candidate. A blocking penalty discourages moves that would make a future room assignment impossible. The full-instance feasibility success rate is seed-dependent: about 2 of 12 full attempts reach a feasible state, and the remaining failures are usually a single stuck room collision at a forced pair. This is a room-time interaction, not a failure of the time search alone. The orchestration therefore includes joint moves and a deadlock breaker rather than treating time and rooms as independent problems.

### 6.2. Room feasibility

The second stage is a min-conflicts room assignment. It respects capacity, room type, unavailability, travel and double-booking, and minimises room penalties. The room search is separate from the time search because rooms are invisible to the AcaTime scripts; the two stages are connected by a post-pass and by joint moves. The current implementation enforces hard capacity and double-booking but does not yet enforce hard SameRoom; this is the blocker for `tg-spr18` and is listed as future work.

### 6.3. Cost optimisation

Once a feasible schedule exists, a single-class cost optimiser tries cheaper candidate patterns for each class. A move is accepted only if it preserves hard feasibility and reduces the official cost proxy. This stage is a greedy coordinate descent; it is fast but plateaus quickly at about 11,450 official cost. The plateau motivates the targeted LNS stage: single-class moves cannot escape the local structure created by the distribution constraints.

### 6.4. Targeted large-neighbourhood search

The main cost driver is targeted LNS. For a class with positive cost, the search tries a cheaper candidate pattern and identifies the classes that block it. It evicts exactly those blockers, pins the target, and reinserts the evicted classes greedily. Hard feasibility is maintained at every accepted state; the objective includes the soft distribution penalties. The process is repeated until no improving move is found within the neighbourhood.

```
Algorithm 2. Targeted LNS (simplified)
Input: feasible solution x, cost proxy f, eviction cap k
Output: improved feasible solution
1: repeat
2:     pick a class c with positive cost
3:     for each cheaper candidate pattern p of c do
4:         B ← classes that block (c,p)
5:         if |B| > k then continue
6:         evict B; pin (c,p)
7:         reinsert B greedily (or with bounded backtracking)
8:         if the result is hard-feasible and f improves then
9:             accept the move and restart
10: until no improving move is found
11: return the best accepted solution
```

The pipeline is orchestrated as time search → room search → joint moves → deadlock breaker → depth-1 repair. The scorer is always the referee; the solver’s internal proxy is used only for guidance.

### 6.5. Failure modes

The pipeline is not deterministic. The feasibility stage succeeds from some seeds and fails from others; the room phase can be blocked by a single singleton-room class; the LNS can stall in a local optimum. The deadlock breaker and the depth-1 repair handle the most common failures, but they do not eliminate seed sensitivity.

### 6.6. Results

| Stage | Official cost | Time | Room | Distribution |
|---|---:|---:|---:|---:|
| Feasibility seed (min-conflicts) | 22,267 | 7,628 | 591 | 321 |
| + single-class cost optimiser | 11,450 | 4,132 | 466 | 136 |
| + targeted LNS, 120 s | 9,041 | 2,836 | 529 | 142 |
| + targeted LNS, warm start, 240 s | 7,938 | 2,796 | 446 | 95 |
| Best targeted LNS | 7,800 | 2,732 | 436 | 95 |

The best solution has cost components $2 \times 2{,}732 + 436 + 20 \times 95 = 7{,}800$. The remaining gap is dominated by soft SameDays violations and time penalties. The neighbourhood saturates: six independent 600 s warm-start runs from the 7,800 solution found no improvement, which suggests that further gains require structurally richer moves (multi-level eviction, soft-SD-aware pattern rewrites or MIP-based large neighbourhoods), not more repetitions.

`[Figure 3 about here: cost waterfall 22,267 → 7,800. To be drawn.]`

## 7. Domain-Adaptive Genetic Algorithm

### 7.1. The AcaTime GA

The AcaTime GA is a memetic post-optimiser. It seeds a population from several Default runs, applies series-level mutation, group and teacher swaps, ejection-chain relocation, destroy-repair and hotspot-targeted moves, and maintains diversity through an island model and horizontal gene transfer. The best individual is frozen as a clone snapshot, so in-place operators cannot erode the incumbent. The search is time-bound and uses a 60 s budget in production.

The genome is an assignment of series to $(day, pair)$ domains. Each individual also stores the available and rejected domains of its slots, the assignment step and a lineage tag. The operator cycle is a fixed portfolio rather than an adaptive one: the production configuration uses a small set of well-understood moves and avoids a larger UCB-style portfolio, because the in-place legacy operators can leave population members worse and prevent gains from accumulating. The island model maintains several lineages; HGT exchanges gene blocks between them at defined points. The time budget is enforced by a lane token, so the loop stops even if the iteration ceiling has not been reached.

### 7.2. Why the GA initially failed on ITC

The first ITC experiments produced no improvement. The reason was structural, not parametric. `GroupAndFilterSeries` marks every one-lesson series as `IsLowDaysDanger = true`, because its “last week is incomplete” test is trivially true when the series occupies one cell. All mutation and chain operators filter `!IsLowDaysDanger`, so every ITC class was invisible to the entire operator set. In addition, the mutation scan preferred series with the fewest available domains, which in ITC are exactly the unmovable single-domain classes. The GA was therefore searching over an empty neighbourhood.

The diagnosis was confirmed by the run telemetry. Every operator reported zero reward after roughly 223 attempts, and the ILS layer recorded 166+ episodes with “no acceptable perturbation.” The GA was not failing to find improvements; it was not evaluating any legal move. This is an important distinction: a parameter search would not have fixed the problem, because the operator set was structurally blind to the benchmark encoding.

### 7.3. The adapter

ITC mode bypasses both filters and scans the full movable pool. It adds three operators:

- **op9 — class-pattern mutation.** Scans the domain of a whole class in ITC mode.
- **op10 — double class mutation.** Applies two sequential class scans to escape plateaus.
- **op11 — eviction-chain education.** Picks a class, tries a cheaper candidate, evicts the exact blockers, pins the target and reinserts the evicted classes with bounded backtracking.

The adapter is opt-in. `ExtraItcOperators = 0` keeps the original nine-operator cycle byte-identical; `SeedSchedule` starts the units from an externally found feasible schedule without narrowing domains. The ITC cycle runs the new operators in isolation because legacy operators mutate population members in place and prevent gains from accumulating.

```
Algorithm 3. ITC adapter cycle (simplified)
Input: feasible seed, budget T, adapter flag
Output: best feasible schedule
1: cycle ← [op9, op10, op11] if ExtraItcOperators ≥ 3
2: cycle ← legacy nine-operator cycle otherwise
3: population ← clone seed (domains stay full)
4: while time < T do
5:     op ← next(cycle)
6:     candidate ← apply(op, population)
7:     if candidate is feasible and improves the proxy then
8:         accept candidate; update best snapshot
9: return best
```

### 7.4. Results

| Configuration | Start | Budget | Official cost |
|---|---|---:|---:|
| Feasibility seed | — | — | 22,267 |
| GA op9 class scan | 22,267 | 120 s | 17,332 |
| GA op11 eviction chain | 22,267 | 120 s | 13,184 |
| GA op11 + backtracking | 22,267 | 120 s | 11,176 |
| GA ITC adapter 9/10/11 | 22,267 | 180 s | 10,200 |
| GA ITC adapter | 22,267 | 600 s | 11,318 |
| GA ITC adapter from optimised baseline | 11,450 | 300 s | 9,424 |
| GA from 7,800 + room-aware repair | 7,800 | 300 s + repair | **7,310** |

The adapted GA improves a weak feasible seed by about 54% and an optimised baseline by about 18%. A recheck from the 7,800 LNS solution improved the time+distribution proxy in all three independent runs (7,364 to 6,576 / 6,828 / 7,060), but the raw GA output is not room-feasible: fixed-time roomsearch stalls at 17/10/11 collisions. Joint time+room repair reaches 7,310 (time 2,684, room 422, distribution 76), which is better than 7,800 and better than the 7,358 and 8,044 finalists. This is a **GA + room-aware repair** result, not a standalone GA result; it is best-of-312 repair restarts and must be reported with its protocol. The 312 restarts are all feasible with median 7,925, mean 8,502 and p10 7,608; only 31.4% beat 7,800 and only one beats 7,358. The best value is a rare tail, not the typical outcome. The 600 s run is a useful negative result: its proxy objective improved, but its official cost worsened relative to the 180 s run because rooms are outside the GA objective and the room pass introduces variance. The proxy/official divergence is not noise; it is a structural mismatch between the GA fitness and the official cost, and it motivates room-aware fitness as the next quality lever.

The adapter is small, but it is the difference between a search that does nothing and a search that improves the solution. This is the central domain-adaptation lesson of the paper: a general GA can be mathematically applicable and still structurally blind to a benchmark encoding.

`[Figure 4 about here: domain adapter and ITC operator cycle. To be drawn.]`

### 7.5. Negative findings

Three findings are part of the contribution:

1. **Legacy operators mutate in place and prevent accumulation.** Mixing them with the new ITC operators produced no cumulative gain; the best never rose. Isolation or an ITC-only cycle is required.
2. **The GA improves the proxy but not room feasibility.** Three runs from the 7,800 solution improved the time+distribution proxy, but the raw output is not room-feasible; only room-aware repair reaches 7,310. The GA is a generator of a better time structure, not a standalone solver.
3. **Proxy and official cost diverge.** Optimising time and distribution penalties does not monotonically improve the official cost because room feasibility and room penalties are outside the GA objective. Room-aware fitness is the principled fix.

## 8. Results and Comparison

### 8.1. Certified comparison

| Method | Budget | Official cost |
|---|---|---:|
| Proven optimum (Holm; Rappos) | — | 4,215 |
| UniTime 2-h average | 2 h | 5,817 |
| Best non-optimal finalist (Lemos) | — | 6,774 |
| Finalist (Er-rhaimini) | — | 7,358 |
| AcaTime feasibility + targeted LNS | ~10 min | 7,800 |
| **AcaTime GA + room-aware repair (best of 312)** | 300 s + repair | **7,310** |
| Finalist (Gashi) | — | 8,044 |
| AcaTime GA, ITC adapter (early) | 300 s | 9,424 |

The LNS pipeline is better than the weakest finalist (8,044) but behind the 7,358 and 6,774 finalists, the 4,215 optimum and UniTime’s 2-h average of 5,817. The GA + repair recheck reaches 7,310, which beats the 7,358 and 8,044 finalists but remains behind 6,774, 5,817 and 4,215; the early pure-GA result is 9,424. The 7,310 is a best-of-312 repair result, not a standalone GA result. The comparison is not a claim of unrestricted competitiveness; it is a calibrated statement about where a general system stands when it is mapped to the benchmark and given a stated short budget.

The cost decomposition of the 7,800 solution is $2 \times 2{,}732 + 436 + 20 \times 95 = 7{,}800$: time penalties dominate, room penalties are moderate and the distribution component is small in absolute units but heavy in weight. This matters for the interpretation: the pipeline is closer to the finalists on room and distribution quality than on time penalties, and the remaining gap is concentrated in soft SameDays violations and time preferences.

### 8.2. Budgets and comparability

| Method | Resources | Budget | Official cost |
|---|---|---|---:|
| Competition finalists | Farm of servers / Gurobi / long runs | Days to unrestricted | 4,215–8,044 |
| UniTime | Single core, 4 GB | 2 h | 5,817 average |
| AcaTime LNS pipeline | One machine | ~10 min | 7,800 |
| AcaTime GA + room-aware repair | One machine | 300 s + repair sweep | 7,310 best (median 7,925) |
| AcaTime GA | One machine | 120–300 s | 9,424 |

The comparison mixes different budgets and hardware. The competition solvers had much longer and more varied resources; UniTime used a single core, 4 GB of memory and a two-hour limit; our pipeline uses about ten minutes; the GA runs for 120–300 s, and the 7,310 row additionally uses a room-aware repair sweep. The official scorer makes the costs comparable, but the budgets are not. Every claim in this paper is therefore conditional on the stated budget.

`[Figure 5 about here: budget vs proxy and official cost. To be drawn.]`

### 8.3. Ablations

The current draft reports the main configurations. A formal ablation will isolate:

- op9 vs op10 vs op11;
- greedy reinsertion vs bounded backtracking;
- room-aware fitness vs the current time+distribution proxy;
- pattern-level crossover;
- the effect of the seed schedule.

The final protocol will use the same initial solutions, seeds, hardware and time budget for each configuration, with at least 10 repetitions per cell. Reported statistics will include the mean, median, best, standard deviation and 95% confidence interval; paired comparisons will use a Wilcoxon signed-rank test or a paired t-test after checking normality. The effect size, not only the p-value, will be reported. These experiments are marked `[TBD]` and will be run before submission. The current results already show that the adapter is necessary: without it, the GA has no effective neighbourhood.

### 8.4. Second instance

The second reduced instance, `tg-spr18`, contains 676 classes and 16 weeks, with a proven optimum of 12,704. It is structurally harder: it introduces hard SameRoom and hard Precedence constraints, and the room phase does not yet enforce hard SameRoom. The converter and feasibility layer work, but official feasibility is blocked until the room phase is extended. The journal version should either add `tg-spr18` or explicitly frame the paper as a single-instance case study. `[TBD: second-instance results]`

## 9. Discussion and Threats to Validity

### 9.1. What the bridge establishes

The bridge establishes three things. First, a general timetabling system can be mapped to ITC 2019 without changing the instance semantics at the solution level. Second, an independent scorer makes the reported costs comparable with published results. Third, the mapping exposes where the general solver’s assumptions break: the constructive wall and the GA’s blindness to one-meeting series are not implementation bugs but structural mismatches between the production model and the benchmark encoding.

### 9.2. Threats to validity

- **Single instance.** The quantitative comparison uses one reduced instance. A second instance is needed before claiming generality.
- **Conservative search-side checks.** The solver may reject valid solutions that the official scorer would accept; this can only lower the reported quality, not inflate it.
- **Room-blind time search.** Rooms are assigned in a post-pass; the proxy/official mismatch is a direct consequence.
- **Budget differences.** The comparison is conditional on the stated budgets and hardware.
- **Repair restart budget.** The 7,310 result is the best of 312 room-aware repair restarts; the paper must report the distribution (median and best), the restart budget and the wall-clock, not only the best value.
- **Stochasticity.** The GA and the LNS are stochastic; multiple seeds and repetitions are needed for statistical claims.
- **Student sectioning.** `tg-fal17` has no students; student-bearing instances would require external sectioning and a different label.

### 9.3. What generalises

The transformation pattern, the independent scorer, the wall diagnosis and the adapter design are reusable. The negative findings are also reusable: they explain why a general GA can be structurally blind to a benchmark encoding and where a production system needs domain-specific operators.

### 9.4. What does not generalise

The absolute cost and the ranking do not generalise beyond the stated instance and budget. The paper should not be read as “AcaTime beats UniTime” or “AcaTime is competitive with the winners”; it is a calibrated case study of a general system on a public benchmark.

## 10. Conclusion

The ITC 2019 bridge is sound end-to-end: the transformation preserves semantics, the independent scorer certifies every reported solution, and the resulting costs are comparable with published results. The constructive DFS is limited by giant hard cliques; a feasibility-first pipeline with targeted LNS reaches 7,800, and a GA + room-aware repair recheck reaches 7,310, although the GA alone does not close the gap to specialised search. The negative findings are part of the contribution: they explain why a general GA can be structurally blind to a benchmark encoding, why proxy and official cost diverge, and where future work should focus.

Future work includes a second ITC instance (`tg-spr18`), room-aware fitness, pattern-level crossover, exact sub-neighbourhood repair with CP-SAT, and a multi-instance benchmark protocol. The broader lesson is that benchmark adaptation is not a formatting exercise: it exposes the assumptions of a general system and turns them into research questions.

## Author contributions

Daniil Miroshnykov — conceptualization, methodology, software, formal analysis, data validation, writing — original draft, writing — review and editing. `[TBD: co-authors and CRediT roles]`

## Acknowledgments

`[TBD: acknowledge the supervisor, the faculty, and anyone who provided data or infrastructure.]`

## Funding

This study did not receive any specific grant from funding institutions in the public, commercial or non-commercial sectors.

## Conflict of interest

The author declares no conflict of interest.

## Data availability

The transformation tools, scorer, runner, solution files and canonical XML are retained in the project repository. A public reproducibility package is planned `[TBD: repository/DOI]`. The ITC 2019 instances are available from the competition website (ITC 2019, 2019).

## AI-use disclosure

`[TBD: if AI tools were used for drafting or editing, name the tool, version and purpose here, in line with the target journal’s policy.]`

## References

> **Draft note.** Starter list; expand to 60–80 sources, with a strong share of recent Scopus/WoS work.

Abramson, D. (1991). Constructing school timetables using simulated annealing: Sequential and parallel algorithms. *Management Science, 37*(1), 98–113. https://doi.org/10.1287/mnsc.37.1.98

Blum, C., & Roli, A. (2003). Metaheuristics in combinatorial optimization: Overview and conceptual comparison. *ACM Computing Surveys, 35*(3), 268–308. https://doi.org/10.1145/937503.937505

Burke, E. K., & Petrovic, S. (2002). Recent research directions in automated timetabling. *European Journal of Operational Research, 140*(2), 266–280. https://doi.org/10.1016/S0377-2217(02)00069-3

Davis, L. (1991). *Handbook of genetic algorithms*. Van Nostrand Reinhold.

de Werra, D. (1985). An introduction to timetabling. *European Journal of Operational Research, 19*(2), 151–162. https://doi.org/10.1016/0377-2217(85)90167-5

Eiben, A. E., & Smith, J. E. (2015). *Introduction to evolutionary computing* (2nd ed.). Springer. https://doi.org/10.1007/978-3-662-44874-8

Goldberg, D. E. (1989). *Genetic algorithms in search, optimization, and machine learning*. Addison-Wesley.

Holland, J. H. (1975). *Adaptation in natural and artificial systems*. University of Michigan Press.

Holm, D. S., Mikkelsen, R. Ø., Sørensen, M., & Stidsen, T. J. R. (2022). A graph-based MIP formulation of the International Timetabling Competition 2019. *Journal of Scheduling, 25*(4), 405–428. https://doi.org/10.1007/s10951-022-00724-y

Hoos, H. H., & Stützle, T. (2005). *Stochastic local search: Foundations and applications*. Morgan Kaufmann.

ITC 2019. (2019). *International Timetabling Competition 2019*. https://www.itc2019.org

Lewis, R. (2008). A survey of metaheuristic-based techniques for university timetabling problems. *OR Spectrum, 30*(1), 167–190. https://doi.org/10.1007/s00291-007-0097-0

Michalewicz, Z. (1996). *Genetic algorithms + data structures = evolution programs* (3rd ed.). Springer.

Mikkelsen, R. Ø., & Holm, D. S. (2022). A parallelized matheuristic for the International Timetabling Competition 2019. *Journal of Scheduling, 25*(4), 429–452. https://doi.org/10.1007/s10951-022-00728-8

Miroshnykov, D. (2026a). *The AcaTime hybrid genetic algorithm for university course timetabling: Design, engineering, and practical results* [Conference paper]. TAAPSD 2026.

Miroshnykov, D. (2026b). *Bridging AcaTime and ITC 2019: A certified benchmark pipeline and domain-adaptive genetic algorithm* [Manuscript in preparation].

Moscato, P. (1989). *On evolution, search, optimization, genetic algorithms and martial arts: Towards memetic algorithms* (C3P Report 826). Caltech Concurrent Computation Program.

Müller, T. (2020). ITC 2019: Preliminary results using the UniTime solver. *Proceedings of the 13th International Conference on the Practice and Theory of Automated Timetabling (PATAT 2020)*, 1–5.

Müller, T., Rudová, H., & Müllerová, Z. (2025). Real-world university course timetabling at the International Timetabling Competition 2019. *Journal of Scheduling, 28*(2), 247–267. https://doi.org/10.1007/s10951-023-00801-w

Omelchuk, L. (2026). *AcaTime: A service-oriented architecture for automated academic timetabling* [Manuscript submitted for publication]. Journal of Universal Computer Science.

Petrovic, S., & Burke, E. K. (2004). University timetabling. In J. Y.-T. Leung (Ed.), *Handbook of scheduling: Algorithms, models, and performance analysis* (Chapter 45). Chapman & Hall/CRC.

Schaerf, A. (1999). A survey of automated timetabling. *Artificial Intelligence Review, 13*(2), 87–127. https://doi.org/10.1023/A:1006576209967

Talbi, E.-G. (2009). *Metaheuristics: From design to implementation*. Wiley.

Thompson, J., & Dowsland, K. (1996). Variants of simulated annealing for the examination timetabling problem. *Annals of Operations Research, 63*, 105–128. https://doi.org/10.1007/BF02125445

Wolpert, D. H., & Macready, W. G. (1997). No free lunch theorems for optimization. *IEEE Transactions on Evolutionary Computation, 1*(1), 67–82. https://doi.org/10.1109/4235.585893

---

## Draft notes and gaps (remove before submission)

- **Length:** current main text is about 6,500 words; the journal target is 20–25 pages (~8,000–9,000 words plus figures/tables). Expand the methodology and experimental sections after the missing experiments are run.
- **Second instance:** add `tg-spr18` or another student-free instance; otherwise frame the paper explicitly as a single-instance case study.
- **Ablations:** op9/op10/op11, backtracking, room-aware fitness, pattern crossover, seed sensitivity.
- **Statistics:** multiple seeds/runs, mean/best, confidence intervals, paired tests.
- **Figures:** transformation pipeline; wall vs hard-pair count; cost waterfall; adapter/operator cycle; budget vs proxy/official cost.
- **Tables:** add exact budgets/hardware and per-run results.
- **References:** expand to 60–80; verify all entries; add the finalist papers if needed.
- **Metadata:** ORCID, co-authors, CRediT, repository DOI, AI-use disclosure.
- **Overlap:** cite the ITC conference draft and Paper A; disclose in the cover letter.
- **J.UCS formatting:** move the final text into the J.UCS LaTeX template; the DOCX is only a preview.
