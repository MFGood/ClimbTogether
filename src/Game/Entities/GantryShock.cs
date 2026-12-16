using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    [HarmonyPatch(typeof(DEN_GantryTurret), nameof(DEN_GantryTurret.ShockPlayer))]
    internal static class GantryShockPatch
    {
        public static int RemoteShocks;

        private static readonly AccessTools.FieldRef<DEN_GantryTurret, float> ShockTime = AccessTools.FieldRefAccess<DEN_GantryTurret, float>("shockTime");
        private static readonly AccessTools.FieldRef<DEN_GantryTurret, bool> Charging = AccessTools.FieldRefAccess<DEN_GantryTurret, bool>("chargingPlayerShock");

        private static bool Prefix(DEN_GantryTurret __instance, out bool __state)
        {
            __state = __instance.canShockPlayer;
            if (!Net.Active) return true;
            var player = ENT_Player.GetPlayer();
            var origin = __instance.transform.position;
            if (__instance.canShockPlayer && player != null && Vector3.Distance(player.transform.position, origin) < __instance.shockRadius)
            {
                var info = __instance.shockDamageInfo.CopyDamageInfo();
                info.sourceEntity = __instance;
                info.sourceObject = __instance.gameObject;
                info.position = origin;
                player.Damage(info);
                player.DropHang(1.5f);
                player.GetSoftParent()?.Unparent();
                player.SetDirectionalForce(Vector3.Scale(player.transform.position - origin, new Vector3(1f, 0f, 0f)).normalized * __instance.shockForce + Vector3.up * 1.5f);
            }
            ShockTime(__instance) = 0f;
            __instance.shockFinishEvent?.Invoke();
            __instance.shockStopEvent?.Invoke();
            Charging(__instance) = false;
            return false;
        }

        private static void Postfix(DEN_GantryTurret __instance, bool __state)
        {
            if (!Net.IsHost || !__state) return;
            var origin = __instance.transform.position;
            foreach (var p in PlayerRegistry.All)
            {
                if (p.IsLocal || !p.Alive) continue;
                if (!(p.Entity is RemotePlayerProxy proxy) || proxy == null) continue;
                if (Vector3.Distance(p.Position, origin) >= __instance.shockRadius) continue;
                var info = __instance.shockDamageInfo.CopyDamageInfo();
                info.sourceEntity = __instance;
                info.sourceObject = __instance.gameObject;
                info.position = origin;
                proxy.Damage(info);
                GripForward.Send(proxy, GripForward.Drop(0.8f));
                proxy.AddForce((p.Position - origin).normalized * __instance.shockForce + Vector3.up * 1.5f);
                RemoteShocks++;
                CtLog.Debug($"[Entities] gantry turret shocked remote player {p.Name}");
            }
        }
    }
}
