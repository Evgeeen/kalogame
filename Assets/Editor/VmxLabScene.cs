// Physics Lab — этап 1б (ТЗ 28.2): лёгкая тестовая сцена.
// Vmx > Physics Lab > Create/Refresh Scene создаёт/обновляет
// Assets/Scenes/PhysicsLab.unity: пустая сцена с одним GameObject-бутстрапом
// (компонент VmxLab), без тяжёлых ресурсов и без игровых систем — ни одной
// ссылки на Main-ресурсы (только сам скрипт VmxLab). Запуск сцены в Play:
// VmxLab.Start обнаруживает отсутствие VmxGame и поднимает лабораторию
// сама (камера, свет, конфиг, полигон, риг VmxVehicle).
// Batchmode: Unity -quit -batchmode -projectPath <проект>
//            -executeMethod VmxLabScene.Create
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class VmxLabScene
{
    const string ScenePath = "Assets/Scenes/PhysicsLab.unity";

    [MenuItem("Vmx/Physics Lab/Create or Refresh Scene")]
    public static void CreateMenu() { Create(); }

    [MenuItem("Vmx/Physics Lab/Create/Refresh Scene")]
    public static void CreateMenu2() { Create(); }

    // Проверка бутстрапа сцены в batchmode: открыть PhysicsLab.unity, войти
    // в Play (VmxLab.Start обнаруживает отсутствие VmxGame и поднимает
    // лабораторию сам), дать сценарию отработать и выйти.
    // Unity -quit -batchmode -projectPath <проект> -executeMethod VmxLabScene.SelfBootTest
    static int probeN;

    public static void SelfBootTest()
    {
        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        EditorApplication.isPlaying = true;
        double t0 = EditorApplication.timeSinceStartup;
        EditorApplication.CallbackFunction tick = null;
        tick = () =>
        {
            EditorApplication.update -= tick;
            double el = EditorApplication.timeSinceStartup - t0;
            // PROBE: темп фикс-шагов против времени симуляции — диагностика
            // замедленного физики в headless play mode
            if ((int)(el / 5) > probeN)
            {
                probeN = (int)(el / 5);
                Debug.Log("SELFBOOT PROBE el=" + el.ToString("F1") +
                          " fixedDeltaTime=" + Time.fixedDeltaTime +
                          " timeScale=" + Time.timeScale +
                          " fixedTime=" + Time.fixedTime.ToString("F2") +
                          " runT=" + Vmx.Sim.bike.runT.ToString("F2") +
                          " speed=" + Vmx.Sim.bike.speed.ToString("F2") +
                          " state=" + Vmx.Sim.state);
            }
            if (el > 30)
            {
                EditorApplication.Exit(0);
                return;
            }
            EditorApplication.update += tick;
        };
        EditorApplication.update += tick;
    }

    public static void Create()
    {
        Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        GameObject go = new GameObject("PhysicsLab");
        Vmx.VmxLab lab = go.AddComponent<Vmx.VmxLab>();
        // пусто → VmxLab берёт сценарий из hash lab= (билд) или дефолт "flat"
        lab.scenario = "";
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene, ScenePath);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log("VMX LAB SCENE -> " + ScenePath +
                  " objects=" + scene.rootCount);
    }
}