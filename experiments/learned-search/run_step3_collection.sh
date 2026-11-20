#!/usr/bin/env bash
# Step-3 data collection, safe to stop and resume.
#
# Usage:
#   bash experiments/learned-search/run_step3_collection.sh
#
# If interrupted, rerun the same command. `--resume` skips completed runs.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$ROOT"
PY="$ROOT/experiments/learned-search/.venv/bin/python"
COLLECT="$ROOT/experiments/learned-search/collect_l3_candidates.py"

"$PY" "$COLLECT" \
  --runs 100 --workers 4 --timeout 60 \
  --budget-ms 2000 --recovery-ms 2000 --max-per-state 6 \
  --min-stagnation 8 --min-interval-ms 20000 \
  --strategy-set targeted_lns,exact_sub,ejection_chain \
  --adapter itc --ignore-classrooms --resume \
  --out-root experiments/learned-search/data/meta-step3-acatime

"$PY" "$COLLECT" \
  --runs 50 --workers 4 --timeout 60 \
  --budget-ms 2000 --recovery-ms 2000 --max-per-state 6 \
  --min-stagnation 0 --min-interval-ms 20000 \
  --strategy-set targeted_lns,exact_sub,ejection_chain \
  --adapter itc --ignore-classrooms \
  --seed-schedule "$ROOT/itc2019-benchmark/out/tg-spr18/seed-23148-run.json" \
  --data itc2019-benchmark/out/tg-spr18/api-scheduledata.json \
  --resume \
  --out-root experiments/learned-search/data/meta-step3-tg-spr18

"$PY" "$COLLECT" \
  --runs 50 --workers 4 --timeout 60 \
  --budget-ms 2000 --recovery-ms 2000 --max-per-state 6 \
  --min-stagnation 0 --min-interval-ms 20000 \
  --strategy-set targeted_lns,exact_sub,ejection_chain \
  --adapter itc --ignore-classrooms \
  --seed-schedule "$ROOT/itc2019-benchmark/out/tg-fal17/seed-7800-run.json" \
  --data itc2019-benchmark/out/tg-fal17/api-scheduledata.json \
  --resume \
  --out-root experiments/learned-search/data/meta-step3-tg-fal17
