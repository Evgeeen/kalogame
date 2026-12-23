// Physics Debug Overlay (ТЗ этапа 2): переключаемая визуальная диагностика
// физики — числовая панель + 3D-векторы поверх сцены.
//
// Показывает: центр масс, проекции якорей колёс на грунт (контактные
// точки), векторы сил шин (продольные/боковые по колёсам), силы подвески
// на раму, вектор скорости, направление курса, крен/тангаж/рыскание,
// ход подвески (линия якорь→грунт), состояние контакта, slip ratio/angle,
// нормальные нагрузки (raw).
//
// Реализация векторов: пул независимых LineRenderer-ов по одному на
// стрелку. Один LineRenderer — связная полилиния с градиентом
// startColor→endColor на всю длину (в этой сборке Unity у него нет
// попунктурных colors/SetColor — CS1061, проверка 22.12), поэтому
// цвет задаётся паре вершин через startColor=endColor.
//
// Включение: hash overlay=1 (билд) / поле VmxTestTrack.overlay (сцена) /
// клавиша F2 в рантайме. Спавн: VmxDebugOverlay.Spawn(cam).
// Кадр-снимки (ScreenCapture) рендерят и оверлей, и панель — годятся для
// покадрового видео тестовых заездов (Tools/vmx-gif + PIL).
using System.Text;
using UnityEngine;

namespace Vmx
{
    public class VmxDebugOverlay : MonoBehaviour
    {
        public static bool Enabled = true;
        static Camera cam;

        // слоты-стрелки: [0] ЦМ→грунт, [1] ход F, [2] ход R, [3] скорость,
        // [4] сила шины F, [5] сила шины R, [6] подвеска F, [7] подвеска R,
        // [8] курс, [9] боковая ось
        const int NSLOT = 10;
        LineRenderer[] lr = new LineRenderer[NSLOT];
        GameObject comGo, cfGo, crGo;
        GUIStyle style;
        const float FORCE_SCALE = 0.0016f;  // Н → м
        const float VEL_SCALE = 0.25f;      // м/с → м

        public static void Spawn(Camera c)
        {
            cam = c;
            GameObject go = new GameObject("physOverlay");
            VmxDebugOverlay o = go.AddComponent<VmxDebugOverlay>();
            o.Build();
        }

        void Build()
        {
            for (int i = 0; i < NSLOT; i++)
            {
                GameObject g = new GameObject("ovl-vec" + i);
                g.transform.SetParent(transform, false);
                LineRenderer l = g.AddComponent<LineRenderer>();
                l.useWorldSpace = true;
                l.positionCount = 2;
                l.startWidth = 0.05f;
                l.endWidth = 0.05f;
                l.material = MakeMat(Color.white);
                lr[i] = l;
            }
            comGo = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            comGo.name = "ovl-com";
            comGo.transform.localScale = Vector3.one * 0.16f;
            Destroy(comGo.GetComponent<SphereCollider>());
            SetColor(comGo, new Color(1f, 0.92f, 0.1f));
            cfGo = MakeMark("ovl-contactF", new Color(1f, 0.25f, 0.25f));
            crGo = MakeMark("ovl-contactR", new Color(0.25f, 1f, 0.35f));
            // fix 22.12: GUI.skin доступен только из OnGUI — в batchmode
            // (BootWorld→Spawn→Build) гет бросал «You can only call GUI
            // functions from inside OnGUI» и валил BOOT. Стиль создаётся
            // лениво в OnGUI
        }

        static GameObject MakeMark(string name, Color col)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            go.name = name;
            go.transform.localScale = Vector3.one * 0.12f;
            Destroy(go.GetComponent<SphereCollider>());
            SetColor(go, col);
            return go;
        }

        static void SetColor(GameObject go, Color col)
        {
            var r = go.GetComponent<MeshRenderer>();
            r.sharedMaterial = MakeMat(col);
        }

        // URP-проект: Standard/Unlit-Color в билде не гарантированы — тот же
        // паттерн, что у VmxParticles (URP Unlit с фолбэком), _BaseColor +
        // legacy _Color на случай built-in рендера
        static Material MakeMat(Color col)
        {
            Shader sh = Shader.Find("Universal Render Pipeline/Unlit");
            if (sh == null) sh = Shader.Find("Unlit/Color");
            Material m = new Material(sh);
            m.color = col;
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", col);
            return m;
        }

        void Update()
        {
            if (Input.GetKeyDown(KeyCode.F2)) Enabled = !Enabled;
        }

        // стрелка i: a→b цветом col
        void Arrow(int i, Vector3 a, Vector3 b, Color col)
        {
            LineRenderer l = lr[i];
            l.SetPosition(0, a);
            l.SetPosition(1, b);
            l.startColor = col;
            l.endColor = col;
            l.enabled = true;
        }

        void LateUpdate()
        {
            VmxVehicle v = VmxVehicle.Inst;
            if (v == null || v.rb == null || cam == null) return;
            bool on = Enabled;
            comGo.SetActive(on);
            cfGo.SetActive(on);
            crGo.SetActive(on);
            for (int i = 0; i < NSLOT; i++) lr[i].enabled = on;
            guiOn = on;
            if (!on) return;

            Rigidbody rb = v.rb;
            Vector3 pos = rb.position, up = rb.transform.up, fwd = rb.transform.forward,
                    right = rb.transform.right;
            Vector3 comW = rb.transform.TransformPoint(rb.centerOfMass);
            double wbase = VmxConfig.Cur.wbase;
            Vector3 aF = pos + fwd * (float)wbase, aR = pos - fwd * (float)wbase;
            // проекция якорей на грунт (World.HAt — та же билинейная
            // поверхность, что у коллайдера): контактные точки
            Vector3 cF = new Vector3(aF.x, (float)World.HAt(aF.x, aF.z), aF.z);
            Vector3 cR = new Vector3(aR.x, (float)World.HAt(aR.x, aR.z), aR.z);
            comGo.transform.position = comW;
            cfGo.transform.position = cF;
            crGo.transform.position = cR;

            // 0. ЦМ → грунт (вертикаль)
            Arrow(0, comW, new Vector3(comW.x, Mathf.Max(cF.y, cR.y), comW.z),
                  new Color(1f, 0.92f, 0.1f));
            // 1/2. ход подвески: якорь→контакт (F красный, R зелёный)
            Arrow(1, aF, cF, new Color(1f, 0.4f, 0.4f));
            Arrow(2, aR, cR, new Color(0.4f, 1f, 0.5f));
            // 3. вектор скорости (зелёный)
            Arrow(3, pos, pos + rb.linearVelocity * VEL_SCALE, new Color(0.2f, 1f, 0.2f));
            // 4/5. силы шин в контактах: Fx вдоль fwd, Fy вдоль right (Н)
            Arrow(4, cF, cF + fwd * (float)(v.dbgTFxl * FORCE_SCALE) + right * (float)(v.dbgTFyl * FORCE_SCALE),
                  new Color(1f, 0.6f, 0.6f));
            Arrow(5, cR, cR + fwd * (float)(v.dbgTFxr * FORCE_SCALE) + right * (float)(v.dbgTFyr * FORCE_SCALE),
                  new Color(1f, 0.8f, 0.3f));
            // 6/7. силы подвески на раму (жёлтые), из якорей вдоль up
            Arrow(6, aF, aF + up * (float)(v.dbgSuspFF * FORCE_SCALE * 0.3f), new Color(1f, 1f, 0.3f));
            Arrow(7, aR, aR + up * (float)(v.dbgSuspRF * FORCE_SCALE * 0.3f), new Color(1f, 1f, 0.3f));
            // 8. курс (белый) и 9. боковая ось (фиолетовый) из ЦМ
            Arrow(8, comW, comW + fwd * 2.2f, Color.white);
            Arrow(9, comW, comW + right * 1.2f, new Color(0.8f, 0.4f, 1f));
        }

        bool guiOn;

        void OnGUI()
        {
            if (!guiOn || !Enabled) return;
            // ленивое создание стиля: GUI.skin доступен только здесь
            // (Build вызывается из BootWorld вне OnGUI — fix 22.12)
            if (style == null)
                style = new GUIStyle(GUI.skin.label)
                {
                    fontSize = 15,
                    richText = false,
                    normal = { textColor = Color.white }
                };
            VmxVehicle v = VmxVehicle.Inst;
            if (v == null) return;
            Bike b = Sim.bike;
            StringBuilder sb = new StringBuilder(512);
            sb.Append("PHYS OVERLAY (F2 — вкл/выкл)\n");
            sb.Append("v=" + b.speed.ToString("F2") + " м/с (" + (b.speed * 3.6).ToString("F0") + " км/ч)  " +
                      "gear=" + ((int)v.dbgGear).ToString() + " rpm=" + v.dbgRpm.ToString("F0") + "\n");
            sb.Append("вход: gas=" + (Sim.CurGas() ? 1 : 0) + " brk=" + (Sim.CurBrake() ? 1 : 0) +
                      " steer=" + Sim.CurSteer().ToString("F2") + " lean=" + Sim.CurLean().ToString("F2") + "\n");
            sb.Append("крен=" + v.dbgRoll.ToString("F1") + "° тангаж=" + v.dbgPitch.ToString("F1") +
                      "° рыскание=" + (b.yaw * 57.2958).ToString("F0") + "° ωy=" + v.rb.angularVelocity.y.ToString("F2") + "\n");
            sb.Append("контакт: grnd=" + (v.dbgGrounded ? 1 : 0) +
                      " F=" + (VmxVehicle.whF.contact ? 1 : 0) + " R=" + (VmxVehicle.whR.contact ? 1 : 0) +
                      " air=" + (b.air ? 1 : 0) + "\n");
            sb.Append("slip: F=" + VmxVehicle.whF.s.ToString("F2") + " R=" + VmxVehicle.whR.s.ToString("F2") +
                      " α: F=" + v.dbgAlphaF.ToString("F2") + " R=" + v.dbgAlphaR.ToString("F2") + "\n");
            sb.Append("нагрузка raw: F=" + b.loadFraw.ToString("F2") + " R=" + b.loadRraw.ToString("F2") +
                      " подвеска: ход=" + v.dbgTravelF.ToString("F2") + "/" + v.dbgTravelR.ToString("F2") +
                      " ṡ=" + SuspensionSystem.front.dampVel.ToString("F2") + "/" + SuspensionSystem.rear.dampVel.ToString("F2") + "\n");
            sb.Append("силы: long=" + v.dbgLongF.ToString("F0") + " Н подв=" +
                      v.dbgSuspFF.ToString("F0") + "/" + v.dbgSuspRF.ToString("F0") + " Н");
            if (VmxTestController.Running)
                sb.Append("  [test=" + VmxTestController.N + " t=" + VmxTestController.TestT.ToString("F1") + " с]");
            Rect r = new Rect(10, 10, 620, 150);
            GUI.Box(r, "");
            GUI.Label(new Rect(r.x + 8, r.y + 6, r.width - 16, r.height - 12), sb.ToString(), style);
        }
    }
}
