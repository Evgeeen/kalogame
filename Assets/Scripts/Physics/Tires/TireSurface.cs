// Поверхность → параметры шины (этап 3б, ТЗ §6; этап 4в — ТЗ §13): маппинг
// классов грунта (SurfaceIdx: GRASS..SNOW + LOOSE) в поправки tire-модели.
//
// С 4в свойства ЧИТАЮТСЯ ИЗ КОНФИГА (VmxConfig.Cur terrMu/terrMuLat/terrStiff
// через TerrainMaterial) — физические свойства покрытий вынесены в конфиг
// (пункт 1/3 задачи), hot-reload действует со следующего шага. Дефолты конфига
// совпадают с величинами, которые выводила прежняя таблица из World.SURF_*:
//   MuScale    = SURF_GRIP[i] / SURF_GRIP[DIRT] — μ-масштаб (grunt-эталон 1.0);
//   MuLatScale = MU_LAT[i]  / MU_LAT[DIRT]      — боковой μ-масштаб;
//   StiffScale = clamp(1.25 − SURF_DRAG[i], 0.45, 1.15) — жёсткость шины.
//
// Поля MuScale/MuLatScale/StiffScale — прежняя таблица (справка/дефолты из
// World.SURF_*); методы Mu/MuLat/Stiff с 4в идут через конфиг, а не через них.
using UnityEngine;

namespace Vmx
{
    public static class TireSurface
    {
        public static readonly double[] MuScale;
        public static readonly double[] MuLatScale;
        public static readonly double[] StiffScale;

        static TireSurface()
        {
            int n = World.SURF_GRIP.Length;
            MuScale = new double[n];
            MuLatScale = new double[n];
            StiffScale = new double[n];
            for (int i = 0; i < n; i++)
            {
                MuScale[i] = World.SURF_GRIP[i] / World.SURF_GRIP[World.DIRT];
                MuLatScale[i] = World.MU_LAT[i] / World.MU_LAT[World.DIRT];
                StiffScale[i] = M.Clamp(1.25 - World.SURF_DRAG[i], 0.45, 1.15);
            }
        }

        // с этапа 4в — источник свойств в конфиге (TerrainMaterial), а не в
        // статической таблице выше (baseline 4б: дефолты конфига = значениям
        // таблицы, поведение не меняется до правки конфига)
        public static double Mu(int surf) { return TerrainMaterial.MuScale(surf); }
        public static double MuLat(int surf) { return TerrainMaterial.MuLatScale(surf); }
        public static double Stiff(int surf) { return TerrainMaterial.StiffScale(surf); }
    }
}