// Уравнение рулевого механизма (этап 4а, ТЗ §9/§16):
//   I_steering·δ̈ = M_rider + M_tire + M_gyro + M_damp − M_friction
// Члены:
//   M_rider — момент райдера на руле. Модель: позиционный сервопривод рук
//     (райдер держит руль под целевым углом δTarget = команда стика·
//     tireSteerMax; вход §17 «Руль | Угол рулевого механизма»):
//     M = kPos·(δTarget−δ) − kVel·δ̇, мягкое насыщение limit·tanh(M/limit),
//     где limit(v) = steerAssistLimit/(1+steerAssistSpeedK·|v|) — assist-
//     кривая: на скорости руки давят слабее (рыскание гасится шинами, а не
//     силой в руках). Ограничение по скорости — НЕ бесконечный серво:
//     при большом возмущении (снос, яма) момент насыщается.
//   M_tire — реакция боковой силы передней шины через плечо trail/offset
//     (SteeringGeometry.TireMoment). Берётся УЖЕ посчитанная fyF передней
//     шины 3б (TireModel.Lateral + релаксация + эллипс) — чище, чем
//     пересчитывать кривую в отдельной точке приложения: та же сила, то же
//     пятно контакта, момент — её проекция на рулевую ось (вывод в
//     SteeringGeometry). Знак: caster — момент центрирует руль.
//   M_gyro — гироскопический момент от вращения колёс при рыскании/крене
//     рига (ТЗ §16), отдельно — ApplyGyro (к раме), здесь не участвует.
//   M_damp — вязкое демпфирование рулевого узла (подшипники/демпфер).
//   M_friction — кулоновское трение: при |δ̇| малом удерживает руль
//     (статическое, в пределах остальных моментов), при движении —
//     постоянное opposing.
//
// Интеграция — полунеявный Эйлер на фикс-шаге (dt=0.01); жёсткий упор
// |δ| ≤ tireSteerMax (механический лимит рулевого узла).
// Знаки: δ>0 = правый поворот (совпадает с командой стика и с курсовым
// моментом baseline; см. комментарии VmxVehicle о направлении руля).
using System;
using UnityEngine;

namespace Vmx
{
    public static class SteeringDynamics
    {
        // Шаг рулевого механизма. steerCmd — команда стика (−1..1, сглаженный
        // ввод VmxVehicle); speed — продольная скорость (м/с, знаковая);
        // fyFront — боковая сила передней шины этого шага (Н, знаковая, как
        // в TireSlip/VmxVehicle; 0 — в воздухе/без контакта); grounded —
        // контакт передней оси; brakeOn — торможение этой оси (R2-2:
        // компенсация тормозного caster, ниже); dt — фикс-шаг.
        public static void Step(double steerCmd, double speed, double fyFront, bool grounded, bool brakeOn, double dt)
        {
            VmxPhysicsDto c = VmxConfig.Cur;
            SteeringGeometry g = SteeringGeometry.FromConfig();
            double dMax = M.Clamp(c.tireSteerMax, 0.01, 1.0);
            double delta = SteeringSystem.delta;
            double dDot = SteeringSystem.deltaDot;

            // цель: команда стика → угол рулевого механизма (§17)
            double dTarget = M.Clamp(steerCmd, -1, 1) * dMax;
            SteeringSystem.steerCmd = M.Clamp(steerCmd, -1, 1);

            // момент райдера: позиционный сервопривод рук с мягким насыщением
            // по скорости (assist-кривая — не бесконечный сервопривод)
            double lim = Math.Max(1.0, c.steerAssistLimit / (1 + c.steerAssistSpeedK * Math.Abs(speed)));
            double mRaw = c.steerAssistGain * (dTarget - delta) - c.steerAssistVel * dDot;
            double mRider = lim * Math.Tanh(mRaw / lim);

            // реакция передней шины через плечо рулевого узла (caster)
            double mTire = grounded ? g.TireMoment(fyFront, delta) : 0;

            // R2-2 (план §9 эт.B): компенсация тормозного caster руками. Под
            // торможением развесовка гонит нагрузку на перед (loadF до клампа
            // 0.85), fyF и caster-момент 0.115·fyF растут — при ошибке серво
            // 0.11-0.22 рад caster (≈ −160 Н·м при fyF −1398 Н, замер corner
            // combined t=9.92-10.32) сильнее рук (900·ошибка ≈ 100-190 Н·м):
            // δ переворачивается ПРОТИВ поворота (+0.038 → −0.066 → +0.003),
            // αF до −1.36 рад, байк уходит в снос (петля до срыва). Физика:
            // райдер под торможением напрягает руки, загруженный перед руль не
            // переворачивает. Противомомент comp·mTire — доля caster-момента,
            // которую держат руки; суммарное возмущение рулевой оси
            // (1−comp)·mTire. Без торможения (brakeOn=false) компенсации нет —
            // caster работает как на калибровке (центровка и предельный цикл 4а).
            double mComp = brakeOn ? -c.steerCasterComp * mTire : 0.0;

            // демпфер и кулоновское трение
            double mDamp = -c.steerDamping * dDot;
            double mOther = mRider + mTire + mComp + mDamp;
            double mFric;
            const double vEps = 1e-3;
            if (Math.Abs(dDot) < vEps)
                // статическое трение: гасит малые моменты, не превышая их
                mFric = -M.Clamp(mOther, -c.steerFriction, c.steerFriction);
            else
                mFric = -Math.Sign(dDot) * c.steerFriction;

            // полунеявный Эйлер
            dDot += (mRider + mTire + mComp + mDamp + mFric) / Math.Max(0.01, c.steerInertia) * dt;
            delta += dDot * dt;

            // механический упор рулевого узла
            if (delta > dMax) { delta = dMax; if (dDot > 0) dDot = 0; }
            else if (delta < -dMax) { delta = -dMax; if (dDot < 0) dDot = 0; }

            // NaN-страховка (как в SuspensionSystem/WheelDynamics)
            if (double.IsNaN(delta) || double.IsNaN(dDot) || double.IsInfinity(delta) || double.IsInfinity(dDot))
            {
                delta = M.Clamp(dTarget, -dMax, dMax);
                dDot = 0;
            }

            SteeringSystem.delta = delta;
            SteeringSystem.deltaDot = dDot;
            SteeringSystem.lastRiderTorque = mRider;
            SteeringSystem.lastTireTorque = mTire;
        }

        // Гироскопические реактивные моменты колёс на раму (ТЗ §16):
        // H = I_F·ω_F·â_F + I_R·ω_R·â_R (â — ось вращения колеса: ось
        // правого борта, повёрнутая на δ для переднего); момент на раму
        // −(Ω×H)·gyroGain (Ω — угловая скорость рига). Рыскание рига даёт
        // крено-тангажную связку, крен — рыскание: при рыскании/крене
        // колёса «тянут» раму. Config gyroOn=0 — моменты не прикладываются
        // (гейт: lab не ломается, влияние измеримо — телеметрия gyroTorque).
        public static void ApplyGyro(Rigidbody rb)
        {
            VmxPhysicsDto c = VmxConfig.Cur;
            if (c.gyroOn == 0) { SteeringSystem.lastGyroTorque = 0; return; }
            WheelState wf = VmxVehicle.whF, wr = VmxVehicle.whR;
            double d = SteeringSystem.delta;
            // ось переднего колеса: правый борт рига, повёрнутый на δ вокруг up
            Vector3 axF = rb.transform.right * (float)Math.Cos(d) - rb.transform.forward * (float)Math.Sin(d);
            Vector3 H = axF * (float)(c.inertiaF * wf.w) + rb.transform.right * (float)(c.inertiaR * wr.w);
            Vector3 om = rb.angularVelocity;
            Vector3 tq = -Vector3.Cross(om, H) * (float)c.gyroGain;
            rb.AddTorque(tq);
            SteeringSystem.lastGyroTorque = tq.magnitude;
        }
    }
}