using ClimbTogether.Game.Players;
using HarmonyLib;

namespace ClimbTogether.Game.Entities
{
    [HarmonyPatch(typeof(DEN_Crawler), "OnAttackHit")]
    internal static class CrawlerDebuffPatch
    {
        private static bool Prefix(DEN_Crawler __instance, GameEntity __0)
        {
            if (!(__0 is RemotePlayerProxy proxy)) return true;
            if (__instance.attackHitDebuff != null) proxy.AddNewBuff(__instance.attackHitDebuff.CopyBuffContainer());
            return false;
        }
    }
}
