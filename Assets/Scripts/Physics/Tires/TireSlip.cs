// Угол постановки колеса α (этап 3б, ТЗ §6): боковое скольжение в ЛОКАЛЬНЫХ
// осях колеса. Колёсных объектов в риге нет (капсула) — направление колеса:
//   перед — курс рига, повёрнутый на steerSm·tireSteerMax (сглаженный ввод
//          руля как угол поворота переднего колеса);
//   зад — курс рига (δ=0).
// Скорости проекции на горизонт (риг держится в плоскости склона — та же
// аппроксимация, что у бокового демпфера 3а): v = vLong·fwd + vLat·rh,
// fwd/rh — горизонтальные продольная и поперечная оси.
//
// Корректность на краях:
//   • малая скорость: знаменатель |vLong| имеет пол WheelDynamics.V_EPS —
//     без деления на ноль; при v→0 α→atan(vLat/0.5)→мал, сила→0 (нет скачка);
//   • блокировка/резкий тормоз: vLong>0 при ω→0 — α от скоростей шасси,
//     разрывов нет;
//   • задний ход: vLong<0 — |vLong| в знаменателе, α сохраняется по знаку
//     vLat; сила направляется против бокового скольжения (приложение силы —
//     в VmxVehicle по знаку α).
namespace Vmx
{
    public static class TireSlip
    {
        // Скорости точки контакта в осях колеса. vLongRig/vLatRig — проекции
        // скорости шасси на горизонтальные fwd/rh рига; steerAngle — угол
        // поворота колеса (зад: 0). Возвращает (vLongW, vLatW) — проекции
        // на оси ПОВЁРнутого колеса
        public static void WheelFrame(double vLongRig, double vLatRig, double steerAngle,
            out double vLongW, out double vLatW)
        {
            double cs = System.Math.Cos(steerAngle), sn = System.Math.Sin(steerAngle);
            vLongW = vLongRig * cs + vLatRig * sn;
            vLatW = -vLongRig * sn + vLatRig * cs;
        }

        // Угол постановки: atan(vLat/max(|vLong|, V_EPS)) — без деления на ноль,
        // монотонен, на малых скоростях →0
        public static double Alpha(double vLongW, double vLatW)
        {
            return System.Math.Atan(vLatW / System.Math.Max(System.Math.Abs(vLongW), WheelDynamics.V_EPS));
        }
    }
}