# L3 — stronger action generator

Status: implemented, gate failed on 2026-11-14
Branch: `learned-decision-models`
Execution plan: [GENERIC-META-ROADMAP.md](GENERIC-META-ROADMAP.md)

> **Ladder position:** L3 in [JEV-JEPA-GOAL.md](JEV-JEPA-GOAL.md). The goal is
> not a bigger policy model. The goal is a candidate generator whose best
> action beats `continue` by a **meaningful absolute margin** at equal
> wall-clock. Only then is a Jev/JEPA ranker worth training.

## 1. Why L3

The L2 runtime controller showed the same pattern as the earlier candidate
experiments:

- ranking within the candidate set can be near-oracle,
- but the best candidate barely beats `continue`,
- so the learned gate learns to do nothing.

The bottleneck is the **action**, not the ranker. L3 changes the action
library.

## 2. Candidate strategies

The collector now generates a mix of concrete neighbourhoods and executes a
strategy per candidate:

| Strategy | What it does | Why it might help |
|---|---|---|
| `targeted_lns` | Destroy a top rule/hotspot series set, repair it, re-descend | Current baseline; useful but weak |
| `exact_sub` | Bounded exact DFS over a small series set | No random repair failure; explores the sub-neighbourhood systematically |
| `ejection_chain` | Target one series, evict blocking classes, recursively reinsert them | Adds a stronger repair primitive for polluted/blocked neighbourhoods |
| `rule_family` | All series contributing to the same rule id/name, then targeted repair | Semantically coherent, larger neighbourhood |
| `multi_hotspot` | Union of two distinct rule hotspots, targeted repair | Forces a multi-region escape |
| `rule_family_exact` | Exact DFS over a capped rule-family cluster | Combines semantic targeting with exact repair |

The same series set can be tried by different strategies; the candidate key
includes the strategy.

## 3. C# parameters

| Parameter | Meaning |
|---|---|
| `CandidateCollectionEnabled` | Enable the candidate collector |
| `CandidateMaxPerState` | Maximum candidates per state |
| `CandidateBudgetMs` | Action budget per candidate |
| `CandidateRecoveryMs` | Recovery horizon after each candidate |
| `CandidateSeriesCount` | Base series count for targeted candidates |
| `CandidateRandomCount` | Extra random-related candidates |
| `CandidateMaxStates` | Maximum states per run |
| `CandidateEveryNIterations` | Iteration-modulo gate |
| `CandidateMinStagnation` | Minimum stagnation |
| `CandidateMinIntervalMs` | **Wall-clock spacing**; avoids the ILS reset trap |
| `CandidateMaxMilliseconds` | Total candidate budget per run |
| `CandidateSource` | `best` / `worst` / `random` / `all` |
| `CandidateStrategySet` | Optional comma-separated strategy filter |
| `CandidateExactMaxNodes` | Exact DFS node cap |

The `CandidateMinIntervalMs` parameter is essential: `itc4` has ILS at
stagnation 12, which resets stagnation. A pure stagnation threshold above 12
would never fire. The collector now waits for a wall-clock checkpoint (e.g.
20 s) and then takes the first state with stagnation ≥ 8.

## 4. Collection protocol

Each run captures **one late state** and measures:

1. every candidate strategy at `CandidateBudgetMs`,
2. a recovery horizon of normal search,
3. a paired `continue` baseline at the same total wall-clock.

The label is the exact verified `recovery_best_gain` relative to `bestBefore`.
The key quantity is:

```text
oracle_delta = best_candidate_gain - continue_gain
```

If `oracle_delta` is small, no ranker can help. If it is large, the next step is
a Jev ranker or a simple strategy gate.

## 5. Reproduce

```bash
experiments/learned-search/.venv/bin/python \
  experiments/learned-search/collect_l3_candidates.py \
  --runs 20 --workers 4 --timeout 60 \
  --budget-ms 2000 --recovery-ms 2000 \
  --max-per-state 8 --min-stagnation 8 \
  --min-interval-ms 20000 \
  --out-root experiments/learned-search/data/l3-candidates

experiments/learned-search/.venv/bin/python \
  experiments/learned-search/l3_candidates.py \
  --root experiments/learned-search/data/l3-candidates \
  --out experiments/learned-search/data/l3-candidates-analysis.json
```

## 6. Gate

Before training a Jev/JEPA ranker:

- `oracle_delta > 0` on a meaningful fraction of states,
- a strategy has a positive mean delta over `continue`,
- the best fixed strategy beats `continue`,
- the margin is large enough to survive the candidate cost.

If the gate fails, improve the repair primitive (e.g. real CP-SAT, ejection
chains, room-aware repair), not the model.

## 7. Full 20-state result — gate failed

Production faculty, 60 s, one late state per run, candidate budget 2 s +
recovery 2 s, paired `continue` baseline at the same total time.

| Quantity | Value |
|---|---:|
| States | 20 |
| `continue` mean recovery gain | 1,082.5 |
| Oracle candidate mean | 1,243.0 |
| **Oracle delta over continue** | **+160.5** |
| States with a positive candidate | 45% |
| Best fixed `exact_sub` candidate | negative |
| Oracle over exact candidates | +78.0 |
| Oracle over `targeted_lns` | −561.5 |

Per strategy:

| Strategy | Mean gain | Mean delta vs continue | Positive rate |
|---|---:|---:|---:|
| `targeted_lns` | 260.5 | −822.0 | 5% |
| `exact_sub` | 492.0 | −590.5 | 18% |
| `rule_family` | 0.0 | −1,082.5 | 0% |
| `multi_hotspot` | 0.0 | −1,082.5 | 0% |

The early smoke states with +1,690 and +3,740 were outliers. On the full
20-state set, the best candidate beats `continue` by only **+160.5** — the same
order of magnitude as the earlier +38.6 candidate result. **No ranker can create
a robust policy from that gap.**

The learned gate confirms it (`l3_gate.py`, 140 candidate rows, LORO):

| Policy | Mean delta vs continue | Median | W/T/L |
|---|---:|---:|---:|
| best HGB gate | +211.5 | 0.0 | 4/12/4 |
| fixed first `rule_hotspot_exact` | −667.0 | 0.0 | 4/3/13 |
| oracle over exact candidates | −115.0 | 0.0 | 9/0/11 |
| oracle over all candidates | +1,051.0 | — | — |

Only the oracle that knows the winning candidate is strongly positive. The
features do not identify it; the learned gate is mostly a no-op.

## 8. What this means

The L3 gate is a **negative result for the current candidate generator**, and
that is useful: it prevents training a Jev/JEPA model on noise.

The failure modes are concrete:

1. **Large targeted repairs fail.** `rule_family` (24 series) and
   `multi_hotspot` (12 series) return the source unchanged in ~2 s. The random
   destroy/repair primitive cannot reinsert large neighbourhoods.
2. **Exact sub-neighbourhoods are bimodal.** The 8-series `exact_sub` is
   sometimes strong, but 77% of candidates do not beat `continue`; the family
   exact (24 series) is too large for the 20k-node cap.
3. **The winning states are rare and not stable across batches.** The first
   8-state slice had a large oracle gap; the full 20-state set regressed to
   +160.5.

## 9. Next action-generator requirements

Do not add a policy model yet. The next L3b step must make the **repair
primitive** stronger:

- real CP-SAT / ILP reinsertion for a 10–20 series sub-neighbourhood,
- ejection-chain repair with bounded loss and recursive reinsertion,
- room-aware repair for ITC instances,
- rule-family destroy with a repair that can actually reassign 20+ series.

Gate for L3b:

```text
best fixed strategy gain - continue gain > 1,000–2,000
```

at a comparable wall-clock, with a positive rate well above 50%. Only then
collect 100+ states and train a Jev candidate ranker.

## 10. External Jev zero-shot check

The open-weight `chaoliangUNSW/Jev-Style-0.8B-Decision-v3-MLX` model was run
locally on the M1 Pro (8-bit MLX, ~2 s per multi-question call). It is a real
Jev-style decision model and passed a billing sanity check, but on the 20 L3
timetabling states it failed zero-shot:

| Variant | Mean chosen gain | Continue | Delta | W/T/L |
|---|---:|---:|---:|---:|
| `choice` always | 82.5 | 1,082.5 | −1,000.0 | 1/3/16 |
| `choice` gate 0.25 | 1,072.0 | 1,082.5 | −10.5 | 0/16/4 |
| `noul` always | 0.0 | 1,082.5 | −1,082.5 | 0/3/17 |

The model picks candidates but almost all are bad; confidence gating collapses
to `continue`. This is a domain-transfer failure, not a runtime failure. Do not
fine-tune a 0.8B model on 20 states. More states and a stronger action gate are
required first.

## 11. Ejection-chain step-1 result

The targeted `ejection_chain` action was added as the single new primitive
(one implementation, no 1b/1c). Production, 20 late states, 2 s action + 2 s
recovery:

| Policy | Mean gain | vs continue | W/T/L |
|---|---:|---:|---:|
| `continue` | 1,833.5 | 0.0 | — |
| fixed first `ejection_chain` | 2,193.0 | +359.5 | 7/3/10 |
| oracle over ejection candidates | 2,310.5 | +477.0 | — |
| oracle over all candidates | 4,569.0 | +2,735.5 | — |

ITC `tg-spr18`, 12 late states, 2 s + 2 s:

| Policy | Mean gain | vs continue | W/T/L |
|---|---:|---:|---:|
| `continue` | 87.7 | 0.0 | — |
| fixed first `random_eject` | 108.3 | +20.7 | 5/3/4 |
| oracle over ejection candidates | 133.3 | +45.7 | — |

This is a real but modest positive on AcaTime and **neutral on ITC**. It does
not reach the +1,000 fixed-action gate. **Step 1 is closed**; the primitive is
frozen after this benchmark. The configured `itc4` action remains the strong
AcaTime lever. See [GENERIC-META-ROADMAP.md](GENERIC-META-ROADMAP.md).



`startlux-models/StartLux-Decision-v1.1-4B-Instant-MLX-4bit` was also run
locally (MLX 4-bit, ~2.8 GB, CC-BY-NC-4.0 research license). It is stronger but
still negative:

| Variant | Mean chosen gain | Continue | Delta | W/T/L |
|---|---:|---:|---:|---:|
| `choice` all candidates | 197.0 | 1,082.5 | −885.5 | 1/3/16 |
| `choice` filtered candidates | 491.5 | 1,082.5 | −591.0 | 2/3/15 |

Filtering removes the dead `rule_family`/`multi_hotspot` candidates. The model
still over-selects the large `rule_family_exact` candidate. The 4B model is
better than the 0.8B Jev-Style but not enough for zero-shot deployment.



