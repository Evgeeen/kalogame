// Тест Enter Play Mode Options (этап 2, ТЗ §28.5): 20 входов в Play сцены
// PhysicsLab.unity подряд, сцена между входами НЕ переоткрывается
// (Domain Reload off + Scene Reload off, EditorSettings enterPlayModeOptions=3).
//
// На каждый вход:
//   • verdict PASS/FAIL — по строке "RESULT lab=... PASS|FAIL" (сценарий
//     flat: доезд runT>=8 м — конец прогона),
//   • labStart — сколько раз отработал LAB START (инициализация сценария;
//     дубли подписок/двойной SelfBoot видны здесь),
//   • reset — сколько раз сработал "VMX RESET" (SubsystemRegistration-сброс
//     статики VmxHooks/VmxConfig/VmxTelemetry/Sim/VmxVehicle/VmxLab; не
//     должен расти кратно входам — 2 на вход, не больше),
//   • goLive — живых GameObject после выхода из Play (не накапливаются),
//   • err — ошибки/исключения за вход, enterSec — время входа до LAB DONE.
//
// В batchmode EditorApplication.update в play mode не тикает (находка этапа
// 1б, см. VmxLabScene.SelfBootTest) — выход из Play запрашивается из
// logMessageReceived на "LAB DONE"; тик редактора обрабатывает переходы
// после выхода. Если вход не инициализировался (labStart=0 > 25 с) —
// тест прерывается с диагностикой (иначе 19×таймаут).
//
// Отчёт: Debug.Log + /tmp/vmx-playtest-report.txt; итог "VMX PLAYTEST SUMMARY".
// Запуск: Unity -batchmode -projectPath <проект> -executeMethod VmxPlayTest.Run
// БЕЗ -quit: тест сам завершает редактор (EditorApplication.Exit в Summary,
// :206) — с -quit Unity вышел бы сразу после возврата из Run(), до 20 входов
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class VmxPlayTest
{
    const string ScenePath = "Assets/Scenes/PhysicsLab.unity";
    const string ReportPath = "/tmp/vmx-playtest-report.txt";
    const int Runs = 20;
    const double PlayTimeoutSec = 240;   // жёсткий таймаут VmxLab — 180 с + запас
    const double NoInitAbortSec = 25;    // вход не инициализировался — аборт теста
    const int BetweenTicks = 10;         // тиков редактора между прогонами

    enum Phase { InPlay, ExitingPlay, Between }

    static Phase phase;
    static int done;                     // завершённых прогонов
    static int passN, failN;
    static double tEnter, tPhase, tDone;
    static int betweenTicks;
    static bool exitRequested, aborted, entered;
    // счётчики текущего входа (сбрасываются в StartRun)
    static int labStartN, resetN, doneN, errN, resultN;
    static string resultLine = "";
    static bool lastPass;
    static double sumEnterSec;
    static readonly List<int> goLive = new List<int>();

    public static void Run()
    {
        File.WriteAllText(ReportPath,
            "VMX PLAYTEST report " + DateTime.UtcNow.ToString("O") +
            " enterPlayModeOptions=" + EditorSettings.enterPlayModeOptions + "\n");
        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        Vmx.VmxLab.NoAutoExit = true;
        Application.logMessageReceived += OnLog;
        EditorApplication.update += Tick;
        StartRun();
        Debug.Log("VMX PLAYTEST start runs=" + Runs +
                  " enterPlayModeOptions=" + EditorSettings.enterPlayModeOptions);
    }

    // Domain Reload ON (резервный вариант настроек): флаг NoAutoExit должен
    // выжить загрузку домена — ставим при каждой загрузке сцен
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void ReapplyNoAutoExit() { Vmx.VmxLab.NoAutoExit = true; }

    static void StartRun()
    {
        labStartN = 0; resetN = 0; doneN = 0; errN = 0; resultN = 0;
        resultLine = ""; lastPass = false; exitRequested = false; entered = false;
        tEnter = tPhase = tDone = EditorApplication.timeSinceStartup;
        Vmx.VmxLab.NoAutoExit = true;
        phase = Phase.InPlay;
        EditorApplication.isPlaying = true;
    }

    static void OnLog(string cond, string stack, LogType type)
    {
        if (cond != null)
        {
            if (cond.StartsWith("LAB START")) labStartN++;
            else if (cond.StartsWith("VMX RESET")) resetN++;
            else if (cond.StartsWith("RESULT lab=")) { resultN++; resultLine = cond; lastPass = cond.Contains(" PASS"); }
            else if (cond.StartsWith("LAB DONE"))
            {
                doneN++;
                tDone = EditorApplication.timeSinceStartup;
                exitRequested = true;
            }
            if (phase == Phase.InPlay)
            {
                double el = EditorApplication.timeSinceStartup - tEnter;
                if (exitRequested || el > PlayTimeoutSec)
                {
                    try { EditorApplication.isPlaying = false; } catch { }
                    exitRequested = false;
                }
                else if (labStartN == 0 && el > NoInitAbortSec && !aborted)
                {
                    // вход в Play не инициализировал сценарий: дальше будет
                    // только таймаут — прерываем тест с диагностикой
                    aborted = true;
                    try { EditorApplication.isPlaying = false; } catch { }
                }
            }
        }
        if (type == LogType.Exception || type == LogType.Error) errN++;
    }

    static void Tick()
    {
        double now = EditorApplication.timeSinceStartup;
        switch (phase)
        {
            case Phase.InPlay:
                if (EditorApplication.isPlaying) entered = true;
                // выход зафиксирован только если play действительно начинался
                if (entered && !EditorApplication.isPlaying && now - tEnter > 2.0)
                {
                    phase = Phase.ExitingPlay; tPhase = now;
                }
                else if (EditorApplication.isPlaying &&
                         (aborted ? now - tEnter > NoInitAbortSec + 5 : now - tEnter > PlayTimeoutSec))
                {
                    // play-цикл висит и update не тикает — сработает только
                    // log-колбэк или внешний timeout процесса
                    try { EditorApplication.isPlaying = false; } catch { }
                    phase = Phase.ExitingPlay; tPhase = now;
                }
                break;
            case Phase.ExitingPlay:
                if (!EditorApplication.isPlaying)
                {
                    FinishRun();
                    phase = Phase.Between; betweenTicks = BetweenTicks;
                }
                else if (now - tPhase > 60)
                {
                    FinishRun();
                    phase = Phase.Between; betweenTicks = BetweenTicks;
                }
                break;
            case Phase.Between:
                if (--betweenTicks <= 0)
                {
                    if (done >= Runs || aborted) Summary();
                    else StartRun();
                }
                break;
        }
    }

    static void FinishRun()
    {
        string verdict;
        if (aborted && labStartN == 0) verdict = "NO-INIT";
        else if (resultN > 0) verdict = lastPass ? "PASS" : "FAIL";
        else if (tDone > 0) verdict = "DONE-NORESULT";
        else verdict = "TIMEOUT";
        int go = CountLiveGOs();
        goLive.Add(go);
        double enterSec = (tDone > 0 ? tDone : EditorApplication.timeSinceStartup) - tEnter;
        sumEnterSec += enterSec;
        done++;
        if (verdict == "PASS") passN++; else failN++;
        string line = "VMX PLAYTEST run=" + done + " verdict=" + verdict +
            " enterSec=" + enterSec.ToString("F1") +
            " goLive=" + go +
            " labStart=" + labStartN + " reset=" + resetN + " labDone=" + doneN +
            " err=" + errN + " result=\"" + resultLine + "\"";
        Debug.Log(line);
        try { File.AppendAllText(ReportPath, line + "\n"); } catch { }
        tDone = 0;
    }

    // Живые GameObject: все неперсистентные (сцена + DontDestroyOnLoad);
    // ассеты (префабы и т.п.) не считаем
    static int CountLiveGOs()
    {
        int n = 0;
        foreach (var go in Resources.FindObjectsOfTypeAll<GameObject>())
            if (!EditorUtility.IsPersistent(go)) n++;
        return n;
    }

    static void Summary()
    {
        int goFirst = goLive.Count > 0 ? goLive[0] : -1;
        int goLast = goLive.Count > 0 ? goLive[goLive.Count - 1] : -1;
        string s = "VMX PLAYTEST SUMMARY runs=" + done + "/" + Runs +
            " pass=" + passN + " fail=" + failN +
            " goLiveFirst=" + goFirst + " goLiveLast=" + goLast +
            " enterSecAvg=" + (sumEnterSec / Math.Max(1, done)).ToString("F1") +
            (aborted ? " ABORTED" : "");
        Debug.Log(s);
        try { File.AppendAllText(ReportPath, s + "\n"); } catch { }
        EditorApplication.Exit(failN == 0 && !aborted ? 0 : 1);
    }
}