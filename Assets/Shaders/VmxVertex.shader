// Воксельный мир раскрашен ВЕРШИНАМИ (COLOR), а Standard-шейдер их игнорирует —
// поэтому здесь свой простой шейдер. Версия URP (проект переведён на URP 17.0.4,
// пакет встроен в редактор): свет через GetMainLight, туман через MixFog из
// URP (параметры — RenderSettings.fog, как и в built-in), плюс процедурная
// зернистость поверх вершинного цвета (value noise в мировых XZ), чтобы
// плоские треугольники не выглядели бумажными пятнами.
// Референс-апгрейд: поверх вершинного цвета класс-текстуры (triplanar,
// Resources/vmtex), нормаль пертурируется градиентом текстуры (бамп — свет
// перестаёт «кататься» по плоскостям), вода получает блик солнца и движение
// ряби, всё освещение проходит через мягкий грейд (knee-тонмап + saturation
// + тёплое солнце / холодная тень) — плоский «пластик» уходит в читаемые
// поверхности. Грейд дублируется в Vmx/Sky, а fogColor и цвета неба в C#
// задаются уже проградированными, чтобы горизонт совпадал.
Shader "Vmx/VertexLit"
{
    Properties
    {
        _BaseColor ("Base Color", Color) = (1, 1, 1, 1)
        _WindAmp ("Wind Amplitude", Float) = 0.06
        _DirtTex ("Dirt", 2D) = "white" {}
        _GrassTex ("Grass", 2D) = "white" {}
        _RockTex ("Rock", 2D) = "white" {}
        _SandTex ("Sand", 2D) = "white" {}
        _SnowTex ("Snow", 2D) = "white" {}
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" }
        Pass
        {
            Name "VmxForward"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            // GPU instancing: террейн рисует деревья/камни инстансами прототипов
            #pragma multi_compile_instancing
            // detail-bump (десктопный пресет VmxQuality.DetailBump): keyword
            // включает высокочастотное пертурирование нормали; на lite-ветка
            // вырезана компилятором, стоимость нулевая
            #pragma multi_compile _ VmxDetailBump
            // ветер (десктопный пресет VmxQuality.Wind): покачивание вершин,
            // у которых в UV.x записан flex 0..1 (основание 0, макушка 1).
            // Пишет его AddMesh для тайлов shrubs/tufts; деревья с коллайдерами
            // этот материал не получают — коллайдеры не дрейфуют
            #pragma multi_compile _ VmxWind
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ShaderVariablesFunctions.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            // цвет материала: у чанков белый (цвет приходит вершинами),
            // у воды — синий: примитив Plane не имеет vertex colors
            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                float _WindAmp;
            CBUFFER_END

            TEXTURE2D(_DirtTex); SAMPLER(sampler_DirtTex);
            TEXTURE2D(_GrassTex); SAMPLER(sampler_GrassTex);
            TEXTURE2D(_RockTex); SAMPLER(sampler_RockTex);
            TEXTURE2D(_SandTex); SAMPLER(sampler_SandTex);
            TEXTURE2D(_SnowTex); SAMPLER(sampler_SnowTex);

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 color : COLOR;
                // uv.x = flex ветра (пишет AddMesh для shrubs/tufts); у
                // остальных мешей канала нет — семантика читается нулём
                float2 uv : TEXCOORD0;
            };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                float4 color : TEXCOORD2;
                float fogFactor : TEXCOORD3;
            };

            // процедурная зернистость: value noise без текстур-ассетов (работает в WebGL)
            float hash21(float2 p)
            {
                p = frac(p * float2(123.34, 345.45));
                p += dot(p, p + 34.345);
                return frac(p.x * p.y);
            }
            float vnoise(float2 p)
            {
                float2 i = floor(p), f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(hash21(i), hash21(i + float2(1, 0)), f.x),
                            lerp(hash21(i + float2(0, 1)), hash21(i + float2(1, 1)), f.x), f.y);
            }

            // трипланар-сэмпл класс-текстуры: верх (XZ) для плоских участков,
            // боковые проекции для стен уступов — на вертикалях текстура не
            // растягивается в полосу
            float3 triplanar(float3 w3, float2 uvxz, float2 uvxy, float2 uvzy, TEXTURE2D_PARAM(tex, samp))
            {
                float3 a = SAMPLE_TEXTURE2D(tex, samp, uvxy).rgb;
                float3 b = SAMPLE_TEXTURE2D(tex, samp, uvzy).rgb;
                float3 c = SAMPLE_TEXTURE2D(tex, samp, uvxz).rgb;
                return w3.y * c + w3.z * a + w3.x * b;
            }

            // общий грейд: мягкий knee-тонмап, saturation +12%, тёплый свет,
            // холодный lift в тенях. Тот же — в Vmx/Sky
            float3 vmxGrade(float3 c)
            {
                c = max(c, 0.0);
                c = c / (1.0 + c * 0.15);
                float lum = dot(c, float3(0.299, 0.587, 0.114));
                // saturation 1.12: c*1.12 - 0.12*lum; HLSLcc на glcore/vulkan
                // не принял бы одноаргументный float3(lum)
                c = c * 1.12 - lum * float3(0.12, 0.12, 0.12);
                c *= float3(1.02, 1.0, 0.985);
                c += float3(0.010, 0.012, 0.016) * (1.0 - saturate(lum * 2.0));
                return c;
            }

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionWS = TransformObjectToWorld(IN.positionOS.xyz);
            #if defined(VmxWind)
                // ветер: две рассинхронные синусоиды по фазе в мировых XZ —
                // соседи не качаются синхронно; смещение гасится у основания
                // (flex=0) и растёт к макушке (flex=1); Y просаживается
                // пропорционально отклону, чтобы трава не «вставала дыбом»
                float fl = IN.uv.x;
                if (fl > 0.001)
                {
                    float t = _Time.y;
                    float2 w0 = OUT.positionWS.xz;
                    float sw = sin(t * 1.7 + w0.x * 0.45 + w0.y * 0.31) * 0.62
                             + sin(t * 2.9 + w0.x * 0.21 - w0.y * 0.44) * 0.38;
                    OUT.positionWS.xz += float2(sw, sin(t * 2.2 + w0.y * 0.37) * 0.5) * fl * _WindAmp;
                    OUT.positionWS.y -= abs(sw) * fl * _WindAmp * 0.12;
                }
            #endif
                OUT.positionCS = TransformWorldToHClip(OUT.positionWS);
                OUT.normalWS = TransformObjectToWorldNormal(IN.normalOS);
                OUT.color = IN.color;
                OUT.fogFactor = ComputeFogFactorZ0ToFar(OUT.positionCS.z);
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                float3 n = normalize(IN.normalWS);
                Light L = GetMainLight();
                // реальные тени: URP-карта есть (Soft, каскады и дистанция —
                // VmxGame.BootWorld), но поверхности её не читали — мир выходил
                // бумажным. Без тени и амбиент, и прямая составляющая гасятся
                float sh = MainLightRealtimeShadow(TransformWorldToShadowCoord(IN.positionWS));
                // зернистая «текстура»: три частоты шума по мировым XZ —
                // разбивает плоские цветовые пятна на мелкую крапинку
                float2 w = IN.positionWS.xz;
                float nz = vnoise(w * 0.35) * 0.5 + vnoise(w * 1.7) * 0.3 + vnoise(w * 6.0) * 0.2;
                float detail = 0.78 + 0.44 * nz;
                // детайл по классу поверхности: класс лежит в альфе вершинного
                // цвета (cls*36+18, 0..234); у props и воды a=255 → класс 7 →
                // без детайла, они идут как раньше
                float cls = floor((IN.color.a * 255.0 - 18.0) / 36.0 + 0.5);
                float3 col = IN.color.rgb;
                float3 w3 = abs(n);
                w3 /= w3.x + w3.y + w3.z + 1e-4;
                float2 uvxz = w * 0.13;
                float2 uvxy = float2(w.x, IN.positionWS.y) * 0.13;
                float2 uvzy = float2(w.y, IN.positionWS.y) * 0.13;
                float spec = 0;
                if (cls > 1.5 && cls < 2.5)
                {
                    // камень: трипланар слоистости + крапинка, ЕДВА заметные
                    // слои поверх (старый sin на ячейке 2 м читался червями)
                    col *= triplanar(w3, uvxz, uvxy, uvzy, _RockTex, sampler_RockTex);
                    float st = sin(IN.positionWS.y * 0.9 + vnoise(w * 0.2) * 3.0);
                    col *= 0.94 + 0.06 * st;
                }
                else if (cls > 0.5 && cls < 1.5 && n.y > 0.65)
                {
                    // рябь дюн: ветровая волна, только по плоскому песку — на
                    // вертикальных уступах синус по w.xz рисовал кордурою
                    // (береговые обрывы озера, скриншот 108)
                    col *= triplanar(w3, uvxz, uvxy, uvzy, _SandTex, sampler_SandTex);
                    float rp = sin(w.x * 0.55 + w.y * 0.23 + vnoise(w * 0.06) * 4.0);
                    col *= 0.90 + 0.12 * rp;
                }
                else if (cls > 3.5 && cls < 4.5)
                {
                    // грунт трассы: трипланар комьев; колеи уже в вершинном
                    // цвете (BuildGround), текстурная колея дублировала бы их
                    col *= triplanar(w3, uvxz, uvxy, uvzy, _DirtTex, sampler_DirtTex);
                }
                else if (cls > -0.5 && cls < 0.5)
                {
                    // трава: пятна и щетина
                    col *= triplanar(w3, uvxz, uvxy, uvzy, _GrassTex, sampler_GrassTex);
                }
                else if (cls > 4.5 && cls < 5.5)
                {
                    // вода на террейне: рябь движется во времени, блик солнца
                    // (Blinn) — плоская шайба уходила в пластик
                    float wp = vnoise(w * 0.5 + 13.7 + float2(_Time.y * 0.30, _Time.y * 0.21)) * 6.0
                             + vnoise(w * 2.3 + float2(-_Time.y * 0.44, _Time.y * 0.17)) * 2.0;
                    col *= 0.92 + 0.10 * sin(wp);
                    float3 vw = normalize(_WorldSpaceCameraPos - IN.positionWS);
                    float3 hv = normalize(vw + L.direction);
                    spec = pow(max(0, dot(n, hv)), 120) * 0.9;
                }
                else if (cls > 5.5 && cls < 6.5)
                {
                    // снег: зерно и искры, холодный подтон шапок. Граница
                    // cls<6.5: у пропсов и воды alpha=255 → cls 7, им не нужно
                    col *= triplanar(w3, uvxz, uvxy, uvzy, _SnowTex, sampler_SnowTex);
                    float sp = vnoise(w * 9.0);
                    col += step(0.82, sp) * 0.22;
                    col = lerp(col, float3(0.85, 0.90, 1.0), 0.10);
                }
                // бленд классов по склону: пологие откосы получают ЕДВА
                // заметную каменную подложку поверх класса вершины. Первая
                // версия (порог 0.72, сила 0.7) закрашивала травяные склоны
                // в серую плесень (скриншот 140-а) — сила 0.35 и порог 0.62,
                // камень проступает только на крутых улонах
                if (cls < 4.5 && n.y < 0.62)
                {
                    float rk = 1.0 - saturate((n.y - 0.30) / 0.32);
                    col = lerp(col,
                               col * triplanar(w3, uvxz, uvxy, uvzy, _RockTex, sampler_RockTex) * 1.02,
                               rk * 0.35);
                }
                // бамп: градиент верхней проекции класс-текстуры пертурирует
                // нормаль — скаты и бермы перестают выглядеть отлитыми
                float e = 1.5 / 512.0;
                float t0 = SAMPLE_TEXTURE2D(_DirtTex, sampler_DirtTex, uvxz).r;
                if (cls > 1.5 && cls < 2.5) t0 = SAMPLE_TEXTURE2D(_RockTex, sampler_RockTex, uvxz).r;
                else if (cls > 0.5 && cls < 1.5) t0 = SAMPLE_TEXTURE2D(_SandTex, sampler_SandTex, uvxz).r;
                else if (cls > -0.5 && cls < 0.5) t0 = SAMPLE_TEXTURE2D(_GrassTex, sampler_GrassTex, uvxz).r;
                else if (cls > 5.5 && cls < 6.5) t0 = SAMPLE_TEXTURE2D(_SnowTex, sampler_SnowTex, uvxz).r;
                float tx = SAMPLE_TEXTURE2D(_DirtTex, sampler_DirtTex, uvxz + float2(e, 0)).r;
                if (cls > 1.5 && cls < 2.5) tx = SAMPLE_TEXTURE2D(_RockTex, sampler_RockTex, uvxz + float2(e, 0)).r;
                else if (cls > 0.5 && cls < 1.5) tx = SAMPLE_TEXTURE2D(_SandTex, sampler_SandTex, uvxz + float2(e, 0)).r;
                else if (cls > -0.5 && cls < 0.5) tx = SAMPLE_TEXTURE2D(_GrassTex, sampler_GrassTex, uvxz + float2(e, 0)).r;
                else if (cls > 5.5 && cls < 6.5) tx = SAMPLE_TEXTURE2D(_SnowTex, sampler_SnowTex, uvxz + float2(e, 0)).r;
                float tz = SAMPLE_TEXTURE2D(_DirtTex, sampler_DirtTex, uvxz + float2(0, e)).r;
                if (cls > 1.5 && cls < 2.5) tz = SAMPLE_TEXTURE2D(_RockTex, sampler_RockTex, uvxz + float2(0, e)).r;
                else if (cls > 0.5 && cls < 1.5) tz = SAMPLE_TEXTURE2D(_SandTex, sampler_SandTex, uvxz + float2(0, e)).r;
                else if (cls > -0.5 && cls < 0.5) tz = SAMPLE_TEXTURE2D(_GrassTex, sampler_GrassTex, uvxz + float2(0, e)).r;
                else if (cls > 5.5 && cls < 6.5) tz = SAMPLE_TEXTURE2D(_SnowTex, sampler_SnowTex, uvxz + float2(0, e)).r;
                if (cls < 4.5 || cls > 5.5)
                    n = normalize(n - float3(tx - t0, 0, tz - t0) * 2.2);
            #if defined(VmxDetailBump)
                // detail-bump (десктоп): высокочастотная крапинка нормали —
                // конечная разность value-noise на масштабе ~0.35 м, без
                // новых ассетов. Те же классы, что и у основного бампа
                if (cls < 4.5 || cls > 5.5)
                {
                    float e2 = 0.02;
                    float d0 = vnoise(w * 2.8) + 0.5 * vnoise(w * 7.0);
                    float dx = vnoise((w + float2(e2, 0)) * 2.8) + 0.5 * vnoise((w + float2(e2, 0)) * 7.0);
                    float dz = vnoise((w + float2(0, e2)) * 2.8) + 0.5 * vnoise((w + float2(0, e2)) * 7.0);
                    n = normalize(n - float3(dx - d0, 0, dz - d0) * 0.9);
                }
            #endif
                // свет после бампа: нормаль с пертурбацией от градиента
                // текстуры должна менять и прямой, и hemi-член
                float nl = max(0, dot(n, L.direction)) * sh;
                // hemi-ambient как в JS, но ниже: референс — залитые солнцем
                // склоны и читаемые тени, старая Hemisphere плескал склоны
                float3 hemi = lerp(float3(0.267, 0.333, 0.20), float3(0.812, 0.894, 1.0),
                                   n.y * 0.5 + 0.5) * 0.82 * (0.45 + 0.55 * sh);
                float3 lit = col * _BaseColor.rgb * detail * (hemi + nl * L.color.rgb);
                lit += spec * L.color.rgb * sh;
                lit = vmxGrade(lit);
                half3 fogged = MixFog(lit, IN.fogFactor);
                return half4(fogged, IN.color.a);
            }
            ENDHLSL
        }
    }
    Fallback "Universal Render Pipeline/Lit"
}