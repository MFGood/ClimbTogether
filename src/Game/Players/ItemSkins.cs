using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal static class ItemSkins
    {
        private const string DataKey = "ctskin";
        private const string NoSkin = "default";

        private static readonly HashSet<string> _missingLogged = new HashSet<string>();

        internal static Item Initializing;

        public static string IdOf(Item item)
        {
            var hand = item.GetHandItem();
            if (hand == null) return "";
            string kept = KeptId(item);
            if (kept.Length > 0) return kept == NoSkin ? "" : kept;
            return ShownId(hand, item.prefabName);
        }

        public static Cosmetic_Item Find(string id, string prefab)
        {
            if (string.IsNullOrEmpty(id) || id == NoSkin) return null;
            Cosmetic_Item skin = null;
            try { skin = CL_AssetManager.GetCosmeticItemAsset(id); }
            catch (Exception e) { CtLog.Debug("[Players] item skin lookup: " + e.Message); }
            if (Fits(skin, prefab)) return skin;
            if (_missingLogged.Add(id)) CtLog.Warn($"[Players] item skin {id} for {prefab} is not available here, showing the default model");
            return null;
        }

        public static void Keep(Item item)
        {
            if (!Net.Active || item == null || item.hasBeenDestroyed || !HasSkins(item.prefabName) || KeptId(item).Length > 0) return;
            string id = item.GetHandItem() != null ? ShownId(item.GetHandItem(), item.prefabName) : CL_CosmeticManager.GetActiveItemCosmetic(item.prefabName)?.cosmeticInfo.id;
            if (string.IsNullOrEmpty(id)) id = NoSkin;
            item.SetFirstDataStringsofType(DataKey, id);
            var model = item.GetDropObject(false);
            if (model != null) ResetModel(model.gameObject, item.prefabName, Find(id, item.prefabName));
        }

        public static void OverrideActive(string prefab, ref Cosmetic_Item skin)
        {
            if (Initializing == null || Initializing.prefabName != prefab) return;
            string kept = KeptId(Initializing);
            if (kept.Length > 0) skin = Find(kept, prefab);
        }

        public static string PoseName(Cosmetic_Item skin, string prefab)
        {
            if (skin == null) return prefab;
            if (HeldItemPoses.TryGetEntry(skin.cosmeticInfo.id, out _)) return skin.cosmeticInfo.id;
            var model = skin.swapItem;
            if (model == null) return prefab;
            string own = model.itemData?.prefabName;
            if (HeldItemPoses.TryGetEntry(own, out _)) return own;
            return HeldItemPoses.TryGetEntry(model.name, out _) ? model.name : prefab;
        }

        public static void SwapModel(GameObject model, Cosmetic_Item skin)
        {
            if (skin == null || skin.swapItem != null || skin.swapMesh == null || !ModelParts(model, out var renderer, out var filter)) return;
            filter.sharedMesh = skin.swapMesh;
            if (skin.swapMaterial != null) renderer.sharedMaterial = skin.swapMaterial;
        }

        private static void ResetModel(GameObject model, string prefab, Cosmetic_Item skin)
        {
            if (skin != null && skin.swapItem != null) return;
            var asset = CL_AssetManager.GetItemObjectPrefab(prefab);
            if (asset == null || !ModelParts(asset.gameObject, out var baseRenderer, out var baseFilter) || !ModelParts(model, out var renderer, out var filter)) return;
            filter.sharedMesh = baseFilter.sharedMesh;
            renderer.sharedMaterial = baseRenderer.sharedMaterial;
            SwapModel(model, skin);
        }

        private static bool ModelParts(GameObject model, out MeshRenderer renderer, out MeshFilter filter)
        {
            renderer = model.GetComponentInChildren<MeshRenderer>(true);
            filter = renderer != null ? renderer.GetComponent<MeshFilter>() : null;
            return filter != null;
        }

        private static string KeptId(Item item) =>
            item.data == null || item.data.Count == 0 ? "" : item.GetFirstDataStringByType(DataKey, true).ToString();

        private static string ShownId(HandItem hand, string prefab)
        {
            var skins = hand.itemCosmetics;
            if (skins == null) return "";
            for (int i = skins.Count - 1; i >= 0; i--)
                if (Fits(skins[i], prefab)) return skins[i].cosmeticInfo.id ?? "";
            return "";
        }

        private static bool HasSkins(string prefab)
        {
            foreach (var c in CL_CosmeticManager.GetAllLoadedCosmetics())
                if (c is Cosmetic_Item skin && Fits(skin, prefab)) return true;
            return false;
        }

        private static bool Fits(Cosmetic_Item skin, string prefab) =>
            skin != null && skin.cosmeticInfo != null && skin.cosmeticData != null && skin.cosmeticData.itemName == prefab;
    }

    [HarmonyPatch(typeof(CL_CosmeticManager), nameof(CL_CosmeticManager.GetActiveItemCosmetic))]
    internal static class Patch_CL_CosmeticManager_GetActiveItemCosmetic_KeptSkin
    {
        private static void Postfix(string itemid, ref Cosmetic_Item __result)
        {
            try { ItemSkins.OverrideActive(itemid, ref __result); } catch (Exception e) { CtLog.Error("[Players] kept item skin", e); }
        }
    }

    [HarmonyPatch(typeof(Item), nameof(Item.Initialize))]
    internal static class Patch_Item_Initialize_KeptSkin
    {
        private static void Prefix(Item __instance, out Item __state) { __state = ItemSkins.Initializing; ItemSkins.Initializing = __instance; }
        private static void Finalizer(Item __state) { ItemSkins.Initializing = __state; }
    }

    [HarmonyPatch(typeof(HandItem), nameof(HandItem.Initialize))]
    internal static class Patch_HandItem_Initialize_KeptSkin
    {
        private static void Prefix(Item i, out Item __state) { __state = ItemSkins.Initializing; ItemSkins.Initializing = i; }
        private static void Finalizer(Item __state) { ItemSkins.Initializing = __state; }
    }

    [HarmonyPatch(typeof(Inventory), nameof(Inventory.DropItemIntoWorld))]
    internal static class Patch_Inventory_DropItemIntoWorld_KeepSkin
    {
        private static void Prefix(Inventory __instance, Item item)
        {
            if (__instance != Inventory.instance) return;
            try { ItemSkins.Keep(item); } catch (Exception e) { CtLog.Error("[Players] keep item skin", e); }
        }
    }
}
