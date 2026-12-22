// Конфигурация физики VOXEL MX (этап 1а, ТЗ 28.3/18/18.1): числа физики
// VmxVehicle вынесены в JSON-файл с hot reload. Формулы НЕ переписаны —
// значения по умолчанию равны прежним константам.
// Путь: -vmx-hash "cfg=/абс/путь.json"; без флага —
// persistentDataPath/physics.json, при первом запуске (файла нет) туда
// записывается файл с дефолтами.
// Валидатор: NaN/Infinity и явные диапазоны; нарушившее поле —
// Debug.Log("CONFIG WARN <field> <reason>") и дефолт.
// Физика читает VmxConfig.Cur каждый шаг; перечитывание атомарно заменяет
// ссылку (PollReload вызывается из VmxGame.Update раз в ~1 с).
// Константы поверхностей VmxWorld (SURF_GRIP/SURF_DRAG/MU_LAT) — вне этого
// этапа, здесь не дублируются.
using System;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace Vmx
{
    [Serializable]
    public class VmxPhysicsDto
    {
        // ---- геометрия лучей подвески (дефолты = прежние const VmxVehicle) ----
        public double rest = 0.80;         // REST: высота колёсной базы над землёй в покое, м
        public double originUp = 0.35;     // ORIGIN_UP: начало луча выше центра рига, м
        public double anchor = 0.55;       // ANCHOR: точка приложения силы ниже ЦМ, м
        public double restGap = 1.22;      // REST_GAP: начало луча→земля в покое (0.87+0.35), м;
                                           // длина покоя колеса: перед +0.027 (сэг 45%), зад +0.033 (55%)
        public double raylen = 2.00;       // RAYLEN: луч = покой + ход + запас, м
        public double gmarg = 0.30;        // GMARG: «на земле» = в покое + запас, м
        public double wheelR = 0.35;       // WHEEL_R: радиус колеса, м (эндуро 19"/21" ≈ 0.34-0.36)
        // ---- подвеска (этап 3в, ТЗ §7/§8, каталог Suspension/) ----
        // Собственная динамика на колесо (SuspensionSystem): неподрессоренная
        // масса, пружина с преднатягом и прогрессией, раздельное демпфирование
        // сжатия/отбоя, отбойник. Дефолты = значения baseline 3б (KSC 30000,
        // KPROG 40000 → progression 40000/(30000·0.65) ≈ 2.05, CSC 2600,
        // CSR 3800, отбойник 24000 в последних 20% хода), поведение близко к
        // baseline; калибровать на этапе 11. Старые поля ksc/ksr/kprog/csc/
        // csr/fmax/bumpStop/travel удалены как дублирующие.
        // Передняя вилка (прямая: пружина и демпфер на колесе).
        // fix-2 (задача 2): 30000→12000 Н/м. Жёсткость была «под whTorque-
        // эпоху» (клевок делал костыль, пружина держала риг): с честными
        // плечами сил 30000 давали dive 1.1 см при 0.87g (цель 8-15 см).
        // 12000 + COM 0.45 м → динамический клевок ~3.5 см + sag ~6.8 см.
        // Статический sag растёт 0.027→~0.068: Place-высота и LREST-калибровка
        // (restGap+0.027/0.033) — геометрический ноль хода, риг доедет сам; гейт sag
        // самоконсистентен (SagExpected из того же конфига)
        public double suspSpringF = 12000;    // жёсткость пружины, Н/м
        public double suspProgF = 2.05;       // прогрессия: добавка k·prog·s²/travel, Н
        public double suspPreloadF = 0;       // преднатяг пружины, Н (сила при s=0)
        public double suspCompDampF = 2600;   // демпфер сжатия, Н·с/м
        public double suspRebDampF = 3800;    // демпфер отбоя, Н·с/м
        public double suspTravelF = 0.65;     // ход подвески, м
        public double suspBumpstopF = 24000;  // отбойник, Н (квадратичный рост в последних 20% хода)
        public double suspUnsprungF = 12.0;   // неподрессоренная масса, кг (колесо+ступичный узел)
        // Задний маятник (пружина/демпфер на амортизаторе, связь — линк)
        public double suspSpringR = 12000;    // жёсткость пружины амортизатора, Н/м (fix-2: 30000→12000)
        public double suspProgR = 2.05;       // прогрессия (прямая составляющая)
        public double suspPreloadR = 0;       // преднатяг пружины амортизатора, Н
        public double suspCompDampR = 2600;   // демпфер сжатия, Н·с/м
        public double suspRebDampR = 3800;    // демпфер отбоя, Н·с/м
        public double suspTravelR = 0.65;     // ход подвески колеса, м
        public double suspBumpstopR = 24000;  // отбойник, Н
        public double suspUnsprungR = 14.0;   // неподрессоренная масса, кг (с цепью/звездой тяжелее)
        // Кинематика линка (RearLinkage): motion ratio ds_shock/ds_wheel.
        // Дефолт 1.0 + LinkProg 0 — эквивалентность прямой пружине
        // (baseline 3в); реальная линковка (MR 0.55-0.65 + жёстче амортизатор)
        // — калибровать на этапе 11
        public double suspMotionRatioR = 1.0;  // motion ratio при полном отбое
        public double suspLinkProgR = 0.0;     // прогрессия линка: рост MR к концу хода
        // Реакция цепи (chain pull / anti-squat): вертикальная сила на заднем
        // якоре = chainPull·T_net/r_wheel. Предварительная модель.
        // fix-2 (задача 4): 0 по умолчанию — двойной учёт в развесовке:
        // сила +chainF добавляется к fz (loadR растёт) и −chainF снимается
        // с total переда... фактически loadF+loadR = 1 + 2·chainF/(m·g);
        // при chainF≈143 Н (T_net≈50 Н·м, chainPull=0.10) сумма давала
        // 1.158 — замеренные 1.15-1.18. Гейт установившегося режима
        // loadF+loadR = 1.0±0.03 требует chainPull=0 до честной модели
        // линка (этап 11)
        public double chainPull = 0.0;
        // Предел силы подвески на раму, Н (прежний FMAX·1.6).
        // fix-2 (задача 6/jump): 48000→120000. КлампForceMax — часть
        // обоснования недостижимости rebound≤0.2 в fix-1: при 48 кН/колесо
        // минимальный остановочный путь ~0.17 м → отскок ≥0.5 м даже с
        // бесконечным демпфером. 120 кН > пика пружины с прогрессией на
        // полном ходу (12000·0.65·(1+2.05)≈24 кН + отбойник 24 кН +
        // демпфер) — кламп перестаёт резать честную реакцию, отскок
        // гасится демпфером посадки (landDampT), а не клампом
        public double suspForceMax = 120000;
        // ---- двигатель ----
        // с этапа 4б поле не читается (moment path идёт через EngineModel):
        // пик момента — из torqueCurve4T/2T, отсечка — limiterRpm, передачи —
        // gearRatios·primaryRatio·finalRatio. Поля оставлены для старых конфигов
        public double tpeak = 48;          // TPEAK: пик момента двигателя, Н·м (не используется с 4б)
        public double rlm = 10500;         // RLM: отсечка оборотов (не используется с 4б)
        public double vmax = 26;           // VMAX: м/с (не используется с 4б)
        public double[] gears = new double[] { 24, 18.5, 14.6, 11.8, 10.6, 9.8 }; // (не используется с 4б)
        // ---- двигатель: модель (этап 4б, ТЗ §11, каталог Engine/) ----
        // Дефолты подобраны так, чтобы t20/brakeDist/vCut остались в пределах
        // гейтов ±1.0 от baseline 4а (t20=4.261 с, brakeDist=8.796 м,
        // vCut=22.882 м/с): кривые — сэмпл-точки baseline TorqueAt (отклонение
        // интерполяции ≤~1 Н·м ≈ 3% момента), pumpTorque=5 — уровень
        // baseline-члена engine braking (TorqueAt·0.30·(1−throttle)·taper, пик
        // ~7 Н·м) с запасом на coastDrag-доминирование торможения, shiftTime=0.05
        // — краткое прерывание (quickshifter 30-50 мс), не ломающее t20/vCut
        // (0.15 с стоило бы ~0.5-1.0 м/с на каждом переключении).
        public double engineInertia = 0.05;   // момент инерции коленвала, кг·м² (маховик+диск эндуро; только ОДУ свободного хода — I_e·G² в STICK добавил бы ~235-565 кг приведённой массы, t20-гейт)
        public double idleRpm = 900;          // холостые, об/мин (baseline пол rpm=max(900, wheelRpm·G))
        public double limiterRpm = 10500;     // отсечка, об/мин (baseline RLM; срез ×0.2)
        public int engineProfile = 1;         // профиль: 0=2T, 1=4T (дефолт — baseline TorqueAt ≈ 4T)
        // Моментные кривые (rpm, Н·м) — линейная интерполяция, за концами
        // значение на конце. 4T: сэмпл-точки baseline TorqueAt(rpm) с 1а/3а
        // (TorqueAt(800)=29.76 … пик 48 при 5000 … 29.76 на 10500);
        // 2T: более острый/powerband с более высокими низами (характер 2T)
        public TorquePoint[] torqueCurve4T = new TorquePoint[] {
            new TorquePoint(800, 29.76), new TorquePoint(2000, 33.4),
            new TorquePoint(3500, 42.7), new TorquePoint(5000, 48),
            new TorquePoint(6500, 44.7), new TorquePoint(8000, 37.6),
            new TorquePoint(9500, 31.3), new TorquePoint(10500, 29.76) };
        public TorquePoint[] torqueCurve2T = new TorquePoint[] {
            new TorquePoint(1500, 40), new TorquePoint(3000, 52),
            new TorquePoint(4500, 55), new TorquePoint(6000, 54),
            new TorquePoint(7500, 48), new TorquePoint(9000, 38),
            new TorquePoint(10000, 30) };
        public double frictionCoeff = 0.10;   // внутренние потери: T_fric = −coef·(0.5+4.5·rpm/1e4), Н·м
        public double pumpTorque = 5.0;       // насосные потери при закрытом дросселе (engine braking, §12), Н·м
        public double idleGain = 30;          // регулятор холостых: пропорциональный коэффициент, Н·м/(рад/с)
        public double idleMaxTorque = 30;     // насыщение регулятора холостых, Н·м
        // Передачи: G = primaryRatio·gearRatios[gear]·finalRatio. Дефолты
        // воспроизводят baseline gears {24, 18.5, 14.6, 11.8, 10.6, 9.8} с
        // точностью ≤0.02%: 2.0·{4.0, 3.083, 2.433, 1.967, 1.767, 1.633}·3.0
        public double[] gearRatios = new double[] { 4.0, 3.083, 2.433, 1.967, 1.767, 1.633 };
        public double primaryRatio = 2.0;     // первичная передача (вал сцепления → КПП)
        public double finalRatio = 3.0;       // главная пара (вал → заднее колесо)
        public double shiftTime = 0.05;       // время переключения (прерывание момента), с
        public double shiftLockout = 0.4;     // блокировка автоматики КПП после переключения, с
                                              // (fix-1 P0 3.4: дребезг 1↔6 на старте — после
                                              // upshift обороты барабана завышены буксовкой и
                                              // проседают на прерывании; без блокировки автоматика
                                              // тут же сбрасывает передачу. Ручной канал не тронут)
        public double clutchCapacity = 45;    // ёмкость сцепления: предел T_c при проскальзывании, Н·м
        public double engineReactionGain = 1.0; // реактивный момент на раму (§11.1): −tNet·gain, Н·м
        public int diagLog = 0;               // 0 — DIAG/RAYF/MISS-логи лучей подвески скрыты
                                              // (fix-1 P2: спам 11-138 строк/сценарий раз в 0.5 с);
                                              // 1 — печать как прежде
        // ---- ABS (этап 4б, §12) ----
        // Простая модуляция тормозного момента от блокировки (использует κ
        // ПРЕДЫДУЩЕГО шага — bang-bang на 100 Гц); ПРЕДВАРИТЕЛЬНО, полноценный
        // контур — на этапе 11. При absOn=1 и κ < −absSlipTarget момент оси
        // снижается до absRelease-доли, пока κ > −absRelease
        // fix-2 (задача 5): absOn=1 по умолчанию — без модуляции перед
        // блокировался на КАЖДОМ торможении (brk=4400: момент переда
        // 2640 Н·м = 7540 Н против предела сцепления ~950 Н; lockupF=1
        // lockupR=1 на каждом brake-прогоне)..brk снижен до момента,
        // соразмерного пределу шины (см. ниже), absRelease — до доли,
        // при которой освобождённое колесо действительно раскручивается
        public int absOn = 1;                 // 0 — выкл, 1 — вкл (fix-2)
        public double absSlipTarget = 0.12;   // целевое скольжение κ (порог срабатывания)
        public double absRelease = 0.15;      // доля момента после освобождения (abs-release)
        // ---- тормоз ----
        // fix-2 (задача 5): brk 4400→2200 Н. Момент переда 2200·0.6=1320 Н·м
        // = 3770 Н — в 4× выше предела сцепления (~950 Н): ABS модулирует;
        // после освобождения (×0.15) 566 Н·м = 1616 Н — колесо раскручивается.
        // Тормозной путь — физический показатель: ~28-35 м с 23.5 м/с при
        // 0.8-1.0g (прежние 8.7 м ≈ 3.1g — блокировка с пол-сила-после-пика)
        public double brk = 2200;          // BRK: тормоз, Н (сумма перед+зад)
        public double brakeFront = 0.6;    // распределение 60/40 перед/зад
        public double brakeRear = 0.4;
        // fix-2 (задача 5): поле введено заново — кламп тормозного момента
        // ёмкостью передачи шины (VmxVehicle tCapF/tCapR). 0.85: при 0.95
        // перед блокировался на завершении торможения (lockupF@2.1 м/с —
        // запаса на динамическую разгрузку колеса не хватало)
        public double brakeGripCap = 0.85; // доля ёмкости сцепления при торможении (capF/capR)
        public double brakeLockup = 0.75;  // заблокированное колесо скользит на 75% предела (без ABS)
        // ---- колёса (этап 3а: независимая динамика колёс, ТЗ §5 Wheels/) ----
        // Радиусы — для уравнения вращения колеса (WheelDynamics); путь
        // двигателя (rpm/engF) по-прежнему читает wheelR выше. Дефолты равны.
        public double radiusF = 0.35;      // радиус переднего колеса, м
        public double radiusR = 0.35;      // радиус заднего колеса, м
        // Масса колеса в сборе (обод+шина+диск) — preliminary; в динамике
        // инерция задаётся напрямую inertiaF/R, масса — для оценок и
        // телеметрии. Enduro wheel ~8-10 кг.
        public double wheelMassF = 8.0;    // масса переднего колеса, кг
        public double wheelMassR = 10.0;   // масса заднего колеса, кг
        // Момент инерции колеса: I ≈ 0.55·m·r² (полый диск+обод) —
        // ПРЕДВАРИТЕЛЬНО, калибровать на этапе 11.
        // F: 0.55·8·0.35² = 0.539; R: 0.55·10·0.35² = 0.674
        public double inertiaF = 0.539;    // момент инерции переднего колеса, кг·м²
        public double inertiaR = 0.674;    // момент инерции заднего колеса, кг·м²
        // Сопротивление качению (коэффициент crr): T_roll = crr·N·r.
        // Мотошина по асфальту ~0.015; по грунту выше — preliminary.
        public double rollResF = 0.015;    // сопротивление качению, перед
        public double rollResR = 0.015;    // сопротивление качению, зад
        // ---- шины (этап 3б, ТЗ §6, каталог Tires/) ----
        // Нелинейная модель: F = D·sin(C·atan(B·s − E·(B·s − atan(B·s)))),
        // D = μ(Fz)·Fz, μ(Fz) = μ0·(Fz0/(Fz0+Ks·Fz))^N (load sensitivity —
        // μ падает с перегрузкой), пол после пика Floor·D (кинетическое
        // трение), релаксация σ. Дефолты подобраны так, чтобы t20/brakeDist/
        // vCut остались в пределах гейтов ±1.0 от baseline 3а:
        // baseline 3а ограничивал силы ОДНИМИ скалярами от ПОЛНОЙ массы
        // (тяга: grip·m·g·boost(≤1.25); тормоз: brakeGripCap·grip·m·g ≈
        // 0.64·m·g), а модель μ·Fz_оси на тех же моментах даёт на 35-45%
        // меньше — воспроизведение baseline-пределов по осям требует
        // РАЗНЫХ μ0: зад μ0=2.45 (тяга: пол-сила на старте ≈ 1.7 кН —
        // прежние 1.5 кН + перенос веса), перед μ0=0.7 (тормозной скаляр:
        // блок-сила переда ≈ 0.46 кН). Floor=0.55 — пол после пика
        // согласован с этими уровнями (иначе блокировка/буксовка уводят
        // vCut/brakeDist мимо гейтов).
        // MuLat0=1.44 = MU_LAT[grunt]·1.8 — прежний боковой предел
        // (maxLat = MU_LAT·Fz·1.8); By=8 — наклон боковой кривой ≈ прежнего
        // демпфера LATK на скорости 12-15 м/с.
        // B (продольная, асимметрия перед/зад — по гейтам):
        // зад 40 — равновесие установившегося разгона (δ≈0.26 м/с при
        // κ≈0.011, v≈23) должно лежать В линейной зоне кривой, чтобы кап не
        // срабатывал: при B=30 кап срабатывает на каждом шаге и δ колеблется
        // 0.24↔0.6 (период-2 цикл вокруг равновесия, гейт rollDelta≤0.5 даёт
        // 0.599); при B=17 — 0.24↔1.3 (1.27). При B=40 rollDelta=0.237 ≈
        // baseline 0.254. Перед 30 — более пологий претормозной транзит
        // переда: brakeDist=10.17 (гейт ≥9.87); при B=40 на обеих осях
        // brakeDist=9.77 < 9.87. Реальные шины мягче (B~5-15), но baseline
        // 3а по сути имел жёсткость STIFF=10000 Н/(м/с) — B подобран под
        // воспроизведение её установившегося проскальзывания.
        // fix-2 (задача 4): B 30/40→10 — физический диапазон жёсткости
        // motoshiny (5-15): пик кривой при B=10, C=1.9, E=0.9 лежит на
        // κ≈0.10-0.12 — в зоне ABS-модуляции; прежние 30/40 подобраны под
        // воспроизведение жёсткости STIFF=10000 baseline 3а, а не физики
        public double tireBF = 10;         // продольная жёсткость B, перед
        public double tireBYF = 8.0;       // боковая жёсткость B, перед
        public double tireCF = 1.9;        // форма C, перед
        public double tireEF = 0.9;        // кривизна E, перед
        // fix-2 (задача 4): μ0 перед/зад = 1.0/1.0 — физический диапазон
        // для грунта 0.8-1.2; асимметрия 0.7/2.45 (3.5×) была «под гейт»
        // воспроизвести baseline-скаляры. Load sensitivity (Ks/N/Fz0)
        // даст ~0.90 на Fz≈1000 Н — нижняя граница диапазона
        public double tireMuF = 1.0;      // пиковый продольный μ0, перед
        public double tireMuLatF = 1.44;   // пиковый боковой μ0, перед
        public double tireKsF = 0.2;       // load sensitivity: коэффициент, перед
        public double tireNF = 0.5;        // load sensitivity: показатель, перед
        public double tireSigF = 0.15;     // длина релаксации σ, м, перед
        public double tireFloorF = 0.55;    // пол после пика (кинетическое трение), перед
        public double tireBR = 10;         // продольная жёсткость B, зад (fix-2: 40→10)
        public double tireBYR = 8.0;       // боковая жёсткость B, зад
        public double tireCR = 1.9;        // форма C, зад
        public double tireER = 0.9;        // кривизна E, зад
        public double tireMuR = 1.0;       // пиковый продольный μ0, зад (fix-2: 2.45→1.0)
        public double tireMuLatR = 1.44;   // пиковый боковой μ0, зад
        public double tireKsR = 0.2;       // load sensitivity: коэффициент, зад
        public double tireNR = 0.5;        // load sensitivity: показатель, зад
        public double tireSigR = 0.15;     // длина релаксации σ, м, зад
        public double tireFloorR = 0.55;    // пол после пика, зад
        public double tireFz0 = 900;       // номинальная нормальная нагрузка (отсчёт load sensitivity), Н
        public double tireSteerMax = 0.25; // угол поворота переднего колеса на полном руле, рад
        // brakeLockup (выше) с 3б не используется: предел продольной силы
        // даёт кривая шины; поле оставлено для старых конфигов. brakeGripCap
        // снова используется — fix-2 задача 5 (кламп тормозного момента)
        // ---- рулевой механизм (этап 4а, ТЗ §9, каталог Steering/) ----
        // Угол поворота переднего колеса δ — состояние рулевого механизма
        // (SteeringSystem): I·δ̈ = M_rider + M_tire + M_damp − M_friction.
        // Курс рига НЕ контурируется целевой ω: рыскание возникает из боковых
        // сил шин через геометрию рулевого узла (points of application —
        // VmxVehicle), M_tire — caster-реакция через trail.
        // Геометрия рулевого узла:
        public double steerRake = 0.47;    // наклон колонки от вертикали, рад (~27° — эндуро)
        public double steerOffset = 0.03;  // вынос triple clamp (ось узла → ось колеса), м
        // trail = (R·sin σ − c)/cos σ — вычисляется (SteeringGeometry), не настраивается
        // Инерция и трение рулевого узла (вилка+руль+переднее колесо в
        // подвеске поворота). I=0.4 кг·м² — калибровка lab 4а: при I=0.08
        // caster-момент шины при насыщении (±138 Н·m при fyF≈1085 Н) не
        // преодолевается серво с пределом 150 Н·m и разгоняет предельный
        // цикл ~50 Гц (δ̇ ±25 рад/с). С I=0.4 и steerAssistLimit=400 серво
        // на скорости давит >138 Н·m и система находит равновесие
        // (corner/weave/surfaces PASS; в повороте mRider≈+36 = mTire≈−35 Н·m).
        public double steerInertia = 0.4;     // момент инерции рулевого механизма, кг·м²
        // fix-3 (играбельность «шатается/падает»): замер lab=stab — меандр
        // ±0.8 @1.2 Hz на 8 м/с даёт peakYaw 2.97 rad/s при кинематическом
        // установившемся ~1.5 и rollLo 47.9° (sinus ±0.35 @0.6 Hz: 0.93/24.5) —
        // рыскание неддемпфировано (ζ=(assistVel+damp)/(2·√(gain·I))=0.40),
        // δ перелетает команду, риг щёлкает влево-вправо. Демпферы 6→10 и
        // assistVel 9→15 → ζ≈0.66; УСТАНОВИВШИЙСЯ угол не меняется (позиционный
        // gain 900 и limit не тронуты) — corner aLat и полный доворот против
        // caster-момента шины сохраняются
        public double steerDamping = 10.0;    // вязкое демпфирование руля, Н·м·с/рад
        public double steerFriction = 1.5;    // кулоновское трение рулевого узла, Н·м
        // Ассист райдера (M_rider): позиционный сервопривод рук с мягким
        // насыщением limit·tanh(M/limit) и assist-кривой по скорости
        // limit(v) = steerAssistLimit/(1+steerAssistSpeedK·|v|) — на скорости
        // руки давят слабее. Насыщение делает ассист НЕ бесконечным: при
        // большом возмущении момент упирается в предел (гейт 4в).
        // steerAssistLimit=400 Н·m (v=0): limit(18 м/с)=400/(1+0.03·18)≈259
        // Н·m > caster-момент шины 138 Н·m — иначе предельный цикл руля
        // (см. steerInertia). При gain=250, I=0.4 δ следует за командой за
        // ~0.1 с; установившийся поворот держится моментом шины (fyF·trail),
        // серво лишь центрирует руль.
        // fix-2 (задача 4): gain 250→900, limit 400→600. При gain=250 серво
        // на 18 м/с давит ~34 Н·м при команде 0.6 — caster-момент шины
        // (trail·fyF·cosσ·cos rake ≈ 0.115·fyF, при fyF≈300 Н уже 34 Н·м)
        // уравновешивал руль на δ=0.012 радиана: aLat 2.7 м/с² (0.28g) при
        // пределе шины ~1.3g. С gain=900 серво при ошибке 0.14 рад даёт
        // ~126 Н·м (насыщение limit(18)=600/1.54≈390) — держит полный доворот
        // против caster; aLat ограничен уже сцеплением шин (цель 0.6-0.8g)
        public double steerAssistGain = 900;     // сервопривод рук: Н·м/рад ошибки
        public double steerAssistVel = 15.0;     // демпфирование серво: Н·м·с/рад (fix-3, см. steerDamping)
        public double steerAssistLimit = 600;    // предел момента рук при v=0, Н·м
        public double steerAssistSpeedK = 0.03;  // кривая предела: 1/(1+K·|v|)
        // R2-2 (план §9 эт.B): компенсация тормозного caster в серво рук.
        // Под торможением развесовка гонит нагрузку на перед (loadF до клампа
        // 0.85), fyF и caster-момент 0.115·fyF растут (замер corner combined:
        // fyF −768→−1398 Н → caster ≈ −160 Н·м), а серво рук 900·(δTarget−δ)
        // даёт 100-190 Н·м при ошибке 0.11-0.22 рад — слабее caster, δ
        // переворачивается ПРОТИВ поворота (+0.038 → −0.066 → +0.003), αF до
        // −1.36 рад, петля «переворот → снос → fyF ещё больше». Физика: райдер
        // под торможением напрягает руки, загруженный перед руль не переворачивает.
        // Компенсация — противомомент comp·mTire (доля caster-momента, которую
        // держат руки); суммарное возмущение рулевой оси (1−comp)·mTire.
        // comp=0 — компенсация выкл (A/B для гейта знака δ в lab corner).
        public double steerCasterComp = 0.7;     // доля caster-момента, компенсируемая серво под торможением, 0..0.95
        // ---- райдер (этап 4а, ТЗ §10/§16, каталог Rider/) ----
        // Масса райдера УЖЕ внутри mass (185 кг); модель перераспределяет COM
        // (RiderMass). Пределы — смещения суммарного COM (калиброванная
        // эквивалентность: так же работал baseline wShift·0.08).
        public double riderMass = 85;        // масса райдера, кг (часть общей массы)
        public double riderLatLimit = 0.10;  // боковое смещение COM на полном Q/E, м
        public double riderFBLimit = 0.08;   // продольное смещение COM (wShift), м (= baseline)
        public double riderMoveRate = 6.0;   // скорость смещения канала, 1/s (= темп baseline wShift)
        public double riderAccelLimit = 30.0;// ускорение смещения канала, 1/s²
        public double riderStandRise = 0.06; // подъём COM при вставании (вход Stand), м
        // Активный баланс (RiderBalance): момент против скорости крена и
        // сноса, насыщение balanceLimit — ограниченный райдер-ассист, не
        // бесконечный стабилизатор. Дефолт: balanceGain=200 Н·м на рад/с
        // ошибки крена+сноса; при возмущении момент насыщается на balanceLimit.
        public double balanceGain = 0.0;     // активный баланс, Н·м на (рад/с + 2·снос).
                                              // fix-2 (задача 3): выключен по умолчанию —
                                              // крен возникает из боковых сил шин в точках
                                              // контакта и держится серво уставки крена
                                              // (leanHold*); 200 — прежнее значение для A/B
        public double balanceLimit = 900;    // предел активного баланса, Н·м
        // Демпфирование крена/тангажа в ВОЗДУХЕ (RiderBalance.AirTorque) —
        // отдельно от balanceGain: при balanceGain=0 (fix-2) воздушная
        // стабилизация под приземление (гейт jump airPitch/airRoll ≤35°)
        // должна остаться. Дефолт 200 = прежнее значение balanceGain
        public double airDampGain = 200;
        // Удержание ориентации в воздухе (fix-2 задача 6, RiderBalance.AirTorque):
        // момент на рад ошибки тангажа/крена к нормали, Н·м/рад. Слабое —
        // каналы трюков (airPitch=60 при lean=1) сильнее: 0.24 рад ошибки →
        // 60 Н·м = канал трюка. Назначение: выравнивание рига под приземление
        // (гейт jump landAlign ≥ cos20°)
        public double airAttGain = 250;
        // Серво уставки крена (fix-2 задача 3, RiderBalance): райдер держит
        // установившийся крен atan(aLat/g). Боковая сила в пятне контакта
        // (плечо COM→земля ~0.35 м) кренит риг сама; серво удерживает
        // установившееся значение и демпфирует скорость крена.
        // fix-2 (задача 3): полномочия подняты. Замеры: gain=2000/limit=1200 —
        // серво в клампе (−978 Н·м) на 12°; gain=6000 — равновесие на 23°;
        // gain=20000 при τ=0.1 — неустойчивость петли крен→руль(caster)→aLat→
        // уставка (перекрут: aLat 22.7 м/с², steerAngle 0.111). Компромисс:
        // EMA уставки τ=0.25 с (RiderBalance leanSm) + gain=20000 — петля
        // замедлена; при gain=12000/τ=0.25 равновесие −29° против уставки
        // −36° (разрыв 7° > 5° гейта); контр-момент ≈2.9 кН·м/рад → при
        // 20000 разрыв ≈4.6°. I_крена=39: ω_n≈22.6 рад/с (ω_n·dt=0.23),
        // damp=4000 → ζ≈1.43
        public double leanHoldGain = 20000;  // момент на рад ошибки крена, Н·м
        public double leanHoldDamp = 4000;   // момент на рад/с крена, Н·м·с
        public double leanHoldLimit = 7000;  // предел момента уставки крена, Н·м
        // Компенсатор нормали (переходный): контуры крена/тангажа к нормали
        // террейна baseline (ниже) умножаются на эту долю — «сколько нормали
        // держит райдер». 0 — контуры выключены (чистая физика шин+баланс);
        // 1 — прежнее поведение baseline 3в. Дефолт 1.0 (калибровка lab 4а):
        // при 0.35 байк кувыркается в кочках на подлёте к рампе (jump airT
        // 0.13 < гейт 0.25 с); при 1.0 компенсатор держит риг как baseline
        // (jump airT 0.88, whoops σ=0.028, surfaces 0 крашей). Момент
        // ограничен rollTmax — остаточный держатель до перехода на чистый
        // активный баланс (этап 4в).
        // fix-2 (задача 3): выключен по умолчанию (0) — крен из динамики
        // шин + серво уставки крена (leanHold*); 1.0 — прежнее значение
        // для A/B. ВНИМАНИЕ: множитель только крена; тангаж-контур имеет
        // собственный pitchContourGain (иначе выключение крена гасило бы
        // pitch PD, оставленный fix-1).
        public double rollContourGain = 0.0;
        // Доля тангаж-контура к плоскости склона (pitchK/pitchD — fix-1 P0):
        // отдельно от rollContourGain, чтобы выключить крен-контур (fix-2)
        // и не потерять pitch PD. Дефолт 1.0 — прежнее поведение
        public double pitchContourGain = 1.0;
        // Анти-флип (VmxVehicle): слерп к нормали при наклоне >55° —
        // ограниченное config-driven действие райдера; множитель скорости
        public double antiFlipGain = 1.0;    // скорость слерпа анти-флипа, ×
        // Курга-костыль whTorque (VmxVehicle): фиктивный момент на b.whAng
        // (газ 0.5+1.5·climb+..., тормоз −0.6) поверх реальной физики.
        // fix-2 (задача 2): 0 по умолчанию — выключен; тангаж рига (клевок
        // под тормозом, разгрузка переда, курга в подъёме) возникает из
        // сил в точках контакта (плечо COM→земля ~0.35 м) + реакция
        // двигателя. 1.0 — прежнее значение для A/B (дриль 8-10 VmxDrill
        // читают b.whAng — при 0 они не срабатывают)
        public double whieGain = 0.0;
        // Rigidbody.angularDamping — angDamp (ниже); maxAngularVelocity:
        public double maxAngVel = 14;        // предел угловой скорости рига, рад/с
        // Гироскопика (ТЗ §16): реактивные моменты от вращения колёс
        // (H=I·ω) при рыскании/крене рига — к раме (SteeringDynamics.ApplyGyro).
        // Гейт 4а: gyroOn=0 не ломает lab; влияние измеримо (gyroTorque).
        public int gyroOn = 1;               // 1 — моменты прикладываются, 0 — выключены
        public double gyroGain = 1.0;        // масштаб моментов (калибровка)
        // Контур крена рига (компенсатор нормали, выше): риг с лучами по
        // осевой линии нейтрален по крену — без контура ехал лёжа на
        // анти-флипе (smoke 177). I_крена = 39, 2.5 Гц, критическое
        // демпфирование. С 4а момент ограничен rollTmax и умножается на
        // rollContourGain (RiderBalance)
        public double rollK = 9600;        // момент на рад крена от нормали, Н·м
        public double rollD = 1250;        // момент на рад/с крена, Н·м·с
        public double rollTmax = 6000;     // предел момента крена, Н·м
        // контур тангажа: ось x: I=14, 2·I·ω при K=9600
        public double pitchK = 9600;       // момент на рад от плоскости склона, Н·м
        public double pitchD = 740;        // момент на рад/с тангажа, Н·м·с (критическое затухание)
        public double pitchTmax = 6000;
        // ---- в воздухе (трюки и физический доворот) ----
        public double airPitch = 60;       // тангаж в воздухе, Н·м
        public double airRoll = 45;        // крен в воздухе (вип), Н·м
        public double airYaw = 25;         // рыскание в воздухе: физический доворот курсом
        public double wbase = 0.74;        // WBASE: полу-база 1.48 м: эндуро 1.45-1.50 (ТЗ)
        // ---- вода (Т2) ----
        public double buoyK = 2.2;         // BUOY_K: доля mg выталкивающей силы на полной загрузке
        public double buoyH = 1.2;         // BUOY_H: глубина, при которой сила достигает предела, м
        public double paddleN = 300;       // PADDLE_N: тяга гребка под водой, Н
        public double waterDamp = 1.2;     // WATER_DAMP: линейное затухание скорости в воде, 1/с
        public double waterDragAdd = 0.35; // надбавка сопротивления в воде
        // ---- сопротивления (fix-2: аэро вместо линейного k·v) ----
        // Аэродинамическое сопротивление F = 0.5·ρ·CdA·v². Поле airDrag =
        // 0.5·ρ·CdA, кг/м (ρ=1.225, CdA≈0.65 м² байк+райдер → ≈0.40):
        // на 20 м/с ≈ 160 Н ≈ 0.86 м/с². Топ-скорость ограничивается тягой/
        // передаточным/отсечкой (6-я передача при limiterRpm ≈ 39 м/с),
        // а не линейным клампом. Сопротивление качению остаётся по-колёсное
        // (WheelDynamics crr·N·r; terrRollRes — по типу поверхности:
        // вода/грязь отдельно). coastDrag/SURF_DRAG·DRAGK вытеснены:
        // линейный выбег гасил 21.5 м/с² на 20 м/с (замер fix-1) против
        // физических ~1 м/с². Поле coastDrag оставлено для старых конфигов,
        // в формуле больше не читается.
        public double airDrag = 0.40;      // 0.5·ρ·CdA, кг/м (аэро, fix-2)
        public double coastDrag = 1.3;     // (с fix-2 не используется — архив)
        public double roughDrag = 0.10;    // надбавка сопротивления на ритме камней
        public double angDamp = 1.5;       // Rigidbody.angularDamping: угловое «сопротивление воздуха»
        // ---- масса/ЦМ ----
        public double mass = 185;          // масса байка+райдера, кг (ТЗ 170-200)
        // fix-2 (задача 2): −0.52→−0.42. Силам в точках контакта (pF/pR,
        // 0.87 ниже центра) плечо до ЦМ = 0.87+comY; при −0.52 оно 0.35 м и
        // клевок под торможением 0.9g давал dive 1.1 см — при цели 8-15 см.
        // COM 0.45 м над землёй (плечо 0.45) + жёсткость пружин 12000 (ниже)
        // дают динамический клевок ~3.5 см + статический sag ~6.8 см ≈ 10 см.
        // ЦМ по-прежнему ниже оси колёс (крутящий момент газа риг не
        // запрокидывает — курга из реакции двигателя не перевернётся)
        public double comY = -0.42;
        // ---- грунт (этап 4в, ТЗ §13, каталог Terrain/) ----
        // Физические свойства классов поверхностей в конфиге (больше не
        // дублируются из World.SURF_*). Порядок индексов: GRASS SAND ROCK MUD
        // DIRT WATER SNOW LOOSE. Дефолты — величины, которые выводил
        // TireSurface (этап 3б) из World.SURF_GRIP/SURF_DRAG/MU_LAT: поведение
        // не меняется, пока конфиг не отредактирован. Чтение — TerrainMaterial
        // (горячий цикл: только индексация массивов текущего DTO).
        // μ-масштаб продольный (замена SURF_GRIP[i]/SURF_GRIP[DIRT])
        public double[] terrMu = new double[] { 0.9444, 0.7778, 1.0556, 0.6444, 1.0, 0.3333, 0.6667, 0.6889 };
        // μ-масштаб боковой (замена MU_LAT[i]/MU_LAT[DIRT])
        public double[] terrMuLat = new double[] { 0.9375, 0.75, 1.125, 0.5625, 1.0, 0.3125, 0.5625, 0.625 };
        // жёсткость шины (замена clamp(1.25−SURF_DRAG[i], 0.45, 1.15))
        public double[] terrStiff = new double[] { 1.0, 0.83, 1.03, 0.75, 0.90, 0.45, 0.87, 0.70 };
        // добавка сопротивления качению на поверхности (складывается с
        // rollResF/rollResR), безразмерная. Baseline 4б: твёрдые (трава/камень/
        // грунт) — 0 (baseline не меняется); песок/грязь/рыхлый/снег —
        // сопротивление (§13: песок/грязь отличаются от hard pack)
        public double[] terrRollRes = new double[] { 0, 0.03, 0, 0.06, 0, 0.30, 0.02, 0.08 };
        // деформативность 0..1 (насколько колесо режет грунт) и предельная
        // глубина колеи (sinkage), м. Baseline 4б: колеи на твёрдых слабые
        // (трава 0.05, грунт 0.08) — существующие прогоны не ломаются;
        // рыхлый (полоса lab) — 1.0
        public double[] terrDeform = new double[] { 0.05, 0.35, 0, 0.45, 0.08, 0, 0.20, 1.0 };
        public double[] terrSink = new double[] { 0.02, 0.12, 0, 0.15, 0.03, 0, 0.10, 0.25 };
        // динамика деформации: terrRate — м/с при полной нагрузке·деформативности
        // (накопление cut = terrRate·deform·loadFrac·dt, кламп terrSink).
        // 0.05: рыхлый (deform 1.0) при 6-8 м/с режет ~1 см колеи за проход —
        // накопление измеримо за 3 прохода (лаборатория ruts); baseline 4б
        // защищён низкой деформативностью твёрдых (трава 0.05/грунт 0.08 →
        // 0.1-3 мм на существующих прогонах) и terrRollRes=0 на них;
        // terrBerm — доля вытесненного объёма в бермы по бокам (0..1);
        // terrRecover — восстановление колеи, м/с (0 — выкл, дефолт);
        // terrRutDrag — сопротивление в колее: коэффициент drag на метр глубины
        // (rollResAdd += terrRutDrag·depth·0.5, dragAdd += terrRutDrag·depth)
        public double terrRate = 0.05;
        public double terrBerm = 0.35;
        public double terrRecover = 0.0;
        public double terrRutDrag = 2.0;
        // влажность (§13.3, ПРЕДВАРИТЕЛЬНО): wetMuFactor — снижение μ на
        // MUD/SAND/LOOSE при влажности=1; wetDeformFactor — рост деформативности
        // при влажности=1 (все деформируемые); wetWaterProx — вес близости воды
        // в поле влажности; wetNoise — амплитуда конфигурационного шума;
        // wetnessOverride — −1 поле, 0 сухо, 1 мокро (A/B-тест §13)
        public double wetMuFactor = 0.30;
        public double wetDeformFactor = 0.5;
        public double wetWaterProx = 0.5;
        public double wetNoise = 0.12;
        public double wetnessOverride = -1;
    }

    public static class VmxConfig
    {
        // текущий набор значений: физика читает каждый шаг; перечитывание
        // атомарно заменяет ссылку целиком — шаг может увидеть старый или
        // новый набор, но не полуслучайное перемешанное состояние
        public static VmxPhysicsDto Cur = new VmxPhysicsDto();
        // активный путь конфиг-файла (для mtime-поллинга и логов)
        public static string PathUsed;
        static DateTime lastMtime = DateTime.MinValue;

        // Загрузка до постройки рига. flagPath — из hash cfg= (может быть
        // null/пусто: тогда persistentDataPath/physics.json, и при первом
        // запуске файл с дефолтами записывается туда).
        public static void Load(string flagPath)
        {
            string path = string.IsNullOrEmpty(flagPath)
                ? Path.Combine(Application.persistentDataPath, "physics.json")
                : flagPath;
            PathUsed = path;
            bool fromFile = false;
            VmxPhysicsDto dto = new VmxPhysicsDto();
            try
            {
                if (File.Exists(path))
                {
                    dto = Parse(File.ReadAllText(path));
                    fromFile = true;
                }
                else if (string.IsNullOrEmpty(flagPath))
                {
                    // первый запуск: записать дефолты, чтобы было что править
                    File.WriteAllText(path, JsonUtility.ToJson(new VmxPhysicsDto(), true));
                    Debug.Log("CONFIG WRITE defaults " + path);
                }
                else
                {
                    Debug.Log("CONFIG WARN " + path + " not found, defaults");
                }
            }
            catch (Exception e)
            {
                Debug.Log("CONFIG WARN parse " + e.Message + ", defaults");
                dto = new VmxPhysicsDto();
                fromFile = false;
            }
            Cur = dto;
            lastMtime = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
            Debug.Log("CONFIG LOAD " + path + (fromFile ? " file" : " defaults"));
        }

        // mtime-поллинг (вызывается из VmxGame.Update раз в ~1 с): при
        // изменении файла — перечитать и залогировать CONFIG RELOADED.
        // true — конфиг заменён (вызывающий может доустановить на Rigidbody
        // то, что физика каждый шаг не читает: масса/демпфирование).
        public static bool PollReload()
        {
            if (string.IsNullOrEmpty(PathUsed)) return false;
            try
            {
                if (!File.Exists(PathUsed)) return false;
                DateTime mt = File.GetLastWriteTimeUtc(PathUsed);
                if (mt == lastMtime) return false;
                lastMtime = mt;
                Cur = Parse(File.ReadAllText(PathUsed));
                Debug.Log("CONFIG RELOADED " + PathUsed);
                return true;
            }
            catch (Exception e)
            {
                Debug.Log("CONFIG WARN reload " + e.Message);
                return false;
            }
        }

        // Сброс статического состояния при входе в Play (Enter Play Mode
        // Options, Domain Reload off): статика домен переживает. Вызывается
        // из VmxHooks (SubsystemRegistration), этап 2 ТЗ §28.5.
        public static void Reset()
        {
            Cur = new VmxPhysicsDto();
            PathUsed = null;
            lastMtime = DateTime.MinValue;
        }

        static VmxPhysicsDto Parse(string json)
        {
            VmxPhysicsDto p = JsonUtility.FromJson<VmxPhysicsDto>(json);
            if (p == null) throw new Exception("empty json");
            return Validate(p);
        }

        // Валидатор: NaN/Infinity и явные диапазоны. Нарушившее поле —
        // CONFIG WARN <field> <reason> и дефолт; остальное остаётся из файла.
        static VmxPhysicsDto Validate(VmxPhysicsDto d)
        {
            VmxPhysicsDto def = new VmxPhysicsDto();
            d.rest       = Chk(d.rest,       "rest",       d.rest,       def.rest,       0.30, 2.00);
            d.originUp   = Chk(d.originUp,   "originUp",   d.originUp,   def.originUp,   0.00, 1.50);
            d.anchor     = Chk(d.anchor,     "anchor",     d.anchor,     def.anchor,     0.00, 1.50);
            d.restGap    = Chk(d.restGap,    "restGap",    d.restGap,    def.restGap,    0.50, 3.00);
            d.raylen     = Chk(d.raylen,     "raylen",     d.raylen,     def.raylen,     0.50, 8.00);
            d.gmarg      = Chk(d.gmarg,      "gmarg",      d.gmarg,      def.gmarg,      0.05, 1.50);
            // подвеска (этап 3в)
            d.suspSpringF    = Chk(d.suspSpringF,    "suspSpringF",    d.suspSpringF,    def.suspSpringF,    100,  200000);
            d.suspProgF      = Chk(d.suspProgF,      "suspProgF",      d.suspProgF,      def.suspProgF,      0,    10);
            d.suspPreloadF   = Chk(d.suspPreloadF,   "suspPreloadF",   d.suspPreloadF,   def.suspPreloadF,   0,    20000);
            d.suspCompDampF  = Chk(d.suspCompDampF,  "suspCompDampF",  d.suspCompDampF,  def.suspCompDampF,  10,   50000);
            d.suspRebDampF   = Chk(d.suspRebDampF,   "suspRebDampF",   d.suspRebDampF,   def.suspRebDampF,   10,   50000);
            d.suspTravelF    = Chk(d.suspTravelF,    "suspTravelF",    d.suspTravelF,    def.suspTravelF,    0.10, 1.50);
            d.suspBumpstopF  = Chk(d.suspBumpstopF,  "suspBumpstopF",  d.suspBumpstopF,  def.suspBumpstopF,  0,    300000);
            d.suspUnsprungF  = Chk(d.suspUnsprungF,  "suspUnsprungF",  d.suspUnsprungF,  def.suspUnsprungF,  1.0,  60.0);
            d.suspSpringR    = Chk(d.suspSpringR,    "suspSpringR",    d.suspSpringR,    def.suspSpringR,    100,  200000);
            d.suspProgR      = Chk(d.suspProgR,      "suspProgR",      d.suspProgR,      def.suspProgR,      0,    10);
            d.suspPreloadR   = Chk(d.suspPreloadR,   "suspPreloadR",   d.suspPreloadR,   def.suspPreloadR,   0,    20000);
            d.suspCompDampR  = Chk(d.suspCompDampR,  "suspCompDampR",  d.suspCompDampR,  def.suspCompDampR,  10,   50000);
            d.suspRebDampR   = Chk(d.suspRebDampR,   "suspRebDampR",   d.suspRebDampR,   def.suspRebDampR,   10,   50000);
            d.suspTravelR    = Chk(d.suspTravelR,    "suspTravelR",    d.suspTravelR,    def.suspTravelR,    0.10, 1.50);
            d.suspBumpstopR  = Chk(d.suspBumpstopR,  "suspBumpstopR",  d.suspBumpstopR,  def.suspBumpstopR,  0,    300000);
            d.suspUnsprungR  = Chk(d.suspUnsprungR,  "suspUnsprungR",  d.suspUnsprungR,  def.suspUnsprungR,  1.0,  60.0);
            d.suspMotionRatioR = Chk(d.suspMotionRatioR, "suspMotionRatioR", d.suspMotionRatioR, def.suspMotionRatioR, 0.1, 2.0);
            d.suspLinkProgR    = Chk(d.suspLinkProgR,    "suspLinkProgR",    d.suspLinkProgR,    def.suspLinkProgR,    0,  10);
            d.chainPull        = Chk(d.chainPull,        "chainPull",        d.chainPull,        def.chainPull,        0,  2.0);
            d.suspForceMax     = Chk(d.suspForceMax,     "suspForceMax",     d.suspForceMax,     def.suspForceMax,     1000, 300000);
            d.wheelR     = Chk(d.wheelR,     "wheelR",     d.wheelR,     def.wheelR,     0.10, 0.80);
            d.tpeak      = Chk(d.tpeak,      "tpeak",      d.tpeak,      def.tpeak,      5,    500);
            d.rlm        = Chk(d.rlm,        "rlm",        d.rlm,        def.rlm,        3000, 20000);
            d.vmax       = Chk(d.vmax,       "vmax",       d.vmax,       def.vmax,       5,    80);
            d.gears      = ChkGears(d.gears, def.gears);
            // двигатель (этап 4б)
            d.engineInertia    = Chk(d.engineInertia,    "engineInertia",    d.engineInertia,    def.engineInertia,    0.005, 2.0);
            d.idleRpm          = Chk(d.idleRpm,          "idleRpm",          d.idleRpm,          def.idleRpm,          300,   3000);
            d.limiterRpm       = Chk(d.limiterRpm,       "limiterRpm",       d.limiterRpm,       def.limiterRpm,       3000,  20000);
            if (double.IsNaN(d.engineProfile) || d.engineProfile < 0 || d.engineProfile > 1)
            {
                Debug.Log("CONFIG WARN engineProfile " + d.engineProfile + " outside [0;1], default " + def.engineProfile);
                d.engineProfile = def.engineProfile;
            }
            d.torqueCurve4T    = ChkCurve(d.torqueCurve4T, "torqueCurve4T", def.torqueCurve4T);
            d.torqueCurve2T    = ChkCurve(d.torqueCurve2T, "torqueCurve2T", def.torqueCurve2T);
            d.frictionCoeff    = Chk(d.frictionCoeff,    "frictionCoeff",    d.frictionCoeff,    def.frictionCoeff,    0.0, 5.0);
            d.pumpTorque       = Chk(d.pumpTorque,       "pumpTorque",       d.pumpTorque,       def.pumpTorque,       0.0,  50.0);
            d.idleGain         = Chk(d.idleGain,         "idleGain",         d.idleGain,         def.idleGain,         0.0,  500.0);
            d.idleMaxTorque    = Chk(d.idleMaxTorque,    "idleMaxTorque",    d.idleMaxTorque,    def.idleMaxTorque,    0.0,  200.0);
            d.gearRatios       = ChkGearRatios(d.gearRatios, def.gearRatios);
            d.primaryRatio     = Chk(d.primaryRatio,     "primaryRatio",     d.primaryRatio,     def.primaryRatio,     0.5,  10.0);
            d.finalRatio       = Chk(d.finalRatio,       "finalRatio",       d.finalRatio,       def.finalRatio,       1.0,  10.0);
            d.shiftTime        = Chk(d.shiftTime,        "shiftTime",        d.shiftTime,        def.shiftTime,        0.0,  2.0);
            d.shiftLockout     = Chk(d.shiftLockout,     "shiftLockout",     d.shiftLockout,     def.shiftLockout,     0.0,  2.0);
            d.clutchCapacity   = Chk(d.clutchCapacity,   "clutchCapacity",   d.clutchCapacity,   def.clutchCapacity,   10.0, 2000.0);
            if (double.IsNaN(d.diagLog) || d.diagLog < 0 || d.diagLog > 1)
            {
                Debug.Log("CONFIG WARN diagLog " + d.diagLog + " outside [0;1], default " + def.diagLog);
                d.diagLog = def.diagLog;
            }
            d.engineReactionGain = Chk(d.engineReactionGain, "engineReactionGain", d.engineReactionGain, def.engineReactionGain, 0.0, 10.0);
            // ABS (этап 4б)
            if (double.IsNaN(d.absOn) || d.absOn < 0 || d.absOn > 1)
            {
                Debug.Log("CONFIG WARN absOn " + d.absOn + " outside [0;1], default " + def.absOn);
                d.absOn = def.absOn;
            }
            d.absSlipTarget = Chk(d.absSlipTarget, "absSlipTarget", d.absSlipTarget, def.absSlipTarget, 0.01, 0.6);
            d.absRelease    = Chk(d.absRelease,    "absRelease",    d.absRelease,    def.absRelease,    0.0,  1.0);
            d.brk        = Chk(d.brk,        "brk",        d.brk,        def.brk,        100,  50000);
            d.brakeFront = Chk(d.brakeFront, "brakeFront", d.brakeFront, def.brakeFront, 0,    1);
            d.brakeRear  = Chk(d.brakeRear,  "brakeRear",  d.brakeRear,  def.brakeRear,  0,    1);
            d.brakeGripCap = Chk(d.brakeGripCap, "brakeGripCap", d.brakeGripCap, def.brakeGripCap, 0.10, 1.50);
            d.brakeLockup   = Chk(d.brakeLockup,   "brakeLockup",   d.brakeLockup,   def.brakeLockup,   0.10, 1.00);
            // колёса (этап 3а)
            d.radiusF      = Chk(d.radiusF,      "radiusF",      d.radiusF,      def.radiusF,      0.10, 0.80);
            d.radiusR      = Chk(d.radiusR,      "radiusR",      d.radiusR,      def.radiusR,      0.10, 0.80);
            d.wheelMassF   = Chk(d.wheelMassF,   "wheelMassF",   d.wheelMassF,   def.wheelMassF,   1.0,  60.0);
            d.wheelMassR   = Chk(d.wheelMassR,   "wheelMassR",   d.wheelMassR,   def.wheelMassR,   1.0,  60.0);
            d.inertiaF     = Chk(d.inertiaF,     "inertiaF",     d.inertiaF,     def.inertiaF,     0.01, 30.0);
            d.inertiaR     = Chk(d.inertiaR,     "inertiaR",     d.inertiaR,     def.inertiaR,     0.01, 30.0);
            d.rollResF     = Chk(d.rollResF,     "rollResF",     d.rollResF,     def.rollResF,     0.0,  0.20);
            d.rollResR     = Chk(d.rollResR,     "rollResR",     d.rollResR,     def.rollResR,     0.0,  0.20);
            // шины (этап 3б)
            d.tireBF     = Chk(d.tireBF,     "tireBF",     d.tireBF,     def.tireBF,     0.2,  100);
            d.tireBYF    = Chk(d.tireBYF,    "tireBYF",    d.tireBYF,    def.tireBYF,    0.2,  30);
            d.tireCF     = Chk(d.tireCF,     "tireCF",     d.tireCF,     def.tireCF,     0.5,  3.0);
            d.tireEF     = Chk(d.tireEF,     "tireEF",     d.tireEF,     def.tireEF,     0.0,  1.5);
            d.tireMuF    = Chk(d.tireMuF,    "tireMuF",    d.tireMuF,    def.tireMuF,    0.2,  3.0);
            d.tireMuLatF = Chk(d.tireMuLatF, "tireMuLatF", d.tireMuLatF, def.tireMuLatF, 0.2,  4.0);
            d.tireKsF    = Chk(d.tireKsF,    "tireKsF",    d.tireKsF,    def.tireKsF,    0.0,  2.0);
            d.tireNF     = Chk(d.tireNF,     "tireNF",     d.tireNF,     def.tireNF,     0.0,  2.0);
            d.tireSigF   = Chk(d.tireSigF,   "tireSigF",   d.tireSigF,   def.tireSigF,   0.005, 2.0);
            d.tireFloorF = Chk(d.tireFloorF, "tireFloorF", d.tireFloorF, def.tireFloorF, 0.2,  1.0);
            d.tireBR     = Chk(d.tireBR,     "tireBR",     d.tireBR,     def.tireBR,     0.2,  100);
            d.tireBYR    = Chk(d.tireBYR,    "tireBYR",    d.tireBYR,    def.tireBYR,    0.2,  30);
            d.tireCR     = Chk(d.tireCR,     "tireCR",     d.tireCR,     def.tireCR,     0.5,  3.0);
            d.tireER     = Chk(d.tireER,     "tireER",     d.tireER,     def.tireER,     0.0,  1.5);
            d.tireMuR    = Chk(d.tireMuR,    "tireMuR",    d.tireMuR,    def.tireMuR,    0.2,  3.0);
            d.tireMuLatR = Chk(d.tireMuLatR, "tireMuLatR", d.tireMuLatR, def.tireMuLatR, 0.2,  4.0);
            d.tireKsR    = Chk(d.tireKsR,    "tireKsR",    d.tireKsR,    def.tireKsR,    0.0,  2.0);
            d.tireNR     = Chk(d.tireNR,     "tireNR",     d.tireNR,     def.tireNR,     0.0,  2.0);
            d.tireSigR   = Chk(d.tireSigR,   "tireSigR",   d.tireSigR,   def.tireSigR,   0.005, 2.0);
            d.tireFloorR = Chk(d.tireFloorR, "tireFloorR", d.tireFloorR, def.tireFloorR, 0.2,  1.0);
            d.tireFz0    = Chk(d.tireFz0,    "tireFz0",    d.tireFz0,    def.tireFz0,    200,  5000);
            d.tireSteerMax = Chk(d.tireSteerMax, "tireSteerMax", d.tireSteerMax, def.tireSteerMax, 0.0, 1.0);
            // рулевой механизм (этап 4а)
            d.steerRake    = Chk(d.steerRake,    "steerRake",    d.steerRake,    def.steerRake,    0.0,  1.2);
            d.steerOffset  = Chk(d.steerOffset,  "steerOffset",  d.steerOffset,  def.steerOffset,  -0.1, 0.2);
            d.steerInertia = Chk(d.steerInertia, "steerInertia", d.steerInertia, def.steerInertia, 0.01, 5.0);
            d.steerDamping = Chk(d.steerDamping, "steerDamping", d.steerDamping, def.steerDamping, 0.0,  200.0);
            d.steerFriction = Chk(d.steerFriction, "steerFriction", d.steerFriction, def.steerFriction, 0.0, 50.0);
            d.steerAssistGain = Chk(d.steerAssistGain, "steerAssistGain", d.steerAssistGain, def.steerAssistGain, 1.0, 5000.0);
            d.steerAssistVel = Chk(d.steerAssistVel, "steerAssistVel", d.steerAssistVel, def.steerAssistVel, 0.0, 500.0);
            d.steerAssistLimit = Chk(d.steerAssistLimit, "steerAssistLimit", d.steerAssistLimit, def.steerAssistLimit, 1.0, 2000.0);
            d.steerAssistSpeedK = Chk(d.steerAssistSpeedK, "steerAssistSpeedK", d.steerAssistSpeedK, def.steerAssistSpeedK, 0.0, 1.0);
            d.steerCasterComp = Chk(d.steerCasterComp, "steerCasterComp", d.steerCasterComp, def.steerCasterComp, 0.0, 0.95);
            // райдер (этап 4а)
            d.riderMass      = Chk(d.riderMass,      "riderMass",      d.riderMass,      def.riderMass,      20.0, 200.0);
            d.riderLatLimit  = Chk(d.riderLatLimit,  "riderLatLimit",  d.riderLatLimit,  def.riderLatLimit,  0.0,  0.5);
            d.riderFBLimit   = Chk(d.riderFBLimit,   "riderFBLimit",   d.riderFBLimit,   def.riderFBLimit,   0.0,  0.5);
            d.riderMoveRate  = Chk(d.riderMoveRate,  "riderMoveRate",  d.riderMoveRate,  def.riderMoveRate,  0.5,  50.0);
            d.riderAccelLimit = Chk(d.riderAccelLimit, "riderAccelLimit", d.riderAccelLimit, def.riderAccelLimit, 5.0, 500.0);
            d.riderStandRise = Chk(d.riderStandRise, "riderStandRise", d.riderStandRise, def.riderStandRise, 0.0, 0.3);
            d.balanceGain    = Chk(d.balanceGain,    "balanceGain",    d.balanceGain,    def.balanceGain,    0.0,  5000.0);
            d.balanceLimit   = Chk(d.balanceLimit,   "balanceLimit",   d.balanceLimit,   def.balanceLimit,   0.0,  20000.0);
            d.rollContourGain = Chk(d.rollContourGain, "rollContourGain", d.rollContourGain, def.rollContourGain, 0.0, 1.0);
            d.pitchContourGain = Chk(d.pitchContourGain, "pitchContourGain", d.pitchContourGain, def.pitchContourGain, 0.0, 1.0);
            d.airDampGain   = Chk(d.airDampGain,   "airDampGain",   d.airDampGain,   def.airDampGain,   0.0, 5000.0);
            d.airAttGain    = Chk(d.airAttGain,    "airAttGain",    d.airAttGain,    def.airAttGain,    0.0, 5000.0);
            d.leanHoldGain  = Chk(d.leanHoldGain,  "leanHoldGain",  d.leanHoldGain,  def.leanHoldGain,  0.0, 20000.0);
            d.leanHoldDamp  = Chk(d.leanHoldDamp,  "leanHoldDamp",  d.leanHoldDamp,  def.leanHoldDamp,  0.0, 20000.0);
            d.leanHoldLimit = Chk(d.leanHoldLimit, "leanHoldLimit", d.leanHoldLimit, def.leanHoldLimit, 0.0, 20000.0);
            d.whieGain      = Chk(d.whieGain,      "whieGain",      d.whieGain,      def.whieGain,      0.0, 3.0);
            d.antiFlipGain   = Chk(d.antiFlipGain,   "antiFlipGain",   d.antiFlipGain,   def.antiFlipGain,   0.0,  10.0);
            d.maxAngVel      = Chk(d.maxAngVel,      "maxAngVel",      d.maxAngVel,      def.maxAngVel,      1.0,  60.0);
            d.gyroGain       = Chk(d.gyroGain,       "gyroGain",       d.gyroGain,       def.gyroGain,       0.0,  10.0);
            if (double.IsNaN(d.gyroOn) || d.gyroOn < 0 || d.gyroOn > 1)
            {
                Debug.Log("CONFIG WARN gyroOn " + d.gyroOn + " outside [0;1], default " + def.gyroOn);
                d.gyroOn = def.gyroOn;
            }
            d.rollK      = Chk(d.rollK,      "rollK",      d.rollK,      def.rollK,      100,  200000);
            d.rollD      = Chk(d.rollD,      "rollD",      d.rollD,      def.rollD,      10,   50000);
            d.rollTmax   = Chk(d.rollTmax,   "rollTmax",   d.rollTmax,   def.rollTmax,   100,  200000);
            d.pitchK     = Chk(d.pitchK,     "pitchK",     d.pitchK,     def.pitchK,     100,  200000);
            d.pitchD     = Chk(d.pitchD,     "pitchD",     d.pitchD,     def.pitchD,     10,   50000);
            d.pitchTmax  = Chk(d.pitchTmax,  "pitchTmax",  d.pitchTmax,  def.pitchTmax,  100,  200000);
            d.airPitch   = Chk(d.airPitch,   "airPitch",   d.airPitch,   def.airPitch,   0,    500);
            d.airRoll    = Chk(d.airRoll,    "airRoll",    d.airRoll,    def.airRoll,    0,    500);
            d.airYaw     = Chk(d.airYaw,     "airYaw",     d.airYaw,     def.airYaw,     0,    500);
            d.wbase      = Chk(d.wbase,      "wbase",      d.wbase,      def.wbase,      0.30, 1.50);
            d.buoyK      = Chk(d.buoyK,      "buoyK",      d.buoyK,      def.buoyK,      0.2,  10);
            d.buoyH      = Chk(d.buoyH,      "buoyH",      d.buoyH,      def.buoyH,      0.1,  5.0);
            d.paddleN    = Chk(d.paddleN,    "paddleN",    d.paddleN,    def.paddleN,    0,    5000);
            d.waterDamp  = Chk(d.waterDamp,  "waterDamp",  d.waterDamp,  def.waterDamp,  0,    20);
            d.waterDragAdd = Chk(d.waterDragAdd, "waterDragAdd", d.waterDragAdd, def.waterDragAdd, 0, 5.0);
            d.airDrag    = Chk(d.airDrag,    "airDrag",    d.airDrag,    def.airDrag,    0,    5.0);
            d.coastDrag  = Chk(d.coastDrag,  "coastDrag",  d.coastDrag,  def.coastDrag,  0,    20);
            d.roughDrag  = Chk(d.roughDrag,  "roughDrag",  d.roughDrag,  def.roughDrag,  0,    5.0);
            d.angDamp    = Chk(d.angDamp,    "angDamp",    d.angDamp,    def.angDamp,    0,    20);
            d.mass       = Chk(d.mass,       "mass",       d.mass,       def.mass,       50,   600);
            d.comY       = Chk(d.comY,       "comY",       d.comY,       def.comY,       -2.0, 1.0);
            // грунт (этап 4в): массивы свойств поверхностей (длина == 8 классов)
            // и скаляры деформации/влажности
            d.terrMu      = ChkArray(d.terrMu,      "terrMu",      def.terrMu,      0.0,  3.0);
            d.terrMuLat   = ChkArray(d.terrMuLat,   "terrMuLat",   def.terrMuLat,   0.0,  5.0);
            d.terrStiff   = ChkArray(d.terrStiff,   "terrStiff",   def.terrStiff,   0.1,  3.0);
            d.terrRollRes = ChkArray(d.terrRollRes, "terrRollRes", def.terrRollRes, 0.0,  0.5);
            d.terrDeform  = ChkArray(d.terrDeform,  "terrDeform",  def.terrDeform,  0.0,  2.0);
            d.terrSink    = ChkArray(d.terrSink,    "terrSink",    def.terrSink,    0.0,  1.0);
            d.terrRate    = Chk(d.terrRate,    "terrRate",    d.terrRate,    def.terrRate,    0.0, 0.5);
            d.terrBerm    = Chk(d.terrBerm,    "terrBerm",    d.terrBerm,    def.terrBerm,    0.0, 1.0);
            d.terrRecover = Chk(d.terrRecover, "terrRecover", d.terrRecover, def.terrRecover, 0.0, 0.2);
            d.terrRutDrag = Chk(d.terrRutDrag, "terrRutDrag", d.terrRutDrag, def.terrRutDrag, 0.0, 20.0);
            d.wetMuFactor    = Chk(d.wetMuFactor,    "wetMuFactor",    d.wetMuFactor,    def.wetMuFactor,    0.0, 0.9);
            d.wetDeformFactor = Chk(d.wetDeformFactor, "wetDeformFactor", d.wetDeformFactor, def.wetDeformFactor, 0.0, 3.0);
            d.wetWaterProx   = Chk(d.wetWaterProx,   "wetWaterProx",   d.wetWaterProx,   def.wetWaterProx,   0.0, 2.0);
            d.wetNoise       = Chk(d.wetNoise,       "wetNoise",       d.wetNoise,       def.wetNoise,       0.0, 1.0);
            if (double.IsNaN(d.wetnessOverride) || d.wetnessOverride < -1 || d.wetnessOverride > 1)
            {
                Debug.Log("CONFIG WARN wetnessOverride " + d.wetnessOverride + " outside [-1;1], default " + def.wetnessOverride);
                d.wetnessOverride = def.wetnessOverride;
            }
            return d;
        }

        // Массив свойств поверхностей (этап 4в): длина фиксирована (8 классов
        // GRASS..LOOSE), каждый элемент — в диапазоне. Не прошла — дефолт.
        static double[] ChkArray(double[] a, string name, double[] def, double lo, double hi)
        {
            if (a == null || a.Length != def.Length)
            {
                Debug.Log("CONFIG WARN " + name + " length " + (a == null ? -1 : a.Length) + " != " + def.Length + ", default");
                return def;
            }
            for (int i = 0; i < a.Length; i++)
                a[i] = Chk(a[i], name + "[" + i + "]", a[i], def[i], lo, hi);
            return a;
        }

        static double Chk(double v, string name, double vRaw, double def, double lo, double hi)
        {
            if (double.IsNaN(vRaw) || double.IsInfinity(vRaw))
            {
                Debug.Log("CONFIG WARN " + name + " nan/inf, default " + Fmt(def));
                return def;
            }
            if (vRaw < lo || vRaw > hi)
            {
                Debug.Log("CONFIG WARN " + name + " " + Fmt(vRaw) + " outside [" + Fmt(lo) + ";" + Fmt(hi) + "], default " + Fmt(def));
                return def;
            }
            return vRaw;
        }

        static double[] ChkGears(double[] g, double[] def)
        {
            if (g == null || g.Length < 1 || g.Length > 12)
            {
                Debug.Log("CONFIG WARN gears length " + (g == null ? -1 : g.Length) + " outside [1;12], default");
                return def;
            }
            for (int i = 0; i < g.Length; i++)
                g[i] = Chk(g[i], "gears[" + i + "]", g[i], def[i % def.Length], 0.5, 500);
            return g;
        }

        static string Fmt(double v)
        {
            return v.ToString("G6", CultureInfo.InvariantCulture);
        }

        // Моментная кривая (этап 4б): длина [2;32], rpm строго возрастают
        // в диапазоне [100;20000], момент [0;500] Н·м. Не прошла — дефолт.
        static TorquePoint[] ChkCurve(TorquePoint[] c, string name, TorquePoint[] def)
        {
            if (c == null || c.Length < 2 || c.Length > 32)
            {
                Debug.Log("CONFIG WARN " + name + " length " + (c == null ? -1 : c.Length) + " outside [2;32], default");
                return def;
            }
            double prevRpm = -1;
            for (int i = 0; i < c.Length; i++)
            {
                TorquePoint p = c[i];
                double r = Chk(p.rpm, name + "[" + i + "].rpm", p.rpm, def[i % def.Length].rpm, 100, 20000);
                p.torque = Chk(p.torque, name + "[" + i + "].torque", p.torque, def[i % def.Length].torque, 0, 500);
                p.rpm = r;
                if (r <= prevRpm)
                {
                    Debug.Log("CONFIG WARN " + name + " rpm not increasing at " + i + ", default");
                    return def;
                }
                prevRpm = r;
            }
            return c;
        }

        // Передачи коробки (этап 4б): длина [1;12], каждая [0.5;20]
        static double[] ChkGearRatios(double[] g, double[] def)
        {
            if (g == null || g.Length < 1 || g.Length > 12)
            {
                Debug.Log("CONFIG WARN gearRatios length " + (g == null ? -1 : g.Length) + " outside [1;12], default");
                return def;
            }
            for (int i = 0; i < g.Length; i++)
                g[i] = Chk(g[i], "gearRatios[" + i + "]", g[i], def[i % def.Length], 0.5, 20);
            return g;
        }
    }
}