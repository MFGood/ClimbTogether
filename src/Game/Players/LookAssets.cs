using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ClimbTogether.Game.Players
{
    internal static class LookAssets
    {
        private const float Retry = 3f;

        private static readonly Dictionary<Type, Dictionary<string, Object>> _byType = new Dictionary<Type, Dictionary<string, Object>>();
        private static readonly Dictionary<string, float> _misses = new Dictionary<string, float>();

        public static string LastMissing = "";

        public static T Find<T>(string name) where T : Object
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (name[0] == CosmeticAssets.Marker)
            {
                var owned = CosmeticAssets.Find<T>(name);
                if (owned == null) LastMissing = typeof(T).Name + ":" + name;
                return owned;
            }
            if (!_byType.TryGetValue(typeof(T), out var map)) _byType[typeof(T)] = map = new Dictionary<string, Object>(StringComparer.Ordinal);
            if (map.TryGetValue(name, out var hit) && hit != null) return (T)hit;
            string missKey = typeof(T).Name + ":" + name;
            if (_misses.TryGetValue(missKey, out float retry) && Time.unscaledTime < retry) return null;
            map.Clear();
            foreach (var o in Resources.FindObjectsOfTypeAll<T>())
            {
                if (o == null || string.IsNullOrEmpty(o.name)) continue;
                if (!map.TryGetValue(o.name, out var old) || old == null || IsCopy(old) && !IsCopy(o)) map[o.name] = o;
            }
            if (map.TryGetValue(name, out hit) && hit != null) { _misses.Remove(missKey); return (T)hit; }
            _misses[missKey] = Time.unscaledTime + Retry;
            LastMissing = missKey;
            return null;
        }

        public static Material FindMaterial(string name)
        {
            var mat = Find<Material>(name);
            if (mat != null) return mat;
            try
            {
                mat = Resources.Load<Material>("Cosmetics/Materials/" + name);
                if (mat != null && _byType.TryGetValue(typeof(Material), out var map)) map[name] = mat;
            }
            catch (Exception e) { CtLog.Debug("[Players] look material " + name + ": " + e.Message); }
            return mat;
        }

        private static bool IsCopy(Object o) => o.name.EndsWith("(Instance)", StringComparison.Ordinal) || o is Material m && m.hideFlags != HideFlags.None;

        public static void Forget()
        {
            _byType.Clear();
            _misses.Clear();
            LastMissing = "";
        }
    }
}
