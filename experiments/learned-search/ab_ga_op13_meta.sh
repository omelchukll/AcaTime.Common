#!/bin/bash
# Paired 3-arm 30s benchmark for unified C# GA Core upgrade:
#   1) ga_base      : Pure C# GA (OP:9..12 + Stage 1 topology heuristic + single clone)
#   2) ga_op13      : Pure C# GA + OP:13 simultaneous Cluster Ruin-and-Repair (OP:9..13 cycle)
#   3) ga_op13_meta : C# GA + OP:13 + ContextualMetaController (Discounted LinUCB)
#
# Datasets: tg-fal17-cold (ITC cold), tg-spr18 (ITC warm held-out), inst2-s3 (AcaTime 10k slots).
# Outputs written strictly under experiments/learned-search/data/ab-ga-op13-meta/.
set -u

NEW=/Users/daniilmiroshnykov/code/dotnet/AcaTime.Common
BIN="$NEW/itc2019-benchmark/runner/bin/Release/net9.0/AcaTime.ItcRunner"
OUT_ROOT="$NEW/experiments/learned-search/data/ab-ga-op13-meta"
TIMEOUT=${TIMEOUT:-30}
EXPECTED_LPM=${EXPECTED_LPM:-0}
SEEDS=${SEEDS:-"1 2 3"}
ARMS=${ARMS:-"ga_base ga_op13 ga_op13_meta"}
DATASETS=${DATASETS:-"tg-fal17-cold tg-spr18 inst2-s3"}

if [ ! -x "$BIN" ]; then
  echo "Missing compiled Release runner: $BIN" >&2
  exit 1
fi

check_power_mode() {
  local phase=$1
  local cur_lpm
  cur_lpm=$(pmset -g | awk '/lowpowermode/ {print $2; exit}')
  if [ -z "$cur_lpm" ] || [ "$cur_lpm" != "$EXPECTED_LPM" ]; then
    local batt_info
    batt_info=$(pmset -g batt | tr '\n' ' ')
    echo "ABORTED-LPM-MISMATCH expected=$EXPECTED_LPM actual=${cur_lpm:-unknown} phase='$phase' time='$(date)' batt='$batt_info'" >&2
    exit 2
  fi
}

dataset_config() {
  local ds=$1
  case "$ds" in
    tg-fal17-cold)
      DATA="$NEW/itc2019-benchmark/out/tg-fal17/api-scheduledata-roomaware.json"
      DS_EXTRA="SeedSchedule=$NEW/itc2019-benchmark/out/tg-fal17/seed-feasibility-run.json"
      ITC_XML="$NEW/itc2019-benchmark/data/tg-fal17_reduced.xml"
      ITC_META="$NEW/itc2019-benchmark/out/tg-fal17/meta.json"
      ;;
    tg-spr18)
      DATA="$NEW/itc2019-benchmark/out/tg-spr18/api-scheduledata-roomaware.json"
      DS_EXTRA="SeedSchedule=$NEW/itc2019-benchmark/out/tg-spr18/seed-23148-run.json"
      ITC_XML="$NEW/itc2019-benchmark/data/tg-spr18_reduced.xml"
      ITC_META="$NEW/itc2019-benchmark/out/tg-spr18/meta.json"
      ;;
    inst2-s3)
      DATA="$NEW/benchmark-results/cheapeval-bench-20260830/api-scheduledata-s3.json"
      DS_EXTRA="CheapEvaluation=true"
      ITC_XML=""
      ITC_META=""
      ;;
    *)
      echo "Unknown dataset=$ds" >&2
      return 1
      ;;
  esac
}

arm_params() {
  local arm=$1
  case "$arm" in
    ga_base)
      echo "ExtraItcOperators=4 EvictChainTopologyHeuristic=true EvictChainSingleClone=true"
      ;;
    ga_op13)
      echo "ExtraItcOperators=5 EvictChainTopologyHeuristic=true EvictChainSingleClone=true"
      ;;
    ga_op13_meta)
      echo "ExtraItcOperators=5 EvictChainTopologyHeuristic=true EvictChainSingleClone=true MetaControllerEnabled=true"
      ;;
    *)
      echo "Unknown arm=$arm" >&2
      return 1
      ;;
  esac
}

mkdir -p "$OUT_ROOT"
check_power_mode "start"

for ds in $DATASETS; do
  dataset_config "$ds" || exit 1
  if [ ! -f "$DATA" ]; then
    echo "Missing dataset file: $DATA" >&2
    exit 1
  fi

  ds_dir="$OUT_ROOT/$ds"
  mkdir -p "$ds_dir"
  log="$OUT_ROOT/ab-${ds}-t${TIMEOUT}.log"
  : > "$log"

  echo "=== DATASET: $ds (timeout=${TIMEOUT}s) ==="
  echo "START $(date) dataset=$ds timeout=$TIMEOUT lpm=$EXPECTED_LPM" >> "$log"

  for seed in $SEEDS; do
    for arm in $ARMS; do
      arm_extra=$(arm_params "$arm") || exit 1
      run_dir="$ds_dir/run-${arm}-s${seed}"
      raw_log="$run_dir/stdout.log"
      rm -rf "$run_dir"
      mkdir -p "$run_dir"

      check_power_mode "before ${ds} ${arm} s${seed}"
      (cd "$NEW" && "$BIN" "$DATA" "$run_dir" genetic \
        MaxIterations=1 TimeoutInSeconds="$TIMEOUT" ResultsCount=1 \
        InitialPopulationSize=1 GeneticIterations=100000 IgnoreClassrooms=true \
        Adapter=itc RandomSeed="$seed" $DS_EXTRA $arm_extra > "$raw_log" 2>&1)
      rc=$?
      check_power_mode "after ${ds} ${arm} s${seed}"

      if [ $rc -ne 0 ]; then
        echo "[$ds $arm s$seed] ERROR exit=$rc (see $raw_log)" | tee -a "$log" >&2
        exit $rc
      fi

      grep -E "STATS |FINISH-DIAG:|META-CTRL:|PROFILING ms:|CHEAP-PROFILING:|warn|fail|Error|Exception|mismatch" "$raw_log" \
        | sed "s/^/[$arm seed=$seed] /" >> "$log"
      echo "[$arm seed=$seed done $(date +%H:%M:%S)]" >> "$log"
      stats_line=$(grep "STATS " "$raw_log" | tail -n 1)
      echo "  [$ds] $arm seed=$seed -> $stats_line"
    done
  done

  if [ -n "$ITC_XML" ]; then
    score_out="$ds_dir/scores.jsonl"
    : > "$score_out"
    (cd "$NEW" && python3 "$NEW/experiments/learned-search/score_itc_runs.py" \
      --dir "$ds_dir" --instance-xml "$ITC_XML" --meta "$ITC_META" --out "$score_out") \
      | sed "s/^/  [score $ds] /"
  fi
done

echo "ALL BENCHMARK RUNS COMPLETED cleanly at $(date)."
