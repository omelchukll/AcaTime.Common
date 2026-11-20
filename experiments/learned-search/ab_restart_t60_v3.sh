#!/bin/bash
# Powered A/B at 60s full power on the AcaTime bench instance ONLY (ITC run-level
# is empty by measurement). restart-if-bad (v1 world model, probe t=10s, per-budget
# threshold auto-picked for 60s) vs solo GA, paired seeds 1..32, 4 batches of 16.
cd /Users/daniilmiroshnykov/code/dotnet/AcaTime.Common || exit 1
OUT=experiments/learned-search/data/ab-restart
LOG=$OUT/ab-t60-v3.log
MODEL=/Users/daniilmiroshnykov/code/dotnet/AcaTime.Common/experiments/learned-search/data/world_model_t10.json
mkdir -p "$OUT"

BASE="MaxIterations=1 TimeoutInSeconds=60 ResultsCount=1 InitialPopulationSize=1 GeneticIterations=100000 IgnoreClassrooms=true Adapter=itc ExtraItcOperators=4 CheapEvaluation=true"

run_one() { # $1=mode $2=seed
  local mode=$1 seed=$2 out=$OUT/run-v3-$mode-s$seed
  mkdir -p "$out"
  local extra=""
  if [ "$mode" = restart ]; then
    extra="RestartEnabled=true RestartModelFile=$MODEL RestartProbeMs=10000"
  fi
  echo "=== $mode seed=$seed start $(date +%H:%M:%S)" >> "$LOG"
  dotnet run --project itc2019-benchmark/runner -c Release --no-build -- \
    benchmark-results/cheapeval-bench-20260830/api-scheduledata.json "$out" genetic \
    $BASE RandomSeed=$seed $extra 2>&1 | tee "$out/console.log" | grep -E "STATS|RESTART" >> "$LOG"
  echo "=== $mode seed=$seed done $(date +%H:%M:%S)" >> "$LOG"
}

echo "AB-RESTART-T60-V3-START $(date)" >> "$LOG"
for seed in 1 2 3 4 5 6 7 8 9 10 11 12 13 14 15 16; do run_one restart "$seed"; done
echo "AB-V3-BATCH1-DONE $(date)" >> "$LOG"
for seed in 1 2 3 4 5 6 7 8 9 10 11 12 13 14 15 16; do run_one solo "$seed"; done
echo "AB-V3-BATCH2-DONE $(date)" >> "$LOG"
for seed in 17 18 19 20 21 22 23 24 25 26 27 28 29 30 31 32; do run_one restart "$seed"; done
echo "AB-V3-BATCH3-DONE $(date)" >> "$LOG"
for seed in 17 18 19 20 21 22 23 24 25 26 27 28 29 30 31 32; do run_one solo "$seed"; done
echo "AB-V3-DONE $(date)" >> "$LOG"
