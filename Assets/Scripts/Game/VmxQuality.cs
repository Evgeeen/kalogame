// Пресеты качества (просьба игрока после Dirt Town: «реалистичнее», но
// браузер должен остаться лёгким). Desktop: SSAO, постпроцесс, эффекты воды,
// ветер, detail-bump, плотная растительность, глубокие тени. Lite (webgl или
// hash lite=1): тот же код, урезанные флаги — один путь исполнения, две
// настройки. Выбор в BootWorld по платформе; hash lite=1 позволяет проверить
// лёгкий пресет на linux-плеере.
namespace Vmx
{
    public static class VmxQuality
    {
        public static bool Lite;
        // Fast (hash "fast"): отладка физики без шейдерной картинки —
        // лёгкий пресет + без визуального террейна/растительности/маски.
        // Коллайдер, пропы, байк, дриль и телеметрия работают полностью
        public static bool Fast;
        public static bool Ssao, Post, WaterFx, Wind, DetailBump, DepthTex;
        public static float ShadowDist = 150f;
        public static int Cascades = 2;
        public static float VegMul = 1f;

        public static void Init(bool lite)
        {
            Lite = lite;
            Ssao = !lite;
            Post = !lite;
            WaterFx = !lite;
            Wind = !lite;
            DetailBump = !lite;
            DepthTex = !lite;
            // десктоп 150/2 вместо 250/3: тень — самая жирная GPU-часть
            // после SSAO (перерендер сцены в глубину на каскад); результат
            // резов меряем прогоном 1440p, а не на глаз
            ShadowDist = lite ? 80f : 150f;
            Cascades = lite ? 1 : 2;
            // 1440p iGPU: на высоком разрешении кустов на −35% инстансов
            // (плотная растительность — самый массовый фрагмент после земли);
            // результат реза меряем прогоном 1440p, а не на глаз
            VegMul = lite ? 1f : (UnityEngine.Screen.height >= 1400 ? 1.4f : 2.2f);
            UnityEngine.Debug.Log("VMX QUALITY " + (lite ? "LITE" : "DESKTOP") +
                " ssao=" + Ssao + " post=" + Post + " shadow=" + ShadowDist + "/" + Cascades + " veg=" + VegMul);
        }
    }
}