#!/bin/bash
# Step-1 A/B: pre-Step-1 baseline (commit 8fbb817, worktree /tmp/acatime-base)
# vs current committed code (7b4487d, main repo). Same itc4 params, 60s, 12 paired seeds.
# 2 batches of 12. Log: data/ab-restart/ab-step1.log
NEW=/Users/daniilmiroshnykov/code/dotnet/AcaTime.Common
BASE=/tmp/acatime-base
OUT=$NEW/experiments/learned-search/data/ab-restart
LOG=$OUT/ab-step1.log
mkdir -p "$OUT"

PARAMS="MaxIterations=1 TimeoutInSeconds=60 ResultsCount=1 InitialPopulationSize=1 GeneticIterations=100000 IgnoreClassrooms=true Adapter=itc ExtraItcOperators=4 CheapEvaluation=true"
DATA=benchmark-results/cheapeval-bench-20260830/api-scheduledata.json

run_one() { # $1=arm $2=root $3=seed
  local arm=$1 root=$2 seed=$3 out=$OUT/run-step1-$arm-s$seed
  mkdir -p "$out"
  (cd "$root" && dotnet run --project itc2019-benchmark/runner -c Release --no-build -- \
    "$root/$DATA" "$out" genetic $PARAMS RandomSeed=$seed 2>&1 | grep -E "STATS" | sed "s/^/[$arm seed=$seed] /" >> "$LOG")
  echo "[$arm seed=$seed done $(date +%H:%M:%S)]" >> "$LOG"
}

echo "AB-STEP1-START $(date)" >> "$LOG"
for seed in 1 2 3 4 5 6 7 8 9 10 11 12; do run_one base "$BASE" "$seed"; done
echo "AB-STEP1-BATCH1-DONE $(date)" >> "$LOG"
for seed in 1 2 3 4 5 6 7 8 9 10 11 12; do run_one new "$NEW" "$seed"; done
echo "AB-STEP1-DONE $(date)" >> "$LOG"
