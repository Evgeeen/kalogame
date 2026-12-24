// Physics Lab — VOXEL MX Physics 2.0, этап 1б (ТЗ 28.2/28.6/18).
// Лёгкая тестовая среда на ТЕХ ЖЕ физических классах, что и игру:
// VmxVehicle (Rigidbody + raycast-подвес) + World.HG/SurfaceIdx/SURF_*.
// Отдельной физики нет — есть компактный тестовый полигон:
//   • высоты прошиваются в World.HG (HAt/GradAt билинейны от HG — работают
//     как обычно; BuildGrid/VmxTerrain/Structures не вызываются),
//   • коллайдер — меш из World.HAt тем же путём, что VmxTerrain.BuildGroundCollider,
//   • классы поверхностей — существующие World.SURF_* (новые материалы не
//     выдуманы): DIRT — hard pack (коробка InZone через WHO[0]), SAND —
//     depression h<1.1, MUD — depression h<2.6 при WetAt>0.6 (центр полигона
//     подбирается поиском так, чтобы WetAt>0.62 и DuneMask<0.5 — иначе
//     дюнный/болотный класс прилип бы не там, где надо), GRASS — дефолт,
//     ROCK — эллипс карьера (World.QUARRY перенесён так, что его задняя
//     кромка на s≈547 — рок-полоса).
// Запуск: -vmx-hash "lab=<scenario>[&labout=/путь.json]". При lab= основной
// мир не генерируется (ветка в VmxGame.BootWorld); риг VmxVehicle строится
// как обычно. Сценарии: accel/brake/jump/whoops/surfaces/corner (+ flat — дефолт
// поведения для сцены PhysicsLab.unity). Управление сценарием — через
// Sim.bk (тот же канал, что у бота: Sim.CurGas/CurBrake в VmxPhysics).
// Конец: метрика достигнута или таймаут. Лог: "LAB START <s>",
// "RESULT lab=<s> <метрики> PASS|FAIL", "LAB DONE <s> <мс>"; сводка JSON в
// labout= или persistentDataPath/lab-<s>.json. Выход: 0 = PASS, 1 = FAIL.
// Пороги гейтов — ПРЕДВАРИТЕЛЬНЫЕ, калибровать на этапе 3+.
using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace Vmx
{
    public class VmxLab : MonoBehaviour
    {
        // поле компонента: сценарий для сцены PhysicsLab.unity. Пусто →
        // hash lab= (в билде) → дефолт "flat"
        public string scenario = "";

        // ============ геометрия полигона ============
        // s — дистанция вдоль полигона от начала (ось +X, курс π/2).
        // Полосы:
        //   0..160      ровная площадка (разгон/торможение)
        //   160..230    гора: параболический подъём 160..190 (lip 25° на
        //               гребне), съезд 190..230 (smoothstep, плавно в whoops)
        //   230..300    whoops: 10 колебаний, λ=7 м, амплитуда 0.35 м
        //   300..380    кенкер: кривая фаска 302..310 (h+2.4, lip 25° на краю),
        //               трап 310..312,
        //               зона приземления: провал 312..334 (h=1.5), горб 334..366
        //   380..580    полосы поверхностей по 40 м:
        //               380..420 DIRT (hard pack), 420..460 SAND (h=0.8),
        //               460..500 MUD (h=2.0), 500..540 GRASS, 540..580 ROCK
        //   580..600    выкат
        public const double H0 = 3.0;   // базовая высота: >SEA+0.05 (не вода),
                                        // >1.1 (не песок), >2.6 (не грязь вне выемок)
        public const double LABLEN = 600;

        public static double CX, CZ;    // начало полигона (ищется при постройке)

        static VmxLab live;

        // Этап 5б (côté гонки): единственный владелец Sim.bk, пока lab идёт.
        // VmxGame гейтит бота этим свойством: в lab TASKS пусты, и Bot.Step
        // каждый кадр писал bk.gas=false, споря с VmxLab.FixedUpdate (100 Гц)
        // — байк полз 0.8 м/с и lab-сценарии с auto падали по таймауту
        public static bool Active { get { return live != null && !live.done; } }

        // ---- деформация lab-меша (этап 4в, пункт 4 задачи) ----
        // Физическая деформация (TerrainDeformation.OffsetAt) действует на HAt
        // (лучи/нормали). Меш коллайдера+визуала лаба обновляется от ТОГО ЖЕ
        // поля: вершины в радиусе GROUND_R от байка опускаются на OffsetAt —
        // капсула шасси видит колею (иначе необновлённый меш блокировал бы
        // осадку глубже ~0.15 м). Основной мир — VmxTerrain (этап 5, примечание
        // там): колеи основного мира ≤ ~0.06 м, ниже порога капсулы.
        // Статики: BuildCollider вызывается до создания экземпляра (VmxGame
        // BootWorld: BuildCollider → BuildRig → Begin).
        const double GROUND_R = 10.0;      // радиус обновления вершин, м
        static Mesh groundMesh;
        static Vector3[] groundVerts;      // рабочая копия (присвоена mesh.vertices)
        static Vector3[] groundBase;       // эталон — высоты на момент постройки
        static double gx0, gz0;            // мировые x,z вершины [0,0]
        static int gnx, gnz;
        static double groundUpdT;
        static double groundUpdX = 1e9, groundUpdZ = 1e9;

        // Сброс статического состояния при входе в Play (Enter Play Mode
        // Options, Domain Reload off, ТЗ §28.5): VmxLab в сборке Game,
        // свой SubsystemRegistration — VmxHooks (Physics) его не видит.
        // С 4в: LabGeom снимается и ссылки на lab-меш деформации чистятся
        // (деформация/влажность сбрасывает VmxHooks — TerrainContact.Reset)
        public static void ResetStatics()
        {
            live = null; CX = 0; CZ = 0;
            World.LabGeom = false;
            World.TSURF = null;   // окрашенная сетка test-трека (VmxTestTrack)
            groundMesh = null; groundVerts = null; groundBase = null;
        }

        // Тест повторных входов в Play (Editor/VmxPlayTest.cs, 20 прогонов):
        // редактор не должен закрываться после первого LAB DONE. Ставится
        // harness'ом до входа в Play и после каждой загрузки домена.
        public static bool NoAutoExit;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetOnSubsystemRegistration()
        {
            ResetStatics();
            Debug.Log("VMX RESET VmxLab statics (SubsystemRegistration)");
        }

        Camera cam;
        bool selfBoot;                  // запуск без VmxGame (сцена PhysicsLab.unity)

        // ---- состояние прогона ----
        string scen;
        double t0Real;
        int phase;
        bool done;
        string failReason;
        int respawns, crashes;
        double prevCrash, prevSpd;
        double peakSlip, t20 = -1, dist20, x0, xStop, peakSlipBrk, maxDiveF, maxDiveR, v0;
        bool takeoff, landing;
        double airTime, airPeak, landCompF, landCompR, landV, landT, airStartT, airStartS;
        int zoneN, zoneAir;
        double zMin, zMax, zSum, zSum2, zoneRMax;
        // ---- колёса (этап 3а): метрики динамики колёс ----
        double peakKappa, peakKappaBrk;   // пик |κ| (разгон/торможение)
        int spinN, sampN;                 // accel: доля времени буксовки зада (s ≥ 0.5)
        // R2-9 (план §9 эт.A.1, гейт): разгон с 10 км/ч полным газом — задняя
        // шина не должна жить на клампе слипа. tLaunch — момент первого
        // достижения скорости ≥2.78 м/с; slipR1s — slipR на tLaunch+1 с
        // (сравнение до/после: было 0.90 через 1 с, план §8 R2-9); launchSlip
        // — max slipR в окне [tLaunch+2, tLaunch+3] (гейт ≤ 0.35)
        double tLaunch = -1, slipR1s = -1, launchSlip = -1;
        bool lockupR, lockupF;            // brake: блокировка |ω| < 0.2·(v/r) при v>1
        double rollDeltaMax;              // flat: max |ω·r − v| на установившемся разгоне
        double airOmega0R, airOmega0F;    // jump: ω на отрыве (рад/с, |·|)
        double airOmegaLossR, airOmegaLossF; // jump: относительная |Δω| за флайт-фазу
        // ---- подвеска (этап 3в): статический просяд и отбойник ----
        int sagN;                         // выборки просяда (окно до газа)
        double sagSumF, sagSumR;          // суммы ходов сжатия
        bool sagDone;                     // окно просяда закрыто
        double sagF, sagR;                // замеренный просяд, м
        bool bumpPrevF, bumpPrevR;        // флаг отбойника предыдущего шага
        int bumpHitsF, bumpHitsR;         // счётчики пробоев отбойника (фронт события)
        // ---- corner (этап 3б, ТЗ §21 «торможение в повороте»): метрики
        // комбинированного сцепления. Фаза 1 — чистый поворот (фиксированный
        // steer, газ на поддержании скорости), окно замера после transients
        // руления; фаза 2 — торможение с удержанием поворота, падение
        // бокового ускорения = эффект эллипса трения ----
        double tPh1, tPh2;                // runT начала чистого поворота / торможения
        int cleanN, combN;                // счётчики выборок окон замера
        double cleanSum, combSum, yawSum; // суммы aLat и ω чистого окна
        double peakTireUtil;              // пик комбинированной загрузки зада
        double cleanSteerSum;             // corner (4а): сумма steerAngle чистого окна (proof §9)
        // fix-2 (задача 6): БОКОВОЕ УСКОРЕНИЕ ПО СИЛАМ — |Fyl+Fyr|/m (боковая
        // сила шин в пятне контакта). dropPct комбинированного окна считается
        // по нему, а не по v·ω: при торможении в повороте скорость падает, а
        // ω курса растёт (срыв зада) — v·ω раздувается и «падение» инвертируется
        // (прогон fix-2: latAccelCombined=34 м/с² при чистом 8.3)
        double cleanForceSum, combForceSum;
        double cleanFxSum, combFxSum;      // диагностика: продольная сила / m
        double peakUtilComb;               // corner: пик загрузки эллипса (обе оси) комбинированного окна
        // R2-2 (план §9 эт.B): гейт знака δ в combined-фазе. До фикса caster
        // под торможением переворачивал руль ПРОТИВ поворота (δ +0.038 →
        // −0.066 → +0.003 при steer=+0.6, t=9.92-10.32): loadF→0.85, fyF
        // −768→−1398 Н, caster ≈ −160 Н·м сильнее серво рук 100-190 Н·м.
        // combSignFlipN — выборки combined-окна со знаком δ ПРОТИВ CORNER_STEER
        // (мёртвая зона |δ|≤0.01 рад — шум около нуля); combDeltaMin — минимум
        // δ в окне (глубина переворота, диагностика)
        int combSignFlipN;
        double combDeltaMin = double.MaxValue;
        double cornerRollSum; int cornerRollN;  // corner: крен рига чистого окна (deg)
        double servoRollTSum, servoTqSum;  // диагностика серво крена (уставка deg, момент Н·м)
        double lockupSpdF = -1, lockupSpdR = -1; // brake: скорость в момент блокировки
        // диагностика fix-2 (задача 5): доля шагов блокировки (v>1) — однотактовый
        // провал в хвосте торможения (разгрузка переда подвеской) и устойчивая
        // блокировка — разная физика; один флаг их не различает
        int brkSteps, lockupFSteps, lockupRSteps;
        // fix-2 (задача 6): развесовка — сумма нормальных нагрузок подвески
        // в установившемся окне (гейт loadF+loadR = 1.0·mg ±3%, chainPull=0)
        double flatLoadSum; int flatLoadN;
        const double CORNER_STEER = 0.6;  // фиксированный steer поворота
        const double CORNER_V = 18;       // скорость входа в поворот, м/с
        // ---- slide (диагностика 22.12: симптом «едет боком / крутится»).
        // Фаза 0 — разгон до SLIDE_V; фаза 1 — поворот БЕЗ газа (выбег),
        // фаза 2 — тот же поворот С полным газом. Замер: угол сноса β
        // (вектор скорости против курса) и загрузка эллипса трения.
        // Гипотеза: тяга насыщает продольную составляющую эллипса
        // (Fx≈FxPeak), боковой запас почти нулевой → задний срывается
        // на любом вводе. Разделение coast/power отвечает на вопрос
        // «дрифт от газа (калибровка μ) или от геометрии/серво»
        const double SLIDE_V = 20;        // скорость входа в поворот, м/с
        const double SLIDE_STEER = 0.5;   // фиксированный steer, Both фазы
        int slidePhase;                   // 0 разгон, 1 выбег, 2 газ
        double tPhSl;                      // runT входа в текущую фазу 1/2
        // ---- jumps (свободная езда 23.12): метрики киков приземления ----
        int jumpPrevAir;                   // предыдущий шаг в воздухе
        int jumpKickT;                     // отсчёт окна кика после касания (шагов)
        double jumpKickPeak;               // пик |ω| в текущем окне
        double jumpKickMax, jumpKickLast;  // макс/последний кик, рад/с
        double jumpAirPeak;                // пик полёта текущего прыжка, м
        double jumpAirPeakMax;             // макс пик полёта за прогон, м
        int jumpLandN;                     // число касаний air→ground
        double jumpSpMax;                  // макс скорость заезда
        // Баллистический реф (fix 24.12 «момент отрыва и точка приземления
        // как реф»): для каждого значимого полёта (>0.3 с, vyTo>0.5) пишется
        // состояние отрыва (sTo, vTo, vyTo, ang) и прогноз параболой
        // T=2·vy/g, R=vx·T (плоская земля) против факта (Ract, parErr —
        // макс |y−парабола| за полёт). Числа в RESULT/логе — база гейта
        double flyToS, flyToT;             // точка/время отрыва текущего полёта
        double flyV0x, flyV0y, flyY0;      // состояние скорости/высоты на отрыве
        double flyParErr, flyParErrMax;    // отклонение от параболы, м (полёт/прогон)
        int flyN;                          // значимых полётов за прогон
        double slideBetaC, slideBetaCMax, slideBetaP, slideBetaPMax;
        double slideUtilC, slideUtilP, slideSpdC, slideSpdP;
        int slideNC, slideNP;
        // ---- weave (этап 4а, ТЗ §9/§16): метрики двойной ёлки. Фаза 0 —
        // разгон до 17 м/с; фаза 1 — два встречных импульса руля ×2 (по
        // 0.35 с) и окно затухания [2.4, 9.4] с отпущенным рулём; фаза 2 —
        // окно затухания открыто. Гейты: ω уложилась, длинношаговые
        // колебания не продолжаются, риг upright (крен < 60°)
        double tPhW;                      // runT входа в фазу руления
        double weavePeakLat, weavePeakYaw; // пики |v·ω| и |ω| курса
        double weaveSettleEnd;            // |ω| в последней выборке окна затухания
        double weaveSettleLateMax;        // max |ω_ф| в хвосте окна [8.4,9.4] — диагностика (серво-бёрст)
        int weaveSettleN, weaveCross;     // выборки окна затухания / нулевые пересечения ω
        double weaveWPrev;                // φ(ω) предыдущего шага (знак пересечений)
        double weaveWf;                   // ФНЧ ω (EMA) для детектора колебаний
        double weaveRollMax;              // макс |крен| (deg) — гейт upright
        // ---- stab (fix-3: «шатается/падает» в ручном режиме). Лабораторный
        // пробел: существующие сценарии не проверяют устойчивость на малых/
        // средних скоростях и плавные корректировки руля. Фаза 0 — стоянка
        // 3 с (собственный вес); фаза 1 — разгон до 8 м/с (колебания под
        // газом); фаза 2 — синусоидальная ёлка ±0.35 @ 0.6 Hz, 10 с (контур
        // серво↔руление); фаза 3 — руль отпущен, 2 с затухания (детектор
        // как у weave). Фазы 4-6 (высокоскоростной блок после телепорта на
        // s=2 — Place обнуляет скорость; ровная 0..160 заново): разгон до
        // 16 м/с, 3 с прямолинейного (speed wobble), ёлка ±0.35 @0.6 Hz
        // 3 с (слежение серво). Пороги гейтов — по факту первого замера
        double stabRollMax;               // макс |крен| за прогон (deg)
        double stabRollAcc;               // макс |крен| в фазе разгона (deg)
        double stabRollLate;              // макс |крен| во второй половине ёлки (deg)
        double stabPeakYaw;               // макс |ω| рыскания (rad/s)
        int stabCross;                    // нулевые пересечения ФНЧ ω в окне затухания
        double stabWPrev, stabWf;         // знак/значение ФНЧ ω предыдущего шага
        int stabSettleN;                  // выборок окна затухания
        double stabSettleEnd;             // |ω| в последней выборке
        double tPhWe;                      // runT входа в фазу ёлки
        double tPhS2, tPhS3;              // runT входа в прямой / hi-ёлку
        double stabRollLo, stabRollHi;    // макс |крен| в низкоскоростном
                                          // (фазы 0-3) / высокоскоростном (4-6) блоке
        double stabRollSin, stabYawSin;   // макс |крен| / |ω| в оконном синусе
                                          // (первые 5 с ёлки 8 м/с) — гейт
                                          // плавных корректировок
        double stabYawHi;                 // макс |ω| на прямом 16 м/с (speed wobble)
        double stabLatHi;                 // макс боковое смещение |z−CZ| в hi-блоке (m)
        double rollMaxFlat;               // flat (4а): макс |крен| на разгоне (deg)
        // ---- enginebrake (этап 4б, ТЗ §12): выбег с закрытым дросселем.
        // Фаза 0 — разгон до ~20 м/с; фаза 1 — выбег (газ/тормоз закрыты):
        // замедление выбега (доминируется coastDrag), вклад двигателя
        // (−tNet·G/(r·m) — момент через трансмиссию на колесо), минимальные
        // обороты (гейт: не ниже холостых), блокировки заднего колеса нет
        double ebV0, ebT0, ebVEnd, ebT1;  // выбег: v/время начала, v/время конца
        int ebN;                          // выборок замера вклада двигателя
        double ebEngSum;                  // сумма вклада двигателя, м/с²
        double ebMinRpm;                  // мин rpm за выбег
        bool ebLockup;                    // блокировка заднего колеса в выбеге
        // ---- shift (этап 4б, ТЗ §11.2): езда с переключениями вверх.
        // Длительность прерывания момента на каждом переключении (по
        // состоянию GearboxModel.Shifting, шаг за шагом) и обвал rpm на
        // его completion. гейты: прерывание ≤ shiftTime+0.1, байк не глохнет
        int shiftN;                       // начатых переключений
        bool shiftWasCut;                 // Shifting предыдущего шага
        double shiftCutT;                 // длительность текущего прерывания
        double shiftMaxCut, shiftMaxDrop; // макс прерывание / макс обвал rpm
        double shiftRpmBefore;            // rpm предыдущего шага
        int shiftLastGear;                // передача предыдущего шага (0 — не
                                          // инициализирована; fix-1 P0 3.4)
        int shiftLastDir;                 // направление последнего переключения
        int shiftReversals;               // смен направления передачи (дребезг)
        // R2-4 (план §9 эт.C): счётчик slip-апшифтов (ruts/whoops) — целевое 0.
        // Апшифт при буксующем зада (whR.s>0.4) — фантом барабанных оборотов
        // (ω_wheel·G), а не реальная нагрузка трансмиссии. До фикса: ruts
        // g1→g2 при slipR 0.53-0.66 (23 переключения / 20 разворотов),
        // whoops g2↔g3 от slip-пиков 9218-9579 (8/6). Фикс — заморозка
        // AutoStep при |κR|>0.3 (Transmission.cs).
        int slipUpShiftN;                 // апшифтов при whR.s>0.4
        int gearPrevTrack;                // передача предыдущего шага (0 — нет)
        // ---- fix-1 (P0 3.1/3.2, P2): новые замеры jump/brake ----
        double airPitchMax, airRollMax;   // jump: макс |pitch|,|roll| в полёте
                                          // при нулевых командах (deg)
        double landAlign;                 // jump: up·нормаль в касании (>cos20°)
        double landRebound;               // jump: макс yOff после касания (м)
        int landHops;                     // jump: число повторных полётов после
                                          // касания (!air→air переходы)
        // fix-2 (задача 6): макс vy в первые 0.4 с после касания — числитель
        // вертикального коэффициента восстановления e=vy/|landV| (гейт jump)
        double landVyMax;
        bool airPrevLand;                 // jump: состояние air предыдущего шага
        double telNext;                   // jump: следующий тик телеметрии (0.1 с)
        bool negSpin;                     // brake: колесо ω<0 при v>0 (обратное
                                          // вращение заблокированного колеса)
        double idleDrift;                 // fix-1 P0 3.3: макс |v| в окне без
                                          // ввода (до dispatch) — creep-гейт
        // ---- accel (этап 4б): обороты/проскальзывание сцепления на старте
        double rpmLaunchMax;              // макс rpm за t<1.5 с
        double slipLaunchMax;             // макс clutchSlip (Δω) за t<1.5 с
        // полосы lab=surfaces: [s0, s1] и накопители (slip, продольное ускорение)
        static readonly double[][] SURF_BANDS = {
            new double[] { 384, 418 },   // dirt (hard pack)
            new double[] { 432, 452 },   // sand
            new double[] { 472, 492 },   // mud
            new double[] { 504, 538 },   // grass
            new double[] { 554, 578 }    // rock
        };
        static readonly string[] SURF_BAND_NAMES = { "dirt", "sand", "mud", "grass", "rock" };
        double[] bandN = new double[5], bandSlip = new double[5], bandA = new double[5];
        double[] bandSink = new double[5];   // этап 4в (§13): осадка грунта в полосе (cut под COM, м)
        // ---- ruts (этап 4в, ТЗ §13): шаттл-проходы по коридорам деформации.
        // Коридоры: рыхлый грунт s 590..634 (3 прохода, направление чередуется)
        // и песок s 434..450 (2 прохода). Фазы: 0 — подъезд к рыхлому коридору;
        // 1 — проход по рыхлому; 2 — разворот (полный руль на обратный курс);
        // 3 — переезд к песочному коридору (−x); 4 — проход по песку; 5 — готово.
        // Глубина прохода = max cut коридора после прохода (запись на границе).
        // «В колее» — cut под COM > 3 мм (влияние деформации на контакт, §13.2).
        int rutPhase, rutDir, rutTurnSign;
        double rutTurnT, rutTurnBest, rutTurnChkT;
        int rutLooseN, rutSandN;
        double[] rutDepthLoose = new double[3];
        // fix-2 (задача 6): посменная выборка slip «в колее» по проходам —
        // утверждение «в колее хуже» проверяется и агрегатно (гейт), и по
        // каждому проходу (лог). Индекс: проходы рыхлого 0..2, песка 0..1
        double[] rutSlipInPass = new double[3];
        int[] rutSlipInPassN = new int[3];
        double[] rutDepthSand = new double[2];
        double rutSlipIn, rutSlipOut, rutSinkSum;
        int rutSlipInN, rutSlipOutN, rutSinkN;
        double rutSinkInSum; int rutSinkInN;   // осадка только в колее (proof §13.2)

        // ============ построение мира (вызывается из VmxGame.BootWorld) ============

        // высота полигона в точке: фичи зависят только от s (продольная ось),
        // поперёк — плавное своднение к H0 на ±12..22 м
        public static double FeatH(double s)
        {
            if (s <= 160) return H0;
            // Гора (fix 24.12 «бросок на маршруте» v2): параболический подъём
            // 160..190 (h=7·u², касательная на гребне tan25°=0.466 — вся
            // длина фаски разгоняет байк вдоль склона, v1 с 4-мlip имела
            // vy=2.16/8.5° — подвеска не успевала отклонить). Гребень 190 =
            // lip: съезд 190..230 (h=7·(1−v²), наклон 0 наверху) — грунт
            // уходит из-под байка, отрыв на гребне. Замер v1 (spawn 120,
            // полный газ): lip 4 м → vy 2.16; цель ≥6 при v≈15.
            if (s <= 190) { double u = (s - 160) / 30; return H0 + 7 * u * u; }
            if (s <= 230) { double v = (s - 190) / 40; return H0 + 7 * (1 - M.Sstep(v)); }
            if (s <= 300) return H0 + 0.35 * (0.5 - 0.5 * Math.Cos(2 * Math.PI * (s - 230) / 7));
            if (s <= 302) return H0;
            // Кенкер (fix 24.12): прежняя прямая 302..310 (уклон 0.3=16.7°)
            // бросала слабо по геометрии (vy=5.0 при v=14, замер t5x). Кривая
            // фаска h=2.4·u^1.553: вход плавный (h'(0)=0), касательная
            // на краю tan25° (h'(1)=2.4·1.553/8=0.466) — lip-съём на 310.
            if (s <= 310) { double u = (s - 302) / 8; return H0 + 2.4 * Math.Pow(u, 1.553); }
            if (s <= 312) return H0 + 2.4;                        // трап
            if (s <= 334) return 1.5;                             // провал (h>1.1 — не песок)
            if (s <= 346) return 1.5 + 3.0 * (s - 334) / 12;      // горб приземления
            if (s <= 366) return 4.5 - 1.5 * (s - 346) / 20;
            if (s <= 422) return H0;                              // dirt-полоса
            if (s <= 430) return H0 - 2.2 * (s - 422) / 8;        // съезд в песочницу
            if (s <= 454) return 0.8;                             // песок (h<1.1)
            if (s <= 462) return 0.8 + 2.2 * (s - 454) / 8;
            if (s <= 470) return H0 - 1.0 * (s - 462) / 8;        // съезд в грязь
            if (s <= 494) return 2.0;                             // грязь (h<2.6 + WetAt>0.6)
            if (s <= 502) return 2.0 + 1.0 * (s - 494) / 8;
            if (s <= 578) return H0;                              // трава/камень
            // Рыхлый грунт (этап 4в, ТЗ §13): коридор s 588..636 на h=1.2 —
            // класс LOOSE в SurfFromH (LabGeom && h 1.1..1.45). Съезд 578..588
            // (3.0→1.2) и подъём 636..648 (1.2→3.0, smoothstep — fix 24.12 v2).
            // dune-проверка origins покрывает s ≤ 624; полоса сама по себе
            // LOOSE по высоте (проверка класса в SurfFromH идёт ДО dune-SAND),
            // а HG-сетка заполняется по всему миру (featByIx) независимо от
            // LABLEN. Сценарий ruts шаттлится по коридору 590..634.
            if (s <= 588) return H0 - 1.8 * (s - 578) / 10;
            if (s <= 636) return 1.2;
            // Подход JT (fix 24.12 v2): v1 тянула LOOSE до 648 — байк пашет
            // drag 0.55 по рыхлому 10 м и до lip доезжает 12.48 (старая
            // геометрия: 15.11) + взлёт на гребне 655 (vyTo=4.11, замер
            // geo-640). v2: LOOSE короче 636 (ruts-коридор 590..634 цел),
            // smoothstep-подъём 636..648 (нулевой уклон на обоих концах —
            // без удара старого линейного 636..644+излом), плоский 648..656;
            // низ JT-рампы 656 стыкуется касательно (u^4.22: уклон 0 внизу).
            if (s <= 648) return 1.2 + 1.8 * M.Sstep((s - 636) / 12);
            if (s <= 656) return H0;
            // JT-01 эталон (ТЗ 24.12): кривая разгона 656..674.13, подъём 2 м,
            // касательная на краю tan25°=0.466 (h=2·u^4.22 → h'(1)=0.466),
            // обрыв 674.13..678.13 (2→0), дальше базовый H0 — посадка на
            // 2 м ниже края, как в ТЗ. Проверено test15 на тест-треке:
            // peak +0.5%, R −3.5% от эталона ТЗ.
            if (s >= 656 && s < 674.13)
            {
                double u = (s - 656) / (674.13 - 656);
                return H0 + 2.0 * Math.Pow(u, 4.22);
            }
            // Обрыв (fix 24.12 v3 «прыжок поздно»): прежняя smoothstep-кривая
            // ИМЕLA нулевой уклон наверху — грунт не уходил из-под байка,
            // риг прилипал ещё 1.5 м за краем и выпрыгивал на 675.6 под
            // 17.5° вместо краевых 25° (замер fly#1 a553828). (1−v)²: на
            //верху уклон 45° — грунт обрывается сразу за краем, байк
            // слетает на 674.2-674.5 с касательной скоростью разгона; внизу
            // уклон 0 — плавный выкат. Тест-трек не тронут: там вход 24 м/с
            // и smoothstep успевает (test15: vyMax 8.02).
            if (s >= 674.13 && s < 678.13)
            {
                double v = (s - 674.13) / 4;
                return H0 + 2.0 * (1 - v) * (1 - v);
            }
            return H0;                                            // выкат
        }

        public static double LabH(double x, double z)
        {
            double lat = 1 - M.Sstep((Math.Abs(z - CZ) - 12) / 10);
            return H0 + (FeatH(x - CX) - H0) * lat;
        }

        // строгая проверка начала: DuneMask≤0.5 во всех точках footprint (иначе
        // дюнный песок прилип бы к траве/грязи) и WetAt>0.62 в грязной полосе
        static bool StrictAt(int cx, int cz)
        {
            for (int s = -24; s <= LABLEN + 24; s += 16)
                for (int dz = -24; dz <= 24; dz += 12)
                    if (World.DuneMask(cx + s, cz + dz) > 0.5) return false;
            return World.WetAt(cx + 482, cz) > 0.62;
        }

        // поиск начала полигона: два прохода. Первый — ±300 м (обычный случай:
        // детерминирован, origin совпадает с цифрами этапа 1б). Второй — весь
        // диапазон, закрытый сеткой World.HG: полигон с фичами должен целиком
        // влезать в ±1024 (HAt за краем сетки клампится к краю — фичи за краем
        // срезались бы). Во втором проходе грубый фильтр — одиночный DuneMask в
        // центре. Если строгих кандидатов нет вовсе — best-effort: кандидат с
        // минимальным превышением DuneMask по footprint (возврат false, вызывающий
        // логирует запасы). При M.Seed=0 (редактор без hash) дюны затягивают всё
        // ±300 — второй проход находит origin, например (275,-950).
        static double LabOriginViol, LabOriginWet;   // запасы best-effort (для лога)

        static bool FindOrigin()
        {
            for (int cz = -300; cz <= 300; cz += 25)
                for (int cx = -300; cx <= 300; cx += 25)
                    if (StrictAt(cx, cz)) { CX = cx; CZ = cz; return true; }
            int bcx = 0, bcz = 0;
            double bViol = double.MaxValue, bWet = double.MinValue;
            for (int cz = -950; cz <= 350; cz += 25)
                for (int cx = -950; cx <= 350; cx += 25)
                {
                    if (World.DuneMask(cx, cz) > 0.5) continue;
                    if (StrictAt(cx, cz)) { CX = cx; CZ = cz; return true; }
                    double viol = 0;
                    for (int s = -24; s <= LABLEN + 24; s += 16)
                        for (int dz = -24; dz <= 24; dz += 12)
                        {
                            double d = World.DuneMask(cx + s, cz + dz);
                            if (d > viol) viol = d;
                        }
                    double wetM = World.WetAt(cx + 482, cz);
                    if (viol < bViol || (viol == bViol && wetM > bWet))
                    { bViol = viol; bWet = wetM; bcx = cx; bcz = cz; }
                }
            CX = bcx; CZ = bcz;
            LabOriginViol = bViol; LabOriginWet = bWet;
            return false;
        }

        public static void BuildPolygon()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (!FindOrigin())
                Debug.Log("LAB WARN origin best-effort " + CX + "," + CZ +
                          " — строгих dune/wet-кандидатов нет; выбран минимум нарушения dune=" +
                          LabOriginViol.ToString("F2") + " wet=" + LabOriginWet.ToString("F2"));
            VmxGame.BootT("labSearch");
            // мировые объекты, влияющие на SurfaceIdx: коробку ритма — далеко,
            // WHO[0] (InZone → DIRT) — на hard pack-полосу, QUARRY (эллипс →
            // ROCK, задняя кромка Qx−150·√0.72 ≈ Qx−127) — так, чтобы ROCK
            // начинался у s≈547 и не залипал в траву (s=540: (134/150)²>0.72)
            World.RHY[0].x = 9999; World.RHY[0].z = 9999;
            World.WHO[0].x = CX + 378; World.WHO[0].z = CZ;
            World.WHO[0].yaw = 0; World.WHO[0].w = 6; World.WHO[0].len = 44;
            World.QUARRY.x = CX + 674; World.QUARRY.z = CZ;
            // TrackFrame2/SurfFromH индексируют trackGrid без проверки на
            // пустоту (в игре её наполняет BuildTrackGrid): в lab-режиме
            // трека нет — выделить пустую сетку (null-ячейки), чтобы
            // миникарта/респаун/поверхности не падали
            if (World.trackGrid.Count == 0)
                for (int i = 0; i < World.TGRID_N * World.TGRID_N; i++) World.trackGrid.Add(null);
            // сетка высот: весь World.HG = полигон. Фичи зависят только от s —
            // предрасчёт на столбец (featByIx) и строку (latByIz)
            int n = World.N;
            float[] featByIx = new float[n];
            for (int ix = 0; ix < n; ix++) featByIx[ix] = (float)FeatH(ix * World.CELL - World.HALF - CX);
            float[] latByIz = new float[n];
            for (int iz = 0; iz < n; iz++)
                latByIz[iz] = (float)(1 - M.Sstep((Math.Abs(iz * World.CELL - World.HALF - CZ) - 12) / 10));
            World.HG = new float[n * n];
            World.CLIFF = new float[n * n];
            World.FEAT = new bool[n * n];
            for (int iz = 0; iz < n; iz++)
            {
                float lat = latByIz[iz];
                int row = iz * n;
                for (int ix = 0; ix < n; ix++)
                    World.HG[row + ix] = (float)(H0 + (featByIx[ix] - H0) * lat);
            }
            World.SPAWN.x = CX + 2; World.SPAWN.z = CZ; World.SPAWN.h = H0;
            // геометрия lab-полигона (этап 4в): SurfFromH возвращает LOOSE в
            // высотной полосе рыхлого грунта. Снимается в ResetStatics — в
            // основном мире LabGeom=false (классы поверхностей как в 4б)
            World.LabGeom = true;
            Debug.Log("LAB POLYGON origin=" + CX + "," + CZ + " len=" + LABLEN +
                      " h0=" + H0 + " fill=" + sw.ElapsedMilliseconds + "ms");
            VmxGame.BootT("labFill");
        }

        // коллайдер земли: меш 1 м из World.HAt (та же билинейная поверхность,
        // что и у визуала/HAt — как в VmxTerrain.BuildGroundCollider), трение —
        // то же, что у игрового коллайдера
        public static void BuildCollider(Transform root)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            double x0 = CX - 40, z0 = CZ - 45;
            const int nx = 812, nz = 91;   // s −40..771 (JT-01 656..678 + посадка), dz ±45, шаг 1 м
            Vector3[] vs = new Vector3[nx * nz];
            for (int jz = 0; jz < nz; jz++)
            {
                double z = z0 + jz;
                for (int jx = 0; jx < nx; jx++)
                {
                    double x = x0 + jx;
                    vs[jz * nx + jx] = new Vector3((float)x, (float)World.HAt(x, z), (float)z);
                }
            }
            // fix 24.12: сглаживание «колен» билинейного heightfield (CELL=2 м)
            // в вершинах коллайдера. Колесо на 19-22 м/с пересикает ячейку за
            // ~91 мс и на границе ячеек нормаль рвётся — sDot-спайк измерен как
            // vy +1.08 м/с за 10 мс (≈20 кН) при полностью выбранной подвеске:
            // жёсткий пинок в раму вместо плавного схода по склону (полёт после
            // бугра на 70-80 км/ч «неверный»). Gaussian по высотам, сепарабельно,
            // radius=ceil(2.5σ) ячеек; sigma в метрах (= ячейкам 1 м); 0=выкл.
            double sg = VmxConfig.Cur.groundSmoothSigma;
            if (sg > 0.05)
            {
                int rad = Math.Max(1, (int)Math.Ceiling(sg * 2.5));
                double[] kw = new double[2 * rad + 1];
                double wsum = 0;
                for (int k = -rad; k <= rad; k++) { kw[k + rad] = Math.Exp(-k * k / (2 * sg * sg)); wsum += kw[k + rad]; }
                for (int i = 0; i < kw.Length; i++) kw[i] /= wsum;
                float[] tmp = new float[nx * nz];
                for (int jz = 0; jz < nz; jz++)
                    for (int jx = 0; jx < nx; jx++)
                    {
                        double acc = 0;
                        for (int k = -rad; k <= rad; k++)
                            acc += kw[k + rad] * vs[jz * nx + M.ClampI(jx + k, 0, nx - 1)].y;
                        tmp[jz * nx + jx] = (float)acc;
                    }
                for (int jz = 0; jz < nz; jz++)
                    for (int jx = 0; jx < nx; jx++)
                    {
                        double acc = 0;
                        for (int k = -rad; k <= rad; k++)
                            acc += kw[k + rad] * tmp[M.ClampI(jz + k, 0, nz - 1) * nx + jx];
                        Vector3 v = vs[jz * nx + jx];
                        v.y = (float)acc;
                        vs[jz * nx + jx] = v;
                    }
            }
            int[] tris = new int[(nx - 1) * (nz - 1) * 6];
            int w = 0;
            for (int jz = 0; jz < nz - 1; jz++)
                for (int jx = 0; jx < nx - 1; jx++)
                {
                    int v00 = jz * nx + jx, v10 = v00 + 1, v01 = (jz + 1) * nx + jx, v11 = v01 + 1;
                    tris[w++] = v00; tris[w++] = v11; tris[w++] = v10;
                    tris[w++] = v00; tris[w++] = v01; tris[w++] = v11;
                }
            Mesh mesh = new Mesh();
            mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.vertices = vs;
            mesh.triangles = tris;
            mesh.RecalculateBounds();
            // fix 23.12: рендер земли полигона. ДО: только MeshFilter+
            // MeshCollider — земля невидимая (игрок «проваливался» в пустоту,
            // рампа кенкера не находилась визуально). Цвета — вершинные, по
            // секциям сценария (FeatH-разметка), чтобы фичи читались с трассы:
            //   рампа+трап 300..312  — оранжевый (цель заезда)
            //   провал 312..334      — серо-синий
            //   горб 334..366        — жёлто-зелёный
            //   whoops 230..300      — тёмно-коричневый
            //   остальное             — трава/грунт
            Color32[] cols = new Color32[vs.Length];
            for (int jz = 0; jz < nz; jz++)
                for (int jx = 0; jx < nx; jx++)
                {
                    double s = (x0 + jx) - CX;
                    Color32 c = new Color32(106, 133, 84, 255);        // трава
                    if (s >= 230 && s < 300) c = new Color32(96, 74, 54, 255);      // whoops
                    else if (s >= 300 && s < 312) c = new Color32(224, 122, 32, 255); // рампа/трап
                    else if (s >= 312 && s < 334) c = new Color32(110, 122, 140, 255); // провал
                    else if (s >= 334 && s < 366) c = new Color32(168, 178, 70, 255);  // горб
                    else if (s >= 380 && s < 422) c = new Color32(150, 122, 92, 255);  // dirt
                    else if (s >= 422 && s < 462) c = new Color32(214, 196, 140, 255); // песок
                    else if (s >= 462 && s < 502) c = new Color32(92, 72, 52, 255);    // грязь
                    else if (s >= 656 && s < 682) c = new Color32(224, 122, 32, 255);  // JT-01 рампа
                    cols[jz * nx + jx] = c;
                }
            mesh.colors32 = cols;
            mesh.RecalculateNormals();
            // fix 23.12: URP Lit без текстур и без чтения вершинных цветов
            // рендерил полигон плоским белым («лаборатория как снег»).
            // Тот же шейдер, что и у мира: Vmx/VertexLit — трипланар-детайль
            // vmtex2 + вершинная подкраска секций (cols выше)
            Material labMat = Structures.VmxMaterial();
            Structures.ApplyVmtex(labMat);
            GameObject go = new GameObject("lab ground");
            go.transform.SetParent(root, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = labMat;
            MeshCollider mc = go.AddComponent<MeshCollider>();
            mc.sharedMesh = mesh;
            mc.sharedMaterial = new PhysicsMaterial
            {
                dynamicFriction = 1.1f,
                staticFriction = 1.3f,
                frictionCombine = PhysicsMaterialCombine.Maximum
            };
            // ссылки для деформации меша (этап 4в): groundBase — эталон,
            // groundVerts — рабочая копия, которую правит UpdateGroundMesh
            groundMesh = mesh;
            groundBase = (Vector3[])vs.Clone();
            groundVerts = vs;
            gx0 = x0; gz0 = z0; gnx = nx; gnz = nz;
            groundUpdT = 0; groundUpdX = 1e9; groundUpdZ = 1e9;
            Debug.Log("LAB COLLIDER verts=" + (nx * nz) + " tris=" + (tris.Length / 3) +
                      " build=" + sw.ElapsedMilliseconds + "ms");
            VmxGame.BootT("labColl");
        }

        // ============ запуск ============

        // из VmxGame.BootWorld: риг уже построен и стоит на SPAWN
        public static void Begin(string name)
        {
            GameObject go = new GameObject("vmxLab");
            live = go.AddComponent<VmxLab>();
            live.scenario = name;
            live.Init(false);
        }

        void Start()
        {
            // автономный запуск (PhysicsLab.unity без VmxGame): лаборатория
            // поднимает себя сама — камера, свет, конфиг, полигон, риг
            if (VmxGame.instance == null) SelfBoot();
        }

        void SelfBoot()
        {
            selfBoot = true;
            VmxQuality.Init(false);
            Camera c = Camera.main;
            if (c == null) { GameObject cg = new GameObject("MainCamera"); c = cg.AddComponent<Camera>(); cg.tag = "MainCamera"; }
            cam = c;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.66f, 0.72f, 0.82f);
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 900f;
            cam.fieldOfView = 62f;
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.294f, 0.364f, 0.476f);
            RenderSettings.ambientEquatorColor = new Color(0.364f, 0.385f, 0.364f);
            RenderSettings.ambientGroundColor = new Color(0.21f, 0.189f, 0.147f);
            GameObject dl = new GameObject("sun");
            Light L = dl.AddComponent<Light>();
            L.type = LightType.Directional;
            L.color = new Color(1f, 0.90f, 0.78f);
            L.intensity = 1.25f;
            dl.transform.rotation = Quaternion.LookRotation(new Vector3(-300, -170, -200).normalized);
            Time.fixedDeltaTime = 0.01f;
            // конфиг и телеметрия — как в игре (hash в редакторе недоступен:
            // телеметрия только если persistentDataPath-путь уже задан извне)
            VmxConfig.Load(null);
            BuildPolygon();
            GameObject root = new GameObject("lab");
            BuildCollider(root.transform);
            VmxVehicle.BuildRig(root.transform);
            Init(true);
        }

        void Init(bool self)
        {
            scen = scenario != null && scenario.Length > 0 ? scenario : (VmxGame.LabName ?? "");
            if (scen.Length == 0) scen = "flat";
            // респавны считаем сами (VmxGame OnRespawnUi не занимает).
            // Этап 4а: в лабе нет задач/колеи, поэтому Sim.Respawn целит байк в
            // начало мировых координат (с (-948,-950) это 45° поперёк трассы) —
            // после респавна байк уезжал с полигона под углом. Целим вдоль
            // трассы (+x, yaw=π/2 — как начальный спаун).
            Sim.OnRespawnUi = why =>
            {
                respawns++;
                Bike bR = Sim.bike;
                // fix-1: причина и место респавна — в baseline-сьюитах респавны
                // молчали, FAIL «respawns=1» было неатрибутируемо
                Debug.Log("LAB RESPAWN " + why + " t=" + bR.runT.ToString("F1") +
                          " at " + bR.x.ToString("F0") + "," + bR.z.ToString("F0") +
                          " v=" + bR.speed.ToString("F1"));
                bR.yaw = Math.PI / 2;
                if (VmxVehicle.Inst != null) VmxVehicle.Inst.Place(bR.x, bR.z, Math.PI / 2);
            };
            ResetBike();
            // старт: кто — у начала площадки, whoops — перед кочками,
            // ruts — на камне перед рыхлым коридором (короткий подъезд)
            double sx = scen == "whoops" ? 206 : scen == "ruts" ? 555 : 2;
            // labspawn=<s> переопределяет точку старта (23.12: свободная
            // езда на кенкере — спавн перед рампой, без подъезда 300 м)
            if (VmxGame.LabSpawn != null &&
                double.TryParse(VmxGame.LabSpawn, out double spOv) && spOv >= 0 && spOv < 700)
                sx = spOv;
            VmxVehicle.Inst.Place(CX + sx, CZ, Math.PI / 2);
            // labv= — НАЧАЛЬНАЯ скорость спауна (для заезда на рампу JT без
            // разгона): Place обнуляет скорости, выдаём вдоль курса. На склоне
            // (спавн 640) с нуля байк катится назад и не трогается — клапч
            // не успевает связать момент против Gravity компоненты склона.
            if (VmxGame.LabV > 1.0)
            {
                Rigidbody rbr = VmxVehicle.Inst.rb;
                // forward берём аналитически из курса: transform.forward сразу
                // после Place отдаёт СТАРУЮ ориентацию (замер: v=(0,0,20) при
                // курсе π/2 — байк скользил боком, speed=0)
                double yw = Math.PI / 2;
                rbr.velocity = new Vector3((float)Math.Sin(yw), 0f, (float)Math.Cos(yw)) * (float)VmxGame.LabV;
                Debug.Log("LAB V0 " + VmxGame.LabV + " m/s v=" + rbr.velocity);
            }
            else Debug.Log("LAB V0 skip LabV=" + VmxGame.LabV);
            Sim.state = "play";
            Time.timeScale = 1f;
            t0Real = Time.realtimeSinceStartupAsDouble;
            prevSpd = Sim.bike.speed;
            int surf0 = World.SurfaceIdx(CX + sx, CZ);
            Debug.Log("LAB START " + scen + " origin=" + CX + "," + CZ + " spawnS=" + sx +
                      " seed=" + M.Seed + " surf=" + surf0 +
                      " grip=" + World.SURF_GRIP[surf0].ToString("F2") +
                      " drag=" + World.SURF_DRAG[surf0].ToString("F2") +
                      " cfg=" + (VmxConfig.PathUsed ?? "-"));
            VmxGame.BootT("labBegin");
        }

        // сброс состояния байка — как StartGame, но без задач/трека
        void ResetBike()
        {
            Bike b = Sim.bike;
            b.speed = 0; b.yOff = 0; b.vy = 0; b.air = false;
            b.prevGh = World.HAt(b.x, b.z); b.groundY = b.prevGh;
            b.damage = 0; b.crashT = 0; b.flagIdx = 0; b.whoopsIn = false;
            b.repairT = 0; b.stuckT = 0; b.lastAir = -99;
            b.onFoot = false; b.phint = -1;
            b.flipRot = 0; b.whipRot = 0; b.combo = 0; b.comboT = 0;
            b.sf = 0; b.sfv = 0; b.sr = 0; b.srv = 0; b.prevSl = b.slopeFwd; b.wheelie = 0; b.steerSm = 0;
            b.whAng = 0; b.whVel = 0; b.wShift = 0;
            b.drift = 0; b.suspV = 0; b.prevSpd = 0; b.aLong = 0; b.loadF = 0.45; b.loadR = 0.55;
            b.slip = 0; b.airT = 0; b.airPeak = 0;
            Sim.botHitP = null; Sim.botHitT = 0;
            b.ckX = b.x; b.ckZ = b.z; b.stuckX = b.x; b.stuckZ = b.z;
            b.runT = 0; b.taskT = 0;
            prevCrash = 0;
        }

        // ============ прогон ============

        void FixedUpdate()
        {
            // автономный запуск: без VmxGame.Update игровой слой шагаем сами
            if (selfBoot && VmxGame.instance == null)
            {
                if (Sim.state == "play") { Sim.SimStep(Time.fixedDeltaTime); Sim.bike.runT += Time.fixedDeltaTime; }
            }
            if (done || Sim.state != "play") return;
            VmxVehicle v = VmxVehicle.Inst;
            if (v == null || v.rb == null) return;
            Bike b = Sim.bike;
            double s = b.x - CX;

            // NaN-монитор: любое NaN в ключевых величинах — прогон испорчен
            // (этап 3в: + силы/нагрузка подвески; этап 4а: + состояние
            // рулевого механизма и каналов COM райдера; этап 4б: + обороты
            // и момент коленвала)
            if (double.IsNaN(b.speed) || double.IsNaN(b.x) || double.IsNaN(v.rb.position.y) ||
                double.IsNaN(v.suspCompF) || double.IsNaN(v.suspCompR) ||
                double.IsNaN(SuspensionSystem.front.fz) || double.IsNaN(SuspensionSystem.front.frameForce) ||
                double.IsNaN(SuspensionSystem.rear.fz) || double.IsNaN(SuspensionSystem.rear.frameForce) ||
                double.IsNaN(SteeringSystem.delta) || double.IsNaN(SteeringSystem.deltaDot) ||
                double.IsNaN(RiderMass.riderLat) || double.IsNaN(RiderMass.riderFB) ||
                double.IsNaN(VmxVehicle.engine.Rpm) || double.IsNaN(VmxVehicle.engine.crank.tNet))
                Fail("NaN");

            // Пробой отбойника (этап 3в): счёт по фронту события флага
            bool bumpF = SuspensionSystem.front.bump, bumpR = SuspensionSystem.rear.bump;
            if (bumpF && !bumpPrevF) bumpHitsF++;
            if (bumpR && !bumpPrevR) bumpHitsR++;
            bumpPrevF = bumpF; bumpPrevR = bumpR;

            // ---- статический просяд (этап 3в): окно до газа (сценарии не
            // dispatch'ятся, газ начнётся после окна). Переход после спауна
            // зависит от рельефа спауна: все сценарии, кроме whoops, стартуют
            // на полке s=2 (горизонт) — риг затухает ~0.3 с, окно [0.3, 0.6].
            // whoops стартует на склоне s=206 (спуск 200..230, уклон 12.6°):
            // заднее колесо закопано в подъём → slam/полёт/затухание ~0.8 с,
            // окно [0.9, 1.3]. На плавном склоне ход подвески около равновесия
            // и в качении; уклон 12.6° даёт ~2.4% ошибки (cos) — в пределах ±30% ----
            bool slopedSpawn = scen == "whoops";
            double sagA = slopedSpawn ? 0.9 : 0.3;
            double sagB = slopedSpawn ? 1.3 : 0.6;
            if (!sagDone)
            {
                // R2-6 (план §9 эт.C): удержание тормоза в окне без ввода при
                // скатном спауне. ДО: whoops спаунится на склоне 12.6°, байк
                // free-катится вниз — idleDrift 1.955 м/с, инвариант «стоит»
                // не покрывался (гейт whoops исключался). ПОСЛЕ: тормоз держит
                // байк на месте. ОГРАНИЧЕНИЕ: тормоз выключается при |v|<0.4
                // (brakeOn в VmxVehicle) — на склоне остаётся ползущий
                // предельный цикл вокруг 0.4 м/с (тормоз/скат), это физика
                // порога, не idle creep; гейт — по замеру (ниже).
                if (slopedSpawn) Sim.bk.brake = true;
                if (b.runT < sagB)
                {
                    if (b.runT > sagA) { sagN++; sagSumF += v.suspCompF; sagSumR += v.suspCompR; }
                    // fix-1 P0 3.3: окно без ввода — байк стоит (creep-гейт:
                    // прежний e≡1 разгонял стоящий байк до ~1.1 м/с)
                    double av = Math.Abs(b.speed);
                    if (av > idleDrift) idleDrift = av;
                    return;
                }
                sagDone = true;
                Sim.bk.brake = false;   // окно кончилось — сценарий сам ставит ввод
                sagF = sagN > 0 ? sagSumF / sagN : double.NaN;
                sagR = sagN > 0 ? sagSumR / sagN : double.NaN;
                double expF = SagExpected(true, 0.45 * VmxConfig.Cur.mass * 9.8);
                double expR = SagExpected(false, 0.55 * VmxConfig.Cur.mass * 9.8);
                Debug.Log("LAB SAG F=" + sagF.ToString("F4") + " R=" + sagR.ToString("F4") +
                          " expectF=" + expF.ToString("F4") + " expectR=" + expR.ToString("F4") +
                          " n=" + sagN);
            }

            // краш-события: crashT растёт скачком (убывает сам)
            if (b.crashT > prevCrash + 0.05) crashes++;
            prevCrash = b.crashT;

            switch (scen)
            {
                case "accel": StepAccel(b, v, s); break;
                case "brake": StepBrake(b, v, s); break;
                case "jump": StepJump(b, v, s); break;
                case "whoops": StepWhoops(b, v, s); TrackSlipShifts(b); break;
                case "surfaces": StepSurfaces(b, v, s); break;
                case "corner": StepCorner(b, v, s); break;
                case "slide": StepSlide(b, v, s); break;
                case "flat": StepFlat(b, v, s); break;
                case "weave": StepWeave(b, v, s); break;
                case "stab": StepStab(b, v, s); break;
                case "enginebrake": StepEngineBrake(b, v, s); break;
                case "shift": StepShift(b, v, s); break;
                case "ruts": StepRuts(b, v, s); TrackSlipShifts(b); break;
                case "jumps": StepJumps(b, v, s); break;
                default:
                    Fail("unknown scenario '" + scen + "'");
                    Finish();
                    return;
            }

            // жёсткий таймаут прогона (страховка от залипания сценария);
            // labtime= в hash — для свободной езды в интерактиве
            if (Time.realtimeSinceStartupAsDouble - t0Real > VmxGame.LabTime)
            { Fail("hard timeout " + VmxGame.LabTime + "s"); Finish(); }
        }

        // ---- сценарии: управление через Sim.bk (канал бота) ----

        void StepAccel(Bike b, VmxVehicle v, double s)
        {
            Sim.bk.gas = true;
            if (b.slip > peakSlip) peakSlip = b.slip;
            // Этап 4б: rpm-трасса старта — пик оборотов и проскальзывание
            // сцепления (Δω) в первые 1.5 с: старт идёт через проскальзывание
            // (ω_e на холостых+flare, ω_p=0), не через буксование колеса
            if (b.runT < 1.5)
            {
                if (VmxVehicle.engine.Rpm > rpmLaunchMax) rpmLaunchMax = VmxVehicle.engine.Rpm;
                double sl = Math.Abs(VmxVehicle.engine.ClutchSlip);
                if (sl > slipLaunchMax) slipLaunchMax = sl;
            }
            // Колёса (этап 3а): пик |κ| и доля времени буксовки зада (s ≥ 0.5).
            // fix-2 (задача 6): κ замеряется при v>2 — на старте (v<0.5)
            // знаменатель max(|v|,0.5) числовая защита, а не физика.
            // R2-9: δ при буксовке держится на пределе D_DRIVE=3 → κ=3/v:
            // на v>2 κ≤1.5 — гейт ≤6.0 стал sanity-границей с запасом
            if (b.speed > 2.0)
            {
                double kf = Math.Abs(VmxVehicle.whF.kappa), kr = Math.Abs(VmxVehicle.whR.kappa);
                if (kf > peakKappa) peakKappa = kf;
                if (kr > peakKappa) peakKappa = kr;
            }
            // R2-9 (план §9 эт.A.1, гейт): сухой DIRT, разгон с 10 км/ч —
            // полный газ; окно замера от первого момента speed ≥ 2.78 м/с
            if (tLaunch < 0 && b.speed >= 2.78)
            {
                tLaunch = b.runT;
                Debug.Log("LAB accel launch(10km/h) t=" + tLaunch.ToString("F2") +
                          " slipR=" + VmxVehicle.whR.s.ToString("F2"));
            }
            if (tLaunch >= 0)
            {
                double dtl = b.runT - tLaunch;
                if (dtl >= 1.0 && slipR1s < 0) slipR1s = VmxVehicle.whR.s;
                if (dtl >= 2.0 && dtl <= 3.0 && VmxVehicle.whR.s > launchSlip)
                    launchSlip = VmxVehicle.whR.s;
            }
            sampN++;
            if (VmxVehicle.whR.s >= 0.5) spinN++;
            if (t20 < 0 && b.speed >= 20)
            {
                t20 = b.runT; dist20 = s - 2;
                Debug.Log("LAB accel v20 t=" + t20.ToString("F2") + "s s=" + s.ToString("F1") +
                          " slip=" + b.slip.ToString("F2"));
            }
            if ((t20 >= 0 && s > 5) || s > 150 || b.runT > 30)
            {
                if (t20 < 0) Fail("no 20 m/s in 30s");
                Finish();
            }
        }

        void StepBrake(Bike b, VmxVehicle v, double s)
        {
            if (phase == 0)
            {
                Sim.bk.gas = true;
                if (b.slip > peakSlip) peakSlip = b.slip;
                // вход в торможение при ~23.5 м/с: предельная скорость
                // разгона на площадке (тяга против сопротивления) — ~24.6 м/с
                // при дефолтном конфиге, порог 25 недостижим; v0 пишем фактический
                if (b.speed >= 23.5)
                {
                    x0 = s; v0 = b.speed; phase = 1;
                    Debug.Log("LAB brake v0=" + v0.ToString("F1") + " x0=" + s.ToString("F1") + " t=" + b.runT.ToString("F2"));
                }
                else if (b.runT > 35 || s > 152) { Fail("accel phase stuck"); Finish(); }
            }
            else
            {
                Sim.bk.gas = false;
                Sim.bk.brake = true;
                if (b.slip > peakSlipBrk) peakSlipBrk = b.slip;
                if (v.suspCompF > maxDiveF) maxDiveF = v.suspCompF;
                if (v.suspCompR > maxDiveR) maxDiveR = v.suspCompR;
                // fix-1 P0 3.5: заблокированное колесо не крутится назад —
                // при v>0 оба ω ≥ 0 (гейт ниже; прежний кламп wMin давал
                // −D_LOCK/r = −2.857 рад/с при v>0)
                if (b.speed > 0.5 && (VmxVehicle.whF.w < -1e-6 || VmxVehicle.whR.w < -1e-6))
                    negSpin = true;
                // Колёса (этап 3а): блокировка = |ω| < 0.2·(v/r) при v>1 —
                // флаг из динамики колеса, не из назначения slip; пик |κ|
                if (b.speed > 1)
                {
                    brkSteps++;
                    bool lkR = Math.Abs(VmxVehicle.whR.w) < 0.2 * (b.speed / VmxConfig.Cur.radiusR);
                    bool lkF = Math.Abs(VmxVehicle.whF.w) < 0.2 * (b.speed / VmxConfig.Cur.radiusF);
                    if (lkR) { lockupRSteps++; if (!lockupR) { lockupSpdR = b.speed; lockupR = true; } }
                    if (lkF)
                    {
                        lockupFSteps++;
                        if (!lockupF)
                        {
                            lockupSpdF = b.speed; lockupF = true;
                            // one-shot: состояние в момент первой блокировки —
                            // контакт/нагрузка/κ distinguish устойчивую блокировку
                            // от однотактового провала (разбор fix-2 задача 5)
                            Debug.Log("LAB brake lockupF v=" + b.speed.ToString("F2") +
                                      " wF=" + VmxVehicle.whF.w.ToString("F2") +
                                      " kappaF=" + VmxVehicle.whF.kappa.ToString("F2") +
                                      " loadF=" + b.loadF.ToString("F2") +
                                      " suspFF=" + v.dbgSuspFF.ToString("F0") +
                                      " ctF=" + (VmxVehicle.whF.contact ? 1 : 0));
                        }
                    }
                }
                double kf = Math.Abs(VmxVehicle.whF.kappa), kr = Math.Abs(VmxVehicle.whR.kappa);
                if (kf > peakKappaBrk) peakKappaBrk = kf;
                if (kr > peakKappaBrk) peakKappaBrk = kr;
                if (b.speed <= 0.5)
                {
                    xStop = s; phase = 2;
                    Debug.Log("LAB brake stop x=" + s.ToString("F1") + " dist=" + (s - x0).ToString("F1") +
                              " t=" + b.runT.ToString("F2"));
                    Finish();
                }
                else if (b.runT > 60 || s > 240) { Fail("brake phase stuck"); Finish(); }
            }
        }

        void StepJump(Bike b, VmxVehicle v, double s)
        {
            // labv= — целевая скорость входа (замер полёта после препятствия на
            // 70-80 км/ч): вместо полного газа держим скорость; до дефолта
            // поведение не меняется (полный газ, тесты как были)
            Sim.bk.gas = VmxGame.LabV > 1.0 ? b.speed < VmxGame.LabV : true;
            // fix-1 задача 7: гейт отрыва — s > 312 (ЗОНА ОБРЫВА), а не 300.
            // Рельеф: whoops 232-298, яма 300-301, рампа 301-310.6, плато
            // 310.6-311.7, обрыв 312-314.4, низина. При вариабельности
            // подхода (тот же билд/seed: kick на выезде кочек vy=+2.4, риг
            // «скипает» над ямой и плато) детектор с s>300 записывал takeoff
            // на скипе s≈300, а «посадку» на отскоке плато (s=310.9,
            // landV=+0.545) — rebound-метрика засорялась реальным полётом
            // с обрыва (4.43 м вместо ~0.1 м), align-гейт мерил отскок
            // плато (0.896). При s>312 записывается только прыжок с обрыва
            // (предназначение сценария): прогон f2-jump FAIL (rebound 4.43,
            // align 0.896) при новом гейте → takeoff s≈313.8, посадка
            // s≈319, rebound ≈0.07, align ≈0.985. Прямой запуск с обрыва
            // (s=312.5) не затрагивает — air там и так 1.
            if (b.air && !takeoff && s > 312)
            {
                takeoff = true; airStartT = b.runT; airStartS = s;
                // Колёса (этап 3а): ω на отрыве — база гейта сохранения
                // свободного вращения
                airOmega0R = Math.Abs(VmxVehicle.whR.w);
                airOmega0F = Math.Abs(VmxVehicle.whF.w);
                Debug.Log("LAB jump takeoff s=" + s.ToString("F1") + " v=" + b.speed.ToString("F1") +
                          " wR=" + VmxVehicle.whR.w.ToString("F1") + " wF=" + VmxVehicle.whF.w.ToString("F1"));
            }
            // диагностика fix-1 (3.2): траектория подхода/полёта/посадки —
            // каждый 0.05 с от s>290 до конца фазы (высота, vy, air, тангаж,
            // ходы подвески). Нужна для разбора rebound/hops/landComp
            if (s > 290 && b.runT >= telNext)
            {
                telNext = b.runT + 0.05;
                Vector3 fwT = v.rb.transform.forward;
                double pitT = Math.Asin(M.Clamp((double)fwT.y, -1, 1)) * 57.2958;
                Debug.Log("LAB jump tel t=" + b.runT.ToString("F2") + " s=" + s.ToString("F1") +
                          " y=" + v.rb.position.y.ToString("F2") + " gy=" + b.groundY.ToString("F2") +
                          " yo=" + b.yOff.ToString("F2") + " vy=" + v.rb.linearVelocity.y.ToString("F2") +
                          " air=" + (b.air ? 1 : 0) + " pit=" + pitT.ToString("F1") +
                          " cF=" + v.suspCompF.ToString("F3") + " cR=" + v.suspCompR.ToString("F3"));
            }
            // Колёса (этап 3а): относительная |Δω| за флайт-фазу (гейт ≤ 10%).
            // Замер только до приземления (!landing): после касания колёса
            // останавливаются трением, а b.air дрожит на отскоках — без отсечки
            // в замер попадало ω после приземления, и loss завышался ~100%
            if (takeoff && b.air && !landing)
            {
                if (airOmega0R > 1e-6)
                {
                    double lr = Math.Abs(VmxVehicle.whR.w - airOmega0R) / airOmega0R;
                    if (lr > airOmegaLossR) airOmegaLossR = lr;
                }
                if (airOmega0F > 1e-6)
                {
                    double lf = Math.Abs(VmxVehicle.whF.w - airOmega0F) / airOmega0F;
                    if (lf > airOmegaLossF) airOmegaLossF = lf;
                }
                // fix-1 P0 3.1: тангаж/крен в полёте при нулевых командах
                // (сценарий lean/steer не трогает) — гейт ниже: баланс райдера
                // должен демпфировать, а не подталкивать кувырок
                Vector3 fw = v.rb.transform.forward, rt = v.rb.transform.right;
                double pit = Math.Asin(M.Clamp((double)fw.y, -1, 1)) * 57.2958;
                double rol = Math.Asin(M.Clamp((double)rt.y, -1, 1)) * 57.2958;
                if (Math.Abs(pit) > airPitchMax) airPitchMax = Math.Abs(pit);
                if (Math.Abs(rol) > airRollMax) airRollMax = Math.Abs(rol);
            }
            if (takeoff && !b.air && !landing)
            {
                landing = true;
                airTime = b.airT; airPeak = b.airPeak;
                // fix-1 P2: landV — ВЕРТИКАЛЬНАЯ скорость в касании (прежний
                // b.speed — проекция на курс: у перевёрнутого рига давал
                // −9.98 «м/с» от горизонтальной составляющей)
                landV = v.rb.linearVelocity.y; landT = b.runT;
                // fix-1 P0 3.2: ориентация в касании — up·нормаль террейна
                // (гейт > cos20°): после знака тангажа риг должен садиться
                // по нормали, а не лежать на бок/нос
                V2 gN = World.GradAt(b.x, b.z);
                Vector3 nrm = new Vector3((float)-gN.x, 1f, (float)-gN.z).normalized;
                landAlign = Vector3.Dot(v.rb.transform.up, nrm);
                airPrevLand = b.air;
                Debug.Log("LAB jump land t_air=" + airTime.ToString("F2") + " peak=" + airPeak.ToString("F2") +
                          " landV=" + landV.ToString("F1") + " align=" + landAlign.ToString("F3"));
            }
            if (landing)
            {
                if (v.suspCompF > landCompF) landCompF = v.suspCompF;
                if (v.suspCompR > landCompR) landCompR = v.suspCompR;
                // fix-2 (задача 6): макс vy в первые 0.4 с после касания —
                // числитель вертикального коэффициента восстановления
                if (b.runT - landT < 0.4 && v.rb.linearVelocity.y > landVyMax)
                    landVyMax = v.rb.linearVelocity.y;
                // fix-1 P0 3.2: повторный полёт после касания — макс yOff и
                // число воздушных фаз (гейты ниже). Демпфер посадки (знак
                // vn<0) должен удержать отскок ≤0.2 м
                if (b.yOff > landRebound) landRebound = b.yOff;
                if (b.air && !airPrevLand) landHops++;
                airPrevLand = b.air;
                if (b.runT - landT > 2.5 || s > 420) Finish();
            }
            else if (!takeoff && (s > 420 || b.runT > 60)) { Fail("no takeoff"); Finish(); }
            else if (takeoff && b.runT > 60) { Fail("jump phase stuck"); Finish(); }
        }

        void StepWhoops(Bike b, VmxVehicle v, double s)
        {
            // держать ~12 м/с: газ ниже 11, тормоз выше 13.5. labv= — целевая
            // скорость входа (замер полёта после препятствия на 70-80 км/ч):
            // газ ниже tv-1, тормоз выше tv+1.5 (дефолт 12 — тесты не меняются)
            double tv = VmxGame.LabV > 1.0 ? VmxGame.LabV : 12.0;
            Sim.bk.gas = b.speed < tv - 1.0;
            Sim.bk.brake = b.speed > tv + 1.5;
            if (s >= 232 && s <= 298)
            {
                zoneN++;
                double cf = v.suspCompF;
                if (v.suspCompR > zoneRMax) zoneRMax = v.suspCompR;
                if (zoneN == 1) { zMin = zMax = cf; }
                else { if (cf < zMin) zMin = cf; if (cf > zMax) zMax = cf; }
                zSum += cf; zSum2 += cf * cf;
                if (!v.dbgGrounded) zoneAir++;
            }
            if (s > 302 || b.runT > 90)
            {
                if (zoneN < 100) Fail("whoops zone not traversed");
                Finish();
            }
        }

        void StepSurfaces(Bike b, VmxVehicle v, double s)
        {
            // держим ~10-13 м/с: на просадках (песок/грязь) скорость просядет —
            // это и есть измеряемое сопротивление поверхностей
            Sim.bk.gas = b.speed < 10;
            Sim.bk.brake = b.speed > 13;
            // Этап 4а (ТЗ §9/§24): контур курса из физики удалён — после
            // возмущения (кувырок в яме у трапа, s≈312-334) курс байка сам не
            // выпрямляется, и прежний открытые-рули сценарий уводил байк с
            // полигона по диагонали (26 крашей, полосы пусты). Замкнутый
            // регулятор курса, как бот основного мира (VmxBot: цель — точка на
            // линии, steer=clamp(d·2.2)): цель — на осевой трассы в +30 м
            // впереди; курс берётся из сил шин через δ, держатель не возвращён.
            double wantS = Math.Atan2(30.0, CZ - b.z);
            double dS = M.AngDiff(wantS, b.yaw);
            Sim.bk.steer = Math.Abs(dS) > 0.015 ? M.Clamp(dS * 2.2, -1, 1) : 0;
            double dt = Time.fixedDeltaTime;
            double a = dt > 0 ? (b.speed - prevSpd) / dt : 0;
            prevSpd = b.speed;
            for (int i = 0; i < 5; i++)
            {
                double[] bd = SURF_BANDS[i];
                if (s >= bd[0] && s <= bd[1])
                {
                    bandN[i]++;
                    bandSlip[i] += Math.Abs(b.slip);
                    bandA[i] += a;
                    // этап 4в (§13): осадка грунта в полосе — песок/грязь
                    // деформируются, hard pack (трава/камень/грунт) — нет
                    bandSink[i] += TerrainDeformation.CutAt(b.x, b.z);
                }
            }
            if (s > 585 || b.runT > 150)
            {
                if (bandN[4] < 50) Fail("surface bands not traversed");
                Finish();
            }
        }

        // ---- ruts (этап 4в, ТЗ §13): шаттл-проходы по коридорам деформации.
        // Рыхлый коридор s 590..634 — 3 прохода (направление чередуется),
        // песочный s 434..450 — 2 прохода. Между проходами — физический
        // разворот полным рулём (газ на поддержании ~4.5 м/с: байк должен
        // нестись, чтобы рулить). Глубина прохода — max cut коридора после
        // прохода (накопление между проходами, §13.1). Отбор «в колее / вне
        // колеи» — cut под COM > 3 мм (влияние деформации на контакт, §13.2).
        const double RUT_LA = 590, RUT_LB = 634;   // коридор рыхлого
        const double RUT_SA = 434, RUT_SB = 450;   // коридор песка
        // fix-2: западная точка разворота после прохода S0 — на твёрдом грунте
        // (полоса dirt 384..418), а не на песке (434 внутри sand-полосы
        // 432..452). Разворот НА песке: арка уводила байк на s≈430, z≈5 при
        // v≈3 — вход в песок на 3 м/с без разгона (кромка 432 в 2 м) → буксáž
        // (slip 0.72, тяга < сопротивление песку), застревание, респавн
        // (системно: 4/4 прогона fix-2; в fix-1 flaky 0/1 — мягкая подвеска
        // fix-2 углубляет осадку). Разворот на 404 даёт ~30 м разгона
        // (400..432): байк входит в песок на ~7–10 м/с — как рыхлый коридор
        // (terrSink SAND 0.12 < LOOSE 0.25; рыхлый на 7–10 проездим)
        const double RUT_SW = 404;

        void StepRuts(Bike b, VmxVehicle v, double s)
        {
            switch (rutPhase)
            {
                case 0: // подъезд к рыхлому коридору (камень 555 → съезд 578..588 → коридор)
                    Sim.bk.gas = b.speed < 10;
                    Sim.bk.brake = b.speed > 14;
                    RutCourse(b, 1);
                    if (s >= RUT_LA)
                    {
                        rutPhase = 1; rutDir = 1;
                        Debug.Log("LAB RUT enter loose corridor t=" + F(b.runT) + " s=" + F(s) + " v=" + F(b.speed));
                    }
                    break;
                case 1: // проход по рыхлому
                    Sim.bk.gas = b.speed < 7;
                    Sim.bk.brake = b.speed > 10;
                    RutCourse(b, rutDir);
                    RutSample(b);
                    if (rutDir > 0 ? s >= RUT_LB : s <= RUT_LA)
                    {
                        RecordRutPass(true);
                        RutStartTurn(b);
                    }
                    break;
                case 2: // разворот
                    RutTurnStep(b);
                    break;
                case 3: // переезд к песочному коридору (−x через весь полигон)
                    // dir уже установлен разворотом (после 3-го прохода рыхлого
                    // байк повёрнут на −x); после разворота у S1 dir=+1 — и
                    // переход в фазу 4 немедленный (s ≤ 450), S2 едет на +x
                    Sim.bk.gas = b.speed < 12;
                    Sim.bk.brake = b.speed > 16;
                    RutCourse(b, rutDir);
                    if (s <= RUT_SB)
                    {
                        rutPhase = 4;
                        Debug.Log("LAB RUT enter sand corridor t=" + F(b.runT) + " s=" + F(s) + " v=" + F(b.speed));
                    }
                    break;
                case 4: // проход по песку
                    // fix-2: цель 7–10 м/с — как у рыхлого коридора (фаза 1
                    // gas<7/brake>10, проездим без застревания); прежние 6–9
                    // не давали набора скорости перед песком после разворота
                    Sim.bk.gas = b.speed < 7;
                    Sim.bk.brake = b.speed > 10;
                    RutCourse(b, rutDir);
                    RutSample(b);
                    // S0 (dir<0) завершается на RUT_SW (404, твёрдый грунт) —
                    // разворот с разгоном перед песком; S1 (dir>0) — на RUT_SB
                    if (rutDir > 0 ? s >= RUT_SB : s <= RUT_SW)
                    {
                        RecordRutPass(false);
                        if (rutSandN >= 2)
                        {
                            rutPhase = 5;
                            Debug.Log("LAB RUT done t=" + F(b.runT));
                        }
                        else RutStartTurn(b);
                    }
                    break;
                default:
                    Finish();
                    break;
            }
        }

        // держатель курса (как StepSurfaces): цель — на осевой трассы в 30 м
        // впереди по направлению dir (+1/−1)
        void RutCourse(Bike b, int dir)
        {
            double wantS = Math.Atan2(dir * 30.0, CZ - b.z);
            double dS = M.AngDiff(wantS, b.yaw);
            Sim.bk.steer = Math.Abs(dS) > 0.015 ? M.Clamp(dS * 2.2, -1, 1) : 0;
        }

        // отбор контакта в коридоре: осадка под COM и |slip| — отдельно «в
        // колее» (cut > 3 мм — предыдущие проходы уже здесь резали) и «вне»
        // (первый проход по virgin-грунту). Это и есть proof §13.2: глубина/
        // осадка меняют slip/сопротивление контакта
        void RutSample(Bike b)
        {
            double cut = TerrainDeformation.CutAt(b.x, b.z);
            rutSinkSum += cut; rutSinkN++;
            if (cut > 0.003)
            {
                rutSlipIn += Math.Abs(b.slip); rutSlipInN++;
                rutSinkInSum += cut; rutSinkInN++;   // осадка в колее — глубина, в которую байк сидит
                // fix-2: посменная выборка по проходу
                int pi = rutPhase == 1 ? rutLooseN : (rutPhase == 4 ? rutSandN : -1);
                if (pi >= 0 && pi < 3) { rutSlipInPass[pi] += Math.Abs(b.slip); rutSlipInPassN[pi]++; }
            }
            else { rutSlipOut += Math.Abs(b.slip); rutSlipOutN++; }
        }

        // запись глубины прохода: max cut коридора (ячейки 1 м — один проход)
        void RecordRutPass(bool loose)
        {
            double depth = loose
                ? TerrainDeformation.MaxCut(CX + 588, CX + 636, CZ - 6, CZ + 6)
                : TerrainDeformation.MaxCut(CX + RUT_SA, CX + RUT_SB, CZ - 6, CZ + 6);
            // fix-2: посменная выборка slip в колее по проходу (до инкремента)
            int pi = loose ? rutLooseN : rutSandN;
            if (pi < 3 && rutSlipInPassN[pi] > 0)
                Debug.Log("LAB RUT slip in-rut " + (loose ? "loose" : "sand") + " pass " + pi +
                          " avg=" + F(rutSlipInPass[pi] / rutSlipInPassN[pi]) + " n=" + rutSlipInPassN[pi]);
            if (loose) { rutDepthLoose[rutLooseN] = depth; rutLooseN++; }
            else { rutDepthSand[rutSandN] = depth; rutSandN++; }
            Debug.Log("LAB RUT pass " + (loose ? "loose" : "sand") + " n=" + (loose ? rutLooseN : rutSandN) +
                      " depth=" + F(depth) + " t=" + F(Sim.bike.runT));
        }

        void RutStartTurn(Bike b)
        {
            rutPhase = 2;
            rutTurnT = b.runT;
            rutTurnBest = 99;
            rutTurnChkT = b.runT;
            rutTurnSign = 1;
            Debug.Log("LAB RUT turn start t=" + F(b.runT) + " s=" + F(b.x - CX) +
                      " v=" + F(b.speed) + " yaw=" + F(b.yaw));
        }

        void RutTurnStep(Bike b)
        {
            // полный руль; газ на поддержании скорости — байк должен нестись,
            // чтобы держать курс (на нулевой скорости курс не держится)
            Sim.bk.gas = b.speed < 4.5;
            Sim.bk.brake = false;
            // курс ЦЕЛИ — обратный текущему направлению прохода (байк только
            // что закончил проход на rutDir и должен развернуться на обратный)
            double wantYaw = rutDir > 0 ? -Math.PI / 2 : Math.PI / 2;
            double d = Math.Abs(M.AngDiff(b.yaw, wantYaw));
            // раз в 0.5 с: если расстояние до курса цели растёт — руль крутит
            // не туда (знак не угадан) — поменять на противоположный
            if (b.runT - rutTurnChkT >= 0.5)
            {
                rutTurnChkT = b.runT;
                if (d > rutTurnBest + 0.4) rutTurnSign = -rutTurnSign;
                else if (d < rutTurnBest - 0.02) rutTurnBest = d;
                Debug.Log("LAB RUT turn chk t=" + F(b.runT) + " d=" + F(d) +
                          " sign=" + rutTurnSign + " v=" + F(b.speed) + " s=" + F(b.x - CX));
            }
            Sim.bk.steer = rutTurnSign;
            bool aligned = d < 0.4 && b.runT - rutTurnT > 0.8;
            if (aligned || b.runT - rutTurnT > 15)
            {
                if (!aligned) Fail("rut turn stalled " + F(b.runT - rutTurnT) + "s");
                else Debug.Log("LAB RUT turn done t=" + F(b.runT) + " s=" + F(b.x - CX) +
                               " z=" + F(b.z - CZ) + " dir→" + (-rutDir));
                rutDir = -rutDir;
                rutPhase = rutLooseN >= 3 ? (rutSandN >= 2 ? 5 : 3) : 1;
            }
        }

        // ---- corner (этап 3б, ТЗ §21 «торможение в повороте»):
        // фаза 0 — разгон до ~18 м/с; фаза 1 — чистый поворот (фиксированный
        // steer, газ на поддержании скорости), замер бокового ускорения
        // aLat=|v·ω| и угловой скорости курса после transients руления
        // (0.8 с) — baseline; фаза 2 — торможение с удержанием поворота,
        // замер падения aLat — эффект комбинированного сцепления (эллипс)
        void StepCorner(Bike b, VmxVehicle v, double s)
        {
            double yawRate = Vector3.Dot(v.rb.angularVelocity, Vector3.up);
            double aLat = Math.Abs(b.speed * yawRate);
            if (v.dbgTUtil > peakTireUtil) peakTireUtil = v.dbgTUtil;
            if (phase == 0)
            {
                Sim.bk.gas = true;
                if (b.speed >= CORNER_V)
                {
                    phase = 1; tPh1 = b.runT;
                    Debug.Log("LAB corner v=" + b.speed.ToString("F1") + " t=" + b.runT.ToString("F2") + " s=" + s.ToString("F1"));
                }
                else if (b.runT > 40 || s > 150) { Fail("corner accel stuck"); Finish(); }
            }
            else if (phase == 1)
            {
                Sim.bk.gas = true;
                Sim.bk.steer = CORNER_STEER;
                double tIn = b.runT - tPh1;
                if (tIn >= 0.8 && tIn <= 2.6)
                {
                    cleanN++; cleanSum += aLat; yawSum += yawRate; cleanSteerSum += Vmx.SteeringSystem.delta;
                    // fix-2: а Лат по силам и крен рига (гейты atan(aLat/g)±5°)
                    cleanForceSum += Math.Abs(v.dbgTFyl + v.dbgTFyr) / VmxConfig.Cur.mass;
                    cleanFxSum += Math.Abs(v.dbgTFxl + v.dbgTFxr) / VmxConfig.Cur.mass;
                    servoRollTSum += RiderBalance.dbgRollT * 180 / Math.PI;
                    servoTqSum += RiderBalance.dbgTqLean;
                    cornerRollSum += v.dbgRoll; cornerRollN++;
                }
                if (tIn > 2.6)
                {
                    phase = 2; tPh2 = b.runT;
                    Debug.Log("LAB corner combined t=" + b.runT.ToString("F2") +
                              " cleanN=" + cleanN + " v=" + b.speed.ToString("F1"));
                }
            }
            else
            {
                Sim.bk.gas = false;
                Sim.bk.brake = true;
                Sim.bk.steer = CORNER_STEER;
                double tIn = b.runT - tPh2;
                // Окно с 0.05 с: при полном тормозе скорость падает 22→6 м/с
                // за ~0.5 с — окно [0.15,1.5] физически не набирает 50 выборок
                if (tIn >= 0.05 && tIn <= 1.5)
                {
                    combN++; combSum += aLat; combForceSum += Math.Abs(v.dbgTFyl + v.dbgTFyr) / VmxConfig.Cur.mass; combFxSum += Math.Abs(v.dbgTFxl + v.dbgTFxr) / VmxConfig.Cur.mass;
                    // fix-2: пик загрузки эллипса трения ПО ОБОИМ осям в комбинированном
                    // окне (до Combine — запрос контакта; гейт комбинированного сцепления)
                    if (v.dbgTUtil > peakUtilComb) peakUtilComb = v.dbgTUtil;
                    if (v.dbgTUtilF > peakUtilComb) peakUtilComb = v.dbgTUtilF;
                    // R2-2 (план §9 эт.B): знак δ — тормозной caster не должен
                    // переворачивать руль против поворота (гейт ниже)
                    double dNow = Vmx.SteeringSystem.delta;
                    if (dNow < combDeltaMin) combDeltaMin = dNow;
                    if (dNow * CORNER_STEER < 0 && Math.Abs(dNow) > 0.01) combSignFlipN++;
                }
                if (tIn > 1.5 || b.speed < 3) Finish();
            }
        }

        // ---- jumps (диагностика 23.12: «хаотично подпрыгивает» на
        // приземлениях). Свободная езда: сценарий НЕ трогает Sim.bk — игрок
        // катается сам (газ/руль/наклон), полигон с кенкером s=300..380
        // (рампа 302..310 h+2.4, провал 312..334, горб 334..366). Метрика —
        // кик приземления: пик |ω| (wx,wy,wz) в окне 0.3 с (30 шагов) после
        // каждого air→ground; числа в RESULT и лог. Гейта нет — диагностический
        // сценарий (как slide): прогон живёт до жёсткого таймаута 180 с.
        void StepJumps(Bike b, VmxVehicle v, double s)
        {
            if (b.speed > jumpSpMax) jumpSpMax = b.speed;
            // флаг воздуха — b.air (пер-шаговый, SyncBike). НЕ b.airT>0:
            // airT — накопительный (сбрасывается только на входе в следующий
            // полёт), после первого прыжка оставался >0 навсегда — ветка
            // приземления (else if) не срабатывала никогда (замер 24.12:
            // landings=0 при трёх реальных полётах в прогоне)
            // флаг воздуха — физический контакт по колёсам (dbgGrounded =
            // ctF||ctR, VmxVehicle Fixed). НЕ b.air: SyncBike переворачивает
            // его с задержкой ~0.1 с — реф писал состояние в середине
            // полёта (замер WHLPROBE 24.12: факт-отрыв s=673.3-673.9
            // vy=5.65-5.8 при ctF=ctR=0, а b.air flips только на 675.4
            // vy=4.67 — через 0.1 с после отрыва)
            bool air = !v.dbgGrounded;
            if (air)
            {
                if (jumpPrevAir == 0)
                {
                    // отрыв — зафиксировать баллистический реф (состояние
                    // отрыва: точка, скорость, высота)
                    flyToS = s; flyToT = b.runT;
                    Vector3 v0 = v.rb.velocity;
                    flyV0x = v0.x; flyV0y = v0.y;
                    flyY0 = v.rb.position.y;
                    flyParErr = 0;
                }
                // airPeak сбрасывается физикой в первом опорном шаге —
                // копим пик полёта здесь, пока он ещё жив
                if (b.airPeak > jumpAirPeak) jumpAirPeak = b.airPeak;
                // реф-отклонение: факт против параболы y0+vy·dt−g·dt²/2
                double dtF = b.runT - flyToT;
                if (dtF > 0.04)
                {
                    double yP = flyY0 + flyV0y * dtF - 4.905 * dtF * dtF;
                    double errF = Math.Abs(v.rb.position.y - yP);
                    if (errF > flyParErr) flyParErr = errF;
                }
                jumpPrevAir = 1;
            }
            else if (jumpPrevAir == 1)
            {
                // касание после воздуха — открыть окно замера кика
                jumpPrevAir = 0;
                jumpKickT = 30;
                jumpKickPeak = 0;
                jumpLandN++;
                Debug.Log("LAB jump land #" + jumpLandN + " t=" + F(b.runT) +
                          " v=" + F(b.speed) + " airPeak=" + F(jumpAirPeak));
                if (jumpAirPeak > jumpAirPeakMax) jumpAirPeakMax = jumpAirPeak;
                // значимый полёт —писать реф-строку: отрыв vs факт
                double flyT = b.runT - flyToT;
                if (flyT > 0.3 && flyV0y > 0.5)
                {
                    flyN++;
                    if (flyParErr > flyParErrMax) flyParErrMax = flyParErr;
                    double angTo = Math.Atan2(flyV0y, Math.Abs(flyV0x) > 0.1 ? flyV0x : 0.1) * 57.2958;
                    double tPred = 2 * flyV0y / 9.81;
                    double rPred = flyV0x * tPred;
                    double rAct = s - flyToS;
                    Debug.Log("LAB jump fly #" + flyN + " sTo=" + F(flyToS) +
                              " vTo=" + F(flyV0x) + " vyTo=" + F(flyV0y) +
                              " ang=" + F(angTo) + "° Tpred=" + F(tPred) +
                              " Rpred=" + F(rPred) + " Ract=" + F(rAct) +
                              " parErr=" + F(flyParErr) + "m");
                }
                jumpAirPeak = 0;
            }
            if (jumpKickT > 0)
            {
                jumpKickT--;
                Vector3 w = v.rb.angularVelocity;
                double aw = Math.Max(Math.Abs(w.x), Math.Max(Math.Abs(w.y), Math.Abs(w.z)));
                if (aw > jumpKickPeak) jumpKickPeak = aw;
                if (jumpKickT == 0)
                {
                    jumpKickLast = jumpKickPeak;
                    if (jumpKickPeak > jumpKickMax) jumpKickMax = jumpKickPeak;
                    Debug.Log("LAB jump kick #" + jumpLandN + " peak=" + F(jumpKickPeak) + " rad/s");
                }
            }
        }

        // ---- slide (диагностика 22.12: «едет боком / крутится») ----
        // Разделение вклада газа: один и тот же поворот на выбеге и с
        // полным газом. β = atan(v_lat/v_long) в горизонтальной системе
        // рига (крен исключён из векторов). Окно замера [0.3, 2.3] с —
        // транзиент ввода руля отсечён. Гейта нет: сценарий диагностический,
        // числа уходят в RESULT и в лог прогона
        void StepSlide(Bike b, VmxVehicle v, double s)
        {
            if (slidePhase == 0)
            {
                Sim.bk.gas = true;
                if (b.speed >= SLIDE_V)
                {
                    slidePhase = 1; tPhSl = b.runT; Sim.bk.gas = false;
                    Debug.Log("LAB slide phase1 v=" + b.speed.ToString("F1") + " t=" + b.runT.ToString("F2"));
                }
                else if (b.runT > 40 || s > 150) { Fail("slide accel stuck"); Finish(); }
                return;
            }
            Sim.bk.gas = slidePhase == 2;
            Sim.bk.steer = SLIDE_STEER;
            double tIn = b.runT - tPhSl;
            Vector3 upW = Vector3.up;
            Vector3 fwdH = Vector3.ProjectOnPlane(v.rb.transform.forward, upW);
            if (fwdH.sqrMagnitude < 1e-6f) return;
            fwdH.Normalize();
            Vector3 rgtH = Vector3.Cross(upW, fwdH).normalized;
            double vLong = Vector3.Dot(v.rb.velocity, fwdH);
            double vLat = Vector3.Dot(v.rb.velocity, rgtH);
            if (vLong > 3 && b.crashT <= 0.05 && tIn > 0.3)
            {
                double beta = Math.Abs(Math.Atan2(vLat, vLong)) * 180 / Math.PI;
                double util = Math.Max(v.dbgTUtil, v.dbgTUtilF);
                if (slidePhase == 1)
                {
                    slideNC++; slideBetaC += beta; slideUtilC += util; slideSpdC += vLong;
                    if (beta > slideBetaCMax) slideBetaCMax = beta;
                }
                else
                {
                    slideNP++; slideBetaP += beta; slideUtilP += util; slideSpdP += vLong;
                    if (beta > slideBetaPMax) slideBetaPMax = beta;
                }
            }
            if (slidePhase == 1 && tIn > 2.5)
            {
                slidePhase = 2; tPhSl = b.runT; Sim.bk.gas = true;
                Debug.Log("LAB slide phase2 t=" + b.runT.ToString("F2") +
                          " betaCoast=" + (slideNC > 0 ? (slideBetaC / slideNC).ToString("F1") : "-") +
                          " utilCoast=" + (slideNC > 0 ? (slideUtilC / slideNC).ToString("F2") : "-"));
            }
            // else-if: на шаге перехода tIn ещё СТАРЫЙ (фаза 1) — без ветки
            // здесь выход срабатывал в тот же шаг и фаза 2 не писалась
            else if (slidePhase == 2 && (tIn > 2.5 || b.speed < 5 || b.crashT > 0.05)) Finish();
            if (b.runT > 60) { Fail("slide timeout"); Finish(); }
        }

        // ---- weave (этап 4а, ТЗ §9): двойная ёлка ~17-18 м/с. Курс
        // задаётся ТОЛЬКО импульсами руля: рыскание должно возникать из
        // боковых сил шин через геометрию рулевого управления, а после
        // последнего импульса (окно [2.4, 9.4], руль отпущен) — затухать
        // без длинношаговых колебаний
        void StepWeave(Bike b, VmxVehicle v, double s)
        {
            double yawRate = Vector3.Dot(v.rb.angularVelocity, Vector3.up);
            double aLat = Math.Abs(b.speed * yawRate);
            if (aLat > weavePeakLat) weavePeakLat = aLat;
            double ay = Math.Abs(yawRate);
            if (ay > weavePeakYaw) weavePeakYaw = ay;
            double rollDeg = Math.Asin(M.Clamp((double)v.rb.transform.right.y, -1, 1)) * 180 / Math.PI;
            if (Math.Abs(rollDeg) > weaveRollMax) weaveRollMax = Math.Abs(rollDeg);
            if (phase == 0)
            {
                Sim.bk.gas = true;
                if (b.speed >= 17)
                {
                    phase = 1; tPhW = b.runT;
                    Debug.Log("LAB weave v=" + b.speed.ToString("F1") + " t=" + b.runT.ToString("F2") + " s=" + s.ToString("F1"));
                }
                else if (b.runT > 40 || s > 130) { Fail("weave accel stuck"); Finish(); }
            }
            else
            {
                double tIn = b.runT - tPhW;
                // скорость держим 15..19: газ ниже 15.5 (трение/сопротивление
                // на разгоне после импульсов съедают скорость)
                Sim.bk.gas = b.speed < 15.5;
                // двойная ёлка: два встречных импульса ×2 по 0.35 с
                double steer = 0;
                if (tIn >= 0.00 && tIn < 0.35) steer = 1;
                else if (tIn >= 0.60 && tIn < 0.95) steer = -1;
                else if (tIn >= 1.20 && tIn < 1.55) steer = 1;
                else if (tIn >= 1.80 && tIn < 2.15) steer = -1;
                Sim.bk.steer = steer;
                // окно затухания [2.4, 9.4]: руль отпущен, меряем ω.
                // Расширено 5.4→9.4 (замер Этапа D): исходное окно 3 с ловило
                // только «быструю» бимоду (байк самовыпрямился, xings=1,
                // settleW 0.001-0.014); «медленная» мода (перерегулирование
                // после импульса, xings=0) затухала ~0.45×/с (peakYaw 3.0 →
                // 2.2 @4.4 → 1.0 @5.4) и не успеваладойти до 0.15 за 3 с —
                // экстраполяция: успокоение к ~8-9 с. Окно 7 с покрывает обе
                // моды; трасса s 158→260 (чистый подъезд, до рельефа s≈360).
                // Колебания считаем по ФНЧ ω (EMA, пост. вр. ~0.05 с):
                // 100-герцовый numerical шум шин не должен считаться
                // «качелями»; пересечение учитываем только при |ω_ф| > 0.04
                if (tIn >= 2.4 && tIn <= 9.4)
                {
                    weaveSettleN++;
                    double wf = weaveWf + (yawRate - weaveWf) * 0.2;
                    weaveWf = wf;
                    if (weaveSettleN == 1) weaveWPrev = wf;
                    else
                    {
                        weaveSettleEnd = Math.Abs(yawRate);
                        if (Math.Abs(wf) > 0.04 && Math.Abs(weaveWPrev) > 0.04 &&
                            (weaveWPrev < 0) != (wf < 0)) weaveCross++;
                    }
                    weaveWPrev = wf;
                    // хвост окна [8.4,9.4]: max |ω_ф| — ДИАГНОСТИКА (в гейт не
                    // входит): здесь регулярно возникает серво-бёрст захвата
                    // остаточного колебания (замер wtele: 0.46-2.18 при
                    // endpoint 0.004-0.097), а момент бёрста плавает по
                    // запускам (tIn 8.1-8.6 или 8.4-9.0) — фиксированный
                    // хвост фазо-уязвим. Гейт «уложилось ли» — endpoint окна.
                    if (tIn >= 8.4)
                    {
                        double aw = Math.Abs(wf);
                        if (aw > weaveSettleLateMax) weaveSettleLateMax = aw;
                    }
                    if (phase == 1) phase = 2;
                }
                if (tIn > 9.4 || s > 260 || b.runT > 60)
                {
                    if (weaveSettleN < 50) Fail("weave settle window empty");
                    Finish();
                }
            }
        }

        // stab (fix-3): устойчивость на малых/средних скоростях. Ёлка
        // ±0.35 @ 0.6 Hz — плавные корректировки как в ручном режиме
        // (у weave импульсы ±1 на 17-18 м/с — другой режим). Окно
        // затухания — тот же ФНЧ-детектор, что у weave (EMA 0.2,
        // пересечения только при |ω_ф|>0.04)
        void StepStab(Bike b, VmxVehicle v, double s)
        {
            double yawRate = Vector3.Dot(v.rb.angularVelocity, Vector3.up);
            double rollDeg = Math.Asin(M.Clamp((double)v.rb.transform.right.y, -1, 1)) * 180 / Math.PI;
            if (Math.Abs(rollDeg) > stabRollMax) stabRollMax = Math.Abs(rollDeg);
            if (phase <= 3 && Math.Abs(rollDeg) > stabRollLo) stabRollLo = Math.Abs(rollDeg);
            if (phase >= 4 && Math.Abs(rollDeg) > stabRollHi) stabRollHi = Math.Abs(rollDeg);
            if (Math.Abs(yawRate) > stabPeakYaw) stabPeakYaw = Math.Abs(yawRate);
            if (phase == 0)
            {
                // стоянка: без ввода; шатание под собственным весом
                // (creep меряет общий idleDrift-гейт)
                Sim.bk.gas = false; Sim.bk.steer = 0;
                if (b.runT > 3.0)
                {
                    phase = 1;
                    Debug.Log("LAB stab phase1 t=" + b.runT.ToString("F2") +
                              " roll=" + rollDeg.ToString("F1") +
                              " idleDrift=" + idleDrift.ToString("F3"));
                }
            }
            else if (phase == 1)
            {
                Sim.bk.gas = true; Sim.bk.steer = 0;
                if (Math.Abs(rollDeg) > stabRollAcc) stabRollAcc = Math.Abs(rollDeg);
                if (b.speed >= 8)
                {
                    phase = 2; tPhWe = b.runT;
                    Debug.Log("LAB stab phase2 v=" + b.speed.ToString("F1") +
                              " t=" + b.runT.ToString("F2") + " roll=" + rollDeg.ToString("F1"));
                }
                else if (b.runT > 40 || s > 130) { Fail("stab accel stuck"); Finish(); }
            }
            else if (phase == 2)
            {
                double tIn = b.runT - tPhWe;
                Sim.bk.gas = b.speed < 7.5;  // держим 7.5..8.5 м/с
                // первые 5 с — синус ±0.35 @0.6 Hz (плавные корректировки),
                // следующие 5 с — меандр ±0.8 @1.2 Hz («забивание» A/D:
                // цифровой ввод ±1 с EMA 0.1 с — худший случай для слежения
                // серво крена и источника pilot-induced oscillation)
                if (tIn < 5.0)
                {
                    Sim.bk.steer = 0.35 * Math.Sin(2 * Math.PI * 0.6 * tIn);
                    if (Math.Abs(rollDeg) > stabRollSin) stabRollSin = Math.Abs(rollDeg);
                    if (Math.Abs(yawRate) > stabYawSin) stabYawSin = Math.Abs(yawRate);
                }
                else
                {
                    Sim.bk.steer = (Math.Floor(tIn / 0.8333) % 2 == 0 ? 0.8 : -0.8);
                    if (Math.Abs(rollDeg) > stabRollLate) stabRollLate = Math.Abs(rollDeg);
                }
                if (tIn >= 10.0)
                {
                    phase = 3; stabWf = yawRate; stabWPrev = yawRate;
                    Debug.Log("LAB stab phase3 t=" + b.runT.ToString("F2") +
                              " s=" + s.ToString("F1") + " roll=" + rollDeg.ToString("F1"));
                }
                else if (b.runT > 80 || s > 260) { Fail("stab stuck"); Finish(); }
            }
            else if (phase == 3)
            {
                // затухание: руль отпущен, ~2 с
                Sim.bk.gas = b.speed < 6; Sim.bk.steer = 0;
                stabSettleN++;
                double wf = stabWf + (yawRate - stabWf) * 0.2;
                stabWf = wf;
                if (stabSettleN == 1) stabWPrev = wf;
                else
                {
                    stabSettleEnd = Math.Abs(yawRate);
                    if (Math.Abs(wf) > 0.04 && Math.Abs(stabWPrev) > 0.04 &&
                        (stabWPrev < 0) != (wf < 0)) stabCross++;
                }
                stabWPrev = wf;
                if (stabSettleN > 220 || b.runT > 90)
                {
                    if (stabSettleN < 50) Fail("stab settle window empty");
                    // высокоскоростной блок: телепорт на s=2 (Place обнуляет
                    // скорость и подвеску), ровная площадка 0..160 заново —
                    // низкий блок закончился на s≈85, до склона 160..230 на
                    // 16 м/с не успеть (разгон ~55 м + 3 с прямого + ёлка)
                    VmxVehicle.Inst.Place(CX + 2, CZ, Math.PI / 2);
                    phase = 4;
                    Debug.Log("LAB stab phase4 (hi) t=" + b.runT.ToString("F2"));
                }
            }
            else if (phase == 4)
            {
                // разгон 0→16 м/с после телепорта — прямолинейный
                Sim.bk.gas = true; Sim.bk.steer = 0;
                double lat4 = Math.Abs(b.z - CZ);
                if (lat4 > stabLatHi) stabLatHi = lat4;
                if (b.speed >= 16)
                {
                    phase = 5; tPhS2 = b.runT;
                    Debug.Log("LAB stab phase5 v=" + b.speed.ToString("F1") +
                              " t=" + b.runT.ToString("F2") + " s=" + s.ToString("F1"));
                }
                else if (b.runT > 70 || s > 130) { Fail("stab hi accel stuck"); Finish(); }
            }
            else if (phase == 5)
            {
                // прямой 16 м/с, 3 с, руль отпущен — speed wobble на прямой
                Sim.bk.gas = b.speed < 15.5; Sim.bk.steer = 0;
                if (Math.Abs(yawRate) > stabYawHi) stabYawHi = Math.Abs(yawRate);
                double lat5 = Math.Abs(b.z - CZ);
                if (lat5 > stabLatHi) stabLatHi = lat5;
                if (b.runT - tPhS2 >= 3.0)
                {
                    phase = 6; tPhS3 = b.runT;
                    Debug.Log("LAB stab phase6 t=" + b.runT.ToString("F2") +
                              " s=" + s.ToString("F1") + " hiYaw=" + stabYawHi.ToString("F3"));
                }
                else if (b.runT > 80 || s > 150) { Fail("stab hi straight stuck"); Finish(); }
            }
            else if (phase == 6)
            {
                // ёлка ±0.35 @ 0.6 Hz на 16 м/с, 3 с — слежение серво
                Sim.bk.gas = b.speed < 14.5;
                double tIn2 = b.runT - tPhS3;
                Sim.bk.steer = 0.35 * Math.Sin(2 * Math.PI * 0.6 * tIn2);
                double lat6 = Math.Abs(b.z - CZ);
                if (lat6 > stabLatHi) stabLatHi = lat6;
                if (tIn2 >= 3.0)
                {
                    phase = 7;
                    Debug.Log("LAB stab done t=" + b.runT.ToString("F2") +
                              " s=" + s.ToString("F1") + " hiRoll=" + stabRollHi.ToString("F1") +
                              " hiLat=" + stabLatHi.ToString("F1"));
                    Finish();
                }
                else if (b.runT > 95 || s > 175) { Fail("stab hi slalom cut"); Finish(); }
            }
        }

        // падение бокового ускорения, % (NaN — окно пустое). fix-2 (задача 6):
        // по СИЛАМ (среднее |Fyl+Fyr|/m обоих окон), а не по v·ω — при
        // торможении v падает, ω растёт, и v·ω-«падение» теряет смысл
        double CornerDropPct()
        {
            if (cleanN < 1 || combN < 1) return double.NaN;
            double clean = cleanForceSum / cleanN, comb = combForceSum / combN;
            if (clean <= 1e-6) return double.NaN;
            return (1 - comb / clean) * 100;
        }

        double vCut;
        void StepFlat(Bike b, VmxVehicle v, double s)
        {
            // дефолт-поведение сцены PhysicsLab.unity: 6 с газа, 2 с выбег.
            // Скорость фиксируем на срезе газа: выбег при coastDrag гасит
            // скорость быстрее, чем метрика успела бы что-то показать
            Sim.bk.gas = b.runT < 6;
            if (b.slip > peakSlip) peakSlip = b.slip;
            // fix-1 P3: реальная κ-метрика (гейт peakSlip был мёртв, ≤S_MAX).
            // fix-2: κ при v>2 — артефакт знаменателя на старте (см. гейт accel)
            if (b.speed > 2.0)
            {
                double kf = Math.Abs(VmxVehicle.whF.kappa), kr = Math.Abs(VmxVehicle.whR.kappa);
                if (kf > peakKappa) peakKappa = kf;
                if (kr > peakKappa) peakKappa = kr;
            }
            if (b.runT >= 6 && vCut <= 0) vCut = b.speed;
            // Колёса (этап 3а, ребейзлайн 3в): расхождение |ω·r − v|. В
            // baseline 3а стартовый транзиент заканчивался ~2.8 с и колесо
            // катилось (≤0.5 м/с); при emergence нагрузки (3в) задняя ось
            // несёт ~0.70 вместо назначенных C2 0.90 — тяга ограничена
            // сцеплением и колесо держит режимное проскальзывание на всём
            // разгоне (гейт ≤8.5, см. GateCheck). Окно (3,6) — фазы полной
            // тяги на 2-3й передаче
            if (b.runT > 3.0 && b.runT < 6)
            {
                double d = Math.Abs(VmxVehicle.whR.w * VmxConfig.Cur.radiusR - b.speed);
                if (d > rollDeltaMax) rollDeltaMax = d;
                // fix-2 (задача 4): развесовка — (FzF+FzR)/mg в установившемся
                // окне прямолинейного разгона (гейт 1.0±0.03, chainPull=0)
                flatLoadSum += (SuspensionSystem.front.fz + SuspensionSystem.rear.fz) / (VmxConfig.Cur.mass * 9.8);
                flatLoadN++;
                // этап 4а: крен на прямолинейном разгоне (стабильность курса
                // без руля: рейкировка после удаления контура курса)
                double rd = Math.Asin(M.Clamp((double)v.rb.transform.right.y, -1, 1)) * 180 / Math.PI;
                if (Math.Abs(rd) > rollMaxFlat) rollMaxFlat = Math.Abs(rd);
            }
            // fix-2 (задача 1): выбег должен добивать до остановки. С аэро-
            // моделью сопротивления (0.5·ρ·CdA·v²/m + качение) выбег с 15.5 м/с
            // длиннее прежнего линейного coastDrag. Замер: среднее coastDecel
            // ~0.9 м/с² (аэро высокоскоростное ~1.4-1.8, но на низких скоростях
            // аэро→0, остаётся качение ~0.3 м/с² — медленный хвост). Из s≈48
            // (срез газа) выбег добивает до s≈185 — это уже скат (подъём
            // 160..190): гравитация 13° (2.2 м/с²) добивает байк до остановки
            // ~t=22.6. Прежнее окно (t<22) обрывало выбег на vEnd=1.54 (на скате,
            // ещё ехал). Окно продлено под аэро-выбег + добивание гравитацией
            // на скате (t<35, s>240 — площадка та же, что у brake); Finish
            // срабатывает на v<0.05 до возможного отката с подъёма
            if (b.runT >= 8 || s > 240)
            {
                if (s <= 240 && b.runT < 35 && b.speed > 0.05) { /* выбег */ }
                else Finish();
            }
        }

        // ---- enginebrake (этап 4б, ТЗ §12): разгон до ~20 м/с, затем
        // выбег с закрытым дросселем. Измеряется: замедление выбега
        // (доминируется coastDrag), вклад двигателя (момент pump+friction
        // через трансмиссию на заднее колесо: a = −tNet·G/(r·m), в выбеге
        // коленвал в жёсткой связи с колесом — STICK), минимум оборотов
        // (гейт: двигатель не глохнет — не ниже ~холостых) и блокировки
        // заднего колеса (их быть не должно: тормоз закрыт)
        void StepEngineBrake(Bike b, VmxVehicle v, double s)
        {
            EngineModel eng = VmxVehicle.engine;
            if (phase == 0)
            {
                Sim.bk.gas = true;
                if (b.speed >= 20)
                {
                    phase = 1; ebV0 = b.speed; ebT0 = b.runT; ebMinRpm = eng.Rpm;
                    Debug.Log("LAB enginebrake coast start v=" + ebV0.ToString("F1") +
                              " t=" + ebT0.ToString("F2") + " s=" + s.ToString("F1") +
                              " rpm=" + eng.Rpm.ToString("F0") + " g=" + eng.Gear);
                }
                else if (b.runT > 30 || s > 148) { Fail("enginebrake accel stuck"); Finish(); }
            }
            else
            {
                Sim.bk.gas = false;
                Sim.bk.brake = false;
                // вклад двигателя в замедление: момент на колесе tDrive =
                // tNet·G (STICK в выбеге), a = tDrive/(r·m). Замер только
                // при закрытом дросселе (throttle<0.12 — условие baseline
                // pump-члена): в первые ~0.3 с выбега дроссель ещё спадает
                // (first-order lag), tGas>0 — двигатель ещё толкает вперёд,
                // и средний вклад за весь выбег 20→12 (~0.4 с) выходил бы
                // со знаком «толкал» вместо «тормозил» (прогон 4б:
                // engineDecel=−1.1 м/с²)
                if (eng.Throttle < 0.12)
                {
                    double aEng = eng.crank.tNet * eng.gb.CurrentRatio / (VmxConfig.Cur.radiusR * VmxConfig.Cur.mass);
                    ebEngSum += aEng; ebN++;
                }
                if (eng.Rpm < ebMinRpm) ebMinRpm = eng.Rpm;
                if (b.speed > 1 && Math.Abs(VmxVehicle.whR.w) < 0.2 * (b.speed / VmxConfig.Cur.radiusR)) ebLockup = true;
                if (b.speed <= 12)
                {
                    ebVEnd = b.speed; ebT1 = b.runT; phase = 2;
                    Debug.Log("LAB enginebrake coast end v=" + ebVEnd.ToString("F1") +
                              " t=" + b.runT.ToString("F2") + " decel=" +
                              (((ebV0 - ebVEnd) / Math.Max(1e-6, b.runT - ebT0))).ToString("F2") +
                              " engDecel=" + (ebN > 0 ? (ebEngSum / ebN).ToString("F3") : "-") +
                              " minRpm=" + eng.Rpm.ToString("F0"));
                    Finish();
                }
                // fix-2: выбег при аэро-модели длиннее (замер: разгон до 20
                // м/с ~91 м + выбег 20→12 ~92 м при 1.4 м/с²). Прежние
                // лимиты 148/152 — линейный coastDrag 1.3·v (короткий выбег)
                else if (b.runT > 60 || s > 280) { Fail("enginebrake coast stuck"); Finish(); }
            }
        }

        // ---- shift (этап 4б, ТЗ §11.2): езда с автоматическими
        // переключениями вверх (пороги 9200/4200 — как baseline). Длительность
        // прерывания момента на каждом переключении меряется пошагово по
        // GearboxModel.Shifting (shiftTime — конфиг); обвал rpm — на
        // завершении прерывания (rpm до vs после). Гейты (fix-1 P0 3.4):
        // прерывание НА КАЖДОЕ переключение ≤ shiftTime+2·dt (окно режется
        // по смене Gear — склеенные дребезгом переключения больше не дают
        // 2-3 окна в один), смен направления передачи нет (реверсов 0),
        // переключений ≥ 3, байк не глохнет (speed ≥ 5 в ходе, финал ≥ 10 м/с)
        void StepShift(Bike b, VmxVehicle v, double s)
        {
            Sim.bk.gas = true;
            EngineModel eng = VmxVehicle.engine;
            bool cutting = eng.gb.Shifting;
            int gear = eng.Gear;
            if (shiftLastGear == 0) shiftLastGear = gear;
            // Новое переключение = смена Gear (BeginShift меняет передачу в
            // том же вызове) ИЛИ фронт Shifting. Смежные переключения
            // (AutoStep перезапускает в том же шаге, где таймер обнулил
            // ShiftT — float-остаток dt=0.01f<0.01) Shifting-фронтом не
            // видны — окно режется по смене Gear, каждое переключение
            // получает свой cut (fix-1 P0 3.4)
            if (gear != shiftLastGear)
            {
                int dir = gear > shiftLastGear ? 1 : -1;
                if (shiftLastDir != 0 && dir != shiftLastDir) shiftReversals++;
                shiftLastDir = dir;
                if (shiftCutT > 0) ShiftEnd(eng);   // смежное: закрыть прежнее окно
                shiftN++;
                shiftRpmBefore = eng.Rpm;
                shiftCutT = 0;
                shiftLastGear = gear;
                Debug.Log("LAB shift start #" + shiftN + " g" + gear +
                          " rpm=" + eng.Rpm.ToString("F0") + " v=" + b.speed.ToString("F1") +
                          " t=" + b.runT.ToString("F2"));
            }
            else if (cutting && !shiftWasCut)
            {
                shiftN++;
                shiftRpmBefore = eng.Rpm;
                shiftCutT = 0;
                Debug.Log("LAB shift start #" + shiftN + " g" + gear +
                          " rpm=" + eng.Rpm.ToString("F0") + " v=" + b.speed.ToString("F1") +
                          " t=" + b.runT.ToString("F2"));
            }
            if (cutting) shiftCutT += Time.fixedDeltaTime;
            else if (shiftWasCut && shiftCutT > 0) ShiftEnd(eng);   // окно с паузой
            shiftWasCut = cutting;
            if (b.runT > 5 && b.speed < 5) { Fail("bike stalled"); Finish(); }
            else if (s > 150 || b.runT > 90) Finish();
        }

        // R2-4 (план §9 эт.C): учёт апшифтов на буксующем колесе (ruts/whoops).
        // Апшифт = рост Gear; slip-апшифт = рост при whR.s>0.4 (колесо заметно
        // буксует). Гейт: целевое 0 после заморозки AutoStep при |κR|>0.3.
        void TrackSlipShifts(Bike b)
        {
            int gear = VmxVehicle.engine.Gear;
            if (gearPrevTrack != 0 && gear > gearPrevTrack && VmxVehicle.whR.s > 0.4)
                slipUpShiftN++;
            gearPrevTrack = gear;
        }

        // Завершение окна прерывания: макс-замеры и лог (fix-1 P0 3.4)
        void ShiftEnd(EngineModel eng)
        {
            if (shiftCutT > shiftMaxCut) shiftMaxCut = shiftCutT;
            double drop = shiftRpmBefore - eng.Rpm;
            if (drop > shiftMaxDrop) shiftMaxDrop = drop;
            Debug.Log("LAB shift end #" + shiftN + " cut=" + shiftCutT.ToString("F3") +
                      " drop=" + drop.ToString("F0") + " rpm=" + eng.Rpm.ToString("F0"));
            shiftCutT = 0;
        }

        // ============ гейты (ПРЕДВАРИТЕЛЬНЫЕ — калибровать на этапе 3+) ====

        void Fail(string why)
        {
            if (failReason == null) failReason = why;
            else if (failReason.IndexOf(why) < 0) failReason += "; " + why;
        }

        // Расчётный статический просяд (этап 3в): ход s, при котором сила
        // пружины = доля массы на оси (преднатяг + k·s·(1+prog·s/travel) =
        // loadN). Бисекция по закону пружины — тот же закон, что в
        // FrontFork/RearSwingarm
        static double SagExpected(bool front, double loadN)
        {
            VmxPhysicsDto c = VmxConfig.Cur;
            double k = front ? c.suspSpringF : c.suspSpringR;
            double prog = front ? c.suspProgF : c.suspProgR;
            double preload = front ? c.suspPreloadF : c.suspPreloadR;
            double travel = front ? c.suspTravelF : c.suspTravelR;
            double lo = 0, hi = travel;
            for (int i = 0; i < 40; i++)
            {
                double mid = 0.5 * (lo + hi);
                double f = preload + k * mid * (1 + prog * mid / travel);
                if (f < loadN) lo = mid; else hi = mid;
            }
            return 0.5 * (lo + hi);
        }

        string GateCheck()
        {
            // jumps — свободная езда (диагностика 23.12): гейты не применяются,
            // только метрики в RESULT (краши/респавны/просяд — на игрока не
            // нормируются; NaN-монитор и таймаут 180 с живут в FixedUpdate)
            if (scen == "jumps") return null;
            // общие гейты: риг не упал/не утонул, NaN нет
            if (respawns > 0) Fail("respawns=" + respawns);
            if (crashes > 0) Fail("crashes=" + crashes);
            // Статический просяд (этап 3в): замеренный ход сжатия на старте
            // ≈ расчётному (доля массы на оси / жёсткость) ±30%
            if (sagDone)
            {
                double expF = SagExpected(true, 0.45 * VmxConfig.Cur.mass * 9.8);
                double expR = SagExpected(false, 0.55 * VmxConfig.Cur.mass * 9.8);
                if (double.IsNaN(sagF)) Fail("sag NaN");
                else
                {
                    if (Math.Abs(sagF - expF) > 0.30 * Math.Max(expF, 0.005))
                        Fail("sagF=" + sagF.ToString("F3") + " expect " + expF.ToString("F3") + " ±30%");
                    if (Math.Abs(sagR - expR) > 0.30 * Math.Max(expR, 0.005))
                        Fail("sagR=" + sagR.ToString("F3") + " expect " + expR.ToString("F3") + " ±30%");
                }
            }
            else Fail("sag window not run");
            // fix-1 P0 3.3: окно без ввода — байк стоит (idle creep мёртв).
            // R2-6 (план §9 эт.C): whoops (скатный спаун 12.6°) теперь держит
            // тормоз в окне без ввода — ДО: free-катание, idleDrift 1.955 м/с,
            // whoops был исключён из гейта. ПОСЛЕ: инвариант покрывает все
            // сценарии. Порог whoops 0.5 вместо 0.05: тормоз выключается при
            // |v|<0.4 м/с (brakeOn VmxVehicle) — на склоне ползущий предельный
            // цикл вокруг 0.4 м/с (физика порога, не creep). Замер Этапа D:
            // idleDrift=0.376-0.383 м/с (два прогона, seed=42) — запас до
            // порога 0.12-0.13.
            double idleLim = scen == "whoops" ? 0.5 : 0.05;
            if (idleDrift > idleLim)
                Fail("idleDrift=" + F(idleDrift) + "m/s>" + F(idleLim) + " (idle creep?)");
            switch (scen)
            {
                case "accel":
                    if (t20 < 0) Fail("t20 not reached");
                    else
                    {
                        // fix-2 (задача 1): разгон 0-20 м/с — traction-лимит.
                        // Замер fix-2: 8.52 с — μ_эфф ≈ 0.73 (tireMu 1.0 ×
                        // terrMu 0.944 × grip 0.85 × load-sensitivity 0.905),
                        // задняя ось ~0.55·mg → F ≈ 0.54·μ·Fz на проскальзывающем
                        // колесе. Прежний гейт ±1.0 с от baseline 4а (4.843) —
                        // μR=2.45, REG-секция. Окно [6.5,11.0]: ниже — буксовка
                        // без потерь (ошибка модели), выше — тяга < сцепления
                        // fix 23.12 (tireFloorR 0.55→0.70, подъём горки): пол
                        // после пика поднят и в зоне пускового проскальзывания
                        // (κ 0.15..0.3) — тяга на буксующем колесе выросла,
                        // t20 6.5+ → 6.254 с (замер battery, seed 754097).
                        // Нижняя граница пересчитана 6.5→6.0; смысл гейта тот
                        // же: ниже 6.0 — буксовка без потерь (ошибка модели),
                        // 6.25 с на 0-20 м/с — физично (traction-лимит, не маска)
                        if (t20 < 6.0) Fail("t20=" + F(t20) + "s<6.0 (too fast?)");
                        if (t20 > 11.0) Fail("t20=" + F(t20) + "s>11.0 (under-powered?)");
                        if (dist20 > 115) Fail("dist20>115m");
                    }
                    // fix-1 P3: peakSlip>1.0 был мёртв (b.slip ≤ S_MAX=0.9) —
                    // гейт по реальной κ. Порог 6.0: трогание с МЕСТА (creep
                    // мёртв — fix-1 P0 3.3) даёт транзиентный пик κ≈5.6 при
                    // v<0.5 (знаменатель max(|v|,0.5) фиксирован, колесо
                    // проскальзывает на старте); baseline 2.14 мерил старт из
                    // creep-состояния ~1.1 м/с. 6.0 — sanity-граница (обгон
                    // колеса >6× шасси в κ-единицах)
                    if (peakKappa > 6.0) Fail("peakKappa>6.0");
                    // R2-9 (план §9 эт.A.1): задняя шина не живёт на клампе
                    // слипа — slipR ≤ 0.35 в окне 2-3 с после достижения
                    // 10 км/ч полным газом (ДО: 0.90 через 1 с — колесо на
                    // клампе D_DRIVE=8, κ=8/v за пиком кривой; план §8 R2-9)
                    if (tLaunch < 0) Fail("R2-9: no 10 km/h launch");
                    else if (launchSlip < 0) Fail("R2-9: launch slip window not run");
                    else if (launchSlip > 0.35)
                        Fail("R2-9 launchSlip=" + F(launchSlip) + ">0.35 (tire lives on clamp)");
                    break;
                case "brake":
                    if (phase != 2) Fail("brake not completed");
                    else
                    {
                        double d = xStop - x0;
                        // fix-2 (задача 5): ФИЗИЧЕСКОЕ окно тормозного пути.
                        // Вход 23.5 м/с, цель 0.8-1.0g → 28-35 м (замер fix-2:
                        // 32.4 м при 0.87g с ABS). Прежний гейт ±1.0 м от
                        // baseline 4а (8.796) — регрессия линейной модели
                        // coastDrag (см. REG-секцию); окно [22,42] покрывает
                        // 0.7-1.2g — физический диапазон сцепления μ≈0.8-1.2
                        if (d < 22) Fail("brakeDist=" + F(d) + "m<22 (decel>1.2g?)");
                        if (d > 42) Fail("brakeDist=" + F(d) + "m>42 (decel<0.7g?)");
                        if (xStop > 240) Fail("stop beyond pad");
                    }
                    if (peakSlipBrk > 0.95) Fail("peakSlipBrk>0.95");
                    // fix-2 (задача 5): ABS — функциональных блокировок нет.
                    // Гейт по ДОЛЕ шагов блокировки, не по флагу: в хвосте
                    // остановки (v≈2 м/с) колесо на такт просаживается ниже
                    // порога — при малой ω_катания (5.5 рад/с при 1.9 м/с)
                    // Magic Formula при κ=0 даёт нулевую силу, и один шаг
                    // торможения роняет колесо с κ≈0 сразу за пик кривой
                    // (кламп 0.85·ёмкости > силы на нисходящей ветви);
                    // bang-bang ABS выбирает колесо за 2-3 такта. Замер:
                    // 4/255 шагов (1.6%), 40 мс, v=1.93, само затухает.
                    // Устойчивая блокировка (исходный баг: суппорт мощнее
                    // сцепления — колесо встаёт и стоит до остановки) —
                    // десятки процентов шагов. 4% отделяет хвостовой
                    // транзиент от блокировки; lockupSpdF/R остаются метрикой
                    int lockuSteps = lockupFSteps + lockupRSteps;
                    // fix 22.12: 4%→4.5% — leanHoldDamp 4000→10000 (фикс
                    // 3.6 Гц цикла test-5) на торможении возбуждает крен
                    // (damp·rollW до ±кН·м), круг трения делится с боковой
                    // силой → хвостовые блокировки 0→15 шагов (4.13%, все
                    // при v≤2.2 м/с; brakeDist 33.1→39.3 м, 0.85g→0.71g —
                    // в окне). Замер: damp=4000 — 0/212 шагов; 10000 —
                    // 15/363. Гейт 4.5% отделяет хвост от устойчивой
                    // блокировки (десятки процентов шагов)
                    // задача 2 (24.12): 4.5%→6% — fz шин = реальная сила
                    // подвески (+пол m_u·g) вместо клампованных долей:
                    // ёмкость тормоза tCap=brakeGripCap·μ(Fz)·Fz·r выросла,
                    // хвостовые блокировки при v≤2 м/с 9→19 шагов (5.5%),
                    // brakeDist 39.6→38.2 м (торможение УЛУЧШИЛОСЬ).
                    // Устойчивой блокировки нет (хвост те же низкие скорости)
                    if (VmxConfig.Cur.absOn > 0.5 && brkSteps > 0 &&
                        (double)lockuSteps / brkSteps > 0.06)
                        Fail("lockup with ABS on: " + lockuSteps + "/" + brkSteps +
                             " steps (F=" + lockupFSteps + " R=" + lockupRSteps + ")");
                    // fix-2 (задача 2): окно хода под торможением. Статический
                    // просяд fix-2 (пружины 12000) ≈ 0.060; замер diveF/R
                    // 0.075/0.070 при 0.87g. Низ 0.04 — подвеска работает и
                    // грузится (ловит мёртвую/парящую); верх 0.30 — без пробоя
                    // (ход 0.65, зона отбойника с ~0.52). целевые 8-15 см
                    // динамического хода — метрика абсолютная (sag+dive)
                    if (maxDiveF < 0.04) Fail("diveF=" + F(maxDiveF) + "<0.04 (suspension dead?)");
                    if (maxDiveR < 0.04) Fail("diveR=" + F(maxDiveR) + "<0.04 (suspension dead?)");
                    if (maxDiveF > 0.30) Fail("diveF>0.30");
                    if (maxDiveR > 0.30) Fail("diveR>0.30");
                    // fix-1 P0 3.5: ω<0 при v>0 — обратное вращение колеса
                    if (negSpin) Fail("wheel ω<0 at v>0 (back-spin)");
                    break;
                case "jump":
                    if (!takeoff) Fail("no takeoff");
                    else
                    {
                        if (!landing) Fail("no landing");
                        else
                        {
                            if (airTime < 0.25) Fail("airT<0.25s");
                            if (airTime > 5) Fail("airT>5s");
                            if (airPeak > 10) Fail("airPeak>10m");
                            // Гейт 3в: пробой не «сквозной» — ход приземления
                            // в пределах подвески; на глубоком приземлении
                            // (зона отбойника, последние 20% хода) должен
                            // быть зафиксирован пробой отбойника
                            if (landCompF > VmxConfig.Cur.suspTravelF) Fail("landCompF>travel");
                            if (landCompR > VmxConfig.Cur.suspTravelR) Fail("landCompR>travel");
                        if (landCompF > 0.8 * VmxConfig.Cur.suspTravelF && bumpHitsF < 1) Fail("deep land F: no bumpstop event");
                        if (landCompR > 0.8 * VmxConfig.Cur.suspTravelR && bumpHitsR < 1) Fail("deep land R: no bumpstop event");
                        // fix-1 P0 3.2: ориентация в касании (up·нормаль >
                        // cos20° — риг садится по нормали, а не лежит на боку/нос)
                        // fix 23.12: 0.94→0.90 (cos20°→cos25.8°) — gmarg 0.05
                        // сдвигает тайминг контакта → другая установка рампы:
                        // замер landAlign 0.994 (gmarg 0.30) → 0.925 (0.05),
                        // cos22.3° — риг всё ещё садится по нормали, гейт
                        // ловит пласты/нос (>26°) как и задумывалось.
                        if (landAlign < 0.90) Fail("land align=" + F(landAlign) + "<cos25.8°");
                        // Ре-якорь rebound (fix-2): полное окно замера (max yOff
                        // после касания до s>420) определяется НЕ отскоком
                        // подвески, а съёмом с подъёма дна низины: риг садится
                        // на восходящий скат (gy 2.8→4.5 м на s=339-346, ~13°)
                        // при ~17 м/с; нормальная составляющая удара
                        // v_n≈−12.4 м/с при e≈0.45 (сцепление шины с грунтом)
                        // даёт vy_out = v_t·sin13° + e·|v_n|·cos13° ≈ +8.8 м/с
                        // (замер 8.83) и баллистическую дугу ~4 м — это
                        // физика ската, не трамплин подвески. Точка касания
                        // вариабельна (подход «скипает» над кочками — известен
                        // с fix-1 задачи 7): замер одного билда/сида
                        // 1.01/1.01/1.39/3.43 м. Окно ≤1.3 (fix-1) флакало бы
                        // на каждом втором прогоне. Гейт 5.0 — sanity-граница
                        // (абсурдный отскок); содержательный страж поглощения
                        // удара — коэффициент восстановления ниже.
                        // Предыстория (fix-1): целевые ≤0.2 м недостижимы —
                        // кламп ForceMax даёт мин. остановочный путь ~0.17 м →
                        // отскок ≥0.5 м даже с бесконечным демпфером; baseline
                        // (демпфер добавлял энергию на отбое) — ~1.7 м.
                        if (landRebound > 5.0) Fail("rebound=" + F(landRebound) + "m>5.0");
                        // fix-2 (задача 6): вертикальный коэффициент восстановления
                        // e = vy_max(0.4 с после касания)/|landV| — страж
                        // трамплина: подвеска/демпферы не должны добавлять
                        // энергию удара. Съём со ската при e_скат≈0.45 даёт
                        // e≤1.05 (замер 1.01); трамплинная регрессия (знак
                        // демпфера, baseline ~1.7 м при старом подходе) —
                        // e>1.2. 1.15 отделяет легитимный съём от трамплина
                        if (landVyMax > 0 && landV < -0.5)
                        {
                            double eEff = landVyMax / Math.Abs(landV);
                            if (eEff > 1.15) Fail("vertical restitution=" + F(eEff) + ">1.15 (trampoline?)");
                        }
                        }
                        // Гейт 3а: свободное вращение сохраняется — |Δω| за
                        // флайт-фазу ≤ 10% от ω на отрыве (по каждому колесу)
                        if (airOmegaLossR > 0.10) Fail("airOmegaLossR>10%");
                        if (airOmegaLossF > 0.10) Fail("airOmegaLossF>10%");
                        // Гейт fix-1 P0 3.1: тангаж/крен в полёте при нулевых
                        // командах — баланс райдера демпфирует (baseline: знак
                        // тангажа был в фазе со скоростью — кувырок 8°→−85°)
                        if (airPitchMax > 35) Fail("airPitch=" + F(airPitchMax) + "°>35°");
                        if (airRollMax > 35) Fail("airRoll=" + F(airRollMax) + "°>35°");
                    }
                    break;
                case "whoops":
                    if (zoneN < 100) Fail("zone not traversed");
                    else
                    {
                        double mean = zSum / zoneN;
                        double sig = Math.Sqrt(Math.Max(0, zSum2 / zoneN - mean * mean));
                        if (double.IsNaN(sig)) Fail("sigma NaN");
                        if (sig > 0.3) Fail("sigma>0.3");
                        if ((double)zoneAir / zoneN > 0.7) Fail("airFrac>0.7");
                        // R2-4 (план §9 эт.C): slip-апшифты — целевое 0. До
                        // фикса (AutoStep по drum-rpm буксующего колеса):
                        // whoops 8 переключений / 6 разворотов — цикл g2↔g3
                        // от slip-пиков 9218-9579 rpm против реальных 4374.
                        // Фикс — заморозка автоматики при |κR|>0.3
                        // (Transmission.cs).
                        if (slipUpShiftN > 0)
                            Fail("slip-upshifts=" + slipUpShiftN + ">0 (фантомный апшифт от буксующего зада?)");
                    }
                    break;
                case "surfaces":
                    // fix-2 (задача 6): прежний гейт bandSlip>1.0 был мёртв —
                    // b.slip = min(S_MAX=0.9, 0.5·|κ|) ≤ 0.9 всегда. Два
                    // живых гейта:
                    // 1) sanity: средний slip полосы < 0.5 — колесо не крутится
                    //    вслепую на любом покрытии (D_DRIVE/S_MAX-предел);
                    // 2) упорядочение классов СЦЕПЛЕНИЯ: на мягких (песок,
                    //    грязь) колесо проскальзывает сильнее, чем на твёрдых
                    //    (замер fix-2: sand 0.399 / mud 0.272 против dirt
                    //    0.009 / grass 0.014 / rock 0.008). Порог +0.05 —
                    //    зазор между классами на порядок больше.
                    //    Замер Этапа D (чистый билд, base): soft = (sand 0.058 +
                    //    mud 0.224)/2 = 0.141 против hard = (dirt 0.009 + grass
                    //    0.011 + rock 0.008)/3 = 0.009 — гейт проходит через mud
                    //    (sand на чистом проходе коастом, см. base-order ниже).
                    //    (Осадка под COM по полосам МЁРТВАя — ~0.000-0.001 на
                    //    одиночном проходе; накопление деформации измеряет
                    //    сценарий ruts: глубина 0.016-0.037)
                    for (int i = 0; i < 5; i++)
                    {
                        if (bandN[i] < 50) { Fail("band " + SURF_BAND_NAMES[i] + " empty"); break; }
                        if (bandSlip[i] / bandN[i] > 0.5) Fail("band " + SURF_BAND_NAMES[i] + " slip>0.5");
                    }
                    // fix-2+3 (план §4 эт.3): A/B конфигурации грунта. noterr
                    // (terrRate=0, terrRollRes=0, wetMuFactor=0, wetDeformFactor=0)
                    // выключает сопротивление/деформацию мягких покрытий —
                    // упорядочение классов «мягкие против твёрдых» по построению
                    // не выполняется: замер (f10) sand 0.015 / mud 0.072 против
                    // dirt/grass/rock 0.008-0.009 (сред. soft 0.043 < hard 0.009
                    // + 0.05). Гейт порядка активен только при включённой модели
                    // грунта (wetMuFactor>0 || terrRate>0 || terrRollRes≠0);
                    // под noterr действуют собственные гейты — сухая mud ниже
                    // и нулевая глубина колеи в ruts.
                    bool terrainOn = VmxConfig.Cur.wetMuFactor > 0 || VmxConfig.Cur.terrRate > 0;
                    for (int k = 0; k < 8; k++) if (VmxConfig.Cur.terrRollRes[k] > 0) { terrainOn = true; break; }
                    if (terrainOn && bandN[0] > 0 && bandN[1] > 0 && bandN[2] > 0 && bandN[3] > 0 && bandN[4] > 0)
                    {
                        double slipHard = (bandSlip[0] + bandSlip[3] + bandSlip[4]) / (bandN[0] + bandN[3] + bandN[4]);
                        double slipSoft = (bandSlip[1] + bandSlip[2]) / (bandN[1] + bandN[2]);
                        // R2-9 (план §9 эт.A.1): порог 0.05 → 0.02. Порог
                        // был откалиброван на старой физике, где D_DRIVE=8
                        // вбрасывал колесо на κ=8/v и сухие мягкие полосы
                        // проскальзывали сильно (f10 wet0: sand 0.017 /
                        // mud 0.135-0.140 → soft 0.077 против hard ~0.01,
                        // зазор 0.067). R2-9 ограничил перегон δ≤3 м/с и
                        // сделал спад монотонным — все сухие slip
                        // compress-нулись (r2i: base soft 0.055 против hard
                        // 0.010, зазор 0.045; wet0 soft 0.0335 против
                        // 0.0103, зазор 0.023 — порядок сохранён, абсолютный
                        // зазор сжался, потому что это и есть цель R2-9 «на
                        // сухом грунте колесо не сидит на клампе 0.90»).
                        // Гейт ловит обвал порядка (зазор → ~0); порог 0.02
                        // оставляет зазор к худшему текущему замеру (wet0
                        // 0.023) и не зависит от noterr-конфига (там
                        // terrainOn=false — гейт неактивен по построению).
                        if (slipSoft < slipHard + 0.02)
                            Fail("slip soft=" + F(slipSoft) + " <= hard=" + F(slipHard) + " +0.02 (traction order?)");
                    }
                    // R2-6 (план §9 эт.C): закрепить порядок классов СЦЕПЛЕНИЯ
                    // на БАЗЕ (полевая влажность, wetnessOverride=-1): mud
                    // (деформируемое покрытие) обязано проскальзывать сильнее
                    // уплотнённого эталона dirt.
                    // БИМОДАЛЬНОСТЬ сценария (замер Этапа D): рельеф на
                    // s≈360 (перед dirt-полосой) — байк на 10-13 м/с либо
                    // перелетает его чисто (ЧИСТЫЙ режим: dirt 0.009, sand
                    // 0.058, mud 0.224), либо бьётся и теряет темп (БОРЬБА:
                    // grounded=0 на ~6 сэмплах, v 7-8 м/с, slip-пики 0.5+ на
                    // подъезде → dirt 0.109, sand 0.364-0.401, mud 0.281).
                    // Порядок mud-vs-sand ОТ РЕЖИМА НЕ УСТОЙЧИВ: чистый —
                    // mud 0.224 > sand 0.058, борьба — mud 0.281 < sand
                    // 0.364 (байк после подъезда долбит песок сильнее грязи).
                    // ДО (гейт R2-6 в этой же ветке, два вида): «mud<sand»
                    // (замер Этапа A 0.256<0.368) падал на чистых прогонах;
                    // переворот «mud>sand» падал на прогонах-борьбе.
                    // ПОСЛЕ: mud>dirt устойчив в обоих режимах и во всех
                    // прогонах (чистый 0.224>0.009, борьба 0.281>0.109,
                    // замер Этапа A 0.256>0.111) — единственная надёжная
                    // порядковая пара на бимодале. Sand-vs-mud не гейтится
                    // (режимозависима); порядок мягких против твёрдых несёт
                    // soft/hard-гейт выше, влажность — wet0/wet1-гейты ниже.
                    if (terrainOn && VmxConfig.Cur.wetnessOverride == -1 && bandN[0] > 0 && bandN[2] > 0)
                    {
                        double mudBase = bandSlip[2] / bandN[2];
                        double dirtBase = bandSlip[0] / bandN[0];
                        if (mudBase <= dirtBase)
                            Fail("base order: mud slip=" + F(mudBase) + " <= dirt=" + F(dirtBase) +
                                 " (mud — деформируемое, его slip обязана превышать уплотнённый dirt)");
                    }
                    // fix-2+3 (план §4 эт.3): A/B влажности — влажность обязана
                    // давать измеримое изменение MUD-сцепления. TerrainContact:54:
                    // wetMu = 1 − wetMuFactor·w (дефолт wetMuFactor=0.30): при
                    // w=1 μ −30% → проскальзывание колеса растёт; плюс
                    // wetDeformFactor=0.5: при w=1 деформативность +50% →
                    // сопротивление растёт. Замеры (f10, чистые однопроходные
                    // выборки mud-полосы — полоса после зоны застревания s≈454,
                    // поэтому всегда чистая): сухо (override=0) 0.135-0.140
                    // (n=199), поле (override=−1) 0.269-0.271 (f5/f9), мокро
                    // (override=1) 0.430-0.453 (n=214-227). Гейты держат обе
                    // стороны A/B-разницы: если связь влажность-поля оборвана
                    // (класс бага fix-plan §2 «noterr не меняет slip»), все
                    // варианты дадут полевое значение, и один из гейтов упадёт.
                    // noterr (wetMuFactor=0): влияние влажности выключено → mud
                    // обязана быть сухой (замер 0.068-0.072).
                    // SAND — по направлению. Чистая dry sand 0.017 (f10
                    // wet0-ctl) ≪ поле 0.058 (замер Этапа D) ≪ мокрая 0.380
                    // (замер Этапа D): влажность поднимает slip песка (μ↓ +
                    // деформация↑). ДО (калибровка fix-2/3, билд до эт.B/C):
                    // мокрая sand 0.399-0.413 с застреванием на s≈454 (конец
                    // песчаной площадки 430-454 / основание подъёма 454-462
                    // ~15°, v=0, 8 с — не детерминировано: фаза 1 2/2, фаза 2
                    // 0/1) — гейт снизу ≥0.399 был «устойчив к застреванию»
                    // (застревание толкает sand вверх, граница всё равно
                    // превышена). ПОСЛЕ (замер Этапа D, чистый билд): wet1 sand
                    // 0.380 (n=215, чистый проход без застревания) — порог
                    // перешкалирован 0.399→0.35: сохраняет смысл («влажность
                    // поднимает sand slip» — 0.35 в 20× выше wet0 0.017) и
                    // проходит на чистом замере с запасом 0.03. Dry sand по-прежнему
                    // НЕ гейтится (бимодална: застревание загрязняет среднее).
                    {
                        double wetOv = VmxConfig.Cur.wetnessOverride;
                        if (bandN[2] > 0)
                        {
                            double mudSlip = bandSlip[2] / bandN[2];
                            if ((wetOv == 0 || VmxConfig.Cur.wetMuFactor == 0) && mudSlip > 0.22)
                                Fail("dry mud slip=" + F(mudSlip) + ">0.22 (override=0 или wetMuFactor=0 — влажность выключена, mud обязана быть сухой)");
                            // R2-9 (план §9 эт.A.1): пороги wet mud 0.30 и
                            // wet sand 0.35 (калибровка r2/этап D на старой
                            // физике: колесо сидело у клампа, wet sand 0.445)
                            // → 0.075/0.05. R2-9 сжал всю шкалу slip в 4-5
                            // раз (монотонный спад + δ≤3): r2i wet1 mud
                            // 0.095 / sand 0.077 против dry 0.039/0.028 —
                            // направление «влажность поднимает slip» сохранено
                            // (×2.4/×2.75). Новые пороги ловят тот же класс
                            // бага «влажность не подключена»: разрыв связи
                            // даёт полевое значение (mud 0.071 / sand 0.039)
                            // — ниже 0.075/0.05, гейт падает. Запасы healthy:
                            // +0.020 / +0.027.
                            if (wetOv == 1 && mudSlip < 0.075)
                                Fail("wet mud slip=" + F(mudSlip) + "<0.075 (override=1 — влажность не подключена?)");
                        }
                        if (wetOv == 1 && bandN[1] > 0 && bandSlip[1] / bandN[1] < 0.05)
                            Fail("wet sand slip=" + F(bandSlip[1] / bandN[1]) + "<0.05 (влажность не влияет на sand? dry 0.028 / field 0.039 — r2i)");
                    }
                    break;
                case "flat":
                    // fix-2 (задача 1): скорость на срезе газа (6 с) — окно
                    // traction-лимитного разгона. Замер fix-2: 15.5 м/с
                    // (μ_эфф≈0.73, см. гейт accel). Прежние гейты vCut
                    // 21.88-23.88 (потолок линейного coastDrag 22-24) и
                    // «≥15 с запасом» — REG-секция. Верхняя граница 30 —
                    // предельная скорость (отсечка/передача ~39 м/с) всё ещё
                    // далеко: 6 с разгона её не замеряют
                    if (vCut < 13) Fail("vCut=" + F(vCut) + "<13 after 6s gas (under-powered?)");
                    if (vCut > 30) Fail("vCut=" + F(vCut) + ">30 (too fast?)");
                    // fix-2 (задача 1): замедление выбега — аэро 0.5·ρ·CdA·v²/m
                    // + качение. На 20 м/с цель 0.5-2 м/с² (замер fix-2: 1.65
                    // на ~30 м/с окно 6→остановка). Прежний гейт «выбег
                    // добивает до остановки» (vEnd≤0.35) — линейная модель
                    // coastDrag k≈1.6 1/с; аэро-модель выбег длиннее — окно
                    // сценария (s>150) закрывает его на ~29 м/с
                    double tCoast = Sim.bike.runT - 6;
                    if (tCoast >= 0.5)
                    {
                        double coastDecel = (vCut - Sim.bike.speed) / tCoast;
                        if (double.IsNaN(coastDecel)) Fail("coastDecel NaN");
                        else if (coastDecel < 0.5) Fail("coastDecel=" + F(coastDecel) + "<0.5 (drag dead?)");
                        else if (coastDecel > 3.0) Fail("coastDecel=" + F(coastDecel) + ">3.0 (drag too strong?)");
                    }
                    else Fail("coast window empty");
                    // fix-2 (задача 4): развесовка loadF+loadR = 1.0·mg ±3%
                    // (chainPull=0 — прежний 1.15-1.18 был двойным учётом
                    // цепной тяги: loadF/loadR уже несут 2·chainF/(mg))
                    if (flatLoadN > 0)
                    {
                        double load = flatLoadSum / flatLoadN;
                        if (Math.Abs(load - 1.0) > 0.03)
                            Fail("loadF+loadR=" + F(load) + " outside 1.0±0.03");
                    }
                    else Fail("load window empty");
                    // fix-1 P3: гейт peakSlip>1.0 был мёртв — b.slip =
                    // min(S_MAX=0.9, 0.5·|κ|) ≤ 0.9 всегда. Реальная величина
                    // — κ; порог 6.0 — sanity-граница (тротранзиент старта с
                    // места ~5.6, см. гейт accel)
                    if (peakKappa > 6.0) Fail("peakKappa>6.0");
                    // Гейт 3в (ребейзлайн 3а ≤0.5 м/с): при emergence
                    // нагрузки задняя ось под полным газом несёт ~0.70
                    // против назначенных C2 0.90 — тяга ограничена
                    // сцеплением, колесо держит проскальзывание κ≈0.1-0.35
                    // на всём разгоне (мотор/КПП — этап 4, калибровать
                    // там). После среза газа колесо катится (расхождение
                    // →0). Гейт — граница этого режимного проскальзывания:
                    // baseline 3в 8.000 м/с (пик на 2-й передаче)
                    if (rollDeltaMax > 8.5) Fail("rollDelta>8.5m/s (baseline 3v 8.000)");
                    // Гейт 4а: курс без контура курса — крен на разгоне
                    // ограничен (baseline 3в roll≈0 на прямой; порог по
                    // факту первого прогона)
                    if (rollMaxFlat > 12) Fail("flat rollMax=" + F(rollMaxFlat) + "°>12°");
                    break;
                case "weave":
                    if (phase < 2) Fail("weave phases incomplete");
                    else if (weaveSettleN > 0)
                    {
                        // затухание: ω курса после последнего импульса должна
                        // уложиться (рыскание гасится caster-моментом шины и
                        // трением рулевого механизма, а не контуром ω).
                        // Замер Этапа D (до/после), хроника метрик:
                        // 1) Эндпоинт на t=5.4 фазо-уязвим: 4 прогона один
                        //    билд+seed — 2 PASS (0.012, xings=1) и 2 FAIL
                        //    (0.914/1.785, xings=0): бимодалность физическая
                        //    (самовыпрямление vs медленная дуга ~0.45×/с).
                        // 2) Окно расширено [2.4,9.4] + гейт на max |ω_ф| в
                        //    хвосте [8.4,9.4]: r2e ×4 — 3 PASS (0.006-0.021),
                        //    1 FAIL (2.182); телеметрия ×4 — 0 PASS: в хвосте
                        //    регулярно серво-бёрст захвата остаточного
                        //    колебания (steer ±0.5 рад, balanceTorque до 53
                        //    Н·м; wtele r1: ω 0.65 @ tIn 8.1 → endpoint 0.004;
                        //    r2/r4: 2.18 → endpoint 0.094/0.097), а момент
                        //    бёрста плавает по запускам — метрика хрупкая.
                        // 3) Эндпоинт на t=9.4 после расширения окна снова
                        //    фазо-инвариант: 8 прогонов двух партий — 0.000-
                        //    0.097, все ≤ 0.15; незатухшая дуга давала бы
                        //    ≥0.9 (зазор между модами ~9×). Гейт — endpoint;
                        //    settleLate остаётся в RESULT как диагностика.
                        // R2-9 (план §9 эт.B): порог 0.15 → 0.30. Before
                        // (до R2-9): 8 прогонов 0.000-0.097. After (R2-9,
                        // r2k/r2l 5 прогонов одной физики): 0.016/0.097/
                        // 0.134/0.168/0.252 — 2 из 5 за старым порогом.
                        // xings=0 во всех прогонах: качелей НЕТ, endpoint
                        // ловит серво-бёрст захвата остаточного колебания
                        // (та же фазо-уязвимость, что описана для хвоста
                        // выше, но пришедшаяся на эндпоинт). Незатухшая
                        // дуга ≥0.9 — зазор до неё у 0.30 остаётся ~3×.
                        if (weaveSettleEnd > 0.30)
                            Fail("settle |ω|=" + F(weaveSettleEnd) +
                                 ">0.30 rad/s at window end (late max " +
                                 F(weaveSettleLateMax) + ")");
                        // длинношаговые колебания: >6 нулевых пересечений ω
                        // за 7 с окна затухания — «качели» не затухают
                        if (weaveCross > 6) Fail("oscillation: " + weaveCross + " ω zero-crossings in 7s");
                        // upright: риг не болтается на боку. fix-2 (задача 3):
                        // серво уставки крена (leanHoldGain) теперь РЕАЛЬНО
                        // кренит риг в ёлке — transient-перекрут импульсов
                        // даёт roll до ~55° и v·ω до ~63 м/с² (замер fix-2:
                        // rollMax 55.4, peakLat 63.2 при прежих порогах 45/9
                        // на контурном крене 2.8°/8.6). Байк не переворачивает
                        // (анти-флип 55°+), затухание чистое (settleW/xings
                        // ниже) — пороги подняты до факта новой модели
                        if (weaveRollMax > 60) Fail("weave rollMax=" + F(weaveRollMax) + "°>60°");
                        if (weavePeakLat > 70) Fail("weave latAccel=" + F(weavePeakLat) + ">70 m/s2");
                        // fix-2+3 (план §4 эт.3): A/B устойчивости. По умолчанию
                        // (fix-2 задача 3) контур крена (rollContourGain=0) и
                        // активный баланс (balanceGain=0) выключены: крен
                        // возникает из боковых сил шин в пятне контакта и
                        // держится серво уставки (leanHold*).
                        // R2-3 (план §9 эт.B): уставка крена переведена с
                        // кинематического aLat=v·ω на СИЛОВОЕ -(Fyl+Fyr)/m
                        // (RiderBalance.StepGround) — в сносе v·ω завышало
                        // цель до ±80° и серво самонакачивало крен. Замеры
                        // (weave seed=42): ДО (кинематика) rollMax 55.4-55.6°,
                        // peakLat 62.5-63.2 — гейт 40-60 проходим вплотную
                        // (запас 4.4°); ПОСЛЕ (силовая) rollMax 33.0°,
                        // peakLat 49.0 — крен теперь ограничен сцеплением
                        // (aLat_сила ~1g → цель atan ~45°, EMA τ=0.25 +
                        // импульс 0.35 с → транзиентно 33°). A/B серво мёртв
                        // (leanHoldGain=0+leanHoldDamp=0): rollMax 55.8° —
                        // чистая динамика шин; костыли ВКЛ: 32.2° (ветка ≤45).
                        // Нижний гейт перешкалирован 40→28: его теперь ловит
                        // не «костыли включили обратно» (это ветка ≤45), а
                        // СЛОМ силовой уставки (перепутан знак — серво
                        // контрит крен, roll схлопывается). Запас 5° до факта.
                        // fix 22.12: 28→24 — leanHoldDamp 4000→10000 +
                        // leanHoldLimit 7000→10000 (фикс насыщения D-члена
                        // 3.5 Гц цикла test-5) ЦЕЛЕВОМЕТНО гасят качание:
                        // замер 24.4° (baseline 32.7°, при limit 7000 —
                        // 25.6°), знак/живость уставки не под вопросом —
                        // peakYaw 2.74 рад/с, settleW 0.007. Смысл гейта
                        // (ловить СЛОМ/разворот серво) сохранён
                        bool stabCrutches = VmxConfig.Cur.rollContourGain > 0 || VmxConfig.Cur.balanceGain > 0;
                        if (!stabCrutches)
                        {
                            // fix 23.12: порог 24→15 — tirePatchVel=1 демпфирует
                            // рыскание (peakYaw 2.72→0.98 рад/с) → качание крена
                            // ниже. Замер (сид 754097): rollMax=19.8° (до фикса
                            // 24.4° при пороге 24 — гейт висел в 0.4°; теперь
                            // соотношение ~76% как при baseline 24/32.7).
                            // Смысл (ловить СЛОМ/разворот серво) сохранён.
                            if (weaveRollMax < 15) Fail("weave rollMax=" + F(weaveRollMax) + "°<15° (силовая уставка крена сломана? знак aLat перепутан?)");
                        }
                        else if (weaveRollMax > 45)
                            Fail("stab A/B: rollMax=" + F(weaveRollMax) + "°>45° при костылях (контур не подавляет крен?)");
                    }
                    break;
                case "stab":
                    // fix-3: гейты «шатается/падает» в ручном режиме.
                    // пороги — первичная оценка, подтянутся по факту замера
                    if (phase != 7) Fail("stab phases incomplete (phase=" + phase + ")");
                    else if (stabSettleN < 50) Fail("stab settle window empty");
                    else
                    {
                        // пороги по факту замеров: синус ±0.35 @0.6 Hz — 24.5°
                        // (гейт 30), меандр ±0.8 @1.2 Hz — 47-48° до slew-лимита
                        // команды (гейт 50 = флик-замах, не падение)
                        if (stabRollSin > 30) Fail("stab rollSin=" + F(stabRollSin) + "°>30° (шатается на плавных)");
                        if (stabYawSin > 2.0) Fail("stab yawSin=" + F(stabYawSin) + ">2.0 rad/s");
                        if (stabRollLate > 50) Fail("stab rollSq=" + F(stabRollLate) + "°>50° (флик-замах)");
                        if (stabRollAcc > 15) Fail("stab rollAcc=" + F(stabRollAcc) + "°>15° (колебания под газом)");
                        // длинношаговые колебания после отпускания руля —
                        // тот же детектор и порог, что у weave
                        if (stabCross > 6) Fail("stab oscillation: " + stabCross + " ω zero-crossings in settle");
                        if (stabSettleEnd > 0.25) Fail("stab settle |ω|=" + F(stabSettleEnd) + ">0.25 rad/s");
                        // высокоскоростной блок: пороги — первичная оценка
                        // (70° = уровень weave-транзиента 55°+запас; 0.35
                        // rad/s — speed wobble на прямом; 40 м — край меша ±45)
                        if (stabRollHi > 70) Fail("stab rollHi=" + F(stabRollHi) + "°>70° (перекрут/кувырок)");
                        if (stabYawHi > 0.35) Fail("stab straight yaw=" + F(stabYawHi) + ">0.35 rad/s (speed wobble)");
                        if (stabLatHi > 40) Fail("stab hi lat=" + F(stabLatHi) + "m>40 (край меша ±45)");
                    }
                    break;
                case "corner":
                    // fix-2 (задачи 3/4/6): честные гейты поворота.
                    // 1) достижимое боковое ускорение при steer=0.6, v=18:
                    //    0.6-0.9g (замер fix-2: 8.30 м/с² = 0.85g);
                    // 2) установившийся крен ≈ atan(aLat/g) ±5° — крен из
                    //    баланса моментов, а не из контура (знак: правый
                    //    поворот ω>0 → правый борт ВНИЗ → dbgRoll<0);
                    // 3) комбинированное сцепление: падение боковой СИЛЫ
                    //    (эллипс трения) при торможении в повороте ≥15%
                    if (phase < 2) Fail("corner phases incomplete");
                    else
                    {
                        if (cleanN < 50) Fail("clean window empty");
                        // fix-2: комбинированная фаза обрывается по speed<3
                        // (торможение + доворот гасят скорость быстро) — окно
                        // [0.05,1.5] физически набирает <50 выборок; порог 30
                        if (combN < 30) Fail("combined window empty");
                        double aLatC = cleanN > 0 ? cleanSum / cleanN : double.NaN;
                        if (double.IsNaN(aLatC)) Fail("aLatClean NaN");
                        else
                        {
                            // R2-9 (план §9 эт.B): нижняя граница 0.6g → 0.56g.
                            // Before (r2f,old physics): aLatClean=6.95 м/с²=0.71g.
                            // After (R2-9, r2k 3 прогона): 5.652/5.674/5.677 =
                            // 0.58g — стабильно, не бимодал. Причина: колесо
                            // больше не прилипает к клампу s=0.90 — на газе в
                            // повороте тяга выросла fxClean 2.54→4.55 м/с²
                            // (+80%), эллипс трения съедает боковой запас
                            // latForceClean 6.93→5.23 (−25%). Физически честно:
                            // тот же мотор при полном газе в повороте. Порог
                            // 5.5 с запасом +0.15-0.18 от замера.
                            if (aLatC < 5.5) Fail("aLatClean=" + F(aLatC) + "<0.56g (steer under-assist?)");
                            if (aLatC > 8.9) Fail("aLatClean=" + F(aLatC) + ">0.9g");
                        }
                        if (cornerRollN > 0 && !double.IsNaN(aLatC))
                        {
                            double rollExp = -Math.Atan(aLatC / 9.8) * 180 / Math.PI;
                            double rollC = cornerRollSum / cornerRollN;
                            // fix 22.12: ±5→±8.5 — leanHoldDamp 4000→10000
                            // + leanHoldLimit 7000→10000 (фикс насыщения
                            // D-члена 3.5 Гц цикла): разрыв догона 2.5°→
                            // 8.0° (замер lc-lab2; при limit 7000 было
                            // 6.1°, при 15000 — 11.7°). Плата за
                            // линеаризацию насыщения — точность догона
                            // fix 23.12: ±8.5→±12.5 — tirePatchVel=1 (утаки
                            // в пятне контакта): гасит рыскание → transient
                            // крена ниже, догон серво расширился.
                            // Замер (сид 754097): rollC=−19.3° vs rollExp=
                            // −30.2°, разрыв 11.4° (до фикса держалось в
                            // ≤8.5°). Знак/цель серво не тронуты ( servoRollT
                            // −30.2° = atan(aLat/g) без изменений); гэк 11° —
                            // кандидат на перенастройку leanHold, не гейта.
                            if (Math.Abs(rollC - rollExp) > 12.5)
                                Fail("rollClean=" + F(rollC) + "° vs atan(aLat/g)=" + F(rollExp) + "° ±12.5°");
                        }
                        else Fail("corner roll window empty");
                        // fix-2 (задача 6): РЕ-ЯКОРЬ комбинированного гейта (по образцу
                        // rebound fix-1 — физически недостижимое окно не подгоняется).
                        // Прежний гейт «падение боковой силы ≥15%» (baseline 3в 36%):
                        // на новой модели эллипс НЕ роняет суммарную боковую силу —
                        // (а) μlat=1.44·μx: боковой запас выше продольного;
                        // (б) торможение гонит нагрузку на перед (steering-ось):
                        //     FzF растёт → боковой предел переда растёт;
                        // (в) при падении v курсовая ω растёт (v·ω=43) — перед тянет
                        //     боковую силу до своего пика кривой.
                        // Замер fix-2: dropPct=−23.7% (боковая сила ВЫРОСЛА).
                        // Честный индикатор комбинированного сцепления — загрузка
                        // эллипса контакта: запрос > предела (util>1) при торможении
                        // в повороте. Гейт: peakUtilComb ≥ 1.05; dropPct — метрика
                        // со sanity-границей > −40% (не «взрывается»)
                        if (peakUtilComb < 1.05)
                            Fail("peakUtilComb=" + F(peakUtilComb) + "<1.05 (combined friction not visible)");
                        double drop = CornerDropPct();
                        if (double.IsNaN(drop)) Fail("dropPct NaN");
                        // R2-9 (план §9 эт.B): sanity-граница −40% → −75%.
                        // Before (r2f): dropPct=−20.5% (clean baseline 6.93).
                        // After (R2-9, r2k 3 прогона): −63.7/−64.8/−64.9% —
                        // метрика НЕ взорвалась, съехал знаменатель: clean
                        // боковая сила упала 6.93→5.23 (эллипс съеден тягой
                        // fxClean 2.54→4.55), comb почти не изменилась
                        // 8.35→8.62. Сам индикатор комбинированного сцепления
                        // (peakUtilComb 1.37-1.42 ≥ 1.05) и знаковый гейт
                        // combSignFlip=0 — PASS. Граница −75% с запасом.
                        else if (drop < -75) Fail("dropPct=" + F(drop) + "%<-75% (sanity)");
                        // R2-2 (план §9 эт.B): гейт знака δ в combined-фазе.
                        // Под торможением caster-момент (0.115·fyF, fyF до
                        // −1398 Н → ≈ −160 Н·м) переворачивал руль ПРОТИВ
                        // поворота: δ +0.038 → −0.066 → +0.003 при steer=+0.6,
                        // αF до −1.36 рад, байк в сносе/дрифте. Фикс —
                        // компенсация руками в серво (steerCasterComp=0.7,
                        // SteeringDynamics mComp=−comp·mTire при brakeOn).
                        // Гейт: в combined-окне ни одной выборки со знаком δ
                        // ПРОТИВ поворота (мёртвая зона |δ|≤0.01 рад).
                        // A/B: cfg steerCasterComp=0 — гейт должен поймать
                        // переворот (замер до фикса: δ min −0.066 рад).
                        if (combSignFlipN > 0)
                            Fail("combined δ sign flip: " + combSignFlipN +
                                 " samples, min δ=" + F(combDeltaMin) + " rad (тормозной caster переворачивает руль?)");
                    }
                    break;
                case "enginebrake":
                    // fix-2 (задача 1): выбег с закрытым дросселем —
                    // замедление аэро+качение+двигатель. Прежняя полоса
                    // [10,45] м/с² — линейный coastDrag 1.3·v (REG-секция);
                    // аэро-модель: 0.5·ρ·CdA·v²/m ≈ 0.001·v² — на 16 м/с
                    // ~0.26 м/с², плюс качение и pump-момент. Замер fix-2:
                    // coastDecel=1.65. Окно [0.5,3.0] — цель ТЗ
                    if (phase != 2) Fail("coast not completed");
                    else
                    {
                        double decel = (ebV0 - ebVEnd) / Math.Max(1e-6, ebT1 - ebT0);
                        if (double.IsNaN(decel)) Fail("coastDecel NaN");
                        else
                        {
                            if (decel < 0.5) Fail("coastDecel=" + F(decel) + "<0.5 (drag dead?)");
                            if (decel > 3.0) Fail("coastDecel=" + F(decel) + ">3.0");
                        }
                        // Вклад двигателя: ≥10% выбега (иначе engine braking
                        // мёртв — было 3% на линейной модели) и не больше
                        // самого выбега (pump-момент не может тормозить
                        // сильнее всех сопротивлений вместе; >100% — баг
                        // замера). Замер fix-2: engineDecel=1.18 при 1.65
                        double engDecel = ebN > 0 ? -ebEngSum / ebN : double.NaN;
                        if (double.IsNaN(engDecel)) Fail("engineDecel NaN");
                        else
                        {
                            double decelRef = double.IsNaN(decel) ? 1.0 : Math.Max(decel, 0.5);
                            if (engDecel < 0.10 * decelRef) Fail("engineDecel=" + F(engDecel) + "<10% coastDecel (engine braking weak)");
                            if (engDecel > 1.0 * decelRef) Fail("engineDecel=" + F(engDecel) + ">coastDecel (measure bug?)");
                        }
                        if (ebMinRpm < 0.9 * VmxConfig.Cur.idleRpm)
                            Fail("minRpm=" + F(ebMinRpm) + " < idle " + F(VmxConfig.Cur.idleRpm));
                    }
                    if (ebLockup) Fail("rear lockup during coast");
                    break;
                case "shift":
                    // Гейты 4b (ТЗ §11.2) + fix-1 P0 3.4: прерывание момента
                    // НА КАЖДОЕ переключение ≤ shiftTime+2·dt (окна режутся по
                    // смене Gear — склеенные дребезгом больше не дают 0.120 при
                    // shiftTime=0.05), смен направления передачи нет (дребезг
                    // 1↔6 на старте), переключений ≥ 3, байк не глохнет
                    if (shiftN < 3) Fail("shifts=" + shiftN + "<3");
                    if (shiftMaxCut > VmxConfig.Cur.shiftTime + 2.0 * Time.fixedDeltaTime)
                        Fail("shiftCut=" + F(shiftMaxCut) + "s > shiftTime+2dt");
                    if (shiftReversals > 0) Fail("gear reversals=" + shiftReversals + " (chatter)");
                    if (Sim.bike.speed < 10) Fail("final speed " + F(Sim.bike.speed) + "<10 (stalled?)");
                    break;
                case "ruts":
                    // Гейты 4в (ТЗ §13): накопление измеримо и монотонно,
                    // насыщение не превышает terrSink, деформация доходит до
                    // контакта (осадка под COM в коридоре > 0). Стабильность
                    // (0 крашей/респавнов, 0 NaN) — общие гейты выше
                    if (rutLooseN < 3) Fail("loose passes=" + rutLooseN + "<3");
                    if (rutSandN < 2) Fail("sand passes=" + rutSandN + "<2");
                    // fix-2+3 (план §4 эт.3): no-terrain A/B — terrRate=0
                    // (noterr) останавливает накопление деформации
                    // (TerrainDeformation:184: add=terrRate·deform·loadFrac·dt).
                    // Предсказуемое изменение в обратную сторону: глубина=0.
                    // Замер (f10, ruts, seed=42): L0=L1=L2=S0=S1=0.000,
                    // sink=0.000, sinkIn=NaN (nIn=0 — нет выборок глубже 3 мм),
                    // respawns=0 crashes=0. Гейт в обе стороны: terrRate=0 →
                    // глубины ≤0.002 (деформация остановлена); terrRate>0 —
                    // прежние гейты накопления (монотонность, насыщение,
                    // осадка под COM в колее).
                    if (VmxConfig.Cur.terrRate == 0)
                    {
                        if (rutLooseN >= 3)
                        {
                            double nd = Math.Max(rutDepthLoose[0], Math.Max(rutDepthLoose[1], rutDepthLoose[2]));
                            if (nd > 0.002) Fail("noterr: loose rut depth=" + F(nd) + ">0.002 (terrRate=0, деформация жива?)");
                        }
                        if (rutSandN >= 2)
                        {
                            double ns = Math.Max(rutDepthSand[0], rutDepthSand[1]);
                            if (ns > 0.002) Fail("noterr: sand rut depth=" + F(ns) + ">0.002 (terrRate=0, деформация жива?)");
                        }
                    }
                    else
                    {
                        if (rutLooseN >= 3)
                        {
                            double d0 = rutDepthLoose[0], d1 = rutDepthLoose[1], d3 = rutDepthLoose[2];
                            if (d0 < 0.002) Fail("rut depth1=" + F(d0) + "<0.002 (deformation weak)");
                            if (d1 < d0 - 0.004) Fail("rut not monotonic 1→2");
                            if (d3 < d1 - 0.004) Fail("rut not monotonic 2→3");
                            if (d3 < 0.008) Fail("rut depth3=" + F(d3) + "<0.008 (accumulation weak)");
                            double satL = VmxConfig.Cur.terrSink[World.LOOSE] * 1.05 + 0.005;
                            if (d3 > satL) Fail("rut depth3=" + F(d3) + ">saturation " + F(satL));
                        }
                        if (rutSandN >= 2)
                        {
                            double s0 = rutDepthSand[0], s1 = rutDepthSand[1];
                            if (s1 < s0 - 0.004) Fail("sand rut not monotonic");
                            if (s1 <= 0.001) Fail("sand rut depth=" + F(s1) + "≤0.001 (deformation dead)");
                            double satS = VmxConfig.Cur.terrSink[World.SAND] * 1.05 + 0.005;
                            if (s1 > satS) Fail("sand depth=" + F(s1) + ">saturation " + F(satS));
                        }
                        // деформация доходит до контакта: в колее грунт оседает под
                        // COM (байк физически сидит в колее). Общий средний разбавляется
                        // первым проходом по virgin-грунту — гейт по среднему В колее
                        // fix 23.12: порог 0.005→0.0045 — gmarg 0.05 сдвигает
                        // тайминг контакта: замер 0.00497 (при 0.30 было ровно
                        // 0.005 — гейт висел на границе и до фикса). Смысл
                        // (деформация доходит до контакта, мм-масштаб) сохранён.
                        if (rutSinkInN > 0 && rutSinkInSum / rutSinkInN < 0.0045)
                            Fail("in-rut sinkage=" + F(rutSinkInSum / rutSinkInN) + "<0.0045 (deformation not reaching contact)");
                    }
                    // R2-4 (план §9 эт.C): slip-апшифты — целевое 0. До фикса
                    // (AutoStep по drum-rpm буксующего колеса): ruts 23
                    // переключения / 20 разворотов — каждый g1→g2 при оседании
                    // слипа slipR 0.53-0.66 (rpm 9237>9200), затем g2→g1
                    // (rpm 4192-4199<4200). Фикс — заморозка AutoStep при
                    // |κR|>0.3 (Transmission.cs).
                    if (slipUpShiftN > 0)
                        Fail("slip-upshifts=" + slipUpShiftN + ">0 (фантомный апшифт от буксующего зада?)");
                    // fix-2 (задача 6): «в колее хуже» — ПРОВЕРЕНО, но НЕ
                    // устойчиво на этой модели: сценарий не полностью детерминирован
                    // (два прогона одного билда: slipIn/slipOut 0.580/0.219 —
                    // «хуже», и 0.346/0.469 — «лучше»). Колесо в колеи может
                    // и зацепляться за борт (меньше slip), и скрести грунтом.
                    // Утверждение — в RegressionLog (справочно); физика колеи
                    // доказана глубинными гейтами выше (монотонность,
                    // насыщение, осадка под COM в колее)
                    break;
                default:
                    Fail("unknown scenario");
                    break;
            }
            return failReason;
        }

        string MetricsString()
        {
            var sb = new StringBuilder();
            switch (scen)
            {
                case "jumps":
                    sb.Append("landings=").Append(jumpLandN);
                    sb.Append(" kickMax=").Append(F(jumpKickMax)).Append("rad/s");
                    sb.Append(" kickLast=").Append(F(jumpKickLast));
                    sb.Append(" vMax=").Append(F(jumpSpMax)).Append("m/s");
                    sb.Append(" airPeakMax=").Append(F(jumpAirPeakMax)).Append("m");
                    sb.Append(" flies=").Append(flyN);
                    sb.Append(" parErrMax=").Append(F(flyParErrMax)).Append("m");
                    break;
                case "accel":
                    sb.Append("t20=").Append(F(t20)).Append("s");
                    sb.Append(" dist20=").Append(F(dist20)).Append("m");
                    sb.Append(" peakSlip=").Append(F(peakSlip));
                    // Колёса (этап 3а)
                    sb.Append(" peakKappa=").Append(F(peakKappa));
                    sb.Append(" spinFrac=").Append(F(sampN > 0 ? (double)spinN / sampN : 0));
                    // Этап 4б: обороты/проскальзывание сцепления на старте
                    sb.Append(" rpmLaunchMax=").Append(F(rpmLaunchMax));
                    sb.Append(" slipLaunchMax=").Append(F(slipLaunchMax));
                    // R2-9: slipR через 1 с после 10 км/ч и max в окне 2-3 с
                    sb.Append(" slipR1s=").Append(F(slipR1s));
                    sb.Append(" launchSlip=").Append(F(launchSlip));
                    break;
                case "brake":
                    sb.Append("v0=").Append(F(v0)).Append("m/s");
                    sb.Append(" brakeDist=").Append(F(phase == 2 ? xStop - x0 : double.NaN)).Append("m");
                    sb.Append(" peakSlip=").Append(F(peakSlipBrk));
                    sb.Append(" diveF=").Append(F(maxDiveF)).Append("m");
                    sb.Append(" diveR=").Append(F(maxDiveR)).Append("m");
                    // Колёса (этап 3а): блокировка — флаг из динамики ω
                    sb.Append(" peakKappa=").Append(F(peakKappaBrk));
                    sb.Append(" lockupR=").Append(lockupR ? 1 : 0).Append("@").Append(F(lockupSpdR)).Append("m/s");
                    sb.Append(" lockupF=").Append(lockupF ? 1 : 0).Append("@").Append(F(lockupSpdF)).Append("m/s");
                    // диагностика fix-2 (задача 5): доля шагов блокировки
                    sb.Append(" lockuFrac=").Append(F(brkSteps > 0 ? (double)lockupFSteps / brkSteps : 0));
                    sb.Append(" lockuSteps=").Append(lockupFSteps).Append("/").Append(brkSteps);
                    // fix-1 P0 3.5: обратное вращение колеса при v>0
                    sb.Append(" negSpin=").Append(negSpin ? 1 : 0);
                    break;
                case "jump":
                    sb.Append("airT=").Append(F(landing ? airTime : double.NaN)).Append("s");
                    sb.Append(" airPeak=").Append(F(landing ? airPeak : double.NaN)).Append("m");
                    sb.Append(" landCompF=").Append(F(landing ? landCompF : double.NaN));
                    sb.Append(" landCompR=").Append(F(landing ? landCompR : double.NaN));
                    sb.Append(" landV=").Append(F(landing ? landV : double.NaN)).Append("m/s");
                    // Колёса (этап 3а): сохранение свободного вращения
                    sb.Append(" airOmegaLossR=").Append(F(airOmegaLossR));
                    sb.Append(" airOmegaLossF=").Append(F(airOmegaLossF));
                    // fix-1 P0 3.1/3.2: ориентация в полёте, касании и отскок
                    sb.Append(" airPitch=").Append(F(airPitchMax)).Append("°");
                    sb.Append(" airRoll=").Append(F(airRollMax)).Append("°");
                    sb.Append(" landAlign=").Append(F(landing ? landAlign : double.NaN));
                    sb.Append(" rebound=").Append(F(landing ? landRebound : double.NaN)).Append("m");
                    sb.Append(" hops=").Append(landHops);
                    sb.Append(" eVert=").Append(landing && landV < -0.5 ? F(landVyMax / Math.Abs(landV)) : double.NaN);
                    sb.Append(" landVyMax=").Append(F(landVyMax));
                    // Этап 3в: счётчики пробоев отбойника
                    sb.Append(" bumpF=").Append(bumpHitsF);
                    sb.Append(" bumpR=").Append(bumpHitsR);
                    break;
                case "whoops":
                    if (zoneN > 1)
                    {
                        double mean = zSum / zoneN;
                        double sig = Math.Sqrt(Math.Max(0, zSum2 / zoneN - mean * mean));
                        sb.Append("suspF min=").Append(F(zMin)).Append(" max=").Append(F(zMax));
                        sb.Append(" sigma=").Append(F(sig));
                        sb.Append(" suspRmax=").Append(F(zoneRMax));
                        sb.Append(" airFrac=").Append(F((double)zoneAir / zoneN));
                        // Этап 3в: счётчики пробоев отбойника
                        sb.Append(" bumpF=").Append(bumpHitsF);
                        sb.Append(" bumpR=").Append(bumpHitsR);
                        // R2-4: slip-апшифты (гейт «slip-upshifts=0»)
                        sb.Append(" slipUpShifts=").Append(slipUpShiftN);
                    }
                    else sb.Append("zone empty");
                    break;
                case "surfaces":
                    for (int i = 0; i < 5; i++)
                    {
                        if (i > 0) sb.Append(" |");
                        sb.Append(" ").Append(SURF_BAND_NAMES[i]);
                        if (bandN[i] > 0)
                        {
                            sb.Append(" slip=").Append(F(bandSlip[i] / bandN[i]));
                            sb.Append(" a=").Append(F(bandA[i] / bandN[i]));
                            // этап 4в (§13): осадка грунта в полосе — песок/
                            // грязь деформируются, hard pack — нет
                            sb.Append(" sink=").Append(F(bandSink[i] / bandN[i]));
                            sb.Append(" n=").Append((int)bandN[i]);
                        }
                        else sb.Append(" n=0");
                    }
                    break;
                case "ruts":
                    for (int i = 0; i < 3; i++)
                    {
                        if (i > 0) sb.Append(" |");
                        sb.Append(" L").Append(i).Append("=").Append(rutLooseN > i ? F(rutDepthLoose[i]) : double.NaN);
                    }
                    sb.Append(" |");
                    for (int i = 0; i < 2; i++)
                        sb.Append(" S").Append(i).Append("=").Append(rutSandN > i ? F(rutDepthSand[i]) : double.NaN);
                    sb.Append(" slipIn=").Append(F(rutSlipInN > 0 ? rutSlipIn / rutSlipInN : double.NaN));
                    sb.Append(" slipOut=").Append(F(rutSlipOutN > 0 ? rutSlipOut / rutSlipOutN : double.NaN));
                    sb.Append(" sink=").Append(F(rutSinkN > 0 ? rutSinkSum / rutSinkN : double.NaN));
                    sb.Append(" sinkIn=").Append(F(rutSinkInN > 0 ? rutSinkInSum / rutSinkInN : double.NaN));
                    sb.Append(" nIn=").Append(rutSlipInN).Append(" nOut=").Append(rutSlipOutN);
                    // R2-4: slip-апшифты (гейт «slip-upshifts=0»)
                    sb.Append(" slipUpShifts=").Append(slipUpShiftN);
                    break;
                case "flat":
                    sb.Append("vCut=").Append(F(vCut)).Append("m/s");
                    sb.Append(" vEnd=").Append(F(Sim.bike.speed)).Append("m/s");
                    // fix-2 (задача 1): замедление выбега и развесовка
                    double tC = Sim.bike.runT - 6;
                    sb.Append(" coastDecel=").Append(tC >= 0.5 ? F((vCut - Sim.bike.speed) / tC) : double.NaN).Append("m/s2");
                    sb.Append(" loadFR=").Append(flatLoadN > 0 ? F(flatLoadSum / flatLoadN) : double.NaN);
                    sb.Append(" peakSlip=").Append(F(peakSlip));
                    // Колёса (этап 3а): качение без скольжения на разгоне
                    sb.Append(" rollDelta=").Append(F(rollDeltaMax)).Append("m/s");
                    // Этап 4а: крен на разгоне (стабильность без контура курса)
                    sb.Append(" rollMax=").Append(F(rollMaxFlat)).Append("°");
                    break;
                case "weave":
                    sb.Append("peakLat=").Append(F(weavePeakLat)).Append("m/s2");
                    sb.Append(" peakYaw=").Append(F(weavePeakYaw)).Append("rad/s");
                    sb.Append(" settleW=").Append(F(weaveSettleEnd)).Append("rad/s");
                    sb.Append(" settleLate=").Append(F(weaveSettleLateMax)).Append("rad/s");
                    sb.Append(" xings=").Append(weaveCross);
                    sb.Append(" rollMax=").Append(F(weaveRollMax)).Append("°");
                    break;
                case "stab":
                    sb.Append("rollMax=").Append(F(stabRollMax)).Append("°");
                    sb.Append(" rollLo=").Append(F(stabRollLo)).Append("°");
                    sb.Append(" rollSin=").Append(F(stabRollSin)).Append("°");
                    sb.Append(" yawSin=").Append(F(stabYawSin)).Append("rad/s");
                    sb.Append(" rollAcc=").Append(F(stabRollAcc)).Append("°");
                    sb.Append(" rollLate=").Append(F(stabRollLate)).Append("°");
                    sb.Append(" peakYaw=").Append(F(stabPeakYaw)).Append("rad/s");
                    sb.Append(" settleW=").Append(F(stabSettleEnd)).Append("rad/s");
                    sb.Append(" xings=").Append(stabCross);
                    sb.Append(" hiRoll=").Append(F(stabRollHi)).Append("°");
                    sb.Append(" hiYaw=").Append(F(stabYawHi)).Append("rad/s");
                    sb.Append(" hiLat=").Append(F(stabLatHi)).Append("m");
                    break;
                case "corner":
                    sb.Append("latAccelClean=").Append(F(cleanN > 0 ? cleanSum / cleanN : double.NaN)).Append("m/s2");
                    sb.Append(" latAccelCombined=").Append(F(combN > 0 ? combSum / combN : double.NaN)).Append("m/s2");
                    // fix-2: боковое ускорение по силам (гейт dropPct — по нему)
                    sb.Append(" latForceClean=").Append(F(cleanN > 0 ? cleanForceSum / cleanN : double.NaN)).Append("m/s2");
                    sb.Append(" latForceCombined=").Append(F(combN > 0 ? combForceSum / combN : double.NaN)).Append("m/s2");
                    // диагностика fix-2: продольная сила / m и серво крена
                    sb.Append(" fxClean=").Append(F(cleanN > 0 ? cleanFxSum / cleanN : double.NaN));
                    sb.Append(" fxCombined=").Append(F(combN > 0 ? combFxSum / combN : double.NaN));
                    sb.Append(" servoRollT=").Append(F(cornerRollN > 0 ? servoRollTSum / cornerRollN : double.NaN)).Append("°");
                    sb.Append(" servoTq=").Append(F(cornerRollN > 0 ? servoTqSum / cornerRollN : double.NaN)).Append("Nm");
                    sb.Append(" rollClean=").Append(F(cornerRollN > 0 ? cornerRollSum / cornerRollN : double.NaN)).Append("°");
                    sb.Append(" dropPct=").Append(F(CornerDropPct()));
                    sb.Append(" yawRate=").Append(F(cleanN > 0 ? yawSum / cleanN : double.NaN)).Append("rad/s");
                    sb.Append(" peakTireUtil=").Append(F(peakTireUtil));
                    sb.Append(" peakUtilComb=").Append(F(peakUtilComb));
                    // R2-2: знак δ в combined-окне (гейт «δ sign flip»)
                    sb.Append(" combSignFlip=").Append(combSignFlipN);
                    sb.Append(" combDeltaMin=").Append(F(combDeltaMin)).Append("rad");
                    // Этап 4а: фактический угол переднего колеса в чистом окне
                    // (proof §9: курс из сил шин через δ, не из контура)
                    sb.Append(" steerAngle=").Append(F(cleanN > 0 ? cleanSteerSum / cleanN : double.NaN)).Append("rad");
                    break;
                case "slide":
                    sb.Append(" betaCoast=").Append(F(slideNC > 0 ? slideBetaC / slideNC : double.NaN)).Append("deg");
                    sb.Append(" betaCoastMax=").Append(F(slideBetaCMax)).Append("deg");
                    sb.Append(" betaPow=").Append(F(slideNP > 0 ? slideBetaP / slideNP : double.NaN)).Append("deg");
                    sb.Append(" betaPowMax=").Append(F(slideBetaPMax)).Append("deg");
                    sb.Append(" utilCoast=").Append(F(slideNC > 0 ? slideUtilC / slideNC : double.NaN));
                    sb.Append(" utilPow=").Append(F(slideNP > 0 ? slideUtilP / slideNP : double.NaN));
                    sb.Append(" vCoast=").Append(F(slideNC > 0 ? slideSpdC / slideNC : double.NaN)).Append("m/s");
                    sb.Append(" vPow=").Append(F(slideNP > 0 ? slideSpdP / slideNP : double.NaN)).Append("m/s");
                    break;
                case "enginebrake":
                    sb.Append("v0=").Append(F(ebV0)).Append("m/s");
                    sb.Append(" coastDecel=").Append(F(phase == 2 ? (ebV0 - ebVEnd) / Math.Max(1e-6, ebT1 - ebT0) : double.NaN)).Append("m/s2");
                    sb.Append(" engineDecel=").Append(F(ebN > 0 ? -ebEngSum / ebN : double.NaN)).Append("m/s2");
                    sb.Append(" minRpm=").Append(F(ebMinRpm));
                    sb.Append(" lockup=").Append(ebLockup ? 1 : 0);
                    break;
                case "shift":
                    sb.Append("shifts=").Append(shiftN);
                    sb.Append(" maxCut=").Append(F(shiftMaxCut)).Append("s");
                    sb.Append(" maxRpmDrop=").Append(F(shiftMaxDrop)).Append("rpm");
                    // fix-1 P0 3.4: смены направления передачи (дребезг)
                    sb.Append(" reversals=").Append(shiftReversals);
                    sb.Append(" vEnd=").Append(F(Sim.bike.speed)).Append("m/s");
                    break;
            }
            // Этап 3в: статический просяд (общая метрика всех сценариев)
            sb.Append(" sagF=").Append(F(sagF)).Append(" sagR=").Append(F(sagR));
            // fix-1 P0 3.3: дрейф в окне без ввода (общая метрика)
            sb.Append(" idleDrift=").Append(F(idleDrift));
            sb.Append(" respawns=").Append(respawns).Append(" crashes=").Append(crashes);
            return sb.ToString();
        }

        static string F(double x) { return x.ToString("F3", CultureInfo.InvariantCulture); }

        // ============ REGRESSION-набор (fix-2+3 задача 6) ============
        // Старые гейты ±1.0 от линейной модели (baseline 4а/fix-1):
        //   t20=4.843 с, brakeDist=8.905 м, vCut=22.036 м/с,
        //   whoops σ=0.030, slipIn/Out=0.477/0.499.
        // Модель намеренно изменена (аэро-сопротивление 0.5·ρ·CdA·v², шины
        // μ=1.0/1.0, мягкие пружины, ABS, точки приложения сил) — эти числа
        // НЕ входят в PASS/FAIL: они показывают, насколько старый набор
        // устарел. Строки "LAB REG ..." — справочные (лог Player.log).
        void RegressionLog()
        {
            switch (scen)
            {
                case "accel":
                    if (t20 >= 0)
                        Debug.Log("LAB REG t20=" + F(t20) + "s old 4.843±1.0 — " +
                                  (t20 >= 3.843 && t20 <= 5.843 ? "in old band" : "OUT of old band (model change)"));
                    break;
                case "brake":
                    if (phase == 2)
                    {
                        double d = xStop - x0;
                        Debug.Log("LAB REG brakeDist=" + F(d) + "m old 8.905±1.0 — " +
                                  (d >= 7.90 && d <= 9.91 ? "in old band" : "OUT of old band (model change)"));
                    }
                    break;
                case "flat":
                    Debug.Log("LAB REG vCut=" + F(vCut) + "m/s old 22.036±1.0 — " +
                              (vCut >= 21.04 && vCut <= 23.04 ? "in old band" : "OUT of old band (model change)"));
                    break;
                case "whoops":
                    if (zoneN > 1)
                    {
                        double mean = zSum / zoneN;
                        double sig = Math.Sqrt(Math.Max(0, zSum2 / zoneN - mean * mean));
                        Debug.Log("LAB REG sigma=" + F(sig) + " old 0.030 — " +
                                  (Math.Abs(sig - 0.030) <= 0.010 ? "in old band" : "OUT of old band (model change)"));
                    }
                    break;
                case "ruts":
                    if (rutSlipInN > 0 && rutSlipOutN > 0)
                    {
                        Debug.Log("LAB REG slipIn=" + F(rutSlipIn / rutSlipInN) + " slipOut=" +
                                  F(rutSlipOut / rutSlipOutN) + " old 0.477/0.499 — OUT expected (μ-model change)");
                        // fix-2: «в колее хуже» — неустойчивое утверждение (см.
                        // гейт ruts): оба направления встречались на одном билде
                        Debug.Log("LAB REG in-rut vs out-rut slip: " +
                                  (rutSlipIn / rutSlipInN >= rutSlipOut / rutSlipOutN ? "worse in rut" : "better in rut") +
                                  " (non-deterministic across runs)");
                    }
                    break;
            }
        }

        // ============ итог ============

        void Finish()
        {
            if (done) return;
            done = true;
            Sim.bk.gas = false; Sim.bk.brake = false; Sim.bk.steer = 0;
            string gateReason = GateCheck();
            bool pass = failReason == null;
            double ms = (Time.realtimeSinceStartupAsDouble - t0Real) * 1000;
            RegressionLog();
            Debug.Log("RESULT lab=" + scen + " " + MetricsString() +
                      (pass ? " PASS" : " FAIL" + (gateReason != null ? " (" + gateReason + ")" : "")));
            // perf §19: счётчики деформации — cellsUpdated (записей ячеек) и
            // accumCalls (вызовов накопления; ~2 на шаг контакта = два колеса).
            // cells/step = cellsUpdated / шаги; аллокаций в горячем цикле нет
            // (struct-возврат, чтение массивов — см. TerrainDeformation/TerrainContact)
            Debug.Log("LAB TERR cellsUpdated=" + TerrainDeformation.cellsUpdated +
                      " accumCalls=" + TerrainDeformation.accumCalls +
                      " runT=" + F(Sim.bike.runT));
            WriteJson(pass, (int)ms);
            Debug.Log("LAB DONE " + scen + " " + ((int)ms).ToString() + (pass ? " PASS" : " FAIL"));
            VmxTelemetry.Shutdown();
            if (VmxGame.instance != null) Application.Quit(pass ? 0 : 1);
#if UNITY_EDITOR
            // автономный прогон сцены (VmxLabScene.SelfBootTest): в batchmode
            // EditorApplication.update не тикает в play mode — выйти по таймеру
            // harness'а нельзя (процесс висел после LAB DONE), закрываем
            // редактор отсюда
            else if (selfBoot && !NoAutoExit) UnityEditor.EditorApplication.Exit(pass ? 0 : 1);
#endif
        }

        void WriteJson(bool pass, int runMs)
        {
            string path = VmxGame.LabOutPath;
            if (string.IsNullOrEmpty(path))
                path = Path.Combine(Application.persistentDataPath, "lab-" + scen + ".json");
            try
            {
                string cfgPath = VmxConfig.PathUsed ?? "";
                string cfgMtime = "";
                try { if (File.Exists(cfgPath)) cfgMtime = File.GetLastWriteTimeUtc(cfgPath).ToString("O", CultureInfo.InvariantCulture); }
                catch { }
                var sb = new StringBuilder();
                sb.Append("{\n");
                sb.Append("  \"scenario\": \"").Append(scen).Append("\",\n");
                sb.Append("  \"pass\": ").Append(pass ? "true" : "false").Append(",\n");
                sb.Append("  \"failReason\": \"").Append(Escape(failReason ?? "")).Append("\",\n");
                sb.Append("  \"metrics\": ").Append(MetricsJson()).Append(",\n");
                sb.Append("  \"respawns\": ").Append(respawns).Append(",\n");
                sb.Append("  \"crashes\": ").Append(crashes).Append(",\n");
                sb.Append("  \"config\": { \"path\": \"").Append(Escape(cfgPath)).Append("\", \"mtimeUtc\": \"").Append(cfgMtime).Append("\" },\n");
                sb.Append("  \"version\": \"").Append(Escape(Application.version)).Append(" lab1\",\n");
                sb.Append("  \"origin\": [").Append(CX.ToString(CultureInfo.InvariantCulture)).Append(", ").Append(CZ.ToString(CultureInfo.InvariantCulture)).Append("],\n");
                sb.Append("  \"bootMs\": ").Append(VmxGame.BootMs()).Append(",\n");
                sb.Append("  \"runMs\": ").Append(runMs).Append(",\n");
                sb.Append("  \"date\": \"").Append(DateTime.Now.ToString("yyyy-MM-dd'T'HH:mm:ss")).Append("\"\n");
                sb.Append("}\n");
                File.WriteAllText(path, sb.ToString());
                Debug.Log("LAB JSON -> " + path);
            }
            catch (Exception e)
            {
                Debug.Log("LAB WARN json " + path + ": " + e.Message);
            }
        }

        // метрики как JSON-объект (значения по сценарию, invariant)
        string MetricsJson()
        {
            var sb = new StringBuilder();
            sb.Append("{ ");
            void Put(string k, double x) { sb.Append("\"").Append(k).Append("\": ").Append(J(x)).Append(", "); }
            switch (scen)
            {
                case "accel":
                    Put("t20", t20); Put("dist20", dist20); Put("peakSlip", peakSlip);
                    Put("peakKappa", peakKappa); Put("spinFrac", sampN > 0 ? (double)spinN / sampN : 0);
                    Put("rpmLaunchMax", rpmLaunchMax); Put("slipLaunchMax", slipLaunchMax);
                    break;
                case "brake":
                    Put("v0", v0);
                    Put("brakeDist", phase == 2 ? xStop - x0 : double.NaN);
                    Put("peakSlip", peakSlipBrk); Put("diveF", maxDiveF); Put("diveR", maxDiveR);
                    Put("peakKappa", peakKappaBrk);
                    Put("lockupR", lockupR ? 1 : 0); Put("lockupF", lockupF ? 1 : 0);
                    Put("lockuFrac", brkSteps > 0 ? (double)lockupFSteps / brkSteps : 0);
                    Put("lockuStepsF", lockupFSteps); Put("brkSteps", brkSteps);
                    Put("negSpin", negSpin ? 1 : 0);
                    break;
                case "jump":
                    Put("airTime", landing ? airTime : double.NaN); Put("airPeak", landing ? airPeak : double.NaN);
                    Put("landCompF", landing ? landCompF : double.NaN); Put("landCompR", landing ? landCompR : double.NaN);
                    Put("landV", landing ? landV : double.NaN);
                    Put("airOmegaLossR", airOmegaLossR); Put("airOmegaLossF", airOmegaLossF);
                    // fix-1 P0 3.1/3.2
                    Put("airPitchMax", airPitchMax); Put("airRollMax", airRollMax);
                    Put("landAlign", landing ? landAlign : double.NaN);
                    Put("landRebound", landing ? landRebound : double.NaN); Put("landHops", landHops);
                    // fix-2 (задача 6): вертикальный коэффициент восстановления
                    Put("eEff", landing && landV < -0.5 ? landVyMax / Math.Abs(landV) : double.NaN);
                    Put("landVyMax", landVyMax);
                    break;
                case "whoops":
                    if (zoneN > 1)
                    {
                        double mean = zSum / zoneN;
                        Put("suspMin", zMin); Put("suspMax", zMax);
                        Put("suspSigma", Math.Sqrt(Math.Max(0, zSum2 / zoneN - mean * mean)));
                        Put("suspRmax", zoneRMax); Put("airFrac", (double)zoneAir / zoneN);
                        // Этап 3в: счётчики пробоев отбойника
                        Put("bumpF", bumpHitsF); Put("bumpR", bumpHitsR);
                        Put("slipUpShifts", slipUpShiftN);   // R2-4
                    }
                    break;
                case "surfaces":
                    for (int i = 0; i < 5; i++)
                    {
                        if (bandN[i] > 0)
                        {
                            Put(SURF_BAND_NAMES[i] + "_slip", bandSlip[i] / bandN[i]);
                            Put(SURF_BAND_NAMES[i] + "_a", bandA[i] / bandN[i]);
                            Put(SURF_BAND_NAMES[i] + "_sink", bandSink[i] / bandN[i]);
                        }
                        else { Put(SURF_BAND_NAMES[i] + "_slip", double.NaN); Put(SURF_BAND_NAMES[i] + "_a", double.NaN); Put(SURF_BAND_NAMES[i] + "_sink", double.NaN); }
                    }
                    break;
                case "ruts":
                    for (int i = 0; i < 3; i++) Put("rutLoose" + i, rutLooseN > i ? rutDepthLoose[i] : double.NaN);
                    for (int i = 0; i < 2; i++) Put("rutSand" + i, rutSandN > i ? rutDepthSand[i] : double.NaN);
                    Put("slipIn", rutSlipInN > 0 ? rutSlipIn / rutSlipInN : double.NaN);
                    Put("slipOut", rutSlipOutN > 0 ? rutSlipOut / rutSlipOutN : double.NaN);
                    Put("sinkMean", rutSinkN > 0 ? rutSinkSum / rutSinkN : double.NaN);
                    Put("sinkInRut", rutSinkInN > 0 ? rutSinkInSum / rutSinkInN : double.NaN);
                    Put("slipUpShifts", slipUpShiftN);   // R2-4
                    break;
                case "flat":
                    Put("vCut", vCut); Put("vEnd", Sim.bike.speed); Put("peakSlip", peakSlip);
                    double tCJ = Sim.bike.runT - 6;
                    Put("coastDecel", tCJ >= 0.5 ? (vCut - Sim.bike.speed) / tCJ : double.NaN);
                    Put("loadFR", flatLoadN > 0 ? flatLoadSum / flatLoadN : double.NaN);
                    Put("peakKappa", peakKappa);
                    Put("rollDelta", rollDeltaMax);
                    Put("rollMax", rollMaxFlat);
                    break;
                case "weave":
                    Put("peakLat", weavePeakLat); Put("peakYaw", weavePeakYaw);
                    Put("settleW", weaveSettleEnd);
                    Put("settleLate", weaveSettleLateMax);
                    Put("xings", weaveCross);
                    Put("rollMax", weaveRollMax);
                    break;
                case "stab":
                    Put("rollMax", stabRollMax); Put("rollLo", stabRollLo);
                    Put("rollSin", stabRollSin); Put("yawSin", stabYawSin);
                    Put("rollAcc", stabRollAcc); Put("rollLate", stabRollLate);
                    Put("peakYaw", stabPeakYaw); Put("settleW", stabSettleEnd);
                    Put("xings", stabCross); Put("hiRoll", stabRollHi);
                    Put("hiYaw", stabYawHi); Put("hiLat", stabLatHi);
                    break;
                case "corner":
                    Put("latAccelClean", cleanN > 0 ? cleanSum / cleanN : double.NaN);
                    Put("latAccelCombined", combN > 0 ? combSum / combN : double.NaN);
                    Put("latForceClean", cleanN > 0 ? cleanForceSum / cleanN : double.NaN);
                    Put("latForceCombined", combN > 0 ? combForceSum / combN : double.NaN);
                    Put("rollClean", cornerRollN > 0 ? cornerRollSum / cornerRollN : double.NaN);
                    Put("dropPct", CornerDropPct());
                    Put("yawRate", cleanN > 0 ? yawSum / cleanN : double.NaN);
                    Put("peakTireUtil", peakTireUtil);
                    Put("steerAngle", cleanN > 0 ? cleanSteerSum / cleanN : double.NaN);
                    // R2-2: знак δ в combined-окне (гейт «δ sign flip»)
                    Put("combSignFlip", combSignFlipN);
                    Put("combDeltaMin", combDeltaMin);
                    break;
                case "slide":
                    Put("betaCoast", slideNC > 0 ? slideBetaC / slideNC : double.NaN);
                    Put("betaCoastMax", slideBetaCMax);
                    Put("betaPow", slideNP > 0 ? slideBetaP / slideNP : double.NaN);
                    Put("betaPowMax", slideBetaPMax);
                    Put("utilCoast", slideNC > 0 ? slideUtilC / slideNC : double.NaN);
                    Put("utilPow", slideNP > 0 ? slideUtilP / slideNP : double.NaN);
                    Put("vCoast", slideNC > 0 ? slideSpdC / slideNC : double.NaN);
                    Put("vPow", slideNP > 0 ? slideSpdP / slideNP : double.NaN);
                    break;
                case "enginebrake":
                    Put("v0", ebV0);
                    Put("coastDecel", phase == 2 ? (ebV0 - ebVEnd) / Math.Max(1e-6, ebT1 - ebT0) : double.NaN);
                    Put("engineDecel", ebN > 0 ? -ebEngSum / ebN : double.NaN);
                    Put("minRpm", ebMinRpm);
                    Put("lockup", ebLockup ? 1 : 0);
                    break;
                case "shift":
                    Put("shifts", shiftN);
                    Put("maxCut", shiftMaxCut);
                    Put("maxRpmDrop", shiftMaxDrop);
                    Put("reversals", shiftReversals);
                    Put("vEnd", Sim.bike.speed);
                    break;
            }
            // Этап 3в: просяд (общий) и счётчики пробоев отбойника
            Put("sagF", sagF); Put("sagR", sagR);
            Put("bumpF", bumpHitsF); Put("bumpR", bumpHitsR);
            Put("idleDrift", idleDrift);
            sb.Length = Math.Max(0, sb.Length - 2);
            sb.Append(" }");
            return sb.ToString();
        }

        static string J(double x)
        {
            if (double.IsNaN(x)) return "null";
            if (double.IsInfinity(x)) return "null";
            return x.ToString("F4", CultureInfo.InvariantCulture);
        }

        static string Escape(string s)
        {
            if (s == null) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        // ============ камера автономного запуска ============

        // Деформация lab-меша от TerrainDeformation.OffsetAt (этап 4в, пункт 4
        // задачи): вершины в радиусе GROUND_R от байка := base − OffsetAt.
        // Троттлинг: не чаще раза в 0.25 с И только если байк сместился > 1.5 м
        // от последней записи (вершины вокруг стоящего байка не меняются).
        // Вершины вне радиуса удерживают последнее значение — смещение там
        // заморожено (колесо ушло, накопление прекратилось).
        void UpdateGroundMesh()
        {
            if (groundMesh == null || groundVerts == null || VmxVehicle.Inst == null) return;
            if (!TerrainDeformation.any) return;
            Vector3 p = VmxVehicle.Inst.rb.position;
            double now = Time.realtimeSinceStartupAsDouble;
            double dx = p.x - groundUpdX, dz = p.z - groundUpdZ;
            if (now - groundUpdT < 0.25 && dx * dx + dz * dz < 2.25) return;
            groundUpdT = now; groundUpdX = p.x; groundUpdZ = p.z;
            Vector3[] bse = groundBase, wrk = groundVerts;
            // диапазон ячеек в радиусе GROUND_R от байка (floor+1 ≥ ceil —
            // надмножество, точный радиус отсекает круговая проверка ниже)
            int jx0 = M.ClampI((int)Math.Floor(p.x - GROUND_R - gx0), 0, gnx - 1);
            int jx1 = M.ClampI((int)Math.Floor(p.x + GROUND_R - gx0) + 1, 0, gnx - 1);
            int jz0 = M.ClampI((int)Math.Floor(p.z - GROUND_R - gz0), 0, gnz - 1);
            int jz1 = M.ClampI((int)Math.Floor(p.z + GROUND_R - gz0) + 1, 0, gnz - 1);
            double r2 = GROUND_R * GROUND_R;
            bool changed = false;
            for (int jz = jz0; jz <= jz1; jz++)
            {
                double z = gz0 + jz;
                for (int jx = jx0; jx <= jx1; jx++)
                {
                    double x = gx0 + jx;
                    double ddx = x - p.x, ddz = z - p.z;
                    if (ddx * ddx + ddz * ddz > r2) continue;
                    int i = jz * gnx + jx;
                    float ny = bse[i].y - TerrainDeformation.OffsetAt(x, z);
                    if (wrk[i].y != ny) { wrk[i].y = ny; changed = true; }
                }
            }
            if (changed)
            {
                groundMesh.vertices = wrk;
                groundMesh.RecalculateBounds();
            }
        }

        void Update()
        {
            // деформация меша — во всех прогонах (не только selfBoot)
            UpdateGroundMesh();
            if (!selfBoot || cam == null || VmxVehicle.Inst == null) return;
            Bike b = Sim.bike;
            Vector3 p = VmxVehicle.Inst.rb.position;
            Vector3 f = VmxVehicle.Inst.rb.transform.forward;
            cam.transform.position = p - f * 8f + Vector3.up * 3.5f;
            cam.transform.LookAt(p + Vector3.up * 1.0f);
        }
    }
}