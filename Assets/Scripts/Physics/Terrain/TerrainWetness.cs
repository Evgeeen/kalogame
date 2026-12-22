// TerrainWetness (этап 4в, ТЗ §13.3): влажность грунта — поле по ячейкам
// (чанкам). Источники: близость воды (базовый рельеф: низкая местность у
// моря/озера мокрее — World.BaseHAt против World.SEA) + влажностный шум
// World.WetAt + конфигурационный шум (wetNoise). Поле ПРЕДВАРИТЕЛЬНОЕ (задача
// помечает влажность как preliminary): влияние на μ и деформативность
// MUD/SAND/LOOSE вносит TerrainContact (wetMuFactor/wetDeformFactor).
//
// wetnessOverride (конфиг): −1 — поле, 0 — сухо, 1 — полностью мокро (A/B-
// тест §13: один сценарий при 0 и 1, разница μ/slip — доказательство).
//
// Хранение: чанки wetness-ячеек (byte 0..255) выделяются лениво при первом
// касании (Touch из TerrainDeformation.Accumulate) и наполняются из текущего
// конфига; для невыделенных чанков значение считается на лету (та же формула)
// — поле детерминировано координатами, хранение нужно для единства значений
// в зоне деформации и для «поля по чанкам/ячейкам» (пункт 4 задачи).
// Hot-reload конфига: уже сохранённые ячейки retain старое значение до сброса
// (вход в Play — TerrainWetness.Reset); новые чанки берут новый конфиг.
using System;

namespace Vmx
{
    public static class TerrainWetness
    {
        const int WCG = TerrainDeformation.CGRID;          // 64
        const int CC = TerrainDeformation.CC;              // 32

        sealed class WetChunk { public readonly byte[] w = new byte[CC * CC]; }
        static readonly WetChunk[] wchunks = new WetChunk[WCG * WCG];

        // влажность в точке (0..1): override → сохранённая ячейка → на лету
        public static double WetAt(double x, double z)
        {
            double ov = VmxConfig.Cur.wetnessOverride;
            if (ov >= 0) return ov;
            double fx = (x + World.HALF) / TerrainDeformation.CELLSZ;
            double fz = (z + World.HALF) / TerrainDeformation.CELLSZ;
            int ix = (int)Math.Floor(fx), iz = (int)Math.Floor(fz);
            int cx = M.ClampI(ix >> 5, 0, WCG - 1), cz = M.ClampI(iz >> 5, 0, WCG - 1);
            WetChunk wc = wchunks[(cz << 6) | cx];
            if (wc != null) return wc.w[((iz & 31) * CC) + (ix & 31)] / 255.0;
            return Compute(x, z);
        }

        // формула поля: близость воды + влажностный шум + конфигурационный шум
        static double Compute(double x, double z)
        {
            VmxPhysicsDto c = VmxConfig.Cur;
            double baseH = World.BaseHAt(x, z);
            double waterProx = 1 - M.Clamp((baseH - World.SEA) / 2.0, 0, 1);
            double noise = (M.Vnoise(x * 0.05 + 13.7, z * 0.05 - 7.1) - 0.5) * 2 * c.wetNoise;
            double w = c.wetWaterProx * waterProx
                     + 1.3 * Math.Max(0, World.WetAt(x, z) - 0.45)
                     + noise;
            return M.Clamp(w, 0, 1);
        }

        // первое касание чанка (вызывается при выделении чанка деформации):
        // наполнить wetness-ячейки из текущего конфига
        internal static void Touch(int cx, int cz)
        {
            if (cx < 0 || cz < 0 || cx >= WCG || cz >= WCG) return;
            int ci = (cz << 6) | cx;
            if (wchunks[ci] != null) return;
            WetChunk wc = new WetChunk();
            double x0 = cx * TerrainDeformation.CHUNK - World.HALF;
            double z0 = cz * TerrainDeformation.CHUNK - World.HALF;
            for (int j = 0; j < CC; j++)
                for (int i = 0; i < CC; i++)
                    wc.w[j * CC + i] = (byte)(M.Clamp(Compute(x0 + i + 0.5, z0 + j + 0.5), 0, 1) * 255.0);
            wchunks[ci] = wc;
        }

        public static void Reset()
        {
            for (int i = 0; i < wchunks.Length; i++) wchunks[i] = null;
        }
    }
}