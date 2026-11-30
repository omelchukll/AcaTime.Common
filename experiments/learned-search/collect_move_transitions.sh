#!/bin/bash
# Stage 2 dense local conflict-graph move-transition collector (Path 1 Jev-JEPA).
# Resumable per run: skips any jsonl output with >= 100 groups.
# - 12 seeds (101..112) x 60 s on api-scheduledata.json (train/val)
# -  6 seeds (201..206) x 60 s on api-scheduledata-s3.json (unseen zero-shot test)
set -euo pipefail

ROOT=/Users/daniilmiroshnykov/code/dotnet/AcaTime.Common
OUT=$ROOT/experiments/learned-search/data/move-transitions-v1
LOG=$OUT/collect.log
PARALLEL=${PARALLEL:-2}
mkdir -p "$OUT"

DATA1="$ROOT/benchmark-results/cheapeval-bench-20260830/api-scheduledata.json"
DATA2="$ROOT/benchmark-results/cheapeval-bench-20260830/api-scheduledata-s3.json"
PARAMS="MaxIterations=1 TimeoutInSeconds=60 ResultsCount=1 InitialPopulationSize=1 GeneticIterations=100000 IgnoreClassrooms=true Adapter=itc ExtraItcOperators=4 CheapEvaluation=true EvictChainTopologyHeuristic=true MoveLogEnabled=true MoveLogEveryNIterations=4 MoveLogMaxGroups=500 MoveLogMaxCandidates=12 MoveLogComputeDelta2=true"

echo "COLLECT-MOVE-TRANSITIONS-START $(date) parallel=$PARALLEL" >> "$LOG"

run_one() { # $1=name $2=data $3=seed
  local name=$1 data=$2 seed=$3
  local jsonl="$OUT/$name.jsonl"
  local rundir="$OUT/run-$name"
  local runlog="$OUT/run-$name.log"
  if [ -f "$jsonl" ] && [ "$(wc -l < "$jsonl")" -ge 100 ]; then
    echo "[$name] skip (already $(wc -l < "$jsonl") lines)" | tee -a "$LOG"
    return 0
  fi
  mkdir -p "$rundir"
  echo "[$name] start seed=$seed ($(date +%H:%M:%S))" | tee -a "$LOG"
  (cd "$ROOT" && dotnet run --project itc2019-benchmark/runner/AcaTime.ItcRunner.csproj -c Release --no-build -- \
    "$data" "$rundir" genetic $PARAMS RandomSeed="$seed" MoveLogFile="$jsonl" > "$runlog" 2>&1)
  grep -E "STATS|CHEAP-PROFILING|MoveLog|warn|fail|error" "$runlog" | sed "s/^/[$name] /" | tee -a "$LOG" || true
  local lines=0
  [ -f "$jsonl" ] && lines=$(wc -l < "$jsonl")
  echo "[$name] done groups=$lines ($(date +%H:%M:%S))" | tee -a "$LOG"
}

pids=()
launch_job() {
  while [ "$(jobs -rp | wc -l)" -ge "$PARALLEL" ]; do
    sleep 1
  done
  run_one "$@" &
  pids+=($!)
}

for seed in $(seq 101 112); do
  launch_job "inst1-s$seed" "$DATA1" "$seed"
done

for seed in $(seq 201 206); do
  launch_job "inst2-s3-s$seed" "$DATA2" "$seed"
done

for pid in "${pids[@]}"; do
  wait "$pid"
done

echo "COLLECT-MOVE-TRANSITIONS-DONE $(date)" >> "$LOG"
