// PhysicsTestTrack — сцена тестовой трассы (ТЗ этапа 1).
// Vmx > Physics Test Track > Create/Refresh Scene создаёт/обновляет
// Assets/Scenes/PhysicsTestTrack.unity: пустая сцена с одним GameObject-
// бутстрапом (компонент VmxTestTrack), без игровых систем. Запуск в Play:
// VmxTestTrack.Start обнаруживает отсутствие VmxGame и поднимает трассу
// сама (камера, свет, конфиг, полигон, коллайдер, риг VmxVehicle, оверлей).
// Batchmode: Unity -quit -batchmode -projectPath <проект>
//            -executeMethod VmxTestTrackScene.Create
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class VmxTestTrackScene
{
    const string ScenePath = "Assets/Scenes/PhysicsTestTrack.unity";

    [MenuItem("Vmx/Physics Test Track/Create or Refresh Scene")]
    public static void CreateMenu() { Create(); }

    [MenuItem("Vmx/Physics Test Track/Create/Refresh Scene")]
    public static void CreateMenu2() { Create(); }

    // Проверка бутстрапа сцены в batchmode: открыть PhysicsTestTrack.unity,
    // войти в Play (VmxTestTrack.Start обнаруживает отсутствие VmxGame и
    // поднимает трассу сама), дать тесту отработать и выйти.
    // Unity -quit -batchmode -projectPath <проект> -executeMethod VmxTestTrackScene.SelfBootTest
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
            if ((int)(el / 5) > probeN)
            {
                probeN = (int)(el / 5);
                Debug.Log("TESTTRACK PROBE el=" + el.ToString("F1") +
                          " fixedDeltaTime=" + Time.fixedDeltaTime +
                          " timeScale=" + Time.timeScale +
                          " runT=" + Vmx.Sim.bike.runT.ToString("F2") +
                          " speed=" + Vmx.Sim.bike.speed.ToString("F2") +
                          " state=" + Vmx.Sim.state +
                          " testRunning=" + Vmx.VmxTestController.Running);
            }
            if (el > 40)
            {
                EditorApplication.Exit(0);
                return;
            }
            EditorApplication.update += tick;
        };
        EditorApplication.update += tick;
    }

    static int probeN;

    public static void Create()
    {
        Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        GameObject go = new GameObject("PhysicsTestTrack");
        Vmx.VmxTestTrack t = go.AddComponent<Vmx.VmxTestTrack>();
        // тест из поля инспектора (по умолчанию 1 — разгон)
        t.testN = 1;
        t.overlay = true;
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene, ScenePath);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log("VMX TESTTRACK SCENE -> " + ScenePath + " objects=" + scene.rootCount);
    }
}
