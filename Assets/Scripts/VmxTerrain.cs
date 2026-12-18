// Открытый рельеф вместо воксельных чанков: статическая земля из сетки
// World.HG (1025², ячейка 2 м), разбитая на тайлы 128 м ради отсечения
// невидимого в кадре и тенях, цвет вершин — классы
// World.SurfFromH (тропа — классом DIRT, отдельной ленты больше нет);
// деревья/камни/кусты — free-ассет Kenney Nature Kit (CC0, VmxAssets) на
// детерминированной сетке 8 м, слитые в четыре статических меша. Позиции в
// PropHash — коллизии байка и пробы бота работают как раньше.
// Unity-овский runtime Terrain отброшен: в этой установке SetHeights не доезжает
// до нативного меша (см. комментарий к BuildGround).
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Vmx
{
    public static class VmxTerrain
    {
        // материал ветра для кустов/травы (десктопный пресет): клон
        // chunkMat с keyword VmxWind — создаётся в VmxGame.BootWorld после
        // настройки текстур; null (lite) — всё рисуется обычным материалом
        public static Material WindMat;
        public static GameObject Build(Transform root, Material mat, PropHash props, out int propCount)
        {
            // замер фаз построения (мс от входа в Build): BOOT-T в VmxGame
            // даёт только сумму, а чинить старт надо по частям
            var sw = System.Diagnostics.Stopwatch.StartNew();
            propCount = FillProps(root, mat, props);
            Debug.Log("BOOT-T props " + sw.ElapsedMilliseconds);
            GameObject go = BuildGround(root, mat);
            Debug.Log("BOOT-T groundMesh " + sw.ElapsedMilliseconds);
            return go;
        }

        // Земля — один статический меш из World.HG: сетка 1025² (ячейка 2 м),
        // сглаженные нормали (RecalculateNormals усредняет по граням), цвет
        // вершины — класс World.SurfFromH с dither на границах и шумом яркости.
        // Unity-овский runtime Terrain отброшен: в этой установке SetHeights не
        // доезжает до нативного меша (эditor-проба с ramp: GetHeights верен,
        // SampleHeight и картинка — плоские), плюс он тащит Nature-шейдеры
        // террейна-движка, которых Shader.Find здесь не видит.
        static GameObject BuildGround(Transform root, Material mat)
        {
            // точечные таймеры фаз: Parallel.For не дал ожидаемого ускорения —
            // надо увидеть, какая именно часть съедает секунды
            var swg = System.Diagnostics.Stopwatch.StartNew();
            int n = World.N;
            // Визуальный меш в 1 м (2049²): на ячейке 2 м новый пильчатый
            // рельеф давал лестничные ступени и «мятую фольгу» на склонах
            // (скриншоты смоки108). HAt билинейна — сэмпл в 1 м превращает
            // столбики уступов в крутые рампы; коллайдер остаётся 2 м, его
            // вершины — те же билинейные углы, расхождения нет. Физика и бот
            // по World.HG не меняются. WebGL: 8.4 млн треугольников тяжело —
            // там остаётся 1025²
            bool lite = Application.platform == RuntimePlatform.WebGLPlayer;
            int m = lite ? n : 2 * n - 1;
            double cf = lite ? World.CELL : World.CELL * 0.5;
            float[] fh = new float[m * m];
            // строки независимы — Parallel.For (те же числа на ядрах; на WebGL
            // IL2CPP однопоточный, там просто последовательно)
            System.Threading.Tasks.Parallel.For(0, m, iz =>
            {
                for (int ix = 0; ix < m; ix++)
                    fh[iz * m + ix] = World.HAt(ix * cf - World.HALF, iz * cf - World.HALF);
            });
            Debug.Log("BOOT-T ghN " + swg.ElapsedMilliseconds);
            Vector3[] vs = new Vector3[m * m];
            Color32[] cs = new Color32[m * m];
            // вершинный цикл (18 выборок HAt на вершину — самая жирная часть
            // террейна) строчно независим: Parallel.For
            System.Threading.Tasks.Parallel.For(0, m, iz =>
            {
                for (int ix = 0; ix < m; ix++)
                {
                    int k = iz * m + ix;
                    double x = ix * cf - World.HALF, z = iz * cf - World.HALF;
                    double h = fh[k];
                    vs[k] = new Vector3((float)x, (float)h, (float)z);
                    double sl = 0;
                    if (ix > 0 && ix < m - 1 && iz > 0 && iz < m - 1)
                    {
                        double dx = (fh[k + 1] - fh[k - 1]) / (2 * cf);
                        double dz = (fh[k + m] - fh[k - m]) / (2 * cf);
                        sl = Math.Sqrt(dx * dx + dz * dz);
                    }
                    // dither на границах классов покрытия + шум яркости: без них
                    // границы трава/камень/снег/песок — гладкие криволинейные полосы
                    double hd = h + (M.Hash2(ix * 7 + 13, iz * 11 + 29) - 0.5) * 1.2;
                    int cls = World.SurfFromH(x, z, hd, sl);
                    double[] c = World.COL[cls];
                    // шум яркости по вершинам: мелкую крапинку даёт шейдер, а
                    // вершинный шум рисовал на крутых седых склонах вертикальные
                    // «потёки» (цвет интерполируется вдоль столбцов сетки)
                    double b = 0.97 + 0.06 * M.Hash2(ix * 3 + 1, iz * 5 + 2);
                    // крутые склоны притемняются: псевдо-AO, иначе стены ущелий
                    // выглядят белёсым бетоном
                    double sf = M.Clamp(1 - sl / 0.8, 0, 1);
                    b *= 0.82 + 0.18 * sf;
                    // колеи на трассе: две тёмные борозды вдоль скрытой колеи —
                    // на референсе грунт с колейными бороздами, плоский DIRT
                    // выглядел бумагой
                    if (cls == World.DIRT)
                    {
                        TrackFrame tfR = World.TrackFrame2(x, z);
                        if (tfR.ti >= 0)
                        {
                            double rq = (Math.Abs(tfR.d) - 1.1) / 0.55;
                            b *= 1 - 0.22 * Math.Exp(-rq * rq);
                        }
                    }
                    // вершинное AO: горизонтальные сканы в 6 направлений на
                    // 8/16/24 м — долины, кары и бермы карьера получают объём
                    // без SSAO-прохода (дёшево для WebGL)
                    double occ = 0;
                    for (int a = 0; a < 6; a++)
                    {
                        double aa = a * 1.0472 + 0.3;
                        double adx = Math.Cos(aa), adz = Math.Sin(aa);
                        double o = 0;
                        for (int dd = 1; dd <= 3; dd++)
                        {
                            double dist = dd * 8.0;
                            double hdo = World.HAt(x + adx * dist, z + adz * dist);
                            double t = (hdo - h) / dist - 0.10;
                            if (t > o) o = t;
                        }
                        occ += o;
                    }
                    b *= 1 - 0.45 * M.Clamp(occ / 1.2, 0, 1);
                    // альфа = класс поверхности (cls*36+18): шейдер по ней
                    // рисует крапинку камня, рябь дюн/воды и искры снега
                    cs[k] = new Color32(
                        (byte)Math.Min(255, c[0] * b * 255),
                        (byte)Math.Min(255, c[1] * b * 255),
                        (byte)Math.Min(255, c[2] * b * 255),
                        (byte)(cls * 36 + 18));
                }
            });
            Debug.Log("BOOT-T verts " + swg.ElapsedMilliseconds);
            // нормали — градиент высот, общие для соседних тайлов: у тайлов
            // крайние вершины продублированы, и RecalculateNormals по тайлу
            // дал бы шов освещения на каждой границе
            Vector3[] ns = new Vector3[m * m];
            for (int iz = 0; iz < m; iz++)
                for (int ix = 0; ix < m; ix++)
                {
                    int k = iz * m + ix;
                    double gx = (fh[k + (ix < m - 1 ? 1 : 0)] - fh[k - (ix > 0 ? 1 : 0)]) / ((ix > 0 && ix < m - 1 ? 2 : 1) * cf);
                    double gz = (fh[k + (iz < m - 1 ? m : 0)] - fh[k - (iz > 0 ? m : 0)]) / ((iz > 0 && iz < m - 1 ? 2 : 1) * cf);
                    Vector3 nn = new Vector3((float)-gx, 1f, (float)-gz).normalized;
                    ns[k] = nn;
                }
            Debug.Log("BOOT-T norms " + swg.ElapsedMilliseconds);
            // Земля — сетка тайлов TN×TN (128 м) вместо одного меша на весь
            // остров: один меш всегда целиком в кадре и в теневом проходе
            // (8,4 млн треугольников на десктопе), тайлы за пределами кадра и
            // теневой дистанции движок отсекает по границам
            const int TN = 16;
            int ts = (m - 1) / TN, w1 = ts + 1;
            GameObject go = new GameObject("ground");
            go.transform.SetParent(root, false);
            Vector3[] tv = new Vector3[w1 * w1], tn = new Vector3[w1 * w1];
            Color32[] tc = new Color32[w1 * w1];
            int[] tris = new int[ts * ts * 6];
            for (int tz = 0; tz < TN; tz++)
                for (int tx = 0; tx < TN; tx++)
                {
                    int vo = tz * ts * m + tx * ts;
                    for (int iz = 0; iz <= ts; iz++)
                        for (int ix = 0; ix <= ts; ix++)
                        {
                            int sk = vo + iz * m + ix, dk = iz * w1 + ix;
                            tv[dk] = vs[sk]; tc[dk] = cs[sk]; tn[dk] = ns[sk];
                        }
                    int w = 0;
                    for (int iz = 0; iz < ts; iz++)
                        for (int ix = 0; ix < ts; ix++)
                        {
                            int v00 = iz * w1 + ix, v10 = v00 + 1, v01 = v00 + w1, v11 = v01 + 1;
                            tris[w++] = v00; tris[w++] = v11; tris[w++] = v10;
                            tris[w++] = v00; tris[w++] = v01; tris[w++] = v11;
                        }
                    Mesh mesh = new Mesh();
                    if (w1 * w1 > 65535) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                    mesh.vertices = tv;
                    mesh.normals = tn;
                    mesh.colors32 = tc;
                    mesh.triangles = tris;
                    mesh.RecalculateBounds();
                    GameObject tg = new GameObject("ground " + tx + "," + tz);
                    tg.transform.SetParent(go.transform, false);
                    tg.AddComponent<MeshFilter>().sharedMesh = mesh;
                    tg.AddComponent<MeshRenderer>().sharedMaterial = mat;
                }
            Debug.Log("BOOT-T tiles " + swg.ElapsedMilliseconds);
            return go;
        }

        // Коллизия земли для нативной физики колёс: меш с той же сетки HG с
        // шагом 1 ячейка (2 м, ~2.1 млн треугольников). Было st=2 (4 м, 132 тыс.
        // треугольников): визуал — билинея в 1 м, а коллайдер — плоские 4-м
        // грани, и подвеска на скорости тыкалась в их рёбра — «спотыкания обо
        // что-то невидимое» (жалоба пользователя). Вершины st=1 стоят на том
        // же сетке HG, что интерполирует визуал, — хорда не больше ячейки.
        // Трение — высокое: колёса не должны скользить на крутых склонах.
        public static GameObject BuildGroundCollider(Transform root)
        {
            // где секунды коллайдера: меш или BVH MeshCollider — меряем
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int n = World.N, st = 1, m = (n - 1) / st + 1;
            float[] HG = World.HG;
            Vector3[] vs = new Vector3[m * m];
            for (int iz = 0; iz < m; iz++)
                for (int ix = 0; ix < m; ix++)
                {
                    int k = (iz * st) * n + (ix * st);
                    vs[iz * m + ix] = new Vector3(
                        (float)(ix * st * World.CELL - World.HALF),
                        HG[k],
                        (float)(iz * st * World.CELL - World.HALF));
                }
            int[] tris = new int[(m - 1) * (m - 1) * 6];
            int w = 0;
            for (int iz = 0; iz < m - 1; iz++)
                for (int ix = 0; ix < m - 1; ix++)
                {
                    int v00 = iz * m + ix, v10 = iz * m + ix + 1, v01 = (iz + 1) * m + ix, v11 = (iz + 1) * m + ix + 1;
                    tris[w++] = v00; tris[w++] = v11; tris[w++] = v10;
                    tris[w++] = v00; tris[w++] = v01; tris[w++] = v11;
                }
            Mesh mesh = new Mesh();
            mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.vertices = vs;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            Debug.Log("BOOT-T collMesh " + sw.ElapsedMilliseconds);
            GameObject go = new GameObject("ground collider");
            go.transform.SetParent(root, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshCollider mc = go.AddComponent<MeshCollider>();
            mc.sharedMesh = mesh;
            Debug.Log("BOOT-T collBVH " + sw.ElapsedMilliseconds);
            mc.sharedMaterial = new PhysicsMaterial
            {
                dynamicFriction = 1.1f,
                staticFriction = 1.3f,
                frictionCombine = PhysicsMaterialCombine.Maximum
            };
            return go;
        }

        // ---- пропсы из Kenney Nature Kit (CC0) ----
        static readonly string[] PINE = { "tree_pineTallA", "tree_pineTallB", "tree_pineTallC", "tree_pineTallD", "tree_pineSmallA", "tree_pineSmallB", "tree_pineRoundA", "tree_pineRoundB", "tree_pineRoundC", "tree_cone", "tree_pineDefaultA", "tree_pineDefaultB", "tree_pineGroundA", "tree_pineGroundB" };
        static readonly string[] OAK = { "tree_oak", "tree_oak_dark", "tree_oak_fall", "tree_fat", "tree_fat_fall", "tree_default", "tree_detailed" };
        static readonly string[] PALM = { "tree_palm", "tree_palmTall", "tree_palmShort", "tree_palmBend" };
        static readonly string[] ROCKL = { "rock_largeA", "rock_largeB", "rock_largeC", "rock_largeD", "rock_largeE", "rock_largeF", "rock_tallA", "rock_tallB" };
        static readonly string[] ROCKS = { "rock_smallA", "rock_smallB", "rock_smallC", "stone_smallA", "stone_smallB" };
        static readonly string[] SLABS = { "rock_smallFlatA", "rock_smallFlatB" };
        static readonly string[] BUSH = { "plant_bush", "plant_bushLarge", "plant_bushSmall", "plant_bushTriangle" };
        static readonly string[] FLAT = { "plant_flatShort", "plant_flatTall", "grass", "grass_large" };
        static readonly string[] CACT = { "cactus_short", "cactus_tall" };
        static readonly string[] FLOW = { "flower_redA", "flower_yellowA", "flower_purpleA" };

        static string PICK(string[] a, double j) { return a[M.ClampI((int)(j * a.Length), 0, a.Length - 1)]; }

        // модель в меш + коллизию в PropHash (pr — радиус; 0 — без коллизии)
        static void Put(MB mb, PropHash props, string mn, double x, double z, double gy, double h, double yaw, double snowY, double snowAmt, double pr, double tint = 0)
        {
            KenneyModel m = Kenney.Load(mn);
            if (!m.ok) return;
            Kenney.Place(mb, m, x, z, gy, h, yaw, snowY, snowAmt, tint);
            if (pr > 0) props.Add(x, z, pr);
        }

        // детерминированный скан всей карты сеткой 6 м; зоны: русло каньона
        // (камни), дюнное поле (кактусы/кустарник), пляж (пальмы), джунгли
        // (пальмы/широкие), снежники (ели с шапкой), склоны (скалы), луга
        // (цветы/трава, без коллизии), каменные сады (плиты)
        static int FillProps(Transform root, Material mat, PropHash props)
        {
            // пропсы — тем же тайлам 256 м (8×8), а не четыре меша на весь
            // остров: дальние тайлы не рисуются в кадре и в тенях
            const int PTN = 8;
            double PTS = World.WORLD / PTN;
            MB[][] ptiles = new MB[PTN * PTN][];
            MB TB(int kind, double x, double z)
            {
                int tx = M.ClampI((int)Math.Floor((x + World.HALF) / PTS), 0, PTN - 1);
                int tz = M.ClampI((int)Math.Floor((z + World.HALF) / PTS), 0, PTN - 1);
                MB[] b = ptiles[tx * PTN + tz];
                if (b == null)
                {
                    b = new MB[4];
                    for (int i = 0; i < 4; i++) b[i] = new MB();
                    ptiles[tx * PTN + tz] = b;
                }
                return b[kind];
            }
            int count = 0;
            // сетка 6 м вместо 8: мир выходил пустым (ряды пикетов на горизонте,
            // скриншоты смоки108) — плотность ×1.8
            const double PR = 6;
            for (int pi = -171; pi <= 170; pi++)
                for (int pj = -171; pj <= 170; pj++)
                {
                    double jx = M.Hash2(pi * 13 + 7, pj * 29 + 3), jz = M.Hash2(pi * 31 + 11, pj * 17 + 5);
                    double px = pi * PR + jx * PR, pz = pj * PR + jz * PR;
                    bool inFeat = false;
                    for (int fi = 0; fi < World.RHY.Count && !inFeat; fi++) inFeat = InBox(World.RHY[fi], px, pz);
                    for (int fi = 0; fi < World.WHO.Count && !inFeat; fi++) inFeat = InBox(World.WHO[fi], px, pz);
                    if (inFeat) continue;
                    double h = World.HAt(px, pz);
                    if (h < World.SEA + 0.5) continue;   // под водой пропсов нет
                    V2 g = World.GradAt(px, pz);
                    double sl = Math.Sqrt(g.x * g.x + g.z * g.z);
                    bool inClear = false;
                    for (int ci = 0; ci < World.CLEAR.Count; ci++)
                        if (Math.Sqrt((px - World.CLEAR[ci].x) * (px - World.CLEAR[ci].x) + (pz - World.CLEAR[ci].z) * (pz - World.CLEAR[ci].z)) < World.CLEAR[ci].r) { inClear = true; break; }
                    if (inClear) continue;
                    if (World.TrackFrame2(px, pz).d < 18) continue;   // скрытая тропа ±18 м
                    double yaw = jz * 6.283;
                    // русло каньона пусто: каменные плиты Kenney пользователь
                    // велел убрать («мега уебищно выглядят») — дно остаётся
                    // песком/грунтом,-rock garden живёт классом поверхности
                    double dcx = Math.Abs(px - World.CanyonAxisX(pz));
                    if (dcx < 14 && h < 3.0) continue;
                    // дюнное поле: кактусы и плоский кустарник на роллерах
                    if (World.DuneMask(px, pz) > 0.55)
                    {
                        if (M.Hash2(pi * 41 + 7, pj * 43 + 11) < 0.10)
                        {
                            double ch = 1.0 + jx * 1.2;
                            Put(TB(2, px, pz), props, PICK(CACT, jz), px, pz, h, ch, yaw, -1, 0, 0.5);
                            count++;
                        }
                        else if (M.Hash2(pi * 3 + 29, pj * 5 + 17) < 0.16)
                        {
                            Put(TB(2, px, pz), props, PICK(FLAT, jz), px, pz, h, 0.5 + jx * 0.4, yaw, -1, 0, 0);
                            count++;
                        }
                        continue;
                    }
                    // пляжи: пальмы у моря и у озера
                    double lkD = Math.Sqrt((px - World.LAKEC.x) * (px - World.LAKEC.x) + (pz - World.LAKEC.z) * (pz - World.LAKEC.z));
                    if (h < 2.6 && (Math.Sqrt(px * px + pz * pz) > 620 || lkD < 170))
                    {
                        // пальма только на сухом песке: посаженная под воду
                        // (h < SEA) читалась как «висящая в воздухе» —
                        // погружённый ствол сквозь воду не видно (скрин
                        // 142); ниже и короче, крона не уводится на 10 м
                        if (h > World.SEA + 0.6 && M.Hash2(pi * 7 + 41, pj * 11 + 3) < 0.16)
                        {
                            double ph2 = 4.5 + jx * 3;
                            Put(TB(0, px, pz), props, PICK(PALM, jz), px, pz, h, ph2, yaw, -1, 0, 0.6);
                            count++;
                        }
                        continue;
                    }
                    // джунгли: пальмы и широкие деревья, кусты под пологом
                    double jm = World.JungleMask(px, pz, h, sl);
                    if (jm > 0.35)
                    {
                        if (jx < jm * 0.9)
                        {
                            double th = 6.5 + jz * 4;
                            Put(TB(0, px, pz), props, jz < 0.5 ? PICK(PALM, jx) : PICK(OAK, jx), px, pz, h, th, yaw, -1, 0, 0.65);
                            count++;
                        }
                        else if (M.Hash2(pi * 5 + 19, pj * 23 + 29) < jm * 0.8)
                        {
                            double qx = px + 2.6, qz = pz + 2.6;
                            Put(TB(2, px, pz), props, PICK(BUSH, jx), qx, qz, World.HAt(qx, qz), 0.9 + jx * 0.5, yaw, -1, 0, 0.55);
                            count++;
                        }
                        continue;
                    }
                    // остальной остров: лес / ели на снежниках / луга
                    // (камни на склонах убраны по указанию пользователя)
                    double fm = World.ForestMask(px, pz, h, sl);
                    if (fm > 0.3 && jx < fm * 0.9)
                    {
                        // индивидуальный масштаб и тон: плантация одинаковых
                        // конусов на референсе — лес разной высоты и оттенка
                        double th = (6 + jz * 5) * (0.75 + 0.7 * M.Hash2(pi * 91 + 13, pj * 83 + 29));
                        string tn = jx > fm * 0.45 ? PICK(OAK, jz) : PICK(PINE, jz);
                        Put(TB(0, px, pz), props, tn, px, pz, h, th, yaw, -1, 0, 0.6 + jz * 0.2,
                            (M.Hash2(pi * 47 + 5, pj * 59 + 7) - 0.5) * 0.16);
                        count++;
                    }
                    else if (h > 50 && M.Hash2(pi * 13 + 1, pj * 19 + 7) < 0.10)
                    {
                        // снежники: ели со снежной шапкой (snowY в локальных
                        // координатах модели: выше — белый)
                        double th = 5 + jz * 4;
                        Put(TB(0, px, pz), props, PICK(PINE, jz), px, pz, h, th, yaw, 0.45, 0.85, 0.6);
                        count++;
                    }
                    else if (M.Hash2(pi * 29 + 3, pj * 23 + 11) < 0.08 * VmxQuality.VegMul)
                    {
                        // луга: цветы и трава — декорация без коллизии;
                        // плотность ×VegMul (десктоп 2.2, lite 1.0)
                        Put(TB(3, px, pz), props, jx < 0.5 ? PICK(FLOW, jz) : PICK(FLAT, jz), px, pz, h, 0.35 + jx * 0.3, yaw, -1, 0, 0);
                        count++;
                    }
                    // каменные сады: плиты Kenney убраны (пользователь),
                    // круги CR_GARDENS остаются для semantics трассы
                }
            // валуны и брёвна на колее (CR_OBST): видимые пропсы поверх бугров
            for (int i = 0; i < World.CR_OBST.Count; i++)
            {
                ObstDef O = World.CR_OBST[i];
                double oh = World.HAt(O.x, O.z);
                if (O.log) Put(TB(1, O.x, O.z), props, i % 2 == 0 ? "log" : "log_large", O.x, O.z, oh, 0.6, i * 1.3, -1, 0, 1.2);
                else Put(TB(1, O.x, O.z), props, i % 2 == 0 ? "rock_largeA" : "rock_largeB", O.x, O.z, oh, 1.8 + O.r * 0.4, i * 1.3, -1, 0, O.r * 0.8);
                count++;
            }
            string[] pnames = { "trees", "rocks", "shrubs", "tufts" };
            for (int pi2 = 0; pi2 < ptiles.Length; pi2++)
            {
                if (ptiles[pi2] == null) continue;
                string tileName = (pi2 / PTN) + "," + (pi2 % PTN);
                for (int k = 0; k < 4; k++)
                    AddMesh(root, mat, ptiles[pi2][k], "props " + pnames[k] + " " + tileName);
            }
            return count;
        }
        static void AddMesh(Transform root, Material mat, MB mb, string name)
        {
            if (mb.p.Count == 0) return;
            GameObject go = new GameObject(name);
            go.transform.SetParent(root, false);
            Mesh mesh = mb.ToMesh();
            // ветер (десктопный пресет): кустам и траве пишем flex в uv.x —
            // высота над землёй, нормированная на тип (травы 0.7 м, кустов
            // 1.3 м); материал ветра качает вершины по этому каналу. Деревья
            // (коллайдеры в PropHash) и камни не трогаем — меш стоит, а
            // коллизии от него всё равно независимы
            bool veg = VmxQuality.Wind && WindMat != null &&
                       (name.Contains("shrubs") || name.Contains("tufts"));
            if (veg)
            {
                Vector3[] vs = mesh.vertices;
                Vector2[] uvs = new Vector2[vs.Length];
                float hmax = name.Contains("tufts") ? 0.7f : 1.3f;
                for (int i = 0; i < vs.Length; i++)
                {
                    double gh = World.HAt(vs[i].x, vs[i].z);
                    uvs[i] = new Vector2((float)Math.Clamp((vs[i].y - gh) / hmax, 0.0, 1.0), 0);
                }
                mesh.uv = uvs;
            }
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = veg ? WindMat : mat;
            // трава и цветы теней не отбрасывают: на их масштабе тень не видна,
            // а в теневой проход попадали все тайлы
            if (name.Contains("tufts")) mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }
        static bool InBox(FeatureBox FR, double px, double pz)
        {
            double ft = (px - FR.x) * Math.Cos(FR.yaw) + (pz - FR.z) * Math.Sin(FR.yaw);
            double fs = -(px - FR.x) * Math.Sin(FR.yaw) + (pz - FR.z) * Math.Cos(FR.yaw);
            return ft >= -5 && ft <= FR.len + 5 && Math.Abs(fs) <= FR.w + 3;
        }
    }
}