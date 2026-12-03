#!/bin/bash
# Stage 2.1 collector: OP:14 macro-trajectory traces (ItcMacroLnsTraceFile)
# for the Macro-JEPA dataset. NOT a timing A/B: no power-mode gate, but the
# current power state is logged per run. tg-spr18 is collected too but must
# be used as HELD-OUT only (see validate_macro_trace.py manifest).
#
# usage (from repo root, Release build required):
#   experiments/learned-search/collect_macro_traces.sh \
#     <out-dir> [timeout-seconds] [datasets] [seeds]
# defaults: timeout=60 (deployment-matched, A/B runs at TIMEOUT=60)
#           datasets="tg-fal17 tg-fal17-cold tg-spr18" seeds="1 2 3 4 5 6"
#
# Resumable: a run is skipped when its trace file exists and contains a
# header line, so an interruption loses only the in-progress run.
set -u
NEW=/Users/daniilmiroshnykov/code/dotnet/AcaTime.Common
OUT=${1:-$NEW/experiments/learned-search/data/macro-traces}
TIMEOUT=${2:-60}
DATASETS=${3:-"tg-fal17 tg-fal17-cold tg-spr18"}
SEEDS=${4:-"1 2 3 4 5 6"}
LOG="$OUT/collect.log"
mkdir -p "$OUT"

dataset_config() {
  local ds=$1
  case "$ds" in
    tg-fal17)
      DATA="$NEW/itc2019-benchmark/out/tg-fal17/api-scheduledata-roomaware.json"
      DS_EXTRA="SeedSchedule=$NEW/itc2019-benchmark/out/tg-fal17/seed-7800-run.json"
      ITC_META="$NEW/itc2019-benchmark/out/tg-fal17/meta.json"
      ;;
    tg-fal17-cold)
      DATA="$NEW/itc2019-benchmark/out/tg-fal17/api-scheduledata-roomaware.json"
      DS_EXTRA="SeedSchedule=$NEW/itc2019-benchmark/out/tg-fal17/seed-feasibility-run.json"
      ITC_META="$NEW/itc2019-benchmark/out/tg-fal17/meta.json"
      ;;
    tg-spr18)
      DATA="$NEW/itc2019-benchmark/out/tg-spr18/api-scheduledata-roomaware.json"
      DS_EXTRA="SeedSchedule=$NEW/itc2019-benchmark/out/tg-spr18/seed-23148-run.json"
      ITC_META="$NEW/itc2019-benchmark/out/tg-spr18/meta.json"
      ;;
    iku-fal17)
      DATA="$NEW/itc2019-benchmark/out/iku-fal17/api-scheduledata-roomaware.json"
      DS_EXTRA="SeedSchedule=$NEW/experiments/learned-search/data/seeds/seed-iku-fal17-run.json"
      ITC_META="$NEW/itc2019-benchmark/out/iku-fal17/meta.json"
      ;;
    lums-fal17)
      DATA="$NEW/itc2019-benchmark/out/lums-fal17/api-scheduledata.json"
      DS_EXTRA="SeedSchedule=$NEW/experiments/learned-search/data/seeds/seed-lums-fal17-run.json"
      ITC_META="$NEW/itc2019-benchmark/out/lums-fal17/meta.json"
      ;;
    lums-spr18)
      DATA="$NEW/itc2019-benchmark/out/lums-spr18/api-scheduledata.json"
      DS_EXTRA="SeedSchedule=$NEW/experiments/learned-search/data/seeds/seed-lums-spr18-run.json"
      ITC_META="$NEW/itc2019-benchmark/out/lums-spr18/meta.json"
      ;;
    *)
      echo "Unknown dataset=$ds" >&2
      return 1
      ;;
  esac
}

for ds in $DATASETS; do
  dataset_config "$ds" || exit 1
  for seed in $SEEDS; do
    name="${ds}-s${seed}"
    trace="$OUT/trace-${name}.ndjson"
    run_dir="$OUT/run-$name"
    if [ -f "$trace" ] && head -c 200 "$trace" | grep -q '"header"'; then
      echo "[$name] trace exists, skipping" >> "$LOG"
      continue
    fi
    mkdir -p "$run_dir"
    lpm=$(pmset -g 2>/dev/null | awk '/lowpowermode/ {print $2; exit}')
    batt=$(pmset -g batt 2>/dev/null | tr '\n' ' ')
    echo "[$name] starting $(date +%H:%M:%S) timeout=${TIMEOUT}s lpm=${lpm:-?} batt=$batt" >> "$LOG"
    (cd "$NEW" && dotnet run --project itc2019-benchmark/runner -c Release --no-build -- \
      "$DATA" "$run_dir" genetic \
      MaxIterations=1 TimeoutInSeconds="$TIMEOUT" ResultsCount=1 \
      InitialPopulationSize=1 GeneticIterations=1000000 IgnoreClassrooms=true \
      Adapter=itc RandomSeed="$seed" $DS_EXTRA \
      ExtraItcOperators=6 EvictChainTopologyHeuristic=true EvictChainSingleClone=true \
      ItcMetaFile="$ITC_META" ItcJointRoomEnabled=true \
      ItcMacroLnsTraceFile="$trace" \
      > "$run_dir/stdout.log" 2>&1)
    rc=$?
    stats=$(grep "STATS " "$run_dir/stdout.log" | tail -n 1)
    tel=$(grep -o "ITC-LNS:.*" "$run_dir/stdout.log" | tail -n 1)
    drifts=$(grep -o "drifts=[0-9]*" "$run_dir/stdout.log" | tail -n 1)
    echo "[$name] rc=$rc $stats $drifts $tel" >> "$LOG"
    echo "  $name rc=$rc $stats $drifts"
  done
done
echo "collection complete: $OUT" >> "$LOG"
echo "collection complete: $OUT"
