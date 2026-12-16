using System;
using System.Collections.Generic;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    internal static class FlierGuards
    {
        private static readonly AccessTools.FieldRef<DenizenMovement_BasicFlier, Rigidbody> Rigid = AccessTools.FieldRefAccess<DenizenMovement_BasicFlier, Rigidbody>("rigid");
        private static readonly AccessTools.FieldRef<DenizenMovement_BasicFlier, Vector3> ErrorSum = AccessTools.FieldRefAccess<DenizenMovement_BasicFlier, Vector3>("positionErrorSum");
        private static readonly AccessTools.FieldRef<DenizenMovement_BasicFlier, Vector3> LastError = AccessTools.FieldRefAccess<DenizenMovement_BasicFlier, Vector3>("lastPositionError");
        private static readonly AccessTools.FieldRef<DenizenMovementModule, Vector3> Target = AccessTools.FieldRefAccess<DenizenMovementModule, Vector3>("targetPosition");
        private static readonly AccessTools.FieldRef<HandholdModule, CL_Handhold> Hold = AccessTools.FieldRefAccess<HandholdModule, CL_Handhold>("handhold");
        private static readonly Dictionary<int, Vector3> _lastGood = new Dictionary<int, Vector3>();
        private static readonly Dictionary<string, float> _nextLog = new Dictionary<string, float>();
        public static int Resets, Caught;

        internal static void Warn(string key, string msg)
        {
            float now = Time.realtimeSinceStartup;
            if (_nextLog.TryGetValue(key, out var next) && now < next) return;
            _nextLog[key] = now + 5f;
            CtLog.Warn(msg);
        }

        internal static void CheckBody(DenizenMovement_BasicFlier m)
        {
            var rb = Rigid(m);
            if (rb == null) return;
            int key = rb.GetInstanceID();
            var pos = rb.position;
            if (Finite.Ok(pos) && Finite.Ok(rb.linearVelocity) && Finite.Ok(rb.angularVelocity) && Finite.Ok(Target(m)))
            {
                _lastGood[key] = pos;
                if (_lastGood.Count > 512) _lastGood.Clear();
                return;
            }
            Resets++;
            bool known = _lastGood.TryGetValue(key, out var good);
            if (!rb.isKinematic)
            {
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }
            ErrorSum(m) = Vector3.zero;
            LastError(m) = Vector3.zero;
            var safe = Finite.Ok(pos) ? pos : known ? good : Vector3.zero;
            if (!Finite.Ok(pos)) { rb.position = safe; rb.transform.position = safe; }
            if (!Finite.Ok(Target(m))) m.SetTargetPosition(safe);
            Warn("flier-nan", $"[Entities] flier {rb.name}: non-finite physics state reset to {safe}");
        }

        internal static Exception Swallow(string where, object module, Exception e)
        {
            if (e == null || !Net.Active) return e;
            Caught++;
            Warn(where, $"[Entities] {where} threw, suppressed (repeats muted for 5 s): {e.GetType().Name}: {e.Message}");
            if (module is HandholdModule hm)
            {
                try { var h = Hold(hm); if (h != null && h.GetHolding()) h.ForceDropHands(); }
                catch { }
            }
            return null;
        }

        public static string Describe() => $"flier resets {Resets} caught {Caught}";
    }

    [HarmonyPatch(typeof(DenizenMovement_BasicFlier), nameof(DenizenMovement_BasicFlier.FixedUpdate))]
    internal static class Patch_DenizenMovement_BasicFlier_FixedUpdate
    {
        private static void Postfix(DenizenMovement_BasicFlier __instance)
        {
            if (Net.Active) FlierGuards.CheckBody(__instance);
        }

        private static Exception Finalizer(DenizenMovement_BasicFlier __instance, Exception __exception)
            => FlierGuards.Swallow("flier movement", __instance, __exception);
    }

    [HarmonyPatch(typeof(HandholdModule_FlierSteering), nameof(HandholdModule_FlierSteering.LateUpdate))]
    internal static class Patch_HandholdModule_FlierSteering_LateUpdate
    {
        private static Exception Finalizer(HandholdModule_FlierSteering __instance, Exception __exception)
            => FlierGuards.Swallow("flier steering", __instance, __exception);
    }
}
