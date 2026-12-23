// Кинематика линка заднего колеса (этап 3в, ТЗ §8): motion ratio —
// связь хода амортизатора s_sh и хода колеса s:
//   ds_sh/ds_wheel = MR(s) = MotionRatio·(1 + LinkProg·s/Travel)
// прогрессивный линк: MR растёт к концу хода — отсюда прогрессия задней
// подвески (жёсткость на колесе растёт с ходом без отдельной k·x²-надбавки:
// Progression в конфиге задаёт прямую составляющую, LinkProg — линковую).
// Ход амортизатора: s_sh(s) = ∫₀ˢ MR(u)du = MR0·(s + LinkProg·s²/(2·Travel)).
// Сила на колесо = F_shock·MR(s) — из виртуальной работы F_w·ds = F_sh·ds_sh.
// Дефолты MotionRatio=1, LinkProg=0 — эквивалентность прямой пружине
// (baseline 3в); реальная линковка (MR 0.55-0.65 + более жёсткий
// амортизатор + LinkProg>0) — калибровать на этапе 11.
namespace Vmx
{
    public struct RearLinkage
    {
        public double MR0;       // motion ratio при полном отбое
        public double LinkProg;  // прогрессия линка (рост MR к концу хода)
        public double Travel;    // ход колеса, м

        public static RearLinkage FromConfig()
        {
            VmxPhysicsDto c = VmxConfig.Cur;
            RearLinkage l = new RearLinkage();
            l.MR0 = c.suspMotionRatioR;
            l.LinkProg = c.suspLinkProgR;
            l.Travel = c.suspTravelR;
            return l;
        }

        // Motion ratio на ходе s (0..1 по ход, за ходом — потолок)
        public double MotionRatioAt(double s)
        {
            double x = Travel > 1e-9 ? M.Clamp(s / Travel, 0, 1) : 0;
            return MR0 * (1 + LinkProg * x);
        }

        // Ход амортизатора на ходе колеса s (интеграл MR по путям)
        public double ShockTravel(double s)
        {
            if (Travel <= 1e-9) return MR0 * s;
            double x = M.Clamp(s / Travel, 0, 1);
            return MR0 * (s + LinkProg * s * s / (2 * Travel));
        }
    }
}