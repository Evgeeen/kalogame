// TerrainDeformation (этап 4в, ТЗ §13.1/§13.2): ФИЗИЧЕСКАЯ деформация грунта —
// колея (cut) под колёсами и смещение грунта в стороны (berm). Сеточная
// деформация, отделённая от World.HG: чанки 32×32 м, ячейки 1 м (32×32 на
// чанк). Чанки выделяются ЛЕНИВО при первом касании (проезд колеса или
// запрос) — сетка мира 64×64 чанков, большинство не выделено (быстрый путь
// HAt: флаг any → 0).
//
// Разделение физического и визуального (ТЗ §13.1, пункт 2 задачи):
//   • ФИЗИЧЕСКОЕ — OffsetAt(x,z) = cut−berm: World.HAt вычитает это смещение,
//     поэтому лучи подвески (SuspDist), нормали (gSusp) и геометрия контакта
//     видят деформированный грунт. Это и есть «HAt-сетка получает смещение
//     деформации» (уровень физики) — выбран этот вариант, потому что вся
//     существующая схема контакта (SuspDist/GradAt/gSusp/бот) читает HAt,
//     и одно смещение в HAt даёт деформацию без правок формул подвески/шин;
//   • ВИЗУАЛЬНОЕ — меши: полигон lab (VmxLab.UpdateGroundMesh) и чанки
//     основного мира (VmxTerrain — этап 5, см. примечание там) обновляются
//     от ТОГО ЖЕ OffsetAt, физическое состояние не дублируется.
//
// Накопление (§19: без LINQ, без аллокаций в горячем цикле — только чтение
// массивов и struct): cut растёт со скоростью
//   terrRate · деформативность · (1 + wetDeformFactor·влажность) · доляНагрузки
// пока колесо на деформируемом грунте, клампится до terrSink[surf];
// вытесненный объём · terrBerm распределяется в 4 соседа (berm). Восстановление
// (terrRecover, дефолт 0 — выкл) лечит ячейки чанка под колесом. Обновляются
// только ИЗМЕНЁННЫЕ ячейки: накопление трогает одну, berm — четыре.
using System;

namespace Vmx
{
    public static class TerrainDeformation
    {
        public const int CHUNK = 32;                       // сторона чанка, м
        public const int CC = CHUNK;                       // ячеек на сторону чанка (1 м) = 32
        public const float CELLSZ = 1f;                    // сторона ячейки, м
        public const int WCELLS = (int)(World.WORLD / CELLSZ);   // 2048 ячеек на сторону мира
        public const int CGRID = (int)(World.WORLD / CHUNK);     // 64 чанка на сторону

        // чанк деформации: cut (колея), berm (вал по краям), признание для
        // агрегации колеи (TerrainRutSystem) и троттлинг пересчёта колеи.
        // Выделяется лениво; поля — переиспользуются (без аллокаций в цикле).
        internal sealed class Chunk
        {
            public readonly float[] cut = new float[CC * CC];
            public readonly float[] berm = new float[CC * CC];
            public bool dirty;          // cut менялся с последнего агрегата колеи
            public double cutStamp;     // max cut на момент последнего агрегата (троттлинг)
            // Этап 5а (визуал): cut или berm менялись с последнего прочтения
            // потребителем визуального меша (VmxTerrain). Независим от dirty:
            // тот гасится агрегатом колеи, а берм-изменение в соседнем чанке
            // dirty не ставит, но видимо. Флаг — только запись/чтение, на
            // физику не влияет.
            public bool visDirty;
        }

        static readonly Chunk[] chunks = new Chunk[CGRID * CGRID];
        // any — есть ли хоть какая-то деформация в мире: быстрый путь HAt/
        // OffsetAt (базовый сценарий без колеи не платит за выборки ячеек)
        public static bool any;
        // счётчики производительности (§19): ячеек обновлено / накоплений за шаг
        public static int cellsUpdated, accumCalls;

        static int CellIndex(double x, double z, out int ix, out int iz)
        {
            ix = (int)Math.Floor((x + World.HALF) / CELLSZ);
            iz = (int)Math.Floor((z + World.HALF) / CELLSZ);
            if (ix < 0) ix = 0; else if (ix >= WCELLS) ix = WCELLS - 1;
            if (iz < 0) iz = 0; else if (iz >= WCELLS) iz = WCELLS - 1;
            int cx = ix >> 5, cz = iz >> 5;          // 32 ячейки на чанк → сдвиг/маска
            return (cz << 6) | cx;                   // CGRID=64 → cz·64+cx
        }

        static Chunk GetOrCreate(int ci)
        {
            Chunk ch = chunks[ci];
            if (ch == null)
            {
                ch = new Chunk();
                chunks[ci] = ch;
                any = true;
                // первое касание чанка — наполнить поле влажности из конфига
                // (§13.3): поле живёт вместе с деформацией в зоне проезда
                TerrainWetness.Touch(ci & 63, ci >> 6);
            }
            return ch;
        }

        // Смещение грунта в точке (м): cut−berm. HAt вычитает его из базовой
        // высоты. Berm может превысить cut (вал рядом с колеёй) — смещение
        // отрицательно, грунт приподнят; клампа нет (это честно).
        public static float OffsetAt(double x, double z)
        {
            if (!any) return 0f;
            double fx = (x + World.HALF) / CELLSZ, fz = (z + World.HALF) / CELLSZ;
            int ix = (int)Math.Floor(fx), iz = (int)Math.Floor(fz);
            if (ix < 0) ix = 0; else if (ix >= WCELLS - 1) ix = WCELLS - 2;
            if (iz < 0) iz = 0; else if (iz >= WCELLS - 1) iz = WCELLS - 2;
            double tx = fx - ix, tz = fz - iz;
            return SampleCut(ix, iz, tx, tz) - SampleBerm(ix, iz, tx, tz);
        }

        static float SampleCut(int ix, int iz, double tx, double tz)
        {
            double fx = ix + tx, fz = iz + tz;
            // билинейная по cut: 4 ячейки
            int ci00 = ((iz >> 5) << 6) | (ix >> 5);
            int ci10 = ((iz >> 5) << 6) | ((ix + 1) >> 5);
            int ci01 = (((iz + 1) >> 5) << 6) | (ix >> 5);
            int ci11 = (((iz + 1) >> 5) << 6) | ((ix + 1) >> 5);
            int r0 = (iz & 31) * CC, r1 = ((iz + 1) & 31) * CC;
            int c0 = ix & 31, c1 = (ix + 1) & 31;
            Chunk a = chunks[ci00], b = chunks[ci10], c = chunks[ci01], d = chunks[ci11];
            float v00 = a != null ? a.cut[r0 + c0] : 0f;
            float v10 = b != null ? b.cut[r0 + c1] : 0f;
            float v01 = c != null ? c.cut[r1 + c0] : 0f;
            float v11 = d != null ? d.cut[r1 + c1] : 0f;
            return (float)((1 - tz) * ((1 - tx) * v00 + tx * v10) + tz * ((1 - tx) * v01 + tx * v11));
        }
        static float SampleBerm(int ix, int iz, double tx, double tz)
        {
            int ci00 = ((iz >> 5) << 6) | (ix >> 5);
            int ci10 = ((iz >> 5) << 6) | ((ix + 1) >> 5);
            int ci01 = (((iz + 1) >> 5) << 6) | (ix >> 5);
            int ci11 = (((iz + 1) >> 5) << 6) | ((ix + 1) >> 5);
            int r0 = (iz & 31) * CC, r1 = ((iz + 1) & 31) * CC;
            int c0 = ix & 31, c1 = (ix + 1) & 31;
            Chunk a = chunks[ci00], b = chunks[ci10], c = chunks[ci01], d = chunks[ci11];
            float v00 = a != null ? a.berm[r0 + c0] : 0f;
            float v10 = b != null ? b.berm[r0 + c1] : 0f;
            float v01 = c != null ? c.berm[r1 + c0] : 0f;
            float v11 = d != null ? d.berm[r1 + c1] : 0f;
            return (float)((1 - tz) * ((1 - tx) * v00 + tx * v10) + tz * ((1 - tx) * v01 + tx * v11));
        }

        // cut в точке (м) — глубина колеи под колесом (телеметрия/метрики)
        public static float CutAt(double x, double z)
        {
            if (!any) return 0f;
            double fx = (x + World.HALF) / CELLSZ, fz = (z + World.HALF) / CELLSZ;
            int ix = (int)Math.Floor(fx), iz = (int)Math.Floor(fz);
            if (ix < 0) ix = 0; else if (ix >= WCELLS - 1) ix = WCELLS - 2;
            if (iz < 0) iz = 0; else if (iz >= WCELLS - 1) iz = WCELLS - 2;
            return SampleCut(ix, iz, fx - ix, fz - iz);
        }

        // Накопление деформации под колесом (вызывается TerrainContact на
        // каждом шаге контакта). Возвращает cut в точке после накопления (м).
        // loadFrac — доля полной нагрузки (Fz/(0.6·m·g), клампируется внутри
        // TerrainContact); deform — деформативность с поправкой на влажность;
        // sinkMax — насыщение (terrSink[surf]).
        public static float Accumulate(double x, double z, double loadFrac, double deform, double sinkMax, double dt)
        {
            accumCalls++;
            if (deform <= 0 || sinkMax <= 0 || dt <= 0 || loadFrac <= 0)
                return CutAt(x, z);
            VmxPhysicsDto c = VmxConfig.Cur;
            int ix = (int)Math.Floor((x + World.HALF) / CELLSZ);
            int iz = (int)Math.Floor((z + World.HALF) / CELLSZ);
            if (ix < 0) ix = 0; else if (ix >= WCELLS) ix = WCELLS - 1;
            if (iz < 0) iz = 0; else if (iz >= WCELLS) iz = WCELLS - 1;
            int cx = ix >> 5, cz = iz >> 5;
            int ci = (cz << 6) | cx;
            Chunk ch = GetOrCreate(ci);
            int li = (iz & 31) * CC + (ix & 31);

            // восстановление колеи (terrRecover, дефолт 0 — выкл): лечит все
            // ячейки чанка, кроме текущей (колесо колет эту — не лечим)
            bool visMark = false;
            if (c.terrRecover > 0)
            {
                float rec = (float)(c.terrRecover * dt);
                float[] cu = ch.cut;
                for (int k = 0; k < cu.Length; k++)
                {
                    if (k != li && cu[k] > 0)
                    {
                        cu[k] -= rec;
                        if (cu[k] < 0) cu[k] = 0;
                        visMark = true;   // ячейка вылечена — визуал тоже
                    }
                }
            }

            float old = ch.cut[li];
            float add = (float)(c.terrRate * deform * loadFrac * dt);
            float now = old + add;
            float sm = (float)sinkMax;
            if (now > sm) { add = sm - old; now = sm; }
            if (add <= 0) { if (visMark) MarkVisDirty(ch, cx, cz); return now; }   // насыщено
            ch.cut[li] = now;
            ch.dirty = true;
            cellsUpdated++;
            visMark = true;

            // berm: вытесненный объём · terrBerm — в 4 соседа (каждому
            // четверть объёма ячейки). Сосед может быть в другом чанке.
            MarkVisDirty(ch, cx, cz);
            float bermAdd = (float)(add * CELLSZ * CELLSZ * c.terrBerm) * 0.25f;
            AddBerm(ix - 1, iz, bermAdd);
            AddBerm(ix + 1, iz, bermAdd);
            AddBerm(ix, iz - 1, bermAdd);
            AddBerm(ix, iz + 1, bermAdd);
            return now;
        }

        static void AddBerm(int ix, int iz, float amt)
        {
            if (ix < 0 || iz < 0 || ix >= WCELLS || iz >= WCELLS) return;
            int cx = ix >> 5, cz = iz >> 5;
            int ci = (cz << 6) | cx;
            Chunk ch = GetOrCreate(ci);
            int li = (iz & 31) * CC + (ix & 31);
            float v = ch.berm[li] + amt;
            if (v > 0.4f) v = 0.4f;               // вал не выше 0.4 м
            ch.berm[li] = v;
            MarkVisDirty(ch, cx, cz);             // берм виден на меше соседа
        }

        // Максимальный cut в прямоугольнике (метрики сценария ruts: глубина
        // колеи после прохода). Область мала (десятки ячеек) — один проход.
        public static float MaxCut(double x0, double x1, double z0, double z1)
        {
            if (!any) return 0f;
            float mx = 0;
            int ix0 = M.ClampI((int)Math.Floor((Math.Min(x0, x1) + World.HALF) / CELLSZ), 0, WCELLS - 1);
            int ix1 = M.ClampI((int)Math.Floor((Math.Max(x0, x1) + World.HALF) / CELLSZ), 0, WCELLS - 1);
            int iz0 = M.ClampI((int)Math.Floor((Math.Min(z0, z1) + World.HALF) / CELLSZ), 0, WCELLS - 1);
            int iz1 = M.ClampI((int)Math.Floor((Math.Max(z0, z1) + World.HALF) / CELLSZ), 0, WCELLS - 1);
            for (int iz = iz0; iz <= iz1; iz++)
                for (int ix = ix0; ix <= ix1; ix++)
                {
                    int ci = ((iz >> 5) << 6) | (ix >> 5);
                    Chunk ch = chunks[ci];
                    if (ch == null) continue;
                    float v = ch.cut[(iz & 31) * CC + (ix & 31)];
                    if (v > mx) mx = v;
                }
            return mx;
        }

        // доступ чанка для TerrainRutSystem (агрегация колеи)
        internal static Chunk GetChunk(int cx, int cz) { return chunks[(cz << 6) | cx]; }

        // ---- этап 5а: визуальные аксессоры (только чтение/флаг, поведение
        // физики не меняют). Потребитель (VmxTerrain.UpdateDeformation)
        // сканирует чанки, ставит вершины меша по OffsetAt и гасит флаг ----
        public static bool VisDirty(int cx, int cz)
        {
            if (cx < 0 || cz < 0 || cx >= CGRID || cz >= CGRID) return false;
            Chunk ch = chunks[(cz << 6) | cx];
            return ch != null && ch.visDirty;
        }
        public static void ClearVisDirty(int cx, int cz)
        {
            if (cx < 0 || cz < 0 || cx >= CGRID || cz >= CGRID) return;
            Chunk ch = chunks[(cz << 6) | cx];
            if (ch != null) ch.visDirty = false;
        }
        static void MarkVisDirty(Chunk ch, int cx, int cz)
        {
            ch.visDirty = true;
        }

        // сброс (вход в Play / между сценариями): сетка чиста, накопление —
        // только внутри сценария (пункт 8 задачи)
        public static void Reset()
        {
            for (int i = 0; i < chunks.Length; i++) chunks[i] = null;
            any = false;
            cellsUpdated = 0;
            accumCalls = 0;
        }
    }
}