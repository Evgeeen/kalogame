// Порт математики из voxel-mx.html (секция «Математика»). Всё в double — как в JS.
using System;

namespace Vmx
{
    public struct V2 { public double x, z; public V2(double x, double z) { this.x = x; this.z = z; } }
    public struct SegDist { public double d, t; public SegDist(double d, double t) { this.d = d; this.t = t; } }

    public static class M
    {
        public static double Clamp(double v, double a, double b) { return v < a ? a : (v > b ? b : v); }
        public static int ClampI(int v, int a, int b) { return v < a ? a : (v > b ? b : v); }
        public static double Lerp(double a, double b, double t) { return a + (b - a) * t; }
        public static double Sstep(double t) { t = Clamp(t, 0, 1); return t * t * (3 - 2 * t); }

        // Parallel.For в Unity WebGL (однопоточный IL2CPP) на буте висел:
        // на WebGL тело выполняется обычным циклом, на десктопе — как раньше
        public static void PFor(int lo, int hi, Action<int> body)
        {
            if (UnityEngine.Application.platform == UnityEngine.RuntimePlatform.WebGLPlayer)
                for (int i = lo; i < hi; i++) body(i);
            else
                System.Threading.Tasks.Parallel.For(lo, hi, body);
        }
        public static double AngDiff(double a, double b)
        {
            double d = (a - b) % (2 * Math.PI);
            if (d > Math.PI) d -= 2 * Math.PI;
            if (d < -Math.PI) d += 2 * Math.PI;
            return d;
        }
        public static double AngWrap(double a) { return a - 2 * Math.PI * Math.Round(a / (2 * Math.PI)); }

        // hash2: 32-битная арифметика как Math.imul в JS
        public static int Seed;
        public static double Hash2(int ix, int iz)
        {
            unchecked
            {
                int n = Imul(ix + Seed, 374761393) + Imul(iz + Seed, 668265263);
                n = Imul(n ^ (int)((uint)n >> 13), 1274126177);
                uint u = (uint)(n ^ (int)((uint)n >> 16));
                return u / 4294967296.0;
            }
        }
        // 32-битное умножение с переполнением — как Math.imul в JS
        static int Imul(int a, int b) { return unchecked((int)((long)a * (long)b)); }

        public static double Vnoise(double x, double z)
        {
            int ix = (int)Math.Floor(x), iz = (int)Math.Floor(z);
            double fx = x - ix, fz = z - iz;
            double ux = fx * fx * (3 - 2 * fx), uz = fz * fz * (3 - 2 * fz);
            return Lerp(Lerp(Hash2(ix, iz), Hash2(ix + 1, iz), ux),
                        Lerp(Hash2(ix, iz + 1), Hash2(ix + 1, iz + 1), ux), uz);
        }
        public static double Fbm(double x, double z, int oct)
        {
            double s = 0, amp = 0.5, f = 1, norm = 0;
            for (int i = 0; i < oct; i++) { s += amp * Vnoise(x * f, z * f); norm += amp; f *= 2; amp *= 0.5; }
            return s / norm;
        }
        public static double Ridged(double x, double z, int oct)
        {
            double s = 0, amp = 0.5, f = 1, norm = 0;
            for (int i = 0; i < oct; i++)
            {
                double v = 1 - Math.Abs(2 * Vnoise(x * f, z * f) - 1);
                s += amp * v * v; norm += amp; f *= 2; amp *= 0.5;
            }
            return s / norm;
        }
        public static SegDist SegDist2(double px, double pz, double ax, double az, double bx, double bz)
        {
            double dx = bx - ax, dz = bz - az;
            double L2 = dx * dx + dz * dz;
            double t = L2 != 0 ? Clamp(((px - ax) * dx + (pz - az) * dz) / L2, 0, 1) : 0;
            double qx = ax + dx * t, qz = az + dz * t;
            return new SegDist(Math.Sqrt((px - qx) * (px - qx) + (pz - qz) * (pz - qz)), t);
        }
    }
}