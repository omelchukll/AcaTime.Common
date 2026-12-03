#!/bin/bash
set -u

NEW=/Users/daniilmiroshnykov/code/dotnet/AcaTime.Common
OUT_ROOT=$NEW/experiments/learned-search/data/ab-stage4
DATASET=${DATASET:-inst1}
MODE=${MODE:-both}
EXPECTED_LPM=${EXPECTED_LPM:-0}
EXTRA_JEPA_PARAMS=${EXTRA_JEPA_PARAMS:-""}
MODEL_FILE=$NEW/experiments/learned-search/data/move-jepa-v2-model.json

case "$DATASET" in
  inst1)
    DATA="$NEW/benchmark-results/cheapeval-bench-20260830/api-scheduledata.json"
    ;;
  inst2-s3)
    DATA="$NEW/benchmark-results/cheapeval-bench-20260830/api-scheduledata-s3.json"
    ;;
  *)
    echo "Unknown DATASET=$DATASET (expected inst1 or inst2-s3)" >&2
    exit 1
    ;;
esac

if [ ! -f "$MODEL_FILE" ]; then
  echo "Missing exported model: $MODEL_FILE" >&2
  exit 1
fi

mkdir -p "$OUT_ROOT"
if [ "$EXPECTED_LPM" = "0" ]; then
  LOG="$OUT_ROOT/ab-stage4-${DATASET}.log"
  LPM_TAG=""
else
  LOG="$OUT_ROOT/ab-stage4-${DATASET}-lpm${EXPECTED_LPM}.log"
  LPM_TAG="-lpm${EXPECTED_LPM}"
fi

PARAMS="MaxIterations=1 TimeoutInSeconds=60 ResultsCount=1 InitialPopulationSize=1 GeneticIterations=100000 IgnoreClassrooms=true Adapter=itc ExtraItcOperators=4 CheapEvaluation=true"

check_power_mode() {
  local phase=$1
  local cur_lpm
  cur_lpm=$(pmset -g | awk '/lowpowermode/ {print $2; exit}')
  if [ -z "$cur_lpm" ] || [ "$cur_lpm" != "$EXPECTED_LPM" ]; then
    local batt_info
    batt_info=$(pmset -g batt | tr '\n' ' ')
    echo "ABORTED-LPM-MISMATCH expected=$EXPECTED_LPM actual=${cur_lpm:-unknown} phase='$phase' time='$(date)' batt='$batt_info'" | tee -a "$LOG" >&2
    exit 2
  fi
}

run_one() { # $1=arm $2=seed $3=extra params
  local arm=$1
  local seed=$2
  local extra=$3
  local run_dir="$OUT_ROOT/run-${DATASET}${LPM_TAG}-${arm}-s${seed}"
  local raw_log="$run_dir/stdout.log"

  if [ -f "$LOG" ] && grep -q "^\[${arm} seed=${seed}\] STATS " "$LOG"; then
    echo "[$arm seed=$seed] SKIP-ALREADY-COMPLETE" >> "$LOG"
    return 0
  fi

  check_power_mode "before ${arm} seed=${seed}"
  mkdir -p "$run_dir"
  : > "$raw_log"

  (cd "$NEW" && dotnet run --project itc2019-benchmark/runner -c Release --no-build -- \
    "$DATA" "$run_dir" genetic $PARAMS RandomSeed=$seed $extra > "$raw_log" 2>&1)
  local rc=$?

  check_power_mode "after ${arm} seed=${seed}"

  if [ $rc -ne 0 ]; then
    echo "[$arm seed=$seed] ERROR exit=$rc (see $raw_log)" | tee -a "$LOG" >&2
    return $rc
  fi

  grep -E "STATS |FINISH-DIAG:|MOVE-JEPA:|PROFILING ms:|CHEAP-PROFILING:|warn|fail|Error|Exception|mismatch" "$raw_log" \
    | sed "s/^/[$arm seed=$seed] /" >> "$LOG"
  echo "[$arm seed=$seed done $(date +%H:%M:%S)]" >> "$LOG"
}

case "$MODE" in
  smoke)
    SEEDS="1"
    ;;
  batch1)
    SEEDS="1 2 3 4 5 6"
    ;;
  batch2)
    SEEDS="7 8 9 10 11 12"
    ;;
  both)
    SEEDS="1 2 3 4 5 6 7 8 9 10 11 12"
    ;;
  *)
    echo "Unknown MODE=$MODE (expected smoke|batch1|batch2|both)" >&2
    exit 1
    ;;
esac

check_power_mode "start ${DATASET} ${MODE}"
echo "AB-STAGE4-START $(date) dataset=$DATASET mode=$MODE lpm=$EXPECTED_LPM model=$MODEL_FILE extra_jepa='$EXTRA_JEPA_PARAMS'" >> "$LOG"

for seed in $SEEDS; do
  run_one "stage1" "$seed" "EvictChainTopologyHeuristic=true" || exit $?
  run_one "jepa" "$seed" "EvictChainTopologyHeuristic=true MoveJevJepaEnabled=true MoveJevJepaModelFile=$MODEL_FILE $EXTRA_JEPA_PARAMS" || exit $?
done

echo "AB-STAGE4-DONE $(date) dataset=$DATASET mode=$MODE" >> "$LOG"
