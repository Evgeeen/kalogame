// Параметры шины (этап 3б, ТЗ §6, каталог Tires/): набор, калибруемый
// нелинейной кривой Magic Formula (см. TireModel.Shape):
//   F = D·sin(C·atan(B·s − E·(B·s − atan(B·s)))),  D = μ(Fz)·Fz
// раздельно перед/зад (экземпляры строятся из VmxConfig каждый шаг —
// конфиг hot-reload). Физический смысл полей:
//   Bx/By — жёсткость проскальзывания (наклон кривой при s→0), 1/рад или 1/κ;
//   C — форма (крутизна вершины; C>1 — пик и спад, C=1 — монотонная);
//   E — кривизна (спад после вершины; E<1 — плавный спад к полу);
//   Mu0/MuLat0 — пиковый коэффициент трения при номинальной нагрузке;
//   Fz0 — номинальная нормальная нагрузка (отсчёт load sensitivity);
//   Ks/N — load sensitivity (§6.2): μ(Fz) = μ0·(Fz0/(Fz0+Ks·Fz))^N —
//          пятно контакта растёт с нагрузкой МЕДЛЕННЕЕ линейно, поэтому
//          удельное трение μ падает с Fz (перегрузка tires);
//   Sigma — длина релаксации, м: сила формируется не мгновенно, а с
//           постоянным времени τ = Sigma/max(|v|, v_eps) (TireRelaxation);
//   Floor — пол после пика: сила не падает ниже Floor·D — кинетическое
//           трение при полном проскальзывании (блокировка/буксовка).
// Раздельные Bx (продольная) и By (боковая): у реальной шины продольная и
// боковая жёсткости разные (боковая выше — курсовая устойчивость).
namespace Vmx
{
    public struct TireParameters
    {
        public double Bx;        // продольная жёсткость B
        public double By;        // боковая жёсткость B
        public double C;         // форма C (общая для F(κ) и F(α))
        public double E;         // кривизна E (общая)
        public double Mu0;       // продольный μ0 при Fz0
        public double MuLat0;    // боковой μ0 при Fz0
        public double Fz0;       // номинальная нагрузка, Н
        public double Ks;        // load sensitivity: коэффициент
        public double N;         // load sensitivity: показатель
        public double Sigma;     // длина релаксации, м
        public double Floor;     // пол после пика (кинетическое трение)

        // Сборка из текущего конфига (VmxConfig.Cur — атомарная ссылка,
        // hot reload подхватывается со следующего шага)
        public static TireParameters FromConfig(bool front)
        {
            VmxPhysicsDto c = VmxConfig.Cur;
            TireParameters p = new TireParameters();
            p.Bx = front ? c.tireBF : c.tireBR;
            p.By = front ? c.tireBYF : c.tireBYR;
            p.C = front ? c.tireCF : c.tireCR;
            p.E = front ? c.tireEF : c.tireER;
            p.Mu0 = front ? c.tireMuF : c.tireMuR;
            p.MuLat0 = front ? c.tireMuLatF : c.tireMuLatR;
            p.Fz0 = c.tireFz0;
            p.Ks = front ? c.tireKsF : c.tireKsR;
            p.N = front ? c.tireNF : c.tireNR;
            p.Sigma = front ? c.tireSigF : c.tireSigR;
            p.Floor = front ? c.tireFloorF : c.tireFloorR;
            return p;
        }
    }
}