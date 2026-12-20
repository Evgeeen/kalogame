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
        // этап 5: нормал-мапы тех же текстур (tools/gen_tex.py)
        _DirtN ("Dirt N", 2D) = "bumpy" {}
        _GrassN ("Grass N", 2D) = "bumpy" {}
        _RockN ("Rock N", 2D) = "bumpy" {}
        _SandN ("Sand N", 2D) = "bumpy" {}
        _SnowN ("Snow N", 2D) = "bumpy" {}
        // П0-1: сплэт-маска классов по мировым XZ (R=cls0, G=вес cls0,
        // B=cls1) и альбедо классов 8×1; запекание — VmxTerrain.BakeMasks
        _SplatTex ("Splat", 2D) = "white" {}
        _ClsTex ("Class albedo", 2D) = "white" {}
        _DbgMode ("Debug view", Float) = 0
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
            // реальные тени: без этих keyword URP-карта теней не компилируется
            // и MainLightRealtimeShadow всегда возвращает 1 — мир выходил без
            // теней при включённой карте (скрины ревью). Каскады/дистанция/
            // soft — VmxGame.BootWorld
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile _ _SHADOWS_SOFT
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ShaderVariablesFunctions.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            // цвет материала: у чанков белый (цвет приходит вершинами),
            // у воды — синий: примитив Plane не имеет vertex colors
            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                float _WindAmp;
                float _DbgMode;
            CBUFFER_END
            TEXTURE2D(_SplatTex); SAMPLER(sampler_SplatTex);
            TEXTURE2D(_ClsTex); SAMPLER(sampler_ClsTex);

            TEXTURE2D(_DirtTex); SAMPLER(sampler_DirtTex);
            TEXTURE2D(_GrassTex); SAMPLER(sampler_GrassTex);
            TEXTURE2D(_RockTex); SAMPLER(sampler_RockTex);
            TEXTURE2D(_SandTex); SAMPLER(sampler_SandTex);
            TEXTURE2D(_SnowTex); SAMPLER(sampler_SnowTex);
            TEXTURE2D(_DirtN); SAMPLER(sampler_DirtN);
            TEXTURE2D(_GrassN); SAMPLER(sampler_GrassN);
            TEXTURE2D(_RockN); SAMPLER(sampler_RockN);
            TEXTURE2D(_SandN); SAMPLER(sampler_SandN);
            TEXTURE2D(_SnowN); SAMPLER(sampler_SnowN);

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
            // float-хэш без потери точности вдали от нуля (ревью 20.12):
            // прежний frac(p·345.45) при |p|~2000 (полкарты) работает с ulp
            // 0.03–0.06 — 16–32 градации значения на узел решётки, зерно
            // распадается в повторы и полосы
            float hash21(float2 p)
            {
                float3 p3 = frac(float3(p.xyx) * 0.1031);
                p3 += dot(p3, p3.yzx + 33.33);
                return frac((p3.x + p3.y) * p3.z);
            }
            float vnoise(float2 p)
            {
                float2 i = floor(p), f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(hash21(i), hash21(i + float2(1, 0)), f.x),
                            lerp(hash21(i + float2(0, 1)), hash21(i + float2(1, 1)), f.x), f.y);
            }

            // Вес октавы шума с периодом period м при пикселе fp м (площадь
            // поверхности, покрываемая одним пикселем): 1, пока период >= 8 px,
            // 0 при <= 3 px. Процедурный шум не минифицируется mip'ами: октава
            // тоньше пикселя — чистый алиасинг, ползущий при движении камеры
            // («шейдеры гор дергаются»)
            float octFade(float period, float fp)
            {
                return 1.0 - saturate((fp * 8.0 - period) / (fp * 5.0));
            }

            // трипланар-сэмпл класс-текстуры: верх (XZ) для плоских участков,
            // боковые проекции для стен уступов — на вертикалях текстура не
            // растягивается в полосу.
            // Оптимизация 1440p: веса — pow(abs(n),6), на плоской земле
            // w3.y≈1 и вклад боковых проекций <1% — трогать их незачем.
            // Одна ветка «плоско» (большинство пикселей) даёт 1 тап вместо
            // 3; на склонах путь прежний (3 тапа, точность сохранена)
            float3 triplanar(float3 w3, float2 uvxz, float2 uvxy, float2 uvzy, TEXTURE2D_PARAM(tex, samp))
            {
                if (w3.y > 0.9)
                    return SAMPLE_TEXTURE2D(tex, samp, uvxz).rgb;
                float3 a = SAMPLE_TEXTURE2D(tex, samp, uvxy).rgb;
                float3 b = SAMPLE_TEXTURE2D(tex, samp, uvzy).rgb;
                float3 c = SAMPLE_TEXTURE2D(tex, samp, uvxz).rgb;
                return w3.y * c + w3.z * a + w3.x * b;
            }

            // vmtex2 (Poly Haven) — готовые альбедо со средней яркостью
            // 0.35-0.72, а не множители вокруг 1.0, как gen_tex. Шейдер
            // умножает их на цвет класса второй раз → мир в 3-4 раза темнее
            // палитры (почти чёрные горы, болотная трава, скрин 19.12 13:10).
            // Делим выборку на измеренное среднее канала: множитель снова
            // «вокруг 1.0», палитра классов возвращается, деталь фото остаётся.
            // Средние сняты с файлов (PIL, полный кадр):
            //   dirt (0.452,0.356,0.242) grass (0.431,0.378,0.243)
            //   rock (0.495,0.468,0.352) sand  (0.568,0.524,0.480)
            //   snow (0.725,0.715,0.710)
            // Клэмп 0.6..1.5: спекуляры фото (>2 после деления) не дают
            // пятен-прожекторов
            float3 texMul(float3 t, float3 mean)
            {
                return clamp(t / mean, 0.6, 1.5);
            }

            // Класс-текстура в ДВУХ фиксированных масштабах (0.13 и 0.03 тайла
            // на метр) с кросс-фейдом результата по дистанции. Прежний lerp
            // масштаба по дистанции камеры умножал МИРОВЫЕ UV на меняющийся
            // коэффициент: при езде вся текстура скользила по склону на метры
            // (w до сотен м × Δts ~13%/с) — «шейдеры гор дергаются». Теперь
            // узор стоит в мире; с дистанцией ближняя деталь гаснет, дальняя
            // включается. Ветки когерентны по экрану: ближе 25 м и дальше
            // 100 м — один масштаб, оба — только в полосе между
            float3 twoScale(float3 w3, float3 p, float fN, float fF, float3 mean,
                            TEXTURE2D_PARAM(tex, samp))
            {
                float3 one = float3(1.0, 1.0, 1.0);
                float3 r = one;
                if (fN > 0.002)
                    r *= lerp(one, texMul(triplanar(w3, p.xz * 0.13, float2(p.x, p.y) * 0.13,
                                                     float2(p.z, p.y) * 0.13, tex, samp), mean), fN);
                if (fF > 0.002)
                    r *= lerp(one, texMul(triplanar(w3, p.xz * 0.03, float2(p.x, p.y) * 0.03,
                                                     float2(p.z, p.y) * 0.03, tex, samp), mean), fF);
                return r;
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
                // муар вдали: процедурный шум не минифицируется mip'ами —
                // каждый пиксель выбирает случайную ячейку решётки. Гасим
                // амплитуду с дистанцией (к 70 м шум ещё виден, к 180 м — нет)
                float distCam = distance(_WorldSpaceCameraPos, IN.positionWS);
                float dfar = 1.0 - saturate((distCam - 70.0) / 110.0);
                // размер пикселя в метрах на этой поверхности (производные
                // мировой позиции): по нему гасится каждая октава шума (octFade).
                // Прежде гасили только дистанцией 70–180 м, а «искры» снега
                // (9 цикл/м) алиасили уже с ~25 м, кромка трава/камень (1.3
                // цикл/м) — со ~100 м
                float fp = max(length(ddx(IN.positionWS)), length(ddy(IN.positionWS)));
                // три октавы → две: частота 6.0 на 1-м пикселе ~1.5 м ячеек
                // алиасила уже с 20 м (dfar гасит лишь с 70), а стоила
                // треть vnoise-хэшей на каждый пиксель 1440p
                float oA = octFade(1.0 / 0.35, fp), oB = octFade(1.0 / 1.7, fp);
                float nz = (vnoise(w * 0.35) * 0.5 * oA + vnoise(w * 1.7) * 0.3 * oB) / max(0.001, 0.5 * oA + 0.3 * oB);
                float detail = lerp(1.0, 0.78 + 0.44 * nz, dfar);
                // Детайл по классу: класс берётся из сплэт-маски по мировым
                // XZ (VmxTerrain.BakeMasks), а не из альфы вершинного цвета —
                // альфа границ интерполировалась по треугольникам и floor()
                // квантовал её в полосы промежуточных классов (лесенка +
                // кремовая обводка, критика 19.12). a>=250 — пропсы/вода:
                // класс 7, вершинный rgb идёт как есть
                float clsV = floor((IN.color.a * 255.0 - 18.0) / 36.0 + 0.5);
                bool isProp = IN.color.a * 255.0 >= 250.0;
                float4 sp = SAMPLE_TEXTURE2D(_SplatTex, sampler_SplatTex,
                                             IN.positionWS.xz / 2048.0 + 0.5 + 0.0004882812);
                float cls0 = floor(sp.r * 255.0 + 0.5);
                // альбедо классов нужно только debug-виду (mview=1): прежде две
                // выборки _ClsTex считались на каждом пикселе террейна впустую
                // (террейн — большая часть экрана)
                // debug-вью маски ДО фикса: квант вершинного cls и старая
                // кремовая полоса (hash mview=5)
                if (_DbgMode > 4.5)
                {
                    float ccB = (IN.color.a * 255.0 - 18.0) / 36.0;
                    float stB = 1.0 - abs(frac(ccB) * 2.0 - 1.0);
                    float3 cvB = SAMPLE_TEXTURE2D(_ClsTex, sampler_ClsTex, float2((clsV + 0.5) / 8.0, 0.5)).rgb;
                    // явный вектор: одноаргументный float3(lum) роняет GLSL-
                    // трансляцию (та же беда была со stripe-полосой, билд ph7)
                    float lumB = dot(cvB, float3(0.299, 0.587, 0.114));
                    float3 colB = lerp(cvB, float3(lumB, lumB, lumB), stB * 0.65);
                    return half4(MixFog(colB, IN.fogFactor), 1);
                }
                if (_DbgMode > 0.5 && _DbgMode < 1.5)
                {
                    float3 cA = SAMPLE_TEXTURE2D(_ClsTex, sampler_ClsTex, float2((floor(sp.b * 255.0 + 0.5) + 0.5) / 8.0, 0.5)).rgb;
                    float3 cB = SAMPLE_TEXTURE2D(_ClsTex, sampler_ClsTex, float2((cls0 + 0.5) / 8.0, 0.5)).rgb;
                    return half4(MixFog(lerp(cA, cB, sp.g), IN.fogFactor), 1);
                }
                float3 col;
                if (isProp) col = IN.color.rgb;
                else
                {
                    // Канон: вершинный rgb — готовый цвет (альбедо класса ×
                    // AO/колеи, BuildGround), интерполяция по треугольникам
                    // даёт плавные границы. Сплэт-маска больше НЕ красит —
                    // только cls0 ниже выбирает фото-текстуру детали
                    col = IN.color.rgb;
                }
                float cls = isProp ? 7.0 : cls0;
                // макро-пятна на земле: крупный шум (~90 м) разбивает ровные
                // склоны («фольга»), тёплый/холодный сдвиг в противофазе
                if (cls < 6.5)
                {
                    float mv = vnoise(w * 0.011) - 0.5;
                    col *= 0.92 + 0.16 * (mv + 0.5);
                    col.r *= 1.0 + mv * 0.10;
                    col.b *= 1.0 - mv * 0.10;
                }
                // half-view для пер-классового спекуляра (ветка воды ниже
                // переиспользует); считаем один раз на пиксель
                float3 vw = normalize(_WorldSpaceCameraPos - IN.positionWS);
                float3 hv = normalize(vw + L.direction);
                float3 w3 = abs(n);
                // критика 19.12 («простыня» на верхней стене): линейный микс
                // проекций растягивал текстуру на склонатых и вертикалях —
                // pow сужает вклад всех проекций кроме доминирующей
                w3 = pow(w3, 6.0);
                w3 /= w3.x + w3.y + w3.z + 1e-4;
                // двухмасштабный тайлинг: вблизи 0.13, вдали 0.03 (дальние
                // склоны не муарят минификацией класс-текстур) — масштабы
                // ФИКСИРОВАННЫЕ, смешивается результат (twoScale), а не UV
                float fNear = 1.0 - saturate((distCam - 25.0) / 45.0);
                float fFar = saturate((distCam - 40.0) / 60.0);
                float3 pw = IN.positionWS;
                float spec = 0;
                if (cls > 1.5 && cls < 2.5)
                {
                    // камень: трипланар слоистости + крапинка, ЕДВА заметные
                    // слои поверх (старый sin на ячейке 2 м читался червями)
                    col *= twoScale(w3, pw, fNear, fFar, float3(0.495, 0.468, 0.352), _RockTex, sampler_RockTex);
                    // P0-3: слои 0.9 рад/м с амплитудой 0.06 читались
                    // горизонтальным banding'ом на скалах — чаще по y, тише
                    float st = sin(IN.positionWS.y * 0.35 + vnoise(w * 0.2) * 6.0);
                    col *= 0.975 + 0.025 * st;
                }
                else if (cls > 0.5 && cls < 1.5 && n.y > 0.65)
                {
                    // рябь дюн: ветровая волна, только по плоскому песку — на
                    // вертикальных уступах синус по w.xz рисовал кордурою
                    // (береговые обрывы озера, скриншот 108)
                    col *= twoScale(w3, pw, fNear, fFar, float3(0.568, 0.524, 0.480), _SandTex, sampler_SandTex);
                    float rp = sin(w.x * 0.55 + w.y * 0.23 + vnoise(w * 0.06) * 4.0);
                    col *= 0.90 + 0.12 * rp;
                    // критика 19.12 (cap0/cap2): на крутых береговых улонах
                    // класс-песок давал плоские tan-фасады; уклон подмешивает
                    // каменную подложку раньше, чем сработает общий бленд
                    float sr = 1.0 - saturate((n.y - 0.25) / 0.30);
                    col = lerp(col,
                               col * twoScale(w3, pw, fNear, fFar, float3(0.495, 0.468, 0.352), _RockTex, sampler_RockTex),
                               sr * 0.7);
                    // Т3: мокрая полоса у кромки воды. Класс WATER кончается
                    // на SEA+0.05 (SurfFromH), поэтому расширение полосы до
                    // ~2 м от уреза (y<0.50 ≈ 0.15 м по высоте при уклоне
                    // берега ~0.08) сделано здесь же: песок у воды темнеет и
                    // теплит в охру тем же приёмом, что и ветка WATER ниже
                    // критика 19.12: жёсткий порог y<0.50 рисовал тёмную
                    // полосу на стыке террейна и воды — мокрая зона теперь
                    // плавно гаснет по высоте (0.25→0.55), темнее всего
                    // только у самого уреза
                    float wet = 1.0 - saturate((IN.positionWS.y - 0.25) / 0.30);
                    col *= 1.0 - 0.15 * wet;
                    col = lerp(col, float3(0.45, 0.33, 0.21), wet * 0.40);
                }
                else if (cls > 3.5 && cls < 4.5)
                {
                    // грунт трассы: трипланар комьев; колеи уже в вершинном
                    // цвете (BuildGround), текстурная колея дублировала бы их
                    col *= twoScale(w3, pw, fNear, fFar, float3(0.452, 0.356, 0.242), _DirtTex, sampler_DirtTex);
                }
                else if (cls > -0.5 && cls < 0.5)
                {
                    // трава: пятна и щетина
                    col *= twoScale(w3, pw, fNear, fFar, float3(0.431, 0.378, 0.243), _GrassTex, sampler_GrassTex);
                }
                else if (cls > 4.5 && cls < 5.5)
                {
                    // берег без ступенек: раньше порог y=0.37 был жёстким — на
                    // сетке 2 м кромка озера шла лесенкой из бирюзовых и
                    // бежевых квадов (кадры wview 19.12). Теперь мокрый песок
                    // и рябь смешиваются по высоте плавно (0.05→0.55): урез
                    // читается градиентом, а не зубцами
                    {
                        // вода на террейне: рябь движется во времени, блик
                        // солнца (Blinn) — плоская шайба уходила в пластик
                        float wp = vnoise(w * 0.5 + 13.7 + float2(_Time.y * 0.30, _Time.y * 0.21)) * 6.0
                                 + vnoise(w * 2.3 + float2(-_Time.y * 0.44, _Time.y * 0.17)) * 2.0 * octFade(1.0 / 2.3, fp);
                        float3 wcol = col;
                        wcol *= 0.92 + 0.10 * sin(wp);
                        spec = pow(max(0, dot(n, hv)), 120) * 0.9;
                        // класс WATER на суше (сухой берег, дно выше уреза):
                        // мокрый песок. Синяя рябь здесь давала светлую
                        // «мраморную» полосу по кромке озера (скрин wview 146).
                        // Т3-раунд2: мокрый песок снова светлее (0.7 → 0.9),
                        // цель lerp — светло-охристый (0.55,0.40,0.24), микс
                        // 0.35 → 0.55 — тёмно-грязевая полоса на cap3 не читалась
                        float3 dcol = col * twoScale(w3, pw, fNear, fFar, float3(0.568, 0.524, 0.480), _SandTex, sampler_SandTex) * 0.9;
                        dcol = lerp(dcol, float3(0.55, 0.40, 0.24), 0.55);
                        col = lerp(wcol, dcol, smoothstep(0.05, 0.55, IN.positionWS.y));
                    }
                }
                else if (cls > 5.5 && cls < 6.5)
                {
                    // снег: зерно и искры, холодный подтон шапок. Граница
                    // cls<6.5: у пропсов и воды alpha=255 → cls 7, им не нужно
                    col *= twoScale(w3, pw, fNear, fFar, float3(0.725, 0.715, 0.710), _SnowTex, sampler_SnowTex);
                    float sp = vnoise(w * 9.0);
                    // искры снега: step по шуму w*9 — чистый алиасинг вдали,
                    // гасим вместе с dfar и по размеру пикселя (октава 9 цикл/м
                    // тоньше 3 px уже на ~45 м)
                    col += step(0.82, sp) * 0.22 * dfar * octFade(1.0 / 9.0, fp);
                    col = lerp(col, float3(0.85, 0.90, 1.0), 0.10);
                }
                // бленд классов по склону: пологие откосы получают ЕДВА
                // заметную каменную подложку поверх класса вершины. Первая
                // версия (порог 0.72, сила 0.7) закрашивала травяные склоны
                // в серую плесень (скриншот 140-а) — сила 0.35 и порог 0.62,
                // камень проступает только на крутых улонах
                if (cls < 4.5 && n.y < 0.62)
                {
                    // джиттер границы шумом: гладкий smoothstep читался как
                    // нарисованная кромка, рваная ±5% даёт естественный улон
                    // критика 19.12: граница трава/камень оставалась бинарной
                    // и пиксельной — ширина плавания 0.32→0.48, сила 0.35→0.55,
                    // два октава шума вместо одного (кромка рвётся по-разному
                    // на разных масштабах)
                    float oJ = octFade(1.0 / 1.30, fp);
                    float jitter = (vnoise(w * 0.35) - 0.5) * 0.16
                                 + (vnoise(w * 1.30) - 0.5) * 0.06 * oJ;
                    float rk = 1.0 - saturate((n.y + jitter - 0.28) / 0.48);
                    col = lerp(col,
                               col * twoScale(w3, pw, fNear, fFar, float3(0.495, 0.468, 0.352), _RockTex, sampler_RockTex) * 1.02,
                               rk * 0.55);
                }
                // пер-классовая шероховатость: PBR-карт нет (стилизация), но
                // спекуляр по классам дешёв и читается — песок почти матовый,
                // камень и снег ловят блеск
                float roughSpec = 0.0;
                if      (cls > 0.5 && cls < 1.5) roughSpec = pow(max(0, dot(n, hv)), 40.0) * 0.10;
                else if (cls > 1.5 && cls < 2.5) roughSpec = pow(max(0, dot(n, hv)), 60.0) * 0.12;
                else if (cls > 5.5 && cls < 6.5) roughSpec = pow(max(0, dot(n, hv)), 90.0) * 0.30;
                // бамп: градиент верхней проекции класс-текстуры пертурирует
                // нормаль — скаты и бермы перестают выглядеть отлитыми.
                // На десктопе (VmxDetailBump) эту конечную разность заменяет
                // нормал-мапа ниже — два бампа поверх друг друга мутили бы
#if !defined(VmxDetailBump)
                float e = 1.5 / 512.0;
                // масштаб фиксированный — узор не плывёт с камерой (см. twoScale)
                float2 uvxz = w * 0.13;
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
                    n = normalize(n - float3(tx - t0, 0, tz - t0) * (2.2 * (0.3 + 0.7 * fNear)));
#endif
            #if defined(VmxDetailBump)
                // этап 5: бамп из нормал-мап (те же поля высот, что и альбедо)
                // вместо конечной разности альбедо. Выборка в ДОМИНИРУЮЩЕЙ
                // проекции (на вертикалях прежняя XZ-проекция вырождалась в
                // вертикальные растяжки), масштаб фиксированный; сила гасится
                // с дистанцией — mip'ы сглаживают не всё, а блики pow(60)
                // чувствительны к нормали. Текстуры *_n — линейные (sRGB off)
                if (cls < 4.5 || cls > 5.5)
                {
                    float2 uvn = pw.xz * 0.13;
                    if (w3.y <= 0.9)
                        uvn = w3.x > w3.z ? float2(pw.z, pw.y) * 0.13 : float2(pw.x, pw.y) * 0.13;
                    // распаковка штатная (RGB, BC5 и DXT5nm — у каналов разная
                    // раскладка): сырой «.rgb − 0.5» на DXT5nm давал постоянный
                    // ноль по X (там X лежит в альфе). ×0.5 — прежний размах
                    float4 nm = float4(0.5, 0.5, 1.0, 1.0);
                    if (cls > 1.5 && cls < 2.5) nm = SAMPLE_TEXTURE2D(_RockN, sampler_RockN, uvn);
                    else if (cls > 0.5 && cls < 1.5) nm = SAMPLE_TEXTURE2D(_SandN, sampler_SandN, uvn);
                    else if (cls > -0.5 && cls < 0.5) nm = SAMPLE_TEXTURE2D(_GrassN, sampler_GrassN, uvn);
                    else if (cls > 3.5 && cls < 4.5) nm = SAMPLE_TEXTURE2D(_DirtN, sampler_DirtN, uvn);
                    else if (cls > 5.5 && cls < 6.5) nm = SAMPLE_TEXTURE2D(_SnowN, sampler_SnowN, uvn);
                    float3 dn = UnpackNormalMapRGorAG(nm) * 0.5;
                    float3 dpn = w3.y > 0.9 ? float3(dn.x, 0.0, dn.y)
                               : (w3.x > w3.z ? float3(0.0, dn.y, dn.x) : float3(dn.x, dn.y, 0.0));
                    n = normalize(n + dpn * (1.6 * (0.35 + 0.65 * fNear)));
                }
            #endif
                // свет после бампа: нормаль с пертурбацией от градиента
                // текстуры должна менять и прямой, и hemi-член
                if (_DbgMode > 1.5 && _DbgMode < 2.5)
                    return half4(col, 1);   // albedo
                if (_DbgMode > 3.5 && _DbgMode < 4.5)
                    return half4(n * 0.5 + 0.5, 1);   // normal
                float nl = max(0, dot(n, L.direction)) * sh;
                // hemi-ambient как в JS, но ниже: референс — залитые солнцем
                // склоны и читаемые тени, старая Hemisphere плескал склоны.
                // P0-3 (скрин 19.12): теневые склоны читались чёрными —
                // нижняя полусфера теплее и ярче, множитель 0.82→0.95
                float3 hemi = lerp(float3(0.33, 0.38, 0.25), float3(0.812, 0.894, 1.0),
                                   n.y * 0.5 + 0.5) * 0.95 * (0.45 + 0.55 * sh);
                float3 lit = col * _BaseColor.rgb * detail * (hemi + nl * L.color.rgb);
                lit += (spec + roughSpec) * L.color.rgb * sh;
                // критика 19.12: пропсы и дальние деревья — плоские тёмные
                // силуэты (flat-нормали вокселей, половина сторон в тени).
                // Wrap-член: обращённая к солнцу сторона получает ключевой
                // свет даже когда dot(n,L) около нуля — силуэт объёмный
                float wrap = saturate(dot(n, L.direction) * 0.5 + 0.5);
                lit += col * _BaseColor.rgb * detail * L.color.rgb * sh
                       * pow(wrap, 4.0) * 0.12;
                // П0-1: кремовая полоса (гашение в luminance по квантам
                // вершинной альфы) убрана — плавность кромки теперь даёт
                // вес w0 сплэт-маски, а не десатурация
                // vmxGrade снят: единственный tone-operator — ACES в пост-
                // волume (план Б, бесплатный стек)
                if (_DbgMode > 2.5 && _DbgMode < 3.5)
                    return half4(lit, 1);
                half3 fogged = MixFog(lit, IN.fogFactor);
                return half4(fogged, IN.color.a);
            }
            ENDHLSL
        }
        // URP: объект отбрасывает тени только если в его шейдере есть
        // ShadowCaster-проход — без него террейн и пропсы только получали
        // тени, но не давали (кадры 19.12: под байком и кактусами пусто).
        // Проход рендерит depth геометриии в shadow map без цвета
        Pass
        {
            Tags { "LightMode" = "ShadowCaster" }
            HLSLPROGRAM
            #pragma vertex shadowVert
            #pragma fragment shadowFrag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            struct ShadowAttributes { float4 positionOS : POSITION; };
            struct ShadowVaryings { float4 positionCS : SV_POSITION; };
            ShadowVaryings shadowVert(ShadowAttributes IN)
            {
                ShadowVaryings OUT;
                OUT.positionCS = TransformWorldToHClip(
                    TransformObjectToWorld(IN.positionOS.xyz));
                return OUT;
            }
            half4 shadowFrag(ShadowVaryings IN) : SV_Target { return 0; }
            ENDHLSL
        }
    }
    Fallback "Universal Render Pipeline/Lit"
}