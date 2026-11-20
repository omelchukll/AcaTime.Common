# Strategy-portfolio gate — 25 runs

Status: measured, 2026-11-15  
Branch: `learned-decision-models`  
Rows: `experiments/learned-search/data/portfolio-v2-gate/`  
Summary: `experiments/learned-search/data/portfolio-v2-gate.json`

## 1. Question

Does the runtime strategy portfolio have a **state-dependent meta-gap** over the best fixed strategy? If not, a learned meta-controller has nothing to capture.

## 2. Protocol

- 5 instances × 5 seeds = **25 main runs**
- Base config: `itc4`
- 8 checkpoints per run
- Actions: `continue`, `perturb`, `targeted_lns`, `exact_sub`, `ejection_chain`, `switch_portfolio`
- Budget: **2 s action + 2 s recovery** per fork
- 3 workers, local M1 Pro in low-power mode
- Live search is unchanged; every fork is exact-verified
- ITC uses `IgnoreClassrooms=true`, matching the prior config/action pilots; scores are solver-internal, not official room-aware scores.

## 3. Per-instance results

| Instance | States | Continue | Best fixed | Best fixed action | Oracle | Meta-gap |
|---|---:|---:|---:|---|---:|---:|
| `lums-fal17` | 39 | +0.00% | +0.00% | `continue` | +0.00% | +0.00 pp |
| `lums-spr18` | 39 | +0.00% | +0.00% | `continue` | +0.00% | +0.00 pp |
| `production-faculty` | 40 | +0.80% | +1.00% | `perturb` | +2.41% | +1.41 pp |
| `tg-fal17` | 40 | +0.00% | +0.00% | `exact_sub` | +0.01% | +0.00 pp |
| `tg-spr18` | 40 | +0.07% | +0.07% | `continue` | +0.12% | +0.05 pp |

## 4. Macro result

| Policy | Relative gain vs current score |
|---|---:|
| always `continue` | +0.17% |
| global best fixed strategy (`perturb`) | +0.21% |
| per-instance domain rule | +0.22% |
| per-state oracle | +0.51% |

- Oracle gap over `continue`: **+0.33 pp**
- Domain-rule gain over the global fixed strategy: **+0.00 pp**
- State-level meta-gap over the global fixed strategy: **+0.29 pp**
- State-level meta-gap over the per-instance rule: **+0.29 pp**
- Run-bootstrap 95% CI for the in-sample state-level meta-gap: **[+0.18 pp, +0.43 pp]**

## 4b. Leave-one-run-out check

The fixed/domain rule is chosen on the other runs and evaluated on the held-out run, so this is not the in-sample best action.

| Policy | Relative gain |
|---|---:|
| global fixed strategy, held out | +0.21% |
| per-instance domain rule, held out | +0.21% |
| per-state oracle | +0.51% |

- LORO state-level meta-gap over the domain rule: **+0.30 pp**, 95% CI **[+0.07 pp, +0.57 pp]**

## 4c. Production-only signal

- Production LORO meta-gap: **+1.41 pp** across 5 held-out runs
- Every production fold had a positive meta-gap (+0.69 to +2.79 pp).
- The ITC instances contributed essentially zero, which is why the cross-domain macro gate is below threshold.

## 4d. Small policy pilot

A shallow HGB regressor per action was trained leave-one-run-out. It uses the state card, not raw instance IDs.

| Training set | Model | Best fixed/domain | Oracle | Delta | Capture |
|---|---:|---:|---:|---:|---:|
| all instances | +0.15% | +0.21% | +0.51% | -0.06 pp | -19.9% |
| production only | +0.90% | +1.00% | +2.41% | -0.11 pp | -7.6% |

The policy pilot did **not** capture the production meta-gap. The oracle gap is real, but 40 production states are not enough for this feature set. This is a data/identifiability limit, not proof that the portfolio has no value.

A post-hoc simple rule — `perturb` when the recent reward is zero and stagnation ≥ 10, otherwise `continue` — reached about **+1.28%** on production versus **+1.00%** for fixed `perturb`, capturing roughly 20% of the production gap. The threshold was chosen on the same data, so this is a baseline for any model, not a validated policy.

## 4e. Learning-curve check

Using the existing four production training runs, the same HGB policy was trained on 1, 2, 3, or 4 runs and evaluated on the held-out production run.

| Training runs | Model | Domain rule | Delta | Capture |
|---:|---:|---:|---:|---:|
| 1 | +0.71% | +0.71% | +0.00 pp | 0.0% |
| 2 | +0.72% | +0.67% | +0.04 pp | -4.0% |
| 3 | +0.84% | +0.75% | +0.09 pp | 0.1% |
| 4 | +0.90% | +1.00% | -0.11 pp | -10.8% |

Slope: **-0.028 pp per additional run**. A flat or negative slope means adding more runs of the same protocol is not justified; the bottleneck is the state/action representation, not data quantity.

## 5. Gate

**Decision: `stop`**

leave-one-run-out cross-domain meta-gap <0.3%; ITC has no runtime headroom and the production signal needs more data

The gate is deliberately lower than the config-level 3% threshold: a 2 s action cannot be expected to move a 150k–1M score by whole percent. The thresholds are <0.3% stop, 0.3–1% small-policy pilot, and >1% train a meta-policy.

## 6. What this means

The relevant comparison is **not** the oracle against `continue`. It is the oracle against the **best fixed strategy or domain rule**. That difference is the part a learned state-dependent policy can own.

This is a **cross-domain** gate: the macro averages production with four ITC instances. It stops because the ITC instances have almost no action headroom. That does not erase the production result.

- **Cross-domain decision:** stop; do not train a generic multi-instance meta-policy on this portfolio.
- **Production decision:** the +1.41 pp production meta-gap is a real pilot signal. The small HGB policy did not capture it, so the next step would be a production-only Stage 2 with significantly more states, not another model on 40 states.

## 7. Caveats

- 25 main runs / roughly 200 states is a gate, not a large training set.
- The action forks are 2 s + 2 s; they measure short-horizon strategic value, not the final 60 s score.
- The live search is not adopting the best action; this is counterfactual data, not an online controller result.
- ITC rooms are ignored (`IgnoreClassrooms=true`); official ITC scores would need post-hoc room repair and scoring.
- The oracle is restricted to the six measured strategies. A better strategy not in the portfolio is not represented.
