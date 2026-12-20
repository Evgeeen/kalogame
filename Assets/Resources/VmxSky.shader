// Градиентное небо: горизонт → зенит, тёплая полоса у горизонта. Без тумана —
// туман Vmx/VertexLit покрасил бы купол в fogColor на радиусе 1200 м и снова
// сплющил градиент в плоскость. Шейдер в Resources: в билд попадает всегда
// (Shader.Find в рантайме его находит), как FaceUnlit.
// Референс-апгрейд: кучевые облака (fbm по направлению, маска над горизонтом)
// и солнце-глоу вокруг _SunDir. Цвета _Horizon/_Zenith задаются в C# уже
// проградированными (грейд Vmx/VertexLit), иначе горизонт не совпадёт с
// затуманенными дальними склонами.
// Силуэт «дальнего снежного хребта» (ridged-шум по азимуту у горизонта) снят:
// он рисовался в шейдере неба — плавная серая полоса с волнистым верхом,
// 42% разбавленная в цвет горизонта, и лежала ровно там, где стоят настоящие
// горы. Туман её не трогал (небо — Background-проход), поэтому сдвиг тумана
// 180/430 → 600/1600 картинку не менял, а «резкость пропала»: настоящие
// хребты build 117+ (пики 300/250/160) видны без подделки.
Shader "Vmx/Sky"
{
    Properties
    {
        _Horizon ("Horizon", Color) = (0.66, 0.75, 0.86, 1)
        _Zenith ("Zenith", Color) = (0.22, 0.42, 0.72, 1)
        _SunDir ("Sun Dir", Vector) = (0.45, 0.75, 0.30, 0)
    }
    SubShader
    {
        Tags { "Queue" = "Background" "RenderType" = "Background" }
        Pass
        {
            ZWrite Off
            Cull Off
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Horizon;
                half4 _Zenith;
                float4 _SunDir;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; };
            struct Varyings { float4 positionCS : SV_POSITION; float3 dir : TEXCOORD0; };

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
            float fbm(float2 p)
            {
                float a = 0.5, s = 0;
                for (int i = 0; i < 4; i++) { s += a * vnoise(p); p *= 2.03; a *= 0.5; }
                return s;
            }

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.dir = IN.positionOS.xyz;
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                float3 d = normalize(IN.dir);
                float t = saturate(d.y * 0.5 + 0.5);
                float3 c = lerp(_Horizon.rgb, _Zenith.rgb, pow(t, 0.55));
                // тёплая полоса у горизонта — небо не выглядит плоской пастой
                float hz = 1.0 - saturate(abs(d.y) * 6.0);
                c = lerp(c, float3(0.87, 0.86, 0.80), hz * 0.35);
                // солнце-глоу: тёплое пятно вокруг направления солнца
                float sd = max(0, dot(d, _SunDir.xyz));
                c += float3(1.0, 0.93, 0.82) * (pow(sd, 6) * 0.10 + pow(sd, 64) * 0.35);
                // кучевые облака: fbm по проекции направления на плоскость
                // облаков, маска над горизонтом; тень облаков холоднее
                if (d.y > 0.04)
                {
                    // облака плывут: сдвиг UV по времени (иначе небо живёт
                    // только рябью воды)
                    float2 cu = d.xz / max(d.y, 0.10) * 0.35 + float2(3.1, 7.7)
                                + _Time.y * float2(0.008, 0.004);
                    float cl = fbm(cu);
                    float cm = smoothstep(0.52, 0.72, cl) * smoothstep(0.04, 0.22, d.y);
                    float sh = smoothstep(0.60, 0.78, cl);
                    c = lerp(c, lerp(float3(0.98, 0.98, 0.99), float3(0.72, 0.76, 0.82), sh * 0.5), cm * 0.9);
                }
                return half4(c, 1);
            }
            ENDHLSL
        }
    }
}