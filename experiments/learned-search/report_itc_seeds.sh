#!/bin/bash
# Per-seed ITC report: direct score, the second at which the incumbent last improved,
# OP:15 verdict split and how many iterations actually ran with slack.
#
#   bash experiments/learned-search/report_itc_seeds.sh <OUT_ROOT> [inst...]
#
# Everything is parsed out of the per-seed stdout.log + direct-score.json that
# run_itc_3seed_sweep.sh already writes; nothing is re-scored here.
set -u
ROOT=/Users/daniilmiroshnykov/code/dotnet/AcaTime.Common
OUT_ROOT=${1:?usage: report_itc_seeds.sh <OUT_ROOT> [instance...]}
shift || true
INSTS=${*:-$(ls "$OUT_ROOT")}

python3 - "$OUT_ROOT" $INSTS <<'PYEOF'
import json, re, sys
from pathlib import Path

root = Path(sys.argv[1])
insts = sys.argv[2:]
SCORE = re.compile(r'МАЄМО: (-?\d+)')
TS = re.compile(r'\[(\d\d):(\d\d):(\d\d)\]')
START = re.compile(r'ПОЧАТОК ГЕН АЛГОРИТМУ')
# OP:15 verdict split per pass: swapPass[reloc:strict=..,neutral=..,slack=..,rej=.. exch:.. relief:..]
PASS = re.compile(r'exch:strict=(\d+),neutral=(\d+),slack=(\d+),rej=(\d+)')
PASS2 = re.compile(r'relief:strict=(\d+),neutral=(\d+),slack=(\d+),rej=(\d+)')
SWAP = re.compile(r'swapCalls=(\d+).*?slackWins=(\d+)')
PLAT = re.compile(r'slackIters=(\d+) zeroIters=(\d+) maxSlack=(\d+)')
OPS = re.compile(r'OP:(\d+) time:')

def secs(h, m, s):
    return int(h) * 3600 + int(m) * 60 + int(s)

print(f"{'instance':<12}{'seed':<5}{'direct':<8}{'time':<6}{'room':<6}{'dist':<6}"
      f"{'lastImp_s':<11}{'iters':<8}{'swapCalls':<11}{'slackWins':<11}"
      f"{'exch_s/n/sl':<14}{'relief_s/n/sl':<15}{'slackIters':<12}{'OP14':<6}{'OP9':<6}")
for inst in insts:
    d0 = root / inst
    if not d0.exists():
        continue
    for sd in sorted(d0.glob('s*')):
        f = sd / 'direct-score.json'
        if not f.exists():
            continue
        sc = json.load(open(f))
        c = sc['cost']
        log = sd / 'stdout.log'
        last_imp = 'n/a'
        iters = 0
        swap_calls = slack_wins = 'n/a'
        exch = relief = 'n/a'
        slack_iters = 'n/a'
        op14 = op9 = 0
        if log.exists():
            lines = log.read_text(errors='replace').splitlines()
            t0 = None
            prev = None
            for ln in lines:
                if t0 is None and START.search(ln):
                    m = TS.search(ln)
                    if m:
                        t0 = secs(*m.groups())
                m = SCORE.search(ln)
                if m:
                    v = int(m.group(1))
                    if prev is not None and v != prev and t0 is not None:
                        mt = TS.search(ln)
                        if mt:
                            last_imp = secs(*mt.groups()) - t0
                    prev = v
                iters += 1
            txt = '\n'.join(lines)
            m = SWAP.search(txt)
            if m:
                swap_calls, slack_wins = m.group(1), m.group(2)
            m = PASS.search(txt)
            if m:
                exch = '/'.join(m.groups()[:3])
            m = PASS2.search(txt)
            if m:
                relief = '/'.join(m.groups()[:3])
            m = PLAT.search(txt)
            if m:
                slack_iters = m.group(1)
            for op in OPS.findall(txt):
                if op == '14':
                    op14 += 1
                elif op == '9':
                    op9 += 1
        print(f"{inst:<12}{sd.name[1:]:<5}{c['total']:<8}{c['time']:<6}{c['room']:<6}"
              f"{c['distribution']:<6}{str(last_imp):<11}{iters:<8}{str(swap_calls):<11}"
              f"{str(slack_wins):<11}{exch:<14}{relief:<15}{str(slack_iters):<12}{op14:<6}{op9:<6}")
PYEOF
