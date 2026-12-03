#!/bin/bash
# Power-guarded multi-instance v3 transition collector (AcaTime + certified ITC-2019 + optional Round-2 DAgger policy).
# Writes strictly under experiments/learned-search/data/move-transitions-v3/{train,eval-zero-shot}/.
set -u

NEW=/Users/daniilmiroshnykov/code/dotnet/AcaTime.Common
OUT_ROOT=${OUT_ROOT:-$NEW/experiments/learned-search/data/move-transitions-v3}
EXPECTED_LPM=${EXPECTED_LPM:-0}
POLICY=${POLICY:-stage1} # stage1 or dagger
MODEL_FILE=${MODEL_FILE:-$NEW/experiments/learned-search/data/move-jepa-v2-model.json}
TIMEOUT=${TIMEOUT:-60}
TRAIN_DATASETS=${TRAIN_DATASETS:-"inst1 tg-fal17"}
EVAL_DATASETS=${EVAL_DATASETS:-"inst2-s3 tg-spr18"}
EXTRA_PARAMS=${EXTRA_PARAMS:-""}
LOG=$OUT_ROOT/collect-${POLICY}.log

mkdir -p "$OUT_ROOT/train" "$OUT_ROOT/eval-zero-shot"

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

dataset_spec() { # prints DATA_PATH|CHEAP_EVAL|SEED_PARAM|SEEDS
  case "$1" in
    inst1)
      echo "$NEW/benchmark-results/cheapeval-bench-20260830/api-scheduledata.json|CheapEvaluation=true||101 102 103 104 105 106 107 108 109 110 111 112"
      ;;
    tg-fal17)
      echo "$NEW/itc2019-benchmark/out/tg-fal17/api-scheduledata-roomaware.json||SeedSchedule=$NEW/itc2019-benchmark/out/tg-fal17/seed-7800-run.json|301 302 303 304 305 306"
      ;;
    tg-spr18)
      echo "$NEW/itc2019-benchmark/out/tg-spr18/api-scheduledata-roomaware.json||SeedSchedule=$NEW/itc2019-benchmark/out/tg-spr18/seed-23148-run.json|401 402 403 404 405 406"
      ;;
    inst2-s3)
      echo "$NEW/benchmark-results/cheapeval-bench-20260830/api-scheduledata-s3.json|CheapEvaluation=true||201 202 203 204 205 206"
      ;;
    lums-fal17)
      echo "$NEW/itc2019-benchmark/out/lums-fal17/api-scheduledata-roomaware.json||SeedSchedule=$NEW/itc2019-benchmark/out/lums-fal17/test/run-seed-1602.json|501 502"
      ;;
    *)
      echo "Unknown dataset=$1" >&2
      return 1
      ;;
  esac
}

POLICY_PARAMS="EvictChainTopologyHeuristic=true"
if [ "$POLICY" = "dagger" ]; then
  if [ ! -f "$MODEL_FILE" ]; then
    echo "Missing MODEL_FILE=$MODEL_FILE for POLICY=dagger" >&2
    exit 1
  fi
  POLICY_PARAMS="EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaModelFile=$MODEL_FILE"
elif [ "$POLICY" != "stage1" ]; then
  echo "Unknown POLICY=$POLICY (expected stage1 or dagger)" >&2
  exit 1
fi

run_collect() { # $1=split_dir $2=ds_name $3=seed $4=data $5=cheap $6=seed_param
  local split_dir=$1 ds_name=$2 seed=$3 data=$4 cheap=$5 seed_param=$6
  local name="${ds_name}-${POLICY}-s${seed}"
  local jsonl="$split_dir/${name}.jsonl"
  local rundir="$split_dir/run-${name}"
  local runlog="$split_dir/run-${name}.log"

  if [ -f "$jsonl" ] && [ "$(wc -l < "$jsonl")" -ge 50 ]; then
    echo "[$name] skip (already $(wc -l < "$jsonl") groups)" >> "$LOG"
    return 0
  fi

  check_power_mode "before $name"
  mkdir -p "$rundir"
  : > "$runlog"

  local base="MaxIterations=1 TimeoutInSeconds=$TIMEOUT ResultsCount=1 InitialPopulationSize=1 GeneticIterations=100000 IgnoreClassrooms=true Adapter=itc ExtraItcOperators=4"
  local log_params="MoveLogEnabled=true MoveLogEveryNIterations=4 MoveLogMaxGroups=500 MoveLogMaxCandidates=12 MoveLogComputeDelta2=true MoveLogFile=$jsonl SnapshotRunId=$name"

  (cd "$NEW" && dotnet run --project itc2019-benchmark/runner -c Release --no-build -- \
    "$data" "$rundir" genetic $base $cheap $seed_param $POLICY_PARAMS $log_params $EXTRA_PARAMS RandomSeed="$seed" > "$runlog" 2>&1)
  local rc=$?

  check_power_mode "after $name"
  if [ $rc -ne 0 ]; then
    echo "[$name] ERROR exit=$rc (see $runlog)" | tee -a "$LOG" >&2
    return $rc
  fi

  local lines=0
  [ -f "$jsonl" ] && lines=$(wc -l < "$jsonl")
  grep -E "STATS|CHEAP-PROFILING|MOVE-JEPA" "$runlog" | sed "s/^/[$name] /" >> "$LOG" || true
  echo "[$name] done groups=$lines ($(date +%H:%M:%S))" >> "$LOG"
}

check_power_mode "start collect_v3_multi"
echo "COLLECT-V3-START $(date) policy=$POLICY lpm=$EXPECTED_LPM train='$TRAIN_DATASETS' eval='$EVAL_DATASETS' extra='$EXTRA_PARAMS'" >> "$LOG"

for ds in $TRAIN_DATASETS; do
  spec=$(dataset_spec "$ds") || exit 1
  IFS='|' read -r data cheap seed_param seeds <<< "$spec"
  for seed in $seeds; do
    run_collect "$OUT_ROOT/train" "$ds" "$seed" "$data" "$cheap" "$seed_param" || exit $?
  done
done

for ds in $EVAL_DATASETS; do
  spec=$(dataset_spec "$ds") || exit 1
  IFS='|' read -r data cheap seed_param seeds <<< "$spec"
  for seed in $seeds; do
    run_collect "$OUT_ROOT/eval-zero-shot" "$ds" "$seed" "$data" "$cheap" "$seed_param" || exit $?
  done
done

echo "COLLECT-V3-DONE $(date) policy=$POLICY" >> "$LOG"
