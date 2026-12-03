#!/bin/bash
# Power-guarded, resumable A/B runner for Milestone 1 & Milestone 2 Jev-JEPA v3 across AcaTime and certified ITC-2019.
# Only reads datasets/seeds under benchmark-results/ and itc2019-benchmark/out/; writes all logs/outputs strictly under
# experiments/learned-search/data/ab-v3/.
set -u

NEW=/Users/daniilmiroshnykov/code/dotnet/AcaTime.Common
OUT_ROOT=$NEW/experiments/learned-search/data/ab-v3
DATASET=${DATASET:-inst2-s3}
MODE=${MODE:-both}
TIMEOUT=${TIMEOUT:-60}
EXPECTED_LPM=${EXPECTED_LPM:-0}
ARMS=${ARMS:-"stage1_fair port port_tta"}
MODEL_FILE=${MODEL_FILE:-$NEW/experiments/learned-search/data/move-jepa-v2-model.json}
V3_MODEL_FILE=${V3_MODEL_FILE:-$NEW/experiments/learned-search/data/move-jepa-v3-model.json}
VALUE_ONLY_MODEL_FILE=${VALUE_ONLY_MODEL_FILE:-$NEW/experiments/learned-search/data/move-jepa-v3-valueonly-model.json}
V31_MODEL_FILE=${V31_MODEL_FILE:-$NEW/experiments/learned-search/data/move-jepa-v31-model.json}
V31_VO_MODEL_FILE=${V31_VO_MODEL_FILE:-$NEW/experiments/learned-search/data/move-jepa-v31-valueonly-model.json}
V33_MODEL_FILE=${V33_MODEL_FILE:-$NEW/experiments/learned-search/data/move-jepa-v33-model.json}
V33_VO_MODEL_FILE=${V33_VO_MODEL_FILE:-$NEW/experiments/learned-search/data/move-jepa-v33-valueonly-model.json}
V35_MODEL_FILE=${V35_MODEL_FILE:-$NEW/experiments/learned-search/data/move-jepa-v35-model.json}
V35_VO_MODEL_FILE=${V35_VO_MODEL_FILE:-$NEW/experiments/learned-search/data/move-jepa-v35-valueonly-model.json}
EXTRA_PARAMS=${EXTRA_PARAMS:-""}

SEED_PARAM=""
CHEAP_EVAL="CheapEvaluation=true"
case "$DATASET" in
  inst1)
    DATA="$NEW/benchmark-results/cheapeval-bench-20260830/api-scheduledata.json"
    ;;
  inst2-s3)
    DATA="$NEW/benchmark-results/cheapeval-bench-20260830/api-scheduledata-s3.json"
    ;;
  tg-fal17)
    DATA="$NEW/itc2019-benchmark/out/tg-fal17/api-scheduledata-roomaware.json"
    SEED_PARAM="SeedSchedule=$NEW/itc2019-benchmark/out/tg-fal17/seed-7800-run.json"
    CHEAP_EVAL=""
    ;;
  tg-fal17-cold)
    DATA="$NEW/itc2019-benchmark/out/tg-fal17/api-scheduledata-roomaware.json"
    SEED_PARAM="SeedSchedule=$NEW/itc2019-benchmark/out/tg-fal17/seed-feasibility-run.json"
    CHEAP_EVAL=""
    ;;
  tg-fal17-11k)
    DATA="$NEW/itc2019-benchmark/out/tg-fal17/api-scheduledata-roomaware.json"
    SEED_PARAM="SeedSchedule=$NEW/itc2019-benchmark/out/tg-fal17/seed-11450-run.json"
    CHEAP_EVAL=""
    ;;
  tg-spr18)
    DATA="$NEW/itc2019-benchmark/out/tg-spr18/api-scheduledata-roomaware.json"
    SEED_PARAM="SeedSchedule=$NEW/itc2019-benchmark/out/tg-spr18/seed-23148-run.json"
    CHEAP_EVAL=""
    ;;
  lums-fal17)
    DATA="$NEW/itc2019-benchmark/out/lums-fal17/api-scheduledata-roomaware.json"
    SEED_PARAM="SeedSchedule=$NEW/itc2019-benchmark/out/lums-fal17/test/run-seed-1602.json"
    CHEAP_EVAL=""
    ;;
  lums-spr18)
    DATA="$NEW/itc2019-benchmark/out/lums-spr18/api-scheduledata.json"
    SEED_PARAM="SeedSchedule=$NEW/itc2019-benchmark/out/lums-spr18/test/run-seed-826.json"
    CHEAP_EVAL=""
    ;;
  *)
    echo "Unknown DATASET=$DATASET (expected inst1|inst2-s3|tg-fal17|tg-spr18|lums-fal17|lums-spr18)" >&2
    exit 1
    ;;
esac

if [ ! -f "$DATA" ]; then
  echo "Missing dataset file: $DATA" >&2
  exit 1
fi

mkdir -p "$OUT_ROOT"
if [ "$EXPECTED_LPM" = "0" ]; then
  LOG="$OUT_ROOT/ab-v3-${DATASET}-t${TIMEOUT}.log"
  LPM_TAG=""
else
  LOG="$OUT_ROOT/ab-v3-${DATASET}-t${TIMEOUT}-lpm${EXPECTED_LPM}.log"
  LPM_TAG="-lpm${EXPECTED_LPM}"
fi

BASE_PARAMS="MaxIterations=1 TimeoutInSeconds=$TIMEOUT ResultsCount=1 InitialPopulationSize=1 GeneticIterations=100000 IgnoreClassrooms=true Adapter=itc ExtraItcOperators=4 $CHEAP_EVAL $SEED_PARAM $EXTRA_PARAMS"

arm_params() {
  local arm=$1
  case "$arm" in
    default)
      echo ""
      ;;
    stage1)
      echo "EvictChainTopologyHeuristic=true"
      ;;
    stage1_fair)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true"
      ;;
    jepa_v2)
      echo "EvictChainTopologyHeuristic=true MoveJevJepaEnabled=true MoveJevJepaModelFile=$MODEL_FILE"
      ;;
    port)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaModelFile=$MODEL_FILE"
      ;;
    port_tta)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaModelFile=$MODEL_FILE"
      ;;
    port_full)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaTunnelEnabled=true MoveJevJepaLatentIlsEnabled=true MoveJevJepaModelFile=$MODEL_FILE"
      ;;
    port_tta_v3)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaModelFile=$V3_MODEL_FILE"
      ;;
    port_tta_vo3)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaModelFile=$VALUE_ONLY_MODEL_FILE"
      ;;
    value_only_v3)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaTunnelEnabled=true MoveJevJepaLatentIlsEnabled=true MoveJevJepaModelFile=$VALUE_ONLY_MODEL_FILE"
      ;;
    jepa_v3_full)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaTunnelEnabled=true MoveJevJepaLatentIlsEnabled=true MoveJevJepaModelFile=$V3_MODEL_FILE"
      ;;
    v31_tta)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaAdaptiveTopK=true MoveJevJepaModelFile=$V31_MODEL_FILE"
      ;;
    v31_vo)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaAdaptiveTopK=true MoveJevJepaModelFile=$V31_VO_MODEL_FILE"
      ;;
    v31_full)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaAdaptiveTopK=true MoveJevJepaTunnelEnabled=true MoveJevJepaLatentIlsEnabled=true MoveJevJepaModelFile=$V31_MODEL_FILE"
      ;;
    v32_tta)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaAdaptiveTopK=true MoveJevJepaModelFile=$V31_MODEL_FILE"
      ;;
    v32_vo)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaAdaptiveTopK=true MoveJevJepaModelFile=$V31_VO_MODEL_FILE"
      ;;
    v32_gate)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaAdaptiveTopK=true MoveJevJepaAutoGate=true MoveJevJepaModelFile=$V31_MODEL_FILE"
      ;;
    v32_full)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaAdaptiveTopK=true MoveJevJepaAutoGate=true MoveJevJepaTunnelEnabled=true MoveJevJepaTunnelMinStagnation=20 MoveJevJepaTunnelMinNetPred=0.15 MoveJevJepaLatentIlsEnabled=true MoveJevJepaLatentIlsMinStagnation=40 MoveJevJepaModelFile=$V31_MODEL_FILE"
      ;;
    v32b_tta)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaAdaptiveTopK=true MoveJevJepaModelFile=$V31_MODEL_FILE"
      ;;
    v32b_vo)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaAdaptiveTopK=true MoveJevJepaModelFile=$V31_VO_MODEL_FILE"
      ;;
    v32b_gate)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaAdaptiveTopK=true MoveJevJepaAutoGate=true MoveJevJepaModelFile=$V31_MODEL_FILE"
      ;;
    v32b_full)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaAdaptiveTopK=true MoveJevJepaAutoGate=true MoveJevJepaTunnelEnabled=true MoveJevJepaTunnelMinStagnation=20 MoveJevJepaTunnelMinNetPred=0.15 MoveJevJepaLatentIlsEnabled=true MoveJevJepaLatentIlsMinStagnation=40 MoveJevJepaModelFile=$V31_MODEL_FILE"
      ;;
    v32c_tta)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaAdaptiveTopK=true MoveJevJepaModelFile=$V31_MODEL_FILE"
      ;;
    v32c_vo)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaAdaptiveTopK=true MoveJevJepaModelFile=$V31_VO_MODEL_FILE"
      ;;
    v32c_gate)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaAdaptiveTopK=true MoveJevJepaAutoGate=true MoveJevJepaModelFile=$V31_MODEL_FILE"
      ;;
    v32c_vo_gate)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaAdaptiveTopK=true MoveJevJepaAutoGate=true MoveJevJepaModelFile=$V31_VO_MODEL_FILE"
      ;;
    stage1_slotval)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaSlotValueHeatEnabled=true"
      ;;
    v33_tta)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaAdaptiveTopK=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaModelFile=$V31_MODEL_FILE"
      ;;
    v33_gate)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaAdaptiveTopK=true MoveJevJepaAutoGate=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaModelFile=$V31_MODEL_FILE"
      ;;
    v33_vo_gate)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaAdaptiveTopK=true MoveJevJepaAutoGate=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaModelFile=$V31_VO_MODEL_FILE"
      ;;
    v33b_tta)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaAdaptiveTopK=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaModelFile=$V33_MODEL_FILE"
      ;;
    v33b_gate)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaAdaptiveTopK=true MoveJevJepaAutoGate=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaModelFile=$V33_MODEL_FILE"
      ;;
    v33b_gate_k3)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaAdaptiveTopK=false MoveJevJepaGlobalTopK=3 MoveJevJepaAutoGate=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaModelFile=$V33_MODEL_FILE"
      ;;
    v33b_vo_gate)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaAdaptiveTopK=true MoveJevJepaAutoGate=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaModelFile=$V33_VO_MODEL_FILE"
      ;;
    stage1_mem)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaSeriesMemoryEnabled=true"
      ;;
    v34_jepa)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaAdaptiveTopK=true MoveJevJepaMaxGlobalTopK=10 MoveJevJepaPortfolioSeries=6 MoveJevJepaSkipOp11=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaSeriesMemoryEnabled=true MoveJevJepaModelFile=$V33_MODEL_FILE"
      ;;
    v34_gate)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaAdaptiveTopK=true MoveJevJepaMaxGlobalTopK=10 MoveJevJepaPortfolioSeries=6 MoveJevJepaSkipOp11=true MoveJevJepaAutoGate=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaSeriesMemoryEnabled=true MoveJevJepaModelFile=$V33_MODEL_FILE"
      ;;
    v34_tunnel)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaAdaptiveTopK=true MoveJevJepaMaxGlobalTopK=10 MoveJevJepaPortfolioSeries=6 MoveJevJepaSkipOp11=true MoveJevJepaTunnelEnabled=true MoveJevJepaTunnelMinStagnation=12 MoveJevJepaTunnelMinNetPred=0.05 MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaSeriesMemoryEnabled=true MoveJevJepaModelFile=$V33_MODEL_FILE"
      ;;
    v34_vo_gate)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaAdaptiveTopK=true MoveJevJepaMaxGlobalTopK=10 MoveJevJepaPortfolioSeries=6 MoveJevJepaSkipOp11=true MoveJevJepaAutoGate=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaSeriesMemoryEnabled=true MoveJevJepaModelFile=$V33_VO_MODEL_FILE"
      ;;
    v35_wide)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaStrictPosTta=true MoveJevJepaAdaptiveTopK=false MoveJevJepaPortfolioSeries=16 MoveJevJepaGlobalTopK=8 MoveJevJepaCostPenalty=0.20 MoveJevJepaSkipOp11=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaSeriesMemoryEnabled=true MoveJevJepaModelFile=$V35_MODEL_FILE"
      ;;
    v35_wide_nomem)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaStrictPosTta=true MoveJevJepaAdaptiveTopK=false MoveJevJepaPortfolioSeries=16 MoveJevJepaGlobalTopK=8 MoveJevJepaCostPenalty=0.20 MoveJevJepaSkipOp11=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaModelFile=$V35_MODEL_FILE"
      ;;
    v35_wide_gate)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaStrictPosTta=true MoveJevJepaAdaptiveTopK=false MoveJevJepaPortfolioSeries=16 MoveJevJepaGlobalTopK=8 MoveJevJepaCostPenalty=0.20 MoveJevJepaSkipOp11=true MoveJevJepaAutoGate=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaSeriesMemoryEnabled=true MoveJevJepaModelFile=$V35_MODEL_FILE"
      ;;
    v35_wide_vo)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaStrictPosTta=true MoveJevJepaAdaptiveTopK=false MoveJevJepaPortfolioSeries=16 MoveJevJepaGlobalTopK=8 MoveJevJepaCostPenalty=0.20 MoveJevJepaSkipOp11=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaSeriesMemoryEnabled=true MoveJevJepaModelFile=$V35_VO_MODEL_FILE"
      ;;
    v35_fast)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaStrictPosTta=true MoveJevJepaAdaptiveTopK=false MoveJevJepaPortfolioSeries=8 MoveJevJepaGlobalTopK=4 MoveJevJepaCostPenalty=0.20 MoveJevJepaSkipOp11=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaSeriesMemoryEnabled=true MoveJevJepaModelFile=$V35_MODEL_FILE"
      ;;
    v35_fast_gate)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaStrictPosTta=true MoveJevJepaAdaptiveTopK=false MoveJevJepaPortfolioSeries=8 MoveJevJepaGlobalTopK=4 MoveJevJepaCostPenalty=0.20 MoveJevJepaSkipOp11=true MoveJevJepaAutoGate=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaSeriesMemoryEnabled=true MoveJevJepaModelFile=$V35_MODEL_FILE"
      ;;
    stage1f_fair)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true"
      ;;
    stage1f_slotval)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaSlotValueHeatEnabled=true"
      ;;
    stage1f_mem)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaSeriesMemoryEnabled=true"
      ;;
    v35f_wide)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaStrictPosTta=true MoveJevJepaAdaptiveTopK=false MoveJevJepaPortfolioSeries=16 MoveJevJepaGlobalTopK=8 MoveJevJepaCostPenalty=0.20 MoveJevJepaSkipOp11=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaSeriesMemoryEnabled=true MoveJevJepaModelFile=$V35_MODEL_FILE"
      ;;
    v35f_wide_c5)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaStrictPosTta=true MoveJevJepaAdaptiveTopK=false MoveJevJepaPortfolioSeries=16 MoveJevJepaGlobalTopK=6 MoveJevJepaCostPenalty=0.50 MoveJevJepaSkipOp11=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaSeriesMemoryEnabled=true MoveJevJepaModelFile=$V35_MODEL_FILE"
      ;;
    v35f_wide_gate)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaStrictPosTta=true MoveJevJepaAdaptiveTopK=false MoveJevJepaPortfolioSeries=16 MoveJevJepaGlobalTopK=8 MoveJevJepaCostPenalty=0.20 MoveJevJepaSkipOp11=true MoveJevJepaAutoGate=true MoveJevJepaSlotValueHeatEnabled=true MoveJevJepaSeriesMemoryEnabled=true MoveJevJepaModelFile=$V35_MODEL_FILE"
      ;;
    v32c_full)
      echo "EvictChainTopologyHeuristic=true EvictChainSingleClone=true MoveJevJepaEnabled=true MoveJevJepaPortfolioEnabled=true MoveJevJepaOnlineAdapterEnabled=true MoveJevJepaAdaptiveTopK=true MoveJevJepaAutoGate=true MoveJevJepaTunnelEnabled=true MoveJevJepaTunnelMinStagnation=20 MoveJevJepaTunnelMinNetPred=0.15 MoveJevJepaLatentIlsEnabled=true MoveJevJepaLatentIlsMinStagnation=40 MoveJevJepaModelFile=$V31_MODEL_FILE"
      ;;
    *)
      echo "Unknown arm=$arm" >&2
      return 1
      ;;
  esac
}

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

run_one() { # $1=arm $2=seed $3=arm_extra
  local arm=$1 seed=$2 arm_extra=$3
  local run_dir="$OUT_ROOT/run-${DATASET}-t${TIMEOUT}${LPM_TAG}-${arm}-s${seed}"
  local raw_log="$run_dir/stdout.log"

  if [ -f "$LOG" ] && grep -q "^\[${arm} seed=${seed}\] STATS " "$LOG"; then
    echo "[$arm seed=$seed] SKIP-ALREADY-COMPLETE" >> "$LOG"
    return 0
  fi

  check_power_mode "before ${arm} seed=${seed}"
  mkdir -p "$run_dir"
  : > "$raw_log"

  (cd "$NEW" && dotnet run --project itc2019-benchmark/runner -c Release --no-build -- \
    "$DATA" "$run_dir" genetic $BASE_PARAMS RandomSeed="$seed" $arm_extra > "$raw_log" 2>&1)
  local rc=$?

  check_power_mode "after ${arm} seed=${seed}"

  if [ $rc -ne 0 ]; then
    echo "[$arm seed=$seed] ERROR exit=$rc (see $raw_log)" | tee -a "$LOG" >&2
    return $rc
  fi

  grep -E "STATS |FINISH-DIAG:|MOVE-JEPA:|MOVE-JEPA-TTA:|MOVE-JEPA-ILS:|MOVE-JEPA-GATE:|MOVE-JEPA-MEM:|PROFILING ms:|CHEAP-PROFILING:|warn|fail|Error|Exception|mismatch" "$raw_log" \
    | sed "s/^/[$arm seed=$seed] /" >> "$LOG"
  echo "[$arm seed=$seed done $(date +%H:%M:%S)]" >> "$LOG"
}

if [ -z "${SEEDS:-}" ]; then
  case "$MODE" in
    smoke) SEEDS="1" ;;
    batch1) SEEDS="1 2 3 4 5 6" ;;
    batch2) SEEDS="7 8 9 10 11 12" ;;
    both) SEEDS="1 2 3 4 5 6 7 8 9 10 11 12" ;;
    *)
      echo "Unknown MODE=$MODE (expected smoke|batch1|batch2|both)" >&2
      exit 1
      ;;
  esac
fi

check_power_mode "start ${DATASET} ${MODE}"
echo "AB-V3-START $(date) dataset=$DATASET timeout=$TIMEOUT mode=$MODE lpm=$EXPECTED_LPM arms='$ARMS'" >> "$LOG"

for seed in $SEEDS; do
  for arm in $ARMS; do
    p=$(arm_params "$arm") || exit 1
    run_one "$arm" "$seed" "$p" || exit $?
  done
done

echo "AB-V3-DONE $(date) dataset=$DATASET mode=$MODE" >> "$LOG"
