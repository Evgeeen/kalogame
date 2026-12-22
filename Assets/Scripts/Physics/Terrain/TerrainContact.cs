// TerrainContact (этап 4в, ТЗ §13): координация контакта колесо↔грунт.
// Вход: точка контакта (x,z), нагрузка Fz, класс поверхности, dt, масса.
// Выход — эффективные свойства контакта для VmxVehicle (лучи/rollRes/drag)
// и шин (μ):
//   muScale/muLatScale/stiffScale — TerrainMaterial (конфиг) с поправкой на
//     влажность (§13.3) для MUD/SAND/LOOSE;
//   rollResAdd — добавочное сопротивление качению: поверхность (terrRollRes)
//     + колея (terrRutDrag·глубина·0.5) — «сопротивление в колее»;
//   dragAdd — drag шасси от колеи (terrRutDrag·глубина);
//   деформация — TerrainDeformation.Accumulate (cut под колесом) и
//     TerrainRutSystem.RutDepthAt (колея);
//   sinkage/rutDepth/wetness — телеметрия (§13.2).
//
// Деформация использует СОБСТВЕННУЮ точку контакта колеса и её класс грунта
// (деформативность зависит от грунта под колесом); μ-свойства — общий класс
// тянущего контакта (существующая логика VmxVehicle: зад приоритетно). Это
// разделение сохранено, чтобы baseline 4б (единый класс на оба колеса) не
// менялся — меняется только источник свойств (World-константы → конфиг) и
// добавление деформации/влажности.
//
// Горячий цикл (§19): struct-возврат (без аллокаций), только чтение массивов
// конфига и ячеек деформации, без LINQ.
namespace Vmx
{
    public struct TerrainContactResult
    {
        public double muScale, muLatScale, stiffScale;
        public double rollResAdd, dragAdd;
        public double sinkage;    // cut-глубина под колесом, м
        public double rutDepth;   // глубина колеи в точке, м
        public double wetness;    // влажность в контакте, 0..1
        public bool grounded;
    }

    public static class TerrainContact
    {
        // slip — доля скольжения колеса в этом контакте (фасад b.slip,
        // предыдущий шаг WheelDynamics): режет накопление cut под буксующим
        // колесом (R2-1, ниже по коду).
        public static TerrainContactResult Update(
            bool grounded, double x, double z, double fzN, int surf, double dt, double bikeMass, double slip)
        {
            TerrainContactResult r = default;
            r.grounded = grounded;
            VmxPhysicsDto c = VmxConfig.Cur;
            int s = M.ClampI(surf, 0, World.LOOSE);

            // влажность (§13.3): override → поле → 0
            double wet = TerrainWetness.WetAt(x, z);
            r.wetness = wet;

            // μ-свойства: конфиг + поправка на влажность для мокройтемой группы
            double mu = TerrainMaterial.MuScale(s);
            double muLat = TerrainMaterial.MuLatScale(s);
            double wetMu = 1.0;
            if (s == World.MUD || s == World.SAND || s == World.LOOSE)
                wetMu = 1.0 - c.wetMuFactor * wet;
            r.muScale = mu * wetMu;
            r.muLatScale = muLat * wetMu;
            r.stiffScale = TerrainMaterial.StiffScale(s);

            // колея в точке (запрос до накопления — сопротивление устоявшейся
            // колеи, не этого шага)
            double rutD = TerrainRutSystem.RutDepthAt(x, z);
            r.rutDepth = rutD;

            if (grounded && fzN > 0)
            {
                // деформация: доля нагрузки → деформативность с поправкой на
                // влажность → накопление cut (насыщение terrSink[surf])
                double loadFrac = M.Clamp(fzN / (0.6 * bikeMass * 9.8), 0, 1.5);
                double deformBase = TerrainMaterial.Deformability(s);
                double deform = deformBase * (1 + c.wetDeformFactor * wet);
                // R2-1 (петля самозакапывания, план §9 эт.A): буксующее колесо
                // не режет грунт — оно проскальзывает, уплотняет и вытесняет
                // грунт в бермы; яма под ним без меры не углубляется. Скорость
                // накопления cut режется по доле скольжения: выше порога 0.6
                // (между рабочим слипом колеи/разгона ≤0.46 и буксовкой 0.9 =
                // кламп S_MAX; замер R2-1: burnout slipR=0.90 7+ с) накопление
                // падает линейно до ~10% при s=0.9. Петля «буксует → роет яму →
                // яма разгружает колесо (нагрузка уходит на перед) → буксует
                // ещё» разрывается: яма под буксующим колесом не растёт, риг не
                // ныряет носом, нагрузка не уходит с зада, тяга не проседает.
                // При s≤0.6 (катение, колея, разгон) — полное накопление, гейты
                // ruts (глубина/монотонность/осадка под COM) не затронуты.
                //
                // churn — только на деформируемом грунте (deformBase>0.15:
                // SAND 0.35 / MUD 0.45 / SNOW 0.20 / LOOSE 1.0). На hard pack
                // (GRASS 0.05 / DIRT 0.08 / ROCK 0) яма и так ничтожна (sink
                // 0.02-0.03), а churn там — хаотический шум: старт-буксовка
                // slip 0.9 на GRASS меняла накопление в ~10 раз, микроразница
                // траектории каскадировала к яме/горбу s 312-366 (байк терял
                // темп и буксовал через dirt-полосу → загрязнение полосы dirt,
                // гейт порядка; замер R2a base dirt 0.009→0.272). Порог 0.15
                // убирает шум там, где самозакапывание невозможно, и оставляет
                // фикс там, где петля живёт.
                if (deformBase > 0.15)
                {
                    double over = slip - 0.6; if (over < 0) over = 0;
                    double churn = 1.0 - 3.0 * over; if (churn < 0.1) churn = 0.1;
                    deform *= churn;
                }
                double sinkMax = TerrainMaterial.SinkageMax(s);
                float cut = TerrainDeformation.Accumulate(x, z, loadFrac, deform, sinkMax, dt);
                r.sinkage = cut;
                // сопротивления: поверхность + колея
                r.rollResAdd = TerrainMaterial.RollResAdd(s) + c.terrRutDrag * rutD * 0.5;
                r.dragAdd = c.terrRutDrag * rutD;
            }
            return r;
        }

        // осадка грунта под точкой (м) — для телеметрии sinkage: HAt_base −
        // HAt_deformed = OffsetAt, клампируется ≥0 (вал рядом с колеёй даёт
        // отрицательное смещение — это не осадка)
        public static double SinkageAt(double x, double z)
        {
            float off = TerrainDeformation.OffsetAt(x, z);
            return off > 0 ? off : 0;
        }

        public static void Reset()
        {
            TerrainDeformation.Reset();
            TerrainRutSystem.Reset();
            TerrainWetness.Reset();
        }
    }
}