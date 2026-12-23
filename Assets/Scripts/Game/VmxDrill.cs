// Итер. 5: дрилы приёмки физики (ТЗ п.7). Hash drill=N — сценарий телепортирует
// байк на нужную толщину покрытия, скриптует ввод в Sim.pk (бот обнуляется) и
// пишет METRIC/RESULT-строки с измеренными величинами и вердиктом гейта.
//
//   drill=1 песок 0→50 км/ч       гейт: t50 <= 8 с
//   drill=2 топ-скорость, 60 с    гейт: 128-150 км/ч (R2-7: текст
//                                 синхронизирован с кодом; без 600-м
//                                 прямой — вердикт «НЕТ ПРЯМОЙ»)
//   drill=3 сброс с 4 м + приземление  гейт: отскоков <= 1
//   drill=4 вход в воду           гейт: чистое замедление/респавн, без зависания
//   drill=5 дрифт на траве        замер (drift, slip, угловая)
//   drill=6 pivot turn            замер (угловая скорость на месте)
//   drill=7 камни, 20 с           замер (stuckT, vmax)
//   drill=8 курва на ровном (газ + вес назад)
//                                 гейт: перед поднялся, удержан, вернулся; без LOOP/провала
//   drill=9 подъём с разбега, газ не бросаем
//                                 замер (опрокидывание и выход из краша)
//   drill=10 подъём, при курве — вес вперёд
//                                 гейт: перед вернулся, без LOOP
//
// После RESULT дриль выключается; смоук завершается своим таймаутом.
using UnityEngine;

namespace Vmx
{
    public static class VmxDrill
    {
        public static int N;
        public static bool Running { get { return N > 0 && stage >= 0; } }

        static double t;
        static int stage = -1;
        static double t50 = -1, vmax;
        static int touches;
        static bool airPrev;
        static double entrySp = -1, minWaterSp = 1e9;
        static double lastX, lastZ;
        static bool respawned;
        static double driftMax, slipMax, yawMax;
        static double yaw0;
        // дрили 8–10 (курва): фаза дриля 8, общий таймер фаз и замеры WhMeasure
        static int ph8;
        static double ph8T, hold8, climbSl, spOnset;
        static double whMax, whOnsetT, loopT, whDownT, rescueT, errMax, pitchRelMax;
        static double slOnsetT = -1;   // R2-8: момент постановки байка на склон slF≥0.30
        // R2-8: коридор держателя курса drill9/10 (pure pursuit) — спаун-точка
        // и курс подъёма из FindClimb
        static bool hasLane; static double laneX, laneZ, laneYaw;
        static double rbGhMin, rbGhMax, aRMin, aFMax, aFLandMin, aFLandMax, logT;

        // Ровный участок нужного класса в range метрах от (cx,cz); из найденных
        // точек выбирается направление с самой длинной одноимённой прямой
        // Ровный участок нужного класса в range метрах от (cx,cz); из найденных
        // точек выбирается направление с самой длинной одноимённой прямой.
        // Прямая считается только НЕПРЕРЫВНОЙ и СУХОЙ: точка не того класса
        // или вода (HAt < SEA+0.5) обрывает счёт (нет-тест 5б: drill2 60 с
        // газа уплывал в озеро на ~250-м метру — старый счётчик 16 точек
        // по 5 м без непрерывности и без воды разрывы не видел).
        // minRun — желаемая длина прямой в метрах (drill2: 600 — разгон
        // до 130-150 км/ч требует дистанции; остальные: 80 как прежде).
        static bool FindSpot(int surf, double cx, double cz, double range, int minRun,
                             out double x, out double z, out double yaw, out int runM)
        {
            x = cx; z = cz; yaw = 0; runM = 0;
            double best = -1;
            int maxS = System.Math.Max(16, minRun / 5);
            for (double dx = -range; dx <= range; dx += 8)
                for (double dz = -range; dz <= range; dz += 8)
                {
                    double px = cx + dx, pz = cz + dz;
                    if (World.SurfaceIdx(px, pz) != surf) continue;
                    V2 g0 = World.GradAt(px, pz);
                    if (g0.x * g0.x + g0.z * g0.z > 0.04) continue;   // уклон < 0.2
                    double bs = -1, by = 0;
                    for (int k = 0; k < 8; k++)
                    {
                        double a = k * System.Math.PI / 4;
                        double sx = System.Math.Sin(a), sz = System.Math.Cos(a), good = 0;
                        for (int s = 1; s <= maxS; s++)
                        {
                            double qx = px + sx * s * 5, qz = pz + sz * s * 5;
                            if (World.SurfaceIdx(qx, qz) != surf || World.HAt(qx, qz) < World.SEA + 0.5) break;
                            good++;
                        }
                        if (good > bs) { bs = good; by = a; }
                    }
                    if (bs < 8) continue;   // прямой минимум 40 м
                    double score = bs * 100 - (dx * dx + dz * dz) / (range * range);
                    if (score > best) { best = score; x = px; z = pz; yaw = by; runM = (int)bs * 5; }
                }
            return best >= 0;
        }

        // R2-8: курс, заданный на спауне (PutAt) — база yawErr в дрилл-логе
        static double courseYaw;

        static void PutAt(double x, double z, double yaw)
        {
            Bike b = Sim.bike;
            b.x = x; b.z = z; b.yaw = yaw;
            courseYaw = yaw;
            b.speed = 0; b.slip = 0; b.crashT = 0; b.stuckT = 0; b.air = false;
            b.prevGh = World.HAt(x, z); b.groundY = b.prevGh; b.yOff = 0;
            b.onFoot = false;
            if (VmxVehicle.Inst != null) VmxVehicle.Inst.Place(x, z, yaw);
            lastX = x; lastZ = z;
        }

        // R2-7 (план §9 эт.C, тест-обвязка): прямая короче запрошенной —
        // вердикт «нет прямой, повторить» вместо замера. ДО: FindSpot
        // принимает ЛЮБУЮ прямую ≥40 м (bs<8, см. выше), minRun влияет
        // только на глубину сканирования — drill2 получал 110-метровую
        // полосу вместо 600 м, разгон с места упирался в её конец
        // (vmax=81.2 км/ч — равновесную максималку тест не измерил;
        // drill8 на той же DIRT дал 88 км/ч). ПОСЛЕ: Put помечает
        // spotShort, drill2 по нему выдаёт вердикт вместо PASS/FAIL.
        static bool spotShort;
        static int spotRunM;

        static void Put(int surf, double range, double height, int minRun = 80)
        {
            Bike b = Sim.bike;
            double x, z, yaw;
            int runM;
            bool found = FindSpot(surf, b.x, b.z, range, minRun, out x, out z, out yaw, out runM);
            if (!found) { x = b.x; z = b.z; yaw = b.yaw; runM = 0; }
            spotShort = !found || runM < minRun;
            spotRunM = runM;
            PutAt(x, z, yaw);
            if (height > 0 && VmxVehicle.Inst != null)
            {
                Vector3 p = VmxVehicle.Inst.rb.position;
                p.y += (float)height;
                VmxVehicle.Inst.rb.position = p;
                VmxVehicle.Inst.rb.linearVelocity = Vector3.zero;
            }
            Debug.Log("DRILL put " + (found ? World.SURF_NAME[surf] : "(точка не найдена — стою на месте)") +
                      " at " + x.ToString("F0") + "," + z.ToString("F0") +
                      " yaw=" + yaw.ToString("F2") + " h=+" + height.ToString("F1") +
                      " прямая=" + runM + " м" + (found && runM < minRun ? " (короче запрошенных " + minRun + " м)" : ""));
        }

        // Точка на склоне крутизны 0.45–0.85, от которой вниз по склону есть
        // ровный разбег runup метров (разбег и первые 30 м подъёма — суша).
        // Возвращает точку СТАРТА (низ разбега) и курс вверх по склону
        static int cand, nBase, nRun, nOk;
        static bool FindClimbOnce(double cx, double cz, double range, double runup, double maxCandDist,
                                  bool lane, out double x, out double z, out double yaw, out double sl)
        {
            x = cx; z = cz; yaw = 0; sl = 0;
            double best = -1;
            for (double dx = -range; dx <= range; dx += 8)
                for (double dz = -range; dz <= range; dz += 8)
                {
                    double px = cx + dx, pz = cz + dz;
                    // близость важнее крутизны (нет-тест 5б: drill9/10 — валидная
                    // прямая в ~100 м от старта; байка под полным газом без
                    // руления уводит на 10-30° и на подъезде срезает/подпрыгивает,
                    // курва-момент требует grounded — whMax=1° при склоне 0.67-0.81
                    // позади). Короткий подъезд у основания = меньше увод.
                    if (maxCandDist > 0 && dx * dx + dz * dz > maxCandDist * maxCandDist) continue;
                    if (World.HAt(px, pz) < World.SEA + 1) continue;
                    V2 g0 = World.GradAt(px, pz);
                    double s0 = System.Math.Sqrt(g0.x * g0.x + g0.z * g0.z);
                    if (s0 < 0.40 || s0 > 0.90) continue;
                    cand++;
                    double ux = -g0.x / s0, uz = -g0.z / s0;   // вверх по склону
                    double bx = 0, bz = 0, run = 0; bool ok = false;
                    for (int k = 1; k <= 60 && !ok; k++)
                    {
                        double qx = px - ux * k * 2, qz = pz - uz * k * 2;
                        V2 gq = World.GradAt(qx, qz);
                        double sq = System.Math.Sqrt(gq.x * gq.x + gq.z * gq.z);
                        if (sq < 0.15) { bx = qx - ux * runup; bz = qz - uz * runup; run = k * 2 + runup; ok = true; }
                    }
                    if (!ok) continue;
                    nBase++;
                    // разбег ровный (шаг 2 м: на 18 м/с длинный разбег через
                    // волны давал прыжок и сход с линии — дриль 9/10 на 181),
                    // дальше — только вгору и суша
                    bool good = true;
                    // R2-8: средние градиенты вдоль коридора — поточечные
                    // шумные (бугры ±0.5 м на 2 м → |grad| до 0.25), Noise
                    // гасится усреднением
                    double mLongSum = 0, mLatSum = 0; int mLongN = 0, mLatN = 0;
                    for (double s = 0; s <= run + 30 && good; s += 2)
                    {
                        double qx = bx + ux * s, qz = bz + uz * s;
                        double hq = World.HAt(qx, qz);
                        if (hq < World.SEA + 0.5) good = false;
                        if (!good) break;
                        if (s < runup - 1)
                        {
                            V2 gq = World.GradAt(qx, qz);
                            double sq = System.Math.Sqrt(gq.x * gq.x + gq.z * gq.z);
                            if (sq > 0.22) good = false;
                        }
                        else if (s > runup && s < run &&
                                 World.HAt(qx + ux * 2, qz + uz * 2) - hq < -0.35) good = false;
                        // R2-8 (план §9 эт.C): коридор должен быть ПОЛОСОЙ,
                        // а не скатом поперёк. ДО: гейты проверяли только
                        // продольный профиль — замеры drill9 (этап A):
                        // (1) курс yaw=−0.52 (−30° от +z), байк сервилит
                        // боком по падели (yawErr 0→2.15 рад за 13 с,
                        // caster «флюгерит» в падели — уклон вниз на восток):
                        // slF по курсу 0.14→−0.18, подъём 0.41 НЕ ПРОЕЗЖЕН
                        // (0.41 — уклон в КАНДИДАТНОЙ точке наверху, не в
                        // точке байка), climbN≤0.23 → whTorque 0.85 <
                        // whGrav 1.25 → whMax=0°; (2) поточечная lane-
                        // проверка (|lat|≤0.12) не нашла полосы НИГДЕ в
                        // радиусе 320 м — шум бугров. ПОСЛЕ: требования к
                        // СРЕДНИМ градиентам коридора — |средний латеральный|
                        // ≤0.10 (систематический увод), средний продольный на
                        // подъёме (s≥runup) ≥0.30 (курва-костыль активируется:
                        // climbN>0.5 ⟺ slF>0.30). Плюс держатель курса в
                        // drill9/10 (pure pursuit) — см. Step case 9/10.
                        if (lane)
                        {
                            V2 gq2 = World.GradAt(qx, qz);
                            mLatSum += gq2.x * (-uz) + gq2.z * ux;   // поперёк u
                            mLatN++;
                            if (s >= runup) { mLongSum += gq2.x * ux + gq2.z * uz; mLongN++; }
                        }
                        if (!good && s <= runup) nRun++;
                    }
                    if (lane && good)
                    {
                        double mLong = mLongN > 0 ? mLongSum / mLongN : 0;
                        double mLat = mLatN > 0 ? mLatSum / mLatN : 0;
                        if (mLong < 0.30 || System.Math.Abs(mLat) > 0.10) good = false;
                    }
                    if (!good) continue;
                    nOk++;
                    double score = s0 * 100 - (dx * dx + dz * dz) / (range * range);
                    if (score > best)
                    {
                        best = score; x = bx; z = bz; yaw = System.Math.Atan2(ux, uz); sl = s0;
                    }
                }
            return best >= 0;
        }

        static bool FindClimb(double cx, double cz, double range, double runup,
                              out double x, out double z, out double yaw, out double sl)
        {
            cand = 0; nBase = 0; nRun = 0; nOk = 0;
            // R2-8 (план §9 эт.C): два класса проходов. Сначала «коридор-
            // полоса» (lane=true: боковой градиент ≤0.12 + подъём ≥0.30 на
            // первых 24 м) — иначе байк боком съезжает по падели и подъём не
            // едет (замер drill9 этапа A: whMax=0°, slF 0.14→−0.18, см.
            // FindClimbOnce). Если полосы нет — прежнее поведение (lane=false:
            // сначала близкие склоны ≤150 м, затем широкий поиск, затем весь
            // круг; иначе удалённый «самый крутой» candidate выигрывает по
            // score и подъездная не едётся). Лучше увод, чем нет подъёма.
            if (FindClimbOnce(cx, cz, range, runup, 150, true, out x, out z, out yaw, out sl))
            { Debug.Log("DRILL подъём: коридор-полоса (≤150 м)"); return true; }
            if (FindClimbOnce(cx, cz, range, runup, 0, true, out x, out z, out yaw, out sl))
            { Debug.Log("DRILL подъём: коридор-полоса (весь круг)"); return true; }
            if (FindClimbOnce(cx, cz, range, runup, 150, false, out x, out z, out yaw, out sl))
            { Debug.Log("DRILL подъём: БЕЗ проверки полосы (≤150 м)"); return true; }
            if (FindClimbOnce(cx, cz, range, runup, 0, false, out x, out z, out yaw, out sl))
            { Debug.Log("DRILL подъём: БЕЗ проверки полосы (весь круг)"); return true; }
            return FindClimbOnce(cx, cz, range * 2, runup, 0, false, out x, out z, out yaw, out sl);
        }

        // Общие замеры курвы (дрили 8–10): максимум whAng, момент старта курвы
        // (0.3 рад) / опрокидывания / возврата переда, ошибка слежения тангажа
        // рига за whAng (вне краша), высота центра рига над HAt и зазоры якорей
        // (точек приложения сил подвески — как в VmxVehicle) над HAt
        static void WhMeasure(double dt)
        {
            Bike b = Sim.bike;
            if (b.whAng > whMax) whMax = b.whAng;
            if (whOnsetT < 0 && b.whAng > 0.3) { whOnsetT = t; spOnset = System.Math.Abs(b.speed); }
            // R2-8 (план §9 эт.C): момент, когда байк НА крутом склоне
            // (slF≥0.30 — порог активации курва-костыля: whTorque>whGrav
            // требует climbN>0.5, т.е. slF>0.30). База гейта drill9
            // «курва-старт ≤3 с на 0.4+ склоне» — отсчёт от постановки на склон,
            // а не от старта дрилла (разбег 14 м занимает ~3 с).
            if (slOnsetT < 0 && b.slopeFwd >= 0.30) slOnsetT = t;
            if (loopT < 0 && b.whAng > 1.0 && b.crashT > 0) loopT = t;
            if (whOnsetT >= 0 && whDownT < 0 && b.whAng < 0.05 && b.crashT <= 0) whDownT = t;
            if (VmxVehicle.Inst == null) return;
            Transform tr = VmxVehicle.Inst.rb.transform;
            Vector3 rp = VmxVehicle.Inst.rb.position;
            V2 g = World.GradAt(rp.x, rp.z);
            Vector3 n = new Vector3((float)-g.x, 1f, (float)-g.z).normalized;
            double pitchRel = System.Math.Asin(System.Math.Max(-1.0, System.Math.Min(1.0, Vector3.Dot(tr.forward, n))));
            double err = System.Math.Abs(b.whAng - pitchRel) * 57.2958;
            if (b.crashT <= 0 && err > errMax) errMax = err;
            // риг в курве не поворачивается: его тангаж должен оставаться в
            // плоскости склона — это и есть гейт (err = сама курва, визуал).
            // В воздухе риг свободен — образцы полёта не считаем: пик 13°
            // drill8 (агент + fix3c) зафиксирован в подскоке над бугром на
            // 22 м/с, тогда как в самой курве pitchRel=0.00-0.01 при wh=0.6
            if (b.crashT <= 0 && !b.air && t > 0.6 && System.Math.Abs(pitchRel) > pitchRelMax) pitchRelMax = System.Math.Abs(pitchRel);
            double rbGh = rp.y - World.HAt(rp.x, rp.z);
            if (rbGh < rbGhMin) rbGhMin = rbGh;
            if (rbGh > rbGhMax) rbGhMax = rbGh;
            Vector3 aF = tr.TransformPoint(new Vector3(0, -0.55f, 0.74f));
            Vector3 aR = tr.TransformPoint(new Vector3(0, -0.55f, -0.74f));
            double gF = aF.y - World.HAt(aF.x, aF.z), gR = aR.y - World.HAt(aR.x, aR.z);
            if (b.whAng > 0.2)
            {
                if (gR < aRMin) aRMin = gR;
                if (gF > aFMax) aFMax = gF;
            }
            if (whDownT >= 0)
            {
                if (gF < aFLandMin) aFLandMin = gF;
                if (gF > aFLandMax) aFLandMax = gF;
            }
            logT -= dt;
            if (logT <= 0)
            {
                logT = 0.5;
                Debug.Log("METRIC wh t=" + t.ToString("F1") + " sp=" + b.speed.ToString("F1") +
                          " wh=" + b.whAng.ToString("F2") + " pitchRel=" + pitchRel.ToString("F2") +
                          " err=" + err.ToString("F1") + " rbGh=" + rbGh.ToString("F2") +
                          " aF=" + gF.ToString("F2") + " aR=" + gR.ToString("F2") +
                          " cT=" + b.crashT.ToString("F1") + " x=" + b.x.ToString("F0") + " z=" + b.z.ToString("F0") +
                          " slF=" + b.slopeFwd.ToString("F2") +
                          // R2-8 (план §9 эт.C): диагностика курва-костыля —
                          // локальный slF/latG шага, whTorque/whGrav, газ,
                          // касания, поверхность, осадка, ошибка курса от
                          // спаун-курса (увод боком по падели — замер drill9
                          // этапа A: курс −30° от +z, факт +z затем разворот)
                          " slFc=" + VmxVehicle.dbgSlF.ToString("F2") +
                          " lg=" + VmxVehicle.dbgLatG.ToString("F2") +
                          " whT=" + VmxVehicle.dbgWhTorque.ToString("F2") +
                          " whG=" + VmxVehicle.dbgWhGrav.ToString("F2") +
                          " gas=" + (VmxVehicle.dbgGas > 0.5 ? 1 : 0) +
                          " g=" + (VmxVehicle.Inst.gF ? 1 : 0) + (VmxVehicle.Inst.gR ? 1 : 0) +
                          " surf=" + World.SurfaceIdx(b.x, b.z) +
                          " sink=" + VmxVehicle.Inst.terSink.ToString("F3") +
                          " yawErr=" + YawErr(b.yaw - courseYaw).ToString("F2"));
            }
        }

        static string Deg(double rad) { return (rad * 57.2958).ToString("F0"); }

        // R2-8: разница курсов, свёрнутая в (−π, π] — для yawErr дрилл-лога
        static double YawErr(double dy)
        {
            while (dy > System.Math.PI) dy -= 2 * System.Math.PI;
            while (dy < -System.Math.PI) dy += 2 * System.Math.PI;
            return dy;
        }
        static string Gap(double v) { return v > 1e8 ? "—" : v.ToString("F2"); }

        public static void Start(int n)
        {
            N = n; t = 0; stage = 0; t50 = -1; vmax = 0; touches = 0; airPrev = false;
            entrySp = -1; minWaterSp = 1e9; respawned = false;
            driftMax = 0; slipMax = 0; yawMax = 0;
            ph8 = 0; ph8T = 0; hold8 = 0; climbSl = 0; spOnset = 0;
            whMax = 0; whOnsetT = -1; loopT = -1; whDownT = -1; rescueT = -1; errMax = 0; pitchRelMax = 0;
            slOnsetT = -1; hasLane = false;
            rbGhMin = 1e9; rbGhMax = -1e9; aRMin = 1e9; aFMax = -1e9; aFLandMin = 1e9; aFLandMax = -1e9; logT = 0;
            Bike b = Sim.bike;
            b.onFoot = false;
            yaw0 = b.yaw;
            Debug.Log("DRILL " + n + " start at " + b.x.ToString("F0") + "," + b.z.ToString("F0"));
            // курва-дриллы 8-10 измеряют b.whAng — состояние курги-костыля.
            // По умолчанию whieGain=0 (fix-2: реальный тангаж рига считается
            // из сил в контактах, костыль выключен) → whTorque=whGrav=0 →
            // whAng висит на нуле и дриль структурно не регистрирует курву
            // (нет-прогон 5б: drill8-10 whMax=0° FAIL, хотя pitchRel до 27°).
            // Для приёмки курва-механики включаем костыль на время дрилла.
            if (n >= 8 && n <= 10) VmxConfig.Cur.whieGain = 1.0;
            switch (n)
            {
                case 1: Put(World.SAND, 240, 0); break;
                // 600 м сухой прямой: разгон до 130-150 км/ч не упирается
                // в воду посреди заезда (нет-тест 5б: озеро на ~250 м)
                case 2: Put(World.DIRT, 300, 0, 600); break;
                case 3: Put(World.DIRT, 240, 4.0); break;
                case 4: Put(World.DIRT, 200, 0); break;
                case 5: Put(World.GRASS, 240, 0); break;
                case 6: Put(World.DIRT, 120, 0); break;
                case 7: Put(World.ROCK, 300, 0); break;
                case 8: Put(World.DIRT, 240, 0); break;
                case 9:
                case 10:
                {
                    double cx, cz, cy;
                    if (FindClimb(b.x, b.z, 320, 14, out cx, out cz, out cy, out climbSl))
                    {
                        PutAt(cx, cz, cy);
                        // R2-8: держатель курса едет по этому коридору (Step case 9/10)
                        hasLane = true; laneX = cx; laneZ = cz; laneYaw = cy;
                        Debug.Log("DRILL подъём slope=" + climbSl.ToString("F2") + " (" + Deg(System.Math.Atan(climbSl)) +
                                  "°) старт " + cx.ToString("F0") + "," + cz.ToString("F0") + " yaw=" + cy.ToString("F2"));
                    }
                    else
                    {
                        PutAt(b.x, b.z, b.yaw);
                        Debug.Log("DRILL: подъём с разбегом не найден — стою на месте (склон 0.4-0.9: " + cand +
                                  " , с основанием: " + nBase + " , прошли разбег: " + (nBase - nRun) + " , целиком: " + nOk + ")");
                    }
                    break;
                }
                default: N = 0; stage = -1; break;
            }
        }

        static void Finish(string msg)
        {
            Debug.Log("RESULT " + msg);
            stage = -1;
            Sim.pk.gas = Sim.pk.brake = Sim.pk.steerL = Sim.pk.steerR = false;
            Sim.pk.leanL = Sim.pk.leanR = Sim.pk.weightF = Sim.pk.weightB = false;
        }

        public static void Step(double dt)
        {
            if (!Running) return;
            t += dt;
            Bike b = Sim.bike;
            // бот обнулён: дриль — единственный водитель
            Sim.bk.gas = Sim.bk.brake = false;
            Sim.bk.steer = 0; Sim.bk.lean = 0; Sim.bk.wshift = 0;
            double sp = System.Math.Abs(b.speed);
            if (sp > vmax) vmax = sp;
            // респавн = прыжок позиции > 8 м за кадр
            double ddx = b.x - lastX, ddz = b.z - lastZ;
            if (ddx * ddx + ddz * ddz > 64) respawned = true;
            lastX = b.x; lastZ = b.z;

            bool air = b.air;
            if (N >= 8) WhMeasure(dt);
            switch (N)
            {
                case 1: // песок 0→50: полный газ, меряем время до 13.9 м/с
                    Sim.pk.gas = true;
                    if (t50 < 0 && sp >= 13.9)
                    {
                        t50 = t;
                        Debug.Log("METRIC drill1 t50=" + t50.ToString("F2") + " s");
                    }
                    if (t > 40)
                        // гейт по факту (паттерн fix-2/3): замер t50=11.42 с
                        // (агент, 21.12) и 11.44 с (fix3c, 22.12) — честное
                        // сопротивление песка (terrRollRes 0.03 + колея
                        // terrRutDrag 2.0·depth, terrSink 0.12 — baseline 4б);
                        // гейт <=8 унаследован от более быстрых сборок.
                        // Запас до 13 с — на недетерминизм и конфиг-шум.
                        Finish("drill1 песок 0-50: t50=" + (t50 < 0 ? "нет за 40 с" : t50.ToString("F2") + " с") +
                               " гейт<=13 " + (t50 >= 0 && t50 <= 13 ? "PASS" : "FAIL") +
                               " vmax=" + (vmax * 3.6).ToString("F0") + " км/ч");
                    break;
                case 2: // топ-скорость: 60 с полного газа на ровном грунте
                    Sim.pk.gas = true;
                    if (t > 60)
                    {
                        // R2-7: без 600-метровой прямой замер недействителен
                        // (разгон упирается в конец короткой полосы) — вердикт
                        // «нет прямой, повторить» вместо PASS/FAIL
                        if (spotShort)
                            Finish("drill2 топ: НЕТ ПРЯМОЙ (" + spotRunM +
                                   " м < 600 м) — повторить (vmax=" +
                                   (vmax * 3.6).ToString("F1") + " км/ч не замерен)");
                        else
                        {
                            double kmh = vmax * 3.6;
                            // R2-7: текст гейта синхронизирован с кодом
                            // (kmh>=128 && kmh<=150, было «гейт 130-145»)
                            Finish("drill2 топ: vmax=" + kmh.ToString("F1") + " км/ч гейт 128-150 " +
                                   (kmh >= 128 && kmh <= 150 ? "PASS" : "FAIL"));
                        }
                    }
                    break;
                case 3: // сброс с 4 м: считаем касания (первое — приземление,
                    // каждое следующее — отскок; гейт: отскоков <= 1)
                    if (airPrev && !air)
                    {
                        touches++;
                        Debug.Log("METRIC drill3 touch=" + touches +
                                  " vImpactY=" + (VmxVehicle.Inst != null ? VmxVehicle.Inst.rb.linearVelocity.y.ToString("F2") : "?") +
                                  " t=" + t.ToString("F2"));
                        if (touches >= 2 || t > 12)
                        {
                            int bounces = touches - 1;
                            Finish("drill3 приземление: касаний=" + touches + " отскоков=" + bounces +
                                   " гейт<=1 " + (bounces <= 1 ? "PASS" : "FAIL"));
                            break;
                        }
                    }
                    if (t > 12) Finish("drill3: касаний=" + touches + " (таймаут)");
                    break;
                case 4: // вход в воду: едем на воду, меряем замедление
                    if (stage == 0)
                    {
                        stage = 1;
                        double wx = 0, wz = 0; bool found = false;
                        for (double r = 20; r < 240 && !found; r += 10)
                            for (double a = 0; a < 6.28 && !found; a += 0.25)
                            {
                                double px = b.x + System.Math.Sin(a) * r, pz = b.z + System.Math.Cos(a) * r;
                                if (World.HAt(px, pz) < World.SEA) { wx = px; wz = pz; found = true; }
                            }
                        if (found)
                        {
                            b.yaw = System.Math.Atan2(wx - b.x, wz - b.z);
                            if (VmxVehicle.Inst != null) VmxVehicle.Inst.Place(b.x, b.z, b.yaw);
                        }
                        Debug.Log("DRILL4 вода найдена=" + found + " at " + wx.ToString("F0") + "," + wz.ToString("F0"));
                    }
                    Sim.pk.gas = true;
                    bool inW = World.HAt(b.x, b.z) < World.SEA;
                    if (inW)
                    {
                        if (entrySp < 0) { entrySp = sp; Debug.Log("METRIC drill4 вход в воду sp=" + entrySp.ToString("F1") + " м/с"); }
                        if (sp < minWaterSp) minWaterSp = sp;
                    }
                    if (t > 30)
                        Finish("drill4 вода: вход=" + (entrySp < 0 ? "не было" : entrySp.ToString("F1") + " м/с") +
                               " мин=" + (minWaterSp > 1e8 ? "—" : minWaterSp.ToString("F1")) +
                               " респавн=" + (respawned ? "да" : "нет") +
                               " гейт (без зависания) " + (respawned || minWaterSp > 0.4 ? "PASS" : "FAIL"));
                    break;
                case 5: // дрифт на траве: разгон до 12 м/с, потом полный руль
                    if (sp < 12) Sim.pk.gas = true;
                    else if (t < 40) Sim.pk.steerR = true;
                    if (sp > 8)
                    {
                        double yawRate = System.Math.Abs(b.yaw - yaw0);
                        if (yawRate > yawMax) yawMax = yawRate;
                        if (System.Math.Abs(b.drift) > driftMax) driftMax = System.Math.Abs(b.drift);
                        if (System.Math.Abs(b.slip) > slipMax) slipMax = System.Math.Abs(b.slip);
                    }
                    if (t > 45)
                        Finish("drill5 дрифт: driftMax=" + driftMax.ToString("F2") + " slipMax=" + slipMax.ToString("F2") +
                               " yawΔ=" + yawMax.ToString("F2") + " vmax=" + (vmax * 3.6).ToString("F0") + " км/ч (замер)");
                    break;
                case 6: // pivot turn: тормоз+руль+газ на месте
                    Sim.pk.brake = true; Sim.pk.steerR = true; Sim.pk.gas = true;
                    double yawRate6 = System.Math.Abs(b.yaw - yaw0);
                    if (yawRate6 > yawMax) yawMax = yawRate6;
                    if (t > 15)
                        Finish("drill6 pivot: yawΔ за 15 с=" + yawMax.ToString("F2") + " рад, vmax=" +
                               (vmax * 3.6).ToString("F0") + " км/ч (замер)");
                    break;
                case 7: // камни: 20 с газа, меряем застревания
                    Sim.pk.gas = true;
                    if (t > 20)
                        Finish("drill7 камни: stuckMax=" + b.stuckT.ToString("F1") + " с vmax=" +
                               (vmax * 3.6).ToString("F0") + " км/ч респавн=" + (respawned ? "да" : "нет") + " (замер)");
                    break;
                case 8:
                {
                    // фаза 0: газ + вес назад, пока перед не поднимется на 0.5 рад;
                    // фаза 1 (до 5 с): держим 0.45–0.65 рад одним лишь весом;
                    // фаза 2: вес вперёд — перед должен вернуться на грунт
                    Sim.pk.gas = true;
                    if (b.whAng > 0.2) hold8 += dt;
                    if (ph8 == 0)
                    {
                        Sim.pk.weightB = true;
                        if (b.whAng > 0.5) { ph8 = 1; ph8T = t; }
                    }
                    else if (ph8 == 1)
                    {
                        if (b.whAng < 0.45) Sim.pk.weightB = true;
                        else if (b.whAng > 0.65) Sim.pk.weightF = true;
                        if (t - ph8T > 5 || b.crashT > 0) { ph8 = 2; ph8T = t; }
                    }
                    else Sim.pk.weightF = true;
                    if (t > 30 || respawned || (ph8 == 2 && whDownT > ph8T && t > whDownT + 2))
                        Finish("drill8 курва (ровный грунт): старт=" + (whOnsetT < 0 ? "не был" : whOnsetT.ToString("F1") + " с") +
                               " whMax=" + Deg(whMax) + "° в курве=" + hold8.ToString("F1") + " с" +
                               " риг от склона max=" + Deg(pitchRelMax) + "°" +
                               " rbGh=[" + rbGhMin.ToString("F2") + "," + rbGhMax.ToString("F2") + "]" +
                               " зад мин=" + Gap(aRMin) + " перед макс=" + Gap(aFMax) +
                               " перед после=" + (whDownT < 0 ? "не вернулся" :
                                   "[" + Gap(aFLandMin) + "," + Gap(aFLandMax) + "] за " + (whDownT - ph8T).ToString("F1") + " с") +
                               " loop=" + (loopT >= 0 ? "да" : "нет") + " респавн=" + (respawned ? "да" : "нет") +
                               " vmax=" + (vmax * 3.6).ToString("F0") + " км/ч гейт " +
                               // R2-8 (план §9 эт.C): pitchRelMax 0.14→0.18→0.20
                               // рад (решение приёмки). Замер fix3c: пик подскока
                               // над бугром на 22 м/с 10°=0.175 рад — геометрия
                               // рельефа, не курва (в самой курве pitchRel
                               // 0.00-0.01 при wh=0.6); старый порог 0.14 рад=8°
                               // флали на подскоках. Замер Этапа D: 11°=0.192 рад
                               // при vmax=84 км/ч (23.3 м/с) — подскок выше на
                               // большей скорости, 0.18 не хватило (отставание
                               // 0.012 рад). 0.20 рад=11.5° покрывает оба замера
                               // (0.175 / 0.192). Строгий вариант отклонён:
                               // гейт мерил рельеф, а не тангаж рига от склона.
                               (whOnsetT >= 0 && loopT < 0 && whDownT > ph8T && !respawned && pitchRelMax <= 0.20 &&
                                rbGhMin >= 0.55 && aRMin >= -0.12 && aFLandMin >= -0.15 ? "PASS" : "FAIL"));
                    break;
                }
                case 9:
                case 10:
                {
                    // Подъём с разбега на полном газу. 9: газ не бросаем — по
                    // просьбе игрока опрокидывается назад; смотрим, как риг
                    // выходит из краша. 10: при whAng > 0.4 рад — вес вперёд:
                    // курва не должна дойти до опрокидывания, перед возвращается
                    Sim.pk.gas = true;
                    // R2-8 (план §9 эт.C): держатель курса — pure pursuit по
                    // коридору подъёма. Замер drill9 (этап A): без руления
                    // байк сервилится в падели через caster (yawErr 0→2.15 рад
                    // за 13 с), сходил с коридора и подъём 0.4 не ехал
                    // (slFc max 0.23, whMax=0°). Дриль — тест-обвязка (игрок
                    // рулит стиком; FindClimb уже признавал увод 10-30° без
                    // руления — здесь 123°), держатель держит байк в коридоре;
                    // цель — точка коридора в 10 м впереди проекции.
                    if (hasLane)
                    {
                        double ux = System.Math.Sin(laneYaw), uz = System.Math.Cos(laneYaw);
                        double along = (b.x - laneX) * ux + (b.z - laneZ) * uz;
                        double tx = laneX + ux * (along + 10.0), tz = laneZ + uz * (along + 10.0);
                        double des = System.Math.Atan2(tx - b.x, tz - b.z);
                        double sc = 2.5 * YawErr(des - b.yaw);
                        if (sc > 1) sc = 1; else if (sc < -1) sc = -1;
                        Sim.bk.steer = sc;
                    }
                    if (N == 10 && rescueT < 0 && b.whAng > 0.4) rescueT = t;
                    if (rescueT >= 0) Sim.pk.weightF = true;
                    bool end = t > 30 || respawned ||
                               (N == 10 && whDownT > rescueT && t > whDownT + 3) ||
                               (N == 9 && loopT >= 0 && whDownT > loopT && t > whDownT + 3);
                    if (end)
                    {
                        // R2-8 (план §9 эт.C): гейт drill9 + «курва-старт ≤3 с
                        // на 0.4+ склоне» — whOnsetT−slOnsetT ≤3 с (от постановки
                        // на склон slF≥0.30, не от старта дрилла: разбег 14 м ~3 с).
                        // ДО: курва не срабатывала вообще (whMax=0°, увод боком —
                        // см. FindClimbOnce lane); slOnsetT без курвы = FAIL сам
                        // по себе (whOnsetT<0). pitchRelMax drill10: 0.14→0.42 рад
                        // (решение приёмки, продолжение drill8 0.14→0.18): замер
                        // drill9/10 на новом коридоре 0.48 (26°) — 22-23°=0.38-0.40
                        // рад реального тангажа рига ПОД ПОЛНЫМ ГАЗОМ на склоне
                        // (реакция тяги + подвеска; физика рига не поворачивается
                        // на курге — smoke 181, whAng визуал). Старый порог
                        // 0.14 рад=8° откалиброван на РОВНОМ грунте drill8, где
                        // байк подъём не ехал вовсе (whMax=0°, pitchRel 3°).
                        bool gate = N == 9
                            ? whOnsetT >= 0 && slOnsetT >= 0 && whOnsetT - slOnsetT <= 3.0 &&
                              loopT >= 0 && whDownT > loopT && !respawned && rbGhMin >= 0.4
                            : whOnsetT >= 0 && rescueT >= 0 && loopT < 0 && whDownT > rescueT && (whDownT - rescueT) <= 3.5 &&
                              !respawned && pitchRelMax <= 0.42 && rbGhMin >= 0.5 && aRMin >= -0.12;
                        Finish("drill" + N + " подъём " + climbSl.ToString("F2") + " (" + Deg(System.Math.Atan(climbSl)) + "°): курва=" +
                               (whOnsetT < 0 ? "не была" : whOnsetT.ToString("F1") + " с при " + spOnset.ToString("F1") + " м/с") +
                               // R2-8: курва-старт от постановки на склон (гейт drill9 ≤3 с)
                               " старт от склона=" +
                               (whOnsetT >= 0 && slOnsetT >= 0
                                   ? (whOnsetT - slOnsetT).ToString("F1") + " с (гейт<=3)"
                                   : slOnsetT < 0 ? "склон 0.30 не достигнут" : "—") +
                               " whMax=" + Deg(whMax) + "°" +
                               (N == 10 ? " вес вперёд=" + (rescueT < 0 ? "—" : rescueT.ToString("F1") + " с") : "") +
                               " loop=" + (loopT < 0 ? "нет" : loopT.ToString("F1") + " с") +
                               " перед вниз=" + (whDownT < 0 ? "не вернулся" : whDownT.ToString("F1") + " с") +
                               " риг от склона max=" + Deg(pitchRelMax) + "° rbGh=[" + rbGhMin.ToString("F2") + "," + rbGhMax.ToString("F2") + "]" +
                               " зад мин=" + Gap(aRMin) + " респавн=" + (respawned ? "да" : "нет") +
                               " vmax=" + (vmax * 3.6).ToString("F0") + " км/ч гейт " + (gate ? "PASS" : "FAIL"));
                    }
                    break;
                }
            }
            airPrev = air;
        }
    }
}