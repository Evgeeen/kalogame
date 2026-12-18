// Точка входа Unity-порта: аргументы, игровой цикл (SUB-подшаги как в JS frame()),
// ввод, камера, визуал байка, HUD/миникарта через OnGUI, startGame/finish/respawn.
// Звук, частицы и WS-мультиплеер — второй этап (в JS-оригинале секции audio/net/particles).
using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace Vmx
{
    public class VmxGame : MonoBehaviour
    {
        // ---- флаги из hash/аргументов (как H в JS) ----
        public static int Seed;
        public static bool BotLog, Perf, NoCard, Side, NoDamage, Auto, NoSound, LiteHash, WView;
        static int ShotEvery, capN, shotF;
        static bool topView;
        static int camFront;                 // 0 — вид изза спины, 1 — спереди байка
        public static int TMax;
        public static double[] TP;
        public static double[] ProfAt;
        public static double[] TrkAt;
        public static int Task0;
        public static int Sub = 1;
        public static string Hold = "";
        public static bool FTrace;
        public static bool WorldDump;
        public static bool Flat;   // отладка: плоская земля вместо террейна

        // ---- мультиплеер (VmxNet) ----
        public static VmxGame instance;
        public static int NetSeedOverride;   // seed из «start»: мир перестраивается
                                             // под него после перезагрузки сцены
        public static bool NetAutoStart;     // после такой перезагрузки — сразу гонка
        static bool netAutoConnect;          // net=CODE в hash — войти в зал сразу
        static string netRoomInput = "MX", netNameInput = "Гонщик";

        // ---- замер фаз запуска: строки BOOT-T <фаза> <мс> в логе. Дешёвые,
        // остаются в билде навсегда: «долго стартует» чиним по цифрам, а не
        // на глаз. bootSw стартует с инициализации класса (перед Awake);
        // отдельная строка unity->awake ловит время самого движка до Awake.
        static readonly System.Diagnostics.Stopwatch bootSw = System.Diagnostics.Stopwatch.StartNew();
        static void BootT(string phase) { Debug.Log("BOOT-T " + phase + " " + bootSw.ElapsedMilliseconds); }

        // ---- сцена ----
        Camera cam;
        GameObject chunksRoot;
        PropHash propHash = new PropHash();
        Material chunkMat;
        Transform bikeGrp, riderGrp, bikeFrame, frontWheel, rearWheel, faceGrp, bodyGrp;
        double wheelSpin; // накопленный угол качения колёс (рад), от скорости байка
        GameObject cacheGo;
        bool ready;
        // текст ошибки построения мира: в WebGL Application.Quit ничего не
        // делает, и без него игрок навсегда остаётся на «генерация мира…»
        static string bootError;

        // ---- состояние цикла ----
        double hudT, perfT, quitT = -1, lastReal;
        static double toastT;
        static string toastMsg = "";
        int frameN;
        double camX, camY, camZ;
        bool paused;
        double readyReal;          // момент ready=true — для BOOT-T ready->frame1
        bool f1Logged;

        // ---- миникарта ----
        Texture2D mmBase, mmShow;
        Color32[] mmPix;
        const int MM = 150;

        // ============ аргументы ============
        static string GetArgHash()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "-vmx-hash" && i + 1 < args.Length) return args[i + 1];
                if (args[i].StartsWith("-vmx-hash=")) return args[i].Substring(11);
            }
            try
            {
                string url = Application.absoluteURL;
                int h = url.IndexOf('#');
                if (h >= 0) return url.Substring(h + 1);
            }
            catch { }
            return "";
        }

        static bool Has(string h, string key) { return h.IndexOf(key) >= 0; }
        static int MatchInt(string h, string key, int def)
        {
            int i = h.IndexOf(key + "=");
            if (i < 0) return def;
            int j = i + key.Length + 1, k = j;
            while (k < h.Length && (char.IsDigit(h[k]) || h[k] == '-')) k++;
            int v;
            return int.TryParse(h.Substring(j, k - j), out v) ? v : def;
        }
        static string MatchStr(string h, string key)
        {
            int i = h.IndexOf(key + "=");
            if (i < 0) return null;
            int j = i + key.Length + 1, k = j;
            while (k < h.Length && h[k] != '&') k++;
            string v = h.Substring(j, k - j);
            return v.Length > 0 ? v : null;
        }
        static double[] MatchTP(string h)
        {
            int i = h.IndexOf("tp=");
            if (i < 0) return null;
            int j = i + 3, k = j;
            while (k < h.Length && h[k] != ',' && h[k] != '&') k++;
            string sx = h.Substring(j, k - j);
            if (k >= h.Length || h[k] != ',') return null;
            k++; j = k;
            while (k < h.Length && (char.IsDigit(h[k]) || h[k] == '-' || h[k] == '.')) k++;
            string sz = h.Substring(j, k - j);
            double x, z;
            if (!double.TryParse(sx, out x) || !double.TryParse(sz, out z)) return null;
            return new double[] { x, z };
        }

        static void ParseArgs()
        {
            string h = GetArgHash();
            BotLog = Has(h, "botlog");
            Perf = Has(h, "perf");
            NoCard = Has(h, "nocard");
            Side = Has(h, "side");
            NoDamage = Has(h, "nodamage");
            Auto = Has(h, "auto");
            // lite=1 — лёгкий пресет качества на любом плеере (проверка webgl-версии на десктопе)
            LiteHash = Has(h, "lite");
            WorldDump = Has(h, "world");
            Flat = Has(h, "flat");
            // тесты гоняю без окна-шума: nosound глушит мотор и одношоты
            NoSound = Has(h, "nosound");
            // wview — dev-вид: старт у озера, камера на воду (проверка
            // отражений/пены без поездок по карте)
            WView = Has(h, "wview");
            if (NoSound) VmxAudio.Muted = true;
            Hold = "";
            // имя не «ft»: MatchInt(h,"t") ловит «t=1» внутри «ft=1» → TMax=1
            FTrace = Has(h, "trace");
            int hi = h.IndexOf("hold=");
            if (hi >= 0)
            {
                int e = h.IndexOf('&', hi);
                Hold = e < 0 ? h.Substring(hi + 5) : h.Substring(hi + 5, e - hi - 5);
            }
            TMax = MatchInt(h, "t", 0);
            TP = MatchTP(h);
            // prof=x,z — сетка высот вокруг точки в WORLDDUMP (диагностика карманов)
            int pi = h.IndexOf("prof=");
            if (pi >= 0)
            {
                int e2 = h.IndexOf('&', pi);
                string ps = e2 < 0 ? h.Substring(pi + 5) : h.Substring(pi + 5, e2 - pi - 5);
                string[] pp = ps.Split(',');
                double px2, pz2;
                if (pp.Length == 2 && double.TryParse(pp[0], out px2) && double.TryParse(pp[1], out pz2))
                    ProfAt = new double[] { px2, pz2 };
            }
            // trk=t0,t1 — дамп геометрии главной трассы (x,z,T,CURV,fh) в
            // WORLDDUMP: диагностика серпантин/спуск-ловушек. Держать trk=
            // ПОСЛЕДНИМ в hash (значение берётся до '&', как у prof=)
            int xi = h.IndexOf("trk=");
            if (xi >= 0)
            {
                int e3 = h.IndexOf('&', xi);
                string xs = e3 < 0 ? h.Substring(xi + 4) : h.Substring(xi + 4, e3 - xi - 4);
                string[] xp = xs.Split(',');
                double qx, qz;
                if (xp.Length == 2 && double.TryParse(xp[0], out qx) && double.TryParse(xp[1], out qz))
                    TrkAt = new double[] { qx, qz };
            }
            Task0 = M.ClampI(MatchInt(h, "task", 0), 0, 7);
            Sub = M.ClampI(MatchInt(h, "step", 1), 1, 60);
            ShotEvery = MatchInt(h, "shot", 0);
            topView = h.Contains("top");
            if (h.Contains("front")) camFront = 1;
            int seedArg = MatchInt(h, "seed", int.MinValue);
            if (seedArg != int.MinValue) Seed = seedArg;
            else
            {
                DateTime d = DateTime.Now;
                Seed = d.Year * 372 + (d.Month + 1) * 31 + d.Day;
            }
            // seed из «start» реле важнет и ежедневный: мир перестроен под
            // остров комнаты (перезагрузка сцены — единственный чистый путь)
            if (NetSeedOverride != 0) Seed = NetSeedOverride;
            // net=CODE — войти в зал сразу при старте; name=/host= — параметры
            string netArg = MatchStr(h, "net");
            if (netArg != null) { netRoomInput = netArg; netAutoConnect = true; }
            string nameArg = MatchStr(h, "name");
            if (nameArg != null) netNameInput = nameArg;
            string hostArg = MatchStr(h, "host");
            if (hostArg != null) VmxNet.Host = hostArg;
            M.Seed = Seed;
            Sim.NoDamage = NoDamage;
            Sim.Auto = Auto;
            Sim.BotLog = BotLog;
            Sim.OnLog = s => Debug.Log(s);
            Sim.OnToast = s => { toastMsg = s; toastT = 2.6; };
            // финиш в сети: st=2 сразу — netTick в состоянии done уже не
            // работает (как в JS-порте)
            Sim.OnDone = () => VmxNet.SendFinish();
            Debug.Log("SEED " + Seed + " auto=" + Auto + " botlog=" + BotLog + " task0=" + Task0 +
                      (TP != null ? " tp=" + TP[0] + "," + TP[1] : "") + " tmax=" + TMax + " step=" + Sub);
        }

        // ============ жизненный цикл ============
        void Awake()
        {
            // сколько движок пилил сам себе до нашего кода (инициализация,
            // загрузка ассембли-билдов) — без этой строкиBOOT-T мерял бы
            // только свой код и недосчитал бы начало
            Debug.Log("BOOT-T unity->awake " + (int)(Time.realtimeSinceStartupAsDouble * 1000));
            Application.runInBackground = true;
            instance = this;
            // после перезагрузки сцены (seed из «start») ссылки на призраков
            // мёртвые — чистим; сокет в зал переживает перезагрузку
            VmxNet.ClearWorldState();
            ParseArgs();
            BootT("args");
            if (netAutoConnect) VmxNet.Connect(netRoomInput, netNameInput);
        }

        void Start()
        {
            try { BootWorld(); }
            catch (Exception e)
            {
                Debug.LogError("BOOT FAIL " + e.Message + "\n" + e.StackTrace);
                bootError = e.Message;
#if !UNITY_WEBGL
                Application.Quit(1);
#endif
            }
            // перезагрузка с подменённым seed из «start»: мир уже построен
            // под остров комнаты — сразу старт гонки для всех
            if (NetAutoStart)
            {
                NetAutoStart = false;
                if (Sim.state == "menu") StartGame();
            }
        }

        void BootWorld()
        {
            // пресет качества: webgl или hash lite=1 → лёгкий
            VmxQuality.Init(Application.platform == RuntimePlatform.WebGLPlayer || LiteHash);
            // камера, свет, туман — как initThree
            Camera c = Camera.main;
            if (c == null) { GameObject cg = new GameObject("MainCamera"); c = cg.AddComponent<Camera>(); cg.tag = "MainCamera"; }
            cam = c;
            // небо — вертикальный градиент (шейдер Vmx/Sky лежит в Resources и
            // попадает в билд сам, как FaceUnlit); плоский SolidColor заставлял
            // горы растворяться в однотонную пасту. Туман — в цвет горизонта
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0xa8 / 255f, 0xb9 / 255f, 0xd0 / 255f);
            Shader skySh = Shader.Find("Vmx/Sky");
            Material skyMat = null;
            if (skySh != null)
            {
                skyMat = new Material(skySh);
                // цвета уже проградированы (knee + saturation 1.12 + тёплый
                // сдвиг из vmxGrade в Vmx/VertexLit): небо и затуманенные
                // дальние склоны сходятся в один горизонт
                skyMat.SetColor("_Horizon", new Color(0.605f, 0.675f, 0.762f));
                skyMat.SetColor("_Zenith", new Color(0.201f, 0.401f, 0.677f));
                RenderSettings.skybox = skyMat;
                cam.clearFlags = CameraClearFlags.Skybox;
            }
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 1400f;
            cam.fieldOfView = 62f;
            cam.transform.position = new Vector3((float)World.SPAWN.x, 20, (float)World.SPAWN.z + 20);
            RenderSettings.fog = true;
            RenderSettings.fogColor = new Color(0.605f, 0.675f, 0.762f);
            // туман от js-порта (180–430): с горами build 117+ (пики 300/250/160
            // + пальцы) весь хребет оказывался за 430 м и превращался в серую
            // стену — «резкость пропала». Отодвинут до видимости хребта
            RenderSettings.fogStartDistance = 600f;
            RenderSettings.fogEndDistance = 1600f;
            // Реалистичный свет (просьба после Dirt Town): три-light ambient —
            // небо сверху, земля снизу тёплой dirt-отбивкой, вместо плоского
            // зелёного fill; солнце теплее и ярче, тени читаются объёмнее
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.42f, 0.52f, 0.68f);
            RenderSettings.ambientEquatorColor = new Color(0.52f, 0.55f, 0.52f);
            RenderSettings.ambientGroundColor = new Color(0.30f, 0.27f, 0.21f);
            GameObject dl = new GameObject("sun");
            Light L = dl.AddComponent<Light>();
            L.type = LightType.Directional;
            L.color = new Color(1f, 0.90f, 0.78f);
            L.intensity = 1.25f;
            dl.transform.rotation = Quaternion.LookRotation(new Vector3(-300, -500, -200).normalized);
            // тени солнца: террейн и деревья получают/отбрасывают — URP-каскады
            L.shadows = LightShadows.Soft;
            var urp = UnityEngine.Rendering.GraphicsSettings.defaultRenderPipeline
                as UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset;
            if (urp != null)
            {
                urp.shadowCascadeCount = VmxQuality.Cascades;
                urp.shadowDistance = VmxQuality.ShadowDist;
                // depth-текстура для береговой пены воды (desktop); SSAO —
                // встроенная renderer feature URP с дефолтными настройками
                if (VmxQuality.DepthTex) urp.supportsCameraDepthTexture = true;
                var rd = urp.rendererDataList != null && urp.rendererDataList.Length > 0
                    ? urp.rendererDataList[0] : null;
                if (rd != null && VmxQuality.Ssao &&
                    !rd.TryGetRendererFeature<UnityEngine.Rendering.Universal.ScreenSpaceAmbientOcclusion>(out _))
                    rd.rendererFeatures.Add(new UnityEngine.Rendering.Universal.ScreenSpaceAmbientOcclusion());
                if (VmxQuality.Post) AddPostVolume(c);
            }
            if (skyMat != null)
                skyMat.SetVector("_SunDir", (-dl.transform.forward).normalized);

            chunkMat = Structures.VmxMaterial();
            chunkMat.color = Color.white;
            // детальные текстуры классов (Resources/vmtex, tools/gen_tex.py):
            // трипланар-детайль и бамп от градиента в Vmx/VertexLit
            chunkMat.SetTexture("_DirtTex", Resources.Load<Texture2D>("vmtex/dirt"));
            chunkMat.SetTexture("_GrassTex", Resources.Load<Texture2D>("vmtex/grass"));
            chunkMat.SetTexture("_RockTex", Resources.Load<Texture2D>("vmtex/rock"));
            chunkMat.SetTexture("_SandTex", Resources.Load<Texture2D>("vmtex/sand"));
            chunkMat.SetTexture("_SnowTex", Resources.Load<Texture2D>("vmtex/snow"));
            // detail-bump только в десктопном пресете: keyword включает
            // высокочастотное пертурирование нормали в Vmx/VertexLit
            if (VmxQuality.DetailBump) chunkMat.EnableKeyword("VmxDetailBump");
            else chunkMat.DisableKeyword("VmxDetailBump");
            // ветер для кустов/травы: тот же материал с keyword VmxWind и
            // амплитудой покачивания (VmxTerrain.AddMesh берёт его для
            // тайлов shrubs/tufts; lite — null, всё рисуется chunkMat)
            if (VmxQuality.Wind)
            {
                VmxTerrain.WindMat = new Material(chunkMat);
                VmxTerrain.WindMat.EnableKeyword("VmxWind");
                VmxTerrain.WindMat.SetFloat("_WindAmp", 0.06f);
            }
            chunksRoot = new GameObject("chunks");
            chunksRoot.transform.position = Vector3.zero;
            Sim.props = propHash;

            // мир: колеи, задачи, сетка высот — до построек (им нужны trackGrid и HG)
            Sim.InitTasks();
            List<PtH> targets = new List<PtH>();
            for (int i = 0; i < Sim.TASKS.Count; i++) targets.Add(Sim.TASKS[i].tgt());
            World.BuildGrid(targets);
            BootT("grid");
            int propN = 0;
            if (Flat)
            {
                GameObject fg = GameObject.CreatePrimitive(PrimitiveType.Plane);
                fg.name = "flat ground";
                fg.transform.SetParent(chunksRoot.transform, false);
                fg.transform.position = new Vector3(0, 0, (float)World.SPAWN.z);
                fg.transform.localScale = new Vector3(40, 1, 40);
                fg.AddComponent<MeshCollider>();
            }
            else
            {
                VmxTerrain.Build(chunksRoot.transform, chunkMat, propHash, out propN);
                // коллизия для нативной физики колёс: упрощённый меш с той же сетки
                VmxTerrain.BuildGroundCollider(chunksRoot.transform);
                // зонд: видит ли физика collider земли снизу-сверху
                RaycastHit ph;
                bool phit = Physics.Raycast(new Vector3((float)World.SPAWN.x, 60f, (float)World.SPAWN.z), Vector3.down, out ph, 120f);
                Debug.Log("PROBE ray hit=" + phit + (phit ? (" name=" + ph.collider.name + " d=" + ph.distance.ToString("F1") + " n=" + ph.normal) : ""));
                Collider[] cols = Physics.OverlapSphere(new Vector3((float)World.SPAWN.x, 6f, (float)World.SPAWN.z), 4f);
                string cn = "";
                for (int ci = 0; ci < cols.Length; ci++) cn += cols[ci].name + " ";
                Debug.Log("PROBE overlap n=" + cols.Length + " [" + cn + "]");
            }
            Debug.Log("TERRAIN built props=" + propN);
            BootT("terrain");

            Debug.Log("VMX MAT shader=" + chunkMat.shader.name + " color=" + chunkMat.color);
            Structures.Build(chunksRoot.transform, chunkMat, propHash);
            GameObject water = Structures.BuildWater();
            water.transform.SetParent(chunksRoot.transform, false);
            // planar reflection воды (десктоп): после постройки воды —
            // зеркальной камере нужен её материал
            if (VmxQuality.WaterFx) BuildReflectionCam(c);
            BootT("structures");

            BuildBikeScene();
            BootT("bikeScene");

            BuildCaches();
            if (WorldDump) DumpWorld();
            PrerenderMinimap();
            BootT("minimap");

            Sim.bike.x = World.SPAWN.x; Sim.bike.z = World.SPAWN.z;
            // нативный мопед: Rigidbody + собственный подвес на raycast-ах
            VmxVehicle.BuildRig(chunksRoot.transform);
            VmxVehicle.Inst.Place(World.SPAWN.x, World.SPAWN.z, Math.PI);
            // wview: байк на берегу озера (LAKEPT — точка с h выше SEA),
            // курс на центр озера — в кадре вода и дальний берег
            if (WView)
            {
                double wdx = World.LAKEC.x - World.LAKEPT.x, wdz = World.LAKEC.z - World.LAKEPT.z;
                VmxVehicle.Inst.Place(World.LAKEPT.x, World.LAKEPT.z,
                    Math.Atan2(wdx, wdz));
            }
            BootT("rig");
            lastReal = Time.realtimeSinceStartupAsDouble;
            readyReal = lastReal;
            ready = true;
            Debug.Log("READY terrain=1 peak=" + World.PEAK.h.ToString("F1") +
                      " pass=" + World.PASS.h.ToString("F1") + " lake=" + World.LAKEPT.h.ToString("F1"));
            if (TP != null || Auto || NoCard || Task0 > 0 || WorldDump || WView) StartGame();
        }

        void Update()
        {
            if (!ready) return;
            // физика колёс стабильна на 100 Гц: на 50 Гц контакт с сеткой земли
            // давал ударные импульсы и кувырок при первом касании
            if (Time.fixedDeltaTime > 0.011f) Time.fixedDeltaTime = 0.01f;
            double now = Time.realtimeSinceStartupAsDouble;
            double dt = Math.Min(0.05, now - lastReal);
            lastReal = now;
            if (!f1Logged) { f1Logged = true; Debug.Log("BOOT-T ready->frame1 " + (int)((now - readyReal) * 1000)); }
            // сеть: входящие (lobby/start/st/left/over), сглаживание
            // призраков, 10 Гц st в гонке — работает и в меню (зал, старт)
            VmxNet.Pump((float)Math.Min(0.25, dt));
            ReadInput();
            // в #auto бот держит курс и руль спорит с игроком (клавиши лишь
            // OR-добавляются к bk.steer) — поэтому любое нажатие игрока
            // передаёт руль ему целиком
            if (Auto && (Sim.pk.gas || Sim.pk.brake || Sim.pk.steerL || Sim.pk.steerR || Sim.pk.jump))
            {
                Auto = false; Sim.Auto = false;
                // остатки руля/тяги бота иначе навсегда добавляются к CurSteer()
                Sim.bk.steer = 0; Sim.bk.gas = false; Sim.bk.brake = false; Sim.bk.lean = 0;
                Debug.Log("MANUAL: player keys override bot");
            }
            if (Sim.state == "play" && !paused)
            {
                double ts = 1;
                if (Sim.slowT > 0) { Sim.slowT -= dt; ts = 0.45; }
                // Физика мопеда живёт на нативном фикс-шаге Unity
                // (VmxVehicle.FixedUpdate, timeScale управляет паузой); здесь
                // игрок продвигается один раз на кадр: часы забега, бот и
                // игровой слой. Стёртый аккумулятор 1/60 с был из js-порта.
                double dts = dt * ts;
                Sim.bike.runT += dts; Sim.bike.taskT += dts;
                if (Auto) Bot.Step(dts);
                Sim.SimStep(dts);
                UpdateBikeMesh();
                UpdateCamera(dt);
                // раз в секунду состояние байка — числа вместо пикселей при
                // отладке управления (hold=… в hash); только с флагом botlog,
                // иначе строка собирается и пишется в лог в обычной игре
                if (BotLog && Time.frameCount % 60 == 0)
                {
                    Bike bb = Sim.bike;
                    Debug.Log("DBG t=" + bb.runT.ToString("F1") +
                              " x=" + bb.x.ToString("F1") + " z=" + bb.z.ToString("F1") +
                              " yOff=" + bb.yOff.ToString("F2") + " sp=" + bb.speed.ToString("F1") +
                              " yaw=" + bb.yaw.ToString("F2") + " onFoot=" + bb.onFoot +
                              " crashT=" + bb.crashT.ToString("F1") + " air=" + bb.air +
                              " gh=" + World.HAt(bb.x, bb.z).ToString("F2") +
                              " stR=" + Sim.pk.steerR + " stL=" + Sim.pk.steerL + " gas=" + Sim.pk.gas +
                              " hold=" + Hold + " curSt=" + Sim.CurSteer().ToString("F2") +
                              " rbY=" + (VmxVehicle.Inst != null ? VmxVehicle.Inst.rb.position.y.ToString("F2") : "?") +
                              " gf=" + (VmxVehicle.Inst != null && VmxVehicle.Inst.gF ? 1 : 0) +
                              " gr=" + (VmxVehicle.Inst != null && VmxVehicle.Inst.gR ? 1 : 0) +
                              " vY=" + (VmxVehicle.Inst != null ? VmxVehicle.Inst.rb.velocity.y.ToString("F2") : "?") +
                              " slF=" + bb.slopeFwd.ToString("F2") + " whl=" + bb.wheelie.ToString("F2") +
                              " lv=" + bb.leanVis.ToString("F2") +
                              " cam=" + camX.ToString("F1") + "," + camY.ToString("F1") + "," + camZ.ToString("F1") +
                              " bm=" + bikeGrp.position.x.ToString("F1") + "," + bikeGrp.position.y.ToString("F1") + "," + bikeGrp.position.z.ToString("F1") +
                              " scr=" + ScreenOf(bikeGrp.position) + " occ=" + Occl());
                }
                hudT += dt;
                if (hudT > 0.12) { hudT = 0; DrawMinimapMarkers(); }
                if (TMax > 0 && Sim.bike.runT > TMax)
                {
                    Debug.Log("TIMEUP t=" + Sim.bike.runT.ToString("F0") + " task=" + Sim.taskIdx + " score=" + Sim.bike.score + " dmg=" + Sim.bike.damage.ToString("F2"));
                    TMax = 0;
                    TogglePause();
                }
                if (Perf)
                {
                    perfT += dt;
                    if (perfT > 2)
                    {
                        perfT = 0;
                        Debug.Log("PERF frameMs=" + (Time.deltaTime * 1000).ToString("F1"));
                    }
                }
            }
            else if (Sim.state != "play")
            {
                // меню/пауза/финиш: вода покачивается, как в JS
                GameObject w = GameObject.Find("water");
                if (w != null)
                {
                    Vector3 p = w.transform.position;
                    w.transform.position = new Vector3(p.x, (float)(World.SEA + Math.Sin(now * 0.5) * 0.03), p.z);
                }
            }
            // скриншоты из собственного фреймбуфера Unity (визуальная проверка):
            // shot=N в hash — каждый N-й кадр, максимум 4 файла
            if (ShotEvery > 0 && capN < 4 && shotF++ % ShotEvery == 0)
            {
                UnityEngine.ScreenCapture.CaptureScreenshot("/tmp/vmx-cap" + capN + ".png");
                capN++;
            }
            if (BotLog)
            {
                frameN++;
                if (frameN % 10 == 0)
                    Debug.Log("F" + frameN + " st=" + Sim.state + " x=" + Sim.bike.x.ToString("F0") + " z=" + Sim.bike.z.ToString("F0") +
                              " sp=" + Sim.bike.speed.ToString("F1") + " task=" + Sim.taskIdx + " rt=" + Sim.bike.runT.ToString("F0") +
                              " air=" + (Sim.bike.air ? 1 : 0) + " yo=" + Sim.bike.yOff.ToString("F1") + " yw=" + Sim.bike.yaw.ToString("F2"));
            }
            if (toastT > 0) toastT -= dt;
            // смоук-выход: финиш или жёсткий лимит времени
            if (Auto && quitT < 0 && (Sim.state == "done" || Sim.bike.runT > 1500))
                quitT = Sim.state == "done" ? 2.0 : 0.1;
            if (quitT >= 0)
            {
                quitT -= dt;
                if (quitT <= 0)
                {
                    Debug.Log("SMOKE EXIT state=" + Sim.state + " task=" + Sim.taskIdx + " score=" + Sim.bike.score + " rt=" + Sim.bike.runT.ToString("F0"));
                    Application.Quit(0);
                }
            }
        }

        // ============ ввод ============
        void ReadInput()
        {
            PlayerKeys pk = Sim.pk;
            // клавиши сбрасываются каждый кадр: раньше флаги только ставились
            // в true — одно нажатие W держало газ навсегда, одно нажатие D
            // держало полный руль навсегда, и мопед ехал на «залипших»
            // клавишах: отпустил руль — а он всё ещё крутит
            pk.gas = pk.brake = pk.steerL = pk.steerR = pk.leanL = pk.leanR = pk.weightF = pk.weightB = false;
            // пока в фокусе текстовое поле (зал/имя в меню) — игровые клавиши
            // не обрабатываем: печатать «M» в имя и глушить звук нельзя
            if (GUIUtility.keyboardControl != 0) return;
            if (Hold.IndexOf("gas") >= 0) pk.gas = true;
            if (Hold.IndexOf("brake") >= 0) pk.brake = true;
            if (Hold.IndexOf("steerL") >= 0) pk.steerL = true;
            if (Hold.IndexOf("steerR") >= 0) pk.steerR = true;
            // в меню: в сети пробел/Enter — послать «ГОНКУ» (старт у всех),
            // оффлайн — как раньше, локальный старт
            if (Sim.state == "menu" && (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.Return)))
            {
                if (VmxNet.Connected) VmxNet.SendGo(); else StartGame();
                return;
            }
            // газ/тормоз — W/S (стрелки ↑/↓ отданы под перенос веса вперёд/назад
            // по просьбе игрока: «спускаешься — вес назад, летишь в гору — вперёд»)
            if (Input.GetKey(KeyCode.W)) pk.gas = true;
            if (Input.GetKey(KeyCode.S)) pk.brake = true;
            if (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow)) pk.steerL = true;
            if (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow)) pk.steerR = true;
            if (Input.GetKey(KeyCode.UpArrow)) pk.weightF = true;
            if (Input.GetKey(KeyCode.DownArrow)) pk.weightB = true;
            if (Input.GetKey(KeyCode.Q)) pk.leanL = true;
            if (Input.GetKey(KeyCode.E)) pk.leanR = true;
            // прыжок убран по просьбе игрока: Space в меню — старт/«ГОНКУ»,
            // в игре теперь ничего не делает
            if (Input.GetKeyDown(KeyCode.F))
            {
                if (Sim.state == "play" && Sim.bike.crashT <= 0)
                {
                    Sim.bike.onFoot = !Sim.bike.onFoot;
                    Sim.bike.speed = 0; Sim.bike.vy = 0; Sim.bike.air = false;
                    // обратно в седло:rb ставим на место, где он стоял пешком
                    if (!Sim.bike.onFoot && VmxVehicle.Inst != null) VmxVehicle.Inst.Place(Sim.bike.x, Sim.bike.z, Sim.bike.yaw);
                    Sim.Log(Sim.bike.onFoot ? "FOOT ON" : "FOOT OFF");
                }
            }
            if (Input.GetKeyDown(KeyCode.P) || Input.GetKeyDown(KeyCode.Escape)) TogglePause();
            // звук: M или кнопка внизу слева (WebGL — мышкой)
            if (Input.GetKeyDown(KeyCode.M)) VmxAudio.Muted = !VmxAudio.Muted;
        }

        void TogglePause()
        {
            // в JS togglePause сам ставит state="pause"/"play"; в порте
            // state оставался "play", а ветку "pause" никто не заполнял —
            // повторное P/Escape снова включало паузу и не снимало её
            if (Sim.state != "play") return;
            paused = !paused;
            // пауза нативная: timeScale 0 останавливает Rigidbody и FixedUpdate
            Time.timeScale = paused ? 0f : 1f;
        }

        // ============ состояния ============
        public void StartGame()
        {
            Bike b = Sim.bike;
            b.x = World.SPAWN.x; b.z = World.SPAWN.z; b.yaw = Math.PI;
            Sim.taskIdx = 0;
            if (TP != null)
            {
                b.x = M.Clamp(TP[0], -1000, 1000); b.z = M.Clamp(TP[1], -1000, 1000);
                b.yaw = Math.Atan2(-b.x, -b.z);
            }
            // разворот вдоль касательной трассы: коридор от спавна круто
            // уходит вправо, и взгляд прямо в ствол волосного поворота =
            // стена с уклоном 2.5 впереди — с места W тыкался в неё
            TrackFrame tfS = World.TrackFrame2(b.x, b.z);
            if (tfS.ti >= 0 && tfS.d < 12)
            {
                TrackPt r0 = World.TrackPointAt(tfS.ti, Math.Max(0, tfS.t));
                TrackPt r1 = World.TrackPointAt(tfS.ti, tfS.t + 6);
                b.yaw = Math.Atan2(r1.x - r0.x, r1.z - r0.z);
            }
            if (Task0 > 0 && Task0 < Sim.TASKS.Count)
            {
                Sim.taskIdx = Task0;
                PtH tgt = Sim.TASKS[Sim.taskIdx].tgt();
                double spx, spz;
                if (Sim.TASKS[Sim.taskIdx].sp != null) { PtH sp = Sim.TASKS[Sim.taskIdx].sp(); spx = sp.x; spz = sp.z; }
                else
                {
                    double dx = tgt.x, dz = tgt.z, L = Math.Sqrt(dx * dx + dz * dz); if (L == 0) L = 1;
                    spx = tgt.x - dx / L * 26; spz = tgt.z - dz / L * 26;
                }
                b.x = spx; b.z = spz;
                b.yaw = Math.Atan2(tgt.x - b.x, tgt.z - b.z);
            }
            // wview: старт у озера, а не на спавне — иначе dev-вид проверяет
            // не ту воду (Place в BootWorld выше перетирается здесь же)
            if (WView)
            {
                b.x = World.LAKEPT.x; b.z = World.LAKEPT.z;
                b.yaw = Math.Atan2(World.LAKEC.x - b.x, World.LAKEC.z - b.z);
            }
            b.speed = 0; b.yOff = 0; b.vy = 0; b.air = false;
            b.prevGh = World.HAt(b.x, b.z); b.groundY = b.prevGh;
            b.damage = 0; b.crashT = 0; b.flagIdx = 0; b.whoopsIn = false;
            b.repairT = 0; b.stuckT = 0; b.lastAir = -99;
            b.onFoot = false; b.phint = -1;
            b.flipRot = 0; b.whipRot = 0; b.combo = 0; b.comboT = 0;
            b.sf = 0; b.sfv = 0; b.sr = 0; b.srv = 0; b.prevSl = b.slopeFwd; b.wheelie = 0; b.steerSm = 0;
            b.whAng = 0; b.whVel = 0; b.wShift = 0;
            b.drift = 0; b.suspV = 0; b.prevSpd = 0; b.aLong = 0; b.loadF = 0.45; b.loadR = 0.55;
            Sim.botHitP = null; Sim.botHitT = 0; Sim.botHitSide = 0; Sim.botSwT = 0; Sim.botRevT = 0;
            Sim.botSlowT = 0; Sim.botPortT = 0; Sim.botPortDir = 1; Sim.botKerT = 0; Sim.botEsc = 0;
            Sim.botBest = 1e9; Sim.botBestT = 0; Sim.botAvoidT = 0;
            b.ckX = b.x; b.ckZ = b.z; b.stuckX = b.x; b.stuckZ = b.z;
            b.runT = 0; b.taskT = 0;
            camX = b.x - Math.Sin(b.yaw) * 7.5; camY = World.HAt(b.x, b.z) + 3.4; camZ = b.z - Math.Cos(b.yaw) * 7.5;
            Sim.state = "play"; paused = false;
            Time.timeScale = 1f;
            Sim.pk.jump = false;
            if (VmxVehicle.Inst != null) VmxVehicle.Inst.Place(b.x, b.z, b.yaw);
            Sim.Log("STARTGAME state=play tp=" + b.x.ToString("F0") + "," + b.z.ToString("F0") + " task=" + Sim.taskIdx);
            BootT("startGame");
        }

        // Постпроцесс: URP Volume прямо из кода (пакеты не нужны): ACES
        // тонмаппинг, лёгкий контраст/насыщенность, слабый bloom, мягкая
        // виньетка. Только desktop-пресет (VmxQuality.Post)
        void AddPostVolume(Camera c)
        {
            c.allowHDR = true;
            GameObject vg = new GameObject("post");
            // Volume/VolumeProfile живут в неймспейсе UnityEngine.Rendering
            // (пакет render-pipelines.core); в URP 17 их в Universal нет
            UnityEngine.Rendering.Volume vol =
                vg.AddComponent<UnityEngine.Rendering.Volume>();
            vol.isGlobal = true;
            UnityEngine.Rendering.VolumeProfile prof =
                ScriptableObject.CreateInstance<UnityEngine.Rendering.VolumeProfile>();
            var ca = prof.Add<UnityEngine.Rendering.Universal.ColorAdjustments>(true);
            ca.contrast.value = 10f;
            ca.saturation.value = 12f;
            var tm = prof.Add<UnityEngine.Rendering.Universal.Tonemapping>(true);
            tm.mode.value = UnityEngine.Rendering.Universal.TonemappingMode.ACES;
            var bl = prof.Add<UnityEngine.Rendering.Universal.Bloom>(true);
            bl.intensity.value = 0.35f;
            bl.threshold.value = 1.05f;
            var vi = prof.Add<UnityEngine.Rendering.Universal.Vignette>(true);
            vi.intensity.value = 0.22f;
            vi.smoothness.value = 0.55f;
            vol.sharedProfile = prof;
            Debug.Log("VMX POST volume added");
        }

        // планар-отражение воды (десктопный пресет): зеркальная камера
        // симметрично основной относительно плоскости воды (y=SEA), рендер
        // в half-res RT; шейдер воды сэмплирует его по экранным координатам
        // (keyword VmxRefl). Вода на слое 30 — отражается не сама в себя.
        Camera reflCam;
        RenderTexture reflRT;
        void BuildReflectionCam(Camera src)
        {
            int w = Mathf.Max(64, Screen.width / 2), h = Mathf.Max(64, Screen.height / 2);
            reflRT = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
            reflRT.hideFlags = HideFlags.DontSave;
            GameObject go = new GameObject("reflCam");
            reflCam = go.AddComponent<Camera>();
            reflCam.clearFlags = CameraClearFlags.Skybox;
            reflCam.targetTexture = reflRT;
            reflCam.cullingMask = ~(1 << 30);
            reflCam.depth = src.depth - 1;      // рендер до основной камеры
            reflCam.allowHDR = src.allowHDR;
            reflCam.allowMSAA = false;
            reflCam.useOcclusionCulling = false;
            if (Structures.WaterMat != null)
            {
                Structures.WaterMat.SetTexture("_ReflTex", reflRT);
                Structures.WaterMat.EnableKeyword("VmxRefl");
            }
            Debug.Log("VMX REFLECTION cam rt=" + w + "x" + h);
        }

        // зеркальная поза на каждом кадре: позиция симметрично y=SEA,
        // тангаж и крен с обратным знаком (отражение относительно горизонтальной плоскости)
        void UpdateReflectionCam(Camera src)
        {
            if (reflCam == null) return;
            Vector3 cp = src.transform.position;
            reflCam.transform.position =
                new Vector3(cp.x, 2f * (float)World.SEA - cp.y, cp.z);
            Vector3 e = src.transform.rotation.eulerAngles;
            reflCam.transform.rotation = Quaternion.Euler(-e.x, e.y, -e.z);
            reflCam.fieldOfView = src.fieldOfView;
            reflCam.nearClipPlane = src.nearClipPlane;
            reflCam.farClipPlane = src.farClipPlane;
        }

        // ============ камера ============
        void UpdateCamera(double dt)
        {
            Bike b = Sim.bike;
            // TEMP: вид сверху для проверки рельефа террейна (hash "top")
            if (topView)
            {
                cam.transform.position = new Vector3((float)b.x, 260, (float)b.z + 0.5f);
                cam.transform.LookAt(new Vector3((float)b.x, 0, (float)b.z));
                return;
            }
            double fx = Math.Sin(b.yaw), fz = Math.Cos(b.yaw);
            double gh = World.HAt(b.x, b.z) + b.yOff;
            double tx, tz, ty;
            double spd = Math.Abs(b.speed);
            bool front = camFront > 0 && !topView;
            if (Side)
            {
                tx = b.x + Math.Cos(b.yaw) * 9; tz = b.z - Math.Sin(b.yaw) * 9; ty = gh + 2.5;
            }
            else if (front)
            {
                // вид спереди: камера перед байком смотрит на него — там
                // видно 2D-лицо; зазор 6 м и высота 2.1 м над грунтом
                tx = b.x + fx * 6.0; tz = b.z + fz * 6.0; ty = gh + 2.1;
            }
            else
            {
                double dist = 7.5 + Math.Min(3, spd * 0.07);
                tx = b.x - fx * dist; tz = b.z - fz * dist; ty = gh + 3.4;
            }
            // грядя между камерой и байком прячет байк из вида (спавн-карман:
            // камера садится на гребень, байк остаётся в лощине за ним) —
            // цель камеры поднимаем над линией обзора: выборки от камеры к
            // байку, грунт выше линии требует камеру выше него
            double lookY = Side ? gh + 1 : gh + 1.3;
            for (int s = 1; s < 8; s++)
            {
                double t = s / 8.0;
                double px = tx + (b.x - tx) * t, pz = tz + (b.z - tz) * t;
                double need = (World.HAt(px, pz) + 1.0 - lookY * t) / (1 - t);
                if (need > ty) ty = need;
            }
            if (ty > gh + 9) ty = gh + 9;
            double k = Math.Min(1, dt * (5.2 - Math.Min(2, spd * 0.05)));
            camX += (tx - camX) * k; camY += (ty - camY) * k; camZ += (tz - camZ) * k;
            double camH = World.HAt(camX, camZ) + 1.6;
            if (camY < camH - 2.2) camY = camH;
            else if (camY < camH) camY += (camH - camY) * Math.Min(1, dt * 9);
            cam.transform.position = new Vector3((float)camX, (float)camY, (float)camZ);
            // плавный FOV без рывков: 62..72 вместо 62..78 — на разгоне
            // картинка не «растягивается» и не дёргается
            float fov = (float)(62 + Math.Min(10, spd * 0.3));
            if (Math.Abs(fov - cam.fieldOfView) > 0.2f) cam.fieldOfView = fov;
            Vector3 look;
            if (Side) look = new Vector3((float)b.x, (float)(gh + 1), (float)b.z);
            else if (front) look = new Vector3((float)b.x, (float)(gh + 1.2), (float)b.z);
            // цель взгляда — на самом байке (+2.5 м вперёд): старый загляд в 5 м
            // впереди задираал картинку в поворотах и казалось, что байк
            // уводит сам по себе
            else look = new Vector3((float)(b.x + fx * 2.5), (float)(gh + 1.3), (float)(b.z + fz * 2.5));
            cam.transform.LookAt(look);
            // C4: крен камеры в поворот — тот же знак, что у визуального
            // крена байка (leanVis), потолок ±2°; дрифт подмешивает сноп,
            // подвеска (suspV) — мелкую высокочастотную вибрацию
            float rollDeg = (float)M.Clamp(b.leanVis * 2.4, -2.4, 2.4);
            cam.transform.Rotate(new Vector3(0, 0, rollDeg), Space.Self);
            if (b.drift > 0.05)
                Sim.shake = Math.Min(1, Sim.shake + (float)(b.drift * dt * 0.8));
            double susShake = M.Clamp(b.suspV, 0, 8) * 0.006;
            if (susShake > 0.001)
            {
                Vector3 p = cam.transform.position;
                p.y += (float)((UnityEngine.Random.value - 0.5) * susShake);
                cam.transform.position = p;
            }
            if (Sim.shake > 0)
            {
                Vector3 p = cam.transform.position;
                p.x += (float)((UnityEngine.Random.value - 0.5) * Sim.shake * 0.5);
                p.y += (float)((UnityEngine.Random.value - 0.5) * Sim.shake * 0.3);
                p.z += (float)((UnityEngine.Random.value - 0.5) * Sim.shake * 0.5);
                cam.transform.position = p;
                Sim.shake = Math.Max(0, Sim.shake - dt * 2.2);
            }
            // зеркальная поза после финальной позы основной камеры (с креном
            // и тряской): отражение должно совпадать с тем, что на экране
            UpdateReflectionCam(cam);
        }

        // DBG: байк в экранных координатах (в каком месте кадра его искать) и
        // окклюзия: превышение грунта над линией обзора камера→байк (+0.3 —
        // байк выше линии на полметра, иначе заведомо ложное «перекрывает»)
        string ScreenOf(Vector3 p)
        {
            Vector3 s = cam.WorldToScreenPoint(p);
            return s.x.ToString("F0") + "," + s.y.ToString("F0") + "," + s.z.ToString("F1");
        }
        double Occl()
        {
            Bike b = Sim.bike;
            double gh = World.HAt(b.x, b.z) + b.yOff;
            double lookY = gh + 1.3;
            double worst = -99;
            for (int s = 1; s < 8; s++)
            {
                double t = s / 8.0;
                double px = camX + (b.x - camX) * t, pz = camZ + (b.z - camZ) * t;
                double ly = camY + (lookY - camY) * t;
                double o = World.HAt(px, pz) + 0.3 - ly;
                if (o > worst) worst = o;
            }
            return worst;
        }

        // ============ визуал байка ============
        // Колесо мопеда: шина-кольцо из 16 сегментов + грязевые шипы,
        // обод со спицами, ступица; у переднего — тормозной диск, у заднего —
        // цепная звезда. Центр в начале координат: объект вращается вокруг
        // собственной оси (X), смещение на ось ставит UpdateBikeMesh.
        void Wheel(MB m, bool front)
        {
            Color C_TIRE = MeshUtil.Col(0.09, 0.09, 0.11), C_RIM = MeshUtil.Col(0.55, 0.56, 0.60),
                  C_HUB = MeshUtil.Col(0.30, 0.31, 0.34), C_GOLD = MeshUtil.Col(0.72, 0.55, 0.26),
                  C_STEEL = MeshUtil.Col(0.60, 0.62, 0.66);
            Vector3 ux = Vector3.right;
            for (int k = 0; k < 16; k++)
            {
                double a = k * Math.PI * 2 / 16;
                Vector3 ur = new Vector3(0, (float)Math.Sin(a), (float)Math.Cos(a));   // радиально
                Vector3 ut = new Vector3(0, (float)Math.Cos(a), (float)-Math.Sin(a));  // касательно
                m.BoxA(ur * 0.27f, ux * 0.10f, ur * 0.045f, ut * 0.075f, C_TIRE);      // корд шины
                if (k % 2 == 0)                                                          // шипы через один
                    m.BoxA(ur * 0.33f, ux * 0.115f, ur * 0.022f, ut * 0.032f, C_TIRE);
                m.BoxA(ur * 0.185f, ux * 0.055f, ur * 0.035f, ut * 0.070f, C_RIM);      // обод
            }
            for (int k = 0; k < 6; k++)
            {
                double a = k * Math.PI / 3 + 0.26;
                Vector3 ur = new Vector3(0, (float)Math.Sin(a), (float)Math.Cos(a));
                Vector3 ut = new Vector3(0, (float)Math.Cos(a), (float)-Math.Sin(a));
                m.BoxA(ur * 0.10f, ux * 0.014f, ur * 0.095f, ut * 0.014f, C_RIM);       // спицы
            }
            m.BoxA(Vector3.zero, ux * 0.055f, Vector3.up * 0.05f, Vector3.forward * 0.05f, C_HUB);
            if (front)
            {
                // тормозной диск: тонкое кольцо слева (x=-0.062)
                for (int k = 0; k < 12; k++)
                {
                    double a = k * Math.PI * 2 / 12;
                    Vector3 ur = new Vector3(0, (float)Math.Sin(a), (float)Math.Cos(a));
                    Vector3 ut = new Vector3(0, (float)Math.Cos(a), (float)-Math.Sin(a));
                    m.BoxA(ur * 0.13f + ux * -0.062f, ux * 0.008f, ur * 0.055f, ut * 0.030f, C_STEEL);
                }
            }
            else
            {
                // цепная звезда: золотое кольцо слева (x=-0.115) под цепь
                for (int k = 0; k < 10; k++)
                {
                    double a = k * Math.PI * 2 / 10;
                    Vector3 ur = new Vector3(0, (float)Math.Sin(a), (float)Math.Cos(a));
                    Vector3 ut = new Vector3(0, (float)Math.Cos(a), (float)-Math.Sin(a));
                    m.BoxA(ur * 0.105f + ux * -0.115f, ux * 0.006f, ur * 0.045f, ut * 0.022f, C_GOLD);
                }
            }
        }

        void BuildBikeScene()
        {
            Color C_TIRE = MeshUtil.Col(0.09, 0.09, 0.11), C_FRAME = MeshUtil.Col(0.13, 0.15, 0.18),
                  C_PL = MeshUtil.Col(0.91, 0.45, 0.16), C_PL2 = MeshUtil.Col(0.93, 0.93, 0.95),
                  C_ENG = MeshUtil.Col(0.35, 0.36, 0.38),
                  C_GOLD = MeshUtil.Col(0.72, 0.55, 0.26), C_STEEL = MeshUtil.Col(0.60, 0.62, 0.66),
                  C_DARK = MeshUtil.Col(0.10, 0.10, 0.12), C_CHAIN = MeshUtil.Col(0.22, 0.22, 0.24);
            Vector3 V(double x, double y, double z) { return new Vector3((float)x, (float)y, (float)z); }
            bikeGrp = new GameObject("bike").transform;
            MB MWF = new MB(), MWR = new MB();
            Wheel(MWF, true);
            Wheel(MWR, false);
            MB M = new MB();
            // рама и агрегаты (силуэт прежний: колёсная база 1.56 м, колёса r=0.35)
            M.Box(0, 0.55, 0.05, 0.30, 0.26, 1.60, C_FRAME);
            // двигатель: картер + цилиндр с рёбрами охлаждения + крышка сцепления
            M.Box(0, 0.62, -0.55, 0.24, 0.22, 0.70, C_ENG);
            M.Box(0, 0.585, -0.55, 0.30, 0.025, 0.36, C_ENG);
            M.Box(0, 0.645, -0.55, 0.32, 0.025, 0.40, C_ENG);
            M.Box(0, 0.705, -0.55, 0.30, 0.025, 0.36, C_ENG);
            M.Box(0.155, 0.60, -0.50, 0.05, 0.18, 0.24, C_STEEL);
            // защита картера
            M.Box(0, 0.455, -0.35, 0.30, 0.035, 0.62, C_DARK);
            // бак с накладками на колени
            M.Box(0, 0.78, 0.42, 0.28, 0.46, 0.95, C_PL);
            M.Box(-0.147, 0.80, 0.55, 0.015, 0.22, 0.30, C_DARK);
            M.Box(0.147, 0.80, 0.55, 0.015, 0.22, 0.30, C_DARK);
            // заднее крыло/номерной блок
            M.Box(0, 0.80, -0.62, 0.30, 0.30, 0.75, C_PL2);
            M.Box(0, 1.04, -0.80, 0.26, 0.08, 0.58, C_PL);
            // сиденье + чехол
            M.Box(0, 0.98, -0.02, 0.40, 0.18, 0.95, C_PL);
            M.Box(0, 1.065, -0.05, 0.36, 0.045, 0.85, C_DARK);
            // боковая панель с графическими полосами
            M.Box(0, 0.93, 0.05, 0.46, 0.26, 0.85, MeshUtil.Col(0.85, 0.85, 0.87));
            M.Box(-0.236, 0.95, 0.05, 0.012, 0.07, 0.70, C_PL2);
            M.Box(0.236, 0.95, 0.05, 0.012, 0.07, 0.70, C_PL2);
            M.Box(-0.236, 0.87, 0.05, 0.012, 0.05, 0.70, C_PL);
            M.Box(0.236, 0.87, 0.05, 0.012, 0.05, 0.70, C_PL);
            // щитки радиаторов
            M.Box(-0.18, 0.70, 0.28, 0.06, 0.30, 0.40, C_FRAME);
            M.Box(0.18, 0.70, 0.28, 0.06, 0.30, 0.40, C_FRAME);
            M.Box(-0.214, 0.70, 0.28, 0.012, 0.20, 0.28, C_DARK);
            M.Box(0.214, 0.70, 0.28, 0.012, 0.20, 0.28, C_DARK);
            // передняя вилка: золотые перья + нижние юбки + траверсы + оси
            for (int s = -1; s <= 1; s += 2)
            {
                M.Tube(V(s * 0.075, 1.06, 0.68), V(s * 0.075, 0.36, 0.78), 0.026, C_GOLD);
                M.Tube(V(s * 0.075, 0.62, 0.735), V(s * 0.075, 0.34, 0.785), 0.036, C_FRAME);
                M.Box(s * 0.075, 0.35, 0.78, 0.05, 0.10, 0.10, C_FRAME);
            }
            M.Box(0, 1.06, 0.68, 0.26, 0.05, 0.10, C_FRAME);
            M.Box(0, 0.96, 0.70, 0.26, 0.05, 0.10, C_FRAME);
            // переднее крыло (не задевает шину: шина до y≈0.70 на z 0.78)
            M.Box(0, 0.76, 0.92, 0.18, 0.03, 0.34, C_PL);
            M.Box(0, 0.73, 1.08, 0.14, 0.025, 0.10, C_PL);
            // руль: труба, pad, grips, резидент-перья и рычаги
            M.Tube(V(-0.40, 1.42, 0.76), V(0.40, 1.42, 0.76), 0.016, C_FRAME);
            M.Box(0, 1.42, 0.76, 0.22, 0.05, 0.05, C_PL);
            M.Box(-0.43, 1.42, 0.76, 0.10, 0.05, 0.05, C_DARK);
            M.Box(0.43, 1.42, 0.76, 0.10, 0.05, 0.05, C_DARK);
            M.Box(-0.36, 1.41, 0.78, 0.05, 0.04, 0.05, C_DARK);
            M.Box(0.36, 1.41, 0.78, 0.05, 0.04, 0.05, C_DARK);
            M.Box(-0.36, 1.40, 0.83, 0.11, 0.014, 0.022, C_STEEL);
            M.Box(0.36, 1.40, 0.83, 0.11, 0.014, 0.022, C_STEEL);
            // фара: корпус + стекло (как было) + номерной щиток
            M.Box(0, 1.28, 0.86, 0.26, 0.20, 0.06, C_DARK);
            M.Box(0, 1.28, 0.90, 0.24, 0.19, 0.05, C_PL2);
            M.Box(0, 1.28, 0.925, 0.16, 0.13, 0.04, MeshUtil.Col(0.95, 0.95, 0.86));
            M.Box(0, 0.74, 0.86, 0.26, 0.07, 0.50, C_PL);
            // маятник + оси заднего колеса
            for (int s = -1; s <= 1; s += 2)
                M.Tube(V(s * 0.10, 0.46, -0.28), V(s * 0.10, 0.36, -0.78), 0.028, C_FRAME);
            M.Box(0, 0.46, -0.28, 0.24, 0.10, 0.10, C_FRAME);
            M.Box(0, 0.35, -0.78, 0.26, 0.12, 0.12, C_FRAME);
            // цепь: две ветви слева от звезды (x=-0.125)
            M.Tube(V(-0.125, 0.50, -0.30), V(-0.125, 0.36, -0.78), 0.010, C_CHAIN);
            M.Tube(V(-0.125, 0.47, -0.78), V(-0.125, 0.535, -0.30), 0.010, C_CHAIN);
            M.Box(0, 0.52, -0.95, 0.16, 0.14, 0.55, C_FRAME);
            // задний амортизатор: штон + пружина (кольца)
            M.Tube(V(0, 1.00, -0.32), V(0, 0.56, -0.58), 0.018, C_STEEL);
            for (int k = 0; k < 4; k++)
            {
                Vector3 sp = Vector3.Lerp(V(0, 1.00, -0.32), V(0, 0.56, -0.58), (float)(0.22 + k * 0.17));
                M.Box(sp.x, sp.y, sp.z, 0.075, 0.028, 0.075, k % 2 == 0 ? C_PL : C_STEEL);
            }
            // выхлоп: тракт от головки цилиндра, раструб, глушитель вверх
            M.Tube(V(0.10, 0.66, -0.35), V(0.19, 0.58, -0.52), 0.028, C_STEEL);
            M.Box(0.20, 0.56, -0.66, 0.13, 0.13, 0.26, C_ENG);
            M.Tube(V(0.20, 0.58, -0.78), V(0.24, 0.74, -1.10), 0.052, C_STEEL);
            M.Box(0.245, 0.755, -1.12, 0.075, 0.075, 0.05, C_DARK);
            // подножки с кронштейнами + тормозная педаль
            M.Box(-0.26, 0.64, -0.08, 0.10, 0.05, 0.16, MeshUtil.Col(0.30, 0.30, 0.32));
            M.Box(0.26, 0.64, -0.08, 0.10, 0.05, 0.16, MeshUtil.Col(0.30, 0.30, 0.32));
            M.Tube(V(-0.15, 0.58, -0.08), V(-0.25, 0.62, -0.08), 0.012, C_FRAME);
            M.Tube(V(0.15, 0.58, -0.08), V(0.25, 0.62, -0.08), 0.012, C_FRAME);
            M.Box(0.14, 0.50, 0.06, 0.03, 0.02, 0.16, C_STEEL);
            // суппорт переднего тормоза
            M.Box(-0.10, 0.44, 0.74, 0.05, 0.08, 0.07, C_DARK);
            // задний фонарь
            M.Box(0, 1.00, -1.10, 0.14, 0.07, 0.04, MeshUtil.Col(0.80, 0.16, 0.12));
            bikeFrame = AddMeshPart("bikeFrame", M, bikeGrp);
            frontWheel = AddMeshPart("frontWheel", MWF, bikeGrp);
            rearWheel = AddMeshPart("rearWheel", MWR, bikeGrp);

            // Райдёр привязан к РАМКЕ, а не к bikeGrp: подвеска и тангаж рамы
            // (сжатие, стенд, damage-pitch) приходят на руки и ноги целиком —
            // раньше рама садилась на comp*0.9, а райдёр только на 0.6, и на
            // приземлении кисти уезжали с grips (рассинхрон с мопедом)
            riderGrp = new GameObject("rider").transform;
            riderGrp.SetParent(bikeFrame, false);
            riderGrp.localPosition = new Vector3(0, 1.0f, 0);
            MB M2 = new MB();   // конечности: фиксированы (кисти на grips, стопы на подножках)
            MB M3 = new MB();   // корпус: двигается вокруг таза как у эндуриста
            Color C_GEAR = MeshUtil.Col(0.16, 0.29, 0.48), C_HELM = MeshUtil.Col(0.91, 0.45, 0.16),
                  C_SKIN = MeshUtil.Col(0.85, 0.63, 0.40), C_BOOT = MeshUtil.Col(0.12, 0.12, 0.14);
            // человечнее и детальнее: торс из двух блоков (грудь шире пояса),
            // защита груди, шея с воротником, наплечники, локти и колени в
            // щитках, рукава джерси отдельно от штанов — вдали читается как
            // гонщик в экипировке, а не деревянный манекен. 2D-голова с фото
            // (биллборд ниже) не тронута
            Color C_PANT = MeshUtil.Col(0.13, 0.16, 0.22), C_PAD = MeshUtil.Col(0.20, 0.22, 0.26),
                  C_ACC = MeshUtil.Col(0.91, 0.45, 0.16), C_GLOV = MeshUtil.Col(0.15, 0.13, 0.12);
            // корпус (pivot таза — y1.05): грудь, пояс, защита, шея, наплечники
            M3.Box(0, 1.36, 0.10, 0.40, 0.34, 0.26, C_GEAR);      // грудь
            M3.Box(0, 1.10, 0.04, 0.30, 0.26, 0.22, C_GEAR);      // пояс уже груди
            M3.Box(0, 1.32, 0.26, 0.28, 0.24, 0.06, C_PAD);       // защита груди
            M3.Box(0, 1.20, 0.25, 0.24, 0.06, 0.05, C_ACC);       // окантовка защиты
            M3.Box(0, 1.54, 0.06, 0.13, 0.10, 0.13, C_SKIN);      // шея
            M3.Box(0, 1.58, 0.06, 0.16, 0.06, 0.16, C_PAD);       // воротник
            M3.Box(-0.24, 1.46, 0.10, 0.12, 0.14, 0.16, C_GEAR);  // наплечники
            M3.Box(0.24, 1.46, 0.10, 0.12, 0.14, 0.16, C_GEAR);
            // руки: плечи, локти, предплечья, кисти — намертво на мопеде
            M2.Box(-0.28, 1.30, 0.30, 0.11, 0.11, 0.30, C_GEAR);  // плечи
            M2.Box(0.28, 1.30, 0.30, 0.11, 0.11, 0.30, C_GEAR);
            M2.Box(-0.30, 1.26, 0.34, 0.10, 0.10, 0.14, C_PAD);   // щитки локтей
            M2.Box(0.30, 1.26, 0.34, 0.10, 0.10, 0.14, C_PAD);
            M2.Box(-0.27, 1.28, 0.56, 0.10, 0.10, 0.26, C_GEAR);  // предплечья
            M2.Box(0.27, 1.28, 0.56, 0.10, 0.10, 0.26, C_GEAR);
            M2.Box(-0.26, 1.30, 0.74, 0.11, 0.11, 0.14, C_GLOV);  // кисти на grips
            M2.Box(0.26, 1.30, 0.74, 0.11, 0.11, 0.14, C_GLOV);
            // ноги: бёдра, колени, голени, боты — на подножках
            M2.Box(-0.25, 0.92, 0.10, 0.17, 0.30, 0.24, C_PANT);  // бёдра
            M2.Box(0.25, 0.92, 0.10, 0.17, 0.30, 0.24, C_PANT);
            M2.Box(-0.26, 0.80, 0.18, 0.15, 0.16, 0.10, C_ACC);   // щитки коленей
            M2.Box(0.26, 0.80, 0.18, 0.15, 0.16, 0.10, C_ACC);
            M2.Box(-0.25, 0.62, 0.00, 0.15, 0.32, 0.20, C_PANT);  // голени
            M2.Box(0.25, 0.62, 0.00, 0.15, 0.32, 0.20, C_PANT);
            M2.Box(-0.25, 0.52, -0.02, 0.16, 0.16, 0.42, C_BOOT); // боты
            M2.Box(0.25, 0.52, -0.02, 0.16, 0.16, 0.42, C_BOOT);
            M2.Box(-0.25, 0.45, -0.02, 0.18, 0.05, 0.46, MeshUtil.Col(0.32, 0.32, 0.34));
            M2.Box(0.25, 0.45, -0.02, 0.18, 0.05, 0.46, MeshUtil.Col(0.32, 0.32, 0.34));
            Transform rm = AddMeshPart("riderLimbs", M2, riderGrp);
            rm.localPosition = new Vector3(0, -1.0f, 0);
            // корпус — отдельный узел с pivot на тазу (bike y1.05): вращение
            // bodyGrp наклоняет торс вокруг таза, конечности остаются на месте
            bodyGrp = new GameObject("riderBody").transform;
            bodyGrp.SetParent(riderGrp, false);
            bodyGrp.localPosition = new Vector3(0, 0.05f, 0);
            Transform bm = AddMeshPart("riderBodyMesh", M3, bodyGrp);
            bm.localPosition = new Vector3(0, -1.05f, 0);

            // голова — 2D-вырезка лица со шлемом с фото: биллборд-квад,
            // всегда развёрнутый к камере; 3D-голова (шлем/лицо/визор)
            // удалена выше, иначе колыется сквозь картинку
            Texture2D fTex = Resources.Load<Texture2D>("bikerface");
            Shader fSh = Resources.Load<Shader>("FaceUnlit");
            if (fTex != null && fSh != null)
            {
                faceGrp = new GameObject("faceBill").transform;
                faceGrp.SetParent(bikeGrp, false);
                Mesh fq = new Mesh { name = "faceQuad" };
                fq.vertices = new Vector3[] {
                    new Vector3(-0.20f, -0.255f, 0), new Vector3(0.20f, -0.255f, 0),
                    new Vector3(0.20f, 0.255f, 0), new Vector3(-0.20f, 0.255f, 0) };
                fq.uv = new Vector2[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) };
                fq.triangles = new int[] { 0, 1, 2, 0, 2, 3 };
                fq.RecalculateNormals();
                faceGrp.gameObject.AddComponent<MeshFilter>().sharedMesh = fq;
                Material fm = new Material(fSh);
                fm.mainTexture = fTex;
                faceGrp.gameObject.AddComponent<MeshRenderer>().sharedMaterial = fm;
                faceGrp.localPosition = new Vector3(0, 1.72f, 0.10f);
            }
        }

        // разворот картинки головы к камере: вызывается каждый кадр из OnGUI,
        // поэтому работает и в меню, и в игре, и на паузе
        void BillFace()
        {
            if (faceGrp == null) return;
            // голова следует за КОРПУСОМ (bodyGrp): при переносе веса и курге
            // торс наклоняется, а конечности фиксированы — лицо должно ехать
            // с шеей, а не висеть на месте. Точка = шея в локальных коорд.
            // bodyGrp (pivot таза bike y1.05; шея bike y1.72 → local 0.67)
            Vector3 headW = bodyGrp.TransformPoint(new Vector3(0, 0.67f, 0.10f));
            faceGrp.position = headW;
            Vector3 d = cam.transform.position - headW;
            d.y = 0;
            if (d.sqrMagnitude > 1e-6f)
                faceGrp.rotation = Quaternion.LookRotation(d.normalized, Vector3.up);
        }

        Transform AddMeshPart(string name, MB mb, Transform parent)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mb.ToMesh();
            go.AddComponent<MeshRenderer>().sharedMaterial = chunkMat;
            return go.transform;
        }

        void BuildCaches()
        {
            if (cacheGo != null) Destroy(cacheGo);
            MB M = new MB();
            for (int i = 0; i < Caches.CACHES.Count; i++)
            {
                if (Caches.CacheGot[i]) continue;
                CacheDef c = Caches.CACHES[i];
                double h = World.HAt(c.x, c.z);
                M.Box(c.x, h + 0.26, c.z, 0.8, 0.5, 0.55, MeshUtil.Col(0.60, 0.42, 0.20));
                M.Box(c.x, h + 0.56, c.z, 0.86, 0.12, 0.61, MeshUtil.Col(0.42, 0.27, 0.13));
            }
            cacheGo = new GameObject("caches");
            cacheGo.transform.SetParent(chunksRoot.transform, false);
            cacheGo.AddComponent<MeshFilter>().sharedMesh = M.ToMesh();
            cacheGo.AddComponent<MeshRenderer>().sharedMaterial = chunkMat;
        }

        void UpdateBikeMesh()
        {
            VmxAudio.Install();
            Bike b = Sim.bike;
            bikeGrp.position = new Vector3((float)b.x, (float)(World.HAt(b.x, b.z) + b.yOff), (float)b.z);
            float rx = 0, ry = (float)(b.yaw * 180 / Math.PI), rz = 0;
            if (b.onFoot)
            {
                rz = 0.16f;
                rx = (float)(-Math.Atan(b.slopeFwd) * 0.85 * 180 / Math.PI);
            }
            else if (b.air)
            {
                rx = (float)((b.flipRot + M.Clamp(-b.vy * 0.02, -0.25, 0.25)) * 180 / Math.PI);
                rz = (float)((M.Clamp(b.whipRot, -0.8, 0.8) + b.leanVis * 0.2) * 180 / Math.PI);
            }
            else
            {
                // наклон в поворот крупный (leanVis до ±0.85 → до ~41° крена),
                // плюс баланс бокового склона: байк кренит в низ ската, пока не спасён
                rz = (float)((M.Clamp(b.leanVis * 0.85, -0.9, 0.9) + b.damage * 0.05
                              + M.Clamp(b.balance, -1, 1) * 0.25) * 180 / Math.PI);
                // курва: whAng — реальный тангаж рига вокруг заднего колеса,
                // визуал повторяет его (раньше здесь был трекер b.wheelie
                // 0..0.42 — на 60° тангажа рисовал лишь ~12°, курва не читалась)
                rx = (float)((-Math.Atan(b.slopeFwd) * 0.85 - b.whAng * 0.85 + M.Clamp((b.sf - b.sr) * 1.1, -0.28, 0.28)) * 180 / Math.PI);
            }
            // курва: вращать визуал вокруг заднего колеса (как физический риг),
            // иначе при тангаже заднее колесо уходит под землю вокруг центра
            Vector3 pos0 = bikeGrp.position;
            bikeGrp.rotation = Quaternion.Euler(rx, ry, rz);
            if (!b.air && b.whAng > 0.01f)
            {
                Vector3 pl = new Vector3(0f, 0f, -0.78f);   // заднее колесо, локально
                bikeGrp.position = pos0 + Quaternion.Euler(0, ry, 0) * pl - bikeGrp.rotation * pl;
            }
            double comp = (b.sf + b.sr) * 0.5;
            bikeFrame.localPosition = new Vector3(0, (float)(-comp * 0.9), 0);
            bikeFrame.localRotation = Quaternion.Euler((float)(M.Clamp((b.sf - b.sr) * 1.1, -0.26, 0.26) * 180 / Math.PI), 0, 0);
            // колёса: меши теперь с центром в начале координат — ставим их
            // на оси (±0.78 по z, y=0.35) с ходом подвески и крутим от скорости
            frontWheel.localPosition = new Vector3(0, (float)(0.35 - b.sf * 0.3), 0.78f);
            rearWheel.localPosition = new Vector3(0, (float)(0.35 - b.sr * 0.3), -0.78f);
            // пробуксовка: на пробуксовке колесо крутится быстрее земли
            wheelSpin += (b.speed + 6 * b.slip) * Time.deltaTime / 0.35;
            VmxAudio.UpdateEngine(b.speed, b.slip, Sim.CurGas(), b.x, World.HAt(b.x, b.z) + 0.8, b.z);
            Quaternion wr = Quaternion.Euler((float)(wheelSpin * 57.29578), 0, 0);
            frontWheel.localRotation = wr;
            rearWheel.localRotation = wr;
            // поза синхронно с мопедом: рама теперь родитель райдера, поэтому
            // его локальный сдвиг компенсирует ход подвески (рама садится на
            // -comp*0.9), а тангаж вычитает тангаж рамы — иначе кисти уезжают
            // с grips. Плюс живая поза: на газу корпус вперёд, на тормозе
            // назад (только на скорости), в повороте висит наружу колеса —
            // leanVis сам растёт от скорости, на месте висеть нечему
            double framePitch = M.Clamp((b.sf - b.sr) * 1.1, -0.26, 0.26);
            if (b.onFoot)
            {
                riderGrp.localRotation = Quaternion.Euler(
                    (float)((0.15 - framePitch) * 180 / Math.PI), 0, (float)(0.1 * 180 / Math.PI));
                riderGrp.localPosition = new Vector3(0.95f, (float)(0.95 + comp * 0.9), 0.15f);
                bodyGrp.localRotation = Quaternion.identity;
                bodyGrp.localPosition = new Vector3(0, 0.05f, 0);
            }
            else
            {
                double pose = M.Clamp(Math.Abs(b.speed) / 8, 0, 1);
                double pitchExtra = 0;
                if (Sim.CurBrake()) pitchExtra = 0.16 * pose;
                else if (Sim.CurGas()) pitchExtra = -0.10 * pose;
                // Райдер по-эндуриному (просьба игрока): руки на grips, ноги на
                // подножках — якорь riderGrp лишь компенсирует подвеску/урон/крен;
                // перенос веса и курга двигают ТОЛЬКО корпус (bodyGrp) вокруг
                // таза: вперёд — накрывается над рулом, назад/курга — откидывается
                riderGrp.localRotation = Quaternion.Euler(
                    (float)(((b.damage > 0.7 ? 0.25 : 0) + comp * 0.8 - framePitch) * 180 / Math.PI), 0,
                    (float)(b.leanVis * 0.14 * 180 / Math.PI));
                riderGrp.localPosition = new Vector3(
                    (float)(-b.leanVis * 0.28), (float)(1.0 + comp * 0.3), 0);
                double bodyPitch = pitchExtra * 1.3 - b.wShift * 0.35 + b.whAng * 0.45;
                bodyGrp.localRotation = Quaternion.Euler((float)(bodyPitch * 180 / Math.PI), 0, 0);
                bodyGrp.localPosition = new Vector3(0, 0.05f, (float)(b.wShift * 0.16 - b.whAng * 0.08));
            }
        }

        // ============ миникарта ============
        void PrerenderMinimap()
        {
            mmBase = new Texture2D(MM, MM, TextureFormat.RGBA32, false);
            Color32[] img = new Color32[MM * MM];
            for (int py = 0; py < MM; py++)
                for (int px = 0; px < MM; px++)
                {
                    double x = (px / (double)MM - 0.5) * World.WORLD, z = (py / (double)MM - 0.5) * World.WORLD;
                    double h = World.HAt(x, z);
                    V2 g = World.GradAt(x, z);
                    double sl = Math.Sqrt(g.x * g.x + g.z * g.z);
                    int s = World.SurfFromH(x, z, h, sl);
                    double[] c = World.COL[s];
                    double nl = Math.Sqrt(g.x * g.x + 1 + g.z * g.z);
                    double dot = M.Clamp((-g.x * 0.4 + 1 * 0.8 + (-g.z) * 0.3) / nl, 0, 1);
                    double sh = 0.62 + 0.5 * dot;
                    if (h < World.SEA) { c = new double[] { 0.16, 0.36, 0.52 }; sh = 0.7 + 0.3 * M.Sstep((h + 7) / 7.35); }
                    img[py * MM + px] = new Color32(
                        (byte)(M.Clamp(c[0] * sh, 0, 1) * 255),
                        (byte)(M.Clamp(c[1] * sh, 0, 1) * 255),
                        (byte)(M.Clamp(c[2] * sh, 0, 1) * 255), 255);
                }
            mmBase.SetPixels32(img);
            mmBase.Apply();
            mmPix = img;
            mmShow = new Texture2D(MM, MM, TextureFormat.RGBA32, false);
            mmStamp = new int[MM * MM];
            mmDirty = new List<int>(4096);
            mmDirtyVal = new List<Color32>(4096);
        }

        // маркеры рисуются прямо в mmPix, а затронутые пиксели запоминаются:
        // следующая перерисовка сначала возвращает базовые цвета. Раньше под
        // каждую перерисовку клонировался весь массив (90 КБ мусора ~8 раз/с)
        int[] mmStamp; int mmPass;
        List<int> mmDirty; List<Color32> mmDirtyVal;

        void Mark(int k)
        {
            if (mmStamp[k] == mmPass) return;
            mmStamp[k] = mmPass;
            mmDirty.Add(k); mmDirtyVal.Add(mmPix[k]);
        }

        void PlotDot(Color32[] img, int cx, int cy, int r, Color32 col)
        {
            for (int dy = -r; dy <= r; dy++)
                for (int dx = -r; dx <= r; dx++)
                {
                    if (dx * dx + dy * dy > r * r) continue;
                    int px = cx + dx, py = cy + dy;
                    if (px < 0 || py < 0 || px >= MM || py >= MM) continue;
                    int k = py * MM + px;
                    Mark(k);
                    img[k] = col;
                }
        }

        void DrawMinimapMarkers()
        {
            if (mmShow == null) return;
            Color32[] img = mmPix;
            mmPass++;
            for (int i = 0; i < mmDirty.Count; i++) img[mmDirty[i]] = mmDirtyVal[i];
            mmDirty.Clear(); mmDirtyVal.Clear();
            double sc = MM / World.WORLD;
            Func<double, double, int[]> mp = (x, z) => new int[] { (int)((x + World.HALF) * sc), (int)((z + World.HALF) * sc) };
            // колеи трека
            for (int tti = 0; tti < World.TRACKS.Count; tti++)
            {
                List<TrackPt> TPts = World.TRACKS[tti].PTS;
                for (int tpi = 0; tpi < TPts.Count; tpi += 6)
                {
                    int[] p = mp(TPts[tpi].x, TPts[tpi].z);
                    PlotDot(img, p[0], p[1], 1, new Color32(226, 214, 178, 217));
                }
            }
            for (int i = 0; i < World.FLAGS.Count; i++)
            {
                int[] p = mp(World.FLAGS[i].x, World.FLAGS[i].z);
                PlotDot(img, p[0], p[1], 1, i < Sim.bike.flagIdx ? new Color32(0x8d, 0xe8, 0x7a, 255) : new Color32(0xe8, 0xee, 0xf6, 255));
            }
            int[] p2 = mp(World.WBENCH.x, World.WBENCH.z);
            PlotDot(img, p2[0], p2[1], 2, new Color32(0x7e, 0xc8, 0xe8, 255));
            if (Sim.taskIdx < Sim.TASKS.Count)
            {
                PtH tgt = Sim.TASKS[Sim.taskIdx].tgt();
                int[] p3 = mp(tgt.x, tgt.z);
                PlotDot(img, p3[0], p3[1], 3, new Color32(0xe8, 0x72, 0x2a, 255));
            }
            // байк: белый треугольник по курсу
            Bike b = Sim.bike;
            int[] p4 = mp(b.x, b.z);
            double fx = Math.Sin(b.yaw), fz = Math.Cos(b.yaw);
            double rx2 = Math.Cos(b.yaw), rz2 = -Math.Sin(b.yaw);
            PlotDot(img, p4[0] + (int)(fx * 5 * sc * 3), p4[1] + (int)(fz * 5 * sc * 3), 1, new Color32(255, 255, 255, 255));
            PlotDot(img, p4[0] + (int)(-fx * 2 * sc * 3 + rx2 * 3 * sc * 3), p4[1] + (int)(-fz * 2 * sc * 3 + rz2 * 3 * sc * 3), 1, new Color32(255, 255, 255, 255));
            PlotDot(img, p4[0] + (int)(-fx * 2 * sc * 3 - rx2 * 3 * sc * 3), p4[1] + (int)(-fz * 2 * sc * 3 - rz2 * 3 * sc * 3), 1, new Color32(255, 255, 255, 255));
            mmShow.SetPixels32(img);
            mmShow.Apply();
        }

        // ============ HUD ============
        static string FmtTime(double t)
        {
            if (double.IsNaN(t)) return "—";
            int m = (int)(t / 60); double s = t - m * 60;
            return m + ":" + (s < 10 ? "0" : "") + s.ToString("F1");
        }

        // HUD-стили: дефолтный шрифт скина ~12 px нечитаем. Размер — от высоты
        // экрана, bold + тенью (второй label со смещением): поверх неба белый
        // текст без тени исчезает.
        GUIStyle hudLabel, hudShadow, hudCenter, hudCenterShadow, hudBtn, hudBtnTxt, hudField;
        // во встроенном шрифте WebGL-сборки нет кириллицы: буквы HUD и меню
        // выходят пустыми квадрат/проелами (латиница и цифры рисуются). Свой
        // TTF (DejaVu Sans Bold, есть в Resources) закрывает кириллицу везде
        static Font hudFont;
        static bool hudFontTried;
        void EnsureHudStyles()
        {
            int fs = Mathf.Max(14, Mathf.RoundToInt(Screen.height / 30f));
            if (hudLabel == null)
            {
                hudLabel = new GUIStyle(GUI.skin.label) { padding = new RectOffset(6, 6, 4, 4) };
                hudShadow = new GUIStyle(hudLabel);
                hudCenter = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, padding = new RectOffset(8, 8, 4, 4) };
                hudCenterShadow = new GUIStyle(hudCenter);
                hudBtn = new GUIStyle(GUI.skin.button) { alignment = TextAnchor.MiddleCenter };
                hudBtnTxt = new GUIStyle(hudLabel) { wordWrap = false };
                hudField = new GUIStyle(GUI.skin.textField);
                if (!hudFontTried)
                {
                    hudFontTried = true;
                    hudFont = Resources.Load<Font>("VmxFont");
                    if (hudFont != null) Debug.Log("VMX HUD font = " + hudFont.name);
                    else Debug.LogWarning("VMX: Resources/VmxFont не найден, в WebGL HUD без кириллицы");
                }
                // клоны копируют шрифт на момент клонирования — назначаем всем
                if (hudFont != null)
                {
                    hudLabel.font = hudFont;
                    hudShadow.font = hudFont;
                    hudCenter.font = hudFont;
                    hudCenterShadow.font = hudFont;
                    hudBtn.font = hudFont;
                    hudBtnTxt.font = hudFont;
                    hudField.font = hudFont;
                }
            }
            // свой TTF уже bold — синтетический bold поверх только мылит glyphы
            FontStyle fst = hudFont != null ? FontStyle.Normal : FontStyle.Bold;
            hudLabel.fontSize = fs;
            hudLabel.fontStyle = fst;
            hudLabel.normal.textColor = Color.white;
            // у встроенного скина label wordWrap=True: на 4K-канвасе (fs=72)
            // строка переносится в узком rect, а вторая строка обрезается высотой
            hudLabel.wordWrap = false;
            hudShadow.wordWrap = false;
            hudCenter.wordWrap = false;
            hudCenterShadow.wordWrap = false;
            hudShadow.fontSize = fs;
            hudBtnTxt.fontSize = fs;
            hudField.fontSize = fs;
            // кнопка вида: белый текст того же размера, иначе на сером скине
            // подпись сливалась и кнопка выглядела пустой
            // фиксированный размер: на 4K-канвасе fs=72 не влезает в кнопку,
            // и подпись обрезается по бокам и сверху
            hudBtn.fontSize = 22;
            hudBtn.normal.textColor = Color.white;
            hudShadow.fontStyle = fst;
            hudShadow.normal.textColor = new Color(0f, 0f, 0f, 0.8f);
            hudCenter.fontSize = fs;
            hudCenter.fontStyle = fst;
            hudCenter.normal.textColor = Color.white;
            hudCenterShadow.fontSize = fs;
            hudCenterShadow.fontStyle = fst;
            hudCenterShadow.normal.textColor = new Color(0f, 0f, 0f, 0.8f);
        }
        void HudLabel(Rect r, string text)
        {
            GUI.Label(new Rect(r.x + 2, r.y + 2, r.width, r.height), text, hudShadow);
            GUI.Label(r, text, hudLabel);
        }
        void HudCenter(Rect r, string text)
        {
            GUI.Label(new Rect(r.x + 2, r.y + 2, r.width, r.height), text, hudCenterShadow);
            GUI.Label(r, text, hudCenter);
        }

        void OnGUI()
        {
            EnsureHudStyles();
            if (bootError != null)
            {
                int fs = hudLabel.fontSize;
                Rect er = new Rect(40, Screen.height / 2 - fs * 4, Screen.width - 80, fs * 8 + 40);
                GUI.Box(er, "");
                HudCenter(er, "ОШИБКА ЗАПУСКА ИГРЫ\n\n" + bootError + "\n\nОбновите страницу (F5)");
                return;
            }
            if (!ready) { HudLabel(new Rect(10, 10, 500, 40), "генерация мира…"); return; }
            BillFace();
            if (Sim.state == "play" || Sim.state == "pause")
            {
                // миникарта
                GUI.DrawTexture(new Rect(Screen.width - MM - 8, 8, MM, MM), mmShow != null ? (Texture)mmShow : (Texture)mmBase);
                DrawGhostTags();
                // скорость/урон/задачи
                Bike b = Sim.bike;
                int fs = hudLabel.fontSize;
                // wordWrap выключен: rect'ы с запасом по ширине, иначе хвост
                // строки обрезается краем rect
                int y = 8;
                HudLabel(new Rect(10, y, 1200, fs + 26), Math.Round(Math.Abs(b.speed) * 3.6).ToString("F0") + " км/ч");
                y += fs + 30;
                Rect dmg = new Rect(10, y, 120, fs / 2 + 6);
                GUI.Box(dmg, "");
                GUI.Box(new Rect(dmg.x, dmg.y, (float)(b.damage * 120), fs / 2 + 6), "");
                y += fs / 2 + 20;
                string taskLine = Sim.taskIdx < Sim.TASKS.Count
                    ? (Sim.taskIdx + 1) + "/8 · " + Sim.TASKS[Sim.taskIdx].n + " · " + Math.Round(Sim.DistTo(b, Sim.TASKS[Sim.taskIdx].tgt())).ToString("F0") + " м"
                    : "все задачи выполнены";
                if (b.onFoot) taskLine += " · ПОРТАЖ (F — сесть)";
                HudLabel(new Rect(10, y, 2600, fs + 26), taskLine);
                y += fs + 30;
                HudLabel(new Rect(10, y, 1400, fs + 26), "тайники " + b.cans + "/5 · счёт " + b.score);
                y += fs + 30;
                // fps в HUD: в браузере иначе не измерить (консоли IAB не вижу)
                HudLabel(new Rect(10, y, 700, fs + 26), "fps " + (1.0 / UnityEngine.Time.unscaledDeltaTime).ToString("F0"));
                // переключение вида: кнопка внизу слева (вид спереди — там
                // видно 2D-лицо байкера с фото). GUI.Button в WebGL рисует
                // подпись встроенным шрифтом без кириллицы — оставались одни
                // знаки препинания; поэтому своя отрисовка Box+HudLabel и
                // клик через хит-тест rect'а
                int vfs = fs;
                float vw = vfs * 22f, vh = vfs + 20f;
                Rect vr = new Rect(10, Screen.height - vh - 10, vw, vh);
                GUI.Box(vr, "");
                // текст клоном label-стиля и размером HUD (fs): клон
                // button-стиля в WebGL терял кириллицу — оставались одни
                // знаки препинания, а фикс 22px резал подпись на 4K
                GUI.Label(new Rect(vr.x + 6, vr.y + 6, vr.width - 12, vr.height - 10),
                    camFront > 0 ? "Камера: СПЕРЕДИ (клик — назад)" : "Камера: сзади (клик — спереди)", hudBtnTxt);
                if (Event.current.type == EventType.MouseUp && vr.Contains(Event.current.mousePosition))
                    camFront ^= 1;
                // кнопка звука рядом с камерой: тот же паттерн Box+Label+hit-test
                // (GUI.Button в WebGL терял кириллицу)
                Rect sr = new Rect(vr.x + vw + 8, vr.y, vfs * 19f, vh);
                GUI.Box(sr, "");
                GUI.Label(new Rect(sr.x + 6, sr.y + 6, sr.width - 12, sr.height - 10),
                    VmxAudio.Muted ? "Звук: ВЫКЛ (M — вкл)" : "Звук: вкл (M — выкл)", hudBtnTxt);
                if (Event.current.type == EventType.MouseUp && sr.Contains(Event.current.mousePosition))
                    VmxAudio.Muted = !VmxAudio.Muted;
                if (toastT > 0 && toastMsg.Length > 0)
                {
                    Rect tr = new Rect(100, Screen.height - fs * 2 - 48, Screen.width - 200, fs * 2 + 24);
                    GUI.Box(tr, "");
                    HudCenter(tr, toastMsg);
                }
                if (paused)
                {
                    Rect pr = new Rect(200, Screen.height / 2 - fs * 2 - 20, Screen.width - 400, fs * 4 + 40);
                    GUI.Box(pr, "");
                    HudCenter(pr, "ПАУЗА\n" + (Sim.taskIdx < Sim.TASKS.Count ? Sim.TASKS[Sim.taskIdx].n : "—") + "\nP — продолжить");
                }
            }
            else if (Sim.state == "menu")
            {
                int fs = hudLabel.fontSize;
                Rect mr = new Rect(80, 60, Screen.width - 160, fs * 5 + 40);
                GUI.Box(mr, "");
                HudCenter(mr, "VOXEL MX — Unity\nПробел/Enter — старт\nW/S газ/тормоз, A/D или ←/→ руль, ↑/↓ вес вперёд/назад,\nQ/E наклон, F портаж, M звук. Курга: подъем + газ, не дави слишком долго");
                DrawGhostTags();
                // ---- мультиплеер: зал, имя, кнопки. Паттерн кнопок тот же,
                // что у камеры/звука: GUI.Button в WebGL терял кириллицу ----
                float bh = fs + 26, bw = fs * 11f, bx = 80, by = mr.y + mr.height + 14;
                GUI.Box(new Rect(bx, by, Screen.width - 160, bh + 10), "");
                GUI.Label(new Rect(bx + 8, by + 6, fs * 4, bh), "зал", hudLabel);
                netRoomInput = GUI.TextField(new Rect(bx + fs * 4.5f, by + 5, fs * 7f, bh), netRoomInput, hudField);
                GUI.Label(new Rect(bx + fs * 12f, by + 6, fs * 4, bh), "имя", hudLabel);
                netNameInput = GUI.TextField(new Rect(bx + fs * 15.5f, by + 5, fs * 10f, bh), netNameInput, hudField);
                Rect bnet = new Rect(bx + fs * 26f, by + 5, fs * 11f, bh);
                GUI.Box(bnet, "");
                GUI.Label(bnet, VmxNet.Connected ? "В СЕТИ «" + VmxNet.Room + "»" : "В СЕТЬ", hudBtnTxt);
                if (Event.current.type == EventType.MouseUp && bnet.Contains(Event.current.mousePosition))
                    VmxNet.Connect(netRoomInput, netNameInput);
                Rect bgo = new Rect(bnet.x + fs * 11.5f, by + 5, fs * 10f, bh);
                GUI.Box(bgo, "");
                GUI.Label(bgo, VmxNet.Connected ? "ГОНКУ" : "гонка: нет связи", hudBtnTxt);
                if (Event.current.type == EventType.MouseUp && bgo.Contains(Event.current.mousePosition) && VmxNet.Connected)
                    VmxNet.SendGo();
                // статус соединения + список зала
                string lobby = "";
                for (int i = 0; i < VmxNet.Lobby.Count; i++)
                    lobby += (i > 0 ? ", " : "") + VmxNet.Lobby[i].name + (VmxNet.Lobby[i].id == VmxNet.YouId ? " (ты)" : "");
                string st = VmxNet.Status ?? "";
                if (lobby.Length > 0) st += "\nв зале: " + lobby;
                if (st.Length > 0)
                    HudLabel(new Rect(10, by + bh + 24, Screen.width - 20, fs * 8), st);
            }
            else if (Sim.state == "done")
            {
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < Sim.TASKS.Count; i++) sb.AppendLine((i + 1) + ". " + Sim.TASKS[i].n + " — " + FmtTime(Sim.bestTimes[i]));
                sb.AppendLine("полный заезд — " + FmtTime(Sim.bike.runT));
                sb.AppendLine("тайники " + World.CacheCount() + "/5 · счёт " + Sim.bike.score);
                int lines = Sim.TASKS.Count + 3;
                Rect dr = new Rect(40, 30, Screen.width - 80, 60 + lines * (hudLabel.fontSize + 10));
                GUI.Box(dr, "");
                HudLabel(new Rect(dr.x + 20, dr.y + 14, dr.width - 40, dr.height - 28), sb.ToString());
                DrawGhostTags();
                // итоги гонки от реле («over»): кто сколько задач сделал
                if (VmxNet.OverRes != null && VmxNet.OverRes.Length > 0)
                {
                    int fs = hudLabel.fontSize;
                    StringBuilder nb = new StringBuilder();
                    for (int i = 0; i < VmxNet.OverRes.Length; i++)
                    {
                        // s = taskIdx*10000 − dist; dist < 3000 м на острове,
                        // +3000 округляет до полного числа задач
                        int tk = M.ClampI((int)((VmxNet.OverRes[i].s + 3000) / 10000), 0, Sim.TASKS.Count);
                        nb.AppendLine(VmxNet.OverRes[i].name + " — задач: " + tk + (VmxNet.OverRes[i].st == 2 ? " (финиш)" : ""));
                    }
                    int nl = VmxNet.OverRes.Length + 1;
                    Rect nr = new Rect(40, Screen.height - 50 - nl * (fs + 10), Screen.width - 80, nl * (fs + 10) + 24);
                    GUI.Box(nr, "");
                    HudLabel(new Rect(nr.x + 16, nr.y + 8, nr.width - 32, nr.height - 16), "ИТОГИ ГОНКИ\n" + nb.ToString());
                }
            }
        }

        // имена над чужими байками: WorldToScreenPoint над призраком
        void DrawGhostTags()
        {
            if (cam == null) return;
            int fs = hudLabel.fontSize;
            foreach (KeyValuePair<int, VmxNet.Ghost> kv in VmxNet.Ghosts)
            {
                VmxNet.Ghost g = kv.Value;
                if (g.go == null) continue;
                Vector3 sp = cam.WorldToScreenPoint(g.go.transform.position + Vector3.up * 2.0f);
                if (sp.z < 0.1f) continue;
                Rect r = new Rect(sp.x - 90, Screen.height - sp.y - fs - 8, 180, fs + 14);
                string nm = g.name + (g.st == 2 ? " ✓" : "");
                GUI.Label(new Rect(r.x + 2, r.y + 2, r.width, r.height), nm, hudCenterShadow);
                GUI.Label(r, nm, hudCenter);
            }
        }

        // ============ отладка: дамп мира ============
        void DumpWorld()
        {
            StringBuilder L = new StringBuilder();
            L.AppendLine("PEAK " + World.PEAK.x + " " + World.PEAK.z + " " + World.PEAK.h.ToString("F1"));
            L.AppendLine("PASS " + World.PASS.x + " " + World.PASS.z + " " + World.PASS.h.ToString("F1"));
            L.AppendLine("LAKEPT " + World.LAKEPT.x + " " + World.LAKEPT.z + " " + World.LAKEPT.h.ToString("F1"));
            // GEO: доли регионов по скану 48×48 — ядро массива, предгорные
            // пальцы, дендрит-рассечённость, плоские дны (проверка topo-референса)
            int gn = 48, cCore = 0, cSpur = 0, cDen = 0, cFlood = 0;
            for (int gi = 0; gi < gn; gi++)
                for (int gj = 0; gj < gn; gj++)
                {
                    double gx = (gi / (gn - 1.0) - 0.5) * World.WORLD, gz = (gj / (gn - 1.0) - 0.5) * World.WORLD;
                    // тот же domain warp, что и в RawH — иначе доли масок врут
                    double gwx = M.Fbm(gx * 0.0009 + 4.7, gz * 0.0009 + 9.1, 3) - 0.5;
                    double gwt = M.Fbm(gx * 0.0009 - 2.3, gz * 0.0009 + 6.7, 3) - 0.5;
                    double gqx = gx + 150 * gwx, gqz = gz + 150 * gwt;
                    double gdx = gqx - World.PEAK.x, gdz = gqz - World.PEAK.z;
                    double gs = Math.Sqrt(gdx * gdx + gdz * gdz);
                    if (gs < 300) cCore++;
                    if (M.Sstep((gs - 250) / 130) * M.Sstep((640 - gs) / 170) > 0.5) cSpur++;
                    double gdv = M.Ridged(gqx * 0.0035 + 4.4, gqz * 0.0035 + 8.8, 5);
                    double gvm = Math.Pow(Math.Max(0, 1 - gdv), 3);
                    if (gvm > 0.5) cDen++;
                    if (gvm > 0.55 && World.HAt(gx, gz) < 12) cFlood++;
                }
            double gT = gn * gn;
            L.AppendLine("GEO core=" + (100 * cCore / gT).ToString("F1") + " spur=" + (100 * cSpur / gT).ToString("F1") +
                " den=" + (100 * cDen / gT).ToString("F1") + " flood=" + (100 * cFlood / gT).ToString("F1"));
            L.AppendLine("LIGHT " + World.LIGHT.x + " " + World.LIGHT.z + " h=" + World.HAt(World.LIGHT.x, World.LIGHT.z).ToString("F1"));
            L.AppendLine("SPAWN h=" + World.HAt(World.SPAWN.x, World.SPAWN.z).ToString("F1") + " WBENCH h=" + World.HAt(World.WBENCH.x, World.WBENCH.z).ToString("F1"));
            L.AppendLine("KERFAR " + World.KERFAR.x.ToString("F0") + " " + World.KERFAR.z.ToString("F0") + " h=" + World.HAt(World.KERFAR.x, World.KERFAR.z).ToString("F1"));
            L.AppendLine("RAV " + World.RAV.ax + "," + World.RAV.az + " -> " + World.RAV.bx + "," + World.RAV.bz);
            L.AppendLine("SEED " + Seed);
            // профиль впереди спавна: откуда качание «кармана» (steer только W)
            for (double z = World.SPAWN.z; z >= World.SPAWN.z - 34; z -= 2)
            {
                double x = World.SPAWN.x;
                TrackFrame tf = World.TrackFrame2(x, z);
                V2 gp = World.GradAt(x, z);
                double tt = Math.Max(0, tf.t);
                L.AppendLine("PROF z=" + z.ToString("F0") + " h=" + World.HAt(x, z).ToString("F2") +
                    " sl=" + Math.Sqrt(gp.x * gp.x + gp.z * gp.z).ToString("F2") + " slF=" + (-gp.z).ToString("F2") +
                    " ti=" + tf.ti + " t=" + tf.t.ToString("F1") + " d=" + tf.d.ToString("F1") +
                    " fh=" + World.FloorHalfAt(tt).ToString("F1") +
                    (tf.ti >= 0 ? " T=" + World.TrackFloor(tf.ti, tt).ToString("F2") : ""));
            }
            // prof=x,z: сетка высот 21×21 вокруг точки — форма карманов/ловушек
            if (ProfAt != null)
            {
                TrackFrame tfP = World.TrackFrame2(ProfAt[0], ProfAt[1]);
                L.AppendLine("PROFG " + ProfAt[0] + "," + ProfAt[1] + " ti=" + tfP.ti +
                    " t=" + tfP.t.ToString("F1") + " d=" + tfP.d.ToString("F1") +
                    " fh=" + World.FloorHalfAt(Math.Max(0, tfP.t)).ToString("F1") +
                    (tfP.ti >= 0 ? " T=" + World.TrackFloor(tfP.ti, Math.Max(0, tfP.t)).ToString("F2") : ""));
                for (double gz = ProfAt[1] - 20; gz <= ProfAt[1] + 20; gz += 2)
                {
                    StringBuilder gr = new StringBuilder();
                    for (double gx = ProfAt[0] - 20; gx <= ProfAt[0] + 20; gx += 2)
                        gr.Append(World.HAt(gx, gz).ToString("F1").PadLeft(6));
                    L.AppendLine("GRID " + gz.ToString("F0") + " " + gr);
                }
            }
            // trk=t0,t1: геометрия скрытой колеи шаг 2 м — кривизны, T-нивелировки,
            // фичи, бугры, скальный микрорельеф
            if (TrkAt != null)
            {
                Track TRk = World.TRACKS[0];
                for (double tt2 = TrkAt[0]; tt2 <= TrkAt[1] + 0.01; tt2 += 2)
                {
                    int i2 = (int)Math.Round(tt2 / 2);
                    if (i2 < 0 || i2 >= TRk.PTS.Count) continue;
                    TrackPt p2 = TRk.PTS[i2];
                    TrackFrame tf2 = World.TrackFrame2(p2.x, p2.z);
                    L.AppendLine("TRK t=" + tt2.ToString("F0") + " x=" + p2.x.ToString("F1") + " z=" + p2.z.ToString("F1") +
                        " T=" + TRk.T[i2].ToString("F2") + " curv=" + TRk.CURV[i2].ToString("F4") +
                        " fh=" + World.FloorHalfAt(tt2).ToString("F1") +
                        " h=" + World.HAt(p2.x, p2.z).ToString("F1") +
                        " d=" + tf2.d.ToString("F1") +
                        " feat=" + World.FeatureH(p2.x, p2.z, tf2.d).ToString("F2") +
                        " obst=" + World.ObstH(p2.x, p2.z).ToString("F2") +
                        " rock=" + World.RockRelief(p2.x, p2.z).ToString("F2"));
                }
            }
            for (int ci = 0; ci < Caches.CACHES.Count; ci++)
                L.AppendLine("CACHE " + Caches.CACHES[ci].n + " " + Caches.CACHES[ci].x.ToString("F0") + " " + Caches.CACHES[ci].z.ToString("F0") + " h=" + World.HAt(Caches.CACHES[ci].x, Caches.CACHES[ci].z).ToString("F1"));
            List<string> rows = new List<string>();
            for (double z = -960; z <= 960; z += 96)
            {
                StringBuilder row = new StringBuilder();
                for (double x = -960; x <= 960; x += 96)
                {
                    double h = World.HAt(x, z);
                    V2 g = World.GradAt(x, z);
                    int s = h < World.SEA + 0.05 ? World.WATER : World.SurfFromH(x, z, h, Math.Sqrt(g.x * g.x + g.z * g.z));
                    row.Append(World.SURF_NAME[s].Substring(0, 1));
                }
                rows.Add(row.ToString());
            }
            L.AppendLine("MAP (строки z=-960..960 шаг 96, буквы покрытий)");
            foreach (string r in rows) L.AppendLine(r);
            Debug.Log("WORLDDUMP\n" + L.ToString());
        }
    }
}