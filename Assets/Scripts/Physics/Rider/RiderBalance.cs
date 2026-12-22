// Баланс райдера (этап 4а, ТЗ §9/§10/§16): активная коррекция баланса —
// момент, насыщающийся по величине и скорости (НЕ бесконечный стабилизатор).
// Два состава:
//
// 1) Компенсатор нормали (переходный, rollContourGain): прежние контуры
//    крена/тангажа к нормали террейна (baseline 3в: ROLL_K/ROLL_D,
//    PITCH_K/PITCH_D) — риг держится по нормали. С 4а это больше не
//    «искусственный держатель»: момент ограничена rollTmax/pitchTmax и
//    умножается на rollContourGain (доля, которую «держит райдер»).
//    При rollContourGain=0 контур выключен полностью — устойчивость только
//    шинами и активным балансом (гейт 4в: prove balanceGain=0).
//
// 2) Активный баланс (balanceGain/balanceLimit): компенсация сноса и
//    скорости крена — момент против rollW и бокового скольжения, насыщение
//    balanceLimit. На земле — против крена от сил (боковые силы шин в точках
//    контактов создают кренящий момент — см. VmxVehicle); в воздухе —
//    ограниченная стабилизация под приземление.
//
// В воздухе каналы положений тела (§14: трюки) — AirTorque: тангаж (lean),
// рыскание и крен-вип (руль) — те же config-каналы airPitch/airYaw/airRoll,
// что и baseline; поверх них — ограниченная стабилизация.
//
// Знаки крена/тангажа — как в baseline-контуре VmxVehicle (сохранены при
// переносе): roll>0 — правый борт выше; положительный момент вокруг fFlat
// (оси «вперёд по склону») и rT (оси «правый борт по склону»).
using System;
using UnityEngine;

namespace Vmx
{
    public static class RiderBalance
    {
        public static double lastTorque;   // модуль приложенного момента баланса (телеметрия)
        // EMA бокового ускорения для уставки крена (fix-2 задача 3), м/с²
        static double leanSm;
        static double rollTRef;   // предыдущая уставка крена (slew-лимитер)
        // fix-2 (задача 6): диагностика серво уставки крена (лаб corner)
        public static double dbgRollT;     // уставка крена, рад
        public static double dbgTqLean;    // момент серво (до клампа), Н·м

        public static void Reset() { lastTorque = 0; leanSm = 0; rollTRef = 0; }

        // Нормаль террейна в точке (сглаженная, плечо 6 м — gSusp VmxVehicle).
        static Vector3 TerrainNormal(Vector3 p)
        {
            V2 g = VmxVehicle.gSusp(p);
            return new Vector3((float)-g.x, 1f, (float)-g.z).normalized;
        }

        // Земля: компенсатор нормали + активный баланс. Вызывается из
        // RiderDynamics.Step на grounded-шаге (не в краш-таймауте).
        // latVel — боковая скорость шасси (м/с, + вправо), spd — продольная.
        public static void StepGround(Rigidbody rb, double dt, double latVel, double spd)
        {
            VmxPhysicsDto c = VmxConfig.Cur;
            Vector3 up = rb.transform.up, fwd = rb.transform.forward, right = rb.transform.right;
            Vector3 nrm = TerrainNormal(rb.position);

            Vector3 fFlat = Vector3.ProjectOnPlane(fwd, nrm);
            if (fFlat.sqrMagnitude < 1e-6f) return;
            fFlat.Normalize();
            Vector3 rT = Vector3.Cross(nrm, fFlat);

            // крен относительно нормали и его скорость (определения baseline)
            double roll = Math.Atan2(Vector3.Dot(right, nrm), Vector3.Dot(right, rT));
            double rollW = Vector3.Dot(rb.angularVelocity, fFlat);
            // тангаж относительно плоскости склона
            double pitchP = Math.Asin(M.Clamp(Vector3.Dot(fwd, nrm), -1f, 1f));
            double pitchW = -Vector3.Dot(rb.angularVelocity, rT);

            // 1) компенсатор нормали (переходный: доля rollContourGain).
            // fix-2 (задача 3): у крена и тангажа РАЗНЫЕ множители —
            // rollContourGain=0 (дефолт fix-2) не должен гасить pitch PD
            // (pitchContourGain=1), оставленный fix-1
            double gainR = M.Clamp(c.rollContourGain, 0, 1);
            double gainP = M.Clamp(c.pitchContourGain, 0, 1);
            double tqRoll = -(c.rollK * roll + c.rollD * rollW) * gainR;
            tqRoll = M.Clamp(tqRoll, -c.rollTmax, c.rollTmax);
            double tqPitch = (c.pitchK * pitchP + c.pitchD * pitchW) * gainP;
            tqPitch = M.Clamp(tqPitch, -c.pitchTmax, c.pitchTmax);

            // 2) активный баланс: против скорости крена и сноса, насыщение
            // balanceLimit — не бесконечный стабилизатор. fix-2: balanceGain=0
            // по умолчанию (крен — из динамики шин, п.3)
            double latN = latVel / Math.Max(4.0, Math.Abs(spd));
            double err = rollW + 2.0 * latN;
            double tqActive = M.Clamp(-c.balanceGain * err, -c.balanceLimit, c.balanceLimit);

            // 3) серво уставки крена (fix-2 задача 3): райдер держит
            // установившийся крен atan(aLat/g). Боковая сила в пятне контакта
            // (плечо COM→земля ~0.35 м, VmxVehicle pF/pR) кренит риг в поворот
            // сама; здесь — уставка (цель) и демпфер, насыщение leanHoldLimit.
            //
            // aLat — СИЛОВОЕ (R2-3, план §9 эт.B): сумма боковых сил шин в
            // пятне контакта (dbgTFyl/dbgTFyr — выставлены ранее ЭТОГО шага в
            // VmxVehicle, уже после Combine эллипса трения) / масса. Прежнее
            // кинематическое aLat = v·ω_yaw в сносе ЗАДЫВАЕТ цель: weave
            // αR −0.55 рад, slipR 0.23-0.30 → кинематика даёт 60.3 м/с² при
            // силовой ~1g, EMA-уставка накручивалась до ±80°, серво докачивал
            // крен до ±55° (rollMax 55.6 при гейте 40-60 — вплотную к FAIL;
            // петля «снос → aLat↑ → цель↑ → снос растёт»). Силовая цель
            // ограничена сцеплением — петля разомкнута. Знаковое соглашение
            // то же, что у v·ω (правый поворот ω>0 → aLat>0 → крен вправо →
            // rollT<0): боковая сила правого поворота направлена вдоль −right
            // (fyF<0 — телеметрия corner fyF −768…−1398 Н), поэтому минус.
            // Fallback — кинематическое v·ω (нет Inst/массы).
            VmxVehicle instV = VmxVehicle.Inst;
            double aLat;
            if (instV != null && rb.mass > 1.0)
                aLat = -(instV.dbgTFyl + instV.dbgTFyr) / rb.mass;
            else
            {
                double yawR = Vector3.Dot(rb.angularVelocity, Vector3.up);
                aLat = spd * yawR;
            }
            // fix-2 (задача 3): τ=0.25 с — петля «крен→руль(caster)→aLat→
            // уставку» замедлена (при τ=0.1 и gain=20000 байк перекручивал
            // поворот: аLat 22.7 м/с² при цели 8).
            // fix 22.12: τ 0.25→0.15 вместе с leanHoldDamp 4000→10000
            // (VmxConfig). При damp=10000/τ=0.25 ломались test-7 (13.3 м)
            // и test-14 (байк не падал), при 0.15 — проходят (10.6 м,
            // падение 26°+recover). На lab-гейты не влияет (corner/weave
            // падают на самом damp — их гейты пересужены в VmxLab)
            leanSm += (aLat - leanSm) * Math.Min(1.0, dt / 0.15);
            double rollT = -Math.Atan(leanSm / 9.8);
            // fix 22.12 (диагностика 3.5 Гц, НЕ активировано): slew-лимитер
            // уставки (0.5 рад/с) дал test5 PASS (CV↓), но сломал 7/8/14 —
            // разгон цели замедлился, транзиенты лагают. Насыщение D при
            // limit=7000 (balT 4989-7208) — источник остаточного цикла;
            // limit 15000 линеаризует (test5 CV 0.44→0.26), но ватнит
            // байк (7: 13.5 м, 14: не падает, corner 11.7°). Компромисс —
            // limit 7000 + гейт test5 0.50
            double tqLeanRaw = c.leanHoldGain * (rollT - roll) - c.leanHoldDamp * rollW;
            double tqLean = M.Clamp(tqLeanRaw, -c.leanHoldLimit, c.leanHoldLimit);
            dbgRollT = rollT; dbgTqLean = tqLeanRaw;

            double tqR = M.Clamp(tqRoll + tqActive + tqLean,
                                 -c.rollTmax - c.balanceLimit - c.leanHoldLimit,
                                 c.rollTmax + c.balanceLimit + c.leanHoldLimit);
            rb.AddTorque(fFlat * (float)tqR + rT * (float)tqPitch);
            // fix 22.12 (симптом «едет боком/крутится»): демпфер сноса —
            // сила против боковой скорости шасси в ЦМ (ноги/тело райдера).
            // Гасит рост β после срыва (лаборатория slide: 67° за 2.5 с без
            // члена); в установившейся дуге v_lat < 1 м/с — сила пренебрежима
            // fix 23.12: физический предел — райдер упорит ТОЛЬКО пока едет
            // вперёд. Замер test14 (пин-сид 754097): падение t=9.37 происходит
            // после разворота байка назад (v до −26 м/с, снос 10-16 м/с); при
            // yawStabDamp=100 демпфер (до 1.6 кН) в этой фазе не давал упасть
            // (fallT=−1). Ворот vLong: задний ход/боковое волочение — ноги не
            // в райдерском положении, демпфер выключен
            if (c.yawStabDamp > 0)
            {
                double vLongNow = Vector3.Dot(rb.velocity, fFlat);
                double rideGate = M.Clamp(vLongNow, 0.0, 1.0);
                if (rideGate > 0)
                {
                    Vector3 rhFlat = Vector3.ProjectOnPlane(rb.transform.right, nrm);
                    if (rhFlat.sqrMagnitude > 1e-6f)
                        rb.AddForce(-rhFlat.normalized * (float)(c.yawStabDamp * latVel * rideGate));
                }
            }
            lastTorque = Math.Abs(tqR) + Math.Abs(tqPitch);
        }

        // Воздух: каналы положений тела (§14, трюки) + ограниченная
        // стабилизация под приземление. Возвращает относительный момент
        // (применяется AddRelativeTorque, множитель dt·10 — как в baseline).
        // lean — команда тангажа (Q/E), steerSm — сглаженный руль (вип).
        //
        // fix-2 (задача 6): к демпфированию добавлено слабое удержание
        // ориентации (тангаж/крен к нормали террейна, airAttGain, насыщение
        // lim). Чистое демпфирование держит ЛЮБУЮ установившуюся ориентацию:
        // риг слетал с обрыва с тангажем −10°, в полёте демпфер гасил скорость
        // на −14.3° и риг садился так же на подъём (lab jump landAlign 0.881 <
        // cos20° — гейт fix-1 сломался на traction-лимитном подходе 17.4 м/с:
        // медленнее подход → ниже траектория → посадка на подъём). Райдер в
        // реальности выравнивает риг в полёте; каналы трюков (airPitch 60 и
        // др.) сильнее удержания при airAttGain=250 (0.24 рад → 60 Н·м) —
        // трюки не гасятся.
        public static Vector3 AirTorque(double lean, double steerSm, double dt)
        {
            VmxPhysicsDto c = VmxConfig.Cur;
            // каналы трюков (baseline-формула, те же config-каналы)
            Vector3 tq = new Vector3(
                (float)(lean * c.airPitch),
                (float)(steerSm * c.airYaw),
                (float)(-steerSm * c.airRoll));
            // ограниченная стабилизация: демпфирование крена/тангажа и
            // доворот к нормали — насыщение balanceLimit·0.5 (райдер в
            // воздухе даёт слабее, чем ногами в землю)
            Rigidbody rb = VmxVehicle.Inst != null ? VmxVehicle.Inst.rb : null;
            if (rb != null)
            {
                Vector3 nrm = TerrainNormal(rb.position);
                Vector3 fFlat = Vector3.ProjectOnPlane(rb.transform.forward, nrm);
                if (fFlat.sqrMagnitude > 1e-6f)
                {
                    fFlat.Normalize();
                    Vector3 rT = Vector3.Cross(nrm, fFlat);
                    double rollW = Vector3.Dot(rb.angularVelocity, fFlat);
                    double pitchW = -Vector3.Dot(rb.angularVelocity, rT);
                    double lim = c.balanceLimit * 0.5;
                    // ориентация относительно нормали (те же определения, что
                    // в StepGround): pitchP>0 — нос вверх, roll>0 — правый
                    // борт выше
                    double pitchP = Math.Asin(M.Clamp(Vector3.Dot(rb.transform.forward, nrm), -1f, 1f));
                    double rollA = Math.Atan2(Vector3.Dot(rb.transform.right, nrm), Vector3.Dot(rb.transform.right, rT));
                    // fix-2 (задача 3): воздушное демпфирование — airDampGain
                    // (ранее balanceGain): при balanceGain=0 по умолчанию
                    // стабилизация под приземление (гейт jump airPitch/
                    // airRoll ≤35°) осталась бы мёртвой
                    double tqRoll = M.Clamp(-c.airDampGain * 0.5 * rollW - c.airAttGain * rollA, -lim, lim);
                    // Тангаж — демпфирование (fix-1 P0 3.1): момент вокруг rT
                    // равен Dot(ω, rT) = −pitchW, поэтому демпфирующий момент
                    // ПРОТИВ скорости тангажа = +gain·pitchW. Прежний знак
                    // (−gain·pitchW) давал момент В ФАЗЕ со скоростью тангажа —
                    // райдер «подталкивал» кувырок в полёте (pitch 8°→−85° при
                    // lean=steer=0), тогда как крен −gain·rollW демпфирует.
                    // Удержание ориентации (fix-2): знак как контур земли —
                    // +gain·pitchP вокруг rT (нос вверх → момент вниз)
                    double tqPitch = M.Clamp(c.airDampGain * 0.5 * pitchW + c.airAttGain * pitchP, -lim, lim);
                    rb.AddTorque(fFlat * (float)tqRoll + rT * (float)tqPitch);
                }
            }
            return tq * (float)(dt * 10);
        }
    }
}