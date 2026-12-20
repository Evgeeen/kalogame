#!/usr/bin/env python3
# Детальные текстуры мира (см. план графики): тайловые 512² PNG в
# Assets/Resources/vmtex. Шум тайловый — сумма синусов с целыми волновыми
# числами fx,fy по обеим осям (период S), поэтому склейка тайла без шва.
# numpy нет — считаем чистым PIL; 512*512*~20 волн на текстуру ~3 с.
# Все текстуры — отклонения яркости вокруг 1.0 (0.82..1.18): шейдер
# умножает вершинный цвет класса на них, оттенок класса не двоится.
import math
import random
from PIL import Image

S = 512
TAU = 2 * math.pi


def waves(seed, n, kmax):
    rnd = random.Random(seed)
    out = []
    for i in range(n):
        out.append((rnd.randint(1, kmax), rnd.randint(1, kmax),
                    1.0 / (i + 1.2), rnd.uniform(0, TAU)))
    return out


def field(ws):
    # нормированная сумма синусов в диапазоне -1..1
    amp = sum(w[2] for w in ws)
    def f(x, y):
        v = 0.0
        for fx, fy, a, ph in ws:
            v += a * math.sin(TAU * (fx * x + fy * y) / S + ph)
        return v / amp
    return f


def save(name, fn):
    px = bytearray(S * S * 3)
    for y in range(S):
        for x in range(S):
            r, g, b = fn(x, y)
            o = (y * S + x) * 3
            px[o] = max(0, min(255, int(r * 255)))
            px[o + 1] = max(0, min(255, int(g * 255)))
            px[o + 2] = max(0, min(255, int(b * 255)))
    Image.frombytes("RGB", (S, S), bytes(px)).save(
        "/home/backend/.zcode/workspace/329b1e32-7e33-45cc-84b2-304237530b20/"
        "proto/mx-unity/Assets/Resources/vmtex/" + name + ".png")
    print(name, "ok")


# ---- грунт: комья и крапинка, без колеи (колеи пекутся в вершинный цвет
# на этапе BuildGround — иначе двойная колея в разных масштабах)
wf = field(waves(11, 14, 6))
wm = field(waves(12, 6, 3))


def dirt(x, y):
    v = 1.0 + 0.07 * wf(x, y) + 0.05 * wm(x, y)
    return v, v * 0.995, v * 0.985


# ---- трава: низкочастотные пятна (пыль/проплешины) + мелкая щетина
gf = field(waves(21, 12, 5))
gs = field(waves(22, 10, 40))


def grass(x, y):
    v = 1.0 + 0.10 * gf(x, y) + 0.05 * gs(x, y * 3)
    return v * 0.97, v, v * 0.93


# ---- камень: слоистость (горизонтальные полосы с warping) + крапинка
rf = field(waves(31, 8, 4))
rw = field(waves(32, 6, 3))
rs = field(waves(33, 10, 30))


def rock(x, y):
    w = 3.0 * rw(x, y)
    band = math.sin(TAU * y * 3 / S + w)
    v = 1.0 + 0.07 * band + 0.06 * rf(x, y) + 0.06 * rs(x, y)
    return v, v * 0.995, v * 1.01


# ---- песок: рябь + крапинка
sf = field(waves(41, 8, 8))
ss = field(waves(42, 10, 30))


def sand(x, y):
    w = 2.5 * sf(x, y)
    rip = math.sin(TAU * x * 6 / S + w)
    v = 1.0 + 0.07 * rip + 0.05 * ss(x, y)
    return v * 1.01, v, v * 0.97


# ---- снег: зерно + искры
nf = field(waves(51, 10, 30))
nn = field(waves(52, 8, 5))


def snow(x, y):
    v = 1.0 + 0.05 * nf(x, y) + 0.04 * nn(x, y)
    if nf(x + 7, y + 13) > 0.86:
        v += 0.10
    return v, v * 1.005, v * 1.02


save("dirt", dirt)
save("grass", grass)
save("rock", rock)
save("sand", sand)
save("snow", snow)


# ---- нормал-мапы (этап 5): из того же поля высот, конечная разность
# по тайлу. Поля периодичны (синусы с целыми волновыми числами), поэтому
# центральная разность на краю тайла шва не даёт
def save_n(name, hf, strength=4.0):
    px = bytearray(S * S * 3)
    for y in range(S):
        for x in range(S):
            hx = (hf(x + 1, y) - hf(x - 1, y)) * strength
            hy = (hf(x, y + 1) - hf(x, y - 1)) * strength
            nx, ny, nz = -hx, -hy, 1.0
            l = math.sqrt(nx * nx + ny * ny + nz * nz)
            o = (y * S + x) * 3
            px[o] = max(0, min(255, int((nx / l * 0.5 + 0.5) * 255)))
            px[o + 1] = max(0, min(255, int((ny / l * 0.5 + 0.5) * 255)))
            px[o + 2] = max(0, min(255, int((nz / l * 0.5 + 0.5) * 255)))
    Image.frombytes("RGB", (S, S), bytes(px)).save(
        "/home/backend/.zcode/workspace/329b1e32-7e33-45cc-84b2-304237530b20/"
        "proto/mx-unity/Assets/Resources/vmtex/" + name + "_n.png")
    print(name + "_n", "ok")


def dirt_h(x, y):
    return 0.07 * wf(x, y) + 0.05 * wm(x, y)


def grass_h(x, y):
    return 0.10 * gf(x, y) + 0.05 * gs(x, y * 3)


def rock_h(x, y):
    w = 3.0 * rw(x, y)
    return 0.07 * math.sin(TAU * y * 3 / S + w) + 0.06 * rf(x, y) + 0.06 * rs(x, y)


def sand_h(x, y):
    w = 2.5 * sf(x, y)
    return 0.07 * math.sin(TAU * x * 6 / S + w) + 0.05 * ss(x, y)


def snow_h(x, y):
    v = 0.05 * nf(x, y) + 0.04 * nn(x, y)
    if nf(x + 7, y + 13) > 0.86:
        v += 0.10
    return v


save_n("dirt", dirt_h)
save_n("grass", grass_h)
save_n("rock", rock_h)
save_n("sand", sand_h)
save_n("snow", snow_h)