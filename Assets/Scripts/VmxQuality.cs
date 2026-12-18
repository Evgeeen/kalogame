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
        public static bool Ssao, Post, WaterFx, Wind, DetailBump, DepthTex;
        public static float ShadowDist = 220f;
        public static int Cascades = 3;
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
            ShadowDist = lite ? 80f : 220f;
            Cascades = lite ? 1 : 3;
            VegMul = lite ? 1f : 2.2f;
            UnityEngine.Debug.Log("VMX QUALITY " + (lite ? "LITE" : "DESKTOP") +
                " ssao=" + Ssao + " post=" + Post + " shadow=" + ShadowDist + "/" + Cascades + " veg=" + VegMul);
        }
    }
}