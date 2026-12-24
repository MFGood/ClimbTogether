using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ClimbTogether.Game.Players
{
    internal static class CosmeticAssets
    {
        public const char Marker = '@';
        private const float Recheck = 5f;
        private const int MaxDepth = 5;

        private static readonly Dictionary<Object, string> _keys = new Dictionary<Object, string>();
        private static readonly Dictionary<string, Object> _byKey = new Dictionary<string, Object>(StringComparer.Ordinal);
        private static readonly Dictionary<Type, FieldInfo[]> _fields = new Dictionary<Type, FieldInfo[]>();
        private static readonly HashSet<object> _seen = new HashSet<object>();
        private static readonly List<KeyValuePair<Cosmetic_HandItem, string>> _extra = new List<KeyValuePair<Cosmetic_HandItem, string>>();
        private static readonly HashSet<string> _handIds = new HashSet<string>(StringComparer.Ordinal);
        private static int _count = -1, _ordinal;
        private static float _next;

        public static int Assets => _keys.Count;
        public static int Version { get; private set; }

        public static void Refresh() => Ensure();

        public static string KeyOf(Object o)
        {
            if (o == null) return null;
            Ensure();
            return _keys.TryGetValue(o, out string key) ? key : null;
        }

        public static T Find<T>(string key) where T : Object
        {
            if (string.IsNullOrEmpty(key)) return null;
            Ensure();
            if (!_byKey.TryGetValue(key, out var o) || o == null)
            {
                _next = 0f;
                Ensure();
                if (!_byKey.TryGetValue(key, out o) || o == null) return null;
            }
            return o as T;
        }

        public static void AddExtra(Cosmetic_HandItem hand, string owner)
        {
            if (hand == null || string.IsNullOrEmpty(owner)) return;
            _extra.Add(new KeyValuePair<Cosmetic_HandItem, string>(hand, owner));
            _count = -1;
            _next = 0f;
        }

        public static void ClearExtra()
        {
            if (_extra.Count == 0) return;
            _extra.Clear();
            _count = -1;
            _next = 0f;
        }

        public static bool HasHand(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            _next = 0f;
            Ensure();
            return _handIds.Contains(id);
        }

        public static void Forget()
        {
            _keys.Clear();
            _byKey.Clear();
            _count = -1;
            _next = 0f;
        }

        private static void Ensure()
        {
            float now = Time.unscaledTime;
            if (now < _next) return;
            _next = now + Recheck;
            List<Cosmetic_Base> all;
            try { all = CL_CosmeticManager.GetAllLoadedCosmetics(); }
            catch (Exception e) { CtLog.Debug("[Players] cosmetic assets: " + e.Message); return; }
            int count = (all != null ? all.Count : 0) + _extra.Count * 100000;
            if (count == _count) return;
            _count = count;
            Version++;
            _keys.Clear();
            _byKey.Clear();
            _handIds.Clear();
            foreach (var e in _extra)
            {
                try { if (e.Key != null) { Collect(e.Key.cosmeticData, e.Value); _handIds.Add(e.Value.Substring(e.Value.IndexOf(':') + 1)); } }
                catch (Exception ex) { CtLog.Debug($"[Players] cosmetic assets of {e.Value}: {ex.Message}"); }
            }
            if (all == null) return;
            foreach (var c in all)
            {
                string id = c?.cosmeticInfo?.id;
                if (string.IsNullOrEmpty(id)) continue;
                try
                {
                    if (c is Cosmetic_HandItem hand) { _handIds.Add(id); Collect(hand.cosmeticData, "hand:" + id); }
                    else if (c is Cosmetic_Item item && item.handItemCosmetic != null) Collect(item.handItemCosmetic.cosmeticData, "item:" + id);
                }
                catch (Exception e) { CtLog.Debug($"[Players] cosmetic assets of {id}: {e.Message}"); }
            }
            CtLog.Info($"[Players] cosmetic assets: {_keys.Count} sprites and textures in {count} cosmetics");
        }

        private static void Collect(object data, string owner)
        {
            _seen.Clear();
            _ordinal = 0;
            Walk(data, owner, 0);
            _seen.Clear();
        }

        private static void Walk(object o, string owner, int depth)
        {
            if (o == null || depth > MaxDepth) return;
            if (o is Sprite sprite)
            {
                Add(sprite, owner, "s");
                if (sprite.texture != null) Add(sprite.texture, owner, "t");
                return;
            }
            if (o is Texture texture) { Add(texture, owner, "t"); return; }
            if (o is Object || o is string || o.GetType().IsPrimitive || o.GetType().IsEnum) return;
            if (!o.GetType().IsValueType && !_seen.Add(o)) return;
            if (o is IEnumerable list)
            {
                if (o is IDictionary) return;
                foreach (var e in list) Walk(e, owner, depth + 1);
                return;
            }
            foreach (var f in FieldsOf(o.GetType())) Walk(f.GetValue(o), owner, depth + 1);
        }

        private static FieldInfo[] FieldsOf(Type t)
        {
            if (_fields.TryGetValue(t, out var list)) return list;
            var found = new List<FieldInfo>();
            foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                var ft = f.FieldType;
                if (ft.IsPrimitive || ft.IsEnum || ft == typeof(string) || ft == typeof(Vector2) || ft == typeof(Vector3) || ft == typeof(Vector4) || ft == typeof(Color)) continue;
                found.Add(f);
            }
            return _fields[t] = found.ToArray();
        }

        private static void Add(Object o, string owner, string kind)
        {
            int ordinal = _ordinal++;
            if (_keys.ContainsKey(o)) return;
            string key = $"{Marker}{owner}/{kind}/{(string.IsNullOrEmpty(o.name) ? "#" + ordinal : o.name)}";
            if (_byKey.ContainsKey(key)) key += "#" + ordinal;
            _keys[o] = key;
            _byKey[key] = o;
        }
    }
}
