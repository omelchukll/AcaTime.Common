#!/bin/bash
# Step-2 v3 A/B (fixed semantics): both arms run the runtime controller with
# KeepPerturbed=true and 250ms recovery. Arm off = recover ALL actions;
# arm on = recovery critic v3 (post-perturbation features) picks top-1.
# 12 paired seeds @60s bench, itc4 params, interleaved arms, 2 batches of 12.
# Log: data/ab-restart/ab-step2-v3.log
NEW=/Users/daniilmiroshnykov/code/dotnet/AcaTime.Common
OUT=$NEW/experiments/learned-search/data/ab-restart
LOG=$OUT/ab-step2-v3.log
CRITIC=$NEW/experiments/learned-search/data/step2_critic_v3.json
mkdir -p "$OUT"

PARAMS="MaxIterations=1 TimeoutInSeconds=60 ResultsCount=1 InitialPopulationSize=1 GeneticIterations=100000 IgnoreClassrooms=true Adapter=itc ExtraItcOperators=4 CheapEvaluation=true RuntimeControllerEnabled=true RuntimeControllerKeepPerturbed=true RuntimeControllerActionSet=continue,perturb,targeted_lns,exact_sub,ejection_chain RuntimeControllerBudgetMs=500 RuntimeControllerRecoveryMs=250 RuntimeControllerEveryNIterations=10 RuntimeControllerMinStagnation=4 RuntimeControllerMinIntervalMs=8000 RuntimeControllerMaxMilliseconds=30000 RuntimeControllerMinGain=1 RuntimeControllerMaxRecentReward=-1"
DATA=benchmark-results/cheapeval-bench-20260830/api-scheduledata.json

run_one() { # $1=arm $2=seed $3=extra params
  local arm=$1 seed=$2 extra=$3 out=$OUT/run-step2v3-$arm-s$seed
  mkdir -p "$out"
  (cd "$NEW" && dotnet run --project itc2019-benchmark/runner -c Release --no-build -- \
    "$NEW/$DATA" "$out" genetic $PARAMS RandomSeed=$seed $extra 2>&1 | grep -E "STATS" | sed "s/^/[$arm seed=$seed] /" >> "$LOG")
  echo "[$arm seed=$seed done $(date +%H:%M:%S)]" >> "$LOG"
}

BATCH=${1:-both}
echo "AB-STEP2-V3-START $(date) batch=$BATCH" >> "$LOG"
if [ "$BATCH" = "1" ] || [ "$BATCH" = "both" ]; then
  for seed in 1 2 3 4 5 6; do run_one off "$seed" ""; done
  for seed in 1 2 3 4 5 6; do run_one on "$seed" "RecoveryCriticEnabled=true RecoveryCriticModelFile=$CRITIC RecoveryCriticTopK=1"; done
  echo "AB-STEP2-V3-BATCH1-DONE $(date)" >> "$LOG"
fi
if [ "$BATCH" = "2" ] || [ "$BATCH" = "both" ]; then
  for seed in 7 8 9 10 11 12; do run_one off "$seed" ""; done
  for seed in 7 8 9 10 11 12; do run_one on "$seed" "RecoveryCriticEnabled=true RecoveryCriticModelFile=$CRITIC RecoveryCriticTopK=1"; done
  echo "AB-STEP2-V3-DONE $(date)" >> "$LOG"
fi
