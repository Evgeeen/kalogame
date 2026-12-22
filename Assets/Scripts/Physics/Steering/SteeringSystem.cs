// Состояние рулевого механизма (этап 4а, ТЗ §9/§17): угол поворота переднего
// колеса δ и его скорость δ̇ — СОСТОЯНИЕ, а не прямая команда. Команда стика
// (Sim.CurSteer, вход §17 «Руль | Угол рулевого механизма») задаёт только
// ЦЕЛЬ; уравнение δ̈ собирает моменты райдера, реакции шины, гироскопики,
// демпфера и трения (SteeringDynamics). Рыскание рига возникает из боковых
// сил шин через геометрию (точки приложения — VmxVehicle), курс не
// контурируется целевой ω (ТЗ §24).
//
// Статический экземпляр (один байк на сцену) — как колёса 3а / шины 3б /
// подвеска 3в; сброс: VmxVehicle.ResetStatics (вход в Play), Place
// (телепорт), WalkStep (пешком). δ читает VmxTelemetry (колонки steerAngle/
// steerRate), VmxGame.UpdateBikeMesh (поворот переднего колеса) и TireSlip
// (угол постановки передней шины).
namespace Vmx
{
    public static class SteeringSystem
    {
        public static double delta;       // угол поворота переднего колеса, рад (+ = вправо)
        public static double deltaDot;    // скорость δ, рад/с
        public static double steerCmd;    // команда стика этого шага (−1..1), для отладки

        // последние члены уравнения (Н·м) — телеметрия/отладка
        public static double lastRiderTorque;
        public static double lastTireTorque;
        public static double lastGyroTorque;

        public static void Reset()
        {
            delta = 0; deltaDot = 0; steerCmd = 0;
            lastRiderTorque = 0; lastTireTorque = 0; lastGyroTorque = 0;
        }
    }
}