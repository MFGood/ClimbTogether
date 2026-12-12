using System;
using ClimbTogether.Networking;
using HarmonyLib;

namespace ClimbTogether.Game.World
{

    [HarmonyPatch(typeof(DEN_HadalDiver), nameof(DEN_HadalDiver.GenerateDiver))]
    internal static class Patch_DEN_HadalDiver_GenerateDiver
    {
        private static void Prefix(DEN_HadalDiver __instance, out UnityEngine.Random.State? __state)
        {
            __state = null;
            if (!HadalDiverSync.TrySeed(__instance, out int seed)) return;
            __state = UnityEngine.Random.state;
            UnityEngine.Random.InitState(seed);
        }

        private static Exception Finalizer(UnityEngine.Random.State? __state, Exception __exception)
        {
            if (__state.HasValue) UnityEngine.Random.state = __state.Value;
            return __exception;
        }
    }

    [HarmonyPatch(typeof(DEN_HadalDiver), "Start")]
    internal static class Patch_DEN_HadalDiver_Start
    {
        private static void Postfix(DEN_HadalDiver __instance) => HadalDiverSync.OnDiverStart(__instance);
    }

    [HarmonyPatch(typeof(DEN_HadalDiver), nameof(DEN_HadalDiver.ExitDiver))]
    internal static class Patch_DEN_HadalDiver_ExitDiver
    {
        private static bool Prefix(DEN_HadalDiver __instance, out bool __state)
        {
            __state = false;
            if (!Net.Active) return true;
            __state = true;
            HadalDiverSync.EnterExit();
            try { return HadalDiverSync.ExitPrefix(__instance); }
            catch (Exception e) { CtLog.Error("[Diver] exit", e); return true; }
        }

        private static Exception Finalizer(bool __state, Exception __exception)
        {
            if (__state) HadalDiverSync.LeaveExit();
            return __exception;
        }
    }

    [HarmonyPatch(typeof(DEN_HadalDiver), nameof(DEN_HadalDiver.PullPlayerToTail))]
    internal static class Patch_DEN_HadalDiver_PullPlayerToTail
    {
        private static void Postfix() => HadalDiverSync.OnPullToTail();
    }

    [HarmonyPatch(typeof(UT_InstantDeath), "OnTriggerEnter")]
    internal static class Patch_UT_InstantDeath_OnTriggerEnter_Diver
    {
        private static bool Prefix(UT_InstantDeath __instance, UnityEngine.Collider other)
        {
            try { return !HadalDiverSync.SparesFromKillFloor(__instance, other); }
            catch (Exception e) { CtLog.Error("[Diver] kill floor", e); return true; }
        }
    }

    [HarmonyPatch(typeof(UT_BranchGenerator), nameof(UT_BranchGenerator.MovePlayerIntoBranch))]
    internal static class Patch_UT_BranchGenerator_MovePlayerIntoBranch
    {
        private static bool Prefix() => !Net.Active;
    }

    [HarmonyPatch(typeof(UT_PlayerTriggerRadius), "FixedUpdate")]
    internal static class Patch_UT_PlayerTriggerRadius_FixedUpdate_Transit
    {
        [HarmonyPriority(Priority.Last)]
        private static bool Prefix(UT_PlayerTriggerRadius __instance)
        {
            if (!Net.Active || !HadalDiverSync.IsLocalOnlyRadius(__instance)) return true;
            try { HadalDiverSync.LocalRadiusTick(__instance); }
            catch (Exception e) { CtLog.Error("[Diver] radius", e); }
            return false;
        }
    }
}
