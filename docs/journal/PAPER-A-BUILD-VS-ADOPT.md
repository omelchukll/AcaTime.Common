# Paper A — build-versus-adopt evidence note

**Updated:** 2026-11-13
**Purpose:** build a defensible Paper A rationale for extending AcaTime instead of adopting
or adapting UniTime.
**Status:** evidence note and draft argument, not manuscript text.

## Bottom line

The strong argument is **not** “migration is hard” and **not** “UniTime has licensing or
support problems.” Those are weak or false:

- UniTime 4.x is Apache 2.0.
- Free e-mail support exists.
- UniTime supports curriculum-based timetabling, student scheduling, exams and events.

The strong argument has three layers:

1. **AcaTime is the installed system, not a greenfield solver choice.** The paper studies
   how to improve an existing production system. A migration would replace the object of
   study and the local workflow.
2. **The local rule-evolution model is a capability, not a feature.** AcaTime lets the
   institution express rules as per-season C# scripts and templates; ordinary rule
   changes do not require rebuilding the solver. UniTime has a rich constraint catalogue,
   but genuinely new local semantics require Java classes, build/deploy, and often
   commercial customisation. At scale this moves rule evolution from domain experts to a
   Java release cycle or a paid service.
3. **Migration is recurring, not one-time.** Triton Excel/ZIP curriculum plans and
   workload files change every semester. UniTime’s documented import path is XML. An
   adoption would need an ETL layer, model mapping, validation and ongoing
   synchronisation, plus parallel operation and training.

Performance is a separate argument: it establishes **scientific credibility**, not
superiority. AcaTime’s ITC 2019 results show that the in-house system is not a toy and is
within the finalist range at a shorter budget, but UniTime’s published results are
stronger. Paper A should say that plainly.

## The strongest form of the argument

### 1. Installed base, not sunk cost

AcaTime already exists and is used to generate faculty timetables. The GA is an optional
post-optimiser added to that system. The paper is therefore not a greenfield comparison
of timetabling platforms; it is a study of how to improve an installed system without
changing its data model, rule semantics or manual workflow.

This is not a sunk-cost argument. The point is that migration costs recur: every new
curriculum plan, workload file and local rule has to cross the boundary between the
institution and the adopted system. The question is not “which system is cheaper on day
one?” but “which system can absorb local change every semester?”

### 2. Rule evolution is the real differentiator

AcaTime’s soft rules are scripts:

- per-season C# scripts stored as rule definitions;
- compiled at runtime with Roslyn;
- supported by a script wizard with templates;
- editable without rebuilding the solver;
- used alongside a manual schedule editor in the same season workflow.

UniTime’s solver constraints are implemented by Java classes. Existing distribution
types can be configured and registered through XML scripts, and the catalogue is broad.
But a genuinely new local constraint semantic requires a Java implementation, a build
and a deployment. At the limit, the institution either maintains its own Java extension
layer/fork or commissions changes through commercial services.

This is the argument to make:

> “The issue is not whether UniTime can express a rule. The issue is who can change it,
> how quickly, and at what maintenance cost when the local rule set evolves.”

For a system whose rules change between faculties and semesters, that difference matters
more than a one-time migration estimate.

### 3. Migration is a recurring integration cost

AcaTime’s documented intake is a ZIP archive of Triton Excel files: operative curriculum
plans and teacher workload distributions. The importer extracts programmes, disciplines,
groups/subgroups, hours, teachers and teacher–discipline links.

UniTime’s documented import path is a set of XML interfaces for academic sessions, rooms,
staff, course catalogue, curricula, course offerings, preferences and reservations.
There is no documented native Excel/ZIP intake.

A UniTime adoption would therefore need:

- an ETL layer from Triton Excel/ZIP to UniTime XML;
- a mapping of programmes, curricula, groups/subgroups, weekly series, rooms and workload;
- validation and error handling for incomplete or inconsistent source files;
- ongoing synchronisation as plans and rules change;
- parallel operation and training.

This is not a file conversion. It is a second data pipeline with its own failure modes.

### 4. Ownership and support model

UniTime is Apache 2.0, so licensing is **not** a barrier. Free e-mail support also exists.
But the vendor’s service page positions installation, initial data load, solver tuning,
training, customisation, support contracts and custom reports as commercial services.

That is a legitimate model, but it has consequences:

- nontrivial customisations are either paid services or internal Java work;
- the institution does not directly control the solver roadmap;
- AcaTime is maintained in-house by the team that understands the local rules and data;
- AcaTime’s script/template model reduces the amount of solver-level code needed for
  ordinary rule changes.

Do not say “UniTime has no support.” Say “support exists, but the customisation and
ownership model is different.”

### 5. Performance establishes credibility, not superiority

The ITC results answer a different question: “Is the in-house system scientifically
credible?”

They show:

- `tg-fal17`: 6,889 chained, 6,919/6,930 independent 600 s;
- `tg-spr18`: 22,180;
- `tg-fal17` is 1.7% above the best non-optimal finalist;
- `tg-spr18` is 1.09× UniTime’s average.

They do **not** show:

- that AcaTime is better than UniTime;
- that the budgets or hardware are comparable;
- that AcaTime would win on a production instance.

UniTime’s published ITC 2019 results are stronger: 5,817/6,644 on `tg-fal17` and
16,140/20,418 on `tg-spr18`, with a 2-hour budget and different hardware. Say this
plainly. The correct claim is: “AcaTime is credible and within the finalist range at a
shorter budget, not superior.”

This matters because it prevents a reviewer from treating the build decision as an
unsupported performance claim.

## Options considered

Frame the decision as a design-space choice, not a binary “AcaTime vs UniTime”:

1. **Keep Default only.** Lowest risk, but no post-optimisation and no answer to the
   research question.
2. **Replace AcaTime with UniTime.** Strong comprehensive system and benchmark results,
   but a system migration, new XML data pipeline, local rule mapping, parallel operation,
   training and external customisation dependency.
3. **Use UniTime as an external solver.** Would require transforming the AcaTime season
   and rules to UniTime on every run, then transforming the solution back; the local
   scripts would not be the objective. The ITC bridge already demonstrates the cost of a
   semantically faithful mapping.
4. **Embed a generic GA library.** The GA loop is not the hard part; exact evaluation of
   user-defined rules and clone-consistent state are. A library would still need the same
   domain model, evaluator, integration and validation.
5. **Extend AcaTime with an optional GA.** Preserves the installed model and workflow,
   keeps Default as a fallback, and allows the institution to keep rule evolution in
   scripts/templates.

The paper chooses option 5 because it is the only option that improves the existing
system without changing the object of study.

## Reviewer questions and answers

**“Why did you not just use UniTime?”**
Because the paper is not a greenfield solver selection. AcaTime is the installed system,
and the requirements that matter here are the Triton curriculum-plan intake, local rule
evolution, the manual editor and in-house control. UniTime is a strong alternative, but
adopting it would be a system migration, not a drop-in replacement.

**“Why did you not migrate before building the GA?”**
AcaTime predates the GA study. The GA is a later optimisation layer, and the paper studies
that layer. A migration would have been a separate project with a different research
question. More importantly, the migration cost would recur: plans and rules change every
semester, so the ETL, model mapping and Java customisation would be ongoing, not one-off.
This is not a sunk-cost argument.

**“Isn’t in-house maintenance also expensive?”**
Yes. We do not claim zero maintenance. The argument is about **where** maintenance sits
and **how quickly** local change can be made. AcaTime’s rules are scripts/templates, so
ordinary rule changes do not require a solver rebuild. A UniTime adoption would move new
semantics into Java classes, build/deploy cycles and possibly commercial services. The
paper should acknowledge both maintenance burdens and argue about the required change
latency and ownership.

**“Doesn’t UniTime support rules and curriculum timetabling?”**
Yes. UniTime has a broad constraint catalogue and supports curriculum-based timetabling.
The issue is not missing standard functionality. It is the cost of expressing genuinely
local semantics: existing distribution types can be configured, but new semantics require
Java extensions. We should state this precisely instead of claiming UniTime “cannot” do
it.

**“Isn’t UniTime better on ITC 2019?”**
Yes. Its published results are stronger. We use ITC to show that AcaTime is scientifically
credible and within the finalist range at a shorter budget, not to claim superiority. The
budgets and hardware differ, so a direct ranking would be misleading.

**“Why is there no production head-to-head?”**
Because that would require porting the faculty instance, Triton plans and local rules into
UniTime under an identical budget and workflow. That is a separate migration study. We
state it as a limitation and future work rather than inferring production superiority from
ITC.

## When UniTime would be the better choice

A credible argument must say when the alternative wins. UniTime is preferable when:

- the institution needs comprehensive student sectioning, examination timetabling and
  event management in one platform;
- the local rule set is stable or close to UniTime’s catalogue;
- the institution has a Java team or a budget for commercial customisation and support;
- benchmark-optimal solver quality matters more than local rule-change latency;
- a system replacement and parallel operation are acceptable.

AcaTime is preferable when:

- the Triton Excel/ZIP curriculum plans and local rules are the source of truth;
- rules change frequently and domain experts need to edit them;
- the manual schedule editor and local workflow must remain intact;
- the institution wants an incremental, reversible optimisation layer;
- the team can own the code and the roadmap.

This is a context-dependent engineering decision, not a claim that one system is
universally better.

## Decision table for the paper

| Requirement | Why it matters | AcaTime + GA | UniTime adoption |
|---|---|---|---|
| Triton Excel/ZIP intake | source of truth for each season | native importer | XML ETL + ongoing sync |
| Local rule evolution | rules change by faculty/season | C# scripts and templates, no solver rebuild | catalogue + Java for new semantics |
| Manual schedule workflow | schedulers edit and validate results | integrated AcaTime workflow | replace/integrate with UniTime workflow |
| Adoption risk | a live timetable must keep running | optional post-optimiser, Default fallback | system migration + parallel run |
| Ownership | who can change the system? | in-house team | Apache 2.0 + commercial services |
| Change latency | how fast can a local rule change? | script/template edit | Java build/deploy or paid service |

The table is a qualitative design assessment. It is not a measured total-cost comparison,
and it does not claim AcaTime is a better solver.

## Proposed Paper A subsection

### 1.2. Why extend AcaTime rather than adopt an existing solver

**Paragraph 1 — the installed system.**
AcaTime is already the production timetabling system for the faculty. The choice in this
paper is not between two solvers on a blank page; it is between an optional
post-optimiser inside the existing system and a migration to another comprehensive
timetabling platform. UniTime is the most relevant open-source comparator: it is mature,
supports curriculum-based timetabling, student scheduling, examinations and events, and
has strong published ITC 2019 results.

**Paragraph 2 — migration is recurring.**
AcaTime imports the faculty’s Triton Excel/ZIP curriculum plans and teacher workload
files. UniTime’s documented import path is XML. Adoption would require an ETL layer,
model mapping, validation, parallel operation and ongoing synchronisation as plans and
rules change. The cost is not a one-time conversion; it is a second data pipeline that
must be maintained every semester.

**Paragraph 3 — rule evolution.**
AcaTime’s soft rules are per-season C# scripts compiled at runtime, supported by a
script wizard and templates and used alongside the manual schedule editor. UniTime
provides a rich constraint catalogue, and existing distribution types can be configured
and registered. However, genuinely new local semantics are Java constraint classes and
require a build/deploy cycle, while the vendor’s nontrivial customisation, training and
support services are commercial. The relevant difference is not whether UniTime can
express a rule, but who can change it, how quickly, and at what maintenance cost.

**Paragraph 4 — why not migrate initially.**
AcaTime predates the GA study. It was developed as the faculty’s local case-study system,
and the GA is a later optimisation layer. A migration would have been a separate project
with a different research question and no evidence about AcaTime’s GA, delta evaluation or
production behaviour. This is not a sunk-cost argument: because local plans and rules
change continuously, the migration cost would also recur.

**Paragraph 5 — performance and non-claims.**
The ITC 2019 results establish that the in-house system is scientifically credible:
`tg-fal17` reaches 6,889 chained and 6,919/6,930 independent at 600 s, and `tg-spr18`
reaches 22,180. These are within the finalist range at a shorter budget than UniTime’s
published 2-hour runs. They do not establish superiority: UniTime’s published results are
stronger, and the budgets and hardware differ. We use ITC as an external check, not as a
claim that AcaTime beats UniTime.

**Paragraph 6 — conditions.**
UniTime would be preferable if the institution needed a comprehensive student-sectioning
and examination platform, had a Java team or a commercial customisation budget, and
prioritised benchmark-optimal solver quality over local rule-change latency. AcaTime is
preferable here because the Triton plans, local rules, manual editor and in-house control
are the binding requirements.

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
