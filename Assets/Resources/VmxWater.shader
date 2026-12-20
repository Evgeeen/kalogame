// Вода для «реалистичнее»-прохода (план Dirt Town): прозрачный шейдер с
// френелем (цвет воды ↔ небо), анимированной рябью и бликом солнца, плюс
// береговая пена по depth-текстуре камеры (кирпич VmxWaterFoam — включается
// из C# только когда VmxQuality.DepthTex, на lite-пресете воды без пены).
// Лежит в Resources (не Assets/Shaders): материал создаётся в рантайме через
// Shader.Find, а в билд без ссылки гарантированно попадают только шейдеры
// из Resources и ресурсов ссылок — VmxSky там же по той же причине.
Shader "Vmx/Water"
{
    Properties
    {
        _WaterColor ("Water", Color) = (0.10, 0.27, 0.40, 1)
        _SkyColor ("Sky horizon", Color) = (0.605, 0.675, 0.762, 1)
        _SunColor ("Sun", Color) = (1, 0.9, 0.78, 1)
        _FoamColor ("Foam", Color) = (0.92, 0.94, 0.95, 1)
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" }
        Pass
        {
            Name "VmxWater"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            // сетка воды Б3 генерируется в коде; развёртка трис не верифици-
            // ровалась визуально — Cull Off страхует от перевёрнутого лица
            Cull Off
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            // planar reflection (десктопный пресет): RT зеркальной камеры
            // (VmxGame.BuildReflectionCam). Без keyword вода — только тело
            // цвета по глубине (lite-пресет)
            #pragma multi_compile _ VmxRefl
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _WaterColor;
                half4 _SkyColor;
                half4 _SunColor;
                half4 _FoamColor;
            CBUFFER_END

            // карта высот террейна (World.HG → RFloat, строится в
            // VmxMesh.BuildWater): глубина до дна = SEA - h. В 140/141 пена
            // бралась из _CameraDepthTexture и покрывала всю гладь кляксами —
            // сэмпл depth на прозрачном проходе давал мусор; heightmap
            // детерминирован и не зависит от конвенции Z
            TEXTURE2D(_WaterHeight); SAMPLER(sampler_WaterHeight);
            // RT зеркальной камеры: сэмплится по экранным координатам с
            // distortией рябью (keyword VmxRefl)
            TEXTURE2D(_ReflTex); SAMPLER(sampler_ReflTex);

            struct Attributes
            {
                float4 positionOS : POSITION;
            };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float fogFactor : TEXCOORD1;
            };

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

            // тот же мягкий грейд, что в Vmx/VertexLit: вода не должна
            // выглядеть холоднее остального мира
            float3 vmxGradeWater(float3 c)
            {
                c = max(c, 0.0);
                c = c / (1.0 + c * 0.15);
                float lum = dot(c, float3(0.299, 0.587, 0.114));
                c = c * 1.12 - lum * float3(0.12, 0.12, 0.12);
                c *= float3(1.02, 1.0, 0.985);
                return c;
            }

            // Б3: две синусоиды зыби. Считаются НА ПИКСЕЛЬ (фрагментный шейдер):
            // вершины сетки стоят через 13.5 м, а длины волн 7.0 и 4.5 м —
            // смещение вершин и «дыхание» пены из вершинной выборки давали
            // каждой вершине случайную фазу: вода распадалась на плоские
            // треугольники 13.5 м с разной высотой и пеной (кадры wview,
            // прямые стыки у нижней кромки). Наклон волн для нормали —
            // аналитической производной ниже, геометрия не гнётся
            float waveSum(float2 w, float t)
            {
                float2 d1 = float2(0.8, 0.6), d2 = float2(-0.5, 0.87);
                return sin(dot(w, d1) * 0.9 + t * 1.1) * 0.55
                     + sin(dot(w, d2) * 1.4 - t * 0.8) * 0.35;
            }

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionWS = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.positionCS = TransformWorldToHClip(OUT.positionWS);
                OUT.fogFactor = ComputeFogFactorZ0ToFar(OUT.positionCS.z);
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                float2 w = IN.positionWS.xz;
                // рябь: две медленные волновые системы + мягкий шум. Нормаль
                // намеренно слабая (наклон ~5-8°): первая версия с градиентом
                // ×1.6 давала по спекуляру «телевизионный шум» по всей глади
                // (скриншот 140-б)
                float t1 = _Time.y * 0.45, t2 = _Time.y * 0.30;
                float2 d1 = float2(0.8, 0.6), d2 = float2(-0.5, 0.87);
                float n1 = vnoise(w * 0.7 + d1 * t1 * 0.5);
                float n2 = vnoise(w * 1.3 - d2 * t2 * 0.6);
                // шумовые составляющие убавлены вдвое: пятнистая крапинка на
                // глади (и в distortии отражения) читалась как мармелад
                float2 grad = d1 * (cos(dot(w, d1) * 0.42 + t1) * 0.05
                                 + (n1 - 0.5) * 0.12)
                            + d2 * (cos(dot(w, d2) * 0.71 - t2) * 0.04
                                 + (n2 - 0.5) * 0.09);
                // критика 19.12: дальняя рябь муарила в сетку — затухание
                // после 60 м, к 220 м нормаль полностью плоская
                float dist = length(_WorldSpaceCameraPos - IN.positionWS);
                grad *= 1.0 - saturate((dist - 60.0) / 160.0);
                float3 n = normalize(float3(-grad.x, 1.0, -grad.y));

                // глубина до дна (карта высот террейна) — до цвета тела:
                // мелководье бирюзовое, глубина тёмно-зелёная; пена — кромка
                float2 hUV = (w + 1025.0) / 2050.0;   // world→пиксельный центр
                float bed = SAMPLE_TEXTURE2D(_WaterHeight, sampler_WaterHeight, hUV).r;
                float depth = 0.35 - bed;             // SEA до дна
                // Б3: производная волн аналитически — нормаль идёт за зыбью,
                // а не только за мелкой рябью
                float damp = saturate(depth / 0.6);
                float2 wg = (cos(dot(w, d1) * 0.9 + _Time.y * 1.1) * 0.495 * d1
                           + cos(dot(w, d2) * 1.4 - _Time.y * 0.8) * 0.49 * d2)
                          * 0.12 * damp;
                n = normalize(n + float3(-wg.x, 0, -wg.y));
                float shallowFade = 1.0 - saturate(max(depth, 0.0) / 1.6);
                // Т3-референс: мелководье бирюзовое, глубина — стеклянчатый
                // зелёно-коричневый ~(0.12,0.14,0.09), не синий пластик.
                // _WaterColor оставлен рычагом оттенка глубины: сдвиг к
                // зелёно-коричневому зашит множителем
                // критика 19.12: старая глубина (0.145,0.147,0.072) читалась
                // мутным серо-коричневым; стекло-тилль с бирюзовым мелководьем
                float3 deepCol = float3(0.045, 0.135, 0.145);
                float3 body = lerp(deepCol, float3(0.20, 0.40, 0.38),
                                   shallowFade * 0.7);

                float3 v = normalize(_WorldSpaceCameraPos - IN.positionWS);
                // френель: прямо над водой видно тело, на скользящем угле —
                // отражение (небо/остров из RT зеркальной камеры)
                float fres = pow(1.0 - saturate(dot(n, v)), 5.0);
                float3 col = body;
            #if defined(VmxRefl)
                float2 ruv = GetNormalizedScreenSpaceUV(IN.positionCS);
                // зеркальная камера — с «перевёрнутым» верхом (Euler(−x, y, −z):
                // up смотрит вниз, как у настоящего отражения), её кадр
                // относительно экрана перевёрнут по вертикали: без сдвига
                // вода показывала отражённое низом вверх (ревью 20.12)
                ruv.y = 1.0 - ruv.y;
                ruv += n.xz * 0.02;                   // distortия рябью
                ruv = ruv * 0.98 + 0.01;              // без вылезания за край RT
                float3 refl = SAMPLE_TEXTURE2D(_ReflTex, sampler_ReflTex, ruv).rgb;
                // Т3: смешивание с отражением снижено 0.85 → 0.5 — на
                // скользящем угле френель больше не вымывает тело воды
                // в бледно-голубой пластик.
                // критика 19.12 (кадры wview/cap2): тёмные угловатые пятна
                // на глади — отражение тёмных склонов в RT; подмешиваем цвет
                // горизонта, отражение перестаёт проседать в чёрное
                refl = lerp(refl, _SkyColor.rgb, 0.4);
                col = lerp(col, refl, saturate(fres) * 0.4);
            #else
                col = lerp(col, _SkyColor.rgb, fres * 0.8);
            #endif

                // блик солнца (Т3): pow 600 → 100 — блеск шире и теплее
                // (тёплый множитель), широкое сияние мягче: степень 60 → 40,
                // коэффициент 0.06 → 0.035. Тени вода не читает — на плоскости
                // Y карта теней вырождается
                float3 hv = normalize(v + GetMainLight().direction);
                float ndh = max(0.0, dot(n, hv));
                float spec = pow(ndh, 100.0) * 1.0 + pow(ndh, 40.0) * 0.035;
                col += _SunColor.rgb * GetMainLight().color.rgb * spec
                       * float3(1.0, 0.92, 0.80);

                // Т3: альфа по глубине — на depth 0 мелководье прозрачное
                // (0.35, видно дно), к 1.2 м и глубже плотное (0.9); плавно
                // через smoothstep. Константа 0.88 ушла
                // критика 19.12 (P1.4): через мелководье просвечивали крупные
                // полигональные плиты террейна — альфа мелководья выше, тело
                // теплее, фасетки перестают читаться плитами
                float alpha = lerp(0.5, 0.9,
                                   smoothstep(0.0, 1.2, max(depth, 0.0)));
                // критика 19.12: зубчатая сине-зелёная кромка — тонкие слипы
                // воды поверх песка на склоне; альфа гаснет к нулю у уреза,
                // берег остаётся за мокрый песок террейна
                alpha *= smoothstep(0.0, 0.25, max(depth, 0.0));
                // пена: полоса ~0.9 м у уреза (расширена 0.5 → 0.9 — на
                // кадре wview кромка без пены не читалась) с дыханием кромки
                // по времени — накат/откат
                // критика 19.12 (кадры wview/cap0): пена читалась бледной
                // лентой по всей кромке и «белыми зубами» на дальнем берегу —
                // полоса 0.9→0.5 м, маска шумов жёстче, цвет теплее (мокрый
                // песок + белёсое), альфа пены ниже воды-стекла не уходит
                float shallow = 1.0 - saturate(depth / 0.5);
                // накат/откат — та же зыбь, на пиксель; у берега (damp → 0)
                // кромка замирает
                float breath = 0.55 + 0.45 * saturate(waveSum(w, _Time.y) * damp * 1.6 + 0.5);
                float fn = vnoise(w * 1.1 + float2(t1, t2) * 0.5);
                float foam = shallow * breath
                             * (0.35 + 0.65 * smoothstep(0.55, 0.85, fn))
                             * smoothstep(0.0, 0.10, depth);
                float3 foamCol = lerp(_FoamColor.rgb, float3(0.55, 0.42, 0.28), 0.45);
                col = lerp(col, foamCol, foam * 0.6);
                // пена плотнее воды: там, где она есть, альфа к 0.95
                alpha = max(alpha, foam * 0.6);

                // критика 19.12: горизонт воды не сливался с туманом —
                // дальняя гладь подтягивается к цвету горизонта неба
                col = lerp(col, _SkyColor.rgb,
                           saturate((dist - 250.0) / 500.0) * 0.6);
                // vmxGradeWater снят: tone-operator — ACES в пост-волume
                half3 fogged = MixFog(col, IN.fogFactor);
                return half4(fogged, alpha);
            }
            ENDHLSL
        }
    }
    Fallback "Universal Render Pipeline/Lit"
}