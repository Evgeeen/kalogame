// Координация райдера (этап 4а, ТЗ §10): общий COM рига, применение к
// rb.centerOfMass (путь wShift baseline переведён на RiderMass), каналы
// движения (RiderMovement), баланс (RiderBalance) и связи с подвеской —
// нагрузки на сиденье/подножки/руль (предварительное статическое
// распределение; физика через COM, калибровать этап 11).
//
// Вызывается один раз за фикс-шаг из VmxVehicle.FixedUpdate (после сил
// шин и подвески, до телеметрии). Статический экземпляр — как остальная
// физика этапа 3; сброс — ResetStatics/Place/WalkStep.
using System;
using UnityEngine;

namespace Vmx
{
    public static class RiderDynamics
    {
        // нагрузки (Н) — телеметрия/отладка: сиденье, подножки, руль
        public static double seatLoadN, pegLoadN, barLoadN;

        public static void Reset()
        {
            RiderMass.Reset();
            RiderBalance.Reset();
            seatLoadN = 0; pegLoadN = 0; barLoadN = 0;
        }

        // Шаг: команды → каналы → COM → баланс → нагрузки.
        // b — фасад (b.wShift синхронизируется с физическим каналом fb;
        // b.balance — игровое правило наклона на склоне, остаётся в
        // VmxVehicle, семантика сохранена).
        // grounded — контакт лучей; latVel — боковая скорость шасси (м/с);
        // spd — продольная скорость (м/с, знаковая).
        public static void Step(Rigidbody rb, Bike b, double dt, bool grounded,
            double latVel, double spd)
        {
            VmxPhysicsDto c = VmxConfig.Cur;
            double leanCmd = Sim.CurLean();
            double wCmd = Sim.CurWeight();
            double standCmd = Sim.CurStand() ? 1 : 0;

            // каналы движения (клампы скорости/ускорения + реакция инерции)
            RiderMovement.Step(rb, c, dt, leanCmd, wCmd, standCmd);

            // COM рига: baseline-путь (0, comY, wShift·0.08) + боковой канал
            // + стоя. Пределы смещений — config (riderFBLimit дефолт 0.08 =
            // прежний baseline wShift·0.08)
            rb.centerOfMass = new Vector3(
                (float)(RiderMass.riderLat * c.riderLatLimit),
                (float)(c.comY + RiderMass.stand * c.riderStandRise),
                (float)(RiderMass.riderFB * c.riderFBLimit));

            // фасад: визуал (VmxGame.UpdateBikeMesh), курга (whTorque) и
            // телеметрия видят то же продольное смещение, что и физика
            b.wShift = RiderMass.riderFB;

            // баланс: на земле — компенсатор нормали + активный (насыщение);
            // в краш-таймауте райдер не помогает (как baseline: контуры
            // молчали при crashT>0)
            if (grounded && b.crashT <= 0)
                RiderBalance.StepGround(rb, dt, latVel, spd);

            // нагрузки на точки контакта райдера с байком (предварительное
            // статическое распределение массы райдера: сидя 40/35/25
            // сиденье/подножки/руль; стоя — перенос на подножки).
            // Динамика перераспределения (COM-моменты) — этап 11
            double rw = Math.Max(0, c.riderMass) * 9.8;
            double st = RiderMass.stand;
            seatLoadN = rw * (0.40 - 0.25 * st);
            pegLoadN = rw * (0.35 + 0.35 * st);
            barLoadN = rw * (0.25 - 0.10 * st);
        }
    }
}