using System;
using ClimbTogether.Networking;
using DarkMachine.AI;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    [HarmonyPatch(typeof(DEN_Teeth), nameof(DEN_Teeth.Update))]
    internal static class TeethTargets
    {
        private static readonly AccessTools.FieldRef<AIC_Teeth_Chase, bool> HasKilled =
            AccessTools.FieldRefAccess<AIC_Teeth_Chase, bool>("hasKilledPlayer");

        private static bool Prefix(DEN_Teeth __instance)
        {
            if (!Net.Active || __instance == null || __instance.dead) return true;
            var net = EntityNet.Of(__instance);
            if (net != null ? !net.HasAuthority : !Net.IsHost) return true;
            try { return Tick(__instance); }
            catch (Exception e) { CtLog.Debug("[Entities] teeth target: " + e.Message); return true; }
        }

        private static bool Tick(DEN_Teeth teeth)
        {
            if (teeth.GetState("chase") is AIC_Teeth_Chase chase && HasKilled(chase))
            {
                var lp = ENT_Player.playerObject;
                if (lp != null && !lp.dead) return true;
                HasKilled(chase) = false;
                if (teeth.anim != null) teeth.anim.Rebind();
                teeth.sight.ClearMemory();
                teeth.ChangeState("wander");
                CtLog.Info("[Entities] teeth finished the host off and hunts on");
            }

            var cur = AIPlayer.ForTransform(teeth.target);
            if (cur == null && teeth.target != null) return true;
            bool lost = cur == null || !cur.Targetable;
            if (!lost && !Targeting.Due(teeth)) return true;
            Vector3 pos = teeth.transform.position;
            var next = PlayerRegistry.NearestTargetable(pos);
            if (next == null) return false;
            if (next == cur) return true;
            var t = next.TargetObject.transform;
            bool chasing = teeth.GetCurrentState()?.name == "chase";
            if (!lost)
            {
                if (Vector3.Distance(pos, next.Position) > Vector3.Distance(pos, cur.Position) * Targeting.SwitchRatio) return true;
                if (chasing && !Targeting.Sees(teeth.sight, t)) return true;
            }
            teeth.SetTarget(t);
            if (lost) teeth.sight.ClearMemory();
            else if (chasing) teeth.sight.SetTargetAsVisible(t);
            Targeting.Retargets++;
            CtLog.Info($"[Entities] teeth now hunts {next} (was {(cur != null ? cur.ToString() : "nobody")})");
            return true;
        }
    }
}
