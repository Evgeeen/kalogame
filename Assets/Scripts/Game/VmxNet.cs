// Мультиплеер через существующее реле ws://host:8081
// (/srv/voxel-mx/ws-server.py — НЕ трогаем). Протокол тот же, что у
// voxel-mx.html: join/lobby/start/st/go/over/left. Клиент на
// ClientWebSocket — работает и в WebGL, и в linux-плеере.
//
// Поток: меню → «В СЕТЬ» (join) → lobby (список игроков, seed комнаты) →
// кто-то жмёт «ГОНКУ» (go) → реле всем шлёт start{seed} → каждый:
//   seed == локальный Seed → StartGame();
//   seed != локального     → NetSeedOverride + перезагрузка сцены
//                            (мир перестраивается в Awake уже с новым
//                            seed), NetAutoStart → StartGame() после
//                            построения. Как rebuildWorld(seed) в JS.
// В гонке 10 Гц шлём st{s,lo,y,sp,st}; finиш — st=2 сразу (как в JS,
// авария НЕ помечается: st=1 в протоколе есть, но js-порт его не шлёт).
// Чужие байки — воксельные боксы (цвет по id), имя — OnGUI-подпись.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Vmx
{
    [Serializable] public class NetPlayer { public int id; public string name; }
    [Serializable] public class NetLobbyMsg { public string t; public int you; public NetPlayer[] players; public int seed; }
    [Serializable] public class NetStartMsg { public string t; public int seed; }
    [Serializable] public class NetStMsg { public string t; public int id; public double s; public double lo; public double y; public double sp; public int st; }
    [Serializable] public class NetLeftMsg { public string t; public int id; }
    [Serializable] public class NetOverEntry { public int id; public string name; public double s; public int t; public int st; }
    [Serializable] public class NetOverMsg { public string t; public NetOverEntry[] res; }
    [Serializable] public class NetJoinMsg { public string t; public string room; public string name; }
    [Serializable] public class NetGoMsg { public string t; }
    [Serializable] public class NetStSend { public string t; public double s; public double lo; public double y; public double sp; public int st; }

    public static class VmxNet
    {
        public const string DEFAULT_HOST = "reality.murmaumur.top";
        public const int PORT = 8081;
        public const string DEFAULT_ROOM = "MX";   // общий: все браузерные
                                                    // игроки попадают в один
                                                    // и тот же зал

        public static string Host = DEFAULT_HOST;
        public static string Room = DEFAULT_ROOM;
        public static string PlayerName = "Гонщик";

        static System.Net.WebSockets.ClientWebSocket ws;
        static readonly ConcurrentQueue<string> inbox = new ConcurrentQueue<string>();
        static byte[] recvBuf = new byte[16384];

        public static bool Connecting;
        public static bool Connected;
        public static string Status = "";        // для меню-UI
        public static int YouId = -1;
        public static int RoomSeed;
        public static List<NetPlayer> Lobby = new List<NetPlayer>();
        public static bool RaceStarted;          // пришёл start — гонка идёт
        public static NetOverEntry[] OverRes;    // результаты «over»

        // ---- призраки других игроков ----
        public class Ghost
        {
            public GameObject go;
            public string name;
            public double tx, tz;          // цель (реле: lo=x, y=z)
            public double sp;
            public int st;                 // 0 едет, 2 финиш
        }
        static readonly Dictionary<int, Ghost> ghosts = new Dictionary<int, Ghost>();
        static readonly Dictionary<int, Material> ghostMats = new Dictionary<int, Material>();
        static readonly Color[] PALETTE = {
            MeshUtil.Col(0.90, 0.30, 0.20), MeshUtil.Col(0.20, 0.55, 0.90),
            MeshUtil.Col(0.95, 0.75, 0.15), MeshUtil.Col(0.35, 0.75, 0.30),
            MeshUtil.Col(0.80, 0.35, 0.80), MeshUtil.Col(0.95, 0.50, 0.15),
            MeshUtil.Col(0.30, 0.80, 0.80), MeshUtil.Col(0.60, 0.40, 0.25),
        };
        static GameObject ghostRoot;
        static double netTickT;
        static bool finishSent;
        static double ghostDbgT;              // этап 5б: период NETGHOST-телеметрии (1 с)

        // ============ подключение ============
        // async void: кнопки UI. Продолжения приходят через синхрон-
        // контекст Unity (главный поток) — в WebGL блокировать нечем,
        // поэтому нигде ниже нет GetResult()
        public static async void Connect(string room, string name)
        {
            if (ws != null && (Connecting || Connected)) { Status = "уже в сети"; return; }
            Room = string.IsNullOrEmpty(room) ? DEFAULT_ROOM : room.Trim().ToUpper();
            PlayerName = string.IsNullOrEmpty(name) ? "Гонщик" : name.Trim();
            if (PlayerName.Length > 12) PlayerName = PlayerName.Substring(0, 12);
            Connecting = true; Connected = false;
            Status = "подключение к " + Host + ":" + PORT + "…";
            try
            {
                ws = new System.Net.WebSockets.ClientWebSocket();
                Uri u = new Uri("ws://" + Host + ":" + PORT + "/");
                await ws.ConnectAsync(u, CancellationToken.None);
                if (ws.State != System.Net.WebSockets.WebSocketState.Open) { Fail("сокет не открылся"); return; }
                Connecting = false; Connected = true;
                Status = "в зале «" + Room + "» как «" + PlayerName + "»";
                Send(new NetJoinMsg { t = "join", room = Room, name = PlayerName });
                _ = RecvLoopAsync();
            }
            catch (Exception e) { Fail("connect: " + e.Message); }
        }

        static void Fail(string s)
        {
            Connecting = false; Connected = false; Status = s;
            Debug.Log("NET FAIL " + s);
        }

        static async Task RecvLoopAsync()
        {
            var sb = new StringBuilder();
            var w = ws;
            try
            {
                while (w != null && w.State == System.Net.WebSockets.WebSocketState.Open)
                {
                    ArraySegment<byte> seg = new ArraySegment<byte>(recvBuf);
                    System.Net.WebSockets.WebSocketReceiveResult r = await w.ReceiveAsync(seg, CancellationToken.None);
                    if (r.Count == 0) { if (r.MessageType == System.Net.WebSockets.WebSocketMessageType.Close) break; continue; }
                    sb.Append(Encoding.UTF8.GetString(recvBuf, 0, r.Count));
                    if (r.EndOfMessage)
                    {
                        string m = sb.ToString();
                        sb.Clear();
                        if (m.Length > 0) inbox.Enqueue(m);
                    }
                }
            }
            catch (Exception e) { Debug.Log("NET RECV " + e.Message); }
            if (Connected) { Connected = false; Status = "соединение закрыто"; }
        }

        public static void Send<T>(T msg)
        {
            var w = ws;
            if (w == null || w.State != System.Net.WebSockets.WebSocketState.Open) return;
            string s = JsonUtility.ToJson(msg);
            ArraySegment<byte> b = new ArraySegment<byte>(Encoding.UTF8.GetBytes(s));
            // fire-and-forget: блокировка здесь в WebGL повесила бы главный
            // поток (продолжение SendAsync ждёт того же потока)
            w.SendAsync(b, System.Net.WebSockets.WebSocketMessageType.Text, true, CancellationToken.None)
             .ContinueWith(t => { if (t.Exception != null) Debug.Log("NET SEND " + t.Exception.GetBaseException().Message); });
        }

        // ============ каждый кадр (главный поток) ============
        public static void Pump(float dt)
        {
            // 1. разобрать входящие
            string m;
            int guard = 0;
            while (guard++ < 64 && inbox.TryDequeue(out m)) Handle(m);
            // 2. сгладить призраков
            foreach (KeyValuePair<int, Ghost> kv in ghosts)
            {
                Ghost g = kv.Value;
                if (g.go == null) continue;
                Vector3 cur = g.go.transform.position;
                Vector3 tgt = new Vector3((float)g.tx, (float)(World.HAt(g.tx, g.tz) + 0.05f), (float)g.tz);
                g.go.transform.position = Vector3.Lerp(cur, tgt, (float)Math.Min(1, dt * 8));
            }
            // 2б. этап 5б: телеметрия призраков раз в секунду (botlog) —
            // замер рассинхрона: цель (tx,tz — позиция соперника по реле)
            // против сглаженной позиции нашего бокса (lag) и своя позиция
            if (VmxGame.BotLog && Connected && RaceStarted && ghosts.Count > 0)
            {
                ghostDbgT += dt;
                if (ghostDbgT >= 1.0)
                {
                    ghostDbgT = 0;
                    Bike b = Sim.bike;
                    StringBuilder gs = new StringBuilder();
                    foreach (KeyValuePair<int, Ghost> kv in ghosts)
                    {
                        Ghost g = kv.Value;
                        double lag = -1;
                        if (g.go != null)
                        {
                            double dx = g.go.transform.position.x - g.tx, dz = g.go.transform.position.z - g.tz;
                            lag = Math.Sqrt(dx * dx + dz * dz);
                        }
                        gs.Append(" g" + kv.Key + " tgt=" + g.tx.ToString("F1") + "," + g.tz.ToString("F1") +
                                  " sp=" + g.sp.ToString("F1") + " st=" + g.st + " lag=" + lag.ToString("F2"));
                    }
                    Debug.Log("NETGHOST mine=" + b.x.ToString("F1") + "," + b.z.ToString("F1") +
                              " sp=" + b.speed.ToString("F1") + " task=" + Sim.taskIdx + gs.ToString());
                }
            }
            // 3. 10 Гц st во время гонки
            if (Connected && Sim.state == "play")
            {
                netTickT += dt;
                if (netTickT >= 0.1)
                {
                    netTickT = 0;
                    Bike b = Sim.bike;
                    PtH tg = Sim.taskIdx < Sim.TASKS.Count ? Sim.TASKS[Sim.taskIdx].tgt() : new PtH(0, 0);
                    Send(new NetStSend
                    {
                        t = "st",
                        s = Sim.taskIdx * 10000 - Math.Round(Sim.DistTo(b, tg)),
                        lo = b.x, y = b.z, sp = b.speed,
                        st = Sim.taskIdx >= Sim.TASKS.Count ? 2 : 0,
                    });
                }
            }
        }

        // финиш: st=2 сразу (netTick в состоянии done уже не работает)
        public static void SendFinish()
        {
            if (!Connected || finishSent) return;
            finishSent = true;
            Bike b = Sim.bike;
            Send(new NetStSend { t = "st", s = Sim.taskIdx * 10000, lo = b.x, y = b.z, sp = b.speed, st = 2 });
        }

        public static void SendGo() { if (Connected) Send(new NetGoMsg { t = "go" }); }

        static void Handle(string m)
        {
            try
            {
                string t = JsonUtility.FromJson<JsonProbe>(m).t;
                if (t == "lobby")
                {
                    NetLobbyMsg lm = JsonUtility.FromJson<NetLobbyMsg>(m);
                    YouId = lm.you; RoomSeed = lm.seed;
                    Lobby.Clear();
                    if (lm.players != null) Lobby.AddRange(lm.players);
                    StringBuilder sb = new StringBuilder();
                    for (int i = 0; i < Lobby.Count; i++)
                        sb.Append((i > 0 ? ", " : "") + Lobby[i].name + (Lobby[i].id == YouId ? " (ты)" : ""));
                    Status = "зал «" + Room + "»: " + (sb.Length > 0 ? sb.ToString() : "пока один") +
                             " · ждёт «ГОНКУ»";
                    Debug.Log("NET LOBBY you=" + YouId + " seed=" + lm.seed + " players=" + Lobby.Count);
                }
                else if (t == "start")
                {
                    NetStartMsg sm = JsonUtility.FromJson<NetStartMsg>(m);
                    RaceStarted = true;
                    // вторая гонка в том же зале: финиш не уходит, а старые итоги висят
                    finishSent = false; OverRes = null;
                    Debug.Log("NET START seed=" + sm.seed + " local=" + VmxGame.Seed);
                    if (sm.seed != VmxGame.Seed)
                    {
                        // мир строится под seed в Awake — единственный чистый
                        // путь: перезаписать seed и перезагрузить сцену
                        VmxGame.NetSeedOverride = sm.seed;
                        VmxGame.NetAutoStart = true;
                        Status = "гонка: остров " + sm.seed + " — перестройка мира…";
                        UnityEngine.SceneManagement.SceneManager.LoadScene(
                            UnityEngine.SceneManagement.SceneManager.GetActiveScene().buildIndex);
                    }
                    else if (VmxGame.instance != null)
                        VmxGame.instance.StartGame();
                }
                else if (t == "st")
                {
                    NetStMsg stm = JsonUtility.FromJson<NetStMsg>(m);
                    if (stm.id == YouId) return;
                    Ghost g;
                    bool fresh = !ghosts.TryGetValue(stm.id, out g);
                    if (fresh) { g = MakeGhost(stm.id); ghosts[stm.id] = g; }
                    g.name = NameOf(stm.id);
                    g.tx = stm.lo; g.tz = stm.y; g.sp = stm.sp; g.st = stm.st;
                    // первый кадр — сразу на место, дальше сглаживание в Pump
                    if (fresh && g.go != null)
                        g.go.transform.position = new Vector3((float)g.tx, (float)(World.HAt(g.tx, g.tz) + 0.05f), (float)g.tz);
                }
                else if (t == "left")
                {
                    NetLeftMsg lm2 = JsonUtility.FromJson<NetLeftMsg>(m);
                    Ghost g;
                    if (ghosts.TryGetValue(lm2.id, out g))
                    {
                        if (g.go != null)
                        {
                            // меш призрака создан под него (ToMesh) — вместе с объектом
                            MeshFilter gmf = g.go.GetComponent<MeshFilter>();
                            if (gmf != null && gmf.sharedMesh != null) UnityEngine.Object.Destroy(gmf.sharedMesh);
                            UnityEngine.Object.Destroy(g.go);
                        }
                        ghosts.Remove(lm2.id);
                    }
                }
                else if (t == "over")
                {
                    NetOverMsg om = JsonUtility.FromJson<NetOverMsg>(m);
                    OverRes = om.res;
                    StringBuilder sb = new StringBuilder("ИТОГИ:\n");
                    if (om.res != null)
                        for (int i = 0; i < om.res.Length; i++)
                            sb.Append(om.res[i].name + " — задача " + om.res[i].s / 10000 + "\n");
                    Status = sb.ToString();
                    Debug.Log("NET OVER n=" + (om.res != null ? om.res.Length : 0));
                }
            }
            catch (Exception e) { Debug.Log("NET MSG ERR " + e.Message + " :: " + m.Substring(0, Math.Min(120, m.Length))); }
        }

        [Serializable] class JsonProbe { public string t; }

        static string NameOf(int id)
        {
            for (int i = 0; i < Lobby.Count; i++) if (Lobby[i].id == id) return Lobby[i].name;
            return "игрок" + id;
        }

        // воксельный призрак: байк 0.5×0.5×1.6 + райдер (как makeGhost в JS)
        static Ghost MakeGhost(int id)
        {
            int ci = ((id * 31 + 7) & 0x7fffffff) % PALETTE.Length;
            Color col = PALETTE[ci];
            if (!ghostMats.TryGetValue(ci, out Material mat))
            {
                mat = Structures.VmxMaterial();
                mat.SetColor("_BaseColor", col);
                ghostMats[ci] = mat;
            }
            MB M = new MB();
            M.Box(0, 0.35, 0, 0.5, 0.5, 1.6, col);          // байк
            M.Box(0, 0.95, -0.1, 0.4, 0.7, 0.4, col);        // райдер
            M.Box(0, 1.42, -0.1, 0.3, 0.3, 0.3, MeshUtil.Col(0.9, 0.75, 0.6)); // голова
            if (ghostRoot == null) { ghostRoot = new GameObject("ghosts"); }
            GameObject go = new GameObject("ghost " + id);
            go.transform.SetParent(ghostRoot.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = M.ToMesh();
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            return new Ghost { go = go, name = NameOf(id), tx = 0, tz = 0 };
        }

        // подписи имён над призраками — рисует VmxGame.OnGUI
        public static IEnumerable<KeyValuePair<int, Ghost>> Ghosts { get { return ghosts; } }

        // после перезагрузки сцены (новый seed) призраки и связи умрут вместе
        // со сценой — чистим ссылки, но НЕ отключаемся: зал тот же
        public static void ClearWorldState()
        {
            ghosts.Clear();
            ghostRoot = null;
            finishSent = false;
            // RaceStarted НЕ сбрасываем: это состояние гонки, а не мёртвая
            // ссылка сцены. Reload по «start» (seed комнаты ≠ локального)
            // происходит при уже начатой гонке — NetAutoStart стартует её
            // сразу после перезагрузки. Сброс здесь глушил NETGHOST-телеметрию
            // (условие RaceStarted) после каждого seed-reload (нет-тест 5б).
            OverRes = null;
            netTickT = 0;
        }
    }
}