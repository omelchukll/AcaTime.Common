# Config-level oracle over `itc4` — results

Status: measured, 2026-11-15  
Branch: `learned-decision-models`  
Rows: `experiments/learned-search/data/config-oracle-rows.jsonl`  
Summary: `experiments/learned-search/data/config-oracle.json`

## 1. Question

Can a config-level selector beat fixed `itc4` by a worthwhile margin?
The measured ceiling is the per-instance oracle: for each instance, the best config mean across the fixed portfolio. The selector only chooses a complete config; the exact solver still executes and verifies it.

## 2. Protocol

- Timeout: **60 s** per run
- Seeds: **1, 2, 3, 4, 5**
- Configs: `series-default`, `itc3`, `itc4`, `itc3-ils`, `series-ils`
- Instances: `production-faculty`, `tg-spr18`, `tg-fal17`, `lums-spr18`, `lums-fal17`
- Score: runner `totalEstimation`; higher is better.
- ITC: `IgnoreClassrooms=true`, matching the prior config portfolio pilot. The score is the solver-internal time/distribution estimate, not an official room-aware ITC score.
- Exact solver remains the executor/verifier; no learned model runs inside the solver in this experiment.

## 3. Per-instance oracle vs fixed `itc4`

| Instance | n | `itc4` mean | Oracle mean | Oracle config | Oracle vs `itc4` | Paired 95% CI | Best single run |
|---|---:|---:|---:|---|---:|---:|---:|
| `lums-fal17` | 25 | 999,830 | 999,830 | `itc4` | +0.00% | [+0.00%, +0.00%] | +0.00% |
| `lums-spr18` | 25 | 999,930 | 999,930 | `itc4` | +0.00% | [+0.00%, +0.00%] | +0.00% |
| `production-faculty` | 25 | 164,848 | 167,908 | `itc3` | +1.86% | [-3.44%, +7.15%] | +5.99% |
| `tg-fal17` | 25 | 992,972 | 992,972 | `itc4` | +0.00% | [+0.00%, +0.00%] | +0.02% |
| `tg-spr18` | 25 | 968,565 | 968,565 | `itc4` | +0.00% | [+0.00%, +0.00%] | +0.13% |

Note: the two `lums` rows are saturated at the seed score under `IgnoreClassrooms=true`; every config returns the same value, so they contribute no headroom and are not evidence of schedule quality.

- Equal-weight instance oracle: **+0.37%**
- Production oracle: **+1.86%**
- ITC oracle: **+0.00%**
- Paired-seed oracle (diagnostic only; seeds are not selectable): **+0.71%**

## 4. Config means vs fixed `itc4`

| Config | Instances | Mean vs `itc4` | Strict wins | Ties |
|---|---:|---:|---:|---:|
| `itc3` | 5 | +0.34% | 1 | 2 |
| `itc3-ils` | 5 | +0.14% | 0 | 2 |
| `itc4` | 5 | +0.00% | 2 | 2 |
| `series-default` | 5 | -1.61% | 0 | 2 |
| `series-ils` | 5 | -1.65% | 0 | 2 |

Best fixed config in this 5-seed sample: **`itc3`** (+0.34% vs `itc4`); leave-one-instance-out selector: **-0.03%**.
Simple domain rule: production `itc3` (+1.86%), ITC `itc4` (+0.00%), mean **+0.37%**.

## 5. Gate

**Decision: `stop`**

config oracle <3% over itc4; selector not worth training

The pre-registered gate was: `<3%` stop; `3–10%` train a selector; `>10%` +10% is theoretically possible. The gate uses the equal-weight per-instance oracle mean, not the best single run.

## 6. Interpretation

The oracle is an upper bound over the measured config set. It is not a deployable policy, and the best single run is not a selector: a learner cannot choose a lucky seed.

If the gate is `stop`, do not train a config-level Jev/JEPA on this data. Keep `itc4` as the deployable configuration; it already gives +11.4% mean over plain GA. The next requirement is a stronger config/action library or more diverse institutions, not another ranker over the same five configs.

The apparent best fixed config (`itc3`) is not a deployment recommendation: its production advantage is a 5-seed point estimate whose paired CI includes zero, and the larger 71-run `itc4` sample remains the stronger evidence. Do not switch the default on this experiment alone.

## 7. Caveats

- One production institution; four ITC instances. This is not a broad multi-institution transfer test.
- ITC scores exclude rooms (`IgnoreClassrooms=true`). The command is the same as the earlier portfolio pilot; an official room-aware score would require post-hoc room repair and scoring.
- 60 s only. A 600 s run was not done because the 60 s gate did not show a capturable margin.
- Five seeds per cell. Production run variance is large; the 5-seed point estimates do not replace the larger 71-run `itc4` production sample. Do not switch the production default on this sample alone.
- The oracle uses the same measured actions/configs; it cannot reveal a better config that was never run.
