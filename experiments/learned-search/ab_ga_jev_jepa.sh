#!/bin/bash
# Paired 3-arm benchmark for unified C# GA Core + OP:13 + ContextualMetaController + MoveJevJepa v3.5:
#   1) ga_base          : Pure C# GA (OP:9..12 + Stage 1 topology heuristic + single clone)
#   2) ga_op13_meta     : C# GA + OP:13 ClusterRuin + ContextualMetaController (no neural JEPA)
#   3) ga_jev_jepa_meta : C# GA + OP:13 ClusterRuin + ContextualMetaController + MoveJevJepaModel v3.5
#                         (Online TTA + StrictPosTta + SlotValueHeat + SeriesMemory + SkipOp11)
#
# Datasets: tg-fal17-cold (ITC cold), tg-spr18 (ITC warm held-out), inst2-s3 (AcaTime 10k slots).
# Outputs written strictly under $OUT_ROOT (default: experiments/learned-search/data/ab-ga-jev-jepa).
set -u

NEW=/Users/daniilmiroshnykov/code/dotnet/AcaTime.Common
BIN="$NEW/itc2019-benchmark/runner/bin/Release/net9.0/AcaTime.ItcRunner"
OUT_ROOT=${OUT_ROOT:-"$NEW/experiments/learned-search/data/ab-ga-jev-jepa"}
V35_MODEL_FILE=${V35_MODEL_FILE:-"$NEW/experiments/learned-search/data/move-jepa-v35-model.json"}
V4_MODEL_FILE=${V4_MODEL_FILE:-"$NEW/experiments/learned-search/data/move-jepa-v4-model.json"}
PY_NUMPY=${PY_NUMPY:-"/Library/Frameworks/Python.framework/Versions/3.11/bin/python3"}
TIMEOUT=${TIMEOUT:-30}
EXPECTED_LPM=${EXPECTED_LPM:-0}
SEEDS=${SEEDS:-"1 2 3"}
ARMS=${ARMS:-"ga_base ga_op13_meta ga_jev_jepa_meta"}
DATASETS=${DATASETS:-"tg-fal17-cold tg-spr18 inst2-s3"}

if [ ! -x "$BIN" ]; then
  echo "Missing compiled Release runner: $BIN" >&2
  exit 1
fi
if [ ! -f "$V35_MODEL_FILE" ]; then
  echo "Missing MoveJevJepa v3.5 model file: $V35_MODEL_FILE" >&2
  exit 1
fi
if [ ! -x "$PY_NUMPY" ]; then
  echo "Missing numpy-capable Python interpreter: $PY_NUMPY" >&2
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
    tg-fal17)
      DATA="$NEW/itc2019-benchmark/out/tg-fal17/api-scheduledata-roomaware.json"
      DS_EXTRA="SeedSchedule=$NEW/itc2019-benchmark/out/tg-fal17/seed-7800-run.json"
      ITC_XML="$NEW/itc2019-benchmark/data/tg-fal17_reduced.xml"
      ITC_META="$NEW/itc2019-benchmark/out/tg-fal17/meta.json"
      ;;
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
    ga_op13_meta)
      echo "ExtraItcOperators=5 EvictChainTopologyHeuristic=true EvictChainSingleClone=true MetaControllerEnabled=true"
      ;;
    ga_jev_jepa_meta)
      echo "ExtraItcOperators=5 EvictChainTopologyHeuristic=true EvictChainSingleClone=true MetaControllerEnabled=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaStrictPosTta=true MoveJevJepaAdaptiveTopK=false MoveJevJepaPortfolioSeries=16 MoveJevJepaGlobalTopK=8 MoveJevJepaCostPenalty=0.20 MoveJevJepaSkipOp11=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaSeriesMemoryEnabled=true MoveJevJepaModelFile=$V35_MODEL_FILE"
      ;;
    ga_jev_jepa_gate)
      echo "ExtraItcOperators=5 EvictChainTopologyHeuristic=true EvictChainSingleClone=true MetaControllerEnabled=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaStrictPosTta=true MoveJevJepaAdaptiveTopK=false MoveJevJepaPortfolioSeries=16 MoveJevJepaGlobalTopK=8 MoveJevJepaCostPenalty=0.20 MoveJevJepaSkipOp11=true MoveJevJepaAutoGate=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaSeriesMemoryEnabled=true MoveJevJepaModelFile=$V35_MODEL_FILE"
      ;;
    ga_barrier_meta)
      echo "ExtraItcOperators=5 EvictChainTopologyHeuristic=true EvictChainSingleClone=true MetaControllerEnabled=true BarrierAcceptanceMode=gd_lahc ConflictMemoryEnabled=true ClusterRuinCohortEnabled=true"
      ;;
    ga_barrier_jepa)
      echo "ExtraItcOperators=5 EvictChainTopologyHeuristic=true EvictChainSingleClone=true MetaControllerEnabled=true BarrierAcceptanceMode=gd_lahc ConflictMemoryEnabled=true ClusterRuinCohortEnabled=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaStrictPosTta=true MoveJevJepaAdaptiveTopK=false MoveJevJepaPortfolioSeries=16 MoveJevJepaGlobalTopK=8 MoveJevJepaCostPenalty=0.20 MoveJevJepaSkipOp11=true MoveJevJepaAutoGate=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaSeriesMemoryEnabled=true LatentBarrierWeight=0.50 MoveJevJepaModelFile=$V35_MODEL_FILE"
      ;;
    ga_gd_meta)
      echo "ExtraItcOperators=5 EvictChainTopologyHeuristic=true EvictChainSingleClone=true MetaControllerEnabled=true IlsStagnationLimit=0 BarrierAcceptanceMode=gd BarrierStagnationTrigger=25 BarrierEscapeHorizon=60 BarrierMaxDrop=350 BarrierGdRiseRate=0.04 ConflictMemoryEnabled=true ClusterRuinCohortEnabled=true ClusterRuinCohortMaxClasses=16"
      ;;
    ga_gd_jepa)
      echo "ExtraItcOperators=5 EvictChainTopologyHeuristic=true EvictChainSingleClone=true MetaControllerEnabled=true IlsStagnationLimit=0 BarrierAcceptanceMode=gd BarrierStagnationTrigger=25 BarrierEscapeHorizon=60 BarrierMaxDrop=350 BarrierGdRiseRate=0.04 ConflictMemoryEnabled=true ClusterRuinCohortEnabled=true ClusterRuinCohortMaxClasses=16 MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaStrictPosTta=true MoveJevJepaAdaptiveTopK=false MoveJevJepaPortfolioSeries=16 MoveJevJepaGlobalTopK=8 MoveJevJepaCostPenalty=0.20 MoveJevJepaSkipOp11=true MoveJevJepaAutoGate=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaSeriesMemoryEnabled=true LatentBarrierWeight=0.75 MoveJevJepaModelFile=$V35_MODEL_FILE"
      ;;
    ga_v35_tunnel|ga_v4_tunnel)
      local model_file="$V35_MODEL_FILE"
      if [ "$1" = "ga_v4_tunnel" ]; then
        model_file="$V4_MODEL_FILE"
      fi
      if [ ! -f "$model_file" ]; then
        echo "Missing MoveJevJepa model file for $1: $model_file" >&2
        exit 1
      fi
      echo "ExtraItcOperators=5 EvictChainTopologyHeuristic=true EvictChainSingleClone=true MetaControllerEnabled=true IlsStagnationLimit=0 BarrierAcceptanceMode=gd BarrierStagnationTrigger=25 BarrierEscapeHorizon=60 BarrierMaxDrop=350 BarrierGdRiseRate=0.04 ConflictMemoryEnabled=true ClusterRuinCohortEnabled=true ClusterRuinCohortMaxClasses=16 MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaStrictPosTta=true MoveJevJepaAdaptiveTopK=false MoveJevJepaPortfolioSeries=16 MoveJevJepaGlobalTopK=8 MoveJevJepaCostPenalty=0.20 MoveJevJepaSkipOp11=true MoveJevJepaAutoGate=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaSeriesMemoryEnabled=true LatentBarrierWeight=0.75 MoveJevJepaTunnelEnabled=true MoveJevJepaTunnelMinStagnation=4 MoveJevJepaTunnelMaxFollowUps=5 MoveJevJepaTunnelMinNetPred=0.05 MoveJevJepaModelFile=$model_file"
      ;;
    ga_v4_meta)
      if [ ! -f "$V4_MODEL_FILE" ]; then
        echo "Missing MoveJevJepa model file for $1: $V4_MODEL_FILE" >&2
        exit 1
      fi
      echo "ExtraItcOperators=5 EvictChainTopologyHeuristic=true EvictChainSingleClone=true MetaControllerEnabled=true IlsStagnationLimit=0 BarrierAcceptanceMode=gd BarrierStagnationTrigger=25 BarrierEscapeHorizon=50 BarrierMaxDrop=0 BarrierDropScale=2.0 BarrierGdRiseRate=0.05 ConflictMemoryEnabled=true ClusterRuinCohortEnabled=true ClusterRuinCohortMaxClasses=16 MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaStrictPosTta=true MoveJevJepaAdaptiveTopK=false MoveJevJepaPortfolioSeries=16 MoveJevJepaGlobalTopK=8 MoveJevJepaCostPenalty=0.20 MoveJevJepaSkipOp11=true MoveJevJepaAutoGate=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaSeriesMemoryEnabled=true LatentBarrierWeight=0.75 MoveJevJepaTunnelEnabled=true MoveJevJepaTunnelMinStagnation=4 MoveJevJepaTunnelMaxFollowUps=5 MoveJevJepaTunnelMinNetPred=0.05 MoveJevJepaModelFile=$V4_MODEL_FILE"
      ;;
    ga_base_itcinc)
      if [ -z "${ITC_META:-}" ] || [ ! -f "$ITC_META" ]; then
        echo "ga_base_itcinc requires ITC_META for dataset=$ds" >&2
        exit 1
      fi
      echo "ExtraItcOperators=4 EvictChainTopologyHeuristic=true EvictChainSingleClone=true ItcMetaFile=$ITC_META ItcJointRoomEnabled=true"
      ;;
    ga_v4_meta_itcinc)
      if [ ! -f "$V4_MODEL_FILE" ]; then
        echo "Missing MoveJevJepa model file for $1: $V4_MODEL_FILE" >&2
        exit 1
      fi
      if [ -z "${ITC_META:-}" ] || [ ! -f "$ITC_META" ]; then
        echo "ga_v4_meta_itcinc requires ITC_META for dataset=$ds" >&2
        exit 1
      fi
      echo "ExtraItcOperators=5 EvictChainTopologyHeuristic=true EvictChainSingleClone=true MetaControllerEnabled=true IlsStagnationLimit=0 BarrierAcceptanceMode=gd BarrierStagnationTrigger=25 BarrierEscapeHorizon=50 BarrierMaxDrop=0 BarrierDropScale=2.0 BarrierGdRiseRate=0.05 ConflictMemoryEnabled=true ClusterRuinCohortEnabled=true ClusterRuinCohortMaxClasses=16 MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaStrictPosTta=true MoveJevJepaAdaptiveTopK=false MoveJevJepaPortfolioSeries=16 MoveJevJepaGlobalTopK=8 MoveJevJepaCostPenalty=0.20 MoveJevJepaSkipOp11=true MoveJevJepaAutoGate=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaSeriesMemoryEnabled=true LatentBarrierWeight=0.75 MoveJevJepaTunnelEnabled=true MoveJevJepaTunnelMinStagnation=4 MoveJevJepaTunnelMaxFollowUps=5 MoveJevJepaTunnelMinNetPred=0.05 MoveJevJepaModelFile=$V4_MODEL_FILE ItcMetaFile=$ITC_META ItcJointRoomEnabled=true"
      ;;
    ga_lns_itcinc)
      if [ -z "${ITC_META:-}" ] || [ ! -f "$ITC_META" ]; then
        echo "ga_lns_itcinc requires ITC_META for dataset=$ds" >&2
        exit 1
      fi
      echo "ExtraItcOperators=6 EvictChainTopologyHeuristic=true EvictChainSingleClone=true ItcMetaFile=$ITC_META ItcJointRoomEnabled=true"
      ;;
    ga_lns_skip70)
      if [ -z "${ITC_META:-}" ] || [ ! -f "$ITC_META" ]; then
        echo "ga_lns_skip70 requires ITC_META for dataset=$ds" >&2
        exit 1
      fi
      echo "ExtraItcOperators=6 EvictChainTopologyHeuristic=true EvictChainSingleClone=true ItcMetaFile=$ITC_META ItcJointRoomEnabled=true ItcMacroLnsMaxProgressFrac=0.70"
      ;;
    ga_lns_backoff)
      if [ -z "${ITC_META:-}" ] || [ ! -f "$ITC_META" ]; then
        echo "ga_lns_backoff requires ITC_META for dataset=$ds" >&2
        exit 1
      fi
      echo "ExtraItcOperators=6 EvictChainTopologyHeuristic=true EvictChainSingleClone=true ItcMetaFile=$ITC_META ItcJointRoomEnabled=true ItcMacroLnsAdaptiveBackoff=true"
      ;;
    ga_lns_roompolish)
      if [ -z "${ITC_META:-}" ] || [ ! -f "$ITC_META" ]; then
        echo "ga_lns_roompolish requires ITC_META for dataset=$ds" >&2
        exit 1
      fi
      echo "ExtraItcOperators=6 EvictChainTopologyHeuristic=true EvictChainSingleClone=true ItcMetaFile=$ITC_META ItcJointRoomEnabled=true ItcRoomPolishPeriod=${ITC_ROOM_POLISH_PERIOD:-12} ItcRoomPolishMaxClasses=${ITC_ROOM_POLISH_MAX_CLASSES:-96} ItcRoomPolishBudgetMs=${ITC_ROOM_POLISH_BUDGET_MS:-5}"
      ;;
    ga_lns_rp_rand_escape|ga_lns_rp_jev_jepa)
      if [ -z "${ITC_META:-}" ] || [ ! -f "$ITC_META" ]; then
        echo "$arm requires ITC_META for dataset=$ds" >&2
        exit 1
      fi
      local esc_mode="random"
      if [ "$arm" = "ga_lns_rp_jev_jepa" ]; then esc_mode="jev_jepa"; fi
      echo "ExtraItcOperators=6 EvictChainTopologyHeuristic=true EvictChainSingleClone=true ItcMetaFile=$ITC_META ItcJointRoomEnabled=true ItcRoomPolishPeriod=12 ItcRoomPolishMaxClasses=96 ItcRoomPolishBudgetMs=5 ItcBasinEscapeMode=$esc_mode ItcBasinEscapePeriod=${ITC_ESCAPE_PERIOD:-6} ItcBasinEscapeClusterSize=${ITC_ESCAPE_K:-6} ItcBasinEscapeBeta=${ITC_ESCAPE_BETA:-0.5}"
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
        InitialPopulationSize=1 GeneticIterations=1000000 IgnoreClassrooms=true \
        Adapter=itc RandomSeed="$seed" $DS_EXTRA $arm_extra > "$raw_log" 2>&1)
      rc=$?
      check_power_mode "after ${ds} ${arm} s${seed}"

      if [ $rc -ne 0 ]; then
        echo "[$ds $arm s$seed] ERROR exit=$rc (see $raw_log)" | tee -a "$log" >&2
        exit $rc
      fi

      grep -E "STATS |FINISH-DIAG:|META-CTRL:|MOVE-JEPA:|MOVE-JEPA-TTA:|MOVE-JEPA-GATE:|MOVE-JEPA-MEM:|MOVE-JEPA-TABU:|BARRIER-ACC:|CBS:|PROFILING ms:|CHEAP-PROFILING:|warn|fail|Error|Exception|mismatch" "$raw_log" \
        | sed "s/^/[$arm seed=$seed] /" >> "$log"
      echo "[$arm seed=$seed done $(date +%H:%M:%S)]" >> "$log"
      stats_line=$(grep "STATS " "$raw_log" | tail -n 1)
      echo "  [$ds] $arm seed=$seed -> $stats_line"
    done
  done

  if [ -n "$ITC_XML" ]; then
    score_out="$ds_dir/scores-roomopt.jsonl"
    : > "$score_out"
    (cd "$NEW" && "$PY_NUMPY" "$NEW/experiments/learned-search/score_itc_roomopt.py" \
      --dir "$ds_dir" --instance-xml "$ITC_XML" --meta "$ITC_META" --out "$score_out" \
      --rs-time 3 --fb-time 10 --ro-time 8 --seed 1) \
      | sed "s/^/  [score $ds] /"
    score_rc=${PIPESTATUS[0]}
    if [ "$score_rc" -ne 0 ]; then
      echo "[$ds] ERROR scoring exit=$score_rc" | tee -a "$log" >&2
      exit "$score_rc"
    fi
  fi
done

echo "ALL BENCHMARK RUNS COMPLETED cleanly at $(date)."
