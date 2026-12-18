// Мопед — нативный юнити-транспорт: Rigidbody + собственный подвес на
// raycast'ах вместо транслита js-симуляции из voxel-mx.html. Подвеска
// (пружина+демпфер по нормали удара), тяга, тормоз и боковое сцепление —
// силы в контактных точках (AddForceAtPosition), поэтому тангаж/крен/полёт —
// настоящая физика Unity, а не эвристики. WheelCollider отброшен: на сетке
// земли 132 тыс. треугольников он давал ударные импульсы и кувырок при
// касании (замер: vAng ±13 rad/s с первого контакта).
// Bike остаётся фасадом состояния: сюда синхронизируются x/z/yaw/speed/air/
// slopeFwd и трюковые углы — из него читают бот, задачи, камера и HUD.
using System;
using UnityEngine;

namespace Vmx
{
    public class VmxVehicle : MonoBehaviour
    {
        public static VmxVehicle Inst;
        public Rigidbody rb;

        const double REST = 0.80;     // высота колёсной базы над землёй в покое
        const double LREST = 1.292;   // луч до земли в покое: comp_eq = mg/(2*KS)
        const double TRAVEL = 0.65;   // ход подвески до отбоя
        const double KS = 16000;      // пружина, Н/м на колесо
        const double CS = 2200;       // демпфер
        const double FMAX = 30000;    // предел силы подвески
        const double T0 = 2300;       // тяга заднего колеса, Н: спорт-эндурик
                                      // (просьба пользователя — «ускоряется
                                      // резче, 30-40 сил на вес ~100 кг»).
                                      // было 1650 — на грунте стартовое a ~9.3
                                      // м/с²; стало ~12.7, пробуксовка на
                                      // старте есть и это нормально (эндуро)
        const double VMAX = 26;       // м/с, на которой тяга заканчивается
        const double BRK = 2600;      // тормоз, Н
        const double LATK = 10.0;     // боковое сцепление, 1/с: скорость догоняет
                                      // курс за ~0.1 с — траектория слегка идёт
                                      // за передним колесом без дрифта (было 5 —
                                      // на повороте курс уходил быстрее и байк
                                      // скользило боком)
        const double STEER_Y = 1.6;   // базовая угловая скорость руления
        const double AIR_PITCH = 60;  // тангаж в воздухе (трюки), Н·м
        const double AIR_ROLL = 45;   // крен в воздухе (вип), Н·м
        const double WBASE = 0.80;    // колёсная база: перед/зад

        double steerSm;
        double prevYaw;               // курс предыдущего шага: ω для наклона в повороте
        bool driftWas;                // фронт срыва сцепления: звук сноса один раз
        bool prevAir;
        double lastVy;
        bool bootLogged;
        public bool gF, gR;           // касания лучей в этом шаге

        public static GameObject BuildRig(Transform root)
        {
            GameObject go = new GameObject("bikeRig");
            go.transform.SetParent(root, false);
            VmxVehicle v = go.AddComponent<VmxVehicle>();
            Inst = v;
            v.rb = go.AddComponent<Rigidbody>();
            v.rb.mass = 150;
            v.rb.centerOfMass = new Vector3(0, -0.30f, 0);
            v.rb.angularDamping = 1.5f;
            v.rb.collisionDetectionMode = CollisionDetectionMode.Continuous;
            v.rb.maxAngularVelocity = 14;
            return go;
        }

        // телепорт (спавн, респаун, портаж обратно): позиция+курс, скорости в ноль
        public void Place(double x, double z, double yaw)
        {
            double gh = World.HAt(x, z);
            rb.position = new Vector3((float)x, (float)(gh + REST + 0.05), (float)z);
            rb.rotation = Quaternion.Euler(0, (float)(yaw * 180 / Math.PI), 0);
            rb.velocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            rb.isKinematic = Sim.bike.onFoot;
            steerSm = 0;
            prevAir = false;
            Sim.bike.whAng = 0; Sim.bike.whVel = 0; Sim.bike.wShift = 0;
            Sim.bike.drift = 0; Sim.bike.suspV = 0; Sim.bike.prevSpd = 0; Sim.bike.aLong = 0;
            Sim.bike.loadF = 0.45; Sim.bike.loadR = 0.55;
            SyncBike();
            prevYaw = Sim.bike.yaw;   // после телепорта курса дельты нет — спайка ω не лезет
        }

        public void DampSpeed(double f) { rb.velocity = new Vector3(rb.velocity.x * (float)f, rb.velocity.y, rb.velocity.z * (float)f); }
        public void KickBack(double v)
        {
            double fx = Math.Sin(Sim.bike.yaw), fz = Math.Cos(Sim.bike.yaw);
            rb.velocity = new Vector3((float)(fx * -v), rb.velocity.y, (float)(fz * -v));
        }
        public void PushTo(double x, double z)
        {
            rb.position = new Vector3((float)x, rb.position.y, (float)z);
        }

        void FixedUpdate()
        {
            Bike b = Sim.bike;
            if (Sim.state != "play") { SyncBike(); return; }
            double dt = Time.fixedDeltaTime;
            if (b.onFoot) { WalkStep(b, dt); SyncBike(); return; }
            if (rb.isKinematic) rb.isKinematic = false;

            bool gas = Sim.CurGas(), brake = Sim.CurBrake();
            double steer = Sim.CurSteer(), lean = Sim.CurLean();
            // клавиши дискретны: руль сглаживаем, тап даёт подруливание,
            // удержание — плавный доворот
            steerSm += (steer - steerSm) * Math.Min(1, dt * 10);
            if (b.crashT > 0) { gas = false; brake = false; steerSm = 0; }

            Vector3 up = rb.transform.up, fwd = rb.transform.forward, right = rb.transform.right;
            // ---- подвеска: два луча ВНИЗ ПО МИРУ от положений колёс.
            // Вдоль оси байка лучи уходят вбок после крена, и мопед
            // проваливался сквозь землю (замеры boot11–sign1) ----
            gF = Physics.Raycast(rb.position + fwd * (float)WBASE + up * 0.4f, Vector3.down, out RaycastHit hf, 2.5f);
            gR = Physics.Raycast(rb.position - fwd * (float)WBASE + up * 0.4f, Vector3.down, out RaycastHit hr, 2.5f);
            // «на земле» — только в пределах хода подвески: прыжок выше 1.5 м
            // должен считаться полётом для трюков
            bool grounded = (gF && hf.distance < 1.5f) || (gR && hr.distance < 1.5f);
            double vnF = (gF && hf.distance < 1.5f) ? ApplySusp(hf) : 0;
            double vnR = (gR && hr.distance < 1.5f) ? ApplySusp(hr) : 0;
            // C3: скорость удара подвески — мелкая тряска камеры; в воздухе
            // только затухает
            double suspImp = Math.Max(Math.Abs(vnF), Math.Abs(vnR));
            b.suspV = Math.Max(b.suspV * Math.Max(0, 1 - dt * 5), grounded ? suspImp : 0);
            // страховка от погружения: грубый меш-коллайдер в низинах выше
            // World.HAt, и установка не должна проваливаться в него
            if (grounded)
            {
                float topY = gF ? hf.point.y : hr.point.y;
                if (gR && hr.point.y > topY) topY = hr.point.y;
                if (rb.position.y < topY + 0.15f)
                {
                    // диагностика «врезаюсь в невидимое»: сильный сноп —
                    // телепорт вверх, это удар; пишем в лог с координатой
                    float dy = topY + 0.15f - rb.position.y;
                    if (dy > 0.25f)
                        Debug.Log("SNAP dy=" + dy.ToString("F2") + " at " +
                                  rb.position.x.ToString("F0") + "," + rb.position.z.ToString("F0"));
                    Vector3 p = rb.position;
                    p.y = topY + 0.15f;
                    rb.position = p;
                    Vector3 vv = rb.velocity;
                    if (vv.y < 0) { vv.y = 0; rb.velocity = vv; }
                }
            }

            int surf = World.SurfaceIdx(rb.position.x, rb.position.z);
            double grip = World.SURF_GRIP[surf];
            double drag = World.SURF_DRAG[surf];
            double gh = World.HAt(rb.position.x, rb.position.z);
            bool inWater = gh < World.SEA;
            double health = 1 - 0.4 * b.damage;
            // вода: был коэффициент 0.5 и +0.8drag — байк полз 0.6 м/с и не
            // выезжал из озера; 0.75 и +0.35 — вода тормозит, но не парализует
            double maxSpd = Sim.SPEED_MAX0 * health * (inWater ? 0.75 : 1);
            double spd = Vector3.Dot(rb.velocity, fwd);
            // ---- хард-эндуро градиенты: уклон по курсу и по правому борту
            // (боковой склон толкает байк вниз скатом — баланс держат Q/E) ----
            V2 gr = World.GradAt(rb.position.x, rb.position.z);
            double fx0 = fwd.x, fz0 = fwd.z;
            double fl = Math.Sqrt(fx0 * fx0 + fz0 * fz0); if (fl < 1e-6) fl = 1;
            fx0 /= fl; fz0 /= fl;
            double rx0 = right.x, rz0 = right.z;
            double rl = Math.Sqrt(rx0 * rx0 + rz0 * rz0); if (rl < 1e-6) rl = 1;
            rx0 /= rl; rz0 /= rl;
            double slF = gr.x * fx0 + gr.z * fz0;
            double latG = gr.x * rx0 + gr.z * rz0;

            // ---- C2: продольный перенос веса. Под газом зад приседает и
            // получает больше сцепления, под тормозом нос — перед разгружается
            // на спуске и срывается раньше. Визуал подвески (comp) уже даёт
            // тангаж рамы; здесь — только пределы тяги и washout ----
            double aLong = M.Clamp((spd - b.prevSpd) / Math.Max(dt, 1e-4), -12, 12);
            b.prevSpd = spd;
            b.aLong += (aLong - b.aLong) * Math.Min(1, dt * 8);
            // доля веса: ΔN/W = a·h_cg/(WBASE·g), h_cg 0.6 м (ЦМ ниже оси
            // на 0.3, колёсная база 0.8); статика 0.55/0.45 — зад гружёнен
            double shift = M.Clamp(b.aLong * 0.6 / (WBASE * 9.8), -0.35, 0.35);
            b.loadR = M.Clamp(0.55 + shift, 0.15, 0.95);
            b.loadF = M.Clamp(0.45 - shift, 0.05, 0.85);

            // ---- тяга и тормоз: сила по курсу в ЦМ. В контактных точках
            // плечи давали тангаж-кувырок при старте (замер sign1) ----
            b.slip = 0;
            if (grounded)
            {
                if (gas && b.crashT <= 0)
                {
                    // срез тяги квадратичный: линейный (1-spd/VMAX) душил уже
                    // на 8 м/с (67% тяги) и потолок прямой выходил ~30 км/ч
                    // даже на идеальной плоскости (замер 124)
                    // ползажа сцепления смягчена (0.35+0.65 → 0.5+0.5): спорт-
                    // эндурик на траве/песке должен тянуть, а не ползти
                    double tq = T0 * health * (0.5 + 0.5 * grip) * M.Clamp(1 - Math.Pow(M.Clamp(Math.Max(0, spd) / VMAX, 0, 1), 2), 0.25, 1);
                    // пробуксовка заднего колеса: требуемая тяга против предела
                    // сцепления (покрытие + уклон). На глине/снегу/крутяке колесо
                    // крутится быстрее земли, тяга падает — газ надо дозировать
                    // штраф за уклон смягчён (0.55→0.35): на пологом склоне
                    // гравитация и так ест тягу, двойной штраф ползил байк.
                    // Доля веса на заднем колесе динамическая (C2): под газом
                    // зад приседает и тянет с большим зацепом, под тормозом
                    // разгружается — пробуксовка честнее
                    double maxTrac = grip * rb.mass * 9.8 * M.Clamp(1 - Math.Max(0, slF) * 0.35, 0.25, 1)
                                   * M.Clamp(0.35 + 1.2 * b.loadR, 0.35, 1.25);
                    b.slip = M.Clamp(tq / maxTrac - 1, 0, 1);
                    tq *= 1 - 0.25 * b.slip;
                    // на курге тяга — по горизонту: с fwd.y~0.9 (60°) вертикальная
                    // составляющая 2000 Н против веса 1470 Н поднимала мопед в воздух
                    Vector3 driveDir = fwd;
                    if (b.whAng > 0.05)
                    {
                        Vector3 fh = new Vector3(fwd.x, 0, fwd.z);
                        if (fh.sqrMagnitude > 1e-6f) driveDir = fh.normalized;
                    }
                    rb.AddForce(driveDir * (float)tq);
                }
                if (brake)
                {
                    Vector3 hv = rb.velocity; hv.y = 0;
                    double sl = hv.magnitude;
                    if (sl > 0.2)
                    {
                        Vector3 bd = -hv / (float)sl;
                        rb.AddForce(bd * (float)(BRK * 1.6));
                    }
                }
                // боковое сцепление: гасим скользок вбок, но с пределом по
                // покрытию (MU_LAT): на грязи/снегу/воде предел низкий —
                // байк валит в повороте (дрифт), на траве/грунте держит как
                // раньше (потолок выше прежней силы при типичных lat)
                double lat = Vector3.Dot(rb.velocity, right);
                double fLat = lat * rb.mass * LATK;
                double maxLat = World.MU_LAT[surf] * rb.mass * 9.8 * 1.2;
                bool overGrip = Math.Abs(fLat) >= maxLat - 1e-6 && Math.Abs(lat) > 0.6;
                fLat = M.Clamp(fLat, -maxLat, maxLat);
                rb.AddForce(-right * (float)fLat);
                // drift для камеры/звука: превышение сцепления, сглаженное
                b.drift += ((overGrip ? 1 : 0) - b.drift) * Math.Min(1, dt * 5);
                if (overGrip && !driftWas) Sim.Sfx("drift");
                driftWas = overGrip;
            }
            // глохнет только на серьёзном уклоне (0.55 = порог портажа бота):
            // на 0.45 бот запинался в STALL-цикл, не включая портаж
            if (grounded && gas && b.crashT <= 0 && slF > 0.55 && Math.Abs(spd) < 1.2) b.bogT += dt;
            else b.bogT = 0;
            if (b.bogT > 1.4)
            {
                b.bogT = 0; b.crashT = 0.9; Sim.AddDamage(0.02);
                Sim.shake = Math.Min(1, Sim.shake + 0.3); Sim.Sfx("crash");
                Sim.Log("STALL sl=" + slF.ToString("F2"));
                Debug.Log("HIT stall sl=" + slF.ToString("F2") + " at " + b.x.ToString("F0") + "," + b.z.ToString("F0"));
            }
            // баланс бокового склона: градиент кренит байк в низ ската, Q/E
            // держат; не удержали — падение на бок (мягкое: crashT, чекпоинт жив)
            if (grounded && !prevAir && b.crashT <= 0)
            {
                // Настоящая мёртвая зона: слабый склон (|latG|<0.35) баланс НЕ
                // копил. Было Sign(latG)*(|latG|-0.35)*0.9 — на слабом склоне
                // множитель (|latG|-0.35) отрицательный, и Sign давал обратный
                // знак: толчок до +0.29/сек, байк падал на любой волнистой
                // земле — «врезаюсь в невидимое»: в логе 7/7 HIT tilt при
                // lat=-0.03..-0.09. На слабых склонах баланс теперь ещё и
                // стекает к нулю, а копится только на крутом склоне >0.35
                double push = Math.Sign(latG) * Math.Max(0, Math.Abs(latG) - 0.35) * 0.9;
                b.balance += dt * (push - lean * 1.4);
                if (Math.Abs(latG) < 0.35) b.balance *= Math.Max(0, 1 - dt * 1.5);
                b.balance = M.Clamp(b.balance, -1.4, 1.4);
                if (Math.Abs(b.balance) > 1)
                {
                    b.balance = 0; b.crashT = 1.3; Sim.AddDamage(0.06);
                    Sim.shake = Math.Min(1, Sim.shake + 0.5); Sim.Sfx("crash");
                    Sim.Log("TILT lat=" + latG.ToString("F2"));
                    Debug.Log("HIT tilt lat=" + latG.ToString("F2") + " at " + b.x.ToString("F0") + "," + b.z.ToString("F0"));
                }
            }
            else b.balance *= Math.Max(0, 1 - dt * 2);
            // срыв передней на крутом спуске без тормоза: боковой кик + падение.
            // Порог по загрузке передней (C2): разгруженный перед срывается
            // раньше (крутяк/вес назад), загруженный — держит
            double washSl = -(0.85 + (b.loadF - 0.45) * 0.6);
            if (grounded && !brake && slF < washSl && spd > 8) b.washT += dt;
            else b.washT = Math.Max(0, b.washT - dt * 1.5);
            if (b.washT > 0.7)
            {
                b.washT = 0; b.crashT = 1.0; Sim.AddDamage(0.04);
                rb.AddForce(right * (float)(2.5 * rb.mass * (latG >= 0 ? 1 : -1)));
                Sim.shake = Math.Min(1, Sim.shake + 0.4); Sim.Sfx("crash");
                Sim.Log("WASHOUT sl=" + slF.ToString("F2"));
                Debug.Log("HIT washout veh sl=" + slF.ToString("F2") + " at " + b.x.ToString("F0") + "," + b.z.ToString("F0"));
            }
            // ритм камней: бугристость грунта впереди — отклонение от линейного
            // наклона (на ровном склоне dev≈0: первый замер считал наклон и
            // душил скорость до 4 м/с на любом подъёме), сопротивление и
            // микро-подскок вместо отскока подвески
            double rough = 0;
            if (grounded)
            {
                double h1 = World.HAt(rb.position.x + fx0 * 2, rb.position.z + fz0 * 2);
                double h2 = World.HAt(rb.position.x + fx0 * 4, rb.position.z + fz0 * 4);
                double h3 = World.HAt(rb.position.x + fx0 * 6, rb.position.z + fz0 * 6);
                double trend = (h3 - h1) / 4;
                double dev = Math.Abs(h2 - (gh + trend * 2)) * 2
                           + (Math.Abs(h1 - (gh + trend)) + Math.Abs(h3 - (gh + trend * 3))) * 0.7;
                rough = M.Clamp(dev - 0.5, 0, 2);
                // C3: ритм камней идёт и в подвеску — часть бугристости
                // тратится на вертикальную силу (подбрасывание над кочками),
                // а не только в сопротивление
                if (rough > 0.01) rb.AddForce(Vector3.up * (float)(rough * rb.mass * 0.6));
                // микро-хоп убран: подбрасывал байк на бугристом грунте раз в
                // 1.2 с (hopT) — ощущалось как «спотыкания обо что-то
                // невидимое»; шероховатость теперь только в сопротивлении
                b.hopT = Math.Max(0, b.hopT - dt);
            }
            // сопротивление: покрытие, холостой выбег, вода, ритм камней
            double k = drag * Sim.DRAGK + (gas ? 0 : 1.3) + (inWater ? 0.35 : 0) + rough * 0.10;
            Vector3 hv2 = rb.velocity; hv2.y = 0;
            rb.AddForce(-hv2 * (float)(rb.mass * k));
            if (spd > maxSpd && b.whAng < 0.3)   // на курге fwd задран — срез не перенаправляем вверх
            {
                Vector3 v = rb.velocity;
                Vector3 latv = v - fwd * (float)spd;
                rb.velocity = fwd * (float)maxSpd + latv * 0.9f;
            }

            // ---- руль + выравнивание на земле ----
            if (grounded && b.crashT <= 0)
            {
                // угловую скорость оставляем только вокруг вертикали:
                // крен/тангаж на земле не накапливаются (без кувырков)
                Vector3 av = rb.angularVelocity;
                rb.angularVelocity = up * Vector3.Dot(av, up);
                // как в JS-прототипе (voxel-mx.html:1653): grip0 = |spd|/2.5
                // БЕЗ пола 0.35 — пол заставлял байк крутиться на месте при
                // нажатом руле («стою, жму поворот и кречусь»). На месте курс
                // не крутится; заехал — руль работает сразу
                double grip0 = M.Clamp(Math.Abs(spd) / 2.5, 0, 1);
                double sign = spd >= 0 ? 1 : -1;
                double yawRate = steerSm * STEER_Y * grip0 / (1 + Math.Abs(spd) * 0.08) * sign;
                Quaternion steerQ = Quaternion.Euler(0, (float)(yawRate * dt * 180 / Math.PI), 0);
                Vector3 fFlat = Vector3.ProjectOnPlane(fwd, Vector3.up);
                if (fFlat.sqrMagnitude > 1e-6f)
                {
                    // плавно ставим байк горизонтально, руль — вокруг мировой вертикали
                    Quaternion lvl = Quaternion.LookRotation(fFlat.normalized, Vector3.up);
                    rb.MoveRotation(steerQ * Quaternion.Slerp(rb.rotation, lvl, (float)Math.Min(1, dt * 8)));
                }
                else rb.MoveRotation(steerQ * rb.rotation);
            }

            // ---- курвы и перенос веса (просьба игрока: «в высокий подъем и
            // даешь много газа — мопед встаёт на заднее колесо; continue давить
            // газ — опрокинется назад»; ↑/↓ стрелки — вес вперёд/назад).
            // Баланс моментов вокруг контакта заднего колеса: крутящий момент
            // газа (растёт с крутизной подъёма и с весом назад, гасится весом
            // вперёд и тормозом) против гравитации. whAng — реальный тангаж:
            // применяется поворотом вокруг заднего колеса, переднее колесо
            // уходит из земли (gF=false), заднее остаётся. На пологом газ
            // момент меньше гравитации — курга не происходит, только в подъём ----
            double wIn = Sim.CurWeight();
            b.wShift += (wIn - b.wShift) * Math.Min(1, dt * 6);
            double whTorque = 0;
            if (grounded && gas && b.crashT <= 0)
            {
                double climbN = M.Clamp(slF / 0.6, 0, 1);   // высокий подъем: уклон 0.6 ≈ 31°
                double wBack = M.Clamp(-b.wShift, 0, 1);
                double wFore = M.Clamp(b.wShift, 0, 1);
                whTorque = 0.5 + 1.5 * climbN + 1.0 * wBack - 1.3 * wFore;
            }
            if (grounded && brake) whTorque -= 0.6;          // тормоз давит морду вниз
            double whGrav = 1.1 * Math.Cos(b.whAng) + 0.15; // гравитация: 1.25 при 0°, слабеет с ростом
            b.whVel += (whTorque - whGrav) * 1.8 * dt;
            b.whVel *= Math.Max(0, 1 - dt * 1.5);
            b.whAng += b.whVel * dt;
            if (b.whAng <= 0) { b.whAng = 0; if (b.whVel < 0) b.whVel = 0; }
            if (b.whAng > 1.4) b.whAng = 1.4;
            // опрокидывание назад: задрал выше ~60° под газом — мопед валится на спину
            if (b.whAng > 1.05 && b.crashT <= 0)
            {
                b.crashT = 1.5; Sim.AddDamage(0.07);
                b.whVel = Math.Max(b.whVel, 1.2);   // докручивает назад, газ уже срезан
                Sim.shake = Math.Min(1, Sim.shake + 0.5); Sim.Sfx("crash");
                Sim.Log("LOOP wh=" + b.whAng.ToString("F2"));
                Debug.Log("HIT loop wh=" + b.whAng.ToString("F2") + " at " + b.x.ToString("F0") + "," + b.z.ToString("F0"));
            }
            // приложить тангаж вокруг заднего колеса (pivot — заднее колесо)
            if (grounded && b.whAng > 0.004)
            {
                Vector3 ff = rb.transform.forward;
                Vector3 fFlatW = Vector3.ProjectOnPlane(ff, Vector3.up);
                if (fFlatW.sqrMagnitude > 1e-6f)
                {
                    Vector3 rH = Vector3.Cross(Vector3.up, fFlatW.normalized).normalized;
                    // отрицательный угол вокруг правого борта = нос вверх
                    Quaternion q = Quaternion.AngleAxis((float)(-b.whAng * 180 / Math.PI), rH);
                    Vector3 pivot = rb.position - ff * (float)WBASE;
                    Vector3 off = rb.position - pivot;
                    rb.MoveRotation(q * rb.rotation);
                    rb.position = pivot + q * off;
                }
            }

            // ---- прыжок убран по просьбе игрока (space в меню — старт) ----
            Sim.pk.jump = false;

            // ---- полёт и приземления ----
            if (!grounded)
            {
                if (!prevAir) { b.airT = 0; b.airPeak = 0; b.flipRot = 0; b.whipRot = 0; b.lastAir = b.runT; }
                prevAir = true;
                // в воздухе курга не растёт: тангаж гаснет (визуал полёта — flipRot)
                b.whAng *= Math.Max(0, 1 - dt * 2);
                b.whVel *= Math.Max(0, 1 - dt * 4);
                b.drift *= Math.Max(0, 1 - dt * 3);
                b.airT += dt;
                b.flipRot += lean * 4.6 * dt;
                b.whipRot -= steerSm * 2.2 * dt;   // тот же знак, что у наземного наклона
                if (Math.Abs(steerSm) < 1e-9) b.whipRot -= b.whipRot * Math.Min(1, dt * 3);
                if (b.yOff > b.airPeak) b.airPeak = b.yOff;
                lastVy = rb.velocity.y;
                rb.AddRelativeTorque(new Vector3((float)(lean * AIR_PITCH), 0, (float)(-steerSm * AIR_ROLL)) * (float)(dt * 10));
            }
            else if (prevAir)
            {
                prevAir = false;
                double impact = Math.Max(0, -lastVy);
                Sim.TrickLand(b);
                Sim.Log("FLY peak=" + b.airPeak.ToString("F1") + " airT=" + b.airT.ToString("F1") + " sp=" + spd.ToString("F1"));
                // C3: лёгкая тряска и на средних приземлениях (от lastVy);
                // damage и сильный сноп — по-прежнему от 6.5 м/с
                if (impact > 3.5 && impact <= 6.5)
                    Sim.shake = Math.Min(1, Sim.shake + (impact - 3.5) * 0.04);
                if (impact > 6.5)
                {
                    Sim.AddDamage((impact - 6.5) * 0.022);
                    Sim.shake = Math.Min(1, Sim.shake + (impact - 6.5) * 0.06);
                    Sim.Sfx("land");
                }
            }

            // застревание под газом/тормозом: 8 с без сдвига больше 4 м — респаун
            if ((gas || brake) && !nearWB(b))
            {
                double sdx = b.x - b.stuckX, sdz = b.z - b.stuckZ;
                if (sdx * sdx + sdz * sdz < 16) b.stuckT += dt;
                else { b.stuckX = b.x; b.stuckZ = b.z; b.stuckT = 0; }
                if (b.stuckT > 8) Sim.Respawn("ЗАСТРЯЛ");
            }
            else b.stuckT = 0;

            SyncBike();
            if (!bootLogged && Time.time > 3)
            {
                bootLogged = true;
                Debug.Log("VEH boot rbY=" + rb.position.y.ToString("F2") +
                          " gh=" + World.HAt(rb.position.x, rb.position.z).ToString("F2") +
                          " gf=" + gF + " gr=" + gR +
                          " vY=" + rb.velocity.y.ToString("F2") +
                          " vAng=" + rb.angularVelocity.ToString("F2"));
            }
        }

        // пружина+демпфер вдоль нормали удара; приложена в ЦМ — асимметрия
        // колёс на склоне не крутит риг в крене (тангаж дают тяга/тормоз).
        // Возвращает нормальную скорость удара (для тряски камеры, C3)
        double ApplySusp(RaycastHit hit)
        {
            // Направление силы — из аналитического билинейного градиента
            // (World.GradAt), а не hit.normal: меш-коллайдер 2 м гранёный,
            // и на скорости направление подвески скакало рёбрами граней —
            // «периодические спотыкания» на бугристом грунте. Луч — только
            // детект контакта, сила — по гладкой поверхности (визуал тоже
            // билинея 1 м, физика и картинка совпадают).
            V2 g = World.GradAt(hit.point.x, hit.point.z);
            Vector3 n = new Vector3((float)-g.x, 1f, (float)-g.z).normalized;
            double comp = M.Clamp(LREST - hit.distance, 0, TRAVEL);
            Vector3 vp = rb.GetPointVelocity(hit.point);
            double vn = Vector3.Dot(vp, n);
            double f = KS * comp - CS * vn;
            // C3: отбойник — последние 20% хода жёсткость растёт квадратично,
            // подвеска пробивается туго вместо провала сквозь меш
            if (comp > TRAVEL * 0.8)
            {
                double x = (comp - TRAVEL * 0.8) / (TRAVEL * 0.2);
                f += 24000 * x * x;
            }
            f = M.Clamp(f, 0, FMAX * 1.6);
            rb.AddForce(n * (float)f);
            return vn;
        }

        // портаж: пешком рядом с байком — rb кинематический
        void WalkStep(Bike b, double dt)
        {
            rb.isKinematic = true;
            bool gas = Sim.CurGas(), brake = Sim.CurBrake();
            double steer = Sim.CurSteer();
            if (b.crashT > 0) { gas = false; brake = false; steer = 0; }
            b.yaw += steer * 1.8 * dt;
            double wIn = (gas ? 1 : 0) - (brake ? 1 : 0);
            double wfx = Math.Sin(b.yaw), wfz = Math.Cos(b.yaw);
            double nx = M.Clamp(b.x + wfx * wIn * 2.6 * dt, -1004, 1004);
            double nz = M.Clamp(b.z + wfz * wIn * 2.6 * dt, -1004, 1004);
            rb.MovePosition(new Vector3((float)nx, (float)(World.HAt(nx, nz) + REST + 0.5), (float)nz));
            rb.rotation = Quaternion.Euler(0, (float)(b.yaw * 180 / Math.PI), 0);
            b.x = nx; b.z = nz;
            b.speed = 0; b.slip = 0; b.wheelie = 0; b.airT = 0; b.stuckT = 0; b.vy = 0; b.air = false;
            b.balance = 0; b.bogT = 0; b.washT = 0; b.whAng = 0; b.whVel = 0; b.wShift = 0;
            b.drift = 0; b.suspV = 0; b.prevSpd = 0; b.aLong = 0; b.loadF = 0.45; b.loadR = 0.55;
            b.prevGh = World.HAt(nx, nz); b.groundY = b.prevGh; b.yOff = 0;
            V2 gW = World.GradAt(nx, nz);
            b.slopeFwd = gW.x * wfx + gW.z * wfz;
        }

        static bool nearWB(Bike b)
        {
            double dx = b.x - World.WBENCH.x, dz = b.z - World.WBENCH.z;
            return dx * dx + dz * dz < 12.25;
        }

        // фасад состояния: всё, что читают бот/задачи/камера/HUD
        public void SyncBike()
        {
            Bike b = Sim.bike;
            b.x = rb.position.x; b.z = rb.position.z;
            b.yaw = rb.rotation.eulerAngles.y * Math.PI / 180;
            Vector3 fwd = rb.transform.forward;
            b.speed = Vector3.Dot(rb.velocity, fwd);
            b.groundY = World.HAt(b.x, b.z);
            b.yOff = Math.Max(0, rb.position.y - b.groundY - REST);
            b.vy = rb.velocity.y;
            b.air = !(gF || gR);
            V2 g = World.GradAt(b.x, b.z);
            double fx = Math.Sin(b.yaw), fz = Math.Cos(b.yaw);
            b.slopeFwd = g.x * fx + g.z * fz;
            double dt = Time.fixedDeltaTime;
            // наклон в поворот по физике: tan(θ)=v·ω/g. Стоя нет наклона (v≈0),
            // на скорости большой (v=10, ω≈0.9 → ~40°); раньше цель брали от
            // клавиш — байк кренился и на месте. ω — дельта курса с разворотом
            // через ±π. Знак: правый поворот (ω>0) → цель отрицательная, т.к.
            // положительный z-Euler в Unity поднимает правый бок
            double dyaw = b.yaw - prevYaw;
            if (dyaw > Math.PI) dyaw -= 2 * Math.PI;
            if (dyaw < -Math.PI) dyaw += 2 * Math.PI;
            prevYaw = b.yaw;
            // Наклон ПРОПОРЦИОНАЛЕН скорости (просьба игрока): чем выше скорость,
            // тем выше наклон; на низкой — минимальный. spdF: 0.1 на месте,
            // 1.0 от 12 м/с. Коэффициент 0.7 и потолок ±0.6 — убавка по просьбе
            // игрока («сильно наклоняется»): было 1.25 и ±0.85 → до 41° крена,
            // стало до ~29°, на скорости ~7 м/с вдвое меньше прежнего
            double spdF = M.Clamp(Math.Abs(b.speed) / 12.0, 0.1, 1.0);
            double leanT = b.crashT > 0 ? 0
                : (-Math.Atan(Math.Abs(b.speed) * (dyaw / dt) / 9.8) * 0.7 - Sim.CurLean() * 0.35) * spdF;
            b.leanVis += (M.Clamp(leanT, -0.6, 0.6) - b.leanVis) * Math.Min(1, dt * 7);
            double pitch = Math.Asin(M.Clamp(fwd.y, -1, 1));
            b.wheelie += (M.Clamp(pitch / 0.6, 0, 0.42) - b.wheelie) * Math.Min(1, dt * 6);
            double sfT = (Sim.CurBrake() ? 1 : 0) * Math.Min(1, Math.Abs(b.speed) / 13) * 0.13;
            double srT = (Sim.CurGas() ? 1 : 0) * Math.Min(1, Math.Abs(b.speed) / 9) * 0.11;
            b.sf += (sfT - b.sf) * Math.Min(1, dt * 8);
            b.sr += (srT - b.sr) * Math.Min(1, dt * 8);
        }
    }
}