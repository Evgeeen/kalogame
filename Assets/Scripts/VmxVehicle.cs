// Мопед — нативный юнити-транспорт: Rigidbody + собственный подвес на
// raycast'ах вместо транслита js-симуляции из voxel-mx.html. Подвеска
// (пружина+демпфер по нормали удара), тяга, тормоз и боковое сцепление —
// силы в контактных точках (AddForceAtPosition), поэтому тангаж/крен/полёт —
// настоящая физика Unity, а не эвристики. WheelCollider отброшен: на сетке
// земли 132 тыс. треугольников он давал ударные импульсы и кувырок при
// касании (замер: vAng ±13 rad/s с первого контакта).
// Bike остаётся фасадом состояния: сюда синхронизируются x/z/yaw/speed/air/
// slopeFwd и трюковые углы — из него читают бот, задачи, камера и HUD.
using System;
using UnityEngine;

namespace Vmx
{
    public class VmxVehicle : MonoBehaviour
    {
        public static VmxVehicle Inst;
        public Rigidbody rb;

        const double REST = 0.80;     // высота колёсной базы над землёй в покое
        const double TRAVEL = 0.65;   // ход подвески до отбоя
        // Подвеска по колёсам (коррекция 19.12, п.2): якорь луча — точка колеса,
        // ниже низа капсулы рига; расстояние якорь→земля в покое = высота
        // покоя 0.87 минус 0.55. Покой+сэг: перед 45% нагрузки — 27 мм, зад
        // 55% — 33 мм (статика 185 кг при KSC 30k)
        const double ORIGIN_UP = 0.35;       // начало луча: выше центра рига
        const double ANCHOR = 0.55;          // точка приложения силы: ниже ЦМ
        const double REST_GAP = 1.22;        // начало луча→земля в покое (0.87+0.35)
        const double LREST_F = REST_GAP + 0.027;
        const double LREST_R = REST_GAP + 0.033;
        const double RAYLEN = 2.00;          // луч: покой + ход + запас, м
        const double GMARG = 0.30;           // «на земле» = в покое + запас, м
        // эндуро-подвеска: жёстче пружина, раздельные демпферы, прогрессия.
        // 30k/сжатие даёт сэг ~30 мм на 185 кг (статика есть, байк не висит);
        // отбой мягче сжатия и глушится CSR выше — после приземления пружина
        // не выплёвывает байк обратно
        const double KSC = 30000;     // пружина, сжатие, Н/м на колесо
        const double KSR = 18000;     // пружина, отбой
        const double KPROG = 40000;   // прогрессия: добавка k·x², x=comp/TRAVEL
        const double CSC = 2600;      // демпфер, сжатие, Н·с/м
        const double CSR = 3800;      // демпфер, отбой (гасит отскок)
        const double FMAX = 30000;    // предел силы подвески
        const double WHEEL_R = 0.35;  // радиус колеса, м (эндуро 19"/21" ≈ 0.34-0.36)
        const double TPEAK = 48;      // пик момента двигателя, Н·м: сильный низ
        const double RLM = 10500;     // отсечка оборотов
        const double VMAX = 26;       // м/с, на которой тяга заканчивается
        const double BRK = 4400;      // тормоз, Н (сумма перед+зад)
        // передачи: G = primary·gear·final. Топ на отсечке 10500 об/мин и
        // G6=9.8: (10500/60)·2π·0.35/9.8 ≈ 39 м/с ≈ 141 км/ч — banda эндуро
        // 130-145 (коррекция 19.12: прежнее G6=6.6 давало 210 км/ч)
        static readonly double[] GEARS = { 24, 18.5, 14.6, 11.8, 10.6, 9.8 };
        const double LATK = 14.0;     // боковое сцепление, 1/с: скорость догоняет
                                      // курс за ~0.1 с — траектория слегка идёт
                                      // за передним колесом без дрифта (было 5 —
                                      // на повороте курс уходил быстрее и байк
                                      // скользило боком)
        const double STEER_Y = 1.6;   // базовая угловая скорость руления, рад/с
        const double YAW_K = 600;     // контур курса: момент на рад/с ошибки, Н·м
        const double YAW_TMAX = 500;  // предел момента рыскания, Н·м
        // контур крена рига (к нормали террейна): риг с лучами по осевой
        // линии нейтрален по крену — без контура ехал лёжа на анти-флипе
        // (smoke 177: roll 48–56° в 88% замеров DIAG). I_крена = 39,
        // 2.5 Гц, критическое демпфирование
        const double ROLL_K = 9600;    // момент на рад крена от нормали, Н·м
        const double ROLL_D = 1250;    // момент на рад/с крена, Н·м·с
        const double ROLL_TMAX = 6000; // предел момента крена, Н·м
        const double PITCH_K = 9600;   // контур тангажа: момент на рад от плоскости склона, Н·м
        const double PITCH_D = 740;    // момент на рад/с тангажа, Н·м·с (ось x: I=14, 2·I·ω при K=9600)
        const double PITCH_TMAX = 6000;
        const double AIR_PITCH = 60;  // тангаж в воздухе (трюки), Н·м
        const double AIR_ROLL = 45;   // крен в воздухе (вип), Н·м
        const double AIR_YAW = 25;    // рыскание в воздухе: физический доворот
                                      // курсом на полёте (ТЗ п.5: pitch/yaw),
                                      // раньше курс в воздухе не крутился —
                                      // приземление боком срывало в tilt
        const double WBASE = 0.74;    // база 1.48 м: эндуро 1.45-1.50 (ТЗ)
        // Т2: плавучесть. Выталкивающая сила mass*9.8*BUOY_K при полной
        // погрузке (depth >= BUOY_H); тяга гребка под водой; линейное
        // затухание скорости в воде. Было (Ф1): 1.3 и depth/1.0 от оси-0.35 —
        // на мелях байк не всплывал и ехал по дну озера как по земле
        const double BUOY_K = 2.2;        // доля mg выталкивающей силы на полной загрузке
        const double BUOY_H = 1.2;        // глубина, при которой сила достигает предела, м
        const double PADDLE_N = 300;      // тяга гребка под водой, Н
        const double WATER_DAMP = 1.2;    // линейное затухание скорости в воде, 1/с

        double steerSm;
        double prevYaw;               // курс предыдущего шага: ω для наклона в повороте
        bool driftWas;                // фронт срыва сцепления: звук сноса один раз
        bool prevAir;
        double lastVy;
        bool bootLogged;
        // двигатель: дроссель (сглаженный газ), обороты, передача, нейтраль.
        // moment-кривая и КПП — нативные: бот/задачи читают только Sim.bike,
        // сюда ничего извне не заходит
        double throttle;
        double rpm = 900;
        int gear = 1;
        bool neutral;
        // мотор для звука (VmxAudio): нота — по оборотам (подъём по передаче и
        // сброс на переключении), отсечка — по cut
        public bool Limiter;
        public double Rpm { get { return rpm; } }
        public double Throttle { get { return throttle; } }
        public int Gear { get { return gear; } }
        double landDampT;             // 0.25 с после приземления: доп. отбой
        double waterT;                // секунды в глубокой воде без скорости
        double hitDbgT;               // таймер DIAG-лога лучей подвески
        bool prevInWater;
        double longF;                 // продольная сила этого шага (circle трения)
        // публичные для оверлея/телеметрии (итерация 7)
        public double dbgRpm, dbgGear, dbgSlip, dbgTravelF, dbgTravelR;
        // итер. 5: телеметрия для dbg-панели HUD
        public int dbgSurf = -1;
        public bool dbgGrounded;
        public double dbgLongF, dbgSuspFF, dbgSuspRF, dbgRoll, dbgPitch;
        public bool gF, gR;           // касания лучей в этом шаге
        // Ф1: ход подвески в этом шаге (перед/зад) — визуал просядет на кочках
        public double suspCompF, suspCompR;
        int snapN; double snapLastT = -9;   // счётчик страховки от провала

        public static GameObject BuildRig(Transform root)
        {
            GameObject go = new GameObject("bikeRig");
            go.transform.SetParent(root, false);
            // слой 31: собственный коллайдер рига выпадает из лучей подвески
            // (в полёте кувырка лучи били в капсулу и давали launch в воздухе)
            go.layer = 31;
            VmxVehicle v = go.AddComponent<VmxVehicle>();
            Inst = v;
            v.rb = go.AddComponent<Rigidbody>();
            // масса байка+райдера 185 кг (ТЗ 170-200); COM ниже оси колёс
            // (ось ≈0.5 м ниже rig origin): крутящий момент газа и крен
            // не запрокидывают риг так, как при COM над осью
            v.rb.mass = 185;
            v.rb.centerOfMass = new Vector3(0, -0.52f, 0);   // ниже оси колёс
            // инерционный тензор задан явно: риг без коллайдера, Unity берёт
            // его из пустого bounds — спин в воздухе не был связан с массой.
            // roll/yaw/pitch для габарита ~1.5×1.6×0.8 м при 185 кг
            v.rb.inertiaTensor = new Vector3(14f, 45f, 39f);
            v.rb.inertiaTensorRotation = Quaternion.identity;
            v.rb.angularDamping = 1.5f;
            // интерполяция: физика 100 Гц, рендер 60 — визуал не дёргается
            v.rb.interpolation = RigidbodyInterpolation.Interpolate;
            v.rb.collisionDetectionMode = CollisionDetectionMode.Continuous;
            v.rb.maxAngularVelocity = 14;
            // коллайдер шасси+райдер (коррекция 19.12, п.3): без него риг шёл
            // сквозь пропсы и скалы — столкновения были только аналитическим
            // кольцом у деревьев. Капсула низом на 0.35 м над землёй в покое:
            // подвеска жмётся отдельно, корпус бьётся о препятствия по-настоящему
            CapsuleCollider cc = go.AddComponent<CapsuleCollider>();
            cc.height = 1.3f;
            cc.radius = 0.32f;
            cc.center = new Vector3(0, 0.15f, 0);
            return go;
        }

        // телепорт (спавн, респаун, портаж обратно): позиция+курс, скорости в ноль
        public void Place(double x, double z, double yaw)
        {
            double gh = World.HAt(x, z);
            rb.position = new Vector3((float)x, (float)(gh + REST + 0.05), (float)z);
            rb.rotation = Quaternion.Euler(0, (float)(yaw * 180 / Math.PI), 0);
            rb.velocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            rb.isKinematic = Sim.bike.onFoot;
            steerSm = 0;
            prevAir = false;
            Sim.bike.whAng = 0; Sim.bike.whVel = 0; Sim.bike.wShift = 0;
            Sim.bike.drift = 0; Sim.bike.suspV = 0; Sim.bike.prevSpd = 0; Sim.bike.aLong = 0;
            Sim.bike.loadF = 0.45; Sim.bike.loadR = 0.55;
            SyncBike();
            prevYaw = Sim.bike.yaw;   // после телепорта курса дельты нет — спайка ω не лезет
        }

        public void DampSpeed(double f) { rb.velocity = new Vector3(rb.velocity.x * (float)f, rb.velocity.y, rb.velocity.z * (float)f); }
        public void KickBack(double v)
        {
            double fx = Math.Sin(Sim.bike.yaw), fz = Math.Cos(Sim.bike.yaw);
            rb.velocity = new Vector3((float)(fx * -v), rb.velocity.y, (float)(fz * -v));
        }
        public void PushTo(double x, double z)
        {
            rb.position = new Vector3((float)x, rb.position.y, (float)z);
        }

        void FixedUpdate()
        {
            Bike b = Sim.bike;
            if (Sim.state != "play") { SyncBike(); return; }
            double dt = Time.fixedDeltaTime;
            if (b.onFoot) { WalkStep(b, dt); SyncBike(); return; }
            if (rb.isKinematic) rb.isKinematic = false;

            bool gas = Sim.CurGas(), brake = Sim.CurBrake();
            double steer = Sim.CurSteer(), lean = Sim.CurLean();
            // клавиши дискретны: руль сглаживаем, тап даёт подруливание,
            // удержание — плавный доворот
            steerSm += (steer - steerSm) * Math.Min(1, dt * 10);
            if (b.crashT > 0) { gas = false; brake = false; steerSm = 0; }

            Vector3 up = rb.transform.up, fwd = rb.transform.forward, right = rb.transform.right;
            // ---- подвеска (коррекция 19.12, п.2): лучи в точках колёс вдоль
            // -chassisUp, а не world-down. Свой риг исключён из лучей маской
            // (слой 31); длина = покой + ход + запас. Контакт+нормаль+класс —
            // на каждое колесо ----
            // Начало луча — выше центра рига (иначе на каменных уступах, где
            // гранёный коллайдер до 0.6 м выше HAt, начало уходило ПОД вершину
            // уступа, луч промахивался и байк проваливался — 19 SNAP в
            // smoke-ph2). Точка приложения силы — ниже ЦМ (плечо клевка)
            Vector3 oF = rb.position + fwd * (float)WBASE + up * (float)ORIGIN_UP;
            Vector3 oR = rb.position - fwd * (float)WBASE + up * (float)ORIGIN_UP;
            Vector3 aF = rb.position + fwd * (float)WBASE - up * (float)ANCHOR;
            Vector3 aR = rb.position - fwd * (float)WBASE - up * (float)ANCHOR;
            const int GROUND_MASK = ~(1 << 31); // слой 31 = сам риг (капсула)
            // направление лучей — вдоль сглаженной нормали рельефа (gSusp), а не
            // вдоль -up рига: наклонённый к склону луч скользит вдоль поверхности
            // и не доходит до земли за RAYLEN (курва/крен/крутой склон) —
            // подвеска глохла «на ровном месте» (smoke 178/179: склон 43° у
            // -52,511, оба луча мимо при риге на грунте). Нормальный луч либо
            // попадает, либо начало под землёй — однозначно
            Vector3 upS = SuspNormal(rb.position);
            gF = Physics.Raycast(oF, -upS, out RaycastHit hf, (float)RAYLEN, GROUND_MASK);
            gR = Physics.Raycast(oR, -upS, out RaycastHit hr, (float)RAYLEN, GROUND_MASK);
            // DIAG (smoke 179): лучи мимо, а риг низко — куда смотрит риг и где
            // начала лучей относительно грунта (раз в 0.1 с)
            if (!gF && !gR && rb.position.y - World.HAt(rb.position.x, rb.position.z) < 1.3 && hitDbgT <= 0)
            {
                hitDbgT = 0.1;
                Vector3 fwD = rb.transform.forward, upD = rb.transform.up, rtD = rb.transform.right;
                // куда смотрит нормаль подвески и что стоит под началами лучей
                // (луч вниз 8 м): меш ниже HAt, дыра или наклонная нормаль —
                // видно сразу (в smoke 181 лучи из 1.3 м над HAt падали мимо)
                RaycastHit dnFh, dnRh;
                bool hasF = Physics.Raycast(oF, Vector3.down, out dnFh, 8f, GROUND_MASK);
                bool hasR = Physics.Raycast(oR, Vector3.down, out dnRh, 8f, GROUND_MASK);
                Debug.Log("MISS pitch=" + (Math.Asin(M.Clamp((double)-fwD.y, -1, 1)) * 57.2958).ToString("F0") +
                          " roll=" + (Math.Asin(M.Clamp((double)rtD.y, -1, 1)) * 57.2958).ToString("F0") +
                          " upy=" + upD.y.ToString("F2") +
                          " oFg=" + (oF.y - World.HAt(oF.x, oF.z)).ToString("F2") +
                          " oRg=" + (oR.y - World.HAt(oR.x, oR.z)).ToString("F2") +
                          " wh=" + b.whAng.ToString("F2") + " rbGh=" + (rb.position.y - World.HAt(rb.position.x, rb.position.z)).ToString("F2") +
                          " dir=" + upS.x.ToString("F2") + "," + upS.y.ToString("F2") + "," + upS.z.ToString("F2") +
                          " downF=" + (hasF ? (oF.y - dnFh.point.y).ToString("F2") : "-") +
                          " downR=" + (hasR ? (oR.y - dnRh.point.y).ToString("F2") : "-") +
                          " vY=" + rb.velocity.y.ToString("F2"));
            }
            // Запасной луч world-down, если -chassisUp ушёл вбок при крене:
            // в smoke-ph2c байк на полном руле кренится, лучи промахиваются,
            // подвеска глохнет (air=True при 0.3 м над землёй), капсула падает
            // на грань-меш и выплёвывает (vY +5.9, затем 30 с trampolining
            // до 13 м). Запасной луч держит контакт при крене до 90°
            if (!gF) gF = Physics.Raycast(oF, Vector3.down, out hf, (float)RAYLEN, GROUND_MASK);
            if (!gR)
            {
                RaycastHit hr2;
                gR = Physics.Raycast(oR, Vector3.down, out hr2, (float)RAYLEN, GROUND_MASK);
                if (gR) hr = hr2;
            }
            // дистанции начало→гладкая поверхность: ход считается по World.HAt,
            // а не по сырой дистанции луча (гранёный меш стоит выше HAt —
            // smoke-ph1d: RAYF d=1.11 в покое давал comp 0.17 и launch)
            double dF = gF ? SuspDist(hf, oF) : 99;
            double dR = gR ? SuspDist(hr, oR) : 99;
            bool ctF = gF && dF < LREST_F + GMARG;
            bool ctR = gR && dR < LREST_R + GMARG;
            // DIAG итер.2: во что лучи попадают и на какой дистанции (раз в 0.5 с)
            hitDbgT -= dt;
            if (hitDbgT <= 0 && (gF || gR))
            {
                hitDbgT = 0.5;
                // DIAG итер.4 («мопед в воздухе»): где именно опора. d — до
                // гладкой HAt; hy — сырой хит коллайдера (равен ли HAt в точке);
                // h±074 — HAt под колёсами против gh под центром: если h±074
                // выше gh, байк стоит на буграх, мостя впадину, и yOff=0.8 —
                // метрика центра, а не провал подвески
                Debug.Log("RAYF d=" + (gF ? dF.ToString("F2") + " " + hf.collider.name : "-") +
                          " RAYR d=" + (gR ? dR.ToString("F2") + " " + hr.collider.name : "-") +
                          " rbY=" + rb.position.y.ToString("F2") +
                          " gh=" + World.HAt(rb.position.x, rb.position.z).ToString("F2") +
                          " rawF=" + (gF ? hf.distance.ToString("F2") : "-") +
                          " hy=" + (gF ? hf.point.y.ToString("F2") : "-") +
                          " ha=" + (gF ? World.HAt(hf.point.x, hf.point.z).ToString("F2") : "-") +
                          " hRy=" + (gR ? hr.point.y.ToString("F2") : "-") +
                          " hRa=" + (gR ? World.HAt(hr.point.x, hr.point.z).ToString("F2") : "-") +
                          " hF74=" + World.HAt(rb.position.x + fwd.x * WBASE, rb.position.z + fwd.z * WBASE).ToString("F2") +
                          " hR74=" + World.HAt(rb.position.x - fwd.x * WBASE, rb.position.z - fwd.z * WBASE).ToString("F2"));
                // DIAG итер.5 («мопед в воздухе», плоские окна): d короче
                // вертикального зазора — значит нормаль наклонена или хит
                // уехал от точки луча. Печатаем саму нормаль подвески
                // (gSusp), вертикаль org→HAt(hit) и снос хита от oF
                if (gF)
                {
                    V2 gg = gSusp(hf.point);
                    Vector3 nn = new Vector3((float)-gg.x, 1f, (float)-gg.z).normalized;
                    double vgap = oF.y - World.HAt(hf.point.x, hf.point.z);
                    float hoff = (float)System.Math.Sqrt((oF.x - hf.point.x) * (oF.x - hf.point.x) +
                                                         (oF.z - hf.point.z) * (oF.z - hf.point.z));
                    Debug.Log("DIAG ny=" + nn.y.ToString("F2") + " gx=" + gg.x.ToString("F2") +
                              " gz=" + gg.z.ToString("F2") + " vgap=" + vgap.ToString("F2") +
                              " hoff=" + hoff.ToString("F2") + " pitch=" +
                              (System.Math.Asin(System.Math.Clamp(-rb.transform.forward.y, -1, 1)) * 57.2958).ToString("F0") +
                              " roll=" + (System.Math.Asin(System.Math.Clamp(rb.transform.right.y, -1, 1)) * 57.2958).ToString("F0") +
                              // итер.6: oF.y против rb.y — из чего складывается
                              // начало луча (up/fwd компоненты), rb.position vs
                              // rb.transform.position (интерполяция ригидбади)
                              " ofY=" + oF.y.ToString("F2") + " rbY=" + rb.position.y.ToString("F2") +
                              " upy=" + up.y.ToString("F2") + " fwY=" + fwd.y.ToString("F2") +
                              " trY=" + rb.transform.position.y.ToString("F2"));
                }
            }
            // «на земле» — только в пределах покоя+запаса: прыжок выше считается
            // полётом для трюков (ранее порог 1.5 м при покое 1.27 — тот же смысл)
            bool grounded = ctF || ctR;
            landDampT = Math.Max(0, landDampT - dt);
            double vnF = ctF ? ApplySusp(hf, aF, dF, true) : 0;
            double vnR = ctR ? ApplySusp(hr, aR, dR, false) : 0;
            // Ф1: в воздухе хода нет — визуал подвески возвращается
            if (!ctF) suspCompF = 0;
            if (!ctR) suspCompR = 0;
            // C3: скорость удара подвески — мелкая тряска камеры; в воздухе
            // только затухает
            double suspImp = Math.Max(Math.Abs(vnF), Math.Abs(vnR));
            b.suspV = Math.Max(b.suspV * Math.Max(0, 1 - dt * 5), grounded ? suspImp : 0);
            // страховка от погружения: грубый меш-коллайдер в низинах выше
            // World.HAt, и установка не должна проваливаться в него
            if (grounded)
            {
                float topY = gF ? hf.point.y : hr.point.y;
                if (gR && hr.point.y > topY) topY = hr.point.y;
                if (rb.position.y < topY + 0.15f)
                {
                    // диагностика «врезаюсь в невидимое»: сильный сноп —
                    // телепорт вверх, это удар; пишем в лог с координатой
                    float dy = topY + 0.15f - rb.position.y;
                    // порог 0.5 м (коррекция 19.12): на новой массе/подвеске
                    // короткие снопы — норма контакта с гранями меша, ругаться
                    // только на серьёзные погружения
                    if (dy > 0.5f)
                        Debug.Log("SNAP dy=" + dy.ToString("F2") + " at " +
                                  rb.position.x.ToString("F0") + "," + rb.position.z.ToString("F0"));
                    Vector3 p = rb.position;
                    p.y = topY + 0.15f;
                    rb.position = p;
                    Vector3 vv = rb.velocity;
                    if (vv.y < 0) { vv.y = 0; rb.velocity = vv; }
                }
            }

            // Класс покрытия — по колесу контакта (зад приоритетно: он тянет),
            // а не по центру рига: на границе песка и грунта колёса видят
            // разные классы (коррекция 19.12, п.2 — контакт+класс на колесо)
            int surf = gR ? World.SurfaceIdx(hr.point.x, hr.point.z)
                     : gF ? World.SurfaceIdx(hf.point.x, hf.point.z)
                     : World.SurfaceIdx(rb.position.x, rb.position.z);
            double grip = World.SURF_GRIP[surf];
            double drag = World.SURF_DRAG[surf];
            double gh = World.HAt(rb.position.x, rb.position.z);
            // страховка от провала сквозь рельеф (smoke 178): капсула низом на
            // 0.50 м ниже центра рига, в предельном сжатии центр не ниже ~0.45
            // над грунтом. Центр ниже грунта+0.35 — туннель (меш выпускает
            // форму, проникшую глубже радиуса), лучи подвески при этом мимо.
            // Возвращаем на полку покоя и гасим ход — как удар, а не полёт
            // под картой (было: rbY 39 → −12, air=True, vY −24)
            if (rb.position.y < gh + 0.35)
            {
                float dyT = (float)(gh + REST + 0.07 - rb.position.y);
                Vector3 pT = rb.position;
                pT.y = (float)(gh + REST + 0.07);
                rb.position = pT;
                Vector3 vT2 = rb.velocity;
                vT2.y = Math.Max(0f, vT2.y) * 0.3f;
                vT2.x *= 0.35f; vT2.z *= 0.35f;
                rb.velocity = vT2;
                rb.angularVelocity = Vector3.zero;
                if (b.crashT <= 0)
                {
                    b.crashT = 0.6; Sim.AddDamage(0.03);
                    Sim.shake = Math.Min(1, Sim.shake + 0.4); Sim.Sfx("crash");
                }
                Debug.Log("SNAP tunnel dy=" + dyT.ToString("F2") + " at " + rb.position.x.ToString("F0") + "," + rb.position.z.ToString("F0"));
                // ориентация — в плоскость склона: риг мог лежать на спине/боку,
                // с лучами под землёй он тут же тонул снова (smoke 179: 68 срабатываний подряд)
                {
                    Vector3 fW = Vector3.ProjectOnPlane(rb.transform.forward, Vector3.up);
                    if (fW.sqrMagnitude < 1e-6f) fW = Vector3.forward;
                    V2 gW2 = World.GradAt(rb.position.x, rb.position.z);
                    Vector3 nW = new Vector3((float)-gW2.x, 1f, (float)-gW2.z).normalized;
                    Vector3 fT = Vector3.ProjectOnPlane(fW.normalized, nW);
                    if (fT.sqrMagnitude > 1e-6f) rb.rotation = Quaternion.LookRotation(fT.normalized, nW);
                }
                // повторяется — удержать не выходит: возрождение на чекпоинте
                if (Time.fixedTime - snapLastT > 1.0) snapN = 0;
                snapLastT = Time.fixedTime;
                if (++snapN >= 5)
                {
                    snapN = 0;
                    Sim.Respawn("ПРОВАЛИЛСЯ");
                    return;
                }
            }
            bool inWater = gh < World.SEA;
            double health = 1 - 0.4 * b.damage;
            // вода: был коэффициент 0.5 и +0.8drag — байк полз 0.6 м/с и не
            // выезжал из озера; 0.75 и +0.35 — вода тормозит, но не парализует
            double maxSpd = Sim.SPEED_MAX0 * health * (inWater ? 0.75 : 1);
            double spd = Vector3.Dot(rb.velocity, fwd);
            // ---- двигатель: дроссель, обороты, КПП, отсечка, engine braking.
            // Дроссель —[first-order lag], газ не прыгает из 0 в полную тягу
            // мгновенно: подхват есть, «телепорта» нет
            double gasIn = gas ? 1 : 0;
            throttle += (gasIn - throttle) * Math.Min(1, dt * (gasIn > throttle ? 7 : 11));
            double spdAbsE = Math.Abs(spd);
            double wheelRpm = spdAbsE / (2 * Math.PI * WHEEL_R) * 60;
            if (grounded && spdAbsE < 0.35 && brake) neutral = true;  // стоя с тормозом — нейтраль
            // газ сразу выводит из нейтрали: прежее условие spd>0.5 давало
            // deadlock — в нейтрали тяги нет (grR=0), скорость 0, condition
            // никогда не выполняется, байк стоит на газе (rpm 900+3500,
            // smoke-ph3: 110 с на месте в конце заезда)
            if (gas) neutral = false;
            double grR = neutral ? 0 : GEARS[(int)M.Clamp((double)gear, 1, GEARS.Length) - 1];
            rpm = neutral ? 900 + throttle * 3500 : Math.Max(900, wheelRpm * grR);
            bool cut = rpm >= RLM - 60;
            Limiter = cut;
            if (rpm > RLM) rpm = RLM;
            if (!neutral && grounded)
            {
                // КПП автомат: вверх на 9200, вниз на 4200
                if (rpm > 9200 && gear < GEARS.Length) gear++;
                else if (rpm < 4200 && gear > 1) gear--;
            }
            longF = 0;
            double engF = 0;
            if (!neutral)
            {
                double tqE = TorqueAt(rpm) * throttle * health;
                if (cut) tqE *= 0.2;                 // отсечка: срез, не полка
                engF = tqE * grR / WHEEL_R;           // сила на колесе, Н
            }
            // engine braking с taper по оборотам (коррекция 19.12): на низах
            // и холостых не включается — не дёргает и не глушит; пик 3-6k
            if (throttle < 0.12 && !neutral && grounded && spdAbsE > 0.8)
                engF -= TorqueAt(rpm) * 0.30 * M.Clamp((rpm - 1500) / 3000, 0, 1) * grR / WHEEL_R * 0.5;
            // реверс/толкание на низкой скорости: тормоз на месте толкает назад
            double revF = (grounded && brake && spdAbsE < 0.4 && !neutral) ? -420 : 0;
            // Б2: частицы — пыль/роост из-под колеса, брызги, дым краша.
            // Точка контакта = конец луча подвески (hf/hr выше)
            VmxParticles.RoostStep(grounded && !inWater && (gR || gF),
                gR ? hr.point : hf.point, fwd, spd, surf, b.slip, dt);
            VmxParticles.SplashStep(inWater, rb.position, spd, dt);
            VmxParticles.SmokeStep(b.crashT > 0, rb.position, dt);
            // ---- хард-эндуро градиенты: уклон по курсу и по правому борту
            // (боковой склон толкает байк вниз скатом — баланс держат Q/E) ----
            V2 gr = World.GradAt(rb.position.x, rb.position.z);
            double fx0 = fwd.x, fz0 = fwd.z;
            double fl = Math.Sqrt(fx0 * fx0 + fz0 * fz0); if (fl < 1e-6) fl = 1;
            fx0 /= fl; fz0 /= fl;
            double rx0 = right.x, rz0 = right.z;
            double rl = Math.Sqrt(rx0 * rx0 + rz0 * rz0); if (rl < 1e-6) rl = 1;
            rx0 /= rl; rz0 /= rl;
            double slF = gr.x * fx0 + gr.z * fz0;
            double latG = gr.x * rx0 + gr.z * rz0;

            // ---- C2: продольный перенос веса. Под газом зад приседает и
            // получает больше сцепления, под тормозом нос — перед разгружается
            // на спуске и срывается раньше. Визуал подвески (comp) уже даёт
            // тангаж рамы; здесь — только пределы тяги и washout ----
            double aLong = M.Clamp((spd - b.prevSpd) / Math.Max(dt, 1e-4), -12, 12);
            b.prevSpd = spd;
            b.aLong += (aLong - b.aLong) * Math.Min(1, dt * 8);
            // доля веса: ΔN/W = a·h_cg/(WBASE·g), h_cg 0.6 м (ЦМ ниже оси
            // на 0.3, колёсная база 0.8); статика 0.55/0.45 — зад гружёнен
            double shift = M.Clamp(b.aLong * 0.6 / (WBASE * 9.8), -0.35, 0.35);
            b.loadR = M.Clamp(0.55 + shift, 0.15, 0.95);
            b.loadF = M.Clamp(0.45 - shift, 0.05, 0.85);

            // ---- тяга и тормоз: сила по курсу в ЦМ. В контактных точках
            // плечи давали тангаж-кувырок при старте (замер sign1) ----
            b.slip = 0;
            double bury = 0;
            if (grounded)
            {
                if (gas && b.crashT <= 0 && !neutral)
                {
                    // тяга из двигателя (обороты/передача/дроссель), а не
                    // константа
                    double tq = engF;
                    double maxTrac = grip * rb.mass * 9.8 * M.Clamp(1 - Math.Max(0, slF) * 0.35, 0.25, 1)
                                   * M.Clamp(0.35 + 1.2 * b.loadR, 0.35, 1.25);
                    // Slip-кривая шины (итер.3): за пределом сцепления колесо
                    // буксует; s — доля избыточного момента (1 − Fпредел/Fмомент,
                    // не насыщается: на первой передаче тratio~2.7 даёт s~0.63,
                    // прежняя (t−1)·1.5 насыщалась в 1.0 и душила тягу всегда —
                    // drill1: 11.1 с до 50 км/ч при гейте 8). Сила имеет пик
                    // +5% на входе в предел и падает до −30% на полном срыве
                    double tRatio = tq / (maxTrac + 1e-3);
                    double s = M.Clamp(1 - 1 / tRatio, 0, 0.9);
                    b.slip = s;
                    double curve = tRatio <= 1 ? 1 : 1.05 - 0.35 * s;
                    double tqOut = Math.Min(tq, maxTrac * curve);
                    // рыхлый песок (коррекция 19.12, п.8): колесо зарывается —
                    // тяга режется дополнительно (1 − 0.35·slip)
                    if (surf == 1 && s > 0.05) tqOut *= 1 - 0.35 * s;
                    if (surf == 1 && s > 0.15) bury = 0.45 * M.Clamp(s, 0, 0.5);
                    longF = tqOut;
                    // риг в курве не поворачивается — тяга всегда по плоскости
                    // склона (fwd лежит в ней)
                    Vector3 driveDir = fwd;
                    // Тяга — в якоре заднего колеса (ниже ЦМ на 0.55): плечо
                    // даёт подсладку зада и клёвок на тяге, как на настоящем
                    // байке (ранее — в ЦМ без тангажа; sign1 мерил куворок на
                    // launching-подвеске, теперь подвеска стабильна)
                    rb.AddForceAtPosition(driveDir * (float)tqOut, aR);
                }
                if (brake && revF != 0)
                {
                    // реверс/толкание на месте: тормоз на нуле скорости толкает назад
                    rb.AddForce(fwd * (float)revF);
                }
                else if (brake)
                {
                    Vector3 hv = rb.velocity; hv.y = 0;
                    double sl = hv.magnitude;
                    if (sl > 0.2)
                    {
                        // 60/40 перед/зад + lockup по сцеплению каждого колеса
                        // (коррекция 19.12, п.6): без распределения зад (меньшая
                        // нагрузка) блокировался мгновенно. Заблокированное
                        // колесо скользит на 75% предела — пульсация без ABS
                        Vector3 bdir = -hv / (float)sl;
                        double capF = grip * b.loadF * rb.mass * 9.8 * 0.95;
                        double capR = grip * b.loadR * rb.mass * 9.8 * 0.95;
                        // в курве переднее колесо в воздухе — переднего тормоза нет
                        double fbF = BRK * 0.6 * M.Clamp(1 - b.whAng / 0.3, 0, 1), fbR = BRK * 0.4;
                        if (fbF > capF) { fbF = capF * 0.75; b.slip = Math.Max(b.slip, 0.7); }
                        if (fbR > capR) { fbR = capR * 0.75; b.slip = Math.Max(b.slip, 0.6); }
                        longF = fbF + fbR;
                        rb.AddForceAtPosition(bdir * (float)fbF, aF);
                        rb.AddForceAtPosition(bdir * (float)fbR, aR);
                    }
                }
                // боковое сцепление: демпфер скользка вбок с пределом по
                // покрытию (MU_LAT) и кругом трения — продольная сила, уже
                // потраченная на тягу/тормоз, съедает боковой запас
                // Боковая сила вдоль ГОРИЗОНТАЛЬНОГО right: transform.right
                // наклонён креном, при 40° крена сила давила байк вбок-вниз и
                // скольжение записывалось с ошибкой («боком в дрифте»)
                Vector3 rh = Vector3.ProjectOnPlane(right, Vector3.up);
                if (rh.sqrMagnitude < 1e-6f) rh = Vector3.right;
                rh.Normalize();
                double lat = Vector3.Dot(rb.velocity, rh);
                double fzTot = rb.mass * 9.8;
                // Прежний запас 1.2 при тяге под газом (круг трения съедает
                // боковой до sqrt(0.08)) оставлял скольжение долей метра в
                // секунду на секунду — байк раскрывался поперёк курса
                double maxLat = World.MU_LAT[surf] * fzTot * 1.8;
                double longUse = M.Clamp(Math.Abs(longF) / (World.SURF_GRIP[surf] * fzTot + 1e-3), 0, 1);
                maxLat *= Math.Sqrt(M.Clamp(1 - longUse * longUse, 0.08, 1));
                double fLat = lat * rb.mass * LATK;
                bool overGrip = Math.Abs(fLat) >= maxLat - 1e-6 && Math.Abs(lat) > 0.6;
                fLat = M.Clamp(fLat, -maxLat, maxLat);
                rb.AddForce(-rh * (float)fLat);
                // drift для камеры/звука: превышение сцепления, сглаженное
                b.drift += ((overGrip ? 1 : 0) - b.drift) * Math.Min(1, dt * 5);
                if (overGrip && !driftWas) Sim.Sfx("drift");
                driftWas = overGrip;
            }
            // итер. 5: телеметрия для dbg-панели HUD (ТЗ п.7)
            dbgSurf = surf; dbgGrounded = grounded; dbgLongF = longF;
            Vector3 dbgF = rb.transform.forward, dbgRt = rb.transform.right;
            dbgPitch = Math.Asin(M.Clamp((double)dbgF.y, -1, 1)) * 180 / Math.PI;
            dbgRoll = Math.Asin(M.Clamp((double)dbgRt.y, -1, 1)) * 180 / Math.PI;
            // глохнет только на серьёзном уклоне (0.55 = порог портажа бота):
            // на 0.45 бот запинался в STALL-цикл, не включая портаж
            if (grounded && gas && b.crashT <= 0 && slF > 0.55 && Math.Abs(spd) < 1.2) b.bogT += dt;
            else b.bogT = 0;
            if (b.bogT > 1.4)
            {
                b.bogT = 0; b.crashT = 0.9; Sim.AddDamage(0.02);
                Sim.shake = Math.Min(1, Sim.shake + 0.3); Sim.Sfx("crash");
                Sim.Log("STALL sl=" + slF.ToString("F2"));
                Debug.Log("HIT stall sl=" + slF.ToString("F2") + " at " + b.x.ToString("F0") + "," + b.z.ToString("F0"));
            }
            // баланс бокового склона: градиент кренит байк в низ ската, Q/E
            // держат; не удержали — падение на бок (мягкое: crashT, чекпоинт жив)
            if (grounded && !prevAir && b.crashT <= 0)
            {
                // Настоящая мёртвая зона: слабый склон (|latG|<0.35) баланс НЕ
                // копил. Было Sign(latG)*(|latG|-0.35)*0.9 — на слабом склоне
                // множитель (|latG|-0.35) отрицательный, и Sign давал обратный
                // знак: толчок до +0.29/сек, байк падал на любой волнистой
                // земле — «врезаюсь в невидимое»: в логе 7/7 HIT tilt при
                // lat=-0.03..-0.09. На слабых склонах баланс теперь ещё и
                // стекает к нулю, а копится только на крутом склоне >0.35
                double push = Math.Sign(latG) * Math.Max(0, Math.Abs(latG) - 0.35) * 0.9;
                b.balance += dt * (push - lean * 1.4);
                if (Math.Abs(latG) < 0.35) b.balance *= Math.Max(0, 1 - dt * 1.5);
                b.balance = M.Clamp(b.balance, -1.4, 1.4);
                if (Math.Abs(b.balance) > 1)
                {
                    b.balance = 0; b.crashT = 1.3; Sim.AddDamage(0.06);
                    Sim.shake = Math.Min(1, Sim.shake + 0.5); Sim.Sfx("crash");
                    Sim.Log("TILT lat=" + latG.ToString("F2"));
                    Debug.Log("HIT tilt lat=" + latG.ToString("F2") + " at " + b.x.ToString("F0") + "," + b.z.ToString("F0"));
                }
            }
            else b.balance *= Math.Max(0, 1 - dt * 2);
            // срыв передней на крутом спуске без тормоза: боковой кик + падение.
            // Порог по загрузке передней (C2): разгруженный перед срывается
            // раньше (крутяк/вес назад), загруженный — держит
            double washSl = -(0.85 + (b.loadF - 0.45) * 0.6);
            if (grounded && !brake && slF < washSl && spd > 8) b.washT += dt;
            else b.washT = Math.Max(0, b.washT - dt * 1.5);
            if (b.washT > 0.7)
            {
                b.washT = 0; b.crashT = 1.0; Sim.AddDamage(0.04);
                rb.AddForce(right * (float)(2.5 * rb.mass * (latG >= 0 ? 1 : -1)));
                Sim.shake = Math.Min(1, Sim.shake + 0.4); Sim.Sfx("crash");
                Sim.Log("WASHOUT sl=" + slF.ToString("F2"));
                Debug.Log("HIT washout veh sl=" + slF.ToString("F2") + " at " + b.x.ToString("F0") + "," + b.z.ToString("F0"));
            }
            // ритм камней: бугристость грунта впереди — отклонение от линейного
            // наклона (на ровном склоне dev≈0: первый замер считал наклон и
            // душил скорость до 4 м/с на любом подъёме), сопротивление и
            // микро-подскок вместо отскока подвески
            double rough = 0;
            if (grounded)
            {
                double h1 = World.HAt(rb.position.x + fx0 * 2, rb.position.z + fz0 * 2);
                double h2 = World.HAt(rb.position.x + fx0 * 4, rb.position.z + fz0 * 4);
                double h3 = World.HAt(rb.position.x + fx0 * 6, rb.position.z + fz0 * 6);
                double trend = (h3 - h1) / 4;
                double dev = Math.Abs(h2 - (gh + trend * 2)) * 2
                           + (Math.Abs(h1 - (gh + trend)) + Math.Abs(h3 - (gh + trend * 3))) * 0.7;
                rough = M.Clamp(dev - 0.5, 0, 2);
                // C3: ритм камней идёт и в подвеску — часть бугристости
                // тратится на вертикальную силу (подбрасывание над кочками),
                // а не только в сопротивление
                if (rough > 0.01) rb.AddForce(Vector3.up * (float)(rough * rb.mass * 0.6));
                // микро-хоп убран: подбрасывал байк на бугристом грунте раз в
                // 1.2 с (hopT) — ощущалось как «спотыкания обо что-то
                // невидимое»; шероховатость теперь только в сопротивлении
                b.hopT = Math.Max(0, b.hopT - dt);
            }
            // сопротивление: покрытие, холостой выбег, вода, ритм камней,
            // зарывание в песок (0.45·slip·m·g — коррекция 19.12, п.8)
            double k = drag * Sim.DRAGK + (gas ? 0 : 1.3) + (inWater ? 0.35 : 0) + rough * 0.10;
            Vector3 hv2 = rb.velocity; hv2.y = 0;
            rb.AddForce(-hv2 * (float)(rb.mass * k));
            // зарывание в песок (коррекция 19.12, п.8): постоянная сила
            // 0.45·slip·m·g против движения — колесо захлёбывается, а не
            // скорость-пропорциональное торможение
            if (bury > 0)
            {
                double sm = hv2.magnitude;
                if (sm > 0.05)
                    rb.AddForce(-hv2 / (float)sm * (float)(bury * rb.mass * 9.8));
            }
            // ---- Т2: плавучесть. Если центр байка или точка контакта (конец
            // лучей подвески) ниже уреза воды World.SEA — выталкивающая сила
            // mass*9.8*2.2*clamp(depth/1.2,0,1) в точку центра масс. Под водой
            // колёса не гребут: тяга гребка ~300 Н вперёд вдоль fwd,
            // масштабируется газом; скорость в воде линейно затухает.
            // Подвеска на земле, краш-таймеры и бот не тронуты ----
            double depthC = World.SEA - rb.position.y;          // глубина центра
            double depth = depthC;
            if (ctF) depth = Math.Max(depth, World.SEA - hf.point.y);
            if (ctR) depth = Math.Max(depth, World.SEA - hr.point.y);
            // вход в воду: корпус гасит скорость рывком (коррекция 19.12:
            // вода — drag/buoyancy/респавн, не только μ 0.30)
            if (inWater && !prevInWater && Math.Abs(spd) > 4) rb.velocity *= 0.65f;
            prevInWater = inWater;
            // утопление: глубокая вода и нет скорости 8 с — респавн, а не
            // вечное ползание по дну
            if (depthC > 1.4 && Math.Abs(spd) < 1.5) waterT += dt;
            else waterT = Math.Max(0, waterT - dt * 2);
            if (waterT > 8) { waterT = 0; Sim.Respawn("УТОПЛЕН"); return; }
            if (depth > 0)
            {
                // выталкивающая сила — в точку центра масс (плечо крутящего
                // момента нулевое, тангаж не даёт)
                rb.AddForceAtPosition(
                    Vector3.up * (float)(rb.mass * 9.8 * BUOY_K * M.Clamp(depth / BUOY_H, 0, 1)),
                    rb.worldCenterOfMass);
                // на глубине (центр ниже уреза) — тяга гребка по газу; на
                // мелях, где центр над водой, работает колёсная тяга
                if (depthC > 0 && gas && b.crashT <= 0)
                    rb.AddForce(fwd * (float)PADDLE_N);
                // линейное затухание скорости в воде
                rb.velocity *= (float)Math.Max(0, 1 - dt * WATER_DAMP);
            }
            if (spd > maxSpd && b.whAng < 0.3)   // на курге fwd задран — срез не перенаправляем вверх
            {
                Vector3 v = rb.velocity;
                Vector3 latv = v - fwd * (float)spd;
                rb.velocity = fwd * (float)maxSpd + latv * 0.9f;
            }

            // ---- руль: yaw через момент, не MoveRotation (коррекция 19.12,
            // п.1): крен и тангаж остаются физической величиной; инерция и
            // подвеска могут проявляться. Leveling в нормаль террейна — слабый
            // assist ~2%/s (боковой склон ставит байк по скату), горизонтальное
            // выравнивание убрано: оно душило крен на скорости
            if (grounded && b.crashT <= 0)
            {
                // как в JS-прототипе (voxel-mx.html:1653): grip0 = |spd|/2.5
                // БЕЗ пола 0.35 — пол заставлял байк крутиться на месте при
                // нажатом руле. На месте курс не крутится; заехал — руль работает
                double grip0 = M.Clamp(Math.Abs(spd) / 2.5, 0, 1) * M.Clamp(1 - b.whAng / 0.5, 0.15, 1);
                double sign = spd >= 0 ? 1 : -1;
                // знак: момент вокруг +up даёт положительный yaw — тот же
                // direction, что у baseline MoveRotation Euler(0,+yawRate,0).
                // Прежний минус перевернул руль при переводе на момент (19.12
                // «коррекция п.1»): D крутил влево, игрок жаловался на инверсию
                // Целевая угловая скорость курса — кривая baseline (JS-прототип):
                // STEER_Y/(1+0.08·|v|), на скорости руль «короче». Открытый момент
                // без обратной связи давал установившиеся 0.57 рад/с на ЛЮБОЙ
                // скорости: на малой — тупые повороты, на большой — нос уходит
                // внутрь, а траектория не поспевает по сцеплению (едешь боком);
                // без руля курс никто не держал
                double yawT = steerSm * STEER_Y * grip0 * sign / (1 + Math.Abs(spd) * 0.08);
                // курсовая ошибка (скольжение): скорость правее носа → нос
                // доворачиваем к ней; нос левее пути (нос ушёл внутрь поворота)
                // → цель курса срезается. За пределами 8.6° нос не уходит
                // внутрь быстрее, чем траектория способна следовать
                Vector3 vh = Vector3.ProjectOnPlane(rb.velocity, Vector3.up);
                Vector3 fh2 = Vector3.ProjectOnPlane(fwd, Vector3.up);
                if (vh.sqrMagnitude > 4 && fh2.sqrMagnitude > 1e-6f)
                {
                    fh2.Normalize();
                    vh.Normalize();
                    double slip = Vector3.Angle(fh2, vh) * Math.PI / 180 *
                                  (Vector3.Dot(Vector3.Cross(fh2, vh), Vector3.up) >= 0 ? 1 : -1);
                    if (Math.Abs(slip) > 0.15) yawT += (slip - Math.Sign(slip) * 0.15) * 2.5;
                }
                // момент — замкнутый по угловой скорости (контур по ω вокруг
                // мировой вертикали): держит курс на цели, при отпускании руля
                // сам гасит рыскание — без руля мопед едет прямо
                double yawNow = Vector3.Dot(rb.angularVelocity, Vector3.up);
                double yawTq = M.Clamp((yawT - yawNow) * YAW_K, -YAW_TMAX, YAW_TMAX);
                rb.AddTorque(Vector3.up * (float)yawTq);
                // наклон Q/E на земле физически НЕ приложен. Прежний момент
                // шёл вокруг transform.right — это ось ТАНГАЖА (нос вниз при
                // lean>0), а не продольная: бот держал lean = руль и зарывал
                // нос на 32° в горку (smoke 177, pitch +24..+32 на подъёме).
                // На земле Q/E — баланс бокового склона (b.balance) и
                // визуальный наклон (leanVis); в воздухе — тангаж (ниже)
                // контур крена: риг держится по нормали террейна вокруг оси
                // «вперёд по склону». Лучи подвески идут вдоль -up — риг по
                // нормали лучит перпендикулярно грунту. Нормаль — сглаженная
                // (плечо 6 м, потолок 0.45): GradAt на ряби скачет и контур
                // бы хлестал риг. >0 крена = правый борт выше (лёг налево)
                {
                    V2 gnR = gSusp(rb.position);
                    Vector3 nrmR = new Vector3((float)-gnR.x, 1f, (float)-gnR.z).normalized;
                    Vector3 fFlatR = Vector3.ProjectOnPlane(fwd, nrmR);
                    if (fFlatR.sqrMagnitude > 1e-6f)
                    {
                        fFlatR.Normalize();
                        Vector3 rT = Vector3.Cross(nrmR, fFlatR);
                        double roll = Math.Atan2(Vector3.Dot(right, nrmR), Vector3.Dot(right, rT));
                        double rollW = Vector3.Dot(rb.angularVelocity, fFlatR);
                        double tqR = -(ROLL_K * roll + ROLL_D * rollW);
                        rb.AddTorque(fFlatR * (float)M.Clamp(tqR, -ROLL_TMAX, ROLL_TMAX));
                        // контур тангажа: риг держится в плоскости склона вокруг
                        // оси «правый борт по склону» (rT). Двумя пружинами он
                        // стоял, только пока оба луча в контакте: на гребне или
                        // в курве перед уходил из диапазона, и задняя пружина
                        // одна валила риг назад. Положительное вращение вокруг
                        // rT = нос вниз; K=9600 при I=14 → ω=26 рад/с, D=740 ≈
                        // 2·I·ω (критическое затухание); клевок под тормозом
                        // (~1.8 кН·м) остаётся — около 11°
                        double pitchP = Math.Asin(M.Clamp(Vector3.Dot(fwd, nrmR), -1f, 1f));
                        double pitchW = -Vector3.Dot(rb.angularVelocity, rT);
                        rb.AddTorque(rT * (float)M.Clamp(PITCH_K * pitchP + PITCH_D * pitchW, -PITCH_TMAX, PITCH_TMAX));
                    }
                }
            }
            // Анти-флип (фикс «мопед в воздухе», smoke 164): сила подвески
            // идёт вдоль аналитической нормали, а якор — вдоль up рига: когда
            // риг перевёрнут (up.y<0), якор оказывается ниже ЦМ, момент нулевой
            // и перевёрнутое состояние самоустойчиво — байк ехал задом наперёд
            // при yo=0.8 (DIAG upy=−0.9, тряска только визуальная).
            // Условие — наклон рига от нормали террейна, а не знак up.y:
            // лежа на боку (roll≈90–110°, DIAG roll=80 upy=−0.17) up.y около
            // нуля и прежний порог −0.2 не срабатывал — байк лежал боком и
            // «висел» (визуал upright на высоте бокового рига). При наклоне
            // >55° риг возвращается в upright быстрым слерпом к нормали
            // (на земле — 3/с, в воздухе — 0.7/с), вращение вокруг вертикали
            // гасится, чтобы не вертелось веретеном. 55° выше крена в повороте
            // (leanVis до ~49°), чтобы не душить честные наклонные
            V2 gnF = World.GradAt(rb.position.x, rb.position.z);
            Vector3 nrmF = new Vector3((float)-gnF.x, 1f, (float)-gnF.z).normalized;
            if (Vector3.Angle(rb.transform.up, nrmF) > 55f)
            {
                Vector3 fFlatF = Vector3.ProjectOnPlane(rb.transform.forward, nrmF);
                if (fFlatF.sqrMagnitude > 1e-6f)
                {
                    Quaternion qF = Quaternion.LookRotation(fFlatF.normalized, nrmF);
                    float flipK = grounded ? 3f : 0.7f;
                    rb.MoveRotation(Quaternion.Slerp(rb.rotation, qF, (float)Math.Min(1, dt * flipK)));
                }
                rb.angularVelocity *= (float)Math.Max(0, 1 - dt * 2);
            }
            // AV-кламп только по yaw: анти-флип и устойчивость курса; крен и
            // тангаж больше не душились (прежний lerp к pure-yaw убивал
            // наклон в повороте и честный клевок на кочках)
            {
                Vector3 av = rb.angularVelocity;
                Vector3 yawPart = up * Vector3.Dot(av, up);
                rb.angularVelocity = av - yawPart * (float)Math.Min(1, dt * 4);
            }

            // ---- курвы и перенос веса (просьба игрока: «в высокий подъем и
            // даешь много газа — мопед встаёт на заднее колесо; continue давить
            // газ — опрокинется назад»; ↑/↓ стрелки — вес вперёд/назад).
            // Баланс моментов вокруг контакта заднего колеса: крутящий момент
            // газа (растёт с крутизной подъёма и с весом назад, гасится весом
            // вперёд и тормозом) против гравитации. whAng — реальный тангаж:
            // применяется поворотом вокруг заднего колеса, переднее колесо
            // уходит из земли (gF=false), заднее остаётся. На пологом газ
            // момент меньше гравитации — курга не происходит, только в подъём ----
            double wIn = Sim.CurWeight();
            b.wShift += (wIn - b.wShift) * Math.Min(1, dt * 6);
            // перенос веса райдера: COM смещается вперёд/назад с клампом ±8 см
            // (коррекция 19.12) — вилли и разгрузка фронта становятся честными,
            // а не только множителем в whTorque
            rb.centerOfMass = new Vector3(0, -0.52f, (float)(M.Clamp(b.wShift, -1, 1) * 0.08));
            double whTorque = 0;
            if (grounded && gas && b.crashT <= 0)
            {
                double climbN = M.Clamp(slF / 0.6, 0, 1);   // высокий подъем: уклон 0.6 ≈ 31°
                double wBack = M.Clamp(-b.wShift, 0, 1);
                double wFore = M.Clamp(b.wShift, 0, 1);
                whTorque = 0.5 + 1.5 * climbN + 1.0 * wBack - 1.3 * wFore;
            }
            if (grounded && brake) whTorque -= 0.6;          // тормоз давит морду вниз
            double whGrav = 1.1 * Math.Cos(b.whAng) + 0.15; // гравитация: 1.25 при 0°, слабеет с ростом
            b.whVel += (whTorque - whGrav) * 1.8 * dt;
            b.whVel *= Math.Max(0, 1 - dt * 1.5);
            b.whAng += b.whVel * dt;
            if (b.whAng <= 0) { b.whAng = 0; if (b.whVel < 0) b.whVel = 0; }
            if (b.whAng > 1.4) b.whAng = 1.4;
            // опрокидывание назад: задрал выше ~60° под газом — мопед валится на спину
            if (b.whAng > 1.05 && b.crashT <= 0)
            {
                b.crashT = 1.5; Sim.AddDamage(0.07);
                b.whVel = Math.Max(b.whVel, 1.2);   // докручивает назад, газ уже срезан
                Sim.shake = Math.Min(1, Sim.shake + 0.5); Sim.Sfx("crash");
                Sim.Log("LOOP wh=" + b.whAng.ToString("F2"));
                Debug.Log("HIT loop wh=" + b.whAng.ToString("F2") + " at " + b.x.ToString("F0") + "," + b.z.ToString("F0"));
            }
            // Тангаж рига в курве НЕ поворачивается (smoke 181). Курва —
            // состояние (whAng) и визуальный тангаж модели вокруг заднего
            // колеса (VmxGame.UpdateBikeMesh); физика рига остаётся в
            // плоскости склона (контур тангажа — в блоке руля). Прежний блок
            // (и кинематический, и старый «полный whAng каждый шаг»)
            // поворачивал риг вокруг заднего контакта: вместе с ним
            // поворачивалась геометрия подвески (начала лучей и якоря —
            // «центр ± fwd·0.74 ± up»), задний луч оказывался в 0.6 м над
            // землёй вместо покоя 1.25 — «полное сжатие», пружина ~27 кН
            // выстреливала риг (vY +4 м/с), лучи теряли землю, риг падал
            // сквозь рельеф (16 страховок, 2 респавна за заезд)
            // ---- прыжок убран по просьбе игрока (space в меню — старт) ----
            Sim.pk.jump = false;

            // ---- полёт и приземления ----
            if (!grounded)
            {
                if (!prevAir) { b.airT = 0; b.airPeak = 0; b.flipRot = 0; b.whipRot = 0; b.lastAir = b.runT; }
                prevAir = true;
                // в воздухе курга не растёт: тангаж гаснет (визуал полёта — flipRot)
                b.whAng *= Math.Max(0, 1 - dt * 2);
                b.whVel *= Math.Max(0, 1 - dt * 4);
                b.drift *= Math.Max(0, 1 - dt * 3);
                b.airT += dt;
                b.flipRot += lean * 4.6 * dt;
                b.whipRot -= steerSm * 2.2 * dt;   // тот же знак, что у наземного наклона
                if (Math.Abs(steerSm) < 1e-9) b.whipRot -= b.whipRot * Math.Min(1, dt * 3);
                if (b.yOff > b.airPeak) b.airPeak = b.yOff;
                lastVy = rb.velocity.y;
                // тангаж (Q/E), крен-вип (руль) и физическое рыскание курсом.
                // Знак рыскания — тот же, что у наземного контура курса (D →
                // yaw+): прежний минус остался от времени, когда наземный момент
                // был с обратным знаком (инверсия 19.12), после разворота знака
                // руля на земле в воздухе он вёл нос в противоположную сторону
                rb.AddRelativeTorque(new Vector3((float)(lean * AIR_PITCH), (float)(steerSm * AIR_YAW), (float)(-steerSm * AIR_ROLL)) * (float)(dt * 10));
            }
            else if (prevAir)
            {
                prevAir = false;
                landDampT = 0.25;              // гасить отскок после удара
                double impact = Math.Max(0, -lastVy);
                // Б2: радиальный всплеск пыли с точки приземления
                VmxParticles.Burst(rb.position, impact, surf);
                Sim.TrickLand(b);
                Sim.Log("FLY peak=" + b.airPeak.ToString("F1") + " airT=" + b.airT.ToString("F1") + " sp=" + spd.ToString("F1"));
                // C3: лёгкая тряска и на средних приземлениях (от lastVy);
                // damage и сильный сноп — по-прежнему от 6.5 м/с
                if (impact > 3.5 && impact <= 6.5)
                    Sim.shake = Math.Min(1, Sim.shake + (impact - 3.5) * 0.04);
                if (impact > 6.5)
                {
                    Sim.AddDamage((impact - 6.5) * 0.022);
                    Sim.shake = Math.Min(1, Sim.shake + (impact - 6.5) * 0.06);
                    Sim.Sfx("land");
                }
            }

            // застревание под газом/тормозом: 8 с без сдвига больше 4 м — респаун
            if ((gas || brake) && !nearWB(b))
            {
                double sdx = b.x - b.stuckX, sdz = b.z - b.stuckZ;
                if (sdx * sdx + sdz * sdz < 16) b.stuckT += dt;
                else { b.stuckX = b.x; b.stuckZ = b.z; b.stuckT = 0; }
                if (b.stuckT > 8) Sim.Respawn("ЗАСТРЯЛ");
            }
            else b.stuckT = 0;

            SyncBike();
            dbgRpm = rpm; dbgGear = gear; dbgSlip = b.slip;
            dbgTravelF = suspCompF; dbgTravelR = suspCompR;
            if (!bootLogged && Time.time > 3)
            {
                bootLogged = true;
                Debug.Log("VEH boot rbY=" + rb.position.y.ToString("F2") +
                          " gh=" + World.HAt(rb.position.x, rb.position.z).ToString("F2") +
                          " gf=" + gF + " gr=" + gR +
                          " vY=" + rb.velocity.y.ToString("F2") +
                          " vAng=" + rb.angularVelocity.ToString("F2") +
                          " m=" + rb.mass.ToString("F0") + " I=" + rb.inertiaTensor +
                          " com=" + rb.centerOfMass +
                          " compF=" + suspCompF.ToString("F3") + " compR=" + suspCompR.ToString("F3") +
                          " rpm=" + rpm.ToString("F0") + " g=" + gear);
            }
        }

        // моментная кривая эндуро-«четвёрки»: сильный низ (тяга с холостых),
        // подхват 5-6k, падение к отсечке. Пик TPEAK при 5-6k об/мин
        static double TorqueAt(double r)
        {
            double t = M.Clamp(r, 800, RLM);
            double k = t < 5000 ? 0.62 + 0.38 * M.Sstep((t - 800) / 4200)
                                : 1.0 - 0.38 * M.Sstep((t - 5000) / (RLM - 5000));
            return TPEAK * k;
        }

        // пружина+демпфер вдоль нормали удара; приложена в ЦМ — асимметрия
        // колёс на склоне не крутит риг в крене (тангаж дают тяга/тормоз).
        // Возвращает нормальную скорость удара (для тряски камеры, C3)
        // Дистанция якорь→аналитическая поверхность вдоль нормали грунта:
        // луч — только детект контакта, ход и сила — по гладкой билинейной
        // поверхности (World.HAt/GradAt): гранёный меш-коллайдер 2 м стоит
        // до 0.6 м выше HAt, и срез по сырой дистанции луча давал comp 0.17 в
        // покое и 0.65 на рёбрах граней → launch (замеры smoke-ph1d:
        // RAYF d=1.11 в покое, RAYF d=0.58 bikeRig в полёте)
        double SuspDist(RaycastHit hit, Vector3 org)
        {
            V2 g = gSusp(hit.point);
            Vector3 n = new Vector3((float)-g.x, 1f, (float)-g.z).normalized;
            Vector3 ps = new Vector3(hit.point.x, World.HAt(hit.point.x, hit.point.z), hit.point.z);
            return Vector3.Dot(org - ps, n);
        }

        static Vector3 SuspNormal(Vector3 p)
        {
            V2 g = gSusp(p);
            return new Vector3((float)-g.x, 1f, (float)-g.z).normalized;
        }

        // Нормаль подвески (фикс «мопед в воздухе», smoke 160): GradAt с
        // плечом 2 м на пильчатом рельефе билинейной сетки переворачивал
        // нормаль на ~50° на каждом пике — зазор 1.87 м проецировался
        // в d=1.18 («покой»), пружина тянула вбок, и риг висел в 0.8 м над
        // землёй при «спящей» подвеске (telemetry: hy==ha==hF74, rb−gh=1.66).
        // Плечо 6 м сглаживает пилу. Потолок был 0.45 (~24°) — «не даёт одному
        // пику наклонить ось пружины», но склоны в мире до 0.85 (40°, лимит
        // SlopeLimit): на таком склоне скорость рига вдоль ОБРЕЗАННОЙ нормали
        // направлена ОТ грунта, демпфер отбора (3800) съедал всю силу пружины
        // — подвеска отключалась, риг ложился капсулой на склон и проваливался
        // сквозь меш (smoke 178: rbY 39 → −12 на подъёме sl 0.8–1.0). Потолок
        // 1.5 (56°) выше любого проезжего склона; пилу гасит плечо
        static V2 gSusp(Vector3 p)
        {
            const double e = 6.0, gmax = 1.5;
            double gx = (World.HAt(p.x + e, p.z) - World.HAt(p.x - e, p.z)) / (2 * e);
            double gz = (World.HAt(p.x, p.z + e) - World.HAt(p.x, p.z - e)) / (2 * e);
            double m = Math.Sqrt(gx * gx + gz * gz);
            if (m > gmax) { gx *= gmax / m; gz *= gmax / m; }
            return new V2(gx, gz);
        }

        double ApplySusp(RaycastHit hit, Vector3 org, double dist, bool front)
        {
            // Направление силы — из сглаженной нормали gSusp (см. SuspDist),
            // не hit.normal: на скорости направление подвески скакало рёбрами
            // граней — «периодические спотыкания»
            V2 g = gSusp(hit.point);
            Vector3 n = new Vector3((float)-g.x, 1f, (float)-g.z).normalized;
            double lrest = front ? LREST_F : LREST_R;
            double comp = M.Clamp(lrest - dist, 0, TRAVEL);
            // Ф1: ход в поля — SyncBike строит из него просядание рамы
            if (front) suspCompF = comp; else suspCompR = comp;
            // Демпфер включается только у самого покоя (последние 5 см до
            // длины покоя). Прежде он работал во всей зоне GMARG 0.3 м над
            // пружиной — односторонняя «подушка» без пружины: риг глиссировал
            // на 0.3 м выше равновесия (smoke 177: yo=0.7 на гребне, d =
            // LREST+0.30 ровно на пороге контакта, «FLY» каждый кадр)
            double pre = M.Clamp(1 - (dist - lrest) / 0.05, 0, 1);
            Vector3 vp = rb.GetPointVelocity(hit.point);
            double vn = Vector3.Dot(vp, n);
            if (pre <= 0) return vn;
            // сжатие/отбой раздельно + прогрессия (коррекция 19.12, п.2):
            // на сжатии жёстче и с приростом k·x², на отбое мягче и демпфер
            // выше — пружина не выплёвывает байк после приземления
            double xs = comp / TRAVEL;
            double k = (vn < 0 ? KSC : KSR) + KPROG * xs * xs;
            double c = vn < 0 ? CSC : CSR;
            double f = k * comp - c * vn * pre;
            // C3: отбойник — последние 20% хода жёсткость растёт квадратично,
            // подвеска пробивается туго вместо провала сквозь меш
            if (comp > TRAVEL * 0.8)
            {
                double xb = (comp - TRAVEL * 0.8) / (TRAVEL * 0.2);
                f += 24000 * xb * xb;
            }
            // приземление: первые 0.25 с после касания — дополнительный отбой,
            // удар гасится без отскока-пружины (коррекция 19.12, п.2)
            if (landDampT > 0 && vn > 0) f += (landDampT / 0.25) * 6000 * vn;
            f = M.Clamp(f, 0, FMAX * 1.6);
            if (front) dbgSuspFF = f; else dbgSuspRF = f;
            // Сила — в якоре колеса, не в ЦМ: плечо даёт раме настоящий клёвок
            // и подсладку (нос под торможением, зад под газом)
            rb.AddForceAtPosition(n * (float)f, org);
            return vn;
        }

        // портаж: пешком рядом с байком — rb кинематический
        void WalkStep(Bike b, double dt)
        {
            rb.isKinematic = true;
            bool gas = Sim.CurGas(), brake = Sim.CurBrake();
            double steer = Sim.CurSteer();
            if (b.crashT > 0) { gas = false; brake = false; steer = 0; }
            b.yaw += steer * 1.8 * dt;
            double wIn = (gas ? 1 : 0) - (brake ? 1 : 0);
            double wfx = Math.Sin(b.yaw), wfz = Math.Cos(b.yaw);
            double nx = M.Clamp(b.x + wfx * wIn * 2.6 * dt, -1004, 1004);
            double nz = M.Clamp(b.z + wfz * wIn * 2.6 * dt, -1004, 1004);
            rb.MovePosition(new Vector3((float)nx, (float)(World.HAt(nx, nz) + REST + 0.5), (float)nz));
            rb.rotation = Quaternion.Euler(0, (float)(b.yaw * 180 / Math.PI), 0);
            b.x = nx; b.z = nz;
            b.speed = 0; b.slip = 0; b.wheelie = 0; b.airT = 0; b.stuckT = 0; b.vy = 0; b.air = false;
            b.balance = 0; b.bogT = 0; b.washT = 0; b.whAng = 0; b.whVel = 0; b.wShift = 0;
            b.drift = 0; b.suspV = 0; b.prevSpd = 0; b.aLong = 0; b.loadF = 0.45; b.loadR = 0.55;
            suspCompF = 0; suspCompR = 0;
            b.prevGh = World.HAt(nx, nz); b.groundY = b.prevGh; b.yOff = 0;
            V2 gW = World.GradAt(nx, nz);
            b.slopeFwd = gW.x * wfx + gW.z * wfz;
        }

        static bool nearWB(Bike b)
        {
            double dx = b.x - World.WBENCH.x, dz = b.z - World.WBENCH.z;
            return dx * dx + dz * dz < 12.25;
        }

        // фасад состояния: всё, что читают бот/задачи/камера/HUD
        public void SyncBike()
        {
            Bike b = Sim.bike;
            b.x = rb.position.x; b.z = rb.position.z;
            b.yaw = rb.rotation.eulerAngles.y * Math.PI / 180;
            Vector3 fwd = rb.transform.forward;
            b.speed = Vector3.Dot(rb.velocity, fwd);
            b.groundY = World.HAt(b.x, b.z);
            b.yOff = Math.Max(0, rb.position.y - b.groundY - REST);
            b.vy = rb.velocity.y;
            // «в воздухе» — нет контакта лучей И риг выше полки капсулы: риг,
            // лежащий капсулой на грунт (лучи мимо), — не полёт (визуал
            // прыгал в позу полёта прямо на склоне, smoke 178 vj=11°)
            b.air = !(gF || gR) && rb.position.y - b.groundY > REST - 0.2;
            V2 g = World.GradAt(b.x, b.z);
            double fx = Math.Sin(b.yaw), fz = Math.Cos(b.yaw);
            b.slopeFwd = g.x * fx + g.z * fz;
            double dt = Time.fixedDeltaTime;
            // наклон в поворот по физике: tan(θ)=v·ω/g. Стоя нет наклона (v≈0),
            // на скорости большой (v=10, ω≈0.9 → ~40°); раньше цель брали от
            // клавиш — байк кренился и на месте. ω — дельта курса с разворотом
            // через ±π. Знак: правый поворот (ω>0) → цель отрицательная, т.к.
            // положительный z-Euler в Unity поднимает правый бок
            double dyaw = b.yaw - prevYaw;
            if (dyaw > Math.PI) dyaw -= 2 * Math.PI;
            if (dyaw < -Math.PI) dyaw += 2 * Math.PI;
            prevYaw = b.yaw;
            // Наклон ПРОПОРЦИОНАЛЕН скорости (просьба игрока): чем выше скорость,
            // тем выше наклон; на низкой — минимальный. spdF: 0.1 на месте,
            // 1.0 от 12 м/с. Коэффициент 0.7 и потолок ±0.6 — убавка по просьбе
            // игрока («сильно наклоняется»): было 1.25 и ±0.85 → до 41° крена,
            // стало до ~29°, на скорости ~7 м/с вдвое меньше прежнего
            double spdF = M.Clamp(Math.Abs(b.speed) / 12.0, 0.1, 1.0);
            double leanT = b.crashT > 0 ? 0
                : (-Math.Atan(Math.Abs(b.speed) * (dyaw / dt) / 9.8) * 0.7 - Sim.CurLean() * 0.35) * spdF;
            b.leanVis += (M.Clamp(leanT, -0.6, 0.6) - b.leanVis) * Math.Min(1, dt * 7);
            double pitch = Math.Asin(M.Clamp(fwd.y, -1, 1));
            b.wheelie += (M.Clamp(pitch / 0.6, 0, 0.42) - b.wheelie) * Math.Min(1, dt * 6);
            // Ф1: подвеска в визуал — реальный ход comp проваливается в sf/sr
            // поверх старого дайва от тормоза/газа: колёса и рама прожимаются
            // на каждой кочке
            double sfT = (Sim.CurBrake() ? 1 : 0) * Math.Min(1, Math.Abs(b.speed) / 13) * 0.13
                       + M.Clamp(suspCompF * 0.55, 0, 0.32);
            double srT = (Sim.CurGas() ? 1 : 0) * Math.Min(1, Math.Abs(b.speed) / 9) * 0.11
                       + M.Clamp(suspCompR * 0.55, 0, 0.32);
            b.sf += (sfT - b.sf) * Math.Min(1, dt * 8);
            b.sr += (srT - b.sr) * Math.Min(1, dt * 8);
        }
    }
}