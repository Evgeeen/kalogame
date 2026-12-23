// Состояние колеса (этап 3а, ТЗ §5, каталог Wheels/): собственное
// вращательное состояние колеса — колесо перестаёт быть «визуальным spin
// из скорости байка». Два экземпляра (перед/зад) — статические поля
// VmxVehicle.whF/whR; сброс — VmxVehicle.ResetStatics (вход в Play),
// Place (телепорт) и WalkStep (пешком). Обычный класс, без Unity-сущностей.
// Заполняется WheelDynamics.Step на каждом фикс-шаге контакта.
namespace Vmx
{
    public class WheelState
    {
        public double w;         // угловая скорость ω, рад/с (+ = вперёд по курсу)
        public double ang;       // угол вращения, рад (визуал меша колеса)
        public bool contact;     // контакт в этом шаге (луч подвески в зоне)
        public double loadN;     // нормальная нагрузка, Н (доля·m·g)
        public double fx;        // продольная сила в контакте, Н (+ = вперёд)
        public double kappa;     // продольное скольжение κ = (ω·r − v)/max(|v|, v_eps)
        public double s;         // доля скольжения 0..S_MAX (фасад для b.slip)
        // Задача 1 (24.12): клипы ω этого шага (wMin..wMax из Step) —
        // ApplyFx перекладывает их после коррекции импульса
        public double wLo;
        public double wHi;

        public void Reset()
        {
            w = 0; ang = 0; contact = false;
            loadN = 0; fx = 0; kappa = 0; s = 0;
            wLo = 0; wHi = 0;
        }
    }
}