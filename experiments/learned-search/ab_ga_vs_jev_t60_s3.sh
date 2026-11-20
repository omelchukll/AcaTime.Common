#!/bin/bash
# Paired A/B at 60s full power on the AcaTime bench: plain GA (series-default)
# vs the jev-jepa meta model (itc4 config + world-model restart hook).
# Same seeds both arms, same base params; only the meta config/hook differ.
# 2 batches of 12. Verifies the +11.4% config gain with a paired CI.
cd /Users/daniilmiroshnykov/code/dotnet/AcaTime.Common || exit 1
OUT=experiments/learned-search/data/ab-restart
LOG=$OUT/ab-ga-vs-jev-t60-s3.log
MODEL=/Users/daniilmiroshnykov/code/dotnet/AcaTime.Common/experiments/learned-search/data/world_model_t10.json
mkdir -p "$OUT"

BASE="MaxIterations=1 TimeoutInSeconds=60 ResultsCount=1 InitialPopulationSize=1 GeneticIterations=100000 IgnoreClassrooms=true CheapEvaluation=true"
GA="Adapter=series AdaptiveOperationPortfolio=true ExtraItcOperators=0"
JEV="Adapter=itc ExtraItcOperators=4 RestartEnabled=true RestartModelFile=$MODEL RestartProbeMs=10000"

run_one() { # $1=mode $2=seed
  local mode=$1 seed=$2 out=$OUT/run-gj-s3-$mode-s$seed
  mkdir -p "$out"
  local params="$GA"
  if [ "$mode" = jev ]; then params="$JEV"; fi
  echo "=== $mode seed=$seed start $(date +%H:%M:%S)" >> "$LOG"
  dotnet run --project itc2019-benchmark/runner -c Release --no-build -- \
    benchmark-results/cheapeval-bench-20260830/api-scheduledata-s3.json "$out" genetic \
    $BASE RandomSeed=$seed $params 2>&1 | tee "$out/console.log" | grep -E "STATS|RESTART" >> "$LOG"
  echo "=== $mode seed=$seed done $(date +%H:%M:%S)" >> "$LOG"
}

echo "AB-GJ-S3-START $(date)" >> "$LOG"
for seed in 1 2 3 4 5 6 7 8 9 10 11 12; do run_one jev "$seed"; done
echo "AB-GJ-S3-BATCH1-DONE $(date)" >> "$LOG"
for seed in 1 2 3 4 5 6 7 8 9 10 11 12; do run_one ga "$seed"; done
echo "AB-GJ-S3-DONE $(date)" >> "$LOG"
