#!/bin/zsh
# Full-power (deployment-regime) ITC regime labels: all 5 local instances x {plain, room-aware} x 2 seeds,
# 300 s each, seeded. 20 runs (~100 min), resumable per run. Official scoring after each cell.
# zsh required (case-based maps, no associative arrays needed).
cd /Users/daniilmiroshnykov/code/dotnet/AcaTime.Common || exit 1
OUT=experiments/learned-search/data/trajectories/itc-regimes-all-fp
LOG=$OUT/collection.log
PY=experiments/learned-search/.venv/bin/python
mkdir -p "$OUT"

data_for() { # $1=inst $2=regime
  case "$1-$2" in
    tg-fal17-plain)    echo itc2019-benchmark/out/tg-fal17/api-scheduledata.json ;;
    tg-fal17-ra)       echo itc2019-benchmark/out/tg-fal17/api-scheduledata-roomaware.json ;;
    tg-spr18-plain)    echo itc2019-benchmark/out/tg-spr18/api-scheduledata.json ;;
    tg-spr18-ra)       echo itc2019-benchmark/out/tg-spr18/api-scheduledata-roomaware.json ;;
    lums-fal17-plain)  echo itc2019-benchmark/out/lums-fal17/api-scheduledata.json ;;
    lums-fal17-ra)     echo itc2019-benchmark/out/lums-fal17/api-scheduledata-roomaware.json ;;
    lums-spr18-plain)  echo itc2019-benchmark/out/lums-spr18/api-scheduledata.json ;;
    lums-spr18-ra)     echo itc2019-benchmark/out/lums-spr18-roomaware/out/lums-spr18/api-scheduledata-roomaware.json ;;
    iku-fal17-plain)   echo itc2019-benchmark/out/iku-fal17/api-scheduledata.json ;;
    iku-fal17-ra)      echo itc2019-benchmark/out/iku-fal17/api-scheduledata-roomaware.json ;;
  esac
}
seeds_for() { # $1=inst -> seed files, one per line
  case "$1" in
    tg-fal17)    echo itc2019-benchmark/out/tg-fal17/seed-7800-run.json
                 echo itc2019-benchmark/out/tg-fal17/seed-6889-run.json ;;
    tg-spr18)    echo itc2019-benchmark/out/tg-spr18/seed-23148-run.json
                 echo itc2019-benchmark/out/tg-spr18/seed-23148-run.json ;;
    lums-fal17)  echo itc2019-benchmark/out/lums-fal17/test/run-seed-1602.json
                 echo itc2019-benchmark/out/lums-fal17/test/run-seed-1602-room.json ;;
    lums-spr18)  echo itc2019-benchmark/out/lums-spr18/test/run-seed-1417.json
                 echo itc2019-benchmark/out/lums-spr18/test/run-seed-826.json ;;
    iku-fal17)   echo itc2019-benchmark/out/iku-fal17/test/run-feedback-120.json
                 echo itc2019-benchmark/out/iku-fal17/test/run-feedback-120b.json ;;
  esac
}

echo "ITC-ALL-FP-START $(date)" >> "$LOG"
done_count=0
for inst in tg-fal17 tg-spr18 lums-fal17 lums-spr18 iku-fal17; do
  for regime in plain ra; do
    data=$(data_for "$inst" "$regime")
    i=0
    while IFS= read -r seedfile; do
      i=$((i+1))
      name="${inst}-${regime}-s${i}"
      dir="$OUT/${inst}-${regime}"
      traj="$dir/traj-${name}.jsonl"
      if [ -f "$traj" ] && grep -q '"final":true' "$traj"; then
        echo "[$name] already complete, skipping" >> "$LOG"; continue
      fi
      echo "[$name] starting $(date +%H:%M:%S) data=$data seed=$seedfile" >> "$LOG"
      SEED_SCHEDULE="$PWD/$seedfile" zsh experiments/learned-search/collect_trajectories.sh \
        "$data" "$dir" 300 "${inst}-${regime}" "$i" >> "$LOG" 2>&1
      "$PY" experiments/learned-search/score_itc_runs.py \
        --dir "$dir" \
        --instance-xml "itc2019-benchmark/data/${inst}_reduced.xml" \
        --meta "itc2019-benchmark/out/$inst/meta.json" \
        --out "$dir/scores.jsonl" >> "$OUT/scoring.log" 2>&1
      echo "[$name] done $(date +%H:%M:%S)" >> "$LOG"
      done_count=$((done_count+1))
      if [ $((done_count % 16)) -eq 0 ]; then echo "ITC-ALL-FP-BATCH16-DONE $(date)" >> "$LOG"; fi
    done <<EOF
$(seeds_for "$inst")
EOF
  done
done
echo "ITC-ALL-FP-DONE $(date)" >> "$LOG"
