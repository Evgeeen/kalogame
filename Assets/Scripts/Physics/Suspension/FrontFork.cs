// Состояние и сила передней вилки (этап 3в, ТЗ §7, каталог Suspension/).
// Статический экземпляр SuspensionSystem.front (один байк на сцену);
// сброс — SuspensionSystem.Reset (вход в Play через VmxVehicle.ResetStatics,
// телепорт Place, пешком WalkStep) — как у колёс 3а и шин 3б.
// Ход s: 0 = полный отбой, >0 = сжатие (м). Геометрия хода — от лучей
// подвески (SuspensionSystem): s = lrest − dist, кламп [0; Travel].
// ṡ — производная хода (скорость демпфера).
// Двухмассовая динамика (упрощённая): m_u·s̈ = F_ground − F_spring −
// F_damper − F_bumpstop. Пока колесо на грунте, связь s = s_geo выполняется
// геометрией луча, F_ground = m_u·a_wheel + F_susp — реакция связи;
// нагрузка шины F_z = F_spring + F_damper + F_bumpstop + m_u·a_wheel ≥ 0
// (шина не тянет). В воздухе ход интегрируется свободно (отбой без грунта):
// s̈ = −(F_spring + c_reb·ṡ)·(1/m_u + 1/m_chassis) — сила связи равна нулю.
namespace Vmx
{
    public class FrontFork
    {
        // ---- публичное состояние (телеметрия, фасад VmxVehicle) ----
        public double s;            // ход сжатия, м (0..Travel)
        public double sDot;         // скорость хода, м/с (+ = сжатие)
        public double dampVel;      // скорость демпфера = ṡ (телеметрия)
        public double fz;           // нормальная нагрузка шины F_z, Н
        public double frameForce;   // сила, передаваемая на раму, Н
        public bool bump;           // отбойник работает в этом шаге
        public bool contact;        // контакт в этом шаге
        public int bumpHits;        // счётчик пробоев отбойника (фронт события)

        // ---- внутренняя история ----
        public double sPrevGeo;     // предыдущий геометрический ход (для ṡ)
        public bool hasPrevGeo;
        public double hPrev;        // высота грунта под колесом (a_wheel)
        public double vPrev;        // вертикальная скорость слежения
        public double aSm;          // сглаженное a_wheel
        public bool hasHist;
        public bool lastBump;       // флаг отбойника предыдущего шага

        public void Reset()
        {
            s = 0; sDot = 0; dampVel = 0; fz = 0; frameForce = 0;
            bump = false; contact = false; bumpHits = 0;
            sPrevGeo = 0; hasPrevGeo = false;
            hPrev = 0; vPrev = 0; aSm = 0; hasHist = false;
            lastBump = false;
        }

        // Сила пружины на ходе s (прямая, передняя вилка): преднатяг +
        // k·s·(1+progression·s/Travel). Прогрессия — надбавка жёсткости
        // к концу хода (семантика прежнего KPROG в относительных единицах).
        public double SpringForce(double s, SuspensionParameters p)
        {
            double x = p.Travel > 1e-9 ? M.Clamp(s / p.Travel, 0, 1) : 0;
            return p.Preload + p.SpringRate * s * (1 + p.Progression * x);
        }
    }
}