// КПП (этап 4б, ТЗ §11.2, каталог Engine/): нейтраль, передачи
// (gearRatios — собственные передачи коробки; суммарное отношение
// G = primaryRatio·gear·finalRatio). Дефолты точно воспроизводят baseline
// gears {24, 18.5, 14.6, 11.8, 10.6, 9.8}: 2.0·{4.0, 3.083, 2.433, 1.967,
// 1.767, 1.633}·3.0 (расхождение ≤0.02%).
//
// Переключение вверх/вниз с задержкой shiftTime и кратковременным
// прерыванием момента: на время ShiftT>0 сцепление выключено (Transmission
// ставит e=0) — тяга прерывается на shiftTime (колонка shiftCut телеметрии;
// сценарий lab=shift измеряет длительность). Дефолт shiftTime=0.05 с —
// компромисс: «кратковременность» quickshifter'а (30-50 мс) и гейты
// t20/vCut ±1.0 от baseline 4а, где переключения были мгновенными
// (прерывание 0.15 с стоило бы ~0.5-1.0 м/с на каждом переключении при
// coastDrag 1.3). Конфиг поднимает — поведение честнее, гейты уже.
//
// АВТОМАТИКА: вверх на 9200, вниз на 4200 об/мин — те же пороги, что
// baseline VmxVehicle; обороты для порогов — БАРАБАНА (ω_wheel·G), не
// коленвала (Transmission: в SLIP коленвал свободен — от него флаттер).
// Бот и auto-режим работают как прежде: у бота канала передач нет,
// Sim.bk не тронут. Ручные команды Gear Up/Down —
// Sim.pk.gearUp/gearDown (предложение и документация: Shift — вверх,
// LeftControl — вниз, VmxGame.ReadInput; фронт GetKeyDown, команда
// ПОТРЕБЛЯЕТСЯ Transmission — нажатие = ровно одно переключение при
// физике 100 Гц и кадрах 60 fps). Автопереключения остаются включены —
// ручное переключение их не отключает (упрощение этапа 4б).
using System;

namespace Vmx
{
    public class GearboxModel
    {
        // пороги автоматики (baseline VmxVehicle.FixedUpdate: «вверх на
        // 9200, вниз на 4200»)
        public const double AUTO_UP_RPM = 9200;
        public const double AUTO_DOWN_RPM = 4200;

        public int Gear;       // текущая передача (1-based)
        public double ShiftT;  // остаток времени переключения, с (>0 — переключение)
        public double ShiftCut;// полная длительность текущего прерывания, с
        public double LockT;   // остаток блокировки автоматики после переключения, с
                               // (fix-1 P0 3.4 — см. AutoStep)

        public void Reset() { Gear = 1; ShiftT = 0; ShiftCut = 0; LockT = 0; }

        public bool Shifting { get { return ShiftT > 0; } }

        // суммарное отношение G для передачи gear (1-based, кламп)
        public double Ratio(int gear)
        {
            VmxPhysicsDto c = VmxConfig.Cur;
            double[] gr = c.gearRatios;
            int g = M.ClampI(gear, 1, gr.Length);
            return c.primaryRatio * gr[g - 1] * c.finalRatio;
        }

        // суммарное отношение текущей передачи
        public double CurrentRatio { get { return Ratio(Gear); } }

        public void StepTimer(double dt)
        {
            if (ShiftT > 0)
            {
                ShiftT -= dt;
                // fix-1 P0 3.4: float-остаток — Time.fixedDeltaTime=0.01f
                // (=0.00999999977… < 0.01), shiftTime−5·dt ≈ 1.1e-9 > 0 и
                // Shifting держалось лишний шаг (лаб-гейт shiftCut мерил
                // 0.060 вместо 0.050; смежные переключения склеивались в
                // окно 0.120). Остаток < 1 мкс — переключение завершено.
                if (ShiftT < 1e-6) ShiftT = 0;
            }
            if (LockT > 0) LockT = Math.Max(0, LockT - dt);
        }

        // Ручная команда (вызывается и потребляется Transmission):
        // переключение с задержкой shiftTime и прерыванием момента
        public void Command(bool up, bool down)
        {
            if (ShiftT > 0) return;
            VmxPhysicsDto c = VmxConfig.Cur;
            if (up && Gear < c.gearRatios.Length) BeginShift(c.shiftTime);
            else if (down && Gear > 1) BeginShift(c.shiftTime);
            else return;
            if (up) Gear++; else Gear--;
        }

        // Автоматика (пороги baseline; только на земле — вызывающий проверил).
        // fix-1 P0 3.4: блокировка shiftLockout после КАЖДОГО переключения
        // (в т.ч. ручного — BeginShift ставит LockT). Без неё: после upshift
        // колесо буксует и обороты БАРАБАНА завышены, момент прерван —
        // автоматика тут же сбрасывает передачу на просевших оборотах, и
        // цикл идёт 1↔6 (12 переключений / 10 разворотов за 0.8 с на старте;
        // за 0.05 с ShiftT до истечения её не заблокировать). Ручной канал
        // Command — намеренный, блокировкой не подавляется.
        public void AutoStep(double rpm)
        {
            if (ShiftT > 0 || LockT > 0) return;
            if (rpm > AUTO_UP_RPM && Gear < VmxConfig.Cur.gearRatios.Length) { BeginShift(VmxConfig.Cur.shiftTime); Gear++; }
            else if (rpm < AUTO_DOWN_RPM && Gear > 1) { BeginShift(VmxConfig.Cur.shiftTime); Gear--; }
        }

        void BeginShift(double t) { ShiftCut = t; ShiftT = t; LockT = t + VmxConfig.Cur.shiftLockout; }
    }
}