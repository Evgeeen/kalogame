// Б2: частицы — пыль/роост из-под колеса, брызги при въезде в воду и на
// скорости по ней, радиальный всплеск при приземлении, дым при краше.
// CPU-симуляция в динамическом меше billboard-квадов (камера-фейсинг),
// текстура — процедурный радиальный блоб 64×64 (ассетов нет, WebGL не ломает).
// Лимиты: desktop 500, lite 150 (VmxQuality). Вызовы — из VmxVehicle.FixedUpdate
// (точки контакта лучей подвески уже там), Update/Init — из VmxGame.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Vmx
{
    public static class VmxParticles
    {
        class P
        {
            public Vector3 pos, vel;
            public float life, life0, size0, size1, grav, drag, spin;
            public Color col;
        }

        static readonly List<P> ps = new List<P>();
        static GameObject go;
        static Mesh mesh;
        static int limit = 500;
        // буферы меша — выделены один раз на лимит и живут: без покадровых
        // new/Array.Resize и пересборки вершинных буферов (ревью 20.12: было
        // ~5–10 МБ/с мусора и до 4 пересозданий буферов за кадр, плюс 4
        // пустых присвоения каждый кадр без частиц). Индексный буфер и uv
        // постоянные; мёртвые квады — вырожденные (вершины в нуле)
        static Vector3[] vv; static Color[] cc; static Vector2[] uu; static int[] tris;
        static int filled;   // сколько вершин занято живыми квадами
        static int rnd = 12345;

        // тинты пыли по классу покрытия (порядок World.SURF_NAME)
        static readonly Color[] DUST = {
            new Color(0.42f, 0.40f, 0.26f),  // трава
            new Color(0.72f, 0.65f, 0.48f),  // песок
            new Color(0.48f, 0.46f, 0.44f),  // камень
            new Color(0.32f, 0.26f, 0.19f),  // грязь
            new Color(0.52f, 0.43f, 0.33f),  // грунт
            new Color(0.55f, 0.70f, 0.78f),  // вода
            new Color(0.88f, 0.91f, 0.96f),  // снег
        };
        static readonly Color SPLASH = new Color(0.62f, 0.78f, 0.86f);
        static readonly Color SMOKE = new Color(0.30f, 0.29f, 0.28f);

        // таймеры эмиссии (статические: состояние «как часто», не в Bike)
        static double roostT, splashT, smokeT;
        static bool prevInWater;

        static float Rnd()
        {
            rnd = rnd * 1103515245 + 12345;
            return ((uint)(rnd >> 8) % 10000) / 10000f;
        }

        public static void Init()
        {
            limit = VmxQuality.Lite ? 150 : 500;
            go = new GameObject("particles");
            mesh = new Mesh { name = "particles" };
            mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            Shader ps = Shader.Find("Vmx/Particle");
            Material mat = new Material(ps != null ? ps : Shader.Find("Universal Render Pipeline/Unlit"));
            mat.mainTexture = MakeBlob();
            mat.renderQueue = 3000;
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.sortingOrder = 5;
            Debug.Log("VMX PARTICLES init limit=" + limit);
            vv = new Vector3[limit * 4]; cc = new Color[limit * 4];
            uu = new Vector2[limit * 4]; tris = new int[limit * 6];
            for (int i = 0; i < limit; i++)
            {
                int k4 = i * 4, t6 = i * 6;
                uu[k4] = new Vector2(0, 0); uu[k4 + 1] = new Vector2(1, 0);
                uu[k4 + 2] = new Vector2(1, 1); uu[k4 + 3] = new Vector2(0, 1);
                tris[t6] = k4; tris[t6 + 1] = k4 + 1; tris[t6 + 2] = k4 + 2;
                tris[t6 + 3] = k4; tris[t6 + 4] = k4 + 2; tris[t6 + 5] = k4 + 3;
            }
            mesh.vertices = vv;
            mesh.colors = cc;
            mesh.uv = uu;
            mesh.triangles = tris;
            mesh.MarkDynamic();
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 0.02f);
        }

        // радиальный блоб с мягким краем: альфа-падение без ступеней
        static Texture2D MakeBlob()
        {
            int n = 64;
            // mip-цепочка: капли сжимаются до 0.04–0.05 м, без мипов 64-пиксельный
            // блоб на паре пикселей алиасит и мерцает
            Texture2D t = new Texture2D(n, n, TextureFormat.RGBA32, true, true);
            Color[] cols = new Color[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float dx = (x + 0.5f) / n * 2 - 1, dy = (y + 0.5f) / n * 2 - 1;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    float a = 1f - Mathf.SmoothStep(0.25f, 1.0f, d);
                    cols[y * n + x] = new Color(1, 1, 1, a * a);
                }
            t.SetPixels(cols);
            t.Apply(true, true);
            t.wrapMode = TextureWrapMode.Clamp;
            return t;
        }

        static void Add(Vector3 pos, Vector3 vel, float life, float s0, float s1,
                        float grav, float drag, Color col)
        {
            if (ps.Count >= limit) ps.RemoveAt(0);
            ps.Add(new P {
                pos = pos, vel = vel, life = life, life0 = life,
                size0 = s0, size1 = s1, grav = grav, drag = drag,
                col = col, spin = Rnd() * 6.28f
            });
        }

        // Пыль из-под колеса (этап 5а — реальные величины, не только скорость):
        //   • частота выброса ∝ скорость выброса грунта в пятне контакта
        //     slipV = |κ|·|v| (пробуксовка κ — WheelState.kappa, этап 3а) и
        //     нагрузка Fz (loadN — чем тяжелее колесо прижато, тем больше
        //     грунта вытесняется);
        //   • скорость вылета ∝ окружной скорости колеса ω·r и slipV;
        //   • цвет: класс покрытия (surf — World.SurfaceIdx из VmxVehicle)
        //     затемняется влажностью TerrainWetness.WetAt в точке контакта —
        //     мокрый грунт даёт тёмную тяжёлую грязь, сухой — лёгкую пыль
        //     ( grav/drag/размер — по влажности);
        // Состояние колёс читается напрямую из статики VmxVehicle (сборка Game
        // ссылается на Physics); эмиттер — колесо в контакте (hook передаёт
        // точку gR?hr:hf; заднее приоритетно — роост из-под него)
        public static void RoostStep(bool on, Vector3 pt, Vector3 fwd, double spd,
                                     int surf, double slip, double dt)
        {
            roostT -= dt;
            if (!on || roostT > 0) return;
            WheelState wr = VmxVehicle.whR, wf = VmxVehicle.whF;
            double kap = 0, fz = 0, wR = 0;
            if (wr.contact) { kap = Math.Abs(wr.kappa); fz = wr.loadN; wR = Math.Abs(wr.w); }
            else if (wf.contact) { kap = Math.Abs(wf.kappa); fz = wf.loadN; wR = Math.Abs(wf.w); }
            double slipV = kap * Math.Max(Math.Abs(spd), 1.0);   // м/с, скольжение в пятне
            double loadF = M.Clamp(fz / 700.0, 0, 1.5);          // 700 Н ≈ полная статика на колесо
            double wsurf = wR * 0.35;                             // окружная скорость колеса, м/с
            // интервал выброса: база (пыльный след на скорости) + компонент
            // пробуксовки и нагрузки; ≥ 0.02 с (100 Гц физшаг — не гуще больше)
            double rate = 0.045 + 0.02 * slipV * (0.4 + 0.6 * loadF)
                        + 0.10 * (1 - M.Clamp(Math.Abs(spd) / 14, 0, 1)) * (slipV < 0.3 ? 1 : 0);
            roostT = rate < 0.02 ? 0.02 : rate;
            // гейт: медленная езда без пробуксовки — пыли нет
            if (Math.Abs(spd) < 1.5 && slip < 0.08) return;
            int n = 1 + (int)M.Clamp(slipV * loadF * 0.8, 0, 3);
            double wet = TerrainWetness.WetAt(pt.x, pt.z);        // 0..1
            Color c = DUST[surf < 0 || surf > 6 ? 4 : surf];
            // мокрый грунт: роост темнеет и тяжелеет (грязь); сухой: светлая пыль
            c = Color.Lerp(c, c * 0.45f, (float)wet);
            c = Color.Lerp(c, Color.white, (float)(Rnd() * 0.15 * (1 - wet)));
            float grav = (float)(1.6 + 2.8 * wet);
            float drag = (float)(1.8 + 1.6 * wet);
            float life = (float)(0.55 + Rnd() * 0.5 - 0.25 * wet);
            float s0 = (float)(0.18 + 0.10 * wet);
            for (int i = 0; i < n; i++)
            {
                // вылет назад и вверх: скорость ∝ поступательной, скольжению
                // и окружной скорости колеса (пробуксовка выбрасывает дальше)
                Vector3 v = -fwd * (float)(0.18 * spd + 0.55 * slipV + 0.06 * wsurf + Rnd() * 0.8)
                          + Vector3.up * (float)(0.7 + Rnd() * 1.1 + 0.12 * slipV)
                          + new Vector3((float)(Rnd() - 0.5), 0, (float)(Rnd() - 0.5)) * 0.7f;
                Add(pt + Vector3.up * 0.08f, v, life, s0,
                    0.55f + (float)slip * 0.5f + 0.25f * (float)wet, grav, drag, c);
            }
        }

        // брызги: вспышка при переходе над/под воду + мелкая крапинка на
        // скорости по воде
        public static void SplashStep(bool inWater, Vector3 pt, double spd, double dt)
        {
            if (inWater && !prevInWater && Math.Abs(spd) > 2)
            {
                for (int i = 0; i < 14; i++)
                {
                    float a = Rnd() * 6.28f;
                    Vector3 v = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)) * (1.2f + Rnd() * 1.6f)
                              + Vector3.up * (1.6f + Rnd() * 1.8f);
                    Add(pt + Vector3.up * 0.05f, v, 0.5f + Rnd() * 0.4f,
                        0.10f + Rnd() * 0.10f, 0.05f, 6.5f, 0.4f, SPLASH);
                }
            }
            splashT -= dt;
            if (inWater && Math.Abs(spd) > 3 && splashT <= 0)
            {
                splashT = 0.09;
                for (int i = 0; i < 2; i++)
                {
                    Vector3 v = -new Vector3((float)System.Math.Sin(Sim.bike.yaw), 0,
                                             (float)System.Math.Cos(Sim.bike.yaw)) * (float)(spd * 0.25)
                              + Vector3.up * (0.9f + Rnd() * 1.2f)
                              + new Vector3((float)(Rnd() - 0.5), 0, (float)(Rnd() - 0.5)) * 0.8f;
                    Add(pt + Vector3.up * 0.05f, v, 0.35f + Rnd() * 0.3f,
                        0.08f + Rnd() * 0.08f, 0.04f, 6.0f, 0.4f, SPLASH);
                }
            }
            prevInWater = inWater;
        }

        // радиальный всплеск при приземлении: кольцо в плоскости, ∝ impact
        public static void Burst(Vector3 pt, double impact, int surf)
        {
            if (impact <= 3.5) return;
            int n = (int)M.Clamp(impact * 2.2, 8, 18);
            Color c = DUST[surf < 0 || surf > 6 ? 4 : surf];
            for (int i = 0; i < n; i++)
            {
                float a = i / (float)n * 6.283f + Rnd() * 0.4f;
                float s = (float)(1.5 + impact * 0.25) * (0.7f + Rnd() * 0.6f);
                Vector3 v = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)) * s
                          + Vector3.up * (0.8f + Rnd() * 1.2f);
                Add(pt + Vector3.up * 0.06f, v, 0.5f + Rnd() * 0.5f,
                    0.16f, 0.5f + (float)impact * 0.03f, 2.2f, 1.2f, c);
            }
        }

        // дым краша: клубы над байком, пока лежит
        public static void SmokeStep(bool crashing, Vector3 pt, double dt)
        {
            smokeT -= dt;
            if (!crashing || smokeT > 0) return;
            smokeT = 0.12;
            Color c = Color.Lerp(SMOKE, Color.black, (float)(Rnd() * 0.4));
            Add(pt + Vector3.up * 0.5f + new Vector3((float)(Rnd() - 0.5) * 0.4f, 0,
                (float)(Rnd() - 0.5) * 0.4f),
                new Vector3((float)(Rnd() - 0.5) * 0.5f, 0.8f + Rnd() * 0.6f,
                            (float)(Rnd() - 0.5) * 0.5f),
                1.1f + Rnd() * 0.7f, 0.35f, 1.3f, -0.25f, 1.0f, c);
        }

        // интеграция + сборка billboard-меша (вызов из VmxGame.Update)
        public static void Update(float dt, Camera cam)
        {
            if (go == null || cam == null || vv == null) return;
            Vector3 right = cam.transform.right, up = cam.transform.up;
            int n = ps.Count;
            int k = 0;
            // точные границы живых частиц: прежний бокс «центр масс ± (макс.
            // размер + 1 м)» на скорости целиком уходил за камеру (роост живёт
            // до секунды — средняя точка в 0.5·v м позади байка), и весь меш
            // отсекался — пыль на скорости исчезала (ревью 20.12)
            Vector3 bmin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue), bmax = -bmin;
            for (int i = n - 1; i >= 0; i--)
            {
                P p = ps[i];
                p.life -= dt;
                if (p.life <= 0) { ps.RemoveAt(i); continue; }
                p.vel.y -= p.grav * dt;
                p.vel *= Mathf.Max(0, 1 - p.drag * dt);
                p.pos += p.vel * dt;
                float age = 1 - p.life / p.life0;
                float s = Mathf.Lerp(p.size0, p.size1, age);
                float a = p.col.a * (p.life / p.life0) * Mathf.Min(1, age * 8 + 0.25f);
                float hs = s * 0.5f;
                vv[k] = p.pos - right * hs - up * hs;
                vv[k + 1] = p.pos + right * hs - up * hs;
                vv[k + 2] = p.pos + right * hs + up * hs;
                vv[k + 3] = p.pos - right * hs + up * hs;
                Color pc = new Color(p.col.r, p.col.g, p.col.b, a);
                cc[k] = pc; cc[k + 1] = pc; cc[k + 2] = pc; cc[k + 3] = pc;
                Vector3 ex = new Vector3(hs + 0.25f, hs + 0.25f, hs + 0.25f);
                bmin = Vector3.Min(bmin, p.pos - ex);
                bmax = Vector3.Max(bmax, p.pos + ex);
                k += 4;
            }
            if (k > 0)
            {
                if (k < filled) { Array.Clear(vv, k, limit * 4 - k); Array.Clear(cc, k, limit * 4 - k); }
                filled = k;
                mesh.vertices = vv;
                mesh.colors = cc;
                mesh.bounds = new Bounds((bmin + bmax) * 0.5f, bmax - bmin);
            }
            else if (filled > 0)
            {
                Array.Clear(vv, 0, limit * 4);
                Array.Clear(cc, 0, limit * 4);
                filled = 0;
                mesh.vertices = vv;
                mesh.colors = cc;
                mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 0.02f);
            }
        }
    }
}
