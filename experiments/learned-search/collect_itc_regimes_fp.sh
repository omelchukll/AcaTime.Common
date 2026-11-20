#!/bin/zsh
# ITC regime labels at FULL POWER (300s, seeded): iku-fal17 + lums-spr18 x {plain, room-aware} x 2 seeds.
# Complements the low-power itc-regimes labels (tgf/tgspr/lumsfal) already collected.
# Batch of 8 runs (~40 min). After each cell, official scoring via score_itc_runs.py.
# zsh (not bash): uses associative arrays.
cd /Users/daniilmiroshnykov/code/dotnet/AcaTime.Common || exit 1
OUT=experiments/learned-search/data/trajectories/itc-regimes-fp
LOG=$OUT/collection.log
PY=experiments/learned-search/.venv/bin/python
mkdir -p "$OUT"

data_for() { # $1=inst $2=regime -> echoes data file
  case "$1-$2" in
    iku-fal17-plain)  echo itc2019-benchmark/out/iku-fal17/api-scheduledata.json ;;
    iku-fal17-ra)     echo itc2019-benchmark/out/iku-fal17/api-scheduledata-roomaware.json ;;
    lums-spr18-plain) echo itc2019-benchmark/out/lums-spr18/api-scheduledata.json ;;
    lums-spr18-ra)    echo itc2019-benchmark/out/lums-spr18-roomaware/out/lums-spr18/api-scheduledata-roomaware.json ;;
  esac
}
seeds_for() { # $1=inst -> echoes seed files, one per line
  case "$1" in
    iku-fal17)  echo itc2019-benchmark/out/iku-fal17/test/run-feedback-120.json
                echo itc2019-benchmark/out/iku-fal17/test/run-feedback-120b.json ;;
    lums-spr18) echo itc2019-benchmark/out/lums-spr18/test/run-seed-1417.json
                echo itc2019-benchmark/out/lums-spr18/test/run-seed-826.json ;;
  esac
}

echo "ITC-REGIMES-FP-START $(date)" >> "$LOG"
for inst in iku-fal17 lums-spr18; do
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
    done <<EOF
$(seeds_for "$inst")
EOF
  done
done
echo "ITC-REGIMES-FP-DONE $(date)" >> "$LOG"
