using System.Collections.Generic;
using HarmonyLib;

namespace ClimbTogether.Game.Economy.CoopPerks
{
    internal sealed class CoopBuff
    {
        private readonly string _id;
        private readonly (string key, float amount)[] _buffs;
        private BuffContainer _container;
        private ENT_Player _on;
        internal static readonly HashSet<string> Ids = new HashSet<string>();
        public static int StrayRemoved, SaveStripped;

        public CoopBuff(string id, params (string key, float amount)[] buffs)
        {
            _id = id;
            _buffs = buffs;
            Ids.Add(id);
        }

        private void RemoveStrays(ENT_Player p)
        {
            var list = p.curBuffs.currentBuffs;
            if (list == null) return;
            int removed = 0;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var b = list[i];
                if (b == null || b == _container || b.id != _id) continue;
                try { p.curBuffs.RemoveBuffContainer(b); } catch { list.RemoveAt(i); }
                removed++;
            }
            if (removed == 0) return;
            StrayRemoved += removed;
            CtLog.Info($"[CoopPerks] removed {removed} stale '{_id}' buff(s) restored from a save");
        }

        public float Multiplier => _container != null ? _container.GetMultiplier() : 0f;

        public void Set(ENT_Player p, float multiplier)
        {
            if (p == null || p.curBuffs == null) return;
            RemoveStrays(p);
            if (multiplier <= 0.0001f)
            {
                if (_container != null) Clear();
                return;
            }
            if (_on != p || _container == null || p.curBuffs.GetBuffContainer(_id) != _container)
            {
                Clear();
                _container = new BuffContainer { id = _id, desc = "", buffs = new List<BuffContainer.Buff>(), loseOverTime = false, loseRateEffectedByPerks = false };
                foreach (var b in _buffs) _container.buffs.Add(new BuffContainer.Buff { id = b.key, maxAmount = b.amount, amount = b.amount });
                _container.Initialize();
                p.curBuffs.AddBuff(_container);
                _on = p;
            }
            _container.SetMultiplier(multiplier);
        }

        public void Clear()
        {
            if (_on != null && _on.curBuffs != null && _container != null)
            {
                try { _on.curBuffs.RemoveBuffContainer(_container); } catch { }
            }
            _container = null;
            _on = null;
        }
    }

    [HarmonyPatch(typeof(ENT_Player.SaveData), nameof(ENT_Player.SaveData.SaveDataIntoClass))]
    internal static class Patch_PlayerSave_SkipCoopBuffs
    {
        private static void Postfix(ENT_Player.SaveData __instance)
        {
            if (__instance?.buffs == null || CoopBuff.Ids.Count == 0) return;
            CoopBuff.SaveStripped += __instance.buffs.RemoveAll(b => b != null && b.id != null && CoopBuff.Ids.Contains(b.id));
        }
    }
}
