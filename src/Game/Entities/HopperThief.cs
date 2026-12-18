using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    [NetMessage(MsgIds.EntitiesBase + 47, HostOnly = true)]
    public struct ThiefAttachMsg : INetMessage
    {
        public NetId Id;
        public void Write(BitWriter w) { w.WriteNetId(Id); }
        public void Read(BitReader r) { Id = r.ReadNetId(); }
    }

    public static class HopperThief
    {
        public static int AttachesSent, AttachesApplied, AttachesDropped;

        private static readonly Dictionary<NetId, float> _pending = new Dictionary<NetId, float>();
        private static readonly List<NetId> _done = new List<NetId>();

        internal static void Init() => Net.On<ThiefAttachMsg>(OnAttachMsg);

        internal static void Clear() => _pending.Clear();

        public static bool IsLiveThief(GameObject go)
        {
            var t = go != null ? go.GetComponent<DEN_Hopper_Thief>() : null;
            return t != null && !t.dead && !InBag(t);
        }

        internal static bool InBag(DEN_Hopper_Thief t)
        {
            var io = t != null ? t.GetComponent<Item_Object>() : null;
            return io != null && io.itemData != null && io.itemData.inventory != null;
        }

        internal static void HostLeapHit(DEN_Hopper_Thief thief, GameEntity victim)
        {
            if (!Net.IsHost || thief == null || thief.dead || InBag(thief)) return;
            var net = EntityNet.Of(thief);
            if (net == null || !net.HasAuthority || !net.IsRegistered) return;
            var p = AIPlayer.ForEntity(victim);
            if (p == null || p.IsLocal || !p.Alive) return;
            AttachesSent++;
            CtLog.Info($"[Entities] woolly hopper {net.Id} leapt into #{p.Peer}'s bag");
            Replicator.SetAuthority(net.Id, p.Peer);
            Net.Send(new ThiefAttachMsg { Id = net.Id }, Target.ToPeer(p.Peer), Delivery.Reliable);
        }

        internal static void AfterLocalAttach(DEN_Hopper_Thief thief, GameEntity victim)
        {
            if (!Net.Active || Net.Suppressed || thief == null || victim == null || victim != ENT_Player.GetPlayer() || !InBag(thief)) return;
            EntityPickups.OnLocalPickup(thief.GetComponent<Item_Object>());
        }

        private static void OnAttachMsg(ThiefAttachMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost || Net.IsHost) return;
            _pending[m.Id] = Time.time + 3f;
        }

        internal static void Tick()
        {
            if (_pending.Count == 0) return;
            _done.Clear();
            foreach (var kv in _pending)
            {
                if (Time.time > kv.Value) { _done.Add(kv.Key); AttachesDropped++; continue; }
                var net = EntityNet.Resolve(kv.Key);
                if (net == null || !net.HasAuthority) continue;
                _done.Add(kv.Key);
                Apply(net);
            }
            foreach (var id in _done) _pending.Remove(id);
        }

        private static void Apply(EntityNet net)
        {
            var thief = net.Entity as DEN_Hopper_Thief;
            var lp = ENT_Player.GetPlayer();
            if (thief == null || thief.dead || lp == null || lp.dead) { Replicator.ReleaseAuthority(net.Id); AttachesDropped++; return; }
            if (InBag(thief)) return;
            try
            {
                using (Net.Suppress()) thief.Attach(lp);
                if (!InBag(thief)) { Replicator.ReleaseAuthority(net.Id); AttachesDropped++; return; }
                AttachesApplied++;
                CtLog.Info($"[Entities] woolly hopper {net.Id} is in our bag now");
                EntityPickups.OnLocalPickup(thief.GetComponent<Item_Object>());
            }
            catch (Exception e)
            {
                AttachesDropped++;
                CtLog.Warn("[Entities] woolly hopper attach failed: " + e.Message);
                Replicator.ReleaseAuthority(net.Id);
            }
        }

        public static string Describe() => $"woolly hoppers sent {AttachesSent} applied {AttachesApplied} dropped {AttachesDropped} pending {_pending.Count}";
    }

    [HarmonyPatch]
    internal static class HopperThiefPatches
    {
        [HarmonyPatch(typeof(DEN_Hopper_Thief), nameof(DEN_Hopper_Thief.OnLeapHit))]
        [HarmonyPostfix]
        private static void LeapHitPostfix(DEN_Hopper_Thief __instance, GameEntity __1) => HopperThief.HostLeapHit(__instance, __1);

        [HarmonyPatch(typeof(DEN_Hopper_Thief), nameof(DEN_Hopper_Thief.Attach))]
        [HarmonyPostfix]
        private static void AttachPostfix(DEN_Hopper_Thief __instance, GameEntity gameEntity) => HopperThief.AfterLocalAttach(__instance, gameEntity);
    }
}
