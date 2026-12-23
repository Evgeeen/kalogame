// PhysicsTestTrack — отдельная тестовая трасса (ТЗ этапа 1) на ТОМ ЖЕ
// физическом ядре, что и игра: World.HG прошивается heightfield-профилем,
// коллайдер — меш из World.HAt (тот же путь, что VmxLab.BuildCollider /
// VmxTerrain.BuildGroundCollider), риг — VmxVehicle.BuildRig, поверхности —
// окрашенная сетка World.TSURF (SurfFromH-override).
//
// Планировка вдоль s (м, от(origin CX,CZ); x-проекция = s):
//   s   0..30   ровная площадка (спавн s=10)
//   s  30..230  прямая для разгона (200 м)
//   s 230..270  зона торможения; пятно SAND (μ ниже) s 238..262 — потеря
//               сцепления переднего колеса (тест 8)
//   s 270..396  поворот постоянного радиуса: дуга вправо κ=+1/60
//               (s 270..333, ~60°) + дуга влево κ=−1/60 (s 333..396) —
//               курс возвращается, боковое смещение ~+30 м (тесты 5,7)
//   s 400..480  S-образный: дуга вправо κ=+1/45 (400..420) + влево
//               κ=−1/45 (420..440) + выезд 440..480 (тест 6)
//   s 490..570  неровности: осиниллоида 3 м / 0.20 м (тест 10)
//   s 580..596  рампа-трамплин: подъём 0→2.4 м (тесты 11-13)
//   s 596..604  обрыв: 2.4→−0.4 м
//   s 604..650  площадка приземления (−0.4 м), выезд 650..690
//
// Ось s — по x-проекции (кривизна ≤60°, x монотонна); осевой профиль
// функций зависит только от s, поперёк — своднение к H0 на ±12..22 м
// (как latByIz у VmxLab.BuildPolygon). Центрлайн (xc,zc)(s) интегрируется
// по курсу θ(s)=∫κ — таблицы clX/clZ/clYaw с шагом 0.25 м; ZcAt/YawAt —
// доступ контроллеру тестов (pure pursuit-держатели курса, как drill9/10).
//
// Запуск:
//   билд:   VmxGame -vmx-hash "test=NN"            (NN=1..14, VmxGame
//           строит трассу вместо мира и поднимает VmxTestController)
//   сцена:  Assets/Scenes/PhysicsTestTrack.unity — автономный SelfBoot
//           (камера/свет/конфиг/полигон/риг), тест из поля testN.
using System;
using UnityEngine;

namespace Vmx
{
    public class VmxTestTrack : MonoBehaviour
    {
        // номер теста для автономного сцены-запуска (инспектор/VmxTestTrackScene)
        public int testN = 1;
        // включить Physics Debug Overlay при SelfBoot (хедлесс-прогоны не
        // смотрят — оверлей всё равно дёшев; хеш overlay=1 в билде)
        public bool overlay = true;

        public const double H0 = 3.0;          // базовая высота (как lab H0)
        public static double CX = -350, CZ = 0; // начало трассы (мир: x −390..+390)
        public const double S_MAX = 740;       // конец таблицы центрлайна

        // зоны (s, м)
        public const double S_PAD_END = 30, S_STRAIGHT_END = 230, S_BRAKE_END = 270;
        public const double S_CORNER1 = 333, S_CORNER_END = 396;
        public const double S_SLALOM1 = 420, S_SLALOM_END = 440, S_SLALOM_EXIT = 480;
        public const double S_WHOOPS0 = 490, S_WHOOPS1 = 570;
        public const double S_KICK0 = 580, S_KICK1 = 596, S_LIP_END = 604;
        public const double S_LAND_END = 650;
        // JT-01 эталон (ТЗ): кривая разгона 660..678.13, касательная 25° на краю
        public const double S_JT0 = 660, S_JT1 = 678.13;
        // пятно SAND (тест 8)
        public const double S_SAND0 = 238, S_SAND1 = 262, SAND_LAT = 14;

        const double K_CORNER = 1.0 / 60.0;    // κ дуг поворота (R=60)
        const double K_SLALOM = 1.0 / 45.0;    // κ дуг S-образного (R=45)
        const double CL_STEP = 0.25;           // шаг таблицы центрлайна, м

        // таблица центрлайна: θ(s) интеграл κ(s), (x,z) — интеграл (cosθ,sinθ)
        static double[] clYaw, clX, clZ;
        static int clN;

        static bool selfBoot;
        static VmxTestTrack live;
        static MeshCollider groundMc;
        Camera cam;

        // ============ центрлайн ============

        // кривизна по s (x-проекция): дуги как в шапке
        public static double CurvAt(double s)
        {
            if (s >= 270 && s < S_CORNER1) return K_CORNER;        // вправо
            if (s >= S_CORNER1 && s < S_CORNER_END) return -K_CORNER; // влево
            if (s >= 400 && s < S_SLALOM1) return K_SLALOM;        // вправо
            if (s >= S_SLALOM1 && s < S_SLALOM_END) return -K_SLALOM; // влево
            return 0;
        }

        static void BuildCenterline()
        {
            clN = (int)(S_MAX / CL_STEP) + 2;
            clYaw = new double[clN]; clX = new double[clN]; clZ = new double[clN];
            double th = 0, x = 0, z = 0;
            for (int i = 0; i < clN; i++)
            {
                double s = i * CL_STEP;
                th += CurvAt(s) * CL_STEP;
                clYaw[i] = th;
                x += Math.Cos(th) * CL_STEP;
                z += Math.Sin(th) * CL_STEP;
                clX[i] = x; clZ[i] = z;
            }
        }

        // интерполяция таблиц по s (arc-параметр); x-проекция s отличается
        // от arc-длины в дугах — для lat-вычислений это ≤10-15% в повороте,
        // чего хватает держателю курса с запасом гейта
        static int IndexFor(double s) { return M.ClampI((int)Math.Floor(s / CL_STEP), 0, clN - 2); }

        public static double YawAt(double s)
        {
            if (clYaw == null) return 0;
            int i = IndexFor(s); double f = s / CL_STEP - i;
            return clYaw[i] + (clYaw[i + 1] - clYaw[i]) * f;
        }
        public static double ZcAt(double s)
        {
            if (clZ == null) return 0;
            int i = IndexFor(s); double f = s / CL_STEP - i;
            return clZ[i] + (clZ[i + 1] - clZ[i]) * f;
        }
        // s-координата объекта по мировой x (обратная x(s): x монотонна)
        public static double TrackS(double x)
        {
            if (clX == null) return x - CX;
            double sx = x - CX;
            // clX[i] — arc-пространство; ищем i по clX
            int lo = 0, hi = clN - 1;
            while (lo < hi) { int mid = (lo + hi) / 2; if (clX[mid] < sx) lo = mid + 1; else hi = mid; }
            int i = M.ClampI(lo, 1, clN - 1);
            double f = (sx - clX[i - 1]) / Math.Max(1e-9, clX[i] - clX[i - 1]);
            return (i - 1 + f) * CL_STEP;
        }
        public static double TrackLat(double x, double z)
        {
            return z - CZ - ZcAt(TrackS(x));
        }

        // ============ высотный профиль ============

        // фичи по s (до поперечного своднения): неровности, рампа, обрыв,
        // площадка приземления
        public static double FeatH(double s)
        {
            double h = 0;
            // неровности 490..570: осиниллоида 3 м / 0.20 м,.fade 5 м по краям
            if (s > S_WHOOPS0 && s < S_WHOOPS1)
            {
                double fade = M.Sstep((s - S_WHOOPS0) / 5) * (1 - M.Sstep((s - (S_WHOOPS1 - 5)) / 5));
                h += 0.10 * (1 - Math.Cos(2 * Math.PI * (s - S_WHOOPS0) / 3.0)) * fade;
            }
            // рампа 580..596: линейный подъём 0→2.4
            if (s >= S_KICK0 && s < S_KICK1) h += 2.4 * (s - S_KICK0) / (S_KICK1 - S_KICK0);
            // обрыв 596..604: 2.4→−0.4 (Sstep), площадка −0.4 до 650,
            // своднение к 0 на 650..660
            if (s >= S_KICK1 && s < S_LIP_END) h += 2.4 + (-2.8) * M.Sstep((s - S_KICK1) / (S_LIP_END - S_KICK1));
            else if (s >= S_LIP_END && s < S_LAND_END) h += -0.4;
            else if (s >= S_LAND_END && s < S_LAND_END + 10) h += -0.4 * (1 - M.Sstep((s - S_LAND_END) / 10));
            // JT-01 (ТЗ прыжков, 24.12): эталонный трамплин — кривая разгона
            // 660..678.13 (гориз. 18.13 м, подъём 2 м, касательная на краю
            // tan25°=0.466: h=2·u^4.22 даёт h'(1)=0.466), обрыв 678.13..682
            // (2→0), посадочная площадка = базовый 0 (перепад −2 м к краю).
            if (s >= S_JT0 && s < S_JT1)
            {
                double u = (s - S_JT0) / (S_JT1 - S_JT0);
                h += 2.0 * Math.Pow(u, 4.22);
            }
            else if (s >= S_JT1 && s < S_JT1 + 4)
                h += 2.0 * (1 - M.Sstep((s - S_JT1) / 4));
            return h;
        }

        // поперечное своднение фич к H0: 1 внутри ±12 м, 0 за ±22 м (как lab)
        static double LatMask(double lat) { return 1 - M.Sstep((Math.Abs(lat) - 12) / 10); }

        // ============ постройка мира ============

        public static void BuildPolygon()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            BuildCenterline();
            int n = World.N;
            World.HG = new float[n * n];
            World.CLIFF = new float[n * n];
            World.FEAT = new bool[n * n];
            World.TSURF = new float[n * n];
            for (int i = 0; i < n * n; i++) World.TSURF[i] = World.GRASS;
            for (int iz = 0; iz < n; iz++)
            {
                double z = iz * World.CELL - World.HALF;
                int row = iz * n;
                for (int ix = 0; ix < n; ix++)
                {
                    double x = ix * World.CELL - World.HALF;
                    double sx = x - CX;
                    double lat = TrackLat(x, z);
                    double m = LatMask(lat);
                    World.HG[row + ix] = (float)(H0 + FeatH(sx) * m);
                    // окраска поверхностей: полоса трассы DIRT, пятно SAND
                    if (sx > -30 && sx < S_MAX - 20 && Math.Abs(lat) < 26)
                    {
                        World.TSURF[row + ix] = World.DIRT;
                        if (sx > S_SAND0 && sx < S_SAND1 && Math.Abs(lat) < SAND_LAT)
                            World.TSURF[row + ix] = World.SAND;
                    }
                }
            }
            World.LabGeom = true;
            World.SPAWN.x = CX + 10; World.SPAWN.z = CZ; World.SPAWN.h = H0;
            // trackGrid пуст в режиме без главного трека — как у lab: null-ячейки
            if (World.trackGrid.Count == 0)
                for (int i = 0; i < World.TGRID_N * World.TGRID_N; i++) World.trackGrid.Add(null);
            Debug.Log("TEST TRACK polygon origin=" + CX + "," + CZ + " h0=" + H0 +
                      " len=" + S_MAX + " fill=" + sw.ElapsedMilliseconds + "ms");
        }

        // коллайдер земли: меш 1 м из World.HAt — тот же путь, что у lab
        public static void BuildCollider(Transform root)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            double x0 = CX - 40, z0 = CZ - 70;
            int nx = (int)(S_MAX + 80), nz = 160;   // s −40..740, z ±70..90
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
            // fix 22.12: рендер земли — раньше был только MeshCollider,
            // в игроке трасса невидима (байк «в воздухе»: контакт F=1 R=1,
            // а в кадре только небо — замер windowed-записи 22.12).
            // Вершинные цвета по TSURF: DIRT — коричневый, SAND — жёлтый,
            // GRASS — зелёный; лёгкий тон по высоте для читаемости рельефа
            Color[] cols = new Color[nx * nz];
            for (int jz = 0; jz < nz; jz++)
            {
                double z = z0 + jz;
                for (int jx = 0; jx < nx; jx++)
                {
                    double x = x0 + jx;
                    int si = World.SurfaceIdx(x, z);
                    Color c = si == World.SAND ? new Color(0.76f, 0.66f, 0.38f)
                            : si == World.DIRT ? new Color(0.42f, 0.33f, 0.24f)
                            : new Color(0.36f, 0.46f, 0.28f);
                    double h = World.HAt(x, z);
                    float shade = (float)(0.92 + 0.02 * h);
                    cols[jz * nx + jx] = new Color(c.r * shade, c.g * shade, c.b * shade, 1f);
                }
            }
            mesh.colors = cols;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            GameObject go = new GameObject("test track ground");
            go.transform.SetParent(root, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = Structures.VmxMaterial();
            MeshCollider mc = go.AddComponent<MeshCollider>();
            mc.sharedMesh = mesh;
            mc.sharedMaterial = new PhysicsMaterial
            {
                dynamicFriction = 1.1f,
                staticFriction = 1.3f,
                frictionCombine = PhysicsMaterialCombine.Maximum
            };
            groundMc = mc;
            Debug.Log("TEST TRACK collider verts=" + (nx * nz) + " tris=" + (tris.Length / 3) +
                      " build=" + sw.ElapsedMilliseconds + "ms");
        }

        // ============ запуск ============

        // из VmxGame (hash test=NN): трасса построена, риг стоит на SPAWN
        public static void Begin(int testN)
        {
            GameObject go = new GameObject("vmxTestTrack");
            live = go.AddComponent<VmxTestTrack>();
            live.testN = testN;
            live.Init();
        }

        void Start()
        {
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
            VmxConfig.Load(null);
            BuildPolygon();
            GameObject root = new GameObject("testTrack");
            BuildCollider(root.transform);
            VmxVehicle.BuildRig(root.transform);
            if (overlay) VmxDebugOverlay.Spawn(cam);
            Init();
        }

        void Init()
        {
            Bike b = Sim.bike;
            // сброс состояния байка — как VmxLab.ResetBike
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
            // респавны считаем сами и целитим вдоль трассы (как lab OnRespawnUi)
            Sim.OnRespawnUi = why =>
            {
                Debug.Log("TEST TRACK RESPAWN " + why + " t=" + b.runT.ToString("F1") +
                          " at " + b.x.ToString("F0") + "," + b.z.ToString("F0"));
                VmxTestController.NotifyRespawn();
                b.yaw = YawOf(VmxTestController.LastS);
                if (VmxVehicle.Inst != null)
                    VmxVehicle.Inst.Place(b.x, b.z, b.yaw);
            };
            PlaceAtS(10, 0);
            Sim.state = "play";
            Time.timeScale = 1f;
            VmxTestController.Start(testN);
            int surf0 = World.SurfaceIdx(b.x, b.z);
            Debug.Log("TEST TRACK START test=" + testN + " origin=" + CX + "," + CZ +
                      " spawnS=10 seed=" + M.Seed + " surf=" + surf0 +
                      " grip=" + World.SURF_GRIP[surf0].ToString("F2") +
                      " cfg=" + (VmxConfig.PathUsed ?? "-"));
        }

        // постановка на трассу: s (arc-м), курс по центрлайну, скорость v0 (м/с)
        public static void PlaceAtS(double s, double v0)
        {
            double x = CX + (clX != null ? InterpX(s) : s);
            double z = CZ + ZcAt(s);
            double yaw = YawOf(s);
            VmxTestController.LastS = s;
            if (VmxVehicle.Inst != null)
            {
                VmxVehicle.Inst.Place(x, z, yaw);
                if (v0 != 0)
                {
                    // forward из yaw немедленно (transform rb ещё не синхронизирован)
                    VmxVehicle.Inst.rb.linearVelocity = new Vector3(
                        (float)(Math.Sin(yaw) * v0), 0, (float)(Math.Cos(yaw) * v0));
                }
            }
            Sim.bike.x = x; Sim.bike.z = z; Sim.bike.yaw = yaw;
        }

        static double InterpX(double s)
        {
            int i = IndexFor(s); double f = s / CL_STEP - i;
            return clX[i] + (clX[i + 1] - clX[i]) * f;
        }

        // мировая x центрлайна по arc-s (для pure-pursuit целей контроллера)
        public static double XcAt(double s) { return CX + InterpX(s); }

        // курс рига (compass-convention b.yaw: forward=(sin yaw, cos yaw))
        // по курсу центрлайна θ: forward=(cos θ, sin θ) ⇒ yaw = π/2 − θ
        public static double YawOf(double s) { return Math.PI / 2 - YawAt(s); }

        void FixedUpdate()
        {
            // автономный запуск: без VmxGame игровой слой шагаем сами (как lab)
            if (selfBoot && VmxGame.instance == null)
            {
                if (Sim.state == "play") { Sim.SimStep(Time.fixedDeltaTime); Sim.bike.runT += Time.fixedDeltaTime; }
            }
        }

        // сброс статики при входе в Play (Enter Play Mode Options)
        public static void ResetStatics()
        {
            live = null; selfBoot = false; groundMc = null;
            clYaw = null; clX = null; clZ = null; clN = 0;
            World.TSURF = null;
            World.LabGeom = false;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetOnSubsystemRegistration()
        {
            ResetStatics();
            Debug.Log("VMX RESET VmxTestTrack statics (SubsystemRegistration)");
        }
    }
}
