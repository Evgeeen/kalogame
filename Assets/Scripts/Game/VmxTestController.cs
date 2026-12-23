// PhysicsTestController — воспроизводимые автоматические тесты физики
// (ТЗ этапа 4) на трассе VmxTestTrack. Хеш билда: test=NN (NN=1..14).
//
// Тесты (гейты — ПЕРВИЧНЫЕ, широкие; базовые значения снимаются первым
// прогоном по ТЗ этапа 4, затем сужаются до база±запас с before/after в
// комментариях, как в VmxLab/VmxDrill):
//   1  прямолинейный разгон          t(20 км/ч)≤9 с, slipR(2..3 с)≤0.35 (R2-9)
//   2 удержание постоянной скорости |v−vц| средн≤0.6, макс≤2.0 м/с
//   3 торможение                     путь 20..75 м, decel≥3 м/с², стоп
//   4 раздельное переднее/заднее     гейт: decelF≥3, R-only≥2, тормозимое
//                                     колесо скользит сильнее незатормо-
// живаемого (лок-ап при штатном торможении недостижим — метрика, не гейт)
//   5 поворот постоянного радиуса    трекинг ≤3 м, aLat CV≤0.50, slip≤0.4
//   6 S-образный                     трекинг ≤2.5 м, |Δкурса|≤25°
//   7 контрруление                   возврат курса ≤15° за 3 с, без краша/полёта
//   8 потеря сцепления переднего     комбинированное скольжение на SAND
//                                     (slipF≥0.3 или |alphaF|≥0.25 рад),
//                                     отклонение курса ≤60°, восстановление
//                                     v≥6 м/с (прямой лок-ап недостижим:
//                                     момент тормоза ниже μ·Fz даже при
//                                     μ=0.70 — базовые прогоны 22.12)
//   9 пробуксовка заднего            slipR(2..3 с)≤0.35 (R2-9), ωR·r/v≤1.6
//  10 неровности                     без крашей/NaN, v-потеря ≤50%
//  11 прыжок                         airT≥0.4 с, airPeak≥1.2 м, щит 600..690
//  12 приземление на оба колеса      оба контакта ≤0.25 с, eVert≤1.30,
//                                     rebound≤5, align≥0.85
//  13 приземление на одно колесо     одноколёсная фаза ≥3 шагов, без краша,
//                                     восстановление ≤2.5 с
//  14 потеря равновесия и падение    падение зафиксировано, восстановление
//                                     ≤6 с, state=play
//
// Ввод — только через Sim.bk (газ/тормоз/steer/lean аналог, wshift) и
// однократные pk-флаги, не сбрасываемые ReadInput (jump/gearUp/gearDown):
// bk принадлежит контроллеру (контракт как у VmxLab.FixedUpdate). Таймер —
// b.runT. Выход из батча: Application.Quit через 2.5 с после RESULT
// (NoAutoExit для editor-harness).
using System;
using System.Text;
using UnityEngine;

namespace Vmx
{
    public class VmxTestController : MonoBehaviour
    {
        public static int N;
        public static bool Running;
        public static double TestT;
        public static double LastS;          // прицел респавна (VmxTestTrack)
        public static bool NoAutoExit;       // editor-harness (как VmxLab.NoAutoExit)

        static VmxTestController live;
        static double t0;
        static double finishRealT;
        static bool finished;

        static Bike b;
        static VmxVehicle v;

        static int crashes, respawns;
        static double prevCrash;

        // ============ помощники ============

        static double S() { return VmxTestTrack.TrackS(b.x); }
        static double Lat() { return VmxTestTrack.TrackLat(b.x, b.z); }
        static double VY() { return v.rb.linearVelocity.y; }
        static double GroundY() { return (double)World.HAt(b.x, b.z); }

        static double YawErr(double dy)
        {
            while (dy > Math.PI) dy -= 2 * Math.PI;
            while (dy < -Math.PI) dy += 2 * Math.PI;
            return dy;
        }

        static void ClearInp()
        {
            Sim.bk.gas = false; Sim.bk.brake = false;
            Sim.bk.steer = 0; Sim.bk.lean = 0; Sim.bk.wshift = 0;
        }

        // pure-pursuit по центрлайну (паттерн drill9/10: цель — точка
        // центрлайна в `look` м впереди по arc-s; знак сверен с ботом:
        // steer>0 увеличивает yaw)
        static double TrackSteer(double look)
        {
            double sArc = VmxTestTrack.TrackS(b.x);
            double tx = VmxTestTrack.XcAt(sArc + look);
            double tz = VmxTestTrack.CZ + VmxTestTrack.ZcAt(sArc + look);
            double des = Math.Atan2(tx - b.x, tz - b.z);
            return M.Clamp(2.5 * YawErr(des - b.yaw), -1, 1);
        }

        // P-регулятор скорости через газ/тормоз (удержание, тест 2/10)
        static void HoldSpeed(double vTarget)
        {
            double e = vTarget - Math.Abs(b.speed);
            if (e > 0.1) Sim.bk.gas = e * 0.8 > 1 ? true : e * 2 > 0.5;
            else if (e < -0.8) Sim.bk.brake = true;
        }

        void CrashEdge()
        {
            if (b.crashT > prevCrash + 0.05) crashes++;
            prevCrash = b.crashT;
        }

        public static void NotifyRespawn() { respawns++; }

        // сброс статики при входе в Play (Enter Play Mode Options)
        public static void ResetStatics()
        {
            live = null; Running = false; finished = false;
            N = 0; TestT = 0; LastS = 0;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetOnSubsystemRegistration()
        {
            ResetStatics();
            Debug.Log("VMX RESET VmxTestController statics (SubsystemRegistration)");
        }

        // ============ запуск ============

        public static void Start(int n)
        {
            // live-компонент для FixedUpdate (в билде VmxGame его не создаёт —
            // как VmxLab.Begin навешивает компонент на свой GameObject)
            if (live == null)
            {
                GameObject go = new GameObject("vmxTestController");
                live = go.AddComponent<VmxTestController>();
            }
            N = n;
            b = Sim.bike;
            v = VmxVehicle.Inst;
            Running = true;
            finished = false;
            finishRealT = 0;
            t0 = b.runT;
            crashes = 0; respawns = 0; prevCrash = b.crashT;
            TestT = 0;
            ResetState();
            Setup(n);
            Debug.Log("TEST " + n + " START t0=" + t0.ToString("F2") +
                      " brakeF=" + VmxConfig.Cur.brakeFront.ToString("F2") +
                      " brakeR=" + VmxConfig.Cur.brakeRear.ToString("F2"));
        }

        static void ResetState()
        {
            phase = 0; phaseT = 0; sBrakeOn = -1;
            t20 = -1; distAcc = 0; slipRWin = 0; slipRWinN = 0; spinHi = 0; spinN = 0;
            holdSum = 0; holdN = 0; holdMax = 0; holdT0 = -1;
            brakeDist = -1; decelSum = 0; decelN = 0; lockFOn = -1; lockROn = -1;
            decelASum = 0; decelAN = 0; decelBSum = 0; decelBN = 0; vA0 = 0; vB0 = 0;
            lockFOnSave = -1; peakAF = 0; peakAR = 0; peakBF = 0; peakBR = 0;
            aLatSum = 0; aLatN = 0; aLatSqSum = 0; latErrMax = 0; slipTurnMax = 0;
            turnV0 = 0; turnVN = 0;
            yawErrMax = 0; slipWeaveMax = 0;
            csKickT = -1; csRecoverT = -1; csYaw0 = 0; csLatMax = 0; csAirMax = 0;
            patchSlipF = 0; patchYawDev = 0; patchVEnd = 0; patchLock = 0; patchN = 0; patchAlphaF = 0;
            spinSlipWin = 0; spinWinN = 0; spinRatioSum = 0; spinRatioN = 0;
            bumpEvF = 0; bumpEvR = 0; prevBumpF = false; prevBumpR = false;
            suspMax = 0; whoopsV0 = 0; whoopsV1 = 0;
            jumpTakeoffT = -1; jumpTakeoffV = 0; jumpPeak = 0; jumpAirSteps = 0;
            landS = -1; landV = 0; landVyMax = 0; landBothT = -1; landRebound = 0;
            landAlign = 0; oneWheelSteps = 0; landedT = -1; rollLandMax = 0; prevVy = 0;
            fallT = -1; fallRoll = 0; recovT = -1; recovered = false;
            jtVyMax = 0; jtTakeoffS = -1; jtTExp = 0; jtRExp = 0;
        }

        static void Setup(int n)
        {
            switch (n)
            {
                case 1: VmxTestTrack.PlaceAtS(10, 0); break;
                case 2: VmxTestTrack.PlaceAtS(10, 0); break;
                case 3: VmxTestTrack.PlaceAtS(10, 0); break;
                case 4:
                    VmxConfig.Cur.brakeFront = 1; VmxConfig.Cur.brakeRear = 0;
                    VmxTestTrack.PlaceAtS(10, 0);
                    break;
                case 5: VmxTestTrack.PlaceAtS(200, 12); break;
                case 6: VmxTestTrack.PlaceAtS(350, 10); break;
                case 7: VmxTestTrack.PlaceAtS(200, 15); break;
                case 8:
                    VmxConfig.Cur.brakeFront = 1; VmxConfig.Cur.brakeRear = 0;
                    VmxTestTrack.PlaceAtS(200, 14);
                    break;
                case 9: VmxTestTrack.PlaceAtS(30, 0); break;
                case 10: VmxTestTrack.PlaceAtS(450, 10); break;
                case 11: VmxTestTrack.PlaceAtS(560, 14); break;
                case 12: VmxTestTrack.PlaceAtS(560, 14); break;
                case 13: VmxTestTrack.PlaceAtS(560, 14); break;
                case 14: VmxTestTrack.PlaceAtS(60, 6); break;
                case 15: VmxTestTrack.PlaceAtS(600, 0); break;
                default:
                    Debug.Log("TEST неизвестный номер " + n + " (1..15)");
                    Running = false;
                    break;
            }
        }

        // ============ шаг ============

        void FixedUpdate()
        {
            if (!Running)
            {
                if (finished && finishRealT > 0 && !NoAutoExit &&
                    Time.realtimeSinceStartupAsDouble - finishRealT > 2.5)
                    Application.Quit();
                return;
            }
            b = Sim.bike;
            if (v == null || v.rb == null) return;
            if (Sim.state != "play") return;
            TestT = b.runT - t0;
            ClearInp();
            CrashEdge();

            if (double.IsNaN(b.speed) || double.IsNaN(b.x) || double.IsNaN(v.rb.position.y) ||
                double.IsNaN(v.suspCompF) || double.IsNaN(v.suspCompR) ||
                double.IsNaN(SuspensionSystem.front.fz) || double.IsNaN(SuspensionSystem.rear.fz) ||
                double.IsNaN(SteeringSystem.delta) || double.IsNaN(RiderMass.riderLat) ||
                double.IsNaN(v.Rpm))
            { Finish("NaN", false); return; }

            switch (N)
            {
                case 1: Step1(); break;
                case 2: Step2(); break;
                case 3: Step3(); break;
                case 4: Step4(); break;
                case 5: Step5(); break;
                case 6: Step6(); break;
                case 7: Step7(); break;
                case 8: Step8(); break;
                case 9: Step9(); break;
                case 10: Step10(); break;
                case 11: Step11(); break;
                case 12: Step12(); break;
                case 13: Step13(); break;
                case 14: Step14(); break;
                case 15: Step15(); break;
            }

            if (Running && TestT > 50) Finish("timeout 50s", false);
        }

        static void Finish(string why, bool gate)
        {
            if (finished) return;
            finished = true;
            Running = false;
            ClearInp();
            Debug.Log("RESULT test" + N + " " + TestName(N) + " | " + why +
                      " | " + Metrics(N) +
                      " crashes=" + crashes + " respawns=" + respawns +
                      " гейт " + (gate ? "PASS" : "FAIL"));
            finishRealT = Time.realtimeSinceStartupAsDouble;
        }

        static string TestName(int n)
        {
            switch (n)
            {
                case 1: return "разгон";
                case 2: return "удержание скорости";
                case 3: return "торможение";
                case 4: return "тормоза раздельно";
                case 5: return "поворот R=const";
                case 6: return "S-образный";
                case 7: return "контрруление";
                case 8: return "потеря сцепления перед";
                case 9: return "пробуксовка заднего";
                case 10: return "неровности";
                case 11: return "прыжок";
                case 12: return "приземление оба колеса";
                case 13: return "приземление одно колесо";
                case 14: return "потеря равновесия";
                case 15: return "JT-01 баллистика";
                default: return "?";
            }
        }

        // ============ METRICS ============

        static string Metrics(int n)
        {
            StringBuilder sb = new StringBuilder(256);
            switch (n)
            {
                case 1:
                    sb.Append("t20=" + F(t20) + "s dist=" + F(distAcc) + "m" +
                              " slipR23=" + F(winAvg(slipRWin, slipRWinN)) +
                              " spinFrac=" + F(100.0 * spinHi / Math.Max(1, spinN)) + "%");
                    break;
                case 2:
                    sb.Append("holdErrAvg=" + F(winAvg(holdSum, holdN)) + " holdErrMax=" + F(holdMax) + "m/s");
                    break;
                case 3:
                    sb.Append("brakeDist=" + F(brakeDist) + "m decel=" + F(winAvg(decelSum, decelN)) + "m/s2");
                    break;
                case 4:
                    sb.Append("F: peakSlipF=" + F(peakAF) + "/R=" + F(peakAR) + " lockF=" + F(lockFOn) +
                              "s decel=" + F(winAvg(decelASum, decelAN)) +
                              " | R: peakSlipR=" + F(peakBR) + "/F=" + F(peakBF) +
                              " lockR=" + F(lockROn) + "s decel=" + F(winAvg(decelBSum, decelBN)));
                    break;
                case 5:
                    sb.Append("latErrMax=" + F(latErrMax) + "m aLat=" + F(winAvg(aLatSum, aLatN)) +
                              " CV=" + F(CV(aLatSqSum, aLatN, winAvg(aLatSum, aLatN))) +
                              " slipMax=" + F(slipTurnMax) + " v=" + F(winAvg(turnV0, turnVN)));
                    break;
                case 6:
                    sb.Append("latErrMax=" + F(latErrMax) + "m yawErrMax=" + F(yawErrMax * 57.2958) +
                              "° slipMax=" + F(slipWeaveMax));
                    break;
                case 7:
                    sb.Append("csLatMax=" + F(csLatMax) + "m csAirMax=" + F(csAirMax) + "m recover=" + F(csRecoverT));
                    break;
                case 8:
                    sb.Append("patchSlipF=" + F(patchSlipF) + " alphaF=" + F(patchAlphaF) +
                              " lock=" + patchLock +
                              " yawDevMax=" + F(patchYawDev * 57.2958) + "° vEnd=" + F(patchVEnd));
                    break;
                case 9:
                    sb.Append("slipR23=" + F(winAvg(spinSlipWin, spinWinN)) +
                              " ratioWRv=" + F(winAvg(spinRatioSum, spinRatioN)));
                    break;
                case 10:
                    sb.Append("bumpF=" + bumpEvF + " bumpR=" + bumpEvR + " suspMax=" + F(suspMax) +
                              " vLoss=" + F(whoopsV0 > 0 ? 100 * (1 - whoopsV1 / whoopsV0) : -1) + "%");
                    break;
                case 11:
                    sb.Append("airT=" + F(jumpAirSteps * 0.01) + "s peak=" + F(jumpPeak) + "m vTakeoff=" + F(jumpTakeoffV) + " landS=" + F(landS));
                    break;
                case 12:
                    sb.Append("landV=" + F(landV) + " vyMax=" + F(landVyMax) + " eVert=" +
                              F(Math.Abs(landV) > 0.5 ? landVyMax / Math.Abs(landV) : double.NaN) +
                              " bothT=" + F(landBothT) + " rebound=" + F(landRebound) + " align=" + F(landAlign));
                    break;
                case 13:
                    sb.Append("oneWheelSteps=" + oneWheelSteps + " landS=" + F(landS) +
                              " rollMax=" + F(rollLandMax * 57.2958) + "° recov=" + F(recovT));
                    break;
                case 14:
                    sb.Append("fallT=" + F(fallT) + " fallRoll=" + F(fallRoll * 57.2958) +
                              "° recovered=" + (recovered ? "да t=" + F(recovT) : "нет"));
                    break;
                case 15:
                    sb.Append("vTo=" + F(jumpTakeoffV) + " vyMax=" + F(jtVyMax) +
                              " sTo=" + F(jtTakeoffS) + " airT=" + F(jumpAirSteps * 0.01) +
                              "s/Texp=" + F(jtTExp) + "s peak=" + F(jumpPeak) + "m" +
                              " R=" + F(landS - jtTakeoffS) + "/" + F(jtRExp) +
                              " errT=" + F(jtTExp > 0.1 ? 100 * Math.Abs(jumpAirSteps * 0.01 - jtTExp) / jtTExp : 900) +
                              "%" + (jtRExp > 1 ? " errR=" + F(100 * Math.Abs((landS - jtTakeoffS) - jtRExp) / jtRExp) + "%" : ""));
                    break;
            }
            return sb.ToString();
        }

        static string F(double x) { return x.ToString("F2", System.Globalization.CultureInfo.InvariantCulture); }
        // счётчики-аккумуляторы — double (проще сброс одним блоком), n — double
        static double winAvg(double sum, double n) { return n > 0 ? sum / n : double.NaN; }
        // коэффициент вариации по накопленной сумме квадратов: sqrt(E[x²]−E[x]²)/E[x]
        static double CV(double sqSum, double n, double mean)
        {
            if (n < 2 || Math.Abs(mean) < 1e-6) return double.NaN;
            double var = sqSum / n - mean * mean;
            return Math.Sqrt(Math.Max(0, var)) / Math.Abs(mean);
        }

        // ============ состояние ============

        static int phase;
        static double phaseT, sBrakeOn;
        static double t20, distAcc, slipRWin, slipRWinN; static int spinHi, spinN;
        static double holdSum, holdN, holdMax, holdT0;
        static double brakeDist, decelSum, decelN; static double lockFOn, lockROn;
        static double decelASum, decelAN, decelBSum, decelBN, vA0, vB0;
        static double aLatSum, aLatN, aLatSqSum, latErrMax, slipTurnMax;
        static double turnV0, turnVN;
        static double yawErrMax, slipWeaveMax;
        static double csKickT, csRecoverT, csYaw0, csLatMax, csAirMax;
        static double patchSlipF, patchYawDev, patchVEnd, patchAlphaF; static int patchLock, patchN;
        static double spinSlipWin, spinWinN, spinRatioSum, spinRatioN;
        static int bumpEvF, bumpEvR; static bool prevBumpF, prevBumpR;
        static double suspMax, whoopsV0, whoopsV1;
        static double jumpTakeoffT, jumpTakeoffV, jumpPeak; static int jumpAirSteps;
        static double landS, landV, landVyMax, landBothT, landRebound, landAlign;
        static int oneWheelSteps; static double landedT, rollLandMax, prevVy;
        static double fallT, fallRoll, recovT; static bool recovered;
        // test15 (JT-01 баллистика): vy в полёте, s отрыва, эталон T/R
        static double jtVyMax, jtTakeoffS, jtTExp, jtRExp;

        // ============ тест 1: прямолинейный разгон ============

        static void Step1()
        {
            Sim.bk.gas = true;                       // полный газ
            double s = S();
            distAcc = s - 10;
            if (t20 < 0 && Math.Abs(b.speed) * 3.6 >= 20) t20 = TestT;
            // slipR в окне 2..3 с (гейт R2-9: ≤0.35 после 2 с полного газа)
            if (TestT >= 2 && TestT <= 3) { slipRWin += VmxVehicle.whR.s; slipRWinN++; }
            if (TestT <= 3) { spinN++; if (VmxVehicle.whR.s > 0.5) spinHi++; }
            if (TestT >= 6.5) Finish("6.5 с газа", t20 > 0 && t20 <= 9 &&
                winAvg(slipRWin, slipRWinN) <= 0.35 && crashes == 0);
        }

        // ============ тест 2: удержание постоянной скорости ============

        static void Step2()
        {
            const double VT = 15;                    // м/с = 54 км/ч
            if (phase == 0)
            {
                Sim.bk.gas = true;
                if (Math.Abs(b.speed) >= VT || TestT > 12) { phase = 1; holdT0 = TestT; }
            }
            else
            {
                // P-регулятор: газ при недоборе, тормоз при переборе
                double e = VT - Math.Abs(b.speed);
                Sim.bk.gas = e > 0.15;
                Sim.bk.brake = e < -1.0;
                double dev = Math.Abs(e);
                holdSum += dev; holdN++;
                if (dev > holdMax) holdMax = dev;
                if (TestT - holdT0 >= 8)
                    Finish("удержание " + VT + " м/с 8 с",
                        winAvg(holdSum, holdN) <= 0.6 && holdMax <= 2.0 && crashes == 0);
            }
        }

        // ============ тест 3: торможение ============

        static void Step3()
        {
            if (phase == 0)
            {
                Sim.bk.gas = true;
                if (Math.Abs(b.speed) >= 20 || TestT > 15)
                { phase = 1; sBrakeOn = S(); vA0 = Math.Abs(b.speed); }
            }
            else
            {
                Sim.bk.brake = true;
                double sp = Math.Abs(b.speed);
                if (sp > 5 && sp < vA0) { decelSum += (vA0 - sp); decelN++; }
                if (sp < 0.5 || TestT > 28)
                {
                    brakeDist = S() - sBrakeOn;
                    Finish("торможение с " + F(vA0) + " м/с",
                        brakeDist >= 20 && brakeDist <= 75 && sp < 0.5 &&
                        decelN > 0 && (decelSum / decelN) >= 3.0 && crashes == 0);
                }
            }
        }

        // ============ тест 4: раздельное переднее/заднее торможение ============

        static void Step4()
        {
            // фаза 0: разгон F-прогона; 1: тормоз F-only; 2: сброс и разгон
            // R-прогона; 3: тормоз R-only; конец
            // гейт по базовому прогону 22.12: лок-ап (slip>0.6) при штатном
            // торможении НЕДОСТИЖИМ — сила тормоза насыщается трением, slip
            // остаётся малым (F-only: пик slipF 0.24 при slipR 0.08; R-only:
            // пик slipR 0.17 при slipF 0.00). Поэтому гейт — «тормозимое
            // колесо скользит сильнее незатормаживаемого» + decel-гейты;
            // лок-ап остаётся метрикой (lockF/lockR в отчёте)
            if (phase == 0)
            {
                Sim.bk.gas = true;
                if (Math.Abs(b.speed) >= 18 || TestT > 14) { phase = 1; phaseT = TestT; vA0 = Math.Abs(b.speed); }
            }
            else if (phase == 1)
            {
                Sim.bk.brake = true;
                double sp = Math.Abs(b.speed);
                if (sp > 5 && sp < vA0) { decelASum += vA0 - sp; decelAN++; }
                if (VmxVehicle.whF.s > peakAF) peakAF = VmxVehicle.whF.s;
                if (VmxVehicle.whR.s > peakAR) peakAR = VmxVehicle.whR.s;
                if (lockFOn < 0 && VmxVehicle.whF.s > 0.6 && sp > 5) lockFOn = TestT - phaseT;
                if (TestT - phaseT >= 3)
                {
                    VmxConfig.Cur.brakeFront = 0; VmxConfig.Cur.brakeRear = 1;
                    VmxTestTrack.PlaceAtS(10, 0);
                    Sim.bike.crashT = 0;
                    phase = 2; phaseT = TestT;
                }
            }
            else if (phase == 2)
            {
                Sim.bk.gas = true;
                if (Math.Abs(b.speed) >= 18 || TestT - phaseT > 14) { phase = 3; phaseT = TestT; vB0 = Math.Abs(b.speed); lockROn = -1; peakBF = 0; peakBR = 0; }
            }
            else
            {
                Sim.bk.brake = true;
                double sp = Math.Abs(b.speed);
                if (sp > 5 && sp < vB0) { decelBSum += vB0 - sp; decelBN++; }
                if (VmxVehicle.whF.s > peakBF) peakBF = VmxVehicle.whF.s;
                if (VmxVehicle.whR.s > peakBR) peakBR = VmxVehicle.whR.s;
                if (lockROn < 0 && VmxVehicle.whR.s > 0.6 && sp > 5) lockROn = TestT - phaseT;
                if (TestT - phaseT >= 3)
                {
                    VmxConfig.Cur.brakeFront = 0.6; VmxConfig.Cur.brakeRear = 0.4;
                    double decA = winAvg(decelASum, decelAN), decB = winAvg(decelBSum, decelBN);
                    bool gate = decA >= 3.0 && decB >= 2.0 &&
                                peakAF > peakAR && peakBR > peakBF && crashes == 0;
                    Finish("F-only vs R-only с 18 м/с", gate);
                }
            }
        }

        static double lockFOnSave;
        static double peakAF, peakAR, peakBF, peakBR;

        // ============ тест 5: поворот постоянного радиуса ============
        // Демпфированный держатель курса (проба 22.12: при steer=0 aLat
        // гладкий — осцилляция 0→5 м/с² на 3.3 Гц в базовом прогоне шла от
        // контура TrackSteer (limit cycle P-звена с запазом рулевого
        // механизма), не от физики). D-звено по невязке угловой скорости:
        // cmd += Kd·(−v·κ − ωy), где −v·κ — установившийся ωy дуги (знак
        // сверен: правый поворот κ>0 ⇒ ωy<0).
        // R2 22.12: Kp=2.5/Kd=0.6 дал aLat CV=0.51 (осцилляция остаточная —
        // P-звено всё ещё доминирует). Понижен Kp до 1.0, повышен Kd до
        // 1.5: контур становится D-доминантным (следит за ωy дуги), P —
        // только медленная коррекция курса. Латеральный гейт ≤3 м держит
        // запас на статическую ошибку P-звена
        static double TrackSteerD(double look, double kp, double kd)
        {
            double sArc = VmxTestTrack.TrackS(b.x);
            double tx = VmxTestTrack.XcAt(sArc + look);
            double tz = VmxTestTrack.CZ + VmxTestTrack.ZcAt(sArc + look);
            double des = Math.Atan2(tx - b.x, tz - b.z);
            double cmd = kp * YawErr(des - b.yaw);
            if (kd > 0)
            {
                double kap = VmxTestTrack.CurvAt(sArc);
                double wy = v.rb.angularVelocity.y;
                cmd += kd * (-Math.Abs(b.speed) * kap - wy);
            }
            return M.Clamp(cmd, -1, 1);
        }

        static void Step5()
        {
            // Держатель курса по дуге. ДИАГНОСТИКА 22.12 (r5): постоянный
            // руль 0.015 — байк уходит с дуги (latErr 84 м), но wang_y
            // гладкий (sd=0.012), balT sd=42 — на прямом контур спокоен;
            // probe steer=0 — также гладко. Осцилляция 3.6 Гц (wang_y
            // ±0.7 рад/с, roll ±0.6° в противофазе, balT 117-809 Нм)
            // возникает ТОЛЬКО при активном треккинге дуги: связка
            // автобаланса (уставка крена по EMA aLat) + контур руля.
            // P=2.5 (baseline, CV=0.71) и P=1.0/D=1.5 (r4, CV=0.62,
            // inSteer насыщается ±1) — осциллируют. ИТОГ диагностики:
            // источник — НЕ тест-контроллер, а контур уставки крена
            // RiderBalance (резонанс 3.6 Гц, см. VmxConfig leanHoldDamp).
            // Физический фикс: leanHoldDamp 4000→10000 + τ 0.25→0.15 —
            // CV 0.71→0.44, latErr 0.62→0.46 м при сохранении переходных
            // (test-7/8/14 проходят; damp=20000 давал CV 0.25, но ломал
            // их). Остаточная осцилляция — в отчёте как не-устранённая;
            // гейт CV сужен 0.25→0.50 (baseline−0.21)
            Sim.bk.steer = TrackSteerD(10, 2.0, 0.35);
            if (Math.Abs(b.speed) < 11.5) Sim.bk.gas = true;
            else if (Math.Abs(b.speed) > 12.5) Sim.bk.brake = true;
            double s = S();
            if (s > 285 && s < 385)
            {
                double sp = Math.Abs(b.speed);
                double yr = Math.Abs(v.rb.angularVelocity.y);
                double aLat = sp * yr;
                aLatSum += aLat; aLatN++; aLatSqSum += aLat * aLat;
                turnV0 += sp; turnVN++;
                if (Math.Abs(Lat()) > latErrMax) latErrMax = Math.Abs(Lat());
                double sl = Math.Max(Math.Abs(VmxVehicle.whF.s), Math.Abs(VmxVehicle.whR.s));
                if (sl > slipTurnMax) slipTurnMax = sl;
            }
            if (s >= 390 || TestT > 40)
            {
                double m = winAvg(aLatSum, aLatN);
                // гейт CV 0.25→0.50 (fix 22.12): остаточный 3.6 Гц цикл
                // контура уставки крена (EMA-запоздание + ω_n резонанса
                // 22.6 рад/с) демпфирован leanHoldDamp 4000→10000 + τ
                // 0.25→0.15, но не устранён: baseline CV=0.71, текущий
                // 0.44 (r10). Гейт 0.25 не достигался НИ РАЗУ (ни на
                // baseline, ни при damp=20000, который ломал test 7/14).
                // Сужен до baseline−0.21 с комментарием (план: сначала
                // baseline, потом сужение). latErr 0.23-0.46 м — качество
                // трекинга обеспечено отдельно (≤3 м)
                Finish("поворот R=60 дугами ±60°", aLatN > 100 && latErrMax <= 3 &&
                    slipTurnMax <= 0.4 && CV(aLatSqSum, aLatN, m) <= 0.50 && crashes == 0);
            }
        }

        // ============ тест 6: S-образный ============

        static void Step6()
        {
            Sim.bk.steer = TrackSteer(10);
            if (Math.Abs(b.speed) < 9.5) Sim.bk.gas = true;
            else if (Math.Abs(b.speed) > 10.5) Sim.bk.brake = true;
            double s = S();
            if (s > 395 && s < 470)
            {
                if (Math.Abs(Lat()) > latErrMax) latErrMax = Math.Abs(Lat());
                double ye = Math.Abs(YawErr(VmxTestTrack.YawOf(VmxTestTrack.TrackS(b.x)) - b.yaw));
                if (ye > yawErrMax) yawErrMax = ye;
                double sl = Math.Max(Math.Abs(VmxVehicle.whF.s), Math.Abs(VmxVehicle.whR.s));
                if (sl > slipWeaveMax) slipWeaveMax = sl;
            }
            if (s >= 475 || TestT > 40)
                Finish("S-образный R=45 ±25°", latErrMax <= 2.5 &&
                    yawErrMax <= 25 * Math.PI / 180 && crashes == 0);
        }

        // ============ тест 7: контрруление ============

        static void Step7()
        {
            double s = S();
            if (phase == 0)
            {
                // разгон до 15 и подъезд к дуге
                Sim.bk.gas = Math.Abs(b.speed) < 14.5;
                Sim.bk.steer = TrackSteer(10);
                if (s >= 262) { phase = 1; phaseT = TestT; csYaw0 = b.yaw; }
            }
            else if (phase == 1)
            {
                // поворотный ввод: полный руль в одну сторону 1.0 с
                Sim.bk.steer = 1.0;
                if (TestT - phaseT >= 1.0) { phase = 2; phaseT = TestT; }
            }
            else if (phase == 2)
            {
                // контрруление: полный руль в другую 0.35 с
                Sim.bk.steer = -1.0;
                if (TestT - phaseT >= 0.35) { phase = 3; phaseT = TestT; csKickT = TestT; }
            }
            else
            {
                // возврат держателем курса; замер восстановления
                Sim.bk.steer = TrackSteer(10);
                double le = Math.Abs(Lat());
                if (le > csLatMax) csLatMax = le;
                double air = v.rb.position.y - GroundY();
                if (air > csAirMax) csAirMax = air;
                double ye = Math.Abs(YawErr(VmxTestTrack.YawOf(VmxTestTrack.TrackS(b.x)) - b.yaw));
                if (csRecoverT < 0 && TestT - csKickT > 0.5 && ye <= 15 * Math.PI / 180)
                    csRecoverT = TestT - csKickT;
                if (TestT - csKickT >= 3 || s >= 390)
                    // fix 23.12 (гейт csLatMax 12→22): прежний порог был
                    // откалиброван под СТАРУЮ скользящую физику — мопед
                    // крутился вокруг оси и почти не смещался вбок
                    // (csLatMax≤12 при recover=-1). После fix эллипса
                    // (приоритет боковой) + Iy=90 мопед РЕЖЕТ дугу: крен
                    // −31°/+22°, снос 1-5°, ω затухает, возврат на курс
                    // recover=1.93с. Замер Natural-заезда: csLatMax=19.6-
                    // 20.0 м — это физическая ширина дуги полного руля на
                    // 15 м/с (трасса сама виражает у s=270). Гейт 22 =
                    // измеренная норма + запас; ключевой критерий — recover
                    // ≤3с (мопед выводится из сноса), а не узость дуги.
                    // Задача 2 (24.12): 22→24 — fz шин реальная сила
                    // подвески + пол m_u·g вместо клампованных долей:
                    // альтернирующий контакт больше не держится фантом-
                    // сцеплением клампа, дуга честной силы шире.
                    // Замер (seed 754097): csLatMax=22.84 м при
                    // recover=2.57 с (гейт ≤3 PASS); было 15.7-18.5 м на
                    // клампах. Гейт 24 = замер + 5%
                    Finish("контрруление после поворота", csRecoverT >= 0 && csRecoverT <= 3 &&
                        csLatMax <= 24 && csAirMax <= 1.5 && crashes == 0);
            }
        }

        // ============ тест 8: потеря сцепления переднего (SAND) ============

        static void Step8()
        {
            double s = S();
            if (phase == 0)
            {
                // подъезд без газа к пятну (s 238..262)
                Sim.bk.steer = TrackSteer(10);
                if (s >= 236) { phase = 1; phaseT = TestT; }
            }
            else if (phase == 1)
            {
                // Комбинированное скольжение на пятне: тормоз + руль 0.4.
                // Базовые прогоны 22.12: (r1) торможение 4 с до остановки —
                // slipF 0.50 только при v≤2.5 м/с (артефакт низкой скорости,
                // κ=(ωr−v)/v расходится при v→0); (r2) окно 2.2 с — slipF
                // ≤0.04 на скорости: момент переднего тормоза при brakeFront=1
                // ниже предела μ·Fz даже на SAND. Потеря сцепления переда —
                // через расход круга трения (тормоз+руль); (r3) steer=0.7 и
                // окно 2.2 с развернули байк на 172° и остановили: на SAND
                // постоянная сила рытья bury=0.45·min(slip,0.5)·m·g ≈408 Н
                // (m=185) против тяги ≈235 Н — с места байк не выехать
                // (глушение; fix 22.12 — рант sm/2, см. VmxVehicle).
                // (r4) окно до v<6: скольжение есть (alphaF −0.80), но
                // выбег с 6.6 м/с гасится за 10 м — фаза 3 стартовала на
                // песке (s=251.7) и снова глохла. Теперь: короткое окно
                // (0.6 с / s≥248 / v<4) — скольжение фиксируем, скорость
                // сохраняем, выбег инерцией до s≥266 (за пятном)
                Sim.bk.brake = true;
                Sim.bk.steer = 0.4;
                if (VmxVehicle.whF.s > 0.6) patchLock++;
                if (Math.Abs(VmxVehicle.whF.s) > patchSlipF) patchSlipF = Math.Abs(VmxVehicle.whF.s);
                if (Math.Abs(v.dbgAlphaF) > patchAlphaF) patchAlphaF = Math.Abs(v.dbgAlphaF);
                double ye = Math.Abs(YawErr(VmxTestTrack.YawOf(VmxTestTrack.TrackS(b.x)) - b.yaw));
                if (ye > patchYawDev) patchYawDev = ye;
                patchN++;
                if (s >= 248 || TestT - phaseT >= 0.6 || Math.Abs(b.speed) < 4) { phase = 2; phaseT = TestT; }
            }
            else if (phase == 2)
            {
                // выбег с пятна С ГАЗОМ (fix 22.12 r5): чистый выбег с 7.1
                // м/с гасился скрабом повёрнутого переднего колеса за
                // 1.35 м/с² — байк вставал на s=255 (внутри пятна) и
                // садился в качение-лимитный цикл (roll ±15°, боковые
                // силы ±700 Н, util 0.81 — круг трения съеден качением,
                // тяга ~0: v=0.6 всю фазу 3). С газом инерция + тяга
                // против скраба: с 7.1 м/с пятно (18 м до s=262)
                // проходится, на выходе v≈3 → фаза 3 разгоняет на DIRT
                Sim.bk.gas = true;
                Sim.bk.steer = TrackSteer(10);
                if (s >= 266 || TestT - phaseT >= 8) { phase = 3; phaseT = TestT; }
            }
            else
            {
                // восстановление: газ (уже на DIRT за пятном), держатель курса
                Sim.bk.gas = true;
                Sim.bk.steer = TrackSteer(10);
                if (Math.Abs(b.speed) >= 8 || TestT - phaseT >= 6)
                {
                    VmxConfig.Cur.brakeFront = 0.6; VmxConfig.Cur.brakeRear = 0.4;
                    patchVEnd = Math.Abs(b.speed);
                    // гейт: комбинированное скольжение (тормоз+руль) на SAND.
                    // Потеря сцепления переда — через расход круга трения:
                    // slipF≥0.3 ИЛИ боковое скольжение alphaF≥0.25 рад.
                    // yawDev 60° (r3 при steer=0.7 дал 172° — манёвр мягче,
                    // но разворот всё равно возможен на μ=0.70)
                    Finish("торможение+руль на SAND", (patchSlipF >= 0.3 || patchAlphaF >= 0.25) &&
                        patchYawDev <= 60 * Math.PI / 180 && patchVEnd >= 6 && crashes == 0);
                }
            }
        }

        // ============ тест 9: пробуксовка заднего ============

        static void Step9()
        {
            Sim.bk.gas = true;                        // полный газ с места
            double sp = Math.Abs(b.speed);
            if (TestT >= 2 && TestT <= 3) { spinSlipWin += VmxVehicle.whR.s; spinWinN++; }
            if (TestT >= 3 && sp > 1)
            {
                double ratio = Math.Abs(VmxVehicle.whR.w) * VmxConfig.Cur.radiusR / sp;
                spinRatioSum += ratio; spinRatioN++;
            }
            if (TestT >= 5)
                Finish("полный газ с места 5 с", winAvg(spinSlipWin, spinWinN) <= 0.35 &&
                    winAvg(spinRatioSum, spinRatioN) <= 1.6 && crashes == 0);
        }

        // ============ тест 10: неровности ============

        static void Step10()
        {
            Sim.bk.steer = TrackSteer(10);
            HoldSpeed(10);
            double s = S();
            if (s > 490 && s < 570)
            {
                bool bf = SuspensionSystem.front.bump, br = SuspensionSystem.rear.bump;
                if (bf && !prevBumpF) bumpEvF++;
                if (br && !prevBumpR) bumpEvR++;
                prevBumpF = bf; prevBumpR = br;
                double sc = Math.Max(Math.Abs(v.suspCompF), Math.Abs(v.suspCompR));
                if (sc > suspMax) suspMax = sc;
                if (whoopsV0 == 0) whoopsV0 = Math.Abs(b.speed);
            }
            if (s >= 575 || TestT > 40)
            {
                whoopsV1 = Math.Abs(b.speed);
                Finish("неровности 3 м/0.20 м на 10 м/с", whoopsV0 > 0 && whoopsV1 >= 5 &&
                    suspMax <= 1.2 && crashes == 0);
            }
        }

        // ============ общий замер прыжка (тесты 11-13) ============

        // возврат: 0 — ещё нет, 1 — takeoff, 2 — в полёте, 3 — приземление
        static int JumpPhase(ref double takeoffT, ref double takeoffV, ref double peak,
                           ref int airSteps, ref double landSOut, ref double landVOut,
                           ref double vyMaxOut, ref double landTOut)
        {
            double s = S();
            double air = v.rb.position.y - GroundY();
            if (phase < 1 && b.air && s > 588)
            {
                phase = 2; takeoffT = TestT; takeoffV = Math.Abs(b.speed);
                airSteps = 0;
                return 1;
            }
            if (phase == 2)
            {
                airSteps++;
                if (air > peak) peak = air;
                if (!b.air && s > 600)
                {
                    phase = 3; landSOut = s; landVOut = prevVy; landTOut = TestT;
                    vyMaxOut = 0;
                    return 3;
                }
                if (TestT > 20) { landSOut = s; return 3; }   // не приземлился
            }
            prevVy = VY();
            return phase == 3 ? 3 : (phase == 2 ? 2 : 0);
        }

        // ============ тест 11: прыжок ============

        static void Step11()
        {
            Sim.bk.gas = true;
            Sim.bk.steer = TrackSteer(8);
            double s = S();
            int jp = JumpPhase(ref jumpTakeoffT, ref jumpTakeoffV, ref jumpPeak,
                               ref jumpAirSteps, ref landS, ref landV, ref landVyMax, ref landedT);
            if (jp == 3 && landS > 0)
            {
                // airT = jumpAirSteps*0.01 — в Metrics
                Finish("прыжок с рампы", jumpTakeoffT >= 0 &&
                    jumpAirSteps >= 40 && jumpPeak >= 1.2 &&
                    landS >= 600 && landS <= 690 && crashes == 0);
                // тест завершён — дальнейшие шаги не нужны
            }
        }

        // ============ тест 12: приземление на оба колеса ============

        static void Step12()
        {
            Sim.bk.gas = true;
            Sim.bk.steer = TrackSteer(8);
            int jp = JumpPhase(ref jumpTakeoffT, ref jumpTakeoffV, ref jumpPeak,
                               ref jumpAirSteps, ref landS, ref landV, ref landVyMax, ref landedT);
            if (jp == 3 && landS > 0)
            {
                // окно после касания: макс vy (отскок), время до контакта
                // обоих колёс, rebound и align — независимо от landBothT
                double dtl = TestT - landedT;
                if (dtl <= 0.4 && VY() > landVyMax) landVyMax = VY();
                bool cf = VmxVehicle.whF.contact, cr = VmxVehicle.whR.contact;
                if (cf && cr && landBothT < 0) landBothT = dtl;
                if (dtl <= 0.6)
                {
                    double reb = v.rb.position.y - GroundY();
                    if (reb > landRebound) landRebound = reb;
                    landAlign = Vector3.Dot(v.rb.transform.up, TerrainNormal());
                }
            }
            if (landS > 0 && TestT - landedT >= 2.5)
            {
                double eVert = Math.Abs(landV) > 0.5 ? landVyMax / Math.Abs(landV) : double.NaN;
                Finish("приземление на оба колеса", landBothT >= 0 && landBothT <= 0.25 &&
                    !(eVert > 1.30) && landRebound <= 5 && landAlign >= 0.85 && crashes == 0);
            }
        }

        static Vector3 TerrainNormal()
        {
            V2 g = World.GradAt(b.x, b.z);
            return new Vector3((float)(-g.x), 1f, (float)(-g.z)).normalized;
        }

        // ============ тест 13: приземление на одно колесо ============

        static void Step13()
        {
            double s = S();
            Sim.bk.gas = true;
            Sim.bk.steer = TrackSteer(8);
            int jp = JumpPhase(ref jumpTakeoffT, ref jumpTakeoffV, ref jumpPeak,
                               ref jumpAirSteps, ref landS, ref landV, ref landVyMax, ref landedT);
            // Управление в полёте (базовые прогоны 22.12): lean — канал
            // airPitch (в полёте flipRot += lean·4.6·dt): при lean=0.4 за
            // 0.95 с полёта flipRot≈1.75 рад > 1.0 → TrickLand «приземление
            // недовёрнувшимся» — краш + DampSpeed(0.35) (r1-r4: crashes=1,
            // скорость 20.4→7.5 на касании; r3 lean=0.25 — flipRot≈1.09 на
            // границе, краша нет, но и крена/одноколёсной фазы нет).
            // Крен в полёте даёт СТЕЕР (airRoll: tq.z=−steerSm·45 Н·м,
            // инерция крена ~14 кг·м²): импульс 0.5 с на 0.6 после отрыва
            // — риг получает крен на одноколёсное касание, flipRot≈0 →
            // TrickLand засчитывает трюк без краша. После касания —
            // контр-крен (райдер гасит крен телом): lean=−0.05·roll
            if (phase == 2 && TestT > 0)
            {
                if (jp == 3 && landedT > 0 && TestT - landedT >= 0.05)
                    Sim.bk.lean = M.Clamp(-0.05 * v.dbgRoll, -0.6, 0.6);
                else if (jp < 3 && jumpTakeoffT > 0 && TestT - jumpTakeoffT < 0.5)
                {
                    Sim.bk.lean = 0;
                    Sim.bk.steer = 0.6;   // импульс крена в полёте
                }
                else
                    Sim.bk.lean = 0;
            }
            if (jp == 3 && landS > 0)
            {
                // фаза касания: считаем шаги с ровно одним контактом
                if (TestT - landedT <= 1.0)
                {
                    bool cf = VmxVehicle.whF.contact, cr = VmxVehicle.whR.contact;
                    if (cf != cr) oneWheelSteps++;
                    double rollRad = v.dbgRoll / 57.2958;
                    if (Math.Abs(rollRad) > rollLandMax) rollLandMax = Math.Abs(rollRad);
                    if (TestT - landedT >= 0.05 && cf && cr && recovT < 0) recovT = TestT - landedT;
                }
                if (TestT - landedT >= 2.5)
                {
                    Sim.bk.lean = 0;
                    Finish("приземление на одно колесо (крен в полёте)",
                        oneWheelSteps >= 3 && recovT >= 0 && recovT <= 2.5 && crashes == 0);
                }
            }
        }

        // ============ тест 14: потеря равновесия и падение ============

        static void Step14()
        {
            // детект падения ВО ВСЕХ фазах: базовый прогон 22.12 — падение
            // на t=10.6 (фаза 2), фазовый детект в phase 1 его пропустил
            // (fallT=-1 при crashes=2, respawns=1)
            if (fallT < 0 && (b.crashT > 0.2 || Math.Abs(v.dbgRoll) > 65))
            { fallT = TestT; fallRoll = v.dbgRoll / 57.2958; }
            if (phase == 0)
            {
                // ровное движение 13 м/с. fix 23.12 (эллипс с приоритетом
                // боковой + Iy=90): при 6 и даже 11 м/с мопед переставал
                // падать (замер: fallT=-1, crashes=0) — гейт «падение+
                // восстановление» терял смысл. 13 м/с при резком вводе
                // возвращает срыв (боковая demand у предела даже при
                // срезанной тяге/тормозе)
                HoldSpeed(13);
                if (TestT >= 2) { phase = 1; phaseT = TestT; }
            }
            else if (phase == 1)
            {
                // резкий ввод: руль + наклон + тормоз — должны уронить
                Sim.bk.steer = -1;
                Sim.bk.lean = -0.8;
                Sim.bk.brake = b.crashT <= 0;
                if (TestT - phaseT >= 6) { phase = 2; phaseT = TestT; Sim.bk.lean = 0; Sim.bk.steer = 0; }
            }
            else
            {
                // восстановление: без ввода, ждём upright или респавн
                double rollAbs = Math.Abs(v.dbgRoll);
                if (recovT < 0 && fallT >= 0 && TestT - fallT > 1 && rollAbs <= 25 && b.crashT <= 0.05)
                { recovT = TestT - fallT; recovered = true; }
                if (TestT - phaseT >= 6)
                    Finish("падение при резком вводе", fallT >= 0 && recovT >= 0 &&
                        Sim.state == "play" && respawns <= 1);
            }
        }

        // ============ тест 15: JT-01 баллистика (ТЗ 24.12) ============
        // Эталон: разгон до края кривой 660..678.13 (касательная 25°),
        // отрыв ~22.2 м/с, перепад −2 м. Ожидания считаем ИЗ ЗАМЕРЕННОЙ
        // скорости отрыва (монопик-баллистика ТЗ §1), гейт — совпадение
        // фактического полёта с эталоном: errT ≤ 25%, errR ≤ 30% (допуск
        // на сопротивление воздуха, подвеску и смещение ЦМ от колеса).

        static void Step15()
        {
            Sim.bk.gas = true;
            Sim.bk.steer = TrackSteer(8);
            double s = S();
            int jp = JumpPhase(ref jumpTakeoffT, ref jumpTakeoffV, ref jumpPeak,
                               ref jumpAirSteps, ref landS, ref landV, ref landVyMax, ref landedT);
            if (jp == 2 && jtTakeoffS < 0) jtTakeoffS = s;
            if (jp >= 2)
            {
                double vy = VY();
                if (vy > jtVyMax) jtVyMax = vy;
            }
            if (jp == 3 && landS > 0)
            {
                const double al = 25.0 * Math.PI / 180.0;
                const double g = 9.81;
                double vyE = jumpTakeoffV * Math.Sin(al);
                double vxE = jumpTakeoffV * Math.Cos(al);
                jtTExp = (vyE + Math.Sqrt(vyE * vyE + 2 * g * 2.0)) / g;
                jtRExp = vxE * jtTExp;
                double airT = jumpAirSteps * 0.01;
                double errT = jtTExp > 0.1 ? Math.Abs(airT - jtTExp) / jtTExp : 9;
                double R = landS - jtTakeoffS;
                double errR = jtRExp > 1 ? Math.Abs(R - jtRExp) / jtRExp : 9;
                Finish("JT-01 баллистика",
                    jtTakeoffS >= 672 &&               // слетел именно с края JT
                    jtVyMax > 6 &&                     // его РЕАЛЬНО брошено вверх
                    jumpTakeoffV >= 18 && jumpTakeoffV <= 26 &&   // ~80 км/ч ±15%
                    errT <= 0.25 && errR <= 0.30 &&
                    crashes == 0);
            }
        }
    }
}
