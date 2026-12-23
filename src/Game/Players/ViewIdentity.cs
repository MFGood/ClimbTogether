using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ClimbTogether.Game.Players
{
    internal static class ViewIdentity
    {
        internal struct Property
        {
            public int Id;
            public ushort Name;
            public PropKind Kind;
        }

        private const uint Offset = 2166136261;
        private static readonly Dictionary<Shader, Property[]> _properties = new Dictionary<Shader, Property[]>();
        private static readonly Dictionary<Shader, KeyValuePair<int, string>[]> _textures = new Dictionary<Shader, KeyValuePair<int, string>[]>();
        private static readonly Dictionary<Sprite, uint> _spriteKeys = new Dictionary<Sprite, uint>();
        private static int _keysVersion = -1;

        public static bool KeysChanged
        {
            get
            {
                CosmeticAssets.Refresh();
                if (_keysVersion == CosmeticAssets.Version) return false;
                _keysVersion = CosmeticAssets.Version;
                _spriteKeys.Clear();
                return true;
            }
        }

        private static uint Mix(uint h, string s)
        {
            if (s != null) foreach (char c in s) h = unchecked((h ^ c) * 16777619);
            return Mix(h, 47);
        }

        private static uint Mix(uint h, int v) => unchecked((h ^ (uint)v) * 16777619);

        private static ushort Fold(uint h) => (ushort)(h ^ h >> 16);

        public static ushort PathOf(Transform t, Transform root) => Fold(PathHash(t, root, null));

        public static uint PathHash(Transform t, Transform root, string salt)
        {
            uint h = salt == null ? Offset : Mix(Offset, salt);
            for (; t != null && t != root; t = t.parent)
            {
                int same = 0;
                var parent = t.parent;
                if (parent != null)
                    for (int i = 0; i < t.GetSiblingIndex(); i++) if (parent.GetChild(i).name == t.name) same++;
                h = Mix(Mix(h, t.name), same);
            }
            return h;
        }

        public static uint SpriteKey(Sprite s)
        {
            if (s == null) return 0;
            if (KeysChanged) ViewGhost.ForgetSprites();
            if (_spriteKeys.TryGetValue(s, out uint key)) return key;
            var rect = s.rect;
            string owner = CosmeticAssets.KeyOf(s);
            uint h = owner != null ? Mix(Offset, owner) : Mix(Offset, s.name);
            h = Mix(h, s.texture != null ? s.texture.name : "");
            h = Mix(Mix(h, Mathf.RoundToInt(rect.x)), Mathf.RoundToInt(rect.y));
            key = h == 0 ? 1 : h;
            _spriteKeys[s] = key;
            return key;
        }

        public static Property[] Properties(Shader shader)
        {
            if (shader == null) return System.Array.Empty<Property>();
            if (_properties.TryGetValue(shader, out var list)) return list;
            var found = new List<Property>();
            for (int i = 0, n = shader.GetPropertyCount(); i < n; i++)
            {
                var type = shader.GetPropertyType(i);
                PropKind kind;
                if (type == ShaderPropertyType.Color) kind = PropKind.Color;
                else if (type == ShaderPropertyType.Vector) kind = PropKind.Vector;
                else if (type == ShaderPropertyType.Float || type == ShaderPropertyType.Range) kind = PropKind.Float;
                else continue;
                string name = shader.GetPropertyName(i);
                if (name == "_RendererColor") continue;
                found.Add(new Property { Id = Shader.PropertyToID(name), Name = Fold(Mix(Offset, name)), Kind = kind });
            }
            return _properties[shader] = found.ToArray();
        }

        public static KeyValuePair<int, string>[] Textures(Shader shader)
        {
            if (shader == null) return System.Array.Empty<KeyValuePair<int, string>>();
            if (_textures.TryGetValue(shader, out var list)) return list;
            var found = new List<KeyValuePair<int, string>>();
            for (int i = 0, n = shader.GetPropertyCount(); i < n; i++)
            {
                if (shader.GetPropertyType(i) != ShaderPropertyType.Texture) continue;
                string name = shader.GetPropertyName(i);
                found.Add(new KeyValuePair<int, string>(Shader.PropertyToID(name), name));
            }
            return _textures[shader] = found.ToArray();
        }

        public static void Forget() { _spriteKeys.Clear(); _properties.Clear(); _textures.Clear(); }
    }
}
