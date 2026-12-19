using System;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    internal static class EquipmentLockers
    {
        public const string FlagPrefix = "equiplocker-";
        public const string Tag = "inLocker";

        internal static int Stashing;
        public static int Stashed, Withheld;

        public static bool IsLockerFlag(string name) => name != null && name.StartsWith(FlagPrefix, StringComparison.Ordinal);

        internal static bool IsStash(UT_ItemInteractor ii)
        {
            var ev = ii != null ? ii.interactEvent : null;
            if (ev == null) return false;
            for (int i = 0; i < ev.GetPersistentEventCount(); i++)
                if (ev.GetPersistentTarget(i) is ENV_EquipmentLocker) return true;
            return false;
        }

        internal static bool InLocker(GameObject go)
        {
            var io = go != null ? go.GetComponent<Item_Object>() : null;
            var tags = io != null && io.itemData != null ? io.itemData.itemTags : null;
            return tags != null && tags.Contains(Tag);
        }

        internal static bool KeepLocal(Item item, GameObject drop)
        {
            if (Stashing == 0 && !InLocker(drop)) return false;
            Stashed++;
            CtLog.Info($"[Lockers] {item?.prefabName ?? drop?.name} went into this player's equipment locker: kept local");
            return true;
        }

        internal static bool SkipAdopt(GameObject go)
        {
            if (!InLocker(go)) return false;
            Withheld++;
            return true;
        }

        public static string Describe() => $"lockers stashed {Stashed} withheld {Withheld}";
    }

    [HarmonyPatch(typeof(UT_ItemInteractor), nameof(UT_ItemInteractor.Interact), new[] { typeof(Clickable.InteractionInfo) })]
    internal static class EquipmentLockers_Stash
    {
        private static void Prefix(UT_ItemInteractor __instance, out bool __state)
        {
            __state = Net.Active && EquipmentLockers.IsStash(__instance);
            if (__state) EquipmentLockers.Stashing++;
        }

        private static Exception Finalizer(bool __state, Exception __exception)
        {
            if (__state && EquipmentLockers.Stashing > 0) EquipmentLockers.Stashing--;
            return __exception;
        }
    }
}
