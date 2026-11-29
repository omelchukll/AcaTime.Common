#!/bin/bash
# Step-2 A/B: runtime controller with recovery on ALL actions (off)
# vs critic-gated recovery on top-1 only (on). Same itc4 params, 60s,
# 12 paired seeds, interleaved arms in 2 batches of 12 (6 off + 6 on each).
# Log: data/ab-restart/ab-step2.log
NEW=/Users/daniilmiroshnykov/code/dotnet/AcaTime.Common
OUT=$NEW/experiments/learned-search/data/ab-restart
LOG=$OUT/ab-step2.log
CRITIC=$NEW/experiments/learned-search/data/step2_critic_v2_portable.json
mkdir -p "$OUT"

PARAMS="MaxIterations=1 TimeoutInSeconds=60 ResultsCount=1 InitialPopulationSize=1 GeneticIterations=100000 IgnoreClassrooms=true Adapter=itc ExtraItcOperators=4 CheapEvaluation=true RuntimeControllerEnabled=true RuntimeControllerActionSet=continue,perturb,targeted_lns,exact_sub,ejection_chain RuntimeControllerBudgetMs=500 RuntimeControllerRecoveryMs=2000 RuntimeControllerEveryNIterations=10 RuntimeControllerMinStagnation=4 RuntimeControllerMinIntervalMs=8000 RuntimeControllerMaxMilliseconds=30000 RuntimeControllerMinGain=1 RuntimeControllerMaxRecentReward=-1"
DATA=benchmark-results/cheapeval-bench-20260830/api-scheduledata.json

run_one() { # $1=arm $2=seed $3=extra params
  local arm=$1 seed=$2 extra=$3 out=$OUT/run-step2-$arm-s$seed
  mkdir -p "$out"
  (cd "$NEW" && dotnet run --project itc2019-benchmark/runner -c Release --no-build -- \
    "$NEW/$DATA" "$out" genetic $PARAMS RandomSeed=$seed $extra 2>&1 | grep -E "STATS" | sed "s/^/[$arm seed=$seed] /" >> "$LOG")
  echo "[$arm seed=$seed done $(date +%H:%M:%S)]" >> "$LOG"
}

BATCH=${1:-both}
echo "AB-STEP2-START $(date) batch=$BATCH" >> "$LOG"
if [ "$BATCH" = "1" ] || [ "$BATCH" = "both" ]; then
  for seed in 1 2 3 4 5 6; do run_one off "$seed" ""; done
  for seed in 1 2 3 4 5 6; do run_one on "$seed" "RecoveryCriticEnabled=true RecoveryCriticModelFile=$CRITIC RecoveryCriticTopK=1"; done
  echo "AB-STEP2-BATCH1-DONE $(date)" >> "$LOG"
fi
if [ "$BATCH" = "2" ] || [ "$BATCH" = "both" ]; then
  for seed in 7 8 9 10 11 12; do run_one off "$seed" ""; done
  for seed in 7 8 9 10 11 12; do run_one on "$seed" "RecoveryCriticEnabled=true RecoveryCriticModelFile=$CRITIC RecoveryCriticTopK=1"; done
  echo "AB-STEP2-DONE $(date)" >> "$LOG"
fi
