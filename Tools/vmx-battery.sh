#!/usr/bin/env bash
# Регрессионная батарея mx-unity: N лабораторных сценариев (+ опц. дриллы)
# одним прогоном плеера в batchmode. Одна строка RESULT на прогон извлекается
# из stdout, PASS/FAIL — по токену в ней же.
#
# Запуск:
#   Tools/vmx-battery.sh [--scenarios "accel,brake,..."] [--seeds "0,1"]
#                        [--cfg /путь.json] [--drills "1,9"] [--out ДИР]
#                        [--timeout СЕК] [--binary /путь/VmxGame]
# По умолчанию: все 12 lab-сценариев, по одному прогону без seed, timeout 300.
# Выход: $OUT/summary.txt (таблица + итог), exit 0 если все PASS, 1 если есть FAIL.
set -u
PROJ="$(cd "$(dirname "$0")/.." && pwd)"
BIN="$PROJ/build/linux/VmxGame"
SCEN="accel,brake,corner,weave,ruts,flat,jump,whoops,surfaces,stab,enginebrake,shift"
SEEDS=""
# fix 23.12: дефолтный сид ПИННЕН (754097 = сид калибровки гейтов 22.12).
# Без пина сид = дата (VmxGame), трек лаба строится от M.Seed — гейты плыли
# ежедневно (на 23.12 test14/часть lab-гейтов меняли исход при том же билде).
# Явный --seeds перекрывает пин.
SEEDDEF="${SEEDDEF:-754097}"
CFG=""
DRILLS=""
OUT="/tmp/vmx-battery"
TMO=300
while [ $# -gt 0 ]; do
  case "$1" in
    --scenarios) SCEN="$2"; shift 2;;
    --seeds)     SEEDS="$2"; shift 2;;
    --cfg)       CFG="$2";  shift 2;;
    --drills)    DRILLS="$2"; shift 2;;
    --out)       OUT="$2";  shift 2;;
    --timeout)   TMO="$2";  shift 2;;
    --binary)    BIN="$2";  shift 2;;
    *) echo "неизвестный аргумент $1" >&2; exit 2;;
  esac
done
mkdir -p "$OUT"
SUM="$OUT/summary.txt"
: > "$SUM"
if [ ! -x "$BIN" ]; then echo "нет бинарника $BIN — собери (VmxBuild.BuildLinux)" >&2; exit 2; fi

cd "$PROJ/build/linux" || exit 2
PASS=0; FAIL=0; SKIP=0

# RESULT-строка игры уходит не в stdout, а в лог плеера (-logFile): без своего
# лога на прогон все прогоны делят общий Player.log (и GUI-плеер юзера тоже)
one() {   # one <label> <vmx-hash> <logfile>
  local label="$1" hash="$2" log="$3" res
  timeout "$TMO" ./VmxGame -batchmode -logFile "$log" -vmx-hash "$hash" > /dev/null 2>&1
  local rc=$?
  res=$(grep -m1 "RESULT" "$log" || true)
  if [ -z "$res" ]; then
    printf '%-28s rc=%s  НЕТ RESULT-строки (см. %s)\n' "$label" "$rc" "$log" | tee -a "$SUM"
    FAIL=$((FAIL+1)); return
  fi
  case "$res" in
    *PASS*) printf '%-28s PASS  %s\n' "$label" "$(echo "$res" | cut -c1-150)" | tee -a "$SUM"; PASS=$((PASS+1));;
    *FAIL*) printf '%-28s FAIL  %s\n' "$label" "$(echo "$res" | cut -c1-150)" | tee -a "$SUM"; FAIL=$((FAIL+1));;
    *)      printf '%-28s ?     %s\n' "$label" "$(echo "$res" | cut -c1-150)" | tee -a "$SUM"; SKIP=$((SKIP+1));;
  esac
}

IFS=',' read -ra SL <<< "$SCEN"
for s in "${SL[@]}"; do
  [ -z "$s" ] && continue
  if [ -n "$SEEDS" ]; then
    IFS=',' read -ra KL <<< "$SEEDS"
    for k in "${KL[@]}"; do
      h="lab=$s&seed=$k"; [ -n "$CFG" ] && h="$h&cfg=$CFG"
      one "lab=$s seed=$k" "$h" "$OUT/lab-$s-$k.log"
    done
  else
    h="lab=$s&seed=$SEEDDEF"; [ -n "$CFG" ] && h="$h&cfg=$CFG"
    one "lab=$s seed=$SEEDDEF" "$h" "$OUT/lab-$s.log"
  fi
done

if [ -n "$DRILLS" ]; then
  IFS=',' read -ra DL <<< "$DRILLS"
  for d in "${DL[@]}"; do
    [ -z "$d" ] && continue
    h="drill=$d&seed=$SEEDDEF"; [ -n "$CFG" ] && h="$h&cfg=$CFG"
    one "drill=$d seed=$SEEDDEF" "$h" "$OUT/drill-$d.log"
  done
fi

printf '\n=== ИТОГ: PASS=%d FAIL=%d SKIP=%d ===\n' "$PASS" "$FAIL" "$SKIP" | tee -a "$SUM"
echo "логи: $OUT"
[ "$FAIL" -eq 0 ] && [ "$SKIP" -eq 0 ] && exit 0 || exit 1