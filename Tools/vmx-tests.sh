#!/usr/bin/env bash
# Батарея PhysicsTestTrack (ТЗ этапа 4): тесты 1..15 одним прогоном каждого
# на отдельный лог плеера. RESULT-строка извлекается из -logFile, PASS/FAIL —
# по токену в ней же. Опции: по每条ру тесту — CSV-телеметрия (--tele 1) и
# покадровые снимки (--vid ДИР, склейка Tools/vmx-gif.sh).
#
# Запуск:
#   Tools/vmx-tests.sh [--tests "1,2,..."] [--out ДИР] [--timeout СЕК]
#                      [--binary /путь/VmxGame] [--cfg /путь.json]
#                      [--tele 1] [--vid] [--videevery N]
# По умолчанию: все 15 тестов, timeout 120, телеметрия и видео выкл.
# Выход: $OUT/summary.txt (таблица + итог), exit 0 если все PASS, 1 если есть FAIL.
set -u
PROJ="$(cd "$(dirname "$0")/.." && pwd)"
BIN="$PROJ/build/linux/VmxGame"
TESTS="1,2,3,4,5,6,7,8,9,10,11,12,13,14,15"
OUT="/tmp/vmx-tests"
TMO=120
CFG=""
TELE=0
VID=0
VEVERY=5
# fix 23.12: сид ПИННЕН. Тестовый трек строится от M.Seed (VmxTestTrack),
# а дефолтный сид = дата (VmxGame: Year*372+(Month+1)*31+Day) — гейты
# калибровались на сид 22.12 (754097) и плыли ежедневно: на 23.12 test14
# перестал ронять байк при любом yawStabDamp (fallT=-1 при k=0 и k=100).
# Переопределение: --seed N (или SEED=... из окружения — для A/B по сидам)
SEED="${SEED:-754097}"
while [ $# -gt 0 ]; do
  case "$1" in
    --tests)     TESTS="$2"; shift 2;;
    --out)       OUT="$2";  shift 2;;
    --timeout)   TMO="$2";  shift 2;;
    --binary)    BIN="$2";  shift 2;;
    --cfg)       CFG="$2";  shift 2;;
    --tele)      TELE="$2"; shift 2;;
    --vid)       VID=1;     shift;;
    --videevery) VEVERY="$2"; shift 2;;
    --seed)      SEED="$2"; shift 2;;
    *) echo "неизвестный аргумент $1" >&2; exit 2;;
  esac
done
mkdir -p "$OUT"
SUM="$OUT/summary.txt"
: > "$SUM"
if [ ! -x "$BIN" ]; then echo "нет бинарника $BIN — собери (VmxBuild.BuildLinux)" >&2; exit 2; fi

cd "$PROJ/build/linux" || exit 2
PASS=0; FAIL=0; SKIP=0

one() {   # one <label> <vmx-hash> <logfile>
  local label="$1" hash="$2" log="$3" res
  timeout "$TMO" ./VmxGame -batchmode -logFile "$log" -vmx-hash "$hash" > /dev/null 2>&1
  local rc=$?
  res=$(grep -m1 "RESULT test" "$log" || true)
  if [ -z "$res" ]; then
    printf '%-24s rc=%s  НЕТ RESULT-строки (см. %s)\n' "$label" "$rc" "$log" | tee -a "$SUM"
    FAIL=$((FAIL+1)); return
  fi
  case "$res" in
    *PASS*) printf '%-24s PASS  %s\n' "$label" "$(echo "$res" | cut -c1-190)" | tee -a "$SUM"; PASS=$((PASS+1));;
    *FAIL*) printf '%-24s FAIL  %s\n' "$label" "$(echo "$res" | cut -c1-190)" | tee -a "$SUM"; FAIL=$((FAIL+1));;
    *)      printf '%-24s ?     %s\n' "$label" "$(echo "$res" | cut -c1-190)" | tee -a "$SUM"; SKIP=$((SKIP+1));;
  esac
}

IFS=',' read -ra TL <<< "$TESTS"
for t in "${TL[@]}"; do
  [ -z "$t" ] && continue
  h="test=$t&seed=$SEED"
  [ -n "$CFG" ] && h="$h&cfg=$CFG"
  [ "$TELE" = "1" ] && h="$h&tele=1&teleout=$OUT/test-$t.csv"
  if [ "$VID" = "1" ]; then
    mkdir -p "$OUT/vid-$t"
    h="$h&vid=$OUT/vid-$t&videvery=$VEVERY"
  fi
  one "test=$t" "$h" "$OUT/test-$t.log"
done

printf '\n=== ИТОГ: PASS=%d FAIL=%d SKIP=%d ===\n' "$PASS" "$FAIL" "$SKIP" | tee -a "$SUM"
echo "логи: $OUT"
[ "$FAIL" -eq 0 ] && [ "$SKIP" -eq 0 ] && exit 0 || exit 1
