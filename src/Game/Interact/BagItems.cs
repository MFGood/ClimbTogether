using System;
using System.Reflection;
using HarmonyLib;

namespace ClimbTogether.Game.Interact
{
    internal static class BagItems
    {
        private static readonly MethodInfo ClearItemFromInventory = AccessTools.Method(typeof(Inventory), "ClearItemFromInventory");

        internal static void TakeOut(Inventory inv, Item item, bool keepObject)
        {
            bool inHand = false;
            foreach (var h in inv.itemHands) if (h != null && h.currentItem == item) inHand = true;
            if (inHand) inv.ClearItemFromHand(item);
            else if (keepObject) RemoveKeepingObject(inv, item);
            else ClearItemFromInventory?.Invoke(inv, new object[] { item });
            inv.bagItems.Remove(item);
        }

        private static void RemoveKeepingObject(Inventory inv, Item item)
        {
            foreach (var pouch in inv.GetAllPouches())
                if (pouch?.pouchItems != null && pouch.pouchItems.Contains(item)) pouch.RemoveItemFromPouch(item);
            inv.bagItems.Remove(item);
            try { inv.CalculateEncumberance(); } catch (Exception e) { CtLog.Warn("[Items] bag weight: " + e.Message); }
        }
    }
}
