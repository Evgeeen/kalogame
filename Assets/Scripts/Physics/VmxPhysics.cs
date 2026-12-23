// Состояние байка, задачи и игровой слой. Динамика мопеда — нативная,
// нативный мопед живёт в VmxVehicle (Rigidbody + raycast-подвес); js-порт
// voxel-mx.html вырезан, здесь остались только игровые правила:
// краш-триггеры рельефа, коллизии пропов, портаж-подсказки, ремонт,
// повреждения, задачи, тайники и трюковая оценка приземления.
using System;
using System.Collections.Generic;

namespace Vmx
{
    public class Bike
    {
        public double x, z, yaw;
        public double speed, yOff, vy;
        public bool air;
        public double prevGh, groundY, slopeFwd, slip;
        // хард-эндуро: баланс на боковом склоне (-1..1), глохнет на подъёме,
        // срыв передней на спуске, рейт-лимит микро-подскока на камнях
        public double balance, bogT, washT, hopT;
        public double leanVis, crashT, steerSm;
        public double damage; public double lastAir = -99, airT, airPeak;
        public double sf, sfv, sr, srv, prevSl; // подвеска: ход и скорость перед/зад
        public double wheelie;
        // курвы: whAng — тангаж на заднем колесе (рад, 0 = оба колеса на земле),
        // whVel — скорость его роста; wShift — перенос веса (+1 вперёд, −1 назад)
        public double whAng, whVel, wShift;
        // C1-C3: drift — превышение бокового сцепления (0..1, камера/звук);
        // loadF/loadR — доля веса на переднем/заднем колесе (продольный
        // перенос веса), aLong — сглаженное продольное ускорение;
        // suspV — скорость удара подвески (мелкая тряска камеры), prevSpd
        public double drift, aLong, loadF = 0.45, loadR = 0.55, suspV, prevSpd;
        // R2-5 (план §9 эт.C): НЕОГРАНИЧЕННЫЕ доли веса на колёсах (fz/(m·g)
        // до клампов 0.05..0.85 / 0.15..0.95). loadF/loadR клампятся — они
        // входят в физику (fzF/fzR VmxVehicle) и в гейт loadSum 1.0±0.03;
        // в транзиентах (торможение, застревание) реальные доли уходят за
        // кламп (corner: loadF зажат 0.85 при реальном ~1.1; wet1 в яме:
        // loadR 0.22-0.47 при реальном ниже) — CSV-колонки на них врали.
        // Телеметрия (CSV) — на raw.
        public double loadFraw = 0.45, loadRraw = 0.55;
        public double flipRot, whipRot; public int combo; public double comboT;
        public double stuckT, repairT, stuckX, stuckZ;
        public bool onFoot; public int phint = -1; // портаж
        public double ckX, ckZ;                     // checkpoint
        public bool whoopsIn; public int flagIdx;
        public int cans, score;
        public double runT, taskT;
    }

    public class TaskDef
    {
        public string n;
        public Func<PtH> tgt;
        public Func<Bike, bool> chk;
        public Func<PtH> sp; // доп. точка спавна (кершер)
    }

    // gearUp/gearDown (этап 4б, ТЗ §11.2): ручные команды передач. Фронт
    // нажатия (VmxGame.ReadInput GetKeyDown, Shift — вверх, LeftControl —
    // вниз), потребляются Transmission.Step (нажатие = ровно одно
    // переключение); НЕ сбрасываются пофреймово — иначе команда теряется
    // на кадрах без физшага при >100 fps. Каналов сцепления/передач у
    // бота нет — автопереключения работают как прежде.
    public class PlayerKeys { public bool gas, brake, steerL, steerR, leanL, leanR, weightF, weightB, jump, stand; public double touchSteer; public bool gearUp, gearDown; }
    public class BotKeys { public bool gas, brake; public double steer, lean, wshift; }

    public struct WhoopsCoord { public double t, s, len; }

    public static class Sim
    {
        public const double ACC = 8.0, BRK = 22, DRAGK = 1.1, GRAV = 22, JUMP_V = 7.5, SPEED_MAX0 = 25, SLIP = 1.5;

        public static Bike bike = new Bike();
        public static int taskIdx;
        public static string state = "menu";      // menu|play|pause|done
        public static double shake, slowT;
        public static List<TaskDef> TASKS = new List<TaskDef>();
        public static double[] bestTimes = new double[8]; // NaN = нет рекорда

        // ввод: pk — игрок, bk — бот (или авто)
        public static PlayerKeys pk = new PlayerKeys();
        public static BotKeys bk = new BotKeys();

        // память бота (общая с физикой: краши о пропы, портаж)
        public static double botEsc, botBest = 1e9, botBestT, botAvoidT, botAvoidSide = 1, botKerT, botSwT, botRevT, botSlowT, botPortT, botPortDir = 1;
        public static V2? botHitP; public static double botHitT; public static int botHitSide;

        // коллизии пропов — хэш из построенных чанков
        public static PropHash props;

        // колбэки в UI/звук/лог
        public static Action<string> OnToast, OnLog, OnSfx;
        public static Action OnCachesChanged, OnDone;
        public static Action<string> OnRespawnUi;
        public static bool NoDamage;   // hash nocard
        public static bool Auto;       // hash auto
        public static bool BotLog;     // hash botlog

        // Сброс статического состояния при входе в Play (Enter Play Mode
        // Options, Domain Reload off): все поля — ровно как в field-
        // инициализаторах, чтобы домен-переживающая статика вела себя как
        // свежая. Вызывается из VmxHooks (SubsystemRegistration), ТЗ §28.5.
        public static void Reset()
        {
            bike = new Bike();
            taskIdx = 0;
            state = "menu";
            shake = 0; slowT = 0;
            TASKS.Clear();
            bestTimes = new double[8];
            pk = new PlayerKeys();
            bk = new BotKeys();
            botEsc = 0; botBest = 1e9; botBestT = 0;
            botAvoidT = 0; botAvoidSide = 1; botKerT = 0; botSwT = 0;
            botRevT = 0; botSlowT = 0; botPortT = 0; botPortDir = 1;
            botHitP = null; botHitT = 0; botHitSide = 0;
            props = null;
            OnToast = null; OnLog = null; OnSfx = null;
            OnCachesChanged = null; OnDone = null; OnRespawnUi = null;
            NoDamage = false; Auto = false; BotLog = false;
        }

        public static void Log(string s) { if (BotLog && OnLog != null) OnLog(s); }
        public static void Toast(string s) { if (OnToast != null) OnToast(s); }
        public static void Sfx(string tag) { if (OnSfx != null) OnSfx(tag); }

        public static double DistTo(Bike b, PtH p) { double dx = b.x - p.x, dz = b.z - p.z; return Math.Sqrt(dx * dx + dz * dz); }

        // MCP-мост (Assets/Editor/VmxMcpBridge.cs): пока VmxMcpHook.Active,
        // override ввода накладывается на pk в ЕДИНСТВЕННОМ месте, откуда его
        // читают и игра (VmxGame), и полигон (VmxLabScene), и дриль — иначе
        // hook жил бы только в одном из драйверов сцены. Вызов в геттерах:
        // однократные gearUp/gearDown/jump потребляются первым вызовом кадра.
        static void ApplyHook() { if (VmxMcpHook.Active) VmxMcpHook.Apply(pk); }

        public static bool CurGas() { ApplyHook(); return pk.gas || bk.gas; }
        public static bool CurBrake() { ApplyHook(); return pk.brake || bk.brake; }
        public static double CurSteer() { ApplyHook(); return M.Clamp(((pk.steerR ? 1 : 0) - (pk.steerL ? 1 : 0)) + pk.touchSteer + bk.steer, -1, 1); }
        public static double CurLean() { ApplyHook(); return M.Clamp(((pk.leanR ? 1 : 0) - (pk.leanL ? 1 : 0)) + bk.lean, -1, 1); }
        // перенос веса вперёд/назад: ↑ стрелка = вперёд (+1), ↓ стрелка = назад (−1)
        public static double CurWeight() { ApplyHook(); return M.Clamp(((pk.weightF ? 1 : 0) - (pk.weightB ? 1 : 0)) + bk.wshift, -1, 1); }
        // стойка райдера (этап 4а, ТЗ §10): COM выше, баланс иначе (RiderMass).
        // Канала у бота нет — бот всегда сидит
        public static bool CurStand() { ApplyHook(); return pk.stand; }

        public static void AddDamage(double v)
        {
            if (NoDamage && v > 0) return;
            bike.damage = M.Clamp(bike.damage + v, 0, 1);
        }

        public static WhoopsCoord WhoopsCoordOf(Bike b)
        {
            FeatureBox R = World.WHO[0];
            double t = (b.x - R.x) * Math.Cos(R.yaw) + (b.z - R.z) * Math.Sin(R.yaw);
            double s = -(b.x - R.x) * Math.Sin(R.yaw) + (b.z - R.z) * Math.Cos(R.yaw);
            return new WhoopsCoord { t = t, s = s, len = R.len };
        }

        public static void InitTasks()
        {
            if (TASKS.Count > 0) return;
            bestTimes = new double[] { double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN };
            // порядок задач = порядок целей вдоль НОВОГО маршрута (t по колее,
            // замер дампа 105): озеро ~850, whoops ~1145, перевал ~1490,
            // керфер ~1810, ритм ~2190, маяк ~2575, флаги ~2960, вершина ~3670.
            // На смоках101 старый порядок (маяк первым) гнал бота на 1.9 км назад
            // за озером и т.д. — ~9 км вместо 3.2. Керфер — индекс 3: special-case
            // бота (VmxBot taskIdx==3)
            TASKS = new List<TaskDef>
            {
                new TaskDef {
                    n = "Доберись до озера",
                    tgt = () => World.LAKEPT,
                    chk = b => DistTo(b, World.LAKEPT) < 10
                },
                new TaskDef {
                    n = "Пройди whoops-грёнка без краша",
                    tgt = () => { FeatureBox W = World.WHO[0]; return new PtH(W.x + Math.Cos(W.yaw) * W.len, W.z + Math.Sin(W.yaw) * W.len); },
                    chk = b => {
                        WhoopsCoord w = WhoopsCoordOf(b);
                        if (w.t > 2 && w.t < w.len - 2 && Math.Abs(w.s) < World.WHO[0].w) b.whoopsIn = true;
                        if (b.whoopsIn && w.t > w.len - 8 && Math.Abs(w.s) < World.WHO[0].w + 3) return true;
                        return false;
                    }
                },
                new TaskDef {
                    n = "Заберись на перевал",
                    tgt = () => World.PASS,
                    chk = b => DistTo(b, World.PASS) < 15 && World.HAt(b.x, b.z) > Math.Max(15, World.PASS.h - 12)
                },
                new TaskDef {
                    n = "Перелети ущелье по керферу",
                    tgt = () => World.KERFAR,
                    sp = () => new PtH(World.KER.x - World.KER.px * 24, World.KER.z - World.KER.pz * 24),
                    chk = b => DistTo(b, World.KERFAR) < 13 && (b.runT - b.lastAir < 8)
                },
                new TaskDef {
                    n = "Перелети таблицу ритм-секции",
                    tgt = () => { FeatureBox R = World.RHY[0]; return new PtH(R.x + Math.Cos(R.yaw) * R.len, R.z + Math.Sin(R.yaw) * R.len); },
                    chk = b => {
                        FeatureBox R = World.RHY[0];
                        double t = (b.x - R.x) * Math.Cos(R.yaw) + (b.z - R.z) * Math.Sin(R.yaw);
                        double s = -(b.x - R.x) * Math.Sin(R.yaw) + (b.z - R.z) * Math.Cos(R.yaw);
                        return t > R.len - 14 && t < R.len + 6 && Math.Abs(s) < R.w + 4 && (b.runT - b.lastAir < 8);
                    }
                },
                new TaskDef {
                    n = "Доберись до маяка",
                    tgt = () => World.LIGHT,
                    chk = b => DistTo(b, World.LIGHT) < 10
                },
                new TaskDef {
                    n = "Обойди все флаги лесной петли",
                    tgt = () => World.FLAGS[Math.Min(bike.flagIdx, World.FLAGS.Count - 1)],
                    chk = b => {
                        if (b.flagIdx < World.FLAGS.Count)
                        {
                            PtH f = World.FLAGS[b.flagIdx];
                            if (DistTo(b, f) < 7)
                            {
                                b.flagIdx++;
                                Sfx("flag");
                                Log("FLAG " + b.flagIdx);
                                if (b.flagIdx >= World.FLAGS.Count) return true;
                            }
                        }
                        return false;
                    }
                },
                new TaskDef {
                    n = "Финишная вышка на вершине",
                    tgt = () => World.PEAK,
                    chk = b => DistTo(b, World.PEAK) < 18 && World.HAt(b.x, b.z) > World.PEAK.h - 8
                }
            };
        }

        public static void SaveBest(int i, double t)
        {
            if (double.IsNaN(bestTimes[i]) || t < bestTimes[i]) bestTimes[i] = t;
        }

        // тайники: проверка подбора (ездой и пешком — байк в руках)
        public static void CheckPickups()
        {
            Bike b = bike;
            for (int ci = 0; ci < Caches.CACHES.Count; ci++)
            {
                if (Caches.CacheGot[ci]) continue;
                CacheDef C = Caches.CACHES[ci];
                double dx = b.x - C.x, dz = b.z - C.z;
                if (Math.Sqrt(dx * dx + dz * dz) < 2.4 && Math.Abs(b.yOff) < 2.5)
                {
                    Caches.CacheGot[ci] = true;
                    int n = World.CacheCount();
                    b.score += 50;
                    Toast("ТАЙНИК " + n + "/5 НАЙДЕН +50");
                    Sfx("trick");
                    if (OnCachesChanged != null) OnCachesChanged();
                    if (n >= 5) { b.score += 200; Toast("ВСЕ ТАЙНИКИ НАЙДЕНЫ +200"); Sfx("task"); }
                    if (BotLog) Log("CACHE " + n + "/5 at " + C.n);
                }
            }
        }

        public static void TaskDone(int i)
        {
            TaskDef t = TASKS[i];
            bike.score += 100; bike.cans += 1;
            SaveBest(i, bike.taskT);
            Toast("ЗАДАЧА ВЫПОЛНЕНА: " + t.n);
            Sfx("task");
            Log("TASK DONE " + i + " t=" + bike.taskT.ToString("F1"));
            PtH tgt = t.tgt();
            bike.ckX = tgt.x; bike.ckZ = tgt.z;
            taskIdx++;
            bike.taskT = 0;
            bike.whoopsIn = false;
            if (taskIdx >= TASKS.Count) FinishGame();
        }

        public static void FinishGame()
        {
            state = "done";
            if (OnDone != null) OnDone();
            Log("ALL TASKS DONE score=" + bike.score);
        }

        public static void Respawn(string why)
        {
            // fix-2 диагностика: позиция В МОМЕНТ респавна (до телепорта к
            // чекпоинту). Лаб-обработчик (OnRespawnUi) логирует уже телепорт-
            // нутую позицию (чекпоинт в лабе = спавн), реальное место залипания
            // терялось — «ЗАСТРЯЛ at -298,-300» указывало на спавн, а не на
            // грунт, где байк встал
            UnityEngine.Debug.Log("RESPAWN-PRE " + why + " at " + bike.x.ToString("F1") + "," +
                      bike.z.ToString("F1") + " v=" + bike.speed.ToString("F1") +
                      " stuckT=" + bike.stuckT.ToString("F1"));
            // повтор секции: на главной колее — к началу ближайшей секции позади
            TrackFrame tf = World.TrackFrame2(bike.x, bike.z);
            double rx = bike.ckX, rz = bike.ckZ; bool hasR = false; double ryaw = 0;
            if (tf.ti == 0 && World.SECTIONS.Count > 0)
            {
                double stT = tf.t - 8, best = -1;
                for (int i = 0; i < World.SECTIONS.Count; i++) if (World.SECTIONS[i] <= stT && World.SECTIONS[i] > best) best = World.SECTIONS[i];
                if (best >= 0)
                {
                    TrackPt rp = World.TrackPointAt(0, best), rq = World.TrackPointAt(0, best + 6);
                    rx = rp.x; rz = rp.z; ryaw = Math.Atan2(rq.x - rp.x, rq.z - rp.z); hasR = true;
                }
            }
            bike.x = rx; bike.z = rz; bike.onFoot = false;
            if (hasR) bike.yaw = ryaw;
            else
            {
                PtH tgt = taskIdx < TASKS.Count ? TASKS[taskIdx].tgt() : new PtH(0, 0);
                bike.yaw = Math.Atan2(tgt.x - bike.x, tgt.z - bike.z);
            }
            bike.speed = 0; bike.yOff = 0; bike.vy = 0; bike.air = false; bike.crashT = 0; bike.stuckT = 0;
            bike.steerSm = 0;
            bike.slip = 0; bike.balance = 0; bike.bogT = 0; bike.washT = 0; bike.hopT = 0;
            bike.stuckX = bike.x; bike.stuckZ = bike.z;
            bike.flipRot = 0; bike.whipRot = 0;
            bike.prevGh = World.HAt(bike.x, bike.z);
            if (VmxVehicle.Inst != null) VmxVehicle.Inst.Place(bike.x, bike.z, bike.yaw);
            Toast("ВОЗРОЖДЕНИЕ: " + why);
            if (OnRespawnUi != null) OnRespawnUi(why);
            Log("RESPAWN " + why + " at " + bike.x.ToString("F0") + "," + bike.z.ToString("F0"));
        }

        public static double Speed0(Bike b) { return b.speed; }

        // Игровой шаг: раз в кадр из VmxGame. Интегрирование движения — в
        // VmxVehicle.FixedUpdate; здесь только правила поверх готового состояния.
        public static void SimStep(double dt)
        {
            Bike b = bike;
            if (b.crashT > 0) b.crashT -= dt;
            if (b.comboT > 0) { b.comboT -= dt; if (b.comboT <= 0) b.combo = 0; }
            if (!b.onFoot)
            {
                double fx = Math.Sin(b.yaw), fz = Math.Cos(b.yaw);
                bool wallUp = b.slopeFwd > SLIP && !b.air;
                // слишком крутой спуск: переднее колесо разгружается — washout
                if (!b.air && b.crashT <= 0 && b.speed > 12 && b.slopeFwd < -1.05 &&
                    World.HAt(b.x, b.z) - World.HAt(b.x + fx * 4, b.z + fz * 4) > 4.5)
                {
                    b.crashT = 1.0;
                    if (VmxVehicle.Inst != null) VmxVehicle.Inst.DampSpeed(0.4);
                    AddDamage(0.1);
                    shake = Math.Min(1, shake + 0.5); Sfx("crash");
                    // HIT-* пишутся всегда (не под botlog): по логу видно,
                    // какой именно триггер сработал, когда игрок говорит
                    // «врезался в невидимое»
                    UnityEngine.Debug.Log("HIT washout sl=" + b.slopeFwd.ToString("F2") + " sp=" + b.speed.ToString("F1") + " at " + b.x.ToString("F0") + "," + b.z.ToString("F0"));
                }
                // монолит — вертикальная грудка: байк отскакивает назад
                if (!b.air && b.crashT <= 0 && wallUp && b.speed > 5 && World.HardWallNear(b.x, b.z))
                {
                    b.crashT = 0.9;
                    if (VmxVehicle.Inst != null) VmxVehicle.Inst.KickBack(2);
                    AddDamage(0.08); shake = 1; Sfx("crash");
                    botHitP = new V2(b.x, b.z); botHitT = 10; botHitSide = 0; botRevT = 1.5;
                    UnityEngine.Debug.Log("HIT hardwall at " + b.x.ToString("F0") + "," + b.z.ToString("F0"));
                }
                // пропы: быстрый удар — краш, медленный тык в сторону
                if (!b.air)
                {
                    Prop hit = null, hitP = null; double sp0 = Math.Abs(b.speed);
                    if (props != null)
                        props.Near(b.x, b.z, p =>
                        {
                            if (hit != null) return;
                            double dx = b.x - p.x, dz = b.z - p.z;
                            double d = Math.Sqrt(dx * dx + dz * dz);
                            // кольцо удара r+0.25, было r+0.7: лишние 0.45 м
                            // вокруг ствола были невидимыми — байк «врезался
                            // во что-то» рядом с деревом на пустом месте
                            if (d < p.r + 0.25)
                            {
                                if (sp0 > 5) { hit = p; hitP = p; }
                                else
                                {
                                    double px = dx / (d != 0 ? d : 1), pz = dz / (d != 0 ? d : 1);
                                    if (VmxVehicle.Inst != null) VmxVehicle.Inst.PushTo(p.x + px * (p.r + 0.25), p.z + pz * (p.r + 0.25));
                                    if (Auto && botHitP == null) { botHitP = new V2(p.x, p.z); botHitT = 16; botHitSide = 0; botRevT = 1.2; }
                                }
                            }
                        });
                    if (hit != null)
                    {
                        b.crashT = 1.1;
                        if (VmxVehicle.Inst != null) VmxVehicle.Inst.KickBack(1.5);
                        AddDamage(0.06 + Math.Min(0.2, sp0 * 0.006));
                        shake = 1;
                        b.whoopsIn = false;
                        Sfx("crash");
                        // тот же камень второй раз — помним дольше
                        bool sameP = botHitP.HasValue && Math.Sqrt((hitP.x - botHitP.Value.x) * (hitP.x - botHitP.Value.x) + (hitP.z - botHitP.Value.z) * (hitP.z - botHitP.Value.z)) < 4;
                        botHitP = new V2(hitP.x, hitP.z); botHitT = sameP ? 26 : 16; botHitSide = 0; botRevT = 1.9;
                        UnityEngine.Debug.Log("HIT prop sp=" + sp0.ToString("F1") + " at " + b.x.ToString("F0") + "," + b.z.ToString("F0") +
                            " prop=" + hitP.x.ToString("F1") + "," + hitP.z.ToString("F1") + " r=" + hitP.r);
                    }
                }
                // подсказка портажа: у блокирующего препятствия — напоминание про F
                for (int hi = 0; hi < World.CR_HARD.Count; hi++)
                {
                    HardDef HO = World.CR_HARD[hi];
                    double hrd = HO.ridge ? 9 : HO.r + 5;
                    double dx = b.x - HO.x, dz = b.z - HO.z;
                    if (Math.Sqrt(dx * dx + dz * dz) < hrd && b.phint != hi)
                    {
                        b.phint = hi;
                        Toast("F — ПОРТАЖ: слезь и протащи байк" + (HO.gapW >= 3.4 ? " (или найди щель)" : ""));
                        break;
                    }
                }
                // ремонт у верстака
                double wdx = b.x - World.WBENCH.x, wdz = b.z - World.WBENCH.z;
                bool nearWB = Math.Sqrt(wdx * wdx + wdz * wdz) < 3.5;
                if (nearWB && CurBrake() && Math.Abs(b.speed) < 1)
                {
                    b.repairT += dt;
                    if (b.repairT >= 1)
                    {
                        b.damage = 0; b.repairT = 0;
                        Toast("БАЙК ПОЧИНЕН");
                        Sfx("task");
                        Log("REPAIRED");
                    }
                }
                else b.repairT = 0;
            }
            if (b.damage >= 1) { Respawn("БАЙК РАЗБИТ"); b.damage = 0.5; }
            // задачи
            if (taskIdx < TASKS.Count)
            {
                if (TASKS[taskIdx].chk(b)) TaskDone(taskIdx);
            }
            // тайники
            CheckPickups();
            // ft=1 в hash — покадровая телеметрия (диагностика)
            if (VmxHooks.FTrace)
            {
                VmxVehicle vv = VmxVehicle.Inst;
                UnityEngine.Debug.Log("FT sp=" + b.speed.ToString("F2") + " slF=" + b.slopeFwd.ToString("F2") +
                    " gas=" + (CurGas() ? 1 : 0) + " brk=" + (CurBrake() ? 1 : 0) +
                    " air=" + (b.air ? 1 : 0) + " cT=" + b.crashT.ToString("F2") +
                    " x=" + b.x.ToString("F1") + " z=" + b.z.ToString("F1") +
                    (vv != null ? " rpm=" + vv.dbgRpm.ToString("F0") + " g=" + vv.dbgGear +
                        " slip=" + vv.dbgSlip.ToString("F2") +
                        " trF=" + vv.dbgTravelF.ToString("F2") + " trR=" + vv.dbgTravelR.ToString("F2")
                        : ""));
            }
        }

        public static void TrickLand(Bike b)
        {
            bool hasTrick = b.airT > 0.55 || Math.Abs(b.flipRot) > 0.3 || Math.Abs(b.whipRot) > 1.2;
            if (!hasTrick) { b.flipRot = 0; b.whipRot = 0; return; }
            double fdev = M.AngWrap(b.flipRot);
            int fr = (int)Math.Round(b.flipRot / (2 * Math.PI));
            double w = Math.Abs(b.whipRot);
            bool ok = Math.Abs(fdev) < 1.0;
            b.flipRot = 0; b.whipRot = 0;
            if (!ok)
            {
                // приземление недовёрнувшимся: падение
                b.crashT = Math.Max(b.crashT, 0.9);
                if (VmxVehicle.Inst != null) VmxVehicle.Inst.DampSpeed(0.35);
                AddDamage(0.07 + Math.Min(0.15, Math.Abs(fdev) * 0.05));
                shake = Math.Min(1, shake + 0.5);
                Sfx("crash");
                b.combo = 0; b.comboT = 0;
                Toast("ПРИЗЕМЛЕНИЕ ПРОВАЛЕНО");
                Log("TRICKFAIL fdev=" + fdev.ToString("F2"));
                return;
            }
            int pts = 0; List<string> names = new List<string>();
            if (fr != 0)
            {
                pts += Math.Abs(fr) * 150;
                names.Add((fr < 0 ? "БЭКФЛИП" : "ФРОНТФЛИП") + (Math.Abs(fr) > 1 ? " ×" + Math.Abs(fr) : ""));
            }
            int wh = (int)Math.Floor(w / Math.PI);
            if (wh > 0) { pts += wh * 70; names.Add("ВИП"); }
            if (names.Count > 0) pts += (int)Math.Floor(b.airT * 25);
            else if (b.airT > 1.2) { pts = 60; names.Add("BIG AIR"); }
            if (pts <= 0) return;
            if (b.comboT > 0) b.combo = Math.Min(5, b.combo + 1); else b.combo = 1;
            b.comboT = 9;
            pts *= b.combo;
            b.score += pts;
            string msg = string.Join(" + ", names.ToArray()) + " +" + pts;
            if (b.combo > 1) msg = "КОМБО ×" + b.combo + " " + msg;
            Toast(msg);
            Sfx("trick");
            Log("TRICK " + msg);
        }
    }
}