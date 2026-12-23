// Геометрия рулевого узла (этап 4а, ТЗ §9): угол наклона колонки (rake),
// вынос triple clamp (offset) и механический trail — плечо, через которое
// боковая сила передней шины создаёт момент на рулевом механизме (и рыскание
// рига — силы прикладываются в точках контактов, VmxVehicle).
//
// Trail (механический, плоская земля):
//   t = (R·sin σ − c) / cos σ
// где σ — наклон колонки от вертикали (rake, рад), c — вынос (перпендикуляр-
// ное расстояние от оси рулевого узла до оси колеса, м), R — радиус колеса.
// Для эндуро: σ≈27° (0.47 рад), c≈0.03 м, R=0.35 м → t≈0.14 м — типичная
// величина trailmoto 0.08-0.15 м. Знак: t>0 — пятно контакта ПОЗАДИ точки
// пересечения оси с землёй (собственное выравнивание, caster).
//
// Момент от боковой силы передней шины относительно рулевой оси (вывод,
// оси Unity x=вправо, y=вверх, z=вперёд): ось колонки t̂=(0,cosσ,−sinσ)
// (верх позади); пятно контакта r=(0,0,−t) относительно точки пересечения
// оси с землёй; сила на колесо от земли F=(−fyF,0,0) (fyF — знаковая боковая
// сила шины в осях колеса, как в TireSlip/VmxVehicle: fyF<0 в правом пово-
//оте). Момент M = r×F = (0, t·fyF, 0); его проекция на рулевую ось
// M_t̂ = t·fyF·cosσ. Правый поворот (fyF<0) даёт M_t̂<0 — доворот руля влево,
// к центрированию (caster): курс байка следует за силами шин, а не задаётся
// командой напрямую (ТЗ §9/§24).
using System;

namespace Vmx
{
    public struct SteeringGeometry
    {
        public double rake;     // наклон колонки от вертикали, рад (+ = верх позади)
        public double offset;   // вынос triple clamp (ось рулевого узла → ось колеса), м
        public double trail;    // механический trail, м

        // Из конфига (hot-reload: вызывается каждый шаг). Радиус колеса —
        // radiusF (переднее колесо рулится; зад — нет).
        public static SteeringGeometry FromConfig()
        {
            VmxPhysicsDto c = VmxConfig.Cur;
            double rake = M.Clamp(c.steerRake, 0, 1.2);
            double off = M.Clamp(c.steerOffset, -0.1, 0.2);
            double r = M.Clamp(c.radiusF, 0.1, 0.8);
            double trail = (r * Math.Sin(rake) - off) / Math.Cos(rake);
            // физический смысл: trail не отрицательнее −0.2 м (анти-caster
            // за краем правки) и не больше 0.5 м (иначе руль «мёртвый»)
            trail = M.Clamp(trail, -0.2, 0.5);
            return new SteeringGeometry { rake = rake, offset = off, trail = trail };
        }

        // Момент боковой силы передней шины на рулевом механизме, Н·м.
        // fyF — знаковая сила шины (TireModel.Lateral), знак по выводу выше:
        // mTire = trail·fyF·cosσ; при fyF<0 (правый поворот) момент
        // центрирует руль. В воздухе fyF=0 — момента нет.
        public double TireMoment(double fyF, double steerAngle)
        {
            return trail * fyF * Math.Cos(M.Clamp(steerAngle, -1.0, 1.0)) * Math.Cos(rake);
        }
    }
}