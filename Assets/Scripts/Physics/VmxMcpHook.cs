// Хук MCP-моста (Assets/Editor/VmxMcpBridge.cs): пока Active, VmxGame применяет
// override после ReadInput/drill/rec — агент «крутит» байк своими руками
// (развороты в rut-коридоре, слайды, пробки) без клавиатуры/мыши.
// gearUp/gearDown/jump — однократные: VmxGame их потребляет (Apply сбрасывает).
namespace Vmx
{
    public static class VmxMcpHook
    {
        public static bool Active;
        public static bool gas, brake, steerL, steerR, leanL, leanR, weightF, weightB, stand, jump;
        public static double touchSteer;
        public static bool gearUp, gearDown;

        public static void Apply(PlayerKeys pk)
        {
            if (!Active) return;
            pk.gas = gas; pk.brake = brake;
            pk.steerL = steerL; pk.steerR = steerR;
            pk.leanL = leanL; pk.leanR = leanR;
            pk.weightF = weightF; pk.weightB = weightB;
            pk.stand = stand; pk.touchSteer = touchSteer;
            if (gearUp) { pk.gearUp = true; gearUp = false; }
            if (gearDown) { pk.gearDown = true; gearDown = false; }
            if (jump) { pk.jump = true; jump = false; }
        }
    }
}