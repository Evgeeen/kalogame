// Трансмиссия (этап 4б, ТЗ §11.2, каталог Engine/): координация
// коленвал → сцепление → КПП → главная пара → момент на заднем колесо
// (T_drive для WheelDynamics). Обороты двигателя привязаны к ω заднего
// колеса через передачи, а не только к скорости байка:
//   ω_p = ω_wheel·G — обороты барабана сцепления (первичный вал);
//   STICK (e>0, ω_p ≥ StickFloorOmega): ω_e := ω_p — жёсткая связь
//     (кинематика baseline rpm = wheelRpm·G), T_c = момент сопротивления
//     системы tGas+tFric+tPump (регулятор холостых в жёсткой связи не
//     применяется — двигатель не глохнет, он держится колесом);
//   SLIP (e<1 — нейтраль/переключение, или ω_p ниже пола — старт,
//     блокировка, ползкий съезд): T_c = e·clamp(k·Δω, ±capacity),
//     коленвал интегрируется свободно (Crankshaft.StepFree).
//
// На нулевой скорости — проскальзывание сцепления (старт): Δω = ω_e−0 ≈ 94
// рад/с → T_c ≈ 30 Н·м → ~720 Н·м на колесе 1-й ≈ baseline 715 Н·м
// (TorqueAt(900)·G1). При блокировке заднего колеса (ω_p=0) двигатель
// держится на ~880 об/мин регулятором холостых — rpm не нулёвый (proof
// §11.2а), сцепление проскальзывает (clutchSlip = Δω в телеметрии).
//
// Реактивный момент на раму (§11.1): ReactionTorque = −tNet·engineReactionGain
// — встречный момент от двигателя через опоры (знак: тяга +tNet → реакция
// nos-up/курга; engine braking — nos-down). Прикладывается VmxVehicle
// (только на земле — в воздухе реакция раскрутила бы агрегат двигатель+
// колесо, а воздушная модель держит его ω постоянной; см. VmxVehicle).
//
// Возвращает tDrive (Н·м, + вперёд) на заднее колесо. Нейтраль/переключение
// → e=0 → tDrive=0 (семантика baseline grR=0 и прерывание момента).
using System;

namespace Vmx
{
    public static class Transmission
    {
        public static double Step(EngineModel eng, double dt,
            double throttle, double health, bool neutral,
            double rearOmega, bool grounded)
        {
            Crankshaft crank = eng.crank;
            GearboxModel gb = eng.gb;
            ClutchModel cl = eng.clutch;

            // ручные команды Gear Up/Down — потребляются ЗДЕСЬ (фронт нажатия
            // = ровно одно переключение; флаги НЕ в пофреймовом сбросе
            // ReadInput — команда не теряется на кадрах без физшага)
            gb.Command(Sim.pk.gearUp, Sim.pk.gearDown);
            Sim.pk.gearUp = false; Sim.pk.gearDown = false;

            // таймер переключения
            gb.StepTimer(dt);

            // моменты двигателя (газ/трение/насос/холостые)
            crank.ComputeTorques(throttle, health);

            // включение сцепления: нейтраль или переключение — e=0
            // (прерывание момента на время shiftTime); иначе — автоматное
            // включение e=f(rpm,throttle) (fix-1 P0 3.3: на холостых и с
            // закрытым дросселем центробежное сцепление выключено — стоящий
            // байк не ползёт; на газе — e=1 сразу, трогание без задержки)
            double e = (neutral || gb.Shifting) ? 0.0 : cl.AutoEngaged(crank.Rpm, throttle);
            cl.Engaged = e;

            double G = neutral ? 0.0 : gb.CurrentRatio;
            double omegaP = rearOmega * G;          // обороты барабана сцепления
            double delta = crank.omega - omegaP;    // Δω = ω_e − ω_p
            cl.SlipOmega = delta;

            // Автоматика КПП (пороги baseline 9200/4200; на земле и не в
            // нейтрали — как baseline). Пороги оцениваются по ОБОРОТАМ
            // БАРАБАНА (ω_p = ω_wheel·G, с полом холостых — baseline
            // rpm = max(900, wheelRpm·grR) всегда была колёсной), а не по
            // оборотам коленвала: в SLIP коленвал свободен и на полном газе
            // раскручивается до отсечки — от коленвала автоматика дала бы
            // флаттер (смоук accel 4б: цепочка вверх до 6-й на 6 м/с, затем
            // вниз на <4200, цикл 1↔6 раз в 0.5 с, t20 не набирался)
            //
            // R2-4 (план §9 эт.C): заморозка автоматики при буксовке.
            // Барабанные обороты от БУКСУЮЩЕГО колеса (ω_p = ω_wheel·G) —
            // фантомные переключения: burnout на 1-й при v=6-7 м/с даёт
            // drum-rpm 9237>9200 → апшифт g1→g2 (замер ruts: slipR
            // 0.53-0.66, 23 переключения / 20 разворотов); оседание слипа —
            // rpm 4192-4199<4200 → дауншифт g2→g1 (whoops: цикл g2↔g3 от
            // slip-пиков 9218-9579 против реальных 4374). При |κR|>0.3
            // (s>0.15 — колесо заметно буксует) автоматика ЗАМОРОЖЕНА:
            // передача держится, пока колесо не синхронизируется со шасси —
            // как реальное КПП, не реагирующее на пробуксовку. κR —
            // ПРЕДЫДУЩЕГО шага (WheelDynamics ниже в кадре — лаг 10 мс,
            // тот же паттерн, что whF/whR в TerrainContact). Локот 0.4 с
            // (GearboxModel.AutoStep) сохранён.
            if (!neutral && grounded && Math.Abs(VmxVehicle.whR.kappa) <= 0.3)
                gb.AutoStep(Math.Max(Crankshaft.IdleOmega, omegaP) * 60.0 / (2.0 * Math.PI));

            double tNet;
            double tDrive;
            if (e > 0 && omegaP >= ClutchModel.StickFloorOmega)
            {
                // STICK: жёсткая связь. ω_e := ω_p — кинематика baseline;
                // T_c = момент сопротивления (равновесие двигателя в связи);
                // инерция коленвала в интегрирование колеса НЕ сворачивается
                // (I_e·G² добавил бы ~235-565 кг приведённой массы — t20-гейт)
                tNet = crank.tGas + crank.tFric + crank.tPump;
                // R2-6 (план §9 эт.C): STICK обходил жёсткий предел коленвала
                // (Crankshaft wMax = limiterRpm+150 применяется только в
                // StepFree) — burnout на 1-й при v=6-7 м/с давал
                // crank.omega = ω_wheel·G1 = 11784 rpm против отсечки 10650
                // (замер surfaces: телеметрия rpm выше redline). Реальный
                // байк на over-rev: отсечка режет или сцепление буксует.
                // Кламп до того же wMax, что и у свободного коленвала:
                // tNet/tDrive от omega не зависят (tGas/tFric/tPump посчитаны
                // выше; условие STICK и пороги AutoStep — по omegaP/барабану),
                // тяга не меняется.
                double wStickMax = (VmxConfig.Cur.limiterRpm + 150.0) * 2.0 * Math.PI / 60.0;
                crank.omega = Math.Min(omegaP, wStickMax);
                cl.Torque = tNet;
                cl.Slipping = false;
                cl.SlipOmega = 0;   // в жёсткой связи Δω=0 (выше записан лаг одного шага)
                tDrive = tNet * G;
            }
            else
            {
                // SLIP: нейтраль/переключение (e=0) или ползкий съезд/старт/
                // блокировка (ω_p ниже пола). Вязкая характеристика + свободный
                // коленвал (регулятор холостых держит ω_e на холостых)
                double tc = cl.SlipTorque(delta, e);
                tNet = crank.tNet;
                cl.Torque = tc;
                cl.Slipping = true;
                crank.StepFree(dt, tc);
                tDrive = tc * G;
            }

            // реактивный момент на раму (§11.1): встречный момент от двигателя
            // через опоры. Знак: тяга (+tNet) → реакция nos-up (курга)
            eng.ReactionTorque = -tNet * VmxConfig.Cur.engineReactionGain;
            return tDrive;
        }
    }
}