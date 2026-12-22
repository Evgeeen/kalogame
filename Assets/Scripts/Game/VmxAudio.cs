// Звук Unity-порта: в билде Sim.OnSfx ни разу не присваивался — Sfx() был
// no-op и играл только js-порт voxel-mx.html. Здесь процедурный звук без
// ассетов: луп мотора-одноцилиндровика (выхлопные хлопковатые щелчки +
// рокот, целые частоты — шва в лупе нет) с питчем от скорости/пробуксовки/
// газа и одношотовыe краш/прыжок/приземление/трюк/задача/флаг. Мют —
// клавиша M или кнопка в HUD (VmxAudio.Muted). AudioListener вешается
// здесь же: в сцене его не было ни у камеры, ни где-либо ещё.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Vmx
{
    public static class VmxAudio
    {
        const int SR = 22050;
        // кнопка/клавиша M: Muted глушит и мотор, и одношоты
        public static bool Muted;
        static GameObject go;
        static AudioSource engine;
        static AudioSource[] shots = new AudioSource[4];
        static int shotIdx;
        static Dictionary<string, AudioClip> cache = new Dictionary<string, AudioClip>();
        static bool installed;

        public static void Install()
        {
            if (installed) return;
            installed = true;
            go = new GameObject("vmxAudio");
            go.AddComponent<AudioListener>();
            engine = go.AddComponent<AudioSource>();
            engine.loop = true;
            engine.playOnAwake = false;
            engine.clip = EngineClip();
            engine.volume = 0.3f;
            engine.spatialBlend = 1f;
            engine.minDistance = 5f;
            engine.maxDistance = 80f;
            for (int i = 0; i < shots.Length; i++)
            {
                shots[i] = go.AddComponent<AudioSource>();
                shots[i].playOnAwake = false;
                shots[i].volume = 0.5f;
                shots[i].spatialBlend = 0.6f;
                shots[i].minDistance = 4f;
                shots[i].maxDistance = 60f;
            }
            engine.Play();
            Sim.OnSfx = Play;
            VmxWavTap.Path0 = VmxGame.WavPath; VmxWavTap.Seconds = VmxGame.WavSec;
            go.AddComponent<VmxWavTap>();
        }

        // Луп мотора — не гудение, а выхлоп одноцилиндрового 4-тактного:
        // 27 хлопков в секунду (шумовой щелчок с экспоненциальным спадом +
        // низкий «бум»), под ними непрерывный низкий рокот (периодические
        // целые частоты 31/47/73 Гц — шва в лупе нет) и редкий металлический
        // дребезг. Хлопки с фазой t*27 → на границе лупа фаза та же; шумовой
        // щелчок на стыке подмазан 256-сэмпловым кроссфейдом.
        static AudioClip EngineClip()
        {
            // Офлайн-зеркало синтеза (та же формула на Python): старый луп —
            // 66 % энергии выше 3.5 кГц (сплошное шипение: шумовые хлопки за
            // период 37 мс затухали лишь до 19 %), постоянная 0.012 и щелчок
            // на стыке. Ниже: двухполюсной ФНЧ щелчка (94 % энергии ниже
            // 3.5 кГц), тело хлопка с гармониками, бесшовный стык, DC = 0
            int n = SR;
            const int POPS = 27, CF = 256;
            float[] full = new float[n + CF];
            double lp = 0, lp2 = 0;
            for (int i = 0; i < n + CF; i++)
            {
                double t = (double)i / SR;
                double ph = t * POPS;
                double tp = (ph - Math.Floor(ph)) / POPS;    // сек. от начала хлопков
                // выхлоп: щелчок (распад ~22 мс) + бум 58 Гц (распад ~36 мс).
                // Щелчок — доминанта (при crack*0.5 рокот перекрывал хлопки:
                // огибающая плоская, 0 пиков/с). Шум щелчка — ПОЛОСОВОЙ (ФНЧ
                // ~2.2 кГц): белый шум после питча ×2 на оборотах уходил выше
                // Найквиста и читался шипением; тело хлопка усилено второй и
                // третьей гармониками, чтобы на высоких оборотах оставался
                // «выстрел», а не песок
                double noise = (M.Hash2(i, 11) - 0.5) * 2;
                lp += 0.40 * (noise - lp);
                lp2 += 0.40 * (lp - lp2);
                double crack = lp2 * 3.1 * Math.Exp(-tp * 45);
                double thump = Math.Sin(2 * Math.PI * 58 * tp) * Math.Exp(-tp * 28)
                             + 0.45 * Math.Sin(2 * Math.PI * 116 * tp + 0.6) * Math.Exp(-tp * 34)
                             + 0.22 * Math.Sin(2 * Math.PI * 174 * tp + 1.1) * Math.Exp(-tp * 42);
                // рокот: целые частоты + медленный beating — периодичен по лупу
                double rumble = 0.30 * (Math.Sin(2 * Math.PI * 31 * t)
                          + 0.6 * Math.Sin(2 * Math.PI * 47 * t + 1.3)
                          + 0.4 * Math.Sin(2 * Math.PI * 73 * t + 2.1));
                rumble *= 0.65 + 0.35 * Math.Sin(2 * Math.PI * 6 * t);
                // металлический дребезг: редкие короткие щелчки (~11/с), тоже полосовой
                double nz2 = (M.Hash2(i, 17) - 0.5) * 2;
                lp2 += 0.45 * (nz2 - lp2);
                double clat = M.Hash2(i, 17) > 0.9994 ? lp2 : 0;
                double s = crack * 0.42 + thump * 0.55 + rumble * 0.28 + clat * 0.5;
                full[i] = (float)(s * 0.5);
            }
            // бесшовный стык: в начало лупа вливается ПРОДОЛЖЕНИЕ сигнала за
            // его концом (CF сэмплов), на стыке идут соседние сэмплы одного
            // сигнала. Прежде подмешивался хвост самого лупа — раз в секунду
            // щёлкал скачок случайной амплитуды
            float[] data = new float[n];
            Array.Copy(full, data, n);
            for (int i = 0; i < CF; i++)
            {
                double w = i / (double)CF;
                data[i] = (float)(full[i] * w + full[n + i] * (1 - w));
            }
            // без постоянной составляющей: хлопок — односторонний распад, его
            // среднее за луп не ноль (на выходе — смещение диффузора)
            double mean = 0;
            for (int i = 0; i < n; i++) mean += data[i];
            mean /= n;
            for (int i = 0; i < n; i++) data[i] -= (float)mean;
            AudioClip clip = AudioClip.Create("vmxEngine", n, 1, SR, false);
            clip.SetData(data, 0);
            return clip;
        }

        static AudioClip Clip(string tag)
        {
            AudioClip c;
            if (cache.TryGetValue(tag, out c)) return c;
            c = Make(tag);
            cache[tag] = c;
            return c;
        }

        static AudioClip Make(string tag)
        {
            int n = (int)(SR * ((tag == "crash" || tag == "drift" || tag == "squeal" || tag == "bumpstop") ? 0.35 : 0.18));
            float[] data = new float[n];
            double lpN = 0;   // ФНЧ шумовых одношотов: белый шум читался «пшш»
            for (int i = 0; i < n; i++)
            {
                double t = (double)i / SR;
                double w = i / (double)n;                 // огибающая: атака-спад
                double env = w < 0.08 ? w / 0.08 : Math.Pow(1 - (w - 0.08) / 0.92, 2);
                double s;
                switch (tag)
                {
                    case "crash":
                        // удар: полосовой шум (срез ~1.2 кГц), треск 14 Гц
                        lpN += 0.35 * ((M.Hash2(i, 3) - 0.5) * 2 - lpN);
                        s = lpN * 2.0 * (0.4 + 0.6 * Math.Sin(t * 90));
                        break;
                    case "land":
                        // удар о грунт: низкий тон + короткий глухой шум
                        // (чистый синус 60-120 Гц на маленьких динамиках неслышен)
                        lpN += 0.35 * ((M.Hash2(i, 5) - 0.5) * 2 - lpN);
                        s = Math.Sin(t * 2 * Math.PI * (120 - 60 * w)) * 0.8
                          + lpN * 2.4 * Math.Exp(-t * 60) * 2.0;
                        break;
                    case "jump":
                        s = Math.Sin(t * 2 * Math.PI * (300 + 500 * w));
                        break;
                    case "trick":
                        s = Math.Sin(t * 2 * Math.PI * (440 + 220 * Math.Sin(t * 2 * Math.PI * 9)));
                        break;
                    case "task":
                        s = Math.Sin(t * 2 * Math.PI * 523) * (w < 0.5 ? 1 : 0)
                          + Math.Sin(t * 2 * Math.PI * 784) * (w >= 0.33 && w < 0.83 ? 1 : 0)
                          + Math.Sin(t * 2 * Math.PI * 1046) * (w >= 0.66 ? 1 : 0);
                        break;
                    case "flag":
                        s = Math.Sin(t * 2 * Math.PI * 880);
                        break;
                    case "drift":
                        // снос: шум, модулированный частотой трения покрышки
                        lpN += 0.30 * ((M.Hash2(i, 7) - 0.5) * 2 - lpN);
                        s = lpN * 2.3 * (0.55 + 0.45 * Math.Sin(t * 2 * Math.PI * 23));
                        break;
                    // ---- этап 5а: события реального состояния ----
                    case "shift":
                        // переключение передач: механический лязг — короткий
                        // шумовой щелчок + металлический призвук 240 Гц
                        lpN += 0.5 * ((M.Hash2(i, 13) - 0.5) * 2 - lpN);
                        s = lpN * 2.2 * Math.Exp(-t * 80)
                          + Math.Sin(t * 2 * Math.PI * 240) * 0.5 * Math.Exp(-t * 110);
                        break;
                    case "bump":
                        // сильное сжатие подвески (пробой на яме): глухой тон
                        lpN += 0.3 * ((M.Hash2(i, 19) - 0.5) * 2 - lpN);
                        s = Math.Sin(t * 2 * Math.PI * (95 - 25 * w)) * 0.75
                          + lpN * 1.4 * Math.Exp(-t * 55);
                        break;
                    case "rebound":
                        // отбой (выбоинка): короткий металлический щелчок
                        lpN += 0.45 * ((M.Hash2(i, 21) - 0.5) * 2 - lpN);
                        s = lpN * 1.5 * Math.Exp(-t * 110)
                          + Math.Sin(t * 2 * Math.PI * 330) * 0.35 * Math.Exp(-t * 140);
                        break;
                    case "bumpstop":
                        // удар отбойника: тяжёлый удар + металлический звон
                        lpN += 0.3 * ((M.Hash2(i, 25) - 0.5) * 2 - lpN);
                        s = Math.Sin(t * 2 * Math.PI * (140 - 70 * w)) * 0.9
                          + lpN * 2.4 * Math.Exp(-t * 42)
                          + Math.Sin(t * 2 * Math.PI * 1150) * 0.22 * Math.Exp(-t * 55);
                        break;
                    case "squeal":
                        // визг/скрип шины при большом κ: узкополосный писк
                        // 1.0-1.4 кГц с огибающей трения 27 Гц + шипение
                        lpN += 0.55 * ((M.Hash2(i, 23) - 0.5) * 2 - lpN);
                        s = (lpN * 1.5 + Math.Sin(t * 2 * Math.PI * (1050 + 300 * w)) * 0.5)
                            * (0.6 + 0.4 * Math.Sin(t * 2 * Math.PI * 27));
                        break;
                    default:
                        s = (M.Hash2(i, 5) - 0.5);
                        break;
                }
                data[i] = (float)(s * env * 0.7);
            }
            AudioClip clip = AudioClip.Create("vmx_" + tag, n, 1, SR, false);
            clip.SetData(data, 0);
            return clip;
        }

        public static void Play(string tag)
        {
            if (!installed || Muted) return;
            AudioSource s = shots[shotIdx];
            shotIdx = (shotIdx + 1) % shots.Length;
            s.clip = Clip(tag);
            s.Play();
        }

        // мотор каждый кадр из VmxGame.UpdateBikeMesh: питч от скорости и
        // пробуксовки, громкость от газа; позиция — на байке
        static bool running = true;
        // мотор звучит только в игре и без паузы: AudioSource не слушает
        // Time.timeScale, на паузе и на экране итогов гудел последней нотой
        public static void SetRunning(bool on)
        {
            if (!installed || engine == null || on == running) return;
            running = on;
            if (on) engine.UnPause(); else engine.Pause();
        }

        // Мотор — по оборотам двигателя (VmxVehicle): на холостых 900 об. —
        // 10.8 хлопка/с, на отсечке 10 500 — 62. Нота растёт по каждой
        // передаче и падает на переключении (вниз на 4200). Прежняя связь
        // «питч от скорости + 0.5·пробуксовка + 0.12·газ» без сглаживания
        // давала монотонный гул без передач и рывки ноты на каждой кочке
        // (пробуксовка скакала с нагрузкой). Показатель 0.75 сжимает верхнюю
        // половину тахометра, чтобы она не «залипала» на пределе питча.
        // Питч и громкость — с лагом 10/9 в секунду
        static float pitchSm = 0.4f, volSm = 0.2f;
        public static void UpdateEngine(double rpm, double throttle, double slip, bool limiter, double x, double y, double z)
        {
            if (!installed || engine == null) return;
            float dt = UnityEngine.Time.unscaledDeltaTime;
            double r = M.Clamp((rpm - 900) / 8300.0, 0, 1.2);
            float pitchT = (float)M.Clamp(0.40 + 1.9 * Math.Pow(r, 0.75), 0.2, 2.6);
            // Уровень: запись микса 184 дала в среднем −28 дБFS (типично для
            // мотора в игре −18…−12) — поднято с 0.15–0.46 до 0.22–0.70; пик
            // лупа 0.61 × 0.70 + одношот ≤ 0.35 — клиппинга нет
            float volT = (float)M.Clamp(0.22 + 0.30 * throttle + 0.06 * r + 0.08 * slip, 0.18, 0.70);
            // отсечка: мотор «дребезжит» — громкость мигает 14 раз в секунду
            if (limiter) volT *= Math.Floor(UnityEngine.Time.unscaledTime * 14) % 2 < 0.5 ? 1f : 0.45f;
            pitchSm += (pitchT - pitchSm) * UnityEngine.Mathf.Min(1, dt * 10);
            volSm += (volT - volSm) * UnityEngine.Mathf.Min(1, dt * 9);
            engine.pitch = pitchSm;
            engine.volume = Muted ? 0f : volSm;
            engine.transform.position = new Vector3((float)x, (float)y, (float)z);
            shots[shotIdx].transform.position = engine.transform.position;
        }

        // ---- этап 5а: события звука от реального состояния (вызов каждый
        // кадр из VmxGame.UpdateBikeMesh, ПОСЛЕ UpdateEngine — позиция
        // одношотов там уже выставлена). Источник — фасад двигателя
        // (VmxVehicle.engine: Rpm/Gear/Throttle), SuspensionSystem
        // (bumpHits — счётчик пробоев отбойника, срабатывает фронтом;
        // sDot > 0 — сжатие, < 0 — отбой) и WheelState (|κ| пробуксовки).
        // Прежних фейковых драйверов здесь не было: мотор уже на оборотах
        // (этап 4б), одношоты — от игровых событий Sim ----
        static int prevGear = -1;
        static int prevBumpF = -1, prevBumpR = -1;
        static float cdBumpF, cdBumpR, cdReb, cdSqueal;
        public static void UpdateRide()
        {
            if (!installed || engine == null) return;
            VmxVehicle veh = VmxVehicle.Inst;
            if (veh == null) return;
            EngineModel eng = VmxVehicle.engine;
            float now = UnityEngine.Time.unscaledTime;
            // нагрузка двигателя (задавливание): газ при низких оборотах —
            // мотор «тужится»; луп фиксирован, нагрузка выражается
            // просадкой громкости (после UpdateEngine — умножением)
            double load = M.Clamp(eng.Throttle * (1 - M.Clamp((eng.Rpm - 1500) / 5000.0, 0, 1)), 0, 1);
            engine.volume *= (float)(1 - 0.18 * load);
            // переключение передач: фронт по реальной передаче КПП
            int gear = eng.Gear;
            if (prevGear >= 0 && gear != prevGear) Play("shift");
            prevGear = gear;
            // подвеска: удар отбойника — фронт счётчика bumpHits (надёжен
            // против 100 Гц физики; кулдаун 0.15 с — дребезг отбойника
            // не должен строчить выстрелами)
            FrontFork f = SuspensionSystem.front;
            RearSwingarm r = SuspensionSystem.rear;
            if (prevBumpF >= 0 && f.bumpHits != prevBumpF && now - cdBumpF > 0.15f)
            {
                cdBumpF = now;
                Play("bumpstop");
            }
            prevBumpF = f.bumpHits;
            if (prevBumpR >= 0 && r.bumpHits != prevBumpR && now - cdBumpR > 0.15f)
            {
                cdBumpR = now;
                Play("bumpstop");
            }
            prevBumpR = r.bumpHits;
            // пробой/отбой по скорости хода: сильное сжатие (>1.8 м/с) и
            // резкий отбой (<−1.2 м/с); кулдаун 0.2 с
            bool hardComp = (f.contact && f.sDot > 1.8) || (r.contact && r.sDot > 1.8);
            if (hardComp && now - cdBumpF > 0.2f && now - cdBumpR > 0.2f)
            {
                cdBumpF = now; cdBumpR = now;
                Play("bump");
            }
            bool hardReb = (f.contact && f.sDot < -1.2) || (r.contact && r.sDot < -1.2);
            if (hardReb && now - cdReb > 0.25f)
            {
                cdReb = now;
                Play("rebound");
            }
            // визг шины: большое |κ| на колесе в контакте и скорость —
            // пробуксовка или блокировка при торможении (кулдаун 0.3 с:
            // клип 0.35 с, прерывистый визг честнее непрерывного)
            double kapF = VmxVehicle.whF.contact ? Math.Abs(VmxVehicle.whF.kappa) : 0;
            double kapR = VmxVehicle.whR.contact ? Math.Abs(VmxVehicle.whR.kappa) : 0;
            double spd = Sim.bike.speed;
            if ((kapF > 0.45 || kapR > 0.45) && Math.Abs(spd) > 2.5 && now - cdSqueal > 0.3f)
            {
                cdSqueal = now;
                Play("squeal");
            }
        }
    }

    // Отладочная запись финального микса (hash wav=/path.wav, wsec=N):
    // компонент на том же объекте, что и AudioListener, получает весь микс в
    // OnAudioFilterRead (в аудиопотоке — только копирование в буфер), файл
    // пишется задачей из пула. Захват с монитора наушников (pw-record) давал
    // смещённый и в 8 раз задавленный сигнал — верить можно только этому тракту
    public class VmxWavTap : MonoBehaviour
    {
        public static string Path0 = "";
        public static float Seconds = 12;
        static VmxWavTap inst;
        float[] buf; int need, filled, ch, sr; bool armed, done;
        void Awake()
        {
            inst = this;
            if (Path0.Length == 0) { enabled = false; return; }
            sr = AudioSettings.outputSampleRate > 0 ? AudioSettings.outputSampleRate : 48000;
            ch = 2;
            need = (int)(sr * Seconds) * ch;
            buf = new float[need];
        }
        public static void Arm() { if (inst != null && inst.buf != null) inst.armed = true; }
        void OnAudioFilterRead(float[] data, int channels)
        {
            if (!armed || done || buf == null) return;
            if (channels != ch)
            {
                ch = channels; need = (int)(sr * Seconds) * ch; buf = new float[need]; filled = 0;
            }
            int n = Math.Min(data.Length, need - filled);
            Array.Copy(data, 0, buf, filled, n);
            filled += n;
            if (filled >= need) { done = true; Write(); }
        }
        void Write()
        {
            float[] b = buf; int c = ch, s = sr, frames = b.Length / c; string path = Path0;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    byte[] w = new byte[44 + frames * c * 2];
                    Action<byte[], int, uint> w32 = (o, p, v) => { o[p] = (byte)v; o[p + 1] = (byte)(v >> 8); o[p + 2] = (byte)(v >> 16); o[p + 3] = (byte)(v >> 24); };
                    Action<byte[], int, ushort> w16 = (o, p, v) => { o[p] = (byte)v; o[p + 1] = (byte)(v >> 8); };
                    byte[] h = System.Text.Encoding.ASCII.GetBytes("RIFF");
                    Array.Copy(h, 0, w, 0, 4); w32(w, 4, (uint)(w.Length - 8));
                    Array.Copy(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "), 0, w, 8, 8);
                    w32(w, 16, 16); w16(w, 20, 1); w16(w, 22, (ushort)c); w32(w, 24, (uint)s);
                    w32(w, 28, (uint)(s * c * 2)); w16(w, 32, (ushort)(c * 2)); w16(w, 34, 16);
                    Array.Copy(System.Text.Encoding.ASCII.GetBytes("data"), 0, w, 36, 4); w32(w, 40, (uint)(frames * c * 2));
                    int p = 44;
                    for (int i = 0; i < b.Length; i++)
                    {
                        float v = b[i]; if (v > 1f) v = 1f; if (v < -1f) v = -1f;
                        w16(w, p, (ushort)(short)(v * 32767f)); p += 2;
                    }
                    System.IO.File.WriteAllBytes(path, w);
                    UnityEngine.Debug.Log("WAV written " + path + " frames=" + frames + " ch=" + c + " sr=" + s);
                }
                catch (Exception e) { UnityEngine.Debug.Log("WAV FAILED " + e.Message); }
            });
        }
    }
}
