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
        // П0-1 (скрин 19.12): класс поверхности больше НЕ рисуется вершинами
        // через альфу — на границах треугольников альфа интерполировалась,
        // floor() квантовал её в полосы промежуточных классов (лесенка) и
        // шейдер гасил полосы в luminance (кремовая обводка). Теперь маска
        // запечена в текстуру по мировым XZ и читается во фрагменте:
        // SplatTex RGB8 — cls0 / вес cls0 / cls1 (вес — гистограмма 24
        // джиттер-выборок SurfFromH, smoothstep кромки = шумовой джиттер),
        // ClsTex 8×1 — альбедо классов для смешивания. Швы тайлов исчезают
        // сами: маска мировая, а не вершинная
        public static Texture2D SplatTex;
        public static Texture2D ClsTex;
        public static GameObject Build(Transform root, Material mat, PropHash props, out int propCount)
        {
            // замер фаз построения (мс от входа в Build): BOOT-T в VmxGame
            // даёт только сумму, а чинить старт надо по частям
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (!VmxQuality.Fast) BakeMasks();
            propCount = FillProps(root, mat, props);
            Debug.Log("BOOT-T props " + sw.ElapsedMilliseconds);
            GameObject go = BuildGround(root, mat);
            Debug.Log("BOOT-T groundMesh " + sw.ElapsedMilliseconds);
            return go;
        }

        // Сплэт-маска классов: 1024² по мировым XZ (2 м/px). На пиксель —
        // 24 выборки SurfFromH по спирали золотого угла с радиусом 0.35-0.8 м,
        // умноженным на hash: кромка получает шумовой джиттер, а гистограмма
        // через smoothstep даёт плавный переход 0→1 на ~1.5 м. 1024² достаточно:
        // кромка класса шумит на метрах, субпиксельная точность не нужна
        public static void BakeMasks()
        {
            if (SplatTex != null) return;   // материал уже получил маски
            var swb = System.Diagnostics.Stopwatch.StartNew();
            const int S = 1024;
            Texture2D splat = new Texture2D(S, S, TextureFormat.RGB24, false);
            Texture2D clsTex = new Texture2D(8, 1, TextureFormat.RGB24, false);
            clsTex.wrapMode = TextureWrapMode.Clamp;
            Color32[] cp = new Color32[8];
            for (int c = 0; c < 7; c++)
                cp[c] = new Color32((byte)(World.COL[c][0] * 255), (byte)(World.COL[c][1] * 255),
                                    (byte)(World.COL[c][2] * 255), 255);
            cp[7] = new Color32(255, 255, 255, 255);   // пропсы/вода: без класса
            clsTex.SetPixels32(cp);
            clsTex.Apply();
            Color32[] px = new Color32[S * S];
            double cell = World.WORLD / S;
            // Два прохода (был один с 24 выборками на пиксель — 4.4–9.9 с
            // старта): сначала класс в центре каждого пикселя (1 выборка),
            // затем полный расчёт — только пикселям на границе классов
            // (сосед по 4-связности другого класса). Внутри однородного
            // участка большинство и так равно классу центра, вес 1, второй
            // класс 0 — байт-в-байт тот же результат; шейдер в основном пути
            // читает только канал класса (вес и второй класс — debug-вид
            // mview=1). Выборок меньше на порядок
            byte[] cc0 = new byte[S * S];
            M.PFor(0, S, iz =>
            {
                for (int ix = 0; ix < S; ix++)
                {
                    double x = (ix + 0.5) * cell - World.HALF;
                    double z = (iz + 0.5) * cell - World.HALF;
                    V2 g = World.GradAt(x, z);
                    double sl = Math.Sqrt(g.x * g.x + g.z * g.z);
                    cc0[iz * S + ix] = (byte)World.SurfFromH(x, z, World.HAt(x, z), sl);
                }
            });
            Debug.Log("BOOT-T splatC " + swb.ElapsedMilliseconds);
            M.PFor(0, S, iz =>
            {
                for (int ix = 0; ix < S; ix++)
                {
                    int k0 = iz * S + ix;
                    int cMid = cc0[k0];
                    bool edge = (ix > 0 && cc0[k0 - 1] != cMid) || (ix < S - 1 && cc0[k0 + 1] != cMid)
                             || (iz > 0 && cc0[k0 - S] != cMid) || (iz < S - 1 && cc0[k0 + S] != cMid);
                    if (!edge) { px[k0] = new Color32((byte)cMid, 255, 0, 255); continue; }
                    double x = (ix + 0.5) * cell - World.HALF;
                    double z = (iz + 0.5) * cell - World.HALF;
                    V2 g = World.GradAt(x, z);
                    double sl = Math.Sqrt(g.x * g.x + g.z * g.z);
                    int[] cnt = new int[7];
                    double jr = 0.6 + 0.8 * M.Hash2(ix * 5 + 3, iz * 7 + 11);
                    for (int k = 0; k < 24; k++)
                    {
                        double a = k * 2.399963;                 // золотой угол
                        double r = (0.35 + 0.45 * ((k * 7) % 5) / 4.0) * jr;
                        double sx = x + Math.Cos(a) * r, sz = z + Math.Sin(a) * r;
                        cnt[World.SurfFromH(sx, sz, World.HAt(sx, sz) + (M.Hash2(ix * 7 + 13, iz * 11 + 29) - 0.5) * 1.2, sl)]++;
                    }
                    int c0 = 0, c1 = 0;
                    for (int c = 1; c < 7; c++) if (cnt[c] > cnt[c0]) c0 = c;
                    for (int c = 0; c < 7; c++) if (c != c0 && cnt[c] > cnt[c1]) c1 = c;
                    double w = M.Sstep((cnt[c0] / 24.0 - 0.2) / 0.6);
                    px[k0] = new Color32((byte)c0, (byte)(w * 255), (byte)c1, 255);
                }
            });
            splat.SetPixels32(px);
            splat.Apply();
            splat.wrapMode = TextureWrapMode.Clamp;
            // фильтр POINT обязателен: в каналах — ID классов (0-7), билинейка
            // усредняла соседние ID (0 и 4 → 128) и floor() давал мусорный
            // класс, _ClsTex по Clamp на краю возвращал белый → бледный
            // зигзаг-ореол по всем кромкам (скрин 19.12 13:13)
            splat.filterMode = FilterMode.Point;
            SplatTex = splat;
            ClsTex = clsTex;
            Debug.Log("BOOT-T splat " + swb.ElapsedMilliseconds + " ms " + S + "x" + S);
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
            // fast (hash): физика без картинки — визуальный террейн/тайлы не
            // строятся вовсе (коллайдер строится отдельно, BuildGroundCollider).
            // Экономия ~7 с старта и всего GPU-террейна
            if (VmxQuality.Fast)
            {
                Debug.Log("VMX FAST: ground visual skipped");
                return new GameObject("ground fast");
            }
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
            M.PFor(0, m, iz =>
            {
                for (int ix = 0; ix < m; ix++)
                    fh[iz * m + ix] = World.HAt(ix * cf - World.HALF, iz * cf - World.HALF);
            });
            Debug.Log("BOOT-T ghN " + swg.ElapsedMilliseconds);
            Vector3[] vs = new Vector3[m * m];
            Color32[] cs = new Color32[m * m];
            // вершинный цикл (18 выборок HAt на вершину — самая жирная часть
            // террейна) строчно независим: Parallel.For
            M.PFor(0, m, iz =>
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
                    // Канон лоу-поли: rgb = альбедо класса × множители
                    // (яркость/AO/склон/колеи), GPU интерполирует цвет по
                    // треугольникам — границы классов плавные сами по себе,
                    // без floor() по альфе и без сплэт-ремикса (источник
                    // прожилок/лесенок 19.12). Альфа = класс (cls*36+18):
                    // по ней отличаем пропсы (a>=250) и debug-вьюхи
                    cs[k] = new Color32(
                        (byte)Math.Min(255, c[0] * b * 255),
                        (byte)Math.Min(255, c[1] * b * 255),
                        (byte)Math.Min(255, c[2] * b * 255),
                        (byte)(cls * 36 + 18));
                }
            });
            Debug.Log("BOOT-T verts " + swg.ElapsedMilliseconds);
            // T1: контактное затемнение земли под пропсами. FillProps отработал
            // раньше и собрал в Kenney.ao точки постановки; здесь темним вершинные
            // цвета вокруг них: 0.62 в центре пятна, плавно (smoothstep) к 1.0
            // на краю. Альфа (класс поверхности) не тронута — по ней шейдер.
            // Критика 19.12: 0.80 под пропсами не читался («контактного AO
            // почти нет») — 0.62 даёт заметное пятно контакта на песке
            Vector3[] aoP = new Vector3[Kenney.ao.Count];
            for (int a = 0; a < Kenney.ao.Count; a++)
                aoP[a] = new Vector3((float)Kenney.ao[a][0], 0, (float)Kenney.ao[a][1]);
            float[] aoR = new float[Kenney.ao.Count];
            for (int a = 0; a < Kenney.ao.Count; a++)
                aoR[a] = (float)Kenney.ao[a][2];
            for (int a = 0; a < aoP.Length; a++)
            {
                double ar = aoR[a], ax = aoP[a].x, az = aoP[a].z;
                int i0 = M.ClampI((int)Math.Floor((ax - ar + World.HALF) / cf), 0, m - 1);
                int i1 = M.ClampI((int)Math.Ceiling((ax + ar + World.HALF) / cf), 0, m - 1);
                int j0 = M.ClampI((int)Math.Floor((az - ar + World.HALF) / cf), 0, m - 1);
                int j1 = M.ClampI((int)Math.Ceiling((az + ar + World.HALF) / cf), 0, m - 1);
                for (int iz = j0; iz <= j1; iz++)
                    for (int ix = i0; ix <= i1; ix++)
                    {
                        double vx = ix * cf - World.HALF, vz = iz * cf - World.HALF;
                        double dx = vx - ax, dz = vz - az;
                        double d = Math.Sqrt(dx * dx + dz * dz);
                        if (d >= ar) continue;
                        double t = d / ar;
                        double f = 0.62 + 0.38 * (t * t * (3 - 2 * t));   // smoothstep 0.62→1.0
                        int k = iz * m + ix;
                        Color32 c32 = cs[k];
                        cs[k] = new Color32((byte)(c32.r * f), (byte)(c32.g * f), (byte)(c32.b * f), c32.a);
                    }
            }
            Debug.Log("BOOT-T propAO " + swg.ElapsedMilliseconds);
            // нормали — градиент высот, общие для соседних тайлов: у тайлов
            // крайние вершины продублированы, и RecalculateNormals по тайлу
            // дал бы шов освещения на каждой границе
            Vector3[] ns = new Vector3[m * m];
            M.PFor(0, m, iz =>
            {
                for (int ix = 0; ix < m; ix++)
                {
                    int k = iz * m + ix;
                    double gx = (fh[k + (ix < m - 1 ? 1 : 0)] - fh[k - (ix > 0 ? 1 : 0)]) / ((ix > 0 && ix < m - 1 ? 2 : 1) * cf);
                    double gz = (fh[k + (iz < m - 1 ? m : 0)] - fh[k - (iz > 0 ? m : 0)]) / ((iz > 0 && iz < m - 1 ? 2 : 1) * cf);
                    ns[k] = new Vector3((float)-gx, 1f, (float)-gz).normalized;
                }
            });
            Debug.Log("BOOT-T norms " + swg.ElapsedMilliseconds);
            // Земля — сетка тайлов TN×TN (128 м) вместо одного меша на весь
            // остров: один меш всегда целиком в кадре и в теневом проходе
            // (8,4 млн треугольников на десктопе), тайлы за пределами кадра и
            // теневой дистанции движок отсекает по границам
            const int TN = 16;
            int ts = (m - 1) / TN, w1 = ts + 1;
            // Этап 5а: копии вершин/нормалей тайлов — рабочая память визуальной
            // деформации (UpdateDeformation правит только dirty-чанки). Чанки
            // деформации 32 м кратны тайлу 128 м (и 1-м, и 2-м ячейкам), так
            // что границы чанков совпадают с границами тайлов — вершина
            // никогда не попадает в два чанка по позиции (дубли у тайлов есть,
            // WriteVert обновляет все копии)
            if (defMesh == null || defMesh.Length != TN * TN)
            {
                defMesh = new Mesh[TN * TN];
                defVert = new Vector3[TN * TN][];
                defNorm = new Vector3[TN * TN][];
                defSeen = new bool[TerrainDeformation.CGRID * TerrainDeformation.CGRID];
                defStamp = new float[TerrainDeformation.CGRID * TerrainDeformation.CGRID];
            }
            defTs = ts; defW1 = w1; defCell = cf; defM = m; defTN = TN;
            defTouched = false;
            Array.Clear(defSeen, 0, defSeen.Length);
            Array.Clear(defStamp, 0, defStamp.Length);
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
                    // копия для деформации: tv/tn переиспользуются по тайлам —
                    // клонируем (256 × 129² × (12+12) Б ≈ 10 МБ)
                    int ti = tz * TN + tx;
                    defMesh[ti] = mesh;
                    defVert[ti] = (Vector3[])tv.Clone();
                    defNorm[ti] = (Vector3[])tn.Clone();
                    GameObject tg = new GameObject("ground " + tx + "," + tz);
                    tg.transform.SetParent(go.transform, false);
                    tg.AddComponent<MeshFilter>().sharedMesh = mesh;
                    tg.AddComponent<MeshRenderer>().sharedMaterial = mat;
                }
            Debug.Log("BOOT-T tiles " + swg.ElapsedMilliseconds);
            return go;
        }

        // ============ этап 5а: визуальная деформация грунта ============
        // Колёса режут колею (TerrainDeformation: cut под колесом, berm по
        // краям); физика видит её через HAt = BaseHAt − OffsetAt. Меш земли
        // должен показать то же самое. Образец — VmxLab.UpdateGroundMesh, но
        // вместо радиуса вокруг байка здесь ТОЧНО dirty-чанки: система
        // деформации помечает изменённый чанк (TerrainDeformation.VisDirty —
        // флаг ставится Accumulate/AddBerm), VmxTerrain обновляет вершины
        // чанка (33×33 при ячейке 1 м) и гасит флаг. Полного перестроения
        // меша нет; коллайдер не тронут (физика читает OffsetAt сама).
        //
        // Вершина := World.HAt(x,z) — тот же источник, что у физики (базовая
        // высота минус OffsetAt); нормали — конечные разности(height) того же
        // патча высот, формула как при построении (−gx, 1, −gz).
        //
        // Вызов — VmxGame.Update (ветка play): без деформации (any=false) —
        // один флаг-чека; при сбросе состояния (TerrainDeformation.Reset
        // между прогонами) восстановленные вершины := BaseHAt.
        static Mesh[] defMesh;
        static Vector3[][] defVert, defNorm;
        static int defW1, defTs, defM, defTN;
        static double defCell = 1;
        static bool defTouched;
        static bool[] defSeen;          // чанк хоть раз обновлялся (для восстановления)
        static float[] defStamp;        // Time.time последнего обновления чанка (троттлинг 0.1 с)
        static float[] defPatch;        // патч высот чанка + 2 вершины отступа
        static List<int> defTiles = new List<int>(4);   // тронутые тайлы (≤4 на чанк)

        public static void UpdateDeformation()
        {
            if (defMesh == null) return;   // fast/lab/flat — визуального грунта нет
            if (!TerrainDeformation.any)
            {
                if (defTouched) RestoreDeformed();
                return;
            }
            const int CG = TerrainDeformation.CGRID;
            float now = Time.time;
            for (int cz = 0; cz < CG; cz++)
                for (int cx = 0; cx < CG; cx++)
                {
                    if (!TerrainDeformation.VisDirty(cx, cz)) continue;
                    int si = cz * CG + cx;
                    // Троттлинг: обновление чанка ≈ 0.5–1 мс (патч высот, кольцо
                    // нормалей, выкладка до 4 тайловых мешей), а во время езды
                    // чанк под колесом помечается каждый физшаг. Не чаще одного
                    // обновления чанка в 0.1 с — frameMs не растёт (колея растёт
                    // ~1.7 см/с, задержка 0.1 с ≈ 2 мм — не видно). visDirty
                    // остаётся выставленным до самого обновления
                    if (now - defStamp[si] < 0.1f) continue;
                    UpdateChunk(cx, cz, false);
                    TerrainDeformation.ClearVisDirty(cx, cz);
                    defStamp[si] = now;
                    if (!defSeen[si]) { defSeen[si] = true; defTouched = true; }
                }
        }

        // сброс деформации (TerrainDeformation.Reset обнулил чанки): вернуть
        // все когда-либо обновлённые вершины на базовую высоту
        static void RestoreDeformed()
        {
            const int CG = TerrainDeformation.CGRID;
            for (int si = 0; si < defSeen.Length; si++)
            {
                if (!defSeen[si]) continue;
                defSeen[si] = false;
                UpdateChunk(si % CG, si / CG, true);
            }
            defTouched = false;
        }

        static void UpdateChunk(int cx, int cz, bool restore)
        {
            // чанк деформации: [cx·32; (cx+1)·32) м, ячейки 1 м → вершинный
            // интервал [cx·span; cx·span+span] (span=32 при cf=1, 16 при cf=2)
            int span = TerrainDeformation.CHUNK / (int)defCell;
            int ix0 = cx * span, iz0 = cz * span;
            int ix1 = ix0 + span, iz1 = iz0 + span;
            // патч высот с отступом 2 вершины по контуру: нормали — конечные
            // разности патча (одна выборка HAt на вершину, не четыре). На краю
            // мира отступ обрезается — соседние индексы клампятся к патчу
            // (репликация края; на плане 1 вершина — односторонняя разность,
            // как при построении)
            int pw = span + 5;
            if (defPatch == null || defPatch.Length < pw * pw) defPatch = new float[pw * pw];
            int px0 = System.Math.Max(0, ix0 - 2), pz0 = System.Math.Max(0, iz0 - 2);
            int px1 = System.Math.Min(defM - 1, ix1 + 2), pz1 = System.Math.Min(defM - 1, iz1 + 2);
            int pcw = px1 - px0, pch = pz1 - pz0;
            for (int iz = pz0; iz <= pz1; iz++)
            {
                double z = iz * defCell - World.HALF;
                int row = (iz - pz0) * pw;
                for (int ix = px0; ix <= px1; ix++)
                {
                    double x = ix * defCell - World.HALF;
                    defPatch[row + ix - px0] = restore ? World.BaseHAt(x, z) : World.HAt(x, z);
                }
            }
            // вершины с кольцом 1 вершина для нормалей: позиция — только внутри
            // чанка, нормаль — всё кольцо (кольцо берётся из патча, согласовано
            // с деформированным краем)
            defTiles.Clear();
            int rx0 = System.Math.Max(0, ix0 - 1), rz0 = System.Math.Max(0, iz0 - 1);
            int rx1 = System.Math.Min(defM - 1, ix1 + 1), rz1 = System.Math.Min(defM - 1, iz1 + 1);
            for (int iz = rz0; iz <= rz1; iz++)
            {
                int r = iz - pz0;
                int rU = System.Math.Max(0, r - 1), rD = System.Math.Min(pch, r + 1);
                int dr = rD - rU;
                bool inZ = iz >= iz0 && iz <= iz1;
                for (int ix = rx0; ix <= rx1; ix++)
                {
                    int c = ix - px0;
                    int cL = System.Math.Max(0, c - 1), cR = System.Math.Min(pcw, c + 1);
                    int dc = cR - cL;
                    bool inX = ix >= ix0 && ix <= ix1;
                    bool inChunk = inX && inZ;
                    // нормаль: конечная разность патча (формула построения
                    // −gx, 1, −gz); на краю патча — кламп/репликация
                    float gx = (defPatch[r * pw + cR] - defPatch[r * pw + cL]) * (dc > 0 ? (float)(1 / (defCell * dc)) : 0f);
                    float gz = (defPatch[rD * pw + c] - defPatch[rU * pw + c]) * (dr > 0 ? (float)(1 / (defCell * dr)) : 0f);
                    float invLen = 1f / Mathf.Sqrt(gx * gx + 1 + gz * gz);
                    float nx = -gx * invLen, ny = invLen, nz = -gz * invLen;
                    if (inChunk)
                    {
                        float y = defPatch[r * pw + c];
                        WriteDefVert(ix, iz, y, nx, ny, nz);
                    }
                    else WriteDefNorm(ix, iz, nx, ny, nz);
                }
            }
            // выдача тронутых тайлов (копии → меши): максимум 4 на чанк
            for (int i = 0; i < defTiles.Count; i++)
            {
                int ti = defTiles[i];
                Mesh mesh = defMesh[ti];
                mesh.vertices = defVert[ti];
                mesh.normals = defNorm[ti];
                mesh.RecalculateBounds();
            }
        }

        // запись вершины (x,z не меняются — только y и нормаль) во ВСЕ копии
        // тайлового графа: граница ix кратна defTs лежит в двух тайлах
        // (local 0 текущего и local defTs предыдущего). Крайняя вершина мира
        // (ix = defTN·defTs) существует только в последнем тайле (local defTs)
        static void WriteDefVert(int ix, int iz, float y, float nx, float ny, float nz)
        {
            int tx = ix / defTs, lx = ix - tx * defTs;
            int tz = iz / defTs, lz = iz - tz * defTs;
            if (tx >= defTN) { tx = defTN - 1; lx = defTs; }
            if (tz >= defTN) { tz = defTN - 1; lz = defTs; }
            WriteDefCopy(tx, tz, lx, lz, y, nx, ny, nz);
            if (lx == 0 && tx > 0) WriteDefCopy(tx - 1, tz, defTs, lz, y, nx, ny, nz);
            if (lz == 0 && tz > 0)
            {
                WriteDefCopy(tx, tz - 1, lx, defTs, y, nx, ny, nz);
                if (lx == 0 && tx > 0) WriteDefCopy(tx - 1, tz - 1, defTs, defTs, y, nx, ny, nz);
            }
        }
        static void WriteDefNorm(int ix, int iz, float nx, float ny, float nz)
        {
            int tx = ix / defTs, lx = ix - tx * defTs;
            int tz = iz / defTs, lz = iz - tz * defTs;
            if (tx >= defTN) { tx = defTN - 1; lx = defTs; }
            if (tz >= defTN) { tz = defTN - 1; lz = defTs; }
            WriteDefCopyN(tx, tz, lx, lz, nx, ny, nz);
            if (lx == 0 && tx > 0) WriteDefCopyN(tx - 1, tz, defTs, lz, nx, ny, nz);
            if (lz == 0 && tz > 0)
            {
                WriteDefCopyN(tx, tz - 1, lx, defTs, nx, ny, nz);
                if (lx == 0 && tx > 0) WriteDefCopyN(tx - 1, tz - 1, defTs, defTs, nx, ny, nz);
            }
        }
        static void WriteDefCopy(int tx, int tz, int lx, int lz, float y, float nx, float ny, float nz)
        {
            if (tx < 0 || tz < 0 || tx >= defTN || tz >= defTN) return;
            int ti = tz * defTN + tx;
            int k = lz * defW1 + lx;
            Vector3 v = defVert[ti][k];
            v.y = y;
            defVert[ti][k] = v;
            defNorm[ti][k] = new Vector3(nx, ny, nz);
            TouchTile(ti);
        }
        static void WriteDefCopyN(int tx, int tz, int lx, int lz, float nx, float ny, float nz)
        {
            if (tx < 0 || tz < 0 || tx >= defTN || tz >= defTN) return;
            int ti = tz * defTN + tx;
            defNorm[ti][lz * defW1 + lx] = new Vector3(nx, ny, nz);
            TouchTile(ti);
        }
        static void TouchTile(int ti)
        {
            for (int i = 0; i < defTiles.Count; i++) if (defTiles[i] == ti) return;
            defTiles.Add(ti);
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
            // Коллайдер по ТОЙ ЖЕ билинейной поверхности 1 м, что и визуал
            // (HAt). Раньше — гранёный меш 2 м по вершинам HG: на пересечённой
            // земле гребни граней стояли до ~0.8 м выше гладкой поверхности,
            // подвеска (мера по HAt) их не видела, а капсула садилась на грань
            // — байк шёл в 0.8 м над видимой землёй («в воздухе», телеметрия
            // yOff=0.8 в 71% кадров, fast-прогон 19.12). Общая поверхность —
            // один источник правды для формы.
            // Меш режется на куски CH ячеек (256 м, 131 тыс. треугольников).
            // Один меш на всю карту (8.4 млн треугольников) — выше порога
            // PhysX 2 097 152 для «Fast Midphase», и движок терял в нём целые
            // области: предупреждение Unity в Player.log («Source mesh has over
            // 2,097,152 triangles ... collisions ... not be detected»), лучи
            // подвески из 1.3 м над землёй падали мимо, капсула шла сквозь
            // грунт — провалы у (−53,511) в смоуках 178–181, страховка
            // срабатывала по 16–68 раз. Куски под порогом; заодно брод-фаза
            // отбирает для луча/свипа 1–4 куска вместо обхода BVH на весь мир.
            // Вершины и индексы кусков — параллельно; сам MeshCollider и его
            // BVH — на главном потоке (фоновое запекание пробовали в 179:
            // готовило в 2–3 раза дольше — откатено)
            int n = World.N;
            double cf = World.CELL * 0.5;
            int m = 2 * n - 1;
            const int CH = 256;
            int nc = (m - 1 + CH - 1) / CH;
            Vector3[][] cvs = new Vector3[nc * nc][];
            int[][] ctris = new int[nc * nc][];
            M.PFor(0, nc * nc, ci =>
            {
                int cx = ci % nc, cz = ci / nc;
                int ix0 = cx * CH, iz0 = cz * CH;
                int nx = System.Math.Min(CH, m - 1 - ix0) + 1, nz = System.Math.Min(CH, m - 1 - iz0) + 1;
                Vector3[] vs = new Vector3[nx * nz];
                for (int jz = 0; jz < nz; jz++)
                {
                    double z = (iz0 + jz) * cf - World.HALF;
                    for (int jx = 0; jx < nx; jx++)
                    {
                        double x = (ix0 + jx) * cf - World.HALF;
                        vs[jz * nx + jx] = new Vector3((float)x, (float)World.HAt(x, z), (float)z);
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
                cvs[ci] = vs; ctris[ci] = tris;
            });
            Debug.Log("BOOT-T collMesh " + sw.ElapsedMilliseconds);
            PhysicsMaterial mat = new PhysicsMaterial
            {
                dynamicFriction = 1.1f,
                staticFriction = 1.3f,
                frictionCombine = PhysicsMaterialCombine.Maximum
            };
            GameObject go = new GameObject("ground colliders");
            go.transform.SetParent(root, false);
            for (int ci = 0; ci < nc * nc; ci++)
            {
                Mesh mesh = new Mesh();
                mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                mesh.vertices = cvs[ci];
                mesh.triangles = ctris[ci];
                mesh.RecalculateBounds();
                GameObject cg = new GameObject("ground collider " + (ci % nc) + "," + (ci / nc));
                cg.transform.SetParent(go.transform, false);
                cg.AddComponent<MeshFilter>().sharedMesh = mesh;
                MeshCollider mc = cg.AddComponent<MeshCollider>();
                mc.sharedMesh = mesh;
                mc.sharedMaterial = mat;
            }
            Debug.Log("BOOT-T collBVH " + sw.ElapsedMilliseconds + " chunks=" + nc * nc);
            // Аудит коллайдера (hash audit, только разработка): лучи вниз по
            // сетке 10 м по всей карте — промахи (дыры меша) и отклонение хита
            // от HAt; плюс карта 1 м вокруг px,pz (по умолчанию −53,511 — склон,
            // где смоуки 178–181 теряли лучи подвески)
            if (VmxGame.Audit)
            {
                var swa = System.Diagnostics.Stopwatch.StartNew();
                int mask = ~(1 << 31);
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                int tot = 0, miss = 0, big = 0; double maxAbs = 0;
                for (double z = -World.HALF + 5; z < World.HALF; z += 10)
                    for (double x = -World.HALF + 5; x < World.HALF; x += 10)
                    {
                        double h = World.HAt(x, z); tot++;
                        RaycastHit q;
                        if (!Physics.Raycast(new Vector3((float)x, (float)(h + 8), (float)z), Vector3.down, out q, 16f, mask, QueryTriggerInteraction.Ignore))
                        {
                            miss++;
                            if (miss <= 40) sb.Append("\nAUDIT miss x=").Append(x).Append(" z=").Append(z).Append(" h=").Append(h);
                            continue;
                        }
                        double dev = q.point.y - h;
                        if (System.Math.Abs(dev) > System.Math.Abs(maxAbs)) maxAbs = dev;
                        if (System.Math.Abs(dev) > 0.5 && big < 40)
                        {
                            big++;
                            sb.Append("\nAUDIT dev ").Append(dev.ToString("F2")).Append(" x=").Append(x).Append(" z=").Append(z).Append(" ").Append(q.collider.name);
                        }
                    }
                Debug.Log("AUDIT grid10 n=" + tot + " miss=" + miss + " dev>0.5=" + big + " maxDev=" + maxAbs.ToString("F2") +
                          " ms=" + swa.ElapsedMilliseconds + sb);
                System.Text.StringBuilder sm = new System.Text.StringBuilder();
                int lm = 0;
                double px = VmxGame.ProbeX, pz = VmxGame.ProbeZ;
                for (int jz = -16; jz <= 16; jz++)
                {
                    for (int jx = -16; jx <= 16; jx++)
                    {
                        double x = px + jx, z = pz + jz, h = World.HAt(x, z);
                        RaycastHit q;
                        if (!Physics.Raycast(new Vector3((float)x, (float)(h + 8), (float)z), Vector3.down, out q, 16f, mask, QueryTriggerInteraction.Ignore)) { sm.Append('X'); lm++; }
                        else
                        {
                            double dev = q.point.y - h;
                            sm.Append(dev > 0.5 ? 'P' : dev < -0.5 ? 'D' : System.Math.Abs(dev) > 0.1 ? '~' : '.');
                        }
                    }
                    sm.Append('\n');
                }
                Debug.Log("AUDIT local " + px + "," + pz + " miss=" + lm + " (X мимо, P выше HAt>0.5, D ниже HAt>0.5, ~ отклонение>0.1 м)\n" + sm);
            }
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

        // запись о постановке пропса: «что и где» (решение) отделено от
        // «выдать в меш». Решения чистые (хэши, HAt, маски) и считаются по
        // строкам сетки параллельно; выдача идёт по тайлам параллельно — меш
        // каждого тайла пишет один поток, записи тайла идут в исходном
        // порядке скана, так что сами меши те же. Модели грузит только
        // главный поток (Resources.Load) до параллельной выдачи. AO-пятна и
        // коллизии собираются потом в исходном порядке скана — мир и хэш
        // пропсов те же, что были (пропсы занимали 5.4 с старта в один поток)
        struct PropRec
        {
            public int tile, kind; public string mdlName; public KenneyModel mdl;
            public double x, z, gy, h, yaw, snowY, snowAmt, pr, tint;
        }

        // детерминированный скан всей карты сеткой 6 м; зоны: русло каньона
        // (камни), дюнное поле (кактусы/кустарник), пляж (пальмы), джунгли
        // (пальмы/широкие), снежники (ели с шапкой), склоны (скалы), луга
        // (цветы/трава, без коллизии), каменные сады (плиты)
        static int FillProps(Transform root, Material mat, PropHash props)
        {
            // T1: список AO-пятн чистится — мир перестраивается целиком,
            // Place наберёт его заново
            Kenney.ao.Clear();
            // пропсы — тем же тайлам 256 м (8×8), а не четыре меша на весь
            // остров: дальние тайлы не рисуются в кадре и в тенях
            const int PTN = 8;
            double PTS = World.WORLD / PTN;
            MB[][] ptiles = new MB[PTN * PTN][];
            // сетка 6 м вместо 8: мир выходил пустым (ряды пикетов на горизонте,
            // скриншоты смоки108) — плотность ×1.8
            const double PR = 6;
            const int PI0 = -171, PI1 = 170;
            // запись решения: тайл — по точке сетки (px, pz), как прежде
            // брали TB(kind, px, pz); постановка — в (x, z)
            void Rec(List<PropRec> row, int kind, double tx, double tz, string mn,
                     double x, double z, double gy, double h, double yaw, double snowY, double snowAmt, double pr, double tint)
            {
                int txi = M.ClampI((int)Math.Floor((tx + World.HALF) / PTS), 0, PTN - 1);
                int tzi = M.ClampI((int)Math.Floor((tz + World.HALF) / PTS), 0, PTN - 1);
                row.Add(new PropRec
                {
                    tile = txi * PTN + tzi, kind = kind, mdlName = mn,
                    x = x, z = z, gy = gy, h = h, yaw = yaw, snowY = snowY, snowAmt = snowAmt, pr = pr, tint = tint
                });
            }
            // решения — по строкам параллельно (каждая строка пишет свой список)
            List<PropRec>[] rows = new List<PropRec>[PI1 - PI0 + 1];
            M.PFor(PI0, PI1 + 1, pi =>
            {
                List<PropRec> row = new List<PropRec>();
                for (int pj = PI0; pj <= PI1; pj++)
                {
                    double jx = M.Hash2(pi * 13 + 7, pj * 29 + 3), jz = M.Hash2(pi * 31 + 11, pj * 17 + 5);
                    double px = pi * PR + jx * PR, pz = pj * PR + jz * PR;
                    bool inFeat = false;
                    for (int fi = 0; fi < World.RHY.Count && !inFeat; fi++) inFeat = InBox(World.RHY[fi], px, pz);
                    for (int fi = 0; fi < World.WHO.Count && !inFeat; fi++) inFeat = InBox(World.WHO[fi], px, pz);
                    if (inFeat) continue;
                    double h = World.HAt(px, pz);
                    // T1: лес спускается к самому урезу — порог 0.05 м над
                    // водой (было 0.5); h >= SEA, так что в воде пропсов нет
                    if (h < World.SEA + 0.05) continue;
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
                            Rec(row, 2, px, pz, PICK(CACT, jz), px, pz, h, 1.0 + jx * 1.2, yaw, -1, 0, 0.5, 0);
                        else if (M.Hash2(pi * 3 + 29, pj * 5 + 17) < 0.16)
                            Rec(row, 2, px, pz, PICK(FLAT, jz), px, pz, h, 0.5 + jx * 0.4, yaw, -1, 0, 0, 0);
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
                            Rec(row, 0, px, pz, PICK(PALM, jz), px, pz, h, 4.5 + jx * 3, yaw, -1, 0, 0.6, 0);
                        continue;
                    }
                    // джунгли: пальмы и широкие деревья, кусты под пологом
                    double jm = World.JungleMask(px, pz, h, sl);
                    if (jm > 0.35)
                    {
                        if (jx < jm * 0.9)
                            Rec(row, 0, px, pz, jz < 0.5 ? PICK(PALM, jx) : PICK(OAK, jx), px, pz, h, 6.5 + jz * 4, yaw, -1, 0, 0.65, 0);
                        else if (M.Hash2(pi * 5 + 19, pj * 23 + 29) < jm * 0.8)
                        {
                            double qx = px + 2.6, qz = pz + 2.6;
                            Rec(row, 2, px, pz, PICK(BUSH, jx), qx, qz, World.HAt(qx, qz), 0.9 + jx * 0.5, yaw, -1, 0, 0.55, 0);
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
                        // ёлки крупнее и ниже по снегу: P0-3 (скрин 19.12) —
                        // дальние сосны читались белыми шипами: шапка от 0.45
                        // высоты закрашала бо́льшую часть конуса
                        double th = (8 + jz * 5) * (0.8 + 0.6 * M.Hash2(pi * 91 + 13, pj * 83 + 29));
                        string tn = jx > fm * 0.45 ? PICK(OAK, jz) : PICK(PINE, jz);
                        Rec(row, 0, px, pz, tn, px, pz, h, th, yaw, -1, 0, 0.6 + jz * 0.2,
                            (M.Hash2(pi * 47 + 5, pj * 59 + 7) - 0.5) * 0.16);
                    }
                    else if (h > 50 && M.Hash2(pi * 13 + 1, pj * 19 + 7) < 0.10)
                    {
                        // снежники: ели со снежной шапкой (snowY в локальных
                        // координатах модели: выше — белый)
                        Rec(row, 0, px, pz, PICK(PINE, jz), px, pz, h, 7 + jz * 5, yaw, 0.62, 0.6, 0.6, 0);
                    }
                    else if (M.Hash2(pi * 29 + 3, pj * 23 + 11) < 0.08 * VmxQuality.VegMul)
                    {
                        // луга: цветы и трава — декорация без коллизии;
                        // плотность ×VegMul (десктоп 2.2, lite 1.0)
                        Rec(row, 3, px, pz, jx < 0.5 ? PICK(FLOW, jz) : PICK(FLAT, jz), px, pz, h, 0.35 + jx * 0.3, yaw, -1, 0, 0, 0);
                    }
                    // каменные сады: плиты Kenney убраны (пользователь),
                    // круги CR_GARDENS остаются для semantics трассы
                }
                rows[pi - PI0] = row;
            });
            // общий порядок — строки → колонки, как в прежнем однократном скане
            List<PropRec> all = new List<PropRec>();
            for (int r = 0; r < rows.Length; r++) all.AddRange(rows[r]);
            // валуны и брёвна на колее (CR_OBST): видимые пропсы поверх бугров
            for (int i = 0; i < World.CR_OBST.Count; i++)
            {
                ObstDef O = World.CR_OBST[i];
                double oh = World.HAt(O.x, O.z);
                if (O.log) Rec(all, 1, O.x, O.z, i % 2 == 0 ? "log" : "log_large", O.x, O.z, oh, 0.6, i * 1.3, -1, 0, 1.2, 0);
                else Rec(all, 1, O.x, O.z, i % 2 == 0 ? "rock_largeA" : "rock_largeB", O.x, O.z, oh, 1.8 + O.r * 0.4, i * 1.3, -1, 0, O.r * 0.8, 0);
            }
            int count = all.Count;
            List<int>[] byTile = new List<int>[PTN * PTN];
            // модели грузит только главный поток (Resources.Load); после этого
            // параллельная выдача работает с готовыми объектами без кэша
            for (int i = 0; i < all.Count; i++)
            {
                PropRec rc = all[i];
                rc.mdl = Kenney.Load(rc.mdlName);
                all[i] = rc;
                if (byTile[rc.tile] == null) byTile[rc.tile] = new List<int>();
                byTile[rc.tile].Add(i);
            }
            bool[] placed = new bool[all.Count];
            M.PFor(0, PTN * PTN, t =>
            {
                List<int> idx = byTile[t];
                if (idx == null) return;
                MB[] b = new MB[4];
                for (int k = 0; k < 4; k++) b[k] = new MB();
                for (int q = 0; q < idx.Count; q++)
                {
                    int i = idx[q];
                    PropRec rc = all[i];
                    KenneyModel m = rc.mdl;
                    if (m == null || !m.ok || m.v.Count == 0) continue;
                    Kenney.PlaceGeom(b[rc.kind], m, rc.x, rc.z, rc.gy, rc.h, rc.yaw, rc.snowY, rc.snowAmt, rc.tint);
                    placed[i] = true;
                }
                ptiles[t] = b;
            });
            // AO-пятна и коллизии — в исходном порядке скана: дедупликация
            // PropHash (внутри 1 м) и порядок списка AO зависят от него
            for (int i = 0; i < all.Count; i++)
            {
                if (!placed[i]) continue;
                PropRec rc = all[i];
                Kenney.AoAdd(rc.mdl, rc.x, rc.z, rc.h);
                if (rc.pr > 0) props.Add(rc.x, rc.z, rc.pr);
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