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
        }

        // Луп мотора — не гудение, а выхлоп одноцилиндрового 4-тактного:
        // 27 хлопков в секунду (шумовой щелчок с экспоненциальным спадом +
        // низкий «бум»), под ними непрерывный низкий рокот (периодические
        // целые частоты 31/47/73 Гц — шва в лупе нет) и редкий металлический
        // дребезг. Хлопки с фазой t*27 → на границе лупа фаза та же; шумовой
        // щелчок на стыке подмазан 256-сэмпловым кроссфейдом.
        static AudioClip EngineClip()
        {
            int n = SR;
            const int POPS = 27;
            float[] data = new float[n];
            for (int i = 0; i < n; i++)
            {
                double t = (double)i / SR;
                double ph = t * POPS;
                double tp = (ph - Math.Floor(ph)) / POPS;    // сек. от начала хлопков
                // выхлоп: щелчок (распад ~22 мс) + бум 58 Гц (распад ~36 мс).
                // щелчок — доминанта: офлайн-зеркало DSP показало, что при
                // crack*0.5
                // рокот перекрывал хлопков (огибающая плоская, 0 пиков/с)
                double crack = (M.Hash2(i, 11) - 0.5) * 2 * Math.Exp(-tp * 45);
                double thump = Math.Sin(2 * Math.PI * 58 * tp) * Math.Exp(-tp * 28);
                // рокот: целые частоты + медленный beating — периодичен по лупу
                double rumble = 0.30 * (Math.Sin(2 * Math.PI * 31 * t)
                          + 0.6 * Math.Sin(2 * Math.PI * 47 * t + 1.3)
                          + 0.4 * Math.Sin(2 * Math.PI * 73 * t + 2.1));
                rumble *= 0.65 + 0.35 * Math.Sin(2 * Math.PI * 6 * t);
                // металлический дребезг: редкие короткие щелчки (~11/с)
                double clat = M.Hash2(i, 17) > 0.9994 ? (M.Hash2(i, 19) - 0.5) * 2 : 0;
                double s = crack * 0.85 + thump * 0.5 + rumble * 0.28 + clat * 0.10;
                data[i] = (float)(s * 0.5);
            }
            // кроссфейд стыка: хвост подмешиваем в начало
            int cf = 256;
            for (int i = 0; i < cf; i++)
            {
                double w = i / (double)cf;
                data[i] = (float)(data[i] * w + data[n - cf + i] * (1 - w));
            }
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
            int n = (int)(SR * ((tag == "crash" || tag == "drift") ? 0.35 : 0.18));
            float[] data = new float[n];
            for (int i = 0; i < n; i++)
            {
                double t = (double)i / SR;
                double w = i / (double)n;                 // огибающая: атака-спад
                double env = w < 0.08 ? w / 0.08 : Math.Pow(1 - (w - 0.08) / 0.92, 2);
                double s;
                switch (tag)
                {
                    case "crash":
                        s = (M.Hash2(i, 3) - 0.5) * 2 * (0.4 + 0.6 * Math.Sin(t * 90));
                        break;
                    case "land":
                        s = Math.Sin(t * 2 * Math.PI * (120 - 60 * w));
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
                        s = (M.Hash2(i, 7) - 0.5) * (0.55 + 0.45 * Math.Sin(t * 2 * Math.PI * 23));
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
        public static void UpdateEngine(double speed, double slip, bool gas, double x, double y, double z)
        {
            if (!installed || engine == null) return;
            engine.pitch = (float)M.Clamp(0.55 + Math.Abs(speed) * 0.045 + slip * 0.5 + (gas ? 0.12 : 0), 0.4, 2.4);
            // на холостых выхлоп тише, на газу и при пробуксовке громче и выше
            engine.volume = Muted ? 0f : (float)M.Clamp(0.16 + (gas ? 0.2 : 0.06) + slip * 0.1, 0.1, 0.5);
            engine.transform.position = new Vector3((float)x, (float)y, (float)z);
            shots[shotIdx].transform.position = engine.transform.position;
        }
    }
}