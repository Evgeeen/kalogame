// Состояние и сила заднего маятника (этап 3в, ТЗ §8, каталог Suspension/).
// Структура та же, что у FrontFork; отличие — пружина и демпфер стоят на
// амортизаторе, связь хода колеса с ходом амортизатора — линк (RearLinkage):
//   s_sh = ∫MR(s)ds,  F на колесо = F_shock·MR(s),  ṡ_sh = MR(s)·ṡ.
// Дефолты MR=1, LinkProg=0 — эквивалентность прямой пружине (baseline 3в);
// реальная линковка — калибровать на этапе 11. Статический экземпляр
// SuspensionSystem.rear; сброс — SuspensionSystem.Reset.
namespace Vmx
{
    public class RearSwingarm
    {
        // ---- публичное состояние (телеметрия, фасад VmxVehicle) ----
        public double s;            // ход сжатия колеса, м (0..Travel)
        public double sDot;         // скорость хода колеса, м/с (+ = сжатие)
        public double dampVel;      // скорость демпфера на амортизаторе, м/с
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

        // Сила пружины НА КОЛЕСО на ходе s колеса: пружина и преднатяг —
        // на амортизаторе (s_sh = ShockTravel(s)), на колесо — через
        // motion ratio MR(s) (виртуальная работа). При MR=1, LinkProg=0
        // тождественно прямой SpringForce (дефолт = baseline 3в).
        public double SpringForce(double s, SuspensionParameters p, RearLinkage l)
        {
            double sSh = l.ShockTravel(s);
            double x = l.Travel > 1e-9 ? M.Clamp(sSh / l.Travel, 0, 1) : 0;
            double fShock = p.Preload + p.SpringRate * sSh * (1 + p.Progression * x);
            return fShock * l.MotionRatioAt(s);
        }
    }
}