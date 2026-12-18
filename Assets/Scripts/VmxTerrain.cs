// Открытый рельеф вместо воксельных чанков: один статический меш из сетки
// World.HG (1025², ячейка 2 м, сглаженные нормали), цвет вершин — классы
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
        public static GameObject Build(Transform root, Material mat, PropHash props, out int propCount)
        {
            propCount = FillProps(root, mat, props);
            GameObject go = BuildGround(root, mat);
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
            for (int iz = 0; iz < m; iz++)
                for (int ix = 0; ix < m; ix++)
                    fh[iz * m + ix] = World.HAt(ix * cf - World.HALF, iz * cf - World.HALF);
            Vector3[] vs = new Vector3[m * m];
            Color32[] cs = new Color32[m * m];
            for (int iz = 0; iz < m; iz++)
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
            int[] tris = new int[(m - 1) * (m - 1) * 6];
            int w = 0;
            for (int iz = 0; iz < m - 1; iz++)
                for (int ix = 0; ix < m - 1; ix++)
                {
                    int v00 = iz * m + ix, v10 = v00 + 1, v01 = v00 + m, v11 = v01 + 1;
                    tris[w++] = v00; tris[w++] = v11; tris[w++] = v10;
                    tris[w++] = v00; tris[w++] = v01; tris[w++] = v11;
                }
            Mesh mesh = new Mesh();
            mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.vertices = vs;
            mesh.colors32 = cs;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            GameObject go = new GameObject("ground");
            go.transform.SetParent(root, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            return go;
        }

        // Коллизия земли для нативной физики колёс: упрощённый меш с той же
        // сетки HG с шагом 2 ячейки (4 м, ~132 тыс. треугольников) — полный
        // визуальный меш (2 млн) для MeshCollider избыточен на старте.
        // Трение — высокое: колёса не должны скользить на крутых склонах.
        public static GameObject BuildGroundCollider(Transform root)
        {
            int n = World.N, st = 2, m = (n - 1) / st + 1;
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
            GameObject go = new GameObject("ground collider");
            go.transform.SetParent(root, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshCollider mc = go.AddComponent<MeshCollider>();
            mc.sharedMesh = mesh;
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
            MB trees = new MB(), rocks = new MB(), shrubs = new MB(), tufts = new MB();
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
                            Put(shrubs, props, PICK(CACT, jz), px, pz, h, ch, yaw, -1, 0, 0.5);
                            count++;
                        }
                        else if (M.Hash2(pi * 3 + 29, pj * 5 + 17) < 0.16)
                        {
                            Put(shrubs, props, PICK(FLAT, jz), px, pz, h, 0.5 + jx * 0.4, yaw, -1, 0, 0);
                            count++;
                        }
                        continue;
                    }
                    // пляжи: пальмы у моря и у озера
                    double lkD = Math.Sqrt((px - World.LAKEC.x) * (px - World.LAKEC.x) + (pz - World.LAKEC.z) * (pz - World.LAKEC.z));
                    if (h < 2.6 && (Math.Sqrt(px * px + pz * pz) > 620 || lkD < 170))
                    {
                        if (M.Hash2(pi * 7 + 41, pj * 11 + 3) < 0.16)
                        {
                            double ph2 = 6 + jx * 4;
                            Put(trees, props, PICK(PALM, jz), px, pz, h, ph2, yaw, -1, 0, 0.6);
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
                            Put(trees, props, jz < 0.5 ? PICK(PALM, jx) : PICK(OAK, jx), px, pz, h, th, yaw, -1, 0, 0.65);
                            count++;
                        }
                        else if (M.Hash2(pi * 5 + 19, pj * 23 + 29) < jm * 0.8)
                        {
                            double qx = px + 2.6, qz = pz + 2.6;
                            Put(shrubs, props, PICK(BUSH, jx), qx, qz, World.HAt(qx, qz), 0.9 + jx * 0.5, yaw, -1, 0, 0.55);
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
                        Put(trees, props, tn, px, pz, h, th, yaw, -1, 0, 0.6 + jz * 0.2,
                            (M.Hash2(pi * 47 + 5, pj * 59 + 7) - 0.5) * 0.16);
                        count++;
                    }
                    else if (h > 50 && M.Hash2(pi * 13 + 1, pj * 19 + 7) < 0.10)
                    {
                        // снежники: ели со снежной шапкой (snowY в локальных
                        // координатах модели: выше — белый)
                        double th = 5 + jz * 4;
                        Put(trees, props, PICK(PINE, jz), px, pz, h, th, yaw, 0.45, 0.85, 0.6);
                        count++;
                    }
                    else if (M.Hash2(pi * 29 + 3, pj * 23 + 11) < 0.08)
                    {
                        // луга: цветы и трава — декорация без коллизии
                        Put(tufts, props, jx < 0.5 ? PICK(FLOW, jz) : PICK(FLAT, jz), px, pz, h, 0.35 + jx * 0.3, yaw, -1, 0, 0);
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
                if (O.log) Put(rocks, props, i % 2 == 0 ? "log" : "log_large", O.x, O.z, oh, 0.6, i * 1.3, -1, 0, 1.2);
                else Put(rocks, props, i % 2 == 0 ? "rock_largeA" : "rock_largeB", O.x, O.z, oh, 1.8 + O.r * 0.4, i * 1.3, -1, 0, O.r * 0.8);
                count++;
            }
            AddMesh(root, mat, trees, "props trees");
            AddMesh(root, mat, rocks, "props rocks");
            AddMesh(root, mat, shrubs, "props shrubs");
            AddMesh(root, mat, tufts, "props tufts");
            return count;
        }
        static void AddMesh(Transform root, Material mat, MB mb, string name)
        {
            if (mb.p.Count == 0) return;
            GameObject go = new GameObject(name);
            go.transform.SetParent(root, false);
            go.AddComponent<MeshFilter>().sharedMesh = mb.ToMesh();
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
        }
        static bool InBox(FeatureBox FR, double px, double pz)
        {
            double ft = (px - FR.x) * Math.Cos(FR.yaw) + (pz - FR.z) * Math.Sin(FR.yaw);
            double fs = -(px - FR.x) * Math.Sin(FR.yaw) + (pz - FR.z) * Math.Cos(FR.yaw);
            return ft >= -5 && ft <= FR.len + 5 && Math.Abs(fs) <= FR.w + 3;
        }
    }
}