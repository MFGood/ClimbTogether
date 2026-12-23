using System;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    [HarmonyPatch(typeof(GameEntity), "ClampVelocityToAxis")]
    internal static class ProxyClamp
    {
        private static readonly Action<ENT_Player, Vector3> Clamp =
            AccessTools.MethodDelegate<Action<ENT_Player, Vector3>>(AccessTools.Method(typeof(ENT_Player), "ClampVelocityToAxis"));

        internal static void Apply(ENT_Player p, Vector3 axis) => Clamp(p, axis);

        private static bool Prefix(GameEntity __instance, Vector3 __0)
        {
            if (!(__instance is RemotePlayerProxy proxy)) return true;
            proxy.ClampToAxis(__0);
            return false;
        }
    }
}
