using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal static class ItemCosmetics
    {
        public const int MaxId = 64;

        private static readonly AccessTools.FieldRef<Item, bool> IsCosmetic = AccessTools.FieldRefAccess<Item, bool>("isCosmetic");
        private static readonly Dictionary<string, Cosmetic_Item> _byId = new Dictionary<string, Cosmetic_Item>(StringComparer.Ordinal);
        private static readonly HashSet<string> _missing = new HashSet<string>(StringComparer.Ordinal);

        public static string LocalId(Item item)
        {
            if (item == null || string.IsNullOrEmpty(item.prefabName)) return "";
            try
            {
                if (!item.allowCosmetics && !IsCosmetic(item)) return "";
                string id = CL_CosmeticManager.GetActiveItemCosmetic(item.prefabName)?.cosmeticInfo?.id ?? "";
                return id.Length <= MaxId ? id : "";
            }
            catch (Exception e) { CtLog.Debug("[Players] item cosmetic: " + e.Message); return ""; }
        }

        public static Cosmetic_Item Find(string prefab, string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            if (!_byId.TryGetValue(id, out var c) || c == null)
            {
                c = null;
                if (_missing.Contains(id)) return null;
                try
                {
                    var all = CL_CosmeticManager.GetAllLoadedCosmetics();
                    if (all != null)
                        foreach (var o in all)
                            if (o is Cosmetic_Item item && item.cosmeticInfo != null && !string.IsNullOrEmpty(item.cosmeticInfo.id))
                                _byId[item.cosmeticInfo.id] = item;
                }
                catch (Exception e) { CtLog.Debug("[Players] item cosmetic lookup: " + e.Message); }
                if (!_byId.TryGetValue(id, out c) || c == null)
                {
                    _missing.Add(id);
                    CtLog.Info($"[Players] item cosmetic {id} for {prefab} is not installed here; showing the default item");
                    return null;
                }
            }
            string target = c.cosmeticData != null ? c.cosmeticData.itemName : null;
            return string.IsNullOrEmpty(target) || target == prefab ? c : null;
        }

        public static void Apply(Cosmetic_Item c, GameObject inst)
        {
            if (c == null || inst == null || c.swapMesh == null) return;
            var renderer = inst.GetComponentInChildren<MeshRenderer>(true);
            if (renderer == null || !renderer.TryGetComponent<MeshFilter>(out var filter)) return;
            filter.sharedMesh = c.swapMesh;
            if (c.swapMaterial == null) return;
            var mats = renderer.sharedMaterials;
            if (mats.Length == 0) mats = new Material[1];
            mats[0] = c.swapMaterial;
            renderer.sharedMaterials = mats;
        }
    }
}
