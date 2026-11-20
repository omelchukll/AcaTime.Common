#!/bin/bash
# A/B at 60s full power: restart-if-bad (v1 world model, probe t=10s, q0.35
# threshold) vs solo GA, paired seeds 1..12. Two batches of 12 so a power
# outage loses at most one batch. Logs STATS lines to data/ab-restart/ab-t60-v2.log.
cd /Users/daniilmiroshnykov/code/dotnet/AcaTime.Common || exit 1
OUT=experiments/learned-search/data/ab-restart
LOG=$OUT/ab-t60-v2.log
MODEL=/Users/daniilmiroshnykov/code/dotnet/AcaTime.Common/experiments/learned-search/data/world_model_t10.json
mkdir -p "$OUT"

BASE="MaxIterations=1 TimeoutInSeconds=60 ResultsCount=1 InitialPopulationSize=1 GeneticIterations=100000 IgnoreClassrooms=true Adapter=itc ExtraItcOperators=4 CheapEvaluation=true"

run_one() { # $1=mode $2=seed
  local mode=$1 seed=$2 out=$OUT/run-$mode-s$seed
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

echo "AB-RESTART-T60-V2-START $(date)" >> "$LOG"
for seed in 1 2 3 4 5 6 7 8 9 10 11 12; do run_one restart "$seed"; done
echo "AB-RESTART-V2-BATCH1-DONE $(date)" >> "$LOG"
for seed in 1 2 3 4 5 6 7 8 9 10 11 12; do run_one solo "$seed"; done
echo "AB-RESTART-V2-DONE $(date)" >> "$LOG"
