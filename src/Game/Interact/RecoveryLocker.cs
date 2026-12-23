using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    [NetMessage(MsgIds.InteractBase + 66, RateLimit = 10)]
    public struct RecoveryPoolMsg : INetMessage
    {
        public string Json;
        public bool Bought;
        public NetId Locker;

        public void Write(BitWriter w)
        {
            w.WriteJson(Json);
            w.WriteBool(Bought);
            if (Bought) w.WriteNetId(Locker);
        }

        public void Read(BitReader r)
        {
            Json = r.ReadJson(RecoveryLocker.MaxJson);
            Bought = r.ReadBool();
            if (Bought) Locker = r.ReadNetId();
        }
    }

    public static class RecoveryLocker
    {
        public const string FlagPrefix = "lostandfound-";
        public const int MaxJson = 48 * 1024;
        private const int MaxItems = 64;

        public static int Recorded, Merged, Received, Bought;

        private static readonly AccessTools.FieldRef<ENV_ItemRecoverer, bool> HasPurchased = AccessTools.FieldRefAccess<ENV_ItemRecoverer, bool>("hasPurchased");

        private static readonly List<(Item item, SaveableInfo info)> _dropped = new List<(Item, SaveableInfo)>();
        private static bool _allowSave;
        private static string _pendingJson;
        private static NetId? _pendingBought;

        internal static void Init()
        {
            Net.On<RecoveryPoolMsg>(OnPool);
            JoinSync.Register("recovery", 60, WriteJoin, ReadJoin);
        }

        internal static void Reset() { _pendingJson = null; _pendingBought = null; _allowSave = false; _dropped.Clear(); }

        public static bool IsPoolFlag(string name) => name != null && name.StartsWith(FlagPrefix, StringComparison.Ordinal);

        internal static bool BlockSave() => Net.Active && !_allowSave;

        private static string FlagName()
        {
            var gm = CL_GameManager.GetBaseGamemode();
            return gm != null ? FlagPrefix + gm.GetGamemodeName() : null;
        }

        private static bool Ready => CL_GameManager.gMan != null && (Net.IsHost || World.RunLifecycle.ClientStarted);

        private static string ReadPool()
        {
            string name = FlagName();
            if (name == null || CL_GameManager.gMan == null) return "";
            return CL_GameManager.GetGameFlag(name)?.data ?? "";
        }

        private static void WritePool(string json)
        {
            string name = FlagName();
            if (name == null) return;
            using (Net.Suppress())
            {
                var f = CL_GameManager.GetOrCreateGameFlag(name);
                if (f != null) f.data = json ?? "";
            }
        }

        private static ENV_ItemRecoverer.ItemRecoveryPool Parse(string json)
        {
            if (string.IsNullOrEmpty(json)) return new ENV_ItemRecoverer.ItemRecoveryPool();
            try
            {
                var pool = JsonUtility.FromJson<ENV_ItemRecoverer.ItemRecoveryPool>(json);
                if (pool == null) return null;
                if (pool.itemData == null) pool.itemData = new List<SaveableInfo>();
                pool.itemData.RemoveAll(i => i == null || string.IsNullOrEmpty(i.id));
                return pool;
            }
            catch { return null; }
        }

        internal static void ForgetDropped() => _dropped.Clear();

        internal static void NoteDropped(Item item)
        {
            if (!item.HasTag("blockrecover")) _dropped.Add((item, item.GetSaveInfo()));
        }

        internal static void ForgetPickedUp(Item item) => _dropped.RemoveAll(d => d.item == item);

        private static void AddDropped(ENV_ItemRecoverer.ItemRecoveryPool pool)
        {
            foreach (var d in _dropped)
                if (!pool.itemData.Exists(i => i.id == d.info.id)) pool.itemData.Add(d.info);
            _dropped.Clear();
        }

        internal static void RecordBeforeWipe(ENT_Player p, bool bonds)
        {
            if (!Net.Active || p == null || bonds || CL_GameManager.gMan == null) return;
            var before = Parse(ReadPool()) ?? new ENV_ItemRecoverer.ItemRecoveryPool();
            var known = new HashSet<string>();
            foreach (var i in before.itemData) known.Add(i.id);
            _allowSave = true;
            try { p.SaveInventoryToRecoveryPool(); }
            catch (Exception e) { CtLog.Warn("[Recovery] record lost items: " + e.Message); return; }
            finally { _allowSave = false; }
            var after = Parse(ReadPool());
            if (after == null) return;
            DropEntangledMirrors(after, known);
            AddDropped(after);
            int added = after.itemData.Count - before.itemData.Count;
            string json = JsonUtility.ToJson(after);
            WritePool(json);
            Recorded++;
            CtLog.Info($"[Recovery] {added} lost item(s) recorded for the Recovery Locker ({after.itemData.Count} in the pool)");
            if (Net.IsHost) { Broadcast(json, false, default); Refresh(); }
            else Net.Send(new RecoveryPoolMsg { Json = json }, Target.Host, Delivery.Reliable);
        }

        private static void DropEntangledMirrors(ENV_ItemRecoverer.ItemRecoveryPool pool, HashSet<string> known)
        {
            var entangled = Economy.CoopPerks.PerkModule_EntangledPouch.Local;
            var inv = Inventory.instance;
            if (entangled == null || inv == null) return;
            var mirrored = new HashSet<string>();
            var owned = new HashSet<string>();
            foreach (var it in inv.GetItems())
            {
                if (it == null || string.IsNullOrEmpty(it.prefabName)) continue;
                if (entangled.IsMirror(it)) mirrored.Add(it.prefabName); else owned.Add(it.prefabName);
            }
            pool.itemData.RemoveAll(i => !known.Contains(i.id) && mirrored.Contains(i.id) && !owned.Contains(i.id));
        }

        private static void OnPool(RecoveryPoolMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            if (Net.IsHost)
            {
                var incoming = Parse(m.Json);
                if (incoming?.itemData == null) return;
                var pool = Parse(ReadPool()) ?? new ENV_ItemRecoverer.ItemRecoveryPool();
                var known = new HashSet<string>();
                foreach (var i in pool.itemData) known.Add(i.id);
                int added = 0;
                foreach (var i in incoming.itemData)
                {
                    if (pool.itemData.Count >= MaxItems) break;
                    if (known.Add(i.id)) { pool.itemData.Add(i); added++; }
                }
                Merged++;
                string json = pool.itemData.Count > 0 ? JsonUtility.ToJson(pool) : "";
                WritePool(json);
                CtLog.Info($"[Recovery] #{ctx.Sender} lost items: {added} new in the shared pool ({pool.itemData.Count} total)");
                Broadcast(json, false, default);
                Refresh();
                return;
            }
            if (!ctx.FromHost) return;
            Received++;
            Stash(m.Json, m.Bought ? m.Locker : (NetId?)null);
            Tick();
        }

        private static void Broadcast(string json, bool bought, NetId locker)
        {
            if (!Net.IsHost) return;
            if (json != null && json.Length > MaxJson) json = "";
            Net.Send(new RecoveryPoolMsg { Json = json ?? "", Bought = bought, Locker = locker }, Target.Others, Delivery.Reliable);
        }

        private static void Stash(string json, NetId? bought)
        {
            _pendingJson = json ?? "";
            if (bought.HasValue) _pendingBought = bought;
        }

        internal static void Tick()
        {
            if (_pendingJson == null || Net.IsHost || !Ready) return;
            WritePool(_pendingJson);
            _pendingJson = null;
            if (_pendingBought.HasValue)
            {
                var locker = InteractScope.Resolve<ENV_ItemRecoverer>(_pendingBought.Value);
                if (locker != null) HasPurchased(locker) = true;
                _pendingBought = null;
            }
            Refresh();
        }

        private static void Refresh()
        {
            foreach (var r in UnityEngine.Object.FindObjectsByType<ENV_ItemRecoverer>(FindObjectsSortMode.None))
            {
                if (r == null || r.costText == null || r.purchaseButton == null) continue;
                try { r.UpdateCostText(); } catch (Exception e) { CtLog.Debug("[Recovery] refresh: " + e.Message); }
            }
        }

        internal static bool BeforeBuy(ENV_ItemRecoverer r) => !Net.IsClient;

        internal static void AfterBuy(ENV_ItemRecoverer r)
        {
            if (!Net.IsHost || r == null) return;
            Bought++;
            WritePool("");
            bool known = StaticIds.TryGet(r.transform, out var id);
            CtLog.Info($"[Recovery] the Recovery Locker {(known ? id.ToString() : r.name)} paid out the shared pool");
            Broadcast("", known, id);
        }

        private static void WriteJoin(BitWriter w)
        {
            string json = CL_GameManager.gMan != null ? ReadPool() : "";
            w.WriteJson(json.Length > MaxJson ? "" : json);
        }

        private static void ReadJoin(BitReader r)
        {
            string json = r.ReadJson(MaxJson);
            if (r.Overflow) return;
            Stash(json, null);
            Tick();
        }

        public static string Describe() => $"recovery recorded {Recorded} merged {Merged} received {Received} bought {Bought}";
    }

    [HarmonyPatch]
    internal static class RecoveryLockerPatches
    {
        [HarmonyPatch(typeof(ENT_Player), nameof(ENT_Player.SaveInventoryToRecoveryPool))]
        [HarmonyPrefix]
        private static bool SavePrefix() => !RecoveryLocker.BlockSave();

        [HarmonyPatch(typeof(ENV_ItemRecoverer), nameof(ENV_ItemRecoverer.BuyRecovery))]
        [HarmonyPrefix]
        private static bool BuyPrefix(ENV_ItemRecoverer __instance) => RecoveryLocker.BeforeBuy(__instance);

        [HarmonyPatch(typeof(ENV_ItemRecoverer), nameof(ENV_ItemRecoverer.BuyRecovery))]
        [HarmonyPostfix]
        private static void BuyPostfix(ENV_ItemRecoverer __instance) => RecoveryLocker.AfterBuy(__instance);
    }
}
