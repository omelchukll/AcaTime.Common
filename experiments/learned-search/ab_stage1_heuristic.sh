#!/bin/bash
# Stage 1 A/B (Path 1 non-ML heuristic baseline):
# Both arms run committed itc4 (7b4487d + Stage 1).
# Arm off = random target + full-clone TryEvictChainMove (7b4487d baseline).
# Arm on  = EvictChainTopologyHeuristic=true (hotspot+explore targeting, O(20)
#           indexed pre-screen + 2-hop ranking, in-place trial with 0 clones on
#           miss, D0-first blocker reinsertion).
# 12 paired seeds @60s bench, interleaved arms in 2 batches of 12.
# Log: data/ab-restart/ab-stage1-heuristic.log
NEW=/Users/daniilmiroshnykov/code/dotnet/AcaTime.Common
OUT=$NEW/experiments/learned-search/data/ab-restart
LOG=$OUT/ab-stage1-heuristic.log
mkdir -p "$OUT"

PARAMS="MaxIterations=1 TimeoutInSeconds=60 ResultsCount=1 InitialPopulationSize=1 GeneticIterations=100000 IgnoreClassrooms=true Adapter=itc ExtraItcOperators=4 CheapEvaluation=true"
DATA=benchmark-results/cheapeval-bench-20260830/api-scheduledata.json

run_one() { # $1=arm $2=seed $3=extra params
  local arm=$1 seed=$2 extra=$3 out=$OUT/run-stage1-$arm-s$seed
  mkdir -p "$out"
  (cd "$NEW" && dotnet run --project itc2019-benchmark/runner -c Release --no-build -- \
    "$NEW/$DATA" "$out" genetic $PARAMS RandomSeed=$seed $extra 2>&1 | grep -E "STATS" | sed "s/^/[$arm seed=$seed] /" >> "$LOG")
  echo "[$arm seed=$seed done $(date +%H:%M:%S)]" >> "$LOG"
}

BATCH=${1:-both}
echo "AB-STAGE1-HEURISTIC-START $(date) batch=$BATCH" >> "$LOG"
if [ "$BATCH" = "1" ] || [ "$BATCH" = "both" ]; then
  for seed in 1 2 3 4 5 6; do run_one off "$seed" ""; done
  for seed in 1 2 3 4 5 6; do run_one on "$seed" "EvictChainTopologyHeuristic=true"; done
  echo "AB-STAGE1-HEURISTIC-BATCH1-DONE $(date)" >> "$LOG"
fi
if [ "$BATCH" = "2" ] || [ "$BATCH" = "both" ]; then
  for seed in 7 8 9 10 11 12; do run_one off "$seed" ""; done
  for seed in 7 8 9 10 11 12; do run_one on "$seed" "EvictChainTopologyHeuristic=true"; done
  echo "AB-STAGE1-HEURISTIC-DONE $(date)" >> "$LOG"
fi
