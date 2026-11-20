# Meta-schema v1 — shared AcaTime / ITC contract

Status: implemented, 2026-11-14
Step: 2 of [GENERIC-META-ROADMAP.md](GENERIC-META-ROADMAP.md)
Code: `experiments/learned-search/meta_schema.py`
Tests: `experiments/learned-search/test_meta_schema.py`

## 1. Purpose

One normalized decision record for both domains:

```text
state + entities + constraints + actions + outcomes
```

The exact solver still owns feasibility and score. This is the data contract
for Jev policy training and JEPA world-model training.

## 2. Top-level record

```json
{
  "schema_version": "1.0",
  "domain": "acatime" | "itc",
  "run_id": "...",
  "snapshot_id": "...",
  "iteration": 42,
  "state": {},
  "instance": {},
  "constraints": [],
  "entities": [],
  "action_availability": {},
  "actions": [],
  "metadata": {}
}
```

## 3. State

Normalized search state:

| Field | Meaning |
|---|---|
| `score` / `best_score` / `base_score` | Exact solver scores |
| `score_ratio` / `best_ratio` | Score divided by base score |
| `stagnation` | Iterations without improvement |
| `elapsed_s` / `remaining_s` | Wall-clock |
| `elapsed_fraction` | `elapsed / (elapsed + remaining)` |
| `population_size` | Pool size |
| `cheap_engine` | Cheap-evaluation available |
| `portfolio`, `adaptive_portfolio` | Solver operator regime |
| `recent_ops` | Last up to 12 operations: name, reward, accepted, ms |

These are **instance-relative**; raw scores are not fed directly as a
cross-domain feature.

## 4. Instance

```json
{
  "group_subjects": 830,
  "slots": 7485,
  "series": 936,
  "teachers": 153,
  "student_groups": 42,
  "classrooms": 0,
  "days": 98,
  "max_lessons_per_day": 4
}
```

## 5. Constraints

Each hotspot becomes a transferable constraint:

| Field | Meaning |
|---|---|
| `constraint_id` | `rule:<id>` or `structural:<source>` for joins |
| `family` | `objective`, `time`, `room`, `distribution`, `teacher`, `student`, `preference`, `structure`, `other` |
| `scope` | `global`, `series`, `teacher`, `student_group`, `room`, `time` |
| `hardness` | `hard` / `soft` |
| `weight`, `value`, `baseline`, `delta`, `unit` | Rule values |
| `affected_series`, `affected_teachers`, `affected_groups` | Entities |
| `date`, `pair` | Time location |
| `series_count`, `domain_mean`, `domain_min`, `heat_mean`, `low_days_count` | Flexibility |
| `metadata.rule_id`, `metadata.rule_name`, `metadata.domain` | Traceability |

**Model rule:** use `family`, `scope`, `hardness`, and numeric values as
features. Do **not** use `metadata.rule_id` or `metadata.rule_name` as model
features; they are domain-specific.

### Domain mapping

- AcaTime: rule names are Ukrainian; keyword mapping handles time / room /
  distribution / teacher / student / preference / objective.
- ITC: structural hotspots have `rule_id=0`; they map to `family=structure`.
- No hotspots: `constraints=[]` is valid.

## 6. Entities

```json
{
  "entity_type": "series" | "class",
  "entity_id": "6446:57",
  "features": {
    "domain_size": 4,
    "heat": 2000,
    "conflict_degree": 2,
    "structural_score": 184,
    "low_days_danger": 0
  },
  "metadata": {"date": "...", "pair": 4, "assigned": true}
}
```

## 7. Actions and outcomes

`continue` is always the first action. Candidate actions follow:

```json
{
  "action_id": "prod-L1-00001-P0-C0",
  "action_type": "targeted_lns" | "exact_sub" | "ejection_chain" | ...,
  "source": "rule_hotspot" | "rule_hotspot_exact" | "rule_hotspot_eject" | ...,
  "targets": ["6871:524", "6899:554"],
  "params": {"strategy": "...", "series_count": 2},
  "features": {"series_count": 2, "domain_mean": 4.2, ...},
  "available": true,
  "outcome": {
    "gain": 100,
    "recovery_gain": 300,
    "recovery_best_gain": 300,
    "delta_vs_continue": 300,
    "delta_norm": 0.00197,
    "time_ms": 2000,
    "recovery_time_ms": 2000,
    "time_norm": 0.055,
    "accepted": true,
    "recovered": true,
    "complete": true,
    "changed_count": 3
  }
}
```

`action_availability` is a mask:

```json
{
  "continue": true,
  "targeted_lns": true,
  "exact_sub": true,
  "ejection_chain": true,
  "room_repair": false,
  "config_switch": true,
  "stop": true
}
```

`room_repair` is enabled when `instance.classrooms > 0` (ITC), disabled for the
current AcaTime production instance.

## 8. Normalization

```text
score_ratio = score / max(1, |base_score|)
delta_norm  = delta / max(1, |base_score|)
time_norm   = (time_ms + recovery_time_ms) / max(1, remaining_ms)
```

This keeps AcaTime (~160k) and ITC (~1M) on comparable scales.

## 9. Adapters

### AcaTime

Use the production candidate collector output. Hotspots normally have
`source=cheap_eval`, rule ids/names, and time/teacher/student scopes.

### ITC

Use the ITC candidate collector output. `tg-spr18` has structural hotspots
(`source=structural`, `rule_id=0`); the adapter maps them to
`family=structure`. `room_repair` is available because the instance has 24
classrooms.

## 10. CLI

```bash
experiments/learned-search/.venv/bin/python \
  experiments/learned-search/meta_schema.py \
  --domain acatime \
  --candidate-root experiments/learned-search/data/l3-eject-production \
  --out experiments/learned-search/data/meta-acatime.jsonl

experiments/learned-search/.venv/bin/python \
  experiments/learned-search/meta_schema.py \
  --domain itc \
  --candidate-root experiments/learned-search/data/l3-eject-tg-spr18 \
  --out experiments/learned-search/data/meta-itc.jsonl
```

## 11. Gate evidence

| Domain | Decisions | Invalid |
|---|---:|---:|
| AcaTime production (step 1) | 20 | 0 |
| ITC `tg-spr18` (step 1) | 12 | 0 |
| AcaTime pilot (step 3) | 20 | 0 |
| ITC `tg-spr18` pilot (step 3) | 20 | 0 |

Schema tests:

```bash
cd experiments/learned-search
.venv/bin/python -m unittest -v test_meta_schema
```

Result: **5/5 pass**.

## 12. Step-3 pilot report

20 AcaTime + 20 ITC states, collected through the shared schema:

| Domain | States | Continue | Oracle | Oracle delta | Positive |
|---|---:|---:|---:|---:|---:|
| AcaTime | 20 | 1,314.5 | 4,592.5 | **+3,278.0** | 75% |
| ITC `tg-spr18` | 20 | 153.0 | 234.0 | **+81.0** | 35% |

Fixed first actions were **negative in this batch** on both domains:
AcaTime ejection `−1,117.5`, exact `−281.0`, targeted `−219.0`; ITC ejection
`−85.0`, targeted `−131.6`.

This does not invalidate the schema. It confirms the step-1 conclusion:
the fixed actions are high-variance/weak, while AcaTime has a large oracle
gap for a learned ranker. ITC has very little oracle headroom on `tg-spr18`.

The ITC pilot also exposed a coverage gap: no `exact_sub` candidates. A
`random_exact` fallback was added for hotspot-free instances; a smoke run now
produces exact candidates. The full step-3 collection should use the fixed
collector.

## 13. Step-3 result — 100 AcaTime + 100 ITC

Collected with the resumable collector:

| Domain | States | Continue | Oracle | Oracle delta | Positive |
|---|---:|---:|---:|---:|---:|
| AcaTime | 100 | 1,004.1 | 3,470.9 | **+2,466.8** | 84% |
| ITC combined | 100 | 57.8 | 147.5 | **+89.8** | 39% |
| ITC `tg-spr18` | 50 | 99.0 | 243.8 | +144.8 | 50% |
| ITC `tg-fal17` | 50 | 16.5 | 51.2 | +34.7 | 28% |

Fixed first actions:

| Domain | Ejection | Exact | Targeted |
|---|---:|---:|---:|
| AcaTime | **+134.5** | −326.6 | −693.0 |
| ITC | −29.4 | −21.8 | −38.8 |

The AcaTime oracle gap is large and 84% of states contain a positive
candidate, but no fixed action captures it reliably. **The ranker is the
missing piece.** ITC has much less headroom on these two instances.

Action coverage is balanced: 7 actions/state (continue + 2 targeted + 2 exact
+ 2 ejection) on both domains.

Constraint-family coverage is still **narrow**: AcaTime exposes only
`time`/teacher constraints; ITC exposes only `structure`/teacher constraints.
This is a data/instance limitation, not a schema bug. More diverse rule
families are needed for a true cross-constraint test.

## 14. Step-3 decision

The state-count gate (100/domain), action-coverage gate, and schema gate pass.
The constraint-diversity gate is not met with the current instances. Proceed
to step 4a (structured Jev ranker) on these 200 states; keep the narrow-family
limitation explicit, and add diversity before making a broad transfer claim.



The shared schema and both adapters are implemented and validated on real
AcaTime and ITC data. Step 2 is **closed**.

Next: step 3 — collect 100–500 states per domain with counterfactual action
outcomes. The 20+20 pilot passes the schema gate; the full collection is
required before step 4.

