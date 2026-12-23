// Сцепление (этап 4б, ТЗ §11.2, каталог Engine/): передаваемый момент и
// проскальзывание. Рычаг сцепления сейчас АВТОМАТИЧЕСКИЙ (e=1 — включено;
// канала сцепления во вводе нет, ТЗ §12); выключение:
//   • при переключении передачи (GearboxModel.Shifting — прерывание момента,
//     длительность shiftTime; колонка shiftCut телеметрии);
//   • в нейтрали (e=0 — семантика baseline grR=0).
//
// Модель «stick-slip с ёмкостью» (выбор варианта — калибровка lab 4б):
//   STICK (e>0 и ω_барабана ≥ STICK_FLOOR): жёсткая связь — ω_e привязано
//     к ω_p = ω_wheel·G (Transmission), передаваемый момент равен моменту
//     сопротивления системы. Это воспроизводит кинематические обороты
//     baseline (rpm = wheelRpm·G) и момент TorqueAt·G без добавления
//     инерции коленвала в интегрирование колеса (t20-гейт);
//   SLIP (e<1 или ω_p < STICK_FLOOR — старт, блокировка, ползкий съезд):
//     T_c = e·clamp(CLUTCH_SLIP_K·Δω, ±clutchCapacity) — вязко-фрикционная
//     характеристика; коленвал интегрируется свободно (Crankshaft.StepFree).
//
// Обоснование CLUTCH_SLIP_K=0.32 Н·м/(рад/с):
//   • на старте (ω_p=0, Δω≈94): T_c≈30 Н·м → 720 Н·м на колесе 1-й передачи
//     ≈ baseline TorqueAt(900)·G1 = 29.8·24 = 715 Н·м — момент старта
//     сохранён (чистое кулоновское насыщение capacity дало бы burnout-
//     старт: capacity·G ≈ 1080 Н·м при силе сцепления ~2 кН);
//   • при блокировке заднего колеса (торможение, ω_p=0) регулятор
//     холостого хода уравновешивается вязкой нагрузкой: ω_e ≈
//     (idleMaxTorque−T_fric)/k ≈ 92 рад/с ≈ 880 об/мин — двигатель НЕ
//     глохнет и не нулёится (proof §11.2а: rpm ≠ 0, clutchSlip = Δω ≈ 93);
//   • equilibrium Δω при полном газе (tGas−T_fric)/k ≈ 91 рад/с — короткий
//     flare оборотов при старте (реальное автоматное сцепление буксует до
//     синхронизации), после — STICK (ω_p ≥ STICK_FLOOR при v ≳ 1.2 м/с).
// clutchCapacity (конфиг, дефолт 45 Н·м) ограничивает T_c только на жёстких
// flare (Δω ≥ ~140 рад/с — burnout); в штатных режимах не активен.
using System;

namespace Vmx
{
    public class ClutchModel
    {
        // вязкость проскальзывания, Н·м на (рад/с) Δω — калибровка выше
        public const double CLUTCH_SLIP_K = 0.32;
        // порог жёсткой связи: ω_барабана ≥ 0.9·ω_idle — ниже (старт,
        // блокировка, ползкий съезд) сцепление проскальзывает и держит
        // двигатель на холостых (baseline-пол rpm=max(900, wheelRpm·G))
        public const double STICK_FLOOR_FRAC = 0.9;
        public static double StickFloorOmega { get { return STICK_FLOOR_FRAC * Crankshaft.IdleOmega; } }

        public double Engaged;    // e: 0..1 (1 — включено)
        public double Torque;     // передаваемый момент T_c, Н·м (этот шаг)
        public double SlipOmega;  // Δω = ω_e − ω_p, рад/с (знаковое) — телеметрия clutchSlip
        public bool Slipping;     // состояние проскальзывания

        public void Reset() { Engaged = 1; Torque = 0; SlipOmega = 0; Slipping = false; }

        // Момент проскальзывания (SLIP-ветка): вязкая характеристика,
        // не превышающая ёмкость clutchCapacity
        public double SlipTorque(double deltaOmega, double engaged)
        {
            return engaged * M.Clamp(CLUTCH_SLIP_K * deltaOmega,
                -VmxConfig.Cur.clutchCapacity, VmxConfig.Cur.clutchCapacity);
        }

        // Автоматическое включение сцепления (fix-1 P0 3.3 — нет idle creep).
        // e = f(rpm, throttle): на холостых (rpm ≤ idle+200) при закрытом
        // дросселе — e=0 (центробежное сцепление выключено: стоящий байк не
        // ползёт. Прежний e≡1: момент проскальзывания 0.32·Δω ≈ 30 Н·м × G1=24
        // ≈ 720 Н·м на колесе — creep 0→1.1 м/с за 0.6 с); на газе — e=1
        // сразу (трогание без задержки); без газа — нарастание с оборотами
        // выше idle+200..idle+1500 (полное включение на idle+1500).
        // Ветка STICK (omegaP ≥ floor) не затронута: там e определяет
        // Transmission (нейтраль/переключение), а на скорости обороты
        // высоки → e=1.
        public double AutoEngaged(double rpm, double throttle)
        {
            if (throttle > 0.02) return 1.0;
            double idle = VmxConfig.Cur.idleRpm;
            return M.Clamp((rpm - (idle + 200.0)) / 1300.0, 0.0, 1.0);
        }
    }
}