#!/bin/bash
# Live A/B at 300s full power, AcaTime bench: solo GA vs restart-if-bad with the
# 300s world model (probe t=20s, threshold q0.25=176399 auto from model file).
# 8 paired seeds per arm, 2 batches of 8 (~80 min total).
cd /Users/daniilmiroshnykov/code/dotnet/AcaTime.Common || exit 1
OUT=experiments/learned-search/data/ab-restart
LOG=$OUT/ab-t300.log
MODEL=/Users/daniilmiroshnykov/code/dotnet/AcaTime.Common/experiments/learned-search/data/world_model_t300_t20.json
mkdir -p "$OUT"

BASE="MaxIterations=1 TimeoutInSeconds=300 ResultsCount=1 InitialPopulationSize=1 GeneticIterations=100000 IgnoreClassrooms=true Adapter=itc ExtraItcOperators=4 CheapEvaluation=true"

run_one() { # $1=mode $2=seed
  local mode=$1 seed=$2 out=$OUT/run-t300-$mode-s$seed
  mkdir -p "$out"
  local extra=""
  if [ "$mode" = restart ]; then
    extra="RestartEnabled=true RestartModelFile=$MODEL RestartProbeMs=20000"
  fi
  echo "=== $mode seed=$seed start $(date +%H:%M:%S)" >> "$LOG"
  dotnet run --project itc2019-benchmark/runner -c Release --no-build -- \
    benchmark-results/cheapeval-bench-20260830/api-scheduledata.json "$out" genetic \
    $BASE RandomSeed=$seed $extra 2>&1 | tee "$out/console.log" | grep -E "STATS|RESTART" >> "$LOG"
  echo "=== $mode seed=$seed done $(date +%H:%M:%S)" >> "$LOG"
}

echo "AB-T300-START $(date)" >> "$LOG"
for seed in 81 82 83 84 85 86 87 88; do run_one restart "$seed"; done
echo "AB-T300-BATCH1-DONE $(date)" >> "$LOG"
for seed in 81 82 83 84 85 86 87 88; do run_one solo "$seed"; done
echo "AB-T300-DONE $(date)" >> "$LOG"
