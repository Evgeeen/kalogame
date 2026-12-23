// Параметры подвески (этап 3в, ТЗ §7/§8, каталог Suspension/): набор на
// колесо, собирается из VmxConfig каждый шаг (hot reload) — как TireParameters.
// Двухмассовая модель (упрощённая, предварительная):
//   m_u·s̈ = F_ground − F_spring − F_damper − F_bumpstop
// где s — ход сжатия (0 = полный отбой), F_ground — реакция связи
// «колесо на грунте» (SuspensionSystem). Физический смысл полей:
//   SpringRate — жёсткость пружины, Н/м. Перед — непосредственно на колесо;
//                зад — на амортизатор (на колесо умножается на motion ratio,
//                RearLinkage);
//   Progression — коэффициент прогрессии: добавка к силе пружины
//                SpringRate·Progression·s²/Travel Н (семантика прежнего
//                KPROG, переведённая в относительные единицы);
//   Preload — преднатяг пружины, Н: сила при s=0 (полный отбой). Задний
//             преднатяг — на амортизаторе;
//   CompDamp/RebDamp — раздельное демпфирование сжатия/отбоя, Н·с/м:
//                F_damp = c(ṡ)·ṡ, c зависит от знака ṡ;
//   Travel — ход подвески, м;
//   BumpstopRate — отбойник, Н: квадратичный рост в последних 20% хода;
//   UnsprungMass — неподрессоренная масса, кг (колесо в сборе + часть
//                  узла ступицы/крестовины). В rb.mass входит номинально —
//                  двойной учёт ~12-14 кг из 185 (предварительно, этап 11);
//   MotionRatio/LinkProg — только зад (RearLinkage): ds_sh/ds_wheel =
//                MotionRatio·(1+LinkProg·s/Travel). Перед — всегда 1/0;
//   ForceMax — предел силы, передаваемой на раму, Н (прежний FMAX·1.6).
namespace Vmx
{
    public struct SuspensionParameters
    {
        public double SpringRate;
        public double Progression;
        public double Preload;
        public double CompDamp;
        public double RebDamp;
        public double Travel;
        public double BumpstopRate;
        public double TopOut;        // top-out проставка, Н (полное вовлечение; 0=выкл)
        public double TopOutZone;    // зона проставки отбоя, м
        public double UnsprungMass;
        public double MotionRatio;   // зад: >0; перед всегда 1
        public double LinkProg;      // зад: прогрессия линка; перед 0
        public double ForceMax;

        // Сборка из текущего конфига (VmxConfig.Cur — атомарная ссылка,
        // hot reload подхватывается со следующего шага)
        public static SuspensionParameters FromConfig(bool front)
        {
            VmxPhysicsDto c = VmxConfig.Cur;
            SuspensionParameters p = new SuspensionParameters();
            p.SpringRate = front ? c.suspSpringF : c.suspSpringR;
            p.Progression = front ? c.suspProgF : c.suspProgR;
            p.Preload = front ? c.suspPreloadF : c.suspPreloadR;
            p.CompDamp = front ? c.suspCompDampF : c.suspCompDampR;
            p.RebDamp = front ? c.suspRebDampF : c.suspRebDampR;
            p.Travel = front ? c.suspTravelF : c.suspTravelR;
            p.BumpstopRate = front ? c.suspBumpstopF : c.suspBumpstopR;
            p.TopOut = front ? c.suspTopOutF : c.suspTopOutR;
            p.TopOutZone = front ? c.suspTopOutZoneF : c.suspTopOutZoneR;
            p.UnsprungMass = front ? c.suspUnsprungF : c.suspUnsprungR;
            p.MotionRatio = front ? 1.0 : c.suspMotionRatioR;
            p.LinkProg = front ? 0.0 : c.suspLinkProgR;
            p.ForceMax = c.suspForceMax;
            return p;
        }
    }
}