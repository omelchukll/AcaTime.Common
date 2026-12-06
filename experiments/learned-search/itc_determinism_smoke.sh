#!/bin/bash
# Determinism smoke: two runs, same seed, same iteration budget, must agree exactly.
#
#   bash experiments/learned-search/itc_determinism_smoke.sh [iters] [instance]
#
# ItcDeterministicEnabled replaces every per-call wall-clock budget in the ITC path with a
# work counter and seeds the search RNG from RandomSeed, so the score trace and the operator
# sequence must be byte-identical. Without it the same seed diverges within a few iterations
# because the operators stop at different wall-clock moments.
set -u
ROOT=/Users/daniilmiroshnykov/code/dotnet/AcaTime.Common
ITERS=${1:-200}
INST=${2:-lums-fal17}
BIN="$ROOT/itc2019-benchmark/runner/bin/Release/net9.0/AcaTime.ItcRunner"
OUT="$ROOT/experiments/learned-search/data/determinism-smoke"

lpm=$(pmset -g | awk '/lowpowermode/ {print $2; exit}')
if [ "${lpm:-x}" != "0" ]; then echo "ABORTED-LPM ${lpm:-unknown}" >&2; exit 2; fi
mkdir -p "$OUT"

run_once() {
  local tag=$1
  local dir="$OUT/$INST-$tag"
  rm -rf "$dir"; mkdir -p "$dir"
  "$BIN" "$ROOT/itc2019-benchmark/out/$INST/api-scheduledata-roomaware.json" "$dir" genetic \
    MaxIterations=1 TimeoutInSeconds=600 ResultsCount=1 InitialPopulationSize=1 \
    GeneticIterations="$ITERS" IgnoreClassrooms=true Adapter=itc RandomSeed=4242 \
    ExtraItcOperators=6 EvictChainTopologyHeuristic=true EvictChainSingleClone=true \
    ItcJointRoomEnabled=true ItcRoomPolishPeriod=12 ItcRoomPolishMaxClasses=96 ItcRoomPolishBudgetMs=5 \
    SeedSchedule="$ROOT/experiments/learned-search/data/seeds/seed-$INST-run.json" \
    ItcMetaFile="$ROOT/itc2019-benchmark/out/$INST/meta.json" \
    ItcTimeSwapEnabled=true ItcTimeSwapPeriod=4 ItcFeasibilityRepairEnabled=true ItcFeasibilityRepairPeriod=3 \
    ItcPlateauAcceptEnabled=true ItcPlateauSlackStart=150 ItcPlateauStagnationTrigger=15 ItcPlateauReheatAfter=400 \
    ItcDiversifyEnabled=true ItcSkipUselessOps=true ItcSkipGenomeDelta=true \
    ItcDeterministicEnabled=true ItcDeterministicWorkBudget=4000 \
    > "$dir/stdout.log" 2>&1
}

run_once a
run_once b

python3 - "$OUT/$INST-a/stdout.log" "$OUT/$INST-b/stdout.log" <<'PY'
import re, sys
def trace(p):
    s = open(p, encoding='utf-8', errors='replace').read()
    return [int(x) for x in re.findall(r'МАЄМО: (-?\d+)', s)], re.findall(r'OP:(\d+) time:', s)
ta, oa = trace(sys.argv[1])
tb, ob = trace(sys.argv[2])
ok_iters = ta == tb and oa == ob
ok_ops = oa == ob
print(f"iterations: a={len(ta)} b={len(tb)}")
print(f"operator sequence identical: {ok_ops}")
print(f"score sequence identical:    {ta == tb}")
print(f"final score:                 a={ta[-1] if ta else None} b={tb[-1] if tb else None}")
if not ok_iters:
    n = 0
    while n < min(len(ta), len(tb)) and ta[n] == tb[n] and oa[n] == ob[n]:
        n += 1
    print(f"first divergence at iteration {n}")
print("RESULT:", "DETERMINISTIC" if ok_iters else "DIVERGED")
sys.exit(0 if ok_iters else 1)
PY
