// EngineModel — фасад двигателя для VmxVehicle (этап 4б, ТЗ §11/§12,
// каталог Engine/): держит состояние коленвала (Crankshaft), сцепления
// (ClutchModel) и КПП (GearboxModel); координация момента — Transmission.
//
// Публичные Rpm/Throttle/Limiter/Gear — тот же фасад, что читали
// VmxAudio.UpdateEngine (через VmxGame) и HUD, семантика сохранена:
//   Rpm      — обороты коленвала (в STICK = ω_wheel·G — кинематика baseline;
//              на старте/блокировке — холостые с проскальзыванием сцепления);
//   Throttle — сглаженный дроссель (first-order lag VmxVehicle, остаток
//              baseline — ставится вызывающим до Step);
//   Limiter  — отсечка (rpm ≥ limiterRpm−60, срез ×0.2);
//   Gear     — текущая передача (1-based).
//
// Телеметрия (этап 4б, колонки В КОНЦЕ CSV): CrankTorque — момент на
// сцеплении T_c (Н·м); ClutchSlip — Δω (рад/с); ShiftCutT — остаток
// прерывания момента при переключении (с); EngineBrakeTorque — насосные +
// фрикционные потери (Н·м, <0). ReactionTorque — реактивный момент на раму
// (§11.1, Н·м) — прикладывается VmxVehicle вокруг поперечной оси.
//
// Один экземпляр на байк (статика VmxVehicle.engine); сброс — ResetStatics
// (вход в Play), Place (телепорт), WalkStep (пешком) — там же, где колёса.
using System;

namespace Vmx
{
    public class EngineModel
    {
        public readonly Crankshaft crank = new Crankshaft();
        public readonly ClutchModel clutch = new ClutchModel();
        public readonly GearboxModel gb = new GearboxModel();

        // реактивный момент на раму (§11.1): −tNet·engineReactionGain, Н·м.
        // Обновляется Transmission.Step; прикладывается VmxVehicle (на земле)
        public double ReactionTorque;

        // ---- фасад (читают VmxGame: звук/HUD/оверлей) ----
        public double Rpm { get { return crank.Rpm; } }
        public int Gear { get { return gb.Gear; } }
        public bool Limiter { get { return crank.Limiter; } }
        public double Throttle;   // ставит VmxVehicle (сглаженный дроссель)

        // ---- телеметрия/лаборатория ----
        public double CrankTorque { get { return clutch.Torque; } }          // T_c, Н·м
        public double ClutchSlip { get { return clutch.SlipOmega; } }        // Δω, рад/с
        public double ShiftCutT { get { return gb.ShiftT; } }                // остаток прерывания, с
        public double EngineBrakeTorque { get { return crank.EngineBrakeTorque; } } // насос+трение, Н·м

        // Шаг за физический тик: coordination (Transmission) + фасад.
        // Возвращает момент тяги на заднем колесо (Н·м, + вперёд).
        // rearOmega — ω заднего колеса (рад/с, состояние WheelState до шага
        // колеса — как baseline привязывал rpm к скорости шасси);
        // grounded — контакт (автоматика КПП и пол жёсткой связи).
        public double Step(double dt, double throttle, double health, bool neutral,
            double rearOmega, bool grounded)
        {
            Throttle = throttle;
            return Transmission.Step(this, dt, throttle, health, neutral, rearOmega, grounded);
        }

        public void Reset()
        {
            crank.Reset();
            clutch.Reset();
            gb.Reset();
            Throttle = 0;
            ReactionTorque = 0;
        }
    }
}