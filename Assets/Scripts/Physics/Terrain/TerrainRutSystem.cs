// TerrainRutSystem (этап 4в, ТЗ §13.2): агрегация ячеек деформации в колею —
// запись колеи (глубина, габариты, направление) на чанк + запрос «есть ли
// колея в этой точке и какой глубины» для TerrainContact (сопротивление и
// проскальзывание в колее против окружающей целины).
//
// Агрегация — на чанк: в чанке с cut>порога не более одной колеи (коридор).
// Глубина = max cut чанка, габариты/направление — по осям распределения ячеек
// cut>порога. Пересчёт — ЛЕНИВЫЙ и троттлированный: только когда чанк dirty
// (cut менялся) и изменение max cut превысило порог (агрегат не пересчитывается
// на каждом шаге — §19). Запрос — чтение записи чанка + проверка точки в
// ориентированном прямоугольнике (оси совпадают с X или Z — dir из габаритов).
//
// Влияние на контакт (вносит TerrainContact): колесо в колее получает
// добавочное сопротивление качению и drag (terrRutDrag·глубина) — «сопротивление
// в колее»; боковое сцепление в колее не меняется (направление колеи удерживает
// колесо — эффект в geometry, не в μ).
using System;

namespace Vmx
{
    public static class TerrainRutSystem
    {
        // запись колеи чанка (has=false — колеи нет)
        public struct Rut
        {
            public bool has;
            public double cx, cz;        // центр колеи (мир)
            public double dirX, dirZ;    // направление колеи (вдоль длинной оси)
            public double halfLen, halfWid;
            public double depth;         // max cut (м)
        }

        static readonly Rut[] ruts = new Rut[TerrainDeformation.CGRID * TerrainDeformation.CGRID];
        const float THR = 0.015f;        // порог ячейки «это колея», м

        // глубина колеи в точке (м); 0 — колеи нет. Троттлинг пересчёта:
        // чанк dirty и |maxCut − stamp| > 0.02 → пересчитать агрегат.
        public static float RutDepthAt(double x, double z)
        {
            double fx = (x + World.HALF) / TerrainDeformation.CELLSZ;
            double fz = (z + World.HALF) / TerrainDeformation.CELLSZ;
            int ix = (int)Math.Floor(fx), iz = (int)Math.Floor(fz);
            int cx = M.ClampI(ix >> 5, 0, TerrainDeformation.CGRID - 1);
            int cz = M.ClampI(iz >> 5, 0, TerrainDeformation.CGRID - 1);
            int ci = (cz << 6) | cx;
            TerrainDeformation.Chunk ch = TerrainDeformation.GetChunk(cx, cz);
            if (ch == null) return 0f;

            if (ch.dirty)
            {
                // троттлинг: пересчёт только при заметном изменении max cut
                double maxCut = ScanMax(ch);
                if (Math.Abs(maxCut - ch.cutStamp) > 0.02 || (maxCut > 0 && ruts[ci].depth == 0))
                {
                    Recalc(ch, cx, cz, ci, maxCut);
                    ch.dirty = false;
                    ch.cutStamp = maxCut;
                }
            }
            Rut r = ruts[ci];
            if (!r.has) return 0f;
            double dx = x - r.cx, dz = z - r.cz;
            double along = dx * r.dirX + dz * r.dirZ;
            double across = dx * (-r.dirZ) + dz * r.dirX;
            if (Math.Abs(along) <= r.halfLen && Math.Abs(across) <= r.halfWid)
                return (float)r.depth;
            return 0f;
        }

        static double ScanMax(TerrainDeformation.Chunk ch)
        {
            double mx = 0;
            float[] cu = ch.cut;
            for (int i = 0; i < cu.Length; i++) if (cu[i] > mx) mx = cu[i];
            return mx;
        }

        // агрегация ячеек cut>THR чанка в запись колеи: центр, габариты,
        // направление (длинная ось), глубина (max cut)
        static void Recalc(TerrainDeformation.Chunk ch, int cx, int cz, int ci, double maxCut)
        {
            Rut r = default;
            float[] cu = ch.cut;
            const int CC = TerrainDeformation.CC;
            double sx = 0, sz = 0;
            int n = 0;
            int minI = CC, maxI = -1, minJ = CC, maxJ = -1;
            double x0 = cx * TerrainDeformation.CHUNK - World.HALF;
            double z0 = cz * TerrainDeformation.CHUNK - World.HALF;
            for (int j = 0; j < CC; j++)
                for (int i = 0; i < CC; i++)
                {
                    if (cu[j * CC + i] > THR)
                    {
                        double wx = x0 + i + 0.5, wz = z0 + j + 0.5;
                        sx += wx; sz += wz; n++;
                        if (i < minI) minI = i;
                        if (i > maxI) maxI = i;
                        if (j < minJ) minJ = j;
                        if (j > maxJ) maxJ = j;
                    }
                }
            if (n == 0) { ruts[ci] = r; return; }
            r.has = true;
            r.cx = sx / n; r.cz = sz / n;
            r.depth = maxCut;
            int spanI = maxI - minI + 1, spanJ = maxJ - minJ + 1;
            // направление — вдоль более длинной оси габарита
            if (spanI >= spanJ)
            {
                r.dirX = 1; r.dirZ = 0;
                r.halfLen = (spanI + 1) * 0.5;
                r.halfWid = (spanJ + 1) * 0.5;
            }
            else
            {
                r.dirX = 0; r.dirZ = 1;
                r.halfLen = (spanJ + 1) * 0.5;
                r.halfWid = (spanI + 1) * 0.5;
            }
            ruts[ci] = r;
        }

        public static void Reset()
        {
            for (int i = 0; i < ruts.Length; i++) ruts[i] = default;
        }
    }
}