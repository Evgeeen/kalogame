// Инверсия зависимостей (этап 2, ТЗ §28.4): сборка Vmx.Physics не знает о
// игровых системах — VmxVehicle/VmxPhysics вызывают их только через этот
// реестр статических делегатов. Регистрация — в VmxGame.Awake (сборка
// Vmx.Game): присваивание, а не +=, поэтому повторная регистрация идемпотентна
// (важно для Enter Play Mode Options: Domain Reload off переживает домен).
// Сигнатуры делегатов = фактические сигнатуры VmxParticles.* и прежнее
// VmxGame.FTrace (hash trace — покадровая телеметрия Sim.Step).
using System;
using UnityEngine;

namespace Vmx
{
    public static class VmxHooks
    {
        // флаг hash trace (ранее VmxGame.FTrace): читается в Sim.Step
        public static bool FTrace;

        // частицы (VmxParticles): пыль из-под колеса, брызги, дым краша,
        // всплеск при приземлении. В сценах без игровых систем (PhysicsLab)
        // делегаты null — вызовы в VmxVehicle guarded, частиц нет (как и
        // раньше: VmxParticles.Update без Init не рисует ничего)
        public static Action<bool, Vector3, Vector3, double, int, double, double> OnRoostStep;
        public static Action<bool, Vector3, double, double> OnSplashStep;
        public static Action<bool, Vector3, double> OnSmokeStep;
        public static Action<Vector3, double, int> OnBurst;

        // сброс всего статического состояния сборок Physics — при каждом
        // входе в Play (Domain Reload off: статика домен переживает)
        public static void Reset()
        {
            FTrace = false;
            OnRoostStep = null;
            OnSplashStep = null;
            OnSmokeStep = null;
            OnBurst = null;
        }

        // Сброс состояния сборки Vmx.Physics при входе в Play (VmxLab сбрасывает
        // себя сам — он в сборке Game, см. VmxLab.cs)
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetOnSubsystemRegistration()
        {
            VmxConfig.Reset();
            VmxTelemetry.Reset();
            Sim.Reset();
            VmxVehicle.ResetStatics();
            // грунт (этап 4в, §13): сетки деформации/колеи/влажности — чистые
            // между входами в Play и между lab-сценариями (каждый сценарий —
            // отдельный запуск процесса, но общий домен переживает)
            TerrainContact.Reset();
            Reset();
            Debug.Log("VMX RESET statics (SubsystemRegistration)");
        }
    }
}