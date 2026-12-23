// Модель шины (этап 3б, ТЗ §6.2): нелинейная кривая F(s) формата Magic
// Formula (Pacejka-стиль) с пиком и спадом:
//   F = D·sin(C·atan(B·s − E·(B·s − atan(B·s)))),  D = μ(Fz)·Fz
// где s — продольное скольжение κ (TireModel.Longitudinal) или угол
// постановки α (TireModel.Lateral) в осях колеса.
//
// Load sensitivity (§6.2): μ НЕ растёт линейно с нагрузкой. Форма
//   μ(Fz) = μ0·(Fz0/(Fz0 + Ks·Fz))^N
// физически: площадь пятна контакта растёт с нагрузкой сублинейно
// (приближение Герца — пятно ∝ √Fz), поэтому удельное трение на
// перегруженное колесо падает. При Fz=Fz0: μ=μ0·(1/(1+Ks))^N — близко
// к μ0 при малом Ks; рост Fz вдвое снижает μ на ~N·ln2 — плавный спад.
//
// Спад после вершины ограничен снизу: |F| ≥ Floor·D с знаком скольжения —
// кинетическое трение полностью проскальзывающего колеса (буксовка/
// блокировка) не падает до нуля, как это следует из одной sin-кривой
// на больших скольжениях. Знак силы — от знака s (не от знака sin-
// аргумента): при огромном κ аргумент уходит за π, а тяга не разворачивается.
//
// Комбинированное сцепление (§6.2): эллипс трения. Продольная и боковая
// силы делят один предел сцепления μ·Fz; у = sqrt((Fx/Fxmax)²+(Fy/Fymax)²)
// — загрузка контакта. При u>1 обе силы масштабируются на 1/u (эллипс —
// стандартная консервативная комбинация: вместо «сложной» комбинации
// Slip-формы с весовыми функциями; для игры эллипс даёт тот же эффект —
// торможение в повороте съедает боковой запас и наоборот).
using System;

namespace Vmx
{
    public static class TireModel
    {
        // μ(Fz): load sensitivity. Fz ≤ 0 — μ0 (сила и так нулевая)
        public static double Mu(double fz, TireParameters p)
        {
            if (fz <= 0) return p.Mu0;
            double t = p.Fz0 / (p.Fz0 + p.Ks * Math.Max(0, fz));
            return p.Mu0 * Math.Pow(t, p.N);
        }

        // μ боковой (та же load sensitivity, свой μ0)
        public static double MuLat(double fz, TireParameters p)
        {
            if (fz <= 0) return p.MuLat0;
            double t = p.Fz0 / (p.Fz0 + p.Ks * Math.Max(0, fz));
            return p.MuLat0 * Math.Pow(t, p.N);
        }

        // Форма Magic Formula при s→0 наклон B·C (линейная зона),
        // вершина при B·s ≈ 1/C·..., спад к |sin| осцилляциям при огромных
        // s — вызывающий код ограничивает s физически (κ ≤ ~8/v)
        public static double Shape(double s, double b, double c, double e)
        {
            double bs = b * s;
            double at = Math.Atan(bs);
            double inner = bs - e * (bs - at);
            return Math.Sin(c * inner);
        }

        // Положение вершины кривой: inner(Bs) = π/(2C), где
        // inner(Bs) = Bs − E·(Bs − atan(Bs)) — монотонно растёт при E<1.
        // Бисекция 40 итераций (~1 мкс): пол после пика (Floor) применяется
        // только на СПАДЕ (|B·s| > вершина) — на подъёме кривая сама проходит
        // через ноль при s=0, и пол там давал бы фиктивную силу на прямой
        public static double PeakBs(double c, double e)
        {
            double target = Math.PI / (2 * c);
            double lo = 0, hi = 1000;
            for (int i = 0; i < 40; i++)
            {
                double mid = 0.5 * (lo + hi);
                double inner = mid - e * (mid - Math.Atan(mid));
                if (inner < target) lo = mid; else hi = mid;
            }
            return 0.5 * (lo + hi);
        }

        // Сила по кривой: знак — от знака s (не от знака sin-аргумента: при
        // огромном s аргумент уходит за π, а сила не разворачивается);
        // mag — |shape| с полом Floor на спаде после вершины
        static double CurveForce(double s, double b, double c, double e, double floor)
        {
            double shape = Shape(s, b, c, e);
            double mag = Math.Abs(shape);
            if (mag < floor && Math.Abs(b * s) > PeakBs(c, e)) mag = floor;
            return mag;
        }

        // Масштаб спада за пик, в единицах κ (R2-9, план §9 эт.A.1)
        public const double DescendKappa = 0.25;

        // Продольная сила F(κ), Н. muScale/stiffScale — поправки покрытия
        // (TireSurface): μ-масштаб и жёсткость.
        // R2-9 (план §9 эт.A.1): нисходящая ветка после вершины — МОНОТОННАЯ
        // (экспоненциальный спад Floor + (1−Floor)·e^(−(κ−κ_пик)/0.25)), а не
        // защёлкивание |sin|: sin-форма Magic Formula валидна лишь до первого
        // экстремума, за пиком аргумент заворачивается и |sin| осциллирует
        // обратно к 1 — артефакт, при котором равновесие «T_net = r·F(δ)»
        // не имело единственного решения, а решатель слипа (WheelDynamics)
        // прыгал между ветвями синуса. Физически: сила проскальзывающей шины
        // монотонно спадает к уровню кинетического трения (Floor) — здесь же
        // и непрерывно на вершине (спад(κ_пик)=1=|Shape(κ_пик)|).
        // Боковая Lateral переведена на монотонный спад fix 23.12 (ниже) —
        // |sin|-защёлка на спаде подпитывала мотание руля/крена на 20 м/с.
        public static double Longitudinal(double kappa, double fz, TireParameters p,
            double muScale, double stiffScale)
        {
            double d = Mu(fz, p) * Math.Max(0, fz) * muScale;
            double b = p.Bx * stiffScale;
            double mag;
            double bsPeak = PeakBs(p.C, p.E);
            if (Math.Abs(b * kappa) > bsPeak)
            {
                double kap = Math.Abs(kappa);
                double kPeak = bsPeak / Math.Max(1e-9, b);
                mag = p.Floor + (1.0 - p.Floor) * Math.Exp(-(kap - kPeak) / DescendKappa);
                if (mag > 1.0) mag = 1.0;
            }
            else mag = Math.Abs(Shape(kappa, b, p.C, p.E));
            double sgn = kappa > 0 ? 1 : (kappa < 0 ? -1 : 0);
            return d * sgn * mag;
        }

        // Боковая сила F(α), Н. muLatScale — μ-масштаб покрытия.
        // fix 23.12 (зеркало R2-9 для боковой): нисходящая ветка после вершины
        // — МОНОТОННАЯ, а не защёлкивание |sin|. Замер (заезд игрока, t=24-34):
        // при α 0.4-0.76 рад |sin| осциллирует между полом 0.55 и пиком 1.0 —
        // сила то проваливается (52 Н), то всплывает, вместо гашения подпитывая
        // колебание руля/крена (мотание на 20 м/с). Монотонный спад к кинетическому
        // уровню (Floor) — физически корректно и одно-valued: равновесие единственно.
        // Непрерывность на вершине: спад(α_пик)=Floor+(1−Floor)=1=|Shape(α_пик)|.
        // Вершина α_пик=PeakBs/By≈0.129 рад (7.4°) при By=8,C=1.9,E=0.9 — не тронута.
        public static double Lateral(double alpha, double fz, TireParameters p, double muLatScale)
        {
            double d = MuLat(fz, p) * Math.Max(0, fz) * muLatScale;
            double b = p.By;
            double mag;
            double bsPeak = PeakBs(p.C, p.E);
            if (Math.Abs(b * alpha) > bsPeak)
            {
                double al = Math.Abs(alpha);
                double aPeak = bsPeak / Math.Max(1e-9, b);
                mag = p.Floor + (1.0 - p.Floor) * Math.Exp(-(al - aPeak) / DescendKappa);
                if (mag > 1.0) mag = 1.0;
            }
            else mag = Math.Abs(Shape(alpha, b, p.C, p.E));
            double sgn = alpha > 0 ? 1 : (alpha < 0 ? -1 : 0);
            return d * sgn * mag;
        }

        // Пределы для эллипса (пик кривой ≈ D при max|shape|≈1)
        public static double FxPeak(double fz, TireParameters p, double muScale, double stiffScale)
        {
            return Mu(fz, p) * Math.Max(0, fz) * muScale;
        }
        public static double FyPeak(double fz, TireParameters p, double muLatScale)
        {
            return MuLat(fz, p) * Math.Max(0, fz) * muLatScale;
        }

        // Загрузка контакта (эллипс): u ≤ 1 — запас есть, u > 1 — предел превышен
        public static double Util(double fx, double fy, double fxCap, double fyCap)
        {
            double ux = fxCap > 1e-6 ? Math.Abs(fx) / fxCap : 0;
            double uy = fyCap > 1e-6 ? Math.Abs(fy) / fyCap : 0;
            double u = Math.Sqrt(ux * ux + uy * uy);
            return double.IsNaN(u) ? 0 : u;
        }

        // Комбинация: при u>1 обе силы масштабируются на 1/u
        public static void Combine(ref double fx, ref double fy, double fxCap, double fyCap)
        {
            double u = Util(fx, fy, fxCap, fyCap);
            if (u > 1) { fx /= u; fy /= u; }
        }

        // fix 23.12 (снос боком): ЭЛИПС С ПРИОРИТЕТОМ БОКОВОЙ. При u>1
        // прежняя Combine масштабировала обе силы на 1/u — в связке
        // поворот+газ продольная составляющая (тяга) съедала предел, и
        // боковая сила (которая держит траекторию) резалась первой: мопед
        // сносил боком и не выходил из сноса (замер lab=corner:
        // peakTireUtil=2.006, latAccelCombined=43.9 против clean 5.8 м/с²,
        // servoRollT=-30.2° — райдер-серво бьётся со срывом). Новая
        // комбинация: боковая сохраняется до предела, продольная получает
        // остаток ёмкости (fx' = fxCap·sqrt(1−uy²)) — как у реальной шины,
        // где приcombined-slip просадка идёт в тягу/торможение, а не в
        // боковое сцепление. На прямой и на подъёме uy≈0 → fx не тронут
        // (горка и t20 не страдают); при чистом торможении ux-приоритет
        // не меняется (uy=0).
        public static void CombineLatPriority(ref double fx, ref double fy, double fxCap, double fyCap)
        {
            double uy = fyCap > 1e-6 ? Math.Abs(fy) / fyCap : 0;
            if (uy > 1) { fy /= uy; uy = 1; }
            double ux = fxCap > 1e-6 ? Math.Abs(fx) / fxCap : 0;
            if (ux * ux + uy * uy <= 1.0) return;
            double keep = Math.Sqrt(Math.Max(0.0, 1.0 - uy * uy));
            double fxMax = fxCap * keep;
            if (Math.Abs(fx) > fxMax) fx = (fx < 0 ? -1 : 1) * fxMax;
        }
    }
}