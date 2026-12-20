// Kenney Nature Kit (CC0, kenney.nl): бесплатные low-poly модели деревьев/
// камней/кустов. OBJ+MTL лежат в Resources/kenney как .obj.txt/.mtl.txt
// (TextAsset'ы — ModelImporter их не трогает, билд не раздувается). Парсятся
// в рантайме: цвета Kd из MTL пекутся в вершины (модели плоскостные, без
// текстур), нормализуются в единичную высоту с основанием y=0. Расставляются
// в те же сливаемые меши пропсов (MB), draw calls не растут.
using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace Vmx
{
    public class KenneyModel
    {
        public string name;
        public List<Vector3> v = new List<Vector3>();  // треугольный суп, высота 1, основание y=0
        public List<Color> c = new List<Color>();      // цвет вершины (из Kd материала)
        public double rad;                             // макс. горизонт. радиус после нормализации
        public bool ok;
    }

    public static class Kenney
    {
        static Dictionary<string, KenneyModel> cache = new Dictionary<string, KenneyModel>();

        // T1: контактные AO-пятна земли — Place запоминает точку постановки
        // пропса и радиус (x, z, r); BuildGround затемняет там вершинные цвета
        // террейна (пропс без теневого пятна под основанием выглядит
        // «приклеенным»).
        // Очистка — в начале FillProps (мир перестраивается целиком)
        public static readonly List<double[]> ao = new List<double[]>();

        // в netstandard2.1 нет TryParse(string, IFormatProvider, out T):
        // числа OBJ/MTL парсим через double.Parse с инвариантной культурой
        static bool TryNum(string s, out double v)
        {
            try { v = double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture); return true; }
            catch (Exception) { v = 0; return false; }
        }

        public static KenneyModel Load(string name)
        {
            KenneyModel m;
            if (cache.TryGetValue(name, out m)) return m;
            m = Parse(name);
            cache[name] = m;
            return m;
        }

        static KenneyModel Parse(string name)
        {
            KenneyModel R = new KenneyModel { name = name };
            // Unity регистрирует имя TextAsset БЕЗ последнего расширения:
            // "X.obj.txt" в базе лежит как "X.obj" (проверено по resources.assets:
            // строк ".txt" там нет вообще). грузим по этому имени, на полный —
            // фолбэк
            TextAsset ta = Resources.Load<TextAsset>("kenney/" + name + ".obj")
                ?? Resources.Load<TextAsset>("kenney/" + name + ".obj.txt");
            TextAsset tm = Resources.Load<TextAsset>("kenney/" + name + ".mtl")
                ?? Resources.Load<TextAsset>("kenney/" + name + ".mtl.txt");
            if (ta == null) { Debug.LogWarning("KENNEY: нет модели " + name); return R; }
            // MTL: newmtl → Kd (0..1). Десатурируем на 20% к серому: яркая
            // палитра Kenney спорит со спокойными цветами террейна
            Dictionary<string, Color> mats = new Dictionary<string, Color>();
            string curMat = "def";
            mats[curMat] = new Color(0.7f, 0.7f, 0.7f);
            if (tm != null)
                foreach (string lnRaw in tm.text.Split('\n'))
                {
                    string s = lnRaw.Trim();
                    if (s.StartsWith("newmtl", StringComparison.Ordinal))
                    {
                        curMat = s.Substring(6).Trim();
                        mats[curMat] = new Color(0.7f, 0.7f, 0.7f);
                    }
                    else if (s.StartsWith("Kd", StringComparison.Ordinal))
                    {
                        string[] p = s.Substring(2).Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        double rr, gg, bb;
                        if (p.Length >= 3 && TryNum(p[0], out rr) && TryNum(p[1], out gg) && TryNum(p[2], out bb))
                        {
                        // палитра Kenney карамельная против спокойного террейна:
                        // бирюзовые кроны и плиты (0.17,0.85,0.72) и оранжевые
                        // стволы/камни (0.89,0.51,0.34) давали мятные панкейки на
                        // склонах (скриншоты 108-112: remap к светлой цели +
                        // десатурация к яркости карамели выливались в (120,200,180)
                        // при свете ×1.4). Теперь прямые цели: бирюза → мох,
                        // оранжевый → тёплый камень; зелёное/белое не трогаем
                        if (bb > rr && gg > rr)
                        {
                            rr = 0.24; gg = 0.35; bb = 0.29;
                        }
                        else if (rr > gg && gg > bb)
                        {
                            rr = 0.46; gg = 0.36; bb = 0.28;
                        }
                        else
                        {
                            double lum = 0.3 * rr + 0.59 * gg + 0.11 * bb;
                            rr += (lum - rr) * 0.2; gg += (lum - gg) * 0.2; bb += (lum - bb) * 0.2;
                        }
                        mats[curMat] = new Color((float)rr, (float)gg, (float)bb);
                        }
                    }
                }
            // OBJ: v / usemtl / f (v, v/vt, v/vt/vn, v//vn; отрицательные индексы).
            // Каждый f-полигон триангулируем веером сразу: несколько f под
            // одним usemtl нельзя склеивать в один веер — вершины разных
            // полигонов соединились бы треугольниками через пропасть
            List<Vector3> vs = new List<Vector3>();
            string mat = "def";
            Color defCol = new Color(0.7f, 0.7f, 0.7f);
            foreach (string lnRaw in ta.text.Split('\n'))
            {
                string s = lnRaw.Trim();
                if (s.StartsWith("v ", StringComparison.Ordinal))
                {
                    string[] p = s.Substring(1).Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    double x, y, z;
                    if (p.Length >= 3 && TryNum(p[0], out x) && TryNum(p[1], out y) && TryNum(p[2], out z))
                        vs.Add(new Vector3((float)x, (float)y, (float)z));
                }
                else if (s.StartsWith("usemtl", StringComparison.Ordinal))
                {
                    mat = s.Substring(6).Trim();
                }
                else if (s.StartsWith("f ", StringComparison.Ordinal))
                {
                    string[] p = s.Substring(1).Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    List<int> fv = new List<int>(p.Length);
                    for (int i = 0; i < p.Length; i++)
                    {
                        string q = p[i].Split('/')[0];
                        int idx;
                        if (!TryNum(q, out double dq)) continue;
                        idx = (int)dq;
                        if (idx < 0) idx = vs.Count + idx;
                        fv.Add(idx - 1);
                    }
                    Color cc = mats.TryGetValue(mat, out Color mcol) ? mcol : defCol;
                    for (int i = 2; i < fv.Count; i++)
                    {
                        R.v.Add(VAt(vs, fv[0])); R.c.Add(cc);
                        R.v.Add(VAt(vs, fv[i - 1])); R.c.Add(cc);
                        R.v.Add(VAt(vs, fv[i])); R.c.Add(cc);
                    }
                }
            }
            // нормализация: высота 1, основание y=0, центр по XZ в нуль
            if (R.v.Count == 0) return R;
            double minY = 1e9, maxY = -1e9, cx = 0, cz = 0;
            foreach (Vector3 p in R.v) { if (p.y < minY) minY = p.y; if (p.y > maxY) maxY = p.y; cx += p.x; cz += p.z; }
            cx /= R.v.Count; cz /= R.v.Count;
            double hh = Math.Max(1e-6, maxY - minY);
            double maxR = 0;
            for (int i = 0; i < R.v.Count; i++)
            {
                Vector3 p = R.v[i];
                p = new Vector3((float)((p.x - cx) / hh), (float)((p.y - minY) / hh), (float)((p.z - cz) / hh));
                R.v[i] = p;
                double rr = Math.Sqrt(p.x * p.x + p.z * p.z); if (rr > maxR) maxR = rr;
            }
            R.rad = maxR;
            R.ok = true;
            return R;
        }

        static Vector3 VAt(List<Vector3> vs, int idx)
        {
            return idx >= 0 && idx < vs.Count ? vs[idx] : Vector3.zero;
        }

        // Расстановка в меш: масштаб в целевую высоту, поворот вокруг Y,
        // основание на gy. snowY (локальная 0..1) — выше него цвета плывут в
        // белый: снежные шапки на елях выше линии снега
        public static void Place(MB mb, KenneyModel m, double x, double z, double gy, double h, double yaw, double snowY, double snowAmt, double tint = 0)
        {
            if (!AoAdd(m, x, z, h)) return;
            PlaceGeom(mb, m, x, z, gy, h, yaw, snowY, snowAmt, tint);
        }

        // AO-пятно земли под пропсом (T1) — радиус ~0.8 × половины размера
        // пропса (макс. полуось модели в мире); затемнение вершин террейна
        // делает BuildGround по списку ao. False — модель не ставится
        // (не загрузилась или пустая). Отдельно от геометрии: FillProps
        // пишет геометрию по тайлам параллельно, а список AO — потом, в
        // исходном порядке скана
        public static bool AoAdd(KenneyModel m, double x, double z, double h)
        {
            if (m == null || !m.ok || m.v.Count == 0) return false;
            double halfSize = Math.Max(h * 0.5, m.rad * h);   // половина габарита
            ao.Add(new double[] { x, z, M.Clamp(0.8 * halfSize, 0.3, 4.0) });
            return true;
        }

        // только геометрия в меш: потокобезопасно, пока кэш моделей не
        // меняется (FillProps предзагружает все модели до параллельной
        // выдачи), а mb принадлежит одному тайлу
        public static void PlaceGeom(MB mb, KenneyModel m, double x, double z, double gy, double h, double yaw, double snowY, double snowAmt, double tint = 0)
        {
            if (m == null || !m.ok || m.v.Count == 0) return;
            double cy = Math.Cos(yaw), sy = Math.Sin(yaw);
            // tint — индивидуальный jitter яркости экземпляра: лес из одинаковых
            // конусов одного оттенка читался пластиковой плантацией
            float tn = (float)(1 + tint);
            for (int i = 0; i + 2 < m.v.Count; i += 3)
            {
                Vector3 a = m.v[i], b = m.v[i + 1], c2 = m.v[i + 2];
                Color ca = m.c[i] * tn, cb = m.c[i + 1] * tn, cc = m.c[i + 2] * tn;
                // контактное затемнение: вершины ниже 0.6 м над основанием
                // темнее (y-gy = a.y*h) — пропсы перестают быть «приклеенными»
                ca *= 0.78f + 0.22f * (float)M.Clamp(a.y * h / 0.6, 0, 1);
                cb *= 0.78f + 0.22f * (float)M.Clamp(b.y * h / 0.6, 0, 1);
                cc *= 0.78f + 0.22f * (float)M.Clamp(c2.y * h / 0.6, 0, 1);
                if (snowY >= 0)
                {
                    if (a.y > snowY) ca = Color.Lerp(ca, Color.white, (float)(snowAmt * M.Clamp((a.y - snowY) / 0.25, 0, 1)));
                    if (b.y > snowY) cb = Color.Lerp(cb, Color.white, (float)(snowAmt * M.Clamp((b.y - snowY) / 0.25, 0, 1)));
                    if (c2.y > snowY) cc = Color.Lerp(cc, Color.white, (float)(snowAmt * M.Clamp((c2.y - snowY) / 0.25, 0, 1)));
                }
                // альфа вершины — НЕ трогать: Color*float масштабирует и альфу, а
                // шейдер по ней отличает пропс (a·255 >= 250) от террейна; затемнённый
                // низ ствола/кустика с альфой < 250 красился как грунт под ним —
                // текстура земли и макро-пятна на пропсе, жёсткий шов (ревью 20.12)
                ca.a = m.c[i].a;
                MeshUtil.TriPush(mb, XF(a, x, z, gy, h, cy, sy), XF(b, x, z, gy, h, cy, sy), XF(c2, x, z, gy, h, cy, sy), ca);
            }
        }

        static Vector3 XF(Vector3 p, double x, double z, double gy, double h, double cy, double sy)
        {
            double px = (p.x * cy + p.z * sy) * h + x;
            double pz = (-p.x * sy + p.z * cy) * h + z;
            return new Vector3((float)px, (float)(p.y * h + gy), (float)pz);
        }
    }
}