// TerrainMaterial (этап 4в, ТЗ §13, каталог Terrain/): физические свойства
// классов поверхностей ЧИТАЮТСЯ ИЗ КОНФИГА (VmxConfig.Cur) — здесь не
// дублируются, только доступ по индексу класса. Классы: World.GRASS..SNOW
// (0..6) + World.LOOSE (7, «рыхлый грунт» — полигон lab, World.LabGeom).
//
// Геттеры — чтение массивов текущего DTO (atomic swap VmxConfig.Cur):
// hot-reload конфига вступает в силу со следующего шага, кэша нет. Индекс
// клампится в [0; LOOSE] — класс за пределами таблицы не роняет физику.
//
// Baseline 4б: дефолты массивов конфига совпадают с величинами, которые
// выводил TireSurface (этап 3б) из World.SURF_GRIP/SURF_DRAG/MU_LAT, —
// поведение не меняется, пока конфиг не отредактирован.
using UnityEngine;

namespace Vmx
{
    public static class TerrainMaterial
    {
        static int Idx(int surf) { return M.ClampI(surf, 0, World.LOOSE); }

        // μ-масштаб продольный (замена TireSurface.MuScale)
        public static double MuScale(int surf) { return VmxConfig.Cur.terrMu[Idx(surf)]; }
        // μ-масштаб боковой (замена TireSurface.MuLatScale)
        public static double MuLatScale(int surf) { return VmxConfig.Cur.terrMuLat[Idx(surf)]; }
        // жёсткость шины (замена TireSurface.StiffScale)
        public static double StiffScale(int surf) { return VmxConfig.Cur.terrStiff[Idx(surf)]; }
        // добавка сопротивления качению на поверхности (складывается с
        // rollResF/rollResR в WheelDynamics), безразмерная 0..1
        public static double RollResAdd(int surf) { return VmxConfig.Cur.terrRollRes[Idx(surf)]; }
        // деформативность 0..1 (насколько колесо режет грунт) — базовая,
        // без поправки на влажность (её вносит TerrainContact, §13.3)
        public static double Deformability(int surf) { return VmxConfig.Cur.terrDeform[Idx(surf)]; }
        // предельная глубина колеи (sinkage), м — насыщение деформации
        public static double SinkageMax(int surf) { return VmxConfig.Cur.terrSink[Idx(surf)]; }
    }
}