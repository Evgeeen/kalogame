// VmxGlb.cs — минимальный загрузчик GLB (запрос игрока 24.12: модели
// tarn450_bike.glb + rider63.glb из Assets/StreamingAssets/Vmx).
// Поддерживается ровно то, что есть в этих моделях: иерархия узлов
// (translation/rotation/scale), меш-примитивы POSITION/NORMAL (+индексы),
// материалы pbrMetallicRoughness → URP Lit. Без скина/анимаций/текстур —
// жёсткие части на узлах, позы задаются вращением узлов из кода.
//
// Ось: glTF (RH, +Y вверх, перед моделей −Z) → Unity (LH, +Y, перед +Z):
// корневому GameObject ставится localRotation (0,180,0). Ry180 —
// собственное вращение (не зеркало): порядок обхода и нормали целы, а
// передняя грань (в glTF CCW при взгляде с фронта) после Ry180 идёт по
// часовой со стороны камеры — как требует LH-конвенция Unity.
// ВНИМАНИЕ: после Ry180 локальная ось X узла смотрит в −X мира —
// вращение вокруг локального X на +a визуально равно вращению вокруг
// мир X на −a (знак спина колёс инвертирован — см. UpdateBikeMesh).
//
// Формат GLB (spec 2.0): [header 12B][chunk0: JSON][chunk1?: BIN\0].
// JSON парсится собственным минимальным разбором (Dictionary/List) —
// JsonUtility не тянет словари glTF (attributes: {POSITION: n}).
// Числа в разборе — boxed double: ВСЕ приведения только через
// Convert.ToInt32 (прямой (int)boxedDouble кидает InvalidCastException).
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace Vmx
{
    // Узел загруженной модели: имя + GameObject + иерархия для поиска
    public class GlbPart
    {
        public string Name;
        public GameObject Go;
        public MeshFilter Mf;
        public readonly List<GlbPart> Children = new List<GlbPart>();

        public GlbPart Find(string name)
        {
            if (Name == name) return this;
            foreach (GlbPart c in Children)
            {
                GlbPart r = c.Find(name);
                if (r != null) return r;
            }
            return null;
        }
    }

    public static class VmxGlb
    {
        // Загрузка модели из бинарного GLB. Возвращает корень (GameObject
        // "glb:<file>" с localRotation Ry180) или null при ошибке (печать
        // в Debug.Log — вызывающий решает: фолбэк на процедурную меш-модель).
        public static GlbPart Load(string path)
        {
            try { return LoadImpl(path); }
            catch (Exception e)
            {
                Debug.Log("GLB load fail " + Path.GetFileName(path) + ": " + e.Message);
                return null;
            }
        }

        static readonly Dictionary<string, Material> sMats = new Dictionary<string, Material>();

        static GlbPart LoadImpl(string path)
        {
            byte[] data = File.ReadAllBytes(path);
            if (data.Length < 20 || data[0] != (byte)'g' || data[1] != (byte)'l' ||
                data[2] != (byte)'T' || data[3] != (byte)'F')
                throw new Exception("magic");
            // чанки: [len:i32][type:i32][data]
            byte[] jsonB = null, binB = null;
            int off = 12;
            while (off + 8 <= data.Length)
            {
                int clen = BitConverter.ToInt32(data, off);
                int ctype = BitConverter.ToInt32(data, off + 4);
                if (clen < 0 || off + 8 + clen > data.Length) break;
                byte[] cd = new byte[clen];
                Array.Copy(data, off + 8, cd, 0, clen);
                if (ctype == 0x4E4F534A) jsonB = cd;         // "JSON"
                else if (ctype == 0x004E4942) binB = cd;     // "BIN\0"
                off += 8 + clen;
            }
            if (jsonB == null) throw new Exception("no JSON chunk");
            string json = Encoding.UTF8.GetString(jsonB);
            var root = (Dictionary<string, object>)ParseJson(json);
            var scenes = (List<object>)root["scenes"];
            int sceneI = root.ContainsKey("scene") ? Convert.ToInt32(root["scene"]) : 0;
            if (sceneI >= scenes.Count) sceneI = 0;
            var scene = (Dictionary<string, object>)scenes[sceneI];
            var sceneNodes = (List<object>)scene["nodes"];
            var nodes = (List<object>)root["nodes"];
            var meshes = (List<object>)root["meshes"];
            var accessors = (List<object>)root["accessors"];
            var bufferViews = (List<object>)root["bufferViews"];
            var buffers = (List<object>)root["buffers"];
            // буфер 0 — из BIN-чанка (uri у бинарного GLB отсутствует)
            byte[] buffer0 = binB ?? new byte[0];
            if (buffers.Count > 0)
            {
                var b0 = (Dictionary<string, object>)buffers[0];
                if (b0.ContainsKey("uri"))
                    buffer0 = File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(path), (string)b0["uri"]));
            }
            List<object> mats = root.ContainsKey("materials") ? (List<object>)root["materials"] : null;

            GameObject rootGo = new GameObject("glb:" + Path.GetFileName(path));
            rootGo.transform.localRotation = Quaternion.Euler(0, 180, 0);  // glTF→Unity
            GlbPart rootPart = new GlbPart { Name = "root", Go = rootGo };

            foreach (object o in sceneNodes)
            {
                GlbPart p = BuildNode(nodes, Convert.ToInt32(o), meshes, accessors,
                    bufferViews, buffer0, mats, rootGo.transform);
                if (p != null) rootPart.Children.Add(p);
            }
            return rootPart;
        }

        static GlbPart BuildNode(List<object> nodes, int ni, List<object> meshes,
            List<object> accessors, List<object> bufferViews, byte[] buffer0,
            List<object> mats, Transform parent)
        {
            var nd = (Dictionary<string, object>)nodes[ni];
            string name = nd.ContainsKey("name") ? (string)nd["name"] : ("node" + ni);
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            GlbPart part = new GlbPart { Name = name, Go = go };

            // локальный трансформ: glTF TRS → Unity (translation/rotation в
            // системе самого узла; Ry180 живёт только на корне)
            if (nd.ContainsKey("translation"))
            {
                var t = (List<object>)nd["translation"];
                go.transform.localPosition = new Vector3((float)(double)t[0], (float)(double)t[1], (float)(double)t[2]);
            }
            if (nd.ContainsKey("rotation"))
            {
                // glTF q=(x,y,z,w) — та же конвенция, что и Unity
                var q = (List<object>)nd["rotation"];
                go.transform.localRotation = new Quaternion((float)(double)q[0], (float)(double)q[1],
                    (float)(double)q[2], (float)(double)q[3]);
            }
            if (nd.ContainsKey("scale"))
            {
                var sc = (List<object>)nd["scale"];
                go.transform.localScale = new Vector3((float)(double)sc[0], (float)(double)sc[1], (float)(double)sc[2]);
            }

            // меш: примитивы узла → один Mesh, каждый примитив = свой submesh
            if (nd.ContainsKey("mesh"))
            {
                var meshDef = (Dictionary<string, object>)meshes[Convert.ToInt32(nd["mesh"])];
                var prims = (List<object>)meshDef["primitives"];
                int nP = prims.Count;
                Mesh mesh = new Mesh { name = name };
                mesh.subMeshCount = nP;
                var allV = new List<Vector3>();
                var allN = new List<Vector3>();
                var matsOut = new Material[nP];
                var trisPerPrim = new List<int[]>();
                int diagV = -1, diagI = -1, diagHasIdx = 0;
                for (int pi = 0; pi < nP; pi++)
                {
                    var prim = (Dictionary<string, object>)prims[pi];
                    var attrs = (Dictionary<string, object>)prim["attributes"];
                    var v = new List<Vector3>();
                    var n = new List<Vector3>();
                    ReadAcc(accessors, bufferViews, buffer0, attrs, "POSITION", v);
                    if (attrs.ContainsKey("NORMAL"))
                        ReadAcc(accessors, bufferViews, buffer0, attrs, "NORMAL", n);
                    else
                        for (int i = 0; i < v.Count; i++) n.Add(Vector3.up);
                    int vOff = allV.Count;
                    allV.AddRange(v);
                    allN.AddRange(n);
                    var tris = new List<int>();
                    if (prim.ContainsKey("indices"))
                    {
                        var idx = ReadIdx(accessors, bufferViews, buffer0, Convert.ToInt32(prim["indices"]));
                        foreach (int ix in idx) tris.Add(vOff + ix);
                        if (pi == 0) { diagI = idx.Count; diagHasIdx = 1; }
                    }
                    else
                        for (int i = 0; i < v.Count; i++) tris.Add(vOff + i);
                    if (pi == 0) diagV = v.Count;
                    trisPerPrim.Add(tris.ToArray());
                    int matI = prim.ContainsKey("material") ? Convert.ToInt32(prim["material"]) : -1;
                    matsOut[pi] = GetMat(mats, matI);
                }
                // Сначала вершины, потом треугольники — как в VmxMesh/VmxParticles:
                // SetTriangles валидирует индексы против текущего vertexCount;
                // если вершины ещё не заданы, все индексы вне диапазона и
                // отбрасываются → tri=0, модель невидима (24.12)
                mesh.SetVertices(allV);
                mesh.SetNormals(allN);
                for (int pi = 0; pi < nP; pi++)
                    mesh.SetTriangles(trisPerPrim[pi], pi);
                mesh.RecalculateBounds();
                if (Debug.isDebugBuild || true)
                    Debug.Log("GLB MESHDIAG node=" + name + " nP=" + nP +
                              " prim0: v=" + diagV + " hasIdx=" + diagHasIdx + " idxN=" + diagI +
                              " => mesh vert=" + mesh.vertexCount + " tri=" + mesh.triangles.Length);
                MeshFilter mf = go.AddComponent<MeshFilter>();
                mf.sharedMesh = mesh;
                part.Mf = mf;
                MeshRenderer mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterials = matsOut;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                mr.receiveShadows = true;
            }

            if (nd.ContainsKey("children"))
            {
                var ch = (List<object>)nd["children"];
                foreach (object o in ch)
                {
                    GlbPart c = BuildNode(nodes, Convert.ToInt32(o), meshes, accessors,
                        bufferViews, buffer0, mats, go.transform);
                    if (c != null) part.Children.Add(c);
                }
            }
            return part;
        }

        static Material GetMat(List<object> materials, int mi)
        {
            if (materials == null || mi < 0 || mi >= materials.Count)
            {
                Material def = new Material(Shader.Find("Universal Render Pipeline/Lit"));
                def.color = Color.gray;
                return def;
            }
            var md = (Dictionary<string, object>)materials[mi];
            string mn = md.ContainsKey("name") ? (string)md["name"] : ("mat" + mi);
            Material cached;
            if (sMats.TryGetValue(mn, out cached)) return cached;
            Material m = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            var pbr = md.ContainsKey("pbrMetallicRoughness")
                ? (Dictionary<string, object>)md["pbrMetallicRoughness"] : null;
            if (pbr != null)
            {
                if (pbr.ContainsKey("baseColorFactor"))
                {
                    var c = (List<object>)pbr["baseColorFactor"];
                    // glTF baseColorFactor — линейные; _BaseColor Lit — тоже
                    m.SetColor("_BaseColor", new Color((float)(double)c[0], (float)(double)c[1],
                        (float)(double)c[2], (float)(double)c[3]));
                }
                double met = pbr.ContainsKey("metallicFactor") ? (double)pbr["metallicFactor"] : 1.0;
                double rgh = pbr.ContainsKey("roughnessFactor") ? (double)pbr["roughnessFactor"] : 1.0;
                m.SetFloat("_Metallic", (float)met);
                m.SetFloat("_Smoothness", (float)(1.0 - rgh));
            }
            // Отсечение задних граней ВЫКЛ: обходка треугольников glTF —
            // CCW-передняя (правая система), Unity (левая) без зеркалирования
            // читает её как inside-out; при включённом _Cull модель целиком
            // отсекается и невидима (24.12). Нормали при этом внешние, поэтому
            // освещение корректно.
            m.SetInt("_Cull", 0);
            m.name = "glbmat:" + mn;
            sMats[mn] = m;
            return m;
        }

        // ---- чтение(accessor): только float-компоненты (POSITION/NORMAL) ----
        static void ReadAcc(List<object> accessors, List<object> bufferViews, byte[] buffer0,
            Dictionary<string, object> attrs, string key, List<Vector3> outV)
        {
            var acc = (Dictionary<string, object>)accessors[Convert.ToInt32(attrs[key])];
            int count = Convert.ToInt32(acc["count"]);
            var bv = (Dictionary<string, object>)bufferViews[Convert.ToInt32(acc["bufferView"])];
            int viewOff = bv.ContainsKey("byteOffset") ? Convert.ToInt32(bv["byteOffset"]) : 0;
            // без byteStride вершины упакованы плотно: POSITION/NORMAL = 12 байт
            int stride = bv.ContainsKey("byteStride") ? Convert.ToInt32(bv["byteStride"]) : 12;
            int accOff = acc.ContainsKey("byteOffset") ? Convert.ToInt32(acc["byteOffset"]) : 0;
            int ct = Convert.ToInt32(acc["componentType"]);
            if (ct != 5126) throw new Exception("accessor componentType " + ct + " (ожидается float)");
            long baseOff = (long)viewOff + accOff;
            for (int i = 0; i < count; i++)
            {
                long p = baseOff + (long)i * stride;
                float x = BitConverter.ToSingle(buffer0, (int)p);
                float y = BitConverter.ToSingle(buffer0, (int)p + 4);
                float z = BitConverter.ToSingle(buffer0, (int)p + 8);
                // Y180 живёт на корне — вершины как есть (glTF-система)
                outV.Add(new Vector3(x, y, z));
            }
        }

        static List<int> ReadIdx(List<object> accessors, List<object> bufferViews, byte[] buffer0, int ai)
        {
            var acc = (Dictionary<string, object>)accessors[ai];
            int count = Convert.ToInt32(acc["count"]);
            var bv = (Dictionary<string, object>)bufferViews[Convert.ToInt32(acc["bufferView"])];
            int viewOff = bv.ContainsKey("byteOffset") ? Convert.ToInt32(bv["byteOffset"]) : 0;
            int stride = bv.ContainsKey("byteStride") ? Convert.ToInt32(bv["byteStride"]) : 0;
            int accOff = acc.ContainsKey("byteOffset") ? Convert.ToInt32(acc["byteOffset"]) : 0;
            int ct = Convert.ToInt32(acc["componentType"]);
            List<int> outI = new List<int>(count);
            long baseOff = (long)viewOff + accOff;
            if (stride == 0) stride = ct == 5123 ? 2 : (ct == 5125 ? 4 : 1);
            for (int i = 0; i < count; i++)
            {
                long p = baseOff + (long)i * stride;
                if (ct == 5123) outI.Add(BitConverter.ToUInt16(buffer0, (int)p));
                else if (ct == 5125) outI.Add((int)BitConverter.ToUInt32(buffer0, (int)p));
                else throw new Exception("index componentType " + ct);
            }
            return outI;
        }

        // ---- минимальный JSON-разбор (числа → double) ----
        static object ParseJson(string s)
        {
            int i = 0;
            return Val(s, ref i);
        }
        static void Sk(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }
        static object Val(string s, ref int i)
        {
            Sk(s, ref i);
            char c = s[i];
            if (c == '{') return Obj(s, ref i);
            if (c == '[') return Arr(s, ref i);
            if (c == '"') return Str(s, ref i);
            if (c == 't') { i += 4; return true; }
            if (c == 'f') { i += 5; return false; }
            if (c == 'n') { i += 4; return null; }
            return Num(s, ref i);
        }
        static Dictionary<string, object> Obj(string s, ref int i)
        {
            var d = new Dictionary<string, object>();
            i++; Sk(s, ref i);
            if (s[i] == '}') { i++; return d; }
            while (true)
            {
                Sk(s, ref i);
                string k = Str(s, ref i);
                Sk(s, ref i);
                i++; // ':'
                d[k] = Val(s, ref i);
                Sk(s, ref i);
                if (s[i] == ',') { i++; continue; }
                if (s[i] == '}') { i++; break; }
                throw new Exception("obj @" + i);
            }
            return d;
        }
        static List<object> Arr(string s, ref int i)
        {
            var l = new List<object>();
            i++; Sk(s, ref i);
            if (s[i] == ']') { i++; return l; }
            while (true)
            {
                l.Add(Val(s, ref i));
                Sk(s, ref i);
                if (s[i] == ',') { i++; continue; }
                if (s[i] == ']') { i++; break; }
                throw new Exception("arr @" + i);
            }
            return l;
        }
        static string Str(string s, ref int i)
        {
            i++; // opening quote
            var sb = new StringBuilder();
            while (true)
            {
                char c = s[i++];
                if (c == '"') break;
                if (c == '\\')
                {
                    char e = s[i++];
                    if (e == 'u')
                    {
                        sb.Append((char)Convert.ToInt32(s.Substring(i, 4), 16));
                        i += 4;
                    }
                    else if (e == 'n') sb.Append('\n');
                    else if (e == 't') sb.Append('\t');
                    else sb.Append(e);
                }
                else sb.Append(c);
            }
            return sb.ToString();
        }
        static object Num(string s, ref int i)
        {
            int st = i;
            while (i < s.Length && "+-eE0123456789.".IndexOf(s[i]) >= 0) i++;
            return double.Parse(s.Substring(st, i - st), System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}