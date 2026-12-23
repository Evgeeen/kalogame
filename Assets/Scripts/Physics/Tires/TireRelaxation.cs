// Переходное формирование боковой силы (этап 3б, ТЗ §6): шина не передаёт
// боковую силу мгновенно — пятно контакта «переносится», сила догоняет
// установившееся значение F_target с постоянной времени
//   τ = σ / max(|v|, v_eps),  σ — длина релаксации (м).
// Дискретизация — первый порядок на фикс-шаге:
//   F += (F_target − F)·dt/τ,  коэффициент клампится в [0,1]
// (при τ < dt — сила приходит за один шаг, схема остаётся устойчивой).
// Состояние — один экземпляр на колесо (перед/зад); сброс — ResetStatics
// VmxVehicle (вход в Play), Place (телепорт), WalkStep (пешком).
// На малой скорости τ велика (σ/0.5) — сила формируется медленно, как
// у настоящей шины; на скорости τ→мала — сила практически мгновенная.
namespace Vmx
{
    public class TireRelaxation
    {
        public double fy;    // текущая боковая сила, Н (знак — как у F_target)

        public void Reset() { fy = 0; }

        public double Step(double target, double vAbs, double sigma, double dt)
        {
            double tau = sigma / System.Math.Max(System.Math.Abs(vAbs), WheelDynamics.V_EPS);
            double k = tau > 0 ? dt / tau : 1.0;
            if (k > 1.0) k = 1.0;
            if (k < 0.0) k = 0.0;
            fy += (target - fy) * k;
            return fy;
        }
    }
}