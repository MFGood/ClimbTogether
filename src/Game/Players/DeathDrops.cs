using System;
using System.Collections.Generic;
using ClimbTogether.Game.Economy.CoopPerks;
using ClimbTogether.Game.Interact;
using ClimbTogether.Game.World;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal static class DeathDrops
    {
        public static readonly RunSetting Setting = new RunSetting("ct_death_drops", "Drop items on death",
            "Dead players leave their ordinary items behind.",
            ConfigKeys.Rules, "DropItemsOnDeath",
            "Players drop their ordinary items where they die. Artifacts, trinkets, the hammer and items in the Entangled Pouch are kept. The host's setting decides for the run; it can also be switched in the run settings before a run starts.");

        private static readonly string[] KeptTags = { "savewithdisk", "artifact", "trinket", "hammer" };
        private const float SpreadRadius = 0.4f, WallGap = 0.15f, SpreadSpeed = 1.2f, GoldenAngle = 137.5f;

        internal static int DropAll(ENT_Player p, string type)
        {
            RecoveryLocker.ForgetDropped();
            var inv = Inventory.instance;
            if (inv == null || type == Rejoin.DeathType || !Setting.Enabled || p.HasPerk("Perk_AnomalousBonds")) return 0;
            var names = new List<string>();
            Vector3 origin = p.transform.position;
            try
            {
                foreach (var item in new HashSet<Item>(inv.GetItems()))
                {
                    if (!IsLostOnDeath(item)) continue;
                    try
                    {
                        RecoveryLocker.NoteDropped(item);
                        Drop(inv, item, origin, names.Count);
                        names.Add(item.prefabName);
                        ItemSounds.DropsMuted = true;
                    }
                    catch (Exception e) { CtLog.Warn($"[Players] death drop of {item.prefabName}: {e.Message}"); }
                }
            }
            finally { ItemSounds.DropsMuted = false; }
            CtLog.Info($"[Players] dropped {names.Count} item(s) on death: {string.Join(", ", names)}");
            return names.Count;
        }

        private static bool IsLostOnDeath(Item item)
        {
            if (item == null || item.hasBeenDestroyed) return false;
            var entangled = PerkModule_EntangledPouch.Local;
            if (entangled != null && entangled.IsMirror(item)) return false;
            foreach (var tag in KeptTags) if (item.HasTag(tag)) return false;
            return true;
        }

        private static void Drop(Inventory inv, Item item, Vector3 origin, int index)
        {
            var dir = Quaternion.Euler(0f, index * GoldenAngle, 0f) * Vector3.forward;
            float reach = SpreadRadius;
            if (Physics.Raycast(origin, dir, out var wall, SpreadRadius + WallGap, LayerMask.GetMask("Default", "World"), QueryTriggerInteraction.Ignore))
                reach = Mathf.Max(0f, wall.distance - WallGap);
            inv.DropItemIntoWorld(item, origin + dir * reach);
            var body = item.GetDropObject().GetComponent<Rigidbody>();
            if (body == null || body.isKinematic) return;
            var vanillaThrow = Camera.main.transform.forward * (item.dropVel + 2f);
            body.AddForce(dir * SpreadSpeed - vanillaThrow, ForceMode.VelocityChange);
        }
    }
}
