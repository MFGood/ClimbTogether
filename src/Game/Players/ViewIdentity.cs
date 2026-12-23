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
            public bool IsColor;
        }

        private const uint Offset = 2166136261;
        private static readonly Dictionary<Shader, Property[]> _properties = new Dictionary<Shader, Property[]>();
        private static readonly Dictionary<Sprite, uint> _spriteKeys = new Dictionary<Sprite, uint>();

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
            if (_spriteKeys.TryGetValue(s, out uint key)) return key;
            var rect = s.rect;
            uint h = Mix(Offset, s.name);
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
                bool color = type == ShaderPropertyType.Color;
                if (!color && type != ShaderPropertyType.Float && type != ShaderPropertyType.Range) continue;
                string name = shader.GetPropertyName(i);
                if (name == "_RendererColor") continue;
                found.Add(new Property { Id = Shader.PropertyToID(name), Name = Fold(Mix(Offset, name)), IsColor = color });
            }
            return _properties[shader] = found.ToArray();
        }

        public static void Forget() { _spriteKeys.Clear(); _properties.Clear(); }
    }
}
