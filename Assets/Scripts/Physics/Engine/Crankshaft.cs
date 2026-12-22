// Коленвал (этап 4б, ТЗ §11.1/§11.2, каталог Engine/):
// I_e·dω_e/dt = T_engine(throttle, rpm, profile) − T_load(сцепление)
// − T_friction(rpm). Составляющие момента:
//   T_gas  — моментная кривая (TorqueCurve) · throttle · health; отсечка
//            (limiterRpm−60): срез ×0.2 — та же семантика, что baseline
//            (cut → tqE·0.2), «срез, не полка»;
//   T_fric — внутренние потери: −frictionCoeff·(0.5+4.5·rpm/10000), Н·м —
//            растут с оборотами (подшипники, ГРМ, обвес приводов);
//   T_pump — насосные потери при закрытом дросселе (engine braking, §12):
//            −pumpTorque·(1−throttle)·clamp((rpm−1500)/3000,0,1) — отрицательный
//            момент идёт через трансмиссию на заднее колесо (не искусственный
//            коэффициент на Rigidbody). Taper по оборотам сохранён из baseline
//            (коррекция 19.12: на низах и холостых не включается — не дёргает
//            и не глушит; пик 3-6k). Дефолт pumpTorque=5 Н·м эквивалентен
//            baseline-члену TorqueAt·0.30·0.5 (пик 0.15·TPEAK≈7.2) с запасом
//            на гейт brakeDist ±1.0 (торможение и так доминируется coastDrag);
//   T_idle — регулятор холостого хода: держит ω_e на idleRpm при закрытом
//            дросселе (пропорциональный, насыщение idleMaxTorque,
//            ×(1−throttle)) — анти-столл. В режиме STICK (жёсткая связь с
//            колесом) регулятор не нужен и НЕ применяется (Transmission:
//            коленвал удерживается колесом, риск глохания отсутствует).
//
// Инерция engineInertia используется ТОЛЬКО в этом ОДУ (свободный ход и
// проскальзывание сцепления): в STICK коленвал жёстко связан с колесом
// (ω_e = ω_wheel·G), и I_e·G² добавил бы сотни кг приведённой массы к
// колесу — гейт t20. Дефолт 0.05 кг·м² — маховик+диск сцепления мотора
// эндуро; на Free-rev (нейтраль) разгон ~600-900 рад/с² при 30-45 Н·м.
//
// Жёсткий предел оборотов: ω ≤ (limiterRpm+150) — в нейтрали с отсечкой
// момент не падает до нуля (×0.2), и без клампа двигатель раскручивался бы
// за отсечку неограниченно (baseline клампил rpm на RLM).
using System;

namespace Vmx
{
    public class Crankshaft
    {
        public double omega;   // угловая скорость коленвала, рад/с
        // составляющие момента этого шага, Н·м (телеметрия/Transmission)
        public double tGas, tFric, tPump, tIdle, tNet;
        public bool Limiter;   // отсечка (rpm ≥ limiterRpm−60) — срез ×0.2

        public double Rpm { get { return omega * 60.0 / (2.0 * Math.PI); } }
        // engine braking на коленвалу (отрицательна): насос + трение (§12)
        public double EngineBrakeTorque { get { return tFric + tPump; } }

        public static double IdleOmega { get { return VmxConfig.Cur.idleRpm * 2.0 * Math.PI / 60.0; } }

        public void Reset()
        {
            omega = IdleOmega;
            tGas = tFric = tPump = tIdle = tNet = 0;
            Limiter = false;
        }

        // Моменты этого шага. throttle — сглаженный дроссель (VmxVehicle
        // first-order lag, остаток baseline), health — 1−0.4·damage.
        // tNet — полный (с регулятором холостых); для STICK-ветки
        // Transmission берёт tGas+tFric+tPump ( регулятор в жёсткой связи
        // не применяется — см. заголовок)
        public void ComputeTorques(double throttle, double health)
        {
            double r = Rpm;
            double rlim = VmxConfig.Cur.limiterRpm;
            Limiter = r >= rlim - 60.0;
            tGas = TorqueCurve.At(r) * throttle * health * (Limiter ? 0.2 : 1.0);
            tFric = -VmxConfig.Cur.frictionCoeff * (0.5 + 4.5 * r / 10000.0);
            tPump = -VmxConfig.Cur.pumpTorque * (1.0 - throttle) * M.Clamp((r - 1500.0) / 3000.0, 0, 1);
            tIdle = M.Clamp(VmxConfig.Cur.idleGain * (IdleOmega - omega), 0, VmxConfig.Cur.idleMaxTorque) * (1.0 - throttle);
            tNet = tGas + tFric + tPump + tIdle;
        }

        // Свободный шаг (сцепление выключено/проскальзывает):
        // I_e·dω_e = tNet − tLoad. Вызывается из Transmission (SLIP-ветка)
        public void StepFree(double dt, double tLoad)
        {
            double ie = Math.Max(0.005, VmxConfig.Cur.engineInertia);
            omega += (tNet - tLoad) * dt / ie;
            double wMax = (VmxConfig.Cur.limiterRpm + 150.0) * 2.0 * Math.PI / 60.0;
            if (omega > wMax) omega = wMax;
            if (omega < 0) omega = 0;
        }
    }
}