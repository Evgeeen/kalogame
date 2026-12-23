// Координация подвески (этап 3в, ТЗ §7/§8): для каждого колеса — контакт
// (существующие raycast-лучи VmxVehicle: источник геометрии хода, глубина
// проникновения луча в грунт = ход сжатия отсчёта), динамика хода, нагрузка
// шины F_z и приложение силы к раме в существующих якорях aF/aR (§7
// «в корректных точках»).
// Двухмассовая модель (упрощённая, предварительная — калибровать этап 11):
//   m_u·s̈ = F_ground − F_spring − F_damper − F_bumpstop
// Пока колесо на грунте, связь «колесо на грунте» выполняется геометрией
// луча (s = s_geo), F_ground — реакция связи:
//   F_ground = m_u·a_wheel + F_spring + F_damper + F_bumpstop,
// где a_wheel — вертикальное ускорение колеса, следующего рельефу
// (конечная разность HAt вдоль пути, сглаженная) — предварительная оценка.
// Нагрузка шины F_z = F_ground ≥ 0 (шина не тянет: при отрицательной —
// колесо теряет контакт, пол). F_z — источник loadF/loadR и пределов
// моделей шин 3б: нагрузка emergence из динамики подвески, а не назначение.
// В воздухе F_ground=0, ход интегрируется свободно (отбой без грунта):
// s̈ = −(F_spring + c_reb·ṡ)·(1/m_u + 1/m_chassis); на раму сила не
// действует (как в baseline: !ct — нет силы), F_z=0.
// Реакция цепи (chain pull / anti-squat): вертикальная сила на заднем
// якоре F = ChainPull·T_net/r_wheel, T_net = момент тяги − момент тормоза
// на заднем колесе (значение предыдущего шага — в цикле вычисляется после
// подвески; лаг 10 мс). Предварительная модель, калибровать на этапе 11.
using System;
using UnityEngine;

namespace Vmx
{
    public static class SuspensionSystem
    {
        public static readonly FrontFork front = new FrontFork();
        public static readonly RearSwingarm rear = new RearSwingarm();

        // diag 23.12 (хаотичные подскоки): разложение силы подвески на
        // компоненты — телеметрия. Замер replay ride3: на касании t=10.96
        // total=66.7 кН при COM vy=−2.1 — источник не ясен из sum-сил.
        public static double dbgFsF, dbgFdF, dbgFbF, dbgLandF, dbgChainF;
        public static double dbgFsR, dbgFdR, dbgFbR, dbgLandR, dbgChainR;

        // Момент на заднем колесе (тяга − тормоз), Н·м — ставится VmxVehicle
        public static double chainTNet;

        // Задача 3 (24.12): отложенная реакция цепи зада. Задняя подвеска
        // в Step считает всё КРОМЕ chainF (момент этого шага ещё не
        // посчитан — цикл: подвеска→fz→tCapBrake→tBrake→chain), VmxVehicle
        // после chainTNet = tDriveR + tBrakeR вызывает FinishRear — и
        // реакция приходит в ТОМ ЖЕ шаге (прежний лаг 10 мс: chainTNet
        // шага N читался подвеской на шаге N+1)
        static bool rearPend;
        static Rigidbody rearRb;
        static Vector3 rearAnchor, rearN;
        static double rearTotal, rearFz, rearFloor;

        public static void Reset()
        {
            front.Reset();
            rear.Reset();
            chainTNet = 0;
            rearPend = false;
        }

        // Шаг подвески одного колеса. Возвращает нормальную скорость удара vn
        // (фасад тряски камеры b.suspV — семантика прежнего ApplySusp).
        // contact — контакт в этом шаге (луч в зоне покоя+запаса); dist —
        // расстояние якорь→гладкая поверхность вдоль нормали (SuspDist);
        // lrest — длина покоя луча (LREST_F/LREST_R); landDampT — таймер
        // дополнительного отбоя после приземления (0 — выключен).
        public static double Step(bool frontWheel, Rigidbody rb, double chassisMass,
            Vector3 anchor, Vector3 hitPoint, double dist, bool contact,
            double lrest, double dt, double landDampT)
        {
            if (!frontWheel) rearPend = false;   // задача 3: свежий шаг — нет старого pend
            SuspensionParameters p = SuspensionParameters.FromConfig(frontWheel);
            RearLinkage link = frontWheel ? default(RearLinkage) : RearLinkage.FromConfig();
            // Направление силы — из сглаженной нормали gSusp (та же, что в
            // SuspDist/страховках VmxVehicle), не hit.normal
            V2 g = VmxVehicle.gSusp(hitPoint);
            Vector3 n = new Vector3((float)-g.x, 1f, (float)-g.z).normalized;
            Vector3 vp = rb.GetPointVelocity(hitPoint);
            double vn = Vector3.Dot(vp, n);

            // Чтение состояния (единый путь для перед/зад)
            FrontFork f = front; RearSwingarm r = rear;
            double s = frontWheel ? f.s : r.s;
            double sDot = frontWheel ? f.sDot : r.sDot;
            double sPrevGeo = frontWheel ? f.sPrevGeo : r.sPrevGeo;
            bool hasPrevGeo = frontWheel ? f.hasPrevGeo : r.hasPrevGeo;
            double hPrev = frontWheel ? f.hPrev : r.hPrev;
            double vPrev = frontWheel ? f.vPrev : r.vPrev;
            double aSm = frontWheel ? f.aSm : r.aSm;
            bool hasHist = frontWheel ? f.hasHist : r.hasHist;
            bool lastBump = frontWheel ? f.bump : r.bump;
            int bumpHits = frontWheel ? f.bumpHits : r.bumpHits;

            double fz = 0, frameForce = 0, dampVel = 0;
            bool bumpOn = false;

            if (!contact)
            {
                // В воздухе: связи с грунтом нет — свободный отбой под силой
                // пружины (гравитация сокращается: риг и колесо падают вместе).
                // Силы на раму нет (baseline: !ct — нули), F_z=0
                double fs = frontWheel ? f.SpringForce(s, p) : r.SpringForce(s, p, link);
                double mr = frontWheel ? 1.0 : link.MotionRatioAt(s);
                double fd = (sDot > 0 ? p.CompDamp : p.RebDamp) * sDot * mr * mr;
                double sDD = -(fs + fd) * (1 / Math.Max(1, p.UnsprungMass) + 1 / Math.Max(1, chassisMass));
                sDot = M.Clamp(sDot + sDD * dt, -30, 30);
                s += sDot * dt;
                if (s <= 0) { s = 0; if (sDot < 0) sDot = 0; }        // отбойный упор
                if (s > p.Travel) { s = p.Travel; if (sDot > 0) sDot = 0; }
                dampVel = sDot;
                sPrevGeo = s; hasPrevGeo = false;
                hasHist = false; aSm = 0;
            }
            else
            {
                // Геометрия хода — от луча (источник геометрии хода, ТЗ §7)
                double sGeo = M.Clamp(lrest - dist, 0, p.Travel);
                // ṡ — производная геометрического хода, лёгкое сглаживание
                // (τ=20 мс): скорость демпфера (телеметрия damperVelF/R)
                double sDotGeo = hasPrevGeo ? (sGeo - sPrevGeo) / Math.Max(dt, 1e-4) : 0;
                sDotGeo = M.Clamp(sDotGeo, -30, 30);
                sDot += (sDotGeo - sDot) * Math.Min(1, dt / 0.02);
                s = sGeo;
                sPrevGeo = sGeo; hasPrevGeo = true;
                dampVel = sDot;

                // a_wheel — вертикальное ускорение колеса, следующего рельефу:
                // конечная разность HAt вдоль пути, сглаженная (τ=30 мс).
                // Предварительная оценка для инерционного члена F_z
                double h = World.HAt(hitPoint.x, hitPoint.z);
                double vW = hasHist ? (h - hPrev) / Math.Max(dt, 1e-4) : 0;
                double aW = hasHist ? (vW - vPrev) / Math.Max(dt, 1e-4) : 0;
                aW = M.Clamp(aW, -80, 80);
                aSm += (aW - aSm) * Math.Min(1, dt / 0.03);
                hPrev = h; vPrev = vW; hasHist = true;

                // Силы подвески на ходе s (законы — FrontFork/RearSwingarm)
                double fs = frontWheel ? f.SpringForce(s, p) : r.SpringForce(s, p, link);
                double mr = frontWheel ? 1.0 : link.MotionRatioAt(s);
                // Демпфер на амортизаторе: ṡ_sh = MR·ṡ, на колесо — ×MR
                // (виртуальная работа); при MR=1 — просто c·ṡ
                double fd = (sDot > 0 ? p.CompDamp : p.RebDamp) * sDot * mr * mr;
                // Отбойник: квадратичный рост в последних 20% хода (baseline C3)
                double xb = p.Travel > 1e-9 ? M.Clamp((s - 0.8 * p.Travel) / (0.2 * p.Travel), 0, 1) : 0;
                double fb = p.BumpstopRate * xb * xb;
                bumpOn = xb > 0;
                // Приземление (fix-1 P0 3.2): первые 0.25 с после касания —
                // полноценный демпфер на ходу: F = −k·vn, k=6000·taper
                // (линейно спадает с landDampT). Знак: на сжатии (vn<0 —
                // точка контакта рига движется вниз по нормали) сила вверх,
                // на отбое (vn>0) — вниз: гасит и удар, и отскок пружиной.
                // Прежняя формула act'ила только при vn>0 и брала +k·vn
                // (вверх НА отбое — добавляла энергию): повторный полёт
                // ~1.7 м (телеметрия 4в).
                // Гейт s > 0.02 (телеметрия lab jump): ct ловится по GMARG за
                // ~0.33 м выше покоя — в этой «фантомной зоне» колесо в
                // воздухе (s=0, пружина не работает), но landDampT уже
                // активен; демпфер без гейта пинал риг 48 кН из воздуха —
                // слингшот у основания рампы и trampoline-посадка (hops=2,
                // rebound 2.3 м, landComp=0). При сжатии >2 см (около
                // статического sag 0.027) колесо на грунте — демпфер по
                // назначению.
                // «Ремонтка отбоя» (fix-1 P0 3.2): в окне посадки кламп
                // total опущен до −ForceMax — подвеска может ТЯНУТЬ риг
                // вниз на отбое. Без этого кламп total≥0 разрешает подвеске
                // только толкать: пружина (~1.3-1.9 кДж при сжатии 0.2 м,
                // телеметрия lab jump) release выходит в отскок, RebDamp
                // упирается в кламп, гасит отскок только гравитация — hops
                // 1.1-1.6 м при landV −8.5 (посадка носом вниз ~12° после
                // обрыва — перед грузится первым, кламп 48 кН на колесо).
                // Реальный амортизатор на отбое тянет (rebound-клапан),
                // floor=0 был артефактом модели «подпорка только жмёт».
                // Вне окна кламп 0 — baseline 3в не тронут.
                // k=6000 (не выше): кламп ForceMax насыщался бы уже при
                // |vn|=4 — на кочках (сжатие 2-5 м/с) демпфер подбрасывал
                // риг (лаб jump: вырка с кочек yo=1.5 вместо замера рампы);
                // 6000 насыщает при |vn|=8 — кочки целы (телеметрия f1e)
                bool landWin = landDampT > 0 && s > 0.02;
                // fix 23.12 (S3 хаотичные подскоки): сила демпфера посадки —
                // от СКОРОСТИ ХОДА sDot, а не от точечной нормали vn.
                // Замер (replay ride3.rec, diag-колонки): на касании t=10.96
                // total=66.7 кН, из них land=60.0 кН, пружина 0.6 кН, ходовой
                // демпфер 6.1 кН. При COM vy=−2.1 м/с vn=+4.2…+12.5: в vn
                // входит проекция ПРОЕЗДНОЙ скорости (19 м/с) на наклон
                // нормали ската (19·sin17°≈5.5 м/с фантома) + ω×r вращения.
                // landDampT армится на КАЖДОМ air→ground (кроме мелкого хопса
                // на роллерах) → на роллер-поле 20–60 кН импульсов, не
                // связанных с ударом: каэтальта +8.8 м/с с мягкой посадки и
                // кики крена ±10 рад/с («хаотично подпрыгивает»).
                // Демпфер физически сопротивляется относительной скорости
                // своей оси — это sDot (сжатие >0 → сила вверх, отбой <0 —
                // вниз; тот же знак, что у ходового fd). Фантом ската и
                // вращение в sDot не входят. k=6000 сохранён (эффект:
                // CompDamp 2600→8600 в окне 0.25 с после касания).
                double land = landWin ? (landDampT / 0.25) * VmxConfig.Cur.landDampK * sDot : 0;
                // Top-out проставка (fix 24.12): в последних TopOutZone метрах
                // отбоя (s→0) прогрессивная сила ПРОТИВ отбоя — гасит выстрел
                // разряженной пружины, который подкидывал риг раньше края
                // рампы/бугра (замер: взлёт s=310.4-311.1 при краю 312,
                // suspR 0.27-0.31 → топ 0.000, vy 6.5). Знак «−» — тянет раму
                // вниз (сопротивляется сжатию... точнее отбою): при sDot>=0
                // проставка не работает (она только на ход ОТБОЯ).
                double ftop = 0;
                if (p.TopOut > 0 && s < p.TopOutZone && sDot < 0)
                {
                    double xt = (p.TopOutZone - s) / p.TopOutZone;
                    ftop = -p.TopOut * xt * xt;
                }
                double floor = landWin ? -p.ForceMax : 0;
                double total = M.Clamp(fs + fd + fb + land + ftop, floor, p.ForceMax);
                frameForce = total;

                // Нагрузка шины: F_z = сила через подвеску + инерция
                // неподрессоренной массы, следующей рельефу (реакция связи
                // m_u·s̈ = F_ground − F_spring − F_damper − F_bumpstop)
                // Задача 2 (24.12): честный пол m_u·g — неподрессоренная
                // масса давит в грунт и на полном отбое (отбойный демпфер
                // тянул wheel вверх и обнулял F_z: альтернирующий контакт
                // терял боковой шину — замер test7: yaw-восстановление
                // пропало без пола, с m_u·g≈118/137 Н восстановлено)
                fz = Math.Max(p.UnsprungMass * 9.8, total + p.UnsprungMass * aSm);

                // Реакция цепи (chain pull / anti-squat). Задача 3 (24.12):
                // для зада сила ОТКЛАДЫВАЕТСЯ (rearPend) — момент этого
                // шага считается после подвески (цикл подвеска→fz→tCap→
                // tBrake→chain); FinishRear добавляет chainF и прикладывает
                // силу в ТОМ ЖЕ шаге. Прежний вариант брал chainTNet
                // ПРЕДЫДУЩЕГО шага (лаг 10 мс) — здесь же его не читаем
                if (!frontWheel)
                {
                    rearPend = true;
                    rearRb = rb; rearAnchor = anchor; rearN = n;
                    rearTotal = total; rearFz = fz; rearFloor = floor;
                    // до FinishRear состояние недёт ПРЕД-цепные значения
                    frameForce = total;
                }

                // diag 23.12: компоненты силы этого шага (знак: + = на раму вверх)
                if (frontWheel) { dbgFsF = fs; dbgFdF = fd; dbgFbF = fb; dbgLandF = land; dbgChainF = 0; }
                else { dbgFsR = fs; dbgFdR = fd; dbgFbR = fb; dbgLandR = land; }

                // Приложение к раме в якоре (§7 «в корректных точках»);
                // зад — в FinishRear (после момента этого шага)
                if (frontWheel) rb.AddForceAtPosition(n * (float)total, anchor);
            }

            // NaN-страховка: испорченное состояние — сброс угла
            if (double.IsNaN(s) || double.IsNaN(sDot) || double.IsNaN(fz) || double.IsNaN(frameForce))
            {
                if (frontWheel) f.Reset(); else r.Reset();
                return 0;
            }

            // Счётчик пробоев отбойника: фронт события (0→1)
            if (bumpOn && !lastBump) bumpHits++;

            // Запись состояния
            if (frontWheel)
            {
                f.s = s; f.sDot = sDot; f.dampVel = dampVel; f.fz = fz;
                f.frameForce = frameForce; f.bump = bumpOn; f.contact = contact;
                f.bumpHits = bumpHits; f.lastBump = bumpOn;
                f.sPrevGeo = sPrevGeo; f.hasPrevGeo = hasPrevGeo;
                f.hPrev = hPrev; f.vPrev = vPrev; f.aSm = aSm; f.hasHist = hasHist;
            }
            else
            {
                r.s = s; r.sDot = sDot; r.dampVel = dampVel; r.fz = fz;
                r.frameForce = frameForce; r.bump = bumpOn; r.contact = contact;
                r.bumpHits = bumpHits; r.lastBump = bumpOn;
                r.sPrevGeo = sPrevGeo; r.hasPrevGeo = hasPrevGeo;
                r.hPrev = hPrev; r.vPrev = vPrev; r.aSm = aSm; r.hasHist = hasHist;
            }
            return contact ? vn : 0;
        }

        // Задача 3 (24.12): завершение задней подвески ТЕКУЩЕГО шага —
        // реакция цепи из chainTNet этого шага (VmxVehicle ставит
        // chainTNet = tDriveR + tBrakeR; tBrakeR отрицателен — тормоз
        // РАЗГРУЖАЕТ зад, прежний знак «−tBrakeR» переворачивал его в
        // squat), затем приложение силы к раме. Знаки: тяга (chainTNet>0)
        // → chainF>0: fz растёт (squat), на раму −n·chainF (вниз);
        // сброс/тормоз (chainTNet<0) → reverse. Парность: момент на колесе
        // (WheelDynamics tnet) и реакция на раму — одна и та же сила,
        // анти-скват не создаёт энергию (виртуальная работа пары).
        // Прежний лаг 10 мс (chainTNet шага N→подвеска шага N+1) устранён.
        // Вызывается VmxVehicle сразу после записи chainTNet.
        public static void FinishRear()
        {
            if (!rearPend) return;
            rearPend = false;
            double chainF = VmxConfig.Cur.chainPull * chainTNet / Math.Max(0.05, VmxConfig.Cur.radiusR);
            double fz = Math.Max(0, rearFz + chainF);
            double total = M.Clamp(rearTotal - chainF, rearFloor, VmxConfig.Cur.suspForceMax);
            rear.fz = fz;
            rear.frameForce = total;
            dbgChainR = chainF;
            rearRb.AddForceAtPosition(rearN * (float)total, rearAnchor);
        }
    }
}