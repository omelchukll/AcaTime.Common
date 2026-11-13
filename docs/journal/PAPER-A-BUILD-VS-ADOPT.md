# Paper A — build-versus-adopt evidence note

**Updated:** 2026-11-13
**Purpose:** verify the claims for a Paper A “why extend AcaTime rather than adopt UniTime” subsection.
**Status:** evidence note, not manuscript text.

## Bottom line

The defensible argument is **not** “UniTime is unsuitable because of licensing or support.”
UniTime 4.x is Apache 2.0, and both free and commercial support exist. Those are not
blockers.

The defensible argument is a **system-evolution argument**:

1. AcaTime already has a deployed data model and a Triton Excel/ZIP intake workflow.
2. UniTime has its own XML data model; adoption requires an ETL layer and ongoing
   synchronisation, not a file-format conversion.
3. AcaTime rules are per-season C# scripts compiled at runtime; UniTime constraint
   semantics are implemented in Java, and genuinely new local constraint types require
   Java development and a build/deploy cycle.
4. Replacing AcaTime with UniTime is a system migration and parallel-operation project,
   not an algorithm substitution.
5. The real benchmark comparison points the other way: UniTime is stronger on ITC 2019.
   Paper A must concede that and claim only institutional fit, engineering, and a short
   production budget.

## Verified facts

### Licensing

- UniTime 4.x is distributed under the **Apache License 2.0**.
- UniTime 3.x was distributed under **GPLv3**; older 3.0/3.1 versions used GPLv2.
- UniTime documentation is under the GNU Free Documentation License 1.3.
- Source: <https://www.unitime.org/uct_license.php>

**Implication:** licensing is permissive for UniTime 4.x. Do **not** say “possible
license issues.” If UniTime code is modified and distributed, Apache 2.0 attribution
and NOTICE obligations still apply, but that is normal engineering, not a barrier.

### Support

- Free support via e-mail is available (`support@unitime.org`).
- Commercial services include consulting, installation, initial data load, solver
  tuning, training, customisations, support contracts and custom reports.
- Source: <https://www.unitime.org/index.php?tab=3>,
  <https://www.unitime.org/services.php>,
  <https://www.unitime.org/unitime_llc.php>

**Implication:** support exists. The relevant concern is **external dependency and
ownership of custom changes**, not absence of support. Do not present support as a
reason UniTime cannot be adopted.

### Data import and migration

- UniTime’s documented import path is a set of **XML interfaces** covering academic
  sessions, rooms, staff/instructors, course catalogue, curricula, course offerings,
  preferences and reservations, plus a Data Exchange API.
- We found no documented native Excel/ZIP intake in UniTime’s data-exchange
  documentation.
- AcaTime’s documented intake is a **ZIP archive of Triton Excel files**: operative
  curriculum plans and teacher workload distributions. The importer extracts
  programmes, disciplines, groups/subgroups, hours, teachers and teacher–discipline
  links.
- Sources: <https://help.unitime.org/xml>,
  `AcaTime.Web.Api/ClientApp/aca-time/public/help/faculty-season/import.md`,
  `TritonImport/Triton/TritonImportService.cs`

**Implication:** a UniTime adoption would need:

- an ETL layer from Triton Excel/ZIP to UniTime XML;
- mapping of programmes, curricula, groups/subgroups, weekly series, rooms, teachers
  and workload;
- validation and error handling for incomplete or inconsistent source files;
- an ongoing synchronisation path, not a one-off import.

This is a real migration cost and a defensible reason to keep AcaTime as the system of
record. It is not a claim that UniTime cannot represent the data.

### Rule model and extension

- AcaTime soft rules are **per-season C# scripts** stored as rule definitions and
  compiled at runtime with Roslyn. The script execution service compiles schedule
  estimations, slot-value estimations, selectors, validators and slot estimations.
- UniTime’s solver constraints are implemented by Java classes in the constraint
  solver. UniTime documents additional distribution-constraint types that can be
  registered by importing XML scripts, but those types are implemented by existing
  Java classes; a genuinely new constraint semantic requires a Java implementation,
  build and deployment.
- Sources:
  - `AcaTime.ScheduleGenerator/Services/ScheduleGeneratorHost.cs`
  - `AcaTime.ScheduleCommon/Services/ScriptExecutionService.cs`
  - <https://github.com/UniTime/unitime-doc/blob/main/additional-distribution-constraints.md>
  - <https://www.unitime.org/api/cpsolver-1.4/>

**Implication:** the correct wording is:

> Existing UniTime distribution types can be configured and registered, but new
> institution-specific rule semantics require Java extensions and a build/deploy
> cycle. AcaTime allows the institution to change rule scripts between seasons without
> rebuilding the solver.

Do **not** say “every UniTime rule change requires rewriting the codebase.” That is
too strong and easy to challenge.

### Curriculum support

- UniTime supports curriculum-based course timetabling, including academic areas,
  classifications, majors and curriculum information, as well as student scheduling.
- Key references:
  - Rudová, Müller & Murray (2011), *Complex university course timetabling*.
  - Müller & Rudová (2016), *Real-life curriculum-based timetabling with elective
    courses and course sections*.
  - Müller, Rudová & Müllerová (2025), ITC 2019 paper.

**Implication:** never claim that UniTime “cannot handle curriculum plans.” It can. The
issue is the **fit and migration cost** of our particular curriculum-plan and
weekly-series model, not the absence of curriculum timetabling.

### Performance and budget

- UniTime’s published ITC 2019 results are stronger than ours:
  - `tg-fal17`: 5,817 (2-hour average) and 6,644; ours 6,889 chained.
  - `tg-spr18`: 16,140 and 20,418; ours 22,180.
- Our ITC runs use 600 s, or 600 + 300 s chained; UniTime’s published comparison uses a
  2-hour budget.
- Source: `itc2019-benchmark/HANDOFF-RESULTS-2026-11-06.md`; Müller (2020); Müller et
  al. (2025).

**Implication:** performance is not a reason to choose AcaTime. Paper A should say
plainly that UniTime is stronger on the public benchmark and that AcaTime is optimised
for a different deployment context and budget.

## Safe wording

The following claims are safe:

- “UniTime 4.x is Apache 2.0; licensing is not a barrier.”
- “Adopting UniTime would require an XML ETL layer from our Triton Excel/ZIP plans and
  ongoing synchronisation.”
- “UniTime supports curriculum timetabling; the question is model fit and migration
  cost, not missing functionality.”
- “New local constraint semantics would require Java extensions; existing distribution
  types can be configured.”
- “UniTime is stronger on ITC 2019; we do not claim solver superiority.”
- “AcaTime remains the system of record; the GA is an optional post-optimiser with a
  Default fallback.”

## Unsafe wording

Do not use:

- “UniTime has licensing issues.” — false for 4.x.
- “UniTime has no support.” — false; free and commercial support exist.
- “UniTime cannot do curriculum timetabling.” — false.
- “Every rule change requires rewriting UniTime.” — too strong.
- “AcaTime is better than UniTime.” — unsupported by the ITC evidence.
- “We could not use UniTime because it is Java.” — language alone is not a valid
  adoption argument; the issue is extension and deployment cost.

## Proposed Paper A subsection

### 1.2. Why extend AcaTime rather than adopt an existing solver

**Paragraph 1 — the real decision.**
AcaTime is already the production system of record. The choice is not between two
solvers on a blank page; it is between an optional post-optimiser inside the existing
system and a migration to another comprehensive timetabling platform. UniTime is the
most relevant open-source comparator: it is mature, supports curriculum-based
timetabling and student scheduling, and has strong published ITC 2019 results.

**Paragraph 2 — migration.**
Adopting UniTime would require mapping the Triton Excel/ZIP curriculum plans, teacher
workload, groups and subgroups, weekly series, rooms and local rules into UniTime’s XML
model, followed by parallel operation and ongoing synchronisation. This is a
system-replacement project with its own validation and training costs, not a change of
solver.

**Paragraph 3 — rule extension.**
AcaTime’s soft rules are per-season C# scripts compiled at runtime. UniTime provides a
rich constraint catalogue, and existing distribution types can be configured and
registered; however, new institution-specific semantics are implemented as Java
constraint classes and require a build/deploy cycle. This difference matters for a
system whose rules change between faculties and semesters.

**Paragraph 4 — explicit non-claims.**
We do not claim that AcaTime is a better solver than UniTime. On ITC 2019, UniTime’s
published results are stronger. We use ITC only as external validation. A production
head-to-head would require porting the faculty instance and its rules into UniTime under
an identical budget; we leave that to future work.

### Decision table

| Criterion | AcaTime + GA | UniTime adoption |
|---|---|---|
| Institutional data intake | native Triton Excel/ZIP import | XML ETL and ongoing synchronisation |
| Curriculum / weekly-series model | native | mapping required |
| Existing soft rules | per-season C# scripts | constraint catalogue; new semantics need Java |
| Deployment | optional post-optimiser, Default fallback | system migration and parallel operation |
| Budget | 60 s production step | configurable; published ITC results use 2 h |
| Benchmark quality | weaker on ITC 2019 | stronger |
| Licensing | institutional system | Apache 2.0; not a blocker |
| Support | internal team | free e-mail and commercial support available |
| Main cost | algorithm/engineering maintenance | migration, integration and custom-extension ownership |

The table is a qualitative design assessment, not a measured total-cost comparison.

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

Do not copy that paragraph into Paper A. If there is an opportunity to correct the
ITI(s) version or the journal version, replace it with the verified framing above.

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
