// Открытый мир без коридора и трассы-ленты: весь остров — природный рельеф
// (RawH v2: хребты со снежными шапками, меза-бутты с пологим заездом и
// уступом, каньон с рекой ниже моря и бродами, дюнное поле, озеро, конус
// вершины). Скрытая колея (TRACKS[0]) — только для бота, респауна и
// миникарты; тропа видна классом поверхности DIRT вдоль колеи. Восемь
// POI-задач: озеро, whoops, перевал, керфер, ритм, маяк, флаги, вершина.
// Подъездность: глобальный лимит уклона 0.72 (уступы мез/стены каньона —
// исключения) + мягкая nivelación грунта вдоль колеи (±28 м, без стен).
using System;
using System.Collections.Generic;

namespace Vmx
{
    public class TrackPt { public double x, z; public TrackPt(double x, double z) { this.x = x; this.z = z; } }
    public class CtrlPt : TrackPt { public double h; public CtrlPt(double x, double z, double h) : base(x, z) { this.x = x; this.z = z; this.h = h; } }

    public class Track
    {
        public List<TrackPt> PTS = new List<TrackPt>();
        public List<double> S = new List<double>();
        public List<double> T = new List<double>();
        public List<double> CURV = new List<double>();
        public double len;
        public string kind;
    }
    public class TrackSeg
    {
        public double ax, az, bx, bz, s0, len, dirX, dirZ;
        public int ti, si;
    }
    public class TrackFrame { public double d, t, px, pz, dirX, dirZ; public int ti; }

    public class FeatureBox { public double x, z, yaw, w, len; }
    public class RavDef { public double ax, az, bx, bz, w, depth; }
    public class KerDef { public double x, z, px, pz, len; }
    public class PtH { public double x, z; public double h; public PtH() { } public PtH(double x, double z) { this.x = x; this.z = z; } public PtH(double x, double z, double h) { this.x = x; this.z = z; this.h = h; } }
    public class PadDef { public double x, z, r, h, s; }
    public class ClearDef { public double x, z, r; }
    public class CacheDef { public double x, z; public string n; }
    public static class Caches
    {
        public static List<CacheDef> CACHES = new List<CacheDef>();
        public static bool[] CacheGot = new bool[] { false, false, false, false, false };
    }

    // блокирующие препятствия на колее (портаж/щели) — теперь просто бугры
    // открытого рельефа, а не коридорный ренлеф
    public class HardDef { public double t, s, r, h, gapS, gapW, rt, x, z; public bool ridge; }
    // каменный сад — круглая зона с скальным ренлефом вокруг точки колеи
    public class GardenDef { public double x, z, r, ph, ax, az; }
    public class ObstDef { public double t, s, h, r, x, z; public bool log; }
    public class RangeDef { public double t0, t1; }
    // запись в бакетах препятствий для ObstH
    public class ObstB { public double x, z, r, h, ph, ax, az; public int kind; } // 0 бугор, 2 сад

    public static class World
    {
        public const double WORLD = 2048, CELL = 2, HALF = 1024;
        public static readonly int N = (int)(WORLD / CELL) + 1;   // 1025
        public const double SEA = 0.35;
        // LOOSE (7) — «рыхлый грунт» (этап 4в, ТЗ §13): класс полигона lab
        // (полоса s 588..636), появляется только при World.LabGeom=true — в
        // основном мире SurfFromH его не возвращает, визуал не меняется.
        public const int GRASS = 0, SAND = 1, ROCK = 2, MUD = 3, DIRT = 4, WATER = 5, SNOW = 6, LOOSE = 7;
        // μ по классам (ТЗ итер.3, диапазоны из ТЗ): трава 0.80-0.90, песок
        // 0.65-0.75, камень 0.90-1.0, мокрый песок/грязь 0.50-0.65, грунт
        // 0.90 (утрамбованный), вода 0.30, снег 0.55-0.65, рыхлый грунт 0.62
        // (рыхлый — ниже утрамбованного). Порядок: GRASS SAND ROCK MUD DIRT
        // WATER SNOW LOOSE. С 4в эти массивы — дефолты/справка; рабочие
        // свойства шин читаются из конфига (VmxConfig terrMu/terrMuLat/
        // terrStiff, см. TerrainMaterial), а drag — всё ещё отсюда.
        public static readonly double[] SURF_GRIP = { 0.85, 0.70, 0.95, 0.58, 0.90, 0.30, 0.60, 0.62 };
        // песок/грязь/снег смягчены: с прежними 0.50/0.62/0.45 топ на прямой
        // выходил ~35 км/ч даже на ровном (тяга против сопротивления), теперь 50+
        public static readonly double[] SURF_DRAG = { 0.25, 0.42, 0.22, 0.50, 0.35, 1.40, 0.38, 0.55 };
        // C1: боковое сцепление (снос). Ниже продольного: на песке/траве/снегу
        // предел ниже — байк дрифтит в повороте, как на настоящем эндуро
        public static readonly double[] MU_LAT = { 0.75, 0.60, 0.90, 0.45, 0.80, 0.25, 0.45, 0.50 };
        public static readonly string[] SURF_NAME = { "трава", "песок", "камень", "грязь", "грунт", "вода", "снег", "рыхлый" };
        // Т1: тёплая живописная палитра — трава теплее и суше (олива), песок
        // тёпло-охристый, камень чуть теплее; вода/снег не тронуты. LOOSE —
        // светлая сухая земля (рыжее утрамбованного грунта); в основном мире
        // индекс 7 не встречается (LabGeom=false), палитра не меняется
        public static readonly double[][] COL = {
            new double[]{0.29,0.36,0.17}, new double[]{0.78,0.66,0.40}, new double[]{0.50,0.48,0.45}, new double[]{0.35,0.27,0.19},
            new double[]{0.54,0.41,0.27}, new double[]{0.10,0.25,0.37}, new double[]{0.92,0.94,0.96},
            new double[]{0.60,0.50,0.34}
        };
        // LabGeom (этап 4в): true — геометрия полигона lab (VmxLab.BuildPolygon
        // ставит, VmxLab.ResetStatics снимает). При LabGeom SurfFromH возвращает
        // LOOSE в высотной полосе рыхлой полосы; в основном мире false — классы
        // surfaces не меняются (визуал/сплэт/миникарта как в 4б).
        public static bool LabGeom;

        // PhysicsTestTrack (hash test=NN): окрашенная сетка поверхностей на
        // ячейках HG (классы GRASS..LOOSE). Если TSURF != null — SurfFromH
        // возвращает окрашенный класс (nearest по ячейке) вместо классификации
        // по рельефу: тестовому треку нужны гарантированные DIRT-полосы и
        // локальные пятна (SAND для потери сцепления) независимо от того,
        // что скажут дюны/карьер/влажность. Ставит VmxTestTrack.BuildPolygon,
        // снимает VmxLab.ResetStatics (как LabGeom).
        public static float[] TSURF;

        // Постройки мира — всё детерминировано
        public static List<FeatureBox> RHY = new List<FeatureBox>();
        public static List<FeatureBox> WHO = new List<FeatureBox>();
        public static RavDef RAV = new RavDef { ax = 60, az = -330, bx = 150, bz = -300, w = 24, depth = 5.5 };
        public static KerDef KER = new KerDef();
        public static PtH KERFAR = new PtH(), LIGHT = new PtH(), WBENCH = new PtH(), SPAWN = new PtH();
        public static PtH FLAGC = new PtH(), LAKEC = new PtH(), PEAK = new PtH(), PASS = new PtH(), LAKEPT = new PtH(), QUARRY = new PtH();
        public static List<PtH> FLAGS = new List<PtH>();

        public static double JMTHR = 0.45;
        public static List<PadDef> PADS = new List<PadDef>();
        public static List<ClearDef> CLEAR = new List<ClearDef>();

        // ---- Трек-система (скрытая колея) ----
        public const double FLOOR_HALF = 10;
        public const double TCELL = 16;
        public static readonly int TGRID_N = (int)Math.Ceiling(WORLD / TCELL) + 2;
        public static List<Track> TRACKS = new List<Track>();
        public static List<TrackSeg> trackSegs = new List<TrackSeg>();
        public static List<List<int>> trackGrid = new List<List<int>>();
        public static List<List<int>> obstGrid = new List<List<int>>();
        public static List<ObstB> OBST = new List<ObstB>();

        // Декларационные константы мира: KER вычисляется от RAV, KERFAR от KER,
        // флаги по кругу FLAGC
        static World()
        {
            double mx = (RAV.ax + RAV.bx) / 2, mz = (RAV.az + RAV.bz) / 2;
            double dx = RAV.bx - RAV.ax, dz = RAV.bz - RAV.az;
            double L = Math.Sqrt(dx * dx + dz * dz);
            KER.x = mx; KER.z = mz; KER.px = -dz / L; KER.pz = dx / L; KER.len = 30;
            KERFAR.x = KER.x + KER.px * 23; KERFAR.z = KER.z + KER.pz * 23;
            LIGHT.x = 640; LIGHT.z = 160;
            WBENCH.x = 14; WBENCH.z = 662;
            SPAWN.x = 0; SPAWN.z = 706;
            FLAGC.x = 480; FLAGC.z = 480;
            LAKEC.x = -420; LAKEC.z = 300;
            // карьер на склоне пояса A: на плато (~26 м) чаша глубиной 40 м
            // ушла бы ниже моря и затопилась, на склоне дно сухое
            QUARRY.x = 450; QUARRY.z = 170;
            PEAK.x = 0; PEAK.z = -30; PEAK.h = -99;
            PASS.x = -170; PASS.z = -180; PASS.h = 0;
            LAKEPT.x = -430; LAKEPT.z = 330; LAKEPT.h = 9;
            FLAGS = new List<PtH>();
            for (int fi = 0; fi < 6; fi++)
                FLAGS.Add(new PtH(FLAGC.x + Math.Cos(fi * Math.PI / 3) * 62, FLAGC.z + Math.Sin(fi * Math.PI / 3) * 62));
            RHY = new List<FeatureBox> { new FeatureBox { x = 420, z = -140, yaw = 0.35, w = 10, len = 90 } };
            WHO = new List<FeatureBox> { new FeatureBox { x = -400, z = 60, yaw = 1.25, w = 8, len = 60 } };
        }

        public static int Tcell(double v) { return M.ClampI((int)Math.Floor((v + HALF) / TCELL), 0, TGRID_N - 1); }

        public static double Catmull(double p0, double p1, double p2, double p3, double t)
        {
            double t2 = t * t, t3 = t2 * t;
            return 0.5 * (2 * p1 + (-p0 + p2) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t2 + (-p0 + 3 * p1 - 3 * p2 + p3) * t3);
        }
        // скальная микрорельефа открытого рельефа: волны и приямки под сцепление
        // и выбор траектории — хард-эндуро прямо на земле, а не в коридоре
        public static double RockRelief(double x, double z)
        {
            return 0.8 * (M.Vnoise(x * 0.16, z * 0.16) - 0.5)
                 + 0.4 * (M.Vnoise(x * 0.55 + 13, z * 0.55 - 7) - 0.5)
                 + 0.6 * (M.Vnoise(x * 0.045, z * 0.045) - 0.5);
        }

        public static Track MkTrack(List<CtrlPt> ctrl, double noiseAmp)
        {
            int n = ctrl.Count;
            CtrlPt P(int k) { return ctrl[k < 0 ? 0 : (k >= n ? n - 1 : k)]; }
            List<CtrlPt> dP = new List<CtrlPt>();
            List<double> dH = new List<double>();
            for (int i = 0; i < n - 1; i++)
            {
                CtrlPt p0 = P(i - 1), p1 = P(i), p2 = P(i + 1), p3 = P(i + 2);
                int steps = Math.Max(4, (int)Math.Round(Math.Sqrt((p2.x - p1.x) * (p2.x - p1.x) + (p2.z - p1.z) * (p2.z - p1.z))));
                for (int j = 0; j < steps; j++)
                {
                    double t = (double)j / steps;
                    dP.Add(new CtrlPt(Catmull(p0.x, p1.x, p2.x, p3.x, t), Catmull(p0.z, p1.z, p2.z, p3.z, t), 0));
                    dH.Add(Catmull(p0.h, p1.h, p2.h, p3.h, t));
                }
            }
            dP.Add(new CtrlPt(ctrl[n - 1].x, ctrl[n - 1].z, ctrl[n - 1].h));
            dH.Add(ctrl[n - 1].h);
            List<double> dS = new List<double> { 0 };
            for (int i = 1; i < dP.Count; i++)
                dS.Add(dS[i - 1] + Math.Sqrt(Math.Pow(dP[i].x - dP[i - 1].x, 2) + Math.Pow(dP[i].z - dP[i - 1].z, 2)));
            double L = dS[dS.Count - 1];
            int steps2 = Math.Max(2, (int)Math.Round(L / 2));
            List<TrackPt> PTS = new List<TrackPt>();
            List<double> T = new List<double>();
            int di = 0;
            for (int i = 0; i <= steps2; i++)
            {
                double s = i * 2;
                while (di < dS.Count - 2 && dS[di + 1] < s) di++;
                double segL = (dS[di + 1] - dS[di]) != 0 ? dS[di + 1] - dS[di] : 1;
                double f = M.Clamp((s - dS[di]) / segL, 0, 1);
                PTS.Add(new TrackPt(M.Lerp(dP[di].x, dP[di + 1].x, f), M.Lerp(dP[di].z, dP[di + 1].z, f)));
                T.Add(M.Lerp(dH[di], dH[di + 1], f));
            }
            for (int i = 0; i < PTS.Count; i++) T[i] += Math.Sin(i * 0.5) * noiseAmp;
            for (int it = 0; it < 8; it++)
                for (int i = 1; i < PTS.Count; i++)
                {
                    double mx = 1.2, dd = T[i] - T[i - 1];
                    if (dd > mx) { double e = (dd - mx) * 0.5; T[i] -= e; T[i - 1] += e; }
                    else if (dd < -mx) { double e2 = (-dd - mx) * 0.5; T[i] += e2; T[i - 1] -= e2; }
                }
            List<double> S = new List<double>();
            for (int i = 0; i < PTS.Count; i++) S.Add(i * 2);
            List<double> CURV = new List<double>();
            for (int i = 0; i < PTS.Count; i++)
            {
                int i0 = i > 3 ? i - 4 : 0, i1 = i < PTS.Count - 4 ? i + 4 : PTS.Count - 1;
                double a0 = Math.Atan2(PTS[i].z - PTS[i0].z, PTS[i].x - PTS[i0].x);
                double a1 = Math.Atan2(PTS[i1].z - PTS[i].z, PTS[i1].x - PTS[i].x);
                CURV.Add(M.AngWrap(a1 - a0) / ((i1 - i0) * 2));
            }
            for (int i = 1; i < PTS.Count - 1; i++) CURV[i] = (CURV[i - 1] + CURV[i] + CURV[i + 1]) / 3;
            Track tr = new Track();
            tr.PTS = PTS; tr.S = S; tr.T = T; tr.CURV = CURV; tr.len = steps2 * 2;
            return tr;
        }

        public static double TrackFloor(int ti, double t)
        {
            Track TR = TRACKS[ti];
            int i = (int)Math.Round(t / 2);
            return i < 0 ? TR.T[0] : (i >= TR.T.Count ? TR.T[TR.T.Count - 1] : TR.T[i]);
        }
        public static TrackPt TrackPointAt(int ti, double t)
        {
            Track TR = TRACKS[ti];
            int i = M.ClampI((int)Math.Round(t / 2), 0, TR.PTS.Count - 1);
            return TR.PTS[i];
        }
        public static void BuildTrackGrid()
        {
            trackSegs = new List<TrackSeg>();
            trackGrid = new List<List<int>>();
            for (int c = 0; c < TGRID_N * TGRID_N; c++) trackGrid.Add(null);
            for (int ti = 0; ti < TRACKS.Count; ti++)
            {
                Track TR = TRACKS[ti];
                for (int si = 0; si < TR.PTS.Count - 1; si++)
                {
                    TrackPt a = TR.PTS[si], b = TR.PTS[si + 1];
                    double dx = b.x - a.x, dz = b.z - a.z;
                    double L = Math.Sqrt(dx * dx + dz * dz); if (L == 0) L = 1;
                    TrackSeg sg = new TrackSeg
                    {
                        ax = a.x, az = a.z, bx = b.x, bz = b.z, ti = ti, si = si,
                        s0 = TR.S[si], len = L, dirX = dx / L, dirZ = dz / L
                    };
                    int idx = trackSegs.Count;
                    trackSegs.Add(sg);
                    int c0 = Tcell(Math.Min(a.x, b.x) - 40), c1 = Tcell(Math.Max(a.x, b.x) + 40);
                    int d0 = Tcell(Math.Min(a.z, b.z) - 40), d1 = Tcell(Math.Max(a.z, b.z) + 40);
                    for (int gx = c0; gx <= c1; gx++)
                        for (int gz = d0; gz <= d1; gz++)
                        {
                            int gi = gx * TGRID_N + gz;
                            if (trackGrid[gi] == null) trackGrid[gi] = new List<int>();
                            trackGrid[gi].Add(idx);
                        }
                }
            }
        }
        public static TrackFrame TrackFrame2(double x, double z)
        {
            int cx = Tcell(x), cz = Tcell(z);
            double bd = 1e9, bt = 0, bpx = x, bpz = z, bdx = 0, bdz = 1;
            int bti = -1;
            for (int ix = cx - 1; ix <= cx + 1; ix++)
            {
                if (ix < 0 || ix >= TGRID_N) continue;
                for (int iz = cz - 1; iz <= cz + 1; iz++)
                {
                    if (iz < 0 || iz >= TGRID_N) continue;
                    List<int> arr = trackGrid[ix * TGRID_N + iz];
                    if (arr == null) continue;
                    for (int k = 0; k < arr.Count; k++)
                    {
                        TrackSeg sg = trackSegs[arr[k]];
                        SegDist sd = M.SegDist2(x, z, sg.ax, sg.az, sg.bx, sg.bz);
                        if (sd.d < bd)
                        {
                            bd = sd.d; bti = sg.ti; bt = sg.s0 + sd.t * sg.len;
                            bpx = sg.ax + (sg.bx - sg.ax) * sd.t; bpz = sg.az + (sg.bz - sg.az) * sd.t;
                            bdx = sg.dirX; bdz = sg.dirZ;
                        }
                    }
                }
            }
            return new TrackFrame { d = bd, ti = bti, t = bt, px = bpx, pz = bpz, dirX = bdx, dirZ = bdz };
        }
        public static TrackPt NearestTrackPoint(double x, double z)
        {
            double bd = 1e9, bx = x, bz = z;
            for (int ti = 0; ti < TRACKS.Count; ti++)
            {
                List<TrackPt> PTS = TRACKS[ti].PTS;
                for (int i = 0; i < PTS.Count; i += 4)
                {
                    double d = (PTS[i].x - x) * (PTS[i].x - x) + (PTS[i].z - z) * (PTS[i].z - z);
                    if (d < bd) { bd = d; bx = PTS[i].x; bz = PTS[i].z; }
                }
            }
            return new TrackPt(bx, bz);
        }
        public static int NearestIdx(Track TR, double x, double z)
        {
            double bd = 1e9; int bi = 0;
            for (int i = 0; i < TR.PTS.Count; i++)
            {
                double d = (TR.PTS[i].x - x) * (TR.PTS[i].x - x) + (TR.PTS[i].z - z) * (TR.PTS[i].z - z);
                if (d < bd) { bd = d; bi = i; }
            }
            return bi;
        }
        public static void AlignToTrack(Track TR, FeatureBox obj)
        {
            int bi = NearestIdx(TR, obj.x, obj.z);
            int i0 = Math.Max(0, bi - 3), i1 = Math.Min(TR.PTS.Count - 1, bi + 3);
            obj.yaw = Math.Atan2(TR.PTS[i1].z - TR.PTS[i0].z, TR.PTS[i1].x - TR.PTS[i0].x);
            obj.x = TR.PTS[bi].x; obj.z = TR.PTS[bi].z;
        }

        // ---- маски зон ----
        public static double DuneMask(double x, double z)
        {
            double fb = M.Sstep((M.Fbm(x * 0.0012 + 6.6, z * 0.0012 - 3.3, 2) - 0.55) / 0.18);
            // дюнное поле форсируется кругом на юго-востоке: патч всегда есть,
            // независимо от шума, и маршрут задевает его кромку
            double dx = x - 240, dz = z - 620;
            double cir = 1 - M.Sstep((Math.Sqrt(dx * dx + dz * dz) - 120) / 80);
            return Math.Max(fb, cir);
        }
        public static double MesaMask(double x, double z)
        {
            return M.Sstep((M.Fbm(x * 0.0010 + 2.2, z * 0.0010 - 6.1, 2) - 0.52) / 0.20);
        }

        // ---- каньон: ось x≈300±140, русло ниже моря (река), броды на
        // пересечениях с маршрутом, крутые стены (исключение лимита уклона)
        public static double CanyonAxisX(double z) { return 300 + 90 * Math.Sin(z * 0.004 + 1.2) + 50 * Math.Sin(z * 0.0011); }
        public static List<PtH> FORDS = new List<PtH>();

        public static double CanyonCut(double x, double z, double h)
        {
            double cxz = CanyonAxisX(z);
            double dc = Math.Abs(x - cxz);
            if (dc >= 42) return h;
            double u = dc / 42;
            double bed = -1.6;
            // броды: дно поднимается до 0.8 (мелкая вода, проезжается) в радиусе
            // ~36 м от точки пересечения маршрута с осью каньона
            for (int i = 0; i < FORDS.Count; i++)
            {
                double fdx = x - FORDS[i].x, fdz = z - FORDS[i].z;
                double fd = Math.Sqrt(fdx * fdx + fdz * fdz);
                if (fd < 36) bed = M.Lerp(bed, 0.8, 1 - M.Sstep((fd - 10) / 26));
            }
            double wall = M.Sstep((u - 0.40) / 0.58);
            double ch = bed + (h - bed) * wall;
            return Math.Min(h, ch);
        }
        public static double CanyonCliff(double x, double z)
        {
            double dc = Math.Abs(x - CanyonAxisX(z));
            if (dc >= 42 || dc <= 15) return 0;
            for (int i = 0; i < FORDS.Count; i++)
            {
                double fdx = x - FORDS[i].x, fdz = z - FORDS[i].z;
                if (fdx * fdx + fdz * fdz < 34 * 34) return 0;
            }
            return 1;
        }

        // ---- меза-бутты: плоская вершина, пологий сектор заезда, уступ-
        // террасы с другой стороны. Супер-эндуро траверс: объехать или
        // забраться по заезду; уступ — исключение из лимита уклона
        public static double ButteAdd(double x, double z, double mm)
        {
            if (mm <= 0.01) return 0;
            double add = 0;
            double cell = 170;
            int gx = (int)Math.Floor(x / cell), gz = (int)Math.Floor(z / cell);
            for (int ox = -1; ox <= 1; ox++)
                for (int oz = -1; oz <= 1; oz++)
                {
                    int cx = gx + ox, cz = gz + oz;
                    double h1 = M.Hash2(cx * 3 + 11, cz * 5 + 7);
                    if (h1 < 0.55) continue;
                    double bx = cx * cell + 45 + 80 * M.Hash2(cx + 31, cz + 97);
                    double bz = cz * cell + 45 + 80 * M.Hash2(cx + 57, cz + 13);
                    double rad = 40 + 20 * M.Hash2(cx - 11, cz + 53);
                    double topH = 12 + 11 * M.Hash2(cx + 71, cz + 29);
                    double gAng = 6.283 * M.Hash2(cx + 5, cz * 3 + 19);
                    double dx = x - bx, dz = z - bz;
                    double d = Math.Sqrt(dx * dx + dz * dz);
                    double u = d / rad;
                    if (u >= 1) continue;
                    double ang = Math.Atan2(dz, dx);
                    double facing = M.Clamp(Math.Abs(M.AngDiff(ang, gAng)) / 1.35, 0, 1);
                    double gProf = u < 0.45 ? 1 : 1 - M.Sstep((u - 0.45) / 0.55);
                    double sProf = u < 0.40 ? 1 : 1 - M.Sstep((u - 0.40) / 0.34);
                    if (sProf > 0 && sProf < 1) sProf = Math.Round(sProf * 5) / 5;   // террасы
                    double prof = M.Lerp(sProf, gProf, M.Sstep(facing));
                    add += topH * prof * mm;
                }
            return add;
        }
        public static double ButteCliff(double x, double z)
        {
            double mm = MesaMask(x, z);
            if (mm <= 0.05) return 0;
            double cell = 170;
            int gx = (int)Math.Floor(x / cell), gz = (int)Math.Floor(z / cell);
            for (int ox = -1; ox <= 1; ox++)
                for (int oz = -1; oz <= 1; oz++)
                {
                    int cx = gx + ox, cz = gz + oz;
                    double h1 = M.Hash2(cx * 3 + 11, cz * 5 + 7);
                    if (h1 < 0.55) continue;
                    double bx = cx * cell + 45 + 80 * M.Hash2(cx + 31, cz + 97);
                    double bz = cz * cell + 45 + 80 * M.Hash2(cx + 57, cz + 13);
                    double rad = 40 + 20 * M.Hash2(cx - 11, cz + 53);
                    double gAng = 6.283 * M.Hash2(cx + 5, cz * 3 + 19);
                    double dx = x - bx, dz = z - bz;
                    double d = Math.Sqrt(dx * dx + dz * dz);
                    double u = d / rad;
                    if (u >= 0.95) continue;
                    double ang = Math.Atan2(dz, dx);
                    if (Math.Abs(M.AngDiff(ang, gAng)) / 1.35 > 0.45) return 1;
                }
            return 0;
        }

        // Вес зоны сочленения: гауссово спадание от оси сжатия. Ось — дуга
        // (прямой под углом ang + кривизна curv*s²): реальные хребты тянутся
        // дугами, а не прямыми. sigma — полуширина зоны
        static double BeltW(double x, double z, double ang, double curv, double cx, double cz, double sigma)
        {
            double ca = Math.Cos(ang), sa = Math.Sin(ang);
            double dx = x - cx, dz = z - cz;
            double s = dx * ca + dz * sa;
            double q = -dx * sa + dz * ca - curv * s * s;
            double d = q / sigma;
            return Math.Exp(-d * d);
        }
        // Анизотропный ridged-шум: редкая частота вдоль оси сжатия, частая поперёк —
        // гребни вытягиваются вдоль оси (хребты складчатых поясов)
        static double RidgeAniso(double x, double z, double ang)
        {
            double ca = Math.Cos(ang), sa = Math.Sin(ang);
            double u = x * ca + z * sa, v = -x * sa + z * ca;
            return M.Ridged(u * 0.0008 + 11.2, v * 0.0040 + 5.5, 5);
        }

        // горы по принципам реальных: зоны сочленения (вытянутые хребты вдоль
        // оси сжатия + параллельные складчатые гребни ridge-and-valley),
        // дендритическая речная рассечённая междугребьевыми долинами,
        // ледниковые кары выше снеговой линии, передовые хилмы и предгорный
        // апрон у подножий; снежные шапки, плато ~26, кнопы, меза-бутты,
        // дюнное поле, конус вершины, чаша озера
        // Карьер открытого типа (референс — хард-эндуро Edsberg Rodeo):
        // эллиптическая чаша с террасованными бермами — 6 уступов по ~6.7 м
        // с крутыми рисберами (55% бермы ровно, 45% срез), плоское дно,
        // кромка размыта smoothstep'ом. Вычитается из итоговой высоты,
        // поэтому кнопы и бутты не торчат из чаши
        public static double QuarryCut(double x, double z, double h)
        {
            double dx = (x - QUARRY.x) / 150.0, dz = (z - QUARRY.z) / 115.0;
            double u = Math.Sqrt(dx * dx + dz * dz);
            if (u >= 1.15) return h;
            double edge = 1 - M.Sstep((u - 0.85) / 0.30);
            double v = M.Clamp((0.85 - u) / 0.50, 0, 1);   // 1 в чаше, 0 на кромке
            double k = v * 6;
            double fk = Math.Floor(k);
            double bench = (fk + M.Sstep(M.Clamp((k - fk - 0.55) / 0.45, 0, 1))) / 6.0;
            // дно clamp'нуто над морем: world-дамп 114 показал дно -10..-17 м —
            // на плато (~29 м) яма глубиной 40 м уходила под водную плоскость
            double target = Math.Max(h - 40 * bench, SEA + 1.5);
            return M.Lerp(h, target, edge);
        }

        public static double RawH(double x, double z)
        {
            double r = Math.Sqrt(x * x + z * z);
            double mask = 1 - M.Sstep((r - 740) / 200);
            // domain warp: хребты текут органично
            double wx = M.Fbm(x * 0.0009 + 4.7, z * 0.0009 + 9.1, 3) - 0.5;
            double wz = M.Fbm(x * 0.0009 - 2.3, z * 0.0009 + 6.7, 3) - 0.5;
            double qx = x + 150 * wx, qz = z + 150 * wz;
            // Орогенические зоны сжатия: две дуги, вторая пересекает первую под
            // углом — зона двух сочленений. Якорь на вершине держит массив в
            // центре острова
            double wA = BeltW(qx, qz, 0.42, 0.00028, 0.0, -30.0, 270.0);
            double wB = 0.85 * BeltW(qx, qz, 1.35, -0.00022, -260.0, 240.0, 230.0);
            // третий minor-пояс: карта не остаётся двухпоясной, ещё один
            // хребет под углом против двух первых
            double wC = 0.6 * BeltW(qx, qz, 2.2, 0.0003, 240.0, -260.0, 150.0);
            double coreD = Math.Sqrt((x - PEAK.x) * (x - PEAK.x) + (z - PEAK.z) * (z - PEAK.z));
            double amp = Math.Max(Math.Max(wA, wB), 0.8 * M.Sstep((520 - coreD) / 260));
            double rA = RidgeAniso(qx, qz, 0.42);
            double rB = RidgeAniso(qx, qz, 1.35);
            double rC = RidgeAniso(qx, qz, 2.2);
            // хребты зон + передовой хилм изотропным ridged на малой амплитуде
            // (предгорья): вне зон mountains не растёт, у подножия — апрон
            double peaks = Math.Pow(Math.Max(0, rA - 0.10), 1.45) * 300 * wA
                         + Math.Pow(Math.Max(0, rB - 0.10), 1.45) * 250 * wB
                         + Math.Pow(Math.Max(0, rC - 0.10), 1.45) * 160 * wC
                         + Math.Pow(Math.Max(0, M.Ridged(qx * 0.0011 + 11.2, qz * 0.0011 + 5.5, 5) - 0.10), 1.35) * 30 * amp;
            // складчатые гребни параллельно оси (ridge-and-valley складчатых
            // поясов): поперечная координата, заострённая синусоида
            double vA = -qx * Math.Sin(0.42) + qz * Math.Cos(0.42);
            double vB = -qx * Math.Sin(1.35) + qz * Math.Cos(1.35);
            double folds = Math.Pow(Math.Max(0, Math.Sin(vA * 0.018 + 2.2 * wx)), 1.6) * 26 * wA
                         * M.Sstep((wA - 0.3) / 0.4)
                         + Math.Pow(Math.Max(0, Math.Sin(vB * 0.016 + 1.7 * wz)), 1.6) * 22 * wB
                         * M.Sstep((wB - 0.3) / 0.4);
            double plateau = 26 + (M.Fbm(x * 0.0016 + 7.3, z * 0.0016 + 3.1, 4) - 0.5) * 14;
            double detail = (M.Fbm(x * 0.005 + 0.005 + 19.7, z * 0.005 + 27.2, 3) - 0.5) * 6;
            double h = plateau + peaks + folds + detail;
            // ---- Массив: радиальные хребты от вершины (topo-референс) —
            // спицы расходятся от пика дендритной сетью, как на карте ----
            double sC = Math.Sqrt((qx - PEAK.x) * (qx - PEAK.x) + (qz - PEAK.z) * (qz - PEAK.z));
            double aC = Math.Atan2(qz - PEAK.z, qx - PEAK.x);
            double spoke = M.Ridged(sC * 0.0025, aC * 4.0, 4);
            h += Math.Pow(Math.Max(0, spoke - 0.12), 1.3) * 95 * M.Sstep((430 - sC) / 200);
            // ---- Предгорные гряды-пальцы: радиальные гряды у подножия массива,
            // отросшие от него в равнину (центр topo-референса) ----
            double ring = M.Sstep((sC - 250) / 130) * M.Sstep((640 - sC) / 170);
            h += Math.Pow(Math.Max(0, M.Ridged(aC * 5.5, sC * 0.0022 + 3.3, 4) - 0.15), 1.3) * 80 * ring;
            // Речная рассечённость: долины в межгребьевых пространствах —
            // речная сеть зеркалит горковую (дендритическая рассечённость
            // хребта); вне зон гасится весом зоны
            double rMain = Math.Max(rA * wA, rB * wB);
            double inc = M.Clamp(1 - rMain, 0, 1);
            h -= amp * 30 * inc * inc * M.Sstep((amp - 0.35) / 0.3);
            // ---- Дендритная рассечённость: ветвящаяся сеть ложбин —
            // инвертированный ridged-шум даёт дендрит, вырез по весу ----
            double dv = M.Ridged(qx * 0.0035 + 4.4, qz * 0.0035 + 8.8, 5);
            double vm = Math.Pow(Math.Max(0, 1 - dv), 3);
            h -= vm * 24 * M.Sstep((h - 6) / 18);
            // ---- Плоские дны долин: floodplain предгорной равнины ----
            if (vm > 0.55 && h < 12) h = M.Lerp(h, 5.5, (vm - 0.55) * 2.2);
            // Ледниковая карнизация: чаши-кары у голов высоких склонов —
            // вырубается только там, где рельеф уже выше снеговой линии
            double gc = 300;
            int gcx = (int)Math.Floor(x / gc), gcz = (int)Math.Floor(z / gc);
            for (int ox = -1; ox <= 1; ox++)
                for (int oz = -1; oz <= 1; oz++)
                {
                    int cx = gcx + ox, cz = gcz + oz;
                    double h1 = M.Hash2(cx * 13 + 41, cz * 17 + 23);
                    if (h1 < 0.70) continue;
                    double bx = cx * gc + 60 + 180 * M.Hash2(cx + 31, cz + 97);
                    double bz = cz * gc + 60 + 180 * M.Hash2(cx + 57, cz + 13);
                    double dd = Math.Sqrt((x - bx) * (x - bx) + (z - bz) * (z - bz));
                    if (dd >= 70) continue;
                    double uu = dd / 70;
                    h -= 26 * Math.Pow(1 - uu * uu, 1.5) * M.Sstep((h - 38) / 22);
                }
            double mm = MesaMask(x, z);
            // скальные кнопы: хешированные бугры в средних высотах; чаша
            // озера, дюнное поле и меза-зона кнопы не берут
            double lkd = Math.Sqrt((x - LAKEC.x) * (x - LAKEC.x) + (z - LAKEC.z) * (z - LAKEC.z));
            double lakeBl = lkd < 120 ? 1 - M.Sstep((lkd - 40) / 80) : 0;
            double dmk0 = DuneMask(x, z);
            double gx = Math.Floor(x / 48), gz = Math.Floor(z / 48);
            for (int ox = -1; ox <= 1; ox++)
                for (int oz = -1; oz <= 1; oz++)
                {
                    int cx = (int)gx + ox, cz = (int)gz + oz;
                    double h1 = M.Hash2(cx, cz);
                    if (h1 < 0.80) continue;
                    if (lakeBl > 0.4 || dmk0 > 0.4 || mm > 0.35) continue;
                    double px2 = cx * 48 + 10 + 28 * M.Hash2(cx + 91, cz + 57);
                    double pz2 = cz * 48 + 10 + 28 * M.Hash2(cx + 17, cz + 233);
                    double rad = 16 + 8 * M.Hash2(cx - 5, cz + 61);
                    double ddx = x - px2, ddz = z - pz2;
                    double u2 = (ddx * ddx + ddz * ddz) / (rad * rad);
                    if (u2 >= 1) continue;
                    double q = 1 - u2;
                    h += (8 + 7 * h1) * q * q;
                }
            h += ButteAdd(x, z, mm);
            // дюнное поле: низинный патч с роллерами ~30 м
            double dm = dmk0;
            if (dm > 0.01)
            {
                double roll = 1.6 * Math.Sin(x * 0.21 + 2.0 * wx) * Math.Sin(z * 0.13 + 1.7);
                h = M.Lerp(h, 7 + roll, dm * 0.85);
            }
            double pd = Math.Sqrt((x - PEAK.x) * (x - PEAK.x) + (z - PEAK.z) * (z - PEAK.z));
            h += Math.Max(0, 1 - pd / 180) * 60;
            double ld = Math.Sqrt((x - LAKEC.x) * (x - LAKEC.x) + (z - LAKEC.z) * (z - LAKEC.z));
            if (ld < 120)
            {
                double bl = 1 - M.Sstep((ld - 40) / 80);
                h = h + (-2.5 - h) * bl;
            }
            h = QuarryCut(x, z, h);
            return mask * h - (1 - mask) - (1 - mask) * 6;
        }

        public static List<HardDef> CR_HARD = new List<HardDef>();
        public static List<GardenDef> CR_GARDENS = new List<GardenDef>();
        public static List<ObstDef> CR_OBST = new List<ObstDef>();
        public static List<double> SECTIONS = new List<double>();
        public static RangeDef FLAGQ;

        public static void InitTrack()
        {
            TRACKS = new List<Track>();
            // Пирс озера: береговая точка на восточной стороне озера —
            // маршрут проходит точно через неё (до того как строить WP)
            double bd = 1e9;
            for (double a = -1.3; a <= 1.3; a += 0.08)
                for (double rad2 = 30; rad2 <= 150; rad2 += 3)
                {
                    double lx2 = LAKEC.x + Math.Cos(a) * rad2, lz2 = LAKEC.z + Math.Sin(a) * rad2;
                    double hl = RawH(lx2, lz2);
                    if (hl < SEA + 0.25) continue;
                    double dl = Math.Abs(hl - (SEA + 0.9));
                    if (dl < bd) { bd = dl; LAKEPT.x = lx2; LAKEPT.z = lz2; LAKEPT.h = hl; }
                }
            // Скрытая колея = порядок POI-задач: пляжный старт → кромка
            // дюнного поля → пирс озера → whoops-грёнка → перевал → керфер-
            // ущелье → ритм-секция → маяк → чикейн флагов → вершина
            List<CtrlPt> WP = new List<CtrlPt> {
                new CtrlPt(SPAWN.x, SPAWN.z, 0),
                new CtrlPt(170, 560, 0),
                new CtrlPt(LAKEPT.x, LAKEPT.z, 0),
                new CtrlPt(WHO[0].x, WHO[0].z, 0),
                new CtrlPt(PASS.x, PASS.z, 0),
                new CtrlPt(KER.x, KER.z, 0),
                new CtrlPt(RHY[0].x, RHY[0].z, 0),
                new CtrlPt(LIGHT.x, LIGHT.z, 0),
                new CtrlPt(FLAGC.x, FLAGC.z, 0),
                new CtrlPt(PEAK.x, PEAK.z, 0)
            };
            // Карьер: серпантин по бермам в чашу и выезд — спираль точек
            // эллипса от кромки ко дну (вставка между LIGHT и FLAGC: колея
            // идёт через карьер, heights ниже возьмут профиль берм из RawH)
            List<CtrlPt> qsp = new List<CtrlPt>();
            for (int q = 0; q <= 6; q++)
            {
                double f = q / 6.0;
                double rr = M.Lerp(150, 45, M.Sstep(f));
                double aa = 2.6 + f * 4.2;
                qsp.Add(new CtrlPt(QUARRY.x + Math.Cos(aa) * rr, QUARRY.z + Math.Sin(aa) * rr * 0.77, 0));
            }
            qsp.Add(new CtrlPt(QUARRY.x + 165, QUARRY.z + 90, 0));
            WP.InsertRange(8, qsp);
            List<CtrlPt> route = new List<CtrlPt>();
            for (int i = 0; i < WP.Count; i++)
            {
                route.Add(WP[i]);
                if (i < WP.Count - 1)
                {
                    CtrlPt a = WP[i], b = WP[i + 1];
                    double mx2 = (a.x + b.x) / 2, mz2 = (a.z + b.z) / 2;
                    double dx = b.x - a.x, dz = b.z - a.z;
                    double LL = Math.Sqrt(dx * dx + dz * dz); if (LL == 0) LL = 1;
                    double off = M.Clamp(LL * 0.15, 20, 44) * (M.Hash2(i * 7 + 3, i * 13 + 11) < 0.5 ? -1 : 1);
                    route.Add(new CtrlPt(mx2 - dz / LL * off, mz2 + dx / LL * off, 0));
                }
            }
            Track main = MkTrack(route, 0.25);
            main.kind = "main";
            TRACKS.Add(main);
            // Высота колеи = рельеф (RawH), цепочный клэмп 0.55/2 м: маршрут
            // заведомо подъезжен; затем BuildGrid нивелирует грунт вдоль него
            for (int i = 0; i < main.PTS.Count; i++)
                main.T[i] = RawH(PTSx(main, i), PTSz(main, i));
            for (int it = 0; it < 12; it++)
                for (int i = 1; i < main.PTS.Count; i++)
                {
                    double mx = 1.1, dd = main.T[i] - main.T[i - 1];
                    if (dd > mx) { double e = (dd - mx) * 0.5; main.T[i] -= e; main.T[i - 1] += e; }
                    else if (dd < -mx) { double e2 = (-mx - dd) * 0.5; main.T[i] += e2; main.T[i - 1] -= e2; }
                }
            // Броды: пересечения маршрута с осью каньона (смена знака)
            FORDS = new List<PtH>();
            for (int i = 1; i < main.PTS.Count; i++)
            {
                double s0 = main.PTS[i - 1].x - CanyonAxisX(main.PTS[i - 1].z);
                double s1 = main.PTS[i].x - CanyonAxisX(main.PTS[i].z);
                if (s0 * s1 < 0)
                {
                    double f = s0 / (s0 - s1);
                    FORDS.Add(new PtH(M.Lerp(main.PTS[i - 1].x, main.PTS[i].x, f), M.Lerp(main.PTS[i - 1].z, main.PTS[i].z, f)));
                }
            }
            // ветка: объезд перевала (как раньше — альтернативная линия бота)
            double sPass = NearestIdx(main, PASS.x, PASS.z) * 2;
            TrackPt J1p = TrackPointAt(0, sPass - 200), J2p = TrackPointAt(0, sPass + 200);
            CtrlPt J1 = new CtrlPt(J1p.x, J1p.z, TrackFloor(0, sPass - 200));
            CtrlPt J2 = new CtrlPt(J2p.x, J2p.z, TrackFloor(0, sPass + 200));
            double TJ1 = J1.h, TJ2 = J2.h;
            double jdx = J2.x - J1.x, jdz = J2.z - J1.z, jLL = Math.Sqrt(jdx * jdx + jdz * jdz); if (jLL == 0) jLL = 1;
            CtrlPt mid = new CtrlPt((J1.x + J2.x) / 2 - jdz / jLL * 70, (J1.z + J2.z) / 2 + jdx / jLL * 70, Math.Max(TJ1, TJ2) + 4);
            Track branch = MkTrack(new List<CtrlPt> { J1, mid, J2 }, 0.4);
            branch.kind = "branch";
            TRACKS.Add(branch);
            BuildTrackGrid();

            // фичи встают на колею: позиция — точка маршрута, yaw — касательная
            RHY = new List<FeatureBox> { new FeatureBox { x = 420, z = -140, yaw = 0.35, w = 10, len = 90 } };
            int iW = NearestIdx(main, WHO[0].x, WHO[0].z);
            AlignToTrack(main, WHO[0]);
            int iRh = NearestIdx(main, RHY[0].x, RHY[0].z);
            AlignToTrack(main, RHY[0]);
            int kerI = NearestIdx(main, KER.x, KER.z);
            int k0 = Math.Max(0, kerI - 3), k1 = Math.Min(main.PTS.Count - 1, kerI + 3);
            double kdx = main.PTS[k1].x - main.PTS[k0].x, kdz = main.PTS[k1].z - main.PTS[k0].z, kL = Math.Sqrt(kdx * kdx + kdz * kdz); if (kL == 0) kL = 1;
            KER.px = kdx / kL; KER.pz = kdz / kL;
            KER.x = main.PTS[kerI].x; KER.z = main.PTS[kerI].z;
            TrackPt kf = TrackPointAt(0, kerI * 2 + 23);
            KERFAR.x = kf.x; KERFAR.z = kf.z;
            int passI = NearestIdx(main, PASS.x, PASS.z);
            PASS.x = main.PTS[passI].x; PASS.z = main.PTS[passI].z; PASS.h = main.T[passI];
            int peakI = main.PTS.Count - 1;
            PEAK.x = main.PTS[peakI].x; PEAK.z = main.PTS[peakI].z; PEAK.h = main.T[peakI];
            // флаги: чикейн вдоль колеи у FLAGC — 6 ворот через 16 м, чередуя ±6 м
            double sFlag = NearestIdx(main, FLAGC.x, FLAGC.z) * 2;
            for (int i = 0; i < FLAGS.Count; i++)
            {
                int fi2 = M.ClampI((int)Math.Round((sFlag + i * 16) / 2), 0, main.PTS.Count - 1);
                TrackPt fp = main.PTS[fi2];
                int f0 = Math.Max(0, fi2 - 3), f1 = Math.Min(main.PTS.Count - 1, fi2 + 3);
                double fdx = main.PTS[f1].x - main.PTS[f0].x, fdz = main.PTS[f1].z - main.PTS[f0].z;
                double fL = Math.Sqrt(fdx * fdx + fdz * fdz); if (fL == 0) fL = 1;
                double side = (i % 2 != 0 ? 1 : -1) * 6;
                FLAGS[i].x = fp.x - fdz / fL * side;
                FLAGS[i].z = fp.z + fdx / fL * side;
            }
            FLAGQ = new RangeDef { t0 = sFlag - 25, t1 = sFlag + 105 };
            // верстак: 80 м от спавна вдоль колеи, сбоку 5 м
            int wI = 40;
            int w0 = Math.Max(0, wI - 3), w1 = Math.Min(main.PTS.Count - 1, wI + 3);
            double wdx = main.PTS[w1].x - main.PTS[w0].x, wdz = main.PTS[w1].z - main.PTS[w0].z;
            double wL = Math.Sqrt(wdx * wdx + wdz * wdz); if (wL == 0) wL = 1;
            TrackPt wp2 = main.PTS[wI];
            WBENCH.x = wp2.x - wdz / wL * 5;
            WBENCH.z = wp2.z + wdx / wL * 5;

            // ---- препятствия открытого рельефа: бугры на колее, каменные
            // сады кругами, валуны и брёвна. Тихие зоны: старт, whoops, ритм,
            // керфер, флаги, вершина, броды
            CR_HARD = new List<HardDef>(); CR_OBST = new List<ObstDef>();
            OBST = new List<ObstB>();
            List<double> placedH = new List<double>();
            double Lmain = main.len;
            int iRh2 = NearestIdx(main, RHY[0].x, RHY[0].z);
            RangeDef[] quiet = {
                new RangeDef { t0 = -20, t1 = 100 },
                new RangeDef { t0 = iW * 2 - 15, t1 = iW * 2 + WHO[0].len + 15 },
                new RangeDef { t0 = iRh2 * 2 - 15, t1 = iRh2 * 2 + RHY[0].len + 15 },
                new RangeDef { t0 = kerI * 2 - 30, t1 = kerI * 2 + KER.len + 35 },
                new RangeDef { t0 = sFlag - 25, t1 = sFlag + 105 },
                new RangeDef { t0 = Lmain - 95, t1 = Lmain + 20 }
            };
            Func<double, bool> nearFord = (t) =>
            {
                TrackPt tp = TrackPointAt(0, t);
                for (int i = 0; i < FORDS.Count; i++)
                {
                    double fdx = tp.x - FORDS[i].x, fdz = tp.z - FORDS[i].z;
                    if (fdx * fdx + fdz * fdz < 36 * 36) return true;
                }
                return false;
            };
            Func<double, bool> inQ = t =>
            {
                for (int k = 0; k < quiet.Length; k++) if (t > quiet[k].t0 && t < quiet[k].t1) return true;
                return nearFord(t);
            };
            Func<double, double, double> shiftClear = (t, len) =>
            {
                for (int k = 0; k < 10; k++)
                {
                    bool ok = true;
                    for (int q2 = 0; q2 < quiet.Length; q2++) if (t < quiet[q2].t1 && t + len > quiet[q2].t0) { ok = false; break; }
                    if (ok) return t;
                    t += 80;
                }
                return t;
            };
            // каменные сады: круги вокруг точек колеи (траверс мез)
            double[] gfr = { 0.20, 0.45, 0.70 };
            for (int k2 = 0; k2 < 3; k2++)
            {
                double gl = 70 + M.Hash2(k2 * 13 + 1, k2 * 7 + 3) * 50;
                double gt = shiftClear(Lmain * gfr[k2] + (M.Hash2(k2 * 5 + 2, k2 * 11 + 7) - 0.5) * 60, gl);
                int gi = M.ClampI((int)Math.Round(gt / 2), 0, main.PTS.Count - 1);
                TrackPt gp = main.PTS[gi];
                int g0 = Math.Max(0, gi - 3), g1 = Math.Min(main.PTS.Count - 1, gi + 3);
                double gax = main.PTS[g1].x - main.PTS[g0].x, gaz = main.PTS[g1].z - main.PTS[g0].z;
                double gaL = Math.Sqrt(gax * gax + gaz * gaz); if (gaL == 0) gaL = 1;
                CR_GARDENS.Add(new GardenDef { x = gp.x, z = gp.z, r = gl / 2 + 12, ph = M.Hash2(k2 * 17 + 3, k2 * 29 + 5) * 6.283, ax = gax / gaL, az = gaz / gaL });
            }
            Func<double, bool> inG = t =>
            {
                for (int q3 = 0; q3 < CR_GARDENS.Count; q3++)
                {
                    GardenDef G = CR_GARDENS[q3];
                    TrackPt tp = TrackPointAt(0, t);
                    double gdx = tp.x - G.x, gdz = tp.z - G.z;
                    if (gdx * gdx + gdz * gdz < (G.r + 8) * (G.r + 8)) return true;
                }
                return false;
            };
            // блокирующие препятствия: 5 спец-расстановок + мелкие камни вдоль колеи
            double[][] hardSpec = {
                new double[]{0.10, 0, 5, 2.4, 7.5, 5},      // fr, s, r, h, gapS, gapW (dome)
                new double[]{0.24, 0, 0, 2.0, 0, 0},        // ridge (ступень на линии)
                new double[]{0.47, 4.5, 3.2, 2.3, 0, 2.6},  // double
                new double[]{0.65, 0, 0, 2.2, 0, 0},        // ridge
                new double[]{0.86, 2.5, 5, 2.5, -6.2, 7.5}  // dome
            };
            for (int kH = 0; kH < hardSpec.Length; kH++)
            {
                double[] HS = hardSpec[kH];
                bool isRidge = HS[2] == 0, isDouble = kH == 2;
                double r = isRidge ? 1.2 : HS[2];
                double ext = isRidge ? 2 * r + 4 : 2 * HS[2] + 4;
                double ht0 = Lmain * HS[0] + (M.Hash2(kH * 29 + 3, kH * 53 + 7) - 0.5) * 60;
                for (int gH = 0; gH < 24; gH++) { if (!inQ(ht0) && !inQ(ht0 + ext) && !inG(ht0) && !inG(ht0 + ext)) break; ht0 += 70; }
                placedH.Add(ht0 + ext / 2);
                if (isDouble)
                {
                    CR_HARD.Add(new HardDef { t = ht0, s = HS[1], r = HS[2], h = HS[3], gapS = 0, gapW = HS[5], ridge = false });
                    CR_HARD.Add(new HardDef { t = ht0, s = -HS[1], r = HS[2], h = HS[3], gapS = 0, gapW = HS[5], ridge = false });
                }
                else if (isRidge)
                    CR_HARD.Add(new HardDef { t = ht0, s = 0, rt = 1.2, h = HS[3], gapS = 0, gapW = 0, ridge = true });
                else
                    CR_HARD.Add(new HardDef { t = ht0, s = HS[1], r = HS[2], h = HS[3], gapS = HS[4], gapW = HS[5], ridge = false });
            }
            for (int kS = 0; kS < 70; kS++)
            {
                double st = 25 + kS * (Lmain - 60) / 70.0 + (M.Hash2(kS * 31 + 5, kS * 17 + 11) - 0.5) * 20;
                bool ok = !inQ(st) && !inQ(st - 4) && !inQ(st + 4) && !inG(st);
                if (!ok) continue;
                double ss = (M.Hash2(kS * 23 + 3, kS * 13 + 1) - 0.5) * 12;
                double rr = 1.3 + M.Hash2(kS * 19 + 7, kS * 11 + 2) * 0.9;
                CR_HARD.Add(new HardDef { t = st, s = ss, r = rr, h = 0.5 + M.Hash2(kS * 29 + 1, kS * 7 + 9) * 0.4, gapS = 0, gapW = 0, ridge = false });
                placedH.Add(st);
            }
            // валуны и брёвна (видимые пропсы + бугры)
            for (int k2 = 0; k2 < 9; k2++)
            {
                double bt = Lmain * (0.07 + k2 * 0.105) + (M.Hash2(k2 * 3 + 7, k2 * 19 + 2) - 0.5) * 40;
                bool blocked = inQ(bt) || inG(bt);
                if (blocked) continue;
                CR_OBST.Add(new ObstDef { t = bt, s = (M.Hash2(k2 * 23 + 5, k2 * 31 + 9) - 0.5) * 13, h = 0.8 + M.Hash2(k2 * 29 + 3, k2 * 37 + 11) * 0.7, r = 2.3 + M.Hash2(k2 * 41 + 7, k2 * 43 + 2) * 1.2, log = false });
            }
            for (int k2 = 0; k2 < 5; k2++)
            {
                double lt = Lmain * (0.15 + k2 * 0.19) + (M.Hash2(k2 * 11 + 5, k2 * 13 + 3) - 0.5) * 30;
                bool blocked2 = inQ(lt) || inG(lt);
                if (blocked2) continue;
                CR_OBST.Add(new ObstDef { t = lt, s = 0, h = 0.5 + M.Hash2(k2 * 19 + 7, k2 * 23 + 5) * 0.25, r = 0.9, log = true });
            }
            // мировые координаты препятствий
            for (int kW = 0; kW < CR_HARD.Count; kW++)
            {
                HardDef HW = CR_HARD[kW];
                int iWp = M.ClampI((int)Math.Round(HW.t / 2), 0, main.PTS.Count - 1);
                int ia = Math.Max(0, iWp - 1), ib = Math.Min(main.PTS.Count - 1, iWp + 1);
                double hdx = main.PTS[ib].x - main.PTS[ia].x, hdz = main.PTS[ib].z - main.PTS[ia].z;
                double hdl = Math.Sqrt(hdx * hdx + hdz * hdz); if (hdl == 0) hdl = 1;
                hdx /= hdl; hdz /= hdl;
                HW.x = main.PTS[iWp].x - hdz * HW.s;
                HW.z = main.PTS[iWp].z + hdx * HW.s;
            }
            for (int kW = 0; kW < CR_OBST.Count; kW++)
            {
                ObstDef OW = CR_OBST[kW];
                int iWp = M.ClampI((int)Math.Round(OW.t / 2), 0, main.PTS.Count - 1);
                int ia = Math.Max(0, iWp - 1), ib = Math.Min(main.PTS.Count - 1, iWp + 1);
                double hdx = main.PTS[ib].x - main.PTS[ia].x, hdz = main.PTS[ib].z - main.PTS[ia].z;
                double hdl = Math.Sqrt(hdx * hdx + hdz * hdz); if (hdl == 0) hdl = 1;
                hdx /= hdl; hdz /= hdl;
                OW.x = main.PTS[iWp].x - hdz * OW.s;
                OW.z = main.PTS[iWp].z + hdx * OW.s;
            }
            // бакеты ObstH: бугры + сады
            for (int kW = 0; kW < CR_HARD.Count; kW++)
            {
                HardDef HW = CR_HARD[kW];
                OBST.Add(new ObstB { x = HW.x, z = HW.z, r = HW.ridge ? HW.rt : HW.r, h = HW.h, kind = 0 });
            }
            for (int kW = 0; kW < CR_OBST.Count; kW++)
            {
                ObstDef OW = CR_OBST[kW];
                OBST.Add(new ObstB { x = OW.x, z = OW.z, r = OW.r, h = OW.h, kind = 0 });
            }
            for (int kW = 0; kW < CR_GARDENS.Count; kW++)
            {
                GardenDef G = CR_GARDENS[kW];
                OBST.Add(new ObstB { x = G.x, z = G.z, r = G.r, h = 0, ph = G.ph, ax = G.ax, az = G.az, kind = 2 });
            }
            obstGrid = new List<List<int>>();
            for (int c = 0; c < TGRID_N * TGRID_N; c++) obstGrid.Add(null);
            for (int oi = 0; oi < OBST.Count; oi++)
            {
                ObstB B = OBST[oi];
                int c0 = Tcell(B.x - B.r - 6), c1 = Tcell(B.x + B.r + 6);
                int d0 = Tcell(B.z - B.r - 6), d1 = Tcell(B.z + B.r + 6);
                for (int gx = c0; gx <= c1; gx++)
                    for (int gz = d0; gz <= d1; gz++)
                    {
                        int gi = gx * TGRID_N + gz;
                        if (obstGrid[gi] == null) obstGrid[gi] = new List<int>();
                        obstGrid[gi].Add(oi);
                    }
            }
            // секции: респавн к началу ближайшей секции позади
            SECTIONS = new List<double>();
            for (double sS = 60; sS < Lmain - 60; sS += 100) SECTIONS.Add(sS);
            for (int kH = 0; kH < CR_HARD.Count; kH++)
            {
                HardDef HSp = CR_HARD[kH];
                SECTIONS.Add(Math.Max(20, HSp.t - (HSp.ridge ? HSp.rt : HSp.r) - 16));
            }
            for (int kF = 0; kF < FORDS.Count; kF++)
            {
                int fi3 = NearestIdx(main, FORDS[kF].x, FORDS[kF].z);
                SECTIONS.Add(Math.Max(20, fi3 * 2 - 14));
            }
            SECTIONS.Sort();
            InitPads();
        }

        static double PTSx(Track TR, int i) { return TR.PTS[i].x; }
        static double PTSz(Track TR, int i) { return TR.PTS[i].z; }

        // площадки-пендинги: спавн, верстак, пирс, whoops, ритм, керфер,
        // маяк, флаги, вершина — выравнивание грунта под POI
        public static void InitPads()
        {
            Track TR = TRACKS[0];
            Func<int, double> Th = i => TR.T[M.ClampI(i, 0, TR.T.Count - 1)];
            int iSpawn = NearestIdx(TR, SPAWN.x, SPAWN.z);
            int iWb = NearestIdx(TR, WBENCH.x, WBENCH.z);
            int iW = NearestIdx(TR, WHO[0].x, WHO[0].z);
            int iRh = NearestIdx(TR, RHY[0].x, RHY[0].z);
            int iK = NearestIdx(TR, KER.x, KER.z);
            int iL = NearestIdx(TR, LIGHT.x, LIGHT.z);
            int iF = NearestIdx(TR, FLAGC.x, FLAGC.z);
            int iP = TR.PTS.Count - 1;
            PADS = new List<PadDef>
            {
                new PadDef { x = SPAWN.x, z = SPAWN.z, r = 30, h = Th(iSpawn), s = 0 },
                new PadDef { x = WBENCH.x, z = WBENCH.z, h = Th(iWb), r = 12, s = 0 },
                new PadDef { x = LAKEPT.x, z = LAKEPT.z, r = 18, h = LAKEPT.h, s = 0 },
                new PadDef { x = TrackPointAt(0, iW * 2 + 30).x, z = TrackPointAt(0, iW * 2 + 30).z, r = 48, h = Th(iW + 15), s = 0 },
                new PadDef { x = TrackPointAt(0, iRh * 2 + 45).x, z = TrackPointAt(0, iRh * 2 + 45).z, r = 62, h = Th(iRh + 23), s = 0 },
                new PadDef { x = TrackPointAt(0, iK * 2 - 8).x, z = TrackPointAt(0, iK * 2 - 8).z, r = 30, h = Th(iK), s = 0 },
                new PadDef { x = LIGHT.x, z = LIGHT.z, r = 20, h = Th(iL), s = 0 },
                new PadDef { x = FLAGC.x, z = FLAGC.z, r = 30, h = Th(iF), s = 0 },
                new PadDef { x = TrackPointAt(0, iP * 2 - 10).x, z = TrackPointAt(0, iP * 2 - 10).z, r = 28, h = Th(iP - 5), s = 0 }
            };
        }

        // поляны: спавн, верстак, маяк и все цели задач
        public static void InitClear(List<PtH> taskTargets)
        {
            CLEAR = new List<ClearDef>
            {
                new ClearDef { x = SPAWN.x, z = SPAWN.z, r = 30 },
                new ClearDef { x = WBENCH.x, z = WBENCH.z, r = 16 },
                new ClearDef { x = LIGHT.x, z = LIGHT.z, r = 16 }
            };
            for (int i = 0; i < taskTargets.Count; i++)
                CLEAR.Add(new ClearDef { x = taskTargets[i].x, z = taskTargets[i].z, r = 26 });
        }

        public static double BaseH(double x, double z)
        {
            double h = RawH(x, z);
            for (int i = 0; i < PADS.Count; i++)
            {
                PadDef P = PADS[i];
                double d = Math.Sqrt((x - P.x) * (x - P.x) + (z - P.z) * (z - P.z));
                if (d >= P.r) continue;
                if (P.s != 0)
                {
                    double t2 = M.Clamp((d - P.r * 0.4) / (P.r * 0.6), 0, 1);
                    double g2 = 1 - M.Sstep(t2);
                    double ch = P.h - Math.Max(0, d - P.r * 0.4) * P.s;
                    h = h + (ch - h) * g2;
                    continue;
                }
                double f = 1 - M.Sstep(M.Clamp((d - P.r * 0.55) / (P.r * 0.45), 0, 1));
                h = h + (P.h - h) * f;
            }
            return h;
        }

        public static double FeatureH(double x, double z, double corrD)
        {
            double add = 0;
            for (int i = 0; i < RHY.Count; i++)
            {
                FeatureBox R = RHY[i];
                double t = (x - R.x) * Math.Cos(R.yaw) + (z - R.z) * Math.Sin(R.yaw);
                double s = -(x - R.x) * Math.Sin(R.yaw) + (z - R.z) * Math.Cos(R.yaw);
                if (t >= 0 && t <= R.len && Math.Abs(s) <= R.w)
                {
                    double ph = t % 18;
                    double hgt = 0;
                    if (ph < 7) hgt = 3.5 * Math.Pow(ph / 7, 1.5);
                    else if (ph < 13) hgt = 3.5;
                    else if (ph < 14) hgt = 3.5 * (14 - ph);
                    double env = 1 - M.Sstep((Math.Abs(s) - (R.w - 3)) / 3);
                    add += hgt * env;
                }
            }
            for (int i = 0; i < WHO.Count; i++)
            {
                FeatureBox R = WHO[i];
                double t = (x - R.x) * Math.Cos(R.yaw) + (z - R.z) * Math.Sin(R.yaw);
                double s = -(x - R.x) * Math.Sin(R.yaw) + (z - R.z) * Math.Cos(R.yaw);
                if (t >= 0 && t <= R.len && Math.Abs(s) <= R.w)
                {
                    double env = 1 - M.Sstep((Math.Abs(s) - (R.w - 2)) / 2);
                    double tp = ((t % 6.5) + 6.5) % 6.5;
                    add += 1.05 * Math.Pow(Math.Sin(Math.PI * tp / 6.5), 2) * env;
                }
            }
            SegDist sd = M.SegDist2(x, z, RAV.ax, RAV.az, RAV.bx, RAV.bz);
            if (sd.d < RAV.w)
            {
                double cut = RAV.depth * (1 - M.Sstep(sd.d / RAV.w));
                double bh = BaseH(x, z);
                if (bh - cut < SEA + 0.8) cut = bh - (SEA + 0.8);
                add -= cut;
            }
            {
                double t = (x - KER.x) * KER.px + (z - KER.z) * KER.pz + 15;
                if (t >= 0 && t <= KER.len)
                {
                    double s = -(x - KER.x) * KER.pz + (z - KER.z) * KER.px;
                    double hgt = 0;
                    if (t < 12) hgt = 7 * Math.Pow(t / 12, 1.5);
                    else if (t < 24) hgt = 7;
                    else if (t < 26) hgt = 7 * (26 - t) / 2;
                    double env = 1 - M.Sstep((Math.Abs(s) - 3.5) / 2);
                    add += hgt * env;
                }
            }
            return add;
        }

        // половина пола в точке t: без коридора — просто константа
        public static double FloorHalfAt(double t) { return FLOOR_HALF; }
        public static bool HardWallNear(double x, double z)
        {
            for (int i = 0; i < CR_HARD.Count; i++)
            {
                HardDef H3 = CR_HARD[i];
                if (H3.ridge) continue;
                if (Math.Sqrt((x - H3.x) * (x - H3.x) + (z - H3.z) * (z - H3.z)) < H3.r + 0.8) return true;
            }
            return false;
        }

        // бугры/сады открытого рельефа по бакетам
        public static double ObstH(double x, double z)
        {
            if (obstGrid.Count == 0) return 0;
            double r = 0;
            int cx = Tcell(x), cz = Tcell(z);
            for (int gx = cx - 1; gx <= cx + 1; gx++)
            {
                if (gx < 0 || gx >= TGRID_N) continue;
                for (int gz = cz - 1; gz <= cz + 1; gz++)
                {
                    if (gz < 0 || gz >= TGRID_N) continue;
                    List<int> arr = obstGrid[gx * TGRID_N + gz];
                    if (arr == null) continue;
                    for (int k = 0; k < arr.Count; k++)
                    {
                        ObstB B = OBST[arr[k]];
                        double dx = x - B.x, dz = z - B.z;
                        double d = Math.Sqrt(dx * dx + dz * dz);
                        if (B.kind == 0)
                        {
                            if (d < B.r) r += B.h * M.Sstep((1 - d / B.r - 0.45) / 0.25);
                        }
                        else
                        {
                            if (d < B.r)
                            {
                                double u = d / B.r;
                                double env = M.Sstep(u * 4) * M.Sstep((1 - u) * 4);
                                double t = dx * B.ax + dz * B.az;
                                double s = -dx * B.az + dz * B.ax;
                                r -= env * 0.4;
                                r += env * (0.80 * Math.Abs(Math.Sin(t * 0.90 + s * 0.37 + B.ph)) * Math.Abs(Math.Sin(t * 0.53 - s * 0.71 + B.ph * 2))
                                          + 0.35 * Math.Abs(Math.Sin(t * 1.31 - s * 0.53 + B.ph * 3)));
                            }
                        }
                    }
                }
            }
            return r;
        }

        public static double TerrainH(double x, double z)
        {
            double feat = FeatureH(x, z, 1e9);
            double h = BaseH(x, z) + feat + ObstH(x, z) + RockRelief(x, z) * 0.7;
            return CanyonCut(x, z, h);
        }

        // ---- Сетка высот ----
        public static float[] HG = new float[0];
        public static float[] CLIFF = new float[0];
        public static bool[] FEAT = new bool[0];
        // поле расстояния до скрытой колеи (TrackFrame2 в центре каждой ячейки
        // 2 м): вершинный цикл террейна (4.2 млн вершин) звал TrackFrame2 на
        // каждую — ~90 проверок сегментов, это было 6 с groundMesh (BOOT-T
        // verts). SurfFromH теперь берёт d bilinearly из TRKD — одна выборка
        public static float[] TRKD = new float[0];

        public static void BuildGrid(List<PtH> taskTargets)
        {
            // точечные таймеры фаз: Parallel.For по ячейкам не дал ускорения —
            // видно ли, какая часть BuildGrid на самом деле дорогая
            var swb = System.Diagnostics.Stopwatch.StartNew();
            InitTrack();
            UnityEngine.Debug.Log("BOOT-T bTrack " + swb.ElapsedMilliseconds);
            // поле колеи один раз по ячейкам 2 м (1 млн TrackFrame2 вместо
            // ~8 млн в вершинном цикле) — см. комментарий к TRKD
            TRKD = new float[N * N];
            M.PFor(0, N, iz =>
            {
                double z = iz * CELL - HALF;
                for (int ix = 0; ix < N; ix++)
                    TRKD[iz * N + ix] = (float)TrackFrame2(ix * CELL - HALF, z).d;
                if ((iz & 127) == 0) UnityEngine.Debug.Log("BOOT-T trkD row " + iz + " " + swb.ElapsedMilliseconds);
            });
            UnityEngine.Debug.Log("BOOT-T bTrkD " + swb.ElapsedMilliseconds);
            HG = new float[N * N];
            CLIFF = new float[N * N];
            FEAT = new bool[N * N];
            // строки сетки независимы (каждая ячейка — чистая аналитика от
            // (x,z)), поэтому Parallel.For: те же числа, но на ядрах. На WebGL
            // IL2CPP однопоточный — там Parallel.For просто последовательно
            M.PFor(0, N, iz =>
            {
                double z = iz * CELL - HALF;
                for (int ix = 0; ix < N; ix++)
                {
                    double x = ix * CELL - HALF;
                    double feat = FeatureH(x, z, 1e9);
                    double h = BaseH(x, z) + feat + ObstH(x, z) + RockRelief(x, z) * 0.7;
                    h = CanyonCut(x, z, h);
                    int k = iz * N + ix;
                    HG[k] = (float)h;
                    FEAT[k] = Math.Abs(feat) > 0.02;
                    CLIFF[k] = (float)Math.Max(ButteCliff(x, z), CanyonCliff(x, z));
                }
            });
            UnityEngine.Debug.Log("BOOT-T bCells " + swb.ElapsedMilliseconds);
            SlopeLimit();
            UnityEngine.Debug.Log("BOOT-T bSlope " + swb.ElapsedMilliseconds);
            RouteSmooth();
            UnityEngine.Debug.Log("BOOT-T bRoute " + swb.ElapsedMilliseconds);
            // после нивелиации переснять высоты POI задач
            PASS.h = HAt(PASS.x, PASS.z);
            PEAK.h = HAt(PEAK.x, PEAK.z);
            LAKEPT.h = HAt(LAKEPT.x, LAKEPT.z);
            CalibJungle();
            InitClear(taskTargets);
            FindCaches();
            UnityEngine.Debug.Log("BOOT-T bRest " + swb.ElapsedMilliseconds);
        }

        // глобальный лимит уклона 0.72: грунт подъезжен везде, кроме уступов
        // мез (CLIFF) и фич-бампов (FEAT). Gauss-Seidel, 8 проходов
        public static void SlopeLimit()
        {
            const double RMAX = 0.85;
            double ms = RMAX * CELL;
            for (int pass = 0; pass < 8; pass++)
                for (int iz = 1; iz < N - 1; iz++)
                    for (int ix = 1; ix < N - 1; ix++)
                {
                    int k = iz * N + ix;
                    if (CLIFF[k] > 0.4f || FEAT[k]) continue;
                    for (int d = 0; d < 4; d++)
                    {
                        int nb = d == 0 ? k + 1 : (d == 1 ? k - 1 : (d == 2 ? k + N : k - N));
                        if (CLIFF[nb] > 0.4f || FEAT[nb]) continue;
                        double diff = HG[nb] - HG[k];
                        if (diff > ms) { double e = (diff - ms) * 0.5; HG[k] += (float)e; HG[nb] -= (float)e; }
                        else if (diff < -ms) { double e = (-diff - ms) * 0.5; HG[k] -= (float)e; HG[nb] += (float)e; }
                    }
                }
        }

        // нивелиация вдоль скрытой колеи: T2 = грунт на маршруте минус бампы
        // фич; цепочный клэмп 0.575; затем мягкое притягивание ±28 м к T2
        // (без стен и пола — маршрут остаётся невидимой тропой)
        public static void RouteSmooth()
        {
            Track TR = TRACKS[0];
            int np = TR.PTS.Count;
            double[] T2 = new double[np];
            for (int i = 0; i < np; i++)
                T2[i] = HAt(TR.PTS[i].x, TR.PTS[i].z) - FeatureH(TR.PTS[i].x, TR.PTS[i].z, 1e9);
            for (int pass = 0; pass < 8; pass++)
            {
                bool moved = false;
                for (int i = 1; i < np; i++)
                {
                    double dd = T2[i] - T2[i - 1];
                    if (dd > 1.15) { double e = (dd - 1.15) * 0.5; T2[i] -= e; T2[i - 1] += e; moved = true; }
                    else if (dd < -1.15) { double e2 = (-1.15 - dd) * 0.5; T2[i] += e2; T2[i - 1] -= e2; moved = true; }
                }
                if (!moved) break;
            }
            for (int i = 0; i < np; i++) TR.T[i] = T2[i];
            for (int sweep = 0; sweep < 4; sweep++)
                for (int i = 0; i < np; i += 2)
                {
                    TrackPt p = TR.PTS[i];
                    int ix0 = M.ClampI((int)Math.Floor((p.x - 28 + HALF) / CELL), 0, N - 1);
                    int ix1 = M.ClampI((int)Math.Floor((p.x + 28 + HALF) / CELL), 0, N - 1);
                    int iz0 = M.ClampI((int)Math.Floor((p.z - 28 + HALF) / CELL), 0, N - 1);
                    int iz1 = M.ClampI((int)Math.Floor((p.z + 28 + HALF) / CELL), 0, N - 1);
                    for (int ix = ix0; ix <= ix1; ix++)
                        for (int iz = iz0; iz <= iz1; iz++)
                        {
                            int k = iz * N + ix;
                            if (FEAT[k]) continue;
                            double dx = ix * CELL - HALF - p.x, dz = iz * CELL - HALF - p.z;
                            double dist = Math.Sqrt(dx * dx + dz * dz);
                            double w = 1 - SstepW(dist);
                            if (w <= 0) continue;
                            HG[k] += (float)((T2[i] - HG[k]) * w * 0.35);
                        }
                }
        }

        static double SstepW(double dist) { return M.Sstep((dist - 9) / 19); }

        // тайники: пять секретных точек на острове, детерминировано от мира
        public static bool PushCache(double x, double z, string n)
        {
            for (int i = 0; i < Caches.CACHES.Count; i++)
                if (Math.Sqrt((x - Caches.CACHES[i].x) * (x - Caches.CACHES[i].x) + (z - Caches.CACHES[i].z) * (z - Caches.CACHES[i].z)) < 25) return false;
            Caches.CACHES.Add(new CacheDef { x = x, z = z, n = n });
            return true;
        }
        public static void FindCaches()
        {
            Caches.CACHES = new List<CacheDef>();
            PushCache(PEAK.x, PEAK.z, "вершина");
            PushCache(PASS.x, PASS.z, "перевал");
            double bx = 0, bz = 0, bv = -1;
            for (double x = -640; x <= 640; x += 8)
                for (double z = -640; z <= 640; z += 8)
                {
                    double h = HAt(x, z);
                    if (h < 2.2 || h > 26) continue;
                    V2 g = GradAt(x, z);
                    double sl = Math.Sqrt(g.x * g.x + g.z * g.z);
                    if (sl > 0.34) continue;
                    double jm = JungleMask(x, z, h, sl);
                    if (jm > bv) { bv = jm; bx = x; bz = z; }
                }
            if (bv > 0.35) PushCache(bx, bz, "джунгли");
            double sx = 0, sz = 0, sd = -1;
            for (double r = 740; r <= 930; r += 6)
                for (double a = 0; a < 6.28; a += 0.13)
                {
                    double x2 = Math.Cos(a) * r, z2 = Math.Sin(a) * r, h2 = HAt(x2, z2);
                    if (h2 < SEA + 0.2 || h2 > 2.6) continue;
                    double d2 = Math.Sqrt((x2 - SPAWN.x) * (x2 - SPAWN.x) + (z2 - SPAWN.z) * (z2 - SPAWN.z));
                    if (d2 > sd) { sd = d2; sx = x2; sz = z2; }
                }
            if (sd > 0) PushCache(sx, sz, "пляж");
            double lx = LAKEPT.x, lz = LAKEPT.z, gx = lx, gz = lz, ld = 1e9;
            for (double ox = -48; ox <= 48; ox += 4)
                for (double oz = -48; oz <= 48; oz += 4)
                {
                    double h3 = HAt(lx + ox, lz + oz);
                    if (h3 < SEA || h3 > SEA + 1.4) continue;
                    double d3 = Math.Sqrt(ox * ox + oz * oz);
                    if (d3 < ld) { ld = d3; gx = lx + ox; gz = lz + oz; }
                }
            if (ld < 1e9) PushCache(gx, gz, "озеро");
            FeatureBox[] fb = new FeatureBox[]
            {
                new FeatureBox { x = FLAGC.x, z = FLAGC.z },
                new FeatureBox { x = RHY[0].x + 45, z = RHY[0].z + 18 },
                new FeatureBox { x = WHO[0].x, z = WHO[0].z }
            };
            for (int fi = 0; fi < fb.Length && Caches.CACHES.Count < 5; fi++) PushCache(fb[fi].x, fb[fi].z, new string[] { "флаги", "ритм", "гребёнка" }[fi]);
        }
        public static int CacheCount()
        {
            int n = 0;
            for (int i = 0; i < Caches.CacheGot.Length; i++) if (Caches.CacheGot[i]) n++;
            return n;
        }
        // Высота в точке (м): ДЕФОРМИРОВАННАЯ поверхность = база −
        // TerrainDeformation.OffsetAt(x,z) (cut−berm, этап 4в §13.1). Лучи
        // подвески (SuspDist), нормали (gSusp) и геометрия контакта видят
        // деформированный грунт — «HAt-сетка получает смещение деформации»
        // (уровень физики; выбран, потому что вся существующая схема контакта
        // читает HAt). Быстрый путь: деформации нет (any=false) — базовая
        // высота без выборок ячеек (baseline-сценарии не платят).
        public static float HAt(double x, double z)
        {
            float b = BaseHAt(x, z);
            float off = TerrainDeformation.OffsetAt(x, z);
            return off == 0f ? b : b - off;
        }
        // Базовая (до деформации) высота — билинейная от HG (или аналитический
        // рельеф до BuildGrid). Используется классификацией поверхностей
        // (SurfaceIdx — чтобы класс не переворачивался внутри колеи) и полем
        // влажности (TerrainWetness: близость воды по базовому рельефу).
        public static float BaseHAt(double x, double z)
        {
            if (HG.Length == 0)
            {
                // до BuildGrid: аналитический рельеф (сетка ещё пуста)
                if (trackGrid.Count == 0) { InitTrack(); BuildTrackGrid(); }
                return (float)TerrainH(x, z);
            }
            double fx = (x + HALF) / CELL, fz = (z + HALF) / CELL;
            int ix = M.ClampI((int)Math.Floor(fx), 0, N - 2), iz = M.ClampI((int)Math.Floor(fz), 0, N - 2);
            double tx = fx - ix, tz = fz - iz;
            int i0 = iz * N + ix;
            return (float)M.Lerp(M.Lerp(HG[i0], HG[i0 + 1], tx), M.Lerp(HG[i0 + N], HG[i0 + N + 1], tx), tz);
        }
        public static V2 GradAt(double x, double z)
        {
            double e = CELL;
            return new V2((HAt(x + e, z) - HAt(x - e, z)) / (2 * e), (HAt(x, z + e) - HAt(x, z - e)) / (2 * e));
        }
        public static double WetAt(double x, double z) { return M.Fbm(x * 0.004 + 91.7, z * 0.004 + 57.3, 2); }
        public static bool InZone(double x, double z)
        {
            for (int i = 0; i < RHY.Count; i++)
            {
                FeatureBox R = RHY[i];
                double t = (x - R.x) * Math.Cos(R.yaw) + (z - R.z) * Math.Sin(R.yaw);
                double s = -(x - R.x) * Math.Sin(R.yaw) + (z - R.z) * Math.Cos(R.yaw);
                if (t >= 0 && t <= R.len && Math.Abs(s) <= R.w + 2) return true;
            }
            for (int i = 0; i < WHO.Count; i++)
            {
                FeatureBox R = WHO[i];
                double t = (x - R.x) * Math.Cos(R.yaw) + (z - R.z) * Math.Sin(R.yaw);
                double s = -(x - R.x) * Math.Sin(R.yaw) + (z - R.z) * Math.Cos(R.yaw);
                if (t >= 0 && t <= R.len && Math.Abs(s) <= R.w + 2) return true;
            }
            return false;
        }
        public static int SurfFromH(double x, double z, double h, double sl)
        {
            // PhysicsTestTrack: окрашенная сетка главнее классификации по
            // рельефу (см. объявление TSURF) — nearest по ячейке HG
            if (TSURF != null)
            {
                int ix = M.ClampI((int)Math.Floor((x + HALF) / CELL), 0, N - 1);
                int iz = M.ClampI((int)Math.Floor((z + HALF) / CELL), 0, N - 1);
                return M.ClampI((int)TSURF[iz * N + ix], 0, LOOSE);
            }
            if (h < SEA + 0.05) return WATER;
            // тропа 10 м вдоль скрытой колеи: расстояние до трека из
            // предрасчитанного поля TRKD (bilinear, как HAt); до BuildGrid
            // поля нет — запасной путь через TrackFrame2
            if (TRKD.Length == N * N)
            {
                double fx = (x + HALF) / CELL, fz = (z + HALF) / CELL;
                int ix = M.ClampI((int)Math.Floor(fx), 0, N - 2), iz = M.ClampI((int)Math.Floor(fz), 0, N - 2);
                double tx = fx - ix, tz = fz - iz;
                int i0 = iz * N + ix;
                double d = M.Lerp(M.Lerp(TRKD[i0], TRKD[i0 + 1], tx), M.Lerp(TRKD[i0 + N], TRKD[i0 + N + 1], tx), tz);
                if (d < 5) return DIRT;
            }
            else
            {
                TrackFrame tf = TrackFrame2(x, z);
                if (tf.ti >= 0 && tf.d < 5) return DIRT;
            }
            if (InZone(x, z)) return DIRT;
            // Рыхлый грунт (этап 4в, ТЗ §13): только полигон lab (LabGeom) —
            // высотная полоса рыхлой полосы (h 1.1..1.45, FeatH s 588..636).
            // ДО карьера: эллипс карьера (ROCK) накрывает полосу в lab (QUARRY
            // перенесён так, что ROCK начинается у s≈547). В основном мире
            // LabGeom=false — классы поверхностей не меняются (визуал 4б).
            if (LabGeom && h >= 1.1 && h < 1.45) return LOOSE;
            // стенки и бермы карьера — камень независимо от высоты
            double qux = (x - QUARRY.x) / 150.0, quz = (z - QUARRY.z) / 115.0;
            if (qux * qux + quz * quz < 0.72) return ROCK;
            if (h < 1.1) return SAND;
            // дюнное поле: песок и выше кромки моря — роллеры из песка
            if (h < 16 && DuneMask(x, z) > 0.55) return SAND;
            // крутизна важнее высоты: скалы и на низинах; снег — на ровных
            // вершинах. критика 19.12 («зубы» снега на гребнях): fbm-шум
            // рвёт линии снега и камня, граница перестаёт быть контурной
            double sn = M.Fbm(x * 0.012 + 31.7, z * 0.012 - 17.3, 2);
            if (sl > 0.45 + sn * 0.12) return ROCK;
            if (h > 55 + sn * 12) return SNOW;
            if (h > 40) return ROCK;
            if (h < 2.6 && WetAt(x, z) > 0.60) return MUD;
            return GRASS;
        }
        public static int SurfaceIdx(double x, double z)
        {
            // классификация по БАЗОВОМУ рельефу (этап 4в, ТЗ §13): колея не
            // переворачивает класс (LOOSE — по стабильной базе), градиент тоже
            // базовый — колесо в колее не становится «круче». Без деформации
            // (any=false) результат совпадает с 4б один-в-один.
            double e = CELL;
            double gx = (BaseHAt(x + e, z) - BaseHAt(x - e, z)) / (2 * e);
            double gz = (BaseHAt(x, z + e) - BaseHAt(x, z - e)) / (2 * e);
            return SurfFromH(x, z, BaseHAt(x, z), Math.Sqrt(gx * gx + gz * gz));
        }
        public static double ForestMask(double x, double z, double h, double sl)
        {
            if (h < 2.5 || h > 36 || sl > 0.45) return 0;
            return M.Sstep((M.Fbm(x * 0.003 + 71.3, z * 0.003 + 44.8, 3) - 0.5) / 0.18);
        }
        public static double JungleMask(double x, double z, double h, double sl)
        {
            if (h < 2.2 || h > 26 || sl > 0.34) return 0;
            if (Math.Sqrt(x * x + z * z) > 640) return 0;
            return M.Sstep((WetAt(x, z) - JMTHR) / 0.11) * M.Sstep((26 - h) / 8);
        }
        public static double JmAt(double w, double h, double t) { return M.Sstep((w - t) / 0.11) * M.Sstep((26 - h) / 8); }

        // daily seed: порог влажности калибруется, чтобы джунгли были ~10% на любом острове
        public static void CalibJungle()
        {
            List<double> W = new List<double>(), Hh = new List<double>();
            double tot = 0;
            for (double x = -640; x <= 640; x += 8)
                for (double z = -640; z <= 640; z += 8)
                {
                    tot++;
                    double h = HAt(x, z);
                    if (h < 2.2 || h > 26) continue;
                    V2 g = GradAt(x, z);
                    if (Math.Sqrt(g.x * g.x + g.z * g.z) > 0.34) continue;
                    W.Add(WetAt(x, z)); Hh.Add(h);
                }
            int n = W.Count;
            if (n < 200 || tot == 0) return;
            double lo = -1, hi = 1;
            for (int it = 0; it < 12; it++)
            {
                double mid = (lo + hi) / 2; double c = 0;
                for (int i = 0; i < n; i++) if (JmAt(W[i], Hh[i], mid) > 0.35) c++;
                if (c / tot > 0.16) lo = mid; else hi = mid;
            }
            JMTHR = (lo + hi) / 2;
        }
    }
}