# Paper A — build-versus-adopt evidence note

**Updated:** 2026-11-13
**Purpose:** a forward-looking comparison of AcaTime + GA versus adopting UniTime for the
faculty’s requirements.
**Status:** evidence note and draft argument, not manuscript text.

## Framing

This is **not** a historical defence of an installed system. AcaTime is the system under
evaluation; the question is whether the faculty should adopt a locally owned,
script-extensible system with an optional GA, or migrate to a comprehensive platform such
as UniTime.

The comparison is requirements-driven. It is not a claim that AcaTime is a better solver
than UniTime, and it does not rely on sunk cost, prior deployment, or “we already built
it.” AcaTime’s current adoption status is deliberately not used as evidence; the argument
would hold even if the system were being evaluated from scratch.

AcaTime is also not just a GUI around a solver. It is a locally designed timetabling
artifact: Triton data intake, curriculum-plan and weekly-series modelling, script/template
rule authoring, a manual editor and the GA are part of the same design. The comparison is
therefore system-versus-system, not only algorithm-versus-algorithm.

## Bottom line

UniTime is a strong alternative:

- mature and open source (Apache 2.0);
- supports curriculum-based timetabling, student scheduling, examinations and events;
- has a broad constraint catalogue;
- has stronger published ITC 2019 results.

AcaTime + GA is the better fit for **this faculty’s requirement profile**:

- native Triton Excel/ZIP curriculum-plan and workload intake;
- per-season C# rule scripts and templates, editable without a solver rebuild;
- a manual schedule editor in the same local workflow;
- in-house ownership and direct control of the roadmap;
- an optional 60 s post-optimiser with Default fallback.

The decisive costs are **recurring data migration** and **rule-change latency**, not
licensing or the absence of support. Performance establishes scientific credibility, not
superiority.

## The two-layer argument

The paper should argue at two levels, because “AcaTime + GA” is a platform decision and an
algorithmic decision.

### Platform layer: why AcaTime rather than UniTime

- Native Triton Excel/ZIP intake and local curriculum-plan semantics.
- Script/template rule authoring and the manual editor in the same workflow.
- In-house ownership and direct control over rule-change latency.
- Recurring migration/ETL and Java-extension costs avoided.
- Optional, reversible optimisation instead of a full platform migration.

### GA layer: why the GA inside AcaTime

- It improves the Default constructive schedule within a 60 s post-optimisation budget.
- It is rule-agnostic: exact cheap delta evaluation works with user-defined scripts.
- It preserves Default as a fallback and can be enabled per faculty or season.
- It is scientifically credible: ITC 2019 results are within the finalist range at a
  shorter budget than UniTime’s published 2-hour runs.

### Joint layer: why the combination

The platform makes local rule changes cheap; the GA exploits those rules efficiently.
Replacing AcaTime with UniTime would remove the platform-specific rule model that the GA
is designed around. Replacing the GA with a generic solver would not solve the exact
rule-evaluation and clone-consistency problems. The contribution is the co-design.

## Requirements that drive the decision

| Requirement | Why it matters | AcaTime + GA | UniTime adoption |
|---|---|---|---|
| R1. Triton Excel/ZIP intake | plans and workload are the source of truth each semester | native importer | XML ETL + ongoing synchronisation |
| R2. Local rule evolution | rules change by faculty and season | C# scripts and templates; no solver rebuild | catalogue; new semantics need Java |
| R3. Manual schedule workflow | schedulers edit and validate generated results | integrated AcaTime editor | replace or integrate with UniTime workflow |
| R4. Short post-optimisation | improve the Default schedule within 60 s | optional GA; Default fallback | configurable, but published ITC runs use 2 h |
| R5. Ownership and roadmap | who can change the system and how fast? | in-house team | Apache 2.0 + commercial services |
| R6. Scientific credibility | is the in-house solver defensible? | ITC finalist range at 600–900 s | stronger at 2 h |
| R7. Comprehensive scheduling | student sectioning, exams, events | out of scope | explicit strength |
| R8. Maturity and risk | a new system vs a mature platform | younger, smaller team | mature, broader deployment base |

The table is a qualitative design assessment, not a measured total-cost comparison.
R7 and R8 are where UniTime clearly wins. They are the honest trade-offs.

## Strongest arguments

### 1. Requirement fit, not feature parity

AcaTime is designed around the faculty’s data and rule workflow. UniTime is designed as a
comprehensive academic scheduling platform. The comparison should not be a feature
checklist, because AcaTime will lose on breadth. The relevant question is whether the
required workflows are native or require adaptation.

For this faculty, R1–R5 are binding. UniTime’s strengths in R6–R8 matter, but they do not
remove the recurring cost of R1–R3.

### 2. Rule-change latency and ownership

AcaTime’s soft rules are scripts:

- per-season C# scripts stored as rule definitions;
- compiled at runtime with Roslyn;
- supported by a script wizard and templates;
- editable without rebuilding the solver;
- used alongside the manual schedule editor.

UniTime’s solver constraints are implemented by Java classes. Existing distribution types
can be configured and registered through XML scripts, and the catalogue is broad. But a
genuinely new local constraint semantic requires a Java implementation, a build and a
deployment. At the limit, the institution either maintains a Java extension layer/fork or
commissions changes through commercial services.

The argument is not “UniTime cannot express a rule.” It is:

> “The issue is who can change the rule, how quickly, and at what maintenance cost when
> the local rule set evolves.”

That is a capability and total-cost-of-ownership argument, not a feature-count argument.

### 3. Migration is recurring

AcaTime’s documented intake is a ZIP archive of Triton Excel files: operative curriculum
plans and teacher workload distributions. The importer extracts programmes, disciplines,
groups/subgroups, hours, teachers and teacher–discipline links.

UniTime’s documented import path is a set of XML interfaces for academic sessions, rooms,
staff, course catalogue, curricula, course offerings, preferences and reservations.
There is no documented native Excel/ZIP intake.

Adoption would need:

- an ETL layer from Triton Excel/ZIP to UniTime XML;
- mapping of programmes, curricula, groups/subgroups, weekly series, rooms and workload;
- validation and error handling for incomplete or inconsistent source files;
- ongoing synchronisation as plans and rules change;
- parallel operation and training.

This is not a one-time file conversion. It is a second data pipeline with recurring
maintenance.

### 4. Support and ownership, accurately stated

UniTime 4.x is **Apache 2.0**, so licensing is not a barrier. Free e-mail support exists.
But the vendor’s service page positions installation, initial data load, solver tuning,
training, customisation, support contracts and custom reports as commercial services.

That is a legitimate support model, but it means:

- nontrivial customisations are paid services or internal Java work;
- the institution does not directly control the solver roadmap;
- AcaTime is maintained in-house by the team that understands the local data and rules;
- AcaTime’s scripts/templates reduce the amount of solver-level code needed for ordinary
  rule changes.

Do not say “UniTime has no support.” Say “support exists, but customisation and ownership
sit in a different place.”

Also acknowledge that in-house maintenance is not free. The argument is about **where**
maintenance sits and **how fast** local change can happen, not about zero cost.

### 5. Optional, reversible optimisation

The GA is an optional post-optimiser, not a replacement for the Default algorithm. The
institution can enable it per faculty or season and fall back to Default. That is a
lower-risk path than a platform migration and gives the faculty a way to evaluate the
system incrementally.

This matters for a platform decision: the comparison is not only “which system is
better?” but “which change can be introduced with bounded risk?”

### 6. Performance establishes credibility

The ITC results answer: “Is the in-house system scientifically credible?”

They show:

- `tg-fal17`: 6,889 chained, 6,919/6,930 independent 600 s;
- `tg-spr18`: 22,180;
- `tg-fal17` is 1.7% above the best non-optimal finalist;
- `tg-spr18` is 1.09× UniTime’s average.

They do **not** show:

- that AcaTime is better than UniTime;
- that the budgets are equal;
- that the hardware is equal;
- that AcaTime would win on a production instance.

UniTime’s published ITC 2019 results are stronger: 5,817/6,644 on `tg-fal17` and
16,140/20,418 on `tg-spr18`, with a 2-hour budget and different hardware. Paper A should
say that plainly. The correct claim is: “AcaTime is credible and within the finalist range
at a shorter budget, not superior.”

For the build-versus-adopt decision, this rules out the “home-built system is a toy”
objection. It does not establish platform superiority.

### 7. The scientific contribution is the co-design

The paper is not “we built a better timetabling platform.” It is a design-science study
of how to combine:

- a local data and rule model;
- an optional GA;
- exact cheap delta evaluation for arbitrary rule scripts;
- copy-on-write state and clone-consistent search.

That engineering contribution would not be tested by adopting UniTime; it would become a
different integration study. The ITC results show that the resulting system is not a toy;
the faculty-scale validation shows that it improves the faculty’s Default schedules.

## Options considered

1. **Keep Default only.** Lowest risk, but no post-optimisation and no answer to the
   research question.
2. **Replace AcaTime with UniTime.** Strong comprehensive platform, but a migration: XML
   ETL, local rule mapping, parallel operation, training and external customisation
   dependency.
3. **Use UniTime as an external solver.** Requires transforming the AcaTime season and
   rules to UniTime on every run, then transforming the solution back. The local scripts
   would not be the objective; the ITC bridge already demonstrates the cost of a
   semantically faithful mapping.
4. **Embed a generic GA library.** The GA loop is not the hard part; exact evaluation of
   user-defined rules and clone-consistent state are. A library would still need the same
   domain model, evaluator, integration and validation.
5. **AcaTime + optional GA.** Native data/rules/workflow, in-house ownership, Default
   fallback, and a bounded deployment path.

The paper chooses option 5 for this requirement profile.

## Why not simply adapt UniTime?

There are two forms of adaptation:

- **External adapter:** transform the faculty season and rules into UniTime, solve, and
  transform back. That means maintaining two models and a semantic mapping on every run;
  the local scripts are not the objective UniTime optimises.
- **Fork/extension:** implement local semantics as Java constraints and maintain a
  build/deploy path. This is technically possible, but it turns the institution into a
  maintainer of a Java extension layer and depends on commercial services or internal
  Java capacity for nontrivial changes.

Neither is a drop-in replacement. Both change the maintenance and ownership model.

## Why not use a generic GA library?

The hard part of this system is not the genetic loop. It is:

- evaluating arbitrary user rule scripts exactly;
- decomposing rule values into cell contributions;
- verifying the decomposition at runtime with fallback;
- cloning state consistently across candidate moves;
- keeping the search within a 60 s budget.

A generic GA library would still require all of that domain-specific engineering. The GA
operators are not the differentiator; the evaluation and state-management layer is.

## What performance does and does not prove

| The ITC results show | The ITC results do not show |
|---|---|
| the transformation and scorer are correct | that AcaTime is better than UniTime |
| the GA generalises beyond the faculty data | that budgets or hardware are comparable |
| the system is within the finalist range | that it would win on a production instance |
| the in-house system is not a toy | that the platform choice is settled by performance |

Use performance as a credibility threshold. Do not use it as the reason to choose
AcaTime.

## When UniTime would be the better choice

UniTime is preferable when:

- the institution needs comprehensive student sectioning, examinations and event
  management in one platform;
- the local rule set is stable or close to UniTime’s catalogue;
- the institution has a Java team or a budget for commercial customisation and support;
- benchmark-optimal solver quality matters more than local rule-change latency;
- a system replacement and parallel operation are acceptable.

AcaTime is preferable when:

- Triton Excel/ZIP plans and local rules are the source of truth;
- rules change frequently and domain experts need to edit them;
- the manual editor and local workflow must remain intact;
- the institution wants an incremental, reversible optimisation layer;
- the team can own the code and the roadmap.

This is a context-dependent engineering decision, not a claim that one system is
universally better.

## Reviewer questions and answers

**“Why not just use UniTime?”**
Because the requirements are not only solver quality. For this faculty, the binding
requirements are Triton data intake, local rule evolution, the manual editor and in-house
control. UniTime is stronger on comprehensive scheduling and benchmark quality, but
adopting it would be a migration with recurring ETL and Java customisation costs.

**“Why was AcaTime built rather than UniTime adopted in the first place?”**
We do not use the original history as evidence, and the paper does not rely on sunk cost.
The design is justified ex ante by the requirement profile: local data intake, rule
scripts/templates, manual workflow and in-house ownership. AcaTime is the artifact under
evaluation; the paper asks whether this design is a credible alternative, not whether a
past decision can be defended.

**“But UniTime is free and open source, isn’t it?”**
Yes, UniTime 4.x is Apache 2.0; licensing is not the issue. The costs are integration,
data mapping, training, customisation and support. The vendor offers free e-mail support
and commercial services; nontrivial changes are paid or internal Java work.

**“Doesn’t UniTime support curriculum timetabling?”**
Yes. We should not claim otherwise. The issue is the fit between our Triton
curriculum-plan/weekly-series model and UniTime’s XML model, not missing curriculum
support.

**“Aren’t you just defending a home-built system?”**
No. The paper is a forward-looking design evaluation against a strong alternative. We
state where UniTime wins — comprehensive scheduling, maturity, benchmark quality — and
where AcaTime+GA fits this faculty’s requirements better.

**“Isn’t in-house maintenance expensive?”**
Yes. We do not claim zero maintenance. The argument is about change latency and ownership:
script/template rule changes versus Java extensions and commercial services.

**“Isn’t UniTime better on ITC 2019?”**
Yes. We use ITC as external credibility, not as a claim of superiority. The budgets and
hardware differ.

**“Why no production head-to-head?”**
A production comparison would require porting the faculty instance, Triton plans and local
rules into UniTime under an identical budget and workflow. That is a separate migration
study; we state it as a limitation and future work.

## Proposed Paper A subsection

### 1.2. Why AcaTime + GA rather than adopting UniTime

**Paragraph 1 — a forward-looking design choice.**
This paper evaluates a design choice for the faculty: a locally owned, script-extensible
timetabling system with an optional GA, or a migration to a comprehensive platform such
as UniTime. The comparison is requirements-driven. UniTime is a mature Apache 2.0 system
with curriculum timetabling, student scheduling, examinations and strong ITC 2019 results;
the question is whether its adoption costs fit this faculty’s workflow.

**Paragraph 2 — data fit.**
AcaTime consumes the faculty’s Triton Excel/ZIP curriculum plans and teacher workload
files. UniTime’s documented import path is XML. Adoption would require an ETL layer,
model mapping, validation, parallel operation and ongoing synchronisation as plans and
rules change. The migration cost is recurring, not one-time.

**Paragraph 3 — rule evolution.**
AcaTime’s soft rules are per-season C# scripts compiled at runtime, supported by a script
wizard and templates and used alongside the manual schedule editor. UniTime provides a
broad constraint catalogue, and existing distribution types can be configured and
registered. However, genuinely new local semantics are Java constraint classes and
require a build/deploy cycle, while the vendor’s nontrivial customisation, training and
support services are commercial. The relevant difference is who can change a rule, how
quickly, and at what maintenance cost.

**Paragraph 4 — ownership and risk.**
Licensing is not the differentiator: UniTime 4.x is Apache 2.0 and support is available.
The difference is ownership. AcaTime is maintained in-house by the team that understands
the local data and rules; UniTime moves customisation into Java extensions or commercial
services. In-house maintenance is not free, but it gives the faculty direct control over
the roadmap and rule-change latency. The GA is an optional post-optimiser, not a platform
replacement: its engineering contribution is exact delta evaluation of the same local
rules, with Default as the fallback.

**Paragraph 5 — scientific credibility.**
The ITC 2019 results show that the in-house system is scientifically credible:
`tg-fal17` reaches 6,889 chained and 6,919/6,930 independent at 600 s, and `tg-spr18`
reaches 22,180. These are within the finalist range at a shorter budget than UniTime’s
published 2-hour runs. They do not establish superiority: UniTime’s published results are
stronger, and the budgets and hardware differ. We use ITC as an external check, not as a
claim that AcaTime beats UniTime.

**Paragraph 6 — scope and conditions.**
UniTime would be preferable if the institution needed a comprehensive student-sectioning
and examination platform, had a Java team or a commercial customisation budget, and
prioritised benchmark-optimal solver quality over local rule-change latency. AcaTime + GA
is preferable here because the Triton plans, local rules, manual editor and in-house
control are the binding requirements.

## Language rules for the paper

Use:

- “AcaTime is the system under evaluation” or “the AcaTime design”.
- “faculty-scale case study” / “deployment-oriented evaluation” unless actual deployment
  is verified.
- “UniTime 4.x is Apache 2.0; licensing is not the differentiator.”
- “new local constraint semantics require Java extensions.”
- “AcaTime is within the finalist range at a shorter budget, not superior.”

Avoid:

- “AcaTime is already deployed / is the production system of record.”
- “UniTime has licensing issues.”
- “UniTime has no support.”
- “UniTime cannot do curriculum timetabling.”
- “Every rule change requires rewriting UniTime.”
- “AcaTime is better than UniTime.”
- “Performance justifies the build decision.”

## What this means for the submitted ITI(s) paper

The submitted ITI(s) short paper currently says:

> “possible licenses issues for its adoption and further support”

and:

> “rewriting Unitime codebase”

Both are inaccurate or too strong:

- UniTime 4.x is Apache 2.0; licensing is not a blocker.
- New local constraints require Java extensions, but that is not a rewrite of the whole
  codebase.
- Support is available, including commercial contracts.

Do not copy that paragraph into Paper A. If there is an opportunity to correct the ITI(s)
version or the journal version, replace it with the verified framing above.

## References to add to Paper A

- Müller, T. (2020). ITC 2019: Preliminary results using the UniTime solver. *PATAT 2020*.
- Müller, T., Rudová, H., & Müllerová, Z. (2025). Real-world university course
  timetabling at the International Timetabling Competition 2019. *Journal of
  Scheduling, 28*(2), 247–267.
- Rudová, H., Müller, T., & Murray, K. (2011). Complex university course timetabling.
  *Journal of Scheduling, 14*(2), 187–207. https://doi.org/10.1007/s10951-010-0171-3
- Müller, T., & Rudová, H. (2016). Real-life curriculum-based timetabling with elective
  courses and course sections. *Annals of Operations Research, 239*(1), 153–170.
  https://doi.org/10.1007/s10479-014-1643-1
- UniTime license: <https://www.unitime.org/uct_license.php>
- UniTime support/services: <https://www.unitime.org/services.php>
- UniTime XML interfaces: <https://help.unitime.org/xml>
