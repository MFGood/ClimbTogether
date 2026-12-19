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

    [NetMessage(MsgIds.EntitiesBase + 49, RateLimit = 10)]
    public struct ThiefLeapMsg : INetMessage
    {
        public NetId Id; public byte Victim;
        public void Write(BitWriter w) { w.WriteNetId(Id); w.WriteByte(Victim); }
        public void Read(BitReader r) { Id = r.ReadNetId(); Victim = r.ReadByte(); }
    }

    public static class HopperThief
    {
        public static int AttachesSent, AttachesApplied, AttachesDropped, LeapsForwarded, Landed;

        private static readonly Dictionary<NetId, float> _pending = new Dictionary<NetId, float>();
        private static readonly List<NetId> _done = new List<NetId>();

        internal static void Init()
        {
            Net.On<ThiefAttachMsg>(OnAttachMsg);
            Net.On<ThiefLeapMsg>(OnLeapMsg);
        }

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

        internal static void LeapHit(DEN_Hopper_Thief thief, GameEntity victim)
        {
            if (!Net.Active || Net.Suppressed || thief == null || thief.dead || InBag(thief)) return;
            var net = EntityNet.Of(thief);
            if (net == null || !net.IsWired || net.WireAuthority != Net.LocalPeer) return;
            var p = AIPlayer.ForEntity(victim);
            if (p == null || p.IsLocal || !p.Alive) return;
            if (Net.IsHost) { HandOver(net, p.Peer); return; }
            LeapsForwarded++;
            CtLog.Info($"[Entities] woolly hopper {net.WireId} leapt at #{p.Peer}: asking the host to hand it over");
            Net.Send(new ThiefLeapMsg { Id = net.WireId, Victim = p.Peer }, Target.Host, Delivery.Reliable);
        }

        private static void OnLeapMsg(ThiefLeapMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            var net = EntityNet.Resolve(m.Id);
            if (net == null || !net.IsWired || net.WireAuthority != ctx.Sender || !(net.Entity is DEN_Hopper_Thief t) || t.dead) return;
            var p = PlayerRegistry.Get(m.Victim);
            if (p == null || !p.Alive) return;
            HandOver(net, p.Peer);
        }

        private static void HandOver(EntityNet net, byte peer)
        {
            var id = net.WireId;
            AttachesSent++;
            CtLog.Info($"[Entities] woolly hopper {id} leapt into #{peer}'s bag");
            Replicator.SetAuthority(id, peer);
            if (peer == Net.LocalPeer) _pending[id] = Time.time + 3f;
            else Net.Send(new ThiefAttachMsg { Id = id }, Target.ToPeer(peer), Delivery.Reliable);
        }

        internal static bool BeforeLocalAttach(DEN_Hopper_Thief thief, GameEntity victim)
        {
            if (!Net.Active || Net.Suppressed || thief == null || victim == null || victim != ENT_Player.GetPlayer() || InBag(thief)) return true;
            return Claim(thief);
        }

        private static bool Claim(DEN_Hopper_Thief thief)
        {
            var io = thief.GetComponent<Item_Object>();
            return io == null || io.itemData == null || Interact.Items.BeforeAddToHand(Inventory.instance, io.itemData);
        }

        internal static void AnnounceLanded(GameObject go)
        {
            if (!Net.Active || go == null || !EntitySpawns.Route(go)) return;
            Landed++;
            CtLog.Info($"[Entities] woolly hopper {go.name} landed here: shared as {EntityNet.Of(go.GetComponent<GameEntity>())?.Id}");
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
            var id = net.WireId;
            if (thief == null || thief.dead || lp == null || lp.dead) { Replicator.ReleaseAuthority(id); AttachesDropped++; return; }
            if (InBag(thief)) return;
            try
            {
                if (!Claim(thief)) { Replicator.ReleaseAuthority(id); AttachesDropped++; return; }
                using (Net.Suppress()) thief.Attach(lp);
                if (!InBag(thief)) { Replicator.ReleaseAuthority(id); AttachesDropped++; return; }
                AttachesApplied++;
                CtLog.Info($"[Entities] woolly hopper {id} is in our bag now");
            }
            catch (Exception e)
            {
                AttachesDropped++;
                CtLog.Warn("[Entities] woolly hopper attach failed: " + e.Message);
                Replicator.ReleaseAuthority(id);
            }
        }

        public static string Describe() => $"woolly hoppers sent {AttachesSent} applied {AttachesApplied} dropped {AttachesDropped} forwarded {LeapsForwarded} landed {Landed} pending {_pending.Count}";
    }

    [HarmonyPatch]
    internal static class HopperThiefPatches
    {
        [HarmonyPatch(typeof(DEN_Hopper_Thief), nameof(DEN_Hopper_Thief.OnLeapHit))]
        [HarmonyPostfix]
        private static void LeapHitPostfix(DEN_Hopper_Thief __instance, GameEntity __1) => HopperThief.LeapHit(__instance, __1);

        [HarmonyPatch(typeof(DEN_Hopper_Thief), nameof(DEN_Hopper_Thief.Attach))]
        [HarmonyPrefix]
        private static bool AttachPrefix(DEN_Hopper_Thief __instance, GameEntity gameEntity) => HopperThief.BeforeLocalAttach(__instance, gameEntity);
    }
}
