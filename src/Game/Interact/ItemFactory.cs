using System;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    internal static class ItemFactory
    {
        internal static Item Create(string prefab, string json)
        {
            var asset = string.IsNullOrEmpty(prefab) ? null : CL_AssetManager.GetItemObjectPrefab(prefab);
            if (asset == null || asset.itemData == null) { CtLog.Warn("[Items] unknown item " + prefab); return null; }
            Item clone = null;
            if (!string.IsNullOrEmpty(json))
            {
                try
                {
                    var parsed = JsonUtility.FromJson<Item>(json);
                    if (parsed != null)
                    {
                        clone = parsed.GetClone();
                        clone.CopyNonDataFromItemAsset(asset.itemData);
                    }
                }
                catch (Exception e) { CtLog.Debug("[Items] item data: " + e.Message); clone = null; }
            }
            if (clone == null) clone = asset.itemData.GetClone();
            if (string.IsNullOrEmpty(clone.prefabName)) clone.prefabName = prefab;
            return clone;
        }
    }
}
