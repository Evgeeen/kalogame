// Порт бота из voxel-mx.html (секция «Бот»): следование колеи, портаж,
// прицел в щели, объезды, память о крашах, змейка, откаты.
using System;

namespace Vmx
{
    public class Blocked { public double x, z, r; public bool water, steep; }

    public static class Bot
    {
        static double BotDbgT;
        // детектор качания в ловушке (яма между уступами): окно 6 с,
        // смена знака скорости, якорь Смещения — см. блок портажа ниже
        static double oscWinT, oscAX, oscAZ; static int oscFlips, oscLastSp;
        static double stallT, stallAX, stallAZ;
        public static void Step(double dt)
        {
            // Знаки steer согласованы с перевёрнутой физикой руления
            // (VmxPhysics: steer>0 увеличивает yaw). Все выводы ниже —
            // зеркальные относительно JS-оригинала: s_new = -s_old, поэтому
            // мировая траектория бота не изменилась.
            Bike bike = Sim.bike;
            BotKeys bk = Sim.bk;
            // компенсация курги: на подъёме момент газа (0.5+1.5·крутизна) бьёт
            // гравитацию и мопед регулярно валится назад (цикл LOOP). Бот кургу
            // не делает — вес вперёд, пока даёт газ
            bk.wshift = (bk.gas && bike.slopeFwd > 0.25) ? 1 : 0;
            if (Sim.taskIdx >= Sim.TASKS.Count) { bk.gas = false; bk.brake = false; return; }
            PtH tgt = Sim.TASKS[Sim.taskIdx].tgt();
            // кершер: бот на той стороне и давно без прыжка — назад на разгон
            // (керфер — задача индекс 3 после перестановки списка под маршрут)
            if (Sim.taskIdx == 3 && Sim.DistTo(bike, World.KERFAR) < 16 && bike.runT - bike.lastAir > 6)
            {
                if (Sim.botKerT <= 0) Sim.botKerT = 9;
            }
            if (Sim.botKerT > 0) { Sim.botKerT -= dt; tgt = Sim.TASKS[3].sp(); }

            // ---- следование скрытой колее ----
            TrackFrame tf = World.TrackFrame2(bike.x, bike.z);
            // коридора нет: колея — невидимая тропа (класс DIRT ±5 м); бот
            // «на маршруте» в пределах 30 м от неё
            bool onTrack = tf.ti >= 0 && tf.d < 30;
            // направление travel вдоль колеи — по индексу дуги
            int travDir = (((tgt.x - bike.x) * tf.dirX + (tgt.z - bike.z) * tf.dirZ) >= 0 ? 1 : -1);
            if (tf.ti == 0)
            {
                Track TRd = World.TRACKS[0];
                int iBd = M.ClampI((int)Math.Round(tf.t / 2), 0, TRd.PTS.Count - 1);
                int iTd = World.NearestIdx(TRd, tgt.x, tgt.z);
                // направление по индексу дуги без guard'а по длине: на длинном
                // кольце цель дальше половины трассы, проекция на касательную
                // в старте смотрела назад и бот крутился на спавне (смоки97)
                travDir = iTd >= iBd ? 1 : -1;
            }
            else if (tf.ti > 0)
            {
                // ветка: на вершине дуги локальная касательная перпендикулярна
                // направлению на цель, и проекция переворачивает travDir — бот
                // качался туда-сюда и не доходил ни до одного конца (smoke37:
                // t=147..185, три портажа-ловушки). Коммитимся на конец ветки,
                // откуда до цели короче: end0 = начало дуги (t=0), end1 = конец.
                Track TRb = World.TRACKS[tf.ti];
                TrackPt e0 = TRb.PTS[0], e1 = TRb.PTS[TRb.PTS.Count - 1];
                double b0x = bike.x - e0.x, b0z = bike.z - e0.z;
                double b1x = bike.x - e1.x, b1z = bike.z - e1.z;
                double t0x = e0.x - tgt.x, t0z = e0.z - tgt.z;
                double t1x = e1.x - tgt.x, t1z = e1.z - tgt.z;
                double c0 = Math.Sqrt(b0x * b0x + b0z * b0z) + Math.Sqrt(t0x * t0x + t0z * t0z);
                double c1 = Math.Sqrt(b1x * b1x + b1z * b1z) + Math.Sqrt(t1x * t1x + t1z * t1z);
                travDir = c1 <= c0 ? 1 : -1;
            }
            // отладка застревания: состояние бота раз в секунду, только с botlog
            if (BotDbgT <= 0)
            {
                BotDbgT = 1.0;
                if (Sim.BotLog) UnityEngine.Debug.Log("VMX BOT onTrack=" + onTrack + " sp=" + bike.speed.ToString("F1") +
                    " slF=" + bike.slopeFwd.ToString("F2") + " ti=" + tf.ti + " d=" + tf.d.ToString("F1") +
                    " pos=" + bike.x.ToString("F0") + "," + bike.z.ToString("F0") +
                    " tDir=" + travDir + " t=" + tf.t.ToString("F0") +
                    " swT=" + Sim.botSwT.ToString("F1") + " revT=" + Sim.botRevT.ToString("F1") +
                    " avT=" + Sim.botAvoidT.ToString("F1") + " gas=" + Sim.CurGas() +
                    " brk=" + Sim.CurBrake() + " slp=" + bike.slip.ToString("F2") +
                    " cr=" + bike.crashT.ToString("F1") +
                    " fps=" + (1.0 / UnityEngine.Time.unscaledDeltaTime).ToString("F0"));
            }
            else BotDbgT -= dt;

            // ---- hard-эндуро II: портаж и препятствия ----
            if (bike.onFoot)
            {
                bool doneP = Sim.botPortDir > 0 ? tf.t >= Sim.botPortT : tf.t <= Sim.botPortT;
                if (doneP)
                {
                    bike.onFoot = false; bike.prevGh = World.HAt(bike.x, bike.z); bike.groundY = bike.prevGh;
                    Sim.Log("PORTAGE done t=" + tf.t.ToString("F0"));
                }
                else
                {
                    double wdx = tf.dirX * Sim.botPortDir, wdz = tf.dirZ * Sim.botPortDir;
                    double dWb = M.AngDiff(Math.Atan2(wdx, wdz), bike.yaw);
                    bk.steer = M.Clamp(dWb * 2.5, -1, 1);
                    bk.gas = Math.Abs(dWb) < 1.2; bk.brake = false; bk.lean = 0;
                }
                return;
            }

            // впереди препятствие без щели (или щель узка): портаж
            HardDef hardN = null;
            if (tf.ti == 0)
            {
                for (int hpi = 0; hpi < World.CR_HARD.Count; hpi++)
                {
                    HardDef HO = World.CR_HARD[hpi];
                    bool struggle = HO.gapW >= 3.4 && Math.Abs(HO.t - tf.t) < HO.r + 4 && Math.Abs(bike.speed) < 1.5;
                    // мелкую камену (h<1.2) бот не ставит в портаж/торможение:
                    // её переезжают на ходу, а сброс газа перед каждым бугром
                    // вертел бота на месте у цели
                    if (HO.t > tf.t - 6 && HO.t < tf.t + 28 && HO.h > 1.2 && (HO.gapW < 3.4 || struggle)) { hardN = HO; break; }
                }
            }
            if (hardN != null && !bike.air && bike.crashT <= 0)
            {
                double dObs = hardN.t - tf.t;
                double obsR = hardN.ridge ? hardN.rt : hardN.r;
                bool closePort = hardN.gapW < 3.4 && dObs < obsR + 6 && dObs > -obsR - 2;
                bool stuckPort = hardN.gapW >= 3.4 && dObs < obsR + 5 && dObs > -obsR - 3 && Math.Abs(bike.speed) < 3;
                if (closePort || stuckPort)
                {
                    bike.onFoot = true; bike.speed = 0;
                    Sim.botPortDir = travDir;
                    Sim.botPortT = hardN.t + Sim.botPortDir * (obsR + 13);
                    Sim.Log("PORTAGE start t=" + hardN.t.ToString("F0") + " gapW=" + hardN.gapW.ToString("F1") + " dObs=" + dObs.ToString("F1"));
                    return;
                }
                if (dObs < 16)
                {
                    bk.gas = dObs > obsR + 5;
                    // тормоз только когда реально близко и быстро; иначе
                    // явно выключать: старый код только ставил brake=true
                    // без сброса — на скорости <6 газ(7) против тормоза
                    // (21.5) гнал байк назад в -6 от препятствия, и бот
                    // качался в яме вместо портажа (смoke36: FT gas=1 brk=1)
                    bk.brake = dObs < obsR + 8 && Math.Abs(bike.speed) > 6;
                    return;
                }
            }

            // застревание на крутом подъёме: предел сцепления байка 0.6-0.65,
            // а маршрут пересекает уступы мез/каньона 0.7-0.9. Смоки106/107:
            // на уклоне 0.71-0.81 байк не стоит, а качается — откат, газ,
            // ползёт: окно |sp|<0.6 рвалось каждую секунду, stallT не дорастал
            // до 4, stuckT=8 респавнил на 30 м назад к той же стене (14 циклов
            // по 17 с, rt 964 по таймауту). Ловим по смещению: якорь на
            // крутом, <3 м за 5 с под газом — вперёд пешком 45 м (WalkStep
            // идёт 2.6 м/с без сопротивления уклону)
            // Счётчик не рвётся «заглохшим» (STALL в VmxVehicle: crashT 0.9 с
            // каждые 1.4 с стоя на уклоне >0.55 под газом): условие crashT<=0
            // обнуляло его, до 5 с он не дорастал — портаж не наступал никогда,
            // бот бился о стену 45° до конца заезда (смоук 183: 7 STALL подряд
            // у −54..−69,510; раньше там риг проваливался сквозь коллайдер)
            if (!bike.air && tf.ti >= 0 && bike.slopeFwd > 0.55)
            {
                if (stallT == 0) { stallAX = bike.x; stallAZ = bike.z; }
                stallT += dt;
                double sdx = bike.x - stallAX, sdz = bike.z - stallAZ;
                if (sdx * sdx + sdz * sdz >= 9) stallT = 0;   // едет — якорь новый
                else if (stallT > 5 && (Sim.CurGas() || bike.crashT > 0))
                {
                    bike.onFoot = true; bike.speed = 0; bike.crashT = 0;
                    Sim.botPortDir = travDir;
                    Sim.botPortT = tf.t + travDir * 45;
                    Sim.Log("PORTAGE steep t=" + tf.t.ToString("F0") +
                        " slF=" + bike.slopeFwd.ToString("F2"));
                    stallT = 0;
                    return;
                }
            }
            else stallT = 0;

            // ловушка-качание: байк в яме между уступами — скорость меняет
            // знак, прогресса нет, а респаун кидает на 45 м назад в ту же
            // яму. 3 разворота за 6 с при смещении <15 м — портаж (как F у
            // игрока): пешком вдоль колеи через ловушку. Порог 15 м, а не 5:
            // размах качания в яме -196..-207 ≈ 11 м — жёсткий порог не
            // срабатывал никогда (смoke36: 0 портажей, петля респаунов)
            if (tf.ti >= 0 && !bike.air && bike.crashT <= 0)
            {
                int sgn = bike.speed > 0.5 ? 1 : (bike.speed < -0.5 ? -1 : 0);
                if (sgn != 0)
                {
                    if (oscLastSp != 0 && sgn != oscLastSp) oscFlips++;
                    oscLastSp = sgn;
                }
                oscWinT += dt;
                if (oscWinT > 6)
                {
                    double odx = bike.x - oscAX, odz = bike.z - oscAZ;
                    if (oscFlips >= 3 && odx * odx + odz * odz < 225 && Sim.CurGas())
                    {
                        bike.onFoot = true; bike.speed = 0;
                        Sim.botPortDir = travDir;
                        Sim.botPortT = tf.t + travDir * 22;
                        Sim.Log("PORTAGE trap t=" + tf.t.ToString("F0") + " flips=" + oscFlips +
                            " pos=" + bike.x.ToString("F0") + "," + bike.z.ToString("F0"));
                        oscWinT = 0; oscFlips = 0; oscLastSp = 0;
                        return;
                    }
                    oscWinT = 0; oscFlips = 0; oscAX = bike.x; oscAZ = bike.z;
                }
            }
            else { oscWinT = 0; oscFlips = 0; oscLastSp = 0; }

            double aimX, aimZ;
            if (!onTrack)
            {
                if (tf.ti >= 0) { aimX = tf.px; aimZ = tf.pz; }
                else { TrackPt np = World.NearestTrackPoint(bike.x, bike.z); aimX = np.x; aimZ = np.z; }
            }
            else if (Sim.DistTo(bike, tgt) > 35)
            {
                // look-ahead 20 м вдоль колеи в сторону travel
                TrackPt la = World.TrackPointAt(tf.ti, tf.t + travDir * 20);
                aimX = la.x; aimZ = la.z;
            }
            else { aimX = tgt.x; aimZ = tgt.z; }

            // прицел в щель широкого препятствия
            if (tf.ti == 0)
            {
                for (int hgi = 0; hgi < World.CR_HARD.Count; hgi++)
                {
                    HardDef HG2 = World.CR_HARD[hgi];
                    if (HG2.gapW < 3.4) continue;
                    double dHg = HG2.t - tf.t;
                    if (travDir > 0 && dHg > -3 && dHg < 26)
                    {
                        TrackPt laH = World.TrackPointAt(0, HG2.t + 6);
                        double wHg = 1 - M.Clamp((dHg - 2) / 22, 0, 1);
                        aimX = laH.x - tf.dirZ * HG2.gapS * wHg;
                        aimZ = laH.z + tf.dirX * HG2.gapS * wHg;
                        break;
                    }
                    if (travDir < 0 && dHg < 0 && dHg > -26)
                    {
                        TrackPt laH2 = World.TrackPointAt(0, HG2.t - 6);
                        double wHg2 = 1 - M.Clamp((-dHg - 2) / 22, 0, 1);
                        aimX = laH2.x - tf.dirZ * HG2.gapS * wHg2;
                        aimZ = laH2.z + tf.dirX * HG2.gapS * wHg2;
                        break;
                    }
                }
            }

            double want = Math.Atan2(aimX - bike.x, aimZ - bike.z);
            double d = M.AngDiff(want, bike.yaw);
            bk.gas = Math.Abs(d) < 1.35 || Math.Abs(bike.speed) < 7;
            bk.brake = Math.Abs(d) > 1.05 && Math.Abs(bike.speed) > 15;
            bk.steer = M.Clamp(d * 2.2, -1, 1);
            // на земле lean — только баланс бокового склона (ниже): от курса
            // он копил b.balance не в ту сторону (smoke 177: 4× «HIT tilt»
            // при lat=-0.36 — порог 0.35 едва превышен, а lean = руль давал
            // ±1.4/с)
            bk.lean = 0;
            // хард-эндуро: на подъёмах и при пробуксовке газ скважиной —
            // постоянный полный газ крутит заднее колесо (slip) и глохнет мотор;
            // импульсы держат колесо в полосе сцепления. На боковом склоне
            // lean в верхнюю сторону, иначе баланс уводит в падение
            if (!bike.air && bike.crashT <= 0)
            {
                V2 gB = World.GradAt(bike.x, bike.z);
                double fxb2 = Math.Sin(bike.yaw), fzb2 = Math.Cos(bike.yaw);
                double slB = gB.x * fxb2 + gB.z * fzb2;
                double latB = gB.x * Math.Cos(bike.yaw) - gB.z * Math.Sin(bike.yaw);
                // скважина имеет смысл только на ходу: на пологом склоне на
                // малой скорости срез газа до 45% не оставлял тяги набрать
                // ход и байк запинался на месте (smoke125: ползение 32,694
                // и цикл botEsc; замер hold=gas тот же склон едет на полный газ)
                if (slB > 0.5 && Math.Abs(bike.speed) > 5) bk.gas = ((bike.runT * 1.6) % 1) < 0.6;
                if (bike.slip > 0.5 && Math.Abs(bike.speed) > 5) bk.gas = ((bike.runT * 2.2) % 1) < 0.45;
                // баланс копится с |lat|>0.35 (VmxVehicle), держим с 0.3
                if (Math.Abs(latB) > 0.3) bk.lean = Math.Sign(latB) * M.Clamp((Math.Abs(latB) - 0.3) * 1.6, 0, 1);
            }
            // крутой спуск впереди: тормозим заранее (18 м); с новой физикой
            // срыва без тормоза передняя колесо ведёт в сторону (washout)
            if (!bike.air && bike.crashT <= 0)
            {
                double fxb = Math.Sin(bike.yaw), fzb = Math.Cos(bike.yaw);
                V2 gAh = World.GradAt(bike.x + fxb * 18, bike.z + fzb * 18);
                if (gAh.x * fxb + gAh.z * fzb < -0.7 && Math.Abs(bike.speed) > 7) { bk.gas = false; bk.brake = true; }
            }
            // в воздухе — выравнивание под приземление
            if (bike.air)
            {
                double fdev = M.AngWrap(bike.flipRot);
                bk.lean = Math.Abs(fdev) < 0.25 ? 0 : M.Clamp(-fdev * 2.5, -1, 1);
                return;
            }
            // после краша сначала отъезд назад
            if (Sim.botRevT > 0 && bike.crashT <= 0)
            {
                Sim.botRevT -= dt;
                bk.brake = true; bk.gas = false; bk.steer = 0; bk.lean = 0;
                return;
            }
            // после краша — съезд в сторону (чередованием)
            if (Sim.botAvoidT > 0)
            {
                Sim.botAvoidT -= dt;
                bk.steer = Sim.botAvoidSide;
                bk.lean = 0;
                bk.gas = Sim.botAvoidT < 1.5;
                bk.brake = false;
                return;
            }
            // память о краше: проп впереди — объезжаем через боковую точку
            if (Sim.botHitP.HasValue && Sim.botHitT > 0)
            {
                Sim.botHitT -= dt;
                double hdx = bike.x - Sim.botHitP.Value.x, hdz = bike.z - Sim.botHitP.Value.z;
                double hd = Math.Sqrt(hdx * hdx + hdz * hdz);
                if (hd > 18 || Sim.botHitT <= 0) Sim.botHitP = null;
                else
                {
                    if (Sim.botHitSide == 0)
                    {
                        double hfxB = Math.Sin(bike.yaw), hfzB = Math.Cos(bike.yaw);
                        double c2B = (bike.x - Sim.botHitP.Value.x) * (-hfzB) + (bike.z - Sim.botHitP.Value.z) * hfxB;
                        Sim.botHitSide = c2B > 0 ? 1 : -1;
                    }
                    double vxl = bike.x - Sim.botHitP.Value.x, vzl = bike.z - Sim.botHitP.Value.z;
                    double vll = Math.Sqrt(vxl * vxl + vzl * vzl); if (vll == 0) vll = 1;
                    double wpxB = Sim.botHitP.Value.x - vzl / vll * 9 * Sim.botHitSide;
                    double wpyB = Sim.botHitP.Value.z + vxl / vll * 9 * Sim.botHitSide;
                    double adx = bike.x - wpxB, adz = bike.z - wpyB;
                    if (Math.Sqrt(adx * adx + adz * adz) < 3.5) Sim.botHitP = null;
                    else
                    {
                        double dWB = M.AngDiff(Math.Atan2(wpxB - bike.x, wpyB - bike.z), bike.yaw);
                        bk.steer = M.Clamp(dWB * 2.2, -1, 1); bk.lean = 0;
                        bk.gas = true; bk.brake = false;
                        return;
                    }
                }
            }
            // змейка: склон круче пределов сцепления и бот еле едет
            if (!onTrack && !bike.air && ((Math.Abs(bike.speed) < 5 && bike.slopeFwd > 0.95) || (Math.Abs(bike.speed) < 1.5 && bike.slopeFwd > 0.8)))
                Sim.botSwT = 2.2;
            if (Sim.botSwT > 0)
            {
                Sim.botSwT -= dt;
                V2 gSw = World.GradAt(bike.x, bike.z);
                double latSw = gSw.x * Math.Cos(bike.yaw) - gSw.z * Math.Sin(bike.yaw);
                // latSw>0: гора по правую сторону — змейка уводит влево
                bk.steer = latSw > 0 ? -1 : 1; bk.lean = 0; bk.gas = true; bk.brake = false;
                return;
            }
            // объезд: пробы впереди по курсу
            double fx = Math.Sin(bike.yaw), fz = Math.Cos(bike.yaw);
            Blocked blocked = null;
            double spd = Math.Abs(bike.speed);
            for (double pd = 5; pd <= 13 + spd * 0.6; pd += 4)
            {
                double px = bike.x + fx * pd, pz = bike.z + fz * pd;
                // вода впереди — блок только с суши
                if (blocked == null && World.HAt(px, pz) < World.SEA + 0.15 && World.HAt(bike.x, bike.z) >= World.SEA + 0.15)
                    blocked = new Blocked { x = px, z = pz, r = 2.5, water = true };
                // вертикальная стена впереди (круче 1.55) — только вне коридора
                if (blocked == null && !onTrack)
                {
                    V2 gA = World.GradAt(px, pz);
                    if (gA.x * fx + gA.z * fz > 1.55) blocked = new Blocked { x = px, z = pz, r = 2.5, steep = true };
                }
                if (blocked == null && Sim.props != null)
                    Sim.props.Near(px, pz, p =>
                    {
                        if (blocked != null) return;
                        double ddx = px - p.x, ddz = pz - p.z;
                        if (Math.Sqrt(ddx * ddx + ddz * ddz) < p.r + 1.4) blocked = new Blocked { x = p.x, z = p.z, r = p.r };
                    });
                if (blocked != null) break;
            }
            bool nearTr = onTrack;
            // проп впереди: даём боту обезд по waypoint сразу
            if (blocked != null && !blocked.steep && !blocked.water && Sim.Auto && !Sim.botHitP.HasValue)
            {
                Sim.botHitP = new V2(blocked.x, blocked.z); Sim.botHitT = 16; Sim.botHitSide = 0; Sim.botRevT = 1.2;
            }
            if (blocked != null && (!nearTr || blocked.steep))
            {
                double side = (bike.x - blocked.x) * (-fz) + (bike.z - blocked.z) * fx;
                if (blocked.water)
                {
                    // лагуна: уводимся в более сухую сторону
                    double hl = World.HAt(bike.x - fz * 12, bike.z + fx * 12), hr = World.HAt(bike.x + fz * 12, bike.z - fx * 12);
                    side = hl >= hr ? 1 : -1;
                }
                else if (blocked.steep)
                {
                    // стена: уводимся в более низкую сторону
                    double hl2 = World.HAt(bike.x - fz * 14, bike.z + fx * 14), hr2 = World.HAt(bike.x + fz * 14, bike.z - fx * 14);
                    side = hl2 < hr2 ? 1 : -1;
                }
                bk.steer = M.Clamp(bk.steer + (side > 0 ? -1 : 1), -1, 1);
                bk.gas = false;
                if (spd > 16) bk.brake = true;
                // упёрся носом намертво: 2 с почти без движения — откат и разворот
                if (Math.Abs(bike.speed) < 1) { Sim.botSlowT += dt; if (Sim.botSlowT > 2) { Sim.botEsc = 2.0; Sim.botSlowT = 0; } }
                else Sim.botSlowT = 0;
            }
            else Sim.botSlowT = 0;
            // застрял у препятствия/склон: откатиться назад и развернуться
            if (Sim.botEsc > 0)
            {
                Sim.botEsc -= dt;
                bk.gas = false; bk.brake = true;
                // отъезд назад: задний ход реверсирует реакцию руля, поэтому
                // знак противоположен обычному прицеливанию
                bk.steer = d > 0 ? -1 : 1; bk.lean = 0;
                return;
            }
            // застревание по прогрессу: нет движения к цели 8 с — откат и разворот.
            // на ветке прогресс меряем к выбранному концу, а не к цели: ветка —
            // объезд, и дистанция до цели по дороге может plateau/расти
            // (smoke37: botEsc каждые 8 с подкидывал развороты в качании)
            double dtgt;
            if (tf.ti > 0)
            {
                Track TRp = World.TRACKS[tf.ti];
                TrackPt eEnd = travDir > 0 ? TRp.PTS[TRp.PTS.Count - 1] : TRp.PTS[0];
                double eex = bike.x - eEnd.x, eez = bike.z - eEnd.z;
                dtgt = Math.Sqrt(eex * eex + eez * eez);
            }
            else dtgt = Sim.DistTo(bike, tgt);
            if (dtgt < Sim.botBest - 1.5) { Sim.botBest = dtgt; Sim.botBestT = 0; }
            else { Sim.botBestT += dt; if (Sim.botBestT > 8 && dtgt > 12) { Sim.botEsc = 2.5; Sim.botBestT = 0; Sim.botBest = 1e9; } }
        }

        static double SEA_LAND() { return World.SEA + 0.15; }
    }
}