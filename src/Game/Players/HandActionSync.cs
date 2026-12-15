using System;
using ClimbTogether.Networking;
using HarmonyLib;

namespace ClimbTogether.Game.Players
{
    public enum HandAction : byte { ReloadStart = 0, ReloadEnd = 1, Swing = 2, SwingCharged = 3, Fire = 4 }

    [NetMessage(MsgIds.PlayersBase + 56, RateLimit = 20)]
    public struct HandActionMsg : INetMessage
    {
        public byte Hand;
        public HandAction Action;

        public void Write(BitWriter w) { w.WriteBits(Hand, 1); w.WriteBits((uint)Action, 3); }
        public void Read(BitReader r) { Hand = (byte)r.ReadBits(1); Action = (HandAction)r.ReadBits(3); }
    }

    internal static class HandActionSync
    {
        internal static void AfterLocal(HandItem item, HandAction action)
        {
            if (!Net.Active || Net.Suppressed || item == null) return;
            var hands = Inventory.instance?.itemHands;
            if (hands == null) return;
            for (int i = 0; i < hands.Length && i < 2; i++)
            {
                if (hands[i]?.currentItem?.GetHandItem() != item) continue;
                Net.Send(new HandActionMsg { Hand = (byte)i, Action = action }, Target.Others, Delivery.Reliable);
                return;
            }
        }

        public static void OnAction(HandActionMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || !RemotePlayers.All.TryGetValue(ctx.Sender, out var rp) || rp.Avatar == null) return;
            switch (m.Action)
            {
                case HandAction.ReloadStart: rp.Avatar.Reload(m.Hand, true); break;
                case HandAction.ReloadEnd: rp.Avatar.Reload(m.Hand, false); break;
                case HandAction.Swing: rp.Avatar.Swing(m.Hand, false); break;
                case HandAction.SwingCharged: rp.Avatar.Swing(m.Hand, true); break;
                case HandAction.Fire: rp.Avatar.Fire(m.Hand); break;
            }
        }
    }

    [HarmonyPatch]
    internal static class HandActionPatches
    {
        [HarmonyPatch(typeof(HandItem_Shoot), nameof(HandItem_Shoot.StartReload))]
        [HarmonyPostfix]
        private static void ReloadStartPostfix(HandItem_Shoot __instance) => Send(__instance, HandAction.ReloadStart);

        [HarmonyPatch(typeof(HandItem_Shoot), nameof(HandItem_Shoot.FinishReload))]
        [HarmonyPostfix]
        private static void ReloadEndPostfix(HandItem_Shoot __instance) => Send(__instance, HandAction.ReloadEnd);

        [HarmonyPatch(typeof(HandItem_Shoot), nameof(HandItem_Shoot.Shoot))]
        [HarmonyPrefix]
        private static void ShootPrefix(HandItem_Shoot __instance, int ___lastShotFrame)
        {
            if (UnityEngine.Time.frameCount - ___lastShotFrame > 2) Send(__instance, HandAction.Fire);
        }

        [HarmonyPatch(typeof(HandItem_Melee), nameof(HandItem_Melee.StartUse))]
        [HarmonyPostfix]
        private static void SwingPostfix(HandItem_Melee __instance, bool charged) => Send(__instance, charged ? HandAction.SwingCharged : HandAction.Swing);

        private static void Send(HandItem item, HandAction action)
        {
            try { HandActionSync.AfterLocal(item, action); } catch (Exception e) { CtLog.Debug("[Players] hand action send: " + e.Message); }
        }
    }
}
