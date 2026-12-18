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
            Cull Back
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
                float2 grad = d1 * (cos(dot(w, d1) * 0.42 + t1) * 0.05
                                 + (n1 - 0.5) * 0.22)
                            + d2 * (cos(dot(w, d2) * 0.71 - t2) * 0.04
                                 + (n2 - 0.5) * 0.16);
                float3 n = normalize(float3(-grad.x, 1.0, -grad.y));

                // глубина до дна (карта высот террейна) — до цвета тела:
                // мелководье бирюзовое, глубина тёмно-синяя; пена — кромка
                float2 hUV = (w + 1025.0) / 2050.0;   // world→пиксельный центр
                float bed = SAMPLE_TEXTURE2D(_WaterHeight, sampler_WaterHeight, hUV).r;
                float depth = 0.35 - bed;             // SEA до дна
                float shallowFade = 1.0 - saturate(max(depth, 0.0) / 1.6);
                float3 body = lerp(_WaterColor.rgb * 0.45,
                                   float3(0.16, 0.46, 0.48),
                                   shallowFade * 0.85);

                float3 v = normalize(_WorldSpaceCameraPos - IN.positionWS);
                // френель: прямо над водой видно тело, на скользящем угле —
                // отражение (небо/остров из RT зеркальной камеры)
                float fres = pow(1.0 - saturate(dot(n, v)), 5.0);
                float3 col = body;
            #if defined(VmxRefl)
                float2 ruv = GetNormalizedScreenSpaceUV(IN.positionCS);
                ruv += n.xz * 0.035;                  // distortия рябью
                ruv = ruv * 0.98 + 0.01;              // без вылезания за край RT
                float3 refl = SAMPLE_TEXTURE2D(_ReflTex, sampler_ReflTex, ruv).rgb;
                col = lerp(col, refl, saturate(fres) * 0.85);
            #else
                col = lerp(col, _SkyColor.rgb, fres * 0.8);
            #endif

                // блик солнца: узкий блеск по гребням + широкое мягкое сияние.
                // Тени вода не читает — на плоскости Y карта теней вырождается
                float3 hv = normalize(v + GetMainLight().direction);
                float spec = pow(max(0.0, dot(n, hv)), 600.0) * 1.5
                           + pow(max(0.0, dot(n, hv)), 60.0) * 0.06;
                col += _SunColor.rgb * GetMainLight().color.rgb * spec;

                float alpha = 0.88;
                float shallow = 1.0 - saturate(depth / 0.45);
                float fn = vnoise(w * 1.1 + float2(t1, t2) * 0.5);
                float foam = shallow * smoothstep(0.40, 0.70, fn) * step(0.0, depth);
                col = lerp(col, _FoamColor.rgb, foam * 0.65);
                alpha = max(alpha, 0.88 + foam * 0.1);

                col = vmxGradeWater(col);
                half3 fogged = MixFog(col, IN.fogFactor);
                return half4(fogged, alpha);
            }
            ENDHLSL
        }
    }
    Fallback "Universal Render Pipeline/Lit"
}