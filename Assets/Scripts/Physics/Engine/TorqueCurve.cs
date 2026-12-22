// Моментная кривая torque(RPM) (этап 4б, ТЗ §11.2, каталог Engine/): точки
// (об/мин, Н·м) из конфига (torqueCurve4T/torqueCurve2T, профиль выбирается
// engineProfile: 0 — 2T, 1 — 4T) + линейная интерполяция. За пределами
// диапазона — значение ближайшего узла (кривая клампится, как baseline
// TorqueAt: t=clamp(r,800,RLM)).
//
// Обоснование точек. Дефолтная 4T-кривая — сэмплы baseline-кривой
// VmxVehicle.TorqueAt ( эндуро-«четвёрка»: сильный низ 0.62·TPEAK на
// холостых, подхват к 5000, падение к отсечке) на 800..10500 об/мин:
//   (800, 29.76) (2000, 33.4) (3500, 42.7) (5000, 48)
//   (6500, 44.7) (8000, 37.6) (9500, 31.3) (10500, 29.76)
// линейная интерполяция между узлами отклоняется от плавной кривой не
// более чем ~1 Н·м (≤3% пика) на интервалах — гейты t20/brakeDist/vCut
// ±1.0 от baseline 4а покрывают это отклонение (калибровка lab 4б).
// 2T-кривая — более узкая «полоса подхвата» 129-кубового двухтактника:
// пик выше и раньше (4500 об/мин), спад после 7500 резче — характер
// двухтактного эндуро. Профиль выбирается конфигом; обе калибруются одними
// и теми же гейтами.
using System;

namespace Vmx
{
    // точка моментной кривой: (об/мин, Н·м). Serializable — для JsonUtility
    // (массивы точек лежат в VmxPhysicsDto)
    [Serializable]
    public class TorquePoint
    {
        public double rpm;
        public double torque;
        public TorquePoint() { }
        public TorquePoint(double rpm, double torque) { this.rpm = rpm; this.torque = torque; }
    }

    public static class TorqueCurve
    {
        // активная кривая по профилю конфига (0 — 2T, 1 — 4T). Пустой/
        // короткий массив — дефолт 4T (валидатор конфига держит длину ≥2)
        public static TorquePoint[] Active()
        {
            VmxPhysicsDto c = VmxConfig.Cur;
            TorquePoint[] p = c.engineProfile == 0 ? c.torqueCurve2T : c.torqueCurve4T;
            return (p != null && p.Length >= 2) ? p : c.torqueCurve4T;
        }

        // torque(RPM): линейная интерполяция по узлам (rpm возрастают —
        // проверяет валидатор конфига), кламп на обоих концах
        public static double At(double rpm, TorquePoint[] pts)
        {
            if (pts == null || pts.Length == 0) return 0;
            if (rpm <= pts[0].rpm) return pts[0].torque;
            int n = pts.Length;
            if (rpm >= pts[n - 1].rpm) return pts[n - 1].torque;
            for (int i = 1; i < n; i++)
            {
                if (rpm <= pts[i].rpm)
                {
                    double t = (rpm - pts[i - 1].rpm) / (pts[i].rpm - pts[i - 1].rpm);
                    return pts[i - 1].torque + t * (pts[i].torque - pts[i - 1].torque);
                }
            }
            return pts[n - 1].torque;
        }

        // torque(RPM) по активной (конфиг) кривой
        public static double At(double rpm) { return At(rpm, Active()); }
    }
}