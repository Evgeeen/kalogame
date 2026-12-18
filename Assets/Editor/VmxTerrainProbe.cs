// Временная诊断-проба: как runtime TerrainData ведёт себя в этой установке.
// Паттерн: h(x,z) = (x+1024)/2048*100 → наклон; проверяем SetHeights до и после
// назначения, SampleHeight и GetHeights. Меню: Vmx/Probe Terrain.
using UnityEditor;
using UnityEngine;

public static class VmxTerrainProbe
{
    [MenuItem("Vmx/Probe Terrain")]
    public static void RunProbe()
    {
        Probe("before", false);
        Probe("after+sync", true);
    }

    static void Probe(string tag, bool syncAfter)
    {
        TerrainData td = new TerrainData();
        td.heightmapResolution = 129;
        td.size = new Vector3(2048, 200, 2048);
        GameObject go = new GameObject("probe_" + tag);
        Terrain t = go.AddComponent<Terrain>();
        if (!syncAfter)
        {
            Fill(td);
            t.terrainData = td;
        }
        else
        {
            t.terrainData = td;
            Fill(td);
            t.Flush();
        }
        Vector3[] pts = {
            new Vector3(-1024, 0, 0), new Vector3(0, 0, 0), new Vector3(500, 0, 0), new Vector3(1000, 0, 0)
        };
        string[] s = new string[6];
        s[0] = tag + ":";
        for (int i = 0; i < pts.Length; i++)
            s[i + 1] = " SH(" + pts[i].x + ")=" + t.SampleHeight(pts[i]).ToString("F1");
        float[,] rb = td.GetHeights(0, 0, 129, 129);
        s[5] = " rb[64,64]=" + rb[64, 64].ToString("F3") + " rb[0,64]=" + rb[0, 64].ToString("F3");
        Debug.Log("PROBE2 " + string.Join(" ", s));
        Object.DestroyImmediate(go);
    }

    static void Fill(TerrainData td)
    {
        int n = 129;
        float[,] hs = new float[n, n];
        for (int iz = 0; iz < n; iz++)
            for (int ix = 0; ix < n; ix++)
            {
                double x = (ix / (double)(n - 1)) * 2048 - 1024;
                hs[iz, ix] = (float)((((x + 1024) / 2048.0 * 100) + 20) / 200.0);
            }
        td.SetHeights(0, 0, hs);
    }
}