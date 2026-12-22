// MCP-мост: HttpListener на 127.0.0.1 (порт VMX_MCP_PORT, по умолчанию 39531),
// стартует с редактором ([InitializeOnLoad]). Запросы принимает воркер-поток,
// обрабатывает EditorApplication.update (главный поток — доступ к сценам,
// Camera.Render, Sim/VmxVehicle). Наружу — JSON; скриншот — PNG.
// Эндпоинты:
//   GET  /ping
//   GET  /status
//   GET  /screenshot?w=960&h=540&cam=<имя или Camera.main по умолчанию>
//   GET  /log?since=N&limit=100&level=&q=      (кольцевой буфер консоли)
//   GET  /tele                                  (живое состояние Sim/VmxVehicle)
//   POST /input   {"active":true,"gas":true,...} -> VmxMcpHook
//   POST /play    {"scene":"Assets/Scenes/PhysicsLab.unity"} (scene опционально)
//   POST /stop
//   POST /openScene {"path":"Assets/Scenes/PhysicsLab.unity"}
// Python-сервер (~/.zcode/mcp/unity-mcp/server.py) проксирует это в MCP-тулы.
#if UNITY_EDITOR
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Vmx
{
    [InitializeOnLoad]
    public static class VmxMcpBridge
    {
        static int Port;
        static HttpListener listener;
        static Thread worker;
        static volatile bool running;
        static string startStatus = "starting";
        static readonly DateTime StartTime = DateTime.UtcNow;
        static readonly ConcurrentQueue<Pending> queue = new ConcurrentQueue<Pending>();

        // Кольцевой буфер консоли: level|text|stack, сериализованные заранее
        const int LOG_CAP = 4000;
        static readonly Queue<string> logBuf = new Queue<string>();
        static int logSeq;
        static readonly object logLock = new object();

        class Pending
        {
            public string Method, Path, Query, Body;
            public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
            public int Code = 200;
            public string ContentType = "application/json";
            public byte[] Bytes;
        }

        [Serializable]
        class InputReq
        {
            public bool active = true;
            public bool gas, brake, steerL, steerR, leanL, leanR, weightF, weightB, stand, jump;
            public bool gearUp, gearDown;
            public double touchSteer;
        }

        static VmxMcpBridge()
        {
            int p;
            if (!int.TryParse(Environment.GetEnvironmentVariable("VMX_MCP_PORT"), out p) || p <= 0 || p > 65535)
                p = 39531;
            Port = p;
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeReload;
            // Unity 6: EditorApplication.logMessageReceived удалён — ловим только
            // Application.logMessageReceivedThreaded (он покрывает play-mode и
            // исключения редактора); сообщения импорта/компиляции — в логе файла
            Application.logMessageReceivedThreaded += OnLog3;
            running = true;
            worker = new Thread(WorkerLoop) { IsBackground = true, Name = "VmxMcpBridge" };
            worker.Start();
            EditorApplication.update += Tick;
        }

        static void OnBeforeReload()
        {
            // Смерть домена: закрыть сокет и дождаться потока, иначе новый
            // домен не сможет забиндиться (порт занят старым воркером)
            running = false;
            EditorApplication.update -= Tick;
            Application.logMessageReceivedThreaded -= OnLog3;
            try { if (listener != null) listener.Stop(); } catch { /* уже мёртв */ }
            try { if (worker != null) worker.Join(800); } catch { /* не критично */ }
        }

        // ---- консоль ----
        // Application.logMessageReceivedThreaded — 3 аргумента (LogType есть);
        // EditorApplication.logMessageReceived — 2 (уровня нет, помечаем Editor)
        static void OnLog3(string text, string stack, LogType type)
        {
            Add(text, stack, type.ToString());
        }

        static void Add(string text, string stack, string level)
        {
            lock (logLock)
            {
                logSeq++;
                logBuf.Enqueue(JObj("seq", logSeq, "time", UtcNow(), "level", level,
                                   "text", text ?? "", "stack", stack ?? ""));
                while (logBuf.Count > LOG_CAP) logBuf.Dequeue();
            }
        }

        // ---- воркер: bind + accept loop ----
        static void WorkerLoop()
        {
            for (int attempt = 0; attempt < 20 && running; attempt++)
            {
                try
                {
                    var l = new HttpListener();
                    l.Prefixes.Add("http://127.0.0.1:" + Port + "/");
                    l.Start();
                    lock (logLock) { listener = l; startStatus = "listening"; }
                    AcceptLoop(l);
                    return;
                }
                catch (HttpListenerException)
                {
                    // порт занят старым доменом — подождать и повторить
                    Thread.Sleep(1000);
                }
                catch (Exception e)
                {
                    lock (logLock) { startStatus = "error: " + e.Message; }
                    return;
                }
            }
            lock (logLock) { startStatus = "port busy"; }
        }

        static void AcceptLoop(HttpListener l)
        {
            while (running)
            {
                HttpListenerContext ctx;
                try { ctx = l.GetContext(); }
                catch { return; }   // listener.Stop()
                try { HandleConn(ctx); }
                catch { try { ctx.Response.Close(); } catch { /* уже закрыт */ } }
            }
        }

        static void HandleConn(HttpListenerContext ctx)
        {
            var req = ctx.Request;
            string body = "";
            if (req.HasEntityBody)
            {
                using (var r = new StreamReader(req.InputStream, Encoding.UTF8))
                    body = r.ReadToEnd();
            }
            var p = new Pending
            {
                Method = req.HttpMethod,
                Path = req.Url.AbsolutePath.TrimEnd('/'),
                Query = req.Url.Query,
                Body = body,
            };
            if (p.Path.Length == 0) p.Path = "/";
            queue.Enqueue(p);
            if (!p.Done.Wait(20000))
            {
                // редактор не тикает (редко) — не держать соединение вечно
                WriteResp(ctx, 504, "application/json", Encoding.UTF8.GetBytes("{\"error\":\"bridge tick timeout\"}"));
                return;
            }
            WriteResp(ctx, p.Code, p.ContentType, p.Bytes);
        }

        static void WriteResp(HttpListenerContext ctx, int code, string ctype, byte[] bytes)
        {
            ctx.Response.StatusCode = code;
            ctx.Response.ContentType = ctype;
            ctx.Response.ContentLength64 = bytes.LongLength;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.Close();
        }

        // ---- главный поток: обработка очереди ----
        static void Tick()
        {
            int n = 0;
            while (n < 32 && queue.TryDequeue(out var p))
            {
                n++;
                try { Route(p); }
                catch (Exception e) { Reply(p, 500, JErr(e.Message)); }
                p.Done.Set();
            }
        }

        static void Route(Pending p)
        {
            var q = ParseQuery(p.Query);
            switch (p.Path)
            {
                case "/ping":
                    Reply(p, 200, JObj("ok", true, "bridge", "vmx-mcp", "port", Port));
                    break;
                case "/status":
                    Reply(p, 200, StatusJson());
                    break;
                case "/screenshot":
                    ReplyBytes(p, Shot(q));
                    break;
                case "/log":
                    Reply(p, 200, LogJson(q));
                    break;
                case "/tele":
                    Reply(p, 200, TeleJson());
                    break;
                case "/input":
                    Reply(p, 200, Input(p.Body));
                    break;
                case "/play":
                    Reply(p, 200, Play(JsonObj(p.Body, "scene")));
                    break;
                case "/stop":
                    EditorApplication.isPlaying = false;
                    Reply(p, 200, JObj("ok", true, "isPlaying", EditorApplication.isPlaying));
                    break;
                case "/openscene":
                    Reply(p, 200, OpenScene(JsonObj(p.Body, "path")));
                    break;
                case "/rec":
                    Reply(p, 200, Rec(JsonObj(p.Body, "action"), JsonObj(p.Body, "path")));
                    break;
                case "/refresh":
                    // правки .cs на диске -> перекомпиляция без перезапуска
                    // редактора (batchmode сам файлы не подхватывает)
                    AssetDatabase.Refresh();
                    Reply(p, 200, JObj("ok", true, "refreshed", true));
                    break;
                case "/build":
                    // сборка Linux-плеера внутри работающего редактора
                    // (внешний Unity-процесс упирается в лок проекта).
                    // Блокирует main-поток на минуту-две — ответ придёт
                    // с задержкой, клиентский таймаут должен быть большим
                    int berr = VmxBuild.BuildLinuxNow();
                    Reply(p, 200, JObj("ok", berr == 0, "errors", berr));
                    break;
                default:
                    Reply(p, 404, JObj("error", "no handler", "path", p.Path));
                    break;
            }
        }

        static void Reply(Pending p, int code, string json)
        {
            p.Code = code;
            p.Bytes = Encoding.UTF8.GetBytes(json);
        }

        static void ReplyBytes(Pending p, byte[] bytes)
        {
            p.Code = 200;
            p.ContentType = "image/png";
            p.Bytes = bytes;
        }

        // ---- статус ----
        static string StatusJson()
        {
            var sb = new StringBuilder();
            sb.Append("{");
            sb.Append("\"ok\":true,\"bridge\":\"vmx-mcp\",\"port\":").Append(Port);
            sb.Append(",\"status\":\"").Append(startStatus).Append("\"");
            sb.Append(",\"unity\":\"").Append(Esc(Application.unityVersion)).Append("\"");
            sb.Append(",\"project\":\"").Append(Esc(ProjectDir())).Append("\"");
            sb.Append(",\"isPlaying\":").Append(EditorApplication.isPlaying ? "true" : "false");
            sb.Append(",\"scene\":\"").Append(Esc(SceneManager.GetActiveScene().path)).Append("\"");
            sb.Append(",\"hookActive\":").Append(VmxMcpHook.Active ? "true" : "false");
            sb.Append(",\"uptimeSec\":").Append((DateTime.UtcNow - StartTime).TotalSeconds.ToString("F1", CultureInfo.InvariantCulture));
            lock (logLock) sb.Append(",\"logCount\":").Append(logBuf.Count);
            sb.Append("}");
            return sb.ToString();
        }

        static string ProjectDir()
        {
            string dp = Application.dataPath;           // .../Assets
            try { return Directory.GetParent(dp).FullName; } catch { return dp; }
        }

        static string UtcNow()
        {
            return DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
        }

        // ---- скриншот (headless-safe: Camera.Render -> RT -> PNG) ----
        static byte[] Shot(Dictionary<string, string> q)
        {
            int w = ClampInt(q, "w", 960, 16, 4096);
            int h = ClampInt(q, "h", 540, 16, 4096);
            string camName = q.ContainsKey("cam") ? q["cam"] : "";
            Camera cam = null;
            if (camName.Length > 0)
            {
                var go = GameObject.Find(camName);
                if (go != null) cam = go.GetComponent<Camera>();
                if (cam == null)
                    foreach (var c in Resources.FindObjectsOfTypeAll<Camera>())
                        if (c.name == camName) { cam = c; break; }
            }
            if (cam == null) cam = Camera.main;
            if (cam == null)
                foreach (var c in Resources.FindObjectsOfTypeAll<Camera>())
                    if (c.enabled) { cam = c; break; }
            if (cam == null) throw new Exception("no camera found");

            var prevTarget = cam.targetTexture;
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
            var prevActive = RenderTexture.active;
            byte[] png;
            try
            {
                cam.targetTexture = rt;
                cam.Render();
                RenderTexture.active = rt;
                var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
                tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                tex.Apply();
                png = tex.EncodeToPNG();
                UnityEngine.Object.DestroyImmediate(tex);
            }
            finally
            {
                RenderTexture.active = prevActive;
                cam.targetTexture = prevTarget;
                UnityEngine.Object.DestroyImmediate(rt);
            }
            return png;
        }

        // ---- лог ----
        static string LogJson(Dictionary<string, string> q)
        {
            int since = 0, limit = 100;
            if (q.ContainsKey("since")) int.TryParse(q["since"], out since);
            if (q.ContainsKey("limit")) int.TryParse(q["limit"], out limit);
            limit = Math.Max(1, Math.Min(limit, 500));
            string level = q.ContainsKey("level") ? q["level"].ToLowerInvariant() : "";
            string filt = q.ContainsKey("q") ? q["q"].ToLowerInvariant() : "";
            var keep = new List<string>();
            lock (logLock)
            {
                foreach (var s in logBuf)
                {
                    // since: пропустить записи с seq <= since
                    int seq = SeqOf(s);
                    if (seq <= since) continue;
                    if (level.Length > 0 && !s.Contains("\"level\":\"" + level)) continue;
                    if (filt.Length > 0 && !s.ToLowerInvariant().Contains(filt)) continue;
                    keep.Add(s);
                }
            }
            if (keep.Count > limit) keep = keep.GetRange(keep.Count - limit, limit);
            var sb = new StringBuilder();
            sb.Append("{\"count\":").Append(keep.Count).Append(",\"lines\":[");
            for (int i = 0; i < keep.Count; i++)
            {
                if (i > 0) sb.Append(",");
                sb.Append(keep[i]);
            }
            sb.Append("]}");
            return sb.ToString();
        }

        static int SeqOf(string json)
        {
            int i = json.IndexOf("\"seq\":");
            if (i < 0) return 0;
            int j = i + 6, k = j;
            while (k < json.Length && char.IsDigit(json[k])) k++;
            int v;
            return int.TryParse(json.Substring(j, k - j), out v) ? v : 0;
        }

        // ---- телеметрия (live) ----
        static string TeleJson()
        {
            if (!EditorApplication.isPlaying || Sim.bike == null)
                return JObj("inGame", false, "note", "not playing or Sim.bike not created");
            var b = Sim.bike;
            VmxVehicle v = VmxVehicle.Inst;
            var sb = new StringBuilder();
            sb.Append("{\"inGame\":true");
            if (v != null && v.rb != null)
            {
                var rb = v.rb;
                sb.Append(",\"pos\":[").Append(F3(rb.position.x)).Append(",").Append(F3(rb.position.y)).Append(",").Append(F3(rb.position.z)).Append("]");
                sb.Append(",\"vel\":[").Append(F3(rb.linearVelocity.x)).Append(",").Append(F3(rb.linearVelocity.y)).Append(",").Append(F3(rb.linearVelocity.z)).Append("]");
                sb.Append(",\"quat\":[").Append(F3(rb.rotation.x)).Append(",").Append(F3(rb.rotation.y)).Append(",").Append(F3(rb.rotation.z)).Append(",").Append(F3(rb.rotation.w)).Append("]");
                sb.Append(",\"angVel\":[").Append(F3(rb.angularVelocity.x)).Append(",").Append(F3(rb.angularVelocity.y)).Append(",").Append(F3(rb.angularVelocity.z)).Append("]");
            }
            sb.Append(",\"speed\":").Append(F3(b.speed));
            sb.Append(",\"slip\":").Append(F3(b.slip));
            sb.Append(",\"yaw\":").Append(F3(b.yaw));
            sb.Append(",\"grounded\":").Append(v != null && v.dbgGrounded ? "true" : "false");
            sb.Append(",\"throttle\":").Append(F3(v != null ? v.Throttle : 0));
            sb.Append(",\"brake\":").Append(F3(Sim.CurBrake() ? 1 : 0));
            sb.Append(",\"steer\":").Append(F3(Sim.CurSteer()));
            sb.Append(",\"gas\":").Append(Sim.pk.gas ? "true" : "false");
            sb.Append(",\"gear\":").Append(v != null ? v.Gear.ToString(CultureInfo.InvariantCulture) : "0");
            sb.Append(",\"rpm\":").Append(F3(v != null ? v.Rpm : 0));
            sb.Append(",\"wheelFR\":[").Append(F3(VmxVehicle.whF.w)).Append(",").Append(F3(VmxVehicle.whR.w)).Append("]");
            sb.Append(",\"slipFR\":[").Append(F3(VmxVehicle.whF.s)).Append(",").Append(F3(VmxVehicle.whR.s)).Append("]");
            sb.Append(",\"contactFR\":[").Append(VmxVehicle.whF.contact ? "true" : "false").Append(",").Append(VmxVehicle.whR.contact ? "true" : "false").Append("]");
            sb.Append(",\"steerAngle\":").Append(F3(SteeringSystem.delta));
            sb.Append(",\"riderLat\":").Append(F3(RiderMass.riderLat));
            sb.Append(",\"loadFR\":[").Append(F3(b.loadF)).Append(",").Append(F3(b.loadR)).Append("]");
            sb.Append(",\"wetness\":").Append(F3(v != null ? v.terWet : 0));
            sb.Append(",\"sinkage\":").Append(F3(v != null ? v.terSink : 0));
            sb.Append(",\"hookActive\":").Append(VmxMcpHook.Active ? "true" : "false");
            sb.Append("}");
            return sb.ToString();
        }

        // ---- ввод ----
        static string Input(string body)
        {
            InputReq r;
            try { r = JsonUtility.FromJson<InputReq>(body.Length > 0 ? body : "{}"); }
            catch (Exception e) { return JObj("error", "bad json: " + e.Message); }
            VmxMcpHook.Active = r.active;
            VmxMcpHook.gas = r.gas; VmxMcpHook.brake = r.brake;
            VmxMcpHook.steerL = r.steerL; VmxMcpHook.steerR = r.steerR;
            VmxMcpHook.leanL = r.leanL; VmxMcpHook.leanR = r.leanR;
            VmxMcpHook.weightF = r.weightF; VmxMcpHook.weightB = r.weightB;
            VmxMcpHook.stand = r.stand; VmxMcpHook.jump = r.jump;
            VmxMcpHook.gearUp = r.gearUp; VmxMcpHook.gearDown = r.gearDown;
            VmxMcpHook.touchSteer = r.touchSteer;
            return HookStateJson();
        }

        static string HookStateJson()
        {
            return JObj("ok", true, "active", VmxMcpHook.Active,
                        "gas", VmxMcpHook.gas, "brake", VmxMcpHook.brake,
                        "steerL", VmxMcpHook.steerL, "steerR", VmxMcpHook.steerR,
                        "leanL", VmxMcpHook.leanL, "leanR", VmxMcpHook.leanR,
                        "weightF", VmxMcpHook.weightF, "weightB", VmxMcpHook.weightB,
                        "stand", VmxMcpHook.stand, "touchSteer", VmxMcpHook.touchSteer,
                        "gearUp", VmxMcpHook.gearUp, "gearDown", VmxMcpHook.gearDown);
        }

        // ---- play/stop/openScene ----
        static string Play(string scenePath)
        {
            if (scenePath.Length > 0 && !EditorApplication.isPlaying)
            {
                if (!File.Exists(scenePath))
                    return JObj("error", "scene not found: " + scenePath);
                EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            }
            EditorApplication.isPlaying = true;
            return JObj("ok", true, "requested", true, "isPlaying", EditorApplication.isPlaying,
                        "scene", SceneManager.GetActiveScene().path);
        }

        // Запись/остановка записи сессии в play-mode (hash rec= в плеере не
        // доступен — ставим путь напрямую до /play; Begin() откроет файл сам)
        static string Rec(string action, string path)
        {
            if (action == "start")
            {
                if (path.Length == 0) return JObj("error", "path required");
                VmxRec.RecPath = path;
                VmxRec.ReplayPath = "";
                return JObj("ok", true, "recPath", VmxRec.RecPath, "frames", VmxRec.Frames);
            }
            if (action == "stop")
            {
                int frames = VmxRec.Frames;
                if (VmxRec.Recording) { VmxRec.Shutdown(); VmxRec.RecPath = ""; }
                return JObj("ok", true, "frames", frames, "recPath", VmxRec.RecPath);
            }
            if (action == "status")
                return JObj("ok", true, "recPath", VmxRec.RecPath, "replayPath", VmxRec.ReplayPath,
                            "active", VmxRec.Active, "frames", VmxRec.Frames);
            return JObj("error", "action: start|stop|status");
        }

        static string OpenScene(string path)
        {
            if (path.Length == 0) return JObj("error", "path required");
            if (!File.Exists(path)) return JObj("error", "scene not found: " + path);
            EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            return JObj("ok", true, "scene", SceneManager.GetActiveScene().path);
        }

        // ---- мини-JSON ----
        static Dictionary<string, string> ParseQuery(string query)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(query)) return d;
            foreach (var kv in query.TrimStart('?').Split('&'))
            {
                int i = kv.IndexOf('=');
                if (i <= 0) continue;
                d[Uri.UnescapeDataString(kv.Substring(0, i))] = Uri.UnescapeDataString(kv.Substring(i + 1));
            }
            return d;
        }

        static int ClampInt(Dictionary<string, string> q, string key, int def, int lo, int hi)
        {
            int v = def;
            if (q.ContainsKey(key)) int.TryParse(q[key], out v);
            return Math.Max(lo, Math.Min(hi, v));
        }

        // плоский JSON-объект {"path": "value"} — только строковое поле
        static string JsonObj(string body, string key)
        {
            if (string.IsNullOrEmpty(body)) return "";
            int i = body.IndexOf("\"" + key + "\"");
            if (i < 0) return "";
            i = body.IndexOf(':', i);
            if (i < 0) return "";
            i++;
            while (i < body.Length && char.IsWhiteSpace(body[i])) i++;
            if (i < body.Length && body[i] == '"')
            {
                i++;
                var sb = new StringBuilder();
                while (i < body.Length && body[i] != '"')
                {
                    if (body[i] == '\\' && i + 1 < body.Length) { i++; }
                    sb.Append(body[i]);
                    i++;
                }
                return sb.ToString();
            }
            return "";
        }

        static string JErr(string msg)
        {
            return "{\"error\":\"" + Esc(msg) + "\"}";
        }

        // сборка JSON из пар (ключ, значение): string/bool/double/int
        static string JObj(params object[] kv)
        {
            var sb = new StringBuilder("{");
            for (int i = 0; i + 1 < kv.Length; i += 2)
            {
                if (i > 0) sb.Append(",");
                sb.Append("\"").Append(Esc((string)kv[i])).Append("\":").Append(JVal(kv[i + 1]));
            }
            sb.Append("}");
            return sb.ToString();
        }

        static string JVal(object o)
        {
            if (o is string) return "\"" + Esc((string)o) + "\"";
            if (o is bool) return (bool)o ? "true" : "false";
            if (o is double) return ((double)o).ToString("R", CultureInfo.InvariantCulture);
            if (o is int) return ((int)o).ToString(CultureInfo.InvariantCulture);
            return "\"" + Esc(Convert.ToString(o, CultureInfo.InvariantCulture)) + "\"";
        }

        static string F3(double d)
        {
            return d.ToString("F3", CultureInfo.InvariantCulture);
        }

        static string Esc(string s)
        {
            if (s == null) return "";
            var sb = new StringBuilder(s.Length + 8);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }
    }
}
#endif