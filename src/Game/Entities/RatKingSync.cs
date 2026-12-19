using System;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    public static class RatKingSync
    {
        public const byte Slam = 1, Spinup = 2;

        private static readonly AccessTools.FieldRef<DEN_RatKing, float> LastSpinup = AccessTools.FieldRefAccess<DEN_RatKing, float>("lastSpinupTime");

        public static int Sent, Applied;

        public static void Init() => Net.On<RatKingFxMsg>(OnFx);

        internal static float SpinupStamp(DEN_RatKing rk) => rk != null ? LastSpinup(rk) : 0f;

        internal static void Share(DEN_RatKing rk, byte kind)
        {
            if (!Net.IsHost || rk == null || Net.Suppressed) return;
            if (!StaticIds.TryGet(rk.transform, out var id) || id.IsNone)
            {
                var n = EntityNet.Of(rk);
                if (n == null || !n.IsRegistered) return;
                id = n.Id;
            }
            Net.Send(new RatKingFxMsg { Id = id, Kind = kind }, Target.Others, Delivery.Reliable);
            Sent++;
            CtLog.Info($"[Entities] rat king {(kind == Slam ? "slam" : "spin-up")} on the host: shared");
        }

        private static void OnFx(RatKingFxMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost || ctx.IsLocal || Net.IsHost || (m.Kind != Slam && m.Kind != Spinup)) return;
            DEN_RatKing rk = null;
            if (StaticIds.TryResolve(m.Id, out var t) && t != null) rk = t.GetComponent<DEN_RatKing>();
            if (rk == null) { var n = EntityNet.Resolve(m.Id); rk = n != null ? n.Entity as DEN_RatKing : null; }
            if (rk == null) return;
            Applied++;
            try
            {
                using (Net.Suppress())
                {
                    if (m.Kind == Slam)
                    {
                        if (rk.particleSlam != null) rk.particleSlam.Play();
                        CL_CameraControl.ShakeAtPosition(rk.transform.position, rk.collideShakeAmount * rk.minimumSlamVelocity * 2f, 30f);
                        rk.slamEvent?.Invoke();
                    }
                    else
                    {
                        rk.clipHandler?.PlaySound("denizen:chase-spinup");
                        rk.spinupEvent?.Invoke();
                    }
                }
                CtLog.Info($"[Entities] rat king {(m.Kind == Slam ? "slam" : "spin-up")} from the host applied");
            }
            catch (Exception e) { CtLog.Warn("[Entities] rat king fx: " + e.Message); }
        }
    }

    [NetMessage(MsgIds.EntitiesBase + 46, HostOnly = true, RateLimit = 30)]
    public struct RatKingFxMsg : INetMessage
    {
        public NetId Id;
        public byte Kind;
        public void Write(BitWriter w) { w.WriteNetId(Id); w.WriteByte(Kind); }
        public void Read(BitReader r) { Id = r.ReadNetId(); Kind = r.ReadByte(); }
    }

    [HarmonyPatch(typeof(DEN_RatKing), "OnCollisionEnter")]
    internal static class RatKingSlamPatch
    {
        private static void Postfix(DEN_RatKing __instance, Collision collision)
        {
            if (!Net.IsHost || collision == null || EntityNet.IsPuppet(__instance)) return;
            if (collision.impulse.magnitude > __instance.minimumSlamVelocity) RatKingSync.Share(__instance, RatKingSync.Slam);
        }
    }

    [HarmonyPatch(typeof(DEN_RatKing), nameof(DEN_RatKing.Movement))]
    internal static class RatKingSpinupPatch
    {
        private static void Prefix(DEN_RatKing __instance, out float __state) => __state = RatKingSync.SpinupStamp(__instance);

        private static void Postfix(DEN_RatKing __instance, float __state)
        {
            if (!Net.IsHost || EntityNet.IsPuppet(__instance)) return;
            if (RatKingSync.SpinupStamp(__instance) != __state) RatKingSync.Share(__instance, RatKingSync.Spinup);
        }
    }
}
