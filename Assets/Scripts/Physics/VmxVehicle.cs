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

        // Колёса (этап 3а, ТЗ §5 Wheels/): собственное вращательное
        // состояние каждого колеса. Статические экземпляры перед/зад (один
        // байк на сцену); сброс — ResetStatics (вход в Play), Place
        // (телепорт), WalkStep (пешком). Читают VmxTelemetry (телеметрия) и
        // VmxGame.UpdateBikeMesh (визуал вращения).
        public static readonly WheelState whF = new WheelState();
        public static readonly WheelState whR = new WheelState();

        // Шины (этап 3б, ТЗ §6, каталог Tires/): состояние релаксации
        // боковой силы перед/зад. Статические экземпляры (один байк на
        // сцену); сброс — ResetStatics (вход в Play), Place (телепорт),
        // WalkStep (пешком) — там же, где колёса 3а.
        public static readonly TireRelaxation tireRelF = new TireRelaxation();
        public static readonly TireRelaxation tireRelR = new TireRelaxation();

        // Двигатель+трансмиссия (этап 4б, ТЗ §11, каталог Engine/): коленвал,
        // сцепление, КПП, координация момента. Статический экземпляр (один
        // байк на сцену); сброс — ResetStatics (вход в Play), Place
        // (телепорт), WalkStep (пешком) — там же, где колёса 3а. Читают
        // VmxTelemetry (телеметрия) и VmxLab (сценарии enginebrake/shift).
        public static readonly EngineModel engine = new EngineModel();

        // Сброс статического состояния при входе в Play (Enter Play Mode
        // Options, Domain Reload off). Вызывается из VmxHooks
        // (SubsystemRegistration), этап 2 ТЗ §28.5. Состояния колёс
        // (этап 3а), релаксации шин (этап 3б), подвески (этап 3в) и рулевого
        // механизма/райдера (этап 4а), двигателя/сцепления/КПП (этап 4б) —
        // здесь же: иначе тест 20 входов наследовал бы
        // ω/углы/ходы/δ/смещения COM/обороты/передачу.
        public static void ResetStatics() { Inst = null; whF.Reset(); whR.Reset(); tireRelF.Reset(); tireRelR.Reset(); SuspensionSystem.Reset(); SteeringSystem.Reset(); RiderDynamics.Reset(); engine.Reset(); }

        // ---- числа физики (этап 1а, ТЗ 28.3): читаются из VmxConfig.Cur
        // (physics.json, hot reload раз в ~1 с). Значения по умолчанию =
        // прежние константы; формулы, структура и порядок шагов не тронуты.
        // Обоснования параметров — в комментариях VmxPhysicsDto.
        // В const-контекстах остаются: GROUND_MASK (ниже), e/gmax в gSusp.
        static double REST { get { return VmxConfig.Cur.rest; } }        // высота колёсной базы над землёй в покое
        // Подвеска по колёсам (коррекция 19.12, п.2): якорь луча — точка колеса,
        // ниже низа капсулы рига; расстояние якорь→земля в покое = высота
        // покоя 0.87 минус 0.55. Покой+сэг: перед 45% нагрузки — 27 мм, зад
        // 55% — 33 мм (статика 185 кг при KSC 30k)
        static double ORIGIN_UP { get { return VmxConfig.Cur.originUp; } }    // начало луча: выше центра рига
        static double ANCHOR { get { return VmxConfig.Cur.anchor; } }         // точка приложения силы: ниже ЦМ
        static double REST_GAP { get { return VmxConfig.Cur.restGap; } }      // начало луча→земля в покое (0.87+0.35)
        // Длины покоя лучей: нулевая точка хода подвески (этап 3в: ход
        // сжатия s = lrest − dist, SuspensionSystem)
        static double LREST_F { get { return VmxConfig.Cur.restGap + 0.027; } }
        static double LREST_R { get { return VmxConfig.Cur.restGap + 0.033; } }
        static double RAYLEN { get { return VmxConfig.Cur.raylen; } }         // луч: покой + ход + запас, м
        static double GMARG { get { return VmxConfig.Cur.gmarg; } }           // «на земле» = в покое + запас, м
        static double WHEEL_R { get { return VmxConfig.Cur.wheelR; } }// радиус колеса, м (эндуро 19"/21" ≈ 0.34-0.36)
        // TPEAK/RLM/GEARS удалены (этап 4б): момент — TorqueCurve (config
        // torqueCurve4T/2T), отсечка — limiterRpm, передачи — GearboxModel
        static double VMAX { get { return VmxConfig.Cur.vmax; } }         // м/с, на которой тяга заканчивается
        static double BRK { get { return VmxConfig.Cur.brk; } }           // тормоз, Н (сумма перед+зад)
        // распределение тормоза 60/40 (пределы сцепления capF/capR и
        // lockup-скольжение с этапа 3б не используются: предел продольной
        // силы даёт кривая шины TireModel — поля оставлены в конфиге)
        static double BRKF { get { return VmxConfig.Cur.brakeFront; } }
        static double BRKR { get { return VmxConfig.Cur.brakeRear; } }
        // Этап 4а (ТЗ §9/§24): контур курса (STEER_Y/YAW_K/YAW_TMAX) удалён —
        // рыскание рига возникает из боковых сил шин, приложенных в точках
        // контактов (передняя — через геометрию рулевого узла Steering/);
        // контуры крена/тангажа к нормали перенесены в RiderBalance
        // (Rider/, компенсатор нормали × rollContourGain + активный баланс);
        // каналы трюков в воздухе — RiderBalance.AirTorque (те же config-
        // поля airPitch/airRoll/airYaw). Угловая скорость рига: maxAngVel.
        static double WBASE { get { return VmxConfig.Cur.wbase; } }         // база 1.48 м: эндуро 1.45-1.50 (ТЗ)
        // Т2: плавучесть. Выталкивающая сила mass*9.8*BUOY_K при полной
        // погрузке (depth >= BUOY_H); тяга гребка под водой; линейное
        // затухание скорости в воде
        static double BUOY_K { get { return VmxConfig.Cur.buoyK; } }        // доля mg выталкивающей силы
        static double BUOY_H { get { return VmxConfig.Cur.buoyH; } }        // глубина предела силы, м
        static double PADDLE_N { get { return VmxConfig.Cur.paddleN; } }    // тяга гребка под водой, Н
        static double WATER_DAMP { get { return VmxConfig.Cur.waterDamp; } }// линейное затухание скорости в воде, 1/с
        static double COM_Y { get { return VmxConfig.Cur.comY; } }          // ЦМ ниже оси колёс (было -0.52)
        // сопротивления (были литералы в формуле k): холостой выбег,
        // надбавка в воде, ритм камней
        static double COAST { get { return VmxConfig.Cur.coastDrag; } }
        static double WDRAG { get { return VmxConfig.Cur.waterDragAdd; } }
        static double ROUGH { get { return VmxConfig.Cur.roughDrag; } }

        double steerSm;
        double prevYaw;               // курс предыдущего шага: ω для наклона в повороте
        bool driftWas;                // фронт срыва сцепления: звук сноса один раз
        bool prevAir;
        double lastVy;
        bool bootLogged;
        // Двигатель: дроссель (сглаженный газ), нейтраль. Обороты/передача/
        // отсечка — состояние EngineModel (этап 4б, Engine/). Публичный фасад
        // Rpm/Throttle/Limiter/Gear сохранён с прежней семантикой (его читают
        // VmxAudio.UpdateEngine и HUD через VmxGame); момент-кривая и КПП —
        // нативные: бот/задачи читают только Sim.bike, сюда ничего извне не
        // заходит. Мотор для звука: нота — по оборотам (подъём по передаче и
        // сброс на переключении), отсечка — по Limiter
        double throttle;
        bool neutral;
        bool reversing;              // гистерезис реверса (fix-1 P2): тормоз
                                     // на месте/при заднем ходе включает откат
        public bool Limiter { get { return engine.Limiter; } }
        public double Rpm { get { return engine.Rpm; } }
        public double Throttle { get { return throttle; } }
        public int Gear { get { return engine.Gear; } }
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
        // diag 24.12 (реф прыжка): попёльные флаги контакта — разбор
        // момента отрыва (какое колесо и при каком s теряет грунт)
        public bool dbgCtF, dbgCtR;
        public double dbgLongF, dbgSuspFF, dbgSuspRF, dbgRoll, dbgPitch;
        // Шины (этап 3б): углы постановки и силы контакта — телеметрия CSV
        public double dbgAlphaF, dbgAlphaR;
        // diag задачи 5 (24.12): угол между реальной нормалью луча и нормалью
        // gSusp (grad), градиент gSusp в контакте зада — телеметрия
        public double dbgNangF, dbgNangR, dbgGsxR, dbgGszR;

        static double AngDeg(Vector3 a, Vector3 b)
        {
            double d = Vector3.Dot(a.normalized, b.normalized);
            return Math.Acos(M.Clamp(d, -1, 1)) * 57.2958;
        }
        static Vector3 GNormal(Vector3 p)
        {
            V2 g = gSusp(p);
            return new Vector3((float)-g.x, 1f, (float)-g.z).normalized;
        }
        public double dbgTFxl, dbgTFyl, dbgTFxr, dbgTFyr, dbgTUtil;
        public double dbgTUtilF;           // загрузка ПЕРЕДнего колеса (fix-2 задача 6)
        public bool gF, gR;           // касания лучей в этом шаге
        // Ф1: ход подвески в этом шаге (перед/зад) — визуал просядет на кочках
        public double suspCompF, suspCompR;
        // грунт (этап 4в, ТЗ §13): глубина колеи под колёсами, осадка грунта
        // под байком, влажность контакта — телеметрия CSV (rutDepthF/R,
        // sinkage, wetness). Заполняются из TerrainContact каждый шаг.
        public double terRutF, terRutR, terSink, terWet;
        // R2-8 (план §9 эт.C): диагностика курва-костыля — СТАТИЧЕСКИЕ,
        // читаются дриллами (VmxDrill.WhMeasure): локальные slF/latG этого
        // шага (градиент по курсу / по борту) и члены уравнения whVel
        // (whTorque/whGrav/whie). Замер drill9 (этап A): slF по факту
        // 0.14→−0.18 — байк уходил БОК по падели, подъём 0.41 не ехал;
        // climbN≤0.23 → whTorque 0.85 < whGrav 1.25 → whMax=0° (знак slF
        // верен — проблема в коридоре, см. FindClimbOnce в VmxDrill).
        public static double dbgSlF, dbgLatG, dbgWhTorque, dbgWhGrav, dbgWhie;
        // газ, который ФИЗИКА увидел в этом шаге (Sim.CurGas на входе в
        // FixedUpdate): дрилл-лог семплит Sim.CurGas() после перезаписи pk
        // вводом — показывает 0 при выставленном дриллем газе (артефакт
        // замера drill9: gas=0 при whT=0.83>0.5)
        public static double dbgGas;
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
            // масса байка+райдера из конфига (дефолт 185 кг, ТЗ 170-200);
            // COM ниже оси колёс (ось ≈0.5 м ниже rig origin): крутящий момент
            // газа и крен не запрокидывают риг так, как при COM над осью
            v.rb.mass = (float)VmxConfig.Cur.mass;
            v.rb.centerOfMass = new Vector3(0, (float)COM_Y, 0);   // ниже оси колёс
            // инерционный тензор задан явно: риг без коллайдера, Unity берёт
            // его из пустого bounds — спин в воздухе не был связан с массой.
            // roll/yaw/pitch для габарита ~1.5×1.6×0.8 м при 185 кг
            v.rb.inertiaTensor = new Vector3(14f, (float)VmxConfig.Cur.inertiaYaw, 39f);
            v.rb.inertiaTensorRotation = Quaternion.identity;
            v.rb.angularDamping = (float)VmxConfig.Cur.angDamp;
            // интерполяция: физика 100 Гц, рендер 60 — визуал не дёргается
            v.rb.interpolation = RigidbodyInterpolation.Interpolate;
            v.rb.collisionDetectionMode = CollisionDetectionMode.Continuous;
            // предел угловой скорости — из конфига (этап 4а: дефолт 14 =
            // прежнее значение; hot-reload доустанавливается в VmxGame.Update)
            v.rb.maxAngularVelocity = (float)VmxConfig.Cur.maxAngVel;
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
            // fix-1 P2: стартовая высота = равновесие подвески, а не REST+0.05.
            // Прежнее ~0.85 при равновесии ~0.87 (LREST_F/R откалиброваны как
            // просяд 0.027/0.033 на REST_GAP−ORIGIN_UP) давал на первом шаге
            // suspComp 0.047/0.053 вместо 0.027/0.030 — «прыжок» ~3 кН.
            // REST_GAP−ORIGIN_UP = 1.22−0.35 = 0.87 — та высота, на которой
            // ход лучей равен откалиброванному статическому просяду.
            rb.position = new Vector3((float)x, (float)(gh + REST_GAP - ORIGIN_UP), (float)z);
            rb.rotation = Quaternion.Euler(0, (float)(yaw * 180 / Math.PI), 0);
            rb.velocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            rb.isKinematic = Sim.bike.onFoot;
            steerSm = 0;
            prevAir = false;
            reversing = false;          // телепорт — откат снят (fix-1 P2)
            Sim.bike.whAng = 0; Sim.bike.whVel = 0; Sim.bike.wShift = 0;
            Sim.bike.drift = 0; Sim.bike.suspV = 0; Sim.bike.prevSpd = 0; Sim.bike.aLong = 0;
            Sim.bike.loadF = 0.45; Sim.bike.loadR = 0.55;
            // телепорт: скорости в ноль — колёса, релаксация шин и подвеска
            // (ходы, отбойники, реакция цепи) в то же состояние; рулевой
            // механизм и райдер (этап 4а) — δ/δ̇ и смещения COM в ноль;
            // двигатель/сцепление/КПП (этап 4б) — обороты на холостые, 1-я
            // передача, прерывания в ноль
            whF.Reset(); whR.Reset(); tireRelF.Reset(); tireRelR.Reset(); SuspensionSystem.Reset();
            SteeringSystem.Reset(); RiderDynamics.Reset(); engine.Reset();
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
            // rec/replay: таймлайн привязан к фикс-шагу (см. шапку VmxRec.cs) —
            // входы выставляются/пишутся до чтения Sim.Cur* в этом же шаге
            if (VmxRec.Active) VmxRec.Step(Time.fixedDeltaTime);
            double dt = Time.fixedDeltaTime;
            if (b.onFoot)
            {
                // fix 22.12: детект «застрял» ПЕШКОМ. Раньше проверка жила
                // только в ветке верхом (ниже), а WalkStep обнулял stuckT
                // каждый шаг — райдер, упавший в дюнах, крутился на месте
                // вечно (замер 22.12: бот onFoot=True 100+ с, sp −2,
                // gas=False — портage-логика без газа при |dWb|≥1.2; в
                // windowed-записи байк стоял 0 км/с до конца сессии).
                // Тот же порог: 8 с без сдвига >4 м → респаун
                double wdx2 = b.x - b.stuckX, wdz2 = b.z - b.stuckZ;
                if (wdx2 * wdx2 + wdz2 * wdz2 < 16) b.stuckT += dt;
                else { b.stuckX = b.x; b.stuckZ = b.z; b.stuckT = 0; }
                WalkStep(b, dt); SyncBike(); VmxTelemetry.Sample();
                if (b.stuckT > 8 && !nearWB(b)) Sim.Respawn("ЗАСТРЯЛ");
                return;
            }
            if (rb.isKinematic) rb.isKinematic = false;

            bool gas = Sim.CurGas(), brake = Sim.CurBrake();
            dbgGas = gas ? 1 : 0;   // R2-8: что физика увидела (дриль-лог)
            double steer = Sim.CurSteer(), lean = Sim.CurLean();
            // клавиши дискретны: руль сглаживаем, тап даёт подруливание,
            // удержание — плавный доворот
            // fix-3 (играбельность «шатается/падает»): чистый EMA 0.1 с —
            // цифровой ±1 доходит до 0.8 за 0.16 с, флик щёлкает риг
            // (lab=stab: меандр ±0.8 @1.2 Hz на 8 м/с → peakYaw 2.9 rad/s,
            // rollLo 47.9°; подъём демпферов рулевого узла не помог —
            // перелёт не там). Подход с ограничением 3 ед/с (0→1 за 0.33 с —
            // взмах руком реального райдера); установившийся угол не меняется
            double slew = 3.0 * dt;
            steerSm += M.Clamp(steer - steerSm, -slew, slew);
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
            // начала лучей относительно грунта (раз в 0.1 с). fix-1 P2: за
            // флагом diagLog (в релизе выкл — спам 11-138 строк/сценарий)
            if (VmxConfig.Cur.diagLog == 1 && !gF && !gR && rb.position.y - World.HAt(rb.position.x, rb.position.z) < 1.3 && hitDbgT <= 0)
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
            // DIAG итер.2: во что лучи попадают и на какой дистанции (раз в 0.5 с).
            // fix-1 P2: за флагом diagLog (в релизе выкл)
            hitDbgT -= dt;
            if (VmxConfig.Cur.diagLog == 1 && hitDbgT <= 0 && (gF || gR))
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
            // ---- fix-2 (задача 2): ТОЧКИ ПРИЛОЖЕНИЯ сил — контакты колёс с
            // грунтом (гладкая поверхность HAt под точкой луча), а не якоря
            // aF/aR. Якоря — на 0.55 ниже центра рига, ЦМ на 0.52 → плечо
            // продольных сил до ЦМ 0.03 м: момент торможения/тяги был в ~12×
            // меньше физического (клевок/перенос веса/разгрузка переда приходили
            // из whTorque-костыля и визуальных sf/sr). Точка контакта в
            // покое на 0.87 ниже центра → плечо до ЦМ 0.35 м: dive под
            // торможением, присед/разгрузка зада под тягой и кренящий момент
            // боковых сил возникают из динамики ригида. Без контакта —
            // якорь (силы всё равно нулевые)
            Vector3 pF = gF ? new Vector3(hf.point.x, World.HAt(hf.point.x, hf.point.z), hf.point.z) : aF;
            Vector3 pR = gR ? new Vector3(hr.point.x, World.HAt(hr.point.x, hr.point.z), hr.point.z) : aR;
            landDampT = Math.Max(0, landDampT - dt);
            // ---- подвеска (этап 3в, ТЗ §7/§8): собственное состояние хода
            // каждого колеса (SuspensionSystem) — неподрессоренная масса,
            // пружина с преднатягом и прогрессией, раздельные демпферы,
            // отбойник, кинематика линка зада. Лучи — источник геометрии хода;
            // сила — в якорах aF/aR (§7 «в корректных точках»). Нагрузка шины
            // F_z — emergence из динамики подвески (ниже, loadF/loadR) ----
            // fix-2 (задача 2): якорь приложения нормальной силы — точка
            // контакта pF/pR (anchor в SuspensionSystem используется только
            // для AddForceAtPosition(n·total, anchor))
            double vnF = SuspensionSystem.Step(true, rb, rb.mass, pF, hf.point, dF, ctF, LREST_F, dt, landDampT);
            double vnR = SuspensionSystem.Step(false, rb, rb.mass, pR, hr.point, dR, ctR, LREST_R, dt, landDampT);
            // diag задачи 5 (24.12): нормаль gSusp (плечо e=6, SuspensionSystem)
            // ПРОТИВ фактической нормали луча в точке контакта + градиент
            // gSusp в точке зада — замер «размазывания» нормали рампы на
            // горизонт после края (телеметрия nAngF/R, gsxR/gszR)
            dbgNangF = gF ? AngDeg(hf.normal, GNormal(hf.point)) : 0;
            dbgNangR = gR ? AngDeg(hr.normal, GNormal(hr.point)) : 0;
            if (gR) { V2 gR2 = gSusp(hr.point); dbgGsxR = gR2.x; dbgGszR = gR2.z; }
            else { dbgGsxR = 0; dbgGszR = 0; }
            // Ф1: ход в поля — визуал подвески просядет на кочках (в воздухе
            // ход интегрируется к нулю — свободный отбой, SuspensionSystem)
            suspCompF = SuspensionSystem.front.s;
            suspCompR = SuspensionSystem.rear.s;
            // телеметрия подвески (этап 3в): сила на раму — HUD/dbg-панель
            dbgSuspFF = SuspensionSystem.front.frameForce;
            dbgSuspRF = SuspensionSystem.rear.frameForce;
            // Доля веса на колесе — из нагрузки подвески (emergence, этап 3в):
            // F_z/(m·g), клампы как у прежнего C2. В воздухе F_z=0 — доля
            // падает до пола клампа. Прежний расчётный перенос ΔN=a·h/(W·g)
            // удалён: тангаж рамы под тягой/тормозом — настоящая физика ригида
            double invMG = 1 / Math.Max(1, rb.mass * 9.8);
            // R2-5 (план §9 эт.C): raw — без клампов, в телеметрию (CSV);
            // loadF/loadR — клампованные, в физику и гейты (см. VmxPhysics)
            b.loadFraw = SuspensionSystem.front.fz * invMG;
            b.loadRraw = SuspensionSystem.rear.fz * invMG;
            b.loadF = M.Clamp(b.loadFraw, 0.05, 0.85);
            b.loadR = M.Clamp(b.loadRraw, 0.15, 0.95);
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
            // fix-2 (задача 1): SURF_DRAG из линейного сопротивления убран —
            // поверхность влияет через μ (terrMu), качение (terrRollRes),
            // деформацию (terrDeform) и колею (dragAdd ниже)
            double gh = World.HAt(rb.position.x, rb.position.z);
            // ---- контакт с грунтом (этап 4в, ТЗ §13): деформация + эффективные
            // свойства контакта. Точка контакта каждого колеса — конец его луча
            // подвески (hf/hr); класс общий — вычислен выше (зад приоритетно).
            // Деформация использует СОБСТВЕННУЮ точку колеса (каждое колесо режет
            // свою колею), μ-свойства — общий класс (логика baseline 4б сохранена,
            // меняется только источник свойств: World-константы → конфиг).
            // Результаты tcR/tcF питают блок шин (μ), WheelDynamics (rollRes) и
            // drag (k) ниже; деформация (cut под колесом) действует на HAt со
            // следующего шага (SuspDist/нормали читают деформированный грунт).
            // slip-аргумент (R2-1): доля скольжения каждого колеса (пред. шаг
            // WheelDynamics) — режет накопление cut под буксующим колесом
            // (петля самозакапывания в мокрой грязи, TerrainContact)
            // Задача 2 (24.12): нагрузка грунта — РЕАЛЬНАЯ сила подвески (Н),
            // не клампованная доля·m·g. Клампы loadF/loadR (0.05..0.85 /
            // 0.15..0.95) — фасад игровых долей (телеметрия/washSl/гейты);
            // замер 24.12: кламп активен на 14% шагов торможения и 24%
            // поворота — grunt получал фантомную нагрузку (Σ 0.79→0.94 при
            // торможении) и резал пик (2.25→1.80 в повороте)
            TerrainContactResult tcR = TerrainContact.Update(ctR,
                gR ? hr.point.x : rb.position.x, gR ? hr.point.z : rb.position.z,
                ctR ? SuspensionSystem.rear.fz : 0, surf, dt, rb.mass, whR.s);
            TerrainContactResult tcF = TerrainContact.Update(ctF,
                gF ? hf.point.x : rb.position.x, gF ? hf.point.z : rb.position.z,
                ctF ? SuspensionSystem.front.fz : 0, surf, dt, rb.mass, whF.s);
            // телеметрия (§13.2): колея под колёсами, осадка грунта под байком,
            // влажность в контакте — в CSV (rutDepthF/rutDepthR/sinkage/wetness)
            terRutF = tcF.sinkage; terRutR = tcR.sinkage;
            terSink = TerrainContact.SinkageAt(rb.position.x, rb.position.z);
            terWet = tcR.wetness;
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
                    VmxTelemetry.Sample();
                    return;
                }
            }
            bool inWater = gh < World.SEA;
            double health = 1 - 0.4 * b.damage;
            // Топ-скорость (fix-2 задача 1): из передаточного и отсечки —
            // v = ω_lim·r/G_top (6-я передача при limiterRpm ≈ 39 м/с).
            // Линейный кламп Sim.SPEED_MAX0=25 был фактическим потолком
            // (замер: vCut≈22 — «линейный тормоз» вместо тяги/отсечки).
            // Кламп оставлен как страховка: за скоростью отсечки мотор
            // всё равно срезан (×0.2), кламп не отбирает тягу, только не
            // даёт разогнаться на бесконечных спусках. Вода — прежний
            // множитель 0.75 (вода тормозит, но не парализует)
            double[] grTop = VmxConfig.Cur.gearRatios;
            double gTop = VmxConfig.Cur.primaryRatio * grTop[grTop.Length - 1] * VmxConfig.Cur.finalRatio;
            double maxSpd = VmxConfig.Cur.limiterRpm * 0.10471976 / Math.Max(0.1, gTop)
                          * VmxConfig.Cur.radiusR * 1.02 * (inWater ? 0.75 : 1);
            double spd = Vector3.Dot(rb.velocity, fwd);
            // ---- двигатель+трансмиссия (этап 4б, ТЗ §11/§12, каталог Engine/).
            // Дроссель —[first-order lag], газ не прыгает из 0 в полную тягу
            // мгновенно: подхват есть, «телепорта» нет (остаток baseline)
            double gasIn = gas ? 1 : 0;
            throttle += (gasIn - throttle) * Math.Min(1, dt * (gasIn > throttle ? 7 : 11));
            double spdAbsE = Math.Abs(spd);
            if (grounded && spdAbsE < 0.35 && brake) neutral = true;  // стоя с тормозом — нейтраль
            // газ сразу выводит из нейтрали: прежее условие spd>0.5 давало
            // deadlock — в нейтрали тяги нет (e=0), скорость 0, condition
            // никогда не выполняется, байк стоит на газе (rpm 900+3500,
            // smoke-ph3: 110 с на месте в конце заезда)
            if (gas) neutral = false;
            longF = 0;
            // Моментный путь: EngineModel (коленвал → сцепление → КПП → главная
            // пара → момент на заднее колесо). Обороты привязаны к ω заднего
            // колеса через передачи (§11.2), а не к скорости шасси; старт/
            // блокировка — проскальзывание сцепления (двигатель держится на
            // холостых регулятором); закрытый дроссель → отрицательный момент
            // через трансмиссию на колесо (engine braking, §12)
            double tDriveRear = engine.Step(dt, throttle, health, neutral, whR.w, grounded);
            if (b.crashT > 0) tDriveRear = 0;   // краш — тяга запрещена (условие baseline)
            // Реактивный момент на раму (§11.1): встречный момент −tNet·gain
            // вокруг поперечной оси (тяга → курга nos-up, engine braking —
            // nos-down). Только на земле — в воздухе воздушная модель держит
            // ω агрегата двигатель+колесо постоянной, полная −tNet качала бы
            // тангаж из ничего (~32° nos-up за 0.85 с прыжкового полёта)
            if (grounded && engine.ReactionTorque != 0)
                rb.AddTorque(rb.transform.right * (float)engine.ReactionTorque);
            // Реверс/толкание на низкой скорости (fix-1 P2): тормоз на месте
            // толкает назад. Прежние условия (baseline) — neutral при
            // spd<0.35+brake и revF при spd<0.4 && !neutral — работали только
            // в окне 0.35-0.4 м/с: с места neutral уже включён, revF=0, байк
            // не ехал назад (побег бота «откатиться» был мёртв). Гистерезис:
            // тормоз включает откат при spd<0.4 и держит его, пока газ/тормоз
            // не отпущены и spd не ушёл вперёд >0.4; предел скорости отката
            // −1.2 м/с (шаг человека). Нейтраль (строка выше) не тронута:
            // под газом e=0 до момента трогания — как прежде.
            if (gas || !brake || !grounded) reversing = false;
            else if (spd < 0.4 && spd > -1.2) reversing = true;
            double revF = reversing ? -420 : 0;
            // Б2: частицы — пыль/роост из-под колеса, брызги, дым краша.
            // Точка контакта = конец луча подвески (hf/hr выше).
            // Через VmxHooks (этап 2, ТЗ §28.4): физика не знает VmxParticles;
            // регистрация — VmxGame.Awake. В сценах без игры делегаты null.
            if (VmxHooks.OnRoostStep != null)
                VmxHooks.OnRoostStep(grounded && !inWater && (gR || gF),
                    gR ? hr.point : hf.point, fwd, spd, surf, b.slip, dt);
            if (VmxHooks.OnSplashStep != null)
                VmxHooks.OnSplashStep(inWater, rb.position, spd, dt);
            if (VmxHooks.OnSmokeStep != null)
                VmxHooks.OnSmokeStep(b.crashT > 0, rb.position, dt);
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
            dbgSlF = slF; dbgLatG = latG;   // R2-8: диагностика (дриль-лог)

            // ---- C2 → этап 3в: продольный перенос веса. Доля веса на колёсах
            // (loadF/loadR) назначалась формулой ΔN = a·h/(WBASE·g); теперь
            // она emerge из подвески (F_z — см. блок подвески выше): тангаж
            // рамы под тягой/тормозом — настоящая физика ригида, зад приседает
            // и разгружается/загружается честно. aLong сохранён (фасад) ----
            double aLong = M.Clamp((spd - b.prevSpd) / Math.Max(dt, 1e-4), -12, 12);
            b.prevSpd = spd;
            b.aLong += (aLong - b.aLong) * Math.Min(1, dt * 8);

            // ---- тяга, тормоз и боковое сцепление (этап 3б, ТЗ §6): у каждого
            // колеса своё вращательное состояние (whF/whR, путь 3а сохранён:
            // момент двигателя как T_drive, тормозной момент WheelBrake, F_x
            // из баланса ω). Отличия от 3а: предел и форма продольной силы —
            // кривая шины TireModel.Longitudinal(κ, Fz) (Magic Formula,
            // load sensitivity, пол-пик) вместо скаляров и 1.05−0.35·s;
            // боковая сила — кривая TireModel.Lateral(α) с релаксацией
            // (TireRelaxation, τ=σ/max(|v|,v_eps)) вместо демпфера LATK;
            // продольная и боковая силы связаны эллипсом трения
            // (TireModel.Combine). Силы прикладываются в тех же точках:
            // F_x — якоря aF/aR, F_y — ЦМ (вдоль горизонтального right /
            // оси повёрнутого переднего колеса). Курга (whAng/whVel) — не тронута ----
            b.slip = 0;
            double bury = 0;
            // Горизонтальная поперечная ось и боковая скорость шасси —
            // этап 4а: нужны и шинам (угол постановки), и райдер-балансу
            // (RiderDynamics/RiderBalance: компенсация сноса). Вынесены из
            // блока контакта: в воздухе боковая скорость тоже есть (снос в полёте)
            Vector3 rh = Vector3.ProjectOnPlane(right, Vector3.up);
            if (rh.sqrMagnitude < 1e-6f) rh = Vector3.right;
            rh.Normalize();
            double lat = Vector3.Dot(rb.velocity, rh);
            TireParameters tpF = TireParameters.FromConfig(true);
            TireParameters tpR = TireParameters.FromConfig(false);
            if (grounded)
            {
                double massB = rb.mass;
                // скорость точки контакта вдоль направления качения: якоря ±wbase·fwd,
                // риг держится в плоскости склона — spd (проекция скорости на fwd)
                double vC = spd;
                // тяга: момент с трансмиссии на заднее колесо (этап 4б).
                // Условие «газ и не краш» сохранено: краш обнуляет tDriveRear
                // выше; нейтраль/переключение гасятся внутри Transmission (e=0).
                // БЕЗ гейта по газу: закрытый дроссель → tDriveRear < 0 —
                // честный engine braking через трансмиссию (§12), а не мёртвый
                // член в engF под гейтом gas (в baseline фактически не работал)
                double tDriveR = tDriveRear;
                // Покрытие → поправки шины: с этапа 4в из TerrainContact (конфиг
                // terrMu/terrMuLat/terrStiff через TerrainMaterial + поправка на
                // влажность §13.3 для MUD/SAND/LOOSE), а не из статической
                // таблицы World. Склон: прежний множитель maxTracR (1−0.35·slF) —
                // в μ-масштаб ЗАДА (на подъёме зад разгружен и срывается раньше);
                // перед в baseline его не имел (limF) — сохранено
                double muS = tcR.muScale;
                double muLatS = tcR.muLatScale;
                double stiffS = tcR.stiffScale;
                double slopeF = M.Clamp(1 - Math.Max(0, slF) * 0.35, 0.25, 1);
                double muScaleR = muS * slopeF;
                // Задача 2 (24.12): fz шин — РЕАЛЬНАЯ нормальная сила
                // подвески (Н, SuspensionSystem.fz; пол m_u·g неподрессоренной
                // массы — внутри SuspensionSystem; в воздухе 0). Load
                // sensitivity Mu(Fz) в TireModel сама гасит завышенную тягу
                // при больших Fz; клампы долей больше не искажают контакт
                double fzF = SuspensionSystem.front.fz;
                double fzR = SuspensionSystem.rear.fz;
                // тормоз: 60/40; порог spdAbsE ≥ 0.4 — ниже толкает revF (как раньше)
                bool brakeOn = brake && Math.Abs(spd) >= 0.4;
                double tBrakeF = brakeOn ? WheelBrake.Torque(true, BRK, b.whAng, VmxConfig.Cur.radiusF, VmxConfig.Cur.radiusR) : 0;
                double tBrakeR = brakeOn ? WheelBrake.Torque(false, BRK, b.whAng, VmxConfig.Cur.radiusF, VmxConfig.Cur.radiusR) : 0;
                // fix-2 (задача 5): тормозной момент ОГРАНИЧЕН ёмкостью передачи
                // шины (brakeGripCap·μ(Fz)·Fz·r). Суппорт мощнее сцепления
                // (brk=2200 Н → 462 Н·м на перед против ~300 Н·м ёмкости при
                // μ≈0.73) блокировал колесо за один прикладной такт (~20 мс до
                // κ=−1) — bang-bang ABS только дробил блокировку, и флаг
                // lockup срабатывал на каждом торможении. С клампом колесо
                // подходит к пределу сцепления и не блокируется; ABS
                // модулирует остаток (κ ПРЕДЫДУЩЕГО шага — как раньше)
                double tCapF = VmxConfig.Cur.brakeGripCap * TireModel.FxPeak(fzF, tpF, muS, stiffS) * VmxConfig.Cur.radiusF;
                double tCapR = VmxConfig.Cur.brakeGripCap * TireModel.FxPeak(fzR, tpR, muScaleR, stiffS) * VmxConfig.Cur.radiusR;
                if (brakeOn)
                {
                    if (Math.Abs(tBrakeF) > tCapF) tBrakeF = -tCapF;
                    if (Math.Abs(tBrakeR) > tCapR) tBrakeR = -tCapR;
                }
                // ABS (этап 4б, §12): простая модуляция тормозного момента от
                // блокировки — κ ПРЕДЫДУЩЕГО шага ниже −absSlipTarget → момент
                // оси до absRelease-доли (bang-bang на 100 Гц; ПРЕДВАРИТЕЛЬНО —
                // полноценный контур этап 11). Блокировка из динамики колеса
                // (WheelDynamics) не тронута
                if (brakeOn && VmxConfig.Cur.absOn == 1 && Math.Abs(spd) > 1.0)
                {
                    if (whF.kappa < -VmxConfig.Cur.absSlipTarget) tBrakeF *= VmxConfig.Cur.absRelease;
                    if (whR.kappa < -VmxConfig.Cur.absSlipTarget) tBrakeR *= VmxConfig.Cur.absRelease;
                }
                // Реакция цепи (этап 3в / задача 3 24.12): момент на заднем
                // колесе для подвески ЭТОГО шага — знаковая сумма
                // tDriveR + tBrakeR (tBrakeR отрицателен: тормоз РАЗГРУЖАЕТ
                // зад; прежний знак «−tBrakeR» переворачивал его в squat —
                // контрзнак к документированному intent «под тормозом
                // разгружает»). FinishRear прикладывает реакцию в том же
                // шаге (устранён лаг 10 мс: chainTNet шага N читался
                // подвеской на шаге N+1)
                SuspensionSystem.chainTNet = tDriveR + tBrakeR;
                SuspensionSystem.FinishRear();
                bool sand = surf == World.SAND;
                // каждое колесо — по своему контакту (курга: перед в воздухе —
                // свободное вращение, зад тянет); предел F_x — кривая шины.
                // rollRes: глобальный из конфига + добавка поверхности/колеи
                // (terrRollRes + terrRutDrag·глубина, этап 4в §13.2)
                WheelDynamics.Step(whR, dt, VmxConfig.Cur.radiusR, VmxConfig.Cur.inertiaR,
                    VmxConfig.Cur.rollResR + tcR.rollResAdd, vC, fzR,
                    tDriveR, tBrakeR, massB, ctR, sand, tpR, muScaleR, stiffS);
                WheelDynamics.Step(whF, dt, VmxConfig.Cur.radiusF, VmxConfig.Cur.inertiaF,
                    VmxConfig.Cur.rollResF + tcF.rollResAdd, vC, fzF,
                    0, tBrakeF, massB, ctF, sand, tpF, muS, stiffS);
                // b.slip — фасад для ботов/HUD/звука/частиц: максимум скольжения
                // колёс (интерфейс потребителей не изменён; как в 3а — из κ)
                b.slip = Math.Max(whR.s, whF.s);
                // рыхлый песок (коррекция 19.12, п.8): колесо зарывается —
                // сила рытья от скольжения заднего колеса
                if (sand && whR.s > 0.15) bury = 0.45 * M.Clamp(whR.s, 0, 0.5);
                // ---- боковое сцепление (3б): угол постановки в осях колеса.
                // Перед — курс рига, повёрнутый на δ — ФАКТИЧЕСКИЙ угол поворота
                // переднего колеса (состояние рулевого механизма SteeringSystem,
                // этап 4а; прежде подавался сглаженный ввод steerSm·tireSteerMax);
                // зад — по курсу рига. Боковая сила вдоль ГОРИЗОНТАЛЬНЫХ осей
                // (transform.right наклонён креном — как и в 3а)
                double steerAng = SteeringSystem.delta;
                double vLongF, vLatF;
                // fix 23.12 (tirePatchVel): угол постановки считается в ПЯТНЕ
                // КОНТАКТА, а не в ЦМ. При рыскании рига пятно движется с
                // скоростью v_ЦМ + ω×r (плечо r=±wbase). Замер (заезд игрока):
                // на месте ω до 8.2 рад/с при v_ЦМ≈0 — модель видела α≈0,
                // шины не resisting rotation, мопед крутился вокруг оси; в
                // повороте насыщенные силы одного знака на плечах ±wbase
                // гасили момент, β наматывался до 90°+. bicycle-модель:
                // α_f~(v_y+a·ω), α_r~(v_y−b·ω). Знак (Unity left-handed,
                // Cross(up,forward)=+right): переднее пятно +wbase·ω, заднее
                // −wbase·ω; на месте противонаправленные силы дают моменты
                // рысканию, которые СКЛАДЫВАЮТСЯ и гасят ω (проверено:
                // фронт-пятно вправо → сила влево впереди ЦМ и сила вправо
                // позади ЦМ → оба момента против ω).
                double latPatchF = lat, latPatchR = lat;
                if (VmxConfig.Cur.tirePatchVel == 1)
                {
                    double yawRate = Vector3.Dot(rb.angularVelocity, Vector3.up);
                    latPatchF = lat + WBASE * yawRate;
                    latPatchR = lat - WBASE * yawRate;
                }
                TireSlip.WheelFrame(spd, latPatchF, steerAng, out vLongF, out vLatF);
                double alphaF = TireSlip.Alpha(vLongF, vLatF);
                double alphaR = TireSlip.Alpha(spd, latPatchR);
                // установившиеся боковые силы и релаксация первого порядка
                double fyTargetF = ctF ? TireModel.Lateral(alphaF, fzF, tpF, muLatS) : 0;
                double fyTargetR = ctR ? TireModel.Lateral(alphaR, fzR, tpR, muLatS) : 0;
                double fyF = tireRelF.Step(fyTargetF, Math.Abs(spd), tpF.Sigma, dt);
                double fyR = tireRelR.Step(fyTargetR, Math.Abs(spd), tpR.Sigma, dt);
                // ---- комбинированное сцепление (эллипс трения, ТЗ §6.2):
                // запас, потраченный на тягу/тормоз, съедает боковой предел и
                // наоборот. Пределы — пики кривых μ(Fz)·Fz. Масштабируются
                // ПРИКЛАДЫВАЕМЫЕ силы (ω-интеграция колеса уже выполнена с
                // нескомбинированными — расхождение O(dt))
                double fxCapF = TireModel.FxPeak(fzF, tpF, muS, stiffS);
                double fxCapR = TireModel.FxPeak(fzR, tpR, muScaleR, stiffS);
                double fyCapF = TireModel.FyPeak(fzF, tpF, muLatS);
                double fyCapR = TireModel.FyPeak(fzR, tpR, muLatS);
                double fxRApp = whR.contact ? whR.fx : 0;
                double fxFApp = whF.contact ? whF.fx : 0;
                double utilR = TireModel.Util(fxRApp, fyR, fxCapR, fyCapR);
                // fix-2 (задача 6): загрузка ПЕРЕДнего колеса — гейт
                // peakTireUtil по обеим осям (ранее только задняя)
                double utilF = TireModel.Util(fxFApp, fyF, fxCapF, fyCapF);
                TireModel.CombineLatPriority(ref fxRApp, ref fyR, fxCapR, fyCapR);
                TireModel.CombineLatPriority(ref fxFApp, ref fyF, fxCapF, fyCapF);
                // Задача 1 (24.12): та же продольная сила — колесу и раме.
                // ω интегрирована с fx до эллипса; если комбинация его
                // урезала — пересчитать угловой импульс на fxApp
                // (WheelDynamics.ApplyFx), иначе колесо и рама получают
                // разные силы контакта (несогласованный баланс импульса)
                WheelDynamics.ApplyFx(whR, fxRApp, VmxConfig.Cur.radiusR, VmxConfig.Cur.inertiaR, dt);
                WheelDynamics.ApplyFx(whF, fxFApp, VmxConfig.Cur.radiusF, VmxConfig.Cur.inertiaF, dt);
                // drift для камеры/звука: фактическое превышение бокового
                // предела (сила на насыщении кривой ≥98% пика), сглаженное —
                // прежняя семантика «снос» для бота/HUD/звука
                bool overGrip = Math.Abs(lat) > 0.6
                    && ((fyCapR > 1 && Math.Abs(fyR) >= 0.98 * fyCapR)
                     || (fyCapF > 1 && Math.Abs(fyF) >= 0.98 * fyCapF));
                b.drift += ((overGrip ? 1 : 0) - b.drift) * Math.Min(1, dt * 5);
                if (overGrip && !driftWas) Sim.Sfx("drift");
                driftWas = overGrip;
                // Приложение (fix-2 задача 2): ВСЕ силы — В ТОЧКАХ КОНТАКТОВ
                // pF/pR (концы лучей на гладкой поверхности), не в якорях
                // aF/aR (0.03 м от ЦМ). F_x в контакте даёт момент клевка
                // под тормозом/тягой (плечо 0.35 м); F_y в контакте — кренящий
                // момент (боковая сила ниже ЦМ кренит риг в поворот —
                // его держит/корректирует серво уставки крена RiderBalance).
                // Рыскание — из геометрии: плечо ±wbase·fyF вокруг ЦМ.
                // Направление силы — при δ этого шага (угол постановки считан
                // по тому же δ): согласованность α и приложения важнее
                // полшага новизны δ
                if (whR.contact && fxRApp != 0) rb.AddForceAtPosition(fwd * (float)fxRApp, pR);
                if (whF.contact && fxFApp != 0) rb.AddForceAtPosition(fwd * (float)fxFApp, pF);
                double cs = Math.Cos(steerAng), sn = Math.Sin(steerAng);
                rb.AddForceAtPosition(-(rh * (float)cs - fwd * (float)sn) * (float)fyF, pF);
                rb.AddForceAtPosition(-rh * (float)fyR, pR);
                // Рулевой механизм (этап 4а): δ̈ из моментов райдера (серво
                // на steerSm с assist-кривой), реакции шины M_tire(fyF·trail —
                // caster), демпфера и трения. fyF — сила УЖЕ посчитанная выше
                // (та же кривая шины 3б, тот же пятно контакта — чище, чем
                // пересчёт в отдельной точке). brakeOn — компенсация
                // тормозного caster руками (R2-2, план §9 эт.B)
                SteeringDynamics.Step(steerSm, spd, fyF, ctF, brakeOn, dt);
                longF = fxRApp + fxFApp;   // телеметрия/HUD — фактические силы
                // телеметрия шин (этап 3б): α и силы контакта
                dbgAlphaF = alphaF; dbgAlphaR = alphaR;
                dbgTFxl = fxFApp; dbgTFxr = fxRApp;
                dbgTFyl = fyF; dbgTFyr = fyR;
                dbgTUtil = utilR;
                dbgTUtilF = utilF;
            }
            else
            {
                // в воздухе контакта нет: свободное вращение с слабым
                // затуханием (сохраняется для jump-гейта и честной посадки);
                // боковые силы релаксируют к нулю; реакция цепи — ноль
                SuspensionSystem.chainTNet = 0;
                WheelDynamics.Step(whR, dt, VmxConfig.Cur.radiusR, VmxConfig.Cur.inertiaR,
                    VmxConfig.Cur.rollResR, spd, 0, 0, 0, rb.mass, false, false, tpR, 1, 1);
                WheelDynamics.Step(whF, dt, VmxConfig.Cur.radiusF, VmxConfig.Cur.inertiaF,
                    VmxConfig.Cur.rollResF, spd, 0, 0, 0, rb.mass, false, false, tpF, 1, 1);
                tireRelF.Step(0, Math.Abs(spd), tpF.Sigma, dt);
                tireRelR.Step(0, Math.Abs(spd), tpR.Sigma, dt);
                // Рулевой механизм в воздухе: момент шины = 0 (контакта нет);
                // райдер возвращает руль к центру (серво на steerSm + трение).
                // Компенсация caster не нужна — mTire=0 (R2-2)
                SteeringDynamics.Step(steerSm, spd, 0, false, false, dt);
                dbgAlphaF = 0; dbgAlphaR = 0;
                dbgTFxl = 0; dbgTFxr = 0; dbgTFyl = 0; dbgTFyr = 0; dbgTUtil = 0; dbgTUtilF = 0;
            }
            // Гироскопические реактивные моменты колёс на раму (этап 4а,
            // ТЗ §16): H=I·ω колёс × рыскание/крен рига. gyroOn=0 — выкл (гейт)
            SteeringDynamics.ApplyGyro(rb);
            // Райдер (этап 4а, ТЗ §10): каналы смещения COM (клампы скорости/
            // ускорения + обратная реакция инерции), rb.centerOfMass, баланс
            // (компенсатор нормали + активный, насыщение). b.balance — игровое
            // правило склона остаётся ниже (семантика сохранена: TILT-краш,
            // визуал, бот)
            RiderDynamics.Step(rb, b, dt, grounded, lat, spd);
            if (brake && revF != 0)
            {
                // реверс/толкание на месте: тормоз на нуле скорости толкает назад
                rb.AddForce(fwd * (float)revF);
            }
            // итер. 5: телеметрия для dbg-панели HUD (ТЗ п.7)
            dbgSurf = surf; dbgGrounded = grounded; dbgLongF = longF;
            dbgCtF = ctF; dbgCtR = ctR;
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
                // fix-3 (играбельность): мёртвая зона 0.35→0.5, push 0.9→0.6.
                // Замеры: на маршрутах обычной езды HIT tilt при lat=-0.63
                // (смоук бота) и lat=0.77 at (-8,644) (разгон с дефолтного
                // спавна к озеру) — на боковых склонах 40-50° баланс доходил
                // до 1.0 за 2.6-4 с, игрок без знания Q/E падал. После:
                // 0.77→6.2 с, 0.63→12.8 с (проезжаемо), склон <30° не копится
                // вовсе; стены >70° всё равно валят за ~3.7 с
                double push = Math.Sign(latG) * Math.Max(0, Math.Abs(latG) - 0.5) * 0.6;
                b.balance += dt * (push - lean * 1.4);
                if (Math.Abs(latG) < 0.5) b.balance *= Math.Max(0, 1 - dt * 1.5);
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
            // сопротивление (fix-2 задача 1): АЭРО 0.5·ρ·CdA·v² (airDrag =
            // 0.5·ρ·CdA) + события поверхности — вода, ритм камней, колея
            // (terrRutDrag·глубина, §13.2), зарывание в песок (ниже).
            // Линейный член SURF_DRAG·DRAGK + холостой выбег COAST удалены:
            // выбег на 20 м/с гасил 21.5 м/с² (замер fix-1 enginebrake)
            // против физических ~1 м/с². Сопротивление качению по типу
            // поверхности живёт в колёсах (WheelDynamics T_roll = crr·N·r,
            // rollResF/R + terrRollRes — вода/грязь отдельно)
            double k = (inWater ? WDRAG : 0) + rough * ROUGH + 0.5 * (tcR.dragAdd + tcF.dragAdd);
            Vector3 hv2 = rb.velocity; hv2.y = 0;
            rb.AddForce(-hv2 * (float)(rb.mass * k));
            double airV = hv2.magnitude;
            if (airV > 0.05)
                rb.AddForce(-hv2 * (float)(VmxConfig.Cur.airDrag * airV));
            // зарывание в песок (коррекция 19.12, п.8): постоянная сила
            // 0.45·slip·m·g против движения — колесо захлёбывается, а не
            // скорость-пропорциональное торможение.
            // fix 22.12: скорость-масштабируемый рант sm/2. Без него
            // постоянная сила (≈408 Н при m=185, slip≥0.5) ПРЕВЫШАЕТ тягу
            // на песке (≈235 Н) — с места при буксующем колесе байк не
            // едет: мёртвая точка, лимитный цикл v≈0.05 (замер test-8
            // r3/r4: gas=1, wheelRω=8.7 рад/с, slipR=0.90, v=0.0-0.1 —
            // 3+ с без смещения). На v≥2 сила полная — поведение 19.12
            // на скорости сохранено; на малых скоростях рытьё слабее,
            // байк «выползает» из песка (~1 м/с)
            if (bury > 0)
            {
                double sm = hv2.magnitude;
                if (sm > 0.05)
                    rb.AddForce(-hv2 / (float)sm * (float)(bury * rb.mass * 9.8 * M.Clamp(sm / 2.0, 0.05, 1)));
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
            // утопление: вода выше центра (силовой агрегат затоплен) и нет
            // скорости 8 с — респавн, а не вечное парение.
            // fix 23.12 (S7 «вода не заканчивается»): прежний порог 1.4 м был
            // НЕДОСТИЖИМ — выталкивающая сила BUOY_K=2.2 (2.2×mg) держит
            // равновесную осадку ЦМ BUOY_K/BUOY_H·1.2 = 0.55 м (замер ride5:
            // медиана y=−0.20 при урезе 0.35). Игрок 91.8 с парил в озере:
            // скорость 0.0, колёса дна не касаются (0.00), гребок 300 Н даёт
            // терминальную 1.35 м/с < порога 1.5 — выбраться плывением нельзя,
            // «УТОПЛЕН» не срабатывал никогда. Порог 0.35 м = ЦМ явно под
            // урезом; брод (дно поднят, ЦМ над водой) утопление не ловит.
            if (depthC > 0.35 && Math.Abs(spd) < 1.5) waterT += dt;
            else waterT = Math.Max(0, waterT - dt * 2);
            if (waterT > 8) { waterT = 0; Sim.Respawn("УТОПЛЕН"); VmxTelemetry.Sample(); return; }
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

            // ---- курс (этап 4а, ТЗ §9/§24): прежний контур курса (STEER_Y →
            // yawT, YAW_K/YAW_TMAX по ω вокруг мировой вертикали, коррекция
            // скольжения) УДАЛЁН. Yaw возникает от боковых сил шин: передняя
            // через геометрию рулевого управления (trail/offset, выше), задняя
            // через F_y(α) в якоре aR; силы приложены в якорях — момент ±0.74 м
            // от ЦМ. Контур крена/тангажа к нормали террейна перенесён в
            // RiderBalance (доля rollContourGain + активный баланс с насыщением;
            // вызывается RiderDynamics.Step выше). На земле Q/E — баланс
            // бокового склона (b.balance ниже), физический канал — RiderMovement.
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
                    // этап 4а (§4): интенсивность — config (antiFlipGain=1
                    // сохраняет поведение baseline; 0 выключает)
                    float flipK = (grounded ? 3f : 0.7f) * (float)VmxConfig.Cur.antiFlipGain;
                    rb.MoveRotation(Quaternion.Slerp(rb.rotation, qF, (float)Math.Min(1, dt * flipK)));
                }
                rb.angularVelocity *= (float)Math.Max(0, 1 - dt * 2);
            }
            // AV-кламп по yaw (этап 4а, §4): УДАЛЁН — устойчивость курса даёт
            // caster-момент шины через SteeringDynamics, а не принудительное
            // гашение ω. rb.maxAngularVelocity — config (maxAngVel=14).

            // ---- курвы и перенос веса (просьба игрока: «в высокий подъем и
            // даешь много газа — мопед встаёт на заднее колесо; continue давить
            // газ — опрокинется назад»; ↑/↓ стрелки — вес вперёд/назад).
            // Баланс моментов вокруг контакта заднего колеса: крутящий момент
            // газа (растёт с крутизной подъёма и с весом назад, гасится весом
            // вперёд и тормозом) против гравитации. whAng — реальный тангаж:
            // применяется поворотом вокруг заднего колеса, переднее колесо
            // уходит из земли (gF=false), заднее остаётся. На пологом газ
            // момент меньше гравитации — курга не происходит, только в подъём ----
            // перенос веса (этап 4а): b.wShift и rb.centerOfMass ставит
            // RiderDynamics.Step (физический канал RiderMass.riderFB с
            // клампами скорости/ускорения); b.wShift читается ниже как прежде
            // fix-2 (задача 2): курга-костыль выключен по умолчанию
            // (whieGain=0). Тангаж рига под тягой/тормозом — из сил в точках
            // контакта (плечо COM→земля ~0.35 м) и реактивного момента
            // двигателя; whAng остаётся визуальным/игровым состоянием
            // (дриль 8-10, loop-краш, срез переда WheelBrake) — при whieGain=0
            // он держится на нуле. whieGain=1 — прежнее поведение для A/B
            double whie = M.Clamp(VmxConfig.Cur.whieGain, 0, 3);
            double whTorque = 0;
            if (whie > 0 && grounded && gas && b.crashT <= 0)
            {
                double climbN = M.Clamp(slF / 0.6, 0, 1);   // высокий подъем: уклон 0.6 ≈ 31°
                double wBack = M.Clamp(-b.wShift, 0, 1);
                double wFore = M.Clamp(b.wShift, 0, 1);
                whTorque = (0.5 + 1.5 * climbN + 1.0 * wBack - 1.3 * wFore) * whie;
            }
            if (whie > 0 && grounded && brake) whTorque -= 0.6 * whie;   // тормоз давит морду вниз
            double whGrav = whie > 0 ? 1.1 * Math.Cos(b.whAng) + 0.15 : 0;
            dbgWhie = whie; dbgWhTorque = whTorque; dbgWhGrav = whGrav;   // R2-8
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
                // Трюки в воздухе (§14) + ограниченная стабилизация под
                // приземление — каналы airPitch/airYaw/airRoll и насыщение
                // balanceLimit·0.5 в RiderBalance.AirTorque (этап 4а)
                rb.AddRelativeTorque(RiderBalance.AirTorque(lean, steerSm, dt));
            }
            else if (prevAir)
            {
                prevAir = false;
                landDampT = 0.25;              // гасить отскок после удара
                double impact = Math.Max(0, -lastVy);
                // Б2: радиальный всплеск пыли с точки приземления (VmxHooks)
                if (VmxHooks.OnBurst != null)
                    VmxHooks.OnBurst(rb.position, impact, surf);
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
            dbgRpm = engine.Rpm; dbgGear = engine.Gear; dbgSlip = b.slip;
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
                          " rpm=" + engine.Rpm.ToString("F0") + " g=" + engine.Gear);
            }
            // телеметрия CSV (этап 1а): один сэмпл на физический шаг, после
            // SyncBike — фасад Sim.bike и поля хода подвески уже свежие.
            // Ранние выходы play-шага (портаж, два респавна) сэмплируются
            // на своих return; состояние != play строку не пишет
            VmxTelemetry.Sample();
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
        // Нормаль подвески с плечом сглаживания — используется и
        // SuspensionSystem (направление силы подвески, ТЗ §7)
        internal static V2 gSusp(Vector3 p)
        {
            double e = VmxConfig.Cur.gSuspE;
            const double gmax = 1.5;
            double gx = (World.HAt(p.x + e, p.z) - World.HAt(p.x - e, p.z)) / (2 * e);
            double gz = (World.HAt(p.x, p.z + e) - World.HAt(p.x, p.z - e)) / (2 * e);
            double m = Math.Sqrt(gx * gx + gz * gz);
            if (m > gmax) { gx *= gmax / m; gz *= gmax / m; }
            return new V2(gx, gz);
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
            b.speed = 0; b.slip = 0; b.wheelie = 0; b.airT = 0; b.vy = 0; b.air = false;
            // fix 22.12: stuckT здесь НЕ обнуляется — счётчик «застрял»
            // ведётся в FixedUpdate (ветка onFoot и ветка верхом) по
            // смещению от якоря; обнуление здесь гасило его каждый шаг
            b.balance = 0; b.bogT = 0; b.washT = 0; b.whAng = 0; b.whVel = 0; b.wShift = 0;
            b.drift = 0; b.suspV = 0; b.prevSpd = 0; b.aLong = 0; b.loadF = 0.45; b.loadR = 0.55;
            whF.Reset(); whR.Reset();   // пешком колёса не вращаются (этап 3а)
            tireRelF.Reset(); tireRelR.Reset();   // и боковые силы шин не копятся (этап 3б)
            SuspensionSystem.Reset();   // и ходы подвески не копятся (этап 3в)
            SteeringSystem.Reset(); RiderDynamics.Reset();   // и руль/райдер (этап 4а)
            engine.Reset();             // и двигатель: холостые, 1-я передача (этап 4б)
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
            // leanVis (fix-2 задача 3) = ФИЗИЧЕСКИЙ крен рига относительно
            // нормали террейна (то же определение, что в RiderBalance).
            // Прежняя формула — фальшивая величина atan(v·ω/g)·0.7·spdF:
            // на flat физический rollMax=0.000° при leanVis≈12° (замер
            // fix-1). Визуал (VmxGame rz) и поза райдера следуют реальному
            // крену; знак совпадает с конвенцией z-Euler (правый поворот →
            // правый борт вниз → roll<0). В воздухе — спад к нулю: воздушный
            // rz = whipRot + leanVis·0.2, крен рига там уже в whipRot/
            // ориентации (двойной учёт). Знак: положительный z-Euler в Unity
            // поднимает правый бок — roll>0 (правый борт выше) даёт rz>0
            prevYaw = b.yaw;
            double leanT;
            if (b.air || b.crashT > 0) leanT = 0;
            else
            {
                V2 gL = World.GradAt(b.x, b.z);
                Vector3 nrmL = new Vector3((float)-gL.x, 1f, (float)-gL.z).normalized;
                Vector3 fL = Vector3.ProjectOnPlane(rb.transform.forward, nrmL);
                if (fL.sqrMagnitude < 1e-6f) leanT = b.leanVis;
                else
                {
                    fL.Normalize();
                    Vector3 rT = Vector3.Cross(nrmL, fL);
                    leanT = M.Clamp(Math.Atan2(Vector3.Dot(rb.transform.right, nrmL),
                                               Vector3.Dot(rb.transform.right, rT)), -0.9, 0.9);
                }
            }
            b.leanVis += (leanT - b.leanVis) * Math.Min(1, dt * 10);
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