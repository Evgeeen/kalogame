// Пропсы (коллизии с деревьями/камнями/постройками): пространственный хэш позиций.
// Перенесены из VmxMesh.cs (Game) в сборку Vmx.Physics на этапе 2 (ТЗ §28.4):
// Sim.props (VmxPhysics.cs) и краши о пропы живут в физике, а PropHash —
// её вход; без переноса получился бы цикл Vmx.Physics ↔ Vmx.Game.
// Классы не изменены (namespace Vmx, поля и методы те же).
using System;
using System.Collections.Generic;

namespace Vmx
{
    public class Prop { public double x, z, r; }

    public class PropHash
    {
        readonly Dictionary<long, List<Prop>> map = new Dictionary<long, List<Prop>>();
        public void Add(double x, double z, double r)
        {
            long k = (long)Math.Floor(x / 8) * 100003 + (long)Math.Floor(z / 8);
            if (!map.TryGetValue(k, out List<Prop> a)) { a = new List<Prop>(); map[k] = a; }
            for (int i = 0; i < a.Count; i++) if (Math.Abs(a[i].x - x) < 1 && Math.Abs(a[i].z - z) < 1) return;
            a.Add(new Prop { x = x, z = z, r = r });
        }
        public void Near(double x, double z, Action<Prop> fn)
        {
            int gx = (int)Math.Floor(x / 8), gz = (int)Math.Floor(z / 8);
            for (int i = -1; i <= 1; i++)
                for (int j = -1; j <= 1; j++)
                {
                    if (map.TryGetValue((long)(gx + i) * 100003 + (gz + j), out List<Prop> a))
                        for (int k = 0; k < a.Count; k++) fn(a[k]);
                }
        }
    }
}