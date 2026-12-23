// Порт воксельного билдера и чанков из voxel-mx.html: MB -> Unity Mesh,
// чанки с LOD, пропсы, постройки, вода, визуал байка и райдера.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Vmx
{
    // Prop/PropHash перенесены в Vmx.Physics (Physics/VmxProps.cs, этап 2):
    // их читает Sim (краши о пропы) — иначе цикл сборок Game ↔ Physics.

    public class MB
    {
        public List<Vector3> p = new List<Vector3>();
        public List<Vector3> n = new List<Vector3>();
        public List<Color> c = new List<Color>();

        // Вся геометрия кладётся тройками вершин (по треугольнику) — как TriPush;
        // развёртка тривиальная (i, i+1, i+2) на каждую тройку.
        public void Box(double x, double y, double z, double sx, double sy, double sz, Color col)
        {
            double x0 = x - sx / 2, x1 = x + sx / 2, y0 = y - sy / 2, y1 = y + sy / 2, z0 = z - sz / 2, z1 = z + sz / 2;
            Quad(new Vector3((float)x0, (float)y0, (float)z1), new Vector3((float)x1, (float)y0, (float)z1),
                 new Vector3((float)x1, (float)y1, (float)z1), new Vector3((float)x0, (float)y1, (float)z1), 0, 0, 1, col);
            Quad(new Vector3((float)x1, (float)y0, (float)z0), new Vector3((float)x0, (float)y0, (float)z0),
                 new Vector3((float)x0, (float)y1, (float)z0), new Vector3((float)x1, (float)y1, (float)z0), 0, 0, -1, col);
            Quad(new Vector3((float)x1, (float)y0, (float)z1), new Vector3((float)x1, (float)y0, (float)z0),
                 new Vector3((float)x1, (float)y1, (float)z0), new Vector3((float)x1, (float)y1, (float)z1), 1, 0, 0, col);
            Quad(new Vector3((float)x0, (float)y0, (float)z0), new Vector3((float)x0, (float)y0, (float)z1),
                 new Vector3((float)x0, (float)y1, (float)z1), new Vector3((float)x0, (float)y1, (float)z0), -1, 0, 0, col);
            Quad(new Vector3((float)x0, (float)y1, (float)z1), new Vector3((float)x1, (float)y1, (float)z1),
                 new Vector3((float)x1, (float)y1, (float)z0), new Vector3((float)x0, (float)y1, (float)z0), 0, 1, 0, col);
            Quad(new Vector3((float)x0, (float)y0, (float)z0), new Vector3((float)x1, (float)y0, (float)z0),
                 new Vector3((float)x1, (float)y0, (float)z1), new Vector3((float)x0, (float)y0, (float)z1), 0, -1, 0, col);
        }
        // Ориентированный бокс: центр и три полуоси (ортогональные, любой
        // ориентации). Тот же воксельный стиль, что и Box, — нужен для
        // детализации мопеда: колёсные кольца, вилка, выхлоп, цепи.
        public void BoxA(Vector3 c, Vector3 hx, Vector3 hy, Vector3 hz, Color col)
        {
            Vector3 ux = hx.normalized, uy = hy.normalized, uz = hz.normalized;
            float lx = hx.magnitude, ly = hy.magnitude, lz = hz.magnitude;
            Vector3[] v = new Vector3[8];
            for (int i = 0; i < 8; i++)
                v[i] = c + ux * ((i & 1) == 0 ? -lx : lx) + uy * ((i & 2) == 0 ? -ly : ly) + uz * ((i & 4) == 0 ? -lz : lz);
            Quad(v[4], v[5], v[7], v[6], uz.x, uz.y, uz.z, col);
            Quad(v[1], v[0], v[2], v[3], -uz.x, -uz.y, -uz.z, col);
            Quad(v[5], v[1], v[3], v[7], ux.x, ux.y, ux.z, col);
            Quad(v[0], v[4], v[6], v[2], -ux.x, -ux.y, -ux.z, col);
            Quad(v[6], v[7], v[3], v[2], uy.x, uy.y, uy.z, col);
            Quad(v[0], v[1], v[5], v[4], -uy.x, -uy.y, -uy.z, col);
        }
        // Труба между двумя точками: квадрат сечением 2*half (воксельно)
        public void Tube(Vector3 a, Vector3 b, double half, Color col)
        {
            Vector3 d = b - a;
            float L = d.magnitude;
            if (L < 1e-5f) return;
            Vector3 uz = d / L;
            Vector3 up = Math.Abs(uz.y) > 0.9f ? Vector3.right : Vector3.up;
            Vector3 ux = Vector3.Cross(up, uz).normalized;
            Vector3 uy = Vector3.Cross(uz, ux);
            BoxA((a + b) * 0.5f, ux * (float)half, uy * (float)half, uz * (L * 0.5f), col);
        }
        void Quad(Vector3 a, Vector3 b, Vector3 c2, Vector3 d, double nx, double ny, double nz, Color col)
        {
            Vector3 nn = new Vector3((float)nx, (float)ny, (float)nz);
            // на каждый треугольник — 3 вершины и 3 нормали/цвета (иначе
            // Mesh.normals/colors короче vertices и Unity ругается out of bounds)
            p.Add(a); p.Add(b); p.Add(c2); n.Add(nn); n.Add(nn); n.Add(nn); c.Add(col); c.Add(col); c.Add(col);
            p.Add(a); p.Add(c2); p.Add(d); n.Add(nn); n.Add(nn); n.Add(nn); c.Add(col); c.Add(col); c.Add(col);
        }
        public Mesh ToMesh()
        {
            Mesh mesh = new Mesh();
            int tv = p.Count;
            int[] tris = new int[tv];
            for (int i = 0; i < tv; i++) tris[i] = i;
            mesh.vertices = p.ToArray();
            mesh.normals = n.ToArray();
            mesh.colors = c.ToArray();
            // чанк cc=1 — 98k+ вершин: 32-битные индексы задаём ДО triangles,
            // иначе присваивание triangles перезаписывает формат и чанк пустеет
            mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.triangles = tris;
            mesh.RecalculateBounds();
            return mesh;
        }
    }

    public static class MeshUtil
    {
        public static void TriPush(MB M, Vector3 a, Vector3 b, Vector3 c, Color col)
        {
            Vector3 u = b - a, v = c - a;
            Vector3 nn = Vector3.Cross(u, v);
            double L = nn.magnitude; if (L == 0) L = 1;
            nn /= (float)L;
            if (nn.y < 0)
            {
                Vector3 t = b; b = c; c = t;
                nn = -nn;
            }
            M.p.Add(a); M.p.Add(b); M.p.Add(c);
            M.n.Add(nn); M.n.Add(nn); M.n.Add(nn);
            M.c.Add(col); M.c.Add(col); M.c.Add(col);
        }
        public static Color Col(double r, double g, double b) { return new Color((float)r, (float)g, (float)b); }
    }

    // PropHash — в Vmx.Physics (Physics/VmxProps.cs), см. выше.

    public static class Structures
    {
        public static void Build(Transform root, Material mat, PropHash props)
        {
            MB M = new MB();
            // маяк — с боков от осевой
            TrackFrame ltf = World.TrackFrame2(World.LIGHT.x, World.LIGHT.z);
            double LX = World.LIGHT.x - ltf.dirZ * 7, LZ = World.LIGHT.z + ltf.dirX * 7;
            double gy = World.HAt(LX, LZ);
            M.Box(LX, gy + 6, LZ, 3, 12, 3, MeshUtil.Col(0.92, 0.92, 0.94));
            M.Box(LX, gy + 3, LZ, 3.6, 2, 3.6, MeshUtil.Col(0.80, 0.20, 0.18));
            M.Box(LX, gy + 12.8, LZ, 3.4, 1.6, 3.4, MeshUtil.Col(0.20, 0.20, 0.22));
            M.Box(LX, gy + 14.2, LZ, 2, 1.2, 2, MeshUtil.Col(1.00, 0.85, 0.30));
            props.Add(LX, LZ, 2.2);
            PtH[] TOWERS = {
                new PtH(World.PASS.x + 8, World.PASS.z + 6),
                new PtH(World.FLAGC.x + 7, World.FLAGC.z + 5),
                new PtH(World.PEAK.x + 8, World.PEAK.z + 6)
            };
            for (int i = 0; i < TOWERS.Length; i++)
            {
                PtH t = TOWERS[i];
                double ty = World.HAt(t.x, t.z);
                M.Box(t.x, ty + 3, t.z, 0.5, 6, 0.5, MeshUtil.Col(0.45, 0.32, 0.20));
                M.Box(t.x, ty + 6.4, t.z, 2.2, 0.4, 2.2, MeshUtil.Col(0.50, 0.36, 0.22));
                M.Box(t.x, ty + 7.4, t.z, 2.4, 1.6, 2.4, MeshUtil.Col(0.55, 0.40, 0.25));
                props.Add(t.x, t.z, 0.8);
            }
            for (int i = 0; i < World.FLAGS.Count; i++)
            {
                PtH f = World.FLAGS[i];
                double fy = World.HAt(f.x, f.z);
                M.Box(f.x, fy + 1.6, f.z, 0.15, 3.2, 0.15, MeshUtil.Col(0.70, 0.70, 0.72));
                M.Box(f.x + 0.55, fy + 2.8, f.z, 1.1, 0.7, 0.08, MeshUtil.Col(0.90, 0.30, 0.20));
            }
            double wy = World.HAt(World.WBENCH.x, World.WBENCH.z);
            M.Box(World.WBENCH.x, wy + 1.1, World.WBENCH.z, 2.6, 0.3, 1.6, MeshUtil.Col(0.60, 0.45, 0.30));
            M.Box(World.WBENCH.x, wy + 0.55, World.WBENCH.z, 0.3, 1.1, 0.3, MeshUtil.Col(0.40, 0.30, 0.22));
            M.Box(World.WBENCH.x + 1.5, wy + 1.7, World.WBENCH.z, 0.15, 1.6, 0.15, MeshUtil.Col(0.50, 0.50, 0.52));
            M.Box(World.WBENCH.x, wy + 2.5, World.WBENCH.z, 3.4, 0.25, 2.4, MeshUtil.Col(0.85, 0.55, 0.20));
            props.Add(World.WBENCH.x, World.WBENCH.z, 1.4);
            GameObject go = new GameObject("structures");
            go.transform.SetParent(root, false);
            go.AddComponent<MeshFilter>().sharedMesh = M.ToMesh();
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
        }

        // материал воды для VmxGame: зеркальная камера подписывает на него
        // _ReflTex (desktop-пресет); null на lite
        public static Material WaterMat;

        public static GameObject BuildWater()
        {
            GameObject go = new GameObject("water");
            // слой 30 «water»: камера отражения её не рендерит (иначе вода
            // отразилась бы сама в себе); основная камера видит все слои
            go.layer = 30;
            // Б3: вода — генерируемая сетка 192² (квад 13.5 м). Зыбь и пена
            // считаются на пиксель в Vmx/Water (волны 7 м короче шага сетки —
            // вершинное смещение дробило воду на плоские треугольники)
            go.AddComponent<MeshFilter>().sharedMesh = BuildWaterMesh();
            go.AddComponent<MeshRenderer>();
            go.transform.position = new Vector3(0, (float)World.SEA, 0);
            // «реалистичнее»: прозрачная вода с френелем/бликом/пеной у
            // берега (Vmx/Water, Resources). Lite-пресет и отсутствие
            // шейдера в билде — старый непрозрачный путь без изменений
            Shader ws = Shader.Find("Vmx/Water");
            Material m;
            if (VmxQuality.WaterFx && ws != null)
            {
                m = new Material(ws);
                // тот же оттенок что и класс WATER террейна (World.COL[5])
                m.SetColor("_WaterColor", new Color(0.10f, 0.27f, 0.40f, 1f));
                m.SetColor("_SkyColor", new Color(0.605f, 0.675f, 0.762f, 1f));
                m.SetColor("_SunColor", new Color(1f, 0.90f, 0.78f, 1f));
                // пена у берега — по карте высот террейна (не depth-текстуре
                // камеры: её сэмпл на прозрачном проходе давал мусор и пена
                // покрывала всю гладь, сборка 141)
                m.SetTexture("_WaterHeight", BuildHeightTex());
                WaterMat = m;
            }
            else
            {
                m = VmxMaterial();
                // шейдер Vmx/VertexLit непрозрачный: альфа вершины на экран не
                // идёт, вода всегда плотная — задаём только цвет через _BaseColor
                // (material.color ищет _Color, которого в шейдере нет)
                m.SetColor("_BaseColor", new Color(0.10f, 0.27f, 0.40f, 1f));
            }
            go.GetComponent<Renderer>().sharedMaterial = m;
            return go;
        }

        // сетка воды Б3: 192×192 квадов по 13.5 м (2600 м по стороне),
        // вершины в локальных координатах вокруг нуля — GameObject стоит
        // на y=SEA. Нормали считает шейдер (аналитически по волнам), меш
        // всегда плоский
        static Mesh BuildWaterMesh()
        {
            const int n = 192;
            double half = 1300.0, step = 2 * half / n;
            int nv = (n + 1) * (n + 1);
            Vector3[] vs = new Vector3[nv];
            for (int j = 0; j <= n; j++)
                for (int i = 0; i <= n; i++)
                    vs[j * (n + 1) + i] =
                        new Vector3((float)(-half + i * step), 0f, (float)(-half + j * step));
            int[] tris = new int[n * n * 6];
            int t = 0;
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    int a = j * (n + 1) + i, b = a + 1, c = a + n + 1, d = c + 1;
                    tris[t++] = a; tris[t++] = c; tris[t++] = b;
                    tris[t++] = b; tris[t++] = c; tris[t++] = d;
                }
            Mesh m = new Mesh { name = "water" };
            m.vertices = vs;
            m.triangles = tris;
            m.RecalculateBounds();
            return m;
        }

        // Карта высот для пены воды: World.HG → RFloat 1025². Пиксель (ix,iz)
        // держит высоту мира (ix*CELL-HALF, iz*CELL-HALF) — та же сетка, что
        // и у террейна; шейдер Vmx/Water сэмплирует её по мировым XZ
        static Texture2D BuildHeightTex()
        {
            int n = World.N;
            Texture2D t = new Texture2D(n, n, TextureFormat.RFloat, false, true);
            t.wrapMode = TextureWrapMode.Clamp;
            Color[] cols = new Color[n * n];
            for (int i = 0; i < n * n; i++)
            {
                float h = World.HG[i];
                cols[i] = new Color(h, h, h, 1f);
            }
            t.SetPixels(cols);
            t.Apply(false, true);
            return t;
        }

        // Standard-шейдер в билде не гарантирован (Shader.Find вернёт null,
        // если на него нет ссылок), поэтому грузим материал-ассет,
        // который EnsureScene кладёт в Resources
        public static Material VmxMaterial()
        {
            Material src = Resources.Load<Material>("VmxMat");
            // проект на URP: шейдера Standard здесь нет, запас — URP Lit
            if (src != null) return new Material(src);
            return new Material(Shader.Find("Universal Render Pipeline/Lit"));
        }

        // fix 23.12 (мир белый): в билде точечный Resources.Load("vmtex2/dirt")
        // возвращает null, хотя LoadAll("vmtex2") видит все 10 текстур и их
        // имена ровно dirt/grass/... (замер DIAG TEX: dirt=False
        // allVmtex2=10 names=dirt,dirt_n,grass,...). Индекс ресурсов билда
        // не отдаёт asset по пути — раздаём через LoadAll по имени.
        // Общий для chunk-материала мира и лабораторной земли (VmxLab):
        // URP Lit без текстур и без вершинных цветов рендерил полигон
        // белым («всё как снег»).
        public static void ApplyVmtex(Material m)
        {
            if (m == null) return;
            var vt = new System.Collections.Generic.Dictionary<string, Texture2D>();
            foreach (var t in Resources.LoadAll<Texture2D>("vmtex2"))
                if (t != null) vt[t.name] = t;
            System.Func<string, Texture2D> tex = n =>
            {
                Texture2D x;
                return vt.TryGetValue(n, out x) ? x : null;
            };
            m.SetTexture("_DirtTex", tex("dirt"));
            m.SetTexture("_GrassTex", tex("grass"));
            m.SetTexture("_RockTex", tex("rock"));
            m.SetTexture("_SandTex", tex("sand"));
            m.SetTexture("_SnowTex", tex("snow"));
            m.SetTexture("_DirtN", tex("dirt_n"));
            m.SetTexture("_GrassN", tex("grass_n"));
            m.SetTexture("_RockN", tex("rock_n"));
            m.SetTexture("_SandN", tex("sand_n"));
            m.SetTexture("_SnowN", tex("snow_n"));
        }
    }
}