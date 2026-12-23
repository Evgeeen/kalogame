// Движение тела райдера (этап 4а, ТЗ §10): смещение массы ограничено по
// скорости и ускорению (config riderMoveRate/riderAccelLimit), а инерция
// перемещаемого тела даёт обратную реакцию на риг: разгоняя массу вбок/
// вперёд, райдер толкает риг в противоположную сторону (сила приложена в
// центре масс — момент от неё не считается, аппроксимация задокументирована
// в RiderDynamics.Step).
//
// Каналы: lat (Q/E, боковое), fb (↑/↓ wShift, продольное), stand (C, подъём).
// Схема канала: целевая скорость v = (cmd − x)·kServo (k=8 1/s — жёсткость
// «руки»), клампы |v| ≤ riderMoveRate и |v̇| ≤ riderAccelLimit; полунеявный
// Эйлер; состояние — RiderMass.riderLat/riderFB/latVel/fbVel.
// Прежний путь wShift (сглаживание первого порядка dt·6, VmxVehicle baseline)
// воспроизводится при riderMoveRate=6; добавлены только клампы и реакция.
using System;
using UnityEngine;

namespace Vmx
{
    public static class RiderMovement
    {
        const double kServo = 8.0;   // жёсткость «руки» к цели, 1/s

        // Шаг каналов. rb — для обратной реакции (сила в ЦМ).
        // latCmd/fbCmd/standCmd — команды −1..1/−1..1/0..1 (Sim.CurLean/
        // CurWeight/CurStand).
        public static void Step(Rigidbody rb, VmxPhysicsDto c, double dt,
            double latCmd, double fbCmd, double standCmd)
        {
            double rate = Math.Max(0.1, c.riderMoveRate);
            double accLim = Math.Max(1.0, c.riderAccelLimit);

            // канал lat (боковое смещение)
            double vOldLat = RiderMass.latVel;
            double vLat = StepVel(RiderMass.latVel, M.Clamp(latCmd, -1, 1) - RiderMass.riderLat, rate, accLim, dt);
            RiderMass.riderLat = M.Clamp(RiderMass.riderLat + vLat * dt, -1.5, 1.5);
            RiderMass.latVel = vLat;

            // канал fb (продольное смещение, wShift-путь)
            double vOldFb = RiderMass.fbVel;
            double vFb = StepVel(RiderMass.fbVel, M.Clamp(fbCmd, -1, 1) - RiderMass.riderFB, rate, accLim, dt);
            RiderMass.riderFB = M.Clamp(RiderMass.riderFB + vFb * dt, -1.5, 1.5);
            RiderMass.fbVel = vFb;

            // stand: медленный канал (райдер встаёт не мгновенно), без реакции
            double vStand = M.Clamp((M.Clamp(standCmd, 0, 1) - RiderMass.stand) * kServo, -rate, rate);
            RiderMass.stand = M.Clamp(RiderMass.stand + vStand * dt, 0, 1);

            // обратная реакция инерции тела: F = −m·a в осях рига (в ЦМ).
            // a = (v_new − v_old)/dt — фактическое ускорение массы этого
            // шага (м/с² в нормализ. каналах → ×предел канала в м/с²)
            double latAcc = M.Clamp((vLat - vOldLat) / Math.Max(dt, 1e-6), -accLim, accLim);
            double fbAcc = M.Clamp((vFb - vOldFb) / Math.Max(dt, 1e-6), -accLim, accLim);
            double mR = Math.Max(0, c.riderMass);
            Vector3 fwdH = Vector3.ProjectOnPlane(rb.transform.forward, Vector3.up);
            if (fwdH.sqrMagnitude > 1e-6f) fwdH.Normalize(); else fwdH = Vector3.forward;
            Vector3 rightH = Vector3.ProjectOnPlane(rb.transform.right, Vector3.up);
            if (rightH.sqrMagnitude > 1e-6f) rightH.Normalize(); else rightH = Vector3.right;
            Vector3 fReb = rightH * (float)(-mR * latAcc * c.riderLatLimit)
                         + fwdH * (float)(-mR * fbAcc * c.riderFBLimit);
            rb.AddForce(fReb);
        }

        // скорость канала к целевой: кламп по скорости и ускорению
        static double StepVel(double v, double err, double rate, double accLim, double dt)
        {
            double vT = M.Clamp(err * kServo, -rate, rate);
            return M.Clamp(v + M.Clamp(vT - v, -accLim * dt, accLim * dt), -rate, rate);
        }
    }
}