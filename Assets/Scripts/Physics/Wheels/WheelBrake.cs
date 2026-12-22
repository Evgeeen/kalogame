// Тормозной момент колеса (этап 3а, ТЗ §5): из конфигурационного BRK-пути — то же
// распределение 60/40 перед/зад и тот же срез переднего тормоза в курге
// (clamp(1 − whAng/0.3)), что и в прежнем VmxVehicle.FixedUpdate. Момент
// подаётся в WheelDynamics.Step как tBrake; блокировка возникает из баланса
// моментов (F_x упирается в предел сцепления), а не назначением slip.
// Знак: + = вперёд по курсу, тормоз отрицателен.
namespace Vmx
{
    public static class WheelBrake
    {
        // Тормозной момент одного колеса, Н·м. brkCmd — суммарный тормоз
        // BRK (Н) из конфига; доля колеса — brakeFront/brakeRear (0.6/0.4);
        // радиус — radiusF/radiusR (момент = сила·радиус, как в прежней
        // формуле fbF/fbR с последующим умножением на плечо).
        public static double Torque(bool front, double brkCmd, double whAng,
            double radiusF, double radiusR)
        {
            double share = front ? VmxConfig.Cur.brakeFront : VmxConfig.Cur.brakeRear;
            if (front) share *= M.Clamp(1.0 - whAng / 0.3, 0.0, 1.0);  // курга — перед разгружен
            double r = front ? radiusF : radiusR;
            return -brkCmd * share * r;
        }
    }
}