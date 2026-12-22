// rec=/путь.csv — запись сессии игрока (нажатия + состояние, одна строка на
// ФИКС-ШАГ физики, 100 Гц, до потребления физикой). replay=/путь.csv —
// воспроизведение той же сессии: pk/bk кормятся из файла на том же фикс-шаге.
// Привязка именно к фикс-шагу, а не к кадру Update: физика мопеда живёт на
// нативном фикс-шаге Unity (часы реального времени), а темп кадров между
// прогонами разный — выравнивание по кадрам давало реплею дивергенцию
// divMax 333 м против записи (тест rec→replay, билд r2o). Физика детерминирована
// на одной машине (VmxPlayTest: 20/20 одинаковых прогонов), поэтому записанная
// траектория повторяется — сломанный у игрока момент становится повторяемым
// тестом: телеметрия реплея + diff траекторий.
using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace Vmx
{
    public static class VmxRec
    {
        public static string RecPath = "";    // hash rec=/путь.csv
        public static string ReplayPath = ""; // hash replay=/путь.csv
        static StreamWriter w;                // файл записи
        static string[] rp;                   // строки записи для реплея
        static int idx;                       // счётчик кадров в play
        static double t, flushT;
        static bool lastGu, lastGd;           // дедупликация фронтов передач
        static bool divLogged; static double divMax;
        static readonly CultureInfo IC = CultureInfo.InvariantCulture;
        static readonly string[] SEP = { "," };

        const string HEADER =
            "idx,t,speed,x,z,yaw,surf," +
            "gas,brake,steerL,steerR,leanL,leanR,weightF,weightB,jump,stand,touchSteer," +
            "gasB,brakeB,steerB,leanB,wshiftB";

        public static bool Active { get { return RecPath.Length > 0 || ReplayPath.Length > 0; } }
        // MCP-мост (/rec): счётчик кадров записи и расхождение реплея с записью, м
        public static int Frames { get { return idx; } }
        public static double DivMax { get { return divMax; } }
        public static bool Recording { get { return RecPath.Length > 0; } }

        // первый Step в play: открыть файл записи / прочитать файл реплея
        static void Begin()
        {
            if (RecPath.Length > 0)
            {
                w = new StreamWriter(RecPath, false, new UTF8Encoding(false));
                w.Write(HEADER); w.Write('\n');
            }
            else
            {
                rp = File.ReadAllLines(ReplayPath);
                if (rp.Length < 2)
                {
                    Debug.Log("REPLAY файл пуст/без данных: " + ReplayPath);
                    rp = null;
                }
                else if (rp[0] != HEADER)
                    Debug.Log("REPLAY WARN хедер не совпал (билд другой?) — колонки могут съехать");
            }
        }

        public static void Step(double dt)
        {
            if (!Active) return;
            Bike b = Sim.bike;
            bool inPlay = Sim.state == "play";
            if (w == null && rp == null) { if (!inPlay) return; Begin(); }
            t += dt;
            if (RecPath.Length > 0)
            {
                if (!inPlay) return;   // меню/прочее не пишем — реплей стартует с шага 0 игры
                Record(b, dt);
            }
            else
            {
                Replay(b);
            }
        }

        static void Record(Bike b, double dt)
        {
            PlayerKeys pk = Sim.pk; BotKeys bk = Sim.bk;
            // фронты передач: физика может съесть команду позже — логируем
            // только первый кадр фронта, реплей выставит флаг ровно на этот кадр
            bool gu = pk.gearUp && !lastGu, gd = pk.gearDown && !lastGd;
            lastGu = pk.gearUp; lastGd = pk.gearDown;
            w.Write(idx.ToString(IC)); w.Write(',');
            w.Write(t.ToString("F3", IC)); w.Write(',');
            w.Write(b.speed.ToString("F3", IC)); w.Write(',');
            w.Write(b.x.ToString("F3", IC)); w.Write(',');
            w.Write(b.z.ToString("F3", IC)); w.Write(',');
            w.Write(b.yaw.ToString("F4", IC)); w.Write(',');
            w.Write(World.SurfaceIdx(b.x, b.z).ToString(IC)); w.Write(',');
            w.Write(F(pk.gas)); w.Write(','); w.Write(F(pk.brake)); w.Write(',');
            w.Write(F(pk.steerL)); w.Write(','); w.Write(F(pk.steerR)); w.Write(',');
            w.Write(F(pk.leanL)); w.Write(','); w.Write(F(pk.leanR)); w.Write(',');
            w.Write(F(pk.weightF)); w.Write(','); w.Write(F(pk.weightB)); w.Write(',');
            w.Write(F(pk.jump)); w.Write(','); w.Write(F(pk.stand)); w.Write(',');
            w.Write(F(gu)); w.Write(','); w.Write(F(gd)); w.Write(',');
            // аналоговые входы — round-trip "R", не F3: бот даёт steer/lean
            // непрерывно, округление до 0.001 на кадре даёт хаотическому
            // дрейфу байка ничтожный на вид толчок (реплей-тест: divMax 333 м)
            w.Write(pk.touchSteer.ToString("R", IC)); w.Write(',');
            w.Write(F(bk.gas)); w.Write(','); w.Write(F(bk.brake)); w.Write(',');
            w.Write(bk.steer.ToString("R", IC)); w.Write(',');
            w.Write(bk.lean.ToString("R", IC)); w.Write(',');
            w.Write(F(bk.wshift != 0)); w.Write('\n');
            idx++;
            flushT += dt;
            if (flushT > 5) { flushT = 0; w.Flush(); }   // как телеметрия
        }

        static void Replay(Bike b)
        {
            PlayerKeys pk = Sim.pk; BotKeys bk = Sim.bk;
            // rp[0] — заголовок CSV: данные шага k лежат в rp[k+1]. Старый
            // вариант брал rp[idx] и сдвигал входы на шаг (вход шага 0 записи
            // не применялся никогда) — реплей расходился с записью с 2-го
            // фикс-шага (rpm 847 против 901 на шаге 1)
            int li = idx + 1;
            if (rp == null || li >= rp.Length)
            {
                Debug.Log("REPLAY DONE idx=" + idx + " divMax=" + divMax.ToString("F2", IC) + " м");
                Application.Quit();
                return;
            }
            // бот молчит: руль только из записи
            bk.gas = bk.brake = false; bk.steer = 0; bk.lean = 0; bk.wshift = 0;
            {
                string[] c = rp[li].Split(SEP, StringSplitOptions.None);
                if (c.Length < 25) { Debug.Log("REPLAY битая строка idx=" + idx); Application.Quit(); return; }
                pk.gas = c[7] != "0"; pk.brake = c[8] != "0";
                pk.steerL = c[9] != "0"; pk.steerR = c[10] != "0";
                pk.leanL = c[11] != "0"; pk.leanR = c[12] != "0";
                pk.weightF = c[13] != "0"; pk.weightB = c[14] != "0";
                pk.jump = c[15] != "0"; pk.stand = c[16] != "0";
                pk.touchSteer = D(c[17]);
                pk.gearUp = c[18] != "0"; pk.gearDown = c[19] != "0";
                bk.gas = c[20] != "0"; bk.brake = c[21] != "0";
                bk.steer = D(c[22]); bk.lean = D(c[23]);
                bk.wshift = D(c[24]) != 0 ? 1 : 0;
                // детерминизм-контроль: расхождение живой траектории с записью
                double dx = b.x - D(c[3]), dz = b.z - D(c[4]);
                double d = Math.Sqrt(dx * dx + dz * dz);
                if (d > divMax) divMax = d;
                if (d > 2 && !divLogged)
                {
                    divLogged = true;
                    Debug.Log("REPLAY DIVERGE idx=" + idx + " запись (" + D(c[3]).ToString("F1", IC) + "," + D(c[4]).ToString("F1", IC) +
                              ") против (" + b.x.ToString("F1", IC) + "," + b.z.ToString("F1", IC) + ") d=" + d.ToString("F2", IC));
                }
            }
            idx++;
        }

        static double D(string s) { double v; return double.TryParse(s, NumberStyles.Float, IC, out v) ? v : 0; }
        static string F(bool b) { return b ? "1" : "0"; }

        public static void Shutdown()
        {
            if (w == null) return;
            Debug.Log("REC DONE кадров=" + idx);
            w.Flush(); w.Close(); w = null;
        }
    }
}
