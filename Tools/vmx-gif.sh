#!/usr/bin/env bash
# Склейка покадровых снимков (hash vid=...&videevery=N) в GIF.
# ffmpeg на машине нет — склейка через PIL (установлен в system python3).
#
# Запуск:
#   Tools/vmx-gif.sh ДИР_с_кадрами [РЕЗУЛЬТАТ.gif] [FPS] [MAXWA]
# ДИР должен содержать f00000.png, f00001.png, ...
set -u
DIR="${1:?нужен каталог с кадрами fNNNNNN.png}"
OUT="${2:-${DIR%/}/run.gif}"
FPS="${3:-10}"
MAXW="${4:-640}"
python3 - "$DIR" "$OUT" "$FPS" "$MAXW" <<'PY'
import sys, glob, os
from PIL import Image
d, out, fps, maxw = sys.argv[1], sys.argv[2], float(sys.argv[3]), int(sys.argv[4])
files = sorted(glob.glob(os.path.join(d, "f*.png")))
if not files:
    print("нет кадров f*.png в", d); sys.exit(1)
frames = []
for f in files:
    im = Image.open(f).convert("RGB")
    if im.width > maxw:
        im = im.resize((maxw, int(im.height * maxw / im.width)))
    frames.append(im)
dur = int(1000 / fps)
frames[0].save(out, save_all=True, append_images=frames[1:], duration=dur, loop=0)
print("GIF:", out, "кадров:", len(frames), "размер:", os.path.getsize(out))
PY
