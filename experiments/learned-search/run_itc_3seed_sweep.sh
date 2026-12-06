#!/bin/bash
# 3-seed x 60 s ITC sweep with direct exactness scoring.
#
# Every run is scored twice, and the two numbers are never mixed:
#   1. direct  - experiments/learned-search/direct_score.py maps every C# slot to
#                the ITC candidate it literally occupies, keeps slot.room verbatim
#                and calls tools/score.py.   1_000_000 - bestEst == direct total
#                must hold for a feasible run (that is the exactness check).
#   2. +roomopt - tools/roomopt.py on the emitted solution, reported separately.
#
# Timing discipline: AC power, lowpowermode=0, one seed after another, one thread.
set -u

ROOT=/Users/daniilmiroshnykov/code/dotnet/AcaTime.Common
BIN="$ROOT/itc2019-benchmark/runner/bin/Release/net9.0/AcaTime.ItcRunner"
OUT_ROOT=${OUT_ROOT:-"$ROOT/experiments/learned-search/data/sweep-3seed-20261206"}
TIMEOUT=${TIMEOUT:-60}
SEEDS=${SEEDS:-"1 2 3"}
INSTANCES=${INSTANCES:-"lums-fal17 lums-spr18 iku-fal17"}
PY=${PY:-python3}

instance_config() {
  case "$1" in
    lums-fal17)
      API="$ROOT/itc2019-benchmark/out/lums-fal17/api-scheduledata-roomaware.json"
      META="$ROOT/itc2019-benchmark/out/lums-fal17/meta.json"
      SEED="$ROOT/experiments/learned-search/data/seeds/seed-lums-fal17-run.json"
      XML="$ROOT/itc2019-benchmark/data/lums-fal17_reduced.xml"
      ;;
    lums-spr18)
      API="$ROOT/itc2019-benchmark/out/lums-spr18/api-scheduledata.json"
      META="$ROOT/itc2019-benchmark/out/lums-spr18/meta.json"
      SEED="$ROOT/experiments/learned-search/data/seeds/seed-lums-spr18-run.json"
      XML="$ROOT/itc2019-benchmark/data/lums-spr18_reduced.xml"
      ;;
    iku-fal17)
      API="$ROOT/itc2019-benchmark/out/iku-fal17/api-scheduledata-roomaware.json"
      META="$ROOT/itc2019-benchmark/out/iku-fal17/meta.json"
      SEED="$ROOT/experiments/learned-search/data/seeds/seed-iku-fal17-run.json"
      XML="$ROOT/itc2019-benchmark/data/iku-fal17_reduced.xml"
      ;;
    *) echo "unknown instance $1" >&2; return 1 ;;
  esac
}

check_power() {
  local lpm
  lpm=$(pmset -g | awk '/lowpowermode/ {print $2; exit}')
  if [ "${lpm:-x}" != "0" ]; then
    echo "ABORTED-LPM expected=0 actual=${lpm:-unknown}" >&2
    exit 2
  fi
}

mkdir -p "$OUT_ROOT"
check_power

for inst in $INSTANCES; do
  instance_config "$inst" || exit 1
  for seed in $SEEDS; do
    run_dir="$OUT_ROOT/$inst/s${seed}"
    rm -rf "$run_dir"; mkdir -p "$run_dir"
    check_power
    (cd "$ROOT" && "$BIN" "$API" "$run_dir" genetic \
      MaxIterations=1 TimeoutInSeconds="$TIMEOUT" ResultsCount=1 InitialPopulationSize=1 \
      GeneticIterations=1000000 IgnoreClassrooms=true Adapter=itc RandomSeed="$seed" \
      ExtraItcOperators=6 EvictChainTopologyHeuristic=true EvictChainSingleClone=true \
      ItcJointRoomEnabled=true ItcRoomPolishPeriod=12 ItcRoomPolishMaxClasses=96 \
      ItcRoomPolishBudgetMs=5 SeedSchedule="$SEED" ItcMetaFile="$META" \
      ItcTimeSwapEnabled=true ItcTimeSwapPeriod=4 \
      ItcFeasibilityRepairEnabled=true ItcFeasibilityRepairPeriod=3 \
      ${PLATEAU_PARAMS:-} \
      > "$run_dir/stdout.log" 2>&1)
    rc=$?
    check_power
    if [ $rc -ne 0 ]; then
      echo "[$inst s$seed] ERROR exit=$rc" >&2
      continue
    fi
    "$PY" "$ROOT/experiments/learned-search/direct_score.py" \
      --instance "$XML" --meta "$META" --run "$run_dir" \
      --emit-xml "$run_dir/solution-direct.xml" \
      --out "$run_dir/direct-score.json" --quiet
    echo "[$inst s$seed] $(python3 -c "
import json
d=json.load(open('$run_dir/direct-score.json'))
c=d['cost']
print(f\"direct={c['total']} exact={d['exact']} feasible={d['feasible']} hard={d['hardViolations']}\"
      f\" | time={c['time']} room={c['room']} dist={c['distribution']}\")
")"
  done
done

echo "=== SUMMARY (direct exactness) ==="
"$PY" - "$OUT_ROOT" $INSTANCES <<'PYEOF'
import json, sys
from pathlib import Path
root = Path(sys.argv[1])
insts = sys.argv[2:]
print(f"{'instance':<12}{'seed':<6}{'feasible':<10}{'exact':<7}{'direct':<10}{'time':<8}{'room':<8}{'dist':<8}")
for inst in insts:
    for d in sorted((root / inst).glob("s*")):
        f = d / "direct-score.json"
        if not f.exists():
            print(f"{inst:<12}{d.name[1:]:<6}{'MISSING':<10}")
            continue
        r = json.load(open(f))
        c = r["cost"]
        print(f"{inst:<12}{d.name[1:]:<6}{str(r['feasible']):<10}{str(r['exact']):<7}"
              f"{c['total']:<10}{c['time']:<8}{c['room']:<8}{c['distribution']:<8}")
PYEOF
