using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal static class TakeOverGuard
    {
        internal const float MaxPull = 25f;

        internal static readonly AccessTools.FieldRef<UT_PlayerTakeOver, bool> ActiveLastFrame = AccessTools.FieldRefAccess<UT_PlayerTakeOver, bool>("activeLastFrame");
        internal static readonly AccessTools.FieldRef<UT_PlayerTakeOver, float> BlendTime = AccessTools.FieldRefAccess<UT_PlayerTakeOver, float>("blendTime");
        internal static readonly AccessTools.FieldRef<UT_PlayerTakeOver, Vector3> StartPos = AccessTools.FieldRefAccess<UT_PlayerTakeOver, Vector3>("playerStartPosition");

        private static readonly HashSet<UT_PlayerTakeOver> _ignored = new HashSet<UT_PlayerTakeOver>();
        private static int _mask = -1;
        public static int Snapped, Released;

        private static int Mask
        {
            get
            {
                if (_mask == -1) _mask = LayerMask.GetMask("Default", "World");
                return _mask;
            }
        }

        internal static void Clear() => _ignored.Clear();

        internal static bool Before(UT_PlayerTakeOver t)
        {
            if (!Net.Active || t == null) return true;
            if (!t.active) { _ignored.Remove(t); return true; }
            var p = ENT_Player.GetPlayer();
            if (p == null) return true;
            if (p.dead && _ignored.Add(t))
                CtLog.Info($"[Players] local player died while '{t.name}' was pulling them: the pull lets go of them until it ends");
            if (!_ignored.Contains(t)) return true;
            if (ActiveLastFrame(t)) Release(t, p);
            return false;
        }

        internal static void After(UT_PlayerTakeOver t, bool wasActive)
        {
            if (!Net.Active || t == null || !t.active || wasActive || !ActiveLastFrame(t)) return;
            var p = ENT_Player.GetPlayer();
            if (p == null) return;
            Vector3 from = StartPos(t), to = t.transform.position;
            float d = Vector3.Distance(from, to);
            bool blocked = false;
            try { blocked = Physics.Linecast(from + Vector3.up * 0.5f, to, Mask, QueryTriggerInteraction.Ignore); } catch { }
            if (d <= MaxPull && !blocked) return;
            StartPos(t) = to;
            p.transform.position = to;
            Snapped++;
            CtLog.Info($"[Players] '{t.name}' pulls the local player from {(blocked ? "behind a wall" : "far away")} ({d:0.0} m): moved straight to its end point");
        }

        private static void Release(UT_PlayerTakeOver t, ENT_Player p)
        {
            try
            {
                if (p.transform.parent == t.transform) p.transform.parent = null;
                p.UnlockInteraction();
            }
            catch (Exception e) { CtLog.Debug("[Players] takeover release: " + e.Message); }
            BlendTime(t) = 0f;
            ActiveLastFrame(t) = false;
            Released++;
        }

        internal static void ReleaseAll()
        {
            if (!Net.Active) return;
            var p = ENT_Player.GetPlayer();
            if (p == null) return;
            foreach (var t in UnityEngine.Object.FindObjectsByType<UT_PlayerTakeOver>(FindObjectsSortMode.None))
            {
                if (t == null || !ActiveLastFrame(t)) continue;
                _ignored.Add(t);
                Release(t, p);
                CtLog.Info($"[Players] respawned while '{t.name}' held the local player: released");
            }
        }
    }

    [HarmonyPatch(typeof(UT_PlayerTakeOver), "LateUpdate")]
    internal static class Patch_UT_PlayerTakeOver_LateUpdate
    {
        private static bool Prefix(UT_PlayerTakeOver __instance, out bool __state)
        {
            __state = __instance != null && TakeOverGuard.ActiveLastFrame(__instance);
            return TakeOverGuard.Before(__instance);
        }

        private static void Postfix(UT_PlayerTakeOver __instance, bool __state) => TakeOverGuard.After(__instance, __state);
    }
}
