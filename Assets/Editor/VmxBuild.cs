// Билд-скрипт: создаёт сцену Main.unity (если нет) и собирает Linux-плеер и WebGL.
// Запуск из batchmode: Unity -quit -batchmode -projectPath <путь> -executeMethod VmxBuild.BuildAll
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class VmxBuild
{
    const string ScenePath = "Assets/Scenes/Main.unity";

    static void EnsureScene()
    {
        // URP (пакет 17.0.4 встроен в редактор, работает офлайн): pipeline asset
        // с рендерером внутри и назначение в graphics settings. Создаётся один раз.
        if (!Directory.Exists("Assets/Settings")) Directory.CreateDirectory("Assets/Settings");
        const string urpPath = "Assets/Settings/URP.asset";
        const string rendererPath = "Assets/Settings/URP-Renderer.asset";
        if (!File.Exists(rendererPath))
        {
            // рендерер — отдельным ассетом: Create(null) держит его INSIDE-инстансом,
            // при сериализации обнуляется и плеер ругается "Default Renderer is missing"
            AssetDatabase.CreateAsset(
                ScriptableObject.CreateInstance<UnityEngine.Rendering.Universal.UniversalRendererData>(),
                rendererPath);
        }
        var rendererData = AssetDatabase.LoadAssetAtPath<UnityEngine.Rendering.Universal.UniversalRendererData>(rendererPath);
        // SSAO renderer feature добавляется в билд-время с явными ссылками на
        // шейдер/шум: если его добавлять в рантайме (VmxGame), в плеере ресурсы
        // стрипаются — спам «Couldn't find the required resources» без самого AO
        {
            if (rendererData != null &&
                !rendererData.TryGetRendererFeature<UnityEngine.Rendering.Universal.ScreenSpaceAmbientOcclusion>(out _))
            {
                var ssao = ScriptableObject.CreateInstance<UnityEngine.Rendering.Universal.ScreenSpaceAmbientOcclusion>();
                // дешёвый вариант AO: глубина + градиентный шум (без текстур
                // и normals-препасса). URP 17 держит настройки во вложенном
                // m_Settings. Фича обязана быть сериализована в билде: иначе
                // плеер стрипает её ресурсы из глобального реестра настроек
                // и орёт «Couldn't find the required resources» без самого AO
                var so = new SerializedObject(ssao);
                var src = so.FindProperty("m_Settings.Source"); if (src != null) src.intValue = 0;
                var mth = so.FindProperty("m_Settings.AOMethod"); if (mth != null) mth.intValue = 1;
                so.ApplyModifiedProperties();
                AssetDatabase.AddObjectToAsset(ssao, rendererData);
                rendererData.rendererFeatures.Add(ssao);
                EditorUtility.SetDirty(rendererData);
                Debug.Log("VMX BUILD ssao feature serialized (Source=Depth, InterleavedGradient)");
            }
        }
        // Poly Haven CC0 (Resources/vmtex2): нормал-мапы обязаны быть linear,
        // альбедо — sRGB. Дефолтный импорт png в linear-проекте даёт
        // sRGBTexture=true и нормал-мапе — бамп уходит в белёсую кашу
        foreach (var guid in AssetDatabase.FindAssets("t:Texture2D",
                     new[] { "Assets/Resources/vmtex2" }))
        {
            var path = AssetDatabase.GUIDToAssetPath(guid);
            var imp = AssetImporter.GetAtPath(path) as TextureImporter;
            if (imp == null) continue;
            bool isNormal = path.EndsWith("_n.png");
            if (imp.sRGBTexture == !isNormal)
            {
                imp.sRGBTexture = !isNormal;
                imp.SaveAndReimport();
            }
        }
        var urpOld = File.Exists(urpPath)
            ? AssetDatabase.LoadAssetAtPath<UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset>(urpPath)
            : null;
        bool needLink = urpOld == null;
        if (!needLink)
        {
            // старый ассет мог остаться с пустой ссылкой на рендерер (Create(null))
            var rl = urpOld.rendererDataList;
            needLink = rl.Length == 0;
            for (int i = 0; i < rl.Length && !needLink; i++) if (rl[i] == null) needLink = true;
        }
        if (needLink)
        {
            if (File.Exists(urpPath)) AssetDatabase.DeleteAsset(urpPath);
            AssetDatabase.CreateAsset(
                UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset.Create(rendererData), urpPath);
        }
        AssetDatabase.SaveAssets();
        var urpAsset = AssetDatabase.LoadAssetAtPath<UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset>(urpPath);
        // в Unity 6 GraphicsSettings переехал в namespace UnityEngine.Rendering
        if (urpAsset != null && !ReferenceEquals(UnityEngine.Rendering.GraphicsSettings.defaultRenderPipeline, urpAsset))
        {
            UnityEngine.Rendering.GraphicsSettings.defaultRenderPipeline = urpAsset;
            // currentRenderPipeline в Unity 6 read-only: подхватывается из default
        }
        if (!Directory.Exists("Assets/Resources")) Directory.CreateDirectory("Assets/Resources");
        // материал пересоздаём всегда: мир раскрашен вершинами, а Standard
        // их игнорирует — используем Vmx/VertexLit (сам шейдер в Assets/Shaders)
        {
            if (File.Exists("Assets/Resources/VmxMat.mat"))
                AssetDatabase.DeleteAsset("Assets/Resources/VmxMat.mat");
            AssetDatabase.CreateAsset(new Material(Shader.Find("Vmx/VertexLit")), "Assets/Resources/VmxMat.mat");
            AssetDatabase.SaveAssets();
        }
        // материал террейна: через ассет шейдер URP Terrain Lit гарантированно
        // попадёт в билд (Shader.Find в рантайме ассеты не включает)
        {
            if (File.Exists("Assets/Resources/VmxTerrainMat.mat"))
                AssetDatabase.DeleteAsset("Assets/Resources/VmxTerrainMat.mat");
            AssetDatabase.CreateAsset(
                new Material(Shader.Find("Universal Render Pipeline/Terrain/Lit")),
                "Assets/Resources/VmxTerrainMat.mat");
            AssetDatabase.SaveAssets();
        }
        if (!Directory.Exists("Assets/Scenes")) Directory.CreateDirectory("Assets/Scenes");
        if (!File.Exists(ScenePath))
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            GameObject go = new GameObject("VmxGame");
            go.AddComponent<Vmx.VmxGame>();
            EditorSceneManager.MarkAllScenesDirty();
            EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene(), ScenePath);
        }
        // шейдеры террейна-движка: без них плеер падает SIGSEGV при инициализации
        // RenderGraph ("Unable to find shaders used for the terrain engine").
        // В Unity 6 у GraphicsSettings нет alwaysIncludedShaders — включаем шейдеры
        // материалами-якорями: всё под Resources/ попадает в билд автоматически
        {
            string[] need = { "VmxTerrainShaders: Nature/Terrain/BillboardTree", "VmxSoftOcclusion: Nature/Soft Occlusion" };
            for (int i = 0; i < need.Length; i++)
            {
                string[] parts = need[i].Split(':');
                string path = "Assets/Resources/" + parts[0] + ".mat";
                if (File.Exists(path)) continue;
                Shader sh = Shader.Find(parts[1]);
                if (sh == null) { Debug.LogWarning("VMX: shader not found " + parts[1]); continue; }
                AssetDatabase.CreateAsset(new Material(sh) { name = parts[0] }, path);
            }
            AssetDatabase.SaveAssets();
        }
        // WebGL: рантайм-Terrain требует хотя бы один Terrain-компонент в сцене
        // билда — иначе ресурсы террейна-модуля не попадут в билд (docs pitfall)
        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        if (UnityEngine.Object.FindFirstObjectByType<Terrain>(FindObjectsInactive.Include) == null)
        {
            GameObject pg = new GameObject("TerrainPlaceholder");
            pg.AddComponent<Terrain>();
            pg.SetActive(false);
            EditorSceneManager.MarkAllScenesDirty();
            EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene(), ScenePath);
        }
        bool have = false;
        foreach (EditorBuildSettingsScene s in EditorBuildSettings.scenes) if (s.path == ScenePath) have = true;
        if (!have)
        {
            EditorBuildSettingsScene[] list = new EditorBuildSettingsScene[EditorBuildSettings.scenes.Length + 1];
            EditorBuildSettings.scenes.CopyTo(list, 0);
            list[list.Length - 1] = new EditorBuildSettingsScene(ScenePath, true);
            EditorBuildSettings.scenes = list;
        }
    }

    static int Build(BuildTarget target, string location)
    {
        EnsureScene();
        if (target == BuildTarget.WebGL)
        {
            // здесь, а не только в BuildWebGL: BuildAll зовёт Build напрямую и
            // меню-метод обходил — на сервер (без Content-Encoding) уходил gzip
            PlayerSettings.WebGL.compressionFormat = UnityEditor.WebGLCompressionFormat.Disabled;
            PlayerSettings.WebGL.debugSymbolMode = UnityEditor.WebGLDebugSymbolMode.Off;
        }
        BuildPlayerOptions opts = new BuildPlayerOptions();
        opts.scenes = new string[] { ScenePath };
        opts.locationPathName = location;
        opts.target = target;
        opts.targetGroup = target == BuildTarget.WebGL ? BuildTargetGroup.WebGL : BuildTargetGroup.Standalone;
        BuildReport report = BuildPipeline.BuildPlayer(opts);
        // патч шелла для WebGL здесь, а не в BuildWebGL: BuildAll вызывает Build
        // напрямую и меню-метод обходит
        if (target == BuildTarget.WebGL && report.summary.result == BuildResult.Succeeded) PatchWebShell();
        string[] errors = report.summary.result == BuildResult.Succeeded ? new string[0] : CollectErrors(report);
        Debug.Log("VMX BUILD " + target + " -> " + location + " : " + report.summary.result +
                  " size=" + (report.summary.totalSize / 1048576) + " MiB time=" + report.summary.totalTime.TotalSeconds.ToString("F0") + "s");
        foreach (string e in errors) Debug.LogError(e);
        return errors.Length;
    }

    static string[] CollectErrors(BuildReport report)
    {
        // детали падения Unity и так пишет в консоль; здесь — сводка
        return new string[] { "BUILD FAILED: " + report.summary.result + " -> " + report.summary.outputPath };
    }

    [MenuItem("Vmx/Probe Shaders")]
    public static void ProbeShaders()
    {
        string[] names = {
            "Nature/Terrain/BillboardTree", "Nature/Soft Occlusion",
            "Hidden/Nature/Terrain/BillboardTree", "Nature/Terrain/Standard",
            "Universal Render Pipeline/Terrain/Lit", "Vmx/VertexLit",
            "Nature/Tree/Soft Occlusion", "Hidden/Nature/Soft Occlusion"
        };
        for (int i = 0; i < names.Length; i++)
            Debug.Log("PROBE [" + names[i] + "] = " + (Shader.Find(names[i]) != null));
    }

    [MenuItem("Vmx/Build Linux")]
    public static void BuildLinux() { if (Build(BuildTarget.StandaloneLinux64, "build/linux/VmxGame") != 0) EditorApplication.Exit(1); }

    // вызов из MCP-моста /build: сборка внутри работающего редактора
    // (BuildLinux при провале зовёт EditorApplication.Exit(1) — для
    // редактора-собеседника не годится, редактор закрывался бы вместе
    // с мостом)
    public static int BuildLinuxNow() { return Build(BuildTarget.StandaloneLinux64, "build/linux/VmxGame"); }

    [MenuItem("Vmx/Build WebGL")]
    public static void BuildWebGL()
    {
        // сервер — python http.server без Content-Encoding: gzip: Unity-загрузчик
        // просит framework.js.gz и ждёт gzip-заголовок → сжатый билд не парсится.
        // Отключаем сжатие: файлы лежат как есть, любой сервер отдаёт.
        PlayerSettings.WebGL.compressionFormat = UnityEditor.WebGLCompressionFormat.Disabled;
        // без отладочных символов: с ними компилятор кладёт в wasm имена и
        // отладочную информацию (-g), файл выходит ~52 МБ и финальный
        // wasm-opt -O2 гоняет его 9–18 минут на всех ядрах. Цена — в стеке
        // исключений браузера остаются адреса без имён функций
        PlayerSettings.WebGL.debugSymbolMode = UnityEditor.WebGLDebugSymbolMode.Off;
        if (Build(BuildTarget.WebGL, "build/webgl") != 0) EditorApplication.Exit(1);
    }

    // Десктоп-шаблон Unity вешает канвас 960×600 по центру белой страницы —
    // на большом окне игра занимает треть экрана и HUD не читается. Растягиваем канвас
    // на всё окно браузера и прячем футер после загрузки (шаблонные файлы
    // пересобираются каждый билд — правим их здесь, а не руками).
    static void PatchWebShell()
    {
        string p = "build/webgl/index.html";
        string html = File.ReadAllText(p);
        // URL ассетов без версии: chrome кэширует webgl.wasm эвристически и
        // отдаёт старый wasm после деплоя — игра остаётся на старом коде.
        // Версия в query на каждый билд новая → кэш гарантированно мимо
        string stamp = "vmx" + System.DateTime.UtcNow.ToString("yyyyMMddHHmmss");
        if (html.Contains("var vmxV = \""))
        {
            html = System.Text.RegularExpressions.Regex.Replace(html, "var vmxV = \"[^\"]*\";", "var vmxV = \"" + stamp + "\";");
        }
        else if (html.Contains("var loaderUrl = buildUrl + \"/webgl.loader.js\";"))
        {
            html = html.Replace("var loaderUrl = buildUrl + \"/webgl.loader.js\";",
                "var vmxV = \"" + stamp + "\";\n      var loaderUrl = buildUrl + \"/webgl.loader.js?v=\" + vmxV;")
                .Replace("buildUrl + \"/webgl.data\",", "buildUrl + \"/webgl.data?v=\" + vmxV,")
                .Replace("buildUrl + \"/webgl.framework.js\",", "buildUrl + \"/webgl.framework.js?v=\" + vmxV,")
                .Replace("buildUrl + \"/webgl.wasm\",", "buildUrl + \"/webgl.wasm?v=\" + vmxV,");
        }
        else Debug.LogWarning("VMX: index.html — паттерны buildUrl не найдены, cache-bust не применён");
        // Unity WebGL слушает клавиши на канвасе: без фокуса канваса реальные
        // нажатия уходят в body и игра их не видит (пользователь жмёт клавиши —
        // тишина). Фокус при загрузке + редирект клавиш с window на канвас
        if (!html.Contains("canvas.focus();"))
        {
            html = html.Replace("var canvas = document.querySelector(\"#unity-canvas\");",
                "var canvas = document.querySelector(\"#unity-canvas\");\n" +
                "        canvas.tabIndex = 0;\n" +
                "        canvas.focus();\n" +
                "        [\"keydown\", \"keyup\", \"keypress\"].forEach(function (t) {\n" +
                "          window.addEventListener(t, function (e) {\n" +
                "            if (e.target === canvas) return;\n" +
                "            canvas.dispatchEvent(new KeyboardEvent(t, { code: e.code, key: e.key, keyCode: e.keyCode, which: e.which, bubbles: true, cancelable: true }));\n" +
                "          });\n" +
                "        });\n" +
                "        canvas.addEventListener(\"mousedown\", function () { canvas.focus(); });");
        }
        // Оверлей «генерация мира»: бут в WebGL долгователен (миры строятся
        // однопоточно) — без индикатора страница выглядит зависшей. Показ:
        // progress>=1 (скачалось, начался бут); скрытие: первый кадр (jslib)
        // или резолв промиса createUnityInstance.
        if (!html.Contains("id=\"vmx-boot\""))
        {
            string oldCanvas = "<canvas id=\"unity-canvas\" width=960 height=600 tabindex=\"-1\"></canvas>";
            if (html.Contains(oldCanvas))
                html = html.Replace(oldCanvas,
                    "<div id=\"vmx-boot\" style=\"position:fixed;left:12px;bottom:12px;z-index:60;display:none;" +
                    "background:rgba(10,10,14,.82);color:#eee;font:14px/1.45 system-ui,sans-serif;" +
                    "padding:10px 14px;border-radius:10px\">" +
                    "Генерация мира\u2026<br><span style=\"opacity:.65;font-size:12px\">" +
                    "в браузере это медленнее, чем на десктопе \u2014 не закрывайте вкладку</span></div>\n      " +
                    oldCanvas);
            else Debug.LogWarning("VMX: index.html — канвас не найден, оверлей не добавлен");
        }
        string oldProg = "document.querySelector(\"#unity-progress-bar-full\").style.width = 100 * progress + \"%\";";
        if (html.Contains(oldProg) && !html.Contains("if (progress >= 1)"))
            html = html.Replace(oldProg, oldProg +
                "\n          if (progress >= 1) { var ob = document.getElementById(\"vmx-boot\"); if (ob) ob.style.display = \"block\"; }");
        string oldHideLb = "document.querySelector(\"#unity-loading-bar\").style.display = \"none\";";
        if (html.Contains(oldHideLb) && !html.Contains("ob0"))
            html = html.Replace(oldHideLb, oldHideLb +
                "\n                var ob0 = document.getElementById(\"vmx-boot\"); if (ob0) ob0.style.display = \"none\";");
        string oldFocusTail = "canvas.addEventListener(\"mousedown\", function () { canvas.focus(); });";
        if (html.Contains(oldFocusTail) && !html.Contains("__vmxHideOverlay"))
            html = html.Replace(oldFocusTail, oldFocusTail +
                "\n        window.__vmxHideOverlay = function () { var e = document.getElementById(\"vmx-boot\"); if (e) e.style.display = \"none\"; };");
        File.WriteAllText(p, html);
        string oldW = "canvas.style.width = \"960px\";";
        string oldH = "canvas.style.height = \"600px\";";
        string oldHide = "document.querySelector(\"#unity-loading-bar\").style.display = \"none\";";
        if (html.Contains(oldW) && html.Contains(oldH) && html.Contains(oldHide))
        {
            html = html.Replace(oldW, "canvas.style.width = \"100%\";")
                       .Replace(oldH, "canvas.style.height = \"100%\";")
                       .Replace(oldHide, oldHide + "\n                document.querySelector(\"#unity-footer\").style.display = \"none\";");
            File.WriteAllText(p, html);
        }
        else if (!html.Contains("canvas.style.width = \"100%\";"))
            Debug.LogWarning("VMX: index.html — паттерны не найдены, канвас останется 960x600");
        string sp = "build/webgl/TemplateData/style.css";
        string css = File.ReadAllText(sp);
        string oldC = "#unity-container.unity-desktop { left: 50%; top: 50%; transform: translate(-50%, -50%) }";
        string oldF = "#unity-footer { position: relative }";
        if (css.Contains(oldC) && css.Contains(oldF))
        {
            css = css.Replace(oldC, "#unity-container.unity-desktop { left: 0; top: 0; width: 100%; height: 100% }")
                     .Replace(oldF, "#unity-footer { position: absolute; bottom: 0; left: 0; width: 100% }");
            File.WriteAllText(sp, css);
        }
        else if (!css.Contains("unity-desktop { left: 0;"))
            Debug.LogWarning("VMX: style.css — паттерны не найдены");
    }

    [MenuItem("Vmx/Build All")]
    public static void BuildAll()
    {
        int e1 = Build(BuildTarget.StandaloneLinux64, "build/linux/VmxGame");
        int e2 = Build(BuildTarget.WebGL, "build/webgl");
        if (e1 + e2 > 0) EditorApplication.Exit(1);
    }
}