using System;
using System.Collections;
using System.Reflection;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    [NetMessage(MsgIds.InteractBase + 65, HostOnly = true, RateLimit = 60)]
    public struct LightningStrikeMsg : INetMessage
    {
        public NetId Id;
        public void Write(BitWriter w) => w.WriteNetId(Id);
        public void Read(BitReader r) => Id = r.ReadNetId();
    }

    public static class Lightning
    {
        private static readonly AccessTools.FieldRef<ENV_LightningDischarge, float> Wait = AccessTools.FieldRefAccess<ENV_LightningDischarge, float>("strikeWaitTime");
        private static readonly MethodInfo DischargeMethod = AccessTools.Method(typeof(ENV_LightningDischarge), "Discharge");

        public static int Sent, Applied, Skipped;

        public static void Init() => Net.On<LightningStrikeMsg>(OnStrike);

        private static bool Synced(ENV_LightningDischarge d, out NetId id)
        {
            id = NetId.None;
            return Net.Active && d != null && StaticIds.TryGet(d.transform, out id) && id.IsStatic;
        }

        internal static bool BeforeUpdate(ENV_LightningDischarge d, out bool striking)
        {
            striking = false;
            if (!Net.Active) return true;
            if (Net.IsClient) return !Synced(d, out _);
            striking = Wait(d) <= 0f;
            return true;
        }

        internal static void AfterUpdate(ENV_LightningDischarge d, bool striking)
        {
            if (!striking || !Net.IsHost || !Synced(d, out var id)) return;
            Net.Send(new LightningStrikeMsg { Id = id }, Target.Others, Delivery.Reliable);
            Sent++;
        }

        private static void OnStrike(LightningStrikeMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost || ctx.IsLocal || Net.IsHost) return;
            if (!StaticIds.TryResolve(m.Id, out var t) || t == null) { Skipped++; return; }
            var d = t.GetComponent<ENV_LightningDischarge>();
            if (d == null || !d.isActiveAndEnabled || DischargeMethod == null) { Skipped++; return; }
            try
            {
                d.StartCoroutine((IEnumerator)DischargeMethod.Invoke(d, null));
                Applied++;
            }
            catch (Exception e) { CtLog.Warn("[Interact] lightning strike: " + e.Message); }
        }

        internal static bool DamageCheck(ENV_LightningDischarge d)
        {
            if (!Net.Active) return true;
            var hits = Physics.OverlapCapsule(d.dischargeRoot.transform.position, d.endTransform.position, d.damageRadius, d.damageMask);
            foreach (var c in hits)
            {
                if (c == null || !ObjectTagger.TagCheck(c.gameObject, "Damageable")) continue;
                if (c.GetComponentInParent<RemotePlayerProxy>() != null) continue;
                c.GetComponent<Damageable>()?.Damage(Damageable.DamageInfo.CreateDamageInfo(d.hitDamage, "lightning"));
            }
            return false;
        }

        public static string Describe() => $"lightning sent {Sent} applied {Applied} skipped {Skipped}";
    }

    [HarmonyPatch(typeof(ENV_LightningDischarge), "Update")]
    internal static class Patch_ENV_LightningDischarge_Update
    {
        private static bool Prefix(ENV_LightningDischarge __instance, out bool __state) => Lightning.BeforeUpdate(__instance, out __state);
        private static void Postfix(ENV_LightningDischarge __instance, bool __state) => Lightning.AfterUpdate(__instance, __state);
    }

    [HarmonyPatch(typeof(ENV_LightningDischarge), "DamageCheck")]
    internal static class Patch_ENV_LightningDischarge_DamageCheck
    {
        private static bool Prefix(ENV_LightningDischarge __instance) => Lightning.DamageCheck(__instance);
    }
}
