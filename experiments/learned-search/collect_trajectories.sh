#!/bin/zsh
# Collect run trajectories for the learned world model (run-racing experiment).
# One solver run per seed; each run writes its result JSON and a JSONL
# trajectory (elapsed_ms/score/best_score per sample + final:true line).
# Runs are sequential (the GA already saturates the cores, and wall-clock must
# stay clean for trajectory timing). Every seed is persisted immediately, so an
# interruption only loses the in-progress run; the analyzer skips trajectories
# without a final:true line.
#
# usage (from repo root, Release build required):
#   experiments/learned-search/collect_trajectories.sh \
#     <api-scheduledata.json> <out-dir> <timeout-seconds> <tag> <seed> [seed...]
#
# env:
#   SEED_SCHEDULE=<path to run.json>   optional SeedSchedule param (ITC seeds)
#   EXTRA_PARAMS="k=v k=v ..."         extra runner params (zsh-split)
#   STRATEGIC=1                        also collect strategic-action forks
#                                      (SnapshotDirectory per run under <out>/snap-<name>)
#   ACTIONS / BUDGET_MS / RECOVERY_MS / REPEATS / CHECKPOINTS / INTERVAL /
#   MINSTAG / MAXMS                    strategic-fork knobs (defaults = gate v2)
#
# examples:
#   experiments/learned-search/collect_trajectories.sh \
#     benchmark-results/cheapeval-bench-20260830/api-scheduledata.json \
#     experiments/learned-search/data/trajectories/batch2 60 prod 9 10 11 12 13 14 15 16 17 18 19 20 21 22 23 24
#   SEED_SCHEDULE="$PWD/itc2019-benchmark/out/tg-spr18/seed-23148-run.json" \
#     experiments/learned-search/collect_trajectories.sh \
#     itc2019-benchmark/out/tg-spr18/api-scheduledata.json \
#     experiments/learned-search/data/trajectories/batch3 60 tgspr 1 2 3 4
setopt pipefail

if (( $# < 5 )); then
  print "usage: $0 <api-scheduledata.json> <out-dir> <timeout-seconds> <tag> <seed> [seed...]"
  exit 2
fi

data=$1
out=$2
secs=$3
tag=$4
shift 4

mkdir -p "$out"

seed_params=()
if [[ -n "$SEED_SCHEDULE" ]]; then
  seed_params=(SeedSchedule="$SEED_SCHEDULE")
fi
extra_params=()
if [[ -n "$EXTRA_PARAMS" ]]; then
  extra_params=("${(z)EXTRA_PARAMS}")
fi

for s in "$@"; do
  name="${tag}-s${s}"
  # resumable: skip seeds whose trajectory already has a final:true line
  traj="$PWD/$out/traj-$name.jsonl"
  if [[ -f "$traj" ]] && grep -q '"final":true' "$traj"; then
    print "[$name] already complete, skipping"
    continue
  fi
  params=("${seed_params[@]}" "${extra_params[@]}")
  if [[ "$STRATEGIC" == "1" ]]; then
    params+=(
      StrategicActionsEnabled=true
      SnapshotDirectory="$PWD/$out/snap-$name"
      SnapshotRunId="$name"
      StrategicActionSet="${ACTIONS:-continue,perturb,targeted_lns,exact_sub,ejection_chain,switch_portfolio}"
      StrategicActionBudgetMs="${BUDGET_MS:-2000}"
      StrategicActionRecoveryMs="${RECOVERY_MS:-2000}"
      StrategicActionRepeats="${REPEATS:-2}"
      StrategicActionMaxStates="${CHECKPOINTS:-8}"
      StrategicActionEveryNIterations="${INTERVAL:-10}"
      StrategicActionMinStagnation="${MINSTAG:-4}"
      StrategicActionMinIntervalMs="${MIN_INTERVAL_MS:-8000}"
      StrategicActionMaxMilliseconds="${MAXMS:-45000}"
      StrategicActionSource=best
    )
  fi
  print "[$name] starting ($(date +%H:%M:%S))..."
  dotnet run --project itc2019-benchmark/runner -c Release --no-build -- \
    "$data" "$out/run-$name" genetic \
    MaxIterations=1 TimeoutInSeconds=$secs ResultsCount=1 InitialPopulationSize=1 \
    GeneticIterations=100000 IgnoreClassrooms=true \
    Adapter=itc ExtraItcOperators=4 CheapEvaluation=true RandomSeed=$s \
    "${params[@]}" \
    TrajectoryEnabled=true TrajectoryFile="$PWD/$out/traj-$name.jsonl" TrajectoryEveryMs=100 \
    > "$out/run-$name.log" 2>&1
  best=$(grep -o 'bestEst=[0-9]*' "$out/run-$name.log" | tail -1)
  points=$(wc -l < "$out/traj-$name.jsonl" 2>/dev/null | tr -d ' ')
  states=$(ls "$out/snap-$name"/action-decisions-*.jsonl 2>/dev/null | head -1 | xargs -r wc -l | awk '{print $1}')
  print "[$name] done $best trajectory_points=${points:-0} action_states=${states:-0}"
done

print "batch complete: $out"
