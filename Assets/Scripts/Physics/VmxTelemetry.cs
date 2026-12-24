// Телеметрия CSV (этап 1а, ТЗ 18.1): одна строка на физический шаг (100 Гц).
// Включается флагом -vmx-hash "tele=1"; путь — флаг teleout=/путь.csv, иначе
// persistentDataPath/telemetry.csv. При старте лог "TELE -> <path>".
// Запись буферизуется: flush раз в ~5 с и при выходе (OnApplicationQuit);
// в конце логируется число строк. Горячий цикл не аллоцирует сверх строки:
// StringBuilder переиспользуется, формат — инвариантная культура (запятая-
// разделитель локали не ломает CSV).
using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace Vmx
{
    public static class VmxTelemetry
    {
        public static bool Enabled;
        static StreamWriter w;
        static readonly StringBuilder sb = new StringBuilder(2048);
        static int rowCount;
        static double flushT;
        static string path;
        // номер физического шага в текущем прогоне (колонка step) —
        // сбрасывается Reset (новый вход в Play) и Init (новый файл)
        static int stepN;

        // Этап 3а: колонки колёс добавлены В КОНЦЕ заголовка (первые 28
        // не переставлены — старые потребители CSV не ломается).
        // Этап 3б: колонки шин (α углы постановки, силы контакта Fx/Fy по
        // колёсам, комбинированная загрузка зада) — тоже В КОНЦЕ (35-41).
        // Этап 3в: колонки подвески (скорость демпфера, флаг отбойника,
        // сила на раму) — В КОНЦЕ (42-47)
        // Этап 4а: руль/райдер (угол и скорость поворота переднего колеса δ/δ̇,
        // боковое и продольное смещение COM райдера, момент баланса, момент
        // гироскопика) — В КОНЦЕ (48-53)
        // Этап 4б: двигатель (момент на сцеплении T_c, проскальзывание Δω,
        // остаток прерывания при переключении, насосные+фрикционные потери —
        // engine braking) — В КОНЦЕ (54-57). Семантика существующих
        // rpm/gear/throttle/brake сохранена (rpm/gear — фасад EngineModel)
        const string HEADER =
            "t,x,y,z,vx,vy,vz,qx,qy,qz,qw,wang_x,wang_y,wang_z," +
            "speed,slip,yaw,leanVis,suspF,suspR,suspV,loadF,loadR," +
            "rpm,gear,throttle,brake,grounded," +
            "wheelFω,wheelRω,slipF,slipR,wheelFcontact,wheelRcontact," +
            "alphaF,alphaR,tireFxl,tireFyl,tireFxr,tireFyr,tireUtil," +
            "damperVelF,damperVelR,bumpF,bumpR,suspForceF,suspForceR," +
            "steerAngle,steerRate,riderLat,riderFB,balanceTorque,gyroTorque," +
            "crankTorque,clutchSlip,shiftCut,engineBrakeTorque," +
            // Этап 4в: грунт (§13) — глубина колеи под колёсами (cut-деформация,
            // м), осадка грунта под COM (м), влажность в контакте (0..1) —
            // В КОНЦЕ (58-61).
            // R2-5 (план §9 эт.C): НЕОГРАНИЧЕННЫЕ доли веса на колёсах —
            // В КОНЦЕ (62-63); loadF/loadR (21-22) клампятся и в транзиентах
            // врут (corner: 0.85 при реальном ~1.1) — анализ на raw
            "rutDepthF,rutDepthR,sinkage,wetness," +
            "loadFraw,loadRraw," +
            // PhysicsTestTrack (этап 4 ТЗ): номер физического шага (100 Гц —
            // синхронизация с input-таймлайнами тестов), команды руля/крена
            // (до серво/шины — входы контроллера), крен/тангаж риг в градусах
            // (из dbg-полей VmxVehicle, те же что HUD) — В КОНЦЕ (64-68)
            "step,inSteer,inLean,rollDeg,pitchDeg," +
            // diag 23.12 (хаотичные подскоки): разложение силы подвески на
            // компоненты (пружина/демпфер/отбойник/демпфер посадки/цепь), Н
            "sfsF,sfdF,sfbF,sldF,scfF,sfsR,sfdR,sfbR,sldR,scfR," +
            // задача 3 (24.12): момент на заднем колесе этого шага
            // (tDriveR+tBrakeR, Н·м) — сверка задержки chainF (scfR)
            "chainTNet," +
            // diag задачи 5 (24.12): угол нормали gSusp vs реальный (deg),
            // градиент gSusp в контакте зада — размазывание рампы на горизонт
            "nAngF,nAngR,gsxR,gszR";

        public static void Init(string teleout)
        {
            path = string.IsNullOrEmpty(teleout)
                ? Path.Combine(Application.persistentDataPath, "telemetry.csv")
                : teleout;
            try
            {
                w = new StreamWriter(path, false, new UTF8Encoding(false));
                w.NewLine = "\n";
                w.Write(HEADER);
                w.Write('\n');
                w.Flush();
                Enabled = true;
                rowCount = 0;
                stepN = 0;
                flushT = 0;
                Debug.Log("TELE -> " + path);
            }
            catch (Exception e)
            {
                Debug.Log("TELE WARN cannot open " + path + ": " + e.Message);
                Enabled = false;
                w = null;
            }
        }

        // Вызов — один раз за FixedStep VmxVehicle.FixedUpdate (состояние
        // play): в конце метода и на ранних выходах (портаж, респавны).
        // Значения берутся после SyncBike — фасад Sim.bike уже свежий.
        public static void Sample()
        {
            if (!Enabled || w == null) return;
            VmxVehicle v = VmxVehicle.Inst;
            if (v == null || v.rb == null) return;
            Rigidbody rb = v.rb;
            Bike b = Sim.bike;
            sb.Length = 0;
            A(Time.time);
            A(rb.position.x); A(rb.position.y); A(rb.position.z);
            A(rb.velocity.x); A(rb.velocity.y); A(rb.velocity.z);
            A(rb.rotation.x); A(rb.rotation.y); A(rb.rotation.z); A(rb.rotation.w);
            A(rb.angularVelocity.x); A(rb.angularVelocity.y); A(rb.angularVelocity.z);
            A(b.speed);
            A(b.slip);
            A(b.yaw);
            A(b.leanVis);
            A(v.suspCompF);
            A(v.suspCompR);
            A(b.suspV);
            A(b.loadF);
            A(b.loadR);
            A(v.Rpm);
            Ai(v.Gear);
            A(v.Throttle);
            Ai(Sim.CurBrake() ? 1 : 0);
            Ai(v.dbgGrounded ? 1 : 0);
            // колёса (этап 3а): ω, доля скольжения, контакт — из WheelState
            A(VmxVehicle.whF.w);
            A(VmxVehicle.whR.w);
            A(VmxVehicle.whF.s);
            A(VmxVehicle.whR.s);
            Ai(VmxVehicle.whF.contact ? 1 : 0);
            Ai(VmxVehicle.whR.contact ? 1 : 0);
            // шины (этап 3б): углы постановки, силы контакта (приложенные,
            // после эллипса), комбинированная загрузка заднего колеса.
            // В воздухе и вне контакта — нули (поле обновляется каждый шаг)
            A(v.dbgAlphaF);
            A(v.dbgAlphaR);
            A(v.dbgTFxl);
            A(v.dbgTFyl);
            A(v.dbgTFxr);
            A(v.dbgTFyr);
            A(v.dbgTUtil);
            // подвеска (этап 3в): скорость демпфера (ṡ), флаг пробоя
            // отбойника в этом шаге, сила, передаваемая на раму, Н
            A(SuspensionSystem.front.dampVel);
            A(SuspensionSystem.rear.dampVel);
            Ai(SuspensionSystem.front.bump ? 1 : 0);
            Ai(SuspensionSystem.rear.bump ? 1 : 0);
            A(SuspensionSystem.front.frameForce);
            A(SuspensionSystem.rear.frameForce);
            // руль/райдер (этап 4а): состояние рулевого механизма, смещения
            // COM райдера, моменты баланса и гироскопика (в краш-таймауте и
            // вне шага — последние известные значения полей)
            A(SteeringSystem.delta);
            A(SteeringSystem.deltaDot);
            A(RiderMass.riderLat);
            A(RiderMass.riderFB);
            A(RiderBalance.lastTorque);
            A(SteeringSystem.lastGyroTorque);
            // двигатель (этап 4б): момент на сцеплении T_c (Н·м),
            // проскальзывание Δω = ω_e−ω_p (рад/с), остаток прерывания
            // момента при переключении (с), насосные+фрикционные потери
            // (Н·м, <0 — engine braking). В краш-таймауте и вне шага —
            // последние известные значения полей (как 4а)
            A(VmxVehicle.engine.CrankTorque);
            A(VmxVehicle.engine.ClutchSlip);
            A(VmxVehicle.engine.ShiftCutT);
            A(VmxVehicle.engine.EngineBrakeTorque);
            // грунт (этап 4в, §13.2): колея под колёсами, осадка под COM,
            // влажность. В краш-таймауте и вне шага — последние значения (как 4а/4б)
            A(v.terRutF);
            A(v.terRutR);
            A(v.terSink);
            A(v.terWet);
            // R2-5 (план §9 эт.C): неограниченные доли веса на колёсах
            A(b.loadFraw);
            A(b.loadRraw);
            // PhysicsTestTrack: номер физического шага + команды руля/крена
            // (до серво/шин) + крен/тангаж риг (deg — как HUD/dbg)
            Ai(++stepN);
            A(Sim.CurSteer());
            A(Sim.CurLean());
            A(v.dbgRoll);
            A(v.dbgPitch);
            A(SuspensionSystem.dbgFsF); A(SuspensionSystem.dbgFdF);
            A(SuspensionSystem.dbgFbF); A(SuspensionSystem.dbgLandF);
            A(SuspensionSystem.dbgChainF);
            A(SuspensionSystem.dbgFsR); A(SuspensionSystem.dbgFdR);
            A(SuspensionSystem.dbgFbR); A(SuspensionSystem.dbgLandR);
            A(SuspensionSystem.dbgChainR);
            A(SuspensionSystem.chainTNet);
            A(v.dbgNangF); A(v.dbgNangR); A(v.dbgGsxR); A(v.dbgGszR);
            sb.Length = sb.Length - 1;   // убрать запятую после последнего поля
            w.Write(sb.ToString());
            w.Write('\n');
            rowCount++;
            // буферизация: flush раз в ~5 с (процесс по SIGTERM может не
            // дожить до OnApplicationQuit — потеря не больше 500 строк)
            flushT += Time.fixedDeltaTime;
            if (flushT >= 5.0) { flushT = 0; w.Flush(); }
        }

        public static void Shutdown()
        {
            if (w == null) return;
            try
            {
                w.Flush();
                w.Close();
                Debug.Log("TELE done rows=" + rowCount + " " + path);
            }
            catch (Exception e)
            {
                Debug.Log("TELE WARN close: " + e.Message);
            }
            w = null;
            Enabled = false;
        }

        // Сброс статического состояния при входе в Play (Enter Play Mode
        // Options, Domain Reload off): буфер и путь не переживают домен.
        // Вызывается из VmxHooks (SubsystemRegistration), этап 2 ТЗ §28.5.
        public static void Reset()
        {
            if (w != null) { try { w.Close(); } catch { } w = null; }
            Enabled = false;
            sb.Clear();
            rowCount = 0;
            stepN = 0;
            flushT = 0;
            path = null;
        }

        static void A(double x)
        {
            sb.Append(x.ToString("F4", CultureInfo.InvariantCulture));
            sb.Append(',');
        }
        static void Ai(int x)
        {
            sb.Append(x);
            sb.Append(',');
        }
    }
}